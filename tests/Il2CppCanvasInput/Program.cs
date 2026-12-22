using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr.Il2Cpp;

namespace Ugevr.Il2CppCanvasInputTests
{
    static unsafe class Program
    {
        const uint kStripAll = 1u << 0;
        const uint kRejectRestoreRenderMode = 1u << 1;

        static Il2CppCanvasInputClient s_activeCallbackClient;
        static Il2CppCanvasInputSessionAdapter s_activeCallbackSession;
        static bool s_sessionCallbackSawBusy;
        static bool s_sessionCallbackTriggerDispose;
        static bool s_callbackInvoked;
        static bool s_callbackSawBusyDiag;
        static bool s_callbackSawBusyShutdown;
        static bool s_callbackSawBusyKey;
        static bool s_callbackSawBusyRestoreAll;
        static bool s_callbackTriggerReentrantDispose;
        static ManualResetEventSlim s_diagAdmitted;
        static ManualResetEventSlim s_releaseDiagAfterDispose;
        static Thread s_concurrentDiagThread;
        static UgevrIl2CppCIStatus s_concurrentDiagStatus;
        static UgevrIl2CppCIDiagnosticsNative s_concurrentDiagOutput;
        static Exception s_concurrentDiagException;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static void ReentrancyNativeCallback()
        {
            s_callbackInvoked = true;
            Il2CppCanvasInputClient client = s_activeCallbackClient;
            if (client == null) return;

            s_callbackSawBusyDiag = client.ReadDiagnostics(out _) == UgevrIl2CppCIStatus.Busy;
            s_callbackSawBusyShutdown = client.Shutdown() == UgevrIl2CppCIStatus.Busy;
            s_callbackSawBusyKey = client.GetKeyInt(32, out _) == UgevrIl2CppCIStatus.Busy;
            s_callbackSawBusyRestoreAll = client.RestoreAllCanvases(out _) == UgevrIl2CppCIStatus.Busy;

            if (s_callbackTriggerReentrantDispose)
            {
                // Arm admission hook ONLY for the concurrent thread after owner-thread Busy checks above.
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

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static void SessionReentrancyNativeCallback()
        {
            s_callbackInvoked = true;
            Il2CppCanvasInputSessionAdapter session = s_activeCallbackSession;
            if (session == null) return;

            bool b1 = session.ReadDiagnostics(out _) == UgevrIl2CppCIStatus.Busy;
            bool b2 = session.Shutdown() == UgevrIl2CppCIStatus.Busy;
            bool b3 = session.GetKeyInt(32, out _) == UgevrIl2CppCIStatus.Busy;
            bool b4 = session.RestoreAllCanvases(out _) == UgevrIl2CppCIStatus.Busy;
            s_sessionCallbackSawBusy = b1 && b2 && b3 && b4;

            if (s_sessionCallbackTriggerDispose)
            {
                session.Dispose();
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
            readonly delegate* unmanaged[Cdecl]<uint, void> fnResetAll;
            readonly delegate* unmanaged[Cdecl]<uint, void> fnSetFlags;
            readonly delegate* unmanaged[Cdecl]<IntPtr, void> fnSetReentrancyHook;
            readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetOverlayHud;
            readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetOverlayWithCam;
            readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetUiCam;
            readonly delegate* unmanaged[Cdecl]<uint> fnStringAllocCalls;
            readonly delegate* unmanaged[Cdecl]<uint> fnActiveGcHandles;
            readonly delegate* unmanaged[Cdecl]<uint> fnResetAxesCalls;

            public MockDll(string path)
            {
                Handle = NativeLibrary.Load(path);
                MarshalNativeToManaged = NativeLibrary.GetExport(Handle, "MockMarshalNativeToManaged");
                fnResetAll = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockResetAll");
                fnSetFlags = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockSetFlags");
                fnSetReentrancyHook = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(Handle, "MockSetReentrancyHook");
                fnGetOverlayHud = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(Handle, "MockGetOverlayHud");
                fnGetOverlayWithCam = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(Handle, "MockGetOverlayWithCam");
                fnGetUiCam = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(Handle, "MockGetUiCam");
                fnStringAllocCalls = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockStringAllocCalls");
                fnActiveGcHandles = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockActiveGcHandles");
                fnResetAxesCalls = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockResetAxesCalls");
            }

            public void ResetAll(uint flags) => fnResetAll(flags);
            public void SetFlags(uint flags) => fnSetFlags(flags);
            public void SetReentrancyHook(IntPtr hook) => fnSetReentrancyHook(hook);
            public IntPtr OverlayHud() => fnGetOverlayHud();
            public IntPtr OverlayWithCam() => fnGetOverlayWithCam();
            public IntPtr UiCam() => fnGetUiCam();
            public uint StringAllocCalls() => fnStringAllocCalls();
            public uint ActiveGcHandles() => fnActiveGcHandles();
            public uint ResetAxesCalls() => fnResetAxesCalls();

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
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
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
                }
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                Require(allocDelta == 0L, $"{label}: 1000-frame steady-state allocated {allocDelta} bytes (expected 0)");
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

                s_diagAdmitted = new ManualResetEventSlim(false);
                s_releaseDiagAfterDispose = new ManualResetEventSlim(false);
                s_concurrentDiagThread = null;
                s_concurrentDiagStatus = UgevrIl2CppCIStatus.InternalError;
                s_concurrentDiagOutput = default;
                s_concurrentDiagException = null;

                s_activeCallbackClient = client;
                s_callbackInvoked = false;
                s_callbackSawBusyDiag = false;
                s_callbackSawBusyShutdown = false;
                s_callbackSawBusyKey = false;
                s_callbackSawBusyRestoreAll = false;
                s_callbackTriggerReentrantDispose = true;

                mock.SetReentrancyHook((IntPtr)(delegate* unmanaged[Cdecl]<void>)&ReentrancyNativeCallback);
                UgevrIl2CppCIStatus axisSt = client.GetAxisRaw("Horizontal", out float val);
                mock.SetReentrancyHook(IntPtr.Zero);
                s_activeCallbackClient = null;
                s_callbackTriggerReentrantDispose = false;

                Require(s_concurrentDiagThread != null && s_concurrentDiagThread.Join(TimeSpan.FromSeconds(5)),
                    $"{label}: concurrent ReadDiagnostics thread failed to finish");
                Require(s_concurrentDiagException == null, $"{label}: concurrent ReadDiagnostics threw {s_concurrentDiagException}");
                Require(s_concurrentDiagStatus == UgevrIl2CppCIStatus.Ok && s_concurrentDiagOutput.Initialized == 1,
                    $"{label}: admitted concurrent ReadDiagnostics failed after reentrant Dispose (status={s_concurrentDiagStatus})");
                Require(axisSt == UgevrIl2CppCIStatus.Ok && MathF.Abs(val - 0.6f) < 1e-4f && s_callbackInvoked,
                    $"{label}: reentrant callback GetAxisRaw did not complete");
                Require(s_callbackSawBusyDiag && s_callbackSawBusyShutdown && s_callbackSawBusyKey && s_callbackSawBusyRestoreAll,
                    $"{label}: expected Busy on reentrant ReadDiagnostics/Shutdown/GetKeyInt/RestoreAllCanvases");
                Require(!client.IsDisposed && client.IsDisposePending && client.RetainedNativeLibraryOnDispose,
                    $"{label}: reentrant Dispose must defer final disposal and retain native DLL until cleanup");
                Require(client.GetAxisRaw("Horizontal", out _) == UgevrIl2CppCIStatus.ShuttingDown,
                    $"{label}: new input calls after reentrant Dispose must return ShuttingDown");

                // Complete cleanup through the SAME client instance!
                Require(client.Shutdown() == UgevrIl2CppCIStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: same-client Shutdown after reentrant Dispose failed");
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: same-client Shutdown after reentrant Dispose must finalize disposal cleanly");

                s_diagAdmitted.Dispose();
                s_releaseDiagAfterDispose.Dispose();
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
            using var mock = new MockDll(mockDllPath);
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

                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 0; f < 1000; f++)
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
                }
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                Require(allocDelta == 0L, $"{label}: 1000-frame steady-state allocated {allocDelta} bytes (expected 0)");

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

                s_activeCallbackSession = session;
                s_callbackInvoked = false;
                s_sessionCallbackSawBusy = false;
                s_sessionCallbackTriggerDispose = true;

                mock.SetReentrancyHook((IntPtr)(delegate* unmanaged[Cdecl]<void>)&SessionReentrancyNativeCallback);
                UgevrIl2CppCIStatus axisSt = session.GetAxisRaw("Horizontal", out float val);
                mock.SetReentrancyHook(IntPtr.Zero);
                s_activeCallbackSession = null;
                s_sessionCallbackTriggerDispose = false;

                Require(axisSt == UgevrIl2CppCIStatus.Ok && MathF.Abs(val - 0.6f) < 1e-4f &&
                        s_callbackInvoked && s_sessionCallbackSawBusy,
                    $"{label}: callback reentrancy Busy checks failed");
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
