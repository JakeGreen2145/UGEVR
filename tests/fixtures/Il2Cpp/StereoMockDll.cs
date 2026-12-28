using System;
using System.Runtime.InteropServices;
using Ugevr.Il2Cpp;

namespace Ugevr.Il2CppTests;

[StructLayout(LayoutKind.Sequential)]
unsafe struct StereoFallbackTableNative
{
    public uint Size;
    public uint Reserved;
    public IntPtr User;
    public IntPtr ComponentGetTransform;
    public IntPtr ComponentGetGameObject;
    public IntPtr BehaviourGetEnabled;
    public IntPtr BehaviourSetEnabled;
    public IntPtr BehaviourGetIsActiveAndEnabled;
    public IntPtr CameraGetMain;
    public IntPtr CameraGetTargetTexture;
    public IntPtr CameraSetTargetTexture;
    public IntPtr CameraGetProjectionMatrix;
    public IntPtr CameraSetProjectionMatrix;
    public IntPtr CameraResetProjectionMatrix;
    public IntPtr CameraGetWorldToCameraMatrix;
    public IntPtr CameraSetWorldToCameraMatrix;
    public IntPtr CameraResetWorldToCameraMatrix;
    public IntPtr CameraGetCullingMatrix;
    public IntPtr CameraSetCullingMatrix;
    public IntPtr CameraResetCullingMatrix;
    public IntPtr CameraGetRect;
    public IntPtr CameraSetRect;
    public IntPtr CameraGetFieldOfView;
    public IntPtr CameraSetFieldOfView;
    public IntPtr CameraGetNearClipPlane;
    public IntPtr CameraGetFarClipPlane;
    public IntPtr CameraGetCullingMask;
    public IntPtr CameraSetCullingMask;
    public IntPtr CameraRender;
    public IntPtr TransformGetPosition;
    public IntPtr TransformSetPosition;
    public IntPtr TransformGetRotation;
    public IntPtr TransformSetRotation;
    public IntPtr TransformGetLocalPosition;
    public IntPtr TransformSetLocalPosition;
    public IntPtr TransformGetLocalRotation;
    public IntPtr TransformSetLocalRotation;
    public IntPtr RenderTextureCreate;
    public IntPtr RenderTextureRelease;
    public IntPtr RenderTextureIsCreated;
    public IntPtr TextureGetNativeTexturePtr;
    public IntPtr TextureGetWidth;
    public IntPtr TextureGetHeight;
}

sealed unsafe class StereoMockDll : NativeMock
{
    public IntPtr MarshalNativeToManaged { get; }
    readonly delegate* unmanaged[Cdecl]<uint, void> fnResetAll;
    readonly delegate* unmanaged[Cdecl]<int, void> fnSetSrpMode;
    readonly delegate* unmanaged[Cdecl]<uint> fnReleaseCalls;
    readonly delegate* unmanaged[Cdecl]<uint> fnDestroyImmediateCalls;
    readonly delegate* unmanaged[Cdecl]<uint> fnLiveGpuResources;
    readonly delegate* unmanaged[Cdecl]<uint> fnLiveNativeRts;
    readonly delegate* unmanaged[Cdecl]<uint> fnRtGcHandles;

    public StereoMockDll(string path) : base(path)
    {
        MarshalNativeToManaged = Export("MockMarshalNativeToManaged");
        fnResetAll = (delegate* unmanaged[Cdecl]<uint, void>)Export("MockResetAll");
        fnSetSrpMode = (delegate* unmanaged[Cdecl]<int, void>)Export("MockSetSrpMode");
        fnReleaseCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockReleaseCalls");
        fnDestroyImmediateCalls = (delegate* unmanaged[Cdecl]<uint>)Export("MockDestroyImmediateCalls");
        fnLiveGpuResources = (delegate* unmanaged[Cdecl]<uint>)Export("MockLiveGpuResources");
        fnLiveNativeRts = (delegate* unmanaged[Cdecl]<uint>)Export("MockLiveNativeRts");
        fnRtGcHandles = (delegate* unmanaged[Cdecl]<uint>)Export("MockRtGcHandles");
    }

    public void ResetAll(uint flags) => fnResetAll(flags);
    public void SetSrpMode(int mode) => fnSetSrpMode(mode);
    public uint ReleaseCalls() => fnReleaseCalls();
    public uint DestroyImmediateCalls() => fnDestroyImmediateCalls();
    public uint LiveGpuResources() => fnLiveGpuResources();
    public uint LiveNativeRts() => fnLiveNativeRts();
    public uint RtGcHandles() => fnRtGcHandles();

    public static Il2CppMat4 MakeMat4(float diag, float tx)
    {
        Il2CppMat4 m = default;
        m.M[0] = diag;
        m.M[5] = diag;
        m.M[10] = diag;
        m.M[15] = 1.0f;
        m.M[12] = tx;
        return m;
    }

    public static Il2CppStereoSessionFrameRequest MakeFrameRequest(int width, int height)
    {
        Il2CppStereoSessionFrameRequest req = default;
        req.Width = width;
        req.Height = height;
        req.GraphicsFormat = 8;
        req.LegacyFormat = 0;
        req.DepthStencilFormat = 92;
        req.DepthBits = 24;
        req.AntiAliasing = 1;
        req.ConfigureSrgb = true;
        req.Srgb = true;
        req.ViewMatrixRestoreMode = UgevrIl2CppMatrixRestoreMode.ResetToAutomatic;
        req.ProjectionMatrixRestoreMode = UgevrIl2CppMatrixRestoreMode.ResetToAutomatic;
        req.LookupRigRoot = true;
        req.RigRootCaseInsensitive = true;
        req.MaxRigRootAscent = 8;
        req.RigRootName = "VRRig";
        req.LeftWorldToCameraMatrix = MakeMat4(1.0f, -0.032f);
        req.LeftProjectionMatrix = MakeMat4(1.5f, 0.0f);
        req.RightWorldToCameraMatrix = MakeMat4(1.0f, 0.032f);
        req.RightProjectionMatrix = MakeMat4(1.5f, 0.0f);
        req.PollSrpThisFrame = true;
        return req;
    }
}
