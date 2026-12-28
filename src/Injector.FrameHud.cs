using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
using Valve.VR;

public partial class Injector
{
    [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern void SetHudOverlayTexture(ulong handle, IntPtr texture);
    [DllImport("UnityVRRenderBridge", CallingConvention=CallingConvention.Cdecl)] static extern int GetLastHudOverlayError();
    FrameHud frameHud;

    // A compositor overlay keeps text independent of the eye render scale.
    // Leave the game's screen canvases and their layout entirely alone.
    sealed class FrameHud : IDisposable, Ugevr.IDesktopOverride
    {
        const string HarmonyOwner = "dev.codex.unityvrinjector.framehud.skipdesktop";
        [ThreadStatic] static FrameHud activeSkipper;
        readonly Harmony harmony = new Harmony(HarmonyOwner);
        readonly MethodInfo prepareAndCullMethod;
        readonly MethodInfo renderListMethod;
        bool prepareAndCullPatched;
        bool renderListPatched;
        readonly MethodInfo draw = typeof(ScriptableRenderContext).GetMethod("DrawUIOverlay",new[]{typeof(Camera)});
        readonly object[] drawArgs = new object[1];
        readonly CVROverlay overlay;
        readonly CommandBuffer commands;
        readonly Injector owner;
        RenderTexture hud;
        IntPtr hudPtr;
        ulong handle;
        int drawn=-1;
        int presented=-1;
        readonly int interval;
        bool visible;
        Exception fault;
        readonly Type additional=Type.GetType("UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData, Unity.RenderPipelines.HighDefinition.Runtime");
        readonly EventInfo custom;
        readonly PropertyInfo hasCustom;
        readonly Delegate renderHud;
        Component owned;
        Camera source;
        Camera maskedCamera;
        int savedMask;
        bool maskYielded;
        int loggedCamera;

        public static bool IsSupported()
        {
            if (!Application.unityVersion.StartsWith("6000.", StringComparison.Ordinal) ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
                return false;
            var pipeline = Ugevr.UnityPipelineAccess.GetPipeline?.Invoke();
            return pipeline?.GetType().FullName == "UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset" &&
                typeof(ScriptableRenderContext).GetMethod("DrawUIOverlay", new[] { typeof(Camera) }) != null &&
                Type.GetType("UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData, Unity.RenderPipelines.HighDefinition.Runtime") != null;
        }

        public FrameHud(Injector owner, int interval = 1)
        {
            this.owner=owner;
            this.interval=interval < 1 ? 1 : (interval > 12 ? 12 : interval);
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
            try
            {
                var hpType=pipeline.GetType().Assembly.GetType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline",false);
                if(hpType!=null)
                {
                    foreach(var m in hpType.GetMethods(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic))
                    {
                        var ps=m.GetParameters();
                        if(m.Name=="PrepareAndCullCamera" && ps.Length>=1 && ps[0].ParameterType==typeof(Camera))
                            prepareAndCullMethod=m;
                        else if(m.Name=="Render" && ps.Length==2 && ps[0].ParameterType==typeof(ScriptableRenderContext) && ps[1].ParameterType==typeof(List<Camera>))
                            renderListMethod=m;
                    }
                }
                if(prepareAndCullMethod!=null && this.interval>1)
                {
                    var prefix=typeof(FrameHud).GetMethod("OnPrepareAndCullCamera",BindingFlags.Static|BindingFlags.NonPublic);
                    harmony.Patch(prepareAndCullMethod,prefix:new HarmonyMethod(prefix));
                    prepareAndCullPatched=true;
                }
                if(renderListMethod!=null)
                {
                    var rPrefix=typeof(FrameHud).GetMethod("OnRenderCameraList",BindingFlags.Static|BindingFlags.NonPublic);
                    harmony.Patch(renderListMethod,prefix:new HarmonyMethod(rPrefix));
                    renderListPatched=true;
                }
            }
            catch
            {
                try { harmony.UnpatchSelf(); } catch { }
                prepareAndCullPatched=false; renderListPatched=false;
            }
            RenderPipelineManager.endCameraRendering+=Capture;
        }

        static bool OnRenderCameraList(ScriptableRenderContext renderContext, List<Camera> cameras)
        {
            var hud=activeSkipper;
            if(hud==null || cameras==null || cameras.Count!=1 || !ReferenceEquals(cameras[0],hud.source)) return true;
            if(hud.owner.suppressingHudCapture || !hud.visible || hud.hud==null || hud.hudPtr==IntPtr.Zero) return true;
            if(!hud.ShouldSkipDesktopFrame())
                hud.Capture(renderContext,cameras[0]);
            return false;
        }

        static bool OnPrepareAndCullCamera(Camera camera, ref bool __result)
        {
            var hud=activeSkipper;
            if(hud==null || camera==null || !ReferenceEquals(camera,hud.source)) return true;
            if(!hud.ShouldSkipDesktopFrame()) return true;
            __result=false;
            return false;
        }

        bool ShouldSkipDesktopFrame()
        {
            return interval>1 && visible && hud!=null && hudPtr!=IntPtr.Zero && drawn>=0 &&
                !owner.suppressingHudCapture && unchecked(Time.frameCount-drawn)<interval;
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
            if(renderListPatched && hud!=null && hudPtr!=IntPtr.Zero)
            {
                activeSkipper=this;
                if(loggedCamera!=camera.GetInstanceID())
                {
                    loggedCamera=camera.GetInstanceID();
                    UnityEngine.Debug.Log("FRAME_HUD direct desktop HUD "+camera.name+" interval="+interval);
                }
                return;
            }
            owned=data;
            custom.AddEventHandler(data,renderHud);
            if(prepareAndCullPatched || renderListPatched) activeSkipper=this;
            // Zero the desktop culling mask so HDRP's PrepareAndCullCamera skips
            // culling the full scene before invoking customRender.
            if(!maskYielded && ReferenceEquals(maskedCamera,null))
            {
                int currentMask=camera.cullingMask;
                if(currentMask!=0)
                {
                    savedMask=currentMask;
                    maskedCamera=camera;
                    try { camera.cullingMask=0; }
                    catch
                    {
                        maskedCamera=null;
                        maskYielded=true;
                    }
                }
            }
        }

        public void Restore()
        {
            if(ReferenceEquals(activeSkipper,this)) activeSkipper=null;
            var masked=maskedCamera;
            maskedCamera=null;
            if(!ReferenceEquals(masked,null) && masked!=null)
            {
                if(masked.cullingMask==0) masked.cullingMask=savedMask;
                else maskYielded=true;
            }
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
                maskYielded=false;
                UnityEngine.Debug.Log("FRAME_HUD skipping desktop "+source.name+" interval="+interval);
            }
            if(interval>1 && visible && hud!=null && hudPtr!=IntPtr.Zero && drawn>=0 &&
                unchecked(Time.frameCount-drawn)<interval)
                return;
            Capture(context,source);
        }

        void Capture(ScriptableRenderContext context, Camera camera)
        {
            if(!owner.active || owner.draining || owner.quitting || owner.tracking.Paused ||
                owner.suppressingHudCapture ||
                fault!=null || drawn==Time.frameCount || !camera || camera.targetTexture!=null ||
                camera.cameraType!=CameraType.Game || camera.targetDisplay!=0) return;
            if(interval>1 && visible && hud!=null && hudPtr!=IntPtr.Zero && drawn>=0 &&
                unchecked(Time.frameCount-drawn)<interval) return;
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
                    hudPtr=hud.GetNativeTexturePtr();
                    if(hudPtr==IntPtr.Zero) throw new InvalidOperationException("Frame HUD texture unavailable.");
                    UnityEngine.Debug.Log("FRAME_HUD "+w+"x"+h+" camera="+camera.name);
                }
                commands.Clear();
                commands.SetRenderTarget(hud);
                commands.SetViewport(new Rect(0,0,w,h));
                commands.ClearRenderTarget(true,true,Color.clear);
                context.ExecuteCommandBuffer(commands);
                drawArgs[0]=camera;
                try { draw.Invoke(context,drawArgs); }
                finally
                {
                    drawArgs[0]=null;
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
            if(hud==null || hudPtr==IntPtr.Zero) { Hide(); return; }
            bool shouldPresent=Ugevr.HdrpStereoCapability.ShouldPresentHudUpdate(
                Time.frameCount,drawn,presented,interval,visible,out bool shouldHide);
            if(shouldHide) { Hide(); return; }
            if(!shouldPresent) return;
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
            if(!visible)
            {
                var texture=new Texture_t {handle=hudPtr,eType=ETextureType.DirectX,eColorSpace=EColorSpace.Gamma};
                Check(overlay.SetOverlayTexture(handle,ref texture));
                Check(overlay.ShowOverlay(handle));
                visible=true;
                presented=drawn;
            }
            else
            {
                int nativeErr=GetLastHudOverlayError();
                if(nativeErr!=0)
                    Check((EVROverlayError)nativeErr);
                // Hand off subsequent HUD updates to the native render thread alongside eye Submit
                // so the Unity main thread does not stall on OpenVR overlay synchronization.
                SetHudOverlayTexture(handle,hudPtr);
                presented=drawn;
            }
        }

        public void Hide()
        {
            SetHudOverlayTexture(0,IntPtr.Zero);
            if(visible) overlay.HideOverlay(handle);
            visible=false;
            presented=-1;
        }

        void DropTexture()
        {
            Hide();
            if(handle!=0) overlay.ClearOverlayTexture(handle);
            if(hud) UnityEngine.Object.Destroy(hud);
            hud=null;
            hudPtr=IntPtr.Zero;
        }

        public void Dispose()
        {
            RenderPipelineManager.endCameraRendering-=Capture;
            if(prepareAndCullPatched && prepareAndCullMethod!=null)
            {
                try { harmony.Unpatch(prepareAndCullMethod,HarmonyPatchType.All,HarmonyOwner); }
                catch {}
                prepareAndCullPatched=false;
            }
            if(renderListPatched && renderListMethod!=null)
            {
                try { harmony.Unpatch(renderListMethod,HarmonyPatchType.All,HarmonyOwner); }
                catch {}
                renderListPatched=false;
            }
            if(ReferenceEquals(activeSkipper,this)) activeSkipper=null;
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
