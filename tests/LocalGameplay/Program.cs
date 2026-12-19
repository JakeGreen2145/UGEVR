using System;
using Ugevr;
using Ugevr.Gameplay;

static class Program
{
    static void Main()
    {
        var local = new object();
        var remote = new object();
        var paired = new object();
        var sample = new OwnedGameplayTick
        {
            Recipient = local, PairedSource = paired, Generation = 1, Tick = 1,
            IsLocalGameplay = true, Forward = 1,
            GameMuzzle = Pose(new Position(4, 5, 6), Math.PI),
            Head = Pose(default(Position), Math.PI / 2),
            LeftHand = Pose(new Position(0, 0, 1), -Math.PI / 2),
            RightHand = Pose(default(Position), Math.PI / 2)
        };
        using (var defaults = new LocalGameplayInput(local, paired, 1))
        {
            sample.AimToggleDown = true;
            try
            {
                using (new LocalGameplayInput(local, paired, 1)) { }
                throw new Exception("Second input owner admitted.");
            }
            catch (InvalidOperationException) { }
            Check(defaults.TryConsume(local, 1, sample, out GameplayIntent intent), "default admitted");
            Expected(intent, GameplayAim.Game, 0, 1, 0, -1);
            Check(intent.AimChange == GameplayAimChange.None, "toggle disabled by default");
            sample.AimToggleDown = false;
        }
        try
        {
            using (new LocalGameplayInput(local, paired, 1)) { }
            throw new Exception("Retired generation reopened.");
        }
        catch (InvalidOperationException) { }
        using (var input = new LocalGameplayInput(local, paired, 2, GameplayAim.TwoHandRightPrimary, GameplayMovement.Head))
        {
            Check(!input.TryConsume(local, 1, sample, out _), "retired sample after newer admission");
            sample.Generation = 2;
            sample.Tick = 2;
            Check(!input.TryConsume(remote, 2, sample, out _), "remote");
            Check(!input.TryConsume(local, 3, sample, out _), "stale");
            Check(input.TryConsume(local, 2, sample, out GameplayIntent intent), "fresh");
            Expected(intent, GameplayAim.TwoHandRightPrimary, 1, 0, 0, 1);
            Check(!input.TryConsume(local, 2, sample, out _), "duplicate");
            sample.Tick = 3;
            sample.LeftHand = null;
            Check(input.TryConsume(local, 3, sample, out intent), "support lost");
            Expected(intent, GameplayAim.RightHand, 1, 0, 1, 0);
            sample.Tick = 4;
            sample.Head = sample.RightHand = null;
            Check(input.TryConsume(local, 4, sample, out intent), "primary and movement pose lost");
            Expected(intent, GameplayAim.Game, 0, 0, 0, -1);
            sample.Tick = 5;
            sample.PairedSource = remote;
            Check(!input.TryConsume(local, 5, sample, out _), "source mismatch");
            sample.PairedSource = paired;
            sample.Generation = 1;
            Check(!input.TryConsume(local, 5, sample, out _), "generation mismatch");
            sample.Generation = 2;
            input.Dispose();
            Check(!input.TryConsume(local, 5, sample, out _), "disposed");
        }
        CheckToggle();
        CheckAimResponse();
        foreach (bool leftPrimary in new[] { false, true })
        {
            CheckCrossing(leftPrimary, false, false);
            CheckCrossing(leftPrimary, true, false);
            CheckCrossing(leftPrimary, false, true);
            CheckBackwardPass(leftPrimary);
        }
        Console.WriteLine("Local gameplay ownership, aim, movement and fallback checks passed.");
    }

