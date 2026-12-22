using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr.Il2Cpp;

namespace Ugevr.Il2CppSceneDiscoveryTests
{
    static unsafe class Program
    {
        const uint kStripAll = 1u << 0;
        const uint kFaultOnActiveScene = 1u << 2;

        static Il2CppSceneDiscoveryClient s_activeCallbackClient;
        static bool s_callbackInvoked;
        static bool s_callbackSawBusyDiag;
        static bool s_callbackSawBusyShutdown;
        static bool s_callbackSawBusyPoll;
        static bool s_callbackTriggerReentrantDispose;
        static ManualResetEventSlim s_diagAdmitted;
        static ManualResetEventSlim s_releaseDiagAfterDispose;
        static Thread s_concurrentDiagThread;
        static UgevrIl2CppSceneStatus s_concurrentDiagStatus;
        static UgevrIl2CppSceneDiagnosticsNative s_concurrentDiagOutput;
        static Exception s_concurrentDiagException;

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        static void ReentrancyNativeCallback()
        {
            s_callbackInvoked = true;
            Il2CppSceneDiscoveryClient client = s_activeCallbackClient;
            if (client == null) return;

            s_callbackSawBusyDiag = client.ReadDiagnostics(out _) == UgevrIl2CppSceneStatus.Busy;
            s_callbackSawBusyShutdown = client.Shutdown() == UgevrIl2CppSceneStatus.Busy;
            s_callbackSawBusyPoll = client.PollScene(out _) == UgevrIl2CppSceneStatus.Busy;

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
            readonly delegate* unmanaged[Cdecl]<uint, void> fnResetState;
            readonly delegate* unmanaged[Cdecl]<uint, void> fnSetFlags;
            readonly delegate* unmanaged[Cdecl]<IntPtr, void> fnSetReentrancyHook;
            readonly delegate* unmanaged[Cdecl]<int, char*, char*, int, void> fnLoadSingleScene;
            readonly delegate* unmanaged[Cdecl]<int, int, char*, char*, int, void> fnSetAdditiveScene;
            readonly delegate* unmanaged[Cdecl]<int, void> fnSetSceneCount;
            readonly delegate* unmanaged[Cdecl]<uint> fnNameQueryCalls;

            public MockDll(string path)
            {
                Handle = NativeLibrary.Load(path);
                fnResetState = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockResetState");
                fnSetFlags = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(Handle, "MockSetFlags");
                fnSetReentrancyHook = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(Handle, "MockSetReentrancyHook");
                fnLoadSingleScene = (delegate* unmanaged[Cdecl]<int, char*, char*, int, void>)NativeLibrary.GetExport(Handle, "MockLoadSingleScene");
                fnSetAdditiveScene = (delegate* unmanaged[Cdecl]<int, int, char*, char*, int, void>)NativeLibrary.GetExport(Handle, "MockSetAdditiveScene");
                fnSetSceneCount = (delegate* unmanaged[Cdecl]<int, void>)NativeLibrary.GetExport(Handle, "MockSetSceneCount");
                fnNameQueryCalls = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(Handle, "MockNameQueryCalls");
            }

            public void ResetState(uint flags) => fnResetState(flags);
            public void SetFlags(uint flags) => fnSetFlags(flags);
            public void SetReentrancyHook(IntPtr hook) => fnSetReentrancyHook(hook);
            public void SetSceneCount(int count) => fnSetSceneCount(count);
            public uint NameQueryCalls() => fnNameQueryCalls();

            public void LoadSingleScene(int handle, string name, string path, int roots)
            {
                fixed (char* pName = name)
                fixed (char* pPath = path)
                {
                    fnLoadSingleScene(handle, pName, pPath, roots);
                }
            }

            public void SetAdditiveScene(int slot, int handle, string name, string path, int roots)
            {
                fixed (char* pName = name)
                fixed (char* pPath = path)
                {
                    fnSetAdditiveScene(slot, handle, pName, pPath, roots);
                }
            }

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

            // 1. ABI/size mismatch + baseline/single/additive/unload transitions + 1,000-frame 0 B allocs.
            mock.ResetState(0u);
            using (var client = new Il2CppSceneDiscoveryClient(runtimeDllPath))
            {
                Require(client.LoadedAbiVersion == Il2CppSceneDiscoveryClient.ExpectedAbiVersion, $"{label}: ABI mismatch");

                UgevrIl2CppSceneInitParamsNative badVer = default;
                badVer.StructSize = (uint)sizeof(UgevrIl2CppSceneInitParamsNative);
                badVer.AbiVersion = 99u;
                badVer.GameAssemblyModule = mock.Handle;
                Require(client.InitializeRaw(ref badVer) == UgevrIl2CppSceneStatus.AbiVersionMismatch,
                    $"{label}: expected AbiVersionMismatch");

                UgevrIl2CppSceneInitParamsNative badSz = default;
                badSz.StructSize = 8u;
                badSz.AbiVersion = Il2CppSceneDiscoveryClient.ExpectedAbiVersion;
                badSz.GameAssemblyModule = mock.Handle;
                Require(client.InitializeRaw(ref badSz) == UgevrIl2CppSceneStatus.StructSizeMismatch,
                    $"{label}: expected StructSizeMismatch");

                Require(client.Initialize(mock.Handle) == UgevrIl2CppSceneStatus.Ok, $"{label}: Initialize failed");
                Require(client.Initialize(mock.Handle) == UgevrIl2CppSceneStatus.AlreadyInitialized,
                    $"{label}: expected AlreadyInitialized");

                // Baseline poll -> generation 1, changed = 1
                Require(client.PollScene(out UgevrIl2CppSceneSnapshotNative snap) == UgevrIl2CppSceneStatus.Ok,
                    $"{label}: baseline PollScene failed");
                Require(snap.SceneGeneration == 1u && snap.Changed == 1 &&
                        snap.ActiveSceneHandle == 100 && snap.SceneCount == 1 && snap.EnumeratedCount == 1u &&
                        snap.ReadActiveSceneName() == "MainMenu" &&
                        snap.ReadActiveScenePath() == "Assets/Scenes/MainMenu.unity" &&
                        snap.GetSceneEntry(0).Handle == 100 && snap.GetSceneEntry(0).ReadName() == "MainMenu",
                    $"{label}: baseline snapshot mismatch");
                ulong hash1 = snap.LoadedScenesHash;

                // Steady-state poll -> generation 1, changed = 0, 0 new name icall queries
                uint namesAfterBaseline = mock.NameQueryCalls();
                Require(client.PollScene(out snap) == UgevrIl2CppSceneStatus.Ok &&
                        snap.SceneGeneration == 1u && snap.Changed == 0 && snap.LoadedScenesHash == hash1,
                    $"{label}: steady-state poll mismatch");
                Require(mock.NameQueryCalls() == namesAfterBaseline, $"{label}: steady-state queried names unexpectedly");

                // Single-scene transition -> generation 2
                mock.LoadSingleScene(200, "Level01", "Assets/Scenes/Level01.unity", 42);
                Require(client.PollScene(out snap) == UgevrIl2CppSceneStatus.Ok &&
                        snap.SceneGeneration == 2u && snap.Changed == 1 &&
                        snap.ActiveSceneHandle == 200 && snap.ActiveSceneRootCount == 42 &&
                        snap.ReadActiveSceneName() == "Level01" &&
                        snap.LoadedScenesHash != hash1,
                    $"{label}: single-scene transition mismatch");
                ulong hash2 = snap.LoadedScenesHash;

                // Additive scene load -> generation 3
                mock.SetAdditiveScene(1, 201, "LightingChunk", "Assets/Scenes/LightingChunk.unity", 7);
                Require(client.PollScene(out snap) == UgevrIl2CppSceneStatus.Ok &&
                        snap.SceneGeneration == 3u && snap.Changed == 1 &&
                        snap.SceneCount == 2 && snap.EnumeratedCount == 2u &&
                        snap.GetSceneEntry(1).Handle == 201 && snap.GetSceneEntry(1).ReadName() == "LightingChunk" &&
                        snap.LoadedScenesHash != hash2,
                    $"{label}: additive scene load mismatch");
                ulong hash3 = snap.LoadedScenesHash;

                // Same-frame additive swap (same count=2, different handle) -> generation 4
                mock.SetAdditiveScene(1, 202, "AudioChunk", "Assets/Scenes/AudioChunk.unity", 4);
                Require(client.PollScene(out snap) == UgevrIl2CppSceneStatus.Ok &&
                        snap.SceneGeneration == 4u && snap.Changed == 1 &&
                        snap.SceneCount == 2 && snap.GetSceneEntry(1).Handle == 202 &&
                        snap.LoadedScenesHash != hash3,
                    $"{label}: same-frame additive swap mismatch");

                // Unload additive scene -> generation 5
                mock.SetSceneCount(1);
                Require(client.PollScene(out snap) == UgevrIl2CppSceneStatus.Ok &&
                        snap.SceneGeneration == 5u && snap.Changed == 1 && snap.SceneCount == 1,
                    $"{label}: additive unload mismatch");

                // Wrong-thread enforcement on PollScene/Shutdown + concurrent ReadDiagnostics.
                UgevrIl2CppSceneStatus wtPoll = UgevrIl2CppSceneStatus.Ok;
                UgevrIl2CppSceneStatus wtShut = UgevrIl2CppSceneStatus.Ok;
                UgevrIl2CppSceneStatus bgDiagSt = UgevrIl2CppSceneStatus.Busy;
                UgevrIl2CppSceneDiagnosticsNative bgDiag = default;
                var bg = new Thread(() =>
                {
                    wtPoll = client.PollScene(out _);
                    wtShut = client.Shutdown();
                    bgDiagSt = client.ReadDiagnostics(out bgDiag);
                });
                bg.Start();
                bg.Join();
                Require(wtPoll == UgevrIl2CppSceneStatus.WrongThread && wtShut == UgevrIl2CppSceneStatus.WrongThread,
                    $"{label}: wrong-thread refusal failed");
                uint expectedAbiMode = isUnity6000
                    ? (uint)UgevrIl2CppSceneAbiMode.Marshalled6000
                    : (uint)UgevrIl2CppSceneAbiMode.Direct2018To2023;
                Require(bgDiagSt == UgevrIl2CppSceneStatus.Ok && bgDiag.Initialized == 1 &&
                        bgDiag.AbiMode == expectedAbiMode && bgDiag.CurrentGeneration == 5u,
                    $"{label}: concurrent ReadDiagnostics mismatch");

                // 1,000-frame steady-state 0 B managed allocation check + 0 name queries.
                for (int w = 0; w < 5; w++)
                {
                    Require(client.PollScene(out _) == UgevrIl2CppSceneStatus.Ok, $"{label}: warmup PollScene failed");
                    Require(client.ReadDiagnostics(out _) == UgevrIl2CppSceneStatus.Ok, $"{label}: warmup ReadDiagnostics failed");
                }
                uint namesBefore = mock.NameQueryCalls();
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1000; i++)
                {
                    if (client.PollScene(out UgevrIl2CppSceneSnapshotNative s) != UgevrIl2CppSceneStatus.Ok ||
                        s.Changed != 0 || s.SceneGeneration != 5u)
                    {
                        throw new InvalidOperationException($"{label}: 1000-frame PollScene failed at {i}");
                    }
                    if (client.ReadDiagnostics(out _) != UgevrIl2CppSceneStatus.Ok)
                    {
                        throw new InvalidOperationException($"{label}: 1000-frame ReadDiagnostics failed at {i}");
                    }
                }
                long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
                Require(allocDelta == 0L, $"{label}: expected 0 B across 1,000 steady-state polls, got {allocDelta} B");
                Require(mock.NameQueryCalls() == namesBefore, $"{label}: steady-state polls invoked name icalls");

                // SEH fault resilience
                mock.SetFlags(kFaultOnActiveScene);
                Require(client.PollScene(out _) == UgevrIl2CppSceneStatus.Fault, $"{label}: expected Fault on SEH simulation");
                mock.SetFlags(0u);
                Require(client.ReadDiagnostics(out UgevrIl2CppSceneDiagnosticsNative postFaultDiag) == UgevrIl2CppSceneStatus.Ok &&
                        postFaultDiag.SehFaults >= 1ul, $"{label}: SEH fault counter not incremented");

                Require(client.Shutdown() == UgevrIl2CppSceneStatus.Ok, $"{label}: clean Shutdown failed");
            }

