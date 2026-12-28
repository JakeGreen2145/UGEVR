using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace UGEVR.Controller;


internal sealed record AgentTool(string Name, string Description, JsonElement InputSchema);
internal sealed record AgentImage(string MimeType, string Data);
internal sealed record AgentToolResult(JsonElement Value, IReadOnlyList<AgentImage> Images, bool IsError = false)
{
    internal static AgentToolResult Json(object value, bool error = false) =>
        new(JsonSerializer.SerializeToElement(value), [], error);
}


internal sealed record AgentSession(string Directory, Dictionary<string, string> Receipt)
{
    internal string Run => Receipt["run_id"];
    internal string? Game => Receipt.GetValueOrDefault("profile_game_id");
    internal AgentSessionFiles Files => new(Directory);
}

internal sealed class AgentTools
{
    static readonly string[] AttachmentOperations =
    [
        "attachment-save", "attachment-reload", "attachment-detach", "editor-enable", "editor-disable",
        "editor-status", "editor-world", "editor-left", "editor-right", "editor-head", "editor-translate",
        "editor-rotate", "editor-scale", "editor-pin", "editor-unpin", "editor-clear-pins"
    ];

    static AgentTool Tool(string name, string description, string properties = "{}", params string[] required) =>
        new("ugevr_" + name, description, JsonSerializer.SerializeToElement(new
        {
            type = "object", properties = JsonSerializer.Deserialize<JsonElement>(properties), required, additionalProperties = false
        }));

    internal static readonly IReadOnlyList<AgentTool> Catalog = Array.AsReadOnly(new[]
    {
        Tool("get_session_context", "Read the VR session, scene, cameras, selected and pinned objects, and profile summary.",
            """{"refresh":{"type":"boolean","default":false}}"""),
        Tool("query_scene", "Find loaded objects and read selectors, transforms, components and materials.",
            """{"query":{"type":"string","maxLength":256,"description":"Object name substring."},"component":{"type":"string","maxLength":256,"description":"Component type substring."},"inspect_selector":{"type":"object","description":"An exact selector returned by the injector."},"include_inactive":{"type":"boolean","default":false},"limit":{"type":"integer","minimum":1,"maximum":100,"default":25}}"""),
        Tool("capture_eyes", "Capture the user's eye view or retrieve an existing capture. Returns native PNG images.",
            """{"both_eyes":{"type":"boolean","default":false},"latest":{"type":"boolean","default":false},"capture_id":{"type":"string","maxLength":100}}"""),
        Tool("record_clip", "Start, stop, capture or retrieve a bounded eye recording with evenly spaced left eye keyframes.",
            """{"action":{"type":"string","enum":["start","stop","capture","read"]},"max_seconds":{"type":"integer","minimum":1,"maximum":10,"default":3},"target_fps":{"type":"integer","minimum":1,"maximum":10,"default":5},"recording_id":{"type":"string","maxLength":100,"description":"ID for action read."}}""", "action"),
        Tool("read_chat", "Read user chat and selection, capture and recording references using a per-connection unread cursor.",
            """{"after_id":{"type":"string","maxLength":128},"recent":{"type":"boolean","default":false},"limit":{"type":"integer","minimum":1,"maximum":100,"default":25}}"""),
        Tool("send_chat", "Send a reply or status to the headset and desktop transcript.",
            """{"text":{"type":"string","minLength":1,"maxLength":8192},"role":{"type":"string","enum":["agent","tool"],"default":"agent"},"action_summary":{"type":"string","maxLength":512},"status":{"type":"string","enum":["streaming","complete","error"],"default":"complete"},"agent_state":{"type":"string","enum":["idle","thinking","working","error"],"default":"idle"},"agent_activity":{"type":"string","maxLength":512}}""", "text"),
        Tool("get_profile", "Read effective settings, personal overrides and hot reload tiers for each setting."),
        Tool("edit_profile", "Save personal settings and apply the supported live subset with rollback on acknowledgement failure.",
            """{"changes":{"type":"object","minProperties":1,"additionalProperties":{"type":["string","number","boolean"]},"description":"Profile setting keys and their new values."},"expected_revision":{"type":"integer","minimum":0}}""", "changes"),
        Tool("write_lua", "Save Lua for review. Supply the SHA-256 explicitly approved by the user for this session to activate it.",
            """{"filename":{"type":"string","minLength":5,"maxLength":80,"description":"Bare .lua filename in the game's authoring workspace."},"source":{"type":"string","minLength":1,"maxLength":16384},"approved_sha256":{"type":"string","minLength":64,"maxLength":64,"description":"Lowercase SHA-256 of the reviewed UTF-8 source."},"reload":{"type":"boolean","default":false,"description":"Reload an already active script."}}""", "filename", "source"),
        Tool("read_lua", "Read a Lua workspace file and its exact SHA-256.",
            """{"filename":{"type":"string","minLength":5,"maxLength":80}}""", "filename"),
        Tool("lua_status", "Ask the trusted game host for current Lua status."),
        Tool("disable_lua", "Disable the current Lua script in the trusted game host."),
        Tool("manage_attachment", "Apply a live editor operation to the current selection or visual attachment.",
            JsonSerializer.Serialize(new { action = new { type = "string", @enum = AttachmentOperations } }), "action")
    });

