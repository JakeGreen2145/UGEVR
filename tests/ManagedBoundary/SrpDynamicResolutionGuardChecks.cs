using System;
using UnityEngine;
using static SrpPairFixture;
using Ugevr;

static class SrpDynamicResolutionGuardChecks
{
    enum Exit { BeginEye, EndEye, ShadowFailure, EndPair, Dispose }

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

    sealed class UniversalRenderPipelineAsset { }
    sealed class HDRenderPipelineAsset { }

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
        NoAllocations.OnCurrentThread(check, 2000, i =>
        {
            using (var s = guard.BeginScope(cam))
            {
                if (!s.Active || cam.allowDynamicResolution)
                    throw new InvalidOperationException("Expected allowDynamicResolution suppressed in 0-alloc loop");
            }
            if (!cam.allowDynamicResolution)
                throw new InvalidOperationException("Expected allowDynamicResolution restored in 0-alloc loop");
        });
        check(guard.ReadDiagnostics().SuppressionsApplied == 2000,
            "Exact 2,000 suppressions tracked in diagnostics");

        // 9. SrpCoordinatorRuntimeHost integration: opt-in flag, eye-scope suppress/restore,
        //    stale-lease guard, Dispose restore, fault & double-throw SrpDynamicResolutionRollbackException,
        //    diagnostics, and 0 B steady-state allocations.
        var defaultCfg = new SrpCoordinatorConfig(true, false, false, false);
        check(defaultCfg.Enabled && !defaultCfg.EnableDynamicResolutionGuard,
            "EnableDynamicResolutionGuard defaults to false when UGEVR_SRP_LOCK_DYNAMIC_RES is unset");

        var envOnCfg = new SrpCoordinatorConfig(true, false, false, false, environment: new SrpEnvironment(k => k == SrpCoordinatorConfig.EnvLockDynamicRes ? "1" : null));
        check(envOnCfg.Enabled && envOnCfg.EnableDynamicResolutionGuard,
            "UGEVR_SRP_LOCK_DYNAMIC_RES=1 enables EnableDynamicResolutionGuard");

        var disabledHostCfg = new SrpCoordinatorConfig(false, false, false, false, environment: new SrpEnvironment(k => k == SrpCoordinatorConfig.EnvLockDynamicRes ? "1" : null));
        check(!disabledHostCfg.Enabled && !disabledHostCfg.EnableDynamicResolutionGuard,
            "EnableDynamicResolutionGuard stays false when coordinator is disabled");

        var targets = Bindings();

        // 9a. Disabled-by-default host: DynamicResolutionGuard is null and camera is untouched
        var unityCam = new Camera { enabled = true, allowDynamicResolution = true };
        unityCam.DynResWrites = 0;
        using (var hostOff = SrpCoordinatorRuntimeHost.CreateForTargets(defaultCfg, targets))
        {
            check(hostOff.DynamicResolutionGuard == null && !hostOff.HasActiveDynamicResolutionSuppression,
                "Disabled-by-default host leaves DynamicResolutionGuard null");
            using (var pair = BeginPair(hostOff, 1, unityCam))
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
            using (var pair = BeginPair(hostOn, 1, unityCam))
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
            NoAllocations.OnCurrentThread(check, 1000, f =>
            {
                using (var pair = BeginPair(hostOn, f, unityCam))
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
            }, start: 2);
            check(hostOn.DynamicResolutionScopesApplied == 2002,
                "Exact 2,002 dynamic resolution scopes applied across 1,001 pairs");
        }

        // Use the same camera, failure points and assertions for each exit.
        foreach (Exit exit in Enum.GetValues(typeof(Exit)))
        foreach (bool failRestore in new[] { false, true })
        {
            var camera = new Camera { enabled = true, allowDynamicResolution = true };
            bool shadow = exit == Exit.ShadowFailure;
            bool primary = shadow || exit == Exit.BeginEye;
            int restores = 0;
            camera.AfterDynResWrite = enabled =>
            {
                if (!enabled && exit == Exit.BeginEye) throw new InvalidOperationException("primary disable fault");
            };
            camera.BeforeDynResWrite = enabled =>
            {
                if (!enabled) return;
                ++restores;
                if (failRestore) throw new InvalidOperationException("restore fault");
            };
            var config = shadow ? new SrpCoordinatorConfig(true, false, false, true, true) : envOnCfg;
            using var host = SrpCoordinatorRuntimeHost.CreateForTargets(config, targets);
            var pair = BeginPair(host, 1, camera);
            var eye = host.BeginEye(0, camera, 1, 80f, 4, shadow ? 0xCAFEUL : 0, true, false,
                shadow ? new ThrowingRestoreShadowSink() : null);
            string label = exit + " with restore failure=" + failRestore;
            check(pair.Active && (exit == Exit.BeginEye ? !eye.Active : eye.Active && !camera.allowDynamicResolution),
                "Expected initial suppression on " + label);
            if (exit == Exit.EndPair) pair.Dispose();
            else if (exit == Exit.Dispose) host.Dispose();
            else eye.Dispose();

            long failures = failRestore ? 1 : 0;
            check(restores == 1 && camera.allowDynamicResolution == !failRestore &&
                host.DynamicResolutionRollbackFailures == failures && !host.DynamicResolutionGuard.IsInScope,
                "Restore exactly once on " + label);
            if (exit != Exit.Dispose)
                check(host.Faulted == (primary || failRestore) && host.TryReadDiagnostics(out var snapshot) &&
                    snapshot.DynamicResolutionRollbackFailures == failures, "Report restoration status on " + label);
            var combined = host.LastFaultException as SrpDynamicResolutionRollbackException;
            check((combined != null) == (primary && failRestore), "Combine only simultaneous failures on " + label);
            if (primary)
                check((combined?.PrimaryException ?? host.LastFaultException)?.Message.Contains(
                    shadow ? "shadow sink restore fault" : "primary disable fault") == true, "Keep primary fault on " + label);
            if (failRestore)
                check((combined?.RollbackException ?? host.LastFaultException)?.Message == "restore fault",
                    "Keep restore fault on " + label);
            eye.Dispose();
            pair.Dispose();
            check(restores == 1, "Copied leases cannot retry failed writes on " + label);
        }

