using System.Collections.Concurrent;
using System.IO;
using System.IO.Enumeration;
using MigrationCore.Models;
using MigrationCore.Services.Scanning;

namespace MigrationCore.Services;

/// <summary>
/// 跨模块共享的底层安全文件操作原语：
/// 统一存储介质并发度策略、防穿链只读兼容删除、长路径前缀与缓存化祖先链重解析点核验，
/// 避免备份管理、隔离区、垃圾清理与官方接口清理各自重复实现而出现 ReadOnly 漏处理或 O(depth²) 退化。
/// 业务安全边界（冻结清单核对、排除策略、分档确认）仍由各上层服务独立负责。
/// </summary>
internal static class SafeFileOperations
{
    internal static string ToExtendedPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        string full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + full[2..];
        }
        return @"\\?\" + full;
    }

    internal static string StripExtendedPrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
        {
            return @"\\" + path[8..];
        }
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
    }

    /// <summary>
    /// 按存储介质与文件系统统一计算并发 I/O 工作线程数：
    /// HDD 保持低并发避免磁头抖动，NTFS SSD 充分并行，ReFS 等写时复制卷采用温和并发。
    /// </summary>
    internal static int ResolveIoWorkerCount(
        string pathOrDriveRoot,
        int itemCount,
        int minBatchForParallel = 16,
        int maxNtfsSsdWorkers = 6,
        int maxOtherSsdWorkers = 4,
        int hddWorkers = 1)
    {
        if (itemCount < minBatchForParallel || string.IsNullOrWhiteSpace(pathOrDriveRoot) || pathOrDriveRoot.Length < 3)
        {
            return 1;
        }

        string driveRoot = pathOrDriveRoot[..3];
        StorageMediaKind media = StorageMediaDetector.Detect(driveRoot);
        if (media != StorageMediaKind.Ssd)
        {
            return Math.Max(1, hddWorkers);
        }

        bool isNtfs = true;
        try
        {
            var di = new DriveInfo(driveRoot);
            if (di.IsReady)
            {
                isNtfs = string.Equals(di.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch
        {
        }

        int cpu = Environment.ProcessorCount;
        return isNtfs
            ? Math.Clamp(cpu / 2, 2, Math.Max(2, maxNtfsSsdWorkers))
            : Math.Clamp(cpu / 4, 2, Math.Max(2, maxOtherSsdWorkers));
    }

    /// <summary>
    /// 安全删除单个普通文件：自动处理长路径与 ReadOnly 属性，绝不删除目录或重解析点。
    /// </summary>
    internal static void DeleteSingleFileHandlingReadOnly(string fullPath)
    {
        string extPath = ToExtendedPath(fullPath);
        try
        {
            File.Delete(extPath);
        }
        catch (UnauthorizedAccessException)
        {
            FileAttributes attrs = File.GetAttributes(extPath);
            if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0
                && (attrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(extPath, attrs & ~FileAttributes.ReadOnly);
                File.Delete(extPath);
            }
            else
            {
                throw;
            }
        }
    }

    /// <summary>
    /// 不跟随重解析点的安全删除（文件或子树）：
    /// 使用 FileSystemEnumerable 直接从 WIN32_FIND_DATA 读取属性，消除每文件二次 GetAttributes；
    /// 根节点为重解析点一律拒绝；树内遇到重解析点默认抛出 IOException 阻断，
    /// 仅当显式启用 unlinkInternalReparsePoints（如清理已隔离的 pnpm node_modules/.venv）时，仅删除链接节点本身、绝不递归目标目录。
    /// </summary>
    internal static void DeleteTreeNoReparseFollow(
        string path,
        int maxWorkers = 1,
        CancellationToken ct = default,
        bool unlinkInternalReparsePoints = false)
    {
        ct.ThrowIfCancellationRequested();
        string ext = ToExtendedPath(path);
        FileAttributes rootAttrs = File.GetAttributes(ext);
        if ((rootAttrs & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException($"安全拦截：目录树内意外出现重解析点，拒绝递归删除：{path}");
        }

        if ((rootAttrs & FileAttributes.Directory) == 0)
        {
            DeleteFileWithKnownAttributes(ext, rootAttrs);
            return;
        }

        DeleteDirectoryCore(ext, rootAttrs, Math.Max(1, maxWorkers), unlinkInternalReparsePoints, ct);
    }

    private static void DeleteDirectoryCore(
        string extDirPath,
        FileAttributes dirAttrs,
        int maxWorkers,
        bool unlinkInternalReparsePoints,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var files = new List<(string ExtPath, FileAttributes Attrs)>();
        var subDirs = new List<(string ExtPath, FileAttributes Attrs)>();

        var enumerable = new FileSystemEnumerable<(string ExtPath, FileAttributes Attrs)>(
            extDirPath,
            static (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.Attributes),
            new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.None,
                IgnoreInaccessible = false,
                RecurseSubdirectories = false,
                ReturnSpecialDirectories = false
            });

        foreach (var item in enumerable)
        {
            ct.ThrowIfCancellationRequested();
            if ((item.Attrs & FileAttributes.ReparsePoint) != 0)
            {
                if (!unlinkInternalReparsePoints)
                {
                    throw new IOException($"安全拦截：目录树内意外出现重解析点，拒绝递归删除：{StripExtendedPrefix(item.ExtPath)}");
                }

                UnlinkReparsePointNodeOnly(item.ExtPath, item.Attrs);
                continue;
            }

            if ((item.Attrs & FileAttributes.Directory) != 0)
            {
                subDirs.Add(item);
            }
            else
            {
                files.Add(item);
            }
        }

        if (files.Count >= 32 && maxWorkers > 1)
        {
            Parallel.ForEach(
                files,
                new ParallelOptions { MaxDegreeOfParallelism = maxWorkers, CancellationToken = ct },
                file => DeleteFileWithKnownAttributes(file.ExtPath, file.Attrs));
        }
        else
        {
            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                DeleteFileWithKnownAttributes(files[i].ExtPath, files[i].Attrs);
            }
        }

        for (int i = 0; i < subDirs.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            DeleteDirectoryCore(subDirs[i].ExtPath, subDirs[i].Attrs, maxWorkers, unlinkInternalReparsePoints, ct);
        }

        if ((dirAttrs & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(extDirPath, dirAttrs & ~FileAttributes.ReadOnly);
        }

        Directory.Delete(extDirPath, recursive: false);
    }

    private static void UnlinkReparsePointNodeOnly(string extPath, FileAttributes attrs)
    {
        if ((attrs & FileAttributes.Directory) != 0)
        {
            Directory.Delete(extPath, recursive: false);
        }
        else
        {
            File.Delete(extPath);
        }
    }

    private static void DeleteFileWithKnownAttributes(string extPath, FileAttributes attrs)
    {
        if ((attrs & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(extPath, attrs & ~FileAttributes.ReadOnly);
        }
        File.Delete(extPath);
    }

    /// <summary>
    /// 缓存化、O(depth) 祖先链重解析点核验（自顶向下单次 ReadDirectIfExists 并缓存每一级前缀），
    /// 避免在批量恢复或清理时对同目录重复触发 O(depth²) 次 CreateFileW。
    /// 返回 true 表示已存在的祖先段中包含重解析点（或无法确认安全）。
    /// </summary>
    internal static bool HasReparsePointInExistingAncestorsCached(
        PathIdentityService identity,
        string directoryPath,
        ConcurrentDictionary<string, bool> cache)
    {
        string normalized = PathIdentityService.Normalize(directoryPath);
        if (cache.TryGetValue(normalized, out bool cached))
        {
            return cached;
        }

        bool hasReparse = false;
        for (int end = 3; end <= normalized.Length;)
        {
            string seg = normalized[..end];
            if (cache.TryGetValue(seg, out bool segHasReparse))
            {
                if (segHasReparse)
                {
                    hasReparse = true;
                    break;
                }
            }
            else
            {
                DirectoryIdentity? id = identity.ReadDirectIfExists(seg, followLink: false);
                bool isReparse = id is { IsReparsePoint: true };
                cache.TryAdd(seg, isReparse);
                if (isReparse)
                {
                    hasReparse = true;
                    break;
                }
            }

            if (end == normalized.Length) break;
            int next = normalized.IndexOf('\\', end + 1);
            end = next < 0 ? normalized.Length : next;
        }

        if (hasReparse)
        {
            cache.TryAdd(normalized, true);
        }
        return hasReparse;
    }

    /// <summary>
    /// 沿受控祖先链自底向上安全裁剪严格为空的目录（绝不删除 stopRootDirectory 本身或卷根目录）。
    /// 每级均强制执行：严格子树校验、禁止重解析点、禁止 L0 保护路径、外部受保护回调校验、严格零条目校验、非递归原子删除。
    /// 遇到任意非空目录、重解析点、受保护目录或 I/O 占用即刻安全停止，绝不抛异常破坏上层已完成结果。
    /// </summary>
    internal static IReadOnlyList<string> PruneEmptyManagedAncestorDirectories(
        string startDirectory,
        string stopRootDirectory,
        Func<string, bool>? isPathProtected = null,
        Safety.SafetyPolicyEnvironment? safetyEnvironment = null)
    {
        var pruned = new List<string>();
        if (string.IsNullOrWhiteSpace(startDirectory) || string.IsNullOrWhiteSpace(stopRootDirectory))
        {
            return pruned;
        }

        string current;
        string stopRoot;
        try
        {
            current = PathIdentityService.Normalize(startDirectory);
            stopRoot = PathIdentityService.Normalize(stopRootDirectory);
        }
        catch
        {
            return pruned;
        }

        while (IsStrictDescendant(current, stopRoot))
        {
            if (isPathProtected?.Invoke(current) == true)
            {
                break;
            }

            if (Safety.MigrationSafetyPolicy.EvaluateL0HardDeny(current, checkFilesystem: false, environment: safetyEnvironment).IsHardDenied)
            {
                break;
            }

            if (!TryDeleteStrictlyEmptyOrdinaryDirectory(current))
            {
                break;
            }

            pruned.Add(current);
            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrWhiteSpace(parent))
            {
                break;
            }
            current = PathIdentityService.Normalize(parent);
        }

        return pruned;
    }

    private static bool IsStrictDescendant(string candidate, string ancestor)
    {
        string trimmedAncestor = ancestor.TrimEnd('\\');
        string trimmedCandidate = candidate.TrimEnd('\\');
        if (trimmedCandidate.Length <= trimmedAncestor.Length)
        {
            return false;
        }

        string prefix = trimmedAncestor + "\\";
        return trimmedCandidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryDeleteStrictlyEmptyOrdinaryDirectory(string directoryPath)
    {
        try
        {
            string ext = ToExtendedPath(directoryPath);
            if (!Directory.Exists(ext))
            {
                return false;
            }

            FileAttributes attrs = File.GetAttributes(ext);
            if ((attrs & FileAttributes.Directory) == 0 || (attrs & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            // 不跳过任何隐藏/系统文件（如 desktop.ini），只要存在任意条目即视为非空并停止向上裁剪。
            var entries = new FileSystemEnumerable<byte>(
                ext,
                static (ref FileSystemEntry _) => 0,
                new EnumerationOptions
                {
                    AttributesToSkip = FileAttributes.None,
                    IgnoreInaccessible = false,
                    RecurseSubdirectories = false,
                    ReturnSpecialDirectories = false
                });
            foreach (byte _ in entries)
            {
                return false;
            }

            Directory.Delete(ext, recursive: false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
