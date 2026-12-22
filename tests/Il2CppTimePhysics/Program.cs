using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr.Il2Cpp;

namespace Ugevr.Il2CppTimePhysicsTests
{
    static unsafe class Program
    {
        const uint kStripAll = 1u << 0;
        const uint kRoundRestoreNearby = 1u << 7;

        static Il2CppTimeAndPhysicsClient s_activeCallbackClient;
        static bool s_callbackInvoked;
        static bool s_callbackSawBusyDiag;
        static bool s_callbackSawBusyShutdown;
        static bool s_callbackSawBusyTelemetry;
        static bool s_callbackSawBusyApply;
        static bool s_callbackSawBusyRestore;
        static bool s_callbackTriggerReentrantDispose;
        static ManualResetEventSlim s_diagAdmitted;
        static ManualResetEventSlim s_releaseDiagAfterDispose;
        static Thread s_concurrentDiagThread;
        static UgevrIl2CppTimeStatus s_concurrentDiagStatus;
        static UgevrIl2CppTimeDiagnosticsNative s_concurrentDiagOutput;
        static Exception s_concurrentDiagException;

        // Cross-client callback disposal deadlock regression state:
        // clientA holds native g_stateLock exclusive inside ReadTelemetry() -> callback spawns
        // background thread calling clientB.ReadDiagnostics() (blocks on native g_stateLock) ->
        // callback calls clientB.Dispose() (and idle clientC.Dispose()) without deadlocking.
        static Il2CppTimeAndPhysicsClient s_crossClientB;
        static Il2CppTimeAndPhysicsClient s_crossClientC;
        static bool s_crossCallbackInvoked;
        static bool s_crossCallbackSawBDeferred;
        static bool s_crossCallbackSawBRejectedNewCall;
        static bool s_crossCallbackSawCImmediateUnload;
        static ManualResetEventSlim s_crossDiagAdmitted;
        static Thread s_crossDiagThread;
        static UgevrIl2CppTimeStatus s_crossDiagStatus;
        static UgevrIl2CppTimeDiagnosticsNative s_crossDiagOutput;
        static Exception s_crossDiagException;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static void CrossClientDisposalNativeCallback()
        {
            if (s_crossCallbackInvoked) return;
            s_crossCallbackInvoked = true;

            Il2CppTimeAndPhysicsClient clientB = s_crossClientB;
            Il2CppTimeAndPhysicsClient clientC = s_crossClientC;
            if (clientB == null) return;

            int hookArmed = 1;
            clientB.OnDiagnosticsAdmittedForTest = () =>
            {
                if (Interlocked.Exchange(ref hookArmed, 0) == 1)
                {
                    s_crossDiagAdmitted.Set();
                }
            };

            s_crossDiagThread = new Thread(() =>
            {
                try
                {
                    // Admitted on B, then genuinely blocks on native g_stateLock (held exclusive by clientA!).
                    s_crossDiagStatus = clientB.ReadDiagnostics(out s_crossDiagOutput);
                }
                catch (Exception ex)
                {
                    s_crossDiagException = ex;
                }
            });
            s_crossDiagThread.Start();

            if (!s_crossDiagAdmitted.Wait(TimeSpan.FromSeconds(5)))
            {
                s_crossDiagException = new TimeoutException("Timed out waiting for cross-client B ReadDiagnostics admission.");
                return;
            }

            // Give background thread time to enter native UgevrIl2CppTime_ReadDiagnostics and block on g_stateLock.
            Thread.Sleep(25);

            // Disposing non-owning B from inside A's native callback must NOT deadlock waiting for B's ReadDiagnostics!
            clientB.Dispose();
            s_crossCallbackSawBDeferred = clientB.IsDisposePending && !clientB.IsDisposed && clientB.RetainedNativeLibraryOnDispose;
            s_crossCallbackSawBRejectedNewCall = clientB.ReadDiagnostics(out _) == UgevrIl2CppTimeStatus.NotInitialized;

            // Also verify an idle non-owning client C (0 active calls) finishes unloading cleanly without blocking.
            if (clientC != null)
            {
                clientC.Dispose();
                s_crossCallbackSawCImmediateUnload = clientC.IsDisposed && !clientC.RetainedNativeLibraryOnDispose;
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static void ReentrancyNativeCallback()
        {
            s_callbackInvoked = true;
            Il2CppTimeAndPhysicsClient client = s_activeCallbackClient;
            if (client == null) return;

            s_callbackSawBusyDiag = client.ReadDiagnostics(out _) == UgevrIl2CppTimeStatus.Busy;
            s_callbackSawBusyShutdown = client.Shutdown() == UgevrIl2CppTimeStatus.Busy;
            s_callbackSawBusyTelemetry = client.ReadTelemetry(out _) == UgevrIl2CppTimeStatus.Busy;
            s_callbackSawBusyApply = client.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTimeStatus.Busy;
            s_callbackSawBusyRestore = client.RestoreFixedDeltaTime() == UgevrIl2CppTimeStatus.Busy;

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

        static bool Near(float a, float b) => MathF.Abs(a - b) <= 1e-4f;

        sealed unsafe class MockDll : IDisposable
        {
            public IntPtr Handle { get; private set; }
            readonly delegate* unmanaged[Cdecl]<uint, void> fnResetState;
            readonly delegate* unmanaged[Cdecl]<uint, void> fnSetFlags;
            readonly delegate* unmanaged[Cdecl]<IntPtr, void> fnSetReentrancyHook;
            readonly delegate* unmanaged[Cdecl]<float> fnGetFixedDeltaTimeDirect;
            readonly delegate* unmanaged[Cdecl]<uint> fnGetSetterCalls;

            public MockDll(string path)
            {
                Handle = NativeLibrary.Load(path);
                fnResetState = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockResetState");
                fnSetFlags = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockSetFlags");
                fnSetReentrancyHook = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(Handle, "MockSetReentrancyHook");
                fnGetFixedDeltaTimeDirect = (delegate* unmanaged[Cdecl]<float>)NativeLibrary.GetExport(Handle, "MockGetFixedDeltaTimeDirect");
                fnGetSetterCalls = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockGetSetterCalls");
            }

            public void ResetState(uint flags) => fnResetState(flags);
            public void SetFlags(uint flags) => fnSetFlags(flags);
            public void SetReentrancyHook(IntPtr hook) => fnSetReentrancyHook(hook);
            public float GetFixedDeltaTimeDirect() => fnGetFixedDeltaTimeDirect();
            public uint GetSetterCalls() => fnGetSetterCalls();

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

            // 1. ABI/size validation + telemetry + 50 Hz -> 90/120 Hz apply + 1,000-frame 0 B allocs + exact restore.
            mock.ResetState(0u);
            using (var client = new Il2CppTimeAndPhysicsClient(runtimeDllPath))
            {
                Require(client.LoadedAbiVersion == Il2CppTimeAndPhysicsClient.ExpectedAbiVersion, $"{label}: ABI mismatch");

                UgevrIl2CppTimeInitParamsNative badVer = default;
                badVer.StructSize = (uint)sizeof(UgevrIl2CppTimeInitParamsNative);
                badVer.AbiVersion = 99u;
                badVer.GameAssemblyModule = mock.Handle;
                Require(client.InitializeRaw(ref badVer) == UgevrIl2CppTimeStatus.AbiVersionMismatch,
                    $"{label}: expected AbiVersionMismatch");

                UgevrIl2CppTimeInitParamsNative badSz = default;
                badSz.StructSize = 12u;
                badSz.AbiVersion = Il2CppTimeAndPhysicsClient.ExpectedAbiVersion;
                badSz.GameAssemblyModule = mock.Handle;
                Require(client.InitializeRaw(ref badSz) == UgevrIl2CppTimeStatus.StructSizeMismatch,
                    $"{label}: expected StructSizeMismatch");

                Require(client.Initialize(mock.Handle, UgevrIl2CppTimeAbiMode.Auto) == UgevrIl2CppTimeStatus.Ok &&
                        client.OwnsNativeSession,
                    $"{label}: Initialize failed");
                Require(client.Initialize(mock.Handle, UgevrIl2CppTimeAbiMode.Auto) == UgevrIl2CppTimeStatus.AlreadyInitialized,
                    $"{label}: expected AlreadyInitialized");

                Require(client.ReadTelemetry(out UgevrIl2CppTimeTelemetryNative tel) == UgevrIl2CppTimeStatus.Ok &&
                        tel.HasDeltaTime == 1 && tel.HasFixedDeltaTime == 1 && tel.HasFrameCount == 1 &&
                        tel.FixedDeltaTime == 0.02f,
                    $"{label}: initial telemetry mismatch");

                // Invalid values refused with 0 setter calls.
                Require(client.ApplyFixedDeltaTime(float.NaN) == UgevrIl2CppTimeStatus.InvalidValue, $"{label}: NaN");
                Require(client.ApplyFixedDeltaTime(1.0f / 250.0f) == UgevrIl2CppTimeStatus.InvalidValue, $"{label}: <1/240s");
                Require(client.ApplyFixedDeltaTime(1.0f / 20.0f) == UgevrIl2CppTimeStatus.InvalidValue, $"{label}: >1/30s");
                Require(client.ApplyRefreshRateHz(29.0f) == UgevrIl2CppTimeStatus.InvalidValue, $"{label}: <30Hz");
                Require(client.ApplyRefreshRateHz(241.0f) == UgevrIl2CppTimeStatus.InvalidValue, $"{label}: >240Hz");
                Require(mock.GetSetterCalls() == 0u, $"{label}: invalid values must perform 0 setter calls");

                Require(client.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTimeStatus.Ok &&
                        Near(mock.GetFixedDeltaTimeDirect(), 1.0f / 90.0f),
                    $"{label}: Apply 90 Hz failed");
                Require(client.ApplyRefreshRateHz(120.0f) == UgevrIl2CppTimeStatus.Ok &&
                        Near(mock.GetFixedDeltaTimeDirect(), 1.0f / 120.0f),
                    $"{label}: Apply 120 Hz failed");

                // Wrong-thread refusal + concurrent ReadDiagnostics.
                UgevrIl2CppTimeStatus wtTel = UgevrIl2CppTimeStatus.Ok;
                UgevrIl2CppTimeStatus wtApply = UgevrIl2CppTimeStatus.Ok;
                UgevrIl2CppTimeStatus wtRestore = UgevrIl2CppTimeStatus.Ok;
                UgevrIl2CppTimeStatus wtShut = UgevrIl2CppTimeStatus.Ok;
                UgevrIl2CppTimeStatus bgDiagSt = UgevrIl2CppTimeStatus.Busy;
                UgevrIl2CppTimeDiagnosticsNative bgDiag = default;
                var bg = new Thread(() =>
                {
                    wtTel = client.ReadTelemetry(out _);
                    wtApply = client.ApplyRefreshRateHz(90.0f);
                    wtRestore = client.RestoreFixedDeltaTime();
                    wtShut = client.Shutdown();
                    bgDiagSt = client.ReadDiagnostics(out bgDiag);
                });
                bg.Start();
                bg.Join();
                Require(wtTel == UgevrIl2CppTimeStatus.WrongThread &&
                        wtApply == UgevrIl2CppTimeStatus.WrongThread &&
                        wtRestore == UgevrIl2CppTimeStatus.WrongThread &&
                        wtShut == UgevrIl2CppTimeStatus.WrongThread,
                    $"{label}: wrong-thread refusal failed");
                Require(bgDiagSt == UgevrIl2CppTimeStatus.Ok && bgDiag.Initialized == 1 &&
                        bgDiag.OverrideActive == 1 && bgDiag.OriginalFixedDeltaTime == 0.02f &&
                        bgDiag.AbiMode == (isUnity6000 ? 2u : 1u),
                    $"{label}: concurrent ReadDiagnostics mismatch");

                // 1,000-frame steady-state 0 B managed allocation check across ReadTelemetry + ApplyRefreshRateHz + ReadDiagnostics.
                for (int w = 0; w < 5; w++)
                {
                    Require(client.ReadTelemetry(out _) == UgevrIl2CppTimeStatus.Ok, $"{label}: warmup tel");
                    Require(client.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTimeStatus.Ok, $"{label}: warmup apply");
                    Require(client.ReadDiagnostics(out _) == UgevrIl2CppTimeStatus.Ok, $"{label}: warmup diag");
                }
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
                {
                    if (client.ReadTelemetry(out UgevrIl2CppTimeTelemetryNative t) != UgevrIl2CppTimeStatus.Ok ||
                        t.HasFixedDeltaTime != 1 ||
                        client.ApplyRefreshRateHz((i & 1) == 0 ? 90.0f : 120.0f) != UgevrIl2CppTimeStatus.Ok ||
                        client.ReadDiagnostics(out _) != UgevrIl2CppTimeStatus.Ok)
                    {
                        throw new InvalidOperationException($"{label}: 1000-frame steady-state loop failed at {i}");
                    }
                }
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                Require(allocDelta == 0L, $"{label}: expected 0 B across 1,000 steady-state frames, got {allocDelta} B");

                Require(client.RestoreFixedDeltaTime() == UgevrIl2CppTimeStatus.Ok &&
                        mock.GetFixedDeltaTimeDirect() == 0.02f,
                    $"{label}: RestoreFixedDeltaTime failed to restore exact 0.02f");
                Require(client.Shutdown() == UgevrIl2CppTimeStatus.Ok && !client.OwnsNativeSession,
                    $"{label}: clean Shutdown failed");
            }

            // 2. Nearby-value (0.02005f vs 0.02f) exact-restore retryable Shutdown + deferred Dispose recovery on the SAME client!
            mock.ResetState(0u);
            {
                var client = new Il2CppTimeAndPhysicsClient(runtimeDllPath);
                Require(client.Initialize(mock.Handle) == UgevrIl2CppTimeStatus.Ok, $"{label}: deferred dispose init failed");
                Require(client.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTimeStatus.Ok, $"{label}: deferred dispose apply failed");

                mock.SetFlags(kRoundRestoreNearby);
                client.Dispose();

                Require(client.IsDisposePending && !client.IsDisposed && client.RetainedNativeLibraryOnDispose &&
                        client.OwnsNativeSession && mock.GetFixedDeltaTimeDirect() == 0.02005f,
                    $"{label}: nearby-rounded restore Dispose must defer and retain DLL");
                Require(client.ApplyRefreshRateHz(120.0f) == UgevrIl2CppTimeStatus.ShuttingDown &&
                        client.ApplyFixedDeltaTime(1.0f / 90.0f) == UgevrIl2CppTimeStatus.ShuttingDown,
                    $"{label}: Apply* must reject with ShuttingDown during deferred Dispose");
                Require(client.ReadTelemetry(out UgevrIl2CppTimeTelemetryNative qt) == UgevrIl2CppTimeStatus.Ok &&
                        qt.FixedDeltaTime == 0.02005f,
                    $"{label}: ReadTelemetry must remain callable during deferred Dispose");

                mock.SetFlags(0u);
                Require(client.RestoreFixedDeltaTime() == UgevrIl2CppTimeStatus.Ok &&
                        mock.GetFixedDeltaTimeDirect() == 0.02f,
                    $"{label}: RestoreFixedDeltaTime retry while disposePending failed");
                Require(client.Shutdown() == UgevrIl2CppTimeStatus.Ok && !client.OwnsNativeSession,
                    $"{label}: final Shutdown retry failed");
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: client must finalize disposal and unload DLL once cleanup succeeds");
            }

            // 3. Reentrant Busy + reentrant Dispose() with paused concurrent ReadDiagnostics admission.
            mock.ResetState(0u);
            {
                var client = new Il2CppTimeAndPhysicsClient(runtimeDllPath);
                Require(client.Initialize(mock.Handle) == UgevrIl2CppTimeStatus.Ok, $"{label}: reentrancy init failed");
                Require(client.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTimeStatus.Ok, $"{label}: reentrancy apply failed");

                s_activeCallbackClient = client;
                s_callbackInvoked = false;
                s_callbackSawBusyDiag = false;
                s_callbackSawBusyShutdown = false;
                s_callbackSawBusyTelemetry = false;
                s_callbackSawBusyApply = false;
                s_callbackSawBusyRestore = false;
                s_callbackTriggerReentrantDispose = true;
                s_diagAdmitted = new ManualResetEventSlim(false);
                s_releaseDiagAfterDispose = new ManualResetEventSlim(false);
                s_concurrentDiagThread = null;
                s_concurrentDiagException = null;

                delegate* unmanaged[Cdecl]<void> hookPtr = &ReentrancyNativeCallback;
                mock.SetReentrancyHook((IntPtr)hookPtr);

                Require(client.ReadTelemetry(out _) == UgevrIl2CppTimeStatus.Ok,
                    $"{label}: ReadTelemetry with reentrancy hook failed");
                mock.SetReentrancyHook(IntPtr.Zero);
                s_activeCallbackClient = null;
                s_callbackTriggerReentrantDispose = false;

                Require(s_concurrentDiagThread != null, $"{label}: concurrent diag thread not started");
                s_concurrentDiagThread.Join();
                s_diagAdmitted.Dispose();
                s_releaseDiagAfterDispose.Dispose();

                Require(s_callbackInvoked && s_callbackSawBusyDiag && s_callbackSawBusyShutdown &&
                        s_callbackSawBusyTelemetry && s_callbackSawBusyApply && s_callbackSawBusyRestore,
                    $"{label}: reentrant Busy checks failed");
                Require(s_concurrentDiagException == null &&
                        s_concurrentDiagStatus == UgevrIl2CppTimeStatus.Ok &&
                        s_concurrentDiagOutput.Initialized == 1,
                    $"{label}: concurrent admitted ReadDiagnostics failed during reentrant Dispose: {s_concurrentDiagException}");

                Require(client.IsDisposePending && !client.IsDisposed && client.RetainedNativeLibraryOnDispose,
                    $"{label}: reentrant Dispose must defer cleanly");
                Require(client.Shutdown() == UgevrIl2CppTimeStatus.Ok && mock.GetFixedDeltaTimeDirect() == 0.02f,
                    $"{label}: owner Shutdown after reentrant Dispose failed");
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: client must unload DLL after owner Shutdown");
            }

            // 4. Two-client session ownership isolation: non-owning client B fails closed with NotInitialized
            //    on all session calls (0 writes) and releases only its own DLL ref on Shutdown/Dispose.
            mock.ResetState(0u);
            using (var clientA = new Il2CppTimeAndPhysicsClient(runtimeDllPath))
            {
                Require(clientA.Initialize(mock.Handle) == UgevrIl2CppTimeStatus.Ok && clientA.OwnsNativeSession,
                    $"{label}: clientA init failed");
                Require(clientA.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTimeStatus.Ok,
                    $"{label}: clientA apply 90 Hz failed");

                var clientB = new Il2CppTimeAndPhysicsClient(runtimeDllPath);
                Require(clientB.Initialize(mock.Handle) == UgevrIl2CppTimeStatus.AlreadyInitialized &&
                        !clientB.OwnsNativeSession,
                    $"{label}: clientB must receive AlreadyInitialized and not own session");

                uint settersBeforeB = mock.GetSetterCalls();
                Require(clientB.ReadTelemetry(out UgevrIl2CppTimeTelemetryNative bTel) == UgevrIl2CppTimeStatus.NotInitialized &&
                        bTel.HasFixedDeltaTime == 0 && bTel.FixedDeltaTime == 0.0f,
                    $"{label}: non-owning clientB ReadTelemetry must fail closed with NotInitialized");
                Require(clientB.ApplyFixedDeltaTime(1.0f / 60.0f) == UgevrIl2CppTimeStatus.NotInitialized,
                    $"{label}: non-owning clientB ApplyFixedDeltaTime must fail closed with NotInitialized");
                Require(clientB.ApplyRefreshRateHz(60.0f) == UgevrIl2CppTimeStatus.NotInitialized,
                    $"{label}: non-owning clientB ApplyRefreshRateHz must fail closed with NotInitialized");
                Require(clientB.RestoreFixedDeltaTime() == UgevrIl2CppTimeStatus.NotInitialized,
                    $"{label}: non-owning clientB RestoreFixedDeltaTime must fail closed with NotInitialized");
                Require(mock.GetSetterCalls() == settersBeforeB,
                    $"{label}: non-owning clientB must perform ZERO native setter calls");

                Require(clientB.Shutdown() == UgevrIl2CppTimeStatus.Ok,
                    $"{label}: non-owning clientB Shutdown must be a safe no-op");
                clientB.Dispose();
                Require(clientB.IsDisposed && !clientB.RetainedNativeLibraryOnDispose,
                    $"{label}: non-owning clientB Dispose must release its own DLL ref cleanly");

                // Verify clientA's session is completely intact at 90 Hz and continues applying 120 Hz -> exact 0.02f restore!
                Require(Near(mock.GetFixedDeltaTimeDirect(), 1.0f / 90.0f),
                    $"{label}: clientB disposal must not restore clientA's 90 Hz fixedDeltaTime");
                Require(clientA.ApplyRefreshRateHz(120.0f) == UgevrIl2CppTimeStatus.Ok &&
                        Near(mock.GetFixedDeltaTimeDirect(), 1.0f / 120.0f),
                    $"{label}: clientA must continue applying 120 Hz after clientB disposal");
                Require(clientA.Shutdown() == UgevrIl2CppTimeStatus.Ok && !clientA.OwnsNativeSession &&
                        mock.GetFixedDeltaTimeDirect() == 0.02f,
                    $"{label}: clientA final Shutdown must restore exact 0.02f");
            }

            // 4b. Cross-client callback disposal deadlock regression:
            //     clientA holds native ABI lock inside ReadTelemetry() -> background thread calls
            //     non-owning clientB.ReadDiagnostics() (admitted, blocked on native lock) -> A's callback
            //     calls clientB.Dispose() (and idle clientC.Dispose()) -> zero deadlock, B's ReadDiagnostics()
            //     finishes Ok after A's callback returns, and B automatically finalizes/unloads on exit!
            mock.ResetState(0u);
            using (var clientA = new Il2CppTimeAndPhysicsClient(runtimeDllPath))
            {
                Require(clientA.Initialize(mock.Handle) == UgevrIl2CppTimeStatus.Ok && clientA.OwnsNativeSession,
                    $"{label}: cross-client clientA init failed");
                Require(clientA.ApplyRefreshRateHz(90.0f) == UgevrIl2CppTimeStatus.Ok,
                    $"{label}: cross-client clientA apply 90 Hz failed");

                var clientB = new Il2CppTimeAndPhysicsClient(runtimeDllPath);
                Require(clientB.Initialize(mock.Handle) == UgevrIl2CppTimeStatus.AlreadyInitialized &&
                        !clientB.OwnsNativeSession,
                    $"{label}: cross-client clientB must be non-owning");

                var clientC = new Il2CppTimeAndPhysicsClient(runtimeDllPath);
                Require(clientC.Initialize(mock.Handle) == UgevrIl2CppTimeStatus.AlreadyInitialized &&
                        !clientC.OwnsNativeSession,
                    $"{label}: cross-client clientC must be non-owning");

                s_crossClientB = clientB;
                s_crossClientC = clientC;
                s_crossCallbackInvoked = false;
                s_crossCallbackSawBDeferred = false;
                s_crossCallbackSawBRejectedNewCall = false;
                s_crossCallbackSawCImmediateUnload = false;
                s_crossDiagAdmitted = new ManualResetEventSlim(false);
                s_crossDiagThread = null;
                s_crossDiagStatus = UgevrIl2CppTimeStatus.Busy;
                s_crossDiagOutput = default;
                s_crossDiagException = null;

                delegate* unmanaged[Cdecl]<void> crossHookPtr = &CrossClientDisposalNativeCallback;
                mock.SetReentrancyHook((IntPtr)crossHookPtr);

                Require(clientA.ReadTelemetry(out _) == UgevrIl2CppTimeStatus.Ok,
                    $"{label}: cross-client ReadTelemetry failed");
                mock.SetReentrancyHook(IntPtr.Zero);
                clientB.OnDiagnosticsAdmittedForTest = null;
                s_crossClientB = null;
                s_crossClientC = null;

                Require(s_crossDiagThread != null, $"{label}: cross-client diag thread not started");
                Require(s_crossDiagThread.Join(TimeSpan.FromSeconds(5)),
                    $"{label}: cross-client diag thread deadlocked or timed out");
                s_crossDiagAdmitted.Dispose();

                Require(s_crossCallbackInvoked && s_crossCallbackSawBDeferred &&
                        s_crossCallbackSawBRejectedNewCall && s_crossCallbackSawCImmediateUnload,
                    $"{label}: cross-client callback assertions failed (invoked={s_crossCallbackInvoked}, deferred={s_crossCallbackSawBDeferred}, rejected={s_crossCallbackSawBRejectedNewCall}, cUnloaded={s_crossCallbackSawCImmediateUnload})");
                Require(s_crossDiagException == null &&
                        s_crossDiagStatus == UgevrIl2CppTimeStatus.Ok &&
                        s_crossDiagOutput.Initialized == 1 &&
                        s_crossDiagOutput.OverrideActive == 1,
                    $"{label}: cross-client B ReadDiagnostics failed: status={s_crossDiagStatus}, ex={s_crossDiagException}");
                Require(clientB.IsDisposed && !clientB.RetainedNativeLibraryOnDispose,
                    $"{label}: clientB must finish unloading automatically after its in-flight ReadDiagnostics exits");

                // clientA's session remains fully intact and restores exact 0.02f on shutdown.
                Require(Near(mock.GetFixedDeltaTimeDirect(), 1.0f / 90.0f),
                    $"{label}: cross-client B/C disposal must not affect clientA's 90 Hz fixedDeltaTime");
                Require(clientA.ApplyRefreshRateHz(120.0f) == UgevrIl2CppTimeStatus.Ok &&
                        Near(mock.GetFixedDeltaTimeDirect(), 1.0f / 120.0f),
                    $"{label}: clientA must continue applying 120 Hz after cross-client B/C disposal");
                Require(clientA.Shutdown() == UgevrIl2CppTimeStatus.Ok && !clientA.OwnsNativeSession &&
                        mock.GetFixedDeltaTimeDirect() == 0.02f,
                    $"{label}: cross-client clientA final Shutdown must restore exact 0.02f");
            }

            // 5. Stripped icalls fail closed.
            mock.ResetState(kStripAll);
            using (var client = new Il2CppTimeAndPhysicsClient(runtimeDllPath))
            {
                Require(client.Initialize(mock.Handle) == UgevrIl2CppTimeStatus.MissingCapabilities &&
                        !client.OwnsNativeSession,
                    $"{label}: stripped icalls must fail closed");
            }

            Console.WriteLine($"Il2CppTimeAndPhysicsClient live P/Invoke suite passed ({label}, 1000-frame 0 B allocs)");
        }

        static int Main(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("Usage: Il2CppTimePhysics.exe <runtimeDll> <mock2021Dll> <mock6000Dll>");
                return 2;
            }

            try
            {
                RunSuite(args[0], args[1], isUnity6000: false);
                RunSuite(args[0], args[2], isUnity6000: true);
                Console.WriteLine("All Il2CppTimeAndPhysicsClient live C#->C++ tests passed (Direct 2018-2023 + Unity 6000 _Injected)");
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
