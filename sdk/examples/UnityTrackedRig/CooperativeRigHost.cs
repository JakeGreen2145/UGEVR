using System;
using System.Threading;
using Ugevr;
using UGEVR.Pose;
using UGEVR.Tracking;
using UnityEngine;

namespace UGEVR.Examples
{
    // Compile into the cooperating frame owner's assembly. One private publisher,
    // no injector lookup. Capture the returned binding with the whole acquisition.
    [DisallowMultipleComponent]
    public sealed class CooperativeRigHost : MonoBehaviour
    {
        Thread owner;
        OpenVrPoseHost publisher;
        AuthoredRig rig;
        public sealed class Subscription
        {
            internal Subscription() {}
        }

        Subscription current;
        AuthoredRig.Binding active;
        bool observed;
        ulong generation;
        bool publishing;

        void Awake() { owner = Thread.CurrentThread; }
        void OnDisable() { Seal(); }
        void OnDestroy() { Seal(); }

        public PoseStatus Connect(AuthoredRig target, Transform head, Transform left, Transform right,
            ulong nextGeneration, Action<AuthoredRig.Borrow> consume, out Subscription binding)
        {
            binding = null;
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (publishing || !ReferenceEquals(rig, null)) return PoseStatus.Busy;
            if (this == null || !isActiveAndEnabled) return PoseStatus.Stopped;
            if (target == null || consume == null || nextGeneration == 0) return PoseStatus.Invalid;
            if (nextGeneration <= generation) return PoseStatus.Expired;
            if (publisher == null) publisher = new OpenVrPoseHost(true);
            ulong ticket = 0;
            var status = target.Subscribe(delegate(ref PoseDescriptor d) {
                return (PoseStatus)publisher.Start(new OpenVrPoseHost.Client {
                    Size = d.Size, Version = d.Version, RequiredCapabilities = d.RequiredCapabilities,
                    Phase = d.Phase, Thread = d.Thread, OnPose = d.OnPose, User = d.User
                }, out ticket);
            }, delegate {
                var stopped = (PoseStatus)publisher.Stop(ticket);
                // The rig can disable independently of this persistent owner.
                if (stopped == PoseStatus.Ok && ReferenceEquals(rig, target)) Release();
                return stopped;
            }, nextGeneration, head, left, right, delegate(AuthoredRig.Borrow sample) {
                observed = true;
                consume(sample);
            }, out active);
            if (status == PoseStatus.Ok) {
                current = binding = new Subscription();
                rig = target;
                generation = nextGeneration;
            }
            return status;
        }

        PoseStatus Check(Subscription acquired)
        {
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (acquired == null || acquired != current) return PoseStatus.Expired;
            if (publishing) return PoseStatus.Busy;
            if (rig == null || this == null || !isActiveAndEnabled) return PoseStatus.Stopped;
            return PoseStatus.Ok;
        }

        public PoseStatus ResetOrigin(Subscription acquired, out Subscription replacement)
        {
            replacement = null;
            var status = Check(acquired);
            if (status != PoseStatus.Ok) return status;
            AuthoredRig.Binding next;
            status = active.Recenter(out next);
            if (status == PoseStatus.Ok) {
                active = next;
                current = replacement = new Subscription();
            }
            return status;
        }

        // All three poses must come from the same frame and prediction.
        public PoseStatus Publish(Subscription acquired, ulong sourceGeneration, ulong frame, RigidPose head,
            RigidPose left, RigidPose right, RigidPose anchor, double unitsPerMetre)
        {
            var status = Check(acquired);
            if (status != PoseStatus.Ok) return status;
            if (sourceGeneration != generation) return PoseStatus.Expired;
            status = active.Stage(new GripSample(active, GripSide.Left, generation, frame, left),
                                  new GripSample(active, GripSide.Right, generation, frame, right),
                                  anchor, unitsPerMetre);
            if (status != PoseStatus.Ok) return status;
            observed = false;
            publishing = true;
            bool delivered = false;
            try {
                int code;
                status = (PoseStatus)publisher.Publish(generation, frame, head, out code);
                if (status != PoseStatus.Ok) return status;
                if (code != 0) return PoseStatus.CallbackFailed;
                if (!observed || current != acquired || rig == null) return PoseStatus.Expired;
                status = rig.LastDelivery;
                delivered = status == PoseStatus.Ok;
                return status;
            } finally {
                publishing = false;
                // A failed publication may leave staged grips without a head.
                if (!delivered) Seal();
            }
        }

        public PoseStatus Disconnect(Subscription acquired)
        {
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (acquired == null || acquired != current) return PoseStatus.Expired;
            return Seal();
        }

        PoseStatus Seal()
        {
            if (ReferenceEquals(rig, null)) return PoseStatus.Ok;
            var status = rig.Stop();
            if (status == PoseStatus.Ok) Release();
            return status;
        }

        void Release()
        {
            active = null;
            rig = null;
            current = null;
        }
    }
}
