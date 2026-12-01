using System.Diagnostics;
using MigrationCore.Models.Cleanup;
using MigrationCore.Services.Scanning;

namespace MigrationCore.Services.Cleanup;

/// <summary>
/// 垃圾清理只读扫描的并发调度策略参数（按物理磁盘与外部探测桶隔离：
/// 通道 B 外部探测与不同物理盘天然并行，同一物理盘默认严守 1 路以杜绝小文件随机读与 Defender 扫描抢占）。
/// </summary>
internal sealed record CleanupScanConcurrencyOptions(
    int MaxGlobalConcurrency = 0,
    int MaxPerSsdDrive = 1,
    int MaxPerHddDrive = 1,
    int MaxExternalSysApi = 2,
    int MaxExternalDocker = 1,
    int IntraRuleProgressThrottleMs = 120,
    Func<string, StorageMediaKind>? MediaDetectorOverride = null,
    Func<string, int?>? PhysicalDiskDetectorOverride = null)
{
    public static CleanupScanConcurrencyOptions Default { get; } = new();

    public int EffectiveGlobalConcurrency => MaxGlobalConcurrency > 0
        ? MaxGlobalConcurrency
        : Math.Clamp(Environment.ProcessorCount, 2, 4);
}

/// <summary>
/// 资源分桶隔离的规则级并发扫描调度器：
/// 1. 通道 B 外部探测（Docker CLI、pnputil 等）与文件扫描天然并行，互不争抢磁盘 I/O；
/// 2. 文件扫描按目标盘符分桶，跨盘并行、同盘依据 StorageMediaDetector 限流（HDD 严守 1 路，SSD 2 路）；
/// 3. 重规则优先入队降低长尾延迟，结果按原规则索引回填保持快照顺序 100% 稳定；
/// 4. 进度回调串行化且完成步数单调递增，同时采集全量分项耗时诊断。
/// </summary>
internal sealed class CleanupScanScheduler
{
    private const string DockerBucketKey = "external:docker";
    private const string SysApiBucketKey = "external:sysapi";
    private const string BuildArtifactsBucketKey = "workspace:build-artifacts";

    private readonly CleanupScanConcurrencyOptions _options;

    public CleanupScanScheduler(CleanupScanConcurrencyOptions? options = null)
    {
        _options = options ?? CleanupScanConcurrencyOptions.Default;
    }

