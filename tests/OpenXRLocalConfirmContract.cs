using System;
using System.Collections.Generic;
using System.Globalization;
using Ugevr;
using Mapping = Ugevr.OpenXRLocalConfirmSource;
using Menu = Ugevr.OpenXRLocalMenuAction;
using Phase = Ugevr.OpenXRLocalPhase;
using Direction = Ugevr.OpenXRLocalDirection;
using Stick = Ugevr.OpenXRLocalStick;
using Modifier = Ugevr.OpenXRLocalModifier;
using Output = Ugevr.OpenXRLocalVectorOutput;
using Button = Ugevr.OpenXRLocalGameButton;
using ButtonSource = Ugevr.OpenXRLocalButtonSource;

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
                Check(input.MenuAction == Menu.None && !input.Confirm && input.Trigger == 0 && !input.South && !input.DpadShifted &&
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

    // A cooperative fixture responds to game-side button edges, not raw hands.
    // Each command replaces both motor levels. A held button never renews one.
    sealed class RumblePlayer : IOpenXRLocalPlayer
    {
        internal OpenXRLocalFeedback Recorder;
        internal OpenXRLocalFeedback.SoftwareHost Host;
        internal int Calls, Cancellations;
        bool south, west;

        public bool AcceptOpenXR(OpenXRLocalEvent e)
        {
            ++Calls;
            if (e.Phase == Phase.Cancelled) {
                ++Cancellations;
                Check(Host.Closed && Host.Left.Intensity==0 && Host.Right.Intensity==0,
                      "hand output survived cancellation");
                return true;
            }
            bool low = e.South && !south, high = e.West && !west;
            south = e.South;
            west = e.West;
            if (!low && !high) return true;
            Check(Recorder.StageRumble(this, e, OpenXRLocalSource.Gamepad, 42, 1, 1) ==
                  OpenXRLocalRumbleResult.WrongSource, "accepted another slot");
            Check(Recorder.StageRumble(this, e, OpenXRLocalSource.OpenXR, 0, low ? .25f : 0, high ? .75f : 0) ==
                  OpenXRLocalRumbleResult.Staged && !Host.TryConsume(), "feedback before player acceptance");
            return true;
        }
    }

    static void RumbleTrace(uint profile)
    {
        long clock = 0;
        int frame = 0;
        var slot = new OpenXRLocalDelivery();
        var player = new RumblePlayer();
        var link = slot.Bind(player, () => true);
        player.Recorder = link.RecordAddressedFeedback(player, OpenXRLocalSource.OpenXR, 0, () => clock);
        var host = player.Host = player.Recorder.OpenSoftwareHost(player, OpenXRLocalHands.Both);
        var pad = new Pad();
        var mapper = new OpenXRGameplay(() => pad, false);
        Action<int,uint,uint> submit = (ms, left, right) => {
            clock = ms;
            ++frame;
            var pair = new ActionPair {
                Generation=7, Number=(ulong)frame, DisplayTime=frame*11000000L, Profile=profile,
                Left=new ActionHand { Primary=left }, Right=new ActionHand { Primary=right }
            };
            Check(slot.UseOpenXR(pair, 1, frame) && !slot.UseOpenXR(pair, 1, frame), "second eye rumble");
            mapper.Consume(pair);
            Check(mapper.Refusal==null, "rumble mapper refused");
            if (pad.HasOwnedDevice) slot.Publish(pair, 1, pad.ReadDual());
            Check(player.Calls==Math.Max(0,frame-2), "rumble admission or duplicate");
        };
        Action<int,bool,float,float> observe = (ms, consume, left, right) => {
            clock = ms;
            Check(host.TryConsume()==consume && !host.TryConsume(), "duplicate or missing motor command");
            var l = host.Left;
            var r = host.Right;
            Check(!host.ActuatorAvailable && l.FrequencyHz==80 && r.FrequencyHz==160 &&
                  l.Intensity==left && r.Intensity==right, "wrong hand or deadline at " + ms);
            Console.WriteLine("software rumble profile={0} ms={1} left80={2} right160={3} consumed={4} closed={5}",
                              profile, ms, l.Intensity, r.Intensity, consume, host.Closed);
        };
        submit(1,0,0); submit(2,0,0); submit(3,0,0);
        observe(3,false,0,0);
        submit(10,1,0);
        observe(35,true,.25f,0); // Late consumption cannot extend the commit deadline.
        submit(60,1,0);
        submit(109,0,0);
        observe(109,false,.25f,0);
        observe(110,false,0,0);
        submit(120,0,1);
        observe(120,true,0,.75f);
        submit(155,0,1);
        observe(155,false,0,.75f);
        submit(160,1,1); // Only South rose. Stop the right hand before consumption.
        Check(host.Left.Intensity==0 && host.Right.Intensity==0 && host.Right.Stops==1, "late silent-channel stop");
        Console.WriteLine("software rumble profile={0} ms={1} rightStops={2} before consumption",
                          profile, clock, host.Right.Stops);
        observe(170,true,.25f,0);
        submit(190,0,0);
        submit(200,1,1);
        observe(200,true,.25f,.75f);
        observe(260,false,.25f,.75f);
        slot.Revoke();
        observe(260,false,0,0);
        mapper.Cancel();
        Check(mapper.Drain(1) && pad.CleanupConfirmed && player.Cancellations==1 &&
              player.Recorder.Accepted==4 && host.Left.Pulses==3 && host.Right.Pulses==2 &&
              host.Left.Stops==1 && host.Right.Stops==2, "pulse, expiry or stop accounting");
        Console.WriteLine("PASS paired game edges to independent software hands profile={0}", profile);
    }

    static void MenuAndVector()
    {
        var slot = new OpenXRLocalDelivery();
        var player = new Player();
        var link = slot.Bind(player, () => true);
        link.MapVector(player, Stick.Move, Modifier.West, Direction.Right, Output.Confirm);
        Reject(() => link.MapPauseSelect(player));
        long time = 0;
        Action<bool,bool,double,Menu,bool,bool> sample = (west, south, x, menu, confirm, shifted) => {
            time += 100000000;
            slot.Publish(new ActionPair { Generation=1, Number=(ulong)(time/100000000), DisplayTime=time, Profile=1 },
                         0, new OwnedDualPadState { Pad=new OwnedPadState { ButtonDown=west, X=x }, SouthDown=south });
            var e = player.Last;
            Check(e.MenuAction == menu && e.Confirm == confirm && e.DpadShifted == shifted &&
                  e.Dpad == Direction.None && !e.West && !e.South && e.MoveX == (shifted ? 0 : x),
                  "West and vector ownership at " + time);
        };
        sample(false,false,0,Menu.None,false,false);
        sample(true,false,1,Menu.None,true,true);
        sample(false,false,1,Menu.None,false,true);
        sample(false,false,0,Menu.None,false,true);
        slot.Revoke();

        var next = slot.Bind(player, () => true);
        next.MapPauseSelect(player);
        Reject(() => next.MapVector(player, Stick.Move, Modifier.West, Direction.Right, Output.Confirm));
        // A refused association must leave both the shift and Confirm available.
        next.MapVector(player, Stick.Move, Modifier.South, Direction.Right, Output.Confirm);
        sample(false,false,0,Menu.None,false,false);
        sample(true,true,1,Menu.None,true,true);
        sample(false,true,1,Menu.Select,true,true);
        sample(false,false,1,Menu.None,false,true);
        sample(false,false,0,Menu.None,false,true);
        sample(true,false,.5,Menu.None,false,false);
        for (int i=0;i<9;++i) sample(true,true,1,Menu.None,false,true);
        sample(true,true,0,Menu.Pause,false,true);
        sample(true,true,1,Menu.None,true,true);
        slot.Revoke();
        Check(player.Cancellations==2 && player.Presses==3 && player.Releases==2,
              "shared cancellation emitted an extra edge");
        Console.WriteLine("PASS West reservation both orders, independent South shift, Select/Pause and cancellation");
    }

    static void PauseSelect(uint profile)
    {
        var slot = new OpenXRLocalDelivery();
        var player = new Player();
        var link = slot.Bind(player, () => true);
        Reject(() => link.MapPauseSelect(new Player()));
        link.MapPauseSelect(player);
        Reject(() => link.MapPauseSelect(player));
        Reject(() => link.MapDpad(player, Stick.Move, Modifier.West));
        var pad = new Pad();
        var mapper = new OpenXRGameplay(() => pad, false);
        int frame = 0;
        long time = 0;
        Action<long,bool,Menu> send = (delta, down, expected) => {
            time += delta;
            ++frame;
            var pair = new ActionPair {
                Generation=1, Number=(ulong)frame, DisplayTime=time, Profile=profile,
                Left=new ActionHand { X=frame>3 ? .6f : 0 },
                Right=new ActionHand { Primary=down ? 1u : 0u }
            };
            Check(slot.UseOpenXR(pair, 0, frame) && !slot.UseOpenXR(pair, 0, frame), "duplicate menu sample");
            mapper.Consume(pair);
            Check(mapper.Refusal == null && mapper.Current.HasValue, "menu mapper");
            if (pad.HasOwnedDevice) slot.Publish(mapper.Current.Value, 0, pad.ReadDual());
            Check(player.Calls == Math.Max(0, frame-2), "menu admission or duplicate");
            if (frame <= 3) return;
            var e = player.Last;
            Check(e.MenuAction == expected && !e.West && !e.Start && !e.Confirm &&
                  Math.Abs(e.MoveX-.5) < .00001, "menu action or reserved button leaked at " + frame);
        };
        for (int i=0;i<3;++i) send(11000000,false,Menu.None);
        // Release just below one second, exactly at threshold, then hold beyond it.
        for (int attempt=0;attempt<3;++attempt) {
            send(11000000,true,Menu.None);
            for (int i=0;i<4;++i) send(200000000,true,Menu.None);
            send(attempt==0 ? 199999999 : 200000000,attempt==2,attempt==0 ? Menu.Select : Menu.Pause);
        }
        send(100000000,true,Menu.None);
        send(11000000,false,Menu.None);
        send(11000000,true,Menu.None);
        send(200000001,true,Menu.None);
        send(11000000,true,Menu.None);
        send(11000000,false,Menu.None);
        send(11000000,true,Menu.None);
        send(11000000,false,Menu.Select);
        send(11000000,true,Menu.None);
        slot.Revoke();
        mapper.Cancel();
        Check(mapper.Drain(5) && pad.CleanupConfirmed && player.Cancellations==1 &&
              player.Last.Phase==Phase.Cancelled, "interrupted West hold");

        var shifted = slot.Bind(player, () => true);
        shifted.MapDpad(player, Stick.Look, Modifier.West);
        Reject(() => shifted.MapPauseSelect(player));
        shifted.Dispose();
        var fresh = slot.Bind(player, () => true);
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState());
        Reject(() => fresh.MapPauseSelect(player));
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState { Pad=new OwnedPadState { ButtonDown=true } });
        Check(player.Last.West && player.Last.MenuAction==Menu.None, "inherited West reservation");
        slot.Close();
        Console.WriteLine("PASS {0} West Select/Pause threshold, one-shot, interruption and cancellation",
                          profile==1 ? "Touch" : "Index");
    }

    static void Analog(uint profile, bool custom = false)
    {
        var slot = new OpenXRLocalDelivery();
        var player = new Player();
        var link = slot.Bind(player, () => true);
        if (custom) link.MapTriggerConfirm(player, .625, .375);
        else link.MapConfirm(player, Mapping.RightTrigger);
        var pad = new Pad();
        var mapper = new OpenXRGameplay(() => pad, false);
        // Held at startup, neutral admission, threshold chatter, partial
        // release, attempted re-press, return to rest and a second pull.
        float[] levels = custom
            ? new float[] { 1, 0, 0, 0, .4f, .624f, .625f, .624f, .375f, .374f, .95f, .02f, 1 }
            : new float[] { 1, 0, 0, 0, .4f, .79f, .8f, .75f, .6f, .59f, .95f, .02f, 1 };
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
        Console.WriteLine("PASS {0} confirm presses=2 releases=1 cancellations=1{1}", profile == 1 ? "Touch" : "Index",
                          custom ? " custom thresholds and proportional pressure" : "");
    }

    static void ThresholdSelection()
    {
        var slot = new OpenXRLocalDelivery();
        var player = new Player();
        var link = slot.Bind(player, () => true);
        foreach (var pair in new[] {
            new[] { double.NaN, .4 }, new[] { .8, double.NaN },
            new[] { double.PositiveInfinity, .4 }, new[] { .8, double.NegativeInfinity },
            new[] { 1.01, .4 }, new[] { .8, .02 }, new[] { .5, .5 }, new[] { .4, .5 }
        }) {
            try { link.MapTriggerConfirm(player, pair[0], pair[1]); }
            catch (ArgumentOutOfRangeException) { continue; }
            throw new Exception("invalid thresholds accepted");
        }
        Reject(() => link.MapTriggerConfirm(new Player(), .625, .375));
        link.MapTriggerConfirm(player, 1, .5);
        Reject(() => link.MapTriggerConfirm(player, .7, .4));
        Reject(() => link.MapConfirm(player, Mapping.SouthButton));
        Reject(() => link.MapVector(player, Stick.Move, Modifier.West, Direction.Right, Output.Confirm));
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState());
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState { RightTrigger=.99 });
        Check(!player.Last.Confirm && player.Last.Trigger==.99, "failed configuration mutated press");
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState { RightTrigger=1 });
        Check(player.Last.Confirm, "full pressure unavailable");
        slot.Revoke();

        var fresh = slot.Bind(player, () => true);
        fresh.MapConfirm(player, Mapping.RightTrigger);
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState());
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState { RightTrigger=.8 });
        Check(player.Last.Confirm, "replacement inherited press threshold");
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState { RightTrigger=.55 });
        Check(!player.Last.Confirm, "replacement inherited release threshold");
        slot.Revoke();
        var late = slot.Bind(player, () => true);
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState());
        Reject(() => late.MapTriggerConfirm(player, .625, .375));
        slot.Close();
        Console.WriteLine("PASS threshold validation, exclusive selection and restored defaults");
    }

    static void StickRadii(uint profile, float move, float look)
    {
        var slot = new OpenXRLocalDelivery();
        var player = new Player();
        var link = slot.Bind(player, () => true);
        Reject(() => link.MapStickDeadzones(new Player(), move, look));
        foreach (float invalid in new[] { .099f, .801f, float.NaN, float.PositiveInfinity, float.NegativeInfinity }) {
            foreach (bool first in new[] { true, false }) {
                try { link.MapStickDeadzones(player, first ? invalid : move, first ? look : invalid); }
                catch (ArgumentOutOfRangeException) { continue; }
                throw new Exception("invalid radius accepted");
            }
        }
        link.MapStickDeadzones(player, move, look);
        Reject(() => link.MapStickDeadzones(player, .2f, .2f));
        var pad = new Pad();
        var mapper = new OpenXRGameplay(() => pad, false);
        int frame = 0;
        Action<float,float,double,double> send = (x,y,expectedX,expectedY) => {
            ++frame;
            var pair = new ActionPair {
                Generation=1, Number=(ulong)frame, DisplayTime=frame*11000000L, Profile=profile,
                Left=new ActionHand { X=x }, Right=new ActionHand { Y=-y }
            };
            Check(slot.UseOpenXR(pair, 0, frame) && !slot.UseOpenXR(pair, 0, frame), "duplicate radius sample");
            mapper.Consume(pair, slot.MoveDeadzone, slot.LookDeadzone);
            Check(mapper.Refusal == null && mapper.Current.HasValue, "radius mapper");
            if (pad.HasOwnedDevice) slot.Publish(mapper.Current.Value, 0, pad.ReadDual());
            Check(player.Calls == Math.Max(0,frame-6), "neutral admission used wrong radius");
            if (frame < 7) return;
            var e = player.Last;
            Check(Math.Abs(e.MoveX-expectedX)<.000001 && Math.Abs(e.LookY+expectedY)<.000001 &&
                  e.LookX==0 && e.MoveY==0 && e.Frame==(ulong)frame, "individual radial response at " + frame);
        };
        const float delta = 1f/1024;
        send(move+delta,0,0,0);
        send(move,look,0,0);
        send(0,0,0,0);
        send(0,look+delta,0,0);
        for (int i=0;i<3;++i) send(move,look,0,0);
        send(move-delta,look-delta,0,0);
        send(move,look,0,0);
        send(move+delta,look,delta/(1.0-move),0);
        send(move,look+delta,0,delta/(1.0-look));
        send((1+move)/2,(1+look)/2,.5,.5);
        slot.Revoke();
        mapper.Cancel();
        Check(mapper.Drain(1) && pad.CleanupConfirmed && player.Cancellations==1, "radius cancellation");
        var fresh = slot.Bind(player, () => true);
        Check(slot.MoveDeadzone==.2 && slot.LookDeadzone==.2, "inherited stick radii");
        Check(slot.UseOpenXR(new ActionPair(),0,frame+1), "fresh selection");
        Reject(() => fresh.MapStickDeadzones(player, move, look));
        slot.Close();
        Console.WriteLine("PASS profile={0} Move={1} Look={2} below/at/above and neutral admission", profile, move, look);
    }

    static void IdleHandoff(uint profile)
    {
        var slot = new OpenXRLocalDelivery();
        var player = new Player();
        var link = slot.Bind(player, () => true);
        link.MapPauseSelect(player);
        var pair = new ActionPair { Generation=1, Profile=profile };
        int frame = 0;
        Action<long,OwnedDualPadState,bool> submit = (delta, pad, idle) => {
            ++frame;
            ++pair.Number;
            pair.DisplayTime += delta;
            Check(slot.UseOpenXR(pair, 1, frame) && !slot.UseOpenXR(pair, 1, frame), "duplicate idle frame");
            slot.Publish(pair, 1, pad);
            Check(link.CanHandBack(player, frame)==idle && !link.CanHandBack(player, frame+1),
                  "stale or premature idle decision " + frame);
        };
        var rest = new OwnedDualPadState();
        for (int i=0;i<5;i++) submit(200000000, rest, false);
        submit(200000000, new OwnedDualPadState { Pad=new OwnedPadState { ButtonDown=true } }, false);
        Check(!player.Last.West, "reserved button leaked");
        for (int i=0;i<5;i++) submit(200000000, rest, false);
        submit(200000001, rest, false); // Silence is not inactivity.
        for (int i=0;i<4;i++) submit(200000000, rest, false);
        submit(200000000, new OwnedDualPadState { LookY=.0001 }, false);
        for (int i=0;i<5;i++) submit(200000000, rest, false);
        ++pair.Generation;
        for (int i=0;i<5;i++) submit(200000000, rest, false);
        submit(199999999, rest, false);
        submit(1, rest, true);
        Reject(() => link.CanHandBack(new Player(), frame));
        link.Dispose();
        Check(!link.CanHandBack(player, frame) && player.Cancellations==1, "stale owner");

        var gamepad = slot.Bind(player, () => true);
        gamepad.DeviceId = 42;
        gamepad.LastUnityFrame = frame;
        gamepad.MapConfirm(player, Mapping.SouthButton);
        int calls = player.Calls;
        for (int i=0;i<=5;i++) {
            player.Cached = new LocalGamepadSample {
                DeviceId=42, UnityFrame=frame+i, Sequence=(ulong)i+1,
                State=new OwnedDualPadState { Pad=new OwnedPadState { Added=true, Enabled=true }, SouthDown=i==1 || i==5 }
            };
            ++pair.Number;
            pair.DisplayTime += 11000000;
            Check(!slot.UseOpenXR(pair, 1, frame+i) && !slot.UseOpenXR(pair, 1, frame+i) &&
                  player.Calls==calls+Math.Max(0,i-3), "handback admission or duplicate");
        }
        Check(player.Presses==1 && player.Last.Source==OpenXRLocalSource.Gamepad, "pad did not own press");
        gamepad.Dispose(); // Deliberate OpenXR takeover while held.
        frame += 5;
        var renewed = slot.Bind(player, () => true);
        renewed.LastUnityFrame = frame;
        renewed.MapConfirm(player, Mapping.RightTrigger);
        var device = new Pad();
        var mapper = new OpenXRGameplay(() => device, false);
        calls = player.Calls;
        Check(!slot.UseOpenXR(pair, 1, frame), "selection frame reused");
        for (int i=1;i<=5;i++) {
            ++pair.Number;
            pair.DisplayTime += 11000000;
            pair.Right.Trigger = i==1 || i==5 ? 1 : 0;
            Check(slot.UseOpenXR(pair, 1, frame+i) && !slot.UseOpenXR(pair, 1, frame+i), "duplicate takeover");
            mapper.Consume(pair);
            if (device.HasOwnedDevice) slot.Publish(pair, 1, device.ReadDual());
            Check(player.Calls==calls+Math.Max(0,i-3), "takeover admission");
        }
        Check(player.Last.Source==OpenXRLocalSource.OpenXR && player.Last.Confirm, "renewed press missing");
        slot.Revoke();
        slot.Close();
        mapper.Cancel();
        Check(mapper.Drain(10) && device.CleanupConfirmed && player.Presses==2 && player.Releases==0 &&
              player.Cancellations==3 && !player.Last.Confirm, "idle handoff stuck or released");
        Console.WriteLine("PASS idle handback, deliberate takeover and loss profile={0} presses=2 releases=0 cancellations=3", profile);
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

    static void Reject(Action change)
    {
        try { change(); } catch (InvalidOperationException) { return; }
        throw new Exception("invalid association accepted");
    }

    static void RejectButtonMap(Action change)
    {
        try { change(); } catch (ArgumentException) { return; }
        throw new Exception("unsupported or duplicate button association accepted");
    }

    static void ButtonMapLimits()
    {
        var slot = new OpenXRLocalDelivery();
        var player = new Player();
        var link = slot.Bind(player, () => true);
        var valid = new OpenXRLocalButtonMap(ButtonSource.LeftGrip, Button.North);
        Reject(() => link.MapButtons(new Player(), new[] { valid }));
        Reject(() => link.MapButtons(player, new OpenXRLocalButtonMap[0]));
        RejectButtonMap(() => link.MapButtons(player, new[] { new OpenXRLocalButtonMap((ButtonSource)6, Button.South) }));
        RejectButtonMap(() => link.MapButtons(player, new[] { new OpenXRLocalButtonMap(ButtonSource.LeftGrip, Button.None) }));
        RejectButtonMap(() => link.MapButtons(player, new[] { new OpenXRLocalButtonMap(ButtonSource.LeftGrip, Button.North | Button.East) }));
        RejectButtonMap(() => link.MapButtons(player, new[] { new OpenXRLocalButtonMap(ButtonSource.LeftGrip, (Button)256) }));
        RejectButtonMap(() => link.MapButtons(player, new[] { valid, new OpenXRLocalButtonMap(ButtonSource.LeftGrip, Button.West) }));
        RejectButtonMap(() => link.MapButtons(player, new[] { valid, new OpenXRLocalButtonMap(ButtonSource.RightPrimary, Button.North) }));
        link.DeviceId = 9;
        Reject(() => link.MapButtons(player, new[] { valid }));
        link.DeviceId = 0;
        var original = new[] { valid, new OpenXRLocalButtonMap(ButtonSource.RightPrimary, Button.South) };
        link.MapButtons(player, original);
        original[0] = new OpenXRLocalButtonMap(ButtonSource.LeftGrip, Button.East);
        link.MapConfirm(player, Mapping.SouthButton);
        Reject(() => link.MapButtons(player, new[] { valid }));
        var neutral = new OwnedDualPadState();
        var pair = new ActionPair { Generation=1, Number=1, Profile=1, DisplayTime=11000000L };
        Check(slot.UseOpenXR(pair, 1, 1), "map rejected neutral pair");
        slot.Publish(pair, 1, neutral);
        pair.Left.Squeeze = .8f;
        pair.Right.Primary = 1;
        pair.Number++;
        pair.DisplayTime += 11000000;
        Check(slot.UseOpenXR(pair, 1, 2), "map rejected valid controls");
        slot.Publish(pair, 1, neutral);
        Check(player.Last.GameButtons == (Button.North | Button.South) && player.Last.South && player.Last.Confirm,
            "button map was mutable or did not drive the mapped South alias");
        pair.Left.Squeeze = float.NaN;
        pair.Number++;
        pair.DisplayTime += 11000000;
        Check(!slot.UseOpenXR(pair, 1, 3) && !link.Bound && player.Cancellations == 1 &&
            player.Last.GameButtons == Button.None, "invalid capability data leaked held buttons");
        var late = slot.Bind(player, () => true);
        pair.Left.Squeeze = 0;
        Check(slot.UseOpenXR(pair, 1, 3), "unmapped replacement unavailable");
        Reject(() => late.MapButtons(player, new[] { valid }));
        late.Dispose();
        var unknown = slot.Bind(player, () => true);
        unknown.MapButtons(player, new[] { valid });
        pair.Profile = 3;
        Check(!slot.UseOpenXR(pair, 1, 4) && !unknown.Bound && player.Cancellations == 1,
            "unsupported profile invented a remap or a pre-admission cancellation");
        Console.WriteLine("PASS explicit button map validation, ownership, immutable selection and refusal");
    }

    sealed class ButtonTracePlayer : IOpenXRLocalPlayer
    {
        internal readonly List<string> Trace = new List<string>();
        internal Button Held;
        internal int Calls;
        readonly Button expected;
        internal ButtonTracePlayer(Button expected) { this.expected = expected; }

        public bool AcceptOpenXR(OpenXRLocalEvent input)
        {
            ++Calls;
            Check(input.Source == OpenXRLocalSource.OpenXR && input.DeviceId == 0 && !input.Start &&
                (input.GameButtons == Button.None || input.GameButtons == expected) &&
                input.South == ((input.GameButtons & Button.South) != 0) &&
                input.East == ((input.GameButtons & Button.East) != 0) &&
                input.West == ((input.GameButtons & Button.West) != 0), "unexpected game button receipt");
            if (input.Phase == Phase.Admitted) {
                Check(Held == Button.None && input.GameButtons == Button.None, "non-neutral button admission");
                Trace.Add("admit");
            } else if (input.Phase == Phase.Cancelled) {
                Check(input.GameButtons == Button.None, "button loss was not neutral");
                Trace.Add(Held == expected ? "cancel" : "close");
            } else if (Held != input.GameButtons) {
                Trace.Add(input.GameButtons == Button.None ? "release" : "press");
            }
            Held = input.GameButtons;
            return true;
        }
    }

    static void ButtonTrace(uint profile, ButtonSource source, Button output)
    {
        var slot = new OpenXRLocalDelivery();
        var player = new ButtonTracePlayer(output);
        var peer = new ButtonTracePlayer(output);
        var pad = new Pad();
        var mapper = new OpenXRGameplay(() => pad, false);
        var maps = new[] { new OpenXRLocalButtonMap(source, output) };
        var link = slot.Bind(player, () => true);
        link.MapButtons(player, maps);
        Reject(() => slot.Bind(peer, () => true));
        int frame = 0;
        ulong generation = 1;
        bool digital = source == ButtonSource.LeftPrimary || source == ButtonSource.RightPrimary;
        Action<float> submit = level => {
            var pair = new ActionPair { Generation=generation, Number=(ulong)++frame, Profile=profile,
                DisplayTime=frame*11000000L };
            switch (source) {
                case ButtonSource.LeftPrimary: pair.Left.Primary=(uint)level; break;
                case ButtonSource.RightPrimary: pair.Right.Primary=(uint)level; break;
                case ButtonSource.LeftTriggerClick: pair.Left.Trigger=level; break;
                case ButtonSource.RightTriggerClick: pair.Right.Trigger=level; break;
                case ButtonSource.LeftGrip: pair.Left.Squeeze=level; break;
                case ButtonSource.RightGrip: pair.Right.Squeeze=level; break;
                default: throw new Exception("uncovered source");
            }
            Check(slot.UseOpenXR(pair, generation, frame) && !slot.UseOpenXR(pair, generation, frame),
                "button delivered more than once per frame");
            mapper.Consume(pair);
            Check(mapper.Refusal == null, "button mapper refused");
            if (pad.HasOwnedDevice) slot.Publish(pair, generation, pad.ReadDual());
        };

        submit(1);
        Check(player.Calls == 0, "held input opened first binding");
        submit(0); submit(0); submit(0);
        if (!digital) {
            submit(.79f);
            Check(player.Held == Button.None, "button pressed below the threshold");
        }
        submit(digital ? 1 : .8f);
        Check(player.Held == output, "button did not press at the threshold");
        submit(digital ? 1 : .6f);
        Check(player.Held == output, "button released inside the hold band");
        submit(digital ? 0 : .59f);
        Check(player.Held == Button.None, "button did not clear below the release threshold");
        submit(1); submit(1);
        slot.Revoke();
        mapper.Cancel();
        Check(mapper.Drain(1) && pad.CleanupConfirmed, "button release drain failed");
        ++generation;
        slot.Bind(player, () => true).MapButtons(player, maps);
        int before = player.Calls;
        submit(1); submit(0); submit(0);
        Check(player.Calls == before, "reconnect replayed a held button");
        submit(0); submit(1); submit(1); submit(0);
        Check(string.Join(",", player.Trace.ToArray()) == "admit,press,release,press,cancel,admit,press,release" &&
            peer.Calls == 0, "wrong game button transition trace");
        Console.WriteLine("button profile={0} source={1} output={2} transitions={3}", profile, source, output,
            string.Join(",", player.Trace.ToArray()));
        slot.Close();
        mapper.Cancel();
        Check(mapper.Drain(2) && pad.CleanupConfirmed && player.Trace[player.Trace.Count-1] == "close",
            "button trace leaked resources or a held state at closure");
    }

    static void ButtonTraces()
    {
        var outputs = new[] { Button.South, Button.East, Button.West, Button.North,
            Button.LeftStickClick, Button.RightStickClick, Button.LeftShoulder, Button.RightShoulder };
        var sources = new[] { ButtonSource.RightPrimary, ButtonSource.LeftPrimary, ButtonSource.RightTriggerClick,
            ButtonSource.LeftTriggerClick, ButtonSource.LeftPrimary, ButtonSource.RightPrimary,
            ButtonSource.LeftGrip, ButtonSource.RightGrip };
        for (uint profile=1; profile<=2; ++profile)
            for (int index=0; index<outputs.Length; ++index)
                ButtonTrace(profile, sources[index], outputs[index]);
    }

    sealed class JitterPlayer : IOpenXRLocalPlayer
    {
        internal OpenXRLocalEvent Last;
        internal int Calls;

        public bool AcceptOpenXR(OpenXRLocalEvent input)
        {
            ++Calls;
            Last = input;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "WEST_CONFIRM profile={0} generation={1} frame={2} phase={3} source={4} device={5} west={6} confirm={7} trigger={8:F3}",
                input.Profile, input.Generation, input.Frame, input.Phase, input.Source, input.DeviceId,
                input.West ? 1 : 0, input.Confirm ? 1 : 0, input.Trigger));
            return true;
        }
    }

    static void WestConfirmJitter(uint profile)
    {
        // The independent log oracle also consumes this sequence from a cooperating player.
        var slot = new OpenXRLocalDelivery();
        var player = new JitterPlayer();
        var peer = new JitterPlayer();
        var pad = new Pad();
        var mapper = new OpenXRGameplay(() => pad, false);
        Action connect = () => {
            var link = slot.Bind(player, () => true);
            link.MapButtons(player, new[] { new OpenXRLocalButtonMap(ButtonSource.RightPrimary, Button.West) });
            link.MapConfirm(player, Mapping.RightTrigger);
            Reject(() => slot.Bind(peer, () => true));
        };
        int frame = 0;
        ulong generation = 1;
        Action<bool,float,Phase?,bool> submit = (west, pressure, phase, confirm) => {
            ++frame;
            int prior = player.Calls;
            var pair = new ActionPair {
                Generation=generation, Number=(ulong)frame, Profile=profile, DisplayTime=frame*11000000L,
                Right=new ActionHand { Primary=west ? 1u : 0u, Trigger=pressure }
            };
            Check(slot.UseOpenXR(pair, generation, frame) && !slot.UseOpenXR(pair, generation, frame),
                "jitter delivered twice in an eye pair");
            mapper.Consume(pair);
            Check(mapper.Refusal == null && mapper.Current.HasValue, "jitter source refused");
            if (pad.HasOwnedDevice) slot.Publish(mapper.Current.Value, generation, pad.ReadDual());
            Check(player.Calls == prior + (phase.HasValue ? 1 : 0) && peer.Calls == 0,
                "jitter sample missed its local phase or reached the peer");
            if (!phase.HasValue) return;
            var e = player.Last;
            Check(e.Generation == generation && e.Frame == (ulong)frame && e.Profile == profile &&
                e.Phase == phase.Value && e.Source == OpenXRLocalSource.OpenXR && e.DeviceId == 0 &&
                e.GameButtons == (west ? Button.West : Button.None) && e.West == west && e.Confirm == confirm &&
                Math.Abs(e.Trigger - (pressure <= .02f ? 0 : pressure)) < .000001 &&
                !e.Start && e.MenuAction == Menu.None && e.Dpad == Direction.None,
                "jitter changed a sibling button, crossed the wrong threshold or lost analog pressure");
        };
        Action cancel = () => {
            int prior = player.Calls;
            slot.Revoke();
            Check(player.Calls == prior + 1 && player.Last.Phase == Phase.Cancelled &&
                player.Last.Generation == generation && player.Last.Frame == (ulong)frame &&
                player.Last.GameButtons == Button.None && !player.Last.Confirm && player.Last.Trigger == 0,
                "jitter cancellation leaked held state or changed identity");
            mapper.Cancel();
            Check(mapper.Drain(1) && pad.CleanupConfirmed, "jitter backend cleanup failed");
        };

        connect();
        submit(true, .9f, null, false);
        submit(false, 0, null, false); submit(false, 0, null, false);
        submit(false, 0, Phase.Admitted, false);
        submit(true, .79f, Phase.Sample, false);
        submit(true, .81f, Phase.Sample, true);
        submit(true, .799f, Phase.Sample, true);
        submit(true, .601f, Phase.Sample, true);
        submit(true, .599f, Phase.Sample, false);
        submit(false, .81f, Phase.Sample, false);
        submit(false, .021f, Phase.Sample, false);
        submit(false, .8f, Phase.Sample, false);
        submit(false, .019f, Phase.Sample, false);
        submit(true, .8f, Phase.Sample, true);
        submit(true, .75f, Phase.Sample, true);
        cancel();

        ++generation;
        connect();
        submit(true, .9f, null, false);
        submit(false, 0, null, false); submit(false, 0, null, false);
        submit(false, 0, Phase.Admitted, false);
        submit(true, .81f, Phase.Sample, true);
        submit(false, .599f, Phase.Sample, false);
        cancel();
    }

    static void Association(uint profile)
    {
        var player = new Player();
        var slot = new OpenXRLocalDelivery();
        var link = slot.Bind(player, () => true);
        bool touch = profile == 1;
        var stick = touch ? Stick.Move : Stick.Look;
        var modifier = touch ? Modifier.West : Modifier.South;
        var match = touch ? Direction.Right : Direction.Down;
        var output = touch ? Output.Confirm : Output.DpadLeft;
        Reject(() => link.MapVector(new Player(), stick, modifier, match, output));
        Reject(() => link.MapVector(player, stick, modifier, Direction.None, output));
        Reject(() => link.MapVector(player, stick, modifier, (Direction)99, output));
        Reject(() => link.MapVector(player, stick, modifier, match, Output.None));
        Reject(() => link.MapVector(player, stick, modifier, match, (Output)99));
        Reject(() => link.MapConfirm(player, Mapping.StickDirection));
        link.MapVector(player, stick, modifier, match, output);
        Reject(() => link.MapVector(player, stick, modifier, match, Output.DpadUp));
        Reject(() => link.MapDpad(player, stick, modifier));
        if (touch) Reject(() => link.MapConfirm(player, Mapping.RightTrigger));

        var pad = new Pad();
        var mapper = new OpenXRGameplay(() => pad, false);
        // Wrong direction, reversal, center, press, hold, modifier release,
        // bounce, center, free movement, center and a second held press.
        float[] axis = { 0,0,0, -1,1,0, .841f,.7f,1,1,0, .6f,0,1 };
        for (int i=0; i<axis.Length; ++i) {
            uint button = (i>=3 && i<=7) || i==9 || i==13 ? 1u : 0u;
            var pair = new ActionPair {
                Generation=1, Number=(ulong)i+1, DisplayTime=(i+1)*11000000L, Profile=profile,
                Left=new ActionHand { X=touch ? axis[i] : 0, Primary=touch ? 0 : button },
                Right=new ActionHand { Y=touch ? 0 : -axis[i], Primary=touch ? button : 0 }
            };
            Check(slot.UseOpenXR(pair, 0, i) && !slot.UseOpenXR(pair, 0, i), "duplicate vector sample");
            mapper.Consume(pair);
            Check(mapper.Refusal == null && mapper.Current.HasValue, "vector source");
            if (pad.HasOwnedDevice) slot.Publish(mapper.Current.Value, 0, pad.ReadDual());
            Check(player.Calls == Math.Max(0, i-1), "vector admission or duplicate");
            if (i < 2) continue;
            var e = player.Last;
            bool firing = i==6 || i==7 || i==13;
            Check(e.ConfirmSource == (touch ? Mapping.StickDirection : Mapping.None) &&
                  e.Confirm == (touch && firing) && e.Dpad == (!touch && firing ? Direction.Left : Direction.None) &&
                  e.DpadShifted == ((i>=3 && i<=10) || i==13) &&
                  !e.West && !e.South && !e.East && !e.Start && e.Trigger == 0 &&
                  e.MoveY == 0 && e.LookX == 0 &&
                  Math.Abs(e.MoveX - (touch && i==11 ? .5 : 0)) < .00001 &&
                  Math.Abs(e.LookY - (!touch && i==11 ? -.5 : 0)) < .00001, "vector leakage at " + i);
        }
        slot.Revoke();
        mapper.Cancel();
        Check(mapper.Drain(1) && pad.CleanupConfirmed && player.Cancellations == 1 &&
              player.Presses == (touch ? 2 : 0) && player.Releases == (touch ? 1 : 0) &&
              player.DirectionPresses == (touch ? 0 : 2) && player.DirectionReleases == (touch ? 0 : 1),
              "vector edge count or cancellation");

        var fresh = slot.Bind(player, () => true);
        fresh.MapConfirm(player, Mapping.RightTrigger);
        Reject(() => fresh.MapVector(player, stick, modifier, match, Output.Confirm));
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState());
        Reject(() => fresh.MapVector(player, stick, modifier, match, Output.DpadRight));
        slot.Publish(new ActionPair(), 0, new OwnedDualPadState {
            Pad=new OwnedPadState { X=1, ButtonDown=true }, LookY=-1, SouthDown=true
        });
        Check(!player.Last.DpadShifted && player.Last.MoveX==1 && player.Last.LookY==-1 &&
              player.Last.South && player.Last.West && !player.Last.Confirm, "inherited vector mapping");
        slot.Close();
        Console.WriteLine("PASS vector {0} + {1} {2} -> {3}, release tail and cancellation", modifier, stick, match, output);
    }

    static void VectorOutputs()
    {
        var outputs = new[] { Output.DpadUp, Output.DpadRight, Output.DpadDown, Output.DpadLeft };
        var expected = new[] { Direction.Up, Direction.Right, Direction.Down, Direction.Left };
        for (int i=0; i<outputs.Length; ++i) {
            var slot = new OpenXRLocalDelivery();
            var player = new Player();
            var link = slot.Bind(player, () => true);
            link.MapConfirm(player, Mapping.SouthButton);
            Reject(() => link.MapVector(player, Stick.Move, Modifier.South, Direction.Up, outputs[i]));
            link.MapVector(player, Stick.Move, Modifier.West, Direction.Up, outputs[i]);
            slot.Publish(new ActionPair(), 0, new OwnedDualPadState());
            slot.Publish(new ActionPair(), 0, new OwnedDualPadState {
                Pad=new OwnedPadState { ButtonDown=true, Y=.8 }, LookX=.375, SouthDown=true
            });
            var e = player.Last;
            Check(e.Dpad == expected[i] && !e.West && e.MoveY == 0 && e.LookX == .375 &&
                  e.Confirm && e.South, "remap changed independent controls");
            slot.Close();
        }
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

    static void StickTrace(uint profile, bool swapped)
    {
        var slot = new OpenXRLocalDelivery();
        var player = new Player();
        slot.Bind(player, () => true);
        var pad = new Pad();
        var mapper = new OpenXRGameplay(() => pad, swapped);
        int frame = 0;
        Action<float,float,float,float,double,double,double,double> send =
            (lx,ly,rx,ry,expectedLX,expectedLY,expectedRX,expectedRY) => {
            ++frame;
            var pair = new ActionPair {
                Generation=7, Number=(ulong)frame, DisplayTime=frame*11000000L, Profile=profile,
                Left=new ActionHand { X=lx, Y=ly }, Right=new ActionHand { X=rx, Y=ry }
            };
            Check(slot.UseOpenXR(pair, 0, frame) && !slot.UseOpenXR(pair, 0, frame), "second eye repeated sticks");
            mapper.Consume(pair);
            Check(mapper.Refusal == null && mapper.Current.HasValue, "two-stick source refusal");
            if (pad.HasOwnedDevice) slot.Publish(mapper.Current.Value, 0, pad.ReadDual());
            Check(player.Calls == Math.Max(0,frame-2), "two-stick delivery count");
            if (frame < 3) return;
            var e = player.Last;
            Check(e.Phase == (frame==3 ? Phase.Admitted : Phase.Sample) && e.Source==OpenXRLocalSource.OpenXR &&
                  e.Frame==pair.Number && e.Profile==profile && e.DisplayTime==pair.DisplayTime && e.Generation==7 &&
                  !e.West && !e.South && !e.East && !e.Start && !e.Confirm && e.Trigger==0 &&
                  !e.DpadShifted && e.Dpad==Direction.None && e.MenuAction==Menu.None, "stick identity or extra action");
            Check(Math.Abs(e.MoveX-(swapped ? expectedRX : expectedLX))<.000001 &&
                  Math.Abs(e.MoveY-(swapped ? expectedRY : expectedLY))<.000001 &&
                  Math.Abs(e.LookX-(swapped ? expectedLX : expectedRX))<.000001 &&
                  Math.Abs(e.LookY-(swapped ? expectedLY : expectedRY))<.000001, "two-stick response at " + frame);
            Console.WriteLine("sticks profile={0} swapped={1} frame={2} move={3:F5},{4:F5} look={5:F5},{6:F5}",
                              profile, swapped, frame, e.MoveX, e.MoveY, e.LookX, e.LookY);
        };
        for (int i=0;i<3;++i) send(0,0,0,0, 0,0,0,0);
        send( 1,0, 0,-1,  1,0, 0,-1);
        send(-1,0, 0, 1, -1,0, 0, 1);
        send(0, 1,-1,0, 0, 1,-1,0);
        send(0,-1, 1,0, 0,-1, 1,0);
        // Fixed reference vectors. The 3:4 diagonal has length 0.5 before
        // the default deadzone and 0.375 after it. The other stick clips.
        send(.3f,.4f, -1,.75f, .225,.3, -.8,.6);
        send(1,-1, 1,1, .70710678,-.70710678, .70710678,.70710678);
        send(1,-1, 1,1, .70710678,-.70710678, .70710678,.70710678);
        send(-.75f,-1, 0,0, -.6,-.8, 0,0);
        send(0,0, -.4f,.3f, 0,0, -.3,.225);
        send(0,0,0,0, 0,0,0,0);
        Check(player.Last.MoveX==0 && player.Last.MoveY==0 && player.Last.LookX==0 && player.Last.LookY==0,
              "residual movement at rest");
        slot.Revoke();
        mapper.Cancel();
        Check(mapper.Drain(1) && mapper.Refusal==null && pad.CleanupConfirmed && player.Cancellations==1,
              "two-stick cleanup");
        Console.WriteLine("PASS two-stick extrema, simultaneous diagonals, clipping and neutral profile={0} swapped={1}",
                          profile, swapped);
    }

    static void Main()
    {
        RumbleTrace(1);
        RumbleTrace(2);
        Analog(1);
        Analog(2);
        Analog(1, true);
        Analog(2, true);
        ThresholdSelection();
        StickRadii(1, .125f, .5f);
        StickRadii(2, .8f, .1f);
        PauseSelect(1);
        PauseSelect(2);
        MenuAndVector();
        IdleHandoff(1);
        IdleHandoff(2);
        Limited();
        ShiftedPairs(1);
        ShiftedPairs(2);
        Association(1);
        Association(2);
        VectorOutputs();
        CardinalLimits();
        StickTrace(1, false);
        StickTrace(1, true);
        StickTrace(2, false);
        StickTrace(2, true);
        ButtonMapLimits();
        ButtonTraces();
        WestConfirmJitter(1);
        WestConfirmJitter(2);
        var unsupported = new OpenXRGameplay(() => { throw new Exception("unexpected admission"); }, false);
        unsupported.Consume(new ActionPair { Generation=1, Number=1, DisplayTime=1, Profile=3 });
        Check(unsupported.Refusal == "unsupported_profile", "invented XR fallback");
    }
}
