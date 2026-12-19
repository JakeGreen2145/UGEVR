using System;
using Ugevr;
using Mapping = Ugevr.OpenXRLocalConfirmSource;
using Phase = Ugevr.OpenXRLocalPhase;
using Direction = Ugevr.OpenXRLocalDirection;
using Stick = Ugevr.OpenXRLocalStick;
using Modifier = Ugevr.OpenXRLocalModifier;

// Independent game-side edge counter. Cancellation never completes a release.
static class LocalConfirmContract
{
    sealed class Player : IOpenXRLocalPlayer, IOpenXRLocalGamepad
    {
        internal LocalGamepadSample Cached;
        internal OpenXRLocalEvent Last;
        internal int Calls, Presses, Releases, Cancellations;
        internal int DirectionPresses, DirectionReleases;

        public bool TryGetLocalGamepad(out LocalGamepadSample sample)
        {
            sample = Cached;
            return true;
        }

        public bool AcceptOpenXR(OpenXRLocalEvent input)
        {
            ++Calls;
            if (input.Phase == Phase.Cancelled) {
                Check(!input.Confirm && input.Trigger == 0 && !input.South && !input.DpadShifted &&
                      input.Dpad == Direction.None && input.MoveX == 0 && input.MoveY == 0 &&
                      input.LookX == 0 && input.LookY == 0, "non-neutral cancellation");
                ++Cancellations;
            } else if (input.Confirm != Last.Confirm) {
                if (input.Confirm) ++Presses;
                else ++Releases;
            }
            if (input.Phase == Phase.Sample && input.Dpad != Last.Dpad) {
                if (input.Dpad == Direction.None) ++DirectionReleases;
                else ++DirectionPresses;
            }
            Last = input;
            return true;
        }
    }

    // The paired mapper writes here exactly as it does for the local route.
    sealed class Pad : IOwnedDualGamepad
    {
        OwnedDualPadState state;
        public string UnavailableReason { get { return null; } }
        public bool HasOwnedDevice { get { return state.Pad.Added; } }
        public bool NeedsCleanup { get { return HasOwnedDevice; } }
        public string CleanupStatus { get { return "synthetic"; } }
        public bool CleanupConfirmed { get { return !HasOwnedDevice; } }
        public void Add(bool prefer) { state.Pad.Added = state.Pad.Enabled = state.Pad.Current = true; }
        public void Remove() { Check(state.Neutral, "removed while held"); state = new OwnedDualPadState(); }
        public OwnedPadState Read() { throw new NotSupportedException(); }
        public void Queue(bool down, double x, double y) { throw new NotSupportedException(); }
        public OwnedDualPadState ReadDual() { return state; }
        public void QueueDual(bool down, double x, double y, double u, double v, bool south, bool east,
                              double pressure, bool pause)
        {
            state.Pad.X = x; state.Pad.Y = y; state.LookX = u; state.LookY = v;
            state.Pad.ButtonDown = down; state.SouthDown = south; state.EastDown = east;
            state.RightTrigger = pressure; state.StartDown = pause;
        }
    }

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    static void Analog(uint profile)
    {
        var slot = new OpenXRLocalDelivery();
        var player = new Player();
        var link = slot.Bind(player, () => true);
        link.MapConfirm(player, Mapping.RightTrigger);
        var pad = new Pad();
        var mapper = new OpenXRGameplay(() => pad, false);
        // Held at startup, neutral admission, threshold chatter, partial
        // release, attempted re-press, return to rest and a second pull.
        float[] levels = { 1, 0, 0, 0, .4f, .79f, .8f, .75f, .6f, .59f, .95f, .02f, 1 };
        const string expected = "0000001110001";
        for (int i = 0; i < levels.Length; ++i) {
            var pair = new ActionPair {
                Generation=1, Number=(ulong)i+1, DisplayTime=(i+1)*11000000L, Profile=profile,
                Left=new ActionHand { X=i==5 ? .6f : .19f, Primary=i==4 ? 1u : 0u },
                Right=new ActionHand { Trigger=levels[i] }
            };
            Check(slot.UseOpenXR(pair, 0, i) && !slot.UseOpenXR(pair, 0, i), "duplicate stereo");
            mapper.Consume(pair);
            Check(mapper.Refusal == null && mapper.Current.HasValue, "paired source refused");
            if (pad.HasOwnedDevice) slot.Publish(mapper.Current.Value, 0, pad.ReadDual());
            Check(player.Calls == Math.Max(0, i-2), "early admission or duplicate");
            if (i < 3) continue;
            var e = player.Last;
            Check(e.Frame == pair.Number && e.Profile == profile && e.ConfirmSource == Mapping.RightTrigger &&
                  e.Confirm == (expected[i] == '1') && e.South == (i == 4), "confirm edge or source");
            Check(e.Trigger == (i == 11 ? 0 : levels[i]) &&
                  Math.Abs(e.MoveX - (i == 5 ? .5 : 0)) < .00001, "lost analog or deadzone");
        }
        slot.Revoke();
        mapper.Cancel();
        Check(mapper.Drain(1) && mapper.Refusal == null && pad.CleanupConfirmed, "mapper cleanup");
        Check(player.Presses == 2 && player.Releases == 1 && player.Cancellations == 1 &&
              player.Last.ConfirmSource == Mapping.RightTrigger, "false release");
        Console.WriteLine("PASS {0} confirm presses=2 releases=1 cancellations=1", profile == 1 ? "Touch" : "Index");
    }

