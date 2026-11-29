using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MigrationCore.Services;

public enum AppStateMigrationOutcome
{
    NewDirectoryClean,
    AlreadyUsingNewDirectory,
    MigratedByAtomicMove,
    MigratedBySafeCopy,
    MergedPreservingLegacy,
    ReadOnlyFallbackToLegacy,
    FailedFallbackToLegacy
}

public sealed record AppStateDirectoryResolution(
    string ActiveRoot,
    string NewRoot,
    string LegacyRoot,
    AppStateMigrationOutcome Outcome,
    string? Diagnostic = null);

/// <summary>
/// 应用本地状态目录统一解析与旧目录安全迁移服务：
/// - 新用户直接使用 %LocalAppData%\ShiftSpace；
/// - 老用户首次启动新版本时，从 %LocalAppData%\MoveWithSymlinkWPF 原子/安全迁移至 %LocalAppData%\ShiftSpace；
/// - 严禁跟随重解析点（符号链接/联接点），严禁覆盖新目录已有文件，迁移未完整验证前绝不删除旧目录；
/// - 只读进程（如 ShiftSpace.McpBridge.exe）仅做只读解析（allowMigration: false），绝不主动改名宿主目录。
/// </summary>
public static class AppStateDirectoryService
{
    public const string NewFolderName = "ShiftSpace";
    public const string LegacyFolderName = "MoveWithSymlinkWPF";

    private static readonly object SyncRoot = new();
    private static AppStateDirectoryResolution? _cachedProductionResolution;

