using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MigrationCore.Models;
using MigrationCore.Services;
using MoveWithSymlinkWPF.Helpers;
using MoveWithSymlinkWPF.Views;

namespace MoveWithSymlinkWPF.ViewModels;

public enum GlobalBackupFilter
{
    All,
    Unverified,
    VerifiedRetained,
    RestoreBackups,
    Cleaned,
    Abnormal
}

public sealed record GlobalBackupItemView(
    Guid TransactionId,
    MigrationTransactionRecord Record,
    string DisplayTitle,
    string ModeLabel,
    string StageLabel,
    string BackupStateLabel,
    string VerificationModeLabel,
    string SourcePath,
    string TargetPath,
    string BackupPathDisplay,
    string UpdatedAtDisplay,
    string LastErrorDisplay,
    bool HasLiveBackup,
    bool CanCleanBackup,
    bool CanContinuePartialCleanup,
    bool CanOpenVerifyDialog,
    bool IsProcessed,
    bool IsPartiallyDeleted,
    bool CanJumpToRestore,
    bool HasDeletionDetails,
    bool IsRecoveryRequired,
    bool IsPendingUnverified)
{
    private static readonly Brush RedBg = Freeze(254, 242, 242);
    private static readonly Brush RedBorder = Freeze(254, 202, 202);
    private static readonly Brush RedFg = Freeze(196, 43, 28);

    private static readonly Brush AmberBg = Freeze(255, 251, 235);
    private static readonly Brush AmberBorder = Freeze(253, 230, 138);
    private static readonly Brush AmberFg = Freeze(180, 83, 9);

    private static readonly Brush GreenBg = Freeze(236, 253, 245);
    private static readonly Brush GreenBorder = Freeze(167, 243, 208);
    private static readonly Brush GreenFg = Freeze(15, 123, 75);

    private static readonly Brush BlueBg = Freeze(235, 245, 255);
    private static readonly Brush BlueBorder = Freeze(191, 219, 254);
    private static readonly Brush BlueFg = Freeze(0, 120, 212);

    private static readonly Brush CardNormalBg = Freeze(255, 255, 255);
    private static readonly Brush CardProcessedBg = Freeze(248, 250, 252);
    private static readonly Brush CardNormalBorder = Freeze(226, 232, 240);
    private static readonly Brush CardProcessedBorder = Freeze(209, 250, 229);

    private static readonly Brush BackupActiveFg = Freeze(180, 83, 9);
    private static readonly Brush BackupProcessedFg = Freeze(100, 116, 139);

    private static readonly Brush StampGreenBg = FreezeArgb(214, 236, 253, 245);
    private static readonly Brush StampGreenBorder = Freeze(5, 150, 105);
    private static readonly Brush StampGreenInnerBorder = Freeze(52, 211, 153);
    private static readonly Brush StampGreenFg = Freeze(4, 120, 87);

    private static readonly Brush StampAmberBg = FreezeArgb(214, 255, 251, 235);
    private static readonly Brush StampAmberBorder = Freeze(217, 119, 6);
    private static readonly Brush StampAmberInnerBorder = Freeze(251, 191, 36);
    private static readonly Brush StampAmberFg = Freeze(180, 83, 9);

    private bool IsWarningState => IsRecoveryRequired
        || Record.Stage == MigrationStage.Failed
        || Record.BackupState is BackupState.IdentityChanged or BackupState.Missing;

    private bool IsAmberState => IsPendingUnverified
        || IsPartiallyDeleted
        || Record.BackupState == BackupState.DeleteFailed;

    public bool HasPendingCleanup => CanCleanBackup || CanContinuePartialCleanup;

    public bool CanCleanFailedCopy => MigrationTransactionStore.IsFailedCopyCleanupCandidate(Record);
    public bool HasFailedCopyCleanupDetails => Record.LastFailedCopyCleanupResult is not null;
    public bool HasVerificationDiagnostics => !string.IsNullOrWhiteSpace(Record.LastError)
        || Record.VerificationSummary?.Mismatches.Length > 0;
    public string FailedCopyPath => Record.StagingPath ?? "";
    public string FailedCopyStatus => Record.LastFailedCopyCleanupResult switch
    {
        { Status: BackupDeletionStatus.Deleted } => "失败副本已永久删除",
        { Status: BackupDeletionStatus.Recycled } => "失败副本已移入回收站",
        { CompletedAtUtc: null } => "副本清理结果未确认 · 请查看明细",
        { Status: BackupDeletionStatus.Partial } => "失败副本部分删除 · 请查看明细",
        not null => "失败副本清理未完成 · 请查看明细",
        _ => ""
    };

    public bool ShowVerifyActionButton => Record.Stage == MigrationStage.AwaitingUserVerification
        && !CanCleanFailedCopy
        && !IsProcessed
        && (!IsPartiallyDeleted || CanContinuePartialCleanup);
    public string VerifyActionButtonText => IsPartiallyDeleted ? "继续处理" : "验证与处理备份";
    public bool ShowStatusStamp => IsProcessed || IsPartiallyDeleted;
    public string StatusStampTitle => IsProcessed ? "已 处 理" : "部分处理";
    public string StatusStampSubText => Record.BackupState switch
    {
        BackupState.Recycled => "备份已移入回收站",
        BackupState.Deleted => "备份已永久删除",
        BackupState.PartiallyDeleted => CanContinuePartialCleanup ? "可点击继续处理" : "请查看处理明细",
        _ => string.Empty
    };

    public Brush BadgeBackground => IsWarningState ? RedBg
        : IsAmberState ? AmberBg
        : IsProcessed ? GreenBg
        : BlueBg;

    public Brush BadgeBorder => IsWarningState ? RedBorder
        : IsAmberState ? AmberBorder
        : IsProcessed ? GreenBorder
        : BlueBorder;

    public Brush BadgeForeground => IsWarningState ? RedFg
        : IsAmberState ? AmberFg
        : IsProcessed ? GreenFg
        : BlueFg;

    public Brush CardBackground => IsProcessed ? CardProcessedBg : CardNormalBg;
    public Brush CardBorderBrush => IsProcessed ? CardProcessedBorder : CardNormalBorder;
    public Brush BackupPathForeground => IsProcessed ? BackupProcessedFg : BackupActiveFg;

    public Brush StampBackground => IsProcessed ? StampGreenBg : StampAmberBg;
    public Brush StampOuterBorderBrush => IsProcessed ? StampGreenBorder : StampAmberBorder;
    public Brush StampInnerBorderBrush => IsProcessed ? StampGreenInnerBorder : StampAmberInnerBorder;
    public Brush StampForeground => IsProcessed ? StampGreenFg : StampAmberFg;

    private static Brush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Brush FreezeArgb(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// 全局备份管理中心 ViewModel（对齐 docs/untitled.pen Artboard 05）：
/// 统一收口手动、一键、磁盘扫描与还原的全部持久化事务与中断待恢复项。
/// </summary>
public partial class GlobalBackupViewModel : ObservableObject
{
    private List<GlobalBackupItemView> _allItems = [];

    public ObservableCollection<GlobalBackupItemView> RecoveryItems { get; } = [];
    public ObservableCollection<GlobalBackupItemView> FilteredItems { get; } = [];

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _hasRecoveryItems;
    [ObservableProperty] private bool _hasUnverifiedBanner;
    [ObservableProperty] private bool _hasCleanupItems;
    [ObservableProperty] private string _unverifiedBannerTitle = string.Empty;
    [ObservableProperty] private string _summaryText = "正在加载全模式事务与备份记录…";

    [ObservableProperty] private string _tabAllText = "全部";
    [ObservableProperty] private string _tabUnverifiedText = "待验证 (0)";
    [ObservableProperty] private string _tabVerifiedText = "已验证可清理 (0)";
    [ObservableProperty] private string _tabRestoreText = "还原副本 (0)";
    [ObservableProperty] private string _tabCleanedText = "历史已处理 (0)";
    [ObservableProperty] private string _tabAbnormalText = "异常 (0)";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterAllTag))]
    [NotifyPropertyChangedFor(nameof(FilterUnverifiedTag))]
    [NotifyPropertyChangedFor(nameof(FilterVerifiedTag))]
    [NotifyPropertyChangedFor(nameof(FilterRestoreTag))]
    [NotifyPropertyChangedFor(nameof(FilterCleanedTag))]
    [NotifyPropertyChangedFor(nameof(FilterAbnormalTag))]
    private GlobalBackupFilter _activeFilter = GlobalBackupFilter.All;

    public string FilterAllTag => ActiveFilter == GlobalBackupFilter.All ? "Active" : string.Empty;
    public string FilterUnverifiedTag => ActiveFilter == GlobalBackupFilter.Unverified ? "Active" : string.Empty;
    public string FilterVerifiedTag => ActiveFilter == GlobalBackupFilter.VerifiedRetained ? "Active" : string.Empty;
    public string FilterRestoreTag => ActiveFilter == GlobalBackupFilter.RestoreBackups ? "Active" : string.Empty;
    public string FilterCleanedTag => ActiveFilter == GlobalBackupFilter.Cleaned ? "Active" : string.Empty;
    public string FilterAbnormalTag => ActiveFilter == GlobalBackupFilter.Abnormal ? "Active" : string.Empty;

    public GlobalBackupViewModel()
    {
        _ = RefreshAsync();
    }

    partial void OnActiveFilterChanged(GlobalBackupFilter value) => ApplyFilter();

    [RelayCommand]
    private void SetFilter(string? filterName)
    {
        if (Enum.TryParse<GlobalBackupFilter>(filterName, out var parsed))
        {
            ActiveFilter = parsed;
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsLoading) return;
        IsLoading = true;
        try
        {
            var records = await new MigrationTransactionStore().ReadAllAsync();
            var distinctRecords = records.DistinctBy(r => r.TransactionId).ToArray();
            var pendingIds = await Task.Run(() => UnverifiedExitConfirmation.SelectPendingUnverified(distinctRecords)
                .Select(r => r.TransactionId).ToHashSet());
            var ordered = await Task.Run(() => distinctRecords
                .OrderByDescending(r => r.UpdatedAtUtc)
                .Select(r => MapRecord(r, distinctRecords, pendingIds.Contains(r.TransactionId)))
                .ToList());

            _allItems = ordered;
            RecoveryItems.Clear();
            foreach (var rec in ordered.Where(i => i.IsRecoveryRequired))
            {
                RecoveryItems.Add(rec);
            }
            HasRecoveryItems = RecoveryItems.Count > 0;

            int unverified = pendingIds.Count;
            int verifiedRetained = ordered.Count(i => i.HasPendingCleanup);
            int restoreCount = ordered.Count(i => i.Record.Mode == MigrationMode.Restore);
            int cleanedCount = ordered.Count(i => i.IsProcessed);
            int abnormalCount = ordered.Count(IsAbnormal);

            HasUnverifiedBanner = unverified > 0;
            HasCleanupItems = verifiedRetained > 0;
            UnverifiedBannerTitle = $"当前有 {unverified} 份待验证原始备份仍在源盘保留";
            TabAllText = $"全部 ({ordered.Count})";
            TabUnverifiedText = $"待验证 ({unverified})";
            TabVerifiedText = $"已验证可清理 ({verifiedRetained})";
            TabRestoreText = $"还原副本 ({restoreCount})";
            TabCleanedText = $"历史已处理 ({cleanedCount})";
            TabAbnormalText = $"异常 ({abnormalCount})";

            SummaryText = "统一管理手动模式、一键迁移、磁盘扫描与还原产生的全部备份；验证软件正常后再手动删除释放空间。";

            ApplyFilter();

            if (Application.Current?.MainWindow?.DataContext is MainViewModel main)
            {
                await main.RefreshGlobalStatusAsync();
            }
        }
        catch (Exception ex)
        {
            SummaryText = $"读取全局事务库失败：{ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private async Task VerifyAndManageBackupAsync(GlobalBackupItemView? item)
    {
        if (item is null || !item.CanOpenVerifyDialog) return;
        if (OperationExecutionGate.Shared.IsBusy)
        {
            CustomMessageBox.ShowWarning("当前有其他迁移或备份操作正在运行，请等待完成后再管理备份。", "操作互斥");
            return;
        }

        using var lease = OperationExecutionGate.Shared.TryAcquire("BackupVerification", $"验证并管理备份：{item.SourcePath}", [item.SourcePath, item.TargetPath]);
        if (lease is null) return;

        try
        {
            await MigrationVerificationWindow.ShowForTransactionAsync(item.TransactionId);
        }
        catch (Exception ex)
        {
            CustomMessageBox.ShowWarning($"无法打开验证与备份管理窗口：{ex.Message}", "提示");
        }
        finally
        {
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private async Task CleanFailedCopyAsync(GlobalBackupItemView? item)
    {
        if (item is null || !item.CanCleanFailedCopy) return;
        if (!CustomMessageBox.ShowQuestion(
            $"将永久删除此次任务的失败副本（不经过回收站，不可恢复）：\n\n{item.FailedCopyPath}\n\n原目录和原始备份会保留。副本清理后，仍可重新发起迁移。",
            "永久删除失败副本", "永久删除", "保留副本")) return;
        try
        {
            IsLoading = true;
            BackupDeletionResult result = await Task.Run(() => new MigrationTransactionStore()
                .DeleteFailedCopyPermanentlyAsync(item.TransactionId, item.Record.Revision));
            if (result.Status == BackupDeletionStatus.Deleted)
                CustomMessageBox.ShowSuccess("失败副本已永久删除，原目录已保留。", "清理完成");
            else
                BackupDeletionDetailsWindow.ShowDetails(item.SourcePath, item.FailedCopyPath, result);
        }
        catch (Exception ex)
        {
            CustomMessageBox.ShowWarning($"失败副本未能完成清理：{ex.Message}", "清理失败副本");
        }
        finally
        {
            IsLoading = false;
            await RefreshAsync();
        }
    }

    [RelayCommand]
    private void ViewFailedCopyCleanupDetails(GlobalBackupItemView? item)
    {
        if (item?.Record.LastFailedCopyCleanupResult is not { } result) return;
        BackupDeletionDetailsWindow.ShowDetails(item.SourcePath, item.FailedCopyPath, result);
    }

    [RelayCommand]
    private void ViewVerificationDiagnostics(GlobalBackupItemView? item)
    {
        if (item is null) return;
        var window = new VerificationDiagnosticsWindow(item.Record) { Owner = System.Windows.Application.Current.MainWindow };
        window.ShowDialog();
    }

    [RelayCommand]
    private void ViewDeletionDetails(GlobalBackupItemView? item)
    {
        if (item?.Record.LastDeletionResult is not { } result) return;
        BackupDeletionDetailsWindow.ShowDetails(item.SourcePath, item.Record.BackupPath, result);
    }

    [RelayCommand]
    private void JumpToRestore(GlobalBackupItemView? item)
    {
        if (item is null || !item.CanJumpToRestore) return;
        if (Application.Current?.MainWindow?.DataContext is MainViewModel main)
        {
            main.OpenRestoreInManualMode(item.SourcePath);
        }
    }

    [RelayCommand]
    private void OpenPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            CustomMessageBox.ShowInformation("该路径当前不存在于磁盘。", "提示");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private void ApplyFilter()
    {
        FilteredItems.Clear();
        IEnumerable<GlobalBackupItemView> query = ActiveFilter switch
        {
            GlobalBackupFilter.Unverified => _allItems.Where(i => i.IsPendingUnverified),
            GlobalBackupFilter.VerifiedRetained => _allItems.Where(i => i.HasPendingCleanup),
            GlobalBackupFilter.RestoreBackups => _allItems.Where(i => i.Record.Mode == MigrationMode.Restore),
            GlobalBackupFilter.Cleaned => _allItems.Where(i => i.IsProcessed),
            GlobalBackupFilter.Abnormal => _allItems.Where(IsAbnormal),
            _ => _allItems
        };

        foreach (var item in query)
        {
            FilteredItems.Add(item);
        }
    }

    private static bool IsAbnormal(GlobalBackupItemView i) =>
        i.IsRecoveryRequired
        || i.Record.Stage == MigrationStage.Failed
        || i.Record.BackupState is BackupState.Missing or BackupState.IdentityChanged or BackupState.DeleteFailed or BackupState.PartiallyDeleted;

    public static GlobalBackupItemView MapRecord(
        MigrationTransactionRecord r,
        MigrationTransactionRecord[] allRecords,
        bool isPendingUnverified,
        Func<string, bool>? directoryExists = null,
        Func<string, bool>? isSymbolicLink = null)
    {
        Func<string, bool> exists = directoryExists ?? Directory.Exists;
        Func<string, bool> isSymlink = isSymbolicLink ?? SymbolicLinkHelper.IsSymbolicLink;

        MigrationTransactionRecord? supersedingRestore = BackupManagementService.FindSupersedingRestore(r, allRecords);
        bool supersededByRestore = supersedingRestore is not null;
        bool effectivelyVerified = BackupManagementService.IsEffectiveUserVerified(r, supersedingRestore);
        bool isProcessed = r.BackupState is BackupState.Deleted or BackupState.Recycled;
        bool isPartiallyDeleted = r.BackupState == BackupState.PartiallyDeleted;

        bool liveBackup = r.BackupPath is not null
            && !isProcessed
            && exists(r.BackupPath);

        bool canCleanBackup = r.Stage == MigrationStage.AwaitingUserVerification
            && !r.BackupDeletionInProgress
            && effectivelyVerified
            && liveBackup
            && r.BackupIdentity is not null
            && r.BackupManifestDigest is not null
            && (r.BackupState is BackupState.UserVerified or BackupState.DeleteRequested or BackupState.DeleteFailed
                || (supersededByRestore && r.BackupState == BackupState.RetainedUnverified));

        bool canContinuePartialCleanup = r.Stage == MigrationStage.AwaitingUserVerification
            && !r.BackupDeletionInProgress
            && effectivelyVerified
            && liveBackup
            && r.BackupIdentity is not null
            && isPartiallyDeleted;

        bool canAcknowledge = r.Stage == MigrationStage.AwaitingUserVerification
            && !r.BackupDeletionInProgress
            && !effectivelyVerified
            && r.VerificationSummary?.IsMatch == true;

        bool canOpenVerifyDialog = (!isProcessed && !isPartiallyDeleted && (canAcknowledge || canCleanBackup))
            || canContinuePartialCleanup;

        bool canRestore = r.Mode == MigrationMode.Migrate
            && !supersededByRestore
            && r.Stage == MigrationStage.AwaitingUserVerification
            && isSymlink(r.SourcePath);

        string leaf = Path.GetFileName(r.SourcePath.TrimEnd('\\'));
        string parent = Path.GetFileName(Path.GetDirectoryName(r.SourcePath.TrimEnd('\\')) ?? string.Empty);
        string title = string.IsNullOrWhiteSpace(parent) ? (string.IsNullOrWhiteSpace(leaf) ? r.SourcePath : leaf) : $"{parent} / {leaf}";

        string modeLabel = r.Mode switch
        {
            MigrationMode.Restore => "还原",
            MigrationMode.Repair => "修复",
            _ => supersededByRestore ? "已还原" : "迁移"
        };

        string stageLabel = r.Stage switch
        {
            MigrationStage.AwaitingUserVerification when isProcessed => "已处理",
            MigrationStage.AwaitingUserVerification when isPartiallyDeleted => "备份部分删除 · 待核对",
            MigrationStage.AwaitingUserVerification when r.BackupState == BackupState.Missing => "备份缺失",
            MigrationStage.AwaitingUserVerification when r.BackupState == BackupState.IdentityChanged => "备份身份异常",
            MigrationStage.AwaitingUserVerification when r.BackupState == BackupState.DeleteFailed =>
                effectivelyVerified ? "备份删除失败 · 可重试" : "备份删除失败 · 待重验",
            MigrationStage.AwaitingUserVerification when supersededByRestore =>
                effectivelyVerified ? "已还原 · 可清理" : "已还原 · 待验证",
            MigrationStage.AwaitingUserVerification => r.UserVerifiedAtUtc is null ? "待用户验证" : "用户已验证",
            MigrationStage.RecoveryRequired => "中断待恢复 (RecoveryRequired)",
            MigrationStage.Failed => "执行失败",
            MigrationStage.Cancelled => "已取消",
            _ => r.Stage.ToString()
        };

        string backupLabel = r.BackupPath is null ? "无备份" : r.BackupState switch
        {
            BackupState.RetainedUnverified => liveBackup
                ? (supersededByRestore && effectivelyVerified ? "旧备份可清理" : "源盘备份保留")
                : "备份记录缺失/已移走",
            BackupState.UserVerified => liveBackup ? "已验证·备份可清理" : "备份记录缺失",
            BackupState.DeleteRequested => "备份待确认处理",
            BackupState.Recycled => "备份已移入回收站",
            BackupState.Deleted => "备份已永久删除",
            BackupState.PartiallyDeleted => "备份部分删除",
            BackupState.DeleteFailed => "备份删除失败（已保留）",
            _ => r.BackupState.ToString()
        };

        string verificationName = r.VerificationMode == VerificationMode.ContentHash ? "SHA-256 核对" : "快速核对";
        string verLabel = verificationName + (r.VerificationSummary is null ? "未完成"
            : r.VerificationSummary.IsMatch ? "通过" : "未通过");

        return new GlobalBackupItemView(
            TransactionId: r.TransactionId,
            Record: r,
            DisplayTitle: title,
            ModeLabel: modeLabel,
            StageLabel: stageLabel,
            BackupStateLabel: backupLabel,
            VerificationModeLabel: verLabel,
            SourcePath: r.SourcePath,
            TargetPath: r.TargetPath,
            BackupPathDisplay: r.BackupPath ?? "（无备份路径）",
            UpdatedAtDisplay: r.UpdatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
            LastErrorDisplay: r.LastError ?? string.Empty,
            HasLiveBackup: liveBackup,
            CanCleanBackup: canCleanBackup,
            CanContinuePartialCleanup: canContinuePartialCleanup,
            CanOpenVerifyDialog: canOpenVerifyDialog,
            IsProcessed: isProcessed,
            IsPartiallyDeleted: isPartiallyDeleted,
            CanJumpToRestore: canRestore,
            HasDeletionDetails: r.LastDeletionResult is not null,
            IsRecoveryRequired: r.Stage == MigrationStage.RecoveryRequired,
            IsPendingUnverified: isPendingUnverified);
    }
}
