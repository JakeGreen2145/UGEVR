using System;
using System.Reflection;
using UnityEngine;

namespace Ugevr
{
    // HDRP 7 keys its HDCamera history by Camera and XR multipass id.
    // Never render the desktop camera into either history.
    internal sealed class HighDefinitionCameraPass : IDisposable
    {
        static readonly object BoxedTrue = true;
        readonly PropertyInfo current,custom;
        readonly MethodInfo addBegin,removeBegin,addEnd,removeEnd;
        readonly object[] beginArg,endArg;
        readonly Type additional;
        readonly MethodInfo copy;
        readonly FieldInfo persistent,dynamicResolution,passthrough,antialiasing;
        readonly object taaMode,noneMode;
        readonly object[] copyArgs=new object[1];
        readonly FieldInfo[] extra;
        readonly Camera[] eyes=new Camera[2];
        readonly Component[] eyeAdditional=new Component[2];
        readonly RenderTexture[] targets=new RenderTexture[2];
        Camera owner,rendering;
        Component ownerAdditional;
        TemporalHistory temporal;
        bool usingTaa;
        public bool ResetHistoryOnFrameGap { get; set; }
        object asset;
        Matrix4x4 view,projection;
        EyeView evidence;
        int phase,index;
        bool changed;

        public HighDefinitionCameraPass()
        {
            if(Application.unityVersion!="2019.4.31f1")
                throw new InvalidOperationException("The HDRP 7 camera route requires Unity 2019.4.31f1.");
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
            additional=Type.GetType("UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData, Unity.RenderPipelines.HighDefinition.Runtime",true);
            copy=additional.GetMethod("CopyTo",new[]{additional});
            persistent=Field("hasPersistentHistory");
            dynamicResolution=Field("allowDynamicResolution");
            passthrough=Field("fullscreenPassthrough");
            antialiasing=Field("antialiasing");
            taaMode=Enum.Parse(antialiasing.FieldType,"TemporalAntialiasing");
            noneMode=Enum.Parse(antialiasing.FieldType,"None");
            custom=additional.GetProperty("hasCustomRender");
            // HDAdditionalCameraData.CopyTo omits these settings in 7.7.1.
            extra=new[]{Field("taaSharpenStrength"),Field("stopNaNs"),Field("SMAAQuality"),Field("flipYMode"),
                        Field("invertFaceCulling"),Field("probeLayerMask")};
            if(current==null || copy==null || custom==null)
                throw new InvalidOperationException("Missing HDRP camera or pipeline settings.");
        }

        FieldInfo Field(string name)
        {
            return additional.GetField(name) ?? throw new MissingFieldException(additional.FullName,name);
        }

        Delegate Bind(EventInfo hook,string name)
        {
            if(hook==null) throw new InvalidOperationException("Missing HDRP camera event: "+name);
            var args=hook.EventHandlerType.GetMethod("Invoke").GetParameters();
            if(args.Length!=2 || args[0].ParameterType.FullName!="UnityEngine.Rendering.ScriptableRenderContext" ||
               args[1].ParameterType!=typeof(Camera))
                throw new InvalidOperationException("Unsupported HDRP camera callback.");
            var method=GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic);
            return Delegate.CreateDelegate(hook.EventHandlerType,this,method.MakeGenericMethod(args[0].ParameterType));
        }

        public object Select()
        {
            var pipeline=current.GetValue(null,null);
            if(pipeline==null || pipeline.GetType().Assembly!=additional.Assembly ||
               pipeline.GetType().FullName!="UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset")
                throw new InvalidOperationException("Expected an active High Definition Render Pipeline asset.");
            return pipeline;
        }

        void Begin<T>(T context,Camera camera) { Observe(camera,0); }
        void End<T>(T context,Camera camera) { Observe(camera,1); }

        bool Matches(Camera camera)
        {
            if(camera==null || camera!=rendering || camera.enabled || camera.targetTexture!=targets[index] ||
               !ReferenceEquals(current.GetValue(null,null),asset)) return false;
            var v=camera.worldToCameraMatrix;
            var p=camera.projectionMatrix;
            for(int i=0;i<16;i++) if(v[i]!=view[i] || p[i]!=projection[i]) return false;
            return true;
        }

