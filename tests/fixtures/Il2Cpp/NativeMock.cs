using System;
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

    public void Dispose()
    {
        if (Handle == IntPtr.Zero) return;
        NativeLibrary.Free(Handle);
        Handle = IntPtr.Zero;
    }
}
