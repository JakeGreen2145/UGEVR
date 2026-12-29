using System;
using Ugevr;
using UnityEngine;

namespace Ugevr
{
    internal sealed partial class OpenXRBuiltInOwner
    {
        internal Injector MotionOwner { get; set; }
        internal IntPtr MotionToken { get { return scheduler.ActionToken; } }

        partial void PrepareMotion(OpenXRStereo pair)
        {
            if (MotionOwner == null) return;
            OpenXRD3D11Host.Status status;
            bool focused = scheduler.Read(out status) && status.SessionState == 5;
            MotionOwner.PrepareOpenXrUi(pair, origin, focused, ref scale, ref retainTilt);
            eyes.UiOwner = MotionOwner;
            eyes.UiSelection = pumpToken;
            if (MotionOwner.OpenXrMotionEnabled)
                eyes.MotionAnchor = MotionOwner.PrepareOpenXrMotion(selection.Current, pumpToken, pair, origin, scale, retainTilt, focused);
        }

        partial void FinishMotion(OpenXRStereo pair)
        {
            if (MotionOwner == null) return;
            MotionOwner.ProtectWorld(left);
            MotionOwner.ProtectWorld(right);
            MotionOwner.DrawOpenXrPanel(pair, left, right);
        }
    }
}

public partial class Injector
{
    OpenXrNativeInputControllerSource openXrInputSource;
    OpenXrMotionRoute liveXr;
    internal IOpenXrHapticsOutput OpenXrHapticsOutput { get; set; }
    internal ISixDofPoseSource OpenXrSixDofPoseFeed { get; set; }

    InjectorSession frameOpenXr;
    ulong framePairs;
    bool frameRendering;

    partial void SelectFrameRuntime()
    {
        string id = resolved.FrameReportingId();
        if (id == null) return;
        using (var process = System.Diagnostics.Process.GetCurrentProcess())
            frameOpenXr = resolved.CreateReporter(process.Id, id);
        frameOpenXr.Callbacks = callbacks;
        frameOpenXr.UseBackgroundFiles();
    }

    partial void RecordFrameSubmission()
    {
        if (frameOpenXr == null) return;
        var target = frameOpenXr.EyeTarget;
        if (target == null || target.RecommendedWidth != openXR.EyeWidth || target.RecommendedHeight != openXR.EyeHeight)
            frameOpenXr.EyeTarget = new EyeTargetSize(openXR.EyeWidth, openXR.EyeHeight, "1", SystemInfo.maxTextureSize);
        ++framePairs;
    }

    partial void PublishFrameStatus(bool activePair, string error, bool closing)
    {
        if (frameOpenXr == null) return;
        if (error != null) frameOpenXr.InitializationError = error;
        bool force = closing || error != null || frameRendering != activePair;
        frameRendering = activePair;
        frameOpenXr.Publish(DateTime.UtcNow, Application.unityVersion, !closing, !closing && error == null && framePairs > 0,
            activePair, framePairs, force, submission.ConfirmedGeneration, submission.ConfirmedFrame);
        if (closing)
        {
            if (!frameOpenXr.Files.Flush(2000)) Logger.LogWarning("Frame OpenXR status write unconfirmed.");
            frameOpenXr = null;
        }
    }

    partial void BindOpenXrPipeline(ref IOpenXRSrpEyes pipeline, ref EyeClipLimits clips)
    {
        clips = BindEyeClips(null, false, out _);
        if (!resolved.Pipeline.Supported)
            throw new NotSupportedException("OpenXR render pipeline is unavailable or unsupported.");
        if (!resolved.Pipeline.IsBuiltIn || portalMode != null) viewport = BindViewport();
        if (resolved.Pipeline.IsBuiltIn) return;
        if (GeneralPortalPipeline)
        {
            pipeline = new PortalPipeline(resolved.Pipeline);
            return;
        }
        srpCamera = BindCameraPass();
        pipeline = new OpenXrSrpEyes(srpCamera);
    }

    void InitializeOpenXrNativeInputHost()
    {
        if (stopXR) return;
        StartOpenXrUi();
        if (stopXR) return;
        if (motion.Enabled || (motionModes.Automatic && !pairedActions))
            openXR.OnCameraRelease(SuspendMotion);
        if (!TryBeginNativeInput("openxr_resume_retry", out var routing)) return;
        StartOpenXrInput(routing);
    }

