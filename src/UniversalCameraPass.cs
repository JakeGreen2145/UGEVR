using System;
using UnityEngine;

namespace Ugevr
{
    internal sealed class UniversalCameraPass : SrpCameraPass, ISrpDesktopPass
    {
        internal readonly SrpCameraStackClassifier Stack;
        readonly Func<object, bool> getPost, getClearDepth;
        readonly ViewmodelPass.Eye viewmodel = new ViewmodelPass.Eye();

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

        public bool CanSuppressDesktop(Camera source,Camera child,object pipeline)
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
            RenderPairMember(selected, sample, pipeline, null);

        public void RenderStack(Camera selected, EyeView sample, object pipeline, Camera child, Matrix4x4 childProjection) =>
            RenderStack(selected, sample, pipeline, child, childProjection, default);

        internal void RenderStack(Camera selected, EyeView sample, object pipeline, Camera child,
            Matrix4x4 childProjection, SrpCoordinatorRuntimeHost.EyeLease lease)
        {
            RequireIdle();
            if (selected == null || child == null || !Eligible(selected, child))
                throw new InvalidOperationException("Expected one aligned URP depth-clearing overlay without post-processing.");
            // Equal pixel rectangles prevent URP from rescaling the child projection.
            using (viewmodel.Begin(child, selected.targetTexture, selected.rect, selected.worldToCameraMatrix, childProjection))
            using (lease.TrackOverlay(selected, child, viewmodel))
            {
                RenderPairMember(selected, sample, pipeline, child);
                viewmodel.Verify(selected);
            }
        }

        void RenderPairMember(Camera selected, EyeView sample, object pipeline, Camera child)
        {
            RequireIdle();
            if(!ReferenceEquals(Select(),pipeline))
                throw new InvalidOperationException("Universal Render Pipeline asset changed between eyes.");
            if(selected==null || selected.targetTexture==null || !Eligible(selected,child))
                throw new InvalidOperationException("URP 7 requires the selected base and exact overlay membership without post-processing.");
            try
            {
                overlay=child;
                asset=pipeline; rendering=selected;
                view=selected.worldToCameraMatrix; projection=selected.projectionMatrix;
                var expectedTarget = selected.targetTexture;
                if (child != null && !viewmodel.Aligned(expectedTarget, view))
                    throw new InvalidOperationException("URP base and overlay diverged during eye setup.");
                using (ObserveRender(sample, expectedTarget)) selected.Render();
                VerifyRender();
                if(!Eligible(selected,child))
                    throw new InvalidOperationException("URP eye camera callbacks missing, nested or changed during render.");
            }
            finally { ReleaseRender(); asset=null; }
        }
    }
}
