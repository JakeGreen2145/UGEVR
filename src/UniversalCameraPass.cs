using System;
using System.Collections;
using UnityEngine;

namespace Ugevr
{
    internal sealed class UniversalCameraPass : SrpCameraPass, ISrpDesktopPass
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
    }
}
