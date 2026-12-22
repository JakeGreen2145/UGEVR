using System;
using System.Runtime.InteropServices;
using Ugevr;

static class OpenXrDepthMotionBridgeChecks
{
    private sealed class FakeDepthAbiTransport : IOpenXrDepthMotionAbiTransport
    {
        public bool ThrowMissingDll;
        public bool ThrowMissingDiagnosticsExport;
        public int InitReturnStatus = OpenXrDepthMotionBridge.StatusOk;
        public int ShutdownReturnStatus = OpenXrDepthMotionBridge.StatusOk;
        public int Init11Calls;
        public int Init12Calls;
        public int DiagCalls;
        public int ShutdownCalls;
        public uint ActiveBackend;

        public int IsEnvEnabled() { return 0; }

        public int InitializeD3D11(IntPtr d3d11Device, ref OpenXrDepthSubmitConfig config)
        {
            Init11Calls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (config.StructSize != 32u) return OpenXrDepthMotionBridge.StatusStructSizeMismatch;
            if (config.AbiVersion != OpenXrDepthMotionBridge.AbiVersion) return OpenXrDepthMotionBridge.StatusUnsupportedVersion;
            if (InitReturnStatus != OpenXrDepthMotionBridge.StatusOk) return InitReturnStatus;
            ActiveBackend = 1u;
            return OpenXrDepthMotionBridge.StatusOk;
        }

        public int InitializeD3D12(IntPtr d3d12Device, ref OpenXrDepthSubmitConfig config)
        {
            Init12Calls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (config.StructSize != 32u) return OpenXrDepthMotionBridge.StatusStructSizeMismatch;
            if (config.AbiVersion != OpenXrDepthMotionBridge.AbiVersion) return OpenXrDepthMotionBridge.StatusUnsupportedVersion;
            if (InitReturnStatus != OpenXrDepthMotionBridge.StatusOk) return InitReturnStatus;
            ActiveBackend = 2u;
            return OpenXrDepthMotionBridge.StatusOk;
        }

        public int ReadDiagnostics(ref OpenXrDepthSubmitDiagnostics diagnostics)
        {
            DiagCalls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (ThrowMissingDiagnosticsExport) throw new EntryPointNotFoundException("UgevrDepth_ReadDiagnostics");
            if (diagnostics.StructSize != 72u) return OpenXrDepthMotionBridge.StatusStructSizeMismatch;
            if (diagnostics.AbiVersion != OpenXrDepthMotionBridge.AbiVersion) return OpenXrDepthMotionBridge.StatusUnsupportedVersion;
            diagnostics.BackendApi = ActiveBackend;
            diagnostics.Active = ActiveBackend != 0u ? 1u : 0u;
            diagnostics.DepthActive = diagnostics.Active;
            diagnostics.FramesPrepared = (ulong)DiagCalls;
            return OpenXrDepthMotionBridge.StatusOk;
        }

        public int Shutdown(IntPtr d3d12SubmitQueue, uint timeoutMs)
        {
            ShutdownCalls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (ShutdownReturnStatus != OpenXrDepthMotionBridge.StatusOk) return ShutdownReturnStatus;
            ActiveBackend = 0u;
            return OpenXrDepthMotionBridge.StatusOk;
        }
    }

