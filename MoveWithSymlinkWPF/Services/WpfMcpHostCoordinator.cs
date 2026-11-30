using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using MigrationCore.Models;
using MigrationCore.Models.Ai;
using MigrationCore.Models.Cleanup;
using MigrationCore.Models.Mcp;
using MigrationCore.Models.Safety;
using MigrationCore.Models.Scanning;
using MigrationCore.Services;
using MigrationCore.Services.Ai;
using MigrationCore.Services.Mcp;
using MigrationCore.Services.Safety;
using MigrationCore.Services.Scanning;
using MoveWithSymlinkWPF.ViewModels;

namespace MoveWithSymlinkWPF.Services;

/// <summary>
/// WPF 主进程侧 MCP 受控宿主协调器：
/// 1. 桥接磁盘只读扫描（支持缓存复用与异步 jobId）与垃圾清理只读扫描；
/// 2. 桥接待迁移清单暂存（支持跨盘多快照 + 只读预检，L3 强锁不自动确认，仅允许撤回 MCP 暂存项）；
/// 3. 桥接非模态单例「AI 建议统一审阅与添加」弹窗与白名单安全切页（零 UI 线程阻塞、执行态防打断）；
/// 4. 物理上不引用任何迁移执行、清理执行、隔离执行或删备份方法。
/// </summary>
public sealed class WpfMcpHostCoordinator : IMcpHostCoordinator
{
    private sealed class TrackedScanJob
    {
        public required string JobId { get; init; }
        public required string Kind { get; init; }
        public required CancellationTokenSource Cts { get; init; }
        public required Task CompletionTask { get; set; }
        public string Status { get; set; } = "running";
        public double ProgressPercent { get; set; }
        public string Message { get; set; } = "已启动只读扫描…";
        public bool UsedCache { get; set; }
        public Guid? ScanId { get; set; }
        public Guid? CleanupScanId { get; set; }
        public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    }

    private readonly MainViewModel _mainVm;
    private readonly DiskScanViewModel _diskScanVm;
    private readonly CleanupViewModel _cleanupVm;
    private readonly AiAssistantViewModel _aiVm;
    private readonly Dispatcher _dispatcher;
    private readonly Func<McpPermissionsSnapshot> _permissionsProvider;
    private readonly ConcurrentDictionary<string, TrackedScanJob> _jobs = new(StringComparer.OrdinalIgnoreCase);

    public WpfMcpHostCoordinator(
        MainViewModel mainVm,
        DiskScanViewModel diskScanVm,
        CleanupViewModel cleanupVm,
        AiAssistantViewModel aiVm,
        Func<McpPermissionsSnapshot> permissionsProvider,
        Dispatcher? dispatcher = null)
    {
        _mainVm = mainVm ?? throw new ArgumentNullException(nameof(mainVm));
        _diskScanVm = diskScanVm ?? throw new ArgumentNullException(nameof(diskScanVm));
        _cleanupVm = cleanupVm ?? throw new ArgumentNullException(nameof(cleanupVm));
        _aiVm = aiVm ?? throw new ArgumentNullException(nameof(aiVm));
        _permissionsProvider = permissionsProvider ?? throw new ArgumentNullException(nameof(permissionsProvider));
        _dispatcher = dispatcher ?? Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
    }

    public McpPermissionsSnapshot GetPermissions() => _permissionsProvider();

    public bool IsOperationBusy => _mainVm.IsOperationBusy || _diskScanVm.IsBatchExecuting || _cleanupVm.IsExecuting;

