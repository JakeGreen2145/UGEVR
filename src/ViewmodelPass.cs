using System;
using UnityEngine;

namespace Ugevr
{
    // Aligned children follow the tracked parent. Never write their transforms.
    internal static class ViewmodelPass
    {
        static readonly Func<object> getPipeline=UnityPipelineAccess.GetPipeline;
        static Eye pooled;

        public static bool BuiltIn
        {
            get { return getPipeline!=null && getPipeline()==null; }
        }

        public static bool Compatible(Camera scene,Camera child)
        {
            if(scene==null || child==null) return false;
            var childTransform=child.transform;
            int childMask;
            if(childTransform.parent!=scene.transform ||
               child.targetDisplay!=scene.targetDisplay || !(child.depth>scene.depth) ||
               child.clearFlags!=CameraClearFlags.Depth || (childMask=child.cullingMask)==0 ||
               (childMask & scene.cullingMask)!=0) return false;
            var p=childTransform.localPosition;
            var q=childTransform.localRotation;
            return p.x==0 && p.y==0 && p.z==0 && q.x==0 && q.y==0 && q.z==0 && Math.Abs(q.w)==1;
        }

        // Built-in renders the child separately. URP renders it inside the base
        // camera stack. Both borrow the same state and verify the actual draw.
        internal sealed class Eye : IDisposable
        {
            readonly CameraState state = new CameraState();
            readonly Camera.CameraCallback onRender;
            Camera child;
            RenderTexture target;
            Rect desktop, viewport;
            Matrix4x4 view, projection;
            int mask;
            float near, far;
            bool changed;

            internal Eye() { onRender = Observe; }

            internal Eye Begin(Camera child, RenderTexture target, Rect viewport, Matrix4x4 view, Matrix4x4 projection)
            {
                if (!ReferenceEquals(this.child, null) || !CameraLifetime.DesktopCandidate(child) || target == null)
                    throw new InvalidOperationException("Expected an idle desktop viewmodel and an eye target.");
                desktop = child.rect;
                mask = child.cullingMask;
                near = child.nearClipPlane;
                far = child.farClipPlane;
                state.BeginForViewmodel(child);
                this.child = child;
                this.target = target;
                this.viewport = viewport;
                this.view = view;
                this.projection = projection;
                changed = false;
                try
                {
                    child.targetTexture = target;
                    child.rect = viewport;
                    child.worldToCameraMatrix = view;
                    child.projectionMatrix = projection;
                    state.PrepareEyeCulling(false);
                    return this;
                }
                catch { Dispose(); throw; }
            }

            bool Matches => child != null && child.isActiveAndEnabled && child.targetTexture == target &&
                child.nearClipPlane == near && child.farClipPlane == far && child.cullingMask == mask &&
                child.clearFlags == CameraClearFlags.Depth && UnityValue.Same(child.rect, viewport) &&
                UnityValue.ExactFiniteMatrixEqual(child.worldToCameraMatrix, view) &&
                UnityValue.ExactFiniteMatrixEqual(child.projectionMatrix, projection);

            internal bool Aligned(RenderTexture expectedTarget, Matrix4x4 expectedView) =>
                target == expectedTarget && UnityValue.ExactFiniteMatrixEqual(view, expectedView) && Matches;

            internal void ObserveCulling(Camera camera) => state.ObserveCulling(camera);

            void Observe(Camera camera)
            {
                if (camera != child) return;
                state.ObserveCulling(camera);
                try { changed |= !Matches; }
                catch (Exception) { changed = true; }
            }

            internal void Draw()
            {
                Camera.onPreRender += onRender;
                try { child.Render(); }
                finally { Camera.onPreRender -= onRender; }
            }

            internal void Verify(Camera scene)
            {
                state.VerifyEyeCulling();
                if (changed || !Matches || !Compatible(scene, child))
                    throw new InvalidOperationException("Viewmodel camera changed during eye rendering.");
            }

            public void Dispose()
            {
                if (ReferenceEquals(child, null)) return;
                try
                {
                    state.Dispose();
                    if (!CameraLifetime.DesktopCandidate(child) || !UnityValue.Same(child.rect, desktop))
                        throw new InvalidOperationException("Viewmodel camera did not return to the desktop.");
                }
                finally { child = null; target = null; }
            }
        }

        public static void Render(Camera scene, Camera child, RenderTexture target, Matrix4x4 view,
                                  Matrix4x4 projection, int uiMask)
        {
            if (!BuiltIn || !Compatible(scene, child) || scene.targetTexture != target || (child.cullingMask & uiMask) != 0)
                throw new InvalidOperationException("Viewmodel camera changed or shares a UI layer.");
            var eye = pooled ?? new Eye();
            pooled = null;
            try
            {
                using (eye.Begin(child, target, new Rect(0, 0, 1, 1), view, projection))
                {
                    eye.Draw();
                    eye.Verify(scene);
                }
            }
            finally { pooled = eye; }
        }
    }
}