    public static string NewStateRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        NewFolderName);

    public static string LegacyStateRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        LegacyFolderName);

    /// <summary>
    /// 在主程序启动阶段显式触发一次生产状态目录检查与老目录安全迁移（TestLab 模式下跳过）。
    /// </summary>
    public static AppStateDirectoryResolution EnsureProductionInitialized()
    {
        if (MigrationRuntime.IsTestLab)
        {
            string labStateRoot = Path.GetDirectoryName(MigrationRuntime.TransactionDirectory)
                ?? MigrationRuntime.TransactionDirectory;
            return new AppStateDirectoryResolution(
                labStateRoot,
                NewStateRoot,
                LegacyStateRoot,
                AppStateMigrationOutcome.AlreadyUsingNewDirectory,
                "TestLab active; production state migration skipped.");
        }

        lock (SyncRoot)
        {
            if (_cachedProductionResolution is not null)
            {
                return _cachedProductionResolution;
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _cachedProductionResolution = ResolveOrMigrate(localAppData, allowMigration: true);
            return _cachedProductionResolution;
        }
    }

    /// <summary>
    /// 获取当前生产环境应使用的状态根目录。
    /// allowMigration = true：主程序写入/初始化路径，首次调用自动完成老目录安全迁移；
    /// allowMigration = false：外部只读桥接（如 ShiftSpace.McpBridge.exe）使用，绝不改动目录结构。
    /// </summary>
    public static string GetProductionStateRoot(bool allowMigration = true)
    {
        if (allowMigration)
        {
            return EnsureProductionInitialized().ActiveRoot;
        }

        lock (SyncRoot)
        {
            if (_cachedProductionResolution is not null)
            {
                return _cachedProductionResolution.ActiveRoot;
            }
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return ResolveOrMigrate(localAppData, allowMigration: false).ActiveRoot;
    }

    /// <summary>
    /// 可测试的核心解析与迁移实现。
    /// </summary>
    public static AppStateDirectoryResolution ResolveOrMigrate(string localAppDataRoot, bool allowMigration = true)
    {
        if (string.IsNullOrWhiteSpace(localAppDataRoot))
        {
            throw new ArgumentException("LocalAppData 根目录不能为空。", nameof(localAppDataRoot));
        }

        string normalizedBase = Path.GetFullPath(localAppDataRoot);
        string newRoot = Path.Combine(normalizedBase, NewFolderName);
        string legacyRoot = Path.Combine(normalizedBase, LegacyFolderName);

        bool newExists = Directory.Exists(newRoot);
        bool legacyExists = Directory.Exists(legacyRoot);

        // 1. 全新用户：新旧目录均不存在 -> 直接使用新目录
        if (!newExists && !legacyExists)
        {
            return new AppStateDirectoryResolution(
                newRoot,
                newRoot,
                legacyRoot,
                AppStateMigrationOutcome.NewDirectoryClean);
        }

        // 2. 已迁移用户：仅新目录存在 -> 直接使用新目录
        if (newExists && !legacyExists)
        {
            return new AppStateDirectoryResolution(
                newRoot,
                newRoot,
                legacyRoot,
                AppStateMigrationOutcome.AlreadyUsingNewDirectory);
        }

        // 3. 只读模式（如外部 MCP Bridge）：不执行迁移，优先读已存在的新目录，否则回退旧目录
        if (!allowMigration)
        {
            if (newExists)
            {
                return new AppStateDirectoryResolution(
                    newRoot,
                    newRoot,
                    legacyRoot,
                    AppStateMigrationOutcome.AlreadyUsingNewDirectory);
            }

            return new AppStateDirectoryResolution(
                legacyRoot,
                newRoot,
                legacyRoot,
                AppStateMigrationOutcome.ReadOnlyFallbackToLegacy);
        }

        // 4. 持有跨进程命名互斥锁，避免多实例并发迁移竞争
        using Mutex? mutex = TryAcquireMigrationMutex(normalizedBase, out bool acquired);
        try
        {
            // 拿锁后复查一次磁盘状态（可能已被并发启动的另一实例迁移完成）
            newExists = Directory.Exists(newRoot);
            legacyExists = Directory.Exists(legacyRoot);

            if (!legacyExists)
            {
                return new AppStateDirectoryResolution(
                    newRoot,
                    newRoot,
                    legacyRoot,
                    newExists ? AppStateMigrationOutcome.AlreadyUsingNewDirectory : AppStateMigrationOutcome.NewDirectoryClean);
            }

            // 安全红线：严禁对符号链接/联接点执行改名或删除
            if (IsReparsePoint(legacyRoot) || (newExists && IsReparsePoint(newRoot)))
            {
                return new AppStateDirectoryResolution(
                    newExists ? newRoot : legacyRoot,
                    newRoot,
                    legacyRoot,
                    AppStateMigrationOutcome.FailedFallbackToLegacy,
                    "检测到状态目录为重解析点（符号链接/联接点），已拒绝自动迁移并保留原状。");
            }

            // 情况 A：新目录尚不存在 -> 优先同卷原子改名（保留全部 NTFS ACL、时间戳且零副本开销）
            if (!newExists)
            {
                try
                {
                    Directory.Move(legacyRoot, newRoot);
                    return new AppStateDirectoryResolution(
                        newRoot,
                        newRoot,
                        legacyRoot,
                        AppStateMigrationOutcome.MigratedByAtomicMove);
                }
                catch (Exception moveEx)
                {
                    // 原子改名失败（常见于旧文件被杀软/残留进程短暂占用），降级为非破坏性安全复制
                    return SafeCopyFallback(newRoot, legacyRoot, $"原子改名失败已降级安全复制：{moveEx.Message}");
                }
            }

            // 情况 B：新旧目录同时存在（如曾异常中断或回退旧版）-> 非破坏性增量补齐，绝不覆盖新目录已有文件
            return SafeCopyFallback(newRoot, legacyRoot, "新旧状态目录同时存在，已执行非破坏性增量补齐。");
        }
        finally
        {
            if (acquired && mutex is not null)
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
        }
    }

    private static AppStateDirectoryResolution SafeCopyFallback(string newRoot, string legacyRoot, string reason)
    {
        bool newExistedBefore = Directory.Exists(newRoot);
        int copiedFiles = 0;
        int skippedConflicts = 0;
        int failedFiles = 0;
        string? firstError = null;

        try
        {
            Directory.CreateDirectory(newRoot);
            CopyTreeNonDestructive(legacyRoot, newRoot, ref copiedFiles, ref skippedConflicts, ref failedFiles, ref firstError);
        }
        catch (Exception ex)
        {
            failedFiles++;
            firstError ??= ex.Message;
        }

        // 若新目录本不存在且复制失败且没有任何成功文件 -> 安全回退旧目录，确保老用户数据可继续访问
        if (!newExistedBefore && failedFiles > 0 && copiedFiles == 0)
        {
            return new AppStateDirectoryResolution(
                legacyRoot,
                newRoot,
                legacyRoot,
                AppStateMigrationOutcome.FailedFallbackToLegacy,
                $"{reason} 复制失败：{firstError}");
        }

        // 只有在 0 失败且 0 冲突（全部老文件均完整核验落入新目录）时，才尝试清理已冗余的旧目录
        if (failedFiles == 0 && skippedConflicts == 0)
        {
            try
            {
                SafeFileOperations.DeleteTreeNoReparseFollow(legacyRoot);
            }
            catch
            {
                // 若旧目录仍被占用无法删除，数据已安全落入新目录，保留旧目录供后续自然清理，不影响启动
            }

            return new AppStateDirectoryResolution(
                newRoot,
                newRoot,
                legacyRoot,
                AppStateMigrationOutcome.MigratedBySafeCopy,
                $"{reason} 已安全复制 {copiedFiles} 个文件。");
        }

        // 存在同名冲突或个别文件被占用未能复制时，绝不删除旧目录，防止任何数据丢失
        return new AppStateDirectoryResolution(
            newRoot,
            newRoot,
            legacyRoot,
            AppStateMigrationOutcome.MergedPreservingLegacy,
            $"{reason} 已补齐 {copiedFiles} 个文件，保留旧目录（冲突跳过 {skippedConflicts}、未复制 {failedFiles}{(firstError is null ? string.Empty : $"：{firstError}")}）。");
    }

    private static void CopyTreeNonDestructive(
        string sourceDir,
        string targetDir,
        ref int copiedFiles,
        ref int skippedConflicts,
        ref int failedFiles,
        ref string? firstError)
    {
        Directory.CreateDirectory(targetDir);

        IEnumerable<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(sourceDir);
        }
        catch (Exception ex)
        {
            failedFiles++;
            firstError ??= ex.Message;
            return;
        }

        foreach (string entry in entries)
        {
            string name = Path.GetFileName(entry);
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            // mcp-session.dat 为易失性运行时会话文件，由主程序启动后重新签发，无需迁移
            if (name.Equals("mcp-session.dat", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            FileAttributes attrs;
            try
            {
                attrs = File.GetAttributes(entry);
            }
            catch (Exception ex)
            {
                failedFiles++;
                firstError ??= ex.Message;
                continue;
            }

            // 严禁跟随重解析点（防穿链）
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                skippedConflicts++;
                continue;
            }

            string targetPath = Path.Combine(targetDir, name);

            if ((attrs & FileAttributes.Directory) != 0)
            {
                if (File.Exists(targetPath) || (Directory.Exists(targetPath) && IsReparsePoint(targetPath)))
                {
                    skippedConflicts++;
                    continue;
                }

                CopyTreeNonDestructive(entry, targetPath, ref copiedFiles, ref skippedConflicts, ref failedFiles, ref firstError);
                continue;
            }

            // 目标文件已存在：保留新目录当前文件，不覆盖
            if (File.Exists(targetPath) || Directory.Exists(targetPath))
            {
                skippedConflicts++;
                continue;
            }

            string tempPath = targetPath + $".migrate_{Guid.NewGuid():N}.tmp";
            try
            {
                long sourceLen = new FileInfo(entry).Length;
                File.Copy(entry, tempPath, overwrite: true);
                long copiedLen = new FileInfo(tempPath).Length;
                if (copiedLen != sourceLen)
                {
                    throw new IOException($"文件大小核验不一致（期望 {sourceLen}，实际 {copiedLen}）。");
                }

                File.Move(tempPath, targetPath);
                copiedFiles++;
            }
            catch (Exception ex)
            {
                failedFiles++;
                firstError ??= ex.Message;
                try
                {
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                }
                catch
                {
                }
            }
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true; // 无法核验时失败封闭
        }
    }

    private static Mutex? TryAcquireMigrationMutex(string normalizedBase, out bool acquired)
    {
        acquired = false;
        try
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedBase.ToUpperInvariant()));
            string key = Convert.ToHexString(hash[..8]).ToLowerInvariant();
            var mutex = new Mutex(initiallyOwned: false, name: $@"Local\ShiftSpace.AppStateMigration.{key}");
            try
            {
                acquired = mutex.WaitOne(TimeSpan.FromSeconds(5));
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            return mutex;
        }
        catch
        {
            return null;
        }
    }
}
