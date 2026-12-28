#if WINDOWS
using System.Globalization;
using System.Windows.Forms;

namespace UGEVR.Frontend;

internal static partial class Program
{
    internal sealed partial class DesktopLibrary
    {
        readonly Label connection = new() { AutoSize = true, Text = "No VR session", UseMnemonic = false };
        readonly Button toggleVr = new() { AutoSize = true, Visible = false };
        readonly System.Windows.Forms.Timer sessionTimer = new() { Interval = 2000 };
        bool readingSession, changingVr;
        (LibraryGame Game, string Directory, string? Run)? observedSession;
        Dictionary<string, string>? trackingView;
        string? trackingDirectory;
        Action? refreshTrackingEvidence;

        void SetTrackingView(Dictionary<string, string>? view, string? directory = null)
        {
            trackingView = view;
            trackingDirectory = view != null ? directory : null;
            refreshTrackingEvidence?.Invoke();
        }
        (string Directory, Identity Target, long Revision, bool Resume, bool RecoverCancelled)? action;
        (Identity Target, long Ticks, ulong Pairs)? previousCadence;

        void AddSessionBar(Panel footer)
        {
            var line = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(16, 0, 16, 4) };
            connection.MaximumSize = new System.Drawing.Size(ClientSize.Width - 48, 0);
            ClientSizeChanged += (_, _) => connection.MaximumSize = new System.Drawing.Size(Math.Max(1, ClientSize.Width - 48), 0);
            line.Controls.Add(connection);
            line.Controls.Add(toggleVr);
            footer.Controls.Add(line);
            toggleVr.Click += async (_, _) => await ChangeVr();
            sessionTimer.Tick += async (_, _) =>
            {
                refreshTrackingEvidence?.Invoke();
                await RefreshSession();
            };
            Shown += async (_, _) =>
            {
                sessionTimer.Start();
                await RefreshSession();
            };
            Disposed += (_, _) => sessionTimer.Dispose();
        }