    void StartOpenXrInput(NativeInputRoutingConfig routing)
    {
        if (motion.Controls)
        {
            try { liveXr = xrMenuRoute ?? new OpenXrMotionRoute(openXR.MotionToken, motion.Haptics); }
            catch (Exception error) when (motionModes.Automatic &&
                (error is EntryPointNotFoundException || error is InvalidOperationException))
            {
                motion = motionModes.Resolve(false);
                resolved.Input(InputAdmission.NoActions, inputOptions);
                return;
            }
            OpenXrHapticsOutput = liveXr;
            OpenXrSixDofPoseFeed = liveXr.Poses;
            openXR.MotionOwner = this;
        }
        bool hasActionRoute = liveXr != null || (openXR != null && openXR.ActionRoute != null);
        var candidateSource = new OpenXrNativeInputControllerSource();
        var hapticsRouter = NativeInputHapticsWiring.TryCreateOpenXrRouter(
            inputOptions.Haptics, hasActionRoute, OpenXrHapticsOutput, Logger.LogInfo, Logger.LogWarning);
        var sixDofProvider = NativeInputSixDofWiring.TryCreateOpenXrProvider(
            inputOptions.Poses, hasActionRoute, OpenXrSixDofPoseFeed, Logger.LogInfo, Logger.LogWarning);
        StartInput(routing, candidateSource, hapticsRouter, sixDofProvider, hasActionRoute);
    }

    void StopOpenXrNativeInputHost(bool replacing)
    {
        CloseOpenXrUi(replacing);
        if (openXR != null) openXR.MotionOwner = null;
        if (replacing && liveXr == null)
        {
            openXrInputSource?.Clear();
            return;
        }
        ShutdownNativeInputHost(replacing ? "openxr_replace" : "openxr_stop");
        if (liveXr == null) return;
        liveXr = null;
        OpenXrHapticsOutput = null;
        OpenXrSixDofPoseFeed = null;
    }

    static string OpenXrProfile(ActionPair sample) => sample.Profile == 1
        ? "/interaction_profiles/oculus/touch_controller" : "/interaction_profiles/valve/index_controller";

    internal RigidPose PrepareOpenXrMotion(Camera camera, long selection, OpenXRStereo pair,
        TrackingOrigin calibration, double scale, bool tilt, bool focused)
    {
        try
        {
            if (!focused)
                SuspendMotion();
            else if (BeginMotion(camera, selection, pair.Id.Generation, calibration, scale))
            {
                if (liveXr != null)
                {
                    var sample = xrActions;
                    if (openXrInputSource == null || !xrActionsAvailable)
                    {
                        SuspendMotion();
                        return motionView.Anchor(CameraAnchor(camera));
                    }
                    if (xrProfilePending)
                    {
                        SuspendMotion();
                        ResolveControllerProfile(OpenXrProfile(sample));
                        ReportActiveInput();
                        xrProfilePending = false;
                    }
                    TickActionSource(true, sample, MotionFocused);
                }
                StepMotor(camera, pair.Head, calibration, scale);
            }
            return ComposeMotion(camera, CameraAnchor(camera), pair.Head, calibration, scale, tilt);
        }
        catch (Exception e) { RetireMotion(e); return CameraAnchor(camera); }
    }

    internal static RigidPose CameraAnchor(Camera camera)
    {
        return new RigidPose(Position(camera.transform.position), Rotation(camera.transform.rotation));
    }

    void TickOpenXrNativeInputHost()
    {
        if (liveXr != null) return;
        if (!HasActiveInput) return;
        ActionPair snap = default;
        bool sampled = openXR != null && openXR.ActionRoute != null && openXR.ActionRoute.TryReadLatestSnapshot(out snap);
        TickActionSource(sampled, snap, MotionFocused && openXR != null && openXR.LastPass == OpenXRD3D11Scheduler.Pass.Submitted);
    }

    void TickActionSource(bool sampled, ActionPair snap, bool focused)
    {
        if (sampled)
            openXrInputSource.UpdateFromActionValues(true, snap.DisplayTime,
                true, snap.Left.X, snap.Left.Y, snap.Left.Trigger, snap.Left.Squeeze, snap.Left.Primary,
                true, snap.Right.X, snap.Right.Y, snap.Right.Trigger, snap.Right.Squeeze, snap.Right.Primary);
        else openXrInputSource?.Clear();
        nativeInputHost.Tick(Time.unscaledDeltaTime, focused, NativeInputSixDofFlags.None);
    }
}