    public static void Run(Action<bool, string> assert)
    {
        // 1. Exact C-ABI struct-size parity with src/OpenXrDepthMotionAbi.h.
        assert(Marshal.SizeOf(typeof(OpenXrDepthSubmitConfig)) == 32, "OpenXrDepthSubmitConfig ABI size == 32");
        assert(Marshal.SizeOf(typeof(OpenXrDepthSubmitDiagnostics)) == 72, "OpenXrDepthSubmitDiagnostics ABI size == 72");

        // 2. Env opt-in defaults to OFF (fail-closed).
        string prior = Environment.GetEnvironmentVariable(OpenXrDepthMotionBridge.OptInEnvironmentKey);
        try
        {
            Environment.SetEnvironmentVariable(OpenXrDepthMotionBridge.OptInEnvironmentKey, null);
            assert(!OpenXrDepthMotionBridge.IsEnvOptInEnabled(), "Depth bridge env opt-in is OFF by default");
            Environment.SetEnvironmentVariable(OpenXrDepthMotionBridge.OptInEnvironmentKey, "1");
            assert(OpenXrDepthMotionBridge.IsEnvOptInEnabled(), "Depth bridge env opt-in activates on =1");
            Environment.SetEnvironmentVariable(OpenXrDepthMotionBridge.OptInEnvironmentKey, "0");
            assert(!OpenXrDepthMotionBridge.IsEnvOptInEnabled(), "Depth bridge env opt-in rejects =0");
        }
        finally
        {
            Environment.SetEnvironmentVariable(OpenXrDepthMotionBridge.OptInEnvironmentKey, prior);
        }

        // 3. Disabled bridge performs zero P/Invokes and 0 B allocations.
        var fake = new FakeDepthAbiTransport();
        var disabled = new OpenXrDepthMotionBridge(false, fake);
        var cfg = new OpenXrDepthSubmitConfig { Enabled = 1u, DepthExtensionEnabled = 1u };
        OpenXrDepthSubmitDiagnostics diag;
        assert(!disabled.Available, "Disabled depth bridge is unavailable");
        assert(!disabled.InitializeD3D11(IntPtr.Zero, ref cfg), "Disabled InitializeD3D11 fails closed");
        assert(!disabled.InitializeD3D12(IntPtr.Zero, ref cfg), "Disabled InitializeD3D12 fails closed");
        assert(!disabled.TryReadDiagnostics(out diag), "Disabled TryReadDiagnostics fails closed");
        assert(disabled.TryShutdown(IntPtr.Zero, 1000u), "Disabled TryShutdown is clean no-op");
        assert(fake.Init11Calls == 0 && fake.Init12Calls == 0 && fake.DiagCalls == 0 && fake.ShutdownCalls == 0,
            "Disabled depth bridge performs zero native calls");

        // 4. Opt-in bridge initializes D3D12, reads diagnostics with 0 B steady-state alloc,
        //    and supports retryable Shutdown() on DrainIncomplete (-5).
        var active = new OpenXrDepthMotionBridge(true, fake);
        assert(active.Available, "Opt-in depth bridge is available");
        assert(active.InitializeD3D12(new IntPtr(0x1234), ref cfg), "InitializeD3D12 succeeds");
        assert(active.TryReadDiagnostics(out diag) && diag.BackendApi == 2u && diag.Active == 1u,
            "ReadDiagnostics round-trips D3D12 active state");

        // 0 B steady-state allocation check across 500 diagnostics polls.
        long beforeBytes = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            active.TryReadDiagnostics(out diag);
        }
        long allocatedBytes = GC.GetTotalAllocatedBytes(true) - beforeBytes;
        assert(allocatedBytes == 0L,
            "OpenXrDepthMotionBridge.TryReadDiagnostics allocates 0 B in steady state (got " + allocatedBytes + ")");

        // Failed drain (-5) latches Draining == true, blocks re-init, and allows retry.
        fake.ShutdownReturnStatus = OpenXrDepthMotionBridge.StatusDrainIncomplete;
        assert(!active.TryShutdown(new IntPtr(0x9999), 500u), "DrainIncomplete returns false");
        assert(active.Draining && active.LastStatus == OpenXrDepthMotionBridge.StatusDrainIncomplete,
            "DrainIncomplete latches Draining state");
        assert(!active.InitializeD3D11(new IntPtr(0x1111), ref cfg), "Re-init blocked while Draining");

        fake.ShutdownReturnStatus = OpenXrDepthMotionBridge.StatusOk;
        assert(active.TryShutdown(new IntPtr(0x1234), 5000u), "Retry TryShutdown succeeds");
        assert(!active.Draining && fake.ActiveBackend == 0u, "Successful retry clears Draining and resets backend");

        // 5. ABI version mismatch error propagates cleanly without latching DLL missing.
        fake.InitReturnStatus = OpenXrDepthMotionBridge.StatusUnsupportedVersion;
        assert(!active.InitializeD3D11(new IntPtr(0x1111), ref cfg), "Unsupported version fails closed");
        assert(active.LastStatus == OpenXrDepthMotionBridge.StatusUnsupportedVersion && active.Available,
            "ABI version mismatch propagates status cleanly");
        fake.InitReturnStatus = OpenXrDepthMotionBridge.StatusOk;

        // 6. Missing ReadDiagnostics export does NOT block TryShutdown().
        assert(active.InitializeD3D12(new IntPtr(0x1234), ref cfg), "Re-init after clear succeeds");
        fake.ThrowMissingDiagnosticsExport = true;
        assert(!active.TryReadDiagnostics(out diag) && !active.Available, "Missing diagnostics export marks unavailable");
        assert(active.TryShutdown(new IntPtr(0x1234), 5000u) && fake.ActiveBackend == 0u,
            "TryShutdown still runs when ReadDiagnostics export is missing");
        fake.ThrowMissingDiagnosticsExport = false;

        // 7. Missing DLL fails closed with zero unhandled exceptions.
        var missing = new OpenXrDepthMotionBridge(true, fake);
        fake.ThrowMissingDll = true;
        assert(!missing.InitializeD3D12(new IntPtr(0x1234), ref cfg), "DllNotFoundException fails closed");
        assert(!missing.Available && missing.LastStatus == OpenXrDepthMotionBridge.StatusBridgeUnavailable,
            "Missing DLL latches unavailable status");
    }
}
