using System;
using Ugevr;
using UnityEngine;
using Valve.VR;

public partial class Injector
{
    PortalModeHost portalMode;

    bool portalPauseReported, portalFrameCleared;

    bool PortalCovered() => !compositor.CanRenderScene() || system.ShouldApplicationPause() ||
        OpenVR.Overlay?.IsDashboardVisible() == true;

    void SuspendOpenVrPortal(string reason, bool resetSamples = true)
    {
        if (resetSamples) portalMode.Tracking.Pause();
        schedule.DropPose();
        // Do this once, outside a pending render callback. If Steam already
        // owns focus, defer until it hands the scene back to this application.
        if (!portalFrameCleared && (rendered != 0 || submittedPairs != 0) && compositor.CanRenderScene())
        {
            compositor.ClearLastSubmittedFrame();
            portalFrameCleared = true;
        }
        if (portalPauseReported) return;
        portalPauseReported = true;
        SuspendMotion();
        RestoreDesktopSuppressionSafely();
        frameTimeTracker.ResetVrPairClock();
        runtimePacing?.Suspend();
        renderActivity.Interrupt();
        poseCommands.CancelShortcut();
        ResetPanel();
        Logger.LogInfo("PORTAL_SUSPEND reason=" + reason + " frame=" + frameId);
    }

    bool AcceptOpenVrPortal(RigidPose head)
    {
        if (!portalMode.Tracking.Accept(portalMode, head, system.GetRawZeroPoseToStandingAbsoluteTrackingPose()))
        {
            SuspendOpenVrPortal("tracking_discontinuity", resetSamples: false);
            return false;
        }
        if (portalPauseReported)
        {
            portalPauseReported = portalFrameCleared = false;
            Logger.LogInfo("PORTAL_RESUME submitted=" + submittedPairs);
        }
        return true;
    }

    bool PortalFocusLost(NativeFrameDiagnostics diag) => portalMode != null &&
        PortalOpenVrTracking.FocusLost(diag.Status, diag.LeftSubmitError, diag.RightSubmitError);

    void BindPortalMode()
    {
        bool configured = Config.Bind("Rendering", PortalModeSettings.Mode, false,
            "Stereo parallax window anchored in tracking space. Restart required.").Value;
        if (!resolved.PortalRequested(configured)) return;
        portalMode = resolved.Portal((key, fallback) =>
            Config.Bind("Rendering", key, fallback, "Meters (0.05 to 100). Restart required.").Value,
            Config.Bind("Rendering", PortalModeSettings.Lock, PortalModeSettings.WorldLocked,
                "world-locked or recenter-on-command. Restart required.").Value);
    }

    PortalModeHost SelectPortal()
    {
        if (portalMode == null) return null;
        if (!resolved.AllowPortal(StereoQuad.Supported))
            throw new InvalidOperationException("No supported texture shader for the portal window.");
        return portalMode;
    }

    // Modern SRPs render the borrowed source through Camera.Render under the
    // coordinator, as on OpenVR. Retain the asset identity for XR lease checks
    // without requiring the older version-specific private-eye camera adapter.
    bool GeneralPortalPipeline => portalMode != null && !resolved.Pipeline.IsBuiltIn &&
        (viewport == null || !viewport.Stacked) && Application.unityVersion != SessionRoute.CameraUnityVersion;

    sealed class PortalPipeline : IOpenXRSrpEyes
    {
        readonly PipelineCapabilities pipeline;
        internal PortalPipeline(PipelineCapabilities pipeline) { this.pipeline = pipeline; }
        public bool Current => UnityPipelineAccess.IsCurrent(pipeline.Asset);
        public RenderPipelineKind Kind => pipeline.Kind;
        public void Dispose() { }
        public void BeginPair(RenderTexture left, RenderTexture right) =>
            throw new InvalidOperationException("Portal requires off-axis source views.");
        public Camera Draw(Camera source, Camera view, int index, StereoDrawFeatures features,
            StereoFrameExecutor frame, bool requestMotion = false) =>
            throw new InvalidOperationException("Portal requires off-axis source views.");
    }

    readonly RenderTexture[] predictedPortalTargets = new RenderTexture[2];

    partial void BindOpenXrPortal(ref DepthSettings depth)
    {
        BindPortalMode();
        // The final quad contains color only. Game depth and motion belong to the off-axis
        // source cameras and cannot be submitted as headset projection attachments.
        if (portalMode != null) depth = default;
    }

    partial void StartOpenXrPortal()
    {
        if (portalMode != null) openXR.Portal = RenderPredictedPortal;
    }

    partial void StopPredictedPortal()
    {
        portalMode?.Reset();
        displayTransitions.Reset();
    }