            // 2. Stripped icalls fail-closed.
            mock.ResetState(kStripAll);
            using (var client = new Il2CppSceneDiscoveryClient(runtimeDllPath))
            {
                Require(client.Initialize(mock.Handle) == UgevrIl2CppSceneStatus.MissingCapabilities,
                    $"{label}: stripped icalls must fail closed");
            }

            // 3. Reentrant Busy + reentrant Dispose() with paused concurrent ReadDiagnostics admission.
            mock.ResetState(0u);
            {
                var client = new Il2CppSceneDiscoveryClient(runtimeDllPath);
                Require(client.Initialize(mock.Handle) == UgevrIl2CppSceneStatus.Ok, $"{label}: reentrancy init failed");

                s_activeCallbackClient = client;
                s_callbackInvoked = false;
                s_callbackSawBusyDiag = false;
                s_callbackSawBusyShutdown = false;
                s_callbackSawBusyPoll = false;
                s_callbackTriggerReentrantDispose = true;
                s_diagAdmitted = new ManualResetEventSlim(false);
                s_releaseDiagAfterDispose = new ManualResetEventSlim(false);
                s_concurrentDiagThread = null;
                s_concurrentDiagException = null;

                delegate* unmanaged[Cdecl]<void> hookPtr = &ReentrancyNativeCallback;
                mock.SetReentrancyHook((IntPtr)hookPtr);

                Require(client.PollScene(out _) == UgevrIl2CppSceneStatus.Ok, $"{label}: poll with reentrant hook failed");
                mock.SetReentrancyHook(IntPtr.Zero);
                s_activeCallbackClient = null;
                s_callbackTriggerReentrantDispose = false;

                Require(s_concurrentDiagThread != null, $"{label}: concurrent diag thread not started");
                s_concurrentDiagThread.Join();
                s_diagAdmitted.Dispose();
                s_releaseDiagAfterDispose.Dispose();

                Require(s_callbackInvoked && s_callbackSawBusyDiag && s_callbackSawBusyShutdown && s_callbackSawBusyPoll,
                    $"{label}: reentrant Busy checks failed");
                Require(s_concurrentDiagException == null &&
                        s_concurrentDiagStatus == UgevrIl2CppSceneStatus.Ok &&
                        s_concurrentDiagOutput.Initialized == 1,
                    $"{label}: concurrent admitted ReadDiagnostics failed during reentrant Dispose: {s_concurrentDiagException}");

                // Client deferred disposal without unloading DLL while reentrant callback ran.
                Require(client.IsDisposePending && !client.IsDisposed && client.RetainedNativeLibraryOnDispose,
                    $"{label}: reentrant Dispose must defer cleanly");
                Require(client.PollScene(out _) == UgevrIl2CppSceneStatus.ShuttingDown,
                    $"{label}: PollScene must reject with ShuttingDown while disposePending");

                // Owner thread finishes Shutdown() -> DLL cleanly unloaded.
                Require(client.Shutdown() == UgevrIl2CppSceneStatus.Ok, $"{label}: post-reentrant Shutdown failed");
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: client must finalize disposal and release DLL after Shutdown");
            }

