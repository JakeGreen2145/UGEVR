using System;
using System.Runtime.InteropServices;
using System.Threading;
using Host = Ugevr.OpenXRD3D11Host;
using Prediction = Ugevr.OpenXRD3D11Handoff.Prediction;

class HostContract
{
    const string Library = "UgevrTestFixture.dll";
    static readonly string Loader = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "openxr_loader.dll");
    [DllImport(Library)] static extern void Setup(out IntPtr left, out IntPtr right);
    [DllImport(Library)] static extern void NewDevice(out IntPtr left, out IntPtr right);
    [DllImport(Library)] static extern void ReplaceImages();
    [DllImport(Library)] static extern void Verify(string expected, int retained, int copied);
    [DllImport(Library)] static extern void Fault(string value);
    [DllImport(Library)] static extern void Finish();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate void Event(int ticket, IntPtr data);
    static Action pending;
    static void Issue(IntPtr callback, int ticket, IntPtr data)
    {
        var render = (Event)Marshal.GetDelegateForFunctionPointer(callback, typeof(Event));
        pending = () => render(ticket, data);
    }
    static void Check(bool ok)
    {
        if (!ok) throw new Exception("D3D11 host contract failed");
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string name);

    static void Main()
    {
        IntPtr left, right;
        Setup(out left, out right);
        Prediction p;
        Host.Status status;
        string path = Loader;
        Check(GetModuleHandle(path) == IntPtr.Zero);
        // A missing absolute path must never fall back to the DLL beside this EXE.
        var missing = new Host(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "missing", "openxr_loader.dll"), left, 28);
        Check(missing.Tick(Issue));
        pending();
        Check(missing.Read(out status) && status.State == Host.Phase.Failed && status.LoaderError != 0);
        Check(missing.Stop(Issue));
        pending();
        Check(missing.Release() && GetModuleHandle(path) == IntPtr.Zero);
        var host = new Host(path, left, 28);
        Check(!host.Release() && host.Tick(Issue));
        Action first = pending;
        Verify("", 1, 0);
        first();
        first();
        Check(GetModuleHandle(path) != IntPtr.Zero);
        Verify("CPPWL", 0, 0);
        Check(host.Take(out p) && p.Id.Generation == 1 && p.Id.Number == 1);
        var stale = p.Id;
        Check(host.Submit(Issue, p.Id, left, right));
        Action late = pending;
        var worker = new Thread(() => late());
        worker.Start();
        worker.Join();
        Verify("", 1, 0);
        Check(host.Tick(Issue));
        pending();
        late();
        Verify("sPWL", 0, 0);
        Check(host.Read(out status) && status.Abandoned == 1 && status.Finished == 1);
        Check(host.Take(out p) && !host.Skip(Issue, stale) && host.Submit(Issue, p.Id, left, right));
        pending();
        pending();
        Verify("AwRE", 0, 1);
        Check(host.Read(out status) && status.LastOutcome == Host.Outcome.Submitted);
        Check(host.Tick(Issue));
        pending();
        Check(host.Tick(Issue));
        pending(); // never taken
        Check(host.Take(out p) && host.Skip(Issue, p.Id));
        pending();
        Verify("PWLsPWLs", 0, 1);
        Check(host.Tick(Issue));
        pending();
        Check(host.Take(out p) && host.Submit(Issue, p.Id, left, right));
        Action queued = pending;
        Check(host.Stop(Issue) && !host.Tick(Issue) && !host.Release());
        Action drain = pending;
        queued();
        Verify("PWL", 1, 1);
        drain();
        drain();
        Verify("sABSI", 0, 1);
        Check(host.Read(out status) && status.State == Host.Phase.Drained && status.Abandoned == 3 &&
            status.DestroyInstance == 0 && status.DestroySession == 0 && host.Release());
        Check(!host.Read(out status) && !host.Release() && !host.Stop(Issue));

        Check(GetModuleHandle(path) == IntPtr.Zero);
        var next = new Host(path, left, 28);
        Check(next.Tick(Issue));
        pending();
        Check(next.Take(out p) && p.Id.Generation == 2 && next.Submit(Issue, p.Id, left, right));
        first();
        late(); // identical local ticket on the replacement
        drain();
        Verify("CPPWL", 1, 1);
        pending();
        Check(next.Stop(Issue));
        pending();
        Check(next.Release());
        Verify("AwREABSI", 0, 1);

        next = new Host(path, left, 28);
        Check(next.Tick(Issue));
        Action delayed = pending;
        Check(next.Stop(Issue));
        pending();
        Check(next.Release());
        delayed();
        Verify("", 0, 1);

        // Bootstrap a different WARP device, initially with the previous
        // device's swapchain. No frame or generation may escape.
        IntPtr oldRight = right;
        NewDevice(out left, out right);
        next = new Host(path, left, 28);
        Check(next.Tick(Issue));
        pending();
        Check(next.Read(out status) && status.State == Host.Phase.Failed && status.Generation == 0 &&
            status.RequiredRestart == Host.Restart.Device && status.Failure == -38 &&
            !next.Take(out p) && !next.Tick(Issue));
        Verify("CPABS", 0, 1);
        Check(next.Stop(Issue));
        pending();
        Check(next.Read(out status) && status.State == Host.Phase.Drained &&
            status.DestroyColor == 0 && status.DestroySpace == 0 && status.DestroySession == 0 &&
            status.DestroyInstance == 0 && next.Release());
        Verify("I", 0, 1);

        ReplaceImages();
        next = new Host(path, left, 28);
        Check(next.Tick(Issue));
        pending();
        Check(next.Take(out p) && p.Id.Generation == 3 && next.Submit(Issue, p.Id, left, oldRight));
        late(); // same ticket, retired owner
        Verify("CPPWL", 1, 0);
        pending();
        Check(next.Read(out status) && status.LastOutcome == Host.Outcome.WriteFailed);
        Verify("AwRs", 0, 0); // neither destination slice changed
        Check(next.Tick(Issue));
        pending();
        Check(next.Take(out p) && p.Id.Generation == 3 && next.Submit(Issue, p.Id, left, right));
        pending();
        Check(next.Read(out status) && status.LastOutcome == Host.Outcome.Submitted);
        Verify("PWLAwRE", 0, 1);
        Fault("burst");
        Check(next.Tick(Issue));
        pending();
        Check(!next.Take(out p) && next.Read(out status) && status.State == Host.Phase.Waiting);
        Verify(new string('P', 16), 0, 1);
        Check(next.Tick(Issue));
        pending();
        Check(!next.Take(out p) && next.Read(out status) && status.Generation == 4);
        Verify("PPPWs", 0, 1); // VISIBLE, effective LOCAL change, empty queue, no locate.
        Check(next.Tick(Issue));
        pending();
        Check(next.Take(out p) && p.Id.Generation == 4 && next.Skip(Issue, p.Id));
        pending();
        Verify("PWLs", 0, 1);
        Check(next.Stop(Issue));
        pending();
        Check(next.Release());
        Verify("ABSI", 0, 1);

        // The wait fails before a write. The empty end then loses the instance.
        // Report the original refusal and escalate restart independently.
        next = new Host(path, left, 28);
        Check(next.Tick(Issue));
        pending();
        Check(next.Take(out p) && next.Submit(Issue, p.Id, left, right));
        Fault("wait-then-loss");
        pending();
        Check(next.Read(out status) && status.State == Host.Phase.Failed &&
            status.LastOutcome == Host.Outcome.ImageWaitFailed && status.Generation == 0 &&
            status.RequiredRestart == Host.Restart.Instance && status.Failure == -2 &&
            Marshal.PtrToStringAnsi(status.FailedCall) == "xrWaitSwapchainImage" && !next.Tick(Issue));
        Verify("CPPWLAwsABS", 0, 1);
        Check(next.Stop(Issue));
        pending();
        Check(next.Read(out status) && status.State == Host.Phase.Drained && status.Failure == -2 &&
            Marshal.PtrToStringAnsi(status.FailedCall) == "xrWaitSwapchainImage" &&
            status.DestroyColor == 0 && status.DestroySpace == 0 && status.DestroySession == 0 &&
            status.DestroyInstance == 0 && next.Release());
        Verify("I", 0, 1);

        Fault("color");
        next = new Host(path, left, 28);
        Check(next.Tick(Issue));
        pending();
        Check(next.Read(out status) && status.State == Host.Phase.Failed && status.Failure < 0 &&
            status.RequiredRestart == Host.Restart.Session && !next.Tick(Issue));
        Fault("cleanup");
        Check(next.Stop(Issue));
        pending();
        Check(next.Read(out status) && status.DestroyInstance < 0 && status.DestroyColor == int.MinValue &&
            status.DestroySpace == 0 && next.Release());
        Verify("CBSI", 0, 1);
        Check(GetModuleHandle(path) != IntPtr.Zero); // Failed instance destruction retains the loader.
        Finish();
        Console.WriteLine("OpenXR D3D11 managed host passed (scripted dispatch, CPU WARP).");
    }
}
