using System;

namespace Ugevr.Il2CppTests;

sealed unsafe class TimeMockDll : NativeMock
{
    readonly delegate* unmanaged[Cdecl]<uint, void> fnResetState;
    readonly delegate* unmanaged[Cdecl]<uint, void> fnSetFlags;
    readonly delegate* unmanaged[Cdecl]<IntPtr, void> fnSetReentrancyHook;
    readonly delegate* unmanaged[Cdecl]<float> fnGetFixedDeltaTimeDirect;
    readonly delegate* unmanaged[Cdecl]<uint> fnGetSetterCalls;

    public TimeMockDll(string path) : base(path)
    {
        fnResetState = (delegate* unmanaged[Cdecl]<uint, void>)Export("MockResetState");
        fnSetFlags = (delegate* unmanaged[Cdecl]<uint, void>)Export("MockSetFlags");
        fnSetReentrancyHook = (delegate* unmanaged[Cdecl]<IntPtr, void>)Export("MockSetReentrancyHook");
        fnGetFixedDeltaTimeDirect = (delegate* unmanaged[Cdecl]<float>)Export("MockGetFixedDeltaTimeDirect");
        fnGetSetterCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockGetSetterCalls");
    }

    public void ResetState(uint flags) => fnResetState(flags);
    public void SetFlags(uint flags) => fnSetFlags(flags);
    public void SetReentrancyHook(IntPtr hook) => fnSetReentrancyHook(hook);
    public float GetFixedDeltaTimeDirect() => fnGetFixedDeltaTimeDirect();
    public uint GetSetterCalls() => fnGetSetterCalls();
}
