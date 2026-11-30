using System.Collections.Frozen;
using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace MigrationCore.Services.Cleanup;

/// <summary>
/// Maven / npm 包缓存默认保护分类器。只读、离线、失败关闭：
/// 只有能证明可公开重新下载的文件才返回 null（可清理候选），其余一律返回保护原因。
/// Maven 以版本目录 _remote.repositories 的来源仓库为准；npm 以 index-v5 记录（SHA1 校验 + SRI）
/// 与批准公开 registry URL 为准。无法读取、损坏、重解析点、未知元数据均按保护处理。
/// 限制：settings.xml 仅读取当前用户 .m2/settings.xml；npm 仅认可明确列出的公开 registry 主机；
/// _cacache/tmp 仅作为可丢弃的临时下载处理。
/// </summary>
internal sealed class PackageCacheProtectionMap
{
    private const string MavenRuleId = "dev-maven-cache";
    private const string NpmRuleId = "dev-npm-cache";
    private const int MaxOriginFileBytes = 512 * 1024;
    private const int MaxSettingsBytes = 4 * 1024 * 1024;
    private const int MaxBucketBytes = 16 * 1024 * 1024;
    private const int MaxIndexLineBytes = 1024 * 1024;
    private const int MaxRecordsPerBucket = 1_000_000;
    private const int MaxMavenDepth = 32;
    private const string DefaultMavenProtectReason = "未验证为可公开重新下载的 Maven 缓存文件，默认保护。";
    private const string DefaultNpmProtectReason = "未验证为可公开重新下载的 npm 缓存文件，默认保护。";
    private const string IndexFailureContentReason = "npm 索引存在无法验证的记录，无法排除内容引用，默认保护全部内容。";

