using System.Text.Json;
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
    bool AllowBringToFront = false);

/// <summary>
/// 运行时有效权限快照（供能力宣告与调用鉴权使用）。
/// </summary>
public sealed record McpPermissionsSnapshot(
    bool Enabled,
    bool AllowScanTrigger,
    bool AllowQueueStaging,
    bool AllowUiNavigation,
    bool AllowBringToFront,
    bool CanExecuteDestructiveOperations = false);

/// <summary>
/// 写入本地受 ACL 保护运行态文件的 MCP 会话描述（会话令牌经 Windows DPAPI CurrentUser 加密）。
/// </summary>
public sealed record McpSessionDescriptor(
    string PipeName,
    int ProcessId,
    string ProtocolVersion,
    string ProtectedTokenBase64,
    string UserSid,
    DateTimeOffset CreatedAtUtc,
    string? HostExecutablePath = null);

/// <summary>
/// 本地 Named Pipe JSON-RPC 请求帧。
/// </summary>
public sealed record McpIpcRequest(
    string RequestId,
    string SessionToken,
    string Method,
    JsonElement? Params = null);

/// <summary>
/// 本地 Named Pipe JSON-RPC 响应帧。
/// </summary>
public sealed record McpIpcResponse(
    string RequestId,
    bool Ok,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    JsonElement? Result = null);

public static class McpErrorCodes
{
    public const string AppUnavailable = "AppUnavailable";
    public const string McpDisabled = "McpDisabled";
    public const string Unauthorized = "Unauthorized";
    public const string PermissionDenied = "PermissionDenied";
    public const string Busy = "Busy";
    public const string InvalidArgument = "InvalidArgument";
    public const string NotFound = "NotFound";
    public const string UnsupportedMethod = "UnsupportedMethod";
    public const string InternalError = "InternalError";
}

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
    string Disclaimer);

// ---- L2：受控只读扫描 ----

public sealed record McpStartDiskScanRequest(
    string DriveRoot,
    bool ForceRescan = false,
    int WaitSeconds = 8);

public sealed record McpStartCleanupScanRequest(
    int WaitSeconds = 8);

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

// ---- L3：待迁移清单暂存 ----

public sealed record McpStageMigrationItemInput(
    int NodeId,
    string? TargetCandidateId = null,
    string? Reason = null);

public sealed record McpStageMigrationRequest(
    Guid ScanId,
    McpStageMigrationItemInput[] Items,
    bool RunPreflight = true);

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
    string Disclaimer);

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

public sealed record McpRemoveStagedMigrationRequest(
    int[]? NodeIds = null,
    bool RemoveAllMcpItems = false);

public sealed record McpRemoveStagedMigrationResponse(
    int RemovedCount,
    int SkippedNonMcpCount,
    int RemainingCount,
    string Message);

// ---- L3：统一审阅弹窗 & 白名单页面导流 ----

public sealed record McpOpenProposalReviewRequest(
    Guid[]? ProposalIds = null,
    string? Title = null,
    bool BringToFront = false);

public sealed record McpOpenProposalReviewResponse(
    bool Opened,
    int TotalCardCount,
    int ActionableCardCount,
    string WindowTitle,
    string Message);

public sealed record McpNavigateRequest(
    string Target,
    Guid? ScanId = null,
    int? NodeId = null,
    string? RuleId = null,
    bool BringToFront = false);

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
