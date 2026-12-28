using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;

internal static class ScreenUiCompositionChecks
{
    class UICamera : Behaviour {}
    sealed class DerivedUiCamera : UICamera {}
    sealed class UIRoot : Behaviour {}
    sealed class TextMeshProUGUI : Behaviour {}

    static readonly Rect Full = new Rect(0,0,1,1);
    static readonly RigidPose Head = new RigidPose(new Position(), Orientation.Identity);

    static Matrix4x4 Identity()
    {
        var matrix = new Matrix4x4();
        for (int i = 0; i < 4; ++i) matrix[i,i] = 1;
        return matrix;
    }

    static Camera Ngui(int layer, float depth, CameraClearFlags clear)
    {
        var root = new Transform {AttachedComponents = new Component[] {new UIRoot()}};
        var camera = new Camera {enabled=true, orthographic=true, clearFlags=clear, rect=Full, depth=depth,
            cullingMask=1<<layer, projectionMatrix=Identity(), worldToCameraMatrix=Identity(),
            AttachedComponents=new Component[] {new DerivedUiCamera()}};
        camera.transform.parent = root;
        camera.gameObject.layer = layer;
        return camera;
    }

    static Canvas Root(RenderMode mode, Camera source, int layer, int width, int height)
    {
        var rect = new RectTransform {sizeDelta=new Vector2(width,height), pivot=new Vector2(.5f,.5f),
            localScale=new Vector3(1,1,1), localRotation=new Quaternion(0,0,0,1)};
        var canvas = new Canvas {renderMode=mode, worldCamera=source, Rects=new[]{rect}, scaleFactor=1.5f, planeDistance=5};
        canvas.gameObject.layer = layer;
        return canvas;
    }

