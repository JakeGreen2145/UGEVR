using System;
using System.Runtime.InteropServices;
using Ugevr;

static class D3D12FoveatedVrsBridgeChecks
{
    private sealed class FakeVrsTransport : ID3D12FoveatedVrsAbiTransport
    {
        public bool ThrowMissingDll;
        public bool ThrowMissingDiagnosticsExport;
        public uint ReportedAbiVersion = D3D12FoveatedVrsBridge.AbiVersion;
        public int ShutdownReturnStatus = D3D12FoveatedVrsBridge.StatusOk;
        public int VersionCalls;
        public int InitCalls;
        public int PrepareCalls;
        public int BindCalls;
        public int NotifyCalls;
        public int DiscardCalls;
        public int InvalidateCalls;
        public int ShutdownCalls;
        public int DiagCalls;
        public bool Active;
        public ulong InFlight;
        public Action OnShutdownHook;

        public uint GetAbiVersion()
        {
            VersionCalls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            return ReportedAbiVersion;
        }

        public int Initialize(IntPtr d3d12Device, ref D3D12VrsInitConfig config)
        {
            InitCalls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (config.StructSize != 40u) return D3D12FoveatedVrsBridge.StatusStructSizeMismatch;
            if (config.AbiVersion != D3D12FoveatedVrsBridge.AbiVersion) return D3D12FoveatedVrsBridge.StatusUnsupportedVersion;
            if (InFlight != 0) return D3D12FoveatedVrsBridge.StatusInFlightWork;
            Active = config.Preset != 0u;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int PrepareEye(IntPtr d3d12CmdList, ref D3D12VrsPrepareEyeInput input)
        {
            PrepareCalls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (input.StructSize != 64u) return D3D12FoveatedVrsBridge.StatusStructSizeMismatch;
            if (input.AbiVersion != D3D12FoveatedVrsBridge.AbiVersion) return D3D12FoveatedVrsBridge.StatusUnsupportedVersion;
            InFlight = 1UL;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int BindEye(IntPtr d3d12CmdList5, uint eyeIndex, uint passKind, ulong drawCompletionFenceValue)
        {
            BindCalls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int NotifyCompletedFence(ulong completedFenceValue, out ulong remainingInFlight)
        {
            NotifyCalls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (completedFenceValue >= 10UL) InFlight = 0UL;
            remainingInFlight = InFlight;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int DiscardPendingEyeUpload(uint eyeIndex)
        {
            DiscardCalls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int InvalidateEye(uint eyeIndex)
        {
            InvalidateCalls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int Shutdown(ulong completedFenceValue)
        {
            ShutdownCalls++;
            if (OnShutdownHook != null) OnShutdownHook();
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (ShutdownReturnStatus != D3D12FoveatedVrsBridge.StatusOk) return ShutdownReturnStatus;
            Active = false;
            InFlight = 0UL;
            return D3D12FoveatedVrsBridge.StatusOk;
        }

        public int ReadDiagnostics(ref D3D12VrsDiagnostics diag)
        {
            DiagCalls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (ThrowMissingDiagnosticsExport) throw new EntryPointNotFoundException("UgevrVrs_ReadDiagnostics");
            if (diag.StructSize != 64u) return D3D12FoveatedVrsBridge.StatusStructSizeMismatch;
            if (diag.AbiVersion != D3D12FoveatedVrsBridge.AbiVersion) return D3D12FoveatedVrsBridge.StatusUnsupportedVersion;
            diag.Active = Active ? 1u : 0u;
            diag.InFlightResources = InFlight;
            return D3D12FoveatedVrsBridge.StatusOk;
        }
    }

    public static void Run(Action<bool, string> assert)
    {
        // 1. Exact C-ABI struct-size parity with src/D3D12FoveatedVrsAbi.h.
        assert(Marshal.SizeOf(typeof(D3D12VrsInitConfig)) == 40, "D3D12VrsInitConfig ABI size == 40");
        assert(Marshal.SizeOf(typeof(D3D12VrsPrepareEyeInput)) == 64, "D3D12VrsPrepareEyeInput ABI size == 64");
        assert(Marshal.SizeOf(typeof(D3D12VrsDiagnostics)) == 64, "D3D12VrsDiagnostics ABI size == 64");

        // 2. Env opt-in defaults OFF (UGEVR_D3D12_VRS=1).
        string prior = Environment.GetEnvironmentVariable(D3D12FoveatedVrsBridge.OptInEnvironmentKey);
        try
        {
            Environment.SetEnvironmentVariable(D3D12FoveatedVrsBridge.OptInEnvironmentKey, null);
            assert(!D3D12FoveatedVrsBridge.IsEnvOptInEnabled(), "VRS env opt-in is OFF by default");
            Environment.SetEnvironmentVariable(D3D12FoveatedVrsBridge.OptInEnvironmentKey, "1");
            assert(D3D12FoveatedVrsBridge.IsEnvOptInEnabled(), "VRS env opt-in activates on =1");
            Environment.SetEnvironmentVariable(D3D12FoveatedVrsBridge.OptInEnvironmentKey, "0");
            assert(!D3D12FoveatedVrsBridge.IsEnvOptInEnabled(), "VRS env opt-in rejects =0");
        }
        finally
        {
            Environment.SetEnvironmentVariable(D3D12FoveatedVrsBridge.OptInEnvironmentKey, prior);
        }

        // 3. Disabled bridge performs zero P/Invokes and allocates 0 B.
        var fake = new FakeVrsTransport();
        var disabled = new D3D12FoveatedVrsBridge(false, fake);
        var cfg = new D3D12VrsInitConfig { Preset = 2u };
        var prep = new D3D12VrsPrepareEyeInput { EyeIndex = 0u, RenderWidth = 256u, RenderHeight = 256u, UploadCompletionFenceValue = 10UL };
        D3D12VrsDiagnostics diag;
        ulong remaining;

        long disabledBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            if (disabled.Initialize(new IntPtr(0x1), ref cfg)) throw new Exception("Disabled Init must fail closed");
            if (disabled.PrepareEye(new IntPtr(0x2), ref prep)) throw new Exception("Disabled PrepareEye must fail closed");
            if (disabled.BindEye(new IntPtr(0x3), 0u, 2u, 10UL)) throw new Exception("Disabled BindEye must fail closed");
            if (disabled.TryNotifyCompletedFence(10UL, out remaining)) throw new Exception("Disabled Notify must fail closed");
            if (disabled.TryReadDiagnostics(out diag)) throw new Exception("Disabled ReadDiagnostics must fail closed");
            if (!disabled.TryShutdown(10UL)) throw new Exception("Disabled TryShutdown must be clean no-op");
        }
        long disabledAlloc = GC.GetTotalAllocatedBytes(true) - disabledBefore;
        assert(disabledAlloc == 0L, "Disabled D3D12FoveatedVrsBridge allocates 0 B (got " + disabledAlloc + ")");
        assert(fake.VersionCalls == 0 && fake.InitCalls == 0 && fake.PrepareCalls == 0 &&
            fake.BindCalls == 0 && fake.NotifyCalls == 0 && fake.ShutdownCalls == 0 && fake.DiagCalls == 0,
            "Disabled D3D12FoveatedVrsBridge performs zero P/Invokes");

        // 4. ABI version mismatch fails closed before Initialize.
        var bridge = new D3D12FoveatedVrsBridge(true, fake);
        fake.ReportedAbiVersion = 99u;
        assert(!bridge.Initialize(new IntPtr(0x1111), ref cfg) &&
            bridge.LastStatus == D3D12FoveatedVrsBridge.StatusUnsupportedVersion && fake.InitCalls == 0,
            "ABI version mismatch refuses Initialize with zero Init calls");
        fake.ReportedAbiVersion = D3D12FoveatedVrsBridge.AbiVersion;

        // 5. Active bridge: 0 B steady-state PrepareEye/BindEye/Notify/ReadDiagnostics + UINT64_MAX refusal.
        assert(bridge.Initialize(new IntPtr(0x1111), ref cfg), "Initialize succeeds");
        assert(bridge.PrepareEye(new IntPtr(0x2222), ref prep), "PrepareEye succeeds");
        assert(bridge.BindEye(new IntPtr(0x3333), 0u, 2u, 15UL), "BindEye succeeds");

        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            if (!bridge.PrepareEye(new IntPtr(0x2222), ref prep)) throw new Exception("Steady PrepareEye failed");
            if (!bridge.BindEye(new IntPtr(0x3333), 0u, 2u, 15UL)) throw new Exception("Steady BindEye failed");
            if (!bridge.TryNotifyCompletedFence(15UL, out remaining)) throw new Exception("Steady Notify failed");
            if (!bridge.TryReadDiagnostics(out diag)) throw new Exception("Steady ReadDiagnostics failed");
        }
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L,
            "D3D12FoveatedVrsBridge steady-state Prepare/Bind/Notify/Diag allocates 0 B (got " + steadyAlloc + ")");

        // 5b. Two-wrapper single-owner custody regression: an uninitialized / non-owning
        //     second wrapper MUST NOT retire resources, mutate eyes, or shut down the active owner's bridge!
        fake.InFlight = 1UL;
        var intruder = new D3D12FoveatedVrsBridge(true, fake);
        int notifyBeforeIntruder = fake.NotifyCalls;
        int shutdownBeforeIntruder = fake.ShutdownCalls;
        int initBeforeIntruder = fake.InitCalls;
        assert(!intruder.OwnsNativeState && bridge.OwnsNativeState,
            "Only the initialized wrapper owns native VRS state");
        assert(!intruder.Initialize(new IntPtr(0x9999), ref cfg) &&
            intruder.LastStatus == D3D12FoveatedVrsBridge.StatusInFlightWork &&
            fake.InitCalls == initBeforeIntruder,
            "Non-owner Initialize refused while another wrapper owns native state");
        assert(!intruder.TryNotifyCompletedFence(100UL, out remaining) &&
            intruder.LastStatus == D3D12FoveatedVrsBridge.StatusNotActive &&
            fake.NotifyCalls == notifyBeforeIntruder && fake.InFlight == 1UL,
            "Non-owner TryNotifyCompletedFence cannot retire owner's in-flight GPU work");
        assert(!intruder.TryShutdown(100UL) &&
            intruder.LastStatus == D3D12FoveatedVrsBridge.StatusNotActive &&
            fake.ShutdownCalls == shutdownBeforeIntruder && fake.Active && fake.InFlight == 1UL,
            "Non-owner TryShutdown cannot clear owner's active bridge or retire resources");

        // Explicit ulong.MaxValue (UINT64_MAX device-removed sentinel) refusal with zero native calls!
        int prevNotify = fake.NotifyCalls;
        int prevShutdown = fake.ShutdownCalls;
        assert(!bridge.TryNotifyCompletedFence(ulong.MaxValue, out remaining) &&
            bridge.LastStatus == D3D12FoveatedVrsBridge.StatusInvalidArgument && fake.NotifyCalls == prevNotify,
            "TryNotifyCompletedFence rejects ulong.MaxValue without calling native");
        assert(!bridge.TryShutdown(ulong.MaxValue) &&
            bridge.LastStatus == D3D12FoveatedVrsBridge.StatusInvalidArgument &&
            bridge.Draining && fake.ShutdownCalls == prevShutdown,
            "TryShutdown rejects ulong.MaxValue without calling native and latches Draining");

        // Retryable shutdown across InFlightWork (-5) and non-InFlightWork (-6), then clean retry.
        fake.InFlight = 1UL;
        fake.ShutdownReturnStatus = D3D12FoveatedVrsBridge.StatusInFlightWork;
        assert(!bridge.TryShutdown(5UL) && bridge.Draining && bridge.OwnsNativeState,
            "InFlightWork latches Draining and retains ownership");
        assert(!bridge.Initialize(new IntPtr(0x1111), ref cfg), "Re-init blocked while Draining");

        fake.ShutdownReturnStatus = D3D12FoveatedVrsBridge.StatusInternalError;
        assert(!bridge.TryShutdown(5UL) && bridge.Draining && bridge.OwnsNativeState,
            "Non-InFlightWork error preserves Draining custody and ownership");

        fake.ShutdownReturnStatus = D3D12FoveatedVrsBridge.StatusOk;
        assert(bridge.TryShutdown(15UL) && !bridge.Draining && !bridge.OwnsNativeState && !fake.Active,
            "Retry TryShutdown succeeds, clears Draining, and releases ownership");

        // Once the prior owner cleanly shut down, the second wrapper can acquire ownership cleanly!
        assert(intruder.Initialize(new IntPtr(0x9999), ref cfg) && intruder.OwnsNativeState && fake.Active,
            "Second wrapper can acquire ownership after prior owner cleanly shuts down");
        assert(intruder.TryShutdown(20UL) && !intruder.OwnsNativeState && !fake.Active,
            "Second wrapper cleanly shuts down and releases ownership");

        // 5c. Concurrent handoff regression: pause a stale TryNotifyCompletedFence call from
        //     owner1 across owner1.TryShutdown() and owner2.Initialize(), proving the stale
        //     notification cannot retire owner2's in-flight GPU work!
        var owner1 = new D3D12FoveatedVrsBridge(true, fake);
        var owner2 = new D3D12FoveatedVrsBridge(true, fake);
        assert(owner1.Initialize(new IntPtr(0x1111), ref cfg), "owner1 initializes for concurrent handoff test");
        assert(owner1.PrepareEye(new IntPtr(0x2222), ref prep), "owner1 prepares eye with InFlight=1");

        var shutdownEntered = new System.Threading.ManualResetEventSlim(false);
        var allowShutdownFinish = new System.Threading.ManualResetEventSlim(false);
        fake.OnShutdownHook = () =>
        {
            shutdownEntered.Set();
            allowShutdownFinish.Wait(5000);
        };

        bool owner1ShutdownOk = false;
        var shutdownThread = new System.Threading.Thread(() =>
        {
            owner1ShutdownOk = owner1.TryShutdown(15UL);
        });
        shutdownThread.Start();
        assert(shutdownEntered.Wait(5000), "owner1 entered serialized Shutdown");

        // Launch a concurrent stale fence notification on owner1 while owner1 is inside Shutdown.
        int notifyCallsBeforeRace = fake.NotifyCalls;
        bool staleNotifyOk = true;
        ulong staleRemaining = 0UL;
        var staleNotifyStarted = new System.Threading.ManualResetEventSlim(false);
        var staleNotifyThread = new System.Threading.Thread(() =>
        {
            staleNotifyStarted.Set();
            staleNotifyOk = owner1.TryNotifyCompletedFence(999UL, out staleRemaining);
        });
        staleNotifyThread.Start();
        assert(staleNotifyStarted.Wait(5000), "stale NotifyCompletedFence thread started");
        System.Threading.Thread.Sleep(20);

        // Allow owner1's Shutdown to complete; then immediately initialize owner2 with fresh work.
        fake.OnShutdownHook = null;
        allowShutdownFinish.Set();
        assert(shutdownThread.Join(5000) && owner1ShutdownOk, "owner1 Shutdown completed");
        assert(staleNotifyThread.Join(5000), "stale NotifyCompletedFence thread completed");

        assert(owner2.Initialize(new IntPtr(0x3333), ref cfg) && owner2.PrepareEye(new IntPtr(0x4444), ref prep),
            "owner2 initializes and stages fresh in-flight GPU work");
        // Also verify a direct stale call from owner1 while owner2 is active cannot retire owner2's work.
        assert(!staleNotifyOk && !owner1.TryNotifyCompletedFence(999UL, out staleRemaining) &&
            owner1.LastStatus == D3D12FoveatedVrsBridge.StatusNotActive &&
            fake.NotifyCalls == notifyCallsBeforeRace && fake.InFlight == 1UL,
            "Stale owner1 TryNotifyCompletedFence across shutdown/handoff never retires owner2's work");
        assert(owner2.TryShutdown(25UL) && !owner2.OwnsNativeState, "owner2 shuts down cleanly");

        // 6. Missing ReadDiagnostics export does not block TryShutdown; missing DLL fails closed.
        assert(bridge.Initialize(new IntPtr(0x1111), ref cfg), "Re-init succeeds after clean shutdown");
        fake.ThrowMissingDiagnosticsExport = true;
        assert(!bridge.TryReadDiagnostics(out diag) && !bridge.Available, "Missing diagnostics marks unavailable");
        assert(bridge.TryShutdown(15UL) && !fake.Active, "TryShutdown still runs when ReadDiagnostics is missing");
        fake.ThrowMissingDiagnosticsExport = false;

        var missing = new D3D12FoveatedVrsBridge(true, fake);
        fake.ThrowMissingDll = true;
        assert(!missing.Initialize(new IntPtr(0x1111), ref cfg) && !missing.Available &&
            missing.LastStatus == D3D12FoveatedVrsBridge.StatusBridgeUnavailable,
            "Missing DLL fails closed cleanly");
        fake.ThrowMissingDll = false;

        // 7. RuntimeHost lifecycle, prerequisite refusals, 0 B steady-state, UINT64_MAX refusal, and retryable shutdown.
        RunRuntimeHostChecks(assert);

        // 8. Real build/UgevrD3D12FoveatedVrs.dll 9/9 export-resolution verification.
        VerifyRealVrsDllExports(assert);
    }

    private static void RunRuntimeHostChecks(Action<bool, string> assert)
    {
        var fake = new FakeVrsTransport();
        var infos = new System.Collections.Generic.List<string>();
        var warnings = new System.Collections.Generic.List<string>();
        Action<string> logInfo = msg => infos.Add(msg);
        Action<string> logWarning = msg => warnings.Add(msg);

        var validPrereqs = new D3D12FoveatedVrsPrerequisites
        {
            D3D12Device = new IntPtr(0x1111),
            Preset = 2u, // Balanced
            EyeGazeExtensionAdvertised = true,
            EyeGazeSystemSupported = true,
            EyeGazeActive = true,
        };

        var configured = D3D12FoveatedVrsRuntimeHost.TryStartConfigured(FoveatedRenderingPreset.Performance,
            validPrereqs, new FakeVrsTransport(), null, null, _ => null);
        var legacyEye = new D3D12VrsPrepareEyeInput {
            RenderWidth = 1024, RenderHeight = 1024, UploadCompletionFenceValue = 10,
            FovAngleLeft = -0.8f, FovAngleRight = 0.7f, FovAngleUp = 0.8f, FovAngleDown = -0.8f
        };
        assert(configured.PrepareOpenXrEye(new IntPtr(1), ref legacyEye, 1, 1, 20000000, false) &&
            legacyEye.AbiVersion == 1 && legacyEye.GazeValid == 0 && !configured.EyeTrackingActive,
            "A legacy D3D12 host falls back to a fixed v1 packet");
        assert(configured != null && configured.ActivePolicyPreset == 3 && configured.TryShutdown("configured"),
            "D3D12 host starts from config without environment opt-in");
        assert(D3D12FoveatedVrsRuntimeHost.TryStartConfigured(FoveatedRenderingPreset.Performance,
            validPrereqs, fake, null, null, _ => "0") == null && fake.InitCalls == 0, "Environment disables D3D12 config");

        // 1. Disabled TryStart allocates 0 B and makes zero native calls.
        long disabledBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            if (D3D12FoveatedVrsRuntimeHost.TryStart(false, validPrereqs, fake, logInfo, logWarning) != null)
                throw new Exception("Disabled VRS RuntimeHost must return null");
        }
        long disabledAlloc = GC.GetTotalAllocatedBytes(true) - disabledBefore;
        assert(disabledAlloc == 0L,
            "Disabled D3D12FoveatedVrsRuntimeHost.TryStart allocates 0 B (got " + disabledAlloc + ")");
        assert(fake.VersionCalls == 0 && fake.InitCalls == 0 && infos.Count == 0 && warnings.Count == 0,
            "Disabled VRS RuntimeHost performs zero P/Invokes and emits no logs");

        // 2. Explicit prerequisite refusals (invalid preset, missing device, missing DLL).
        var badPreset = validPrereqs;
        badPreset.Preset = 0u;
        assert(D3D12FoveatedVrsRuntimeHost.TryStart(true, badPreset, fake, logInfo, logWarning) == null &&
            warnings[warnings.Count - 1].Contains("reason=invalid_preset"),
            "VRS RuntimeHost refuses Preset=0");

        var noDevice = validPrereqs;
        noDevice.D3D12Device = IntPtr.Zero;
        assert(D3D12FoveatedVrsRuntimeHost.TryStart(true, noDevice, fake, logInfo, logWarning) == null &&
            warnings[warnings.Count - 1].Contains("reason=missing_d3d12_device"),
            "VRS RuntimeHost refuses null D3D12 device");
        assert(fake.InitCalls == 0, "Prerequisite refusals make zero native Init calls");

        fake.ThrowMissingDll = true;
        assert(D3D12FoveatedVrsRuntimeHost.TryStart(true, validPrereqs, fake, logInfo, logWarning) == null &&
            warnings[warnings.Count - 1].Contains("reason=bridge_unavailable"),
            "Missing DLL fails closed with bridge_unavailable diagnostic");
        fake.ThrowMissingDll = false;

        var pending = new FakeVrsTransport { Active = true, InFlight = 1,
            ShutdownReturnStatus = D3D12FoveatedVrsBridge.StatusInFlightWork };
        var owner = D3D12FoveatedVrsRuntimeHost.TryStart(true, validPrereqs, pending, null,
            _ => throw new InvalidOperationException("logger offline"));
        assert(owner != null && owner.Draining && !owner.Active && !owner.Tick() &&
            D3D12FoveatedVrsRuntimeHost.TryStart(true, validPrereqs, pending, null, null) == null,
            "Only the owner of work pending at initialization can retry shutdown");
        pending.OnShutdownHook = () =>
        {
            pending.OnShutdownHook = null;
            assert(owner.Draining && !owner.TryShutdown("nested"), "Shutdown callbacks cannot enter native cleanup twice");
        };
        assert(!owner.TryShutdown("pending") && pending.ShutdownCalls == 1 &&
            owner.LastStatus == D3D12FoveatedVrsBridge.StatusInFlightWork,
            "Polling busy diagnostics preserves the failed shutdown status");
        pending.ShutdownReturnStatus = 0;
        assert(owner.TryNotifyCompletedFence(10, out var pendingResources) && pendingResources == 0 &&
            owner.TryShutdown("retired") && owner.Stopped, "The startup owner can retire work and release the gate");

        // 3. Active host: 0 B steady-state PrepareEye/BindEye/TryNotifyCompletedFence/Tick.
        var host = D3D12FoveatedVrsRuntimeHost.TryStart(true, validPrereqs, fake, logInfo, logWarning);
        assert(host != null && host.Active && !host.Draining && !host.Stopped,
            "Valid VRS RuntimeHost starts cleanly");
        assert(infos[infos.Count - 1].Contains("D3D12_VRS_ENABLED"),
            "Startup logs D3D12_VRS_ENABLED");

        var prep = new D3D12VrsPrepareEyeInput
        {
            EyeIndex = 0u,
            RenderWidth = 256u,
            RenderHeight = 256u,
            UploadCompletionFenceValue = 10UL,
        };
        ulong remaining;
        assert(host.PrepareEye(new IntPtr(0x2222), ref prep), "Host PrepareEye succeeds");
        assert(host.BindEye(new IntPtr(0x3333), 0u, 2u, 15UL), "Host BindEye succeeds");
        assert(host.TryNotifyCompletedFence(15UL, out remaining) && host.LastCompletedFence == 15UL,
            "Host TryNotifyCompletedFence tracks monotonic completed fence");
        assert(host.Tick(), "Host Tick succeeds");

        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            if (!host.PrepareEye(new IntPtr(0x2222), ref prep)) throw new Exception("Steady host PrepareEye failed");
            if (!host.BindEye(new IntPtr(0x3333), 0u, 2u, 15UL)) throw new Exception("Steady host BindEye failed");
            if (!host.TryNotifyCompletedFence(15UL, out remaining)) throw new Exception("Steady host Notify failed");
            if (!host.Tick()) throw new Exception("Steady host Tick failed");
        }
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L,
            "D3D12FoveatedVrsRuntimeHost steady-state Prepare/Bind/Notify/Tick allocates 0 B (got " + steadyAlloc + ")");

