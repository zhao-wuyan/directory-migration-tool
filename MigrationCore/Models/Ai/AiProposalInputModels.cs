using System.ComponentModel;

namespace MigrationCore.Models.Ai;

/// <summary>
/// AI 提交的迁移建议单项（严格白名单：仅允许 nodeId 与服务端 targetCandidateId，严禁任意绝对路径或 approved=true）。
/// </summary>
public sealed record AiMigrationProposalItemInput(
    [property: Description("待迁移目录节点整数 ID（必须取自扫描工具返回的真实 nodeId）。")]
    int NodeId,
    [property: Description("可选：服务端颁发的迁移目标卷 ID（取自 targetCandidates[].targetCandidateId，如 'target-vol-d'）；NativeGuideAdvisory 或无目标盘时可省略或传 null，服务端会自动匹配推荐目标卷。")]
    string? TargetCandidateId = null,
    [property: Description("优先级整数（1～99，数字越小越优先，默认 1）。")]
    int Priority = 1,
    [property: Description("简明中文迁移或诊断理由。")]
    string Reason = "",
    [property: Description("可选：兼容性注意事项或需提前关闭的进程提示。")]
    string? CompatibilityNotes = null,
    [property: Description("可选分类：'Migration'（默认，符号链接迁移建议）/ 'NativeGuideAdvisory'（L2 厂商原生迁移引导，不加入符号链接清单）/ 'SuspectedCacheAdvisory'（疑似缓存只读诊断提示）。")]
    string? SuggestedCategory = null);

/// <summary>
/// AI 提交到收件箱的迁移建议文档。
/// </summary>
public sealed record AiMigrationProposalRequest(
    int SchemaVersion,
    string ClientRequestId,
    Guid ScanId,
    string PolicyVersion,
    AiMigrationProposalItemInput[] Items);

/// <summary>
/// submit_cleanup_proposal 单项输入（仅接受服务端 ruleId 或 scanId+nodeId，严禁任意路径、命令或永久删除请求）。
/// </summary>
public sealed record AiCleanupProposalItemInput(
    [property: Description("建议类型：'RuleMatched'（内置垃圾清理规则排序/解读，须填 ruleId）或 'AiSuspectedResidual'（规则外疑似残留目录隔离候选，须填 nodeId）；可省略，将按 ruleId/nodeId 自动推断。")]
    string Kind = "",
    [property: Description("内置清理规则 ID（取自 list_cleanup_items 返回的 ruleId，如 'sys-temp-24h'）；kind='RuleMatched' 时必填，提交疑似残留时省略或传 null。")]
    string? RuleId = null,
    [property: Description("磁盘扫描目录节点整数 ID（取自磁盘扫描工具返回的 nodeId）；kind='AiSuspectedResidual' 时必填，提交内置规则时省略或传 null。")]
    int? NodeId = null,
    [property: Description("建议动作（可选）：'QuarantineSameVolume'（默认，同卷隔离）或 'RuleReviewOnly'；服务端强制受限，禁止永久删除。")]
    string? SuggestedAction = "QuarantineSameVolume",
    [property: Description("优先级整数（1～99，数字越小越优先，默认 1）。")]
    int Priority = 1,
    [property: Description("简明中文推荐或风险解读理由。")]
    string Reason = "",
    [property: Description("可选：风险提示或人工核实要点。")]
    string? RiskWarning = null);

/// <summary>
/// submit_cleanup_proposal 请求契约（对齐设计方案 8.5.2）。
/// </summary>
public sealed record AiCleanupProposalRequest(
    int SchemaVersion,
    string ClientRequestId,
    Guid? ScanId,
    Guid? CleanupScanId,
    string PolicyVersion,
    AiCleanupProposalItemInput[] Items);