        async Task RefreshSession()
        {
            if (readingSession || changingVr || busy || IsDisposed) return;
            readingSession = true;
            action = null;
            toggleVr.Enabled = false;
            var game = selected;
            try
            {
                if (game == null) { ShowConnection("No game selected"); return; }
                var root = Path.Combine(DataRoot, "sessions");
                if (!Directory.Exists(root))
                {
                    ShowConnection(observedSession?.Game == game ? "Session records unavailable. Check " + root : "No VR session");
                    return;
                }
                // Only inspect app-owned session directories. Stop at ambiguity rather than
                // offering control of an arbitrary session for the same executable.
                var candidates = new List<(string Directory, Dictionary<string, string> View)>();
                await foreach (var (directory, saved) in DesktopSessionDiscovery.Find(root, game,
                    () => IsDisposed || busy || selected != game))
                {
                    if (saved.GetValueOrDefault("cleanup_complete") == "true" ||
                        (saved.GetValueOrDefault("prepared_mode") == "false" && DesktopSessionDiscovery.OwnersExited(saved)))
                    {
                        observedSession = (game, directory, saved["run_id"]);
                        ShowConnection(DesktopSessionDiscovery.RecoveryMessage(directory));
                        return;
                    }
                    var view = await ReadStatus(directory, Identify(saved));
                    if (IsDisposed || busy || selected != game) return;
                    // If cleanup raced the scan, let discovery check the restoration
                    // receipt on the next tick before offering another launch.
                    candidates.Add((directory, view));
                    if (candidates.Count > 1) break;
                }
                if (IsDisposed || busy || selected != game) return;
                if (candidates.Count == 0)
                {
                    if (observedSession is { } previous && previous.Game == game)
                        await FinishSession(game, previous.Directory, previous.Run);
                    else ShowConnection("No VR session");
                    return;
                }
                if (candidates.Count > 1)
                {
                    ShowConnection("Multiple sessions for this game");
                    return;
                }

                var (session, current) = candidates[0];
                var target = Identify(current);
                observedSession = (game, session, target.Run);
                string Get(string key) => current.GetValueOrDefault(key, "");
                if (Get("process_identity") == "exited" || Get("cleanup_complete") == "true")
                {
                    ShowConnection("Game exited. Waiting for cleanup…");
                    return;
                }
                bool trusted = Get("injector_status") == "fresh" && Get("process_identity") == "matched" &&
                    Get("owned_process") == "true" && HasProviderOwnership(current);
                bool rendering = Get("rendering_active") == "true";
                bool connected = trusted && Get("state") == "active" && Get("engine_ready") == "true" && Get("runtime_ready") == "true";
                bool submitted = ulong.TryParse(Get("submitted_pairs"), out var pairs) && pairs > 0;
                if (connected && rendering && submitted && unconfirmedDirectory == session)
                {
                    unconfirmedDirectory = null;
                    ShowSelection("VR rendering started after the initial launch check. Exit the game normally when finished.");
                }
                string state = connected && rendering && submitted ? "VR rendering" :
                    connected ? "VR connected · Waiting for stereo rendering…" :
                    Get("state") == "failed" ? "Session failed · " + Display(Get("last_error")) :
                    trusted && Get("runtime_ready") == "false"
                        ? "VR disconnected · Check the headset connection, then wait for the session to reconnect."
                        : Get("state") == "active"
                            ? "VR status unavailable · Check the injector connection and session log."
                            : "Session " + Display(Get("state"));
                if (connected &&
                    long.TryParse(Get("acknowledged_revision"), out var revision) && revision >= 0 &&
                    Get("acknowledged_revision") == Get("last_command_revision"))
                {
                    if (rendering && Get("rendering_requested") == "true")
                        action = (session, target, revision, false, false);
                    else if (!rendering && Get("rendering_requested") == "false")
                    {
                        action = (session, target, revision, true, false);
                        state = "VR off · Game running";
                    }
                }
                string? cadence = null;
                if (connected && rendering && submitted && long.TryParse(Get("injector_sample_utc_ticks"), out var ticks))
                {
                    if (previousCadence is { } prior && prior.Target == target && ticks > prior.Ticks &&
                        ticks - prior.Ticks <= TimeSpan.FromSeconds(10).Ticks && pairs > prior.Pairs)
                    {
                        double milliseconds = TimeSpan.FromTicks(ticks - prior.Ticks).TotalMilliseconds / (pairs - prior.Pairs);
                        cadence = FormattableString.Invariant($" · {1000 / milliseconds:F1} FPS / {milliseconds:F1} ms (stereo submissions)");
                    }
                    previousCadence = (target, ticks, pairs);
                }
                else previousCadence = null;
                SetTrackingView(connected ? current : null, session);
                connection.Text = state + cadence;
                toggleVr.Visible = toggleVr.Enabled = action.HasValue;
                toggleVr.Text = action?.Resume == true ? "Resume VR" : "Turn off VR";
                PresentCancelledVrRecovery(session, current);
            }
            catch (Exception error) when (IsLibraryError(error))
            {
                if (!IsDisposed && !busy && selected == game) ShowConnection("Session status unavailable · " + Display(error.Message));
            }
            finally
            {
                readingSession = false;
                if (!IsDisposed) RefreshLaunchActions();
            }
        }

