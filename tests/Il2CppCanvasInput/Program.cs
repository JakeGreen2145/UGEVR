using System;
using System.Threading;
using Ugevr.Il2Cpp;
using Ugevr.Il2CppTests;

namespace Ugevr.Il2CppCanvasInputTests
{
    static unsafe class Program
    {
        const uint kStripAll = 1u << 0;
        const uint kRejectRestoreRenderMode = 1u << 1;

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("ASSERT FAILED: " + message);
        }

        static void RunAbiSuite(string runtimeDllPath, string mockDllPath, bool isUnity6000)
        {
            string label = isUnity6000 ? "Unity6000_Injected" : "Direct2018To2023";
            using var mock = new CanvasInputMockDll(mockDllPath);
            IntPtr marshalFn = isUnity6000 ? mock.MarshalNativeToManaged : IntPtr.Zero;

            // 1. ABI/size checks, Canvas inspect/adapt/restore, Input reads, 1,000-frame 0 B allocs, clean Dispose.
            mock.ResetAll(0u);
            using (var client = new Il2CppCanvasInputClient(runtimeDllPath))
            {
                Require(client.LoadedAbiVersion == Il2CppCanvasInputClient.ExpectedAbiVersion, $"{label}: ABI version mismatch");

                UgevrIl2CppCIInitParamsNative badVer = default;
                badVer.StructSize = (uint)sizeof(UgevrIl2CppCIInitParamsNative);
                badVer.AbiVersion = 99u;
                badVer.GameAssemblyModule = mock.Handle;
                Require(client.InitializeRaw(ref badVer) == UgevrIl2CppCIStatus.AbiVersionMismatch, $"{label}: expected AbiVersionMismatch");

                UgevrIl2CppCIInitParamsNative badSz = default;
                badSz.StructSize = 16u;
                badSz.AbiVersion = Il2CppCanvasInputClient.ExpectedAbiVersion;
                badSz.GameAssemblyModule = mock.Handle;
                Require(client.InitializeRaw(ref badSz) == UgevrIl2CppCIStatus.StructSizeMismatch, $"{label}: expected StructSizeMismatch");

                Require(client.Initialize(mock.Handle, marshalFn) == UgevrIl2CppCIStatus.Ok, $"{label}: Initialize failed");
                Require(client.Initialize(mock.Handle, marshalFn) == UgevrIl2CppCIStatus.AlreadyInitialized, $"{label}: expected AlreadyInitialized");

                // Canvas inspect -> adapt -> restore
                Require(client.InspectCanvas(mock.OverlayHud(), out UgevrIl2CppCICanvasInfoNative info) == UgevrIl2CppCIStatus.Ok &&
                        info.RenderMode == 0 && info.IsRootCanvas == 1 && info.ReadName() == "HUDCanvas",
                    $"{label}: initial InspectCanvas failed");
                Require(client.ConvertOverlayToCamera(mock.OverlayHud(), mock.UiCam(), 2.5f) == UgevrIl2CppCIStatus.Ok,
                    $"{label}: ConvertOverlayToCamera failed");
                Require(client.InspectCanvas(mock.OverlayHud(), out info) == UgevrIl2CppCIStatus.Ok &&
                        info.RenderMode == 1 && info.WorldCameraManaged == mock.UiCam() && info.IsCurrentlyAdapted == 1,
                    $"{label}: adapted InspectCanvas mismatch");
                Require(client.RestoreCanvas(mock.OverlayHud(), out bool skippedCam) == UgevrIl2CppCIStatus.Ok && !skippedCam,
                    $"{label}: RestoreCanvas failed");
                Require(client.InspectCanvas(mock.OverlayHud(), out info) == UgevrIl2CppCIStatus.Ok &&
                        info.RenderMode == 0 && info.WorldCameraManaged == IntPtr.Zero && info.IsCurrentlyAdapted == 0,
                    $"{label}: restored InspectCanvas mismatch");

                // Input reads (0 managed string allocs on Unity 6000!)
                Require(client.GetAxisRaw("Horizontal", out float h) == UgevrIl2CppCIStatus.Ok && MathF.Abs(h - 0.6f) < 1e-4f,
                    $"{label}: GetAxisRaw Horizontal failed");
                Require(client.GetAxisRaw("Vertical", out float v) == UgevrIl2CppCIStatus.Ok && MathF.Abs(v - (-0.4f)) < 1e-4f,
                    $"{label}: GetAxisRaw Vertical failed");
                Require(client.GetKeyInt(32, out bool space) == UgevrIl2CppCIStatus.Ok && space, $"{label}: GetKeyInt failed");
                Require(client.GetMouseButton(0, out bool leftBtn) == UgevrIl2CppCIStatus.Ok && leftBtn, $"{label}: GetMouseButton failed");
                Require(client.GetMousePosition(out UgevrIl2CppCIVec3Native mp) == UgevrIl2CppCIStatus.Ok && MathF.Abs(mp.X - 640.0f) < 1e-3f,
                    $"{label}: GetMousePosition failed");
                Require(client.ProbeJoystickCount(out uint joys) == UgevrIl2CppCIStatus.Ok && joys == 3u,
                    $"{label}: ProbeJoystickCount failed");

                uint expectedStrAllocs = isUnity6000 ? 0u : 2u;
                Require(mock.StringAllocCalls() == expectedStrAllocs, $"{label}: unexpected IL2CPP string allocs");

                // 1,000-frame steady-state 0 B managed allocations + 0 IL2CPP string allocs
                for (int w = 0; w < 2; w++)
                {
                    Require(client.InspectCanvas(mock.OverlayHud(), out _) == UgevrIl2CppCIStatus.Ok, $"{label}: warmup inspect failed");
                    Require(client.GetAxisRaw("Horizontal", out _) == UgevrIl2CppCIStatus.Ok, $"{label}: warmup axis failed");
                    Require(client.GetKeyInt(32, out _) == UgevrIl2CppCIStatus.Ok, $"{label}: warmup key failed");
                    Require(client.GetMouseButton(0, out _) == UgevrIl2CppCIStatus.Ok, $"{label}: warmup btn failed");
                    Require(client.GetMousePosition(out _) == UgevrIl2CppCIStatus.Ok, $"{label}: warmup mp failed");
                    Require(client.ReadDiagnostics(out _) == UgevrIl2CppCIStatus.Ok, $"{label}: warmup diag failed");
                }

                uint strBefore = mock.StringAllocCalls();
                NativeMock.CheckSteadyState(label, i =>
                {
                    if (client.InspectCanvas(mock.OverlayHud(), out _) != UgevrIl2CppCIStatus.Ok ||
                        client.GetAxisRaw("Horizontal", out _) != UgevrIl2CppCIStatus.Ok ||
                        client.GetKeyInt(32, out _) != UgevrIl2CppCIStatus.Ok ||
                        client.GetMouseButton(0, out _) != UgevrIl2CppCIStatus.Ok ||
                        client.GetMousePosition(out _) != UgevrIl2CppCIStatus.Ok ||
                        client.ReadDiagnostics(out _) != UgevrIl2CppCIStatus.Ok)
                    {
                        throw new InvalidOperationException($"{label}: steady-state iteration {i} failed");
                    }
                });
                Require(mock.StringAllocCalls() == strBefore, $"{label}: steady-state allocated IL2CPP strings");

                Require(client.ResetInputAxes() == UgevrIl2CppCIStatus.Ok && mock.ResetAxesCalls() == 1u,
                    $"{label}: ResetInputAxes failed");
                Require(client.Shutdown() == UgevrIl2CppCIStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: clean Shutdown failed");

                client.Dispose();
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: clean Dispose should free native DLL");
            }

            // 2. Failed-restore during Dispose() defers final disposal, blocks new adaptations/input
            //    with ShuttingDown, keeps RestoreAllCanvases()/Shutdown()/ReadDiagnostics() working on
            //    the SAME client, and frees the native DLL cleanly once retry succeeds!
            mock.ResetAll(0u);
            {
                var client = new Il2CppCanvasInputClient(runtimeDllPath);
                Require(client.Initialize(mock.Handle, marshalFn) == UgevrIl2CppCIStatus.Ok, $"{label}: retry-test init failed");
                Require(client.ConvertOverlayToCamera(mock.OverlayWithCam(), mock.UiCam(), 3.0f) == UgevrIl2CppCIStatus.Ok,
                    $"{label}: adapt MenuCanvas failed");

                mock.SetFlags(kRejectRestoreRenderMode);
                client.Dispose();
                Require(!client.IsDisposed && client.IsDisposePending && client.RetainedNativeLibraryOnDispose,
                    $"{label}: rejected restore during Dispose must defer final disposal and retain DLL");
                Require(mock.ActiveGcHandles() > 0u, $"{label}: GC handles freed prematurely while restore pending");
                Require(client.ConvertOverlayToCamera(mock.OverlayHud(), mock.UiCam(), 1.0f) == UgevrIl2CppCIStatus.ShuttingDown,
                    $"{label}: expected ShuttingDown for new adaptation while disposePending");
                Require(client.GetAxisRaw("Horizontal", out _) == UgevrIl2CppCIStatus.ShuttingDown,
                    $"{label}: expected ShuttingDown for input while disposePending");
                Require(client.ReadDiagnostics(out UgevrIl2CppCIDiagnosticsNative pDiag) == UgevrIl2CppCIStatus.Ok &&
                        pDiag.Initialized == 1 && pDiag.ShuttingDown == 1 && pDiag.AdaptedCanvasCount == 1u,
                    $"{label}: ReadDiagnostics must remain callable on the same client while disposePending");

                // Clear fault and complete cleanup through the SAME client instance!
                mock.SetFlags(0u);
                Require(client.RestoreAllCanvases(out UgevrIl2CppCIRestoreSummaryNative sum) == UgevrIl2CppCIStatus.Ok &&
                        sum.RestoredCount == 1u, $"{label}: same-client RestoreAllCanvases retry failed");
                Require(client.Shutdown() == UgevrIl2CppCIStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: same-client Shutdown retry failed");
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: same-client Shutdown after deferred Dispose must finalize disposal and release DLL");
                Require(client.ReadDiagnostics(out _) == UgevrIl2CppCIStatus.NotInitialized,
                    $"{label}: calls after finalized disposal must return NotInitialized");
            }

            // 3. Callback Busy reentrancy + deterministic paused-after-admission concurrent ReadDiagnostics()
            //    during reentrant Dispose(), followed by same-client Shutdown() finalizing disposal cleanly.
            mock.ResetAll(0u);
            {
                var client = new Il2CppCanvasInputClient(runtimeDllPath);
                Require(client.Initialize(mock.Handle, marshalFn) == UgevrIl2CppCIStatus.Ok, $"{label}: reentrancy init failed");

                var probe = new Il2CppDisposalProbe<UgevrIl2CppCIStatus, UgevrIl2CppCIDiagnosticsNative>();
                mock.CheckReentrantDispose(label,
                    () => client.GetAxisRaw("Horizontal", out float val) == UgevrIl2CppCIStatus.Ok && MathF.Abs(val - 0.6f) < 1e-4f,
                    () => probe.Run(client, ref client.OnDiagnosticsAdmittedForTest, client.ReadDiagnostics),
                    UgevrIl2CppCIStatus.Busy,
                    () => client.ReadDiagnostics(out _),
                    client.Shutdown,
                    () => client.GetKeyInt(32, out _),
                    () => client.RestoreAllCanvases(out _));
                probe.Join(label);
                Require(probe.Status == UgevrIl2CppCIStatus.Ok && probe.Output.Initialized == 1,
                    $"{label}: admitted diagnostics failed during reentrant disposal ({probe.Status})");
                Require(!client.IsDisposed && client.IsDisposePending && client.RetainedNativeLibraryOnDispose,
                    $"{label}: reentrant Dispose must defer final disposal and retain native DLL until cleanup");
                Require(client.GetAxisRaw("Horizontal", out _) == UgevrIl2CppCIStatus.ShuttingDown,
                    $"{label}: new input calls after reentrant Dispose must return ShuttingDown");

                // Complete cleanup through the SAME client instance!
                Require(client.Shutdown() == UgevrIl2CppCIStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: same-client Shutdown after reentrant Dispose failed");
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: same-client Shutdown after reentrant Dispose must finalize disposal cleanly");

            }

            // 4. Stripped icalls fail-closed
            mock.ResetAll(kStripAll);
            using (var stripped = new Il2CppCanvasInputClient(runtimeDllPath))
            {
                Require(stripped.Initialize(mock.Handle, marshalFn) == UgevrIl2CppCIStatus.MissingCapabilities,
                    $"{label}: stripped icalls must fail closed with MissingCapabilities");
            }
        }

        static void RunSessionAdapterSuite(string runtimeDllPath, string mockDllPath, bool isUnity6000)
        {
            string label = isUnity6000 ? "Session_Unity6000" : "Session_Direct2018To2023";
            using var mock = new CanvasInputMockDll(mockDllPath);
            IntPtr marshalFn = isUnity6000 ? mock.MarshalNativeToManaged : IntPtr.Zero;

            // 1. Canvas adaptation + scene transition restore + input polling + wrong-thread guard + 1,000-frame 0 B allocs.
            mock.ResetAll(0u);
            using (var session = new Il2CppCanvasInputSessionAdapter(runtimeDllPath))
            {
                Require(session.Initialize(mock.Handle, marshalFn) == UgevrIl2CppCIStatus.Ok, $"{label}: Initialize failed");

                // Reject NaN / negative plane distance fail-closed
                Require(session.AdaptOverlayCanvas(mock.OverlayHud(), mock.UiCam(), float.NaN) == UgevrIl2CppCIStatus.InvalidValue,
                    $"{label}: NaN planeDistance must fail closed");
                Require(session.AdaptOverlayCanvas(mock.OverlayHud(), mock.UiCam(), -1.0f) == UgevrIl2CppCIStatus.InvalidValue,
                    $"{label}: negative planeDistance must fail closed");

                // Adapt two overlay canvases and restore cleanly on scene transition
                Require(session.AdaptOverlayCanvas(mock.OverlayHud(), mock.UiCam(), 2.5f) == UgevrIl2CppCIStatus.Ok,
                    $"{label}: AdaptOverlayCanvas HUD failed");
                Require(session.AdaptOverlayCanvas(mock.OverlayWithCam(), mock.UiCam(), 3.0f) == UgevrIl2CppCIStatus.Ok,
                    $"{label}: AdaptOverlayCanvas Menu failed");
                Require(session.ReadDiagnostics(out Il2CppCanvasInputSessionDiagnostics diag) == UgevrIl2CppCIStatus.Ok &&
                        diag.AdaptedCanvasCount == 2u && diag.CanvasAdaptations == 2ul,
                    $"{label}: expected 2 adapted canvases");

                Require(session.OnSceneTransition(out UgevrIl2CppCIRestoreSummaryNative sceneSum) == UgevrIl2CppCIStatus.Ok &&
                        sceneSum.RestoredCount == 2u && mock.ActiveGcHandles() == 0u,
                    $"{label}: OnSceneTransition restore failed");
                Require(session.ReadDiagnostics(out diag) == UgevrIl2CppCIStatus.Ok &&
                        diag.AdaptedCanvasCount == 0u && diag.SceneTransitionRestores == 1ul && diag.CanvasRestorations == 2ul,
                    $"{label}: unexpected post-scene-transition diagnostics");

                // Wrong-thread refusal on Canvas/Input/Shutdown while concurrent ReadDiagnostics succeeds
                int wtRc = 0;
                var worker = new Thread(() =>
                {
                    if (session.InspectCanvas(mock.OverlayHud(), out _) != UgevrIl2CppCIStatus.WrongThread) { wtRc = 1; return; }
                    if (session.AdaptOverlayCanvas(mock.OverlayHud(), mock.UiCam(), 1.0f) != UgevrIl2CppCIStatus.WrongThread) { wtRc = 2; return; }
                    if (session.RestoreAllCanvases(out _) != UgevrIl2CppCIStatus.WrongThread) { wtRc = 3; return; }
                    if (session.GetAxisRaw("Horizontal", out _) != UgevrIl2CppCIStatus.WrongThread) { wtRc = 4; return; }
                    if (session.GetKeyInt(32, out _) != UgevrIl2CppCIStatus.WrongThread) { wtRc = 5; return; }
                    if (session.GetMouseButton(0, out _) != UgevrIl2CppCIStatus.WrongThread) { wtRc = 6; return; }
                    if (session.GetMousePosition(out _) != UgevrIl2CppCIStatus.WrongThread) { wtRc = 7; return; }
                    if (session.ResetInputAxes() != UgevrIl2CppCIStatus.WrongThread) { wtRc = 8; return; }
                    if (session.Shutdown() != UgevrIl2CppCIStatus.WrongThread) { wtRc = 9; return; }
                    if (session.ReadDiagnostics(out Il2CppCanvasInputSessionDiagnostics wd) != UgevrIl2CppCIStatus.Ok ||
                        !wd.Initialized || !wd.HasNativeDiagnostics) { wtRc = 10; return; }
                });
                worker.Start();
                Require(worker.Join(TimeSpan.FromSeconds(5)) && wtRc == 0, $"{label}: wrong-thread guard failed (rc={wtRc})");

                // 1,000-frame steady-state 0 B managed allocation check
                for (int w = 0; w < 2; w++)
                {
                    Require(session.InspectCanvas(mock.OverlayHud(), out _) == UgevrIl2CppCIStatus.Ok, $"{label}: warmup inspect failed");
                    Require(session.GetAxisRaw("Horizontal", out _) == UgevrIl2CppCIStatus.Ok, $"{label}: warmup axis failed");
                    Require(session.GetKeyInt(32, out _) == UgevrIl2CppCIStatus.Ok, $"{label}: warmup key failed");
                    Require(session.GetMouseButton(0, out _) == UgevrIl2CppCIStatus.Ok, $"{label}: warmup btn failed");
                    Require(session.GetMousePosition(out _) == UgevrIl2CppCIStatus.Ok, $"{label}: warmup pos failed");
                    Require(session.ReadDiagnostics(out _) == UgevrIl2CppCIStatus.Ok, $"{label}: warmup diag failed");
                }

                NativeMock.CheckSteadyState(label, f =>
                {
                    if (session.InspectCanvas(mock.OverlayHud(), out _) != UgevrIl2CppCIStatus.Ok ||
                        session.GetAxisRaw("Horizontal", out _) != UgevrIl2CppCIStatus.Ok ||
                        session.GetKeyInt(32, out _) != UgevrIl2CppCIStatus.Ok ||
                        session.GetMouseButton(0, out _) != UgevrIl2CppCIStatus.Ok ||
                        session.GetMousePosition(out _) != UgevrIl2CppCIStatus.Ok ||
                        session.ReadDiagnostics(out _) != UgevrIl2CppCIStatus.Ok)
                    {
                        throw new InvalidOperationException($"{label}: 1000-frame steady-state failed at {f}");
                    }
                });

                Require(session.ResetInputAxes() == UgevrIl2CppCIStatus.Ok && mock.ResetAxesCalls() == 1u,
                    $"{label}: ResetInputAxes failed");
                Require(session.Shutdown() == UgevrIl2CppCIStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: clean Shutdown failed");

                session.Dispose();
                Require(session.IsDisposed && !session.RetainedNativeLibraryOnDispose,
                    $"{label}: clean session Dispose must release native DLL");
            }

            // 2. Deferred Dispose() after rejected restore: same adapter recovers cleanly with 0 leaked GC handles.
            mock.ResetAll(0u);
            {
                var session = new Il2CppCanvasInputSessionAdapter(runtimeDllPath);
                Require(session.Initialize(mock.Handle, marshalFn) == UgevrIl2CppCIStatus.Ok, $"{label}: deferred init failed");
                Require(session.AdaptOverlayCanvas(mock.OverlayWithCam(), mock.UiCam(), 2.0f) == UgevrIl2CppCIStatus.Ok,
                    $"{label}: adapt MenuCanvas failed");

                mock.SetFlags(kRejectRestoreRenderMode);
                session.Dispose();
                Require(!session.IsDisposed && session.IsDisposePending && session.IsDraining && session.RetainedNativeLibraryOnDispose,
                    $"{label}: rejected restore during Dispose must defer disposal and retain DLL");
                Require(session.AdaptOverlayCanvas(mock.OverlayHud(), mock.UiCam(), 1.0f) == UgevrIl2CppCIStatus.ShuttingDown,
                    $"{label}: new adaptations while disposePending must return ShuttingDown");
                Require(session.GetAxisRaw("Horizontal", out _) == UgevrIl2CppCIStatus.ShuttingDown,
                    $"{label}: input reads while disposePending must return ShuttingDown");
                Require(mock.ActiveGcHandles() > 0u, $"{label}: GC handles freed prematurely while restore pending");

                mock.SetFlags(0u);
                Require(session.RestoreAllCanvases(out UgevrIl2CppCIRestoreSummaryNative sum) == UgevrIl2CppCIStatus.Ok &&
                        sum.RestoredCount == 1u, $"{label}: same-adapter RestoreAllCanvases retry failed");
                Require(session.Shutdown() == UgevrIl2CppCIStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: same-adapter Shutdown retry failed");
                Require(session.IsDisposed && !session.RetainedNativeLibraryOnDispose,
                    $"{label}: same-adapter Shutdown after deferred Dispose must finalize disposal and release DLL");
            }

            // 3. Reentrant callback Busy + callback-triggered Dispose() deferred until same-adapter Shutdown().
            mock.ResetAll(0u);
            {
                var session = new Il2CppCanvasInputSessionAdapter(runtimeDllPath);
                Require(session.Initialize(mock.Handle, marshalFn) == UgevrIl2CppCIStatus.Ok, $"{label}: callback init failed");

                mock.CheckReentrantDispose(label,
                    () => session.GetAxisRaw("Horizontal", out float val) == UgevrIl2CppCIStatus.Ok && MathF.Abs(val - 0.6f) < 1e-4f,
                    session.Dispose,
                    UgevrIl2CppCIStatus.Busy,
                    () => session.ReadDiagnostics(out _),
                    session.Shutdown,
                    () => session.GetKeyInt(32, out _),
                    () => session.RestoreAllCanvases(out _));
                Require(!session.IsDisposed && session.IsDisposePending && session.IsDraining && session.RetainedNativeLibraryOnDispose,
                    $"{label}: callback Dispose must defer final disposal without deadlock");
                Require(session.GetAxisRaw("Horizontal", out _) == UgevrIl2CppCIStatus.ShuttingDown,
                    $"{label}: new input calls after callback Dispose must return ShuttingDown");
                Require(session.Shutdown() == UgevrIl2CppCIStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: same-adapter Shutdown after callback Dispose failed");
                Require(session.IsDisposed && !session.RetainedNativeLibraryOnDispose,
                    $"{label}: same-adapter Shutdown after callback Dispose must finalize disposal cleanly");
            }
        }

        static int Main(string[] args)
        {
            if (args.Length != 3)
            {
                Console.Error.WriteLine("Usage: Il2CppCanvasInput <UgevrIl2CppCanvasInput.dll> <Mock2021.dll> <Mock6000.dll>");
                return 2;
            }

            Require(sizeof(UgevrIl2CppCIInitParamsNative) == 32, "InitParams size mismatch");
            Require(sizeof(UgevrIl2CppCIVec3Native) == 12, "Vec3 size mismatch");
            Require(sizeof(UgevrIl2CppCICanvasInfoNative) == 120, "CanvasInfo size mismatch");
            Require(sizeof(UgevrIl2CppCIRestoreSummaryNative) == 32, "RestoreSummary size mismatch");
            Require(sizeof(UgevrIl2CppCIDiagnosticsNative) == 120, "Diagnostics size mismatch");

            RunAbiSuite(args[0], args[1], isUnity6000: false);
            RunAbiSuite(args[0], args[2], isUnity6000: true);
            RunSessionAdapterSuite(args[0], args[1], isUnity6000: false);
            RunSessionAdapterSuite(args[0], args[2], isUnity6000: true);

            Console.WriteLine("Il2CppCanvasInputClient + Il2CppCanvasInputSessionAdapter live C#->C++ P/Invoke tests passed (Direct 2018-2023 + Unity 6000 _Injected, 1000-frame 0 B alloc)");
            return 0;
        }
    }
}
