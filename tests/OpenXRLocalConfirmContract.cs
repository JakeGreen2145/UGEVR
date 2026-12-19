using System;
using Ugevr;
using Mapping = Ugevr.OpenXRLocalConfirmSource;
using Phase = Ugevr.OpenXRLocalPhase;

// Independent game-side edge counter. Cancellation never completes a release.
static class LocalConfirmContract
{
    sealed class Player : IOpenXRLocalPlayer, IOpenXRLocalGamepad
    {
        internal LocalGamepadSample Cached;
        internal OpenXRLocalEvent Last;
        internal int Calls, Presses, Releases, Cancellations;

        public bool TryGetLocalGamepad(out LocalGamepadSample sample)
        {
            sample = Cached;
            return true;
        }

        public bool AcceptOpenXR(OpenXRLocalEvent input)
        {
            ++Calls;
            if (input.Phase == Phase.Cancelled) {
                Check(!input.Confirm && input.Trigger == 0 && !input.South, "non-neutral cancellation");
                ++Cancellations;
            } else if (input.Confirm != Last.Confirm) {
                if (input.Confirm) ++Presses;
                else ++Releases;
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

    static void Main()
    {
        Analog(1);
        Analog(2);
        Limited();
        var unsupported = new OpenXRGameplay(() => { throw new Exception("unexpected admission"); }, false);
        unsupported.Consume(new ActionPair { Generation=1, Number=1, DisplayTime=1, Profile=3 });
        Check(unsupported.Refusal == "unsupported_profile", "invented XR fallback");
    }
}
