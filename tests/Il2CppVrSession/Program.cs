using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr.Il2Cpp;

namespace Ugevr.Il2CppVrSessionTests
{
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

    static unsafe class Program
    {
        const uint kStereoStripCameraRenderOnly = 1u << 0;
        const uint kCanvasRejectRestoreRenderMode = 1u << 1;
        const uint kRigRejectRestoreWrite = 1u << 2;
        const uint kDepthStripAll = 1u << 0;
        const uint kDepthRejectRestoreWriteOnly = 1u << 3;

        static Il2CppVrSessionOrchestrator s_activeCallbackOrch;
        static Il2CppVrRuntimeBootstrap s_activeCallbackBootstrap;
        static IntPtr s_callbackRigMount;
        static bool s_callbackInvoked;
        static bool s_callbackSawAllBusy;
        static bool s_callbackTriggerDispose;
        static bool s_bootstrapCallbackInvoked;
        static bool s_bootstrapCallbackSawBusyShutdown;
        static bool s_bootstrapCallbackSawPendingDispose;
        static bool s_bootstrapStartupCallbackInvoked;
        static bool s_bootstrapStartupCallbackSawBusyStart;
        static bool s_bootstrapStartupCallbackSawPendingDispose;
        static Il2CppVrBootstrapOptions s_bootstrapStartupCallbackOptions;
        static Il2CppVrSessionInitRequest s_bootstrapStartupCallbackInitReq;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static int FallbackCameraRenderCallback(IntPtr user, IntPtr camera)
        {
            s_callbackInvoked = true;
            Il2CppVrSessionOrchestrator orch = s_activeCallbackOrch;
            if (orch != null)
            {
                bool b1 = orch.ReadDiagnostics(out _) == Il2CppVrSessionStatus.Busy;
                bool b2 = orch.Shutdown(out _) == Il2CppVrSessionStatus.Busy;
                bool b3 = orch.RetireFrameLease(1ul, out _) == Il2CppVrSessionStatus.Busy;
                bool b4 = orch.OnSceneTransition(out _) == Il2CppVrSessionStatus.Busy;
                bool b5 = orch.GetKeyInt(32, out _, out _) == Il2CppVrSessionStatus.Busy;
                bool b6 = orch.ReadLocalPose(s_callbackRigMount, out _, out _) == Il2CppVrSessionStatus.Busy;
                bool b7 = orch.PollSceneAndTransition(out _) == Il2CppVrSessionStatus.Busy;
                bool b8 = orch.QueryGlobalDepthTextures(out _, out _) == Il2CppVrSessionStatus.Busy;
                s_callbackSawAllBusy = b1 && b2 && b3 && b4 && b5 && b6 && b7 && b8;

                if (s_callbackTriggerDispose)
                {
                    orch.Dispose();
                }
            }
            return (int)Il2CppStatus.AbiMismatch;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static void DepthReentrancyCallback()
        {
            s_callbackInvoked = true;
            Il2CppVrSessionOrchestrator orch = s_activeCallbackOrch;
            if (orch != null)
            {
                bool b1 = orch.ReadDiagnostics(out _) == Il2CppVrSessionStatus.Busy;
                bool b2 = orch.Shutdown(out _) == Il2CppVrSessionStatus.Busy;
                bool b3 = orch.QueryGlobalDepthTextures(out _, out _) == Il2CppVrSessionStatus.Busy;
                bool b4 = orch.RestoreAllDepthCameras(out _, out _) == Il2CppVrSessionStatus.Busy;
                s_callbackSawAllBusy = b1 && b2 && b3 && b4;

                if (s_callbackTriggerDispose)
                {
                    orch.Dispose();
                }
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static void BootstrapShutdownRestoreReentrantDisposeCallback()
        {
            s_bootstrapCallbackInvoked = true;
            Il2CppVrRuntimeBootstrap boot = s_activeCallbackBootstrap;
            if (boot != null)
            {
                s_bootstrapCallbackSawBusyShutdown = (boot.Shutdown(out _) == Il2CppVrBootstrapStatus.Busy);
                // Reentering Dispose() synchronously from the restore callback on the same thread
                // must defer without waiting (zero deadlock!) so Shutdown()/Dispose() can complete cleanup.
                boot.Dispose();
                s_bootstrapCallbackSawPendingDispose = boot.IsDisposePending && !boot.IsDisposed;
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static void BootstrapStartupReentrantDisposeCallback()
        {
            if (s_bootstrapStartupCallbackInvoked) return;
            s_bootstrapStartupCallbackInvoked = true;
            Il2CppVrRuntimeBootstrap boot = s_activeCallbackBootstrap;
            if (boot != null)
            {
                s_bootstrapStartupCallbackSawBusyStart =
                    (boot.TryStart(in s_bootstrapStartupCallbackOptions, in s_bootstrapStartupCallbackInitReq, out _) == Il2CppVrBootstrapStatus.Busy);
                // Reentering Dispose() synchronously during TryStart() must defer without deadlocking
                // AND cause TryStart() to tear down cleanly and return Disposed (never Ok!).
                boot.Dispose();
                s_bootstrapStartupCallbackSawPendingDispose = boot.IsDisposePending && !boot.IsDisposed;
            }
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("ASSERT FAILED: " + message);
        }

        static bool Near(float a, float b) => MathF.Abs(a - b) <= 1e-3f;

        static Il2CppMat4 MakeMat4(float diag, float tx)
        {
            Il2CppMat4 m = default;
            m.M[0] = diag;
            m.M[5] = diag;
            m.M[10] = diag;
            m.M[15] = 1.0f;
            m.M[12] = tx;
            return m;
        }

        static Il2CppStereoSessionFrameRequest MakeFrameRequest(int width, int height)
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

        static UgevrIl2CppRigPoseNative MakePose(float x, float y, float z, float rx, float ry, float rz, float rw)
        {
            return new UgevrIl2CppRigPoseNative
            {
                PosX = x,
                PosY = y,
                PosZ = z,
                RotX = rx,
                RotY = ry,
                RotZ = rz,
                RotW = rw,
            };
        }

        sealed unsafe class StereoMockDll : IDisposable
        {
            public IntPtr Handle { get; private set; }
            public IntPtr MarshalNativeToManaged { get; }
            readonly delegate* unmanaged[Cdecl]<uint, void> fnResetAll;
            readonly delegate* unmanaged[Cdecl]<int, void> fnSetSrpMode;
            readonly delegate* unmanaged[Cdecl]<uint> fnLiveGpuResources;
            readonly delegate* unmanaged[Cdecl]<uint> fnRtGcHandles;

            public StereoMockDll(string path)
            {
                Handle = NativeLibrary.Load(path);
                MarshalNativeToManaged = NativeLibrary.GetExport(Handle, "MockMarshalNativeToManaged");
                fnResetAll = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockResetAll");
                fnSetSrpMode = (delegate* unmanaged[Cdecl]<int, void>)NativeLibrary.GetExport(Handle, "MockSetSrpMode");
                fnLiveGpuResources = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockLiveGpuResources");
                fnRtGcHandles = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockRtGcHandles");
            }

            public void ResetAll(uint flags) => fnResetAll(flags);
            public void SetSrpMode(int mode) => fnSetSrpMode(mode);
            public uint LiveGpuResources() => fnLiveGpuResources();
            public uint RtGcHandles() => fnRtGcHandles();

            public void Dispose()
            {
                if (Handle != IntPtr.Zero)
                {
                    NativeLibrary.Free(Handle);
                    Handle = IntPtr.Zero;
                }
            }
        }

        sealed unsafe class CanvasInputMockDll : IDisposable
        {
            public IntPtr Handle { get; private set; }
            public IntPtr MarshalNativeToManaged { get; }
            readonly delegate* unmanaged[Cdecl]<uint, void> fnResetAll;
            readonly delegate* unmanaged[Cdecl]<uint, void> fnSetFlags;
            readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetOverlayHud;
            readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetUiCam;
            readonly delegate* unmanaged[Cdecl]<uint> fnActiveGcHandles;

            public CanvasInputMockDll(string path)
            {
                Handle = NativeLibrary.Load(path);
                MarshalNativeToManaged = NativeLibrary.GetExport(Handle, "MockMarshalNativeToManaged");
                fnResetAll = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockResetAll");
                fnSetFlags = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockSetFlags");
                fnGetOverlayHud = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(Handle, "MockGetOverlayHud");
                fnGetUiCam = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(Handle, "MockGetUiCam");
                fnActiveGcHandles = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockActiveGcHandles");
            }

            public void ResetAll(uint flags) => fnResetAll(flags);
            public void SetFlags(uint flags) => fnSetFlags(flags);
            public IntPtr GetOverlayHud() => fnGetOverlayHud();
            public IntPtr GetUiCam() => fnGetUiCam();
            public uint ActiveGcHandles() => fnActiveGcHandles();

            public void Dispose()
            {
                if (Handle != IntPtr.Zero)
                {
                    NativeLibrary.Free(Handle);
                    Handle = IntPtr.Zero;
                }
            }
        }

        sealed unsafe class RigMockDll : IDisposable
        {
            public IntPtr Handle { get; private set; }
            readonly delegate* unmanaged[Cdecl]<uint, void> fnResetState;
            readonly delegate* unmanaged[Cdecl]<uint, void> fnSetFlags;
            readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetRigRoot;
            readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetLeftHand;
            readonly delegate* unmanaged[Cdecl]<uint> fnActiveGcHandles;

            public RigMockDll(string path)
            {
                Handle = NativeLibrary.Load(path);
                fnResetState = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockResetState");
                fnSetFlags = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockSetFlags");
                fnGetRigRoot = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(Handle, "MockGetRigRoot");
                fnGetLeftHand = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(Handle, "MockGetLeftHand");
                fnActiveGcHandles = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockActiveGcHandles");
            }

            public void ResetState(uint flags) => fnResetState(flags);
            public void SetFlags(uint flags) => fnSetFlags(flags);
            public IntPtr GetRigRoot() => fnGetRigRoot();
            public IntPtr GetLeftHand() => fnGetLeftHand();
            public uint ActiveGcHandles() => fnActiveGcHandles();

            public void Dispose()
            {
                if (Handle != IntPtr.Zero)
                {
                    NativeLibrary.Free(Handle);
                    Handle = IntPtr.Zero;
                }
            }
        }

        sealed unsafe class SceneMockDll : IDisposable
        {
            public IntPtr Handle { get; private set; }
            readonly delegate* unmanaged[Cdecl]<uint, void> fnResetState;
            readonly delegate* unmanaged[Cdecl]<int, char*, char*, int, void> fnLoadSingleScene;
            readonly delegate* unmanaged[Cdecl]<int, int, char*, char*, int, void> fnSetAdditiveScene;
            readonly delegate* unmanaged[Cdecl]<uint> fnNameQueryCalls;

            public SceneMockDll(string path)
            {
                Handle = NativeLibrary.Load(path);
                fnResetState = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockResetState");
                fnLoadSingleScene = (delegate* unmanaged[Cdecl]<int, char*, char*, int, void>)NativeLibrary.GetExport(Handle, "MockLoadSingleScene");
                fnSetAdditiveScene = (delegate* unmanaged[Cdecl]<int, int, char*, char*, int, void>)NativeLibrary.GetExport(Handle, "MockSetAdditiveScene");
                fnNameQueryCalls = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockNameQueryCalls");
            }

            public void ResetState(uint flags) => fnResetState(flags);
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

            public void Dispose()
            {
                if (Handle != IntPtr.Zero)
                {
                    NativeLibrary.Free(Handle);
                    Handle = IntPtr.Zero;
                }
            }
        }

        sealed unsafe class DepthMockDll : IDisposable
        {
            public IntPtr Handle { get; private set; }
            public IntPtr MarshalNativeToManaged { get; }
            readonly delegate* unmanaged[Cdecl]<uint, void> fnResetState;
            readonly delegate* unmanaged[Cdecl]<uint, void> fnSetFlags;
            readonly delegate* unmanaged[Cdecl]<IntPtr, void> fnSetReentrancyHook;
            readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetMainCamera;
            readonly delegate* unmanaged[Cdecl]<uint> fnActiveGcHandles;
            readonly delegate* unmanaged[Cdecl]<uint> fnStringNewCalls;
            readonly delegate* unmanaged[Cdecl]<uint> fnPropertyToIdCalls;

            public DepthMockDll(string path)
            {
                Handle = NativeLibrary.Load(path);
                MarshalNativeToManaged = NativeLibrary.GetExport(Handle, "MockMarshalNativeToManaged");
                fnResetState = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockResetState");
                fnSetFlags = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockSetFlags");
                fnSetReentrancyHook = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(Handle, "MockSetReentrancyHook");
                fnGetMainCamera = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(Handle, "MockGetMainCamera");
                fnActiveGcHandles = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockActiveGcHandles");
                fnStringNewCalls = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockStringNewCalls");
                fnPropertyToIdCalls = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockPropertyToIdCalls");
            }

            public void ResetState(uint flags) => fnResetState(flags);
            public void SetFlags(uint flags) => fnSetFlags(flags);
            public void SetReentrancyHook(IntPtr hook) => fnSetReentrancyHook(hook);
            public IntPtr GetMainCamera() => fnGetMainCamera();
            public uint ActiveGcHandles() => fnActiveGcHandles();
            public uint StringNewCalls() => fnStringNewCalls();
            public uint PropertyToIdCalls() => fnPropertyToIdCalls();

            public void Dispose()
            {
                if (Handle != IntPtr.Zero)
                {
                    NativeLibrary.Free(Handle);
                    Handle = IntPtr.Zero;
                }
            }
        }

        static Il2CppVrSessionInitRequest MakeInitRequest(
            StereoMockDll stereoMock,
            CanvasInputMockDll ciMock,
            RigMockDll rigMock,
            SceneMockDll sceneMock,
            DepthMockDll depthMock,
            bool isUnity6000,
            IntPtr fallbacks = default)
        {
            Il2CppVrSessionInitRequest req = default;
            req.StereoGameAssemblyModule = stereoMock.Handle;
            req.CanvasInputGameAssemblyModule = ciMock != null ? ciMock.Handle : IntPtr.Zero;
            req.CameraRigGameAssemblyModule = rigMock != null ? rigMock.Handle : IntPtr.Zero;
            req.SceneDiscoveryGameAssemblyModule = sceneMock != null ? sceneMock.Handle : IntPtr.Zero;
            req.DepthTextureGameAssemblyModule = depthMock != null ? depthMock.Handle : IntPtr.Zero;
            req.StereoFallbacks = fallbacks;
            req.StereoMarshalObject = isUnity6000 ? stereoMock.MarshalNativeToManaged : IntPtr.Zero;
            req.CanvasInputMarshalObject = (isUnity6000 && ciMock != null) ? ciMock.MarshalNativeToManaged : IntPtr.Zero;
            req.CameraRigAbiOverride = UgevrIl2CppRigAbiMode.Auto;
            req.DepthTextureAbiOverride = UgevrIl2CppDepthAbiMode.Auto;
            req.DepthTextureMarshalObject = (isUnity6000 && depthMock != null) ? depthMock.MarshalNativeToManaged : IntPtr.Zero;
            return req;
        }

        static void RunSuite(
            string stereoDll,
            string canvasInputDll,
            string cameraRigDll,
            string sceneDiscoveryDll,
            string depthTextureDll,
            string stereoMockPath,
            string canvasInputMockPath,
            string rigMockPath,
            string sceneMockPath,
            string depthMockPath,
            bool isUnity6000)
        {
            string label = isUnity6000 ? "Unity6000_Injected" : "Direct2018To2023";
            using var stereoMock = new StereoMockDll(stereoMockPath);
            using var ciMock = new CanvasInputMockDll(canvasInputMockPath);
            using var rigMock = new RigMockDll(rigMockPath);
            using var sceneMock = new SceneMockDll(sceneMockPath);
            using var depthMock = new DepthMockDll(depthMockPath);

            // 1. Stereo-only mode: all 4 optional subsystems omitted -> SubsystemUnavailable with 0 B alloc.
            stereoMock.ResetAll(0u);
            using (var orch = new Il2CppVrSessionOrchestrator(stereoDll))
            {
                Require(!orch.HasCanvasInput && !orch.HasCameraRig && !orch.HasSceneDiscovery && !orch.HasDepthTexture,
                    $"{label}: stereo-only optional flags");
                Require(orch.DepthTextureAbiVersion == 0u, $"{label}: absent depth ABI version must be 0");

                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoMock, null, null, null, null, isUnity6000);
                Require(orch.Initialize(in initReq, out Il2CppVrSessionInitResult initRes) == Il2CppVrSessionStatus.Ok &&
                        !initRes.HasDepthTexture, $"{label}: stereo-only init failed");

                // Warmup + verify 0 B alloc when depth subsystem is absent.
                Require(orch.QueryGlobalDepthTextures(out _, out _) == Il2CppVrSessionStatus.SubsystemUnavailable,
                    $"{label}: absent depth query must return SubsystemUnavailable");
                long unavailAllocBefore = GC.GetAllocatedBytesForCurrentThread();
                Il2CppVrSessionStatus unavailSt = orch.QueryGlobalDepthTextures(out _, out _);
                long unavailAllocDelta = GC.GetAllocatedBytesForCurrentThread() - unavailAllocBefore;
                Require(unavailSt == Il2CppVrSessionStatus.SubsystemUnavailable && unavailAllocDelta == 0L,
                    $"{label}: absent QueryGlobalDepthTextures allocated {unavailAllocDelta} B");

                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: stereo-only shutdown failed");
            }

            // 2. Transactional 5th-subsystem startup rollback (DepthTexture stripped -> rolls back all 4 prior subsystems).
            stereoMock.ResetAll(0u);
            ciMock.ResetAll(0u);
            rigMock.ResetState(0u);
            sceneMock.ResetState(0u);
            depthMock.ResetState(kDepthStripAll);
            using (var orch = new Il2CppVrSessionOrchestrator(stereoDll, canvasInputDll, cameraRigDll, sceneDiscoveryDll, depthTextureDll))
            {
                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoMock, ciMock, rigMock, sceneMock, depthMock, isUnity6000);
                Il2CppVrSessionStatus initSt = orch.Initialize(in initReq, out Il2CppVrSessionInitResult initRes);
                Require(initSt == Il2CppVrSessionStatus.SubsystemFailed &&
                        initRes.StereoStatus == UgevrIl2CppAbiStatus.Ok &&
                        initRes.CanvasInputStatus == UgevrIl2CppCIStatus.Ok &&
                        initRes.CameraRigStatus == UgevrIl2CppRigStatus.Ok &&
                        initRes.SceneDiscoveryStatus == UgevrIl2CppSceneStatus.Ok &&
                        initRes.DepthTextureStatus == UgevrIl2CppDepthStatus.MissingCapabilities,
                    $"{label}: 5th-subsystem rollback statuses mismatch");
                Require(orch.ReadDiagnostics(out Il2CppVrSessionDiagnostics diag) == Il2CppVrSessionStatus.Ok && !diag.Initialized,
                    $"{label}: orchestrator must stay uninitialized after 5th-subsystem rollback");

                // Unstrip depth and re-initialize cleanly on the same orchestrator.
                depthMock.ResetState(0u);
                Require(orch.Initialize(in initReq, out initRes) == Il2CppVrSessionStatus.Ok && initRes.HasDepthTexture,
                    $"{label}: re-init after 5th-subsystem rollback failed");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: shutdown after re-init failed");
            }
            Require(stereoMock.LiveGpuResources() == 0u && stereoMock.RtGcHandles() == 0u &&
                    ciMock.ActiveGcHandles() == 0u && rigMock.ActiveGcHandles() == 0u && depthMock.ActiveGcHandles() == 0u,
                $"{label}: 5th-subsystem rollback leaked handles");

            // 3. Full 5-subsystem VR+UI+6DOF+SceneDiscovery+DepthTexture operation + automatic scene transition
            //    with depth-restore partial failure recovery + 1,000-frame 0 B steady-state allocs!
            stereoMock.ResetAll(0u);
            ciMock.ResetAll(0u);
            rigMock.ResetState(0u);
            sceneMock.ResetState(0u);
            depthMock.ResetState(0u);
            using (var orch = new Il2CppVrSessionOrchestrator(stereoDll, canvasInputDll, cameraRigDll, sceneDiscoveryDll, depthTextureDll))
            {
                Require(orch.HasDepthTexture && orch.DepthTextureAbiVersion == Il2CppDepthTextureClient.ExpectedAbiVersion,
                    $"{label}: depthTexture ABI mismatch");
                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoMock, ciMock, rigMock, sceneMock, depthMock, isUnity6000);
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: full 5-subsys init failed");

                IntPtr hud = ciMock.GetOverlayHud();
                IntPtr uiCam = ciMock.GetUiCam();
                IntPtr rigRoot = rigMock.GetRigRoot();
                IntPtr depthMainCam = depthMock.GetMainCamera();

                // Configure canvas + rig + depth camera + query global depth/motion textures.
                Require(orch.AdaptOverlayCanvas(hud, uiCam, 1.75f, out _) == Il2CppVrSessionStatus.Ok, $"{label}: adapt failed");
                UgevrIl2CppRigPoseNative vrRootPose = MakePose(1.5f, 1.7f, -0.4f, 0.0f, 0.70710678f, 0.0f, 0.70710678f);
                Require(orch.WriteWorldPose(rigRoot, in vrRootPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: write rig failed");
                Require(orch.ConfigureDepthTextureMode(
                        depthMainCam, UgevrIl2CppDepthModeFlags.Depth | UgevrIl2CppDepthModeFlags.MotionVectors, false, out _)
                        == Il2CppVrSessionStatus.Ok,
                    $"{label}: configure depth mode failed");
                Require(orch.ReadDepthTextureMode(depthMainCam, out uint depthMode, out _) == Il2CppVrSessionStatus.Ok && depthMode == 5u,
                    $"{label}: depth mode readback mismatch");
                Require(orch.QueryGlobalDepthTextures(out UgevrIl2CppDepthGlobalSnapshotNative gSnap, out _) == Il2CppVrSessionStatus.Ok &&
                        gSnap.DepthTexture.Available == 1 && gSnap.MotionVectorsTexture.Available == 1 &&
                        gSnap.DepthTexture.NativeGpuTexturePtr == new IntPtr(unchecked((long)0xDEADBEEF0001ul)) &&
                        gSnap.MotionVectorsTexture.NativeGpuTexturePtr == new IntPtr(unchecked((long)0xDEADBEEF0002ul)),
                    $"{label}: global depth/motion query mismatch");

                // Baseline scene poll must NOT spuriously restore canvas, rig, or depth camera.
                Require(orch.PollSceneAndTransition(out Il2CppVrScenePollResult p0) == Il2CppVrSessionStatus.Ok &&
                        p0.IsBaselinePoll && !p0.TransitionTriggered, $"{label}: baseline poll mismatch");
                Require(orch.ReadDepthTextureMode(depthMainCam, out depthMode, out _) == Il2CppVrSessionStatus.Ok && depthMode == 5u,
                    $"{label}: baseline poll must not restore depth camera");

                // Single-scene transition -> auto-restores canvas, rig, AND depth camera!
                sceneMock.LoadSingleScene(200, "Level01", "Assets/Scenes/Level01.unity", 42);
                Require(orch.PollSceneAndTransition(out Il2CppVrScenePollResult p1) == Il2CppVrSessionStatus.Ok &&
                        p1.TransitionTriggered && p1.TransitionResult.Status == Il2CppVrSessionStatus.Ok &&
                        p1.TransitionResult.CanvasRestoreSummary.RestoredCount == 1u &&
                        p1.TransitionResult.RigRestoreSummary.RestoredCount == 1u &&
                        p1.TransitionResult.DepthTextureAttempted &&
                        p1.TransitionResult.DepthTextureStatus == UgevrIl2CppDepthStatus.Ok &&
                        p1.TransitionResult.DepthRestoreSummary.RestoredCount == 1u,
                    $"{label}: auto scene-transition 5-subsystem restore failed");
                Require(orch.ReadDepthTextureMode(depthMainCam, out depthMode, out _) == Il2CppVrSessionStatus.Ok && depthMode == 0u,
                    $"{label}: depth camera not auto-restored to None");

                // Re-configure canvas + rig + depth, reject ONLY depth restore, trigger additive scene transition ->
                // PollSceneAndTransition surfaces PartialFailure while canvas & rig STILL restore and depth keeps custody!
                Require(orch.AdaptOverlayCanvas(hud, uiCam, 2.0f, out _) == Il2CppVrSessionStatus.Ok, $"{label}: re-adapt failed");
                Require(orch.WriteWorldPose(rigRoot, in vrRootPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: re-write rig failed");
                Require(orch.ConfigureDepthTextureMode(depthMainCam, UgevrIl2CppDepthModeFlags.Depth, false, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: re-configure depth failed");
                depthMock.SetFlags(kDepthRejectRestoreWriteOnly);
                sceneMock.SetAdditiveScene(1, 201, "LightingChunk", "Assets/Scenes/LightingChunk.unity", 7);

                Il2CppVrSessionStatus partialSt = orch.PollSceneAndTransition(out Il2CppVrScenePollResult p2);
                Require(partialSt == Il2CppVrSessionStatus.PartialFailure &&
                        p2.TransitionTriggered &&
                        p2.TransitionResult.CanvasInputStatus == UgevrIl2CppCIStatus.Ok &&
                        p2.TransitionResult.CameraRigStatus == UgevrIl2CppRigStatus.Ok &&
                        p2.TransitionResult.DepthTextureAttempted &&
                        p2.TransitionResult.DepthTextureStatus == UgevrIl2CppDepthStatus.WriteVerificationFailed &&
                        depthMock.ActiveGcHandles() == 1u,
                    $"{label}: depth partial-failure scene transition mismatch");

                // Unblock depth restore and recover via RestoreDepthCamera()!
                depthMock.SetFlags(0u);
                Require(orch.RestoreDepthCamera(depthMainCam, out _) == Il2CppVrSessionStatus.Ok &&
                        depthMock.ActiveGcHandles() == 0u,
                    $"{label}: RestoreDepthCamera recovery failed");

                // Wrong-thread enforcement on depth methods + concurrent 5-subsystem ReadDiagnostics.
                Il2CppVrSessionStatus wtDepthQuery = Il2CppVrSessionStatus.Ok;
                Il2CppVrSessionStatus wtDepthCfg = Il2CppVrSessionStatus.Ok;
                Il2CppVrSessionStatus bgDiagSt = Il2CppVrSessionStatus.Busy;
                Il2CppVrSessionDiagnostics bgDiag = default;
                var bg = new Thread(() =>
                {
                    wtDepthQuery = orch.QueryGlobalDepthTextures(out _, out _);
                    wtDepthCfg = orch.ConfigureDepthTextureMode(depthMainCam, UgevrIl2CppDepthModeFlags.Depth, false, out _);
                    bgDiagSt = orch.ReadDiagnostics(out bgDiag);
                });
                bg.Start();
                bg.Join();
                Require(wtDepthQuery == Il2CppVrSessionStatus.WrongThread && wtDepthCfg == Il2CppVrSessionStatus.WrongThread,
                    $"{label}: wrong-thread depth refusal failed");
                Require(bgDiagSt == Il2CppVrSessionStatus.Ok && bgDiag.Initialized &&
                        bgDiag.HasStereoDiagnostics && bgDiag.HasCanvasInputDiagnostics &&
                        bgDiag.HasCameraRigDiagnostics && bgDiag.HasSceneDiscoveryDiagnostics &&
                        bgDiag.HasDepthTextureDiagnostics && bgDiag.DepthTextureActive &&
                        bgDiag.DepthTextureDiagnostics.DepthPropertyId == 401,
                    $"{label}: concurrent 5-subsystem ReadDiagnostics mismatch");

                // 1,000-frame 0 B steady-state managed allocation probe across ALL 5 subsystems!
                const string axisHoriz = "Horizontal";
                Il2CppStereoSessionFrameRequest frameReq = MakeFrameRequest(1280, 720);
                Require(orch.ConfigureDepthTextureMode(depthMainCam, UgevrIl2CppDepthModeFlags.Depth | UgevrIl2CppDepthModeFlags.MotionVectors, false, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: pre-loop depth config failed");
                for (int w = 0; w < 5; w++)
                {
                    Require(orch.PollSceneAndTransition(out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup scene");
                    Require(orch.QueryGlobalDepthTextures(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup depth");
                    Require(orch.ReadWorldPose(rigRoot, out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup read");
                    Require(orch.WriteWorldPose(rigRoot, in vrRootPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup write");
                    Require(orch.GetAxisRaw(axisHoriz, out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup axis");
                    Require(orch.GetKeyInt(32, out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup key");
                    Require(orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult wr) == Il2CppVrSessionStatus.Ok,
                        $"{label}: warmup render");
                    Require(orch.RetireFrameLease(wr.LeaseToken, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup retire");
                    Require(orch.ReadDiagnostics(out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup diag");
                }

                uint sceneNamesBefore = sceneMock.NameQueryCalls();
                uint depthStringsBefore = depthMock.StringNewCalls();
                uint depthPropBefore = depthMock.PropertyToIdCalls();
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
                {
                    if (orch.PollSceneAndTransition(out Il2CppVrScenePollResult sp) != Il2CppVrSessionStatus.Ok || sp.TransitionTriggered)
                        throw new InvalidOperationException($"{label}: 1000-frame PollSceneAndTransition failed at {i}");
                    if (orch.QueryGlobalDepthTextures(out UgevrIl2CppDepthGlobalSnapshotNative ds, out _) != Il2CppVrSessionStatus.Ok ||
                        ds.DepthTexture.Available != 1 || ds.MotionVectorsTexture.Available != 1)
                        throw new InvalidOperationException($"{label}: 1000-frame QueryGlobalDepthTextures failed at {i}");
                    if (orch.ReadWorldPose(rigRoot, out _, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame ReadWorldPose failed at {i}");
                    if (orch.WriteWorldPose(rigRoot, in vrRootPose, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame WriteWorldPose failed at {i}");
                    if (orch.GetAxisRaw(axisHoriz, out _, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame GetAxisRaw failed at {i}");
                    if (orch.GetKeyInt(32, out _, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame GetKeyInt failed at {i}");
                    if (orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult fr) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame RenderStereoFrame failed at {i}");
                    if (orch.RetireFrameLease(fr.LeaseToken, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame RetireFrameLease failed at {i}");
                    if (orch.ReadDiagnostics(out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame ReadDiagnostics failed at {i}");
                }
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                Require(allocDelta == 0L, $"{label}: expected 0 B across 1,000 full 5-subsystem frames, got {allocDelta} B");
                Require(sceneMock.NameQueryCalls() == sceneNamesBefore &&
                        depthMock.StringNewCalls() == depthStringsBefore &&
                        depthMock.PropertyToIdCalls() == depthPropBefore,
                    $"{label}: steady-state invoked name/string/PropertyToID icalls");

                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok &&
                        shutRes.AllSubsystemsShutdown && shutRes.HasDepthTexture &&
                        shutRes.DepthTextureStatus == UgevrIl2CppDepthStatus.Ok,
                    $"{label}: full 5-subsystem shutdown failed");
            }
            Require(stereoMock.LiveGpuResources() == 0u && stereoMock.RtGcHandles() == 0u &&
                    ciMock.ActiveGcHandles() == 0u && rigMock.ActiveGcHandles() == 0u && depthMock.ActiveGcHandles() == 0u,
                $"{label}: full 5-subsystem suite leaked handles");

            // 4. 5-subsystem deferred Dispose() recovery with active GPU lease + rejected canvas + rejected rig + rejected depth!
            stereoMock.ResetAll(0u);
            ciMock.ResetAll(0u);
            rigMock.ResetState(0u);
            sceneMock.ResetState(0u);
            depthMock.ResetState(0u);
            {
                var orch = new Il2CppVrSessionOrchestrator(stereoDll, canvasInputDll, cameraRigDll, sceneDiscoveryDll, depthTextureDll);
                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoMock, ciMock, rigMock, sceneMock, depthMock, isUnity6000);
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: deferred dispose init failed");

                IntPtr hud = ciMock.GetOverlayHud();
                IntPtr uiCam = ciMock.GetUiCam();
                IntPtr rigRoot = rigMock.GetRigRoot();
                IntPtr depthMainCam = depthMock.GetMainCamera();
                Il2CppStereoSessionFrameRequest frameReq = MakeFrameRequest(1280, 720);
                UgevrIl2CppRigPoseNative vrPose = MakePose(2.0f, 1.5f, 0.5f, 0.0f, 0.0f, 0.0f, 1.0f);

                Require(orch.AdaptOverlayCanvas(hud, uiCam, 2.0f, out _) == Il2CppVrSessionStatus.Ok, $"{label}: adapt failed");
                Require(orch.WriteWorldPose(rigRoot, in vrPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: write pose failed");
                Require(orch.ConfigureDepthTextureMode(depthMainCam, UgevrIl2CppDepthModeFlags.Depth, false, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: depth config failed");
                Require(orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult fr) == Il2CppVrSessionStatus.Ok,
                    $"{label}: render failed");
                ulong liveLease = fr.LeaseToken;

                ciMock.SetFlags(kCanvasRejectRestoreRenderMode);
                rigMock.SetFlags(kRigRejectRestoreWrite);
                depthMock.SetFlags(kDepthRejectRestoreWriteOnly);
                orch.Dispose();

                Require(orch.IsDisposePending && orch.IsDraining && !orch.IsDisposed && orch.RetainedNativeLibraryOnDispose,
                    $"{label}: 5-subsystem Dispose must defer while lease + 3 restores are blocked");
                Require(orch.ReadDiagnostics(out Il2CppVrSessionDiagnostics d) == Il2CppVrSessionStatus.Ok &&
                        !d.SceneDiscoveryActive && d.StereoActive && d.CanvasInputActive && d.CameraRigActive && d.DepthTextureActive,
                    $"{label}: expected SceneDiscovery shut down while 4 others retain custody");
                Require(orch.QueryGlobalDepthTextures(out _, out _) == Il2CppVrSessionStatus.ShuttingDown &&
                        orch.ConfigureDepthTextureMode(depthMainCam, UgevrIl2CppDepthModeFlags.MotionVectors, false, out _) == Il2CppVrSessionStatus.ShuttingDown,
                    $"{label}: depth queries/writes must reject with ShuttingDown during deferred Dispose");

                // Unblock all 3 restores + retire lease on the SAME orchestrator, then complete Shutdown().
                ciMock.SetFlags(0u);
                rigMock.SetFlags(0u);
                depthMock.SetFlags(0u);
                Require(orch.RetireFrameLease(liveLease, out _) == Il2CppVrSessionStatus.Ok, $"{label}: retire failed");
                Require(orch.RestoreAllCanvases(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: restore canvases failed");
                Require(orch.RestoreAllMounts(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: restore mounts failed");
                Require(orch.RestoreAllDepthCameras(out UgevrIl2CppDepthRestoreSummaryNative dSum, out _) == Il2CppVrSessionStatus.Ok &&
                        dSum.RestoredCount == 1u, $"{label}: RestoreAllDepthCameras while draining failed");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: final 5-subsystem shutdown failed");
                Require(orch.IsDisposed && !orch.RetainedNativeLibraryOnDispose,
                    $"{label}: all 5 native DLLs must be cleanly unloaded");
            }
            Require(stereoMock.LiveGpuResources() == 0u && stereoMock.RtGcHandles() == 0u &&
                    ciMock.ActiveGcHandles() == 0u && rigMock.ActiveGcHandles() == 0u && depthMock.ActiveGcHandles() == 0u,
                $"{label}: 5-subsystem deferred dispose leaked handles");

            // 5. Reentrant callback Busy + callback-time Dispose() from Stereo AND Depth callbacks.
            stereoMock.ResetAll(kStereoStripCameraRenderOnly);
            ciMock.ResetAll(0u);
            rigMock.ResetState(0u);
            sceneMock.ResetState(0u);
            depthMock.ResetState(0u);
            {
                StereoFallbackTableNative fb = default;
                fb.Size = (uint)sizeof(StereoFallbackTableNative);
                delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> cbPtr = &FallbackCameraRenderCallback;
                fb.CameraRender = (IntPtr)cbPtr;

                var orch = new Il2CppVrSessionOrchestrator(stereoDll, canvasInputDll, cameraRigDll, sceneDiscoveryDll, depthTextureDll);
                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoMock, ciMock, rigMock, sceneMock, depthMock, isUnity6000, (IntPtr)(&fb));
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: stereo cb init failed");

                s_activeCallbackOrch = orch;
                s_callbackRigMount = rigMock.GetLeftHand();
                s_callbackInvoked = false;
                s_callbackSawAllBusy = false;
                s_callbackTriggerDispose = true;

                Il2CppStereoSessionFrameRequest frameReq = MakeFrameRequest(1280, 720);
                Il2CppVrSessionStatus renderSt = orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult fr);
                s_activeCallbackOrch = null;
                s_callbackTriggerDispose = false;

                Require(s_callbackInvoked && s_callbackSawAllBusy && renderSt != Il2CppVrSessionStatus.Ok && fr.RequiresLeaseRetirement,
                    $"{label}: stereo callback Busy + retained lease failed");
                Require(orch.RetireFrameLease(fr.LeaseToken, out _) == Il2CppVrSessionStatus.Ok, $"{label}: retire failed");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: shutdown after stereo cb failed");
                Require(orch.IsDisposed && !orch.RetainedNativeLibraryOnDispose, $"{label}: stereo cb dispose incomplete");
            }

            stereoMock.ResetAll(0u);
            ciMock.ResetAll(0u);
            rigMock.ResetState(0u);
            sceneMock.ResetState(0u);
            depthMock.ResetState(0u);
            {
                var orch = new Il2CppVrSessionOrchestrator(stereoDll, canvasInputDll, cameraRigDll, sceneDiscoveryDll, depthTextureDll);
                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoMock, ciMock, rigMock, sceneMock, depthMock, isUnity6000);
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: depth cb init failed");

                s_activeCallbackOrch = orch;
                s_callbackInvoked = false;
                s_callbackSawAllBusy = false;
                s_callbackTriggerDispose = true;
                delegate* unmanaged[Cdecl]<void> depthHookPtr = &DepthReentrancyCallback;
                depthMock.SetReentrancyHook((IntPtr)depthHookPtr);

                Require(orch.ReadDepthTextureMode(depthMock.GetMainCamera(), out _, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: depth callback read failed");
                depthMock.SetReentrancyHook(IntPtr.Zero);
                s_activeCallbackOrch = null;
                s_callbackTriggerDispose = false;

                Require(s_callbackInvoked && s_callbackSawAllBusy, $"{label}: depth callback Busy reentrancy failed");
                Require(orch.IsDisposePending && !orch.IsDisposed && orch.RetainedNativeLibraryOnDispose,
                    $"{label}: depth callback Dispose must defer cleanly");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: shutdown after depth callback Dispose failed");
                Require(orch.IsDisposed && !orch.RetainedNativeLibraryOnDispose, $"{label}: depth callback Dispose incomplete");
            }

            // 6. Non-owner Dispose() custody + DI constructor ownership across all 5 subsystems.
            stereoMock.ResetAll(0u);
            ciMock.ResetAll(0u);
            rigMock.ResetState(0u);
            sceneMock.ResetState(0u);
            depthMock.ResetState(0u);
            {
                var stereoClient = new Il2CppStereoRuntimeClient(stereoDll) { OnDiagnosticsAdmittedForTest = null };
                var ciClient = new Il2CppCanvasInputClient(canvasInputDll) { OnDiagnosticsAdmittedForTest = null };
                var rigClient = new Il2CppCameraRigClient(cameraRigDll) { OnDiagnosticsAdmittedForTest = null };
                var sceneClient = new Il2CppSceneDiscoveryClient(sceneDiscoveryDll) { OnDiagnosticsAdmittedForTest = null };
                var depthClient = new Il2CppDepthTextureClient(depthTextureDll) { OnDiagnosticsAdmittedForTest = null };
                var stereoAdapter = new Il2CppStereoSessionAdapter(stereoClient, ownsClient: true);
                var ciAdapter = new Il2CppCanvasInputSessionAdapter(ciClient, ownsClient: true);
                var rigAdapter = new Il2CppCameraRigSessionAdapter(rigClient, ownsClient: true);
                var orch = new Il2CppVrSessionOrchestrator(
                    stereoAdapter, ciAdapter, rigAdapter,
                    ownsAdapters: true,
                    sceneDiscoveryClient: sceneClient,
                    depthTextureClient: depthClient);
                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoMock, ciMock, rigMock, sceneMock, depthMock, isUnity6000);
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: DI 5-subsys init failed");

                var bgDispose = new Thread(() => orch.Dispose());
                bgDispose.Start();
                bgDispose.Join();

                Require(orch.IsDisposePending && orch.IsDraining && !orch.IsDisposed && orch.RetainedNativeLibraryOnDispose,
                    $"{label}: non-owner Dispose must defer cleanly across all 5 subsystems");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: owner Shutdown after non-owner Dispose failed");
                Require(orch.IsDisposed && !orch.RetainedNativeLibraryOnDispose &&
                        stereoAdapter.IsDisposed && ciAdapter.IsDisposed && rigAdapter.IsDisposed &&
                        sceneClient.IsDisposed && depthClient.IsDisposed,
                    $"{label}: non-owner Dispose must finalize cleanly and dispose all 5 owned subsystems");
            }

            Console.WriteLine($"Il2CppVrSessionOrchestrator 5-subsystem live P/Invoke suite passed ({label}, 1000-frame 0 B allocs)");
        }

        static void RunBootstrapSuite(
            string stereoDll,
            string canvasInputDll,
            string cameraRigDll,
            string sceneDiscoveryDll,
            string depthTextureDll,
            string stereoMockPath,
            string canvasInputMockPath,
            string rigMockPath,
            string sceneMockPath,
            string depthMockPath,
            bool isUnity6000)
        {
            string label = isUnity6000 ? "Unity6000_Injected" : "Direct2018To2023";
            string pluginDir = Path.GetDirectoryName(stereoDll);
            using var stereoMock = new StereoMockDll(stereoMockPath);
            using var ciMock = new CanvasInputMockDll(canvasInputMockPath);
            using var rigMock = new RigMockDll(rigMockPath);
            using var sceneMock = new SceneMockDll(sceneMockPath);
            using var depthMock = new DepthMockDll(depthMockPath);

            // Save & restore env vars around bootstrap tests.
            string prevStereo = Environment.GetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableStereo);
            string prevCi = Environment.GetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableCanvasInput);
            string prevRig = Environment.GetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableCameraRig);
            string prevScene = Environment.GetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableSceneDiscovery);
            string prevDepth = Environment.GetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableDepthTexture);

            try
            {
                // 1. Default OFF: disabled environment & options return Disabled, Orchestrator == null, 0 B alloc!
                Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableStereo, null);
                Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableCanvasInput, "1");
                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoMock, ciMock, rigMock, sceneMock, depthMock, isUnity6000);

                using (var boot = new Il2CppVrRuntimeBootstrap())
                {
                    // Warmup JIT first.
                    Require(boot.TryStartFromEnvironment(pluginDir, in initReq, out Il2CppVrBootstrapStartResult wRes) == Il2CppVrBootstrapStatus.Disabled &&
                            wRes.Status == Il2CppVrBootstrapStatus.Disabled && boot.Orchestrator == null,
                        $"{label}: disabled env warmup failed");
                    Il2CppVrBootstrapOptions disabledOpts = default;
                    disabledOpts.PluginDirectory = pluginDir;
                    Require(boot.TryStart(in disabledOpts, in initReq, out _) == Il2CppVrBootstrapStatus.Disabled,
                        $"{label}: disabled options warmup failed");

                    long allocBeforeEnv = GC.GetAllocatedBytesForCurrentThread();
                    Il2CppVrBootstrapStatus envSt = boot.TryStartFromEnvironment(pluginDir, in initReq, out _);
                    long allocDeltaEnv = GC.GetAllocatedBytesForCurrentThread() - allocBeforeEnv;
                    Require(envSt == Il2CppVrBootstrapStatus.Disabled && allocDeltaEnv == 0L,
                        $"{label}: disabled TryStartFromEnvironment allocated {allocDeltaEnv} B");

                    long allocBeforeOpts = GC.GetAllocatedBytesForCurrentThread();
                    Il2CppVrBootstrapStatus optsSt = boot.TryStart(in disabledOpts, in initReq, out _);
                    long allocDeltaOpts = GC.GetAllocatedBytesForCurrentThread() - allocBeforeOpts;
                    Require(optsSt == Il2CppVrBootstrapStatus.Disabled && allocDeltaOpts == 0L,
                        $"{label}: disabled TryStart allocated {allocDeltaOpts} B");
                }

                // 2. Missing-DLL validation + corrupt-DLL load rollback (prove zero leaked native DLLs by deleting temp dir!).
                string tempDir = Path.Combine(pluginDir, "boot-rollback-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                try
                {
                    File.Copy(stereoDll, Path.Combine(tempDir, Il2CppVrRuntimeBootstrap.StereoDllFileName));
                    File.Copy(canvasInputDll, Path.Combine(tempDir, Il2CppVrRuntimeBootstrap.CanvasInputDllFileName));
                    File.Copy(cameraRigDll, Path.Combine(tempDir, Il2CppVrRuntimeBootstrap.CameraRigDllFileName));
                    File.Copy(sceneDiscoveryDll, Path.Combine(tempDir, Il2CppVrRuntimeBootstrap.SceneDiscoveryDllFileName));
                    // Omit DepthTexture DLL -> must fail BEFORE loading any DLL.
                    Il2CppVrBootstrapOptions missingOpts = new Il2CppVrBootstrapOptions
                    {
                        PluginDirectory = tempDir,
                        EnableStereo = true,
                        EnableCanvasInput = true,
                        EnableCameraRig = true,
                        EnableSceneDiscovery = true,
                        EnableDepthTexture = true,
                    };
                    using (var boot = new Il2CppVrRuntimeBootstrap())
                    {
                        Require(boot.TryStart(in missingOpts, in initReq, out Il2CppVrBootstrapStartResult res) == Il2CppVrBootstrapStatus.MissingNativeDll &&
                                res.FailedSubsystem == Il2CppVrSubsystemMask.DepthTexture &&
                                !boot.IsStarted && boot.Orchestrator == null,
                            $"{label}: missing 5th DLL must fail closed with MissingNativeDll");
                    }

                    // Write invalid bytes as 5th DLL -> 4 prior DLLs load, 5th fails -> rollback MUST free all 4 handles!
                    File.WriteAllBytes(Path.Combine(tempDir, Il2CppVrRuntimeBootstrap.DepthTextureDllFileName), new byte[] { 0x4D, 0x5A, 0x00, 0x00 });
                    using (var boot = new Il2CppVrRuntimeBootstrap())
                    {
                        Require(boot.TryStart(in missingOpts, in initReq, out Il2CppVrBootstrapStartResult res) == Il2CppVrBootstrapStatus.DllLoadFailed &&
                                !boot.IsStarted && boot.Orchestrator == null && !boot.RetainedNativeLibraryOnDispose,
                            $"{label}: corrupt 5th DLL must fail closed with DllLoadFailed and 0 leaked handles");
                    }
                }
                finally
                {
                    // On Windows, Directory.Delete fails with IOException/UnauthorizedAccessException if ANY DLL handle leaked!
                    Directory.Delete(tempDir, recursive: true);
                }

                // 3. Init-time transactional rollback (all 5 real DLLs present, 5th subsystem stripped -> unloads all 5 DLLs!).
                stereoMock.ResetAll(0u);
                ciMock.ResetAll(0u);
                rigMock.ResetState(0u);
                sceneMock.ResetState(0u);
                depthMock.ResetState(kDepthStripAll);
                string tempInitDir = Path.Combine(pluginDir, "boot-init-rollback-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempInitDir);
                try
                {
                    File.Copy(stereoDll, Path.Combine(tempInitDir, Il2CppVrRuntimeBootstrap.StereoDllFileName));
                    File.Copy(canvasInputDll, Path.Combine(tempInitDir, Il2CppVrRuntimeBootstrap.CanvasInputDllFileName));
                    File.Copy(cameraRigDll, Path.Combine(tempInitDir, Il2CppVrRuntimeBootstrap.CameraRigDllFileName));
                    File.Copy(sceneDiscoveryDll, Path.Combine(tempInitDir, Il2CppVrRuntimeBootstrap.SceneDiscoveryDllFileName));
                    File.Copy(depthTextureDll, Path.Combine(tempInitDir, Il2CppVrRuntimeBootstrap.DepthTextureDllFileName));

                    Il2CppVrBootstrapOptions all5Opts = new Il2CppVrBootstrapOptions
                    {
                        PluginDirectory = tempInitDir,
                        EnableStereo = true,
                        EnableCanvasInput = true,
                        EnableCameraRig = true,
                        EnableSceneDiscovery = true,
                        EnableDepthTexture = true,
                    };
                    using (var boot = new Il2CppVrRuntimeBootstrap())
                    {
                        Require(boot.TryStart(in all5Opts, in initReq, out Il2CppVrBootstrapStartResult res) == Il2CppVrBootstrapStatus.InitializeFailed &&
                                res.FailedSubsystem == Il2CppVrSubsystemMask.DepthTexture &&
                                res.HasInitResult && !boot.IsStarted && boot.Orchestrator == null &&
                                !boot.RetainedNativeLibraryOnDispose,
                            $"{label}: init rollback must unload all 5 native libraries cleanly");
                    }
                }
                finally
                {
                    // Deleting the directory proves all 5 loaded native DLLs were freed on init failure!
                    Directory.Delete(tempInitDir, recursive: true);
                }

                // 4. Full 5-DLL env-var startup + 1,000-frame 0 B steady-state loop + clean Shutdown!
                stereoMock.ResetAll(0u);
                ciMock.ResetAll(0u);
                rigMock.ResetState(0u);
                sceneMock.ResetState(0u);
                depthMock.ResetState(0u);
                Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableStereo, "1");
                Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableCanvasInput, "1");
                Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableCameraRig, "1");
                Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableSceneDiscovery, "1");
                Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableDepthTexture, "1");

                using (var boot = new Il2CppVrRuntimeBootstrap())
                {
                    Require(boot.TryStartFromEnvironment(pluginDir, in initReq, out Il2CppVrBootstrapStartResult startRes) == Il2CppVrBootstrapStatus.Ok &&
                            startRes.EnabledSubsystems == Il2CppVrSubsystemMask.All &&
                            boot.IsStarted && boot.Orchestrator != null,
                        $"{label}: full 5-DLL env startup failed");

                    Il2CppVrSessionOrchestrator orch = boot.Orchestrator;
                    IntPtr rigRoot = rigMock.GetRigRoot();
                    IntPtr depthCam = depthMock.GetMainCamera();
                    UgevrIl2CppRigPoseNative vrPose = MakePose(1.0f, 1.7f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f);
                    Il2CppStereoSessionFrameRequest frameReq = MakeFrameRequest(1280, 720);

                    Require(orch.ConfigureDepthTextureMode(depthCam, UgevrIl2CppDepthModeFlags.Depth | UgevrIl2CppDepthModeFlags.MotionVectors, false, out _) == Il2CppVrSessionStatus.Ok,
                        $"{label}: bootstrap depth config failed");
                    Require(orch.PollSceneAndTransition(out _) == Il2CppVrSessionStatus.Ok, $"{label}: bootstrap baseline scene poll failed");

                    for (int w = 0; w < 5; w++)
                    {
                        Require(orch.PollSceneAndTransition(out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot warmup scene");
                        Require(orch.QueryGlobalDepthTextures(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot warmup depth");
                        Require(orch.WriteWorldPose(rigRoot, in vrPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot warmup rig");
                        Require(orch.GetAxisRaw("Horizontal", out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot warmup input");
                        Require(orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult wr) == Il2CppVrSessionStatus.Ok,
                            $"{label}: boot warmup stereo");
                        Require(orch.RetireFrameLease(wr.LeaseToken, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot warmup retire");
                        Require(boot.ReadDiagnostics(out _) == Il2CppVrBootstrapStatus.Ok, $"{label}: boot warmup diag");
                    }

                    long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < 1000; i++)
                    {
                        if (orch.PollSceneAndTransition(out _) != Il2CppVrSessionStatus.Ok ||
                            orch.QueryGlobalDepthTextures(out _, out _) != Il2CppVrSessionStatus.Ok ||
                            orch.WriteWorldPose(rigRoot, in vrPose, out _) != Il2CppVrSessionStatus.Ok ||
                            orch.GetAxisRaw("Horizontal", out _, out _) != Il2CppVrSessionStatus.Ok ||
                            orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult fr) != Il2CppVrSessionStatus.Ok ||
                            orch.RetireFrameLease(fr.LeaseToken, out _) != Il2CppVrSessionStatus.Ok ||
                            boot.ReadDiagnostics(out Il2CppVrBootstrapDiagnostics bd) != Il2CppVrBootstrapStatus.Ok ||
                            !bd.Started || !bd.HasSessionDiagnostics)
                        {
                            throw new InvalidOperationException($"{label}: bootstrap 1000-frame loop failed at {i}");
                        }
                    }
                    long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                    Require(allocDelta == 0L, $"{label}: bootstrap 1000-frame 5-DLL loop allocated {allocDelta} B");

                    Require(boot.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrBootstrapStatus.Ok &&
                            shutRes.AllSubsystemsShutdown && !boot.IsStarted && boot.Orchestrator == null,
                        $"{label}: bootstrap clean Shutdown failed");
                }

                // 5. Deferred Dispose() recovery through bootstrap with active GPU lease + 3 rejected restores!
                stereoMock.ResetAll(0u);
                ciMock.ResetAll(0u);
                rigMock.ResetState(0u);
                sceneMock.ResetState(0u);
                depthMock.ResetState(0u);
                {
                    var boot = new Il2CppVrRuntimeBootstrap();
                    Require(boot.TryStartFromEnvironment(pluginDir, in initReq, out _) == Il2CppVrBootstrapStatus.Ok,
                        $"{label}: bootstrap deferred dispose start failed");
                    Il2CppVrSessionOrchestrator orch = boot.Orchestrator;

                    IntPtr hud = ciMock.GetOverlayHud();
                    IntPtr uiCam = ciMock.GetUiCam();
                    IntPtr rigRoot = rigMock.GetRigRoot();
                    IntPtr depthCam = depthMock.GetMainCamera();
                    Il2CppStereoSessionFrameRequest frameReq = MakeFrameRequest(1280, 720);
                    UgevrIl2CppRigPoseNative vrPose = MakePose(2.0f, 1.5f, 0.5f, 0.0f, 0.0f, 0.0f, 1.0f);

                    Require(orch.AdaptOverlayCanvas(hud, uiCam, 2.0f, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot adapt failed");
                    Require(orch.WriteWorldPose(rigRoot, in vrPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot write rig failed");
                    Require(orch.ConfigureDepthTextureMode(depthCam, UgevrIl2CppDepthModeFlags.Depth, false, out _) == Il2CppVrSessionStatus.Ok,
                        $"{label}: boot depth cfg failed");
                    Require(orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult fr) == Il2CppVrSessionStatus.Ok,
                        $"{label}: boot render failed");

                    ciMock.SetFlags(kCanvasRejectRestoreRenderMode);
                    rigMock.SetFlags(kRigRejectRestoreWrite);
                    depthMock.SetFlags(kDepthRejectRestoreWriteOnly);

                    boot.Dispose();
                    Require(boot.IsDisposePending && !boot.IsDisposed && boot.RetainedNativeLibraryOnDispose && boot.Orchestrator != null,
                        $"{label}: bootstrap Dispose must defer while lease + 3 restores remain blocked");

                    ciMock.SetFlags(0u);
                    rigMock.SetFlags(0u);
                    depthMock.SetFlags(0u);
                    Require(boot.Orchestrator.RetireFrameLease(fr.LeaseToken, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot retire failed");
                    Require(boot.Orchestrator.RestoreAllCanvases(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot restore canvases failed");
                    Require(boot.Orchestrator.RestoreAllMounts(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot restore mounts failed");
                    Require(boot.Orchestrator.RestoreAllDepthCameras(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: boot restore depth failed");

                    Require(boot.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrBootstrapStatus.Ok &&
                            shutRes.AllSubsystemsShutdown && boot.IsDisposed && !boot.RetainedNativeLibraryOnDispose &&
                            boot.Orchestrator == null,
                        $"{label}: bootstrap deferred Dispose final Shutdown failed");
                }
                Require(stereoMock.LiveGpuResources() == 0u && stereoMock.RtGcHandles() == 0u &&
                        ciMock.ActiveGcHandles() == 0u && rigMock.ActiveGcHandles() == 0u && depthMock.ActiveGcHandles() == 0u,
                    $"{label}: bootstrap deferred Dispose leaked handles");

                // 6. Non-owner Dispose() custody on bootstrap.
                stereoMock.ResetAll(0u);
                ciMock.ResetAll(0u);
                rigMock.ResetState(0u);
                sceneMock.ResetState(0u);
                depthMock.ResetState(0u);
                {
                    var boot = new Il2CppVrRuntimeBootstrap();
                    Require(boot.TryStartFromEnvironment(pluginDir, in initReq, out _) == Il2CppVrBootstrapStatus.Ok,
                        $"{label}: bootstrap non-owner start failed");
                    var bgDispose = new Thread(() => boot.Dispose());
                    bgDispose.Start();
                    bgDispose.Join();

                    Require(boot.IsDisposePending && !boot.IsDisposed && boot.RetainedNativeLibraryOnDispose,
                        $"{label}: bootstrap non-owner Dispose must defer cleanly");
                    Require(boot.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrBootstrapStatus.Ok &&
                            shutRes.AllSubsystemsShutdown && boot.IsDisposed && !boot.RetainedNativeLibraryOnDispose,
                        $"{label}: bootstrap owner Shutdown after non-owner Dispose failed");
                }

                // 7. Reentrant Dispose() from a synchronous restore callback during bootstrap.Shutdown() AND bootstrap.Dispose():
                //    must defer same-thread disposal without deadlocking and finish cleanup cleanly!
                stereoMock.ResetAll(0u);
                ciMock.ResetAll(0u);
                rigMock.ResetState(0u);
                sceneMock.ResetState(0u);
                depthMock.ResetState(0u);
                {
                    var boot = new Il2CppVrRuntimeBootstrap();
                    Require(boot.TryStartFromEnvironment(pluginDir, in initReq, out _) == Il2CppVrBootstrapStatus.Ok,
                        $"{label}: bootstrap reentrant shutdown-callback start failed");
                    IntPtr depthCam = depthMock.GetMainCamera();
                    Require(boot.Orchestrator.ConfigureDepthTextureMode(depthCam, UgevrIl2CppDepthModeFlags.Depth, false, out _) == Il2CppVrSessionStatus.Ok,
                        $"{label}: bootstrap reentrant shutdown-callback depth config failed");

                    s_activeCallbackBootstrap = boot;
                    s_bootstrapCallbackInvoked = false;
                    s_bootstrapCallbackSawBusyShutdown = false;
                    s_bootstrapCallbackSawPendingDispose = false;
                    delegate* unmanaged[Cdecl]<void> reenterHook = &BootstrapShutdownRestoreReentrantDisposeCallback;
                    depthMock.SetReentrancyHook((IntPtr)reenterHook);

                    Il2CppVrBootstrapStatus shutSt = boot.Shutdown(out Il2CppVrShutdownResult shutRes);
                    depthMock.SetReentrancyHook(IntPtr.Zero);
                    s_activeCallbackBootstrap = null;

                    Require(shutSt == Il2CppVrBootstrapStatus.Ok && shutRes.AllSubsystemsShutdown,
                        $"{label}: bootstrap Shutdown with reentrant Dispose callback failed");
                    Require(s_bootstrapCallbackInvoked && s_bootstrapCallbackSawBusyShutdown && s_bootstrapCallbackSawPendingDispose,
                        $"{label}: bootstrap Shutdown callback must observe Busy + deferred DisposePending without deadlocking");
                    Require(boot.IsDisposed && !boot.RetainedNativeLibraryOnDispose && boot.Orchestrator == null &&
                            depthMock.ActiveGcHandles() == 0u,
                        $"{label}: bootstrap Shutdown with reentrant Dispose callback must complete full cleanup");
                }

                stereoMock.ResetAll(0u);
                ciMock.ResetAll(0u);
                rigMock.ResetState(0u);
                sceneMock.ResetState(0u);
                depthMock.ResetState(0u);
                {
                    var boot = new Il2CppVrRuntimeBootstrap();
                    Require(boot.TryStartFromEnvironment(pluginDir, in initReq, out _) == Il2CppVrBootstrapStatus.Ok,
                        $"{label}: bootstrap reentrant dispose-callback start failed");
                    IntPtr depthCam = depthMock.GetMainCamera();
                    Require(boot.Orchestrator.ConfigureDepthTextureMode(depthCam, UgevrIl2CppDepthModeFlags.Depth, false, out _) == Il2CppVrSessionStatus.Ok,
                        $"{label}: bootstrap reentrant dispose-callback depth config failed");

                    s_activeCallbackBootstrap = boot;
                    s_bootstrapCallbackInvoked = false;
                    s_bootstrapCallbackSawBusyShutdown = false;
                    s_bootstrapCallbackSawPendingDispose = false;
                    delegate* unmanaged[Cdecl]<void> reenterHook = &BootstrapShutdownRestoreReentrantDisposeCallback;
                    depthMock.SetReentrancyHook((IntPtr)reenterHook);

                    boot.Dispose();
                    depthMock.SetReentrancyHook(IntPtr.Zero);
                    s_activeCallbackBootstrap = null;

                    Require(s_bootstrapCallbackInvoked && s_bootstrapCallbackSawBusyShutdown && s_bootstrapCallbackSawPendingDispose,
                        $"{label}: bootstrap Dispose callback must observe Busy + deferred DisposePending without deadlocking");
                    Require(boot.IsDisposed && !boot.RetainedNativeLibraryOnDispose && boot.Orchestrator == null &&
                            depthMock.ActiveGcHandles() == 0u,
                        $"{label}: bootstrap Dispose with reentrant Dispose callback must complete full cleanup");
                }

                // 8. Reentrant Dispose() from a synchronous startup callback during bootstrap.TryStart():
                //    must defer without deadlocking, resolve disposal BEFORE returning, return Disposed (never Ok!),
                //    and unload all 5 native DLLs cleanly (verified by Directory.Delete).
                stereoMock.ResetAll(0u);
                ciMock.ResetAll(0u);
                rigMock.ResetState(0u);
                sceneMock.ResetState(0u);
                depthMock.ResetState(0u);
                string tempStartDisposeDir = Path.Combine(pluginDir, "boot-start-dispose-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempStartDisposeDir);
                try
                {
                    File.Copy(stereoDll, Path.Combine(tempStartDisposeDir, Il2CppVrRuntimeBootstrap.StereoDllFileName));
                    File.Copy(canvasInputDll, Path.Combine(tempStartDisposeDir, Il2CppVrRuntimeBootstrap.CanvasInputDllFileName));
                    File.Copy(cameraRigDll, Path.Combine(tempStartDisposeDir, Il2CppVrRuntimeBootstrap.CameraRigDllFileName));
                    File.Copy(sceneDiscoveryDll, Path.Combine(tempStartDisposeDir, Il2CppVrRuntimeBootstrap.SceneDiscoveryDllFileName));
                    File.Copy(depthTextureDll, Path.Combine(tempStartDisposeDir, Il2CppVrRuntimeBootstrap.DepthTextureDllFileName));

                    Il2CppVrBootstrapOptions startOpts = new Il2CppVrBootstrapOptions
                    {
                        PluginDirectory = tempStartDisposeDir,
                        EnableStereo = true,
                        EnableCanvasInput = true,
                        EnableCameraRig = true,
                        EnableSceneDiscovery = true,
                        EnableDepthTexture = true,
                    };
                    var boot = new Il2CppVrRuntimeBootstrap();
                    s_activeCallbackBootstrap = boot;
                    s_bootstrapStartupCallbackInvoked = false;
                    s_bootstrapStartupCallbackSawBusyStart = false;
                    s_bootstrapStartupCallbackSawPendingDispose = false;
                    s_bootstrapStartupCallbackOptions = startOpts;
                    s_bootstrapStartupCallbackInitReq = initReq;
                    delegate* unmanaged[Cdecl]<void> startDisposeHook = &BootstrapStartupReentrantDisposeCallback;
                    depthMock.SetReentrancyHook((IntPtr)startDisposeHook);

                    Il2CppVrBootstrapStatus startSt = boot.TryStart(in startOpts, in initReq, out Il2CppVrBootstrapStartResult startRes);
                    depthMock.SetReentrancyHook(IntPtr.Zero);
                    s_activeCallbackBootstrap = null;

                    Require(startSt == Il2CppVrBootstrapStatus.Disposed && startRes.Status == Il2CppVrBootstrapStatus.Disposed,
                        $"{label}: TryStart with reentrant Dispose callback must return Disposed (never Ok)");
                    Require(s_bootstrapStartupCallbackInvoked && s_bootstrapStartupCallbackSawBusyStart &&
                            s_bootstrapStartupCallbackSawPendingDispose,
                        $"{label}: TryStart callback must observe Busy + deferred DisposePending without deadlocking");
                    Require(boot.IsDisposed && !boot.IsStarted && boot.Orchestrator == null &&
                            !boot.RetainedNativeLibraryOnDispose && depthMock.ActiveGcHandles() == 0u,
                        $"{label}: TryStart with reentrant Dispose callback must finish disposal cleanly");
                }
                finally
                {
                    Directory.Delete(tempStartDisposeDir, recursive: true);
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableStereo, prevStereo);
                Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableCanvasInput, prevCi);
                Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableCameraRig, prevRig);
                Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableSceneDiscovery, prevScene);
                Environment.SetEnvironmentVariable(Il2CppVrRuntimeBootstrap.EnvEnableDepthTexture, prevDepth);
            }

            Console.WriteLine($"Il2CppVrRuntimeBootstrap 5-DLL live P/Invoke suite passed ({label}, 1000-frame 0 B allocs)");
        }

        static int Main(string[] args)
        {
            if (args.Length < 15)
            {
                Console.Error.WriteLine(
                    "Usage: Il2CppVrSession.exe <stereoDll> <ciDll> <rigDll> <sceneDll> <depthDll> " +
                    "<stereoMock2021> <ciMock2021> <rigMock2021> <sceneMock2021> <depthMock2021> " +
                    "<stereoMock6000> <ciMock6000> <rigMock6000> <sceneMock6000> <depthMock6000>");
                return 2;
            }

            try
            {
                RunSuite(args[0], args[1], args[2], args[3], args[4],
                         args[5], args[6], args[7], args[8], args[9], isUnity6000: false);
                RunSuite(args[0], args[1], args[2], args[3], args[4],
                         args[10], args[11], args[12], args[13], args[14], isUnity6000: true);
                RunBootstrapSuite(args[0], args[1], args[2], args[3], args[4],
                                  args[5], args[6], args[7], args[8], args[9], isUnity6000: false);
                RunBootstrapSuite(args[0], args[1], args[2], args[3], args[4],
                                  args[10], args[11], args[12], args[13], args[14], isUnity6000: true);
                Console.WriteLine("All Il2CppVrSessionOrchestrator + Il2CppVrRuntimeBootstrap 5-DLL live C#->C++ tests passed (Direct 2018-2023 + Unity 6000 _Injected)");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                return 1;
            }
        }
    }
}
