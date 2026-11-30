using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MigrationCore.Models.Cleanup;

namespace MigrationCore.Services.Cleanup;

internal sealed record DockerVhdxInfo(string FullPath, long PhysicalBytes, string DriveLabel);

internal enum DockerDaemonStatus
{
    Ready = 0,
    NotInstalled = 1,
    DaemonNotRunning = 2,
    QueryFailed = 3
}

/// <summary>
/// 单次扫描会话内共享的 Docker 探测与资源分布快照缓存，确保多条 Docker 规则只触发一次 CLI 查询。
/// </summary>
internal sealed class DockerScanSessionCache
{
    private readonly object _sync = new();
    private DockerScanData? _cached;

    internal DockerScanData GetOrCapture(Func<DockerScanData> capture)
    {
        lock (_sync)
        {
            _cached ??= capture();
            return _cached;
        }
    }
}

internal sealed record DockerImageEntry(
    string Id,
    string Repository,
    string Tag,
    long SizeBytes,
    long UniqueSizeBytes,
    int ContainerCount)
{
    public bool IsDangling =>
        string.Equals(Repository, "<none>", StringComparison.OrdinalIgnoreCase)
        && string.Equals(Tag, "<none>", StringComparison.OrdinalIgnoreCase);

    public string DisplayName => IsDangling
        ? $"<none>:<none> ({ShortId})"
        : string.Equals(Tag, "<none>", StringComparison.OrdinalIgnoreCase)
            ? $"{Repository}:<none>（按摘要引用 · {ShortId}）"
            : $"{Repository}:{Tag} ({ShortId})";

    public string ShortId => Id.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
        ? (Id.Length > 19 ? Id[7..19] : Id[7..])
        : (Id.Length > 12 ? Id[..12] : Id);
}

internal sealed record DockerContainerEntry(
    string Id,
    string Name,
    string Image,
    string State,
    string StatusText,
    long WritableBytes)
{
    public bool IsStopped =>
        State.Equals("exited", StringComparison.OrdinalIgnoreCase)
        || State.Equals("created", StringComparison.OrdinalIgnoreCase)
        || State.Equals("dead", StringComparison.OrdinalIgnoreCase);

    public string ShortId => Id.Length > 12 ? Id[..12] : Id;
}

internal sealed record DockerVolumeEntry(
    string Name,
    long SizeBytes,
    int Links,
    bool IsAnonymous);

internal sealed record DockerBuildCacheEntry(
    string Id,
    string CacheType,
    string Description,
    long SizeBytes,
    bool InUse);

internal sealed record DockerScanData(
    DockerDaemonStatus Status,
    string? DockerExecutable,
    string StatusMessage,
    DockerVhdxInfo? Vhdx,
    long TotalInternalBytes,
    long ImagesReclaimableBytes,
    long ContainersReclaimableBytes,
    long VolumesReclaimableBytes,
    long BuildCacheReclaimableBytes,
    DockerImageEntry[] DanglingImages,
    DockerImageEntry[] UnusedTaggedImages,
    DockerContainerEntry[] StoppedContainers,
    DockerVolumeEntry[] UnusedAnonymousVolumes,
    DockerVolumeEntry[] UnusedNamedVolumes,
    DockerBuildCacheEntry[] UnusedBuildCacheEntries,
    long DanglingImagesBytes,
    long UnusedTaggedImagesBytes,
    long StoppedContainersBytes,
    long UnusedAnonymousVolumesBytes,
    long UnusedNamedVolumesBytes,
    long BuildCacheBytes);

/// <summary>
/// Docker 镜像、构建缓存、已停止容器与未挂载数据卷的只读扫描与白名单 CLI 执行器：
/// 1. 未安装或未启动 Docker 时立即跳过需要引擎的数据（不自动拉起 Docker Desktop），仍提供 VHDX 只读物理审计；
/// 2. 扫描结果原子化拆分，总可回收体积与 docker system df 对齐，零重复计重；
/// 3. 未使用镜像、已停止容器、匿名卷与命名卷严格按本次冻结快照逐项清理（所见即所删、不强删在用资源）。
/// </summary>
internal sealed partial class CleanupDockerHandlers
{
    private static readonly TimeSpan DaemonProbeTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(12);

    private readonly Func<string[], TimeSpan, CancellationToken, (int ExitCode, string StdOut, string StdErr)>? _readOnlyRunnerOverride;
    private readonly Func<string[], CancellationToken, Action<string>?, Task<(int ExitCode, string Output)>>? _execRunnerOverride;
    private readonly Func<DockerVhdxInfo?>? _vhdxProbeOverride;
    private readonly Func<string?>? _dockerExeResolverOverride;

    [GeneratedRegex(@"^[0-9a-f]{64}$", RegexOptions.Compiled)]
    private static partial Regex Hex64Regex();

    [GeneratedRegex(@"^(sha256:)?[0-9a-fA-F]{12,64}$", RegexOptions.Compiled)]
    private static partial Regex DockerIdRegex();

    [GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,254}$", RegexOptions.Compiled)]
    private static partial Regex DockerVolumeNameRegex();

