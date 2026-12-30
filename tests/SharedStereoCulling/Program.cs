using System;
using Ugevr;

static class Program
{
    static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("ASSERT FAILED: " + message);
    }

    static Position SamplePointInEyeFrustum(Random rng, RigidPose pose, EyeFrustum f)
    {
        // Uniform-ish sampling across depth [Near, Far] and normalized screen coords [0, 1]
        double uDepth = rng.NextDouble();
        double z = f.Near + (f.Far - f.Near) * (uDepth * uDepth); // Bias toward near plane where IPD parallax is hardest
        double scale = z / f.Near;
        double x = (f.Left + (f.Right - f.Left) * rng.NextDouble()) * scale;
        double y = (f.Bottom + (f.Top - f.Bottom) * rng.NextDouble()) * scale;
        return pose.Position + pose.Rotation.Rotate(new Position(x, y, z));
    }

    static void VerifyContainmentForStereoRig(
        string label,
        RigidPose leftPose,
        EyeFrustum leftFrustum,
        RigidPose rightPose,
        EyeFrustum rightFrustum,
        double maxAllowedOvercullRatio)
    {
        var union = StereoUnionFrustumBuilder.Build(leftPose, leftFrustum, rightPose, rightFrustum);

        Assert(union.ApexRetraction >= 0.0, label + ": ApexRetraction >= 0");
        Assert(union.Frustum.Near > 0 && union.Frustum.Far > union.Frustum.Near, label + ": valid near/far");
        Assert(union.OvercullVolumeRatio >= 1.0 && union.OvercullVolumeRatio <= maxAllowedOvercullRatio,
            $"{label}: OvercullVolumeRatio={union.OvercullVolumeRatio:F4} exceeded {maxAllowedOvercullRatio:F4}");

        var rng = new Random(42);
        const int samplesPerEye = 5000;
        for (int i = 0; i < samplesPerEye; ++i)
        {
            Position pL = SamplePointInEyeFrustum(rng, leftPose, leftFrustum);
            Position pR = SamplePointInEyeFrustum(rng, rightPose, rightFrustum);
            Assert(union.ContainsPoint(pL, 1e-5), $"{label}: Left eye point {i} missed by union frustum!");
            Assert(union.ContainsPoint(pR, 1e-5), $"{label}: Right eye point {i} missed by union frustum!");
        }

        // Verify tightness: points well outside the union frustum MUST be rejected!
        Position behindCamera = union.OriginPose.Position + union.OriginPose.Rotation.Rotate(new Position(0, 0, -5.0));
        Position farLeftOutside = union.OriginPose.Position + union.OriginPose.Rotation.Rotate(new Position(-500.0, 0, 10.0));
        Position beyondFar = union.OriginPose.Position + union.OriginPose.Rotation.Rotate(new Position(0, 0, union.Frustum.Far + 10.0));
        Assert(!union.ContainsPoint(behindCamera), label + ": behind camera rejected");
        Assert(!union.ContainsPoint(farLeftOutside), label + ": far left outside rejected");
        Assert(!union.ContainsPoint(beyondFar), label + ": beyond far rejected");

        // Verify culling matrix consistency with planes (clip-space NDC test for sample points)
        float[] view = new float[16], proj = new float[16], cull = new float[16];
        union.WriteCullingMatrix(cull, view, proj);
        for (int i = 0; i < 200; ++i)
        {
            Position p = (i % 2 == 0)
                ? SamplePointInEyeFrustum(rng, leftPose, leftFrustum)
                : SamplePointInEyeFrustum(rng, rightPose, rightFrustum);
            double cx = cull[0] * p.X + cull[4] * p.Y + cull[8] * p.Z + cull[12];
            double cy = cull[1] * p.X + cull[5] * p.Y + cull[9] * p.Z + cull[13];
            double cz = cull[2] * p.X + cull[6] * p.Y + cull[10] * p.Z + cull[14];
            double cw = cull[3] * p.X + cull[7] * p.Y + cull[11] * p.Z + cull[15];
            Assert(cw > 0, label + ": positive clip W");
            Assert(cx >= -cw - 1e-3 && cx <= cw + 1e-3, label + ": clip X in [-W, W]");
            Assert(cy >= -cw - 1e-3 && cy <= cw + 1e-3, label + ": clip Y in [-W, W]");
            Assert(cz >= -cw - 1e-3 && cz <= cw + 1e-3, label + ": clip Z in [-W, W]");
        }
    }

    static void TestParallelAndCantedStereoRigs()
    {
        // 1. Standard parallel HMD (64mm IPD, asymmetric Quest/Index-like tangents, rotated head pose)
        var headRot = Orientation.Yaw(0.75) * new Orientation(0.15, 0, 0, 1).Normalized();
        var headPos = new Position(12.5, 1.7, -4.2);
        var leftParallel = new RigidPose(headPos + headRot.Rotate(new Position(-0.032, 0, 0)), headRot);
        var rightParallel = new RigidPose(headPos + headRot.Rotate(new Position(+0.032, 0, 0)), headRot);
        var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
        var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);
        VerifyContainmentForStereoRig("Parallel-64mm", leftParallel, leftF, rightParallel, rightF, 1.25);

        // 2. Canted wide-FOV HMD (10 degrees toe-out per eye, 72mm wide IPD, close near plane 0.02m)
        double cantRad = 10.0 * Math.PI / 180.0;
        var leftCanted = new RigidPose(headPos + headRot.Rotate(new Position(-0.036, 0, 0)), headRot * Orientation.Yaw(-cantRad));
        var rightCanted = new RigidPose(headPos + headRot.Rotate(new Position(+0.036, 0, 0)), headRot * Orientation.Yaw(+cantRad));
        var wideLeftF = EyeProjection.FromOpenVrRaw(-1.25, 0.85, -1.0, 1.0, 0.02, 500.0);
        var wideRightF = EyeProjection.FromOpenVrRaw(-0.85, 1.25, -1.0, 1.0, 0.02, 500.0);
        VerifyContainmentForStereoRig("Canted-10deg-72mm", leftCanted, wideLeftF, rightCanted, wideRightF, 3.50);
    }

    static void TestSharedStereoCullSessionLifecycle()
    {
        var leftPose = new RigidPose(new Position(-0.032, 0, 0), Orientation.Identity);
        var rightPose = new RigidPose(new Position(+0.032, 0, 0), Orientation.Identity);
        var f = EyeProjection.FromOpenVrRaw(-1.0, 0.9, -0.95, 0.95, 0.1, 100.0);
        var union = StereoUnionFrustumBuilder.Build(leftPose, f, rightPose, f);

        var session = new SharedStereoCullSession();

        // Happy path (occlusion culling off): Left executes union cull, Right reuses it!
        session.BeginStereoPair(100, -1, false, union);
        var leftDec = session.AcquireForEye(0, 100, -1, false);
        Assert(leftDec.Action == StereoCullAction.ExecuteUnionCull, "Left executes union cull");
        ulong token = session.CommitLeftEyeCull();
        Assert(token != 0, "Committed cull token nonzero");

        var rightDec = session.AcquireForEye(1, 100, -1, false);
        Assert(rightDec.Action == StereoCullAction.ReuseLeftEyeCull && rightDec.CullToken == token,
            "Right eye reuses Left eye's union cull token");
        session.EndStereoPair();
        Assert(session.SharedCullHits == 1 && session.Fallbacks == 0, "1 shared cull hit, 0 fallbacks");

        // Occlusion culling active (without conservative two-eye proof) -> refuse shared cull!
        session.BeginStereoPair(100, -1, true, union);
        var occLeft = session.AcquireForEye(0, 100, -1, true);
        Assert(occLeft.Action == StereoCullAction.FallbackPerEyeCull &&
               occLeft.FallbackReason == SharedStereoCullSession.OcclusionCullingActiveReason,
            "Occlusion culling active triggers OcclusionCullingActive per-eye fallback");
        session.EndStereoPair();

        // Occlusion culling with explicit conservative two-eye proof -> allowed
        session.BeginStereoPair(100, -1, true, union, conservativeTwoEyeOcclusionProven: true);
        Assert(session.AcquireForEye(0, 100, -1, true).Action == StereoCullAction.ExecuteUnionCull, "Proven conservative occlusion allows left union cull");
        ulong occToken = session.CommitLeftEyeCull();
        var occRight = session.AcquireForEye(1, 100, -1, true);
        Assert(occRight.Action == StereoCullAction.ReuseLeftEyeCull && occRight.CullToken == occToken,
            "Proven conservative occlusion allows right reuse");
        session.EndStereoPair();

        // Mid-pair cullingMask mutation -> safe fallback on Right eye
        session.BeginStereoPair(101, 0xFF, false, union);
        Assert(session.AcquireForEye(0, 101, 0xFF, false).Action == StereoCullAction.ExecuteUnionCull, "Left ok");
        session.CommitLeftEyeCull();
        var mutatedRight = session.AcquireForEye(1, 101, 0x0F, false);
        Assert(mutatedRight.Action == StereoCullAction.FallbackPerEyeCull &&
               mutatedRight.FallbackReason == "camera_cull_state_mutated",
            "Mutated cullingMask triggers safe per-eye fallback");
        session.EndStereoPair();

        // Frame discontinuity -> safe fallback
        session.BeginStereoPair(102, -1, false, union);
        session.CommitLeftEyeCull();
        var staleRight = session.AcquireForEye(1, 103, -1, false);
        Assert(staleRight.Action == StereoCullAction.FallbackPerEyeCull &&
               staleRight.FallbackReason == "frame_mismatch",
            "Frame mismatch triggers safe fallback");
    }

    static void TestZeroAllocationHotPath()
    {
        var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
        var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
        var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
        var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);
        var session = new SharedStereoCullSession();
        float[] view = new float[16], proj = new float[16], cull = new float[16];

        // JIT warmup
        for (int i = 0; i < 10; ++i)
        {
            var u = StereoUnionFrustumBuilder.Build(leftPose, leftF, rightPose, rightF);
            u.WriteCullingMatrix(cull, view, proj);
            session.BeginStereoPair(i, -1, false, u);
            session.AcquireForEye(0, i, -1, false);
            session.CommitLeftEyeCull();
            session.AcquireForEye(1, i, -1, false);
            session.EndStereoPair();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 10; i < 1010; ++i)
        {
            var u = StereoUnionFrustumBuilder.Build(leftPose, leftF, rightPose, rightF);
            u.WriteCullingMatrix(cull, view, proj);
            session.BeginStereoPair(i, -1, false, u);
            var l = session.AcquireForEye(0, i, -1, false);
            session.CommitLeftEyeCull();
            var r = session.AcquireForEye(1, i, -1, false);
            if (l.Action != StereoCullAction.ExecuteUnionCull || r.Action != StereoCullAction.ReuseLeftEyeCull)
                throw new InvalidOperationException("Unexpected cull decision");
            session.EndStereoPair();
        }
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert(after == before, "Expected 0 B hot-path allocations across 1,000 stereo pairs, got " + (after - before));
    }

    static void TestAsymmetricProjection()
    {
        var bounds = new EyeFrustum(-.08, .12, -.09, .11, .1, 100);
        foreach (bool flipY in new[] { false, true })
        {
            bounds.ProjectionTerms(flipY, out var xx, out var yy, out var xz,
                out var yz, out var zz, out var wz, out var zw);
            double sign = flipY ? -1 : 1;
            Assert(Math.Abs(xx * bounds.Left / bounds.Near - xz + 1) < 1e-6, "left clip edge");
            Assert(Math.Abs(xx * bounds.Right / bounds.Near - xz - 1) < 1e-6, "right clip edge");
            Assert(Math.Abs(yy * bounds.Top / bounds.Near - yz - sign) < 1e-6, "top clip edge");
            Assert(Math.Abs(yy * bounds.Bottom / bounds.Near - yz + sign) < 1e-6, "bottom clip edge");
            Assert(wz == -1 && Math.Abs(zw / bounds.Near - zz + 1) < 1e-6 &&
                Math.Abs(zw / bounds.Far - zz - 1) < 1e-6, "camera-space depth range");
        }
    }

    static int Main()
    {
        TestAsymmetricProjection();
        TestParallelAndCantedStereoRigs();
        TestSharedStereoCullSessionLifecycle();
        TestZeroAllocationHotPath();
        Console.WriteLine("SharedStereoCulling tests passed (20,000-point containment proof + clip-space + 0 B hot-path allocations).");
        return 0;
    }
}
