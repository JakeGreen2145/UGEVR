#if WINDOWS
using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    internal sealed partial class DesktopLibrary
    {
        static ComboBox Choice(string label) => new() { AccessibleName = label,
            DropDownStyle = ComboBoxStyle.DropDownList, Margin = new(4, 8, 14, 4) };

        readonly ComboBox launchProfile = Choice("Launch profile"), turning = Choice("Turning mode"),
            movement = Choice("Movement reference");
        readonly TableLayoutPanel settings = new() { Dock = DockStyle.Top, AutoSize = true,
            ColumnCount = 2, Padding = new(20, 6, 20, 16), Visible = false };
        readonly Label comfortNote = Caption("");
        readonly Label turnStatus = Caption(""), moveStatus = Caption("");
        readonly Dictionary<string, Label> summaryValues = new();
        static readonly string[] TurnValues = ["plugin", "off", "snap", "smooth"];
        static readonly string[] MoveValues = ["plugin", "off", "body", "head", "left", "right"];
        LibraryGame? inspectedGame;
        string? inspectionBuild;
        string inspection = "", profileError = "", sessionError = "";
        ProfileResolution? profile;
        string? adapterRoute;
        bool motionSupported;
        int inspectionVersion;
        string ProfilesRoot => Path.Combine(DataRoot, "profiles");

        void BuildSettings()
        {
            spectator.DropDown += (_, _) => ReadSpectatorChoice();
            foreach (var box in new[] { launchProfile, turning, movement, spectator })
            {
                DesktopTheme.Style(box);
                // Native list navigation can leave the last highlighted item in the
                // field after Escape, even though no selection was committed.
                object? original = null;
                box.DropDown += (_, _) => original = box.SelectedItem;
                box.SelectionChangeCommitted += (_, _) => original = null;
                box.DropDownClosed += (_, _) =>
                {
                    if (original != null && box.Items.Contains(original)) box.SelectedItem = original;
                    original = null;
                };
            }
            turning.Items.AddRange(["Game default", "Off", "Snap", "Smooth"]);
            movement.Items.AddRange(["Game default", "Off", "Body", "Head", "Left controller", "Right controller"]);
            turning.SelectionChangeCommitted += (_, _) => SaveComfort(turning, "Motion.Turn", TurnValues);
            movement.SelectionChangeCommitted += (_, _) => SaveComfort(movement, "Motion.Movement", MoveValues);
            launchProfile.SelectionChangeCommitted += async (_, _) => await SelectLaunchProfile();
            SettingHelp(turning, "Snap turns rotate in steps. Smooth turns rotate continuously while you hold the stick.");
            SettingHelp(movement, "Forward follows your body, your head or the controller you point.");
            SettingHelp(spectator, "Choose which eye appears on the monitor after you restart the game.");
            comfort.ColumnStyles.Add(new(SizeType.Percent, 100));
            comfort.ColumnStyles.Add(new(SizeType.AutoSize));
            comfort.Controls.Add(new Label { Text = "Comfort", AutoSize = true, Font = SectionFont }, 0, 0);
            comfort.RowCount = 1;
            foreach (var (name, choice) in new[] { ("Turning", turning), ("Movement reference", movement),
                ("Spectator mode (restart)", spectator) })
            {
                var label = Caption(name);
                label.Anchor = AnchorStyles.Left;
                choice.Margin = new(4, 10, 4, 10);
                choice.Anchor = AnchorStyles.Right;
                comfort.Controls.Add(label, 0, comfort.RowCount++);
                if (choice == spectator)
                    comfort.Controls.Add(choice, 1, comfort.RowCount - 1);
                else
                {
                    var unavailable = choice == turning ? turnStatus : moveStatus;
                    var cell = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right,
                        Margin = Padding.Empty, WrapContents = false };
                    cell.Controls.AddRange([choice, unavailable]);
                    comfort.Controls.Add(cell, 1, comfort.RowCount - 1);
                }
            }
            comfort.CellPaint += (_, e) =>
            {
                if (e.Row is < 1 or > 3) return;
                using var pen = new Pen(DesktopTheme.Edge);
                e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Bottom - 1, e.CellBounds.Right, e.CellBounds.Bottom - 1);
            };
            comfort.Controls.Add(comfortNote, 0, comfort.RowCount++);
            comfort.SetColumnSpan(comfortNote, 2);
            settings.ColumnStyles.Add(new(SizeType.Percent, 48));
            settings.ColumnStyles.Add(new(SizeType.Percent, 52));
            foreach (var requirement in new[] { ApplyRequirement.Live, ApplyRequirement.Restart })
            {
                bool live = requirement == ApplyRequirement.Live;
                var heading = DesktopTheme.Section(live ? "Live  ·  Requires confirmation from the game" :
                    "Requires game restart", live ? DesktopTheme.Live : DesktopTheme.Restart);
                heading.Dock = DockStyle.Fill;
                settings.Controls.Add(heading, 0, settings.RowCount++);
                settings.SetColumnSpan(heading, 2);
                foreach (var (key, name, hint) in SummarySettings)
                {
                    if (ProfileModel.Settings[key].Apply != requirement) continue;
                    var label = new SettingLabel { AutoSize = true, Text = name, Margin = new(4, 8, 10, 4) };
                    var value = Caption("");
                    summaryValues.Add(key, value);
                    SettingHelp(label, hint);
                    SettingHelp(value, hint);
                    label.TabStop = true;
                    settings.Controls.Add(label, 0, settings.RowCount++);
                    settings.Controls.Add(value, 1, settings.RowCount - 1);
                }
            }
        }

        static readonly (string Key, string Name, string Hint)[] SummarySettings =
        [
            ("Tracking.UnitsPerMeter", "World scale", "Changes how large the world feels relative to your body."),
            ("Tracking.CameraSlot", "Camera preset", "Switch between camera positions already loaded for this game."),
            ("Tracking.RetainGamePitchAndRoll", "Follow game tilt", "Let the game tilt your view up, down or sideways."),
            ("Rendering.PerformancePreset", "Performance preset", "Coordinates dynamic resolution, foveated shading, shadow reuse and quality caps."),
            ("Rendering.RenderScale", "Render scale", "Higher eye resolution needs more GPU time."),
            ("Rendering.EyeNearClipLimitMeters", "Near clip", "Objects closer than this distance disappear from view."),
            ("Tracking.CameraPreset1", "Stored camera position 1", "Horizontal, vertical and depth offset in millimeters."),
            ("Tracking.CameraPreset2", "Stored camera position 2", "Editing this position takes effect after restarting the game."),
            ("Tracking.CameraPreset3", "Stored camera position 3", "Editing this position takes effect after restarting the game."),
            ("Motion.Turn", "Turning", "Choose stepped or continuous rotation for motion controls."),
            ("Motion.Movement", "Movement reference", "Choose which direction counts as forward when moving.")
        ];

        sealed class SettingLabel : Label
        {
            internal SettingLabel() => SetStyle(ControlStyles.Selectable, true);

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (Focused) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, ForeColor, BackColor);
            }

            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        }

        void SettingHelp(Control control, string hint)
        {
            control.AccessibleDescription = hint + (control == spectator ? " Requires restarting the game." : "");
            help.SetToolTip(control, hint);
            if (control is ComboBox box)
            {
                box.DropDown += (_, _) => help.Hide(box);
                return;
            }
            control.Enter += (_, _) => help.Show(hint, control, 0, control.Height, 4000);
            control.Leave += (_, _) => help.Hide(control);
        }

        async Task InspectSelection()
        {
            if (selected is not { } game) return;
            int version = ++inspectionVersion;
            inspectedGame = game;
            try
            {
                var (exit, text) = await Query("inspect", "--game-exe", game.Executable, "--format", "json");
                if (IsDisposed || version != inspectionVersion || selected != game) return;
                using var document = JsonDocument.Parse(text);
                var report = document.RootElement;
                if (exit != 0 || report.GetProperty("schema_version").GetInt32() != 1 ||
                    report.GetProperty("command").GetString() != "inspect")
                    throw new IOException("Inspection failed. Check the executable and file permissions.");
                PresentInspection(report);
            }
            catch (Exception error) when (IsLibraryError(error))
            {
                if (IsDisposed || version != inspectionVersion || selected != game) return;
                inspection = Display(error.Message);
                SetReadiness("Needs attention", "Check the game path and file permissions.");
            }
        }

        internal void PresentInspection(JsonElement report)
        {
            var adapter = AdapterLaunch.FromReport(report);
            adapterRoute = adapter.Route;
            inspection = $"Adapter route: {adapter.Route}\r\n{adapter.NextStep}\r\nInputs: {adapter.InputsSha256}";
            inspectionBuild = null;
            if (report.GetProperty("evidence_complete").GetBoolean() &&
                report.GetProperty("selected_executable").TryGetProperty("sha256", out var hash) &&
                hash.GetString() is { } build && ProfileStore.ValidHash(build))
                inspectionBuild = build;
            motionSupported = inspectionBuild != null && adapter.Pin != null && adapter.Route == AdapterLaunch.MonoCandidate;
            string reason = adapter.Route switch
            {
                "architecture_unsupported" => "Mono requires a 64-bit Windows game. IL2CPP supports both 32-bit and 64-bit games.",
                "architecture_conflict" => "Verify the game installation. The player and runtime DLLs must match in architecture.",
                "loader_conflict" or "backend_conflict" => "Conflicting game files found. Verify the game installation.",
                "mono_wrapper_gap" or "il2cpp_host_unavailable" => "This build lacks the VR support UGEVR needs.",
                "unknown" or "managed_launcher" or null => "Select the game itself instead of a launcher.",
                _ => "Verify this game's files and check that UGEVR can read them."
            };
            SetReadiness(adapter.Pin == null ? "Needs attention" : "Ready for review",
                adapter.Pin == null ? reason : "Runtime support is checked at launch.");
        }

        void SetReadiness(string state, string reason)
        {
            if (banner.Tile is not { } tile) return;
            tile.State = state;
            tile.FitText();
            tile.AccessibleDescription = reason;
            BindProfile();
            RefreshLaunchActions();
        }

        void UpdateDetails()
        {
            if (selected == null) return;
            var lines = new[] { Display(selected.Executable), selected.GameId, inspection, profileError,
                firstPreflightRefusals.GetValueOrDefault(selected), sessionError, supportSession?.Directory };
            var text = string.Join(Environment.NewLine, lines.Where(line => !string.IsNullOrEmpty(line)).Distinct());
            if (details.Text != text) details.Text = text;
            expand.Text = details.Visible ? "Hide Details" : "Details";
        }

        void BindProfile()
        {
            activeLaunchChoice = null;
            launchProfile.Items.Clear();
            profile = null;
            turning.SelectedIndex = movement.SelectedIndex = -1;
            if (selected is not { } game) return;
            try
            {
                var store = new ProfileStore(ProfilesRoot, game.GameId);
                profile = store.Resolve(null, inspectionBuild);
                profileError = "";
                turning.SelectedIndex = Array.IndexOf(TurnValues, profile.Values["Motion.Turn"].Value);
                movement.SelectedIndex = Array.IndexOf(MoveValues, profile.Values["Motion.Movement"].Value);
                LoadChoices(store, profile);
                activeLaunchChoice = (LaunchChoice)launchProfile.SelectedItem!;
                launchProfile.Items.Add("Edit profile…");
            }
            catch (Exception error) when (IsLibraryError(error))
            {
                profile = null;
                profileError = Display(error.Message);
                launchProfile.Items.Clear();
                launchProfile.Items.Add("Profile unavailable");
                launchProfile.SelectedIndex = launchProfile.Items.Count - 1;
            }
            UpdateSummary();
            UpdateDetails();
        }

        void UpdateSummary()
        {
            bool running = observedSession?.Game == selected;
            bool available = motionSupported && profile != null && !running;
            turning.Visible = movement.Visible = available;
            turnStatus.Visible = moveStatus.Visible = !available;
            if (!available)
            {
                string message = running ? "Game running" : profile == null ? "Profile unavailable" :
                    inspection.Length == 0 ? "Checking game…" : "Game controls input";
                turnStatus.Text = moveStatus.Text = message;
            }
            comfortNote.Text = running ? "Close the game before changing launch options." :
                profile == null ? "Check Details to resolve the profile problem." :
                motionSupported ? "Saved for next launch. Movement requires compatible game input." :
                inspection.Length == 0 ? "Checking whether this game supports motion controls…" :
                "Turning and movement are unavailable for this build. See Details for the inspection result.";
            foreach (var (key, value) in summaryValues)
            {
                string? saved = profile?.Values[key].Value;
                string? current = CurrentValue(key);
                value.Text = saved == null ? "Unavailable" : "Saved for next launch  ·  " + Friendly(saved) +
                    (current == null ? "" : Environment.NewLine + "Current session  ·  " + Friendly(current));
            }
        }

        static string Friendly(string value) => value switch
        {
            "plugin" => "Game default", "true" => "On", "false" => "Off", _ => Display(value)
        };

        string? CurrentValue(string key)
        {
            if (trackingView is not { } view || selected == null || view.GetValueOrDefault("profile_game_id") != selected.GameId ||
                !string.Equals(view.GetValueOrDefault("executable"), selected.Executable, StringComparison.OrdinalIgnoreCase) ||
                !new SessionStatus(view).CanChange(view.GetValueOrDefault("last_command_revision", ""))) return null;
            if (!long.TryParse(view.GetValueOrDefault("injector_sample_utc_ticks"), out long ticks) ||
                DateTime.UtcNow.Ticks - ticks is < 0 or > 10 * TimeSpan.TicksPerSecond) return null;
            if (key == "Tracking.CameraSlot") return view.GetValueOrDefault("camera_offset")?.Split(':')[0];
            return view.GetValueOrDefault("live_" + key.Replace('.', '_'));
        }

        void SaveComfort(ComboBox box, string key, string[] values)
        {
            if (selected is not { } game || profile == null || !box.Enabled || box.SelectedIndex < 0) return;
            try
            {
                var store = new ProfileStore(ProfilesRoot, game.GameId);
                string next = values[box.SelectedIndex];
                if (!DesktopLaunchReview.Matches(profile, store.Resolve(null, inspectionBuild)))
                    throw new IOException("The profile changed. Review the updated settings.");
                store.Edit("personal", profile.PersonalRevision, key, next, reset: false);
                status.Text = $"{box.AccessibleName} saved for next launch.";
                ReadSpectatorChoice();
            }
            catch (Exception error) when (IsLibraryError(error)) { ShowError(error); }
            BindProfile();
            RefreshLaunchActions();
        }
    }
}
#endif
