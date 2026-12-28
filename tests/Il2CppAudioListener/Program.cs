using System;
using Ugevr.Il2Cpp;
using Ugevr.Il2CppTests;
using static Ugevr.Il2CppTests.ClientContract;

namespace Ugevr.Il2CppAudioListenerTests
{
    static unsafe class Program
    {
        const uint kStripAll = 1u << 0;
        const uint kRejectRestoreWriteOnly = 1u << 3;
        const uint kStripIsActiveAndEnabled = 1u << 7;

        static bool Near(float a, float b) => MathF.Abs(a - b) <= 1e-3f;

        static UgevrIl2CppAudioPoseNative MakePose(float x, float y, float z, float qx, float qy, float qz, float qw)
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

        static void RunSuite(string runtimeDllPath, string mockDllPath, bool isUnity6000)
        {
            string label = isUnity6000 ? "Unity6000_Injected" : "Direct2018To2023";
            using var mock = new AudioMockDll(mockDllPath);
            IntPtr marshalFn = isUnity6000 ? mock.MarshalNativeToManaged : IntPtr.Zero;

            // 1. ABI/size validation + discovery + reversible HMD pose sync + 1,000-frame 0 B allocs.
            mock.ResetState(0u);
            using (var client = new Il2CppAudioListenerClient(runtimeDllPath))
            {
                CheckHeaders(label, client.LoadedAbiVersion, Il2CppAudioListenerClient.ExpectedAbiVersion, 16u,
                    client.InitializeRaw, (size, version) => new UgevrIl2CppAudioInitParamsNative
                    {
                        StructSize = size, AbiVersion = version, GameAssemblyModule = mock.Handle
                    }, UgevrIl2CppAudioStatus.AbiVersionMismatch, UgevrIl2CppAudioStatus.StructSizeMismatch);

                Require(client.Initialize(mock.Handle, UgevrIl2CppAudioAbiMode.Auto, marshalFn) == UgevrIl2CppAudioStatus.Ok,
                    $"{label}: Initialize failed");
                Require(client.Initialize(mock.Handle, UgevrIl2CppAudioAbiMode.Auto, marshalFn) == UgevrIl2CppAudioStatus.AlreadyInitialized,
                    $"{label}: expected AlreadyInitialized");

                // Invalid NaN / zero-norm quaternion rejected before mutation.
                UgevrIl2CppAudioPoseNative nanPose = MakePose(float.NaN, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f);
                UgevrIl2CppAudioPoseNative zeroQuat = MakePose(0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f);
                Require(client.SyncActiveListenerPose(in nanPose, out UgevrIl2CppAudioListenerInfoNative badInfo) == UgevrIl2CppAudioStatus.InvalidValue &&
                        badInfo.Found == 0 && badInfo.ListenerObject == IntPtr.Zero,
                    $"{label}: NaN pose must return InvalidValue and zero out info");
                Require(client.SyncListenerPose(mock.GetActiveListener(), in zeroQuat) == UgevrIl2CppAudioStatus.InvalidValue,
                    $"{label}: zero-norm quat must return InvalidValue");
                Require(mock.GetActiveSetterCalls() == 0u && mock.GetDisabledSetterCalls() == 0u,
                    $"{label}: invalid poses must perform 0 setter calls");

                Require(client.DiscoverActiveListener(out UgevrIl2CppAudioListenerInfoNative info) == UgevrIl2CppAudioStatus.Ok &&
                        info.Found == 1 && info.IsActiveAndEnabled == 1 &&
                        info.ListenerObject == mock.GetActiveListener() &&
                        Near(info.WorldPose.PosX, 1.0f) && Near(info.WorldPose.PosY, 2.0f) && Near(info.WorldPose.PosZ, 3.0f),
                    $"{label}: DiscoverActiveListener mismatch");
                Require(mock.FindObjectsCalls() == 1u, $"{label}: expected 1 initial FindObjectsOfType scan");

                UgevrIl2CppAudioPoseNative hmdPose = MakePose(4.5f, 1.7f, -2.25f, 0.0f, 0.70710678f, 0.0f, 0.70710678f);
                Require(client.SyncActiveListenerPose(in hmdPose, out UgevrIl2CppAudioListenerInfoNative synced) == UgevrIl2CppAudioStatus.Ok &&
                        synced.Found == 1 && synced.ListenerObject == mock.GetActiveListener() &&
                        Near(synced.WorldPose.PosX, 4.5f) && Near(synced.WorldPose.RotY, 0.70710678f),
                    $"{label}: SyncActiveListenerPose mismatch");
                Require(mock.GetDisabledSetterCalls() == 0u, $"{label}: disabled listener must never be mutated");

                IntPtr activeListener = mock.GetActiveListener();
                Require(client.ReadListenerPose(activeListener, out UgevrIl2CppAudioPoseNative readPose) == UgevrIl2CppAudioStatus.Ok &&
                        Near(readPose.PosX, 4.5f) && Near(readPose.PosY, 1.7f) && Near(readPose.PosZ, -2.25f) &&
                        Near(readPose.RotY, 0.70710678f) && Near(readPose.RotW, 0.70710678f),
                    $"{label}: ReadListenerPose mismatch");

                // Wrong-thread refusal + concurrent ReadDiagnostics.
                CheckWorker(label, UgevrIl2CppAudioStatus.WrongThread,
                    () => client.ReadDiagnostics(out var bgDiag) == UgevrIl2CppAudioStatus.Ok && bgDiag.Initialized == 1 &&
                        bgDiag.TrackedListenerCount == 1u &&
                        bgDiag.AbiMode == (isUnity6000 ? 2u : 1u) &&
                        bgDiag.SupportsDiscovery == 1 && bgDiag.SupportsReversibleSync == 1,
                    () => client.DiscoverActiveListener(out _),
                    () => client.ReadListenerPose(activeListener, out _),
                    () => client.SyncActiveListenerPose(in hmdPose),
                    client.Shutdown);

                // 1,000-frame steady-state 0 B managed allocation check across Discover + SyncActive + Read + ReadDiagnostics.
                for (int w = 0; w < 5; w++)
                {
                    Require(client.DiscoverActiveListener(out _) == UgevrIl2CppAudioStatus.Ok, $"{label}: warmup discover failed");
                    Require(client.SyncActiveListenerPose(in hmdPose, out _) == UgevrIl2CppAudioStatus.Ok, $"{label}: warmup sync failed");
                    Require(client.ReadListenerPose(activeListener, out _) == UgevrIl2CppAudioStatus.Ok, $"{label}: warmup read failed");
                    Require(client.ReadDiagnostics(out _) == UgevrIl2CppAudioStatus.Ok, $"{label}: warmup diag failed");
                }
                uint scansBefore = mock.FindObjectsCalls();
                NativeMock.CheckSteadyState(label, i =>
                {
                    UgevrIl2CppAudioPoseNative framePose = MakePose(1.0f + 0.001f * i, 1.6f, -0.5f, 0.0f, 0.0f, 0.0f, 1.0f);
                    if (client.DiscoverActiveListener(out UgevrIl2CppAudioListenerInfoNative fi) != UgevrIl2CppAudioStatus.Ok ||
                        fi.Found != 1 ||
                        client.SyncActiveListenerPose(in framePose, out fi) != UgevrIl2CppAudioStatus.Ok ||
                        fi.Found != 1 ||
                        client.ReadListenerPose(activeListener, out _) != UgevrIl2CppAudioStatus.Ok ||
                        client.ReadDiagnostics(out _) != UgevrIl2CppAudioStatus.Ok)
                    {
                        throw new InvalidOperationException($"{label}: 1000-frame steady-state loop failed at {i}");
                    }
                });
                Require(mock.FindObjectsCalls() == scansBefore, $"{label}: steady-state loop must reuse cached active listener with 0 scans");

                Require(client.RestoreAllListeners(out UgevrIl2CppAudioRestoreSummaryNative sum) == UgevrIl2CppAudioStatus.Ok &&
                        sum.RestoredCount == 1u,
                    $"{label}: RestoreAllListeners failed");
                Require(client.ReadListenerPose(activeListener, out readPose) == UgevrIl2CppAudioStatus.Ok &&
                        Near(readPose.PosX, 1.0f) && Near(readPose.PosY, 2.0f) && Near(readPose.PosZ, 3.0f),
                    $"{label}: restored pose mismatch");
                Require(client.Shutdown() == UgevrIl2CppAudioStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: clean Shutdown failed");
            }

            // 2. Stripped Behaviour.isActiveAndEnabled fails closed (0 pose writes, disabled listener untouched).
            mock.ResetState(kStripIsActiveAndEnabled);
            using (var client = new Il2CppAudioListenerClient(runtimeDllPath))
            {
                Require(client.Initialize(mock.Handle, UgevrIl2CppAudioAbiMode.Auto, marshalFn) == UgevrIl2CppAudioStatus.Ok,
                    $"{label}: stripped isActiveAndEnabled init failed");
                Require(client.ReadDiagnostics(out UgevrIl2CppAudioDiagnosticsNative diag) == UgevrIl2CppAudioStatus.Ok &&
                        diag.HasIsActiveAndEnabled == 0 && diag.SupportsDiscovery == 0,
                    $"{label}: stripped isActiveAndEnabled diagnostics mismatch");
                Require(client.DiscoverActiveListener(out UgevrIl2CppAudioListenerInfoNative info) == UgevrIl2CppAudioStatus.MissingCapabilities &&
                        info.Found == 0 && info.ListenerObject == IntPtr.Zero,
                    $"{label}: DiscoverActiveListener must fail closed when isActiveAndEnabled is stripped");
                UgevrIl2CppAudioPoseNative pose = MakePose(5.0f, 6.0f, 7.0f, 0.0f, 0.0f, 0.0f, 1.0f);
                Require(client.SyncActiveListenerPose(in pose, out info) == UgevrIl2CppAudioStatus.MissingCapabilities &&
                        info.Found == 0 && info.ListenerObject == IntPtr.Zero,
                    $"{label}: SyncActiveListenerPose must fail closed when isActiveAndEnabled is stripped");
                Require(mock.GetDisabledSetterCalls() == 0u && mock.GetActiveSetterCalls() == 0u,
                    $"{label}: stripped isActiveAndEnabled must perform 0 writes");
                Require(client.Shutdown() == UgevrIl2CppAudioStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: stripped isActiveAndEnabled shutdown failed");
            }

            // 3. Rejected-restore deferred Dispose() recovery on the SAME client.
            mock.ResetState(0u);
            {
                var client = new Il2CppAudioListenerClient(runtimeDllPath);
                Require(client.Initialize(mock.Handle, UgevrIl2CppAudioAbiMode.Auto, marshalFn) == UgevrIl2CppAudioStatus.Ok,
                    $"{label}: deferred dispose init failed");
                UgevrIl2CppAudioPoseNative pose = MakePose(2.5f, 1.5f, -1.0f, 0.0f, 0.0f, 0.0f, 1.0f);
                Require(client.SyncActiveListenerPose(in pose) == UgevrIl2CppAudioStatus.Ok,
                    $"{label}: deferred dispose sync failed");

                mock.SetFlags(kRejectRestoreWriteOnly);
                client.Dispose();

                Require(client.IsDisposePending && !client.IsDisposed && client.RetainedNativeLibraryOnDispose,
                    $"{label}: rejected-restore Dispose must defer and retain DLL");
                Require(mock.ActiveGcHandles() > 0u, $"{label}: GC handles must remain alive for retry");
                Require(client.DiscoverActiveListener(out _) == UgevrIl2CppAudioStatus.ShuttingDown,
                    $"{label}: Discover must reject with ShuttingDown during deferred Dispose");
                Require(client.SyncActiveListenerPose(in pose) == UgevrIl2CppAudioStatus.ShuttingDown,
                    $"{label}: SyncActive must reject with ShuttingDown during deferred Dispose");
                Require(client.ReadListenerPose(mock.GetActiveListener(), out _) == UgevrIl2CppAudioStatus.Ok,
                    $"{label}: ReadListenerPose must remain callable during deferred Dispose");

                mock.SetFlags(0u);
                Require(client.RestoreListener(mock.GetActiveListener()) == UgevrIl2CppAudioStatus.Ok,
                    $"{label}: RestoreListener retry while disposePending failed");
                Require(client.Shutdown() == UgevrIl2CppAudioStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: final Shutdown retry failed");
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: client must finalize disposal and release DLL once cleanup succeeds");
            }

            // 4. Reentrant Busy + reentrant Dispose() with paused concurrent ReadDiagnostics admission.
            mock.ResetState(0u);
            {
                var client = new Il2CppAudioListenerClient(runtimeDllPath);
                Require(client.Initialize(mock.Handle, UgevrIl2CppAudioAbiMode.Auto, marshalFn) == UgevrIl2CppAudioStatus.Ok,
                    $"{label}: reentrancy init failed");
                UgevrIl2CppAudioPoseNative pose = MakePose(3.0f, 1.5f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f);
                Require(client.SyncActiveListenerPose(in pose) == UgevrIl2CppAudioStatus.Ok,
                    $"{label}: reentrancy sync failed");

                var reentrantPose = MakePose(1.0f, 2.0f, 3.0f, 0.0f, 0.0f, 0.0f, 1.0f);
                var probe = new Il2CppDisposalProbe<UgevrIl2CppAudioStatus, UgevrIl2CppAudioDiagnosticsNative>();
                mock.CheckReentrantDispose(label,
                    () => client.ReadListenerPose(mock.GetActiveListener(), out _) == UgevrIl2CppAudioStatus.Ok,
                    () => probe.Run(client, ref client.OnDiagnosticsAdmittedForTest, client.ReadDiagnostics),
                    UgevrIl2CppAudioStatus.Busy,
                    () => client.ReadDiagnostics(out _),
                    client.Shutdown,
                    () => client.DiscoverActiveListener(out _),
                    () => client.SyncActiveListenerPose(in reentrantPose),
                    () => client.RestoreAllListeners(out _));
                probe.Join(label);
                Require(probe.Status == UgevrIl2CppAudioStatus.Ok && probe.Output.Initialized == 1,
                    $"{label}: admitted diagnostics failed during reentrant disposal ({probe.Status})");
                Require(client.IsDisposePending && !client.IsDisposed && client.RetainedNativeLibraryOnDispose,
                    $"{label}: reentrant Dispose must defer cleanly");
                Require(client.Shutdown() == UgevrIl2CppAudioStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: owner Shutdown after reentrant Dispose failed");
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: client must unload DLL after owner Shutdown");
            }

            // 5. Stripped-all icalls fail-closed + replacement-transform nativePtr skip via client.
            mock.ResetState(kStripAll);
            using (var client = new Il2CppAudioListenerClient(runtimeDllPath))
            {
                Require(client.Initialize(mock.Handle) == UgevrIl2CppAudioStatus.MissingCapabilities,
                    $"{label}: stripped icalls must fail closed");
            }

            mock.ResetState(0u);
            using (var client = new Il2CppAudioListenerClient(runtimeDllPath))
            {
                Require(client.Initialize(mock.Handle, UgevrIl2CppAudioAbiMode.Auto, marshalFn) == UgevrIl2CppAudioStatus.Ok,
                    $"{label}: replacement init failed");
                UgevrIl2CppAudioPoseNative pose = MakePose(2.0f, 2.0f, 2.0f, 0.0f, 0.0f, 0.0f, 1.0f);
                Require(client.SyncActiveListenerPose(in pose) == UgevrIl2CppAudioStatus.Ok,
                    $"{label}: replacement sync failed");
                mock.ReplaceActiveTransformNativePtr();
                Require(client.RestoreAllListeners(out UgevrIl2CppAudioRestoreSummaryNative sum) == UgevrIl2CppAudioStatus.Ok &&
                        sum.SkippedDestroyedOrReplacedCount == 1u &&
                        mock.GetReplacementSetterCalls() == 0u,
                    $"{label}: replacement transform guard failed via client");
                Require(client.Shutdown() == UgevrIl2CppAudioStatus.Ok && mock.ActiveGcHandles() == 0u,
                    $"{label}: replacement shutdown failed");
            }

            // 6. Two-client session ownership regression: client B receiving AlreadyInitialized
            //    must release its own DLL ref on Shutdown()/Dispose() WITHOUT shutting down or restoring client A's session!
            mock.ResetState(0u);
            using (var clientA = new Il2CppAudioListenerClient(runtimeDllPath))
            {
                Require(clientA.Initialize(mock.Handle, UgevrIl2CppAudioAbiMode.Auto, marshalFn) == UgevrIl2CppAudioStatus.Ok &&
                        clientA.OwnsNativeSession,
                    $"{label}: clientA Initialize failed");
                UgevrIl2CppAudioPoseNative pose1 = MakePose(6.0f, 1.8f, -3.0f, 0.0f, 0.0f, 0.0f, 1.0f);
                Require(clientA.SyncActiveListenerPose(in pose1) == UgevrIl2CppAudioStatus.Ok,
                    $"{label}: clientA initial sync failed");

                var clientB = new Il2CppAudioListenerClient(runtimeDllPath);
                Require(clientB.Initialize(mock.Handle, UgevrIl2CppAudioAbiMode.Auto, marshalFn) == UgevrIl2CppAudioStatus.AlreadyInitialized &&
                        !clientB.OwnsNativeSession,
                    $"{label}: clientB must receive AlreadyInitialized and not own session");

                // Non-owning client B must NEVER mutate, discover, read, or restore client A's session!
                IntPtr activeListener = mock.GetActiveListener();
                uint setterCallsBeforeB = mock.GetActiveSetterCalls();
                UgevrIl2CppAudioPoseNative roguePose = MakePose(99.0f, 99.0f, 99.0f, 0.0f, 0.0f, 0.0f, 1.0f);
                Require(clientB.DiscoverActiveListener(out UgevrIl2CppAudioListenerInfoNative bInfo) == UgevrIl2CppAudioStatus.NotInitialized &&
                        bInfo.Found == 0 && bInfo.ListenerObject == IntPtr.Zero,
                    $"{label}: non-owning clientB DiscoverActiveListener must fail closed with NotInitialized");
                Require(clientB.ReadListenerPose(activeListener, out UgevrIl2CppAudioPoseNative bRead) == UgevrIl2CppAudioStatus.NotInitialized &&
                        bRead.PosX == 0.0f && bRead.RotW == 0.0f,
                    $"{label}: non-owning clientB ReadListenerPose must fail closed with NotInitialized");
                Require(clientB.SyncListenerPose(activeListener, in roguePose) == UgevrIl2CppAudioStatus.NotInitialized,
                    $"{label}: non-owning clientB SyncListenerPose must fail closed with NotInitialized");
                Require(clientB.SyncActiveListenerPose(in roguePose) == UgevrIl2CppAudioStatus.NotInitialized,
                    $"{label}: non-owning clientB SyncActiveListenerPose must fail closed with NotInitialized");
                Require(clientB.SyncActiveListenerPose(in roguePose, out bInfo) == UgevrIl2CppAudioStatus.NotInitialized &&
                        bInfo.Found == 0,
                    $"{label}: non-owning clientB SyncActiveListenerPose(out) must fail closed with NotInitialized");
                Require(clientB.RestoreListener(activeListener) == UgevrIl2CppAudioStatus.NotInitialized,
                    $"{label}: non-owning clientB RestoreListener must fail closed with NotInitialized");
                Require(clientB.RestoreAllListeners(out UgevrIl2CppAudioRestoreSummaryNative bSum) == UgevrIl2CppAudioStatus.NotInitialized &&
                        bSum.AttemptedCount == 0u && bSum.RestoredCount == 0u,
                    $"{label}: non-owning clientB RestoreAllListeners must fail closed with NotInitialized");
                Require(mock.GetActiveSetterCalls() == setterCallsBeforeB,
                    $"{label}: non-owning clientB must perform ZERO native setter calls on clientA's session");

                Require(clientB.Shutdown() == UgevrIl2CppAudioStatus.Ok,
                    $"{label}: non-owning clientB Shutdown must be a safe no-op");
                clientB.Dispose();
                Require(clientB.IsDisposed && !clientB.RetainedNativeLibraryOnDispose,
                    $"{label}: non-owning clientB Dispose must release its own DLL ref cleanly");

                // Verify clientA's session is completely intact: listener still at pose1 (NOT restored to {1,2,3} or mutated to 99)
                // and clientA can continue syncing new poses!
                Require(clientA.ReadListenerPose(activeListener, out UgevrIl2CppAudioPoseNative stillPose1) == UgevrIl2CppAudioStatus.Ok &&
                        Near(stillPose1.PosX, 6.0f) && Near(stillPose1.PosY, 1.8f) && Near(stillPose1.PosZ, -3.0f),
                    $"{label}: non-owning clientB calls/disposal must NOT mutate, restore, or tear down clientA's listener");

                UgevrIl2CppAudioPoseNative pose2 = MakePose(8.5f, 2.2f, -4.5f, 0.0f, 0.70710678f, 0.0f, 0.70710678f);
                Require(clientA.SyncActiveListenerPose(in pose2, out UgevrIl2CppAudioListenerInfoNative synced2) == UgevrIl2CppAudioStatus.Ok &&
                        synced2.Found == 1 && Near(synced2.WorldPose.PosX, 8.5f),
                    $"{label}: clientA must continue syncing after clientB is disposed");
                Require(clientA.ReadDiagnostics(out UgevrIl2CppAudioDiagnosticsNative diagA) == UgevrIl2CppAudioStatus.Ok &&
                        diagA.Initialized == 1 && diagA.TrackedListenerCount == 1u,
                    $"{label}: clientA diagnostics must remain initialized after clientB disposal");

                Require(clientA.Shutdown() == UgevrIl2CppAudioStatus.Ok && !clientA.OwnsNativeSession && mock.ActiveGcHandles() == 0u,
                    $"{label}: clientA final Shutdown failed");
            }

            Console.WriteLine($"Il2CppAudioListenerClient live P/Invoke suite passed ({label}, 1000-frame 0 B allocs)");
        }

        static int Main(string[] args) => RunBoth(args, "Il2CppAudioListener", RunSuite);
    }
}
