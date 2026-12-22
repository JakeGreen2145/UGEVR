using System;
using Ugevr;

static class SrpVrsFoveationPolicyBridgeChecks
{
    sealed class MockVrsTierSink : ISrpVrsTierSink
    {
        public bool Available = true;
        public bool FailNextApply;
        public bool ThrowNextApply;
        public int ApplyCalls;
        public SrpFoveationTier LastAppliedTier;
        public float LastInner;
        public float LastMiddle;

        public bool IsAvailable => Available;
        public SrpVrsTierApplyMode ApplyMode => SrpVrsTierApplyMode.PresetAndRadii;

        public bool TryApplyTier(SrpFoveationTier tier, float innerRadiusNormalized, float middleRadiusNormalized)
        {
            ++ApplyCalls;
            if (ThrowNextApply)
            {
                ThrowNextApply = false;
                throw new InvalidOperationException("Simulated VRS sink apply throw");
            }
            if (FailNextApply)
            {
                FailNextApply = false;
                return false;
            }
            LastAppliedTier = tier;
            LastInner = innerRadiusNormalized;
            LastMiddle = middleRadiusNormalized;
            return true;
        }
    }

    static SrpStereoFoveationDecision MakeDecision(
        SrpFoveationTier tier,
        bool enabled = true,
        float inner = 0.65f,
        float middle = 0.85f)
    {
        return new SrpStereoFoveationDecision(
            enabled,
            SrpFoveationAggressiveness.Balanced,
            tier,
            SrpStereoHeadroomState.Pressured,
            inner,
            middle,
            false);
    }

    public static void Run(Action<bool, string> check)
    {
        // 1. Opt-in config defaults to OFF; UGEVR_SRP_VRS_POLICY_BRIDGE=1 enables it
        var defaultCfg = SrpVrsPolicyBridgeConfig.Resolve(false, _ => null);
        check(!defaultCfg.Enabled,
            "SrpVrsPolicyBridgeConfig defaults to disabled");

        var envOnCfg = SrpVrsPolicyBridgeConfig.Resolve(
            false,
            k => k == SrpVrsPolicyBridgeConfig.EnvEnableVrsPolicyBridge ? "1" : null);
        check(envOnCfg.Enabled,
            "UGEVR_SRP_VRS_POLICY_BRIDGE=1 enables SrpVrsPolicyBridgeConfig");

        var sink = new MockVrsTierSink();
        check(SrpVrsFoveationPolicyBridge.CreateForSink(defaultCfg, sink) == null &&
              SrpVrsFoveationPolicyBridge.CreateForSink(envOnCfg, null) == null &&
              SrpVrsFoveationPolicyBridge.CreateForUnity(defaultCfg, null) == null,
            "Factory methods return null when disabled or sink/host is null");

        var readyBridge = SrpVrsFoveationPolicyBridge.CreateForSink(envOnCfg, sink);
        check(readyBridge != null && readyBridge.Enabled && !readyBridge.HasAppliedTier,
            "CreateForSink returns enabled bridge with no applied tier initially");

        // 2. Disabled bridge allocates 0 B and makes 0 sink calls across 1,200 frames
        var disabledBridge = new SrpVrsFoveationPolicyBridge(SrpVrsPolicyBridgeConfig.Disabled, sink);
        var subtleDec = MakeDecision(SrpFoveationTier.Subtle, true, 0.65f, 0.85f);
        long beforeDis = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1200; ++i)
        {
            if (disabledBridge.ApplyDecision(ref subtleDec))
                throw new InvalidOperationException("Disabled VRS policy bridge must return false");
        }
        long afterDis = GC.GetAllocatedBytesForCurrentThread();
        check(afterDis == beforeDis && sink.ApplyCalls == 0,
            "Disabled SrpVrsFoveationPolicyBridge allocates 0 B and makes 0 sink calls across 1,200 frames, got " + (afterDis - beforeDis));

