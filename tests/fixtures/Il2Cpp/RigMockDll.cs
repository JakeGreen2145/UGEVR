using System;

namespace Ugevr.Il2CppTests;

sealed unsafe class RigMockDll : NativeMock
{
    readonly delegate* unmanaged[Cdecl]<uint, void> fnResetState;
    readonly delegate* unmanaged[Cdecl]<uint, void> fnSetFlags;
    readonly delegate* unmanaged[Cdecl]<IntPtr, void> fnSetReentrancyHook;
    readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetRigRoot;
    readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetLeftHand;
    readonly delegate* unmanaged[Cdecl]<uint> fnActiveGcHandles;

    public RigMockDll(string path) : base(path)
    {
        fnResetState = (delegate* unmanaged[Cdecl]<uint, void>)Export("MockResetState");
        fnSetFlags = (delegate* unmanaged[Cdecl]<uint, void>)Export("MockSetFlags");
        fnSetReentrancyHook = (delegate* unmanaged[Cdecl]<IntPtr, void>)Export("MockSetReentrancyHook");
        fnGetRigRoot = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetRigRoot");
        fnGetLeftHand = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetLeftHand");
        fnActiveGcHandles = (delegate* unmanaged[Cdecl]<uint>)Export("MockActiveGcHandles");
    }

    public void ResetState(uint flags) => fnResetState(flags);
    public void SetFlags(uint flags) => fnSetFlags(flags);
    public void SetReentrancyHook(IntPtr hook) => fnSetReentrancyHook(hook);
    public IntPtr RigRoot() => fnGetRigRoot();
    public IntPtr LeftHand() => fnGetLeftHand();
    public uint ActiveGcHandles() => fnActiveGcHandles();
}
