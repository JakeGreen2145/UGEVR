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
        readonly EventInfo begin,end;
        readonly Delegate onBegin,onEnd;
        readonly Type additional;
        readonly PropertyInfo renderType,stack,post;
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
            begin=manager.GetEvent("beginCameraRendering");
            end=manager.GetEvent("endCameraRendering");
            onBegin=Bind(begin,"Begin");
            onEnd=Bind(end,"End");
            additional=Type.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime",true);
            renderType=additional.GetProperty("renderType");
            stack=additional.GetProperty("cameraStack");
            post=additional.GetProperty("renderPostProcessing");
            if(current==null || renderType==null || stack==null || post==null)
                throw new InvalidOperationException("Missing URP camera or pipeline settings.");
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

        bool Eligible(Camera selected)
        {
            var data=selected.GetComponent(additional);
            if(data==null) return true;
            return renderType.GetValue(data,null).ToString()=="Base" &&
                   !(bool)post.GetValue(data,null) && stack.GetValue(data,null) is IList cameras && cameras.Count==0;
        }

        void Begin<T>(T context,Camera rendering) { Observe(rendering,0); }
        void End<T>(T context,Camera rendering) { Observe(rendering,1); }

        void Observe(Camera rendering,int expected)
        {
            // Never propagate errors through the game's render callback.
            try
            {
                if(phase!=expected || rendering!=camera || !Matches()) { changed=true; return; }
                ++phase;
                if(expected==0 && evidence!=null) evidence.Observe(rendering);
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
            if(!ReferenceEquals(camera,null)) { changed=true; throw new InvalidOperationException("Recursive URP render."); }
            if(!ReferenceEquals(Select(),pipeline))
                throw new InvalidOperationException("Universal Render Pipeline asset changed between eyes.");
            if(selected==null || selected.targetTexture==null || !Eligible(selected))
                throw new InvalidOperationException("URP 7 requires a single base camera without overlays or post-processing.");
            try
            {
                asset=pipeline; camera=selected; target=selected.targetTexture;
                view=selected.worldToCameraMatrix; projection=selected.projectionMatrix;
                evidence=sample; changed=false; phase=0;
                begin.AddEventHandler(null,onBegin);
                try
                {
                    end.AddEventHandler(null,onEnd);
                    try { camera.Render(); }
                    finally { end.RemoveEventHandler(null,onEnd); }
                }
                finally { begin.RemoveEventHandler(null,onBegin); }
                if(changed || phase!=2 || !Matches() || !Eligible(selected))
                    throw new InvalidOperationException("URP eye camera callbacks missing, nested or changed during render.");
            }
            finally { camera=null; asset=null; target=null; evidence=null; }
        }
    }
}
