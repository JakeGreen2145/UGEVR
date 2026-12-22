using System;
using Ugevr;
using Valve.VR;

static class NativeInputControllerProfileWiringChecks
{
    private sealed class FakeAbiTransport : INativeInputAbiTransport
    {
        public uint Profile;
        public uint SixDofFlags;
        public int ResetCalls;

        public int SetRoutingProfile(uint abiVersion, uint profile) { Profile = profile; return 0; }
        public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership) { SixDofFlags = ownership.Flags; return 0; }
        public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds) { return 0; }
        public int BeginUnityFrame(uint abiVersion, float deltaSeconds) { return 0; }
        public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics) { diagnostics.Profile = Profile; return 0; }
        public void Reset() { ResetCalls++; Profile = 0u; SixDofFlags = 0u; }
    }

    private sealed class FakeControllerSource : INativeInputControllerSource
    {
        public float LeftY = 0.0f;
        public float RightX = 0.0f;
        public float RightTrigger = 0.0f;

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            pair.Left.Connected = 1u;
            pair.Left.ThumbstickY = LeftY;
            pair.Right.Connected = 1u;
            pair.Right.ThumbstickX = RightX;
            pair.Right.Trigger = RightTrigger;
            return true;
        }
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

    public static void Run(Action<bool, string> assert)
    {
        // 1. Disabled opt-in allocates 0 B and returns default configs without mutating state.
        var disState = default(NativeInputControllerProfileState);
        NativeInputControllerBindingsProfile disCatalog = null;
        // Warm up JIT
        NativeInputControllerProfileWiring.TryResolveAndBind(
            ref disState, ref disCatalog, false, "openvr", "/interaction_profiles/oculus/touch_controller", null, null);
        NativeInputControllerProfileWiring.ResolveWeaponMountConfig(ref disState, disCatalog, NativeInputMountHand.Right);
        NativeInputControllerProfileWiring.ResolvePointerRayConfig(ref disState, disCatalog, NativeInputMountHand.Right);
        NativeInputControllerProfileWiring.ResolveComfortConfig(ref disState, disCatalog, NativeInputTurnMode.Snap);

        long disBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 300; i++)
        {
            bool bound = NativeInputControllerProfileWiring.TryResolveAndBind(
                ref disState, ref disCatalog, false, "openvr", "/interaction_profiles/valve/index_controller", null, null);
            if (bound || disState.Enabled || disCatalog != null)
            {
                assert(false, "Disabled controller profile wiring must stay inactive and null catalog");
            }
            NativeInputControllerProfileWiring.ResolveWeaponMountConfig(ref disState, disCatalog, NativeInputMountHand.Right);
            NativeInputControllerProfileWiring.ResolvePointerRayConfig(ref disState, disCatalog, NativeInputMountHand.Right);
            NativeInputControllerProfileWiring.ResolveComfortConfig(ref disState, disCatalog, NativeInputTurnMode.Snap);
        }
        long disAlloc = GC.GetAllocatedBytesForCurrentThread() - disBefore;
        assert(disAlloc == 0L && !disState.Enabled && disState.ActiveFamily == NativeInputControllerFamily.Unknown,
            "Disabled controller profile wiring allocates 0 B (got " + disAlloc + ")");

        // 1b. Disabled TryResolveAndBindFromDetector must NOT invoke the OpenVR/runtime detector callback (0 calls, 0 B).
        int detectorCalls = 0;
        Func<string> detector = () => { detectorCalls++; return "knuckles"; };
        long detBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            assert(!NativeInputControllerProfileWiring.TryResolveAndBindFromDetector(
                ref disState, ref disCatalog, false, "openvr", null, detector, null, null),
                "Disabled TryResolveAndBindFromDetector returns false");
        }
        long detAlloc = GC.GetAllocatedBytesForCurrentThread() - detBefore;
        assert(detectorCalls == 0 && detAlloc == 0L && disCatalog == null,
            "Disabled detection must never invoke controller detector or allocate (calls=" + detectorCalls + ", alloc=" + detAlloc + ")");

        // 1c. Right-hand detection failure must NOT fall back to left-hand controller type:
        // when right-hand detector returns null, right-hand configs fall back to defaults cleanly.
        string priorPathEnv = Environment.GetEnvironmentVariable(NativeInputControllerProfileWiring.ProfilePathEnvironmentKey);
        try
        {
            Environment.SetEnvironmentVariable(NativeInputControllerProfileWiring.ProfilePathEnvironmentKey, null);
            var rhMissingState = default(NativeInputControllerProfileState);
            NativeInputControllerBindingsProfile rhMissingCatalog = null;
            int rhDetectorCalls = 0;
            Func<string> rightHandMissingDetector = () => { rhDetectorCalls++; return null; };
            assert(!NativeInputControllerProfileWiring.TryResolveAndBindFromDetector(
                ref rhMissingState, ref rhMissingCatalog, true, "openvr", null, rightHandMissingDetector, null, null),
                "Missing right-hand controller type must not fall back to left hand");
            assert(rhDetectorCalls == 1 && rhMissingState.ActiveFamily == NativeInputControllerFamily.Unknown,
                "Missing right-hand detection leaves ActiveFamily Unknown");
            var defMount = NativeInputWeaponMountConfig.DefaultRightHand();
            var resolvedMount = NativeInputControllerProfileWiring.ResolveWeaponMountConfig(
                ref rhMissingState, rhMissingCatalog, NativeInputMountHand.Right);
            assert(resolvedMount.LocalPositionOffset.Z == defMount.LocalPositionOffset.Z &&
                resolvedMount.LocalRotationOffset.W == defMount.LocalRotationOffset.W,
                "Missing right-hand detection falls back to default right-hand weapon mount config");
            var defPtr = NativeInputPointerRayConfig.DefaultRightHand();
            var resolvedPtr = NativeInputControllerProfileWiring.ResolvePointerRayConfig(
                ref rhMissingState, rhMissingCatalog, NativeInputMountHand.Right);
            assert(resolvedPtr.PressThreshold == defPtr.PressThreshold &&
                resolvedPtr.LocalOriginOffset.Z == defPtr.LocalOriginOffset.Z,
                "Missing right-hand detection falls back to default right-hand pointer ray config");
        }
        finally
        {
            Environment.SetEnvironmentVariable(NativeInputControllerProfileWiring.ProfilePathEnvironmentKey, priorPathEnv);
        }

        // 2. Quest / Index / Vive / WMR profile resolution into weapon-mount + pointer-ray + comfort configs.
        string[] paths = new string[]
        {
            "/interaction_profiles/oculus/touch_controller",
            "/interaction_profiles/valve/index_controller",
            "/interaction_profiles/htc/vive_controller",
            "/interaction_profiles/microsoft/motion_controller",
        };
        NativeInputControllerFamily[] expectedFamilies = new NativeInputControllerFamily[]
        {
            NativeInputControllerFamily.MetaTouch,
            NativeInputControllerFamily.ValveIndex,
            NativeInputControllerFamily.ViveWand,
            NativeInputControllerFamily.WindowsMixedReality,
        };

        var state = default(NativeInputControllerProfileState);
        NativeInputControllerBindingsProfile catalog = null;
        string lastInfo = null;
        int infoCount = 0;
        Action<string> info = m => { lastInfo = m; infoCount++; };
        string lastWarn = null;
        int warnCount = 0;
        Action<string> warn = m => { lastWarn = m; warnCount++; };

        for (int i = 0; i < paths.Length; i++)
        {
            assert(NativeInputControllerProfileWiring.TryResolveAndBind(
                ref state, ref catalog, true, "openxr", paths[i], info, warn),
                "Known profile path resolves cleanly: " + paths[i]);
            assert(state.Enabled && state.ActiveFamily == expectedFamilies[i],
                "Resolved family matches expected: " + expectedFamilies[i]);

            NativeInputControllerProfileSpec expectedSpec;
            assert(catalog.TryGetSpec(expectedFamilies[i], out expectedSpec), "Expected spec exists");

            var mountCfg = NativeInputControllerProfileWiring.ResolveWeaponMountConfig(ref state, catalog, NativeInputMountHand.Right);
            var ptrCfg = NativeInputControllerProfileWiring.ResolvePointerRayConfig(ref state, catalog, NativeInputMountHand.Right);
            var comfortCfg = NativeInputControllerProfileWiring.ResolveComfortConfig(ref state, catalog, NativeInputTurnMode.Snap);

            assert(mountCfg.LocalPositionOffset.Z == expectedSpec.GripLocalPositionOffset.Z &&
                mountCfg.LocalRotationOffset.X == expectedSpec.GripLocalRotationOffset.X,
                "Weapon mount config carries calibrated offsets for " + expectedFamilies[i]);
            assert(ptrCfg.PressThreshold == expectedSpec.TriggerPressThreshold &&
                ptrCfg.ReleaseThreshold == expectedSpec.TriggerReleaseThreshold &&
                ptrCfg.LocalOriginOffset.Z == expectedSpec.PointerLocalOriginOffset.Z,
                "Pointer ray config carries calibrated offsets & thresholds for " + expectedFamilies[i]);
            assert(comfortCfg.MoveDeadzone == expectedSpec.MoveStickDeadzone &&
                comfortCfg.TurnDeadzone == expectedSpec.TurnStickDeadzone &&
                comfortCfg.SnapEngageThreshold == expectedSpec.SnapEngageThreshold,
                "Comfort config carries calibrated deadzones & snap thresholds for " + expectedFamilies[i]);
        }
        assert(infoCount == paths.Length && lastInfo.Contains("NATIVE_INPUT_PROFILE_ENABLED"),
            "Resolved info diagnostic emitted once per family change");

        // 3. Unknown profile path fails closed cleanly to defaults with once-only fallback warning.
        warnCount = 0;
        lastWarn = null;
        assert(!NativeInputControllerProfileWiring.TryResolveAndBind(
            ref state, ref catalog, true, "openvr", "/interaction_profiles/custom/index_controller_unrelated", info, warn),
            "Unknown profile path must return false");
        assert(state.Enabled && state.ActiveFamily == NativeInputControllerFamily.Unknown &&
            warnCount == 1 && lastWarn != null && lastWarn.Contains("NATIVE_INPUT_PROFILE_FALLBACK"),
            "Unknown profile emits once-only NATIVE_INPUT_PROFILE_FALLBACK warning");

        // Second call with unknown path does not spam warnings.
        assert(!NativeInputControllerProfileWiring.TryResolveAndBind(
            ref state, ref catalog, true, "openvr", "/interaction_profiles/custom/index_controller_unrelated", info, warn),
            "Repeated unknown profile path still returns false");
        assert(warnCount == 1, "Fallback warning is logged once-only");

        // Config resolvers fall back cleanly to defaults when ActiveFamily is Unknown.
        var fallbackMount = NativeInputControllerProfileWiring.ResolveWeaponMountConfig(ref state, catalog, NativeInputMountHand.Right);
        var defaultMount = NativeInputWeaponMountConfig.DefaultRightHand();
        assert(fallbackMount.LocalPositionOffset.Z == defaultMount.LocalPositionOffset.Z &&
            fallbackMount.LocalRotationOffset.W == defaultMount.LocalRotationOffset.W,
            "Unknown profile falls back cleanly to default weapon mount config");
        var fallbackPtr = NativeInputControllerProfileWiring.ResolvePointerRayConfig(ref state, catalog, NativeInputMountHand.Right);
        var defaultPtr = NativeInputPointerRayConfig.DefaultRightHand();
        assert(fallbackPtr.PressThreshold == defaultPtr.PressThreshold &&
            fallbackPtr.ReleaseThreshold == defaultPtr.ReleaseThreshold,
            "Unknown profile falls back cleanly to default pointer ray config");
        var fallbackComfort = NativeInputControllerProfileWiring.ResolveComfortConfig(ref state, catalog, NativeInputTurnMode.Snap);
        var defaultComfort = NativeInputLocomotionComfortConfig.DefaultSnapTurn();
        assert(fallbackComfort.MoveDeadzone == defaultComfort.MoveDeadzone &&
            fallbackComfort.SnapEngageThreshold == defaultComfort.SnapEngageThreshold,
            "Unknown profile falls back cleanly to default comfort config");

        // 4. OpenVR & OpenXR end-to-end 1,000 steady-state 0 B ticks with profile-calibrated configs + teardown reset.
        var routing = new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst };
        var transport = new FakeAbiTransport();
        var bridge = new NativeInputCoordinatorBridge(true, transport);
        var ctrlSource = new FakeControllerSource();

        // OpenVR route: Awake() before OpenVR.Init() attaches comfort with default config ->
        // late OpenVR.Init() detects Valve Index ("knuckles") and updates comfort + attaches pointer ray.
        var vrAdapter = new OpenVrSixDofPoseAdapter();
        var poses = new TrackedDevicePose_t[4];
        poses[0] = MakeOpenVrPose(0.0f, 1.6f, 0.0f);
        poses[1] = MakeOpenVrPose(-0.3f, 1.1f, 0.2f);
        poses[2] = MakeOpenVrPose(0.3f, 1.1f, 0.2f);
        vrAdapter.UpdateFromTrackedPoses(poses, 1u, 2u, 1000UL);

        var vrHost = new NativeInputRuntimeHost(routing, bridge, ctrlSource, null, null);
        assert(vrHost.Start(), "OpenVR host starts cleanly before OpenVR.Init()");
        assert(NativeInputComfortWiring.TryAttachComfortController(
            vrHost, true, "openvr",
            NativeInputControllerProfileWiring.ResolveComfortConfig(ref state, catalog, NativeInputTurnMode.Snap), null, null),
            "OpenVR comfort attaches before OpenVR.Init() with default fallback config");

        assert(NativeInputSixDofWiring.TryAttachOpenVrProvider(vrHost, true, vrAdapter, null, null),
            "OpenVR host late-attaches 6DOF provider");
        assert(NativeInputControllerProfileWiring.TryResolveAndBind(
            ref state, ref catalog, true, "openvr", "knuckles", null, null) &&
            state.ActiveFamily == NativeInputControllerFamily.ValveIndex,
            "Late OpenVR knuckles resolves ValveIndex profile");
        vrHost.ComfortController.UpdateConfig(
            NativeInputControllerProfileWiring.ResolveComfortConfig(ref state, catalog, NativeInputTurnMode.Snap));
        assert(NativeInputPointerRayWiring.TryAttachPointerRayRouter(
            vrHost, true, "openvr",
            NativeInputControllerProfileWiring.ResolvePointerRayConfig(ref state, catalog, NativeInputMountHand.Right), null, null),
            "OpenVR pointer ray attaches with calibrated Index config");

        vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        long vrBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            ctrlSource.LeftY = 0.75f;
            ctrlSource.RightX = (i % 40 == 0) ? 0.90f : 0.0f;
            ctrlSource.RightTrigger = (i % 40) < 20 ? 0.85f : 0.15f;
            vrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        }
        long vrAlloc = GC.GetAllocatedBytesForCurrentThread() - vrBefore;
        assert(vrAlloc == 0L && vrHost.LastPointerRayState.Valid && vrHost.LastComfortOutput.Valid,
            "OpenVR profile-calibrated 1,000 steady-state ticks allocate 0 B (got " + vrAlloc + ")");

        NativeInputRuntimeHost vrRef = vrHost;
        var vrTerm = default(NativeInputPointerRayState);
        assert(NativeInputPointerRayWiring.TryShutdownHostPreservingPointerRelease(ref vrRef, ref vrTerm, "openvr_stop", null) && vrRef == null,
            "OpenVR host shuts down cleanly");
        NativeInputControllerProfileWiring.Reset(ref state, ref catalog);
        assert(!state.Enabled && state.ActiveFamily == NativeInputControllerFamily.Unknown && catalog == null,
            "Profile wiring Reset() clears state and catalog on teardown");

        // OpenXR route with Meta Touch
        assert(NativeInputControllerProfileWiring.TryResolveAndBind(
            ref state, ref catalog, true, "openxr", "/interaction_profiles/oculus/touch_controller", null, null) &&
            state.ActiveFamily == NativeInputControllerFamily.MetaTouch,
            "OpenXR Oculus Touch path resolves MetaTouch profile");

        var xrCtrl = new OpenXrNativeInputControllerSource();
        var xrPoseAdapter = new OpenXrSixDofPoseAdapter();
        var hmd = MakeOpenXrPose(0.0f, 1.6f, 0.0f, 1000UL);
        var lh = MakeOpenXrPose(-0.3f, 1.1f, 0.2f, 1000UL);
        var rh = MakeOpenXrPose(0.3f, 1.1f, 0.2f, 1000UL);
        xrPoseAdapter.UpdatePoses(1000UL, ref hmd, ref lh, ref rh);
        var xrSixDof = new NativeInputSixDofPoseProvider(true, xrPoseAdapter);

        var xrHost = OpenXrNativeInputControllerSource.TryStartHost(
            routing, true, xrCtrl, transport, null, xrSixDof, null, null);
        assert(xrHost != null && xrHost.Active, "OpenXR host starts with 6DOF");
        assert(NativeInputComfortWiring.TryAttachComfortController(
            xrHost, true, "openxr",
            NativeInputControllerProfileWiring.ResolveComfortConfig(ref state, catalog, NativeInputTurnMode.Snap), null, null),
            "OpenXR comfort attaches with calibrated MetaTouch config");
        assert(NativeInputPointerRayWiring.TryAttachPointerRayRouter(
            xrHost, true, "openxr",
            NativeInputControllerProfileWiring.ResolvePointerRayConfig(ref state, catalog, NativeInputMountHand.Right), null, null),
            "OpenXR pointer ray attaches with calibrated MetaTouch config");

        xrCtrl.UpdateFromActionValues(true, 1000L, true, 0.0f, 0.75f, 0.0f, 0.0f, 0u, true, 0.90f, 0.0f, 0.85f, 0.0f, 0u);
        xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        long xrBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            float rx = (i % 40 == 0) ? 0.90f : 0.0f;
            float trig = (i % 40) < 20 ? 0.85f : 0.15f;
            xrCtrl.UpdateFromActionValues(true, 2000L + i, true, 0.0f, 0.75f, 0.0f, 0.0f, 0u, true, rx, 0.0f, trig, 0.0f, 0u);
            xrHost.Tick(0.011f, true, NativeInputSixDofFlags.None);
        }
        long xrAlloc = GC.GetAllocatedBytesForCurrentThread() - xrBefore;
        assert(xrAlloc == 0L && xrHost.LastPointerRayState.Valid && xrHost.LastComfortOutput.Valid,
            "OpenXR profile-calibrated 1,000 steady-state ticks allocate 0 B (got " + xrAlloc + ")");

        NativeInputRuntimeHost xrRef = xrHost;
        var xrTerm = default(NativeInputPointerRayState);
        assert(NativeInputPointerRayWiring.TryShutdownHostPreservingPointerRelease(ref xrRef, ref xrTerm, "openxr_stop", null) && xrRef == null,
            "OpenXR host shuts down cleanly");
        NativeInputControllerProfileWiring.Reset(ref state, ref catalog);
        assert(!state.Enabled && state.ActiveFamily == NativeInputControllerFamily.Unknown && catalog == null,
            "Profile wiring Reset() clears state and catalog after OpenXR teardown");
    }
}
