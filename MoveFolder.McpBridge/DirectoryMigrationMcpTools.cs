using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using MigrationCore.Models.Mcp;
using MigrationCore.Services.Ai;
using MigrationCore.Services.Mcp;

namespace MoveFolder.McpBridge;

/// <summary>
/// 零反射 NativeAOT 本地 MCP 工具白名单注册与分发器：
/// 1. 默认启用渐进式 3 工具路由代理模式（shiftspace_init / shiftspace_query / shiftspace_propose），
///    常驻 tools/list + instructions 仅约 550~760 tokens；支持 --tools=full 兼容原有 24 个独立工具；
/// 2. 物理红线：本类不注册、不引用任何迁移执行、清理执行、隔离执行、删除文件、还原或命令执行接口，全部工具标注 destructiveHint=false；
/// 3. 所有 JSON 读写均使用 Utf8JsonWriter / JsonDocument，并启用 CJK 免转义编码避免中文 \uXXXX 3 倍 Token 膨胀。
/// </summary>
public sealed class DirectoryMigrationMcpTools
{
    public const string ServerName = "shiftspace";
    public const string ServerInstructions = AiAnalysisGuidanceCatalog.McpUltraThinInstructions;

    public const string ToolInit = "shiftspace_init";
    public const string ToolQuery = "shiftspace_query";
    public const string ToolPropose = "shiftspace_propose";

    /// <summary>
    /// stdio JSON-RPC 永不嵌入 HTML，采用 UnsafeRelaxedJsonEscaping 保留中文、箭头、反引号与常用符号原样输出，
    /// 避免每个汉字或符号膨胀为 6 字符 \uXXXX 浪费调用期 Token。
    /// </summary>
    public static readonly JavaScriptEncoder CjkFriendlyEncoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;

    public static readonly JsonWriterOptions CompactWriterOptions = new()
    {
        Encoder = CjkFriendlyEncoder
    };

    public static readonly JsonWriterOptions PrettyWriterOptions = new()
    {
        Indented = true,
        Encoder = CjkFriendlyEncoder
    };

    private enum ActionBucket
    {
        Query = 0,
        Propose = 1
    }

    private sealed record ToolSpec(
        string Name,
        string Title,
        string Description,
        bool ReadOnly,
        bool Idempotent,
        string InputSchemaJson,
        ActionBucket Bucket = ActionBucket.Query,
        string Category = "all",
        string CompactParamsSummary = "{}");

    /// <summary>
    /// 默认渐进式暴露的 3 个轻量路由工具（常驻仅 ~380~520 tokens）。
    /// </summary>
    private static readonly ToolSpec[] CompactRoutingTools =
    [
        new(
            ToolInit,
            "初始化磁盘态势、分析准则与动作清单",
            "Windows C盘/磁盘空间满、存储不足、垃圾清理或大目录迁移任务的必调首步（只读）：一次返回权限边界、本机磁盘与历史备份/隔离区态势、核心分析准则及可用 action 参数清单。",
            ReadOnly: true,
            Idempotent: true,
            """{"type":"object","properties":{"section":{"type":"string","enum":["all","scan","cleanup","migration","report"],"default":"all","description":"按需返回动作与指南范围，默认 all；仅做纯只读报告时传 report。"}}}"""),

        new(
            ToolQuery,
            "执行只读扫描与目录钻取查询",
            "只读扫描与查询路由（绝不修改磁盘文件）：按 action 路由至 18 个白名单只读/扫描控制方法（如 start_disk_scan / get_scan_summary / list_directory_children / inspect_unknown_directory_metadata / start_cleanup_scan / list_cleanup_items）。先调 shiftspace_init 获取完整清单；传参有误时自动返回精确模板。",
            ReadOnly: true,
            Idempotent: false,
            """{"type":"object","properties":{"action":{"type":"string","description":"只读或扫描控制动作名（来自 shiftspace_init 的 shiftspace_query 列表）。"},"params":{"type":"object","description":"该动作的参数对象，无参时可省略。"}},"required":["action"]}"""),

        new(
            ToolPropose,
            "提交建议、暂存清单与审阅导流",
            "非破坏性建议、界面引导与受控唤醒路由（绝不自动执行迁移或删除）：按 action 路由至 7 个白名单方法（submit_migration_proposal / submit_cleanup_proposal / stage_migration_items / remove_staged_migration_items / open_proposal_review / navigate_to_confirmation / launch_host_app）。传参有误时自动返回精确模板。",
            ReadOnly: false,
            Idempotent: false,
            """{"type":"object","properties":{"action":{"type":"string","description":"建议、暂存、界面导流或启动主程序动作名（来自 shiftspace_init 的 shiftspace_propose 列表，或未运行时使用 launch_host_app）。"},"params":{"type":"object","description":"该动作的参数对象，无参时可省略。"}},"required":["action"]}""")
    ];

