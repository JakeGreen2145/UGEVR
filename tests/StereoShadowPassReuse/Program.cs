using System;
using Ugevr;

static class Program
{
    static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("ASSERT FAILED: " + message);
    }

    static Position SampleInSlice(Random rng, RigidPose pose, EyeFrustum f, double zStart, double zEnd)
    {
        double z = zStart + (zEnd - zStart) * rng.NextDouble();
        double invNear = 1.0 / f.Near;
        double x = (f.Left + (f.Right - f.Left) * rng.NextDouble()) * invNear * z;
        double y = (f.Bottom + (f.Top - f.Bottom) * rng.NextDouble()) * invNear * z;
        return pose.Position + pose.Rotation.Rotate(new Position(x, y, z));
    }

    static void TestUnionCascadeSphereCoverage()
    {
        var headRot = Orientation.Yaw(-0.4) * new Orientation(0.1, 0, 0, 1).Normalized();
        var headPos = new Position(-5.0, 1.75, 22.0);
        double cantRad = 8.0 * Math.PI / 180.0;
        var leftPose = new RigidPose(headPos + headRot.Rotate(new Position(-0.033, 0, 0)), headRot * Orientation.Yaw(-cantRad));
        var rightPose = new RigidPose(headPos + headRot.Rotate(new Position(+0.033, 0, 0)), headRot * Orientation.Yaw(+cantRad));

        var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 300.0);
        var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 300.0);

        double[] splits = { 0.067, 0.2, 0.467, 1.0 };
        var cascades = new StereoShadowCascade[4];
        int count = StereoShadowCascadePlanner.PlanCascades(leftPose, leftF, rightPose, rightF, 80.0, 4, splits, cascades);
        Assert(count == 4, "Planned all 4 directional cascades");

        var rng = new Random(1337);
        for (int c = 0; c < count; ++c)
        {
            var cascade = cascades[c];
            Assert(cascade.CullingSphere.Radius > 0, $"Cascade {c} positive radius");
            Assert(cascade.RadiusInflationRatio >= 1.0 && cascade.RadiusInflationRatio < 1.35,
                $"Cascade {c} inflation ratio reasonable: {cascade.RadiusInflationRatio:F3}");

            // Prove 100% containment for BOTH Left and Right eye slices (zero shadow-edge popping!)
            for (int s = 0; s < 2000; ++s)
            {
                var pL = SampleInSlice(rng, leftPose, leftF, cascade.SplitNear, cascade.SplitFar);
                var pR = SampleInSlice(rng, rightPose, rightF, cascade.SplitNear, cascade.SplitFar);
                Assert(cascade.CullingSphere.Contains(pL, 1e-5), $"Cascade {c} missed Left eye point {s}");
                Assert(cascade.CullingSphere.Contains(pR, 1e-5), $"Cascade {c} missed Right eye point {s}");
            }
        }
    }

    static void TestShadowPassControllerReuseFallbackAndStaleScope()
    {
        var ctrl = new StereoShadowPassController();
        var baseState = new ShadowStateFingerprint(10, -1, 4, 80f, 0xAABBCCDDUL, true);

        // 1. Happy path: Left renders & captures, Right reuses shadow maps
        ctrl.BeginStereoPair();
        ulong token;
        using (var leftScope = ctrl.BeginEye(0, baseState))
        {
            Assert(leftScope.Decision.Action == ShadowEyeAction.RenderAndCapture, "Left renders shadows");
            token = ctrl.CommitLeftEyeShadowCapture();
            Assert(token != 0, "Captured token nonzero");
        }
        using (var rightScope = ctrl.BeginEye(1, baseState))
        {
            Assert(rightScope.Decision.Action == ShadowEyeAction.ReuseCapturedShadows &&
                   rightScope.Decision.ShadowMapToken == token,
                "Right reuses Left eye shadow maps");
        }
        ctrl.EndStereoPair();
        Assert(ctrl.ShadowPassesSaved == 1 && ctrl.FallbackCount == 0, "1 shadow pass saved");
        Assert(Math.Abs(ctrl.EstimatedShadowGpuSavingsPercent - 50.0) < 1e-6, "50% shadow pass savings");

        // 2. Mid-pair light mutation -> safe fallback on Right eye
        var state2 = new ShadowStateFingerprint(11, -1, 4, 80f, 0x1111UL, true);
        var mutatedLights = new ShadowStateFingerprint(11, -1, 4, 80f, 0x2222UL, true);
        ctrl.BeginStereoPair();
        using (ctrl.BeginEye(0, state2)) { ctrl.CommitLeftEyeShadowCapture(); }
        using (var rightScope = ctrl.BeginEye(1, mutatedLights))
        {
            Assert(rightScope.Decision.Action == ShadowEyeAction.FallbackRenderPerEye &&
                   rightScope.Decision.FallbackReason == "lights_mutated_mid_pair",
                "Light mutation forces safe fallback");
        }
        ctrl.EndStereoPair();

        // 3. Stale copied EyeScope cannot terminate a later eye scope
        ctrl.BeginStereoPair();
        var scope1 = ctrl.BeginEye(0, baseState);
        var staleCopy = scope1;
        ctrl.CommitLeftEyeShadowCapture();
        scope1.Dispose();
        using (var scope2 = ctrl.BeginEye(1, baseState))
        {
            Assert(ctrl.IsEyeScopeActive, "Right eye scope active");
            staleCopy.Dispose();
            Assert(ctrl.IsEyeScopeActive, "Stale EyeScope.Dispose() ignored during later scope");
        }
        ctrl.EndStereoPair();

        // 4. Right-eye fallback scope and unauthorized Left-eye fallback scope CANNOT commit a shadow capture token
        ctrl.BeginStereoPair();
        using (var rightOnly = ctrl.BeginEye(1, baseState))
        {
            Assert(rightOnly.Decision.Action == ShadowEyeAction.FallbackRenderPerEye, "Right-only falls back");
            bool rejected = false;
            try { ctrl.CommitLeftEyeShadowCapture(); }
            catch (InvalidOperationException) { rejected = true; }
            Assert(rejected, "Right-eye scope refused to commit shadow capture token");
        }
        ctrl.EndStereoPair();

        var disabledShadows = new ShadowStateFingerprint(12, -1, 4, 80f, 0xCAFEUL, false);
        ctrl.BeginStereoPair();
        using (var leftDisabled = ctrl.BeginEye(0, disabledShadows))
        {
            Assert(leftDisabled.Decision.Action == ShadowEyeAction.FallbackRenderPerEye, "Disabled shadows fall back");
            bool rejected = false;
            try { ctrl.CommitLeftEyeShadowCapture(); }
            catch (InvalidOperationException) { rejected = true; }
            Assert(rejected, "Fallback Left-eye scope refused to commit shadow capture token");
        }
        ctrl.EndStereoPair();
    }

    static void TestZeroAllocationHotPath()
    {
        var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
        var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
        var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
        var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);
        double[] splits = { 0.067, 0.2, 0.467, 1.0 };
        var cascades = new StereoShadowCascade[4];
        var ctrl = new StereoShadowPassController();

        // Warmup JIT
        for (int i = 0; i < 10; ++i)
        {
            StereoShadowCascadePlanner.PlanCascades(leftPose, leftF, rightPose, rightF, 80.0, 4, splits, cascades);
            var st = new ShadowStateFingerprint(i, -1, 4, 80f, 0xCAFEUL, true);
            ctrl.BeginStereoPair();
            using (ctrl.BeginEye(0, st)) { ctrl.CommitLeftEyeShadowCapture(); }
            using (ctrl.BeginEye(1, st)) { }
            ctrl.EndStereoPair();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 10; i < 1010; ++i)
        {
            int n = StereoShadowCascadePlanner.PlanCascades(leftPose, leftF, rightPose, rightF, 80.0, 4, splits, cascades);
            if (n != 4) throw new InvalidOperationException("Expected 4 cascades");
            var st = new ShadowStateFingerprint(i, -1, 4, 80f, 0xCAFEUL, true);
            ctrl.BeginStereoPair();
            using (var l = ctrl.BeginEye(0, st))
            {
                if (l.Decision.Action != ShadowEyeAction.RenderAndCapture) throw new InvalidOperationException("Unexpected left action");
                ctrl.CommitLeftEyeShadowCapture();
            }
            using (var r = ctrl.BeginEye(1, st))
            {
                if (r.Decision.Action != ShadowEyeAction.ReuseCapturedShadows) throw new InvalidOperationException("Unexpected right action");
            }
            ctrl.EndStereoPair();
        }
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert(after == before, "Expected 0 B hot-path allocations across 1,000 stereo pairs, got " + (after - before));
    }

    static int Main()
    {
        TestUnionCascadeSphereCoverage();
        TestShadowPassControllerReuseFallbackAndStaleScope();
        TestZeroAllocationHotPath();
        Console.WriteLine("StereoShadowPassReuse tests passed (16,000-point union cascade coverage + controller + 0 B hot-path allocations).");
        return 0;
    }
}
