using System.Collections.Concurrent;
using System.IO;
using System.IO.Enumeration;
using MigrationCore.Models;
using MigrationCore.Models.Cleanup;
using MigrationCore.Models.Scanning;
using MigrationCore.Services.Safety;
using MigrationCore.Services.Scanning;

namespace MigrationCore.Services.Cleanup;

/// <summary>
/// 单次扫描会话级项目编译产物发现缓存：
/// 所有 dev-artifact-* 规则共享一次统一发现遍历，避免 13 条语言规则重复遍历代码工作区。
/// </summary>
internal sealed class BuildArtifactScanSessionCache
{
    private readonly object _sync = new();
    private bool _discovered;
    private Dictionary<string, List<BuildArtifactDirectoryTarget>> _targetsByRule = new(StringComparer.OrdinalIgnoreCase);
    private string[] _scannedRoots = [];
    private string[] _skippedNonNtfsDrives = [];
    private bool _usedMftSnapshot;
    private BuildArtifactScanSettings _settings = BuildArtifactScanSettings.CreateDefault();

    public BuildArtifactSessionSnapshot GetOrDiscover(
        Func<BuildArtifactSessionSnapshot> factory)
    {
        lock (_sync)
        {
            if (!_discovered)
            {
                BuildArtifactSessionSnapshot created = factory();
                _targetsByRule = created.TargetsByRule;
                _scannedRoots = created.ScannedRoots;
                _skippedNonNtfsDrives = created.SkippedNonNtfsDrives;
                _usedMftSnapshot = created.UsedMftSnapshot;
                _settings = created.Settings;
                _discovered = true;
            }

            return new BuildArtifactSessionSnapshot(
                _targetsByRule,
                _scannedRoots,
                _skippedNonNtfsDrives,
                _usedMftSnapshot,
                _settings);
        }
    }
}

internal sealed record BuildArtifactSessionSnapshot(
    Dictionary<string, List<BuildArtifactDirectoryTarget>> TargetsByRule,
    string[] ScannedRoots,
    string[] SkippedNonNtfsDrives,
    bool UsedMftSnapshot,
    BuildArtifactScanSettings Settings);

/// <summary>
/// 多语言项目编译产物与依赖的智能发现扫描器：
/// 1. 优先复用新鲜 MFT 内存快照（零磁盘遍历，O(1) 读取目录体积与子树最新修改时间）；
/// 2. 无 MFT 快照的盘符采用「用户自定义目录 + 常见开发目录 + 固定盘顶层锚点浅探测」有界遍历；
/// 3. 强制同级项目锚点文件校验与永久排除区护栏，绝不触碰系统目录、AppData、Program Files、.git 与迁移备份；
/// 4. 自动识别近期活跃项目（默认 7 天内修改）并默认跳过保护。
/// </summary>
internal sealed class BuildArtifactScanner
{
    private const int CustomRootMaxDepth = 8;
    private const int KnownWorkspaceMaxDepth = 7;
    private const int ProbedProjectMaxDepth = 6;
    private const int MaxArtifactsPerSession = 2_000;
    private const int MaxDirectoriesVisitedPerDrive = 40_000;
    private const int MaxProbeDepthUnderSubRoot = 2;
    private const int MaxProbedDirsPerSubRoot = 40;
    private const int MaxTopDirMissProbeBudget = 320;

    private readonly PathIdentityService _identity;
    private readonly VolumeSnapshotCache? _snapshotCache;
    private readonly SafetyPolicyEnvironment? _policyEnvironment;
    private readonly BuildArtifactSettingsStore _settingsStore;
    private readonly Func<BuildArtifactScanSettings>? _settingsOverride;
    private readonly Func<string[]>? _fixedDriveRootsOverride;

    public BuildArtifactScanner(
        PathIdentityService identity,
        VolumeSnapshotCache? snapshotCache,
        SafetyPolicyEnvironment? policyEnvironment,
        BuildArtifactSettingsStore? settingsStore = null,
        Func<BuildArtifactScanSettings>? settingsOverride = null,
        Func<string[]>? fixedDriveRootsOverride = null)
    {
        _identity = identity;
        _snapshotCache = snapshotCache;
        _policyEnvironment = policyEnvironment;
        _settingsStore = settingsStore ?? new BuildArtifactSettingsStore();
        _settingsOverride = settingsOverride;
        _fixedDriveRootsOverride = fixedDriveRootsOverride;
    }

    public BuildArtifactScanSettings LoadSettings() =>
        BuildArtifactSettingsStore.Normalize(_settingsOverride?.Invoke() ?? _settingsStore.Load());

    public BuildArtifactScanSettings SaveSettings(BuildArtifactScanSettings settings) =>
        _settingsStore.Save(settings);

