using System.Buffers;
using System.Text;
using System.Text.Json;
using MigrationCore.Models.Mcp;
using MigrationCore.Services.Mcp;

namespace MoveFolder.McpBridge;

/// <summary>
/// 零反射 NativeAOT 本地 MCP 工具白名单注册与分发器：
/// 1. 仅暴露 24 个显式白名单工具，全部标注 destructiveHint=false；
/// 2. 物理红线：本类不注册、不引用任何迁移执行、清理执行、隔离执行、删除文件、还原或命令执行接口；
/// 3. 所有 JSON 读写均使用 Utf8JsonWriter / JsonDocument 与源生成上下文，0 反射、0 裁剪告警。
/// </summary>
public sealed class DirectoryMigrationMcpTools
{
    public const string ServerName = "shiftspace";
    public const string ServerInstructions =
        "清移空间助手（ShiftSpace）本地 MCP 服务（Windows 空间分析、安全清理与无感迁移，物理零执行权）。\n" +
        "标准工作流：\n" +
        "1. 磁盘迁移：先调用 get_capabilities / get_system_environment / start_disk_scan（可复用缓存或轮询 get_scan_job_status），再钻取 list_migration_candidates / list_directory_children；形成方案后调用 stage_migration_items 直接暂存至待迁移清单并自动预检，最后调用 navigate_to_confirmation(target='migration_queue') 引导用户确认。\n" +
        "2. 垃圾清理：先调用 start_cleanup_scan，再用 get_cleanup_scan_summary / list_cleanup_items / get_cleanup_item_details 分析；形成建议后调用 submit_cleanup_proposal，再调用 open_proposal_review 弹出「AI 建议统一审阅与添加」窗口由用户勾选确认（严禁直接改动主清理页复选框）。\n" +
        "3. 混合方案：可同时调用 submit_migration_proposal 与 submit_cleanup_proposal，再调用 open_proposal_review 在同一审阅窗口集中呈现。\n" +
        "安全红线：本服务绝不执行迁移、清理、隔离、删除或命令行操作，也不读取磁盘文件内容；在处理磁盘空间诊断、垃圾清理或目录迁移任务时，客户端 Agent 亦严禁绕过本工具调用 PowerShell / CMD / Shell 或其他本地文件工具自行清理、删除、移动文件或创建符号链接（此约束仅针对磁盘清理与目录迁移任务，不影响用户在当前代码或项目工作区内的正常开发与文件操作）；所有磁盘清理与迁移写盘操作均须用户在清移空间助手界面人工核对后手动触发。";

    private sealed record ToolSpec(
        string Name,
        string Title,
        string Description,
        bool ReadOnly,
        bool Idempotent,
        string InputSchemaJson);

