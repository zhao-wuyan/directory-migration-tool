using System.Buffers;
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

    /// <summary>
    /// 使用 Win32 批量目录枚举（FileIdBothDirectoryInfo / FileFullDirectoryInfo + OPEN_REPARSE_POINT）快速统计目录只读摘要，
    /// 供「迁移后的实际使用验证」弹窗异步展示，不跟随重解析点且不重复打开祖先链。
    /// </summary>
    public static DirectoryInspectionSummary InspectDirectorySummary(string path, CancellationToken ct = default)
    {
        path = PathIdentityService.Normalize(path);
        MigrationRuntime.AssertDataPath(path);
        var identity = new PathIdentityService();
        if (identity.ReadDirectory(path, false).IsReparsePoint)
            throw new IOException($"目录已变为重解析点，未跟随统计：{path}");

        long files = 0, directories = 0, bytes = 0, skipped = 0;
        var errors = new List<string>();

        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var batchBuffer = new List<ParsedDirEntrySlice>(256);
        var pending = new Stack<(string Path, bool IsRoot)>();
        pending.Push((path, true));
        try
        {
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                (string current, bool isRoot) = pending.Pop();
                DirectoryEnumStatus status = Win32DirectoryEnumerator.EnumerateDirectoryChunked(
                    current,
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
                                skipped++;
                                continue;
                            }
                            if (entry.IsDirectory)
                            {
                                directories++;
                                string name = Encoding.Unicode.GetString(buf, entry.NameOffset, entry.NameByteLength);
                                pending.Push((Path.Combine(current, name), false));
                            }
                            else
                            {
                                bytes = checked(bytes + entry.LogicalBytes);
                                files++;
                            }
                        }
                    },
                    ct);

                if (status == DirectoryEnumStatus.Cancelled) ct.ThrowIfCancellationRequested();
                if (status != DirectoryEnumStatus.Ok)
                {
                    errors.Add($"{current}：读取状态 {status}");
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return new DirectoryInspectionSummary(files, directories, bytes, skipped, errors.ToArray());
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
