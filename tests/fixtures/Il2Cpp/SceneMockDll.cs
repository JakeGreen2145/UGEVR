using System;

namespace Ugevr.Il2CppTests;

sealed unsafe class SceneMockDll : NativeMock
{
    readonly delegate* unmanaged[Cdecl]<uint, void> fnResetState;
    readonly delegate* unmanaged[Cdecl]<uint, void> fnSetFlags;
    readonly delegate* unmanaged[Cdecl]<IntPtr, void> fnSetReentrancyHook;
    readonly delegate* unmanaged[Cdecl]<int, char*, char*, int, void> fnLoadSingleScene;
    readonly delegate* unmanaged[Cdecl]<int, int, char*, char*, int, void> fnSetAdditiveScene;
    readonly delegate* unmanaged[Cdecl]<int, void> fnSetSceneCount;
    readonly delegate* unmanaged[Cdecl]<uint> fnNameQueryCalls;

    public SceneMockDll(string path) : base(path)
    {
        fnResetState = (delegate* unmanaged[Cdecl]<uint, void>)Export("MockResetState");
        fnSetFlags = (delegate* unmanaged[Cdecl]<uint, void>)Export("MockSetFlags");
        fnSetReentrancyHook = (delegate* unmanaged[Cdecl]<IntPtr, void>)Export("MockSetReentrancyHook");
        fnLoadSingleScene = (delegate* unmanaged[Cdecl]<int, char*, char*, int, void>)Export("MockLoadSingleScene");
        fnSetAdditiveScene = (delegate* unmanaged[Cdecl]<int, int, char*, char*, int, void>)Export("MockSetAdditiveScene");
        fnSetSceneCount = (delegate* unmanaged[Cdecl]<int, void>)Export("MockSetSceneCount");
        fnNameQueryCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockNameQueryCalls");
    }

    public void ResetState(uint flags) => fnResetState(flags);
    public void SetFlags(uint flags) => fnSetFlags(flags);
    public void SetReentrancyHook(IntPtr hook) => fnSetReentrancyHook(hook);
    public void SetSceneCount(int count) => fnSetSceneCount(count);
    public uint NameQueryCalls() => fnNameQueryCalls();

    public void LoadSingleScene(int handle, string name, string path, int roots)
    {
        fixed (char* pName = name)
        fixed (char* pPath = path)
        {
            fnLoadSingleScene(handle, pName, pPath, roots);
        }
    }

    public void SetAdditiveScene(int slot, int handle, string name, string path, int roots)
    {
        fixed (char* pName = name)
        fixed (char* pPath = path)
        {
            fnSetAdditiveScene(slot, handle, pName, pPath, roots);
        }
    }
}
