using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MigrationCore.Models;
using MigrationCore.Services;
using MoveWithSymlinkWPF.Helpers;

namespace MoveWithSymlinkWPF.ViewModels;

public partial class MigrationVerificationViewModel(Guid transactionId) : ObservableObject
{
    private readonly MigrationTransactionStore _store = new();
    private readonly QuickMigrateTask _displayTask = new();
    private CancellationTokenSource? _statsCts;
    private int _statsGeneration;
    private bool _hasLiveBackup;
    public MigrationTransactionRecord? Record { get; private set; }
    public MigrationTransactionRecord? SupersedingRestore { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmVerificationCommand))]
    private bool _isBusy;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmVerificationCommand))]
    private bool _acknowledged;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBusyStatus))]
    private string _busyStatusText = "";
    public bool HasBusyStatus => IsBusy && !string.IsNullOrWhiteSpace(BusyStatusText);
    [ObservableProperty] private string _currentPathStatus = "正在读取实际路径状态……";
    [ObservableProperty] private string _pathHealthShortText = "正在检查…";
    [ObservableProperty] private bool _isPathHealthOk = true;
    [ObservableProperty] private string _targetProperties = "正在统计当前目标目录……";
    [ObservableProperty] private string _targetStatsShortText = "正在统计…";
    [ObservableProperty] private bool _isTargetStatsOk = true;
    [ObservableProperty] private string _deletionResultText = "尚未处理备份；选择方式本身不会删除，仍需点击「处理备份」并在确认窗中确认。";
    [ObservableProperty] private bool _hasDeletionFeedback;
    [ObservableProperty] private string _deletionFeedbackShortText = "";
    [ObservableProperty] private int _backupModeIndex = 1;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public string Name => Record is null ? "迁移验证" : Path.GetFileName(Path.TrimEndingDirectorySeparator(Record.SourcePath));
    public string SourcePath => Record?.SourcePath ?? "";
    public string TargetPath => Record?.TargetPath ?? "";
    public string BackupPath => Record?.BackupPath ?? "未记录原始备份";
    public string TransactionIdText => Record?.TransactionId.ToString() ?? "";
    public bool IsSupersededByRestore => SupersedingRestore is not null;
    private bool IsEffectivelyVerified => Record is not null
        && BackupManagementService.IsEffectiveUserVerified(Record, SupersedingRestore);
    private DateTimeOffset? EffectiveVerifiedAtUtc => Record?.UserVerifiedAtUtc ?? SupersedingRestore?.UserVerifiedAtUtc;

    public string OperationBadgeText => Record is null ? "加载中" : Record.Mode switch
    {
        MigrationMode.Migrate => IsSupersededByRestore ? "已还原（旧迁移）" : "迁移",
        MigrationMode.Restore => "还原",
        MigrationMode.Repair => "修复",
        _ => "未知"
    };
    public bool IsUserVerified => Record is { Stage: MigrationStage.AwaitingUserVerification, BackupDeletionInProgress: false } && IsEffectivelyVerified;
    public bool IsVerificationError => Record is not null && (Record.BackupDeletionInProgress || Record.Stage != MigrationStage.AwaitingUserVerification || Record.LastError is not null);
    public bool IsBackupProcessed => Record is { BackupState: BackupState.Recycled or BackupState.Deleted };
    public bool IsVerificationCompleted => EvaluateCompletedStamp(Record, SupersedingRestore).IsCompleted;
    public string CompletedStampSubText => EvaluateCompletedStamp(Record, SupersedingRestore).SubText;

    public static (bool IsCompleted, string SubText) EvaluateCompletedStamp(
        MigrationTransactionRecord? record,
        MigrationTransactionRecord? supersedingRestore)
    {
        if (record is null) return (false, string.Empty);
        bool isUserVerified = record is { Stage: MigrationStage.AwaitingUserVerification, BackupDeletionInProgress: false }
            && BackupManagementService.IsEffectiveUserVerified(record, supersedingRestore);
        bool hasError = record.BackupDeletionInProgress
            || record.Stage != MigrationStage.AwaitingUserVerification
            || record.LastError is not null;
        bool isBackupProcessed = record.BackupState is BackupState.Recycled or BackupState.Deleted;
        bool isCompleted = isUserVerified && !hasError && (isBackupProcessed || record.BackupPath is null);
        if (!isCompleted) return (false, string.Empty);

        string subText = record.BackupState switch
        {
            BackupState.Recycled => "备份已移入回收站",
            BackupState.Deleted => "备份已永久删除",
            _ => "已确认验证"
        };
        return (true, subText);
    }
    public string VerificationStatusBadge => Record is null ? "加载中"
        : Record.BackupDeletionInProgress ? "备份处理中"
        : Record.Stage != MigrationStage.AwaitingUserVerification ? $"待恢复：{Record.Stage}"
        : !IsEffectivelyVerified ? "待用户验证"
        : IsSupersededByRestore && Record.UserVerifiedAtUtc is null ? "已随还原验证" : "用户已验证";
    public string BackupStatusBadge => Record is null ? "读取中" : _displayTask.BackupState switch
    {
        BackupState.RetainedUnverified => IsSupersededByRestore && IsEffectivelyVerified ? "旧备份可清理" : "备份保留",
        BackupState.UserVerified => "备份保留",
        BackupState.DeleteRequested => "备份待确认处理",
        BackupState.Recycled => "备份已移入回收站",
        BackupState.Deleted => "备份已永久删除",
        BackupState.PartiallyDeleted => "备份部分删除",
        BackupState.Missing => "备份缺失",
        BackupState.IdentityChanged => "备份身份已变化",
        BackupState.DeleteFailed => "备份处理未完成",
        _ => Record.BackupPath is null ? "无原始备份" : "候选备份"
    };
    public bool IsProgramCheckPassed => Record?.VerificationSummary?.IsMatch == true;
    public string ProgramCheckShortText => Record?.VerificationSummary is not { } summary
        ? "无核对记录"
        : $"{(summary.Mode == VerificationMode.Basic ? "基础项" : "SHA-256")} · {(summary.IsMatch ? "通过" : $"未通过（{summary.Mismatches.Length} 项）")}";
    public string VerifiedTimeShortText => Record is null ? "加载中"
        : EffectiveVerifiedAtUtc is { } time
            ? (IsSupersededByRestore && Record.UserVerifiedAtUtc is null ? $"已随还原确认" : time.ToLocalTime().ToString("yyyy-MM-dd HH:mm"))
            : "尚未确认";
    public string ModeText => Record is null ? "正在加载" : $"操作：{Record.Mode switch { MigrationMode.Migrate => IsSupersededByRestore ? "迁移（已被后续还原替代）" : "迁移", MigrationMode.Restore => "还原", MigrationMode.Repair => "修复", _ => "未知操作" }}\n事务编号：{Record.TransactionId}";
    public string VerificationStatus => Record is null ? "尚未加载事务" :
        $"{_displayTask.TransactionStatusText}\n{_displayTask.BackupStatusText}"
        + (IsSupersededByRestore ? "\n状态说明：该迁移已被后续还原事务替代，原路径已恢复为实目录，可直接处理此旧源盘备份。" : "")
        + (IsPartiallyDeleted ? "\n继续处理说明：上次备份删除在中途中断，系统已核验剩余对象范围；可直接选择处理方式并点击「继续处理备份」清理剩余文件。" : "")
        + (Record.LastError is null ? "" : $"\n记录错误：{Record.LastError}");
    public string VerificationSummaryText => Record?.VerificationSummary is not { } summary
        ? "没有已保存的核对结果，不能据此判断一致。"
        : $"程序核对：{summary.Description}\n结果：{(summary.IsMatch ? "通过（不代表所属软件可正常使用）" : "未通过")}"
          + (summary.Mismatches.Length == 0 ? "" : "\n" + string.Join(Environment.NewLine, summary.Mismatches));
    public string VerificationSummaryTooltip => VerificationSummaryText
        + "\n\n程序核对与实际使用验证是两个步骤；完整内容哈希也不能替代所属软件的实际使用验证。";
    public string RecordTimes => Record is null ? "" : $"记录更新时间：{FormatTime(Record.UpdatedAtUtc)}\n用户确认时间：{(EffectiveVerifiedAtUtc is { } time ? FormatTime(time) : "未确认")}";
    public string RecordMetaTooltip => Record is null ? "正在加载事务记录" : $"{ModeText}\n{VerificationStatus}\n{RecordTimes}";
    public bool CanAcknowledge => !IsBusy && !IsEffectivelyVerified && Record is {
        Stage: MigrationStage.AwaitingUserVerification, BackupDeletionInProgress: false, VerificationSummary.IsMatch: true };
    public bool IsPartiallyDeleted => Record?.BackupState == BackupState.PartiallyDeleted;
    public string ManageBackupButtonText => IsPartiallyDeleted ? "继续处理备份" : "处理备份";
    public bool CanManageBackup => !IsBusy && BackupModeIndex is 1 or 2 && IsEffectivelyVerified && Record is {
        Stage: MigrationStage.AwaitingUserVerification, BackupPath: not null,
        BackupIdentity: not null, BackupDeletionInProgress: false }
        && ((Record.BackupManifestDigest is not null
                && (Record.BackupState is BackupState.UserVerified or BackupState.DeleteRequested or BackupState.DeleteFailed
                    || (IsSupersededByRestore && Record.BackupState == BackupState.RetainedUnverified)))
            || (IsPartiallyDeleted && _hasLiveBackup));
    public bool IsRestoreMode => Record?.Mode == MigrationMode.Restore;
    public bool IsRestoreTargetBackup => Record is not null && BackupManagementService.IsRestoreTargetBackup(Record);
    public string DialogTitle => Record?.Mode switch
    {
        MigrationMode.Restore => "还原后的实际使用验证",
        MigrationMode.Repair => "修复后的实际使用验证",
        _ => "迁移后的实际使用验证"
    };
    public string AcknowledgeCheckboxText => Record?.Mode switch
    {
        MigrationMode.Restore => "我已使用所属软件或打开实际文件验证，确认还原后可正常使用",
        MigrationMode.Repair => "我已使用所属软件或打开实际文件验证，确认修复后可正常使用",
        _ => "我已使用所属软件或打开实际文件验证，确认迁移后可正常使用"
    };
    public string BackupSectionTitle => IsRestoreMode
        ? "2. 还原备份处理"
        : IsSupersededByRestore
            ? "2. 历史迁移备份处理"
            : "2. 原始备份处理";
    public string ActiveDataMetricCaption => (IsRestoreMode || IsSupersededByRestore) ? "已还原目录（当前） ⓘ" : "目标目录（当前） ⓘ";
    public string ActiveDataDetailTitle => (IsRestoreMode || IsSupersededByRestore) ? "当前已还原目录属性与统计（非已保存核对）" : "当前目标目录属性与统计（非已保存核对）";
    public string TargetPathLabel => (IsRestoreTargetBackup || IsSupersededByRestore) ? "原目标位置" : "目标路径";
    public string TargetPathTooltip => (IsRestoreTargetBackup || IsSupersededByRestore)
        ? "原目标位置：还原前的数据目录，现已转为还原备份"
        : "目标路径：迁移后的实际数据目录";
    public string BackupPathLabel => IsRestoreMode ? "还原备份" : IsSupersededByRestore ? "历史迁移备份" : "原始备份";
    public string BackupPathTooltip => IsRestoreMode
        ? "还原前目标目录备份：验证原路径可正常使用后再按需处理"
        : IsSupersededByRestore
            ? "已被后续还原替代的历史源盘备份：确认当前已还原目录可正常使用后可直接清理释放空间"
            : "原始备份路径：迁移前的原目录备份（查看它不代表迁移已验证）";
    public bool IsStep1Active => CanAcknowledge;
    public bool NeedsCheckboxAttention => CanAcknowledge && !Acknowledged;
    public bool NeedsConfirmButtonAttention => CanAcknowledge && Acknowledged;
    public bool IsStep2Locked => !IsUserVerified && !IsVerificationError && Record is { BackupPath: not null };
    public bool IsStep2Active => !IsBusy && IsUserVerified && !IsVerificationError && !IsVerificationCompleted
        && Record is { BackupPath: not null, BackupIdentity: not null }
        && ((Record.BackupManifestDigest is not null
                && (Record.BackupState is BackupState.UserVerified or BackupState.DeleteRequested or BackupState.DeleteFailed
                    || (IsSupersededByRestore && Record.BackupState == BackupState.RetainedUnverified)))
            || (IsPartiallyDeleted && _hasLiveBackup));
    public bool IsClosePrimary => IsVerificationCompleted || IsVerificationError || Record is null
        || (IsUserVerified && (!IsStep2Active || BackupModeIndex == 0));

    public bool CanOpenPaths => !IsBusy && Record is not null;
    public bool CanOpenTargetPath => CanOpenPaths && (!(IsRestoreTargetBackup || IsSupersededByRestore) || Directory.Exists(TargetPath));
    public bool CanOpenBackupPath => CanOpenPaths && Record is { BackupPath: not null }
        && Record.BackupState is not (BackupState.Deleted or BackupState.Recycled or BackupState.Missing);
    partial void OnAcknowledgedChanged(bool value)
    {
        OnPropertyChanged(nameof(NeedsCheckboxAttention));
        OnPropertyChanged(nameof(NeedsConfirmButtonAttention));
    }
    partial void OnIsBusyChanged(bool value)
    {
        if (!value) BusyStatusText = "";
        OnPropertyChanged(nameof(HasBusyStatus));
        NotifyAvailability();
    }
    partial void OnBackupModeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(CanManageBackup));
        OnPropertyChanged(nameof(IsClosePrimary));
    }

    private void NotifyAvailability()
    {
        OnPropertyChanged(nameof(CanAcknowledge));
        OnPropertyChanged(nameof(CanManageBackup));
        OnPropertyChanged(nameof(IsStep1Active));
        OnPropertyChanged(nameof(NeedsCheckboxAttention));
        OnPropertyChanged(nameof(NeedsConfirmButtonAttention));
        OnPropertyChanged(nameof(IsStep2Locked));
        OnPropertyChanged(nameof(IsStep2Active));
        OnPropertyChanged(nameof(IsClosePrimary));
        OnPropertyChanged(nameof(CanOpenPaths));
        OnPropertyChanged(nameof(CanOpenTargetPath));
        OnPropertyChanged(nameof(CanOpenBackupPath));
    }

    public async Task ReloadRecordAsync()
    {
        var loaded = await Task.Run(async () =>
        {
            MigrationTransactionRecord rec = await _store.LoadAsync(transactionId).ConfigureAwait(false)
                ?? throw new IOException("迁移事务记录不存在；不能确认验证或处理备份。");
            MigrationTransactionRecord[] all = await _store.ReadAllAsync().ConfigureAwait(false);
            MigrationTransactionRecord? superseding = BackupManagementService.FindSupersedingRestore(rec, all);
            bool hasLiveBackup = rec.BackupPath is not null
                && rec.BackupState is not (BackupState.Deleted or BackupState.Recycled)
                && Directory.Exists(rec.BackupPath);
            return (Record: rec, Superseding: superseding, HasLiveBackup: hasLiveBackup);
        });
        Record = loaded.Record;
        SupersedingRestore = loaded.Superseding;
        _hasLiveBackup = loaded.HasLiveBackup;
        _displayTask.Transaction = Record;
        _displayTask.BackupPath = Record.BackupPath;
        if (IsEffectivelyVerified) Acknowledged = true;
        foreach (string property in new[]
        {
            nameof(Name), nameof(SourcePath), nameof(TargetPath), nameof(BackupPath), nameof(TransactionIdText),
            nameof(OperationBadgeText), nameof(IsSupersededByRestore), nameof(IsPartiallyDeleted), nameof(ManageBackupButtonText),
            nameof(IsUserVerified), nameof(IsVerificationError),
            nameof(IsBackupProcessed), nameof(IsVerificationCompleted), nameof(CompletedStampSubText),
            nameof(IsRestoreMode), nameof(IsRestoreTargetBackup), nameof(DialogTitle),
            nameof(AcknowledgeCheckboxText), nameof(BackupSectionTitle), nameof(ActiveDataMetricCaption),
            nameof(ActiveDataDetailTitle), nameof(TargetPathLabel), nameof(TargetPathTooltip),
            nameof(BackupPathLabel), nameof(BackupPathTooltip),
            nameof(VerificationStatusBadge), nameof(BackupStatusBadge), nameof(IsProgramCheckPassed),
            nameof(ProgramCheckShortText), nameof(VerifiedTimeShortText), nameof(ModeText),
            nameof(VerificationStatus), nameof(VerificationSummaryText), nameof(VerificationSummaryTooltip),
            nameof(RecordTimes), nameof(RecordMetaTooltip)
        })
            OnPropertyChanged(property);
        ConfirmVerificationCommand.NotifyCanExecuteChanged();
        NotifyAvailability();
        if (Record.LastDeletionResult is { } result) ShowDeletionResult(result);
    }

    public async Task LoadAsync()
    {
        IsBusy = true;
        ErrorText = "";
        string? activeDataPath = null;
        bool inspectAsRestored = false;
        try
        {
            await ReloadRecordAsync();
            var record = Record!;
            var superseding = SupersedingRestore;
            inspectAsRestored = record.Mode == MigrationMode.Restore || superseding is not null;
            activeDataPath = inspectAsRestored ? record.SourcePath : record.TargetPath;

            // 先秒级完成路径与符号链接身份检查并立即解锁界面操作（遵循 UI 零阻塞分层加载约定）
            var pathResult = await Task.Run(() => InspectPaths(record, superseding));
            CurrentPathStatus = pathResult.Detail;
            PathHealthShortText = pathResult.Summary;
            IsPathHealthOk = pathResult.IsHealthy;
        }
        catch (Exception ex) { ErrorText = "读取迁移信息失败：" + ex.Message; }
        finally { IsBusy = false; }

        if (!string.IsNullOrWhiteSpace(activeDataPath))
        {
            StartBackgroundTargetStats(activeDataPath, inspectAsRestored);
        }
    }

    public void CancelBackgroundStats()
    {
        Interlocked.Increment(ref _statsGeneration);
        var previous = Interlocked.Exchange(ref _statsCts, null);
        if (previous is not null)
        {
            try { previous.Cancel(); }
            catch { }
            finally { previous.Dispose(); }
        }
    }

    private void StartBackgroundTargetStats(string activeDataPath, bool isRestoreMode)
    {
        CancelBackgroundStats();
        int generation = Interlocked.Increment(ref _statsGeneration);
        var cts = new CancellationTokenSource();
        _statsCts = cts;
        TargetProperties = isRestoreMode ? "正在统计当前已还原目录……" : "正在统计当前目标目录……";
        TargetStatsShortText = "正在统计…";
        IsTargetStatsOk = true;

        _ = LoadTargetStatsInBackgroundAsync(activeDataPath, isRestoreMode, generation, cts.Token);
    }

    private async Task LoadTargetStatsInBackgroundAsync(string activeDataPath, bool isRestoreMode, int generation, CancellationToken ct)
    {
        (string Detail, string Summary, bool IsHealthy) result;
        try
        {
            result = await Task.Run(() => InspectTarget(activeDataPath, isRestoreMode, ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            result = ($"目录统计读取失败：{ex.Message}", "统计读取失败", false);
        }

        if (generation != Volatile.Read(ref _statsGeneration)) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (generation != Volatile.Read(ref _statsGeneration)) return;
            TargetProperties = result.Detail;
            TargetStatsShortText = result.Summary;
            IsTargetStatsOk = result.IsHealthy;
        });
    }

    private bool CanConfirmVerification() => CanAcknowledge && Acknowledged;

    [RelayCommand(CanExecute = nameof(CanConfirmVerification))]
    private async Task ConfirmVerificationAsync()
    {
        IsBusy = true;
        ErrorText = "";
        try
        {
            await ReloadRecordAsync();
            if (Record!.UserVerifiedAtUtc is not null) return;
            if (Record.Stage != MigrationStage.AwaitingUserVerification)
                throw new IOException("当前事务不处于等待用户验证阶段，不能确认。");
            await Task.Run(() => new BackupManagementService().MarkUserVerifiedAsync(transactionId));
            await ReloadRecordAsync();
        }
        catch (Exception ex) { ErrorText = "确认验证失败：" + ex.Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void OpenPath(string? kind)
    {
        if (!CanOpenPaths) return;
        ErrorText = "";
        try
        {
            string path = kind switch { "source" => SourcePath, "target" => TargetPath, "backup" => Record?.BackupPath ?? throw new IOException("未记录原始备份路径。"), _ => throw new IOException("未知路径类型。") };
            MigrationRuntime.AssertDataPath(path, allowLink: kind == "source");
            _ = new PathIdentityService().ReadDirectory(path, followLink: true);
            if (!ExplorerHelper.TryOpenInExplorer(path, out string? error))
            {
                ErrorText = "打开目录失败：" + (error ?? "无法启动资源管理器。");
            }
        }
        catch (Exception ex) { ErrorText = "打开目录失败：" + ex.Message; }
    }

    private const int MaxInlinePreviewItems = 50;

    public BackupDeletionResult? CurrentDeletionResult { get; private set; }
    public bool HasDeletionResultItems => CurrentDeletionResult is not null;

    public void ShowDeletionCancelled()
    {
        CurrentDeletionResult = null;
        OnPropertyChanged(nameof(HasDeletionResultItems));
        DeletionResultText = "已取消处理备份，未执行删除；已记录的确认及备份保持原状。";
        DeletionFeedbackShortText = "已取消处理备份，原备份保持原状。";
        HasDeletionFeedback = true;
    }

    public void ShowDeletionResult(BackupDeletionResult result)
    {
        CurrentDeletionResult = result;
        OnPropertyChanged(nameof(HasDeletionResultItems));

        var text = new StringBuilder($"实际处理结果：{result.Status}；完成时间：{(result.CompletedAtUtc is { } time ? FormatTime(time) : "未完成")}\n");
        if (result.Error is not null) text.AppendLine("错误：" + result.Error);
        text.AppendLine($"逐项结果共 {result.Items.Length} 项：");

        int previewCount = Math.Min(result.Items.Length, MaxInlinePreviewItems);
        for (int i = 0; i < previewCount; i++)
        {
            var item = result.Items[i];
            text.AppendLine($"{item.Outcome}：{item.Path}{(item.Error is null ? "" : "；" + item.Error)}");
        }
        if (result.Items.Length > MaxInlinePreviewItems)
            text.AppendLine($"...（其余 {result.Items.Length - MaxInlinePreviewItems} 项已省略，请点击「查看明细…」在虚拟化弹窗中浏览与筛选）");

        DeletionResultText = text.ToString();
        string statusText = result.Status switch
        {
            BackupDeletionStatus.Deleted => "备份已永久删除",
            BackupDeletionStatus.Recycled => "备份已移入回收站",
            BackupDeletionStatus.Failed => "备份处理失败",
            BackupDeletionStatus.Partial => "备份部分处理",
            BackupDeletionStatus.Unsupported => "当前不支持",
            _ => result.Status.ToString()
        };
        DeletionFeedbackShortText = $"最近处理：{statusText}（共 {result.Items.Length} 项）"
            + (result.Error is null ? "" : $" · {result.Error}");
        HasDeletionFeedback = true;
    }

    private static (string Detail, string Summary, bool IsHealthy) InspectPaths(
        MigrationTransactionRecord record,
        MigrationTransactionRecord? supersedingRestore)
    {
        var text = new StringBuilder();
        bool hasIssue = false;
        bool restoreTargetBackup = BackupManagementService.IsRestoreTargetBackup(record);
        bool supersededByRestore = supersedingRestore is not null;
        var checks = new List<(string Label, string Path, DirectoryIdentity? Expected)>
        {
            (record.Mode == MigrationMode.Restore || supersededByRestore ? "原路径（已还原）" : "原路径",
                record.SourcePath,
                record.Mode == MigrationMode.Restore
                    ? record.StagingIdentity
                    : supersededByRestore ? supersedingRestore!.StagingIdentity : record.LinkIdentity)
        };
        if (supersededByRestore)
        {
            text.AppendLine("该迁移记录已被后续还原操作替代，原迁移目标已转为还原备份；原路径现已恢复为实目录。");
            if (record.BackupState is BackupState.Deleted or BackupState.Recycled)
            {
                text.AppendLine($"历史迁移备份已处理：{(record.BackupState == BackupState.Recycled ? "已移入回收站" : "已永久删除")}");
            }
            else if (record.BackupPath is not null)
            {
                checks.Add(("历史迁移备份", record.BackupPath, record.BackupIdentity));
            }
        }
        else if (restoreTargetBackup)
        {
            if (record.BackupState is BackupState.Deleted or BackupState.Recycled)
            {
                text.AppendLine($"还原备份（原目标）已处理：{(record.BackupState == BackupState.Recycled ? "已移入回收站" : "已永久删除")}");
            }
            else if (record.BackupPath is not null)
            {
                checks.Add(("还原备份（原目标）", record.BackupPath, record.BackupIdentity));
            }
        }
        else
        {
            checks.Add(("目标", record.TargetPath, record.TargetIdentity));
        }

        foreach (var (label, path, expected) in checks)
        {
            try
            {
                MigrationRuntime.AssertDataPath(path, allowLink: true);
                var service = new PathIdentityService();
                var identity = service.ReadEntry(path, followLink: false);
                string kind = identity.IsReparsePoint ? "重解析点/链接" : identity.IsDirectory ? "普通目录" : "文件（非目录）";
                bool identityMatch = expected is null || identity == expected;
                if (!identityMatch) hasIssue = true;
                text.AppendLine($"{label}当前为{kind}；与已记录身份：{(expected is null ? "无可比较记录" : identityMatch ? "相符" : "不相符")}");
                if (identity.IsReparsePoint)
                {
                    var resolved = new DirectoryInfo(path).ResolveLinkTarget(true);
                    text.AppendLine($"实际解析到：{resolved?.FullName ?? "无法解析"}");
                    if (resolved is null) hasIssue = true;
                    bool targetMatch = record.TargetIdentity is null || service.ReadDirectory(path, true) == record.TargetIdentity;
                    if (!targetMatch) hasIssue = true;
                    text.AppendLine($"链接最终身份与记录目标：{(record.TargetIdentity is null ? "无记录" : targetMatch ? "相符" : "不相符")}");
                }
            }
            catch (Exception ex)
            {
                hasIssue = true;
                text.AppendLine($"{label}实际状态读取失败：{ex.Message}");
            }
        }
        string summary = hasIssue
            ? "状态存在异常"
            : supersededByRestore
                ? "原目录已还原正常"
                : record.Mode != MigrationMode.Restore
                    ? "链接与目标正常"
                    : restoreTargetBackup && record.BackupState is BackupState.Deleted or BackupState.Recycled
                        ? "原目录已还原正常"
                        : "原目录与备份正常";
        return (text.ToString().TrimEnd(), summary, !hasIssue);
    }

    private static (string Detail, string Summary, bool IsHealthy) InspectTarget(string path, bool isRestoredSource, CancellationToken ct)
    {
        string subject = isRestoredSource ? "当前已还原目录" : "当前目标目录";
        string attributes;
        FileStatsService.DirectoryInspectionSummary stats;
        try
        {
            path = PathIdentityService.Normalize(path);
            MigrationRuntime.AssertDataPath(path);
            if (new PathIdentityService().ReadDirectory(path, false).IsReparsePoint)
                throw new IOException($"{subject}已变为重解析点，未跟随统计。");
            var root = new DirectoryInfo(path);
            attributes = $"创建：{root.CreationTime:yyyy-MM-dd HH:mm:ss}；修改：{root.LastWriteTime:yyyy-MM-dd HH:mm:ss}\n目录属性：{root.Attributes}";
            stats = FileStatsService.InspectDirectorySummary(path, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return ($"{subject}属性/统计读取失败：" + ex.Message, "统计读取失败", false); }
        string detail = $"{attributes}\n当前文件数：{stats.Files:N0}；子目录数：{stats.Directories:N0}；逻辑大小：{stats.LogicalBytes:N0} 字节\n跳过重解析点：{stats.SkippedReparsePoints:N0}（不跟随）；统计时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n"
            + (stats.Errors.Length == 0 ? "统计完成。" : $"部分统计失败，共 {stats.Errors.Length} 项；以上仅为已读取部分：\n" + string.Join(Environment.NewLine, stats.Errors))
            + $"\n这是{subject}属性与统计，不是已保存的核对结果，也不代表内容一致或所属软件运行正常。";
        string summary = $"{stats.Files:N0} 文件 · {stats.Directories:N0} 目录 · {FormatBytes(stats.LogicalBytes)}"
            + (stats.Errors.Length > 0 ? $"（{stats.Errors.Length} 项失败）" : "");
        return (detail, summary, stats.Errors.Length == 0);
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unitIndex = 0;
        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }
        return unitIndex == 0 ? $"{bytes:N0} B" : $"{value:0.##} {units[unitIndex]}";
    }

    private static string FormatTime(DateTimeOffset time) => time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz");
}
