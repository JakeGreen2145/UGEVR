using System;
using System.Collections;
using UnityEngine;

namespace Ugevr
{
    internal sealed class UniversalCameraPass : SrpCameraPass, ISrpDesktopPass, IDisposable
    {
        readonly Func<object,object> getStack;
        readonly Func<object,bool> isBaseRenderType,isOverlayRenderType,getPost,getClearDepth;
        Camera cachedBaseCamera,cachedOverlayCamera;
        Component cachedBaseData,cachedOverlayData;
        readonly CameraState viewmodelState=new CameraState();
        CameraState overlayState;
        Matrix4x4 overlayProjection;
        int overlayMask;
        float overlayNear,overlayFar;
        SrpSecondaryEyeCamera secondaryEye;
        SrpSingleContextEyeSession singleContextSession;
        readonly Action scRenderEye0,scBeforeArmEye0,scOnEye0End,scOnEye1Begin,scOnEye1End;
        readonly Action<int,Camera> scOnEyeBegin;
        Camera scEye0,scEye1;
        RenderTexture scLeftTarget,scRightTarget;
        HiddenAreaMeshPass scLeftHiddenArea,scRightHiddenArea;
        D3D11VrsCamera scVrs;
        Matrix4x4 scLeftVrsProj,scRightVrsProj;
        EyeView scSample;
        HiddenAreaMeshPass.Scope scActiveHidden;
        D3D11VrsCamera.Lease scActiveVrs;

        public UniversalCameraPass() : base("URP",
            "UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime",
            "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset")
        {
            var renderType=additional.GetProperty("renderType");
            var stack=additional.GetProperty("cameraStack");
            var clearDepth=additional.GetProperty("clearDepth");
            var post=additional.GetProperty("renderPostProcessing");
            if(renderType==null || stack==null || post==null)
                throw new InvalidOperationException("Missing URP camera or pipeline settings.");
            getStack=SrpReflection.BindObjectGetter(additional,stack);
            getPost=SrpReflection.BindGetter<bool>(additional,post);
            if(clearDepth!=null) getClearDepth=SrpReflection.BindGetter<bool>(additional,clearDepth);
            isBaseRenderType=SrpReflection.BindEnumEquals(additional,renderType,Enum.Parse(renderType.PropertyType,"Base"));
            isOverlayRenderType=SrpReflection.BindEnumEquals(additional,renderType,Enum.Parse(renderType.PropertyType,"Overlay"));
            scRenderEye0=SingleContextRenderEye0;
            scBeforeArmEye0=SingleContextBeforeArmEye0;
            scOnEyeBegin=SingleContextOnEyeBegin;
            scOnEye0End=SingleContextOnEye0End;
            scOnEye1Begin=SingleContextOnEye1Begin;
            scOnEye1End=SingleContextOnEye1End;
        }

        Component GetAdditionalData(Camera target,ref Camera cachedCamera,ref Component cachedData)
        {
            if(cachedCamera==target && cachedData!=null) return cachedData;
            var data=target.GetComponent(additional);
            cachedCamera=target;
            cachedData=data;
            return data;
        }

        bool Eligible(Camera selected,Camera child)
        {
            var data=GetAdditionalData(selected,ref cachedBaseCamera,ref cachedBaseData);
            if(data==null) return ReferenceEquals(child,null);
            if(!isBaseRenderType(data) || getPost(data) ||
               !(getStack(data) is IList cameras)) return false;
            if(ReferenceEquals(child,null)) return cameras.Count==0;
            if(child==null || cameras.Count!=1 || !ReferenceEquals(cameras[0],child) ||
               !ViewmodelPass.Compatible(selected,child) || getClearDepth==null) return false;
            var extra=GetAdditionalData(child,ref cachedOverlayCamera,ref cachedOverlayData);
            return extra!=null && isOverlayRenderType(extra) &&
                   getClearDepth(extra) && !getPost(extra);
        }

        public bool CanSuppressDesktop(Camera source,Camera child,object pipeline)
        {
            return ReferenceEquals(rendering,null) && Eligible(source,child);
        }

        protected override void ObserveBegin(Camera camera,EyeView sample)
        {
            if(camera==rendering) sample?.Observe(camera);
            else overlayState.ObserveCulling(camera);
        }

