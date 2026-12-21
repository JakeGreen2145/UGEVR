using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Ugevr
{
    /// <summary>Renders one explicitly authored screen-camera Canvas to its owner's private target.</summary>
    public sealed class ScreenCameraHudCapture
    {
        readonly Camera camera;
        readonly Canvas canvas;
        readonly RenderTexture target;
        readonly int layer;
        readonly int threadId=Thread.CurrentThread.ManagedThreadId;
        [ThreadStatic] static bool rendering;

        public ScreenCameraHudCapture(Camera camera,Canvas canvas,RenderTexture target,int layer)
        {
            if (layer<8 || layer>31) throw new ArgumentOutOfRangeException(nameof(layer));
            this.camera=camera;
            this.canvas=canvas;
            this.target=target;
            this.layer=layer;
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
                var tree=Validate();
                var view=camera.worldToCameraMatrix;
                var projection=camera.projectionMatrix;
                float plane=canvas.planeDistance;
                int display=camera.targetDisplay;
                var active=RenderTexture.active;
                bool write=GL.sRGBWrite,invert=GL.invertCulling;
                try
                {
                    camera.Render();
                    if (Camera.current!=null || !tree.SetEquals(Validate()) ||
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
            finally { rendering=false; }
        }

        HashSet<GameObject> Validate()
        {
            if (!ViewmodelPass.BuiltIn || camera==null || canvas==null || target==null ||
                !target.IsCreated() || target.width<=0 || target.height<=0 ||
                camera.enabled || !camera.gameObject.activeInHierarchy ||
                camera.stereoTargetEye!=StereoTargetEyeMask.None ||
                camera.targetTexture!=target || camera.cullingMask!=(1<<layer) ||
                camera.clearFlags!=CameraClearFlags.Color || !UnityValue.Same(camera.backgroundColor, Color.clear) ||
                !UnityValue.Same(camera.rect, new Rect(0,0,1,1)))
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
            var tree=new HashSet<GameObject> {canvas.gameObject};
            foreach (var child in canvas.gameObject.GetComponentsInChildren<Transform>(true))
            {
                if (child==null || child.gameObject.layer!=layer || child.gameObject==camera.gameObject || tree.Count>=8192)
                    throw new InvalidOperationException("HUD capture hierarchy must stay on its private layer and within its limit.");
                tree.Add(child.gameObject);
            }
            if (canvas.gameObject.layer!=layer || tree.Contains(camera.gameObject))
                throw new InvalidOperationException("HUD camera must be separate from the isolated Canvas hierarchy.");

            foreach (var item in LoadedObjects<GameObject>())
                if (item.layer==layer && !tree.Contains(item))
                    throw new InvalidOperationException("Another loaded object occupies the HUD layer.");
            foreach (var other in LoadedObjects<Canvas>())
                if (other!=canvas && other.worldCamera==camera)
                    throw new InvalidOperationException("Another Canvas is routed to the HUD camera.");
            foreach (var other in LoadedObjects<Camera>())
                if (other!=camera && other.targetTexture==target)
                    throw new InvalidOperationException("Another camera owns the HUD target.");
            return tree;
        }

        static IEnumerable<T> LoadedObjects<T>() where T:UnityEngine.Object
        {
            var items=Resources.FindObjectsOfTypeAll(typeof(T));
            if (items.Length>OverlayLayerInventory.DefaultScanLimit)
                throw new InvalidOperationException("HUD capture scene inventory exceeds its limit.");
            foreach (var item in items)
            {
                var value=(T)item;
                if (value==null) continue;
                var owner=value as GameObject ?? ((Component)(UnityEngine.Object)value).gameObject;
                var scene=owner.scene;
                if (scene.IsValid() && scene.isLoaded) yield return value;
            }
        }
    }
}
