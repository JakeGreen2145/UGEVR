using System;
using Ugevr;
using static NativeInputFixtures;
using Valve.VR;
using UnityEngine;

static class NativeInputWiringChecks
{
    public static void Run(Action<bool, string> assert)
    {
        CheckPosePrerequisites(assert);
        CheckAdmission(assert, "v5");
        foreach (string route in new[] { "openvr", "openxr" })
        {
            CheckAdmission(assert, route);
            CheckSession(assert, route, Failure.None);
            CheckSession(assert, route, Failure.Restore);
            CheckSession(assert, route, Failure.Stop);
        }
    }

    static void CheckPosePrerequisites(Action<bool, string> assert)
    {
        var vrAdapter = new OpenVrSixDofPoseAdapter();
        var xrAdapter = new OpenXrSixDofPoseAdapter();
        long disabledBefore = GC.GetAllocatedBytesForCurrentThread();
        OpenVrSixDofPoseAdapter outAdapter;
        assert(NativeInputSixDofWiring.TryCreateOpenVrProvider(false, (CVRSystem)null, null, null, out outAdapter) == null && outAdapter == null,
            "Disabled OpenVR CVRSystem 6DOF wiring returns null");
        assert(NativeInputSixDofWiring.TryCreateOpenVrProvider(false, vrAdapter, null, null) == null,
            "Disabled OpenVR source 6DOF wiring returns null");
        assert(NativeInputSixDofWiring.TryCreateOpenXrProvider(false, true, xrAdapter, null, null) == null,
            "Disabled OpenXR 6DOF wiring returns null");
        long disabledAlloc = GC.GetAllocatedBytesForCurrentThread() - disabledBefore;
        assert(disabledAlloc == 0L,
            "Disabled OpenVR/OpenXR 6DOF wiring allocates 0 B (got " + disabledAlloc + ")");

        string lastWarn = null;
        Action<string> warn = m => { lastWarn = m; };
        string lastInfo = null;
        Action<string> info = m => { lastInfo = m; };

        OpenVrSixDofPoseAdapter missingAdapter;
        assert(NativeInputSixDofWiring.TryCreateOpenVrProvider(true, (CVRSystem)null, info, warn, out missingAdapter) == null &&
            missingAdapter == null && lastWarn != null && lastWarn.Contains("missing_openvr_system"),
            "OpenVR 6DOF wiring fails closed when CVRSystem is null");

        assert(NativeInputSixDofWiring.TryCreateOpenVrProvider(true, (ISixDofPoseSource)null, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openvr_pose_source"),
            "OpenVR 6DOF wiring fails closed when pose source is null");

        assert(NativeInputSixDofWiring.TryCreateOpenXrProvider(true, false, xrAdapter, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openxr_action_route"),
            "OpenXR 6DOF wiring fails closed when action route is absent");

        assert(NativeInputSixDofWiring.TryCreateOpenXrProvider(true, true, null, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openxr_sixdof_pose_feed"),
            "OpenXR 6DOF wiring fails closed when OpenXR pose feed is null");

        assert(NativeInputSixDofWiring.TryCreateOpenXrProvider(true, true, xrAdapter, info, warn) == null &&
            lastWarn != null && lastWarn.Contains("missing_openxr_sixdof_pose_feed"),
            "OpenXR 6DOF wiring fails closed when OpenXR pose adapter is unfed / unavailable");

    }

    static readonly NativeInputRoutingConfig Routing = new() { Profile = NativeInputRoutingProfile.GamepadFirst };

    delegate bool Attach(NativeInputRuntimeHost host, bool enabled, string route, Action<string> info, Action<string> warn);

    static readonly (string Name, Attach Attach)[] Features = {
        ("COMFORT", NativeInputComfortWiring.TryAttachComfortController),
        ("HEIGHT_CALIBRATION", NativeInputHeightCalibrationWiring.TryAttachHeightCalibrator),
        ("WEAPON_MOUNT", NativeInputWeaponMountWiring.TryAttachWeaponMount),
        ("POINTER_RAY", NativeInputPointerRayWiring.TryAttachPointerRayRouter)
    };

    static void CheckAdmission(Action<bool, string> assert, string route)
    {
        using var host = NativeInputRuntimeHost.TryStart(Routing, new FakeControllerSource(), new RecordingTransport(), null, null);
        string warning = null;
        Action<string> warn = line => warning = line;
        foreach (var (name, attach) in Features)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            bool result = attach(host, false, route, null, warn);
            assert(!result && GC.GetAllocatedBytesForCurrentThread() == before && warning == null,
                $"{route} disabled {name} is silent and allocation free");
            if (name != "COMFORT")
            {
                assert(!attach(host, true, route, null, warn) &&
                    warning.Contains($"NATIVE_INPUT_{name}_DISABLED route={route}") && warning.Contains("missing_sixdof_provider"),
                    $"{route} {name} needs a pose provider");
                warning = null;
            }
        }
        assert(host.ComfortController == null && host.HeightCalibrator == null && host.WeaponMountController == null &&
            host.PointerRayRouter == null, "Refused features leave no controller installed");
        assert(NativeInputComfortWiring.TryAttachComfortController(host, true, route, null, warn) && host.ComfortEnabled,
            $"{route} comfort needs only a controller source");
        using var stopped = new NativeInputRuntimeHost(Routing, null, null, null, null);
        stopped.Shutdown("inactive");
        foreach (var inactive in new[] { null, stopped })
        {
            foreach (var (name, attach) in Features)
            {
                warning = null;
                assert(!attach(inactive, true, route, null, warn), $"Inactive host refuses {name}");
                assert(warning.Contains($"NATIVE_INPUT_{name}_DISABLED route={route} reason=host_inactive"),
                        $"{route} {name} reports inactive host");
            }
        }
    }

    enum Failure { None, Restore, Stop }

    sealed class Sink : INativeInputHapticsSink
    {
        internal bool Fail;
        public bool IsAvailable => true;
        public void EmitPulse(bool leftHand, float amplitude, float durationSeconds, float frequencyHz) { }
        public void StopAll()
        {
            if (!Fail) return;
            Fail = false;
            throw new InvalidOperationException("transient_stop_failure");
        }
    }

    static void CheckSession(Action<bool, string> assert, string route, Failure failure)
    {
        string message = null;
        Action<string> log = line => message = line;
        var transport = new RecordingTransport();
        var sink = new Sink();
        var haptics = new NativeInputHapticsRouter(true, sink);
        var buttons = new FakeControllerSource();
        var vr = new OpenVrSixDofPoseAdapter();
        var tracked = new[] { MakeOpenVrPose(1, 1.2f, -.5f), MakeOpenVrPose(.6f, 1, -.5f), MakeOpenVrPose(1.4f, 1, -.5f) };
        for (int i = 0; i < tracked.Length; ++i)
        {
            ref var m = ref tracked[i].mDeviceToAbsoluteTracking;
            m.m0 = m.m10 = 0;
            m.m2 = 1;
            m.m8 = -1;
        }
        var actions = new OpenXrNativeInputControllerSource();
        var xr = new OpenXrSixDofPoseAdapter();
        var hmd = MakeYawPose(1, 1.2f, -.5f, -90, 0);
        var left = MakeYawPose(.6f, 1, -.5f, -90, 0);
        var right = MakeYawPose(1.4f, 1, -.5f, -90, 0);

        void Feed(ulong time, float turn, float trigger)
        {
            if (route == "openvr")
            {
                buttons.LeftY = .8f;
                buttons.RightX = turn;
                buttons.RightTrigger = trigger;
                vr.UpdateFromTrackedPoses(tracked, 1, 2, time);
            }
            else
            {
                hmd.TimestampNs = left.TimestampNs = right.TimestampNs = time;
                xr.UpdatePoses(time, ref hmd, ref left, ref right);
                actions.UpdateFromActionValues(true, (long)time, true, 0, .8f, 0, 0, 0, true, turn, 0, trigger, 0, 0);
            }
        }

        if (failure == Failure.None)
        {
            ISixDofPoseSource feed = route == "openvr" ? vr : xr;
            Feed(998, 0, 0);
            if (route == "openvr") vr.Clear(); else xr.Clear();
            assert(feed.IsAvailable && !feed.TrySampleRawSnapshot(out var cleared) && cleared.TimestampNs == 0,
                $"{route} clearing drops the sample but keeps the feed available");
            Feed(999, 0, 0);
            if (route == "openvr") vr.SetAvailable(false); else xr.SetAvailable(false);
            assert(!feed.IsAvailable && !feed.TrySampleRawSnapshot(out var lost) && lost.TimestampNs == 0,
                $"{route} losing the feed drops the previous sample");
        }
        NativeInputRuntimeHost host;
        Feed(1000, .9f, 0);
        if (route == "openvr")
        {
            host = NativeInputRuntimeHost.TryStart(Routing, buttons, transport, null, null, haptics);
            assert(!host.SixDofEnabled && host.Tick(.011f, true, 0) && !host.LastSixDofSnapshot.Valid,
                "OpenVR starts before the pose feed arrives");
            assert(NativeInputSixDofWiring.TryAttachOpenVrProvider(host, true, vr, log, log) &&
                !NativeInputSixDofWiring.TryAttachOpenVrProvider(host, true, vr, log, log), "Late attach exactly once");
        }
        else
        {
            var provider = NativeInputSixDofWiring.TryCreateOpenXrProvider(true, true, xr, log, log);
            host = OpenXrNativeInputControllerSource.TryStartHost(Routing, true, actions, transport, haptics, provider, null, null);
        }
        assert(host.Active && host.SixDofEnabled && message == $"NATIVE_INPUT_SIXDOF_ENABLED route={route}",
            $"{route} starts with a live pose provider");

        foreach (var (name, attach) in Features)
        {
            string status = name == "WEAPON_MOUNT" ? "WAITING_FOR_TARGET" : "ENABLED";
            assert(attach(host, true, route, log, log) && message.Contains($"NATIVE_INPUT_{name}_{status} route={route}") &&
                (name != "WEAPON_MOUNT" || message.Contains("targetBound=False")), $"{route} attaches {name}");
            message = null;
            long before = GC.GetAllocatedBytesForCurrentThread();
            bool duplicate = attach(host, true, route, log, log);
            assert(!duplicate && GC.GetAllocatedBytesForCurrentThread() == before && message == null,
                $"{route} duplicate {name} is silent and allocation free");
        }
        assert(host.HeightCalibrationEnabled && host.ComfortEnabled && host.WeaponMountEnabled && host.PointerRayEnabled,
            $"{route} all opted-in controllers active");
        var target = new Transform { position = new Vector3(10, 20, 30), rotation = new Quaternion(0, 0, 0, 1) };
        assert(NativeInputWeaponMountWiring.TryBindWeaponMountTarget(host, target, route, log, log) &&
            message.Contains($"NATIVE_INPUT_WEAPON_MOUNT_ENABLED route={route} targetBound=True"),
            "Mount reports the transition from waiting to bound");
        assert(host.Tick(.011f, true, 0) && Math.Abs(target.position.x - 1.4f) < .0001f &&
            host.LastSixDofSnapshot.LeftHand.PoseValid && host.LastSixDofSnapshot.RightHand.PoseValid,
            $"{route} applies the right pose to the target");
        var output = host.LastComfortOutput;
        assert(output.Valid && output.SnapTurnTriggered && output.YawDeltaDegrees > 25 && output.VignetteIntensity > 0,
            $"{route} produces a snap and vignette");
        assert(host.TryRecalibrateHeight() && host.TryRecenterPlayspace(), "Recenter with both hands tracked");
        var centered = host.LastCalibratedSixDofSnapshot.Hmd.Position;
        assert(Math.Abs(centered.X) < .0001f && Math.Abs(centered.Z) < .0001f && Math.Abs(centered.Y - 1.65f) < .0001f &&
            host.SetStandingMode(false) && Math.Abs(host.LastCalibratedSixDofSnapshot.Hmd.Position.Y - 2.1f) < .0001f &&
            host.SetStandingMode(true) && Math.Abs(host.LastCalibratedSixDofSnapshot.Hmd.Position.Y - 1.65f) < .0001f,
            $"{route} preserves recenter across seated and standing changes");

        if (failure == Failure.None)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (ulong t = 2000; t < 3000; ++t)
            {
                Feed(t, t % 40 == 0 ? -.9f : 0, t % 40 < 20 ? .85f : .15f);
                assert(host.Tick(.011f, true, 0) && host.LastSixDofSnapshot.TimestampNs == t &&
                    host.LastCalibratedSixDofSnapshot.Valid && host.LastPointerRayState.Valid &&
                    host.LastComfortOutput.Valid && host.LastComfortOutput.VignetteIntensity > 0,
                    "Each frame advances every input feature");
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            assert(allocated == 0 && host.WeaponMountDiagnostics.FramesApplied == 1001,
                $"{route} all features applied for 1000 ticks, allocated {allocated} B");
            Feed(3000, .95f, .9f);
            assert(host.Tick(.011f, true, 0) && host.LastPointerRayState.Pressed && host.ComfortController.SnapLatched,
                "Focus loss begins with a pressed pointer and latched snap");
            host.Tick(.05f, false, 0);
            assert(!host.LastPointerRayState.Valid && !host.LastPointerRayState.Pressed && host.LastPointerRayState.JustReleased,
                "Focus loss releases the pointer immediately");
            for (int i = 1; i < 40; ++i) host.Tick(.05f, false, 0);
            assert(!host.ComfortController.SnapLatched && host.LastComfortOutput.VignetteIntensity == 0 &&
                !host.LastPointerRayState.JustReleased, "Focus loss clears the snap and vignette without replaying release");
        }

        transport.HapticsActive = 1;
        transport.Sequence = 1;
        transport.LeftAmp = .5f;
        Feed(4000, 0, .9f);
        assert(host.Tick(.011f, true, 0) && host.LastPointerRayState.Pressed, "Pointer pressed before stop");
        var stopped = host;
        NativeInputPointerRayState terminal = default;
        bool Release() => NativeInputPointerRayWiring.TryShutdownHostPreservingPointerRelease(ref host, ref terminal, route, log);
        if (failure != Failure.None)
        {
            if (failure == Failure.Restore) target.LocalRotationSetter = q => throw new InvalidOperationException("restore");
            else sink.Fail = true;
            assert(!Release() && host != null && !host.Active && !sink.Fail, $"{route} retains the host after {failure}");
            if (failure == Failure.Restore)
                assert(host.WeaponMountRestorePending && message.Contains("weaponMountRestorePending=True"), "Reports pending restore");
            target.LocalRotationSetter = null;
            var held = NativeInputPointerRayWiring.ReadPointerRayState(host, ref terminal);
            assert(!held.Valid && !held.Pressed && held.JustReleased, "Terminal release survives failed teardown");
        }
        assert(Release() && host == null && transport.ResetCalls == 1 &&
            target.position.x == 10 && target.position.y == 20 && target.position.z == 30,
            $"{route} restores the target and retires native input once after {failure}");
        var state = NativeInputPointerRayWiring.ReadPointerRayState(host, ref terminal);
        assert(!state.Valid && !state.Pressed && state.JustReleased && state.Hand == NativeInputMountHand.Right &&
            !stopped.Active && !stopped.LastSixDofSnapshot.Valid && !stopped.LastComfortOutput.Valid &&
            !stopped.ComfortController.SnapLatched && stopped.ComfortController.CurrentVignetteIntensity == 0,
            $"{route} clears controllers and preserves the terminal release after {failure}");
    }
}
