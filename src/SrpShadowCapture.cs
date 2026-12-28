using System;
using UnityEngine;

namespace Ugevr
{
    // URP and HDRP store different shadow resources, but both may reuse only
    // the authorized left camera's light and cascades in the same frame.
    internal sealed class SrpShadowCapture
    {
        readonly object pipeline;
        readonly float[] union = new float[16];
        readonly StereoShadowCascade[] planned = new StereoShadowCascade[StereoShadowCascadePlanner.MaxCascades];
        Camera left;
        int leftFrame, expectedLight, frame;
        long generation, capturedGeneration;
        object pass;

        internal Camera Right { get; private set; }
        internal int Light { get; private set; }
        internal int CascadeCount { get; private set; }
        internal bool Suppressed => !ReferenceEquals(Right, null);
        internal long Fallbacks;

        internal SrpShadowCapture(object pipeline) { this.pipeline = pipeline; }

        static int Frame()
        {
            try { return Time.frameCount; }
            catch { return -1; }
        }

        static bool SameFrame(int expected, int current) => expected < 0 || current < 0 || expected == current;

        internal void Begin(Camera camera, int frameCount, long pairGeneration, float[] matrix,
            StereoShadowCascade[] cascades, int count, int light)
        {
            Reset();
            if (camera == null || pairGeneration <= 0 || matrix == null || matrix.Length < union.Length ||
                cascades == null || count <= 0 || count > planned.Length || cascades.Length < count)
                return;
            Array.Copy(matrix, union, union.Length);
            Array.Copy(cascades, planned, count);
            CascadeCount = count;
            left = camera;
            leftFrame = Frame();
            if (leftFrame < 0) leftFrame = frameCount;
            generation = pairGeneration;
            expectedLight = light;
        }

        internal bool Authorizes(Camera camera) =>
            generation > 0 && left != null && ReferenceEquals(camera, left) &&
            UnityPipelineAccess.IsCurrent(pipeline) && SameFrame(leftFrame, Frame());

        internal bool MatchesLight(int light) => light != 0 && (expectedLight == 0 || expectedLight == light);
        internal bool CoversUnion() => StereoShadowCoverageVerifier.VerifyUnionCullingMatrix(left, union);
        internal bool CoversCascades(Vector4[] spheres, int count, bool squared) =>
            StereoShadowCoverageVerifier.VerifyCascadeSpheresEnclosePlanned(spheres, count, squared, planned, CascadeCount);

        internal void Record(object owner, int light)
        {
            pass = owner;
            Light = light;
            capturedGeneration = generation;
            frame = Frame();
        }

        internal void Discard(bool fallback = false)
        {
            pass = null;
            Light = 0;
            capturedGeneration = 0;
            Right = null;
            if (fallback) ++Fallbacks;
        }

        internal bool End(long pairGeneration)
        {
            left = null;
            generation = 0;
            CascadeCount = 0;
            if (pairGeneration > 0 && pairGeneration == capturedGeneration) return true;
            Discard();
            return false;
        }

        internal void Reset() => End(0);

        internal bool Suppress(Camera camera)
        {
            int now = Frame();
            if (generation != 0 || capturedGeneration == 0 || !UnityPipelineAccess.IsCurrent(pipeline) || !SameFrame(frame, now))
            {
                Reset();
                return false;
            }
            Right = camera;
            frame = now;
            return true;
        }

        internal bool IsCurrentRight => Right != null && UnityPipelineAccess.IsCurrent(pipeline) && SameFrame(frame, Frame());
        internal bool Owns(object owner) => capturedGeneration > 0 && ReferenceEquals(pass, owner);
    }
}
