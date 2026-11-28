using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using MigrationCore.Models.Mcp;

namespace MigrationCore.Services.Mcp;

/// <summary>
/// 供外部普通权限进程 MoveFolder.McpBridge.exe 使用的本地受限 Named Pipe 客户端：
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

    public async Task<McpIpcResponse> InvokeAsync(string method, object? parameters = null, CancellationToken ct = default)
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
                ErrorMessage: readError ?? "目录迁移工具未运行或未开启本地 MCP 服务。");
        }

        if (!IsHostProcessAlive(descriptor.ProcessId))
        {
            return new McpIpcResponse(
                requestId,
                Ok: false,
                ErrorCode: McpErrorCodes.AppUnavailable,
                ErrorMessage: "检测到上次遗留的 MCP 会话文件，但目录迁移工具主进程已退出；请先重新打开目录迁移工具并开启本地 MCP 服务。");
        }

        JsonElement? paramElement = parameters is null
            ? null
            : parameters is JsonElement existingElement
                ? existingElement
                : JsonSerializer.SerializeToElement(parameters, McpControlPlaneDispatcher.JsonOptions);

        var ipcRequest = new McpIpcRequest(requestId, plainToken, method, paramElement);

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

            string payload = JsonSerializer.Serialize(ipcRequest, McpControlPlaneDispatcher.JsonOptions);
            await writer.WriteLineAsync(payload.AsMemory(), ct).ConfigureAwait(false);

            string? responseLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(responseLine))
            {
                return new McpIpcResponse(
                    requestId,
                    Ok: false,
                    ErrorCode: McpErrorCodes.AppUnavailable,
                    ErrorMessage: "目录迁移工具已关闭或中断了本地 MCP 连接。");
            }

            McpIpcResponse? parsed = JsonSerializer.Deserialize<McpIpcResponse>(responseLine, McpControlPlaneDispatcher.JsonOptions);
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
                ErrorMessage: "连接目录迁移工具本地 MCP 管道超时，请确认主程序正在运行且已开启本地 MCP 服务。");
        }
        catch (UnauthorizedAccessException)
        {
            return new McpIpcResponse(
                requestId,
                Ok: false,
                ErrorCode: McpErrorCodes.Unauthorized,
                ErrorMessage: "无权限访问目录迁移工具本地 MCP 管道（请确认外部 Agent 与目录迁移工具运行在同一 Windows 登录用户下）。");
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
