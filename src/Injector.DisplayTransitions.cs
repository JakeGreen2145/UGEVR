using System;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

public partial class Injector
{
    DisplayTransitions displayTransitions;
    FlatDisplayStereo flatDisplay;

    void BindDisplayTransitions()
    {
        if (Config.Bind("UI", "EnableDisplayTransitions", false,
            "Opt-in F6 captured HUD toggle and F7 virtual flat game display in the Built-in OpenVR route.").Value)
            displayTransitions = new DisplayTransitions();
    }

    void ReadDisplayTransitionInput()
    {
        if (displayTransitions == null || !active || draining || quitting || pending != null ||
            !Application.isFocused || !ViewmodelPass.BuiltIn) return;
        if (overlaySettings.CaptureOverlayCanvases && KeyPressed(KeyCode.F6, "f6"))
        {
            displayTransitions.ToggleHud();
            Logger.LogInfo("DISPLAY_HUD visible=" + !displayTransitions.HudHidden);
        }
        if (!KeyPressed(KeyCode.F7, "f7")) return;
        if (!displayTransitions.ToggleFlat(SupportsFlatDisplay(cameras.Current)))
        {
            Logger.LogWarning("DISPLAY_FLAT refused: requires a compatible Built-in D3D11 desktop camera and default HUD placement and opacity.");
            return;
        }
        if (!displayTransitions.Flat) ReleaseFlatDisplay();
        Logger.LogInfo("DISPLAY_FLAT active=" + displayTransitions.Flat);
    }

    bool SupportsFlatDisplay(Camera camera)
    {
        if (srpCamera != null || !ViewmodelPass.BuiltIn ||
            SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 ||
            !CameraLifetime.DesktopCandidate(camera) || (viewport != null && viewport.Stacked) ||
            !DisplayTransitions.SupportsOverlayPresentation(quickHudPlacement ?? overlayPlacement) || overlaySettings.CaptureScreenCameraCanvases ||
            overlaySettings.OverlayAfterImageEffects || baseMotion != null || useDesktopJitter ||
            refineEyeView || refineEyePosition || rootEye != null || useEyeCullingMatrix ||
            eyeClips.FarMeters > 0 || eyeClips.NearMeters > 0 || outerTaa != null ||
            cameraTransformRestoration != CameraTransformRestoration.World ||
            !FlatDisplayStereo.Supported) return false;
        var rect = camera.rect;
        return camera.pixelWidth > 0 && camera.pixelHeight > 0 &&
            rect.x == 0 && rect.y == 0 && rect.width == 1 && rect.height == 1;
    }

    void ResetDisplayTransitions()
    {
        if (displayTransitions != null) displayTransitions.Reset();
        ReleaseFlatDisplay();
    }

    void ReleaseFlatDisplay()
    {
        var owned = flatDisplay;
        flatDisplay = null;
        if (owned != null) owned.Dispose();
    }

    bool TryRenderDisplay(Camera camera, long selection, RigidPose head, bool captureHud)
    {
        var portal = SelectPortal();
        if (portal == null)
        {
            if (displayTransitions == null || !displayTransitions.Flat) return false;
            if (!SupportsFlatDisplay(camera))
            {
                displayTransitions.LeaveFlat();
                ReleaseFlatDisplay();
                Logger.LogWarning("DISPLAY_FLAT left: the selected camera is no longer compatible.");
                return false;
            }
        }

        var pair = new OpenVrFrame(this, selection);
        var optics = new StereoOptics(system);
        RestoreStereoCamera();
        var pass = new PortalEyes { pair = pair, camera = camera, portal = portal };
        portal?.Track(head, poseCommands.RecenterRevision);
        float near = camera.nearClipPlane, far = camera.farClipPlane;
        if (portal != null && (!portal.TryEye(head, optics[0].EyeToHead, near, far, out pass.left) ||
                               !portal.TryEye(head, optics[1].EyeToHead, near, far, out pass.right)))
        {
            if (!DisplayCurrent(pair)) return true;
            ClearDisplay(eyes[0]);
            ClearDisplay(eyes[1]);
        }
        else if (!CaptureDisplay(ref pass, optics, head, captureHud)) return true;

        var untimed = default(StereoFrameWork);
        if (TryQueueStereoPair(pair, optics, head, false, false, ref untimed))
            PresentDesktop(pair.Generation, pair.Number);
        return true;
    }

