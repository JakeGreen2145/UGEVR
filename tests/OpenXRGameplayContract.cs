using System;
using System.Runtime.InteropServices;
using Ugevr;

// No Unity, OpenVR runtime, real gamepad, shortcut or locomotion backend.
namespace Ugevr
{
    public sealed class ControllerIdentitySnapshot {}
    internal class CameraShortcuts
    {
        internal bool UsesRightTrigger { get { throw new NotSupportedException(); } }
        internal CameraShortcuts Fresh() { throw new NotSupportedException(); }
        internal bool Consume(params object[] args) { throw new NotSupportedException(); }
    }
    internal class MovementConversion
    {
        internal void Apply(ulong g, double t, ref double x, ref double y) { throw new NotSupportedException(); }
    }
    internal sealed class PublicOwnedGamepad : IOwnedDualGamepad
    {
        public bool RequireExclusiveGameplay, Swapped, DropRelease;
        public int Added, Removed, Writes, Releases;
        public string GameplayRefusal { get { return null; } }
        public bool CanRetryFailedAdd { get { return false; } }
        public string UnavailableReason { get { return null; } }
        public string CleanupStatus { get { return "fixture"; } }
        public bool HasOwnedDevice { get { return Added != Removed; } }
        public bool NeedsCleanup { get { return HasOwnedDevice; } }
        public bool CleanupConfirmed { get { return !HasOwnedDevice; } }
        OwnedDualPadState value;
        public void Add(bool prefer)
        {
            ActionContract.Check(!prefer && RequireExclusiveGameplay && !HasOwnedDevice, "exclusive");
            ++Added;
            value.Pad.Added = value.Pad.Enabled = value.Pad.Current = true;
        }
        public void Remove()
        {
            ActionContract.Check((value.Neutral || DropRelease) && HasOwnedDevice, "neutral before removal");
            ++Removed;
        }
        public OwnedDualPadState ReadDual() { return value; }
        public OwnedPadState Read() { throw new NotSupportedException(); }
        public void Queue(bool down, double x, double y) { throw new NotSupportedException(); }
        public void QueueDual(bool down, double x, double y, double u, double v,
                              bool south, bool east, double trigger, bool pause)
        {
            if (DropRelease && !down && !south && !east && trigger == 0) { ++Releases; return; }
            value.Pad.ButtonDown = down; value.Pad.X = x; value.Pad.Y = y;
            value.LookX = u; value.LookY = v; value.RightTrigger = trigger;
            value.SouthDown = south; value.EastDown = east; value.StartDown = pause;
            if (value.Neutral) { ++Releases; return; }
            ++Writes;
            ActionContract.Check(down == !Swapped && south == Swapped && east == !Swapped && !pause &&
                Math.Abs(trigger - (Swapped ? .9 : .75)) < .0001 &&
                Math.Abs(x - (Swapped ? 0 : .5)) < .0001 && Math.Abs(y - (Swapped ? -.25 : 0)) < .0001 &&
                Math.Abs(u - (Swapped ? .5 : 0)) < .0001 && Math.Abs(v - (Swapped ? 0 : -.25)) < .0001,
                "logical controls, radial deadzone and analog pressure");
            Console.WriteLine("mapped swapped={0} write={1} move={2:F2},{3:F2} look={4:F2},{5:F2} pressure={6:F2}",
                              Swapped, Writes, x, y, u, v, trigger);
        }
    }
}

static class ActionContract
{
    delegate void Receive(IntPtr pair, uint state);
    [DllImport("ActionFixture.dll")] static extern void RunActionFixture(Receive receive);
    static readonly PublicOwnedGamepad normal = new PublicOwnedGamepad();
    static readonly PublicOwnedGamepad mirrored = new PublicOwnedGamepad { Swapped = true };
    static readonly OpenXRGameplay right = new OpenXRGameplay(() => normal, false);
    static readonly OpenXRGameplay left = new OpenXRGameplay(() => mirrored, true);
    static string sequence = "";
    static ActionPair last;
    internal static void Check(bool ok, string label)
    {
        if (!ok) { Console.Error.WriteLine("FAILED: " + label); Environment.Exit(1); }
    }
    static void OnInput(IntPtr address, uint state)
    {
        if (address == IntPtr.Zero) {
            sequence += "-" + state + " ";
            right.Cancel(); left.Cancel();
            Check(!right.Current.HasValue && !left.Current.HasValue, "no stale pair");
            Check(right.Drain(last.DisplayTime * 1e-9) && left.Drain(last.DisplayTime * 1e-9), "drain");
            return;
        }
        var pair = (ActionPair)Marshal.PtrToStructure(address, typeof(ActionPair));
        sequence += pair.Number + " ";
        Check(state == 1 && pair.Generation == 41 && pair.DisplayTime == (long)pair.Number * 11000000 &&
            pair.Profile == (pair.Number < 12 ? 1 : 2) && pair.Left.Aim.X == 20 && pair.Left.Grip.X == 21 &&
            pair.Right.Aim.X == 22 && pair.Right.Grip.X == 23, "pair, time, profile and poses");
        last = pair;
        right.Consume(pair); left.Consume(pair);
        Check(right.Current.Value.Right.Aim.X == 22 && left.Current.Value.Right.Aim.X == 20 &&
            left.Current.Value.Left.Grip.X == 23, "pose hand swap");
        if (pair.Number == 6) Check(!normal.HasOwnedDevice && !mirrored.HasOwnedDevice, "held readmission");
    }
    static int Main()
    {
        Check(Marshal.SizeOf(typeof(ActionPair)) == 184, "layout");
        RunActionFixture(OnInput);
        Check(sequence == "1 2 3 4 -2 6 7 8 9 10 -0 12 13 14 15 -3 19 20 21 22 -6 ", sequence);
        foreach (var pad in new[] { normal, mirrored })
            Check(pad.Added == 4 && pad.Removed == 4 && pad.Writes == 4 && pad.Releases == 4, "one release per stream");
        right.Consume(last);
        Check(right.Refusal == "stale_frame" && !right.Current.HasValue, "stale input");
        last.Number++; last.DisplayTime++; last.Profile = 99;
        left.Consume(last);
        Check(left.Refusal == "unsupported_profile" && !left.Current.HasValue, "unsupported route");
        var dropped = new PublicOwnedGamepad { DropRelease = true };
        var blocked = new OpenXRGameplay(() => dropped, false);
        var neutral = new ActionPair { Generation = 1, Profile = 1 };
        for (uint i = 1; i <= 3; ++i) { neutral.Number = i; neutral.DisplayTime = i; blocked.Consume(neutral); }
        last.Generation = 1; last.Profile = 1;
        blocked.Consume(last);
        blocked.Cancel(); blocked.Cancel();
        Check(blocked.Drain(3) && blocked.Refusal == "unconfirmed_release" && dropped.Releases == 1 &&
              dropped.Removed == 1, "single release on timeout");
        Console.WriteLine("PASS actions " + sequence);
        return 0;
    }
}
