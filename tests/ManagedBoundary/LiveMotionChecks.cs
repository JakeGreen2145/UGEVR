using System;
using Ugevr;
using Ugevr.Roomscale;
using UnityEngine;
using static NativeInputFixtures;

static class LiveMotionChecks
{
    sealed class Sink : INativeInputHapticsSink
    {
        public int Stops, Pulses;
        public bool Right;
        public float Duration, Level;
        public void EmitPulse(bool right, float amplitude, float seconds, float frequency)
        {
            ++Pulses;
            Right = right;
            Level = amplitude;
            Duration = seconds;
        }
        public void StopAll() { ++Stops; }
    }

    static MotionSettings Settings(string movement, string turn = "snap") =>
        new MotionSettings((key, fallback) => key == "Movement" ? movement : key == "Aim" ? "two-right" :
            key == "Turn" ? turn : fallback);

    public static void Run(Action<bool, string> check)
    {
        var preferences = new MotionSettings((_, value) => value);
        var modes = new RuntimeAutoDetect.Motion(preferences);
        var active = modes.Resolve(true);
        check(preferences.Aim == "auto" && preferences.Turn == "auto" && preferences.HapticsMode == "auto" &&
            preferences.Movement == "auto" && modes.Automatic && !modes.Resolve(false).Enabled &&
            active.Aim == "right" && active.Turn == "snap" && active.SnapDegrees == 30 && active.Haptics &&
            active.Movement == "off" && !active.Roomscale && active.HandBumpAction == "off",
            "Automatic motion is dormant until tracked and never takes over the character motor");
        var disabled = new RuntimeAutoDetect.Motion(new MotionSettings((key, value) => key switch {
            "Aim" or "Turn" or "Movement" => "off", "Haptics" => "false", _ => value }));
        check(!disabled.Automatic && !disabled.Resolve(true).Enabled, "Explicit off survives connection");
        foreach (var bad in new[] { ("AimTarget", "../remote"), ("AimTarget", "/global"), ("Turn", "45"),
            ("SnapDegrees", "NaN"), ("SmoothDegreesPerSecond", "361"), ("MoveSpeed", "-1"), ("BlockingLayers", "1.5") })
        {
            bool rejected = false;
            try { MotionSettings.Validate(bad.Item1, bad.Item2); } catch (FormatException) { rejected = true; }
            check(rejected, "Invalid motion profile " + bad.Item1);
        }

        var source = new FakeControllerSource { RightX = 1 };
        var bridge = new RecordingTransport();
        var xr = new OpenXrSixDofPoseAdapter();
        var head = MakeYawPose(0, 1, 0, -90, 1);
        var left = MakeYawPose(.6f, 1, -.4f, 90, 1);
        var right = MakeYawPose(.2f, 1, -.4f, 0, 1);
        xr.UpdatePoses(1, ref head, ref left, ref right);
        var output = new Sink();
        var mount = NativeInputWeaponMountConfig.DefaultRightHand();
        mount.RestoreLocalBaseline = true;
        var host = new NativeInputRuntimeHost(
            new NativeInputRoutingConfig { Profile = NativeInputRoutingProfile.GamepadFirst },
            new NativeInputCoordinatorBridge(true, bridge),
            source,
            optionalHapticsRouter: new NativeInputHapticsRouter(true, output),
            optionalSixDofProvider: new NativeInputSixDofPoseProvider(true, xr),
            optionalWeaponMountController: new NativeInputWeaponMountController(true, mount));
        var cfg = NativeInputLocomotionComfortConfig.DefaultSnapTurn();
        cfg.SnapAngleDegrees = 45;
        host.Motion = new MotionInput(Settings("head"));
        check(host.Start() && host.AttachComfortController(new NativeInputLocomotionComfortController(true, cfg)),
            "Motion host starts");
        void Tick(bool focus = true, NativeInputSixDofFlags flags = 0) => host.Tick(.02f, focus, flags);
        Tick();
        check(!host.Motion.Admitted && bridge.UpdateCalls == 0, "Held startup stick refused");
        source.RightX = 0;
        Tick();
        source.RightX = source.LeftY = 1;
        Tick();
        check(host.LastComfortOutput.YawDeltaDegrees == 45 && bridge.LastPair.Right.ThumbstickX == 0 &&
            bridge.LastPair.Left.ThumbstickX > .99 && Math.Abs(bridge.LastPair.Left.ThumbstickY) < 1e-5,
            "One snap, consumed turn axis, independent reflected head heading");
        double x = 0, y = .6, look = .9;
        host.Motion.TransformAxes(ref x, ref y, ref look);
        check(Math.Abs(x - .6) < 1e-5 && Math.Abs(y) < 1e-5 && look == 0, "Owned pad and native axes agree");
        Tick();
        check(host.LastComfortOutput.YawDeltaDegrees == 0, "Held stick cannot repeat snap");
        var origin = new TrackingOrigin { Center = new Position(0, 1, 0) };
        var anchor = new RigidPose(new Position(10, 0, 0), Orientation.Identity);
        check(host.Motion.Aim(host.LastSixDofSnapshot, anchor, origin, 2, false, out var aim) &&
            Math.Abs(aim.Position.X - 10.4) < 1e-5 && Math.Abs(aim.Position.Z - .8) < 1e-5 &&
            aim.Rotation.Rotate(new Position(0, 0, 1)).X > .99, "Solve in tracking metres before composing world aim");
        var target = new Transform { position = new Vector3(3, 4, 5), rotation = new Quaternion(0, 0, 0, 1) };
        check(host.ApplyWorldAim(target, aim) && target.position.x > 10, "Apply world-space motion mount");
        check(host.Pulse(true, 2, 1, 100) && output.Right && output.Duration == .1f && output.Level == 1,
            "Adapter rumble bounded to owned right hand");
        Tick(true, NativeInputSixDofFlags.UiPointerActive);
        check(output.Stops == 1 && !host.Pulse(true, 1, .1f, 80) && target.position.x == 3 &&
            bridge.LastPair.Right.Connected == 0, "Menu stops haptics, restores target and releases gameplay");
        Tick();
        check(!host.Motion.Admitted && !host.LastComfortOutput.SnapTurnTriggered, "Menu exit requires neutral");
        source.RightX = 0;
        Tick();
        check(!host.Motion.Admitted, "Deflected movement stick prevents rearm");
        source.LeftY = 0;
        Tick();
        check(host.Motion.Admitted, "Both sticks centered");
        Tick(false);
        source.RightX = 1;
        Tick();
        check(!host.Motion.Admitted && host.LastComfortOutput.YawDeltaDegrees == 0, "Focus regain requires neutral");
        source.RightX = 0;
        Tick();
        host.Motion = new MotionInput(Settings("off"));
        left = default;
        xr.UpdatePoses(2, ref head, ref left, ref right);
        Tick();
        check(host.Motion.Aim(host.LastSixDofSnapshot, anchor, origin, 1, false, out aim) &&
            aim.Rotation.Rotate(new Position(0, 0, 1)).Z > .99, "Missing support falls back to dominant orientation");
        xr.Clear();
        Tick();
        check(!host.Motion.Admitted && !host.Pulse(false, 1, .1f, 80), "Tracking loss ends motion admission");
        left = MakeYawPose(.6f, 1, -.4f, 90, 3);
        xr.UpdatePoses(3, ref head, ref left, ref right);
        host.Motion = new MotionInput(Settings("body", "smooth"));
        cfg.TurnMode = NativeInputTurnMode.Smooth;
        cfg.SmoothTurnDegreesPerSecond = 95;
        host.ComfortController.UpdateConfig(cfg);
        Tick();
        source.RightX = 1;
        Tick();
        check(Math.Abs(host.LastComfortOutput.YawDeltaDegrees - 1.9) < 1e-5 &&
            bridge.LastPair.Right.ThumbstickX == 0, "Calibrated smooth yaw is integrated once");
        Tick(false);
        Tick();
        check(host.LastComfortOutput.YawDeltaDegrees == 0, "Smooth turn stays disarmed through focus loss");
        host.Motion = new MotionInput(active);
        host.ComfortController.UpdateConfig(NativeInputLocomotionComfortConfig.DefaultSnapTurn());
        source.RightX = source.LeftY = 0;
        source.Connected = false;
        Tick();
        check(!host.Motion.Admitted && bridge.LastPair.Right.Connected == 0, "Disconnect releases synthesized input");
        source.Connected = true;
        Tick();
        source.RightX = source.LeftY = source.RightTrigger = 1;
        Tick(true, NativeInputSixDofFlags.RightHandAttached | NativeInputSixDofFlags.ManagedRightTrigger);
        check(host.Motion.Admitted && host.Motion.Aim(host.LastSixDofSnapshot, anchor, origin, 1, false, out aim) &&
            bridge.Profile == (uint)NativeInputRoutingProfile.GamepadFirst && bridge.LastPair.Left.ThumbstickY == 1 &&
            bridge.LastPair.Right.ThumbstickX == 0 && bridge.LastPair.Right.Trigger == 1 &&
            bridge.SixDofFlags == (uint)(NativeInputSixDofFlags.RightHandAttached | NativeInputSixDofFlags.ManagedRightTrigger),
            "Auto aim and gamepad movement coexist, with VR channel ownership sent separately");
        source.RightX = source.LeftY = source.RightTrigger = 0;
        Tick();
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; ++i)
        {
            source.Connected = (i & 1) != 0;
            if (modes.Resolve(source.Connected).Enabled != source.Connected) throw new Exception("Auto state");
            Tick();
        }
        check(GC.GetAllocatedBytesForCurrentThread() == allocated && host.Motion.Admitted,
            "Automatic disconnect and neutral reconnect allocate zero bytes");
        host.Shutdown("test");