        // 10. SRP pipelines (URP & HDRP) always fail SubRect viewport parity closed to pooled CAS/Bilinear
        //     on both D3D11 and D3D12, with 0 B steady-state allocations across 1,000 parity evaluations.
        CheckSrpSubRectParityFailClosed(check, guard, cam);
    }

    static void CheckSrpSubRectParityFailClosed(Action<bool, string> check, SrpDynamicResolutionGuard guard, MockDynResCamera dynResCam)
    {
        var srpCamera = new Camera
        {
            enabled = true,
            rect = new Rect(0f, 0f, 1f, 1f),
            orthographic = false,
            allowMSAA = false,
            targetTexture = null
        };
        var urpAsset = new UniversalRenderPipelineAsset();
        var hdrpAsset = new HDRenderPipelineAsset();

        var urpParity = DynamicEyePostFxProbe.EvaluateSubRectParity(srpCamera, urpAsset, targetAntiAliasing: 1, qualityAntiAliasing: 1, vrsActive: false);
        check(!urpParity.ViewportParityVerified && urpParity.PipelineKind == RenderPipelineKind.Universal,
            "URP camera fails SubRect ViewportParityVerified closed");

        var hdrpParity = DynamicEyePostFxProbe.EvaluateSubRectParity(srpCamera, hdrpAsset, targetAntiAliasing: 1, qualityAntiAliasing: 1, vrsActive: false);
        check(!hdrpParity.ViewportParityVerified && hdrpParity.HasScreenSpacePostFx &&
              hdrpParity.PipelineKind == RenderPipelineKind.HighDefinition,
            "HDRP camera fails SubRect ViewportParityVerified closed");

        // URP on D3D11 with native CAS -> pooled CAS; URP on D3D12 with native CAS -> pooled CAS;
        // URP on D3D12 without native CAS -> Bilinear (cas_native_unavailable).
        var urpD3d11 = new SubRectAdmissionContext { IsOpenVr = true, IsD3D11 = true, NativeCasAvailable = true };
        DynamicEyePostFxProbe.ApplySubRectParity(ref urpD3d11, srpCamera, urpAsset, 1, 1, false);
        var urpD3d11Eval = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Auto, urpD3d11);
        check(urpD3d11Eval.Effective == DynamicResolutionUpscaler.Cas && !urpD3d11Eval.SubRectAdmitted,
            "URP on D3D11 stays on pooled CAS rather than SubRect");

        var urpD3d12 = new SubRectAdmissionContext { IsOpenVr = true, IsD3D12 = true, NativeCasAvailable = true };
        DynamicEyePostFxProbe.ApplySubRectParity(ref urpD3d12, srpCamera, urpAsset, 1, 1, false);
        var urpD3d12Eval = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Auto, urpD3d12);
        check(urpD3d12Eval.Effective == DynamicResolutionUpscaler.Cas && !urpD3d12Eval.SubRectAdmitted,
            "URP on D3D12 with native CAS admits pooled CAS cleanly");

        urpD3d12.NativeCasAvailable = false;
        var urpD3d12NoCas = DynamicResolutionUpscalerConfig.Evaluate(DynamicResolutionUpscaler.Auto, urpD3d12);
        check(urpD3d12NoCas.Effective == DynamicResolutionUpscaler.Bilinear &&
              urpD3d12NoCas.Reason == "cas_native_unavailable",
            "URP on D3D12 without native CAS falls back to Bilinear (cas_native_unavailable)");

        // 0 B steady-state allocations across 1,000 SRP guard + parity evaluation frames.
        dynResCam.allowDynamicResolution = true;
        NoAllocations.OnCurrentThread(check, 1000, i =>
        {
            using (var scope = guard.BeginScope(dynResCam))
            {
                var p = DynamicEyePostFxProbe.EvaluateSubRectParity(srpCamera, (i & 1) == 0 ? (object)urpAsset : hdrpAsset);
                if (!scope.Active || p.ViewportParityVerified)
                    throw new InvalidOperationException("Expected SRP guard active and SubRect parity closed");
            }
        });
    }
}
