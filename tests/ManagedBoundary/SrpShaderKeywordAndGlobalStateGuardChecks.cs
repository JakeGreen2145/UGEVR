using System;
using System.Collections.Generic;
using Ugevr;

static class SrpShaderKeywordAndGlobalStateGuardChecks
{
    sealed class MockShaderGlobalStateBridge : ISrpShaderGlobalStateBridge
    {
        readonly Dictionary<string, int> nameToId = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly float[] floats = new float[64];
        readonly int[] ints = new int[64];
        readonly Dictionary<string, bool> keywords = new Dictionary<string, bool>(StringComparer.Ordinal);
        int nextId = 1;

        public bool Valid = true;
        public List<string> WriteLog;
        public int ThrowOnFloatSetId = -1;
        public bool ThrowFloatAfterMutate;
        public int ThrowOnIntSetId = -1;
        public string ThrowOnKeywordSet;
        public bool ThrowKeywordOnRestoreOnly;
        public Action<int, float> OnFloatSet;
        public int TotalCalls;

        public bool IsValid => Valid;

        public int PropertyToId(string propertyName)
        {
            int id;
            if (!nameToId.TryGetValue(propertyName, out id))
            {
                id = nextId++;
                nameToId[propertyName] = id;
            }
            return id;
        }

        public float GetGlobalFloat(int propertyId)
        {
            ++TotalCalls;
            return floats[propertyId];
        }

        public void SetGlobalFloat(int propertyId, float value)
        {
            ++TotalCalls;
            if (WriteLog != null) WriteLog.Add("F:" + propertyId + "=" + value);
            if (OnFloatSet != null) OnFloatSet(propertyId, value);
            if (propertyId == ThrowOnFloatSetId)
            {
                ThrowOnFloatSetId = -1;
                if (ThrowFloatAfterMutate)
                    floats[propertyId] = value;
                throw new InvalidOperationException("Simulated float global setter fault on id " + propertyId);
            }
            floats[propertyId] = value;
        }

        public int GetGlobalInt(int propertyId)
        {
            ++TotalCalls;
            return ints[propertyId];
        }

        public void SetGlobalInt(int propertyId, int value)
        {
            ++TotalCalls;
            if (WriteLog != null) WriteLog.Add("I:" + propertyId + "=" + value);
            if (propertyId == ThrowOnIntSetId)
            {
                ThrowOnIntSetId = -1;
                throw new InvalidOperationException("Simulated int global setter fault on id " + propertyId);
            }
            ints[propertyId] = value;
        }

        public bool IsKeywordEnabled(string keyword)
        {
            ++TotalCalls;
            bool v;
            return keywords.TryGetValue(keyword, out v) && v;
        }

        public void EnableKeyword(string keyword)
        {
            ++TotalCalls;
            if (WriteLog != null) WriteLog.Add("K:" + keyword + "=1");
            if (keyword == ThrowOnKeywordSet && !ThrowKeywordOnRestoreOnly)
            {
                ThrowOnKeywordSet = null;
                throw new InvalidOperationException("Simulated keyword enable fault on " + keyword);
            }
            keywords[keyword] = true;
        }

        public void DisableKeyword(string keyword)
        {
            ++TotalCalls;
            if (WriteLog != null) WriteLog.Add("K:" + keyword + "=0");
            if (keyword == ThrowOnKeywordSet)
            {
                ThrowOnKeywordSet = null;
                throw new InvalidOperationException("Simulated keyword disable fault on " + keyword);
            }
            keywords[keyword] = false;
        }
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Opt-in config defaults to OFF; UGEVR_SRP_SHADER_STATE_GUARD=1 enables it
        var defaultCfg = SrpShaderStateGuardConfig.Resolve(false, getEnv: _ => null);
        check(!defaultCfg.Enabled && defaultCfg.MaxEntries == SrpShaderStateGuardConfig.DefaultMaxEntries,
            "SrpShaderStateGuardConfig defaults to disabled with DefaultMaxEntries");

