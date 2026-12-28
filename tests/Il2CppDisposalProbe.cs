using System;
using System.Threading;

namespace Ugevr.Il2CppTests;

// Pause a real diagnostics call after managed admission. Dispose from inside
// the native callback, release the reader, then join outside the callback.
sealed class Il2CppDisposalProbe<TStatus, TDiagnostics>
{
    internal delegate TStatus Read(out TDiagnostics diagnostics);
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    readonly ManualResetEventSlim admitted = new(false);
    readonly ManualResetEventSlim resume = new(false);
    Thread reader;
    Exception failure;
    bool timedOut;
    internal TStatus Status;
    internal TDiagnostics Output;

    internal void Run(IDisposable client, ref Action hook, Read read)
    {
        int armed = 1;
        hook = () =>
        {
            if (Interlocked.Exchange(ref armed, 0) == 0) return;
            admitted.Set();
            if (!resume.Wait(Timeout)) throw new TimeoutException("Dispose did not release the admitted reader.");
        };
        reader = new Thread(() =>
        {
            try { Status = read(out Output); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        reader.Start();
        timedOut = !admitted.Wait(Timeout);
        try { client.Dispose(); }
        finally { resume.Set(); }
    }

    internal void Join(string label)
    {
        if (reader == null || !reader.Join(Timeout))
            throw new TimeoutException($"{label}: concurrent ReadDiagnostics did not finish.");
        admitted.Dispose();
        resume.Dispose();
        if (failure != null) throw new InvalidOperationException($"{label}: concurrent ReadDiagnostics threw.", failure);
        if (timedOut) throw new TimeoutException($"{label}: concurrent ReadDiagnostics was not admitted.");
    }
}
