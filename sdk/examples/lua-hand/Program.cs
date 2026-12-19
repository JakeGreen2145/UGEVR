using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Ugevr;
using UGEVR.Pose;
using UGEVR.Tracking;
using UnityEngine;
using Ticket = UGEVR.Examples.CooperativeRigHost.Subscription;

namespace UGEVR.Examples
{
    static class Program
    {
        static void Check(bool value, string reason)
        {
            if (!value) throw new InvalidOperationException(reason);
        }

        static void Awake(MonoBehaviour component)
        {
            component.GetType().GetMethod("Awake", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(component, null);
        }

        static string Digest(byte[] source)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(source)).Replace("-", "");
        }

        static RigidPose Pose(double x, double y, double yaw)
        {
            return new RigidPose(new Position(x, y, 0), Orientation.Yaw(yaw));
        }

        static PoseStatus Send(CooperativeRigHost host, Ticket t, ulong gen, ulong frame, double height)
        {
            return host.Publish(t, gen, frame, Pose(0, 1, 0), Pose(-3, 2, 0), Pose(4, height, Math.PI),
                                Pose(10, 0, 0), 2);
        }

        static void Main(string[] args)
        {
            if (args.Length != 3 || args[0] != "--approved-example") throw new Exception("Opt in explicitly");
            var bytes = File.ReadAllBytes(args[1]);
            var owner = Thread.CurrentThread;
            var scene = new Scene { handle = 17 };
            var host = new CooperativeRigHost { gameObject = new GameObject(scene) };
            var root = new GameObject(scene);
            var rig = new AuthoredRig { gameObject = root };
            Awake(host);
            Awake(rig);
            var head = new GameObject(scene, root.transform).transform;
            var left = new GameObject(scene, root.transform).transform;
            var right = new GameObject(scene, root.transform).transform;
            var first = new GameObject(scene, root.transform).transform;
            Check(HandFollower.Open(owner, host, GripSide.Right, bytes, args[2]) == null &&
                  HandFollower.Open(owner, host, GripSide.Right, bytes, "wrong", true) == null, "trust");
            Ticket old, fresh;
            using (var script = HandFollower.Open(owner, host, GripSide.Right, bytes, args[2], true)) {
                Check(script != null, "load");
                Check(script.Bind(rig, head, left, right, first, 1, out old) == PoseStatus.Stopped, "write opt-in");
                Check(script.Bind(rig, head, left, right, left, 1, out old, true) == PoseStatus.Invalid, "alias");
                Check(script.Bind(rig, head, left, right, first, 1, out old, true) == PoseStatus.Ok, "bind");
                Check(Send(host, old, 1, 1, 1) == PoseStatus.Ok && first.writes == 1 &&
                      first.position.x == 18 && first.position.y == 2 && Math.Abs(first.rotation.y) > .999,
                      "world right grip");
                Check(Send(host, old, 1, 2, -1) == PoseStatus.Ok && first.writes == 1, "script declined");
                first.destroyed = true;
                var next = new GameObject(scene, root.transform).transform;
                Check(Send(host, old, 1, 3, 1) == PoseStatus.Ok && next.writes == 0 && first.writes == 1,
                      "no automatic replacement");
                PoseStatus foreign = PoseStatus.Ok;
                var worker = new Thread(() => { foreign = script.Detach(old); });
                worker.Start();
                worker.Join();
                Check(foreign == PoseStatus.WrongThread && script.Detach(old) == PoseStatus.Ok, "retire");
                Check(script.Bind(rig, head, left, right, next, 1, out fresh, true) == PoseStatus.Expired, "reuse");
                Check(script.Bind(rig, head, left, right, next, 2, out fresh, true) == PoseStatus.Ok, "reacquire");
                Check(script.Detach(old) == PoseStatus.Expired && Send(host, old, 2, 1, 2) == PoseStatus.Expired &&
                      next.writes == 0, "stale ticket");
                Check(Send(host, fresh, 2, 1, 2) == PoseStatus.Ok && next.writes == 1 && next.position.y == 4 &&
                      first.writes == 1, "saved Lua offer expired and replacement followed");
            }
            Check(Send(host, fresh, 2, 2, 3) == PoseStatus.Expired, "revoked");
            ulong generation = 3;
            foreach (string body in new[] { "return 1", "follow() return 0", "follow() while true do end" }) {
                var source = Encoding.ASCII.GetBytes("return function(follow) " + body + " end");
                var target = new GameObject(scene, root.transform).transform;
                using (var script = HandFollower.Open(owner, host, GripSide.Left, source, Digest(source), true)) {
                    Check(script.Bind(rig, head, left, right, target, generation, out fresh, true) == PoseStatus.Ok,
                          "negative bind");
                    Check(Send(host, fresh, generation, 1, 1) == PoseStatus.Ok && target.writes == 0,
                          "failed script committed");
                }
                ++generation;
            }
            Check(head.writes == 0 && left.writes == 0 && right.writes == 0, "unapproved writes");
            Console.WriteLine("SIMULATED Lua hand and replacement passed on " + Environment.Version);
        }
    }
}
