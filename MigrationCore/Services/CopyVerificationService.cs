using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using MigrationCore.Models;
using MigrationCore.Services.Scanning;

namespace MigrationCore.Services;

public sealed class CopyVerificationService
{
    private const AccessControlSections SecuritySections = AccessControlSections.All;
    internal const FileAttributes SupportedAttributes = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System
        | FileAttributes.Archive | FileAttributes.Normal | FileAttributes.Temporary | FileAttributes.NotContentIndexed | FileAttributes.Directory;

    // 不一致详情会写入事务 JSON（上限 4 MiB）：单个字段与单次 Compare 的总文本都必须显式截断。
    internal const int DiagnosticValueCharLimit = 512;
    internal const int DiagnosticPathCharLimit = 512;
    internal const int DiagnosticTextCharLimit = 64 * 1024;
    private readonly PathIdentityService _identity = new();

    private readonly record struct EnumeratedDirectory(string FullPath, string RelativePath, string ParentPath, ulong EnumFileId, int Depth);
    private readonly record struct EnumeratedFile(string FullPath, string RelativePath, string ParentPath, long Length, long LastWriteUtcTicks, ulong EnumFileId);

    internal readonly struct ByteArrayKey(byte[] bytes) : IEquatable<ByteArrayKey>
    {
        private readonly byte[] _bytes = bytes;
        private readonly int _hash = ComputeHash(bytes);

        private static int ComputeHash(byte[] data)
        {
            var hc = new HashCode();
            hc.AddBytes(data);
            return hc.ToHashCode();
        }

        public bool Equals(ByteArrayKey other) => _hash == other._hash && _bytes.AsSpan().SequenceEqual(other._bytes);
        public override bool Equals(object? obj) => obj is ByteArrayKey other && Equals(other);
        public override int GetHashCode() => _hash;
    }