    readonly string? explicitDirectory;
    readonly string? storageRoot;
    readonly string? gameId;
    readonly TimeSpan timeout;
    readonly Func<AgentSession, string, string?, TimeSpan, CancellationToken, Task<Dictionary<string, string>>> extension;
    readonly SemaphoreSlim serial = new(1);
    string? pinnedRun;
    string? chatDirectory;
    string? chatCursor;

    internal AgentTools(string? sessionDirectory, string? storageRoot, string? gameId,
        Func<AgentSession, string, string?, TimeSpan, CancellationToken, Task<Dictionary<string, string>>>? extension = null,
        TimeSpan? timeout = null)
    {
        explicitDirectory = sessionDirectory == null ? null : Path.GetFullPath(sessionDirectory);
        this.storageRoot = storageRoot == null ? null : Path.GetFullPath(storageRoot);
        this.gameId = gameId;
        this.extension = extension ?? Program.AgentExtensionAsync;
        this.timeout = timeout ?? TimeSpan.FromSeconds(5);
        if (gameId != null) _ = new ProfileStore(this.storageRoot ?? DefaultProfiles, gameId);
    }

    static string DefaultData => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UGEVR");
    static string DefaultProfiles => Path.Combine(DefaultData, "profiles");

    internal void Pin(AgentSession session) => pinnedRun = session.Run;

