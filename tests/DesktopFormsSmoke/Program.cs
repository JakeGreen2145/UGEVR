using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using UGEVR.Controller;
using UGEVR.Frontend;
using Frontend = UGEVR.Frontend.Program;

static class DesktopFormsSmoke
{
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    static extern nint SendMessage(nint window, uint message, nint key, nint flags);

    [DllImport("user32.dll")]
    static extern uint GetGuiResources(nint process, uint kind);

    [STAThread]
    static int Main(string[] args)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var anchor = new Form { Text = "Desktop UI smoke", ClientSize = new(220, 100) };
        using var process = Process.GetCurrentProcess();
        var root = Directory.CreateTempSubdirectory("ugevr-winforms-smoke-");
        Exception? failure = null;
        anchor.Shown += async (_, _) =>
        {
            try
            {
                string steam = Path.Combine(root.FullName, "Steam");
                string exe = StageSteam(steam);
                Environment.SetEnvironmentVariable("UGEVR_STEAM_ROOT", steam);
                var preferences = Path.Combine(root.FullName, "preferences");
                Directory.CreateDirectory(preferences);
                Environment.SetEnvironmentVariable("UGEVR_FRONTEND_HOME", preferences);
                if (args is [] or ["--library-only"])
                {
                    await ExerciseStoreDiscovery(Path.Combine(root.FullName, "stores"), exe);
                    await ExerciseLibraryReturn(Path.Combine(root.FullName, "return"));
                    if (args.Length > 0) return;
                }
                if (args is ["--cancelled-vr-only"])
                {
                    ExerciseCancelledVrRecovery(root.FullName);
                    return;
                }
                if (args is ["--desktop-text-only"])
                {
                    await ExerciseDesktopText(root.FullName, preferences);
                    return;
                }
                if (args is ["--quick-settings-only"])
                {
                    ExerciseMenuConsent(root.FullName);
                    return;
                }
                if (args is ["--profile-edit-only"])
                {
                    ExerciseSelectedProfile(Path.Combine(root.FullName, "selected-profile"));
                    return;
                }
                await ExerciseLaunchChoices(Path.Combine(root.FullName, "launch-choices"));
                if (args is ["--launch-choices-only"]) return;
                await ExerciseDeploymentRecovery(root.FullName, exe);
                await Exercise(root.FullName, exe);
                await ExercisePreflightRetry(Path.Combine(root.FullName, "retry"), exe);
                ExercisePlanTheme(anchor);
                uint gdi = GetGuiResources(process.Handle, 0);
                uint user = GetGuiResources(process.Handle, 1);
                Check(gdi > 0 && user > 0, "GUI resource counters are available");
                for (int repeat = 0; repeat < 3; repeat++)
                {
                    await Exercise(root.FullName, exe);
                    ExercisePlanTheme(anchor);
                }
                uint gdiAfterFirstBatch = GetGuiResources(process.Handle, 0);
                uint userAfterFirstBatch = GetGuiResources(process.Handle, 1);
                Console.WriteLine($"Resources GDI {gdi} to {gdiAfterFirstBatch}, USER {user} to {userAfterFirstBatch}");
                Check(gdiAfterFirstBatch <= gdi, "GDI handle count grew after form disposal");
                Check(userAfterFirstBatch <= user, "USER handle count grew per cycle after form disposal");
                for (int repeat = 0; repeat < 3; repeat++)
                {
                    await Exercise(root.FullName, exe);
                    ExercisePlanTheme(anchor);
                }
                Console.WriteLine($"Final GDI {GetGuiResources(process.Handle, 0)}, USER {GetGuiResources(process.Handle, 1)}");
                Check(GetGuiResources(process.Handle, 0) <= gdi, "GDI handle count grew after repeated form disposal");
                Check(GetGuiResources(process.Handle, 1) <= user, "USER handle count grew after form disposal");
                Console.WriteLine("PASS no GDI or USER handle growth after six repeated launcher, review and saved-plan cycles");
                ExerciseSelectedProfile(Path.Combine(root.FullName, "selected-profile"));
                ExerciseMenuConsent(root.FullName);
                await ExerciseDesktopText(Path.Combine(root.FullName, "text-size"), preferences);
                ExerciseCancelledVrRecovery(Path.Combine(root.FullName, "cancelled-vr"));
                await ExerciseAgentStudio(anchor, root.FullName);
            }
            catch (Exception error) { failure = error; }
            finally { anchor.Close(); }
        };
        try { Application.Run(anchor); }
        finally { root.Delete(recursive: true); }
        if (failure != null) { Console.Error.WriteLine(failure); return 1; }
        Console.WriteLine(args is ["--profile-edit-only"]
            ? "PASS desktop profile edit identity, switching, and saved-state explanations"
            : "PASS WinForms STA layout, keyboard launch and focus restoration, help, artwork and disposal");
        return 0;
    }

    static async Task ExerciseStoreDiscovery(string root, string exe)
    {
        var steam = Channel.CreateUnbounded<SteamUnityGame>();
        string manifests = Directory.CreateDirectory(Path.Combine(root, "Epic")).FullName;
        File.WriteAllText(Path.Combine(manifests, "fixture.item"), System.Text.Json.JsonSerializer.Serialize(new
        {
            AppName = "fixture", DisplayName = "Epic fixture",
            InstallLocation = Path.GetDirectoryName(exe), LaunchExecutable = Path.GetFileName(exe)
        }));
        var previous = Environment.GetEnvironmentVariable("UGEVR_EPIC_MANIFESTS");
        Environment.SetEnvironmentVariable("UGEVR_EPIC_MANIFESTS", manifests);
        try
        {
            string gog = Path.Combine(Path.GetDirectoryName(exe)!, "..", "Missing");
            using var form = new Frontend.DesktopLibrary(root, (_, _, _) => throw new InvalidOperationException(),
                _ => steam.Reader, StoreGameDiscovery.DiscoverEpic,
                () => StoreGameDiscovery.DiscoverGog([new(Path.GetFullPath(gog), "123", "GOG fixture")]),
                () => [new("assigned:" + Guid.NewGuid(), "Xbox fixture", Path.Combine(root, "Xbox.exe"), "Xbox")]);
            form.Show();
            IEnumerable<DesktopGameTile> Tiles() => Descendants(form).OfType<DesktopGameTile>();
            await Until(() => Tiles().Any(t => t.Store == "Epic") && Tiles().Any(t => t.Store == "GOG") &&
                Tiles().Any(t => t.Store == "Xbox"), "other stores while Steam is pending with a custom root");
            var tile = Tiles().Single(t => t.Store == "Epic");
            Check(tile.Visible, "Epic is selectable before Steam finishes");
            steam.Writer.TryWrite(new SteamUnityGame(100, "Steam fixture", exe, root));
            steam.Writer.Complete();
            await Until(() => tile.Store == "Steam", "late Steam match takes precedence");
            Check(Tiles().Count() == 3 && tile.Text == "Steam fixture", "one tile per executable");
            tile.PerformClick();
            var library = new DesktopLibraryStore(Path.Combine(root, "Frontend", "library.json"));
            Check(library.Read().Games.Single() is { GameId: "steam:100", Store: null },
                "selection uses the winning identity without a stale Epic label");
            Console.WriteLine("PASS independent storefront scans, custom Steam root and late Steam precedence");
        }
        finally
        {
            steam.Writer.TryComplete();
            Environment.SetEnvironmentVariable("UGEVR_EPIC_MANIFESTS", previous);
        }
    }

    static async Task ExerciseLibraryReturn(string root)
    {
        var library = new DesktopLibraryStore(Path.Combine(root, "Frontend", "library.json"));
        for (int i = 0; i < 30; i++)
            library.Select(Path.Combine(root, $"Puzzle {i}.exe"), true);
        using var form = new Frontend.DesktopLibrary(root);
        form.Show();
        await Until(() => Descendants(form).OfType<DesktopGameTile>().Any(t => t.Text == "Artwork"), "Steam discovery");
        var search = Descendants(form).OfType<TextBox>().Single(box => box.AccessibleName == "Search games");
        search.Text = "puz";
        Click(form, "Manual");
        var tile = Descendants(form).OfType<DesktopGameTile>().Single(t => t.Text == "Puzzle 13");
        var grid = (FlowLayoutPanel)tile.Parent!;
        grid.AutoScrollPosition = new Point(0, tile.Top - 35);
        int scroll = grid.AutoScrollPosition.Y;
        Check(scroll < 0 && tile.Focus(), "library scroll fixture has a visible game below the first row");
        tile.PerformClick();
        var picker = Descendants(form).OfType<ComboBox>().Single(box => box.AccessibleName == "Launch profile");
        Check(picker.Enabled && picker.Items.Count == 2 && picker.Items[1] is "Edit profile…",
            "a single launch profile has an actionable editor entry");
        picker.DroppedDown = true;
        Check(picker.DroppedDown, "single-profile picker opens");
        picker.SelectedIndex = 1;
        SendMessage(picker.Handle, 0x0100, (nint)Keys.Escape, 1);
        Check(!picker.DroppedDown && picker.SelectedIndex == 0, "Escape restores the saved launch profile");
        Click(form, "Profiles");
        Click(form, "← Back to library");
        await Task.Yield();
        Check(tile.Focused && grid.AutoScrollPosition.Y == scroll && search.Text == "puz" &&
            Descendants(form).OfType<Button>().Single(b => b.Text == "Manual").AccessibleDescription == "Selected filter",
            "Back restores the same scroll offset, focused game, filter and search from Profiles");
        Click(form, "Play");
        Click(form, "← Back to library");
        Check(grid.AutoScrollPosition.Y == scroll && tile.Focused, "Back from Play restores the scrolled library");
        Console.WriteLine("PASS scrolled library return from Play and Profiles");
    }

    static async Task ExerciseAgentStudio(Form owner, string root)
    {
        var directory = Path.Combine(root, "studio-fixture");
        var context = Directory.CreateDirectory(Path.Combine(directory, "agent-context")).FullName;
        var chat = Directory.CreateDirectory(Path.Combine(directory, "agent-chat")).FullName;
        File.WriteAllText(Path.Combine(context, "context.json"), """{"selected_object":{"name":"Lantern","selector":{"scene":"Fixture"}}}""");
        var now = DateTimeOffset.UtcNow;
        File.WriteAllText(Path.Combine(chat, "outbox.jsonl"), System.Text.Json.JsonSerializer.Serialize(new
            { id = "fixture", timestamp_utc = now, role = "agent", text = "Lamp found", status = "complete" }) + "\n");
        var files = new AgentSessionFiles(directory);
        using var studio = new DesktopAgentStudio(() => new(directory, "run", Path.Combine(root, "profiles"), "steam:731"));
        studio.Show(owner);
        await Until(() => Descendants(studio).OfType<TextBox>().Any(box => box.AccessibleName == "Agent transcript" &&
            box.Text.Contains("Lamp found")), "Agent Studio transcript");
        var boxes = Descendants(studio).OfType<TextBox>().ToArray();
        Check(boxes.Single(box => box.AccessibleName == "Selected object").Text.Contains("Lantern"),
            "Agent Studio shows the selected object");
        boxes.Single(box => box.AccessibleName == "Message to agent").Text = "Move the lantern";
        Descendants(studio).OfType<CheckBox>().Single(box => box.Text == "Include eye view").Checked = true;
        Descendants(studio).OfType<Button>().Single(button => button.Text == "Send").PerformClick();
        var row = files.RecentChat(true).Single();
        Check(row.GetProperty("text").GetString() == "Move the lantern" && row.GetProperty("include_eyes").GetBoolean() &&
            row.GetProperty("selected_selector").GetProperty("scene").GetString() == "Fixture",
            "Agent Studio sends desktop chat with an eye request and current selection");
        studio.Close();
    }

    static async Task ExerciseLaunchChoices(string root)
    {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, "Player.exe");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "UGEVR.Controller.exe"), path);
        string build = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        var library = new DesktopLibraryStore(Path.Combine(root, "Frontend", "library.json"));
        string xboxId = "assigned:" + Guid.NewGuid().ToString("D");
        var game = library.Select(path, true, xboxId, Frontend.DesktopLibrary.SavedStore("Xbox"));
        Check(library.Read().Games.Single().GameId == xboxId, "Xbox selection preserves the readable library and profile ID");
        var profiles = Path.Combine(root, "profiles");
        var store = new ProfileStore(profiles, game.GameId);
        string alternate = Guid.NewGuid().ToString("D");
        void Install(string folder, string id, string scale)
        {
            string shared = Path.Combine(new ProfileStore(folder, game.GameId).GameDirectory, "shared");
            Directory.CreateDirectory(shared);
            FlatYaml.Write(Path.Combine(shared, "profile.yaml"), new()
            {
                ["schema_version"] = "1", ["game_id"] = game.GameId, ["profile_id"] = id, ["build_sha256"] = build
            });
            File.WriteAllText(Path.Combine(shared, "config.txt"), $"[Tracking]\nUnitsPerMeter={scale}\n");
        }
        Install(profiles, Guid.NewGuid().ToString("D"), "1");
        string source = Path.Combine(root, "source");
        Install(source, alternate, "2");
        var folder = Directory.CreateDirectory(Path.Combine(store.GameDirectory, "shared-alternates"));
        var command = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { Path.Combine(AppContext.BaseDirectory, "UGEVR.Controller.dll"), "profile", "export",
            "--game-id", game.GameId, "--storage-root", source, "--build-sha256", build,
            "--archive", Path.Combine(folder.FullName, alternate + ".zip") })
            command.ArgumentList.Add(argument);
        using var child = Process.Start(command)!;
        await child.WaitForExitAsync();
        Check(child.ExitCode == 0, "controller exports a compatible settings package");

        static void Choose(ComboBox box, int index)
        {
            box.SelectedIndex = index;
            typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(box, [EventArgs.Empty]);
        }
        using (var form = new Frontend.DesktopLibrary(root))
        {
            form.Show();
            Click(form, "Play");
            var controls = Descendants(form).ToArray();
            ComboBox Choice(string name) => controls.OfType<ComboBox>().Single(box => box.AccessibleName == name);
            var picker = Choice("Launch profile");
            var turn = Choice("Turning mode");
            var move = Choice("Movement reference");
            var help = (ToolTip)form.GetType().GetField("help", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
            Check(help.GetToolTip(picker) == "" && help.GetToolTip(turn)!.Length > 0 && help.GetToolTip(move)!.Length > 0,
                "only the individual comfort settings have help");
            await Until(() => controls.OfType<Label>().Any(c => c.Text.Contains("Needs attention")), "unsupported route");
            Check(!turn.Enabled && !move.Enabled && !turn.Visible && !move.Visible &&
                controls.OfType<Label>().Count(label => label.Visible && label.Text == "Game controls input") == 2,
                "unsupported routes show why the game controls input instead of inert dropdowns");
            using var supported = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new
            {
                evidence_complete = true, selected_executable = new { sha256 = build },
                engine_adapter = new { player_architecture = "x64", route = "mono_candidate", inputs_sha256 = build, next_step = "Check startup" },
                loader = new { product = new { state = "absent" } }
            }));
            form.PresentInspection(supported.RootElement);
            foreach (var box in new[] { turn, move, Choice("Spectator mode"), picker })
            {
                Check(box.Visible && box.Enabled, $"{box.AccessibleName} is available on the motion route");
                box.DroppedDown = true;
                Check(box.DroppedDown, $"{box.AccessibleName} opens");
                box.DroppedDown = false;
            }
            Choose(turn, turn.Items.IndexOf("Snap"));
            Choose(move, move.Items.IndexOf("Left controller"));
            var saved = store.Resolve(null, build);
            Check(saved.Values["Motion.Turn"].Value == "snap" && saved.Values["Motion.Movement"].Value == "left",
                "comfort saves real controller settings");
            Check(picker.Enabled && picker.Items.Count == 3, "alternate launch profile and editor available");
            foreach (bool accept in new[] { false, true })
            {
                bool reviewed = false;
                using var timer = new System.Windows.Forms.Timer { Interval = 25 };
                timer.Tick += (_, _) =>
                {
                    var dialog = Application.OpenForms.Cast<Form>().SingleOrDefault(window => window.Owner == form);
                    if (dialog == null) return;
                    reviewed = Descendants(dialog).OfType<TextBox>().Any(box => box.Text.Contains(alternate) &&
                        box.Text.Contains("UnitsPerMeter=2"));
                    dialog.DialogResult = reviewed && accept ? DialogResult.OK : DialogResult.Cancel;
                };
                timer.Start();
                Choose(picker, 1);
                await Until(() => picker.Enabled, "reviewed profile choice");
                Check(reviewed && picker.SelectedIndex == (accept ? 1 : 0), "profile change requires a complete review");
            }
        }
        using var reopened = new Frontend.DesktopLibrary(root);
        reopened.Show();
        Click(reopened, "Profiles");
        var selection = Descendants(reopened).OfType<ComboBox>().Single(c => c.AccessibleName == "Launch profile");
        var restored = store.Resolve(null, build);
        Check(selection.SelectedIndex == 1 && restored.Metadata["shared_alternate"] == alternate &&
            restored.Values["Tracking.UnitsPerMeter"].Value == "2" && restored.Values["Motion.Turn"].Value == "snap",
            "reopening restores the selected alternate with personal settings");
        using var plan = new DesktopSavedPlan();
        await plan.ApplyConfirmed(() => Task.FromException<string?>(new KeyNotFoundException("executable")), true);
        Check(plan.Text.Contains("unconfirmed") && !plan.Text.Contains("acknowledged"), "missing identity cannot confirm live apply");
        await plan.ApplyConfirmed(() => Task.FromResult<string?>(null), false);
        Check(plan.Text.Contains("unconfirmed"), "a pending command cannot confirm live apply");
        await plan.ApplyConfirmed(() => Task.FromResult<string?>("3"), true);
        Check(plan.Text.Contains("revision 3") && plan.Text.Contains("remain saved for next launch"),
            "a live acknowledgment leaves independent restart changes pending");
        Console.WriteLine("PASS pre-launch comfort, controller review, cancellation, profile persistence and live receipt handling");
    }

    static void ExercisePlanTheme(Form owner)
    {
        Exception? failure = null;
        owner.BeginInvoke(() =>
        {
            var prompt = Application.OpenForms.Cast<Form>().Single(form => form.Owner == owner);
            try
            {
                CheckLayout(prompt);
                var buttons = Descendants(prompt).OfType<Button>().ToArray();
                var cancel = buttons.Single(button => button.Text == "Cancel");
                var apply = buttons.Single(button => button.Text == "Apply live");
                Check(cancel.Focused && prompt.SelectNextControl(cancel, true, true, true, false) && apply.Focused,
                    "saved-plan confirmation opens on Cancel and tabs to Apply live");
                if (!SystemInformation.HighContrast)
                    Check(apply.BackColor == Color.FromArgb(255, 145, 85), "Apply live uses the orange primary accent");
            }
            catch (Exception error) { failure = error; }
            finally { prompt.DialogResult = DialogResult.Cancel; }
        });
        Check(!DesktopSavedPlan.Confirm(owner, "Sample.exe", "Game units per meter: 1 → 2"), "saved plan was cancelled");
        if (failure != null) throw failure;
    }

    static void ExerciseCancelledVrRecovery(string root)
    {
        using var form = new Frontend.DesktopLibrary(root,
            (_, _, _) => throw new InvalidOperationException("VR recovery fixture must never launch."));
        form.Show();
        string directory = Path.Combine(root, "synthetic-session");
        var view = new Dictionary<string, string> {
            ["run_id"] = Guid.NewGuid().ToString("D"), ["executable"] = Path.Combine(root, "Synthetic.exe"),
            ["process_id"] = "42", ["process_start_utc_ticks"] = "1",
            ["state"] = "active", ["owned_process"] = "true", ["process_identity"] = "matched",
            ["injector_status"] = "fresh", ["engine_ready"] = "true", ["runtime_ready"] = "true", ["rendering_requested"] = "true",
            ["last_command_revision"] = "4", ["acknowledged_revision"] = "3", ["cancelled_revision"] = "4"
        };
        foreach (var (key, replacement) in new[] {
            ("engine_ready", "false"), ("cancelled_revision", ""), ("last_command_revision", "5"), ("acknowledged_revision", "4"),
            ("injector_status", "stale"), ("process_identity", "creation_time_mismatch"), ("rendering_requested", "false")
        })
        {
            string original = view[key];
            view[key] = replacement;
            form.PresentCancelledVrRecovery(directory, view);
            Check(!Descendants(form).OfType<Button>().Any(button => button.Text == "Turn VR off to recover"),
                "there is no recovery action for " + key + "=" + replacement);
            view[key] = original;
        }
        form.PresentCancelledVrRecovery(directory, view);
        var action = Descendants(form).OfType<Button>().Single(button => button.Text == "Turn VR off to recover");
        Check(action.Visible && action.Enabled && action.TabStop &&
              DesktopVrRecovery.TryGetCancelledRevision(view, out var exact) && exact == 4,
            "exact cancelled command offers a keyboard-accessible recovery action");
        Console.WriteLine("PASS desktop cancelled VR recovery eligibility and presentation");
    }

    static async Task ExerciseDesktopText(string root, string preferences)
    {
        string config = Path.Combine(preferences, "desktop-text.yaml");
        string console = Path.Combine(preferences, "preferences.yaml");
        const string consoleOptions = "schema_version: 1\nspacing: spacious\nlabels: expanded\n";
        File.WriteAllText(console, consoleOptions);
        File.WriteAllText(config, "schema_version: 1\ntext_size: unreasonable\n");
        var library = new DesktopLibraryStore(Path.Combine(root, "Frontend", "library.json"));
        var game = library.Select(Path.Combine(root, "Long Name Synthetic Firewatch.exe"), true);
        const string build = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var profilesRoot = Path.Combine(root, "profiles");
        var saved = DesktopLaunchReview.Resolve(profilesRoot, game, build);
        static Task<int> NeverLaunch(string[] args, bool retry, ApproveDesktopLaunch? approve) =>
            throw new InvalidOperationException("Text preference exercise must never launch");

        using (var form = new Frontend.DesktopLibrary(root, NeverLaunch))
        {
            form.Show();
            Check(form.Font.SizeInPoints == Control.DefaultFont.SizeInPoints, "invalid text preference uses default font");
            var larger = Descendants(form).OfType<Button>().Single(button => button.Text == "&Larger text");
            larger.PerformClick();
            Check(form.Font.SizeInPoints > Control.DefaultFont.SizeInPoints && DisplayPreferences.LoadLargerDesktopText(),
                "desktop can select and persist larger text");
        }

        using (var reopened = new Frontend.DesktopLibrary(root, NeverLaunch))
        {
            reopened.Size = reopened.MinimumSize;
            reopened.Show();
            Check(reopened.Font.SizeInPoints > Control.DefaultFont.SizeInPoints, "larger text survives reopening");
            CheckLayout(reopened);
            Click(reopened, "Play");
            CheckLayout(reopened);
            foreach (var button in reopened.Controls.OfType<FlowLayoutPanel>().SelectMany(panel => panel.Controls.OfType<Button>()))
                if (button.Visible) Check(button.Parent!.ClientRectangle.Contains(button.Bounds),
                    $"header action {button.Text} remains fully visible ({button.Bounds} in {button.Parent.ClientRectangle})");
            var export = Descendants(reopened).OfType<Button>().Single(button => button.Text == "Export support bundle");
            var spectator = Descendants(reopened).OfType<ComboBox>().Single(box => box.AccessibleName == "Spectator mode");
            Check(spectator.Visible && !export.Enabled && !export.Visible &&
                spectator.Parent!.ClientRectangle.Contains(spectator.Bounds), $"spectator {spectator.Bounds} fits in {spectator.Parent!.ClientRectangle} and export requires a session");
            Check(spectator.Enabled && spectator.AccessibleDescription!.Contains("restarting"),
                "spectator control discloses restart");
            spectator.SelectedItem = "Right flipped";
            typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(spectator, [EventArgs.Empty]);
            var stored = new ProfileStore(profilesRoot, game.GameId).PreviewEdit("personal", "Rendering.Spectator", null);
            Check(stored.Previous == "right-flipped", "desktop spectator saves the profile's startup value");

            using (var review = new DesktopLaunchDialog(game.Executable, saved, ["Synthetic adapter review"], FirewatchOffer(), reopened.Font, deploy: true))
            {
                review.Size = review.MinimumSize;
                review.Show(reopened);
                CheckLayout(review);
                Check(Descendants(review).OfType<Label>().Any(label => label.Text.Contains("Temporary setup")) &&
                    Descendants(review).OfType<Button>().Any(button => button.Text == "Set up and launch in VR"),
                    "temporary setup is visible before confirming launch");
                var rows = Descendants(review).OfType<TextBox>().Where(row => row.AccessibleName != null);
                foreach (var row in rows)
                {
                    int needed = TextRenderer.MeasureText(row.Text, row.Font, new Size(row.Width - 10, int.MaxValue),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                    Check(row.Font.SizeInPoints == reopened.Font.SizeInPoints && row.Height >= needed &&
                        row.Right <= row.Parent!.ClientSize.Width, "larger launch settings fit without horizontal clipping");
                }
                Check(Descendants(review).OfType<CheckBox>().Single().Font.SizeInPoints == reopened.Font.SizeInPoints,
                    "launch consent inherits the larger font");
                var headings = Descendants(review).OfType<Label>().ToArray();
                var live = headings.Single(label => label.Text == "Live (applies immediately)");
                var restart = headings.Single(label => label.Text == "Requires game restart");
                Check(live.Font.SizeInPoints == reopened.Font.SizeInPoints && restart.Top > live.Bottom,
                    "live and restart settings are grouped with larger text");
                if (!SystemInformation.HighContrast)
                    Check(live.BackColor != restart.BackColor, "live and restart headers have distinct surfaces");
            }

            using (var profiles = new Frontend.DesktopProfiles(game, build, profilesRoot, reopened.Font))
            {
                profiles.Size = profiles.MinimumSize;
                profiles.Show(reopened);
                await Until(() => Descendants(profiles).OfType<TextBox>()
                    .Any(box => box.Text.Contains("Personal revision:", StringComparison.Ordinal)), "larger profiles binding");
                CheckLayout(profiles);
                foreach (var control in profiles.Controls.OfType<FlowLayoutPanel>().SelectMany(panel => panel.Controls.Cast<Control>()))
                    Check(control.Font.SizeInPoints == reopened.Font.SizeInPoints &&
                        control.Parent!.ClientRectangle.Contains(control.Bounds), "profile actions and rollback input fit");
            }

            ExerciseSelectedProfile(Path.Combine(root, "larger-profile-editor"));
            var reset = Descendants(reopened).OfType<Button>().Single(button => button.Text == "&Reset text size");
            reopened.Activate();
            Check(reset.TabStop && reset.Focus() && reset.Focused, "reset is keyboard reachable");
            SendMessage(reset.Handle, 0x0100, (nint)Keys.Space, 1);
            SendMessage(reset.Handle, 0x0101, (nint)Keys.Space, unchecked((nint)0xC0000001));
            Check(!DisplayPreferences.LoadLargerDesktopText() && reopened.Font.SizeInPoints == Control.DefaultFont.SizeInPoints,
                "keyboard reset applies and persists the default");
        }
        File.WriteAllText(config, "malformed preferences");
        using (var recovery = new Frontend.DesktopLibrary(root, NeverLaunch))
        {
            recovery.Show();
            Check(recovery.Font.SizeInPoints == Control.DefaultFont.SizeInPoints, "malformed preferences fall back to default");
            Click(recovery, "&Larger text");
            Click(recovery, "&Reset text size");
            Check(File.ReadAllText(config).Contains("default", StringComparison.Ordinal) &&
                  File.ReadAllText(console) == consoleOptions, "reset repairs the text choice and preserves console preferences");
        }
        Console.WriteLine("PASS desktop text scaling, persistence, dialog layout, and keyboard recovery");
    }

    static async Task ExerciseDeploymentRecovery(string root, string executable)
    {
        var data = Path.Combine(root, "recovery");
        var sessions = Path.Combine(data, "sessions");
        var directory = Directory.CreateDirectory(Path.Combine(sessions, Guid.NewGuid().ToString())).FullName;
        var game = new LibraryGame(executable, "steam:100");
        var session = Path.Combine(directory, "session.yaml");
        var saved = new Dictionary<string, string>
        {
            ["schema_version"] = "1", ["run_id"] = Guid.NewGuid().ToString(), ["state"] = "active",
            ["owned_process"] = "true", ["last_error"] = "",
            ["executable"] = executable, ["profile_game_id"] = game.GameId, ["cleanup_complete"] = "true",
            ["prepared_mode"] = "false", ["deployment_restored"] = "false"
        };
        FlatYaml.Write(session, saved);
        async Task<bool> NeedsRecovery(LibraryGame selected)
        {
            await foreach (var item in DesktopSessionDiscovery.Find(sessions, selected, () => false))
                if (item.Directory == directory) return true;
            return false;
        }
        var receipt = Path.Combine(directory, "deployment-receipt.yaml");
        void Receipt(string state, string? gameRoot = null) => File.WriteAllText(receipt,
            $"game_root: {System.Text.Json.JsonSerializer.Serialize(gameRoot ?? Path.GetDirectoryName(executable))}\nstate: \"{state}\"\nfiles:\n");
        Receipt("conflict");
        Check(!await NeedsRecovery(game with { Executable = executable + ".other" }), "conflict stays scoped to its game");
        Check(await NeedsRecovery(game), "completed supervisor cannot hide failed restoration");
        Receipt("restored");
        Check(!await NeedsRecovery(game), "manual restoration clears recovery on the next scan");

        // Use real process identities that were alive when the supervisor wrote its last status.
        foreach (var (pidKey, ticksKey) in new[]
            { ("supervisor_process_id", "supervisor_start_utc_ticks"), ("process_id", "process_start_utc_ticks") })
        {
            using var child = Process.Start(new ProcessStartInfo("dotnet", "--version")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
            saved[pidKey] = child.Id.ToString();
            saved[ticksKey] = child.StartTime.ToUniversalTime().Ticks.ToString();
            await child.WaitForExitAsync();
        }
        saved["cleanup_complete"] = "false";
        FlatYaml.Write(session, saved);
        Check(!await NeedsRecovery(game), "manual restoration after supervisor loss must allow a new launch");
        foreach (var key in new[] { "process_id", "supervisor_process_id" })
        {
            var original = saved[key];
            foreach (var pid in new[] { Environment.ProcessId.ToString(), "0", "unknown" })
            {
                saved[key] = pid;
                FlatYaml.Write(session, saved);
                Check(await NeedsRecovery(game), $"live or uncertain {key} keeps launch blocked");
            }
            saved[key] = original;
        }
        foreach (var key in new[] { "owned_process", "process_start_utc_ticks", "supervisor_start_utc_ticks" })
        {
            var original = saved[key];
            saved.Remove(key);
            FlatYaml.Write(session, saved);
            Check(await NeedsRecovery(game), $"missing {key} keeps launch blocked");
            saved[key] = original;
        }
        FlatYaml.Write(session, saved);
        Receipt("restored", data);
        Check(await NeedsRecovery(game), "another game's restoration cannot clear this session");
        Receipt("conflict");
        Check(await NeedsRecovery(game), "crash with unresolved deployment remains blocked");
        File.Delete(receipt);
        Check(await NeedsRecovery(game), "missing deployment receipt is not proof of recovery");
        saved["prepared_mode"] = "true";
        saved["deployment_restored"] = "not_applicable";
        FlatYaml.Write(session, saved);
        Check(!await NeedsRecovery(game), "abandoned prepared launch needs no deployment receipt");
        saved["prepared_mode"] = "false";
        saved["deployment_restored"] = "false";
        Receipt("conflict");
        FlatYaml.Write(session, saved);
        var store = new DesktopLibraryStore(Path.Combine(data, "Frontend", "library.json"));
        store.Select(executable, add: true, discoveredGameId: game.GameId);
        using (var form = new Frontend.DesktopLibrary(data,
            (_, _, _) => throw new InvalidOperationException("Cleanup must not trigger a launch.")))
        {
            form.Show();
            var launch = Descendants(form).OfType<Button>().Single(button => button.Text == "Launch in VR");
            bool Message(string text) => Descendants(form).OfType<Label>().Any(label => label.Text.Contains(text));
            await Until(() => Message("Temporary setup needs recovery") && Message(directory) && !launch.Enabled,
                "a dead supervisor cannot complete cleanup, show the recovery directory");
            saved["cleanup_complete"] = "true";
            saved["state"] = "stopped";
            saved["failure_kind"] = "initialization";
            saved["initialization_error"] = "OpenVR initialization failed: 216";
            saved["last_error"] = saved["initialization_error"];
            FlatYaml.Write(session, saved);
            await Until(() => Message("Temporary setup needs recovery"), "show restoration conflict");
            Check(!launch.Enabled && !Message("Temporary setup restored"), "conflict cannot be presented as clean exit");
            Receipt("restored");
            await Until(() => launch.Enabled && Message("No VR session"), "manual restoration unlocks fresh review");
            Check(Descendants(form).Any(c => c.Text.Contains("OpenVR initialization failed: 216")), "cleanup retains the original VR startup diagnostic");
        }
        saved.Remove("failure_kind");
        saved.Remove("initialization_error");
        saved["cleanup_complete"] = "false";
        saved["state"] = "active";
        saved["last_error"] = "";
        FlatYaml.Write(session, saved);

        foreach (bool remembered in new[] { false, true })
        {
            bool reviewed = false;
            Frontend.DesktopLibrary? owner = null;
            using var form = new Frontend.DesktopLibrary(data, (_, _, approve) =>
            {
                owner!.BeginInvoke(() =>
                {
                    var dialog = Application.OpenForms.OfType<DesktopLaunchDialog>().Single();
                    reviewed = dialog.Owner == owner;
                    dialog.CancelButton!.PerformClick();
                });
                Check(approve!(executable, new string('a', 64), [], null) == null, "recovered review can be cancelled");
                return Task.FromResult(2);
            });
            owner = form;
            if (remembered)
                typeof(Frontend.DesktopLibrary).GetField("sessionDirectory", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(form, directory);
            form.Show();
            await Until(() => Descendants(form).OfType<Button>().Any(b => b.Text == "Artwork"), "recovery tile");
            Descendants(form).OfType<Button>().Single(b => b.Text == "Artwork").PerformClick();
            Click(form, "Launch in VR");
            await Until(() => reviewed, $"fresh review after manual restoration, remembered={remembered}");
            Check(FlatYaml.Read(session)["cleanup_complete"] == "false", "relaunch preserves the original crash record");
        }
        Console.WriteLine("PASS crash recovery, live owner refusal, and fresh review before and after reopening");
    }

    static async Task Exercise(string root, string executable)
    {
        string build = new('a', 64);
        Exception? modalFailure = null;
        int reviews = 0;
        Frontend.DesktopLibrary? library = null;
        using var form = new Frontend.DesktopLibrary(root, (args, retry, approve) =>
        {
            Check(!retry && args[1] == executable && approve != null, "tile must inspect the selected game");
            reviews++;
            library!.BeginInvoke(() =>
            {
                var dialog = Application.OpenForms.OfType<DesktopLaunchDialog>().SingleOrDefault();
                try
                {
                    Check(dialog != null && dialog.Owner == library, "Space must open an owned launch review");
                    CheckLayout(dialog!);
                    var controls = Descendants(dialog!).ToArray();
                    Check(controls.OfType<Label>().Any(label => label.Text.Contains("existing VR installation")),
                        "prepared launch does not promise deployment");
                    var help = (ToolTip)typeof(DesktopLaunchDialog)
                        .GetField("help", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;
                    var header = controls.OfType<Label>().Single(label => label.Text.Contains("Launch profile"));
                    Check(help.GetToolTip(header) == "", "launch profile heading has no tooltip");
                    var settings = controls.OfType<TextBox>().Where(row => row.AccessibleName != null).ToArray();
                    Check(settings.Length == ProfileModel.Settings.Count + DesktopLaunchReview.UnavailableComfort.Count,
                        "launch review contains all profile and comfort settings");
                    foreach (var setting in settings)
                    {
                        Check(help.GetToolTip(setting) == setting.AccessibleDescription &&
                            !string.IsNullOrWhiteSpace(help.GetToolTip(setting)), "individual setting has pointer help");
                    }
                    var scale = settings[0];
                    Check(scale.TabStop && scale.Focus() && scale.Focused, "setting help row is keyboard focusable");
                }
                catch (Exception error) { modalFailure = error; }
                finally { dialog?.CancelButton?.PerformClick(); }
            });
            Check(approve!(executable, build, ["Synthetic launch inspection"], null) == null, "cancel must never approve launch");
            return Task.FromResult(2);
        });
        library = form;
        form.Show();
        await Until(() => Descendants(form).OfType<Button>().Any(button => button.Text == "Artwork" && button.Image != null)
            && Descendants(form).OfType<Button>().Any(button => button.Text == "Missing")
            && Descendants(form).OfType<Button>().Any(button => button.Text == "Corrupt"), "Steam tiles");
        CheckLayout(form);
        var buttons = Descendants(form).OfType<Button>().ToArray();
        var tile = buttons.Single(button => button.Text == "Artwork");
        var image = (Bitmap)tile.Image!;
        Check(image.Width is > 0 and <= 300 && image.Height is > 0 and <= 450 && tile.Height == tile.Width * 3 / 2,
            "bounded artwork fills a portrait tile");
        foreach (var fallback in buttons.Where(button => button.Text is "Missing" or "Corrupt"))
            Check(fallback is DesktopGameTile { Store: "Steam", Image: null } && fallback.BackColor == DesktopTheme.Card,
                "fallback retains a themed card and Steam chip without changing the button label");

        form.Activate();
        Check(tile.Focus() && tile.Focused, "tile can receive keyboard focus");
        SendMessage(tile.Handle, 0x0100, (nint)Keys.Space, 1);
        SendMessage(tile.Handle, 0x0101, (nint)Keys.Space, unchecked((nint)0xC0000001));
        var launch = buttons.Single(button => button.Text == "Launch in VR");
        Check(reviews == 0 && launch.Visible && launch.Focused, "tile opens Play and focuses launch without starting a review");
        var banner = Descendants(form).OfType<DesktopBanner>().Single();
        await Until(() => banner.Artwork is { Width: 620, Height: 200 }, "dedicated game banner");
        var hero = banner.Artwork!;
        int invalidations = 0;
        void TrackPaint(object? sender, InvalidateEventArgs args) => invalidations++;
        banner.Invalidated += TrackPaint;
        var refresh = form.GetType().GetMethod("RefreshSession", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)refresh.Invoke(form, null)!;
        await (Task)refresh.Invoke(form, null)!;
        banner.Invalidated -= TrackPaint;
        Check(invalidations == 0, "idle session refreshes leave the banner intact");
        Click(form, "Details");
        var details = Descendants(form).OfType<TextBox>().Single(box => box.AccessibleName == "Technical details");
        Check(details.Visible && details.Text.Contains(executable), "Details discloses the selected executable");
        Click(form, "Hide Details");
        Click(form, "View settings");
        Check(Descendants(form).OfType<Label>().Any(c => c.Visible && c.Text == "Stored camera position 1"),
            "Play expands read-only settings");
        var summary = Descendants(form).OfType<Label>().Single(c => c.Text == "World scale");
        Check(summary.Focus() && summary.Focused && summary.AccessibleDescription!.Contains("world feels"),
            "read-only setting help is keyboard reachable");
        Click(form, "Profiles");
        Check(buttons.Single(b => b.Text == "Edit profile").Visible && !launch.Visible, "Profiles opens in the shell");
        Check(Frontend.DesktopProfiles.Operations.All(name => buttons.Any(button => button.Text == name && button.Visible)),
            "all package commands are available from Profiles");
        Click(form, "Play");
        Click(form, "← Back to library");
        Check(tile.Focused, "returning to Library restores focus to the selected game");
        var search = Descendants(form).OfType<TextBox>().Single(box => box.AccessibleName == "Search games");
        search.Text = "ART";
        Check(tile.Visible && !buttons.Single(b => b.Text == "Missing").Visible, "case insensitive game filter");
        Click(form, "Manual");
        Check(!tile.Visible, "store and search filters intersect");
        Click(form, "Steam");
        Check(tile.Visible, "Steam filter restores the tile");
        search.Text = "";
        Click(form, "All");
        Click(form, "Play");
        launch.Focus();
        SendMessage(launch.Handle, 0x0100, (nint)Keys.Space, 1);
        SendMessage(launch.Handle, 0x0101, (nint)Keys.Space, unchecked((nint)0xC0000001));
        await Until(() => reviews == 1 && launch.Focused, "focus restoration after cancel");
        if (modalFailure != null) throw modalFailure;
        Check(!Directory.Exists(Path.Combine(root, "sessions")), "cancelled review created no session");
        using (var profiles = new Frontend.DesktopProfiles(new LibraryGame(executable, "steam:100"), build, Path.Combine(root, "profiles")))
        {
            profiles.Show(form);
            await Until(() => Descendants(profiles).OfType<TextBox>()
                .Any(box => box.Text.Contains("Personal revision:", StringComparison.Ordinal)), "controller-backed profile binding");
            CheckLayout(profiles);
            profiles.Close();
        }
        form.Close();
        form.Dispose();
        try { _ = hero.GetPixel(0, 0); throw new InvalidOperationException("Banner remained readable after disposal."); }
        catch (ArgumentException) { }
        try { _ = image.GetPixel(0, 0); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Tile bitmap is still readable after library disposal.");
    }

    static async Task ExercisePreflightRetry(string root, string executable)
    {
        const string refusal = "Adapter route: mono_wrapper_gap. Next step: Restore the player files.";
        var attempts = new List<string>();
        Exception? reviewFailure = null;
        Frontend.DesktopLibrary? library = null;
        using var form = new Frontend.DesktopLibrary(root, (args, retry, approve) =>
        {
            Check(!retry && args[1] == executable && approve != null, "retry must prepare the same selected player");
            attempts.Add(args[3]);
            if (attempts.Count == 1) throw new Frontend.LaunchPreflightRefusal(refusal);
            library!.BeginInvoke(() =>
            {
                var dialog = Application.OpenForms.OfType<DesktopLaunchDialog>().SingleOrDefault();
                try
                {
                    Check(dialog?.Owner == library, "retry requires a fresh owned launch review");
                    var controls = Descendants(dialog!).ToArray();
                    controls.OfType<Button>().Single(button => button.Text == "Show Details").PerformClick();
                    Check(controls.Any(control => control.Visible && control.Text.Contains(refusal)),
                        "review retains the original refusal");
                }
                catch (Exception error) { reviewFailure = error; }
                finally { dialog?.CancelButton?.PerformClick(); }
            });
            Check(approve!(executable, new string('a', 64), ["Fresh inspection"], null) == null,
                "retry must honor cancellation");
            return Task.FromResult(2);
        });
        library = form;
        form.Show();
        await Until(() => Descendants(form).OfType<Button>().Any(button => button.Text == "Artwork"), "retry fixture tile");
        var buttons = Descendants(form).OfType<Button>().ToArray();
        var tile = buttons.Single(button => button.Text == "Artwork");
        var retryButton = buttons.Single(button => button.Text == "Retry preflight");
        tile.PerformClick();
        Click(form, "Launch in VR");
        await Until(() => retryButton.Visible && retryButton.Enabled, "explicit retry after refusal");
        Check(!buttons.Single(button => button.Text == "Launch in VR").Enabled, "normal launch is replaced by retry");
        Click(form, "Library");
        tile.PerformClick();
        Check(attempts.Count == 1, "reselecting the game must not retry");
        retryButton.PerformClick();
        await Until(() => attempts.Count == 2 && retryButton.Enabled, "cancelled retry");
        if (reviewFailure != null) throw reviewFailure;
        Check(attempts[0] != attempts[1], "retry must use a fresh session path");
        Check(Descendants(form).Any(control => control.Text.Contains(refusal)), "cancellation retains the first refusal");
        Check(!Directory.Exists(Path.Combine(root, "sessions")), "preflight and cancelled review created no session");
    }

    static void ExerciseSelectedProfile(string root)
    {
        var library = new DesktopLibraryStore(Path.Combine(root, "Frontend", "library.json"));
        var first = library.Select(Path.Combine(root, "First", "SameName.exe"), add: true);
        var second = library.Select(Path.Combine(root, "Second", "SameName.exe"), add: true);
        var profiles = Path.Combine(root, "profiles");
        foreach (var (game, value) in new[] { (first, "11,0,0"), (second, "22,0,0") })
            new ProfileStore(profiles, game.GameId).Edit("personal", 0, "Tracking.CameraPreset1", value, false);

        var attempts = new List<(string Executable, string GameId)>();
        using var form = new Frontend.DesktopLibrary(root, (args, _, _) =>
        {
            attempts.Add((args[1], args[Array.IndexOf(args, "--game-id") + 1]));
            return Task.FromResult(2);
        });
        form.Show();
        var buttons = Descendants(form).OfType<Button>().ToArray();
        var tiles = buttons.Where(button => button.Text == "SameName").ToArray();
        var edit = buttons.Single(button => button.Text == "Edit profile");

        foreach (var (tile, game, value) in new[]
            { (tiles[0], first, "11,0,0"), (tiles[1], second, "22,0,0"), (tiles[0], first, "11,0,0") })
        {
            Click(form, "Library");
            tile.PerformClick();
            Click(form, "Launch in VR");
            Check(attempts.Last() == (game.Executable, game.GameId), "switch passes the current executable and game ID");
            Check(Descendants(form).OfType<TextBox>().Any(label => !label.Visible && label.Text.StartsWith(game.Executable)),
                "selection identifies which copy of the executable is current");
            Exception? failure = null;
            form.BeginInvoke(() =>
            {
                var dialog = Application.OpenForms.Cast<Form>().SingleOrDefault(window => window.Owner == form);
                try
                {
                    Check(dialog != null, "profile editor is owned by the library");
                    CheckLayout(dialog!);
                    Check(dialog!.Font.SizeInPoints == form.Font.SizeInPoints, "profile editor inherits the desktop font");
                    var controls = Descendants(dialog).ToArray();
                    Check(controls.OfType<TextBox>().Single(box => box.AccessibleName == "Profile executable")
                        .Text == game.Executable, "editor shows the selected executable's full path");
                    var setting = controls.OfType<ComboBox>().Single(box => box.AccessibleName == "Profile setting");
                    var options = controls.OfType<ComboBox>().Single(box => box.AccessibleName == "Setting options");
                    foreach (var group in ProfileModel.Settings.Values.GroupBy(entry => DesktopProfileEdit.Category(entry.Name)))
                    {
                        Click(dialog, group.Key);
                        Check(setting.Items.Count == group.Count() && group.All(entry =>
                            setting.Items.Contains(DesktopProfileEdit.Label(entry))), "complete category " + group.Key);
                    }
                    Click(dialog, "All");
                    foreach (var descriptor in ProfileModel.Settings.Values)
                    {
                        setting.SelectedIndex = setting.Items.Cast<string>().ToList()
                            .FindIndex(item => item.EndsWith(descriptor.Name, StringComparison.Ordinal));
                        Check(setting.SelectedIndex >= 0, "editable " + descriptor.Name);
                        if (!options.Visible) continue;
                        Check(options.SelectedIndex >= 0, "current choice for " + descriptor.Name);
                        foreach (string option in options.Items)
                            Check(ProfileModel.Validate(descriptor.Name, option) == option, "valid choice for " + descriptor.Name);
                    }
                    setting.SelectedIndex = setting.Items.Cast<string>().ToList()
                        .FindIndex(item => item.EndsWith("Tracking.CameraPreset1", StringComparison.Ordinal));
                    var editValue = controls.OfType<TextBox>().Single(box => box.AccessibleName == "Profile value");
                    Check(editValue.Text == value, "editor loads the current game's saved setting after switching");
                    editValue.Text = "99,0,0";
                    var state = controls.OfType<Label>().Single(label => label.AccessibleName == "Injector acknowledgment");
                    Check(state.Text.Contains("Unsaved edit") && state.Text.Contains("Saved for next launch: " + value),
                        "unsaved text and the saved profile value are both visible");
                    editValue.Text = value;
                    var reviewPlan = controls.OfType<Button>().Single(button => button.Text == "&Review saved plan");
                    var plan = controls.OfType<DesktopSavedPlan>().Single();
                    var snapshot = new ProfileStore(profiles, game.GameId).Resolve(null, null);
                    var now = DateTime.UtcNow;
                    string run = Guid.NewGuid().ToString("D");
                    var view = new Dictionary<string, string> {
                        ["run_id"] = run, ["state"] = "active", ["injector_status"] = "fresh",
                        ["owned_process"] = "true", ["process_identity"] = "matched", ["engine_ready"] = "true", ["runtime_ready"] = "true",
                        ["acknowledged_revision"] = "2", ["last_command_revision"] = "2", ["rendering_active"] = "true",
                        ["injector_sample_utc_ticks"] = now.Ticks.ToString()
                    };
                    var preview = new Dictionary<string, string> {
                        ["schema_version"] = "1", ["run_id"] = run, ["acknowledged_revision"] = "2",
                        ["global_revision"] = snapshot.GlobalRevision.ToString(), ["personal_revision"] = snapshot.PersonalRevision.ToString(),
                        ["plan_sha256"] = new string('a', 64), ["operation_result"] = "restart_required"
                    };
                    bool UnexpectedPrompt(string _) => throw new Exception("Ineligible plan offered live apply.");
                    Check(!plan.ShowResult(preview, view, snapshot, now, UnexpectedPrompt), "mixed plans cannot apply");
                    Check(reviewPlan.TabStop && plan.Visible && plan.Text.Contains("whole saved plan") &&
                          plan.Text.Contains("including any live-capable changes") && plan.Text.Contains("sent no command"),
                        "mixed planner receipt displays a whole-plan restart without partial success");
                    preview["operation_result"] = "live_pending";
                    preview["Tracking_UnitsPerMeter_apply"] = "live";
                    preview["Tracking_UnitsPerMeter_pending"] = "true";
                    preview["current_Tracking_UnitsPerMeter"] = "1";
                    preview["desired_Tracking_UnitsPerMeter"] = "2";
                    preview["Tracking_CameraSlot_apply"] = "live";
                    preview["Tracking_CameraSlot_pending"] = "true";
                    preview["current_Tracking_CameraSlot"] = "custom";
                    preview["desired_Tracking_CameraSlot"] = "0";
                    string? prompt = null;
                    Check(!plan.ShowResult(preview, view, snapshot, now, changes => { prompt = changes; return false; }) &&
                        prompt != null && prompt.Contains("Game units per meter: 1 → 2") && prompt.Contains("Camera slot: custom → 0"),
                        "cancel shows all proposed changes and refuses live apply");
                    Check(plan.Text.Contains("Live (requires runtime acknowledgment)") && plan.Text.Contains("Current session 1 | Saved for live apply 2"),
                        "saved plan displays the current session value beside the saved live value");
                    var split = new Dictionary<string, string>(preview)
                    {
                        ["current_Motion_Turn"] = "snap", ["desired_Motion_Turn"] = "smooth",
                        ["Motion_Turn_pending"] = "true", ["Motion_Turn_apply"] = "live",
                        ["current_Tracking_CameraPreset1"] = "0,0,0", ["desired_Tracking_CameraPreset1"] = "1,0,0",
                        ["Tracking_CameraPreset1_pending"] = "true", ["Tracking_CameraPreset1_apply"] = "restart",
                        ["restart_fields"] = "Tracking.CameraPreset1"
                    };
                    Check(plan.ShowResult(split, view, snapshot, now, changes =>
                        changes.Contains("Motion.Turn: snap → smooth") &&
                        changes.Contains("excluded from live apply): Tracking.CameraPreset1")),
                        "the controller can separate live motion from saved camera positions");
                    split["operation_result"] = "restart_required";
                    Check(!plan.ShowResult(split, view, snapshot, now, UnexpectedPrompt) &&
                        plan.Text.Contains("whole saved plan") && !plan.Text.Contains("Saved for live apply"),
                        "the same fields remain entirely pending if the controller requires restart");
                    Check(!plan.ShowResult(preview, view, snapshot, now.AddSeconds(11), UnexpectedPrompt),
                        "expired evidence cannot prompt for live apply");
                    Check(!plan.ShowResult(preview, view, snapshot, now, _ =>
                    {
                        plan.InvalidateIfChanged(view, now.AddSeconds(11), () => snapshot);
                        return true;
                    }), "evidence expiry during approval prevents dispatch");
                    preview["Tracking_CameraSlot_pending"] = "false";
                    try
                    {
                        plan.ShowResult(preview, view, snapshot, now, UnexpectedPrompt);
                        throw new Exception("Hidden live changes escaped review.");
                    }
                    catch (IOException) { }
                    preview["Tracking_CameraSlot_pending"] = "true";
                    Check(plan.ShowResult(preview, view, snapshot, now, _ => true), "fresh live plan takes explicit approval");
                    Check(plan.Text.Contains("separate approval") && plan.Text.Contains("sent no command"),
                        "live-only planner receipt displays saved changes without claiming acknowledgment");
                    plan.InvalidateIfChanged(view, now.AddSeconds(11), () => snapshot);
                    Check(plan.Text.Contains("evidence expired") && !plan.Text.Contains("can be applied"),
                        "stale heartbeat clears the live-only result");
                    preview["personal_revision"] = "99";
                    plan.ShowResult(preview, view, snapshot, now);
                    Check(plan.Text.Contains("changed") && !plan.Text.Contains("can be applied"),
                        "different saved revision cannot display a plan");
                    var externalStore = new ProfileStore(profiles, game.GameId);
                    ProfileResolution ReadSaved() => externalStore.Resolve(null, null);

                    void ShowLive(ProfileResolution saved)
                    {
                        preview["global_revision"] = saved.GlobalRevision.ToString();
                        preview["personal_revision"] = saved.PersonalRevision.ToString();
                        preview["operation_result"] = "live_pending";
                        plan.ShowResult(preview, view, saved, now);
                    }

                    ShowLive(snapshot);
                    string previousPlan = plan.Text;
                    plan.InvalidateIfChanged(view, now, ReadSaved);
                    Check(plan.Text == previousPlan && plan.Text.Contains("can be applied"),
                        "refresh retains the displayed result when both saved revisions still match");

                    externalStore.Edit("personal", snapshot.PersonalRevision, "Tracking.CameraPreset2", "31,0,0", false);
                    var personalEdit = ReadSaved();
                    Check(personalEdit.GlobalRevision == snapshot.GlobalRevision &&
                          personalEdit.PersonalRevision != snapshot.PersonalRevision && dialog.Visible,
                        "external restart-only personal edit leaves the session and global revision alone");
                    plan.InvalidateIfChanged(view, now, ReadSaved);
                    Check(plan.Text.Contains("Saved settings changed") && !plan.Text.Contains("can be applied"),
                        "personal edit clears the old live-only result while the dialog remains open");

                    preview["personal_revision"] = personalEdit.PersonalRevision.ToString();
                    preview["operation_result"] = "restart_required";
                    plan.ShowResult(preview, view, personalEdit, now);
                    Check(plan.Text.Contains("whole saved plan"), "fresh mixed preview replaces the invalidated live-only result");
                    externalStore.Edit("global", personalEdit.GlobalRevision, "Tracking.UnitsPerMeter",
                        personalEdit.GlobalRevision == 0 ? "2" : "3", false);
                    var globalEdit = ReadSaved();
                    Check(globalEdit.GlobalRevision != personalEdit.GlobalRevision &&
                          globalEdit.PersonalRevision == personalEdit.PersonalRevision && dialog.Visible,
                        "external global edit changes only its own revision with the same dialog open");
                    plan.InvalidateIfChanged(view, now, ReadSaved);
                    Check(plan.Text.Contains("Saved settings changed") && !plan.Text.Contains("whole saved plan"),
                        "global edit independently clears the old mixed result");

                    ShowLive(globalEdit);
                    plan.InvalidateIfChanged(view, now, () => throw new IOException("Synthetic unreadable saved revisions"));
                    Check(plan.Text.Contains("Could not verify") && !plan.Text.Contains("can be applied"),
                        "unverifiable saved revisions clear a displayed plan");
                    CheckLayout(dialog);
                    var effect = controls.OfType<Label>().Single(label => label.AccessibleName == "Effect of saving this setting");
                    Check(effect.Text.Contains("Requires game restart") && effect.Text.Contains("next launch"),
                        "stored camera position explains the restart before save");
                    foreach (var key in new[] { "Tracking.UnitsPerMeter", "Tracking.CameraSlot", "Tracking.RetainGamePitchAndRoll" })
                    {
                        setting.SelectedIndex = setting.Items.Cast<string>().ToList()
                            .FindIndex(item => item.EndsWith(key, StringComparison.Ordinal));
                        Check(setting.SelectedItem?.ToString()?.StartsWith("Live (applies immediately)", StringComparison.Ordinal) == true &&
                              effect.Text.Contains("no injector command") && effect.Text.Contains("apply separately"),
                            "live-capable tracking edits explicitly remain saved-only");
                        string valid = ProfileModel.Settings[key].DefaultValue;
                        Check(DesktopProfileEdit.Saved(ProfileModel.Settings[key], valid).Contains($"Saved {key} = {valid}."),
                            "save result identifies the exact setting and normalized value");
                    }
                }
                catch (Exception error) { failure = error; }
                finally { dialog?.Close(); }
            });
            Click(form, "Profiles");
            edit.PerformClick();
            if (failure != null) throw failure;
        }
        Check(attempts.Count == 3 && library.Read().Selected == first.Executable, "switching back restores the first binding");
        Check(!Directory.Exists(Path.Combine(root, "sessions")), "profile switching created no session");
    }

    const string FirewatchBuild = "170aa58530cefbd07f24b1a10c95bb8cc1dde8cb36642627d1e4d976fa92d7c0";
    static QuickSettingsTarget? FirewatchOffer() => QuickSettingsTarget.Match("Firewatch.exe", FirewatchBuild, "steam:383870");

    static void ExerciseMenuConsent(string root)
    {
        ExerciseConsent(Path.Combine(root, "firewatch-consent"), "Firewatch", "383870", FirewatchBuild,
            "firewatch-observed-v1", "firewatch-quick-settings", "paired Rewired");
        ExerciseConsent(Path.Combine(root, "outer-consent"), "OuterWilds", "753640",
            "622d709d1cc428f28526904219e4a9764850f012e9f859c4356f16f5ef9b0265",
            "outer-wilds-v1", "outer-wilds-quick-settings", "Unity Input System");
    }

    static void ExerciseConsent(string root, string title, string steam, string verifiedBuild, string preset, string flag, string route)
    {
        var library = new DesktopLibraryStore(Path.Combine(root, "Frontend", "library.json"));
        var target = library.Select(Path.Combine(root, title + ".exe"), true, "steam:" + steam);
        var other = library.Select(Path.Combine(root, "Other.exe"), true, "steam:1000");
        var profiles = Path.Combine(root, "profiles");
        var store = new ProfileStore(profiles, target.GameId);
        var empty = DesktopLaunchReview.Resolve(profiles, target, verifiedBuild);
        Check(DesktopLaunchReview.OfferQuickSettings(target, verifiedBuild, empty)?.IsGeneric == true, "no saved preset profile still offers generic Quick Settings");
        store.Edit("personal", 0, "Tracking.CameraPreset1", "11,0,0", false);
        var saved = DesktopLaunchReview.Resolve(profiles, target, verifiedBuild);
        var offer = DesktopLaunchReview.OfferQuickSettings(target, verifiedBuild, saved);
        Check(offer != null &&
              !offer.IsGeneric &&
              DesktopLaunchReview.OfferQuickSettings(target, new string('b', 64), saved)?.IsGeneric == true &&
              DesktopLaunchReview.OfferQuickSettings(target with { Executable = other.Executable }, verifiedBuild, saved)?.IsGeneric == true &&
              DesktopLaunchReview.OfferQuickSettings(target with { GameId = "steam:1000" }, verifiedBuild, saved)?.IsGeneric == true,
            "the offer requires the exact build, executable and stored game ID");
        Check(FirewatchQuickSettingsTarget.Match(target.Executable, verifiedBuild, target.GameId).HasValue == (steam == "383870"),
            "the legacy Firewatch-only matcher cannot select Outer Wilds");
        Check(offer!.Arguments().SequenceEqual(["--steam-app-id", steam, "--game-preset", preset, "--" + flag, "true"]),
            "approved launch adds only the verified preset and explicit menu opt-in");

        int reviews = 0;
        Exception? failure = null;
        Frontend.DesktopLibrary? owner = null;
        using var form = new Frontend.DesktopLibrary(root, (args, retry, approve) =>
        {
            int attempt = ++reviews;
            string exe = args[1];
            Check(!retry && !args.Contains("--" + flag), "initial review carries no menu consent");
            Check(exe == (attempt == 2 ? other.Executable : target.Executable), "review bound to current selection");
            owner!.BeginInvoke(() =>
            {
                var dialog = Application.OpenForms.OfType<DesktopLaunchDialog>().SingleOrDefault();
                try
                {
                    Check(dialog?.Owner == owner, "consent lives in the owned launch review");
                    var controls = Descendants(dialog!).ToArray();
                    var option = controls.OfType<CheckBox>().SingleOrDefault();
                    if (attempt == 2)
                    {
                        Check(option is { Checked: false } && controls.OfType<Label>().Any(label => label.Text.Contains("F10")),
                            "generic games have an unchecked opt-in with their controls");
                        option!.Checked = true;
                        Check(dialog!.QuickSettings?.Arguments().SequenceEqual(["--quick-settings", "true"]) == true,
                            "generic opt-in leaves the original launch route in place");
                        dialog!.CancelButton!.PerformClick();
                        return;
                    }
                    Check(option is { Checked: false } && controls.OfType<Label>().Any(label => label.Text.Contains(route)) &&
                          controls.OfType<Label>().Any(label => label.Text.Contains("Save Profile writes acknowledged changes")),
                        "eligible review starts unchecked with explicit input and persistence consent");
                    if (attempt == 1)
                    {
                        TextBox Row(string name) => controls.OfType<TextBox>().Single(box => box.AccessibleName == name);
                        var slot = Row("Tracking.CameraSlot");
                        var original = slot.Text;
                        option!.Checked = true;
                        Check(slot.Text.Contains($"2   ({preset})") && slot.AccessibleDescription!.Contains(preset) &&
                            Row("Tracking.UnitsPerMeter").Text.Contains(steam == "383870" ? "1.25" : "0.875") &&
                            Row("Rendering.RenderScale").Text.Contains(steam == "383870" ? "1.25" : "0.75") &&
                            Row("Tracking.CameraPreset1").Text.Contains("11,0,0   (personal)"),
                            "opt-in shows effective preset values and preserves overrides");
                        option.Checked = false;
                        Check(slot.Text == original && !slot.AccessibleDescription!.Contains(preset), "unchecking restores the original preview");
                        option.Checked = true;
                    }
                    controls.OfType<Button>().Single(button => button.DialogResult == DialogResult.OK).PerformClick();
                }
                catch (Exception error)
                {
                    failure = error;
                    dialog?.CancelButton?.PerformClick();
                }
            });
            var approval = approve!(exe, verifiedBuild, ["Synthetic inspection"], null);
            if (failure != null) throw failure;
            if (attempt == 2)
            {
                Check(approval == null, "ineligible selection cancellation grants no consent");
                return Task.FromResult(2);
            }

            Check(approval?.QuickSettings == (attempt == 1 ? offer : null), "approved menu consent belongs to this launch only");
            Check(approval?.ProfileDigest == saved.LaunchDigest(target.GameId, verifiedBuild), "consent binds the reviewed profile");
            // Model a controller refusal before a session directory or player is created.
            throw new Frontend.ControllerLaunchRefusal("Synthetic pre-session refusal");
        });
        owner = form;
        form.Show();
        var buttons = Descendants(form).OfType<Button>().ToArray();
        var targetTile = buttons.Single(button => button.Text == title);
        targetTile.PerformClick();
        Click(form, "Launch in VR");
        Click(form, "Library");
        buttons.Single(button => button.Text == "Other").PerformClick();
        Click(form, "Launch in VR");
        Click(form, "Library");
        targetTile.PerformClick();
        Check(reviews == 2, "switching back does not silently retry a refused launch");
        buttons.Single(button => button.Text == "Retry preflight").PerformClick();
        if (failure != null) throw failure;
        Check(reviews == 3 && !Directory.Exists(Path.Combine(root, "sessions")), "explicit fresh retry leaves no fixture session");
        Console.WriteLine($"PASS desktop {title} consent eligibility, switching, and fresh retry");
    }

    static void Click(Form form, string name)
    {
        var button = Descendants(form).OfType<Button>().Single(b => b.Text == name);
        Check(button.Visible && button.Enabled, name + " is actionable");
        button.PerformClick();
    }

    static void CheckLayout(Form form)
    {
        foreach (Control control in form.Controls)
            if (control.Visible && control is not Label { Text.Length: 0 })
                Check(control.Width > 0 && control.Height > 0 && form.ClientRectangle.Contains(control.Bounds),
                    $"{form.GetType().Name} has clipped or empty {control.GetType().Name}");
    }

    static IEnumerable<Control> Descendants(Control owner)
    {
        foreach (Control child in owner.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    static async Task Until(Func<bool> condition, string step)
    {
        var timeout = Stopwatch.StartNew();
        while (!condition())
        {
            Check(timeout.Elapsed < TimeSpan.FromSeconds(12), "Timed out waiting for " + step);
            await Task.Delay(15);
        }
    }

    static string StageSteam(string root)
    {
        string apps = Path.Combine(root, "steamapps");
        string cache = Path.Combine(root, "appcache", "librarycache");
        Directory.CreateDirectory(apps);
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(apps, "libraryfolders.vdf"), "\"libraryfolders\" { }");
        string first = "";
        foreach (var (id, name) in new[] { (100, "Artwork"), (101, "Missing"), (102, "Corrupt") })
        {
            var install = Path.Combine(apps, "common", name);
            Directory.CreateDirectory(Path.Combine(install, name + "_Data"));
            var exe = Path.Combine(install, name + ".exe");
            File.WriteAllText(exe, "Inert Unity marker");
            File.WriteAllText(Path.Combine(install, "UnityPlayer.dll"), "Inert Unity marker");
            File.WriteAllText(Path.Combine(apps, $"appmanifest_{id}.acf"),
                $"\"AppState\" {{ \"appid\" \"{id}\" \"name\" \"{name}\" \"installdir\" \"{name}\" \"StateFlags\" \"4\" }}");
            if (id == 100) first = exe;
        }
        using var bitmap = new Bitmap(200, 300);
        bitmap.Save(Path.Combine(cache, "100_library_600x900.jpg"), System.Drawing.Imaging.ImageFormat.Jpeg);
        using var hero = new Bitmap(620, 200);
        hero.Save(Path.Combine(cache, "100_library_hero.jpg"), System.Drawing.Imaging.ImageFormat.Jpeg);
        File.WriteAllText(Path.Combine(cache, "102_library_600x900.jpg"), "Corrupt JPEG");
        return first;
    }

    static void Check(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }
}