    // 路径无关的规范摘要：重命名后仍可与持久化基线比较，不重新认领当前集合。
    public static string Fingerprint(FileManifest manifest, bool includeIdentity, bool copiedRoot = false)
    {
        using var hash = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartArray();
            json.WriteNumberValue((int)manifest.Mode);
            foreach (var pair in manifest.Entries.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                FileManifestEntry item = pair.Value;
                json.WriteStartArray();
                json.WriteStringValue(pair.Key.ToUpperInvariant());
                json.WriteBooleanValue(item.IsDirectory);
                json.WriteNumberValue(item.Length);
                json.WriteNumberValue(item.LastWriteTimeUtc.Ticks);
                json.WriteNumberValue((int)item.Attributes);
                json.WriteStringValue(copiedRoot && pair.Key.Length == 0
                    ? RootSecuritySnapshot.Create(item.AclSddl).GetSddlForm(SecuritySections) : item.AclSddl);
                json.WriteStringValue(item.Hash);
                foreach (var ads in item.AlternateStreams)
                {
                    json.WriteStartArray();
                    json.WriteStringValue(ads.Name);
                    json.WriteNumberValue(ads.Length);
                    json.WriteStringValue(ads.Hash);
                    json.WriteEndArray();
                }
                if (includeIdentity)
                {
                    json.WriteStartArray();
                    json.WriteStringValue(item.Identity.VolumeGuid);
                    json.WriteNumberValue(item.Identity.VolumeSerial);
                    json.WriteNumberValue(item.Identity.FileId);
                    json.WriteBooleanValue(item.Identity.IsReparsePoint);
                    json.WriteBooleanValue(item.Identity.IsDirectory);
                    json.WriteEndArray();
                }
                json.WriteEndArray();
            }
            json.WriteEndArray();
        }
        stream.FlushFinalBlock();
        return Convert.ToHexString(hash.Hash!);
    }

    public Task<FileManifest> CaptureAsync(string root, VerificationMode mode, CancellationToken ct) =>
        CaptureAsync(root, mode, ct, progress: null);

    public async Task<FileManifest> CaptureAsync(string root, VerificationMode mode, CancellationToken ct,
        Action<int, int>? progress)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        root = PathIdentityService.Normalize(root);
        MigrationRuntime.AssertDataPath(root);
        DirectoryIdentity rootIdentity = _identity.ReadDirectory(root, false);
        if (rootIdentity.IsReparsePoint) throw new IOException($"不能核对未知重解析目录：{root}");

        string rootParentPath = Path.GetDirectoryName(root) ?? throw new IOException("无法定位 ACL 父目录。");
        var directories = new List<EnumeratedDirectory>(64) { new(root, "", rootParentPath, rootIdentity.FileId, 0) };
        var files = new List<EnumeratedFile>(256);
        var seenRelativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "" };

        int maxWorkers = SafeFileOperations.ResolveIoWorkerCount(
            root, itemCount: 64, minBatchForParallel: 1,
            maxNtfsSsdWorkers: 8, maxOtherSsdWorkers: 4, hddWorkers: 2);

        // 阶段 1：Win32 64KiB 批量并发枚举目录树（严格 OPEN_REPARSE_POINT 不跟随符号链接）。
        // 必须在线程池执行并强制让出：Basic 后续阶段没有真正的 await，若此处内联跑完整个采集，
        // VerifyAsync/SnapshotAsync 会等第一棵目录树完成后才开始第二棵，源/目标/备份异盘并发将完全丢失。
        // 工作线程数仍由 maxWorkers 与 SafeFileOperations 的卷类型判定约束，取消令牌在启动前和执行中均生效。
        await Task.Run(
            () => EnumerateTreeForCapture(root, directories, files, seenRelativePaths, maxWorkers, ct),
            ct).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

        int totalItems = directories.Count + files.Count;
        int processedItems = 0;
        progress?.Invoke(0, totalItems);
        void ReportItemDone()
        {
            int done = Interlocked.Increment(ref processedItems);
            if (done % 64 == 0 || done == totalItems) progress?.Invoke(done, totalItems);
        }

        // 在阶段 1 完成且上报 totalItems 后启用独立模拟令牌的 SeSecurityPrivilege，保持非管理员态抛 PrivilegeNotHeldException 行为一致
        using SafeAccessTokenHandle securityToken = CreateSecurityPrivilegeToken();

        var entries = new Dictionary<string, FileManifestEntry>(totalItems, StringComparer.OrdinalIgnoreCase);
        var directorySecurity = new ConcurrentDictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        WindowsIdentity.RunImpersonated(securityToken, () =>
            _ = GetOrAddCanonicalDirectorySecurityFromHandle(rootParentPath, root, directorySecurity));

        // 阶段 2：按深度逐层单句柄采集目录（同层兄弟目录并发）
        await CaptureDirectoriesByDepthAsync(
            directories, rootIdentity, mode, maxWorkers, securityToken, directorySecurity, entries, ReportItemDone, ct).ConfigureAwait(false);

        // 阶段 3：单句柄并发采集全部文件（1 次 CreateFileW 完成身份 + GetSecurityInfo + FileStreamInfo）
        if (files.Count > 0)
        {
            await CaptureFilesAsync(
                files, rootIdentity, mode, maxWorkers, securityToken, directorySecurity, entries, ReportItemDone, ct).ConfigureAwait(false);
        }

        _identity.RequireSame(root, rootIdentity);
        progress?.Invoke(totalItems, totalItems);
        return new FileManifest(root, rootIdentity, mode, entries);
    }

    private delegate void PartitionItemHandler(int index, ref byte[] streamBuffer);

    private static void RunImpersonatedPartitions(
        int count,
        int maxWorkers,
        SafeAccessTokenHandle securityToken,
        CancellationToken ct,
        PartitionItemHandler onItem)
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = maxWorkers, CancellationToken = ct };
        Parallel.ForEach(Partitioner.Create(0, count), options, range =>
            RunImpersonatedRange(range.Item1, range.Item2, securityToken, ct, onItem));
    }

    private static void RunImpersonatedRange(
        int start,
        int end,
        SafeAccessTokenHandle securityToken,
        CancellationToken ct,
        PartitionItemHandler onItem)
    {
        byte[] streamBuffer = ArrayPool<byte>.Shared.Rent(4096);
        try
        {
            WindowsIdentity.RunImpersonated(securityToken, () =>
            {
                for (int i = start; i < end; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    onItem(i, ref streamBuffer);
                }
            });
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(streamBuffer);
        }
    }

    private async Task CaptureDirectoriesByDepthAsync(
        List<EnumeratedDirectory> directories,
        DirectoryIdentity rootIdentity,
        VerificationMode mode,
        int maxWorkers,
        SafeAccessTokenHandle securityToken,
        ConcurrentDictionary<string, byte[]> directorySecurity,
        Dictionary<string, FileManifestEntry> entries,
        Action onItemDone,
        CancellationToken ct)
    {
        var dirAclCache = new ConcurrentDictionary<string, ConcurrentDictionary<ByteArrayKey, (string Sddl, byte[] Canonical)>>(StringComparer.OrdinalIgnoreCase);
        List<EnumeratedDirectory>[] dirsByDepth = GroupDirectoriesByDepth(directories);

        for (int depth = 0; depth < dirsByDepth.Length; depth++)
        {
            List<EnumeratedDirectory> levelDirs = dirsByDepth[depth];
            if (levelDirs.Count == 0) continue;

            if (mode == VerificationMode.Basic && levelDirs.Count >= 16 && maxWorkers > 1)
            {
                CaptureDirectoryLevelBasicParallel(
                    levelDirs, rootIdentity, maxWorkers, securityToken, directorySecurity, dirAclCache, entries, onItemDone, ct);
                continue;
            }

            await CaptureDirectoryLevelSequentialAsync(
                levelDirs, rootIdentity, mode, securityToken, directorySecurity, dirAclCache, entries, onItemDone, ct).ConfigureAwait(false);
        }
    }

    private static List<EnumeratedDirectory>[] GroupDirectoriesByDepth(List<EnumeratedDirectory> directories)
    {
        int maxDepth = 0;
        for (int i = 0; i < directories.Count; i++)
            if (directories[i].Depth > maxDepth) maxDepth = directories[i].Depth;

        var grouped = new List<EnumeratedDirectory>[maxDepth + 1];
        for (int i = 0; i < grouped.Length; i++) grouped[i] = [];
        for (int i = 0; i < directories.Count; i++) grouped[directories[i].Depth].Add(directories[i]);
        return grouped;
    }

    private void CaptureDirectoryLevelBasicParallel(
        List<EnumeratedDirectory> levelDirs,
        DirectoryIdentity rootIdentity,
        int maxWorkers,
        SafeAccessTokenHandle securityToken,
        ConcurrentDictionary<string, byte[]> directorySecurity,
        ConcurrentDictionary<string, ConcurrentDictionary<ByteArrayKey, (string Sddl, byte[] Canonical)>> dirAclCache,
        Dictionary<string, FileManifestEntry> entries,
        Action onItemDone,
        CancellationToken ct)
    {
        var levelEntries = new FileManifestEntry[levelDirs.Count];
        RunImpersonatedPartitions(levelDirs.Count, maxWorkers, securityToken, ct, (int index, ref byte[] streamBuffer) =>
        {
            levelEntries[index] = CaptureDirectoryEntryBasicSync(
                levelDirs[index], rootIdentity, directorySecurity, dirAclCache, ref streamBuffer);
            onItemDone();
        });

        for (int i = 0; i < levelEntries.Length; i++)
            entries[levelEntries[i].RelativePath] = levelEntries[i];
    }

    private async Task CaptureDirectoryLevelSequentialAsync(
        List<EnumeratedDirectory> levelDirs,
        DirectoryIdentity rootIdentity,
        VerificationMode mode,
        SafeAccessTokenHandle securityToken,
        ConcurrentDictionary<string, byte[]> directorySecurity,
        ConcurrentDictionary<string, ConcurrentDictionary<ByteArrayKey, (string Sddl, byte[] Canonical)>> dirAclCache,
        Dictionary<string, FileManifestEntry> entries,
        Action onItemDone,
        CancellationToken ct)
    {
        foreach (EnumeratedDirectory dir in levelDirs)
        {
            ct.ThrowIfCancellationRequested();
            FileManifestEntry entry = await CaptureSingleDirectoryAsync(
                dir, rootIdentity, mode, securityToken, directorySecurity, dirAclCache, ct).ConfigureAwait(false);
            entries[entry.RelativePath] = entry;
            onItemDone();
        }
    }

    private async Task<FileManifestEntry> CaptureSingleDirectoryAsync(
        EnumeratedDirectory dir,
        DirectoryIdentity rootIdentity,
        VerificationMode mode,
        SafeAccessTokenHandle securityToken,
        ConcurrentDictionary<string, byte[]> directorySecurity,
        ConcurrentDictionary<string, ConcurrentDictionary<ByteArrayKey, (string Sddl, byte[] Canonical)>> dirAclCache,
        CancellationToken ct)
    {
        byte[] streamBuffer = ArrayPool<byte>.Shared.Rent(4096);
        (DirectoryIdentity id, FileAttributes attributes, DateTime lastWriteUtc, byte[] descriptor, List<(string Name, long Length)>? rawStreams) captured;
        try
        {
            captured = WindowsIdentity.RunImpersonated(securityToken, () =>
                ReadDirectoryHandleCapture(dir.FullPath, rootIdentity, ref streamBuffer));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(streamBuffer);
        }

        if (captured.id.IsReparsePoint || !captured.id.IsDirectory || (captured.attributes & ~SupportedAttributes) != 0)
            throw new IOException($"存在无法安全保存或核对的重解析点/属性：{dir.FullPath} ({captured.attributes})");
        if (dir.EnumFileId != 0 && captured.id.FileId != dir.EnumFileId)
            throw new IOException($"目录身份在核对期间变化：{dir.FullPath}");

        string acl = ResolveAndStoreDirectoryAcl(dir, captured.descriptor, directorySecurity, dirAclCache);
        AlternateStreamManifest[] streams = await BuildStreamManifestsAsync(
            dir.FullPath, captured.rawStreams, mode, LockedDirectoryStreamShare, ct).ConfigureAwait(false);
        return new FileManifestEntry(dir.RelativePath, true, 0, captured.lastWriteUtc, captured.attributes, acl, streams, null, captured.id, 1u);
    }

    private async Task CaptureFilesAsync(
        List<EnumeratedFile> files,
        DirectoryIdentity rootIdentity,
        VerificationMode mode,
        int maxWorkers,
        SafeAccessTokenHandle securityToken,
        ConcurrentDictionary<string, byte[]> directorySecurity,
        Dictionary<string, FileManifestEntry> entries,
        Action onItemDone,
        CancellationToken ct)
    {
        var fileResults = new FileManifestEntry[files.Count];
        var fileAclCache = new ConcurrentDictionary<string, ConcurrentDictionary<ByteArrayKey, string>>(StringComparer.OrdinalIgnoreCase);

        if (mode == VerificationMode.Basic)
        {
            RunImpersonatedPartitions(files.Count, maxWorkers, securityToken, ct, (int index, ref byte[] streamBuffer) =>
            {
                fileResults[index] = CaptureFileEntryBasicSync(
                    files[index], rootIdentity, directorySecurity, fileAclCache, ref streamBuffer);
                onItemDone();
            });
        }
        else
        {
            var options = new ParallelOptions { MaxDegreeOfParallelism = maxWorkers, CancellationToken = ct };
            await Parallel.ForEachAsync(Enumerable.Range(0, files.Count), options, async (index, token) =>
            {
                fileResults[index] = await CaptureFileEntryContentHashAsync(
                    files[index], rootIdentity, securityToken, directorySecurity, fileAclCache, token).ConfigureAwait(false);
                onItemDone();
            }).ConfigureAwait(false);
        }

        for (int i = 0; i < fileResults.Length; i++)
            entries[fileResults[i].RelativePath] = fileResults[i];
    }

    private async Task<FileManifestEntry> CaptureFileEntryContentHashAsync(
        EnumeratedFile file,
        DirectoryIdentity rootIdentity,
        SafeAccessTokenHandle securityToken,
        ConcurrentDictionary<string, byte[]> directorySecurity,
        ConcurrentDictionary<string, ConcurrentDictionary<ByteArrayKey, string>> fileAclCache,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        byte[] streamBuffer = ArrayPool<byte>.Shared.Rent(4096);
        (DirectoryIdentity id, uint linkCount, FileAttributes attributes, long length, DateTime lastWriteUtc, byte[] descriptor, List<(string Name, long Length)>? rawStreams) captured;
        try
        {
            captured = WindowsIdentity.RunImpersonated(securityToken, () =>
                ReadFileHandleCapture(file.FullPath, rootIdentity, ref streamBuffer));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(streamBuffer);
        }

        ValidateCapturedFileMetadata(file, captured.id, captured.attributes, captured.length, captured.lastWriteUtc);

        string acl = ResolveFileAcl(file.ParentPath, captured.descriptor, directorySecurity, fileAclCache);
        AlternateStreamManifest[] streams = await BuildStreamManifestsAsync(
            file.FullPath, captured.rawStreams, VerificationMode.ContentHash, FileShare.Read, ct).ConfigureAwait(false);
        string contentHash = await HashAsync(file.FullPath, captured.length, ct, FileShare.Read).ConfigureAwait(false);
        _identity.RequireSameDirect(file.FullPath, captured.id, rootIdentity.VolumeGuid, rootIdentity.VolumeSerial);

        return new FileManifestEntry(
            file.RelativePath, false, captured.length, captured.lastWriteUtc, captured.attributes, acl,
            streams, contentHash, captured.id, captured.linkCount);
    }

    private static string ResolveAndStoreDirectoryAcl(
        EnumeratedDirectory dir,
        byte[] descriptor,
        ConcurrentDictionary<string, byte[]> directorySecurity,
        ConcurrentDictionary<string, ConcurrentDictionary<ByteArrayKey, (string Sddl, byte[] Canonical)>> dirAclCache)
    {
        byte[] parentSecurity = directorySecurity[dir.ParentPath];
        var parentDirCache = dirAclCache.GetOrAdd(dir.ParentPath, static _ => new ConcurrentDictionary<ByteArrayKey, (string, byte[])>());
        var (acl, canonicalDirectory) = parentDirCache.GetOrAdd(new ByteArrayKey(descriptor), _ =>
        {
            var res = CanonicalAcl(descriptor, parentSecurity, directory: true, captureDescriptor: true);
            return (res.Sddl, res.DirectoryDescriptor!);
        });
        directorySecurity[dir.FullPath] = canonicalDirectory;
        return acl;
    }

    private static string ResolveFileAcl(
        string parentPath,
        byte[] descriptor,
        ConcurrentDictionary<string, byte[]> directorySecurity,
        ConcurrentDictionary<string, ConcurrentDictionary<ByteArrayKey, string>> fileAclCache)
    {
        byte[] parentSecurity = directorySecurity[parentPath];
        var parentCache = fileAclCache.GetOrAdd(parentPath, static _ => new ConcurrentDictionary<ByteArrayKey, string>());
        return parentCache.GetOrAdd(
            new ByteArrayKey(descriptor),
            _ => CanonicalAcl(descriptor, parentSecurity, directory: false, captureDescriptor: false).Sddl);
    }

    private static void ValidateCapturedFileMetadata(
        EnumeratedFile file,
        DirectoryIdentity id,
        FileAttributes attributes,
        long length,
        DateTime lastWriteUtc)
    {
        if (id.IsReparsePoint || id.IsDirectory || (attributes & ~SupportedAttributes) != 0)
            throw new IOException($"存在无法安全保存或核对的重解析点/属性：{file.FullPath} ({attributes})");
        if (file.EnumFileId != 0 && id.FileId != file.EnumFileId)
            throw new IOException($"文件身份在核对期间变化：{file.FullPath}");
        if (length != file.Length || lastWriteUtc.Ticks != file.LastWriteUtcTicks)
            throw new IOException($"文件元数据在核对期间变化：{file.FullPath}");
    }

    // 永久删除会先对备份目录持有 DELETE 句柄（share=READ）；目录 ADS 的哈希读取必须同时共享 DELETE，
    // 否则持锁期间的 ContentHash 快照会被判为共享冲突。工作线程只读，保持不含 WRITE。
    internal const FileShare LockedDirectoryStreamShare = FileShare.Read | FileShare.Delete;

    internal static async Task<AlternateStreamManifest[]> BuildStreamManifestsAsync(
        string fullPath,
        List<(string Name, long Length)>? rawStreams,
        VerificationMode mode,
        FileShare streamShare,
        CancellationToken ct)
    {
        if (rawStreams is null || rawStreams.Count == 0) return [];
        if (mode == VerificationMode.Basic) return ToBasicStreamManifests(rawStreams);

        var result = new AlternateStreamManifest[rawStreams.Count];
        for (int i = 0; i < rawStreams.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var stream = rawStreams[i];
            string hash = await HashAsync(ToExtendedStreamPath(fullPath, stream.Name), stream.Length, ct, streamShare).ConfigureAwait(false);
            result[i] = new AlternateStreamManifest(stream.Name, stream.Length, hash);
        }
        if (result.Length > 1)
            Array.Sort(result, static (a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));
        return result;
    }

    private sealed class TreeEnumSharedState(
        List<EnumeratedDirectory> directories,
        List<EnumeratedFile> files,
        HashSet<string> seenRelativePaths,
        ConcurrentQueue<(string FullPath, string RelativePath, int Depth)> queue,
        int initialPending,
        CancellationToken ct) : IDisposable
    {
        public List<EnumeratedDirectory> Directories { get; } = directories;
        public List<EnumeratedFile> Files { get; } = files;
        public HashSet<string> SeenRelativePaths { get; } = seenRelativePaths;
        public ConcurrentQueue<(string FullPath, string RelativePath, int Depth)> Queue { get; } = queue;
        public SemaphoreSlim WorkAvailable { get; } = new(initialPending, int.MaxValue);
        public CancellationTokenSource DoneCts { get; } = CancellationTokenSource.CreateLinkedTokenSource(ct);
        public Lock MergeLock { get; } = new();
        public int PendingDirs = initialPending;
        public Exception? FirstError;

        public void Fail(Exception ex)
        {
            if (Interlocked.CompareExchange(ref FirstError, ex, null) is null)
            {
                try { DoneCts.Cancel(); } catch { }
            }
        }

        public void Dispose()
        {
            WorkAvailable.Dispose();
            DoneCts.Dispose();
        }
    }

    private static void EnumerateTreeForCapture(
        string root,
        List<EnumeratedDirectory> directories,
        List<EnumeratedFile> files,
        HashSet<string> seenRelativePaths,
        int maxWorkers,
        CancellationToken ct)
    {
        var serialQueue = new Queue<(string FullPath, string RelativePath, int Depth)>();
        serialQueue.Enqueue((root, "", 0));

        EnumerateTreePrefixSerial(serialQueue, directories, files, seenRelativePaths, maxWorkers, ct);
        if (serialQueue.Count == 0) return;

        using var state = new TreeEnumSharedState(
            directories, files, seenRelativePaths,
            new ConcurrentQueue<(string, string, int)>(serialQueue),
            serialQueue.Count, ct);

        var workers = new Task[maxWorkers];
        for (int w = 0; w < maxWorkers; w++)
            workers[w] = Task.Run(() => RunTreeEnumWorker(state), CancellationToken.None);

        Task.WaitAll(workers);
        if (state.FirstError is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(state.FirstError).Throw();
        ct.ThrowIfCancellationRequested();
    }

    private static void EnumerateTreePrefixSerial(
        Queue<(string FullPath, string RelativePath, int Depth)> serialQueue,
        List<EnumeratedDirectory> directories,
        List<EnumeratedFile> files,
        HashSet<string> seenRelativePaths,
        int maxWorkers,
        CancellationToken ct)
    {
        byte[] enumBuffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var batchBuffer = new List<ParsedDirEntrySlice>(256);
        var localDirs = new List<EnumeratedDirectory>(64);
        var localFiles = new List<EnumeratedFile>(256);
        int serialQuota = maxWorkers <= 1 ? int.MaxValue : 8;
        try
        {
            while (serialQueue.Count > 0 && (maxWorkers <= 1 || (serialQueue.Count < 4 && serialQuota > 0)))
            {
                ct.ThrowIfCancellationRequested();
                serialQuota--;
                var (currentDir, currentRel, currentDepth) = serialQueue.Dequeue();
                localDirs.Clear();
                localFiles.Clear();

                EnumerateSingleDirectoryForCapture(
                    currentDir, currentRel, currentDepth, ref enumBuffer, batchBuffer, localDirs, localFiles, ct);

                for (int i = 0; i < localDirs.Count; i++)
                {
                    EnumeratedDirectory d = localDirs[i];
                    if (!seenRelativePaths.Add(d.RelativePath))
                        throw new IOException($"相对路径存在大小写歧义：{d.RelativePath}");
                    directories.Add(d);
                    serialQueue.Enqueue((d.FullPath, d.RelativePath, d.Depth));
                }
                for (int i = 0; i < localFiles.Count; i++)
                {
                    EnumeratedFile f = localFiles[i];
                    if (!seenRelativePaths.Add(f.RelativePath))
                        throw new IOException($"相对路径存在大小写歧义：{f.RelativePath}");
                    files.Add(f);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(enumBuffer);
        }
    }

    private static void RunTreeEnumWorker(TreeEnumSharedState state)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var batchBuffer = new List<ParsedDirEntrySlice>(256);
        var localDirs = new List<EnumeratedDirectory>(64);
        var localFiles = new List<EnumeratedFile>(256);
        try
        {
            while (TryDequeueTreeDir(state, out var item))
            {
                try
                {
                    localDirs.Clear();
                    localFiles.Clear();
                    EnumerateSingleDirectoryForCapture(
                        item.FullPath, item.RelativePath, item.Depth, ref buffer, batchBuffer, localDirs, localFiles, state.DoneCts.Token);
                    MergeTreeEnumBatch(state, localDirs, localFiles);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    state.Fail(ex);
                    break;
                }
                finally
                {
                    if (Interlocked.Decrement(ref state.PendingDirs) == 0)
                    {
                        try { state.DoneCts.Cancel(); } catch { }
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool TryDequeueTreeDir(TreeEnumSharedState state, out (string FullPath, string RelativePath, int Depth) item)
    {
        item = default;
        if (state.DoneCts.IsCancellationRequested) return false;
        try { state.WorkAvailable.Wait(state.DoneCts.Token); }
        catch (OperationCanceledException) { return false; }
        return state.Queue.TryDequeue(out item);
    }

    private static void MergeTreeEnumBatch(
        TreeEnumSharedState state,
        List<EnumeratedDirectory> localDirs,
        List<EnumeratedFile> localFiles)
    {
        if (localDirs.Count == 0 && localFiles.Count == 0) return;

        lock (state.MergeLock)
        {
            for (int i = 0; i < localDirs.Count; i++)
            {
                EnumeratedDirectory d = localDirs[i];
                if (!state.SeenRelativePaths.Add(d.RelativePath))
                    throw new IOException($"相对路径存在大小写歧义：{d.RelativePath}");
                state.Directories.Add(d);
                state.Queue.Enqueue((d.FullPath, d.RelativePath, d.Depth));
            }
            for (int i = 0; i < localFiles.Count; i++)
            {
                EnumeratedFile f = localFiles[i];
                if (!state.SeenRelativePaths.Add(f.RelativePath))
                    throw new IOException($"相对路径存在大小写歧义：{f.RelativePath}");
                state.Files.Add(f);
            }
        }

        if (localDirs.Count > 0)
        {
            Interlocked.Add(ref state.PendingDirs, localDirs.Count);
            state.WorkAvailable.Release(localDirs.Count);
        }
    }

    private static void EnumerateSingleDirectoryForCapture(
        string currentDir,
        string currentRel,
        int currentDepth,
        ref byte[] enumBuffer,
        List<ParsedDirEntrySlice> batchBuffer,
        List<EnumeratedDirectory> outDirs,
        List<EnumeratedFile> outFiles,
        CancellationToken ct)
    {
        string? unsupportedError = null;
        DirectoryEnumStatus enumStatus = Win32DirectoryEnumerator.EnumerateDirectoryChunked(
            currentDir,
            isRootDirectory: currentRel.Length == 0,
            ref enumBuffer,
            batchBuffer,
            (buf, batch) =>
            {
                for (int i = 0; i < batch.Count; i++)
                {
                    ParsedDirEntrySlice slice = batch[i];
                    string name = Encoding.Unicode.GetString(buf, slice.NameOffset, slice.NameByteLength);
                    string childFull = Path.Combine(currentDir, name);
                    FileAttributes rawAttrs = (FileAttributes)slice.RawAttributes;
                    if (slice.IsReparsePoint || (rawAttrs & ~SupportedAttributes) != 0)
                    {
                        unsupportedError ??= $"存在无法安全保存或核对的重解析点/属性：{childFull} ({rawAttrs})";
                        return;
                    }

                    string childRel = currentRel.Length == 0 ? name : currentRel + "\\" + name;
                    if (slice.IsDirectory)
                        outDirs.Add(new EnumeratedDirectory(childFull, childRel, currentDir, slice.FileId, currentDepth + 1));
                    else
                        outFiles.Add(new EnumeratedFile(childFull, childRel, currentDir, slice.LogicalBytes, slice.LastWriteUtcTicks, slice.FileId));
                }
            },
            ct);

        if (unsupportedError is not null) throw new IOException(unsupportedError);
        if (enumStatus == DirectoryEnumStatus.Cancelled) ct.ThrowIfCancellationRequested();
        if (enumStatus == DirectoryEnumStatus.AccessDenied) throw new UnauthorizedAccessException($"无法访问目录：{currentDir}");
        if (enumStatus != DirectoryEnumStatus.Ok) throw new IOException($"无法完整枚举目录（{enumStatus}）：{currentDir}");
    }

    private FileManifestEntry CaptureDirectoryEntryBasicSync(
        EnumeratedDirectory dir,
        DirectoryIdentity rootIdentity,
        ConcurrentDictionary<string, byte[]> directorySecurity,
        ConcurrentDictionary<string, ConcurrentDictionary<ByteArrayKey, (string Sddl, byte[] Canonical)>> dirAclCache,
        ref byte[] streamBuffer)
    {
        var (id, attributes, lastWriteUtc, descriptor, rawStreams) = ReadDirectoryHandleCapture(dir.FullPath, rootIdentity, ref streamBuffer);
        if (id.IsReparsePoint || !id.IsDirectory || (attributes & ~SupportedAttributes) != 0)
            throw new IOException($"存在无法安全保存或核对的重解析点/属性：{dir.FullPath} ({attributes})");
        if (dir.EnumFileId != 0 && id.FileId != dir.EnumFileId)
            throw new IOException($"目录身份在核对期间变化：{dir.FullPath}");

        byte[] parentSecurity = directorySecurity[dir.ParentPath];
        var parentDirCache = dirAclCache.GetOrAdd(dir.ParentPath, static _ => new ConcurrentDictionary<ByteArrayKey, (string, byte[])>());
        var (acl, canonicalDirectory) = parentDirCache.GetOrAdd(
            new ByteArrayKey(descriptor),
            _ =>
            {
                var res = CanonicalAcl(descriptor, parentSecurity, directory: true, captureDescriptor: true);
                return (res.Sddl, res.DirectoryDescriptor!);
            });
        directorySecurity[dir.FullPath] = canonicalDirectory;

        AlternateStreamManifest[] streams = ToBasicStreamManifests(rawStreams);
        return new FileManifestEntry(dir.RelativePath, true, 0, lastWriteUtc, attributes, acl, streams, null, id, 1u);
    }

    private FileManifestEntry CaptureFileEntryBasicSync(
        EnumeratedFile file,
        DirectoryIdentity rootIdentity,
        ConcurrentDictionary<string, byte[]> directorySecurity,
        ConcurrentDictionary<string, ConcurrentDictionary<ByteArrayKey, string>> fileAclCache,
        ref byte[] streamBuffer)
    {
        var (id, linkCount, attributes, length, lastWriteUtc, descriptor, rawStreams) =
            ReadFileHandleCapture(file.FullPath, rootIdentity, ref streamBuffer);
        if (id.IsReparsePoint || id.IsDirectory || (attributes & ~SupportedAttributes) != 0)
            throw new IOException($"存在无法安全保存或核对的重解析点/属性：{file.FullPath} ({attributes})");
        if (file.EnumFileId != 0 && id.FileId != file.EnumFileId)
            throw new IOException($"文件身份在核对期间变化：{file.FullPath}");
        if (length != file.Length || lastWriteUtc.Ticks != file.LastWriteUtcTicks)
            throw new IOException($"文件元数据在核对期间变化：{file.FullPath}");

        byte[] parentSecurity = directorySecurity[file.ParentPath];
        var parentCache = fileAclCache.GetOrAdd(file.ParentPath, static _ => new ConcurrentDictionary<ByteArrayKey, string>());
        string acl = parentCache.GetOrAdd(
            new ByteArrayKey(descriptor),
            _ => CanonicalAcl(descriptor, parentSecurity, directory: false, captureDescriptor: false).Sddl);

        if (file.EnumFileId == 0)
        {
            _identity.RequireSameDirect(file.FullPath, id, rootIdentity.VolumeGuid, rootIdentity.VolumeSerial);
        }

        AlternateStreamManifest[] streams = ToBasicStreamManifests(rawStreams);
        return new FileManifestEntry(file.RelativePath, false, length, lastWriteUtc, attributes, acl, streams, null, id, linkCount);
    }

    private static AlternateStreamManifest[] ToBasicStreamManifests(List<(string Name, long Length)>? rawStreams)
    {
        if (rawStreams is null || rawStreams.Count == 0) return [];
        var result = new AlternateStreamManifest[rawStreams.Count];
        for (int i = 0; i < rawStreams.Count; i++)
        {
            result[i] = new AlternateStreamManifest(rawStreams[i].Name, rawStreams[i].Length, null);
        }
        if (result.Length > 1)
        {
            Array.Sort(result, static (a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));
        }
        return result;
    }

    private (DirectoryIdentity Id, FileAttributes Attributes, DateTime LastWriteUtc, byte[] Descriptor, List<(string Name, long Length)>? Streams)
        ReadDirectoryHandleCapture(string fullPath, DirectoryIdentity rootIdentity, ref byte[] streamBuffer)
    {
        using SafeFileHandle handle = OpenForCapture(fullPath);
        var (id, _, attributes, _, lastWriteUtc) = _identity.ReadMetadataFromHandle(
            handle, fullPath, rootIdentity.VolumeGuid, rootIdentity.VolumeSerial, followLink: false);
        byte[] descriptor = GetSecurityBinaryFormFromHandle(handle, fullPath);
        List<(string Name, long Length)>? streams = ReadAlternateStreamsFromHandle(handle, fullPath, ref streamBuffer);
        return (id, attributes, lastWriteUtc, descriptor, streams);
    }

    private (DirectoryIdentity Id, uint LinkCount, FileAttributes Attributes, long Length, DateTime LastWriteUtc, byte[] Descriptor, List<(string Name, long Length)>? Streams)
        ReadFileHandleCapture(string fullPath, DirectoryIdentity rootIdentity, ref byte[] streamBuffer)
    {
        using SafeFileHandle handle = OpenForCapture(fullPath);
        var (id, linkCount, attributes, length, lastWriteUtc) = _identity.ReadMetadataFromHandle(
            handle, fullPath, rootIdentity.VolumeGuid, rootIdentity.VolumeSerial, followLink: false);
        byte[] descriptor = GetSecurityBinaryFormFromHandle(handle, fullPath);
        List<(string Name, long Length)>? streams = ReadAlternateStreamsFromHandle(handle, fullPath, ref streamBuffer);
        return (id, linkCount, attributes, length, lastWriteUtc, descriptor, streams);
    }

    private static SafeFileHandle OpenForCapture(string path)
    {
        SafeFileHandle handle = CreateFileW(
            SafeFileOperations.ToExtendedPath(path),
            FileReadAttributes | ReadControl | AccessSystemSecurity,
            FileShareAll,
            IntPtr.Zero,
            OpenExisting,
            BackupAndNoReparse,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (err == 1314) throw new PrivilegeNotHeldException("SeSecurityPrivilege");
            if (err == 5) throw new UnauthorizedAccessException($"无法访问对象元数据与权限：{path}");
            throw new Win32Exception(err, $"读取对象句柄失败（Win32={err}）：{path}");
        }
        return handle;
    }

    private static byte[] GetSecurityBinaryFormFromHandle(SafeFileHandle handle, string path)
    {
        uint status = GetSecurityInfo(
            handle,
            SeFileObject,
            AllSecurityInfo,
            out _, out _, out _, out _,
            out IntPtr sdPtr);
        if (status != 0)
        {
            if (status == 1314) throw new PrivilegeNotHeldException("SeSecurityPrivilege");
            if (status == 5) throw new UnauthorizedAccessException($"无法读取安全描述符：{path}");
            throw new Win32Exception(checked((int)status), $"无法从句柄读取安全描述符（Win32={status}）：{path}");
        }
        try
        {
            uint len = GetSecurityDescriptorLength(sdPtr);
            if (len == 0) throw new IOException($"安全描述符长度无效：{path}");
            byte[] bytes = new byte[checked((int)len)];
            Marshal.Copy(sdPtr, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            LocalFree(sdPtr);
        }
    }

    private byte[] GetOrAddCanonicalDirectorySecurityFromHandle(string path, string root, ConcurrentDictionary<string, byte[]> cache)
    {
        if (cache.TryGetValue(path, out byte[]? known)) return known;
        var pending = new Stack<string>();
        byte[]? parent = null;
        string? current = path;
        while (current is not null)
        {
            if (cache.TryGetValue(current, out parent)) break;
            if (!PathIdentityService.IsWithin(current, root))
            {
                if (_identity.ReadDirectory(current, false).IsReparsePoint) throw new IOException($"ACL 父目录不是普通目录：{current}");
                using SafeFileHandle h = OpenForCapture(current);
                parent = GetSecurityBinaryFormFromHandle(h, current);
                parent = cache.GetOrAdd(current, parent);
                break;
            }
            pending.Push(current);
            current = Path.GetDirectoryName(current);
        }
        while (pending.TryPop(out current))
        {
            if (cache.TryGetValue(current, out byte[]? cached))
            {
                parent = cached;
                continue;
            }
            if (_identity.ReadDirectIfExists(current, false) is not { IsDirectory: true, IsReparsePoint: false })
                throw new IOException($"ACL 祖先不是普通目录：{current}");
            using SafeFileHandle h = OpenForCapture(current);
            byte[] descriptor = GetSecurityBinaryFormFromHandle(h, current);
            byte[] computed = parent is null ? descriptor : CanonicalAcl(descriptor, parent, true, true).DirectoryDescriptor!;
            parent = cache.GetOrAdd(current, computed);
        }
        return parent ?? throw new IOException("无法核对完整 ACL 父目录链。");
    }

    /// <summary>
    /// 直接从已打开句柄调用 GetFileInformationByHandleEx(FileStreamInfo) 读取备用数据流（ADS），
    /// 避免每个文件额外按路径调用 FindFirstStreamW 触发二次内核打开。
    /// </summary>
    internal static List<(string Name, long Length)>? ReadAlternateStreamsFromHandle(
        SafeFileHandle handle,
        string path,
        ref byte[] buffer)
    {
        while (true)
        {
            if (GetFileInformationByHandleEx(handle, FileStreamInfoClass, buffer, (uint)buffer.Length))
            {
                break;
            }

            int err = Marshal.GetLastWin32Error();
            if (err == 38) // ERROR_HANDLE_EOF：无任何数据流（常见于普通目录）
            {
                return null;
            }
            if (err == 234) // ERROR_MORE_DATA：流列表超过当前缓冲，倍增扩容
            {
                int nextSize = buffer.Length * 2;
                if (nextSize > 16 * 1024 * 1024)
                    throw new IOException($"对象 ADS 列表超过可安全读取上限：{path}");
                ArrayPool<byte>.Shared.Return(buffer);
                buffer = ArrayPool<byte>.Shared.Rent(nextSize);
                continue;
            }

            string detail = new Win32Exception(err).Message;
            throw new Win32Exception(err, $"无法枚举必需的 ADS（Win32={err}: {detail}）：{path}");
        }

        List<(string Name, long Length)>? streams = null;
        int offset = 0;
        while (offset + 24 <= buffer.Length)
        {
            uint nextEntryOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset, 4));
            uint streamNameByteLen = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset + 4, 4));
            long streamSize = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(offset + 8, 8));

            if (streamNameByteLen == 0)
            {
                if (nextEntryOffset == 0) break;
                offset += checked((int)nextEntryOffset);
                continue;
            }

            int nameStart = offset + 24;
            int byteLen = checked((int)streamNameByteLen);
            if (nameStart + byteLen > buffer.Length || (byteLen & 1) != 0)
                throw new IOException($"ADS 缓冲区解析越界：{path}");

            ReadOnlySpan<char> nameSpan = MemoryMarshal.Cast<byte, char>(buffer.AsSpan(nameStart, byteLen));
            if (!nameSpan.SequenceEqual("::$DATA"))
            {
                if (nameSpan.Length < 8 || nameSpan[0] != ':' || !nameSpan.EndsWith(":$DATA", StringComparison.Ordinal) || streamSize < 0)
                    throw new IOException($"无法核对的 ADS：{path} {new string(nameSpan)}");
                (streams ??= []).Add((new string(nameSpan), streamSize));
            }

            if (nextEntryOffset == 0) break;
            offset += checked((int)nextEntryOffset);
        }

        return streams;
    }

    internal static SafeAccessTokenHandle CreateSecurityPrivilegeToken()
    {
        using var current = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.Duplicate);
        if (!DuplicateTokenEx(current.AccessToken, 0x2C, IntPtr.Zero, 2, 2, out SafeAccessTokenHandle token))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法创建安全描述符读取令牌。");
        try
        {
            if (!LookupPrivilegeValueW(null, "SeSecurityPrivilege", out TokenLuid luid))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法定位 SeSecurityPrivilege。");
            var privileges = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 2 };
            bool adjusted = AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero);
            int error = Marshal.GetLastWin32Error();
            if (!adjusted || error != 0)
            {
                if (error == 1300) // ERROR_NOT_ALL_ASSIGNED
                    throw new PrivilegeNotHeldException("SeSecurityPrivilege");
                throw new Win32Exception(error, "无法启用 SeSecurityPrivilege。");
            }
            return token;
        }
        catch
        {
            token.Dispose();
            throw;
        }
    }

    internal sealed class DeletionAclCache
    {
        internal ConcurrentDictionary<string, byte[]> DirectorySecurity { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal ConcurrentDictionary<string, ConcurrentDictionary<ByteArrayKey, string>> FileSddlByParent { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal ConcurrentDictionary<string, ConcurrentDictionary<ByteArrayKey, string>> DirSddlByParent { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    internal Task<FileManifestEntry> CaptureDeletionEntryAsync(string path, string root, bool directory, VerificationMode mode, CancellationToken ct) =>
        CaptureEntryAsync(directory ? new DirectoryInfo(path) : new FileInfo(path), root, mode, null, FileShare.Read | FileShare.Delete, ct);

    /// <summary>
    /// 基于已锁定句柄的快速删除前核验：零祖先链重复打开 + 线程安全目录/文件 ACL 缓存，
    /// 在完整保留身份、属性、长度、时间、ACL、ADS 与哈希校验契约的前提下消除数万次冗余内核与 SDDL 转换。
    /// </summary>
    internal async Task<FileManifestEntry> CaptureDeletionEntryFromHandleAsync(
        Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        string path,
        string root,
        DirectoryIdentity rootIdentity,
        VerificationMode mode,
        DeletionAclCache aclCache,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var (id, linkCount, attributes, length, lastWriteUtc) = _identity.ReadMetadataFromHandle(
            handle, path, rootIdentity.VolumeGuid, rootIdentity.VolumeSerial, followLink: false);
        if (id.IsReparsePoint || (attributes & ~SupportedAttributes) != 0)
            throw new IOException($"存在无法安全保存或核对的重解析点/属性：{path} ({attributes})");
        bool directory = id.IsDirectory;
        string relative = path.Equals(root, StringComparison.OrdinalIgnoreCase) ? "" : Path.GetRelativePath(root, path);

        byte[] descriptor = GetSecurityBinaryFormFromHandle(handle, path);
        string parentPath = Path.GetDirectoryName(path) ?? throw new IOException("无法定位 ACL 父目录。");
        // 父链也使用原生句柄读取，避免 GetAccessControl(All) 恢复特权时禁用并发复用的模拟令牌。
        byte[] parentSecurity = GetOrAddCanonicalDirectorySecurityFromHandle(parentPath, root, aclCache.DirectorySecurity);
        var sddlTable = directory ? aclCache.DirSddlByParent : aclCache.FileSddlByParent;
        var parentCache = sddlTable.GetOrAdd(parentPath, static _ => new ConcurrentDictionary<ByteArrayKey, string>());
        string acl = parentCache.GetOrAdd(
            new ByteArrayKey(descriptor),
            _ => CanonicalAcl(descriptor, parentSecurity, directory, captureDescriptor: false).Sddl);

        List<AlternateStreamManifest>? streams = null;
        byte[] streamBuffer = ArrayPool<byte>.Shared.Rent(4096);
        List<(string Name, long Length)>? rawStreams;
        try
        {
            rawStreams = ReadAlternateStreamsFromHandle(handle, path, ref streamBuffer);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(streamBuffer);
        }
        if (rawStreams is not null)
        {
            streams = new List<AlternateStreamManifest>(rawStreams.Count);
            foreach (var stream in rawStreams)
            {
                ct.ThrowIfCancellationRequested();
                string? hash = mode == VerificationMode.ContentHash
                    ? await HashAsync(ToExtendedStreamPath(path, stream.Name), stream.Length, ct, FileShare.Read | FileShare.Delete).ConfigureAwait(false) : null;
                streams.Add(new AlternateStreamManifest(stream.Name, stream.Length, hash));
            }
            streams.Sort((a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));
        }
        string? contentHash = mode == VerificationMode.ContentHash && !directory
            ? await HashAsync(path, length, ct, FileShare.Read | FileShare.Delete).ConfigureAwait(false) : null;

        return new FileManifestEntry(relative, directory, length, lastWriteUtc,
            attributes, acl, streams?.ToArray() ?? [], contentHash, id, directory ? 1u : linkCount);
    }

    private async Task<FileManifestEntry> CaptureEntryAsync(FileSystemInfo info, string root, VerificationMode mode,
        Dictionary<string, byte[]>? directorySecurity, FileShare share, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var (id, linkCount) = _identity.ReadEntryWithLinkCount(info.FullName);
        FileAttributes attributes = info.Attributes;
        if (id.IsReparsePoint || (attributes & ~SupportedAttributes) != 0)
            throw new IOException($"存在无法安全保存或核对的重解析点/属性：{info.FullName} ({attributes})");
        bool directory = id.IsDirectory;
        long length = directory ? 0 : ((FileInfo)info).Length;
        string relative = info.FullName.Equals(root, StringComparison.OrdinalIgnoreCase) ? "" : Path.GetRelativePath(root, info.FullName);
        byte[] descriptor = GetSecurityBinaryForm(info.FullName, directory);
        string parentPath = Path.GetDirectoryName(info.FullName) ?? throw new IOException("无法定位 ACL 父目录。");
        byte[] parentSecurity = CanonicalDirectorySecurity(parentPath, root, directorySecurity);
        (string acl, byte[]? canonicalDirectory) = CanonicalAcl(descriptor, parentSecurity, directory, directory && directorySecurity is not null);
        if (canonicalDirectory is not null) directorySecurity![info.FullName] = canonicalDirectory;
        List<AlternateStreamManifest>? streams = null;
        foreach (var stream in EnumerateStreams(info.FullName))
        {
            ct.ThrowIfCancellationRequested();
            string? hash = mode == VerificationMode.ContentHash
                ? await HashAsync(ToExtendedStreamPath(info.FullName, stream.Name), stream.Length, ct, share).ConfigureAwait(false) : null;
            (streams ??= []).Add(new AlternateStreamManifest(stream.Name, stream.Length, hash));
        }
        streams?.Sort((a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));
        string? contentHash = mode == VerificationMode.ContentHash && !directory
            ? await HashAsync(info.FullName, length, ct, share).ConfigureAwait(false) : null;
        var entry = new FileManifestEntry(relative, directory, length, info.LastWriteTimeUtc,
            attributes, acl, streams?.ToArray() ?? [], contentHash, id, directory ? 1u : linkCount);
        _identity.RequireSame(info.FullName, id);
        return entry;
    }

    internal static bool SameEntry(FileManifestEntry expected, FileManifestEntry actual, bool identity, bool writeTime = true, bool checkHash = true) =>
        expected.IsDirectory == actual.IsDirectory && expected.Length == actual.Length
        && (!writeTime || expected.LastWriteTimeUtc == actual.LastWriteTimeUtc) && expected.Attributes == actual.Attributes
        && (expected.AclSddl == actual.AclSddl || (!identity && expected.RelativePath.Length == 0
            && RootSecuritySnapshot.Create(expected.AclSddl).GetSddlForm(SecuritySections) == actual.AclSddl))
        && (!checkHash || expected.Hash == actual.Hash)
        && (checkHash
            ? expected.AlternateStreams.SequenceEqual(actual.AlternateStreams)
            : expected.AlternateStreams.Length == actual.AlternateStreams.Length
              && expected.AlternateStreams.Zip(actual.AlternateStreams).All(pair =>
                  pair.First.Name == pair.Second.Name && pair.First.Length == pair.Second.Length))
        && (!identity || expected.Identity == actual.Identity);

    /// <summary>
    /// 判断异常是否可由核对摘要承载：同步 Parallel.ForEach 会把工作线程的 I/O 异常聚合为 AggregateException，
    /// 只有全部由可预期 I/O 异常组成的聚合才转换为失败摘要；取消与任何未知异常继续向上抛出，避免掩盖真实故障。
    /// </summary>
    internal static bool TryGetExpectedVerificationFailure(Exception ex, out string message)
    {
        if (ex is AggregateException aggregate)
        {
            var inner = aggregate.Flatten().InnerExceptions;
            if (inner.Count == 0) { message = ""; return false; }
            foreach (Exception item in inner)
            {
                if (item is not (IOException or UnauthorizedAccessException or Win32Exception))
                {
                    message = "";
                    return false;
                }
            }
            message = inner.Count == 1 ? inner[0].Message : $"{inner[0].Message}（并行失败 {inner.Count} 项）";
            return true;
        }
        if (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            message = ex.Message;
            return true;
        }
        message = "";
        return false;
    }

    public Task<VerificationSummary> VerifyAsync(FileManifest sourceBefore, string sourceRoot, string targetRoot,
        VerificationMode mode, CancellationToken ct) =>
        VerifyAsync(sourceBefore, sourceRoot, targetRoot, mode, ct, progress: null);

    public async Task<VerificationSummary> VerifyAsync(FileManifest sourceBefore, string sourceRoot, string targetRoot,
        VerificationMode mode, CancellationToken ct, Action<int, int>? progress)
    {
        if (sourceBefore.Mode != mode) throw new ArgumentException("清单与核对级别不一致。", nameof(mode));
        var mismatches = new List<string>();
        try
        {
            int expectedSingle = Math.Max(1, sourceBefore.Entries.Count);
            int sourceDone = 0, targetDone = 0;
            int sourceTotal = expectedSingle, targetTotal = expectedSingle;

            void ReportCombined()
            {
                if (progress is null) return;
                int done = Volatile.Read(ref sourceDone) + Volatile.Read(ref targetDone);
                int total = Math.Max(1, Volatile.Read(ref sourceTotal) + Volatile.Read(ref targetTotal));
                progress(Math.Min(done, total), total);
            }

            // 源目录与目标目录通常位于不同物理卷且为纯只读校验，并行采集可接近翻倍提速
            Task<FileManifest> sourceTask = CaptureAsync(sourceRoot, mode, ct, (d, t) =>
            {
                Volatile.Write(ref sourceDone, d);
                if (t > 0) Volatile.Write(ref sourceTotal, t);
                ReportCombined();
            });
            Task<FileManifest> targetTask = CaptureAsync(targetRoot, mode, ct, (d, t) =>
            {
                Volatile.Write(ref targetDone, d);
                if (t > 0) Volatile.Write(ref targetTotal, t);
                ReportCombined();
            });

            await Task.WhenAll(sourceTask, targetTask).ConfigureAwait(false);
            FileManifest sourceAfter = await sourceTask.ConfigureAwait(false);
            FileManifest target = await targetTask.ConfigureAwait(false);
            if (sourceAfter.RootIdentity != sourceBefore.RootIdentity) mismatches.Add("源实体身份变化。");
            Compare(sourceBefore, sourceAfter, true, "源在复制期间变化", mismatches);
            Compare(sourceBefore, target, false, "目标核对失败", mismatches);
        }
        catch (Exception ex) when (TryGetExpectedVerificationFailure(ex, out string failure))
        {
            mismatches.Add($"无法完成必要核对：{failure}");
        }
        return new VerificationSummary { Mode = mode, IsMatch = mismatches.Count == 0, Mismatches = mismatches.ToArray() };
    }

    public sealed record ManifestHardLinkGroup(string PrimaryRelativePath, string[] SecondaryRelativePaths);

    public sealed record ManifestHardLinkAnalysis(
        ManifestHardLinkGroup[] InternalGroups,
        string[] ExternalHardLinkRelativePaths)
    {
        public bool HasExternalHardLinks => ExternalHardLinkRelativePaths.Length > 0;
        public bool HasInternalHardLinks => InternalGroups.Length > 0;
    }

    /// <summary>
    /// 实时分析文件清单中的硬链接拓扑：验证所有硬链接组是否完全闭环在当前清单内部。
    /// </summary>
    public static ManifestHardLinkAnalysis AnalyzeManifestHardLinks(FileManifest manifest)
    {
        var byFileId = new Dictionary<(string VolumeGuid, ulong FileId), List<FileManifestEntry>>();
        foreach (FileManifestEntry entry in manifest.Entries.Values)
        {
            if (entry.IsDirectory) continue;
            if (entry.LinkCount <= 1 && !byFileId.ContainsKey((entry.Identity.VolumeGuid, entry.Identity.FileId)))
            {
                // 仍然登记以避免极端情况下 LinkCount 读为 1 但同 FileId 重复出现
            }

            var key = (entry.Identity.VolumeGuid, entry.Identity.FileId);
            if (!byFileId.TryGetValue(key, out List<FileManifestEntry>? list))
            {
                list = [];
                byFileId[key] = list;
            }
            list.Add(entry);
        }

        var internalGroups = new List<ManifestHardLinkGroup>();
        var externalPaths = new List<string>();

        foreach (List<FileManifestEntry> group in byFileId.Values)
        {
            uint expectedLinks = 1;
            foreach (FileManifestEntry e in group)
            {
                if (e.LinkCount > expectedLinks) expectedLinks = e.LinkCount;
            }

            if (expectedLinks <= 1 && group.Count <= 1) continue;

            group.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));
            if (group.Count < expectedLinks)
            {
                foreach (FileManifestEntry e in group)
                {
                    externalPaths.Add(e.RelativePath);
                }
            }
            else
            {
                internalGroups.Add(new ManifestHardLinkGroup(
                    group[0].RelativePath,
                    group.Skip(1).Select(e => e.RelativePath).ToArray()));
            }
        }

        return new ManifestHardLinkAnalysis(internalGroups.ToArray(), externalPaths.ToArray());
    }

    internal static void Compare(FileManifest expected, FileManifest actual, bool compareIdentity,
        string scope, List<string> mismatches)
    {
        int diagnosticsChars = 0;
        bool diagnosticsTruncated = false;
        void AddDiagnostic(string line)
        {
            if (diagnosticsTruncated) return;
            if (diagnosticsChars + line.Length > DiagnosticTextCharLimit && diagnosticsChars > 0)
            {
                diagnosticsTruncated = true;
                mismatches.Add($"{scope}：诊断文本超过 {DiagnosticTextCharLimit / 1024} KiB 上限，其余不一致已省略（不影响核对结论）。");
                return;
            }
            diagnosticsChars += line.Length;
            mismatches.Add(line);
        }

        foreach (var pair in expected.Entries)
        {
            if (!actual.Entries.TryGetValue(pair.Key, out FileManifestEntry? found))
            {
                AddDiagnostic($"{scope}：缺少 {EntryLabel(pair.Key)}");
                continue;
            }
            FileManifestEntry item = pair.Value;
            // 成功路径只做 SameEntry 比较，不展开逐字段细节。
            if (SameEntry(item, found, compareIdentity)) continue;
            AppendEntryMismatches(scope, item, found, compareIdentity, AddDiagnostic);
        }
        foreach (string path in actual.Entries.Keys)
            if (!expected.Entries.ContainsKey(path)) AddDiagnostic($"{scope}：出现未知额外项 {EntryLabel(path)}");

        // 核对目标盘内部硬链接拓扑：确保源中共享同一 FileId 的内部硬链接组在目标卷上仍然共享同一 FileId（未被拆成独立副本）
        if (!compareIdentity)
        {
            VerifyHardLinkTopology(expected, actual, scope, mismatches);
        }
    }

    private static string EntryLabel(string relativePath) => relativePath.Length == 0 ? "根目录" : relativePath;

    private static string TruncateDiagnostic(string text, int limit) =>
        text.Length <= limit ? text : text[..limit] + $"…（截断，原长 {text.Length} 字符）";

    private static void AppendEntryMismatches(string scope, FileManifestEntry expected, FileManifestEntry actual,
        bool compareIdentity, Action<string> addDiagnostic)
    {
        string label = TruncateDiagnostic(EntryLabel(expected.RelativePath), DiagnosticPathCharLimit);
        void Add(string field, string expectedText, string actualText) =>
            addDiagnostic($"{scope}：{label}：{field} 预期 " +
                $"{TruncateDiagnostic(expectedText, DiagnosticValueCharLimit)}；实际 " +
                $"{TruncateDiagnostic(actualText, DiagnosticValueCharLimit)}");

        if (expected.IsDirectory != actual.IsDirectory)
            Add("类型", expected.IsDirectory ? "目录" : "文件", actual.IsDirectory ? "目录" : "文件");
        if (expected.Length != actual.Length)
            Add("长度", expected.Length.ToString(), actual.Length.ToString());
        // DateTime 相等只比较 Ticks，这里原样输出 Ticks，避免格式化精度丢失。
        if (expected.LastWriteTimeUtc != actual.LastWriteTimeUtc)
            Add("最后写入时间(UTC ticks)", expected.LastWriteTimeUtc.Ticks.ToString(), actual.LastWriteTimeUtc.Ticks.ToString());
        if (expected.Attributes != actual.Attributes)
            Add("属性", FormatAttributes(expected.Attributes), FormatAttributes(actual.Attributes));
        if (expected.Hash != actual.Hash)
            Add("内容 SHA-256", expected.Hash ?? "未采集", actual.Hash ?? "未采集");
        if (!expected.AlternateStreams.SequenceEqual(actual.AlternateStreams))
            Add("备用数据流", FormatStreams(expected.AlternateStreams), FormatStreams(actual.AlternateStreams));
        if (compareIdentity && expected.Identity != actual.Identity)
            Add("身份", FormatIdentity(expected.Identity), FormatIdentity(actual.Identity));

        AppendAclMismatches(scope, label, expected, actual, compareIdentity, addDiagnostic);
    }

    private static string FormatAttributes(FileAttributes attributes) => $"{attributes} ({(int)attributes})";

    private static string FormatStreams(AlternateStreamManifest[] streams)
    {
        if (streams.Length == 0) return "无";
        var parts = new string[streams.Length];
        for (int i = 0; i < streams.Length; i++)
        {
            AlternateStreamManifest stream = streams[i];
            parts[i] = $"{stream.Name}(长度={stream.Length},SHA-256={stream.Hash ?? "未采集"})";
        }
        return string.Join(", ", parts);
    }

    private static string FormatIdentity(DirectoryIdentity identity) =>
        $"卷={identity.VolumeGuid},序列={identity.VolumeSerial},FileId={identity.FileId},重解析点={identity.IsReparsePoint},目录={identity.IsDirectory}";

    private static void AppendAclMismatches(string scope, string label, FileManifestEntry expected,
        FileManifestEntry actual, bool compareIdentity, Action<string> addDiagnostic)
    {
        if (string.Equals(expected.AclSddl, actual.AclSddl, StringComparison.Ordinal)) return;

        // 与 SameEntry 完全一致的根目录允许变换：目标侧冻结继承边界后可与源根目录 ACL 等价。
        string effectiveExpected = expected.AclSddl;
        bool rootCanonicalized = !compareIdentity && expected.RelativePath.Length == 0;
        if (rootCanonicalized)
            effectiveExpected = RootSecuritySnapshot.Create(expected.AclSddl).GetSddlForm(SecuritySections);
        if (string.Equals(effectiveExpected, actual.AclSddl, StringComparison.Ordinal)) return;

        if (rootCanonicalized)
            addDiagnostic($"{scope}：{label}：ACL 预期（根目录继承边界规范后） {TruncateDiagnostic(effectiveExpected, DiagnosticValueCharLimit)}");
        else
            addDiagnostic($"{scope}：{label}：ACL 预期 {TruncateDiagnostic(effectiveExpected, DiagnosticValueCharLimit)}");
        if (rootCanonicalized)
            addDiagnostic($"{scope}：{label}：ACL 原始预期 {TruncateDiagnostic(expected.AclSddl, DiagnosticValueCharLimit)}");
        addDiagnostic($"{scope}：{label}：ACL 实际 {TruncateDiagnostic(actual.AclSddl, DiagnosticValueCharLimit)}");

        RawSecurityDescriptor expectedDescriptor;
        RawSecurityDescriptor actualDescriptor;
        try
        {
            expectedDescriptor = new RawSecurityDescriptor(effectiveExpected);
            actualDescriptor = new RawSecurityDescriptor(actual.AclSddl);
        }
        catch (ArgumentException)
        {
            // SDDL 无法解析时上面的完整预期/实际字符串已经保留了差异（超出上限的部分带截断标记）。
            return;
        }

        void AddAcl(string field, string expectedText, string actualText)
        {
            if (!string.Equals(expectedText, actualText, StringComparison.Ordinal))
                addDiagnostic($"{scope}：{label}：ACL {field} 预期 " +
                    $"{TruncateDiagnostic(expectedText, DiagnosticValueCharLimit)}；实际 " +
                    $"{TruncateDiagnostic(actualText, DiagnosticValueCharLimit)}");
        }

        AddAcl("Owner", expectedDescriptor.Owner?.Value ?? "未设置", actualDescriptor.Owner?.Value ?? "未设置");
        AddAcl("Group", expectedDescriptor.Group?.Value ?? "未设置", actualDescriptor.Group?.Value ?? "未设置");
        AddAcl("控制标志", FormatControlFlags(expectedDescriptor.ControlFlags), FormatControlFlags(actualDescriptor.ControlFlags));
        AddAcl("DACL",
            FormatAcl(expectedDescriptor.DiscretionaryAcl, system: false),
            FormatAcl(actualDescriptor.DiscretionaryAcl, system: false));
        AddAcl("SACL",
            FormatAcl(expectedDescriptor.SystemAcl, system: true),
            FormatAcl(actualDescriptor.SystemAcl, system: true));
    }

    private static string FormatControlFlags(ControlFlags flags) => $"{flags} (0x{(int)flags:X})";

    private static string FormatAcl(RawAcl? acl, bool system)
    {
        if (acl is null) return "未设置(NULL)";
        if (acl.Count == 0) return "空";
        var parts = new string[acl.Count];
        for (int i = 0; i < acl.Count; i++) parts[i] = FormatAce(acl[i], system);
        return string.Join(" ", parts);
    }

    private static string FormatAce(GenericAce ace, bool system)
    {
        try
        {
            var single = new RawAcl(ace is ObjectAce ? GenericAcl.AclRevisionDS : GenericAcl.AclRevision, 1);
            single.InsertAce(0, ace);
            var descriptor = new RawSecurityDescriptor(
                system ? ControlFlags.SystemAclPresent : ControlFlags.DiscretionaryAclPresent,
                null, null, system ? single : null, system ? null : single);
            string sddl = descriptor.GetSddlForm(system ? AccessControlSections.Audit : AccessControlSections.Access);
            int colon = sddl.IndexOf(':');
            return colon >= 0 ? sddl[(colon + 1)..].Trim() : sddl.Trim();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            byte[] binary = new byte[ace.BinaryLength];
            ace.GetBinaryForm(binary, 0);
            return $"ACE类型={(int)ace.AceType},标志={(int)ace.AceFlags},二进制={Convert.ToHexString(binary)}";
        }
    }

    public static void VerifyHardLinkTopology(FileManifest expected, FileManifest actual, string scope, List<string> mismatches)
    {
        ManifestHardLinkAnalysis expectedHardLinks = AnalyzeManifestHardLinks(expected);
        foreach (ManifestHardLinkGroup group in expectedHardLinks.InternalGroups)
        {
            if (!actual.Entries.TryGetValue(group.PrimaryRelativePath, out FileManifestEntry? primaryActual))
                continue;
            foreach (string secPath in group.SecondaryRelativePaths)
            {
                if (!actual.Entries.TryGetValue(secPath, out FileManifestEntry? secActual))
                    continue;
                if (secActual.Identity.VolumeGuid != primaryActual.Identity.VolumeGuid
                    || secActual.Identity.FileId != primaryActual.Identity.FileId)
                {
                    mismatches.Add($"{scope}：内部硬链接未保持共享身份（{secPath} 与 {group.PrimaryRelativePath} 指向不同底层实体）");
                }
            }
        }
    }

    private static string ToExtendedStreamPath(string path, string streamName) =>
        SafeFileOperations.ToExtendedPath(path) + streamName[..^6];

    private static byte[] GetDirectorySecurityBinaryForm(string path) =>
        new DirectoryInfo(SafeFileOperations.ToExtendedPath(path)).GetAccessControl(SecuritySections).GetSecurityDescriptorBinaryForm();

    private static byte[] GetFileSecurityBinaryForm(string path) =>
        new FileInfo(SafeFileOperations.ToExtendedPath(path)).GetAccessControl(SecuritySections).GetSecurityDescriptorBinaryForm();

    private static byte[] GetSecurityBinaryForm(string path, bool directory) =>
        directory ? GetDirectorySecurityBinaryForm(path) : GetFileSecurityBinaryForm(path);

    private static async Task<string> HashAsync(string path, long expectedLength, CancellationToken ct, FileShare share = FileShare.Read)
    {
        await using var input = new FileStream(SafeFileOperations.ToExtendedPath(path), FileMode.Open, FileAccess.Read, share,
            1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length != expectedLength) throw new IOException($"读取内容前长度已经变化：{path}");
        byte[] digest = await SHA256.HashDataAsync(input, ct).ConfigureAwait(false);
        if (input.Length != expectedLength) throw new IOException($"读取内容期间长度变化：{path}");
        return Convert.ToHexString(digest);
    }

    private byte[] CanonicalDirectorySecurity(string path, string root, Dictionary<string, byte[]>? cache)
    {
        if (cache is not null && cache.TryGetValue(path, out byte[]? known)) return known;
        // 继承语义取决于父目录，不能混用原始和规范化后的父描述符。
        var pending = new Stack<string>();
        byte[]? parent = null;
        string? current = path;
        while (current is not null)
        {
            if (cache is not null && cache.TryGetValue(current, out parent)) break;
            if (!PathIdentityService.IsWithin(current, root))
            {
                if (_identity.ReadDirectory(current, false).IsReparsePoint) throw new IOException($"ACL 父目录不是普通目录：{current}");
                parent = GetDirectorySecurityBinaryForm(current);
                cache?.Add(current, parent);
                break;
            }
            pending.Push(current);
            current = Path.GetDirectoryName(current);
        }
        while (pending.TryPop(out current))
        {
            if (_identity.ReadDirectory(current, false).IsReparsePoint) throw new IOException($"ACL 祖先不是普通目录：{current}");
            byte[] descriptor = GetDirectorySecurityBinaryForm(current);
            parent = parent is null ? descriptor : CanonicalAcl(descriptor, parent, true, true).DirectoryDescriptor!;
            cache?.Add(current, parent);
        }
        return parent ?? throw new IOException("无法核对完整 ACL 父目录链。");
    }

    private static (string Sddl, byte[]? DirectoryDescriptor) CanonicalAcl(byte[] descriptor, byte[] parent, bool directory, bool captureDescriptor)
    {
        // 由 Windows 转为等价继承格式，不把旧式/自动继承布局误当成权限变化。
        // 保留 Owner、Group、所有 ACE 与审计信息；不手工删除或排序访问规则。
        var mapping = new GenericMapping { Read = 0x120089, Write = 0x120116, Execute = 0x1200A0, All = 0x1F01FF };
        if (!ConvertToAutoInheritPrivateObjectSecurity(parent, descriptor, out IntPtr converted,
                IntPtr.Zero, directory, ref mapping))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法核对 ACL 的等价继承格式。");
        try
        {
            if (!ConvertSecurityDescriptorToStringSecurityDescriptorW(converted, 1, 0xF, out IntPtr text, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法生成完整 ACL 摘要。");
            try
            {
                string sddl = Marshal.PtrToStringUni(text) ?? throw new IOException("ACL 摘要缺失。");
                byte[]? canonical = null;
                if (captureDescriptor)
                {
                    uint length = GetSecurityDescriptorLength(converted);
                    if (length == 0) throw new IOException("规范化 ACL 描述符无效。");
                    canonical = new byte[checked((int)length)];
                    Marshal.Copy(converted, canonical, 0, canonical.Length);
                }
                return (sddl, canonical);
            }
            finally { LocalFree(text); }
        }
        finally { DestroyPrivateObjectSecurity(ref converted); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GenericMapping { public uint Read, Write, Execute, All; }

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertToAutoInheritPrivateObjectSecurity(byte[] parent, byte[] current,
        out IntPtr converted, IntPtr objectType, [MarshalAs(UnmanagedType.U1)] bool directory, ref GenericMapping mapping);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSecurityDescriptorToStringSecurityDescriptorW(IntPtr descriptor, uint revision,
        uint information, out IntPtr text, out uint length);
    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyPrivateObjectSecurity(ref IntPtr descriptor);
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr memory);

    internal static IEnumerable<(string Name, long Length)> EnumerateStreams(string path)
    {
        IntPtr handle = FindFirstStreamW(SafeFileOperations.ToExtendedPath(path), 0, out StreamData data, 0);
        if (handle == new IntPtr(-1))
        {
            int error = Marshal.GetLastWin32Error();
            if (error == 38) yield break;
            string detail = new Win32Exception(error).Message;
            throw new Win32Exception(error, $"无法枚举必需的 ADS（Win32={error}: {detail}）：{path}");
        }
        try
        {
            do
            {
                if (data.Name != "::$DATA")
                {
                    if (!data.Name.StartsWith(':') || !data.Name.EndsWith(":$DATA", StringComparison.Ordinal) || data.Size < 0)
                        throw new IOException($"无法核对的 ADS：{path} {data.Name}");
                    yield return (data.Name, data.Size);
                }
            } while (FindNextStreamW(handle, out data));
            int error = Marshal.GetLastWin32Error();
            if (error != 38)
            {
                string detail = new Win32Exception(error).Message;
                throw new Win32Exception(error, $"ADS 枚举未完成（Win32={error}: {detail}）：{path}");
            }
        }
        finally { FindClose(handle); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StreamData
    {
        public long Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string Name;
    }

    private const uint FileReadAttributes = 0x00000080U;
    private const uint ReadControl = 0x00020000U;
    private const uint AccessSystemSecurity = 0x01000000U;
    private const uint FileShareAll = 7U;
    private const uint OpenExisting = 3U;
    private const uint BackupAndNoReparse = 0x02200000U;
    private const int SeFileObject = 1;
    private const uint AllSecurityInfo = 0x0000000FU;
    private const int FileStreamInfoClass = 7;

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenLuid { public uint LowPart; public int HighPart; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges { public uint Count; public TokenLuid Luid; public uint Attributes; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int fileInformationClass, byte[] fileInformation, uint bufferSize);
    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint GetSecurityInfo(SafeFileHandle handle, int objectType, uint securityInfo,
        out IntPtr sidOwner, out IntPtr sidGroup, out IntPtr dacl, out IntPtr sacl, out IntPtr securityDescriptor);
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(SafeAccessTokenHandle existing, uint access, IntPtr attributes,
        int impersonationLevel, int tokenType, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out TokenLuid luid);
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, [MarshalAs(UnmanagedType.Bool)] bool disableAll,
        ref TokenPrivileges privileges, uint length, IntPtr previous, IntPtr returnedLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr FindFirstStreamW(string fileName, int infoLevel, out StreamData data, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindNextStreamW(IntPtr handle, out StreamData data);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);
}
