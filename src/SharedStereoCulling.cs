using System;

namespace Ugevr
{
    // Inward-facing world-space culling plane matching UnityEngine.Plane convention:
    // A point P is inside the half-space iff Dot(Normal, P) + Distance >= 0.
    public readonly struct CullingPlane
    {
        public readonly double Nx, Ny, Nz, Distance;

        public CullingPlane(double nx, double ny, double nz, double distance)
        {
            Nx = nx;
            Ny = ny;
            Nz = nz;
            Distance = distance;
        }

        public double SignedDistance(Position p)
        {
            return Nx * p.X + Ny * p.Y + Nz * p.Z + Distance;
        }

        public static CullingPlane FromPointAndNormal(Position point, Position normal)
        {
            double len = Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z);
            if (len < 1e-12) throw new ArgumentException("Degenerate culling plane normal.");
            double inv = 1.0 / len;
            double nx = normal.X * inv;
            double ny = normal.Y * inv;
            double nz = normal.Z * inv;
            double d = -(nx * point.X + ny * point.Y + nz * point.Z);
            return new CullingPlane(nx, ny, nz, d);
        }
    }

    // Tight widened perspective frustum enclosing both Left and Right eye frustums
    // (supporting parallel, asymmetric, and canted/toed-in HMDs) for single-pass
    // stereo culling in Unity Built-in/URP/HDRP/Custom SRP.
    public readonly struct StereoUnionFrustum
    {
        public readonly RigidPose OriginPose;
        public readonly EyeFrustum Frustum;
        public readonly double ApexRetraction;
        public readonly double UnionVolume;
        public readonly double SingleEyeAverageVolume;
        public readonly CullingPlane LeftPlane;
        public readonly CullingPlane RightPlane;
        public readonly CullingPlane BottomPlane;
        public readonly CullingPlane TopPlane;
        public readonly CullingPlane NearPlane;
        public readonly CullingPlane FarPlane;

        public double OvercullVolumeRatio => SingleEyeAverageVolume > 0
            ? UnionVolume / SingleEyeAverageVolume
            : 1.0;

        public StereoUnionFrustum(
            RigidPose originPose,
            EyeFrustum frustum,
            double apexRetraction,
            double unionVolume,
            double singleEyeAverageVolume,
            CullingPlane leftPlane,
            CullingPlane rightPlane,
            CullingPlane bottomPlane,
            CullingPlane topPlane,
            CullingPlane nearPlane,
            CullingPlane farPlane)
        {
            OriginPose = originPose;
            Frustum = frustum;
            ApexRetraction = apexRetraction;
            UnionVolume = unionVolume;
            SingleEyeAverageVolume = singleEyeAverageVolume;
            LeftPlane = leftPlane;
            RightPlane = rightPlane;
            BottomPlane = bottomPlane;
            TopPlane = topPlane;
            NearPlane = nearPlane;
            FarPlane = farPlane;
        }

        public CullingPlane GetPlane(int index)
        {
            switch (index)
            {
                case 0: return LeftPlane;
                case 1: return RightPlane;
                case 2: return BottomPlane;
                case 3: return TopPlane;
                case 4: return NearPlane;
                case 5: return FarPlane;
                default: throw new ArgumentOutOfRangeException("index");
            }
        }

        public bool ContainsPoint(Position worldPoint, double epsilon = 1e-6)
        {
            return LeftPlane.SignedDistance(worldPoint) >= -epsilon &&
                   RightPlane.SignedDistance(worldPoint) >= -epsilon &&
                   BottomPlane.SignedDistance(worldPoint) >= -epsilon &&
                   TopPlane.SignedDistance(worldPoint) >= -epsilon &&
                   NearPlane.SignedDistance(worldPoint) >= -epsilon &&
                   FarPlane.SignedDistance(worldPoint) >= -epsilon;
        }

        // Writes the 16 column-major floats of Unity's worldToCameraMatrix (right-handed view space: -Z forward).
        public void WriteViewMatrix(float[] dst16)
        {
            if (dst16 == null || dst16.Length < 16)
                throw new ArgumentException("Destination matrix array must have at least 16 elements.");
            Position r = OriginPose.Rotation.Rotate(new Position(1, 0, 0));
            Position u = OriginPose.Rotation.Rotate(new Position(0, 1, 0));
            Position f = OriginPose.Rotation.Rotate(new Position(0, 0, 1));
            Position p = OriginPose.Position;

            // Unity worldToCameraMatrix rows: [+R, +U, -F]
            dst16[0] = (float)r.X;  dst16[4] = (float)r.Y;  dst16[8]  = (float)r.Z;  dst16[12] = (float)-Dot(r, p);
            dst16[1] = (float)u.X;  dst16[5] = (float)u.Y;  dst16[9]  = (float)u.Z;  dst16[13] = (float)-Dot(u, p);
            dst16[2] = (float)-f.X; dst16[6] = (float)-f.Y; dst16[10] = (float)-f.Z; dst16[14] = (float)Dot(f, p);
            dst16[3] = 0f;          dst16[7] = 0f;          dst16[11] = 0f;          dst16[15] = 1f;
        }

        // Writes the 16 column-major floats matching Unity's Matrix4x4.Frustum(l, r, b, t, near, far).
        public void WriteProjectionMatrix(float[] dst16)
        {
            if (dst16 == null || dst16.Length < 16)
                throw new ArgumentException("Destination matrix array must have at least 16 elements.");
            double l = Frustum.Left, r = Frustum.Right, b = Frustum.Bottom, t = Frustum.Top;
            double n = Frustum.Near, f = Frustum.Far;
            double invW = 1.0 / (r - l);
            double invH = 1.0 / (t - b);
            double invD = 1.0 / (f - n);

            for (int i = 0; i < 16; ++i) dst16[i] = 0f;
            dst16[0]  = (float)(2.0 * n * invW);
            dst16[5]  = (float)(2.0 * n * invH);
            dst16[8]  = (float)((r + l) * invW);
            dst16[9]  = (float)((t + b) * invH);
            dst16[10] = (float)(-(f + n) * invD);
            dst16[11] = -1f;
            dst16[14] = (float)(-2.0 * f * n * invD);
        }

        // Writes the 16 column-major floats of CullingMatrix = Projection * View.
        public void WriteCullingMatrix(float[] dst16, float[] scratchView16, float[] scratchProj16)
        {
            WriteViewMatrix(scratchView16);
            WriteProjectionMatrix(scratchProj16);
            MultiplyColumnMajor(scratchProj16, scratchView16, dst16);
        }

        static double Dot(Position a, Position b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        static void MultiplyColumnMajor(float[] a, float[] b, float[] dst)
        {
            for (int col = 0; col < 4; ++col)
            {
                int c = col * 4;
                float b0 = b[c], b1 = b[c + 1], b2 = b[c + 2], b3 = b[c + 3];
                dst[c]     = a[0] * b0 + a[4] * b1 + a[8]  * b2 + a[12] * b3;
                dst[c + 1] = a[1] * b0 + a[5] * b1 + a[9]  * b2 + a[13] * b3;
                dst[c + 2] = a[2] * b0 + a[6] * b1 + a[10] * b2 + a[14] * b3;
                dst[c + 3] = a[3] * b0 + a[7] * b1 + a[11] * b2 + a[15] * b3;
            }
        }
    }

    public static class StereoUnionFrustumBuilder
    {
        const double GoldenRatioConjugate = 0.6180339887498949;

        // Builds the minimum-volume perspective union frustum enclosing both Left and Right
        // eye frustums with zero false-negative culling. Zero heap allocations when called
        // with pre-allocated scratch buffers (or uses stack/inline locals internally).
        public static StereoUnionFrustum Build(
            RigidPose leftPose,
            EyeFrustum leftFrustum,
            RigidPose rightPose,
            EyeFrustum rightFrustum,
            double safetyMarginRadians = 0.0)
        {
            ValidateFrustum(leftFrustum);
            ValidateFrustum(rightFrustum);
            if (Double.IsNaN(safetyMarginRadians) || Double.IsInfinity(safetyMarginRadians) || safetyMarginRadians < 0)
                throw new ArgumentOutOfRangeException("safetyMarginRadians");

            Position fwdL = leftPose.Rotation.Rotate(new Position(0, 0, 1));
            Position fwdR = rightPose.Rotation.Rotate(new Position(0, 0, 1));
            Position upL = leftPose.Rotation.Rotate(new Position(0, 1, 0));
            Position upR = rightPose.Rotation.Rotate(new Position(0, 1, 0));

            Position fwd = Normalize(fwdL + fwdR);
            Position upAvg = Normalize(upL + upR);
            // Left-handed Unity basis: Right = Cross(Up, Forward), Up = Cross(Forward, Right)
            Position right = Normalize(Cross(upAvg, fwd));
            Position up = Normalize(Cross(fwd, right));
            Orientation unionRot = BasisToOrientation(right, up, fwd);

            Position mid = (leftPose.Position + rightPose.Position) * 0.5;
            Position eyeDelta = rightPose.Position - leftPose.Position;
            double ipd = Length(eyeDelta);

            // Project all 16 eye frustum corners into the cyclopean frame (right, up, fwd) centered at mid.
            unsafe
            {
                double* vx = stackalloc double[16];
                double* vy = stackalloc double[16];
                double* vz = stackalloc double[16];

                WriteCornersInFrame(leftPose, leftFrustum, mid, right, up, fwd, vx, vy, vz, 0);
                WriteCornersInFrame(rightPose, rightFrustum, mid, right, up, fwd, vx, vy, vz, 8);

                double zMin = vz[0];
                double zMax = vz[0];
                for (int i = 1; i < 16; ++i)
                {
                    if (vz[i] < zMin) zMin = vz[i];
                    if (vz[i] > zMax) zMax = vz[i];
                }

                double minRetract = zMin <= 1e-4 ? (1e-4 - zMin) : 0.0;
                double maxRetract = minRetract + Math.Max(ipd * 4.0, 0.25);

                // Golden-section search for optimal apex retraction minimizing union frustum volume.
                double a = minRetract;
                double b = maxRetract;
                double c = b - GoldenRatioConjugate * (b - a);
                double d = a + GoldenRatioConjugate * (b - a);
                double fc = EvaluateVolume(vx, vy, vz, zMin, zMax, c);
                double fd = EvaluateVolume(vx, vy, vz, zMin, zMax, d);

                for (int iter = 0; iter < 20; ++iter)
                {
                    if (fc < fd)
                    {
                        b = d;
                        d = c;
                        fd = fc;
                        c = b - GoldenRatioConjugate * (b - a);
                        fc = EvaluateVolume(vx, vy, vz, zMin, zMax, c);
                    }
                    else
                    {
                        a = c;
                        c = d;
                        fc = fd;
                        d = a + GoldenRatioConjugate * (b - a);
                        fd = EvaluateVolume(vx, vy, vz, zMin, zMax, d);
                    }
                }

                double bestRetract = fc < fd ? c : d;
                ComputeTangents(vx, vy, vz, bestRetract, out double tanL, out double tanR, out double tanB, out double tanT);

                if (safetyMarginRadians > 0.0)
                {
                    tanL = Math.Tan(Math.Atan(tanL) - safetyMarginRadians);
                    tanR = Math.Tan(Math.Atan(tanR) + safetyMarginRadians);
                    tanB = Math.Tan(Math.Atan(tanB) - safetyMarginRadians);
                    tanT = Math.Tan(Math.Atan(tanT) + safetyMarginRadians);
                }

                double unionNear = zMin + bestRetract;
                double unionFar = zMax + bestRetract;
                double l = tanL * unionNear;
                double r = tanR * unionNear;
                double bBound = tanB * unionNear;
                double tBound = tanT * unionNear;

                Position unionOrigin = mid - fwd * bestRetract;
                var originPose = new RigidPose(unionOrigin, unionRot);
                var unionFrustum = new EyeFrustum(l, r, bBound, tBound, unionNear, unionFar);

                // Inward-facing world-space culling planes:
                // Left:   x - tanL * z >= 0  => normal = +R - tanL * F
                // Right:  tanR * z - x >= 0  => normal = -R + tanR * F
                // Bottom: y - tanB * z >= 0  => normal = +U - tanB * F
                // Top:    tanT * z - y >= 0  => normal = -U + tanT * F
                // Near:   z >= unionNear     => normal = +F at unionOrigin + F * unionNear
                // Far:    z <= unionFar      => normal = -F at unionOrigin + F * unionFar
                var leftPlane = CullingPlane.FromPointAndNormal(unionOrigin, right - fwd * tanL);
                var rightPlane = CullingPlane.FromPointAndNormal(unionOrigin, fwd * tanR - right);
                var bottomPlane = CullingPlane.FromPointAndNormal(unionOrigin, up - fwd * tanB);
                var topPlane = CullingPlane.FromPointAndNormal(unionOrigin, fwd * tanT - up);
                var nearPlane = CullingPlane.FromPointAndNormal(unionOrigin + fwd * unionNear, fwd);
                var farPlane = CullingPlane.FromPointAndNormal(unionOrigin + fwd * unionFar, fwd * -1.0);

                double unionVol = FrustumVolume(tanL, tanR, tanB, tanT, unionNear, unionFar);
                double avgSingleVol = 0.5 * (EyeFrustumVolume(leftFrustum) + EyeFrustumVolume(rightFrustum));

                return new StereoUnionFrustum(
                    originPose,
                    unionFrustum,
                    bestRetract,
                    unionVol,
                    avgSingleVol,
                    leftPlane,
                    rightPlane,
                    bottomPlane,
                    topPlane,
                    nearPlane,
                    farPlane);
            }
        }

        static unsafe void WriteCornersInFrame(
            RigidPose pose,
            EyeFrustum f,
            Position frameOrigin,
            Position frameR,
            Position frameU,
            Position frameF,
            double* vx,
            double* vy,
            double* vz,
            int offset)
        {
            double k = f.Far / f.Near;
            double lN = f.Left, rN = f.Right, bN = f.Bottom, tN = f.Top;
            double lF = lN * k, rF = rN * k, bF = bN * k, tF = tN * k;

            WriteCorner(pose, new Position(lN, bN, f.Near), frameOrigin, frameR, frameU, frameF, vx, vy, vz, offset + 0);
            WriteCorner(pose, new Position(rN, bN, f.Near), frameOrigin, frameR, frameU, frameF, vx, vy, vz, offset + 1);
            WriteCorner(pose, new Position(rN, tN, f.Near), frameOrigin, frameR, frameU, frameF, vx, vy, vz, offset + 2);
            WriteCorner(pose, new Position(lN, tN, f.Near), frameOrigin, frameR, frameU, frameF, vx, vy, vz, offset + 3);

            WriteCorner(pose, new Position(lF, bF, f.Far), frameOrigin, frameR, frameU, frameF, vx, vy, vz, offset + 4);
            WriteCorner(pose, new Position(rF, bF, f.Far), frameOrigin, frameR, frameU, frameF, vx, vy, vz, offset + 5);
            WriteCorner(pose, new Position(rF, tF, f.Far), frameOrigin, frameR, frameU, frameF, vx, vy, vz, offset + 6);
            WriteCorner(pose, new Position(lF, tF, f.Far), frameOrigin, frameR, frameU, frameF, vx, vy, vz, offset + 7);
        }

        static unsafe void WriteCorner(
            RigidPose pose,
            Position localCorner,
            Position frameOrigin,
            Position frameR,
            Position frameU,
            Position frameF,
            double* vx,
            double* vy,
            double* vz,
            int idx)
        {
            Position world = pose.Position + pose.Rotation.Rotate(localCorner);
            Position rel = world - frameOrigin;
            vx[idx] = Dot(rel, frameR);
            vy[idx] = Dot(rel, frameU);
            vz[idx] = Dot(rel, frameF);
        }

        static unsafe void ComputeTangents(
            double* vx,
            double* vy,
            double* vz,
            double retract,
            out double tanL,
            out double tanR,
            out double tanB,
            out double tanT)
        {
            double z0 = vz[0] + retract;
            tanL = tanR = vx[0] / z0;
            tanB = tanT = vy[0] / z0;
            for (int i = 1; i < 16; ++i)
            {
                double zi = vz[i] + retract;
                double tx = vx[i] / zi;
                double ty = vy[i] / zi;
                if (tx < tanL) tanL = tx;
                if (tx > tanR) tanR = tx;
                if (ty < tanB) tanB = ty;
                if (ty > tanT) tanT = ty;
            }
        }

        static unsafe double EvaluateVolume(
            double* vx,
            double* vy,
            double* vz,
            double zMin,
            double zMax,
            double retract)
        {
            ComputeTangents(vx, vy, vz, retract, out double tanL, out double tanR, out double tanB, out double tanT);
            return FrustumVolume(tanL, tanR, tanB, tanT, zMin + retract, zMax + retract);
        }

        static double EyeFrustumVolume(EyeFrustum f)
        {
            return FrustumVolume(f.Left / f.Near, f.Right / f.Near, f.Bottom / f.Near, f.Top / f.Near, f.Near, f.Far);
        }

        static double FrustumVolume(double tanL, double tanR, double tanB, double tanT, double near, double far)
        {
            double areaUnit = (tanR - tanL) * (tanT - tanB);
            return (areaUnit / 3.0) * (far * far * far - near * near * near);
        }

        static void ValidateFrustum(EyeFrustum f)
        {
            if (f.Near <= 0 || f.Far <= f.Near || f.Left >= f.Right || f.Bottom >= f.Top)
                throw new ArgumentException("Invalid eye frustum bounds.");
        }

        static double Dot(Position a, Position b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        static double Length(Position v) => Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);

        static Position Cross(Position a, Position b)
        {
            return new Position(
                a.Y * b.Z - a.Z * b.Y,
                a.Z * b.X - a.X * b.Z,
                a.X * b.Y - a.Y * b.X);
        }

        static Position Normalize(Position v)
        {
            double len = Length(v);
            if (len < 1e-12) throw new ArgumentException("Degenerate stereo eye orientation.");
            return v * (1.0 / len);
        }

        // Converts left-handed orthonormal basis columns (right, up, forward) to unit quaternion.
        static Orientation BasisToOrientation(Position r, Position u, Position f)
        {
            double m00 = r.X, m01 = u.X, m02 = f.X;
            double m10 = r.Y, m11 = u.Y, m12 = f.Y;
            double m20 = r.Z, m21 = u.Z, m22 = f.Z;
            double trace = m00 + m11 + m22;
            double x, y, z, w;
            if (trace > 0.0)
            {
                double s = Math.Sqrt(trace + 1.0) * 2.0;
                w = 0.25 * s;
                x = (m21 - m12) / s;
                y = (m02 - m20) / s;
                z = (m10 - m01) / s;
            }
            else if (m00 > m11 && m00 > m22)
            {
                double s = Math.Sqrt(1.0 + m00 - m11 - m22) * 2.0;
                w = (m21 - m12) / s;
                x = 0.25 * s;
                y = (m01 + m10) / s;
                z = (m02 + m20) / s;
            }
            else if (m11 > m22)
            {
                double s = Math.Sqrt(1.0 + m11 - m00 - m22) * 2.0;
                w = (m02 - m20) / s;
                x = (m01 + m10) / s;
                y = 0.25 * s;
                z = (m12 + m21) / s;
            }
            else
            {
                double s = Math.Sqrt(1.0 + m22 - m00 - m11) * 2.0;
                w = (m10 - m01) / s;
                x = (m02 + m20) / s;
                y = (m12 + m21) / s;
                z = 0.25 * s;
            }
            return new Orientation(x, y, z, w).Normalized();
        }
    }

    public enum StereoCullAction
    {
        ExecuteUnionCull = 0,
        ReuseLeftEyeCull = 1,
        FallbackPerEyeCull = 2
    }

    public readonly struct StereoCullDecision
    {
        public readonly StereoCullAction Action;
        public readonly ulong CullToken;
        public readonly string FallbackReason;

        public StereoCullDecision(StereoCullAction action, ulong cullToken, string fallbackReason = null)
        {
            Action = action;
            CullToken = cullToken;
            FallbackReason = fallbackReason;
        }
    }

    // Per-frame state machine coordinating single widened-frustum CPU culling across
    // Left and Right eye renders. Safely falls back to per-eye culling if the camera
    // culling mask, frame index, or occlusion mode mutates mid-pair.
    public sealed class SharedStereoCullSession
    {
        public const string OcclusionCullingActiveReason = "OcclusionCullingActive";

        int activeFrame = -1;
        int activeCullingMask;
        bool activeOcclusion;
        bool activeConservativeOcclusion;
        internal string OcclusionRefusal { get; set; }
        bool pairActive;
        bool leftCullCommitted;
        bool rightConsumed;
        ulong currentToken;
        ulong nextToken = 1;
        StereoUnionFrustum activeUnion;

        public long TotalPairs { get; private set; }
        public long SharedCullHits { get; private set; }
        public long Fallbacks { get; private set; }
        public StereoUnionFrustum ActiveUnion => activeUnion;

        public void BeginStereoPair(
            int frameCount,
            int cullingMask,
            bool useOcclusionCulling,
            StereoUnionFrustum unionFrustum,
            bool conservativeTwoEyeOcclusionProven = false)
        {
            activeFrame = frameCount;
            activeCullingMask = cullingMask;
            OcclusionRefusal = null;
            activeOcclusion = useOcclusionCulling;
            activeConservativeOcclusion = conservativeTwoEyeOcclusionProven;
            activeUnion = unionFrustum;
            pairActive = true;
            leftCullCommitted = false;
            rightConsumed = false;
            currentToken = 0;
            TotalPairs++;
        }

        public StereoCullDecision AcquireForEye(int eyeIndex, int frameCount, int cullingMask, bool useOcclusionCulling)
        {
            if (eyeIndex != 0 && eyeIndex != 1)
                throw new ArgumentOutOfRangeException("eyeIndex");

            if (!pairActive)
            {
                Fallbacks++;
                return new StereoCullDecision(StereoCullAction.FallbackPerEyeCull, 0, OcclusionRefusal ?? "pair_not_started");
            }

            if (frameCount != activeFrame)
            {
                Invalidate();
                Fallbacks++;
                return new StereoCullDecision(StereoCullAction.FallbackPerEyeCull, 0, "frame_mismatch");
            }

            if (cullingMask != activeCullingMask || useOcclusionCulling != activeOcclusion)
            {
                Invalidate();
                Fallbacks++;
                return new StereoCullDecision(StereoCullAction.FallbackPerEyeCull, 0, "camera_cull_state_mutated");
            }

            // A widened union frustum proves geometric frustum containment, but single-viewpoint
            // occlusion culling can still omit objects visible to Left/Right eye parallax around
            // an occluder. Refuse shared-cull reuse unless conservative two-eye visibility is proven.
            if (useOcclusionCulling && !activeConservativeOcclusion)
            {
                Invalidate();
                Fallbacks++;
                return new StereoCullDecision(StereoCullAction.FallbackPerEyeCull, 0, OcclusionRefusal ?? OcclusionCullingActiveReason);
            }

            if (eyeIndex == 0)
            {
                if (leftCullCommitted)
                {
                    Fallbacks++;
                    return new StereoCullDecision(StereoCullAction.FallbackPerEyeCull, 0, "duplicate_left_eye");
                }
                return new StereoCullDecision(StereoCullAction.ExecuteUnionCull, 0);
            }

            // Right eye: reuse Left eye's committed union cull if valid.
            if (!leftCullCommitted || currentToken == 0 || rightConsumed)
            {
                Fallbacks++;
                return new StereoCullDecision(StereoCullAction.FallbackPerEyeCull, 0, "left_cull_unavailable");
            }

            rightConsumed = true;
            SharedCullHits++;
            return new StereoCullDecision(StereoCullAction.ReuseLeftEyeCull, currentToken);
        }

        public ulong CommitLeftEyeCull()
        {
            if (!pairActive || leftCullCommitted)
                throw new InvalidOperationException("Cannot commit left eye cull outside an active un-culled stereo pair.");
            leftCullCommitted = true;
            currentToken = nextToken++;
            return currentToken;
        }

        public void RevertRightEyeReuse()
        {
            if (!rightConsumed) return;
            rightConsumed = false;
            if (SharedCullHits > 0) SharedCullHits--;
            Fallbacks++;
        }

        public void EndStereoPair()
        {
            OcclusionRefusal = null;
            Invalidate();
        }

        public void Invalidate()
        {
            pairActive = false;
            leftCullCommitted = false;
            rightConsumed = false;
            currentToken = 0;
        }
    }
}
