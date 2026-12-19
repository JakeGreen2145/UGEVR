using System;
using System.Text;
using System.Threading;
using UGEVR.Actions;
using UGEVR.Examples;

static partial class Program
{
    static bool refuseStop, checkStop;
    static int stops, preparations;

    static ActionStatus StopHost()
    {
        stops++;
        if (checkStop) {
            Check(script.Disable() == ActionStatus.Busy);
            Check(script.ReloadTrusted(serial + 1, Rebind, null, null, null, out _, out _) == ActionStatus.Busy);
        }
        return refuseStop ? ActionStatus.Busy : EndLocal();
    }

    static void Rebind()
    {
        Check(inside && script.Closed);
        preparations++;
        input.Unbind();
        input.Bind(injector, player);
    }

    static void RejectReplay(Action callback)
    {
        try { callback(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Stale selection operation executed");
    }

    static void ReloadChecks(byte[] bytes, string pin)
    {
        var changed = Encoding.ASCII.GetBytes(
            "local n=0 return function(r) if r('event')=='cancelled' then return 0 end n=n+1 return n end");
        string changedPin = Digest(changed);
        Action oldSample = null, oldCancel = null;
        int deliveries = 0;
        Action<Action> guard = run => {
            if (++deliveries == 3) oldSample = run;
            if (deliveries == 4) oldCancel = run;
            RunIfCurrent(run);
        };

        Check(Start(bytes, pin, guard) == ActionStatus.Ok);
        Offer(1); Offer(2);
        var previous = script;
        LuaActions next;
        var other = new Thread(() => {
            Check(previous.ReloadTrusted(serial + 1, Rebind, changed, changedPin, RunIfCurrent,
                                         out _, out _) == ActionStatus.WrongThread);
        });
        other.Start(); other.Join();
        Check(previous.ReloadTrusted(serial, Rebind, changed, changedPin, RunIfCurrent,
                                     out next, out error) == ActionStatus.Invalid);
        Check(!previous.Closed && preparations == 0);
        int before = stops;
        checkStop = true;
        Check(previous.ReloadTrusted(++serial, Rebind, changed, changedPin, RunIfCurrent,
                                     out next, out error) == ActionStatus.Ok);
        checkStop = false;
        script = next;
        Check(stops == before + 1 && previous.Closed && preparations == 1);
        Check(script.Sha256 == changedPin && script.Name == previous.Name && !script.Closed);
        Check(values.Count == 3 && values[1] == .75 && values[2] == 0 && phases[2] == ActionEvent.Cancelled);
        Offer(1);
        RejectReplay(oldSample);
        RejectReplay(oldCancel);
        Check(previous.Disable() == ActionStatus.Ok && stops == before + 1);
        Check(previous.ReloadTrusted(serial + 1, Rebind, bytes, pin, RunIfCurrent,
                                     out _, out _) == ActionStatus.Expired);
        Offer(2);
        Check(values.Count == 5 && phases[3] == ActionEvent.Admitted && values[3] == 1 && values[4] == 2);

        // Same bytes still get a new Lua state and fresh neutral admission.
        Check(script.ReloadTrusted(++serial, Rebind, changed, changedPin, RunIfCurrent,
                                   out next, out error) == ActionStatus.Ok);
        script = next;
        Offer(1);
        Check(values.Count == 7 && values[5] == 0 && values[6] == 1);

        // A refused stop keeps the old native registration rooted for Disable.
        before = starts;
        int prepared = preparations;
        refuseStop = true;
        Check(script.ReloadTrusted(++serial, Rebind, bytes, pin, RunIfCurrent,
                                   out next, out error) == ActionStatus.Busy);
        refuseStop = false;
        Check(next == null && starts == before && preparations == prepared && values.Count == 8);
        Check(script.Disable() == ActionStatus.Ok && values.Count == 8);

        Reset();
        Check(Start(bytes, pin, RunIfCurrent) == ActionStatus.Ok);
        Offer(1);
        Check(script.ReloadTrusted(++serial, Rebind, changed, pin, RunIfCurrent,
                                   out next, out error) == ActionStatus.Invalid);
        Check(next == null && script.Closed && preparations == prepared && values.Count == 2);
        Offer(2);
        Check(values.Count == 2);

        Reset();
        Check(Start(bytes, pin, RunIfCurrent) == ActionStatus.Ok);
        Offer(1);
        Check(script.ReloadTrusted(++serial, Rebind, changed, changedPin, run => {},
                                   out next, out error) == ActionStatus.Expired);
        Check(next == null && script.Closed && preparations == prepared);

        Reset();
        Check(Start(bytes, pin, RunIfCurrent) == ActionStatus.Ok);
        Offer(1);
        approved = false;
        Check(script.ReloadTrusted(++serial, Rebind, changed, changedPin, RunIfCurrent,
                                   out next, out error) == ActionStatus.CallbackFailed);
        Check(next == null && preparations == prepared && values.Count == 1);

        Reset();
        Check(Start(bytes, pin, RunIfCurrent) == ActionStatus.Ok);
        Offer(1);
        Check(script.ReloadTrusted(++serial, () => {}, changed, changedPin, RunIfCurrent,
                                   out next, out error) == ActionStatus.Expired);
        Check(next == null && script.Closed && input.Bound);

        Reset();
        Check(Start(bytes, pin, RunIfCurrent) == ActionStatus.Ok);
        Offer(1);
        var invalid = Encoding.ASCII.GetBytes("return (");
        Check(script.ReloadTrusted(++serial, Rebind, invalid, Digest(invalid), RunIfCurrent,
                                   out next, out error) == ActionStatus.CallbackFailed);
        Check(next == null && script.Closed && error.Contains("demo/trigger.lua"));
        Offer(1);
        Check(values.Count == 2);
        Console.WriteLine("Lua action replacement and quiescence passed " + Environment.Version);
    }
}
