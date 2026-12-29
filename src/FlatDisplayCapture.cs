using System;
using UnityEngine;

namespace Ugevr
{
    // The portal and flat routes share one lazy renderer for this session.
    internal sealed class DisplayTransitions
    {
        FlatDisplayStereo renderer;
        internal FlatDisplayStereo Renderer => renderer ?? (renderer = new FlatDisplayStereo());

        public bool HudHidden { get; private set; }
        public bool Flat { get; private set; }

        public bool CapturesHud(bool configured) => configured && !HudHidden;

        public void ToggleHud() { HudHidden = !HudHidden; }

        // The stereo overlay binder allocates a placement for either nondefault setting.
        internal static bool SupportsOverlayPresentation(OverlayPanelPlacement placement) => placement == null;

        public bool ToggleFlat(bool supported)
        {
            if (!Flat && !supported) return false;
            if (Flat) LeaveFlat();
            else Flat = true;
            return true;
        }

        public void LeaveFlat()
        {
            Flat = false;
            var owned = renderer;
            renderer = null;
            owned?.Dispose();
        }

        public void Reset()
        {
            HudHidden = false;
            LeaveFlat();
        }
    }

    internal static class FlatDisplayCapture
    {
        // Use nominal coverage so leaning toward the portal does not resize
        // the temporary targets every frame. Leave sampling margin for motion.
        internal static int PortalExtent(int pixels, double metres, double distance, double eyeSpan)
        {
            if (!(eyeSpan > 0 && distance > 0)) return pixels;
            double coverage = metres / (distance * eyeSpan);
            return (int)Math.Ceiling(pixels * Math.Min(1, Math.Max(.5, 1.25 * coverage)));
        }

        // Preserve the desktop aspect when constrained to the eye allocation.
        internal static void Fit(double aspect, int maxWidth, int maxHeight, out int width, out int height)
        {
            if (!(aspect > 0 && aspect < Double.MaxValue) || maxWidth <= 0 || maxHeight <= 0)
                throw new ArgumentOutOfRangeException("aspect");
            width = (int)Math.Max(1, Math.Min(maxWidth, Math.Round(maxHeight * aspect)));
            height = (int)Math.Max(1, Math.Min(maxHeight, Math.Round(maxWidth / aspect)));
        }

        internal static void Render(Camera camera, RenderTexture destination, OverlayCanvasScope hud,
            RigidPose desktopPose, CameraCurrentScope current)
        {
            var active = RenderTexture.active;
            var target = camera.targetTexture;
            var rect = camera.rect;
            var position = camera.transform.position;
            var rotation = camera.transform.rotation;
            var projection = camera.projectionMatrix;
            var view = camera.worldToCameraMatrix;
            var background = camera.backgroundColor;
            var clear = camera.clearFlags;
            bool occlusion = camera.useOcclusionCulling;
            int mask = camera.cullingMask;
            try
            {
                if (hud != null && !hud.CanBorrowWithoutMovingCamera())
                    throw new InvalidOperationException("The flat game camera is below a borrowed HUD root.");
                using (CameraState.ForViewmodel(camera))
                using (hud)
                {
                    if (hud != null)
                    {
                        hud.SetCommonHead(desktopPose);
                        hud.ApplyEye();
                    }
                    camera.targetTexture = destination;
                    camera.rect = new Rect(0, 0, 1, 1);
                    camera.projectionMatrix = projection;
                    current.MarkRender(camera);
                    camera.Render();
                    if (hud != null) hud.ValidateInactiveCanvases("after flat game render");
                }
            }
            finally
            {
                try
                {
                    if (hud != null)
                    {
                        hud.Dispose();
                        hud.RebuildRestoredGeometry();
                    }
                }
                finally { RenderTexture.active = active; }
            }
            if (hud != null && hud.RestorationConflicts != 0)
                throw new InvalidOperationException("Flat HUD restoration conflict: " + hud.RestorationError);
            if (camera == null || camera.targetTexture != target || !UnityValue.Same(camera.rect, rect) ||
                !UnityValue.Same(camera.transform.position, position) || !UnityValue.Same(camera.transform.rotation, rotation) ||
                !UnityValue.ExactFiniteMatrixEqual(camera.projectionMatrix,projection) || !UnityValue.ExactFiniteMatrixEqual(camera.worldToCameraMatrix,view) ||
                camera.cullingMask != mask || camera.clearFlags != clear ||
                !UnityValue.Same(camera.backgroundColor, background) || camera.useOcclusionCulling != occlusion)
                throw new InvalidOperationException("Flat display did not retain the original camera state.");
        }
    }
}
