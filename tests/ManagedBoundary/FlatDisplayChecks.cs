using System;
using Ugevr;
using UnityEngine;

internal static class FlatDisplayChecks
{
    public static void Run(Action<bool,string> check)
    {
        check(FlatDisplayCapture.PortalExtent(3000, 1.8, 2, 2.5) == 1500 &&
            FlatDisplayCapture.PortalExtent(3000, 2, 2, 2) == 1875 &&
            FlatDisplayCapture.PortalExtent(3000, 4, 1, 2) == 3000,
            "portal source follows projected coverage without shrinking the output eye");
        var mode=new DisplayTransitions();
        check(mode.CapturesHud(true) && !mode.Flat && !mode.CapturesHud(false),"default presentation and capture gate");
        check(!mode.ToggleFlat(false) && !mode.Flat,"unsupported route cannot enter flat mode");
        var fixedPlacement = new OverlayPanelPlacement(OverlayPanelFollow.Fixed);
        var opacityOverride = new OverlayPanelPlacement(OverlayPanelFollow.HeadFollow);
        check(!mode.ToggleFlat(DisplayTransitions.SupportsOverlayPresentation(fixedPlacement)) && !mode.Flat,
            "fixed HUD placement refuses flat entry");
        check(!mode.ToggleFlat(DisplayTransitions.SupportsOverlayPresentation(opacityOverride)) && !mode.Flat,
            "head-follow with an opacity override refuses flat entry");
        check(DisplayTransitions.SupportsOverlayPresentation(null), "default HUD presentation permits flat admission");
        mode.ToggleHud();
        check(!mode.CapturesHud(true) && mode.ToggleFlat(true) && mode.Flat,
            "HUD visibility and flat selection are independent");
        check(mode.ToggleFlat(false) && !mode.Flat && !mode.CapturesHud(true),
            "leaving flat does not require re-admission or change HUD preference");
        var portal = mode.Renderer;
        check(ReferenceEquals(portal, mode.Renderer), "portal reuses its presentation resource");
        mode.Reset();
        mode.Reset();
        check(portal.Releases == 1, "drain retires a portal renderer even outside flat mode");
        mode.ToggleFlat(true);
        var flat = mode.Renderer;
        mode.ToggleFlat(false);
        check(flat != portal && flat.Releases == 1, "leaving flat mode retires the replacement renderer");
        check(mode.CapturesHud(true) && !mode.Flat,"drain restores default presentation mode");

        FlatDisplayCapture.Fit(16.0/9,800,600,out var width,out var height);
        check(width==800 && height==450,"landscape capture preserves the desktop aspect");
        FlatDisplayCapture.Fit(.5,800,600,out width,out height);
        check(width==300 && height==600,"portrait capture preserves the desktop aspect");

        var root=new RectTransform {
            sizeDelta=new Vector2(800,450), pivot=new Vector2(.5f,.5f),
            localPosition=new Vector3(2,3,4),localRotation=new Quaternion(0,0,0,1),
            localScale=new Vector3(1,1,1)
        };
        var originalRoot=root.position;
        var hud=new Canvas {Rects=new[]{root}, renderMode=RenderMode.ScreenSpaceOverlay, scaleFactor=2};
        var world=new Canvas {renderMode=RenderMode.WorldSpace, scaleFactor=3};
        var window=new RenderTexture();
        var flatTarget=new RenderTexture();
        var camera=new Camera {
            enabled=true, nearClipPlane=.1f, farClipPlane=100, cullingMask=24, targetTexture=null,
            clearFlags=CameraClearFlags.Depth, useOcclusionCulling=true,
            rect=new Rect(0,0,1,1), projectionMatrix=new Matrix4x4 {Marker=19},
            worldToCameraMatrix=new Matrix4x4 {Marker=23}
        };
        camera.transform.position=new Vector3(3,4,5);
        camera.transform.rotation=new Quaternion(0,0,0,1);
        var desktop=new RigidPose(new Position(3,4,5),Orientation.Identity);
        var origin=new TrackingOrigin();
        origin.Recenter("true",new RigidPose(new Position(.2,1.6,.3),Orientation.Yaw(.3)));
        var head=new RigidPose(new Position(.4,1.7,.5),Orientation.Yaw(.5));
        var eye=new RigidPose(new Position(-.032,0,0),Orientation.Identity);
        var previousEye=TrackingMath.ComposeEye(desktop,head,eye,origin,1,false);
        var beforeCenter=origin.Center;
        var beforeYaw=origin.Yaw;

        Canvas.Instances.Clear();
        Canvas.Instances.Add(hud);
        Canvas.Instances.Add(world);
        RenderTexture.active=window;
        Camera.current=camera;
        try
        {
            int renders=0;
            for (int pass=0;pass<3;pass++)
            {
                bool expectedHud=pass!=1, failRender=pass==2;
                if (pass!=0) mode.ToggleHud();
                var scope=mode.CapturesHud(true)?new OverlayCanvasScope(camera,1,2,false):null;
                camera.RenderAction=() =>
                {
                    ++renders;
                    check(camera.targetTexture==flatTarget && camera.rect.Equals(new Rect(0,0,1,1)) &&
                        camera.projectionMatrix[0]==19 && camera.worldToCameraMatrix[0]==23,
                        "mono render uses original desktop projection and view");
                    check(camera.transform.position.Equals(new Vector3(3,4,5)) &&
                        camera.transform.rotation.Equals(new Quaternion(0,0,0,1)),
                        "mono render does not reposition the game camera");
                    check(hud.renderMode==(expectedHud?RenderMode.WorldSpace:RenderMode.ScreenSpaceOverlay) &&
                        hud.worldCamera==(expectedHud?camera:null) && world.renderMode==RenderMode.WorldSpace &&
                        world.scaleFactor==3,"toggle affects only the captured screen-space HUD");
                    RenderTexture.active=flatTarget;
                    Camera.current=null;
                    camera.clearFlags=CameraClearFlags.Nothing;
                    camera.useOcclusionCulling=false;
                    if (failRender) throw new InvalidOperationException("authored render fault");
                };
                var current=new CameraCurrentScope(camera,true);
                bool failed=false;
                try { using(current) FlatDisplayCapture.Render(camera,flatTarget,scope,desktop,current); }
                catch(InvalidOperationException error) when(error.Message=="authored render fault") {failed=true;}
                check(failed==failRender && renders==pass+1,"one original camera render per flat capture");
                check(camera.targetTexture==null && camera.rect.Equals(new Rect(0,0,1,1)) &&
                    camera.cullingMask==24 && camera.projectionMatrix[0]==19 && camera.worldToCameraMatrix[0]==23 &&
                    camera.clearFlags==CameraClearFlags.Depth && camera.useOcclusionCulling &&
                    RenderTexture.active==window && Camera.current==camera && current.Verified,
                    "camera scope unwinds after both successful and failed capture");
                check(hud.renderMode==RenderMode.ScreenSpaceOverlay && hud.worldCamera==null &&
                    hud.scaleFactor==2 && root.position.Equals(originalRoot),"desktop HUD and layout restored");
            }

            camera.transform.parent=root;
            var ancestorHud=new OverlayCanvasScope(camera,1,2,false);
            bool refused=false;
            try
            {
                using(var current=new CameraCurrentScope(camera,false))
                    FlatDisplayCapture.Render(camera,flatTarget,ancestorHud,desktop,current);
            }
            catch(InvalidOperationException error) when(error.Message.Contains("below a borrowed HUD root")) {refused=true;}
            check(refused && renders==3 && camera.targetTexture==null &&
                hud.renderMode==RenderMode.ScreenSpaceOverlay,"HUD ancestor refusal happens before borrow or render");

            var resumedEye=TrackingMath.ComposeEye(desktop,head,eye,origin,1,false);
            check(origin.Center.Equals(beforeCenter) && origin.Yaw.Equals(beforeYaw) &&
                resumedEye.Position.Equals(previousEye.Position) && resumedEye.Rotation.Equals(previousEye.Rotation),
                "normal stereo resumes from the original calibration and authored head pose");
        }
        finally
        {
            Camera.current=null;
            RenderTexture.active=null;
            Canvas.Instances.Clear();
        }
    }
}

namespace Ugevr
{
    sealed class FlatDisplayStereo : System.IDisposable
    {
        internal int Releases;
        public void Dispose() { ++Releases; }
    }
}
