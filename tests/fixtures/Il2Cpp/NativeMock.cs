using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ugevr.Il2CppTests;

// Resolve once at fixture construction. Frame and allocation checks call
// cached function pointers and never perform a loader lookup.
abstract class NativeMock : IDisposable
{
    public IntPtr Handle { get; private set; }

    protected NativeMock(string path) => Handle = NativeLibrary.Load(path);

    protected IntPtr Export(string name)
    {
        if (NativeLibrary.TryGetExport(Handle, name, out IntPtr address)) return address;
        Dispose();
        throw new EntryPointNotFoundException(name);
    }

    // The adapter warms its own API paths before starting the measurement.
    // Delegate setup stays outside the allocation window.
    internal static void CheckSteadyState(string label, Action<int> frame)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i) frame(i);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        if (bytes != 0) throw new InvalidOperationException($"{label}: 1,000 frames allocated {bytes} bytes (expected 0)");
    }

    public void Dispose()
    {
        if (Handle == IntPtr.Zero) return;
        NativeLibrary.Free(Handle);
        Handle = IntPtr.Zero;
    }
}

abstract unsafe class ReentrantMock : NativeMock
{
    readonly delegate* unmanaged[Cdecl]<uint, void> reset;
    readonly delegate* unmanaged[Cdecl]<uint, void> setFlags;
    readonly delegate* unmanaged[Cdecl]<IntPtr, void> setHook;

    protected ReentrantMock(string path, string resetName = "MockResetState") : base(path)
    {
        reset = (delegate* unmanaged[Cdecl]<uint, void>)Export(resetName);
        setFlags = (delegate* unmanaged[Cdecl]<uint, void>)Export("MockSetFlags");
        setHook = (delegate* unmanaged[Cdecl]<IntPtr, void>)Export("MockSetReentrancyHook");
    }

    public void ResetState(uint flags) => reset(flags);
    public void SetFlags(uint flags) => setFlags(flags);
    public void SetReentrancyHook(IntPtr hook) => setHook(hook);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnCallback() => ReentryContract.Invoke();

    internal void CheckReentrantDispose<T>(string label, Func<bool> trigger, Action dispose,
        T busy, params Func<T>[] operations) where T : struct, Enum
    {
        SetReentrancyHook((IntPtr)(delegate* unmanaged[Cdecl]<void>)&OnCallback);
        try { ReentryContract.Check(label, trigger, dispose, busy, operations); }
        finally { SetReentrancyHook(IntPtr.Zero); }
    }
}

// The stereo fallback and the other six modules expose different native
// callback signatures. Both must reenter synchronously on the owner thread.
static class ReentryContract
{
    [ThreadStatic] static Action callback;
    internal static void Invoke() => callback?.Invoke();

    internal static void Check<T>(string label, Func<bool> trigger, Action dispose,
        T busy, params Func<T>[] operations) where T : struct, Enum
    {
        if (callback != null) throw new InvalidOperationException("Nested callback probe");
        bool invoked = false;
        Exception failure = null;
        callback = () =>
        {
            if (invoked) return;
            invoked = true;
            try
            {
                foreach (var operation in operations)
                {
                    T result = operation();
                    if (!result.Equals(busy))
                        throw new InvalidOperationException($"{operation.Method.Name} returned {result}, expected {busy}");
                }
                dispose?.Invoke();
            }
            // Never unwind a managed assertion through native code.
            catch (Exception ex) { failure = ex; }
        };

        bool completed;
        try { completed = trigger(); }
        finally { callback = null; }
        if (failure != null) throw new InvalidOperationException($"{label}: reentrant call failed", failure);
        if (!invoked || !completed)
            throw new InvalidOperationException($"{label}: native call or its reentrant callback did not complete");
    }
}
