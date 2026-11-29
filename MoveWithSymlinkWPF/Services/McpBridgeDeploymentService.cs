using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using MigrationCore.Services;

namespace MoveWithSymlinkWPF.Services;

public enum McpBridgeDeployOutcome
{
    AlreadyUpToDate,
    Extracted,
    HotSwappedWhileBusy,
    BusyKeepingExisting,
    FallbackToLocalDevBuild,
    Failed
}

public sealed record McpBridgeDeployResult(
    McpBridgeDeployOutcome Outcome,
    string ExecutablePath,
    string? Message = null);

/// <summary>
/// 将随主程序压缩内嵌的 NativeAOT ShiftSpace.McpBridge.exe 安全释放至不含用户名的唯一固定公共目录
/// （生产环境：C:\ProgramData\ShiftSpace\ShiftSpace.McpBridge.exe；TestLab：沙盒状态目录）：
/// 1. 仅当目标缺失或 SHA-256 变更时写入，避免重复写盘；
/// 2. 管理员写入 ProgramData 时将目录与 exe 加固为 SYSTEM/Administrators 完全控制、Users 只读可执行（普通权限 Agent 可直接启动且不可篡改）；
/// 3. 升级时若外部 Agent 正占用旧版 exe，利用 NTFS 同卷重命名运行中 exe 的特性无缝热替换（旧文件标为 .old，下次自动清理）；
/// 4. 严禁跟随重解析点（符号链接/联接点），写入失败时明确报错，绝不静默切换路径导致与外部客户端配置不一致；
///    敏感会话令牌 mcp-session.dat 仍严格留在当前用户的 %LocalAppData%\ShiftSpace。
/// </summary>
public static class McpBridgeDeploymentService
{
    public const string BridgeFileName = "ShiftSpace.McpBridge.exe";
    public const string EmbeddedGzipResourceName = "ShiftSpace.McpBridge.exe.gz";
    public const string EmbeddedSha256ResourceName = "ShiftSpace.McpBridge.exe.sha256";

    private static readonly object DeployLock = new();

    public static bool HasEmbeddedPayload =>
        typeof(McpBridgeDeploymentService).Assembly.GetManifestResourceInfo(EmbeddedGzipResourceName) is not null;

    /// <summary>
    /// 获取当前环境唯一的固定 Bridge 部署目录：
    /// 生产环境固定为 C:\ProgramData\ShiftSpace（不含用户名，跨所有 MCP 客户端通用）；TestLab 保持隔离在沙盒状态目录。
    /// </summary>
    public static string GetDefaultDeployDirectory()
    {
        if (MigrationRuntime.IsTestLab)
        {
            return Path.GetDirectoryName(MigrationRuntime.TransactionDirectory) ?? MigrationRuntime.TransactionDirectory;
        }

        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (string.IsNullOrWhiteSpace(programData))
        {
            programData = @"C:\ProgramData";
        }

        return Path.Combine(programData, AppStateDirectoryService.NewFolderName);
    }

    public static string GetFallbackUserDeployDirectory()
    {
        return MigrationRuntime.IsTestLab
            ? (Path.GetDirectoryName(MigrationRuntime.TransactionDirectory) ?? MigrationRuntime.TransactionDirectory)
            : AppStateDirectoryService.GetProductionStateRoot(allowMigration: false);
    }

    public static string GetDefaultBridgeExecutablePath() =>
        Path.Combine(GetDefaultDeployDirectory(), BridgeFileName);

    /// <summary>
    /// 非阻塞快速解析用于展示/配置的 Bridge 路径：
    /// 若内嵌了正式发布包或固定目录已存在，始终返回不含用户名的 C:\ProgramData\ShiftSpace\ShiftSpace.McpBridge.exe；
    /// 仅开发模式未打包时回退至本地构建产物。
    /// </summary>
    public static string ResolvePreferredExecutablePath()
    {
        string fixedPath = GetDefaultBridgeExecutablePath();
        if (HasEmbeddedPayload || File.Exists(fixedPath))
        {
            return fixedPath;
        }

        string? devPath = LocateLocalDevBridgeExecutable(out _);
        return devPath ?? fixedPath;
    }