    public async Task<(CleanupRuleScanResult[] Results, CleanupScanTimingSummary TimingSummary)> ExecuteAsync(
        IReadOnlyList<CleanupRuleDefinition> rules,
        Func<CleanupRuleDefinition, string> resolvePrimaryDriveRoot,
        Func<CleanupRuleDefinition, int, IProgress<string>?, CancellationToken, CleanupRuleScanResult> scanRule,
        IProgress<string>? progress,
        IProgress<CleanupScanProgress>? detailedProgress,
        bool emitLiveHits,
        CancellationToken ct)
    {
        int totalRules = rules.Count;
        int globalLimit = Math.Max(1, _options.EffectiveGlobalConcurrency);
        if (totalRules == 0)
        {
            return ([], new CleanupScanTimingSummary(0, globalLimit, 0, 0, []));
        }

        long scanStartTs = Stopwatch.GetTimestamp();
        ScheduledRuleItem[] plan = BuildExecutionPlan(rules, resolvePrimaryDriveRoot);
        var results = new CleanupRuleScanResult[totalRules];
        var timings = new CleanupRuleScanTiming[totalRules];
        Dictionary<string, SemaphoreSlim> bucketGates = CreateBucketSemaphores(plan);
        using var globalGate = new SemaphoreSlim(globalLimit, globalLimit);

        var coordinator = new ScanRunState(
            totalRules,
            results,
            timings,
            progress,
            detailedProgress,
            emitLiveHits,
            _options.IntraRuleProgressThrottleMs);

        try
        {
            Task[] workers = new Task[totalRules];
            for (int i = 0; i < plan.Length; i++)
            {
                ScheduledRuleItem item = plan[i];
                SemaphoreSlim bucketGate = bucketGates[item.BucketKey];
                workers[i] = RunScheduledItemAsync(item, bucketGate, globalGate, scanRule, coordinator, ct);
            }

            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        finally
        {
            foreach (SemaphoreSlim gate in bucketGates.Values)
            {
                gate.Dispose();
            }
        }

        long totalElapsedMs = (long)Stopwatch.GetElapsedTime(scanStartTs).TotalMilliseconds;
        var summary = new CleanupScanTimingSummary(
            TotalElapsedMs: totalElapsedMs,
            MaxConcurrencyConfigured: globalLimit,
            ActiveWorkerPeak: coordinator.PeakWorkers,
            BucketCount: bucketGates.Count,
            RuleTimings: timings);

        EmitDebugTimingReport(summary);
        return (results, summary);
    }

    private static async Task RunScheduledItemAsync(
        ScheduledRuleItem item,
        SemaphoreSlim bucketGate,
        SemaphoreSlim globalGate,
        Func<CleanupRuleDefinition, int, IProgress<string>?, CancellationToken, CleanupRuleScanResult> scanRule,
        ScanRunState state,
        CancellationToken ct)
    {
        bool bucketAcquired = false;
        bool globalAcquired = false;
        try
        {
            // 严格遵守两级获取顺序（先桶锁、后全局锁），彻底消除跨桶队头阻塞与死锁可能
            await bucketGate.WaitAsync(ct).ConfigureAwait(false);
            bucketAcquired = true;

            await globalGate.WaitAsync(ct).ConfigureAwait(false);
            globalAcquired = true;

            await Task.Run(() => ExecuteRuleUnderConcurrency(item, scanRule, state, ct), ct).ConfigureAwait(false);
        }
        finally
        {
            if (globalAcquired) globalGate.Release();
            if (bucketAcquired) bucketGate.Release();
        }
    }

    private static void ExecuteRuleUnderConcurrency(
        ScheduledRuleItem item,
        Func<CleanupRuleDefinition, int, IProgress<string>?, CancellationToken, CleanupRuleScanResult> scanRule,
        ScanRunState state,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        state.EnterWorker();
        long ruleStartTs = Stopwatch.GetTimestamp();
        try
        {
            state.ReportRuleStarted(item.Rule);
            IProgress<string>? intraProgress = state.CreateIntraRuleProgress(item.Rule);

            CleanupRuleScanResult ruleResult = scanRule(item.Rule, item.OriginalIndex + 1, intraProgress, ct);
            long elapsedMs = (long)Stopwatch.GetElapsedTime(ruleStartTs).TotalMilliseconds;

            var timing = new CleanupRuleScanTiming(
                RuleId: item.Rule.RuleId,
                DisplayName: item.Rule.DisplayName,
                BucketKey: item.BucketKey,
                IsOfficialApi: item.Rule.OfficialApiKind != CleanupOfficialApiKind.None,
                ElapsedMs: elapsedMs,
                PackageProtectionMs: ruleResult.PackageProtectionElapsedMs,
                UsedMftSnapshot: ruleResult.UsedMftSnapshot,
                MatchedCount: ruleResult.MatchedCount,
                TotalBytes: ruleResult.TotalBytes);

            state.RecordCompletion(item.OriginalIndex, ruleResult, timing);
        }
        finally
        {
            state.LeaveWorker();
        }
    }

    private ScheduledRuleItem[] BuildExecutionPlan(
        IReadOnlyList<CleanupRuleDefinition> rules,
        Func<CleanupRuleDefinition, string> resolvePrimaryDriveRoot)
    {
        var items = new ScheduledRuleItem[rules.Count];
        for (int i = 0; i < rules.Count; i++)
        {
            CleanupRuleDefinition rule = rules[i];
            (string bucketKey, int bucketLimit, int priority) = ClassifyRule(rule, resolvePrimaryDriveRoot);
            items[i] = new ScheduledRuleItem(rule, i, bucketKey, bucketLimit, priority);
        }

        Array.Sort(items, static (a, b) =>
        {
            int p = a.Priority.CompareTo(b.Priority);
            return p != 0 ? p : a.OriginalIndex.CompareTo(b.OriginalIndex);
        });
        return items;
    }

    private (string BucketKey, int BucketLimit, int Priority) ClassifyRule(
        CleanupRuleDefinition rule,
        Func<CleanupRuleDefinition, string> resolvePrimaryDriveRoot)
    {
        if (rule.IsBuildArtifactRule)
        {
            return (BuildArtifactsBucketKey, 1, 1);
        }

        if (CleanupDockerHandlers.IsDockerApiKind(rule.OfficialApiKind))
        {
            return (DockerBucketKey, Math.Max(1, _options.MaxExternalDocker), 0);
        }

        if (IsExternalSystemApiProbe(rule.OfficialApiKind))
        {
            return (SysApiBucketKey, Math.Max(1, _options.MaxExternalSysApi), 0);
        }

        string driveRoot = resolvePrimaryDriveRoot(rule);
        string driveLabel = driveRoot.Length >= 2 ? driveRoot[..2].ToUpperInvariant() : "C:";
        int? physicalDiskNumber = _options.PhysicalDiskDetectorOverride is not null
            ? _options.PhysicalDiskDetectorOverride(driveRoot)
            : StorageMediaDetector.GetPhysicalDiskNumber(driveRoot);
        string bucketKey = physicalDiskNumber.HasValue
            ? $"disk:{physicalDiskNumber.Value}"
            : $"drive:{driveLabel}";
        int driveLimit = ResolveDriveBucketLimit(driveRoot);
        int priority = IsHeavyFileRule(rule) ? 1 : 2;
        return (bucketKey, driveLimit, priority);
    }

    private static bool IsExternalSystemApiProbe(CleanupOfficialApiKind kind) =>
        kind is CleanupOfficialApiKind.PnpUtilSupersededDrivers
            or CleanupOfficialApiKind.RecycleBinAllDrives
            or CleanupOfficialApiKind.DismStartComponentCleanup
            or CleanupOfficialApiKind.DismResetBase;

    private static bool IsHeavyFileRule(CleanupRuleDefinition rule) =>
        PackageCacheProtectionMap.AppliesTo(rule.RuleId)
        || rule.IsBrowserCacheRule
        || rule.OfficialApiKind is CleanupOfficialApiKind.OrphanedInstallerMsi
            or CleanupOfficialApiKind.WindowsUpdateDownload
            or CleanupOfficialApiKind.DeliveryOptimization;

    private int ResolveDriveBucketLimit(string driveRoot)
    {
        StorageMediaKind media = _options.MediaDetectorOverride is not null
            ? _options.MediaDetectorOverride(driveRoot)
            : StorageMediaDetector.Detect(driveRoot);

        int rawLimit = media == StorageMediaKind.Ssd ? _options.MaxPerSsdDrive : _options.MaxPerHddDrive;
        return Math.Max(1, rawLimit);
    }

    private static Dictionary<string, SemaphoreSlim> CreateBucketSemaphores(ScheduledRuleItem[] plan)
    {
        var gates = new Dictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);
        foreach (ScheduledRuleItem item in plan)
        {
            if (!gates.ContainsKey(item.BucketKey))
            {
                gates[item.BucketKey] = new SemaphoreSlim(item.BucketLimit, item.BucketLimit);
            }
        }
        return gates;
    }

