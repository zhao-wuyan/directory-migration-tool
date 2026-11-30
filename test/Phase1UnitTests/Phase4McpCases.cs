using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MigrationCore.Models;
using MigrationCore.Models.Ai;
using MigrationCore.Models.Cleanup;
using MigrationCore.Models.Mcp;
using MigrationCore.Models.Safety;
using MigrationCore.Models.Scanning;
using MigrationCore.Services.Ai;
using MigrationCore.Services.Cleanup;
using MigrationCore.Services.Mcp;
using MigrationCore.Services.Safety;
using MigrationCore.Services.Scanning;
using MoveWithSymlinkWPF.Services;
using MoveWithSymlinkWPF.ViewModels;

internal static class Phase4McpCases
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static async Task RunAsync(Func<string, Func<Task>, Task> test)
    {
        await test("mcp-sddl-restricted-with-medium-integrity-label", () =>
        {
            string sid = McpSessionTokenStore.GetCurrentUserSid();
            string sddl = McpNamedPipeSecurity.BuildRestrictedSddl(sid);
            Require(sddl.Contains($"D:P(A;;GA;;;{sid})", StringComparison.Ordinal), $"DACL 应仅允许当前用户 SID：{sddl}");
            Require(sddl.Contains("S:(ML;;NW;;;ME)", StringComparison.Ordinal), $"SACL 必须显式包含 Medium Integrity 标签：{sddl}");
            Require(!sddl.Contains(";WD)", StringComparison.Ordinal) && !sddl.Contains(";AU)", StringComparison.Ordinal),
                $"禁止放宽为 Everyone/Authenticated Users：{sddl}");
            return Task.CompletedTask;
        });

        await test("mcp-session-token-dpapi-roundtrip-and-destroy", () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "MoveFolderMcpTest_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tempDir);
            try
            {
                string sessionPath = Path.Combine(tempDir, "mcp-session.dat");
                var store = new McpSessionTokenStore(sessionPath);
                string token = McpSessionTokenStore.GenerateSessionToken();
                string pipeName = McpSessionTokenStore.BuildUniquePipeName(McpSessionTokenStore.GetCurrentUserSid());

                McpSessionDescriptor written = store.WriteSession(pipeName, token, McpControlPlaneDispatcher.ProtocolVersion);
                Require(File.Exists(sessionPath), "应写出受保护的会话文件");

                string rawFile = File.ReadAllText(sessionPath, Encoding.UTF8);
                Require(!rawFile.Contains(token, StringComparison.Ordinal), "明文会话令牌严禁出现在 mcp-session.dat 文件中");

                bool ok = store.TryReadSession(out McpSessionDescriptor? readBack, out string? decrypted, out string? err);
                Require(ok && readBack is not null, $"DPAPI 读取失败：{err}");
                Require(readBack!.PipeName == written.PipeName, "读取的管道名不匹配");
                Require(McpSessionTokenStore.VerifyToken(token, decrypted), "DPAPI 解密后的会话令牌不匹配");

                store.DeleteSessionFile();
                Require(!File.Exists(sessionPath), "停止后必须立即销毁 mcp-session.dat");
                bool afterDelete = store.TryReadSession(out _, out _, out _);
                Require(!afterDelete, "销毁后读取应返回 false");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
            return Task.CompletedTask;
        });

        await test("mcp-dispatcher-whitelist-permissions-busy-and-forbidden", async () =>
        {
            var toolset = new ReadOnlyAiAnalysisToolset();
            var stub = new StubMcpCoordinator();
            var audits = new List<McpAuditLogEntry>();
            var dispatcher = new McpControlPlaneDispatcher(toolset, stub, audits.Add);

            // 1. 禁止所有未注册的破坏性方法
            foreach (string forbidden in new[] { "execute_migration", "execute_cleanup", "delete_files", "empty_recycle_bin", "run_shell_command" })
            {
                McpIpcResponse resp = await dispatcher.DispatchAsync(new McpIpcRequest("r1", "tok", forbidden));
                Require(!resp.Ok && resp.ErrorCode == McpErrorCodes.UnsupportedMethod, $"方法 {forbidden} 应被白名单硬拒绝");
            }

            // 2. 能力宣告永远为 CanExecuteOperations == false
            McpIpcResponse capResp = await dispatcher.DispatchAsync(new McpIpcRequest("r2", "tok", "get_capabilities"));
            Require(capResp.Ok && capResp.Result.HasValue, "get_capabilities 应成功");
            McpCapabilitiesResponse? caps = JsonSerializer.Deserialize<McpCapabilitiesResponse>(capResp.Result!.Value.GetRawText(), McpControlPlaneDispatcher.JsonOptions);
            Require(caps is not null && !caps.CanExecuteOperations, "CanExecuteOperations 必须恒为 false");
            Require(caps!.AvailableTools.Contains("start_disk_scan") && caps.AvailableTools.Contains("open_proposal_review"), "开启权限时应列出扫描与审阅窗工具");

            // 3. 关闭扫描/暂存/切页权限时分别返回 PermissionDenied
            stub.Permissions = stub.Permissions with { AllowScanTrigger = false };
            McpIpcResponse scanDenied = await dispatcher.DispatchAsync(new McpIpcRequest("r3", "tok", "start_disk_scan",
                JsonSerializer.SerializeToElement(new { driveRoot = @"C:\" })));
            Require(!scanDenied.Ok && scanDenied.ErrorCode == McpErrorCodes.PermissionDenied, "关闭扫描权限后应拒绝 start_disk_scan");

            stub.Permissions = stub.Permissions with { AllowScanTrigger = true, AllowQueueStaging = false };
            McpIpcResponse stageDenied = await dispatcher.DispatchAsync(new McpIpcRequest("r4", "tok", "stage_migration_items",
                JsonSerializer.SerializeToElement(new { scanId = Guid.NewGuid(), items = new[] { new { nodeId = 1 } } })));
            Require(!stageDenied.Ok && stageDenied.ErrorCode == McpErrorCodes.PermissionDenied, "关闭暂存权限后应拒绝 stage_migration_items");

            stub.Permissions = stub.Permissions with { AllowQueueStaging = true, AllowUiNavigation = false };
            McpIpcResponse navDenied = await dispatcher.DispatchAsync(new McpIpcRequest("r5", "tok", "open_proposal_review"));
            Require(!navDenied.Ok && navDenied.ErrorCode == McpErrorCodes.PermissionDenied, "关闭导航权限后应拒绝 open_proposal_review");

            // 4. 关闭 BringToFront 时强制钳制为 false
            stub.Permissions = stub.Permissions with { AllowUiNavigation = true, AllowBringToFront = false };
            McpIpcResponse navOk = await dispatcher.DispatchAsync(new McpIpcRequest("r6", "tok", "navigate_to_confirmation",
                JsonSerializer.SerializeToElement(new { target = "migration_queue", bringToFront = true })));
            Require(navOk.Ok, $"合法切页应成功：{navOk.ErrorMessage}");
            Require(stub.LastNavigateRequest is { Target: "migration_queue", BringToFront: false }, "未开启置顶权限时必须强制将 BringToFront 钳制为 false");

            // 5. 非白名单页面拒绝
            McpIpcResponse badNav = await dispatcher.DispatchAsync(new McpIpcRequest("r7", "tok", "navigate_to_confirmation",
                JsonSerializer.SerializeToElement(new { target = "execute_now" })));
            Require(!badNav.Ok && badNav.ErrorCode == McpErrorCodes.InvalidArgument, "非白名单页面目标应被拒绝");

            // 6. 忙碌态阻止扫描、暂存与切页
            stub.IsOperationBusy = true;
            McpIpcResponse busyNav = await dispatcher.DispatchAsync(new McpIpcRequest("r8", "tok", "navigate_to_confirmation",
                JsonSerializer.SerializeToElement(new { target = "migration_queue" })));
            Require(!busyNav.Ok && busyNav.ErrorCode == McpErrorCodes.Busy, "执行态必须拒绝切页");
            stub.IsOperationBusy = false;

            // 7. 总开关关闭时连 get_capabilities 也拒绝
            stub.Permissions = stub.Permissions with { Enabled = false };
            McpIpcResponse disabledResp = await dispatcher.DispatchAsync(new McpIpcRequest("r9", "tok", "get_capabilities"));
            Require(!disabledResp.Ok && disabledResp.ErrorCode == McpErrorCodes.McpDisabled, "总开关关闭时应返回 McpDisabled");
            Require(audits.Count >= 9, "应完整记录审计日志");
        });

        await test("mcp-named-pipe-end-to-end-ipc-and-token-auth", async () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "MoveFolderMcpPipe_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tempDir);
            string sessionPath = Path.Combine(tempDir, "mcp-session.dat");
            var tokenStore = new McpSessionTokenStore(sessionPath);
            var toolset = new ReadOnlyAiAnalysisToolset();
            var stub = new StubMcpCoordinator();
            var dispatcher = new McpControlPlaneDispatcher(toolset, stub);

            try
            {
                using var server = new McpNamedPipeServer(dispatcher, tokenStore);
                McpSessionDescriptor desc = server.Start();

                var client = new McpNamedPipeClient(tokenStore, connectTimeoutMs: 3000);
                McpIpcResponse capResp = await client.InvokeAsync("get_capabilities");
                Require(capResp.Ok && capResp.Result.HasValue, $"真实 Named Pipe 调用 get_capabilities 失败：{capResp.ErrorCode} {capResp.ErrorMessage}");

                McpIpcResponse scanResp = await client.InvokeAsync("start_disk_scan", new { driveRoot = @"C:\", forceRescan = false, waitSeconds = 2 });
                Require(scanResp.Ok && scanResp.Result.HasValue, $"真实 Named Pipe 调用 start_disk_scan 失败：{scanResp.ErrorMessage}");

                McpIpcResponse reviewResp = await client.InvokeAsync("open_proposal_review", new { title = "测试弹窗" });
                Require(reviewResp.Ok && reviewResp.Result.HasValue, $"真实 Named Pipe 调用 open_proposal_review 失败：{reviewResp.ErrorMessage}");

                // 伪造错误令牌直连管道必须返回 Unauthorized
                using (var rawPipe = new NamedPipeClientStream(".", desc.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
                {
                    await rawPipe.ConnectAsync(2000);
                    using var reader = new StreamReader(rawPipe, new UTF8Encoding(false), leaveOpen: true);
                    await using var writer = new StreamWriter(rawPipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                    string badReq = JsonSerializer.Serialize(new McpIpcRequest("bad", "wrong-token", "get_capabilities"), McpControlPlaneDispatcher.JsonOptions);
                    await writer.WriteLineAsync(badReq);
                    string? rawRespLine = await reader.ReadLineAsync();
                    Require(!string.IsNullOrWhiteSpace(rawRespLine), "错误令牌连接应收到拒绝响应");
                    McpIpcResponse? badResp = JsonSerializer.Deserialize<McpIpcResponse>(rawRespLine!, McpControlPlaneDispatcher.JsonOptions);
                    Require(badResp is { Ok: false, ErrorCode: McpErrorCodes.Unauthorized }, $"伪造令牌必须返回 Unauthorized，实际：{rawRespLine}");
                }

                // 停止服务端后，会话文件应销毁且客户端返回 AppUnavailable
                server.Stop();
                McpIpcResponse afterStop = await client.InvokeAsync("get_capabilities");
                Require(!afterStop.Ok && afterStop.ErrorCode == McpErrorCodes.AppUnavailable, $"停止后应返回 AppUnavailable，实际：{afterStop.ErrorCode}");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

        await test("mcp-session-ownership-guard-stale-error-and-self-heal", async () =>
        {
            Require(AiAssistantViewModel.SuppressAutoInitializeMcpHostForTests,
                "单元测试进程必须开启 SuppressAutoInitializeMcpHostForTests，防止污染生产 mcp-session.dat");

            string tempDir = Path.Combine(Path.GetTempPath(), "MoveFolderMcpSelfHeal_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tempDir);
            string sessionPath = Path.Combine(tempDir, "mcp-session.dat");
            var tokenStore = new McpSessionTokenStore(sessionPath);
            var toolset = new ReadOnlyAiAnalysisToolset();
            var stub = new StubMcpCoordinator();
            var dispatcher = new McpControlPlaneDispatcher(toolset, stub);

            try
            {
                using var server = new McpNamedPipeServer(dispatcher, tokenStore);
                McpSessionDescriptor liveDesc = server.Start();
                var client = new McpNamedPipeClient(tokenStore, connectTimeoutMs: 3000);

                // 1. 模拟会话文件被已退出进程（死 PID）覆盖 -> 客户端必须返回 StaleSession（与 AppUnavailable 区分）
                McpSessionDescriptor staleDesc = liveDesc with
                {
                    ProcessId = 999999,
                    PipeName = "MoveFolder.Mcp.deadbeef.00000000"
                };
                File.WriteAllText(sessionPath, JsonSerializer.Serialize(staleDesc, McpSessionJsonContext.Default.McpSessionDescriptor), Encoding.UTF8);

                McpIpcResponse staleResp = await client.InvokeAsync("get_capabilities");
                Require(!staleResp.Ok && staleResp.ErrorCode == McpErrorCodes.StaleSession,
                    $"死 PID 会话文件必须返回 StaleSession，实际：{staleResp.ErrorCode} ({staleResp.ErrorMessage})");

                // 2. 归属权保护：非当前拥有者不应删除别进程的会话文件
                Require(!tokenStore.DeleteSessionFileIfOwnedByCurrentProcess(liveDesc.PipeName),
                    "DeleteSessionFileIfOwnedByCurrentProcess 不应删除归属其他 PID 的会话文件");
                Require(File.Exists(sessionPath), "受保护的会话文件应仍存在");

                // 3. 服务端自愈巡检检测到死 PID 覆盖后，必须立即重写回自身有效会话并恢复 IPC 调用
                bool healed = server.EnsureSessionFileHealthy();
                Require(healed, "EnsureSessionFileHealthy 应检测到死 PID 并触发自愈重写");
                McpIpcResponse healedResp = await client.InvokeAsync("get_capabilities");
                Require(healedResp.Ok && healedResp.Result.HasValue,
                    $"自愈后应恢复真实 Named Pipe 调用，实际：{healedResp.ErrorCode} {healedResp.ErrorMessage}");

                // 4. 若会话文件被外力误删，自愈也应立即恢复
                File.Delete(sessionPath);
                Require(server.EnsureSessionFileHealthy(), "文件丢失时 EnsureSessionFileHealthy 应重新写入");
                McpIpcResponse afterDeleteHeal = await client.InvokeAsync("get_capabilities");
                Require(afterDeleteHeal.Ok, $"删文件自愈后调用应成功：{afterDeleteHeal.ErrorMessage}");

                // 5. 健康状态下再次巡检应返回 false（零冗余写盘）
                Require(!server.EnsureSessionFileHealthy(), "会话文件健康时不应重复写盘");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

        await test("mcp-mainviewmodel-isoperationbusy-threadsafe-from-background", async () =>
        {
            MainViewModel? mainVm = null;
            await RunOnStaThread(() =>
            {
                mainVm = new MainViewModel();
                mainVm.IsMigrating = false; // 跳过无 Dispatcher 泵的异步启动恢复锁，确保真正走到所有子 ViewModel 分支
            });
            Require(mainVm is not null, "MainViewModel 应成功构造");

            // 模拟 Named Pipe 后台线程读取 IsOperationBusy（绝不能触发 WPF 跨线程访问异常）
            bool busyFromBg = await Task.Run(() => mainVm!.IsOperationBusy);
            Require(!busyFromBg, "空闲态后台线程读取 MainViewModel.IsOperationBusy 应为 false 且不抛跨线程异常");
        });

        await test("mcp-real-stdio-bridge-protocol-smoke", async () =>
        {
            string? bridgeExe = LocateBuiltBridgeExe();
            Require(!string.IsNullOrWhiteSpace(bridgeExe) && File.Exists(bridgeExe),
                $"未找到已编译的 ShiftSpace.McpBridge.exe（请先构建 MoveFolder.McpBridge）");

            // ---- A. 默认渐进式 3 工具路由代理模式 + Prompts + Resources + 中文免转义 + 报错自愈 ----
            var psi = new ProcessStartInfo
            {
                FileName = bridgeExe!,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = new UTF8Encoding(false)
            };

            using (Process proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 ShiftSpace.McpBridge.exe"))
            {
                try
                {
                    // 1. MCP initialize 握手：验证三项能力宣告、超薄 instructions 与中文原样输出
                    string initJson = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"phase4-test","version":"1.0"}}}""";
                    await proc.StandardInput.WriteLineAsync(initJson);
                    await proc.StandardInput.FlushAsync();

                    string? initReply = await ReadLineWithTimeoutAsync(proc.StandardOutput, TimeSpan.FromSeconds(8));
                    Require(!string.IsNullOrWhiteSpace(initReply), "Bridge 未返回 initialize 响应");
                    Require(!initReply!.Contains("\\u6E05", StringComparison.OrdinalIgnoreCase),
                        "initialize 响应应输出原样 UTF-8 中文而非 \\uXXXX 转义");

                    using JsonDocument initDoc = JsonDocument.Parse(initReply);
                    Require(initDoc.RootElement.TryGetProperty("result", out JsonElement initRes)
                        && initRes.GetProperty("serverInfo").GetProperty("name").GetString() == "shiftspace",
                        $"initialize 响应异常：{initReply}");
                    JsonElement caps = initRes.GetProperty("capabilities");
                    Require(caps.TryGetProperty("tools", out _)
                        && caps.TryGetProperty("prompts", out _)
                        && caps.TryGetProperty("resources", out _),
                        $"initialize 必须同时宣告 tools / prompts / resources 能力：{initReply}");
                    string? instructions = initRes.GetProperty("instructions").GetString();
                    Require(!string.IsNullOrWhiteSpace(instructions)
                        && instructions!.Length < 450
                        && instructions.Contains("shiftspace_init", StringComparison.Ordinal),
                        $"超薄 initialize.instructions 长度应 < 450 字符并引导调用 shiftspace_init，实际长度：{instructions?.Length}");

                    // 2. notifications/initialized + tools/list（默认仅暴露 3 个路由工具）
                    await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
                    await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
                    await proc.StandardInput.FlushAsync();

                    string? listReply = await ReadLineWithTimeoutAsync(proc.StandardOutput, TimeSpan.FromSeconds(8));
                    Require(!string.IsNullOrWhiteSpace(listReply), "Bridge 未返回 tools/list 响应");
                    Require(listReply!.Length < 2600, $"默认 3 工具路由模式 tools/list 应保持轻量化（<2600 字符），实际：{listReply.Length}");
                    using JsonDocument listDoc = JsonDocument.Parse(listReply);
                    JsonElement tools = listDoc.RootElement.GetProperty("result").GetProperty("tools");
                    var toolNames = new HashSet<string>(StringComparer.Ordinal);
                    foreach (JsonElement t in tools.EnumerateArray())
                    {
                        string name = t.GetProperty("name").GetString() ?? string.Empty;
                        toolNames.Add(name);
                        if (t.TryGetProperty("annotations", out JsonElement ann)
                            && ann.TryGetProperty("destructiveHint", out JsonElement dest))
                        {
                            Require(!dest.GetBoolean(), $"工具 {name} 严禁标记 destructiveHint=true");
                        }
                    }

                    Require(toolNames.Count == 3
                        && toolNames.Contains("shiftspace_init")
                        && toolNames.Contains("shiftspace_query")
                        && toolNames.Contains("shiftspace_propose"),
                        $"默认模式应仅暴露 3 个路由工具，实际：{string.Join(", ", toolNames)}");

                    // 3. prompts/list + prompts/get（含可选 drive 参数与未知名称报错）
                    await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":3,"method":"prompts/list","params":{}}""");
                    await proc.StandardInput.FlushAsync();
                    string? promptsListReply = await ReadLineWithTimeoutAsync(proc.StandardOutput, TimeSpan.FromSeconds(8));
                    Require(!string.IsNullOrWhiteSpace(promptsListReply), "Bridge 未返回 prompts/list 响应");
                    using JsonDocument promptsListDoc = JsonDocument.Parse(promptsListReply!);
                    var promptNames = promptsListDoc.RootElement.GetProperty("result").GetProperty("prompts")
                        .EnumerateArray().Select(p => p.GetProperty("name").GetString() ?? string.Empty).ToHashSet(StringComparer.Ordinal);
                    Require(promptNames.Count == 4
                        && promptNames.Contains("shiftspace_holistic_plan")
                        && promptNames.Contains("shiftspace_migration_plan")
                        && promptNames.Contains("shiftspace_cleanup_diagnosis")
                        && promptNames.Contains("shiftspace_storage_report"),
                        $"prompts/list 应包含 4 个 shiftspace_* 提示词，实际：{string.Join(", ", promptNames)}");

                    await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":4,"method":"prompts/get","params":{"name":"shiftspace_storage_report","arguments":{"drive":"D:\\"}}}""");
                    await proc.StandardInput.FlushAsync();
                    string? promptGetReply = await ReadLineWithTimeoutAsync(proc.StandardOutput, TimeSpan.FromSeconds(8));
                    Require(!string.IsNullOrWhiteSpace(promptGetReply), "Bridge 未返回 prompts/get 响应");
                    using JsonDocument promptGetDoc = JsonDocument.Parse(promptGetReply!);
                    string promptMsgText = promptGetDoc.RootElement.GetProperty("result").GetProperty("messages")[0].GetProperty("content").GetProperty("text").GetString() ?? string.Empty;
                    Require(promptMsgText.Contains("D:", StringComparison.Ordinal)
                        && promptMsgText.Contains("shiftspace MCP", StringComparison.Ordinal)
                        && promptMsgText.Contains("严禁调用", StringComparison.Ordinal),
                        $"prompts/get 渲染内容异常：{promptMsgText}");

                    await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":5,"method":"prompts/get","params":{"name":"unknown_prompt"}}""");
                    await proc.StandardInput.FlushAsync();
                    string? badPromptReply = await ReadLineWithTimeoutAsync(proc.StandardOutput, TimeSpan.FromSeconds(8));
                    using JsonDocument badPromptDoc = JsonDocument.Parse(badPromptReply!);
                    Require(badPromptDoc.RootElement.GetProperty("error").GetProperty("code").GetInt32() == -32602,
                        $"未知 prompt 应返回 -32602，实际：{badPromptReply}");

                    // 4. resources/list + resources/read（3 份按需 Markdown 手册 + 未知 URI 报错）
                    await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":6,"method":"resources/list","params":{}}""");
                    await proc.StandardInput.FlushAsync();
                    string? resListReply = await ReadLineWithTimeoutAsync(proc.StandardOutput, TimeSpan.FromSeconds(8));
                    using JsonDocument resListDoc = JsonDocument.Parse(resListReply!);
                    var resUris = resListDoc.RootElement.GetProperty("result").GetProperty("resources")
                        .EnumerateArray().Select(r => r.GetProperty("uri").GetString() ?? string.Empty).ToHashSet(StringComparer.Ordinal);
                    Require(resUris.Count == 3
                        && resUris.Contains(AiAnalysisGuidanceCatalog.AnalysisPlaybookUri)
                        && resUris.Contains(AiAnalysisGuidanceCatalog.WindowsStorageMapUri)
                        && resUris.Contains(AiAnalysisGuidanceCatalog.ReportTemplateUri),
                        $"resources/list 应包含 3 份手册 URI，实际：{string.Join(", ", resUris)}");

                    await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":7,"method":"resources/read","params":{"uri":"shiftspace://guides/windows-storage-map"}}""");
                    await proc.StandardInput.FlushAsync();
                    string? resReadReply = await ReadLineWithTimeoutAsync(proc.StandardOutput, TimeSpan.FromSeconds(8));
                    using JsonDocument resReadDoc = JsonDocument.Parse(resReadReply!);
                    JsonElement resContent = resReadDoc.RootElement.GetProperty("result").GetProperty("contents")[0];
                    Require(resContent.GetProperty("mimeType").GetString() == "text/markdown"
                        && (resContent.GetProperty("text").GetString() ?? string.Empty).Contains("WinSxS", StringComparison.Ordinal),
                        $"resources/read 返回内容异常：{resReadReply}");

                    await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":8,"method":"resources/read","params":{"uri":"shiftspace://guides/not-exist"}}""");
                    await proc.StandardInput.FlushAsync();
                    string? badResReply = await ReadLineWithTimeoutAsync(proc.StandardOutput, TimeSpan.FromSeconds(8));
                    using JsonDocument badResDoc = JsonDocument.Parse(badResReply!);
                    Require(badResDoc.RootElement.GetProperty("error").GetProperty("code").GetInt32() == -32602,
                        $"未知 resource URI 应返回 -32602，实际：{badResReply}");

                    // 5. 路由白名单拒绝破坏性动作 + 分桶错位/参数错误自愈 Schema + 中文免转义
                    await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"shiftspace_query","arguments":{"action":"execute_migration"}}}""");
                    await proc.StandardInput.FlushAsync();
                    string? forbiddenActionReply = await ReadLineWithTimeoutAsync(proc.StandardOutput, TimeSpan.FromSeconds(8));
                    using JsonDocument forbiddenDoc = JsonDocument.Parse(forbiddenActionReply!);
                    string forbiddenText = forbiddenDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;
                    Require(!forbiddenText.Contains("\\u", StringComparison.Ordinal)
                        && forbiddenText.Contains("\"errorCode\": \"UnsupportedMethod\"", StringComparison.Ordinal)
                        && forbiddenText.Contains("\"validActions\"", StringComparison.Ordinal),
                        $"禁止动作应返回原样中文 UnsupportedMethod + validActions，实际：{forbiddenText}");

                    await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"shiftspace_query","arguments":{"action":"submit_cleanup_proposal"}}}""");
                    await proc.StandardInput.FlushAsync();
                    string? wrongBucketReply = await ReadLineWithTimeoutAsync(proc.StandardOutput, TimeSpan.FromSeconds(8));
                    using JsonDocument wrongBucketDoc = JsonDocument.Parse(wrongBucketReply!);
                    string wrongBucketText = wrongBucketDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;
                    Require(wrongBucketText.Contains("shiftspace_propose", StringComparison.Ordinal)
                        && wrongBucketText.Contains("\"expectedSchema\"", StringComparison.Ordinal),
                        $"分桶错位应返回引导至 shiftspace_propose 与 expectedSchema，实际：{wrongBucketText}");

                    await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"shiftspace_propose","arguments":{"action":"stage_migration_items","params":{"scanId":"bad-guid","items":[]}}}}""");
                    await proc.StandardInput.FlushAsync();
                    string? badParamReply = await ReadLineWithTimeoutAsync(proc.StandardOutput, TimeSpan.FromSeconds(8));
                    using JsonDocument badParamDoc = JsonDocument.Parse(badParamReply!);
                    string badParamText = badParamDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;
                    Require(badParamText.Contains("\"errorCode\": \"InvalidArgument\"", StringComparison.Ordinal)
                        && badParamText.Contains("\"expectedSchema\"", StringComparison.Ordinal),
                        $"参数错误应自动附带 expectedSchema 实现 1 轮自愈，实际：{badParamText}");

                    await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":12,"method":"tools/call","params":{"name":"shiftspace_init","arguments":{"section":"report"}}}""");
                    await proc.StandardInput.FlushAsync();
                    string? initCallReply = await ReadLineWithTimeoutAsync(proc.StandardOutput, TimeSpan.FromSeconds(8));
                    Require(!string.IsNullOrWhiteSpace(initCallReply), "Bridge 未返回 shiftspace_init 响应");
                    using JsonDocument initCallDoc = JsonDocument.Parse(initCallReply!);
                    string initCallText = initCallDoc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;
                    Require(!System.Text.RegularExpressions.Regex.IsMatch(initCallText, @"\\u[4-9][0-9a-fA-F]{3}")
                        && !initCallText.Contains("\\u2192", StringComparison.OrdinalIgnoreCase)
                        && !initCallText.Contains("\\u0060", StringComparison.OrdinalIgnoreCase),
                        $"shiftspace_init 响应文本严禁包含中文/常用符号 \\uXXXX 转义：{initCallText}");
                }
                finally
                {
                    try { proc.StandardInput.Close(); } catch { }
                    if (!proc.WaitForExit(1500))
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { }
                    }
                }
            }

            // ---- B. 兼容模式 --tools=full（暴露全部 24 个强 Schema 独立工具） ----
            var fullPsi = new ProcessStartInfo
            {
                FileName = bridgeExe!,
                Arguments = "--tools=full",
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = new UTF8Encoding(false)
            };

            using (Process fullProc = Process.Start(fullPsi) ?? throw new InvalidOperationException("无法以 --tools=full 启动 ShiftSpace.McpBridge.exe"))
            {
                try
                {
                    await fullProc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""");
                    await fullProc.StandardInput.FlushAsync();
                    string? fullListReply = await ReadLineWithTimeoutAsync(fullProc.StandardOutput, TimeSpan.FromSeconds(8));
                    Require(!string.IsNullOrWhiteSpace(fullListReply), "--tools=full 未返回 tools/list");
                    using JsonDocument fullListDoc = JsonDocument.Parse(fullListReply!);
                    var fullToolNames = new HashSet<string>(StringComparer.Ordinal);
                    foreach (JsonElement t in fullListDoc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray())
                    {
                        fullToolNames.Add(t.GetProperty("name").GetString() ?? string.Empty);
                        Require(!t.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean(), "全量模式所有工具 destructiveHint 必须为 false");
                    }

                    Require(fullToolNames.Count == McpControlPlaneDispatcher.AllWhitelistedTools.Length + 1,
                        $"--tools=full 暴露工具数应为 {McpControlPlaneDispatcher.AllWhitelistedTools.Length + 1}（24 个宿主方法 + 1 个受控唤醒 launch_host_app），实际为 {fullToolNames.Count}");
                    Require(fullToolNames.Contains("start_disk_scan")
                        && fullToolNames.Contains("start_cleanup_scan")
                        && fullToolNames.Contains("stage_migration_items")
                        && fullToolNames.Contains("open_proposal_review")
                        && fullToolNames.Contains("navigate_to_confirmation")
                        && fullToolNames.Contains("launch_host_app"),
                        "--tools=full 缺少四期核心受控工具或 launch_host_app");
                    Require(!fullToolNames.Contains("execute_migration")
                        && !fullToolNames.Contains("execute_cleanup")
                        && !fullToolNames.Contains("delete_files"),
                        "--tools=full 严禁注册任何破坏性执行工具");

                    await fullProc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"get_capabilities","arguments":{}}}""");
                    await fullProc.StandardInput.FlushAsync();
                    string? fullCallReply = await ReadLineWithTimeoutAsync(fullProc.StandardOutput, TimeSpan.FromSeconds(8));
                    Require(!string.IsNullOrWhiteSpace(fullCallReply), "--tools=full 未返回 get_capabilities 响应");
                    using JsonDocument fullCallDoc = JsonDocument.Parse(fullCallReply!);
                    Require(fullCallDoc.RootElement.TryGetProperty("result", out _), $"--tools=full tools/call 响应异常：{fullCallReply}");
                }
                finally
                {
                    try { fullProc.StandardInput.Close(); } catch { }
                    if (!fullProc.WaitForExit(1500))
                    {
                        try { fullProc.Kill(entireProcessTree: true); } catch { }
                    }
                }
            }
        });

        await test("mcp-jit-guidance-and-single-source-of-truth-parity", async () =>
        {
            var singleCDriveEnv = new AiSystemEnvironmentResponse(
                OsDescription: "Microsoft Windows 11",
                OsVersion: "10.0.26100.0",
                OsArchitecture: "X64",
                SystemDrive: "C:",
                IsAdministrator: true,
                IsDeveloperModeEnabled: false,
                CanCreateSymlinks: true,
                CanUseRawNtfsMftScan: true,
                AuthorizedScanCount: 1,
                Drives:
                [
                    new AiDiskVolumeInfoDto("C:", "Windows", "Fixed", "NTFS", 500L << 30, 420L << 30, 80L << 30, 84.0, true, false, null, "系统盘")
                ],
                SpecialFolders: [],
                PrivacyNotice: "test",
                StorageReclaimSummary: new AiBackupAndQuarantineSummaryDto(1, 5L << 30, true, 0, 1, 2L << 30, "存在 1 处待验证迁移备份与 1 批隔离区文件可核实释放。"));

            var toolset = new ReadOnlyAiAnalysisToolset(systemEnvironmentProvider: () => singleCDriveEnv);
            ScanSnapshot snapC = BuildSyntheticDiskSnapshot(@"C:\", "Users", "Demo", "MyMediaArchive");
            CleanupScanSnapshot cleanupSnap = BuildSyntheticCleanupSnapshot();
            toolset.AuthorizeSnapshot(snapC);
            toolset.AuthorizeCleanupSnapshot(cleanupSnap);

            var stub = new StubMcpCoordinator();
            var dispatcher = new McpControlPlaneDispatcher(toolset, stub);

            // 1. get_capabilities 自动下发核心分析准则与手册资源 URI，且物理零执行权不变
            McpIpcResponse capResp = await dispatcher.DispatchAsync(new McpIpcRequest("g1", "tok", "get_capabilities"));
            Require(capResp.Ok && capResp.Result.HasValue, "get_capabilities 应成功");
            McpCapabilitiesResponse? caps = JsonSerializer.Deserialize<McpCapabilitiesResponse>(capResp.Result!.Value.GetRawText(), McpControlPlaneDispatcher.JsonOptions);
            Require(caps is not null && !caps.CanExecuteOperations, "CanExecuteOperations 必须恒为 false");
            Require(caps!.AnalysisPlaybook is { Length: >= 6 }
                && caps.AvailableGuideResources is { Length: 3 },
                "get_capabilities 应下发核心分析准则与 3 个手册资源 URI");

            // 2. get_migration_policy 返回完整规则、官方命令库与五段式报告规范
            AiMigrationPolicyResponse policy = toolset.GetMigrationPolicy();
            Require(policy.GradingAndGranularityRules is { Length: >= 6 }
                && policy.OfficialNativeCommands is { Length: >= 4 }
                && !string.IsNullOrWhiteSpace(policy.ReportStructureGuide),
                "get_migration_policy 应下发完整按需规则、官方命令与报告结构规范");

            // 3. get_system_environment 自动填充单盘前提、管理员免开发者模式与已有备份提示
            AiSystemEnvironmentResponse env = toolset.GetSystemEnvironment();
            Require(env.EnvironmentHints is { Length: >= 3 }
                && env.EnvironmentHints.Any(h => h.Contains("暂不具备跨盘符号链接迁移条件", StringComparison.Ordinal))
                && env.EnvironmentHints.Any(h => h.Contains("管理员身份运行", StringComparison.Ordinal))
                && env.EnvironmentHints.Any(h => h.Contains("待验证迁移备份", StringComparison.Ordinal)),
                $"get_system_environment 应生成完整动态 EnvironmentHints，实际：{string.Join(" | ", env.EnvironmentHints ?? [])}");

            // 4. 扫描摘要与元数据画像携带场景微护栏
            AiScanSummaryResponse scanSummary = toolset.GetScanSummary(snapC.ScanId);
            Require(!string.IsNullOrWhiteSpace(scanSummary.AnalysisHint), "get_scan_summary 应携带 AnalysisHint");
            AiUnknownDirectoryMetadataResponse unknownMeta = toolset.InspectUnknownDirectoryMetadata(snapC.ScanId, 3);
            Require(!string.IsNullOrWhiteSpace(unknownMeta.AnalysisHint)
                && unknownMeta.AnalysisHint!.Contains("latestFileLastWriteUtc", StringComparison.Ordinal),
                "inspect_unknown_directory_metadata 应提醒以 latestFileLastWriteUtc 判断活跃度");
            AiCleanupScanSummaryResponse cleanupSummary = toolset.GetCleanupScanSummary(cleanupSnap.CleanupScanId);
            Require(!string.IsNullOrWhiteSpace(cleanupSummary.AnalysisHint), "get_cleanup_scan_summary 应携带 AnalysisHint");

            // 5. 清理建议提交携带下一步审阅窗引导
            AiCleanupProposalReceipt cleanupReceipt = toolset.SubmitCleanupProposal(new AiCleanupProposalRequest(
                SchemaVersion: 1,
                ClientRequestId: "jit-hint-check-1",
                ScanId: snapC.ScanId,
                CleanupScanId: cleanupSnap.CleanupScanId,
                PolicyVersion: MigrationSafetyPolicy.CurrentPolicyVersion,
                Items: [new AiCleanupProposalItemInput("RuleMatched", "sys-temp-24h", null, "QuarantineSameVolume", 1, "临时文件可安全清理", null)]));
            Require(!string.IsNullOrWhiteSpace(cleanupReceipt.NextStepHint)
                && cleanupReceipt.NextStepHint!.Contains("open_proposal_review", StringComparison.Ordinal),
                "submit_cleanup_proposal 应携带 open_proposal_review 下一步引导");
        });

        await test("mcp-host-launch-registry-security-cooldown-and-polling", async () =>
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "ShiftSpaceHostLaunchTest_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tempDir);
            try
            {
                string regPath = Path.Combine(tempDir, "mcp-host.json");
                string sessionPath = Path.Combine(tempDir, "mcp-session.dat");
                string fakeExe = Path.Combine(tempDir, "清移空间助手-test.exe");
                File.WriteAllText(fakeExe, "stub", Encoding.UTF8);

                var tokenStore = new McpSessionTokenStore(sessionPath);
                var pipeClient = new McpNamedPipeClient(tokenStore, connectTimeoutMs: 500);

                // 1. 未登记时禁止启动
                var registry = new McpHostLaunchRegistry(regPath);
                McpHostLaunchCheckResult missingCheck = registry.CheckLaunchEligibility();
                Require(!missingCheck.CanLaunch && missingCheck.ReasonCode == McpErrorCodes.AppUnavailable,
                    $"未登记时应返回 AppUnavailable，实际：{missingCheck}");

                // 2. Enabled=false 或 AllowLaunchHost=false 必须拒绝
                registry.WriteRegistration(enabled: false, allowLaunchHost: true, executablePathOverride: fakeExe);
                McpHostLaunchCheckResult disabledCheck = registry.CheckLaunchEligibility();
                Require(!disabledCheck.CanLaunch && disabledCheck.ReasonCode == McpErrorCodes.McpDisabled,
                    $"Enabled=false 必须返回 McpDisabled，实际：{disabledCheck}");

                registry.WriteRegistration(enabled: true, allowLaunchHost: false, executablePathOverride: fakeExe);
                McpHostLaunchCheckResult deniedCheck = registry.CheckLaunchEligibility();
                Require(!deniedCheck.CanLaunch && deniedCheck.ReasonCode == McpErrorCodes.PermissionDenied,
                    $"AllowLaunchHost=false 必须返回 PermissionDenied，实际：{deniedCheck}");

                // 3. Shell / 脚本宿主程序（cmd.exe）必须被硬拦截
                string fakeCmd = Path.Combine(tempDir, "cmd.exe");
                File.WriteAllText(fakeCmd, "stub", Encoding.UTF8);
                registry.WriteRegistration(enabled: true, allowLaunchHost: true, executablePathOverride: fakeCmd);
                McpHostLaunchCheckResult shellCheck = registry.CheckLaunchEligibility();
                Require(!shellCheck.CanLaunch && shellCheck.ReasonCode == McpErrorCodes.PermissionDenied,
                    $"cmd.exe 必须命中安全排除清单被拦截，实际：{shellCheck}");

                // 4. 便携版 exe 被移动/删除时应友好返回 NotFound
                registry.WriteRegistration(enabled: true, allowLaunchHost: true, executablePathOverride: Path.Combine(tempDir, "MovedApp.exe"));
                McpHostLaunchCheckResult movedCheck = registry.CheckLaunchEligibility();
                Require(!movedCheck.CanLaunch && movedCheck.ReasonCode == McpErrorCodes.NotFound,
                    $"不存在的主程序路径应返回 NotFound，实际：{movedCheck}");

                // 5. 合法登记校验通过 + UAC 取消 + 30 秒冷却保护
                registry.WriteRegistration(enabled: true, allowLaunchHost: true, executablePathOverride: fakeExe);
                McpHostLaunchCheckResult validCheck = registry.CheckLaunchEligibility();
                Require(validCheck.CanLaunch && string.Equals(validCheck.ExecutablePath, fakeExe, StringComparison.OrdinalIgnoreCase),
                    $"合法登记应校验通过，实际：{validCheck}");

                int launchCalls = 0;
                var cancelRegistry = new McpHostLaunchRegistry(
                    regPath,
                    cooldown: TimeSpan.FromSeconds(30),
                    launcherOverride: _ =>
                    {
                        launchCalls++;
                        return new McpHostLaunchRegistry.McpHostLaunchTriggerResult(Started: false, CancelledByUser: true);
                    });

                McpHostLaunchOutcome cancelOutcome = await cancelRegistry.LaunchAndWaitAsync(pipeClient, waitSeconds: 3);
                Require(!cancelOutcome.Ok && cancelOutcome.Status == "uac_cancelled" && launchCalls == 1,
                    $"用户取消 UAC 应返回 uac_cancelled，实际：{cancelOutcome}");

                McpHostLaunchOutcome cooldownOutcome = await cancelRegistry.LaunchAndWaitAsync(pipeClient, waitSeconds: 3);
                Require(!cooldownOutcome.Ok && cooldownOutcome.Status == "cooldown" && launchCalls == 1,
                    $"30 秒冷却期内再次请求应返回 cooldown 且不重复拉起，实际：{cooldownOutcome}");

                // 6. 模拟成功拉起后宿主管道上线 -> 轮询检测到 launched_and_ready；再次调用直接返回 already_running 不弹 UAC
                var toolset = new ReadOnlyAiAnalysisToolset();
                var stub = new StubMcpCoordinator();
                var dispatcher = new McpControlPlaneDispatcher(toolset, stub);
                using var server = new McpNamedPipeServer(dispatcher, tokenStore);
                int realLaunchCalls = 0;
                var pollingRegistry = new McpHostLaunchRegistry(
                    regPath,
                    cooldown: TimeSpan.FromSeconds(30),
                    launcherOverride: exePath =>
                    {
                        realLaunchCalls++;
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(200);
                            server.Start();
                        });
                        return new McpHostLaunchRegistry.McpHostLaunchTriggerResult(Started: true, CancelledByUser: false);
                    });

                McpHostLaunchOutcome launched = await pollingRegistry.LaunchAndWaitAsync(pipeClient, waitSeconds: 6);
                Require(launched.Ok && launched.Status == "launched_and_ready" && launched.HostReady && realLaunchCalls == 1,
                    $"拉起后管道上线应返回 launched_and_ready，实际：{launched}");

                McpHostLaunchOutcome already = await pollingRegistry.LaunchAndWaitAsync(pipeClient, waitSeconds: 3);
                Require(already.Ok && already.Status == "already_running" && already.AlreadyRunning && realLaunchCalls == 1,
                    $"主程序已在运行时应直接返回 already_running 且不触发新启动，实际：{already}");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });

        await test("mcp-bridge-deployment-extract-skip-and-hotswap", () =>
        {
            // 0. 生产默认部署路径必须落在 ProgramData\ShiftSpace 下且不包含当前 Windows 用户名
            string defaultPath = McpBridgeDeploymentService.GetDefaultBridgeExecutablePath();
            string expectedPrefix = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "ShiftSpace");
            Require(defaultPath.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase)
                && defaultPath.EndsWith("ShiftSpace.McpBridge.exe", StringComparison.OrdinalIgnoreCase),
                $"默认 Bridge 路径应位于 ProgramData\\ShiftSpace 下，实际：{defaultPath}");
            if (!string.IsNullOrWhiteSpace(Environment.UserName))
            {
                Require(!defaultPath.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase),
                    $"默认 Bridge 路径不应泄露当前用户名：{defaultPath}");
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "ShiftSpaceBridgeDeployTest_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tempDir);
            try
            {
                byte[] payloadV1 = Encoding.UTF8.GetBytes("FAKE-MCP-BRIDGE-BINARY-V1-" + new string('A', 2048));
                byte[] payloadV2 = Encoding.UTF8.GetBytes("FAKE-MCP-BRIDGE-BINARY-V2-" + new string('B', 2048));
                string shaV1 = Convert.ToHexString(SHA256.HashData(payloadV1)).ToLowerInvariant();
                string shaV2 = Convert.ToHexString(SHA256.HashData(payloadV2)).ToLowerInvariant();

                static MemoryStream GzipBytes(byte[] raw)
                {
                    var ms = new MemoryStream();
                    using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                    {
                        gz.Write(raw, 0, raw.Length);
                    }
                    ms.Position = 0;
                    return ms;
                }

                // 1. 首次 GZip 释放 + SHA-256 校验
                McpBridgeDeployResult r1 = McpBridgeDeploymentService.DeployFromStream(
                    tempDir, () => GzipBytes(payloadV1), isGzipCompressed: true, expectedSha256Hex: shaV1);
                Require(r1.Outcome == McpBridgeDeployOutcome.Extracted && File.Exists(r1.ExecutablePath),
                    $"首次释放应成功：{r1.Outcome} {r1.Message}");
                Require(File.ReadAllBytes(r1.ExecutablePath).SequenceEqual(payloadV1), "释放内容应与原始载荷一致");

                // 2. SHA-256 一致时跳过写入
                McpBridgeDeployResult r2 = McpBridgeDeploymentService.DeployFromStream(
                    tempDir, () => throw new InvalidOperationException("SHA256 一致时不应重新读取流"), isGzipCompressed: true, expectedSha256Hex: shaV1);
                Require(r2.Outcome == McpBridgeDeployOutcome.AlreadyUpToDate,
                    $"相同 SHA-256 应返回 AlreadyUpToDate，实际：{r2.Outcome}");

                // 3. 模拟外部 Agent 占用旧版 exe（允许共享删除/重命名，符合 Windows 可执行文件映射行为）触发热替换
                using (var locked = new FileStream(r1.ExecutablePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    McpBridgeDeployResult r3 = McpBridgeDeploymentService.DeployFromStream(
                        tempDir, () => GzipBytes(payloadV2), isGzipCompressed: true, expectedSha256Hex: shaV2);
                    Require(r3.Outcome == McpBridgeDeployOutcome.HotSwappedWhileBusy,
                        $"文件被占用时应触发热替换，实际：{r3.Outcome} {r3.Message}");
                }
                Require(File.ReadAllBytes(r1.ExecutablePath).SequenceEqual(payloadV2), "热替换后目标文件应为 V2 载荷");

                // 4. 校验和不匹配必须中止且不破坏现有 V2 文件
                McpBridgeDeployResult rBad = McpBridgeDeploymentService.DeployFromStream(
                    tempDir, () => GzipBytes(payloadV1), isGzipCompressed: true, expectedSha256Hex: "0000000000000000000000000000000000000000000000000000000000000000");
                Require(rBad.Outcome == McpBridgeDeployOutcome.Failed, "错误 SHA-256 必须失败");
                Require(File.ReadAllBytes(r1.ExecutablePath).SequenceEqual(payloadV2), "校验失败不得破坏现有有效文件");

                // 5. 下次部署调用应自动清理 .old 遗留文件
                McpBridgeDeployResult rClean = McpBridgeDeploymentService.DeployFromStream(
                    tempDir, () => GzipBytes(payloadV2), isGzipCompressed: true, expectedSha256Hex: shaV2);
                Require(rClean.Outcome == McpBridgeDeployOutcome.AlreadyUpToDate, "V2 校验应保持 AlreadyUpToDate");
                Require(!Directory.EnumerateFiles(tempDir, "*.old*").Any(), "应自动清理旧版 .old 备份文件");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
            return Task.CompletedTask;
        });

        await test("mcp-wpf-cross-drive-staging-and-inbox-review-cards", () => RunOnStaThread(() =>
        {
            var aiVm = new AiAssistantViewModel();
            Require(!aiVm.ShowMcpConfigPreview && aiVm.ShowMcpConfigPlaceholder,
                "未开启本地 MCP 服务时应隐藏配置 JSON 并显示先开启服务的提示");
            Require(aiVm.McpStarterPrompts.Count == 4
                && aiVm.McpStarterPrompts.All(p =>
                    p.PromptText.Contains("shiftspace MCP", StringComparison.Ordinal)
                    && p.PromptText.Contains("严禁调用", StringComparison.Ordinal)),
                "外部 MCP 应内置 4 条包含 shiftspace MCP 触发引导且严禁绕过使用其他工具清理文件的开箱提示词");
            var diskVm = new DiskScanViewModel();
            diskVm.AiAssistant = aiVm;

            // 构造两块不同磁盘的扫描快照，验证跨盘多快照同时暂存至待迁移清单
            ScanSnapshot snapC = BuildSyntheticDiskSnapshot(@"C:\", "Users", "Demo", "MyMediaArchive");
            ScanSnapshot snapE = BuildSyntheticDiskSnapshot(@"E:\", "Workspace", "Models", "LocalLLM");

            VolumeSnapshotCache.Shared.Put(snapC, "C: 系统盘", 1.0);
            VolumeSnapshotCache.Shared.Put(snapE, "E: 数据盘", 1.0);
            aiVm.Toolset.AuthorizeSnapshot(snapC, replacePreviousSnapshots: false);
            aiVm.Toolset.AuthorizeSnapshot(snapE, replacePreviousSnapshots: false);

            var (okC, msgC) = diskVm.TryAddAiProposalToPlan(snapC.ScanId, 3, @"D:\MigratedData\MyMediaArchive", BatchPlanItemSource.McpProposal);
            Require(okC, $"C 盘节点 MCP 暂存应成功：{msgC}");

            var (okE, msgE) = diskVm.TryAddAiProposalToPlan(snapE.ScanId, 3, @"D:\MigratedData\LocalLLM", BatchPlanItemSource.McpProposal);
            Require(okE, $"跨盘 E 盘节点 MCP 暂存应成功：{msgE}");

            Require(diskVm.PlanItems.Count == 2, "待迁移清单应包含来自两块盘的 2 项");
            Require(diskVm.McpStagedItemCount == 2 && diskVm.HasMcpStagedItems, "应正确统计 MCP 暂存项数量");
            Require(diskVm.PlanItems.All(p => p.Source == BatchPlanItemSource.McpProposal && !p.L3RiskAcknowledged),
                "MCP 暂存项必须标记 McpProposal 且 L3RiskAcknowledged 恒为 false");

            // 添加一条手工条目，验证 ClearMcpStagedItemsCommand 绝不删除手工条目
            diskVm.PlanItems.Add(new BatchPlanRowItem
            {
                SourcePath = @"C:\ManualKeep\Data",
                TargetPath = @"D:\MigratedData\Data",
                Source = BatchPlanItemSource.ScanDiscovery,
                Level = MigrationAdmissionLevel.ManualRiskConfirm
            });
            diskVm.ClearMcpStagedItemsCommand.Execute(null);
            Require(diskVm.PlanItems.Count == 1 && diskVm.PlanItems[0].Source == BatchPlanItemSource.ScanDiscovery,
                "清除 MCP 暂存项不得影响用户手工条目");

            // 验证从 AiProposalInbox 直接构造垃圾清理统一审阅卡片（1/2 档可勾选、3 档谨慎自动禁勾）
            CleanupScanSnapshot cleanupSnap = BuildSyntheticCleanupSnapshot();
            aiVm.Toolset.AuthorizeCleanupSnapshot(cleanupSnap);
            AiCleanupProposalReceipt cleanupReceipt = aiVm.Toolset.SubmitCleanupProposal(new AiCleanupProposalRequest(
                SchemaVersion: 1,
                ClientRequestId: "mcp-clean-review-01",
                ScanId: snapC.ScanId,
                CleanupScanId: cleanupSnap.CleanupScanId,
                PolicyVersion: MigrationSafetyPolicy.CurrentPolicyVersion,
                Items:
                [
                    new AiCleanupProposalItemInput("RuleMatched", "sys-temp-24h", null, "QuarantineSameVolume", 1, "临时文件可安全清理", "无风险"),
                    new AiCleanupProposalItemInput("RuleMatched", "dev-npm-cache", null, "QuarantineSameVolume", 2, "npm 缓存体量大", "下次安装需重下"),
                    new AiCleanupProposalItemInput("RuleMatched", "caution-recycle-bin-all-drives", null, "QuarantineSameVolume", 3, "回收站占用较大", "清空后不可恢复")
                ]));

            List<AiProposalCardItem> cards = aiVm.BuildProposalCardsFromInbox([cleanupReceipt.ProposalId]);
            Require(cards.Count == 3, $"应从 Inbox 直接构造 3 张清理审阅卡片，实际 {cards.Count}");

            AiProposalCardItem? tier1 = cards.FirstOrDefault(c => c.RuleId == "sys-temp-24h");
            AiProposalCardItem? tier2 = cards.FirstOrDefault(c => c.RuleId == "dev-npm-cache");
            AiProposalCardItem? tier3 = cards.FirstOrDefault(c => c.RuleId == "caution-recycle-bin-all-drives");
            Require(tier1 is { CanBatchSelectInModal: true }, "1 档建议卡片在审阅窗中应可勾选");
            Require(tier2 is { CanBatchSelectInModal: true }, "2 档按需卡片在审阅窗中应可勾选");
            Require(tier3 is { CanBatchSelectInModal: false }, "3 档谨慎卡片在审阅窗中必须禁止勾选，仅保留清理页核对");
        }));
    }

    private static ScanSnapshot BuildSyntheticDiskSnapshot(string driveRoot, string level1, string level2, string leaf)
    {
        var vol = new ScanVolumeInfo(
            DriveRoot: driveRoot,
            VolumeLabel: "Data",
            VolumeGuid: @"\\?\Volume{00000000-0000-0000-0000-000000000001}\",
            VolumeSerial: 123456,
            FileSystem: "NTFS",
            TotalBytes: 500L * 1024 * 1024 * 1024,
            FreeBytes: 300L * 1024 * 1024 * 1024,
            SupportsRawMft: true,
            CapabilityReason: "test");

        var pool = new Utf8NamePool();
        var n0 = pool.AddName(driveRoot.TrimEnd('\\'));
        var n1 = pool.AddName(level1);
        var n2 = pool.AddName(level2);
        var n3 = pool.AddName(leaf);

        var nodes = new ScanNodeRecord[]
        {
            new() { NodeId = 0, ParentNodeId = -1, NamePageIndex = n0.PageIndex, NameOffset = n0.Offset, NameLength = n0.Length, Flags = ScanNodeFlags.IsDirectory, LogicalBytes = 4L << 30, UniqueAllocatedBytes = 4L << 30, FileCount = 120 },
            new() { NodeId = 1, ParentNodeId = 0, NamePageIndex = n1.PageIndex, NameOffset = n1.Offset, NameLength = n1.Length, Flags = ScanNodeFlags.IsDirectory, LogicalBytes = 4L << 30, UniqueAllocatedBytes = 4L << 30, FileCount = 120 },
            new() { NodeId = 2, ParentNodeId = 1, NamePageIndex = n2.PageIndex, NameOffset = n2.Offset, NameLength = n2.Length, Flags = ScanNodeFlags.IsDirectory, LogicalBytes = 4L << 30, UniqueAllocatedBytes = 4L << 30, FileCount = 120 },
            new() { NodeId = 3, ParentNodeId = 2, NamePageIndex = n3.PageIndex, NameOffset = n3.Offset, NameLength = n3.Length, Flags = ScanNodeFlags.IsDirectory, LogicalBytes = 4L << 30, UniqueAllocatedBytes = 4L << 30, FileCount = 120 }
        };
        return new ScanSnapshot
        {
            ScanId = Guid.NewGuid(),
            Volume = vol,
            Backend = ScanBackendKind.RawNtfsMft,
            Coverage = ScanCoverageStatus.Complete,
            PolicyVersion = MigrationSafetyPolicy.CurrentPolicyVersion,
            StartedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-2),
            CompletedAtUtc = DateTimeOffset.UtcNow,
            RootNodeId = 0,
            Nodes = nodes,
            CsrOffsets = [0, 1, 2, 3, 3],
            CsrChildren = [1, 2, 3],
            NamePool = pool
        };
    }

    private static CleanupScanSnapshot BuildSyntheticCleanupSnapshot()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        CleanupRuleDefinition r1 = new("sys-temp-24h", "v1", "系统临时文件", "临时文件", CleanupCategory.SystemTempAndShader, CleanupRecommendationTier.Recommended, CleanupExecutionChannel.FileQuarantine, CleanupOfficialApiKind.None, [], [], 24, "可重建", "同卷隔离", true);
        CleanupRuleDefinition r2 = new("dev-npm-cache", "v1", "npm 缓存", "npm 包缓存", CleanupCategory.SoftwareAndDeveloperCache, CleanupRecommendationTier.OnDemand, CleanupExecutionChannel.FileQuarantine, CleanupOfficialApiKind.None, [], [], 0, "下次重下", "同卷隔离", true);
        CleanupRuleDefinition r3 = new("caution-recycle-bin-all-drives", "v1", "全盘回收站", "回收站", CleanupCategory.CautionItems, CleanupRecommendationTier.Caution, CleanupExecutionChannel.OfficialSystemApi, CleanupOfficialApiKind.RecycleBinAllDrives, [], [], 0, "不可恢复", "官方接口", false);

        CleanupRuleScanResult[] results =
        [
            new(r1, [new CleanupPreviewItem("i1", "a.tmp", @"C:\Temp\a.tmp", 500_000_000, now.AddDays(-3).UtcTicks, 1, false, "File")], [], 500_000_000, 10, 0, 0, [], true, "ok", now),
            new(r2, [new CleanupPreviewItem("i2", "npm-cache", @"C:\Users\Demo\AppData\Local\npm-cache", 2_000_000_000, now.AddDays(-5).UtcTicks, 2, true, "Dir")], [], 2_000_000_000, 100, 0, 0, [], true, "ok", now),
            new(r3, [new CleanupPreviewItem("i3", "全盘回收站", "全盘回收站", 1_000_000_000, now.AddDays(-1).UtcTicks, 3, false, "Api")], [], 1_000_000_000, 5, 0, 0, [], true, "ok", now)
        ];

        return new CleanupScanSnapshot(
            CleanupScanId: Guid.NewGuid(),
            ScannedAtUtc: now,
            PolicyVersion: MigrationSafetyPolicy.CurrentPolicyVersion,
            RuleVersion: "test-v1",
            Rules: results,
            TotalReclaimableBytes: 3_500_000_000,
            RecommendedBytes: 500_000_000,
            OnDemandBytes: 2_000_000_000,
            CautionBytes: 1_000_000_000);
    }

    private static string? LocateBuiltBridgeExe()
    {
        string baseDir = AppContext.BaseDirectory;
        string? repoRoot = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", ".."));
        string[] candidates =
        [
            Path.Combine(repoRoot, "MoveFolder.McpBridge", "bin", "publish", "win-x64-aot", "ShiftSpace.McpBridge.exe"),
            Path.Combine(repoRoot, "MoveFolder.McpBridge", "bin", "Release", "net10.0-windows", "ShiftSpace.McpBridge.exe"),
            Path.Combine(repoRoot, "MoveFolder.McpBridge", "bin", "Debug", "net10.0-windows", "ShiftSpace.McpBridge.exe"),
            Path.Combine(baseDir, "ShiftSpace.McpBridge.exe")
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static async Task<string?> ReadLineWithTimeoutAsync(StreamReader reader, TimeSpan timeout)
    {
        Task<string?> readTask = reader.ReadLineAsync();
        Task finished = await Task.WhenAny(readTask, Task.Delay(timeout));
        if (!ReferenceEquals(finished, readTask))
        {
            return null;
        }
        return await readTask;
    }

    private static Task RunOnStaThread(Action action)
    {
        var tcs = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private sealed class StubMcpCoordinator : IMcpHostCoordinator
    {
        public McpPermissionsSnapshot Permissions { get; set; } = new(true, true, true, true, false, false);
        public bool IsOperationBusy { get; set; }
        public McpNavigateRequest? LastNavigateRequest { get; private set; }

        public McpPermissionsSnapshot GetPermissions() => Permissions;

        public Task<McpScanJobResult> StartDiskScanAsync(McpStartDiskScanRequest request, CancellationToken ct = default) =>
            Task.FromResult(new McpScanJobResult("job-1", "disk_scan", "completed", 100, "ok", true, Guid.NewGuid()));

        public Task<McpScanJobResult> StartCleanupScanAsync(McpStartCleanupScanRequest request, CancellationToken ct = default) =>
            Task.FromResult(new McpScanJobResult("job-2", "cleanup_scan", "completed", 100, "ok", false, CleanupScanId: Guid.NewGuid()));

        public McpScanJobResult? GetScanJobStatus(string jobId) =>
            new(jobId, "disk_scan", "completed", 100, "ok", false, Guid.NewGuid());

        public McpCancelScanJobResponse CancelScanJob(string jobId) =>
            new(jobId, true, "cancelled");

        public Task<McpStageMigrationResponse> StageMigrationItemsAsync(McpStageMigrationRequest request, CancellationToken ct = default) =>
            Task.FromResult(new McpStageMigrationResponse(request.ScanId, request.Items.Length, 0, 0, true, true, "ok", [], ReadOnlyAiAnalysisToolset.MandatoryDisclaimer));

        public Task<McpStagedQueueResponse> GetStagedMigrationQueueAsync(CancellationToken ct = default) =>
            Task.FromResult(new McpStagedQueueResponse(0, 0, 0, false, false, "empty", []));

        public Task<McpRemoveStagedMigrationResponse> RemoveStagedMigrationItemsAsync(McpRemoveStagedMigrationRequest request, CancellationToken ct = default) =>
            Task.FromResult(new McpRemoveStagedMigrationResponse(0, 0, 0, "ok"));

        public Task<McpOpenProposalReviewResponse> OpenProposalReviewAsync(McpOpenProposalReviewRequest request, CancellationToken ct = default) =>
            Task.FromResult(new McpOpenProposalReviewResponse(true, 1, 1, request.Title ?? "审阅", "opened"));

        public Task<McpNavigateResponse> NavigateToConfirmationAsync(McpNavigateRequest request, CancellationToken ct = default)
        {
            LastNavigateRequest = request;
            return Task.FromResult(new McpNavigateResponse(true, request.Target, request.BringToFront, "navigated"));
        }
    }
}