        var envOnCfg = SrpShaderStateGuardConfig.Resolve(
            false,
            maxEntries: 8,
            getEnv: k => k == SrpShaderStateGuardConfig.EnvEnableShaderStateGuard ? "1" : null);
        check(envOnCfg.Enabled && envOnCfg.MaxEntries == 8,
            "UGEVR_SRP_SHADER_STATE_GUARD=1 enables SrpShaderStateGuardConfig");

        var bridge = new MockShaderGlobalStateBridge();
        check(SrpShaderKeywordAndGlobalStateGuard.CreateForUnity(defaultCfg, bridge) == null,
            "CreateForUnity returns null when SrpShaderStateGuardConfig is disabled");

        var unityWithMock = SrpShaderKeywordAndGlobalStateGuard.CreateForUnity(envOnCfg, bridge);
        check(unityWithMock != null && unityWithMock.IsReady,
            "CreateForUnity returns ready guard when enabled with valid bridge");

        // 2. Disabled guard allocates 0 B and never invokes bridge
        var disabledGuard = new SrpShaderKeywordAndGlobalStateGuard(SrpShaderStateGuardConfig.Disabled, bridge);
        int callsBefore = bridge.TotalCalls;
        long beforeDis = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            using (var s = disabledGuard.BeginEye(0))
            {
                if (s.Active) throw new InvalidOperationException("Disabled shader state guard must return inactive scope");
            }
        }
        long afterDis = GC.GetAllocatedBytesForCurrentThread();
        check(afterDis == beforeDis && bridge.TotalCalls == callsBefore,
            "Disabled SrpShaderKeywordAndGlobalStateGuard allocates 0 B and makes 0 bridge calls across 1,000 eyes, got " + (afterDis - beforeDis));

        // 3. Per-eye save & reverse-order restore across unity_StereoEyeIndex + float + int + keyword
        int eyeId = bridge.PropertyToId(SrpShaderKeywordAndGlobalStateGuard.StereoEyeIndexPropertyName);
        int biasId = bridge.PropertyToId("_UgevrStereoBias");
        int passId = bridge.PropertyToId("_UgevrEyePass");
        const string stereoKw = "UNITY_SINGLE_PASS_STEREO";

        bridge.SetGlobalFloat(eyeId, 7.0f);
        bridge.SetGlobalFloat(biasId, 0.25f);
        bridge.SetGlobalInt(passId, 99);
        bridge.DisableKeyword(stereoKw);

        var guard = new SrpShaderKeywordAndGlobalStateGuard(envOnCfg, bridge);
        check(guard.TryRegisterGlobalFloat("_UgevrStereoBias", -0.5f, 0.5f) &&
              guard.TryRegisterGlobalInt("_UgevrEyePass", 10, 20) &&
              guard.TryRegisterKeyword(stereoKw, true, true) &&
              guard.RegisteredCount == 3,
            "Registered float, int, and keyword overrides");

        var writeLog = new List<string>();
        bridge.WriteLog = writeLog;
        using (var leftScope = guard.BeginEye(0, setStereoEyeIndex: true))
        {
            check(leftScope.Active &&
                  leftScope.MutatedCount == 4 &&
                  guard.IsInScope &&
                  Math.Abs(bridge.GetGlobalFloat(eyeId) - 0f) < 1e-6f &&
                  Math.Abs(bridge.GetGlobalFloat(biasId) - (-0.5f)) < 1e-6f &&
                  bridge.GetGlobalInt(passId) == 10 &&
                  bridge.IsKeywordEnabled(stereoKw),
                "Left-eye scope applies unity_StereoEyeIndex=0 and all registered overrides");

            // Registration refused while scope is active
            check(!guard.TryRegisterGlobalFloat("_Blocked", 1f, 2f),
                "Registration refused while scope is active");
        }
        check(!guard.IsInScope &&
              Math.Abs(bridge.GetGlobalFloat(eyeId) - 7.0f) < 1e-6f &&
              Math.Abs(bridge.GetGlobalFloat(biasId) - 0.25f) < 1e-6f &&
              bridge.GetGlobalInt(passId) == 99 &&
              !bridge.IsKeywordEnabled(stereoKw),
            "Left-eye Dispose restores all shader globals and keywords to original values");

