using System;
using System.IO;
using System.Threading;
using BepInEx;

// Test fixture only. Keep out of injector packages.
[BepInPlugin("dev.ugevr.simulatedstall", "Simulated Stall", "1.0.0")]
public sealed class SimulatedStall : BaseUnityPlugin
{
    private string request;
    private int count;

    private void Awake()
    {
        var root = new DirectoryInfo(Paths.GameRootPath);
        var registry = Environment.GetEnvironmentVariable("VR_PATHREG_OVERRIDE");
        if (Environment.GetEnvironmentVariable("UGEVR_TEST_STALL") != "1" ||
            root.Parent == null || root.Parent.Name != "evidence" ||
            !File.Exists(registry) ||
            !Path.GetFullPath(registry).StartsWith(root.Parent.FullName + @"\openvr-", StringComparison.OrdinalIgnoreCase))
        {
            enabled = false;
            return;
        }
        request = Path.Combine(root.FullName, "stall-request");
        Logger.LogInfo("STALL armed");
    }

    private void LateUpdate()
    {
        if (!File.Exists(request)) return;
        File.Delete(request);
        Logger.LogInfo("STALL begin " + ++count);
        Thread.Sleep(750);
        Logger.LogInfo("STALL end " + count);
        if (count == 2) enabled = false;
    }
}
