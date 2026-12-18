using System.Diagnostics;
using Ugevr;

internal static class CallbackFixture
{
    // Use one real managed owner thread, including across waits for the observer.
    internal static int Produce(string directory, string run)
    {
        var gate = new EngineCallbacks();
        var producer = new InjectorSession(run, directory, Environment.ProcessId) { Callbacks = gate };
        producer.UseBackgroundFiles();
        var timer = Stopwatch.StartNew();
        bool Report(string next)
        {
            producer.Publish(DateTime.UtcNow, "controlled", gate.Ready, true, false, 0, true);
            if (!producer.Files.Flush(2000)) return false;
            while (!File.Exists(Path.Combine(directory, next)))
            {
                if (timer.Elapsed.TotalSeconds >= 20) return false;
                Thread.Sleep(30);
            }
            return true;
        }

        if (!gate.StartInjector() || new EngineCallbacks().StartInjector() ||
            !gate.Update() || !gate.EndFrame(1) || !gate.Update() ||
            !gate.EndFrame(1) || !Report("suspend")) return 1;
        if (!gate.Suspend() || !Report("resume")) return 2;
        if (!gate.Resume() || gate.EndFrame(1) || !gate.Update() || !Report("continue")) return 3;
        if (!gate.Update() || !gate.EndFrame(2) || !Report("teardown")) return 4;
        return gate.Stop() && Report("exit") ? 0 : 5;
    }

    internal static async Task Check(string directory, Func<string[],Task<(int Code,string Output)>> cli,
        Action<bool,string> require, Func<string,string,string,bool> field)
    {
        async Task Observe(string signal, string state, string epoch, string updates, string frames, bool ready)
        {
            if (signal != null) File.WriteAllText(Path.Combine(directory, signal), "");
            var timer = Stopwatch.StartNew();
            string output;
            do
            {
                var result = await cli(["status", "--session-dir", directory]);
                output = result.Output;
                if (result.Code == 0 && field(output, "engine_callback_state", state) &&
                    field(output, "engine_callback_epoch", epoch) && field(output, "engine_update_count", updates) &&
                    field(output, "state", ready ? "active" : "waiting_for_injector")) break;
                if (timer.Elapsed.TotalSeconds > 3) throw new TimeoutException("Missing " + signal + " status: " + output);
                await Task.Delay(50);
            } while (true);
            require(field(output, "engine_ready", ready ? "true" : "false") &&
                field(output, "runtime_ready", state == "running" ? "true" : "false") &&
                field(output, "engine_end_frame_count", frames) && field(output, "process_alive", "true"),
                "live process after " + (signal ?? "startup") + " reports " + state + " epoch " + epoch);
        }
        await Observe(null, "running", "1", "2", "2", true);
        await Observe("suspend", "suspended", "1", "2", "2", false);
        await Observe("resume", "running", "2", "1", "0", false);
        await Observe("continue", "running", "2", "2", "1", true);
        await Observe("teardown", "stopped", "2", "2", "1", false);
        File.WriteAllText(Path.Combine(directory, "exit"), "");
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed.TotalSeconds < 4)
        {
            var final = await cli(["status", "--session-dir", directory]);
            if (field(final.Output, "cleanup_complete", "true"))
            {
                require(field(final.Output, "exit_code", "0") && field(final.Output, "process_alive", "false"),
                    "disposable producer exits cleanly after teardown");
                return;
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Callback fixture cleanup");
    }
}
