using System;
using UnityEngine;

namespace Ugevr
{
    // Some games lay out their entire desktop UI in world space, then draw
    // only Unity's UI layer through a second, depth-clearing camera. Preserve
    // that camera's view instead of moving those canvases into the game world.
    internal sealed class PortalUiCamera
    {
        internal const int Layer = 5;
        const int Mask = 1 << Layer;
        readonly CameraState state = new CameraState();
        Camera[] cameras = new Camera[8];

        static bool Full(Camera camera)
        {
            var r = camera.rect;
            return r.x == 0 && r.y == 0 && r.width == 1 && r.height == 1;
        }

        static bool Compatible(Camera scene, Camera ui) =>
            CameraLifetime.DesktopCandidate(ui) && ui != scene && ui.targetDisplay == scene.targetDisplay &&
            ui.depth > scene.depth && ui.clearFlags == CameraClearFlags.Depth &&
            ui.cullingMask == Mask && (scene.cullingMask & Mask) == 0 && Full(scene) && Full(ui);

        internal Camera Find(Camera scene)
        {
            int count = Camera.allCamerasCount;
            if (count > cameras.Length) cameras = new Camera[count];
            Camera result = null;
            try
            {
                count = Camera.GetAllCameras(cameras);
                for (int i = 0; i < count; ++i)
                {
                    if (!Compatible(scene, cameras[i])) continue;
                    if (result != null) return null;
                    result = cameras[i];
                }
                return result;
            }
            finally { Array.Clear(cameras, 0, cameras.Length); }
        }

        // Fit both authored axes without stretching a 16:10 desktop to a 16:9
        // portal. Asymmetric or custom projections need an explicit adapter.
        internal static double Distance(Matrix4x4 p, double width, double height)
        {
            if (p[3,2] != -1 || p[3,3] != 0 || p[0,2] != 0 || p[1,2] != 0 ||
                p[0,1] != 0 || p[1,0] != 0 || !(p[0,0] > 0 && p[1,1] > 0) ||
                float.IsInfinity(p[0,0]) || float.IsInfinity(p[1,1])) return 0;
            return Math.Min(width * p[0,0], height * p[1,1]) * .5;
        }

        internal void Render(Camera scene, Camera ui, Matrix4x4 projection, RenderTexture target,
            CameraCurrentScope current)
        {
            if (!Compatible(scene, ui)) throw new ScreenUiChangedException();
            var active = RenderTexture.active;
            try
            {
                using (state.BeginForViewmodel(ui))
                {
                    ui.targetTexture = target;
                    ui.projectionMatrix = projection;
                    state.PrepareEyeCulling();
                    current.MarkRender(ui);
                    ui.Render();
                    state.VerifyEyeCulling();
                    if (!ui || ui.targetTexture != target || ui.cullingMask != Mask ||
                        ui.clearFlags != CameraClearFlags.Depth || !UnityValue.ExactFiniteMatrixEqual(ui.projectionMatrix, projection))
                        throw new ScreenUiChangedException();
                }
            }
            finally { RenderTexture.active = active; }
        }
    }
}