    bool RenderPredictedPortal(OpenXRPredictedCamera renderer, Camera camera, OpenXRStereo pair,
        RenderTexture left, RenderTexture right, bool flipY)
    {
        var portal = SelectPortal();
        var optics = new StereoOptics(new StereoOptics.Eye(pair.Left.EyeToHead, pair.Left.Frustum(1, 2)),
            new StereoOptics.Eye(pair.Right.EyeToHead, pair.Right.Frustum(1, 2)));
        var pass = new PortalEyes { owner = this, predicted = renderer, camera = camera,
            portal = portal, output = predictedPortalTargets, flipY = flipY };
        if (!pass.Prepare(pair.Head, optics))
        {
            ClearDisplay(left);
            ClearDisplay(right);
            return true;
        }

        predictedPortalTargets[0] = left;
        predictedPortalTargets[1] = right;
        try { return CaptureDisplay(ref pass, optics, pair.Head, overlaySettings.CaptureOverlayCanvases); }
        finally { predictedPortalTargets[0] = predictedPortalTargets[1] = null; }
    }

    struct PortalEyes : IStereoEyePass
    {
        internal OpenVrFrame pair;
        internal OpenXRPredictedCamera predicted;
        internal Injector owner;
        internal object asset;
        internal RenderTexture[] output;
        internal bool flipY;
        internal int hudRoots;
        internal PortalModeHost portal;
        internal Camera camera;
        Camera ui;
        Matrix4x4 uiProjection;
        internal CameraCurrentScope current;
        internal OverlayCanvasScope hud;
        internal PortalModeProjection.Eye left, right;

        internal bool Prepare(RigidPose head, StereoOptics optics)
        {
            portal.Track(head, owner.poseCommands.RecenterRevision);
            // Orthographic scenes keep their own projection and may have a negative
            // near clip. Only use the frustum test to reject crossing the window.
            float near = camera.orthographic ? .01f : camera.nearClipPlane;
            float far = camera.orthographic ? 100f : camera.farClipPlane;
            return portal.TryEye(head, optics[0].EyeToHead, near, far, out left) &&
                portal.TryEye(head, optics[1].EyeToHead, near, far, out right);
        }

        public bool Current => predicted != null ? predicted.PortalCurrent(camera) : pair.CheckCamera(true);

        public bool Draw(int index, RenderTexture target, StereoFrameExecutor frame)
        {
            hud?.ApplyEye(index);
            bool stacked = owner.viewport != null && owner.viewport.Stacked;
            var child = stacked ? owner.viewport.Viewmodel : null;
            if (stacked && !child) return false;
            portal.RenderEye(camera, target, index == 0 ? left : right, owner.unitsPerMeter, current,
                index, owner.srpCamera, asset, child, frame);
            if (!ReferenceEquals(ui, null)) portal.Ui.Render(camera, ui, uiProjection, target, current);
            return true;
        }

        void PrepareWorldUi()
        {
            if (hud == null || !hud.PortalWorldUi || hud.HasUi || !owner.resolved.Pipeline.IsBuiltIn ||
                (owner.viewport != null && owner.viewport.Stacked)) return;
            var candidate = portal.Ui.Find(camera);
            if (!candidate) return;
            double distance = PortalUiCamera.Distance(camera.projectionMatrix, portal.Width, portal.Height);
            uiProjection = candidate.projectionMatrix;
            double uiDistance = PortalUiCamera.Distance(uiProjection, portal.Width, portal.Height);
            if (!(uiDistance > 0 && distance > 0) ||
                !portal.FitEye(left, distance, camera, out var l) ||
                !portal.FitEye(right, distance, camera, out var r)) return;
            uiProjection[0,0] = (float)(2 * uiDistance / portal.Width);
            uiProjection[1,1] = (float)(2 * uiDistance / portal.Height);
            current.AllowUiCamera(candidate);
            ui = candidate;
            left = l;
            right = r;
        }

        internal bool Render(RenderTexture leftSource, RenderTexture rightSource, RigidPose desktop)
        {
            try
            {
                if (hud != null)
                {
                    if (!hud.CanBorrowWithoutMovingCamera())
                        throw new InvalidOperationException("The Portal camera is below a borrowed HUD root.");
                    hud.SetCommonHead(desktop);
                }
                PrepareWorldUi();
                // Off-axis source views are independent of headset-sized masks, VRS and XR layout.
                asset = owner.srpCamera?.SelectPair(leftSource, rightSource);
                using (var frame = new StereoFrameExecutor(owner.srpCoordinator, camera,
                    portal.GameEye(desktop, left, owner.unitsPerMeter), left.Frustum,
                    portal.GameEye(desktop, right, owner.unitsPerMeter), right.Frustum,
                    disableOcclusion: true, requireShadowBridge: true))
                    if (!frame.Execute(ref this, leftSource, rightSource)) return false;
                hud?.ValidateInactiveCanvases("after portal scene render");
                return true;
            }
            finally
            {
                hud?.Dispose();
                hud?.RebuildRestoredGeometry();
            }
        }
    }
}
