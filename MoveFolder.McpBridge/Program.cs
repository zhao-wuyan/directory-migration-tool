using System.Buffers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using MigrationCore.Services.Ai;
using MigrationCore.Services.Mcp;
using MoveFolder.McpBridge;

// 零反射 NativeAOT 本地 stdio MCP JSON-RPC 2.0 桥接进程：
// - stdout 严格仅输出单行 UTF-8 MCP JSON-RPC 帧（启用 CJK 免转义编码，避免 \uXXXX 膨胀）；
// - 所有异常与诊断仅输出至 stderr；
// - 默认启用渐进式 3 工具路由代理模式（shiftspace_init / shiftspace_query / shiftspace_propose），
//   并支持 --tools=full 启动参数兼容 24 个独立工具直出；
// - 同步实现 MCP Prompts（4 个 shiftspace_*）与 MCP Resources（3 份按需手册）；
// - 通过受限 Named Pipe + DPAPI 会话令牌转发至高完整性宿主，物理零执行权。
bool fullToolsMode = args.Any(a =>
    a.Equals("--tools=full", StringComparison.OrdinalIgnoreCase)
    || a.Equals("--full-tools", StringComparison.OrdinalIgnoreCase));

string serverVersion = typeof(DirectoryMigrationMcpTools).Assembly
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?
    .Split('+')[0] ?? "2.0.0";

var client = new McpNamedPipeClient();
var tools = new DirectoryMigrationMcpTools(client, fullToolsMode);

var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
using var stdin = new StreamReader(Console.OpenStandardInput(), utf8NoBom, detectEncodingFromByteOrderMarks: true, bufferSize: 16384);
await using var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8NoBom, bufferSize: 16384) { NewLine = "\n" };

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var writeLock = new SemaphoreSlim(1, 1);

while (!cts.IsCancellationRequested)
{
    string? line;
    try
    {
        line = await stdin.ReadLineAsync(cts.Token).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
        break;
    }

    if (line is null)
    {
        break;
    }

    line = line.TrimStart('\uFEFF');
    if (string.IsNullOrWhiteSpace(line))
    {
        continue;
    }

    string? responseJson = await ProcessLineAsync(line, tools, serverVersion, cts.Token).ConfigureAwait(false);
    if (responseJson is null)
    {
        continue;
    }

    await writeLock.WaitAsync(cts.Token).ConfigureAwait(false);
    try
    {
        await stdout.WriteLineAsync(responseJson.AsMemory(), cts.Token).ConfigureAwait(false);
        await stdout.FlushAsync(cts.Token).ConfigureAwait(false);
    }
    finally
    {
        writeLock.Release();
    }
}

