using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using MigrationCore.Models.Mcp;

namespace MigrationCore.Services.Mcp;

/// <summary>
/// WPF 主进程侧受限 Named Pipe MCP 服务端：
/// 1. 启动时生成高熵会话令牌并经 DPAPI 写入 mcp-session.dat；
/// 2. 监听带 S:(ML;;NW;;;ME) 的本地受限 Named Pipe，校验对端 User SID 与会话令牌；
/// 3. 将已鉴权请求转交 McpControlPlaneDispatcher，关闭或退出时立即销毁会话文件与管道。
/// </summary>
public sealed class McpNamedPipeServer : IDisposable
{
    public const int MaxFrameBytes = 4 * 1024 * 1024;

    private readonly McpControlPlaneDispatcher _dispatcher;
    private readonly McpSessionTokenStore _tokenStore;
    private readonly Lock _lifecycleSync = new();

    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;
    private Task? _sessionSelfHealTask;
    private string? _pipeName;
    private string? _sessionToken;
    private string? _currentUserSid;
    private int _activeClientCount;
    private bool _disposed;

    public bool IsRunning
    {
        get
        {
            lock (_lifecycleSync)
            {
                return _cts is not null && !_cts.IsCancellationRequested;
            }
        }
    }

    public string? PipeName
    {
        get
        {
            lock (_lifecycleSync)
            {
                return _pipeName;
            }
        }
    }

    public int ActiveClientCount => Volatile.Read(ref _activeClientCount);

    public event EventHandler<int>? ActiveClientCountChanged;

    public McpNamedPipeServer(
        McpControlPlaneDispatcher dispatcher,
        McpSessionTokenStore? tokenStore = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _tokenStore = tokenStore ?? new McpSessionTokenStore();
    }

