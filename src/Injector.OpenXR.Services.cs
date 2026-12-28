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
    OpenXrDepthMotionRuntimeHost openXrDepthHost;

    InjectorSession frameOpenXr;
    ulong framePairs;
    bool frameRendering;

    partial void SelectFrameRuntime(string loader, string directory)
    {
        if (!RuntimeSettings.OptIn("UGEVR_FRAME_STANDALONE")) return;
        string requested = RuntimeSettings.Read("UGEVR_FRAME_RUNTIME") ?? "openvr";
        if (requested == "openvr" && loader == null) return;
        if (requested != "openxr" || loader == null)
            throw new InvalidOperationException("Frame runtime does not match the explicit OpenXR loader selection.");
        string id = RuntimeSettings.Read("UGEVR_FRAME_OPENXR_ID");
        if (String.IsNullOrEmpty(id) || String.IsNullOrEmpty(directory))
            throw new InvalidOperationException("Missing Frame OpenXR reporting identity.");
        using (var process = System.Diagnostics.Process.GetCurrentProcess())
            frameOpenXr = new InjectorSession(id, directory, process.Id) { OpenXrFrame = true, Callbacks = callbacks };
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
            activePair, framePairs, force, confirmedOpenXrGeneration, confirmedOpenXrFrame);
        if (closing)
        {
            if (!frameOpenXr.Files.Flush(2000)) Logger.LogWarning("Frame OpenXR status write unconfirmed.");
            frameOpenXr = null;
        }
    }

    partial void BindOpenXrPipeline(ref IOpenXRSrpEyes pipeline, ref float near, ref float far)
    {
        string report;
        near = EyeClipLimit.Select(null, false, Config.Bind("Rendering", "EyeNearClipLimitMeters", 0f,
            "Optional upper limit for the eye near clip in meters. Zero keeps the game's plane.").Value, out report);
        far = eyeFarClip == null ? 0 : eyeFarClip.Meters;
        if (ViewmodelPass.BuiltIn) return;
        viewport = BindViewport();
        if (viewport == null || viewport.Stacked)
            throw new NotSupportedException("OpenXR SRP requires one CameraViewport without a stack.");
        BindCameraPasses();
        if (universal == null && highDefinition == null)
            throw new NotSupportedException("Select the matching URP or HDRP camera pass for OpenXR.");
        pipeline = new OpenXrSrpEyes(universal, highDefinition);
    }

    partial void ValidateOpenXrHooks()
    {
        if (srpStereoReuse != null && !srpStereoReuse.ValidateOrDisposeOnPipelineSwap())
            srpStereoReuse = null;
    }

    sealed class OpenXrSrpEyes : IOpenXRSrpEyes
    {
        readonly UniversalCameraPass urp;
        readonly HighDefinitionCameraPass hdrp;
        readonly CameraState restore = new CameraState();
        readonly object asset;

        internal OpenXrSrpEyes(UniversalCameraPass universalPass, HighDefinitionCameraPass highDefinitionPass)
        {
            urp = universalPass;
            hdrp = highDefinitionPass;
            asset = urp != null ? urp.Select() : hdrp.SelectPair(null, null);
        }

        public bool Current { get { return UnityPipelineAccess.IsCurrent(asset); } }

        public void BeginPair(RenderTexture left, RenderTexture right)
        {
            if (!ReferenceEquals(asset, urp != null ? urp.Select() : hdrp.SelectPair(left, right)))
                throw new InvalidOperationException("OpenXR render pipeline changed.");
        }

        public void Draw(Camera source, Camera view, int index, HiddenAreaMeshPass mask,
            D3D11VrsCamera vrs, StereoFrameExecutor frame)
        {
            // URP needs the original AdditionalCameraData. HDRP copies it to
            // its two private history cameras. Both validate SRP begin/end.
            using (restore.Begin(source, null, CameraTransformRestoration.World, null, false))
            using (var near = new EyeNearClipScope(source, view.nearClipPlane, 1))
            {
                near.Apply();
                float originalFar = source.farClipPlane;
                float expectedFar = view.farClipPlane;
                var pass = (SrpCameraPass)urp ?? hdrp;
                pass.ExpectedOpenXrView = view;
                try
                {
                    if (originalFar != expectedFar) source.farClipPlane = expectedFar;
                    if (source.farClipPlane != expectedFar || source.nearClipPlane != view.nearClipPlane)
                        throw new InvalidOperationException("SRP camera rejected OpenXR eye clips.");
                    source.transform.position = view.transform.position;
                    source.transform.rotation = view.transform.rotation;
                    source.rect = view.rect;
                    source.targetTexture = view.targetTexture;
                    source.worldToCameraMatrix = view.worldToCameraMatrix;
                    source.projectionMatrix = view.projectionMatrix;
                    if (hdrp != null)
                    {
                        hdrp.Render(source, null, asset, index, frame, mask, vrs, view.projectionMatrix);
                        return;
                    }
                    using (var eye = frame.BeginEye(index, source))
                    {
                        using (mask == null ? default(HiddenAreaMeshPass.Scope) :
                            mask.Begin(source, view.targetTexture, index, HiddenAreaMeshPass.Pipeline.Universal))
                        using (vrs == null ? default(D3D11VrsCamera.Lease) : vrs.Begin(source, index, view.projectionMatrix))
                            urp.Render(source, null, asset);
                        if (eye.Active) eye.CommitLeftEyeIfAuthorized();
                    }
                }
                finally
                {
                    pass.ExpectedOpenXrView = null;
                    if (source && originalFar != expectedFar && source.farClipPlane == expectedFar)
                        source.farClipPlane = originalFar;
                }
            }
        }

        public void Dispose() { if (hdrp != null) hdrp.Dispose(); }
    }

    void InitializeOpenXrNativeInputHost()
    {
        if (stopXR) return;
        StartOpenXrUi();
        if (stopXR) return;
        if (motion.Enabled)
        {
            openXR.OnCameraRelease(SuspendMotion);
            if (motion.Controls)
            {
                liveXr = new OpenXrMotionRoute(openXR.MotionToken, motion.Haptics);
                OpenXrHapticsOutput = liveXr;
                OpenXrSixDofPoseFeed = liveXr.Poses;
            }
        }
        if (!TryBeginNativeInput("openxr_resume_retry", out var routing)) return;
        bool hasActionRoute = liveXr != null || (openXR != null && openXR.ActionRoute != null);
        var candidateSource = new OpenXrNativeInputControllerSource();
        var hapticsRouter = NativeInputHapticsWiring.TryCreateOpenXrRouter(
            motion.Haptics || inputOptions.Haptics, hasActionRoute, OpenXrHapticsOutput, Logger.LogInfo, Logger.LogWarning);
        var sixDofProvider = NativeInputSixDofWiring.TryCreateOpenXrProvider(
            liveXr != null || inputOptions.Poses, hasActionRoute, OpenXrSixDofPoseFeed, Logger.LogInfo, Logger.LogWarning);
        nativeInputHost = OpenXrNativeInputControllerSource.TryStartHost(
            routing,
            hasActionRoute,
            candidateSource,
            liveXr,
            hapticsRouter,
            sixDofProvider,
            Logger.LogInfo, Logger.LogWarning);
        openXrInputSource = nativeInputHost != null ? candidateSource : null;
        if (nativeInputHost != null) AttachInputControllers("openxr", null);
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
        openXrInputSource = null;
        if (liveXr == null) return;
        liveXr = null;
        OpenXrHapticsOutput = null;
        OpenXrSixDofPoseFeed = null;
    }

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
                        ControllerProfilePath = sample.Profile == 1 ? "/interaction_profiles/oculus/touch_controller"
                            : "/interaction_profiles/valve/index_controller";
                        ResolveControllerProfile("openxr", null);
                        xrProfilePending = false;
                    }
                    UpdateActionSource(sample);
                    nativeInputHost.Tick(Time.unscaledDeltaTime, MotionFocused, NativeInputSixDofFlags.None);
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

    void UpdateActionSource(ActionPair snap)
    {
        openXrInputSource.UpdateFromActionValues(true, snap.DisplayTime,
            true, snap.Left.X, snap.Left.Y, snap.Left.Trigger, snap.Left.Squeeze, snap.Left.Primary,
            true, snap.Right.X, snap.Right.Y, snap.Right.Trigger, snap.Right.Squeeze, snap.Right.Primary);
    }

    void TickOpenXrNativeInputHost()
    {
        if (liveXr != null) return;
        if (nativeInputHost == null || !nativeInputHost.Active) return;
        ActionPair snap = default;
        bool sampled = openXR != null && openXR.ActionRoute != null && openXR.ActionRoute.TryReadLatestSnapshot(out snap);
        TickActionSource(sampled, snap, MotionFocused && openXR != null && openXR.LastPass == OpenXRD3D11Scheduler.Pass.Submitted);
    }

    void TickActionSource(bool sampled, ActionPair snap, bool focused)
    {
        if (sampled) UpdateActionSource(snap);
        else openXrInputSource?.Clear();
        nativeInputHost.Tick(Time.unscaledDeltaTime, focused, NativeInputSixDofFlags.None);
    }

    void InitializeOpenXrDepthMotionHost()
    {
        if (openXrDepthHost != null) return;
        if (!OpenXrDepthMotionBridge.IsEnvOptInEnabled()) return;
        // Built-in D3D11 OpenXR does not yet expose a raw ID3D11Device* or
        // SpaceWarp extension negotiation to managed code; pass honest
        // prerequisites so TryStart fails closed with an explicit diagnostic.
        var prerequisites = new OpenXrDepthMotionPrerequisites
        {
            BackendApi = OpenXrDepthBackendApi.D3D11,
            NativeDevice = IntPtr.Zero,
            DepthExtensionEnabled = false,
            SpaceWarpExtensionEnabled = false,
            ExpectedWidth = 0u,
            ExpectedHeight = 0u,
            MinSceneDrawCalls = 2u,
        };
        openXrDepthHost = OpenXrDepthMotionRuntimeHost.TryStart(
            true,
            prerequisites,
            null,
            Logger.LogInfo, Logger.LogWarning);
    }

    void ShutdownOpenXrDepthMotionHost(string reason)
    {
        if (openXrDepthHost == null) return;
        if (openXrDepthHost.TryShutdown(1000u, reason) || !openXrDepthHost.Draining)
        {
            openXrDepthHost = null;
        }
    }
}
