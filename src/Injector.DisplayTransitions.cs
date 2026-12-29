using System;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

public partial class Injector
{
    readonly DisplayTransitions displayTransitions = new DisplayTransitions();
    bool displayShortcuts;

    void BindDisplayTransitions()
    {
        displayShortcuts = Config.Bind("UI", "EnableDisplayTransitions", false,
            "Opt-in F6 captured HUD toggle and F7 virtual flat game display in the Built-in OpenVR route.").Value;
    }

    void ReadDisplayTransitionInput()
    {
        if (!displayShortcuts || !active || draining || quitting || pending != null ||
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
        Logger.LogInfo("DISPLAY_FLAT active=" + displayTransitions.Flat);
    }

    bool SupportsFlatDisplay(Camera camera)
    {
        if (srpCamera != null || !ViewmodelPass.BuiltIn ||
            SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 ||
            !CameraLifetime.DesktopCandidate(camera) || (viewport != null && viewport.Stacked) ||
            !DisplayTransitions.SupportsOverlayPresentation(quickHudPlacement) || overlayOpacity != 1 || overlaySettings.CaptureScreenCameraCanvases ||
            overlaySettings.OverlayAfterImageEffects || baseMotion != null || useDesktopJitter ||
            refineEyeView || refineEyePosition || rootEye != null || useEyeCullingMatrix ||
            eyeClips.FarMeters > 0 || eyeClips.NearMeters > 0 || outerTaa != null ||
            cameraTransformRestoration != CameraTransformRestoration.World ||
            !FlatDisplayStereo.Supported) return false;
        var rect = camera.rect;
        return camera.pixelWidth > 0 && camera.pixelHeight > 0 &&
            rect.x == 0 && rect.y == 0 && rect.width == 1 && rect.height == 1;
    }

    bool TryRenderDisplay(Camera camera, long selection, RigidPose head, bool captureHud)
    {
        var portal = SelectPortal();
        if (portal == null)
        {
            if (!displayTransitions.Flat) return false;
            if (!SupportsFlatDisplay(camera))
            {
                displayTransitions.LeaveFlat();
                Logger.LogWarning("DISPLAY_FLAT left: the selected camera is no longer compatible.");
                return false;
            }
        }

        bool capturePortal = portal != null && capturesEnabled && session.Available &&
            System.IO.File.Exists(captureRequestPath) && PortalWriterReady();
        var pair = new OpenVrFrame(this, selection);
        var optics = new StereoOptics(system);
        RestoreStereoCamera();
        var pass = new PortalEyes { owner = this, output = eyes, pair = pair, camera = camera, portal = portal };
        if (portal != null && !pass.Prepare(head, optics))
        {
            if (!DisplayCurrent(pair)) return true;
            ClearDisplay(eyes[0]);
            ClearDisplay(eyes[1]);
        }
        else if (!CaptureDisplay(ref pass, optics, head, captureHud)) return true;

        // Steam can take scene focus during either camera render.
        if (portal != null && PortalCovered())
        {
            SuspendOpenVrPortal("dashboard_during_render");
            return true;
        }
        var untimed = default(StereoFrameWork);
        if (TryQueueStereoPair(pair, optics, head, capturePortal, false, ref untimed))
        {
            if (capturePortal) CapturePortalOutput(head, portal, pass);
            PresentDesktop(pair.Generation, pair.Number);
            if (portal != null && ReportDue())
                Report("VR_FRAME portal=1 rendered=" + rendered + " submitted=" + submittedPairs +
                    " frame=" + frameId + " generation=" + generation + " uiOverlayRoots=" + pass.hudRoots +
                    " orthographic=" + (camera.orthographic ? 1 : 0));
        }
        return true;
    }

    bool DisplayCurrent(OpenVrFrame pair) =>
        pair.CheckCamera(true) && CheckTargets(false) && WaitedTargetsCurrent();

    bool CaptureDisplay(ref PortalEyes pass, StereoOptics optics, RigidPose head, bool captureHud)
    {
        var camera = pass.camera;
        var portal = pass.portal;
        var output = pass.output;
        bool stereo = portal != null && !camera.orthographic;
        double aspect = stereo ? portal.Width / portal.Height : (double)camera.pixelWidth / camera.pixelHeight;
        int maxWidth = output[0].width, maxHeight = output[0].height;
        if (portal != null)
        {
            var l = optics[0].Frustum(1, 100);
            var r = optics[1].Frustum(1, 100);
            maxWidth = FlatDisplayCapture.PortalExtent(maxWidth, portal.Width, portal.Distance,
                Math.Min(l.Right - l.Left, r.Right - r.Left));
            maxHeight = FlatDisplayCapture.PortalExtent(maxHeight, portal.Height, portal.Distance,
                Math.Min(l.Top - l.Bottom, r.Top - r.Bottom));
        }
        FlatDisplayCapture.Fit(aspect, maxWidth, maxHeight, out int width, out int height);
        RenderTexture left = null, right = null;
        try
        {
            left = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            ClearDisplay(left);
            if (stereo)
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
                try { pass.hud = captureHud ? CreateDisplayHud(camera, portal, rectBuffer) : null; }
                catch (InvalidOperationException error) when (portal != null && automaticHud)
                {
                    RefuseAutomaticHud(error);
                }
                pass.hudRoots = pass.hud?.SelectedCount ?? 0;
                if (!stereo) FlatDisplayCapture.Render(camera, left, pass.hud, desktop, current);
                else
                {
                    rendered = pass.Render(left, right, desktop);
                    if (pass.hud != null && pass.hud.RestorationConflicts != 0)
                        throw new InvalidOperationException("Portal HUD restoration conflict: " + pass.hud.RestorationError);
                }
            }
            if (current.Conflict) throw new InvalidOperationException("Display camera context conflict: " + current.Outcome);
            if (pass.predicted != null)
            {
                if (!rendered || !pass.Current) return false;
            }
            else if (!rendered && pass.pair.Running) schedule.DropPose();
            if (pass.predicted == null && (!rendered || !DisplayCurrent(pass.pair)))
            {
                if (portal == null && !cameras.Valid(pass.pair.Selection)) Report("FLAT_CAMERA_CHANGED_DURING_CAPTURE");
                return false;
            }
            if (!left || !left.IsCreated() || (stereo && (!right || !right.IsCreated())))
                throw new InvalidOperationException("Display capture lost a temporary target.");
            var flatDisplay = displayTransitions.Renderer;
            if (portal == null) flatDisplay.Draw(left, eyes, optics);
            else
            {
                double windowWidth = stereo ? portal.Width : Math.Min(portal.Width, portal.Height * aspect);
                flatDisplay.Draw(left, right, output, optics, head, portal.Window, windowWidth * .5,
                    windowWidth * .5 / aspect, pass.flipY);
            }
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
        if (!target || (!target.IsCreated() && !target.Create()))
            throw new InvalidOperationException("Display render target unavailable.");
        using (new RenderTargetScope(pushMatrix: false))
        {
            RenderTexture.active = target;
            GL.sRGBWrite = target.sRGB;
            GL.Clear(true, true, Color.black);
        }
    }
}
