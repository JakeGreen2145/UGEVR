using System;
using Ugevr;

static class NativeInputTwoHandedAimSolverChecks
{
    private static NativeInputHandPose MakePose(
        float px, float py, float pz,
        float qx, float qy, float qz, float qw,
        ulong ts)
    {
        var p = new NativeInputHandPose();
        p.IsTracked = true;
        p.PoseValid = true;
        p.Position = new NativeInputVec3(px, py, pz);
        p.Rotation = new NativeInputQuat(qx, qy, qz, qw);
        p.TimestampNs = ts;
        return p;
    }

    public static void Run(Action<bool, string> assert)
    {
        // 1. Env opt-in defaults OFF and disabled solver allocates 0 B.
        string priorEnv = Environment.GetEnvironmentVariable(NativeInputTwoHandedAimSolver.OptInEnvironmentKey);
        try
        {
            Environment.SetEnvironmentVariable(NativeInputTwoHandedAimSolver.OptInEnvironmentKey, null);
            assert(!NativeInputTwoHandedAimSolver.IsEnvOptInEnabled(),
                "NativeInputTwoHandedAimSolver env opt-in defaults OFF");
        }
        finally
        {
            Environment.SetEnvironmentVariable(NativeInputTwoHandedAimSolver.OptInEnvironmentKey, priorEnv);
        }

        var snap = new NativeInputSixDofSnapshot
        {
            TimestampNs = 100UL,
            RightHand = MakePose(0.2f, 1.0f, 0.2f, 0f, 0f, 0f, 1f, 100UL),
            LeftHand = MakePose(0.2f, 1.0f, 0.7f, 0f, 0f, 0f, 1f, 100UL),
            Valid = true,
        };

        var disabled = new NativeInputTwoHandedAimSolver(false, NativeInputTwoHandedAimConfig.DefaultRightHanded());
        assert(!disabled.Enabled, "Disabled two-handed aim solver reports Enabled=false");
        NativeInputHandPose solved;
        bool isTwoHanded;
        NativeInputTwoHandedAimDiagnostics diag;
        long disabledBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            assert(!disabled.Solve(ref snap, out solved, out isTwoHanded) && !isTwoHanded,
                "Disabled two-handed aim solver returns false");
        }
        long disabledAlloc = GC.GetTotalAllocatedBytes(true) - disabledBefore;
        disabled.ReadDiagnostics(out diag);
        assert(disabledAlloc == 0L && diag.FramesSolved == 0UL,
            "Disabled two-handed aim solver allocates 0 B and solves 0 frames (got " + disabledAlloc + ")");

        // 2. Orthogonal +X aim (support hand +0.5m along +X from dominant hand).
        var solver = new NativeInputTwoHandedAimSolver(true, NativeInputTwoHandedAimConfig.DefaultRightHanded());
        snap.RightHand = MakePose(0.0f, 1.2f, 0.0f, 0f, 0f, 0f, 1f, 200UL);
        snap.LeftHand = MakePose(0.5f, 1.2f, 0.0f, 0f, 0f, 0f, 1f, 200UL);
        assert(solver.Solve(ref snap, out solved, out isTwoHanded) && isTwoHanded && solved.PoseValid,
            "Two-handed aim solve succeeds for +X grip vector");

        var unitZ = new NativeInputVec3(0f, 0f, 1f);
        var unitY = new NativeInputVec3(0f, 1f, 0f);
        var aimFwd = NativeInputQuat.RotateVector(ref solved.Rotation, ref unitZ);
        var aimUp = NativeInputQuat.RotateVector(ref solved.Rotation, ref unitY);
        assert(Math.Abs(aimFwd.X - 1.0f) < 1e-4f && Math.Abs(aimFwd.Y) < 1e-4f && Math.Abs(aimFwd.Z) < 1e-4f &&
            Math.Abs(aimUp.X) < 1e-4f && Math.Abs(aimUp.Y - 1.0f) < 1e-4f && Math.Abs(aimUp.Z) < 1e-4f,
            "Two-handed aim aligns +Z with grip vector and preserves upright +Y");

        // 3. Pitched + rolled aim (dominant hand rolled +90 deg around Z, aiming diagonally up-forward).
        float invSqrt2 = (float)(1.0 / Math.Sqrt(2.0));
        snap.RightHand = MakePose(0.0f, 1.0f, 0.0f, 0f, 0f, invSqrt2, invSqrt2, 300UL); // rolled +90 deg Z -> domUp = (-1,0,0)
        snap.LeftHand = MakePose(0.0f, 1.3f, 0.4f, 0f, 0f, 0f, 1f, 300UL); // delta = (0, 0.3, 0.4), len=0.5 -> fwd=(0, 0.6, 0.8)
        assert(solver.Solve(ref snap, out solved, out isTwoHanded) && isTwoHanded,
            "Pitched + rolled two-handed aim solve succeeds");
        aimFwd = NativeInputQuat.RotateVector(ref solved.Rotation, ref unitZ);
        aimUp = NativeInputQuat.RotateVector(ref solved.Rotation, ref unitY);
        assert(Math.Abs(aimFwd.X) < 1e-4f && Math.Abs(aimFwd.Y - 0.6f) < 1e-4f && Math.Abs(aimFwd.Z - 0.8f) < 1e-4f &&
            Math.Abs(aimUp.X - (-1.0f)) < 1e-4f && Math.Abs(aimUp.Y) < 1e-4f && Math.Abs(aimUp.Z) < 1e-4f,
            "Pitched + rolled aim follows dominant hand roll stability");

