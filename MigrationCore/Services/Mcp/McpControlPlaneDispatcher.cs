using System.Text.Json;
using MigrationCore.Models.Ai;
using MigrationCore.Models.Mcp;
using MigrationCore.Services.Ai;

namespace MigrationCore.Services.Mcp;

/// <summary>
/// MCP 受控方法分发器：
/// 1. 显式白名单注册全部允许的只读分析、只读扫描、待迁移清单暂存、审阅弹窗与页面导流工具；
/// 2. 强制执行权限开关（Enabled / AllowScanTrigger / AllowQueueStaging / AllowUiNavigation）与忙碌态保护；
/// 3. 任何未注册或破坏性执行方法一律返回 UnsupportedMethod，不反射、不扫描程序集。
/// </summary>
public sealed class McpControlPlaneDispatcher
{
    public const string ProtocolVersion = "2026.11-phase4-mcp";

    public static readonly string[] AllWhitelistedTools =
    [
        // L1: 能力与环境发现
        "get_capabilities",
        "get_system_environment",
        "get_migration_policy",
        // L2: 受控只读扫描
        "start_disk_scan",
        "start_cleanup_scan",
        "get_scan_job_status",
        "cancel_scan_job",
        // L1: 扫描结果钻取分析（复用 IAiAnalysisToolset）
        "list_scans",
        "get_scan_summary",
        "list_directory_children",
        "list_migration_candidates",
        "get_candidate_details",
        "inspect_unknown_directory_metadata",
        "get_cleanup_scan_summary",
        "list_cleanup_items",
        "get_cleanup_item_details",
        // L3: 建议提交、待迁移清单暂存、统一审阅弹窗与页面导流
        "submit_migration_proposal",
        "get_proposal_status",
        "submit_cleanup_proposal",
        "stage_migration_items",
        "get_staged_migration_queue",
        "remove_staged_migration_items",
        "open_proposal_review",
        "navigate_to_confirmation"
    ];

    public static readonly string[] LockedForbiddenOperations =
    [
        "execute_migration",
        "execute_cleanup",
        "execute_quarantine",
        "delete_files_or_backups",
        "empty_recycle_bin",
        "restore_migration_or_quarantine",
        "modify_safety_policy_or_rules",
        "read_file_contents",
        "run_shell_command",
        "auto_acknowledge_l3_or_disclaimer"
    ];

    public static readonly JsonSerializerOptions JsonOptions = McpWireJson.Options;

    private readonly IAiAnalysisToolset _toolset;
    private readonly IMcpHostCoordinator _coordinator;
    private readonly Action<McpAuditLogEntry>? _auditSink;

    public McpControlPlaneDispatcher(
        IAiAnalysisToolset toolset,
        IMcpHostCoordinator coordinator,
        Action<McpAuditLogEntry>? auditSink = null)
    {
        _toolset = toolset ?? throw new ArgumentNullException(nameof(toolset));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _auditSink = auditSink;
    }

