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