        // 4. Collinear straight-up aim (forward parallel to domUp) still produces valid unit quaternion.
        snap.RightHand = MakePose(0.0f, 1.0f, 0.0f, 0f, 0f, 0f, 1f, 400UL);
        snap.LeftHand = MakePose(0.0f, 1.5f, 0.0f, 0f, 0f, 0f, 1f, 400UL);
        assert(solver.Solve(ref snap, out solved, out isTwoHanded) && isTwoHanded,
            "Collinear straight-up aim succeeds via right-axis fallback");
        aimFwd = NativeInputQuat.RotateVector(ref solved.Rotation, ref unitZ);
        assert(Math.Abs(aimFwd.Y - 1.0f) < 1e-4f, "Collinear straight-up aim points +Z straight up");

        // 5. 1,200 steady-state frames allocate 0 B.
        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1200; i++)
        {
            ulong ts = (ulong)(1000 + i);
            snap.TimestampNs = ts;
            snap.RightHand.TimestampNs = ts;
            snap.LeftHand.Position.X = (i & 7) * 0.05f;
            snap.LeftHand.Position.Y = 1.0f + (i & 3) * 0.05f;
            snap.LeftHand.Position.Z = 0.4f;
            snap.LeftHand.TimestampNs = ts;
            assert(solver.Solve(ref snap, out solved, out isTwoHanded) && isTwoHanded && solved.PoseValid,
                "Steady-state two-handed aim solve succeeds");
        }
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L,
            "1200 steady-state two-handed aim frames allocate 0 B (got " + steadyAlloc + ")");

        // 6. Coincident hands (< MinGripDistance) and out-of-range (> MaxGripDistance) fall back cleanly.
        snap.LeftHand.Position = snap.RightHand.Position;
        assert(solver.Solve(ref snap, out solved, out isTwoHanded) && !isTwoHanded && solved.PoseValid,
            "Coincident hands fall back cleanly to single-hand dominant pose");

        snap.LeftHand.Position = new NativeInputVec3(0f, 1.0f, 2.5f);
        assert(solver.Solve(ref snap, out solved, out isTwoHanded) && !isTwoHanded && solved.PoseValid,
            "Out-of-range support hand (> MaxGripDistance) falls back cleanly to single-hand dominant pose");

        // 7. Support-hand tracking loss falls back to single-hand; NaN support position is rejected cleanly.
        snap.LeftHand.Position = new NativeInputVec3(0f, 1.0f, 0.4f);
        snap.LeftHand.IsTracked = false;
        assert(solver.Solve(ref snap, out solved, out isTwoHanded) && !isTwoHanded && solved.PoseValid,
            "Untracked support hand falls back cleanly to single-hand dominant pose");

        snap.LeftHand.IsTracked = true;
        snap.LeftHand.Position.X = float.NaN;
        assert(solver.Solve(ref snap, out solved, out isTwoHanded) && !isTwoHanded && solved.PoseValid,
            "NaN support hand position rejected and falls back cleanly to single-hand dominant pose");

        solver.ReadDiagnostics(out diag);
        assert(diag.TwoHandedFrames == 1203UL && diag.SingleHandFallbacks == 4UL && diag.DegenerateGripRejections == 3UL,
            "Diagnostics accurately count TwoHandedFrames, SingleHandFallbacks, and DegenerateGripRejections");

        // 8. Moving only the support hand changes orientation and marks synthesized velocity invalid
        // (while single-hand fallback preserves valid dominant velocity).
        var velDom = MakePose(0.0f, 1.0f, 0.0f, 0f, 0f, 0f, 1f, 8000UL);
        velDom.VelocityValid = true;
        velDom.LinearVelocity = NativeInputVec3.Zero;
        velDom.AngularVelocity = NativeInputVec3.Zero;
        var velSup = MakePose(0.0f, 1.0f, 0.5f, 0f, 0f, 0f, 1f, 8000UL);
        NativeInputHandPose poseA, poseB;
        bool twoA, twoB;
        assert(solver.SolveHands(ref velDom, ref velSup, out poseA, out twoA) && twoA && !poseA.VelocityValid,
            "Synthesized two-hand pose marks VelocityValid=false even when dominant hand reports VelocityValid=true");
        velSup.Position = new NativeInputVec3(0.5f, 1.0f, 0.0f);
        assert(solver.SolveHands(ref velDom, ref velSup, out poseB, out twoB) && twoB && !poseB.VelocityValid &&
            Math.Abs(poseA.Rotation.Y - poseB.Rotation.Y) > 0.1f,
            "Moving only the support hand rotates the synthesized pose while keeping VelocityValid=false");
        velSup.IsTracked = false;
        assert(solver.SolveHands(ref velDom, ref velSup, out poseB, out twoB) && !twoB && poseB.VelocityValid,
            "Single-hand fallback preserves valid dominant hand velocity");

        // 9. Invalid dominant hand (NaN position or zero-norm quaternion) fails closed.
        snap.RightHand.Position.X = float.PositiveInfinity;
        assert(!solver.Solve(ref snap, out solved, out isTwoHanded) && !solved.PoseValid && !isTwoHanded,
            "Infinite dominant hand position fails closed");
        snap.RightHand.Position.X = 0f;
        snap.RightHand.Rotation = new NativeInputQuat(0f, 0f, 0f, 0f);
        assert(!solver.Solve(ref snap, out solved, out isTwoHanded) && !solved.PoseValid && !isTwoHanded,
            "Zero-norm dominant hand quaternion fails closed");
    }
}