static async Task<string?> ProcessLineAsync(
    string line,
    DirectoryMigrationMcpTools tools,
    string serverVersion,
    CancellationToken ct)
{
    JsonDocument doc;
    try
    {
        doc = JsonDocument.Parse(line);
    }
    catch (JsonException ex)
    {
        return BuildErrorResponse(null, -32700, $"Parse error: {ex.Message}");
    }

    using (doc)
    {
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return BuildErrorResponse(null, -32600, "Invalid Request: expected JSON object.");
        }

        bool hasId = root.TryGetProperty("id", out JsonElement idElement)
            && idElement.ValueKind != JsonValueKind.Undefined;
        JsonElement? requestId = hasId ? idElement : null;

        if (!root.TryGetProperty("method", out JsonElement methodEl) || methodEl.ValueKind != JsonValueKind.String)
        {
            return hasId ? BuildErrorResponse(requestId, -32600, "Invalid Request: missing method.") : null;
        }

        string method = methodEl.GetString() ?? string.Empty;
        JsonElement? paramsEl = root.TryGetProperty("params", out JsonElement p) ? p : null;

        // 通知帧（无 id 或 notifications/*）按 JSON-RPC 2.0 / MCP 规范不返回响应
        if (!hasId || method.StartsWith("notifications/", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            switch (method)
            {
                case "initialize":
                {
                    string requestedVersion = "2025-03-26";
                    if (paramsEl is { ValueKind: JsonValueKind.Object } initParams
                        && initParams.TryGetProperty("protocolVersion", out JsonElement pv)
                        && pv.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(pv.GetString()))
                    {
                        requestedVersion = pv.GetString()!;
                    }

                    return BuildResultResponse(requestId, w =>
                    {
                        w.WriteStartObject();
                        w.WriteString("protocolVersion", requestedVersion);
                        w.WritePropertyName("capabilities");
                        w.WriteStartObject();
                        w.WritePropertyName("tools");
                        w.WriteStartObject();
                        w.WriteBoolean("listChanged", false);
                        w.WriteEndObject();
                        w.WritePropertyName("prompts");
                        w.WriteStartObject();
                        w.WriteBoolean("listChanged", false);
                        w.WriteEndObject();
                        w.WritePropertyName("resources");
                        w.WriteStartObject();
                        w.WriteBoolean("subscribe", false);
                        w.WriteBoolean("listChanged", false);
                        w.WriteEndObject();
                        w.WriteEndObject();
                        w.WritePropertyName("serverInfo");
                        w.WriteStartObject();
                        w.WriteString("name", DirectoryMigrationMcpTools.ServerName);
                        w.WriteString("version", serverVersion);
                        w.WriteEndObject();
                        w.WriteString("instructions", DirectoryMigrationMcpTools.ServerInstructions);
                        w.WriteEndObject();
                    });
                }

                case "ping":
                    return BuildResultResponse(requestId, w =>
                    {
                        w.WriteStartObject();
                        w.WriteEndObject();
                    });

                case "tools/list":
                    return BuildResultResponse(requestId, tools.WriteToolsListResult);

                case "resources/list":
                    return BuildResultResponse(requestId, DirectoryMigrationMcpTools.WriteResourcesListResult);

                case "resources/read":
                {
                    if (paramsEl is not { ValueKind: JsonValueKind.Object } readParams
                        || !readParams.TryGetProperty("uri", out JsonElement uriEl)
                        || uriEl.ValueKind != JsonValueKind.String)
                    {
                        return BuildErrorResponse(requestId, -32602, "Invalid params: missing resource uri.");
                    }

                    string uri = uriEl.GetString() ?? string.Empty;
                    McpGuideResourceSpec? resource = AiAnalysisGuidanceCatalog.FindResourceByUri(uri);
                    if (resource is null)
                    {
                        return BuildErrorResponse(
                            requestId,
                            -32602,
                            $"Unknown resource uri: {uri}. Available: {string.Join(", ", AiAnalysisGuidanceCatalog.AvailableGuideResourceUris)}");
                    }

                    return BuildResultResponse(requestId, w => DirectoryMigrationMcpTools.WriteResourceReadResult(w, resource));
                }

                case "prompts/list":
                    return BuildResultResponse(requestId, DirectoryMigrationMcpTools.WritePromptsListResult);

                case "prompts/get":
                {
                    if (paramsEl is not { ValueKind: JsonValueKind.Object } promptParams
                        || !promptParams.TryGetProperty("name", out JsonElement nameEl)
                        || nameEl.ValueKind != JsonValueKind.String)
                    {
                        return BuildErrorResponse(requestId, -32602, "Invalid params: missing prompt name.");
                    }

                    string promptName = nameEl.GetString() ?? string.Empty;
                    McpPromptSpec? prompt = AiAnalysisGuidanceCatalog.FindPromptByName(promptName);
                    if (prompt is null)
                    {
                        string availableNames = string.Join(", ", AiAnalysisGuidanceCatalog.McpPrompts.Select(x => x.Name));
                        return BuildErrorResponse(
                            requestId,
                            -32602,
                            $"Unknown prompt name: {promptName}. Available: {availableNames}");
                    }

                    string? driveArg = null;
                    if (promptParams.TryGetProperty("arguments", out JsonElement promptArgs)
                        && promptArgs.ValueKind == JsonValueKind.Object
                        && promptArgs.TryGetProperty("drive", out JsonElement driveEl)
                        && driveEl.ValueKind == JsonValueKind.String)
                    {
                        driveArg = driveEl.GetString();
                    }

                    return BuildResultResponse(requestId, w => DirectoryMigrationMcpTools.WritePromptGetResult(w, prompt, driveArg));
                }

                case "tools/call":
                {
                    if (paramsEl is not { ValueKind: JsonValueKind.Object } callParams
                        || !callParams.TryGetProperty("name", out JsonElement nameEl)
                        || nameEl.ValueKind != JsonValueKind.String)
                    {
                        return BuildErrorResponse(requestId, -32602, "Invalid params: missing tool name.");
                    }

                    string toolName = nameEl.GetString() ?? string.Empty;
                    if (!tools.IsExposedTool(toolName))
                    {
                        return BuildErrorResponse(requestId, -32602, $"Unknown or forbidden tool: {toolName}");
                    }

                    JsonElement? argsEl = callParams.TryGetProperty("arguments", out JsonElement a) ? a : null;
                    string textResult = await tools.InvokeToolAsync(toolName, argsEl, ct).ConfigureAwait(false);

                    return BuildResultResponse(requestId, w =>
                    {
                        w.WriteStartObject();
                        w.WritePropertyName("content");
                        w.WriteStartArray();
                        w.WriteStartObject();
                        w.WriteString("type", "text");
                        w.WriteString("text", textResult);
                        w.WriteEndObject();
                        w.WriteEndArray();
                        w.WriteBoolean("isError", false);
                        w.WriteEndObject();
                    });
                }

                default:
                    return BuildErrorResponse(requestId, -32601, $"Method not found: {method}");
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[ShiftSpace.McpBridge] Error handling '{method}': {ex.Message}");
            return BuildErrorResponse(requestId, -32603, ex.Message);
        }
    }
}

static string BuildResultResponse(JsonElement? id, Action<Utf8JsonWriter> writeResult)
{
    var buffer = new ArrayBufferWriter<byte>();
    using (var writer = new Utf8JsonWriter(buffer, DirectoryMigrationMcpTools.CompactWriterOptions))
    {
        writer.WriteStartObject();
        writer.WriteString("jsonrpc", "2.0");
        WriteId(writer, id);
        writer.WritePropertyName("result");
        writeResult(writer);
        writer.WriteEndObject();
    }
    return Encoding.UTF8.GetString(buffer.WrittenSpan);
}

static string BuildErrorResponse(JsonElement? id, int code, string message)
{
    var buffer = new ArrayBufferWriter<byte>();
    using (var writer = new Utf8JsonWriter(buffer, DirectoryMigrationMcpTools.CompactWriterOptions))
    {
        writer.WriteStartObject();
        writer.WriteString("jsonrpc", "2.0");
        WriteId(writer, id);
        writer.WritePropertyName("error");
        writer.WriteStartObject();
        writer.WriteNumber("code", code);
        writer.WriteString("message", message);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }
    return Encoding.UTF8.GetString(buffer.WrittenSpan);
}

static void WriteId(Utf8JsonWriter writer, JsonElement? id)
{
    writer.WritePropertyName("id");
    if (id.HasValue && id.Value.ValueKind != JsonValueKind.Undefined)
    {
        id.Value.WriteTo(writer);
    }
    else
    {
        writer.WriteNullValue();
    }
}
