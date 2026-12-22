using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Ugevr;

static class NativeInputV5SourceChecks
{
    private sealed class MockAbiTransport : INativeInputAbiTransport
    {
        public uint ActiveProfile;
        public int SetProfileCalls;
        public int UpdateCalls;
        public int BeginFrameCalls;
        public int ResetCalls;
        public NativeInputControllerPair LastPair;

        public int SetRoutingProfile(uint abiVersion, uint profile)
        {
            SetProfileCalls++;
            ActiveProfile = profile;
            return 0;
        }

        public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership) { return 0; }

        public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds)
        {
            UpdateCalls++;
            LastPair = state;
            return 0;
        }

        public int BeginUnityFrame(uint abiVersion, float deltaSeconds)
        {
            BeginFrameCalls++;
            return 0;
        }

        public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics)
        {
            diagnostics.Profile = ActiveProfile;
            diagnostics.PendingRawInputEvents = (ulong)UpdateCalls;
            return 0;
        }

        public void Reset()
        {
            ResetCalls++;
            ActiveProfile = 0u;
            LastPair = default(NativeInputControllerPair);
        }
    }

    private sealed class MockV5Reader : IV5ControllerSnapshotReader
    {
        public bool Available = true;
        public V5ControllerSnapshot Next;

        public bool TryReadSnapshot(out V5ControllerSnapshot snapshot)
        {
            if (!Available)
            {
                snapshot = default(V5ControllerSnapshot);
                return false;
            }
            Next.TimestampNs += 11111111UL;
            snapshot = Next;
            return true;
        }
    }

    private sealed class MockV5ActionMailbox : IV5ActionMailboxTransport
    {
        public bool ThrowMissingExport;
        public int Status = 1;
        public V5NativeActionSample Sample;

        public int ReadActions(out V5NativeActionSample sample)
        {
            if (ThrowMissingExport) throw new EntryPointNotFoundException("V5ReadActions");
            Sample.TimestampNs += 11111111UL;
            sample = Sample;
            return Status;
        }
    }

    public static void Run(Action<bool, string> assert)
    {
        // 1. Disabled routing is a strict zero-cost no-op (0 native calls, 0 logs, null host).
        var transport = new MockAbiTransport();
        var infos = new List<string>();
        var warns = new List<string>();
        var disabledHost = NativeInputV5ControllerSource.TryStartHost(
            NativeInputRoutingConfig.Resolve("disabled", null),
            null,
            transport,
            infos.Add,
            warns.Add);
        assert(disabledHost == null, "Disabled V5 routing returns null host");
        assert(infos.Count == 0 && warns.Count == 0 && transport.SetProfileCalls == 0,
            "Disabled V5 routing emits zero logs and zero native calls");

        // 2. Opt-in routing WITHOUT a V5 controller source fails closed with a clear diagnostic.
        var missingSource = new NativeInputV5ControllerSource(null);
        var refusedHost = NativeInputV5ControllerSource.TryStartHost(
            NativeInputRoutingConfig.Resolve("gamepad", null),
            missingSource,
            transport,
            infos.Add,
            warns.Add);
        assert(refusedHost == null, "Missing V5 controller source refuses startup");
        assert(infos.Count == 0 && warns.Count == 1 &&
               warns[0].Contains("NATIVE_INPUT_DISABLED reason=missing_v5_controller_source"),
            "Missing V5 controller source emits clear refusal diagnostic without NATIVE_INPUT_ENABLED");
        assert(transport.SetProfileCalls == 0 && transport.UpdateCalls == 0 && transport.ResetCalls == 0,
            "Refused V5 startup performs zero native calls");

        // 3. Enabled V5 routing with a valid reader forwards sanitized snapshots and handles disconnect/teardown.
        var reader = new MockV5Reader();
        reader.Next.Valid = true;
        reader.Next.Left.Connected = true;
        reader.Next.Left.ThumbstickX = 0.5f;
        reader.Next.Left.ThumbstickY = float.PositiveInfinity;
        reader.Next.Left.Trigger = 1.5f;
        reader.Next.Left.Squeeze = -0.3f;
        reader.Next.Left.Buttons = (uint)NativeInputHandButtons.Primary;
        reader.Next.Right.Connected = true;
        reader.Next.Right.ThumbstickX = -1.8f;
        reader.Next.Right.ThumbstickY = 0.25f;
        reader.Next.Right.Trigger = 0.75f;
        reader.Next.Right.Squeeze = 0.4f;

        var validSource = new NativeInputV5ControllerSource(reader);
        var activeHost = NativeInputV5ControllerSource.TryStartHost(
            NativeInputRoutingConfig.Resolve("hybrid", null),
            validSource,
            transport,
            infos.Add,
            warns.Add);
        assert(activeHost != null && activeHost.Active, "Enabled V5 host starts when reader is present");
        assert(transport.ActiveProfile == (uint)NativeInputRoutingProfile.HybridAll, "Hybrid profile active");
        assert(activeHost.Tick(0.011f, true, NativeInputSixDofFlags.None), "V5 host tick 1 succeeds");
        assert(transport.UpdateCalls == 1 && transport.BeginFrameCalls == 1, "Tick forwards V5 controllers and advances frame");
        assert(transport.LastPair.Left.Connected == 1u &&
               Math.Abs(transport.LastPair.Left.ThumbstickX - 0.5f) < 1e-5f &&
               transport.LastPair.Left.ThumbstickY == 0.0f &&
               transport.LastPair.Left.Trigger == 1.0f &&
               transport.LastPair.Left.Grip == 0.0f &&
               transport.LastPair.Left.Buttons == (uint)NativeInputHandButtons.Primary,
            "Left V5 hand sanitized accurately");
        assert(transport.LastPair.Right.Connected == 1u &&
               transport.LastPair.Right.ThumbstickX == -1.0f &&
               Math.Abs(transport.LastPair.Right.ThumbstickY - 0.25f) < 1e-5f &&
               Math.Abs(transport.LastPair.Right.Trigger - 0.75f) < 1e-5f &&
               Math.Abs(transport.LastPair.Right.Grip - 0.4f) < 1e-5f,
            "Right V5 hand sanitized accurately");

        // Disconnect sends neutral release once.
        reader.Available = false;
        assert(activeHost.Tick(0.011f, true, NativeInputSixDofFlags.None), "Disconnect tick succeeds");
        assert(transport.UpdateCalls == 2 && transport.LastPair.Left.Connected == 0u && transport.LastPair.Right.Connected == 0u,
            "Disconnect emits neutral release");

        // 4. Steady-state 0 B allocation check over 500 V5 ticks.
        reader.Available = true;
        activeHost.Tick(0.011f, true, NativeInputSixDofFlags.None); // warm
        long beforeBytes = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            activeHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        }
        long allocatedBytes = GC.GetTotalAllocatedBytes(true) - beforeBytes;
        assert(allocatedBytes == 0L,
            "NativeInputV5ControllerSource + NativeInputRuntimeHost allocates 0 B in steady state (got " + allocatedBytes + ")");

        // 5. Clean teardown resets native coordinator once.
        activeHost.Shutdown("v5_mono_stop");
        assert(!activeHost.Active && transport.ResetCalls == 1 && transport.ActiveProfile == 0u,
            "V5 shutdown resets native coordinator");

        // 6. Disable/re-enable route-isolation regression: OnEnable() resume must respect
        //    the active route and NEVER construct an OpenVR source on a V5 or OpenXR route.
        var resumeTransport = new MockAbiTransport();
        var resumeInfos = new List<string>();
        var resumeWarns = new List<string>();
        var routingOn = NativeInputRoutingConfig.Resolve("kbm", null);
        assert(!NativeInputRouteGuard.AllowsOpenVrInput(true), "openXRRequested blocks OpenVR input init");
        assert(NativeInputRouteGuard.AllowsOpenVrInput(false), "OpenVR route allows OpenVR input init");

        // Simulate V5 disable -> re-enable: V5 startup refused, then OnEnable must NOT fall back to OpenVR.
        var v5ResumedAsOpenVr = NativeInputRouteGuard.TryResumeOpenVrHost(
            NativeInputRouteKind.V5Mono, routingOn, validSource, resumeTransport, resumeInfos.Add, resumeWarns.Add);
        assert(v5ResumedAsOpenVr == null && resumeTransport.SetProfileCalls == 0,
            "OnEnable on V5Mono route never initializes OpenVR source");

        var xrResumedAsOpenVr = NativeInputRouteGuard.TryResumeOpenVrHost(
            NativeInputRouteKind.OpenXr, routingOn, validSource, resumeTransport, resumeInfos.Add, resumeWarns.Add);
        assert(xrResumedAsOpenVr == null && resumeTransport.SetProfileCalls == 0,
            "OnEnable on OpenXr route never initializes OpenVR source");

        // On an actual OpenVr route, OnEnable resume activates cleanly and resets on subsequent disable.
        var vrResumed = NativeInputRouteGuard.TryResumeOpenVrHost(
            NativeInputRouteKind.OpenVr, routingOn, validSource, resumeTransport, resumeInfos.Add, resumeWarns.Add);
        assert(vrResumed != null && vrResumed.Active && resumeTransport.SetProfileCalls == 1,
            "OnEnable on OpenVr route resumes cleanly");
        vrResumed.Shutdown("component_disabled");
        assert(resumeTransport.ResetCalls == 1, "Resumed OpenVR host resets on subsequent disable");

        // 7. V5TransportControllerSnapshotReader: missing V5ReadActions export fails closed;
        //    live V5ReadActions export forwards snapshots with 0 B steady-state allocations.
        assert(Marshal.SizeOf(typeof(V5NativeActionSample)) == 56, "V5NativeActionSample ABI size == 56");

        var missingMailbox = new MockV5ActionMailbox { ThrowMissingExport = true };
        var missingReader = new V5TransportControllerSnapshotReader(missingMailbox);
        assert(!missingReader.ProbeAvailable(), "Missing V5ReadActions export fails closed");
        var refusedV5Infos = new List<string>();
        var refusedV5Warns = new List<string>();
        var refusedV5Transport = new MockAbiTransport();
        var refusedV5Host = NativeInputV5ControllerSource.TryStartHost(
            routingOn,
            new NativeInputV5ControllerSource(missingReader.ProbeAvailable() ? missingReader : null),
            refusedV5Transport,
            refusedV5Infos.Add,
            refusedV5Warns.Add);
        assert(refusedV5Host == null && refusedV5Transport.SetProfileCalls == 0 &&
               refusedV5Warns.Count == 1 &&
               refusedV5Warns[0].Contains("NATIVE_INPUT_DISABLED reason=missing_v5_controller_source"),
            "Missing V5ReadActions export refuses startup with clear diagnostic and zero native calls");

        var liveMailbox = new MockV5ActionMailbox();
        liveMailbox.Sample.LeftConnected = 1u;
        liveMailbox.Sample.LeftX = 0.6f;
        liveMailbox.Sample.LeftTrigger = 0.9f;
        liveMailbox.Sample.RightConnected = 1u;
        liveMailbox.Sample.RightY = -0.4f;
        liveMailbox.Sample.RightButtons = (uint)NativeInputHandButtons.Primary;
        var liveReader = new V5TransportControllerSnapshotReader(liveMailbox);
        assert(liveReader.ProbeAvailable(), "Live V5ReadActions export probes available");

        var liveV5Transport = new MockAbiTransport();
        var liveV5Source = new NativeInputV5ControllerSource(liveReader);
        var liveV5Host = NativeInputV5ControllerSource.TryStartHost(
            routingOn, liveV5Source, liveV5Transport, refusedV5Infos.Add, refusedV5Warns.Add);
        assert(liveV5Host != null && liveV5Host.Active, "Live V5 transport reader activates NativeInputRuntimeHost");
        assert(liveV5Host.Tick(0.011f, true, NativeInputSixDofFlags.None), "Live V5 tick succeeds");
        assert(liveV5Transport.UpdateCalls == 1 &&
               liveV5Transport.LastPair.Left.Connected == 1u &&
               Math.Abs(liveV5Transport.LastPair.Left.Trigger - 0.9f) < 1e-5f &&
               liveV5Transport.LastPair.Right.Buttons == (uint)NativeInputHandButtons.Primary,
            "Live V5 mailbox snapshot forwarded into NativeInputRuntimeHost");

        // 0 B steady-state allocation check over 500 live V5TransportControllerSnapshotReader ticks.
        long liveBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 500; i++)
        {
            liveV5Host.Tick(0.011f, true, NativeInputSixDofFlags.None);
        }
        long liveAlloc = GC.GetTotalAllocatedBytes(true) - liveBefore;
        assert(liveAlloc == 0L,
            "V5TransportControllerSnapshotReader + NativeInputRuntimeHost allocates 0 B in steady state (got " + liveAlloc + ")");

        liveV5Host.Shutdown("v5_mono_stop");
        assert(!liveV5Host.Active && liveV5Transport.ResetCalls == 1, "Live V5 host resets cleanly on shutdown");
    }
}
