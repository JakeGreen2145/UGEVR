using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Ugevr.Il2Cpp;
using Ugevr.Il2CppTests;

namespace Ugevr.Il2CppVrSessionTests
{
    sealed unsafe partial class SessionFixture : IDisposable
    {
        readonly string stereoDll, canvasInputDll, cameraRigDll, sceneDiscoveryDll,
            depthTextureDll, audioListenerDll, timePhysicsDll;
        readonly StereoMockDll stereoMock;
        readonly CanvasInputMockDll ciMock;
        readonly RigMockDll rigMock;
        readonly SceneMockDll sceneMock;
        readonly DepthMockDll depthMock;
        readonly AudioMockDll audioMock;
        readonly TimeMockDll timeMock;
        readonly bool isUnity6000;
        readonly string label;

        // The runner passes three groups of seven DLLs in subsystem order.
        public SessionFixture(string[] paths, bool isUnity6000)
        {
            this.isUnity6000 = isUnity6000;
            label = isUnity6000 ? "Unity6000_Injected" : "Direct2018To2023";
            stereoDll = paths[0];
            canvasInputDll = paths[1];
            cameraRigDll = paths[2];
            sceneDiscoveryDll = paths[3];
            depthTextureDll = paths[4];
            audioListenerDll = paths[5];
            timePhysicsDll = paths[6];
            int offset = isUnity6000 ? 14 : 7;
            try
            {
                stereoMock = new StereoMockDll(paths[offset]);
                ciMock = new CanvasInputMockDll(paths[offset + 1]);
                rigMock = new RigMockDll(paths[offset + 2]);
                sceneMock = new SceneMockDll(paths[offset + 3]);
                depthMock = new DepthMockDll(paths[offset + 4]);
                audioMock = new AudioMockDll(paths[offset + 5]);
                timeMock = new TimeMockDll(paths[offset + 6]);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            timeMock?.Dispose();
            audioMock?.Dispose();
            depthMock?.Dispose();
            sceneMock?.Dispose();
            rigMock?.Dispose();
            ciMock?.Dispose();
            stereoMock?.Dispose();
        }

        void ResetMocks(uint stereoFlags = 0, uint timeFlags = 0)
        {
            stereoMock.ResetAll(stereoFlags);
            ciMock.ResetAll(0);
            rigMock.ResetState(0);
            sceneMock.ResetState(0);
            depthMock.ResetState(0);
            audioMock.ResetState(0);
            timeMock.ResetState(timeFlags);
        }

        Il2CppVrSessionOrchestrator CreateOrchestrator() => new(
            stereoDll, canvasInputDll, cameraRigDll, sceneDiscoveryDll, depthTextureDll, audioListenerDll, timePhysicsDll);

        Il2CppVrSessionInitRequest MakeInitRequest(IntPtr fallbacks = default, bool stereoOnly = false)
        {
            Il2CppVrSessionInitRequest req = default;
            req.StereoGameAssemblyModule = stereoMock.Handle;
            req.StereoFallbacks = fallbacks;
            req.StereoMarshalObject = isUnity6000 ? stereoMock.MarshalNativeToManaged : IntPtr.Zero;
            req.CameraRigAbiOverride = UgevrIl2CppRigAbiMode.Auto;
            req.DepthTextureAbiOverride = UgevrIl2CppDepthAbiMode.Auto;
            req.AudioListenerAbiOverride = UgevrIl2CppAudioAbiMode.Auto;
            req.TimePhysicsAbiOverride = UgevrIl2CppTimeAbiMode.Auto;
            if (stereoOnly) return req;

            req.CanvasInputGameAssemblyModule = ciMock.Handle;
            req.CameraRigGameAssemblyModule = rigMock.Handle;
            req.SceneDiscoveryGameAssemblyModule = sceneMock.Handle;
            req.DepthTextureGameAssemblyModule = depthMock.Handle;
            req.AudioListenerGameAssemblyModule = audioMock.Handle;
            req.TimePhysicsGameAssemblyModule = timeMock.Handle;
            if (isUnity6000)
            {
                req.CanvasInputMarshalObject = ciMock.MarshalNativeToManaged;
                req.DepthTextureMarshalObject = depthMock.MarshalNativeToManaged;
                req.AudioListenerMarshalObject = audioMock.MarshalNativeToManaged;
            }
            return req;
        }

        const uint kStereoStripCameraRenderOnly = 1u << 0;
        const uint kCanvasRejectRestoreRenderMode = 1u << 1;
        const uint kRigRejectRestoreWrite = 1u << 2;
        const uint kDepthStripAll = 1u << 0;
        const uint kDepthRejectRestoreWriteOnly = 1u << 3;
        const uint kAudioStripAll = 1u << 0;
        const uint kAudioRejectRestoreWriteOnly = 1u << 3;
        const uint kTimeStripAll = 1u << 0;
        const uint kTimeRoundRestoreNearby = 1u << 7;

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
                bool b9 = orch.DiscoverActiveAudioListener(out _, out _) == Il2CppVrSessionStatus.Busy;
                bool b10 = orch.RestoreAllAudioListeners(out _, out _) == Il2CppVrSessionStatus.Busy;
                bool b11 = orch.ReadTimeTelemetry(out _, out _) == Il2CppVrSessionStatus.Busy;
                bool b12 = orch.RestoreFixedDeltaTime(out _) == Il2CppVrSessionStatus.Busy;
                s_callbackSawAllBusy = b1 && b2 && b3 && b4 && b5 && b6 && b7 && b8 && b9 && b10 && b11 && b12;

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

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static void AudioReentrancyCallback()
        {
            s_callbackInvoked = true;
            Il2CppVrSessionOrchestrator orch = s_activeCallbackOrch;
            if (orch != null)
            {
                bool b1 = orch.ReadDiagnostics(out _) == Il2CppVrSessionStatus.Busy;
                bool b2 = orch.Shutdown(out _) == Il2CppVrSessionStatus.Busy;
                bool b3 = orch.DiscoverActiveAudioListener(out _, out _) == Il2CppVrSessionStatus.Busy;
                bool b4 = orch.RestoreAllAudioListeners(out _, out _) == Il2CppVrSessionStatus.Busy;
                s_callbackSawAllBusy = b1 && b2 && b3 && b4;

                if (s_callbackTriggerDispose)
                {
                    orch.Dispose();
                }
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static void TimeReentrancyCallback()
        {
            s_callbackInvoked = true;
            Il2CppVrSessionOrchestrator orch = s_activeCallbackOrch;
            if (orch != null)
            {
                bool b1 = orch.ReadDiagnostics(out _) == Il2CppVrSessionStatus.Busy;
                bool b2 = orch.Shutdown(out _) == Il2CppVrSessionStatus.Busy;
                bool b3 = orch.ReadTimeTelemetry(out _, out _) == Il2CppVrSessionStatus.Busy;
                bool b4 = orch.ApplyRefreshRateHz(90.0f, out _) == Il2CppVrSessionStatus.Busy;
                bool b5 = orch.RestoreFixedDeltaTime(out _) == Il2CppVrSessionStatus.Busy;
                s_callbackSawAllBusy = b1 && b2 && b3 && b4 && b5;

                if (s_callbackTriggerDispose)
                {
                    orch.Dispose();
                }
            }
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("ASSERT FAILED: " + message);
        }

        static bool Near(float a, float b) => MathF.Abs(a - b) <= 1e-3f;

        static UgevrIl2CppAudioPoseNative MakeAudioPose(float x, float y, float z, float qx, float qy, float qz, float qw)
        {
            UgevrIl2CppAudioPoseNative p = default;
            p.PosX = x;
            p.PosY = y;
            p.PosZ = z;
            p.RotX = qx;
            p.RotY = qy;
            p.RotZ = qz;
            p.RotW = qw;
            return p;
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
    }
}
