using System;
using Ugevr;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityEngine
{
    static class Screen { public const int width=1920,height=1080; }
    static class Graphics
    {
        public static RenderTexture Source,Destination;
        public static void Blit(RenderTexture source,RenderTexture destination,Vector2 scale,Vector2 offset)
        {
            Source=source;
            Destination=destination;
        }
    }
}

internal static class DesktopRenderSuppressionChecks
{
    static Camera Live()
    {
        var camera=new Camera {enabled=true,cullingMask=27,clearFlags=CameraClearFlags.Skybox};
        camera.gameObject.scene=new Scene {handle=12,Valid=true,isLoaded=true};
        return camera;
    }

    static void V5Checks(Action<bool,string> check)
    {
        int sync=2, cap=45;
        var pacing=new RuntimePacing(0,()=>cap,v=>cap=v,()=>sync,v=>sync=v);
        var desktop=new DesktopRenderSuppression();
        var source=Live();
        void Tick(bool retired,bool submitting,Camera selected)
        {
            desktop.BeforeUpdate();
            check(source.cullingMask==27 && source.clearFlags==CameraClearFlags.Skybox,
                "V5 restores desktop before the hidden camera copies it");
            pacing.Observe();
            V5Presentation.AfterTick(pacing,desktop,retired,submitting,source,1,1,selected);
        }
        Tick(false,true,source);
        check(cap==45 && sync==2 && source.cullingMask==27,"V5 waits for a completed pair");
        Tick(true,true,source);
        check(cap==-1 && sync==0 && source.cullingMask==0 && source.clearFlags==CameraClearFlags.Nothing,
            "V5 releases desktop pacing and suppresses one scene pass");
        Tick(false,true,source);
        check(cap==-1 && sync==0 && source.cullingMask==27,"V5 pending fence cannot repeat a desktop skip");
        Tick(true,false,source);
        check(cap==45 && sync==2 && source.cullingMask==27,"V5 reset or no-view tick suspends overrides");
        Tick(true,true,Live());
        check(source.cullingMask==27 && !desktop.Pending,"V5 camera change cancels suppression");
        cap=72;
        Tick(true,true,source);
        check(cap==72 && sync==2,"V5 yields to a foreign frame cap");
        desktop.Restore();
        pacing.Disable();
        check(source.cullingMask==27 && source.clearFlags==CameraClearFlags.Skybox && cap==72 && sync==2,
            "V5 stop restores the desktop and preserves a foreign cap");
    }

