using System;
using System.Runtime.InteropServices;
using Ugevr;

static class OpenXrDepthMotionBridgeChecks
{
    private sealed class FakeQueueLease : IDisposable
    {
        public int DisposeCount;
        public void Dispose() { DisposeCount++; }
    }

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
        public int DiscoverCalls;
        public int SessionBind11Calls;
        public int SessionBind12Calls;
        public int Assemble11Calls;
        public int Assemble12Calls;
        public int SessionDiagCalls;
        public int SessionShutdownCalls;
        public IntPtr LastShutdownQueue;
        public IntPtr LastSessionShutdownQueue;
        public IntPtr AttachedViewsPtr;
        public int SessionShutdownReturnStatus = OpenXrDepthMotionBridge.StatusOk;
        public uint ActiveBackend;
        public uint SessionActiveBackend;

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
            LastShutdownQueue = d3d12SubmitQueue;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (ShutdownReturnStatus != OpenXrDepthMotionBridge.StatusOk) return ShutdownReturnStatus;
            ActiveBackend = 0u;
            return OpenXrDepthMotionBridge.StatusOk;
        }

        public int DiscoverExtensions(IntPtr xrExtensionProperties, uint propertyCount, ref OpenXrDepthExtensionSupport outSupport)
        {
            DiscoverCalls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (outSupport.StructSize != 16u) return OpenXrDepthMotionBridge.StatusStructSizeMismatch;
            if (outSupport.AbiVersion != OpenXrDepthMotionBridge.AbiVersion) return OpenXrDepthMotionBridge.StatusUnsupportedVersion;
            outSupport.DepthSupported = propertyCount > 0u ? 1u : 0u;
            outSupport.SpaceWarpSupported = propertyCount > 1u ? 1u : 0u;
            return OpenXrDepthMotionBridge.StatusOk;
        }

        public int SessionBindD3D11(IntPtr d3d11Device, ref OpenXrDepthSessionBinding binding)
        {
            SessionBind11Calls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (binding.StructSize != 56u) return OpenXrDepthMotionBridge.StatusStructSizeMismatch;
            if (binding.AbiVersion != OpenXrDepthMotionBridge.AbiVersion) return OpenXrDepthMotionBridge.StatusUnsupportedVersion;
            SessionActiveBackend = binding.OptInEnabled != 0u && binding.DepthExtensionEnabled != 0u ? 1u : 0u;
            return OpenXrDepthMotionBridge.StatusOk;
        }

        public int SessionBindD3D12(IntPtr d3d12Device, IntPtr d3d12SubmitQueue, ref OpenXrDepthSessionBinding binding)
        {
            SessionBind12Calls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (binding.StructSize != 56u) return OpenXrDepthMotionBridge.StatusStructSizeMismatch;
            if (binding.AbiVersion != OpenXrDepthMotionBridge.AbiVersion) return OpenXrDepthMotionBridge.StatusUnsupportedVersion;
            SessionActiveBackend = binding.OptInEnabled != 0u && binding.DepthExtensionEnabled != 0u ? 2u : 0u;
            return OpenXrDepthMotionBridge.StatusOk;
        }

        public int SessionAssembleD3D11Layers(ref OpenXrDepthD3D11AssembleInput input, IntPtr projectionViews2, ref OpenXrDepthAttachResult outResult)
        {
            Assemble11Calls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (input.StructSize != 184u || outResult.StructSize != 16u) return OpenXrDepthMotionBridge.StatusStructSizeMismatch;
            if (input.AbiVersion != OpenXrDepthMotionBridge.AbiVersion || outResult.AbiVersion != OpenXrDepthMotionBridge.AbiVersion)
                return OpenXrDepthMotionBridge.StatusUnsupportedVersion;
            bool ok = SessionActiveBackend == 1u && input.ActiveSession != 0UL && input.PredictedDisplayTime > 0L;
            outResult.DepthAttached = ok ? 1u : 0u;
            outResult.SpaceWarpAttached = ok ? 1u : 0u;
            if (ok) AttachedViewsPtr = projectionViews2;
            else if (AttachedViewsPtr == projectionViews2) AttachedViewsPtr = IntPtr.Zero;
            return ok ? OpenXrDepthMotionBridge.StatusOk : OpenXrDepthMotionBridge.StatusNotReady;
        }

        public int SessionAssembleD3D12Layers(ulong activeSession, ulong frameGeneration, ulong frameNumber, long displayTime, IntPtr projectionViews2, ref OpenXrDepthAttachResult outResult)
        {
            Assemble12Calls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (outResult.StructSize != 16u) return OpenXrDepthMotionBridge.StatusStructSizeMismatch;
            if (outResult.AbiVersion != OpenXrDepthMotionBridge.AbiVersion) return OpenXrDepthMotionBridge.StatusUnsupportedVersion;
            bool ok = SessionActiveBackend == 2u && activeSession != 0UL && displayTime > 0L;
            outResult.DepthAttached = ok ? 1u : 0u;
            outResult.SpaceWarpAttached = ok ? 1u : 0u;
            if (ok) AttachedViewsPtr = projectionViews2;
            else if (AttachedViewsPtr == projectionViews2) AttachedViewsPtr = IntPtr.Zero;
            return ok ? OpenXrDepthMotionBridge.StatusOk : OpenXrDepthMotionBridge.StatusNotReady;
        }

        public int SessionReadDiagnostics(ref OpenXrDepthSubmitDiagnostics diagnostics)
        {
            SessionDiagCalls++;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (ThrowMissingDiagnosticsExport) throw new EntryPointNotFoundException("UgevrDepth_SessionReadDiagnostics");
            if (diagnostics.StructSize != 72u) return OpenXrDepthMotionBridge.StatusStructSizeMismatch;
            if (diagnostics.AbiVersion != OpenXrDepthMotionBridge.AbiVersion) return OpenXrDepthMotionBridge.StatusUnsupportedVersion;
            diagnostics.BackendApi = SessionActiveBackend;
            diagnostics.Active = SessionActiveBackend != 0u ? 1u : 0u;
            diagnostics.DepthActive = diagnostics.Active;
            diagnostics.FramesPrepared = (ulong)(Assemble11Calls + Assemble12Calls);
            return OpenXrDepthMotionBridge.StatusOk;
        }

        public int SessionShutdown(IntPtr d3d12SubmitQueueOverride, uint timeoutMs)
        {
            SessionShutdownCalls++;
            LastSessionShutdownQueue = d3d12SubmitQueueOverride;
            if (ThrowMissingDll) throw new DllNotFoundException("missing");
            if (SessionShutdownReturnStatus != OpenXrDepthMotionBridge.StatusOk) return SessionShutdownReturnStatus;
            SessionActiveBackend = 0u;
            return OpenXrDepthMotionBridge.StatusOk;
        }
    }

    public static void Run(Action<bool, string> assert)
    {
        // 1. Exact C-ABI struct-size parity with src/OpenXrDepthMotionAbi.h.
        assert(Marshal.SizeOf(typeof(OpenXrDepthSubmitConfig)) == 32, "OpenXrDepthSubmitConfig ABI size == 32");
        assert(Marshal.SizeOf(typeof(OpenXrDepthSubmitDiagnostics)) == 72, "OpenXrDepthSubmitDiagnostics ABI size == 72");
        assert(Marshal.SizeOf(typeof(OpenXrDepthExtensionSupport)) == 16, "OpenXrDepthExtensionSupport ABI size == 16");
        assert(Marshal.SizeOf(typeof(OpenXrDepthSessionBinding)) == 56, "OpenXrDepthSessionBinding ABI size == 56");
        assert(Marshal.SizeOf(typeof(OpenXrDepthAttachResult)) == 16, "OpenXrDepthAttachResult ABI size == 16");
        assert(Marshal.SizeOf(typeof(OpenXrDepthD3D11AssembleInput)) == 184, "OpenXrDepthD3D11AssembleInput ABI size == 184");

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
        fake.ThrowMissingDll = false;

        RunRuntimeHostChecks(assert);
        RunSessionAbiBridgeChecks(assert);
        RunSessionRuntimeHostChecks(assert);
        RunRealDllExportResolutionChecks(assert);
    }

    private static void RunSessionRuntimeHostChecks(Action<bool, string> assert)
    {
        var fake = new FakeDepthAbiTransport();
        var infos = new System.Collections.Generic.List<string>();
        var warnings = new System.Collections.Generic.List<string>();
        Action<string> logInfo = msg => infos.Add(msg);
        Action<string> logWarning = msg => warnings.Add(msg);

        var validD3D11 = new OpenXrDepthMotionPrerequisites
        {
            BackendApi = OpenXrDepthBackendApi.D3D11,
            NativeDevice = new IntPtr(0x1111),
            DepthExtensionEnabled = true,
            SpaceWarpExtensionEnabled = true,
            ExpectedWidth = 1920u,
            ExpectedHeight = 1080u,
            MinSceneDrawCalls = 2u,
            XrSession = 0xA110UL,
            DepthSwapchain = 0xD110UL,
            MotionSwapchain = 0xE110UL,
        };

        // 1. Disabled TryDiscoverExtensions & TryStartSession allocate 0 B and perform 0 P/Invokes.
        OpenXrDepthExtensionSupport sup;
        long disabledBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            if (OpenXrDepthMotionRuntimeHost.TryDiscoverExtensions(false, IntPtr.Zero, 0u, fake, out sup))
                throw new Exception("Disabled TryDiscoverExtensions must return false");
            if (OpenXrDepthMotionRuntimeHost.TryStartSession(false, validD3D11, fake, logInfo, logWarning) != null)
                throw new Exception("Disabled TryStartSession must return null");
        }
        long disabledAlloc = GC.GetTotalAllocatedBytes(true) - disabledBefore;
        assert(disabledAlloc == 0L, "Disabled session host startup/discover allocates 0 B (got " + disabledAlloc + ")");
        assert(fake.DiscoverCalls == 0 && fake.SessionBind11Calls == 0 && fake.SessionBind12Calls == 0,
            "Disabled session host startup/discover performs zero P/Invokes");

        // 2. Opt-in discovery + missing-prerequisite refusals (depth ext, session, swapchain, D3D12 queue/lease).
        assert(OpenXrDepthMotionRuntimeHost.TryDiscoverExtensions(true, new IntPtr(0x100), 2u, fake, out sup) &&
            sup.DepthSupported == 1u && sup.SpaceWarpSupported == 1u,
            "Opt-in TryDiscoverExtensions discovers depth + SpaceWarp");

        var noDepthExt = validD3D11;
        noDepthExt.DepthExtensionEnabled = false;
        assert(OpenXrDepthMotionRuntimeHost.TryStartSession(true, noDepthExt, fake, logInfo, logWarning) == null &&
            warnings[warnings.Count - 1].Contains("reason=missing_depth_extension"),
            "TryStartSession refuses absent depth extension");

        var noSession = validD3D11;
        noSession.XrSession = 0UL;
        assert(OpenXrDepthMotionRuntimeHost.TryStartSession(true, noSession, fake, logInfo, logWarning) == null &&
            warnings[warnings.Count - 1].Contains("reason=missing_xr_session"),
            "TryStartSession refuses missing XrSession");

        var noSwapchain = validD3D11;
        noSwapchain.DepthSwapchain = 0UL;
        assert(OpenXrDepthMotionRuntimeHost.TryStartSession(true, noSwapchain, fake, logInfo, logWarning) == null &&
            warnings[warnings.Count - 1].Contains("reason=missing_depth_swapchain"),
            "TryStartSession refuses missing DepthSwapchain");
        assert(fake.SessionBind11Calls == 0 && fake.SessionBind12Calls == 0,
            "Prerequisite refusals make zero native bind calls");

        // 3. D3D11 session bind + 0 B steady-state AssembleD3D11Layers & Tick + inactive detach + shutdown.
        var host11 = OpenXrDepthMotionRuntimeHost.TryStartSession(true, validD3D11, fake, logInfo, logWarning);
        assert(host11 != null && host11.Active && host11.SessionMode, "D3D11 TryStartSession succeeds");

        var in11 = new OpenXrDepthD3D11AssembleInput { ActiveSession = 0xA110UL, PredictedDisplayTime = 123456L };
        OpenXrDepthAttachResult attach;
        assert(host11.TryAssembleD3D11Layers(ref in11, new IntPtr(0x200), out attach) &&
            attach.DepthAttached == 1u && attach.SpaceWarpAttached == 1u,
            "D3D11 host TryAssembleD3D11Layers attaches depth + SpaceWarp");
        assert(host11.Tick(), "D3D11 session host Tick succeeds");

        long steady11Before = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            if (!host11.TryAssembleD3D11Layers(ref in11, new IntPtr(0x200), out attach))
                throw new Exception("Steady-state D3D11 host assemble failed");
            if (!host11.Tick())
                throw new Exception("Steady-state D3D11 host Tick failed");
        }
        long steady11Alloc = GC.GetTotalAllocatedBytes(true) - steady11Before;
        assert(steady11Alloc == 0L,
            "D3D11 session host steady-state assemble + Tick allocates 0 B (got " + steady11Alloc + ")");

        assert(host11.TryShutdown(1000u, "session_stop") && host11.Stopped && !host11.Active,
            "D3D11 session host clean shutdown succeeds");
        int assemble11BeforeDetach = fake.Assemble11Calls;
        assert(!host11.TryAssembleD3D11Layers(ref in11, new IntPtr(0x200), out attach) &&
            fake.Assemble11Calls == assemble11BeforeDetach + 1,
            "Inactive D3D11 host delegates with invalid session to unlink stale nodes on reused views");

        // 4. D3D12 session bind + 0 B steady-state AssembleD3D12Layers + retryable shutdown preserving queue lease.
        var queue = new IntPtr(0xD120);
        var lease = new FakeQueueLease();
        var validD3D12 = validD3D11;
        validD3D12.BackendApi = OpenXrDepthBackendApi.D3D12;
        validD3D12.NativeDevice = new IntPtr(0x2222);
        validD3D12.D3D12SubmitQueue = queue;
        validD3D12.D3D12SubmitQueueLease = lease;

        var host12 = OpenXrDepthMotionRuntimeHost.TryStartSession(true, validD3D12, fake, logInfo, logWarning);
        assert(host12 != null && host12.Active && host12.SessionMode &&
            host12.RetainedD3D12SubmitQueue == queue && host12.HasRetainedD3D12QueueLease &&
            lease.DisposeCount == 0,
            "D3D12 TryStartSession succeeds and retains queue + lease");

        assert(host12.TryAssembleD3D12Layers(0xA110UL, 1UL, 1UL, 654321L, new IntPtr(0x300), out attach) &&
            attach.DepthAttached == 1u && attach.SpaceWarpAttached == 1u,
            "D3D12 host TryAssembleD3D12Layers attaches depth + SpaceWarp");

        long steady12Before = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            if (!host12.TryAssembleD3D12Layers(0xA110UL, 1UL, (ulong)(i + 2), 654321L, new IntPtr(0x300), out attach))
                throw new Exception("Steady-state D3D12 host assemble failed");
            if (!host12.Tick())
                throw new Exception("Steady-state D3D12 host Tick failed");
        }
        long steady12Alloc = GC.GetTotalAllocatedBytes(true) - steady12Before;
        assert(steady12Alloc == 0L,
            "D3D12 session host steady-state assemble + Tick allocates 0 B (got " + steady12Alloc + ")");

        fake.SessionShutdownReturnStatus = OpenXrDepthMotionBridge.StatusDrainIncomplete;
        assert(!host12.TryShutdown(500u, "session_stop_d3d12") && host12.Draining && !host12.Stopped &&
            fake.LastSessionShutdownQueue == queue && host12.HasRetainedD3D12QueueLease && lease.DisposeCount == 0,
            "Failed D3D12 session host shutdown preserves Draining and queue lease");

        // Regression: after an incomplete drain (SessionDraining == true), a refused frame
        // reusing the exact same projectionViews2 MUST still detach stale provider nodes!
        assert(fake.AttachedViewsPtr == new IntPtr(0x300),
            "Projection views still have stale nodes attached immediately after incomplete drain");
        int assemble12BeforeDrainingDetach = fake.Assemble12Calls;
        assert(!host12.TryAssembleD3D12Layers(0xA110UL, 1UL, 999UL, 654321L, new IntPtr(0x300), out attach) &&
            fake.Assemble12Calls == assemble12BeforeDrainingDetach + 1 &&
            fake.AttachedViewsPtr == IntPtr.Zero &&
            host12.Draining && host12.HasRetainedD3D12QueueLease && lease.DisposeCount == 0,
            "Refused frame while Draining detaches stale projection nodes without releasing queue lease");

        fake.SessionShutdownReturnStatus = OpenXrDepthMotionBridge.StatusOk;
        fake.LastSessionShutdownQueue = IntPtr.Zero;
        assert(host12.TryShutdown(5000u, "session_stop_d3d12_retry") && host12.Stopped && !host12.Draining &&
            fake.LastSessionShutdownQueue == queue && !host12.HasRetainedD3D12QueueLease && lease.DisposeCount == 1,
            "Successful D3D12 session host shutdown retry disposes queue lease exactly once");
    }

    private static void RunSessionAbiBridgeChecks(Action<bool, string> assert)
    {
        var fake = new FakeDepthAbiTransport();

        // Disabled bridge performs zero P/Invokes and allocates 0 B across session methods.
        var disabled = new OpenXrDepthMotionBridge(false, fake);
        var bind = new OpenXrDepthSessionBinding
        {
            OptInEnabled = 1u,
            DepthExtensionEnabled = 1u,
            SpaceWarpExtensionEnabled = 1u,
            XrSession = 0xA110UL,
            DepthSwapchain = 0xD110UL,
            MotionSwapchain = 0xE110UL,
        };
        var in11 = new OpenXrDepthD3D11AssembleInput { ActiveSession = 0xA110UL, PredictedDisplayTime = 123456L };
        OpenXrDepthExtensionSupport sup;
        OpenXrDepthAttachResult attach;
        OpenXrDepthSubmitDiagnostics sDiag;

        long disabledAllocBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            if (disabled.TryDiscoverExtensions(IntPtr.Zero, 0u, out sup)) throw new Exception("Disabled discover must fail closed");
            if (disabled.SessionBindD3D11(IntPtr.Zero, ref bind)) throw new Exception("Disabled bind11 must fail closed");
            if (disabled.TrySessionAssembleD3D11Layers(ref in11, IntPtr.Zero, out attach)) throw new Exception("Disabled assemble11 must fail closed");
            if (disabled.TrySessionAssembleD3D12Layers(1UL, 1UL, 1UL, 1L, IntPtr.Zero, out attach)) throw new Exception("Disabled assemble12 must fail closed");
            if (disabled.TrySessionReadDiagnostics(out sDiag)) throw new Exception("Disabled session diag must fail closed");
            if (!disabled.TrySessionShutdown(1000u)) throw new Exception("Disabled session shutdown must be clean no-op");
        }
        long disabledAlloc = GC.GetTotalAllocatedBytes(true) - disabledAllocBefore;
        assert(disabledAlloc == 0L,
            "Disabled session ABI calls allocate 0 B (got " + disabledAlloc + ")");
        assert(fake.DiscoverCalls == 0 && fake.SessionBind11Calls == 0 && fake.SessionBind12Calls == 0 &&
            fake.Assemble11Calls == 0 && fake.Assemble12Calls == 0 && fake.SessionDiagCalls == 0 &&
            fake.SessionShutdownCalls == 0,
            "Disabled session ABI calls make zero native invocations");

        // Enabled bridge: extension discovery + D3D11 bind + 0 B steady-state assemble/diagnostics.
        var bridge = new OpenXrDepthMotionBridge(true, fake);
        assert(bridge.TryDiscoverExtensions(new IntPtr(0x100), 2u, out sup) &&
            sup.DepthSupported == 1u && sup.SpaceWarpSupported == 1u,
            "TryDiscoverExtensions round-trips depth + SpaceWarp");
        assert(bridge.SessionBindD3D11(new IntPtr(0x1111), ref bind), "SessionBindD3D11 succeeds");
        assert(bridge.TrySessionAssembleD3D11Layers(ref in11, new IntPtr(0x200), out attach) &&
            attach.DepthAttached == 1u && attach.SpaceWarpAttached == 1u,
            "TrySessionAssembleD3D11Layers attaches depth + SpaceWarp");

        long steadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            if (!bridge.TrySessionAssembleD3D11Layers(ref in11, new IntPtr(0x200), out attach))
                throw new Exception("Steady-state D3D11 assemble failed");
            if (!bridge.TrySessionReadDiagnostics(out sDiag))
                throw new Exception("Steady-state session diagnostics failed");
        }
        long steadyAlloc = GC.GetTotalAllocatedBytes(true) - steadyBefore;
        assert(steadyAlloc == 0L,
            "SessionAssembleD3D11Layers + SessionReadDiagnostics allocate 0 B in steady state (got " + steadyAlloc + ")");
        assert(bridge.TrySessionShutdown(1000u), "D3D11 SessionShutdown succeeds");

        // D3D12 session bind requires non-zero queue + custody lease and retains both across failed shutdown retries!
        var queue = new IntPtr(0xD120);
        assert(!bridge.SessionBindD3D12(new IntPtr(0x2222), IntPtr.Zero, new FakeQueueLease(), ref bind) &&
            bridge.LastStatus == OpenXrDepthMotionBridge.StatusInvalidArgument,
            "SessionBindD3D12 refuses null queue");
        assert(!bridge.SessionBindD3D12(new IntPtr(0x2222), queue, null, ref bind) &&
            bridge.LastStatus == OpenXrDepthMotionBridge.StatusInvalidArgument,
            "SessionBindD3D12 refuses missing queue custody lease");

        var lease = new FakeQueueLease();
        assert(bridge.SessionBindD3D12(new IntPtr(0x2222), queue, lease, ref bind) &&
            bridge.RetainedSessionD3D12Queue == queue && bridge.HasRetainedSessionD3D12QueueLease &&
            lease.DisposeCount == 0,
            "SessionBindD3D12 retains submit queue + custody lease");

        // Rebinding with the exact same lease instance MUST NOT dispose the active lease!
        assert(bridge.SessionBindD3D12(new IntPtr(0x2222), queue, lease, ref bind) &&
            bridge.RetainedSessionD3D12Queue == queue && bridge.HasRetainedSessionD3D12QueueLease &&
            lease.DisposeCount == 0,
            "Rebinding SessionBindD3D12 with the same lease instance preserves it without disposing");

        // 0 B steady-state D3D12 layer assembly.
        assert(bridge.TrySessionAssembleD3D12Layers(0xA110UL, 1UL, 1UL, 654321L, new IntPtr(0x300), out attach) &&
            attach.DepthAttached == 1u && attach.SpaceWarpAttached == 1u,
            "TrySessionAssembleD3D12Layers attaches depth + SpaceWarp");
        long d3d12SteadyBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            if (!bridge.TrySessionAssembleD3D12Layers(0xA110UL, 1UL, (ulong)(i + 2), 654321L, new IntPtr(0x300), out attach))
                throw new Exception("Steady-state D3D12 assemble failed");
        }
        long d3d12SteadyAlloc = GC.GetTotalAllocatedBytes(true) - d3d12SteadyBefore;
        assert(d3d12SteadyAlloc == 0L,
            "TrySessionAssembleD3D12Layers allocates 0 B in steady state (got " + d3d12SteadyAlloc + ")");

        // Failed session shutdown (both DrainIncomplete and non-DrainIncomplete errors) preserves queue + lease.
        fake.SessionShutdownReturnStatus = OpenXrDepthMotionBridge.StatusDrainIncomplete;
        assert(!bridge.TrySessionShutdown(500u) && bridge.SessionDraining &&
            fake.LastSessionShutdownQueue == queue && lease.DisposeCount == 0,
            "Incomplete session drain retains D3D12 queue + lease and passes retained queue");

        fake.SessionShutdownReturnStatus = OpenXrDepthMotionBridge.StatusInternalError;
        fake.LastSessionShutdownQueue = IntPtr.Zero;
        assert(!bridge.TrySessionShutdown(IntPtr.Zero, 500u) && bridge.SessionDraining &&
            fake.LastSessionShutdownQueue == queue && lease.DisposeCount == 0,
            "Non-DrainIncomplete session shutdown failure preserves D3D12 queue + lease and substitutes retained queue");

        fake.SessionShutdownReturnStatus = OpenXrDepthMotionBridge.StatusOk;
        fake.LastSessionShutdownQueue = IntPtr.Zero;
        assert(bridge.TrySessionShutdown(5000u) && !bridge.SessionDraining &&
            fake.LastSessionShutdownQueue == queue &&
            bridge.RetainedSessionD3D12Queue == IntPtr.Zero &&
            !bridge.HasRetainedSessionD3D12QueueLease &&
            lease.DisposeCount == 1,
            "Successful session shutdown retry disposes queue lease exactly once");
    }

    private static void RunRealDllExportResolutionChecks(Action<bool, string> assert)
    {
        // Locate build\UgevrOpenXrDepthMotion.dll relative to the repository root when built by Build-Prototype.ps1.
        string dir = AppContext.BaseDirectory;
        string dllPath = null;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate = System.IO.Path.Combine(dir, "build", "UgevrOpenXrDepthMotion.dll");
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
            "NativeLibrary.TryLoad succeeded on built UgevrOpenXrDepthMotion.dll");
        try
        {
            string[] expectedExports =
            {
                "UgevrDepth_IsEnvEnabled",
                "UgevrDepth_InitializeD3D11",
                "UgevrDepth_InitializeD3D12",
                "UgevrDepth_ReadDiagnostics",
                "UgevrDepth_Shutdown",
                "UgevrDepth_DiscoverExtensions",
                "UgevrDepth_SessionBindD3D11",
                "UgevrDepth_SessionBindD3D12",
                "UgevrDepth_SessionAssembleD3D11Layers",
                "UgevrDepth_SessionAssembleD3D12Layers",
                "UgevrDepth_SessionReadDiagnostics",
                "UgevrDepth_SessionShutdown",
            };
            foreach (string sym in expectedExports)
            {
                IntPtr addr;
                assert(NativeLibrary.TryGetExport(handle, sym, out addr) && addr != IntPtr.Zero,
                    "Real UgevrOpenXrDepthMotion.dll exports " + sym);
            }
            Console.WriteLine("Real UgevrOpenXrDepthMotion.dll export resolution: 12/12 verified");
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    private static void RunRuntimeHostChecks(Action<bool, string> assert)
    {
        var fake = new FakeDepthAbiTransport();
        var infos = new System.Collections.Generic.List<string>();
        var warnings = new System.Collections.Generic.List<string>();
        Action<string> logInfo = msg => infos.Add(msg);
        Action<string> logWarning = msg => warnings.Add(msg);

        var validD3D11 = new OpenXrDepthMotionPrerequisites
        {
            BackendApi = OpenXrDepthBackendApi.D3D11,
            NativeDevice = new IntPtr(0x1111),
            DepthExtensionEnabled = true,
            SpaceWarpExtensionEnabled = true,
            ExpectedWidth = 1920u,
            ExpectedHeight = 1080u,
            MinSceneDrawCalls = 2u,
        };

        // 8. Disabled runtime host performs zero P/Invokes and allocates 0 B.
        long disabledAllocBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            var none = OpenXrDepthMotionRuntimeHost.TryStart(false, validD3D11, fake, logInfo, logWarning);
            if (none != null) throw new Exception("Disabled runtime host must return null");
        }
        long disabledAlloc = GC.GetTotalAllocatedBytes(true) - disabledAllocBefore;
        assert(disabledAlloc == 0L,
            "Disabled OpenXrDepthMotionRuntimeHost.TryStart allocates 0 B (got " + disabledAlloc + ")");
        assert(fake.Init11Calls == 0 && fake.Init12Calls == 0 && fake.DiagCalls == 0 && fake.ShutdownCalls == 0,
            "Disabled OpenXrDepthMotionRuntimeHost performs zero P/Invokes");
        assert(infos.Count == 0 && warnings.Count == 0, "Disabled runtime host emits no logs");

        // 9. Missing prerequisites fail closed with explicit diagnostics and zero P/Invokes.
        var noDepthExt = validD3D11;
        noDepthExt.DepthExtensionEnabled = false;
        assert(OpenXrDepthMotionRuntimeHost.TryStart(true, noDepthExt, fake, logInfo, logWarning) == null,
            "Missing depth extension refuses startup");
        assert(warnings.Count == 1 && warnings[0].Contains("reason=missing_depth_extension"),
            "Missing depth extension emits clear diagnostic");

        var noDevice = validD3D11;
        noDevice.NativeDevice = IntPtr.Zero;
        assert(OpenXrDepthMotionRuntimeHost.TryStart(true, noDevice, fake, logInfo, logWarning) == null,
            "Missing native device refuses startup");
        assert(warnings.Count == 2 && warnings[1].Contains("reason=missing_native_device"),
            "Missing native device emits clear diagnostic");

        var badBackend = validD3D11;
        badBackend.BackendApi = OpenXrDepthBackendApi.Unknown;
        assert(OpenXrDepthMotionRuntimeHost.TryStart(true, badBackend, fake, logInfo, logWarning) == null,
            "Unknown backend refuses startup");
        assert(warnings.Count == 3 && warnings[2].Contains("reason=unsupported_backend"),
            "Unknown backend emits clear diagnostic");
        assert(fake.Init11Calls == 0 && fake.Init12Calls == 0,
            "Prerequisite refusals make zero native calls");

        // 10. Missing DLL fails closed cleanly with bridge_unavailable diagnostic.
        fake.ThrowMissingDll = true;
        assert(OpenXrDepthMotionRuntimeHost.TryStart(true, validD3D11, fake, logInfo, logWarning) == null,
            "Missing DLL refuses runtime host startup");
        assert(warnings.Count == 4 && warnings[3].Contains("reason=bridge_unavailable"),
            "Missing DLL emits bridge_unavailable diagnostic");
        fake.ThrowMissingDll = false;

        // 11. D3D12 requires a non-null submit queue AND explicit owner custody lease at startup,
        //     retains both across ANY failed shutdown (DrainIncomplete or non-DrainIncomplete errors),
        //     never passes IntPtr.Zero on D3D12, and disposes the queue lease ONLY after proven drain.
        var missingQueueD3D12 = validD3D11;
        missingQueueD3D12.BackendApi = OpenXrDepthBackendApi.D3D12;
        missingQueueD3D12.NativeDevice = new IntPtr(0x2222);
        missingQueueD3D12.D3D12SubmitQueue = IntPtr.Zero;
        missingQueueD3D12.D3D12SubmitQueueLease = null;
        int init12Before = fake.Init12Calls;
        assert(OpenXrDepthMotionRuntimeHost.TryStart(true, missingQueueD3D12, fake, logInfo, logWarning) == null,
            "D3D12 without submit queue refuses startup");
        assert(fake.Init12Calls == init12Before &&
            warnings[warnings.Count - 1].Contains("reason=missing_d3d12_submit_queue"),
            "Missing D3D12 submit queue emits clear diagnostic with zero native calls");

        var boundQueue = new IntPtr(0x2220);
        var missingLeaseD3D12 = missingQueueD3D12;
        missingLeaseD3D12.D3D12SubmitQueue = boundQueue;
        missingLeaseD3D12.D3D12SubmitQueueLease = null;
        assert(OpenXrDepthMotionRuntimeHost.TryStart(true, missingLeaseD3D12, fake, logInfo, logWarning) == null,
            "D3D12 without submit queue lease refuses startup");
        assert(fake.Init12Calls == init12Before &&
            warnings[warnings.Count - 1].Contains("reason=missing_d3d12_submit_queue_lease"),
            "Missing D3D12 submit queue lease emits clear diagnostic with zero native calls");

        var queueLease = new FakeQueueLease();
        var validD3D12 = missingLeaseD3D12;
        validD3D12.D3D12SubmitQueueLease = queueLease;
        var host = OpenXrDepthMotionRuntimeHost.TryStart(true, validD3D12, fake, logInfo, logWarning);
        assert(host != null && host.Active && !host.Draining && !host.Stopped &&
            host.RetainedD3D12SubmitQueue == boundQueue && host.HasRetainedD3D12QueueLease &&
            queueLease.DisposeCount == 0,
            "Valid D3D12 opt-in starts runtime host and retains submit queue + lease");
        assert(infos.Count == 1 && infos[0].Contains("OPENXR_DEPTH_SUBMIT_ENABLED"),
            "Startup logs OPENXR_DEPTH_SUBMIT_ENABLED");

        // Warm one tick, then assert 0 B across 500 steady-state ticks.
        assert(host.Tick(), "Initial Tick succeeds");
        long tickAllocBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            if (!host.Tick()) throw new Exception("Steady-state Tick failed");
        }
        long tickAlloc = GC.GetTotalAllocatedBytes(true) - tickAllocBefore;
        assert(tickAlloc == 0L,
            "OpenXrDepthMotionRuntimeHost.Tick allocates 0 B in steady state (got " + tickAlloc + ")");
        assert(host.LastDiagnostics.BackendApi == 2u && host.LastDiagnostics.FramesPrepared >= 501UL,
            "Tick updates cached diagnostics without allocating");

        // Failed drain (-5) passes retained submit queue, keeps Draining == true and queue lease alive,
        // even when caller passes IntPtr.Zero on retry.
        fake.ShutdownReturnStatus = OpenXrDepthMotionBridge.StatusDrainIncomplete;
        assert(!host.TryShutdown(500u, "openxr_stop"),
            "Incomplete drain returns false");
        assert(fake.LastShutdownQueue == boundQueue && queueLease.DisposeCount == 0,
            "D3D12 TryShutdown passes retained submit queue and does NOT release lease while incomplete");
        assert(!host.Active && host.Draining && !host.Stopped &&
            host.RetainedD3D12SubmitQueue == boundQueue && host.HasRetainedD3D12QueueLease,
            "Incomplete drain quiesces Active, latches Draining, and keeps submit queue + lease retained");
        assert(!host.Tick(), "Tick is a no-op while Draining");

        fake.LastShutdownQueue = IntPtr.Zero;
        assert(!host.TryShutdown(IntPtr.Zero, 500u, "openxr_stop_zero_arg"),
            "Incomplete drain retry with IntPtr.Zero still returns false");
        assert(fake.LastShutdownQueue == boundQueue && host.RetainedD3D12SubmitQueue == boundQueue &&
            queueLease.DisposeCount == 0,
            "D3D12 TryShutdown substitutes retained submit queue instead of passing IntPtr.Zero");

        // Non-DrainIncomplete shutdown failure (e.g. StatusInternalError = -6) while native backend
        // is still active MUST ALSO preserve queue custody, lease, and retryable Draining state!
        fake.ShutdownReturnStatus = OpenXrDepthMotionBridge.StatusInternalError;
        fake.LastShutdownQueue = IntPtr.Zero;
        assert(!host.TryShutdown(500u, "openxr_stop_internal_error"),
            "Non-DrainIncomplete shutdown failure returns false when native backend is not proven idle");
        assert(fake.LastShutdownQueue == boundQueue && host.Draining && !host.Stopped &&
            host.RetainedD3D12SubmitQueue == boundQueue && host.HasRetainedD3D12QueueLease &&
            queueLease.DisposeCount == 0,
            "Non-DrainIncomplete shutdown failure preserves queue custody, lease, and Draining retry state");

        // Subsequent retry succeeds: clears Draining, marks Stopped, and disposes queue lease exactly once.
        fake.ShutdownReturnStatus = OpenXrDepthMotionBridge.StatusOk;
        fake.LastShutdownQueue = IntPtr.Zero;
        assert(host.TryShutdown(5000u, "openxr_stop_retry"),
            "Retry TryShutdown succeeds with retained submit queue after non-DrainIncomplete failure");
        assert(fake.LastShutdownQueue == boundQueue && !host.Active && !host.Draining && host.Stopped &&
            host.RetainedD3D12SubmitQueue == IntPtr.Zero && !host.HasRetainedD3D12QueueLease &&
            queueLease.DisposeCount == 1,
            "Successful retry proves drain, clears retained queue, and disposes queue lease exactly once");
        assert(host.TryShutdown(1000u, "idempotent") && queueLease.DisposeCount == 1,
            "Subsequent TryShutdown after Stopped is an idempotent no-op without double-disposing lease");

        // 12. Fault during Tick (missing diagnostics export) quiesces host but still allows TryShutdown().
        var faultHost = OpenXrDepthMotionRuntimeHost.TryStart(true, validD3D11, fake, logInfo, logWarning);
        assert(faultHost != null && faultHost.Active, "Second host starts for fault test");
        fake.ThrowMissingDiagnosticsExport = true;
        assert(!faultHost.Tick() && !faultHost.Active, "Missing diagnostics export faults and quiesces host");
        assert(faultHost.TryShutdown(IntPtr.Zero, 1000u, "fault_cleanup") && faultHost.Stopped && fake.ActiveBackend == 0u,
            "TryShutdown still runs and cleans up native backend after diagnostics fault");
        fake.ThrowMissingDiagnosticsExport = false;
    }
}
