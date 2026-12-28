using System;
using System.Reflection;
using System.Runtime.InteropServices;
using Ugevr;
using Valve.VR;
using Hub = UnityEngine.InputSystem.InputSystem;
using Pad = UnityEngine.InputSystem.Gamepad;

static partial class RewiredFiveChecks
{
    // Exercise both production readers with the same scripted OpenVR table.
    static HmdMatrix34_t Point(double yaw, double pitch = 0)
    {
        double a = yaw * Math.PI / 180, b = pitch * Math.PI / 180;
        float c = (float)Math.Cos(a), s = (float)Math.Sin(a);
        float p = (float)Math.Cos(b), q = (float)Math.Sin(b);
        return new HmdMatrix34_t
        {
            m0 = c, m1 = -s*q, m2 = -s*p,
            m5 = p, m6 = -q,
            m8 = s, m9 = c*q, m10 = c*p
        };
    }

    internal static void CheckMotionSticks(Action<bool,string> check)
    {
        const ulong grip = 1UL << (int)EVRButtonId.k_EButton_Grip;
        var outer = GamePreset.Parse("outer-wilds-v1");
        var fire = GamePreset.Parse(GamePreset.MenuFirewatch);
        bool panel = false;
        Func<bool> captured = () => panel;
        foreach (var native in new[] { "gamepad", "hybrid", "kbm" })
        {
            var routing = NativeInputRoutingConfig.Resolve("disabled", native);
            check(MotionSticks.Create(outer, GameplayRoute.Gamepad, true, false, 4, 30, false, captured, routing.Enabled) == null &&
                  MotionSticks.Create(fire, GameplayRoute.Rewired, false, true, 4, 30, false, captured, routing.Enabled) == null,
                  "Native fallback owns the grips exclusively: " + native);
        }
        check(MotionSticks.Create(outer, GameplayRoute.Gamepad, false, false, 4, 30, false, captured) == null &&
              MotionSticks.Create(null, GameplayRoute.Gamepad, true, true, 4, 30, false, captured) == null &&
              MotionSticks.Create(outer, GameplayRoute.Rewired, true, true, 4, 30, false, captured) == null &&
              MotionSticks.Create(fire, GameplayRoute.Refused, true, true, 4, 30, false, captured) == null,
              "Grip controls need explicit opt-in and the matching paired preset");
        foreach (double full in new[] { double.NaN, double.PositiveInfinity, 9, 12, 61 })
            check(MotionSticks.Create(fire, GameplayRoute.Rewired, true, true, 12, full, false, captured) == null,
                "Invalid motion range keeps original sticks");

        foreach (bool move in new[] { true, false })
        {
            var motion = MotionSticks.Create(outer, GameplayRoute.Gamepad, move, !move, 2, 18, false, captured);
            double mx = 0, my = 0, lx = 0, ly = 0;
            void Tilt(double yaw, double pitch = 0)
            {
                var axis = OpenVrLegacyPairReader.TrackedForward(new TrackedDevicePose_t
                    { eTrackingResult = ETrackingResult.Running_OK, mDeviceToAbsoluteTracking = Point(yaw, pitch) });
                mx = move ? 0 : -.75;
                lx = move ? -.75 : 0;
                motion.Apply(1, false, grip, axis, grip, axis, ref mx, ref my, ref lx, ref ly);
            }
            Tilt(0);
            Tilt(10);
            check(Math.Abs((move ? mx : lx) - .5) < 1e-5 && (move ? lx : mx) == -.75,
                "Only the selected hand uses custom tilt sensitivity");
            Tilt(0,90);
            Tilt(10);
            check((move ? mx : lx) == 0, "Vertical pointing interrupts the selected hand until release");
        }

        var runtime = new Runtime();
        var table = runtime.Table();
        var joint = table.GetControllerStateWithPose;
        HmdMatrix34_t left = Point(0), right = Point(175);
        bool lost = false;
        table.GetControllerStateWithPose = delegate(ETrackingUniverseOrigin origin, uint index,
            ref VRControllerState_t state, uint size, ref TrackedDevicePose_t pose)
        {
            bool ok = joint(origin, index, ref state, size, ref pose);
            pose.eTrackingResult = lost && index == 2 ? ETrackingResult.Running_OutOfRange : ETrackingResult.Running_OK;
            pose.mDeviceToAbsoluteTracking = index == 2 ? left : right;
            return ok;
        };
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(IVRSystem)));
        try
        {
            Marshal.StructureToPtr(table, pointer, false);
            var system = new CVRSystem(pointer);
            Hub.Reset();
            var pad = new OpenVrDualGamepadDiagnostic(() => new PublicOwnedGamepad(Assembly.GetExecutingAssembly(),
                false, OuterGamepadCompatibilityProfile.LayoutPrefix, OwnedGamepadButton.West, true, true, true, true),
                5, .2, "refuse", true, true, true, true)
            {
                Motion = MotionSticks.Create(outer, GameplayRoute.Gamepad, true, true, 4, 30, false, captured),
                RepeatResume = true,
                Shortcuts = new CameraShortcuts((slot, x, y) => {}, () => {})
            };
            void Tick(double now)
            {
                var sample = OuterGamepadCompatibilityProfile.ReadDualSafely(system, OuterGamepadCompatibilityProfile.AnalogName);
                pad.Tick(true, true, 1, sample, now);
                Hub.NormalUpdate();
            }
            void Sticks(double mx, double my, double lx, double ly, string why)
            {
                var l = Pad.current.leftStick.Value;
                var r = Pad.current.rightStick.Value;
                check(Math.Abs(l.x-mx)<1e-5 && Math.Abs(l.y-my)<1e-5 &&
                    Math.Abs(r.x-lx)<1e-5 && Math.Abs(r.y-ly)<1e-5, why);
            }
            runtime.RightPressed = grip;
            Tick(0);
            check(pad.NeutralReads == 0, "Held grip prevents admission");
            runtime.RightPressed = 0;
            Tick(.01); Tick(.02); Tick(.03);
            runtime.LeftPressed = runtime.RightPressed = grip;
            Tick(.04);
            right = Point(178);
            Tick(.05);
            Sticks(0,0,0,0,"Grip captures a new center with angular deadzone");
            left = Point(0,-17);
            right = Point(-155);
            runtime.Trigger = .75f;
            runtime.RightPressed |= 128;
            Tick(.06);
            Sticks(0,.5,1,0,"Unchanged controller packets still update pitch and yaw across the wrap");
            check(Pad.current.rightTrigger.Value == .75f && Pad.current.buttonWest.isPressed,
                "Tilt preserves ordinary trigger pressure and interact");
            left = Point(-30,30);
            Tick(.07);
            Sticks(-Math.Sqrt(.5),-Math.Sqrt(.5),1,0,"Diagonal saturates radially");
            panel = true;
            Tick(.08);
            panel = false;
            Tick(.09);
            Sticks(0,0,0,0,"Captured tilt stays released through panel close");
            runtime.RightPressed = runtime.LeftPressed = 0;
            runtime.Trigger = 0;
            runtime.RX = 1;
            Tick(.10);
            Sticks(0,0,0,0,"Grip release cannot replay a deflected stick");
            runtime.RX = 0;
            Tick(.11);
            runtime.RX = -.6f;
            Tick(.12);
            Sticks(0,0,-.5,0,"Original stick action after centering");
            runtime.RX = 0;
            runtime.RightPressed = grip;
            Tick(.13);
            right = Point(-155,30);
            Tick(.14);
            Sticks(0,0,0,1,"Pitch raises look");
            lost = true;
            Tick(.15);
            Sticks(0,0,0,0,"Left hand tracking loss releases held right tilt");
            lost = false;
            right = Point(-140);
            Tick(.16);
            Sticks(0,0,0,0,"Tracking alone cannot restart held motion");
            runtime.RightPressed = 0;
            Tick(.17);
            runtime.RightPressed = grip;
            Tick(.18);
            right = Point(-170);
            Tick(.19);
            Sticks(0,0,-1,0,"New grip selects the current orientation");
            runtime.RightPressed |= 2;
            Tick(.20);
            Sticks(0,0,0,0,"Camera shortcut overrides active tilt");
            runtime.RightPressed = grip;
            Tick(.21);
            Sticks(0,0,0,0,"Shortcut release tail remains neutral");
            runtime.RightPressed = 0;
            Tick(.22);
            runtime.RightPressed = grip;
            Tick(.23);
            right = Point(-140);
            Tick(.24);
            Sticks(0,0,1,0,"Tilt rearmed");
            Tick(.5);
            Sticks(0,0,0,0,"Sample gap interrupts motion");
            runtime.RightPressed = 0;
            Tick(.51);
            runtime.RightPressed = grip;
            Tick(.52);
            right = Point(-170);
            Tick(.53);
            Sticks(0,0,-1,0,"Motion active at disable");
            pad.Pause("session_disabled", .54);
            Hub.NormalUpdate();
            pad.Tick(false,true,1,default,.55);
            check(pad.ReleaseObserved && Hub.Removes == 1, "Observed neutral before removal");
            pad = pad.ResumeOnce(.56);
            Tick(.57);
            check(pad.NeutralReads == 0, "Held grip blocks replacement");
            runtime.RightPressed = 0;
            Tick(.58); Tick(.59); Tick(.60);
            right = Point(0);
            runtime.RightPressed = grip;
            Tick(.61);
            Sticks(0,0,0,0,"No retained angle on replacement");
            right = Point(32);
            Tick(.62);
            Sticks(0,0,1,0,"Motion configured on replacement");
            pad.TrackingLost(1,.63);
            Hub.NormalUpdate();
            pad.Tick(false,true,1,default,.64);
            check(pad.ReleaseObserved && Hub.Removes == 2, "HMD tracking loss drains active motion");

            Rewired.ReInput.Reset();
            const string profile = PublicOwnedRewiredInput.ObservedMenuPairProfile;
            var adapter = new PublicOwnedRewiredInput(typeof(Rewired.ReInput).Assembly, new Rewired.InputManager_Base(),
                () => runtime.Clock, () => true, false, PublicOwnedRewiredInput.PairChannels(profile));
            var feed = new RewiredFiveInputDiagnostic(() => adapter, 5, .2, "refuse", false, profile, true)
            { Motion = MotionSticks.Create(fire, GameplayRoute.Rewired, true, true, 4, 30, true, captured) };
            void Pulse(double now, bool reserve = false)
            {
                runtime.Clock = now;
                var sample = OpenVrRewiredPairReader.ReadSafely(system, () => runtime.Clock, profile);
                feed.Tick(true, true, 1, sample, now, (_,_) => reserve);
                Rewired.ReInput.Pulse();
            }
            runtime.RightPressed = 0;
            left = right = Point(0);
            Pulse(1); Pulse(1.01); Pulse(1.02);
            runtime.LeftPressed = runtime.RightPressed = grip;
            Pulse(1.03);
            left = Point(30);
            right = Point(0,17);
            runtime.Trigger = .5f;
            Pulse(1.04);
            var state = adapter.CaptureReadback();
            check(state.FailedFields == 0 && state.PlayerAction29 > .99 && state.PlayerAction30 == 0 &&
                state.PlayerAction31 == 0 && Math.Abs(state.PlayerAction32.Value + .5) < 1e-5 &&
                state.PlayerAction17 == 0 && state.PlayerAction18 == 0 && state.PlayerAction36 == .5,
                "Rewired movement and inverted look reach actions without driving UI axes");
            var controller = Rewired.ReInput.controllers.CustomControllers[0];
            Pulse(1.05, true);
            check(Array.TrueForAll(controller.Values, v => v == 0), "Panel reservation releases all actions");
            Pulse(1.06);
            state = adapter.CaptureReadback();
            check(state.PlayerAction29 == 0 && state.PlayerAction32 == 0, "Panel close cannot replay held tilt");
            runtime.LeftPressed = runtime.RightPressed = 0;
            Pulse(1.07);
            runtime.LeftPressed = runtime.RightPressed = grip;
            Pulse(1.08);
            left = right = Point(0);
            Pulse(1.09);
            check(adapter.CaptureReadback().PlayerAction29 < -.99, "Rewired tilt rearmed");
            feed.Cancel("game_lifecycle_end",1.10);
            check(feed.RemoveAttempts == 1 && Rewired.ReInput.Subscribers == 0 &&
                Array.TrueForAll(controller.Values, v => v == 0), "Shutdown neutralizes and detaches Rewired motion");
        }
        finally
        {
            GC.KeepAlive(table);
            Marshal.FreeHGlobal(pointer);
            Hub.Reset();
            Rewired.ReInput.Reset();
        }
    }
}
