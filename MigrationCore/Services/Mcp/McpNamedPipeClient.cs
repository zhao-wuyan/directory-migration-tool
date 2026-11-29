using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using MigrationCore.Models.Mcp;

namespace MigrationCore.Services.Mcp;

/// <summary>
/// 供外部普通权限进程 ShiftSpace.McpBridge.exe 使用的本地受限 Named Pipe 客户端：
/// 1. 仅从当前用户受 DPAPI 保护的 mcp-session.dat 发现管道与短期令牌；
/// 2. 绝不隐式拉起高完整性 WPF 主进程；
/// 3. 主程序未运行或未开启 MCP 时返回结构化 AppUnavailable / McpDisabled。
/// </summary>
public sealed class McpNamedPipeClient
{
    private readonly McpSessionTokenStore _tokenStore;
    private readonly int _connectTimeoutMs;

    public McpNamedPipeClient(McpSessionTokenStore? tokenStore = null, int connectTimeoutMs = 3000)
    {
        _tokenStore = tokenStore ?? new McpSessionTokenStore();
        _connectTimeoutMs = Math.Clamp(connectTimeoutMs, 500, 15000);
    }

#if !MCP_BRIDGE_STANDALONE
    public Task<McpIpcResponse> InvokeAsync(string method, object? parameters = null, CancellationToken ct = default)
    {
        JsonElement? paramElement = parameters is null
            ? null
            : parameters is JsonElement existingElement
                ? existingElement
                : JsonSerializer.SerializeToElement(parameters, McpWireJson.Options);

        return InvokeRawAsync(method, paramElement, ct);
    }
#endif

    public async Task<McpIpcResponse> InvokeRawAsync(string method, JsonElement? parameters = null, CancellationToken ct = default)
    {
        string requestId = Guid.NewGuid().ToString("N")[..12];

        if (!_tokenStore.TryReadSession(out McpSessionDescriptor? descriptor, out string? plainToken, out string? readError)
            || descriptor is null
            || string.IsNullOrWhiteSpace(plainToken))
        {
            return new McpIpcResponse(
                requestId,
                Ok: false,
                ErrorCode: McpErrorCodes.AppUnavailable,
                ErrorMessage: readError ?? "清移空间助手未运行或未开启本地 MCP 服务。");
        }

        if (!IsHostProcessAlive(descriptor.ProcessId))
        {
            return new McpIpcResponse(
                requestId,
                Ok: false,
                ErrorCode: McpErrorCodes.StaleSession,
                ErrorMessage: $"检测到过期的 MCP 会话文件（记录宿主 PID={descriptor.ProcessId} 已退出）；若清移空间助手正在运行，请稍候自动修复或在「外部 MCP」中重开开关以刷新会话。");
        }

        var ipcRequest = new McpIpcRequest(requestId, plainToken, method, parameters);

        try
        {
            using var pipe = new NamedPipeClientStream(
                serverName: ".",
                pipeName: descriptor.PipeName,
                direction: PipeDirection.InOut,
                options: PipeOptions.Asynchronous,
                impersonationLevel: TokenImpersonationLevel.Identification);

            await pipe.ConnectAsync(_connectTimeoutMs, ct).ConfigureAwait(false);

            using var reader = new StreamReader(pipe, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 8192, leaveOpen: true);
            await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), bufferSize: 8192, leaveOpen: true) { AutoFlush = true };

            string payload = JsonSerializer.Serialize(ipcRequest, McpWireJsonContext.Default.McpIpcRequest);
            await writer.WriteLineAsync(payload.AsMemory(), ct).ConfigureAwait(false);

            string? responseLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(responseLine))
            {
                return new McpIpcResponse(
                    requestId,
                    Ok: false,
                    ErrorCode: McpErrorCodes.AppUnavailable,
                    ErrorMessage: "清移空间助手已关闭或中断了本地 MCP 连接。");
            }

            McpIpcResponse? parsed = JsonSerializer.Deserialize(responseLine, McpWireJsonContext.Default.McpIpcResponse);
            return parsed ?? new McpIpcResponse(
                requestId,
                Ok: false,
                ErrorCode: McpErrorCodes.InternalError,
                ErrorMessage: "解析主程序 MCP 响应失败。");
        }
        catch (TimeoutException)
        {
            return new McpIpcResponse(
                requestId,
                Ok: false,
                ErrorCode: McpErrorCodes.AppUnavailable,
                ErrorMessage: "连接清移空间助手本地 MCP 管道超时，请确认主程序正在运行且已开启本地 MCP 服务。");
        }
        catch (UnauthorizedAccessException)
        {
            return new McpIpcResponse(
                requestId,
                Ok: false,
                ErrorCode: McpErrorCodes.Unauthorized,
                ErrorMessage: "无权限访问清移空间助手本地 MCP 管道（请确认外部 Agent 与清移空间助手运行在同一 Windows 登录用户下）。");
        }
        catch (IOException ex)
        {
            return new McpIpcResponse(
                requestId,
                Ok: false,
                ErrorCode: McpErrorCodes.AppUnavailable,
                ErrorMessage: $"本地 MCP 管道通信中断：{ex.Message}");
        }
    }

    private static bool IsHostProcessAlive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using Process proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch
        {
            return false;
        }
    }
}