    /// <summary>
    /// 全部 24 个底层白名单动作契约（供 --tools=full 全量模式、shiftspace_init 清单下发与报错自愈 Schema 共用）。
    /// </summary>
    private static readonly ToolSpec[] FullTools =
    [
        // ==================== L1：能力与环境发现 ====================
        new(
            "get_capabilities",
            "获取能力与权限边界",
            "查询本地 MCP 协议版本、权限开关、忙碌态、核心分析准则与永久禁用的破坏性红线。",
            ReadOnly: true,
            Idempotent: true,
            """{"type":"object","properties":{}}""",
            ActionBucket.Query,
            "all",
            "{}"),

        new(
            "get_system_environment",
            "获取本机磁盘与环境态势",
            "诊断 Windows 磁盘/C盘满、空间不足、清理或大目录迁移时使用：查询各固定盘容量余量、系统盘与推荐 NTFS 目标卷（targetCandidateId）以及已有备份与隔离区摘要；首次请先调 get_capabilities 获取分析准则。",
            ReadOnly: true,
            Idempotent: true,
            """{"type":"object","properties":{}}""",
            ActionBucket.Query,
            "all",
            "{}"),

        new(
            "get_migration_policy",
            "获取完整安全策略与分析手册",
            "查询只读 L0–L3 迁移安全策略、分级粒度准则、官方原生清理命令库与五段式报告规范。",
            ReadOnly: true,
            Idempotent: true,
            """{"type":"object","properties":{}}""",
            ActionBucket.Query,
            "all",
            "{}"),

        // ==================== L2：受控只读扫描 ====================
        new(
            "start_disk_scan",
            "触发单盘只读扫描",
            "用于排查 Windows C盘/磁盘空间占用与大目录迁移：触发本机固定盘高速只读扫描（默认复用有效缓存，超时返回 jobId 供轮询）；首次请先调 get_capabilities。",
            ReadOnly: true,
            Idempotent: false,
            """
            {
              "type": "object",
              "properties": {
                "driveRoot": { "type": "string", "description": "本机固定盘根目录，如 C:\\ 或 D:\\（禁 UNC/子路径）。" },
                "forceRescan": { "type": "boolean", "default": false, "description": "是否忽略缓存重扫，默认 false。" },
                "waitSeconds": { "type": "integer", "default": 8, "description": "同步等待秒数（0~30，默认 8）。" }
              },
              "required": ["driveRoot"]
            }
            """,
            ActionBucket.Query,
            "scan",
            "{ driveRoot: 'C:\\\\', forceRescan?: false, waitSeconds?: 8 }"),

        new(
            "start_cleanup_scan",
            "触发全盘只读垃圾清理扫描",
            "用于 Windows 清理空间/清缓存诊断：触发全盘只读 1/2/3 档垃圾清理规则扫描（绝不删文件，超时返回 jobId）；首次请先调 get_capabilities。",
            ReadOnly: true,
            Idempotent: false,
            """
            {
              "type": "object",
              "properties": {
                "waitSeconds": { "type": "integer", "default": 8, "description": "同步等待秒数（0~30，默认 8）。" }
              }
            }
            """,
            ActionBucket.Query,
            "cleanup",
            "{ waitSeconds?: 8 }"),

        new(
            "get_scan_job_status",
            "查询只读扫描任务进度",
            "根据 jobId 查询磁盘或清理扫描实时进度及完成后的 scanId / cleanupScanId。",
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
            """,
            ActionBucket.Query,
            "scan",
            "{ jobId: string }"),

        new(
            "cancel_scan_job",
            "取消只读扫描任务",
            "取消指定 jobId 对应的只读扫描任务（非破坏性）。",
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
            """,
            ActionBucket.Query,
            "scan",
            "{ jobId: string }"),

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
                "cursor": { "type": ["string", "null"], "default": null, "description": "分页游标。" },
                "pageSize": { "type": "integer", "default": 20, "description": "每页条数（最大 50）。" }
              }
            }
            """,
            ActionBucket.Query,
            "scan",
            "{ cursor?: string, pageSize?: 20 }"),

        new(
            "get_scan_summary",
            "获取磁盘扫描快照摘要",
            "获取 scanId 的容量概览、顶层热点大目录、L1/L2/L3 候选统计与目标候选卷（targetCandidateId）。",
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
            """,
            ActionBucket.Query,
            "scan",
            "{ scanId: guid }"),

        new(
            "list_directory_children",
            "钻取目录子节点",
            "按 nodeId 分页列出脱敏子目录与大小（不读文件内容）；近期写入活跃度以 latestFileLastWriteUtc 为准。",
            ReadOnly: true,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "scanId": { "type": "string", "description": "磁盘扫描快照 GUID。" },
                "nodeId": { "type": "integer", "description": "父目录 nodeId（根目录通常为 0）。" },
                "cursor": { "type": ["string", "null"], "default": null, "description": "分页游标。" },
                "pageSize": { "type": "integer", "default": 30, "description": "每页条数（最大 50）。" },
                "minSizeMb": { "type": "integer", "default": 0, "description": "最小体积过滤（MB）。" }
              },
              "required": ["scanId", "nodeId"]
            }
            """,
            ActionBucket.Query,
            "scan",
            "{ scanId: guid, nodeId: int, pageSize?: 12, minSizeMb?: 50, cursor?: string }"),

        new(
            "list_migration_candidates",
            "列出安全迁移候选目录",
            "列出经 4 级安全策略筛选的迁移候选目录（含应用归属、L1/L2/L3 等级与占用口径）。",
            ReadOnly: true,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "scanId": { "type": "string", "description": "磁盘扫描快照 GUID。" },
                "cursor": { "type": ["string", "null"], "default": null, "description": "分页游标。" },
                "pageSize": { "type": "integer", "default": 30, "description": "每页条数（最大 50）。" },
                "parentNodeId": { "type": ["integer", "null"], "default": null, "description": "限定子树父 nodeId。" }
              },
              "required": ["scanId"]
            }
            """,
            ActionBucket.Query,
            "migration",
            "{ scanId: guid, pageSize?: 12, parentNodeId?: int, cursor?: string }"),

        new(
            "get_candidate_details",
            "获取候选目录详情",
            "查询单个目录节点的策略裁决、应用归属、硬链接/重解析点风险与推荐目标。",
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
            """,
            ActionBucket.Query,
            "migration",
            "{ scanId: guid, nodeId: int }"),

        new(
            "inspect_unknown_directory_metadata",
            "查看未知目录脱敏元数据画像",
            "针对非 L0 目录返回浅层子目录名、Top 扩展名、文件数、directoryLastWriteUtc 与 latestFileLastWriteUtc 时间桶（不读文件内容）。",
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
            """,
            ActionBucket.Query,
            "scan",
            "{ scanId: guid, nodeId: int }"),

        new(
            "get_cleanup_scan_summary",
            "获取垃圾清理扫描汇总",
            "获取 cleanupScanId 的 1 档建议 / 2 档按需 / 3 档谨慎估算可回收统计。",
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
            """,
            ActionBucket.Query,
            "cleanup",
            "{ cleanupScanId: guid }"),

        new(
            "list_cleanup_items",
            "列出垃圾清理命中规则",
            "分页列出命中的内置清理规则、档位、可释放大小、进程占用与代价说明。",
            ReadOnly: true,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "cleanupScanId": { "type": "string", "description": "垃圾清理扫描快照 GUID。" },
                "tier": { "type": ["string", "null"], "default": null, "description": "档位筛选：Recommended / OnDemand / Caution。" },
                "cursor": { "type": ["string", "null"], "default": null, "description": "分页游标。" },
                "pageSize": { "type": "integer", "default": 30, "description": "每页条数（最大 50）。" }
              },
              "required": ["cleanupScanId"]
            }
            """,
            ActionBucket.Query,
            "cleanup",
            "{ cleanupScanId: guid, tier?: 'Recommended'|'OnDemand'|'Caution', pageSize?: 30, cursor?: string }"),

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
                "ruleId": { "type": "string", "description": "内置清理规则 ID。" }
              },
              "required": ["cleanupScanId", "ruleId"]
            }
            """,
            ActionBucket.Query,
            "cleanup",
            "{ cleanupScanId: guid, ruleId: string }"),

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
            """,
            ActionBucket.Query,
            "all",
            "{ proposalId: guid }"),

        new(
            "get_staged_migration_queue",
            "查看当前待迁移清单",
            "查询当前待迁移清单中的条目、来源标记、预检状态、L3 确认状态及总大小。",
            ReadOnly: true,
            Idempotent: true,
            """{"type":"object","properties":{}}""",
            ActionBucket.Query,
            "migration",
            "{}"),

        // ==================== L3：暂存待迁移清单、提交建议、审阅弹窗与切页导流 ====================
        new(
            "stage_migration_items",
            "暂存目录至待迁移清单",
            "将安全复核后的目录暂存至「待迁移清单」（绝不启动迁移；L3 强制未勾选），可选自动预检。",
            ReadOnly: false,
            Idempotent: false,
            """
            {
              "type": "object",
              "properties": {
                "scanId": { "type": "string", "description": "磁盘扫描快照 GUID。" },
                "items": {
                  "type": "array",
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
                "runPreflight": { "type": "boolean", "default": true, "description": "是否立即跑只读预检，默认 true。" }
              },
              "required": ["scanId", "items"]
            }
            """,
            ActionBucket.Propose,
            "migration",
            "{ scanId: guid, items: [{ nodeId: int, targetCandidateId?: string, reason?: string }], runPreflight?: true }"),

        new(
            "remove_staged_migration_items",
            "撤回 MCP 暂存的待迁移项",
            "仅撤回由外部 MCP 暂存的待迁移条目，不删除用户手工或内置 AI 条目。",
            ReadOnly: false,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "nodeIds": { "type": ["array", "null"], "items": { "type": "integer" }, "default": null },
                "removeAllMcpItems": { "type": "boolean", "default": false }
              }
            }
            """,
            ActionBucket.Propose,
            "migration",
            "{ nodeIds?: int[], removeAllMcpItems?: false }"),

        new(
            "submit_migration_proposal",
            "提交迁移建议至审阅收件箱",
            "向收件箱提交结构化迁移建议（L2 必须设 suggestedCategory='NativeGuideAdvisory'；绝不自动执行）。",
            ReadOnly: false,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "clientRequestId": { "type": "string", "description": "幂等请求 ID。" },
                "scanId": { "type": "string", "description": "磁盘扫描快照 GUID。" },
                "policyVersion": { "type": "string", "description": "策略版本。" },
                "items": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": {
                      "nodeId": { "type": "integer" },
                      "targetCandidateId": { "type": ["string", "null"], "default": null },
                      "priority": { "type": "integer", "default": 1 },
                      "reason": { "type": "string", "default": "" },
                      "compatibilityNotes": { "type": ["string", "null"], "default": null },
                      "suggestedCategory": { "type": ["string", "null"], "default": null, "description": "Migration | NativeGuideAdvisory | SuspectedCacheAdvisory" }
                    },
                    "required": ["nodeId"]
                  }
                }
              },
              "required": ["clientRequestId", "scanId", "policyVersion", "items"]
            }
            """,
            ActionBucket.Propose,
            "migration",
            "{ clientRequestId: string, scanId: guid, policyVersion: string, items: [{ nodeId: int, targetCandidateId?: string, priority?: 1, reason?: string, compatibilityNotes?: string, suggestedCategory?: 'Migration'|'NativeGuideAdvisory'|'SuspectedCacheAdvisory' }] }"),

        new(
            "submit_cleanup_proposal",
            "提交垃圾清理建议至审阅收件箱",
            "提交内置规则（RuleMatched，填 ruleId）或规则外疑似残留（AiSuspectedResidual，填 nodeId，仅同卷隔离；严禁提交 Docker/WSL2/VM 虚拟磁盘或代码项目目录），随后调 open_proposal_review。",
            ReadOnly: false,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "clientRequestId": { "type": "string", "description": "幂等请求 ID。" },
                "policyVersion": { "type": "string", "description": "策略版本。" },
                "items": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": {
                      "kind": { "type": "string", "default": "", "description": "RuleMatched | AiSuspectedResidual" },
                      "ruleId": { "type": ["string", "null"], "default": null },
                      "nodeId": { "type": ["integer", "null"], "default": null },
                      "suggestedAction": { "type": ["string", "null"], "default": "QuarantineSameVolume" },
                      "priority": { "type": "integer", "default": 1 },
                      "reason": { "type": "string", "default": "" },
                      "riskWarning": { "type": ["string", "null"], "default": null }
                    }
                  }
                },
                "scanId": { "type": ["string", "null"], "default": null },
                "cleanupScanId": { "type": ["string", "null"], "default": null }
              },
              "required": ["clientRequestId", "policyVersion", "items"]
            }
            """,
            ActionBucket.Propose,
            "cleanup",
            "{ clientRequestId: string, policyVersion: string, cleanupScanId?: guid, scanId?: guid, items: [{ kind?: 'RuleMatched'|'AiSuspectedResidual', ruleId?: string, nodeId?: int, priority?: 1, reason?: string, riskWarning?: string }] }"),

        new(
            "open_proposal_review",
            "弹出 AI 建议统一审阅与添加窗口",
            "非模态弹出统一审阅窗集中展示清理与迁移建议（默认全不勾选，由用户人工勾选确认）。",
            ReadOnly: false,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "proposalIds": { "type": ["array", "null"], "items": { "type": "string" }, "default": null },
                "title": { "type": ["string", "null"], "default": null },
                "bringToFront": { "type": "boolean", "default": false }
              }
            }
            """,
            ActionBucket.Propose,
            "all",
            "{ proposalIds?: guid[], title?: string, bringToFront?: false }"),

        new(
            "navigate_to_confirmation",
            "引导跳转至待确认页面",
            "切至白名单待确认页面供用户核对与手动执行（migration_queue / cleanup_rules / cleanup_ai_residual / disk_scan_tree / backup_center / quarantine）。",
            ReadOnly: false,
            Idempotent: true,
            """
            {
              "type": "object",
              "properties": {
                "target": { "type": "string", "description": "migration_queue | cleanup_rules | cleanup_ai_residual | disk_scan_tree | backup_center | quarantine" },
                "scanId": { "type": ["string", "null"], "default": null },
                "nodeId": { "type": ["integer", "null"], "default": null },
                "ruleId": { "type": ["string", "null"], "default": null },
                "bringToFront": { "type": "boolean", "default": false }
              },
              "required": ["target"]
            }
            """,
            ActionBucket.Propose,
            "all",
            "{ target: 'migration_queue'|'cleanup_rules'|'cleanup_ai_residual'|'disk_scan_tree'|'backup_center'|'quarantine', scanId?: guid, nodeId?: int, ruleId?: string, bringToFront?: false }"),

        new(
            "launch_host_app",
            "请求启动清移空间助手主程序",
            "当主程序未运行且用户已开启「允许外部 MCP 请求启动主程序」时，请求通过 Windows UAC 启动已登记的本机清移空间助手并等待 MCP 就绪（严禁传路径或参数；30 秒防打扰冷却）。",
            ReadOnly: false,
            Idempotent: false,
            """
            {
              "type": "object",
              "properties": {
                "waitSeconds": { "type": "integer", "default": 15, "description": "发起启动后等待主程序 MCP 就绪的最长秒数（3~30，默认 15）。" }
              }
            }
            """,
            ActionBucket.Propose,
            "all",
            "{ waitSeconds?: 15 }")
    ];

    private static readonly Dictionary<string, ToolSpec> FullToolsByName = FullTools.ToDictionary(
        t => t.Name,
        StringComparer.Ordinal);

    private static readonly HashSet<string> CompactToolNames = new(
        CompactRoutingTools.Select(t => t.Name),
        StringComparer.Ordinal);

    private static readonly string[] QueryActionNames = FullTools
        .Where(t => t.Bucket == ActionBucket.Query)
        .Select(t => t.Name)
        .ToArray();

    private static readonly string[] ProposeActionNames = FullTools
        .Where(t => t.Bucket == ActionBucket.Propose)
        .Select(t => t.Name)
        .ToArray();

    private readonly McpNamedPipeClient _client;
    private readonly bool _fullToolsMode;
    private readonly McpHostLaunchRegistry _hostLauncher;

    public DirectoryMigrationMcpTools(
        McpNamedPipeClient client,
        bool fullToolsMode = false,
        McpHostLaunchRegistry? hostLauncher = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _fullToolsMode = fullToolsMode;
        _hostLauncher = hostLauncher ?? new McpHostLaunchRegistry();
    }

    public bool FullToolsMode => _fullToolsMode;

    public bool IsExposedTool(string name) => _fullToolsMode
        ? FullToolsByName.ContainsKey(name)
        : CompactToolNames.Contains(name);

    public static bool IsWhitelistedAction(string name) => FullToolsByName.ContainsKey(name);

    public void WriteToolsListResult(Utf8JsonWriter writer)
    {
        ToolSpec[] exposed = _fullToolsMode ? FullTools : CompactRoutingTools;

        writer.WriteStartObject();
        writer.WritePropertyName("tools");
        writer.WriteStartArray();

        foreach (ToolSpec tool in exposed)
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

    public static void WriteResourcesListResult(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("resources");
        writer.WriteStartArray();

        foreach (McpGuideResourceSpec res in AiAnalysisGuidanceCatalog.GuideResources)
        {
            writer.WriteStartObject();
            writer.WriteString("uri", res.Uri);
            writer.WriteString("name", res.Name);
            writer.WriteString("title", res.Title);
            writer.WriteString("description", res.Description);
            writer.WriteString("mimeType", res.MimeType);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public static void WriteResourceReadResult(Utf8JsonWriter writer, McpGuideResourceSpec resource)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("contents");
        writer.WriteStartArray();
        writer.WriteStartObject();
        writer.WriteString("uri", resource.Uri);
        writer.WriteString("mimeType", resource.MimeType);
        writer.WriteString("text", resource.Content);
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public static void WritePromptsListResult(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("prompts");
        writer.WriteStartArray();

        foreach (McpPromptSpec prompt in AiAnalysisGuidanceCatalog.McpPrompts)
        {
            writer.WriteStartObject();
            writer.WriteString("name", prompt.Name);
            writer.WriteString("title", prompt.Title);
            writer.WriteString("description", prompt.Description);
            if (prompt.Arguments.Length > 0)
            {
                writer.WritePropertyName("arguments");
                writer.WriteStartArray();
                foreach (McpPromptArgumentSpec arg in prompt.Arguments)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", arg.Name);
                    writer.WriteString("description", arg.Description);
                    writer.WriteBoolean("required", arg.Required);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public static void WritePromptGetResult(Utf8JsonWriter writer, McpPromptSpec prompt, string? driveArg)
    {
        string renderedText = AiAnalysisGuidanceCatalog.RenderPromptText(prompt, driveArg);

        writer.WriteStartObject();
        writer.WriteString("description", prompt.Description);
        writer.WritePropertyName("messages");
        writer.WriteStartArray();
        writer.WriteStartObject();
        writer.WriteString("role", "user");
        writer.WritePropertyName("content");
        writer.WriteStartObject();
        writer.WriteString("type", "text");
        writer.WriteString("text", renderedText);
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public async Task<string> InvokeToolAsync(string toolName, JsonElement? arguments, CancellationToken ct)
    {
        if (!_fullToolsMode)
        {
            return toolName switch
            {
                ToolInit => await InvokeInitAsync(arguments, ct).ConfigureAwait(false),
                ToolQuery => await InvokeRoutedActionAsync(ActionBucket.Query, arguments, ct).ConfigureAwait(false),
                ToolPropose => await InvokeRoutedActionAsync(ActionBucket.Propose, arguments, ct).ConfigureAwait(false),
                _ => FormatLocalError(
                    McpErrorCodes.UnsupportedMethod,
                    $"工具「{toolName}」不在当前 MCP 暴露列表内；请使用 {ToolInit} / {ToolQuery} / {ToolPropose}（本服务物理零执行权）。")
            };
        }

        return await InvokeHostActionAsync(toolName, arguments, includeSchemaOnError: false, ct).ConfigureAwait(false);
    }

    private async Task<string> InvokeInitAsync(JsonElement? arguments, CancellationToken ct)
    {
        string section = NormalizeSection(GetStringOrDefault(arguments, "section"));

        McpIpcResponse capResp = await _client.InvokeRawAsync("get_capabilities", null, ct).ConfigureAwait(false);
        if (!capResp.Ok)
        {
            string errCode = capResp.ErrorCode ?? McpErrorCodes.InternalError;
            string errMsg = capResp.ErrorMessage ?? "本地 MCP 初始化失败。";
            if (errCode is McpErrorCodes.AppUnavailable or McpErrorCodes.StaleSession)
            {
                return FormatHostUnavailableWithLaunchGuidance(errCode, errMsg, isCompactMode: true);
            }

            return FormatLocalError(errCode, errMsg);
        }

        McpIpcResponse envResp = await _client.InvokeRawAsync("get_system_environment", null, ct).ConfigureAwait(false);

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, PrettyWriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", true);
            writer.WriteString("mode", "progressive-3-tools");
            writer.WriteString("section", section);

            writer.WritePropertyName("capabilities");
            if (capResp.Result.HasValue)
            {
                capResp.Result.Value.WriteTo(writer);
            }
            else
            {
                writer.WriteStartObject();
                writer.WriteEndObject();
            }

            writer.WritePropertyName("systemEnvironment");
            if (envResp.Ok && envResp.Result.HasValue)
            {
                envResp.Result.Value.WriteTo(writer);
            }
            else
            {
                writer.WriteStartObject();
                writer.WriteBoolean("ok", false);
                writer.WriteString("errorCode", envResp.ErrorCode ?? McpErrorCodes.InternalError);
                writer.WriteString("errorMessage", envResp.ErrorMessage ?? "获取本机环境态势失败。");
                writer.WriteEndObject();
            }

            writer.WritePropertyName("officialNativeCommands");
            writer.WriteStartArray();
            foreach (string cmd in AiAnalysisGuidanceCatalog.OfficialNativeCommands)
            {
                writer.WriteStringValue(cmd);
            }
            writer.WriteEndArray();

            writer.WritePropertyName("actions");
            writer.WriteStartObject();
            WriteActionCatalogArray(writer, ToolQuery, ActionBucket.Query, section);
            WriteActionCatalogArray(writer, ToolPropose, ActionBucket.Propose, section);
            writer.WriteEndObject();

            if (section == "report")
            {
                writer.WriteString("reportTemplate", AiAnalysisGuidanceCatalog.ReportTemplateMarkdown);
            }

            writer.WriteString(
                "usageHint",
                $"后续请使用 {ToolQuery}(action, params) 执行只读扫描/钻取，使用 {ToolPropose}(action, params) 提交建议或弹出审阅窗；完整目录速查与报告模板也可通过 get_migration_policy 或 shiftspace://guides/* 获取。");
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private async Task<string> InvokeRoutedActionAsync(ActionBucket expectedBucket, JsonElement? arguments, CancellationToken ct)
    {
        string callerTool = expectedBucket == ActionBucket.Query ? ToolQuery : ToolPropose;
        string[] validActions = expectedBucket == ActionBucket.Query ? QueryActionNames : ProposeActionNames;

        string? action = GetStringOrDefault(arguments, "action")?.Trim();
        if (string.IsNullOrWhiteSpace(action))
        {
            return FormatSelfHealingError(
                McpErrorCodes.InvalidArgument,
                $"调用 {callerTool} 时缺少必填参数 action。",
                hint: $"请先调用 {ToolInit} 获取完整动作与参数清单，并在 validActions 中选择 action。",
                expectedSchemaJson: null,
                validActions: validActions);
        }

        if (!FullToolsByName.TryGetValue(action, out ToolSpec? spec))
        {
            return FormatSelfHealingError(
                McpErrorCodes.UnsupportedMethod,
                $"动作「{action}」不在本地 MCP 允许白名单内；本服务物理零执行权，严禁迁移执行、清理执行、删除文件或命令执行。",
                hint: $"仅允许在 {callerTool} 中调用以下白名单动作。",
                expectedSchemaJson: null,
                validActions: validActions);
        }

        if (spec.Bucket != expectedBucket)
        {
            string rightTool = spec.Bucket == ActionBucket.Query ? ToolQuery : ToolPropose;
            return FormatSelfHealingError(
                McpErrorCodes.InvalidArgument,
                $"动作「{action}」归属 {rightTool}，不可通过 {callerTool} 调用。",
                hint: $"请改用 {rightTool}(action='{action}', params=...) 调用，参数模板见 expectedSchema。",
                expectedSchemaJson: spec.InputSchemaJson,
                validActions: validActions);
        }

        JsonElement? actionParams = null;
        if (TryGetProperty(arguments, "params", out JsonElement pEl) && pEl.ValueKind == JsonValueKind.Object)
        {
            actionParams = pEl;
        }

        return await InvokeHostActionAsync(action, actionParams, includeSchemaOnError: true, ct).ConfigureAwait(false);
    }

    private async Task<string> InvokeHostActionAsync(
        string actionName,
        JsonElement? arguments,
        bool includeSchemaOnError,
        CancellationToken ct)
    {
        if (!FullToolsByName.TryGetValue(actionName, out ToolSpec? spec))
        {
            return FormatLocalError(
                McpErrorCodes.UnsupportedMethod,
                $"工具「{actionName}」不在本地 MCP 白名单内；本服务物理零执行权，禁止迁移/清理/删除/命令执行。");
        }

        if (actionName.Equals("launch_host_app", StringComparison.Ordinal))
        {
            int waitSeconds = TryGetOptionalInt(arguments, "waitSeconds") ?? 15;
            McpHostLaunchOutcome outcome = await _hostLauncher.LaunchAndWaitAsync(_client, waitSeconds, ct).ConfigureAwait(false);
            return FormatLaunchOutcome(outcome);
        }

        JsonElement? normalizedParams;
        switch (actionName)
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
                    return FormatValidationError(spec, "scanId 不是有效的 GUID。", includeSchemaOnError);
                }
                normalizedParams = BuildNormalizedStageRequest(arguments, stageScanId);
                break;

            case "submit_migration_proposal":
                if (!TryRequireValidGuid(arguments, "scanId", out Guid propScanId))
                {
                    return FormatValidationError(spec, "scanId 不是有效的 GUID。", includeSchemaOnError);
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

        McpIpcResponse response = await _client.InvokeRawAsync(actionName, normalizedParams, ct).ConfigureAwait(false);
        if (response.Ok)
        {
            return response.Result.HasValue
                ? FormatPrettyElement(response.Result.Value)
                : "{}";
        }

        string errCode = response.ErrorCode ?? McpErrorCodes.InternalError;
        string errMsg = response.ErrorMessage ?? "本地 MCP 调用失败。";
        if (actionName.Equals("get_capabilities", StringComparison.Ordinal)
            && errCode is McpErrorCodes.AppUnavailable or McpErrorCodes.StaleSession)
        {
            return FormatHostUnavailableWithLaunchGuidance(errCode, errMsg, isCompactMode: !_fullToolsMode);
        }

        if (includeSchemaOnError && errCode.Equals(McpErrorCodes.InvalidArgument, StringComparison.Ordinal))
        {
            return FormatSelfHealingError(
                errCode,
                errMsg,
                hint: $"请核对动作「{actionName}」的参数结构（见 expectedSchema）后重试。",
                expectedSchemaJson: spec.InputSchemaJson,
                validActions: null);
        }

        return FormatLocalError(errCode, errMsg);
    }

    private static string FormatValidationError(ToolSpec spec, string message, bool includeSchema)
    {
        if (!includeSchema)
        {
            return FormatLocalError(McpErrorCodes.InvalidArgument, message);
        }

        return FormatSelfHealingError(
            McpErrorCodes.InvalidArgument,
            message,
            hint: $"请按动作「{spec.Name}」的参数模板（expectedSchema）补齐参数后重试。",
            expectedSchemaJson: spec.InputSchemaJson,
            validActions: null);
    }

    private static void WriteActionCatalogArray(Utf8JsonWriter writer, string propertyName, ActionBucket bucket, string section)
    {
        writer.WritePropertyName(propertyName);
        writer.WriteStartArray();

        foreach (ToolSpec spec in FullTools)
        {
            if (spec.Bucket != bucket) continue;
            if (!MatchesSection(spec, section)) continue;

            writer.WriteStartObject();
            writer.WriteString("action", spec.Name);
            writer.WriteString("summary", spec.Title);
            writer.WriteString("params", spec.CompactParamsSummary);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static bool MatchesSection(ToolSpec spec, string section) => section switch
    {
        "all" => true,
        "scan" => spec.Category is "all" or "scan",
        "cleanup" => spec.Category is "all" or "cleanup" or "scan",
        "migration" => spec.Category is "all" or "migration" or "scan",
        "report" => spec.Bucket == ActionBucket.Query,
        _ => true
    };

    private static string NormalizeSection(string? raw)
    {
        string normalized = (raw ?? "all").Trim().ToLowerInvariant();
        return normalized is "all" or "scan" or "cleanup" or "migration" or "report"
            ? normalized
            : "all";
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
        using (var writer = new Utf8JsonWriter(buffer, CompactWriterOptions))
        {
            writeAction(writer);
        }
        using JsonDocument doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    private static string FormatPrettyElement(JsonElement element)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, PrettyWriterOptions))
        {
            element.WriteTo(writer);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string FormatLocalError(string errorCode, string message)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, PrettyWriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", false);
            writer.WriteString("errorCode", errorCode);
            writer.WriteString("errorMessage", message);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private string FormatHostUnavailableWithLaunchGuidance(string errorCode, string errorMessage, bool isCompactMode)
    {
        McpHostLaunchCheckResult launchCheck = _hostLauncher.CheckLaunchEligibility();
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, PrettyWriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", false);
            writer.WriteString("errorCode", errorCode);
            writer.WriteString("errorMessage", errorMessage);
            writer.WriteBoolean("canLaunchHost", launchCheck.CanLaunch);
            writer.WriteString("launchAction", "launch_host_app");
            string guidance = launchCheck.CanLaunch
                ? isCompactMode
                    ? "清移空间助手当前未运行，但用户已授权允许外部 MCP 请求启动主程序。请先向用户简要说明将弹出 Windows UAC 提权确认框，征得同意或提示后调用 shiftspace_propose(action='launch_host_app') 发起启动。"
                    : "清移空间助手当前未运行，但用户已授权允许外部 MCP 请求启动主程序。请先向用户简要说明将弹出 Windows UAC 提权确认框，再调用 launch_host_app 发起启动。"
                : launchCheck.Message;
            writer.WriteString("launchGuidance", guidance);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string FormatLaunchOutcome(McpHostLaunchOutcome outcome)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, PrettyWriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", outcome.Ok);
            writer.WriteString("status", outcome.Status);
            writer.WriteBoolean("alreadyRunning", outcome.AlreadyRunning);
            writer.WriteBoolean("hostReady", outcome.HostReady);
            writer.WriteString("message", outcome.Message);
            if (!string.IsNullOrWhiteSpace(outcome.ErrorCode))
            {
                writer.WriteString("errorCode", outcome.ErrorCode);
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string FormatSelfHealingError(
        string errorCode,
        string message,
        string hint,
        string? expectedSchemaJson,
        string[]? validActions)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, PrettyWriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", false);
            writer.WriteString("errorCode", errorCode);
            writer.WriteString("errorMessage", message);
            writer.WriteString("hint", hint);

            if (!string.IsNullOrWhiteSpace(expectedSchemaJson))
            {
                writer.WritePropertyName("expectedSchema");
                using JsonDocument schemaDoc = JsonDocument.Parse(expectedSchemaJson);
                schemaDoc.RootElement.WriteTo(writer);
            }

            if (validActions is { Length: > 0 })
            {
                writer.WritePropertyName("validActions");
                writer.WriteStartArray();
                foreach (string act in validActions)
                {
                    writer.WriteStringValue(act);
                }
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
