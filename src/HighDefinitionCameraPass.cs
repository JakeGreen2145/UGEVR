using System;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace Ugevr
{
    // HDRP 7 keys its HDCamera history by Camera and XR multipass id.
    // Never render the desktop camera into either history.
    internal sealed class HighDefinitionCameraPass : IDisposable, ISrpDesktopPass
    {
        static readonly object BoxedTrue = true;
        readonly Func<object> getCurrentPipeline;
        readonly Func<object,bool> getCustom;
        readonly Action addBegin,removeBegin,addEnd,removeEnd;
        readonly Type additional;
        readonly Action<object,object> copyTo;
        readonly FieldInfo persistent,dynamicResolution,passthrough,antialiasing;
        readonly object taaMode,noneMode;
        readonly FieldInfo[] extra;
        readonly Func<object,int> checkCameraData;
        readonly Action<object,object> copyExtraAndPersistent;
        readonly Camera[] eyes=new Camera[2];
        readonly Component[] eyeAdditional=new Component[2];
        readonly RenderTexture[] targets=new RenderTexture[2];
        Camera owner,rendering;
        Component ownerAdditional;
        Type cachedPipelineAssetType;
        TemporalHistory temporal;
        bool usingTaa;
        public bool ResetHistoryOnFrameGap { get; set; }
        public SrpCoordinatorRuntimeHost CoordinatorHost { get; set; }
        object asset;
        Matrix4x4 view,projection;
        EyeView evidence;
        int phase,index;
        bool changed;

        public HighDefinitionCameraPass()
        {
            if(Application.unityVersion!="2019.4.31f1")
                throw new InvalidOperationException("The HDRP 7 camera route requires Unity 2019.4.31f1.");
            var current=typeof(UnityEngine.Rendering.GraphicsSettings).GetProperty("currentRenderPipeline");
            var manager=typeof(Camera).Assembly.GetType("UnityEngine.Rendering.RenderPipelineManager",true);
            var begin=manager.GetEvent("beginCameraRendering");
            var end=manager.GetEvent("endCameraRendering");
            var onBegin=Bind(begin,"Begin");
            var onEnd=Bind(end,"End");
            SrpReflection.BindStaticEvent(begin,onBegin,out addBegin,out removeBegin);
            SrpReflection.BindStaticEvent(end,onEnd,out addEnd,out removeEnd);
            additional=Type.GetType("UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData, Unity.RenderPipelines.HighDefinition.Runtime",true);
            var copy=additional.GetMethod("CopyTo",new[]{additional});
            persistent=Field("hasPersistentHistory");
            dynamicResolution=Field("allowDynamicResolution");
            passthrough=Field("fullscreenPassthrough");
            antialiasing=Field("antialiasing");
            taaMode=Enum.Parse(antialiasing.FieldType,"TemporalAntialiasing");
            noneMode=Enum.Parse(antialiasing.FieldType,"None");
            var custom=additional.GetProperty("hasCustomRender");
            // HDAdditionalCameraData.CopyTo omits these settings in 7.7.1.
            extra=new[]{Field("taaSharpenStrength"),Field("stopNaNs"),Field("SMAAQuality"),Field("flipYMode"),
                        Field("invertFaceCulling"),Field("probeLayerMask")};
            if(current==null || copy==null || custom==null)
                throw new InvalidOperationException("Missing HDRP camera or pipeline settings.");
            getCurrentPipeline=SrpReflection.BindStaticObjectGetter(current);
            copyTo=SrpReflection.BindSameTypeAction(additional,copy);
            getCustom=SrpReflection.BindGetter<bool>(additional,custom);
            checkCameraData=TryBindCheckCameraData(additional,dynamicResolution,passthrough,antialiasing,taaMode,noneMode);
            copyExtraAndPersistent=TryBindCopyExtraAndPersistent(additional,extra,persistent);
        }

        static Func<object,int> TryBindCheckCameraData(Type additional,FieldInfo dynamicResolution,
            FieldInfo passthrough,FieldInfo antialiasing,object taaMode,object noneMode)
        {
            if(dynamicResolution.IsStatic || passthrough.IsStatic || antialiasing.IsStatic ||
               dynamicResolution.FieldType!=typeof(bool) || passthrough.FieldType!=typeof(bool) ||
               !antialiasing.FieldType.IsEnum || Enum.GetUnderlyingType(antialiasing.FieldType)!=typeof(int))
                return null;
            try
            {
                int taaValue=Convert.ToInt32(taaMode);
                int noneValue=Convert.ToInt32(noneMode);
                var method=new DynamicMethod("UgevrHdrpCheckCameraData",typeof(int),new[]{typeof(object)},
                    typeof(HighDefinitionCameraPass).Module,true);
                var il=method.GetILGenerator();
                var typed=il.DeclareLocal(additional);
                var mode=il.DeclareLocal(typeof(int));
                var invalid=il.DefineLabel();
                var isNone=il.DefineLabel();
                var isTaa=il.DefineLabel();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass,additional);
                il.Emit(OpCodes.Stloc,typed);
                il.Emit(OpCodes.Ldloc,typed);
                il.Emit(OpCodes.Ldfld,dynamicResolution);
                il.Emit(OpCodes.Brtrue_S,invalid);
                il.Emit(OpCodes.Ldloc,typed);
                il.Emit(OpCodes.Ldfld,passthrough);
                il.Emit(OpCodes.Brtrue_S,invalid);
                il.Emit(OpCodes.Ldloc,typed);
                il.Emit(OpCodes.Ldfld,antialiasing);
                il.Emit(OpCodes.Stloc,mode);
                il.Emit(OpCodes.Ldloc,mode);
                il.Emit(OpCodes.Ldc_I4,taaValue);
                il.Emit(OpCodes.Beq_S,isTaa);
                il.Emit(OpCodes.Ldloc,mode);
                il.Emit(OpCodes.Ldc_I4,noneValue);
                il.Emit(OpCodes.Beq_S,isNone);
                il.MarkLabel(invalid);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Ret);
                il.MarkLabel(isNone);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Ret);
                il.MarkLabel(isTaa);
                il.Emit(OpCodes.Ldc_I4_2);
                il.Emit(OpCodes.Ret);
                return (Func<object,int>)method.CreateDelegate(typeof(Func<object,int>));
            }
            catch { return null; }
        }

        static Action<object,object> TryBindCopyExtraAndPersistent(Type additional,FieldInfo[] extra,FieldInfo persistent)
        {
            if(persistent.IsStatic || persistent.FieldType!=typeof(bool)) return null;
            for(int i=0;i<extra.Length;i++) if(extra[i].IsStatic) return null;
            try
            {
                var method=new DynamicMethod("UgevrHdrpCopyExtraFields",typeof(void),new[]{typeof(object),typeof(object)},
                    typeof(HighDefinitionCameraPass).Module,true);
                var il=method.GetILGenerator();
                var src=il.DeclareLocal(additional);
                var dst=il.DeclareLocal(additional);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass,additional);
                il.Emit(OpCodes.Stloc,src);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Castclass,additional);
                il.Emit(OpCodes.Stloc,dst);
                for(int i=0;i<extra.Length;i++)
                {
                    il.Emit(OpCodes.Ldloc,dst);
                    il.Emit(OpCodes.Ldloc,src);
                    il.Emit(OpCodes.Ldfld,extra[i]);
                    il.Emit(OpCodes.Stfld,extra[i]);
                }
                il.Emit(OpCodes.Ldloc,dst);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Stfld,persistent);
                il.Emit(OpCodes.Ret);
                return (Action<object,object>)method.CreateDelegate(typeof(Action<object,object>));
            }
            catch { return null; }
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

        public object SelectPair(RenderTexture left,RenderTexture right)
        {
            var pipeline=Select();
            // A replacement of only the right target between pairs must
            // retire both histories before the left eye starts rendering.
            if((!ReferenceEquals(targets[0],null) && targets[0]!=left) ||
               (!ReferenceEquals(targets[1],null) && targets[1]!=right) ||
               (ResetHistoryOnFrameGap && temporal!=null && temporal.RequiresFreshCameras()))
                Dispose();
            return pipeline;
        }

        object Select()
        {
            var pipeline=getCurrentPipeline();
            if(pipeline==null)
                throw new InvalidOperationException("Expected an active High Definition Render Pipeline asset.");
            var pipelineType=pipeline.GetType();
            if(!ReferenceEquals(pipelineType, cachedPipelineAssetType))
            {
                if(pipelineType.Assembly!=additional.Assembly ||
                   pipelineType.FullName!="UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset")
                    throw new InvalidOperationException("Expected an active High Definition Render Pipeline asset.");
                cachedPipelineAssetType=pipelineType;
            }
            return pipeline;
        }

        void Begin<T>(T context,Camera camera) { Observe(camera,0); }
        void End<T>(T context,Camera camera) { Observe(camera,1); }

        bool Matches(Camera camera)
        {
            if(camera==null || camera!=rendering || camera.enabled || camera.targetTexture!=targets[index] ||
               !ReferenceEquals(getCurrentPipeline(),asset)) return false;
            return UnityValue.ExactFiniteMatrixEqual(camera.worldToCameraMatrix, view) &&
                   UnityValue.ExactFiniteMatrixEqual(camera.projectionMatrix, projection);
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
            readonly Func<Camera,int,object> lookup;
            readonly Func<object,int,object> previous,current;
            readonly FieldInfo jitter,reset;
            readonly Func<object,Vector4> readJitter;
            readonly Action<object> setReset;
            readonly int slot;
            readonly int[] lastFrame=new int[2];
            readonly object[] written=new object[2],read=new object[2];
            Vector4 leftJitter;

            public TemporalHistory(Assembly assembly)
            {
                const string ns="UnityEngine.Rendering.HighDefinition.";
                var type=assembly.GetType(ns+"HDCamera",true);
                var lookupMethod=type.GetMethod("GetOrCreate",new[]{typeof(Camera),typeof(int)});
                var previousMethod=type.GetMethod("GetPreviousFrameRT",new[]{typeof(int)});
                var currentMethod=type.GetMethod("GetCurrentFrameRT",new[]{typeof(int)});
                jitter=type.GetField("taaJitter");
                reset=type.GetField("resetPostProcessingHistory",BindingFlags.NonPublic|BindingFlags.Instance);
                slot=Convert.ToInt32(Enum.Parse(assembly.GetType(ns+"HDCameraFrameHistoryType",true),"TemporalAntialiasing"));
                if(lookupMethod==null || previousMethod==null || currentMethod==null || jitter==null)
                    throw new InvalidOperationException("HDRP TAA history API unavailable.");
                lookup=SrpReflection.BindStaticArgIntFunc<Camera>(lookupMethod);
                previous=SrpReflection.BindInstanceIntFunc(type,previousMethod);
                current=SrpReflection.BindInstanceIntFunc(type,currentMethod);
                readJitter=TryBindReadJitter(type,jitter);
                setReset=TryBindSetReset(type,reset);
            }

            static Func<object,Vector4> TryBindReadJitter(Type hdType,FieldInfo jitter)
            {
                if(jitter.IsStatic || jitter.FieldType!=typeof(Vector4)) return null;
                try
                {
                    var method=new DynamicMethod("UgevrHdrpReadJitter",typeof(Vector4),new[]{typeof(object)},
                        typeof(HighDefinitionCameraPass).Module,true);
                    var il=method.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass,hdType);
                    il.Emit(OpCodes.Ldfld,jitter);
                    il.Emit(OpCodes.Ret);
                    return (Func<object,Vector4>)method.CreateDelegate(typeof(Func<object,Vector4>));
                }
                catch { return null; }
            }

            static Action<object> TryBindSetReset(Type hdType,FieldInfo reset)
            {
                if(reset==null || reset.IsStatic || reset.FieldType!=typeof(bool)) return null;
                try
                {
                    var method=new DynamicMethod("UgevrHdrpSetReset",typeof(void),new[]{typeof(object)},
                        typeof(HighDefinitionCameraPass).Module,true);
                    var il=method.GetILGenerator();
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Castclass,hdType);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Stfld,reset);
                    il.Emit(OpCodes.Ret);
                    return (Action<object>)method.CreateDelegate(typeof(Action<object>));
                }
                catch { return null; }
            }

            object LookupCamera(Camera camera)
            {
                return lookup(camera,0);
            }

            bool Gap(int eye)
            {
                return written[eye]!=null && unchecked(Time.frameCount-lastFrame[eye])!=1;
            }

            // Some HDRP variants lack a writable reset flag. Recreate both
            // private cameras on an actual gap instead of rejecting an eye.
            public bool RequiresFreshCameras()
            {
                return (reset==null || reset.IsStatic || reset.IsInitOnly || reset.FieldType!=typeof(bool)) &&
                    (Gap(0) || Gap(1));
            }

            // Object motion only describes the immediately preceding Unity
            // tick. A retained eye may have missed that tick while waiting
            // for pose or submission. Reset only the private HDRP histories.
            public void Prepare(Camera camera,int eye)
            {
                if(Gap(eye))
                {
                    var hd=LookupCamera(camera);
                    if(setReset!=null) setReset(hd);
                    else reset.SetValue(hd,BoxedTrue);
                }
            }

            public void Check(Camera camera,int eye)
            {
                var hd=LookupCamera(camera);
                var offset=readJitter!=null?readJitter(hd):(Vector4)jitter.GetValue(hd);
                if(UnityValue.Same(offset, Vector4.zero) || (eye==1 && !UnityValue.Same(leftJitter, offset)))
                    throw new InvalidOperationException("HDRP eye jitter missing or out of phase.");
                if(eye==0) leftJitter=offset;
                var before=previous(hd,slot);
                var after=current(hd,slot);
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

        public bool CanSuppressDesktop(Camera source,Camera overlay,object pipeline)
        {
            return ReferenceEquals(overlay,null) && ReferenceEquals(rendering,null) &&
                ReferenceEquals(asset,pipeline) && ReferenceEquals(owner,source) &&
                ownerAdditional!=null && !getCustom(ownerAdditional) &&
                eyes[0]!=null && eyes[1]!=null && !eyes[0].enabled && !eyes[1].enabled &&
                source!=eyes[0] && source!=eyes[1];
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

        public void Render(Camera source,EyeView sample,object pipeline,int eye,HiddenAreaMeshPass hiddenArea=null,D3D11VrsCamera vrs=null,Matrix4x4 vrsProjection=default(Matrix4x4))
        {
            if(!ReferenceEquals(rendering,null)) { changed=true; throw new InvalidOperationException("Recursive HDRP render."); }
            try
            {
                if(source==null || source.targetTexture==null || !ReferenceEquals(Select(),pipeline))
                    throw new InvalidOperationException("HDRP source, target or pipeline changed.");
                var data=(owner==source && ownerAdditional!=null)?ownerAdditional:source.GetComponent(additional);
                if(data==null || getCustom(data))
                    throw new InvalidOperationException("HDRP requires standard HD camera data with None or TAA and without dynamic resolution or passthrough.");
                bool taa;
                if(checkCameraData!=null)
                {
                    int status=checkCameraData(data);
                    if(status==0)
                        throw new InvalidOperationException("HDRP requires standard HD camera data with None or TAA and without dynamic resolution or passthrough.");
                    taa=status==2;
                }
                else
                {
                    var mode=antialiasing.GetValue(data);
                    taa=Equals(mode,taaMode);
                    if((bool)dynamicResolution.GetValue(data) || (bool)passthrough.GetValue(data) || (!taa && !Equals(mode,noneMode)))
                        throw new InvalidOperationException("HDRP requires standard HD camera data with None or TAA and without dynamic resolution or passthrough.");
                }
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
                copyTo(data,hd);
                if(copyExtraAndPersistent!=null)
                {
                    copyExtraAndPersistent(data,hd);
                }
                else
                {
                    for(int i=0;i<extra.Length;i++)
                    {
                        var field=extra[i];
                        field.SetValue(hd,field.GetValue(data));
                    }
                    persistent.SetValue(hd,BoxedTrue);
                }
                if(taa && ResetHistoryOnFrameGap) temporal.Prepare(camera,eye);
                phase=0; changed=false; evidence=sample;
                var host=CoordinatorHost;
                bool coordinated=host!=null && host.Active && host.Coordinator.IsFrameActive;
                bool shadows=coordinated && host.ShadowBridgeReady;
                using(var srpEye=coordinated
                    ? host.BeginEye(eye,camera,Time.frameCount,shadows?QualitySettings.shadowDistance:0,
                        shadows?QualitySettings.shadowCascades:0,0UL,shadows && QualitySettings.shadows!=ShadowQuality.Disable,false)
                    : default(SrpCoordinatorRuntimeHost.EyeLease))
                {
                    addBegin();
                    try
                    {
                        addEnd();
                        try
                        {
                            var activeVrsProjection = vrsProjection[0, 0] > 0 && vrsProjection[1, 1] > 0 ? vrsProjection : projection;
                            using(hiddenArea==null?default(HiddenAreaMeshPass.Scope):
                                hiddenArea.Begin(camera,targets[eye],eye,HiddenAreaMeshPass.Pipeline.HighDefinition))
                            using(vrs==null?default(D3D11VrsCamera.Lease):
                                vrs.Begin(camera,eye,activeVrsProjection))
                                camera.Render();
                        }
                        finally { removeEnd(); }
                    }
                    finally { removeBegin(); }
                    if(changed || phase!=2 || !Matches(camera))
                        throw new InvalidOperationException("HDRP eye camera callbacks missing, nested or changed during render.");
                    if(taa) temporal.Check(camera,eye);
                    if(srpEye.Active) srpEye.CommitLeftEyeIfAuthorized();
                }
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
