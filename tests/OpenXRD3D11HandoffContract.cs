using System;
using System.Runtime.InteropServices;
using System.Threading;
using Xr = Ugevr.OpenXRD3D11Handoff;

class Contract
{
    const string Library = "UGEVR.OpenXR.dll";
    [DllImport(Library)] static extern IntPtr Start(out IntPtr left, out IntPtr right);
    [DllImport(Library)] static extern void Transition(ulong number);
    [DllImport(Library)] static extern void Predict(ulong number);
    [DllImport(Library)] static extern void Verify(int step);
    [DllImport(Library)] static extern void DestroyFixture();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate void Event(int ticket, IntPtr data);

    static void Check(bool value)
    {
        if (!value) throw new Exception("Handoff contract failed");
    }

    static void Main()
    {
        IntPtr left, right;
        IntPtr host = Start(out left, out right);
        var render = (Event)Marshal.GetDelegateForFunctionPointer(Xr.RenderEvent(), typeof(Event));
        int old = 0;
        for (int step = 0; step < 4; ++step)
        {
            ulong number = 0x200000001UL + (ulong)step;
            if (step == 1) Transition(number);
            if (step > 0) number++;
            Predict(number);
            int ticket = 0;
            var worker = new Thread(() => {
                Xr.Prediction p, empty;
                Check(Xr.Take(host, out p) == 1 && Xr.Take(host, out empty) == 0);
                Check(p.Id.Number == number && p.Id.Generation == (step == 0 ? 0x100000001UL : 0x100000002UL) &&
                    p.Id.DisplayTime == 0x12345678AL + step + (step > 0 ? 1 : 0) && p.Width == 13 && p.Height == 7);
                Check(p.Left.X == -.03f && p.Right.X == .03f && p.Left.Qw == 1 && p.Right.Qy == 1 &&
                    p.Left.AngleLeft == -.9f && p.Left.AngleRight == .7f &&
                    p.Right.AngleUp == .6f && p.Right.AngleDown == -.8f);
                var bad = p.Id;
                bad.Number--;
                Check(Xr.Skip(host, bad) == 0);
                bad = p.Id;
                bad.Generation--;
                Check(Xr.Submit(host, bad, left, right) == 0);
                bad = p.Id;
                bad.DisplayTime++;
                Check(Xr.Skip(host, bad) == 0 && Xr.Submit(host, p.Id, left, left) == 0);
                ticket = step == 2 ? Xr.Skip(host, p.Id) : Xr.Submit(host, p.Id, left, right);
                Check(ticket > 0 && Xr.Skip(host, p.Id) == 0);
                render(ticket, host);
            });
            worker.Start();
            worker.Join();
            render(old, host);
            Verify(-1);
            if (step == 1 || step == 2)
            {
                render(ticket, host);
                render(ticket, host);
            }
            Verify(step);
            old = ticket;
        }
        render(old, host);
        DestroyFixture();
        Console.WriteLine("OpenXR managed handoff passed (scripted dispatch, CPU WARP).");
    }
}
