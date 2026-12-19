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
    static void Main(string[] args)
    {
        var seed = EyeAt(124);
        var refused = new Host(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ActionDevice.dll"), seed, 28);
        var inactive = new OpenXRActionRoute(refused.ActionToken);
        Host.Status rejection;
        Check(refused.Tick(Issue) && refused.Read(out rejection) && rejection.State == Host.Phase.Failed &&
            Marshal.PtrToStringAnsi(rejection.FailedCall) == "scripted action loader", "unmarked loader");
        inactive.Close();
        Check(refused.Stop(Issue) && refused.Release(), "refusal cleanup");
        Check(ProbeBind(seed) == 1, "bind");
        var host = new Host(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "openxr_loader.dll"), seed, 28);
        Marshal.Release(seed);
        bool refusedSwitch = args.Length > 0 && (args[0] == "refuse-switch" || args[0] == "refuse-menu");
        bool local = args.Length > 0 && (refusedSwitch || args[0] == "local" || args[0] == "disable" ||
            args[0] == "pad" || args[0] == "dpad" || args[0] == "switch" || args[0] == "return" || args[0].StartsWith("menu-"));
        var recipient = local ? new LocalPlayerContract(host, args[0]) : null;
        var injector = args.Length > 0 && args[0] == "component" ? new Injector(host) : null;
        var route = injector != null ? injector.Enable() : local ? recipient.Route : new OpenXRActionRoute(host.ActionToken);
        var observe = injector != null ? LocalActionObserver.Attach(injector) : null;
        var leftTarget = new UnityEngine.RenderTexture();
        var rightTarget = new UnityEngine.RenderTexture();
        Host.Status status;
        Check(host.Tick(Issue) && host.Tick(Issue), "tick");
        bool syncFault = args.Length > 0 && args[0] == "sync";
        if (syncFault) ProbeFailActionSync();
        int count = syncFault || refusedSwitch ? 4 : 8;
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
            var left = EyeAt(124+4*i);
            var right = EyeAt(103+4*i);
            Check(host.Submit(Issue,id,left,right) && host.Tick(Issue), "submit");
            Marshal.Release(left);
            Marshal.Release(right);
            if (observe != null)
            {
                injector.Pass(OpenXRD3D11Scheduler.Pass.Submitted, id);
                if (i == 0)
                {
                    bool refusedOrder = false;
                    try { observe(1, id.Generation, id.Number, (ulong)id.DisplayTime, rightTarget, leftTarget); }
                    catch (InvalidOperationException ex) { refusedOrder = ex.Message == "Unexpected local action eye order"; }
                    Check(refusedOrder, "accepted exchanged eyes");
                }
                observe((ulong)i + 1, id.Generation, id.Number, (ulong)id.DisplayTime, leftTarget, rightTarget);
            }
            else if (local) recipient.Submit(id);
            else route.Commit(id);
            if (local) recipient.CheckFrame(i + 1);
        }
        if (syncFault) {
            OpenXRD3D11Handoff.Prediction stale;
            Check(host.Read(out status) && status.State == Host.Phase.Failed && status.Failure == -2 &&
                !host.Take(out stale), "failed sync published a frame");
        }
        bool fault = args.Length > 0 && !syncFault && !local && observe == null;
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
        }
        foreach (var line in route.Receipts) Console.WriteLine("OPENXR_ACTION " + line);
        ulong frames, valid, time;
        int error;
        Check(ProbeRead(out frames,out valid,out time,out error)==1 && frames==(ulong)count && valid==frames && time==frames*11111111 && error==0,"pixels");
        uint syncs, poses, spaces;
        Check(ProbeReadActions(out syncs,out poses,out spaces)==1, "lifecycle");
        if (syncFault) {
            var lines = route.Receipts;
            Check(syncs == 5 && poses == 16 && spaces == 4 && lines.Length == 9 &&
                lines[6].StartsWith("cancel recipient=1 ") && lines[7] == "removed recipient=1" &&
                lines[8] == "closed recipients=1", "sync failure cleanup");
        }
        Console.WriteLine("OPENXR_ACTION native syncs={0} poses={1} spaces={2}", syncs,poses,spaces);
    }
}
