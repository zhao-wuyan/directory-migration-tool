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
    string PromptText);

public partial class AiAssistantViewModel
{
    /// <summary>
    /// 供单元测试入口启用：禁止测试进程构造 MainViewModel 时读写生产 mcp-settings.json 或自动拉起生产 MCP 管道覆盖真实会话文件。
    /// </summary>
    public static bool SuppressAutoInitializeMcpHostForTests { get; set; }

    private readonly McpSettingsStore _mcpSettingsStore = new();
    private readonly McpSessionTokenStore _mcpSessionTokenStore = new();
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

    public bool HasMcpCopyFeedback => !string.IsNullOrWhiteSpace(McpCopyFeedbackMessage);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMcpPromptCopyFeedback))]
    private string _mcpPromptCopyFeedbackMessage = string.Empty;

    public bool HasMcpPromptCopyFeedback => !string.IsNullOrWhiteSpace(McpPromptCopyFeedbackMessage);

    private const string McpStarterPromptSafetyFooter =
        "安全红线：本次磁盘空间诊断/清理/迁移任务仅允许使用 shiftspace MCP 工具，严禁调用 PowerShell / CMD / Bash 或其他本地工具自行清理、删除、移动磁盘文件或创建符号链接，也严禁读取磁盘文件内容（此约束仅针对本次磁盘清理与迁移任务，不影响我在当前项目工作区的正常开发与文件操作）；若 shiftspace MCP 暂时不可用，请直接告知原因并等待我处理。";

    public IReadOnlyList<McpStarterPromptItem> McpStarterPrompts { get; } =
    [
        new(
            Key: "holistic",
            Title: "综合腾空间（推荐）",
            Badge: "清理 + 迁移",
            Summary: "先盘点磁盘与备份，再扫 C 盘和垃圾清理，汇总方案并弹出审阅窗",
            PromptText:
                "请调用 shiftspace MCP 帮我做一次完整的空间诊断与腾空间规划：\n" +
                "1. 先检查能力边界与本机磁盘环境（包含已有备份与隔离区可回收空间）；\n" +
                "2. 对 C 盘执行只读磁盘扫描，并同步触发全盘垃圾清理扫描；\n" +
                "3. 结合结果区分「适合直接清理的 1/2/3 档及疑似残留」与「适合无感迁移到数据盘的 L1/L2/L3 大目录」；\n" +
                "4. 将稳妥的清理与迁移建议提交到审阅收件箱，然后调用 open_proposal_review 弹出「AI 建议统一审阅与添加」窗口由我逐项勾选确认。\n" +
                McpStarterPromptSafetyFooter),
        new(
            Key: "migration",
            Title: "C 盘大目录无感迁移",
            Badge: "迁移规划",
            Summary: "找出 C 盘安全可迁移大目录，暂存到待迁移清单并跑安全预检",
            PromptText:
                "请调用 shiftspace MCP 帮我规划 C 盘大目录无感迁移：\n" +
                "1. 查看本机磁盘环境，推荐空间充足的 NTFS 数据盘作为目标卷；\n" +
                "2. 对 C 盘执行只读扫描，钻取占用最大的热点目录与 L1/L2/L3 安全迁移候选；\n" +
                "3. 给出按优先级排序的迁移方案和需提前关闭的进程提醒；\n" +
                "4. 将稳妥的候选目录通过 stage_migration_items 暂存到待迁移清单并自动运行只读安全预检，最后调用 navigate_to_confirmation(target='migration_queue') 引导我到待迁移清单核对确认。\n" +
                McpStarterPromptSafetyFooter),
        new(
            Key: "cleanup",
            Title: "全盘垃圾清理诊断",
            Badge: "安全清理",
            Summary: "按 1/2/3 档和疑似残留分类梳理可释放空间，弹出统一审阅窗",
            PromptText:
                "请调用 shiftspace MCP 触发全盘只读垃圾清理扫描：\n" +
                "1. 按 1 档建议 / 2 档按需 / 3 档谨慎汇总可释放空间、进程占用与清理代价说明；\n" +
                "2. 如发现可疑的大体积缓存或残留目录，一并结合元数据画像核实（不读取文件内容）；\n" +
                "3. 通过 submit_cleanup_proposal 提交清理建议，并调用 open_proposal_review 弹出「AI 建议统一审阅与添加」窗口让我勾选确认。\n" +
                McpStarterPromptSafetyFooter),
        new(
            Key: "readonly-audit",
            Title: "纯只读空间盘点报告",
            Badge: "只看不改",
            Summary: "仅输出磁盘占用结构与优化建议，不修改清单也不弹窗",
            PromptText:
                "请调用 shiftspace MCP 仅执行只读空间盘点（不要修改待迁移清单，也不要弹窗或跳转页面）：\n" +
                "1. 汇总各磁盘容量余量、常用系统文件夹所在盘符以及已有备份/隔离区占用；\n" +
                "2. 对 C 盘执行只读扫描并逐层钻取前几大热点目录；\n" +
                "3. 输出一份清晰的空间占用结构报告，以及按风险等级（L1/L2/L3）分类的清理与迁移建议清单供我参考。\n" +
                McpStarterPromptSafetyFooter)
    ];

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
            IsMcpEnabled = saved.Enabled;
        }
        finally
        {
            _suppressMcpSettingsSave = false;
        }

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
        CanExecuteDestructiveOperations: false);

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

    private void PersistMcpSettings()
    {
        try
        {
            _mcpSettingsStore.Save(new McpSettings(
                Enabled: IsMcpEnabled,
                AllowScanTrigger: McpAllowScanTrigger,
                AllowQueueStaging: McpAllowQueueStaging,
                AllowUiNavigation: McpAllowUiNavigation,
                AllowBringToFront: McpAllowBringToFront));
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
    private void CopyMcpConfigJson()
    {
        if (!IsMcpEnabled || !IsMcpBridgeReady || string.IsNullOrWhiteSpace(McpConfigJsonPreview))
        {
            McpCopyFeedbackMessage = string.Empty;
            McpFeedbackMessage = "请先开启上方的「本地 MCP 服务」开关并等待 ShiftSpace.McpBridge.exe 释放就绪后再复制配置。";
            return;
        }

        try
        {
            Clipboard.SetText(McpConfigJsonPreview);
            McpCopyFeedbackMessage = "✓ 已复制到剪贴板";
            McpFeedbackMessage = "已复制外部 Agent MCP 配置 JSON 到剪贴板（支持 Claude Desktop / Cursor / Codex / Antigravity）。";
        }
        catch (Exception ex)
        {
            McpCopyFeedbackMessage = $"复制失败：{ex.Message}";
            McpFeedbackMessage = McpCopyFeedbackMessage;
        }
    }

    [RelayCommand]
    private void CopyMcpStarterPrompt(McpStarterPromptItem? item)
    {
        if (item is null || string.IsNullOrWhiteSpace(item.PromptText))
        {
            return;
        }

        try
        {
            Clipboard.SetText(item.PromptText);
            McpPromptCopyFeedbackMessage = $"✓ 已复制「{item.Title}」提示词，直接粘贴给外部 AI 即可触发";
            McpFeedbackMessage = McpPromptCopyFeedbackMessage;
        }
        catch (Exception ex)
        {
            McpPromptCopyFeedbackMessage = $"复制提示词失败：{ex.Message}";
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
