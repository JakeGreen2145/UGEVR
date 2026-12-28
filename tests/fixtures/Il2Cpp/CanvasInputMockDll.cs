using System;

namespace Ugevr.Il2CppTests;

sealed unsafe class CanvasInputMockDll : NativeMock
{
    public IntPtr MarshalNativeToManaged { get; }
    readonly delegate* unmanaged[Cdecl]<uint, void> fnResetAll;
    readonly delegate* unmanaged[Cdecl]<uint, void> fnSetFlags;
    readonly delegate* unmanaged[Cdecl]<IntPtr, void> fnSetReentrancyHook;
    readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetOverlayHud;
    readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetOverlayWithCam;
    readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetUiCam;
    readonly delegate* unmanaged[Cdecl]<uint> fnStringAllocCalls;
    readonly delegate* unmanaged[Cdecl]<uint> fnActiveGcHandles;
    readonly delegate* unmanaged[Cdecl]<uint> fnResetAxesCalls;

    public CanvasInputMockDll(string path) : base(path)
    {
        MarshalNativeToManaged = Export("MockMarshalNativeToManaged");
        fnResetAll = (delegate* unmanaged[Cdecl]<uint, void>)Export("MockResetAll");
        fnSetFlags = (delegate* unmanaged[Cdecl]<uint, void>)Export("MockSetFlags");
        fnSetReentrancyHook = (delegate* unmanaged[Cdecl]<IntPtr, void>)Export("MockSetReentrancyHook");
        fnGetOverlayHud = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetOverlayHud");
        fnGetOverlayWithCam = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetOverlayWithOrigCam");
        fnGetUiCam = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetUiCam1");
        fnStringAllocCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockStringAllocCalls");
        fnActiveGcHandles = (delegate* unmanaged[Cdecl]<uint>)Export("MockActiveGcHandles");
        fnResetAxesCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockResetAxesCalls");
    }

    public void ResetAll(uint flags) => fnResetAll(flags);
    public void SetFlags(uint flags) => fnSetFlags(flags);
    public void SetReentrancyHook(IntPtr hook) => fnSetReentrancyHook(hook);
    public IntPtr OverlayHud() => fnGetOverlayHud();
    public IntPtr OverlayWithCam() => fnGetOverlayWithCam();
    public IntPtr UiCam() => fnGetUiCam();
    public uint StringAllocCalls() => fnStringAllocCalls();
    public uint ActiveGcHandles() => fnActiveGcHandles();
    public uint ResetAxesCalls() => fnResetAxesCalls();
}
