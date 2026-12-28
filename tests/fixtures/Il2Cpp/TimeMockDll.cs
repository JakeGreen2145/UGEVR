using System;

namespace Ugevr.Il2CppTests;

sealed unsafe class TimeMockDll : ReentrantMock
{
    readonly delegate* unmanaged[Cdecl]<float> fnGetFixedDeltaTimeDirect;
    readonly delegate* unmanaged[Cdecl]<uint> fnGetSetterCalls;

    public TimeMockDll(string path) : base(path)
    {
        fnGetFixedDeltaTimeDirect = (delegate* unmanaged[Cdecl]<float>)Export("MockGetFixedDeltaTimeDirect");
        fnGetSetterCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockGetSetterCalls");
    }

    public float GetFixedDeltaTimeDirect() => fnGetFixedDeltaTimeDirect();
    public uint GetSetterCalls() => fnGetSetterCalls();
}