    [GeneratedRegex(@"(?:Total reclaimed space|Total):\s*([0-9.]+\s*[a-zA-Z]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ReclaimedSpaceRegex();

    public CleanupDockerHandlers(
        Func<string[], TimeSpan, CancellationToken, (int ExitCode, string StdOut, string StdErr)>? readOnlyRunnerOverride = null,
        Func<string[], CancellationToken, Action<string>?, Task<(int ExitCode, string Output)>>? execRunnerOverride = null,
        Func<DockerVhdxInfo?>? vhdxProbeOverride = null,
        Func<string?>? dockerExeResolverOverride = null)
    {
        _readOnlyRunnerOverride = readOnlyRunnerOverride;
        _execRunnerOverride = execRunnerOverride;
        _vhdxProbeOverride = vhdxProbeOverride;
        _dockerExeResolverOverride = dockerExeResolverOverride;
    }

    internal static bool IsDockerApiKind(CleanupOfficialApiKind kind) => kind is
        CleanupOfficialApiKind.DockerDanglingImages
        or CleanupOfficialApiKind.DockerBuildCache
        or CleanupOfficialApiKind.DockerUnusedImages
        or CleanupOfficialApiKind.DockerStoppedContainers
        or CleanupOfficialApiKind.DockerUnusedAnonymousVolumes
        or CleanupOfficialApiKind.DockerUnusedNamedVolumes;

    public CleanupRuleScanResult ScanDockerRule(
        CleanupRuleDefinition rule,
        string[] blockingProcesses,
        DateTimeOffset scannedAt,
        DockerScanSessionCache? sessionCache,
        CancellationToken ct)
    {
        DockerScanData data = sessionCache is not null
            ? sessionCache.GetOrCapture(() => CaptureDockerScanData(ct))
            : CaptureDockerScanData(ct);

        if (data.Status != DockerDaemonStatus.Ready)
        {
            string note = AppendVhdxDiagnosis(data.StatusMessage, data);
            return CleanupRuleScanner.EmptyRuleResult(rule, blockingProcesses, scannedAt, note);
        }

        return rule.OfficialApiKind switch
        {
            CleanupOfficialApiKind.DockerDanglingImages => BuildDanglingImagesResult(rule, blockingProcesses, scannedAt, data),
            CleanupOfficialApiKind.DockerBuildCache => BuildBuildCacheResult(rule, blockingProcesses, scannedAt, data),
            CleanupOfficialApiKind.DockerUnusedImages => BuildUnusedImagesResult(rule, blockingProcesses, scannedAt, data),
            CleanupOfficialApiKind.DockerStoppedContainers => BuildStoppedContainersResult(rule, blockingProcesses, scannedAt, data),
            CleanupOfficialApiKind.DockerUnusedAnonymousVolumes => BuildVolumesResult(rule, blockingProcesses, scannedAt, data, isAnonymous: true),
            CleanupOfficialApiKind.DockerUnusedNamedVolumes => BuildVolumesResult(rule, blockingProcesses, scannedAt, data, isAnonymous: false),
            _ => CleanupRuleScanner.EmptyRuleResult(rule, blockingProcesses, scannedAt, "未注册的 Docker 清理接口。")
        };
    }

    public async Task<CleanupExecutionItemResult> ExecuteDockerRuleAsync(
        CleanupRuleScanResult ruleScan,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        CleanupRuleDefinition rule = ruleScan.Rule;
        string? dockerExe = ResolveDockerExecutable();
        if (dockerExe is null && _execRunnerOverride is null)
        {
            return BlockedResult(rule, "未找到 docker.exe，请先确认已安装 Docker Desktop。", []);
        }

        if (!IsDaemonAlive(dockerExe, ct))
        {
            return BlockedResult(rule, "Docker 服务当前未运行，已跳过执行（工具不会自动启动 Docker Desktop）。", []);
        }

        DockerVhdxInfo? vhdx = ProbeVhdx();
        return rule.OfficialApiKind switch
        {
            CleanupOfficialApiKind.DockerDanglingImages => await ExecuteSimplePruneAsync(
                rule, dockerExe, ["image", "prune", "-f"], "正在清理 Docker 悬空镜像…", ruleScan.TotalBytes, Math.Max(1, ruleScan.MatchedCount), vhdx, progress, ct).ConfigureAwait(false),
            CleanupOfficialApiKind.DockerBuildCache => await ExecuteSimplePruneAsync(
                rule, dockerExe, ["builder", "prune", "-af"], "正在清理 Docker 构建缓存…", ruleScan.TotalBytes, Math.Max(1, ruleScan.MatchedCount), vhdx, progress, ct).ConfigureAwait(false),
            CleanupOfficialApiKind.DockerUnusedImages => await ExecuteFrozenItemDeletesAsync(
                rule, ruleScan, dockerExe, "image", "rm", ValidateDockerId, "正在逐个移除冻结的未使用镜像…", vhdx, progress, ct).ConfigureAwait(false),
            CleanupOfficialApiKind.DockerStoppedContainers => await ExecuteStoppedContainersAsync(
                rule, ruleScan, dockerExe, vhdx, progress, ct).ConfigureAwait(false),
            CleanupOfficialApiKind.DockerUnusedAnonymousVolumes or CleanupOfficialApiKind.DockerUnusedNamedVolumes => await ExecuteFrozenItemDeletesAsync(
                rule, ruleScan, dockerExe, "volume", "rm", ValidateVolumeName, "正在逐个移除冻结的未挂载数据卷…", vhdx, progress, ct).ConfigureAwait(false),
            _ => BlockedResult(rule, "不支持的 Docker 清理接口类型。", [])
        };
    }

    private async Task<CleanupExecutionItemResult> ExecuteSimplePruneAsync(
        CleanupRuleDefinition rule,
        string? dockerExe,
        string[] args,
        string progressText,
        long fallbackBytes,
        int expectedCount,
        DockerVhdxInfo? vhdx,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        progress?.Report(progressText);
        var (exitCode, output) = await RunDockerExecAsync(dockerExe, args, ct).ConfigureAwait(false);
        if (exitCode != 0)
        {
            return new CleanupExecutionItemResult(
                rule.RuleId, rule.DisplayName, rule.Channel,
                CleanupItemExecutionStatus.Failed, 0, 0, 0, 1, null,
                $"Docker CLI 返回退出码 {exitCode}。",
                SystemToolRunner.SplitLines(output, 15));
        }

        bool parsedReclaimed = TryParseReclaimedSpace(output, out long parsed);
        bool hasPrunedEntries = HasPrunedEntries(output, rule.OfficialApiKind);
        if (parsedReclaimed && parsed == 0 && !hasPrunedEntries)
        {
            string skipMsg = rule.OfficialApiKind == CleanupOfficialApiKind.DockerDanglingImages
                ? "Docker CLI 未回收任何悬空镜像（可能已被清理、正被容器引用，或仅存在按摘要引用的非悬空镜像）。"
                : "Docker CLI 未回收任何可清理对象（可能已被清理或正被占用）。";
            return new CleanupExecutionItemResult(
                rule.RuleId, rule.DisplayName, rule.Channel,
                CleanupItemExecutionStatus.Skipped,
                0, 0, expectedCount, 0, null,
                skipMsg,
                BuildDetailLines(output, vhdx));
        }

        long reclaimed = parsedReclaimed ? parsed : fallbackBytes;
        string suffix = BuildPostCleanupVhdxHint(vhdx);
        string[] details = BuildDetailLines(output, vhdx);
        return new CleanupExecutionItemResult(
            rule.RuleId, rule.DisplayName, rule.Channel,
            CleanupItemExecutionStatus.ReclaimedByOfficialApi,
            reclaimed, expectedCount, 0, 0, null,
            $"已通过 Docker CLI 回收约 {FileStatsService.FormatBytes(reclaimed)}{suffix}。",
            details);
    }

    private async Task<CleanupExecutionItemResult> ExecuteStoppedContainersAsync(
        CleanupRuleDefinition rule,
        CleanupRuleScanResult ruleScan,
        string? dockerExe,
        DockerVhdxInfo? vhdx,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        CleanupExecutionItemResult containerResult = await ExecuteFrozenItemDeletesAsync(
            rule, ruleScan, dockerExe, "container", "rm", ValidateDockerId,
            "正在逐个移除已停止容器（不触碰运行中容器）…", vhdx, progress, ct).ConfigureAwait(false);

        progress?.Report("正在清理未使用的 Docker 自定义网络…");
        var (netCode, netOut) = await RunDockerExecAsync(dockerExe, ["network", "prune", "-f"], ct).ConfigureAwait(false);
        var details = new List<string>(containerResult.Details);
        if (netCode == 0)
        {
            details.Add("已完成未使用自定义网络清理（docker network prune -f）。");
        }
        else if (!string.IsNullOrWhiteSpace(netOut))
        {
            details.Add($"清理未使用网络返回退出码 {netCode}。");
        }

        return containerResult with { Details = details.ToArray() };
    }

    private async Task<CleanupExecutionItemResult> ExecuteFrozenItemDeletesAsync(
        CleanupRuleDefinition rule,
        CleanupRuleScanResult ruleScan,
        string? dockerExe,
        string subCommand,
        string action,
        Func<string?, bool> targetValidator,
        string progressHeader,
        DockerVhdxInfo? vhdx,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        int removed = 0;
        int skipped = 0;
        long reclaimed = 0;
        var details = new List<string>();

        foreach (CleanupPreviewItem item in ruleScan.PreviewItems)
        {
            ct.ThrowIfCancellationRequested();
            string? target = item.ExtraMetadata;
            if (!targetValidator(target))
            {
                skipped++;
                continue;
            }

            progress?.Report($"{progressHeader} {item.DisplayName}");
            var (code, output) = await RunDockerExecAsync(dockerExe, [subCommand, action, target!], ct).ConfigureAwait(false);
            if (code == 0)
            {
                removed++;
                reclaimed += Math.Max(0, item.SizeBytes);
                details.Add($"已移除：{item.DisplayName}（{FileStatsService.FormatBytes(item.SizeBytes)}）");
            }
            else
            {
                skipped++;
                string brief = FirstNonEmptyLine(output);
                details.Add($"已安全跳过：{item.DisplayName}（可能已重新被容器使用或已被删除{(string.IsNullOrEmpty(brief) ? string.Empty : "：" + brief)}）");
            }
        }

        if (vhdx is not null)
        {
            details.Add($"提示：当前 VHDX 物理磁盘（{vhdx.DriveLabel}）约 {FileStatsService.FormatBytes(vhdx.PhysicalBytes)}；如需立刻缩小 Windows 物理占用，请在退出 Docker 后压缩 VHDX。");
        }

        string suffix = BuildPostCleanupVhdxHint(vhdx);
        CleanupItemExecutionStatus status = removed > 0
            ? CleanupItemExecutionStatus.ReclaimedByOfficialApi
            : CleanupItemExecutionStatus.Skipped;
        string msg = removed > 0
            ? $"已通过 Docker CLI 精确移除 {removed} 项（预计释放 {FileStatsService.FormatBytes(reclaimed)}）{(skipped > 0 ? $"，安全跳过 {skipped} 项" : string.Empty)}{suffix}。"
            : "未移除任何冻结项（可能均已重新投入使用或已被清理）。";

        return new CleanupExecutionItemResult(
            rule.RuleId, rule.DisplayName, rule.Channel,
            status, reclaimed, removed, skipped, 0, null, msg, details.ToArray());
    }

    private DockerScanData CaptureDockerScanData(CancellationToken ct)
    {
        DockerVhdxInfo? vhdx = ProbeVhdx();
        string? dockerExe = ResolveDockerExecutable();
        if (dockerExe is null && _readOnlyRunnerOverride is null)
        {
            return EmptyScanData(DockerDaemonStatus.NotInstalled, null,
                "未检测到 Docker CLI（docker.exe），已跳过需要 Docker 引擎的扫描项。", vhdx);
        }

        if (!IsDaemonAlive(dockerExe, ct))
        {
            return EmptyScanData(DockerDaemonStatus.DaemonNotRunning, dockerExe,
                "Docker 服务当前未运行，已跳过需要启动 Docker 的扫描项（工具不会自动拉起 Docker Desktop）。", vhdx);
        }

        var summary = QuerySystemDfSummary(dockerExe, ct);
        Dictionary<string, string> volumeLabels = QueryDanglingVolumeLabels(dockerExe, ct);
        HashSet<string>? authoritativeDanglingIds = TryQueryDanglingImageIds(dockerExe, ct, out var danglingIds)
            ? danglingIds
            : null;

        if (TryQueryVerboseSystemDfJson(dockerExe, volumeLabels, ct, out var images, out var containers, out var volumes, out var buildCaches))
        {
            if (authoritativeDanglingIds is not null)
            {
                EnrichMislabeledNonDanglingImages(dockerExe, images, authoritativeDanglingIds, ct);
            }

            return BuildFinalScanData(dockerExe, vhdx, summary, images, containers, volumes, buildCaches, authoritativeDanglingIds);
        }

        // 兼容旧版不支持 `docker system df -v --format json` 的 Docker CLI 回退路径
        var fallbackImages = QueryFallbackImages(dockerExe, ct);
        var fallbackContainers = QueryFallbackContainers(dockerExe, ct);
        var fallbackVolumes = BuildFallbackVolumes(volumeLabels);
        return BuildFinalScanData(dockerExe, vhdx, summary, fallbackImages, fallbackContainers, fallbackVolumes, [], authoritativeDanglingIds);
    }

    private DockerScanData BuildFinalScanData(
        string? dockerExe,
        DockerVhdxInfo? vhdx,
        DfSummary summary,
        List<DockerImageEntry> allImages,
        List<DockerContainerEntry> allContainers,
        List<DockerVolumeEntry> allVolumes,
        List<DockerBuildCacheEntry> allBuildCaches,
        HashSet<string>? authoritativeDanglingIds = null)
    {
        DockerImageEntry[] danglingImages = allImages
            .Where(i => i.ContainerCount == 0 && IsTrueDanglingImage(i, authoritativeDanglingIds))
            .OrderByDescending(i => i.UniqueSizeBytes > 0 ? i.UniqueSizeBytes : i.SizeBytes)
            .ToArray();

        DockerImageEntry[] unusedTaggedImages = allImages
            .Where(i => i.ContainerCount == 0 && !IsTrueDanglingImage(i, authoritativeDanglingIds))
            .OrderByDescending(i => i.UniqueSizeBytes > 0 ? i.UniqueSizeBytes : i.SizeBytes)
            .ToArray();

        long rawDanglingSum = danglingImages.Sum(i => i.UniqueSizeBytes > 0 ? i.UniqueSizeBytes : i.SizeBytes);
        long danglingBytes = summary.ImagesReclaimableBytes > 0
            ? Math.Min(rawDanglingSum, summary.ImagesReclaimableBytes)
            : rawDanglingSum;

        long unusedTaggedBytes = unusedTaggedImages.Length == 0
            ? 0
            : (summary.ImagesReclaimableBytes > 0
                ? Math.Max(0, summary.ImagesReclaimableBytes - danglingBytes)
                : unusedTaggedImages.Sum(i => i.UniqueSizeBytes > 0 ? i.UniqueSizeBytes : i.SizeBytes));

        DockerContainerEntry[] stoppedContainers = allContainers
            .Where(c => c.IsStopped)
            .OrderByDescending(c => c.WritableBytes)
            .ToArray();

        long stoppedContainerBytes = stoppedContainers.Length == 0
            ? 0
            : (summary.ContainersReclaimableBytes > 0
                ? summary.ContainersReclaimableBytes
                : stoppedContainers.Sum(c => c.WritableBytes));

        DockerVolumeEntry[] unusedAnonVolumes = allVolumes
            .Where(v => v.Links == 0 && v.IsAnonymous)
            .OrderByDescending(v => v.SizeBytes)
            .ToArray();

        DockerVolumeEntry[] unusedNamedVolumes = allVolumes
            .Where(v => v.Links == 0 && !v.IsAnonymous)
            .OrderByDescending(v => v.SizeBytes)
            .ToArray();

        long anonVolBytes = unusedAnonVolumes.Sum(v => v.SizeBytes);
        long namedVolBytes = unusedNamedVolumes.Sum(v => v.SizeBytes);

        DockerBuildCacheEntry[] unusedCaches = allBuildCaches
            .Where(b => !b.InUse)
            .OrderByDescending(b => b.SizeBytes)
            .ToArray();

        long buildCacheBytes = summary.BuildCacheReclaimableBytes > 0
            ? summary.BuildCacheReclaimableBytes
            : unusedCaches.Sum(b => b.SizeBytes);

        long totalInternal = summary.TotalInternalBytes > 0
            ? summary.TotalInternalBytes
            : (danglingBytes + unusedTaggedBytes + stoppedContainerBytes + anonVolBytes + namedVolBytes + buildCacheBytes);

        return new DockerScanData(
            Status: DockerDaemonStatus.Ready,
            DockerExecutable: dockerExe,
            StatusMessage: "Docker 引擎运行正常。",
            Vhdx: vhdx,
            TotalInternalBytes: totalInternal,
            ImagesReclaimableBytes: summary.ImagesReclaimableBytes,
            ContainersReclaimableBytes: summary.ContainersReclaimableBytes,
            VolumesReclaimableBytes: summary.VolumesReclaimableBytes,
            BuildCacheReclaimableBytes: summary.BuildCacheReclaimableBytes,
            DanglingImages: danglingImages,
            UnusedTaggedImages: unusedTaggedImages,
            StoppedContainers: stoppedContainers,
            UnusedAnonymousVolumes: unusedAnonVolumes,
            UnusedNamedVolumes: unusedNamedVolumes,
            UnusedBuildCacheEntries: unusedCaches,
            DanglingImagesBytes: danglingBytes,
            UnusedTaggedImagesBytes: unusedTaggedBytes,
            StoppedContainersBytes: stoppedContainerBytes,
            UnusedAnonymousVolumesBytes: anonVolBytes,
            UnusedNamedVolumesBytes: namedVolBytes,
            BuildCacheBytes: buildCacheBytes);
    }

    private static CleanupRuleScanResult BuildDanglingImagesResult(
        CleanupRuleDefinition rule, string[] blocking, DateTimeOffset scannedAt, DockerScanData data)
    {
        string pathAnchor = ResolvePreviewPathAnchor(data.Vhdx, "docker://images/dangling");
        CleanupPreviewItem[] previews = data.DanglingImages
            .Select(img => new CleanupPreviewItem(
                ItemId: img.Id,
                DisplayName: img.DisplayName,
                FullPath: pathAnchor,
                SizeBytes: img.UniqueSizeBytes > 0 ? img.UniqueSizeBytes : img.SizeBytes,
                LastWriteUtcTicks: scannedAt.UtcTicks,
                FileId: 0,
                IsDirectory: false,
                KindTag: "悬空镜像",
                ExtraMetadata: img.Id))
            .ToArray();

        bool available = previews.Length > 0 || data.DanglingImagesBytes > 0;
        string note = available
            ? $"检测到 {previews.Length} 个无标签悬空镜像（预计释放约 {FileStatsService.FormatBytes(data.DanglingImagesBytes)}）。"
            : "当前没有可清理的悬空镜像（<none>）。";

        return new CleanupRuleScanResult(
            rule, previews, [], data.DanglingImagesBytes, previews.Length,
            0, 0, blocking, available, AppendVhdxDiagnosis(note, data), scannedAt);
    }

    private static CleanupRuleScanResult BuildBuildCacheResult(
        CleanupRuleDefinition rule, string[] blocking, DateTimeOffset scannedAt, DockerScanData data)
    {
        string pathAnchor = ResolvePreviewPathAnchor(data.Vhdx, "docker://build-cache");
        CleanupPreviewItem[] previews = data.UnusedBuildCacheEntries
            .Select(c => new CleanupPreviewItem(
                ItemId: c.Id,
                DisplayName: string.IsNullOrWhiteSpace(c.Description) ? $"{c.CacheType} ({c.Id})" : $"{c.CacheType} · {c.Description}",
                FullPath: pathAnchor,
                SizeBytes: c.SizeBytes,
                LastWriteUtcTicks: scannedAt.UtcTicks,
                FileId: 0,
                IsDirectory: false,
                KindTag: "构建缓存",
                ExtraMetadata: c.Id))
            .ToArray();

        if (previews.Length == 0 && data.BuildCacheBytes > 0)
        {
            previews =
            [
                new CleanupPreviewItem(
                    ItemId: "docker-build-cache-summary",
                    DisplayName: "BuildKit 可回收构建层缓存汇总",
                    FullPath: pathAnchor,
                    SizeBytes: data.BuildCacheBytes,
                    LastWriteUtcTicks: scannedAt.UtcTicks,
                    FileId: 0,
                    IsDirectory: false,
                    KindTag: "构建缓存")
            ];
        }

        bool available = data.BuildCacheBytes > 0 || data.UnusedBuildCacheEntries.Length > 0;
        int matchedCount = data.UnusedBuildCacheEntries.Length > 0 ? data.UnusedBuildCacheEntries.Length : (available ? 1 : 0);
        string note = available
            ? $"检测到可回收 BuildKit 构建缓存约 {FileStatsService.FormatBytes(data.BuildCacheBytes)}（{matchedCount} 项）。"
            : "当前没有可清理的 Docker 构建缓存。";

        return new CleanupRuleScanResult(
            rule, previews, [], data.BuildCacheBytes, matchedCount,
            0, 0, blocking, available, AppendVhdxDiagnosis(note, data), scannedAt);
    }

    private static CleanupRuleScanResult BuildUnusedImagesResult(
        CleanupRuleDefinition rule, string[] blocking, DateTimeOffset scannedAt, DockerScanData data)
    {
        string pathAnchor = ResolvePreviewPathAnchor(data.Vhdx, "docker://images/unused");
        CleanupPreviewItem[] previews = data.UnusedTaggedImages
            .Select(img => new CleanupPreviewItem(
                ItemId: img.Id,
                DisplayName: img.DisplayName,
                FullPath: pathAnchor,
                SizeBytes: img.UniqueSizeBytes > 0 ? img.UniqueSizeBytes : img.SizeBytes,
                LastWriteUtcTicks: scannedAt.UtcTicks,
                FileId: 0,
                IsDirectory: false,
                KindTag: "未使用镜像",
                ExtraMetadata: img.Id))
            .ToArray();

        bool available = previews.Length > 0;
        string note = available
            ? $"检测到 {previews.Length} 个未被任何容器（含已停止容器）引用的未使用镜像（含带标签及按摘要引用镜像，扣除悬空镜像后预计净释放约 {FileStatsService.FormatBytes(data.UnusedTaggedImagesBytes)}）。"
            : "当前没有可清理的其他未使用镜像。";

        return new CleanupRuleScanResult(
            rule, previews, [], data.UnusedTaggedImagesBytes, previews.Length,
            0, 0, blocking, available, AppendVhdxDiagnosis(note, data), scannedAt);
    }

    private static CleanupRuleScanResult BuildStoppedContainersResult(
        CleanupRuleDefinition rule, string[] blocking, DateTimeOffset scannedAt, DockerScanData data)
    {
        string pathAnchor = ResolvePreviewPathAnchor(data.Vhdx, "docker://containers/stopped");
        CleanupPreviewItem[] previews = data.StoppedContainers
            .Select(c => new CleanupPreviewItem(
                ItemId: c.Id,
                DisplayName: $"{c.Name} ({c.Image} · {c.State})",
                FullPath: pathAnchor,
                SizeBytes: c.WritableBytes,
                LastWriteUtcTicks: scannedAt.UtcTicks,
                FileId: 0,
                IsDirectory: false,
                KindTag: "已停止容器",
                ExtraMetadata: c.Id))
            .ToArray();

        bool available = previews.Length > 0;
        string note = available
            ? $"检测到 {previews.Length} 个已停止容器（可写层合计约 {FileStatsService.FormatBytes(data.StoppedContainersBytes)}）；清理时将同步清理未使用自定义网络。"
            : "当前没有已停止的 Docker 容器。";

        return new CleanupRuleScanResult(
            rule, previews, [], data.StoppedContainersBytes, previews.Length,
            0, 0, blocking, available, AppendVhdxDiagnosis(note, data), scannedAt);
    }

    private static CleanupRuleScanResult BuildVolumesResult(
        CleanupRuleDefinition rule, string[] blocking, DateTimeOffset scannedAt, DockerScanData data, bool isAnonymous)
    {
        DockerVolumeEntry[] source = isAnonymous ? data.UnusedAnonymousVolumes : data.UnusedNamedVolumes;
        long totalBytes = isAnonymous ? data.UnusedAnonymousVolumesBytes : data.UnusedNamedVolumesBytes;
        string kindTag = isAnonymous ? "匿名数据卷" : "命名数据卷";
        string pathAnchor = ResolvePreviewPathAnchor(data.Vhdx, isAnonymous ? "docker://volumes/anonymous" : "docker://volumes/named");

        CleanupPreviewItem[] previews = source
            .Select(v => new CleanupPreviewItem(
                ItemId: v.Name,
                DisplayName: v.Name,
                FullPath: pathAnchor,
                SizeBytes: v.SizeBytes,
                LastWriteUtcTicks: scannedAt.UtcTicks,
                FileId: 0,
                IsDirectory: true,
                KindTag: kindTag,
                ExtraMetadata: v.Name))
            .ToArray();

        bool available = previews.Length > 0;
        string note = available
            ? (isAnonymous
                ? $"检测到 {previews.Length} 个未挂载匿名数据卷（合计约 {FileStatsService.FormatBytes(totalBytes)}），不影响任何命名卷与在用卷。"
                : $"检测到 {previews.Length} 个未挂载命名数据卷（合计约 {FileStatsService.FormatBytes(totalBytes)}）；执行前请务必逐条核对右侧卷名并确认已备份。")
            : (isAnonymous ? "当前没有未挂载的匿名数据卷。" : "当前没有未挂载的命名数据卷。");

        return new CleanupRuleScanResult(
            rule, previews, [], totalBytes, previews.Length,
            0, 0, blocking, available, AppendVhdxDiagnosis(note, data), scannedAt);
    }

    private sealed record DfSummary(
        long TotalInternalBytes,
        long ImagesReclaimableBytes,
        long ContainersReclaimableBytes,
        long VolumesReclaimableBytes,
        long BuildCacheReclaimableBytes);

    private DfSummary QuerySystemDfSummary(string? dockerExe, CancellationToken ct)
    {
        var (code, stdOut, _) = RunDockerReadOnly(dockerExe, ["system", "df", "--format", "{{.Type}}|{{.Size}}|{{.Reclaimable}}"], QueryTimeout, ct);
        if (code != 0 || string.IsNullOrWhiteSpace(stdOut))
        {
            return new DfSummary(0, 0, 0, 0, 0);
        }

        long totalInternal = 0, imgRec = 0, contRec = 0, volRec = 0, cacheRec = 0;
        foreach (string rawLine in stdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = rawLine.Split('|');
            if (parts.Length < 3) continue;

            string type = parts[0].Trim();
            long sizeBytes = ParseDockerSizeBytes(parts[1]);
            long reclaimableBytes = ParseDockerSizeBytes(parts[2]);
            totalInternal += sizeBytes;

            if (type.Equals("Images", StringComparison.OrdinalIgnoreCase)) imgRec = reclaimableBytes;
            else if (type.Equals("Containers", StringComparison.OrdinalIgnoreCase)) contRec = reclaimableBytes;
            else if (type.Equals("Local Volumes", StringComparison.OrdinalIgnoreCase)) volRec = reclaimableBytes;
            else if (type.Equals("Build Cache", StringComparison.OrdinalIgnoreCase)) cacheRec = reclaimableBytes;
        }

        return new DfSummary(totalInternal, imgRec, contRec, volRec, cacheRec);
    }

    private bool TryQueryDanglingImageIds(string? dockerExe, CancellationToken ct, out HashSet<string> danglingIds)
    {
        danglingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var (code, stdOut, _) = RunDockerReadOnly(
            dockerExe, ["images", "--filter", "dangling=true", "--no-trunc", "-q"], QueryTimeout, ct);
        if (code != 0) return false;

        foreach (string line in stdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string normalized = NormalizeDockerImageId(line);
            if (normalized.Length > 0) danglingIds.Add(normalized);
        }

        return true;
    }

    private void EnrichMislabeledNonDanglingImages(
        string? dockerExe,
        List<DockerImageEntry> images,
        HashSet<string> danglingIds,
        CancellationToken ct)
    {
        bool hasMislabeled = images.Any(i => i.IsDangling && !IsImageInNormalizedIdSet(i.Id, danglingIds));
        if (!hasMislabeled) return;

        Dictionary<string, (string Repo, string Tag)> repoTags = QueryImageRepoTagsById(dockerExe, ct);
        if (repoTags.Count == 0) return;

        for (int i = 0; i < images.Count; i++)
        {
            DockerImageEntry entry = images[i];
            if (!entry.IsDangling || IsImageInNormalizedIdSet(entry.Id, danglingIds)) continue;
            if (!TryLookupRepoTag(entry.Id, repoTags, out var resolved)) continue;
            images[i] = entry with { Repository = resolved.Repo, Tag = resolved.Tag };
        }
    }

    private Dictionary<string, (string Repo, string Tag)> QueryImageRepoTagsById(string? dockerExe, CancellationToken ct)
    {
        var map = new Dictionary<string, (string Repo, string Tag)>(StringComparer.OrdinalIgnoreCase);
        var (code, stdOut, _) = RunDockerReadOnly(
            dockerExe, ["images", "--no-trunc", "--format", "{{.ID}}|{{.Repository}}|{{.Tag}}"], QueryTimeout, ct);
        if (code != 0 || string.IsNullOrWhiteSpace(stdOut)) return map;

        foreach (string line in stdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split('|');
            if (parts.Length < 3) continue;

            string key = NormalizeDockerImageId(parts[0]);
            if (key.Length == 0) continue;

            string repo = parts[1].Trim();
            string tag = parts[2].Trim();
            bool hasRepo = !string.IsNullOrWhiteSpace(repo) && !repo.Equals("<none>", StringComparison.OrdinalIgnoreCase);
            if (!map.ContainsKey(key) || hasRepo)
            {
                map[key] = (string.IsNullOrWhiteSpace(repo) ? "<none>" : repo, string.IsNullOrWhiteSpace(tag) ? "<none>" : tag);
            }
        }

        return map;
    }

    private static bool TryLookupRepoTag(
        string imageId,
        Dictionary<string, (string Repo, string Tag)> repoTags,
        out (string Repo, string Tag) resolved)
    {
        string key = NormalizeDockerImageId(imageId);
        if (key.Length > 0 && repoTags.TryGetValue(key, out resolved)) return true;

        if (key.Length >= 12)
        {
            foreach (var kv in repoTags)
            {
                if (kv.Key.StartsWith(key, StringComparison.OrdinalIgnoreCase)
                    || key.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase))
                {
                    resolved = kv.Value;
                    return true;
                }
            }
        }

        resolved = default;
        return false;
    }

    private static bool IsTrueDanglingImage(DockerImageEntry image, HashSet<string>? authoritativeDanglingIds) =>
        authoritativeDanglingIds is not null
            ? IsImageInNormalizedIdSet(image.Id, authoritativeDanglingIds)
            : image.IsDangling;

    private static string NormalizeDockerImageId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return string.Empty;
        string trimmed = id.Trim();
        return trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            ? trimmed[7..].ToLowerInvariant()
            : trimmed.ToLowerInvariant();
    }

