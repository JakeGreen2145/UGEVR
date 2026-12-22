using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr.Il2Cpp;

namespace Ugevr.Il2CppCameraRigTests
{
    static unsafe class Program
    {
        const uint kStripAll = 1u << 0;
        const uint kRejectRestoreWrite = 1u << 2;

        static Il2CppCameraRigClient s_activeCallbackClient;
        static Il2CppCameraRigSessionAdapter s_activeCallbackSession;
        static bool s_sessionCallbackSawBusy;
        static bool s_sessionCallbackTriggerDispose;
        static IntPtr s_reenterMount;
        static bool s_callbackInvoked;
        static bool s_callbackSawBusyDiag;
        static bool s_callbackSawBusyShutdown;
        static bool s_callbackSawBusyReadLocal;
        static bool s_callbackSawBusyRestoreAll;
        static bool s_callbackTriggerReentrantDispose;
        static ManualResetEventSlim s_diagAdmitted;
        static ManualResetEventSlim s_releaseDiagAfterDispose;
        static Thread s_concurrentDiagThread;
        static UgevrIl2CppRigStatus s_concurrentDiagStatus;
        static UgevrIl2CppRigDiagnosticsNative s_concurrentDiagOutput;
        static Exception s_concurrentDiagException;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static void ReentrancyNativeCallback()
        {
            s_callbackInvoked = true;
            Il2CppCameraRigClient client = s_activeCallbackClient;
            if (client == null) return;

            s_callbackSawBusyDiag = client.ReadDiagnostics(out _) == UgevrIl2CppRigStatus.Busy;
            s_callbackSawBusyShutdown = client.Shutdown() == UgevrIl2CppRigStatus.Busy;
            s_callbackSawBusyReadLocal = client.ReadLocalPose(s_reenterMount, out _) == UgevrIl2CppRigStatus.Busy;
            s_callbackSawBusyRestoreAll = client.RestoreAll(out _) == UgevrIl2CppRigStatus.Busy;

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

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static void SessionReentrancyNativeCallback()
        {
            s_callbackInvoked = true;
            Il2CppCameraRigSessionAdapter session = s_activeCallbackSession;
            if (session == null) return;

            bool b1 = session.ReadDiagnostics(out _) == UgevrIl2CppRigStatus.Busy;
            bool b2 = session.Shutdown() == UgevrIl2CppRigStatus.Busy;
            bool b3 = session.ReadLocalPose(s_reenterMount, out _) == UgevrIl2CppRigStatus.Busy;
            bool b4 = session.RestoreAll(out _) == UgevrIl2CppRigStatus.Busy;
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

        static bool Near(float a, float b) => MathF.Abs(a - b) <= 1e-3f;

        sealed unsafe class MockDll : IDisposable
        {
            public IntPtr Handle { get; private set; }
            readonly delegate* unmanaged[Cdecl]<uint, void> fnResetState;
            readonly delegate* unmanaged[Cdecl]<uint, void> fnSetFlags;
            readonly delegate* unmanaged[Cdecl]<IntPtr, void> fnSetReentrancyHook;
            readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetRigRoot;
            readonly delegate* unmanaged[Cdecl]<IntPtr> fnGetLeftHand;
            readonly delegate* unmanaged[Cdecl]<uint> fnActiveGcHandles;

            public MockDll(string path)
            {
                Handle = NativeLibrary.Load(path);
                fnResetState = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockResetState");
                fnSetFlags = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockSetFlags");
                fnSetReentrancyHook = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(Handle, "MockSetReentrancyHook");
                fnGetRigRoot = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(Handle, "MockGetRigRoot");
                fnGetLeftHand = (delegate* unmanaged[Cdecl]<IntPtr>)NativeLibrary.GetExport(Handle, "MockGetLeftHand");
                fnActiveGcHandles = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockActiveGcHandles");
            }

            public void ResetState(uint flags) => fnResetState(flags);
            public void SetFlags(uint flags) => fnSetFlags(flags);
            public void SetReentrancyHook(IntPtr hook) => fnSetReentrancyHook(hook);
            public IntPtr RigRoot() => fnGetRigRoot();
            public IntPtr LeftHand() => fnGetLeftHand();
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

        static void RunAbiSuite(string runtimeDllPath, string mockDllPath, uint expectedAbiMode)
        {
            string label = expectedAbiMode == 2u ? "Unity6000_Injected" : "Direct2018To2023";
            using var mock = new MockDll(mockDllPath);
            float invSqrt2 = 0.70710678f;
            var vrRoot = new UgevrIl2CppRigPoseNative(2.0f, 1.85f, 3.0f, 0.0f, invSqrt2, 0.0f, invSqrt2);
            var vrLeft = new UgevrIl2CppRigPoseNative(-0.25f, -0.2f, 0.45f, 0.0f, 0.0f, invSqrt2, invSqrt2);

            // 1. ABI/size checks, World & Local read/write/restore, 1,000-frame 0 B allocs, clean Dispose.
            mock.ResetState(0u);
            using (var client = new Il2CppCameraRigClient(runtimeDllPath))
            {
                Require(client.LoadedAbiVersion == Il2CppCameraRigClient.ExpectedAbiVersion, $"{label}: ABI version mismatch");

                UgevrIl2CppRigInitParamsNative badVer = default;
                badVer.StructSize = (uint)sizeof(UgevrIl2CppRigInitParamsNative);
                badVer.AbiVersion = 99u;
                badVer.GameAssemblyModule = mock.Handle;
                Require(client.InitializeRaw(ref badVer) == UgevrIl2CppRigStatus.AbiVersionMismatch, $"{label}: expected AbiVersionMismatch");

                UgevrIl2CppRigInitParamsNative badSz = default;
                badSz.StructSize = 12u;
                badSz.AbiVersion = Il2CppCameraRigClient.ExpectedAbiVersion;
                badSz.GameAssemblyModule = mock.Handle;
                Require(client.InitializeRaw(ref badSz) == UgevrIl2CppRigStatus.StructSizeMismatch, $"{label}: expected StructSizeMismatch");

                Require(client.Initialize(mock.Handle) == UgevrIl2CppRigStatus.Ok, $"{label}: Initialize failed");
                Require(client.Initialize(mock.Handle) == UgevrIl2CppRigStatus.AlreadyInitialized, $"{label}: expected AlreadyInitialized");

                Require(client.ReadDiagnostics(out UgevrIl2CppRigDiagnosticsNative diag) == UgevrIl2CppRigStatus.Ok &&
                        diag.Initialized == 1 && diag.AbiMode == expectedAbiMode &&
                        diag.SupportsReversibleWorldWrite == 1 && diag.SupportsReversibleLocalWrite == 1,
                    $"{label}: unexpected initial diagnostics");

                Require(client.ReadWorldPose(mock.RigRoot(), out UgevrIl2CppRigPoseNative origRoot) == UgevrIl2CppRigStatus.Ok &&
                        Near(origRoot.PosX, 1.0f) && Near(origRoot.PosY, 1.7f),
                    $"{label}: initial ReadWorldPose failed");

                Require(client.WriteWorldPose(mock.RigRoot(), in vrRoot) == UgevrIl2CppRigStatus.Ok &&
                        client.WriteLocalPose(mock.LeftHand(), in vrLeft) == UgevrIl2CppRigStatus.Ok,
                    $"{label}: WriteWorldPose/WriteLocalPose failed");

                Require(client.RestoreMount(mock.LeftHand()) == UgevrIl2CppRigStatus.Ok, $"{label}: RestoreMount failed");
                Require(client.ReadLocalPose(mock.LeftHand(), out UgevrIl2CppRigPoseNative restoredLeft) == UgevrIl2CppRigStatus.Ok &&
                        Near(restoredLeft.PosX, -0.3f),
                    $"{label}: restored LeftHand mismatch");

                // 1,000-frame steady-state 0 B managed allocations
                for (int w = 0; w < 2; w++)
                {
                    Require(client.ReadWorldPose(mock.RigRoot(), out _) == UgevrIl2CppRigStatus.Ok, $"{label}: warmup read failed");
                    Require(client.WriteWorldPose(mock.RigRoot(), in vrRoot) == UgevrIl2CppRigStatus.Ok, $"{label}: warmup write failed");
                    Require(client.ReadDiagnostics(out _) == UgevrIl2CppRigStatus.Ok, $"{label}: warmup diag failed");
                }

                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 0; f < 1000; f++)
                {
                    var next = new UgevrIl2CppRigPoseNative(2.0f + (f % 5) * 0.01f, 1.85f, 3.0f, 0.0f, invSqrt2, 0.0f, invSqrt2);
                    if (client.ReadWorldPose(mock.RigRoot(), out _) != UgevrIl2CppRigStatus.Ok ||
                        client.WriteWorldPose(mock.RigRoot(), in next) != UgevrIl2CppRigStatus.Ok ||
                        client.ReadDiagnostics(out _) != UgevrIl2CppRigStatus.Ok)
                    {
                        throw new InvalidOperationException($"{label}: 1000-frame steady-state failed at {f}");
                    }
                }
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                Require(allocDelta == 0L, $"{label}: 1000-frame steady-state allocated {allocDelta} bytes (expected 0)");

                Require(client.Shutdown() == UgevrIl2CppRigStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: clean Shutdown failed");
                client.Dispose();
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: clean Dispose should free native DLL");
            }

            // 2. Rejected restore during Dispose() defers final disposal, blocks new pose writes with ShuttingDown,
            //    keeps RestoreAll()/Shutdown()/ReadDiagnostics() callable on the SAME client, and releases DLL cleanly!
            mock.ResetState(0u);
            {
                var client = new Il2CppCameraRigClient(runtimeDllPath);
                Require(client.Initialize(mock.Handle) == UgevrIl2CppRigStatus.Ok, $"{label}: retry-test init failed");
                Require(client.WriteWorldPose(mock.RigRoot(), in vrRoot) == UgevrIl2CppRigStatus.Ok,
                    $"{label}: WriteWorldPose before reject failed");

                mock.SetFlags(kRejectRestoreWrite);
                client.Dispose();
                Require(!client.IsDisposed && client.IsDisposePending && client.RetainedNativeLibraryOnDispose,
                    $"{label}: rejected restore during Dispose must defer disposal and retain DLL");
                Require(mock.ActiveGcHandles() == 1u, $"{label}: GC handle freed prematurely while restore pending");
                Require(client.WriteWorldPose(mock.RigRoot(), in vrRoot) == UgevrIl2CppRigStatus.ShuttingDown &&
                        client.WriteLocalPose(mock.LeftHand(), in vrLeft) == UgevrIl2CppRigStatus.ShuttingDown,
                    $"{label}: pose writes while disposePending must return ShuttingDown");
                Require(client.ReadDiagnostics(out UgevrIl2CppRigDiagnosticsNative pDiag) == UgevrIl2CppRigStatus.Ok &&
                        pDiag.Initialized == 1 && pDiag.ShuttingDown == 1 && pDiag.TrackedMountCount == 1u,
                    $"{label}: ReadDiagnostics must remain callable on the same client while disposePending");

                // Clear fault and recover through the SAME client instance!
                mock.SetFlags(0u);
                Require(client.RestoreAll(out UgevrIl2CppRigRestoreSummaryNative sum) == UgevrIl2CppRigStatus.Ok &&
                        sum.RestoredCount == 1u, $"{label}: same-client RestoreAll retry failed");
                Require(client.Shutdown() == UgevrIl2CppRigStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: same-client Shutdown retry failed");
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: same-client Shutdown after deferred Dispose must finalize disposal and release DLL");
                Require(client.ReadDiagnostics(out _) == UgevrIl2CppRigStatus.NotInitialized,
                    $"{label}: calls after finalized disposal must return NotInitialized");
            }

            // 3. Callback Busy reentrancy + deterministic paused-after-admission concurrent ReadDiagnostics()
            //    during reentrant Dispose(), followed by same-client Shutdown() finalizing cleanly.
            mock.ResetState(0u);
            {
                var client = new Il2CppCameraRigClient(runtimeDllPath);
                Require(client.Initialize(mock.Handle) == UgevrIl2CppRigStatus.Ok, $"{label}: reentrancy init failed");

                s_diagAdmitted = new ManualResetEventSlim(false);
                s_releaseDiagAfterDispose = new ManualResetEventSlim(false);
                s_concurrentDiagThread = null;
                s_concurrentDiagStatus = UgevrIl2CppRigStatus.InternalError;
                s_concurrentDiagOutput = default;
                s_concurrentDiagException = null;

                s_activeCallbackClient = client;
                s_reenterMount = mock.LeftHand();
                s_callbackInvoked = false;
                s_callbackSawBusyDiag = false;
                s_callbackSawBusyShutdown = false;
                s_callbackSawBusyReadLocal = false;
                s_callbackSawBusyRestoreAll = false;
                s_callbackTriggerReentrantDispose = true;

                mock.SetReentrancyHook((IntPtr)(delegate* unmanaged[Cdecl]<void>)&ReentrancyNativeCallback);
                UgevrIl2CppRigStatus readSt = client.ReadWorldPose(mock.RigRoot(), out UgevrIl2CppRigPoseNative pose);
                mock.SetReentrancyHook(IntPtr.Zero);
                s_activeCallbackClient = null;
                s_callbackTriggerReentrantDispose = false;

                Require(s_concurrentDiagThread != null && s_concurrentDiagThread.Join(TimeSpan.FromSeconds(5)),
                    $"{label}: concurrent ReadDiagnostics thread failed to finish");
                Require(s_concurrentDiagException == null, $"{label}: concurrent ReadDiagnostics threw {s_concurrentDiagException}");
                Require(s_concurrentDiagStatus == UgevrIl2CppRigStatus.Ok && s_concurrentDiagOutput.Initialized == 1,
                    $"{label}: admitted concurrent ReadDiagnostics failed after reentrant Dispose (status={s_concurrentDiagStatus})");
                Require(readSt == UgevrIl2CppRigStatus.Ok && Near(pose.PosX, 1.0f) && s_callbackInvoked,
                    $"{label}: reentrant callback ReadWorldPose did not complete");
                Require(s_callbackSawBusyDiag && s_callbackSawBusyShutdown && s_callbackSawBusyReadLocal && s_callbackSawBusyRestoreAll,
                    $"{label}: expected Busy on reentrant ReadDiagnostics/Shutdown/ReadLocalPose/RestoreAll");
                Require(!client.IsDisposed && client.IsDisposePending && client.RetainedNativeLibraryOnDispose,
                    $"{label}: reentrant Dispose must defer final disposal until cleanup");
                Require(client.WriteWorldPose(mock.RigRoot(), in vrRoot) == UgevrIl2CppRigStatus.ShuttingDown,
                    $"{label}: new pose writes after reentrant Dispose must return ShuttingDown");

                Require(client.Shutdown() == UgevrIl2CppRigStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: same-client Shutdown after reentrant Dispose failed");
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: same-client Shutdown after reentrant Dispose must finalize disposal cleanly");

                s_diagAdmitted.Dispose();
                s_releaseDiagAfterDispose.Dispose();
            }

            // 4. Stripped icalls fail-closed
            mock.ResetState(kStripAll);
            using (var stripped = new Il2CppCameraRigClient(runtimeDllPath))
            {
                Require(stripped.Initialize(mock.Handle) == UgevrIl2CppRigStatus.MissingCapabilities,
                    $"{label}: stripped icalls must fail closed with MissingCapabilities");
            }
        }

        static void RunSessionAdapterSuite(string runtimeDllPath, string mockDllPath, uint expectedAbiMode)
        {
            string label = expectedAbiMode == 2u ? "Session_Unity6000" : "Session_Direct2018To2023";
            using var mock = new MockDll(mockDllPath);
            float invSqrt2 = 0.70710678f;
            var vrRoot = new UgevrIl2CppRigPoseNative(2.0f, 1.85f, 3.0f, 0.0f, invSqrt2, 0.0f, invSqrt2);
            var vrLeft = new UgevrIl2CppRigPoseNative(-0.25f, -0.2f, 0.45f, 0.0f, 0.0f, invSqrt2, invSqrt2);

            // 1. Finite/unit-quaternion validation, reversible writes, scene-transition failure surfacing,
            //    wrong-thread guard, 1,000-frame 0 B allocs, clean Dispose.
            mock.ResetState(0u);
            using (var session = new Il2CppCameraRigSessionAdapter(runtimeDllPath))
            {
                Require(session.Initialize(mock.Handle) == UgevrIl2CppRigStatus.Ok, $"{label}: Initialize failed");

                // Fail-closed invalid pose validation before native call
                var nanPose = new UgevrIl2CppRigPoseNative(float.NaN, 0f, 0f, 0f, 0f, 0f, 1f);
                var zeroQuat = new UgevrIl2CppRigPoseNative(0f, 0f, 0f, 0f, 0f, 0f, 0f);
                var nonUnitQuat = new UgevrIl2CppRigPoseNative(0f, 0f, 0f, 0f, 0f, 0f, 2f);
                Require(session.WriteWorldPose(mock.RigRoot(), in nanPose) == UgevrIl2CppRigStatus.InvalidValue &&
                        session.WriteWorldPose(mock.RigRoot(), in zeroQuat) == UgevrIl2CppRigStatus.InvalidValue &&
                        session.WriteLocalPose(mock.LeftHand(), in nonUnitQuat) == UgevrIl2CppRigStatus.InvalidValue,
                    $"{label}: invalid poses must fail closed with InvalidValue");

                // Write World + Local poses, surface restore failure during OnSceneTransition, then recover cleanly
                Require(session.WriteWorldPose(mock.RigRoot(), in vrRoot) == UgevrIl2CppRigStatus.Ok &&
                        session.WriteLocalPose(mock.LeftHand(), in vrLeft) == UgevrIl2CppRigStatus.Ok,
                    $"{label}: WriteWorldPose/WriteLocalPose failed");

                mock.SetFlags(kRejectRestoreWrite);
                Require(session.OnSceneTransition(out UgevrIl2CppRigRestoreSummaryNative failSum) == UgevrIl2CppRigStatus.WriteVerificationFailed &&
                        failSum.FaultCount == 2u && mock.ActiveGcHandles() == 2u,
                    $"{label}: OnSceneTransition must surface WriteVerificationFailed and preserve mounts");
                Require(session.ReadDiagnostics(out Il2CppCameraRigSessionDiagnostics diag) == UgevrIl2CppRigStatus.Ok &&
                        diag.RestoreFailures == 1ul && diag.TrackedMountCount == 2u,
                    $"{label}: expected RestoreFailures == 1 and TrackedMountCount == 2");

                mock.SetFlags(0u);
                Require(session.OnSceneTransition(out UgevrIl2CppRigRestoreSummaryNative okSum) == UgevrIl2CppRigStatus.Ok &&
                        okSum.RestoredCount == 2u && mock.ActiveGcHandles() == 0u,
                    $"{label}: OnSceneTransition retry failed");

                // Wrong-thread refusal on rig/lifecycle methods while concurrent ReadDiagnostics succeeds
                int wtRc = 0;
                var worker = new Thread(() =>
                {
                    if (session.ReadWorldPose(mock.RigRoot(), out _) != UgevrIl2CppRigStatus.WrongThread) { wtRc = 1; return; }
                    if (session.ReadLocalPose(mock.LeftHand(), out _) != UgevrIl2CppRigStatus.WrongThread) { wtRc = 2; return; }
                    if (session.WriteWorldPose(mock.RigRoot(), in vrRoot) != UgevrIl2CppRigStatus.WrongThread) { wtRc = 3; return; }
                    if (session.WriteLocalPose(mock.LeftHand(), in vrLeft) != UgevrIl2CppRigStatus.WrongThread) { wtRc = 4; return; }
                    if (session.RestoreMount(mock.RigRoot()) != UgevrIl2CppRigStatus.WrongThread) { wtRc = 5; return; }
                    if (session.RestoreAll(out _) != UgevrIl2CppRigStatus.WrongThread) { wtRc = 6; return; }
                    if (session.Shutdown() != UgevrIl2CppRigStatus.WrongThread) { wtRc = 7; return; }
                    if (session.ReadDiagnostics(out Il2CppCameraRigSessionDiagnostics wd) != UgevrIl2CppRigStatus.Ok ||
                        !wd.Initialized || !wd.HasNativeDiagnostics) { wtRc = 8; return; }
                });
                worker.Start();
                Require(worker.Join(TimeSpan.FromSeconds(5)) && wtRc == 0, $"{label}: wrong-thread guard failed (rc={wtRc})");

                // 1,000-frame steady-state 0 B managed allocation check
                for (int w = 0; w < 2; w++)
                {
                    Require(session.ReadWorldPose(mock.RigRoot(), out _) == UgevrIl2CppRigStatus.Ok, $"{label}: warmup read failed");
                    Require(session.WriteWorldPose(mock.RigRoot(), in vrRoot) == UgevrIl2CppRigStatus.Ok, $"{label}: warmup write failed");
                    Require(session.ReadDiagnostics(out _) == UgevrIl2CppRigStatus.Ok, $"{label}: warmup diag failed");
                }

                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 0; f < 1000; f++)
                {
                    var next = new UgevrIl2CppRigPoseNative(2.0f + (f % 5) * 0.01f, 1.85f, 3.0f, 0.0f, invSqrt2, 0.0f, invSqrt2);
                    if (session.ReadWorldPose(mock.RigRoot(), out _) != UgevrIl2CppRigStatus.Ok ||
                        session.WriteWorldPose(mock.RigRoot(), in next) != UgevrIl2CppRigStatus.Ok ||
                        session.ReadDiagnostics(out _) != UgevrIl2CppRigStatus.Ok)
                    {
                        throw new InvalidOperationException($"{label}: 1000-frame steady-state failed at {f}");
                    }
                }
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                Require(allocDelta == 0L, $"{label}: 1000-frame steady-state allocated {allocDelta} bytes (expected 0)");

                Require(session.Shutdown() == UgevrIl2CppRigStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: clean Shutdown failed");
                session.Dispose();
                Require(session.IsDisposed && !session.RetainedNativeLibraryOnDispose,
                    $"{label}: clean session Dispose must release native DLL");
            }

            // 2. Deferred Dispose() after rejected restore: same adapter recovers cleanly with 0 leaked GC handles.
            mock.ResetState(0u);
            {
                var session = new Il2CppCameraRigSessionAdapter(runtimeDllPath);
                Require(session.Initialize(mock.Handle) == UgevrIl2CppRigStatus.Ok, $"{label}: deferred init failed");
                Require(session.WriteWorldPose(mock.RigRoot(), in vrRoot) == UgevrIl2CppRigStatus.Ok,
                    $"{label}: WriteWorldPose before reject failed");

                mock.SetFlags(kRejectRestoreWrite);
                session.Dispose();
                Require(!session.IsDisposed && session.IsDisposePending && session.IsDraining && session.RetainedNativeLibraryOnDispose,
                    $"{label}: rejected restore during Dispose must defer disposal and retain DLL");
                Require(session.WriteWorldPose(mock.RigRoot(), in vrRoot) == UgevrIl2CppRigStatus.ShuttingDown &&
                        session.WriteLocalPose(mock.LeftHand(), in vrLeft) == UgevrIl2CppRigStatus.ShuttingDown,
                    $"{label}: pose writes while disposePending must return ShuttingDown");
                Require(mock.ActiveGcHandles() == 1u, $"{label}: GC handle freed prematurely while restore pending");

                mock.SetFlags(0u);
                Require(session.RestoreAll(out UgevrIl2CppRigRestoreSummaryNative sum) == UgevrIl2CppRigStatus.Ok &&
                        sum.RestoredCount == 1u, $"{label}: same-adapter RestoreAll retry failed");
                Require(session.Shutdown() == UgevrIl2CppRigStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: same-adapter Shutdown retry failed");
                Require(session.IsDisposed && !session.RetainedNativeLibraryOnDispose,
                    $"{label}: same-adapter Shutdown after deferred Dispose must finalize disposal cleanly");
            }

            // 3. Reentrant callback Busy + callback-triggered Dispose() deferred until same-adapter Shutdown().
            mock.ResetState(0u);
            {
                var session = new Il2CppCameraRigSessionAdapter(runtimeDllPath);
                Require(session.Initialize(mock.Handle) == UgevrIl2CppRigStatus.Ok, $"{label}: callback init failed");

                s_activeCallbackSession = session;
                s_reenterMount = mock.LeftHand();
                s_callbackInvoked = false;
                s_sessionCallbackSawBusy = false;
                s_sessionCallbackTriggerDispose = true;

                mock.SetReentrancyHook((IntPtr)(delegate* unmanaged[Cdecl]<void>)&SessionReentrancyNativeCallback);
                UgevrIl2CppRigStatus readSt = session.ReadWorldPose(mock.RigRoot(), out UgevrIl2CppRigPoseNative pose);
                mock.SetReentrancyHook(IntPtr.Zero);
                s_activeCallbackSession = null;
                s_sessionCallbackTriggerDispose = false;

                Require(readSt == UgevrIl2CppRigStatus.Ok && Near(pose.PosX, 1.0f) &&
                        s_callbackInvoked && s_sessionCallbackSawBusy,
                    $"{label}: callback reentrancy Busy checks failed");
                Require(!session.IsDisposed && session.IsDisposePending && session.IsDraining && session.RetainedNativeLibraryOnDispose,
                    $"{label}: callback Dispose must defer final disposal without deadlock");
                Require(session.WriteWorldPose(mock.RigRoot(), in vrRoot) == UgevrIl2CppRigStatus.ShuttingDown,
                    $"{label}: new pose writes after callback Dispose must return ShuttingDown");
                Require(session.Shutdown() == UgevrIl2CppRigStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: same-adapter Shutdown after callback Dispose failed");
                Require(session.IsDisposed && !session.RetainedNativeLibraryOnDispose,
                    $"{label}: same-adapter Shutdown after callback Dispose must finalize disposal cleanly");
            }
        }

        static int Main(string[] args)
        {
            if (args.Length != 3)
            {
                Console.Error.WriteLine("Usage: Il2CppCameraRig <UgevrIl2CppCameraRig.dll> <Mock2021.dll> <Mock6000.dll>");
                return 2;
            }

            Require(sizeof(UgevrIl2CppRigInitParamsNative) == 24, "InitParams size mismatch");
            Require(sizeof(UgevrIl2CppRigPoseNative) == 28, "Pose size mismatch");
            Require(sizeof(UgevrIl2CppRigRestoreSummaryNative) == 24, "RestoreSummary size mismatch");
            Require(sizeof(UgevrIl2CppRigDiagnosticsNative) == 80, "Diagnostics size mismatch");

            RunAbiSuite(args[0], args[1], expectedAbiMode: 1u);
            RunAbiSuite(args[0], args[2], expectedAbiMode: 2u);
            RunSessionAdapterSuite(args[0], args[1], expectedAbiMode: 1u);
            RunSessionAdapterSuite(args[0], args[2], expectedAbiMode: 2u);

            Console.WriteLine("Il2CppCameraRigClient + Il2CppCameraRigSessionAdapter live C#->C++ P/Invoke tests passed (Direct 2018-2023 + Unity 6000 _Injected, 1000-frame 0 B alloc)");
            return 0;
        }
    }
}
