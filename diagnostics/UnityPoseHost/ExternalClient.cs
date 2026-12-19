using System;
using System.Threading;
using Ugevr;
using UGEVR.Pose;

static class ExternalClient
{
    static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException(step);
    }

    // Use a real rooted SDK descriptor so each fault changes only one field.
    static void Refuse(OpenVrPoseHost host, PoseStatus expected)
    {
        PoseClient rejected;
        ulong ticket = 0;
        PoseStatus status = PoseClient.Start(delegate(ref PoseDescriptor d) {
            var candidate = new OpenVrPoseHost.Client {
                Size = d.Size, Version = d.Version, RequiredCapabilities = d.RequiredCapabilities,
                Phase = d.Phase, Thread = d.Thread, OnPose = d.OnPose, User = d.User
            };
            switch (expected)
            {
                case PoseStatus.Invalid: candidate.Size--; break;
                case PoseStatus.Version: candidate.Version++; break;
                case PoseStatus.Unsupported: candidate.RequiredCapabilities |= 2; break;
                case PoseStatus.WrongThread: candidate.Thread++; break;
                case PoseStatus.WrongPhase: candidate.Phase++; break;
            }
            return (PoseStatus)host.Start(candidate, out ticket);
        }, () => (PoseStatus)host.Stop(ticket), b => { throw new Exception("refused client called"); }, out rejected);
        Check(status == expected && ticket == 0 && rejected == null, "negotiation " + expected);
    }

    static void Worker(Action action)
    {
        Exception error = null;
        var worker = new Thread(new ThreadStart(delegate {
            try { action(); } catch (Exception e) { error = e; }
        }));
        worker.IsBackground = true;
        worker.Start();
        Check(worker.Join(3000), "worker timeout");
        if (error != null) throw new Exception("worker", error);
    }

    public static void Main()
    {
        Check(typeof(OpenVrPoseRegistration).Assembly != typeof(OpenVrPoseHost).Assembly,
              "registration must be external");
        using (var owner = new OfflineOwner())
        {
            foreach (var refusal in new[] { PoseStatus.Invalid, PoseStatus.Version, PoseStatus.Unsupported,
                                           PoseStatus.WrongThread, PoseStatus.WrongPhase })
                Refuse(owner.Host, refusal);
            int calls = 0;
            PoseClient client = null;
            Worker(delegate {
                PoseClient rejected;
                Check(OpenVrPoseRegistration.Attach(owner.Host, b => {}, out rejected) == PoseStatus.WrongThread &&
                      rejected == null, "worker registration");
            });
            Check(OpenVrPoseRegistration.Attach(owner.Host, delegate(PoseBorrow borrow) {
                HeadPose sample;
                Check(borrow.TryRead(out sample) == PoseStatus.Ok && sample.Frame == (ulong)++calls &&
                      sample.Generation == 1 && sample.Z == 3, "owner delivery");
            }, out client) == PoseStatus.Ok, "admission after refusals");
            Check(owner.Frame(1) == 0 && calls == 1, "first delivery");
            Worker(delegate {
                Check(owner.Frame(2) == (int)PoseStatus.WrongThread, "worker publish");
                Check(client.Stop() == PoseStatus.WrongThread, "worker stop");
                Check(owner.Host.Stop(1) == (int)PoseStatus.WrongThread, "worker host stop");
            });
            Check(owner.Frame(2) == 0 && calls == 2, "worker consumed frame or retired client");
            Check(client.Stop() == PoseStatus.Ok && owner.Frame(3) == 0 && calls == 2, "owner detach");
        }
        Console.WriteLine("PASS separate SDK client, descriptor refusals, thread isolation and owner shutdown");
    }
}