        protected override bool MatchesPass()
        {
            if(ReferenceEquals(overlay,null)) return true;
            return overlay!=null && overlay.isActiveAndEnabled && overlay.targetTexture==target &&
                overlay.nearClipPlane==overlayNear && overlay.farClipPlane==overlayFar &&
                overlay.cullingMask==overlayMask && UnityValue.Same(overlay.pixelRect, rendering.pixelRect) &&
                UnityValue.ExactFiniteMatrixEqual(overlay.worldToCameraMatrix, view) &&
                UnityValue.ExactFiniteMatrixEqual(overlay.projectionMatrix, overlayProjection);
        }

        public void Render(Camera selected,EyeView sample,object pipeline)
        {
            RenderPairMember(selected,sample,pipeline,null,default(Matrix4x4));
        }

        public void RenderStack(Camera selected,EyeView sample,object pipeline,Camera child,Matrix4x4 childProjection)
        {
            RequireIdle();
            if(!CameraLifetime.DesktopCandidate(child) || selected==null || !Eligible(selected,child))
                throw new InvalidOperationException("Expected one aligned URP depth-clearing overlay without post-processing.");
            var desktop=child.rect;
            using(var restore=viewmodelState.BeginForViewmodel(child))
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
            RequireIdle();
            if(!ReferenceEquals(Select(),pipeline))
                throw new InvalidOperationException("Universal Render Pipeline asset changed between eyes.");
            if(selected==null || selected.targetTexture==null || !Eligible(selected,child))
                throw new InvalidOperationException("URP 7 requires the selected base and exact overlay membership without post-processing.");
            try
            {
                overlay=child; overlayProjection=childProjection; overlayMask=child==null?0:child.cullingMask;
                asset=pipeline; rendering=selected;
                if(child!=null) { overlayNear=child.nearClipPlane; overlayFar=child.farClipPlane; }
                view=selected.worldToCameraMatrix; projection=selected.projectionMatrix;
                using(ObserveRender(sample, selected.targetTexture)) selected.Render();
                VerifyRender();
                if(!Eligible(selected,child))
                    throw new InvalidOperationException("URP eye camera callbacks missing, nested or changed during render.");
            }
            finally { ReleaseRender(); asset=null; }
        }

