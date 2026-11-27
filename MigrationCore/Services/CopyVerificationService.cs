using System.Buffers;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MigrationCore.Models;
using MigrationCore.Services.Scanning;

namespace MigrationCore.Services;

public sealed class CopyVerificationService
{
    private const AccessControlSections SecuritySections = AccessControlSections.All;
    private const FileAttributes SupportedAttributes = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System
        | FileAttributes.Archive | FileAttributes.Normal | FileAttributes.Temporary | FileAttributes.NotContentIndexed | FileAttributes.Directory;
    private readonly PathIdentityService _identity = new();

    private readonly record struct EnumeratedDirectory(string FullPath, string RelativePath, string ParentPath, ulong EnumFileId);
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
        var directories = new List<EnumeratedDirectory>(64)
        {
            new(root, "", rootParentPath, rootIdentity.FileId)
        };
        var files = new List<EnumeratedFile>(256);
        var seenRelativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "" };

        // 阶段 1：通过 Win32 GetFileInformationByHandleEx(FileIdBothDirectoryInfo) 64KiB 批量枚举目录树（严格 OPEN_REPARSE_POINT 不跟随符号链接）
        byte[] enumBuffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var batchBuffer = new List<ParsedDirEntrySlice>(256);
        var dirQueue = new Queue<(string FullPath, string RelativePath)>();
        dirQueue.Enqueue((root, ""));
        try
        {
            while (dirQueue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                (string currentDir, string currentRel) = dirQueue.Dequeue();
                string? unsupportedError = null;
                string? duplicateError = null;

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
                            if (!seenRelativePaths.Add(childRel))
                            {
                                duplicateError ??= $"相对路径存在大小写歧义：{childRel}";
                                return;
                            }

                            if (slice.IsDirectory)
                            {
                                directories.Add(new EnumeratedDirectory(childFull, childRel, currentDir, slice.FileId));
                                dirQueue.Enqueue((childFull, childRel));
                            }
                            else
                            {
                                files.Add(new EnumeratedFile(childFull, childRel, currentDir, slice.LogicalBytes, slice.LastWriteUtcTicks, slice.FileId));
                            }
                        }
                    },
                    ct);

                if (unsupportedError is not null) throw new IOException(unsupportedError);
                if (duplicateError is not null) throw new IOException(duplicateError);
                if (enumStatus == DirectoryEnumStatus.Cancelled) ct.ThrowIfCancellationRequested();
                if (enumStatus == DirectoryEnumStatus.AccessDenied) throw new UnauthorizedAccessException($"无法访问目录：{currentDir}");
                if (enumStatus != DirectoryEnumStatus.Ok) throw new IOException($"无法完整枚举目录（{enumStatus}）：{currentDir}");
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(enumBuffer);
        }

        int totalItems = directories.Count + files.Count;
        int processedItems = 0;
        progress?.Invoke(0, totalItems);

        var entries = new Dictionary<string, FileManifestEntry>(totalItems, StringComparer.OrdinalIgnoreCase);
        var directorySecurity = new Dictionary<string, byte[]>(directories.Count + 1, StringComparer.OrdinalIgnoreCase);
        // 仅在根父目录做一次祖先链 ACL 预热，避免每个子项重复回溯盘符祖先
        _ = CanonicalDirectorySecurity(rootParentPath, root, directorySecurity);

        // 阶段 2：按 BFS 自顶向下采集全部目录的规范化 ACL、身份与 ADS（父目录规范 ACL 必然先于子目录就绪）
        var dirAclCache = new Dictionary<string, Dictionary<ByteArrayKey, (string Sddl, byte[] Canonical)>>(StringComparer.OrdinalIgnoreCase);
        foreach (EnumeratedDirectory dir in directories)
        {
            ct.ThrowIfCancellationRequested();
            byte[] descriptor = new DirectoryInfo(dir.FullPath).GetAccessControl(SecuritySections).GetSecurityDescriptorBinaryForm();
            byte[] parentSecurity = directorySecurity[dir.ParentPath];

            string acl;
            byte[] canonicalDirectory;
            if (!dirAclCache.TryGetValue(dir.ParentPath, out var parentDirCache))
            {
                parentDirCache = new Dictionary<ByteArrayKey, (string, byte[])>();
                dirAclCache[dir.ParentPath] = parentDirCache;
            }
            var aclKey = new ByteArrayKey(descriptor);
            if (parentDirCache.TryGetValue(aclKey, out var cachedDirAcl))
            {
                acl = cachedDirAcl.Sddl;
                canonicalDirectory = cachedDirAcl.Canonical;
            }
            else
            {
                (acl, byte[]? canonical) = CanonicalAcl(descriptor, parentSecurity, directory: true, captureDescriptor: true);
                canonicalDirectory = canonical!;
                parentDirCache[aclKey] = (acl, canonicalDirectory);
            }
            directorySecurity[dir.FullPath] = canonicalDirectory;

            List<AlternateStreamManifest>? streams = null;
            foreach (var stream in EnumerateStreams(dir.FullPath))
            {
                ct.ThrowIfCancellationRequested();
                string? hash = mode == VerificationMode.ContentHash
                    ? await HashAsync(dir.FullPath + stream.Name[..^6], stream.Length, ct, FileShare.Read).ConfigureAwait(false) : null;
                (streams ??= []).Add(new AlternateStreamManifest(stream.Name, stream.Length, hash));
            }
            streams?.Sort((a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));

            var (id, _, attributes, _, lastWriteUtc) = _identity.ReadDirectMetadataWithLinkCount(
                dir.FullPath, rootIdentity.VolumeGuid, rootIdentity.VolumeSerial, followLink: false);
            if (id.IsReparsePoint || !id.IsDirectory || (attributes & ~SupportedAttributes) != 0)
                throw new IOException($"存在无法安全保存或核对的重解析点/属性：{dir.FullPath} ({attributes})");
            if (dir.EnumFileId != 0 && id.FileId != dir.EnumFileId)
                throw new IOException($"目录身份在核对期间变化：{dir.FullPath}");

            entries[dir.RelativePath] = new FileManifestEntry(
                dir.RelativePath, true, 0, lastWriteUtc, attributes, acl,
                streams?.ToArray() ?? [], null, id, 1u);

            int done = Interlocked.Increment(ref processedItems);
            if (done % 64 == 0 || done == totalItems) progress?.Invoke(done, totalItems);
        }

        // 阶段 3：多线程并发采集全部文件元数据（跳过冗余祖先链重复打开 + 同父目录原始安全描述符 SDDL 缓存）
        if (files.Count > 0)
        {
            StorageMediaKind media = StorageMediaDetector.Detect(root[..3]);
            int maxWorkers = media == StorageMediaKind.Hdd ? 2 : Math.Clamp(Environment.ProcessorCount, 2, 8);
            var fileResults = new FileManifestEntry[files.Count];
            var fileAclCache = new ConcurrentDictionary<string, ConcurrentDictionary<ByteArrayKey, string>>(StringComparer.OrdinalIgnoreCase);

            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = maxWorkers,
                CancellationToken = ct
            };

            await Parallel.ForEachAsync(Enumerable.Range(0, files.Count), parallelOptions, async (index, token) =>
            {
                EnumeratedFile file = files[index];
                token.ThrowIfCancellationRequested();

                byte[] descriptor = new FileInfo(file.FullPath).GetAccessControl(SecuritySections).GetSecurityDescriptorBinaryForm();
                byte[] parentSecurity = directorySecurity[file.ParentPath];
                var parentCache = fileAclCache.GetOrAdd(file.ParentPath, static _ => new ConcurrentDictionary<ByteArrayKey, string>());
                var aclKey = new ByteArrayKey(descriptor);
                string acl = parentCache.GetOrAdd(aclKey, _ => CanonicalAcl(descriptor, parentSecurity, directory: false, captureDescriptor: false).Sddl);

                List<AlternateStreamManifest>? streams = null;
                foreach (var stream in EnumerateStreams(file.FullPath))
                {
                    token.ThrowIfCancellationRequested();
                    string? hash = mode == VerificationMode.ContentHash
                        ? await HashAsync(file.FullPath + stream.Name[..^6], stream.Length, token, FileShare.Read).ConfigureAwait(false) : null;
                    (streams ??= []).Add(new AlternateStreamManifest(stream.Name, stream.Length, hash));
                }
                streams?.Sort((a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));

                var (id, linkCount, attributes, length, lastWriteUtc) = _identity.ReadDirectMetadataWithLinkCount(
                    file.FullPath, rootIdentity.VolumeGuid, rootIdentity.VolumeSerial, followLink: false);
                if (id.IsReparsePoint || id.IsDirectory || (attributes & ~SupportedAttributes) != 0)
                    throw new IOException($"存在无法安全保存或核对的重解析点/属性：{file.FullPath} ({attributes})");
                if (file.EnumFileId != 0 && id.FileId != file.EnumFileId)
                    throw new IOException($"文件身份在核对期间变化：{file.FullPath}");
                if (length != file.Length || lastWriteUtc.Ticks != file.LastWriteUtcTicks)
                    throw new IOException($"文件元数据在核对期间变化：{file.FullPath}");

                string? contentHash = null;
                if (mode == VerificationMode.ContentHash)
                {
                    contentHash = await HashAsync(file.FullPath, length, token, FileShare.Read).ConfigureAwait(false);
                    _identity.RequireSameDirect(file.FullPath, id, rootIdentity.VolumeGuid, rootIdentity.VolumeSerial);
                }
                else if (file.EnumFileId == 0)
                {
                    _identity.RequireSameDirect(file.FullPath, id, rootIdentity.VolumeGuid, rootIdentity.VolumeSerial);
                }

                fileResults[index] = new FileManifestEntry(
                    file.RelativePath, false, length, lastWriteUtc, attributes, acl,
                    streams?.ToArray() ?? [], contentHash, id, linkCount);

                int done = Interlocked.Increment(ref processedItems);
                if (done % 64 == 0 || done == totalItems) progress?.Invoke(done, totalItems);
            }).ConfigureAwait(false);

            for (int i = 0; i < fileResults.Length; i++)
            {
                FileManifestEntry entry = fileResults[i];
                entries[entry.RelativePath] = entry;
            }
        }

        _identity.RequireSame(root, rootIdentity);
        progress?.Invoke(totalItems, totalItems);
        return new FileManifest(root, rootIdentity, mode, entries);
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

        FileSystemSecurity security = directory
            ? new DirectoryInfo(path).GetAccessControl(SecuritySections)
            : new FileInfo(path).GetAccessControl(SecuritySections);
        byte[] descriptor = security.GetSecurityDescriptorBinaryForm();
        string parentPath = Path.GetDirectoryName(path) ?? throw new IOException("无法定位 ACL 父目录。");
        byte[] parentSecurity = GetOrAddCanonicalDirectorySecurity(parentPath, root, aclCache.DirectorySecurity);
        var sddlTable = directory ? aclCache.DirSddlByParent : aclCache.FileSddlByParent;
        var parentCache = sddlTable.GetOrAdd(parentPath, static _ => new ConcurrentDictionary<ByteArrayKey, string>());
        string acl = parentCache.GetOrAdd(
            new ByteArrayKey(descriptor),
            _ => CanonicalAcl(descriptor, parentSecurity, directory, captureDescriptor: false).Sddl);

        List<AlternateStreamManifest>? streams = null;
        foreach (var stream in EnumerateStreams(path))
        {
            ct.ThrowIfCancellationRequested();
            string? hash = mode == VerificationMode.ContentHash
                ? await HashAsync(path + stream.Name[..^6], stream.Length, ct, FileShare.Read | FileShare.Delete).ConfigureAwait(false) : null;
            (streams ??= []).Add(new AlternateStreamManifest(stream.Name, stream.Length, hash));
        }
        streams?.Sort((a, b) => StringComparer.Ordinal.Compare(a.Name, b.Name));
        string? contentHash = mode == VerificationMode.ContentHash && !directory
            ? await HashAsync(path, length, ct, FileShare.Read | FileShare.Delete).ConfigureAwait(false) : null;

        return new FileManifestEntry(relative, directory, length, lastWriteUtc,
            attributes, acl, streams?.ToArray() ?? [], contentHash, id, directory ? 1u : linkCount);
    }

    private byte[] GetOrAddCanonicalDirectorySecurity(string path, string root, ConcurrentDictionary<string, byte[]> cache)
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
                parent = new DirectoryInfo(current).GetAccessControl(SecuritySections).GetSecurityDescriptorBinaryForm();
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
            byte[] descriptor = new DirectoryInfo(current).GetAccessControl(SecuritySections).GetSecurityDescriptorBinaryForm();
            byte[] computed = parent is null ? descriptor : CanonicalAcl(descriptor, parent, true, true).DirectoryDescriptor!;
            parent = cache.GetOrAdd(current, computed);
        }
        return parent ?? throw new IOException("无法核对完整 ACL 父目录链。");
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
        FileSystemSecurity security = directory ? ((DirectoryInfo)info).GetAccessControl(SecuritySections) : ((FileInfo)info).GetAccessControl(SecuritySections);
        byte[] descriptor = security.GetSecurityDescriptorBinaryForm();
        string parentPath = Path.GetDirectoryName(info.FullName) ?? throw new IOException("无法定位 ACL 父目录。");
        byte[] parentSecurity = CanonicalDirectorySecurity(parentPath, root, directorySecurity);
        (string acl, byte[]? canonicalDirectory) = CanonicalAcl(descriptor, parentSecurity, directory, directory && directorySecurity is not null);
        if (canonicalDirectory is not null) directorySecurity![info.FullName] = canonicalDirectory;
        List<AlternateStreamManifest>? streams = null;
        foreach (var stream in EnumerateStreams(info.FullName))
        {
            ct.ThrowIfCancellationRequested();
            string? hash = mode == VerificationMode.ContentHash
                ? await HashAsync(info.FullName + stream.Name[..^6], stream.Length, ct, share).ConfigureAwait(false) : null;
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            mismatches.Add($"无法完成必要核对：{ex.Message}");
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

    private static void Compare(FileManifest expected, FileManifest actual, bool compareIdentity,
        string scope, List<string> mismatches)
    {
        foreach (var pair in expected.Entries)
        {
            if (!actual.Entries.TryGetValue(pair.Key, out FileManifestEntry? found))
            {
                mismatches.Add($"{scope}：缺少 {pair.Key}");
                continue;
            }
            FileManifestEntry item = pair.Value;
            if (!SameEntry(item, found, compareIdentity))
                mismatches.Add($"{scope}：类型/长度/时间/属性/ADS/ACL/内容或身份不符 {pair.Key}");
        }
        foreach (string path in actual.Entries.Keys)
            if (!expected.Entries.ContainsKey(path)) mismatches.Add($"{scope}：出现未知额外项 {path}");

        // 核对目标盘内部硬链接拓扑：确保源中共享同一 FileId 的内部硬链接组在目标卷上仍然共享同一 FileId（未被拆成独立副本）
        if (!compareIdentity)
        {
            VerifyHardLinkTopology(expected, actual, scope, mismatches);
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

    private static async Task<string> HashAsync(string path, long expectedLength, CancellationToken ct, FileShare share = FileShare.Read)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, share,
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
                parent = new DirectoryInfo(current).GetAccessControl(SecuritySections).GetSecurityDescriptorBinaryForm();
                cache?.Add(current, parent);
                break;
            }
            pending.Push(current);
            current = Path.GetDirectoryName(current);
        }
        while (pending.TryPop(out current))
        {
            if (_identity.ReadDirectory(current, false).IsReparsePoint) throw new IOException($"ACL 祖先不是普通目录：{current}");
            byte[] descriptor = new DirectoryInfo(current).GetAccessControl(SecuritySections).GetSecurityDescriptorBinaryForm();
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

    private static IEnumerable<(string Name, long Length)> EnumerateStreams(string path)
    {
        IntPtr handle = FindFirstStreamW(path, 0, out StreamData data, 0);
        if (handle == new IntPtr(-1))
        {
            int error = Marshal.GetLastWin32Error();
            if (error == 38) yield break;
            throw new Win32Exception(error, $"无法枚举必需的 ADS：{path}");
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
            if (error != 38) throw new Win32Exception(error, $"ADS 枚举未完成：{path}");
        }
        finally { FindClose(handle); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StreamData
    {
        public long Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string Name;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr FindFirstStreamW(string fileName, int infoLevel, out StreamData data, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindNextStreamW(IntPtr handle, out StreamData data);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);
}