    bool DisplayCurrent(OpenVrFrame pair) =>
        pair.CheckCamera(true) && CheckTargets(false) && WaitedTargetsCurrent();

    bool CaptureDisplay(ref PortalEyes pass, StereoOptics optics, RigidPose head, bool captureHud)
    {
        var camera = pass.camera;
        var portal = pass.portal;
        double aspect = portal == null ? (double)camera.pixelWidth / camera.pixelHeight : portal.Width / portal.Height;
        FlatDisplayCapture.Fit(aspect, eyes[0].width, eyes[0].height, out int width, out int height);
        RenderTexture left = null, right = null;
        try
        {
            left = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            ClearDisplay(left);
            if (portal != null)
            {
                right = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
                ClearDisplay(right);
            }
            bool rendered = true;
            using var restore = new RenderTargetScope(pushMatrix: false);
            var current = pass.current = new CameraCurrentScope(camera, restoreBorrowedCameraCurrent);
            using (var rectBuffer = captureHud ? overlayRects.Begin() : null)
            using (current)
            {
                if (current.Conflict) throw new InvalidOperationException("Display camera context conflict: " + current.Outcome);
                var desktop = new RigidPose(Position(camera.transform.position), Rotation(camera.transform.rotation));
                pass.hud = captureHud ? new OverlayCanvasScope(camera, unitsPerMeter, overlaySettings.OverlayPlaneMeters,
                    overlaySettings.IncludeOverlayLayers, overlaySettings.OverlayWidthMeters, false, null, false,
                    NativeUiStateDiagnostics.DefaultRendererLimit, UiPanelClipping.None, null, false, rectBuffer) : null;
                if (portal == null) FlatDisplayCapture.Render(camera, left, pass.hud, desktop, current);
                else
                {
                    rendered = pass.Render(left, right, desktop);
                    if (pass.hud != null && pass.hud.RestorationConflicts != 0)
                        throw new InvalidOperationException("Portal HUD restoration conflict: " + pass.hud.RestorationError);
                }
            }
            if (current.Conflict) throw new InvalidOperationException("Display camera context conflict: " + current.Outcome);
            if (!rendered && pass.pair.Running) phase = 0;
            if (!rendered || !DisplayCurrent(pass.pair))
            {
                if (portal == null && !cameras.Valid(pass.pair.Selection)) Report("FLAT_CAMERA_CHANGED_DURING_CAPTURE");
                return false;
            }
            if (!left || !left.IsCreated() || (portal != null && (!right || !right.IsCreated())))
                throw new InvalidOperationException("Display capture lost a temporary target.");
            if (flatDisplay == null) flatDisplay = new FlatDisplayStereo();
            if (portal == null) flatDisplay.Draw(left, eyes, optics);
            else flatDisplay.Draw(left, right, eyes, optics, head, portal.Window, portal.Width * .5, portal.Height * .5);
            return true;
        }
        finally
        {
            try { if (right) RenderTexture.ReleaseTemporary(right); }
            finally { if (left) RenderTexture.ReleaseTemporary(left); }
        }
    }

    static void ClearDisplay(RenderTexture target)
    {
        if (!target || !target.IsCreated()) throw new InvalidOperationException("Display render target unavailable.");
        using (new RenderTargetScope(pushMatrix: false))
        {
            RenderTexture.active = target;
            GL.sRGBWrite = target.sRGB;
            GL.Clear(true, true, Color.black);
        }
    }
}