    static void CheckBackwardPass(bool leftPrimary)
    {
        var local = new object();
        var source = new object();
        var two = leftPrimary ? GameplayAim.TwoHandLeftPrimary : GameplayAim.TwoHandRightPrimary;
        var sample = new OwnedGameplayTick {
            Recipient = local, PairedSource = source, Generation = 1, IsLocalGameplay = true,
            GameMuzzle = Pose(default(Position), 0)
        };
        using (var input = new LocalGameplayInput(local, source, 1, two))
        {
            Position Step(double x, double span)
            {
                var primary = Pose(default(Position), 0);
                var support = Pose(new Position(x, 0, -Math.Sqrt(span*span - x*x)), 0);
                sample.LeftHand = leftPrimary ? primary : support;
                sample.RightHand = leftPrimary ? support : primary;
                ++sample.Tick;
                Check(input.TryConsume(local, sample.Tick, sample, out var intent), "backward pass");
                var ray = intent.RayDirection;
                Near(ray.X*ray.X + ray.Y*ray.Y + ray.Z*ray.Z, 1);
                return ray;
            }
            double peak = 0;
            var last = Step(-1e-8, .1);
            Near(last.X, 1);
            foreach (double x in new[] { 0, 1e-8, .001, -.001, -1e-8, 1e-8 })
            {
                var ray = Step(x, .1);
                peak = Math.Max(peak, Math.Acos(Math.Min(1, last.X*ray.X + last.Y*ray.Y + last.Z*ray.Z))*180/Math.PI);
                last = ray;
            }
            Check(peak < .3, "backward mid-band flip");
            Near(Step(0, .2).Z, -1);
            Check(Step(-.04, .1).X < -.9, "negative turn entry");
            Near(Step(0, .1).X, -1);
            Near(Step(1e-8, .1).X, -1);
            Near(Step(0, .04).Z, 1);
            Near(Step(0, .1).X, 1);
            Check(Step(-.04, .1).X < -.9, "negative turn before loss");
            if (leftPrimary) sample.RightHand = null;
            else sample.LeftHand = null;
            ++sample.Tick;
            Check(input.TryConsume(local, sample.Tick, sample, out var fallback), "support loss");
            Near(fallback.RayDirection.Z, 1);
            Near(Step(0, .1).X, 1);
            Console.WriteLine("PASS {0} backward mid-band peak degrees={1:F5}", two, peak);
        }
    }

