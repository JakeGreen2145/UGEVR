extern alias AgentController;

using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Agent = AgentController::UGEVR.Controller;

internal static class AgentChecks
{
    const string Game = "steam:731";


    static async Task CheckMockLoop(string directory, string profiles, Agent.AgentSessionFiles files, Action<bool, string> check)
    {
        var operations = new List<string>();
        Task<Dictionary<string, string>> Extension(Agent.AgentSession session, string operation, string approval, TimeSpan timeout,
            CancellationToken token)
        {
            operations.Add(operation);
            var result = new Dictionary<string, string> { ["operation_result"] = "acknowledged" };
            if (operation == "scene-query")
            {
                var request = Agent.AgentSessionFiles.ReadJson(files.ContextPath("scene-query-request.json")).Value;
                check(request.GetProperty("name_contains").GetString() == "Lantern" &&
                    request.GetProperty("component_contains").GetString() == "Light" &&
                    request.GetProperty("max_results").GetInt32() == 2, "scene query uses the injector's request fields");
                Agent.AgentSessionFiles.WriteJson(files.ContextPath("scene-query-result.json"), new
                {
                    request_id = request.GetProperty("request_id").GetString(),
                    objects = new[] { new { name = "Lantern", components = new[] { "Light" } } }
                });
            }
            if (operation == "capture-eyes")
            {
                var capture = files.MediaDirectory("captures", "new-eye");
                Directory.CreateDirectory(capture);
                File.WriteAllBytes(Path.Combine(capture, "eye-0.png"), Png);
                Agent.AgentSessionFiles.WriteJson(Path.Combine(capture, "receipt.json"), new { capture_id = "new-eye" });
                result["extension_detail"] = "new-eye";
            }
            if (operation == "record-start")
            {
                var request = Agent.AgentSessionFiles.ReadJson(files.ContextPath("record-request.json")).Value;
                check(request.GetProperty("target_fps").GetInt32() == 4 &&
                    request.GetProperty("max_seconds").GetInt32() == 1, "recording sends bounded settings before start");
                result["extension_detail"] = "new-clip";
            }
            if (operation == "record-stop")
            {
                var clip = files.MediaDirectory("recordings", "new-clip");
                Directory.CreateDirectory(clip);
                File.WriteAllBytes(Path.Combine(clip, "frame-000-eye-0.png"), Png);
                Agent.AgentSessionFiles.WriteJson(Path.Combine(clip, "manifest.json"), new { recording_id = "new-clip" });
                // The producer may already have stopped at the requested duration.
                result["operation_result"] = "extension_failed";
            }
            return Task.FromResult(result);
        }

        var tools = new Agent.AgentTools(directory, profiles, Game, Extension, TimeSpan.FromMilliseconds(150));
        var scene = await tools.CallAsync("ugevr_query_scene", JsonSerializer.SerializeToElement(new
            { query = "Lantern", component = "Light", limit = 2 }), default);
        check(!scene.IsError && scene.Value.GetProperty("source").GetString() == "live" &&
            scene.Value.GetProperty("result").GetProperty("objects")[0].GetProperty("components")[0].GetString() == "Light",
            "scene query matches the producer's request ID");
        var clip = await tools.CallAsync("ugevr_record_clip", JsonSerializer.SerializeToElement(new
            { action = "capture", max_seconds = 1, target_fps = 4 }), default);
        check(!clip.IsError && clip.Images.Count == 1 && clip.Value.GetProperty("recording_id").GetString() == "new-clip" &&
            operations.TakeLast(2).SequenceEqual(["record-start", "record-stop"]),
            "bounded recording returns the acknowledged clip after the producer auto-stops");
        operations.Clear();
        var model = new MockModel(files);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var loop = new Agent.AgentSessionLoop(tools, model).RunAsync(cancel.Token);
        try
        {
            while (!files.RecentChat(false).Any(row => Agent.AgentTools.Text(row, "text") == "Profile saved and Lua staged." &&
                Agent.AgentTools.Text(row, "status") == "complete"))
                await Task.Delay(25, cancel.Token);
        }
        finally
        {
            await cancel.CancelAsync();
            try { await loop; }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        }
        var outbox = files.RecentChat(false);
        check(model.Rounds == 3 && model.SawImage && model.SawToolResults && outbox.Count(row =>
            Agent.AgentTools.Text(row, "role") == "tool") == 2 && outbox.Any(row => Agent.AgentTools.Text(row, "status") == "streaming") &&
            Agent.AgentTools.Text(files.ReadState(), "agent_state") == "idle" &&
            Agent.AgentTools.Text(files.ReadState(), "voice_state") == "ready",
            "mock live loop tails chat, attaches an eye, calls tools in sequence, streams and restores idle");
        var lua = await tools.CallAsync("ugevr_read_lua", JsonSerializer.SerializeToElement(new { filename = "loop.lua" }), default);
        check(!lua.IsError && lua.Value.GetProperty("source").GetString() == "return 7" && operations.SequenceEqual(["capture-eyes"]),
            "mock loop stages generated Lua without issuing its own runtime approval");

        using var restart = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
        try { await new Agent.AgentSessionLoop(tools, model).RunAsync(restart.Token); }
        catch (OperationCanceledException) when (restart.IsCancellationRequested) { }
        check(model.Rounds == 3, "bridge restart does not replay the claimed inbox turn");
    }

