using System;
using System.Reflection;
using System.Threading;
using Ugevr;
using UGEVR.Pose;
using UGEVR.Tracking;
using UnityEngine;
using Ticket = UGEVR.Examples.CooperativeRigHost.Subscription;

namespace UGEVR.Examples
{
    static class Offline
    {
        static void Invoke(MonoBehaviour target, string method)
        {
            target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, null);
        }

        sealed class Targets
        {
            internal readonly AuthoredRig rig;
            internal readonly Transform head, left, right;
            internal readonly RigChecks checks;

            internal Targets(CooperativeRigHost host)
            {
                var scene = new Scene { handle = 42 };
                var root = new GameObject(scene);
                rig = new AuthoredRig { gameObject = root };
                Invoke(rig, "Awake");
                head = new GameObject(scene, root.transform).transform;
                left = new GameObject(scene, root.transform).transform;
                right = new GameObject(scene, root.transform).transform;
                checks = new RigChecks(host, rig, head, left, right, Console.WriteLine);
            }

            internal void Disable()
            {
                rig.isActiveAndEnabled = false;
                Invoke(rig, "OnDisable");
            }

            internal void Unload()
            {
                Disable();
                rig.gameObject.scene.isLoaded = false;
                head.destroyed = left.destroyed = right.destroyed = true;
                Invoke(rig, "OnDestroy");
            }
        }

        static void Faults(CooperativeRigHost host)
        {
            var t = new Targets(host);
            var pose = new RigidPose(new Position(), Orientation.Identity);
            Ticket a, b = null;
            int calls = 0;
            RigChecks.Require(host.Connect(t.rig, t.head, t.left, t.right, 9, sample => ++calls, out a)
                              == PoseStatus.Ok, "fault connect");
            var worker = new Thread(() => {
                RigChecks.Require(host.Publish(a, 9, 1, pose, pose, pose, pose, 1) == PoseStatus.WrongThread &&
                                  host.Disconnect(a) == PoseStatus.WrongThread, "owner thread");
            });
            worker.Start();
            worker.Join();
            RigChecks.Require(host.Publish(a, 9, 1, default(RigidPose), pose, pose, pose, 1) == PoseStatus.Invalid &&
                              host.Publish(a, 9, 2, pose, pose, pose, pose, 1) == PoseStatus.Expired && calls == 0,
                              "native head refusal seals pending grips");
            RigChecks.Require(host.Connect(t.rig, t.head, t.left, t.right, 10, sample => {
                ++calls;
                RigChecks.Require(host.Disconnect(b) == PoseStatus.Busy && sample.Apply() == PoseStatus.Expired,
                                  "reentrant stop");
            }, out b) == PoseStatus.Ok, "reconnect after fault");
            RigChecks.Require(host.Publish(b, 10, 1, pose, pose, pose, pose, 1) == PoseStatus.Expired &&
                              host.Disconnect(b) == PoseStatus.Expired && calls == 1, "deferred stop reconciled");
            RigChecks.Require(host.Connect(t.rig, t.head, t.left, t.right, 11, sample => ++calls, out b)
                              == PoseStatus.Ok, "publisher reusable");
            Invoke(host, "OnDisable");
            RigChecks.Require(host.Publish(b, 11, 1, pose, pose, pose, pose, 1) == PoseStatus.Expired &&
                              calls == 1, "host disable");
            t.Unload();
        }

        static void Main()
        {
            var host = new CooperativeRigHost { gameObject = new GameObject(new Scene { handle = 1 }) };
            Invoke(host, "Awake");
            var a = new Targets(host);
            a.checks.Begin();
            a.right.destroyed = true;
            a.checks.LostRight();
            try {
                a.checks.Retired();
                throw new Exception("accepted live survivors");
            } catch (InvalidOperationException error) {
                if (error.Message != "scene not retired") throw;
            }
            a.Unload();
            var b = new Targets(host);
            b.checks.Replace(a.checks);
            RigChecks.Require(a.head.writes == 3 && a.left.writes == 3 && a.right.writes == 3 &&
                              b.head.writes == 2 && b.left.writes == 2 && b.right.writes == 2,
                              "unauthorized transform writes");
            b.Disable();
            b.checks.Disabled();
            b.Unload();
            b.checks.Retired();
            Faults(host);
            Invoke(host, "OnDestroy");
            Console.WriteLine("Cooperative host passed on " + Environment.Version);
        }
    }
}
