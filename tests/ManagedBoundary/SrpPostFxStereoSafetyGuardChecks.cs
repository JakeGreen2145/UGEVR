using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Ugevr;

static class SrpPostFxStereoSafetyGuardChecks
{
    class MockVolumeComponent : UnityEngine.Object
    {
        bool isActive = true;
        public bool ThrowAfterMutateOnDisable;
        public bool ThrowBeforeMutateOnRestore;
        public List<string> RestoreLog;
        public string Tag;
        public Action<bool> OnActiveWrite;

        public bool active
        {
            get => isActive;
            set
            {
                if (value && ThrowBeforeMutateOnRestore)
                {
                    ThrowBeforeMutateOnRestore = false;
                    throw new InvalidOperationException("Simulated PostFx rollback restore fault on " + Tag);
                }
                isActive = value;
                if (OnActiveWrite != null)
                    OnActiveWrite(value);
                if (value && RestoreLog != null)
                    RestoreLog.Add(Tag);
                if (!value && ThrowAfterMutateOnDisable)
                {
                    ThrowAfterMutateOnDisable = false;
                    throw new InvalidOperationException("Simulated PostFx primary disable fault on " + Tag);
                }
            }
        }
    }

    sealed class MockMotionBlur : MockVolumeComponent { }
    sealed class MockVignette : MockVolumeComponent { }
    sealed class MockLensDistortion : MockVolumeComponent { }
    sealed class MockBloom : MockVolumeComponent { }
    sealed class MockTonemapping : MockVolumeComponent { }

    public static void Run(Action<bool, string> check)
    {
        // 1. Opt-in config defaults to OFF; UGEVR_SRP_POSTFX_GUARD=1 enables it
        var defaultCfg = SrpPostFxSafetyGuardConfig.Resolve(false, _ => null);
        check(!defaultCfg.Enabled && defaultCfg.Mask == SrpPostFxSafetyMask.DefaultVrComfort,
            "SrpPostFxSafetyGuardConfig defaults to disabled with DefaultVrComfort mask");

        var envOnCfg = SrpPostFxSafetyGuardConfig.Resolve(
            false,
            k => k == SrpPostFxSafetyGuardConfig.EnvEnablePostFxGuard ? "1" : null,
            mask: SrpPostFxSafetyMask.MotionBlur | SrpPostFxSafetyMask.Vignette,
            maxComponents: 2);
        check(envOnCfg.Enabled && envOnCfg.MaxComponents == 2,
            "UGEVR_SRP_POSTFX_GUARD=1 enables SrpPostFxSafetyGuardConfig with selective mask");

        check(SrpPostFxStereoSafetyGuard.CreateForUnity(defaultCfg) == null,
            "CreateForUnity returns null when disabled (zero cost)");

        var blur = new MockMotionBlur { Tag = "MotionBlur", active = true };
        var vig = new MockVignette { Tag = "Vignette", active = true };
        var dist = new MockLensDistortion { Tag = "LensDistortion", active = true };
        var bloom = new MockBloom { Tag = "Bloom", active = true };
        var tone = new MockTonemapping { Tag = "Tonemapping", active = true };
        var components = new object[] { blur, vig, dist, bloom, tone };

        // 2. Disabled guard: 0 B across 1,000 calls and zero mutations
        var disabledGuard = new SrpPostFxStereoSafetyGuard(SrpPostFxSafetyGuardConfig.Disabled);
        long beforeDisabled = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            using (var s = disabledGuard.BeginScope(components, components.Length))
            {
                if (s.Active || !blur.active)
                    throw new InvalidOperationException("Disabled guard must be a no-op");
            }
        }
        long afterDisabled = GC.GetAllocatedBytesForCurrentThread();
        check(afterDisabled == beforeDisabled && disabledGuard.ReadDiagnostics().ScopesApplied == 0,
            "Disabled PostFx safety guard allocates 0 B across 1,000 calls and mutates nothing");

