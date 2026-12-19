using System;
using Ugevr;
using UGEVR.Pose;
using static OpenVrPoseRegistration;

static class Program
{
    static void Require(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    static void Main()
    {
        var host = new OpenVrPoseHost();
        var head = TrackingMath.FromOpenVr(new double[] {1,0,0,1, 0,1,0,2, 0,0,1,3});
        int code, calls = 0;
        PoseClient client = null, other;
        PoseBorrow saved = null;
        HeadPose copy = new HeadPose();
        Require(Attach(host, borrow => {
            saved = borrow;
            Require(client.Stop() == PoseStatus.Busy, "reentrant stop");
            Require(borrow.TryRead(out copy) == PoseStatus.Ok, "read");
            ++calls;
        }, out client) == PoseStatus.Ok, "start");
        Require(Attach(host, _ => {}, out other) == PoseStatus.Busy, "duplicate");
        Require(host.Publish(1, 5, head, out code) == 0 && calls == 1 && copy.Generation == 1 &&
            copy.Frame == 5 && copy.X == 1 && copy.Y == 2 && copy.Z == -3 && copy.Qw == 1, "tracking pose");
        Require(saved.TryRead(out copy) == PoseStatus.Expired, "borrow expired");
        Require(host.Publish(2, 1, head, out code) == 0 && calls == 2, "replacement");
        Require(host.Publish(1, 6, head, out code) == (int)PoseStatus.Expired && calls == 2, "stale");
        Require(Attach(host, _ => { throw new Exception(); }, out other) == PoseStatus.Ok, "replace");
        Require(client.Stop() == PoseStatus.Ok, "stale stop");
        Require(host.Publish(2, 2, head, out code) == (int)PoseStatus.CallbackFailed &&
            code == (int)PoseStatus.CallbackFailed, "consumer failure");
        Require(Attach(host, borrow => {
            host.Close();
            Require(borrow.TryRead(out copy) == PoseStatus.Ok, "deferred teardown");
        }, out client) == PoseStatus.Ok, "restart");
        Require(host.Publish(3, 1, head, out code) == 0 && copy.Generation == 3, "close in callback");
        Require(client.Stop() == PoseStatus.Ok && Attach(host, _ => {}, out other) == PoseStatus.Stopped, "sealed");
        Console.WriteLine("Shipping OpenVR pose host passed on CLR " + Environment.Version);
    }
}
