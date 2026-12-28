using System;

namespace Ugevr.Il2CppTests;

sealed unsafe class DepthMockDll : ReentrantMock
{
    public IntPtr MarshalNativeToManaged { get; }
    readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetMainCamera;
    readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetOverlayCamera;
    readonly delegate* unmanaged[Cdecl]<void> fnReplaceMainCameraNativePtr;
    readonly delegate* unmanaged[Cdecl]<uint> fnGetReplacementSetterCalls;
    readonly delegate* unmanaged[Cdecl]<uint> fnActiveGcHandles;
    readonly delegate* unmanaged[Cdecl]<uint> fnStringNewCalls;
    readonly delegate* unmanaged[Cdecl]<uint> fnPropertyToIdCalls;

    public DepthMockDll(string path) : base(path)
    {
        MarshalNativeToManaged = Export("MockMarshalNativeToManaged");
        fnGetMainCamera = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetMainCamera");
        fnGetOverlayCamera = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetOverlayCamera");
        fnReplaceMainCameraNativePtr = (delegate* unmanaged[Cdecl]<void>)Export("MockReplaceMainCameraNativePtr");
        fnGetReplacementSetterCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockGetReplacementSetterCalls");
        fnActiveGcHandles = (delegate* unmanaged[Cdecl]<uint>)Export("MockActiveGcHandles");
        fnStringNewCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockStringNewCalls");
        fnPropertyToIdCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockPropertyToIdCalls");
    }

    public IntPtr GetMainCamera() => fnGetMainCamera();
    public IntPtr GetOverlayCamera() => fnGetOverlayCamera();
    public void ReplaceMainCameraNativePtr() => fnReplaceMainCameraNativePtr();
    public uint GetReplacementSetterCalls() => fnGetReplacementSetterCalls();
    public uint ActiveGcHandles() => fnActiveGcHandles();
    public uint StringNewCalls() => fnStringNewCalls();
    public uint PropertyToIdCalls() => fnPropertyToIdCalls();
}
