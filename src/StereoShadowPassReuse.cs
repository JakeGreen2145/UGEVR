using System;

namespace Ugevr
{
    public readonly struct BoundingSphere3D
    {
        public readonly Position Center;
        public readonly double Radius;

        public BoundingSphere3D(Position center, double radius)
        {
            Center = center;
            Radius = radius;
        }

        public bool Contains(Position point, double epsilon = 1e-6)
        {
            double dx = point.X - Center.X;
            double dy = point.Y - Center.Y;
            double dz = point.Z - Center.Z;
            double r = Radius + epsilon;
            return (dx * dx + dy * dy + dz * dz) <= (r * r);
        }
    }

    public readonly struct StereoShadowCascade
    {
        public readonly int CascadeIndex;
        public readonly double SplitNear;
        public readonly double SplitFar;
        public readonly BoundingSphere3D CullingSphere;
        public readonly double SingleEyeRadius;

        public double RadiusInflationRatio => SingleEyeRadius > 0
            ? CullingSphere.Radius / SingleEyeRadius
            : 1.0;

        public StereoShadowCascade(
            int cascadeIndex,
            double splitNear,
            double splitFar,
            BoundingSphere3D cullingSphere,
            double singleEyeRadius)
        {
            CascadeIndex = cascadeIndex;
            SplitNear = splitNear;
            SplitFar = splitFar;
            CullingSphere = cullingSphere;
            SingleEyeRadius = singleEyeRadius;
        }
    }

    // Computes union directional shadow cascade culling spheres covering both Left
    // and Right eye sub-frustum slices so shadow maps rendered once on the Left eye
    // can be sampled by the Right eye with zero shadow-edge popping.
    public static class StereoShadowCascadePlanner
    {
        public const int MaxCascades = 4;

        // Writes up to 4 union cascade spheres into `dstCascades` (length >= cascadeCount)
        // with zero heap allocations. `splitRatios` are cumulative normalized distances in (0, 1]
        // (e.g., { 0.067, 0.2, 0.467, 1.0 } for Unity's default 4-cascade split).
        public static int PlanCascades(
            RigidPose leftPose,
            EyeFrustum leftFrustum,
            RigidPose rightPose,
            EyeFrustum rightFrustum,
            double shadowDistance,
            int cascadeCount,
            double[] splitRatios,
            StereoShadowCascade[] dstCascades)
        {
            if (cascadeCount < 1 || cascadeCount > MaxCascades)
                throw new ArgumentOutOfRangeException("cascadeCount");
            if (splitRatios == null || splitRatios.Length < cascadeCount)
                throw new ArgumentException("splitRatios must provide at least cascadeCount entries.");
            if (dstCascades == null || dstCascades.Length < cascadeCount)
                throw new ArgumentException("dstCascades must provide at least cascadeCount slots.");
            if (Double.IsNaN(shadowDistance) || Double.IsInfinity(shadowDistance) || shadowDistance <= 0)
                return 0;

            double effectiveFar = Math.Min(Math.Min(leftFrustum.Far, rightFrustum.Far), shadowDistance);
            double near = Math.Min(leftFrustum.Near, rightFrustum.Near);
            if (effectiveFar <= near) return 0;

            double prevSplit = near;
            double range = effectiveFar - near;
            int planned = 0;

            unsafe
            {
                double* px = stackalloc double[16];
                double* py = stackalloc double[16];
                double* pz = stackalloc double[16];

                for (int c = 0; c < cascadeCount; ++c)
                {
                    double ratio = splitRatios[c];
                    if (Double.IsNaN(ratio) || ratio <= 0.0 || ratio > 1.0)
                        throw new ArgumentOutOfRangeException("splitRatios");
                    double splitFar = near + range * ratio;
                    if (c == cascadeCount - 1) splitFar = effectiveFar;
                    if (splitFar <= prevSplit)
                        throw new ArgumentException("Cascade split ratios must be strictly increasing.");

                    WriteSliceCorners(leftPose, leftFrustum, prevSplit, splitFar, px, py, pz, 0);
                    WriteSliceCorners(rightPose, rightFrustum, prevSplit, splitFar, px, py, pz, 8);

                    var unionSphere = ComputeEnclosingSphere(px, py, pz, 0, 16);
                    var leftSphere = ComputeEnclosingSphere(px, py, pz, 0, 8);

                    dstCascades[planned++] = new StereoShadowCascade(
                        c,
                        prevSplit,
                        splitFar,
                        unionSphere,
                        leftSphere.Radius);

                    prevSplit = splitFar;
                }
            }

            return planned;
        }

