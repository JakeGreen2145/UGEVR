using System;
using System.Runtime.InteropServices;
using System.Threading;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

namespace Ugevr;

[BepInPlugin("org.ugevr.hostedstereo", "Hosted Stereo", "1.0.0")]
[BepInProcess("HostedCamera.exe")]
public sealed class StereoPlugin : BasePlugin
{
    static bool attempted;
    static Receiver receiver;
    static StereoRun run;
    static Action<string> report;
    static Guid invite;
    static Observer observer;

    public override void Load()
    {
        if (attempted) return;
        attempted = true;
        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("UGEVR_CHART_INVITE"), "N", out invite) ||
            invite == Guid.Empty || !string.Equals(Environment.GetEnvironmentVariable("UGEVR_CHART_DESKTOP"),
                Paths.ExecutablePath, StringComparison.OrdinalIgnoreCase) ||
            Environment.GetEnvironmentVariable("UGEVR_HOSTED_STEREO") != null ||
            Environment.GetEnvironmentVariable("UGEVR_HOSTED_PLAYER") != null ||
            Environment.GetEnvironmentVariable("UGEVR_CHART_STOP_ID") != null ||
            !OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            Application.unityVersion != "2019.4.31f1" || Application.productName != "Desktop Color Chart")
        {
            Log.LogInfo("CHART_RECEIVER inactive");
            return;
        }
        report = text => Log.LogInfo("HOST_STEREO " + text);
        observer = AddComponent<Observer>();
        if (!observer) throw new InvalidOperationException("Receiver registration failed");
        receiver = new Receiver(invite, text => Log.LogInfo($"CHART_RECEIVER {invite:N} {text}"));
    }

    internal static void Tick()
    {
        if (run?.Blocked == true) return;
        try { receiver?.Poll(); }
        catch (Exception error)
        {
            report("failed=receiver " + error);
            receiver.Dispose();
            receiver = null;
        }
        if (receiver?.Status == ChartWire.State.Starting && run == null)
            run = new StereoRun(report, invite.ToString("N"));
        if (run != null)
        {
            run.Detach = receiver == null || receiver.Drain;
            bool finished = run.Tick();
            if (finished || run.Blocked)
            {
                receiver?.Finished(finished && run.Clean);
                if (run.Blocked) { Interrupted(); return; }
                run = null;
            }
            else if (run.AtBarrier) receiver?.Submitted();
        }
        // A transport failure must not disable subsequent LateUpdate drain attempts.
        if (receiver == null && run != null) return;
        if (receiver == null || receiver.Done)
        {
            Interrupted();
            if (run == null && observer) UnityEngine.Object.Destroy(observer);
            return;
        }
        // The independent desktop exits after 480 updates. Pace only its opt-in
        // invitation, lease and post-drain observation windows.
        if (run == null || (run.AtBarrier && !run.Detach)) Thread.Sleep(100);
    }

    internal static void Interrupted()
    {
        receiver?.Dispose();
        receiver = null;
        run?.Interrupted();
    }

    public override bool Unload() => receiver == null && run == null;
}

public sealed class Observer : MonoBehaviour
{
    public Observer(IntPtr pointer) : base(pointer) { }
    public void LateUpdate() => StereoPlugin.Tick();
    public void OnDisable() => StereoPlugin.Interrupted();
    public void OnApplicationQuit() => StereoPlugin.Interrupted();
}