    sealed class MockModel(Agent.AgentSessionFiles files) : Agent.IAgentModelClient
    {
        internal int Rounds;
        internal bool SawImage, SawToolResults;

        public async Task<Agent.AgentModelReply> CompleteAsync(IReadOnlyList<Agent.AgentModelMessage> messages,
            IReadOnlyList<Agent.AgentTool> tools, Action<string> stream, CancellationToken token)
        {
            Rounds++;
            if (Agent.AgentTools.Text(files.ReadState(), "agent_state") != "thinking") throw new InvalidOperationException("Missing thinking state.");
            if (Rounds == 1)
            {
                SawImage = messages[0].Images?.Count == 1 && messages[0].Text.Contains("Lantern");
                return new("", [new("edit", "ugevr_edit_profile", """{"changes":{"Tracking.BaseYawHalfLifeMs":18}}""")]);
            }
            if (Rounds == 2)
            {
                if (!messages.Any(message => message.ToolId == "edit" && message.Text.Contains("saved_revision")))
                    throw new InvalidOperationException("Missing profile tool result.");
                return new("", [new("write", "ugevr_write_lua", """{"filename":"loop.lua","source":"return 7"}""")]);
            }
            SawToolResults = messages.Any(message => message.ToolId == "write" && message.Text.Contains("review_required"));
            await Task.Delay(370, token);
            stream("Profile saved");
            return new("Profile saved and Lua staged.", []);
        }
    }

    static async Task CheckProvider(bool anthropic, Action<bool, string> check)
    {
        using var handler = new StreamingFixture(anthropic);
        using var client = new Agent.AgentHttpModelClient(anthropic ? "anthropic" : "openai", "fixture-model",
            "https://example.invalid/v1", "fixture-key", handler);
        string text = "";
        var reply = await client.CompleteAsync([new("user", "Inspect", [new("image/png", Convert.ToBase64String(Png))])],
            Agent.AgentTools.Catalog, chunk => text += chunk, default);
        var result = await client.CompleteAsync([new("user", "Inspect"), new("assistant", reply.Text, Calls: reply.Calls),
            new("tool", """{"scene":"fixture"}""", [new("image/png", Convert.ToBase64String(Png))], ToolId: "call_1")],
            Agent.AgentTools.Catalog, _ => { }, default);
        check(text == "Checking" && reply.Calls.Count == 1 && reply.Calls[0].Name == "ugevr_get_session_context" &&
            reply.Calls[0].Arguments == "{}" && result.Text == "Checking" && handler.Requests == 2,
            (anthropic ? "Anthropic" : "OpenAI") + " streaming HTTP adapter maps tool calls, tool results and vision");
    }

