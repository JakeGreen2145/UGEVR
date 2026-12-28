using System;

namespace Ugevr.Il2CppTests;

sealed unsafe class CanvasInputMockDll : ReentrantMock
{
    public IntPtr MarshalNativeToManaged { get; }
    readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetOverlayHud;
    readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetOverlayWithCam;
    readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetUiCam;
    readonly delegate* unmanaged[Cdecl]<uint> fnStringAllocCalls;
    readonly delegate* unmanaged[Cdecl]<uint> fnActiveGcHandles;
    readonly delegate* unmanaged[Cdecl]<uint> fnResetAxesCalls;

    public CanvasInputMockDll(string path) : base(path, "MockResetAll")
    {
        MarshalNativeToManaged = Export("MockMarshalNativeToManaged");
        fnGetOverlayHud = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetOverlayHud");
        fnGetOverlayWithCam = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetOverlayWithOrigCam");
        fnGetUiCam = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetUiCam1");
        fnStringAllocCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockStringAllocCalls");
        fnActiveGcHandles = (delegate* unmanaged[Cdecl]<uint>)Export("MockActiveGcHandles");
        fnResetAxesCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockResetAxesCalls");
    }

    public void ResetAll(uint flags) => ResetState(flags);
    public IntPtr OverlayHud() => fnGetOverlayHud();
    public IntPtr OverlayWithCam() => fnGetOverlayWithCam();
    public IntPtr UiCam() => fnGetUiCam();
    public uint StringAllocCalls() => fnStringAllocCalls();
    public uint ActiveGcHandles() => fnActiveGcHandles();
    public uint ResetAxesCalls() => fnResetAxesCalls();
}