    [Conditional("DEBUG")]
    private static void EmitDebugTimingReport(CleanupScanTimingSummary summary)
    {
        try
        {
            CleanupRuleScanTiming[] slowest = summary.RuleTimings
                .OrderByDescending(t => t.ElapsedMs)
                .Take(10)
                .ToArray();

            string header = $"[CleanupScanTiming] total={summary.TotalElapsedMs}ms, rules={summary.RuleTimings.Length}, " +
                            $"buckets={summary.BucketCount}, peakWorkers={summary.ActiveWorkerPeak}/{summary.MaxConcurrencyConfigured}";
            Debug.WriteLine(header);
            Console.WriteLine(header);

            foreach (CleanupRuleScanTiming t in slowest)
            {
                string mftTag = t.UsedMftSnapshot ? "MFT" : (t.IsOfficialApi ? "API" : "FS");
                string pkgTag = t.PackageProtectionMs > 0 ? $", pkgProtect={t.PackageProtectionMs}ms" : string.Empty;
                string line = $"  - {t.RuleId} ({t.BucketKey}, {mftTag}): {t.ElapsedMs}ms{pkgTag}, files={t.MatchedCount}, bytes={t.TotalBytes}";
                Debug.WriteLine(line);
                Console.WriteLine(line);
            }
        }
        catch
        {
        }
    }

    private readonly record struct ScheduledRuleItem(
        CleanupRuleDefinition Rule,
        int OriginalIndex,
        string BucketKey,
        int BucketLimit,
        int Priority);

    private sealed class ScanRunState
    {
        private readonly int _totalRules;
        private readonly CleanupRuleScanResult[] _results;
        private readonly CleanupRuleScanTiming[] _timings;
        private readonly IProgress<string>? _progress;
        private readonly IProgress<CleanupScanProgress>? _detailedProgress;
        private readonly bool _emitLiveHits;
        private readonly int _intraThrottleMs;
        private readonly object _progressSync = new();
        private readonly List<string> _activeRuleNames = [];

        private int _completedCount;
        private int _activeWorkers;
        private int _peakWorkers;
        private long _lastIntraProgressTick;

        public int PeakWorkers => Volatile.Read(ref _peakWorkers);