        // 4. UINT64_MAX refusal + failed-drain retry + clean teardown.
        int shutdownCallsBeforeMax = fake.ShutdownCalls;
        assert(!host.TryNotifyCompletedFence(ulong.MaxValue, out remaining),
            "Host TryNotifyCompletedFence rejects ulong.MaxValue");
        assert(!host.TryShutdown(ulong.MaxValue, "device_removed") &&
            host.Draining && !host.Stopped && fake.ShutdownCalls == shutdownCallsBeforeMax,
            "Host TryShutdown rejects ulong.MaxValue without calling native and latches Draining");

        fake.InFlight = 1UL;
        fake.ShutdownReturnStatus = D3D12FoveatedVrsBridge.StatusInFlightWork;
        assert(!host.TryShutdown("openxr_stop") && host.Draining && !host.Stopped,
            "Incomplete VRS drain latches Draining");
        assert(!host.PrepareEye(new IntPtr(0x2222), ref prep), "PrepareEye blocked while Draining");

        fake.ShutdownReturnStatus = D3D12FoveatedVrsBridge.StatusOk;
        assert(host.TryShutdown(20UL, "openxr_stop_retry") && !host.Draining && host.Stopped && !fake.Active,
            "Retry VRS TryShutdown succeeds and clears Draining");
        assert(host.TryShutdown("idempotent"), "Subsequent TryShutdown is an idempotent no-op");

