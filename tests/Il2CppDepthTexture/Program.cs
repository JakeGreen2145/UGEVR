using System;
using Ugevr.Il2Cpp;
using Ugevr.Il2CppTests;
using static Ugevr.Il2CppTests.ClientContract;

namespace Ugevr.Il2CppDepthTextureTests
{
    static unsafe class Program
    {
        const uint kStripAll = 1u << 0;
        const uint kRejectRestoreWriteOnly = 1u << 3;
        const uint kNoBoundGlobalTextures = 1u << 6;

        static void RunSuite(string runtimeDllPath, string mockDllPath, bool isUnity6000)
        {
            string label = isUnity6000 ? "Unity6000_Injected" : "Direct2018To2023";
            using var mock = new DepthMockDll(mockDllPath);
            IntPtr marshalFn = isUnity6000 ? mock.MarshalNativeToManaged : IntPtr.Zero;

            // 1. ABI/size validation + reversible depthTextureMode + QueryGlobalTextures + 1,000-frame 0 B allocs.
            mock.ResetState(0u);
            using (var client = new Il2CppDepthTextureClient(runtimeDllPath))
            {
                CheckHeaders(label, client.LoadedAbiVersion, Il2CppDepthTextureClient.ExpectedAbiVersion, 16u,
                    client.InitializeRaw, (size, version) => new UgevrIl2CppDepthInitParamsNative
                    {
                        StructSize = size, AbiVersion = version, GameAssemblyModule = mock.Handle
                    }, UgevrIl2CppDepthStatus.AbiVersionMismatch, UgevrIl2CppDepthStatus.StructSizeMismatch);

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
                CheckWorker(label, UgevrIl2CppDepthStatus.WrongThread,
                    () => client.ReadDiagnostics(out var bgDiag) == UgevrIl2CppDepthStatus.Ok && bgDiag.Initialized == 1 &&
                        bgDiag.TrackedCameraCount == 2u &&
                        bgDiag.AbiMode == (isUnity6000 ? 2u : 1u),
                    () => client.ReadDepthTextureMode(mainCam, out _),
                    () => client.QueryGlobalTextures(out _),
                    client.Shutdown);

                // 1,000-frame steady-state 0 B managed allocation check across QueryGlobalTextures + ReadDepthTextureMode + ReadDiagnostics.
                for (int w = 0; w < 5; w++)
                {
                    Require(client.QueryGlobalTextures(out _) == UgevrIl2CppDepthStatus.Ok, $"{label}: warmup query failed");
                    Require(client.ReadDepthTextureMode(mainCam, out _) == UgevrIl2CppDepthStatus.Ok, $"{label}: warmup read failed");
                    Require(client.ReadDiagnostics(out _) == UgevrIl2CppDepthStatus.Ok, $"{label}: warmup diag failed");
                }
                uint strBefore = mock.StringNewCalls();
                uint propBefore = mock.PropertyToIdCalls();
                NativeMock.CheckSteadyState(label, i =>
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
                });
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

                var probe = new Il2CppDisposalProbe<UgevrIl2CppDepthStatus, UgevrIl2CppDepthDiagnosticsNative>();
                mock.CheckReentrantDispose(label,
                    () => client.ReadDepthTextureMode(mainCam, out _) == UgevrIl2CppDepthStatus.Ok,
                    () => probe.Run(client, ref client.OnDiagnosticsAdmittedForTest, client.ReadDiagnostics),
                    UgevrIl2CppDepthStatus.Busy,
                    () => client.ReadDiagnostics(out _),
                    client.Shutdown,
                    () => client.QueryGlobalTextures(out _),
                    () => client.RestoreAllCameras(out _));
                probe.Join(label);
                Require(probe.Status == UgevrIl2CppDepthStatus.Ok && probe.Output.Initialized == 1,
                    $"{label}: admitted diagnostics failed during reentrant disposal ({probe.Status})");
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

        static int Main(string[] args) => RunBoth(args, "Il2CppDepthTexture", RunSuite);
    }
}