    public async Task<McpScanJobResult> StartDiskScanAsync(McpStartDiskScanRequest request, CancellationToken ct = default)
    {
        string normalizedRoot = NormalizeAndValidateFixedDrive(request.DriveRoot);
        PruneOldJobs();

        if (!request.ForceRescan)
        {
            VolumeSnapshotLookup? cached = VolumeSnapshotCache.Shared.TryGet(normalizedRoot, runLiveProbe: true);
            if (cached is { IsFresh: true } && cached.Entry.Snapshot.CanUseForMigrationPlanning)
            {
                ScanSnapshot snap = cached.Entry.Snapshot;
                _aiVm.Toolset.AuthorizeSnapshot(snap, replacePreviousSnapshots: false);
                AiScanSummaryResponse summary = _aiVm.Toolset.GetScanSummary(snap.ScanId);
                return new McpScanJobResult(
                    JobId: "cached-" + snap.ScanId.ToString("N")[..8],
                    Kind: "disk_scan",
                    Status: "completed",
                    ProgressPercent: 100,
                    Message: $"已直接复用 {normalizedRoot} 新鲜会话扫描缓存（免重复扫盘）。",
                    UsedCache: true,
                    ScanId: snap.ScanId,
                    DiskScanSummary: summary);
            }
        }

        string jobId = "disk-" + Guid.NewGuid().ToString("N")[..10];
        var jobCts = new CancellationTokenSource();
        var job = new TrackedScanJob
        {
            JobId = jobId,
            Kind = "disk_scan",
            Cts = jobCts,
            CompletionTask = Task.CompletedTask,
            Message = $"正在只读扫描 {normalizedRoot}…"
        };

        var progress = new Progress<(double Percent, string Message)>(p =>
        {
            job.ProgressPercent = Math.Clamp(p.Percent, 0, 99);
            if (!string.IsNullOrWhiteSpace(p.Message))
            {
                job.Message = p.Message;
            }
        });

        job.CompletionTask = Task.Run(async () =>
        {
            try
            {
                ScanSnapshot? snap = await _diskScanVm.ScanDriveForAiCardAsync(normalizedRoot, progress, jobCts.Token)
                    .ConfigureAwait(false);
                if (snap is null)
                {
                    job.Status = "failed";
                    job.Message = $"扫描 {normalizedRoot} 未返回有效快照。";
                    return;
                }

                _aiVm.Toolset.AuthorizeSnapshot(snap, replacePreviousSnapshots: false);
                job.ScanId = snap.ScanId;
                job.ProgressPercent = 100;
                job.Status = "completed";
                job.Message = $"已完成 {normalizedRoot} 只读磁盘扫描（{snap.Nodes.Length:N0} 个节点）。";
            }
            catch (OperationCanceledException)
            {
                job.Status = "cancelled";
                job.Message = $"磁盘扫描任务 {normalizedRoot} 已取消。";
            }
            catch (Exception ex)
            {
                job.Status = "failed";
                job.Message = $"扫描 {normalizedRoot} 失败：{ex.Message}";
            }
        }, CancellationToken.None);

        _jobs[jobId] = job;

        await WaitBrieflyAsync(job.CompletionTask, request.WaitSeconds, ct).ConfigureAwait(false);
        return BuildJobResult(job);
    }