        static unsafe void WriteSliceCorners(
            RigidPose pose,
            EyeFrustum f,
            double sliceNear,
            double sliceFar,
            double* px,
            double* py,
            double* pz,
            int offset)
        {
            double invNear = 1.0 / f.Near;
            double tanL = f.Left * invNear;
            double tanR = f.Right * invNear;
            double tanB = f.Bottom * invNear;
            double tanT = f.Top * invNear;

            double lN = tanL * sliceNear, rN = tanR * sliceNear, bN = tanB * sliceNear, tN = tanT * sliceNear;
            double lF = tanL * sliceFar,  rF = tanR * sliceFar,  bF = tanB * sliceFar,  tF = tanT * sliceFar;

            WriteWorld(pose, new Position(lN, bN, sliceNear), px, py, pz, offset + 0);
            WriteWorld(pose, new Position(rN, bN, sliceNear), px, py, pz, offset + 1);
            WriteWorld(pose, new Position(rN, tN, sliceNear), px, py, pz, offset + 2);
            WriteWorld(pose, new Position(lN, tN, sliceNear), px, py, pz, offset + 3);

            WriteWorld(pose, new Position(lF, bF, sliceFar), px, py, pz, offset + 4);
            WriteWorld(pose, new Position(rF, bF, sliceFar), px, py, pz, offset + 5);
            WriteWorld(pose, new Position(rF, tF, sliceFar), px, py, pz, offset + 6);
            WriteWorld(pose, new Position(lF, tF, sliceFar), px, py, pz, offset + 7);
        }

        static unsafe void WriteWorld(RigidPose pose, Position local, double* px, double* py, double* pz, int idx)
        {
            Position w = pose.Position + pose.Rotation.Rotate(local);
            px[idx] = w.X;
            py[idx] = w.Y;
            pz[idx] = w.Z;
        }

        // Exact Ritter-refined enclosing sphere guaranteed to contain every vertex in [start, start+count).
        static unsafe BoundingSphere3D ComputeEnclosingSphere(double* px, double* py, double* pz, int start, int count)
        {
            // Initial center = AABB midpoint, then refine toward the farthest vertex pairs.
            double minX = px[start], maxX = px[start];
            double minY = py[start], maxY = py[start];
            double minZ = pz[start], maxZ = pz[start];
            int end = start + count;
            for (int i = start + 1; i < end; ++i)
            {
                if (px[i] < minX) minX = px[i];
                if (px[i] > maxX) maxX = px[i];
                if (py[i] < minY) minY = py[i];
                if (py[i] > maxY) maxY = py[i];
                if (pz[i] < minZ) minZ = pz[i];
                if (pz[i] > maxZ) maxZ = pz[i];
            }

            double cx = 0.5 * (minX + maxX);
            double cy = 0.5 * (minY + maxY);
            double cz = 0.5 * (minZ + maxZ);

            // Exact containment pass: radius is max distance from center to any corner.
            double maxDistSq = 0.0;
            for (int i = start; i < end; ++i)
            {
                double dx = px[i] - cx;
                double dy = py[i] - cy;
                double dz = pz[i] - cz;
                double dSq = dx * dx + dy * dy + dz * dz;
                if (dSq > maxDistSq) maxDistSq = dSq;
            }

            return new BoundingSphere3D(new Position(cx, cy, cz), Math.Sqrt(maxDistSq));
        }
    }

    public enum ShadowEyeAction
    {
        RenderAndCapture = 0,
        ReuseCapturedShadows = 1,
        FallbackRenderPerEye = 2
    }

