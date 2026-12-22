using System;
using Ugevr;

static class SrpDynamicResolutionGuardChecks
{
    sealed class MockDynResCamera
    {
        bool allowDynRes;
        public bool ThrowAfterMutateOnDisable;
        public bool ThrowBeforeMutateOnRestore;
        public int WriteCount;

        public bool allowDynamicResolution
        {
            get => allowDynRes;
            set
            {
                ++WriteCount;
                if (value && ThrowBeforeMutateOnRestore)
                {
                    ThrowBeforeMutateOnRestore = false;
                    throw new InvalidOperationException("Simulated rollback restore fault on allowDynamicResolution");
                }
                allowDynRes = value;
                if (!value && ThrowAfterMutateOnDisable)
                {
                    ThrowAfterMutateOnDisable = false;
                    throw new InvalidOperationException("Simulated mutate-then-throw on allowDynamicResolution");
                }
            }
        }
    }

    sealed class MockUrpAsset
    {
        float scale = 1.0f;
        public int ScaleWriteCount;

        public float renderScale
        {
            get => scale;
            set
            {
                ++ScaleWriteCount;
                scale = value;
            }
        }
    }

    public static void Run(Action<bool, string> check)
    {
        var urpAsset = new MockUrpAsset { renderScale = 1.0f };
        urpAsset.ScaleWriteCount = 0;

        var guard = new SrpDynamicResolutionGuard(
            typeof(MockDynResCamera),
            typeof(MockUrpAsset),
            () => urpAsset);

        check(guard.IsCameraBindingValid && guard.IsRenderScaleBindingValid,
            "SrpDynamicResolutionGuard bound allowDynamicResolution and URP renderScale cleanly");

        // 1. Null camera fails closed without mutating anything
        var nullScope = guard.BeginScope(null);
        check(!nullScope.Active && !guard.IsInScope,
            "Null camera returns inactive scope (fail-closed)");

        // 2. Active suppression & clean restore when allowDynamicResolution == true
        var cam = new MockDynResCamera { allowDynamicResolution = true };
        cam.WriteCount = 0;
        using (var s = guard.BeginScope(cam))
        {
            check(s.Active && s.SuppressedDynamicResolution && !s.HasRenderScaleMismatch &&
                  !cam.allowDynamicResolution && guard.IsInScope,
                "Scope suppresses allowDynamicResolution to false and reports no renderScale mismatch at 1.0");
            var diagIn = guard.ReadDiagnostics();
            check(diagIn.DynamicResolutionSuppressed && !diagIn.RenderScaleMismatchDetected && diagIn.SuppressionsApplied == 1,
                "ReadDiagnostics reports active suppression inside scope");
        }
        check(cam.allowDynamicResolution && !guard.IsInScope && cam.WriteCount == 2,
            "Scope Dispose restores allowDynamicResolution back to true cleanly");

        // 3. Already-disabled camera: no mutation, SuppressedDynamicResolution == false
        var alreadyOffCam = new MockDynResCamera { allowDynamicResolution = false };
        alreadyOffCam.WriteCount = 0;
        using (var s = guard.BeginScope(alreadyOffCam))
        {
            check(s.Active && !s.SuppressedDynamicResolution && alreadyOffCam.WriteCount == 0,
                "Camera with allowDynamicResolution=false is not mutated");
        }
        check(!alreadyOffCam.allowDynamicResolution && alreadyOffCam.WriteCount == 0,
            "Already-disabled camera remains untouched after Dispose");

        // 4. URP renderScale != 1.0 detection is STRICTLY read-only (never mutates shared URP asset!)
        urpAsset.renderScale = 0.75f;
        urpAsset.ScaleWriteCount = 0;
        using (var s = guard.BeginScope(cam))
        {
            check(s.Active && s.HasRenderScaleMismatch && Math.Abs(s.ObservedRenderScale - 0.75f) < 1e-4f,
                "URP renderScale=0.75 detected as mismatch");
            check(urpAsset.ScaleWriteCount == 0 && Math.Abs(urpAsset.renderScale - 0.75f) < 1e-4f,
                "Shared URP asset renderScale is NEVER mutated");
            string line = guard.ReadDiagnostics().FormatDiagnostic();
            check(line.IndexOf("SRP_DYNRES_GUARD", StringComparison.Ordinal) == 0 &&
                  line.IndexOf("scaleMismatch=true", StringComparison.Ordinal) >= 0,
                "FormatDiagnostic emits structured renderScale mismatch telemetry");
        }
        urpAsset.renderScale = 1.0f;

        // 5. Mutate-then-throw rollback: setter mutates allowDynamicResolution=false then throws -> rolled back to true!
        cam.allowDynamicResolution = true;
        cam.ThrowAfterMutateOnDisable = true;
        bool threw = false;
        try
        {
            guard.BeginScope(cam);
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }
        check(threw && cam.allowDynamicResolution && !guard.IsInScope && guard.ReadDiagnostics().RollbacksPerformed == 1,
            "Mutate-then-throw setter rolls back allowDynamicResolution to true and exits scope cleanly");

        // 5b. Regression: suppression mutates & throws AND rollback ALSO throws before restoring ->
        //     both PrimaryException and RollbackException are preserved via SrpDynamicResolutionRollbackException!
        cam.allowDynamicResolution = true;
        cam.ThrowAfterMutateOnDisable = true;
        cam.ThrowBeforeMutateOnRestore = true;
        SrpDynamicResolutionRollbackException capturedRollbackEx = null;
        try
        {
            guard.BeginScope(cam);
        }
        catch (SrpDynamicResolutionRollbackException ex)
        {
            capturedRollbackEx = ex;
        }
        check(capturedRollbackEx != null &&
              capturedRollbackEx.PrimaryException != null &&
              capturedRollbackEx.RollbackException != null &&
              capturedRollbackEx.PrimaryException.Message.IndexOf("mutate-then-throw", StringComparison.Ordinal) >= 0 &&
              capturedRollbackEx.RollbackException.Message.IndexOf("rollback restore fault", StringComparison.Ordinal) >= 0 &&
              !cam.allowDynamicResolution &&
              !guard.IsInScope &&
              guard.ReadDiagnostics().RollbackFailures == 1,
            "Double-throw suppression+rollback preserves both PrimaryException and RollbackException and records RollbackFailures=1");
        cam.allowDynamicResolution = true;

        // 6. Stale copied Scope.Dispose() cannot end a later active scope
        cam.allowDynamicResolution = true;
        var s1 = guard.BeginScope(cam);
        var staleCopy = s1;
        s1.Dispose();
        check(cam.allowDynamicResolution && !guard.IsInScope, "First scope disposed cleanly");

        using (var s2 = guard.BeginScope(cam))
        {
            check(!cam.allowDynamicResolution && guard.IsInScope, "Second scope active");
            staleCopy.Dispose(); // Must be a complete no-op!
            check(!cam.allowDynamicResolution && guard.IsInScope,
                "Stale copied Scope.Dispose() does NOT end later active scope");
        }
        check(cam.allowDynamicResolution && !guard.IsInScope, "Second scope restored cleanly");

        // 7. Game mid-eye mutation relinquishes ownership cleanly
        cam.allowDynamicResolution = true;
        using (var s = guard.BeginScope(cam))
        {
            cam.allowDynamicResolution = true; // Game re-enabled mid-eye
        }
        check(cam.allowDynamicResolution && guard.ReadDiagnostics().GameMutatedCount == 1,
            "Game mid-eye mutation detected and relinquished cleanly");

        // 8. Zero-alloc steady-state verification across 2,000 scopes
        guard.ResetStats();
        cam.allowDynamicResolution = true;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 2000; ++i)
        {
            using (var s = guard.BeginScope(cam))
            {
                if (!s.Active || cam.allowDynamicResolution)
                    throw new InvalidOperationException("Expected allowDynamicResolution suppressed in 0-alloc loop");
            }
            if (!cam.allowDynamicResolution)
                throw new InvalidOperationException("Expected allowDynamicResolution restored in 0-alloc loop");
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        check(after == before,
            "Expected 0 B allocated across 2,000 SrpDynamicResolutionGuard scopes, got " + (after - before));
        check(guard.ReadDiagnostics().SuppressionsApplied == 2000,
            "Exact 2,000 suppressions tracked in diagnostics");
    }
}