        // 5. Startup post-init cleanup failure regression:
        //    Initialize succeeds -> diagnostics fail -> cleanup Shutdown fails ->
        //    TryStart returns a quiesced Draining host so ownership is never stranded,
        //    and a subsequent TryShutdown retry releases ownership cleanly!
        fake.ThrowMissingDiagnosticsExport = true;
        fake.ShutdownReturnStatus = D3D12FoveatedVrsBridge.StatusInFlightWork;
        var stranded = D3D12FoveatedVrsRuntimeHost.TryStart(true, validPrereqs, fake, logInfo, logWarning);
        assert(stranded != null && !stranded.Active && stranded.Draining && !stranded.Stopped,
            "Failed post-init cleanup returns a quiesced Draining host instead of stranding ownership");
        assert(!stranded.Tick() && !stranded.PrepareEye(new IntPtr(0x2222), ref prep),
            "Quiesced Draining host refuses Tick and PrepareEye");

        fake.ThrowMissingDiagnosticsExport = false;
        assert(D3D12FoveatedVrsRuntimeHost.TryStart(true, validPrereqs, fake, logInfo, logWarning) == null,
            "Second TryStart is refused while quiesced Draining host still owns native state");

        fake.ShutdownReturnStatus = D3D12FoveatedVrsBridge.StatusOk;
        assert(stranded.TryShutdown(0UL, "startup_cleanup_retry") && !stranded.Draining && stranded.Stopped,
            "Retry TryShutdown on quiesced Draining host succeeds and releases native ownership");

