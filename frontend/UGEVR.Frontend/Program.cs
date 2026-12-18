using System.Diagnostics;
using System.Text.Json;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static class Program
{
    static string Display(string value) => string.Concat(value.Select(c => char.IsControl(c) ? ' ' : c));

    static async Task<(int Exit, string Text)> Query(params string[] arguments)
    {
        var command = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true };
        command.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "UGEVR.Controller.dll"));
        foreach (var argument in arguments) command.ArgumentList.Add(argument);
        using var child = Process.Start(command) ?? throw new IOException("Cannot start the controller.");
        var output = child.StandardOutput.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await child.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException)
        {
            if (!child.HasExited) child.Kill();
            throw new IOException("Controller read timed out. Check file access before refreshing.");
        }
        return (child.ExitCode, await output);
    }

    static async Task Inspect(string path)
    {
        var (exit, text) = await Query("inspect", "--game-exe", path, "--format", "json");
        using var document = JsonDocument.Parse(text);
        var report = document.RootElement;
        if (report.GetProperty("schema_version").GetInt32() != 1 || report.GetProperty("command").GetString() != "inspect")
            throw new FormatException("Unsupported inspection report.");
        Console.WriteLine("File inspection only. Runtime support and loader compatibility are unverified.");
        if (exit != 0)
        {
            var reason = "incomplete inventory";
            if (report.TryGetProperty("reason_code", out var code)) reason = code.ToString();
            else if (report.GetProperty("selected_executable") is { ValueKind: JsonValueKind.Object } selected)
                reason = selected.GetProperty("reason_code").GetString() ?? selected.GetProperty("state").ToString();
            throw new IOException($"Inspection refused ({reason}). Check the selected player path and read access.");
        }
        var pe = report.GetProperty("selected_executable").GetProperty("pe");
        var machine = pe.GetProperty("machine").GetString();
        var unity = report.GetProperty("unity").GetProperty("interpretation").GetString();
        var backend = report.GetProperty("backend").GetProperty("interpretation").GetString();
        var loader = report.GetProperty("loader").GetProperty("interpretation").GetString();
        Console.WriteLine($"Architecture  {machine}\nEngine        {unity}\nBackend       {backend}\nLoader        {loader}");
        if (!report.GetProperty("evidence_complete").GetBoolean())
            Console.WriteLine("Inventory incomplete. Review inaccessible or refused files in the inspect report.");
        if (machine != "x64" || pe.GetProperty("image_kind").GetString() != "executable_image")
            Console.WriteLine("Select the x64 player executable for the startup route.");
        if (unity != "unity_content_candidate" || pe.GetProperty("managed").ValueKind != JsonValueKind.Null)
            Console.WriteLine("Check the actual Unity player path. Provider handoff and attachment are unavailable.");
        if (backend != "mono_content_candidate")
            Console.WriteLine("Verify Mono player files before using this adapter.");
        if (loader != "no_known_artifacts_observed")
            Console.WriteLine("Review existing loader ownership before deployment. No files were replaced.");
    }

    record Identity(string Run, string Path, string Pid, string Ticks);

    static async Task<Identity> Status(string directory, Identity? selected)
    {
        var (exit, text) = await Query("status", "--session-dir", directory);
        var view = FlatYaml.Parse(text);
        if (exit != 0) throw new IOException(view.GetValueOrDefault("error", "Controller status unavailable."));
        var identity = new Identity(view["run_id"], view["executable"], view["process_id"], view["process_start_utc_ticks"]);
        if (selected != null && selected != identity)
            throw new IOException("Session identity changed. Reopen the intended game session explicitly.");
        Console.WriteLine($"Run           {Display(identity.Run)}\nExecutable    {Display(identity.Path)}");
        Console.WriteLine($"PID           {Display(identity.Pid)}\nUTC ticks     {Display(identity.Ticks)}");
        Console.WriteLine($"Session       {Display(view["state"])}\nCleanup done  {Display(view["cleanup_complete"])}");
        Console.WriteLine($"Files restored {Display(view.GetValueOrDefault("deployment_restored", "unknown"))}");
        string process = MatchProcess(identity, view["process_alive"]);
        bool trusted = process == "matched" && view["injector_status"] == "fresh";
        string Field(string key) => trusted ? Display(view.GetValueOrDefault(key, "unknown")) : "unknown";
        Console.WriteLine($"Process       {process}\nInjector      {Display(view["injector_status"])} (controller heartbeat)");
        Console.WriteLine($"Engine ready  {Field("engine_ready")}\nRuntime ready {Field("runtime_ready")}");
        Console.WriteLine($"Rendering     {Field("rendering_active")}\nPairs so far  {Field("submitted_pairs")}");
        Console.WriteLine($"Stream        {Display(view["stream_status"])}\nHeadset image unverified");
        foreach (var reason in new[] { view["last_error"], view.GetValueOrDefault("injector_error") }.Distinct())
            if (!string.IsNullOrWhiteSpace(reason)) Console.WriteLine($"Reported      {Display(reason)}");
        if (process != "matched")
            Console.WriteLine("Check process identity and access. Provider handoff and attachment are unavailable.");
        else if (!trusted)
            Console.WriteLine("Check the selected run and injector log before refreshing.");
        else if (view["runtime_ready"] != "true")
            Console.WriteLine("Check the VR runtime and injector initialization log.");
        if (view["state"] is "failed" or "stopped" && view["cleanup_complete"] != "true")
            Console.WriteLine("Cleanup incomplete. Review the session receipt before another launch.");
        return identity;
    }

    static string MatchProcess(Identity identity, string alive)
    {
        if (alive != "true") return "absent or creation time mismatch";
        try
        {
            using var process = Process.GetProcessById(int.Parse(identity.Pid));
            if (process.StartTime.ToUniversalTime().Ticks != long.Parse(identity.Ticks)) return "creation time mismatch";
            return string.Equals(process.MainModule?.FileName, identity.Path, StringComparison.OrdinalIgnoreCase)
                ? "matched" : "executable mismatch";
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return "exited or inaccessible"; }
    }

    static async Task<int> Main(string[] args)
    {
        if (args.Length != 2 || args[0] is not ("inspect" or "session") || !Path.IsPathFullyQualified(args[1]))
        {
            Console.WriteLine("UGEVR.Frontend inspect <absolute game.exe> | session <absolute session directory>");
            return 2;
        }
        Identity? selected = null;
        string? firstError = null;
        int result;
        do
        {
            Console.WriteLine($"UGEVR   {Display(args[1])}");
            try
            {
                if (args[0] == "inspect") await Inspect(args[1]);
                else selected = await Status(args[1], selected);
                result = 0;
            }
            catch (Exception e) when (e is IOException or FormatException or JsonException or KeyNotFoundException
                or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                firstError ??= Display(e.Message);
                Console.WriteLine($"Read failed   {Display(e.Message)}");
                result = 2;
            }
            if (firstError != null) Console.WriteLine($"First refusal {firstError}");
            Console.WriteLine("R refreshes this read-only view. Enter exits.");
        } while (string.Equals(Console.ReadLine(), "r", StringComparison.OrdinalIgnoreCase));
        return result;
    }
}