        internal SrpSingleContextOutcome TryRenderSingleContextPair(
            Camera selected,EyeView sample,object pipeline,
            RenderTexture leftTarget,Matrix4x4 leftVrsProj,
            RenderTexture rightTarget,Vector3 rightPos,Quaternion rightRot,Matrix4x4 rightView,Matrix4x4 rightProj,Matrix4x4 rightVrsProj,
            StereoFrameExecutor frame,HiddenAreaMeshPass leftHiddenArea,HiddenAreaMeshPass rightHiddenArea,D3D11VrsCamera vrs)
        {
            if(!frame.SingleContextReady) return SrpSingleContextOutcome.NotAttempted;
            var bridge=frame.Host.SingleContextBridge;
            if(bridge==null || !bridge.IsValid || bridge.PipelineKind!=RenderPipelineKind.Universal)
                return SrpSingleContextOutcome.NotAttempted;
            if(!ReferenceEquals(rendering,null))
                return SrpSingleContextOutcome.NotAttempted;
            if(selected==null || leftTarget==null || rightTarget==null || leftTarget==rightTarget ||
               selected.targetTexture!=leftTarget || !ReferenceEquals(Select(),pipeline) || !Eligible(selected,null))
                return SrpSingleContextOutcome.NotAttempted;

            if(secondaryEye==null)
            {
                secondaryEye=new SrpSecondaryEyeCamera(RenderPipelineKind.Universal,additional);
                if(!secondaryEye.IsValid)
                {
                    secondaryEye.Dispose();
                    secondaryEye=null;
                    return SrpSingleContextOutcome.NotAttempted;
                }
            }
            if(singleContextSession==null)
            {
                singleContextSession=SrpSingleContextEyeSession.TryCreate();
                if(singleContextSession==null) return SrpSingleContextOutcome.NotAttempted;
            }

            Camera eye1;
            if(!secondaryEye.Prepare(selected,rightTarget,rightPos,rightRot,rightView,rightProj,
                requireNoPostProcessing: true,disableOcclusionCulling: frame.DisableOcclusion,out eye1))
                return SrpSingleContextOutcome.NotAttempted;

            try
            {
                asset=pipeline;
                rendering=selected;
                scEye0=selected;
                scEye1=eye1;
                scLeftTarget=leftTarget;
                scRightTarget=rightTarget;
                scLeftHiddenArea=leftHiddenArea;
                scRightHiddenArea=rightHiddenArea;
                scVrs=vrs;
                scLeftVrsProj=leftVrsProj[0,0]>0 && leftVrsProj[1,1]>0 ? leftVrsProj : selected.projectionMatrix;
                scRightVrsProj=rightVrsProj[0,0]>0 && rightVrsProj[1,1]>0 ? rightVrsProj : rightProj;
                scSample=sample;
                scActiveHidden=default(HiddenAreaMeshPass.Scope);
                scActiveVrs=default(D3D11VrsCamera.Lease);

                bool useShadows=frame.UseShadows;
                var outcome=singleContextSession.Execute(
                    frame.Host,
                    bridge,
                    selected,
                    eye1,
                    Time.frameCount,
                    useShadows ? QualitySettings.shadowDistance : 0f,
                    useShadows ? QualitySettings.shadowCascades : 0,
                    useShadows && QualitySettings.shadows!=ShadowQuality.Disable,
                    frame.DisableOcclusion,
                    scRenderEye0,
                    scOnEyeBegin,
                    scOnEye0End,
                    scOnEye1Begin,
                    scOnEye1End,
                    scBeforeArmEye0);

                if(outcome==SrpSingleContextOutcome.CompletedBothEyes)
                {
                    if(!ReferenceEquals(Select(),pipeline) || !Eligible(selected,null) ||
                       selected.targetTexture!=leftTarget || eye1.targetTexture!=rightTarget ||
                       !leftTarget || !rightTarget || !leftTarget.IsCreated() || !rightTarget.IsCreated())
                        return SrpSingleContextOutcome.FailedMidPair;
                }
                else if(outcome==SrpSingleContextOutcome.LeftEyeOnlyFallback)
                {
                    if(!ReferenceEquals(Select(),pipeline) || !Eligible(selected,null) ||
                       selected.targetTexture!=leftTarget || !leftTarget || !leftTarget.IsCreated())
                        return SrpSingleContextOutcome.FailedMidPair;
                }
                return outcome;
            }
            finally
            {
                try { CloseSingleContextPeripherals(); } catch { }
                secondaryEye?.ReleaseTarget();
                scEye0=scEye1=null;
                scLeftTarget=scRightTarget=null;
                scLeftHiddenArea=scRightHiddenArea=null;
                scVrs=null;
                scSample=null;
                ReleaseRender();
                asset=null;
            }
        }

        void SingleContextRenderEye0() => scEye0.Render();

        void SingleContextBeforeArmEye0()
        {
            if(scLeftHiddenArea!=null)
                scActiveHidden=scLeftHiddenArea.Begin(scEye0,scLeftTarget,0,HiddenAreaMeshPass.Pipeline.Universal);
            if(scVrs!=null)
                scActiveVrs=scVrs.Begin(scEye0,0,scLeftVrsProj);
        }

        void SingleContextOnEyeBegin(int eyeIdx,Camera cam)
        {
            if(scSample!=null)
            {
                scSample.Eye=eyeIdx;
                scSample.Observe(cam);
            }
        }

        void SingleContextOnEye0End() => CloseSingleContextPeripherals();

        void SingleContextOnEye1Begin()
        {
            if(scRightHiddenArea!=null)
                scActiveHidden=scRightHiddenArea.Begin(scEye1,scRightTarget,1,HiddenAreaMeshPass.Pipeline.Universal);
            if(scVrs!=null)
                scActiveVrs=scVrs.Begin(scEye1,1,scRightVrsProj);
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
            if(secondaryEye!=null)
            {
                secondaryEye.Dispose();
                secondaryEye=null;
            }
        }
    }
}
