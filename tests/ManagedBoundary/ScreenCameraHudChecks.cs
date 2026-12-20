using System;
using System.Threading;
using Ugevr;
using UnityEngine;

namespace UnityEngine
{
    static class GL
    {
        public static bool sRGBWrite,invertCulling;
        public static int MatrixDepth;
        public static Action<bool,bool,Color> ClearAction;
        public static void PushMatrix() { MatrixDepth++; }
        public static void PopMatrix() { MatrixDepth--; }
        public static void Clear(bool depth,bool color,Color value) { ClearAction?.Invoke(depth,color,value); }
    }
}

internal static class ScreenCameraHudChecks
{
    internal static void Run(Action<bool,string> check)
    {
        const int layer=12;
        var target=new RenderTexture {width=800,height=600};
        var previous=new RenderTexture();
        var camera=new Camera {
            targetTexture=target, cullingMask=1<<layer, clearFlags=CameraClearFlags.Color,
            rect=new Rect(0,0,1,1), stereoTargetEye=StereoTargetEyeMask.None
        };
        var canvas=new Canvas {renderMode=RenderMode.ScreenSpaceCamera,worldCamera=camera,planeDistance=2};
        canvas.gameObject.layer=layer;
        var child=new RectTransform();
        child.gameObject.layer=layer;
        canvas.Rects=new[]{child};
        canvas.gameObject.HierarchyTransforms=new[]{canvas.gameObject.transform,child};
        var world=new Canvas {renderMode=RenderMode.WorldSpace};
        var overlay=new Canvas {renderMode=RenderMode.ScreenSpaceOverlay};
        var previousTarget=RenderTexture.active;
        bool previousSrgb=GL.sRGBWrite, previousInvert=GL.invertCulling;
        var foreignCamera=new Camera();
        var foreignObject=new GameObject {layer=layer,activeInHierarchy=false};
        int renders=0;
        var capture=new ScreenCameraHudCapture(camera,canvas,target,layer);
        Action render=() =>
        {
            ++renders;
            check(camera.targetTexture==target && canvas.worldCamera==camera && canvas.renderMode==RenderMode.ScreenSpaceCamera,
                "owned render uses only its preconfigured camera target and screen-camera Canvas");
            RenderTexture.active=target;
            GL.sRGBWrite=false;
            GL.invertCulling=true;
        };

        void Refuse(string text)
        {
            try {capture.Capture();}
            catch (InvalidOperationException error)
            {
                check(error.Message.Contains(text), "expected HUD capture refusal: "+text);
                return;
            }
            check(false,"HUD capture unexpectedly admitted: "+text);
        }

        Canvas.Instances.AddRange(new[]{canvas,world,overlay});
        Resources.Extras.AddRange(new UnityEngine.Object[]{camera,world,overlay});
        try
        {
            RenderTexture.active=previous;
            GL.sRGBWrite=true;
            GL.invertCulling=false;
            camera.RenderAction=render;
            capture.Capture();
            check(renders==1 && RenderTexture.active==previous && GL.sRGBWrite && !GL.invertCulling,
                "one manual capture restores caller graphics state");
            check(world.SettingsWrites==0 && overlay.SettingsWrites==0 && canvas.SettingsWrites==0,
                "owned HUD capture does not rewrite unrelated or owned canvas settings");

            camera.enabled=true;
            Refuse("disabled mono Built-in");
            camera.enabled=false;
            camera.stereoTargetEye=StereoTargetEyeMask.Both;
            Refuse("disabled mono Built-in");
            camera.stereoTargetEye=StereoTargetEyeMask.None;
            canvas.renderMode=RenderMode.WorldSpace;
            Refuse("root screen-camera");
            canvas.renderMode=RenderMode.ScreenSpaceCamera;
            canvas.worldCamera=foreignCamera;
            Refuse("root screen-camera");
            canvas.worldCamera=camera;
            canvas.NestedCanvases=new[]{canvas,world};
            Refuse("root screen-camera");
            canvas.NestedCanvases=null;
            canvas.WorldRenderers=new[]{new Renderer()};
            Refuse("world renderers");
            canvas.WorldRenderers=Array.Empty<Renderer>();
            child.gameObject.layer=0;
            Refuse("private layer");
            child.gameObject.layer=layer;
            Resources.Extras.Add(foreignObject);
            Refuse("Another loaded object");
            Resources.Extras.Remove(foreignObject);
            overlay.worldCamera=camera;
            Refuse("Another Canvas");
            overlay.worldCamera=null;
            foreignCamera.targetTexture=target;
            Resources.Extras.Add(foreignCamera);
            Refuse("Another camera");
            Resources.Extras.Remove(foreignCamera);
            Camera.current=foreignCamera;
            Refuse("idle camera");
            check(Camera.current==foreignCamera,"foreign current camera was preserved");
            Camera.current=null;
            check(renders==1,"admission refusals did not render");

            camera.RenderAction=() =>
            {
                render();
                Refuse("non-reentrant");
                canvas.planeDistance=3;
            };
            Refuse("hierarchy changed");
            check(canvas.planeDistance==3 && RenderTexture.active==previous && GL.sRGBWrite && !GL.invertCulling,
                "callback edit is preserved, result refused and caller graphics state restored");
            canvas.planeDistance=2;
            camera.RenderAction=() =>
            {
                render();
                camera.stereoTargetEye=StereoTargetEyeMask.Left;
            };
            Refuse("disabled mono Built-in");
            check(camera.stereoTargetEye==StereoTargetEyeMask.Left &&
                RenderTexture.active==previous && GL.sRGBWrite && !GL.invertCulling,
                "a callback enabling stereo refuses the sample and leaves the host camera change intact");
            camera.stereoTargetEye=StereoTargetEyeMask.None;
            camera.RenderAction=() =>
            {
                render();
                throw new InvalidOperationException("controlled render failure");
            };
            Refuse("controlled render failure");
            check(RenderTexture.active==previous && GL.sRGBWrite && !GL.invertCulling,
                "render failure restores caller graphics state");
            void RefuseChangedRoute(Action mutate,Action recover,string error)
            {
                int before=renders;
                camera.RenderAction=() =>
                {
                    render();
                    mutate();
                };
                try
                {
                    Refuse(error);
                    check(renders==before+1 && RenderTexture.active==previous && GL.sRGBWrite && !GL.invertCulling,
                        "post-render route conflict rejects the sample and restores caller graphics state");
                }
                finally { recover(); }
            }

            RefuseChangedRoute(() => Resources.Extras.Add(foreignObject),
                () => Resources.Extras.Remove(foreignObject),"Another loaded object");
            RefuseChangedRoute(() => overlay.worldCamera=camera,
                () => overlay.worldCamera=null,"Another Canvas");
            RefuseChangedRoute(() => Resources.Extras.Add(foreignCamera),
                () => Resources.Extras.Remove(foreignCamera),"Another camera");
            var replacement=new RectTransform();
            replacement.gameObject.layer=layer;
            var originalHierarchy=canvas.gameObject.HierarchyTransforms;
            var originalRects=canvas.Rects;
            RefuseChangedRoute(() =>
            {
                child.gameObject.layer=0;
                canvas.Rects=new[]{replacement};
                canvas.gameObject.HierarchyTransforms=new[]{canvas.gameObject.transform,replacement};
            },() =>
            {
                child.gameObject.layer=layer;
                canvas.Rects=originalRects;
                canvas.gameObject.HierarchyTransforms=originalHierarchy;
            },"hierarchy changed");

            int beforeThread=renders;
            Exception foreignThread=null;
            var thread=new Thread(() =>
            {
                try {capture.Capture();}
                catch (Exception error) {foreignThread=error;}
            });
            thread.Start();
            thread.Join();
            check(foreignThread is InvalidOperationException && renders==beforeThread,
                "foreign thread refusal precedes any render");
            camera.RenderAction=render;
            capture.Capture();
            check(renders==beforeThread+1,"capture leaves the owning thread available after failure");
        }
        finally
        {
            RenderTexture.active=previousTarget;
            GL.sRGBWrite=previousSrgb;
            GL.invertCulling=previousInvert;
            Canvas.Instances.Remove(canvas);
            Canvas.Instances.Remove(world);
            Canvas.Instances.Remove(overlay);
            Resources.Extras.Remove(camera);
            Resources.Extras.Remove(world);
            Resources.Extras.Remove(overlay);
            Resources.Extras.Remove(foreignCamera);
            Resources.Extras.Remove(foreignObject);
        }
    }
}
