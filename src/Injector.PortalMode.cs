using System;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    PortalModeHost portalMode;

    void BindPortalMode()
    {
        bool configured = Config.Bind("Rendering", PortalModeSettings.Mode, false,
            "Stereo parallax window for Built-in OpenVR. Restart required.").Value;
        if (!resolved.PortalRequested(configured)) return;
        portalMode = resolved.Portal((key, fallback) =>
            Config.Bind("Rendering", key, fallback, "Meters (0.05 to 100). Restart required.").Value,
            Config.Bind("Rendering", PortalModeSettings.Lock, PortalModeSettings.WorldLocked,
                "world-locked or recenter-on-command. Restart required.").Value);
    }

    PortalModeHost SelectPortal()
    {
        if (portalMode == null) return null;
        bool builtIn = srpCamera == null && ViewmodelPass.BuiltIn;
        bool stacked = viewport != null && viewport.Stacked;
        return resolved.AllowPortal(builtIn, stacked, builtIn && !stacked && StereoQuad.Supported) ? portalMode : null;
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
