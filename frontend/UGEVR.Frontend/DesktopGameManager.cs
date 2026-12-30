using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal sealed record SteamOsInstallReceipt(
    string GameId,
    uint AppId,
    string Executable,
    string GameRoot,
    string Backend,
    string PlayerArchitecture,
    string SessionDirectory,
    string VrRuntime,
    string GraphicsApi,
    string LaunchOptions,
    string? LocalConfigPath,
    string? PreviousLaunchOptions,
    string InstalledUtc);

internal sealed record ProtonGameOptions(
    string VrRuntime = "openvr",
    string GraphicsApi = "d3d11",
    string? Proton = null,
    string? Runtime = null,
    string? OpenXrLoader = null,
    string? OpenXrRuntimeJson = null,
    bool? FexTsoEnabled = null,
    string? RenderScale = null,
    bool FrameGamepad = false);

internal sealed class DesktopGameManager
{
    internal Program.WindowsSession? Windows { get; }
    readonly string dataRoot;
    readonly string payloadBaseRoot;
    readonly string? explicitSteamRoot;
    readonly Architecture hostArch;
    readonly DesktopLibraryStore libraryStore;
    readonly object sessionGate = new();
    ActiveSteamOsSession? activeSession;

    sealed class ActiveSteamOsSession
    {
        internal required string RunId { get; init; }
        internal required string GameId { get; init; }
        internal required string GameName { get; init; }
        internal required string Executable { get; init; }
        internal required string GameRoot { get; init; }
        internal required string SessionDirectory { get; init; }
        internal required string VrRuntime { get; init; }
        internal required string GraphicsApi { get; init; }
        internal required string Backend { get; init; }
        internal required string Architecture { get; init; }
        internal required Dictionary<string, string> SessionFields { get; init; }
        internal required Process Process { get; init; }
        internal required bool NeedsRestore { get; init; }
        internal string State { get; set; } = "starting";
        internal string? Error { get; set; }
        internal Process? FrameGamepad { get; init; }
        internal string? FeatureAdmission { get; set; }
        internal ulong SubmittedPairs { get; set; }
        internal int EyeWidth { get; set; }
        internal int EyeHeight { get; set; }
        internal bool EngineReady { get; set; }
        internal bool RuntimeReady { get; set; }
        internal bool RenderingActive { get; set; }
        internal bool Restored { get; set; }
    }

    internal DesktopGameManager(string dataRoot, string payloadBaseRoot, string? steamRoot = null, Architecture? hostArch = null, bool? windows = null)
    {
        this.dataRoot = Path.GetFullPath(dataRoot);
        this.payloadBaseRoot = Path.GetFullPath(payloadBaseRoot);
        explicitSteamRoot = string.IsNullOrWhiteSpace(steamRoot) ? null : Path.GetFullPath(steamRoot);
        this.hostArch = hostArch ?? RuntimeInformation.ProcessArchitecture;
        if (windows ?? OperatingSystem.IsWindows()) Windows = new(SessionsRoot, ProfilesRoot);
        libraryStore = new DesktopLibraryStore(Path.Combine(this.dataRoot, "Frontend", "library.json"));
    }

    internal string ProfilesRoot => Path.Combine(dataRoot, "profiles");
    internal string InstallsRoot => Path.Combine(dataRoot, "steamos-installs");
    internal string SessionsRoot => Path.Combine(dataRoot, "sessions");
    internal Architecture HostArchitecture => hostArch;
    internal string? ResolveSteamRoot()
    {
        if (Windows == null) return SteamOsBridge.ResolveSteamRoot(explicitSteamRoot);
        return explicitSteamRoot ?? Program.WindowsSession.SteamRoot();
    }

    internal sealed record Game(LibraryGame Library, string Name, uint? AppId)
    {
        internal string Executable => Library.Executable;
        internal string GameId => Library.GameId;
    }

    readonly object discoveryGate = new();
    volatile Game[]? discovered;
    Task<Game[]>? discovery;

    Game[] Games(bool stream = false, bool refresh = false)
    {
        Task<Game[]> task;
        lock (discoveryGate)
        {
            if (discovery == null || (refresh && discovery.IsCompleted))
                discovery = Task.Run(() => DiscoverGames(ResolveSteamRoot(), SafeReadLibrary()));
            task = discovery;
        }
        return stream && !task.IsCompleted ? discovered ?? [] : task.GetAwaiter().GetResult();
    }

