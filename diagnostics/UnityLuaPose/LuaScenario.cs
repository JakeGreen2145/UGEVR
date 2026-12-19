using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using UGEVR.Examples;
using UGEVR.Pose;

public static class LuaScenario
{
    const string FileName = "adjusted-height.lua";
    const string Lf = "0541358cc117cbc47fd36fc27ee0c6598aadc60570fe27671bdd7bf5670cb3c5";
    const string CrLf = "10fc9b46b3d7fbe2479d0f0e95424badecaa02c4f04c9abcd224cb577cfeef68";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr LoadLibraryExW(string file, IntPtr reserved, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern uint GetModuleFileNameW(IntPtr module, StringBuilder path, int capacity);

    static void Require(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException(step);
    }

    static string Digest(byte[] bytes)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }

    static void Sample(FrameOwner owner, LuaPose client, ulong frame, double y, Action<string> log, ulong epoch = 7)
    {
        int status = owner.Publish(epoch, frame, y);
        ulong generation, observed;
        double value;
        string error;
        var read = client.Read(out generation, out observed, out value, out error);
        Require(status == 0 && owner.Code == 0 && read == PoseStatus.Ok, "delivery " + error);
        log(String.Format(CultureInfo.InvariantCulture, "sample {0} {1} {2:R} ns={3}",
            generation, observed, value, owner.Host.LastCallbackNanoseconds));
    }

    public static void Run(string directory, Action<string> log)
    {
        // Application.dataPath may use forward slashes even on Windows.
        directory = Path.GetFullPath(directory.Replace('/', Path.DirectorySeparatorChar));
        Require(IntPtr.Size == 8 && typeof(FrameOwner).Assembly != typeof(LuaPose).Assembly,
                "expected x64 external consumer");
        foreach (string dll in new[] { "openvr_api.dll", "UnityVRRenderBridge.dll", "UGEVRLuaPose.dll" })
        {
            string path = Path.GetFullPath(Path.Combine(directory, dll));
            IntPtr module = LoadLibraryExW(path, IntPtr.Zero, 8);
            var loaded = new StringBuilder(1024);
            Require(module != IntPtr.Zero && GetModuleFileNameW(module, loaded, loaded.Capacity) > 0 &&
                    String.Equals(path, loaded.ToString(), StringComparison.OrdinalIgnoreCase), dll);
            log("module " + dll + " " + Digest(File.ReadAllBytes(path)));
        }
        byte[] source = File.ReadAllBytes(Path.Combine(directory, FileName));
        string pin = Digest(source);
        Require(pin == Lf || pin == CrLf, "unreviewed fixture bytes");
        log("approved " + pin);
        string root = Path.Combine(directory, "profile");
        Require(!Directory.Exists(root), "unexpected profile");
        Directory.CreateDirectory(root);
        var owner = new FrameOwner();
        var host = owner.Host;
        LuaPose active = null, retired = null;
        try
        {
            string error;
            byte[] changed = (byte[])source.Clone();
            changed[0]++;
            var status = LuaPose.TriggerWithSettings(host, "demo", FileName, changed, pin, root, out active, out error);
            Require(status == PoseStatus.Invalid && active == null && Directory.GetFiles(root).Length == 0,
                    "stale approval");
            log("changed=" + status);
            status = LuaPose.TriggerWithSettings(host, "demo", FileName, source, pin, root, out active, out error);
            Require(status == PoseStatus.Ok, "trigger " + error);
            Sample(owner, active, 42, 1.5, log);
            var chosen = new LuaSettings(true, 150, 250);
            Require(active.SaveSettings(chosen, out error) == PoseStatus.Ok, "save " + error);
            Sample(owner, active, 43, 1.5, log);
            string[] files = Directory.GetFiles(root);
            Require(files.Length == 1, "unexpected settings artifacts");
            string yaml = files[0];
            log("saved " + Path.GetFileName(yaml) + " " + Digest(File.ReadAllBytes(yaml)));

            retired = active;
            status = retired.ReloadTrusted(source, pin, out active, out error);
            Require(status == PoseStatus.Ok, "reload " + error);
            log("reload=" + status + " retired=" + retired.SaveSettings(chosen, out error));
            Sample(owner, active, 44, 2, log);
            Require(active.Disable() == PoseStatus.Ok, "disable");
            status = LuaPose.TriggerWithSettings(host, "other", FileName, source, pin, root, out active, out error);
            Require(status == PoseStatus.Ok, "other profile " + error);
            Sample(owner, active, 45, 2, log);
            Require(active.Disable() == PoseStatus.Ok, "switch back");
            status = LuaPose.TriggerWithSettings(host, "demo", FileName, source, pin, root, out active, out error);
            Require(status == PoseStatus.Ok, "restore " + error);
            Sample(owner, active, 46, 1, log);

            int failed = owner.Publish(8, 1, 1);
            ulong generation, frame;
            double value;
            status = active.Read(out generation, out frame, out value, out error);
            Require(error != null && error.Contains("demo/" + FileName) && error.Contains(pin.ToUpperInvariant()) &&
                    error.Contains("generation changed"), "missing generation diagnostic");
            log("generation=" + generation + " frame=" + frame + " host=" + failed + " client=" +
                owner.Code + " read=" + status + " save=" + active.SaveSettings(chosen, out error));
            retired = active;
            status = LuaPose.TriggerWithSettings(host, "demo", FileName, source, pin, root, out active, out error);
            Require(status == PoseStatus.Ok, "replacement " + error);
            log("oldStop=" + retired.Disable());
            Sample(owner, active, 2, 1.5, log, 8);
            owner.Close();
            log("closed stop=" + active.Disable() + " restart=" +
                LuaPose.TriggerWithSettings(host, "demo", FileName, source, pin, root, out active, out error));
            File.Delete(yaml);
            Directory.Delete(root);
            log("cleanup ok");
        }
        finally
        {
            owner.Close();
            if (active != null) active.Disable();
            if (retired != null) retired.Disable();
        }
    }

#if OFFLINE
    public static void Main()
    {
        Run(AppDomain.CurrentDomain.BaseDirectory, Console.WriteLine);
    }
#endif
}
