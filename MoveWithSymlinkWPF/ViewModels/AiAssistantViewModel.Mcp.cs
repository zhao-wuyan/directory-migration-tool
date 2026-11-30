using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MigrationCore.Models.Ai;
using MigrationCore.Models.Cleanup;
using MigrationCore.Models.Mcp;
using MigrationCore.Models.Safety;
using MigrationCore.Services;
using MigrationCore.Services.Mcp;
using MoveWithSymlinkWPF.Services;
using MoveWithSymlinkWPF.Views;

namespace MoveWithSymlinkWPF.ViewModels;

public sealed record McpStarterPromptItem(
    string Key,
    string Title,
    string Badge,
    string Summary,
    string PromptText,
    string PromptName = "");

public partial class AiAssistantViewModel
{
    /// <summary>
    /// 供单元测试入口启用：禁止测试进程构造 MainViewModel 时读写生产 mcp-settings.json 或自动拉起生产 MCP 管道覆盖真实会话文件。
    /// </summary>
    public static bool SuppressAutoInitializeMcpHostForTests { get; set; }

    private readonly McpSettingsStore _mcpSettingsStore = new();
    private readonly McpSessionTokenStore _mcpSessionTokenStore = new();
    private readonly McpHostLaunchRegistry _mcpHostLaunchRegistry = new();
    private McpNamedPipeServer? _mcpServer;
    private IMcpHostCoordinator? _mcpCoordinator;
    private AiProposalReviewWindow? _mcpReviewWindow;
    private bool _suppressMcpSettingsSave;