    public async Task<McpScanJobResult> StartCleanupScanAsync(McpStartCleanupScanRequest request, CancellationToken ct = default)
    {
        PruneOldJobs();

        string jobId = "cleanup-" + Guid.NewGuid().ToString("N")[..10];
        var jobCts = new CancellationTokenSource();
        var job = new TrackedScanJob
        {
            JobId = jobId,
            Kind = "cleanup_scan",
            Cts = jobCts,
            CompletionTask = Task.CompletedTask,
            Message = "正在执行全盘只读垃圾清理规则扫描…"
        };

        var progress = new Progress<(double Percent, string Message)>(p =>
        {
            job.ProgressPercent = Math.Clamp(p.Percent, 0, 99);
            if (!string.IsNullOrWhiteSpace(p.Message))
            {
                job.Message = p.Message;
            }
        });

        job.CompletionTask = Task.Run(async () =>
        {
            try
            {
                CleanupScanSnapshot? snap = await _cleanupVm.ScanForAiCardAsync(progress, jobCts.Token)
                    .ConfigureAwait(false);
                if (snap is null)
                {
                    job.Status = "failed";
                    job.Message = "垃圾清理只读扫描未返回有效快照。";
                    return;
                }

                _aiVm.Toolset.AuthorizeCleanupSnapshot(snap);
                job.CleanupScanId = snap.CleanupScanId;
                job.ProgressPercent = 100;
                job.Status = "completed";
                job.Message = $"已完成全盘垃圾清理只读扫描（命中 {snap.Rules.Count(i => i.IsAvailable)} 项可清理规则）。";
            }
            catch (OperationCanceledException)
            {
                job.Status = "cancelled";
                job.Message = "垃圾清理扫描任务已取消。";
            }
            catch (Exception ex)
            {
                job.Status = "failed";
                job.Message = $"垃圾清理扫描失败：{ex.Message}";
            }
        }, CancellationToken.None);

        _jobs[jobId] = job;

        await WaitBrieflyAsync(job.CompletionTask, request.WaitSeconds, ct).ConfigureAwait(false);
        return BuildJobResult(job);
    }

    public McpScanJobResult? GetScanJobStatus(string jobId)
    {
        if (string.IsNullOrWhiteSpace(jobId) || !_jobs.TryGetValue(jobId.Trim(), out TrackedScanJob? job))
        {
            return null;
        }
        return BuildJobResult(job);
    }

    public McpCancelScanJobResponse CancelScanJob(string jobId)
    {
        if (string.IsNullOrWhiteSpace(jobId) || !_jobs.TryGetValue(jobId.Trim(), out TrackedScanJob? job))
        {
            return new McpCancelScanJobResponse(jobId ?? string.Empty, false, "未找到对应的 MCP 扫描任务。");
        }

        if (job.Status is "completed" or "failed" or "cancelled")
        {
            return new McpCancelScanJobResponse(job.JobId, false, $"扫描任务已处于终态（{job.Status}），无需取消。");
        }

        try { job.Cts.Cancel(); } catch { }
        return new McpCancelScanJobResponse(job.JobId, true, "已发出只读扫描取消信号。");
    }