    internal static void Run(Action<bool,string> check)
    {
        Crop(check);
        var scene = new Camera {enabled=true, rect=Full, pixelRect=new Rect(0,0,1920,1080), cullingMask=1<<8, nearClipPlane=.1f};
        var first = Ngui(12, 2, CameraClearFlags.Depth);
        var second = Ngui(13, 3, CameraClearFlags.Nothing);
        var offscreen = Ngui(14, 4, CameraClearFlags.Depth);
        offscreen.targetTexture = new RenderTexture();
        var minimap = Ngui(15, 5, CameraClearFlags.Depth);
        minimap.AttachedComponents = Array.Empty<Component>();
        var shadow = Ngui(16, 6, CameraClearFlags.SolidColor);
        var otherDisplay = Ngui(17, 7, CameraClearFlags.Depth);
        otherDisplay.targetDisplay = 1;
        var sharedWorldLayer = Ngui(8, 8, CameraClearFlags.Depth);
        var unrelatedRoot = Ngui(18, 9, CameraClearFlags.Depth);
        unrelatedRoot.transform.parent = null;
        var hudCamera = new Camera {enabled=true, rect=new Rect(.2f,.1f,.6f,.8f), clearFlags=CameraClearFlags.Depth};
        var overlay = Root(RenderMode.ScreenSpaceOverlay,null,4,1920,1080);
        var cameraCanvas = Root(RenderMode.ScreenSpaceCamera,hudCamera,5,1152,864);
        cameraCanvas.Rects[0].parent = overlay.Rects[0];
        var text = new CanvasRenderer {AttachedComponents=new Component[] {new TextMeshProUGUI()}};
        text.gameObject.layer = 5;
        cameraCanvas.Renderers = new[] {text};
        overlay.NestedCanvases = new[] {overlay,cameraCanvas};
        var perspectiveHud = Root(RenderMode.ScreenSpaceCamera,scene,6,1920,1080);
        var world = Root(RenderMode.WorldSpace,null,8,20,10);
        var cameras = Camera.DesktopCameras;
        Canvas.Instances.AddRange(new[] {cameraCanvas,overlay,perspectiveHud,world});
        Camera.DesktopCameras = new[] {second,scene,offscreen,sharedWorldLayer,otherDisplay,minimap,first,shadow,unrelatedRoot,hudCamera};
        var eyeProjection = Identity();
        eyeProjection[3,2] = 1;
        eyeProjection[3,3] = 0;
        var scratch = new RenderTexture {width=100,height=100};
        var target = new RenderTexture {width=100,height=100};
        var ui = new Camera {rect=Full, nearClipPlane=.1f, projectionMatrix=eyeProjection,
            worldToCameraMatrix=Identity(), clearFlags=CameraClearFlags.Depth};
        var active = new RenderTexture();
        var savedActive = RenderTexture.active;
        var savedForce = Canvas.ForceAction;
        var buffer = new OverlayCanvasScope.RectBuffer();
        var masks = new List<int>();
        var clears = new List<CameraClearFlags>();
        var copies = new List<PanelPixels>();
        int seeds = 0;
        bool fail = false, handoff = false;

        void Render()
        {
            check(ui.targetTexture==scratch && !ui.enabled && ui.orthographic, "orthographic layer renders on the disabled private camera");
            masks.Add(ui.cullingMask);
            clears.Add(ui.clearFlags);
            RenderTexture.active=scratch;
            if (handoff) first.Destroyed=true;
            if (fail) throw new InvalidOperationException("controlled NGUI render fault");
        }

        void VerifyRestored(OverlayCanvasScope scope)
        {
            scope.Dispose();
            scope.RebuildRestoredGeometry();
            check(scope.RestorationConflicts==0 && overlay.renderMode==RenderMode.ScreenSpaceOverlay && overlay.worldCamera==null &&
                cameraCanvas.renderMode==RenderMode.ScreenSpaceCamera && cameraCanvas.worldCamera==hudCamera &&
                cameraCanvas.scaleFactor==1.5f && cameraCanvas.planeDistance==5 && text.gameObject.layer==5 &&
                perspectiveHud.renderMode==RenderMode.ScreenSpaceCamera && perspectiveHud.worldCamera==scene && scene.cullingMask==1<<8,
                "canvas, TMPro renderer and original scene camera state return after the pair. "+scope.RestorationError);
            check(first.enabled && first.targetTexture==null && UnityValue.Same(first.rect,Full) && first.cullingMask==1<<12 &&
                first.clearFlags==CameraClearFlags.Depth && second.enabled && second.targetTexture==null &&
                UnityValue.Same(second.rect,Full) && second.cullingMask==1<<13 && second.clearFlags==CameraClearFlags.Nothing,
                "desktop NGUI cameras keep their enabled, target, rect, mask and clear state");
            check(!ui.enabled && !ui.orthographic && ui.targetTexture==null && RenderTexture.active==active &&
                UnityValue.ExactFiniteMatrixEqual(ui.projectionMatrix,eyeProjection) && UnityValue.Same(ui.rect,Full),
                "private camera and caller graphics state restored after NGUI rendering");
        }

        OverlayCanvasScope Begin(OverlayCanvasScope.RectBuffer lease)
        {
            var scope = new OverlayCanvasScope(scene,1,2,false,2,false,null,false,0,UiPanelClipping.None,null,
                buffer:lease,screenCameraCanvases:true);
            scope.SetCommonHead(Head);
            scope.UseAfterEffectsCamera(ui);
            scope.PrepareForPair();
            return scope;
        }

        try
        {
            RenderTexture.active=active;
            Graphics.OnCopy=(source,destination) =>
            {
                check(source==target && destination==scratch && RenderTexture.active==active, "each layer starts over the scene and earlier composited layers");
                ++seeds;
            };
            Graphics.OnCopyRegion=(source,destination,x,y,width,height) =>
            {
                check(source==scratch && destination==target && RenderTexture.active==active, "only bounded pixels copy out of scratch after each camera");
                copies.Add(new PanelPixels(x,y,width,height));
            };
            ui.RenderAction=Render;
            using (var lease=buffer.Begin())
            using (var scope=Begin(lease))
            {
                check(scope.HasUi && scope.SelectedCount==3 && overlay.renderMode==RenderMode.WorldSpace &&
                    cameraCanvas.renderMode==RenderMode.WorldSpace && world.renderMode==RenderMode.WorldSpace &&
                    world.worldCamera==null && (1<<text.gameObject.layer)==scope.IsolatedMask,
                    "overlay, nested screen-camera canvas and TMP renderer share isolated composition");
                check(Math.Abs(cameraCanvas.Rects[0].position.x)<1e-6 && Math.Abs(cameraCanvas.Rects[0].position.y)<1e-6 &&
                    Math.Abs(cameraCanvas.Rects[0].localScale.x-1.2/1152)<1e-7, "nested camera canvas preserves its desktop sub-viewport and aspect");
                scene.targetTexture=target;
                scope.RenderScreenCameras(scratch,target);
                scope.RenderScreenCameras(scratch,target);
                check(masks.Count==4 && masks[0]==1<<12 && masks[1]==1<<13 && masks[2]==1<<12 && masks[3]==1<<13 &&
                    clears[0]==CameraClearFlags.Depth && clears[1]==CameraClearFlags.Nothing && seeds==4 && copies.Count==4 &&
                    copies.TrueForAll(rect=>rect.SameRegion(new PanelPixels(25,36,50,28))),
                    "both eyes composite only the two reflected NGUI cameras in desktop depth order and crop to the content panel");
                int desktopRebuilds=0;
                Canvas.ForceAction=() =>
                {
                    check(scene.targetTexture==null, "desktop layout never rebuilds against the borrowed scene eye texture");
                    ++desktopRebuilds;
                };
                scope.Dispose();
                check(desktopRebuilds==0, "desktop screen-camera rebuild waits for the camera lease to unwind");
                scene.targetTexture=null;
                VerifyRestored(scope);
                check(desktopRebuilds==1, "the restored desktop viewport gets the final layout rebuild");
                Canvas.ForceAction=savedForce;
            }

            using (var lease=buffer.Begin())
            using (var scope=Begin(lease))
            {
                fail=true;
                try { scope.RenderScreenCameras(scratch,target); check(false,"render fault must escape"); }
                catch (InvalidOperationException error) { check(error.Message=="controlled NGUI render fault","renderer failure is retained"); }
                finally { fail=false; VerifyRestored(scope); }
            }

            using (var lease=buffer.Begin())
            using (var scope=Begin(lease))
            {
                handoff=true;
                try { scope.RenderScreenCameras(scratch,target); check(false,"destroyed camera must reject the current pair"); }
                catch (ScreenUiChangedException) { check(true,"mid-render removal rejects both eyes for fresh discovery"); }
                finally { handoff=false; VerifyRestored(scope); }
            }

            Canvas.Instances.Remove(overlay);
            Canvas.Instances.Remove(cameraCanvas);
            Canvas.Instances.Remove(perspectiveHud);
            var loading = Ngui(20, 1, CameraClearFlags.Depth);
            Camera.DesktopCameras = new[] {first,scene,loading};
            using (var lease=buffer.Begin())
            using (var scope=Begin(lease))
            {
                check(scope.HasUi && scope.SelectedCount==0,"NGUI-only loading scene still gets an isolated UI pass");
                scope.RenderScreenCameras(scratch,target);
                check(masks[masks.Count-1]==1<<20 && scope.RestorationConflicts==0,
                    "fresh discovery after disable and camera handoff borrows no retired camera");
            }
        }
        finally
        {
            Graphics.OnCopy=null;
            Graphics.OnCopyRegion=null;
            Canvas.ForceAction=savedForce;
            RenderTexture.active=savedActive;
            Camera.DesktopCameras=cameras;
            Canvas.Instances.Remove(overlay);
            Canvas.Instances.Remove(cameraCanvas);
            Canvas.Instances.Remove(perspectiveHud);
            Canvas.Instances.Remove(world);
        }
    }

