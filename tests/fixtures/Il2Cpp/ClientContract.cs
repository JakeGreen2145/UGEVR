using System;
using System.Threading;

namespace Ugevr.Il2CppTests;

static class ClientContract
{
    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("ASSERT FAILED: " + message);
    }

    // Keep the generated structure and status types at each call site. In
    // particular, a short structure has a different size in each module.
    internal delegate TStatus Initialize<TParams, TStatus>(ref TParams value);

    internal static unsafe void CheckHeaders<TParams, TStatus>(
        string label, uint loaded, uint expected, uint shortSize,
        Initialize<TParams, TStatus> initialize, Func<uint, uint, TParams> header,
        TStatus versionMismatch, TStatus sizeMismatch)
        where TParams : unmanaged where TStatus : struct, Enum
    {
        Require(loaded == expected, $"{label}: ABI version {loaded}, expected {expected}");
        TParams badVersion = header((uint)sizeof(TParams), 99u);
        Require(initialize(ref badVersion).Equals(versionMismatch), $"{label}: expected {versionMismatch}");
        TParams badSize = header(shortSize, expected);
        Require(initialize(ref badSize).Equals(sizeMismatch), $"{label}: expected {sizeMismatch}");
    }

    // Mutators, reads requiring Unity and shutdown are owner-only. Diagnostics
    // must still succeed on the same worker after all those refusals.
    internal static void CheckWorker<TStatus>(string label, TStatus wrongThread,
        Func<bool> diagnostics, params Func<TStatus>[] operations) where TStatus : struct, Enum
    {
        Exception failure = null;
        var worker = new Thread(() =>
        {
            try
            {
                for (int i = 0; i < operations.Length; ++i)
                {
                    var status = operations[i]();
                    Require(status.Equals(wrongThread),
                        $"{label}: worker operation {i + 1} returned {status}, expected {wrongThread}");
                }
                Require(diagnostics(), $"{label}: concurrent ReadDiagnostics mismatch");
            }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        worker.Start();
        if (!worker.Join(TimeSpan.FromSeconds(5)))
            throw new TimeoutException($"{label}: worker did not finish");
        if (failure != null) throw new InvalidOperationException($"{label}: worker contract failed", failure);
    }

    internal static int RunBoth(string[] args, string name, Action<string, string, bool> client,
        Action<string, string, bool> session = null, Action checkLayout = null)
    {
        if (args.Length < 3 || (session != null && args.Length != 3))
        {
            Console.Error.WriteLine($"Usage: {name} <runtimeDll> <mock2021Dll> <mock6000Dll>");
            return 2;
        }

        try
        {
            checkLayout?.Invoke();
            client(args[0], args[1], false);
            client(args[0], args[2], true);
            session?.Invoke(args[0], args[1], false);
            session?.Invoke(args[0], args[2], true);
            Console.WriteLine($"{name} client{(session == null ? "" : " and session adapter")} P/Invoke passed (Direct 2018-2023 + Unity 6000 _Injected, 1000-frame 0 B alloc)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
