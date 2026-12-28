#if WINDOWS
using System.Globalization;
using System.Windows.Forms;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    internal sealed partial class DesktopLibrary
    {
        readonly Button recenter = ActionButton("Recenter"), stop = ActionButton("Stop");
        (string Directory, Identity Target)? stopTarget;
        readonly Label connection = new() { AutoSize = true, Text = "No VR session", UseMnemonic = false };
        readonly Button toggleVr = new() { AutoSize = true, Visible = false };
        readonly Button exportSupport = new() { Text = "Export support bundle", AutoSize = true, Enabled = false };
        readonly ComboBox spectator = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140,
            AccessibleName = "Spectator mode", AccessibleDescription = "Changes require restarting the game." };
        static readonly (string Label, string? Value)[] SpectatorChoices =
        [
            ("Inherit profile", null), ("Plugin default", ProfileModel.PluginDefault), ("Off", "off"),
            ("Left", "left-upright"), ("Right", "right-upright"), ("Left flipped", "left-flipped"), ("Right flipped", "right-flipped")
        ];
        const string SpectatorKey = "Rendering.Spectator";
        (LibraryGame Game, string Directory, string Run)? supportSession;
        long? spectatorRevision;
        bool exportingSupport;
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
            UpdateSummary();
        }
        (string Directory, Identity Target, long Revision, bool Resume, bool RecoverCancelled)? action;
        (Identity Target, long Ticks, ulong Pairs)? previousCadence;

        void AddSessionBar(Panel footer)
        {
            var line = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(20, 8, 20, 8) };
            connection.MaximumSize = new System.Drawing.Size(ClientSize.Width - 48, 0);
            ClientSizeChanged += (_, _) => connection.MaximumSize = new System.Drawing.Size(Math.Max(1, ClientSize.Width - 48), 0);
            connection.Margin = new Padding(3, 7, 12, 7);
            line.Controls.Add(connection);
            line.Controls.Add(toggleVr);
            line.Controls.Add(recenter);
            line.Controls.Add(sessionDrawer);
            line.Controls.Add(BuildAgentStudioButton());
            line.Controls.Add(stop);
            spectator.Items.AddRange(SpectatorChoices.Select(choice => choice.Label).ToArray());

            line.Controls.Add(exportSupport);
            footer.Controls.Add(line);
            spectator.DropDown += (_, _) => ReadSpectatorChoice();
            spectator.SelectionChangeCommitted += (_, _) => SaveSpectatorChoice();
            exportSupport.Click += async (_, _) => await ExportSelectedSupport();
            toggleVr.Click += async (_, _) => await ChangeVr();
            recenter.Click += async (_, _) => await ChangeVr("--recenter", "true");
            stop.Click += async (_, _) => await StopSession();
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

        void ReadSpectatorChoice()
        {
            spectatorRevision = null;
            spectator.SelectedIndex = -1;
            if (selected is not { } game) return;
            try
            {
                var store = new ProfileStore(Path.Combine(DataRoot, "profiles"), game.GameId);
                var saved = store.PreviewEdit("personal", SpectatorKey, null);
                spectatorRevision = saved.Revision;
                spectator.SelectedIndex = Array.FindIndex(SpectatorChoices, choice => choice.Value == saved.Previous);
            }
            catch (Exception error) when (IsLibraryError(error)) { ShowError(error); }
        }

        void SaveSpectatorChoice()
        {
            if (busy || selected is not { } game || spectator.SelectedIndex < 0 || spectatorRevision is not { } revision) return;
            var choice = SpectatorChoices[spectator.SelectedIndex];
            try
            {
                var store = new ProfileStore(Path.Combine(DataRoot, "profiles"), game.GameId);
                spectatorRevision = store.Edit("personal", revision, SpectatorKey, choice.Value, reset: choice.Value == null);
                BindProfile();
                status.Text = $"Spectator mode saved for {Display(Path.GetFileName(game.Executable))}. Restart the game to apply it.";
            }
            catch (Exception error) when (IsLibraryError(error))
            {
                ReadSpectatorChoice();
                ShowError(error);
            }
        }

        async Task ExportSelectedSupport()
        {
            if (busy || exportingSupport || supportSession is not { } target || target.Game != selected) return;
            exportingSupport = true;
            exportSupport.Enabled = false;
            try
            {
                using var dialog = new SaveFileDialog
                {
                    Title = "Export session timeline and eye diagnostics locally",
                    Filter = "Support bundle (*.zip)|*.zip", DefaultExt = "zip", AddExtension = true,
                    FileName = "UGEVR-support.zip", OverwritePrompt = false
                };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (selected != target.Game || supportSession != target)
                    throw new IOException("The selected session changed. Review the session bar before exporting.");
                if (File.Exists(dialog.FileName)) throw new IOException("Choose a new ZIP filename.");
                status.Text = "Exporting support bundle…";
                var (exit, text) = await Query("support-bundle", "--session-dir", target.Directory,
                    "--expected-run-id", target.Run, "--archive", dialog.FileName);
                if (IsDisposed) return;
                var result = FlatYaml.Parse(text);
                if (exit != 0 || result.GetValueOrDefault("operation_result") != "exported" ||
                    result.GetValueOrDefault("run_id") != target.Run)
                    throw new IOException(result.GetValueOrDefault("error", "The export could not be confirmed."));
                status.Text = "Support bundle saved to " + Display(dialog.FileName) + ". Review the ZIP before sharing.";
            }
            catch (Exception error) when (IsLibraryError(error))
            {
                if (!IsDisposed) status.Text = "Could not export support bundle. " + Display(error.Message);
            }
            finally
            {
                exportingSupport = false;
                if (!IsDisposed) RefreshLaunchActions();
            }
        }

        async Task RefreshSession()
        {
            if (readingSession || changingVr || busy || IsDisposed) return;
            readingSession = true;
            action = null;
            toggleVr.Enabled = false;
            sessionControls.Enabled = recenter.Enabled = stop.Enabled = false;
            stopTarget = null;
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
                        supportSession = (game, directory, saved["run_id"]);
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
                    supportSession = null;
                    ShowConnection("Multiple sessions for this game");
                    return;
                }

                var (session, current) = candidates[0];
                var target = Identify(current);
                observedSession = (game, session, target.Run);
                supportSession = (game, session, target.Run);
                string Get(string key) => current.GetValueOrDefault(key, "");
                if (Get("process_identity") == "exited" || Get("cleanup_complete") == "true")
                {
                    ShowConnection("Game exited. Waiting for cleanup…");
                    return;
                }
                var status = new SessionStatus(current);
                if (status.Owned && Get("process_identity") == "matched" && Get("process_alive") == "true" &&
                    Get("state") is "active" or "failed" or "waiting_for_injector")
                    stopTarget = (session, target);
                bool connected = status.Connected;
                bool submitted = status.HasRendered(out var pairs);
                if (submitted && unconfirmedDirectory == session)
                {
                    unconfirmedDirectory = null;
                    ShowSelection("VR rendering started after the initial launch check. Exit the game normally when finished.");
                }
                string state = submitted ? "VR rendering" :
                    connected ? "VR connected · Waiting for stereo rendering…" :
                    Get("state") == "failed" ? "Session failed · Check Details or export a support bundle." :
                    status.Current && Get("runtime_ready") == "false"
                        ? "VR disconnected · Check the headset connection, then wait for the session to reconnect."
                        : Get("state") == "active"
                            ? "VR status unavailable · Check the injector connection and session log."
                            : "Session " + Display(Get("state"));
                if (Get("state") == "failed") sessionError = Display(Get("last_error"));
                string requested = Get("rendering_requested");
                bool resume = requested == "false";
                if (requested is "true" or "false" && status.CanChange(Get("last_command_revision"), resume) &&
                    long.TryParse(Get("last_command_revision"), NumberStyles.None, CultureInfo.InvariantCulture, out var revision))
                {
                    action = (session, target, revision, resume, false);
                    if (resume) state = "VR off · Game running";
                }
                string? cadence = null;
                if (submitted && long.TryParse(Get("injector_sample_utc_ticks"), out var ticks))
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
                if (!IsDisposed && !busy && selected == game)
                {
                    sessionError = Display(error.Message);
                    ShowConnection("Session unavailable · Check Details and the game connection.");
                }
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
            supportSession = (game, directory, view["run_id"]);
            if (sessionDirectory == directory) sessionDirectory = null;
            ShowConnection("No VR session");
            if (view["state"] == "stopped" && view["cleanup_complete"] == "true")
            {
                var exit = view.GetValueOrDefault("exit_code") is { Length: > 0 } code && code != "0"
                    ? $"Game exited with code {Display(code)}." : "Game exited.";
                if (view.GetValueOrDefault("failure_kind") == "initialization" &&
                    view.GetValueOrDefault("initialization_error") is { Length: > 0 } reason)
                {
                    sessionError = Display(reason);
                    exit += " VR initialization failed. Check Details.";
                }
                else if (unconfirmedDirectory == directory) exit += " VR rendering was never confirmed.";
                if (view.GetValueOrDefault("deployment_restored") == "true") exit += " Temporary setup restored.";
                ShowSelection(exit + " You can launch again.");
            }
            else if (view["state"] == "failed")
            {
                sessionError = Display(view["last_error"]);
                ShowSelection("Session failed. Check Details or export a support bundle before retrying.");
            }
            else ShowSelection("Session ended. Review the game before launching again.");
        }

        internal void PresentCancelledVrRecovery(string directory, Dictionary<string, string> view)
        {
            if (!DesktopVrRecovery.TryGetCancelledRevision(view, out long cancelled))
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
            action = null;
            stopTarget = null;
            toggleVr.Visible = recenter.Visible = stop.Visible = false;
        }

        async Task StopSession()
        {
            if (busy || changingVr || readingSession || stopTarget is not { } command) return;
            changingVr = true;
            RefreshLaunchActions();
            try
            {
                RequireStopTarget(await ReadStatus(command.Directory, command.Target));
                if (IsDisposed || MessageBox.Show(this,
                    $"Ask {Display(Path.GetFileName(command.Target.Path))} to exit and clean up? Save your progress first. " +
                    "Use Turn off VR to keep playing without VR.", "Stop game",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                RequireStopTarget(await ReadStatus(command.Directory, command.Target));
                if (IsDisposed) return;
                var (exit, text) = await Query("stop", "--session-dir", command.Directory,
                    "--expected-run-id", command.Target.Run, "--timeout-seconds", "5");
                if (IsDisposed) return;
                var result = FlatYaml.Parse(text);
                if (Identify(result) != command.Target) throw new IOException("Stop receipt belongs to another process.");
                if (exit == 4 && result["operation_result"] == "stop_pending")
                    status.Text = "Exit requested. Close the game normally and wait for cleanup.";
                else if (exit != 0 || result["state"] != "stopped" || result["process_alive"] != "false" ||
                    result["cleanup_complete"] != "true" || result["deployment_restored"] is not ("true" or "not_applicable"))
                    throw new IOException("Exit or cleanup is unconfirmed. Check the session receipt.");
                else status.Text = "Game exited and cleanup completed.";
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

        async Task ChangeVr(string? option = null, string? value = null, string? extension = null)
        {
            bool adjustment = option != null || extension != null;
            if (busy || readingSession || changingVr || action is not { } command ||
                adjustment && (command.Resume || command.RecoverCancelled)) return;
            changingVr = true;
            RefreshLaunchActions();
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
                if (adjustment && !new SessionStatus(view).CanChange(view["last_command_revision"]))
                    throw new IOException("Session controls require active VR rendering.");
                bool enable = command.Resume || adjustment;
                var arguments = new List<string> {
                    enable ? "configure" : "disable", "--session-dir", command.Directory,
                    "--expected-run-id", command.Target.Run, "--expected-command-revision",
                    command.Revision.ToString(CultureInfo.InvariantCulture), "--timeout-seconds", "5"
                };
                if (extension != null)
                {
                    arguments[0] = "live";
                    arguments.Insert(1, extension);
                }
                else if (enable) arguments.AddRange(["--enabled", "true"]);
                if (command.Resume) arguments.AddRange(["--wait-for-render", "true"]);
                if (option != null) arguments.AddRange([option, value!]);
                var (exit, text) = await Query(arguments.ToArray());
                var result = UGEVR.Controller.FlatYaml.Parse(text);
                if (result.TryGetValue("error", out var error)) throw new IOException(error);
                if (exit != 0 || Identify(result) != command.Target ||
                    result.GetValueOrDefault("operation_result") != "acknowledged" ||
                    result.GetValueOrDefault("requested_revision") != result.GetValueOrDefault("acknowledged_revision") ||
                    !long.TryParse(result.GetValueOrDefault("requested_revision"), out var revision) || revision != command.Revision + 1 ||
                    result.GetValueOrDefault("injector_status") != "fresh" ||
                    result.GetValueOrDefault("rendering_active") != (enable ? "true" : "false") ||
                    adjustment && result.GetValueOrDefault("injector_error") is { Length: > 0 } ||
                    extension != null && (result.GetValueOrDefault("extension_operation") != extension ||
                        result.GetValueOrDefault("extension_result") != "ok"))
                    throw new IOException(result.GetValueOrDefault("extension_detail", "VR state change is unconfirmed. Check the live session status."));
                if (IsDisposed) return;
                if (extension != null) hostReceipt.Text = Display(extension + " · " + result["extension_detail"]);
                status.Text = extension != null ? "Cooperative host acknowledged the request." :
                    adjustment ? "Session change acknowledged." : command.Resume ? "VR rendering resumed." : "VR is off. The game is still running.";
            }
            catch (Exception error) when (IsLibraryError(error))
            {
                if (IsDisposed) return;
                if (extension != null) hostReceipt.Text = Display(error.Message);
                status.Text = extension == null ? Display(error.Message) : "Host request failed. Check Session controls.";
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
