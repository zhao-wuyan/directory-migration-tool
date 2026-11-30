using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MigrationCore.Models;
using MigrationCore.Models.Safety;
using MigrationCore.Models.Scanning;
using MigrationCore.Services;
using MigrationCore.Services.Safety;
using MigrationCore.Services.Scanning;
using MoveWithSymlinkWPF.Helpers;
using MoveWithSymlinkWPF.Views;

namespace MoveWithSymlinkWPF.ViewModels;

public partial class DiskScanViewModel
{
    [RelayCommand]
    private void AddSelectedToPlan()
    {
        if (_snapshot is null || SelectedRow is null || SelectedDecision is null)
            return;

        if (IsSelectedAlreadyInPlan)
        {
            var existing = PlanItems.FirstOrDefault(p => p.SourcePath.Equals(SelectedRow.FullPath, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && !IsBatchExecuting)
            {
                PlanItems.Remove(existing);
                InvalidateFrozenPlan();
                UpdateCanAddSelected();
            }
            return;
        }

        if (!CanAddSelectedToPlan) return;

        if (!_snapshot.CanUseForMigrationPlanning)
        {
            CustomMessageBox.ShowWarning("当前扫描快照处于已取消或访问受限状态，不能直接用于生成迁移清单，请先完成完整扫描。", "无法加入清单");
            return;
        }

        SubtreeHazardReport hazards = _snapshot.AnalyzeSubtreeHazards(SelectedRow.NodeId, maxExternalSamples: 2);
        if (hazards.HasBlockingHardLinks)
        {
            string peerInfo = hazards.SampleExternalPeerPaths.Length > 0
                ? $"\n\n外部关联路径示例：\n• {string.Join("\n• ", hazards.SampleExternalPeerPaths)}"
                : string.Empty;
            string detail = hazards.HardLinkKind == SubtreeHardLinkKind.ExternalLinked
                ? $"该目录包含 {hazards.ExternalHardLinkFileCount} 个指向目录外部的硬链接文件；跨卷迁移会断开共享语义且无法释放源盘对应空间，禁止直接迁移。建议改用软件原生路径设置。{peerInfo}"
                : "该目录包含未能验证归属闭环的硬链接文件，为防止跨卷复制破坏共享语义，不允许加入迁移清单。";
            CustomMessageBox.ShowWarning(detail, "跨外部硬链接拦截");
            return;
        }
        if (hazards.HasIncompleteNodes)
        {
            CustomMessageBox.ShowWarning("该目录子树在扫描中存在无法读取或损坏节点，禁止加入批量清单。", "扫描不完整拦截");
            return;
        }

        string targetPath = string.Empty;
        if (!string.IsNullOrWhiteSpace(UnifiedTargetRoot))
        {
            try
            {
                targetPath = MigrationPlanService.BuildDefaultTargetPath(
                    SelectedRow.FullPath,
                    UnifiedTargetRoot,
                    SelectedDecision.MatchedApplicationId);
            }
            catch { }
        }

        var newItem = new BatchPlanRowItem
        {
            NodeId = SelectedRow.NodeId,
            ScanId = _snapshot.ScanId,
            SourcePath = SelectedRow.FullPath,
            TargetPath = targetPath,
            ApplicationId = SelectedDecision.MatchedApplicationId,
            ApplicationLabel = SelectedDecision.MatchedApplicationName ?? SelectedRow.AttributionLabel,
            LogicalBytes = SelectedRow.LogicalBytes,
            AllocatedBytes = SelectedRow.UniqueAllocatedBytes,
            IsCompressedOrSparse = (SelectedRow.Flags & (ScanNodeFlags.IsSparseOrCompressed | ScanNodeFlags.IsWofCompressed)) != 0,
            HasSubtreeHardLinks = hazards.HasBlockingHardLinks,
            HasInternalHardLinks = hazards.HasInternalOnlyHardLinks,
            HasIncompleteScanData = hazards.HasIncompleteNodes,
            ExpectedFileCount = SelectedRow.FileCount,
            HasReparseDescendants = hazards.HasReparseDescendants,
            Level = SelectedDecision.Level,
            L3RiskAcknowledged = SelectedDecision.Level == MigrationAdmissionLevel.ManualRiskConfirm && IsL3RiskConfirmedForSelection,
            StatusText = hazards.HasInternalOnlyHardLinks ? "待预检（无损重建内部硬链接）" : "待预检"
        };

        if (!TryUpsertPlanItemRespectingHierarchy(newItem, out _, out string? coveringAncestor))
        {
            if (coveringAncestor is not null)
            {
                CustomMessageBox.ShowInformation(
                    $"上级目录已在待迁移清单中，将随上级一并迁移：\n• 上级目录：{coveringAncestor}\n• 当前目录：{SelectedRow.FullPath}",
                    "已包含于上级目录");
            }
            UpdateCanAddSelected();
            return;
        }

        InvalidateFrozenPlan();
        UpdateCanAddSelected();
    }

    /// <summary>
    /// 强制执行待迁移清单的父子目录互斥规则：
    /// - 若某级上级祖先已在清单中，拒绝重复加入子目录并返回 coveringAncestorPath；
    /// - 若已有子目录在清单中，自动移除全部被当前父目录覆盖的子目录项并替换为当前父目录。
    /// </summary>
    internal bool TryUpsertPlanItemRespectingHierarchy(
        BatchPlanRowItem newItem,
        out int replacedChildCount,
        out string? coveringAncestorPath)
    {
        replacedChildCount = 0;
        coveringAncestorPath = null;

        if (PlanItems.Any(p => p.SourcePath.Equals(newItem.SourcePath, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        coveringAncestorPath = FindCoveringAncestorInPlan(newItem.SourcePath);
        if (coveringAncestorPath is not null)
        {
            return false;
        }

        for (int i = PlanItems.Count - 1; i >= 0; i--)
        {
            if (IsStrictDescendantPath(PlanItems[i].SourcePath, newItem.SourcePath))
            {
                PlanItems.RemoveAt(i);
                replacedChildCount++;
            }
        }

        PlanItems.Add(newItem);
        return true;
    }

    [RelayCommand]
    private void RemovePlanItem(BatchPlanRowItem? item)
    {
        if (item is null || IsBatchExecuting) return;
        PlanItems.Remove(item);
        InvalidateFrozenPlan();
        UpdateCanAddSelected();
    }

    [RelayCommand]
    private void ClearPlan()
    {
        if (IsBatchExecuting) return;
        PlanItems.Clear();
        InvalidateFrozenPlan();
        UpdateCanAddSelected();
    }

    [RelayCommand]
    private void OpenSelectedInExplorer()
    {
        if (SelectedRow is null || !SelectedRow.CanOpenInExplorer) return;
        ExplorerHelper.OpenInExplorer(SelectedRow.FullPath);
    }

    [RelayCommand]
    private void OpenUnifiedTargetInExplorer()
    {
        if (string.IsNullOrWhiteSpace(UnifiedTargetRoot)) return;
        ExplorerHelper.OpenInExplorer(UnifiedTargetRoot, fallbackToExistingAncestor: true);
    }

    [RelayCommand]
    private async Task FreezeAndPreflightAsync()
    {
        if (IsBatchExecuting) return;
        if (PlanItems.Count == 0)
        {
            PreflightSummary = "迁移清单为空，请先返回目录树勾选允许迁移的目录。";
            HasPreflightBlocking = false;
            CanStartBatch = false;
            return;
        }

        var drafts = BuildPlanDrafts(PlanItems);

        MigrationTransactionRecord[] existing = [];
        try { existing = await new MigrationTransactionStore().ReadAllAsync(); }
        catch { }

        VerificationMode mode = UseContentHash ? VerificationMode.ContentHash : VerificationMode.Basic;
        (FrozenMigrationPlan frozen, BatchPreflightReport report) = await Task.Run(() =>
        {
            FrozenMigrationPlan f = _planService.FreezeAndValidatePlan(
                drafts,
                mode,
                UnifiedTargetRoot,
                checkFilesystem: true,
                existingTransactions: existing);
            BatchPreflightReport r = _planService.RunReadOnlyProcessPreflight(f);
            return (f, r);
        });
        _frozenPlan = frozen;
        CanResumeRemainingBatch = false;
        RemainingBatchCount = 0;

        int blockedCount = 0;
        for (int i = 0; i < PlanItems.Count; i++)
        {
            var matched = frozen.Items.FirstOrDefault(x => x.SourcePath.Equals(PlanItems[i].SourcePath, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
            {
                PlanItems[i].TargetPath = matched.TargetPath;
                PlanItems[i].ExecutionStatus = matched.Status;
                PlanItems[i].StatusText = matched.Status == BatchPlanItemStatus.Ready ? "预检通过" : "存在阻断";
                PlanItems[i].BlockingReason = matched.BlockingReason ?? string.Empty;
                PlanItems[i].BlockingStalePreparedTransactionId = matched.BlockingStalePreparedTransactionId;
                PlanItems[i].CloseStaleTransactionAction = row => _ = CloseStalePreparedTransactionAsync(row);
                if (matched.Status != BatchPlanItemStatus.Ready) blockedCount++;
            }
        }

        UpdateTargetSpaceHint();
        CanStartBatch = report.CanStart;
        HasPreflightBlocking = !report.CanStart;
        long totalBytes = PlanItems.Sum(p => Math.Max(p.AllocatedBytes, p.LogicalBytes));
        PreflightSummary = report.CanStart
            ? $"全部 {frozen.Items.Length} 项（共 {FileStatsService.FormatBytes(totalBytes)}）已通过预检（核对模式：{(UseContentHash ? "完整 SHA-256" : "快速核对")}），可开始串行迁移。"
            : $"{Math.Max(1, blockedCount)} 项存在预检阻断（共 {frozen.Items.Length} 项 · {FileStatsService.FormatBytes(totalBytes)}）：{string.Join("；", report.BlockingIssues.Take(2))}";
    }

    private async Task CloseStalePreparedTransactionAsync(BatchPlanRowItem row)
    {
        if (IsBatchExecuting || row.BlockingStalePreparedTransactionId is not Guid txId) return;
        if (OperationExecutionGate.Shared.IsBusy)
        {
            CustomMessageBox.ShowWarning("当前有其他清理、迁移或备份操作正在执行，请等待完成后再关闭残留事务。", "操作互斥");
            return;
        }

        try
        {
            var store = new MigrationTransactionStore();
            (bool closed, string message) = await store.CloseStalePreparedAsync(txId);
            if (!closed)
            {
                CustomMessageBox.ShowWarning(message, "无法关闭残留事务");
                return;
            }

            row.BlockingStalePreparedTransactionId = null;
            await FreezeAndPreflightAsync();

            if (Application.Current?.MainWindow?.DataContext is MainViewModel main)
            {
                await main.RefreshGlobalStatusAsync();
            }
        }
        catch (Exception ex)
        {
            CustomMessageBox.ShowError($"关闭残留准备事务失败：\n{ex.Message}", "操作失败");
        }
    }

    [RelayCommand]
    private async Task ExecuteBatchAsync()
    {
        if (IsBatchExecuting || _frozenPlan is null || !CanStartBatch) return;
        if (OperationExecutionGate.Shared.IsBusy)
        {
            CustomMessageBox.ShowWarning("当前有其他清理、迁移或备份操作正在执行，请等待完成后再启动批量迁移。", "操作互斥");
            return;
        }

        bool confirmed = CustomMessageBox.ShowQuestion(
            $"确认按冻结计划 #{_frozenPlan.PlanRevision} 串行迁移 {_frozenPlan.Items.Length} 个目录吗？\n\n" +
            $"• 核对模式：{(UseContentHash ? "完整内容 SHA-256 哈希核对（较耗时）" : "默认快速核对（相对路径 + 大小 + 元数据）")}\n" +
            "• 每项迁移都会保留原盘备份，不会自动删除原件；\n" +
            "• 任一单项失败会立即暂停后续队列并保留现场证据。",
            "确认开始批量安全迁移",
            yesText: "开始迁移",
            noText: "取消");

        if (!confirmed) return;

        await RunBatchPlanAsync(_frozenPlan, isResume: false);
    }

    [RelayCommand]
    private async Task ResumeRemainingBatchAsync()
    {
        if (IsBatchExecuting || !CanResumeRemainingBatch) return;
        if (OperationExecutionGate.Shared.IsBusy)
        {
            CustomMessageBox.ShowWarning("当前有其他清理、迁移或备份操作正在执行，请等待完成后再继续剩余队列。", "操作互斥");
            return;
        }

        BatchPlanRowItem[] remainingRows = PlanItems
            .Where(r => r.ExecutionStatus is BatchPlanItemStatus.Skipped or BatchPlanItemStatus.Pending or BatchPlanItemStatus.Ready)
            .ToArray();

        if (remainingRows.Length == 0)
        {
            CanResumeRemainingBatch = false;
            RemainingBatchCount = 0;
            return;
        }

        var drafts = BuildPlanDrafts(remainingRows);
        MigrationTransactionRecord[] existing = [];
        try { existing = await new MigrationTransactionStore().ReadAllAsync(); }
        catch { }

        VerificationMode mode = UseContentHash ? VerificationMode.ContentHash : VerificationMode.Basic;
        (FrozenMigrationPlan remainingPlan, BatchPreflightReport report) = await Task.Run(() =>
        {
            FrozenMigrationPlan f = _planService.FreezeAndValidatePlan(
                drafts,
                mode,
                UnifiedTargetRoot,
                checkFilesystem: true,
                existingTransactions: existing);
            BatchPreflightReport r = _planService.RunReadOnlyProcessPreflight(f);
            return (f, r);
        });

        if (!report.CanStart)
        {
            foreach (MigrationPlanItem checkedItem in remainingPlan.Items)
            {
                var row = remainingRows.FirstOrDefault(r => r.SourcePath.Equals(checkedItem.SourcePath, StringComparison.OrdinalIgnoreCase));
                if (row is not null && checkedItem.Status != BatchPlanItemStatus.Ready)
                {
                    row.BlockingReason = checkedItem.BlockingReason ?? string.Empty;
                    row.StatusText = "预检阻断（等待处理）";
                }
            }

            string reason = string.Join("；", report.BlockingIssues);
            BatchLogBatcher.Enqueue($"[{DateTime.Now:HH:mm:ss}] [继续队列预检阻断] {reason}");
            BatchLogBatcher.FlushNow();
            CustomMessageBox.ShowWarning(
                $"剩余 {remainingRows.Length} 项未能通过启动前预检，暂无法继续：\n\n{reason}",
                "剩余队列预检未通过");
            return;
        }

        await RunBatchPlanAsync(remainingPlan, isResume: true);
    }

    private static MigrationPlanDraftItem[] BuildPlanDrafts(IEnumerable<BatchPlanRowItem> rows) =>
        rows.Select(p => new MigrationPlanDraftItem(
            SourcePath: p.SourcePath,
            TargetPath: string.IsNullOrWhiteSpace(p.TargetPath) ? null : p.TargetPath,
            LogicalBytes: p.LogicalBytes,
            AllocatedBytes: p.AllocatedBytes,
            IsCompressedOrSparse: p.IsCompressedOrSparse,
            HasSubtreeHardLinks: p.HasSubtreeHardLinks,
            HasIncompleteScanData: p.HasIncompleteScanData,
            L3RiskAcknowledged: p.L3RiskAcknowledged,
            ScanId: p.ScanId,
            NodeId: p.NodeId,
            Source: p.Source,
            HasInternalHardLinks: p.HasInternalHardLinks,
            ExpectedFileCount: p.ExpectedFileCount,
            HasReparseDescendants: p.HasReparseDescendants)).ToArray();

    private async Task RunBatchPlanAsync(FrozenMigrationPlan plan, bool isResume)
    {
        ActiveSubView = DiskScanSubView.BatchExecution;
        IsBatchExecuting = true;
        IsBatchFinished = false;
        CanResumeRemainingBatch = false;
        RemainingBatchCount = 0;
        ExecutionHeaderTitle = isResume ? "正在继续执行剩余迁移队列" : "正在执行批量安全迁移";
        ExecutionHeaderSubtitle = $"串行复用手动迁移底座（{ActiveVerifyModeText}）；完成后原目录将在源盘改名保留，绝不自动删除。";

        if (!isResume)
        {
            BatchLogBatcher.Clear();
            foreach (var row in PlanItems)
            {
                row.ExecutionStatus = BatchPlanItemStatus.Ready;
                row.StatusText = "排队等待中";
                row.BlockingReason = string.Empty;
            }
        }
        else
        {
            var resumingPaths = new HashSet<string>(plan.Items.Select(i => i.SourcePath), StringComparer.OrdinalIgnoreCase);
            foreach (var row in PlanItems)
            {
                if (resumingPaths.Contains(row.SourcePath))
                {
                    row.ExecutionStatus = BatchPlanItemStatus.Ready;
                    row.StatusText = "排队等待中";
                    row.BlockingReason = string.Empty;
                }
            }
            BatchLogBatcher.Enqueue($"[{DateTime.Now:HH:mm:ss}] [继续队列] 跳过前序失败项，开始串行迁移剩余 {plan.Items.Length} 项…");
        }

        ResetActiveExecutionVisuals();
        _batchCts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<BatchItemProgress>(p =>
            {
                var row = PlanItems.FirstOrDefault(r => r.SourcePath.Equals(p.SourcePath, StringComparison.OrdinalIgnoreCase));
                int ordinal = row is not null ? PlanItems.IndexOf(row) + 1 : p.ItemIndex + 1;
                ExecutionQueueBadgeText = $"{ordinal} / {Math.Max(PlanItems.Count, p.TotalItems)} 进行中";
                if (row is not null)
                {
                    row.ExecutionStatus = p.ItemStatus;
                    ActiveItemTitle = row.DisplayTitle;
                    ActiveItemSourcePath = row.SourcePath;
                    ActiveItemTargetPath = row.TargetPath;

                    double pct = p.InnerProgress?.PercentComplete
                        ?? (p.ItemStatus == BatchPlanItemStatus.CompletedAwaitingVerification ? 100 : 0);
                    ActiveItemPercent = Math.Clamp(pct, 0, 100);
                    ActivePercentText = $"{ActiveItemPercent:F0}%";

                    row.StatusText = p.ItemStatus switch
                    {
                        BatchPlanItemStatus.Running => $"正在迁移 · {ActiveItemPercent:F0}%",
                        BatchPlanItemStatus.CompletedAwaitingVerification => "已完成 · 待用户验证",
                        BatchPlanItemStatus.Failed => "失败（队列已暂停）",
                        BatchPlanItemStatus.Cancelled => "已取消",
                        BatchPlanItemStatus.Skipped => "已暂停（等待继续）",
                        _ => "排队等待中"
                    };
                }

                UpdateExecutionMetricsAndSteps(p);
            });

            var logProgress = new InlineProgress<string>(msg =>
            {
                BatchLogBatcher.Enqueue($"[{DateTime.Now:HH:mm:ss}] {msg}");
            });

            BatchMigrationSummary summary = await _batchService.ExecuteBatchAsync(
                plan,
                robocopyThreads: 8,
                largeFileThresholdMB: 1024,
                progress,
                logProgress,
                _batchCts.Token);

            foreach (MigrationPlanItem finalItem in summary.FinalItems)
            {
                var row = PlanItems.FirstOrDefault(r => r.SourcePath.Equals(finalItem.SourcePath, StringComparison.OrdinalIgnoreCase));
                if (row is not null)
                {
                    row.ExecutionStatus = finalItem.Status;
                    row.BlockingReason = finalItem.BlockingReason ?? string.Empty;
                    row.StatusText = finalItem.Status switch
                    {
                        BatchPlanItemStatus.CompletedAwaitingVerification => "已完成 · 待用户验证",
                        BatchPlanItemStatus.Failed => "失败（队列已暂停）",
                        BatchPlanItemStatus.Cancelled => "已取消",
                        BatchPlanItemStatus.Skipped => "已暂停（等待继续）",
                        _ => row.StatusText
                    };
                }

                if (finalItem.Status == BatchPlanItemStatus.CompletedAwaitingVerification)
                {
                    MarkPathMigratedInSession(finalItem.SourcePath);
                }
            }

            BatchLogBatcher.FlushNow();
            IsBatchFinished = true;

            int totalSucceeded = PlanItems.Count(r => r.ExecutionStatus == BatchPlanItemStatus.CompletedAwaitingVerification);
            int totalFailed = PlanItems.Count(r => r.ExecutionStatus == BatchPlanItemStatus.Failed);
            int remainingCount = PlanItems.Count(r => r.ExecutionStatus is BatchPlanItemStatus.Skipped or BatchPlanItemStatus.Pending or BatchPlanItemStatus.Ready);

            RemainingBatchCount = summary.PausedDueToFailure ? remainingCount : 0;
            CanResumeRemainingBatch = summary.PausedDueToFailure && remainingCount > 0;
            ExecutionQueueBadgeText = $"{totalSucceeded} / {PlanItems.Count} 已完成";

            if (summary.PausedDueToFailure)
            {
                ExecutionHeaderTitle = "批量迁移已暂停（检测到失败项）";
                ExecutionHeaderSubtitle = remainingCount > 0
                    ? $"{summary.PauseReason}（可点击左侧「继续剩余队列」跳过失败项并迁移其余 {remainingCount} 项）"
                    : (summary.PauseReason ?? "单项失败已自动暂停后续队列并保留现场证据。");
            }
            else if (totalFailed > 0)
            {
                ExecutionHeaderTitle = $"批量迁移已结束（成功 {totalSucceeded} 项，失败 {totalFailed} 项）";
                ExecutionHeaderSubtitle = $"已累计完成 {totalSucceeded} 项技术迁移，原始备份已保留在源盘；另有 {totalFailed} 项失败未迁移。";
            }
            else
            {
                ExecutionHeaderTitle = "批量安全迁移已完成（待用户验证）";
                ExecutionHeaderSubtitle = $"已完成 {totalSucceeded} 项技术迁移，全部原始备份已保留在源盘；请验证软件正常后前往「备份管理」处理。";
            }

            if (Application.Current?.MainWindow?.DataContext is MainViewModel main)
            {
                await main.RefreshGlobalStatusAsync();
            }

            if (summary.PausedDueToFailure)
            {
                string resumeHint = remainingCount > 0
                    ? $"\n\n点击左侧「继续剩余队列（{remainingCount}）」可跳过失败项并继续迁移其余项目。"
                    : string.Empty;
                CustomMessageBox.ShowWarning(
                    $"{summary.PauseReason}\n\n已成功的 {totalSucceeded} 项原始备份均已保留，请前往顶栏「备份管理」验证或核查。{resumeHint}",
                    "批量队列已暂停");
            }
            else if (totalSucceeded > 0 && totalFailed > 0)
            {
                CustomMessageBox.ShowWarning(
                    $"剩余队列已全部执行完毕：累计成功 {totalSucceeded} 项，失败 {totalFailed} 项。\n\n已成功项的原始备份均已保留在源盘（不会自动删除）。\n请先启动软件验证功能正常，再前往顶栏「备份管理」确认处理备份。",
                    "批量迁移已结束（含失败项）");
            }
            else if (totalSucceeded > 0)
            {
                CustomMessageBox.ShowSuccess(
                    $"已完成 {totalSucceeded} 项技术迁移！\n\n原始备份均已保留在源盘（不会释放原盘空间，也不会自动删除）。\n请先启动软件验证功能正常，再前往顶栏「备份管理」确认处理备份。",
                    "批量迁移完成（待用户验证）");
            }
        }
        catch (Exception ex)
        {
            BatchLogBatcher.FlushNow();
            IsBatchFinished = true;
            ExecutionHeaderTitle = "批量迁移异常中止";
            ExecutionHeaderSubtitle = ex.Message;
            CustomMessageBox.ShowError($"批量迁移失败：\n{ex.Message}", "执行错误");
        }
        finally
        {
            IsBatchExecuting = false;
            InvalidateFrozenPlan();
            _batchCts?.Dispose();
            _batchCts = null;
        }
    }

    [RelayCommand]
    private void CancelBatch()
    {
        _batchCts?.Cancel();
        ActiveStageBadgeText = "正在安全停止…";
    }

    private void ApplySnapshot(ScanSnapshot snapshot, string volumeTitle, double elapsedSec) =>
        ApplySnapshotCore(snapshot, volumeTitle, elapsedSec, cacheLookup: null);

    private void MarkPathMigratedInSession(string sourcePath, TreeRowMigratedState state = TreeRowMigratedState.AwaitingVerification)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) return;
        _migratedPathStates[sourcePath] = state;
        foreach (ScanTreeRowItem treeRow in VisibleTreeRows)
        {
            if (treeRow.FullPath.Equals(sourcePath, StringComparison.OrdinalIgnoreCase))
            {
                treeRow.MigratedState = state;
            }
        }
    }

    /// <summary>
    /// 根据事务库最新状态联动更新目录树各行的迁移/还原徽章与勾选权限（纯内存聚合，零 UI 线程磁盘 I/O）：
    /// - 迁移未验证 → 已迁移·待验证（不可重复勾选）
    /// - 迁移已验证/已处理备份 → 已迁移（不可重复勾选）
    /// - 还原未验证/未处理还原备份 → 已还原·待验证（恢复可勾选）
    /// - 还原且还原备份已验证并处理完毕 → None（恢复原 L1/L3 状态）
    /// </summary>
    public void SyncMigratedPathStatesFromTransactions(IEnumerable<MigrationTransactionRecord> records)
    {
        var nextStates = ComputeMigratedPathStates(records);

        bool changed = nextStates.Count != _migratedPathStates.Count;
        if (!changed)
        {
            foreach (var (path, st) in nextStates)
            {
                if (!_migratedPathStates.TryGetValue(path, out var prev) || prev != st)
                {
                    changed = true;
                    break;
                }
            }
        }

        _migratedPathStates.Clear();
        foreach (var (path, st) in nextStates)
        {
            _migratedPathStates[path] = st;
        }

        bool selectedAffected = false;
        foreach (ScanTreeRowItem row in VisibleTreeRows)
        {
            TreeRowMigratedState targetState = _migratedPathStates.TryGetValue(row.FullPath, out var st)
                ? st
                : TreeRowMigratedState.None;
            if (row.MigratedState != targetState)
            {
                row.MigratedState = targetState;
                if (ReferenceEquals(row, SelectedRow))
                {
                    selectedAffected = true;
                }
            }
        }

        if (selectedAffected && SelectedRow is not null)
        {
            InspectSelectedRow(SelectedRow);
        }
    }

    internal static Dictionary<string, TreeRowMigratedState> ComputeMigratedPathStates(IEnumerable<MigrationTransactionRecord> records)
    {
        var result = new Dictionary<string, TreeRowMigratedState>(StringComparer.OrdinalIgnoreCase);
        var completedRecords = records
            .Where(r => r.Stage == MigrationStage.AwaitingUserVerification && !string.IsNullOrWhiteSpace(r.SourcePath))
            .ToArray();

        foreach (var group in completedRecords.GroupBy(r => r.SourcePath, StringComparer.OrdinalIgnoreCase))
        {
            MigrationTransactionRecord latest = BackupManagementService.SelectLatestEffectiveRecord(group, completedRecords);

            bool backupCleaned = latest.BackupState is BackupState.Recycled or BackupState.Deleted
                || (string.IsNullOrWhiteSpace(latest.BackupPath) && latest.UserVerifiedAtUtc.HasValue);
            bool userVerified = latest.UserVerifiedAtUtc.HasValue || latest.BackupState == BackupState.UserVerified;

            if (latest.Mode == MigrationMode.Restore)
            {
                // 还原完成后：若目标盘还原备份尚未验证并处理，提示「已还原·待验证」；处理完毕后彻底恢复为未迁移状态
                if (!backupCleaned)
                {
                    result[latest.SourcePath] = TreeRowMigratedState.RestoredAwaitingVerification;
                }
            }
            else
            {
                result[latest.SourcePath] = (backupCleaned || userVerified)
                    ? TreeRowMigratedState.VerifiedOrCleaned
                    : TreeRowMigratedState.AwaitingVerification;
            }
        }

        return result;
    }

    public void PruneCompletedPlanItemsAndSyncTree()
    {
        bool removedAny = false;
        for (int i = PlanItems.Count - 1; i >= 0; i--)
        {
            if (PlanItems[i].ExecutionStatus == BatchPlanItemStatus.CompletedAwaitingVerification)
            {
                if (!_migratedPathStates.ContainsKey(PlanItems[i].SourcePath))
                {
                    _migratedPathStates[PlanItems[i].SourcePath] = TreeRowMigratedState.AwaitingVerification;
                }
                PlanItems.RemoveAt(i);
                removedAny = true;
            }
        }

        if (removedAny)
        {
            InvalidateFrozenPlan();
        }

        foreach (ScanTreeRowItem row in VisibleTreeRows)
        {
            if (_migratedPathStates.TryGetValue(row.FullPath, out var st))
            {
                row.MigratedState = st;
            }
        }

        SyncTreePlanChecks();
        if (SelectedRow is not null)
        {
            InspectSelectedRow(SelectedRow);
        }
        else
        {
            UpdateCanAddSelected();
        }
    }

    private void ApplySnapshotCore(ScanSnapshot snapshot, string volumeTitle, double elapsedSec, VolumeSnapshotLookup? cacheLookup)
    {
        _snapshot = snapshot;
        _hotspotPathKeptNodes = null;
        _hotspotPathAncestorNodes = null;
        IsHotspotPathTreeExpanded = false;
        HasSnapshot = true;
        SnapshotVolumeTitle = volumeTitle;
        IsSnapshotMftBackend = snapshot.Backend == ScanBackendKind.RawNtfsMft;
        SnapshotModeBadge = IsSnapshotMftBackend
            ? $"MFT · {elapsedSec:F1} s"
            : $"目录遍历降级 · {elapsedSec:F1} s";
        SnapshotVolumeSummary = $"已用 {FileStatsService.FormatBytes(snapshot.Volume.UsedBytes)} / {FileStatsService.FormatBytes(snapshot.Volume.TotalBytes)} · 剩余 {FileStatsService.FormatBytes(snapshot.Volume.FreeBytes)}";
        UsnStatusNote = snapshot.Backend == ScanBackendKind.DirectoryWalkFallback
            ? (snapshot.FallbackReason ?? "降级遍历模式，执行迁移前将逐项实时核验")
            : snapshot.RequiresLiveReverification
                ? "活跃卷或 USN 水位变化，执行前将强制实时复核"
                : $"USN 水位稳定（{snapshot.UsnStartNextUsn}）";
        IsSnapshotStale = cacheLookup?.IsStale == true;
        SnapshotStaleMessage = cacheLookup?.StaleReason ?? string.Empty;
        BreadcrumbText = $"此电脑  ›  {snapshot.Volume.DriveRoot.TrimEnd('\\')}";

        // 同步选中卡片，确保顶部「重新扫描」总是重扫当前查看的盘
        VolumeCardItem? matchingCard = VolumeCards.FirstOrDefault(v =>
            v.DriveRoot.Equals(snapshot.Volume.DriveRoot, StringComparison.OrdinalIgnoreCase));
        if (matchingCard is not null)
        {
            SelectedVolumeCard = matchingCard;
        }

        SelectedRow = null;
        RebuildVisibleRows();
        SnapshotChanged?.Invoke(this, snapshot);
    }

    [RelayCommand]
    private void ToggleAiDrawer()
    {
        IsAiDrawerOpen = !IsAiDrawerOpen;
    }

    [RelayCommand]
    private void ClearMcpStagedItems()
    {
        if (IsBatchExecuting) return;
        for (int i = PlanItems.Count - 1; i >= 0; i--)
        {
            if (PlanItems[i].Source == BatchPlanItemSource.McpProposal)
            {
                PlanItems.RemoveAt(i);
            }
        }
        InvalidateFrozenPlan();
        UpdateCanAddSelected();
    }

    internal Task FreezeAndPreflightForMcpAsync() => FreezeAndPreflightAsync();

    internal void OpenMigrationQueueFromMcp()
    {
        if (IsBatchExecuting) return;
        PruneCompletedPlanItemsAndSyncTree();
        ActiveSubView = DiskScanSubView.MigrationQueue;
        UpdateTargetSpaceHint();
    }

    /// <summary>
    /// 接收用户人工审核采纳的内置 AI 建议或外部 MCP 暂存项（仅加入待迁移清单，绝不自动启动执行，仍须全量策略与子树复核）。
    /// 支持按 scanId 跨盘查找有效会话快照（不局限于当前目录树显示的单盘快照）。
    /// </summary>
    public (bool Added, string Message) TryAddAiProposalToPlan(
        Guid scanId,
        int nodeId,
        string? suggestedTargetPath,
        BatchPlanItemSource source = BatchPlanItemSource.AiProposal)
    {
        if (IsBatchExecuting)
        {
            return (false, "当前正在执行批量迁移，请等待完成后再修改清单。");
        }

        ScanSnapshot? targetSnapshot = ResolveSnapshotById(scanId);
        if (targetSnapshot is null)
        {
            return (false, "指定的磁盘扫描快照已变更或已释放，请重新扫描后再加入清单。");
        }

        if (!targetSnapshot.CanUseForMigrationPlanning)
        {
            return (false, "当前扫描快照处于已取消或访问受限状态，不能用于生成迁移清单。");
        }

        if ((uint)nodeId >= (uint)targetSnapshot.Nodes.Length || !targetSnapshot.Nodes[nodeId].IsDirectory)
        {
            return (false, "建议指向的目录节点在当前快照中无效。");
        }

        ref readonly ScanNodeRecord node = ref targetSnapshot.Nodes[nodeId];
        string fullPath = targetSnapshot.GetFullPath(nodeId);

        if (PlanItems.Any(p => p.SourcePath.Equals(fullPath, StringComparison.OrdinalIgnoreCase)))
        {
            return (true, $"「{fullPath}」已在待迁移清单中。");
        }

        SafetyPolicyDecision decision = MigrationSafetyPolicy.EvaluateSource(
            fullPath, _catalog, SafetyEvaluationContext.ScanPreview, checkFilesystem: false, environment: _policyEnvironment);

        if (decision.IsHardDenied)
        {
            return (false, $"安全策略硬拦截（L0）：{decision.Summary}");
        }

        if (decision.Level == MigrationAdmissionLevel.VendorNativeRecommended)
        {
            return (false, "该目录属于 L2 厂商原生引导项，不建议符号链接迁移，请使用官方原生方案。");
        }

        SubtreeHazardReport hazards = targetSnapshot.AnalyzeSubtreeHazards(nodeId, maxExternalSamples: 2);
        if (hazards.HasBlockingHardLinks)
        {
            string peerHint = hazards.SampleExternalPeerPaths.Length > 0
                ? $"（外部关联：{string.Join("；", hazards.SampleExternalPeerPaths)}）"
                : string.Empty;
            return (false, $"该目录子树包含指向目录外部的硬链接文件{peerHint}，为防止破坏共享语义与释放空间落空，禁止加入迁移清单。");
        }
        if (hazards.HasIncompleteNodes)
        {
            return (false, "该目录子树扫描不完整或存在损坏节点，禁止加入迁移清单。");
        }

        string targetPath = string.Empty;
        if (!string.IsNullOrWhiteSpace(suggestedTargetPath))
        {
            targetPath = suggestedTargetPath;
        }
        else if (!string.IsNullOrWhiteSpace(UnifiedTargetRoot))
        {
            try
            {
                targetPath = MigrationPlanService.BuildDefaultTargetPath(
                    fullPath, UnifiedTargetRoot, decision.MatchedApplicationId);
            }
            catch { }
        }

        string sourceLabel = source == BatchPlanItemSource.McpProposal ? "外部 MCP 暂存" : "AI 建议";
        var planItem = new BatchPlanRowItem
        {
            NodeId = nodeId,
            ScanId = targetSnapshot.ScanId,
            SourcePath = fullPath,
            TargetPath = targetPath,
            ApplicationId = decision.MatchedApplicationId,
            ApplicationLabel = decision.MatchedApplicationName ?? string.Empty,
            LogicalBytes = node.LogicalBytes,
            AllocatedBytes = node.UniqueAllocatedBytes,
            IsCompressedOrSparse = (node.Flags & (ScanNodeFlags.IsSparseOrCompressed | ScanNodeFlags.IsWofCompressed)) != 0,
            HasSubtreeHardLinks = hazards.HasBlockingHardLinks,
            HasInternalHardLinks = hazards.HasInternalOnlyHardLinks,
            HasIncompleteScanData = hazards.HasIncompleteNodes,
            ExpectedFileCount = node.FileCount,
            HasReparseDescendants = hazards.HasReparseDescendants,
            Level = decision.Level,
            Source = source,
            // L3 项严禁替用户自动勾选确认，必须由用户在清单页人工核对后勾选
            L3RiskAcknowledged = false,
            StatusText = decision.Level == MigrationAdmissionLevel.ManualRiskConfirm
                ? (hazards.HasInternalOnlyHardLinks ? $"待预检（{sourceLabel} · 内部硬链接无损重建 · 需人工确认 L3）" : $"待预检（{sourceLabel} · 需人工确认 L3）")
                : (hazards.HasInternalOnlyHardLinks ? $"待预检（{sourceLabel} · 内部硬链接无损重建）" : $"待预检（{sourceLabel}）")
        };

        if (!TryUpsertPlanItemRespectingHierarchy(planItem, out int replacedChildCount, out string? coveringAncestor))
        {
            if (coveringAncestor is not null)
            {
                return (false, $"上级目录「{coveringAncestor}」已在待迁移清单中，已覆盖该子目录，无需重复加入。");
            }
            return (true, $"「{fullPath}」已在待迁移清单中。");
        }

        SyncTreePlanChecks();
        InvalidateFrozenPlan();
        UpdateCanAddSelected();

        string replaceNote = replacedChildCount > 0
            ? $"，并自动合并覆盖了 {replacedChildCount} 个已选子目录"
            : string.Empty;
        return (true, $"已将「{Path.GetFileName(fullPath.TrimEnd('\\'))}」加入待迁移清单{replaceNote}（未执行，请前往清单页核对目标并手动启动）。");
    }

    private ScanSnapshot? ResolveSnapshotById(Guid scanId)
    {
        if (scanId == Guid.Empty) return null;
        if (_snapshot is not null && _snapshot.ScanId == scanId)
        {
            return _snapshot;
        }

        VolumeSnapshotLookup? cached = _snapshotCache.TryGetByScanId(scanId, runLiveProbe: false);
        if (cached is not null)
        {
            return cached.Entry.Snapshot;
        }

        return AiAssistant?.Toolset.GetAuthorizedSnapshots().FirstOrDefault(s => s.ScanId == scanId);
    }

    /// <summary>
    /// 在目录树中自动展开祖先路径并选中指定节点（供 AI 诊断卡片一键核实）。
    /// </summary>
    public bool TryLocateNodeInTree(Guid scanId, int nodeId)
    {
        if (_snapshot is null || _snapshot.ScanId != scanId) return false;
        if ((uint)nodeId >= (uint)_snapshot.Nodes.Length) return false;
        if (IsHiddenSystemVolumeNode(_snapshot, nodeId)) return false;

        ActiveSubView = DiskScanSubView.DirectoryTree;
        IsAiDrawerOpen = false;
        if (!string.IsNullOrEmpty(SearchFilter))
        {
            SearchFilter = string.Empty;
        }
        if (BrowseMode != ScanBrowseMode.DirectoryTree)
        {
            BrowseMode = ScanBrowseMode.DirectoryTree;
        }
        else
        {
            RebuildVisibleRows();
        }

        var ancestorChain = new Stack<int>();
        int cur = nodeId;
        int guard = 0;
        while (cur >= 0 && cur != _snapshot.RootNodeId && guard++ < 64)
        {
            ancestorChain.Push(cur);
            int parent = _snapshot.Nodes[cur].ParentNodeId;
            if (parent == cur) break;
            cur = parent;
        }

        ScanTreeRowItem? located = null;
        while (ancestorChain.Count > 0)
        {
            int nextId = ancestorChain.Pop();
            ScanTreeRowItem? row = VisibleTreeRows.FirstOrDefault(r => !r.IsLoadMorePlaceholder && r.NodeId == nextId);
            if (row is null) break;

            located = row;
            if (ancestorChain.Count > 0 && !row.IsExpanded && row.HasChildren)
            {
                ToggleExpand(row);
            }
        }

        if (located is not null)
        {
            SelectedRow = located;
            return true;
        }

        return false;
    }

    private (int LargeDirCount, int L1Count, long L1Bytes) SummarizeSnapshotHighlights(ScanSnapshot snapshot)
    {
        const long OneGb = 1024L * 1024 * 1024;
        int l1Count = 0;
        long l1Bytes = 0;

        int[] hotspots = CollectDisjointHotspots(snapshot, minAllocatedBytes: OneGb, maxCount: 120);
        int largeDirs = hotspots.Length;
        foreach (int nodeId in hotspots)
        {
            string fullPath = snapshot.GetFullPath(nodeId);
            SafetyPolicyDecision d = MigrationSafetyPolicy.EvaluateSource(
                fullPath, _catalog, SafetyEvaluationContext.ScanPreview, checkFilesystem: false, environment: _policyEnvironment);
            if (d.Level == MigrationAdmissionLevel.VerifiedEligible)
            {
                l1Count++;
                l1Bytes += snapshot.Nodes[nodeId].UniqueAllocatedBytes;
            }
        }
        return (largeDirs, l1Count, l1Bytes);
    }

    /// <summary>
    /// 采集互不嵌套的大软件/热点目录（穿透 L0 容器目录与单子项包装层，保证任意两项无父子包含关系，绝不重复计算空间）。
    /// </summary>
    private int[] CollectDisjointHotspots(ScanSnapshot snapshot, long minAllocatedBytes, int maxCount) =>
        ScanHotspotAnalyzer.CollectDisjointHotspots(
            snapshot,
            _catalog,
            minAllocatedBytes,
            maxCount,
            HotspotTraversalOptions.DiskScanUi with { PolicyEnvironment = _policyEnvironment });

    private UiLogBatcher? _batchLogBatcher;
    private UiLogBatcher BatchLogBatcher => _batchLogBatcher ??= new UiLogBatcher(BatchLogs);
    private string _lastActiveItemSourcePath = string.Empty;

    private void ResetActiveExecutionVisuals()
    {
        _lastActiveItemSourcePath = string.Empty;
        ActiveItemPercent = 0;
        ActivePercentText = "0%";
        ActiveCopiedText = "—";
        ActiveSpeedText = "—";
        ActiveEtaText = "计算中…";
        ActiveStageBadgeText = "阶段 1 / 4 · 安全复核";
        ExecStep1State = 0; ExecStep1Percent = 0; ExecStep1Note = "等待开始";
        ExecStep2State = 0; ExecStep2Percent = 0; ExecStep2Note = "等待复核通过";
        ExecStep3State = 0; ExecStep3Percent = 0; ExecStep3Note = "等待复制完成";
        ExecStep4State = 0; ExecStep4Percent = 0; ExecStep4Note = "等待核对通过";
    }

    private void UpdateExecutionMetricsAndSteps(BatchItemProgress p)
    {
        if (!_lastActiveItemSourcePath.Equals(p.SourcePath, StringComparison.OrdinalIgnoreCase))
        {
            ResetActiveExecutionVisuals();
            _lastActiveItemSourcePath = p.SourcePath;
        }

        MigrationProgress? inner = p.InnerProgress;
        if (inner is not null)
        {
            if (inner.TotalBytes > 0)
            {
                ActiveCopiedText = $"{FileStatsService.FormatBytes(inner.CopiedBytes)} / {FileStatsService.FormatBytes(inner.TotalBytes)}";
            }
            else if (inner.CopiedBytes > 0)
            {
                ActiveCopiedText = FileStatsService.FormatBytes(inner.CopiedBytes);
            }

            if (inner.CopyPhase == CopyPhase.Sampling)
            {
                ActiveSpeedText = inner.SpeedBytesPerSecond > 0
                    ? $"{FileStatsService.FormatBytes((long)inner.SpeedBytesPerSecond)}/s"
                    : "—";
                ActiveEtaText = inner.EstimatedTimeRemaining is TimeSpan eta && eta.TotalSeconds > 0
                    ? (eta.TotalMinutes >= 1 ? $"约 {(int)eta.TotalMinutes} 分 {eta.Seconds} 秒" : $"约 {eta.Seconds} 秒")
                    : "计算中…";
            }
            else
            {
                ActiveSpeedText = "—";
                ActiveEtaText = inner.Stage == MigrationStage.AwaitingUserVerification ? "已完成" : "—";
            }

            bool isCopyStage = inner.CopyPhase is CopyPhase.Preparing or CopyPhase.ProcessStarted
                or CopyPhase.ReadingOutput or CopyPhase.WaitingForExit or CopyPhase.Sampling
                || (inner.CopyPhase is null && inner.CurrentPhase == 2);
            bool isVerifyStage = inner.CopyPhase is CopyPhase.Verifying or CopyPhase.Promoting or CopyPhase.Completed
                || (inner.CopyPhase is null && inner.CurrentPhase == 3);

            if (!isCopyStage && !isVerifyStage && inner.CurrentPhase <= 1)
            {
                bool step1Passed = inner.Stage == MigrationStage.Prepared;
                ActiveStageBadgeText = "阶段 1 / 4 · 安全复核";
                ExecStep1State = step1Passed ? 2 : 1;
                ExecStep1Percent = step1Passed ? 100 : Math.Clamp(inner.StagePercent, 25, 95);
                ExecStep1Note = step1Passed ? "已通过" : "复核与快检中…";
                ExecStep2State = 0; ExecStep2Percent = 0; ExecStep2Note = "等待复核通过";
                ExecStep3State = 0; ExecStep3Percent = 0; ExecStep3Note = "等待复制完成";
                ExecStep4State = 0; ExecStep4Percent = 0; ExecStep4Note = "等待核对通过";
            }
            else if (isCopyStage)
            {
                double step2Pct = Math.Clamp(inner.StagePercent, 0, 100);
                ActiveStageBadgeText = inner.CopyPhase == CopyPhase.Preparing
                    ? "阶段 2 / 4 · 采集基线"
                    : "阶段 2 / 4 · 复制文件";
                ExecStep1State = 2; ExecStep1Percent = 100; ExecStep1Note = "已通过";
                ExecStep2State = 1; ExecStep2Percent = step2Pct;
                ExecStep2Note = inner.CopyPhase == CopyPhase.Preparing
                    ? (inner.TotalItems > 0 ? $"采集基线 · {inner.ProcessedItems:N0}/{inner.TotalItems:N0}" : "采集复制基线…")
                    : $"进行中 · {step2Pct:F0}% (8 线程)";
                ExecStep3State = 0; ExecStep3Percent = 0; ExecStep3Note = "等待复制完成";
                ExecStep4State = 0; ExecStep4Percent = 0; ExecStep4Note = "等待核对通过";
            }
            else if (isVerifyStage)
            {
                bool isPromoting = inner.CopyPhase == CopyPhase.Promoting;
                bool verifyDone = inner.CopyPhase == CopyPhase.Completed;
                double step3Pct = verifyDone ? 100 : (isPromoting ? 96 : Math.Clamp(inner.StagePercent, 0, 95));
                ActiveStageBadgeText = verifyDone
                    ? "阶段 3 / 4 · 核对通过"
                    : isPromoting
                        ? "阶段 3 / 4 · 目标目录就位"
                        : "阶段 3 / 4 · 完整性核对";
                ExecStep1State = 2; ExecStep1Percent = 100; ExecStep1Note = "已通过";
                ExecStep2State = 2; ExecStep2Percent = 100; ExecStep2Note = "复制完成";
                ExecStep3State = verifyDone ? 2 : 1;
                ExecStep3Percent = step3Pct;
                string modeLabel = UseContentHash ? "SHA-256" : "快速核对";
                ExecStep3Note = verifyDone
                    ? "核对通过"
                    : isPromoting
                        ? "核对通过，目标目录就位中…"
                        : (inner.TotalItems > 0
                            ? $"{modeLabel} · {inner.ProcessedItems:N0}/{inner.TotalItems:N0} ({step3Pct:F0}%)"
                            : $"{modeLabel}中…");
                ExecStep4State = 0; ExecStep4Percent = 0; ExecStep4Note = "等待核对通过";
            }
            else
            {
                bool allDone = inner.Stage == MigrationStage.AwaitingUserVerification
                    || p.ItemStatus == BatchPlanItemStatus.CompletedAwaitingVerification;
                double step4Pct = allDone ? 100 : Math.Clamp(inner.StagePercent, 20, 95);
                ActiveStageBadgeText = allDone ? "已完成 · 备份已保留" : "阶段 4 / 4 · 改名保留与建链";
                ExecStep1State = 2; ExecStep1Percent = 100; ExecStep1Note = "已通过";
                ExecStep2State = 2; ExecStep2Percent = 100; ExecStep2Note = "复制完成";
                ExecStep3State = 2; ExecStep3Percent = 100; ExecStep3Note = "核对通过";
                ExecStep4State = allDone ? 2 : 1;
                ExecStep4Percent = step4Pct;
                ExecStep4Note = allDone
                    ? "已完成（备份保留）"
                    : inner.Stage == MigrationStage.LinkCreated
                        ? "链接已建，校验可达中…"
                        : inner.Stage == MigrationStage.SourceRenamed
                            ? "备份已改名，复核并建链中…"
                            : "改名保留与建链中…";
            }
        }
        else if (p.ItemStatus == BatchPlanItemStatus.Running)
        {
            ActiveStageBadgeText = "阶段 1 / 4 · 安全复核";
            ExecStep1State = 1; ExecStep1Percent = 40; ExecStep1Note = "定向复扫与重命名快检中…";
            ExecStep2State = 0; ExecStep2Percent = 0; ExecStep2Note = "等待复核通过";
            ExecStep3State = 0; ExecStep3Percent = 0; ExecStep3Note = "等待复制完成";
            ExecStep4State = 0; ExecStep4Percent = 0; ExecStep4Note = "等待核对通过";
        }
        else if (p.ItemStatus == BatchPlanItemStatus.CompletedAwaitingVerification)
        {
            ActiveItemPercent = 100;
            ActivePercentText = "100%";
            ActiveSpeedText = "—";
            ActiveEtaText = "已完成";
            ActiveStageBadgeText = "已完成 · 备份已保留";
            ExecStep1State = 2; ExecStep1Percent = 100; ExecStep1Note = "已通过";
            ExecStep2State = 2; ExecStep2Percent = 100; ExecStep2Note = "复制完成";
            ExecStep3State = 2; ExecStep3Percent = 100; ExecStep3Note = "核对通过";
            ExecStep4State = 2; ExecStep4Percent = 100; ExecStep4Note = "已完成（备份保留）";
        }
        else if (p.ItemStatus is BatchPlanItemStatus.Failed or BatchPlanItemStatus.Cancelled)
        {
            string stopLabel = p.ItemStatus == BatchPlanItemStatus.Cancelled ? "已取消" : "已中止";
            ActiveStageBadgeText = p.ItemStatus == BatchPlanItemStatus.Cancelled ? "已安全取消" : "执行已暂停";
            ActiveSpeedText = "—";
            ActiveEtaText = "—";
            if (ExecStep4State == 1) { ExecStep4State = 3; ExecStep4Note = stopLabel; }
            else if (ExecStep3State == 1) { ExecStep3State = 3; ExecStep3Note = stopLabel; }
            else if (ExecStep2State == 1) { ExecStep2State = 3; ExecStep2Note = stopLabel; }
            else if (ExecStep1State == 1) { ExecStep1State = 3; ExecStep1Note = stopLabel; }
            else if (ExecStep3State == 2) { ExecStep4State = 3; ExecStep4Note = stopLabel; }
            else if (ExecStep2State == 2) { ExecStep3State = 3; ExecStep3Note = stopLabel; }
            else if (ExecStep1State == 2) { ExecStep2State = 3; ExecStep2Note = stopLabel; }
            else { ExecStep1State = 3; ExecStep1Note = stopLabel; }
        }
    }
}