    public CleanupRuleScanResult ScanRule(
        CleanupRuleDefinition rule,
        IReadOnlyList<string> protectedTxPaths,
        DateTimeOffset scannedAt,
        BuildArtifactScanSessionCache sessionCache,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        BuildArtifactSessionSnapshot session = sessionCache.GetOrDiscover(() =>
            DiscoverAllArtifacts(protectedTxPaths, scannedAt, progress, ct));

        List<BuildArtifactDirectoryTarget> allTargets = session.TargetsByRule.TryGetValue(rule.RuleId, out List<BuildArtifactDirectoryTarget>? list)
            ? list
            : [];

        BuildArtifactDirectoryTarget[] ordered = allTargets
            .OrderBy(t => t.IsActiveProtected ? 1 : 0)
            .ThenByDescending(t => t.SizeBytes)
            .ThenBy(t => t.DisplayLabel, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        BuildArtifactDirectoryTarget[] eligible = ordered.Where(t => !t.IsActiveProtected).ToArray();
        BuildArtifactDirectoryTarget[] activeProtected = ordered.Where(t => t.IsActiveProtected).ToArray();

        long eligibleBytes = eligible.Sum(t => t.SizeBytes);
        long activeProtectedBytes = activeProtected.Sum(t => t.SizeBytes);
        int activeDays = session.Settings.ActiveProjectProtectionDays;

        CleanupPreviewItem[] previewItems = ordered
            .Take(CleanupService.MaxPreviewItemsPerRule)
            .Select((t, idx) => new CleanupPreviewItem(
                ItemId: $"{rule.RuleId}:dir:{idx + 1}",
                DisplayName: t.DisplayLabel,
                FullPath: t.ArtifactPath,
                SizeBytes: t.SizeBytes,
                LastWriteUtcTicks: t.ProjectLastWriteUtcTicks,
                FileId: t.ExpectedIdentity?.FileId ?? 0UL,
                IsDirectory: true,
                KindTag: t.IsActiveProtected ? $"活跃保护({t.InactiveDays}天)" : $"{t.InactiveDays}天未改",
                ExtraMetadata: $"锚点：{t.MatchedAnchor} · {t.FileCount:N0} 个文件"))
            .ToArray();

        string statusNote = BuildStatusNote(
            eligible.Length,
            activeProtected.Length,
            activeProtectedBytes,
            activeDays,
            session.ScannedRoots.Length,
            session.SkippedNonNtfsDrives,
            session.Settings.EnableSmartDiscovery,
            session.UsedMftSnapshot);

        return new CleanupRuleScanResult(
            Rule: rule,
            PreviewItems: previewItems,
            VerificationExpectations: [],
            TotalBytes: eligibleBytes,
            MatchedCount: eligible.Length,
            SkippedRecentOrLockedCount: activeProtected.Length,
            ExcludedProtectedCount: 0,
            RunningBlockingProcesses: [],
            IsAvailable: ordered.Length > 0,
            StatusNote: statusNote,
            ScannedAtUtc: scannedAt)
        {
            UsedMftSnapshot = session.UsedMftSnapshot,
            BuildArtifactTargets = ordered,
            ActiveProtectedProjectCount = activeProtected.Length,
            ActiveProtectedProjectBytes = activeProtectedBytes,
            ActiveProjectProtectionDays = activeDays,
            ScannedWorkspaceRoots = session.ScannedRoots,
            SkippedNonNtfsDrives = session.SkippedNonNtfsDrives
        };
    }

    private static string BuildStatusNote(
        int eligibleCount,
        int activeCount,
        long activeBytes,
        int activeDays,
        int scannedRootCount,
        string[] skippedNonNtfsDrives,
        bool smartDiscoveryEnabled,
        bool usedMft)
    {
        string mftTag = usedMft ? "（已复用 MFT 快照）" : string.Empty;
        string nonNtfsSuffix = skippedNonNtfsDrives.Length > 0
            ? $"；已默认跳过非 NTFS 卷（{string.Join("、", skippedNonNtfsDrives)}），可在设置中开启或单独添加代码目录"
            : string.Empty;

        if (eligibleCount == 0 && activeCount == 0)
        {
            if (scannedRootCount == 0 && !smartDiscoveryEnabled)
            {
                return "未开启自动智能发现且未添加自定义代码目录，可点击「软件与开发者缓存」旁的设置按钮按需添加代码目录或开启智能发现。";
            }

            return scannedRootCount == 0
                ? $"未发现代码工作区{nonNtfsSuffix}，可在设置中添加自定义代码目录。"
                : $"已检查 {scannedRootCount} 处代码区域，未发现该类编译产物{mftTag}{nonNtfsSuffix}。";
        }

        if (eligibleCount == 0)
        {
            return $"发现 {activeCount} 个项目产物（{FileStatsService.FormatBytes(activeBytes)}），均在近 {activeDays} 天内活跃已默认跳过；可在右侧手动勾选{mftTag}{nonNtfsSuffix}。";
        }

        string activeSuffix = activeCount > 0
            ? $"；另跳过 {activeCount} 个近 {activeDays} 天活跃项目（{FileStatsService.FormatBytes(activeBytes)}，可右侧手动勾选）"
            : string.Empty;
        return $"共发现 {eligibleCount} 个非活跃项目产物目录{activeSuffix}{mftTag}{nonNtfsSuffix}。";
    }

    private BuildArtifactSessionSnapshot DiscoverAllArtifacts(
        IReadOnlyList<string> protectedTxPaths,
        DateTimeOffset scannedAt,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        BuildArtifactScanSettings settings = LoadSettings();
        SafetyPolicyEnvironment effectiveEnv = _policyEnvironment ?? SafetyPolicyEnvironment.CreateDefault();
        string[] dynamicStoreRoots = CollectDynamicPackageStoreAndSdkRoots();
        var targetsByRule = new Dictionary<string, List<BuildArtifactDirectoryTarget>>(StringComparer.OrdinalIgnoreCase);
        var seenArtifactPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scannedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skippedNonNtfsDrives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool usedMftAny = false;

        ResolvedFixedDrive[] fixedDrives = ResolveFixedDrives(effectiveEnv);
        var mftCoveredDrives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. 优先复用新鲜 MFT 快照（仅 NTFS 卷支持，零磁盘枚举，毫秒级定位整卷项目锚点与产物目录）
        foreach (ResolvedFixedDrive drive in fixedDrives)
        {
            ct.ThrowIfCancellationRequested();
            if (!drive.IsNtfs || !TryGetFreshMftSnapshot(drive.RootPath, out ScanSnapshot? snap))
            {
                continue;
            }

            bool hasCustomOnDrive = settings.CustomWorkspaceRoots.Any(r =>
                r.StartsWith(drive.RootPath, StringComparison.OrdinalIgnoreCase));
            if (!settings.EnableSmartDiscovery && !hasCustomOnDrive)
            {
                mftCoveredDrives.Add(drive.RootPath);
                continue;
            }

            progress?.Report($"正在通过 MFT 快照智能发现 {drive.RootPath[..2]} 项目编译产物…");
            DiscoverFromMftSnapshot(
                snap!,
                settings,
                protectedTxPaths,
                dynamicStoreRoots,
                effectiveEnv,
                scannedAt,
                targetsByRule,
                seenArtifactPaths,
                scannedRoots,
                ct);
            usedMftAny = true;
            mftCoveredDrives.Add(drive.RootPath);
        }

        // 2. 对无 MFT 快照的盘符走有界并行文件系统发现（自定义目录始终扫描；非 NTFS 盘仅在用户开启开关时走自动智能发现）
        List<(string RootPath, int MaxDepth)> fsRoots = ResolveFilesystemRoots(
            fixedDrives,
            mftCoveredDrives,
            settings,
            protectedTxPaths,
            dynamicStoreRoots,
            effectiveEnv,
            skippedNonNtfsDrives,
            ct);

        DiscoverAndMeasureFilesystemRootsParallel(
            fsRoots,
            settings,
            protectedTxPaths,
            dynamicStoreRoots,
            effectiveEnv,
            scannedAt,
            targetsByRule,
            seenArtifactPaths,
            scannedRoots,
            progress,
            ct);

        return new BuildArtifactSessionSnapshot(
            targetsByRule,
            scannedRoots.OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToArray(),
            skippedNonNtfsDrives.OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToArray(),
            usedMftAny,
            settings);
    }

    private ResolvedFixedDrive[] ResolveFixedDrives(SafetyPolicyEnvironment effectiveEnv)
    {
        if (_fixedDriveRootsOverride is not null)
        {
            return _fixedDriveRootsOverride()
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Select(PathIdentityService.Normalize)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(root =>
                {
                    bool isNtfs = effectiveEnv.IsFixedNtfsVolume?.Invoke(root) ?? true;
                    string fmt = isNtfs ? "NTFS" : "ReFS";
                    string label = root.Length >= 2 && root[1] == ':' ? root[..2] : Path.GetFileName(root.TrimEnd('\\'));
                    return new ResolvedFixedDrive(root, fmt, isNtfs, $"{label} ({fmt})");
                })
                .ToArray();
        }

        try
        {
            var drives = new List<ResolvedFixedDrive>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                string root = VolumeSnapshotCache.NormalizeDriveRoot(d.RootDirectory.FullName);
                if (!seen.Add(root)) continue;

                string fmt = string.IsNullOrWhiteSpace(d.DriveFormat) ? "未知" : d.DriveFormat.Trim();
                bool isNtfs = fmt.Equals("NTFS", StringComparison.OrdinalIgnoreCase);
                drives.Add(new ResolvedFixedDrive(root, fmt, isNtfs, $"{root[..2]} ({fmt})"));
            }
            return drives.ToArray();
        }
        catch
        {
            return [];
        }
    }

    private readonly record struct ResolvedFixedDrive(
        string RootPath,
        string DriveFormat,
        bool IsNtfs,
        string DisplayTag);

    private bool TryGetFreshMftSnapshot(string driveRoot, out ScanSnapshot? snapshot)
    {
        snapshot = null;
        if (_snapshotCache is null) return false;

        VolumeSnapshotLookup? lookup = _snapshotCache.TryGet(driveRoot, runLiveProbe: true, touchAccessTime: false);
        if (lookup is null || !lookup.IsFresh) return false;

        ScanSnapshot snap = lookup.Entry.Snapshot;
        if (snap.Backend != ScanBackendKind.RawNtfsMft
            || snap.Coverage != ScanCoverageStatus.Complete
            || snap.Nodes.Length == 0)
        {
            return false;
        }

        snapshot = snap;
        return true;
    }

    private void DiscoverFromMftSnapshot(
        ScanSnapshot snapshot,
        BuildArtifactScanSettings settings,
        IReadOnlyList<string> protectedTxPaths,
        IReadOnlyList<string> dynamicStoreRoots,
        SafetyPolicyEnvironment effectiveEnv,
        DateTimeOffset scannedAt,
        Dictionary<string, List<BuildArtifactDirectoryTarget>> targetsByRule,
        HashSet<string> seenArtifactPaths,
        HashSet<string> scannedRoots,
        CancellationToken ct)
    {
        string driveRoot = VolumeSnapshotCache.NormalizeDriveRoot(snapshot.Volume.DriveRoot);
        var startNodes = new List<(int NodeId, int MaxDepth)>();

        if (settings.EnableSmartDiscovery)
        {
            startNodes.Add((snapshot.RootNodeId, 10));
            scannedRoots.Add($"{driveRoot[..2]}（MFT 全盘智能发现）");
        }
        else
        {
            foreach (string customRoot in settings.CustomWorkspaceRoots)
            {
                if (!customRoot.StartsWith(driveRoot, StringComparison.OrdinalIgnoreCase)) continue;
                if (TryLocateMftNode(snapshot, customRoot, out int nodeId))
                {
                    startNodes.Add((nodeId, CustomRootMaxDepth));
                    scannedRoots.Add(customRoot);
                }
            }
        }

        foreach (var (startNodeId, maxDepth) in startNodes)
        {
            WalkMftTree(
                snapshot,
                startNodeId,
                maxDepth,
                settings,
                protectedTxPaths,
                dynamicStoreRoots,
                effectiveEnv,
                scannedAt,
                targetsByRule,
                seenArtifactPaths,
                ct);
        }
    }

