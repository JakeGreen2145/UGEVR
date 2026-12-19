using System;
using System.IO;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr;
using UGEVR.Pose;

public static class PoseScenario
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryExW(string file, IntPtr reserved, uint flags);

    static void Require(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    public static void Run(string directory, Action<string> log)
    {
        Require(IntPtr.Size == 8, "requires x64");
#if !OFFLINE
        Require(Type.GetType("Mono.Runtime") != null, "requires Unity Mono");
#endif
        // Pin the shipping bridge and resolve its import from the same private directory.
        // Keep both loaded through all reverse callbacks and process shutdown.
        foreach (string name in new[] { "openvr_api.dll", "UnityVRRenderBridge.dll" })
            Require(LoadLibraryExW(Path.Combine(directory, name), IntPtr.Zero, 8) != IntPtr.Zero,
                    "load " + name + " error " + Marshal.GetLastWin32Error());
        var owner = Thread.CurrentThread;
        var host = new OpenVrPoseHost();
        PoseClient client = null, failed = null, latest = null, duplicate;
        PoseBorrow saved = null;
        HeadPose copy = new HeadPose(), expired;
        int calls = 0, code;
        var first = TrackingMath.FromOpenVr(new double[] {0,0,1,1.25, 0,1,0,-2, -1,0,0,3.5});
        var second = TrackingMath.FromOpenVr(new double[] {1,0,0,-4, 0,1,0,5, 0,0,1,-6});
        Action<PoseBorrow> read = delegate(PoseBorrow borrow) {
            Require(Thread.CurrentThread == owner, "callback thread");
            saved = borrow;
            Require(borrow.TryRead(out copy) == PoseStatus.Ok, "borrow");
            ++calls;
        };
        Action report = delegate {
            log(string.Format(CultureInfo.InvariantCulture, "copy {0} {1} {2:R} {3:R} {4:R} {5:R} {6:R} {7:R} {8:R} ns={9}",
                copy.Generation, copy.Frame, copy.X, copy.Y, copy.Z, copy.Qx, copy.Qy, copy.Qz, copy.Qw,
                host.LastCallbackNanoseconds));
        };
        try
        {
            Require(OpenVrPoseRegistration.Attach(host, delegate(PoseBorrow b) {
                read(b);
                Require(client.Stop() == PoseStatus.Busy, "nested stop");
            }, out client) == PoseStatus.Ok, "register");
            Require(OpenVrPoseRegistration.Attach(host, read, out duplicate) == PoseStatus.Busy && duplicate == null,
                    "duplicate registration");
            GC.Collect();
            GC.WaitForPendingFinalizers();
            log("registered duplicate=Busy");
            Require(host.Publish(7, 42, first, out code) == 0 && code == 0 && calls == 1, "first dispatch");
            report();
            Require(saved.TryRead(out expired) == PoseStatus.Expired, "retained borrow");
            Require(host.Publish(8, 1, second, out code) == 0 && code == 0 && calls == 2, "generation");
            report();
            Require(host.Publish(7, 43, first, out code) == (int)PoseStatus.Expired && calls == 2, "stale");
            Require(OpenVrPoseRegistration.Attach(host, delegate(PoseBorrow b) {
                read(b);
                throw new ApplicationException("controlled consumer fault");
            }, out failed) == PoseStatus.Ok, "replace");
            Require(client.Stop() == PoseStatus.Ok, "old ticket");
            log("stale=Expired oldStop=Ok");
            int status = host.Publish(8, 2, second, out code);
            Require(status == (int)PoseStatus.CallbackFailed && code == -9 && calls == 3, "consumer failure");
            report();
            Require(saved.TryRead(out expired) == PoseStatus.Expired && failed.Stop() == PoseStatus.Ok, "fault cleanup");
            Require(host.Publish(8, 3, first, out code) == 0 && calls == 3, "callback after failure");
            log("failure=-9 client=-9 expired=True detached=True");
            Require(OpenVrPoseRegistration.Attach(host, delegate(PoseBorrow b) {
                host.Close();
                read(b);
            }, out latest) == PoseStatus.Ok, "restart");
            Require(host.Publish(9, 1, first, out code) == 0 && code == 0 && calls == 4, "close during callback");
            report();
            Require(saved.TryRead(out expired) == PoseStatus.Expired && latest.Stop() == PoseStatus.Ok &&
                latest.Stop() == PoseStatus.Ok && host.Publish(9, 2, first, out code) == 0 && calls == 4 &&
                OpenVrPoseRegistration.Attach(host, read, out duplicate) == PoseStatus.Stopped, "sealed host");
            log("closed calls=" + calls + " restart=Stopped");
        }
        finally
        {
            host.Close();
            foreach (var c in new[] { client, failed, latest })
                if (c != null) Require(c.Stop() == PoseStatus.Ok, "final stop");
        }
        log("cleanup ok");
    }

#if OFFLINE
    public static void Main() { Run(AppDomain.CurrentDomain.BaseDirectory, Console.WriteLine); }
#endif
}