    public async Task<McpStageMigrationResponse> StageMigrationItemsAsync(McpStageMigrationRequest request, CancellationToken ct = default)
    {
        ScanSnapshot? snapshot = ResolveAuthorizedSnapshot(request.ScanId);
        if (snapshot is null)
        {
            throw new McpDispatchException(McpErrorCodes.NotFound, $"未找到已授权的磁盘扫描快照 {request.ScanId}，请先调用 start_disk_scan。");
        }

        AiScanSummaryResponse summary = _aiVm.Toolset.GetScanSummary(request.ScanId);
        Dictionary<string, AiTargetCandidateDto> targetLookup = summary.TargetCandidates
            .ToDictionary(t => t.TargetCandidateId, StringComparer.OrdinalIgnoreCase);

        var outcomes = new List<McpStageMigrationItemOutcome>(request.Items.Length);
        int addedCount = 0;
        int alreadyCount = 0;
        int rejectedCount = 0;
        bool preflightExecuted = false;
        bool? preflightCanStart = null;
        string preflightSummary = string.Empty;

        await InvokeOnUiAsync(async () =>
        {
            foreach (McpStageMigrationItemInput item in request.Items)
            {
                if ((uint)item.NodeId >= (uint)snapshot.Nodes.Length || !snapshot.Nodes[item.NodeId].IsDirectory)
                {
                    rejectedCount++;
                    outcomes.Add(new McpStageMigrationItemOutcome(
                        item.NodeId, string.Empty, string.Empty, false, false, false, null, null, "节点编号无效或不是目录。"));
                    continue;
                }

                string fullPath = snapshot.GetFullPath(item.NodeId);
                string displayName = Path.GetFileName(fullPath.TrimEnd('\\'));
                if (string.IsNullOrWhiteSpace(displayName)) displayName = fullPath;
                string sanitizedPath = AiPathSanitizer.SanitizePath(fullPath);

                string? suggestedTargetPath = null;
                string? suggestedDrive = null;
                if (!string.IsNullOrWhiteSpace(item.TargetCandidateId))
                {
                    if (!targetLookup.TryGetValue(item.TargetCandidateId.Trim(), out AiTargetCandidateDto? candidate))
                    {
                        rejectedCount++;
                        outcomes.Add(new McpStageMigrationItemOutcome(
                            item.NodeId, displayName, sanitizedPath, false, false, false, null, null,
                            $"目标候选卷 ID「{item.TargetCandidateId}」无效，请使用 get_scan_summary 返回的 targetCandidateId。"));
                        continue;
                    }

                    suggestedDrive = candidate.DriveLetter;
                    SafetyPolicyDecision previewDecision = MigrationSafetyPolicy.EvaluateSource(
                        fullPath, ApplicationCatalog.Shared, SafetyEvaluationContext.ScanPreview, checkFilesystem: false);
                    suggestedTargetPath = MigrationPlanService.BuildDefaultTargetPath(
                        fullPath, candidate.SuggestedRoot, previewDecision.MatchedApplicationId);
                }

                bool existedBefore = _diskScanVm.PlanItems.Any(p => p.SourcePath.Equals(fullPath, StringComparison.OrdinalIgnoreCase));
                var (added, message) = _diskScanVm.TryAddAiProposalToPlan(
                    request.ScanId,
                    item.NodeId,
                    suggestedTargetPath,
                    BatchPlanItemSource.McpProposal);

                if (!added)
                {
                    rejectedCount++;
                    outcomes.Add(new McpStageMigrationItemOutcome(
                        item.NodeId, displayName, sanitizedPath, false, false, false, suggestedDrive, "Rejected", message));
                }
                else
                {
                    if (existedBefore) alreadyCount++;
                    else addedCount++;

                    BatchPlanRowItem? row = _diskScanVm.PlanItems.FirstOrDefault(p => p.SourcePath.Equals(fullPath, StringComparison.OrdinalIgnoreCase));
                    outcomes.Add(new McpStageMigrationItemOutcome(
                        item.NodeId,
                        displayName,
                        sanitizedPath,
                        Added: !existedBefore,
                        AlreadyInQueue: existedBefore,
                        RequiresManualL3Confirm: row?.IsL3Item == true,
                        SuggestedTargetDrive: suggestedDrive ?? Path.GetPathRoot(row?.TargetPath ?? string.Empty)?.TrimEnd('\\'),
                        PreflightStatus: row?.ExecutionStatus.ToString(),
                        Message: message));
                }
            }

            if (request.RunPreflight && _diskScanVm.PlanItems.Count > 0 && !_diskScanVm.IsBatchExecuting)
            {
                await _diskScanVm.FreezeAndPreflightForMcpAsync();
                preflightExecuted = true;
                preflightCanStart = _diskScanVm.CanStartBatch;
                preflightSummary = _diskScanVm.PreflightSummary;

                // 回填最新预检状态
                for (int i = 0; i < outcomes.Count; i++)
                {
                    McpStageMigrationItemOutcome cur = outcomes[i];
                    if (!cur.Added && !cur.AlreadyInQueue) continue;
                    BatchPlanRowItem? row = _diskScanVm.PlanItems.FirstOrDefault(p => p.NodeId == cur.NodeId && p.ScanId == request.ScanId);
                    if (row is not null)
                    {
                        string preStatus = row.HasBlockingReason
                            ? $"{row.ExecutionStatus}: {row.BlockingReason}"
                            : row.ExecutionStatus.ToString();
                        outcomes[i] = cur with { PreflightStatus = preStatus };
                    }
                }
            }
            else
            {
                preflightSummary = _diskScanVm.PreflightSummary;
            }
        }).ConfigureAwait(false);

        return new McpStageMigrationResponse(
            ScanId: request.ScanId,
            AddedCount: addedCount,
            AlreadyInQueueCount: alreadyCount,
            RejectedCount: rejectedCount,
            PreflightExecuted: preflightExecuted,
            PreflightCanStart: preflightCanStart,
            PreflightSummary: preflightSummary,
            Items: outcomes.ToArray(),
            Disclaimer: ReadOnlyAiAnalysisToolset.MandatoryDisclaimer,
            NextStepHint: (addedCount + alreadyCount) > 0
                ? MigrationCore.Services.Ai.AiAnalysisGuidanceCatalog.StageMigrationNextStepHint
                : null);
    }