    static void Limited()
    {
        var slot = new OpenXRLocalDelivery();
        var player = new Player();
        var link = slot.Bind(player, () => true);
        link.DeviceId = 42;
        link.MapConfirm(player, Mapping.SouthButton);
        // Only a cached South button, with no trigger or stick input.
        for (int i=1; i<=9; ++i) {
            bool pressed = i==1 || i==5 || i==6 || i==8;
            player.Cached = new LocalGamepadSample {
                DeviceId=i==9 ? 43 : 42, Sequence=(ulong)i, UnityFrame=i,
                State=new OwnedDualPadState { Pad=new OwnedPadState { Added=true, Enabled=true }, SouthDown=pressed }
            };
            var pair = new ActionPair { Generation=1, Number=(ulong)i, Profile=1, DisplayTime=i*11000000L };
            Check(!slot.UseOpenXR(pair, 0, i) && !slot.UseOpenXR(pair, 0, i), "unexpected fallback");
            Check(player.Calls == Math.Max(0, i-3), "limited admission or duplicate");
            if (i >= 4)
                Check(player.Last.Confirm == pressed && player.Last.South == pressed && player.Last.Trigger == 0 &&
                      player.Last.DeviceId == 42 && player.Last.ConfirmSource == Mapping.SouthButton, "limited mapping");
        }
        Check(!link.Bound && player.Presses == 2 && player.Releases == 1 && player.Cancellations == 1,
              "wrong-slot cancellation");
        var fresh = slot.Bind(player, () => true);
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState());
        bool refused = false;
        try { fresh.MapConfirm(player, Mapping.RightTrigger); } catch (InvalidOperationException) { refused = true; }
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState { SouthDown=true, RightTrigger=1 });
        Check(refused && !player.Last.Confirm && player.Last.ConfirmSource == Mapping.None, "implicit rebind");
        slot.Close();
        Console.WriteLine("PASS button-only cached gamepad presses=2 releases=1 cancellations=1");
    }

    static void ShiftedPairs(uint profile)
    {
        bool move = profile == 1;
        var player = new Player();
        var slot = new OpenXRLocalDelivery();
        var link = slot.Bind(player, () => true);
        link.MapDpad(player, move ? Stick.Move : Stick.Look, move ? Modifier.West : Modifier.South);
        var pad = new Pad();
        var mapper = new OpenXRGameplay(() => pad, false);
        // Raw 0.6 maps to 0.5. The 0.2 radial deadzone puts the digital gate near raw 0.84.
        float[] axis = { 0, 0, 0, .6f, .19f, .839f, .841f, 1, 1, .19f, -.6f, 0, -1 };
        for (int i=0; i<axis.Length; ++i) {
            bool shifted = (i >= 5 && i <= 9) || i == 12;
            uint button = (i >= 5 && i <= 7) || i == 12 ? 1u : 0u;
            var pair = new ActionPair {
                Generation=2, Number=(ulong)i+1, DisplayTime=(i+1)*11000000L, Profile=profile,
                Left=new ActionHand { X=move ? axis[i] : 0, Primary=move ? 0 : button },
                Right=new ActionHand { Y=move ? 0 : axis[i], Primary=move ? button : 0 }
            };
            Check(slot.UseOpenXR(pair, 0, i) && !slot.UseOpenXR(pair, 0, i), "duplicate direction");
            mapper.Consume(pair);
            Check(mapper.Refusal == null && mapper.Current.HasValue, "paired direction source");
            if (pad.HasOwnedDevice) slot.Publish(mapper.Current.Value, 0, pad.ReadDual());
            Check(player.Calls == Math.Max(0, i-1), "direction admission");
            if (i < 2) continue;
            var e = player.Last;
            Direction expected = i==6 || i==7 ? (move ? Direction.Right : Direction.Up) :
                i==12 ? (move ? Direction.Left : Direction.Down) : Direction.None;
            Check(e.Dpad == expected && e.DpadShifted == shifted && !e.West && !e.South &&
                  Math.Abs((move ? e.MoveX : e.LookY) - (i==3 ? .5 : i==10 ? -.5 : 0)) < .00001,
                  "deadzone, modifier or release tail at " + i);
        }
        slot.Revoke();
        mapper.Cancel();
        Check(mapper.Drain(1) && mapper.Refusal == null && pad.CleanupConfirmed &&
              player.DirectionPresses == 2 && player.DirectionReleases == 1 && player.Cancellations == 1,
              "held direction became an ordinary release");
        Console.WriteLine("PASS {0} shifted stick, neutral tail and cancellation", move ? "Touch" : "Index");
    }

    static void CardinalLimits()
    {
        var player = new Player();
        var slot = new OpenXRLocalDelivery();
        var link = slot.Bind(player, () => true);
        link.DeviceId = 42;
        link.MapDpad(player, Stick.Look, Modifier.South);
        bool refused = false;
        try { link.MapConfirm(player, Mapping.SouthButton); } catch (InvalidOperationException) { refused = true; }
        Check(refused, "modifier also selected for confirm");
        int frame = 0;
        Action<double,double,bool,Direction,bool> send = (x,y,button,direction,shifted) => {
            ++frame;
            player.Cached = new LocalGamepadSample {
                DeviceId=42, UnityFrame=frame, Sequence=(ulong)frame,
                State=new OwnedDualPadState {
                    Pad=new OwnedPadState { Added=true, Enabled=true, X=frame>3 ? .375 : 0 },
                    SouthDown=button, LookX=x, LookY=y
                }
            };
            slot.UseOpenXR(new ActionPair { Generation=1, Number=(ulong)frame, Profile=1,
                DisplayTime=frame*11000000L }, 0, frame);
            if (frame <= 3) return;
            var e = player.Last;
            Check(e.Dpad == direction && e.DpadShifted == shifted && !e.South &&
                  e.LookX == (shifted ? 0 : x) && e.LookY == (shifted ? 0 : y) && e.MoveX == .375,
                  "cardinal boundary at " + frame);
        };
        for (int i=0;i<3;++i) send(0,0,false,Direction.None,false);
        send(.9,0,false,Direction.None,false);
        send(.9,0,true,Direction.None,true); // already moving
        send(0,0,true,Direction.None,true);
        send(.8,.8,true,Direction.None,true);
        send(.8,.251,true,Direction.None,true);
        send(.799,.25,true,Direction.None,true);
        send(.8,.25,true,Direction.Right,true);
        send(.6,0,true,Direction.Right,true);
        send(.599,0,true,Direction.None,true);
        send(-1,0,true,Direction.None,true); // cannot reverse without centering
        send(0,0,true,Direction.None,true);
        send(-.8,-.25,true,Direction.Left,true);
        send(0,0,true,Direction.None,true);
        send(.25,.8,true,Direction.Up,true);
        send(0,.9,false,Direction.None,true);
        send(0,-1,true,Direction.None,true); // modifier bounce
        send(0,0,false,Direction.None,true);
        send(-.25,-.8,true,Direction.Down,true);
        slot.Revoke();
        Check(player.DirectionPresses == 4 && player.DirectionReleases == 3 && player.Cancellations == 1,
              "cardinal counts");
        var fresh = slot.Bind(player, () => true);
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState());
        refused = false;
        try { fresh.MapDpad(player, Stick.Look, Modifier.South); } catch (InvalidOperationException) { refused = true; }
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState { LookX=1, SouthDown=true });
        Check(refused && player.Last.South && player.Last.LookX == 1 && !player.Last.DpadShifted &&
              player.Last.Dpad == Direction.None, "late mapping or inherited shift");
        slot.Close();
        Console.WriteLine("PASS four cardinal boundaries, modifier conflict and fresh binding");
    }

    static void Main()
    {
        Analog(1);
        Analog(2);
        Limited();
        ShiftedPairs(1);
        ShiftedPairs(2);
        CardinalLimits();
        var unsupported = new OpenXRGameplay(() => { throw new Exception("unexpected admission"); }, false);
        unsupported.Consume(new ActionPair { Generation=1, Number=1, DisplayTime=1, Profile=3 });
        Check(unsupported.Refusal == "unsupported_profile", "invented XR fallback");
    }
}
