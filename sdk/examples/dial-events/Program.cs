using System;
using System.Threading;
using UnityEngine;
using UGEVR.Examples;

namespace UnityEngine
{
    public class MonoBehaviour : Component {}
}

static class Program
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    static void Main()
    {
        var root = new GameObject("Supplied");
        var dial = new ProbeDial { Id = 37, gameObject = root };
        root.Attached.Add(dial);
        var method = new DialMethod(dial);
        var events = new DialEvents(method);
        int received = 0, last = 0;
        bool nestedRefused = false;
        Action<int, int> receive = (call, percent) => {
            ++received;
            last = percent;
            nestedRefused = call == dial.Calls && !events.Unload() && !method.CaptureApproved(5) &&
                            DialEvents.EndDial(events.Last.Subscription) == -8;
        };
        Check(!events.Subscribe(receive) && method.CopyForTest() == null, "default off");
        Check(events.Subscribe(receive, true) && !events.Subscribe(receive, true), "one hook");
        var stale = method.CopyForTest();
        stale(1, 37);
        Check(!method.CaptureApproved(101) && DialEvents.DeliveryCount() == 0, "approved method only");
        Check(method.CaptureApproved(37) && nestedRefused && last == 37 && received == 1 &&
              events.Result == 0 && DialEvents.DeliveryCount() == 1, "managed native managed");
        var old = events.Last;
        DialEvents.Reply unexpected = (_, _, _) => { ++received; return 1; };
        Check(DialEvents.Captured(old, unexpected) == -6, "replay");
        var malformed = old;
        ++malformed.Version;
        Check(DialEvents.Captured(malformed, unexpected) == -2, "version");
        bool refused = false;
        var other = new Thread(() => {
            stale(2, 38);
            refused = !events.Unload() && !method.CaptureApproved(38) &&
                      DialEvents.Captured(old, unexpected) == -5;
        });
        other.Start();
        other.Join();
        Check(refused && events.Unload() && events.Unload() && method.CopyForTest() == null, "quiescence");
        stale(2, 38);
        ++old.Call;
        Check(method.CaptureApproved(38) && dial.Captured == 38 && dial.Calls == 2 &&
              DialEvents.Captured(old, unexpected) == -6 && DialEvents.DeliveryCount() == 1 &&
              received == 1 && !events.Subscribe(receive, true), "silent after unload");

        var next = new DialEvents(method);
        Check(next.Subscribe((call, value) => { ++received; last = value; }, true), "fresh approval");
        stale(3, 39);
        Check(DialEvents.EndDial(old.Subscription) == -6 && DialEvents.Captured(old, unexpected) == -6,
              "stale ticket");
        Check(method.CaptureApproved(39) && next.Last.Subscription > old.Subscription &&
              received == 2 && last == 39 && DialEvents.DeliveryCount() == 2 && next.Unload(), "replacement");

        var failing = new DialEvents(method);
        Check(failing.Subscribe((call, value) => throw new InvalidOperationException(), true), "fault setup");
        Check(method.CaptureApproved(40) && failing.Result == -9 && method.CopyForTest() == null &&
              method.CaptureApproved(41) && DialEvents.DeliveryCount() == 3, "fault containment");
        Console.WriteLine("Dial typed exchange and post-unload silence passed");
    }
}