        // Verify strict reverse-order restore: keyword -> int -> float -> eyeIndex
        check(writeLog.Count == 8 &&
              writeLog[4] == "K:" + stereoKw + "=0" &&
              writeLog[5] == "I:" + passId + "=99" &&
              writeLog[6] == "F:" + biasId + "=0.25" &&
              writeLog[7] == "F:" + eyeId + "=7",
            "Restore executes in exact reverse order (keyword -> int -> float -> eyeIndex)");

        // Right-eye values
        bridge.WriteLog = null;
        using (var rightScope = guard.BeginEye(1, setStereoEyeIndex: true))
        {
            check(rightScope.Active &&
                  Math.Abs(bridge.GetGlobalFloat(eyeId) - 1f) < 1e-6f &&
                  Math.Abs(bridge.GetGlobalFloat(biasId) - 0.5f) < 1e-6f &&
                  bridge.GetGlobalInt(passId) == 20 &&
                  bridge.IsKeywordEnabled(stereoKw),
                "Right-eye scope applies unity_StereoEyeIndex=1 and right-eye overrides");
        }
        check(Math.Abs(bridge.GetGlobalFloat(eyeId) - 7.0f) < 1e-6f &&
              bridge.GetGlobalInt(passId) == 99 &&
              !bridge.IsKeywordEnabled(stereoKw),
            "Right-eye Dispose restores all original values");

        // 4. 0 B steady-state allocations across 1,000 stereo pairs (2,000 eyes)
        long beforeSteady = GC.GetAllocatedBytesForCurrentThread();
        for (int f = 0; f < 1000; ++f)
        {
            using (var s0 = guard.BeginEye(0, true))
            {
                if (!s0.Active) throw new InvalidOperationException("Left eye scope inactive");
            }
            using (var s1 = guard.BeginEye(1, true))
            {
                if (!s1.Active) throw new InvalidOperationException("Right eye scope inactive");
            }
        }
        long afterSteady = GC.GetAllocatedBytesForCurrentThread();
        check(afterSteady == beforeSteady,
            "Expected 0 B allocated across 1,000 stereo pairs (2,000 eyes), got " + (afterSteady - beforeSteady));

        // 5. Mid-scope setter throw (mutate-then-throw) rolls back all previously mutated entries cleanly
        bridge.ThrowOnFloatSetId = biasId;
        bridge.ThrowFloatAfterMutate = true;
        bool primaryCaught = false;
        try
        {
            guard.BeginEye(0, true);
        }
        catch (InvalidOperationException ex)
        {
            primaryCaught = ex.Message.IndexOf("float global setter fault", StringComparison.Ordinal) >= 0;
        }
        check(primaryCaught &&
              !guard.IsInScope &&
              Math.Abs(bridge.GetGlobalFloat(eyeId) - 7.0f) < 1e-6f &&
              Math.Abs(bridge.GetGlobalFloat(biasId) - 0.25f) < 1e-6f &&
              bridge.GetGlobalInt(passId) == 99 &&
              !bridge.IsKeywordEnabled(stereoKw),
            "Mutate-then-throw setter fault rolls back eyeIndex and mutated bias cleanly");

        // 6. Double-throw (primary fault + rollback fault) preserves BOTH via SrpShaderStateRollbackException
        //    and still restores remaining earlier entries
        var dblBridge = new MockShaderGlobalStateBridge();
        int dEyeId = dblBridge.PropertyToId(SrpShaderKeywordAndGlobalStateGuard.StereoEyeIndexPropertyName);
        int dBiasId = dblBridge.PropertyToId("_DblBias");
        int dPassId = dblBridge.PropertyToId("_DblPass");
        dblBridge.SetGlobalFloat(dEyeId, 3.0f);
        dblBridge.SetGlobalFloat(dBiasId, 0.75f);
        dblBridge.SetGlobalInt(dPassId, 55);
        dblBridge.DisableKeyword(stereoKw);
        var dblGuard = new SrpShaderKeywordAndGlobalStateGuard(envOnCfg, dblBridge);
        dblGuard.TryRegisterGlobalFloat("_DblBias", 0.1f, 0.2f);
        dblGuard.TryRegisterKeyword(stereoKw, true, true);
        dblGuard.TryRegisterGlobalInt("_DblPass", 1, 2);
        dblBridge.ThrowOnKeywordSet = stereoKw;
        dblBridge.ThrowKeywordOnRestoreOnly = true; // succeeds on EnableKeyword, throws on DisableKeyword during rollback
        dblBridge.ThrowOnIntSetId = dPassId; // primary fault on int set after keyword was enabled

