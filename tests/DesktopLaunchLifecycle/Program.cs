using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using UGEVR.Controller;

static class DesktopLaunchLifecycle
{
    [STAThread]
    static int Main(string[] args)
    {
        var controller = Path.GetFullPath(args[0]);
        var data = Path.GetFullPath(args[1]);
        var player = Path.GetFullPath(args[2]);
        Environment.SetEnvironmentVariable("UGEVR_STEAM_ROOT", Path.Combine(data, "empty-steam"));
        // Host the shipped form on an STA with an isolated library. Its normal
        // launch delegate resolves the controller and payload beside the DLL.
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", controller + Path.DirectorySeparatorChar);
        Assembly.LoadFrom(Path.Combine(controller, "UGEVR.Controller.dll"));
        var frontend = Assembly.LoadFrom(Path.Combine(controller, "UGEVR.Frontend.dll"));
        var type = frontend.GetType("UGEVR.Frontend.Program+DesktopLibrary", throwOnError: true)!;
        Form OpenLibrary() => (Form)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
            null, [data], null)!;

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Exception? failure = null;
        bool completed = false;
        using var form = OpenLibrary();
        form.Shown += async (_, _) =>
        {
            try
            {
                await Exercise(form, data, player, OpenLibrary);
                completed = true;
            }
            catch (Exception error) { failure = error; }
            finally
            {
                foreach (var dialog in form.OwnedForms) dialog.Close();
                form.Close();
            }
        };
        Application.Run(form);
        if (!completed)
        {
            // Even a controller still starting its child will see this marker.
            var sessions = Path.Combine(data, "sessions");
            Directory.CreateDirectory(sessions);
            File.WriteAllText(Path.Combine(sessions, "fixture-abort"), "");
            Console.Error.WriteLine(failure?.ToString() ?? "Library closed before the lifecycle completed.");
            return 1;
        }
        Console.WriteLine("PASS packaged desktop lifecycle with simulated injector heartbeats. No Unity, SteamVR or headset.");
        return 0;
    }

    static async Task Exercise(Form library, string data, string player, Func<Form> openLibrary)
    {
        var sessions = Path.Combine(data, "sessions");
        var executable = Path.Combine(player, "Example.exe");
        var original = Inventory(player);
        var launch = ButtonNamed(library, "Launch in VR");
        string units = "2";
        Check(!launch.Enabled, "no initial selection");
        async Task Review(Button button, bool approve)
        {
            Check(button.Enabled, "review is available");
            library.BeginInvoke(button.PerformClick);
            await Until(library, () => library.OwnedForms.Length == 1, "open review");
            var review = library.OwnedForms.Single();
            Check(review.Text == "Launch in VR" && HasLabel(review, executable) &&
                HasLabel(review, "Temporary setup for this launch"), "review identifies game and temporary setup");
            var setting = Controls(review).OfType<TextBox>().Single(box => box.AccessibleName == "Tracking.UnitsPerMeter");
            Check(setting.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).SequenceEqual(["Tracking.UnitsPerMeter", "Next", "launch:", units, "(personal)"]),
                "saved personal value appears before approval");
            ButtonNamed(review, approve ? "Set up and launch in VR" : "Cancel").PerformClick();
        }

        ButtonNamed(library, "Example").PerformClick();
        await Until(library, () => launch.Enabled, "select the saved game");
        await Review(launch, false);
        await Until(library, () => launch.Enabled && HasLabel(library, "Launch cancelled"), "cancel");
        using var saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(data, "Frontend", "library.json")));
        Check(saved.RootElement.GetProperty("Selected").GetString() == executable, "tile selection persisted");
        Check(!Directory.Exists(sessions) && original.SequenceEqual(Inventory(player)), "cancel leaves player and sessions untouched");

        var directories = new HashSet<string>();
        async Task<string> StartPlayer()
        {
            await Review(launch, true);
            await Until(library, () => Directory.Exists(sessions) && Directory.GetDirectories(sessions)
                .Any(path => !directories.Contains(path) && File.Exists(Path.Combine(path, "injector-status.yaml"))), "first heartbeat");
            var directory = Directory.GetDirectories(sessions).Single(path => !directories.Contains(path));
            directories.Add(directory);
            return directory;
        }

        async Task ExitPlayer(string directory)
        {
            File.WriteAllText(Path.Combine(directory, "fixture-exit"), "");
            await Until(library, () => launch.Enabled && HasLabel(library, "Temporary setup restored"), "exit and restoration");
            Check(original.SequenceEqual(Inventory(player)) && HasLabel(library, "No VR session") &&
                !Controls(library).OfType<Button>().Any(b => b.Visible && b.Text is "Turn off VR" or "Resume VR"),
                "game tree and save restored, live controls cleared");
        }

        var early = await StartPlayer();
        await ExitPlayer(early);
        Check(HasLabel(library, "VR rendering was never confirmed"), "exit before the first submission remains visible after cleanup");
        var runs = new HashSet<string> { FlatYaml.Read(Path.Combine(early, "session.yaml"))["run_id"] };
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            var directory = await StartPlayer();
            using var reopened = openLibrary();
            reopened.Show();
            await Until(reopened, () => HasLabel(reopened, "VR connected"), "runtime ready before first stereo submission");
            Check(!ButtonNamed(reopened, "Launch in VR").Enabled && !Rendering(reopened) &&
                HasLabel(library, "Starting the game") && !launch.Enabled,
                "both windows wait for stereo submissions and block duplicate launches");
            File.WriteAllText(Path.Combine(directory, "fixture-render"), "");
            await Until(library, () => Rendering(library), "fresh rendering and live controls");
            await Until(reopened, () => Rendering(reopened), "rediscover active game after reopening");
            reopened.Close();
            Check(!launch.Enabled, "no duplicate launch while playing");
            var receipt = Path.Combine(directory, "session.yaml");
            var active = FlatYaml.Read(receipt);
            var heartbeat = FlatYaml.Read(Path.Combine(directory, "injector-status.yaml"));
            Check(runs.Add(active["run_id"]) && active["executable"] == executable &&
                active["state"] == "active" && active["owned_process"] == "true" &&
                active["prepared_mode"] == "false" && active["cleanup_complete"] == "false" &&
                active["adapter_route"] == "mono_candidate" && active["profile_game_id"] == "steam:100" &&
                active["profile_personal_revision"] == attempt.ToString() && active["requested_Tracking_UnitsPerMeter"] == units,
                $"run {attempt} has a new owned session and the reviewed profile");
            Check(heartbeat["run_id"] == active["run_id"] && heartbeat["process_id"] == active["process_id"] &&
                heartbeat["Tracking_UnitsPerMeter"] == units && heartbeat["rendering_active"] == "true" &&
                ulong.Parse(heartbeat["submitted_pairs"]) > 0, "synthetic player reports the requested startup value and pairs");
            Check(File.Exists(Path.Combine(player, "BepInEx/plugins/UnityVRInjector/UnityVRInjector.dll")) &&
                File.Exists(Path.Combine(player, "winhttp.dll")), "temporary deployment is present during play");
            if (attempt == 1)
            {
                await ApplySavedUnits(library, data, directory);
                units = "3";
            }
            await ExitPlayer(directory);
            Check(!HasLabel(library, "VR rendering was never confirmed"), "successful launch clears the early-exit warning");
            var stopped = FlatYaml.Read(receipt);
            Check(stopped["run_id"] == active["run_id"] && stopped["state"] == "stopped" &&
                stopped["exit_code"] == "0" && stopped["cleanup_complete"] == "true" && stopped["deployment_restored"] == "true" &&
                File.ReadLines(Path.Combine(directory, "deployment-receipt.yaml")).Contains("state: \"restored\""),
                "supervisor and deployment receipts agree on restoration");
        }
    }

    static async Task ApplySavedUnits(Form library, string data, string directory)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "UGEVR.Controller.exe"))
            { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "profile", "save", "--storage-root", Path.Combine(data, "profiles"),
            "--game-id", "steam:100", "--scope", "personal", "--expected-revision", "1",
            "--setting", "Tracking.UnitsPerMeter", "--value", "3" }) start.ArgumentList.Add(arg);
        using var save = Process.Start(start)!;
        await save.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Check(save.ExitCode == 0, "stage a saved live change on the running game");
        ButtonNamed(library, "Profiles").PerformClick();
        library.BeginInvoke(ButtonNamed(library, "Edit profile").PerformClick);
        await Until(library, () => library.OwnedForms.Length == 1, "open profile editor");
        var editor = library.OwnedForms.Single();
        try
        {
            var review = ButtonNamed(editor, "&Review saved plan");
            foreach (bool approve in new[] { false, true })
            {
                review.PerformClick();
                await Until(editor, () => editor.OwnedForms.Length == 1 || review.Enabled, "review live plan");
                if (editor.OwnedForms.Length != 1)
                    throw new InvalidOperationException(string.Join(" | ", Controls(editor).OfType<Label>().Select(l => l.Text)));
                var prompt = editor.OwnedForms.Single();
                Check(HasLabel(prompt, "Game units per meter: 2 → 3"), "review compares the running value with the saved value");
                ButtonNamed(prompt, approve ? "Apply live" : "Cancel").PerformClick();
                await Until(editor, () => review.Enabled, "complete live review");
                if (!approve)
                    Check(!File.Exists(Path.Combine(directory, "command.txt")), "cancel sends no live command");
                else
                {
                    var sample = FlatYaml.Read(Path.Combine(directory, "injector-status.yaml"));
                    const string acknowledgement = "Injector acknowledged live changes at revision 1.";
                    Check((HasLabel(editor, acknowledgement) ||
                           Controls(editor).OfType<TextBox>().Any(t => t.Visible && t.Text.Contains(acknowledgement))) &&
                        sample["acknowledged_revision"] == "1" && sample["tracking_revision"] == "1" &&
                        sample["Tracking_UnitsPerMeter"] == "2" && sample["live_Tracking_UnitsPerMeter"] == "3",
                        "the injector acknowledged the approved value exactly once");
                }
            }
        }
        finally { editor.Close(); }
        ButtonNamed(library, "Play").PerformClick();
    }

    static string[] Inventory(string root) => Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
        .Order().Select(path => Path.GetRelativePath(root, path) + (Directory.Exists(path) ? "/" :
            ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))).ToArray();

    static IEnumerable<Control> Controls(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(child => Controls(child).Prepend(child));

    static Button ButtonNamed(Form form, string name) => Controls(form).OfType<Button>().Single(b => b.Text == name);

    static bool HasLabel(Form form, string text) => Controls(form).OfType<Label>().Any(l => l.Visible && l.Text.Contains(text));

    static bool Rendering(Form form) => Controls(form).OfType<Label>().Any(l => l.Visible && l.Text.StartsWith("VR rendering")) &&
        Controls(form).OfType<Button>().Any(b => b.Text == "Turn off VR" && b.Enabled && b.Visible);

    static async Task Until(Form form, Func<bool> ready, string step)
    {
        var elapsed = Stopwatch.StartNew();
        while (!ready())
        {
            if (elapsed.Elapsed > TimeSpan.FromSeconds(55))
                throw new TimeoutException(step + " — " + string.Join(" | ", Controls(form).OfType<Label>().Select(l => l.Text)));
            await Task.Delay(50);
        }
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }
}