    public ObservableCollection<McpAuditLogEntry> McpAuditLogs { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMcpAuditLogs))]
    private int _mcpAuditLogCount;

    public bool HasMcpAuditLogs => McpAuditLogCount > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(McpStatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(McpStatusBadgeBg))]
    [NotifyPropertyChangedFor(nameof(McpStatusBadgeBorder))]
    [NotifyPropertyChangedFor(nameof(McpStatusBadgeFg))]
    [NotifyPropertyChangedFor(nameof(ShowMcpConfigPreview))]
    [NotifyPropertyChangedFor(nameof(ShowMcpConfigPlaceholder))]
    private bool _isMcpEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMcpConfigPreview))]
    [NotifyPropertyChangedFor(nameof(ShowMcpConfigPlaceholder))]
    private bool _isMcpBridgeReady;

    [ObservableProperty]
    private string _mcpConfigPlaceholderText = "请先开启上方的「本地 MCP 服务」开关；开启后将自动释放 ShiftSpace.McpBridge.exe 并生成可直接复制的客户端接入配置。";

    public bool ShowMcpConfigPreview => IsMcpEnabled && IsMcpBridgeReady;
    public bool ShowMcpConfigPlaceholder => !ShowMcpConfigPreview;

    [ObservableProperty]
    private bool _mcpAllowScanTrigger = true;

    [ObservableProperty]
    private bool _mcpAllowQueueStaging = true;

    [ObservableProperty]
    private bool _mcpAllowUiNavigation = true;

    [ObservableProperty]
    private bool _mcpAllowBringToFront;

    [ObservableProperty]
    private bool _mcpAllowLaunchHost = true;

    [ObservableProperty]
    private string _mcpStatusDetailText = "本地 MCP 服务未开启。开启后仅通过受限本机 Named Pipe 通信，不监听任何网络端口。";

    [ObservableProperty]
    private string _mcpBridgeExePath = string.Empty;

    [ObservableProperty]
    private string _mcpConfigJsonPreview = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMcpFeedback))]
    private string _mcpFeedbackMessage = string.Empty;

    public bool HasMcpFeedback => !string.IsNullOrWhiteSpace(McpFeedbackMessage);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMcpCopyFeedback))]
    private string _mcpCopyFeedbackMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(McpCopyFeedbackFg))]
    private bool _isMcpCopyFeedbackError;

    public bool HasMcpCopyFeedback => !string.IsNullOrWhiteSpace(McpCopyFeedbackMessage);
    public string McpCopyFeedbackFg => IsMcpCopyFeedbackError ? "#B91C1C" : "#0F7B4B";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMcpPromptCopyFeedback))]
    private string _mcpPromptCopyFeedbackMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(McpPromptCopyFeedbackFg))]
    private bool _isMcpPromptCopyFeedbackError;

    public bool HasMcpPromptCopyFeedback => !string.IsNullOrWhiteSpace(McpPromptCopyFeedbackMessage);
    public string McpPromptCopyFeedbackFg => IsMcpPromptCopyFeedbackError ? "#B91C1C" : "#0F7B4B";

    public IReadOnlyList<McpStarterPromptItem> McpStarterPrompts { get; } =
        MigrationCore.Services.Ai.AiAnalysisGuidanceCatalog.McpPrompts
            .Select(p => new McpStarterPromptItem(
                Key: p.StarterKey,
                Title: p.Title,
                Badge: p.Badge,
                Summary: p.Summary,
                PromptText: MigrationCore.Services.Ai.AiAnalysisGuidanceCatalog.RenderPromptText(p),
                PromptName: p.Name))
            .ToArray();

    public string McpStatusBadgeText => IsMcpEnabled && _mcpServer?.IsRunning == true ? "已开启 · 本机受限管道" : "已关闭";
    public string McpStatusBadgeBg => IsMcpEnabled && _mcpServer?.IsRunning == true ? "#ECFDF5" : "#F8FAFC";
    public string McpStatusBadgeBorder => IsMcpEnabled && _mcpServer?.IsRunning == true ? "#A7F3D0" : "#E2E8F0";
    public string McpStatusBadgeFg => IsMcpEnabled && _mcpServer?.IsRunning == true ? "#0F7B4B" : "#64748B";

    internal void InitializeMcpHost(IMcpHostCoordinator coordinator)
    {
        _mcpCoordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));

        if (SuppressAutoInitializeMcpHostForTests)
        {
            ResetMcpConfigPlaceholder();
            return;
        }

        McpSettings saved = _mcpSettingsStore.Load();
        _suppressMcpSettingsSave = true;
        try
        {
            McpAllowScanTrigger = saved.AllowScanTrigger;
            McpAllowQueueStaging = saved.AllowQueueStaging;
            McpAllowUiNavigation = saved.AllowUiNavigation;
            McpAllowBringToFront = saved.AllowBringToFront;
            McpAllowLaunchHost = saved.AllowLaunchHost;
            IsMcpEnabled = saved.Enabled;
        }
        finally
        {
            _suppressMcpSettingsSave = false;
        }

        SyncHostLaunchRegistration(saved.Enabled, saved.AllowLaunchHost);

        if (saved.Enabled)
        {
            StartMcpServerCore();
        }
        else
        {
            _mcpSessionTokenStore.DeleteSessionFileIfOwnedByCurrentProcess();
            ResetMcpConfigPlaceholder();
        }
    }

    public McpPermissionsSnapshot GetCurrentMcpPermissions() => new(
        Enabled: IsMcpEnabled,
        AllowScanTrigger: McpAllowScanTrigger,
        AllowQueueStaging: McpAllowQueueStaging,
        AllowUiNavigation: McpAllowUiNavigation,
        AllowBringToFront: McpAllowBringToFront,
        CanExecuteDestructiveOperations: false,
        AllowLaunchHost: McpAllowLaunchHost);

    partial void OnIsMcpEnabledChanged(bool value)
    {
        if (_suppressMcpSettingsSave) return;
        PersistMcpSettings();

        if (value)
        {
            StartMcpServerCore();
        }
        else
        {
            StopMcpServerCore("已关闭本地 MCP 服务并销毁当前会话令牌。");
        }
    }

    partial void OnMcpAllowScanTriggerChanged(bool value) { if (!_suppressMcpSettingsSave) PersistMcpSettings(); }
    partial void OnMcpAllowQueueStagingChanged(bool value) { if (!_suppressMcpSettingsSave) PersistMcpSettings(); }
    partial void OnMcpAllowUiNavigationChanged(bool value) { if (!_suppressMcpSettingsSave) PersistMcpSettings(); }
    partial void OnMcpAllowBringToFrontChanged(bool value) { if (!_suppressMcpSettingsSave) PersistMcpSettings(); }
    partial void OnMcpAllowLaunchHostChanged(bool value) { if (!_suppressMcpSettingsSave) PersistMcpSettings(); }

    private void PersistMcpSettings()
    {
        try
        {
            _mcpSettingsStore.Save(new McpSettings(
                Enabled: IsMcpEnabled,
                AllowScanTrigger: McpAllowScanTrigger,
                AllowQueueStaging: McpAllowQueueStaging,
                AllowUiNavigation: McpAllowUiNavigation,
                AllowBringToFront: McpAllowBringToFront,
                AllowLaunchHost: McpAllowLaunchHost));
            SyncHostLaunchRegistration(IsMcpEnabled, McpAllowLaunchHost);
        }
        catch
        {
        }
    }

    private void SyncHostLaunchRegistration(bool enabled, bool allowLaunchHost)
    {
        if (SuppressAutoInitializeMcpHostForTests) return;
        try
        {
            _mcpHostLaunchRegistry.WriteRegistration(enabled, allowLaunchHost);
        }
        catch
        {
        }
    }

    private void StartMcpServerCore()
    {
        if (_mcpCoordinator is null)
        {
            McpStatusDetailText = "MCP 协调器尚未初始化。";
            return;
        }

        try
        {
            _mcpServer?.Dispose();
            var dispatcher = new McpControlPlaneDispatcher(_toolset, _mcpCoordinator, AppendMcpAuditLog);
            _mcpServer = new McpNamedPipeServer(dispatcher, _mcpSessionTokenStore);
            McpSessionDescriptor desc = _mcpServer.Start();
            McpStatusDetailText = $"已就绪（管道：{desc.PipeName} · 仅当前 Windows 用户 + Medium Integrity 可连 · 零执行权限）。";
            McpFeedbackMessage = "本地 MCP 服务已启动；正在自动释放并校验 ShiftSpace.McpBridge.exe...";
            IsMcpBridgeReady = false;
            McpConfigJsonPreview = string.Empty;
            McpCopyFeedbackMessage = string.Empty;
            McpConfigPlaceholderText = "正在自动释放并校验 ShiftSpace.McpBridge.exe，就绪后将在此显示客户端接入配置...";
            _ = EnsureMcpBridgeDeployedInBackgroundAsync(forceExtract: true);
        }
        catch (Exception ex)
        {
            _suppressMcpSettingsSave = true;
            IsMcpEnabled = false;
            _suppressMcpSettingsSave = false;
            PersistMcpSettings();
            ResetMcpConfigPlaceholder();
            McpStatusDetailText = $"启动本地 MCP 管道失败：{ex.Message}";
            McpFeedbackMessage = McpStatusDetailText;
        }

        NotifyMcpStatusBadge();
    }

    private void StopMcpServerCore(string statusMessage)
    {
        try
        {
            _mcpServer?.Dispose();
            _mcpServer = null;
        }
        catch
        {
        }
        _mcpSessionTokenStore.DeleteSessionFileIfOwnedByCurrentProcess();
        ResetMcpConfigPlaceholder();
        McpStatusDetailText = statusMessage;
        McpFeedbackMessage = string.Empty;
        NotifyMcpStatusBadge();
    }

    private void ResetMcpConfigPlaceholder()
    {
        IsMcpBridgeReady = false;
        McpBridgeExePath = string.Empty;
        McpConfigJsonPreview = string.Empty;
        McpCopyFeedbackMessage = string.Empty;
        McpPromptCopyFeedbackMessage = string.Empty;
        McpConfigPlaceholderText = "请先开启上方的「本地 MCP 服务」开关；开启后将自动释放 ShiftSpace.McpBridge.exe 并生成可直接复制的客户端接入配置。";
    }

    public void ShutdownMcpServer()
    {
        try
        {
            _mcpServer?.Dispose();
            _mcpServer = null;
        }
        catch
        {
        }
        _mcpSessionTokenStore.DeleteSessionFileIfOwnedByCurrentProcess();

        try
        {
            _mcpReviewWindow?.Close();
            _mcpReviewWindow = null;
        }
        catch
        {
        }
    }

    private void NotifyMcpStatusBadge()
    {
        OnPropertyChanged(nameof(McpStatusBadgeText));
        OnPropertyChanged(nameof(McpStatusBadgeBg));
        OnPropertyChanged(nameof(McpStatusBadgeBorder));
        OnPropertyChanged(nameof(McpStatusBadgeFg));
    }

    private void AppendMcpAuditLog(McpAuditLogEntry entry)
    {
        DispatchToUi(() =>
        {
            McpAuditLogs.Insert(0, entry);
            while (McpAuditLogs.Count > 50)
            {
                McpAuditLogs.RemoveAt(McpAuditLogs.Count - 1);
            }
            McpAuditLogCount = McpAuditLogs.Count;
        });
    }

    private async Task EnsureMcpBridgeDeployedInBackgroundAsync(bool forceExtract)
    {
        McpBridgeDeployResult result = await Task.Run(() => McpBridgeDeploymentService.EnsureDeployed(forceExtract))
            .ConfigureAwait(false);

        DispatchToUi(() =>
        {
            if (!IsMcpEnabled)
            {
                return;
            }

            if (result.Outcome == McpBridgeDeployOutcome.Failed || string.IsNullOrWhiteSpace(result.ExecutablePath))
            {
                IsMcpBridgeReady = false;
                McpConfigJsonPreview = string.Empty;
                McpConfigPlaceholderText = result.Message ?? "释放 ShiftSpace.McpBridge.exe 失败，暂无法生成接入配置。";
                McpFeedbackMessage = McpConfigPlaceholderText;
                return;
            }

            McpBridgeExePath = result.ExecutablePath;
            McpConfigJsonPreview = BuildMcpClientConfigJson(McpBridgeExePath);
            IsMcpBridgeReady = true;

            if (forceExtract && !string.IsNullOrWhiteSpace(result.Message))
            {
                McpFeedbackMessage = result.Outcome switch
                {
                    McpBridgeDeployOutcome.Extracted => $"本地 MCP 已就绪：{result.Message}",
                    McpBridgeDeployOutcome.HotSwappedWhileBusy => result.Message,
                    McpBridgeDeployOutcome.BusyKeepingExisting => result.Message,
                    _ => "本地 MCP 服务已启动；请复制下方接入配置到 Claude Desktop / Cursor / Codex / Antigravity。"
                };
            }
        });
    }

    [RelayCommand]
    private async Task CopyMcpConfigJsonAsync()
    {
        if (!IsMcpEnabled || !IsMcpBridgeReady || string.IsNullOrWhiteSpace(McpConfigJsonPreview))
        {
            IsMcpCopyFeedbackError = false;
            McpCopyFeedbackMessage = string.Empty;
            McpFeedbackMessage = "请先开启上方的「本地 MCP 服务」开关并等待 ShiftSpace.McpBridge.exe 释放就绪后再复制配置。";
            return;
        }

        SafeClipboardHelper.ClipboardWriteResult result = await SafeClipboardHelper.TrySetTextAsync(McpConfigJsonPreview);
        if (result.Succeeded)
        {
            IsMcpCopyFeedbackError = false;
            McpCopyFeedbackMessage = "✓ 已复制到剪贴板";
            McpFeedbackMessage = "已复制外部 Agent MCP 配置 JSON 到剪贴板（支持 Claude Desktop / Cursor / Codex / Antigravity）。";
        }
        else
        {
            IsMcpCopyFeedbackError = true;
            McpCopyFeedbackMessage = $"复制失败：{result.ErrorMessage}";
            McpFeedbackMessage = McpCopyFeedbackMessage;
        }
    }

    [RelayCommand]
    private async Task CopyMcpStarterPromptAsync(McpStarterPromptItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.PromptText))
        {
            return;
        }

        SafeClipboardHelper.ClipboardWriteResult result = await SafeClipboardHelper.TrySetTextAsync(item.PromptText);
        if (result.Succeeded)
        {
            IsMcpPromptCopyFeedbackError = false;
            McpPromptCopyFeedbackMessage = $"✓ 已复制「{item.Title}」提示词，直接粘贴给外部 AI 即可触发";
            McpFeedbackMessage = McpPromptCopyFeedbackMessage;
        }
        else
        {
            IsMcpPromptCopyFeedbackError = true;
            McpPromptCopyFeedbackMessage = $"复制提示词失败：{result.ErrorMessage}";
            McpFeedbackMessage = McpPromptCopyFeedbackMessage;
        }
    }

    [RelayCommand]
    private void ClearMcpAuditLogs()
    {
        McpAuditLogs.Clear();
        McpAuditLogCount = 0;
    }

    [RelayCommand]
    private void OpenLatestMcpReview()
    {
        List<AiProposalCardItem> cards = BuildProposalCardsFromInbox(proposalIds: null);
        if (cards.Count == 0)
        {
            McpFeedbackMessage = "当前建议收件箱为空，尚未收到外部 MCP 或内置 AI 提交的建议。";
            return;
        }
        OpenMcpProposalsReviewWindow(
            cards,
            "AI / 外部 MCP 建议统一审阅与添加",
            "默认全不勾选；核实理由与风险后自行勾选添加，绝不立即执行迁移或删除。",
            bringToFront: true);
    }

    /// <summary>
    /// 直接从 AiProposalInbox 构造审阅卡片（用于外部 MCP 提交的迁移/清理建议，不依赖内置聊天记录）。
    /// </summary>
    public List<AiProposalCardItem> BuildProposalCardsFromInbox(Guid[]? proposalIds)
    {
        HashSet<Guid>? filter = proposalIds is { Length: > 0 }
            ? proposalIds.Where(id => id != Guid.Empty).ToHashSet()
            : null;

        var cards = new List<AiProposalCardItem>();

        foreach (AiMigrationProposalReceipt receipt in _toolset.Inbox.GetAllReceipts())
        {
            if (filter is not null && !filter.Contains(receipt.ProposalId)) continue;
            if (receipt.Status == AiProposalStatus.Invalidated && filter is null) continue;

            foreach (AiMigrationProposalItemRecord item in receipt.Items)
            {
                if (item.Verdict is not (AiProposalItemVerdict.Accepted or AiProposalItemVerdict.RejectedByPolicy))
                {
                    continue;
                }

                bool isAdoptable = item.IsAdoptableToMigrationPlan;
                bool isAlreadyInPlan = isAdoptable && IsCardCurrentlyInPlan(receipt.ScanId, item.NodeId, item.ActualLocalPath);
                long sizeBytes = Math.Max(item.UniqueAllocatedBytes, item.LogicalBytes);

                cards.Add(new AiProposalCardItem
                {
                    ProposalId = receipt.ProposalId,
                    ScanId = receipt.ScanId,
                    NodeId = item.NodeId,
                    DisplayName = item.DisplayName,
                    SanitizedPath = item.SanitizedPath,
                    ActualLocalPath = item.ActualLocalPath,
                    SizeBytes = sizeBytes,
                    SizeText = FileStatsService.FormatBytes(sizeBytes),
                    Reason = item.Verdict == AiProposalItemVerdict.RejectedByPolicy
                        ? item.VerdictMessage
                        : item.Reason,
                    VerdictMessage = item.VerdictMessage,
                    SuggestedTargetPath = item.SuggestedTargetPath,
                    AdmissionLevel = item.AdmissionLevel,
                    Verdict = item.Verdict,
                    IsAdoptableToMigrationPlan = isAdoptable,
                    IsAdopted = isAlreadyInPlan,
                    IsInvalidated = receipt.Status == AiProposalStatus.Invalidated,
                    IsSuspectedCacheAdvisory = item.SuggestedCategory.Equals("SuspectedCacheAdvisory", StringComparison.OrdinalIgnoreCase),
                    IsNativeGuideAdvisory = item.SuggestedCategory.Equals("NativeGuideAdvisory", StringComparison.OrdinalIgnoreCase)
                });
            }
        }

        foreach (AiCleanupProposalReceipt receipt in _toolset.Inbox.GetAllCleanupReceipts())
        {
            if (filter is not null && !filter.Contains(receipt.ProposalId)) continue;

            foreach (AiCleanupProposalItemRecord item in receipt.Items)
            {
                if (item.Verdict is not (AiCleanupProposalItemVerdict.AcceptedRuleAdvice
                    or AiCleanupProposalItemVerdict.AcceptedResidualQuarantineOnly
                    or AiCleanupProposalItemVerdict.HardBlockedByExclusion))
                {
                    continue;
                }

                bool isBlocked = item.Verdict == AiCleanupProposalItemVerdict.HardBlockedByExclusion;
                bool isResidual = item.Verdict == AiCleanupProposalItemVerdict.AcceptedResidualQuarantineOnly;
                bool isRuleAdvice = item.Verdict == AiCleanupProposalItemVerdict.AcceptedRuleAdvice;

                bool isResidualAdopted = false;
                bool isResidualQuarantined = false;
                bool isInvalidated = false;
                if (isResidual)
                {
                    AiCleanupCandidateStatus? status = _toolset.Inbox.GetCleanupResidualCandidateStatus(
                        item.ProposalItemId, receipt.ScanId, item.NodeId);
                    isResidualAdopted = status is AiCleanupCandidateStatus.PendingManualReview or AiCleanupCandidateStatus.Quarantined;
                    isResidualQuarantined = status == AiCleanupCandidateStatus.Quarantined;
                    isInvalidated = status == AiCleanupCandidateStatus.Invalidated;
                }

                cards.Add(new AiProposalCardItem
                {
                    ProposalId = receipt.ProposalId,
                    CandidateId = item.ProposalItemId,
                    ScanId = receipt.ScanId ?? Guid.Empty,
                    CleanupScanId = receipt.CleanupScanId ?? Guid.Empty,
                    NodeId = item.NodeId ?? 0,
                    RuleId = item.RuleId,
                    OriginalRuleTier = item.OriginalRuleTier,
                    DisplayName = item.DisplayName,
                    SanitizedPath = item.SanitizedPath,
                    ActualLocalPath = item.ActualLocalPath,
                    SizeBytes = item.SizeBytes,
                    SizeText = item.SizeBytes > 0 ? FileStatsService.FormatBytes(item.SizeBytes) : "官方接口",
                    Reason = isBlocked ? item.VerdictMessage : item.Reason,
                    RiskWarning = item.RiskWarning ?? string.Empty,
                    VerdictMessage = item.VerdictMessage,
                    AdmissionLevel = isBlocked ? MigrationAdmissionLevel.HardDenied : MigrationAdmissionLevel.ManualRiskConfirm,
                    Verdict = isBlocked ? AiProposalItemVerdict.RejectedByPolicy : AiProposalItemVerdict.Accepted,
                    IsAdoptableToMigrationPlan = false,
                    IsCleanupResidualProposal = isResidual,
                    IsCleanupRuleAdvice = isRuleAdvice,
                    IsResidualAdopted = isResidualAdopted,
                    IsResidualQuarantined = isResidualQuarantined,
                    IsInvalidated = isInvalidated
                });
            }
        }

        return cards;
    }

    /// <summary>
    /// 供外部 MCP 打开非模态单例「AI 建议统一审阅与添加」窗口（不阻塞 MCP 工具返回，多次调用自动刷新复用）。
    /// </summary>
    public void OpenMcpProposalsReviewWindow(
        IReadOnlyList<AiProposalCardItem> cards,
        string windowTitle,
        string subtitle,
        bool bringToFront = false)
    {
        if (cards.Count == 0) return;

        if (_mcpReviewWindow is not null)
        {
            try { _mcpReviewWindow.Close(); } catch { }
            _mcpReviewWindow = null;
        }

        var reviewVm = new AiProposalReviewViewModel(this, cards, windowTitle, subtitle);
        var win = new AiProposalReviewWindow(reviewVm);
        if (Application.Current?.MainWindow is { IsVisible: true } owner)
        {
            win.Owner = owner;
            win.Icon = owner.Icon;
        }
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_mcpReviewWindow, win))
            {
                _mcpReviewWindow = null;
            }
        };

        _mcpReviewWindow = win;
        win.Show();
        if (bringToFront)
        {
            if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
            win.Activate();
        }
    }

    public static string ResolveMcpBridgeExecutablePath() =>
        McpBridgeDeploymentService.ResolvePreferredExecutablePath();

    public static string BuildMcpClientConfigJson(string bridgeExePath)
    {
        var config = new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["shiftspace"] = new
                {
                    command = bridgeExePath,
                    args = Array.Empty<string>()
                }
            }
        };

        return JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
    }
}