        SrpShaderStateRollbackException doubleEx = null;
        try
        {
            dblGuard.BeginEye(0, true);
        }
        catch (SrpShaderStateRollbackException ex)
        {
            doubleEx = ex;
        }
        check(doubleEx != null &&
              doubleEx.PrimaryException != null &&
              doubleEx.RollbackException != null &&
              doubleEx.PrimaryException.Message.IndexOf("int global setter fault", StringComparison.Ordinal) >= 0 &&
              doubleEx.RollbackException.Message.IndexOf("keyword disable fault", StringComparison.Ordinal) >= 0 &&
              !dblGuard.IsInScope &&
              Math.Abs(dblBridge.GetGlobalFloat(dEyeId) - 3.0f) < 1e-6f &&
              Math.Abs(dblBridge.GetGlobalFloat(dBiasId) - 0.75f) < 1e-6f &&
              dblGuard.ReadDiagnostics().RollbackFailures == 1,
            "Double-throw preserves both PrimaryException and RollbackException via SrpShaderStateRollbackException and restores earlier entries");

        // 7. Bounded capacity overflow fails closed with zero mutations
        var smallCfg = new SrpShaderStateGuardConfig(true, maxEntries: 2);
        var smallGuard = new SrpShaderKeywordAndGlobalStateGuard(smallCfg, bridge);
        check(smallGuard.TryRegisterGlobalFloat("_A", 1f, 2f) &&
              smallGuard.TryRegisterGlobalFloat("_B", 3f, 4f) &&
              !smallGuard.TryRegisterGlobalFloat("_C", 5f, 6f),
            "Registration beyond MaxEntries fails closed");
        // Now 2 registered + 1 stereoEyeIndex = 3 > MaxEntries(2) -> BeginEye overflows with 0 mutations!
        int callsBeforeOverflow = bridge.TotalCalls;
        var overflowScope = smallGuard.BeginEye(0, setStereoEyeIndex: true);
        check(!overflowScope.Active &&
              overflowScope.Overflowed &&
              bridge.TotalCalls == callsBeforeOverflow &&
              smallGuard.ReadDiagnostics().Overflows == 2,
            "BeginEye fails closed with Overflowed=true and zero mutations when total entries exceed MaxEntries");

        // 8. Stale copied scope Dispose() is a complete no-op on a later scope
        var s1Copy = guard.BeginEye(0, true);
        var s1Original = s1Copy;
        s1Original.Dispose();
        using (var s2 = guard.BeginEye(1, true))
        {
            s1Copy.Dispose(); // stale copy must NOT disturb s2!
            check(s2.Active &&
                  guard.IsInScope &&
                  Math.Abs(bridge.GetGlobalFloat(eyeId) - 1f) < 1e-6f,
                "Stale copied StereoShaderStateScope.Dispose() is a complete no-op on a later active scope");
        }

        // 9. Diagnostics & FormatDiagnostic
        var diag = guard.ReadDiagnostics();
        string formatted = diag.FormatDiagnostic();
        check(diag.Enabled &&
              !diag.IsInScope &&
              diag.ScopesApplied == 2004 &&
              diag.Rollbacks == 1 &&
              diag.RollbackFailures == 0 &&
              formatted.IndexOf("SRP_SHADER_STATE_GUARD enabled=true", StringComparison.Ordinal) >= 0 &&
              formatted.IndexOf("scopes=2004", StringComparison.Ordinal) >= 0,
            "SrpShaderStateGuardDiagnostics and FormatDiagnostic match expected counts");