    private static readonly FrozenSet<string> KnownPublicMavenRepoIds =
        new[] { "central", "aliyun", "repo1", "maven-central", "central-snapshots" }
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] MavenChecksumSuffixes = [".sha1", ".md5", ".sha256", ".sha512"];
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly string _root;
    private readonly string? _invalidReason;
    private readonly Dictionary<string, string> _protectedExact = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _protectedPrefixes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _publicPrefixes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _publicExact = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _publicContentDigests = new(StringComparer.Ordinal);
    private readonly HashSet<string> _protectedContentDigests = new(StringComparer.Ordinal);
    private string _defaultProtectReason = "未验证为可公开重新下载的缓存文件，默认保护。";
    private bool _npmMode;
    private bool _allContentProtected;
    private string _allContentProtectedReason = "npm 缓存内容无法验证来源，默认保护。";

    private PackageCacheProtectionMap(string root, string? invalidReason)
    {
        _root = root;
        _invalidReason = invalidReason;
    }

    public static bool AppliesTo(string ruleId) =>
        string.Equals(ruleId, MavenRuleId, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ruleId, NpmRuleId, StringComparison.OrdinalIgnoreCase);

    public static PackageCacheProtectionMap Build(
        string ruleId,
        string root,
        CancellationToken ct,
        IProgress<string>? progress = null) =>
        Build(ruleId, root, null, ct, progress);

    /// <summary>测试接缝：可注入 settings.xml 路径；生产调用走公开重载。</summary>
    internal static PackageCacheProtectionMap Build(
        string ruleId,
        string root,
        string? settingsPath,
        CancellationToken ct,
        IProgress<string>? progress = null)
    {
        ct.ThrowIfCancellationRequested();
        string? normalizedRoot = Normalize(root);
        if (normalizedRoot is null)
            return new PackageCacheProtectionMap(string.Empty, "缓存根目录无效，默认保护全部文件。");

        bool maven = string.Equals(ruleId, MavenRuleId, StringComparison.OrdinalIgnoreCase);
        bool npm = string.Equals(ruleId, NpmRuleId, StringComparison.OrdinalIgnoreCase);
        var map = new PackageCacheProtectionMap(normalizedRoot, null);
        map._npmMode = npm;
        if (maven) map._defaultProtectReason = DefaultMavenProtectReason;
        else if (npm) map._defaultProtectReason = DefaultNpmProtectReason;

        try
        {
            if (maven) map.BuildMaven(ct, settingsPath, progress);
            else if (npm) map.BuildNpm(ct, progress);
            else map.ProtectPrefix(normalizedRoot, "不支持的包缓存规则，默认保护全部文件。");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            map.ProtectPrefix(normalizedRoot, "缓存分类过程中发生错误，默认保护全部文件。");
        }

        return map;
    }

    /// <summary>返回 null 表示可公开重新下载的清理候选；非 null 为默认保护原因。</summary>
    public string? GetProtectionReason(string fullPath)
    {
        if (_invalidReason is not null) return _invalidReason;

        string? path = Normalize(fullPath);
        if (path is null) return "路径无效，默认保护。";
        if (!IsAtOrUnder(path, _root)) return "路径不在缓存根目录内，默认保护。";

        if (_protectedExact.TryGetValue(path, out string? exactReason)) return exactReason;
        if (TryFindPrefix(_protectedPrefixes, path, out string prefixReason)) return prefixReason;
        if (_publicExact.Contains(path)) return null;
        if (TryFindPrefix(_publicPrefixes, path, out bool _)) return null;

        if (_npmMode && TryGetContentDigest(path, out string digest))
        {
            if (_protectedContentDigests.Contains(digest)) return "内容被保留的 npm 索引桶引用，默认保护。";
            if (_allContentProtected) return _allContentProtectedReason;
            if (_publicContentDigests.Contains(digest)) return null;
            return "未验证为可公开重新下载的 npm 缓存内容，默认保护。";
        }

        if (_allContentProtected && IsAtOrUnder(path, Path.Combine(_root, "content-v2")))
            return _allContentProtectedReason;

        return _defaultProtectReason;
    }

    private void BuildMaven(CancellationToken ct, string? settingsPath, IProgress<string>? progress)
    {
        if (!Directory.Exists(_root) || IsReparsePoint(_root))
        {
            ProtectPrefix(_root, "Maven 本地仓库不可访问或为重解析点，默认保护。");
            return;
        }

        MavenSettingsPublicIds settings = MavenSettingsPublicIds.Load(ct, settingsPath);
        var versionDirs = new List<(string Dir, List<SafeEntry> Entries, bool HasReparse)>();
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((_root, 0));

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            (string dir, int depth) = pending.Pop();
            if (depth > MaxMavenDepth)
            {
                ProtectPrefix(dir, "Maven 仓库层级超出安全分类上限，默认保护。");
                continue;
            }

            List<SafeEntry>? entries = TryEnumerate(dir, ct);
            if (entries is null)
            {
                ProtectPrefix(dir, "无法完整读取 Maven 仓库目录，默认保护。");
                continue;
            }

            (bool isVersionDirectory, bool hasReparse) = ScanMavenDirectory(entries);
            // 根目录永远是仓库根，不能因误放的 _remote.repositories 被当作可整体删除的版本目录。
            if (isVersionDirectory && depth > 0)
            {
                versionDirs.Add((dir, entries, hasReparse));
                continue;
            }

            ProtectMavenLooseMetadata(entries);
            QueueMavenChildren(depth, entries, pending);
        }

        if (versionDirs.Count == 0) return;

        MavenVersionVerdict[] verdicts = EvaluateMavenVersionDirsBounded(versionDirs, settings, progress, ct);
        for (int i = 0; i < versionDirs.Count; i++)
        {
            MavenVersionVerdict verdict = verdicts[i];
            if (verdict.IsPublic) AllowPrefix(versionDirs[i].Dir);
            else ProtectPrefix(versionDirs[i].Dir, verdict.Reason ?? DefaultMavenProtectReason);
        }
    }

    private MavenVersionVerdict[] EvaluateMavenVersionDirsBounded(
        List<(string Dir, List<SafeEntry> Entries, bool HasReparse)> versionDirs,
        MavenSettingsPublicIds settings,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var verdicts = new MavenVersionVerdict[versionDirs.Count];
        int workers = SafeFileOperations.ResolveIoWorkerCount(
            _root,
            versionDirs.Count,
            minBatchForParallel: 32,
            maxNtfsSsdWorkers: 6,
            maxOtherSsdWorkers: 4,
            hddWorkers: 1);

        int done = 0;
        void EvalOne(int idx)
        {
            var item = versionDirs[idx];
            verdicts[idx] = EvaluateMavenVersionDirectory(item.Entries, item.HasReparse, settings, ct);
            int cur = Interlocked.Increment(ref done);
            if (progress is not null && (cur & 0x7F) == 0)
            {
                progress.Report($"正在核验 Maven 构件来源保护（已检查 {cur:N0} / {versionDirs.Count:N0} 个版本目录）…");
            }
        }

        if (workers <= 1)
        {
            for (int i = 0; i < versionDirs.Count; i++) EvalOne(i);
            return verdicts;
        }

        Parallel.For(0, versionDirs.Count, new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = ct }, EvalOne);
        return verdicts;
    }

    private static (bool IsVersionDirectory, bool HasReparse) ScanMavenDirectory(List<SafeEntry> entries)
    {
        bool isVersionDirectory = false;
        bool hasReparse = false;
        foreach (SafeEntry entry in entries)
        {
            if (entry.IsReparse)
            {
                hasReparse = true;
                if (!entry.IsDirectory && IsTrackingFileName(entry.Name)) isVersionDirectory = true;
                continue;
            }

            if (!entry.IsDirectory && IsTrackingFileName(entry.Name)) isVersionDirectory = true;
        }

        return (isVersionDirectory, hasReparse);
    }

    private void ProtectMavenLooseMetadata(List<SafeEntry> entries)
    {
        foreach (SafeEntry entry in entries)
        {
            if (entry.IsDirectory || entry.IsReparse) continue;
            if (IsMavenMetadataFileName(entry.Name) || IsMavenMetadataChecksum(entry.Name))
                ProtectExact(entry.FullPath, "Maven 元数据来源未知，默认保护。");
        }
    }

    private static void QueueMavenChildren(int depth, List<SafeEntry> entries, Stack<(string Path, int Depth)> pending)
    {
        foreach (SafeEntry entry in entries)
        {
            if (entry.IsDirectory && !entry.IsReparse) pending.Push((entry.FullPath, depth + 1));
        }
    }

    private static MavenVersionVerdict EvaluateMavenVersionDirectory(
        List<SafeEntry> entries,
        bool hasReparse,
        MavenSettingsPublicIds settings,
        CancellationToken ct)
    {
        if (hasReparse) return ProtectedMaven("版本目录包含重解析点，默认保护。");

        string? trackingPath = null;
        bool hasSubdirectory = false;
        foreach (SafeEntry entry in entries)
        {
            if (entry.IsDirectory)
            {
                hasSubdirectory = true;
                continue;
            }

            if (IsTrackingFileName(entry.Name)) trackingPath = entry.FullPath;
        }

        if (hasSubdirectory) return ProtectedMaven("版本目录包含未知子目录，默认保护。");
        if (trackingPath is null) return ProtectedMaven("版本目录缺少 _remote.repositories，默认保护。");
        if (!TryReadText(trackingPath, MaxOriginFileBytes, ct, out string text))
            return ProtectedMaven("无法读取 _remote.repositories，默认保护。");

        Dictionary<string, MavenTrackedFile>? tracking = ParseMavenTracking(text, settings);
        if (tracking is null) return ProtectedMaven("_remote.repositories 格式异常，默认保护。");

        return EvaluateMavenPayloads(entries, tracking);
    }

    private static MavenVersionVerdict EvaluateMavenPayloads(
        List<SafeEntry> entries,
        Dictionary<string, MavenTrackedFile> tracking)
    {
        var fileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SafeEntry entry in entries)
            if (!entry.IsDirectory) fileNames.Add(entry.Name);

        int payloadCount = 0;
        foreach (SafeEntry entry in entries)
        {
            if (entry.IsDirectory || IsTrackingFileName(entry.Name)) continue;
            string name = entry.Name;

            if (IsMavenMetadataFileName(name))
                return ProtectedMaven("版本目录包含 Maven 元数据，默认保护。");

            if (TryStripChecksumSuffix(name, out string baseName))
            {
                if (!fileNames.Contains(baseName))
                    return ProtectedMaven("版本目录包含无对应构件的校验和文件，默认保护。");
                continue;
            }

            if (IsAuxiliaryMavenFileName(name)) continue;

            payloadCount++;
            if (!tracking.TryGetValue(name, out MavenTrackedFile? tracked))
                return ProtectedMaven($"版本目录包含未登记来源的构件：{SafeName(name)}。");
            if (!tracked.AllPublic)
                return ProtectedMaven(tracked.ProtectReason ?? "版本目录构件来源仓库未验证为公开。");
        }

        if (payloadCount == 0) return ProtectedMaven("版本目录没有可验证的构件文件，默认保护。");
        return new MavenVersionVerdict(true, null);
    }

    private static Dictionary<string, MavenTrackedFile>? ParseMavenTracking(
        string text,
        MavenSettingsPublicIds settings)
    {
        var result = new Dictionary<string, MavenTrackedFile>(StringComparer.OrdinalIgnoreCase);
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            line = line.Trim();
            if (line.Length == 0 || line[0] == '#') continue;

            int equals = line.IndexOf('=');
            if (equals < 0) return null;

            string left = line[..equals].TrimEnd();
            string right = line[(equals + 1)..].Trim();
            string fileName;
            string repoId;

            int separator = left.LastIndexOf('>');
            if (separator > 0)
            {
                if (right.Length != 0) return null;
                fileName = left[..separator].Trim();
                repoId = left[(separator + 1)..].Trim();
            }
            else
            {
                fileName = left.Trim();
                repoId = right;
            }

            if (!IsSafeMavenFileName(fileName)) return null;
            if (HasControlCharacter(repoId)) return null;

            bool isPublic = repoId.Length > 0 && IsPublicMavenRepoId(repoId, settings);
            string? reason = isPublic
                ? null
                : repoId.Length == 0
                    ? "版本目录包含本地安装构件，默认保护。"
                    : "版本目录构件来源仓库未验证为公开。";

            if (result.TryGetValue(fileName, out MavenTrackedFile? existing))
            {
                existing.AllPublic = existing.AllPublic && isPublic;
                existing.ProtectReason ??= reason;
            }
            else
            {
                result[fileName] = new MavenTrackedFile { AllPublic = isPublic, ProtectReason = reason };
            }
        }

        return result;
    }

    private static bool IsPublicMavenRepoId(string repoId, MavenSettingsPublicIds settings)
    {
        if (settings.IsPrivate(repoId)) return false;
        if (KnownPublicMavenRepoIds.Contains(repoId)) return true;
        return settings.IsPublic(repoId);
    }

    private static MavenVersionVerdict ProtectedMaven(string reason) => new(false, reason);

    private void BuildNpm(CancellationToken ct, IProgress<string>? progress)
    {
        if (!Directory.Exists(_root) || IsReparsePoint(_root))
        {
            _allContentProtected = true;
            _allContentProtectedReason = "npm 缓存根目录不可访问或为重解析点，默认保护全部内容。";
            ProtectPrefix(_root, "npm 缓存根目录不可访问或为重解析点，默认保护。");
            return;
        }

        string contentRoot = Path.Combine(_root, "content-v2");
        if (Directory.Exists(contentRoot) && IsReparsePoint(contentRoot))
        {
            _allContentProtected = true;
            _allContentProtectedReason = "npm 内容目录为重解析点，默认保护全部内容。";
            ProtectPrefix(contentRoot, "npm 内容目录为重解析点，默认保护。");
            return;
        }

        string tmpRoot = Path.Combine(_root, "tmp");
        if (Directory.Exists(tmpRoot) && !IsReparsePoint(tmpRoot)) AllowPrefix(tmpRoot);

        string indexRoot = Path.Combine(_root, "index-v5");
        if (!Directory.Exists(indexRoot))
        {
            _allContentProtected = true;
            _allContentProtectedReason = "npm 索引目录缺失，无法验证内容来源，默认保护全部内容。";
            return;
        }

        if (IsReparsePoint(indexRoot))
        {
            _allContentProtected = true;
            _allContentProtectedReason = "npm 索引目录为重解析点，默认保护全部内容。";
            ProtectPrefix(indexRoot, "npm 索引目录为重解析点，默认保护。");
            return;
        }

        var bucketPaths = new List<string>();
        var pending = new Stack<string>();
        pending.Push(indexRoot);
        bool contentFailClosed = false;

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string dir = pending.Pop();
            List<SafeEntry>? entries = TryEnumerate(dir, ct);
            if (entries is null)
            {
                contentFailClosed = true;
                ProtectPrefix(dir, "无法完整读取 npm 索引目录，默认保护。");
                continue;
            }

            foreach (SafeEntry entry in entries)
            {
                if (entry.IsReparse)
                {
                    contentFailClosed = true;
                    ProtectExact(entry.FullPath, "npm 索引包含重解析点，默认保护。");
                    continue;
                }

                if (entry.IsDirectory)
                {
                    pending.Push(entry.FullPath);
                    continue;
                }

                bucketPaths.Add(entry.FullPath);
            }
        }

        NpmBucket?[] parsedBuckets = ReadNpmBucketsBounded(bucketPaths, progress, ct);
        var buckets = new List<NpmBucket>(bucketPaths.Count);
        for (int i = 0; i < bucketPaths.Count; i++)
        {
            NpmBucket? bucket = parsedBuckets[i];
            if (bucket is null)
            {
                contentFailClosed = true;
                ProtectExact(bucketPaths[i], "npm 索引桶无法验证，默认保护。");
                continue;
            }

            buckets.Add(bucket);
        }

        if (contentFailClosed)
        {
            _allContentProtected = true;
            _allContentProtectedReason = IndexFailureContentReason;
        }

        ClassifyNpmBuckets(buckets, ct);
    }

    private NpmBucket?[] ReadNpmBucketsBounded(
        List<string> bucketPaths,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var parsed = new NpmBucket?[bucketPaths.Count];
        if (bucketPaths.Count == 0) return parsed;

        int workers = SafeFileOperations.ResolveIoWorkerCount(
            _root,
            bucketPaths.Count,
            minBatchForParallel: 32,
            maxNtfsSsdWorkers: 6,
            maxOtherSsdWorkers: 4,
            hddWorkers: 1);

        int done = 0;
        void ReadOne(int idx)
        {
            parsed[idx] = ReadNpmBucket(bucketPaths[idx], ct);
            int cur = Interlocked.Increment(ref done);
            if (progress is not null && (cur & 0xFF) == 0)
            {
                progress.Report($"正在核验 npm 缓存来源保护（已读取 {cur:N0} / {bucketPaths.Count:N0} 个索引桶）…");
            }
        }

        if (workers <= 1)
        {
            for (int i = 0; i < bucketPaths.Count; i++) ReadOne(i);
            return parsed;
        }

        Parallel.For(0, bucketPaths.Count, new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = ct }, ReadOne);
        return parsed;
    }

    private static NpmBucket? ReadNpmBucket(string path, CancellationToken ct)
    {
        if (!TryReadBytesBounded(path, MaxBucketBytes, ct, out byte[] bytes)) return null;

        var byKey = new Dictionary<string, NpmRecord>(StringComparer.Ordinal);
        int start = 0;
        int lineCount = 0;

        while (start < bytes.Length)
        {
            ct.ThrowIfCancellationRequested();
            int newline = Array.IndexOf(bytes, (byte)'\n', start);
            int end = newline < 0 ? bytes.Length : newline;
            int next = newline < 0 ? bytes.Length : newline + 1;
            if (end - start > MaxIndexLineBytes) return null;

            ReadOnlySpan<byte> line = bytes.AsSpan(start, end - start);
            start = next;
            if (line.Length > 0 && line[line.Length - 1] == (byte)'\r')
                line = line.Slice(0, line.Length - 1);
            if (line.Length == 0)
            {
                // cacache 追加写入时可能产生空行（含首个空行），空行不代表记录损坏。
                continue;
            }

            if (!TryParseNpmIndexLine(line, out string? key, out bool tombstone, out NpmRecord? record)) return null;
            lineCount++;
            if (lineCount > MaxRecordsPerBucket) return null;

            if (tombstone) byKey.Remove(key!);
            else byKey[key!] = record!;
        }

        var bucket = new NpmBucket(path);
        foreach (NpmRecord record in byKey.Values) bucket.Records.Add(record);
        return bucket;
    }

    private static bool TryParseNpmIndexLine(
        ReadOnlySpan<byte> line,
        out string? key,
        out bool tombstone,
        out NpmRecord? record)
    {
        key = null;
        tombstone = false;
        record = null;

        int tab = line.IndexOf((byte)'\t');
        if (tab != 40) return false;

        ReadOnlySpan<byte> checksum = line.Slice(0, tab);
        ReadOnlySpan<byte> json = line.Slice(tab + 1);
        if (json.Length == 0) return false;
        if (!HexEquals(checksum, SHA1.HashData(json))) return false;

        try
        {
            using JsonDocument document = JsonDocument.Parse(json.ToArray());
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("key", out JsonElement keyElement) ||
                keyElement.ValueKind != JsonValueKind.String)
                return false;

            string? keyValue = keyElement.GetString();
            if (string.IsNullOrEmpty(keyValue)) return false;
            key = keyValue;

            if (!root.TryGetProperty("integrity", out JsonElement integrityElement)) return false;
            if (integrityElement.ValueKind == JsonValueKind.Null)
            {
                tombstone = true;
                return true;
            }

            if (integrityElement.ValueKind != JsonValueKind.String) return false;
            string? integrity = integrityElement.GetString();
            if (string.IsNullOrEmpty(integrity))
            {
                tombstone = true;
                return true;
            }

            if (!TryParseSri(integrity, out string[] digests)) return false;
            record = new NpmRecord(digests, IsApprovedNpmPublicKey(keyValue));
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool TryParseSri(string integrity, out string[] digests)
    {
        digests = [];
        var result = new List<string>();
        foreach (string token in integrity.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int dash = token.IndexOf('-');
            if (dash <= 0 || dash == token.Length - 1) return false;

            string algorithm = token[..dash].ToLowerInvariant();
            int expectedLength = algorithm switch
            {
                "sha512" => 64,
                "sha256" => 32,
                "sha1" => 20,
                _ => 0
            };
            if (expectedLength == 0) return false;

            string base64 = token[(dash + 1)..];
            string padded = base64.Length % 4 == 0
                ? base64
                : base64 + new string('=', 4 - (base64.Length % 4));
            byte[] hash;
            try
            {
                hash = Convert.FromBase64String(padded);
            }
            catch (FormatException)
            {
                return false;
            }

            if (hash.Length != expectedLength) return false;
            result.Add(algorithm + "-" + Convert.ToHexString(hash).ToLowerInvariant());
        }

        if (result.Count == 0)
        {
            digests = [];
            return false;
        }

        digests = result.Distinct(StringComparer.Ordinal).ToArray();
        return true;
    }

    private void ClassifyNpmBuckets(List<NpmBucket> buckets, CancellationToken ct)
    {
        var digestToRecords = new Dictionary<string, List<NpmRecord>>(StringComparer.Ordinal);
        var queue = new Queue<NpmRecord>();

        foreach (NpmBucket bucket in buckets)
        {
            foreach (NpmRecord record in bucket.Records)
            {
                foreach (string digest in record.Digests)
                {
                    if (!digestToRecords.TryGetValue(digest, out List<NpmRecord>? list))
                    {
                        list = new List<NpmRecord>();
                        digestToRecords[digest] = list;
                    }

                    list.Add(record);
                }

                if (record.PublicUrl)
                {
                    record.IsPublic = true;
                    queue.Enqueue(record);
                }
            }
        }

        var publicDigests = new HashSet<string>(StringComparer.Ordinal);
        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            NpmRecord record = queue.Dequeue();
            foreach (string digest in record.Digests)
            {
                if (!publicDigests.Add(digest)) continue;
                if (!digestToRecords.TryGetValue(digest, out List<NpmRecord>? list)) continue;
                foreach (NpmRecord other in list)
                {
                    if (other.IsPublic) continue;
                    other.IsPublic = true;
                    queue.Enqueue(other);
                }
            }
        }

        foreach (NpmBucket bucket in buckets)
        {
            ct.ThrowIfCancellationRequested();
            // 桶文件本身必须保留私有/未知 URL 元数据，因此只按 key URL 判定，不因共享公开摘要而放行。
            bool allPublicKeys = true;
            foreach (NpmRecord record in bucket.Records)
            {
                if (record.PublicUrl) continue;
                allPublicKeys = false;
                break;
            }

            if (allPublicKeys)
            {
                AllowExact(bucket.Path);
                continue;
            }

            ProtectExact(bucket.Path, "npm 索引桶包含来源不明或私有记录，默认保护。");
            foreach (NpmRecord record in bucket.Records)
                foreach (string digest in record.Digests)
                    if (!publicDigests.Contains(digest))
                        _protectedContentDigests.Add(digest);
        }

        foreach (string digest in publicDigests)
            if (!_protectedContentDigests.Contains(digest))
                _publicContentDigests.Add(digest);
    }

    private void AllowExact(string path)
    {
        string? normalized = Normalize(path);
        if (normalized is not null) _publicExact.Add(normalized);
    }

    private void ProtectExact(string path, string reason)
    {
        string? normalized = Normalize(path);
        if (normalized is not null) _protectedExact[normalized] = reason;
    }

    private void AllowPrefix(string path)
    {
        string? normalized = Normalize(path);
        if (normalized is not null) _publicPrefixes[normalized] = true;
    }

    private void ProtectPrefix(string path, string reason)
    {
        string? normalized = Normalize(path);
        if (normalized is not null) _protectedPrefixes[normalized] = reason;
    }

    private bool TryFindPrefix<T>(Dictionary<string, T> prefixes, string path, out T value)
    {
        string current = path;
        while (true)
        {
            if (prefixes.TryGetValue(current, out T? found))
            {
                value = found;
                return true;
            }

            if (current.Length <= _root.Length) break;
            int slash = current.LastIndexOf('\\');
            if (slash <= 0) break;
            current = current[..slash];
            if (current.Length < _root.Length) break;
        }

        value = default!;
        return false;
    }

    private bool TryGetContentDigest(string path, out string digest)
    {
        digest = string.Empty;
        string contentRoot = Path.Combine(_root, "content-v2");
        if (!IsAtOrUnder(path, contentRoot) || path.Equals(contentRoot, StringComparison.OrdinalIgnoreCase))
            return false;

        string relative = path[(contentRoot.Length + 1)..];
        if (relative.Length == 0 || relative[^1] == '\\') return false;

        string[] parts = relative.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 4) return false;

        string algorithm = parts[0].ToLowerInvariant();
        int expectedLength = algorithm switch
        {
            "sha512" => 128,
            "sha256" => 64,
            "sha1" => 40,
            _ => 0
        };
        if (expectedLength == 0) return false;
        if (parts[1].Length != 2 || parts[2].Length != 2 || parts[3].Length != expectedLength - 4)
            return false;

        string hex = parts[1] + parts[2] + parts[3];
        if (!IsHex(hex)) return false;

        digest = algorithm + "-" + hex.ToLowerInvariant();
        return true;
    }

    private static List<SafeEntry>? TryEnumerate(string dir, CancellationToken ct)
    {
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = false,
                AttributesToSkip = (FileAttributes)0,
                ReturnSpecialDirectories = false,
                MatchType = MatchType.Simple
            };

            var enumerable = new FileSystemEnumerable<SafeEntry>(
                dir,
                static (ref FileSystemEntry entry) => new SafeEntry(
                    entry.ToFullPath(),
                    entry.FileName.ToString(),
                    entry.IsDirectory,
                    (entry.Attributes & FileAttributes.ReparsePoint) != 0),
                options);

            var entries = new List<SafeEntry>();
            int count = 0;
            foreach (SafeEntry entry in enumerable)
            {
                if ((++count & 0xFF) == 0) ct.ThrowIfCancellationRequested();
                entries.Add(entry);
            }

            return entries;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryReadBytesBounded(string path, int maxBytes, CancellationToken ct, out byte[] bytes)
    {
        bytes = [];
        if (IsReparsePoint(path)) return false;

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                4096,
                FileOptions.SequentialScan);

            long length = stream.Length;
            if (length < 0 || length > maxBytes) return false;

            byte[] buffer = new byte[(int)length];
            int offset = 0;
            while (offset < buffer.Length)
            {
                ct.ThrowIfCancellationRequested();
                int read = stream.Read(buffer, offset, buffer.Length - offset);
                if (read <= 0) return false;
                offset += read;
            }

            if (stream.ReadByte() >= 0) return false;
            bytes = buffer;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadText(string path, int maxBytes, CancellationToken ct, out string text)
    {
        text = string.Empty;
        if (!TryReadBytesBounded(path, maxBytes, ct, out byte[] bytes)) return false;

        try
        {
            text = StrictUtf8.GetString(bytes);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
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
            return true;
        }
    }

    private static bool IsAtOrUnder(string path, string root)
    {
        if (path.Equals(root, StringComparison.OrdinalIgnoreCase)) return true;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
        if (root.Length == 0) return false;
        if (root[^1] == '\\') return true;
        return path.Length > root.Length && path[root.Length] == '\\';
    }

    private static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch
        {
            return null;
        }
    }

    private static bool IsHttpScheme(Uri uri) =>
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);

    private static bool PathEqualsOrUnder(string path, string prefix)
    {
        if (path.Equals(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        string withSlash = prefix.EndsWith("/", StringComparison.Ordinal) ? prefix : prefix + "/";
        return path.StartsWith(withSlash, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsApprovedMavenPublicUrl(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri) || uri is null) return false;
        if (!IsHttpScheme(uri) || uri.UserInfo.Length != 0 || !uri.IsDefaultPort) return false;
        if (uri.Query.Length != 0 || uri.Fragment.Length != 0) return false;

        string host = uri.Host;
        string path = uri.AbsolutePath;
        if (host.Equals("repo.maven.apache.org", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("repo1.maven.org", StringComparison.OrdinalIgnoreCase))
            return PathEqualsOrUnder(path, "/maven2");

        if (host.Equals("maven.aliyun.com", StringComparison.OrdinalIgnoreCase))
            return PathEqualsOrUnder(path, "/repository/public") ||
                   PathEqualsOrUnder(path, "/repository/central") ||
                   PathEqualsOrUnder(path, "/repository/aliyun");

        if (host.Equals("mirrors.cloud.tencent.com", StringComparison.OrdinalIgnoreCase))
            return PathEqualsOrUnder(path, "/nexus/repository/maven-public");

        return false;
    }

    private static bool IsApprovedNpmPublicKey(string key)
    {
        int start = FindUrlStart(key);
        if (start < 0) return false;

        int end = start;
        while (end < key.Length && !char.IsWhiteSpace(key[end]) && !char.IsControl(key[end])) end++;
        string candidate = key[start..end];
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri) || uri is null) return false;
        if (!IsHttpScheme(uri) || uri.UserInfo.Length != 0 || !uri.IsDefaultPort) return false;
        if (uri.Query.Length != 0 || uri.Fragment.Length != 0) return false;

        string host = uri.Host;
        if (host.Equals("registry.npmjs.org", StringComparison.OrdinalIgnoreCase)) return true;
        if (host.Equals("registry.npmmirror.com", StringComparison.OrdinalIgnoreCase)) return true;
        if (host.Equals("cdn.npmmirror.com", StringComparison.OrdinalIgnoreCase)) return true;
        if (host.Equals("mirrors.cloud.tencent.com", StringComparison.OrdinalIgnoreCase))
            return PathEqualsOrUnder(uri.AbsolutePath, "/npm") ||
                   PathEqualsOrUnder(uri.AbsolutePath, "/nexus/repository/npm-public");

        return false;
    }

    private static int FindUrlStart(string key)
    {
        int https = key.IndexOf("https://", StringComparison.OrdinalIgnoreCase);
        int http = key.IndexOf("http://", StringComparison.OrdinalIgnoreCase);
        if (https < 0) return http;
        if (http < 0) return https;
        return Math.Min(https, http);
    }

    private static bool HexEquals(ReadOnlySpan<byte> checksum, ReadOnlySpan<byte> hash)
    {
        if (checksum.Length != hash.Length * 2) return false;
        for (int i = 0; i < hash.Length; i++)
        {
            int high = HexValue(checksum[i * 2]);
            int low = HexValue(checksum[(i * 2) + 1]);
            if (high < 0 || low < 0 || ((high << 4) | low) != hash[i]) return false;
        }

        return true;
    }

    private static int HexValue(byte value)
    {
        if (value >= (byte)'0' && value <= (byte)'9') return value - '0';
        if (value >= (byte)'a' && value <= (byte)'f') return value - 'a' + 10;
        if (value >= (byte)'A' && value <= (byte)'F') return value - 'A' + 10;
        return -1;
    }

    private static bool IsHex(ReadOnlySpan<char> text)
    {
        if (text.Length == 0) return false;
        foreach (char c in text)
        {
            if (c >= '0' && c <= '9') continue;
            if (c >= 'a' && c <= 'f') continue;
            if (c >= 'A' && c <= 'F') continue;
            return false;
        }

        return true;
    }

    private static bool IsTrackingFileName(string name) =>
        name.Equals("_remote.repositories", StringComparison.OrdinalIgnoreCase);

    private static bool IsMavenMetadataFileName(string name) =>
        name.StartsWith("maven-metadata", StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

    private static bool IsMavenMetadataChecksum(string name) =>
        TryStripChecksumSuffix(name, out string baseName) && IsMavenMetadataFileName(baseName);

    private static bool TryStripChecksumSuffix(string name, out string baseName)
    {
        foreach (string suffix in MavenChecksumSuffixes)
        {
            if (name.Length <= suffix.Length) continue;
            if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            baseName = name[..^suffix.Length];
            return true;
        }

        baseName = string.Empty;
        return false;
    }

    private static bool IsAuxiliaryMavenFileName(string name) =>
        name.EndsWith(".lastUpdated", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".asc", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("resolver-status.properties", StringComparison.OrdinalIgnoreCase);

    private static bool IsSafeMavenFileName(string name)
    {
        if (name.Length == 0 || name == "." || name == "..") return false;
        foreach (char c in name)
        {
            if (c == '\\' || c == '/' || c == '>' || c == '\0' || char.IsControl(c)) return false;
        }

        return true;
    }

    private static bool HasControlCharacter(string value)
    {
        foreach (char c in value)
            if (char.IsControl(c)) return true;
        return false;
    }

    private static string SafeName(string name)
    {
        var builder = new StringBuilder(Math.Min(name.Length, 80));
        foreach (char c in name)
        {
            if (builder.Length >= 80) break;
            builder.Append(char.IsControl(c) ? '?' : c);
        }

        return builder.ToString();
    }

    private readonly record struct SafeEntry(string FullPath, string Name, bool IsDirectory, bool IsReparse);

    private readonly record struct MavenVersionVerdict(bool IsPublic, string? Reason);

    private sealed class MavenTrackedFile
    {
        public bool AllPublic { get; set; } = true;
        public string? ProtectReason { get; set; }
    }

    private sealed class NpmBucket
    {
        public NpmBucket(string path) => Path = path;

        public string Path { get; }
        public List<NpmRecord> Records { get; } = [];
    }

    private sealed class NpmRecord
    {
        public NpmRecord(string[] digests, bool publicUrl)
        {
            Digests = digests;
            PublicUrl = publicUrl;
        }

        public string[] Digests { get; }
        public bool PublicUrl { get; }
        public bool IsPublic { get; set; }
    }

    private sealed class MavenSettingsPublicIds
    {
        private readonly HashSet<string> _publicIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _privateIds = new(StringComparer.OrdinalIgnoreCase);

        public bool IsPublic(string id) => _publicIds.Contains(id);

        public bool IsPrivate(string id) => _privateIds.Contains(id);

        public static MavenSettingsPublicIds Load(CancellationToken ct, string? settingsPath)
        {
            var result = new MavenSettingsPublicIds();
            string? path = settingsPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (string.IsNullOrWhiteSpace(home)) return result;
                path = Path.Combine(home, ".m2", "settings.xml");
            }

            if (!PackageCacheProtectionMap.TryReadBytesBounded(
                    path,
                    PackageCacheProtectionMap.MaxSettingsBytes,
                    ct,
                    out byte[] bytes))
                return result;

            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                var readerSettings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    IgnoreComments = true,
                    IgnoreWhitespace = true,
                    MaxCharactersInDocument = PackageCacheProtectionMap.MaxSettingsBytes
                };
                using XmlReader xmlReader = XmlReader.Create(stream, readerSettings);
                XDocument document = XDocument.Load(xmlReader);

                foreach (XElement element in document.Descendants())
                {
                    ct.ThrowIfCancellationRequested();
                    string localName = element.Name.LocalName;
                    if (localName != "mirror" && localName != "repository" && localName != "pluginRepository")
                        continue;

                    string? id = ChildValue(element, "id");
                    string? url = ChildValue(element, "url");
                    if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(url)) continue;

                    if (PackageCacheProtectionMap.IsApprovedMavenPublicUrl(url)) result._publicIds.Add(id);
                    else result._privateIds.Add(id);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                result._publicIds.Clear();
                result._privateIds.Clear();
            }

            return result;
        }

        private static string? ChildValue(XElement element, string localName)
        {
            foreach (XElement child in element.Elements())
                if (child.Name.LocalName == localName) return child.Value.Trim();
            return null;
        }
    }
}
