using System;
using System.Threading;
using Ugevr;
using UGEVR.Pose;
using UnityEngine;

namespace UGEVR.Tracking
{
    public enum GripSide { Left = 1, Right = 2 }

    // Stamp each grip at acquisition, before queuing or crossing a reset.
    public struct GripSample
    {
        public readonly AuthoredRig.Binding Binding;
        public readonly GripSide Side;
        public readonly ulong Generation, Frame;
        public readonly RigidPose TrackingPose;

        public GripSample(AuthoredRig.Binding binding, GripSide side, ulong generation, ulong frame, RigidPose pose)
        {
            Binding = binding;
            Side = side;
            Generation = generation;
            Frame = frame;
            TrackingPose = pose;
        }
    }

    public struct RigSnapshot
    {
        public ulong Generation, Frame;
        public bool Recentered;
        public RigidPose Head, LeftGrip, RightGrip;
    }

    // Attach explicitly to the author-owned root. No device or scene lookup.
    [DisallowMultipleComponent]
    public sealed class AuthoredRig : MonoBehaviour
    {
        Thread owner;
        PoseClient client;
        Binding current;
        bool dispatching, changing, withdrawn;
        ulong lastGeneration, lastFrame, stagedGeneration, stagedFrame;
        public PoseStatus LastDelivery { get; private set; }

        void Awake() { owner = Thread.CurrentThread; }
        void OnDisable() { Stop(); }
        void OnDestroy() { Stop(); }

        public PoseStatus Subscribe(PoseClient.StartHost start, PoseClient.StopHost stop,
            ulong generation, Transform head, Transform left, Transform right,
            Action<Borrow> receive, out Binding binding)
        {
            binding = null;
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (changing || client != null || dispatching) return PoseStatus.Busy;
            if (this == null || !isActiveAndEnabled) return PoseStatus.Stopped;
            if (generation == 0 || receive == null || head == left || head == right || left == right)
                return PoseStatus.Invalid;
            if (generation < lastGeneration || generation < stagedGeneration) return PoseStatus.Expired;
            var next = new Binding(this, generation, new[] { head, left, right }, receive, false);
            if (!next.ValidTargets()) return PoseStatus.Invalid;

            changing = true;
            withdrawn = false;
            try {
                var status = PoseClient.Start(start, stop, Receive, out client);
                if (status != PoseStatus.Ok) return status;
                if (withdrawn || !next.ValidTargets()) {
                    status = client.Stop();
                    if (status == PoseStatus.Ok) client = null;
                    return status == PoseStatus.Ok ? PoseStatus.Expired : status;
                }
                binding = current = next;
                LastDelivery = PoseStatus.Expired;
                return PoseStatus.Ok;
            } finally { changing = false; }
        }

        // Invalidate first, even if the publisher requires a retry after dispatch.
        public PoseStatus Stop()
        {
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            withdrawn = true;
            current = null;
            if (changing || dispatching) return PoseStatus.Busy;
            if (client == null) return PoseStatus.Ok;
            changing = true;
            try {
                var status = client.Stop();
                if (status == PoseStatus.Ok) client = null;
                return status;
            } finally { changing = false; }
        }

        void Receive(PoseBorrow borrow)
        {
            var binding = current;
            if (binding == null) { LastDelivery = PoseStatus.Stopped; return; }
            dispatching = true;
            try {
                HeadPose head;
                LastDelivery = borrow.TryRead(out head);
                if (LastDelivery != PoseStatus.Ok) { current = null; return; }
                if (head.Generation < lastGeneration ||
                    (head.Generation == lastGeneration && head.Frame <= lastFrame)) {
                    current = null;
                    LastDelivery = PoseStatus.Expired;
                    return;
                }
                lastGeneration = head.Generation;
                lastFrame = head.Frame;
                LastDelivery = binding.Deliver(head);
            } catch {
                current = null;
                LastDelivery = PoseStatus.CallbackFailed;
                throw; // PoseClient contains the exception and unregisters.
            } finally { dispatching = false; }
        }

        public sealed class Binding
        {
            readonly AuthoredRig rig;
            readonly Transform[] targets;
            readonly int scene;
            readonly Action<Borrow> receive;
            readonly TrackingOrigin origin = new TrackingOrigin();
            readonly bool reset;
            public readonly ulong Generation;
            ulong pending;
            RigidPose anchor, left, right;
            double scale;

            internal Binding(AuthoredRig rig, ulong generation, Transform[] targets, Action<Borrow> receive, bool reset)
            {
                this.rig = rig;
                Generation = generation;
                this.targets = targets;
                this.receive = receive;
                this.reset = reset;
                scene = rig.gameObject.scene.handle;
            }

            internal bool ValidTargets()
            {
                if (rig == null || !rig.isActiveAndEnabled || !rig.gameObject.scene.isLoaded ||
                    rig.gameObject.scene.handle != scene) return false;
                foreach (var t in targets)
                    if (t == null || t.parent != rig.transform || t.childCount != 0 ||
                        !t.gameObject.activeInHierarchy || t.gameObject.scene.handle != scene) return false;
                return true;
            }

            internal PoseStatus Check()
            {
                if (Thread.CurrentThread != rig.owner) return PoseStatus.WrongThread;
                if (rig.current != this) return PoseStatus.Expired;
                if (ValidTargets()) return PoseStatus.Ok;
                rig.current = null;
                return PoseStatus.Expired;
            }

