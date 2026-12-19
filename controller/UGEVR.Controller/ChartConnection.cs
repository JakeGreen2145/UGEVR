using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Ugevr;
using State = Ugevr.ChartWire.State;
using Verb = Ugevr.ChartWire.Verb;

namespace UGEVR.Controller;

internal static partial class Program
{
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    internal static void CheckServer(NamedPipeClientStream pipe, int expected)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var actual) || actual != expected)
            throw new IOException("The receiver is in a different or unverifiable process.");
    }

    // An invited snapshot selects one desktop. It is never proof that the
    // process is still alive or that its receiver will accept a command.
    private static void SelectInvitation(string file, Dictionary<string,string> session)
    {
        string path = ChartFiles.Absolute(file);
        ChartFiles.CheckPath(path);
        var receipt = FlatYaml.Read(path);
        if (receipt.GetValueOrDefault("state") != "invited" ||
            receipt.GetValueOrDefault("receiver_confirmed") != "true" ||
            receipt.GetValueOrDefault("process_identity") != "matched" ||
            receipt.GetValueOrDefault("cleanup_complete") != "false")
            throw new InvalidOperationException("Select a confirmed invitation from wait-invitation.");
        string[] identity = ["chart_sha256", "receiver_sha256", "executable", "run_id",
                             "process_id", "process_start_utc_ticks", "mode", "owned_process"];
        if (receipt.Count != identity.Length + 4)
            throw new InvalidOperationException("Incomplete or unexpected invitation fields.");
        foreach (string key in identity)
            if (!receipt.TryGetValue(key, out var value) || value != session.GetValueOrDefault(key))
                throw new InvalidOperationException("Stale invitation. Select the exact running desktop.");
    }

    // The process can exit or its receipt can change before the first loader
    // callback, even after a pipe connects. Keep just one read-only exchange.
    private static async Task<State> WaitForReceiver(Task<State> response, Action verify,
        CancellationTokenSource deadline)
    {
        while (!response.IsCompleted && !deadline.IsCancellationRequested)
        {
            var interval = Task.Delay(150, deadline.Token);
            if (await Task.WhenAny(response, interval) == response || deadline.IsCancellationRequested) break;
            try { verify(); }
            catch
            {
                // Send owns the pipe. Wait for its finally before reporting
                // the identity failure, even if the server never responds.
                deadline.Cancel();
                try { await response; }
                catch (Exception e) when (e is OperationCanceledException or IOException or TimeoutException) { }
                throw;
            }
        }
        var observed = await response;
        verify();
        deadline.Token.ThrowIfCancellationRequested();
        return observed;
    }

    private static bool InvitationClosed(Dictionary<string,string> receipt) =>
        receipt.GetValueOrDefault("state") is not ("prepared" or "running") ||
        receipt.GetValueOrDefault("cleanup_complete") != "false" || receipt.ContainsKey("exit_code");

    private static async Task<int> ChartConnection(string operation, Options options, string root,
        Dictionary<string,string> session, Func<Dictionary<string,string>> read)
    {
        bool waiting = operation == "wait-invitation";
        bool status = waiting || operation == "status";
        bool restart = operation == "restart-attach";
        bool attach = restart || operation == "attach";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Cancellation.Token);
        var token = deadline.Token;
        if (waiting)
        {
            options.Allow("session-dir", "expected-run-id", "timeout-seconds");
            deadline.CancelAfter(TimeSpan.FromSeconds(options.Integer("timeout-seconds", 20, 1, 30)));
            var expected = options.Required("expected-run-id");
            var exe = session["executable"];
            while (true)
            {
                if (session["run_id"] != expected || session["executable"] != exe ||
                    session.GetValueOrDefault("receiver_sha256") != ChartFiles.Receiver)
                    throw new IOException("Stale or replaced desktop invitation.");
                if (InvitationClosed(session))
                    throw new IOException("Desktop invitation window closed. Check status and prepare a fresh session.");
                if (session["state"] == "running") break;
                if (session["process_id"] != "0" || session["process_start_utc_ticks"] != "0")
                    throw new IOException("Inconsistent prepared desktop identity.");
                try { await Task.Delay(50, token); }
                catch (OperationCanceledException error)
                {
                    throw new IOException("Desktop invitation timeout or cancellation before startup.", error);
                }
                session = read();
            }
        }
        else if (!restart && options.Has("invitation"))
        {
            options.Allow("session-dir", "invitation");
            SelectInvitation(options.Required("invitation"), session);
        }
        else if (status && !options.Has("expected-run-id") && !options.Has("process-id") &&
                 !options.Has("process-start-utc-ticks")) options.Allow("session-dir");
        else
        {
            if (restart)
                options.Allow("session-dir", "expected-run-id", "process-id", "process-start-utc-ticks",
                    "previous-session-dir", "previous-receipt-sha256");
            else options.Allow("session-dir", "expected-run-id", "process-id", "process-start-utc-ticks");
            if (!Guid.TryParse(options.Required("expected-run-id"), out var expected) ||
                expected.ToString("N") != session["run_id"] ||
                options.Required("process-id") != session["process_id"] ||
                options.Required("process-start-utc-ticks") != session["process_start_utc_ticks"])
                throw new InvalidOperationException("Stale invitation. Select the exact run, PID and creation time from status.");
        }
        if (session["state"] != "running" || session.GetValueOrDefault("mode") != "desktop" ||
            session.GetValueOrDefault("owned_process") != "false" ||
            session.GetValueOrDefault("receiver_sha256") != ChartFiles.Receiver ||
            Guid.Parse(session["run_id"]) == Guid.Empty)
            throw new InvalidOperationException("A live, opted-in desktop receiver is required.");

        void Verify()
        {
            var now = read();
            foreach (string key in new[] { "run_id", "process_id", "process_start_utc_ticks", "mode",
                                           "receiver_sha256", "owned_process", "executable" })
                if (session[key] != now.GetValueOrDefault(key)) throw new IOException("Desktop session replaced.");
            if (now.GetValueOrDefault("state") != "running" || (waiting && InvitationClosed(now)))
                throw new IOException(waiting
                    ? "Desktop invitation window closed before receiver confirmation. Check status and prepare a fresh session."
                    : "Desktop session replaced.");
            string identity = ProcessIdentity(session);
            if (identity != "matched") throw new IOException("Desktop process identity: " + identity);
        }
        Verify();
        var previous = restart ? PreviousDesktop(options, session) : null;
        int invitedCallbacks = 0, attachedCallbacks = 0;
        int pid = int.Parse(session["process_id"]);
        string name = ChartWire.Name(Guid.Parse(session["run_id"]), pid, long.Parse(session["process_start_utc_ticks"]));
        ChartFiles.VerifyReceiver(root);
        if (!waiting) deadline.CancelAfter(TimeSpan.FromSeconds(status ? 4 : attach ? 35 : 10));
        NamedPipeClientStream? lease = null;

        async Task<State> Send(Verb verb)
        {
            Verify();
            var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, System.Security.Principal.TokenImpersonationLevel.Identification);
            try
            {
                // The PID can be published before the loader creates the pipe.
                // Keep one deadline across both phases and send only one status.
                await pipe.ConnectAsync(waiting ? System.Threading.Timeout.Infinite : 2500, token);
                CheckServer(pipe, pid);
                State result = await ChartWire.Request(pipe, verb, Verify, token);
                Verify();
                if (result == State.Refused || !Enum.IsDefined(result))
                    throw new IOException("Receiver refused the command. Check live status and the one-use invitation.");
                if (verb == Verb.Attach && result == State.Starting) lease = pipe;
                return result;
            }
            finally { if (lease != pipe) pipe.Dispose(); }
        }

        void Print(State state)
        {
            var receipt = new Dictionary<string,string>(session)
            {
                ["state"] = state switch
                {
                    State.ClientLost => "client_lost", State.LeaseExpired => "lease_expired",
                    _ => state.ToString().ToLowerInvariant()
                },
                ["process_identity"] = "matched", ["receiver_confirmed"] = "true",
                ["cleanup_complete"] = state is State.Detached or State.ClientLost or State.LeaseExpired ? "true" : "false"
            };
            if (previous != null)
            {
                foreach (var item in previous) receipt.Add(item.Key, item.Value);
                receipt["invited_callbacks"] = Number(invitedCallbacks);
                receipt["attached_callbacks"] = Number(attachedCallbacks);
                receipt["restart_confirmed"] = state == State.Detached && attachedCallbacks >= 2 ? "true" : "false";
            }
            FlatYaml.Print(receipt);
        }
        try
        {
            if (status)
            {
                var response = Send(Verb.Status);
                var observed = waiting ? await WaitForReceiver(response, Verify, deadline) : await response;
                Print(observed);
                if (waiting) return observed == State.Invited ? 0 : 3;
                return observed is State.Unavailable or State.Expired or State.ClientLost or State.LeaseExpired ? 3 : 0;
            }
            if (restart)
            {
                // The pinned receiver handles at most one connection per
                // LateUpdate. Each Send opens a new pipe and verifies its PID,
                // challenge response and the full current creation identity.
                for (; invitedCallbacks < 2; ++invitedCallbacks)
                    if (await Send(Verb.Status) != State.Invited)
                        throw new IOException("Replacement did not retain a fresh invitation.");
            }
            // A selected desktop stop can only request the same cooperative
            // detach as the original command. Never signal or exit the player.
            var initial = await Send(operation switch
            {
                "attach" or "restart-attach" => Verb.Attach,
                "stop" or "detach" => Verb.Detach,
                _ => throw new ArgumentException("Unknown receiver command.")
            });
            if (initial != (attach ? State.Starting : State.Draining))
                throw new IOException("Unexpected command acknowledgement.");
            bool submitted = false;
            while (true)
            {
                await Task.Delay(180, token);
                var observed = await Send(Verb.Status);
                if (observed == State.Attached) ++attachedCallbacks;
                if (observed == State.Attached && attach && !submitted && (!restart || attachedCallbacks >= 2))
                {
                    submitted = true;
                    Console.Error.WriteLine(restart
                        ? "Replacement confirmed across two attached callbacks after pair 1 and tick 3. Ready to detach."
                        : "Attached after pair 1 and tick 3. Keep this client connected until detach.");
                }
                if (observed == State.Draining || (attach && observed is State.Starting or State.Attached)) continue;
                Print(observed);
                // A fast detach can finish between status samples. The receiver
                // accepts it only from Attached and confirms it only after drain.
                return observed == State.Detached && (!restart || submitted) ? 0 : 3;
            }
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException)
        {
            if (waiting)
                throw new IOException("Receiver timeout or cancellation before invitation confirmation. Check desktop status and startup opt-in. No attachment attempted.", error);
            throw new IOException("Receiver timeout or cancellation. No process control taken. Recheck live status and drain.", error);
        }
        finally { lease?.Dispose(); }
    }
}