    /// <summary>
    /// 确保 Bridge 已释放并更新到固定目录。
    /// 若 forceExtract == false，则仅在目标文件已存在时检查更新（不主动给未使用 MCP 的用户落盘）。
    /// </summary>
    public static McpBridgeDeployResult EnsureDeployed(bool forceExtract = true)
    {
        string targetDir = GetDefaultDeployDirectory();
        string targetPath = Path.Combine(targetDir, BridgeFileName);

        if (!forceExtract && !File.Exists(targetPath))
        {
            return new McpBridgeDeployResult(
                McpBridgeDeployOutcome.AlreadyUpToDate,
                ResolvePreferredExecutablePath(),
                "尚未启用本地 MCP，跳过释放。");
        }

        bool isProgramDataTarget = !MigrationRuntime.IsTestLab;
        string fallbackDir = GetFallbackUserDeployDirectory();

        Assembly asm = typeof(McpBridgeDeploymentService).Assembly;
        if (asm.GetManifestResourceInfo(EmbeddedGzipResourceName) is not null)
        {
            string? expectedHash = ReadEmbeddedSha256(asm);
            Func<Stream> streamFactory = () => asm.GetManifestResourceStream(EmbeddedGzipResourceName)
                ?? throw new InvalidOperationException("内嵌 MCP Bridge 资源流不可读。");

            McpBridgeDeployResult primaryResult = DeployFromStream(
                targetDir,
                streamFactory,
                isGzipCompressed: true,
                expectedSha256Hex: expectedHash,
                hardenProgramDataAcl: isProgramDataTarget);

            if (primaryResult.Outcome != McpBridgeDeployOutcome.Failed
                || !isProgramDataTarget
                || string.Equals(targetDir, fallbackDir, StringComparison.OrdinalIgnoreCase))
            {
                return primaryResult;
            }

            // 仅在 ProgramData 写入受限时回退至用户目录，且 UI 只在最终释放成功后才会按真实路径渲染配置 JSON
            McpBridgeDeployResult fallbackResult = DeployFromStream(
                fallbackDir,
                streamFactory,
                isGzipCompressed: true,
                expectedSha256Hex: expectedHash,
                hardenProgramDataAcl: false);

            return fallbackResult.Outcome != McpBridgeDeployOutcome.Failed
                ? fallbackResult with
                {
                    Message = $"ProgramData 目录写入受限，已自动回退释放至 {fallbackResult.ExecutablePath}（下方接入配置已自动同步为实际路径）。"
                }
                : primaryResult;
        }

        // 开发模式（dotnet build / dotnet run 未嵌入 .gz）：若存在本地 NativeAOT 单文件则同步过去；否则直接使用开发目录 exe
        string? devExe = LocateLocalDevBridgeExecutable(out bool isStandaloneNative);
        if (devExe is not null && isStandaloneNative)
        {
            string devHash = ComputeFileSha256Hex(devExe);
            McpBridgeDeployResult primaryResult = DeployFromStream(
                targetDir,
                () => File.OpenRead(devExe),
                isGzipCompressed: false,
                expectedSha256Hex: devHash,
                hardenProgramDataAcl: isProgramDataTarget);

            if (primaryResult.Outcome != McpBridgeDeployOutcome.Failed
                || !isProgramDataTarget
                || string.Equals(targetDir, fallbackDir, StringComparison.OrdinalIgnoreCase))
            {
                return primaryResult;
            }

            McpBridgeDeployResult fallbackResult = DeployFromStream(
                fallbackDir,
                () => File.OpenRead(devExe),
                isGzipCompressed: false,
                expectedSha256Hex: devHash,
                hardenProgramDataAcl: false);

            return fallbackResult.Outcome != McpBridgeDeployOutcome.Failed
                ? fallbackResult with
                {
                    Message = $"ProgramData 目录写入受限，已自动回退释放至 {fallbackResult.ExecutablePath}（下方接入配置已自动同步为实际路径）。"
                }
                : primaryResult;
        }

        if (File.Exists(targetPath))
        {
            return new McpBridgeDeployResult(
                McpBridgeDeployOutcome.AlreadyUpToDate,
                targetPath,
                "使用现有固定目录中的 ShiftSpace.McpBridge.exe。");
        }

        if (devExe is not null)
        {
            return new McpBridgeDeployResult(
                McpBridgeDeployOutcome.FallbackToLocalDevBuild,
                devExe,
                "开发模式未嵌入压缩包，已回退使用本地构建目录中的 ShiftSpace.McpBridge.exe。");
        }

        return new McpBridgeDeployResult(
            McpBridgeDeployOutcome.Failed,
            targetPath,
            "未找到内嵌或本地构建的 ShiftSpace.McpBridge.exe。");
    }