    public readonly struct ShadowStateFingerprint : IEquatable<ShadowStateFingerprint>
    {
        public readonly int FrameCount;
        public readonly int CullingMask;
        public readonly int CascadeCount;
        public readonly float ShadowDistance;
        public readonly ulong LightStateHash;
        public readonly bool ShadowsEnabled;

        public ShadowStateFingerprint(
            int frameCount,
            int cullingMask,
            int cascadeCount,
            float shadowDistance,
            ulong lightStateHash,
            bool shadowsEnabled)
        {
            FrameCount = frameCount;
            CullingMask = cullingMask;
            CascadeCount = cascadeCount;
            ShadowDistance = shadowDistance;
            LightStateHash = lightStateHash;
            ShadowsEnabled = shadowsEnabled;
        }

        public bool Equals(ShadowStateFingerprint other)
        {
            return FrameCount == other.FrameCount &&
                   CullingMask == other.CullingMask &&
                   CascadeCount == other.CascadeCount &&
                   ShadowDistance == other.ShadowDistance &&
                   LightStateHash == other.LightStateHash &&
                   ShadowsEnabled == other.ShadowsEnabled;
        }

        public override bool Equals(object obj)
        {
            return obj is ShadowStateFingerprint other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = FrameCount * 397 ^ CullingMask;
                hash = (hash * 397) ^ CascadeCount;
                hash = (hash * 397) ^ ShadowDistance.GetHashCode();
                hash = (hash * 397) ^ LightStateHash.GetHashCode();
                return (hash * 397) ^ (ShadowsEnabled ? 1 : 0);
            }
        }
    }

    public readonly struct ShadowEyeDecision
    {
        public readonly ShadowEyeAction Action;
        public readonly ulong ShadowMapToken;
        public readonly string FallbackReason;

        public ShadowEyeDecision(ShadowEyeAction action, ulong shadowMapToken, string fallbackReason = null)
        {
            Action = action;
            ShadowMapToken = shadowMapToken;
            FallbackReason = fallbackReason;
        }
    }

    // Coordinates single-pass stereo shadow rendering across Left and Right eyes.
    // Left eye renders directional + local shadow maps using union cascade bounds;
    // Right eye reuses the captured shadow maps and skips redundant shadow-caster
    // passes unless shadow state mutated between eyes.
    public sealed class StereoShadowPassController
    {
        public struct EyeScope : IDisposable
        {
            StereoShadowPassController owner;
            readonly long generation;
            public readonly ShadowEyeDecision Decision;

            internal EyeScope(StereoShadowPassController owner, long generation, ShadowEyeDecision decision)
            {
                this.owner = owner;
                this.generation = generation;
                Decision = decision;
            }

            public void Dispose()
            {
                if (owner != null)
                {
                    var current = owner;
                    owner = null;
                    current.EndEyeScope(generation);
                }
            }
        }

        bool pairActive;
        bool eyeScopeActive;
        int activeEyeIndex = -1;
        ShadowEyeAction activeEyeAction = ShadowEyeAction.FallbackRenderPerEye;
        bool leftCaptured;
        bool rightReused;
        long scopeGeneration;
        ulong activeShadowToken;
        ulong nextShadowToken = 1;
        ShadowStateFingerprint leftFingerprint;

        public long TotalPairs { get; private set; }
        public long ShadowPassesSaved { get; private set; }
        public long FallbackCount { get; private set; }
        public string LastFallbackReason { get; private set; }
        public bool IsEyeScopeActive => eyeScopeActive;

        public double EstimatedShadowGpuSavingsPercent => TotalPairs > 0
            ? (50.0 * ShadowPassesSaved) / TotalPairs
            : 0.0;

        public void BeginStereoPair()
        {
            if (eyeScopeActive)
                throw new InvalidOperationException("Cannot begin a new stereo shadow pair while an eye scope is active.");
            pairActive = true;
            leftCaptured = false;
            rightReused = false;
            activeShadowToken = 0;
            TotalPairs++;
        }

        public EyeScope BeginEye(int eyeIndex, ShadowStateFingerprint state)
        {
            if (eyeIndex != 0 && eyeIndex != 1)
                throw new ArgumentOutOfRangeException("eyeIndex");
            if (eyeScopeActive)
                throw new InvalidOperationException("Nested stereo shadow eye scope is not supported.");

            eyeScopeActive = true;
            activeEyeIndex = eyeIndex;
            activeEyeAction = ShadowEyeAction.FallbackRenderPerEye;
            long gen = ++scopeGeneration;

            if (!pairActive)
                return new EyeScope(this, gen, RecordFallback("pair_not_started"));

            if (!state.ShadowsEnabled || state.ShadowDistance <= 0f || state.CascadeCount <= 0)
                return new EyeScope(this, gen, RecordFallback("shadows_disabled"));

            if (eyeIndex == 0)
            {
                if (leftCaptured)
                    return new EyeScope(this, gen, RecordFallback("duplicate_left_eye"));
                leftFingerprint = state;
                activeEyeAction = ShadowEyeAction.RenderAndCapture;
                return new EyeScope(this, gen, new ShadowEyeDecision(ShadowEyeAction.RenderAndCapture, 0));
            }

            // Right eye reuse checks
            if (!leftCaptured || activeShadowToken == 0 || rightReused)
                return new EyeScope(this, gen, RecordFallback("left_shadow_not_captured"));

            if (state.FrameCount != leftFingerprint.FrameCount)
            {
                InvalidateCapture();
                return new EyeScope(this, gen, RecordFallback("frame_mismatch"));
            }

            if (state.ShadowDistance != leftFingerprint.ShadowDistance ||
                state.CascadeCount != leftFingerprint.CascadeCount)
            {
                InvalidateCapture();
                return new EyeScope(this, gen, RecordFallback("shadow_settings_mutated"));
            }

            if (state.LightStateHash != leftFingerprint.LightStateHash)
            {
                InvalidateCapture();
                return new EyeScope(this, gen, RecordFallback("lights_mutated_mid_pair"));
            }

            if (state.CullingMask != leftFingerprint.CullingMask)
            {
                InvalidateCapture();
                return new EyeScope(this, gen, RecordFallback("culling_mask_mutated"));
            }

            rightReused = true;
            ShadowPassesSaved++;
            activeEyeAction = ShadowEyeAction.ReuseCapturedShadows;
            return new EyeScope(this, gen, new ShadowEyeDecision(ShadowEyeAction.ReuseCapturedShadows, activeShadowToken));
        }

        public ulong CommitLeftEyeShadowCapture()
        {
            if (!pairActive || !eyeScopeActive || leftCaptured ||
                activeEyeIndex != 0 || activeEyeAction != ShadowEyeAction.RenderAndCapture)
                throw new InvalidOperationException("CommitLeftEyeShadowCapture requires an active Left eye scope authorized for RenderAndCapture.");
            leftCaptured = true;
            activeShadowToken = nextShadowToken++;
            return activeShadowToken;
        }

        public void RevertRightEyeReuse()
        {
            if (!rightReused) return;
            rightReused = false;
            if (ShadowPassesSaved > 0) ShadowPassesSaved--;
            FallbackCount++;
            LastFallbackReason = "shadow_handoff_rejected";
        }

        public void EndStereoPair()
        {
            if (eyeScopeActive)
                throw new InvalidOperationException("Cannot end stereo shadow pair while an eye scope is active.");
            pairActive = false;
            InvalidateCapture();
        }

        void EndEyeScope(long generation)
        {
            if (!eyeScopeActive || generation != scopeGeneration)
                return;
            eyeScopeActive = false;
            activeEyeIndex = -1;
            activeEyeAction = ShadowEyeAction.FallbackRenderPerEye;
        }

        void InvalidateCapture()
        {
            leftCaptured = false;
            rightReused = false;
            activeShadowToken = 0;
        }

        ShadowEyeDecision RecordFallback(string reason)
        {
            FallbackCount++;
            LastFallbackReason = reason;
            return new ShadowEyeDecision(ShadowEyeAction.FallbackRenderPerEye, 0, reason);
        }
    }
}