    static void Crop(Action<bool,string> check)
    {
        var eye=Identity();
        eye[3,2]=1;
        eye[3,3]=0;
        var points=new Position[4];
        var coverage=new PanelCoverage();
        foreach (double aspect in new[] {16.0/9, 21.0/9, 4.0/3})
        {
            const int width=320, height=240;
            Matrix4x4 projection;
            check(ScreenUiCameraStack.MapPanel(eye,Identity(),new Rect(.125f,0,.75f,1),Head,2,3,aspect,width,height,points,out projection) &&
                coverage.SetVisible(points,width,height,.1f) && coverage.Runs.Count==1,
                "a sub-viewport projects to a visible panel at desktop aspect "+aspect);
            var run=coverage.Runs[0];
            check(run.Left==70 && run.Width==180 && run.Bottom>0 && run.Bottom+run.Height<height &&
                run.Bottom<height*.4 && run.Bottom+run.Height>height*.6 &&
                Math.Abs((height-2*run.Bottom)-height*.75/aspect)<2,
                "crop keeps the menu and subtitle regions inside the panel and excludes the outside strips at aspect "+aspect);
        }
        var edge=new[] {new Position(-20,-2,2),new Position(-20,180,2),new Position(110,180,2),new Position(110,-2,2)};
        check(coverage.SetVisible(edge,100,100,.1f) && coverage.Runs.Count==1 &&
            coverage.Runs[0].SameRegion(new PanelPixels(0,0,100,100)), "off-viewport geometry is bounded to valid eye texture coordinates");
        edge[0]=new Position(-20,-2,.05);
        check(!coverage.SetVisible(edge,100,100,.1f) && coverage.Runs.Count==0,"near-plane rejection clears the previous frame's runs");
    }
}
