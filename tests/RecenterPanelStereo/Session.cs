using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using Ugevr;

public partial class Injector
{
    readonly string directory, controller;
    readonly InjectorSession session;
    readonly ulong? expectedCount;

    public static void Main(string[] args)
    {
        Environment.SetEnvironmentVariable(CameraOffset.EnvironmentKey, null);
        Environment.SetEnvironmentVariable(CameraMotionSettings.EnvironmentKey, null);
        if (args is ["--quick-profile-only"])
        {
            string folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,
                "quick-panel-" + Guid.NewGuid().ToString("N"))).FullName;
            var old = Environment.GetEnvironmentVariable("UGEVR_QUICK_PROFILE");
            try
            {
                Environment.SetEnvironmentVariable("UGEVR_QUICK_PROFILE", "1");
                var injector = new Injector(folder, profile: true, controller: null);
                using (injector.cameras) injector.CheckQuickProfileInput();
                var outer = new Injector(folder, profile: true, controller: null);
                using (outer.cameras) outer.CheckOuterPanel();
            }
            finally
            {
                Environment.SetEnvironmentVariable("UGEVR_QUICK_PROFILE", old);
                Directory.Delete(folder, true);
            }
            return;
        }
        foreach (bool profile in new[] { false, true })
        {
            string directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,
                "panel-" + Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                var injector = new Injector(directory, profile, args.Length == 0 ? null : args[0]);
                Logger.applied = 0;
                using (injector.cameras) injector.CheckPanel();
                var generic = new Injector(directory, profile, controller: null);
                using (generic.cameras) generic.CheckGenericQuickSettings();
            }
            finally { Directory.Delete(directory, true); }
        }
    }

    Injector(string directory, bool profile, string controller)
    {
        this.directory = directory;
        this.controller = controller;
        string run = Guid.NewGuid().ToString("D");
        using var process = Process.GetCurrentProcess();
        session = new InjectorSession(run, directory, process.Id);
        session.EyeTarget = new EyeTargetSize(1400, 1200, "auto", 4096);
        string receipt = $"schema_version: 1\nrun_id: {run}\nstate: active\n" +
            $"executable: {JsonSerializer.Serialize(Environment.ProcessPath)}\nprocess_id: {process.Id}\n" +
            $"process_start_utc_ticks: {process.StartTime.ToUniversalTime().Ticks}\n" +
            "owned_process: false\nlast_error: ''\ncleanup_complete: false\n";
        if (profile)
        {
            Environment.SetEnvironmentVariable("UGEVR_TRACKING_UNITS", "1");
            Environment.SetEnvironmentVariable("UGEVR_TRACKING_TILT", "false");
            double units = 1;
            bool tilt = false;
            Check(session.ApplyStartupTracking(ref units, ref tilt), "startup tracking");
            receipt += "profile_game_id: steam:123\nrequested_Tracking_UnitsPerMeter: 1\n" +
                "requested_Tracking_RetainGamePitchAndRoll: false\nrequested_camera_offset: '0:0,0,0'\n";
            session.CameraShortcutCount = 7;
            expectedCount = 8;
        }
        File.WriteAllText(Path.Combine(directory, "session.yaml"), receipt);
    }

    void Publish(bool force) =>
        session.Publish(DateTime.UtcNow, "offline", true, true, true, frameId, force, generation, frameId);

    void ChangePlacementFromDesktop(string value)
    {
        if (controller == null)
        {
            session.Acknowledge(new SessionCommand { Enabled = true, Revision = session.AcknowledgedRevision + 1,
                PanelPlacement = PanelPlacementSettings.ParseDefault(value) });
            Publish(true);
            return;
        }
        Publish(true);
        var start = new ProcessStartInfo("dotnet") {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
            ArgumentList = { controller, "configure", "--session-dir", directory, "--enabled", "true",
                "--panel-placement", value, "--timeout-seconds", "4" }
        };
        using var child = Process.Start(start);
        var output = child.StandardOutput.ReadToEndAsync();
        var timer = Stopwatch.StartNew();
        bool acknowledged = false;
        while (!child.HasExited && timer.Elapsed.TotalSeconds < 5)
        {
            var command = session.Poll(DateTime.UtcNow);
            if (command != null)
            {
                Check(command.Enabled && !command.NeedsPose &&
                    command.PanelPlacement == PanelPlacementSettings.ParseDefault(value), "typed desktop command");
                session.Acknowledge(command);
                Publish(true);
                acknowledged = true;
            }
            Thread.Sleep(10);
        }
        Check(child.WaitForExit(1000) && child.ExitCode == 0 && acknowledged &&
            output.GetAwaiter().GetResult().Contains("panel_placement: \"" + value + "\""), "desktop placement acknowledgment");
    }

    void CheckStatus()
    {
        string heartbeat = File.ReadAllText(Path.Combine(directory, "injector-status.yaml"));
        Check(heartbeat.Contains("camera_shortcut_count:") == expectedCount.HasValue &&
            heartbeat.Contains("startup_camera_offset:") == expectedCount.HasValue, "profile-only heartbeat fields");
        var placement = PanelPlacementSettings.FormatDefault(session.AppliedPanelPlacement);
        Check(heartbeat.Contains("panel_placement: '" + placement + "'"), "committed placement heartbeat");
        if (controller == null) return;
        var start = new ProcessStartInfo("dotnet") {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
            ArgumentList = { controller, "status", "--session-dir", directory }
        };
        using var child = Process.Start(start);
        string output = child.StandardOutput.ReadToEnd();
        child.WaitForExit();
        Check(child.ExitCode == 0 && output.Contains("injector_status: \"fresh\"") &&
            output.Contains("panel_placement: \"" + placement + "\"") &&
            (expectedCount.HasValue ? output.Contains("camera_shortcut_count: \"8\"") :
                !output.Contains("camera_shortcut_count:")), "controller rejected heartbeat: " + output);
        Console.WriteLine("PASS controller status fresh, shortcut count " + (expectedCount?.ToString() ?? "omitted"));
    }
}
