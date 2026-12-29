using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal sealed class DesktopApp : IDisposable
{
    const int MaxRequestBytes = 256 * 1024;
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false
    };

    readonly DesktopGameManager manager;
    readonly DesktopAgent agent = new();
    readonly TcpListener listener;
    readonly string token;
    readonly CancellationTokenSource lifetime = new();
    Task? serverLoop;

    internal int Port { get; }
    internal string Token => token;
    internal string Url => $"http://127.0.0.1:{Port}/?token={token}";

    internal DesktopApp(DesktopGameManager manager, int port = 0)
    {
        this.manager = manager;
        token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    internal void Start()
    {
        serverLoop = Task.Run(() => AcceptLoopAsync(lifetime.Token));
    }

    internal static async Task<int> RunAsync(string[] args)
    {
        bool noOpen = false;
        bool addToSteamOnly = false;
        int port = 0;
        string? steamRoot = null;
        string? dataRoot = null;
        string? payloadRoot = null;
        Architecture? hostArch = null;

        for (int i = 0; i < args.Length; ++i)
        {
            switch (args[i])
            {
                case "--no-open":
                case "--headless":
                    noOpen = true;
                    break;
                case "--add-to-steam":
                    addToSteamOnly = true;
                    break;
                case "--port" when i + 1 < args.Length:
                    if (!int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 0 || port > 65535)
                        throw new ArgumentException("Invalid --port value.");
                    break;
                case "--steam-root" when i + 1 < args.Length:
                    steamRoot = args[++i];
                    break;
                case "--data-root" when i + 1 < args.Length:
                    dataRoot = args[++i];
                    break;
                case "--payload-root" when i + 1 < args.Length:
                    payloadRoot = args[++i];
                    break;
                case "--host-arch" when i + 1 < args.Length:
                    hostArch = args[++i].ToLowerInvariant() switch
                    {
                        "x64" or "x86_64" or "amd64" => Architecture.X64,
                        "arm64" or "aarch64" => Architecture.Arm64,
                        _ => throw new ArgumentException("Use --host-arch x64 or arm64.")
                    };
                    break;
                case "--help" or "-h" or "help":
                    Console.WriteLine("UGEVR.Frontend [app|steamos-app] [--no-open] [--port N] [--steam-root DIR] [--data-root DIR] [--payload-root DIR] [--host-arch x64|arm64] [--add-to-steam]");
                    return 0;
                default:
                    throw new ArgumentException($"Unknown desktop option: {args[i]}");
            }
        }

        dataRoot ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UGEVR");
        payloadRoot ??= AppContext.BaseDirectory;
        var manager = new DesktopGameManager(dataRoot, payloadRoot, steamRoot, hostArch);

        if (addToSteamOnly)
        {
            var res = manager.RegisterUgevrInSteam();
            Console.WriteLine(JsonSerializer.Serialize(res, JsonOptions));
            return 0;
        }

        using var app = new DesktopApp(manager, port);
        app.Start();
        Console.WriteLine($"UGEVR Desktop running at {app.Url}");

        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            app.RequestShutdown();
        };
        Console.CancelKeyPress += cancelHandler;
        Process? browserProcess = null;
        string profileDir = Path.Combine(dataRoot, "Frontend", "browser-" + Guid.NewGuid().ToString("N"));
        try
        {
            if (!noOpen)
                browserProcess = TryOpenAppWindow(app.Url, profileDir);

            if (browserProcess != null)
            {
                var browserExit = browserProcess.WaitForExitAsync(app.lifetime.Token);
                var shutdownWait = Task.Delay(Timeout.Infinite, app.lifetime.Token);
                await Task.WhenAny(browserExit, shutdownWait);
                app.RequestShutdown();
            }
            else
            {
                await Task.Delay(Timeout.Infinite, app.lifetime.Token);
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
            if (browserProcess == null || browserProcess.HasExited)
            {
                try { Directory.Delete(profileDir, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            browserProcess?.Dispose();
            manager.StopActiveSession();
        }
        return 0;
    }

    internal void RequestShutdown()
    {
        try { lifetime.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    static Process? TryOpenAppWindow(string url, string profileDir)
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var location in new[] { Environment.SpecialFolder.ProgramFilesX86,
                Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData })
            {
                string root = Environment.GetFolderPath(location);
                if (string.IsNullOrEmpty(root)) continue;
                foreach (var relative in new[] { @"Microsoft\Edge\Application\msedge.exe", @"Google\Chrome\Application\chrome.exe" })
                {
                    string browser = Path.Combine(root, relative);
                    if (!File.Exists(browser)) continue;
                    try
                    {
                        var start = new ProcessStartInfo(browser) { UseShellExecute = false };
                        start.ArgumentList.Add("--app=" + url);
                        start.ArgumentList.Add("--user-data-dir=" + profileDir);
                        start.ArgumentList.Add("--no-first-run");
                        start.ArgumentList.Add("--window-size=1180,740");
                        if (Process.Start(start) is { } process) return process;
                    }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
        }
        if (!OperatingSystem.IsLinux())
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
            return null;
        }

        Directory.CreateDirectory(profileDir);
        (string File, string[] Args, bool Track)[] candidates =
        [
            ("chromium", [$"--app={url}", "--class=UGEVR", $"--user-data-dir={profileDir}", "--window-size=1180,740", "--no-first-run"], true),
            ("google-chrome", [$"--app={url}", "--class=UGEVR", $"--user-data-dir={profileDir}", "--window-size=1180,740", "--no-first-run"], true),
            ("brave-browser", [$"--app={url}", "--class=UGEVR", $"--user-data-dir={profileDir}", "--window-size=1180,740", "--no-first-run"], true),
            ("flatpak", ["run", "com.google.Chrome", $"--app={url}", "--class=UGEVR", "--window-size=1180,740", "--no-first-run"], true),
            ("flatpak", ["run", "org.chromium.Chromium", $"--app={url}", "--class=UGEVR", "--window-size=1180,740", "--no-first-run"], true),
            ("firefox", ["--new-window", url], false),
            ("xdg-open", [url], false)
        ];

        foreach (var (file, args, track) in candidates)
        {
            if (!CommandExistsOnLinux(file)) continue;
            if (file == "flatpak" && !FlatpakAppInstalled(args[1])) continue;
            try
            {
                // Brave treats each isolated app window as a first run. Opt this
                // temporary profile out of product analytics before it starts.
                if (file == "brave-browser")
                {
                    using var state = File.Open(Path.Combine(profileDir, "Local State"), FileMode.CreateNew);
                    JsonSerializer.Serialize(state, new { brave = new { p3a = new { enabled = false, notice_acknowledged = true } } });
                }
                var psi = new ProcessStartInfo(file)
                {
                    UseShellExecute = false
                };
                foreach (string a in args) psi.ArgumentList.Add(a);
                if (file == "flatpak") psi.ArgumentList.Add("--user-data-dir=/tmp/" + Path.GetFileName(profileDir));
                var proc = Process.Start(psi);
                if (proc != null)
                {
                    if (track) return proc;
                    proc.Dispose();
                    return null;
                }
            }
            catch { }
        }
        return null;
    }

    static bool CommandExistsOnLinux(string name)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv)) return false;
        foreach (string dir in pathEnv.Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            if (File.Exists(Path.Combine(dir, name))) return true;
        }
        return false;
    }

    static bool FlatpakAppInstalled(string appId)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Directory.Exists(Path.Combine("/var/lib/flatpak/app", appId)) ||
            Directory.Exists(Path.Combine(home, ".local/share/flatpak/app", appId));
    }

    async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { break; }
            _ = HandleClientAsync(client, ct);
        }
    }

    async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 5000;
                using var stream = client.GetStream();
                var req = await ReadHttpRequestAsync(stream, ct);
                if (req == null) return;
                await DispatchAsync(stream, req, ct);
            }
            catch { }
        }
    }

    sealed record HttpReq(string Method, string Path, Dictionary<string, string> Query, Dictionary<string, string> Headers, byte[] Body);

    static async Task<HttpReq?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        byte[] chunk = new byte[4096];
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            int read = await stream.ReadAsync(chunk, ct);
            if (read == 0) return null;
            buffer.Write(chunk, 0, read);
            if (buffer.Length > 32768) return null;
            headerEnd = FindHeaderEnd(buffer.GetBuffer(), (int)buffer.Length);
        }

        string headerText = Encoding.ASCII.GetString(buffer.GetBuffer(), 0, headerEnd);
        string[] lines = headerText.Split("\r\n");
        if (lines.Length == 0) return null;
        string[] startLine = lines[0].Split(' ');
        if (startLine.Length < 2) return null;
        string method = startLine[0].ToUpperInvariant();
        string rawTarget = startLine[1];

        string path = rawTarget;
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int qIndex = rawTarget.IndexOf('?');
        if (qIndex >= 0)
        {
            path = rawTarget[..qIndex];
            foreach (string part in rawTarget[(qIndex + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq > 0)
                    query[Uri.UnescapeDataString(part[..eq].Replace('+', ' '))] =
                        Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' '));
            }
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; ++i)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0)
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        int contentLength = 0;
        if (headers.TryGetValue("Content-Length", out var lenStr) &&
            (!int.TryParse(lenStr, NumberStyles.None, CultureInfo.InvariantCulture, out contentLength) || contentLength > MaxRequestBytes))
            return null;

        int bodyStart = headerEnd + 4;
        int alreadyRead = (int)buffer.Length - bodyStart;
        byte[] body = new byte[contentLength];
        if (alreadyRead > 0 && contentLength > 0)
            Buffer.BlockCopy(buffer.GetBuffer(), bodyStart, body, 0, Math.Min(alreadyRead, contentLength));
        int offset = Math.Min(alreadyRead, contentLength);
        while (offset < contentLength)
        {
            int read = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset), ct);
            if (read == 0) return null;
            offset += read;
        }

        return new(method, path, query, headers, body);
    }

    static int FindHeaderEnd(byte[] data, int length)
    {
        for (int i = 0; i <= length - 4; ++i)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    bool IsAllowedHostAndOrigin(HttpReq req)
    {
        if (req.Headers.TryGetValue("Host", out var host))
        {
            if (!host.Equals($"127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase) &&
                !host.Equals($"localhost:{Port}", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        if (req.Headers.TryGetValue("Origin", out var origin))
        {
            if (!origin.Equals($"http://127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase) &&
                !origin.Equals($"http://localhost:{Port}", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    bool HasValidToken(HttpReq req)
    {
        if (req.Headers.TryGetValue("X-UGEVR-Token", out var headerToken) &&
            CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(headerToken), Encoding.ASCII.GetBytes(token)))
            return true;
        if (req.Query.TryGetValue("token", out var queryToken) &&
            CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(queryToken), Encoding.ASCII.GetBytes(token)))
            return true;
        return false;
    }

    async Task DispatchAsync(NetworkStream stream, HttpReq req, CancellationToken ct)
    {
        if (!IsAllowedHostAndOrigin(req))
        {
            await WriteJsonAsync(stream, 403, new { error = "Forbidden host or origin." }, ct);
            return;
        }

        if (req.Method == "GET" && req.Path == "/icon.svg")
        {
            await WriteBytesAsync(stream, 200, "image/svg+xml; charset=utf-8", Encoding.UTF8.GetBytes(DesktopAppUi.SvgIcon), ct);
            return;
        }

        if (req.Method == "GET" && req.Path == "/")
        {
            if (!HasValidToken(req))
            {
                await WriteJsonAsync(stream, 403, new { error = "Missing or invalid session token." }, ct);
                return;
            }
            string html = DesktopAppUi.RenderHtml(token);
            await WriteBytesAsync(stream, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html), ct);
            return;
        }

        if (!HasValidToken(req))
        {
            await WriteJsonAsync(stream, 403, new { error = "Unauthorized request." }, ct);
            return;
        }

        try
        {
            if (req.Method == "GET" && req.Path == "/api/library")
            {
                await WriteJsonAsync(stream, 200, manager.GetLibrarySnapshot(req.Query.ContainsKey("stream"), req.Query.ContainsKey("refresh")), ct);
                return;
            }
            if (req.Method == "GET" && req.Path == "/api/session")
            {
                var status = manager.Windows != null ? await manager.Windows.StatusAsync() : manager.GetSessionStatus();
                agent.RetainOnly(manager.Windows?.ActiveRun);
                await WriteJsonAsync(stream, 200, status, ct);
                return;
            }
            if (manager.Windows != null && req.Method == "GET" && req.Path is "/api/agent" or "/api/agent/eye")
            {
                var target = manager.Windows.AgentTarget(req.Query.GetValueOrDefault("run_id", ""));
                if (req.Path == "/api/agent/eye")
                    await WriteBytesAsync(stream, 200, "image/png", DesktopAgent.ReadEye(target), ct);
                else await WriteJsonAsync(stream, 200, agent.Snapshot(target), ct);
                return;
            }
            if (req.Method == "GET" && req.Path.StartsWith("/api/artwork/", StringComparison.Ordinal))
            {
                string idStr = req.Path["/api/artwork/".Length..];
                if (!SteamGameDiscovery.TryAppId(idStr, out uint appId))
                {
                    await WriteJsonAsync(stream, 400, new { error = "Invalid App ID." }, ct);
                    return;
                }
                string? artPath = manager.FindArtworkPath(manager.ResolveSteamRoot(), appId, req.Query.GetValueOrDefault("kind") == "banner");
                if (artPath == null)
                {
                    await WriteJsonAsync(stream, 404, new { error = "Artwork not found." }, ct);
                    return;
                }
                string mime = artPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
                await WriteBytesAsync(stream, 200, mime, SteamTileArtwork.Read(artPath) ?? throw new IOException("Artwork changed."), ct);
                return;
            }
            if (req.Method == "GET" && req.Path.StartsWith("/api/game/", StringComparison.Ordinal) && req.Path.EndsWith("/inspect", StringComparison.Ordinal))
            {
                string gameId = Uri.UnescapeDataString(req.Path["/api/game/".Length..^"/inspect".Length]);
                var opts = ParseQueryOptions(req.Query);
                await WriteJsonAsync(stream, 200, await manager.InspectGame(gameId, opts), ct);
                return;
            }
            if (req.Method == "GET" && req.Path.StartsWith("/api/profile/", StringComparison.Ordinal))
            {
                string gameId = Uri.UnescapeDataString(req.Path["/api/profile/".Length..]);
                await WriteJsonAsync(stream, 200, manager.ReadProfile(gameId), ct);
                return;
            }

            if (req.Method == "POST")
            {
                using var doc = req.Body.Length == 0
                    ? JsonDocument.Parse("{}")
                    : JsonDocument.Parse(req.Body);
                var body = doc.RootElement;

                if (manager.Windows != null && req.Path == "/api/agent")
                {
                    var target = manager.Windows.AgentTarget(RequiredString(body, "run_id"));
                    agent.Action(target, RequiredString(body, "operation"), OptionalString(body, "provider"),
                        OptionalString(body, "message"), OptionalBool(body, "include_eyes") == true);
                    await WriteJsonAsync(stream, 200, new { ok = true }, ct);
                    return;
                }
                if (req.Path == "/api/library/select")
                {
                    manager.SelectGame(RequiredString(body, "game_id"));
                    await WriteJsonAsync(stream, 200, new { ok = true }, ct);
                    return;
                }
                if (req.Path == "/api/library/add")
                {
                    await WriteJsonAsync(stream, 200, manager.AddLocalGame(RequiredString(body, "executable")), ct);
                    return;
                }
                if (req.Path == "/api/steam/enable")
                {
                    var res = manager.EnableSteamVr(RequiredString(body, "game_id"), ParseBodyOptions(body));
                    await WriteJsonAsync(stream, 200, res, ct);
                    return;
                }
                if (req.Path == "/api/steam/disable")
                {
                    var res = manager.DisableSteamVr(RequiredString(body, "game_id"));
                    await WriteJsonAsync(stream, 200, res, ct);
                    return;
                }
                if (req.Path == "/api/steam/register-app")
                {
                    await WriteJsonAsync(stream, 200, manager.RegisterUgevrInSteam(), ct);
                    return;
                }
                if (req.Path == "/api/launch")
                {
                    string gameId = RequiredString(body, "game_id");
                    var res = manager.Windows != null
                        ? await manager.Windows.LaunchAsync(manager.FindGame(gameId) ?? throw new KeyNotFoundException("Unknown game."),
                            RequiredString(body, "review_id"), OptionalBool(body, "quick_settings") == true)
                        : manager.LaunchDirect(gameId, ParseBodyOptions(body));
                    await WriteJsonAsync(stream, 200, res, ct);
                    return;
                }
                if (manager.Windows != null && req.Path is "/api/session/stop" or "/api/session/command")
                {
                    string operation = req.Path == "/api/session/stop" ? "stop" : RequiredString(body, "operation");
                    var res = await manager.Windows.CommandAsync(operation, RequiredString(body, "run_id"), OptionalString(body, "revision"), OptionalString(body, "digest"), OptionalString(body, "value"));
                    await WriteJsonAsync(stream, 200, res, ct);
                    return;
                }
                if (req.Path == "/api/session/stop")
                {
                    await WriteJsonAsync(stream, 200, manager.StopActiveSession(), ct);
                    return;
                }
                if (req.Path.StartsWith("/api/profile/", StringComparison.Ordinal))
                {
                    string gameId = Uri.UnescapeDataString(req.Path["/api/profile/".Length..]);
                    string setting = RequiredString(body, "setting");
                    bool reset = body.TryGetProperty("reset", out var r) && r.ValueKind == JsonValueKind.True;
                    string? val = body.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    await WriteJsonAsync(stream, 200, manager.SaveProfileSetting(gameId, setting, val, reset), ct);
                    return;
                }
                if (req.Path == "/api/preferences/text-size")
                {
                    bool larger = body.TryGetProperty("larger", out var l) && l.ValueKind == JsonValueKind.True;
                    DisplayPreferences.SaveDesktopText(larger);
                    await WriteJsonAsync(stream, 200, new { larger }, ct);
                    return;
                }
                if (req.Path == "/api/quit")
                {
                    await WriteJsonAsync(stream, 200, new { quitting = true }, ct);
                    RequestShutdown();
                    return;
                }
            }

            await WriteJsonAsync(stream, 404, new { error = "Endpoint not found." }, ct);
        }
        catch (KeyNotFoundException e)
        {
            await WriteJsonAsync(stream, 404, new { error = e.Message }, ct);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException or JsonException or System.ComponentModel.Win32Exception)
        {
            await WriteJsonAsync(stream, 400, new { error = e.Message }, ct);
        }
    }

    static string RequiredString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(prop.GetString()))
            throw new ArgumentException($"Missing required field '{name}'.");
        return prop.GetString()!;
    }

    static string? OptionalString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(prop.GetString())
            ? prop.GetString() : null;

    static bool? OptionalBool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? prop.GetBoolean() : null;

    static ProtonGameOptions ParseBodyOptions(JsonElement body) => new(
        VrRuntime: OptionalString(body, "vr_runtime") ?? "openvr",
        GraphicsApi: OptionalString(body, "graphics_api") ?? "d3d11",
        Proton: OptionalString(body, "proton"),
        Runtime: OptionalString(body, "runtime"),
        OpenXrLoader: OptionalString(body, "openxr_loader"),
        OpenXrRuntimeJson: OptionalString(body, "openxr_runtime_json"),
        FexTsoEnabled: OptionalBool(body, "fex_tso_enabled"),
        RenderScale: OptionalString(body, "render_scale"),
        FrameGamepad: OptionalBool(body, "frame_gamepad") == true);

    static ProtonGameOptions ParseQueryOptions(Dictionary<string, string> query)
    {
        bool? fex = query.TryGetValue("fex_tso_enabled", out var rawFex) && bool.TryParse(rawFex, out var parsed) ? parsed : null;
        return new(
            VrRuntime: query.GetValueOrDefault("vr_runtime") is { Length: > 0 } vr ? vr : "openvr",
            GraphicsApi: query.GetValueOrDefault("graphics_api") is { Length: > 0 } api ? api : "d3d11",
            Proton: query.GetValueOrDefault("proton"),
            Runtime: query.GetValueOrDefault("runtime"),
            OpenXrLoader: query.GetValueOrDefault("openxr_loader"),
            OpenXrRuntimeJson: query.GetValueOrDefault("openxr_runtime_json"),
            FexTsoEnabled: fex);
    }

    static Task WriteJsonAsync(NetworkStream stream, int statusCode, object payload, CancellationToken ct) =>
        WriteBytesAsync(stream, statusCode, "application/json; charset=utf-8",
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions)), ct);

    static async Task WriteBytesAsync(NetworkStream stream, int statusCode, string contentType, byte[] body, CancellationToken ct)
    {
        string reason = statusCode switch
        {
            200 => "OK",
            400 => "Bad Request",
            403 => "Forbidden",
            404 => "Not Found",
            _ => "Error"
        };
        string header =
            $"HTTP/1.1 {statusCode} {reason}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "X-Content-Type-Options: nosniff\r\n" +
            "Connection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, ct);
        await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }

    public void Dispose()
    {
        RequestShutdown();
        try { listener.Stop(); } catch { }
        try { serverLoop?.Wait(1000); } catch { }
        agent.Dispose();
        lifetime.Dispose();
    }
}
