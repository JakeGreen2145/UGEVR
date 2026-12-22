using System;
using UnityEngine;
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

        // 9. SrpCoordinatorRuntimeHost integration: opt-in flag, eye-scope suppress/restore,
        //    stale-lease guard, Dispose restore, fault & double-throw SrpDynamicResolutionRollbackException,
        //    diagnostics, and 0 B steady-state allocations.
        var defaultCfg = SrpCoordinatorConfig.Resolve(true, false, false, false, _ => null);
        check(defaultCfg.Enabled && !defaultCfg.EnableDynamicResolutionGuard,
            "EnableDynamicResolutionGuard defaults to false when UGEVR_SRP_LOCK_DYNAMIC_RES is unset");

        var envOnCfg = SrpCoordinatorConfig.Resolve(
            true, false, false, false,
            k => k == SrpCoordinatorConfig.EnvLockDynamicRes ? "1" : null);
        check(envOnCfg.Enabled && envOnCfg.EnableDynamicResolutionGuard,
            "UGEVR_SRP_LOCK_DYNAMIC_RES=1 enables EnableDynamicResolutionGuard");

        var disabledHostCfg = SrpCoordinatorConfig.Resolve(
            false, false, false, false,
            k => k == SrpCoordinatorConfig.EnvLockDynamicRes ? "1" : null);
        check(!disabledHostCfg.Enabled && !disabledHostCfg.EnableDynamicResolutionGuard,
            "EnableDynamicResolutionGuard stays false when coordinator is disabled");

        var targets = new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
            CameraType = typeof(Camera)
        };
        var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
        var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
        var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
        var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);

        // 9a. Disabled-by-default host: DynamicResolutionGuard is null and camera is untouched
        var unityCam = new Camera { enabled = true, allowDynamicResolution = true };
        unityCam.DynResWrites = 0;
        using (var hostOff = SrpCoordinatorRuntimeHost.CreateForTargets(defaultCfg, targets))
        {
            check(hostOff.DynamicResolutionGuard == null && !hostOff.HasActiveDynamicResolutionSuppression,
                "Disabled-by-default host leaves DynamicResolutionGuard null");
            using (var pair = hostOff.BeginPair(1, unityCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            using (var eye = hostOff.BeginEye(0, unityCam, 1, 80f, 4, 0UL, true, false))
            {
                check(pair.Active && eye.Active && unityCam.allowDynamicResolution && unityCam.DynResWrites == 0,
                    "Disabled-by-default host never mutates allowDynamicResolution");
            }
            check(hostOff.DynamicResolutionScopesApplied == 0 && hostOff.DynamicResolutionRollbackFailures == 0,
                "Disabled-by-default host keeps dynRes counters at 0");
        }

        // 9b. Enabled host via CreateForUnity & CreateForTargets: per-eye suppression, restore, diagnostics, stale lease
        using (var unityHost = SrpCoordinatorRuntimeHost.CreateForUnity(envOnCfg))
        {
            check(unityHost != null && unityHost.DynamicResolutionGuard != null &&
                  unityHost.DynamicResolutionGuard.IsCameraBindingValid,
                "CreateForUnity wires SrpDynamicResolutionGuard when EnableDynamicResolutionGuard=true");
        }
        using (var unityHostOff = SrpCoordinatorRuntimeHost.CreateForUnity(defaultCfg))
        {
            check(unityHostOff != null && unityHostOff.DynamicResolutionGuard == null,
                "CreateForUnity leaves DynamicResolutionGuard null when EnableDynamicResolutionGuard=false");
        }

        unityCam.allowDynamicResolution = true;
        unityCam.DynResWrites = 0;
        using (var hostOn = SrpCoordinatorRuntimeHost.CreateForTargets(envOnCfg, targets))
        {
            check(hostOn.DynamicResolutionGuard != null, "CreateForTargets wires SrpDynamicResolutionGuard when enabled");
            using (var pair = hostOn.BeginPair(1, unityCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            {
                var leftEye = hostOn.BeginEye(0, unityCam, 1, 80f, 4, 0UL, true, false);
                var staleEyeCopy = leftEye;
                check(leftEye.Active && !unityCam.allowDynamicResolution && hostOn.HasActiveDynamicResolutionSuppression,
                    "Host BeginEye(0) suppresses allowDynamicResolution");
                leftEye.Dispose();
                check(unityCam.allowDynamicResolution && !hostOn.HasActiveDynamicResolutionSuppression,
                    "Host EyeLease(0).Dispose restores allowDynamicResolution");

                using (var rightEye = hostOn.BeginEye(1, unityCam, 1, 80f, 4, 0UL, true, false))
                {
                    check(rightEye.Active && !unityCam.allowDynamicResolution && hostOn.HasActiveDynamicResolutionSuppression,
                        "Host BeginEye(1) suppresses allowDynamicResolution");
                    staleEyeCopy.Dispose(); // Must be a complete no-op!
                    check(!unityCam.allowDynamicResolution && hostOn.HasActiveDynamicResolutionSuppression,
                        "Stale copied EyeLease.Dispose does not prematurely restore dynamic resolution");
                }
                check(unityCam.allowDynamicResolution, "Host EyeLease(1).Dispose restores allowDynamicResolution");
            }

            SrpCoordinatorDiagnostics diag;
            check(hostOn.TryReadDiagnostics(out diag) &&
                  diag.DynamicResolutionScopesApplied == 2 &&
                  diag.DynamicResolutionRollbackFailures == 0,
                "Host diagnostics reports DynamicResolutionScopesApplied=2 and DynamicResolutionRollbackFailures=0");
            string line = SrpCoordinatorDiagnostics.FormatLine(diag);
            check(line.IndexOf("dynResScopesApplied=2", StringComparison.Ordinal) >= 0 &&
                  line.IndexOf("dynResRollbackFailures=0", StringComparison.Ordinal) >= 0,
                "FormatLine includes dynResScopesApplied=2 and dynResRollbackFailures=0");

            // 9c. Zero-alloc steady state across 1,000 stereo pairs (2,000 eye scopes)
            long beforeHost = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 2; f < 1002; ++f)
            {
                using (var pair = hostOn.BeginPair(f, unityCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var e0 = hostOn.BeginEye(0, unityCam, f, 80f, 4, 0UL, true, false))
                    {
                        if (!e0.Active || unityCam.allowDynamicResolution)
                            throw new InvalidOperationException("Expected allowDynamicResolution=false in left eye");
                    }
                    if (!unityCam.allowDynamicResolution)
                        throw new InvalidOperationException("Expected allowDynamicResolution=true after left eye");
                    using (var e1 = hostOn.BeginEye(1, unityCam, f, 80f, 4, 0UL, true, false))
                    {
                        if (!e1.Active || unityCam.allowDynamicResolution)
                            throw new InvalidOperationException("Expected allowDynamicResolution=false in right eye");
                    }
                    if (!unityCam.allowDynamicResolution)
                        throw new InvalidOperationException("Expected allowDynamicResolution=true after right eye");
                }
            }
            long afterHost = GC.GetAllocatedBytesForCurrentThread();
            check(afterHost == beforeHost,
                "Expected 0 B allocated across 1,000 host stereo pairs with dynamic resolution guard, got " + (afterHost - beforeHost));
            check(hostOn.DynamicResolutionScopesApplied == 2002,
                "Exact 2,002 dynamic resolution scopes applied across 1,001 pairs");
        }

        // 9d. Host Dispose() mid-eye restores allowDynamicResolution cleanly
        unityCam.allowDynamicResolution = true;
        var midEyeHost = SrpCoordinatorRuntimeHost.CreateForTargets(envOnCfg, targets);
        var midPair = midEyeHost.BeginPair(1, unityCam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
        var midEye = midEyeHost.BeginEye(0, unityCam, 1, 80f, 4, 0UL, true, false);
        check(midPair.Active && midEye.Active && !unityCam.allowDynamicResolution,
            "Mid-eye suppression active before host Dispose");
        midEyeHost.Dispose();
        check(unityCam.allowDynamicResolution,
            "Host Dispose() mid-eye restores allowDynamicResolution cleanly");

        // 9e. Mutate-then-throw rollback in host BeginEye restores allowDynamicResolution and faults cleanly
        var faultCam = new Camera { enabled = true, allowDynamicResolution = true };
        bool throwOnDisable = true;
        faultCam.AfterDynResWrite = v =>
        {
            if (!v && throwOnDisable)
            {
                throwOnDisable = false;
                throw new InvalidOperationException("Simulated host mutate-then-throw");
            }
        };
        using (var faultHost = SrpCoordinatorRuntimeHost.CreateForTargets(envOnCfg, targets))
        {
            using (var pair = faultHost.BeginPair(1, faultCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            {
                var failedEye = faultHost.BeginEye(0, faultCam, 1, 80f, 4, 0UL, true, false);
                check(!failedEye.Active && faultHost.Faulted && faultCam.allowDynamicResolution &&
                      faultHost.DynamicResolutionRollbackFailures == 0,
                    "Host BeginEye mutate-then-throw rolls back allowDynamicResolution=true and faults cleanly");
            }
        }

        // 9f. Double-throw (mutate-then-throw + rollback throws) preserves SrpDynamicResolutionRollbackException
        //     and records DynamicResolutionRollbackFailures=1 in host and diagnostics
        var dblCam = new Camera { enabled = true, allowDynamicResolution = true };
        bool dblThrowDisable = true;
        bool dblThrowRestore = true;
        dblCam.BeforeDynResWrite = v =>
        {
            if (v && dblThrowRestore)
            {
                dblThrowRestore = false;
                throw new InvalidOperationException("Simulated host rollback restore fault");
            }
        };
        dblCam.AfterDynResWrite = v =>
        {
            if (!v && dblThrowDisable)
            {
                dblThrowDisable = false;
                throw new InvalidOperationException("Simulated host primary disable fault");
            }
        };
        using (var dblHost = SrpCoordinatorRuntimeHost.CreateForTargets(envOnCfg, targets))
        {
            using (var pair = dblHost.BeginPair(1, dblCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            {
                var failedEye = dblHost.BeginEye(0, dblCam, 1, 80f, 4, 0UL, true, false);
                var rbEx = dblHost.LastFaultException as SrpDynamicResolutionRollbackException;
                SrpCoordinatorDiagnostics dblDiag;
                check(!failedEye.Active && dblHost.Faulted &&
                      rbEx != null &&
                      rbEx.PrimaryException != null &&
                      rbEx.RollbackException != null &&
                      rbEx.PrimaryException.Message.IndexOf("primary disable fault", StringComparison.Ordinal) >= 0 &&
                      rbEx.RollbackException.Message.IndexOf("rollback restore fault", StringComparison.Ordinal) >= 0 &&
                      dblHost.DynamicResolutionRollbackFailures == 1 &&
                      dblHost.TryReadDiagnostics(out dblDiag) &&
                      dblDiag.DynamicResolutionRollbackFailures == 1,
                    "Host double-throw preserves SrpDynamicResolutionRollbackException (primary + rollback) and records DynamicResolutionRollbackFailures=1");
            }
        }

        // 9g. Regression: restore failure during EndPair() teardown with an active eye preserves
        //     the rollback exception on LastFaultException (wrapped with any EndPair primary error).
        var endPairCam = new Camera { enabled = true, allowDynamicResolution = true };
        bool throwEndPairRestore = false;
        endPairCam.BeforeDynResWrite = v =>
        {
            if (v && throwEndPairRestore)
            {
                throwEndPairRestore = false;
                throw new InvalidOperationException("Simulated EndPair restore fault");
            }
        };
        using (var epHost = SrpCoordinatorRuntimeHost.CreateForTargets(envOnCfg, targets))
        {
            var epPair = epHost.BeginPair(1, endPairCam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
            var epEye = epHost.BeginEye(0, endPairCam, 1, 80f, 4, 0UL, true, false);
            check(epPair.Active && epEye.Active && !endPairCam.allowDynamicResolution,
                "EndPair teardown fixture: eye active and allowDynamicResolution suppressed");
            throwEndPairRestore = true;
            epPair.Dispose(); // Disposes pair while eye is still active -> EndPair teardown releases dynRes scope
            var epRbEx = epHost.LastFaultException as SrpDynamicResolutionRollbackException;
            bool preserved = epRbEx != null
                ? (epRbEx.RollbackException != null &&
                   epRbEx.RollbackException.Message.IndexOf("EndPair restore fault", StringComparison.Ordinal) >= 0)
                : (epHost.LastFaultException != null &&
                   epHost.LastFaultException.Message.IndexOf("EndPair restore fault", StringComparison.Ordinal) >= 0);
            check(epHost.Faulted && epHost.DynamicResolutionRollbackFailures == 1 && preserved,
                "EndPair teardown restore failure is preserved on LastFaultException and increments DynamicResolutionRollbackFailures");
        }

        // 9h. Regression: TripFault() while an eye is active AND restore setter throws during TripFault()
        //     wraps BOTH primary fault and rollback exception via SrpDynamicResolutionRollbackException.
        var tfCam = new Camera { enabled = true, allowDynamicResolution = true };
        bool throwTripFaultRestore = false;
        tfCam.BeforeDynResWrite = v =>
        {
            if (v && throwTripFaultRestore)
            {
                throwTripFaultRestore = false;
                throw new InvalidOperationException("Simulated TripFault restore fault");
            }
        };
        var throwingShadowSink = new ThrowingRestoreShadowSink();
        var shadowAndDynResCfg = new SrpCoordinatorConfig(true, false, false, true, true);
        using (var tfHost = SrpCoordinatorRuntimeHost.CreateForTargets(shadowAndDynResCfg, targets))
        {
            using (var tfPair = tfHost.BeginPair(1, tfCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            {
                var tfEye = tfHost.BeginEye(0, tfCam, 1, 80f, 4, 0xCAFEUL, true, false, throwingShadowSink);
                check(tfEye.Active && !tfCam.allowDynamicResolution,
                    "TripFault teardown fixture: eye active with throwing shadow sink and dynRes suppressed");
                throwTripFaultRestore = true;
                // EndEye calls scope.Dispose() -> throwingShadowSink.Restore() throws primary fault ->
                // TripFault() runs TryReleaseActiveDynamicResolutionScope() which ALSO throws ->
                // LastFaultException must wrap BOTH via SrpDynamicResolutionRollbackException!
                tfEye.Dispose();
                var tfRbEx = tfHost.LastFaultException as SrpDynamicResolutionRollbackException;
                check(tfHost.Faulted &&
                      tfHost.DynamicResolutionRollbackFailures == 1 &&
                      tfRbEx != null &&
                      tfRbEx.PrimaryException != null &&
                      tfRbEx.RollbackException != null &&
                      tfRbEx.PrimaryException.Message.IndexOf("shadow sink restore fault", StringComparison.Ordinal) >= 0 &&
                      tfRbEx.RollbackException.Message.IndexOf("TripFault restore fault", StringComparison.Ordinal) >= 0,
                    "TripFault teardown wraps both primary fault and dynRes restore exception via SrpDynamicResolutionRollbackException");
            }
        }

        // 9i. Regression: Dispose() with an active eye whose restore setter throws preserves LastFaultException
        var dispCam = new Camera { enabled = true, allowDynamicResolution = true };
        bool throwDisposeRestore = false;
        dispCam.BeforeDynResWrite = v =>
        {
            if (v && throwDisposeRestore)
            {
                throwDisposeRestore = false;
                throw new InvalidOperationException("Simulated Dispose restore fault");
            }
        };
        var dispHost = SrpCoordinatorRuntimeHost.CreateForTargets(envOnCfg, targets);
        var dispPair = dispHost.BeginPair(1, dispCam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
        var dispEye = dispHost.BeginEye(0, dispCam, 1, 80f, 4, 0UL, true, false);
        check(dispPair.Active && dispEye.Active && !dispCam.allowDynamicResolution,
            "Dispose teardown fixture: eye active and allowDynamicResolution suppressed");
        throwDisposeRestore = true;
        dispHost.Dispose();
        check(dispHost.DynamicResolutionRollbackFailures == 1 &&
              dispHost.LastFaultException != null &&
              dispHost.LastFaultException.Message.IndexOf("Dispose restore fault", StringComparison.Ordinal) >= 0,
            "Dispose teardown restore failure is preserved on LastFaultException and increments DynamicResolutionRollbackFailures");
    }

    sealed class ThrowingRestoreShadowSink : ISrpShadowCascadeSink
    {
        public void BeginUpdate() { }
        public void SetShadowDistance(float shadowDistance) { }
        public void SetCascadeCount(int cascadeCount) { }
        public void SetCascade(int index, StereoShadowCascade cascade) { }
        public void Restore() => throw new InvalidOperationException("Simulated shadow sink restore fault");
    }
}
