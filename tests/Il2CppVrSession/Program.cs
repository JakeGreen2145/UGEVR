using System;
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
        const uint kRigStripAll = 1u << 0;
        const uint kRigRejectRestoreWrite = 1u << 2;

        static Il2CppVrSessionOrchestrator s_activeCallbackOrch;
        static IntPtr s_callbackRigMount;
        static bool s_callbackInvoked;
        static bool s_callbackSawAllBusy;
        static bool s_callbackTriggerDispose;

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
                s_callbackSawAllBusy = b1 && b2 && b3 && b4 && b5 && b6;

                if (s_callbackTriggerDispose)
                {
                    orch.Dispose();
                }
            }
            // Fail after attempting GPU submission to force partial-render lease retention.
            return (int)Il2CppStatus.AbiMismatch;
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

        static Il2CppVrSessionInitRequest MakeInitRequest(
            StereoMockDll stereoMock,
            CanvasInputMockDll ciMock,
            RigMockDll rigMock,
            bool isUnity6000,
            IntPtr fallbacks = default)
        {
            Il2CppVrSessionInitRequest req = default;
            req.StereoGameAssemblyModule = stereoMock.Handle;
            req.CanvasInputGameAssemblyModule = ciMock != null ? ciMock.Handle : IntPtr.Zero;
            req.CameraRigGameAssemblyModule = rigMock != null ? rigMock.Handle : IntPtr.Zero;
            req.StereoFallbacks = fallbacks;
            req.StereoMarshalObject = isUnity6000 ? stereoMock.MarshalNativeToManaged : IntPtr.Zero;
            req.CanvasInputMarshalObject = (isUnity6000 && ciMock != null) ? ciMock.MarshalNativeToManaged : IntPtr.Zero;
            req.CameraRigAbiOverride = UgevrIl2CppRigAbiMode.Auto;
            return req;
        }

        static void RunSuite(
            string stereoDll,
            string canvasInputDll,
            string cameraRigDll,
            string stereoMockPath,
            string canvasInputMockPath,
            string rigMockPath,
            bool isUnity6000)
        {
            string label = isUnity6000 ? "Unity6000_Injected" : "Direct2018To2023";
            using var stereoMock = new StereoMockDll(stereoMockPath);
            using var ciMock = new CanvasInputMockDll(canvasInputMockPath);
            using var rigMock = new RigMockDll(rigMockPath);

            // 1. Stereo-only mode (optional CanvasInput & CameraRig omitted).
            stereoMock.ResetAll(0u);
            using (var orch = new Il2CppVrSessionOrchestrator(stereoDll))
            {
                Require(!orch.HasCanvasInput && !orch.HasCameraRig, $"{label}: stereo-only optional flags");
                Require(orch.StereoAbiVersion == Il2CppStereoRuntimeClient.ExpectedAbiVersion, $"{label}: stereo ABI");
                Require(orch.CanvasInputAbiVersion == 0u && orch.CameraRigAbiVersion == 0u, $"{label}: optional ABI 0");

                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoMock, null, null, isUnity6000);
                Require(orch.Initialize(in initReq, out Il2CppVrSessionInitResult initRes) == Il2CppVrSessionStatus.Ok,
                    $"{label}: stereo-only init failed");
                Require(!initRes.HasCanvasInput && !initRes.HasCameraRig, $"{label}: stereo-only init flags");

                // Optional subsystems must fail closed with SubsystemUnavailable.
                Require(orch.GetKeyInt(32, out _, out _) == Il2CppVrSessionStatus.SubsystemUnavailable,
                    $"{label}: canvasInput unavailable");
                Require(orch.ReadWorldPose(new IntPtr(0x1000), out _, out _) == Il2CppVrSessionStatus.SubsystemUnavailable,
                    $"{label}: cameraRig unavailable");

                Il2CppStereoSessionFrameRequest frameReq = MakeFrameRequest(1280, 720);
                Require(orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult frameRes) == Il2CppVrSessionStatus.Ok,
                    $"{label}: stereo-only render failed");
                Require(frameRes.RequiresLeaseRetirement && frameRes.LeaseToken != 0ul, $"{label}: stereo-only lease");
                Require(orch.RetireFrameLease(frameRes.LeaseToken, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: stereo-only retire failed");

                Require(orch.OnSceneTransition(out Il2CppVrSceneTransitionResult transRes) == Il2CppVrSessionStatus.Ok,
                    $"{label}: stereo-only scene transition failed");
                Require(!transRes.CanvasInputAttempted && !transRes.CameraRigAttempted,
                    $"{label}: stereo-only transition should not attempt optional subsystems");

                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: stereo-only shutdown failed");
            }
            Require(stereoMock.LiveGpuResources() == 0u && stereoMock.RtGcHandles() == 0u,
                $"{label}: stereo-only leaked GPU/GC resources");

            // 2. Transactional startup rollback when 3rd subsystem (CameraRig) fails init.
            stereoMock.ResetAll(0u);
            ciMock.ResetAll(0u);
            rigMock.ResetState(kRigStripAll);
            using (var orch = new Il2CppVrSessionOrchestrator(stereoDll, canvasInputDll, cameraRigDll))
            {
                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoMock, ciMock, rigMock, isUnity6000);
                Il2CppVrSessionStatus initSt = orch.Initialize(in initReq, out Il2CppVrSessionInitResult initRes);
                Require(initSt == Il2CppVrSessionStatus.SubsystemFailed, $"{label}: expected SubsystemFailed on stripped rig");
                Require(initRes.StereoStatus == UgevrIl2CppAbiStatus.Ok &&
                        initRes.CanvasInputStatus == UgevrIl2CppCIStatus.Ok &&
                        initRes.CameraRigStatus == UgevrIl2CppRigStatus.MissingCapabilities,
                    $"{label}: unexpected rollback statuses");
                Require(orch.ReadDiagnostics(out Il2CppVrSessionDiagnostics diag) == Il2CppVrSessionStatus.Ok && !diag.Initialized,
                    $"{label}: orchestrator must remain uninitialized after rollback");

                // Unstrip rig and re-initialize cleanly on the same orchestrator.
                rigMock.ResetState(0u);
                Require(orch.Initialize(in initReq, out initRes) == Il2CppVrSessionStatus.Ok,
                    $"{label}: re-init after rollback failed");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: shutdown after re-init failed");
            }
            Require(stereoMock.LiveGpuResources() == 0u && stereoMock.RtGcHandles() == 0u &&
                    ciMock.ActiveGcHandles() == 0u && rigMock.ActiveGcHandles() == 0u,
                $"{label}: rollback leaked resources");

            // 3. Full VR+UI+6DOF operation + coordinated scene transitions + wrong-thread + 1,000-frame 0 B allocs.
            stereoMock.ResetAll(0u);
            ciMock.ResetAll(0u);
            rigMock.ResetState(0u);
            using (var orch = new Il2CppVrSessionOrchestrator(stereoDll, canvasInputDll, cameraRigDll))
            {
                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoMock, ciMock, rigMock, isUnity6000);
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: full init failed");

                IntPtr hud = ciMock.GetOverlayHud();
                IntPtr uiCam = ciMock.GetUiCam();
                IntPtr rigRoot = rigMock.GetRigRoot();
                IntPtr leftHand = rigMock.GetLeftHand();

                // Adapt overlay canvas + verify inspection.
                Require(orch.AdaptOverlayCanvas(hud, uiCam, 1.75f, out UgevrIl2CppCIStatus ciSt) == Il2CppVrSessionStatus.Ok &&
                        ciSt == UgevrIl2CppCIStatus.Ok, $"{label}: adapt canvas failed");
                Require(orch.InspectCanvas(hud, out UgevrIl2CppCICanvasInfoNative cInfo, out _) == Il2CppVrSessionStatus.Ok &&
                        cInfo.RenderMode == 1 && cInfo.WorldCameraManaged == uiCam && Near(cInfo.PlaneDistance, 1.75f),
                    $"{label}: inspect adapted canvas mismatch");

                // Write 6DOF rig world & local poses.
                UgevrIl2CppRigPoseNative origRoot;
                Require(orch.ReadWorldPose(rigRoot, out origRoot, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: read orig root pose failed");
                UgevrIl2CppRigPoseNative vrRootPose = MakePose(1.5f, 1.7f, -0.4f, 0.0f, 0.70710678f, 0.0f, 0.70710678f);
                Require(orch.WriteWorldPose(rigRoot, in vrRootPose, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: write root pose failed");
                UgevrIl2CppRigPoseNative vrHandPose = MakePose(-0.25f, 1.2f, 0.35f, 0.0f, 0.0f, 0.0f, 1.0f);
                Require(orch.WriteLocalPose(leftHand, in vrHandPose, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: write left hand pose failed");

                // Legacy input reads.
                Require(orch.GetAxisRaw("Horizontal", out float horiz, out _) == Il2CppVrSessionStatus.Ok && Near(horiz, 0.6f),
                    $"{label}: GetAxisRaw Horizontal mismatch");
                Require(orch.GetKeyInt(32, out bool keyDown, out _) == Il2CppVrSessionStatus.Ok && keyDown,
                    $"{label}: GetKeyInt 32 mismatch");
                Require(orch.GetMouseButton(0, out bool mouseDown, out _) == Il2CppVrSessionStatus.Ok && mouseDown,
                    $"{label}: GetMouseButton 0 mismatch");
                Require(orch.GetMousePosition(out UgevrIl2CppCIVec3Native mousePos, out _) == Il2CppVrSessionStatus.Ok &&
                        Near(mousePos.X, 640.0f) && Near(mousePos.Y, 360.0f), $"{label}: GetMousePosition mismatch");
                Require(orch.ProbeJoystickCount(out uint joyCount, out _) == Il2CppVrSessionStatus.Ok && joyCount == 3u,
                    $"{label}: ProbeJoystickCount mismatch");

                // Stereo render + overlapping frame refusal + SRP swap tracking.
                Il2CppStereoSessionFrameRequest frameReq = MakeFrameRequest(1280, 720);
                Require(orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult f1) == Il2CppVrSessionStatus.Ok &&
                        f1.RequiresLeaseRetirement && f1.LeaseToken != 0ul, $"{label}: frame 1 render failed");
                Require(orch.RenderStereoFrame(in frameReq, out _) == Il2CppVrSessionStatus.InFlightLeaseActive,
                    $"{label}: overlapping stereo frame must be rejected");
                Require(orch.RetireFrameLease(f1.LeaseToken, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: retire frame 1 failed");

                stereoMock.SetSrpMode(2); // Swap SRP pipeline.
                Require(orch.PollSrp(out UgevrIl2CppSrpInfoNative srpInfo, out bool srpSwapped, out _) == Il2CppVrSessionStatus.Ok &&
                        srpSwapped && srpInfo.SrpKind == UgevrIl2CppSrpKind.HDRP,
                    $"{label}: SRP swap detection failed");

                // Coordinated OnSceneTransition with canvas restore rejected -> rig MUST still restore,
                // status MUST be PartialFailure, and canvas custody MUST be preserved for retry.
                ciMock.SetFlags(kCanvasRejectRestoreRenderMode);
                Il2CppVrSessionStatus transSt = orch.OnSceneTransition(out Il2CppVrSceneTransitionResult transRes);
                Require(transSt == Il2CppVrSessionStatus.PartialFailure, $"{label}: expected PartialFailure on canvas reject");
                Require(transRes.CanvasInputAttempted && transRes.CanvasInputStatus == UgevrIl2CppCIStatus.MutationVerificationFailed,
                    $"{label}: expected canvas MutationVerificationFailed");
                Require(transRes.CameraRigAttempted && transRes.CameraRigStatus == UgevrIl2CppRigStatus.Ok &&
                        transRes.RigRestoreSummary.RestoredCount == 2u,
                    $"{label}: rig mounts must still restore when canvas restore fails");

                Require(orch.ReadWorldPose(rigRoot, out UgevrIl2CppRigPoseNative restoredRoot, out _) == Il2CppVrSessionStatus.Ok &&
                        Near(restoredRoot.PosX, origRoot.PosX) && Near(restoredRoot.PosY, origRoot.PosY),
                    $"{label}: root pose not restored after partial scene transition");

                // Clear reject flag and retry OnSceneTransition -> full Ok.
                ciMock.SetFlags(0u);
                Require(orch.OnSceneTransition(out transRes) == Il2CppVrSessionStatus.Ok &&
                        transRes.CanvasInputStatus == UgevrIl2CppCIStatus.Ok &&
                        transRes.CanvasRestoreSummary.RestoredCount == 1u,
                    $"{label}: retry OnSceneTransition failed");
                Require(orch.InspectCanvas(hud, out cInfo, out _) == Il2CppVrSessionStatus.Ok && cInfo.RenderMode == 0,
                    $"{label}: canvas not restored after retry");

                // Wrong-thread enforcement + concurrent ReadDiagnostics.
                Il2CppVrSessionStatus wtRender = Il2CppVrSessionStatus.Ok;
                Il2CppVrSessionStatus wtInput = Il2CppVrSessionStatus.Ok;
                Il2CppVrSessionStatus wtRig = Il2CppVrSessionStatus.Ok;
                Il2CppVrSessionStatus wtTrans = Il2CppVrSessionStatus.Ok;
                Il2CppVrSessionStatus wtShut = Il2CppVrSessionStatus.Ok;
                Il2CppVrSessionStatus bgDiagSt = Il2CppVrSessionStatus.Busy;
                Il2CppVrSessionDiagnostics bgDiag = default;
                var bg = new Thread(() =>
                {
                    wtRender = orch.RenderStereoFrame(in frameReq, out _);
                    wtInput = orch.GetKeyInt(32, out _, out _);
                    wtRig = orch.ReadWorldPose(rigRoot, out _, out _);
                    wtTrans = orch.OnSceneTransition(out _);
                    wtShut = orch.Shutdown(out _);
                    bgDiagSt = orch.ReadDiagnostics(out bgDiag);
                });
                bg.Start();
                bg.Join();
                Require(wtRender == Il2CppVrSessionStatus.WrongThread &&
                        wtInput == Il2CppVrSessionStatus.WrongThread &&
                        wtRig == Il2CppVrSessionStatus.WrongThread &&
                        wtTrans == Il2CppVrSessionStatus.WrongThread &&
                        wtShut == Il2CppVrSessionStatus.WrongThread,
                    $"{label}: wrong-thread enforcement failed");
                Require(bgDiagSt == Il2CppVrSessionStatus.Ok && bgDiag.Initialized &&
                        bgDiag.HasStereoDiagnostics && bgDiag.HasCanvasInputDiagnostics && bgDiag.HasCameraRigDiagnostics,
                    $"{label}: concurrent ReadDiagnostics failed");

                // 1,000-frame 0 B steady-state managed allocation test across ALL 3 subsystems.
                const string axisHoriz = "Horizontal";
                frameReq.PollSrpThisFrame = true;
                // Warmup pass so JIT & axis cache are primed.
                for (int w = 0; w < 5; w++)
                {
                    Require(orch.ReadWorldPose(rigRoot, out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup read");
                    Require(orch.WriteWorldPose(rigRoot, in vrRootPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup write");
                    Require(orch.GetAxisRaw(axisHoriz, out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup axis");
                    Require(orch.GetKeyInt(32, out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup key");
                    Require(orch.GetMousePosition(out _, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup mouse");
                    Require(orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult wr) == Il2CppVrSessionStatus.Ok,
                        $"{label}: warmup render");
                    Require(orch.RetireFrameLease(wr.LeaseToken, out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup retire");
                    Require(orch.ReadDiagnostics(out _) == Il2CppVrSessionStatus.Ok, $"{label}: warmup diag");
                }

                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
                {
                    if (orch.ReadWorldPose(rigRoot, out _, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame ReadWorldPose failed at {i}");
                    if (orch.WriteWorldPose(rigRoot, in vrRootPose, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame WriteWorldPose failed at {i}");
                    if (orch.GetAxisRaw(axisHoriz, out _, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame GetAxisRaw failed at {i}");
                    if (orch.GetKeyInt(32, out _, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame GetKeyInt failed at {i}");
                    if (orch.GetMousePosition(out _, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame GetMousePosition failed at {i}");
                    if (orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult fr) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame RenderStereoFrame failed at {i}");
                    if (orch.RetireFrameLease(fr.LeaseToken, out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame RetireFrameLease failed at {i}");
                    if (orch.ReadDiagnostics(out _) != Il2CppVrSessionStatus.Ok)
                        throw new InvalidOperationException($"{label}: 1000-frame ReadDiagnostics failed at {i}");
                }
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                Require(allocDelta == 0L, $"{label}: expected 0 B across 1,000 full VR frames, got {allocDelta} B");

                Require(orch.ResetInputAxes(out _) == Il2CppVrSessionStatus.Ok, $"{label}: ResetInputAxes failed");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: full suite shutdown failed");
            }
            Require(stereoMock.LiveGpuResources() == 0u && stereoMock.RtGcHandles() == 0u &&
                    ciMock.ActiveGcHandles() == 0u && rigMock.ActiveGcHandles() == 0u,
                $"{label}: full suite leaked GPU/GC handles");

            // 4. Deferred Dispose() recovery with active GPU lease + rejected canvas restore + rejected rig restore simultaneously.
            stereoMock.ResetAll(0u);
            ciMock.ResetAll(0u);
            rigMock.ResetState(0u);
            {
                var orch = new Il2CppVrSessionOrchestrator(stereoDll, canvasInputDll, cameraRigDll);
                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoMock, ciMock, rigMock, isUnity6000);
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: deferred dispose init failed");

                IntPtr hud = ciMock.GetOverlayHud();
                IntPtr uiCam = ciMock.GetUiCam();
                IntPtr rigRoot = rigMock.GetRigRoot();
                Il2CppStereoSessionFrameRequest frameReq = MakeFrameRequest(1280, 720);
                UgevrIl2CppRigPoseNative vrPose = MakePose(2.0f, 1.5f, 0.5f, 0.0f, 0.0f, 0.0f, 1.0f);

                Require(orch.AdaptOverlayCanvas(hud, uiCam, 2.0f, out _) == Il2CppVrSessionStatus.Ok, $"{label}: adapt failed");
                Require(orch.WriteWorldPose(rigRoot, in vrPose, out _) == Il2CppVrSessionStatus.Ok, $"{label}: write pose failed");
                Require(orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult fr) == Il2CppVrSessionStatus.Ok,
                    $"{label}: render failed");
                ulong liveLease = fr.LeaseToken;

                // Block canvas and rig restores while GPU lease is active, then call Dispose().
                ciMock.SetFlags(kCanvasRejectRestoreRenderMode);
                rigMock.SetFlags(kRigRejectRestoreWrite);
                orch.Dispose();

                Require(orch.IsDisposePending && orch.IsDraining && !orch.IsDisposed && orch.RetainedNativeLibraryOnDispose,
                    $"{label}: Dispose must defer while lease + restores are blocked");
                Require(stereoMock.LiveGpuResources() > 0u, $"{label}: GPU resources freed prematurely");
                Require(ciMock.ActiveGcHandles() > 0u && rigMock.ActiveGcHandles() > 0u,
                    $"{label}: GC handles freed prematurely");

                // New work must be rejected fail-closed with ShuttingDown.
                Require(orch.RenderStereoFrame(in frameReq, out _) == Il2CppVrSessionStatus.ShuttingDown,
                    $"{label}: new stereo frame must reject with ShuttingDown");
                Require(orch.AdaptOverlayCanvas(hud, uiCam, 1.0f, out _) == Il2CppVrSessionStatus.ShuttingDown,
                    $"{label}: new canvas adapt must reject with ShuttingDown");
                Require(orch.GetKeyInt(32, out _, out _) == Il2CppVrSessionStatus.ShuttingDown,
                    $"{label}: new input read must reject with ShuttingDown");
                Require(orch.WriteWorldPose(rigRoot, in vrPose, out _) == Il2CppVrSessionStatus.ShuttingDown,
                    $"{label}: new pose write must reject with ShuttingDown");
                Require(orch.OnSceneTransition(out _) == Il2CppVrSessionStatus.ShuttingDown,
                    $"{label}: scene transition must reject with ShuttingDown");

                // Unblock ONLY canvas restore and retry Shutdown() -> canvas shuts down while stereo & rig retain custody.
                ciMock.SetFlags(0u);
                Require(orch.RestoreAllCanvases(out UgevrIl2CppCIRestoreSummaryNative cSum, out _) == Il2CppVrSessionStatus.Ok &&
                        cSum.RestoredCount == 1u, $"{label}: RestoreAllCanvases while draining failed");
                Il2CppVrSessionStatus shut1 = orch.Shutdown(out Il2CppVrShutdownResult shutRes1);
                Require(shut1 == Il2CppVrSessionStatus.PartialFailure && !shutRes1.AllSubsystemsShutdown &&
                        shutRes1.CanvasInputStatus == UgevrIl2CppCIStatus.Ok &&
                        shutRes1.CameraRigStatus == UgevrIl2CppRigStatus.WriteVerificationFailed &&
                        shutRes1.StereoStatus == UgevrIl2CppAbiStatus.InFlightLeaseActive,
                    $"{label}: partial shutdown status mismatch");
                Require(!orch.IsDisposed && orch.RetainedNativeLibraryOnDispose, $"{label}: must stay retained after partial shutdown");

                // Now retire GPU lease AND unblock rig restore on the SAME orchestrator, then complete Shutdown().
                Require(orch.RetireFrameLease(liveLease, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: RetireFrameLease while draining failed");
                rigMock.SetFlags(0u);
                Require(orch.RestoreAllMounts(out UgevrIl2CppRigRestoreSummaryNative rSum, out _) == Il2CppVrSessionStatus.Ok &&
                        rSum.RestoredCount == 1u, $"{label}: RestoreAllMounts while draining failed");

                Il2CppVrSessionStatus shut2 = orch.Shutdown(out Il2CppVrShutdownResult shutRes2);
                Require(shut2 == Il2CppVrSessionStatus.Ok && shutRes2.AllSubsystemsShutdown,
                    $"{label}: final shutdown failed");
                Require(orch.IsDisposed && !orch.RetainedNativeLibraryOnDispose,
                    $"{label}: orchestrator must finish disposal and release all native DLLs");
                Require(stereoMock.LiveGpuResources() == 0u && stereoMock.RtGcHandles() == 0u &&
                        ciMock.ActiveGcHandles() == 0u && rigMock.ActiveGcHandles() == 0u,
                    $"{label}: deferred dispose recovery leaked GPU/GC handles");
            }

            // 5. Reentrant callback Busy + callback-time Dispose() with partial-render retained lease.
            stereoMock.ResetAll(kStereoStripCameraRenderOnly);
            ciMock.ResetAll(0u);
            rigMock.ResetState(0u);
            {
                StereoFallbackTableNative fb = default;
                fb.Size = (uint)sizeof(StereoFallbackTableNative);
                delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int> cbPtr = &FallbackCameraRenderCallback;
                fb.CameraRender = (IntPtr)cbPtr;

                var orch = new Il2CppVrSessionOrchestrator(stereoDll, canvasInputDll, cameraRigDll);
                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoMock, ciMock, rigMock, isUnity6000, (IntPtr)(&fb));
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: callback test init failed");

                s_activeCallbackOrch = orch;
                s_callbackRigMount = rigMock.GetLeftHand();
                s_callbackInvoked = false;
                s_callbackSawAllBusy = false;
                s_callbackTriggerDispose = true;

                Il2CppStereoSessionFrameRequest frameReq = MakeFrameRequest(1280, 720);
                Il2CppVrSessionStatus renderSt = orch.RenderStereoFrame(in frameReq, out Il2CppStereoSessionFrameResult fr);
                s_activeCallbackOrch = null;
                s_callbackTriggerDispose = false;

                Require(s_callbackInvoked && s_callbackSawAllBusy, $"{label}: callback Busy reentrancy failed");
                Require(renderSt != Il2CppVrSessionStatus.Ok && fr.RequiresLeaseRetirement && fr.LeaseToken != 0ul,
                    $"{label}: partial-render retained lease expected");
                Require(orch.IsDisposePending && orch.IsDraining && !orch.IsDisposed && orch.RetainedNativeLibraryOnDispose,
                    $"{label}: callback Dispose must defer until retained lease retires");

                Require(orch.RetireFrameLease(fr.LeaseToken, out _) == Il2CppVrSessionStatus.Ok,
                    $"{label}: retire callback-retained lease failed");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: shutdown after callback Dispose failed");
                Require(orch.IsDisposed && !orch.RetainedNativeLibraryOnDispose,
                    $"{label}: callback Dispose must complete and free all DLLs after Shutdown");
            }
            Require(stereoMock.LiveGpuResources() == 0u && stereoMock.RtGcHandles() == 0u &&
                    ciMock.ActiveGcHandles() == 0u && rigMock.ActiveGcHandles() == 0u,
                $"{label}: callback Dispose test leaked handles");

            // 6. Non-owner Dispose() custody + DI constructor ownership: must defer without off-thread
            // native calls, then complete and dispose all injected owned adapters on owner thread.
            stereoMock.ResetAll(0u);
            ciMock.ResetAll(0u);
            rigMock.ResetState(0u);
            {
                var stereoClient = new Il2CppStereoRuntimeClient(stereoDll) { OnDiagnosticsAdmittedForTest = null };
                var ciClient = new Il2CppCanvasInputClient(canvasInputDll) { OnDiagnosticsAdmittedForTest = null };
                var rigClient = new Il2CppCameraRigClient(cameraRigDll) { OnDiagnosticsAdmittedForTest = null };
                var stereoAdapter = new Il2CppStereoSessionAdapter(stereoClient, ownsClient: true);
                var ciAdapter = new Il2CppCanvasInputSessionAdapter(ciClient, ownsClient: true);
                var rigAdapter = new Il2CppCameraRigSessionAdapter(rigClient, ownsClient: true);
                var orch = new Il2CppVrSessionOrchestrator(stereoAdapter, ciAdapter, rigAdapter, ownsAdapters: true);
                Il2CppVrSessionInitRequest initReq = MakeInitRequest(stereoMock, ciMock, rigMock, isUnity6000);
                Require(orch.Initialize(in initReq, out _) == Il2CppVrSessionStatus.Ok, $"{label}: non-owner dispose init failed");

                var bgDispose = new Thread(() => orch.Dispose());
                bgDispose.Start();
                bgDispose.Join();

                Require(orch.IsDisposePending && orch.IsDraining && !orch.IsDisposed && orch.RetainedNativeLibraryOnDispose,
                    $"{label}: non-owner Dispose must defer cleanly");
                Require(orch.Shutdown(out Il2CppVrShutdownResult shutRes) == Il2CppVrSessionStatus.Ok && shutRes.AllSubsystemsShutdown,
                    $"{label}: owner Shutdown after non-owner Dispose failed");
                Require(orch.IsDisposed && !orch.RetainedNativeLibraryOnDispose &&
                        stereoAdapter.IsDisposed && ciAdapter.IsDisposed && rigAdapter.IsDisposed,
                    $"{label}: non-owner Dispose must finalize cleanly and dispose all owned adapters");
            }
            Require(stereoMock.LiveGpuResources() == 0u && stereoMock.RtGcHandles() == 0u &&
                    ciMock.ActiveGcHandles() == 0u && rigMock.ActiveGcHandles() == 0u,
                $"{label}: non-owner Dispose leaked handles");

            Console.WriteLine($"Il2CppVrSessionOrchestrator live P/Invoke suite passed ({label}, 1000-frame 0 B allocs)");
        }

        static int Main(string[] args)
        {
            if (args.Length < 9)
            {
                Console.Error.WriteLine(
                    "Usage: Il2CppVrSession.exe <stereoDll> <canvasInputDll> <cameraRigDll> " +
                    "<stereoMock2021> <ciMock2021> <rigMock2021> " +
                    "<stereoMock6000> <ciMock6000> <rigMock6000>");
                return 2;
            }

            try
            {
                RunSuite(args[0], args[1], args[2], args[3], args[4], args[5], isUnity6000: false);
                RunSuite(args[0], args[1], args[2], args[6], args[7], args[8], isUnity6000: true);
                Console.WriteLine("All Il2CppVrSessionOrchestrator live C#->C++ tests passed (Direct 2018-2023 + Unity 6000 _Injected)");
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
