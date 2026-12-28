using System.Text;
using System.Text.Json;

namespace UGEVR.Controller;

internal sealed class AgentMcpServer(AgentTools tools)
{
    internal const string Usage = "UGEVR mcp [--session-dir PATH] [--storage-root PATH] [--game-id ID]";
    const string LatestProtocol = "2025-11-25";
    const int MaximumFrame = 256 * 1024;
    static readonly (string Uri, string Name, string Tool, bool Recent)[] Resources =
    [
        ("ugevr://session/context", "VR session context", "ugevr_get_session_context", false),
        ("ugevr://session/profile", "Game profile", "ugevr_get_profile", false),
        ("ugevr://session/chat", "Recent headset chat", "ugevr_read_chat", true)
    ];

    bool initializing;
    bool initialized;
    string protocolVersion = LatestProtocol;

    internal async Task RunAsync(TextReader input, TextWriter output, CancellationToken token)
    {
        var buffer = new char[4096];
        var line = new StringBuilder();
        bool overflow = false;
        while (await input.ReadAsync(buffer.AsMemory(), token) is var read && read > 0)
        {
            int start = 0;
            for (int index = 0; index < read; index++)
            {
                if (buffer[index] != '\n') continue;
                Add(buffer.AsSpan(start, index - start));
                var response = overflow ? Error(null, -32700, "JSON-RPC frame exceeds the size limit.")
                    : await ReadFrameAsync(line.ToString(), token);
                if (response != null)
                {
                    await output.WriteLineAsync(JsonSerializer.Serialize(response).AsMemory(), token);
                    await output.FlushAsync(token);
                }
                overflow = false;
                line.Clear();
                start = index + 1;
            }
            Add(buffer.AsSpan(start, read - start));
        }

        void Add(ReadOnlySpan<char> chunk)
        {
            overflow |= line.Length + chunk.Length > MaximumFrame;
            if (!overflow) line.Append(chunk);
        }
    }

    async Task<object?> ReadFrameAsync(string line, CancellationToken token)
    {
        JsonElement request;
        try { request = JsonSerializer.Deserialize<JsonElement>(line); }
        catch (JsonException) { return Error(null, -32700, "Parse error"); }

        var id = AgentTools.Property(request, "id");
        var method = AgentTools.Text(request, "method");
        if (request.ValueKind != JsonValueKind.Object || AgentTools.Text(request, "jsonrpc") != "2.0" || method == null ||
            id is { } value && value.ValueKind != JsonValueKind.String &&
            (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out _)))
            return Error(null, -32600, "Invalid Request");

        var parameters = AgentTools.Property(request, "params");
        if (id == null)
        {
            if (method == "notifications/initialized" && initializing &&
                (parameters == null || parameters.Value.ValueKind == JsonValueKind.Object)) initialized = true;
            return null;
        }
        if (parameters is { ValueKind: not JsonValueKind.Object }) return Error(id, -32602, "Invalid params");

        object Result(object result) => new { jsonrpc = "2.0", id, result };

        if (method == "ping") return Result(new { });
        if (method == "initialize")
        {
            if (initializing) return Error(id, -32600, "The session is already initialized.");
            var requested = AgentTools.Text(parameters, "protocolVersion");
            if (string.IsNullOrWhiteSpace(requested) || AgentTools.Property(parameters, "capabilities") is not { ValueKind: JsonValueKind.Object } ||
                AgentTools.Property(parameters, "clientInfo") is not { ValueKind: JsonValueKind.Object })
                return Error(id, -32602, "Initialize requires protocolVersion, capabilities and clientInfo.");
            protocolVersion = requested is "2024-11-05" or "2025-03-26" or "2025-06-18" or LatestProtocol ? requested : LatestProtocol;
            initializing = true;
            return Result(new
            {
                protocolVersion, capabilities = new { tools = new { }, resources = new { } },
                serverInfo = new { name = "UGEVR", version = "1.0.0" }
            });
        }
        if (!initialized) return Error(id, -32002, "Server not initialized");

        switch (method)
        {
            case "tools/list":
                return Result(new { tools = AgentTools.Catalog.Select(tool => new
                    { name = tool.Name, description = tool.Description, inputSchema = tool.InputSchema }) });
            case "tools/call":
                var name = AgentTools.Text(parameters, "name");
                var arguments = AgentTools.Property(parameters, "arguments");
                if (name == null || !AgentTools.Catalog.Any(tool => tool.Name == name) ||
                    arguments is { ValueKind: not JsonValueKind.Object })
                    return Error(id, -32602, "Supply a known tool name and an arguments object.");
                var reply = await tools.CallAsync(name, arguments ?? default, token);
                var content = new List<object> { new { type = "text", text = reply.Value.GetRawText() } };
                content.AddRange(reply.Images.Select(image => new { type = "image", mimeType = image.MimeType, data = image.Data }));
                return Result(new { content, isError = reply.IsError });
            case "resources/list":
                return Result(new { resources = Resources.Select(resource => new
                    { uri = resource.Uri, name = resource.Name, mimeType = "application/json" }) });
            case "resources/read":
                var uri = AgentTools.Text(parameters, "uri");
                if (uri == null) return Error(id, -32602, "Supply a resource URI.");
                var resource = Array.Find(Resources, resource => resource.Uri == uri);
                if (resource.Uri == null) return Error(id, -32002, "Resource not found");
                var result = await tools.CallAsync(resource.Tool, resource.Recent ? JsonSerializer.SerializeToElement(new { recent = true }) : default, token);
                if (result.IsError) return Error(id, -32002, AgentTools.Text(result.Value, "error") ?? "Resource unavailable");
                return Result(new { contents = new[] { new { uri, mimeType = "application/json", text = result.Value.GetRawText() } } });
            default:
                return Error(id, -32601, "Method not found");
        }
    }

    static object Error(JsonElement? id, int code, string message) => new { jsonrpc = "2.0", id, error = new { code, message } };
}

internal static partial class Program
{
    private static async Task<int> RunAgent(string operation, Options options, CancellationToken token)
    {
        if (operation == "mcp") options.Allow("session-dir", "storage-root", "game-id");
        else options.Allow("session-dir", "storage-root", "game-id", "provider", "model", "api-base", "stop-on-stdin-eof");
        string? Option(string name) => options.Has(name) ? options.Required(name) : null;
        var directory = operation == "agent" ? options.Required("session-dir") : Option("session-dir");
        var tools = new AgentTools(directory, Option("storage-root"), Option("game-id"));
        if (operation == "mcp")
        {
            using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true));
            using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { NewLine = "\n" };
            await new AgentMcpServer(tools).RunAsync(input, output, token);
        }
        else
        {
            using var client = AgentHttpModelClient.FromEnvironment(Option("provider"), Option("model"), Option("api-base"));
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var input = options.Boolean("stop-on-stdin-eof", false) ? new StreamReader(Console.OpenStandardInput()) : null;
            if (input != null) _ = WatchInput(input, lifetime);
            try { await new AgentSessionLoop(tools, client).RunAsync(lifetime.Token); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested && !token.IsCancellationRequested) { }
            finally { await lifetime.CancelAsync(); }
        }
        return 0;

        static async Task WatchInput(StreamReader input, CancellationTokenSource lifetime)
        {
            try
            {
                var buffer = new char[256];
                while (await input.ReadAsync(buffer.AsMemory(), lifetime.Token) != 0) { }
                await lifetime.CancelAsync();
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (ObjectDisposedException) { }
            catch (IOException)
            {
                try { await lifetime.CancelAsync(); }
                catch (ObjectDisposedException) { }
            }
        }
    }
}
