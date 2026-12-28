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
        int frame, expectedLight;
        internal long Generation { get; private set; }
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
            frame = Frame();
            if (frame < 0) frame = frameCount;
            Generation = pairGeneration;
            expectedLight = light;
        }

        internal bool Authorizes(Camera camera) =>
            Generation > 0 && left != null && ReferenceEquals(camera, left) &&
            UnityPipelineAccess.IsCurrent(pipeline) && SameFrame(frame, Frame());

        internal bool MatchesLight(int light) => light != 0 && (expectedLight == 0 || expectedLight == light);
        internal bool CoversUnion() => StereoShadowCoverageVerifier.VerifyUnionCullingMatrix(left, union);
        internal bool CoversCascades(Vector4[] spheres, int count, bool squared) =>
            StereoShadowCoverageVerifier.VerifyCascadeSpheresEnclosePlanned(spheres, count, squared, planned, CascadeCount);

        // A deferred render callback can arrive after another pair or pipeline took over.
        internal bool Record(long generation, object owner, int light)
        {
            if (owner == null || !MatchesLight(light) || !Authorizes(left) || Generation != generation)
                return false;
            pass = owner;
            Light = light;
            return true;
        }

        internal void Discard(bool fallback = false)
        {
            pass = null;
            Light = 0;
            Right = null;
            if (fallback) ++Fallbacks;
        }

        internal bool End(long pairGeneration)
        {
            bool valid = pairGeneration > 0 && pass != null && Generation == pairGeneration && Authorizes(left);
            left = null;
            Generation = 0;
            CascadeCount = 0;
            if (valid) return true;
            Discard();
            return false;
        }

        internal void Reset() => End(0);

        internal bool Suppress(Camera camera)
        {
            int now = Frame();
            if (camera == null || Generation != 0 || pass == null || !UnityPipelineAccess.IsCurrent(pipeline) || !SameFrame(frame, now))
            {
                Reset();
                return false;
            }
            Right = camera;
            return true;
        }

        internal bool IsCurrentRight => Right != null && UnityPipelineAccess.IsCurrent(pipeline) && SameFrame(frame, Frame());
        internal bool Owns(object owner) => Generation == 0 && pass != null && ReferenceEquals(pass, owner);
    }
}
