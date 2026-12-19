using System;
using Ugevr;
using UGEVR.Pose;

static class Client
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    static void Closed(OpenVrPoseHost host)
    {
        PoseClient rejected;
        Check(OpenVrPoseRegistration.Attach(host, b => {}, out rejected) == PoseStatus.Stopped &&
              rejected == null, "retired registration");
    }

    static void Main(string[] args)
    {
        Environment.SetEnvironmentVariable("UGEVR_SESSION_ID", null);
        Check(typeof(Injector).Assembly != typeof(OpenVrPoseRegistration).Assembly, "consumer assembly");
        var injector = new Injector();
        var mode = args[0];
        injector.Begin(mode != "off");
        var original = injector.PoseHost;
        if (mode == "off")
        {
            injector.Frame(1, 4);
            Check(injector.Pairs == 1 && injector.PoseHost == null, "default");
            injector.Stop();
            Check(injector.Drained, "default drain");
            return;
        }

        PoseClient client = null;
        PoseBorrow saved = null;
        HeadPose copy = new HeadPose();
        int calls = 0;
        bool nested = false, deferred = false;
        Check(OpenVrPoseRegistration.Attach(original, delegate(PoseBorrow borrow) {
            ++calls;
            saved = borrow;
            int takes = injector.Takes;
            injector.Frame(99, 99);
            nested = injector.Takes == takes && client.Stop() == PoseStatus.Busy;
            if (mode == "disable")
            {
                injector.Stop();
                deferred = injector.PoseHost == null && !injector.Drained;
            }
            Check(borrow.TryRead(out copy) == PoseStatus.Ok, "read");
            if (mode == "failure") throw new Exception("deliberate");
        }, out client) == PoseStatus.Ok, "register");

        if (mode == "early" || mode == "eye" || mode == "interrupt" || mode == "timeout")
        {
            if (mode == "eye") injector.StopInEye();
            else if (mode == "interrupt") injector.InterruptExecution();
            else
            {
                if (mode == "timeout") injector.HoldDrain();
                injector.Stop();
            }
            injector.Frame(1, 4);
            bool uncertain = mode == "timeout" || mode == "interrupt";
            Check(calls == 0 && injector.Pairs == 0 && injector.PoseHost == null &&
                  (uncertain ? injector.Retained : injector.Drained), "early stop or uncertain drain");
            Closed(original);
            Check(client.Stop() == PoseStatus.Ok, "early release");
            return;
        }

        injector.Skips();
        Check(calls == 0, "callback on tick, invalid view or absent camera");
        injector.Frame(1, 4);
        HeadPose ignored;
        Check(calls == 1 && nested && injector.Pairs == 1 && copy.Generation == 1 && copy.Frame == 4 &&
              copy.X == 3 && copy.Y == 2 && copy.Z == 4 && copy.Qx == 0 && copy.Qz == 0 &&
              Math.Abs(copy.Qy + 1 / Math.Sqrt(10)) < 1e-6 && Math.Abs(copy.Qw - 3 / Math.Sqrt(10)) < 1e-6 &&
              saved.TryRead(out ignored) == PoseStatus.Expired, "midpoint, handedness, identity or lease");
        if (mode == "disable")
        {
            Check(deferred && injector.Drained, "deferred drain");
            Closed(original);
        }
        else if (mode == "failure")
        {
            injector.Frame(1, 5);
            Check(calls == 1 && injector.Pairs == 2 && injector.Messages.Contains(
                  "POSE_CLIENT_STOPPED generation=1 frame=4 status=-9 client=-9"), "failure affected stereo");
            PoseClient next;
            Check(OpenVrPoseRegistration.Attach(original, b => ++calls, out next) == PoseStatus.Ok, "replace failure");
            Check(client.Stop() == PoseStatus.Ok, "stale stop");
            injector.Frame(1, 6);
            Check(calls == 2 && next.Stop() == PoseStatus.Ok, "next client");
        }
        else
        {
            injector.Frame(2, 1);
            Check(calls == 2 && copy.Generation == 2 && copy.Frame == 1, "generation change");
            injector.Lose();
            Closed(original);
            var replacement = injector.PoseHost;
            Check(replacement != null && original != replacement, "new host");
            injector.Frame(3, 2);
            Check(calls == 2 && injector.Pairs == 1, "implicit registration transfer");
            PoseClient next;
            Check(OpenVrPoseRegistration.Attach(replacement, b => { ++calls; saved = b; b.TryRead(out copy); },
                  out next) == PoseStatus.Ok && client.Stop() == PoseStatus.Ok, "explicit replacement");
            injector.Frame(3, 3);
            Check(calls == 3 && copy.Generation == 3 && copy.Frame == 3 &&
                  saved.TryRead(out ignored) == PoseStatus.Expired, "new borrow");
            injector.Lose();
            Closed(replacement);
            Check(injector.Drained && next.Stop() == PoseStatus.Ok, "second loss");
        }
        injector.Stop();
        Check(client.Stop() == PoseStatus.Ok && injector.Drained && injector.PoseHost == null, "release");
    }
}
