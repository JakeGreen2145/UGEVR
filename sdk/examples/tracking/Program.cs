using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr;
using UGEVR.Pose;
using UGEVR.Tracking;
using UnityEngine;

static class Program
{
    [DllImport("TrackedHost", CallingConvention = CallingConvention.Cdecl)]
    static extern PoseStatus Begin(ref PoseDescriptor descriptor);
    [DllImport("TrackedHost", CallingConvention = CallingConvention.Cdecl)]
    static extern PoseStatus End();
    [DllImport("TrackedHost", CallingConvention = CallingConvention.Cdecl)]
    static extern PoseStatus Head(ulong generation, ulong frame, double x);

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
    }

    static bool Near(double a, double b) { return Math.Abs(a - b) < .00001; }

    static readonly RigidPose Anchor = new RigidPose(new Position(10, 20, 30), Orientation.Identity);

    // The consumer has no access to the native publisher or device state.
    sealed class Fixture
    {
        internal readonly AuthoredRig rig;
        internal readonly Transform head, left, right;
        internal AuthoredRig.Binding binding;
        internal AuthoredRig.Borrow previous;
        internal RigSnapshot snapshot;
        internal int calls;
        internal bool write;
        internal Action<AuthoredRig.Borrow> during;

        internal Fixture(int handle)
        {
            var scene = new Scene { handle = handle };
            var root = new GameObject(scene);
            rig = new AuthoredRig { gameObject = root };
            head = new GameObject(scene, root.transform).transform;
            left = new GameObject(scene, root.transform).transform;
            right = new GameObject(scene, root.transform).transform;
            Lifecycle("Awake");
        }

        internal void Lifecycle(string name)
        {
            typeof(AuthoredRig).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(rig, null);
        }

        internal void Subscribe(ulong generation)
        {
            Check(rig.Subscribe(Begin, End, generation, head, left, right, Observe, out binding) == PoseStatus.Ok,
                  "explicit subscription");
        }

        void Observe(AuthoredRig.Borrow borrow)
        {
            RigSnapshot ignored;
            Check(previous == null || previous.TryRead(out ignored) == PoseStatus.Expired, "expired prior callback");
            previous = borrow;
            ++calls;
            Check(borrow.TryRead(out snapshot) == PoseStatus.Ok, "read complete sample");
            AuthoredRig.Binding unused;
            Check(binding.Recenter(out unused) == PoseStatus.Busy, "reentrant reset");
            if (during != null) during(borrow);
            if (!write) return;
            Check(borrow.Apply() == PoseStatus.Ok && borrow.Apply() == PoseStatus.Expired, "apply once");
        }

        internal GripSample Grip(GripSide side, ulong frame, double x)
        {
            var rotation = side == GripSide.Left ? Orientation.Identity : Orientation.Yaw(Math.PI);
            return new GripSample(binding, side, binding.Generation, frame,
                                  new RigidPose(new Position(x, 2, 3), rotation));
        }

        internal PoseStatus Stage(ulong frame)
        {
            return binding.Stage(Grip(GripSide.Left, frame, 0), Grip(GripSide.Right, frame, 2), Anchor, 2);
        }

        internal void Send(ulong frame)
        {
            Check(Stage(frame) == PoseStatus.Ok, "stage " + frame);
            Check(Head(binding.Generation, frame, 1) == PoseStatus.Ok, "publish " + frame);
            Check(rig.LastDelivery == PoseStatus.Ok, "delivered " + frame);
        }

        internal void Writes(int expected)
        {
            Check(head.writes == expected && left.writes == expected && right.writes == expected, "write count");
        }
    }

    static void Main()
    {
        var a = new Fixture(17);
        Check(Head(1, 1, 1) == PoseStatus.Stopped, "no activation on Awake");
        AuthoredRig.Binding unused;
        Check(a.rig.Subscribe(Begin, End, 1, a.head, a.left, a.left, borrow => {}, out unused)
              == PoseStatus.Invalid, "distinct targets");
        a.Subscribe(1);
        var l = a.Grip(GripSide.Left, 1, 0);
        var r = a.Grip(GripSide.Right, 1, 2);
        Check(a.binding.Stage(r, l, Anchor, 2) == PoseStatus.Invalid, "swapped hands");
        Check(a.binding.Stage(l, a.Grip(GripSide.Right, 2, 2), Anchor, 2) == PoseStatus.Expired, "split pair");
        Check(a.binding.Stage(l, new GripSample(a.binding, GripSide.Right, 2, 1, r.TrackingPose), Anchor, 2)
              == PoseStatus.Expired, "wrong generation");
        Check(a.binding.Stage(l, a.Grip(GripSide.Right, 1, double.NaN), Anchor, 2)
              == PoseStatus.Invalid, "nonfinite grip");

        a.during = borrow => {
            var worker = new Thread(() => {
                RigSnapshot copy;
                Check(borrow.TryRead(out copy) == PoseStatus.WrongThread && borrow.Apply() == PoseStatus.WrongThread &&
                      a.Stage(2) == PoseStatus.WrongThread && a.rig.Stop() == PoseStatus.WrongThread, "frame owner");
            });
            worker.Start();
            worker.Join();
        };
        a.Send(1);
        a.during = null;
        a.Writes(0);
        Check(a.previous.Apply() == PoseStatus.Expired && a.Stage(1) == PoseStatus.Expired, "late write and pair");
        a.write = true;
        a.Send(2);
        a.Writes(1);
        Check(a.head.position.x == 12 && a.head.position.y == 24 && a.head.position.z == 36 &&
              a.left.position.x == 10 && a.right.position.x == 14 && Near(a.head.rotation.y, Math.Sqrt(.5)) &&
              Near(a.left.rotation.y, 0) && Near(a.right.rotation.y, 1), "distinct world targets");

        var old = a.binding;
        Check(a.Stage(3) == PoseStatus.Ok && a.Stage(4) == PoseStatus.Busy, "one pending pair");
        Check(old.Recenter(out a.binding) == PoseStatus.Ok && old.Stage(l, r, Anchor, 2) == PoseStatus.Expired,
              "reset retires pending source");
        Check(a.Stage(3) == PoseStatus.Expired && Head(1, 3, 1) == PoseStatus.Ok && a.calls == 2, "late reset frame");
        Check(a.Stage(5) == PoseStatus.Ok && Head(1, 4, 1) == PoseStatus.Ok && Head(1, 5, 1) == PoseStatus.Ok &&
              a.calls == 2, "mismatch discards both grips");
        a.Send(6);
        Check(a.snapshot.Recentered && a.snapshot.Generation == 1 && a.snapshot.Frame == 6 &&
              Near(a.head.position.x, 10) && Near(a.head.position.y, 20) && Near(a.head.position.z, 30) &&
              Near(a.left.position.z, 28) && Near(a.right.position.z, 32) && Near(a.head.rotation.w, 1) &&
              Near(a.left.rotation.y, -Math.Sqrt(.5)) && Near(a.right.rotation.y, Math.Sqrt(.5)),
              "one position and yaw reset for all targets");
        a.Send(7);
        Check(!a.snapshot.Recentered && Near(a.right.position.z, 32), "reset persists");

        var late = a.Grip(GripSide.Left, 9, 0);
        var lateRight = a.Grip(GripSide.Right, 9, 2);
        Check(a.Stage(8) == PoseStatus.Ok, "queued before scene unload");
        a.rig.gameObject.scene.isLoaded = false;
        Check(Head(1, 8, 1) == PoseStatus.Ok && a.rig.LastDelivery == PoseStatus.Expired, "unloaded scene");
        a.Writes(3);
        a.Lifecycle("OnDisable");
        var b = new Fixture(17); // a new scene can reuse the numeric handle
        b.Subscribe(1);
        b.write = true;
        Check(b.binding.Stage(late, b.Grip(GripSide.Right, 9, 2), Anchor, 2) == PoseStatus.Expired &&
              b.binding.Stage(b.Grip(GripSide.Left, 9, 0), lateRight, Anchor, 2) == PoseStatus.Expired,
              "recycled scene handle");
        Check(a.previous.Apply() == PoseStatus.Expired && a.Stage(9) == PoseStatus.Expired, "retired scene");
        b.Send(9);
        b.Writes(1);
        a.Writes(3);
        Check(Head(2, 1, 1) == PoseStatus.Ok && b.Stage(10) == PoseStatus.Expired, "generation boundary");
        Check(b.rig.Stop() == PoseStatus.Ok, "stop retired generation");
        b.Subscribe(2);
        b.Send(2);
        b.Writes(2);
        b.write = false;
        b.during = borrow => {
            b.right.destroyed = true;
            Check(borrow.Apply() == PoseStatus.Expired, "destroyed after read");
        };
        Check(b.Stage(3) == PoseStatus.Ok && Head(2, 3, 1) == PoseStatus.Ok &&
              b.rig.LastDelivery == PoseStatus.Expired, "all targets rechecked");
        b.Writes(2);
        b.Lifecycle("OnDestroy");

        var c = new Fixture(18);
        c.Subscribe(2);
        c.write = true;
        c.right.fail = true;
        Check(c.Stage(4) == PoseStatus.Ok && Head(2, 4, 1) == PoseStatus.CallbackFailed, "partial write failed");
        foreach (var target in new[] { c.head, c.left, c.right })
            Check(target.position.x == 0 && target.rotation.w == 1 && !target.hasChanged, "restored after throw");
        Check(c.rig.Stop() == PoseStatus.Ok && Head(2, 5, 1) == PoseStatus.Stopped, "failure detached");

        c.Subscribe(2);
        c.write = false;
        c.during = borrow => {
            Check(c.rig.Stop() == PoseStatus.Busy && borrow.Apply() == PoseStatus.Expired, "seal during callback");
        };
        Check(c.Stage(5) == PoseStatus.Ok && Head(2, 5, 1) == PoseStatus.Ok, "deferred stop");
        Check(c.rig.Stop() == PoseStatus.Ok && c.rig.Stop() == PoseStatus.Ok &&
              Head(2, 6, 1) == PoseStatus.Stopped, "quiescent stop");

        var d = new Fixture(19);
        bool canStop = false;
        Check(d.rig.Subscribe(Begin, () => canStop ? End() : PoseStatus.Busy, 2, d.head, d.left, d.right,
                              borrow => { throw new Exception("revoked callback"); }, out d.binding) == PoseStatus.Ok,
              "register for deferred host acknowledgement");
        Check(d.Stage(6) == PoseStatus.Ok && d.rig.Stop() == PoseStatus.Busy &&
              d.Stage(7) == PoseStatus.Expired && Head(2, 6, 1) == PoseStatus.Ok &&
              d.rig.LastDelivery == PoseStatus.Stopped, "revoked before host acknowledgement");
        Check(d.rig.Subscribe(Begin, End, 2, d.head, d.left, d.right, borrow => {}, out unused)
              == PoseStatus.Busy, "cannot replace an unconfirmed subscription");
        canStop = true;
        Check(d.rig.Stop() == PoseStatus.Ok, "host confirmed");
        d.Subscribe(2);
        Check(d.Stage(6) == PoseStatus.Expired && d.Stage(7) == PoseStatus.Ok, "no replay after stop");
        d.left.parent = a.rig.transform;
        Check(Head(2, 7, 1) == PoseStatus.Ok && d.rig.LastDelivery == PoseStatus.Expired &&
              d.calls == 0 && d.rig.Stop() == PoseStatus.Ok, "reparented target");
        d.Writes(0);
        Console.WriteLine("Authored head and paired grips passed on " + Environment.Version);
    }
}
