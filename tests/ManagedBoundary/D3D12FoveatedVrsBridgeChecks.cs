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
        assert(!bridge.TryShutdown(5UL) && bridge.Draining, "InFlightWork latches Draining");
        assert(!bridge.Initialize(new IntPtr(0x1111), ref cfg), "Re-init blocked while Draining");

        fake.ShutdownReturnStatus = D3D12FoveatedVrsBridge.StatusInternalError;
        assert(!bridge.TryShutdown(5UL) && bridge.Draining, "Non-InFlightWork error preserves Draining custody");

        fake.ShutdownReturnStatus = D3D12FoveatedVrsBridge.StatusOk;
        assert(bridge.TryShutdown(15UL) && !bridge.Draining && !fake.Active, "Retry TryShutdown succeeds and clears Draining");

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

        // 7. Real build/UgevrD3D12FoveatedVrs.dll 9/9 export-resolution verification.
        VerifyRealVrsDllExports(assert);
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