    internal AgentSession? Session()
    {
        if (explicitDirectory != null)
        {
            var receipt = AgentSessionFiles.ReadYaml(Path.Combine(explicitDirectory, "session.yaml"));
            if (receipt == null || !Guid.TryParseExact(receipt.GetValueOrDefault("run_id"), "D", out _))
                throw new InvalidOperationException("Select a session directory with a valid session.yaml.");
            if (pinnedRun != null && receipt["run_id"] != pinnedRun)
                throw new InvalidOperationException("The agent's VR session was replaced.");
            if (gameId != null && receipt.TryGetValue("profile_game_id", out var actual) && actual != gameId)
                throw new InvalidOperationException("The selected session belongs to another game.");
            return new(explicitDirectory, receipt);
        }

        var roots = storageRoot == null ? new[] { Path.Combine(DefaultData, "sessions") } :
            new[] { Path.Combine(storageRoot, "sessions"), storageRoot, Path.Combine(Path.GetDirectoryName(storageRoot) ?? storageRoot, "sessions") };
        AgentSession? newest = null;
        var latest = DateTime.MinValue;
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            ProfileStore.CheckPath(root);
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                var path = Path.Combine(directory, "session.yaml");
                try
                {
                    var when = File.GetLastWriteTimeUtc(path);
                    if (when <= latest || AgentSessionFiles.ReadYaml(path) is not { } receipt ||
                        gameId != null && receipt.GetValueOrDefault("profile_game_id") != gameId ||
                        !Program.AgentSessionIsActive(directory)) continue;
                    newest = new(directory, receipt);
                    latest = when;
                }
                catch (Exception error) when (IsToolError(error)) { }
            }
        }
        return newest;
    }

    ProfileStore Store(AgentSession? session)
    {
        var root = storageRoot ?? session?.Receipt.GetValueOrDefault("profile_storage_root") ?? DefaultProfiles;
        if (storageRoot != null && session?.Receipt.GetValueOrDefault("profile_storage_root") is { } launchRoot &&
            string.Equals(Path.GetFullPath(root), Path.GetDirectoryName(launchRoot), StringComparison.OrdinalIgnoreCase))
            root = launchRoot;
        return new(root, gameId ?? session?.Game ?? throw new InvalidOperationException("Select an active game or pass --game-id."));
    }

    internal async Task<AgentToolResult> CallAsync(string name, JsonElement args, CancellationToken token)
    {
        var tool = Catalog.FirstOrDefault(tool => tool.Name == name);
        if (tool == null) return AgentToolResult.Json(new { error = "Unknown tool." }, true);
        await serial.WaitAsync(token);
        try
        {
            if (args.ValueKind == JsonValueKind.Undefined) args = JsonSerializer.SerializeToElement(new { });
            Validate(args, tool.InputSchema);
            var session = Session();
            if (name == "ugevr_get_session_context") return await ContextAsync(session, Flag(args, "refresh"), token);
            if (name == "ugevr_get_profile") return Profile(session);
            if (name == "ugevr_edit_profile") return await EditProfileAsync(session, args, token);
            if (name == "ugevr_read_lua") return ReadLua(Store(session), Text(args, "filename")!);
            if (name == "ugevr_write_lua") return await WriteLuaAsync(session, args, token);
            if (session == null) throw new InvalidOperationException("No active VR session was found.");
            return name switch
            {
                "ugevr_query_scene" => await QuerySceneAsync(session, args, token),
                "ugevr_capture_eyes" => await CaptureAsync(session, Text(args, "capture_id"), Flag(args, "both_eyes"), Flag(args, "latest"), token),
                "ugevr_record_clip" => await RecordAsync(session, args, token),
                "ugevr_read_chat" => ReadChat(session, args),
                "ugevr_send_chat" => SendChat(session, args),
                "ugevr_lua_status" => await CommandAsync(session, "lua-status", token),
                "ugevr_disable_lua" => await DisableLuaAsync(session, token),
                "ugevr_manage_attachment" => await CommandAsync(session, Text(args, "action")!, token),
                _ => throw new InvalidOperationException("Tool has no implementation.")
            };
        }
        catch (Exception error) when (IsToolError(error)) { return AgentToolResult.Json(new { error = error.Message }, true); }
        finally { serial.Release(); }
    }

    internal static bool IsToolError(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException
        or FormatException or InvalidOperationException or TimeoutException or JsonException or OverflowException
        or System.ComponentModel.Win32Exception;

    static void Validate(JsonElement value, JsonElement schema)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new ArgumentException("Tool arguments must be an object.");
        var properties = schema.GetProperty("properties");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var argument in value.EnumerateObject())
        {
            if (!names.Add(argument.Name) || !properties.TryGetProperty(argument.Name, out var definition))
                throw new ArgumentException("Unknown or duplicate argument: " + argument.Name);
            bool valid = definition.GetProperty("type").GetString() switch
            {
                "boolean" => argument.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "object" => argument.Value.ValueKind == JsonValueKind.Object,
                "string" => argument.Value.ValueKind == JsonValueKind.String &&
                    (!definition.TryGetProperty("minLength", out var minimum) || argument.Value.GetString()!.Length >= minimum.GetInt32()) &&
                    (!definition.TryGetProperty("maxLength", out var maximum) || argument.Value.GetString()!.Length <= maximum.GetInt32()),
                "integer" => argument.Value.ValueKind == JsonValueKind.Number && argument.Value.TryGetInt64(out long number) &&
                    (!definition.TryGetProperty("minimum", out var min) || number >= min.GetInt64()) &&
                    (!definition.TryGetProperty("maximum", out var max) || number <= max.GetInt64()),
                _ => false
            };
            if (!valid || definition.TryGetProperty("enum", out var choices) &&
                !choices.EnumerateArray().Any(choice => choice.GetString() == argument.Value.GetString()))
                throw new ArgumentException("Invalid argument: " + argument.Name);
        }
        foreach (var required in schema.GetProperty("required").EnumerateArray())
            if (!names.Contains(required.GetString()!)) throw new ArgumentException("Missing argument: " + required.GetString());
    }

    internal static JsonElement? Property(JsonElement? obj, string key) =>
        obj is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(key, out var property) ? property : null;

    internal static string? Text(JsonElement? obj, string key) => Property(obj, key) is { ValueKind: JsonValueKind.String } value
        ? value.GetString() : null;

    internal static bool Flag(JsonElement? obj, string key) => Property(obj, key)?.ValueKind == JsonValueKind.True;
    static int Number(JsonElement obj, string key, int fallback) => Property(obj, key)?.GetInt32() ?? fallback;

    async Task<Dictionary<string, string>> TryExtensionAsync(AgentSession session, string operation, CancellationToken token, string? approval = null)
    {
        try { return await extension(session, operation, approval, timeout, token); }
        catch (Exception error) when (IsToolError(error))
        {
            return new() { ["operation_result"] = "unavailable", ["extension_operation"] = operation, ["extension_detail"] = error.Message };
        }
    }

    static bool Acknowledged(Dictionary<string, string> command) => command.GetValueOrDefault("operation_result") == "acknowledged";


    async Task<AgentToolResult> CommandAsync(AgentSession session, string operation, CancellationToken token)
    {
        var receipt = await TryExtensionAsync(session, operation, token);
        return AgentToolResult.Json(receipt, !Acknowledged(receipt));
    }

    async Task<AgentToolResult> ContextAsync(AgentSession? session, bool refresh, CancellationToken token)
    {
        var context = session?.Files.ReadContext();
        Dictionary<string, string>? command = null;
        if (session != null && (refresh || context == null))
        {
            command = await TryExtensionAsync(session, "context-snapshot", token);
            context = session.Files.ReadContext();
        }
        object? profile = null;
        if (gameId != null || session?.Game != null)
        {
            try
            {
                var store = Store(session);
                var resolved = Resolve(store, session);
                profile = new { game_id = store.GameId, personal_revision = resolved.PersonalRevision,
                    global_revision = resolved.GlobalRevision, shared_profile = resolved.Metadata.GetValueOrDefault("profile_id") };
            }
            catch (Exception error) when (IsToolError(error)) { profile = new { error = error.Message }; }
        }
        return AgentToolResult.Json(new
        {
            session_directory = session?.Directory, session = session?.Receipt,
            injector_status = session == null ? null : AgentSessionFiles.ReadYaml(Path.Combine(session.Directory, "injector-status.yaml")),
            context, profile, command
        });
    }

    async Task<AgentToolResult> QuerySceneAsync(AgentSession session, JsonElement args, CancellationToken token)
    {
        var files = session.Files;
        var query = Text(args, "query") ?? "";
        var component = Text(args, "component") ?? "";
        var limit = Number(args, "limit", 25);
        using var lease = await files.LeaseAsync(files.ContextPath("scene-query.lock"), timeout, token);
        var request = Guid.NewGuid().ToString("D");
        AgentSessionFiles.WriteJson(files.ContextPath("scene-query-request.json"), new
        {
            request_id = request, name_contains = query, component_contains = component, max_results = limit,
            include_inactive = Flag(args, "include_inactive"), inspect_selector = Property(args, "inspect_selector")
        });
        var command = await TryExtensionAsync(session, "scene-query", token);
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            var result = AgentSessionFiles.ReadJson(files.ContextPath("scene-query-result.json"));
            if (Text(result, "request_id") == request) return AgentToolResult.Json(new { source = "live", result, command });
            if (!Acknowledged(command)) break;
            await Task.Delay(100, token);
        } while (deadline.Elapsed < timeout);

        var context = files.ReadContext();
        var objects = Property(context, "nearby_objects");
        var cached = objects is { ValueKind: JsonValueKind.Array } items
            ? items.EnumerateArray().Where(item =>
                (query.Length == 0 || Text(item, "name")?.Contains(query, StringComparison.OrdinalIgnoreCase) == true) &&
                (component.Length == 0 || Property(item, "components")?.GetRawText().Contains(component, StringComparison.OrdinalIgnoreCase) == true) &&
                (Property(args, "inspect_selector") is not { } selector || Property(item, "selector") is { } candidate &&
                    JsonElement.DeepEquals(selector, candidate))).Take(limit).ToArray()
            : [];
        return AgentToolResult.Json(new { source = context == null ? "unavailable" : "cached", objects = cached, command }, context == null);
    }

    async Task<AgentToolResult> CaptureAsync(AgentSession session, string? id, bool both, bool latest, CancellationToken token)
    {
        var files = session.Files;
        Dictionary<string, string>? command = null;
        if (id == null && !latest)
        {
            using var lease = await files.LeaseAsync(files.ContextPath("capture.lock"), timeout, token);
            command = await TryExtensionAsync(session, "capture-eyes", token);
            if (Acknowledged(command) && CommandMediaId(command) is { } expected)
            {
                var path = Path.Combine(files.MediaDirectory("captures", expected), "receipt.json");
                if (await WaitForMediaAsync(path, token) != null) id = expected;
            }
        }
        id ??= files.LatestCaptureId();
        var directory = id == null ? null : files.MediaDirectory("captures", id);
        var receipt = directory == null ? null : AgentSessionFiles.ReadJson(Path.Combine(directory, "receipt.json"));
        var images = new List<AgentImage>();
        if (receipt != null)
        {
            AddImage(images, Path.Combine(directory!, "eye-0.png"));
            if (both) AddImage(images, Path.Combine(directory!, "eye-1.png"));
        }
        return new(JsonSerializer.SerializeToElement(new { capture_id = id, receipt,
            source = command != null && id != null && id == CommandMediaId(command) && Acknowledged(command) ? "live" : "cached", command,
            error = images.Count == 0 ? "No complete eye capture was found." : null }), images, images.Count == 0);
    }

    static void AddImage(List<AgentImage> images, string path)
    {
        if (AgentSessionFiles.ReadBytes(path, AgentSessionFiles.ImageLimit) is { Length: >= 8 } bytes &&
            bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            images.Add(new("image/png", Convert.ToBase64String(bytes)));
    }

    async Task<AgentToolResult> RecordAsync(AgentSession session, JsonElement args, CancellationToken token)
    {
        var files = session.Files;
        var action = Text(args, "action")!;
        var id = Text(args, "recording_id");
        if (action == "read") return Recording(files, id ?? throw new ArgumentException("Reading requires recording_id."), null);
        if (id != null) throw new ArgumentException("Use recording_id with action read.");
        using var lease = await files.LeaseAsync(files.ContextPath("record.lock"), timeout, token);
        var active = Property(files.ReadContext(), "latest_recording");
        string? activeId = Flag(active, "active") ? files.AdvertisedMediaId("recordings") : null;
        var seconds = Number(args, "max_seconds", 3);
        Dictionary<string, string>? start = null;
        if (action != "stop")
        {
            AgentSessionFiles.WriteJson(files.ContextPath("record-request.json"), new
            {
                request_id = Guid.NewGuid().ToString("D"), max_seconds = seconds, target_fps = Number(args, "target_fps", 5)
            });
            start = await TryExtensionAsync(session, "record-start", token);
            id = CommandMediaId(start);
            if (!Acknowledged(start) || action == "start")
                return AgentToolResult.Json(new { action, recording_id = id, command = start }, !Acknowledged(start));
        }

        Dictionary<string, string> stop;
        try
        {
            if (action == "capture") await Task.Delay(TimeSpan.FromSeconds(seconds), token);
        }
        finally
        {
            stop = await TryExtensionAsync(session, "record-stop", action == "capture" ? CancellationToken.None : token);
        }
        id ??= (Acknowledged(stop) ? CommandMediaId(stop) : null) ?? activeId;
        if (id != null)
        {
            var path = Path.Combine(files.MediaDirectory("recordings", id), "manifest.json");
            if (await WaitForMediaAsync(path, token) != null)
                return Recording(files, id, stop);
        }
        return AgentToolResult.Json(new { action, start, stop, error = "No completed recording was found for this operation." }, true);
    }

    static string? CommandMediaId(Dictionary<string, string> command) =>
        command.TryGetValue("extension_detail", out var id) && AgentSessionFiles.MediaId(id) ? id : null;

    async Task<JsonElement?> WaitForMediaAsync(string path, CancellationToken token)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            if (AgentSessionFiles.ReadJson(path) is { } value) return value;
            await Task.Delay(100, token);
        } while (clock.Elapsed < timeout);
        return null;
    }

    static AgentToolResult Recording(AgentSessionFiles files, string id, Dictionary<string, string>? receipt)
    {
        var directory = files.MediaDirectory("recordings", id);
        var manifest = AgentSessionFiles.ReadJson(Path.Combine(directory, "manifest.json"));
        if (manifest == null) return AgentToolResult.Json(new { error = "No recording manifest was found.", recording_id = id }, true);
        var images = new List<AgentImage>();
        var frames = Directory.EnumerateFiles(directory, "frame-*-eye-0.png").Select(path =>
        {
            var digits = Path.GetFileName(path)[6..^10];
            return (Path: path, Index: int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int index) ? index : -1);
        }).Where(frame => frame.Index >= 0).OrderBy(frame => frame.Index).ToArray();
        var count = Math.Min(4, frames.Length);
        for (int index = 0; index < count; index++)
            AddImage(images, frames[count == 1 ? 0 : index * (frames.Length - 1) / (count - 1)].Path);
        return new(JsonSerializer.SerializeToElement(new { recording_id = id, manifest, command = receipt }), images,
            !string.IsNullOrEmpty(Text(manifest, "error")));
    }

    AgentToolResult ReadChat(AgentSession session, JsonElement args)
    {
        if (chatDirectory != session.Directory)
        {
            chatDirectory = session.Directory;
            chatCursor = null;
        }
        bool recent = Flag(args, "recent");
        var cursor = Text(args, "after_id") ?? (recent ? null : chatCursor);
        var rows = session.Files.RecentChat(inbox: true);
        int after = cursor == null ? -1 : rows.FindIndex(row => Text(row, "id") == cursor);
        int limit = Number(args, "limit", 25);
        var selected = (recent && cursor == null ? rows.TakeLast(limit) : rows.Skip(after + 1).Take(limit)).ToArray();
        if (!recent && selected.Length != 0) chatCursor = Text(selected[^1], "id");
        return AgentToolResult.Json(new { messages = selected, next_cursor = selected.Length == 0 ? cursor : Text(selected[^1], "id"),
            cursor_found = cursor == null || after >= 0 });
    }

    static AgentToolResult SendChat(AgentSession session, JsonElement args)
    {
        var row = session.Files.SendOutbox(Text(args, "role") ?? "agent", Text(args, "text")!, Text(args, "action_summary") ?? "",
            Text(args, "status") ?? "complete", agentState: Text(args, "agent_state") ?? "idle",
            activity: Text(args, "agent_activity") ?? Text(args, "action_summary") ?? "");
        return AgentToolResult.Json(row);
    }

    static ProfileResolution Resolve(ProfileStore store, AgentSession? session) =>
        store.Resolve(session?.Receipt.GetValueOrDefault("profile_session_config"), session?.Receipt.GetValueOrDefault("executable_sha256"));

    AgentToolResult Profile(AgentSession? session)
    {
        var store = Store(session);
        var personal = ProfileStore.Read(store.ScopeFile("personal"));
        var resolved = Resolve(store, session);
        return AgentToolResult.Json(new { game_id = store.GameId, personal_revision = personal.Revision, personal = personal.Values,
            settings = resolved.Values.ToDictionary(pair => pair.Key, pair => new
            {
                value = pair.Value.Value, source = pair.Value.Source, tier = ProfileHotReload.ClassifyProfileSetting(pair.Key).ToString()
            }) });
    }

    async Task<AgentToolResult> EditProfileAsync(AgentSession? session, JsonElement args, CancellationToken token)
    {
        var store = Store(session);
        var changes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in args.GetProperty("changes").EnumerateObject())
        {
            var value = pair.Value.ValueKind switch
            {
                JsonValueKind.String => pair.Value.GetString()!,
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => pair.Value.GetRawText(),
                _ => throw new ArgumentException("Profile values must be strings, numbers or booleans.")
            };
            if (!changes.TryAdd(pair.Name, ProfileModel.Validate(pair.Name, value)))
                throw new ArgumentException("A profile setting was listed twice.");
        }
        if (changes.Count == 0) throw new ArgumentException("Supply at least one profile change.");
        var oldRevision = Property(args, "expected_revision")?.GetInt64() ?? ProfileStore.Read(store.ScopeFile("personal")).Revision;
        token.ThrowIfCancellationRequested();
        var revision = store.SavePersonalSettings(oldRevision, changes);
        var tiers = changes.ToDictionary(pair => pair.Key, pair => ProfileHotReload.ClassifyProfileSetting(pair.Key));
        var plan = ProfileHotReloadExecutor.LivePlan(tiers.Values);
        var restart = tiers.Where(pair => pair.Value == HotReloadTier.GameRestart).Select(pair => pair.Key).ToArray();
        Dictionary<string, string>? live = null;
        Dictionary<string, string> applied = [];
        if (session?.Receipt.GetValueOrDefault("state") == "active")
        {
            try
            {
                (live, applied) = await Program.AgentApplyProfileAsync(session, store, revision, tiers.Keys.ToHashSet(), timeout, token);
                restart = restart.Concat(live.GetValueOrDefault("restart_fields", "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                    .Distinct(StringComparer.Ordinal).ToArray();
            }
            catch (Exception error) when (IsToolError(error))
            {
                live = new() { ["operation_result"] = "saved_only", ["reason"] = error.Message };
                if (session.Receipt.GetValueOrDefault("requested_runtime") == "openxr") restart = changes.Keys.ToArray();
            }
        }
        bool failed = live?.GetValueOrDefault("operation_result") == "apply_failed";
        return AgentToolResult.Json(new
        {
            saved_revision = revision, saved_values = changes, applied_values = applied,
            planned_live_tiers = plan.Execution.Select(tier => tier.ToString()), restart_required = restart, live,
            rollback = live?.Where(pair => pair.Key.StartsWith("rollback_", StringComparison.Ordinal)).ToDictionary()
        }, failed);
    }

    async Task<AgentToolResult> WriteLuaAsync(AgentSession? session, JsonElement args, CancellationToken token)
    {
        var store = Store(session);
        var filename = Text(args, "filename")!;
        var path = LuaPackageHandoff.AgentSourcePath(store, filename);
        var source = Text(args, "source")!;
        var digest = LuaPackageHandoff.AgentSourceDigest(source);
        var approval = Text(args, "approved_sha256");
        if (approval != null && (approval != digest || session == null || session.Game != store.GameId))
            throw new ArgumentException("Lua activation requires the exact reviewed SHA-256 and a matching game session.");
        token.ThrowIfCancellationRequested();
        using var lease = session == null ? null :
            await session.Files.LeaseAsync(session.Files.ContextPath("lua-approval.lock"), timeout, token);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ProfileStore.CheckPath(path);
        FlatYaml.AtomicText(path, source);
        if (approval == null) return AgentToolResult.Json(new { filename, sha256 = digest, state = "review_required" });

        var active = session!;
        var receiptPath = active.Files.ContextPath("lua-approval.json");
        AgentSessionFiles.WriteJson(receiptPath, new
        {
            run_id = active.Run, game_id = store.GameId, source_path = path, filename, sha256 = digest,
            approved_utc = DateTimeOffset.UtcNow
        });
        var reload = Property(args, "reload")?.GetBoolean() ?? false;
        var command = await TryExtensionAsync(active, reload ? "lua-reload" : "lua-load", token, digest);
        return AgentToolResult.Json(new { filename, sha256 = digest, command,
            state = Acknowledged(command) ? "active" : "activation_failed" }, !Acknowledged(command));
    }

    static AgentToolResult ReadLua(ProfileStore store, string filename)
    {
        var path = LuaPackageHandoff.AgentSourcePath(store, filename);
        var bytes = AgentSessionFiles.ReadBytes(path, LuaPackageHandoff.AgentSourceLimit)
            ?? throw new IOException("The Lua source is missing or exceeds the authoring limit.");
        var source = LuaPackageHandoff.AgentUtf8.GetString(bytes);
        return AgentToolResult.Json(new { filename, source, sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) });
    }

    async Task<AgentToolResult> DisableLuaAsync(AgentSession session, CancellationToken token)
    {
        using var lease = await session.Files.LeaseAsync(session.Files.ContextPath("lua-approval.lock"), timeout, token);
        var result = await CommandAsync(session, "lua-disable", token);
        if (!result.IsError)
        {
            var path = session.Files.ContextPath("lua-approval.json");
            ProfileStore.CheckPath(path);
            File.Delete(path);
        }
        return result;
    }
}