    private static readonly ToolSpec[] Tools =
    [
        // ==================== L1：能力与环境发现 ====================
        new(
            "get_capabilities",
            "获取能力与权限边界",
            "查询本地 MCP 协议版本、当前用户开启的权限开关、主程序忙碌状态、可用工具列表以及永久禁用的破坏性能力红线。",
            ReadOnly: true,
            Idempotent: true,
            """{"type":"object","properties":{}}"""),

        new(
            "get_system_environment",
            "获取本机磁盘与环境态势",
            "查询本机各固定磁盘容量、剩余空间、系统盘标识、推荐迁移目标候选卷（targetCandidateId）以及已有备份与隔离区摘要。",
            ReadOnly: true,
            Idempotent: true,
            """{"type":"object","properties":{}}"""),

        new(
            "get_migration_policy",
            "获取安全准入策略",
            "查询只读的 L0–L3 迁移安全准入策略版本与永久保护类别说明（不可修改）。",
            ReadOnly: true,
            Idempotent: true,
            """{"type":"object","properties":{}}"""),

        // ==================== L2：受控只读扫描 ====================
        new(
            "start_disk_scan",
            "触发单盘只读扫描",
            "触发指定本机固定盘的只读高速扫描（默认优先复用有效会话缓存；若超过 waitSeconds 仍在扫描，则返回 jobId 供 get_scan_job_status 轮询）。",
            ReadOnly: true,
            Idempotent: false,
            """
            {
              "type": "object",
              "properties": {
                "driveRoot": { "type": "string", "description": "要扫描的本机固定盘根目录，例如 C:\\ 或 D:\\（仅支持盘符根目录，禁止 UNC 或子路径）。" },
                "forceRescan": { "type": "boolean", "default": false, "description": "是否强制忽略有效缓存重新扫描，默认 false。" },
                "waitSeconds": { "type": "integer", "default": 8, "description": "同步等待扫描完成的最长秒数（0~30，默认 8 秒）；超时将转为后台异步返回 jobId。" }
              },
              "required": ["driveRoot"]
            }
            """),

        new(
            "start_cleanup_scan",
            "触发全盘只读垃圾清理扫描",
            "触发全盘只读垃圾清理规则扫描（检测 1/2/3 档内置清理项及跨盘缓存，绝不删除任何文件；超时返回 jobId 供轮询）。",
            ReadOnly: true,
            Idempotent: false,
            """
            {
              "type": "object",
              "properties": {
                "waitSeconds": { "type": "integer", "default": 8, "description": "同步等待扫描完成的最长秒数（0~30，默认 8 秒）；超时转为后台异步返回 jobId。" }
              }
            }
            """),

        new(
            "get_scan_job_status",
            "查询只读扫描任务进度",
            "根据 start_disk_scan 或 start_cleanup_scan 返回的 jobId 查询实时进度、状态及完成后的 scanId / cleanupScanId。",
            ReadOnly: true,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "jobId": { "type": "string", "description": "扫描任务 ID。" }
              },
              "required": ["jobId"]
            }
            """),

        new(
            "cancel_scan_job",
            "取消只读扫描任务",
            "取消指定 jobId 对应的 MCP 只读扫描任务（非破坏性）。",
            ReadOnly: false,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "jobId": { "type": "string", "description": "扫描任务 ID。" }
              },
              "required": ["jobId"]
            }
            """),

        // ==================== L1：扫描结果只读钻取 ====================
        new(
            "list_scans",
            "列出已授权磁盘扫描快照",
            "列出当前会话已授权的脱敏磁盘扫描快照摘要。",
            ReadOnly: true,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "cursor": { "type": ["string", "null"], "default": null, "description": "分页游标（可选）。" },
                "pageSize": { "type": "integer", "default": 20, "description": "每页条数（默认 20，最大 50）。" }
              }
            }
            """),

        new(
            "get_scan_summary",
            "获取磁盘扫描快照摘要",
            "获取指定 scanId 的容量概览、顶层热点大目录、L1/L2/L3 候选统计以及合法目标候选卷（targetCandidateId）。",
            ReadOnly: true,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "scanId": { "type": "string", "description": "磁盘扫描快照 GUID。" }
              },
              "required": ["scanId"]
            }
            """),

        new(
            "list_directory_children",
            "钻取目录子节点",
            "按服务端 nodeId 分页列出指定目录的脱敏子目录与大小统计（不读取文件内容）；其中 lastWriteUtc 为目录项自身修改时间（原地写文件不会更新），latestFileLastWriteUtc 为子树内文件最新修改时间（判断近期写入活跃度以 latestFileLastWriteUtc 为准）。",
            ReadOnly: true,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "scanId": { "type": "string", "description": "磁盘扫描快照 GUID。" },
                "nodeId": { "type": "integer", "description": "父目录节点 ID（根目录通常为 0 或 get_scan_summary 返回的 rootNodeId）。" },
                "cursor": { "type": ["string", "null"], "default": null, "description": "分页游标（可选）。" },
                "pageSize": { "type": "integer", "default": 30, "description": "每页条数（默认 30，最大 50）。" },
                "minSizeMb": { "type": "integer", "default": 0, "description": "最小目录体积过滤阈值（MB，默认 0）。" }
              },
              "required": ["scanId", "nodeId"]
            }
            """),

        new(
            "list_migration_candidates",
            "列出安全迁移候选目录",
            "列出经本地 4 级安全策略筛选的迁移候选目录（含应用归属、L1/L2/L3 等级和占用口径）。",
            ReadOnly: true,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "scanId": { "type": "string", "description": "磁盘扫描快照 GUID。" },
                "cursor": { "type": ["string", "null"], "default": null, "description": "分页游标（可选）。" },
                "pageSize": { "type": "integer", "default": 30, "description": "每页条数（默认 30，最大 50）。" },
                "parentNodeId": { "type": ["integer", "null"], "default": null, "description": "可选父目录 nodeId，用于限定子树范围。" }
              },
              "required": ["scanId"]
            }
            """),

        new(
            "get_candidate_details",
            "获取候选目录详情",
            "查询单个目录节点的详细策略裁决、应用归属依据、硬链接/重解析点风险与推荐目标。",
            ReadOnly: true,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "scanId": { "type": "string", "description": "磁盘扫描快照 GUID。" },
                "nodeId": { "type": "integer", "description": "目录节点 ID。" }
              },
              "required": ["scanId", "nodeId"]
            }
            """),

        new(
            "inspect_unknown_directory_metadata",
            "查看未知目录脱敏元数据画像",
            "针对非永久排除区目录返回浅层子目录名、Top 扩展名分布、文件数、目录自身修改时间（directoryLastWriteUtc）、子树最新文件修改时间（latestFileLastWriteUtc）与修改时间桶，严禁读取文件内容。",
            ReadOnly: true,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "scanId": { "type": "string", "description": "磁盘扫描快照 GUID。" },
                "nodeId": { "type": "integer", "description": "目录节点 ID。" }
              },
              "required": ["scanId", "nodeId"]
            }
            """),

        new(
            "get_cleanup_scan_summary",
            "获取垃圾清理扫描汇总",
            "获取指定 cleanupScanId 的 1 档建议 / 2 档按需 / 3 档谨慎可回收空间统计。",
            ReadOnly: true,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "cleanupScanId": { "type": "string", "description": "垃圾清理扫描快照 GUID。" }
              },
              "required": ["cleanupScanId"]
            }
            """),

        new(
            "list_cleanup_items",
            "列出垃圾清理命中规则",
            "分页列出垃圾清理扫描命中的内置规则、所属档位、可释放大小、进程占用状态与代价说明。",
            ReadOnly: true,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "cleanupScanId": { "type": "string", "description": "垃圾清理扫描快照 GUID。" },
                "tier": { "type": ["string", "null"], "default": null, "description": "可选档位筛选：Recommended / OnDemand / Caution。" },
                "cursor": { "type": ["string", "null"], "default": null, "description": "分页游标（可选）。" },
                "pageSize": { "type": "integer", "default": 30, "description": "每页条数（默认 30，最大 50）。" }
              },
              "required": ["cleanupScanId"]
            }
            """),

        new(
            "get_cleanup_item_details",
            "获取单条清理规则详情",
            "查询指定 ruleId 的脱敏匹配路径统计、执行通道与风险说明。",
            ReadOnly: true,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "cleanupScanId": { "type": "string", "description": "垃圾清理扫描快照 GUID。" },
                "ruleId": { "type": "string", "description": "内置清理规则 ID（来自 list_cleanup_items）。" }
              },
              "required": ["cleanupScanId", "ruleId"]
            }
            """),

        // ==================== L3：暂存待迁移清单、提交建议、审阅弹窗与切页导流 ====================
        new(
            "stage_migration_items",
            "暂存目录至待迁移清单",
            "将经 4 级安全策略复核的目录直接加入「待迁移清单」（标记来源为外部 MCP，绝不启动迁移；L3 项强制未勾选确认），可选自动运行只读安全预检。",
            ReadOnly: false,
            Idempotent: false,
            """
            {
              "type": "object",
              "properties": {
                "scanId": { "type": "string", "description": "磁盘扫描快照 GUID。" },
                "items": {
                  "type": "array",
                  "description": "待暂存项列表，仅接受服务端 nodeId 与可选 targetCandidateId、reason。",
                  "items": {
                    "type": "object",
                    "properties": {
                      "nodeId": { "type": "integer" },
                      "targetCandidateId": { "type": ["string", "null"], "default": null },
                      "reason": { "type": ["string", "null"], "default": null }
                    },
                    "required": ["nodeId"]
                  }
                },
                "runPreflight": { "type": "boolean", "default": true, "description": "加入后是否立即运行只读安全预检（默认 true），返回每项 Ready/Blocked 状态。" }
              },
              "required": ["scanId", "items"]
            }
            """),

        new(
            "get_staged_migration_queue",
            "查看当前待迁移清单",
            "查询当前待迁移清单中的所有条目、来源标记、预检状态、L3 确认状态及总大小（路径已脱敏）。",
            ReadOnly: true,
            Idempotent: true,
            """{"type":"object","properties":{}}"""),

        new(
            "remove_staged_migration_items",
            "撤回 MCP 暂存的待迁移项",
            "仅允许撤回由外部 MCP 暂存的待迁移清单条目，严禁删除用户手工勾选或内置 AI 加入的条目。",
            ReadOnly: false,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "nodeIds": { "type": ["array", "null"], "items": { "type": "integer" }, "default": null, "description": "要撤回的节点 nodeId 列表（可选）。" },
                "removeAllMcpItems": { "type": "boolean", "default": false, "description": "是否清空全部外部 MCP 暂存项（默认 false）。" }
              }
            }
            """),

        new(
            "submit_migration_proposal",
            "提交迁移建议至审阅收件箱",
            "向建议收件箱提交结构化迁移建议（适用于需先弹出统一审阅窗让用户挑选或与清理建议联合展示的场景；绝不自动执行）。",
            ReadOnly: false,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "clientRequestId": { "type": "string", "description": "幂等客户端请求 ID。" },
                "scanId": { "type": "string", "description": "磁盘扫描快照 GUID。" },
                "policyVersion": { "type": "string", "description": "策略版本（来自 get_migration_policy 或 get_capabilities）。" },
                "items": {
                  "type": "array",
                  "description": "迁移建议项列表。",
                  "items": {
                    "type": "object",
                    "properties": {
                      "nodeId": { "type": "integer", "description": "待迁移目录节点整数 ID（必须取自扫描工具返回的真实 nodeId）。" },
                      "targetCandidateId": { "type": ["string", "null"], "default": null, "description": "可选：服务端颁发的迁移目标卷 ID（取自 targetCandidates[].targetCandidateId，如 'target-vol-d'）；NativeGuideAdvisory 或无目标盘时可省略或传 null，服务端会自动匹配推荐目标卷。" },
                      "priority": { "type": "integer", "default": 1, "description": "优先级整数（1～99，数字越小越优先，默认 1）。" },
                      "reason": { "type": "string", "default": "", "description": "简明中文迁移或诊断理由。" },
                      "compatibilityNotes": { "type": ["string", "null"], "default": null, "description": "可选：兼容性注意事项或需提前关闭的进程提示。" },
                      "suggestedCategory": { "type": ["string", "null"], "default": null, "description": "可选分类：'Migration'（默认，符号链接迁移建议）/ 'NativeGuideAdvisory'（L2 厂商原生迁移引导，不加入符号链接清单）/ 'SuspectedCacheAdvisory'（疑似缓存只读诊断提示）。" }
                    },
                    "required": ["nodeId"]
                  }
                }
              },
              "required": ["clientRequestId", "scanId", "policyVersion", "items"]
            }
            """),

        new(
            "get_proposal_status",
            "查询建议收件箱状态",
            "查询已提交建议的状态（Received / Reviewed / AdoptedToPlan / Dismissed / Invalidated）。",
            ReadOnly: true,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "proposalId": { "type": "string", "description": "建议批次 proposalId GUID。" }
              },
              "required": ["proposalId"]
            }
            """),

        new(
            "submit_cleanup_proposal",
            "提交垃圾清理建议至审阅收件箱",
            "提交内置清理规则建议（1/2/3 档）或规则外「AI 疑似残留」建议至收件箱；随后应调用 open_proposal_review 弹出统一审阅窗让用户核实并勾选，不直接改动主清理页复选框。注意：Docker / WSL2 / 虚拟机虚拟磁盘（含 .vhdx/.vhd/.vmdk/.vdi/.qcow2）与个人/模型/凭据目录受永久排除区硬拦截，严禁作为 AiSuspectedResidual 提交，请在回复中给出官方原生核实与清理命令（如 wsl --list -v / docker system prune）。",
            ReadOnly: false,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "clientRequestId": { "type": "string", "description": "幂等客户端请求 ID。" },
                "policyVersion": { "type": "string", "description": "策略版本（来自 get_capabilities）。" },
                "items": {
                  "type": "array",
                  "description": "清理建议项列表（Kind 为 RuleMatched 或 AiSuspectedResidual）。",
                  "items": {
                    "type": "object",
                    "properties": {
                      "kind": { "type": "string", "default": "", "description": "建议类型：'RuleMatched'（内置垃圾清理规则排序/解读，须填 ruleId）或 'AiSuspectedResidual'（规则外疑似旧缓存/卸载残留/废弃构建目录隔离候选，须填 nodeId；严禁用于 Docker/WSL/虚拟机磁盘）；可省略，将按 ruleId/nodeId 自动推断。" },
                      "ruleId": { "type": ["string", "null"], "default": null, "description": "内置清理规则 ID（取自 list_cleanup_items 返回的 ruleId，如 'sys-temp-24h'）；kind='RuleMatched' 时必填，提交疑似残留时省略或传 null。" },
                      "nodeId": { "type": ["integer", "null"], "default": null, "description": "磁盘扫描目录节点整数 ID（取自磁盘扫描工具返回的 nodeId）；kind='AiSuspectedResidual' 时必填，提交内置规则时省略或传 null。" },
                      "suggestedAction": { "type": ["string", "null"], "default": "QuarantineSameVolume", "description": "建议动作（可选）：'QuarantineSameVolume'（默认，同卷隔离）或 'RuleReviewOnly'；服务端强制受限，禁止永久删除。" },
                      "priority": { "type": "integer", "default": 1, "description": "优先级整数（1～99，数字越小越优先，默认 1）。" },
                      "reason": { "type": "string", "default": "", "description": "简明中文推荐或风险解读理由。" },
                      "riskWarning": { "type": ["string", "null"], "default": null, "description": "可选：风险提示或人工核实要点。" }
                    }
                  }
                },
                "scanId": { "type": ["string", "null"], "default": null, "description": "关联磁盘扫描快照 GUID（包含 AiSuspectedResidual 时必填）。" },
                "cleanupScanId": { "type": ["string", "null"], "default": null, "description": "关联垃圾清理扫描快照 GUID（包含 RuleMatched 时必填）。" }
              },
              "required": ["clientRequestId", "policyVersion", "items"]
            }
            """),

        new(
            "open_proposal_review",
            "弹出 AI 建议统一审阅与添加窗口",
            "非模态弹出工具内的「AI 建议统一审阅与添加」窗口，集中展示提交的垃圾清理（1/2/3 档与 AI 疑似残留）和/或迁移建议（默认全不勾选，由用户勾选确认，绝不自动执行）。",
            ReadOnly: false,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "proposalIds": { "type": ["array", "null"], "items": { "type": "string" }, "default": null, "description": "要展示的 proposalId GUID 列表；留空则汇总当前收件箱全部有效建议。" },
                "title": { "type": ["string", "null"], "default": null, "description": "可选自定义审阅窗口标题。" },
                "bringToFront": { "type": "boolean", "default": false, "description": "是否请求将窗口置顶前台（受主程序用户权限开关约束，默认 false）。" }
              }
            }
            """),

        new(
            "navigate_to_confirmation",
            "引导跳转至待确认页面",
            "将主程序切换至白名单内的待确认页面供用户核对与手动执行（target 仅支持 migration_queue、cleanup_rules、cleanup_ai_residual、disk_scan_tree、backup_center、quarantine；执行中或有模态窗时自动拒绝）。",
            ReadOnly: false,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "target": { "type": "string", "description": "目标页面白名单：migration_queue | cleanup_rules | cleanup_ai_residual | disk_scan_tree | backup_center | quarantine。" },
                "scanId": { "type": ["string", "null"], "default": null, "description": "可选：disk_scan_tree 定位节点时的 scanId。" },
                "nodeId": { "type": ["integer", "null"], "default": null, "description": "可选：disk_scan_tree 定位节点时的 nodeId。" },
                "ruleId": { "type": ["string", "null"], "default": null, "description": "可选：cleanup_rules 定位规则时的 ruleId。" },
                "bringToFront": { "type": "boolean", "default": false, "description": "是否请求将主窗口置顶前台（受主程序用户权限开关约束，默认 false）。" }
              },
              "required": ["target"]
            }
            """)
    ];

    private static readonly HashSet<string> WhitelistedNames = new(
        Tools.Select(t => t.Name),
        StringComparer.Ordinal);

    private readonly McpNamedPipeClient _client;

    public DirectoryMigrationMcpTools(McpNamedPipeClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public static bool IsWhitelisted(string name) => WhitelistedNames.Contains(name);

    public static void WriteToolsListResult(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("tools");
        writer.WriteStartArray();

        foreach (ToolSpec tool in Tools)
        {
            writer.WriteStartObject();
            writer.WriteString("name", tool.Name);
            writer.WriteString("title", tool.Title);
            writer.WriteString("description", tool.Description);
            writer.WritePropertyName("inputSchema");
            using (JsonDocument schemaDoc = JsonDocument.Parse(tool.InputSchemaJson))
            {
                schemaDoc.RootElement.WriteTo(writer);
            }

            writer.WritePropertyName("annotations");
            writer.WriteStartObject();
            writer.WriteString("title", tool.Title);
            writer.WriteBoolean("destructiveHint", false);
            writer.WriteBoolean("idempotentHint", tool.Idempotent);
            writer.WriteBoolean("openWorldHint", false);
            writer.WriteBoolean("readOnlyHint", tool.ReadOnly);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public async Task<string> InvokeToolAsync(string toolName, JsonElement? arguments, CancellationToken ct)
    {
        if (!IsWhitelisted(toolName))
        {
            return FormatLocalError(
                McpErrorCodes.UnsupportedMethod,
                $"工具「{toolName}」不在本地 MCP 白名单内；本服务物理零执行权，禁止迁移/清理/删除/命令执行。");
        }

        JsonElement? normalizedParams;
        switch (toolName)
        {
            case "get_capabilities":
            case "get_system_environment":
            case "get_migration_policy":
            case "get_staged_migration_queue":
                normalizedParams = null;
                break;

            case "stage_migration_items":
                if (!TryRequireValidGuid(arguments, "scanId", out Guid stageScanId))
                {
                    return FormatLocalError(McpErrorCodes.InvalidArgument, "scanId 不是有效的 GUID。");
                }
                normalizedParams = BuildNormalizedStageRequest(arguments, stageScanId);
                break;

            case "submit_migration_proposal":
                if (!TryRequireValidGuid(arguments, "scanId", out Guid propScanId))
                {
                    return FormatLocalError(McpErrorCodes.InvalidArgument, "scanId 不是有效的 GUID。");
                }
                normalizedParams = BuildNormalizedMigrationProposal(arguments, propScanId);
                break;

            case "submit_cleanup_proposal":
                normalizedParams = BuildNormalizedCleanupProposal(arguments);
                break;

            case "open_proposal_review":
                normalizedParams = BuildNormalizedOpenProposalReview(arguments);
                break;

            case "navigate_to_confirmation":
                normalizedParams = BuildNormalizedNavigate(arguments);
                break;

            default:
                normalizedParams = arguments is { ValueKind: JsonValueKind.Object } ? arguments : null;
                break;
        }

        McpIpcResponse response = await _client.InvokeRawAsync(toolName, normalizedParams, ct).ConfigureAwait(false);
        if (response.Ok)
        {
            return response.Result.HasValue
                ? FormatPrettyElement(response.Result.Value)
                : "{}";
        }

        return FormatLocalError(
            response.ErrorCode ?? McpErrorCodes.InternalError,
            response.ErrorMessage ?? "本地 MCP 调用失败。");
    }

    private static JsonElement BuildNormalizedStageRequest(JsonElement? args, Guid scanId)
    {
        return BuildJsonElement(w =>
        {
            w.WriteStartObject();
            w.WriteString("scanId", scanId);
            WritePropertyOrEmptyArray(w, args, "items");
            w.WriteBoolean("runPreflight", GetBoolOrDefault(args, "runPreflight", defaultValue: true));
            w.WriteEndObject();
        });
    }

    private static JsonElement BuildNormalizedMigrationProposal(JsonElement? args, Guid scanId)
    {
        return BuildJsonElement(w =>
        {
            w.WriteStartObject();
            w.WriteNumber("schemaVersion", 1);
            w.WriteString("clientRequestId", GetStringOrDefault(args, "clientRequestId") ?? string.Empty);
            w.WriteString("scanId", scanId);
            w.WriteString("policyVersion", GetStringOrDefault(args, "policyVersion") ?? string.Empty);
            WritePropertyOrEmptyArray(w, args, "items");
            w.WriteEndObject();
        });
    }

    private static JsonElement BuildNormalizedCleanupProposal(JsonElement? args)
    {
        Guid? scanId = TryGetOptionalGuid(args, "scanId");
        Guid? cleanupScanId = TryGetOptionalGuid(args, "cleanupScanId");
        return BuildJsonElement(w =>
        {
            w.WriteStartObject();
            w.WriteNumber("schemaVersion", 1);
            w.WriteString("clientRequestId", GetStringOrDefault(args, "clientRequestId") ?? string.Empty);
            if (scanId.HasValue) w.WriteString("scanId", scanId.Value); else w.WriteNull("scanId");
            if (cleanupScanId.HasValue) w.WriteString("cleanupScanId", cleanupScanId.Value); else w.WriteNull("cleanupScanId");
            w.WriteString("policyVersion", GetStringOrDefault(args, "policyVersion") ?? string.Empty);
            WritePropertyOrEmptyArray(w, args, "items");
            w.WriteEndObject();
        });
    }

    private static JsonElement BuildNormalizedOpenProposalReview(JsonElement? args)
    {
        var validIds = new List<Guid>();
        if (TryGetProperty(args, "proposalIds", out JsonElement idsEl) && idsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in idsEl.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String
                    && Guid.TryParse(item.GetString(), out Guid parsed)
                    && parsed != Guid.Empty)
                {
                    validIds.Add(parsed);
                }
            }
        }

        string? title = GetStringOrDefault(args, "title");
        bool bringToFront = GetBoolOrDefault(args, "bringToFront", defaultValue: false);

        return BuildJsonElement(w =>
        {
            w.WriteStartObject();
            if (validIds.Count > 0)
            {
                w.WritePropertyName("proposalIds");
                w.WriteStartArray();
                foreach (Guid g in validIds)
                {
                    w.WriteStringValue(g);
                }
                w.WriteEndArray();
            }
            else
            {
                w.WriteNull("proposalIds");
            }

            if (title is not null) w.WriteString("title", title); else w.WriteNull("title");
            w.WriteBoolean("bringToFront", bringToFront);
            w.WriteEndObject();
        });
    }

    private static JsonElement BuildNormalizedNavigate(JsonElement? args)
    {
        string target = GetStringOrDefault(args, "target") ?? string.Empty;
        Guid? scanId = TryGetOptionalGuid(args, "scanId");
        int? nodeId = TryGetOptionalInt(args, "nodeId");
        string? ruleId = GetStringOrDefault(args, "ruleId");
        bool bringToFront = GetBoolOrDefault(args, "bringToFront", defaultValue: false);

        return BuildJsonElement(w =>
        {
            w.WriteStartObject();
            w.WriteString("target", target);
            if (scanId.HasValue) w.WriteString("scanId", scanId.Value); else w.WriteNull("scanId");
            if (nodeId.HasValue) w.WriteNumber("nodeId", nodeId.Value); else w.WriteNull("nodeId");
            if (ruleId is not null) w.WriteString("ruleId", ruleId); else w.WriteNull("ruleId");
            w.WriteBoolean("bringToFront", bringToFront);
            w.WriteEndObject();
        });
    }

    private static bool TryRequireValidGuid(JsonElement? args, string propertyName, out Guid value)
    {
        value = Guid.Empty;
        string? raw = GetStringOrDefault(args, propertyName);
        return !string.IsNullOrWhiteSpace(raw) && Guid.TryParse(raw, out value) && value != Guid.Empty;
    }

    private static Guid? TryGetOptionalGuid(JsonElement? args, string propertyName)
    {
        string? raw = GetStringOrDefault(args, propertyName);
        return !string.IsNullOrWhiteSpace(raw) && Guid.TryParse(raw, out Guid g) && g != Guid.Empty ? g : null;
    }

    private static int? TryGetOptionalInt(JsonElement? args, string propertyName)
    {
        if (TryGetProperty(args, propertyName, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v))
        {
            return v;
        }
        return null;
    }

    private static string? GetStringOrDefault(JsonElement? args, string propertyName)
    {
        if (TryGetProperty(args, propertyName, out JsonElement el) && el.ValueKind == JsonValueKind.String)
        {
            return el.GetString();
        }
        return null;
    }

    private static bool GetBoolOrDefault(JsonElement? args, string propertyName, bool defaultValue)
    {
        if (TryGetProperty(args, propertyName, out JsonElement el))
        {
            if (el.ValueKind == JsonValueKind.True) return true;
            if (el.ValueKind == JsonValueKind.False) return false;
        }
        return defaultValue;
    }

    private static void WritePropertyOrEmptyArray(Utf8JsonWriter writer, JsonElement? args, string propertyName)
    {
        writer.WritePropertyName(propertyName);
        if (TryGetProperty(args, propertyName, out JsonElement el) && el.ValueKind == JsonValueKind.Array)
        {
            el.WriteTo(writer);
        }
        else
        {
            writer.WriteStartArray();
            writer.WriteEndArray();
        }
    }

    private static bool TryGetProperty(JsonElement? args, string name, out JsonElement value)
    {
        if (args is { ValueKind: JsonValueKind.Object } obj)
        {
            if (obj.TryGetProperty(name, out value))
            {
                return true;
            }
            foreach (JsonProperty prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static JsonElement BuildJsonElement(Action<Utf8JsonWriter> writeAction)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writeAction(writer);
        }
        using JsonDocument doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    private static string FormatPrettyElement(JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            element.WriteTo(writer);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string FormatLocalError(string errorCode, string message)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", false);
            writer.WriteString("errorCode", errorCode);
            writer.WriteString("errorMessage", message);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
