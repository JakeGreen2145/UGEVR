using System;

namespace Ugevr.Il2CppTests;

sealed unsafe class RigMockDll : ReentrantMock
{
    readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetRigRoot;
    readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetLeftHand;
    readonly delegate* unmanaged[Cdecl]<uint> fnActiveGcHandles;

    public RigMockDll(string path) : base(path)
    {
        fnGetRigRoot = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetRigRoot");
        fnGetLeftHand = (delegate* unmanaged[Cdecl]<IntPtr>)Export("MockGetLeftHand");
        fnActiveGcHandles = (delegate* unmanaged[Cdecl]<uint>)Export("MockActiveGcHandles");
    }

    public IntPtr RigRoot() => fnGetRigRoot();
    public IntPtr LeftHand() => fnGetLeftHand();
    public uint ActiveGcHandles() => fnActiveGcHandles();
}
