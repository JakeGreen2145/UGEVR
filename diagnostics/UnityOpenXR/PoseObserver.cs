using System;
using System.Globalization;
using BepInEx;
using BepInEx.Bootstrap;
using Ugevr;
using UGEVR.Pose;
using UnityEngine;

// Compiled separately against the packaged injector. No reflection or private pump.
[BepInPlugin("dev.codex.ugevr.poseobserver", "UGEVR SDK observer", "1.0.0")]
[BepInDependency("dev.codex.unityvrinjector")]
public sealed class PoseObserver : BaseUnityPlugin
{
    Injector injector;
    OpenVrPoseHost host;
    PoseClient client;
    PoseBorrow previous;

    void Awake()
    {
        injector = (Injector)Chainloader.PluginInfos["dev.codex.unityvrinjector"].Instance;
        host = injector.PoseHost;
        var status = OpenVrPoseRegistration.Attach(host, Receive, out client);
        Debug.Log("SDK_POSE attach=" + status);
    }

    void Receive(PoseBorrow borrow)
    {
        HeadPose pose;
        if ((previous != null && previous.TryRead(out pose) != PoseStatus.Expired) ||
            borrow.TryRead(out pose) != PoseStatus.Ok || client.Stop() != PoseStatus.Busy)
            throw new InvalidOperationException("Pose callback lifetime");
        previous = borrow;
        Debug.Log(String.Format(CultureInfo.InvariantCulture,
            "SDK_POSE {0} {1} {2:R} {3:R} {4:R} {5:R} {6:R} {7:R} {8:R}",
            pose.Generation, pose.Frame, pose.X, pose.Y, pose.Z, pose.Qx, pose.Qy, pose.Qz, pose.Qw));
    }

    void Update()
    {
        // The existing observer disables the injector after the eighth pair.
        if (client == null || injector.PoseHost != null) return;
        HeadPose copy;
        PoseClient rejected;
        var expiry = previous.TryRead(out copy);
        var stop = client.Stop();
        var restart = OpenVrPoseRegistration.Attach(host, Receive, out rejected);
        if (rejected != null) rejected.Stop();
        Debug.Log("SDK_POSE final=" + expiry + " stop=" + stop + " restart=" + restart);
        client = null;
    }

    void OnDestroy()
    {
        if (client != null) client.Stop();
    }
}
