using System.Diagnostics;
using System.Text.Json;
using UGEVR.Controller;

internal static class EditorChecks
{
    private const string Game = "steam:1001";
    private const string Peer = "assigned:00000000-0000-0000-0000-000000000abc";

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    internal static void Run(Action<OpenXRBindingStore> verifyNative)
    {
        var sandbox = Directory.CreateTempSubdirectory("ugevr editor ");
        var root = Path.Combine(sandbox.FullName, "profile store");
        var profile = new ProfileStore(root, Game);
        Dictionary<string, string> Invoke(string op, string type, string scope, string game, int expected,
            params string[] extra)
        {
            var start = new ProcessStartInfo("dotnet") {
                UseShellExecute = false, RedirectStandardOutput = true,
                ArgumentList = { typeof(ProfileStore).Assembly.Location, "openxr-bindings", op, "--storage-root", root,
                    "--game-id", game, "--scope", scope, "--profile", type }
            };
            foreach (var arg in extra) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var text = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            Check(process.ExitCode == expected, $"{op} {type} returned {process.ExitCode}: {text}");
            var row = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(':', 2)).ToDictionary(p => p[0], p => JsonSerializer.Deserialize<string>(p[1])!);
            if (expected == 0)
                Check(row["operation"] == op && row["game_id"] == game && row["profile"] == type &&
                    row["scope"] == scope && row["runtime_applied"] == "false", text);
            else Check(row.ContainsKey("error"), text);
            return row;
        }
        void Show(string type, string source, string flags, string game = Game, string scope = "personal")
        {
            var row = Invoke("show", type, scope, game, 0);
            Check(row["source"] == source && row["native_flags"] == flags, $"Wrong {type} {source} {flags}");
        }
        void Set(string type, string scope, string hand, string primary, string swap)
        {
            var row = Invoke("set", type, scope, Game, 0, "--hand", hand, "--primary", primary, "--swap-trigger-squeeze", swap);
            Check(row["source"] == scope && row[hand + "_primary"] == primary &&
                row[hand + "_swap_trigger_squeeze"] == swap, "Wrong saved hand");
        }
        try {
            Show("touch", "built-in", "0");
            Show("index", "built-in", "0");
            Check(!Directory.Exists(root), "Show modified the profile store");
            Set("touch", "global", "left", "y/click", "true");
            Set("index", "personal", "right", "b/click", "true");
            Show("touch", "global", "5", Peer);
            Show("index", "built-in", "0", Peer);
            verifyNative(new OpenXRBindingStore(profile));

            Set("touch", "personal", "right", "b/click", "true");
            Set("index", "personal", "left", "b/click", "true");
            Set("touch", "global", "left", "x/click", "true");
            Show("touch", "global", "4", scope: "global");
            foreach (string type in new[] { "touch", "index" }) {
                Show(type, "personal", "f");
                Invoke("reset-hand", type, "personal", Game, 0, "--hand", "left");
                Show(type, "personal", "a");
                Invoke("reset-hand", type, "personal", Game, 0, "--hand", "right");
                Show(type, "personal", "0");
            }

            var path = Path.Combine(profile.GameDirectory, "personal", "openxr", "_interaction_profiles_oculus_touch_controller.json");
            string saved = File.ReadAllText(path);
            Invoke("set", "touch", "personal", Game, 2, "--hand", "left", "--primary", "b/click", "--swap-trigger-squeeze", "true");
            Invoke("set", "touch", "personal", Game, 2, "--hand", "right", "--primary", "b/click");
            Invoke("reset-hand", "touch", "personal", Game, 2, "--hand", "both");
            Invoke("remove", "touch", "personal", Game, 2, "--hand", "left");
            Invoke("remove", "touch", "built-in", Game, 2);
            Invoke("remove", "touch", "personal", "steam:01001", 2);
            Invoke("remove", "other", "personal", Game, 2);
            Check(File.ReadAllText(path) == saved, "Invalid edit changed the profile");
            Check(Invoke("remove", "touch", "personal", Game, 0)["removed"] == "true", "Missing override");
            Show("touch", "global", "4");
            Check(Invoke("remove", "touch", "personal", Game, 0)["removed"] == "false", "Repeated removal");
            Invoke("remove", "touch", "global", Game, 0);
            Show("touch", "built-in", "0");
            Show("index", "personal", "0");
            File.WriteAllText(path, "{");
            foreach (string op in new[] { "show", "remove" }) Invoke(op, "touch", "personal", Game, 2);
            Check(File.ReadAllText(path) == "{", "Malformed override was lost");
            Console.WriteLine("PASS offline binding editor, fresh controller processes, both hands, inheritance and refusal");
        }
        finally { sandbox.Delete(true); }
    }
}
