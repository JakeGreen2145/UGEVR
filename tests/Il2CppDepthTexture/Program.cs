using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr.Il2Cpp;

namespace Ugevr.Il2CppDepthTextureTests
{
    static unsafe class Program
    {
        const uint kStripAll = 1u << 0;
        const uint kRejectRestoreWriteOnly = 1u << 3;
        const uint kNoBoundGlobalTextures = 1u << 6;

        static Il2CppDepthTextureClient s_activeCallbackClient;
        static bool s_callbackInvoked;
        static bool s_callbackSawBusyDiag;
        static bool s_callbackSawBusyShutdown;
        static bool s_callbackSawBusyQuery;
        static bool s_callbackSawBusyRestoreAll;
        static bool s_callbackTriggerReentrantDispose;
        static ManualResetEventSlim s_diagAdmitted;
        static ManualResetEventSlim s_releaseDiagAfterDispose;
        static Thread s_concurrentDiagThread;
        static UgevrIl2CppDepthStatus s_concurrentDiagStatus;
        static UgevrIl2CppDepthDiagnosticsNative s_concurrentDiagOutput;
        static Exception s_concurrentDiagException;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static void ReentrancyNativeCallback()
        {
            s_callbackInvoked = true;
            Il2CppDepthTextureClient client = s_activeCallbackClient;
            if (client == null) return;

            s_callbackSawBusyDiag = client.ReadDiagnostics(out _) == UgevrIl2CppDepthStatus.Busy;
            s_callbackSawBusyShutdown = client.Shutdown() == UgevrIl2CppDepthStatus.Busy;
            s_callbackSawBusyQuery = client.QueryGlobalTextures(out _) == UgevrIl2CppDepthStatus.Busy;
            s_callbackSawBusyRestoreAll = client.RestoreAllCameras(out _) == UgevrIl2CppDepthStatus.Busy;

            if (s_callbackTriggerReentrantDispose)
            {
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

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("ASSERT FAILED: " + message);
        }

        sealed unsafe class MockDll : IDisposable
        {
            public IntPtr Handle { get; private set; }
            public IntPtr MarshalNativeToManaged { get; }
            readonly delegate* unmanaged[Cdecl]<uint, void> fnResetState;
            readonly delegate* unmanaged[Cdecl]<uint, void> fnSetFlags;
            readonly delegate* unmanaged[Cdecl]<IntPtr, void> fnSetReentrancyHook;
            readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetMainCamera;
            readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetOverlayCamera;
            readonly delegate* unmanaged[Cdecl]<void> fnReplaceMainCameraNativePtr;
            readonly delegate* unmanaged[Cdecl]<uint> fnGetReplacementSetterCalls;
            readonly delegate* unmanaged[Cdecl]<uint> fnActiveGcHandles;
            readonly delegate* unmanaged[Cdecl]<uint> fnStringNewCalls;
            readonly delegate* unmanaged[Cdecl]<uint> fnPropertyToIdCalls;

            public MockDll(string path)
            {
                Handle = NativeLibrary.Load(path);
                MarshalNativeToManaged = NativeLibrary.GetExport(Handle, "MockMarshalNativeToManaged");
                fnResetState = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockResetState");
                fnSetFlags = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockSetFlags");
                fnSetReentrancyHook = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(Handle, "MockSetReentrancyHook");
                fnGetMainCamera = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(Handle, "MockGetMainCamera");
                fnGetOverlayCamera = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(Handle, "MockGetOverlayCamera");
                fnReplaceMainCameraNativePtr = (delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(Handle, "MockReplaceMainCameraNativePtr");
                fnGetReplacementSetterCalls = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockGetReplacementSetterCalls");
                fnActiveGcHandles = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockActiveGcHandles");
                fnStringNewCalls = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockStringNewCalls");
                fnPropertyToIdCalls = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockPropertyToIdCalls");
            }

            public void ResetState(uint flags) => fnResetState(flags);
            public void SetFlags(uint flags) => fnSetFlags(flags);
            public void SetReentrancyHook(IntPtr hook) => fnSetReentrancyHook(hook);
            public IntPtr GetMainCamera() => fnGetMainCamera();
            public IntPtr GetOverlayCamera() => fnGetOverlayCamera();
            public void ReplaceMainCameraNativePtr() => fnReplaceMainCameraNativePtr();
            public uint GetReplacementSetterCalls() => fnGetReplacementSetterCalls();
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

        static void RunSuite(string runtimeDllPath, string mockDllPath, bool isUnity6000)
        {
            string label = isUnity6000 ? "Unity6000_Injected" : "Direct2018To2023";
            using var mock = new MockDll(mockDllPath);
            IntPtr marshalFn = isUnity6000 ? mock.MarshalNativeToManaged : IntPtr.Zero;

            // 1. ABI/size validation + reversible depthTextureMode + QueryGlobalTextures + 1,000-frame 0 B allocs.
            mock.ResetState(0u);
            using (var client = new Il2CppDepthTextureClient(runtimeDllPath))
            {
                Require(client.LoadedAbiVersion == Il2CppDepthTextureClient.ExpectedAbiVersion, $"{label}: ABI mismatch");

                UgevrIl2CppDepthInitParamsNative badVer = default;
                badVer.StructSize = (uint)sizeof(UgevrIl2CppDepthInitParamsNative);
                badVer.AbiVersion = 99u;
                badVer.GameAssemblyModule = mock.Handle;
                Require(client.InitializeRaw(ref badVer) == UgevrIl2CppDepthStatus.AbiVersionMismatch,
                    $"{label}: expected AbiVersionMismatch");

                UgevrIl2CppDepthInitParamsNative badSz = default;
                badSz.StructSize = 16u;
                badSz.AbiVersion = Il2CppDepthTextureClient.ExpectedAbiVersion;
                badSz.GameAssemblyModule = mock.Handle;
                Require(client.InitializeRaw(ref badSz) == UgevrIl2CppDepthStatus.StructSizeMismatch,
                    $"{label}: expected StructSizeMismatch");

                Require(client.Initialize(mock.Handle, UgevrIl2CppDepthAbiMode.Auto, marshalFn) == UgevrIl2CppDepthStatus.Ok,
                    $"{label}: Initialize failed");
                Require(client.Initialize(mock.Handle, UgevrIl2CppDepthAbiMode.Auto, marshalFn) == UgevrIl2CppDepthStatus.AlreadyInitialized,
                    $"{label}: expected AlreadyInitialized");

                IntPtr mainCam = mock.GetMainCamera();
                IntPtr overlayCam = mock.GetOverlayCamera();

                Require(client.ConfigureDepthTextureMode(
                        mainCam, UgevrIl2CppDepthModeFlags.Depth | UgevrIl2CppDepthModeFlags.MotionVectors) == UgevrIl2CppDepthStatus.Ok,
                    $"{label}: Configure mainCam failed");
                Require(client.ConfigureDepthTextureMode(
                        overlayCam, UgevrIl2CppDepthModeFlags.MotionVectors) == UgevrIl2CppDepthStatus.Ok,
                    $"{label}: Configure overlayCam failed");

                Require(client.ReadDepthTextureMode(mainCam, out uint mode) == UgevrIl2CppDepthStatus.Ok && mode == 5u,
                    $"{label}: mainCam mode mismatch");
                Require(client.ReadDepthTextureMode(overlayCam, out mode) == UgevrIl2CppDepthStatus.Ok && mode == 5u,
                    $"{label}: overlayCam mode mismatch");

                Require(client.QueryGlobalTextures(out UgevrIl2CppDepthGlobalSnapshotNative snap) == UgevrIl2CppDepthStatus.Ok,
                    $"{label}: QueryGlobalTextures failed");
                Require(snap.DepthPropertyId == 401 && snap.MotionVectorsPropertyId == 402 &&
                        snap.DepthTexture.Available == 1 &&
                        snap.DepthTexture.NativeGpuTexturePtr == new IntPtr(unchecked((long)0xDEADBEEF0001ul)) &&
                        snap.DepthTexture.Width == 1920 && snap.DepthTexture.Height == 1080 &&
                        snap.MotionVectorsTexture.Available == 1 &&
                        snap.MotionVectorsTexture.NativeGpuTexturePtr == new IntPtr(unchecked((long)0xDEADBEEF0002ul)),
                    $"{label}: global depth/motion snapshot mismatch");

                // Unbound global textures report Available=0 with Ok.
                mock.SetFlags(kNoBoundGlobalTextures);
                Require(client.QueryGlobalTextures(out snap) == UgevrIl2CppDepthStatus.Ok &&
                        snap.DepthTexture.Available == 0 && snap.MotionVectorsTexture.Available == 0,
                    $"{label}: unbound global textures must report Available=0");
                mock.SetFlags(0u);

                // Wrong-thread enforcement + concurrent ReadDiagnostics.
                UgevrIl2CppDepthStatus wtRead = UgevrIl2CppDepthStatus.Ok;
                UgevrIl2CppDepthStatus wtQuery = UgevrIl2CppDepthStatus.Ok;
                UgevrIl2CppDepthStatus wtShut = UgevrIl2CppDepthStatus.Ok;
                UgevrIl2CppDepthStatus bgDiagSt = UgevrIl2CppDepthStatus.Busy;
                UgevrIl2CppDepthDiagnosticsNative bgDiag = default;
                var bg = new Thread(() =>
                {
                    wtRead = client.ReadDepthTextureMode(mainCam, out _);
                    wtQuery = client.QueryGlobalTextures(out _);
                    wtShut = client.Shutdown();
                    bgDiagSt = client.ReadDiagnostics(out bgDiag);
                });
                bg.Start();
                bg.Join();
                Require(wtRead == UgevrIl2CppDepthStatus.WrongThread &&
                        wtQuery == UgevrIl2CppDepthStatus.WrongThread &&
                        wtShut == UgevrIl2CppDepthStatus.WrongThread,
                    $"{label}: wrong-thread refusal failed");
                Require(bgDiagSt == UgevrIl2CppDepthStatus.Ok && bgDiag.Initialized == 1 &&
                        bgDiag.TrackedCameraCount == 2u &&
                        bgDiag.AbiMode == (isUnity6000 ? 2u : 1u),
                    $"{label}: concurrent ReadDiagnostics mismatch");

                // 1,000-frame steady-state 0 B managed allocation check across QueryGlobalTextures + ReadDepthTextureMode + ReadDiagnostics.
                for (int w = 0; w < 5; w++)
                {
                    Require(client.QueryGlobalTextures(out _) == UgevrIl2CppDepthStatus.Ok, $"{label}: warmup query failed");
                    Require(client.ReadDepthTextureMode(mainCam, out _) == UgevrIl2CppDepthStatus.Ok, $"{label}: warmup read failed");
                    Require(client.ReadDiagnostics(out _) == UgevrIl2CppDepthStatus.Ok, $"{label}: warmup diag failed");
                }
                uint strBefore = mock.StringNewCalls();
                uint propBefore = mock.PropertyToIdCalls();
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
                {
                    if (client.QueryGlobalTextures(out UgevrIl2CppDepthGlobalSnapshotNative s) != UgevrIl2CppDepthStatus.Ok ||
                        s.DepthTexture.Available != 1 || s.MotionVectorsTexture.Available != 1)
                    {
                        throw new InvalidOperationException($"{label}: 1000-frame QueryGlobalTextures failed at {i}");
                    }
                    if (client.ReadDepthTextureMode(mainCam, out _) != UgevrIl2CppDepthStatus.Ok)
                    {
                        throw new InvalidOperationException($"{label}: 1000-frame ReadDepthTextureMode failed at {i}");
                    }
                    if (client.ReadDiagnostics(out _) != UgevrIl2CppDepthStatus.Ok)
                    {
                        throw new InvalidOperationException($"{label}: 1000-frame ReadDiagnostics failed at {i}");
                    }
                }
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                Require(allocDelta == 0L, $"{label}: expected 0 B across 1,000 steady-state frames, got {allocDelta} B");
                Require(mock.StringNewCalls() == strBefore && mock.PropertyToIdCalls() == propBefore,
                    $"{label}: steady-state allocated strings or called PropertyToID");

                Require(client.RestoreAllCameras(out UgevrIl2CppDepthRestoreSummaryNative sum) == UgevrIl2CppDepthStatus.Ok &&
                        sum.RestoredCount == 2u && mock.ActiveGcHandles() == 0u,
                    $"{label}: RestoreAllCameras failed");
                Require(client.Shutdown() == UgevrIl2CppDepthStatus.Ok, $"{label}: clean Shutdown failed");
            }

            // 2. Rejected-restore deferred Dispose() recovery on the SAME client.
            mock.ResetState(0u);
            {
                var client = new Il2CppDepthTextureClient(runtimeDllPath);
                Require(client.Initialize(mock.Handle, UgevrIl2CppDepthAbiMode.Auto, marshalFn) == UgevrIl2CppDepthStatus.Ok,
                    $"{label}: deferred dispose init failed");
                IntPtr mainCam = mock.GetMainCamera();
                Require(client.ConfigureDepthTextureMode(mainCam, UgevrIl2CppDepthModeFlags.Depth) == UgevrIl2CppDepthStatus.Ok,
                    $"{label}: deferred dispose configure failed");

                mock.SetFlags(kRejectRestoreWriteOnly);
                client.Dispose();

                Require(client.IsDisposePending && !client.IsDisposed && client.RetainedNativeLibraryOnDispose,
                    $"{label}: rejected-restore Dispose must defer and retain DLL");
                Require(mock.ActiveGcHandles() == 1u, $"{label}: camera GC handle must remain alive for retry");
                Require(client.ConfigureDepthTextureMode(mainCam, UgevrIl2CppDepthModeFlags.MotionVectors) == UgevrIl2CppDepthStatus.ShuttingDown,
                    $"{label}: Configure must reject with ShuttingDown during deferred Dispose");
                Require(client.QueryGlobalTextures(out _) == UgevrIl2CppDepthStatus.ShuttingDown,
                    $"{label}: QueryGlobalTextures must reject with ShuttingDown during deferred Dispose");

                // Unblock restore, call RestoreCamera() + Shutdown() on the SAME client -> completes & unloads DLL!
                mock.SetFlags(0u);
                Require(client.RestoreCamera(mainCam) == UgevrIl2CppDepthStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: RestoreCamera retry while disposePending failed");
                Require(client.Shutdown() == UgevrIl2CppDepthStatus.Ok, $"{label}: final Shutdown retry failed");
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: client must finalize disposal and release DLL once cleanup succeeds");
            }

            // 3. Reentrant Busy + reentrant Dispose() with paused concurrent ReadDiagnostics admission.
            mock.ResetState(0u);
            {
                var client = new Il2CppDepthTextureClient(runtimeDllPath);
                Require(client.Initialize(mock.Handle, UgevrIl2CppDepthAbiMode.Auto, marshalFn) == UgevrIl2CppDepthStatus.Ok,
                    $"{label}: reentrancy init failed");
                IntPtr mainCam = mock.GetMainCamera();
                Require(client.ConfigureDepthTextureMode(mainCam, UgevrIl2CppDepthModeFlags.Depth) == UgevrIl2CppDepthStatus.Ok,
                    $"{label}: reentrancy configure failed");

                s_activeCallbackClient = client;
                s_callbackInvoked = false;
                s_callbackSawBusyDiag = false;
                s_callbackSawBusyShutdown = false;
                s_callbackSawBusyQuery = false;
                s_callbackSawBusyRestoreAll = false;
                s_callbackTriggerReentrantDispose = true;
                s_diagAdmitted = new ManualResetEventSlim(false);
                s_releaseDiagAfterDispose = new ManualResetEventSlim(false);
                s_concurrentDiagThread = null;
                s_concurrentDiagException = null;

                delegate* unmanaged[Cdecl]<void> hookPtr = &ReentrancyNativeCallback;
                mock.SetReentrancyHook((IntPtr)hookPtr);

                Require(client.ReadDepthTextureMode(mainCam, out _) == UgevrIl2CppDepthStatus.Ok,
                    $"{label}: read with reentrancy hook failed");
                mock.SetReentrancyHook(IntPtr.Zero);
                s_activeCallbackClient = null;
                s_callbackTriggerReentrantDispose = false;

                Require(s_concurrentDiagThread != null, $"{label}: concurrent diag thread not started");
                s_concurrentDiagThread.Join();
                s_diagAdmitted.Dispose();
                s_releaseDiagAfterDispose.Dispose();

                Require(s_callbackInvoked && s_callbackSawBusyDiag && s_callbackSawBusyShutdown &&
                        s_callbackSawBusyQuery && s_callbackSawBusyRestoreAll,
                    $"{label}: reentrant Busy checks failed");
                Require(s_concurrentDiagException == null &&
                        s_concurrentDiagStatus == UgevrIl2CppDepthStatus.Ok &&
                        s_concurrentDiagOutput.Initialized == 1,
                    $"{label}: concurrent admitted ReadDiagnostics failed during reentrant Dispose: {s_concurrentDiagException}");

                Require(client.IsDisposePending && !client.IsDisposed && client.RetainedNativeLibraryOnDispose,
                    $"{label}: reentrant Dispose must defer cleanly");
                Require(client.Shutdown() == UgevrIl2CppDepthStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: owner Shutdown after reentrant Dispose failed");
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: client must unload DLL after owner Shutdown");
            }

            // 4. Stripped icalls fail-closed + replacement-camera nativePtr skip via client.
            mock.ResetState(kStripAll);
            using (var client = new Il2CppDepthTextureClient(runtimeDllPath))
            {
                Require(client.Initialize(mock.Handle) == UgevrIl2CppDepthStatus.MissingCapabilities,
                    $"{label}: stripped icalls must fail closed");
            }

            mock.ResetState(0u);
            using (var client = new Il2CppDepthTextureClient(runtimeDllPath))
            {
                Require(client.Initialize(mock.Handle, UgevrIl2CppDepthAbiMode.Auto, marshalFn) == UgevrIl2CppDepthStatus.Ok,
                    $"{label}: replacement init failed");
                IntPtr mainCam = mock.GetMainCamera();
                Require(client.ConfigureDepthTextureMode(mainCam, UgevrIl2CppDepthModeFlags.Depth) == UgevrIl2CppDepthStatus.Ok,
                    $"{label}: replacement configure failed");
                mock.ReplaceMainCameraNativePtr();
                Require(client.RestoreAllCameras(out UgevrIl2CppDepthRestoreSummaryNative sum) == UgevrIl2CppDepthStatus.Ok &&
                        sum.SkippedDestroyedOrReplacedCount == 1u &&
                        mock.GetReplacementSetterCalls() == 0u &&
                        mock.ActiveGcHandles() == 0u,
                    $"{label}: replacement camera guard failed via client");
            }

            Console.WriteLine($"Il2CppDepthTextureClient live P/Invoke suite passed ({label}, 1000-frame 0 B allocs)");
        }

        static int Main(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("Usage: Il2CppDepthTexture.exe <runtimeDll> <mock2021Dll> <mock6000Dll>");
                return 2;
            }

            try
            {
                RunSuite(args[0], args[1], isUnity6000: false);
                RunSuite(args[0], args[2], isUnity6000: true);
                Console.WriteLine("All Il2CppDepthTextureClient live C#->C++ tests passed (Direct 2018-2023 + Unity 6000 _Injected)");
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
