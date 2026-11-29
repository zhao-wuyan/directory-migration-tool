using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MigrationCore.Services.Mcp;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MoveFolder.McpBridge;

// 强制所有诊断日志输出至 stderr，保证 stdout 仅承载纯净 MCP JSON-RPC 帧
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
});
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.Services.AddSingleton(_ => new McpNamedPipeClient());
builder.Services.AddSingleton<DirectoryMigrationMcpTools>();

builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new Implementation
        {
            Name = "shiftspace",
            Version = "1.1.7"
        };
        options.ServerInstructions =
            "清移空间助手（ShiftSpace）本地 MCP 服务（Windows 空间分析、安全清理与无感迁移，物理零执行权）。\n" +
            "标准工作流：\n" +
            "1. 磁盘迁移：先调用 get_capabilities / get_system_environment / start_disk_scan（可复用缓存或轮询 get_scan_job_status），再钻取 list_migration_candidates / list_directory_children；形成方案后调用 stage_migration_items 直接暂存至待迁移清单并自动预检，最后调用 navigate_to_confirmation(target='migration_queue') 引导用户确认。\n" +
            "2. 垃圾清理：先调用 start_cleanup_scan，再用 get_cleanup_scan_summary / list_cleanup_items / get_cleanup_item_details 分析；形成建议后调用 submit_cleanup_proposal，再调用 open_proposal_review 弹出「AI 建议统一审阅与添加」窗口由用户勾选确认（严禁直接改动主清理页复选框）。\n" +
            "3. 混合方案：可同时调用 submit_migration_proposal 与 submit_cleanup_proposal，再调用 open_proposal_review 在同一审阅窗口集中呈现。\n" +
            "安全红线：本服务绝不执行迁移、清理、隔离、删除或命令行操作，也不读取磁盘文件内容；所有实际写盘操作均须用户在工具界面人工核对后手动触发。";
    })
    .WithStdioServerTransport()
    .WithTools<DirectoryMigrationMcpTools>();

await builder.Build().RunAsync().ConfigureAwait(false);
