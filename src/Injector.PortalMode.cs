using System;
using System.Globalization;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    PortalModeHost portalMode;
    bool portalUnsupported;

    void BindPortalMode()
    {
        bool configured = Config.Bind("Rendering", PortalModeSettings.Mode, false,
            "Stereo parallax window for Built-in OpenVR. Restart required.").Value;
        string mode = RuntimeSettings.Read(PortalModeSettings.EnvironmentKey(PortalModeSettings.Mode));
        if (mode != "1" && (mode != null || !configured)) return;

        double width = BindPortalMeters(PortalModeSettings.Width, PortalModeSettings.DefaultWidth);
        double height = BindPortalMeters(PortalModeSettings.Height, PortalModeSettings.DefaultHeight);
        double distance = BindPortalMeters(PortalModeSettings.Distance, PortalModeSettings.DefaultDistance);
        string lockMode = Config.Bind("Rendering", PortalModeSettings.Lock, PortalModeSettings.WorldLocked,
            "world-locked or recenter-on-command. Restart required.").Value;
        lockMode = PortalModeSettings.ValidateLock(
            RuntimeSettings.Read(PortalModeSettings.EnvironmentKey(PortalModeSettings.Lock)) ?? lockMode);
        portalMode = new PortalModeHost(width, height, distance, lockMode == PortalModeSettings.RecenterOnCommand);
    }

    double BindPortalMeters(string key, float fallback)
    {
        float configured = Config.Bind("Rendering", key, fallback, "Meters (0.05 to 100). Restart required.").Value;
        string value = RuntimeSettings.Read(PortalModeSettings.EnvironmentKey(key)) ??
            configured.ToString("R", CultureInfo.InvariantCulture);
        return Single.Parse(PortalModeSettings.ValidateMeters(value), CultureInfo.InvariantCulture);
    }

    PortalModeHost SelectPortal()
    {
        if (portalMode == null) return null;
        if (srpCamera != null || !ViewmodelPass.BuiltIn ||
            (viewport != null && viewport.Stacked) || !StereoQuad.Supported)
        {
            if (!portalUnsupported)
                Logger.LogWarning("Portal Mode requires Built-in OpenVR, a single scene camera, and the Unlit/Texture shader.");
            portalUnsupported = true;
            return null;
        }
        portalUnsupported = false;
        return portalMode;
    }

    struct PortalEyes : IStereoEyePass
    {
        internal OpenVrFrame pair;
        internal PortalModeHost portal;
        internal Camera camera;
        internal CameraCurrentScope current;
        internal OverlayCanvasScope hud;
        internal PortalModeProjection.Eye left, right;

        public bool Current => pair.CheckCamera(true);

        public bool Draw(int index, RenderTexture target, StereoFrameExecutor frame)
        {
            hud?.ApplyEye(index);
            portal.RenderEye(camera, target, index == 0 ? left : right, pair.Owner.unitsPerMeter, current);
            return true;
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
                // Portal is Built-in only and renders into temporary sources.
                var frame = default(StereoFrameExecutor);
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
