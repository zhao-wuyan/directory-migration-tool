using MigrationCore.Models.Ai;

namespace MigrationCore.Models.Mcp;

/// <summary>
/// 本地 MCP 服务用户配置（显式开启，按权限级别细分开关，执行权限永久锁死）。
/// </summary>
public sealed record McpSettings(
    bool Enabled = false,
    bool AllowScanTrigger = true,
    bool AllowQueueStaging = true,
    bool AllowUiNavigation = true,
    bool AllowBringToFront = false,
    bool AllowLaunchHost = true);

/// <summary>
/// 运行时有效权限快照（供能力宣告与调用鉴权使用）。
/// </summary>
public sealed record McpPermissionsSnapshot(
    bool Enabled,
    bool AllowScanTrigger,
    bool AllowQueueStaging,
    bool AllowUiNavigation,
    bool AllowBringToFront,
    bool CanExecuteDestructiveOperations = false,
    bool AllowLaunchHost = true);

/// <summary>
/// 外部 MCP 能力宣告（包含共享只读底座能力、当前 MCP 权限开关与永久锁定黑名单）。
/// </summary>
public sealed record McpCapabilitiesResponse(
    string ProtocolVersion,
    string PolicyVersion,
    bool ReadOnlyAnalysisOnly,
    bool CanExecuteOperations,
    bool IsOperationBusy,
    McpPermissionsSnapshot Permissions,
    string[] AuthorizedScopes,
    string[] AvailableTools,
    string[] LockedForbiddenOperations,
    string Disclaimer,
    string[]? AnalysisPlaybook = null,
    string[]? AvailableGuideResources = null);

// ---- L2：受控只读扫描响应 ----

public sealed record McpScanJobResult(
    string JobId,
    string Kind,
    string Status,
    double ProgressPercent,
    string Message,
    bool UsedCache,
    Guid? ScanId = null,
    Guid? CleanupScanId = null,
    AiScanSummaryResponse? DiskScanSummary = null,
    AiCleanupScanSummaryResponse? CleanupScanSummary = null);

public sealed record McpCancelScanJobResponse(
    string JobId,
    bool Cancelled,
    string Message);

// ---- L3：待迁移清单暂存响应 ----

public sealed record McpStageMigrationItemOutcome(
    int NodeId,
    string DisplayName,
    string SanitizedPath,
    bool Added,
    bool AlreadyInQueue,
    bool RequiresManualL3Confirm,
    string? SuggestedTargetDrive,
    string? PreflightStatus,
    string Message);

public sealed record McpStageMigrationResponse(
    Guid ScanId,
    int AddedCount,
    int AlreadyInQueueCount,
    int RejectedCount,
    bool PreflightExecuted,
    bool? PreflightCanStart,
    string PreflightSummary,
    McpStageMigrationItemOutcome[] Items,
    string Disclaimer,
    string? NextStepHint = null);

public sealed record McpStagedQueueItemDto(
    Guid? ScanId,
    int? NodeId,
    string DisplayName,
    string SanitizedSourcePath,
    string SanitizedTargetPath,
    long SizeBytes,
    string Level,
    string Source,
    bool RequiresManualL3Confirm,
    bool L3RiskAcknowledged,
    string StatusText,
    string? BlockingReason);

public sealed record McpStagedQueueResponse(
    int TotalCount,
    int McpStagedCount,
    long TotalBytes,
    bool IsBatchExecuting,
    bool CanStartBatch,
    string PreflightSummary,
    McpStagedQueueItemDto[] Items);

public sealed record McpRemoveStagedMigrationResponse(
    int RemovedCount,
    int SkippedNonMcpCount,
    int RemainingCount,
    string Message);

// ---- L3：统一审阅弹窗 & 白名单页面导流响应 ----

public sealed record McpOpenProposalReviewResponse(
    bool Opened,
    int TotalCardCount,
    int ActionableCardCount,
    string WindowTitle,
    string Message);

public sealed record McpNavigateResponse(
    bool Navigated,
    string Target,
    bool BroughtToFront,
    string Message);

/// <summary>
/// MCP 工具调用审计日志条目（仅记录脱敏摘要，供 UI 实时可观测）。
/// </summary>
public sealed record McpAuditLogEntry(
    DateTimeOffset TimestampUtc,
    string Method,
    bool Succeeded,
    string Summary);
