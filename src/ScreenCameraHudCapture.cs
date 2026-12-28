using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    /// <summary>Renders one explicitly authored screen-camera Canvas to its owner's private target.</summary>
    public sealed class ScreenCameraHudCapture
    {
        static readonly Rect FullRect=new Rect(0,0,1,1);
        readonly Camera camera;
        readonly Canvas canvas;
        readonly RenderTexture target;
        readonly int layer;
        readonly int threadId=Thread.CurrentThread.ManagedThreadId;
        readonly HashSet<GameObject> beforeTree=new HashSet<GameObject>();
        readonly HashSet<GameObject> afterTree=new HashSet<GameObject>();
        [ThreadStatic] static bool rendering;

        public ScreenCameraHudCapture(Camera camera,Canvas canvas,RenderTexture target,int layer)
        {
            if (layer<8 || layer>31) throw new ArgumentOutOfRangeException(nameof(layer));
            this.camera=camera;
            this.canvas=canvas;
            this.target=target;
            this.layer=layer;
        }

        internal static bool DesktopCanvas(Canvas canvas, int display)
        {
            if (canvas.renderMode != RenderMode.ScreenSpaceCamera) return false;
            var source = canvas.worldCamera;
            return source != null && source.isActiveAndEnabled && source.targetTexture == null &&
                source.targetDisplay == display;
        }

        /// <summary>The host can use the target only if this call completes successfully.</summary>
        public void Capture()
        {
            if (Thread.CurrentThread.ManagedThreadId!=threadId || rendering)
                throw new InvalidOperationException("HUD capture needs its owning thread and a non-reentrant call.");
            if (Camera.current!=null || RenderTexture.active==target)
                throw new InvalidOperationException("HUD capture needs an idle camera and an unbound target.");
            rendering=true;
            try
            {
                Validate(beforeTree);
                var view=camera.worldToCameraMatrix;
                var projection=camera.projectionMatrix;
                float plane=canvas.planeDistance;
                int display=camera.targetDisplay;
                var active=RenderTexture.active;
                bool write=GL.sRGBWrite,invert=GL.invertCulling;
                try
                {
                    camera.Render();
                    Validate(afterTree);
                    if (Camera.current!=null || !beforeTree.SetEquals(afterTree) ||
                        !UnityValue.Same(camera.worldToCameraMatrix, view) || !UnityValue.Same(camera.projectionMatrix, projection) ||
                        canvas.planeDistance!=plane || camera.targetDisplay!=display)
                        throw new InvalidOperationException("HUD camera context or hierarchy changed during capture.");
                }
                finally
                {
                    RenderTexture.active=active;
                    GL.sRGBWrite=write;
                    GL.invertCulling=invert;
                }
            }
            finally
            {
                beforeTree.Clear();
                afterTree.Clear();
                rendering=false;
            }
        }

        void Validate(HashSet<GameObject> tree)
        {
            if (!ViewmodelPass.BuiltIn || camera==null || canvas==null || target==null ||
                !target.IsCreated() || target.width<=0 || target.height<=0 ||
                camera.enabled || !camera.gameObject.activeInHierarchy ||
                camera.stereoTargetEye!=StereoTargetEyeMask.None ||
                camera.targetTexture!=target || camera.cullingMask!=(1<<layer) ||
                camera.clearFlags!=CameraClearFlags.Color || !UnityValue.Same(camera.backgroundColor, Color.clear) ||
                !UnityValue.Same(camera.rect, FullRect))
                throw new InvalidOperationException("HUD capture requires a disabled mono Built-in camera, private clear target, and exclusive layer.");
            if (!canvas.isActiveAndEnabled || !canvas.isRootCanvas ||
                canvas.renderMode!=RenderMode.ScreenSpaceCamera || canvas.worldCamera!=camera ||
                canvas.targetDisplay!=camera.targetDisplay || !(canvas.planeDistance>0 && canvas.planeDistance<float.PositiveInfinity) ||
                canvas.GetComponentsInChildren<Canvas>(true).Length!=1 ||
                canvas.GetComponentsInChildren<Renderer>(true).Length!=0)
                throw new InvalidOperationException("HUD capture requires one active root screen-camera Canvas without nested canvases or world renderers.");

            var scene=canvas.gameObject.scene;
            if (!scene.IsValid() || !scene.isLoaded || camera.gameObject.scene!=scene)
                throw new InvalidOperationException("HUD camera and Canvas must share a loaded scene.");
            tree.Clear();
            tree.Add(canvas.gameObject);
            var transforms=canvas.gameObject.GetComponentsInChildren<Transform>(true);
            for (int i=0;i<transforms.Length;++i)
            {
                var child=transforms[i];
                if (child==null || child.gameObject.layer!=layer || child.gameObject==camera.gameObject || tree.Count>=8192)
                    throw new InvalidOperationException("HUD capture hierarchy must stay on its private layer and within its limit.");
                tree.Add(child.gameObject);
            }
            if (canvas.gameObject.layer!=layer || tree.Contains(camera.gameObject))
                throw new InvalidOperationException("HUD camera must be separate from the isolated Canvas hierarchy.");

            var objects=FindBounded(typeof(GameObject));
            for (int i=0;i<objects.Length;++i)
            {
                var item=(GameObject)objects[i];
                // Most scene objects are on other layers; skip native scene getters for them.
                if (item==null || item.layer!=layer || tree.Contains(item)) continue;
                var itemScene=item.scene;
                if (itemScene.IsValid() && itemScene.isLoaded)
                    throw new InvalidOperationException("Another loaded object occupies the HUD layer.");
            }
            var canvases=FindBounded(typeof(Canvas));
            for (int i=0;i<canvases.Length;++i)
            {
                var other=(Canvas)canvases[i];
                if (other==null || other==canvas || other.worldCamera!=camera) continue;
                var otherScene=other.gameObject.scene;
                if (otherScene.IsValid() && otherScene.isLoaded)
                    throw new InvalidOperationException("Another Canvas is routed to the HUD camera.");
            }
            var cameras=FindBounded(typeof(Camera));
            for (int i=0;i<cameras.Length;++i)
            {
                var other=(Camera)cameras[i];
                if (other==null || other==camera || other.targetTexture!=target) continue;
                var otherScene=other.gameObject.scene;
                if (otherScene.IsValid() && otherScene.isLoaded)
                    throw new InvalidOperationException("Another camera owns the HUD target.");
            }
        }

        static UnityEngine.Object[] FindBounded(Type type)
        {
            var items=Resources.FindObjectsOfTypeAll(type);
            if (items.Length>OverlayLayerInventory.DefaultScanLimit)
                throw new InvalidOperationException("HUD capture scene inventory exceeds its limit.");
            return items;
        }
    }
}