        // Discovery skips completed sessions. Read the one we were following
        // once more so a disappearing heartbeat never implies restoration.
        async Task FinishSession(LibraryGame game, string directory, string? run)
        {
            var view = await ReadStatus(directory, null);
            if (IsDisposed || busy || selected != game) return;
            if ((run != null && view["run_id"] != run) ||
                !string.Equals(view["executable"], game.Executable, StringComparison.OrdinalIgnoreCase) ||
                view["process_alive"] == "true" ||
                (view["cleanup_complete"] != "true" && !DesktopSessionDiscovery.RecoveredAfterCrash(directory, view)))
                throw new IOException("Could not verify cleanup. Check " + directory);
            observedSession = null;
            if (sessionDirectory == directory) sessionDirectory = null;
            ShowConnection("No VR session");
            if (view["state"] == "stopped" && view["cleanup_complete"] == "true")
            {
                var exit = view.GetValueOrDefault("exit_code") is { Length: > 0 } code && code != "0"
                    ? $"Game exited with code {Display(code)}." : "Game exited.";
                if (view.GetValueOrDefault("failure_kind") == "initialization" &&
                    view.GetValueOrDefault("initialization_error") is { Length: > 0 } reason)
                    exit += " VR initialization failed. " + Display(reason);
                else if (unconfirmedDirectory == directory) exit += " VR rendering was never confirmed.";
                if (view.GetValueOrDefault("deployment_restored") == "true") exit += " Temporary setup restored.";
                ShowSelection(exit + " You can launch again.");
            }
            else if (view["state"] == "failed")
                ShowSelection("Session failed. " + Display(view["last_error"]) + " Check " + directory);
            else ShowSelection("Session ended. Review the game before launching again.");
        }

        internal void PresentCancelledVrRecovery(string directory, Dictionary<string, string> view)
        {
            if (!HasProviderOwnership(view) || !DesktopVrRecovery.TryGetCancelledRevision(view, out long cancelled))
                return;
            action = (directory, Identify(view), cancelled, false, true);
            connection.Text = "VR command cancelled. Turn VR off to recover before resuming.";
            toggleVr.Text = "Turn VR off to recover";
            toggleVr.Visible = toggleVr.Enabled = true;
        }

        void ShowConnection(string message)
        {
            previousCadence = null;
            SetTrackingView(null);
            connection.Text = message;
            toggleVr.Visible = false;
        }

        async Task ChangeVr()
        {
            if (readingSession || changingVr || action is not { } command) return;
            changingVr = true;
            toggleVr.Enabled = false;
            try
            {
                var view = await ReadStatus(command.Directory, command.Target);
                if (IsDisposed) return;
                long acknowledged = RequireActive(view, "Change VR state");
                bool currentRevision = command.RecoverCancelled
                    ? DesktopVrRecovery.TryGetCancelledRevision(view, out long cancelled) && cancelled == command.Revision
                    : acknowledged == command.Revision;
                if (!currentRevision)
                    throw new IOException("The session changed. Wait for the next status update.");
                var arguments = new List<string> {
                    command.Resume ? "configure" : "disable", "--session-dir", command.Directory,
                    "--expected-run-id", command.Target.Run, "--expected-command-revision",
                    command.Revision.ToString(CultureInfo.InvariantCulture), "--timeout-seconds", "5"
                };
                if (command.Resume) arguments.AddRange(["--enabled", "true", "--wait-for-render", "true"]);
                var (exit, text) = await Query(arguments.ToArray());
                var result = UGEVR.Controller.FlatYaml.Parse(text);
                if (result.TryGetValue("error", out var error)) throw new IOException(error);
                if (exit != 0 || Identify(result) != command.Target ||
                    result.GetValueOrDefault("operation_result") != "acknowledged" ||
                    result.GetValueOrDefault("requested_revision") != result.GetValueOrDefault("acknowledged_revision") ||
                    !long.TryParse(result.GetValueOrDefault("requested_revision"), out var revision) || revision != command.Revision + 1 ||
                    result.GetValueOrDefault("injector_status") != "fresh" ||
                    result.GetValueOrDefault("rendering_active") != (command.Resume ? "true" : "false"))
                    throw new IOException("VR state change is unconfirmed. Check the live session status.");
                if (!IsDisposed) status.Text = command.Resume ? "VR rendering resumed." : "VR is off. The game is still running.";
            }
            catch (Exception error) when (IsLibraryError(error))
            {
                if (!IsDisposed) ShowError(error);
            }
            finally
            {
                changingVr = false;
                await RefreshSession();
            }
        }
    }
}
#endif
