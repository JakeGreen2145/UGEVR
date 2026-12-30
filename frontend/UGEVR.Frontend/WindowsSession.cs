using System.Globalization;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    // Windows owns the controller session. Closing the desktop leaves the supervisor
    // responsible for cleanup and the next app instance can reconnect by receipt.
    internal sealed class WindowsSession(string sessionsRoot, string profilesRoot)
    {
        sealed record Review(string Id, LibraryGame Game, string Build, string Pin,
            ProfileResolution Profile, bool Deploy, QuickSettingsTarget? Menu);
        sealed record Session(string Directory, Identity Target, DesktopGameManager.Game Game);
        readonly SemaphoreSlim changes = new(1, 1);
        volatile Review? reviewed;
        volatile Session? observed;
        sealed record Plan(string Run, long Revision, string Digest);
        Plan? pendingPlan;

        internal static string? SteamRoot()
        {
            if (Environment.GetEnvironmentVariable("UGEVR_STEAM_ROOT") is string root) return root;
            if (!OperatingSystem.IsWindows()) return null;
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam", writable: false);
                if (key?.GetValue("SteamPath") is string path && Path.IsPathFullyQualified(path)) return path;
            }
            catch (Exception error) when (SteamGameDiscovery.Unavailable(error)) { }
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            return string.IsNullOrEmpty(programs) ? null : Path.Combine(programs, "Steam");
        }

        internal static StoreUnityGame[] OtherStores(bool explicitRoot)
        {
            string? epic = Environment.GetEnvironmentVariable("UGEVR_EPIC_MANIFESTS");
            if (explicitRoot || Environment.GetEnvironmentVariable("UGEVR_STEAM_ROOT") != null || !OperatingSystem.IsWindows())
                return string.IsNullOrWhiteSpace(epic) ? [] : StoreGameDiscovery.DiscoverEpic(epic);
            epic ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic", "EpicGamesLauncher", "Data", "Manifests");
            return StoreGameDiscovery.DiscoverEpic(epic)
                .Concat(StoreGameDiscovery.DiscoverGog(StoreGameDiscovery.GogInstalls()))
                .Concat(StoreGameDiscovery.DiscoverXbox()).ToArray();
        }

        async Task<Session?> FindAsync(DesktopGameManager.Game game)
        {
            if (!Directory.Exists(sessionsRoot)) return null;
            Session? found = null;
            await foreach (var (directory, saved) in DesktopSessionDiscovery.Find(sessionsRoot, game.Library, () => false))
            {
                if (saved.GetValueOrDefault("cleanup_complete") == "true" || DesktopSessionDiscovery.OwnersExited(saved))
                    throw new IOException(DesktopSessionDiscovery.RecoveryMessage(directory));
                if (found != null) throw new IOException("Multiple sessions for this game. Review the controller receipts.");
                found = new(directory, Identify(saved), game);
            }
            return found;
        }

        internal async Task<object> InspectAsync(DesktopGameManager.Game game)
        {
            var details = new List<string>();
            var issues = new List<string>();
            string build = "";
            AdapterLaunch adapter = default;
            Review? review = null;
            DesktopDeployment? deployment = null;
            try
            {
                adapter = await Inspect(game.Executable, details, hash => build = hash);
                string pin = adapter.Pin ?? throw new IOException(adapter.Refusal);
                var profile = DesktopLaunchReview.Resolve(profilesRoot, game.Library, build);
                deployment = DesktopDeployment.Resolve(adapter, AppContext.BaseDirectory);
                deployment?.Verify();
                if (adapter.RequiresEngineBinding)
                    DesktopPayload.ValidateMono(game.Executable, build, pin, deployment?.Payload);
                var previous = await FindAsync(game);
                if (previous != null)
                {
                    observed = previous;
                    throw new IOException("A session is already open. Check its status before launching again.");
                }
                review = new(Guid.NewGuid().ToString("N"), game.Library, build, pin, profile,
                    deployment != null, DesktopLaunchReview.OfferQuickSettings(game.Library, build, profile));
                reviewed = review;
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or FormatException)
            {
                issues.Add(error.Message);
            }
            var settings = review?.Profile.Values.Where(kv =>
                kv.Key is "Tracking.UnitsPerMeter" or "Rendering.Runtime" or "Rendering.RenderScale" or "Rendering.Spectator" or "Rendering.PortalMode" or "Motion.Turn" or "Motion.Movement")
                .Select(kv => new { name = kv.Key, value = kv.Value.Value, source = kv.Value.Source });
            return new
            {
                game.GameId, game.AppId, game.Name, game.Executable,
                player = new { route = adapter.Route, backend = adapter.Pin == null ? null : adapter.IsIl2Cpp ? "il2cpp" : "mono",
                    architecture = adapter.PlayerArchitecture, supported = adapter.Pin != null },
                payload_available = review != null,
                payload_folder = deployment != null ? Path.GetFileName(deployment.Payload) : "Existing installation",
                preflight_ready = review != null,
                preflight = new { next_steps = issues, diagnostics = details },
                review_id = review?.Id, temporary_setup = review?.Deploy, quick_settings = review?.Menu?.Title, settings
            };
        }

        internal async Task<object> LaunchAsync(DesktopGameManager.Game game, string id, bool quick)
        {
            if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Windows launch requires Windows.");
            if (!await changes.WaitAsync(0)) throw new IOException("A desktop operation is still running.");
            try
            {
                var review = Interlocked.Exchange(ref reviewed, null);
                if (review == null || review.Id != id || review.Game != game.Library || quick && review.Menu == null)
                    throw new IOException("Game selection changed. Review the launch again.");
                if (await FindAsync(game) != null)
                    throw new IOException("A session for this game is still open.");
                string directory = Path.Combine(sessionsRoot, Guid.NewGuid().ToString("D"));
                var args = DesktopLaunchReview.Arguments(game.Library, directory, profilesRoot);
                int result = await Launch([.. args, "--expected-adapter-sha256", review.Pin], false,
                    (exe, build, _, deployment) =>
                    {
                        if (exe != game.Executable || build != review.Build || review.Deploy != (deployment != null) ||
                            !DesktopLaunchReview.Matches(review.Profile, DesktopLaunchReview.Resolve(profilesRoot, game.Library, build)))
                            throw new IOException("Game files or profile changed. Review the launch again.");
                        deployment?.Verify();
                        ProfileStore.CheckPath(profilesRoot);
                        Directory.CreateDirectory(profilesRoot);
                        return new(review.Profile.LaunchDigest(game.GameId, build), quick ? review.Menu : null);
                    });
                observed = await FindAsync(game);
                if (result != 0 && result != 4) throw new IOException("Launch failed. Review the session in " + directory);
                return new { message = result == 4 ? "Game started. Waiting for stereo rendering." : "Launch confirmed." };
            }
            finally { changes.Release(); }
        }

        internal DesktopAgent.Target AgentTarget(string run)
        {
            if (observed is not { } session || run != session.Target.Run)
                throw new InvalidOperationException("Select a running game session.");
            return new(session.Directory, run, profilesRoot, session.Game.GameId);
        }

        internal string? ActiveRun => observed?.Target.Run;

        internal async Task<object> StatusAsync()
        {
            if (observed is not { } session) return new { active = false };
            var view = await ReadStatus(session.Directory, session.Target);
            if (view.GetValueOrDefault("cleanup_complete") == "true")
            {
                Interlocked.CompareExchange(ref observed, null, session);
                return new { active = false, restored = view.GetValueOrDefault("deployment_restored") is "true" or "not_applicable" };
            }
            var status = new SessionStatus(view);
            bool resume = view.GetValueOrDefault("rendering_requested") == "false";
            bool recover = DesktopVrRecovery.TryGetCancelledRevision(view, out _);
            var revision = view.GetValueOrDefault("last_command_revision", "");
            bool rendered = status.HasRendered(out var pairs);
            return new
            {
                active = true, game_name = session.Game.Name, game_id = session.Game.GameId, run_id = session.Target.Run,
                state = view.GetValueOrDefault("state"), submitted_pairs = rendered ? pairs : 0,
                feature_admission = view.GetValueOrDefault("feature_admission"),
                error = view.GetValueOrDefault("last_error"), revision, resume, recover,
                can_change = recover || status.CanChange(revision, resume),
                can_stop = status.Owned && view.GetValueOrDefault("process_identity") == "matched" &&
                    view.GetValueOrDefault("state") is "active" or "failed" or "waiting_for_injector",
                session_dir = session.Directory
            };
        }

        internal async Task<object> CommandAsync(string operation, string runId, string? revision, string? expectedPlan = null, string? value = null)
        {
            if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Windows controls require Windows.");
            if (!await changes.WaitAsync(0)) throw new IOException("A desktop operation is still running.");
            try
            {
                if (observed is not { } session || runId != session.Target.Run)
                    throw new IOException("The selected session changed. Refresh before retrying.");
                var view = await ReadStatus(session.Directory, session.Target);
                string[] target = ["--session-dir", session.Directory, "--expected-run-id", runId];
                if (operation is "preview" or "apply")
                {
                    long ack = RequireActive(view, "Review saved settings");
                    string[] selected = ["--session-dir", session.Directory, "--storage-root", profilesRoot,
                        "--game-id", session.Game.GameId];
                    if (revision != ack.ToString(CultureInfo.InvariantCulture) || !new SessionStatus(view).CanChange(revision))
                        throw new IOException("The session changed. Review the saved settings again.");
                    if (operation == "apply")
                    {
                        var plan = pendingPlan;
                        pendingPlan = null;
                        if (plan == null || plan.Run != runId || plan.Revision != ack || plan.Digest != expectedPlan)
                            throw new IOException("Review the saved plan before applying it.");
                        var applied = await ApplyReviewedProfile(selected, session.Directory, session.Target, ack, plan.Digest);
                        return new { message = applied == null ? "Command pending. Check the session before retrying." :
                            $"Injector acknowledged the saved changes at revision {applied}." };
                    }
                    pendingPlan = null;
                    var (code, output) = await Query(["profile", "preview", ..selected]);
                    var preview = FlatYaml.Parse(output);
                    if (code != 0 || preview.GetValueOrDefault("schema_version") != "1" ||
                        preview["run_id"] != runId || preview["acknowledged_revision"] != revision)
                        throw new IOException(preview.GetValueOrDefault("error", "Profile preview refused."));
                    if (preview["operation_result"] != "live_pending")
                        return new { message = preview["operation_result"] switch
                        {
                            "unchanged" => "Saved settings match this session.",
                            "restart_required" => "Restart the game to apply the saved settings.",
                            _ => throw new IOException("Unknown profile preview result.")
                        }};
                    string changesText = DesktopSavedPlan.LiveChanges(preview);
                    if (!ProfileStore.ValidHash(preview["plan_sha256"])) throw new IOException("Invalid plan digest.");
                    pendingPlan = new(runId, ack, preview["plan_sha256"]);
                    return new { changes = changesText, digest = pendingPlan.Digest };
                }
                if (operation == "export")
                {
                    string path = Path.Combine(Path.GetDirectoryName(sessionsRoot)!, $"UGEVR-support-{Guid.NewGuid():N}.zip");
                    var (code, output) = await Query(["support-bundle", ..target, "--archive", path]);
                    var receipt = FlatYaml.Parse(output);
                    if (code != 0 || receipt.GetValueOrDefault("operation_result") != "exported" || receipt.GetValueOrDefault("run_id") != runId)
                        throw new IOException(receipt.GetValueOrDefault("error", "Export was not confirmed."));
                    return new { message = $"Support bundle saved to {path}. Review the archive before sharing." };
                }
                if (operation == "stop")
                {
                    RequireStopTarget(view);
                    var (code, output) = await Query(["stop", ..target, "--timeout-seconds", "5"]);
                    var receipt = FlatYaml.Parse(output);
                    if (Identify(receipt) != session.Target) throw new IOException("Mismatched stop receipt.");
                    if (code == 4 && receipt["operation_result"] == "stop_pending")
                        return new { message = "Exit requested. Close the game normally and wait for cleanup." };
                    if (code != 0 || receipt["state"] != "stopped" || receipt["process_alive"] != "false" ||
                        receipt["cleanup_complete"] != "true" || receipt["deployment_restored"] is not ("true" or "not_applicable"))
                        throw new IOException("Exit or cleanup is unconfirmed. Check the session receipt.");
                    return new { message = "Game exited and cleanup completed." };
                }

                long current = RequireActive(view, "Change VR state");
                bool recover = DesktopVrRecovery.TryGetCancelledRevision(view, out long cancelled);
                bool resume = view.GetValueOrDefault("rendering_requested") == "false";
                bool extension = operation is "inspect" or "attachment-reload" or "attachment-detach" or "lua-status" or "lua-disable" or "lua-reload";
                if (!extension && operation is not ("disable" or "resume" or "recenter" or "camera-preset" or "retain-game-tilt" or "units-per-meter") ||
                    revision != view.GetValueOrDefault("last_command_revision") ||
                    revision != (recover ? cancelled : current).ToString(CultureInfo.InvariantCulture) ||
                    (recover ? operation != "disable" : !new SessionStatus(view).CanChange(revision, resume) || resume != (operation == "resume")))
                    throw new IOException("The game state changed. Refresh before retrying.");
                if (operation == "disable")
                {
                    var disabled = await SendDisable(session.Directory, session.Target, recover ? cancelled : current, true);
                    return new { message = disabled.Message };
                }
                string[] command = extension ? ["live", operation] : ["configure", "--enabled", "true"];
                string[] adjustment = operation switch
                {
                    "resume" => ["--wait-for-render", "true"],
                    "recenter" when value is null or "position" or "horizontal" or "height" or "yaw" or "horizon" or "rotation" or "reset-horizon"
                        => ["--recenter", value ?? "true"],
                    "camera-preset" when value is "0" or "1" or "2" or "3" => ["--camera-preset", value],
                    "retain-game-tilt" when value is "true" or "false" => ["--retain-game-tilt", value],
                    "units-per-meter" => ["--units-per-meter", ProfileModel.Validate("Tracking.UnitsPerMeter", value ?? "")],
                    "lua-reload" when value != null && ProfileStore.ValidHash(value) => ["--approved-sha256", value],
                    _ when extension && operation != "lua-reload" => [],
                    _ => throw new ArgumentException("Review the requested session adjustment.")
                };
                var (exit, text) = await Query([..command, ..target, "--expected-command-revision", revision,
                    "--timeout-seconds", "5", ..adjustment]);
                var result = FlatYaml.Parse(text);
                if (exit != 0 || Identify(result) != session.Target || result["operation_result"] != "acknowledged" ||
                    result["requested_revision"] != result["acknowledged_revision"] ||
                    result["requested_revision"] != (current + 1).ToString(CultureInfo.InvariantCulture) ||
                    result["injector_status"] != "fresh" || result["rendering_active"] != "true" ||
                    result.GetValueOrDefault("injector_error") is { Length: > 0 })
                    throw new IOException("The game did not confirm the requested change.");
                if (extension && (result.GetValueOrDefault("extension_operation") != operation ||
                    result.GetValueOrDefault("extension_result") != "ok"))
                    throw new IOException(result.GetValueOrDefault("extension_detail", "The host did not confirm the command."));
                return new { message = extension ? result.GetValueOrDefault("extension_detail", "Host request acknowledged.") :
                    resume ? "VR resumed." : "Session change acknowledged." };
            }
            finally { changes.Release(); }
        }
    }
}
