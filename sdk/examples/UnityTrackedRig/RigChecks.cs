using System;
using Ugevr;
using UGEVR.Pose;
using UGEVR.Tracking;
using UnityEngine;
using Ticket = UGEVR.Examples.CooperativeRigHost.Subscription;

namespace UGEVR.Examples
{
    // Shared by the explicit Unity coroutine and the offline engine stand-ins.
    internal sealed class RigChecks
    {
        readonly CooperativeRigHost host;
        readonly AuthoredRig rig;
        readonly Transform head, left, right;
        readonly Action<string> log;
        Ticket ticket;
        AuthoredRig.Borrow saved;
        RigSnapshot last;
        int calls;

        internal RigChecks(CooperativeRigHost host, AuthoredRig rig, Transform head, Transform left,
            Transform right, Action<string> log)
        {
            this.host = host;
            this.rig = rig;
            this.head = head;
            this.left = left;
            this.right = right;
            this.log = log;
        }

        internal static void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }

        void Consume(AuthoredRig.Borrow sample)
        {
            Require(sample.TryRead(out last) == PoseStatus.Ok, "read");
            Require(sample.Apply() == PoseStatus.Ok, "apply approved targets");
            saved = sample;
            ++calls;
        }

        static RigidPose Pose(double x, double y, double z, double yaw)
        {
            return new RigidPose(new Position(x, y, z), Orientation.Yaw(yaw));
        }

        static PoseStatus Send(CooperativeRigHost host, Ticket capture, ulong generation, ulong frame, double x)
        {
            return host.Publish(capture, generation, frame, Pose(x, 2, 0, Math.PI / 2),
                Pose(x - 1, 1, 0, 0), Pose(x + 2, 3, 0, Math.PI), Pose(10, 0, 5, 0), 2);
        }

        static void Check(Transform target, double x, double y, double z, double yaw)
        {
            var p = target.position;
            var q = target.rotation;
            // Unity can return either sign of a unit quaternion.
            double dot = q.y * Math.Sin(yaw / 2) + q.w * Math.Cos(yaw / 2);
            Require(Math.Abs(p.x - x) < 1e-4 && Math.Abs(p.y - y) < 1e-4 &&
                    Math.Abs(p.z - z) < 1e-4 && Math.Abs(Math.Abs(dot) - 1) < 1e-5, "world target");
        }

        void Frame(ulong generation, ulong frame, double x, bool reset)
        {
            int before = calls;
            Require(Send(host, ticket, generation, frame, x) == PoseStatus.Ok && calls == before + 1 &&
                    last.Frame == frame && last.Generation == generation && last.Recentered == reset,
                    "single callback with exact identity and reset");
        }

        internal void Begin()
        {
            Require(host.Connect(rig, head, left, right, 7, Consume, out ticket) == PoseStatus.Ok, "connect");
            Frame(7, 1, 1, false);
            Check(head, 12, 4, 5, Math.PI / 2);
            Check(left, 10, 2, 5, 0);
            Check(right, 16, 6, 5, Math.PI);
            var beforeReset = ticket;
            Require(host.ResetOrigin(beforeReset, out ticket) == PoseStatus.Ok, "reset");
            Require(Send(host, beforeReset, 7, 2, 99) == PoseStatus.Expired && calls == 1, "late before reset");
            Frame(7, 2, 3, true);
            Check(head, 10, 0, 5, 0);
            Check(left, 10, -2, 3, -Math.PI / 2);
            Check(right, 10, 2, 9, Math.PI / 2);
            Frame(7, 3, 4, false);
            Check(head, 10, 0, 7, 0);
            Check(left, 10, -2, 5, -Math.PI / 2);
            Check(right, 10, 2, 11, Math.PI / 2);
            log("generation=7 callbacks=3 staleReset=Expired reset=2 movement=verified");
        }

        internal void LostRight()
        {
            head.hasChanged = left.hasChanged = false;
            Require(right == null && Send(host, ticket, 7, 4, 99) == PoseStatus.Expired &&
                    calls == 3 && saved.Apply() == PoseStatus.Expired &&
                    !head.hasChanged && !left.hasChanged, "destroyed target");
            Check(head, 10, 0, 7, 0);
            Check(left, 10, -2, 5, -Math.PI / 2);
            Require(host.Disconnect(ticket) == PoseStatus.Ok, "disconnect before unload");
            log("destroyed=right remaining=unchanged disconnect=Ok");
        }

        internal void Retired()
        {
            Require(head == null && left == null && right == null &&
                    saved.Apply() == PoseStatus.Expired, "scene not retired");
        }

        internal void Replace(RigChecks old)
        {
            old.Retired();
            Ticket unused;
            head.hasChanged = left.hasChanged = right.hasChanged = false;
            Require(host.Connect(rig, head, left, right, 7, Consume, out unused) == PoseStatus.Expired,
                    "recycled generation");
            Require(host.Connect(rig, head, left, right, 8, Consume, out ticket) == PoseStatus.Ok, "replacement");
            Require(Send(host, old.ticket, 8, 1, 99) == PoseStatus.Expired &&
                    Send(host, ticket, 7, 1, 99) == PoseStatus.Expired &&
                    host.ResetOrigin(old.ticket, out unused) == PoseStatus.Expired &&
                    host.Disconnect(old.ticket) == PoseStatus.Expired &&
                    old.saved.Apply() == PoseStatus.Expired && old.calls == 3 && calls == 0 &&
                    !head.hasChanged && !left.hasChanged && !right.hasChanged, "late scene work");
            Check(head, 0, 0, 0, 0);
            Check(left, 0, 0, 0, 0);
            Check(right, 0, 0, 0, 0);
            Frame(8, 1, -1, false);
            Check(head, 8, 4, 5, Math.PI / 2);
            Check(left, 6, 2, 5, 0);
            Check(right, 12, 6, 5, Math.PI);
            Require(Send(host, ticket, 8, 1, 99) == PoseStatus.Expired && calls == 1, "duplicate");
            Frame(8, 2, 0, false);
            head.hasChanged = left.hasChanged = right.hasChanged = false;
            Require(Send(host, old.ticket, 8, 3, 99) == PoseStatus.Expired &&
                    old.saved.Apply() == PoseStatus.Expired && old.calls == 3 && calls == 2 &&
                    !head.hasChanged && !left.hasChanged && !right.hasChanged,
                    "retired callback after replacement motion");
            Check(head, 10, 4, 5, Math.PI / 2);
            Check(left, 8, 2, 5, 0);
            Check(right, 14, 6, 5, Math.PI);
            log("retired=expired replacement=unchanged");
            log("generation=8 callbacks=2 stalePublish=Expired staleReset=Expired staleStop=Expired");
        }

        internal void Disabled()
        {
            Require(Send(host, ticket, 8, 3, 99) == PoseStatus.Expired &&
                    saved.Apply() == PoseStatus.Expired && calls == 2, "disabled subscription");
            Require(rig.Stop() == PoseStatus.Ok, "confirmed rig shutdown");
            log("disabled=expired stop=Ok");
        }

        internal void Stop()
        {
            if (ticket != null) host.Disconnect(ticket);
        }
    }
}
