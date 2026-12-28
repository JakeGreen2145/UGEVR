using System;

namespace Ugevr.Il2CppTests;

sealed unsafe class DepthMockDll : NativeMock
{
    public IntPtr MarshalNativeToManaged { get; }
    readonly delegate* unmanaged[Cdecl]<uint, void> fnResetState;
    readonly delegate* unmanaged[Cdecl]<uint, void> fnSetFlags;
    readonly delegate* unmanaged[Cdecl]<IntPtr, void> fnSetReentrancyHook;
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
        fnResetState = (delegate* unmanaged[Cdecl]<uint, void>)Export("MockResetState");
        fnSetFlags = (delegate* unmanaged[Cdecl]<uint, void>)Export("MockSetFlags");
        fnSetReentrancyHook = (delegate* unmanaged[Cdecl]<IntPtr, void>)Export("MockSetReentrancyHook");
        fnGetMainCamera = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetMainCamera");
        fnGetOverlayCamera = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetOverlayCamera");
        fnReplaceMainCameraNativePtr = (delegate* unmanaged[Cdecl]<void>)Export("MockReplaceMainCameraNativePtr");
        fnGetReplacementSetterCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockGetReplacementSetterCalls");
        fnActiveGcHandles = (delegate* unmanaged[Cdecl]<uint>)Export("MockActiveGcHandles");
        fnStringNewCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockStringNewCalls");
        fnPropertyToIdCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockPropertyToIdCalls");
    }

    public void ResetState(uint flags) => fnResetState(flags);
    public void SetFlags(uint flags) => fnSetFlags(flags);
    public void SetReentrancyHook(IntPtr hook) => fnSetReentrancyHook(hook);
    public IntPtr GetMainCamera() => fnGetMainCamera();
    public IntPtr GetOverlayCamera() => fnGetOverlayCamera();
    public void ReplaceMainCameraNativePtr() => fnReplaceMainCameraNativePtr();
    public uint GetReplacementSetterCalls() => fnGetReplacementSetterCalls();
    public uint ActiveGcHandles() => fnActiveGcHandles();
    public uint StringNewCalls() => fnStringNewCalls();
    public uint PropertyToIdCalls() => fnPropertyToIdCalls();
}