/// <summary>File-based Agent Studio session data shared by the controller and launcher.</summary>
public sealed class AgentSessionFiles(string sessionDirectory)
{
    const int JsonLimit = 4 * 1024 * 1024;
    internal const int ImageLimit = 12 * 1024 * 1024;
    const int ChatTail = 2 * 1024 * 1024;
    readonly string directory = Path.GetFullPath(sessionDirectory);

    internal string ContextPath(string name) => Path.Combine(directory, "agent-context", name);
    internal string ChatPath(string name) => Path.Combine(directory, "agent-chat", name);

    public JsonElement? ReadContext() => ReadJson(ContextPath("context.json"));
    public JsonElement? ReadState() => ReadJson(ChatPath("state.json"));

    public string? LatestEyePath()
    {
        var id = LatestCaptureId();
        if (id == null) return null;
        var path = Path.Combine(MediaDirectory("captures", id), "eye-0.png");
        ProfileStore.CheckPath(path);
        return File.Exists(path) ? path : null;
    }

    internal static bool MediaId(string? id) => id is { Length: > 0 and <= 100 } &&
        id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');

    internal string MediaDirectory(string kind, string id)
    {
        if (!MediaId(id)) throw new ArgumentException("Invalid capture or recording ID.");
        var path = Path.Combine(ContextPath(kind), id);
        ProfileStore.CheckPath(path);
        return path;
    }