    public McpSessionDescriptor Start()
    {
        lock (_lifecycleSync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_cts is not null && !_cts.IsCancellationRequested && _pipeName is not null && _sessionToken is not null)
            {
                return _tokenStore.WriteSession(_pipeName, _sessionToken, McpControlPlaneDispatcher.ProtocolVersion);
            }

            string userSid = McpSessionTokenStore.GetCurrentUserSid();
            string pipeName = McpSessionTokenStore.BuildUniquePipeName(userSid);
            string token = McpSessionTokenStore.GenerateSessionToken();

            // 首个管道实例在 Start() 内同步创建，确保管道与安全描述符立即就绪且无抢注窗口
            NamedPipeServerStream firstPipe = McpNamedPipeSecurity.CreateRestrictedServerStream(
                pipeName,
                userSid,
                isFirstInstance: true);

            try
            {
                McpSessionDescriptor descriptor = _tokenStore.WriteSession(pipeName, token, McpControlPlaneDispatcher.ProtocolVersion);

                _currentUserSid = userSid;
                _pipeName = pipeName;
                _sessionToken = token;
                _cts = new CancellationTokenSource();
                CancellationToken ct = _cts.Token;
                _acceptLoopTask = Task.Run(() => RunAcceptLoopAsync(firstPipe, pipeName, userSid, token, ct), CancellationToken.None);
                _sessionSelfHealTask = Task.Run(() => RunSessionSelfHealLoopAsync(pipeName, token, ct), CancellationToken.None);
                return descriptor;
            }
            catch
            {
                firstPipe.Dispose();
                _tokenStore.DeleteSessionFileIfOwnedByCurrentProcess(pipeName);
                throw;
            }
        }
    }

    public void Stop()
    {
        CancellationTokenSource? ctsToCancel;
        string? ownedPipeName;
        lock (_lifecycleSync)
        {
            ctsToCancel = _cts;
            ownedPipeName = _pipeName;
            _cts = null;
            _pipeName = null;
            _sessionToken = null;
            _acceptLoopTask = null;
            _sessionSelfHealTask = null;
        }

        _tokenStore.DeleteSessionFileIfOwnedByCurrentProcess(ownedPipeName);

        if (ctsToCancel is not null)
        {
            try { ctsToCancel.Cancel(); } catch { }
            ctsToCancel.Dispose();
        }
    }

    /// <summary>
    /// 校验当前运行中 MCP 服务对应的 mcp-session.dat 是否健康：
    /// 若文件丢失、损坏，或被已退出的旧进程/异常进程覆盖，立即重写回当前存活主进程的会话描述。
    /// 若被另一个仍在运行的活跃主进程接管，则尊重该活跃实例而不争抢覆盖。
    /// </summary>
    public bool EnsureSessionFileHealthy()
    {
        string? pipeName;
        string? sessionToken;
        lock (_lifecycleSync)
        {
            if (_disposed || _cts is null || _cts.IsCancellationRequested || _pipeName is null || _sessionToken is null)
            {
                return false;
            }
            pipeName = _pipeName;
            sessionToken = _sessionToken;
        }

        return EnsureSessionFileHealthyCore(pipeName, sessionToken);
    }

    private async Task RunSessionSelfHealLoopAsync(string pipeName, string sessionToken, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(3000, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) break;
                EnsureSessionFileHealthyCore(pipeName, sessionToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // 自愈巡检为非致命守护逻辑，忽略瞬时 IO 竞争
            }
        }
    }

    private bool EnsureSessionFileHealthyCore(string pipeName, string sessionToken)
    {
        if (_tokenStore.TryReadDescriptorMetadata(out McpSessionDescriptor? existing) && existing is not null)
        {
            if (existing.ProcessId == Environment.ProcessId
                && string.Equals(existing.PipeName, pipeName, StringComparison.Ordinal))
            {
                return false;
            }

            if (existing.ProcessId != Environment.ProcessId && IsProcessAlive(existing.ProcessId))
            {
                // 另一个真实存活的主程序实例正在接管会话，避免双实例互相抢写
                return false;
            }
        }

        lock (_lifecycleSync)
        {
            if (_disposed || _cts is null || _cts.IsCancellationRequested || !string.Equals(_pipeName, pipeName, StringComparison.Ordinal))
            {
                return false;
            }

            _tokenStore.WriteSession(pipeName, sessionToken, McpControlPlaneDispatcher.ProtocolVersion);
            return true;
        }
    }

    private static bool IsProcessAlive(int pid)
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

    private async Task RunAcceptLoopAsync(
        NamedPipeServerStream firstPipe,
        string pipeName,
        string expectedUserSid,
        string expectedToken,
        CancellationToken ct)
    {
        NamedPipeServerStream? currentPipe = firstPipe;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                currentPipe ??= McpNamedPipeSecurity.CreateRestrictedServerStream(
                    pipeName,
                    expectedUserSid,
                    isFirstInstance: false);

                await currentPipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                NamedPipeServerStream connectedPipe = currentPipe;
                currentPipe = null;

                _ = Task.Run(() => HandleClientAsync(connectedPipe, expectedUserSid, expectedToken, ct), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                currentPipe?.Dispose();
                currentPipe = null;
                try { await Task.Delay(120, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        currentPipe?.Dispose();
    }

    private async Task HandleClientAsync(
        NamedPipeServerStream pipe,
        string expectedUserSid,
        string expectedToken,
        CancellationToken ct)
    {
        int count = Interlocked.Increment(ref _activeClientCount);
        ActiveClientCountChanged?.Invoke(this, count);

        try
        {
            await using (pipe.ConfigureAwait(false))
            {
                using var reader = new StreamReader(pipe, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 8192, leaveOpen: true);
                await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), bufferSize: 8192, leaveOpen: true) { AutoFlush = true };

                bool sidVerified = false;

                while (pipe.IsConnected && !ct.IsCancellationRequested)
                {
                    string? line = await ReadBoundedLineAsync(reader, MaxFrameBytes, ct).ConfigureAwait(false);
                    if (line is null)
                    {
                        break;
                    }

                    if (!sidVerified)
                    {
                        // Windows Named Pipe 需至少读入 1 次客户端数据后才能安全 Impersonate 校验客户端 SID
                        if (!McpNamedPipeSecurity.VerifyConnectedClientSid(pipe, expectedUserSid, out _))
                        {
                            var denied = new McpIpcResponse(string.Empty, Ok: false, ErrorCode: McpErrorCodes.Unauthorized, ErrorMessage: "对端进程用户 SID 与主程序不一致，已断开连接。");
                            await writer.WriteLineAsync(JsonSerializer.Serialize(denied, McpControlPlaneDispatcher.JsonOptions)).ConfigureAwait(false);
                            break;
                        }
                        sidVerified = true;
                    }

                    McpIpcRequest? req;
                    try
                    {
                        req = JsonSerializer.Deserialize<McpIpcRequest>(line, McpControlPlaneDispatcher.JsonOptions);
                    }
                    catch (Exception ex)
                    {
                        var parseErr = new McpIpcResponse(string.Empty, Ok: false, ErrorCode: McpErrorCodes.InvalidArgument, ErrorMessage: $"请求 JSON 格式错误：{ex.Message}");
                        await writer.WriteLineAsync(JsonSerializer.Serialize(parseErr, McpControlPlaneDispatcher.JsonOptions)).ConfigureAwait(false);
                        continue;
                    }

                    if (req is null)
                    {
                        var emptyErr = new McpIpcResponse(string.Empty, Ok: false, ErrorCode: McpErrorCodes.InvalidArgument, ErrorMessage: "请求体为空。");
                        await writer.WriteLineAsync(JsonSerializer.Serialize(emptyErr, McpControlPlaneDispatcher.JsonOptions)).ConfigureAwait(false);
                        continue;
                    }

                    if (!McpSessionTokenStore.VerifyToken(expectedToken, req.SessionToken))
                    {
                        var authErr = new McpIpcResponse(req.RequestId, Ok: false, ErrorCode: McpErrorCodes.Unauthorized, ErrorMessage: "MCP 会话令牌校验失败，请重新连接或确认主程序已开启 MCP。");
                        await writer.WriteLineAsync(JsonSerializer.Serialize(authErr, McpControlPlaneDispatcher.JsonOptions)).ConfigureAwait(false);
                        continue;
                    }

                    McpIpcResponse response = await _dispatcher.DispatchAsync(req, ct).ConfigureAwait(false);
                    string responseLine = JsonSerializer.Serialize(response, McpControlPlaneDispatcher.JsonOptions);
                    await writer.WriteLineAsync(responseLine.AsMemory(), ct).ConfigureAwait(false);
                }
            }
        }
        catch
        {
            // 客户端正常断开或取消，不抛未处理异常
        }
        finally
        {
            int nextCount = Interlocked.Decrement(ref _activeClientCount);
            ActiveClientCountChanged?.Invoke(this, Math.Max(0, nextCount));
        }
    }

    private static async Task<string?> ReadBoundedLineAsync(StreamReader reader, int maxChars, CancellationToken ct)
    {
        string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
        if (line is null) return null;
        if (line.Length > maxChars)
        {
            throw new InvalidDataException($"MCP IPC 单帧超出最大长度限制（{maxChars} 字符）。");
        }
        return line;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
