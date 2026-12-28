using System;
using System.Globalization;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    PortalModeHost portalMode;
    Material portalMaterial;
    bool portalUnsupported;

    void BindPortalMode()
    {
        bool configured = Config.Bind("Rendering", PortalModeSettings.Mode, false,
            "Stereo parallax window for Built-in OpenVR. Restart required.").Value;
        string mode = Environment.GetEnvironmentVariable(PortalModeSettings.EnvironmentKey(PortalModeSettings.Mode));
        if (mode != "1" && (mode != null || !configured)) return;

        double width = BindPortalMeters(PortalModeSettings.Width, PortalModeSettings.DefaultWidth);
        double height = BindPortalMeters(PortalModeSettings.Height, PortalModeSettings.DefaultHeight);
        double distance = BindPortalMeters(PortalModeSettings.Distance, PortalModeSettings.DefaultDistance);
        string lockMode = Config.Bind("Rendering", PortalModeSettings.Lock, PortalModeSettings.WorldLocked,
            "world-locked or recenter-on-command. Restart required.").Value;
        lockMode = PortalModeSettings.ValidateLock(
            Environment.GetEnvironmentVariable(PortalModeSettings.EnvironmentKey(PortalModeSettings.Lock)) ?? lockMode);
        portalMode = new PortalModeHost(width, height, distance, lockMode == PortalModeSettings.RecenterOnCommand);
    }

    double BindPortalMeters(string key, float fallback)
    {
        float configured = Config.Bind("Rendering", key, fallback, "Meters (0.05 to 100). Restart required.").Value;
        string value = Environment.GetEnvironmentVariable(PortalModeSettings.EnvironmentKey(key)) ??
            configured.ToString("R", CultureInfo.InvariantCulture);
        return Single.Parse(PortalModeSettings.ValidateMeters(value), CultureInfo.InvariantCulture);
    }

    void ReleasePortalMode()
    {
        if (portalMode != null && (!active || quitting)) portalMode.Reset();
        if (portalMaterial) Destroy(portalMaterial);
        portalMaterial = null;
    }

    bool TryRenderPortalMode(Camera camera, long selection, RigidPose head, bool captureHud)
    {
        var portal = portalMode;
        if (portal == null) return false;
        if (universal != null || highDefinition != null || !ViewmodelPass.BuiltIn ||
            (viewport != null && viewport.Stacked) || !StereoQuad.Supported)
        {
            if (!portalUnsupported)
                Logger.LogWarning("Portal Mode requires Built-in OpenVR, a single scene camera, and the Unlit/Texture shader.");
            portalUnsupported = true;
            return false;
        }
        portalUnsupported = false;

        ulong pairGeneration = generation, pairFrame = frameId;
        var optics = new StereoOptics(system);
        portal.Track(head, poseCommands.RecenterRevision);
        float near = camera.nearClipPlane, far = camera.farClipPlane;
        PortalModeProjection.Eye left, right;
        if (portal.TryEye(head, optics[0].EyeToHead, near, far, out left) &&
            portal.TryEye(head, optics[1].EyeToHead, near, far, out right))
        {
            if (!RenderPortalPair(portal, camera, selection, head, optics, left, right, captureHud, pairGeneration, pairFrame))
                return true;
        }
        else
        {
            if (!PortalPairCurrent(selection, pairGeneration, pairFrame)) return true;
            ClearPortalTarget(eyes[0]);
            ClearPortalTarget(eyes[1]);
        }

        if (TryQueueStereoPair(pairGeneration, pairFrame, selection, optics, head, false, false))
            PresentDesktop(pairGeneration, pairFrame);
        return true;
    }

    bool PortalPairCurrent(long selection, ulong pairGeneration, ulong pairFrame)
    {
        return PortalCameraCurrent(selection, pairGeneration, pairFrame) && CheckTargets(false) && WaitedTargetsCurrent();
    }

    bool PortalCameraCurrent(long selection, ulong pairGeneration, ulong pairFrame)
    {
        if (!callbacks.Running || !active || draining || pairGeneration != generation || pairFrame != frameId)
            return false;
        if (viewport != null) viewport.Revalidate(cameras);
        if (!cameras.Valid(selection))
        {
            ResetPanel();
            phase = 0;
            return false;
        }
        return true;
    }

    bool RenderPortalPair(PortalModeHost portal, Camera camera, long selection, RigidPose head, StereoOptics optics,
        PortalModeProjection.Eye left, PortalModeProjection.Eye right, bool captureHud, ulong pairGeneration, ulong pairFrame)
    {
        int width, height;
        FlatDisplayCapture.Fit(portal.Width / portal.Height, eyes[0].width, eyes[0].height, out width, out height);
        RenderTexture leftSource = null, rightSource = null;
        bool write = GL.sRGBWrite;
        try
        {
            leftSource = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            rightSource = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            ClearPortalTarget(leftSource);
            ClearPortalTarget(rightSource);
            var current = new CameraCurrentScope(camera, restoreBorrowedCameraCurrent);
            using (current)
            using (var rectBuffer = captureHud ? overlayRects.Begin() : null)
            {
                if (current.Conflict) throw new InvalidOperationException("Portal camera context conflict: " + current.Outcome);
                var hud = captureHud ? new OverlayCanvasScope(camera, unitsPerMeter, overlaySettings.OverlayPlaneMeters,
                    overlaySettings.IncludeOverlayLayers, overlaySettings.OverlayWidthMeters, false, null, false,
                    NativeUiStateDiagnostics.DefaultRendererLimit, UiPanelClipping.None, null, false, rectBuffer) : null;
                try
                {
                    if (hud != null)
                    {
                        if (!hud.CanBorrowWithoutMovingCamera())
                            throw new InvalidOperationException("The Portal camera is below a borrowed HUD root.");
                        hud.SetCommonHead(new RigidPose(Position(camera.transform.position), Rotation(camera.transform.rotation)));
                        hud.ApplyEye(0);
                    }
                    portal.RenderEye(camera, leftSource, left, unitsPerMeter, current);
                    if (!PortalCameraCurrent(selection, pairGeneration, pairFrame)) return false;
                    if (hud != null) hud.ApplyEye(1);
                    portal.RenderEye(camera, rightSource, right, unitsPerMeter, current);
                    if (hud != null) hud.ValidateInactiveCanvases("after portal scene render");
                }
                finally
                {
                    if (hud != null)
                    {
                        hud.Dispose();
                        hud.RebuildRestoredGeometry();
                    }
                }
                if (hud != null && hud.RestorationConflicts != 0)
                    throw new InvalidOperationException("Portal HUD restoration conflict: " + hud.RestorationError);
            }
            if (current.Conflict) throw new InvalidOperationException("Portal camera context conflict: " + current.Outcome);
            if (!PortalPairCurrent(selection, pairGeneration, pairFrame)) return false;
            if (!portalMaterial) portalMaterial = StereoQuad.CreateMaterial();
            portalMaterial.mainTexture = leftSource;
            try { StereoQuad.Draw(portalMaterial, eyes, optics, head, portal.Window, portal.Width * .5, portal.Height * .5, null, rightSource); }
            finally { if (portalMaterial) portalMaterial.mainTexture = null; }
            return true;
        }
        finally
        {
            GL.sRGBWrite = write;
            if (rightSource) RenderTexture.ReleaseTemporary(rightSource);
            if (leftSource) RenderTexture.ReleaseTemporary(leftSource);
        }
    }

    static void ClearPortalTarget(RenderTexture target)
    {
        if (!target || !target.IsCreated()) throw new InvalidOperationException("Portal render target unavailable.");
        var previous = RenderTexture.active;
        bool write = GL.sRGBWrite;
        try
        {
            RenderTexture.active = target;
            GL.sRGBWrite = target.sRGB;
            GL.Clear(true, true, Color.black);
        }
        finally
        {
            try { RenderTexture.active = previous; }
            finally { GL.sRGBWrite = write; }
        }
    }
}