    sealed class StreamingFixture(bool anthropic) : HttpMessageHandler
    {
        internal int Requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var payload = JsonSerializer.Deserialize<JsonElement>(await request.Content.ReadAsStringAsync(cancellationToken));
            Requests++;
            if (payload.GetProperty("model").GetString() != "fixture-model" || payload.GetProperty("tools").GetArrayLength() == 0 ||
                !payload.GetRawText().Contains(anthropic ? "image/png" : "data:image/png;base64") ||
                Requests == 2 && !payload.GetRawText().Contains(anthropic ? "tool_result" : "tool_call_id") ||
                (anthropic ? !request.Headers.Contains("x-api-key") : request.Headers.Authorization?.Scheme != "Bearer"))
                throw new InvalidOperationException("Incorrect provider request.");

            string[] events = anthropic ?
            [
                """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Checking"}}""",
                """{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"call_1","name":"ugevr_get_session_context","input":{}}}""",
                """{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{"}}""",
                """{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"}"}}""",
                """{"type":"message_stop"}"""
            ] :
            [
                """{"choices":[{"delta":{"content":"Checking"}}]}""",
                """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_1","function":{"name":"ugevr_get_session_context","arguments":"{"}}]}}]}""",
                """{"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"}"}}]}}]}""",
                "[DONE]"
            ];
            return new(HttpStatusCode.OK) { Content = new StringContent(string.Concat(events.Select(item => "data: " + item + "\n\n")),
                Encoding.UTF8, "text/event-stream") };
        }
    }
    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+sZxkAAAAASUVORK5CYII=");

    internal static async Task Run(string controller, string root, string directory, string profiles, Action<bool, string> check)
    {
        var files = new Agent.AgentSessionFiles(directory);
        var contextRoot = Path.Combine(directory, "agent-context");
        var capture = Directory.CreateDirectory(Path.Combine(contextRoot, "captures", "latest")).FullName;
        Agent.AgentSessionFiles.WriteJson(Path.Combine(capture, "receipt.json"), new { capture_id = "latest" });
        File.WriteAllBytes(Path.Combine(capture, "eye-0.png"), Png);
        File.WriteAllBytes(Path.Combine(capture, "eye-1.png"), Png);
        var recording = Directory.CreateDirectory(Path.Combine(contextRoot, "recordings", "clip")).FullName;
        Agent.AgentSessionFiles.WriteJson(Path.Combine(recording, "manifest.json"), new { recording_id = "clip", frame_count = 7 });
        for (int index = 0; index < 7; index++)
            File.WriteAllBytes(Path.Combine(recording, $"frame-{index:000}-eye-0.png"), [.. Png, (byte)index]);
        Agent.AgentSessionFiles.WriteJson(files.ContextPath("context.json"), new
        {
            scene = "fixture", camera = new { fov = 75 }, selected_object = new { name = "Lantern", selector = "lantern" },
            nearby_objects = new[] { new { name = "Lantern" }, new { name = "Wall" } }, latest_capture = new { capture_id = "latest" }
        });
        Agent.AgentSessionFiles.WriteJson(files.ChatPath("state.json"), new { overlay_open = true, voice_requested = true, voice_state = "ready" });
        files.SendDesktopMessage("Inspect the lantern", true);
        File.AppendAllText(files.ChatPath("inbox.jsonl"), "{incomplete");

        const string source = "return 'fixture'\n";
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        var edits = new Dictionary<string, object>
        {
            ["Tracking.CameraSlot"] = 1, ["Tracking.UnitsPerMeter"] = 1.25, ["Tracking.BaseYawHalfLifeMs"] = 15
        };
        string[] frames =
        [
            "{", "[]", """{"jsonrpc":"1.0","id":1,"method":"ping"}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            Rpc(3, "initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "fixture", version = "1" } }),
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            Rpc(4, "tools/list"),
            Rpc(5, "resources/list"),
            Rpc(6, "resources/read", new { uri = "ugevr://session/context" }),
            Rpc(7, "ping"),
            Rpc(8, "tools/call", new { name = "missing" }),
            Rpc(9, "missing"),
            Call(10, "get_session_context"),
            Call(11, "capture_eyes", new { latest = true, both_eyes = true }),
            Call(12, "record_clip", new { action = "read", recording_id = "clip" }),
            Call(13, "get_profile"),
            Call(14, "edit_profile", new { changes = edits }),
            Call(15, "edit_profile", new { changes = edits }),
            Call(16, "write_lua", new { filename = "fixture.lua", source }),
            Call(17, "write_lua", new { filename = "../escape.lua", source }),
            Call(18, "write_lua", new { filename = "fixture.lua", source, approved_sha256 = hash, reload = false }),
            Call(19, "read_lua", new { filename = "fixture.lua" }),
            Call(20, "read_chat"),
            Call(21, "read_chat"),
            Call(22, "send_chat", new { text = "Line one\nLine two", agent_state = "working", action_summary = "Inspecting" }),
            Call(23, "edit_profile", new { changes = new Dictionary<string, string> { ["Tracking.UnitsPerMeter"] = "invalid" } }),
            Call(24, "capture_eyes", new { capture_id = "../escape" })
        ];

        // The fixture's existing command parser acknowledges Lua with a runtime
        // failure, and intentionally mismatches the first live profile edit.
        var replies = await RunMcp(controller, frames, "--storage-root", root, "--game-id", Game);
        JsonElement Reply(int id) => replies.Single(reply => reply.GetProperty("id").ValueKind == JsonValueKind.Number &&
            reply.GetProperty("id").GetInt32() == id);
        JsonElement Result(int id) => Reply(id).GetProperty("result");
        JsonElement Payload(int id) => JsonSerializer.Deserialize<JsonElement>(Result(id).GetProperty("content")[0].GetProperty("text").GetString());
        int Error(int id) => Reply(id).GetProperty("error").GetProperty("code").GetInt32();
        bool Failed(int id) => Result(id).GetProperty("isError").GetBoolean();

        check(replies.Length == frames.Length - 1 && replies[0].GetProperty("error").GetProperty("code").GetInt32() == -32700 &&
            replies[1].GetProperty("error").GetProperty("code").GetInt32() == -32600 &&
            replies[2].GetProperty("error").GetProperty("code").GetInt32() == -32600 &&
            Error(2) == -32002 && Error(8) == -32602 && Error(9) == -32601,
            "MCP emits one JSON response per request, skips notifications and returns JSON-RPC errors");
        check(Result(3).GetProperty("protocolVersion").GetString() == "2025-06-18" &&
            Result(4).GetProperty("tools").GetArrayLength() == 13 && Result(5).GetProperty("resources").GetArrayLength() == 3 &&
            Result(6).GetProperty("contents")[0].GetProperty("text").GetString().Contains("Lantern") &&
            Result(7).ValueKind == JsonValueKind.Object, "MCP negotiates, advertises tools and reads a session resource");
        check(Payload(10).GetProperty("session_directory").GetString() == directory &&
            Payload(10).GetProperty("context").GetProperty("scene").GetString() == "fixture" &&
            Payload(10).GetProperty("injector_status").GetProperty("runtime").GetString() == "openvr",
            "MCP discovers the live session and returns the producer snapshot");
        check(Result(11).GetProperty("content").EnumerateArray().Skip(1).Count(block =>
            block.GetProperty("type").GetString() == "image" && block.GetProperty("mimeType").GetString() == "image/png" &&
            Convert.FromBase64String(block.GetProperty("data").GetString()).SequenceEqual(Png)) == 2, "MCP returns native PNG blocks for both eyes");
        var framesReturned = Result(12).GetProperty("content").EnumerateArray().Skip(1)
            .Select(block => Convert.FromBase64String(block.GetProperty("data").GetString())[^1]);
        check(framesReturned.SequenceEqual(new byte[] { 0, 2, 4, 6 }), "recording returns four evenly spaced native keyframes");
        check(Payload(13).GetProperty("settings").GetProperty("Tracking.UnitsPerMeter").GetProperty("tier").GetString() == "Instant" &&
            Failed(14) && Payload(14).GetProperty("rollback").GetProperty("rollback_result").GetString() == "acknowledged" &&
            !Failed(15) && Payload(15).GetProperty("live").GetProperty("operation_result").GetString() == "acknowledged" &&
            Payload(15).GetProperty("applied_values").GetProperty("Tracking.UnitsPerMeter").GetString() == "1.25" &&
            Payload(15).GetProperty("restart_required")[0].GetString() == "Tracking.BaseYawHalfLifeMs",
            "agent profile batch saves, plans live changes, acknowledges rollback and reapplies the edit");
        check(Failed(23) && Failed(24), "invalid values and capture paths are refused");
        check(Payload(16).GetProperty("sha256").GetString() == hash && Payload(16).GetProperty("state").GetString() == "review_required" &&
            Failed(17) && Failed(18) && Payload(18).GetProperty("command").GetProperty("operation_result").GetString() == "extension_failed" &&
            Payload(19).GetProperty("source").GetString() == source, "Lua source is hashed, traversal is refused and live runtime errors are returned");
        var run = Payload(10).GetProperty("session").GetProperty("run_id").GetString();
        check(Encoding.UTF8.GetString(Agent.LuaPackageHandoff.ReadAgentSource(directory, run, profiles, Game, hash)) == source,
            "cooperative Lua host reads only exact session-approved source");
        check(Payload(20).GetProperty("messages")[0].GetProperty("selected_selector").GetString() == "lantern" &&
            Payload(21).GetProperty("messages").GetArrayLength() == 0 &&
            files.RecentChat(false).Last().GetProperty("text").GetString() == "Line one\nLine two" &&
            Agent.AgentTools.Flag(files.ReadState(), "voice_requested"), "chat cursor ignores partial rows and replies preserve voice state");

        await CheckMockLoop(directory, profiles, files, check);
        await CheckTerminalBridge(controller, root, check);
        await CheckProvider(false, check);
        await CheckProvider(true, check);
    }

    static async Task CheckTerminalBridge(string controller, string root, Action<bool, string> check)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "terminal-agent")).FullName;
        File.WriteAllText(Path.Combine(directory, "session.yaml"),
            $"schema_version: 1\nrun_id: '{Guid.NewGuid():D}'\nstate: stopped\n");
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true
        };
        foreach (var arg in new[] { controller, "agent", "--session-dir", directory, "--stop-on-stdin-eof", "true" })
            start.ArgumentList.Add(arg);
        start.Environment["UGEVR_AGENT_API_KEY"] = "fixture-key";
        using var process = Process.Start(start);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var error = process.StandardError.ReadToEndAsync(deadline.Token);
            await process.WaitForExitAsync(deadline.Token);
            check(process.ExitCode == 0 && (await error).Length == 0, "local agent exits on a terminal VR session with launcher stdin still open");
        }
        finally { if (!process.HasExited) process.Kill(); }
    }

    static string Rpc(int id, string method, object parameters = null) => parameters == null
        ? JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method })
        : JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });

    static string Call(int id, string tool, object arguments = null) =>
        Rpc(id, "tools/call", new { name = "ugevr_" + tool, arguments = arguments ?? new { } });

    static async Task<JsonElement[]> RunMcp(string controller, string[] frames, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in new[] { controller, "mcp" }.Concat(args)) start.ArgumentList.Add(arg);
        using var process = Process.Start(start);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var error = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            await process.StandardInput.WriteAsync((string.Join('\n', frames) + "\n").AsMemory(), deadline.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(deadline.Token);
            if (process.ExitCode != 0 || (await error).Length != 0) throw new InvalidOperationException("MCP exited with an error.");
            return (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        }
        finally { if (!process.HasExited) process.Kill(); }
    }
}