        var snapshot = new NativeInputSixDofSnapshot { Hmd = head, LeftHand = MakeYawPose(0, 0, 0, 90, 2), RightHand = right };
        var leftAim = new RuntimeAutoDetect.Motion(new MotionSettings((key, value) =>
            key == "Aim" ? "left" : value));
        var leftOnly = new NativeInputControllerPair { Left = new NativeInputHandState { Connected = 1 } };
        check(new MotionInput(leftAim.Resolve(true)).Route(ref leftOnly, snapshot),
            "Automatic turning does not require a second hand for explicit left aim");
        var aimOnly = new MotionInput(Settings("off", "off"));
        var single = new NativeInputControllerPair();
        single.Left.Connected = 1;
        check(!aimOnly.Route(ref single, snapshot), "Pose alone cannot claim a disconnected dominant controller");
        single.Right.Connected = 1;
        single.Left.Connected = 0;
        check(aimOnly.Route(ref single, snapshot) && aimOnly.Aim(snapshot, anchor, origin, 1, false, out aim) &&
            aim.Rotation.Rotate(new Position(0, 0, 1)).Z > .99, "Disconnected support pose cannot influence aim");
        single.Left.Connected = 1;
        single.Right.ThumbstickX = 1;
        check(!aimOnly.Route(ref single, snapshot), "A returning support hand forces neutral admission");
        foreach (string reference in new[] { "head", "left", "right", "body" })
        {
            var mapper = new MotionInput(Settings(reference));
            var pair = new NativeInputControllerPair();
            pair.Left.Connected = pair.Right.Connected = 1;
            mapper.Route(ref pair, snapshot);
            pair.Left.ThumbstickY = 1;
            check(mapper.Route(ref pair, snapshot) &&
                (reference == "head" ? pair.Left.ThumbstickX > .99 :
                 reference == "left" ? pair.Left.ThumbstickX < -.99 : pair.Left.ThumbstickY > .99),
                "Independent heading " + reference);
        }

