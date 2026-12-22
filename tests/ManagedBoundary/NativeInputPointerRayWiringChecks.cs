using System;
using Ugevr;
using Valve.VR;

static class NativeInputPointerRayWiringChecks
{
    private sealed class FakeAbiTransport : INativeInputAbiTransport
    {
        public uint Profile;
        public uint SixDofFlags;
        public float LeftMotor = 0.0f;
        public int ResetCalls;

        public int SetRoutingProfile(uint abiVersion, uint profile) { Profile = profile; return 0; }
        public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership) { SixDofFlags = ownership.Flags; return 0; }
        public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds) { return 0; }
        public int BeginUnityFrame(uint abiVersion, float deltaSeconds) { return 0; }
        public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics)
        {
            diagnostics.Profile = Profile;
            diagnostics.HapticsActive = LeftMotor > 0.0f ? 1u : 0u;
            diagnostics.HapticsLeftAmplitude = LeftMotor;
            diagnostics.HapticsSequence = LeftMotor > 0.0f ? 1UL : 0UL;
            return 0;
        }
        public void Reset() { ResetCalls++; Profile = 0u; SixDofFlags = 0u; }
    }

    private sealed class FakeTriggerControllerSource : INativeInputControllerSource
    {
        public float LeftTrigger = 0.0f;
        public float RightTrigger = 0.0f;

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            pair.Left.Connected = 1u;
            pair.Left.Trigger = LeftTrigger;
            pair.Right.Connected = 1u;
            pair.Right.Trigger = RightTrigger;
            return true;
        }
    }

    private sealed class FlakyStopHapticsSink : INativeInputHapticsSink
    {
        public bool FailNextStop = false;
        public int StopCalls = 0;

        public bool IsAvailable { get { return true; } }
        public void EmitPulse(bool leftHand, float amplitude, float durationSeconds, float frequencyHz) { }
        public void StopAll()
        {
            StopCalls++;
            if (FailNextStop)
            {
                FailNextStop = false;
                throw new InvalidOperationException("transient_stop_failure");
            }
        }
    }

    private static NativeInputHandPose MakeOpenXrPose(float x, float y, float z, ulong ts)
    {
        return new NativeInputHandPose
        {
            IsTracked = true,
            PoseValid = true,
            Position = new NativeInputVec3(x, y, z),
            Rotation = NativeInputQuat.Identity,
            TimestampNs = ts,
        };
    }

    private static TrackedDevicePose_t MakeOpenVrPose(float x, float y, float z)
    {
        var p = new TrackedDevicePose_t();
        p.bDeviceIsConnected = true;
        p.bPoseIsValid = true;
        p.eTrackingResult = ETrackingResult.Running_OK;
        p.mDeviceToAbsoluteTracking.m0 = 1.0f;
        p.mDeviceToAbsoluteTracking.m5 = 1.0f;
        p.mDeviceToAbsoluteTracking.m10 = 1.0f;
        p.mDeviceToAbsoluteTracking.m3 = x;
        p.mDeviceToAbsoluteTracking.m7 = y;
        p.mDeviceToAbsoluteTracking.m11 = z;
        return p;
    }

    public static void Run(Action<bool, string> assert)
    {
        var routing = new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst };
        var transport = new FakeAbiTransport();
        var bridge = new NativeInputCoordinatorBridge(true, transport);
        var ctrlSource = new FakeTriggerControllerSource();

        // 1. Disabled opt-in allocates 0 B and returns false without attaching.
        var noSixDofHost = new NativeInputRuntimeHost(routing, bridge, ctrlSource, null, null);
        assert(noSixDofHost.Start() && noSixDofHost.Active, "Host starts cleanly");
        long disBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 200; i++)
        {
            assert(!NativeInputPointerRayWiring.TryAttachPointerRayRouter(noSixDofHost, false, "openvr", null, null),
                "Disabled pointer ray wiring returns false");
        }
        long disAlloc = GC.GetTotalAllocatedBytes(true) - disBefore;
        assert(disAlloc == 0L && noSixDofHost.PointerRayRouter == null && !noSixDofHost.PointerRayEnabled,
            "Disabled pointer ray wiring allocates 0 B (got " + disAlloc + ")");

        // 2. Opted-in without active 6DOF provider fails closed on both OpenVR & OpenXR.
        string lastWarn = null;
        Action<string> warn = m => { lastWarn = m; };
        string lastInfo = null;
        Action<string> info = m => { lastInfo = m; };

        assert(!NativeInputPointerRayWiring.TryAttachPointerRayRouter(noSixDofHost, true, "openvr", info, warn) &&
            noSixDofHost.PointerRayRouter == null &&
            lastWarn != null && lastWarn.Contains("NATIVE_INPUT_POINTER_RAY_DISABLED") &&
            lastWarn.Contains("route=openvr") && lastWarn.Contains("missing_sixdof_provider"),
            "OpenVR pointer ray wiring fails closed when 6DOF provider is absent");

        lastWarn = null;
        assert(!NativeInputPointerRayWiring.TryAttachPointerRayRouter(noSixDofHost, true, "openxr", info, warn) &&
            lastWarn != null && lastWarn.Contains("route=openxr") && lastWarn.Contains("missing_sixdof_provider"),
            "OpenXR pointer ray wiring fails closed when 6DOF provider is absent");
        noSixDofHost.Shutdown("done");

        // Inactive/null host fails closed with host_inactive diagnostic.
        lastWarn = null;
        assert(!NativeInputPointerRayWiring.TryAttachPointerRayRouter(noSixDofHost, true, "openvr", info, warn) &&
            lastWarn != null && lastWarn.Contains("NATIVE_INPUT_POINTER_RAY_DISABLED") &&
            lastWarn.Contains("host_inactive"),
            "Stopped host fails closed with host_inactive diagnostic");

        // 3. OpenVR late-attach after OpenVR.Init(): 6DOF attaches -> pointer ray attaches ->
        // duplicate-attach no-op (0 B) -> 1,000 steady-state 0 B ticks -> focus-loss auto-release ->
        // retryable TryShutdownHost teardown preserves terminal JustReleased across retry!
        var vrAdapter = new OpenVrSixDofPoseAdapter();
        var poses = new TrackedDevicePose_t[4];
        poses[0] = MakeOpenVrPose(0.0f, 1.6f, 0.0f);
        poses[1] = MakeOpenVrPose(-0.3f, 1.1f, 0.2f);
        poses[2] = MakeOpenVrPose(0.3f, 1.1f, 0.2f);
        vrAdapter.UpdateFromTrackedPoses(poses, 1u, 2u, 1000UL);

        var flakySink = new FlakyStopHapticsSink();
        var hapticsRouter = new NativeInputHapticsRouter(true, flakySink);
        var vrHost = new NativeInputRuntimeHost(routing, bridge, ctrlSource, hapticsRouter, null, null, null);
        assert(vrHost.Start() && NativeInputSixDofWiring.TryAttachOpenVrProvider(vrHost, true, vrAdapter, null, null),
            "OpenVR host late-attaches 6DOF provider");

        lastInfo = null;
        assert(NativeInputPointerRayWiring.TryAttachPointerRayRouter(vrHost, true, "openvr", info, warn) &&
            vrHost.PointerRayEnabled && vrHost.PointerRayRouter != null &&
            lastInfo != null && lastInfo.Contains("NATIVE_INPUT_POINTER_RAY_ENABLED route=openvr"),
            "OpenVR pointer ray wiring attaches and logs enabled diagnostic");

        // Duplicate attach must be a clean no-op with 0 B alloc and zero duplicate logs.
        lastInfo = null;
        lastWarn = null;
        long dupBefore = GC.GetTotalAllocatedBytes(true);
        assert(!NativeInputPointerRayWiring.TryAttachPointerRayRouter(vrHost, true, "openvr", info, warn),
            "Duplicate pointer ray attach returns false");
        long dupAlloc = GC.GetTotalAllocatedBytes(true) - dupBefore;
        assert(dupAlloc == 0L && lastInfo == null && lastWarn == null,
            "Duplicate pointer ray attach allocates 0 B and emits no duplicate logs");

        // 1,000 steady-state 0 B ticks on OpenVR route.
        ctrlSource.RightTrigger = 0.0f;
        vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        long vrBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            ctrlSource.RightTrigger = (i % 40) < 20 ? 0.85f : 0.15f;
            vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        }
        long vrAlloc = GC.GetTotalAllocatedBytes(true) - vrBefore;
        assert(vrAlloc == 0L && vrHost.LastPointerRayState.Valid,
            "OpenVR pointer ray 1,000 steady-state ticks allocate 0 B (got " + vrAlloc + ")");

        // Focus loss auto-releases held trigger once.
        ctrlSource.RightTrigger = 0.90f;
        vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        assert(vrHost.LastPointerRayState.Valid && vrHost.LastPointerRayState.Pressed,
            "Precondition: OpenVR pointer ray pressed");
        vrHost.Tick(0.011f, false, NativeInputSixDofFlags.None);
        assert(!vrHost.LastPointerRayState.Valid && !vrHost.LastPointerRayState.Pressed &&
            vrHost.LastPointerRayState.JustReleased,
            "OpenVR focus loss emits JustReleased=true once");

        // Press again with active haptics, then test retryable TryShutdownHostPreservingPointerRelease
        // (first stop throws -> host retained & terminal JustReleased preserved -> second retry succeeds,
        // nulls host ref, and ReadPointerRayState still exposes preserved terminal JustReleased).
        transport.LeftMotor = 0.5f;
        ctrlSource.RightTrigger = 0.90f;
        vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        transport.LeftMotor = 0.0f;
        assert(vrHost.LastPointerRayState.Pressed, "Precondition: pressed before retryable teardown");
        flakySink.FailNextStop = true;
        NativeInputRuntimeHost vrRef = vrHost;
        var vrTerminal = default(NativeInputPointerRayState);
        assert(!NativeInputPointerRayWiring.TryShutdownHostPreservingPointerRelease(ref vrRef, ref vrTerminal, "openvr_stop", null) && vrRef != null,
            "Failed haptics stop retains host for retry");
        var vrStateDuringRetry = NativeInputPointerRayWiring.ReadPointerRayState(vrRef, ref vrTerminal);
        assert(!vrRef.Active && !vrStateDuringRetry.Valid && !vrStateDuringRetry.Pressed &&
            vrStateDuringRetry.JustReleased,
            "Retained host preserves invalid terminal state with JustReleased=true");

        assert(NativeInputPointerRayWiring.TryShutdownHostPreservingPointerRelease(ref vrRef, ref vrTerminal, "openvr_stop_retry", null) && vrRef == null,
            "Retryable TryShutdownHostPreservingPointerRelease succeeds on second attempt and clears host ref");
        var vrStateAfterClear = NativeInputPointerRayWiring.ReadPointerRayState(vrRef, ref vrTerminal);
        assert(!vrStateAfterClear.Valid && !vrStateAfterClear.Pressed && vrStateAfterClear.JustReleased &&
            vrStateAfterClear.Hand == NativeInputMountHand.Right,
            "ReadPointerRayState preserves terminal JustReleased after retry clears host ref");

        // 4. OpenXR route: TryStartHost with 6DOF -> attach pointer ray -> 1,000 steady-state 0 B ticks ->
        // press -> clean first-try TryShutdownHostPreservingPointerRelease clears host ref while
        // ReadPointerRayState still exposes JustReleased == true && !Valid.
        var xrCtrl = new OpenXrNativeInputControllerSource();
        var xrPoseAdapter = new OpenXrSixDofPoseAdapter();
        var hmd = MakeOpenXrPose(0.0f, 1.6f, 0.0f, 1000UL);
        var lh = MakeOpenXrPose(-0.3f, 1.1f, 0.2f, 1000UL);
        var rh = MakeOpenXrPose(0.3f, 1.1f, 0.2f, 1000UL);
        xrPoseAdapter.UpdatePoses(1000UL, ref hmd, ref lh, ref rh);
        var xrSixDof = new NativeInputSixDofPoseProvider(true, xrPoseAdapter);

        var xrHost = OpenXrNativeInputControllerSource.TryStartHost(
            routing, true, xrCtrl, transport, null, xrSixDof, null, null);
        assert(xrHost != null && xrHost.Active && xrHost.SixDofEnabled, "OpenXR host starts with 6DOF");

        lastInfo = null;
        assert(NativeInputPointerRayWiring.TryAttachPointerRayRouter(xrHost, true, "openxr", info, warn) &&
            xrHost.PointerRayEnabled &&
            lastInfo != null && lastInfo.Contains("NATIVE_INPUT_POINTER_RAY_ENABLED route=openxr"),
            "OpenXR pointer ray wiring attaches and logs enabled diagnostic");

        xrCtrl.UpdateFromActionValues(true, 1000L, true, 0.0f, 0.0f, 0.0f, 0.0f, 0u, true, 0.0f, 0.0f, 0.0f, 0.0f, 0u);
        xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        long xrBefore = GC.GetTotalAllocatedBytes(true);
        for (int i = 0; i < 1000; i++)
        {
            float trig = (i % 40) < 20 ? 0.85f : 0.15f;
            xrCtrl.UpdateFromActionValues(true, 2000L + i, true, 0.0f, 0.0f, 0.0f, 0.0f, 0u, true, 0.0f, 0.0f, trig, 0.0f, 0u);
            xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        }
        long xrAlloc = GC.GetTotalAllocatedBytes(true) - xrBefore;
        assert(xrAlloc == 0L && xrHost.LastPointerRayState.Valid,
            "OpenXR pointer ray 1,000 steady-state ticks allocate 0 B (got " + xrAlloc + ")");

        xrCtrl.UpdateFromActionValues(true, 5000L, true, 0.0f, 0.0f, 0.0f, 0.0f, 0u, true, 0.0f, 0.0f, 0.90f, 0.0f, 0u);
        xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        assert(xrHost.LastPointerRayState.Pressed, "Precondition: OpenXR pointer ray pressed");

        NativeInputRuntimeHost xrRef = xrHost;
        var xrTerminal = default(NativeInputPointerRayState);
        assert(NativeInputPointerRayWiring.TryShutdownHostPreservingPointerRelease(ref xrRef, ref xrTerminal, "openxr_stop", null) && xrRef == null,
            "Clean first-try TryShutdownHostPreservingPointerRelease shuts down OpenXR host and clears host ref");
        var xrStateAfterCleanShutdown = NativeInputPointerRayWiring.ReadPointerRayState(xrRef, ref xrTerminal);
        assert(!xrHost.Active && !xrStateAfterCleanShutdown.Valid && !xrStateAfterCleanShutdown.Pressed &&
            xrStateAfterCleanShutdown.JustReleased && xrStateAfterCleanShutdown.Hand == NativeInputMountHand.Right,
            "Clean first-try shutdown preserves terminal JustReleased == true && !Valid after host ref is nulled");
    }
}