        void Observe(Camera camera,int expected)
        {
            try
            {
                if(phase!=expected || !Matches(camera)) { changed=true; return; }
                ++phase;
                if(expected==0 && evidence!=null) evidence.RecordEye(camera);
            }
            catch(Exception) { changed=true; }
        }

        // Bind only when the selected game camera actually requests TAA.
        sealed class TemporalHistory
        {
            readonly MethodInfo lookup,previous,current;
            readonly FieldInfo jitter,reset;
            readonly int[] lastFrame=new int[2];
            readonly object[] lookupArgs=new object[]{null,0};
            readonly object[] slotArgs;
            readonly object[] written=new object[2],read=new object[2];
            Vector4 leftJitter;

            public TemporalHistory(Assembly assembly)
            {
                const string ns="UnityEngine.Rendering.HighDefinition.";
                var type=assembly.GetType(ns+"HDCamera",true);
                lookup=type.GetMethod("GetOrCreate",new[]{typeof(Camera),typeof(int)});
                previous=type.GetMethod("GetPreviousFrameRT",new[]{typeof(int)});
                current=type.GetMethod("GetCurrentFrameRT",new[]{typeof(int)});
                jitter=type.GetField("taaJitter");
                reset=type.GetField("resetPostProcessingHistory",BindingFlags.NonPublic|BindingFlags.Instance);
                int slot=Convert.ToInt32(Enum.Parse(assembly.GetType(ns+"HDCameraFrameHistoryType",true),"TemporalAntialiasing"));
                slotArgs=new object[]{slot};
                if(lookup==null || previous==null || current==null || jitter==null)
                    throw new InvalidOperationException("HDRP TAA history API unavailable.");
            }

            object LookupCamera(Camera camera)
            {
                lookupArgs[0]=camera;
                try { return lookup.Invoke(null,lookupArgs); }
                finally { lookupArgs[0]=null; }
            }

            // Object motion only describes the immediately preceding Unity
            // tick. A retained eye may have missed that tick while waiting
            // for pose or submission. Reset only the private HDRP histories.
            public void Prepare(Camera camera,int eye)
            {
                if(reset==null) throw new InvalidOperationException("HDRP post-process reset unavailable.");
                if(written[eye]!=null && unchecked(Time.frameCount-lastFrame[eye])!=1)
                    reset.SetValue(LookupCamera(camera),BoxedTrue);
            }

            public void Check(Camera camera,int eye)
            {
                var hd=LookupCamera(camera);
                var offset=(Vector4)jitter.GetValue(hd);
                if(UnityValue.Same(offset, Vector4.zero) || (eye==1 && !UnityValue.Same(leftJitter, offset)))
                    throw new InvalidOperationException("HDRP eye jitter missing or out of phase.");
                if(eye==0) leftJitter=offset;
                var before=previous.Invoke(hd,slotArgs);
                var after=current.Invoke(hd,slotArgs);
                if(before==null || after==null || ReferenceEquals(before,after) ||
                   (written[eye]!=null && !ReferenceEquals(written[eye],before)) ||
                   ReferenceEquals(before,written[1-eye]) || ReferenceEquals(after,written[1-eye]) ||
                   ReferenceEquals(before,read[1-eye]) || ReferenceEquals(after,read[1-eye]))
                    throw new InvalidOperationException("HDRP TAA history missing, shared or discontinuous.");
                lastFrame[eye]=Time.frameCount;
                written[eye]=after;
                read[eye]=before;
            }
        }

        Camera Create(int eye)
        {
            var go=new GameObject("UGEVR HDRP eye "+eye);
            go.hideFlags=HideFlags.HideAndDontSave;
            try
            {
                var camera=go.AddComponent<Camera>();
                camera.enabled=false;
                eyeAdditional[eye]=go.AddComponent(additional);
                return camera;
            }
            catch { UnityEngine.Object.Destroy(go); throw; }
        }