    private void WalkMftTree(
        ScanSnapshot snapshot,
        int startNodeId,
        int maxDepth,
        BuildArtifactScanSettings settings,
        IReadOnlyList<string> protectedTxPaths,
        IReadOnlyList<string> dynamicStoreRoots,
        SafetyPolicyEnvironment effectiveEnv,
        DateTimeOffset scannedAt,
        Dictionary<string, List<BuildArtifactDirectoryTarget>> targetsByRule,
        HashSet<string> seenArtifactPaths,
        CancellationToken ct)
    {
        var stack = new Stack<(int NodeId, int Depth)>();
        stack.Push((startNodeId, 0));

        while (stack.Count > 0 && seenArtifactPaths.Count < MaxArtifactsPerSession)
        {
            ct.ThrowIfCancellationRequested();
            var (nodeId, depth) = stack.Pop();
            if (depth > maxDepth) continue;

            ReadOnlySpan<int> children = snapshot.GetChildrenSpan(nodeId);
            if (children.Length == 0) continue;

            string projectPath = snapshot.GetFullPath(nodeId);
            if (IsPathExcludedByUserOrPolicy(projectPath, settings, protectedTxPaths, dynamicStoreRoots, effectiveEnv))
            {
                continue;
            }

            var childFiles = new List<(int Id, string Name)>();
            var childDirs = new List<(int Id, string Name)>();
            ClassifyMftChildren(snapshot, children, childFiles, childDirs);

            bool hasAnyAnchor = HasAnyProjectAnchorInLists(childFiles, childDirs);
            // 若当前目录含语言运行时或已安装软件指纹（如 node.exe / icudtl.dat / ffmpeg.dll / product-info.json），直接跳过整棵树
            if (BuildArtifactCatalog.LooksLikeInstalledApplicationOrRuntimeDirectory(childFiles.Select(f => f.Name), hasAnyAnchor))
            {
                continue;
            }

            var matchedChildDirIds = new HashSet<int>();
            if (hasAnyAnchor && depth > 0)
            {
                MatchMftProjectArtifacts(
                    snapshot,
                    projectPath,
                    childFiles,
                    childDirs,
                    settings,
                    protectedTxPaths,
                    dynamicStoreRoots,
                    effectiveEnv,
                    scannedAt,
                    targetsByRule,
                    seenArtifactPaths,
                    matchedChildDirIds);
            }

            if (depth >= maxDepth) continue;

            foreach (var (cid, dirName) in childDirs)
            {
                if (matchedChildDirIds.Contains(cid)) continue;
                if (IsForbiddenOrPrunedDirectoryName(dirName, depth)) continue;
                stack.Push((cid, depth + 1));
            }
        }
    }

    private static void ClassifyMftChildren(
        ScanSnapshot snapshot,
        ReadOnlySpan<int> children,
        List<(int Id, string Name)> childFiles,
        List<(int Id, string Name)> childDirs)
    {
        for (int i = 0; i < children.Length; i++)
        {
            int cid = children[i];
            ref readonly ScanNodeRecord rec = ref snapshot.Nodes[cid];
            if (rec.IsOrphaned || rec.IsIncomplete || rec.IsReparsePoint || rec.IsCloudPlaceholder)
            {
                continue;
            }

            string name = snapshot.GetNodeName(cid);
            if (rec.IsDirectory)
            {
                childDirs.Add((cid, name));
            }
            else
            {
                childFiles.Add((cid, name));
            }
        }
    }

    private void MatchMftProjectArtifacts(
        ScanSnapshot snapshot,
        string projectPath,
        List<(int Id, string Name)> childFiles,
        List<(int Id, string Name)> childDirs,
        BuildArtifactScanSettings settings,
        IReadOnlyList<string> protectedTxPaths,
        IReadOnlyList<string> dynamicStoreRoots,
        SafetyPolicyEnvironment effectiveEnv,
        DateTimeOffset scannedAt,
        Dictionary<string, List<BuildArtifactDirectoryTarget>> targetsByRule,
        HashSet<string> seenArtifactPaths,
        HashSet<int> matchedChildDirIds)
    {
        string projectName = ResolveDisplayProjectName(projectPath);
        long? cachedProjectTicks = null;

        foreach (BuildArtifactMatcherSpec spec in BuildArtifactCatalog.AllMatchers)
        {
            string? matchedAnchor = FindMatchingAnchorName(spec, childFiles, childDirs);
            if (matchedAnchor is null) continue;

            foreach (var (artifactNodeId, artifactFolderName) in FindMftMatchingArtifactDirs(snapshot, spec, childDirs))
            {
                if (seenArtifactPaths.Count >= MaxArtifactsPerSession) return;

                string artifactPath = snapshot.GetFullPath(artifactNodeId);
                if (seenArtifactPaths.Contains(artifactPath)) continue;
                if (IsPathExcludedByUserOrPolicy(artifactPath, settings, protectedTxPaths, dynamicStoreRoots, effectiveEnv)) continue;
                if (MftDirHasChildNamed(snapshot, artifactNodeId, ".git", isDirectory: true)) continue;
                if (!MftDirSatisfiesInnerAnchor(snapshot, spec, artifactFolderName, artifactNodeId)) continue;

                ref readonly ScanNodeRecord artRec = ref snapshot.Nodes[artifactNodeId];
                if (artRec.LogicalBytes <= 0 && artRec.FileCount <= 0) continue;

                DirectoryIdentity? liveId = TryReadLiveArtifactDirectoryIdentity(artifactPath);
                if (liveId is null) continue;

                matchedChildDirIds.Add(artifactNodeId);
                cachedProjectTicks ??= ComputeMftProjectLastWriteUtcTicks(snapshot, childFiles, childDirs, matchedChildDirIds);

                BuildArtifactDirectoryTarget target = CreateTarget(
                    spec,
                    artifactPath,
                    projectPath,
                    projectName,
                    artifactFolderName,
                    matchedAnchor,
                    artRec.LogicalBytes,
                    artRec.FileCount,
                    cachedProjectTicks.Value,
                    scannedAt,
                    settings.ActiveProjectProtectionDays,
                    liveId);

                AddDiscoveredTarget(targetsByRule, seenArtifactPaths, target);
            }
        }
    }

    private static List<(int NodeId, string FolderName)> FindMftMatchingArtifactDirs(
        ScanSnapshot snapshot,
        BuildArtifactMatcherSpec spec,
        List<(int Id, string Name)> childDirs)
    {
        var matches = new List<(int NodeId, string FolderName)>();
        foreach (var (cid, name) in childDirs)
        {
            if (MatchesDirectArtifactFolderName(spec, name))
            {
                matches.Add((cid, name));
            }
        }

        foreach (string rel in spec.ArtifactNestedRelativePaths)
        {
            string[] segs = rel.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length != 2) continue;

            int firstId = childDirs.FirstOrDefault(d => d.Name.Equals(segs[0], StringComparison.OrdinalIgnoreCase)).Id;
            if (firstId <= 0) continue;

            ReadOnlySpan<int> subChildren = snapshot.GetChildrenSpan(firstId);
            for (int i = 0; i < subChildren.Length; i++)
            {
                int subId = subChildren[i];
                ref readonly ScanNodeRecord subRec = ref snapshot.Nodes[subId];
                if (!subRec.IsDirectory || subRec.IsReparsePoint || subRec.IsOrphaned) continue;
                if (snapshot.GetNodeName(subId).Equals(segs[1], StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add((subId, rel));
                }
            }
        }

        return matches;
    }