    internal string? LatestCaptureId() => LatestMediaId("captures", "receipt.json");

    internal string? AdvertisedMediaId(string kind)
    {
        var field = kind == "captures" ? "latest_capture" : "latest_recording";
        var key = kind == "captures" ? "capture_id" : "recording_id";
        var metadata = AgentTools.Property(ReadContext(), field);
        var id = AgentTools.Text(metadata, key) ?? AgentTools.Text(metadata, "id") ??
            (metadata is { ValueKind: JsonValueKind.String } name ? name.GetString() : null);
        return MediaId(id) ? id : null;
    }

    internal string? LatestMediaId(string kind, string receipt)
    {
        var root = ContextPath(kind);
        ProfileStore.CheckPath(root);
        if (!Directory.Exists(root)) return null;
        var preferred = AdvertisedMediaId(kind);
        string? latest = null;
        DateTime newest = DateTime.MinValue;
        foreach (var path in Directory.EnumerateDirectories(root))
        {
            var id = Path.GetFileName(path);
            if (!MediaId(id) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
            var file = Path.Combine(path, receipt);
            ProfileStore.CheckPath(file);
            var stamp = File.GetLastWriteTimeUtc(file);
            if (File.Exists(file) && (stamp > newest || stamp == newest && id == preferred))
            {
                latest = id;
                newest = stamp;
            }
        }
        return latest;
    }

    internal static byte[]? ReadBytes(string path, int maximum)
    {
        ProfileStore.CheckPath(path);
        try
        {
            using var file = OpenRead(path);
            if (file.Length > maximum) return null;
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    internal static JsonElement? ReadJson(string path)
    {
        if (ReadBytes(path, JsonLimit) is not { Length: > 0 } bytes) return null;
        try { return JsonSerializer.Deserialize<JsonElement>(bytes.AsSpan().StartsWith(new byte[] { 239, 187, 191 }) ? bytes.AsSpan(3) : bytes); }
        catch (JsonException) { return null; }
    }

    internal static Dictionary<string, string>? ReadYaml(string path)
    {
        ProfileStore.CheckPath(path);
        try { return FlatYaml.Read(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static void WriteJson(string path, object data) => WriteText(path, JsonSerializer.Serialize(data) + "\n");

    static void WriteText(string path, string data)
    {
        ProfileStore.CheckPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ProfileStore.CheckPath(path);
        FlatYaml.AtomicText(path, data);
    }

    internal async Task<FileStream> LeaseAsync(string path, TimeSpan timeout, CancellationToken token)
    {
        Prepare(path);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (elapsed.Elapsed < timeout) { await Task.Delay(50, token); }
        }
    }

    static void Prepare(string path)
    {
        ProfileStore.CheckPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ProfileStore.CheckPath(path);
    }

    // Track complete UTF-8 lines by byte offset. A partially published final line
    // stays unread until the next poll. Skip a cut line when reading a recent tail.
    internal (List<(JsonElement Row, long Next)> Rows, long Next) ChatPage(bool inbox, long? offset = null)
    {
        var path = ChatPath(inbox ? "inbox.jsonl" : "outbox.jsonl");
        ProfileStore.CheckPath(path);
        var rows = new List<(JsonElement Row, long Next)>();
        try
        {
            using var file = OpenRead(path);
            long size = file.Length;
            long start = offset.HasValue ? (offset.Value <= size ? offset.Value : 0) : Math.Max(0, size - ChatTail);
            file.Position = Math.Max(0, start - 1);
            bool cut = start > 0 && file.ReadByte() != '\n';
            var bytes = new byte[(int)Math.Min(ChatTail, size - start)];
            file.ReadExactly(bytes);
            long next = start;
            int first = 0;
            for (int index = 0; index < bytes.Length; index++)
            {
                if (bytes[index] != '\n') continue;
                if (!cut)
                {
                    try
                    {
                        var span = bytes.AsSpan(first, index - first);
                        if (start == 0 && first == 0 && span.StartsWith(new byte[] { 239, 187, 191 })) span = span[3..];
                        var row = JsonSerializer.Deserialize<JsonElement>(span);
                        if (row.ValueKind == JsonValueKind.Object && AgentTools.Text(row, "id") is { Length: > 0 and <= 128 })
                            rows.Add((row, start + index + 1));
                    }
                    catch (JsonException) { }
                }
                cut = false;
                first = index + 1;
                next = start + first;
            }
            if (next == start && bytes.Length == ChatTail) next += ChatTail;
            return (rows, next);
        }
        catch (FileNotFoundException) { return (rows, 0); }
        catch (DirectoryNotFoundException) { return (rows, 0); }
    }

    public List<JsonElement> RecentChat(bool inbox) => ChatPage(inbox).Rows.Select(row => row.Row).ToList();

    public void SendDesktopMessage(string text, bool includeEyes)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8192) throw new ArgumentException("Enter a message of up to 8192 characters.");
        var context = ReadContext();
        var selected = AgentTools.Property(context, "selected_object");
        var id = Guid.NewGuid().ToString("D");
        using var lease = TakeStateLock();
        Append(ChatPath("inbox.jsonl"), new
        {
            id, timestamp_utc = DateTimeOffset.UtcNow, source = "desktop", text,
            include_eyes = includeEyes, selected_selector = AgentTools.Property(selected, "selector") ??
                AgentTools.Property(selected, "authoring_selector"), capture_id = (string?)null,
            recording_id = (string?)null
        });
        MergeState(null, null, id, null);
    }

    internal object SendOutbox(string role, string text, string summary, string status, string? id = null,
        string? agentState = null, string? activity = null)
    {
        id ??= Guid.NewGuid().ToString("D");
        var row = new { id, timestamp_utc = DateTimeOffset.UtcNow, role, text, action_summary = summary, status };
        using var lease = TakeStateLock();
        Append(ChatPath("outbox.jsonl"), row);
        MergeState(agentState, activity, null, id);
        return row;
    }

    internal void UpdateState(string? state, string? activity, string? lastInbox = null, string? lastOutbox = null)
    {
        using var lease = TakeStateLock();
        MergeState(state, activity, lastInbox, lastOutbox);
    }

    void MergeState(string? state, string? activity, string? lastInbox, string? lastOutbox)
    {
        var data = ReadState() is { ValueKind: JsonValueKind.Object } saved
            ? System.Text.Json.Nodes.JsonNode.Parse(saved.GetRawText())!.AsObject()
            : new System.Text.Json.Nodes.JsonObject
            {
                ["overlay_open"] = false, ["voice_requested"] = false, ["voice_state"] = "idle", ["voice_error"] = null,
                ["agent_state"] = "idle", ["agent_activity"] = null, ["last_inbox_id"] = null, ["last_outbox_id"] = null
            };
        if (state != null) data["agent_state"] = state;
        if (activity != null) data["agent_activity"] = activity;
        if (lastInbox != null) data["last_inbox_id"] = lastInbox;
        if (lastOutbox != null) data["last_outbox_id"] = lastOutbox;
        data["updated_utc"] = DateTimeOffset.UtcNow;
        WriteJson(ChatPath("state.json"), data);
    }

    FileStream TakeStateLock()
    {
        var path = ChatPath("state.json.lock");
        Prepare(path);
        for (int attempt = 0; ; attempt++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None); }
            catch (IOException) when (attempt < 20) { Thread.Sleep(15); }
        }
    }

    static readonly JsonSerializerOptions ChatJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    static void Append(string path, object row)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(row, ChatJson) + "\n");
        if (bytes.Length > 32 * 1024) throw new ArgumentException("The chat message is larger than 32 KiB.");
        Prepare(path);
        using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        // Recover a writer interrupted mid-line without dropping completed entries.
        if (file.Length != 0)
        {
            file.Position = file.Length - 1;
            if (file.ReadByte() != '\n') file.WriteByte((byte)'\n');
        }
        file.Write(bytes);
    }
}

