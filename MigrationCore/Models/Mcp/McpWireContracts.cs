using System.Text.Json;
using System.Text.Json.Serialization;

namespace MigrationCore.Models.Mcp;

/// <summary>
/// NativeAOT 兼容的 MCP IPC JSON 源生成上下文（无反射序列化/反序列化基础帧与会话描述）。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(McpSessionDescriptor))]
[JsonSerializable(typeof(McpIpcRequest))]
[JsonSerializable(typeof(McpIpcResponse))]
[JsonSerializable(typeof(JsonElement))]
public partial class McpWireJsonContext : JsonSerializerContext;

/// <summary>
/// 供 mcp-session.dat 持久化使用的缩进 JSON 源生成上下文（NativeAOT 兼容）。
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(McpSessionDescriptor))]
[JsonSerializable(typeof(McpHostLaunchRegistration))]
public partial class McpSessionJsonContext : JsonSerializerContext;

/// <summary>
/// 本地 Named Pipe MCP 通信共享 JSON 序列化选项（宿主分发器与桥接客户端共用）。
/// </summary>
public static class McpWireJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
}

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
/// 持久化受当前用户 ACL 保护的主程序路径登记（仅用于外部 MCP 显式调用 launch_host_app 时发起 UAC 启动请求）。
/// </summary>
public sealed record McpHostLaunchRegistration(
    bool Enabled,
    bool AllowLaunchHost,
    string HostExecutablePath,
    string UserSid,
    DateTimeOffset UpdatedAtUtc);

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
    public const string StaleSession = "StaleSession";
    public const string McpDisabled = "McpDisabled";
    public const string Unauthorized = "Unauthorized";
    public const string PermissionDenied = "PermissionDenied";
    public const string Busy = "Busy";
    public const string InvalidArgument = "InvalidArgument";
    public const string NotFound = "NotFound";
    public const string UnsupportedMethod = "UnsupportedMethod";
    public const string InternalError = "InternalError";
}

// ---- L2：受控只读扫描请求 ----

public sealed record McpStartDiskScanRequest(
    string DriveRoot,
    bool ForceRescan = false,
    int WaitSeconds = 8);

public sealed record McpStartCleanupScanRequest(
    int WaitSeconds = 8);

// ---- L3：待迁移清单暂存请求 ----

public sealed record McpStageMigrationItemInput(
    int NodeId,
    string? TargetCandidateId = null,
    string? Reason = null);

public sealed record McpStageMigrationRequest(
    Guid ScanId,
    McpStageMigrationItemInput[] Items,
    bool RunPreflight = true);

public sealed record McpRemoveStagedMigrationRequest(
    int[]? NodeIds = null,
    bool RemoveAllMcpItems = false);

// ---- L3：统一审阅弹窗 & 白名单页面导流请求 ----

public sealed record McpOpenProposalReviewRequest(
    Guid[]? ProposalIds = null,
    string? Title = null,
    bool BringToFront = false);

public sealed record McpNavigateRequest(
    string Target,
    Guid? ScanId = null,
    int? NodeId = null,
    string? RuleId = null,
    bool BringToFront = false);