    private static long ComputeMftProjectLastWriteUtcTicks(
        ScanSnapshot snapshot,
        List<(int Id, string Name)> childFiles,
        List<(int Id, string Name)> childDirs,
        HashSet<int> artifactDirIds)
    {
        long latest = 0;
        foreach (var (fid, _) in childFiles)
        {
            latest = Math.Max(latest, snapshot.Nodes[fid].LastWriteUtcTicks);
        }

        foreach (var (did, name) in childDirs)
        {
            if (artifactDirIds.Contains(did)) continue;
            if (BuildArtifactCatalog.PrunedInternalDirectoryNames.Contains(name)
                && !name.Equals(".git", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ref readonly ScanNodeRecord rec = ref snapshot.Nodes[did];
            latest = Math.Max(latest, Math.Max(rec.LastWriteUtcTicks, rec.SubtreeLatestFileWriteUtcTicks));
        }

        return latest;
    }

    private List<(string RootPath, int MaxDepth)> ResolveFilesystemRoots(
        ResolvedFixedDrive[] fixedDrives,
        HashSet<string> mftCoveredDrives,
        BuildArtifactScanSettings settings,
        IReadOnlyList<string> protectedTxPaths,
        IReadOnlyList<string> dynamicStoreRoots,
        SafetyPolicyEnvironment effectiveEnv,
        HashSet<string> skippedNonNtfsDrives,
        CancellationToken ct)
    {
        var rawCandidates = new List<(string Path, int MaxDepth)>();

        // 1. 用户显式配置的自定义工作区（无论是否为 ReFS/NTFS，只要所在盘未走 MFT 就始终扫描）
        foreach (string customRoot in settings.CustomWorkspaceRoots)
        {
            ct.ThrowIfCancellationRequested();
            if (!TryValidateCandidateRoot(customRoot, mftCoveredDrives, settings, protectedTxPaths, dynamicStoreRoots, effectiveEnv, out string? norm))
            {
                continue;
            }

            rawCandidates.Add((norm!, CustomRootMaxDepth));
        }

        if (settings.EnableSmartDiscovery)
        {
            CollectCommonUserProfileRoots(rawCandidates, mftCoveredDrives, settings, protectedTxPaths, dynamicStoreRoots, effectiveEnv, ct);
            CollectFixedDriveSmartRoots(rawCandidates, fixedDrives, mftCoveredDrives, settings, protectedTxPaths, dynamicStoreRoots, effectiveEnv, skippedNonNtfsDrives, ct);
        }

        return DeduplicateRoots(rawCandidates);
    }

    private void CollectCommonUserProfileRoots(
        List<(string Path, int MaxDepth)> candidates,
        HashSet<string> mftCoveredDrives,
        BuildArtifactScanSettings settings,
        IReadOnlyList<string> protectedTxPaths,
        IReadOnlyList<string> dynamicStoreRoots,
        SafetyPolicyEnvironment effectiveEnv,
        CancellationToken ct)
    {
        foreach (string userProfile in effectiveEnv.UserProfileRoots)
        {
            if (string.IsNullOrWhiteSpace(userProfile)) continue;

            foreach (string rel in BuildArtifactCatalog.CommonUserProfileRelativeRoots)
            {
                ct.ThrowIfCancellationRequested();
                string full = Path.Combine(userProfile, rel);
                if (TryValidateCandidateRoot(full, mftCoveredDrives, settings, protectedTxPaths, dynamicStoreRoots, effectiveEnv, out string? norm))
                {
                    candidates.Add((norm!, KnownWorkspaceMaxDepth));
                }
            }
        }
    }

    private void CollectFixedDriveSmartRoots(
        List<(string Path, int MaxDepth)> candidates,
        ResolvedFixedDrive[] fixedDrives,
        HashSet<string> mftCoveredDrives,
        BuildArtifactScanSettings settings,
        IReadOnlyList<string> protectedTxPaths,
        IReadOnlyList<string> dynamicStoreRoots,
        SafetyPolicyEnvironment effectiveEnv,
        HashSet<string> skippedNonNtfsDrives,
        CancellationToken ct)
    {
        foreach (ResolvedFixedDrive drive in fixedDrives)
        {
            ct.ThrowIfCancellationRequested();
            if (mftCoveredDrives.Contains(drive.RootPath)) continue;

            if (!drive.IsNtfs && !settings.EnableNonNtfsSmartDiscovery)
            {
                skippedNonNtfsDrives.Add(drive.DisplayTag);
                continue;
            }

            foreach (string topDir in EnumerateSafeChildDirectories(drive.RootPath))
            {
                ct.ThrowIfCancellationRequested();
                string dirName = Path.GetFileName(topDir);
                if (ShouldSkipSmartProbeDirectoryName(dirName, isDriveTopLevel: true)) continue;

                if (!TryValidateCandidateRoot(topDir, mftCoveredDrives, settings, protectedTxPaths, dynamicStoreRoots, effectiveEnv, out string? norm))
                {
                    continue;
                }

                if (BuildArtifactCatalog.KnownWorkspaceFolderNames.Contains(dirName))
                {
                    candidates.Add((norm!, KnownWorkspaceMaxDepth));
                    continue;
                }

                // 对自定义命名的顶层目录（如 E:\zwy_qm），先探测自身，再向下探测子工作区与深层项目锚点（覆盖 3 层嵌套工作区，如 E:\zwy_qm\project\zjjg-zbgs）
                CollectProbedRootsUnderTopDir(
                    norm!,
                    candidates,
                    mftCoveredDrives,
                    settings,
                    protectedTxPaths,
                    dynamicStoreRoots,
                    effectiveEnv,
                    ct);
            }
        }
    }

    private void CollectProbedRootsUnderTopDir(
        string topDir,
        List<(string Path, int MaxDepth)> candidates,
        HashSet<string> mftCoveredDrives,
        BuildArtifactScanSettings settings,
        IReadOnlyList<string> protectedTxPaths,
        IReadOnlyList<string> dynamicStoreRoots,
        SafetyPolicyEnvironment effectiveEnv,
        CancellationToken ct)
    {
        var directSubDirs = new List<string>();
        if (!TryScanDirectEntriesForMarker(topDir, directSubDirs, out bool foundDirectMarker, out bool hasRuntimeExe))
        {
            return;
        }

        if (hasRuntimeExe) return;
        if (foundDirectMarker)
        {
            candidates.Add((topDir, ProbedProjectMaxDepth));
            return;
        }

        directSubDirs.Sort(CompareSubDirProbePriority);
        int remainingMissBudget = MaxTopDirMissProbeBudget;

        foreach (string subDir in directSubDirs)
        {
            ct.ThrowIfCancellationRequested();
            string subName = Path.GetFileName(subDir);
            if (ShouldSkipSmartProbeDirectoryName(subName, isDriveTopLevel: false)) continue;

            if (!TryValidateCandidateRoot(subDir, mftCoveredDrives, settings, protectedTxPaths, dynamicStoreRoots, effectiveEnv, out string? subNorm))
            {
                continue;
            }

            if (BuildArtifactCatalog.KnownWorkspaceFolderNames.Contains(subName))
            {
                candidates.Add((subNorm!, KnownWorkspaceMaxDepth));
                continue;
            }

            if (remainingMissBudget <= 0) continue;

            if (HasProjectMarkerWithinDepth(subNorm!, MaxProbeDepthUnderSubRoot, MaxProbedDirsPerSubRoot, ref remainingMissBudget, ct))
            {
                candidates.Add((subNorm!, ProbedProjectMaxDepth));
            }
        }
    }

    private static bool ShouldSkipSmartProbeDirectoryName(string? name, bool isDriveTopLevel)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        if (name[0] == '.') return true;
        if (isDriveTopLevel && name.Equals("Users", StringComparison.OrdinalIgnoreCase)) return true;
        if (BuildArtifactCatalog.ForbiddenTraversalRootNames.Contains(name)) return true;
        if (BuildArtifactCatalog.PrunedInternalDirectoryNames.Contains(name)) return true;
        if (BuildArtifactCatalog.IsPackageStoreOrRuntimeDirectoryName(name)) return true;
        return false;
    }

    private static int CompareSubDirProbePriority(string leftPath, string rightPath)
    {
        int leftRank = GetWorkspaceProbePriorityRank(Path.GetFileName(leftPath));
        int rightRank = GetWorkspaceProbePriorityRank(Path.GetFileName(rightPath));
        int cmp = leftRank.CompareTo(rightRank);
        return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(leftPath, rightPath);
    }

    private static int GetWorkspaceProbePriorityRank(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return 2;
        if (BuildArtifactCatalog.KnownWorkspaceFolderNames.Contains(name)) return 0;

        ReadOnlySpan<string> hints = ["project", "code", "repo", "work", "dev", "src", "git", "web", "app", "service", "front", "back", "java"];
        foreach (string hint in hints)
        {
            if (name.Contains(hint, StringComparison.OrdinalIgnoreCase)) return 1;
        }
        return 2;
    }

    private bool HasProjectMarkerWithinDepth(
        string rootDir,
        int maxProbeDepth,
        int maxDirsPerSubRoot,
        ref int remainingTopDirMissBudget,
        CancellationToken ct)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((rootDir, 0));
        int probedInSub = 0;

        while (queue.Count > 0 && probedInSub < maxDirsPerSubRoot && remainingTopDirMissBudget > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = queue.Dequeue();
            probedInSub++;

            var subDirs = new List<string>();
            if (!TryScanDirectEntriesForMarker(dir, subDirs, out bool foundMarker, out bool hasRuntimeExe))
            {
                continue;
            }

            if (hasRuntimeExe) continue;
            if (foundMarker) return true;

            remainingTopDirMissBudget--;
            if (depth >= maxProbeDepth) continue;

            foreach (string sub in subDirs)
            {
                string name = Path.GetFileName(sub);
                if (ShouldSkipSmartProbeDirectoryName(name, isDriveTopLevel: false)) continue;
                queue.Enqueue((sub, depth + 1));
            }
        }

        return false;
    }

