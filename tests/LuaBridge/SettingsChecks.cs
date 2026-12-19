using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using UGEVR.Examples;
using UGEVR.Pose;

static class SettingsChecks
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool CreateHardLink(string alias, string target, IntPtr security);

    static void Check(bool ok, string step)
    {
        if (!ok) throw new Exception("settings: " + step);
    }

    static void Sample(FrameOwner owner, LuaPose client, ulong frame, double expected)
    {
        ulong generation, observed;
        double result;
        string message;
        Check(owner.Publish(1, frame, 1.5) == 0 &&
              client.Read(out generation, out observed, out result, out message) == PoseStatus.Ok &&
              observed == frame && result == expected, "frame " + frame);
    }

    static string Digest(byte[] source)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(source)).Replace("-", "");
    }

    public static void Run(string example)
    {
        byte[] source = File.ReadAllBytes(example);
        string digest = Digest(source);
        Check(digest == "0541358CC117CBC47FD36FC27EE0C6598AADC60570FE27671BDD7BF5670CB3C5" ||
              digest == "10FC9B46B3D7FBE2479D0F0E95424BADECAA02C4F04C9ABCD224CB577CFEEF68", "example pin");
        const string file = "adjusted-height.lua";
        string root = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(example),
            @"..\..\build\LuaPose\" + Guid.NewGuid().ToString("N"))).FullName;
        var owner = new FrameOwner();
        var host = owner.Host;
        LuaPose client, next;
        string error;
        var chosen = new LuaSettings(true, 150, 250);
        var alternate = new LuaSettings(false, 200, -500);

        foreach (string profile in new[] {"..", "../outside", @"a\b", "a:b", "trailing.", "a~1"})
            Check(LuaPose.TriggerWithSettings(host, profile, file, source, digest, root, out client, out error)
                  == PoseStatus.Invalid, "invalid label");
        foreach (string badRoot in new[] {".", root + @"\..", root + @"\.", root + ":stream"})
            Check(LuaPose.TriggerWithSettings(host, "demo", file, source, digest, badRoot, out client, out error)
                  == PoseStatus.Invalid, "invalid directory");
        Check(LuaPose.TriggerWithSettings(host, "demo", file, source, "wrong", root, out client, out error)
              == PoseStatus.Invalid && Directory.GetFiles(root).Length == 0, "no approval");
        Check(LuaPose.TriggerWithSettings(host, "demo", file, source, digest, root, out client, out error)
              == PoseStatus.Ok && client.Settings.GainPercent == 100, "defaults " + error);
        Sample(owner, client, 1, 1.5);
        PoseStatus wrongThread = PoseStatus.Ok;
        var worker = new Thread(new ThreadStart(delegate {
            string why;
            wrongThread = client.SaveSettings(chosen, out why);
        }));
        worker.Start();
        Check(worker.Join(3000) && wrongThread == PoseStatus.WrongThread, "thread");
        Check(client.SaveSettings(chosen, out error) == PoseStatus.Ok, "save " + error);
        Sample(owner, client, 2, -2);
        string path = Directory.GetFiles(root, "*.yaml")[0];
        string saved = File.ReadAllText(path);
        Check(saved.Contains("invert: true\ngain_percent: 150\noffset_mm: 250\n"), "typed YAML");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Check(client.SaveSettings(alternate, out error) == PoseStatus.Invalid && error.Contains("commit failed"),
                  "denied replace " + error);
        Check(File.ReadAllText(path) == saved && Directory.GetFiles(root).Length == 1, "failed write cleanup");
        Sample(owner, client, 3, -2);
        Check(client.ReloadTrusted(source, digest, out next, out error) == PoseStatus.Ok, "reload");
        Check(client.SaveSettings(alternate, out error) == PoseStatus.Stopped && client.Settings == null, "old grant");
        Sample(owner, next, 4, -2);
        Check(next.SaveSettings(alternate, out error) == PoseStatus.Ok, "replace");
        Sample(owner, next, 5, 2.5);
        Check(next.Disable() == PoseStatus.Ok && next.SaveSettings(chosen, out error) == PoseStatus.Stopped,
              "revocation");
        Check(LuaPose.TriggerWithSettings(host, "Demo", file, source, digest, root, out client, out error)
              == PoseStatus.Ok, "distinct profile");
        Sample(owner, client, 6, 1.5);
        Check(client.Disable() == PoseStatus.Ok, "switch profile");
        Check(LuaPose.TriggerWithSettings(host, "demo", file, source, digest, root, out client, out error)
              == PoseStatus.Ok, "restore");
        Sample(owner, client, 7, 2.5);
        var other = Encoding.ASCII.GetBytes("return function() return 0 end");
        Check(client.ReloadTrusted(other, Digest(other), out next, out error) == PoseStatus.Invalid &&
              next == null && client.SaveSettings(chosen, out error) == PoseStatus.Stopped, "changed source");
        Check(LuaPose.TriggerWithSettings(host, "demo", file, other, Digest(other), root, out client, out error)
              == PoseStatus.Invalid, "previous pin");
        string alias = path + ".alias";
        Check(CreateHardLink(alias, path, IntPtr.Zero), "hardlink fixture");
        Check(LuaPose.TriggerWithSettings(host, "demo", file, source, digest, root, out client, out error)
              == PoseStatus.Invalid, "hardlink refused");
        File.Delete(alias);
        foreach (var bad in new[] {
            saved.Replace("version: 1", "version: 2"), saved.Replace("demo/", "Demo/"),
            saved.Replace("true", "*alias"), saved.Replace("true", "\"true\""),
            saved.Replace("150", "401"), saved.Replace("250", "-2001"), saved.Replace("150", "1.5"),
            saved + "invert: false\n", saved + "unknown: 3\n", new string('x', 513) })
        {
            File.WriteAllText(path, bad, Encoding.ASCII);
            Check(LuaPose.TriggerWithSettings(host, "demo", file, source, digest, root, out client, out error)
                  == PoseStatus.Invalid && client == null && File.ReadAllText(path) == bad, "reject invalid YAML");
        }
        File.WriteAllText(path, saved, Encoding.ASCII);
        Check(LuaPose.TriggerWithSettings(host, "demo", file, source, digest, root, out client, out error)
              == PoseStatus.Ok, "reopen");
        File.WriteAllText(path, saved.Replace("150", "140"), Encoding.ASCII);
        Check(client.SaveSettings(alternate, out error) == PoseStatus.Invalid && File.ReadAllText(path).Contains("140"),
              "concurrent edit");
        Check(client.Disable() == PoseStatus.Ok, "done");
        var mutate = Encoding.ASCII.GetBytes(
            "return function(read,s) local gain=s.gain_percent s.gain_percent=999 return gain end");
        Check(LuaPose.TriggerWithSettings(host, "demo", "copy.lua", mutate, Digest(mutate), root,
              out client, out error) == PoseStatus.Ok, "independent script");
        Sample(owner, client, 8, 100);
        Sample(owner, client, 9, 100);
        Check(owner.Publish(2, 1, 1) == (int)PoseStatus.CallbackFailed &&
              client.SaveSettings(chosen, out error) == PoseStatus.CallbackFailed &&
              Directory.GetFiles(root).Length == 1, "no write after callback retirement");
        Check(client.Disable() == PoseStatus.Ok, "release retired client");
        Check(LuaPose.TriggerTrusted(host, "demo", file, other, Digest(other), out client, out error)
              == PoseStatus.Ok && client.Settings == null &&
              client.SaveSettings(chosen, out error) == PoseStatus.Unsupported, "persistence requires opt-in");
        Check(client.Disable() == PoseStatus.Ok, "release ordinary registration");
        owner.Close();
        File.Delete(path);
        Directory.Delete(root);
        Console.WriteLine("Lua settings lifecycle passed");
    }
}
