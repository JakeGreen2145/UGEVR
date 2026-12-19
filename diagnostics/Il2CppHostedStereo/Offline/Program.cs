using System;
using System.Collections.Generic;
using Host = Ugevr.OpenXRD3D11Host;

namespace Ugevr;

// Exercise the plugin's completion decisions against host status snapshots.
// No Unity or native runtime is loaded.
internal sealed partial class StereoRun
{
    static void Require(bool condition)
    {
        if (!condition) throw new Exception("Unexpected stereo completion state");
    }

    static void Main(string[] args)
    {
        if (args.Length != 0)
        {
            if (args is not ["--verify-payloads", _, _])
                throw new ArgumentException("Expected --verify-payloads ORDINARY RECEIVER");
            foreach (bool receiver in new[] { false, true })
            {
                string kind = receiver ? "receiver" : "ordinary";
                try
                {
                    UGEVR.Controller.ChartFiles.VerifyPayload(args[receiver ? 2 : 1], receiver);
                    Console.WriteLine(kind + " payload matches the controller.");
                }
                catch (IOException error)
                {
                    Console.Error.WriteLine(kind + " payload refused. " + error.Message);
                    Environment.ExitCode = 1;
                }
            }
            return;
        }
        var log = new List<string>();
        var run = new StereoRun(log.Add);
        var status = new Host.Status { State = Host.Phase.Running, Tick = 9, Finished = 9,
            LastOutcome = Host.Outcome.Submitted, Failure = int.MinValue };
        for (int i = 0; i < 8; i++)
        {
            run.ObserveCompletion(status);
            Require(!run.stopping);
        }
        status.Tick = 10;
        run.ObserveCompletion(status);
        Require(run.stopping && !run.failed);
        status.State = Host.Phase.Drained;
        status.Finished = 10;
        status.LastOutcome = Host.Outcome.Skipped;
        int released = 0, verified = 0;
        run.Finish(status, () => released++, () => verified++);
        Require(released == 1 && verified == 1 && !run.failed);

        log.Clear();
        run = new StereoRun(log.Add);
        run.Fail("first divergence");
        run.Fail("secondary");
        var early = new Host.Status { State = Host.Phase.Drained, Tick = 2, Finished = 2,
            Failure = -9, DestroyColor = int.MinValue };
        run.Finish(early, () => released++, () => verified++);
        Require(run.failed && released == 2 && verified == 1 && log.Count == 2);
        Require(log[0] == "failed=first divergence" &&
                log[1].StartsWith("cleanup phase=Drained tick=2 ") && log[1].Contains("failure=-9"));

        early.DestroySpace = -1;
        try
        {
            run.Finish(early, () => released++, () => verified++);
            throw new Exception("Destroy failure accepted");
        }
        catch (InvalidOperationException e) when (e.Message == "teardown") { }
        Require(released == 3 && verified == 1);

        log.Clear();
        run = new StereoRun(log.Add);
        run.Finish(status, () => released++, () => throw new InvalidOperationException("bad pixels"));
        Require(run.failed && released == 4 && log.Count == 2 &&
                log[0].StartsWith("cleanup phase=Drained") && log[1].StartsWith("failed=") &&
                log[1].Contains("bad pixels"));
        Console.WriteLine("Delayed tick, successful drain, early failure, destroy failure and pixel failure passed.");
        if (OperatingSystem.IsWindows()) ControlledStop();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static void ControlledStop()
    {
        var id = Guid.NewGuid().ToString("N");
        var log = new List<string>();
        var run = new StereoRun(log.Add, id);
        var status = new Host.Status { State = Host.Phase.Running, Tick = 2, Finished = 2,
            LastOutcome = Host.Outcome.Submitted, Failure = int.MinValue };
        run.ObserveCompletion(status);
        Require(!run.stopping && log.Count == 0);
        status.Tick = 3;
        run.ObserveCompletion(status);
        Require(!run.stopping && log.Single() == "waiting=stop pair=1 tick=3");
        using (var signal = EventWaitHandle.OpenExisting($@"Local\UGEVR.Chart.{id}.{Environment.ProcessId}"))
        {
            Require(signal.Set());
            run.ObserveCompletion(status);
        }
        Require(run.stopping && log.Last() == "stop=received");
        status.State = Host.Phase.Drained;
        status.Finished = 3;
        status.LastOutcome = Host.Outcome.Skipped;
        bool released = false;
        run.Finish(status, () => released = true, () => Require(released));
        Require(!run.failed && released);

        var root = Directory.CreateTempSubdirectory("chart-receipt-");
        try
        {
            File.WriteAllText(Path.Combine(root.FullName, "player.log"),
                "CHART start 2019.4.31f1 Linear Direct3D11\nCHART unchanged=480\n");
            var bep = root.CreateSubdirectory("Hosted/BepInEx");
            var path = Path.Combine(bep.FullName, "LogOutput.log");
            var trace = "UGEVR_HOST inactive=opt_in_required\n" +
                "HOST_STEREO bound=Linear D3D11 Built-in format=28 openvr=absent\n" +
                "HOST_STEREO pair=1 generation=1 frame=2 time=11111111 restored=yes\n" +
                string.Concat(log.Select(s => "HOST_STEREO " + s + "\n")) +
                "HOST_STEREO submitted=1 valid=1 time=11111111 error=0\n" +
                "HOST_STEREO restored=yes drained=yes openvr=absent passes=9\n";
            File.WriteAllText(path, trace);
            UGEVR.Controller.ChartReceipt.Verify(root.FullName, true);
            foreach (var invalid in new[] { trace.Replace("stop=received", "stop=missing"),
                        trace.Replace("tick=3 failedCall", "tick=2 failedCall"), trace.Replace("valid=1", "valid=0"),
                        trace.Replace("instance=0", "instance=-1"), trace + trace })
            {
                File.WriteAllText(path, invalid);
                try { UGEVR.Controller.ChartReceipt.Verify(root.FullName, true); }
                catch (InvalidOperationException) { continue; }
                throw new Exception("Invalid stop receipt accepted");
            }
        }
        finally { root.Delete(true); }
        Console.WriteLine("One-pair stop signal, drain and controller receipt checks passed.");
    }
}
