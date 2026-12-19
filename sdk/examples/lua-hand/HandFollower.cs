using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using UGEVR.Pose;
using UGEVR.Tracking;
using UnityEngine;
using Ticket = UGEVR.Examples.CooperativeRigHost.Subscription;

namespace UGEVR.Examples
{
    // Owner-only example. Lua receives neither the subscription nor any Unity reference.
    internal sealed class HandFollower : IDisposable
    {
        const string Library = "UGEVRLuaHand";
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr LoadHand(byte[] source, uint count);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int OfferHand(IntPtr script, int right, [In] double[] pose);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void CloseHand(IntPtr script);

        readonly Thread owner;
        readonly CooperativeRigHost host;
        readonly GripSide side;
        IntPtr script;
        Ticket ticket;
        ulong generation;
        bool failed;

        HandFollower(Thread owner, CooperativeRigHost host, GripSide side, IntPtr script)
        {
            this.owner = owner;
            this.host = host;
            this.side = side;
            this.script = script;
        }

        internal static HandFollower Open(Thread owner, CooperativeRigHost host, GripSide side,
                                          byte[] source, string approvedDigest, bool enabled = false)
        {
            if (!enabled || Thread.CurrentThread != owner || host == null ||
                (side != GripSide.Left && side != GripSide.Right) || source == null ||
                source.Length == 0 || source.Length > 16384) return null;
            var copy = (byte[])source.Clone();
            string digest;
            using (var sha = SHA256.Create())
                digest = BitConverter.ToString(sha.ComputeHash(copy)).Replace("-", "");
            if (!String.Equals(digest, approvedDigest, StringComparison.OrdinalIgnoreCase)) return null;
            var script = LoadHand(copy, (uint)copy.Length);
            return script == IntPtr.Zero ? null : new HandFollower(owner, host, side, script);
        }

        static bool Live(AuthoredRig rig, Transform leaf, int scene)
        {
            return rig != null && rig.isActiveAndEnabled && rig.gameObject.scene.isLoaded &&
                   rig.gameObject.scene.handle == scene && leaf != null && leaf.parent == rig.transform &&
                   leaf.childCount == 0 && leaf.gameObject.activeInHierarchy &&
                   leaf.gameObject.scene.handle == scene;
        }

        internal PoseStatus Bind(AuthoredRig rig, Transform head, Transform left, Transform right,
                                 Transform leaf, ulong next, out Ticket acquired, bool approveWrite = false)
        {
            acquired = null;
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (script == IntPtr.Zero || failed || !approveWrite) return PoseStatus.Stopped;
            if (ticket != null) return PoseStatus.Busy;
            if (next <= generation) return PoseStatus.Expired;
            if (host == null || rig == null || leaf == head || leaf == left || leaf == right)
                return PoseStatus.Invalid;
            int scene = rig.gameObject.scene.handle;
            if (!Live(rig, leaf, scene)) return PoseStatus.Invalid;
            Ticket capture = null;
            bool lost = false;
            var status = host.Connect(rig, head, left, right, next, sample => {
                if (lost || failed || ticket != capture || script == IntPtr.Zero) return;
                // Seal this particular target on any failure, even a transient loss.
                lost = true;
                RigSnapshot snapshot;
                if (!Live(rig, leaf, scene) || sample.TryRead(out snapshot) != PoseStatus.Ok ||
                    snapshot.Generation != next) return;
                var pose = side == GripSide.Right ? snapshot.RightGrip : snapshot.LeftGrip;
                var p = pose.Position;
                var q = pose.Rotation;
                int result = OfferHand(script, side == GripSide.Right ? 1 : 0,
                    new[] { p.X, p.Y, p.Z, q.X, q.Y, q.Z, q.W });
                if (result < 0) { failed = true; return; }
                if (result == 1) {
                    if (ticket != capture || !Live(rig, leaf, scene) ||
                        sample.TryRead(out snapshot) != PoseStatus.Ok) return;
                    leaf.SetPositionAndRotation(new Vector3((float)p.X, (float)p.Y, (float)p.Z),
                        new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W));
                }
                lost = false;
            }, out capture);
            if (status == PoseStatus.Ok) {
                generation = next;
                ticket = acquired = capture;
            }
            return status;
        }

        internal PoseStatus Detach(Ticket acquired)
        {
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            if (acquired == null || ticket != acquired) return PoseStatus.Expired;
            var status = host.Disconnect(acquired);
            if (status == PoseStatus.Ok || status == PoseStatus.Expired) ticket = null;
            return status;
        }

        public void Dispose()
        {
            if (Thread.CurrentThread != owner) throw new InvalidOperationException("Owner thread required");
            if (ticket != null) Detach(ticket);
            if (ticket != null) throw new InvalidOperationException("Confirm disconnect before release");
            if (script != IntPtr.Zero) CloseHand(script);
            script = IntPtr.Zero;
        }
    }
}
