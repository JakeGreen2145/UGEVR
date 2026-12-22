using System;
using System.Runtime.InteropServices;

internal static class FixtureBackend
{
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandleW(string name);

    internal static bool Matches(bool il2cpp, bool gameAssemblyLoaded, bool monoLoaded)
    {
        return gameAssemblyLoaded == il2cpp && monoLoaded != il2cpp;
    }

    internal static void Verify(bool il2cpp)
    {
        // IL2CPP's compatibility mscorlib can also declare Mono.Runtime.
        bool gameAssembly = GetModuleHandleW("GameAssembly.dll") != IntPtr.Zero;
        bool mono = GetModuleHandleW("mono-2.0-bdwgc.dll") != IntPtr.Zero;
        if (!Matches(il2cpp, gameAssembly, mono))
            throw new InvalidOperationException("Scripting backend mismatch: expected=" + (il2cpp ? "IL2CPP" : "Mono") +
                " GameAssemblyLoaded=" + gameAssembly + " MonoRuntimeLoaded=" + mono);
    }
}