            // The next complete frame defines the new position and yaw for all three poses.
            public PoseStatus Recenter(out Binding replacement)
            {
                replacement = null;
                var status = Check();
                if (status != PoseStatus.Ok) return status;
                if (rig.dispatching) return PoseStatus.Busy;
                replacement = rig.current = new Binding(rig, Generation, targets, receive, true);
                return PoseStatus.Ok;
            }

            static bool Valid(RigidPose pose)
            {
                var p = pose.Position;
                var q = pose.Rotation;
                return Math.Abs(p.X) <= float.MaxValue && Math.Abs(p.Y) <= float.MaxValue &&
                       Math.Abs(p.Z) <= float.MaxValue &&
                       Math.Abs(q.X*q.X + q.Y*q.Y + q.Z*q.Z + q.W*q.W - 1) <= 1e-6;
            }

            // A pair is consumed by the very next head callback, even on mismatch.
            public PoseStatus Stage(GripSample l, GripSample r, RigidPose worldAnchor, double unitsPerMetre)
            {
                var status = Check();
                if (status != PoseStatus.Ok) return status;
                if (rig.dispatching || pending != 0) return PoseStatus.Busy;
                if (l.Binding != this || r.Binding != this || l.Generation != Generation ||
                    r.Generation != Generation || l.Frame == 0 || l.Frame != r.Frame ||
                    (Generation == rig.lastGeneration && l.Frame <= rig.lastFrame) ||
                    (Generation == rig.stagedGeneration && l.Frame <= rig.stagedFrame)) return PoseStatus.Expired;
                if (l.Side != GripSide.Left || r.Side != GripSide.Right || !Valid(l.TrackingPose) ||
                    !Valid(r.TrackingPose) || !Valid(worldAnchor) ||
                    !(unitsPerMetre > 0 && unitsPerMetre <= float.MaxValue)) return PoseStatus.Invalid;
                pending = l.Frame;
                rig.stagedGeneration = Generation;
                rig.stagedFrame = pending;
                left = l.TrackingPose;
                right = r.TrackingPose;
                anchor = worldAnchor;
                scale = unitsPerMetre;
                return PoseStatus.Ok;
            }

            RigidPose World(RigidPose pose)
            {
                return TrackingMath.ComposeEye(anchor, pose, new RigidPose(new Position(), Orientation.Identity),
                                               origin, scale, true);
            }

            internal PoseStatus Deliver(HeadPose h)
            {
                ulong frame = pending;
                pending = 0;
                if (h.Generation != Generation) rig.current = null;
                if (Check() != PoseStatus.Ok || frame != h.Frame) return PoseStatus.Expired;
                var head = new RigidPose(new Position(h.X, h.Y, h.Z), new Orientation(h.Qx, h.Qy, h.Qz, h.Qw));
                bool recentered = reset && !origin.Initialized;
                if (recentered) origin.Recenter("true", head);
                var sample = new RigSnapshot {
                    Generation = h.Generation, Frame = frame, Recentered = recentered,
                    Head = World(head), LeftGrip = World(left), RightGrip = World(right)
                };
                if (!Valid(sample.Head) || !Valid(sample.LeftGrip) || !Valid(sample.RightGrip)) {
                    rig.current = null;
                    return PoseStatus.Invalid;
                }
                var borrow = new Borrow(this, sample);
                try { receive(borrow); }
                finally { borrow.Expire(); }
                return Check();
            }

            struct Saved
            {
                readonly Transform target;
                readonly Vector3 position;
                readonly Quaternion rotation;
                readonly bool changed;

                internal Saved(Transform target)
                {
                    this.target = target;
                    position = target.position;
                    rotation = target.rotation;
                    changed = target.hasChanged;
                }

                internal void Write(RigidPose pose)
                {
                    var p = pose.Position;
                    var q = pose.Rotation;
                    target.SetPositionAndRotation(new Vector3((float)p.X, (float)p.Y, (float)p.Z),
                        new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W));
                }

                internal void Restore()
                {
                    target.SetPositionAndRotation(position, rotation);
                    target.hasChanged = changed;
                }
            }

            internal void Write(RigSnapshot sample)
            {
                var head = new Saved(targets[0]);
                var leftTarget = new Saved(targets[1]);
                var rightTarget = new Saved(targets[2]);
                int attempted = 0;
                try {
                    head.Write(sample.Head);
                    attempted = 1;
                    leftTarget.Write(sample.LeftGrip);
                    attempted = 2;
                    rightTarget.Write(sample.RightGrip);
                } catch {
                    // A setter may have written before throwing. Attempt every
                    // restoration even if a different target now refuses writes.
                    rig.current = null;
                    try { if (attempted >= 2) rightTarget.Restore(); }
                    finally {
                        try { if (attempted >= 1) leftTarget.Restore(); }
                        finally { head.Restore(); }
                    }
                    throw;
                }
            }
        }

        public sealed class Borrow
        {
            readonly Thread owner = Thread.CurrentThread;
            readonly RigSnapshot sample;
            Binding binding;
            bool applied;

            internal Borrow(Binding binding, RigSnapshot sample) { this.binding = binding; this.sample = sample; }
            internal void Expire() { binding = null; }

            public PoseStatus TryRead(out RigSnapshot snapshot)
            {
                snapshot = default(RigSnapshot);
                if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
                if (binding == null) return PoseStatus.Expired;
                var status = binding.Check();
                if (status == PoseStatus.Ok) snapshot = sample;
                return status;
            }

            public PoseStatus Apply()
            {
                RigSnapshot value;
                var status = TryRead(out value);
                if (status != PoseStatus.Ok) return status;
                if (applied) return PoseStatus.Expired;
                applied = true;
                binding.Write(value);
                return PoseStatus.Ok;
            }
        }
    }
}
