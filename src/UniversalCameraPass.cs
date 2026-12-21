using System;
using System.Collections;
using System.Reflection;
using UnityEngine;

namespace Ugevr
{
    // The plugin also loads on Unity 2017. Bind the retained SRP events only
    // when the user selects this Unity 2019 Mono route.
    internal sealed class UniversalCameraPass
    {
        readonly PropertyInfo current;
        readonly MethodInfo addBegin,removeBegin,addEnd,removeEnd;
        readonly object[] beginArg,endArg;
        readonly Type additional;
        readonly PropertyInfo renderType,stack,post,clearDepth;
        readonly object baseRenderType,overlayRenderType;
        Camera overlay;
        CameraState overlayState;
        Matrix4x4 overlayProjection;
        int overlayMask;
        Camera camera;
        RenderTexture target;
        object asset;
        Matrix4x4 view,projection;
        EyeView evidence;
        int phase;
        bool changed;

        public UniversalCameraPass()
        {
            if(Application.unityVersion!="2019.4.31f1")
                throw new InvalidOperationException("The URP 7 camera route requires Unity 2019.4.31f1.");
            current=typeof(UnityEngine.Rendering.GraphicsSettings).GetProperty("currentRenderPipeline");
            var manager=typeof(Camera).Assembly.GetType("UnityEngine.Rendering.RenderPipelineManager",true);
            var begin=manager.GetEvent("beginCameraRendering");
            var end=manager.GetEvent("endCameraRendering");
            var onBegin=Bind(begin,"Begin");
            var onEnd=Bind(end,"End");
            addBegin=begin.GetAddMethod();
            removeBegin=begin.GetRemoveMethod();
            addEnd=end.GetAddMethod();
            removeEnd=end.GetRemoveMethod();
            beginArg=new object[]{onBegin};
            endArg=new object[]{onEnd};
            additional=Type.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime",true);
            renderType=additional.GetProperty("renderType");
            stack=additional.GetProperty("cameraStack");
            clearDepth=additional.GetProperty("clearDepth");
            post=additional.GetProperty("renderPostProcessing");
            if(current==null || renderType==null || stack==null || post==null)
                throw new InvalidOperationException("Missing URP camera or pipeline settings.");
            baseRenderType=Enum.Parse(renderType.PropertyType,"Base");
            overlayRenderType=Enum.Parse(renderType.PropertyType,"Overlay");
        }

        Delegate Bind(EventInfo hook,string name)
        {
            if(hook==null) throw new InvalidOperationException("Missing URP camera event: "+name);
            var args=hook.EventHandlerType.GetMethod("Invoke").GetParameters();
            if(args.Length!=2 || args[0].ParameterType.FullName!="UnityEngine.Rendering.ScriptableRenderContext" ||
               args[1].ParameterType!=typeof(Camera))
                throw new InvalidOperationException("Unsupported URP camera callback.");
            var method=GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic);
            return Delegate.CreateDelegate(hook.EventHandlerType,this,method.MakeGenericMethod(args[0].ParameterType));
        }

        bool Eligible(Camera selected,Camera child)
        {
            var data=selected.GetComponent(additional);
            if(data==null) return ReferenceEquals(child,null);
            if(!Equals(renderType.GetValue(data,null),baseRenderType) || (bool)post.GetValue(data,null) ||
               !(stack.GetValue(data,null) is IList cameras)) return false;
            if(ReferenceEquals(child,null)) return cameras.Count==0;
            if(child==null || cameras.Count!=1 || !ReferenceEquals(cameras[0],child) ||
               !ViewmodelPass.Compatible(selected,child) || clearDepth==null) return false;
            var extra=child.GetComponent(additional);
            return extra!=null && Equals(renderType.GetValue(extra,null),overlayRenderType) &&
                   (bool)clearDepth.GetValue(extra,null) && !(bool)post.GetValue(extra,null);
        }

        void Begin<T>(T context,Camera rendering) { Observe(rendering,0); }
        void End<T>(T context,Camera rendering) { Observe(rendering,1); }

        void Observe(Camera rendering,int expected)
        {
            // Never propagate errors through the game's render callback.
            try
            {
                if(phase%2!=expected || phase>= (overlay==null?2:4) ||
                   rendering!=(phase<2?camera:overlay) || !Matches()) { changed=true; return; }
                ++phase;
                if(phase==3) overlayState.ObserveCulling(rendering);
                if(phase==1 && evidence!=null) evidence.Observe(rendering);
            }
            catch(Exception) { changed=true; }
        }

