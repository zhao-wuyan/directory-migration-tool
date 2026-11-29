using MigrationCore.Models.Mcp;

namespace MigrationCore.Services.Mcp;

/// <summary>
/// MCP 受控宿主协调契约（叠加在只读 IAiAnalysisToolset 之上的编排层）。
/// 架构红线：
/// 1. 仅允许触发只读扫描、将校验通过的迁移项暂存至待迁移清单、打开非模态统一审阅弹窗、执行白名单页面跳转；
/// 2. 物理上严禁暴露任何迁移执行、清理执行、隔离执行、备份删除、还原或改策略接口。
/// </summary>
public interface IMcpHostCoordinator
{
    McpPermissionsSnapshot GetPermissions();

    bool IsOperationBusy { get; }

    Task<McpScanJobResult> StartDiskScanAsync(McpStartDiskScanRequest request, CancellationToken ct = default);

    Task<McpScanJobResult> StartCleanupScanAsync(McpStartCleanupScanRequest request, CancellationToken ct = default);

    McpScanJobResult? GetScanJobStatus(string jobId);

    McpCancelScanJobResponse CancelScanJob(string jobId);

    Task<McpStageMigrationResponse> StageMigrationItemsAsync(McpStageMigrationRequest request, CancellationToken ct = default);

    Task<McpStagedQueueResponse> GetStagedMigrationQueueAsync(CancellationToken ct = default);

    Task<McpRemoveStagedMigrationResponse> RemoveStagedMigrationItemsAsync(McpRemoveStagedMigrationRequest request, CancellationToken ct = default);

    Task<McpOpenProposalReviewResponse> OpenProposalReviewAsync(McpOpenProposalReviewRequest request, CancellationToken ct = default);

    Task<McpNavigateResponse> NavigateToConfirmationAsync(McpNavigateRequest request, CancellationToken ct = default);
}