        public void Render(Camera source,EyeView sample,object pipeline,int eye)
        {
            if(!ReferenceEquals(rendering,null)) { changed=true; throw new InvalidOperationException("Recursive HDRP render."); }
            try
            {
                if(source==null || source.targetTexture==null || !ReferenceEquals(Select(),pipeline))
                    throw new InvalidOperationException("HDRP source, target or pipeline changed.");
                var data=(owner==source && ownerAdditional!=null)?ownerAdditional:source.GetComponent(additional);
                var mode=data==null?null:antialiasing.GetValue(data);
                bool taa=Equals(mode,taaMode);
                if(data==null || (bool)custom.GetValue(data,null) || (bool)dynamicResolution.GetValue(data) ||
                   (bool)passthrough.GetValue(data) || (!taa && !Equals(mode,noneMode)))
                    throw new InvalidOperationException("HDRP requires standard HD camera data with None or TAA and without dynamic resolution or passthrough.");
                if(owner!=source || !ReferenceEquals(asset,pipeline) || usingTaa!=taa ||
                   (!ReferenceEquals(targets[eye],null) && targets[eye]!=source.targetTexture))
                {
                    if(eye!=0) throw new InvalidOperationException("HDRP eye generation changed mid-pair.");
                    Dispose();
                }
                usingTaa=taa;
                if(taa && temporal==null) temporal=new TemporalHistory(additional.Assembly);
                owner=source;
                ownerAdditional=data;
                asset=pipeline;
                index=eye;
                targets[eye]=source.targetTexture;
                if(eyes[eye]==null) eyes[eye]=Create(eye);
                var camera=rendering=eyes[eye];
                camera.CopyFrom(source);
                camera.enabled=false;
                // HDRP normally asks Unity for previous model matrices during
                // the motion pass. Set the flags before culling on owned eyes.
                if(taa) camera.depthTextureMode|=DepthTextureMode.MotionVectors|DepthTextureMode.Depth;
                camera.transform.position=source.transform.position;
                camera.transform.rotation=source.transform.rotation;
                camera.targetTexture=source.targetTexture;
                camera.worldToCameraMatrix=view=source.worldToCameraMatrix;
                camera.projectionMatrix=projection=source.projectionMatrix;
                camera.ResetCullingMatrix();
                var hd=eyeAdditional[eye]!=null?eyeAdditional[eye]:camera.GetComponent(additional);
                copyArgs[0]=hd;
                try { copy.Invoke(data,copyArgs); }
                finally { copyArgs[0]=null; }
                for(int i=0;i<extra.Length;i++)
                {
                    var field=extra[i];
                    field.SetValue(hd,field.GetValue(data));
                }
                persistent.SetValue(hd,BoxedTrue);
                if(taa && ResetHistoryOnFrameGap) temporal.Prepare(camera,eye);
                phase=0; changed=false; evidence=sample;
                addBegin.Invoke(null,beginArg);
                try
                {
                    addEnd.Invoke(null,endArg);
                    try { camera.Render(); }
                    finally { removeEnd.Invoke(null,endArg); }
                }
                finally { removeBegin.Invoke(null,beginArg); }
                if(changed || phase!=2 || !Matches(camera))
                    throw new InvalidOperationException("HDRP eye camera callbacks missing, nested or changed during render.");
                if(taa) temporal.Check(camera,eye);
            }
            catch { Dispose(); throw; }
            finally
            {
                if(rendering!=null) rendering.targetTexture=null;
                rendering=null; evidence=null;
            }
        }

        public void Dispose()
        {
            for(int i=0;i<2;i++)
            {
                if(eyes[i]!=null)
                {
                    eyes[i].enabled=false;
                    eyes[i].targetTexture=null;
                    UnityEngine.Object.Destroy(eyes[i].gameObject);
                }
                eyes[i]=null;
                eyeAdditional[i]=null;
                targets[i]=null;
            }
            owner=null; ownerAdditional=null; asset=null; temporal=null; usingTaa=false;
        }
    }
}