    // Use the same game identity for selection, profiles, diagnostics and launch.
    // A saved manual profile keeps its ID when a store later discovers the same path.
    Game[] DiscoverGames(string? steamRoot, DesktopLibraryState saved)
    {
        var byExe = new Dictionary<string, Game>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in saved.Games)
        {
            uint? appId = TryParseSteamAppId(game.GameId, out uint id) ? id : null;
            byExe.Add(game.Executable, new(game, Path.GetFileNameWithoutExtension(game.Executable), appId));
            seen.Add(game.GameId);
        }
        void Add(string executable, string gameId, string name, uint? appId, string? store)
        {
            if (byExe.TryGetValue(executable, out var existing))
            {
                if (existing.AppId == null || existing.AppId == appId)
                    byExe[executable] = new(existing.Library with { Store = store ?? existing.Library.Store }, name, appId);
            }
            else if (seen.Add(gameId))
                byExe.Add(executable, new(new(executable, gameId) { Store = store }, name, appId));
        }
        discovered = byExe.Values.ToArray();
        SteamGameDiscovery.Discover(steamRoot, onDetected: game =>
        {
            if (seen.Contains(game.GameId) && !byExe.ContainsKey(game.Executable))
            {
                var previous = byExe.Values.First(g => g.GameId == game.GameId);
                byExe.Remove(previous.Executable);
                seen.Remove(game.GameId);
            }
            Add(game.Executable, game.GameId, game.Name, game.AppId, null);
            discovered = byExe.Values.ToArray();
        });
        if (Windows != null)
            foreach (var game in Program.WindowsSession.OtherStores(explicitSteamRoot != null))
                if (!byExe.TryGetValue(game.Executable, out var entry) || entry.AppId == null)
                    Add(game.Executable, game.GameId, game.Name, null, game.Store);
        return discovered = byExe.Values.ToArray();
    }

    internal object GetLibrarySnapshot(bool stream = false, bool refresh = false)
    {
        string? steamRoot = ResolveSteamRoot();
        var saved = SafeReadLibrary();
        var games = Games(stream, refresh);
        bool scanning;
        lock (discoveryGate) scanning = discovery is { IsCompleted: false };
        if (!scanning && stream) games = Games();
        var receipts = ReadAllInstallReceipts();
        var items = games
            .OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .Select(v =>
            {
                receipts.TryGetValue(v.Library.GameId, out var receipt);
                bool hasArtwork = v.AppId.HasValue && FindArtworkPath(steamRoot, v.AppId.Value) != null;
                return new
                {
                    game_id = v.Library.GameId,
                    app_id = v.AppId,
                    name = v.Name,
                    executable = v.Library.Executable,
                    store = v.AppId.HasValue ? "Steam" : (v.Library.Store ?? "Local"),
                    has_artwork = hasArtwork,
                    has_banner = v.AppId.HasValue && FindArtworkPath(steamRoot, v.AppId.Value, banner: true) != null,
                    steam_vr_enabled = receipt != null,
                    installed_backend = receipt?.Backend,
                    installed_arch = receipt?.PlayerArchitecture,
                    installed_runtime = receipt?.VrRuntime,
                    installed_graphics_api = receipt?.GraphicsApi
                };
            })
            .ToArray();

        string? selectedGameId = null;
        if (saved.Selected != null && games.FirstOrDefault(g => string.Equals(g.Executable, saved.Selected, StringComparison.OrdinalIgnoreCase)) is { } sel)
            selectedGameId = sel.GameId;
        else if (items.Length > 0)
            selectedGameId = items[0].game_id;

        var accounts = SteamOsSteamConfig.DiscoverUserAccounts(steamRoot);
        return new
        {
            host_arch = hostArch == Architecture.Arm64 ? "arm64" : "x64",
            platform = Windows == null ? "linux" : "windows",
            host_profile = Windows != null ? $"Windows ({hostArch.ToString().ToLowerInvariant()})" : hostArch == Architecture.Arm64 ? "Steam Frame (ARM64)" : "SteamOS / Linux (x64)",
            steam_root = steamRoot,
            steam_running = SteamOsSteamConfig.IsSteamRunningOnLinux(),
            steam_accounts = accounts.Length,
            larger_text = DisplayPreferences.LoadLargerDesktopText(),
            available_payloads = new
            {
                mono_x86 = ResolvePayloadDirectory("mono", "x86") != null,
                mono_x64 = ResolvePayloadDirectory("mono", "x64") != null,
                il2cpp_x64 = ResolvePayloadDirectory("il2cpp", "x64") != null,
                il2cpp_x86 = ResolvePayloadDirectory("il2cpp", "x86") != null
            },
            selected_game_id = selectedGameId,
            scanning,
            games = items
        };
    }

    internal Game? FindGame(string gameId) =>
        (discovered ?? Games()).SingleOrDefault(game =>
            string.Equals(game.GameId, gameId, StringComparison.Ordinal));

    internal object AddLocalGame(string executablePath)
    {
        string full = Path.GetFullPath(executablePath);
        var summary = SteamOsBridge.InspectPlayer(full);
        var known = Games().FirstOrDefault(g =>
            string.Equals(full, g.Executable, StringComparison.OrdinalIgnoreCase));
        var added = libraryStore.Select(full, add: true, discoveredGameId: known?.GameId, store: known?.Library.Store, relocatedSteamGame: known?.AppId != null);
        if (known == null)
        {
            lock (discoveryGate)
            {
                discovered = [.. discovered ?? [], new Game(added, Path.GetFileNameWithoutExtension(full), null)];
                discovery = Task.FromResult(discovered);
            }
        }
        return new
        {
            game_id = added.GameId,
            executable = added.Executable,
            player = summary
        };
    }

    internal void SelectGame(string gameId)
    {
        var found = FindGame(gameId) ?? throw new KeyNotFoundException("Game not found in library.");
        libraryStore.Select(found.Executable, add: true, discoveredGameId: found.GameId, store: found.Library.Store, relocatedSteamGame: found.AppId != null);
    }

    internal async Task<object> InspectGame(string gameId, ProtonGameOptions options)
    {
        var found = FindGame(gameId) ?? throw new KeyNotFoundException("Game not found in library.");
        if (Windows != null) return await Windows.InspectAsync(found);
        var player = SteamOsBridge.InspectPlayer(found.Executable);
        string? steamRoot = ResolveSteamRoot();
        var args = BuildLinuxProtonArgs(steamRoot, found.Executable, found.AppId, options);
        var (preflightJson, exitCode) = SteamOsBridge.InspectLinuxProton(args, hostArch);
        using var preflightDoc = JsonDocument.Parse(preflightJson);

        string? payloadPath = player.Backend != null && player.Architecture != null
            ? ResolvePayloadDirectory(player.Backend, player.Architecture)
            : null;
        var receipt = ReadInstallReceipt(gameId);
        string? payloadError = player.Supported ? null : player.NextStep ?? "The current player or loader is unsupported.";
        if (player.Supported && (payloadPath != null || receipt != null))
        {
            try
            {
                SteamOsBridge.ValidatePayload(player, receipt == null ? payloadPath : null, options.VrRuntime, options.GraphicsApi);
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                payloadError = error.Message;
            }
        }

        string? currentSteamLaunchOptions = null;
        if (found.AppId.HasValue && steamRoot != null)
        {
            var primary = SteamOsSteamConfig.DiscoverUserAccounts(steamRoot).FirstOrDefault();
            if (primary != null)
                currentSteamLaunchOptions = SteamOsSteamConfig.ReadAppLaunchOptions(primary.LocalConfigPath, found.AppId.Value);
        }

        string? launchOptionsPreview = null;
        bool available = payloadError == null && (payloadPath != null || receipt != null);
        if (exitCode == 0 && available && found.AppId.HasValue)
        {
            var lo = SteamOsBridge.BuildLaunchOptions(args, hostArch);
            if (lo.Ready) launchOptionsPreview = lo.LaunchOptions;
        }

        return new
        {
            game_id = gameId,
            app_id = found.AppId,
            name = found.Name,
            executable = found.Executable,
            player = new
            {
                route = player.Route,
                backend = player.Backend,
                architecture = player.Architecture,
                supported = player.Supported,
                next_step = player.NextStep
            },
            frame_gamepad_available = found.AppId.HasValue && options.VrRuntime == "openvr" && FrameGamepadStart(steamRoot, found.AppId.Value.ToString(CultureInfo.InvariantCulture)) != null,
            payload_available = available,
            payload_error = payloadError,
            payload_folder = payloadPath == null ? null : Path.GetFileName(payloadPath),
            steam_vr_enabled = receipt != null,
            install_receipt = receipt,
            current_steam_launch_options = currentSteamLaunchOptions,
            launch_options_preview = launchOptionsPreview,
            steam_running = SteamOsSteamConfig.IsSteamRunningOnLinux(),
            preflight_ready = exitCode == 0 && available,
            preflight = preflightDoc.RootElement.Clone()
        };
    }

    internal object EnableSteamVr(string gameId, ProtonGameOptions options)
    {
        if (Windows != null) throw new InvalidOperationException("Steam Proton integration requires Linux.");
        var found = FindGame(gameId) ?? throw new KeyNotFoundException("Game not found in library.");
        if (!found.AppId.HasValue)
            throw new InvalidOperationException("Enable VR in Steam requires a Steam game with a valid App ID.");

        var player = SteamOsBridge.InspectPlayer(found.Executable);
        if (!player.Supported || player.Backend == null || player.Architecture == null)
            throw new InvalidOperationException(player.NextStep ?? "This player build is not supported for UGEVR VR launch.");

        string payloadDir = ResolvePayloadDirectory(player.Backend, player.Architecture)
            ?? throw new IOException($"Bundled UGEVR payload for {player.Backend} ({player.Architecture}) is missing from {payloadBaseRoot}.");

        string? steamRoot = ResolveSteamRoot();
        var args = BuildLinuxProtonArgs(steamRoot, found.Executable, found.AppId, options);
        var launchResult = SteamOsBridge.BuildLaunchOptions(args, hostArch);
        if (!launchResult.Ready || string.IsNullOrEmpty(launchResult.LaunchOptions))
            throw new InvalidOperationException("Proton preflight failed. Check Proton, Steam Linux Runtime, Vulkan, and VR runtime prerequisites first.");

        string gameRoot = Path.GetDirectoryName(found.Executable)!;
        string installSessionDir = Path.Combine(InstallsRoot, SanitizeId(gameId));
        var existingReceipt = ReadInstallReceipt(gameId);
        if (existingReceipt != null && File.Exists(Path.Combine(existingReceipt.SessionDirectory, "deployment-receipt.yaml")))
        {
            // Check the replacement before removing a working installation.
            SteamOsBridge.ValidatePayload(player, payloadDir, options.VrRuntime, options.GraphicsApi);
            SteamOsBridge.RestorePayload(existingReceipt.GameRoot, existingReceipt.SessionDirectory);
            player = SteamOsBridge.InspectPlayer(found.Executable);
            if (!player.Supported || player.Backend == null || player.Architecture == null)
                throw new InvalidOperationException(player.NextStep ?? "Reinspect the restored player.");
        }

        if (Directory.Exists(installSessionDir))
            Directory.Delete(installSessionDir, true);
        Directory.CreateDirectory(installSessionDir);

        SteamOsBridge.DeployPayload(player, installSessionDir, payloadDir, options.VrRuntime, options.GraphicsApi);

        string? updatedLocalConfig = null;
        string? previousOptions = existingReceipt?.PreviousLaunchOptions;
        bool wroteSteamConfig = false;
        if (steamRoot != null)
        {
            var accounts = SteamOsSteamConfig.DiscoverUserAccounts(steamRoot);
            foreach (var account in accounts)
            {
                if (!File.Exists(account.LocalConfigPath)) continue;
                var (_, prev) = SteamOsSteamConfig.WriteAppLaunchOptions(account.LocalConfigPath, found.AppId.Value, launchResult.LaunchOptions);
                updatedLocalConfig ??= account.LocalConfigPath;
                if (previousOptions == null && prev != null && !IsUgevrLaunchOption(prev))
                    previousOptions = prev;
                wroteSteamConfig = true;
            }
        }

        var receipt = new SteamOsInstallReceipt(
            gameId,
            found.AppId.Value,
            found.Executable,
            gameRoot,
            player.Backend,
            player.Architecture,
            installSessionDir,
            options.VrRuntime,
            options.GraphicsApi,
            launchResult.LaunchOptions,
            updatedLocalConfig,
            previousOptions,
            DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        WriteInstallReceipt(gameId, receipt);

        bool steamRunning = SteamOsSteamConfig.IsSteamRunningOnLinux();
        return new
        {
            enabled = true,
            wrote_steam_config = wroteSteamConfig,
            steam_running = steamRunning,
            launch_options = launchResult.LaunchOptions,
            message = wroteSteamConfig
                ? (steamRunning
                    ? "VR payload installed and Steam Launch Options updated. Restart Steam (or launch directly from UGEVR) so Steam picks up the new launch options."
                    : "VR payload installed and Steam Launch Options configured. You can now launch directly from Steam!")
                : "VR payload installed in game directory. Paste the Launch Options into Steam Properties to launch from Steam."
        };
    }

    internal object DisableSteamVr(string gameId)
    {
        if (Windows != null) throw new InvalidOperationException("Steam Proton integration requires Linux.");
        var receipt = ReadInstallReceipt(gameId)
            ?? throw new InvalidOperationException("VR is not currently installed for this game.");

        string receiptFile = Path.Combine(receipt.SessionDirectory, "deployment-receipt.yaml");
        if (File.Exists(receiptFile))
            SteamOsBridge.RestorePayload(receipt.GameRoot, receipt.SessionDirectory);

        bool restoredSteamConfig = false;
        string? steamRoot = ResolveSteamRoot();
        if (steamRoot != null)
        {
            foreach (var account in SteamOsSteamConfig.DiscoverUserAccounts(steamRoot))
            {
                if (!File.Exists(account.LocalConfigPath)) continue;
                string? current = SteamOsSteamConfig.ReadAppLaunchOptions(account.LocalConfigPath, receipt.AppId);
                if (current != null && (current == receipt.LaunchOptions || IsUgevrLaunchOption(current)))
                {
                    SteamOsSteamConfig.WriteAppLaunchOptions(account.LocalConfigPath, receipt.AppId, receipt.PreviousLaunchOptions ?? "");
                    restoredSteamConfig = true;
                }
            }
        }

        DeleteInstallReceipt(gameId);
        if (Directory.Exists(receipt.SessionDirectory))
        {
            try { Directory.Delete(receipt.SessionDirectory, true); }
            catch (IOException) { }
        }

        return new
        {
            enabled = false,
            restored_steam_config = restoredSteamConfig,
            steam_running = SteamOsSteamConfig.IsSteamRunningOnLinux(),
            message = "Game files restored to vanilla and UGEVR Steam Launch Options removed."
        };
    }

    static ProcessStartInfo? FrameGamepadStart(string? steamRoot, string appId)
    {
        if (steamRoot == null || !OperatingSystem.IsLinux()) return null;
        string folder = Path.Join(AppContext.BaseDirectory, "bin", "steam-frame-gamepad");
        string exe = Path.Join(folder, "ugevr-frame-gamepad");
        string manifest = Path.Join(folder, "actions.json");
        string library = Path.Join(steamRoot, "steamapps", "common", "SteamVR", "bin", "linux64");
        if (!File.Exists(exe) || !File.Exists(manifest) || !File.Exists(Path.Join(folder, "frame.json")) ||
            !File.Exists(Path.Join(library, "libopenvr_api.so"))) return null;
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, ArgumentList = { manifest, appId } };
        start.Environment["LD_LIBRARY_PATH"] = library;
        return start;
    }

    static void StopFrameGamepad(Process? pad)
    {
        if (pad == null) return;
        using (pad)
        {
            try { if (!pad.HasExited) pad.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception e) { Console.Error.WriteLine(e.Message); }
        }
    }

    internal object LaunchDirect(string gameId, ProtonGameOptions options)
    {
        if (!OperatingSystem.IsLinux())
            throw new InvalidOperationException("Direct Proton VR launch is only available on Linux / SteamOS.");

        lock (sessionGate)
        {
            if (activeSession != null && !activeSession.Process.HasExited)
                throw new InvalidOperationException($"Another VR session ({activeSession.GameName}) is currently running. Stop it first.");
        }

        var found = FindGame(gameId) ?? throw new KeyNotFoundException("Game not found in library.");
        string appId = (found.AppId ?? 480u).ToString(CultureInfo.InvariantCulture);
        var player = SteamOsBridge.InspectPlayer(found.Executable);
        if (!player.Supported || player.Backend == null || player.Architecture == null)
            throw new InvalidOperationException(player.NextStep ?? "This player build is not supported.");

        string? steamRoot = ResolveSteamRoot() ?? throw new IOException("Steam installation directory not found.");
        string compatData = Path.Combine(steamRoot, "steamapps", "compatdata", appId);
        string runId = Guid.NewGuid().ToString("D");
        string sessionDir = Path.Combine(SessionsRoot, runId);
        Directory.CreateDirectory(sessionDir);

        Process? pad = null;
        var gamepadStart = !options.FrameGamepad ? null :
            (options.VrRuntime == "openvr" && found.AppId.HasValue ? FrameGamepadStart(steamRoot, appId) : null)
            ?? throw new IOException("The Frame gamepad needs a Steam game, OpenVR and the Linux SteamVR helper.");
        var existingInstall = ReadInstallReceipt(gameId);
        bool needsRestore = existingInstall == null;
        string gameRoot = Path.GetDirectoryName(found.Executable)!;
        if (needsRestore)
        {
            string payloadDir = ResolvePayloadDirectory(player.Backend, player.Architecture)
                ?? throw new IOException($"Bundled UGEVR payload for {player.Backend} ({player.Architecture}) is missing.");
            SteamOsBridge.DeployPayload(player, sessionDir, payloadDir, options.VrRuntime, options.GraphicsApi);
        }
        else SteamOsBridge.ValidatePayload(player, null, options.VrRuntime, options.GraphicsApi);

        try
        {
            bool isIl2Cpp = player.Backend == "il2cpp";
            var sessionFields = new Dictionary<string, string>
            {
                ["run_id"] = runId,
                ["requested_runtime"] = options.VrRuntime,
                ["requested_graphics_api"] = options.GraphicsApi,
                ["requested_render_scale"] = options.VrRuntime == "openxr" ? "1" : options.RenderScale ?? "",
                ["requested_render_preset"] = SteamOsBridge.DefaultRenderPreset(options.VrRuntime, player),
                ["player_architecture"] = player.Architecture
            };
            if (isIl2Cpp)
                sessionFields["il2cpp_bootstrap_enabled"] = "true";

            var optionArgs = new List<string>
            {
                "--steam-root", steamRoot,
                "--vr-runtime", options.VrRuntime,
                "--graphics-api", options.GraphicsApi
            };
            if (!string.IsNullOrWhiteSpace(options.Proton)) optionArgs.AddRange(["--proton", options.Proton]);
            if (!string.IsNullOrWhiteSpace(options.Runtime)) optionArgs.AddRange(["--runtime", options.Runtime]);
            if (options.VrRuntime == "openxr")
            {
                if (!string.IsNullOrWhiteSpace(options.OpenXrLoader)) optionArgs.AddRange(["--openxr-loader", options.OpenXrLoader]);
                if (!string.IsNullOrWhiteSpace(options.OpenXrRuntimeJson)) optionArgs.AddRange(["--openxr-runtime-json", options.OpenXrRuntimeJson]);
            }
            if (hostArch == Architecture.Arm64 && options.FexTsoEnabled.HasValue)
                optionArgs.AddRange(["--fex-tso-enabled", options.FexTsoEnabled.Value ? "true" : "false"]);

            Directory.CreateDirectory(compatData);
            SteamOsBridge.ApplyDesktopProfile(sessionFields, new ProfileStore(ProfilesRoot, gameId), found.Executable);
            var startInfo = SteamOsBridge.BuildProtonStart(optionArgs.ToArray(), found.Executable, appId, compatData, sessionDir, sessionFields, hostArch);
            if (gamepadStart != null)
                pad = Process.Start(gamepadStart) ?? throw new IOException("Could not start the Steam Frame gamepad.");
            var process = Process.Start(startInfo) ?? throw new IOException("Could not start Steam Linux Runtime / Proton.");

            var session = new ActiveSteamOsSession
            {
                RunId = runId,
                GameId = gameId,
                GameName = found.Name,
                Executable = found.Executable,
                GameRoot = gameRoot,
                SessionDirectory = sessionDir,
                VrRuntime = options.VrRuntime,
                GraphicsApi = options.GraphicsApi,
                Backend = player.Backend,
                Architecture = player.Architecture,
                SessionFields = sessionFields,
                Process = process,
                FrameGamepad = pad,
                NeedsRestore = needsRestore
            };
            lock (sessionGate) { activeSession = session; }
            _ = MonitorSessionAsync(session);
            return GetSessionStatus();
        }
        catch
        {
            StopFrameGamepad(pad);
            if (needsRestore && File.Exists(Path.Combine(sessionDir, "deployment-receipt.yaml")))
            {
                try { SteamOsBridge.RestorePayload(gameRoot, sessionDir); }
                catch { }
            }
            throw;
        }
    }

    async Task MonitorSessionAsync(ActiveSteamOsSession session)
    {
        string statusPath = Path.Combine(session.SessionDirectory, "injector-status.yaml");
        try
        {
            while (!session.Process.HasExited)
            {
                try
                {
                    ulong pairs = SteamOsBridge.ReadHeartbeatPairs(statusPath, session.SessionFields, out var status);
                    if (status != null)
                    {
                        session.EngineReady = status.GetValueOrDefault("engine_ready") == "true";
                        session.RuntimeReady = status.GetValueOrDefault("runtime_ready") == "true";
                        session.RenderingActive = status.GetValueOrDefault("rendering_active") == "true";
                        session.FeatureAdmission = status.GetValueOrDefault("feature_admission");
                        session.Error = status.GetValueOrDefault("last_error");
                        if (pairs > 0)
                        {
                            session.SubmittedPairs = pairs;
                            session.State = "rendering";
                        }
                        if (int.TryParse(status.GetValueOrDefault("eye_width"), out int w)) session.EyeWidth = w;
                        if (int.TryParse(status.GetValueOrDefault("eye_height"), out int h)) session.EyeHeight = h;
                    }
                }
                catch (Exception e) when (e is FormatException or InvalidOperationException or IOException)
                {
                    session.Error = e.Message;
                }
                await Task.Delay(350);
            }
            session.State = "exited";
        }
        finally
        {
            StopFrameGamepad(session.FrameGamepad);
            if (session.NeedsRestore && !session.Restored && File.Exists(Path.Combine(session.SessionDirectory, "deployment-receipt.yaml")))
            {
                try
                {
                    SteamOsBridge.RestorePayload(session.GameRoot, session.SessionDirectory);
                    session.Restored = true;
                }
                catch (Exception e)
                {
                    session.Error = "Cleanup failed: " + e.Message;
                }
            }
        }
    }

    internal object GetSessionStatus()
    {
        lock (sessionGate)
        {
            if (activeSession == null)
                return new { active = false };
            bool alive = !activeSession.Process.HasExited;
            return new
            {
                active = alive,
                run_id = activeSession.RunId,
                game_id = activeSession.GameId,
                game_name = activeSession.GameName,
                state = alive ? activeSession.State : "exited",
                vr_runtime = activeSession.VrRuntime,
                graphics_api = activeSession.GraphicsApi,
                backend = activeSession.Backend,
                architecture = activeSession.Architecture,
                engine_ready = activeSession.EngineReady,
                runtime_ready = activeSession.RuntimeReady,
                rendering_active = activeSession.RenderingActive,
                submitted_pairs = activeSession.SubmittedPairs,
                feature_admission = activeSession.FeatureAdmission,
                eye_width = activeSession.EyeWidth,
                eye_height = activeSession.EyeHeight,
                restored = activeSession.Restored,
                error = alive && activeSession.FrameGamepad is { HasExited: true } && string.IsNullOrEmpty(activeSession.Error)
                    ? "Frame gamepad stopped. Check SteamVR and /dev/uinput access." : activeSession.Error
            };
        }
    }

    internal object StopActiveSession()
    {
        ActiveSteamOsSession? current;
        lock (sessionGate) { current = activeSession; }
        if (current == null)
            return new { stopped = true };
        try
        {
            if (!current.Process.HasExited)
                current.Process.Kill(entireProcessTree: true);
            current.Process.WaitForExit(5000);
        }
        catch (InvalidOperationException) { }
        if (current.NeedsRestore && !current.Restored && File.Exists(Path.Combine(current.SessionDirectory, "deployment-receipt.yaml")))
        {
            SteamOsBridge.RestorePayload(current.GameRoot, current.SessionDirectory);
            current.Restored = true;
        }
        current.State = "stopped";
        return GetSessionStatus();
    }

    internal object ReadProfile(string gameId)
    {
        var store = new ProfileStore(ProfilesRoot, gameId);
        var resolved = store.Resolve(null, null);
        var settings = ProfileModel.Settings.Values
            .OrderBy(s => s.Apply)
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .Select(s =>
            {
                var current = resolved.Values[s.Name];
                return new
                {
                    name = s.Name,
                    category = DesktopProfileEdit.Category(s.Name).Replace("&&", "&"),
                    value = current.Value,
                    source = current.Source,
                    default_value = s.DefaultValue,
                    hint = DesktopProfileEdit.Hint(s),
                    choices = DesktopProfileEdit.Choices(s),
                    apply = s.Apply == ApplyRequirement.Live ? "live" : "restart",
                    save_effect = DesktopProfileEdit.SaveEffect(s)
                };
            })
            .ToArray();
        return new
        {
            game_id = gameId,
            settings
        };
    }

    internal object SaveProfileSetting(string gameId, string settingKey, string? value, bool reset)
    {
        Directory.CreateDirectory(ProfilesRoot);
        var store = new ProfileStore(ProfilesRoot, gameId);
        if (!reset && settingKey is "LaunchProfile" or "Tracking.CameraSlot")
        {
            store.SelectLaunchProfile(settingKey == "LaunchProfile" ? value ?? "" :
                ProfileModel.Validate(settingKey, value ?? ""), selectView: settingKey == "LaunchProfile");
            return new { saved = true, message = "Launch profile saved for the next session." };
        }
        if (!ProfileModel.Settings.TryGetValue(settingKey, out var descriptor))
            throw new ArgumentException($"Unknown profile setting: {settingKey}");
        if (reset)
        {
            var preview = store.PreviewEdit("personal", settingKey, null);
            store.Edit("personal", preview.Revision, settingKey, null, true);
            return new { saved = true, setting = settingKey, value = descriptor.DefaultValue, message = $"Reset {settingKey} to default ({descriptor.DefaultValue})." };
        }
        string validated = ProfileModel.Validate(settingKey, value ?? "");
        var editPreview = store.PreviewEdit("personal", settingKey, validated);
        store.Edit("personal", editPreview.Revision, settingKey, validated, false);
        return new { saved = true, setting = settingKey, value = validated, message = DesktopProfileEdit.Saved(descriptor, validated) };
    }

    internal object RegisterUgevrInSteam()
    {
        if (Windows != null) throw new InvalidOperationException("Steam Proton integration requires Linux.");
        string? steamRoot = ResolveSteamRoot() ?? throw new IOException("Steam installation directory not found.");
        var accounts = SteamOsSteamConfig.DiscoverUserAccounts(steamRoot);
        if (accounts.Length == 0)
            throw new IOException("No Steam user accounts found under userdata/. Log in to Steam once first.");

        string launcher = Path.Combine(payloadBaseRoot, "bin", "ugevr-steamos-app.sh");
        if (!File.Exists(launcher))
            launcher = Path.Combine(payloadBaseRoot, "UGEVR.Frontend");
        string icon = Path.Combine(payloadBaseRoot, "UGEVR.svg");
        if (!File.Exists(icon)) icon = "";

        int updated = 0;
        foreach (var account in accounts)
        {
            SteamOsSteamConfig.AddOrUpdateNonSteamShortcut(account.ShortcutsPath, "UGEVR", launcher, payloadBaseRoot, icon);
            ++updated;
        }
        return new
        {
            added = true,
            accounts_updated = updated,
            steam_running = SteamOsSteamConfig.IsSteamRunningOnLinux(),
            message = SteamOsSteamConfig.IsSteamRunningOnLinux()
                ? "Added UGEVR to Steam! Restart Steam to see UGEVR in your Non-Steam Games library."
                : "Added UGEVR to Steam! Open Steam and launch UGEVR from your Non-Steam Games library."
        };
    }

    internal string? FindArtworkPath(string? steamRoot, uint appId, bool banner = false)
    {
        if (string.IsNullOrWhiteSpace(steamRoot)) return null;
        return SteamTileArtwork.Find(Path.Combine(steamRoot, "appcache", "librarycache"), appId, banner);
    }

    internal string? ResolvePayloadDirectory(string backend, string architecture)
    {
        string folder = backend == "il2cpp"
            ? (architecture == "x86" ? "payload-il2cpp-x86" : "payload-il2cpp")
            : (architecture == "x86" ? "payload-x86" : "payload");
        string[] roots = [payloadBaseRoot, Path.GetFullPath(Path.Combine(payloadBaseRoot, ".."))];
        foreach (string root in roots)
        {
            string candidate = Path.Combine(root, folder);
            if (!Directory.Exists(candidate)) continue;
            if (backend == "il2cpp" &&
                File.Exists(Path.Combine(candidate, "version.dll")) &&
                File.Exists(Path.Combine(candidate, "UGEVR", "UgevrIl2CppPlayer.dll")))
                return candidate;
            if (backend == "mono" && architecture == "x86")
            {
                if (SteamOsBridge.HasMonoX86Payload(candidate)) return candidate;
                continue;
            }
            if (backend == "mono" &&
                File.Exists(Path.Combine(candidate, "winhttp.dll")) &&
                File.Exists(Path.Combine(candidate, "UnityVRRenderBridge.dll")))
                return candidate;
        }
        return null;
    }

    string[] BuildLinuxProtonArgs(string? steamRoot, string executable, uint? appId, ProtonGameOptions options)
    {
        var args = new List<string>
        {
            "--exe", executable,
            "--vr-runtime", options.VrRuntime,
            "--graphics-api", options.GraphicsApi,
            "--host-arch", hostArch == Architecture.Arm64 ? "arm64" : "x64"
        };
        if (!string.IsNullOrWhiteSpace(steamRoot)) args.AddRange(["--steam-root", steamRoot]);
        if (appId.HasValue) args.AddRange(["--steam-app-id", appId.Value.ToString(CultureInfo.InvariantCulture)]);
        if (!string.IsNullOrWhiteSpace(options.Proton)) args.AddRange(["--proton", options.Proton]);
        if (!string.IsNullOrWhiteSpace(options.Runtime)) args.AddRange(["--runtime", options.Runtime]);
        if (options.VrRuntime == "openxr")
        {
            if (!string.IsNullOrWhiteSpace(options.OpenXrLoader)) args.AddRange(["--openxr-loader", options.OpenXrLoader]);
            if (!string.IsNullOrWhiteSpace(options.OpenXrRuntimeJson)) args.AddRange(["--openxr-runtime-json", options.OpenXrRuntimeJson]);
        }
        if (hostArch == Architecture.Arm64 && options.FexTsoEnabled.HasValue)
            args.AddRange(["--fex-tso-enabled", options.FexTsoEnabled.Value ? "true" : "false"]);
        return args.ToArray();
    }

    DesktopLibraryState SafeReadLibrary()
    {
        try { return libraryStore.Read(); }
        catch { return new([], null); }
    }

    static bool TryParseSteamAppId(string gameId, out uint appId)
    {
        appId = 0;
        return gameId.StartsWith("steam:", StringComparison.Ordinal) &&
            SteamGameDiscovery.TryAppId(gameId["steam:".Length..], out appId);
    }

    static bool IsUgevrLaunchOption(string text) =>
        text.Contains("ugevr-proton-launch.sh", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("UGEVR_IL2CPP_STEREO", StringComparison.Ordinal) ||
        text.Contains("winhttp=n,b", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("version=n,b", StringComparison.OrdinalIgnoreCase);

    static string SanitizeId(string id) =>
        string.Concat(id.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    string ReceiptPath(string gameId) => Path.Combine(InstallsRoot, SanitizeId(gameId) + ".json");

    SteamOsInstallReceipt? ReadInstallReceipt(string gameId)
    {
        string path = ReceiptPath(gameId);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<SteamOsInstallReceipt>(File.ReadAllText(path)); }
        catch { return null; }
    }

    Dictionary<string, SteamOsInstallReceipt> ReadAllInstallReceipts()
    {
        var map = new Dictionary<string, SteamOsInstallReceipt>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(InstallsRoot)) return map;
        foreach (string file in Directory.EnumerateFiles(InstallsRoot, "*.json"))
        {
            try
            {
                var r = JsonSerializer.Deserialize<SteamOsInstallReceipt>(File.ReadAllText(file));
                if (r != null) map[r.GameId] = r;
            }
            catch { }
        }
        return map;
    }

    void WriteInstallReceipt(string gameId, SteamOsInstallReceipt receipt)
    {
        Directory.CreateDirectory(InstallsRoot);
        string path = ReceiptPath(gameId);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, overwrite: true);
    }

    void DeleteInstallReceipt(string gameId)
    {
        string path = ReceiptPath(gameId);
        if (File.Exists(path)) File.Delete(path);
    }
}
