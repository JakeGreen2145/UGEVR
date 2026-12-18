using System.Diagnostics;
using System.Globalization;

namespace UGEVR.Controller;

internal static partial class Program
{
    // Retry is a new explicit launch. The prior receipt supplies identity only,
    // never executable arguments, replacement permissions or activation choices.
    private static string? CheckRetry(Options options, Dictionary<string,string> launch)
    {
        var previous = Path.GetFullPath(options.Required("retry-session-dir"));
        var old = ReadSession(previous);
        CheckRun(old, options.Required("retry-run-id"));
        if (old["owned_process"] != "true" || old["state"] is not ("stopped" or "failed") ||
            old["cleanup_complete"] != "true" ||
            !(old.GetValueOrDefault("deployment_restored") == "true" ||
              old.GetValueOrDefault("prepared_mode") == "true" && old.GetValueOrDefault("deployment_restored") == "not_applicable") ||
            !(ProcessIdentity(old) is "exited" or "creation_time_mismatch" ||
              old["process_id"] == "0" && old["process_start_utc_ticks"] == "0"))
            throw new InvalidOperationException("Retry requires an exited owned session with confirmed cleanup and restoration.");
        if (!string.Equals(old["executable"], launch["executable"], StringComparison.OrdinalIgnoreCase) ||
            old.GetValueOrDefault("executable_sha256") != launch["executable_sha256"] ||
            old.GetValueOrDefault("profile_game_id") != launch.GetValueOrDefault("profile_game_id"))
            throw new InvalidOperationException("Retry requires the same executable, build and profile game identity.");
        launch["retry_of_run_id"] = old["run_id"];
        launch["previous_process_id"] = old["process_id"];
        launch["previous_process_start_utc_ticks"] = old["process_start_utc_ticks"];
        launch["previous_failure_kind"] = old.GetValueOrDefault("failure_kind", "");
        return AdapterPin(old);
    }

    private static bool ValidFingerprint(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);

    private static string? AdapterPin(Dictionary<string,string> receipt)
    {
        if (!receipt.ContainsKey("adapter_route") && !receipt.ContainsKey("adapter_inputs_sha256")) return null;
        if (receipt.GetValueOrDefault("adapter_route") != "mono_candidate" ||
            !receipt.TryGetValue("adapter_inputs_sha256", out var hash) || !ValidFingerprint(hash))
            throw new FormatException("Invalid session adapter identity.");
        return hash;
    }

    // Observe a controller-owned startup. Never launch, attach, enable or stop a process.
    private static async Task<int> WaitSession(Options options)
    {
        options.Allow("session-dir", "exe", "expected-run-id", "expected-adapter-sha256", "process-id", "process-start-utc-ticks",
                      "wait-for-render", "timeout-seconds", "cancel-after-seconds");
        if (!Path.IsPathFullyQualified(options.Required("session-dir")) ||
            !Path.IsPathFullyQualified(options.Required("exe")))
            throw new ArgumentException("Select an absolute session directory and player executable.");
        var directory = DirectoryPath(options);
        var executable = Path.GetFullPath(options.Required("exe"));
        var timeout = Timeout(options);
        var waitForRender = options.Boolean("wait-for-render", false);
        string? expected = options.Has("expected-adapter-sha256") ? options.Required("expected-adapter-sha256") : null;
        if (expected != null && !ValidFingerprint(expected)) throw new ArgumentException("Expected a SHA-256 adapter fingerprint.");
        bool observedReceipt = false;
        string? run = options.Has("expected-run-id") ? options.Required("expected-run-id") : null;
        static bool ValidRun(string value) => Guid.TryParseExact(value, "D", out var id)
            && id != Guid.Empty && id.ToString("D") == value;
        if (run != null && !ValidRun(run)) throw new ArgumentException("Expected a canonical nonempty run ID.");

        static bool ValidProcess(string pid, string ticks) =>
            int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p > 0 && Number(p) == pid &&
            long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var t) &&
            t > 0 && t <= DateTime.MaxValue.Ticks && Number(t) == ticks;
        string? wantedPid = null, wantedTicks = null;
        if (options.Has("process-id") || options.Has("process-start-utc-ticks"))
        {
            wantedPid = options.Required("process-id");
            wantedTicks = options.Required("process-start-utc-ticks");
            if (!ValidProcess(wantedPid, wantedTicks))
                throw new ArgumentException("Select a positive PID and matching UTC process start ticks.");
        }