    public async Task<McpStagedQueueResponse> GetStagedMigrationQueueAsync(CancellationToken ct = default)
    {
        McpStagedQueueResponse? response = null;
        await InvokeOnUiAsync(() =>
        {
            McpStagedQueueItemDto[] items = _diskScanVm.PlanItems
                .Select(p => new McpStagedQueueItemDto(
                    ScanId: p.ScanId,
                    NodeId: p.NodeId,
                    DisplayName: p.DisplayTitle,
                    SanitizedSourcePath: AiPathSanitizer.SanitizePath(p.SourcePath),
                    SanitizedTargetPath: string.IsNullOrWhiteSpace(p.TargetPath) ? string.Empty : AiPathSanitizer.SanitizePath(p.TargetPath),
                    SizeBytes: Math.Max(p.AllocatedBytes, p.LogicalBytes),
                    Level: p.Level.ToString(),
                    Source: p.Source.ToString(),
                    RequiresManualL3Confirm: p.IsL3Item,
                    L3RiskAcknowledged: p.L3RiskAcknowledged,
                    StatusText: p.StatusText,
                    BlockingReason: string.IsNullOrWhiteSpace(p.BlockingReason) ? null : p.BlockingReason))
                .ToArray();

            response = new McpStagedQueueResponse(
                TotalCount: items.Length,
                McpStagedCount: _diskScanVm.McpStagedItemCount,
                TotalBytes: items.Sum(i => i.SizeBytes),
                IsBatchExecuting: _diskScanVm.IsBatchExecuting,
                CanStartBatch: _diskScanVm.CanStartBatch,
                PreflightSummary: _diskScanVm.PreflightSummary,
                Items: items);
        }).ConfigureAwait(false);

        return response!;
    }

    public async Task<McpRemoveStagedMigrationResponse> RemoveStagedMigrationItemsAsync(McpRemoveStagedMigrationRequest request, CancellationToken ct = default)
    {
        McpRemoveStagedMigrationResponse? response = null;
        await InvokeOnUiAsync(() =>
        {
            if (_diskScanVm.IsBatchExecuting)
            {
                throw new McpDispatchException(McpErrorCodes.Busy, "当前正在执行批量迁移，禁止修改清单。");
            }

            var targetNodeIds = request.NodeIds is { Length: > 0 }
                ? request.NodeIds.ToHashSet()
                : null;

            int removed = 0;
            int skippedNonMcp = 0;

            for (int i = _diskScanVm.PlanItems.Count - 1; i >= 0; i--)
            {
                BatchPlanRowItem row = _diskScanVm.PlanItems[i];
                bool matches = request.RemoveAllMcpItems
                    || (targetNodeIds is not null && row.NodeId.HasValue && targetNodeIds.Contains(row.NodeId.Value));

                if (!matches) continue;

                if (row.Source != BatchPlanItemSource.McpProposal)
                {
                    if (!request.RemoveAllMcpItems) skippedNonMcp++;
                    continue;
                }

                _diskScanVm.PlanItems.RemoveAt(i);
                removed++;
            }

            string msg = removed > 0
                ? $"已撤回 {removed} 项外部 MCP 暂存条目" + (skippedNonMcp > 0 ? $"（已保护跳过 {skippedNonMcp} 项非 MCP 手工条目）" : string.Empty) + "。"
                : (skippedNonMcp > 0
                    ? $"未移除任何条目：指定的 {skippedNonMcp} 项为用户手工或内置 AI 条目，外部 MCP 无权删除。"
                    : "当前待迁移清单中没有匹配的外部 MCP 暂存条目。");

            response = new McpRemoveStagedMigrationResponse(removed, skippedNonMcp, _diskScanVm.PlanItems.Count, msg);
        }).ConfigureAwait(false);

        return response!;
    }

