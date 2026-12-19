using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using UGEVR.Controller;
using static UGEVR.Controller.OpenXRBindingScope;
using static UGEVR.Controller.OpenXRHand;
using static UGEVR.Controller.OpenXRProfile;

internal static class Program
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr Inspect(uint touch, uint index);

    private static void Check(bool valid, string label)
    {
        if (!valid) throw new Exception(label);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException) { return; }
        throw new Exception("Expected binding refusal");
    }

    private static void Verify(Inspect inspect, OpenXRBindingStore store, uint touch, uint index)
    {
        var actual = Marshal.PtrToStringAnsi(inspect(store.Resolve(Touch).NativeFlags, store.Resolve(OpenXRProfile.Index).NativeFlags));
        var rows = actual!.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Check(rows.Length == 24, "expected two complete profile suggestions");
        // Compare the fake runtime's dispatch against independent expected paths.
        foreach (var (profile, expected) in new[] { ("touch", touch), ("index", index) })
        foreach (string side in new[] { "left", "right" })
        {
            bool alternate = (expected & (side == "left" ? 1 : 2)) != 0;
            bool swap = (expected & (side == "left" ? 4 : 8)) != 0;
            string primary = profile == "touch" && side == "left" ?
                (alternate ? "y/click" : "x/click") : (alternate ? "b/click" : "a/click");
            void Has(string action, string path) =>
                Check(rows.Contains($"{profile} {action} /user/hand/{side}/input/{path}"), $"{profile} {side} {action}");
            Has("primary", primary);
            Has("stick", "thumbstick");
            Has("trigger", swap ? "squeeze/value" : "trigger/value");
            Has("squeeze", swap ? "trigger/value" : "squeeze/value");
            Has("aim", "aim/pose");
            Has("grip", "grip/pose");
        }
    }

    private static void Restart(string fixture, string root, string phase)
    {
        var start = new ProcessStartInfo("dotnet") {
            UseShellExecute = false,
            ArgumentList = { typeof(Program).Assembly.Location, fixture, root, phase }
        };
        using var child = Process.Start(start)!;
        child.WaitForExit();
        Check(child.ExitCode == 0, "restart " + phase);
    }

    private static void Run(Inspect inspect, string fixture, string root, string phase)
    {
        var profile = new ProfileStore(root, "steam:1001");
        var first = new OpenXRBindingStore(profile);
        var second = new OpenXRBindingStore(new ProfileStore(root, "steam:1002"));
        Reject(() => first.CreateLaunchArgument("steam:1002"));
        if (phase == "override") {
            Check(first.CreateLaunchArgument(profile.GameId) == "-ugevrActionBindings=v1/steam:1001/7/f" &&
                second.CreateLaunchArgument("steam:1002") == "-ugevrActionBindings=v1/steam:1002/8/1", "cross-game launch");
            Verify(inspect, first, 7, 15);
            Verify(inspect, second, 8, 1);
            Check(first.Resolve(Touch).Source == Personal && first.Resolve(OpenXRProfile.Index, Global).Source == Global,
                "wrong winning scope");
            return;
        }
        if (phase == "removed") {
            Check(first.CreateLaunchArgument(profile.GameId) == "-ugevrActionBindings=v1/steam:1001/8/1", "removed launch");
            Verify(inspect, first, 8, 1);
            Verify(inspect, second, 8, 1);
            Check(first.Resolve(OpenXRProfile.Index).Source == Global, "missing fallback");
            return;
        }
        if (phase == "reset") {
            Check(first.CreateLaunchArgument(profile.GameId) == "-ugevrActionBindings=v1/steam:1001/0/0", "reset launch");
            Verify(inspect, first, 0, 0);
            Check(first.Resolve(Touch).Source == BuiltIn && second.Resolve(OpenXRProfile.Index).Source == BuiltIn, "not reset");
            return;
        }
        Check(phase == "create", "invalid phase");
        Verify(inspect, first, 0, 0);
        Check(!Directory.Exists(profile.GameDirectory), "read created profile");
        Check(inspect(16, 0) == IntPtr.Zero && inspect(0, 256) == IntPtr.Zero, "invalid native flags");
        Reject(() => first.Resolve((OpenXRProfile)7));
        Reject(() => first.Save(OpenXRProfile.Index, BuiltIn, Left, new("b/click")));
        Reject(() => first.Save(Touch, Global, (OpenXRHand)8, new("a/click")));
        Reject(() => first.Save(Touch, Personal, Left, new("a/click")));
        Reject(() => first.Save(Touch, Personal, Right, new("y/click")));
        Reject(() => first.Save(OpenXRProfile.Index, Personal, Left, new("x/click")));
        Reject(() => first.Save(OpenXRProfile.Index, Personal, Right, new("trigger/value")));
        first.Save(Touch, Global, Left, new("y/click", true));
        first.Save(OpenXRProfile.Index, Global, Right, new("b/click", true));
        Check(first.CreateLaunchArgument(profile.GameId) == "-ugevrActionBindings=v1/steam:1001/5/a", "host fixture selection");
        Verify(inspect, first, 5, 10);
        first.Save(Touch, Personal, Right, new("b/click"));
        first.Save(OpenXRProfile.Index, Personal, Left, new("b/click", true));
        first.Save(Touch, Global, Left, new("x/click"));
        first.Save(Touch, Global, Right, new("a/click", true));
        first.Save(OpenXRProfile.Index, Global, Left, new("b/click"));
        first.Save(OpenXRProfile.Index, Global, Right, new("a/click"));
        Restart(fixture, root, "override");

        var path = Path.Combine(profile.GameDirectory, "personal", "openxr", "_interaction_profiles_oculus_touch_controller.json");
        string saved = File.ReadAllText(path);
        foreach (string bad in new[] {
            "{}", "{", "{\"bindings\":[],\"bindings\":[]}", new string(' ', 65537),
            saved.Replace("y/click", "a/click"), saved.Replace("left/input/", "right/input/"),
            saved.Replace("aim/pose", "grip/pose"), saved.Replace("trigger/value", "squeeze/value"),
            saved.Replace("thumbstick", "trackpad"), saved.Replace("\"primary\"", "\"stick\""),
            saved.Insert(1, "\"vector2_associations\":[],"),
            saved.Replace("\"action\":", "\"action\":\"extra\",\"action\":")
        }) {
            File.WriteAllText(path, bad);
            Reject(() => first.Resolve(Touch));
            Reject(() => first.CreateLaunchArgument(profile.GameId));
            Reject(() => first.Save(Touch, Personal, Left, new("x/click")));
            Reject(() => first.Reset(Touch, Personal));
            Check(File.ReadAllText(path) == bad, "invalid override was replaced");
            Verify(inspect, second, 8, 1);
        }
        File.WriteAllText(path, saved);
        first.ResetHand(Touch, Personal, Left);
        first.ResetHand(OpenXRProfile.Index, Personal, Right);
        Verify(inspect, first, 2, 5);
        Verify(inspect, second, 8, 1);
        Check(first.Reset(Touch, Personal) && !first.Reset(Touch, Personal), "remove override");
        Verify(inspect, first, 8, 5);
        Check(first.Reset(OpenXRProfile.Index, Personal), "remove Index override");
        Restart(fixture, root, "removed");
        Check(second.Reset(Touch, Global) && second.Reset(OpenXRProfile.Index, Global), "global reset");
        Restart(fixture, root, "reset");
        Console.WriteLine("PASS Touch/Index native suggestions, game precedence, restart, removal, reset and refusal");
    }

    private static void Main(string[] args)
    {
        if (args is ["--host-selection"]) {
            var temp = Directory.CreateTempSubdirectory("ugevr-host-selection-");
            try {
                var store = new OpenXRBindingStore(new ProfileStore(temp.FullName, "steam:1001"));
                store.Save(Touch, Global, Left, new("y/click", true));
                store.Save(OpenXRProfile.Index, Personal, Right, new("b/click", true));
                Console.WriteLine(store.CreateLaunchArgument("steam:1001"));
            }
            finally { temp.Delete(true); }
            return;
        }
        var inspect = Marshal.GetDelegateForFunctionPointer<Inspect>(
            NativeLibrary.GetExport(NativeLibrary.Load(args[0]), "InspectBindings"));
        if (args.Length == 3 && args[2] is "override" or "removed" or "reset") {
            Run(inspect, args[0], args[1], args[2]);
            return;
        }
        Check(args.Length == 1, "expected only the scripted fixture");
        var root = Directory.CreateTempSubdirectory("ugevr-bindings-");
        try { Run(inspect, args[0], root.FullName, "create"); }
        finally { root.Delete(true); }
    }
}
