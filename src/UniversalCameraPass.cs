using System;
using UnityEngine;

namespace Ugevr
{
    internal sealed class UniversalCameraPass : SrpCameraPass
    {
        internal override SrpCameraStackClassifier Stack { get; }
        internal override RenderPipelineKind Pipeline => RenderPipelineKind.Universal;
        readonly Func<object, bool> getPost, getClearDepth;
        readonly ViewmodelPass.Eye viewmodel = new ViewmodelPass.Eye();
        SrpSecondaryEyeCamera secondaryEye;
        Action<object, object> copyMotionSettings;
        bool triedMotionSettings;
        SrpSingleContextEyeSession singleContextSession;

        public UniversalCameraPass() : this(
            SrpCameraStackClassifier.UrpCameraDataTypeName,
            "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset", null) { }

        internal UniversalCameraPass(string data, string assetName, Type manager)
            : base("URP", data, assetName, manager)
        {
            Stack = new SrpCameraStackClassifier(additional);
            var clearDepth = additional.GetProperty("clearDepth");
            var post = additional.GetProperty("renderPostProcessing");
            if (!Stack.IsUrpBound || !Stack.HasNamedRoles || post == null)
                throw new InvalidOperationException("Missing URP camera or pipeline settings.");
            getPost = SrpReflection.BindGetter<bool>(additional, post);
            if (clearDepth != null) getClearDepth = SrpReflection.BindGetter<bool>(additional, clearDepth);
        }

        bool Eligible(Camera selected, Camera child)
        {
            if (!Stack.MatchesStack(selected, child, out var data, out var extra) ||
                (data != null && getPost(data))) return false;
            return extra == null || (ViewmodelPass.Compatible(selected, child) &&
                getClearDepth != null && getClearDepth(extra) && !getPost(extra));
        }

        public override bool CanSuppressDesktop(Camera source,Camera child,object pipeline)
        {
            return ReferenceEquals(rendering,null) && Eligible(source,child);
        }

        protected override void ObserveBegin(Camera camera,EyeView sample)
        {
            if(camera==rendering) sample?.Observe(camera);
            else viewmodel.ObserveCulling(camera);
        }

        protected override bool MatchesPass() => ReferenceEquals(overlay, null) ||
            (viewmodel.Aligned(target, view) && UnityValue.Same(overlay.pixelRect, rendering.pixelRect));

        public void Render(Camera selected, EyeView sample, object pipeline) =>
            RenderEye(selected, sample, pipeline, 0, default, default, default);

        public void RenderStack(Camera selected, EyeView sample, object pipeline, Camera child, Matrix4x4 childProjection)
        {
            if (!child) throw new InvalidOperationException("Missing URP overlay.");
            RenderEye(selected, sample, pipeline, 0, default, default, default, child, childProjection);
        }

        protected override void Prepare(Camera source, object pipeline, int eye)
        {
            rendering = source;
            if (MotionView && ReferenceEquals(overlay, null) && PrepareMotionView(source, MotionView))
                rendering = MotionView;
            if (!ReferenceEquals(overlay, null) && !Eligible(source, overlay))
                throw new InvalidOperationException("URP 7 requires the selected base and exact overlay membership without post-processing.");
        }

        // Keep each predicted camera's own previous VP and renderer history.
        // Copy only settings, never the desktop stack or temporal state. If
        // isolation is unavailable, render normally and report the borrowed
        // camera so the caller rejects motion for the pair.
        bool PrepareMotionView(Camera source, Camera camera)
        {
            if (camera == source || camera.enabled) return false;
            try
            {
                if (!Stack.MatchesStack(source, null, out var data, out _) ||
                    (data != null && getPost(data)) ||
                    !Stack.MatchesStack(camera, null, out var destination, out _)) return false;
                if (data == null) return destination == null;
                if (!triedMotionSettings)
                {
                    triedMotionSettings = true;
                    copyMotionSettings = SrpSecondaryEyeCamera.CompileUrpFieldCopier(additional);
                }
                if (copyMotionSettings == null) return false;
                if (destination == null) destination = camera.gameObject.AddComponent(additional);
                if (destination == null || ReferenceEquals(destination, data)) return false;
                copyMotionSettings(data, destination);
                return Eligible(camera, null);
            }
            catch (Exception) { return false; }
        }

        protected override void DrawPrepared(EyeView sample, int eye, SrpCoordinatorRuntimeHost.EyeLease lease,
            Matrix4x4 childProjection)
        {
            if (ReferenceEquals(overlay, null)) DrawBase(sample);
            // Equal pixel rectangles prevent URP from rescaling the child projection.
            else using (viewmodel.Begin(overlay, target, rendering.rect, view, childProjection))
            using (lease.TrackOverlay(rendering, overlay, viewmodel))
            {
                DrawBase(sample);
                viewmodel.Verify(rendering);
            }
        }

        void DrawBase(EyeView sample)
        {
            if (!Eligible(rendering, overlay))
                throw new InvalidOperationException("URP camera or overlay changed during setup.");
            RenderObserved(sample);
            if (!Eligible(rendering, overlay))
                throw new InvalidOperationException("URP stack changed during render.");
        }

        protected override SrpSingleContextOutcome TryRenderSingleContextPair(Camera selected, EyeView sample, object pipeline,
            ref SrpEyeView left, ref SrpEyeView right, StereoFrameExecutor frame, ISrpSingleContextStereoBridge bridge,
            D3D11VrsCamera vrs, Camera predictedLeft = null, Camera predictedRight = null)
        {
            if (!Eligible(selected, null)) return SrpSingleContextOutcome.NotAttempted;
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
                singleContextSession=SrpSingleContextEyeSession.TryCreate(eventManager);
                if(singleContextSession==null) return SrpSingleContextOutcome.NotAttempted;
            }

            Camera eye1;
            if(!secondaryEye.Prepare(selected,right.Target,right.Position,right.Rotation,right.View,right.Projection,
                requireNoPostProcessing: true,disableOcclusionCulling: frame.DisableOcclusion,out eye1))
                return SrpSingleContextOutcome.NotAttempted;

            try
            {
                asset=pipeline;
                rendering=selected;
                var outcome = singleContextSession.ExecuteCameras(frame, bridge, selected, eye1,
                    ref left, ref right, vrs, sample, predictedLeft: predictedLeft, predictedRight: predictedRight);
                if ((outcome == SrpSingleContextOutcome.CompletedBothEyes || outcome == SrpSingleContextOutcome.LeftEyeOnlyFallback) &&
                    (!ReferenceEquals(Select(), pipeline) || !Eligible(selected, null)))
                    return SrpSingleContextOutcome.FailedMidPair;
                return outcome;
            }
            finally
            {
                secondaryEye?.ReleaseTarget();
                rendering=null;
                asset=null;
            }
        }

        public override void Dispose()
        {
            base.Dispose();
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
