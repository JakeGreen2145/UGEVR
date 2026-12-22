using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr.Il2Cpp;

namespace Ugevr.Il2CppStereoRuntimeTests
{
    [StructLayout(LayoutKind.Sequential)]
    unsafe struct FallbackTableNative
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
        const uint kStripCameraRenderOnly = 1u << 0;

        static Il2CppStereoRuntimeClient s_activeCallbackClient;
        static Il2CppStereoSessionAdapter s_activeCallbackSession;
        static bool s_sessionCallbackSawBusy;
        static bool s_sessionCallbackTriggerDispose;
        static bool s_callbackSawBusyDiagnostics;
        static bool s_callbackSawBusyShutdown;
        static bool s_callbackSawBusyPollSrp;
        static bool s_callbackInvoked;
        static bool s_callbackTriggerReentrantDispose;
        static ManualResetEventSlim s_diagAdmitted;
        static ManualResetEventSlim s_releaseDiagAfterDispose;
        static Thread s_concurrentDiagThread;
        static UgevrIl2CppAbiStatus s_concurrentDiagStatus;
        static UgevrIl2CppDiagnosticsNative s_concurrentDiagOutput;
        static Exception s_concurrentDiagException;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static int FallbackCameraRenderCallback(IntPtr user, IntPtr camera)
        {
            s_callbackInvoked = true;
            Il2CppStereoRuntimeClient client = s_activeCallbackClient;
            if (client != null)
            {
                s_callbackSawBusyDiagnostics =
                    client.ReadDiagnostics(out _) == UgevrIl2CppAbiStatus.Busy;
                s_callbackSawBusyShutdown =
                    client.Shutdown() == UgevrIl2CppAbiStatus.Busy;
                s_callbackSawBusyPollSrp =
                    client.PollSrp(out _) == UgevrIl2CppAbiStatus.Busy;
                if (s_callbackTriggerReentrantDispose)
                {
                    // Arm the admission hook ONLY for the concurrent ReadDiagnostics() thread
                    // (after the owner thread's own reentrant Busy checks above have completed).
                    int hookArmed = 1;
                    client.OnDiagnosticsAdmittedForTest = () =>
                    {
                        if (Interlocked.Exchange(ref hookArmed, 0) == 1)
                        {
                            s_diagAdmitted.Set();
                            s_releaseDiagAfterDispose.Wait(TimeSpan.FromSeconds(5));
                        }
                    };

                    s_concurrentDiagThread = new Thread(() =>
                    {
                        try
                        {
                            s_concurrentDiagStatus = client.ReadDiagnostics(out s_concurrentDiagOutput);
                        }
                        catch (Exception ex)
                        {
                            s_concurrentDiagException = ex;
                        }
                    });
                    s_concurrentDiagThread.Start();
                    if (!s_diagAdmitted.Wait(TimeSpan.FromSeconds(5)))
                    {
                        s_concurrentDiagException = new TimeoutException("Timed out waiting for concurrent ReadDiagnostics admission.");
                    }
                    client.Dispose();
                    s_releaseDiagAfterDispose.Set();
                }
            }
            // Fail the render after attempting GPU submission to verify partial-render lease retention.
            return (int)Il2CppStatus.AbiMismatch;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static int FallbackSessionCameraRenderCallback(IntPtr user, IntPtr camera)
        {
            s_callbackInvoked = true;
            Il2CppStereoSessionAdapter session = s_activeCallbackSession;
            if (session != null)
            {
                Il2CppStereoSessionFrameRequest dummyReq = MakeSessionRequest(1280, 720);
                bool b1 = session.ReadDiagnostics(out _) == UgevrIl2CppAbiStatus.Busy;
                bool b2 = session.Shutdown() == UgevrIl2CppAbiStatus.Busy;
                bool b3 = session.PollSrp(out _, out _) == UgevrIl2CppAbiStatus.Busy;
                bool b4 = session.RenderStereoFrame(in dummyReq, out _) == UgevrIl2CppAbiStatus.Busy;
                bool b5 = session.RetireFrameLease(1ul) == UgevrIl2CppAbiStatus.Busy;
                s_sessionCallbackSawBusy = b1 && b2 && b3 && b4 && b5;
                if (s_sessionCallbackTriggerDispose)
                {
                    session.Dispose();
                }
            }
            return (int)Il2CppStatus.AbiMismatch;
        }

        static Il2CppStereoSessionFrameRequest MakeSessionRequest(int width, int height)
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

        static UgevrIl2CppFrameDescNative MakeFrameDesc(int width, int height)
        {
            UgevrIl2CppFrameDescNative desc = default;
            desc.Width = width;
            desc.Height = height;
            desc.GraphicsFormat = 8; // R8G8B8A8_SRGB
            desc.LegacyFormat = 0;
            desc.DepthStencilFormat = 92;
            desc.DepthBits = 24;
            desc.AntiAliasing = 1;
            desc.ConfigureSrgb = 1;
            desc.Srgb = 1;
            desc.ViewMatrixRestoreMode = (byte)UgevrIl2CppMatrixRestoreMode.ResetToAutomatic;
            desc.ProjectionMatrixRestoreMode = (byte)UgevrIl2CppMatrixRestoreMode.ResetToAutomatic;
            desc.LookupRigRoot = 1;
            desc.RigRootCaseInsensitive = 1;
            desc.MaxRigRootAscent = 8;
            desc.LeftWorldToCameraMatrix = MakeMat4(1.0f, -0.032f);
            desc.LeftProjectionMatrix = MakeMat4(1.5f, 0.0f);
            desc.RightWorldToCameraMatrix = MakeMat4(1.0f, 0.032f);
            desc.RightProjectionMatrix = MakeMat4(1.5f, 0.0f);
            return desc;
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("ASSERT FAILED: " + message);
        }

        sealed unsafe class MockDll : IDisposable
        {
            public IntPtr Handle { get; private set; }
            public IntPtr MarshalNativeToManaged { get; }
            readonly delegate* unmanaged[Cdecl]<uint, void> fnResetAll;
            readonly delegate* unmanaged[Cdecl]<int, void> fnSetSrpMode;
            readonly delegate* unmanaged[Cdecl]<uint> fnReleaseCalls;
            readonly delegate* unmanaged[Cdecl]<uint> fnDestroyImmediateCalls;
            readonly delegate* unmanaged[Cdecl]<uint> fnLiveGpuResources;
            readonly delegate* unmanaged[Cdecl]<uint> fnLiveNativeRts;
            readonly delegate* unmanaged[Cdecl]<uint> fnRtGcHandles;

            public MockDll(string path)
            {
                Handle = NativeLibrary.Load(path);
                MarshalNativeToManaged = NativeLibrary.GetExport(Handle, "MockMarshalNativeToManaged");
                fnResetAll = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockResetAll");
                fnSetSrpMode = (delegate* unmanaged[Cdecl]<int, void>)NativeLibrary.GetExport(Handle, "MockSetSrpMode");
                fnReleaseCalls = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockReleaseCalls");
                fnDestroyImmediateCalls = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockDestroyImmediateCalls");
                fnLiveGpuResources = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockLiveGpuResources");
                fnLiveNativeRts = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockLiveNativeRts");
                fnRtGcHandles = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockRtGcHandles");
            }

            public void ResetAll(uint flags) => fnResetAll(flags);
            public void SetSrpMode(int mode) => fnSetSrpMode(mode);
            public uint ReleaseCalls() => fnReleaseCalls();
            public uint DestroyImmediateCalls() => fnDestroyImmediateCalls();
            public uint LiveGpuResources() => fnLiveGpuResources();
            public uint LiveNativeRts() => fnLiveNativeRts();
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

        static void RunAbiSuite(string runtimeDllPath, string mockDllPath, bool isUnity6000)
        {
            string label = isUnity6000 ? "Unity6000_Injected" : "Direct2018To2023";
            using var mock = new MockDll(mockDllPath);
            IntPtr marshalFn = isUnity6000 ? mock.MarshalNativeToManaged : IntPtr.Zero;

            // 1. ABI version & struct-size mismatch checks + SRP discovery + full stereo lifecycle + 1,000-frame 0-alloc.
            mock.ResetAll(0u);
            using (var client = new Il2CppStereoRuntimeClient(runtimeDllPath))
            {
                Require(client.LoadedAbiVersion == Il2CppStereoRuntimeClient.ExpectedAbiVersion, $"{label}: ABI version mismatch");

                // Bad ABI version -> AbiVersionMismatch
                UgevrIl2CppInitParamsNative badVer = default;
                badVer.StructSize = (uint)sizeof(UgevrIl2CppInitParamsNative);
                badVer.AbiVersion = 99u;
                badVer.GameAssemblyModule = mock.Handle;
                Require(client.InitializeRaw(ref badVer) == UgevrIl2CppAbiStatus.AbiVersionMismatch, $"{label}: expected AbiVersionMismatch");

                // Bad struct size -> StructSizeMismatch
                UgevrIl2CppInitParamsNative badSize = default;
                badSize.StructSize = 16u;
                badSize.AbiVersion = Il2CppStereoRuntimeClient.ExpectedAbiVersion;
                badSize.GameAssemblyModule = mock.Handle;
                Require(client.InitializeRaw(ref badSize) == UgevrIl2CppAbiStatus.StructSizeMismatch, $"{label}: expected StructSizeMismatch");

                // Clean Initialize
                UgevrIl2CppAbiStatus initSt = client.Initialize(
                    gameAssemblyModule: mock.Handle,
                    marshalObject: marshalFn);
                Require(initSt == UgevrIl2CppAbiStatus.Ok, $"{label}: Initialize failed with {initSt}");

                Require(client.ReadDiagnostics(out UgevrIl2CppDiagnosticsNative diag) == UgevrIl2CppAbiStatus.Ok, $"{label}: ReadDiagnostics failed");
                Require(diag.Initialized == 1 && diag.OwnerThreadId != 0 && diag.HasSrpDiscovery == 1 && diag.HasOutstandingLeases == 0,
                    $"{label}: unexpected initial diagnostics");

                // SRP polling: Built-In -> URP -> steady -> HDRP
                mock.SetSrpMode(0);
                Require(client.PollSrp(out UgevrIl2CppSrpInfoNative srp) == UgevrIl2CppAbiStatus.Ok, $"{label}: PollSrp BuiltIn failed");
                Require(srp.SrpKind == UgevrIl2CppSrpKind.BuiltIn && srp.PipelineGeneration == 1u, $"{label}: expected BuiltIn gen 1");

                mock.SetSrpMode(1);
                Require(client.PollSrp(out srp) == UgevrIl2CppAbiStatus.Ok, $"{label}: PollSrp URP failed");
                Require(srp.SrpKind == UgevrIl2CppSrpKind.URP && srp.Changed == 1 && srp.PipelineGeneration == 2u &&
                        srp.ReadClassName() == "UniversalRenderPipelineAsset", $"{label}: expected URP swap");

                Require(client.PollSrp(out srp) == UgevrIl2CppAbiStatus.Ok, $"{label}: PollSrp URP steady failed");
                Require(srp.SrpKind == UgevrIl2CppSrpKind.URP && srp.Changed == 0, $"{label}: expected URP steady Changed=0");

                mock.SetSrpMode(2);
                Require(client.PollSrp(out srp) == UgevrIl2CppAbiStatus.Ok, $"{label}: PollSrp HDRP failed");
                Require(srp.SrpKind == UgevrIl2CppSrpKind.HDRP && srp.Changed == 1 && srp.PipelineGeneration == 3u &&
                        srp.ReadClassName() == "HDRenderPipelineAsset", $"{label}: expected HDRP swap");

                // Frame 1 (1280x720)
                UgevrIl2CppFrameDescNative desc1 = MakeFrameDesc(1280, 720);
                Require(client.RenderStereoFrame(ref desc1, out UgevrIl2CppSubmissionNative sub1, "VRRig") == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: Frame 1 failed");
                Require(sub1.HasValidLease == 1 && sub1.LeaseToken != 0 &&
                        sub1.LeftNativeTexturePtr != IntPtr.Zero && sub1.RightNativeTexturePtr != IntPtr.Zero &&
                        sub1.LeftNativeTexturePtr != sub1.RightNativeTexturePtr &&
                        sub1.LeftEyeRendered == 1 && sub1.RightEyeRendered == 1 && sub1.RestoredCleanly == 1 &&
                        sub1.HasRigRoot == 1 && sub1.ReadCameraName() == "MainCamera" && sub1.ReadRigRootName() == "VRRig",
                    $"{label}: Frame 1 submission fields mismatch");

                // Same-size Frame 2 while Frame 1 lease is still active -> InFlightLeaseActive
                Require(client.RenderStereoFrame(ref desc1, out UgevrIl2CppSubmissionNative subBusy, "VRRig") == UgevrIl2CppAbiStatus.InFlightLeaseActive,
                    $"{label}: expected InFlightLeaseActive on same-size reuse");
                Require(subBusy.HasValidLease == 0, $"{label}: busy submission must not carry a lease");

                // Resize Frame 3 (1920x1080) while Frame 1 lease is active -> quarantines old pair without premature Release/DestroyImmediate
                UgevrIl2CppFrameDescNative descResize = MakeFrameDesc(1920, 1080);
                Require(client.RenderStereoFrame(ref descResize, out UgevrIl2CppSubmissionNative subResize, "VRRig") == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: Resize frame failed");
                Require(subResize.HasValidLease == 1 && subResize.LeaseToken != sub1.LeaseToken && subResize.ReallocatedTextures == 1,
                    $"{label}: Resize frame metadata mismatch");
                Require(mock.ReleaseCalls() == 0 && mock.DestroyImmediateCalls() == 0,
                    $"{label}: Old pair released prematurely while Frame 1 lease was active");
                Require(client.ReadDiagnostics(out diag) == UgevrIl2CppAbiStatus.Ok &&
                        diag.ActiveLeaseCount == 1u && diag.QuarantinedPairCount == 1u && diag.HasOutstandingLeases == 1,
                    $"{label}: expected 1 active-pair lease + 1 quarantined pair (got active={diag.ActiveLeaseCount}, quar={diag.QuarantinedPairCount})");

                // Retire Frame 1 -> quarantined pair released & destroyed cleanly
                Require(client.RetireFrameLease(sub1.LeaseToken) == UgevrIl2CppAbiStatus.Ok, $"{label}: Retire Frame 1 failed");
                Require(mock.ReleaseCalls() >= 2u && mock.DestroyImmediateCalls() >= 2u,
                    $"{label}: Quarantined pair not reclaimed upon retirement");
                Require(client.RetireFrameLease(subResize.LeaseToken) == UgevrIl2CppAbiStatus.Ok, $"{label}: Retire Resize frame failed");

                // 1,000-frame steady-state 0 B managed allocation test
                for (int w = 0; w < 2; w++)
                {
                    Require(client.RenderStereoFrame(ref descResize, out UgevrIl2CppSubmissionNative warmSub, "VRRig") == UgevrIl2CppAbiStatus.Ok,
                        $"{label}: Warmup frame failed");
                    Require(client.RetireFrameLease(warmSub.LeaseToken) == UgevrIl2CppAbiStatus.Ok, $"{label}: Warmup retire failed");
                    Require(client.PollSrp(out _) == UgevrIl2CppAbiStatus.Ok, $"{label}: Warmup PollSrp failed");
                    Require(client.ReadDiagnostics(out _) == UgevrIl2CppAbiStatus.Ok, $"{label}: Warmup ReadDiagnostics failed");
                }

                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int frame = 0; frame < 1000; frame++)
                {
                    UgevrIl2CppAbiStatus rSt = client.RenderStereoFrame(ref descResize, out UgevrIl2CppSubmissionNative fSub, "VRRig");
                    if (rSt != UgevrIl2CppAbiStatus.Ok) throw new InvalidOperationException($"{label}: 1000-frame render failed at {frame}: {rSt}");
                    UgevrIl2CppAbiStatus retSt = client.RetireFrameLease(fSub.LeaseToken);
                    if (retSt != UgevrIl2CppAbiStatus.Ok) throw new InvalidOperationException($"{label}: 1000-frame retire failed at {frame}: {retSt}");
                    UgevrIl2CppAbiStatus srpSt = client.PollSrp(out _);
                    if (srpSt != UgevrIl2CppAbiStatus.Ok) throw new InvalidOperationException($"{label}: 1000-frame PollSrp failed at {frame}: {srpSt}");
                    UgevrIl2CppAbiStatus dSt = client.ReadDiagnostics(out _);
                    if (dSt != UgevrIl2CppAbiStatus.Ok) throw new InvalidOperationException($"{label}: 1000-frame ReadDiagnostics failed at {frame}: {dSt}");
                }
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                Require(allocDelta == 0L, $"{label}: 1000-frame steady-state allocated {allocDelta} bytes (expected 0)");

                // Quiescing retryable Shutdown()
                Require(client.RenderStereoFrame(ref descResize, out UgevrIl2CppSubmissionNative holdSub, "VRRig") == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: Hold frame failed");
                Require(client.Shutdown() == UgevrIl2CppAbiStatus.InFlightLeaseActive, $"{label}: expected Shutdown InFlightLeaseActive");
                Require(client.RenderStereoFrame(ref descResize, out _, "VRRig") == UgevrIl2CppAbiStatus.ShuttingDown,
                    $"{label}: expected ShuttingDown while quiescing");
                Require(client.RetireFrameLease(holdSub.LeaseToken) == UgevrIl2CppAbiStatus.Ok, $"{label}: Retire hold frame failed");
                Require(client.Shutdown() == UgevrIl2CppAbiStatus.Ok, $"{label}: Retry Shutdown failed");
                Require(client.ReadDiagnostics(out diag) == UgevrIl2CppAbiStatus.Ok && diag.Initialized == 0 && diag.HasOutstandingLeases == 0,
                    $"{label}: expected clean post-shutdown diagnostics");
                Require(mock.LiveGpuResources() == 0 && mock.LiveNativeRts() == 0 && mock.RtGcHandles() == 0,
                    $"{label}: expected 0 leaked RT GPU resources/handles after clean shutdown");

                client.Dispose();
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: clean Dispose should free native library");
            }

            // 2. Partial-render lease retention + callback Busy reentrancy + Dispose() retaining native DLL while leased.
            mock.ResetAll(kStripCameraRenderOnly);
            ulong retainedPartialToken = 0;
            {
                var client = new Il2CppStereoRuntimeClient(runtimeDllPath);
                FallbackTableNative fb = default;
                fb.Size = (uint)sizeof(FallbackTableNative);
                fb.CameraRender = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)&FallbackCameraRenderCallback;

                s_activeCallbackClient = client;
                s_callbackInvoked = false;
                s_callbackSawBusyDiagnostics = false;
                s_callbackSawBusyShutdown = false;
                s_callbackSawBusyPollSrp = false;
                s_callbackTriggerReentrantDispose = false;

                UgevrIl2CppAbiStatus initSt = client.Initialize(
                    gameAssemblyModule: mock.Handle,
                    fallbacks: (IntPtr)(&fb),
                    marshalObject: marshalFn);
                Require(initSt == UgevrIl2CppAbiStatus.Ok, $"{label}: Fallback Initialize failed: {initSt}");

                UgevrIl2CppFrameDescNative desc = MakeFrameDesc(1280, 720);
                UgevrIl2CppAbiStatus renderSt = client.RenderStereoFrame(ref desc, out UgevrIl2CppSubmissionNative sub, "VRRig");
                s_activeCallbackClient = null;

                Require(renderSt == UgevrIl2CppAbiStatus.RenderFailed, $"{label}: expected RenderFailed from failing fallback, got {renderSt}");
                Require(s_callbackInvoked, $"{label}: fallback callback was not invoked");
                Require(s_callbackSawBusyDiagnostics && s_callbackSawBusyShutdown && s_callbackSawBusyPollSrp,
                    $"{label}: expected Busy on reentrant ReadDiagnostics/Shutdown/PollSrp from native callback");
                Require(sub.LeftEyeRenderAttempted == 1 && sub.LeftEyeRendered == 0 &&
                        sub.LeaseRetained == 1 && sub.LeaseToken != 0,
                    $"{label}: expected retained lease on partial-render failure");
                retainedPartialToken = sub.LeaseToken;

                // Dispose() while partial-render lease is STILL unretired must NOT unload native DLL or free GPU resources!
                client.Dispose();
                Require(client.IsDisposed && client.RetainedNativeLibraryOnDispose,
                    $"{label}: Dispose while leased must retain native library");
                Require(mock.LiveGpuResources() == 2u && mock.RtGcHandles() == 2u,
                    $"{label}: GPU textures / GC handles were released before RetireFrameLease");
            }

            // Retire the retained lease & cleanly shut down via a fresh client handle to the resident DLL.
            using (var cleanupClient = new Il2CppStereoRuntimeClient(runtimeDllPath))
            {
                Require(cleanupClient.RetireFrameLease(retainedPartialToken) == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: cleanup RetireFrameLease failed");
                Require(cleanupClient.Shutdown() == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: cleanup Shutdown failed");
                Require(mock.LiveGpuResources() == 0 && mock.LiveNativeRts() == 0 && mock.RtGcHandles() == 0,
                    $"{label}: expected 0 live GPU resources after cleanup shutdown");
                cleanupClient.Dispose();
                Require(!cleanupClient.RetainedNativeLibraryOnDispose,
                    $"{label}: cleanup client Dispose should not retain");
            }

            // 3. Reentrant Dispose() from inside native callback while a concurrent ReadDiagnostics()
            //    call is paused AFTER TryEnterCall() admission and BEFORE invoking the native export.
            //    Must not deadlock, must not clear export pointers underneath the admitted call,
            //    must reject subsequent new calls, and must retain the native DLL.
            mock.ResetAll(kStripCameraRenderOnly);
            ulong reentrantDisposeToken = 0;
            {
                var client = new Il2CppStereoRuntimeClient(runtimeDllPath);
                FallbackTableNative fb = default;
                fb.Size = (uint)sizeof(FallbackTableNative);
                fb.CameraRender = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)&FallbackCameraRenderCallback;

                s_diagAdmitted = new ManualResetEventSlim(false);
                s_releaseDiagAfterDispose = new ManualResetEventSlim(false);
                s_concurrentDiagThread = null;
                s_concurrentDiagStatus = UgevrIl2CppAbiStatus.InternalError;
                s_concurrentDiagOutput = default;
                s_concurrentDiagException = null;

                s_activeCallbackClient = client;
                s_callbackInvoked = false;
                s_callbackTriggerReentrantDispose = true;

                Require(client.Initialize(
                    gameAssemblyModule: mock.Handle,
                    fallbacks: (IntPtr)(&fb),
                    marshalObject: marshalFn) == UgevrIl2CppAbiStatus.Ok, $"{label}: Reentrant-Dispose init failed");

                UgevrIl2CppFrameDescNative desc = MakeFrameDesc(1280, 720);
                UgevrIl2CppAbiStatus renderSt = client.RenderStereoFrame(ref desc, out UgevrIl2CppSubmissionNative sub, "VRRig");
                s_activeCallbackClient = null;
                s_callbackTriggerReentrantDispose = false;

                Require(s_concurrentDiagThread != null && s_concurrentDiagThread.Join(TimeSpan.FromSeconds(5)),
                    $"{label}: concurrent ReadDiagnostics thread failed to finish");
                Require(s_concurrentDiagException == null,
                    $"{label}: concurrent ReadDiagnostics threw {s_concurrentDiagException}");
                Require(s_concurrentDiagStatus == UgevrIl2CppAbiStatus.Ok && s_concurrentDiagOutput.Initialized == 1 &&
                        s_concurrentDiagOutput.HasOutstandingLeases == 1,
                    $"{label}: admitted concurrent ReadDiagnostics failed after reentrant Dispose (status={s_concurrentDiagStatus})");
                Require(client.ReadDiagnostics(out _) == UgevrIl2CppAbiStatus.NotInitialized,
                    $"{label}: new calls after reentrant Dispose must be rejected");
                Require(renderSt == UgevrIl2CppAbiStatus.RenderFailed && s_callbackInvoked,
                    $"{label}: reentrant-Dispose render did not complete without deadlock");
                Require(client.IsDisposed && client.RetainedNativeLibraryOnDispose,
                    $"{label}: reentrant Dispose must retain native DLL");
                Require(sub.LeaseRetained == 1 && sub.LeaseToken != 0,
                    $"{label}: reentrant Dispose test expected retained lease");
                reentrantDisposeToken = sub.LeaseToken;

                s_diagAdmitted.Dispose();
                s_releaseDiagAfterDispose.Dispose();
            }
            using (var cleanupClient2 = new Il2CppStereoRuntimeClient(runtimeDllPath))
            {
                Require(cleanupClient2.RetireFrameLease(reentrantDisposeToken) == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: cleanup2 RetireFrameLease failed");
                Require(cleanupClient2.Shutdown() == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: cleanup2 Shutdown failed");
                Require(mock.LiveGpuResources() == 0 && mock.LiveNativeRts() == 0 && mock.RtGcHandles() == 0,
                    $"{label}: expected 0 live GPU resources after cleanup2 shutdown");
            }
        }

        static void RunSessionAdapterSuite(string runtimeDllPath, string mockDllPath, bool isUnity6000)
        {
            string label = isUnity6000 ? "Session_Unity6000" : "Session_Direct2018To2023";
            using var mock = new MockDll(mockDllPath);
            IntPtr marshalFn = isUnity6000 ? mock.MarshalNativeToManaged : IntPtr.Zero;

            // 1. Fail-closed restore-mode validation, SRP swap tracking, overlapping-frame refusal,
            //    wrong-thread guard, 1,000-frame 0 B allocs, and retryable quiescing Shutdown().
            mock.ResetAll(0u);
            using (var session = new Il2CppStereoSessionAdapter(runtimeDllPath))
            {
                Require(session.Initialize(mock.Handle, marshalObject: marshalFn) == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: Initialize failed");

                // Unspecified & out-of-range restore modes + NaN matrix must fail closed before native call
                Il2CppStereoSessionFrameRequest badReq = MakeSessionRequest(1280, 720);
                badReq.ViewMatrixRestoreMode = UgevrIl2CppMatrixRestoreMode.Unspecified;
                Require(session.RenderStereoFrame(in badReq, out Il2CppStereoSessionFrameResult badRes) == UgevrIl2CppAbiStatus.InvalidValue &&
                        !badRes.RequiresLeaseRetirement && badRes.LeaseToken == 0,
                    $"{label}: Unspecified ViewMatrixRestoreMode must fail closed");

                badReq.ViewMatrixRestoreMode = (UgevrIl2CppMatrixRestoreMode)99;
                Require(session.RenderStereoFrame(in badReq, out _) == UgevrIl2CppAbiStatus.InvalidValue,
                    $"{label}: Out-of-range ViewMatrixRestoreMode must fail closed");

                badReq = MakeSessionRequest(1280, 720);
                badReq.ProjectionMatrixRestoreMode = (UgevrIl2CppMatrixRestoreMode)7;
                Require(session.RenderStereoFrame(in badReq, out _) == UgevrIl2CppAbiStatus.InvalidValue,
                    $"{label}: Out-of-range ProjectionMatrixRestoreMode must fail closed");

                badReq = MakeSessionRequest(1280, 720);
                badReq.LeftProjectionMatrix.M[0] = float.NaN;
                Require(session.RenderStereoFrame(in badReq, out _) == UgevrIl2CppAbiStatus.InvalidValue,
                    $"{label}: NaN matrix must fail closed");

                Require(session.ReadDiagnostics(out Il2CppStereoSessionDiagnostics diag) == UgevrIl2CppAbiStatus.Ok &&
                        diag.FramesAttempted == 0 && diag.ActiveLeaseToken == 0,
                    $"{label}: invalid requests must not mutate session counters");

                // Frame 1 with Built-In SRP (baseline, SrpSwapped=false)
                mock.SetSrpMode(0);
                Il2CppStereoSessionFrameRequest req = MakeSessionRequest(1280, 720);
                Require(session.RenderStereoFrame(in req, out Il2CppStereoSessionFrameResult res1) == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: Frame 1 failed");
                Require(res1.RequiresLeaseRetirement && res1.LeaseToken != 0 &&
                        res1.HasSrpInfo && res1.SrpInfo.SrpKind == UgevrIl2CppSrpKind.BuiltIn && !res1.SrpSwapped,
                    $"{label}: Frame 1 SRP/lease state mismatch");

                // Overlapping frame while Frame 1 lease is active -> InFlightLeaseActive
                Require(session.RenderStereoFrame(in req, out Il2CppStereoSessionFrameResult overlapRes) == UgevrIl2CppAbiStatus.InFlightLeaseActive &&
                        !overlapRes.RequiresLeaseRetirement,
                    $"{label}: overlapping frame must be rejected with InFlightLeaseActive");

                // Wrong lease token rejected; exact token retires cleanly
                Require(session.RetireFrameLease(res1.LeaseToken + 99ul) == UgevrIl2CppAbiStatus.InvalidArgument,
                    $"{label}: unknown lease token must be rejected");
                Require(session.RetireFrameLease(res1.LeaseToken) == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: exact lease retire failed");

                // SRP swap: BuiltIn -> URP (swap #1), steady URP (no swap), URP -> HDRP (swap #2)
                mock.SetSrpMode(1);
                Require(session.RenderStereoFrame(in req, out Il2CppStereoSessionFrameResult resUrp) == UgevrIl2CppAbiStatus.Ok &&
                        resUrp.HasSrpInfo && resUrp.SrpInfo.SrpKind == UgevrIl2CppSrpKind.URP && resUrp.SrpSwapped,
                    $"{label}: expected URP swap");
                Require(session.RetireFrameLease(resUrp.LeaseToken) == UgevrIl2CppAbiStatus.Ok, $"{label}: retire URP failed");

                Require(session.RenderStereoFrame(in req, out Il2CppStereoSessionFrameResult resUrp2) == UgevrIl2CppAbiStatus.Ok &&
                        resUrp2.HasSrpInfo && resUrp2.SrpInfo.SrpKind == UgevrIl2CppSrpKind.URP && !resUrp2.SrpSwapped,
                    $"{label}: steady URP must not flag SrpSwapped");
                Require(session.RetireFrameLease(resUrp2.LeaseToken) == UgevrIl2CppAbiStatus.Ok, $"{label}: retire URP2 failed");

                mock.SetSrpMode(2);
                Require(session.RenderStereoFrame(in req, out Il2CppStereoSessionFrameResult resHdrp) == UgevrIl2CppAbiStatus.Ok &&
                        resHdrp.HasSrpInfo && resHdrp.SrpInfo.SrpKind == UgevrIl2CppSrpKind.HDRP && resHdrp.SrpSwapped,
                    $"{label}: expected HDRP swap");
                Require(session.RetireFrameLease(resHdrp.LeaseToken) == UgevrIl2CppAbiStatus.Ok, $"{label}: retire HDRP failed");

                // Wrong-thread refusal on mutating/Unity methods, concurrent ReadDiagnostics allowed
                int wrongThreadRc = 0;
                var worker = new Thread(() =>
                {
                    Il2CppStereoSessionFrameRequest wReq = MakeSessionRequest(1280, 720);
                    if (session.RenderStereoFrame(in wReq, out _) != UgevrIl2CppAbiStatus.WrongThread) { wrongThreadRc = 1; return; }
                    if (session.PollSrp(out _, out _) != UgevrIl2CppAbiStatus.WrongThread) { wrongThreadRc = 2; return; }
                    if (session.RetireFrameLease(1ul) != UgevrIl2CppAbiStatus.WrongThread) { wrongThreadRc = 3; return; }
                    if (session.Shutdown() != UgevrIl2CppAbiStatus.WrongThread) { wrongThreadRc = 4; return; }
                    if (session.ReadDiagnostics(out Il2CppStereoSessionDiagnostics wDiag) != UgevrIl2CppAbiStatus.Ok ||
                        !wDiag.Initialized || !wDiag.HasNativeDiagnostics) { wrongThreadRc = 5; return; }
                });
                worker.Start();
                Require(worker.Join(TimeSpan.FromSeconds(5)) && wrongThreadRc == 0,
                    $"{label}: wrong-thread guard failed (rc={wrongThreadRc})");

                // 1,000-frame steady-state 0 B managed allocation check
                for (int w = 0; w < 2; w++)
                {
                    Require(session.RenderStereoFrame(in req, out Il2CppStereoSessionFrameResult wRes) == UgevrIl2CppAbiStatus.Ok, $"{label}: warmup failed");
                    Require(session.RetireFrameLease(wRes.LeaseToken) == UgevrIl2CppAbiStatus.Ok, $"{label}: warmup retire failed");
                    Require(session.ReadDiagnostics(out _) == UgevrIl2CppAbiStatus.Ok, $"{label}: warmup diag failed");
                }

                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 0; f < 1000; f++)
                {
                    UgevrIl2CppAbiStatus rSt = session.RenderStereoFrame(in req, out Il2CppStereoSessionFrameResult fRes);
                    if (rSt != UgevrIl2CppAbiStatus.Ok) throw new InvalidOperationException($"{label}: 1000-frame render failed at {f}: {rSt}");
                    UgevrIl2CppAbiStatus retSt = session.RetireFrameLease(fRes.LeaseToken);
                    if (retSt != UgevrIl2CppAbiStatus.Ok) throw new InvalidOperationException($"{label}: 1000-frame retire failed at {f}: {retSt}");
                    UgevrIl2CppAbiStatus dSt = session.ReadDiagnostics(out _);
                    if (dSt != UgevrIl2CppAbiStatus.Ok) throw new InvalidOperationException($"{label}: 1000-frame diag failed at {f}: {dSt}");
                }
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                Require(allocDelta == 0L, $"{label}: 1000-frame steady-state allocated {allocDelta} bytes (expected 0)");

                Require(session.ReadDiagnostics(out diag) == UgevrIl2CppAbiStatus.Ok &&
                        diag.FramesRendered == 1006 && diag.LeasesRetired == 1006 &&
                        diag.OverlappingFramesRejected == 1 && diag.SrpPipelineSwaps == 2 &&
                        diag.ActiveLeaseToken == 0 && !diag.Draining,
                    $"{label}: unexpected steady-state session diagnostics");

                // Retryable quiescing Shutdown()
                Require(session.RenderStereoFrame(in req, out Il2CppStereoSessionFrameResult holdRes) == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: hold frame failed");
                Require(session.Shutdown() == UgevrIl2CppAbiStatus.InFlightLeaseActive && session.IsDraining,
                    $"{label}: Shutdown while leased must return InFlightLeaseActive and set Draining");
                Require(session.RenderStereoFrame(in req, out _) == UgevrIl2CppAbiStatus.ShuttingDown,
                    $"{label}: RenderStereoFrame while draining must return ShuttingDown");
                Require(session.RetireFrameLease(holdRes.LeaseToken) == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: RetireFrameLease while draining failed");
                Require(session.Shutdown() == UgevrIl2CppAbiStatus.Ok && !session.IsDraining,
                    $"{label}: retry Shutdown failed");
                Require(mock.LiveGpuResources() == 0 && mock.RtGcHandles() == 0,
                    $"{label}: expected 0 live GPU resources/GC handles after session Shutdown");

                session.Dispose();
                Require(session.IsDisposed && !session.RetainedNativeLibraryOnDispose,
                    $"{label}: clean session Dispose should free native library");
            }

            // 2. Partial-render lease custody + callback Busy reentrancy + Dispose() while lease is active
            //    MUST keep RetireFrameLease() and Shutdown() usable until custody is resolved cleanly!
            mock.ResetAll(kStripCameraRenderOnly);
            {
                var session = new Il2CppStereoSessionAdapter(runtimeDllPath);
                FallbackTableNative fb = default;
                fb.Size = (uint)sizeof(FallbackTableNative);
                fb.CameraRender = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)&FallbackSessionCameraRenderCallback;

                s_activeCallbackSession = session;
                s_callbackInvoked = false;
                s_sessionCallbackSawBusy = false;
                s_sessionCallbackTriggerDispose = false;

                Require(session.Initialize(mock.Handle, fallbacks: (IntPtr)(&fb), marshalObject: marshalFn) == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: partial-render init failed");

                Il2CppStereoSessionFrameRequest req = MakeSessionRequest(1280, 720);
                UgevrIl2CppAbiStatus st = session.RenderStereoFrame(in req, out Il2CppStereoSessionFrameResult res);
                s_activeCallbackSession = null;

                Require(st == UgevrIl2CppAbiStatus.RenderFailed && s_callbackInvoked && s_sessionCallbackSawBusy,
                    $"{label}: expected RenderFailed + Busy reentrancy checks in session callback");
                Require(res.RequiresLeaseRetirement && res.LeaseToken != 0 && session.ActiveLeaseToken == res.LeaseToken,
                    $"{label}: partial-render failure must retain lease token in session");
                Require(session.RenderStereoFrame(in req, out _) == UgevrIl2CppAbiStatus.InFlightLeaseActive,
                    $"{label}: session must block new frames until partial-render lease is retired");
                Require(session.ReadDiagnostics(out Il2CppStereoSessionDiagnostics pDiag) == UgevrIl2CppAbiStatus.Ok &&
                        pDiag.PartialRenderLeasesRetained == 1 && pDiag.ActiveLeaseToken == res.LeaseToken,
                    $"{label}: expected PartialRenderLeasesRetained == 1");

                // Regression (1): Dispose() with an existing live lease defers final disposal,
                // quiesces new frames (ShuttingDown), and keeps RetireFrameLease() + Shutdown() working!
                session.Dispose();
                Require(!session.IsDisposed && session.IsDisposePending && session.IsDraining,
                    $"{label}: Dispose while leased must defer final disposal and set Draining/DisposePending");
                Require(session.RenderStereoFrame(in req, out _) == UgevrIl2CppAbiStatus.ShuttingDown,
                    $"{label}: RenderStereoFrame after deferred Dispose must return ShuttingDown");
                Require(mock.LiveGpuResources() == 2u && mock.RtGcHandles() == 2u,
                    $"{label}: GPU resources freed prematurely before RetireFrameLease");

                Require(session.RetireFrameLease(res.LeaseToken) == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: RetireFrameLease must succeed after deferred Dispose");
                Require(session.Shutdown() == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: Shutdown after retiring deferred lease must succeed");
                Require(session.IsDisposed && !session.RetainedNativeLibraryOnDispose,
                    $"{label}: Shutdown following deferred Dispose must finalize disposal and free native DLL");
                Require(mock.LiveGpuResources() == 0 && mock.RtGcHandles() == 0,
                    $"{label}: expected 0 live GPU resources/GC handles after deferred disposal completes");
            }

            // 3. Regression (2): Dispose() invoked reentrantly from a render callback BEFORE the lease
            //    token is published must defer disposal without deadlock, publish the retained lease token,
            //    and let RetireFrameLease() + Shutdown() complete cleanly on the same owning adapter!
            mock.ResetAll(kStripCameraRenderOnly);
            {
                var session = new Il2CppStereoSessionAdapter(runtimeDllPath);
                FallbackTableNative fb = default;
                fb.Size = (uint)sizeof(FallbackTableNative);
                fb.CameraRender = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, int>)&FallbackSessionCameraRenderCallback;

                s_activeCallbackSession = session;
                s_callbackInvoked = false;
                s_sessionCallbackSawBusy = false;
                s_sessionCallbackTriggerDispose = true;

                Require(session.Initialize(mock.Handle, fallbacks: (IntPtr)(&fb), marshalObject: marshalFn) == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: callback-dispose init failed");

                Il2CppStereoSessionFrameRequest req = MakeSessionRequest(1280, 720);
                UgevrIl2CppAbiStatus st = session.RenderStereoFrame(in req, out Il2CppStereoSessionFrameResult res);
                s_activeCallbackSession = null;
                s_sessionCallbackTriggerDispose = false;

                Require(st == UgevrIl2CppAbiStatus.RenderFailed && s_callbackInvoked && s_sessionCallbackSawBusy,
                    $"{label}: callback-dispose render failed unexpectedly");
                Require(!session.IsDisposed && session.IsDisposePending && session.IsDraining,
                    $"{label}: callback Dispose must defer disposal while lease is unpublished/active");
                Require(res.RequiresLeaseRetirement && res.LeaseToken != 0 && session.ActiveLeaseToken == res.LeaseToken,
                    $"{label}: callback Dispose must still publish retained lease token");
                Require(session.RenderStereoFrame(in req, out _) == UgevrIl2CppAbiStatus.ShuttingDown,
                    $"{label}: new frames after callback Dispose must return ShuttingDown");
                Require(mock.LiveGpuResources() == 2u && mock.RtGcHandles() == 2u,
                    $"{label}: GPU resources freed prematurely during callback Dispose");

                Require(session.RetireFrameLease(res.LeaseToken) == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: RetireFrameLease after callback Dispose must succeed");
                Require(session.Shutdown() == UgevrIl2CppAbiStatus.Ok,
                    $"{label}: Shutdown after callback Dispose + retire must succeed");
                Require(session.IsDisposed && !session.RetainedNativeLibraryOnDispose,
                    $"{label}: Shutdown after callback Dispose must finalize disposal and free native DLL");
                Require(mock.LiveGpuResources() == 0 && mock.RtGcHandles() == 0,
                    $"{label}: expected 0 live GPU resources/GC handles after callback Dispose completes");
            }
        }

        static int Main(string[] args)
        {
            if (args.Length != 3)
            {
                Console.Error.WriteLine("Usage: Il2CppStereoRuntime <UgevrIl2CppStereoRuntime.dll> <Mock2021.dll> <Mock6000.dll>");
                return 2;
            }

            Require(sizeof(FallbackTableNative) == 336, $"FallbackTableNative size {sizeof(FallbackTableNative)} != 336");
            Require(sizeof(UgevrIl2CppInitParamsNative) == 64, $"UgevrIl2CppInitParamsNative size {sizeof(UgevrIl2CppInitParamsNative)} != 64");

            RunAbiSuite(args[0], args[1], isUnity6000: false);
            RunAbiSuite(args[0], args[2], isUnity6000: true);
            RunSessionAdapterSuite(args[0], args[1], isUnity6000: false);
            RunSessionAdapterSuite(args[0], args[2], isUnity6000: true);

            Console.WriteLine("Il2CppStereoRuntimeClient + Il2CppStereoSessionAdapter live C#->C++ P/Invoke tests passed (Direct 2018-2023 + Unity 6000 _Injected, 1000-frame 0 B alloc)");
            return 0;
        }
    }
}
