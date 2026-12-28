using System;
using Ugevr;
using UnityEngine;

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

    partial void SelectFrameRuntime(string loader)
    {
        if (Environment.GetEnvironmentVariable("UGEVR_FRAME_STANDALONE") != "1") return;
        string requested = Environment.GetEnvironmentVariable("UGEVR_FRAME_RUNTIME") ?? "openvr";
        if (requested == "openvr" && loader == null) return;
        if (requested != "openxr" || loader == null)
            throw new InvalidOperationException("Frame runtime does not match the explicit OpenXR loader selection.");
        string id = Environment.GetEnvironmentVariable("UGEVR_FRAME_OPENXR_ID");
        string directory = Environment.GetEnvironmentVariable("UGEVR_SESSION_DIRECTORY");
        if (String.IsNullOrEmpty(id) || String.IsNullOrEmpty(directory))
            throw new InvalidOperationException("Missing Frame OpenXR reporting identity.");
        using (var process = System.Diagnostics.Process.GetCurrentProcess())
            frameOpenXr = new InjectorSession(id, directory, process.Id) { OpenXrFrame = true };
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
        near = EyeClipLimit.Select(false, false, Config.Bind("Rendering", "EyeNearClipLimitMeters", 0f,
            "Optional upper limit for the eye near clip in meters. Zero keeps the game's plane.").Value, out report);
        far = eyeFarClip == null ? 0 : eyeFarClip.Meters;
        if (ViewmodelPass.BuiltIn) return;
        viewport = CameraViewport.Parse(Config.Bind("Rendering", "CameraViewport", "",
            "Exact display,x,y,width,height for a single SRP scene camera.").Value,
            Config.Bind("Rendering", "CameraStack", "", "Optional camera stack.").Value);
        if (viewport == null || viewport.Stacked)
            throw new NotSupportedException("OpenXR SRP requires one CameraViewport without a stack.");
        BindCameraPasses();
        if (universal == null && highDefinition == null)
            throw new NotSupportedException("Select the matching URP or HDRP camera pass for OpenXR.");
        // These pipelines may resolve only color from an intermediate target.
        // Never describe a private D24 attachment as scene depth without proof.
        if (Array.Exists(Environment.GetCommandLineArgs(),
            arg => String.Equals(arg, "-ugevrDepth", StringComparison.OrdinalIgnoreCase)))
            throw new NotSupportedException("OpenXR matched depth requires a verified Built-in D24 eye target.");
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
                    if (source && originalFar != expectedFar && source.farClipPlane == expectedFar)
                        source.farClipPlane = originalFar;
                }
            }
        }

        public void Dispose() { if (hdrp != null) hdrp.Dispose(); }
    }

    void InitializeOpenXrNativeInputHost()
    {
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
        if (nativeInputHost != null) AttachInputControllers("openxr", null, true);
    }

    internal RigidPose PrepareOpenXrMotion(Camera camera, long selection, OpenXRStereo pair,
        TrackingOrigin calibration, double scale, bool tilt)
    {
        try
        {
            OpenXRD3D11Host.Status status;
            if (!openXR.Read(out status) || status.SessionState != 5) // XR_SESSION_STATE_FOCUSED
                SuspendMotion();
            else if (BeginMotion(camera, selection, pair.Id.Generation, calibration, scale))
            {
                if (liveXr != null)
                {
                    ActionPair sample;
                    bool changed;
                    if (openXrInputSource == null || !liveXr.Read(pair, motion.TwoHanded, out sample, out changed))
                    {
                        SuspendMotion();
                        return motionView.Anchor(CameraAnchor(camera));
                    }
                    if (changed)
                    {
                        SuspendMotion();
                        ControllerProfilePath = sample.Profile == 1 ? "/interaction_profiles/oculus/touch_controller"
                            : "/interaction_profiles/valve/index_controller";
                        ResolveControllerProfile("openxr", null);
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

    static RigidPose CameraAnchor(Camera camera)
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
        ActionPair snap;
        if (openXR != null && openXR.ActionRoute != null && openXR.ActionRoute.TryReadLatestSnapshot(out snap))
        {
            UpdateActionSource(snap);
        }
        else if (openXrInputSource != null)
        {
            openXrInputSource.Clear();
        }
        bool activeFocused = MotionFocused && openXR.LastPass == OpenXRD3D11Scheduler.Pass.Submitted;
        nativeInputHost.Tick(Time.unscaledDeltaTime, activeFocused, NativeInputSixDofFlags.None);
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