    static void CheckCrossing(bool leftPrimary, bool axial, bool filteredToggle)
    {
        var local = new object();
        var source = new object();
        var two = leftPrimary ? GameplayAim.TwoHandLeftPrimary : GameplayAim.TwoHandRightPrimary;
        var one = leftPrimary ? GameplayAim.LeftHand : GameplayAim.RightHand;
        var sample = new OwnedGameplayTick {
            Recipient = local, PairedSource = source, Generation = 1, IsLocalGameplay = true,
            Forward = 1, GameMuzzle = Pose(new Position(4, 5, 6), Math.PI)
        };
        using (var input = new LocalGameplayInput(local, source, 1, two, GameplayMovement.Game,
            filteredToggle, filteredToggle ? .04 : 0, 0))
        {
            GameplayIntent Step(int? offset)
            {
                sample.Tick += .01;
                var primary = Pose(default(Position), 0);
                double d = offset.GetValueOrDefault() * .001;
                RigidPose? support = offset.HasValue
                    ? (RigidPose?)Pose(axial ? new Position(0, 0, d) : new Position(d, 0, 0), .4)
                    : null;
                sample.LeftHand = leftPrimary ? primary : support;
                sample.RightHand = leftPrimary ? support : primary;
                Check(input.TryConsume(local, sample.Tick, sample, out var intent), "crossing sample");
                Near(intent.Forward, 1);
                Near(intent.Right, 0);
                Near(intent.RayOrigin.X, 4); Near(intent.RayOrigin.Y, 5); Near(intent.RayOrigin.Z, 6);
                var ray = intent.RayDirection;
                Near(ray.Y, 0);
                Near(ray.X*ray.X + ray.Z*ray.Z, 1);
                return intent;
            }
            if (filteredToggle)
            {
                Expected(Step(200), GameplayAim.Game, 0, 1, 0, -1);
                sample.AimToggleDown = true;
            }
            var previous = Step(200);
            Expected(previous, two, 0, 1, axial ? 0 : 1, axial ? 1 : 0);
            sample.AimToggleDown = false;
            double peak = 0;
            for (int i = 1; i <= 800; ++i)
            {
                int offset = Math.Abs(400 - i) - 200;
                var next = Step(offset);
                Check(next.EffectiveAim == (Math.Abs(offset) <= 50 ? one : two) &&
                    next.AimChange == GameplayAimChange.None, "false tracking loss or re-entry");
                var a = previous.RayDirection;
                var b = next.RayDirection;
                double change = Math.Atan2(Math.Abs(a.Z*b.X - a.X*b.Z), a.X*b.X + a.Z*b.Z) * 180 / Math.PI;
                peak = Math.Max(peak, change);
                if (!filteredToggle)
                {
                    if (Math.Abs(offset) <= 50) Expected(next, one, 0, 1, 0, 1);
                    if (Math.Abs(offset) == 100 && !axial)
                        Expected(next, two, 0, 1, Math.Sign(offset)*Math.Sqrt(.5), Math.Sqrt(.5));
                    if (Math.Abs(offset) >= 150)
                        Expected(next, two, 0, 1, axial ? 0 : Math.Sign(offset), axial ? Math.Sign(offset) : 0);
                }
                previous = next;
            }
            Check(peak > 1 && peak <= (axial ? 2.7 : 1.35), "angular discontinuity at crossing");
            Check(previous.RayDirection.X > .999 || axial, "support failed to regain aim");
            var lost = Step(null);
            Expected(lost, filteredToggle ? GameplayAim.Game : one, 0, 1, 0, filteredToggle ? -1 : 1);
            Check(lost.AimChange == (filteredToggle ? GameplayAimChange.TrackingLost : GameplayAimChange.None),
                "missing real support loss");
            var restored = Step(-200);
            if (filteredToggle) Expected(restored, GameplayAim.Game, 0, 1, 0, -1);
            else Expected(restored, two, 0, 1, axial ? 0 : -1, axial ? -1 : 0);
            Console.WriteLine("PASS {0} axial={1} filteredToggle={2} peak degrees per .001 unit={3:F5}",
                two, axial, filteredToggle, peak);
        }
    }