        // 10. Reentrant BeginEye() from a restore callback during EndScope() is blocked
        //     (preserving rollback buffer & restoring all original globals cleanly, including on throw)
        var reBridge = new MockShaderGlobalStateBridge();
        int rEyeId = reBridge.PropertyToId(SrpShaderKeywordAndGlobalStateGuard.StereoEyeIndexPropertyName);
        int rBiasId = reBridge.PropertyToId("_ReBias");
        int rPassId = reBridge.PropertyToId("_RePass");
        reBridge.SetGlobalFloat(rEyeId, 9.0f);
        reBridge.SetGlobalFloat(rBiasId, 0.5f);
        reBridge.SetGlobalInt(rPassId, 42);
        reBridge.DisableKeyword(stereoKw);

        var reGuard = new SrpShaderKeywordAndGlobalStateGuard(envOnCfg, reBridge);
        reGuard.TryRegisterGlobalFloat("_ReBias", -1.0f, 1.0f);
        reGuard.TryRegisterGlobalInt("_RePass", 1, 2);
        reGuard.TryRegisterKeyword(stereoKw, true, true);

        bool nestedAttempted = false;
        bool nestedScopeActive = true;
        bool nestedRegAllowed = true;
        var reScope = reGuard.BeginEye(0, true);
        reBridge.OnFloatSet = (pid, val) =>
        {
            if (pid == rBiasId && !nestedAttempted)
            {
                nestedAttempted = true;
                var nested = reGuard.BeginEye(1, true);
                nestedScopeActive = nested.Active;
                nestedRegAllowed = reGuard.TryRegisterGlobalFloat("_BlockedDuringRestore", 1f, 2f);
            }
        };
        reScope.Dispose();
        reBridge.OnFloatSet = null;

        check(nestedAttempted &&
              !nestedScopeActive &&
              !nestedRegAllowed &&
              !reGuard.IsInScope &&
              Math.Abs(reBridge.GetGlobalFloat(rEyeId) - 9.0f) < 1e-6f &&
              Math.Abs(reBridge.GetGlobalFloat(rBiasId) - 0.5f) < 1e-6f &&
              reBridge.GetGlobalInt(rPassId) == 42 &&
              !reBridge.IsKeywordEnabled(stereoKw),
            "Reentrant BeginEye() during EndScope() restore is blocked and all original globals are restored");

        // Also verify when restore setter attempts nested BeginEye() and throws, restoring clears
        // in finally so subsequent normal scopes still work and earlier entries are restored.
        var reScope2 = reGuard.BeginEye(0, true);
        bool nestedAttempted2 = false;
        bool nestedScopeActive2 = true;
        reBridge.OnFloatSet = (pid, val) =>
        {
            if (pid == rBiasId && !nestedAttempted2)
            {
                nestedAttempted2 = true;
                var nested = reGuard.BeginEye(1, true);
                nestedScopeActive2 = nested.Active;
                throw new InvalidOperationException("Simulated reentrant restore throw");
            }
        };
        bool restoreThrew = false;
        try { reScope2.Dispose(); }
        catch (InvalidOperationException ex)
        {
            restoreThrew = ex.Message.IndexOf("reentrant restore throw", StringComparison.Ordinal) >= 0;
        }
        reBridge.OnFloatSet = null;
        check(nestedAttempted2 &&
              !nestedScopeActive2 &&
              restoreThrew &&
              !reGuard.IsInScope &&
              Math.Abs(reBridge.GetGlobalFloat(rEyeId) - 9.0f) < 1e-6f &&
              reBridge.GetGlobalInt(rPassId) == 42 &&
              !reBridge.IsKeywordEnabled(stereoKw),
            "Reentrant BeginEye() + throw during EndScope() stays blocked, restores earlier entries, and clears restoring guard");

        using (var postRecovery = reGuard.BeginEye(1, true))
        {
            check(postRecovery.Active && Math.Abs(reBridge.GetGlobalFloat(rEyeId) - 1.0f) < 1e-6f,
                "Guard remains usable after reentrant restore throw");
        }
    }
}
