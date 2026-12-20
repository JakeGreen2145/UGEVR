using System;
using System.IO;
using System.Runtime.InteropServices;
using Ugevr;
using Host = Ugevr.OpenXRD3D11Host;

class ActionHostContract
{
    [DllImport("ActionDevice")] static extern IntPtr EyeAt(int x);
    [DllImport("openxr_loader")] static extern int ProbeBind(IntPtr texture);
    [DllImport("openxr_loader")] static extern int ProbeRead(out ulong frames, out ulong valid, out ulong time, out int error);
    [DllImport("openxr_loader")] static extern int ProbeReadActions(out uint syncs, out uint poses, out uint spaces);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void Event(int ticket, IntPtr token);
    static void Issue(IntPtr fn, int ticket, IntPtr token)
    {
        ((Event)Marshal.GetDelegateForFunctionPointer(fn, typeof(Event)))(ticket, token);
    }
    static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }
    [DllImport("openxr_loader")] static extern void ProbeFailActionCleanup();
    [DllImport("openxr_loader")] static extern void ProbeFailActionSync();
    [DllImport("openxr_loader")] static extern void ProbeExpectCustomBindings();
    [DllImport("openxr_loader")] static extern int ProbeEnableJitter(uint profile);
    [DllImport("openxr_loader")] static extern IntPtr ProbeSuggestedPath(uint row);
    static void CheckSelection()
    {
        const string option = "-ugevrActionBindings=v1/";
        const string good = option + "steam:1001/5/a";
        Check(OpenXRActionSelection.Parse(new string[0], true, () => { throw new Exception("default read"); }) == null,
            "implicit binding");
        const string assigned = "assigned:00000000-0000-0000-0000-000000000abc";
        var plan = OpenXRActionSelection.Parse(new[] { option + assigned + "/f/0" }, true, () => assigned);
        Check(plan.Touch == 15 && plan.Index == 0 && plan.GameId == assigned, "assigned game");
        foreach (var invalid in new[] {
            new[] { good, good }, new[] { good.ToUpperInvariant() }, new[] { good + "/" },
            new[] { "-ugevrActionBindings" }, new[] { good.Replace("v1", "v2") },
            new[] { good.Replace("/5/", "/05/") }, new[] { good.Replace("/a", "/A") },
            new[] { good.Replace("/a", "/g") }, new[] { good.Replace("1001", "1002") }
        }) {
            try { OpenXRActionSelection.Parse(invalid, true, () => "steam:1001"); }
            catch (InvalidOperationException) { continue; }
            throw new Exception("accepted invalid selection " + invalid[0]);
        }
        foreach (var id in new[] { "steam:0", "steam:01001", "steam:4294967296", "assigned:" + Guid.Empty,
            assigned.ToUpperInvariant(), "game", "" }) {
            try { OpenXRActionSelection.Parse(new[] { option + id + "/0/0" }, true, () => id); }
            catch (InvalidOperationException) { continue; }
            throw new Exception("accepted invalid identity " + id);
        }
        try { OpenXRActionSelection.Parse(new[] { good }, false, () => "steam:1001"); }
        catch (InvalidOperationException) { return; }
        throw new Exception("bindings without paired opt-in");
    }
    static void Main(string[] args)
    {
        bool revoke = args.Length > 0 && args[0] == "revoke-bindings";
        bool bound = revoke || (args.Length > 0 && args[0] == "bindings");
        if (args.Length > 0 && args[0] == "wrong-game") {
            try { new Injector(null).Select(false, "none"); }
            catch (InvalidOperationException refusal) {
                if (refusal.Message != "Expected one paired action binding for the configured game") throw;
                Console.WriteLine("PASS refused wrong game before starting host");
                return;
            }
            throw new Exception("Accepted peer profile");
        }
        if (bound) CheckSelection();
        var seed = EyeAt(124);
        var refused = new Host(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ActionDevice.dll"), seed, 28);
        // Exercise both halves of the replacement handoff with a fresh native token.
        // This deliberately unmarked loader is a refusal fixture, not a session-loss signal.
        var previous = bound ? new Injector(refused) : null;
        var inactive = bound ? previous.StartRecording() : new OpenXRActionRoute(refused.ActionToken);
        Host.Status rejection;
        Check(refused.Tick(Issue) && refused.Read(out rejection) && rejection.State == Host.Phase.Failed &&
            Marshal.PtrToStringAnsi(rejection.FailedCall) == "scripted action loader", "unmarked loader");
        if (bound) previous.CloseForReplacement();
        else inactive.Close();
        Check(refused.Stop(Issue) && refused.Release(), "refusal cleanup");
        Check(ProbeBind(seed) == 1, "bind");
        var host = new Host(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "openxr_loader.dll"), seed, 28);
        Marshal.Release(seed);
        bool refusedSwitch = args.Length > 0 && (args[0] == "refuse-switch" || args[0] == "refuse-menu");
        bool local = args.Length > 0 && (refusedSwitch || args[0] == "local" || args[0] == "disable" ||
            args[0] == "pad" || args[0] == "dpad" || args[0] == "switch" || args[0] == "return" || args[0].StartsWith("menu-"));
        var recipient = local ? new LocalPlayerContract(host, args[0]) : null;
        uint jitter = args.Length == 0 ? 0u : args[0] == "touch-jitter" ? 1u : args[0] == "index-jitter" ? 2u : 0u;
        var injector = bound ? previous : (jitter != 0 || args.Length > 0 && args[0] == "component") ? new Injector(host) : null;
        if (bound) {
            Check(OpenXRActionRoute.UgevrXr11EnableBoundActions(host.ActionToken, 16, 0) == 0 &&
                OpenXRActionRoute.UgevrXr11EnableBoundActions(host.ActionToken, 0, 256) == 0, "reserved bits");
            ProbeExpectCustomBindings();
        }
        var route = bound ? injector.StartReplacement(host) : injector != null ? injector.Enable() :
            local ? recipient.Route : new OpenXRActionRoute(host.ActionToken);
        if (bound) Check(OpenXRActionRoute.UgevrXr11EnableBoundActions(host.ActionToken, 0, 0) == 0, "duplicate enable");
        if (jitter != 0)
            Check(ProbeEnableJitter(3) == 0 && ProbeEnableJitter(jitter) == 1 &&
                ProbeEnableJitter(jitter) == 0, "jitter profile selection");
        if (jitter != 0)
        {
            var failed = WestConfirmObserver.Attach(injector, jitter);
            bool rejected = false;
            try { failed(1,1,2,11111111,null,null); }
            catch (InvalidOperationException ex) { rejected = ex.Message == "Unexpected jitter delivery at pair 1"; }
            var cleanup = (IDisposable)failed.Target;
            cleanup.Dispose();
            cleanup.Dispose();
            Check(rejected && UnityEngine.Camera.Detached && UnityEngine.MonoBehaviour.Destroyed == 2,
                "fault left jitter camera or recipient");
        }
        var observe = jitter != 0 ? WestConfirmObserver.Attach(injector, jitter) :
            !bound && injector != null ? LocalActionObserver.Attach(injector) : null;
        var leftTarget = new UnityEngine.RenderTexture();
        var rightTarget = new UnityEngine.RenderTexture();
        Host.Status status;
        Check(host.Tick(Issue) && host.Tick(Issue), "tick");
        if (bound) Check(OpenXRActionRoute.UgevrXr11EnableBoundActions(host.ActionToken, 0, 0) == 0, "late enable");
        bool syncFault = args.Length > 0 && args[0] == "sync";
        if (syncFault) ProbeFailActionSync();
        int count = jitter != 0 ? 22 : syncFault || refusedSwitch || revoke ? 4 : 8;
        for (int i = 0; i < count; ++i)
        {
            OpenXRD3D11Handoff.Prediction prediction;
            Check(host.Read(out status), "status");
            Check(host.Take(out prediction), status.ToString());
            var id = prediction.Id;
            if (local) {
                ++UnityEngine.Time.frameCount;
                recipient.BeforeFrame(i+1);
            }
            var wrong = id;
            ++wrong.Number;
            ActionPair pair;
            ulong epoch;
            Check(OpenXRActionRoute.UgevrXr11ReadActions(host.ActionToken,ref wrong,out pair,out epoch)==0, "wrong id");
            if (observe != null)
            {
                injector.CheckOwner();
                ++UnityEngine.Time.frameCount;
                UnityEngine.Camera.Eye(leftTarget);
                UnityEngine.Camera.Eye(rightTarget);
            }
            route.Capture(id);
            Check(OpenXRActionRoute.UgevrXr11ReadActions(host.ActionToken,ref id,out pair,out epoch)==0, "duplicate");
            var left = EyeAt(124+4*(i%8));
            var right = EyeAt(103+4*(i%8));
            Check(host.Submit(Issue,id,left,right) && host.Tick(Issue), "submit");
            Marshal.Release(left);
            Marshal.Release(right);
            if (observe != null)
            {
                injector.Pass(OpenXRD3D11Scheduler.Pass.Submitted, id);
                if (i == 0 && jitter == 0)
                {
                    bool refusedOrder = false;
                    try { observe(1, id.Generation, id.Number, (ulong)id.DisplayTime, rightTarget, leftTarget); }
                    catch (InvalidOperationException ex) { refusedOrder = ex.Message == "Unexpected local action eye order"; }
                    Check(refusedOrder, "accepted exchanged eyes");
                }
                observe((ulong)i + 1, id.Generation, id.Number, (ulong)id.DisplayTime, leftTarget, rightTarget);
            }
            else if (bound) injector.Pass(OpenXRD3D11Scheduler.Pass.Submitted, id);
            else if (local) recipient.Submit(id);
            else route.Commit(id);
            if (local) recipient.CheckFrame(i + 1);
        }
        if (syncFault) {
            OpenXRD3D11Handoff.Prediction stale;
            Check(host.Read(out status) && status.State == Host.Phase.Failed && status.Failure == -2 &&
                !host.Take(out stale), "failed sync published a frame");
        }
        if (revoke) {
            injector.RevokeBinding();
            var lines = route.Receipts;
            Check(lines.Length == 9 && lines[6].StartsWith("cancel recipient=1 ") &&
                lines[7] == "removed recipient=1" && lines[8] == "closed recipients=1", "held binding cancellation");
        }
        bool fault = args.Length > 0 && !syncFault && !local && !bound && observe == null;
        if (fault) {
            OpenXRD3D11Handoff.Prediction last;
            Check(host.Take(out last) && host.Skip(Issue,last.Id), "skip last prediction");
            ActionPair stale;
            ulong epoch;
            Check(OpenXRActionRoute.UgevrXr11ReadActions(host.ActionToken,ref last.Id,out stale,out epoch)==0,
                "late read after skip");
            ProbeFailActionCleanup();
        }
        if (refusedSwitch) recipient.CheckFailedSwitch();
        else {
            route.Close();
            route.Close();
            if (local) recipient.CheckClosed();
        }
        Check(host.Stop(Issue), "stop");
        Check(host.Read(out status) && status.State == Host.Phase.Drained && status.DestroyColor == 0 &&
            status.DestroySpace == 0 && status.DestroySession == 0 && status.DestroyInstance == 0 &&
            (syncFault ? status.Failure == -2 : fault ? status.Failure == -2 && Marshal.PtrToStringAnsi(status.FailedCall) == "action cleanup" :
             status.Failure == Int32.MinValue && status.FailedCall == IntPtr.Zero) && host.Release(), status.ToString());
        if (observe != null)
        {
            Check(route.Receipts.Length == 0, "mixed recording and component");
            observe(0,0,0,0,null,null);
            if (jitter != 0)
            {
                ((IDisposable)observe.Target).Dispose();
                Check(UnityEngine.Camera.Detached && UnityEngine.MonoBehaviour.Destroyed == 4, "jitter cleanup");
            }
        }
        foreach (var line in route.Receipts) Console.WriteLine("OPENXR_ACTION " + line);
        ulong frames, valid, time;
        int error;
        Check(ProbeRead(out frames,out valid,out time,out error)==1 && frames==(ulong)count && valid==frames && time==frames*11111111 && error==0,"pixels");
        uint syncs, poses, spaces;
        Check(ProbeReadActions(out syncs,out poses,out spaces)==1, "lifecycle");
        if (jitter != 0) Check(syncs == 23 && poses == 92 && spaces == 4, "jitter lifecycle");
        if (syncFault) {
            var lines = route.Receipts;
            Check(syncs == 5 && poses == 16 && spaces == 4 && lines.Length == 9 &&
                lines[6].StartsWith("cancel recipient=1 ") && lines[7] == "removed recipient=1" &&
                lines[8] == "closed recipients=1", "sync failure cleanup");
        }
        Console.WriteLine("OPENXR_ACTION native syncs={0} poses={1} spaces={2}", syncs,poses,spaces);
        if (bound) {
            var selection = injector.Selection;
            Console.WriteLine("OPENXR_BINDING game={0} touch={1} index={2}", selection.GameId, selection.Touch, selection.Index);
            for (uint row = 0; row < 24; ++row)
                Console.WriteLine("OPENXR_BINDING row={0} path={1}", row, Marshal.PtrToStringAnsi(ProbeSuggestedPath(row)));
            Check(ProbeSuggestedPath(24) == IntPtr.Zero, "extra native binding");
        }
    }
}