        static int Refuse(string reason, int code = 3)
        {
            FlatYaml.Print(new() { ["schema_version"] = "1", ["operation_result"] = code == 4 ? "selection_timeout" : "selection_refused",
                                   ["reason"] = reason });
            return code;
        }

        var reason = "waiting_for_session";
        var elapsed = Stopwatch.StartNew();
        bool observedProcess = false;
        while (elapsed.Elapsed < timeout)
        {
            Cancellation.Token.ThrowIfCancellationRequested();
            Dictionary<string,string>? view = null;
            try { view = View(directory); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (view != null)
            {
                run ??= view["run_id"];
                if (!ValidRun(run) || view["run_id"] != run) return Refuse("run_mismatch");
                if (!string.Equals(view["executable"], executable, StringComparison.OrdinalIgnoreCase))
                    return Refuse("executable_mismatch");
                var pin = AdapterPin(view);
                if ((observedReceipt || expected != null) && !string.Equals(expected, pin, StringComparison.OrdinalIgnoreCase))
                    return Refuse("adapter_mismatch");
                expected = pin;
                observedReceipt = true;
                if (view["owned_process"] != "true" && !(view.ContainsKey("provider_executable") &&
                    view["state"] == "preparing" && view["process_id"] == "0" && view["process_start_utc_ticks"] == "0"))
                    return Refuse("unowned_process");
                if (view["state"] is "failed" or "stopping" or "stopped") return Refuse("session_" + view["state"]);
                if (view["cleanup_complete"] != "false") return Refuse("invalid_session_state");
                if (File.Exists(Path.Combine(directory, "stop-request.yaml"))) return Refuse("stop_requested");
                if (view["state"] == "preparing" && view["process_id"] == "0" && view["process_start_utc_ticks"] == "0")
                {
                    if (observedProcess) return Refuse("process_changed");
                    reason = "waiting_for_process";
                }
                else
                {
                    if (view["state"] is not ("waiting_for_injector" or "active")) return Refuse("invalid_session_state");
                    wantedPid ??= view["process_id"];
                    wantedTicks ??= view["process_start_utc_ticks"];
                    if (!ValidProcess(wantedPid, wantedTicks) || wantedPid != view["process_id"] ||
                        wantedTicks != view["process_start_utc_ticks"]) return Refuse("process_mismatch");
                    observedProcess = true;
                    if (view["process_identity"] != "matched") return Refuse(view["process_identity"]);
                    if (view["injector_status"] is "invalid" or "identity_mismatch") return Refuse("injector_" + view["injector_status"]);
                    reason = view["injector_status"] != "fresh" ? "injector_" + view["injector_status"]
                        : view["engine_ready"] != "true" ? "waiting_for_engine"
                        : view["runtime_ready"] != "true" ? "waiting_for_runtime"
                        : !LaunchReady(view) ? "waiting_for_supervisor" : "waiting_for_render";
                    if (view["injector_status"] == "fresh" && LaunchReady(view) && (!waitForRender ||
                        view["rendering_active"] == "true" && ulong.Parse(view["submitted_pairs"], CultureInfo.InvariantCulture) > 0))
                    {
                        // The supervisor can replace the receipt while the heartbeat is being read.
                        var current = ReadSession(directory);
                        if (current["run_id"] != run || current["process_id"] != wantedPid ||
                            current["process_start_utc_ticks"] != wantedTicks || current["executable"] != view["executable"] ||
                            current["owned_process"] != "true" || ProcessIdentity(current) != "matched")
                            return Refuse("session_changed");
                        if (current["state"] == "active" && current["cleanup_complete"] == "false" &&
                            !File.Exists(Path.Combine(directory, "stop-request.yaml")))
                        {
                            Cancellation.Token.ThrowIfCancellationRequested();
                            if (elapsed.Elapsed >= timeout) return Refuse("selection_deadline", 4);
                            view["operation_result"] = "session_selected";
                            FlatYaml.Print(view);
                            return 0;
                        }
                    }
                }
            }
            var remaining = timeout - elapsed.Elapsed;
            if (remaining > TimeSpan.Zero)
                await Task.Delay(remaining < TimeSpan.FromMilliseconds(100) ? remaining : TimeSpan.FromMilliseconds(100), Cancellation.Token);
        }
        return Refuse(reason, 4);
    }
}
