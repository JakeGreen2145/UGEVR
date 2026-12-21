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
        if (captureOverlayCanvases && KeyPressed(KeyCode.F6, "f6"))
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
        if (universal != null || highDefinition != null || !ViewmodelPass.BuiltIn ||
            SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 ||
            !CameraLifetime.DesktopCandidate(camera) || (viewport != null && viewport.Stacked) ||
            !DisplayTransitions.SupportsOverlayPresentation(overlayPlacement) ||
            overlayAfterImageEffects || baseMotion != null || useDesktopJitter ||
            refineEyeView || refineEyePosition || rootEye != null || useEyeCullingMatrix ||
            eyeFarClip != null || eyeNearClipLimitMeters > 0 || outerTaa != null ||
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

    bool TryRenderFlatDisplay(Camera camera, long selection, RigidPose head, bool captureHud)
    {
        if (displayTransitions == null || !displayTransitions.Flat) return false;
        if (!SupportsFlatDisplay(camera))
        {
            displayTransitions.LeaveFlat();
            ReleaseFlatDisplay();
            Logger.LogWarning("DISPLAY_FLAT left: the selected camera is no longer compatible.");
            return false;
        }

        int width,height;
        FlatDisplayCapture.Fit((double)camera.pixelWidth/camera.pixelHeight, eyes[0].width, eyes[0].height,
            out width,out height);
        var previous = RenderTexture.active;
        bool write = GL.sRGBWrite;
        var optics = new StereoOptics(system);
        ulong pairGeneration = generation, pairFrame = frameId;
        var source = RenderTexture.GetTemporary(width,height,24,RenderTextureFormat.ARGB32);
        try
        {
            if (!source || !source.IsCreated()) throw new InvalidOperationException("Flat display capture target unavailable.");
            RenderTexture.active = source;
            GL.sRGBWrite = source.sRGB;
            GL.Clear(true,true,Color.black);
            RenderTexture.active = previous;
            GL.sRGBWrite = write;
            var current = new CameraCurrentScope(camera,restoreBorrowedCameraCurrent);
            using (var rectBuffer = captureHud ? overlayRects.Begin() : null)
            using (current)
            {
                if (current.Conflict) throw new InvalidOperationException("Flat display camera context conflict: " + current.Outcome);
                var desktopPose = new RigidPose(Position(camera.transform.position),Rotation(camera.transform.rotation));
                var hud = captureHud ? new OverlayCanvasScope(camera,unitsPerMeter,overlayPlaneMeters,
                    includeOverlayLayers,overlayWidthMeters,false,null,false,
                    NativeUiStateDiagnostics.DefaultRendererLimit,UiPanelClipping.None,null,false,rectBuffer) : null;
                FlatDisplayCapture.Render(camera,source,hud,desktopPose,current);
            }
            if (current.Conflict) throw new InvalidOperationException("Flat display camera context conflict: " + current.Outcome);
            if (viewport != null) viewport.Revalidate(cameras);
            if (!cameras.Valid(selection))
            {
                ResetPanel();
                phase=0;
                Report("FLAT_CAMERA_CHANGED_DURING_CAPTURE");
                return true;
            }
            if (!callbacks.Running || !active || draining || pairGeneration!=generation ||
                pairFrame!=frameId || !CheckTargets(false)) return true;
            if (eyes[0].GetNativeTexturePtr()!=waitedLeft || eyes[1].GetNativeTexturePtr()!=waitedRight)
            {
                RefreshTargets(false);
                return true;
            }
            if (flatDisplay == null) flatDisplay = new FlatDisplayStereo();
            flatDisplay.Draw(source,eyes,optics);
        }
        finally
        {
            try { RenderTexture.active = previous; }
            finally
            {
                try { GL.sRGBWrite = write; }
                finally { if (source) RenderTexture.ReleaseTemporary(source); }
            }
        }

        pendingCamera=selection;
        skippedSkewedPairs=0;
        // Use the ordinary native pair handoff only after both virtual
        // views and the original camera/canvas state are complete.
        DrawPanel(optics,head);
        SetEyeTextures(waitedLeft,waitedRight);
        GL.IssuePluginEvent(renderEvent,1);
        phase=2; mirrorQueued=false; phaseStarted=Time.realtimeSinceStartup; ++rendered;
        PresentDesktop(pairGeneration,pairFrame);
        return true;
    }
}
