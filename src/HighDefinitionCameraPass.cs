using System;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace Ugevr
{
    // HDRP 7 keys its HDCamera history by Camera and XR multipass id.
    // Never render the desktop camera into either history.
    internal sealed class HighDefinitionCameraPass : SrpCameraPass
    {
        static readonly object BoxedTrue = true;
        static readonly bool CameraDynamicResolutionApiPresent;
        static readonly bool CameraDynamicResolutionBindFailed;
        static readonly Func<object, bool> CameraDynamicResolution;
        static readonly Action<object, bool> SetCameraDynamicResolution;
        readonly bool cameraDynamicResolutionBindFailed;
        readonly Func<object, bool> cameraDynamicResolution;
        readonly Action<object, bool> setCameraDynamicResolution;
        readonly Func<object,bool> getCustom;
        readonly Action<object,object> copyTo;
        readonly Func<object, bool> dynamicResolution, passthrough;
        readonly Action<object, bool> setDynamicResolution;
        readonly Func<object, int> antialiasing;
        readonly int taaMode, noneMode;
        readonly Action<object,object> copyExtraAndPersistent;
        readonly Camera[] eyes=new Camera[2];
        readonly Component[] eyeAdditional=new Component[2];
        readonly RenderTexture[] targets=new RenderTexture[2];
        Camera owner;
        Component ownerAdditional;
        TemporalHistory temporal;
        bool usingTaa;
        public bool ResetHistoryOnFrameGap { get; set; }

        static HighDefinitionCameraPass()
        {
            CameraDynamicResolutionBindFailed = !TryBindOptionalBoolControl(
                typeof(Camera), "allowDynamicResolution",
                out CameraDynamicResolutionApiPresent,
                out CameraDynamicResolution,
                out SetCameraDynamicResolution);
        }

        public HighDefinitionCameraPass() : this(
            "UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData, Unity.RenderPipelines.HighDefinition.Runtime",
            "UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset", null, null) { }

        internal HighDefinitionCameraPass(string data, string assetName, Type manager, Type cameraControlType = null)
            : base("HDRP", data, assetName, manager)
        {
            if (cameraControlType == null)
            {
                cameraDynamicResolutionBindFailed = CameraDynamicResolutionBindFailed;
                cameraDynamicResolution = CameraDynamicResolution;
                setCameraDynamicResolution = SetCameraDynamicResolution;
            }
            else
            {
                bool unusedPresent;
                cameraDynamicResolutionBindFailed = !TryBindOptionalBoolControl(
                    cameraControlType, "allowDynamicResolution",
                    out unusedPresent,
                    out cameraDynamicResolution,
                    out setCameraDynamicResolution);
            }
            var copy=additional.GetMethod("CopyTo",new[]{additional});
            var persistent = Field("hasPersistentHistory");
            if (!BindBoolControl(additional, "allowDynamicResolution", out dynamicResolution, out setDynamicResolution))
                throw new MissingFieldException(additional.FullName, "allowDynamicResolution");
            passthrough = SrpReflection.BindFieldGetter<bool>(Field("fullscreenPassthrough"));
            var mode = Field("antialiasing");
            taaMode = Convert.ToInt32(Enum.Parse(mode.FieldType, "TemporalAntialiasing"));
            noneMode = Convert.ToInt32(Enum.Parse(mode.FieldType, "None"));
            antialiasing = SrpReflection.TryBindIntOrEnumField(mode) ?? (data => Convert.ToInt32(mode.GetValue(data)));
            var custom=additional.GetProperty("hasCustomRender");
            // HDAdditionalCameraData.CopyTo omits these settings in 7.7.1.
            var extra=new[]{Field("taaSharpenStrength"),Field("stopNaNs"),Field("SMAAQuality"),Field("flipYMode"),
                        Field("invertFaceCulling"),Field("probeLayerMask")};
            if(copy==null || custom==null)
                throw new InvalidOperationException("Missing HDRP camera or pipeline settings.");
            copyTo=SrpReflection.BindSameTypeAction(additional,copy);
            getCustom=SrpReflection.BindGetter<bool>(additional,custom);
            copyExtraAndPersistent = TryBindCopyExtraAndPersistent(additional, extra, persistent) ?? ((source, destination) =>
            {
                foreach (var field in extra) field.SetValue(destination, field.GetValue(source));
                persistent.SetValue(destination, BoxedTrue);
            });
        }

        static Action<object,object> TryBindCopyExtraAndPersistent(Type additional,FieldInfo[] extra,FieldInfo persistent)
        {
            if(persistent.IsStatic || persistent.FieldType!=typeof(bool)) return null;
            for(int i=0;i<extra.Length;i++) if(extra[i].IsStatic) return null;
            return SrpReflection.TryCompile<Action<object,object>>("UgevrHdrpCopyExtraFields", il =>
            {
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
            });
        }

        FieldInfo Field(string name)
        {
            return additional.GetField(name) ?? throw new MissingFieldException(additional.FullName,name);
        }

        static bool BindBoolControl(Type type, string name,
            out Func<object, bool> getter, out Action<object, bool> setter)
        {
            getter = null;
            setter = null;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
            var field = type.GetField(name, flags);
            if (field != null && !field.IsStatic && field.FieldType == typeof(bool))
            {
                getter = SrpReflection.BindFieldGetter<bool>(field);
                if (!field.IsInitOnly)
                {
                    try { setter = SrpReflection.BindBoolFieldSetter(field); }
                    catch { setter = null; }
                }
                return true;
            }
            var prop = type.GetProperty(name, flags);
            if (prop != null && prop.PropertyType == typeof(bool) && prop.GetIndexParameters().Length == 0)
            {
                var getMethod = prop.GetGetMethod(false);
                if (getMethod != null && !getMethod.IsStatic)
                {
                    getter = SrpReflection.BindGetter<bool>(prop.DeclaringType, prop);
                    var setMethod = prop.GetSetMethod(false);
                    if (setMethod != null && !setMethod.IsStatic)
                    {
                        try { setter = SrpReflection.BindBoolSetter(setMethod); }
                        catch { setter = null; }
                    }
                    return true;
                }
            }
            return false;
        }

        internal static bool TryBindOptionalBoolControl(Type type, string name,
            out bool apiPresent, out Func<object, bool> getter, out Action<object, bool> setter)
        {
            apiPresent = false;
            getter = null;
            setter = null;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                apiPresent = type.GetMember(name, MemberTypes.Field | MemberTypes.Property, flags).Length > 0;
                if (!apiPresent) return true;
                return BindBoolControl(type, name, out getter, out setter);
            }
            catch
            {
                apiPresent = true;
                getter = null;
                setter = null;
                return false;
            }
        }

        bool CanDisableDynamicResolution(Camera source, Component data)
        {
            if (cameraDynamicResolutionBindFailed) return false;
            if (setDynamicResolution == null && dynamicResolution(data)) return false;
            if (setCameraDynamicResolution == null && cameraDynamicResolution != null && cameraDynamicResolution(source))
                return false;
            return true;
        }

        internal override RenderPipelineKind Pipeline => RenderPipelineKind.HighDefinition;

        public override object SelectPair(RenderTexture left,RenderTexture right)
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
            readonly FieldInfo reset;
            readonly Func<object,Vector4> readJitter;
            readonly Action<object,bool> setReset;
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
                var jitter=type.GetField("taaJitter");
                reset=type.GetField("resetPostProcessingHistory",BindingFlags.NonPublic|BindingFlags.Instance);
                slot=Convert.ToInt32(Enum.Parse(assembly.GetType(ns+"HDCameraFrameHistoryType",true),"TemporalAntialiasing"));
                if(lookupMethod==null || previousMethod==null || currentMethod==null || jitter==null)
                    throw new InvalidOperationException("HDRP TAA history API unavailable.");
                lookup=SrpReflection.BindStaticArgIntFunc<Camera>(lookupMethod);
                previous=SrpReflection.BindInstanceIntFunc(type,previousMethod);
                current=SrpReflection.BindInstanceIntFunc(type,currentMethod);
                readJitter=SrpReflection.BindFieldGetter<Vector4>(jitter);
                setReset=SrpReflection.TryBindFieldSetter<bool>(reset);
            }

            bool Gap(int eye)
            {
                return SessionRoute.HistoryGap(written[eye] != null, unchecked(Time.frameCount - lastFrame[eye]));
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
                    var hd=lookup(camera, 0);
                    if(setReset!=null) setReset(hd,true);
                    else reset.SetValue(hd,BoxedTrue);
                }
            }

            public void Check(Camera camera,int eye)
            {
                var hd=lookup(camera, 0);
                var offset=readJitter(hd);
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

        public override bool CanSuppressDesktop(Camera source,Camera overlay,object pipeline)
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

        public void Render(Camera source, EyeView sample, object pipeline, int eye) =>
            RenderEye(source, sample, pipeline, eye, default, default, default);

        protected override void Prepare(Camera source, object pipeline, int eye)
        {
            if (!ReferenceEquals(overlay, null)) throw new InvalidOperationException("HDRP requires one camera.");
            var data=(owner==source && ownerAdditional!=null)?ownerAdditional:source.GetComponent(additional);
            if (data == null || getCustom(data) || passthrough(data))
                throw new InvalidOperationException("HDRP requires standard HD camera data without passthrough.");
            if (!CanDisableDynamicResolution(source, data))
                throw new InvalidOperationException("HDRP requires writable dynamic resolution control on private eye cameras.");
            int mode = antialiasing(data);
            bool taa = mode == taaMode;
            if (!taa && mode != noneMode) throw new InvalidOperationException("HDRP requires None or TAA.");
            if(owner!=source || !ReferenceEquals(asset,pipeline) || usingTaa!=taa ||
               (!ReferenceEquals(targets[eye],null) && targets[eye]!=target))
            {
                if(eye!=0) throw new InvalidOperationException("HDRP eye generation changed mid-pair.");
                Dispose();
            }
            usingTaa=taa;
            if(taa && temporal==null) temporal=new TemporalHistory(additional.Assembly);
            owner=source;
            ownerAdditional=data;
            var eyeView = new SrpEyeView(source, target, projection, null);
            rendering = PrepareHistoryEye(source, data, eye, ref eyeView);
        }

        Camera PrepareHistoryEye(Camera source, Component data, int eye, ref SrpEyeView eyeView)
        {
            targets[eye] = eyeView.Target;
            if (eyes[eye] == null) eyes[eye] = Create(eye);
            var camera = eyes[eye];
            eyeView.PreparePrivate(source, camera, false);
            if (cameraDynamicResolutionBindFailed)
                throw new InvalidOperationException("HDRP cannot bind dynamic resolution control on private eye camera.");
            if (setCameraDynamicResolution != null) setCameraDynamicResolution(camera, false);
            if (cameraDynamicResolution != null && cameraDynamicResolution(camera))
                throw new InvalidOperationException("HDRP cannot disable dynamic resolution on private eye camera.");
            // HDRP normally asks Unity for previous model matrices during
            // the motion pass. Set the flags before culling on owned eyes,
            // including AA=None SpaceWarp draws where RequestMotion is true.
            bool captureMotion = RequestMotion || MotionView != null;
            if (usingTaa || captureMotion)
            {
                camera.depthTextureMode |= DepthTextureMode.MotionVectors | DepthTextureMode.Depth;
                if (captureMotion) camera.nonJitteredProjectionMatrix = eyeView.Projection;
            }
            var hd = eyeAdditional[eye] != null ? eyeAdditional[eye] : camera.GetComponent(additional);
            copyTo(data, hd);
            copyExtraAndPersistent(data, hd);
            if (setDynamicResolution != null) setDynamicResolution(hd, false);
            if (dynamicResolution(hd))
                throw new InvalidOperationException("HDRP cannot disable dynamic resolution on private eye camera data.");
            if (usingTaa && ResetHistoryOnFrameGap) temporal.Prepare(camera, eye);
            return camera;
        }

        protected override void DrawPrepared(EyeView sample, int eye, SrpCoordinatorRuntimeHost.EyeLease lease,
            Matrix4x4 childProjection)
        {
            RenderObserved(sample);
            if (usingTaa) temporal.Check(rendering, eye);
        }

        protected override SrpSingleContextOutcome TryRenderSingleContextPair(Camera source, EyeView sample, object pipeline,
            ref SrpEyeView left, ref SrpEyeView right, StereoFrameExecutor frame, ISrpSingleContextStereoBridge bridge,
            D3D11VrsCamera vrs, Camera predictedLeft = null, Camera predictedRight = null)
        {
            var data=(owner==source && ownerAdditional!=null)?ownerAdditional:source.GetComponent(additional);
            if(data==null || getCustom(data))
                return SrpSingleContextOutcome.NotAttempted;
            int mode=antialiasing(data);
            bool taa=mode==taaMode;
            if(!CanDisableDynamicResolution(source, data) || passthrough(data) || (!taa && mode!=noneMode))
                return SrpSingleContextOutcome.NotAttempted;

            try
            {
                if(owner!=source || !ReferenceEquals(asset,pipeline) || usingTaa!=taa ||
                   (!ReferenceEquals(targets[0],null) && targets[0]!=left.Target) ||
                   (!ReferenceEquals(targets[1],null) && targets[1]!=right.Target))
                    Dispose();

                if(singleContextSession==null)
                {
                    singleContextSession=SrpSingleContextEyeSession.TryCreate(eventManager);
                    if(singleContextSession==null) return SrpSingleContextOutcome.NotAttempted;
                }

                usingTaa=taa;
                if(taa && temporal==null) temporal=new TemporalHistory(additional.Assembly);
                owner=source;
                ownerAdditional=data;
                asset=pipeline;

                PrepareHistoryEye(source, data, 0, ref left);
                PrepareHistoryEye(source, data, 1, ref right);
                rendering = eyes[0];
                var outcome = singleContextSession.ExecuteCameras(frame, bridge, eyes[0], eyes[1],
                    ref left, ref right, vrs, sample, privateLeft: true, predictedLeft: predictedLeft, predictedRight: predictedRight);
                if (outcome == SrpSingleContextOutcome.CompletedBothEyes || outcome == SrpSingleContextOutcome.LeftEyeOnlyFallback)
                {
                    if (!ReferenceEquals(Select(), pipeline)) return SrpSingleContextOutcome.FailedMidPair;
                    if (taa)
                    {
                        temporal.Check(eyes[0], 0);
                        if (outcome == SrpSingleContextOutcome.CompletedBothEyes) temporal.Check(eyes[1], 1);
                    }
                }
                return outcome;
            }
            catch { Dispose(); throw; }
            finally
            {
                try
                {
                    SrpEyeView.ReleasePrivate(eyes[0]);
                    SrpEyeView.ReleasePrivate(eyes[1]);
                }
                finally { rendering=null; }
            }
        }

        public override void Dispose()
        {
            base.Dispose();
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