        public ScanRunState(
            int totalRules,
            CleanupRuleScanResult[] results,
            CleanupRuleScanTiming[] timings,
            IProgress<string>? progress,
            IProgress<CleanupScanProgress>? detailedProgress,
            bool emitLiveHits,
            int intraThrottleMs)
        {
            _totalRules = totalRules;
            _results = results;
            _timings = timings;
            _progress = progress;
            _detailedProgress = detailedProgress;
            _emitLiveHits = emitLiveHits;
            _intraThrottleMs = Math.Max(0, intraThrottleMs);
        }

        public void EnterWorker()
        {
            int current = Interlocked.Increment(ref _activeWorkers);
            int observed = Volatile.Read(ref _peakWorkers);
            while (current > observed)
            {
                int prev = Interlocked.CompareExchange(ref _peakWorkers, current, observed);
                if (prev == observed) break;
                observed = prev;
            }
        }

        public void LeaveWorker() => Interlocked.Decrement(ref _activeWorkers);

        public void ReportRuleStarted(CleanupRuleDefinition rule)
        {
            if (_progress is null && _detailedProgress is null) return;

            lock (_progressSync)
            {
                _activeRuleNames.Add(rule.DisplayName);
                int done = _completedCount;
                int displayStep = Math.Min(done + 1, _totalRules);
                string startMsg = $"正在只读扫描 ({displayStep}/{_totalRules})：{rule.DisplayName}…";
                _progress?.Report(startMsg);
                _detailedProgress?.Report(new CleanupScanProgress(done, _totalRules, rule.DisplayName, startMsg));
            }
        }

        public IProgress<string>? CreateIntraRuleProgress(CleanupRuleDefinition rule) =>
            _progress is null && _detailedProgress is null
                ? null
                : new SerializedIntraRuleProgress(this, rule.DisplayName);

        public void ReportIntraRule(string ruleDisplayName, string message)
        {
            lock (_progressSync)
            {
                long nowTick = Environment.TickCount64;
                if (_intraThrottleMs > 0 && nowTick - _lastIntraProgressTick < _intraThrottleMs)
                {
                    return;
                }

                _lastIntraProgressTick = nowTick;
                _progress?.Report(message);
                _detailedProgress?.Report(new CleanupScanProgress(_completedCount, _totalRules, ruleDisplayName, message));
            }
        }

        public void RecordCompletion(int originalIndex, CleanupRuleScanResult ruleResult, CleanupRuleScanTiming timing)
        {
            _results[originalIndex] = ruleResult;
            _timings[originalIndex] = timing;

            if (_progress is null && _detailedProgress is null)
            {
                Interlocked.Increment(ref _completedCount);
                return;
            }

            CleanupLiveRuleHit? liveHit = (_emitLiveHits && _detailedProgress is not null)
                ? new CleanupLiveRuleHit(
                    RuleId: ruleResult.Rule.RuleId,
                    DisplayName: ruleResult.Rule.DisplayName,
                    Category: ruleResult.Rule.Category,
                    Tier: ruleResult.Rule.Tier,
                    TotalBytes: ruleResult.TotalBytes,
                    MatchedCount: ruleResult.MatchedCount,
                    SkippedRecentOrLockedCount: ruleResult.SkippedRecentOrLockedCount,
                    IsAvailable: ruleResult.IsAvailable,
                    HasBlockingProcesses: ruleResult.HasBlockingProcesses,
                    Drives: ruleResult.GetAffectedDrives())
                : null;

            lock (_progressSync)
            {
                _activeRuleNames.Remove(ruleResult.Rule.DisplayName);
                int doneNow = ++_completedCount;
                string statusText = doneNow < _totalRules && _activeRuleNames.Count > 0
                    ? $"已完成 ({doneNow}/{_totalRules}) · 仍在扫描：{string.Join("、", _activeRuleNames.Take(2))}…"
                    : $"已完成 ({doneNow}/{_totalRules})：{ruleResult.Rule.DisplayName}";
                string activeLabel = doneNow < _totalRules && _activeRuleNames.Count > 0
                    ? _activeRuleNames[0]
                    : ruleResult.Rule.DisplayName;

                _detailedProgress?.Report(new CleanupScanProgress(
                    doneNow,
                    _totalRules,
                    activeLabel,
                    statusText,
                    CompletedRuleHit: liveHit));
            }
        }

        private sealed class SerializedIntraRuleProgress(ScanRunState state, string ruleDisplayName) : IProgress<string>
        {
            public void Report(string value) => state.ReportIntraRule(ruleDisplayName, value);
        }
    }
}