    private static bool TryScanDirectEntriesForMarker(
        string dir,
        List<string> subDirs,
        out bool foundMarker,
        out bool hasRuntimeExe)
    {
        foundMarker = false;
        hasRuntimeExe = false;
        try
        {
            int exeCount = 0;
            int dllCount = 0;
            var enumerable = new FileSystemEnumerable<(string FullPath, string Name, FileAttributes Attrs, bool IsDir)>(
                SafeFileOperations.ToExtendedPath(dir),
                static (ref FileSystemEntry e) => (SafeFileOperations.StripExtendedPrefix(e.ToFullPath()), e.FileName.ToString(), e.Attributes, e.IsDirectory),
                new EnumerationOptions
                {
                    AttributesToSkip = 0,
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = false,
                    ReturnSpecialDirectories = false
                });

            foreach (var entry in enumerable)
            {
                if ((entry.Attrs & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                {
                    continue;
                }

                if (!entry.IsDir)
                {
                    if (BuildArtifactCatalog.IsRuntimeOrInstalledAppMarkerFile(entry.Name))
                    {
                        hasRuntimeExe = true;
                        foundMarker = false;
                        subDirs.Clear();
                        return true;
                    }

                    if (entry.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exeCount++;
                    else if (entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) dllCount++;
                }

                if (BuildArtifactCatalog.IsProjectMarkerEntryName(entry.Name))
                {
                    foundMarker = true;
                    continue;
                }

                if (entry.IsDir)
                {
                    subDirs.Add(entry.FullPath);
                }
            }

            if (!foundMarker && exeCount >= 1 && dllCount >= 3)
            {
                hasRuntimeExe = true;
                subDirs.Clear();
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private void DiscoverAndMeasureFilesystemRootsParallel(
        List<(string RootPath, int MaxDepth)> fsRoots,
        BuildArtifactScanSettings settings,
        IReadOnlyList<string> protectedTxPaths,
        IReadOnlyList<string> dynamicStoreRoots,
        SafetyPolicyEnvironment effectiveEnv,
        DateTimeOffset scannedAt,
        Dictionary<string, List<BuildArtifactDirectoryTarget>> targetsByRule,
        HashSet<string> seenArtifactPaths,
        HashSet<string> scannedRoots,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        if (fsRoots.Count == 0 || seenArtifactPaths.Count >= MaxArtifactsPerSession) return;

        foreach (var (rootPath, _) in fsRoots)
        {
            scannedRoots.Add(rootPath);
        }

        // 严格遵循 CleanupScanScheduler 的物理盘限流原则：
        // 按 StorageMediaDetector 归并物理盘号（同一物理盘的不同分区共享同一桶），每块物理盘严守 1 路顺序扫描，
        // 绝不在同盘/机械盘上做小文件并发争抢；仅不同物理盘之间可各自 1 路并行。
        List<List<(string RootPath, int MaxDepth)>> diskBuckets = GroupRootsByPhysicalDisk(fsRoots);

        var claimedPaths = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        foreach (string existing in seenArtifactPaths)
        {
            claimedPaths.TryAdd(existing, 0);
        }

        var collectedTargets = new ConcurrentBag<BuildArtifactDirectoryTarget>();
        int remainingBudget = Math.Max(0, MaxArtifactsPerSession - seenArtifactPaths.Count);

        if (diskBuckets.Count <= 1)
        {
            ProcessSinglePhysicalDiskBucket(
                diskBuckets[0],
                settings,
                protectedTxPaths,
                dynamicStoreRoots,
                effectiveEnv,
                scannedAt,
                claimedPaths,
                collectedTargets,
                ref remainingBudget,
                progress,
                ct);
        }
        else
        {
            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Min(diskBuckets.Count, 3),
                CancellationToken = ct
            };
            Parallel.ForEach(diskBuckets, parallelOptions, bucket =>
                ProcessSinglePhysicalDiskBucket(
                    bucket,
                    settings,
                    protectedTxPaths,
                    dynamicStoreRoots,
                    effectiveEnv,
                    scannedAt,
                    claimedPaths,
                    collectedTargets,
                    ref remainingBudget,
                    progress,
                    ct));
        }

        foreach (BuildArtifactDirectoryTarget target in collectedTargets)
        {
            AddDiscoveredTarget(targetsByRule, seenArtifactPaths, target);
        }
    }

    private List<List<(string RootPath, int MaxDepth)>> GroupRootsByPhysicalDisk(List<(string RootPath, int MaxDepth)> fsRoots)
    {
        var buckets = new Dictionary<string, List<(string RootPath, int MaxDepth)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in fsRoots)
        {
            string diskKey = ResolvePhysicalDiskBucketKey(item.RootPath);
            if (!buckets.TryGetValue(diskKey, out List<(string RootPath, int MaxDepth)>? list))
            {
                list = [];
                buckets[diskKey] = list;
            }
            list.Add(item);
        }
        return buckets.Values.ToList();
    }

    private string ResolvePhysicalDiskBucketKey(string rootPath)
    {
        if (_fixedDriveRootsOverride is not null)
        {
            return "test-disk:0";
        }

        string driveRoot = rootPath.Length >= 3 && rootPath[1] == ':'
            ? VolumeSnapshotCache.NormalizeDriveRoot(rootPath[..3])
            : rootPath;
        int? physicalDisk = StorageMediaDetector.GetPhysicalDiskNumber(driveRoot);
        if (physicalDisk.HasValue)
        {
            return $"disk:{physicalDisk.Value}";
        }

        string label = driveRoot.Length >= 2 ? driveRoot[..2].ToUpperInvariant() : "DEFAULT";
        return $"drive:{label}";
    }

    private void ProcessSinglePhysicalDiskBucket(
        List<(string RootPath, int MaxDepth)> bucketRoots,
        BuildArtifactScanSettings settings,
        IReadOnlyList<string> protectedTxPaths,
        IReadOnlyList<string> dynamicStoreRoots,
        SafetyPolicyEnvironment effectiveEnv,
        DateTimeOffset scannedAt,
        ConcurrentDictionary<string, byte> claimedPaths,
        ConcurrentBag<BuildArtifactDirectoryTarget> collectedTargets,
        ref int remainingBudget,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var diskCandidates = new List<PendingFsArtifact>();

        foreach (var (rootPath, maxDepth) in bucketRoots)
        {
            ct.ThrowIfCancellationRequested();
            if (Volatile.Read(ref remainingBudget) <= 0) break;

            progress?.Report($"正在按项目锚点扫描编译产物：{rootPath}…");
            DiscoverCandidatesFromFilesystemRoot(
                rootPath,
                maxDepth,
                settings,
                protectedTxPaths,
                dynamicStoreRoots,
                effectiveEnv,
                claimedPaths,
                diskCandidates,
                ref remainingBudget,
                ct);
        }

        // 同物理盘内严格单路顺序统计产物目录体积，杜绝小文件随机读争抢与机械盘磁头抖动
        foreach (PendingFsArtifact item in diskCandidates)
        {
            ct.ThrowIfCancellationRequested();
            var (sizeBytes, fileCount) = MeasureDirectorySizeNoReparseFollow(item.ArtifactPath, ct);
            if (sizeBytes <= 0 && fileCount <= 0) continue;

            collectedTargets.Add(CreateTarget(
                item.Spec,
                item.ArtifactPath,
                item.ProjectPath,
                item.ProjectName,
                item.ArtifactFolderName,
                item.MatchedAnchor,
                sizeBytes,
                fileCount,
                item.ProjectLastWriteUtcTicks,
                scannedAt,
                settings.ActiveProjectProtectionDays,
                item.LiveIdentity));
        }
    }

    private void DiscoverCandidatesFromFilesystemRoot(
        string rootPath,
        int maxDepth,
        BuildArtifactScanSettings settings,
        IReadOnlyList<string> protectedTxPaths,
        IReadOnlyList<string> dynamicStoreRoots,
        SafetyPolicyEnvironment effectiveEnv,
        ConcurrentDictionary<string, byte> claimedPaths,
        List<PendingFsArtifact> pendingCandidates,
        ref int remainingBudget,
        CancellationToken ct)
    {
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((rootPath, 0));
        int visited = 0;

        while (stack.Count > 0 && Volatile.Read(ref remainingBudget) > 0 && visited < MaxDirectoriesVisitedPerDrive)
        {
            ct.ThrowIfCancellationRequested();
            var (currentDir, depth) = stack.Pop();
            visited++;

            if (depth > maxDepth) continue;
            if (IsPathExcludedByUserOrPolicy(currentDir, settings, protectedTxPaths, dynamicStoreRoots, effectiveEnv)) continue;

            if (!TryListDirectFsChildren(currentDir, out List<FsDirectChild> childFiles, out List<FsDirectChild> childDirs))
            {
                continue;
            }

            bool hasAnyAnchor = HasAnyProjectAnchorInFsLists(childFiles, childDirs);
            // 若目录直接包含运行时或已安装桌面软件指纹（如 node.exe / icudtl.dat / ffmpeg.dll / product-info.json），直接跳过整棵树
            if (BuildArtifactCatalog.LooksLikeInstalledApplicationOrRuntimeDirectory(childFiles.Select(f => f.Name), hasAnyAnchor))
            {
                continue;
            }

            var matchedChildPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (hasAnyAnchor)
            {
                CollectFsProjectArtifactCandidates(
                    currentDir,
                    childFiles,
                    childDirs,
                    settings,
                    protectedTxPaths,
                    dynamicStoreRoots,
                    effectiveEnv,
                    claimedPaths,
                    pendingCandidates,
                    matchedChildPaths,
                    ref remainingBudget,
                    ct);
            }

            if (depth >= maxDepth) continue;

            bool isJavaBuildModule = HasJavaBuildManifest(childFiles);
            foreach (FsDirectChild sub in childDirs)
            {
                if (matchedChildPaths.Contains(sub.FullPath)) continue;
                if (IsForbiddenOrPrunedDirectoryName(sub.Name, depth + 1)) continue;
                if (isJavaBuildModule && IsJavaStandardSourceSubtree(sub.Name, sub.FullPath)) continue;
                stack.Push((sub.FullPath, depth + 1));
            }
        }
    }

    private void CollectFsProjectArtifactCandidates(
        string projectPath,
        List<FsDirectChild> childFiles,
        List<FsDirectChild> childDirs,
        BuildArtifactScanSettings settings,
        IReadOnlyList<string> protectedTxPaths,
        IReadOnlyList<string> dynamicStoreRoots,
        SafetyPolicyEnvironment effectiveEnv,
        ConcurrentDictionary<string, byte> claimedPaths,
        List<PendingFsArtifact> pendingCandidates,
        HashSet<string> matchedChildPaths,
        ref int remainingBudget,
        CancellationToken ct)
    {
        string projectName = ResolveDisplayProjectName(projectPath);
        long? cachedProjectTicks = null;

        foreach (BuildArtifactMatcherSpec spec in BuildArtifactCatalog.AllMatchers)
        {
            string? matchedAnchor = FindMatchingFsAnchorName(spec, childFiles, childDirs);
            if (matchedAnchor is null) continue;

            foreach (var (artifactPath, artifactFolderName) in FindFsMatchingArtifactDirs(projectPath, spec, childDirs))
            {
                ct.ThrowIfCancellationRequested();
                if (Volatile.Read(ref remainingBudget) <= 0) return;
                if (claimedPaths.ContainsKey(artifactPath)) continue;
                if (IsPathExcludedByUserOrPolicy(artifactPath, settings, protectedTxPaths, dynamicStoreRoots, effectiveEnv)) continue;
                if (Directory.Exists(Path.Combine(SafeFileOperations.ToExtendedPath(artifactPath), ".git"))) continue;
                if (!FsDirSatisfiesInnerAnchor(spec, artifactFolderName, artifactPath)) continue;

                DirectoryIdentity? liveId = TryReadLiveArtifactDirectoryIdentity(artifactPath);
                if (liveId is null) continue;

                if (!claimedPaths.TryAdd(artifactPath, 0)) continue;
                if (Interlocked.Decrement(ref remainingBudget) < 0) return;

                matchedChildPaths.Add(artifactPath);
                cachedProjectTicks ??= ComputeFsProjectLastWriteUtcTicks(projectPath, childFiles, childDirs, matchedChildPaths);

                pendingCandidates.Add(new PendingFsArtifact(
                    spec,
                    artifactPath,
                    projectPath,
                    projectName,
                    artifactFolderName,
                    matchedAnchor,
                    cachedProjectTicks.Value,
                    liveId));
            }
        }
    }

    private static bool HasJavaBuildManifest(List<FsDirectChild> childFiles)
    {
        foreach (FsDirectChild f in childFiles)
        {
            if (f.Name.Equals("pom.xml", StringComparison.OrdinalIgnoreCase)
                || f.Name.Equals("build.gradle", StringComparison.OrdinalIgnoreCase)
                || f.Name.Equals("build.gradle.kts", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsJavaStandardSourceSubtree(string dirName, string fullPath)
    {
        if (!dirName.Equals("src", StringComparison.OrdinalIgnoreCase)) return false;
        string ext = SafeFileOperations.ToExtendedPath(fullPath);
        return Directory.Exists(Path.Combine(ext, "main")) || Directory.Exists(Path.Combine(ext, "test"));
    }

    private sealed record PendingFsArtifact(
        BuildArtifactMatcherSpec Spec,
        string ArtifactPath,
        string ProjectPath,
        string ProjectName,
        string ArtifactFolderName,
        string MatchedAnchor,
        long ProjectLastWriteUtcTicks,
        DirectoryIdentity LiveIdentity);

    private static List<(string ArtifactPath, string FolderName)> FindFsMatchingArtifactDirs(
        string projectPath,
        BuildArtifactMatcherSpec spec,
        List<FsDirectChild> childDirs)
    {
        var matches = new List<(string ArtifactPath, string FolderName)>();
        foreach (FsDirectChild dir in childDirs)
        {
            if (MatchesDirectArtifactFolderName(spec, dir.Name))
            {
                matches.Add((dir.FullPath, dir.Name));
            }
        }

        foreach (string rel in spec.ArtifactNestedRelativePaths)
        {
            string nestedPath = PathIdentityService.Normalize(Path.Combine(projectPath, rel));
            string ext = SafeFileOperations.ToExtendedPath(nestedPath);
            if (!Directory.Exists(ext)) continue;
            try
            {
                FileAttributes attrs = File.GetAttributes(ext);
                if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                matches.Add((nestedPath, rel));
            }
            catch
            {
            }
        }

        return matches;
    }

    private static (long SizeBytes, int FileCount) MeasureDirectorySizeNoReparseFollow(string rootDir, CancellationToken ct)
    {
        long totalBytes = 0;
        int fileCount = 0;
        var stack = new Stack<string>();
        stack.Push(rootDir);

        var options = new EnumerationOptions
        {
            AttributesToSkip = 0,
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            ReturnSpecialDirectories = false
        };

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string dir = stack.Pop();
            try
            {
                var enumerable = new FileSystemEnumerable<(string FullPath, FileAttributes Attrs, long Length, bool IsDir)>(
                    SafeFileOperations.ToExtendedPath(dir),
                    static (ref FileSystemEntry e) => (
                        e.IsDirectory ? SafeFileOperations.StripExtendedPrefix(e.ToFullPath()) : string.Empty,
                        e.Attributes,
                        e.IsDirectory ? 0L : e.Length,
                        e.IsDirectory),
                    options);

                foreach (var item in enumerable)
                {
                    if ((item.Attrs & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                    {
                        continue;
                    }

                    if (item.IsDir)
                    {
                        stack.Push(item.FullPath);
                    }
                    else
                    {
                        totalBytes += item.Length;
                        fileCount++;
                    }
                }
            }
            catch
            {
            }
        }

        return (totalBytes, fileCount);
    }

    private static long ComputeFsProjectLastWriteUtcTicks(
        string projectPath,
        List<FsDirectChild> childFiles,
        List<FsDirectChild> childDirs,
        HashSet<string> matchedArtifactPaths)
    {
        long latest = 0;
        foreach (FsDirectChild f in childFiles)
        {
            latest = Math.Max(latest, f.LastWriteUtcTicks);
        }

        // 快速检查当前目录及多模块父工程的 .git/index、.git/HEAD、.git/logs/HEAD（能精准反映最近 git 提交/暂存活动）
        latest = Math.Max(latest, ReadGitActivityTicksUpToParent(projectPath));

        foreach (FsDirectChild d in childDirs)
        {
            if (matchedArtifactPaths.Contains(d.FullPath)) continue;
            if (d.Name.Length > 0 && d.Name[0] == '.') continue;
            if (BuildArtifactCatalog.PrunedInternalDirectoryNames.Contains(d.Name)) continue;

            latest = Math.Max(latest, d.LastWriteUtcTicks);
            // 向源码子目录再探测一层文件修改时间，避免只改 src 下文件时父目录时间戳未变
            latest = Math.Max(latest, ReadDirectChildrenLatestTicks(d.FullPath));
        }

        return latest;
    }

    private static long ReadGitActivityTicksUpToParent(string projectPath)
    {
        long latest = ReadGitDirActivityTicks(projectPath);
        string? current = Path.GetDirectoryName(projectPath.TrimEnd('\\'));

        for (int level = 0; level < 2 && !string.IsNullOrWhiteSpace(current); level++)
        {
            if (!DirectoryLooksLikeParentProject(current)) break;
            long parentGit = ReadGitDirActivityTicks(current);
            if (parentGit > 0)
            {
                return Math.Max(latest, parentGit);
            }
            current = Path.GetDirectoryName(current.TrimEnd('\\'));
        }

        return latest;
    }

    private static long ReadGitDirActivityTicks(string dirPath)
    {
        long latest = 0;
        string gitDir = Path.Combine(dirPath, ".git");
        foreach (string gitSignal in new[] { Path.Combine(gitDir, "index"), Path.Combine(gitDir, "HEAD"), Path.Combine(gitDir, "logs", "HEAD") })
        {
            try
            {
                string ext = SafeFileOperations.ToExtendedPath(gitSignal);
                if (File.Exists(ext))
                {
                    latest = Math.Max(latest, File.GetLastWriteTimeUtc(ext).Ticks);
                }
            }
            catch
            {
            }
        }
        return latest;
    }

    private static string ResolveDisplayProjectName(string projectPath)
    {
        string trimmed = projectPath.TrimEnd('\\');
        string leaf = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(leaf)) return trimmed;

        string? parentDir = Path.GetDirectoryName(trimmed);
        if (string.IsNullOrWhiteSpace(parentDir) || parentDir.Length <= 3) return leaf;

        if (DirectoryLooksLikeParentProject(parentDir))
        {
            string parentLeaf = Path.GetFileName(parentDir.TrimEnd('\\'));
            if (!string.IsNullOrWhiteSpace(parentLeaf))
            {
                return $"{parentLeaf}\\{leaf}";
            }
        }

        return leaf;
    }

    private static bool DirectoryLooksLikeParentProject(string dirPath)
    {
        string ext = SafeFileOperations.ToExtendedPath(dirPath);
        if (Directory.Exists(Path.Combine(ext, ".git"))) return true;

        string[] parentMarkers =
        [
            "pom.xml",
            "settings.gradle",
            "settings.gradle.kts",
            "Cargo.toml",
            "package.json",
            "pnpm-workspace.yaml",
            "Directory.Build.props"
        ];

        foreach (string marker in parentMarkers)
        {
            if (File.Exists(Path.Combine(ext, marker))) return true;
        }

        return false;
    }

    private static long ReadDirectChildrenLatestTicks(string dir)
    {
        long latest = 0;
        try
        {
            var enumerable = new FileSystemEnumerable<long>(
                SafeFileOperations.ToExtendedPath(dir),
                static (ref FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) != 0 ? 0L : e.LastWriteTimeUtc.UtcTicks,
                new EnumerationOptions
                {
                    AttributesToSkip = 0,
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = false,
                    ReturnSpecialDirectories = false
                });

            int checkedCount = 0;
            foreach (long ticks in enumerable)
            {
                if (ticks > latest) latest = ticks;
                if (++checkedCount >= 64) break;
            }
        }
        catch
        {
        }

        return latest;
    }

    private static BuildArtifactDirectoryTarget CreateTarget(
        BuildArtifactMatcherSpec spec,
        string artifactPath,
        string projectPath,
        string projectName,
        string artifactFolderName,
        string matchedAnchor,
        long sizeBytes,
        int fileCount,
        long projectLastWriteUtcTicks,
        DateTimeOffset scannedAt,
        int activeProtectionDays,
        DirectoryIdentity liveIdentity)
    {
        int inactiveDays = projectLastWriteUtcTicks > 0
            ? Math.Max(0, (int)Math.Floor((scannedAt.UtcDateTime - new DateTime(projectLastWriteUtcTicks, DateTimeKind.Utc)).TotalDays))
            : 999;

        bool isActiveProtected = activeProtectionDays > 0 && inactiveDays < activeProtectionDays;
        string? activeReason = isActiveProtected
            ? (inactiveDays == 0 ? "今天有修改 · 活跃项目默认跳过" : $"{inactiveDays} 天前有修改 · 活跃项目默认跳过")
            : null;

        return new BuildArtifactDirectoryTarget(
            RuleId: spec.RuleId,
            ArtifactPath: artifactPath,
            ProjectRootPath: projectPath,
            ProjectName: projectName,
            ArtifactFolderName: artifactFolderName,
            MatchedAnchor: matchedAnchor,
            SizeBytes: sizeBytes,
            FileCount: fileCount,
            ProjectLastWriteUtcTicks: projectLastWriteUtcTicks,
            InactiveDays: inactiveDays,
            IsActiveProtected: isActiveProtected,
            ActiveProtectionReason: activeReason,
            ExpectedIdentity: liveIdentity,
            MayContainInternalReparsePoints: spec.MayContainInternalReparsePoints);
    }

    private static void AddDiscoveredTarget(
        Dictionary<string, List<BuildArtifactDirectoryTarget>> targetsByRule,
        HashSet<string> seenArtifactPaths,
        BuildArtifactDirectoryTarget target)
    {
        if (!seenArtifactPaths.Add(target.ArtifactPath)) return;
        if (!targetsByRule.TryGetValue(target.RuleId, out List<BuildArtifactDirectoryTarget>? list))
        {
            list = [];
            targetsByRule[target.RuleId] = list;
        }
        list.Add(target);
    }

    private DirectoryIdentity? TryReadLiveArtifactDirectoryIdentity(string artifactPath)
    {
        try
        {
            DirectoryIdentity? id = _identity.ReadIfExists(artifactPath);
            if (id is null || !id.IsDirectory || id.IsReparsePoint)
            {
                return null;
            }
            return id;
        }
        catch
        {
            return null;
        }
    }

    private bool TryValidateCandidateRoot(
        string rawPath,
        HashSet<string> mftCoveredDrives,
        BuildArtifactScanSettings settings,
        IReadOnlyList<string> protectedTxPaths,
        IReadOnlyList<string> dynamicStoreRoots,
        SafetyPolicyEnvironment effectiveEnv,
        out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(rawPath)) return false;

        try
        {
            string norm = PathIdentityService.Normalize(rawPath);
            if (norm.Length < 3 || norm[1] != ':') return false;

            string driveRoot = VolumeSnapshotCache.NormalizeDriveRoot(norm[..3]);
            if (mftCoveredDrives.Contains(driveRoot)) return false;

            string ext = SafeFileOperations.ToExtendedPath(norm);
            if (!Directory.Exists(ext)) return false;

            FileAttributes attrs = File.GetAttributes(ext);
            if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return false;

            if (IsPathExcludedByUserOrPolicy(norm, settings, protectedTxPaths, dynamicStoreRoots, effectiveEnv)) return false;

            normalized = norm;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static List<(string RootPath, int MaxDepth)> DeduplicateRoots(List<(string Path, int MaxDepth)> raw)
    {
        var sorted = raw
            .OrderBy(r => r.Path.Length)
            .ThenByDescending(r => r.MaxDepth)
            .ToList();

        var kept = new List<(string RootPath, int MaxDepth)>();
        foreach (var item in sorted)
        {
            bool coveredByAncestor = kept.Any(existing => PathIdentityService.IsWithin(item.Path, existing.RootPath));
            if (!coveredByAncestor)
            {
                kept.Add((item.Path, item.MaxDepth));
            }
        }

        return kept;
    }

    private static bool IsPathExcludedByUserOrPolicy(
        string path,
        BuildArtifactScanSettings settings,
        IReadOnlyList<string> protectedTxPaths,
        IReadOnlyList<string> dynamicStoreRoots,
        SafetyPolicyEnvironment effectiveEnv)
    {
        if (BuildArtifactCatalog.HasPackageStoreOrRuntimeSegment(path)
            || BuildArtifactCatalog.HasInstalledAppBundleSegment(path))
        {
            return true;
        }

        foreach (string storeRoot in dynamicStoreRoots)
        {
            if (PathIdentityService.IsWithin(path, storeRoot))
            {
                return true;
            }
        }

        foreach (string excluded in settings.ExcludedWorkspaceRoots)
        {
            if (PathIdentityService.IsWithin(path, excluded))
            {
                return true;
            }
        }

        CleanupExclusionVerdict verdict = CleanupExclusionPolicy.EvaluateFileForRuleCleanup(
            path,
            protectedTxPaths,
            effectiveEnv,
            isKnownBrowserCacheRule: false);
        if (verdict.IsExcluded)
        {
            return true;
        }

        // 绝不进入系统目录、Program Files、ProgramData、AppData
        if (BuildArtifactCatalog.IsUnderForbiddenSystemOrAppData(path, effectiveEnv))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// 收集本机已配置的包管理器缓存、全局依赖 prefix 与 SDK 根目录（.npmrc + 常见环境变量），
    /// 确保编译产物扫描器绝不进入这些工具缓存目录误清已解包依赖内部的 dist/build。
    /// </summary>
    private static string[] CollectDynamicPackageStoreAndSdkRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddRoot(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            foreach (string part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string trimmed = part.Trim().Trim('"', '\'');
                if (trimmed.Length < 4 || trimmed[1] != ':') continue;
                try
                {
                    string norm = PathIdentityService.Normalize(trimmed);
                    if (norm.Length > 3) roots.Add(norm);
                }
                catch
                {
                }
            }
        }

        string[] envNames =
        [
            "NPM_CONFIG_CACHE", "npm_config_cache", "NPM_CONFIG_PREFIX", "npm_config_prefix",
            "YARN_CACHE_FOLDER", "PNPM_HOME", "BUN_INSTALL", "BUN_INSTALL_CACHE_DIR",
            "PIP_CACHE_DIR", "UV_CACHE_DIR", "CONDA_PKGS_DIRS",
            "GRADLE_USER_HOME", "MAVEN_HOME", "M2_HOME", "JAVA_HOME",
            "CARGO_HOME", "RUSTUP_HOME", "GOCACHE", "GOMODCACHE", "GOPATH", "GOROOT",
            "NUGET_PACKAGES", "COMPOSER_CACHE_DIR", "ANDROID_HOME", "ANDROID_SDK_ROOT"
        ];
        foreach (string envName in envNames)
        {
            TryAddRoot(Environment.GetEnvironmentVariable(envName));
        }

        // 读取 ~/.npmrc 中的 cache= 与 prefix=
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            string npmrcPath = Path.Combine(userProfile, ".npmrc");
            if (File.Exists(npmrcPath))
            {
                try
                {
                    foreach (string line in File.ReadLines(npmrcPath))
                    {
                        string trimmed = line.Trim();
                        if (trimmed.StartsWith('#') || trimmed.StartsWith(';')) continue;
                        int eq = trimmed.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = trimmed[..eq].Trim();
                        if (key.Equals("cache", StringComparison.OrdinalIgnoreCase)
                            || key.Equals("prefix", StringComparison.OrdinalIgnoreCase))
                        {
                            TryAddRoot(trimmed[(eq + 1)..]);
                        }
                    }
                }
                catch
                {
                }
            }
        }

        return roots.ToArray();
    }

    private static bool IsForbiddenOrPrunedDirectoryName(string name, int depth)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        if (name[0] == '.') return true;
        if (depth <= 1 && BuildArtifactCatalog.ForbiddenTraversalRootNames.Contains(name)) return true;
        if (BuildArtifactCatalog.PrunedInternalDirectoryNames.Contains(name)) return true;
        if (BuildArtifactCatalog.IsPackageStoreOrRuntimeDirectoryName(name)) return true;
        return false;
    }

    private static bool MatchesDirectArtifactFolderName(BuildArtifactMatcherSpec spec, string folderName)
    {
        if (spec.ArtifactDirectoryNames.Contains(folderName, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (string wc in spec.ArtifactDirectoryWildcards)
        {
            if (FileSystemName.MatchesSimpleExpression(wc, folderName, ignoreCase: true))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAnyProjectAnchorInLists(List<(int Id, string Name)> files, List<(int Id, string Name)> dirs)
    {
        foreach (var (_, name) in files)
        {
            if (BuildArtifactCatalog.IsProjectMarkerEntryName(name) || name.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (var (_, name) in dirs)
        {
            if (BuildArtifactCatalog.IsProjectMarkerEntryName(name))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAnyProjectAnchorInFsLists(List<FsDirectChild> files, List<FsDirectChild> dirs)
    {
        foreach (FsDirectChild f in files)
        {
            if (BuildArtifactCatalog.IsProjectMarkerEntryName(f.Name) || f.Name.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (FsDirectChild d in dirs)
        {
            if (BuildArtifactCatalog.IsProjectMarkerEntryName(d.Name))
            {
                return true;
            }
        }

        return false;
    }

    private static string? FindMatchingAnchorName(
        BuildArtifactMatcherSpec spec,
        List<(int Id, string Name)> files,
        List<(int Id, string Name)> dirs)
    {
        var source = spec.RequireSiblingAnchorDirectories ? dirs : files;
        string? primary = FindFirstAnchor(spec.RequiredSiblingAnchors, source);
        if (primary is null) return null;

        if (spec.SecondaryRequiredSiblingAnchors is { Length: > 0 })
        {
            string? secondary = FindFirstAnchor(spec.SecondaryRequiredSiblingAnchors, source);
            if (secondary is null) return null;
            return $"{primary} + {secondary}";
        }

        return primary;
    }

    private static string? FindFirstAnchor(string[] patterns, List<(int Id, string Name)> entries)
    {
        foreach (string pat in patterns)
        {
            foreach (var (_, name) in entries)
            {
                if (BuildArtifactCatalog.MatchesAnchorPattern(name, pat))
                {
                    return name;
                }
            }
        }
        return null;
    }

    private static string? FindMatchingFsAnchorName(
        BuildArtifactMatcherSpec spec,
        List<FsDirectChild> files,
        List<FsDirectChild> dirs)
    {
        var source = spec.RequireSiblingAnchorDirectories ? dirs : files;
        string? primary = FindFirstFsAnchor(spec.RequiredSiblingAnchors, source);
        if (primary is null) return null;

        if (spec.SecondaryRequiredSiblingAnchors is { Length: > 0 })
        {
            string? secondary = FindFirstFsAnchor(spec.SecondaryRequiredSiblingAnchors, source);
            if (secondary is null) return null;
            return $"{primary} + {secondary}";
        }

        return primary;
    }

    private static string? FindFirstFsAnchor(string[] patterns, List<FsDirectChild> entries)
    {
        foreach (string pat in patterns)
        {
            foreach (FsDirectChild entry in entries)
            {
                if (BuildArtifactCatalog.MatchesAnchorPattern(entry.Name, pat))
                {
                    return entry.Name;
                }
            }
        }
        return null;
    }

    private static bool MftDirHasChildNamed(ScanSnapshot snapshot, int dirNodeId, string expectedName, bool isDirectory)
    {
        ReadOnlySpan<int> children = snapshot.GetChildrenSpan(dirNodeId);
        for (int i = 0; i < children.Length; i++)
        {
            int cid = children[i];
            ref readonly ScanNodeRecord rec = ref snapshot.Nodes[cid];
            if (rec.IsOrphaned || rec.IsDirectory != isDirectory) continue;
            if (snapshot.GetNodeName(cid).Equals(expectedName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool MftDirSatisfiesInnerAnchor(
        ScanSnapshot snapshot,
        BuildArtifactMatcherSpec spec,
        string artifactFolderName,
        int artifactNodeId)
    {
        if (spec.RequiredInnerFiles is null || spec.RequiredInnerFiles.Length == 0)
        {
            return true;
        }

        if (spec.RuleId.Equals(BuildArtifactCatalog.RuleCppCMake, StringComparison.OrdinalIgnoreCase)
            && artifactFolderName.StartsWith("cmake-build-", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (string required in spec.RequiredInnerFiles)
        {
            if (MftDirHasChildNamed(snapshot, artifactNodeId, required, isDirectory: false))
            {
                return true;
            }
        }

        return false;
    }

    private static bool FsDirSatisfiesInnerAnchor(
        BuildArtifactMatcherSpec spec,
        string artifactFolderName,
        string artifactPath)
    {
        if (spec.RequiredInnerFiles is null || spec.RequiredInnerFiles.Length == 0)
        {
            return true;
        }

        if (spec.RuleId.Equals(BuildArtifactCatalog.RuleCppCMake, StringComparison.OrdinalIgnoreCase)
            && artifactFolderName.StartsWith("cmake-build-", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string ext = SafeFileOperations.ToExtendedPath(artifactPath);
        foreach (string required in spec.RequiredInnerFiles)
        {
            if (File.Exists(Path.Combine(ext, required)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryLocateMftNode(ScanSnapshot snapshot, string targetPath, out int nodeId)
    {
        nodeId = -1;
        string scanRoot = string.IsNullOrWhiteSpace(snapshot.ScanRootPath)
            ? snapshot.Volume.DriveRoot
            : snapshot.ScanRootPath;
        string normScanRoot = PathIdentityService.Normalize(scanRoot);
        string normTarget = PathIdentityService.Normalize(targetPath);
        if (!PathIdentityService.IsWithin(normTarget, normScanRoot)) return false;

        int current = snapshot.RootNodeId;
        if (!normTarget.Equals(normScanRoot, StringComparison.OrdinalIgnoreCase))
        {
            string rel = normTarget[normScanRoot.TrimEnd('\\').Length..].TrimStart('\\');
            foreach (string seg in rel.Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                if (snapshot.Nodes[current].IsReparsePoint) return false;
                int next = FindMftChildDir(snapshot, current, seg);
                if (next < 0) return false;
                current = next;
            }
        }

        ref readonly ScanNodeRecord rec = ref snapshot.Nodes[current];
        if (!rec.IsDirectory || rec.IsReparsePoint || rec.IsOrphaned) return false;
        nodeId = current;
        return true;
    }

    private static int FindMftChildDir(ScanSnapshot snapshot, int parentId, string name)
    {
        ReadOnlySpan<int> children = snapshot.GetChildrenSpan(parentId);
        for (int i = 0; i < children.Length; i++)
        {
            int cid = children[i];
            ref readonly ScanNodeRecord rec = ref snapshot.Nodes[cid];
            if (rec.IsDirectory && !rec.IsOrphaned && snapshot.GetNodeName(cid).Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return cid;
            }
        }
        return -1;
    }

    private static IEnumerable<string> EnumerateSafeChildDirectories(string parentDir)
    {
        var dirs = new List<string>();
        try
        {
            var enumerable = new FileSystemEnumerable<(string FullPath, FileAttributes Attrs)>(
                SafeFileOperations.ToExtendedPath(parentDir),
                static (ref FileSystemEntry e) => (SafeFileOperations.StripExtendedPrefix(e.ToFullPath()), e.Attributes),
                new EnumerationOptions
                {
                    AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = false,
                    ReturnSpecialDirectories = false
                });

            foreach (var item in enumerable)
            {
                if ((item.Attrs & FileAttributes.Directory) == 0) continue;
                if ((item.Attrs & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) continue;
                dirs.Add(item.FullPath);
            }
        }
        catch
        {
        }

        return dirs;
    }

    private static bool TryListDirectFsChildren(
        string dir,
        out List<FsDirectChild> files,
        out List<FsDirectChild> dirs)
    {
        files = [];
        dirs = [];
        try
        {
            var enumerable = new FileSystemEnumerable<FsDirectChild>(
                SafeFileOperations.ToExtendedPath(dir),
                static (ref FileSystemEntry e) => new FsDirectChild(
                    SafeFileOperations.StripExtendedPrefix(e.ToFullPath()),
                    e.FileName.ToString(),
                    e.Attributes,
                    e.LastWriteTimeUtc.UtcTicks,
                    e.IsDirectory),
                new EnumerationOptions
                {
                    AttributesToSkip = 0,
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = false,
                    ReturnSpecialDirectories = false
                });

            foreach (FsDirectChild entry in enumerable)
            {
                if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                {
                    continue;
                }

                if (entry.IsDirectory)
                {
                    dirs.Add(entry);
                }
                else
                {
                    files.Add(entry);
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private readonly record struct FsDirectChild(
        string FullPath,
        string Name,
        FileAttributes Attributes,
        long LastWriteUtcTicks,
        bool IsDirectory);
}