    public async Task<McpIpcResponse> DispatchAsync(McpIpcRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string method = (request.Method ?? string.Empty).Trim();
        McpPermissionsSnapshot perms = _coordinator.GetPermissions();

        if (!perms.Enabled)
        {
            EmitAudit(method, false, "本地 MCP 服务未开启，已拒绝请求。");
            return Fail(request.RequestId, McpErrorCodes.McpDisabled, "本地 MCP 服务当前已关闭，请在主程序「AI 空间诊断中心 → 外部 MCP」中开启。");
        }

        try
        {
            object? result = method switch
            {
                // ---- L1: 能力与环境 ----
                "get_capabilities" => BuildCapabilities(perms),
                "get_system_environment" => _toolset.GetSystemEnvironment(),
                "get_migration_policy" => _toolset.GetMigrationPolicy(),

                // ---- L1: 扫描结果只读钻取 ----
                "list_scans" => _toolset.ListScans(
                    GetString(request.Params, "cursor"),
                    GetInt(request.Params, "pageSize", 20)),
                "get_scan_summary" => _toolset.GetScanSummary(RequireGuid(request.Params, "scanId")),
                "list_directory_children" => _toolset.ListDirectoryChildren(
                    RequireGuid(request.Params, "scanId"),
                    RequireInt(request.Params, "nodeId"),
                    GetString(request.Params, "cursor"),
                    GetInt(request.Params, "pageSize", 30),
                    GetLong(request.Params, "minSizeMb", 0)),
                "list_migration_candidates" => _toolset.ListMigrationCandidates(
                    RequireGuid(request.Params, "scanId"),
                    GetString(request.Params, "cursor"),
                    GetInt(request.Params, "pageSize", 30),
                    GetNullableInt(request.Params, "parentNodeId")),
                "get_candidate_details" => _toolset.GetCandidateDetails(
                    RequireGuid(request.Params, "scanId"),
                    RequireInt(request.Params, "nodeId")),
                "inspect_unknown_directory_metadata" => _toolset.InspectUnknownDirectoryMetadata(
                    RequireGuid(request.Params, "scanId"),
                    RequireInt(request.Params, "nodeId")),
                "get_cleanup_scan_summary" => _toolset.GetCleanupScanSummary(
                    RequireGuid(request.Params, "cleanupScanId")),
                "list_cleanup_items" => _toolset.ListCleanupItems(
                    RequireGuid(request.Params, "cleanupScanId"),
                    GetString(request.Params, "tier"),
                    GetString(request.Params, "cursor"),
                    GetInt(request.Params, "pageSize", 30)),
                "get_cleanup_item_details" => _toolset.GetCleanupItemDetails(
                    RequireGuid(request.Params, "cleanupScanId"),
                    RequireString(request.Params, "ruleId")),

                // ---- L2: 受控只读扫描 ----
                "start_disk_scan" => await HandleStartDiskScanAsync(request.Params, perms, ct).ConfigureAwait(false),
                "start_cleanup_scan" => await HandleStartCleanupScanAsync(request.Params, perms, ct).ConfigureAwait(false),
                "get_scan_job_status" => HandleGetScanJobStatus(request.Params, perms),
                "cancel_scan_job" => HandleCancelScanJob(request.Params, perms),

                // ---- L3: 建议提交、待迁移清单暂存、审阅弹窗与页面导流 ----
                "submit_migration_proposal" => HandleSubmitMigrationProposal(request.Params, perms),
                "get_proposal_status" => _toolset.GetProposalStatus(RequireGuid(request.Params, "proposalId")),
                "submit_cleanup_proposal" => HandleSubmitCleanupProposal(request.Params, perms),
                "stage_migration_items" => await HandleStageMigrationItemsAsync(request.Params, perms, ct).ConfigureAwait(false),
                "get_staged_migration_queue" => await _coordinator.GetStagedMigrationQueueAsync(ct).ConfigureAwait(false),
                "remove_staged_migration_items" => await HandleRemoveStagedMigrationItemsAsync(request.Params, perms, ct).ConfigureAwait(false),
                "open_proposal_review" => await HandleOpenProposalReviewAsync(request.Params, perms, ct).ConfigureAwait(false),
                "navigate_to_confirmation" => await HandleNavigateToConfirmationAsync(request.Params, perms, ct).ConfigureAwait(false),

                _ => throw new McpDispatchException(
                    McpErrorCodes.UnsupportedMethod,
                    $"方法「{method}」不在本地 MCP 允许白名单内；本工具严禁提供迁移执行、清理执行、删除文件或命令执行接口。")
            };

            EmitAudit(method, true, BuildSuccessAuditSummary(method, result));
            JsonElement payload = JsonSerializer.SerializeToElement(result, JsonOptions);
            return new McpIpcResponse(request.RequestId, Ok: true, Result: payload);
        }
        catch (McpDispatchException ex)
        {
            EmitAudit(method, false, $"{ex.ErrorCode}: {ex.Message}");
            return Fail(request.RequestId, ex.ErrorCode, ex.Message);
        }
        catch (KeyNotFoundException ex)
        {
            EmitAudit(method, false, ex.Message);
            return Fail(request.RequestId, McpErrorCodes.NotFound, ex.Message);
        }
        catch (ArgumentException ex)
        {
            EmitAudit(method, false, ex.Message);
            return Fail(request.RequestId, McpErrorCodes.InvalidArgument, ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            EmitAudit(method, false, ex.Message);
            return Fail(request.RequestId, McpErrorCodes.InvalidArgument, ex.Message);
        }
        catch (OperationCanceledException)
        {
            EmitAudit(method, false, "请求已取消。");
            return Fail(request.RequestId, McpErrorCodes.Busy, "操作已取消。");
        }
        catch (Exception ex)
        {
            EmitAudit(method, false, ex.Message);
            return Fail(request.RequestId, McpErrorCodes.InternalError, ex.Message);
        }
    }

    private McpCapabilitiesResponse BuildCapabilities(McpPermissionsSnapshot perms)
    {
        AiCapabilitiesResponse baseCaps = _toolset.GetCapabilities();
        var activeTools = new List<string>
        {
            "get_capabilities",
            "get_system_environment",
            "get_migration_policy",
            "list_scans",
            "get_scan_summary",
            "list_directory_children",
            "list_migration_candidates",
            "get_candidate_details",
            "inspect_unknown_directory_metadata",
            "get_cleanup_scan_summary",
            "list_cleanup_items",
            "get_cleanup_item_details",
            "get_proposal_status",
            "get_staged_migration_queue"
        };

        if (perms.AllowScanTrigger)
        {
            activeTools.AddRange(["start_disk_scan", "start_cleanup_scan", "get_scan_job_status", "cancel_scan_job"]);
        }

        if (perms.AllowQueueStaging)
        {
            activeTools.AddRange(["submit_migration_proposal", "submit_cleanup_proposal", "stage_migration_items", "remove_staged_migration_items"]);
        }

        if (perms.AllowUiNavigation)
        {
            activeTools.AddRange(["open_proposal_review", "navigate_to_confirmation"]);
        }

        return new McpCapabilitiesResponse(
            ProtocolVersion: ProtocolVersion,
            PolicyVersion: baseCaps.PolicyVersion,
            ReadOnlyAnalysisOnly: false,
            CanExecuteOperations: false,
            IsOperationBusy: _coordinator.IsOperationBusy,
            Permissions: perms with { CanExecuteDestructiveOperations = false },
            AuthorizedScopes: baseCaps.AuthorizedScopes,
            AvailableTools: activeTools.ToArray(),
            LockedForbiddenOperations: LockedForbiddenOperations,
            Disclaimer: baseCaps.Disclaimer + " 外部 MCP 仅允许触发只读扫描、提交建议/暂存待迁移清单及引导至待确认页面，绝无任何执行迁移、清理或删除权限。",
            AnalysisPlaybook: AiAnalysisGuidanceCatalog.CorePlaybookRules,
            AvailableGuideResources: AiAnalysisGuidanceCatalog.AvailableGuideResourceUris);
    }

    private async Task<McpScanJobResult> HandleStartDiskScanAsync(JsonElement? args, McpPermissionsSnapshot perms, CancellationToken ct)
    {
        EnsurePermission(perms.AllowScanTrigger, "用户已关闭「允许外部 MCP 触发只读扫描」权限。");
        if (_coordinator.IsOperationBusy)
        {
            throw new McpDispatchException(McpErrorCodes.Busy, "主程序正在执行迁移、清理或备份操作，暂不允许发起新的磁盘扫描。");
        }

        string driveRoot = RequireString(args, "driveRoot");
        bool forceRescan = GetBool(args, "forceRescan", false);
        int waitSeconds = Math.Clamp(GetInt(args, "waitSeconds", 8), 0, 30);

        return await _coordinator.StartDiskScanAsync(new McpStartDiskScanRequest(driveRoot, forceRescan, waitSeconds), ct)
            .ConfigureAwait(false);
    }

    private async Task<McpScanJobResult> HandleStartCleanupScanAsync(JsonElement? args, McpPermissionsSnapshot perms, CancellationToken ct)
    {
        EnsurePermission(perms.AllowScanTrigger, "用户已关闭「允许外部 MCP 触发只读扫描」权限。");
        if (_coordinator.IsOperationBusy)
        {
            throw new McpDispatchException(McpErrorCodes.Busy, "主程序正在执行迁移、清理或备份操作，暂不允许发起新的垃圾清理扫描。");
        }

        int waitSeconds = Math.Clamp(GetInt(args, "waitSeconds", 8), 0, 30);
        return await _coordinator.StartCleanupScanAsync(new McpStartCleanupScanRequest(waitSeconds), ct)
            .ConfigureAwait(false);
    }

    private McpScanJobResult HandleGetScanJobStatus(JsonElement? args, McpPermissionsSnapshot perms)
    {
        EnsurePermission(perms.AllowScanTrigger, "用户已关闭「允许外部 MCP 触发只读扫描」权限。");
        string jobId = RequireString(args, "jobId");
        return _coordinator.GetScanJobStatus(jobId)
            ?? throw new McpDispatchException(McpErrorCodes.NotFound, $"未找到扫描任务 {jobId}。");
    }

    private McpCancelScanJobResponse HandleCancelScanJob(JsonElement? args, McpPermissionsSnapshot perms)
    {
        EnsurePermission(perms.AllowScanTrigger, "用户已关闭「允许外部 MCP 触发只读扫描」权限。");
        string jobId = RequireString(args, "jobId");
        return _coordinator.CancelScanJob(jobId);
    }

    private AiMigrationProposalReceipt HandleSubmitMigrationProposal(JsonElement? args, McpPermissionsSnapshot perms)
    {
        EnsurePermission(perms.AllowQueueStaging, "用户已关闭「允许外部 MCP 暂存清单与提交建议」权限。");
        AiMigrationProposalRequest req = DeserializeRequired<AiMigrationProposalRequest>(args, "迁移建议请求体无效。");
        return _toolset.SubmitMigrationProposal(req);
    }

    private AiCleanupProposalReceipt HandleSubmitCleanupProposal(JsonElement? args, McpPermissionsSnapshot perms)
    {
        EnsurePermission(perms.AllowQueueStaging, "用户已关闭「允许外部 MCP 暂存清单与提交建议」权限。");
        AiCleanupProposalRequest req = DeserializeRequired<AiCleanupProposalRequest>(args, "清理建议请求体无效。");
        return _toolset.SubmitCleanupProposal(req);
    }

    private async Task<McpStageMigrationResponse> HandleStageMigrationItemsAsync(JsonElement? args, McpPermissionsSnapshot perms, CancellationToken ct)
    {
        EnsurePermission(perms.AllowQueueStaging, "用户已关闭「允许外部 MCP 暂存清单与提交建议」权限。");
        if (_coordinator.IsOperationBusy)
        {
            throw new McpDispatchException(McpErrorCodes.Busy, "主程序正在执行迁移或清理任务，请等待完成后再修改待迁移清单。");
        }

        McpStageMigrationRequest req = DeserializeRequired<McpStageMigrationRequest>(args, "暂存待迁移清单请求体无效。");
        if (req.Items is null || req.Items.Length == 0)
        {
            throw new McpDispatchException(McpErrorCodes.InvalidArgument, "items 不能为空，至少提供 1 个扫描节点 nodeId。");
        }
        if (req.Items.Length > ReadOnlyAiAnalysisToolset.MaxProposalItems)
        {
            throw new McpDispatchException(McpErrorCodes.InvalidArgument, $"单次最多暂存 {ReadOnlyAiAnalysisToolset.MaxProposalItems} 个迁移项。");
        }

        return await _coordinator.StageMigrationItemsAsync(req, ct).ConfigureAwait(false);
    }

    private async Task<McpRemoveStagedMigrationResponse> HandleRemoveStagedMigrationItemsAsync(JsonElement? args, McpPermissionsSnapshot perms, CancellationToken ct)
    {
        EnsurePermission(perms.AllowQueueStaging, "用户已关闭「允许外部 MCP 暂存清单与提交建议」权限。");
        if (_coordinator.IsOperationBusy)
        {
            throw new McpDispatchException(McpErrorCodes.Busy, "主程序正在执行任务，暂不可修改待迁移清单。");
        }

        McpRemoveStagedMigrationRequest req = args.HasValue
            ? JsonSerializer.Deserialize<McpRemoveStagedMigrationRequest>(args.Value.GetRawText(), JsonOptions) ?? new McpRemoveStagedMigrationRequest()
            : new McpRemoveStagedMigrationRequest();
        return await _coordinator.RemoveStagedMigrationItemsAsync(req, ct).ConfigureAwait(false);
    }

    private async Task<McpOpenProposalReviewResponse> HandleOpenProposalReviewAsync(JsonElement? args, McpPermissionsSnapshot perms, CancellationToken ct)
    {
        EnsurePermission(perms.AllowUiNavigation, "用户已关闭「允许外部 MCP 弹窗与引导跳转页面」权限。");
        if (_coordinator.IsOperationBusy)
        {
            throw new McpDispatchException(McpErrorCodes.Busy, "主程序正在执行任务，为防止打断当前事务已拒绝打开审阅窗口。");
        }

        McpOpenProposalReviewRequest raw = args.HasValue
            ? JsonSerializer.Deserialize<McpOpenProposalReviewRequest>(args.Value.GetRawText(), JsonOptions) ?? new McpOpenProposalReviewRequest()
            : new McpOpenProposalReviewRequest();
        McpOpenProposalReviewRequest effective = raw with { BringToFront = raw.BringToFront && perms.AllowBringToFront };
        return await _coordinator.OpenProposalReviewAsync(effective, ct).ConfigureAwait(false);
    }

    private async Task<McpNavigateResponse> HandleNavigateToConfirmationAsync(JsonElement? args, McpPermissionsSnapshot perms, CancellationToken ct)
    {
        EnsurePermission(perms.AllowUiNavigation, "用户已关闭「允许外部 MCP 弹窗与引导跳转页面」权限。");
        if (_coordinator.IsOperationBusy)
        {
            throw new McpDispatchException(McpErrorCodes.Busy, "主程序正在执行迁移/清理任务，为防止打断当前事务已拒绝切页。");
        }

        McpNavigateRequest raw = DeserializeRequired<McpNavigateRequest>(args, "页面跳转参数无效。");
        string normalizedTarget = (raw.Target ?? string.Empty).Trim().ToLowerInvariant();
        if (normalizedTarget is not ("migration_queue" or "cleanup_rules" or "cleanup_ai_residual" or "disk_scan_tree" or "backup_center" or "quarantine"))
        {
            throw new McpDispatchException(
                McpErrorCodes.InvalidArgument,
                $"目标页面「{raw.Target}」不在白名单内；仅支持 migration_queue、cleanup_rules、cleanup_ai_residual、disk_scan_tree、backup_center、quarantine。");
        }

        McpNavigateRequest effective = raw with
        {
            Target = normalizedTarget,
            BringToFront = raw.BringToFront && perms.AllowBringToFront
        };
        return await _coordinator.NavigateToConfirmationAsync(effective, ct).ConfigureAwait(false);
    }

    private static void EnsurePermission(bool allowed, string message)
    {
        if (!allowed)
        {
            throw new McpDispatchException(McpErrorCodes.PermissionDenied, message);
        }
    }

    private void EmitAudit(string method, bool succeeded, string summary)
    {
        try
        {
            _auditSink?.Invoke(new McpAuditLogEntry(DateTimeOffset.UtcNow, method, succeeded, summary));
        }
        catch
        {
        }
    }

    private static string BuildSuccessAuditSummary(string method, object? result) => result switch
    {
        McpScanJobResult scan => $"{scan.Kind} [{scan.Status}] {scan.Message}",
        McpStageMigrationResponse stage => $"新增 {stage.AddedCount} 项、已在清单 {stage.AlreadyInQueueCount} 项、拦截 {stage.RejectedCount} 项",
        McpOpenProposalReviewResponse review => $"打开审阅弹窗：{review.TotalCardCount} 条建议（可勾选 {review.ActionableCardCount} 条）",
        McpNavigateResponse nav => $"跳转至 {nav.Target}：{nav.Message}",
        AiCleanupProposalReceipt cleanup => $"提交清理建议：采纳 {cleanup.AcceptedRuleAdviceCount} 条规则 + {cleanup.AcceptedResidualCount} 条疑似残留",
        AiMigrationProposalReceipt mig => $"提交迁移建议：采纳 {mig.AcceptedCount} 条、拦截 {mig.BlockedByPolicyCount} 条",
        _ => "调用成功"
    };

    private static McpIpcResponse Fail(string requestId, string code, string message) =>
        new(requestId, Ok: false, ErrorCode: code, ErrorMessage: message);

    private static T DeserializeRequired<T>(JsonElement? args, string errorMessage)
    {
        if (!args.HasValue || args.Value.ValueKind != JsonValueKind.Object)
        {
            throw new McpDispatchException(McpErrorCodes.InvalidArgument, errorMessage);
        }

        T? parsed = JsonSerializer.Deserialize<T>(args.Value.GetRawText(), JsonOptions);
        return parsed ?? throw new McpDispatchException(McpErrorCodes.InvalidArgument, errorMessage);
    }

    private static bool TryGetProperty(JsonElement? args, string name, out JsonElement value)
    {
        if (args.HasValue && args.Value.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty prop in args.Value.EnumerateObject())
            {
                if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static string? GetString(JsonElement? args, string name) =>
        TryGetProperty(args, name, out JsonElement val) && val.ValueKind == JsonValueKind.String
            ? val.GetString()
            : null;

    private static string RequireString(JsonElement? args, string name)
    {
        string? val = GetString(args, name);
        if (string.IsNullOrWhiteSpace(val))
        {
            throw new McpDispatchException(McpErrorCodes.InvalidArgument, $"缺少必填字符串参数 {name}。");
        }
        return val.Trim();
    }

    private static Guid RequireGuid(JsonElement? args, string name)
    {
        string raw = RequireString(args, name);
        if (!Guid.TryParse(raw, out Guid id) || id == Guid.Empty)
        {
            throw new McpDispatchException(McpErrorCodes.InvalidArgument, $"参数 {name} 不是有效的 GUID。");
        }
        return id;
    }

    private static int RequireInt(JsonElement? args, string name)
    {
        if (TryGetProperty(args, name, out JsonElement val))
        {
            if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int num)) return num;
            if (val.ValueKind == JsonValueKind.String && int.TryParse(val.GetString(), out int parsed)) return parsed;
        }
        throw new McpDispatchException(McpErrorCodes.InvalidArgument, $"缺少或无效的整数参数 {name}。");
    }

    private static int GetInt(JsonElement? args, string name, int defaultValue)
    {
        if (TryGetProperty(args, name, out JsonElement val))
        {
            if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int num)) return num;
            if (val.ValueKind == JsonValueKind.String && int.TryParse(val.GetString(), out int parsed)) return parsed;
        }
        return defaultValue;
    }

    private static int? GetNullableInt(JsonElement? args, string name)
    {
        if (TryGetProperty(args, name, out JsonElement val))
        {
            if (val.ValueKind == JsonValueKind.Number && val.TryGetInt32(out int num)) return num;
            if (val.ValueKind == JsonValueKind.String && int.TryParse(val.GetString(), out int parsed)) return parsed;
        }
        return null;
    }

    private static long GetLong(JsonElement? args, string name, long defaultValue)
    {
        if (TryGetProperty(args, name, out JsonElement val))
        {
            if (val.ValueKind == JsonValueKind.Number && val.TryGetInt64(out long num)) return num;
            if (val.ValueKind == JsonValueKind.String && long.TryParse(val.GetString(), out long parsed)) return parsed;
        }
        return defaultValue;
    }

    private static bool GetBool(JsonElement? args, string name, bool defaultValue)
    {
        if (TryGetProperty(args, name, out JsonElement val))
        {
            if (val.ValueKind == JsonValueKind.True) return true;
            if (val.ValueKind == JsonValueKind.False) return false;
            if (val.ValueKind == JsonValueKind.String && bool.TryParse(val.GetString(), out bool parsed)) return parsed;
        }
        return defaultValue;
    }
}

public sealed class McpDispatchException : Exception
{
    public string ErrorCode { get; }

    public McpDispatchException(string errorCode, string message) : base(message)
    {
        ErrorCode = errorCode;
    }
}