    public static void Run(Action<bool,string> check)
    {
        V5Checks(check);
        using var lifetime=new CameraLifetime(new RenderActivity());
        var suppression=new DesktopRenderSuppression();
        lifetime.Releasing+=suppression.Restore;
        var camera=Live();
        var other=Live();
        bool Original() => camera.cullingMask==27 && camera.clearFlags==CameraClearFlags.Skybox;
        void Arm(ulong session=1) => suppression.AfterPair(camera,lifetime.Select(camera),session);
        void Acquire(ulong session=1)
        {
            Arm(session);
            suppression.BeforeUpdate();
            check(Original(),"game updates see original camera");
            suppression.BeforeDesktop(camera,false);
            check(camera.enabled && camera.targetTexture==null && camera.cullingMask==0 &&
                camera.clearFlags==CameraClearFlags.Nothing,"suppress desktop scene without disabling or redirecting camera");
        }

        Acquire();
        suppression.BeforeUpdate();
        check(Original() && !suppression.Pending,"missing end-of-frame callback cannot hold camera across updates");
        Acquire();
        suppression.Restore();
        int draws=0;
        camera.RenderAction=()=>{ ++draws; check(Original(),"both eyes and flat capture see original scene"); };
        using(new CameraState(camera))
        {
            camera.Render();
            camera.Render();
        }
        Acquire();
        suppression.Restore();
        suppression.BeforeDesktop(camera,false);
        check(Original(),"missed pair or tracking pause cannot replay suppression");
        Arm();
        suppression.Restore();
        check(!suppression.Pending && Original(),"drain cancels pending desktop pass");
        Arm();
        suppression.BeforeDesktop(other,false);
        check(Original() && other.cullingMask==27,"selection changed before automatic pass");
        Arm();
        suppression.BeforeDesktop(camera,true);
        using(var current=new CameraCurrentScope(camera,false))
            FlatDisplayCapture.Render(camera,new RenderTexture(),null,default,current);
        check(draws==3 && Original(),"flat transition leaves automatic and borrowed scene available");

        Acquire();
        var left=new RenderTexture {width=512,height=512};
        var right=new RenderTexture {width=512,height=512};
        Camera.main=camera;
        try
        {
            var spectator=new SpectatorOutput();
            var result=spectator.Present(1,1,1,left,right,SpectatorEye.Right,SpectatorSource.Upright);
            check(result.Status==SpectatorStatus.BlitIssued && Graphics.Source==right &&
                Graphics.Destination==null && draws==3,"spectator can blit submitted eye to desktop without another scene draw");
        }
        finally { Camera.main=null; Graphics.Source=Graphics.Destination=null; }
        lifetime.Select(other);
        check(Original(),"switch releases outgoing camera immediately");
        Acquire();
        camera.enabled=false;
        check(lifetime.TakeLoss() && Original() && !camera.enabled,"disabled camera restored without enabling it");
        camera.enabled=true;
        Acquire();
        SceneManager.Unload(camera.gameObject.scene);
        check(Original(),"scene unload releases borrow synchronously");
        Acquire();
        SceneManager.ChangeActive(camera.gameObject.scene,default);
        check(Original(),"active scene change releases persistent camera");

        for(int edit=1;edit<=3;edit++)
        {
            Acquire();
            if((edit&1)!=0) camera.cullingMask=13;
            if((edit&2)!=0) camera.clearFlags=CameraClearFlags.Depth;
            suppression.Restore();
            check(camera.cullingMask==((edit&1)!=0?13:27) &&
                camera.clearFlags==((edit&2)!=0?CameraClearFlags.Depth:CameraClearFlags.Skybox),
                "foreign writes win independently");
            Arm();
            check(!suppression.Pending,"foreign edit yields for this camera selection");
            lifetime.Clear();
            camera=Live();
        }
        Acquire();
        camera.cullingMask=27;
        suppression.Restore();
        Acquire(2);
        suppression.Restore();
        Arm(2);
        camera.ClearSetter=()=>throw new InvalidOperationException("clear fault");
        try { suppression.BeforeDesktop(camera,false); check(false,"expected setter failure"); }
        catch(InvalidOperationException error) when(error.Message=="clear fault") { }
        finally { camera.ClearSetter=null; }
        check(Original() && !suppression.Pending,"partial acquisition rolls back mask on exception");
        lifetime.Clear();
        Acquire();
        camera.Destroyed=true;
        check(lifetime.TakeLoss(),"destroyed camera drops ownership");
        camera=Live();
        Acquire();
        lifetime.Dispose();
        check(Original(),"shutdown restores active desktop borrow");

        using var offscreenLifetime=new CameraLifetime(new RenderActivity());
        var offscreenSuppression=new DesktopRenderSuppression();
        var offscreenMain=Live();
        offscreenMain.name="MainCamera";
        offscreenMain.cullingMask=0x48808317;
        offscreenMain.clearFlags=CameraClearFlags.Skybox;
        offscreenMain.targetTexture=new RenderTexture { width=1280, height=720, created=true };
        long offscreenToken=offscreenLifetime.Select(offscreenMain);
        offscreenSuppression.AfterPair(offscreenMain,offscreenToken,1);
        offscreenSuppression.BeforeDesktop(offscreenMain,false);
        check(offscreenMain.cullingMask==0 && offscreenMain.clearFlags==CameraClearFlags.Nothing,
            "suppression also skips scene-sized offscreen Camera.main desktop renders");
        offscreenSuppression.Restore();
        check(offscreenMain.cullingMask==0x48808317 && offscreenMain.clearFlags==CameraClearFlags.Skybox,
            "offscreen Camera.main mask and clear flags restore cleanly");

        using var faultLifetime=new CameraLifetime(new RenderActivity());
        var faultSuppression=new DesktopRenderSuppression();
        var faultCamera=Live();
        long faultToken=faultLifetime.Select(faultCamera);
        faultSuppression.AfterPair(faultCamera,faultToken,1);
        faultSuppression.BeforeDesktop(faultCamera,false);
        faultCamera.MaskSetter=()=>throw new InvalidOperationException("persistent mask restore fault");
        bool threw=false;
        try { faultSuppression.Restore(); }
        catch(InvalidOperationException error) when(error.Message=="persistent mask restore fault") { threw=true; }
        check(threw && faultCamera.clearFlags==CameraClearFlags.Skybox,
            "mask restore fault still restores clearFlags via finally");
        // Retrying Restore during Fail/OnDisable must not rethrow on the same broken camera.
        faultSuppression.Restore();
        faultCamera.MaskSetter=null;
    }
}