        // 3. 1,200 steady-state unchanged frames: 0 B alloc and exactly 1 sink apply
        var bridge = new SrpVrsFoveationPolicyBridge(envOnCfg, sink);
        check(bridge.ApplyDecision(ref subtleDec) &&
              bridge.HasAppliedTier &&
              bridge.AppliedTier == SrpFoveationTier.Subtle &&
              sink.ApplyCalls == 1,
            "First decision applies Subtle tier to sink");

        long beforeSteady = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1200; ++i)
        {
            if (!bridge.ApplyDecision(ref subtleDec))
                throw new InvalidOperationException("Unchanged steady-state decision should return true");
        }
        long afterSteady = GC.GetAllocatedBytesForCurrentThread();
        check(afterSteady == beforeSteady &&
              sink.ApplyCalls == 1 &&
              bridge.ReadDiagnostics().SkippedUnchanged == 1200,
            "Expected 0 B allocated and 0 redundant sink calls across 1,200 unchanged frames, got " + (afterSteady - beforeSteady));

        // 4. Tier escalation & relaxation transitions apply only on change
        var balancedDec = MakeDecision(SrpFoveationTier.Balanced, true, 0.50f, 0.75f);
        var aggressiveDec = MakeDecision(SrpFoveationTier.Aggressive, true, 0.38f, 0.65f);
        var offDec = MakeDecision(SrpFoveationTier.Disabled, true, 1.0f, 1.0f);

        check(bridge.ApplyDecision(ref balancedDec) &&
              bridge.AppliedTier == SrpFoveationTier.Balanced &&
              sink.ApplyCalls == 2 &&
              Math.Abs(sink.LastInner - 0.50f) < 1e-5f,
            "Escalating Subtle -> Balanced invokes sink once");

        check(bridge.ApplyDecision(ref aggressiveDec) &&
              bridge.AppliedTier == SrpFoveationTier.Aggressive &&
              sink.ApplyCalls == 3,
            "Escalating Balanced -> Aggressive invokes sink once");

        check(bridge.ApplyDecision(ref offDec) &&
              bridge.AppliedTier == SrpFoveationTier.Disabled &&
              sink.ApplyCalls == 4,
            "Relaxing Aggressive -> Disabled invokes sink once");

        // 5. Sink failure (false return & throw) does NOT mark failed tier as applied -> next frame retries cleanly
        sink.FailNextApply = true;
        check(!bridge.ApplyDecision(ref balancedDec) &&
              bridge.AppliedTier == SrpFoveationTier.Disabled &&
              bridge.ReadDiagnostics().ApplyFailures == 1,
            "Sink return false fails closed without marking Balanced as applied");

        check(bridge.ApplyDecision(ref balancedDec) &&
              bridge.AppliedTier == SrpFoveationTier.Balanced &&
              sink.ApplyCalls == 6,
            "Next frame retries Balanced tier and succeeds cleanly");

        sink.ThrowNextApply = true;
        check(!bridge.ApplyDecision(ref aggressiveDec) &&
              bridge.AppliedTier == SrpFoveationTier.Balanced &&
              bridge.ReadDiagnostics().ApplyFailures == 2,
            "Sink throw fails closed without marking Aggressive as applied");

        check(bridge.ApplyDecision(ref aggressiveDec) &&
              bridge.AppliedTier == SrpFoveationTier.Aggressive &&
              sink.ApplyCalls == 8,
            "Next frame retries Aggressive tier after throw and succeeds cleanly");

        // 6. Sink disconnect resets applied-tier tracking so reconnect reapplies cleanly
        sink.Available = false;
        check(!bridge.ApplyDecision(ref aggressiveDec) &&
              !bridge.HasAppliedTier &&
              bridge.ReadDiagnostics().SinkUnavailableCount == 1,
            "Sink disconnect resets HasAppliedTier and increments SinkUnavailableCount");

        sink.Available = true;
        check(bridge.ApplyDecision(ref aggressiveDec) &&
              bridge.HasAppliedTier &&
              bridge.AppliedTier == SrpFoveationTier.Aggressive &&
              sink.ApplyCalls == 9,
            "Sink reconnect reapplies Aggressive tier cleanly");

        // 7. Invalid decisions fail closed without touching sink
        int callsBeforeInvalid = sink.ApplyCalls;
        var disabledDec = MakeDecision(SrpFoveationTier.Subtle, enabled: false);
        var badTierDec = MakeDecision((SrpFoveationTier)99, enabled: true);
        var badRadiiDec = MakeDecision(SrpFoveationTier.Subtle, enabled: true, inner: 0.9f, middle: 0.4f);
        var nanRadiiDec = MakeDecision(SrpFoveationTier.Subtle, enabled: true, inner: float.NaN, middle: 0.8f);
        check(!bridge.ApplyDecision(ref disabledDec) &&
              !bridge.ApplyDecision(ref badTierDec) &&
              !bridge.ApplyDecision(ref badRadiiDec) &&
              !bridge.ApplyDecision(ref nanRadiiDec) &&
              sink.ApplyCalls == callsBeforeInvalid &&
              bridge.ReadDiagnostics().RejectedDecisions == 4,
            "Disabled, undefined-tier, inverted-radii, and NaN decisions are rejected with zero sink calls");

        // 8. FormatDiagnostic & Reset()
        var diag = bridge.ReadDiagnostics();
        string formatted = diag.FormatDiagnostic();
        check(diag.AppliedTransitions == 7 &&
              diag.SkippedUnchanged == 1200 &&
              diag.ApplyFailures == 2 &&
              diag.SinkUnavailableCount == 1 &&
              diag.RejectedDecisions == 4 &&
              formatted.IndexOf("SRP_VRS_POLICY_BRIDGE enabled=true", StringComparison.Ordinal) >= 0 &&
              formatted.IndexOf("applied=7", StringComparison.Ordinal) >= 0 &&
              formatted.IndexOf("skipped=1200", StringComparison.Ordinal) >= 0,
            "SrpVrsPolicyBridgeDiagnostics and FormatDiagnostic match exact counts");

        bridge.Reset();
        var afterReset = bridge.ReadDiagnostics();
        check(!afterReset.HasAppliedTier &&
              afterReset.AppliedTransitions == 0 &&
              afterReset.SkippedUnchanged == 0 &&
              afterReset.ApplyFailures == 0 &&
              afterReset.RejectedDecisions == 0,
            "Reset() clears applied-tier tracking and zeroes all counters");

        // 9. Production-path regression: SrpVrsFoveationPolicyBridge.CreateForUnity -> D3D12VrsHostTierSink
        //    -> D3D12FoveatedVrsRuntimeHost actually updates the native preset observed on the next
        //    PrepareEye(), waits cleanly when GPU resources are in flight, and suspends PrepareEye()/BindEye()
        //    when Disabled is applied.
        var transport = new ProductionVrsTransport();
        var prereqs = new D3D12FoveatedVrsPrerequisites
        {
            D3D12Device = new IntPtr(0x1234),
            Preset = 1u,
            UseCapabilitiesOverride = true,
            OverrideTier2Supported = true,
            OverrideTileSize = 16u
        };
        var vrsHost = D3D12FoveatedVrsRuntimeHost.TryStart(true, prereqs, transport, null, null);
        check(vrsHost != null && vrsHost.Active && transport.ActivePreset == 1u,
            "Production D3D12FoveatedVrsRuntimeHost started at Preset=1");

        var prodBridge = SrpVrsFoveationPolicyBridge.CreateForUnity(envOnCfg, vrsHost);
        check(prodBridge != null, "CreateForUnity created production VRS policy bridge");

        var eyeInput = new D3D12VrsPrepareEyeInput
        {
            EyeIndex = 0u,
            RenderWidth = 1920u,
            RenderHeight = 1080u,
            UploadCompletionFenceValue = 1UL
        };

        // Escalate Subtle (1) -> Balanced (2): transport re-initializes at Preset=2 and next PrepareEye observes Preset=2;
        // production D3D12VrsHostTierSink explicitly advertises ApplyMode == PresetOnly in diagnostics.
        check(prodBridge.ApplyDecision(ref balancedDec) &&
              prodBridge.AppliedTier == SrpFoveationTier.Balanced &&
              transport.ActivePreset == 2u &&
              vrsHost.ActivePolicyPreset == 2u &&
              vrsHost.LastDiagnostics.Preset == 2u &&
              prodBridge.ReadDiagnostics().ApplyMode == SrpVrsTierApplyMode.PresetOnly &&
              prodBridge.ReadDiagnostics().FormatDiagnostic().IndexOf("applyMode=PresetOnly", StringComparison.Ordinal) >= 0,
            "Production bridge escalates D3D12FoveatedVrsRuntimeHost to Preset=2 and reports explicit PresetOnly apply mode");

        check(vrsHost.PrepareEye(new IntPtr(0x5678), ref eyeInput) &&
              transport.LastPreparedPreset == 2u &&
              transport.PrepareCalls == 1,
            "Next PrepareEye() on production host executes with updated Preset=2");

        // Escalate Balanced (2) -> Aggressive (3) while GPU work is in flight: fails closed without latching Aggressive
        transport.InFlightResources = 1UL;
        check(!prodBridge.ApplyDecision(ref aggressiveDec) &&
              prodBridge.AppliedTier == SrpFoveationTier.Balanced &&
              transport.ActivePreset == 2u &&
              vrsHost.Active,
            "Preset switch fails closed while GPU resources are in flight without faulting host or latching Aggressive");

        // Retire fence -> next frame retries Aggressive (3) and succeeds!
        ulong remaining;
        transport.InFlightResources = 0UL;
        vrsHost.TryNotifyCompletedFence(1UL, out remaining);
        check(prodBridge.ApplyDecision(ref aggressiveDec) &&
              prodBridge.AppliedTier == SrpFoveationTier.Aggressive &&
              transport.ActivePreset == 3u &&
              vrsHost.PrepareEye(new IntPtr(0x5678), ref eyeInput) &&
              transport.LastPreparedPreset == 3u,
            "After fence retirement, production bridge retries Aggressive and next PrepareEye() observes Preset=3");

        // Transition to Disabled (0): suspends PrepareEye() and BindEye() (zero transport calls while disabled)
        int prepBeforeDisable = transport.PrepareCalls;
        int bindBeforeDisable = transport.BindCalls;
        check(prodBridge.ApplyDecision(ref offDec) &&
              prodBridge.AppliedTier == SrpFoveationTier.Disabled &&
              vrsHost.PolicySuspended &&
              vrsHost.ActivePolicyPreset == 0u &&
              !vrsHost.PrepareEye(new IntPtr(0x5678), ref eyeInput) &&
              !vrsHost.BindEye(new IntPtr(0x5678), 0u, 0u, 2UL) &&
              transport.PrepareCalls == prepBeforeDisable &&
              transport.BindCalls == bindBeforeDisable,
            "Disabled decision suspends production PrepareEye() and BindEye() with zero VRS transport calls");

        // Re-enable to Subtle (1): re-initializes at Preset=1 and next PrepareEye() observes Preset=1
        check(prodBridge.ApplyDecision(ref subtleDec) &&
              prodBridge.AppliedTier == SrpFoveationTier.Subtle &&
              !vrsHost.PolicySuspended &&
              transport.ActivePreset == 1u &&
              vrsHost.PrepareEye(new IntPtr(0x5678), ref eyeInput) &&
              transport.LastPreparedPreset == 1u,
            "Re-enabling from Disabled -> Subtle resumes PrepareEye() at Preset=1");

        check(vrsHost.TryShutdown("test_complete"), "Production VRS host shut down cleanly");

        // 10. COM device lifetime regression: caller releases its own ID3D12Device reference after
        //     TryStart() so only the native bridge holds refCount=1; preset transition must AddRef
        //     before Shutdown() and Release on exit (keeping device alive & balanced on both success and failure).
        int deviceRefCount = 1; // caller's initial reference
        bool deviceDestroyed = false;
        Func<IntPtr, int> addRef = _ =>
        {
            if (deviceDestroyed || deviceRefCount <= 0)
                throw new InvalidOperationException("AddRef called on destroyed/dangling ID3D12Device");
            return ++deviceRefCount;
        };
        Func<IntPtr, int> release = _ =>
        {
            --deviceRefCount;
            if (deviceRefCount <= 0)
                deviceDestroyed = true;
            return deviceRefCount;
        };

        var comTransport = new ComTrackedVrsTransport(addRef, release, () => deviceDestroyed);
        var comHost = D3D12FoveatedVrsRuntimeHost.TryStart(true, prereqs, comTransport, null, null, addRef, release);
        check(comHost != null && comHost.Active && deviceRefCount == 2 && !deviceDestroyed,
            "COM-tracked VRS host acquired native device ref (refCount=2)");

        // Caller releases its own reference after startup -> ONLY native bridge holds refCount=1
        release(prereqs.D3D12Device);
        check(deviceRefCount == 1 && !deviceDestroyed,
            "Caller released its device ref; only native VRS uploader holds refCount=1");

        var comBridge = SrpVrsFoveationPolicyBridge.CreateForUnity(envOnCfg, comHost);
        check(comBridge.ApplyDecision(ref balancedDec) &&
              !deviceDestroyed &&
              deviceRefCount == 1 &&
              comTransport.ActivePreset == 2u &&
              comHost.PrepareEye(new IntPtr(0x5678), ref eyeInput) &&
              comTransport.LastPreparedPreset == 2u,
            "Preset transition holds COM AddRef lease across Shutdown->Initialize when caller ref was already released");

        // Failure path balance check: Initialize fails during transition -> device Release is still balanced (refCount drops cleanly to 0)
        comTransport.FailNextInitialize = true;
        check(!comBridge.ApplyDecision(ref aggressiveDec) &&
              !comHost.Active &&
              deviceRefCount == 0 &&
              deviceDestroyed,
            "Failed re-initialization during preset transition still balances COM Release cleanly (refCount=0)");
    }

    sealed class ComTrackedVrsTransport : ID3D12FoveatedVrsAbiTransport
    {
        readonly Func<IntPtr, int> addRef;
        readonly Func<IntPtr, int> release;
        readonly Func<bool> isDestroyed;
        IntPtr heldDevice;
        public uint ActivePreset;
        public uint LastPreparedPreset;
        public bool FailNextInitialize;
        public bool Initialized;

        public ComTrackedVrsTransport(Func<IntPtr, int> addRef, Func<IntPtr, int> release, Func<bool> isDestroyed)
        {
            this.addRef = addRef;
            this.release = release;
            this.isDestroyed = isDestroyed;
        }

        public uint GetAbiVersion() => D3D12FoveatedVrsBridge.AbiVersion;

        public int Initialize(IntPtr d3d12Device, ref D3D12VrsInitConfig config)
        {
            if (isDestroyed())
                throw new InvalidOperationException("Dangling ID3D12Device passed to Initialize()");
            if (FailNextInitialize)
            {
                FailNextInitialize = false;
                return D3D12FoveatedVrsBridge.StatusFailed;
            }
            addRef(d3d12Device);
            heldDevice = d3d12Device;
            ActivePreset = config.Preset;
            Initialized = true;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int PrepareEye(IntPtr d3d12CmdList, ref D3D12VrsPrepareEyeInput input)
        {
            if (!Initialized || isDestroyed()) return D3D12FoveatedVrsBridge.StatusNotActive;
            LastPreparedPreset = ActivePreset;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int BindEye(IntPtr d3d12CmdList5, uint eyeIndex, uint passKind, ulong drawCompletionFenceValue)
        {
            return Initialized && !isDestroyed() ? D3D12FoveatedVrsBridge.StatusOk : D3D12FoveatedVrsBridge.StatusNotActive;
        }

        public int NotifyCompletedFence(ulong completedFenceValue, out ulong remainingInFlight)
        {
            remainingInFlight = 0UL;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int DiscardPendingEyeUpload(uint eyeIndex) => D3D12FoveatedVrsBridge.StatusOk;
        public int InvalidateEye(uint eyeIndex) => Initialized ? D3D12FoveatedVrsBridge.StatusOk : D3D12FoveatedVrsBridge.StatusNotActive;

        public int Shutdown(ulong completedFenceValue)
        {
            if (Initialized)
            {
                Initialized = false;
                IntPtr dev = heldDevice;
                heldDevice = IntPtr.Zero;
                release(dev);
            }
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int ReadDiagnostics(ref D3D12VrsDiagnostics outDiagnostics)
        {
            outDiagnostics.Preset = ActivePreset;
            outDiagnostics.Active = Initialized ? 1u : 0u;
            outDiagnostics.Tier2Supported = 1u;
            outDiagnostics.TileSize = 16u;
            outDiagnostics.InFlightResources = 0UL;
            return D3D12FoveatedVrsBridge.StatusOk;
        }
    }

    sealed class ProductionVrsTransport : ID3D12FoveatedVrsAbiTransport
    {
        public uint ActivePreset;
        public uint LastPreparedPreset;
        public ulong InFlightResources;
        public int PrepareCalls;
        public int BindCalls;
        public bool Initialized;

        public uint GetAbiVersion() => D3D12FoveatedVrsBridge.AbiVersion;

        public int Initialize(IntPtr d3d12Device, ref D3D12VrsInitConfig config)
        {
            ActivePreset = config.Preset;
            Initialized = true;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int PrepareEye(IntPtr d3d12CmdList, ref D3D12VrsPrepareEyeInput input)
        {
            if (!Initialized) return D3D12FoveatedVrsBridge.StatusNotActive;
            ++PrepareCalls;
            LastPreparedPreset = ActivePreset;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int BindEye(IntPtr d3d12CmdList5, uint eyeIndex, uint passKind, ulong drawCompletionFenceValue)
        {
            if (!Initialized) return D3D12FoveatedVrsBridge.StatusNotActive;
            ++BindCalls;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int NotifyCompletedFence(ulong completedFenceValue, out ulong remainingInFlight)
        {
            remainingInFlight = InFlightResources;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int DiscardPendingEyeUpload(uint eyeIndex) => D3D12FoveatedVrsBridge.StatusOk;
        public int InvalidateEye(uint eyeIndex) => Initialized ? D3D12FoveatedVrsBridge.StatusOk : D3D12FoveatedVrsBridge.StatusNotActive;

        public int Shutdown(ulong completedFenceValue)
        {
            if (InFlightResources != 0UL)
                return D3D12FoveatedVrsBridge.StatusInFlightWork;
            Initialized = false;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int ReadDiagnostics(ref D3D12VrsDiagnostics outDiagnostics)
        {
            outDiagnostics.Preset = ActivePreset;
            outDiagnostics.Active = Initialized ? 1u : 0u;
            outDiagnostics.Tier2Supported = 1u;
            outDiagnostics.TileSize = 16u;
            outDiagnostics.InFlightResources = InFlightResources;
            return D3D12FoveatedVrsBridge.StatusOk;
        }
    }
}
