using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr.Il2Cpp;

static class Program
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + message);
    }

    static unsafe void CheckAbiSizes()
    {
        Check(Marshal.SizeOf<Il2CppVec3>() == 12, "Il2CppVec3 size");
        Check(Marshal.SizeOf<Il2CppQuat>() == 16, "Il2CppQuat size");
        Check(Marshal.SizeOf<Il2CppRect>() == 16, "Il2CppRect size");
        Check(sizeof(Il2CppMat4) == 64, "Il2CppMat4 size");
        Check(sizeof(Il2CppUnityVersionNative) == 52, "Il2CppUnityVersionNative size");
        Check(sizeof(Il2CppBridgeDiagnosticsNative) == 152, "Il2CppBridgeDiagnosticsNative size");
        Console.WriteLine("PASS managed ABI struct sizes match native static_asserts");
    }

    static void CheckVersionParsing()
    {
        Check(UnityVersionInfo.TryParse("2019.4.31f1", out var v) &&
              v.Major == 2019 && v.Minor == 4 && v.Patch == 31 && v.ReleaseType == 'f' && v.Build == 1 &&
              UnityVersionInfo.ClassifyAbi(v) == Il2CppUnityAbiTier.Unity2018To2023, "2019.4.31f1");
        Check(UnityVersionInfo.TryParse("2018.1.9f2", out v) &&
              UnityVersionInfo.ClassifyAbi(v) == Il2CppUnityAbiTier.Unsupported, "2018.1 unsupported");
        Check(UnityVersionInfo.TryParse("2018.2.0f2", out v) &&
              UnityVersionInfo.ClassifyAbi(v) == Il2CppUnityAbiTier.Unity2018To2023, "2018.2 supported");
        Check(UnityVersionInfo.TryParse("6000.0.23f1", out v) &&
              UnityVersionInfo.ClassifyAbi(v) == Il2CppUnityAbiTier.Unity6000Marshalled, "6000.0 marshalled");
        Check(UnityVersionInfo.TryParse("2022.3.50.1234", out v) &&
              v.Build == 1234 && UnityVersionInfo.ClassifyAbi(v) == Il2CppUnityAbiTier.Unity2018To2023, "PE FileVersion");
        Check(!UnityVersionInfo.TryParse("bad", out _), "malformed");
        Check(!UnityVersionInfo.TryParse("2019.4.31f1 extra", out _), "trailing junk");
        Console.WriteLine("PASS managed UnityVersionInfo parsing & ABI classification");
    }

    sealed class StubTransport : IIl2CppIcallTransport
    {
        public bool ReturnUnavailableForFovAndSize;
        public float NativeFov = 70f;
        public Il2CppVec3 Pos = new Il2CppVec3(1f, 2f, 3f);
        public Il2CppQuat Rot = new Il2CppQuat(0f, 0f, 0f, 1f);
        public bool Disposed;
        public ManualResetEventSlim ReadDiagEntered;
        public ManualResetEventSlim AllowReadDiagExit;

        public Il2CppStatus BindModule(IntPtr mod, string versionOverride) => Il2CppStatus.Ok;
        public Il2CppStatus Drain() => Il2CppStatus.Ok;
        public unsafe Il2CppStatus ReadDiagnostics(out Il2CppBridgeDiagnosticsNative diagnostics)
        {
            ReadDiagEntered?.Set();
            AllowReadDiagExit?.Wait();
            if (Disposed) throw new InvalidOperationException("Use-after-dispose in ReadDiagnostics!");
            diagnostics = default;
            diagnostics.Size = (uint)sizeof(Il2CppBridgeDiagnosticsNative);
            diagnostics.Version = 1;
            diagnostics.UnityVersion.Major = 2021;
            diagnostics.UnityVersion.Minor = 3;
            diagnostics.UnityVersion.Patch = 45;
            diagnostics.AbiTier = (uint)Il2CppUnityAbiTier.Unity2018To2023;
            diagnostics.Capabilities = (ulong)Il2CppCapabilities.CoreStereo;
            diagnostics.Bound = 1;
            return Il2CppStatus.Ok;
        }
        public Il2CppStatus ComponentGetTransform(IntPtr component, out IntPtr transform) { transform = (IntPtr)0x200; return Il2CppStatus.Ok; }
        public Il2CppStatus CameraGetMain(out IntPtr camera) { camera = (IntPtr)0x100; return Il2CppStatus.Ok; }
        public Il2CppStatus CameraGetTargetTexture(IntPtr camera, out IntPtr texture) { texture = IntPtr.Zero; return Il2CppStatus.Ok; }
        public Il2CppStatus CameraSetTargetTexture(IntPtr camera, IntPtr texture) => Il2CppStatus.Ok;
        public Il2CppStatus CameraGetProjectionMatrix(IntPtr camera, out Il2CppMat4 matrix) { matrix = default; return Il2CppStatus.Ok; }
        public Il2CppStatus CameraSetProjectionMatrix(IntPtr camera, in Il2CppMat4 matrix) => Il2CppStatus.Ok;
        public Il2CppStatus CameraResetProjectionMatrix(IntPtr camera) => Il2CppStatus.Ok;
        public Il2CppStatus CameraGetWorldToCameraMatrix(IntPtr camera, out Il2CppMat4 matrix) { matrix = default; return Il2CppStatus.Ok; }
        public Il2CppStatus CameraSetWorldToCameraMatrix(IntPtr camera, in Il2CppMat4 matrix) => Il2CppStatus.Ok;
        public Il2CppStatus CameraResetWorldToCameraMatrix(IntPtr camera) => Il2CppStatus.Ok;
        public Il2CppStatus CameraGetFieldOfView(IntPtr camera, out float fov)
        {
            if (ReturnUnavailableForFovAndSize) { fov = 0; return Il2CppStatus.SymbolUnavailable; }
            fov = NativeFov;
            return Il2CppStatus.Ok;
        }
        public Il2CppStatus CameraSetFieldOfView(IntPtr camera, float fov)
        {
            if (ReturnUnavailableForFovAndSize) return Il2CppStatus.SymbolUnavailable;
            NativeFov = fov;
            return Il2CppStatus.Ok;
        }
        public Il2CppStatus CameraGetNearClipPlane(IntPtr camera, out float nearClip) { nearClip = 0.05f; return Il2CppStatus.Ok; }
        public Il2CppStatus CameraGetFarClipPlane(IntPtr camera, out float farClip) { farClip = 1000f; return Il2CppStatus.Ok; }
        public Il2CppStatus CameraRender(IntPtr camera) => Il2CppStatus.Ok;
        public Il2CppStatus TransformGetPosition(IntPtr transform, out Il2CppVec3 position) { position = Pos; return Il2CppStatus.Ok; }
        public Il2CppStatus TransformSetPosition(IntPtr transform, in Il2CppVec3 position) { Pos = position; return Il2CppStatus.Ok; }
        public Il2CppStatus TransformGetRotation(IntPtr transform, out Il2CppQuat rotation) { rotation = Rot; return Il2CppStatus.Ok; }
        public Il2CppStatus TransformSetRotation(IntPtr transform, in Il2CppQuat rotation) { Rot = rotation; return Il2CppStatus.Ok; }
        public Il2CppStatus RenderTextureCreate(IntPtr renderTexture, out bool created) { created = true; return Il2CppStatus.Ok; }
        public Il2CppStatus RenderTextureRelease(IntPtr renderTexture) => Il2CppStatus.Ok;
        public Il2CppStatus RenderTextureIsCreated(IntPtr renderTexture, out bool created) { created = true; return Il2CppStatus.Ok; }
        public Il2CppStatus TextureGetNativeTexturePtr(IntPtr texture, out IntPtr nativePtr) { nativePtr = (IntPtr)0x5555; return Il2CppStatus.Ok; }
        public Il2CppStatus TextureGetWidth(IntPtr texture, out int width)
        {
            if (ReturnUnavailableForFovAndSize) { width = 0; return Il2CppStatus.SymbolUnavailable; }
            width = 1024;
            return Il2CppStatus.Ok;
        }
        public Il2CppStatus TextureGetHeight(IntPtr texture, out int height)
        {
            if (ReturnUnavailableForFovAndSize) { height = 0; return Il2CppStatus.SymbolUnavailable; }
            height = 768;
            return Il2CppStatus.Ok;
        }
        public void Dispose() => Disposed = true;
    }

    static void CheckManagedClientBehavior()
    {
        var transport = new StubTransport { ReturnUnavailableForFovAndSize = true };
        float fallbackFov = 88f;
        var fallbacks = new Il2CppManagedFallbacks
        {
            CameraGetFieldOfView = _ => fallbackFov,
            CameraSetFieldOfView = (_, v) => fallbackFov = v,
            TextureGetWidth = _ => 2048,
            TextureGetHeight = _ => 1536
        };

        using var client = new Il2CppIcallClient(transport, fallbacks);
        Check(client.BindModule((IntPtr)1, "2017.4.40f1") == Il2CppStatus.UnsupportedUnityVersion, "pre-check refuses 2017.4");
        Check(client.BindModule((IntPtr)1, "2021.3.45f1") == Il2CppStatus.Ok, "bind 2021.3");

        Check(client.TryReadDiagnostics(out var snap) == Il2CppStatus.Ok && snap.HasCoreStereo && snap.Bound, "diagnostics snapshot");
        Check(client.TryGetCameraFieldOfView((IntPtr)0x100, out float fov) == Il2CppStatus.Ok && fov == 88f, "fallback fov get");
        Check(client.TrySetCameraFieldOfView((IntPtr)0x100, 102f) == Il2CppStatus.Ok && fallbackFov == 102f, "fallback fov set");
        Check(client.TrySetCameraFieldOfView((IntPtr)0x100, 180f) == Il2CppStatus.InvalidValue, "invalid fov");
        Check(client.TryGetTextureSize((IntPtr)0x300, out int w, out int h) == Il2CppStatus.Ok && w == 2048 && h == 1536, "fallback tex size");
        Check(client.TrySetTransformPosition((IntPtr)0x200, new Il2CppVec3(float.NaN, 0f, 0f)) == Il2CppStatus.InvalidValue, "NaN pos");
        Check(client.TrySetTransformRotation((IntPtr)0x200, new Il2CppQuat(0f, 0f, 0f, 0f)) == Il2CppStatus.InvalidValue, "zero quat");

        Il2CppStatus offThreadStatus = Il2CppStatus.Ok;
        var worker = new Thread(() => offThreadStatus = client.TryRenderCamera((IntPtr)0x100));
        worker.Start();
        worker.Join();
        Check(offThreadStatus == Il2CppStatus.WrongThread, "wrong thread rejected");

        client.Dispose();
        Check(transport.Disposed, "transport disposed");
        Check(client.TryRenderCamera((IntPtr)0x100) == Il2CppStatus.Drained, "post-dispose drained");

        // Deterministic concurrency check: Dispose() must wait for in-flight off-thread TryReadDiagnostics().
        using var entered = new ManualResetEventSlim(false);
        using var allowExit = new ManualResetEventSlim(false);
        var gatedTransport = new StubTransport { ReadDiagEntered = entered, AllowReadDiagExit = allowExit };
        var gatedClient = new Il2CppIcallClient(gatedTransport);
        Il2CppStatus diagStatus = Il2CppStatus.NotBound;
        Exception diagError = null;
        var diagThread = new Thread(() =>
        {
            try { diagStatus = gatedClient.TryReadDiagnostics(out _); }
            catch (Exception ex) { diagError = ex; }
        });
        diagThread.Start();
        Check(entered.Wait(TimeSpan.FromSeconds(5)), "diag thread entered ReadDiagnostics");
        var releaseThread = new Thread(() =>
        {
            Thread.Sleep(25);
            Check(!gatedTransport.Disposed, "transport must not dispose while ReadDiagnostics is in flight");
            allowExit.Set();
        });
        releaseThread.Start();
        gatedClient.Dispose();
        diagThread.Join();
        releaseThread.Join();
        Check(diagError == null && diagStatus == Il2CppStatus.Ok, "in-flight TryReadDiagnostics completed cleanly before dispose");
        Check(gatedTransport.Disposed, "gated transport disposed after in-flight ReadDiagnostics exited");
        Check(gatedClient.TryReadDiagnostics(out _) == Il2CppStatus.Drained, "post-dispose TryReadDiagnostics drained");
        Console.WriteLine("PASS managed Il2CppIcallClient validation, fallback, thread, concurrency, and drain checks");
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void ConfigureFakeFn([MarshalAs(UnmanagedType.LPStr)] string version, uint flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate IntPtr GetPtrFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int GetIntFn();

    static void CheckLiveNativeInteropIfAvailable()
    {
        string nativeDir = Environment.GetEnvironmentVariable("UGEVR_TEST_NATIVE_DIR");
        if (string.IsNullOrEmpty(nativeDir)) return;

        string bridgePath = Path.Combine(nativeDir, "UgevrIl2CppIcall.dll");
        string fakePath = Path.Combine(nativeDir, "FakeGameAssembly.dll");
        IntPtr fakeMod = NativeLibrary.Load(fakePath);
        try
        {
            var configure = Marshal.GetDelegateForFunctionPointer<ConfigureFakeFn>(
                NativeLibrary.GetExport(fakeMod, "FakeGameAssemblyConfigure"));
            var getRt = Marshal.GetDelegateForFunctionPointer<GetPtrFn>(
                NativeLibrary.GetExport(fakeMod, "FakeGameAssemblyGetRenderTexture"));
            var getRenderCount = Marshal.GetDelegateForFunctionPointer<GetIntFn>(
                NativeLibrary.GetExport(fakeMod, "FakeGameAssemblyGetRenderCount"));

            configure("2020.3.48f1", 0);
            using var transport = new NativeIl2CppIcallTransport(bridgePath);
            using var client = new Il2CppIcallClient(transport);
            Check(client.BindModule(fakeMod) == Il2CppStatus.Ok, "native BindModule");
            Check(client.TryReadDiagnostics(out var snap) == Il2CppStatus.Ok, "native diagnostics");
            Check(snap.Bound && snap.HasCoreStereo && snap.UnityVersion.Raw == "2020.3.48f1", "native diag fields");
            Check(transport.CameraGetMain(out IntPtr cam) == Il2CppStatus.Ok && cam != IntPtr.Zero, "native CameraGetMain");
            Check(transport.ComponentGetTransform(cam, out IntPtr tr) == Il2CppStatus.Ok && tr != IntPtr.Zero, "native get_transform");
            Check(client.TrySetTransformPosition(tr, new Il2CppVec3(7.5f, -2.0f, 3.25f)) == Il2CppStatus.Ok, "native SetPos");
            Check(client.TryGetTransformPosition(tr, out var pos) == Il2CppStatus.Ok &&
                  pos.X == 7.5f && pos.Y == -2.0f && pos.Z == 3.25f, "native GetPos");
            Check(client.TrySetCameraTargetTexture(cam, getRt()) == Il2CppStatus.Ok, "native SetTargetTexture");
            Check(client.TryRenderCamera(cam) == Il2CppStatus.Ok && getRenderCount() == 1, "native CameraRender");
            Check(client.TryGetTextureSize(getRt(), out int w, out int h) == Il2CppStatus.Ok && w == 1920 && h == 1080, "native tex size");
            Check(client.TryGetNativeTexturePtr(getRt(), out IntPtr texPtr) == Il2CppStatus.Ok && texPtr == (IntPtr)0x12345678, "native tex ptr");
            client.Dispose();
            Check(client.TryReadDiagnostics(out _) == Il2CppStatus.Drained, "post-dispose client diag drained");
            Check(transport.ReadDiagnostics(out _) == Il2CppStatus.Drained, "post-dispose transport diag drained");
            Check(transport.CameraGetMain(out _) == Il2CppStatus.Drained, "post-dispose transport call drained");

            // Stress test concurrent off-thread TryReadDiagnostics() + transport.ReadDiagnostics() vs Dispose()/NativeLibrary.Free().
            for (int round = 0; round < 6; round++)
            {
                configure("2020.3.48f1", 0);
                using var raceTransport = new NativeIl2CppIcallTransport(bridgePath);
                using var raceClient = new Il2CppIcallClient(raceTransport);
                Check(raceClient.BindModule(fakeMod) == Il2CppStatus.Ok, "race BindModule");

                int stop = 0;
                int unexpected = 0;
                Exception workerEx = null;
                var threads = new Thread[4];
                for (int t = 0; t < threads.Length; t++)
                {
                    bool directTransport = (t % 2) == 1;
                    threads[t] = new Thread(() =>
                    {
                        try
                        {
                            while (Volatile.Read(ref stop) == 0)
                            {
                                var st = directTransport
                                    ? raceTransport.ReadDiagnostics(out _)
                                    : raceClient.TryReadDiagnostics(out _);
                                if (st != Il2CppStatus.Ok && st != Il2CppStatus.Drained && st != Il2CppStatus.NotBound)
                                {
                                    Interlocked.Increment(ref unexpected);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            workerEx = ex;
                        }
                    });
                    threads[t].Start();
                }

                Thread.Sleep(15);
                raceClient.Dispose();
                Volatile.Write(ref stop, 1);
                foreach (var th in threads) th.Join();
                Check(workerEx == null && unexpected == 0, "concurrent TryReadDiagnostics vs Dispose/NativeLibrary.Free race-free");
            }
            Console.WriteLine("PASS live P/Invoke NativeIl2CppIcallTransport <-> UgevrIl2CppIcall.dll <-> FakeGameAssembly.dll");
        }
        finally
        {
            NativeLibrary.Free(fakeMod);
        }
    }

    static void Main()
    {
        CheckAbiSizes();
        CheckVersionParsing();
        CheckManagedClientBehavior();
        CheckLiveNativeInteropIfAvailable();
        Console.WriteLine("ALL Il2CppIcall managed contract tests PASSED");
    }
}