        var room = new HorizontalRoomscale();
        var view = new MotionView();
        int moves = 0;
        Position Sweep(Position request) { ++moves; return request * .5; }
        room.Step(1, default(Position), Orientation.Identity, 2, Transition.None, Sweep);
        var step = room.Step(2, new Position(.2, 0, 0), Orientation.Identity, 2, Transition.None, Sweep);
        view.Correct(Orientation.Identity, step.ViewCorrection);
        anchor.Position += step.Accepted;
        var tracked = new RigidPose(new Position(.2, 1, 0), Orientation.Identity);
        var before = TrackingMath.ComposeEye(view.Anchor(anchor), tracked, MotionView.Center, origin, 2, false);
        check(Math.Abs(before.Position.X - 10.4) < 1e-5 && moves == 1, "Accepted displacement is counted once");
        var turned = view.Turn(anchor, tracked, origin, 2, false, 45);
        var after = TrackingMath.ComposeEye(turned, tracked, MotionView.Center, origin, 2, false);
        check(Math.Abs(after.Position.X - before.Position.X) < 1e-5 &&
            Math.Abs(after.Position.Z - before.Position.Z) < 1e-5, "Snap around physical head with blocked residual");
        room.Step(2, new Position(.3, 0, 0), Orientation.Identity, 2, Transition.None, Sweep);
        room.Step(3, new Position(3, 0, 0), Orientation.Identity, 2, Transition.Rebase, Sweep);
        check(moves == 1, "No replay on second eye or teleport");
        view.Recenter();
        check(view.Anchor(anchor).Position.X == anchor.Position.X, "Disable removes virtual correction");
    }
}
