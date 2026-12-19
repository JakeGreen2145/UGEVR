using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using State = Ugevr.ChartWire.State;
using Verb = Ugevr.ChartWire.Verb;

namespace Ugevr;

// Only LateUpdate commits commands. An attach client must retain its connection
// through detach. A lost lease requests the same cooperative render drain.
internal sealed class Receiver : IDisposable
{
    readonly string name;
    readonly Action<string> log;
    readonly Stopwatch clock = Stopwatch.StartNew();
    NamedPipeServerStream listener, lease;
    Task connection, disconnected;
    int frames;
    bool lost, expired;
    internal State Status { get; private set; } = State.Invited;
    internal bool Drain
    {
        get
        {
            // Poll can spend time on a second connection, including a stalled
            // or refused request. Recheck the lease immediately before Tick.
            CheckDeadline();
            return Status == State.Draining;
        }
    }

    internal Receiver(Guid run, Action<string> report)
    {
        using var process = Process.GetCurrentProcess();
        name = ChartWire.Name(run, process.Id, process.StartTime.ToUniversalTime().Ticks);
        log = report;
        Listen();
        log("invited");
    }

    void Listen()
    {
        listener = new NamedPipeServerStream(name, PipeDirection.InOut, 2, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 512, 512);
        connection = listener.WaitForConnectionAsync();
    }

    State Preview(Verb command) => command switch
    {
        Verb.Status => Status,
        Verb.Attach when Status == State.Invited => State.Starting,
        Verb.Detach when Status == State.Attached => State.Draining,
        _ => State.Refused
    };

    void Transition(State state)
    {
        Status = state;
        log(state.ToString());
    }

    internal void Poll()
    {
        ++frames;
        CheckDeadline();
        if (!connection.IsCompleted) return;
        var pipe = listener;
        try
        {
            connection.GetAwaiter().GetResult();
            using var timeout = new CancellationTokenSource(1000);
            var command = ChartWire.Receive(pipe, Preview, timeout.Token).GetAwaiter().GetResult();
            CheckDeadline();
            if (command == Verb.Attach && Status == State.Invited)
            {
                lease = pipe;
                disconnected = pipe.ReadAsync(new byte[1], 0, 1);
                clock.Restart();
                Transition(State.Starting);
            }
            else if (command == Verb.Detach && Status == State.Attached)
                Transition(State.Draining);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            log("request_refused");
        }
        finally
        {
            if (pipe != lease) pipe.Dispose();
            Listen();
        }
    }

    void CheckDeadline()
    {
        if (Status == State.Invited && (frames >= 160 || clock.ElapsedMilliseconds >= 30000))
        {
            Transition(State.Expired);
            clock.Restart();
        }
        if (Status is State.Starting or State.Attached)
        {
            lost = disconnected.IsCompleted;
            expired = clock.ElapsedMilliseconds >= 20000 || frames >= 300;
            if (lost || expired)
            {
                log(lost ? "client_lost" : "lease_timeout");
                Transition(State.Draining);
            }
        }
    }

    internal void Submitted()
    {
        if (Status == State.Starting) Transition(State.Attached);
    }

    internal void Finished(bool clean)
    {
        Transition(!clean ? State.Unavailable : lost ? State.ClientLost : expired ? State.LeaseExpired : State.Detached);
        lease?.Dispose();
        lease = null;
        clock.Restart();
    }

    internal bool Done => (Status is State.Unavailable or State.Detached or State.ClientLost or State.Expired or State.LeaseExpired)
        && clock.ElapsedMilliseconds >= 5000;

    public void Dispose()
    {
        listener?.Dispose();
        lease?.Dispose();
    }
}
