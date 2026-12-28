using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using Valve.VR;

public partial class Injector
{
    FrameHud frameHud;

    // A compositor overlay keeps text independent of the eye render scale.
    // Leave the game's screen canvases and their layout entirely alone.
    sealed class FrameHud : IDisposable, Ugevr.IDesktopOverride
    {
        readonly MethodInfo draw = typeof(ScriptableRenderContext).GetMethod("DrawUIOverlay",new[]{typeof(Camera)});
        readonly CVROverlay overlay;
        readonly CommandBuffer commands;
        readonly Injector owner;
        RenderTexture hud;
        ulong handle;
        int drawn=-1;
        bool visible;
        Exception fault;
        readonly Type additional=Type.GetType("UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData, Unity.RenderPipelines.HighDefinition.Runtime");
        readonly EventInfo custom;
        readonly PropertyInfo hasCustom;
        readonly Delegate renderHud;
        Component owned;
        Camera source;
        int loggedCamera;

        public FrameHud(Injector owner)
        {
            this.owner=owner;
            var pipeline=Ugevr.UnityPipelineAccess.GetPipeline?.Invoke();
            if(draw==null || additional==null || !Application.unityVersion.StartsWith("6000.",StringComparison.Ordinal) ||
                pipeline?.GetType().FullName!="UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset" ||
                SystemInfo.graphicsDeviceType!=GraphicsDeviceType.Direct3D11)
                throw new NotSupportedException("Frame compositor HUD requires Unity 6 HDRP on D3D11.");
            overlay=OpenVR.Overlay;
            if(overlay==null) throw new InvalidOperationException("OpenVR overlays unavailable.");
            // HDRP is supplied by the game. A missing hook only costs the desktop draw.
            custom=additional.GetEvent("customRender");
            hasCustom=additional.GetProperty("hasCustomRender");
            if(custom!=null && hasCustom!=null)
                renderHud=Delegate.CreateDelegate(custom.EventHandlerType,this,GetType().GetMethod("DrawOnly",BindingFlags.NonPublic|BindingFlags.Instance),false);
            commands=new CommandBuffer { name="UGEVR Frame HUD" };
            RenderPipelineManager.endCameraRendering+=Capture;
        }

        public void BeforeDesktop(Camera camera)
        {
            // Never replace a game's custom renderer or suppress offscreen cameras.
            // The desktop scope removes our delegate before either manual eye render.
            if(renderHud==null || !visible || camera.targetTexture!=null || camera.cameraType!=CameraType.Game ||
                camera.targetDisplay!=0 || !ReferenceEquals(owned,null)) return;
            var data=camera.GetComponent(additional);
            if(!data || (bool)hasCustom.GetValue(data,null)) return;
            source=camera;
            owned=data;
            custom.AddEventHandler(data,renderHud);
        }

        public void Restore()
        {
            var data=owned;
            owned=null;
            source=null;
            if(!ReferenceEquals(data,null)) custom.RemoveEventHandler(data,renderHud);
        }

        void DrawOnly(ScriptableRenderContext context,object hdCamera)
        {
            if(source && loggedCamera!=source.GetInstanceID())
            {
                loggedCamera=source.GetInstanceID();
                UnityEngine.Debug.Log("FRAME_HUD skipping desktop "+source.name);
            }
            Capture(context,source);
        }

        void Capture(ScriptableRenderContext context, Camera camera)
        {
            if(!owner.active || owner.draining || owner.quitting || owner.tracking.Paused ||
                fault!=null || drawn==Time.frameCount || !camera || camera.targetTexture!=null ||
                camera.cameraType!=CameraType.Game || camera.targetDisplay!=0) return;
            try
            {
                int w=Screen.width,h=Screen.height;
                if(w<1 || h<1) return;
                if(w>4096 || h>4096) throw new NotSupportedException("Frame HUD supports displays up to 4096 pixels per axis.");
                if(!hud || !hud.IsCreated() || hud.width!=w || hud.height!=h)
                {
                    DropTexture();
                    hud=new RenderTexture(w,h,24,RenderTextureFormat.ARGB32);
                    if(!hud.Create()) throw new InvalidOperationException("Cannot allocate Frame HUD.");
                    UnityEngine.Debug.Log("FRAME_HUD "+w+"x"+h+" camera="+camera.name);
                }
                commands.Clear();
                commands.SetRenderTarget(hud);
                commands.SetViewport(new Rect(0,0,w,h));
                commands.ClearRenderTarget(true,true,Color.clear);
                context.ExecuteCommandBuffer(commands);
                try { draw.Invoke(context,new object[]{camera}); }
                finally
                {
                    commands.Clear();
                    commands.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
                    context.ExecuteCommandBuffer(commands);
                    context.Submit();
                }
                drawn=Time.frameCount;
            }
            // Fail at the injector boundary instead of throwing into the game's SRP.
            catch(Exception e) { fault=e; }
        }

        static void Check(EVROverlayError result)
        {
            if(result!=EVROverlayError.None) throw new InvalidOperationException("Frame HUD: "+result);
        }

        public void Present()
        {
            if(fault!=null) throw new InvalidOperationException("Frame HUD capture failed.",fault);
            if(drawn!=Time.frameCount || hud==null) { Hide(); return; }
            if(handle==0)
            {
                Check(overlay.CreateOverlay("ugevr.frame.hud."+Guid.NewGuid().ToString("N"),"UGEVR HUD",ref handle));
                var m=new HmdMatrix34_t {m0=1,m5=1,m10=1,m11=-1.6f};
                Check(overlay.SetOverlayTransformTrackedDeviceRelative(handle,0,ref m));
                Check(overlay.SetOverlayWidthInMeters(handle,1.85f));
                // DrawUIOverlay uses screen coordinates even on our D3D11 target.
                var bounds=new VRTextureBounds_t {uMin=0,uMax=1,vMin=1,vMax=0};
                Check(overlay.SetOverlayTextureBounds(handle,ref bounds));
                Check(overlay.SetOverlayFlag(handle,VROverlayFlags.IsPremultiplied,true));
            }
            var texture=new Texture_t {handle=hud.GetNativeTexturePtr(),eType=ETextureType.DirectX,eColorSpace=EColorSpace.Gamma};
            if(texture.handle==IntPtr.Zero) throw new InvalidOperationException("Frame HUD texture unavailable.");
            Check(overlay.SetOverlayTexture(handle,ref texture));
            if(!visible) { Check(overlay.ShowOverlay(handle)); visible=true; }
        }

        public void Hide()
        {
            if(visible) overlay.HideOverlay(handle);
            visible=false;
        }

        void DropTexture()
        {
            Hide();
            if(handle!=0) overlay.ClearOverlayTexture(handle);
            if(hud) UnityEngine.Object.Destroy(hud);
            hud=null;
        }

        public void Dispose()
        {
            RenderPipelineManager.endCameraRendering-=Capture;
            try { Restore(); }
            finally
            {
                DropTexture();
                if(handle!=0) overlay.DestroyOverlay(handle);
                commands.Release();
            }
        }
    }
}
