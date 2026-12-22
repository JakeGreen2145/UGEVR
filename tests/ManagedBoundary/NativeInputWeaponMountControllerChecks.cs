using System;
using Ugevr;
using UnityEngine;

static class NativeInputWeaponMountControllerChecks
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
        // 1. Env opt-in defaults OFF and disabled controller allocates 0 B with zero mutations.
        string priorEnv = Environment.GetEnvironmentVariable(NativeInputWeaponMountController.OptInEnvironmentKey);
        try
        {
            Environment.SetEnvironmentVariable(NativeInputWeaponMountController.OptInEnvironmentKey, null);
            assert(!NativeInputWeaponMountController.IsEnvOptInEnabled(),
                "NativeInputWeaponMountController env opt-in defaults OFF");
        }
        finally
        {
            Environment.SetEnvironmentVariable(NativeInputWeaponMountController.OptInEnvironmentKey, priorEnv);
        }

        var target = new Transform();
        target.position = new Vector3(10f, 20f, 30f);
        target.rotation = new Quaternion(0f, 0f, 0f, 1f);

        var snap = new NativeInputSixDofSnapshot
        {
            TimestampNs = 100UL,
            RightHand = MakePose(1f, 2f, 3f, 0f, 0f, 0f, 1f, 100UL),
            LeftHand = MakePose(-1f, 2f, 3f, 0f, 0f, 0f, 1f, 100UL),
            Valid = true,
        };

        var disabled = new NativeInputWeaponMountController(false, NativeInputWeaponMountConfig.DefaultRightHand());
        assert(!disabled.Enabled, "Disabled weapon mount controller reports Enabled=false");
        long disabledBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            assert(!disabled.Apply(target, ref snap), "Disabled weapon mount controller does not apply");
        }
        long disabledAlloc = GC.GetTotalAllocatedBytes(true) - disabledBefore;
        assert(disabledAlloc == 0L && target.position.x == 10f && target.position.y == 20f && target.position.z == 30f,
            "Disabled weapon mount controller allocates 0 B and never mutates target (got " + disabledAlloc + ")");

        // 2. Active right-hand mount with local aim offset (+90 deg Y hand + local +0.5m Z offset).
        float invSqrt2 = (float)(1.0 / Math.Sqrt(2.0));
        var cfg = NativeInputWeaponMountConfig.DefaultRightHand();
        cfg.LocalPositionOffset = new NativeInputVec3(0f, 0f, 0.5f);
        cfg.LocalRotationOffset = new NativeInputQuat(invSqrt2, 0f, 0f, invSqrt2);

        var controller = new NativeInputWeaponMountController(true, cfg);
        snap.RightHand = MakePose(1f, 2f, 3f, 0f, invSqrt2, 0f, invSqrt2, 200UL);
        assert(controller.Apply(target, ref snap) && controller.IsMutated && controller.HasBoundTarget,
            "Active weapon mount controller records baseline and applies composed pose");
        assert(Math.Abs(target.position.x - 1.5f) < 1e-4f &&
            Math.Abs(target.position.y - 2.0f) < 1e-4f &&
            Math.Abs(target.position.z - 3.0f) < 1e-4f,
            "Active weapon mount controller applies rotated local aim offset to Transform");

        // 3. 1,200 steady-state frames allocate 0 B.
        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1200; i++)
        {
            snap.TimestampNs = (ulong)(300 + i);
            snap.RightHand.Position.X = 1.0f + (i & 7) * 0.01f;
            assert(controller.Apply(target, ref snap), "Steady-state weapon mount Apply succeeds");
        }
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        NativeInputWeaponMountDiagnostics diag;
        controller.ReadDiagnostics(out diag);
        assert(steadyAlloc == 0L && diag.FramesApplied == 1201UL,
            "1200 steady-state weapon mount frames allocate 0 B (got " + steadyAlloc + ")");

        // 4. Tracking loss restores recorded baseline automatically, and tracking recovery re-applies cleanly.
        snap.RightHand.IsTracked = false;
        assert(!controller.Apply(target, ref snap) && !controller.IsMutated &&
            target.position.x == 10f && target.position.y == 20f && target.position.z == 30f,
            "Tracking loss restores original baseline Transform pose");
        controller.ReadDiagnostics(out diag);
        assert(diag.TrackingLossRestores == 1UL, "Tracking loss increments TrackingLossRestores once");

        // Re-apply after tracking recovers.
        snap.RightHand.IsTracked = true;
        snap.RightHand.Position.X = 2.0f;
        assert(controller.Apply(target, ref snap) && controller.IsMutated &&
            Math.Abs(target.position.x - 2.5f) < 1e-4f,
            "Tracking recovery re-applies weapon mount pose cleanly");

        // 5. Invalid pose (NaN / zero-norm quat) skipped fail-closed and restores baseline.
        snap.RightHand.Rotation = new NativeInputQuat(0f, 0f, 0f, 0f);
        assert(!controller.Apply(target, ref snap) && !controller.IsMutated &&
            target.position.x == 10f && target.position.y == 20f && target.position.z == 30f,
            "Zero-norm quaternion pose is rejected fail-closed and restores baseline");
        controller.ReadDiagnostics(out diag);
        assert(diag.InvalidPosesSkipped == 1UL && diag.TrackingLossRestores == 2UL,
            "Invalid pose increments InvalidPosesSkipped and TrackingLossRestores");

        // 6. Rollback when Transform setter throws mid-mutation.
        snap.RightHand.Rotation = new NativeInputQuat(0f, invSqrt2, 0f, invSqrt2);
        bool throwRot = true;
        target.LocalRotationSetter = q =>
        {
            if (throwRot)
            {
                throwRot = false;
                throw new InvalidOperationException("rot_write_failed");
            }
            return q;
        };
        assert(!controller.Apply(target, ref snap) && !controller.IsMutated &&
            target.position.x == 10f && target.position.y == 20f && target.position.z == 30f,
            "Mid-mutation rotation write failure rolls back position to recorded baseline");
        target.LocalRotationSetter = null;

        // 7. Failed Restore() preserves baseline & binding so a retry recovers the original pose.
        assert(controller.Apply(target, ref snap) && controller.IsMutated, "Re-apply before restore-retry test succeeds");
        bool throwOnFirstRestore = true;
        target.LocalRotationSetter = q =>
        {
            if (throwOnFirstRestore)
            {
                throwOnFirstRestore = false;
                throw new InvalidOperationException("transient_restore_error");
            }
            return q;
        };
        assert(!controller.Restore() && controller.IsMutated && controller.HasBoundTarget,
            "Failed Restore() returns false and retains baseline + target binding for retry");
        controller.ReadDiagnostics(out diag);
        assert(diag.RollbackFailures >= 1UL, "Failed Restore() increments RollbackFailures");

        target.LocalRotationSetter = null;
        assert(controller.Restore() && !controller.IsMutated && !controller.HasBoundTarget &&
            target.position.x == 10f && target.position.y == 20f && target.position.z == 30f &&
            target.rotation.w == 1f && target.rotation.x == 0f && target.rotation.y == 0f && target.rotation.z == 0f,
            "Second Restore() retry recovers original baseline position + rotation and clears binding");

        // 8. Dispose() restores baseline and clears retained Transform reference cleanly.
        assert(controller.Apply(target, ref snap) && controller.IsMutated, "Re-apply before Dispose succeeds");
        controller.Dispose();
        assert(!controller.Enabled && !controller.IsMutated && !controller.HasBoundTarget &&
            target.position.x == 10f && target.position.y == 20f && target.position.z == 30f,
            "Dispose restores baseline and clears retained Transform reference");

        // 9. Destroyed Transform is skipped safely without throwing.
        var destroyedTarget = new Transform();
        UnityEngine.Object.Destroy(destroyedTarget);
        using (var c2 = new NativeInputWeaponMountController(true, NativeInputWeaponMountConfig.DefaultLeftHand()))
        {
            assert(!c2.Apply(destroyedTarget, ref snap), "Destroyed Transform is skipped fail-closed");
            c2.ReadDiagnostics(out diag);
            assert(diag.DestroyedTargetSkips == 1UL && !c2.HasBoundTarget,
                "Destroyed Transform increments DestroyedTargetSkips and is not retained");
        }
    }
}