        // 3. Selective mask suppression (MotionBlur | Vignette) and reverse-order restore
        var restoreLog = new List<string>();
        blur.RestoreLog = restoreLog;
        vig.RestoreLog = restoreLog;
        var guard = new SrpPostFxStereoSafetyGuard(envOnCfg);
        using (var s = guard.BeginScope(components, components.Length))
        {
            check(s.Active && s.SuppressedCount == 2 && !s.Overflowed &&
                  !blur.active && !vig.active &&
                  dist.active && bloom.active && tone.active,
                "Selective mask suppresses only MotionBlur & Vignette while leaving LensDistortion/Bloom/Tonemapping active");
        }
        check(!guard.IsInScope && blur.active && vig.active &&
              restoreLog.Count == 2 && restoreLog[0] == "Vignette" && restoreLog[1] == "MotionBlur",
            "Dispose restores suppressed components in exact reverse order (Vignette -> MotionBlur)");
        blur.RestoreLog = null;
        vig.RestoreLog = null;

        // 4. Stale copied StereoPostFxScope.Dispose() cannot end a later active scope
        var s1 = guard.BeginScope(components, components.Length);
        var staleCopy = s1;
        s1.Dispose();
        using (var s2 = guard.BeginScope(components, components.Length))
        {
            staleCopy.Dispose(); // Complete no-op!
            check(guard.IsInScope && !blur.active && !vig.active,
                "Stale copied StereoPostFxScope.Dispose() does NOT end later active scope");
        }
        check(!guard.IsInScope && blur.active && vig.active, "Second scope restored cleanly");

        // 5. Mid-scope destroyed component is skipped safely while surviving component restores
        var transientVig = new MockVignette { Tag = "TransientVignette", active = true };
        var transientArr = new object[] { blur, transientVig };
        using (var s = guard.BeginScope(transientArr, transientArr.Length))
        {
            check(s.Active && !blur.active && !transientVig.active,
                "Mid-scope destroy fixture suppressed both components");
            UnityEngine.Object.Destroy(transientVig);
        }
        check(!guard.IsInScope && blur.active && guard.ReadDiagnostics().DestroyedSkipped == 1,
            "Destroyed component mid-scope is skipped safely while surviving MotionBlur restores cleanly");

        // 6. Overflow refusal: 3 eligible components with MaxComponents=2 fails closed with ZERO mutations!
        var fullMaskGuard = new SrpPostFxStereoSafetyGuard(
            new SrpPostFxSafetyGuardConfig(true, SrpPostFxSafetyMask.DefaultVrComfort, maxComponents: 2));
        using (var s = fullMaskGuard.BeginScope(components, components.Length))
        {
            check(!s.Active && s.Overflowed && s.EligibleCount == 3 && s.SuppressedCount == 0 &&
                  blur.active && vig.active && dist.active &&
                  fullMaskGuard.ReadDiagnostics().OverflowRefusals == 1,
                "Overflow refusal fails closed with ZERO partial mutations and records OverflowRefusals=1");
        }

        // 7. Double-throw rollback preservation: vig mutate-then-throws AND vig restore ALSO throws ->
        //    blur STILL restores cleanly AND SrpPostFxSafetyRollbackException preserves BOTH exceptions!
        vig.ThrowAfterMutateOnDisable = true;
        vig.ThrowBeforeMutateOnRestore = true;
        SrpPostFxSafetyRollbackException rbEx = null;
        try
        {
            guard.BeginScope(components, components.Length);
        }
        catch (SrpPostFxSafetyRollbackException ex)
        {
            rbEx = ex;
        }
        vig.active = true; // Restore fixture state after intentional rollback fault
        check(rbEx != null &&
              rbEx.PrimaryException != null &&
              rbEx.RollbackException != null &&
              rbEx.PrimaryException.Message.IndexOf("primary disable fault", StringComparison.Ordinal) >= 0 &&
              rbEx.RollbackException.Message.IndexOf("rollback restore fault", StringComparison.Ordinal) >= 0 &&
              !guard.IsInScope &&
              blur.active &&
              guard.ReadDiagnostics().RollbackFailures == 1,
            "Double-throw preserves SrpPostFxSafetyRollbackException (primary + rollback) while still restoring MotionBlur");