    private static bool IsImageInNormalizedIdSet(string imageId, HashSet<string> normalizedIds)
    {
        if (normalizedIds.Count == 0) return false;
        string normalized = NormalizeDockerImageId(imageId);
        if (normalized.Length == 0) return false;
        if (normalizedIds.Contains(normalized)) return true;
        if (normalized.Length < 12) return false;

        foreach (string candidate in normalizedIds)
        {
            if (candidate.Length >= 12
                && (candidate.StartsWith(normalized, StringComparison.OrdinalIgnoreCase)
                    || normalized.StartsWith(candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private Dictionary<string, string> QueryDanglingVolumeLabels(string? dockerExe, CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var (code, stdOut, _) = RunDockerReadOnly(dockerExe, ["volume", "ls", "--filter", "dangling=true", "--format", "{{.Name}}|{{.Labels}}"], QueryTimeout, ct);
        if (code != 0 || string.IsNullOrWhiteSpace(stdOut)) return result;

        foreach (string line in stdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            int idx = line.IndexOf('|');
            string name = (idx >= 0 ? line[..idx] : line).Trim();
            string labels = idx >= 0 ? line[(idx + 1)..].Trim() : string.Empty;
            if (!string.IsNullOrEmpty(name)) result[name] = labels;
        }

        return result;
    }

    private bool TryQueryVerboseSystemDfJson(
        string? dockerExe,
        IReadOnlyDictionary<string, string> volumeLabels,
        CancellationToken ct,
        out List<DockerImageEntry> images,
        out List<DockerContainerEntry> containers,
        out List<DockerVolumeEntry> volumes,
        out List<DockerBuildCacheEntry> buildCaches)
    {
        images = [];
        containers = [];
        volumes = [];
        buildCaches = [];

        var (code, stdOut, _) = RunDockerReadOnly(dockerExe, ["system", "df", "-v", "--format", "json"], QueryTimeout, ct);
        if (code != 0 || string.IsNullOrWhiteSpace(stdOut)) return false;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(stdOut);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;

            ParseJsonImages(doc.RootElement, images);
            ParseJsonContainers(doc.RootElement, containers);
            ParseJsonVolumes(doc.RootElement, volumeLabels, volumes);
            ParseJsonBuildCache(doc.RootElement, buildCaches);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void ParseJsonImages(JsonElement root, List<DockerImageEntry> target)
    {
        if (!TryGetArrayProperty(root, "Images", out JsonElement arr)) return;

        foreach (JsonElement item in arr.EnumerateArray())
        {
            string id = ReadStringProp(item, "ID");
            if (string.IsNullOrWhiteSpace(id)) continue;

            string repo = ReadStringProp(item, "Repository", "<none>");
            string tag = ReadStringProp(item, "Tag", "<none>");
            long size = ParseDockerSizeBytes(ReadStringProp(item, "Size"));
            long unique = ParseDockerSizeBytes(ReadStringProp(item, "UniqueSize"));
            int containerCount = ReadIntProp(item, "Containers");
            target.Add(new DockerImageEntry(id, repo, tag, size, unique, containerCount));
        }
    }

    private static void ParseJsonContainers(JsonElement root, List<DockerContainerEntry> target)
    {
        if (!TryGetArrayProperty(root, "Containers", out JsonElement arr)) return;

        foreach (JsonElement item in arr.EnumerateArray())
        {
            string id = ReadStringProp(item, "ID");
            if (string.IsNullOrWhiteSpace(id)) continue;

            string name = ReadStringProp(item, "Names", id).TrimStart('/');
            string image = ReadStringProp(item, "Image", "unknown");
            string state = ReadStringProp(item, "State");
            string status = ReadStringProp(item, "Status");
            long writable = ParseContainerWritableSize(ReadStringProp(item, "Size"));
            target.Add(new DockerContainerEntry(id, name, image, state, status, writable));
        }
    }

    private static void ParseJsonVolumes(
        JsonElement root,
        IReadOnlyDictionary<string, string> volumeLabels,
        List<DockerVolumeEntry> target)
    {
        if (!TryGetArrayProperty(root, "Volumes", out JsonElement arr)) return;

        foreach (JsonElement item in arr.EnumerateArray())
        {
            string name = ReadStringProp(item, "Name");
            if (string.IsNullOrWhiteSpace(name)) continue;

            long size = ParseDockerSizeBytes(ReadStringProp(item, "Size"));
            int links = ReadIntProp(item, "Links");
            string labels = volumeLabels.TryGetValue(name, out string? found) ? found : ReadStringProp(item, "Labels");
            bool isAnon = IsAnonymousVolume(name, labels);
            target.Add(new DockerVolumeEntry(name, size, links, isAnon));
        }
    }

    private static void ParseJsonBuildCache(JsonElement root, List<DockerBuildCacheEntry> target)
    {
        if (!TryGetArrayProperty(root, "BuildCache", out JsonElement arr)) return;

        foreach (JsonElement item in arr.EnumerateArray())
        {
            string id = ReadStringProp(item, "ID");
            if (string.IsNullOrWhiteSpace(id)) continue;

            string type = ReadStringProp(item, "CacheType", "build");
            string desc = ReadStringProp(item, "Description");
            long size = ParseDockerSizeBytes(ReadStringProp(item, "Size"));
            bool inUse = ReadBoolProp(item, "InUse");
            target.Add(new DockerBuildCacheEntry(id, type, desc, size, inUse));
        }
    }

    private List<DockerImageEntry> QueryFallbackImages(string? dockerExe, CancellationToken ct)
    {
        var list = new List<DockerImageEntry>();
        var inUseImages = QueryFallbackContainerImageRefs(dockerExe, ct);
        var (code, stdOut, _) = RunDockerReadOnly(dockerExe, ["images", "--no-trunc", "--format", "{{.ID}}|{{.Repository}}|{{.Tag}}|{{.Size}}"], QueryTimeout, ct);
        if (code != 0 || string.IsNullOrWhiteSpace(stdOut)) return list;

        foreach (string line in stdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split('|');
            if (parts.Length < 4) continue;

            string id = parts[0].Trim();
            string repo = parts[1].Trim();
            string tag = parts[2].Trim();
            long size = ParseDockerSizeBytes(parts[3]);
            string repoTag = $"{repo}:{tag}";
            int count = inUseImages.Contains(id) || inUseImages.Contains(repoTag) ? 1 : 0;
            list.Add(new DockerImageEntry(id, repo, tag, size, size, count));
        }

        return list;
    }

    private HashSet<string> QueryFallbackContainerImageRefs(string? dockerExe, CancellationToken ct)
    {
        var refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var (code, stdOut, _) = RunDockerReadOnly(dockerExe, ["ps", "-a", "--no-trunc", "--format", "{{.Image}}"], QueryTimeout, ct);
        if (code != 0 || string.IsNullOrWhiteSpace(stdOut)) return refs;

        foreach (string line in stdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.Trim();
            if (!string.IsNullOrEmpty(trimmed)) refs.Add(trimmed);
        }

        return refs;
    }

    private List<DockerContainerEntry> QueryFallbackContainers(string? dockerExe, CancellationToken ct)
    {
        var list = new List<DockerContainerEntry>();
        var (code, stdOut, _) = RunDockerReadOnly(dockerExe, ["ps", "-a", "--no-trunc", "--format", "{{.ID}}|{{.Names}}|{{.Image}}|{{.State}}|{{.Status}}|{{.Size}}"], QueryTimeout, ct);
        if (code != 0 || string.IsNullOrWhiteSpace(stdOut)) return list;

        foreach (string line in stdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split('|');
            if (parts.Length < 6) continue;
            list.Add(new DockerContainerEntry(
                parts[0].Trim(), parts[1].Trim().TrimStart('/'), parts[2].Trim(),
                parts[3].Trim(), parts[4].Trim(), ParseContainerWritableSize(parts[5])));
        }

        return list;
    }

    private static List<DockerVolumeEntry> BuildFallbackVolumes(IReadOnlyDictionary<string, string> volumeLabels) =>
        volumeLabels
            .Select(kv => new DockerVolumeEntry(kv.Key, 0, Links: 0, IsAnonymousVolume(kv.Key, kv.Value)))
            .ToList();

    internal static bool IsAnonymousVolume(string volumeName, string? labels)
    {
        if (!string.IsNullOrWhiteSpace(labels)
            && labels.Contains("com.docker.volume.anonymous", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(labels)
            && labels.Contains("com.docker.compose.volume", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return Hex64Regex().IsMatch(volumeName.Trim());
    }

    internal static long ParseDockerSizeBytes(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;

        string cleaned = raw.Trim();
        int parenIdx = cleaned.IndexOf('(');
        if (parenIdx >= 0) cleaned = cleaned[..parenIdx].Trim();
        if (cleaned.Length == 0 || cleaned.Equals("N/A", StringComparison.OrdinalIgnoreCase)) return 0;

        int unitStart = 0;
        while (unitStart < cleaned.Length && (char.IsDigit(cleaned[unitStart]) || cleaned[unitStart] == '.'))
        {
            unitStart++;
        }

        if (unitStart == 0) return 0;
        if (!double.TryParse(cleaned[..unitStart], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || value <= 0)
        {
            return 0;
        }

        string unit = cleaned[unitStart..].Trim();
        double multiplier = unit switch
        {
            "B" or "b" or "" => 1d,
            "kB" or "KB" => 1_000d,
            "KiB" => 1024d,
            "MB" or "mB" => 1_000_000d,
            "MiB" => 1024d * 1024d,
            "GB" or "gB" => 1_000_000_000d,
            "GiB" => 1024d * 1024d * 1024d,
            "TB" or "tB" => 1_000_000_000_000d,
            "TiB" => 1024d * 1024d * 1024d * 1024d,
            _ => 1d
        };

        return (long)Math.Round(value * multiplier);
    }

    internal static long ParseContainerWritableSize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return 0;
        // 格式如 "12.4MB (virtual 245MB)" -> 取前半段可写层大小，避免把只读镜像虚拟体积算成容器可释放空间
        int parenIdx = raw.IndexOf('(');
        string writablePart = parenIdx >= 0 ? raw[..parenIdx] : raw;
        return ParseDockerSizeBytes(writablePart);
    }

    internal static bool TryParseReclaimedSpace(string? output, out long bytes)
    {
        bytes = 0;
        if (string.IsNullOrWhiteSpace(output)) return false;

        Match m = ReclaimedSpaceRegex().Match(output);
        if (!m.Success) return false;

        bytes = ParseDockerSizeBytes(m.Groups[1].Value);
        return true;
    }

    internal static bool HasPrunedEntries(string? output, CleanupOfficialApiKind kind)
    {
        if (string.IsNullOrWhiteSpace(output)) return false;

        foreach (string rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;

            if (kind == CleanupOfficialApiKind.DockerDanglingImages)
            {
                if (line.StartsWith("deleted:", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("untagged:", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                continue;
            }

            if (line.StartsWith("Total", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("Deleted build cache objects", StringComparison.OrdinalIgnoreCase)
                || (line.StartsWith("ID", StringComparison.OrdinalIgnoreCase)
                    && line.Contains("RECLAIMABLE", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private bool IsDaemonAlive(string? dockerExe, CancellationToken ct)
    {
        var (code, stdOut, _) = RunDockerReadOnly(dockerExe, ["info", "--format", "{{.ServerVersion}}"], DaemonProbeTimeout, ct);
        return code == 0 && !string.IsNullOrWhiteSpace(stdOut);
    }

    private (int ExitCode, string StdOut, string StdErr) RunDockerReadOnly(
        string? dockerExe, string[] args, TimeSpan timeout, CancellationToken ct)
    {
        if (_readOnlyRunnerOverride is not null)
        {
            return _readOnlyRunnerOverride(args, timeout, ct);
        }

        if (string.IsNullOrWhiteSpace(dockerExe)) return (-1, string.Empty, "docker.exe not found");
        try
        {
            return SystemToolRunner.RunReadOnlyCommandWithExitCode(dockerExe, args, timeout, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (-1, string.Empty, ex.Message);
        }
    }

    private Task<(int ExitCode, string Output)> RunDockerExecAsync(
        string? dockerExe, string[] args, CancellationToken ct)
    {
        if (_execRunnerOverride is not null)
        {
            return _execRunnerOverride(args, ct, null);
        }

        if (string.IsNullOrWhiteSpace(dockerExe))
        {
            return Task.FromResult((-1, "docker.exe not found"));
        }

        return SystemToolRunner.RunManagedSystemCommandAsync(dockerExe, args, ct);
    }

    internal string? ResolveDockerExecutable()
    {
        if (_dockerExeResolverOverride is not null) return _dockerExeResolverOverride();

        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] knownCandidates =
        [
            Path.Combine(programFiles, "Docker", "Docker", "resources", "bin", "docker.exe"),
            Path.Combine(localAppData, "Programs", "Docker", "Docker", "resources", "bin", "docker.exe")
        ];

        foreach (string candidate in knownCandidates)
        {
            if (File.Exists(candidate)) return candidate;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return null;

        foreach (string dir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                string full = Path.Combine(dir.Trim('"'), "docker.exe");
                if (File.Exists(full)) return full;
            }
            catch
            {
                // 忽略格式异常的 PATH 条目
            }
        }

        return null;
    }

    internal DockerVhdxInfo? ProbeVhdx()
    {
        if (_vhdxProbeOverride is not null) return _vhdxProbeOverride();

        foreach (string candidate in EnumerateCandidateVhdxPaths())
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                var info = new FileInfo(candidate);
                string driveLabel = candidate.Length >= 2 && candidate[1] == ':'
                    ? char.ToUpperInvariant(candidate[0]) + ":"
                    : "C:";
                return new DockerVhdxInfo(candidate, info.Length, driveLabel);
            }
            catch
            {
                // 忽略无权限或瞬时访问失败路径
            }
        }

        return null;
    }

    private static IEnumerable<string> EnumerateCandidateVhdxPaths()
    {
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string? customDataFolder = TryReadDockerDesktopDataFolder(
            Path.Combine(roaming, "Docker", "settings-store.json"),
            Path.Combine(roaming, "Docker", "settings.json"));

        if (!string.IsNullOrWhiteSpace(customDataFolder))
        {
            yield return Path.Combine(customDataFolder, "disk", "docker_data.vhdx");
            yield return Path.Combine(customDataFolder, "docker_data.vhdx");
            yield return Path.Combine(customDataFolder, "main", "ext4.vhdx");
            yield return Path.Combine(customDataFolder, "data", "ext4.vhdx");
            yield return Path.Combine(customDataFolder, "ext4.vhdx");
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(localAppData, "Docker", "wsl", "disk", "docker_data.vhdx");
        yield return Path.Combine(localAppData, "Docker", "wsl", "main", "ext4.vhdx");
        yield return Path.Combine(localAppData, "Docker", "wsl", "data", "ext4.vhdx");
    }

    private static string? TryReadDockerDesktopDataFolder(params string[] configPaths)
    {
        foreach (string path in configPaths)
        {
            try
            {
                if (!File.Exists(path)) continue;
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;

                foreach (string key in new[] { "DataFolder", "dataFolder" })
                {
                    if (!doc.RootElement.TryGetProperty(key, out JsonElement el) || el.ValueKind != JsonValueKind.String) continue;
                    string? folder = el.GetString();
                    if (!string.IsNullOrWhiteSpace(folder) && Path.IsPathRooted(folder)) return folder;
                }
            }
            catch
            {
                // 忽略无法读取或格式变更的配置文件
            }
        }

        return null;
    }

    private static string AppendVhdxDiagnosis(string baseNote, DockerScanData data)
    {
        if (data.Vhdx is null) return baseNote;

        string physical = FileStatsService.FormatBytes(data.Vhdx.PhysicalBytes);
        if (data.Status == DockerDaemonStatus.Ready && data.TotalInternalBytes > 0)
        {
            string internalText = FileStatsService.FormatBytes(data.TotalInternalBytes);
            long slack = data.Vhdx.PhysicalBytes - data.TotalInternalBytes;
            string slackText = slack > 512L * 1024 * 1024
                ? $"（存在约 {FileStatsService.FormatBytes(slack)} 未回收虚拟磁盘空洞，清理后如需缩小物理文件请在退出 Docker 后压缩 VHDX）"
                : "（清理释放的是虚拟磁盘内部空间，如需缩小物理文件请在退出 Docker 后压缩 VHDX）";
            return $"{baseNote} | VHDX 物理磁盘（{data.Vhdx.DriveLabel}）：{physical}，Docker 内部总占用约 {internalText}{slackText}。";
        }

        return $"{baseNote} | 物理虚拟磁盘（{data.Vhdx.DriveLabel}）：{physical}（{Path.GetFileName(data.Vhdx.FullPath)}）。";
    }

    private static string ResolvePreviewPathAnchor(DockerVhdxInfo? vhdx, string fallbackUri) =>
        vhdx is not null ? vhdx.FullPath : fallbackUri;

    private static string BuildPostCleanupVhdxHint(DockerVhdxInfo? vhdx) =>
        vhdx is not null
            ? $"（已释放 {vhdx.DriveLabel} Docker 虚拟磁盘内部空间；若 Windows 可用空间未立即增加，请退出 Docker 后压缩 VHDX）"
            : string.Empty;

    private static string[] BuildDetailLines(string output, DockerVhdxInfo? vhdx)
    {
        var lines = new List<string>(SystemToolRunner.SplitLines(output, 12));
        if (vhdx is not null)
        {
            lines.Add($"VHDX 物理路径：{vhdx.FullPath}（清理前物理占用 {FileStatsService.FormatBytes(vhdx.PhysicalBytes)}）");
        }
        return lines.ToArray();
    }

    private static DockerScanData EmptyScanData(
        DockerDaemonStatus status, string? dockerExe, string message, DockerVhdxInfo? vhdx) =>
        new(status, dockerExe, message, vhdx, 0, 0, 0, 0, 0, [], [], [], [], [], [], 0, 0, 0, 0, 0, 0);

    private static CleanupExecutionItemResult BlockedResult(CleanupRuleDefinition rule, string message, string[] details) =>
        new(rule.RuleId, rule.DisplayName, rule.Channel, CleanupItemExecutionStatus.Blocked, 0, 0, 0, 0, null, message, details);

    private static bool ValidateDockerId(string? id) => !string.IsNullOrWhiteSpace(id) && DockerIdRegex().IsMatch(id.Trim());

    private static bool ValidateVolumeName(string? name) => !string.IsNullOrWhiteSpace(name) && DockerVolumeNameRegex().IsMatch(name.Trim());

    private static string FirstNonEmptyLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        string? line = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        return line is null ? string.Empty : (line.Length > 120 ? line[..120] + "…" : line);
    }

    private static bool TryGetArrayProperty(JsonElement obj, string name, out JsonElement arrayElement)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.Array)
            {
                arrayElement = prop.Value;
                return true;
            }
        }
        arrayElement = default;
        return false;
    }

    private static string ReadStringProp(JsonElement obj, string name, string fallback = "")
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (!prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (prop.Value.ValueKind == JsonValueKind.String) return prop.Value.GetString() ?? fallback;
            if (prop.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False) return prop.Value.ToString();
        }
        return fallback;
    }

    private static int ReadIntProp(JsonElement obj, string name)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (!prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out int n)) return n;
            if (prop.Value.ValueKind == JsonValueKind.String && int.TryParse(prop.Value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)) return s;
        }
        return 0;
    }

    private static bool ReadBoolProp(JsonElement obj, string name)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (!prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            if (prop.Value.ValueKind == JsonValueKind.True) return true;
            if (prop.Value.ValueKind == JsonValueKind.False) return false;
            if (prop.Value.ValueKind == JsonValueKind.String) return bool.TryParse(prop.Value.GetString(), out bool b) && b;
        }
        return false;
    }
}
