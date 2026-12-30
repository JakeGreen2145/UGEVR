using System;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    StereoSubmission submission;
    partial void InitializeFrameStereoRoutes();
    partial void DisposeFrameStereoRoutes();
    partial void CaptureAgentPair(ulong generationId, ulong frameId);
    partial void StartAgentXr();
    partial void StopAgentContext();

    // Standalone owners need the coordinator at construction. OpenVR attaches
    // it once the compositor is ready and reacquires it on component resume.
    void StartFrameServices(Action startInput)
    {
        if (!openXRRequested)
        {
            InitializeFrameStereoRoutes();
            InitializeSrpCoordinator();
        }
        InitializePerformancePresets();
        startInput();
        if (resolved.Route.Name != SessionRoute.V5) StartD3D11Vrs();
    }

    void QueueStereoPair(ulong owner, ulong number, ref StereoFrameWork work, long displayTime = 0)
    {
        submission.Schedule(owner, number, displayTime);
        work.Submitted();
    }

    void BindStandalonePresentation()
    {
        BindRuntimePacing();
        BindDesktopSuppression();
        InitializeSrpCoordinator();
    }

    HiddenAreaMeshPass BindHiddenArea()
    {
        bool requested = Config.Bind("Rendering", "HiddenAreaMesh", true,
            "Pre-fill depth in lens-hidden regions when the runtime supplies an occlusion mesh. Restart required.").Value;
        resolved.BindHiddenArea(requested);
        return new HiddenAreaMeshPass(openXRRequested, resolved.HiddenArea,
            message => Logger.LogInfo(message), resolved.Pipeline.Kind)
        {
            ReportAvailability = resolved.ReportHiddenArea
        };
    }

    void BindDesktopSuppression(bool? profile = null)
    {
        desktopSuppression = DesktopRenderSuppression.Bind((section, key, fallback, description) =>
            Config.Bind(section, key, fallback, description).Value, profile);
#if UGEVR_LEGACY_UNITY
        resolved.Record(SessionFeature.Desktop, desktopSuppression != null, false, "player_loop_unavailable");
        desktopSuppression = null;
#else
        resolved.Record(SessionFeature.Desktop, desktopSuppression != null, true, null);
#endif
    }

    void BindRuntimePacing(bool steadyState = true, int waitMs = 0, Action<bool> ownership = null)
    {
        bool automatic = Config.Bind("Rendering", "RuntimePacing", true,
            "Release desktop VSync and frame cap during stereo submission. OpenVR requires steady-state tracking unless explicitly requested.").Value;
        if (resolved.Pacing(steadyState, automatic))
            runtimePacing = new RuntimePacing(waitMs,
                () => Application.targetFrameRate, value => Application.targetFrameRate = value,
                () => QualitySettings.vSyncCount, value => QualitySettings.vSyncCount = value,
                ownership, reacquireOnForeignEdit: resolved.FrameArm64);
    }

    bool CommitStereoPair(ulong owner, ulong frame)
    {
        long displayTime;
        if (!submission.TryCommit(owner, frame, out displayTime)) return false;
        ObserveVrPair(displayTime);
        CaptureAgentPair(owner, frame);
        return true;
    }

    void RetireFrameServices()
    {
        submission = default(StereoSubmission);
        if (!openXRRequested) DisposeFrameStereoRoutes();
        try { DisposePerformancePresets(); }
        finally
        {
            try { StopD3D11Vrs(); }
            catch (Exception error) { Logger.LogError("VRS shutdown failed: " + error); }
            RestoreDesktopSuppressionSafely();
            frameTimeTracker.ResetVrPairClock();
            ReleasePacing();
        }
    }

    // Update can be skipped. Restore before camera ranking and CopyFrom.
    void PrepareDesktop()
    {
        if (desktopSuppression != null) desktopSuppression.BeforeUpdate();
        if (runtimePacing != null && runtimePacing.Observe())
            Logger.LogWarning("Runtime pacing yielded to a game edit until VR is re-enabled.");
    }
}
