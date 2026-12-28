using System;

namespace Ugevr.Il2CppTests;

sealed unsafe class SceneMockDll : ReentrantMock
{
    readonly delegate* unmanaged[Cdecl]<int, char*, char*, int, void> fnLoadSingleScene;
    readonly delegate* unmanaged[Cdecl]<int, int, char*, char*, int, void> fnSetAdditiveScene;
    readonly delegate* unmanaged[Cdecl]<int, void> fnSetSceneCount;
    readonly delegate* unmanaged[Cdecl]<uint> fnNameQueryCalls;

    public SceneMockDll(string path) : base(path)
    {
        fnLoadSingleScene = (delegate* unmanaged[Cdecl]<int, char*, char*, int, void>)Export("MockLoadSingleScene");
        fnSetAdditiveScene = (delegate* unmanaged[Cdecl]<int, int, char*, char*, int, void>)Export("MockSetAdditiveScene");
        fnSetSceneCount = (delegate* unmanaged[Cdecl]<int, void>)Export("MockSetSceneCount");
        fnNameQueryCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockNameQueryCalls");
    }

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