        // 8. Diagnostics formatting
        string diagLine = guard.ReadDiagnostics().FormatDiagnostic();
        check(diagLine.IndexOf("SRP_POSTFX_SAFETY", StringComparison.Ordinal) == 0 &&
              diagLine.IndexOf("rollbackFailures=1", StringComparison.Ordinal) >= 0,
            "FormatDiagnostic emits structured SRP_POSTFX_SAFETY telemetry");

        // 9. Zero-allocation steady state across 1,000 stereo pairs (2,000 eyes)
        guard.ResetStats();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int p = 0; p < 1000; ++p)
        {
            using (var left = guard.BeginScope(components, components.Length))
            {
                if (!left.Active || blur.active || vig.active)
                    throw new InvalidOperationException("Unexpected left-eye PostFx state in 0-alloc loop");
            }
            using (var right = guard.BeginScope(components, components.Length))
            {
                if (!right.Active || blur.active || vig.active)
                    throw new InvalidOperationException("Unexpected right-eye PostFx state in 0-alloc loop");
            }
        }
        long after = GC.GetAllocatedBytesForCurrentThread();
        check(after == before,
            "Expected 0 B allocated across 1,000 stereo pairs (2,000 eyes) in SrpPostFxStereoSafetyGuard, got " + (after - before));
        var steadyDiag = guard.ReadDiagnostics();
        check(steadyDiag.ScopesApplied == 2000 && steadyDiag.ComponentsSuppressed == 4000 && steadyDiag.TypeCacheMisses == 0 &&
              guard.RetainedComponentRefCount == 0,
            "Exact 2,000 scopes and 4,000 suppressions tracked with 0 type cache misses and 0 retained refs");

        // 10. Regression: throwing IList indexer during preflight scan clears all staged entries
        //     (zero retained Unity component references, zero mutations, and reentrancy guarded).
        var throwingList = new ThrowingSecondReadList(blur, guard);
        bool preflightThrew = false;
        try
        {
            guard.BeginScope(throwingList);
        }
        catch (InvalidOperationException ex)
        {
            preflightThrew = ex.Message.IndexOf("Simulated IList indexer fault", StringComparison.Ordinal) >= 0;
        }
        check(preflightThrew && !guard.IsInScope && blur.active &&
              guard.RetainedComponentRefCount == 0 && !throwingList.ReentrantScopeActive,
            "Throwing IList preflight clears all staged entries (0 retained refs), mutates nothing, and blocks reentry");

        // 11. SrpCoordinatorRuntimeHost integration: strictly opt-in UGEVR_SRP_POSTFX_GUARD=1,
        //     active-eye camera binding, EndEye/EndPair/TripFault/Dispose teardown fault preservation,
        //     diagnostics & FormatLine, and 0 B disabled + steady-state allocations.
        var hostDefaultCfg = SrpCoordinatorConfig.Resolve(true, false, false, false, _ => null);
        check(hostDefaultCfg.Enabled && !hostDefaultCfg.EnablePostFxSafetyGuard,
            "EnablePostFxSafetyGuard defaults to false when UGEVR_SRP_POSTFX_GUARD is unset");

        var hostEnvOnCfg = SrpCoordinatorConfig.Resolve(
            true, false, false, false,
            k => k == SrpCoordinatorConfig.EnvEnablePostFxGuard ? "1" : null);
        check(hostEnvOnCfg.Enabled && hostEnvOnCfg.EnablePostFxSafetyGuard,
            "UGEVR_SRP_POSTFX_GUARD=1 enables EnablePostFxSafetyGuard on SrpCoordinatorConfig");

        var hostDisabledCoordCfg = SrpCoordinatorConfig.Resolve(
            false, false, false, false,
            k => k == SrpCoordinatorConfig.EnvEnablePostFxGuard ? "1" : null);
        check(!hostDisabledCoordCfg.Enabled && !hostDisabledCoordCfg.EnablePostFxSafetyGuard,
            "EnablePostFxSafetyGuard stays false when coordinator is disabled");

        using (var unityHostOff = SrpCoordinatorRuntimeHost.CreateForUnity(hostDefaultCfg))
        {
            check(unityHostOff != null && unityHostOff.PostFxSafetyGuard == null,
                "CreateForUnity leaves PostFxSafetyGuard null when EnablePostFxSafetyGuard=false");
        }
        using (var unityHostOn = SrpCoordinatorRuntimeHost.CreateForUnity(hostEnvOnCfg))
        {
            check(unityHostOn != null && unityHostOn.PostFxSafetyGuard != null,
                "CreateForUnity wires PostFxSafetyGuard when EnablePostFxSafetyGuard=true");
        }

        var targets = new SrpBindingTargets
        {
            GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
            CameraType = typeof(Camera)
        };
        var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
        var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
        var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
        var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);
        var cam = new Camera { enabled = true };
        var otherCam = new Camera { enabled = true };

        // 11a. Disabled-by-default host: 0 B steady-state, PostFxSafetyGuard == null, zero mutations
        using (var hostOff = SrpCoordinatorRuntimeHost.CreateForTargets(hostDefaultCfg, targets))
        {
            using (var p0 = hostOff.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            using (var e0 = hostOff.BeginEye(0, cam, 1, 80f, 4, 0UL, true, false))
            {
                check(!hostOff.TryBeginEyePostFxSafetyScope(cam, components, components.Length) && blur.active,
                    "Disabled-by-default host refuses TryBeginEyePostFxSafetyScope with zero mutations");
            }
            long beforeOff = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 2; f < 202; ++f)
            {
                using (var p = hostOff.BeginPair(f, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                using (var e = hostOff.BeginEye(0, cam, f, 80f, 4, 0UL, true, false))
                {
                    if (hostOff.TryBeginEyePostFxSafetyScope(cam, components, components.Length))
                        throw new InvalidOperationException("Disabled PostFx safety guard must return false");
                }
            }
            long afterOff = GC.GetAllocatedBytesForCurrentThread();
            check(afterOff == beforeOff,
                "Disabled PostFx safety host allocates 0 B across 200 pairs, got " + (afterOff - beforeOff));
        }

        // 11b. Enabled host: refuses inactive eye & mismatched camera, suppresses/restores on EndEye,
        //      diagnostics + FormatLine, and 0 B across 1,000 stereo pairs
        var hostGuard = new SrpPostFxStereoSafetyGuard(envOnCfg);
        using (var hostOn = SrpCoordinatorRuntimeHost.CreateForTargets(
            hostEnvOnCfg, targets, postFxSafetyGuard: hostGuard))
        {
            check(!hostOn.TryBeginEyePostFxSafetyScope(cam, components, components.Length) && blur.active,
                "TryBeginEyePostFxSafetyScope refuses inactive eye with zero mutations");

            using (var pair = hostOn.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            {
                using (var eye0 = hostOn.BeginEye(0, cam, 1, 80f, 4, 0UL, true, false))
                {
                    check(!hostOn.TryBeginEyePostFxSafetyScope(otherCam, components, components.Length) && blur.active,
                        "TryBeginEyePostFxSafetyScope refuses mismatched eyeCamera with zero mutations");

                    check(hostOn.TryBeginEyePostFxSafetyScope(cam, components, components.Length) &&
                          hostOn.HasActivePostFxSafetyScope && !blur.active && !vig.active,
                        "TryBeginEyePostFxSafetyScope suppresses matching components for active eyeCamera");
                }
                check(!hostOn.HasActivePostFxSafetyScope && blur.active && vig.active,
                    "EndEye restores suppressed PostFx components cleanly");
            }

            SrpCoordinatorDiagnostics hDiag;
            check(hostOn.TryReadDiagnostics(out hDiag) &&
                  hDiag.PostFxScopesApplied == 1 &&
                  hDiag.PostFxRollbackFailures == 0,
                "Host diagnostics reports PostFxScopesApplied=1 and PostFxRollbackFailures=0");
            string hLine = SrpCoordinatorDiagnostics.FormatLine(hDiag);
            check(hLine.IndexOf("postFxSafetyScopesApplied=1", StringComparison.Ordinal) >= 0 &&
                  hLine.IndexOf("postFxSafetyRollbackFailures=0", StringComparison.Ordinal) >= 0,
                "FormatLine includes postFxSafetyScopesApplied and postFxSafetyRollbackFailures");

            long beforeHost = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 2; f < 1002; ++f)
            {
                using (var pair = hostOn.BeginPair(f, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var e0 = hostOn.BeginEye(0, cam, f, 80f, 4, 0UL, true, false))
                    {
                        if (!e0.Active || !hostOn.TryBeginEyePostFxSafetyScope(cam, components, components.Length) || blur.active)
                            throw new InvalidOperationException("Unexpected left-eye PostFx safety state");
                    }
                    using (var e1 = hostOn.BeginEye(1, cam, f, 80f, 4, 0UL, true, false))
                    {
                        if (!e1.Active || !hostOn.TryBeginEyePostFxSafetyScope(cam, components, components.Length) || blur.active)
                            throw new InvalidOperationException("Unexpected right-eye PostFx safety state");
                    }
                }
            }
            long afterHost = GC.GetAllocatedBytesForCurrentThread();
            check(afterHost == beforeHost && hostOn.PostFxScopesApplied == 2001,
                "Expected 0 B allocated across 1,000 host stereo pairs with PostFx safety guard, got " + (afterHost - beforeHost));
        }

        // 11c. EndPair() teardown with active PostFx safety scope whose restore throws preserves LastFaultException
        var epGuard = new SrpPostFxStereoSafetyGuard(envOnCfg);
        using (var epHost = SrpCoordinatorRuntimeHost.CreateForTargets(hostEnvOnCfg, targets, postFxSafetyGuard: epGuard))
        {
            var epPair = epHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
            var epEye = epHost.BeginEye(0, cam, 1, 80f, 4, 0UL, true, false);
            check(epPair.Active && epEye.Active && epHost.TryBeginEyePostFxSafetyScope(cam, components, components.Length),
                "EndPair PostFx safety teardown fixture active");
            vig.ThrowBeforeMutateOnRestore = true;
            epPair.Dispose();
            var epRbEx = epHost.LastFaultException as SrpPostFxSafetyRollbackException;
            bool epPreserved = epRbEx != null
                ? (epRbEx.RollbackException != null && epRbEx.RollbackException.Message.IndexOf("rollback restore fault", StringComparison.Ordinal) >= 0)
                : (epHost.LastFaultException != null && epHost.LastFaultException.Message.IndexOf("rollback restore fault", StringComparison.Ordinal) >= 0);
            vig.active = true;
            check(epHost.Faulted && epHost.PostFxRollbackFailures == 1 && epPreserved && blur.active,
                "EndPair teardown PostFx restore fault preserved on LastFaultException and increments PostFxRollbackFailures");
        }

        // 11d. TripFault() teardown wraps BOTH primary fault and PostFx rollback exception via SrpPostFxSafetyRollbackException
        var tfGuard = new SrpPostFxStereoSafetyGuard(envOnCfg);
        var tfShadowSink = new ThrowingRestoreShadowSink();
        var shadowAndPostFxCfg = new SrpCoordinatorConfig(true, false, false, true, enablePostFxSafetyGuard: true);
        using (var tfHost = SrpCoordinatorRuntimeHost.CreateForTargets(shadowAndPostFxCfg, targets, postFxSafetyGuard: tfGuard))
        {
            using (var tfPair = tfHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
            {
                var tfEye = tfHost.BeginEye(0, cam, 1, 80f, 4, 0xCAFEUL, true, false, tfShadowSink);
                check(tfEye.Active && tfHost.TryBeginEyePostFxSafetyScope(cam, components, components.Length),
                    "TripFault PostFx safety teardown fixture active");
                vig.ThrowBeforeMutateOnRestore = true;
                tfEye.Dispose();
                var tfRbEx = tfHost.LastFaultException as SrpPostFxSafetyRollbackException;
                vig.active = true;
                check(tfHost.Faulted &&
                      tfHost.PostFxRollbackFailures == 1 &&
                      tfRbEx != null &&
                      tfRbEx.PrimaryException != null &&
                      tfRbEx.RollbackException != null &&
                      tfRbEx.PrimaryException.Message.IndexOf("shadow sink restore fault", StringComparison.Ordinal) >= 0 &&
                      tfRbEx.RollbackException.Message.IndexOf("rollback restore fault", StringComparison.Ordinal) >= 0 &&
                      blur.active,
                    "TripFault teardown wraps primary fault and PostFx rollback exception via SrpPostFxSafetyRollbackException");
            }
        }

        // 11e. Dispose() teardown with active PostFx safety scope whose restore throws preserves LastFaultException
        var dispGuard = new SrpPostFxStereoSafetyGuard(envOnCfg);
        var dispHost = SrpCoordinatorRuntimeHost.CreateForTargets(hostEnvOnCfg, targets, postFxSafetyGuard: dispGuard);
        var dispPair = dispHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
        var dispEye = dispHost.BeginEye(0, cam, 1, 80f, 4, 0UL, true, false);
        check(dispPair.Active && dispEye.Active && dispHost.TryBeginEyePostFxSafetyScope(cam, components, components.Length),
            "Dispose PostFx safety teardown fixture active");
        vig.ThrowBeforeMutateOnRestore = true;
        dispHost.Dispose();
        vig.active = true;
        check(dispHost.PostFxRollbackFailures == 1 &&
              dispHost.LastFaultException != null &&
              dispHost.LastFaultException.Message.IndexOf("rollback restore fault", StringComparison.Ordinal) >= 0 &&
              blur.active,
            "Dispose teardown PostFx restore fault preserved on LastFaultException and increments PostFxRollbackFailures");

        // 11f. Reentrant Dispose() from a component setter during TryBeginEyePostFxSafetyScope()
        // must immediately dispose the newly created scope (restoring suppressed components) and
        // never publish an active scope after teardown; rollback errors are preserved on LastFaultException.
        var reentrantGuard1 = new SrpPostFxStereoSafetyGuard(envOnCfg);
        var reentrantHost1 = SrpCoordinatorRuntimeHost.CreateForTargets(hostEnvOnCfg, targets, postFxSafetyGuard: reentrantGuard1);
        var rePair1 = reentrantHost1.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
        var reEye1 = reentrantHost1.BeginEye(0, cam, 1, 80f, 4, 0UL, true, false);
        var reBlur1 = new MockMotionBlur { Tag = "reBlur1" };
        var reVig1 = new MockVignette { Tag = "reVig1" };
        bool disposedDuringSetup1 = false;
        reVig1.OnActiveWrite = v =>
        {
            if (!v && !disposedDuringSetup1)
            {
                disposedDuringSetup1 = true;
                reentrantHost1.Dispose();
            }
        };
        var reComps1 = new object[] { reBlur1, reVig1 };
        bool reStarted1 = reentrantHost1.TryBeginEyePostFxSafetyScope(cam, reComps1, reComps1.Length);
        check(!reStarted1 &&
              disposedDuringSetup1 &&
              !reentrantHost1.Active &&
              !reentrantHost1.HasActivePostFxSafetyScope &&
              !reentrantGuard1.IsInScope &&
              reBlur1.active &&
              reVig1.active,
            "Reentrant Dispose() during TryBeginEyePostFxSafetyScope() immediately restores components and leaves no active scope");

        var reentrantGuard2 = new SrpPostFxStereoSafetyGuard(envOnCfg);
        var reentrantHost2 = SrpCoordinatorRuntimeHost.CreateForTargets(hostEnvOnCfg, targets, postFxSafetyGuard: reentrantGuard2);
        var rePair2 = reentrantHost2.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
        var reEye2 = reentrantHost2.BeginEye(0, cam, 1, 80f, 4, 0UL, true, false);
        var reBlur2 = new MockMotionBlur { Tag = "reBlur2" };
        var reVig2 = new MockVignette { Tag = "reVig2" };
        bool disposedDuringSetup2 = false;
        reVig2.OnActiveWrite = v =>
        {
            if (!v && !disposedDuringSetup2)
            {
                disposedDuringSetup2 = true;
                reVig2.ThrowBeforeMutateOnRestore = true;
                reentrantHost2.Dispose();
            }
        };
        var reComps2 = new object[] { reBlur2, reVig2 };
        bool reStarted2 = reentrantHost2.TryBeginEyePostFxSafetyScope(cam, reComps2, reComps2.Length);
        check(!reStarted2 &&
              disposedDuringSetup2 &&
              !reentrantHost2.Active &&
              !reentrantHost2.HasActivePostFxSafetyScope &&
              !reentrantGuard2.IsInScope &&
              reBlur2.active &&
              reentrantHost2.PostFxRollbackFailures == 1 &&
              reentrantHost2.LastFaultException != null &&
              reentrantHost2.LastFaultException.Message.IndexOf("rollback restore fault", StringComparison.Ordinal) >= 0,
            "Reentrant Dispose() during TryBeginEyePostFxSafetyScope() preserves immediate rollback fault on LastFaultException");
    }

    sealed class ThrowingRestoreShadowSink : ISrpShadowCascadeSink
    {
        public void BeginUpdate() { }
        public void SetShadowDistance(float shadowDistance) { }
        public void SetCascadeCount(int cascadeCount) { }
        public void SetCascade(int index, StereoShadowCascade cascade) { }
        public void Restore() => throw new InvalidOperationException("Simulated shadow sink restore fault");
    }

    sealed class ThrowingSecondReadList : IList
    {
        readonly object first;
        readonly SrpPostFxStereoSafetyGuard guard;
        public bool ReentrantScopeActive = true;

        public ThrowingSecondReadList(object first, SrpPostFxStereoSafetyGuard guard)
        {
            this.first = first;
            this.guard = guard;
        }

        public int Count => 2;
        public object this[int index]
        {
            get
            {
                if (index == 0)
                {
                    // Attempt reentrant BeginScope during scan: must return inactive scope!
                    var nested = guard.BeginScope(new[] { first }, 1);
                    ReentrantScopeActive = nested.Active;
                    return first;
                }
                throw new InvalidOperationException("Simulated IList indexer fault on index " + index);
            }
            set => throw new NotSupportedException();
        }

        public bool IsFixedSize => true;
        public bool IsReadOnly => true;
        public bool IsSynchronized => false;
        public object SyncRoot => this;
        public int Add(object value) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public bool Contains(object value) => ReferenceEquals(value, first);
        public void CopyTo(Array array, int index) => throw new NotSupportedException();
        public IEnumerator GetEnumerator() => throw new NotSupportedException();
        public int IndexOf(object value) => ReferenceEquals(value, first) ? 0 : -1;
        public void Insert(int index, object value) => throw new NotSupportedException();
        public void Remove(object value) => throw new NotSupportedException();
        public void RemoveAt(int index) => throw new NotSupportedException();
    }
}
