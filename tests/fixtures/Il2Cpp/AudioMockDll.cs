using System;

namespace Ugevr.Il2CppTests;

sealed unsafe class AudioMockDll : ReentrantMock
{
    public IntPtr MarshalNativeToManaged { get; }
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
        fnGetActiveListener = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetActiveListener");
        fnReplaceActiveTransformNativePtr = (delegate* unmanaged[Cdecl]<void>)Export("MockReplaceActiveTransformNativePtr");
        fnGetReplacementSetterCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockGetReplacementSetterCalls");
        fnGetDisabledSetterCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockGetDisabledSetterCalls");
        fnGetActiveSetterCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockGetActiveSetterCalls");
        fnActiveGcHandles = (delegate* unmanaged[Cdecl]<uint>)Export("MockActiveGcHandles");
        fnFindObjectsCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockFindObjectsCalls");
    }

    public IntPtr GetActiveListener() => fnGetActiveListener();
    public void ReplaceActiveTransformNativePtr() => fnReplaceActiveTransformNativePtr();
    public uint GetReplacementSetterCalls() => fnGetReplacementSetterCalls();
    public uint GetDisabledSetterCalls() => fnGetDisabledSetterCalls();
    public uint GetActiveSetterCalls() => fnGetActiveSetterCalls();
    public uint ActiveGcHandles() => fnActiveGcHandles();
    public uint FindObjectsCalls() => fnFindObjectsCalls();
}
