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
            try
            {
                using (new LocalGameplayInput(local, paired, 1)) { }
                throw new Exception("Second input owner admitted.");
            }
            catch (InvalidOperationException) { }
            Check(defaults.TryConsume(local, 1, sample, out GameplayIntent intent), "default admitted");
            Expected(intent, GameplayAim.Game, 0, 1, 0, -1);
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
        Console.WriteLine("Local gameplay ownership, aim, movement and fallback checks passed.");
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