    public async Task<McpOpenProposalReviewResponse> OpenProposalReviewAsync(McpOpenProposalReviewRequest request, CancellationToken ct = default)
    {
        McpOpenProposalReviewResponse? response = null;
        await InvokeOnUiAsync(() =>
        {
            if (IsOperationBusy)
            {
                throw new McpDispatchException(McpErrorCodes.Busy, "主程序正在执行任务，已拒绝弹出审阅窗口。");
            }

            List<AiProposalCardItem> cards = _aiVm.BuildProposalCardsFromInbox(request.ProposalIds);
            if (cards.Count == 0)
            {
                response = new McpOpenProposalReviewResponse(
                    Opened: false,
                    TotalCardCount: 0,
                    ActionableCardCount: 0,
                    WindowTitle: string.Empty,
                    Message: "建议收件箱中暂无可供审阅的迁移或清理建议，请先调用 submit_cleanup_proposal 或 submit_migration_proposal。");
                return;
            }

            string title = string.IsNullOrWhiteSpace(request.Title)
                ? "外部 MCP 建议统一审阅与添加"
                : request.Title.Trim();
            string subtitle = "以下建议由外部 MCP 提交；默认全不勾选，请核实理由与风险后自行勾选添加（绝不自动执行迁移或删除）。";

            _aiVm.OpenMcpProposalsReviewWindow(cards, title, subtitle, request.BringToFront);
            NotifyMainWindow(request.BringToFront);

            int actionable = cards.Count(c => c.CanBatchSelectInModal);
            response = new McpOpenProposalReviewResponse(
                Opened: true,
                TotalCardCount: cards.Count,
                ActionableCardCount: actionable,
                WindowTitle: title,
                Message: $"已打开非模态「{title}」窗口，共 {cards.Count} 条建议（其中 {actionable} 条可勾选添加，等待用户人工审核）。");
        }).ConfigureAwait(false);

        return response!;
    }