        var recovered = D3D12FoveatedVrsRuntimeHost.TryStart(true, validPrereqs, fake, logInfo, logWarning);
        assert(recovered != null && recovered.Active && !recovered.Draining,
            "New TryStart succeeds cleanly once quiesced Draining host releases ownership");
        assert(recovered.TryShutdown(0UL, "recovered_cleanup") && recovered.Stopped,
            "Recovered host shuts down cleanly");

        // 6. OpenVR route gate (TryStartForOpenVrRoute): 0 B disabled, D3D11 refusal,
        //    D3D12 missing-device refusal, and D3D12 active + retryable shutdown.
        int initBeforeOpenVr = fake.InitCalls;
        long openVrDisabledBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            if (D3D12FoveatedVrsRuntimeHost.TryStartForOpenVrRoute(false, true, new IntPtr(0x1111), 2u, fake, logInfo, logWarning) != null)
                throw new Exception("Disabled OpenVR VRS route must return null");
        }
        long openVrDisabledAlloc = GC.GetTotalAllocatedBytes(true) - openVrDisabledBefore;
        assert(openVrDisabledAlloc == 0L && fake.InitCalls == initBeforeOpenVr,
            "Disabled TryStartForOpenVrRoute allocates 0 B and makes zero native calls (got " + openVrDisabledAlloc + ")");