        bool Matches()
        {
            if(camera==null || target==null || camera.targetTexture!=target ||
               !ReferenceEquals(current.GetValue(null,null),asset)) return false;
            var v=camera.worldToCameraMatrix;
            var p=camera.projectionMatrix;
            for(int i=0;i<16;i++) if(v[i]!=view[i] || p[i]!=projection[i]) return false;
            if(!ReferenceEquals(overlay,null))
            {
                if(overlay==null || !overlay.isActiveAndEnabled || overlay.targetTexture!=target ||
                   overlay.cullingMask!=overlayMask || !UnityValue.Same(overlay.pixelRect, camera.pixelRect)) return false;
                v=overlay.worldToCameraMatrix;
                p=overlay.projectionMatrix;
                for(int i=0;i<16;i++) if(v[i]!=view[i] || p[i]!=overlayProjection[i]) return false;
            }
            return true;
        }

        public object Select()
        {
            var pipeline=current.GetValue(null,null);
            if(pipeline==null || pipeline.GetType().Assembly!=additional.Assembly ||
               pipeline.GetType().FullName!="UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset")
                throw new InvalidOperationException("Expected an active Universal Render Pipeline asset.");
            return pipeline;
        }

        public void Render(Camera selected,EyeView sample,object pipeline)
        {
            RenderPairMember(selected,sample,pipeline,null,default(Matrix4x4));
        }

        public void RenderStack(Camera selected,EyeView sample,object pipeline,Camera child,Matrix4x4 childProjection)
        {
            if(!ReferenceEquals(camera,null)) { changed=true; throw new InvalidOperationException("Recursive URP render."); }
            if(!CameraLifetime.DesktopCandidate(child) || selected==null || !Eligible(selected,child))
                throw new InvalidOperationException("Expected one aligned URP depth-clearing overlay without post-processing.");
            var desktop=child.rect;
            using(var restore=CameraState.ForViewmodel(child))
            {
                // Equal pixel rectangles prevent URP from rescaling the overlay projection.
                child.targetTexture=selected.targetTexture;
                child.rect=selected.rect;
                child.worldToCameraMatrix=selected.worldToCameraMatrix;
                child.projectionMatrix=childProjection;
                restore.PrepareEyeCulling(false);
                overlayState=restore;
                try { RenderPairMember(selected,sample,pipeline,child,childProjection); }
                finally { overlayState=null; }
                restore.VerifyEyeCulling();
            }
            if(!CameraLifetime.DesktopCandidate(child) || !UnityValue.Same(child.rect, desktop))
                throw new InvalidOperationException("URP overlay did not return to the desktop.");
        }

        void RenderPairMember(Camera selected,EyeView sample,object pipeline,Camera child,Matrix4x4 childProjection)
        {
            if(!ReferenceEquals(camera,null)) { changed=true; throw new InvalidOperationException("Recursive URP render."); }
            if(!ReferenceEquals(Select(),pipeline))
                throw new InvalidOperationException("Universal Render Pipeline asset changed between eyes.");
            if(selected==null || selected.targetTexture==null || !Eligible(selected,child))
                throw new InvalidOperationException("URP 7 requires the selected base and exact overlay membership without post-processing.");
            try
            {
                overlay=child; overlayProjection=childProjection; overlayMask=child==null?0:child.cullingMask;
                asset=pipeline; camera=selected; target=selected.targetTexture;
                view=selected.worldToCameraMatrix; projection=selected.projectionMatrix;
                evidence=sample; changed=false; phase=0;
                addBegin.Invoke(null,beginArg);
                try
                {
                    addEnd.Invoke(null,endArg);
                    try { camera.Render(); }
                    finally { removeEnd.Invoke(null,endArg); }
                }
                finally { removeBegin.Invoke(null,beginArg); }
                if(changed || phase!=(child==null?2:4) || !Matches() || !Eligible(selected,child))
                    throw new InvalidOperationException("URP eye camera callbacks missing, nested or changed during render.");
            }
            finally { overlay=null; camera=null; asset=null; target=null; evidence=null; }
        }
    }
}