            // 4. Non-owner Dispose() custody: defers without off-thread native teardown, owner completes Shutdown().
            mock.ResetState(0u);
            {
                var client = new Il2CppSceneDiscoveryClient(runtimeDllPath);
                Require(client.Initialize(mock.Handle) == UgevrIl2CppSceneStatus.Ok, $"{label}: non-owner dispose init failed");

                var bgDispose = new Thread(() => client.Dispose());
                bgDispose.Start();
                bgDispose.Join();

                Require(client.IsDisposePending && !client.IsDisposed && client.RetainedNativeLibraryOnDispose,
                    $"{label}: non-owner Dispose must retain DLL until owner Shutdown");
                Require(client.PollScene(out _) == UgevrIl2CppSceneStatus.ShuttingDown,
                    $"{label}: PollScene must reject after non-owner Dispose");
                Require(client.Shutdown() == UgevrIl2CppSceneStatus.Ok, $"{label}: owner Shutdown after non-owner Dispose failed");
                Require(client.IsDisposed && !client.RetainedNativeLibraryOnDispose,
                    $"{label}: client must release DLL once owner Shutdown completes");
            }

            Console.WriteLine($"Il2CppSceneDiscoveryClient live P/Invoke suite passed ({label}, 1000-frame 0 B allocs)");
        }

        static int Main(string[] args)
        {
            if (args.Length < 3)
            {
                Console.Error.WriteLine("Usage: Il2CppSceneDiscovery.exe <runtimeDll> <mock2021Dll> <mock6000Dll>");
                return 2;
            }

            try
            {
                RunSuite(args[0], args[1], isUnity6000: false);
                RunSuite(args[0], args[2], isUnity6000: true);
                Console.WriteLine("All Il2CppSceneDiscoveryClient live C#->C++ tests passed (Direct 2018-2023 + Unity 6000 _Injected)");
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
