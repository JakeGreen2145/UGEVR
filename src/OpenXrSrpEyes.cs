using System;
using UnityEngine;

namespace Ugevr
{
    internal sealed class OpenXrSrpEyes : IOpenXRSingleContextEyes
    {
        readonly SrpCameraPass pass;
        readonly CameraState restore = new CameraState();
        readonly object asset;

        internal OpenXrSrpEyes(SrpCameraPass pass)
        {
            this.pass = pass;
            asset = pass.SelectPair(null, null);
        }

        public bool Current { get { return UnityPipelineAccess.IsCurrent(asset); } }
        public RenderPipelineKind Kind { get { return pass.Pipeline; } }

        public void BeginPair(RenderTexture left, RenderTexture right)
        {
            if (!ReferenceEquals(asset, pass.SelectPair(left, right)))
                throw new InvalidOperationException("OpenXR render pipeline changed.");
        }

        public Camera Draw(Camera source, Camera view, int index, StereoDrawFeatures features, StereoFrameExecutor frame,
            bool requestMotion = false)
        {
            Camera rendered;
            Render(source, view, null, index, features, frame, requestMotion, out rendered);
            return rendered;
        }

        public SrpSingleContextOutcome TryRenderSingleContextPair(Camera source, Camera left, Camera right,
            StereoDrawFeatures features, StereoFrameExecutor frame)
        {
            if (!frame.SingleContextReady || !(pass is UniversalCameraPass || pass is HighDefinitionCameraPass))
                return SrpSingleContextOutcome.NotAttempted;
            if (!Current || !left || !right || !left.targetTexture || !right.targetTexture ||
                left.targetTexture == right.targetTexture || left.nearClipPlane != right.nearClipPlane ||
                left.farClipPlane != right.farClipPlane)
                return SrpSingleContextOutcome.FailedMidPair;
            Camera unused;
            return Render(source, left, right, 0, features, frame, false, out unused);
        }

        SrpSingleContextOutcome Render(Camera source, Camera view, Camera right, int index,
            StereoDrawFeatures features, StereoFrameExecutor frame, bool requestMotion, out Camera rendered)
        {
            rendered = null;
            // URP needs the original AdditionalCameraData. HDRP copies it to
            // its two private history cameras. Both validate SRP begin/end.
            using (restore.Begin(source, null, CameraTransformRestoration.World, null, false))
            using (var near = new EyeNearClipScope(source, view.nearClipPlane, 1))
            {
                near.Apply();
                float originalFar = source.farClipPlane;
                float expectedFar = view.farClipPlane;
                try
                {
                    if (originalFar != expectedFar) source.farClipPlane = expectedFar;
                    if (source.farClipPlane != expectedFar || source.nearClipPlane != view.nearClipPlane)
                        throw new InvalidOperationException("SRP camera rejected OpenXR eye clips.");
                    source.transform.position = view.transform.position;
                    source.transform.rotation = view.transform.rotation;
                    source.rect = view.rect;
                    source.targetTexture = view.targetTexture;
                    source.worldToCameraMatrix = view.worldToCameraMatrix;
                    source.projectionMatrix = view.projectionMatrix;
                    if (ReferenceEquals(right, null))
                    {
                        rendered = pass.RenderEye(source, null, asset, index, frame, features, view.projectionMatrix,
                            predicted: view, requestMotion: requestMotion);
                        return SrpSingleContextOutcome.NotAttempted;
                    }

                    if (frame.DisableOcclusion) source.useOcclusionCulling = false;
                    var projection = view.projectionMatrix;
                    var rightProjection = right.projectionMatrix;
                    var pose = right.transform;
                    if (pass is UniversalCameraPass urp)
                        return urp.TryRenderSingleContextPair(source, null, asset,
                            view.targetTexture, projection,
                            right.targetTexture, pose.position, pose.rotation, right.worldToCameraMatrix,
                            rightProjection, rightProjection, frame, features.Mask, features.Mask, features.Vrs, view, right);

                    return ((HighDefinitionCameraPass)pass).TryRenderSingleContextPair(source, null, asset,
                        view.targetTexture, view.transform.position, view.transform.rotation,
                        view.worldToCameraMatrix, projection, projection,
                        right.targetTexture, pose.position, pose.rotation, right.worldToCameraMatrix,
                        rightProjection, rightProjection, frame, features.Mask, features.Mask, features.Vrs, view, right);
                }
                finally
                {
                    if (source && originalFar != expectedFar && source.farClipPlane == expectedFar)
                        source.farClipPlane = originalFar;
                }
            }
        }

        public void Dispose() => pass.Dispose();
    }
}