    static void CheckAimResponse()
    {
        var local = new object();
        var source = new object();
        var sample = new OwnedGameplayTick {
            Recipient = local, PairedSource = source, IsLocalGameplay = true, Forward = 1,
            GameMuzzle = Pose(new Position(4, 5, 6), Math.PI)
        };
        LocalGameplayInput Bind(double seconds, double pitch, bool toggle = false) =>
            new LocalGameplayInput(local, source, ++sample.Generation, GameplayAim.RightHand,
                GameplayMovement.Game, toggle, seconds, pitch);
        GameplayIntent Step(LocalGameplayInput input, double time, double? degrees)
        {
            sample.Tick = time;
            sample.RightHand = degrees.HasValue ? (RigidPose?)Pose(default(Position), degrees.Value * Math.PI/180) : null;
            Check(input.TryConsume(local, time, sample, out var result), "response sample");
            return result;
        }
        void Angle(GameplayIntent intent, double yaw)
        {
            Expected(intent, GameplayAim.RightHand, 0, 1, Math.Sin(yaw*Math.PI/180), Math.Cos(yaw*Math.PI/180));
            Console.WriteLine("Aim generation={0} seconds={1:F3} measured yaw={2:F3}",
                sample.Generation, sample.Tick, Math.Atan2(intent.RayDirection.X, intent.RayDirection.Z) * 180/Math.PI);
        }
        foreach (double invalid in new[] { double.NaN, double.PositiveInfinity, -1.0 })
        {
            try { using (Bind(invalid, 0)) { } throw new Exception("invalid half-life accepted"); }
            catch (ArgumentOutOfRangeException) { }
        }
        foreach (double invalid in new[] { double.NaN, double.NegativeInfinity, 90.01, -90.01 })
        {
            try { using (Bind(0, invalid)) { } throw new Exception("invalid pitch accepted"); }
            catch (ArgumentOutOfRangeException) { }
        }
        using (var slow = Bind(.1, 0))
        {
            Angle(Step(slow, 0, 0), 0);
            Angle(Step(slow, .1, 90), 45);
            Check(!slow.TryConsume(local, .1, sample, out _), "duplicate cannot advance");
            Check(!slow.TryConsume(new object(), .2, sample, out _), "peer cannot reset");
            Angle(Step(slow, .2, 90), 67.5);
            Expected(Step(slow, .21, null), GameplayAim.Game, 0, 1, 0, -1);
            Angle(Step(slow, .22, -90), -90);
            Check(!slow.TryConsume(local, .23, sample, out _), "stale owner input");
            Angle(Step(slow, .24, 0), 0);
            sample.IsLocalGameplay = false;
            sample.Tick = .25;
            Check(!slow.TryConsume(local, .25, sample, out _), "context loss");
            sample.IsLocalGameplay = true;
            Angle(Step(slow, .26, 90), 90);
        }
        using (var fast = Bind(.05, 0))
        {
            Angle(Step(fast, 0, 0), 0);
            Angle(Step(fast, .1, 90), 67.5);
            fast.CancelAimToggle();
            Angle(Step(fast, .2, 0), 0);
            Angle(Step(fast, .25, 180), 90);
        }
        using (var direct = Bind(0, 0))
        {
            Angle(Step(direct, 0, 0), 0);
            Angle(Step(direct, .001, -90), -90);
        }
        using (var corrected = Bind(0, 30))
        {
            var ray = Step(corrected, 0, 90).RayDirection;
            Near(ray.X, Math.Sqrt(.75)); Near(ray.Y, .5); Near(ray.Z, 0);
            sample.RightHand = new RigidPose(default(Position), new Orientation(0, 0, Math.Sqrt(.5), Math.Sqrt(.5)));
            sample.Tick = 1;
            Check(corrected.TryConsume(local, 1, sample, out var rolled), "rolled basis");
            Near(rolled.RayDirection.X, -.5); Near(rolled.RayDirection.Y, 0); Near(rolled.RayDirection.Z, Math.Sqrt(.75));
        }
        using (var toggle = Bind(.1, 0, true))
        {
            Expected(Step(toggle, 0, 0), GameplayAim.Game, 0, 1, 0, -1);
            sample.AimToggleDown = true;
            Angle(Step(toggle, .01, 90), 90);
            sample.AimToggleDown = false;
            Angle(Step(toggle, .11, 0), 45);
            sample.AimToggleDown = true;
            Expected(Step(toggle, .12, 90), GameplayAim.Game, 0, 1, 0, -1);
        }
        Console.WriteLine("PASS tracked aim step response, speed, bypass, pitch and resets");
    }

