using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using MigrationCore.Models;
using MigrationCore.Services.Scanning;

namespace MigrationCore.Services;

public class FileStatsService
{
    private static readonly string[] Sizes = ["B", "KB", "MB", "GB", "TB", "PB"];

    public static Task<FileStats> ScanDirectoryAsync(string directoryPath, long largeFileThresholdBytes,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        var stats = new FileStats();
        WalkFilesBatched(directoryPath, cancellationToken, (length) =>
        {
            stats.TotalBytes = checked(stats.TotalBytes + length);
            stats.TotalFiles++;
            if (length >= largeFileThresholdBytes) stats.LargeFiles++;
            if (stats.TotalFiles % 1000 == 0) progress?.Report($"已扫描 {stats.TotalFiles:N0} 个文件...");
        });
        return stats;
    }, cancellationToken);

    // 聚合数值仅用于进度估计，不表示完整性或已经落盘。
    public static long GetDirectorySize(string directoryPath)
    {
        long size = 0;
        WalkFilesBatched(directoryPath, CancellationToken.None, length => size = checked(size + length));
        return size;
    }

    /// <summary>返回逻辑长度估计，不是物理分配容量；沿用既有进度查询接口。</summary>
    public static long GetDirectorySizeOnDisk(string directoryPath) => GetDirectorySize(directoryPath);

    private static void WalkFilesBatched(string path, CancellationToken ct, Action<long> onFile)
    {
        path = PathIdentityService.Normalize(path);
        MigrationRuntime.AssertDataPath(path);
        var identity = new PathIdentityService();
        DirectoryIdentity root = identity.ReadDirectory(path, false);
        if (root.IsReparsePoint) throw new IOException($"不能统计未知重解析目录：{path}");

        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var batchBuffer = new List<ParsedDirEntrySlice>(256);
        var pending = new Stack<(string Path, bool IsRoot)>();
        pending.Push((path, true));

        try
        {
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                (string directory, bool isRoot) = pending.Pop();
                if (!isRoot)
                {
                    var (dirId, _, _, _, _) = identity.ReadDirectMetadataWithLinkCount(
                        directory, root.VolumeGuid, root.VolumeSerial, followLink: false);
                    if (!dirId.IsDirectory || dirId.IsReparsePoint)
                        throw new IOException($"发现未知重解析目录：{directory}");
                }

                string? reparsePath = null;
                DirectoryEnumStatus status = Win32DirectoryEnumerator.EnumerateDirectoryChunked(
                    directory,
                    isRootDirectory: isRoot,
                    ref buffer,
                    batchBuffer,
                    (buf, entries) =>
                    {
                        for (int i = 0; i < entries.Count; i++)
                        {
                            ParsedDirEntrySlice entry = entries[i];
                            if (entry.IsReparsePoint)
                            {
                                string name = Encoding.Unicode.GetString(buf, entry.NameOffset, entry.NameByteLength);
                                reparsePath = Path.Combine(directory, name);
                                return;
                            }

                            if (entry.IsDirectory)
                            {
                                string name = Encoding.Unicode.GetString(buf, entry.NameOffset, entry.NameByteLength);
                                pending.Push((Path.Combine(directory, name), false));
                            }
                            else
                            {
                                onFile(entry.LogicalBytes);
                            }
                        }
                    },
                    ct);

                if (reparsePath is not null)
                    throw new IOException($"发现未知重解析点：{reparsePath}");
                if (status == DirectoryEnumStatus.Cancelled)
                    ct.ThrowIfCancellationRequested();
                if (status != DirectoryEnumStatus.Ok)
                    throw new IOException($"无法完整统计目录（{status}）：{directory}");
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        identity.RequireSame(path, root);
    }

    public sealed record DirectoryInspectionSummary(
        long Files,
        long Directories,
        long LogicalBytes,
        long SkippedReparsePoints,
        string[] Errors);

    private struct DirectoryStatsAccumulator
    {
        public long Files;
        public long Directories;
        public long Bytes;
        public long Skipped;
    }

    /// <summary>
    /// 使用 Win32 批量目录枚举（FileIdBothDirectoryInfo / FileFullDirectoryInfo + OPEN_REPARSE_POINT）
    /// 与介质感知并发遍历快速统计目录只读摘要，供「迁移后的实际使用验证」弹窗异步展示，不跟随重解析点且不重复打开祖先链。
    /// </summary>
    public static DirectoryInspectionSummary InspectDirectorySummary(string path, CancellationToken ct = default)
    {
        path = PathIdentityService.Normalize(path);
        MigrationRuntime.AssertDataPath(path);
        var identity = new PathIdentityService();
        if (identity.ReadDirectory(path, false).IsReparsePoint)
            throw new IOException($"目录已变为重解析点，未跟随统计：{path}");

        var acc = new DirectoryStatsAccumulator();
        var pending = new Stack<string>(64);
        var errors = new ConcurrentBag<string>();
        int maxWorkers = SafeFileOperations.ResolveIoWorkerCount(
            path, itemCount: 64, minBatchForParallel: 1,
            maxNtfsSsdWorkers: 8, maxOtherSsdWorkers: 4, hddWorkers: 1);

        EnumerateInitialDirectoriesSerial(path, maxWorkers, pending, ref acc, errors, ct);
        if (pending.Count == 0)
            return new DirectoryInspectionSummary(acc.Files, acc.Directories, acc.Bytes, acc.Skipped, errors.ToArray());

        EnumerateRemainingDirectoriesParallel(pending, maxWorkers, ref acc, errors, ct);
        return new DirectoryInspectionSummary(acc.Files, acc.Directories, acc.Bytes, acc.Skipped, errors.ToArray());
    }

    private static void EnumerateInitialDirectoriesSerial(
        string rootPath,
        int maxWorkers,
        Stack<string> pending,
        ref DirectoryStatsAccumulator acc,
        ConcurrentBag<string> errors,
        CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var batch = new List<ParsedDirEntrySlice>(256);
        try
        {
            ct.ThrowIfCancellationRequested();
            InspectSingleDirectory(rootPath, isRoot: true, ref buffer, batch, ref acc, pending.Push, errors, ct);

            // 先在当前线程轻量展开，小目录零调度直接结束；一旦达到并发阈值（含“根窄下宽”目录树），退出并移交并发队列
            int serialQuota = maxWorkers <= 1 ? int.MaxValue : 8;
            while (pending.Count > 0 && (maxWorkers <= 1 || (pending.Count < 4 && serialQuota > 0)))
            {
                ct.ThrowIfCancellationRequested();
                serialQuota--;
                InspectSingleDirectory(pending.Pop(), isRoot: false, ref buffer, batch, ref acc, pending.Push, errors, ct);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void EnumerateRemainingDirectoriesParallel(
        Stack<string> initialPending,
        int maxWorkers,
        ref DirectoryStatsAccumulator acc,
        ConcurrentBag<string> errors,
        CancellationToken ct)
    {
        var queue = new ConcurrentQueue<string>();
        while (initialPending.Count > 0) queue.Enqueue(initialPending.Pop());

        int pendingDirs = queue.Count;
        long totalFiles = acc.Files, totalDirs = acc.Directories, totalBytes = acc.Bytes, totalSkipped = acc.Skipped;
        using var workAvailable = new SemaphoreSlim(pendingDirs, int.MaxValue);
        using var doneCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var workers = new Task[maxWorkers];
        for (int w = 0; w < maxWorkers; w++)
        {
            workers[w] = Task.Run(() =>
            {
                var local = RunInspectWorker(queue, ref pendingDirs, workAvailable, doneCts, errors, ct);
                if (local.Files != 0) Interlocked.Add(ref totalFiles, local.Files);
                if (local.Directories != 0) Interlocked.Add(ref totalDirs, local.Directories);
                if (local.Bytes != 0) Interlocked.Add(ref totalBytes, local.Bytes);
                if (local.Skipped != 0) Interlocked.Add(ref totalSkipped, local.Skipped);
            }, CancellationToken.None);
        }

        try
        {
            Task.WaitAll(workers);
        }
        catch (AggregateException ae) when (ae.InnerExceptions.All(e => e is OperationCanceledException))
        {
            ct.ThrowIfCancellationRequested();
        }
        ct.ThrowIfCancellationRequested();

        acc = new DirectoryStatsAccumulator
        {
            Files = totalFiles,
            Directories = totalDirs,
            Bytes = totalBytes,
            Skipped = totalSkipped
        };
    }

    private static DirectoryStatsAccumulator RunInspectWorker(
        ConcurrentQueue<string> queue,
        ref int pendingDirs,
        SemaphoreSlim workAvailable,
        CancellationTokenSource doneCts,
        ConcurrentBag<string> errors,
        CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var batch = new List<ParsedDirEntrySlice>(256);
        var subDirs = new List<string>(32);
        var local = new DirectoryStatsAccumulator();
        try
        {
            while (TryWaitAndDequeue(queue, workAvailable, doneCts.Token, out string? current))
            {
                subDirs.Clear();
                try
                {
                    InspectSingleDirectory(current!, isRoot: false, ref buffer, batch, ref local, subDirs.Add, errors, ct);
                    if (subDirs.Count > 0)
                    {
                        for (int i = 0; i < subDirs.Count; i++) queue.Enqueue(subDirs[i]);
                        Interlocked.Add(ref pendingDirs, subDirs.Count);
                        workAvailable.Release(subDirs.Count);
                    }
                }
                finally
                {
                    if (Interlocked.Decrement(ref pendingDirs) == 0)
                    {
                        try { doneCts.Cancel(); } catch { }
                    }
                }
            }
            return local;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool TryWaitAndDequeue(
        ConcurrentQueue<string> queue,
        SemaphoreSlim workAvailable,
        CancellationToken token,
        out string? item)
    {
        item = null;
        if (token.IsCancellationRequested) return false;
        try { workAvailable.Wait(token); }
        catch (OperationCanceledException) { return false; }
        return queue.TryDequeue(out item);
    }

    private static void InspectSingleDirectory(
        string directoryPath,
        bool isRoot,
        ref byte[] buffer,
        List<ParsedDirEntrySlice> batch,
        ref DirectoryStatsAccumulator acc,
        Action<string> onSubDirectory,
        ConcurrentBag<string> errors,
        CancellationToken ct)
    {
        long localFiles = 0, localDirs = 0, localBytes = 0, localSkipped = 0;
        DirectoryEnumStatus status = Win32DirectoryEnumerator.EnumerateDirectoryChunked(
            directoryPath,
            isRootDirectory: isRoot,
            ref buffer,
            batch,
            (buf, entries) =>
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    ParsedDirEntrySlice entry = entries[i];
                    if (entry.IsReparsePoint) { localSkipped++; continue; }
                    if (entry.IsDirectory)
                    {
                        localDirs++;
                        string name = Encoding.Unicode.GetString(buf, entry.NameOffset, entry.NameByteLength);
                        onSubDirectory(Path.Combine(directoryPath, name));
                        continue;
                    }
                    localBytes = checked(localBytes + entry.LogicalBytes);
                    localFiles++;
                }
            },
            ct);

        acc.Files += localFiles;
        acc.Directories += localDirs;
        acc.Bytes = checked(acc.Bytes + localBytes);
        acc.Skipped += localSkipped;

        if (status == DirectoryEnumStatus.Cancelled) ct.ThrowIfCancellationRequested();
        if (status != DirectoryEnumStatus.Ok) errors.Add($"{directoryPath}：读取状态 {status}");
    }

    public static string FormatBytes(long bytes)
    {
        double length = bytes;
        int order = 0;
        while (length >= 1024 && order < Sizes.Length - 1) { order++; length /= 1024; }
        return $"{length:N2} {Sizes[order]}";
    }

    public static string FormatSpeed(double bytesPerSecond) => FormatBytes((long)bytesPerSecond) + "/s";
}