internal static partial class Program
{
    internal static bool AgentSessionIsActive(string directory) => new SessionStatus(View(directory)).Active;

    internal static async Task<Dictionary<string, string>> AgentExtensionAsync(AgentSession session, string operation,
        string? approval, TimeSpan timeout, CancellationToken token)
    {
        var options = new Options(["--session-dir", session.Directory, "--expected-run-id", session.Run,
            "--timeout-seconds", Number(Math.Max(1, (long)timeout.TotalSeconds))]);
        Dictionary<string, string>? result = null;
        await Command(options, true, null, emit: false, extension: operation, approval: approval,
            report: receipt => result = receipt, cancellation: token);
        if (result == null) throw new InvalidOperationException("The session command returned no receipt.");
        return result.Where(pair => pair.Key is "run_id" or "operation_result" or "requested_revision" or
            "acknowledged_revision" or "last_error" or "lua_host" || pair.Key.StartsWith("extension_", StringComparison.Ordinal)).ToDictionary();
    }

    internal static async Task<(Dictionary<string, string> Receipt, Dictionary<string, string> Applied)> AgentApplyProfileAsync(
        AgentSession session, ProfileStore store, long revision, IReadOnlySet<string> selected, TimeSpan timeout, CancellationToken token)
    {
        string[] arguments = ["--session-dir", session.Directory, "--storage-root", store.Root, "--game-id", store.GameId];
        if (session.Receipt.TryGetValue("profile_session_config", out var overlay))
            arguments = [.. arguments, "--session-config", overlay];
        var preview = Preview(new Options(arguments), selected);
        if (preview["run_id"] != session.Run || preview["personal_revision"] != Number(revision))
            throw new InvalidOperationException("The session or personal profile changed before application.");
        Dictionary<string, string>? result = null;
        await ApplyProfile(new Options([.. arguments, "--expected-plan", preview["plan_sha256"]]),
            emit: false, commandTimeout: timeout, selected: selected, report: receipt => result = receipt, cancellation: token);
        var receipt = (result ?? preview).Where(pair => pair.Key is "operation_result" or "restart_fields" or "live_tiers" or
            "apply_error" or "requested_revision" or "applied_plan_sha256" || pair.Key.StartsWith("rollback_", StringComparison.Ordinal))
            .ToDictionary();
        var applied = receipt["operation_result"] == "acknowledged"
            ? LiveFields(preview).ToDictionary(meta => meta.ProfileKey, meta => preview[meta.DesiredKey])
            : new Dictionary<string, string>();
        return (receipt, applied);
    }
}