    static void CheckToggle()
    {
        var recipient = new object();
        var source = new object();
        var foreign = new object();
        var right = Pose(default(Position), Math.PI / 2);
        var left = Pose(new Position(0, 0, 1), -Math.PI / 2);
        var sample = new OwnedGameplayTick
        {
            Recipient = recipient, PairedSource = source, Generation = 1, IsLocalGameplay = true,
            Forward = 1, GameMuzzle = Pose(new Position(4, 5, 6), Math.PI), LeftHand = left, RightHand = right
        };
        using (var toggle = new LocalGameplayInput(recipient, source, 1, GameplayAim.TwoHandRightPrimary,
            GameplayMovement.Game, enableAimToggle: true))
        {
            void Step(bool down, GameplayAim expected, GameplayAimChange change, double x = 0, double z = -1)
            {
                ++sample.Tick;
                sample.AimToggleDown = down;
                Check(toggle.TryConsume(recipient, sample.Tick, sample, out var intent), "toggle tick admitted");
                Expected(intent, expected, 0, 1, x, z);
                Check(intent.AimChange == change, "one notification per transition");
            }
            const GameplayAim game = GameplayAim.Game;
            const GameplayAim twoHands = GameplayAim.TwoHandRightPrimary;
            Step(true, game, GameplayAimChange.None);
            Step(false, game, GameplayAimChange.None);
            Step(true, twoHands, GameplayAimChange.TrackedSelected, z: 1);
            var invalid = sample;
            invalid.Tick++;
            invalid.IsLocalGameplay = false;
            Check(!toggle.TryConsume(foreign, invalid.Tick, invalid, out _), "foreign context cannot reset owner");
            Step(true, twoHands, GameplayAimChange.None, z: 1);
            Step(false, twoHands, GameplayAimChange.None, z: 1);
            sample.GameMuzzle = Pose(new Position(4, 5, 6), -Math.PI / 2);
            Step(true, game, GameplayAimChange.GameSelected, -1, 0);
            sample.GameMuzzle = Pose(new Position(4, 5, 6), Math.PI);
            Step(false, game, GameplayAimChange.None);
            Step(true, twoHands, GameplayAimChange.TrackedSelected, z: 1);
            sample.LeftHand = null;
            Step(true, game, GameplayAimChange.TrackingLost);
            Step(false, game, GameplayAimChange.None);
            sample.LeftHand = left;
            Step(true, game, GameplayAimChange.None);
            Step(false, game, GameplayAimChange.None);
            Step(true, twoHands, GameplayAimChange.TrackedSelected, z: 1);
            sample.RightHand = null;
            Step(false, game, GameplayAimChange.TrackingLost);
            sample.RightHand = right;
            Step(false, game, GameplayAimChange.None);
            Step(true, twoHands, GameplayAimChange.TrackedSelected, z: 1);
            sample.IsLocalGameplay = false;
            ++sample.Tick;
            Check(!toggle.TryConsume(recipient, sample.Tick, sample, out _), "owned context loss refuses gameplay");
            sample.IsLocalGameplay = true;
            Step(true, game, GameplayAimChange.InputInterrupted);
            Step(false, game, GameplayAimChange.None);
            Step(true, twoHands, GameplayAimChange.TrackedSelected, z: 1);
            toggle.CancelAimToggle();
            Step(true, game, GameplayAimChange.InputInterrupted);
            Step(true, game, GameplayAimChange.None);
            Step(false, game, GameplayAimChange.None);
            Step(true, twoHands, GameplayAimChange.TrackedSelected, z: 1);
            Check(!toggle.TryConsume(recipient, sample.Tick+1, sample, out _), "owned stale sample interrupts aim");
            ++sample.Tick;
            Check(!toggle.TryConsume(recipient, sample.Tick, sample, out _), "refused tick cannot be replayed");
            Step(true, game, GameplayAimChange.InputInterrupted);
            toggle.Dispose();
            Check(!toggle.TryConsume(recipient, sample.Tick+1, sample, out _), "retired toggle refuses input");
        }
        Console.WriteLine("Explicit tracked aim toggle notifications, game restoration, loss and neutral rearm passed.");
    }

    static RigidPose Pose(Position position, double yaw) => new RigidPose(position, Orientation.Yaw(yaw));

    static void Expected(GameplayIntent intent, GameplayAim aim, double x, double y, double rayX, double rayZ)
    {
        Check(intent.EffectiveAim == aim, "effective aim");
        Near(intent.Right, x);
        Near(intent.Forward, y);
        Near(intent.RayDirection.X, rayX);
        Near(intent.RayDirection.Y, 0);
        Near(intent.RayDirection.Z, rayZ);
        Near(intent.RayOrigin.X, 4);
        Near(intent.RayOrigin.Y, 5);
        Near(intent.RayOrigin.Z, 6);
    }

    static void Near(double actual, double expected) => Check(Math.Abs(actual - expected) < 1e-7, "numeric intent");
    static void Check(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }
}
