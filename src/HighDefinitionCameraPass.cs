using System;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace Ugevr
{
    // HDRP 7 keys its HDCamera history by Camera and XR multipass id.
    // Never render the desktop camera into either history.
    internal sealed class HighDefinitionCameraPass : SrpCameraPass, IDisposable, ISrpDesktopPass
    {
        static readonly object BoxedTrue = true;
        readonly Func<object,bool> getCustom;
        readonly Action<object,object> copyTo;
        readonly FieldInfo persistent,dynamicResolution,passthrough,antialiasing;
        readonly object taaMode,noneMode;
        readonly FieldInfo[] extra;
        readonly Func<object,int> checkCameraData;
        readonly Action<object,object> copyExtraAndPersistent;
        readonly Camera[] eyes=new Camera[2];
        readonly Component[] eyeAdditional=new Component[2];
        readonly RenderTexture[] targets=new RenderTexture[2];
        SrpSingleContextEyeSession singleContextSession;
        readonly Action scRenderEye0,scOnEye0End,scOnEye1Begin,scOnEye1End,scBeforeArmEye0;
        readonly Action<int,Camera> scOnEyeBegin;
        HiddenAreaMeshPass scLeftHiddenArea,scRightHiddenArea;
        D3D11VrsCamera scVrs;
        Matrix4x4 scLeftVrsProj,scRightVrsProj;
        EyeView scSample;
        HiddenAreaMeshPass.Scope scActiveHidden;
        D3D11VrsCamera.Lease scActiveVrs;
        Camera owner;
        Component ownerAdditional;
        TemporalHistory temporal;
        bool usingTaa;
        public bool ResetHistoryOnFrameGap { get; set; }

        public HighDefinitionCameraPass() : base("HDRP",
            "UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData, Unity.RenderPipelines.HighDefinition.Runtime",
            "UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset")
        {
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
            if(copy==null || custom==null)
                throw new InvalidOperationException("Missing HDRP camera or pipeline settings.");
            copyTo=SrpReflection.BindSameTypeAction(additional,copy);
            getCustom=SrpReflection.BindGetter<bool>(additional,custom);
            checkCameraData=TryBindCheckCameraData(additional,dynamicResolution,passthrough,antialiasing,taaMode,noneMode);
            copyExtraAndPersistent=TryBindCopyExtraAndPersistent(additional,extra,persistent);
            scRenderEye0=SingleContextRenderEye0;
            scBeforeArmEye0=SingleContextBeforeArmEye0;
            scOnEyeBegin=SingleContextOnEyeBegin;
            scOnEye0End=SingleContextOnEye0End;
            scOnEye1Begin=SingleContextOnEye1Begin;
            scOnEye1End=SingleContextOnEye1End;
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

        public object SelectPair(RenderTexture left,RenderTexture right)
        {
            var pipeline=Select();
            // A replacement of only the right target between pairs must
            // retire both histories before the left eye starts rendering.
            if((!ReferenceEquals(targets[0],null) && targets[0]!=left) ||
               (!ReferenceEquals(targets[1],null) && targets[1]!=right) ||
               (temporal!=null && (temporal.IncompletePair ||
                   (ResetHistoryOnFrameGap && temporal.RequiresFreshCameras()))))
                Dispose();
            return pipeline;
        }

        protected override bool MatchesPass() => !rendering.enabled;

        protected override void ObserveBegin(Camera camera,EyeView sample) => sample?.RecordEye(camera);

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

            // A skipped right eye leaves different sample ages even without a frame gap.
            public bool IncompletePair
            {
                get { return (written[0]==null)!=(written[1]==null) || lastFrame[0]!=lastFrame[1]; }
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

        public void Render(Camera source, EyeView sample, object pipeline, int eye)
        {
            Render(source, sample, pipeline, eye, default(StereoFrameExecutor), null, null, default(Matrix4x4));
        }

        internal void Render(Camera source, EyeView sample, object pipeline, int eye, StereoFrameExecutor frame,
            HiddenAreaMeshPass hiddenArea, D3D11VrsCamera vrs, Matrix4x4 vrsProjection)
        {
            RequireIdle();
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
                targets[eye]=source.targetTexture;
                if(eyes[eye]==null) eyes[eye]=Create(eye);
                var camera=rendering=eyes[eye];
                near=source.nearClipPlane;
                far=source.farClipPlane;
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
                // Enter the original pair after copying HD camera data, so the
                // per-eye overrides apply to the prepared camera.
                using (var srpEye = frame.BeginEye(eye, camera, preparedCamera: true))
                {
                    using(ObserveRender(sample, targets[eye]))
                    {
                        var activeVrsProjection = vrsProjection[0, 0] > 0 && vrsProjection[1, 1] > 0 ? vrsProjection : projection;
                        using(hiddenArea==null?default(HiddenAreaMeshPass.Scope):
                            hiddenArea.Begin(camera,targets[eye],eye,HiddenAreaMeshPass.Pipeline.HighDefinition))
                        using(vrs==null?default(D3D11VrsCamera.Lease):
                            vrs.Begin(camera,eye,activeVrsProjection))
                            camera.Render();
                    }
                    VerifyRender();
                    if(taa) temporal.Check(camera,eye);
                    if(srpEye.Active) srpEye.CommitLeftEyeIfAuthorized();
                }
            }
            catch { Dispose(); throw; }
            finally
            {
                try { if(rendering!=null) rendering.targetTexture=null; }
                finally { ReleaseRender(); }
            }
        }

        void PrepareSingleContextEye(Camera source,Component data,int eye,RenderTexture eyeTarget,
            Vector3 eyePos,Quaternion eyeRot,Matrix4x4 eyeView,Matrix4x4 eyeProj,bool taa)
        {
            targets[eye]=eyeTarget;
            if(eyes[eye]==null) eyes[eye]=Create(eye);
            var camera=eyes[eye];
            camera.CopyFrom(source);
            camera.enabled=false;
            if(taa) camera.depthTextureMode|=DepthTextureMode.MotionVectors|DepthTextureMode.Depth;
            camera.transform.position=eyePos;
            camera.transform.rotation=eyeRot;
            camera.rect=new Rect(0,0,1,1);
            camera.targetTexture=eyeTarget;
            camera.worldToCameraMatrix=eyeView;
            camera.projectionMatrix=eyeProj;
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
        }

        internal SrpSingleContextOutcome TryRenderSingleContextPair(
            Camera source,EyeView sample,object pipeline,
            RenderTexture leftTarget,Vector3 leftPos,Quaternion leftRot,Matrix4x4 leftView,Matrix4x4 leftProj,Matrix4x4 leftVrsProj,
            RenderTexture rightTarget,Vector3 rightPos,Quaternion rightRot,Matrix4x4 rightView,Matrix4x4 rightProj,Matrix4x4 rightVrsProj,
            StereoFrameExecutor frame,HiddenAreaMeshPass leftHiddenArea,HiddenAreaMeshPass rightHiddenArea,D3D11VrsCamera vrs)
        {
            if(!frame.SingleContextReady) return SrpSingleContextOutcome.NotAttempted;
            var bridge=frame.Host.SingleContextBridge;
            if(bridge==null || !bridge.IsValid || bridge.PipelineKind!=RenderPipelineKind.HighDefinition)
                return SrpSingleContextOutcome.NotAttempted;
            if(!ReferenceEquals(rendering,null))
                return SrpSingleContextOutcome.NotAttempted;
            if(source==null || leftTarget==null || rightTarget==null || leftTarget==rightTarget || !ReferenceEquals(Select(),pipeline))
                return SrpSingleContextOutcome.NotAttempted;

            var data=(owner==source && ownerAdditional!=null)?ownerAdditional:source.GetComponent(additional);
            if(data==null || getCustom(data))
                return SrpSingleContextOutcome.NotAttempted;
            bool taa;
            if(checkCameraData!=null)
            {
                int status=checkCameraData(data);
                if(status==0) return SrpSingleContextOutcome.NotAttempted;
                taa=status==2;
            }
            else
            {
                var mode=antialiasing.GetValue(data);
                taa=Equals(mode,taaMode);
                if((bool)dynamicResolution.GetValue(data) || (bool)passthrough.GetValue(data) || (!taa && !Equals(mode,noneMode)))
                    return SrpSingleContextOutcome.NotAttempted;
            }

            try
            {
                if(owner!=source || !ReferenceEquals(asset,pipeline) || usingTaa!=taa ||
                   (!ReferenceEquals(targets[0],null) && targets[0]!=leftTarget) ||
                   (!ReferenceEquals(targets[1],null) && targets[1]!=rightTarget))
                    Dispose();

                if(singleContextSession==null)
                {
                    singleContextSession=SrpSingleContextEyeSession.TryCreate();
                    if(singleContextSession==null) return SrpSingleContextOutcome.NotAttempted;
                }

                usingTaa=taa;
                if(taa && temporal==null) temporal=new TemporalHistory(additional.Assembly);
                owner=source;
                ownerAdditional=data;
                asset=pipeline;

                PrepareSingleContextEye(source,data,0,leftTarget,leftPos,leftRot,leftView,leftProj,taa);
                PrepareSingleContextEye(source,data,1,rightTarget,rightPos,rightRot,rightView,rightProj,taa);

                rendering=eyes[0];
                scLeftHiddenArea=leftHiddenArea;
                scRightHiddenArea=rightHiddenArea;
                scVrs=vrs;
                scLeftVrsProj=leftVrsProj[0,0]>0 && leftVrsProj[1,1]>0 ? leftVrsProj : leftProj;
                scRightVrsProj=rightVrsProj[0,0]>0 && rightVrsProj[1,1]>0 ? rightVrsProj : rightProj;
                scSample=sample;
                scActiveHidden=default(HiddenAreaMeshPass.Scope);
                scActiveVrs=default(D3D11VrsCamera.Lease);

                bool useShadows=frame.UseShadows;
                var outcome=singleContextSession.Execute(
                    frame.Host,
                    bridge,
                    eyes[0],
                    eyes[1],
                    Time.frameCount,
                    useShadows ? QualitySettings.shadowDistance : 0f,
                    useShadows ? QualitySettings.shadowCascades : 0,
                    useShadows && QualitySettings.shadows!=ShadowQuality.Disable,
                    false,
                    scRenderEye0,
                    scOnEyeBegin,
                    scOnEye0End,
                    scOnEye1Begin,
                    scOnEye1End,
                    scBeforeArmEye0);

                if(outcome==SrpSingleContextOutcome.CompletedBothEyes)
                {
                    if(eyes[0]==null || eyes[1]==null || eyes[0].enabled || eyes[1].enabled ||
                       eyes[0].targetTexture!=leftTarget || eyes[1].targetTexture!=rightTarget ||
                       !leftTarget || !rightTarget || !leftTarget.IsCreated() || !rightTarget.IsCreated() ||
                       !ReferenceEquals(Select(),pipeline))
                        return SrpSingleContextOutcome.FailedMidPair;
                    if(taa)
                    {
                        temporal.Check(eyes[0],0);
                        temporal.Check(eyes[1],1);
                    }
                }
                else if(outcome==SrpSingleContextOutcome.LeftEyeOnlyFallback)
                {
                    if(eyes[0]==null || eyes[0].enabled || eyes[0].targetTexture!=leftTarget ||
                       !leftTarget || !leftTarget.IsCreated() || !ReferenceEquals(Select(),pipeline))
                        return SrpSingleContextOutcome.FailedMidPair;
                    if(taa) temporal.Check(eyes[0],0);
                }
                return outcome;
            }
            catch { Dispose(); throw; }
            finally
            {
                try { CloseSingleContextPeripherals(); } catch { }
                scLeftHiddenArea=scRightHiddenArea=null;
                scVrs=null;
                scSample=null;
                try
                {
                    if(eyes[0]!=null) eyes[0].targetTexture=null;
                    if(eyes[1]!=null) eyes[1].targetTexture=null;
                }
                finally { ReleaseRender(); }
            }
        }

        void SingleContextRenderEye0() => eyes[0].Render();

        void SingleContextBeforeArmEye0()
        {
            if(scLeftHiddenArea!=null)
                scActiveHidden=scLeftHiddenArea.Begin(eyes[0],targets[0],0,HiddenAreaMeshPass.Pipeline.HighDefinition);
            if(scVrs!=null)
                scActiveVrs=scVrs.Begin(eyes[0],0,scLeftVrsProj,ignoredSibling: eyes[1],alreadyBegun: false);
        }

        void SingleContextOnEyeBegin(int eyeIdx,Camera cam)
        {
            if(scSample!=null)
            {
                scSample.Eye=eyeIdx;
                scSample.RecordEye(cam);
            }
        }

        void SingleContextOnEye0End() => CloseSingleContextPeripherals();

        void SingleContextOnEye1Begin()
        {
            if(scRightHiddenArea!=null)
                scActiveHidden=scRightHiddenArea.Begin(eyes[1],targets[1],1,HiddenAreaMeshPass.Pipeline.HighDefinition);
            if(scVrs!=null)
                scActiveVrs=scVrs.Begin(eyes[1],1,scRightVrsProj,ignoredSibling: null,alreadyBegun: true);
        }

        void SingleContextOnEye1End() => CloseSingleContextPeripherals();

        void CloseSingleContextPeripherals()
        {
            var v=scActiveVrs;
            scActiveVrs=default(D3D11VrsCamera.Lease);
            v.Dispose();
            var h=scActiveHidden;
            scActiveHidden=default(HiddenAreaMeshPass.Scope);
            h.Dispose();
        }

        public void Dispose()
        {
            if(singleContextSession!=null)
            {
                singleContextSession.Dispose();
                singleContextSession=null;
            }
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