    public async Task<McpNavigateResponse> NavigateToConfirmationAsync(McpNavigateRequest request, CancellationToken ct = default)
    {
        McpNavigateResponse? response = null;
        await InvokeOnUiAsync(() =>
        {
            if (IsOperationBusy)
            {
                throw new McpDispatchException(McpErrorCodes.Busy, "主程序正在执行任务，已拒绝切页。");
            }

            if (HasActiveModalDialog())
            {
                throw new McpDispatchException(McpErrorCodes.Busy, "主程序当前存在打开的模态确认弹窗，请等待用户处理后再引导切页。");
            }

            string message;
            switch (request.Target)
            {
                case "migration_queue":
                    _mainVm.ShowDiskScanCommand.Execute(null);
                    _diskScanVm.OpenMigrationQueueFromMcp();
                    message = $"已跳转至「待迁移清单与安全预检」页（当前清单共 {_diskScanVm.PlanItems.Count} 项，等待用户核对后手动执行）。";
                    break;

                case "cleanup_rules":
                    _mainVm.ShowCleanupCommand.Execute(null);
                    if (!string.IsNullOrWhiteSpace(request.RuleId) && _cleanupVm.TryLocateCleanupRule(request.RuleId))
                    {
                        message = $"已跳转至「垃圾清理」页并定位到规则 {request.RuleId}。";
                    }
                    else
                    {
                        message = "已跳转至「垃圾清理」主页面。";
                    }
                    break;

                case "cleanup_ai_residual":
                    _mainVm.ShowCleanupCommand.Execute(null);
                    _cleanupVm.OpenAiResidualViewCommand.Execute(null);
                    message = "已跳转至「垃圾清理 → AI 疑似残留」人工复核页。";
                    break;

                case "disk_scan_tree":
                    _mainVm.ShowDiskScanCommand.Execute(null);
                    if (request.ScanId is Guid sid && request.NodeId is int nid && _diskScanVm.TryLocateNodeInTree(sid, nid))
                    {
                        message = $"已跳转至「磁盘扫描目录树」并展开定位到节点 #{nid}。";
                    }
                    else
                    {
                        message = "已跳转至「磁盘扫描」页。";
                    }
                    break;

                case "backup_center":
                    _mainVm.ShowBackupCenterCommand.Execute(null);
                    message = "已跳转至「全局备份管理中心」（只读查看）。";
                    break;

                case "quarantine":
                    _mainVm.ShowCleanupCommand.Execute(null);
                    _cleanupVm.OpenQuarantineViewCommand.Execute(null);
                    message = "已跳转至「清理隔离区」页（只读查看）。";
                    break;

                default:
                    throw new McpDispatchException(McpErrorCodes.InvalidArgument, $"不支持的目标页面：{request.Target}");
            }

            bool brought = NotifyMainWindow(request.BringToFront);
            response = new McpNavigateResponse(true, request.Target, brought, message);
        }).ConfigureAwait(false);

        return response!;
    }

    private ScanSnapshot? ResolveAuthorizedSnapshot(Guid scanId)
    {
        ScanSnapshot? fromToolset = _aiVm.Toolset.GetAuthorizedSnapshots().FirstOrDefault(s => s.ScanId == scanId);
        if (fromToolset is not null) return fromToolset;

        VolumeSnapshotLookup? fromCache = VolumeSnapshotCache.Shared.TryGetByScanId(scanId, runLiveProbe: false);
        if (fromCache is not null)
        {
            _aiVm.Toolset.AuthorizeSnapshot(fromCache.Entry.Snapshot, replacePreviousSnapshots: false);
            return fromCache.Entry.Snapshot;
        }
        return null;
    }

    private McpScanJobResult BuildJobResult(TrackedScanJob job)
    {
        AiScanSummaryResponse? diskSummary = null;
        AiCleanupScanSummaryResponse? cleanupSummary = null;

        if (job.Status == "completed" && job.ScanId is Guid sid)
        {
            try { diskSummary = _aiVm.Toolset.GetScanSummary(sid); } catch { }
        }
        if (job.Status == "completed" && job.CleanupScanId is Guid cid)
        {
            try { cleanupSummary = _aiVm.Toolset.GetCleanupScanSummary(cid); } catch { }
        }

        return new McpScanJobResult(
            JobId: job.JobId,
            Kind: job.Kind,
            Status: job.Status,
            ProgressPercent: Math.Round(job.ProgressPercent, 1),
            Message: job.Message,
            UsedCache: job.UsedCache,
            ScanId: job.ScanId,
            CleanupScanId: job.CleanupScanId,
            DiskScanSummary: diskSummary,
            CleanupScanSummary: cleanupSummary);
    }

