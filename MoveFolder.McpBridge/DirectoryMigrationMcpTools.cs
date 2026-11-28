using System.ComponentModel;
using System.Text.Json;
using MigrationCore.Models.Ai;
using MigrationCore.Models.Mcp;
using MigrationCore.Services.Mcp;
using ModelContextProtocol.Server;

namespace MoveFolder.McpBridge;

/// <summary>
/// 官方 C# MCP SDK 工具白名单注册类（仅通过受限 Named Pipe 转发至主程序 McpControlPlaneDispatcher）。
/// 物理红线：本类不注册、不引用任何迁移执行、清理执行、隔离执行、删除文件、还原或命令执行接口。
/// </summary>
[McpServerToolType]
public sealed class DirectoryMigrationMcpTools
{
    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly McpNamedPipeClient _client;

    public DirectoryMigrationMcpTools(McpNamedPipeClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    // ==================== L1：能力与环境发现 ====================

    [McpServerTool(Name = "get_capabilities", Title = "获取能力与权限边界", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("查询本地 MCP 协议版本、当前用户开启的权限开关、主程序忙碌状态、可用工具列表以及永久禁用的破坏性能力红线。")]
    public Task<string> GetCapabilitiesAsync(CancellationToken ct = default) =>
        ForwardAsync("get_capabilities", null, ct);

    [McpServerTool(Name = "get_system_environment", Title = "获取本机磁盘与环境态势", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("查询本机各固定磁盘容量、剩余空间、系统盘标识、推荐迁移目标候选卷（targetCandidateId）以及已有备份与隔离区摘要。")]
    public Task<string> GetSystemEnvironmentAsync(CancellationToken ct = default) =>
        ForwardAsync("get_system_environment", null, ct);

    [McpServerTool(Name = "get_migration_policy", Title = "获取安全准入策略", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("查询只读的 L0–L3 迁移安全准入策略版本与永久保护类别说明（不可修改）。")]
    public Task<string> GetMigrationPolicyAsync(CancellationToken ct = default) =>
        ForwardAsync("get_migration_policy", null, ct);

    // ==================== L2：受控只读扫描 ====================

    [McpServerTool(Name = "start_disk_scan", Title = "触发单盘只读扫描", ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("触发指定本机固定盘的只读高速扫描（默认优先复用有效会话缓存；若超过 waitSeconds 仍在扫描，则返回 jobId 供 get_scan_job_status 轮询）。")]
    public Task<string> StartDiskScanAsync(
        [Description("要扫描的本机固定盘根目录，例如 C:\\ 或 D:\\（仅支持盘符根目录，禁止 UNC 或子路径）。")] string driveRoot,
        [Description("是否强制忽略有效缓存重新扫描，默认 false。")] bool forceRescan = false,
        [Description("同步等待扫描完成的最长秒数（0~30，默认 8 秒）；超时将转为后台异步返回 jobId。")] int waitSeconds = 8,
        CancellationToken ct = default) =>
        ForwardAsync("start_disk_scan", new McpStartDiskScanRequest(driveRoot, forceRescan, waitSeconds), ct);

    [McpServerTool(Name = "start_cleanup_scan", Title = "触发全盘只读垃圾清理扫描", ReadOnly = true, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("触发全盘只读垃圾清理规则扫描（检测 1/2/3 档内置清理项及跨盘缓存，绝不删除任何文件；超时返回 jobId 供轮询）。")]
    public Task<string> StartCleanupScanAsync(
        [Description("同步等待扫描完成的最长秒数（0~30，默认 8 秒）；超时转为后台异步返回 jobId。")] int waitSeconds = 8,
        CancellationToken ct = default) =>
        ForwardAsync("start_cleanup_scan", new McpStartCleanupScanRequest(waitSeconds), ct);

    [McpServerTool(Name = "get_scan_job_status", Title = "查询只读扫描任务进度", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("根据 start_disk_scan 或 start_cleanup_scan 返回的 jobId 查询实时进度、状态及完成后的 scanId / cleanupScanId。")]
    public Task<string> GetScanJobStatusAsync(
        [Description("扫描任务 ID。")] string jobId,
        CancellationToken ct = default) =>
        ForwardAsync("get_scan_job_status", new { jobId }, ct);

    [McpServerTool(Name = "cancel_scan_job", Title = "取消只读扫描任务", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("取消指定 jobId 对应的 MCP 只读扫描任务（非破坏性）。")]
    public Task<string> CancelScanJobAsync(
        [Description("扫描任务 ID。")] string jobId,
        CancellationToken ct = default) =>
        ForwardAsync("cancel_scan_job", new { jobId }, ct);

    // ==================== L1：扫描结果只读钻取 ====================

    [McpServerTool(Name = "list_scans", Title = "列出已授权磁盘扫描快照", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("列出当前会话已授权的脱敏磁盘扫描快照摘要。")]
    public Task<string> ListScansAsync(
        [Description("分页游标（可选）。")] string? cursor = null,
        [Description("每页条数（默认 20，最大 50）。")] int pageSize = 20,
        CancellationToken ct = default) =>
        ForwardAsync("list_scans", new { cursor, pageSize }, ct);

    [McpServerTool(Name = "get_scan_summary", Title = "获取磁盘扫描快照摘要", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("获取指定 scanId 的容量概览、顶层热点大目录、L1/L2/L3 候选统计以及合法目标候选卷（targetCandidateId）。")]
    public Task<string> GetScanSummaryAsync(
        [Description("磁盘扫描快照 GUID。")] string scanId,
        CancellationToken ct = default) =>
        ForwardAsync("get_scan_summary", new { scanId }, ct);

    [McpServerTool(Name = "list_directory_children", Title = "钻取目录子节点", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("按服务端 nodeId 分页列出指定目录的脱敏子目录与大小统计（不读取文件内容）。")]
    public Task<string> ListDirectoryChildrenAsync(
        [Description("磁盘扫描快照 GUID。")] string scanId,
        [Description("父目录节点 ID（根目录通常为 0 或 get_scan_summary 返回的 rootNodeId）。")] int nodeId,
        [Description("分页游标（可选）。")] string? cursor = null,
        [Description("每页条数（默认 30，最大 50）。")] int pageSize = 30,
        [Description("最小目录体积过滤阈值（MB，默认 0）。")] long minSizeMb = 0,
        CancellationToken ct = default) =>
        ForwardAsync("list_directory_children", new { scanId, nodeId, cursor, pageSize, minSizeMb }, ct);

    [McpServerTool(Name = "list_migration_candidates", Title = "列出安全迁移候选目录", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("列出经本地 4 级安全策略筛选的迁移候选目录（含应用归属、L1/L2/L3 等级和占用口径）。")]
    public Task<string> ListMigrationCandidatesAsync(
        [Description("磁盘扫描快照 GUID。")] string scanId,
        [Description("分页游标（可选）。")] string? cursor = null,
        [Description("每页条数（默认 30，最大 50）。")] int pageSize = 30,
        [Description("可选父目录 nodeId，用于限定子树范围。")] int? parentNodeId = null,
        CancellationToken ct = default) =>
        ForwardAsync("list_migration_candidates", new { scanId, cursor, pageSize, parentNodeId }, ct);

    [McpServerTool(Name = "get_candidate_details", Title = "获取候选目录详情", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("查询单个目录节点的详细策略裁决、应用归属依据、硬链接/重解析点风险与推荐目标。")]
    public Task<string> GetCandidateDetailsAsync(
        [Description("磁盘扫描快照 GUID。")] string scanId,
        [Description("目录节点 ID。")] int nodeId,
        CancellationToken ct = default) =>
        ForwardAsync("get_candidate_details", new { scanId, nodeId }, ct);

    [McpServerTool(Name = "inspect_unknown_directory_metadata", Title = "查看未知目录脱敏元数据画像", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("针对非永久排除区目录返回浅层子目录名、Top 扩展名分布、文件数与修改时间桶，严禁读取文件内容。")]
    public Task<string> InspectUnknownDirectoryMetadataAsync(
        [Description("磁盘扫描快照 GUID。")] string scanId,
        [Description("目录节点 ID。")] int nodeId,
        CancellationToken ct = default) =>
        ForwardAsync("inspect_unknown_directory_metadata", new { scanId, nodeId }, ct);

    [McpServerTool(Name = "get_cleanup_scan_summary", Title = "获取垃圾清理扫描汇总", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("获取指定 cleanupScanId 的 1 档建议 / 2 档按需 / 3 档谨慎可回收空间统计。")]
    public Task<string> GetCleanupScanSummaryAsync(
        [Description("垃圾清理扫描快照 GUID。")] string cleanupScanId,
        CancellationToken ct = default) =>
        ForwardAsync("get_cleanup_scan_summary", new { cleanupScanId }, ct);

    [McpServerTool(Name = "list_cleanup_items", Title = "列出垃圾清理命中规则", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("分页列出垃圾清理扫描命中的内置规则、所属档位、可释放大小、进程占用状态与代价说明。")]
    public Task<string> ListCleanupItemsAsync(
        [Description("垃圾清理扫描快照 GUID。")] string cleanupScanId,
        [Description("可选档位筛选：Recommended / OnDemand / Caution。")] string? tier = null,
        [Description("分页游标（可选）。")] string? cursor = null,
        [Description("每页条数（默认 30，最大 50）。")] int pageSize = 30,
        CancellationToken ct = default) =>
        ForwardAsync("list_cleanup_items", new { cleanupScanId, tier, cursor, pageSize }, ct);

    [McpServerTool(Name = "get_cleanup_item_details", Title = "获取单条清理规则详情", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("查询指定 ruleId 的脱敏匹配路径统计、执行通道与风险说明。")]
    public Task<string> GetCleanupItemDetailsAsync(
        [Description("垃圾清理扫描快照 GUID。")] string cleanupScanId,
        [Description("内置清理规则 ID（来自 list_cleanup_items）。")] string ruleId,
        CancellationToken ct = default) =>
        ForwardAsync("get_cleanup_item_details", new { cleanupScanId, ruleId }, ct);

    // ==================== L3：暂存待迁移清单、提交建议、审阅弹窗与切页导流 ====================

    [McpServerTool(Name = "stage_migration_items", Title = "暂存目录至待迁移清单", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("将经 4 级安全策略复核的目录直接加入「待迁移清单」（标记来源为外部 MCP，绝不启动迁移；L3 项强制未勾选确认），可选自动运行只读安全预检。")]
    public Task<string> StageMigrationItemsAsync(
        [Description("磁盘扫描快照 GUID。")] string scanId,
        [Description("待暂存项列表，仅接受服务端 nodeId 与可选 targetCandidateId、reason。")] McpStageMigrationItemInput[] items,
        [Description("加入后是否立即运行只读安全预检（默认 true），返回每项 Ready/Blocked 状态。")] bool runPreflight = true,
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(scanId, out Guid parsedScanId) || parsedScanId == Guid.Empty)
        {
            return Task.FromResult(FormatLocalError(McpErrorCodes.InvalidArgument, "scanId 不是有效的 GUID。"));
        }
        return ForwardAsync("stage_migration_items", new McpStageMigrationRequest(parsedScanId, items, runPreflight), ct);
    }

    [McpServerTool(Name = "get_staged_migration_queue", Title = "查看当前待迁移清单", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("查询当前待迁移清单中的所有条目、来源标记、预检状态、L3 确认状态及总大小（路径已脱敏）。")]
    public Task<string> GetStagedMigrationQueueAsync(CancellationToken ct = default) =>
        ForwardAsync("get_staged_migration_queue", null, ct);

    [McpServerTool(Name = "remove_staged_migration_items", Title = "撤回 MCP 暂存的待迁移项", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("仅允许撤回由外部 MCP 暂存的待迁移清单条目，严禁删除用户手工勾选或内置 AI 加入的条目。")]
    public Task<string> RemoveStagedMigrationItemsAsync(
        [Description("要撤回的节点 nodeId 列表（可选）。")] int[]? nodeIds = null,
        [Description("是否清空全部外部 MCP 暂存项（默认 false）。")] bool removeAllMcpItems = false,
        CancellationToken ct = default) =>
        ForwardAsync("remove_staged_migration_items", new McpRemoveStagedMigrationRequest(nodeIds, removeAllMcpItems), ct);

    [McpServerTool(Name = "submit_migration_proposal", Title = "提交迁移建议至审阅收件箱", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("向建议收件箱提交结构化迁移建议（适用于需先弹出统一审阅窗让用户挑选或与清理建议联合展示的场景；绝不自动执行）。")]
    public Task<string> SubmitMigrationProposalAsync(
        [Description("幂等客户端请求 ID。")] string clientRequestId,
        [Description("磁盘扫描快照 GUID。")] string scanId,
        [Description("策略版本（来自 get_migration_policy 或 get_capabilities）。")] string policyVersion,
        [Description("迁移建议项列表。")] AiMigrationProposalItemInput[] items,
        CancellationToken ct = default)
    {
        if (!Guid.TryParse(scanId, out Guid parsedScanId) || parsedScanId == Guid.Empty)
        {
            return Task.FromResult(FormatLocalError(McpErrorCodes.InvalidArgument, "scanId 不是有效的 GUID。"));
        }
        var req = new AiMigrationProposalRequest(1, clientRequestId, parsedScanId, policyVersion, items);
        return ForwardAsync("submit_migration_proposal", req, ct);
    }

    [McpServerTool(Name = "get_proposal_status", Title = "查询建议收件箱状态", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("查询已提交建议的状态（Received / Reviewed / AdoptedToPlan / Dismissed / Invalidated）。")]
    public Task<string> GetProposalStatusAsync(
        [Description("建议批次 proposalId GUID。")] string proposalId,
        CancellationToken ct = default) =>
        ForwardAsync("get_proposal_status", new { proposalId }, ct);

    [McpServerTool(Name = "submit_cleanup_proposal", Title = "提交垃圾清理建议至审阅收件箱", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("提交内置清理规则建议（1/2/3 档）或规则外「AI 疑似残留」建议至收件箱；随后应调用 open_proposal_review 弹出统一审阅窗让用户核实并勾选，不直接改动主清理页复选框。")]
    public Task<string> SubmitCleanupProposalAsync(
        [Description("幂等客户端请求 ID。")] string clientRequestId,
        [Description("策略版本（来自 get_capabilities）。")] string policyVersion,
        [Description("清理建议项列表（Kind 为 RuleMatched 或 AiSuspectedResidual）。")] AiCleanupProposalItemInput[] items,
        [Description("关联磁盘扫描快照 GUID（包含 AiSuspectedResidual 时必填）。")] string? scanId = null,
        [Description("关联垃圾清理扫描快照 GUID（包含 RuleMatched 时必填）。")] string? cleanupScanId = null,
        CancellationToken ct = default)
    {
        Guid? parsedScan = Guid.TryParse(scanId, out Guid s) && s != Guid.Empty ? s : null;
        Guid? parsedCleanup = Guid.TryParse(cleanupScanId, out Guid c) && c != Guid.Empty ? c : null;
        var req = new AiCleanupProposalRequest(1, clientRequestId, parsedScan, parsedCleanup, policyVersion, items);
        return ForwardAsync("submit_cleanup_proposal", req, ct);
    }

    [McpServerTool(Name = "open_proposal_review", Title = "弹出 AI 建议统一审阅与添加窗口", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("非模态弹出工具内的「AI 建议统一审阅与添加」窗口，集中展示提交的垃圾清理（1/2/3 档与 AI 疑似残留）和/或迁移建议（默认全不勾选，由用户勾选确认，绝不自动执行）。")]
    public Task<string> OpenProposalReviewAsync(
        [Description("要展示的 proposalId GUID 列表；留空则汇总当前收件箱全部有效建议。")] string[]? proposalIds = null,
        [Description("可选自定义审阅窗口标题。")] string? title = null,
        [Description("是否请求将窗口置顶前台（受主程序用户权限开关约束，默认 false）。")] bool bringToFront = false,
        CancellationToken ct = default)
    {
        Guid[]? parsedIds = proposalIds is { Length: > 0 }
            ? proposalIds.Select(s => Guid.TryParse(s, out Guid g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToArray()
            : null;
        return ForwardAsync("open_proposal_review", new McpOpenProposalReviewRequest(parsedIds, title, bringToFront), ct);
    }

    [McpServerTool(Name = "navigate_to_confirmation", Title = "引导跳转至待确认页面", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("将主程序切换至白名单内的待确认页面供用户核对与手动执行（target 仅支持 migration_queue、cleanup_rules、cleanup_ai_residual、disk_scan_tree、backup_center、quarantine；执行中或有模态窗时自动拒绝）。")]
    public Task<string> NavigateToConfirmationAsync(
        [Description("目标页面白名单：migration_queue | cleanup_rules | cleanup_ai_residual | disk_scan_tree | backup_center | quarantine。")] string target,
        [Description("可选：disk_scan_tree 定位节点时的 scanId。")] string? scanId = null,
        [Description("可选：disk_scan_tree 定位节点时的 nodeId。")] int? nodeId = null,
        [Description("可选：cleanup_rules 定位规则时的 ruleId。")] string? ruleId = null,
        [Description("是否请求将主窗口置顶前台（受主程序用户权限开关约束，默认 false）。")] bool bringToFront = false,
        CancellationToken ct = default)
    {
        Guid? parsedScan = Guid.TryParse(scanId, out Guid s) && s != Guid.Empty ? s : null;
        return ForwardAsync("navigate_to_confirmation", new McpNavigateRequest(target, parsedScan, nodeId, ruleId, bringToFront), ct);
    }

    private async Task<string> ForwardAsync(string method, object? parameters, CancellationToken ct)
    {
        McpIpcResponse response = await _client.InvokeAsync(method, parameters, ct).ConfigureAwait(false);
        if (response.Ok)
        {
            return response.Result.HasValue
                ? JsonSerializer.Serialize(response.Result.Value, PrettyJson)
                : "{}";
        }

        return FormatLocalError(
            response.ErrorCode ?? McpErrorCodes.InternalError,
            response.ErrorMessage ?? "本地 MCP 调用失败。");
    }

    private static string FormatLocalError(string errorCode, string message) =>
        JsonSerializer.Serialize(new
        {
            ok = false,
            errorCode,
            errorMessage = message
        }, PrettyJson);
}
