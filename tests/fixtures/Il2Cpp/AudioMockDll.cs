using System;

namespace Ugevr.Il2CppTests;

sealed unsafe class AudioMockDll : NativeMock
{
    public IntPtr MarshalNativeToManaged { get; }
    readonly delegate* unmanaged[Cdecl]<uint, void> fnResetState;
    readonly delegate* unmanaged[Cdecl]<uint, void> fnSetFlags;
    readonly delegate* unmanaged[Cdecl]<IntPtr, void> fnSetReentrancyHook;
    readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetActiveListener;
    readonly delegate* unmanaged[Cdecl]<void> fnReplaceActiveTransformNativePtr;
    readonly delegate* unmanaged[Cdecl]<uint> fnGetReplacementSetterCalls;
    readonly delegate* unmanaged[Cdecl]<uint> fnGetDisabledSetterCalls;
    readonly delegate* unmanaged[Cdecl]<uint> fnGetActiveSetterCalls;
    readonly delegate* unmanaged[Cdecl]<uint> fnActiveGcHandles;
    readonly delegate* unmanaged[Cdecl]<uint> fnFindObjectsCalls;

    public AudioMockDll(string path) : base(path)
    {
        MarshalNativeToManaged = Export("MockMarshalNativeToManaged");
        fnResetState = (delegate* unmanaged[Cdecl]<uint, void>)Export("MockResetState");
        fnSetFlags = (delegate* unmanaged[Cdecl]<uint, void>)Export("MockSetFlags");
        fnSetReentrancyHook = (delegate* unmanaged[Cdecl]<IntPtr, void>)Export("MockSetReentrancyHook");
        fnGetActiveListener = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetActiveListener");
        fnReplaceActiveTransformNativePtr = (delegate* unmanaged[Cdecl]<void>)Export("MockReplaceActiveTransformNativePtr");
        fnGetReplacementSetterCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockGetReplacementSetterCalls");
        fnGetDisabledSetterCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockGetDisabledSetterCalls");
        fnGetActiveSetterCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockGetActiveSetterCalls");
        fnActiveGcHandles = (delegate* unmanaged[Cdecl]<uint>)Export("MockActiveGcHandles");
        fnFindObjectsCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockFindObjectsCalls");
    }

    public void ResetState(uint flags) => fnResetState(flags);
    public void SetFlags(uint flags) => fnSetFlags(flags);
    public void SetReentrancyHook(IntPtr hook) => fnSetReentrancyHook(hook);
    public IntPtr GetActiveListener() => fnGetActiveListener();
    public void ReplaceActiveTransformNativePtr() => fnReplaceActiveTransformNativePtr();
    public uint GetReplacementSetterCalls() => fnGetReplacementSetterCalls();
    public uint GetDisabledSetterCalls() => fnGetDisabledSetterCalls();
    public uint GetActiveSetterCalls() => fnGetActiveSetterCalls();
    public uint ActiveGcHandles() => fnActiveGcHandles();
    public uint FindObjectsCalls() => fnFindObjectsCalls();
}