    private static string NormalizeAndValidateFixedDrive(string rawDriveRoot)
    {
        if (string.IsNullOrWhiteSpace(rawDriveRoot))
        {
            throw new McpDispatchException(McpErrorCodes.InvalidArgument, "driveRoot 不能为空，请提供类似 C:\\ 或 D: 的本机固定盘符。");
        }

        string trimmed = rawDriveRoot.Trim();
        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal))
        {
            throw new McpDispatchException(McpErrorCodes.InvalidArgument, "出于安全边界，禁止通过 MCP 扫描 UNC 网络共享路径。");
        }

        if (trimmed.Length == 1 && char.IsAsciiLetter(trimmed[0]))
        {
            trimmed += @":\";
        }
        else if (trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
        {
            trimmed += @"\";
        }

        string normalized = VolumeSnapshotCache.NormalizeDriveRoot(trimmed);
        if (normalized.Length != 3 || !char.IsAsciiLetter(normalized[0]) || normalized[1] != ':' || normalized[2] != '\\')
        {
            throw new McpDispatchException(McpErrorCodes.InvalidArgument, $"仅支持扫描盘符根目录（例如 C:\\），不允许传入任意子路径「{rawDriveRoot}」。");
        }

        DriveInfo? matchedDrive = DriveInfo.GetDrives()
            .FirstOrDefault(d => d.Name.Equals(normalized, StringComparison.OrdinalIgnoreCase));
        if (matchedDrive is null || !matchedDrive.IsReady || matchedDrive.DriveType != DriveType.Fixed)
        {
            throw new McpDispatchException(McpErrorCodes.InvalidArgument, $"磁盘 {normalized} 不存在、未就绪或不是本机固定硬盘，拒绝扫描。");
        }

        return normalized;
    }

    private static async Task WaitBrieflyAsync(Task task, int waitSeconds, CancellationToken ct)
    {
        if (waitSeconds <= 0 || task.IsCompleted) return;
        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(waitSeconds), ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 扫描转为后台异步继续执行，由外部 Agent 通过 get_scan_job_status 轮询
        }
    }

    private void PruneOldJobs()
    {
        DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddMinutes(-30);
        foreach (KeyValuePair<string, TrackedScanJob> kv in _jobs)
        {
            if (kv.Value.Status is "completed" or "failed" or "cancelled" && kv.Value.CreatedAtUtc < cutoff)
            {
                if (_jobs.TryRemove(kv.Key, out TrackedScanJob? removed))
                {
                    removed.Cts.Dispose();
                }
            }
        }
    }

    private Task InvokeOnUiAsync(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }
        return _dispatcher.InvokeAsync(action).Task;
    }

    private async Task InvokeOnUiAsync(Func<Task> asyncAction)
    {
        if (_dispatcher.CheckAccess())
        {
            await asyncAction().ConfigureAwait(false);
            return;
        }

        Task inner = await _dispatcher.InvokeAsync(asyncAction).Task.ConfigureAwait(false);
        await inner.ConfigureAwait(false);
    }

    private static bool HasActiveModalDialog()
    {
        if (Application.Current is null) return false;
        Window? main = Application.Current.MainWindow;
        foreach (Window win in Application.Current.Windows)
        {
            if (ReferenceEquals(win, main)) continue;
            if (!win.IsVisible) continue;
            // 非模态 MCP 审阅窗不视为阻塞模态弹窗
            if (win is MoveWithSymlinkWPF.Views.AiProposalReviewWindow) continue;
            return true;
        }
        return false;
    }

    private static bool NotifyMainWindow(bool bringToFront)
    {
        Window? main = Application.Current?.MainWindow;
        if (main is null) return false;

        try
        {
            if (bringToFront)
            {
                if (main.WindowState == WindowState.Minimized)
                {
                    main.WindowState = WindowState.Normal;
                }
                main.Activate();
                return true;
            }

            if (!main.IsActive || main.WindowState == WindowState.Minimized)
            {
                FlashWindowGently(main);
            }
        }
        catch
        {
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

    private static void FlashWindowGently(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        var info = new FLASHWINFO
        {
            cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
            hwnd = hwnd,
            dwFlags = 0x00000002 | 0x0000000C, // FLASHW_TRAY | FLASHW_TIMERNOFG
            uCount = 3,
            dwTimeout = 0
        };
        FlashWindowEx(ref info);
    }
}