    /// <summary>
    /// 可测试的核心安全释放与热替换实现。
    /// </summary>
    public static McpBridgeDeployResult DeployFromStream(
        string deployDirectory,
        Func<Stream> payloadStreamFactory,
        bool isGzipCompressed,
        string? expectedSha256Hex = null,
        bool hardenProgramDataAcl = false)
    {
        if (string.IsNullOrWhiteSpace(deployDirectory))
        {
            throw new ArgumentException("部署目录不能为空。", nameof(deployDirectory));
        }

        string normalizedDir = Path.GetFullPath(deployDirectory);
        string targetPath = Path.Combine(normalizedDir, BridgeFileName);

        lock (DeployLock)
        {
            try
            {
                string? parentDir = Path.GetDirectoryName(normalizedDir);
                if (!string.IsNullOrWhiteSpace(parentDir) && Directory.Exists(parentDir) && IsReparsePoint(parentDir))
                {
                    return new McpBridgeDeployResult(
                        McpBridgeDeployOutcome.Failed,
                        targetPath,
                        "检测到父目录为符号链接/联接点，已拒绝写入 ShiftSpace.McpBridge.exe。");
                }

                if (Directory.Exists(normalizedDir) && IsReparsePoint(normalizedDir))
                {
                    return new McpBridgeDeployResult(
                        McpBridgeDeployOutcome.Failed,
                        targetPath,
                        "检测到目标状态目录为符号链接/联接点，已拒绝写入 ShiftSpace.McpBridge.exe。");
                }

                Directory.CreateDirectory(normalizedDir);

                if (IsReparsePoint(normalizedDir))
                {
                    return new McpBridgeDeployResult(
                        McpBridgeDeployOutcome.Failed,
                        targetPath,
                        "检测到目标状态目录为重解析点，已拒绝写入 ShiftSpace.McpBridge.exe。");
                }

                if (hardenProgramDataAcl)
                {
                    TryApplyProgramDataDirectoryAcl(normalizedDir);
                }

                CleanupOldBackups(normalizedDir);

                if (File.Exists(targetPath))
                {
                    if (IsReparsePoint(targetPath))
                    {
                        return new McpBridgeDeployResult(
                            McpBridgeDeployOutcome.Failed,
                            targetPath,
                            "检测到目标 ShiftSpace.McpBridge.exe 为重解析点，已拒绝覆盖。");
                    }

                    if (!string.IsNullOrWhiteSpace(expectedSha256Hex))
                    {
                        string existingHash = ComputeFileSha256Hex(targetPath);
                        if (string.Equals(existingHash, expectedSha256Hex.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            if (hardenProgramDataAcl)
                            {
                                TryApplyProgramDataFileAcl(targetPath);
                            }

                            return new McpBridgeDeployResult(
                                McpBridgeDeployOutcome.AlreadyUpToDate,
                                targetPath,
                                "ShiftSpace.McpBridge.exe 已是最新版本。");
                        }
                    }
                }

                string tempPath = Path.Combine(normalizedDir, $"{BridgeFileName}.{Guid.NewGuid():N}.tmp");
                string extractedHash;
                try
                {
                    extractedHash = ExtractToTempFile(payloadStreamFactory, isGzipCompressed, tempPath);

                    if (!string.IsNullOrWhiteSpace(expectedSha256Hex)
                        && !string.Equals(extractedHash, expectedSha256Hex.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        SafeDeleteFile(tempPath);
                        return new McpBridgeDeployResult(
                            McpBridgeDeployOutcome.Failed,
                            targetPath,
                            "释放的 ShiftSpace.McpBridge.exe 校验和不匹配，已中止替换。");
                    }

                    // 再次比对（适用于未提前提供 expectedSha256Hex 的场景）
                    if (string.IsNullOrWhiteSpace(expectedSha256Hex) && File.Exists(targetPath))
                    {
                        string existingHash = ComputeFileSha256Hex(targetPath);
                        if (string.Equals(existingHash, extractedHash, StringComparison.OrdinalIgnoreCase))
                        {
                            SafeDeleteFile(tempPath);
                            return new McpBridgeDeployResult(
                                McpBridgeDeployOutcome.AlreadyUpToDate,
                                targetPath,
                                "ShiftSpace.McpBridge.exe 已是最新版本。");
                        }
                    }

                    if (hardenProgramDataAcl)
                    {
                        TryApplyProgramDataFileAcl(tempPath);
                    }

                    McpBridgeDeployResult commitResult = CommitTempFile(tempPath, targetPath, normalizedDir);
                    if (hardenProgramDataAcl
                        && commitResult.Outcome is McpBridgeDeployOutcome.Extracted or McpBridgeDeployOutcome.HotSwappedWhileBusy)
                    {
                        TryApplyProgramDataFileAcl(targetPath);
                    }

                    return commitResult;
                }
                catch
                {
                    SafeDeleteFile(tempPath);
                    throw;
                }
            }
            catch (Exception ex)
            {
                return new McpBridgeDeployResult(
                    McpBridgeDeployOutcome.Failed,
                    targetPath,
                    $"释放 ShiftSpace.McpBridge.exe 到 {targetPath} 失败：{ex.Message}（请检查安全软件是否拦截或确认以管理员权限运行）。");
            }
        }
    }

    private static McpBridgeDeployResult CommitTempFile(string tempPath, string targetPath, string normalizedDir)
    {
        try
        {
            File.Move(tempPath, targetPath, overwrite: true);
            return new McpBridgeDeployResult(
                McpBridgeDeployOutcome.Extracted,
                targetPath,
                $"已自动释放 ShiftSpace.McpBridge.exe 至 {targetPath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 外部 Agent 正在运行旧版 ShiftSpace.McpBridge.exe：Windows 允许同卷重命名运行中的 exe
            if (!File.Exists(targetPath))
            {
                SafeDeleteFile(tempPath);
                return new McpBridgeDeployResult(
                    McpBridgeDeployOutcome.Failed,
                    targetPath,
                    $"无法落盘 ShiftSpace.McpBridge.exe：{ex.Message}");
            }

            string oldPath = Path.Combine(normalizedDir, $"{BridgeFileName}.old.{DateTime.UtcNow.Ticks}");
            try
            {
                File.Move(targetPath, oldPath, overwrite: true);
                File.Move(tempPath, targetPath, overwrite: false);
                return new McpBridgeDeployResult(
                    McpBridgeDeployOutcome.HotSwappedWhileBusy,
                    targetPath,
                    "检测到旧版 MCP Bridge 正在运行，已无缝热替换为最新版本（旧文件将在下次启动时自动清理）。");
            }
            catch
            {
                if (!File.Exists(targetPath) && File.Exists(oldPath))
                {
                    try { File.Move(oldPath, targetPath, overwrite: false); } catch { }
                }

                SafeDeleteFile(tempPath);
                return new McpBridgeDeployResult(
                    McpBridgeDeployOutcome.BusyKeepingExisting,
                    targetPath,
                    "旧版 ShiftSpace.McpBridge.exe 正被外部 Agent 占用，当前继续使用旧版；重启外部 Agent 后将自动更新。");
            }
        }
    }

    /// <summary>
    /// 在管理员权限下为 C:\ProgramData\ShiftSpace 加固标准程序目录 ACL：
    /// SYSTEM / Administrators 完全控制，Users 仅只读与执行（普通权限 Agent 可调用且不可篡改）。
    /// </summary>
    private static void TryApplyProgramDataDirectoryAcl(string directoryPath)
    {
        if (!PathValidator.IsAdministrator()) return;
        try
        {
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

            security.AddAccessRule(new FileSystemAccessRule(
                systemSid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                adminsSid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                usersSid,
                FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));

            new DirectoryInfo(directoryPath).SetAccessControl(security);
        }
        catch
        {
        }
    }

    private static void TryApplyProgramDataFileAcl(string filePath)
    {
        if (!PathValidator.IsAdministrator()) return;
        try
        {
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

            security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(adminsSid, FileSystemRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(usersSid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));

            new FileInfo(filePath).SetAccessControl(security);
        }
        catch
        {
        }
    }

    private static string ExtractToTempFile(Func<Stream> payloadStreamFactory, bool isGzipCompressed, string tempPath)
    {
        using Stream source = payloadStreamFactory();
        using Stream readStream = isGzipCompressed
            ? new GZipStream(source, CompressionMode.Decompress, leaveOpen: false)
            : source;

        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 65536);

        byte[] buffer = new byte[65536];
        int bytesRead;
        while ((bytesRead = readStream.Read(buffer, 0, buffer.Length)) > 0)
        {
            sha256.AppendData(buffer, 0, bytesRead);
            output.Write(buffer, 0, bytesRead);
        }

        output.Flush(flushToDisk: false);
        return Convert.ToHexString(sha256.GetHashAndReset()).ToLowerInvariant();
    }

    private static string? ReadEmbeddedSha256(Assembly asm)
    {
        using Stream? stream = asm.GetManifestResourceStream(EmbeddedSha256ResourceName);
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        string text = reader.ReadToEnd().Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static string ComputeFileSha256Hex(string filePath)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            FileAttributes attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static void CleanupOldBackups(string directory)
    {
        try
        {
            foreach (string oldFile in Directory.EnumerateFiles(directory, $"{BridgeFileName}.old*"))
            {
                SafeDeleteFile(oldFile);
            }
            foreach (string staleTmp in Directory.EnumerateFiles(directory, $"{BridgeFileName}.*.tmp"))
            {
                SafeDeleteFile(staleTmp);
            }
        }
        catch
        {
        }
    }

    private static void SafeDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static string? LocateLocalDevBridgeExecutable(out bool isStandaloneNative)
    {
        string baseDir = AppContext.BaseDirectory;
        string aotPath = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "MoveFolder.McpBridge", "bin", "publish", "win-x64-aot", BridgeFileName));
        if (File.Exists(aotPath))
        {
            isStandaloneNative = true;
            return aotPath;
        }

        string sideBySide = Path.Combine(baseDir, BridgeFileName);
        if (File.Exists(sideBySide))
        {
            isStandaloneNative = false;
            return sideBySide;
        }

        string releaseDev = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "MoveFolder.McpBridge", "bin", "Release", "net10.0-windows", BridgeFileName));
        if (File.Exists(releaseDev))
        {
            isStandaloneNative = false;
            return releaseDev;
        }

        string debugDev = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "MoveFolder.McpBridge", "bin", "Debug", "net10.0-windows", BridgeFileName));
        if (File.Exists(debugDev))
        {
            isStandaloneNative = false;
            return debugDev;
        }

        isStandaloneNative = false;
        return null;
    }
}