        assert(D3D12FoveatedVrsRuntimeHost.TryStartForOpenVrRoute(true, false, new IntPtr(0x1111), 2u, fake, logInfo, logWarning) == null &&
            warnings[warnings.Count - 1].Contains("reason=non_d3d12_graphics_api") &&
            fake.InitCalls == initBeforeOpenVr,
            "OpenVR D3D11 route refuses VRS with non_d3d12_graphics_api diagnostic and zero native calls");

        assert(D3D12FoveatedVrsRuntimeHost.TryStartForOpenVrRoute(true, true, IntPtr.Zero, 2u, fake, logInfo, logWarning) == null &&
            warnings[warnings.Count - 1].Contains("reason=missing_d3d12_device") &&
            fake.InitCalls == initBeforeOpenVr,
            "OpenVR D3D12 route without device pointer refuses VRS cleanly");

        var openVrHost = D3D12FoveatedVrsRuntimeHost.TryStartForOpenVrRoute(true, true, new IntPtr(0x1111), 2u, fake, logInfo, logWarning);
        assert(openVrHost != null && openVrHost.Active && !openVrHost.Draining,
            "OpenVR D3D12 route with valid device starts active VRS host");
        fake.InFlight = 1UL;
        fake.ShutdownReturnStatus = D3D12FoveatedVrsBridge.StatusInFlightWork;
        assert(!openVrHost.TryShutdown("component_disabled") && openVrHost.Draining && !openVrHost.Stopped,
            "OpenVR VRS host preserves Draining across failed OnDisable shutdown");
        fake.ShutdownReturnStatus = D3D12FoveatedVrsBridge.StatusOk;
        assert(openVrHost.TryShutdown("game_lifecycle_end") && !openVrHost.Draining && openVrHost.Stopped,
            "OpenVR VRS host retry succeeds on OnDestroy/StopOwnedWork");
    }

    private static void VerifyRealVrsDllExports(Action<bool, string> assert)
    {
        string dir = AppContext.BaseDirectory;
        string dllPath = null;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate = System.IO.Path.Combine(dir, "build", "UgevrD3D12FoveatedVrs.dll");
            if (System.IO.File.Exists(candidate))
            {
                dllPath = candidate;
                break;
            }
            var parent = System.IO.Directory.GetParent(dir);
            dir = parent != null ? parent.FullName : null;
        }
        if (dllPath == null) return;

        IntPtr handle;
        assert(NativeLibrary.TryLoad(dllPath, out handle) && handle != IntPtr.Zero,
            "NativeLibrary.TryLoad succeeded on built UgevrD3D12FoveatedVrs.dll");
        try
        {
            string[] expectedExports =
            {
                "UgevrVrs_GetAbiVersion",
                "UgevrVrs_Initialize",
                "UgevrVrs_PrepareEye",
                "UgevrVrs_BindEye",
                "UgevrVrs_NotifyCompletedFence",
                "UgevrVrs_DiscardPendingEyeUpload",
                "UgevrVrs_InvalidateEye",
                "UgevrVrs_Shutdown",
                "UgevrVrs_ReadDiagnostics",
            };
            foreach (string sym in expectedExports)
            {
                IntPtr addr;
                assert(NativeLibrary.TryGetExport(handle, sym, out addr) && addr != IntPtr.Zero,
                    "Real UgevrD3D12FoveatedVrs.dll exports " + sym);
            }
            Console.WriteLine("Real UgevrD3D12FoveatedVrs.dll export resolution: 9/9 verified");
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }
}
