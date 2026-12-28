using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Ugevr.Il2Cpp;
using RestoreMode = Ugevr.Il2Cpp.Il2CppCameraMatrixRestoreMode;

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

    static unsafe Il2CppMat4 MakeDiagMatrix(float d0, float d1, float d2, float d3)
    {
        Il2CppMat4 m = default;
        m.M[0] = d0;
        m.M[5] = d1;
        m.M[10] = d2;
        m.M[15] = d3;
        return m;
    }

    static unsafe bool IsIdentity(in Il2CppMat4 m)
    {
        fixed (float* p = m.M)
        {
            for (int i = 0; i < 16; i++)
            {
                float expected = (i % 5 == 0) ? 1f : 0f;
                if (Math.Abs(p[i] - expected) > 1e-5f) return false;
            }
        }
        return true;
    }

    sealed class StubTransport : IIl2CppIcallTransport
    {
        public bool ReturnUnavailableForFovAndSize;
        public bool StripCameraRender;
        public bool StripSetProjectionMatrix;
        public int FailRenderOnCallNumber;
        public int ReplaceLeftAfter = -1;
        public bool ReplaceLeftOnCreate, ReplaceLeftOnRestore;
        public Il2CppStatus FailResetProjectionStatus = Il2CppStatus.Ok;
        public float NativeFov = 70f;
        public Il2CppVec3 Pos = new Il2CppVec3(1f, 2f, 3f);
        public Il2CppQuat Rot = new Il2CppQuat(0f, 0f, 0f, 1f);
        public IntPtr CurrentTargetTexture;
        public bool ExplicitProjMatrix;
        public bool ExplicitViewMatrix;
        public Il2CppMat4 CurrentProj = MakeDiagMatrix(1f, 1f, 1f, 1f);
        public Il2CppMat4 CurrentView = MakeDiagMatrix(1f, 1f, 1f, 1f);
        public int ResetProjCount;
        public int ResetViewCount;
        public int SetTargetCount;
        public int RenderCount;
        public bool RightRtCreated;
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
        public Il2CppStatus CameraGetTargetTexture(IntPtr camera, out IntPtr texture) { texture = CurrentTargetTexture; return Il2CppStatus.Ok; }
        public Il2CppStatus CameraSetTargetTexture(IntPtr camera, IntPtr texture)
        {
            CurrentTargetTexture = texture;
            SetTargetCount++;
            if (ReplaceLeftOnRestore && texture == (IntPtr)0xBEEF) ReplaceLeftAfter = 0;
            return Il2CppStatus.Ok;
        }
        unsafe Il2CppMat4 ComputeAutoView()
        {
            var m = MakeDiagMatrix(1f, 1f, 1f, 1f);
            m.M[12] = -Pos.X;
            m.M[13] = -Pos.Y;
            m.M[14] = -Pos.Z;
            return m;
        }

        unsafe Il2CppMat4 ComputeAutoProj()
        {
            float scale = 1f / (float)Math.Tan(NativeFov * Math.PI / 360.0);
            return MakeDiagMatrix(scale, scale, -1.001f, 0f);
        }

        public Il2CppStatus CameraGetProjectionMatrix(IntPtr camera, out Il2CppMat4 matrix)
        {
            matrix = ExplicitProjMatrix ? CurrentProj : ComputeAutoProj();
            return Il2CppStatus.Ok;
        }
        public Il2CppStatus CameraSetProjectionMatrix(IntPtr camera, in Il2CppMat4 matrix)
        {
            if (StripSetProjectionMatrix) return Il2CppStatus.SymbolUnavailable;
            ExplicitProjMatrix = true;
            CurrentProj = matrix;
            return Il2CppStatus.Ok;
        }
        public Il2CppStatus CameraResetProjectionMatrix(IntPtr camera)
        {
            ResetProjCount++;
            if (FailResetProjectionStatus != Il2CppStatus.Ok) return FailResetProjectionStatus;
            ExplicitProjMatrix = false;
            CurrentProj = MakeDiagMatrix(1f, 1f, 1f, 1f);
            return Il2CppStatus.Ok;
        }
        public Il2CppStatus CameraGetWorldToCameraMatrix(IntPtr camera, out Il2CppMat4 matrix)
        {
            matrix = ExplicitViewMatrix ? CurrentView : ComputeAutoView();
            return Il2CppStatus.Ok;
        }
        public Il2CppStatus CameraSetWorldToCameraMatrix(IntPtr camera, in Il2CppMat4 matrix)
        {
            ExplicitViewMatrix = true;
            CurrentView = matrix;
            return Il2CppStatus.Ok;
        }
        public Il2CppStatus CameraResetWorldToCameraMatrix(IntPtr camera)
        {
            ResetViewCount++;
            ExplicitViewMatrix = false;
            CurrentView = MakeDiagMatrix(1f, 1f, 1f, 1f);
            return Il2CppStatus.Ok;
        }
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
        public Il2CppStatus CameraRender(IntPtr camera)
        {
            if (StripCameraRender) return Il2CppStatus.SymbolUnavailable;
            RenderCount++;
            if (FailRenderOnCallNumber > 0 && RenderCount == FailRenderOnCallNumber)
                return Il2CppStatus.DestroyedObject;
            return Il2CppStatus.Ok;
        }
        public Il2CppStatus TransformGetPosition(IntPtr transform, out Il2CppVec3 position) { position = Pos; return Il2CppStatus.Ok; }
        public Il2CppStatus TransformSetPosition(IntPtr transform, in Il2CppVec3 position) { Pos = position; return Il2CppStatus.Ok; }
        public Il2CppStatus TransformGetRotation(IntPtr transform, out Il2CppQuat rotation) { rotation = Rot; return Il2CppStatus.Ok; }
        public Il2CppStatus TransformSetRotation(IntPtr transform, in Il2CppQuat rotation) { Rot = rotation; return Il2CppStatus.Ok; }
        public Il2CppStatus RenderTextureCreate(IntPtr renderTexture, out bool created)
        {
            if (renderTexture == (IntPtr)0x302) RightRtCreated = true;
            if (ReplaceLeftOnCreate) ReplaceLeftAfter = 0;
            created = true;
            return Il2CppStatus.Ok;
        }
        public Il2CppStatus RenderTextureRelease(IntPtr renderTexture)
        {
            if (renderTexture == (IntPtr)0x302) RightRtCreated = false;
            return Il2CppStatus.Ok;
        }
        public Il2CppStatus RenderTextureIsCreated(IntPtr renderTexture, out bool created)
        {
            created = renderTexture == (IntPtr)0x302 ? RightRtCreated : true;
            return Il2CppStatus.Ok;
        }
        public Il2CppStatus TextureGetNativeTexturePtr(IntPtr texture, out IntPtr nativePtr)
        {
            bool replaced = ReplaceLeftAfter >= 0 && RenderCount >= ReplaceLeftAfter;
            nativePtr = texture == (IntPtr)0x302 || replaced ? (IntPtr)0x6666 : (IntPtr)0x5555;
            return Il2CppStatus.Ok;
        }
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
        bool rendered = false;
        var fallbacks = new Il2CppManagedFallbacks
        {
            CameraRender = _ => rendered = true,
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

        Check(client.TryGetTextureSize(IntPtr.Zero, out w, out h) == Il2CppStatus.InvalidArgument && w == 0 && h == 0,
            "invalid target clears both outputs without fallback");
        transport.FailRenderOnCallNumber = 1;
        Check(client.TryRenderCamera((IntPtr)0x100) == Il2CppStatus.DestroyedObject && !rendered,
            "native errors other than missing symbols never trigger fallback");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            client.TryGetCameraFieldOfView((IntPtr)0x100, out _);
            client.TryGetTextureSize((IntPtr)0x300, out _, out _);
        }
        Check(GC.GetAllocatedBytesForCurrentThread() == before, "fallback dispatch allocates no managed memory");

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

    static unsafe bool MatricesEqual(in Il2CppMat4 a, in Il2CppMat4 b)
    {
        fixed (float* pa = a.M, pb = b.M)
        {
            for (int i = 0; i < 16; i++)
            {
                if (Math.Abs(pa[i] - pb[i]) > 1e-5f) return false;
            }
        }
        return true;
    }

    static unsafe void CheckStereoEyeDriverBehavior()
    {
        var leftView = MakeDiagMatrix(1f, 1f, 1f, 1f);
        leftView.M[12] = -0.032f;
        var rightView = MakeDiagMatrix(1f, 1f, 1f, 1f);
        rightView.M[12] = 0.032f;
        var leftProj = MakeDiagMatrix(1.1f, 1.2f, -1.01f, 0f);
        var rightProj = MakeDiagMatrix(1.15f, 1.2f, -1.01f, 0f);

        var left = new Il2CppEyeRenderRequest((IntPtr)0x301, leftView, leftProj);
        var right = new Il2CppEyeRenderRequest((IntPtr)0x302, rightView, rightProj);
        Il2CppStereoPassRequest Request(RestoreMode view = RestoreMode.ResetToAutomatic,
            RestoreMode projection = RestoreMode.ResetToAutomatic, bool main = false, bool alias = false) =>
            new(main ? IntPtr.Zero : (IntPtr)0x100, left, alias ? left : right, view, projection);

        // 0. Fail-closed check: Unspecified restore mode for view or projection refuses BEFORE any camera mutation.
        {
            var transport = new StubTransport { CurrentTargetTexture = (IntPtr)0xBEEF };
            using var client = new Il2CppIcallClient(transport);
            var driver = new Il2CppStereoEyeDriver(client);

            var alias = Request(alias: true);
            Check(driver.RenderStereoPair(alias).Status == Il2CppStatus.InvalidArgument &&
                  transport.SetTargetCount == 0 && transport.RenderCount == 0,
                "Aliased render targets refused before mutation");

            var reqDefault = Request(view: RestoreMode.Unspecified);
            var outDefault = driver.RenderStereoPair(in reqDefault);
            Check(outDefault.Status == Il2CppStatus.InvalidArgument && outDefault.RestoredCleanly &&
                  transport.SetTargetCount == 0 && transport.RenderCount == 0,
                "Unspecified view restore mode must fail closed before mutation");

            var reqProjUnspec = Request(projection: RestoreMode.Unspecified);
            var outProjUnspec = driver.RenderStereoPair(in reqProjUnspec);
            Check(outProjUnspec.Status == Il2CppStatus.InvalidArgument && outProjUnspec.RestoredCleanly &&
                  transport.SetTargetCount == 0 && transport.RenderCount == 0,
                "Unspecified projection restore mode must fail closed before mutation");
        }

        // Target wrappers stay distinct even when the underlying textures alias.
        foreach (var (transport, after) in new[] {
            (new StubTransport { ReplaceLeftAfter = 0 }, 0),
            (new StubTransport { ReplaceLeftOnCreate = true }, 0),
            (new StubTransport { ReplaceLeftAfter = 1 }, 1),
            (new StubTransport { ReplaceLeftAfter = 2 }, 2),
            (new StubTransport { ReplaceLeftOnRestore = true }, 2)
        })
        {
            transport.CurrentTargetTexture = (IntPtr)0xBEEF;
            using var client = new Il2CppIcallClient(transport);
            var outcome = new Il2CppStereoEyeDriver(client).RenderStereoPair(Request());
            Check(outcome.Status != Il2CppStatus.Ok && outcome.RestoredCleanly &&
                  transport.RenderCount == after && transport.CurrentTargetTexture == (IntPtr)0xBEEF &&
                  (after > 0 || transport.SetTargetCount == 0), "stale direct stereo targets advanced");
        }

        // 1. Automatic camera (ResetToAutomatic / ResetToAutomatic): renders both eyes, resets both explicit flags,
        //    and continues following subsequent Transform.position and Camera.fieldOfView updates!
        {
            var transport = new StubTransport { CurrentTargetTexture = (IntPtr)0xBEEF, RightRtCreated = false };
            using var client = new Il2CppIcallClient(transport);
            var driver = new Il2CppStereoEyeDriver(client);

            var req = Request(main: true);

            var outcome = driver.RenderStereoPair(in req);
            Check(outcome.Status == Il2CppStatus.Ok && outcome.BothEyesRendered && outcome.RestoredCleanly, "stereo happy path");
            Check(outcome.Camera == (IntPtr)0x100, "auto-discovered main camera");
            Check(Math.Abs(outcome.NearClip - 0.05f) < 1e-4f && Math.Abs(outcome.FarClip - 1000f) < 1e-4f, "clip planes captured");
            Check(outcome.LeftEye.NativeTexturePtr == (IntPtr)0x5555 && !outcome.LeftEye.CreatedRenderTexture, "left eye outcome");
            Check(outcome.RightEye.NativeTexturePtr == (IntPtr)0x6666 && outcome.RightEye.CreatedRenderTexture, "right eye auto-created");
            Check(transport.RenderCount == 2, "two eye renders");
            Check(transport.CurrentTargetTexture == (IntPtr)0xBEEF, "original targetTexture restored");
            Check(transport.ResetViewCount == 1 && transport.ResetProjCount == 1, "explicit view & proj matrices reset");
            Check(!transport.ExplicitViewMatrix && !transport.ExplicitProjMatrix, "automatic camera flags restored");

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int frame = 0; frame < 1000; ++frame)
            {
                var pair = driver.RenderStereoPair(req);
                Check(pair.BothEyesRendered && pair.RestoredCleanly, "steady-state eye pair");
            }
            Check(GC.GetAllocatedBytesForCurrentThread() == before, "zero managed allocations for direct target pairs");

            // Regression check: subsequent Transform position & Camera FOV updates MUST drive view/projection matrices!
            Check(client.TrySetTransformPosition((IntPtr)0x200, new Il2CppVec3(12f, -4f, 9f)) == Il2CppStatus.Ok, "move transform");
            Check(client.TryGetCameraWorldToCameraMatrix((IntPtr)0x100, out var updatedView) == Il2CppStatus.Ok &&
                  Math.Abs(updatedView.M[12] - (-12f)) < 1e-4f &&
                  Math.Abs(updatedView.M[13] - 4f) < 1e-4f &&
                  Math.Abs(updatedView.M[14] - (-9f)) < 1e-4f,
                "automatic camera continues following Transform updates after stereo pass");

            Check(client.TryGetCameraProjectionMatrix((IntPtr)0x100, out var projBeforeFov) == Il2CppStatus.Ok, "read auto proj before fov");
            Check(client.TrySetCameraFieldOfView((IntPtr)0x100, 110f) == Il2CppStatus.Ok, "change fov");
            Check(client.TryGetCameraProjectionMatrix((IntPtr)0x100, out var projAfterFov) == Il2CppStatus.Ok &&
                  !MatricesEqual(in projBeforeFov, in projAfterFov),
                "automatic camera continues following FOV updates after stereo pass");
        }

        // 1b. Explicit matrix preservation (RestoreCapturedMatrix per matrix) AND mixed mode (automatic view + explicit proj).
        {
            var explicitView = MakeDiagMatrix(0.9f, 1.0f, 0.9f, 1.0f);
            explicitView.M[12] = 4.25f;
            var explicitProj = MakeDiagMatrix(1.75f, 2.1f, -1.002f, 0f);
            explicitProj.M[8] = 0.04f; // asymmetric / TAA jittered projection
            var transport = new StubTransport
            {
                CurrentTargetTexture = (IntPtr)0xDEAD,
                ExplicitViewMatrix = true,
                ExplicitProjMatrix = true,
                CurrentView = explicitView,
                CurrentProj = explicitProj,
                RightRtCreated = true
            };
            using var client = new Il2CppIcallClient(transport);
            var driver = new Il2CppStereoEyeDriver(client);

            var req = Request(view: RestoreMode.RestoreCapturedMatrix, projection: RestoreMode.RestoreCapturedMatrix);

            var outcome = driver.RenderStereoPair(in req);
            Check(outcome.Status == Il2CppStatus.Ok && outcome.BothEyesRendered && outcome.RestoredCleanly,
                "explicit matrix preservation succeeded");
            Check(transport.ResetViewCount == 0 && transport.ResetProjCount == 0,
                "RestoreCapturedMatrix must not reset pre-existing explicit matrices to automatic");
            Check(MatricesEqual(in transport.CurrentView, in explicitView), "pre-existing explicit view matrix preserved");
            Check(MatricesEqual(in transport.CurrentProj, in explicitProj), "pre-existing explicit projection matrix preserved");
            Check(transport.CurrentTargetTexture == (IntPtr)0xDEAD, "targetTexture restored");

            // Mixed mode: automatic view + explicit TAA-jittered projection.
            transport.ExplicitViewMatrix = false;
            var mixedReq = Request(projection: RestoreMode.RestoreCapturedMatrix);
            var mixedOut = driver.RenderStereoPair(in mixedReq);
            Check(mixedOut.Status == Il2CppStatus.Ok && mixedOut.RestoredCleanly, "mixed mode succeeded");
            Check(!transport.ExplicitViewMatrix && transport.ExplicitProjMatrix &&
                  MatricesEqual(in transport.CurrentProj, in explicitProj),
                "mixed mode reset view to automatic while preserving explicit projection");
        }

        // 2. Pre-validation refusal: NaN in Right eye projection refuses BEFORE any camera mutation.
        {
            var transport = new StubTransport { CurrentTargetTexture = (IntPtr)0xBEEF };
            using var client = new Il2CppIcallClient(transport);
            var driver = new Il2CppStereoEyeDriver(client);

            var badProj = rightProj;
            badProj.M[3] = float.NaN;
            var req = new Il2CppStereoPassRequest(
                (IntPtr)0x100,
                new Il2CppEyeRenderRequest((IntPtr)0x301, in leftView, in leftProj),
                new Il2CppEyeRenderRequest((IntPtr)0x302, in rightView, in badProj),
                RestoreMode.ResetToAutomatic,
                RestoreMode.ResetToAutomatic);

            var outcome = driver.RenderStereoPair(in req);
            Check(outcome.Status == Il2CppStatus.InvalidValue && outcome.RestoredCleanly, "NaN matrix pre-validated");
            Check(transport.SetTargetCount == 0 && transport.RenderCount == 0, "zero mutations on pre-validation failure");
            Check(client.TrySetCameraProjectionMatrix((IntPtr)0x100, in badProj) == Il2CppStatus.InvalidValue, "direct NaN proj rejected");
        }

        // 3. Partial failure rollback: Right eye Render fails -> Left rendered, Right failed, camera STILL restored cleanly.
        {
            var transport = new StubTransport { CurrentTargetTexture = (IntPtr)0xCAFE, FailRenderOnCallNumber = 2, RightRtCreated = true };
            using var client = new Il2CppIcallClient(transport);
            var driver = new Il2CppStereoEyeDriver(client);

            var req = Request();

            var outcome = driver.RenderStereoPair(in req);
            Check(outcome.Status == Il2CppStatus.DestroyedObject && outcome.RestoredCleanly, "right eye failure still restored");
            Check(outcome.LeftEye.Rendered && !outcome.RightEye.Rendered && !outcome.BothEyesRendered, "partial render state accurate");
            Check(transport.CurrentTargetTexture == (IntPtr)0xCAFE, "targetTexture restored after right eye failure");
            Check(transport.ResetViewCount == 1 && transport.ResetProjCount == 1, "matrices reset after right eye failure");
        }

        // 4. Fallback exception rollback: managed fallback throws on Right eye -> finally still restores all camera state.
        {
            var transport = new StubTransport { CurrentTargetTexture = (IntPtr)0x1234, StripCameraRender = true, RightRtCreated = true };
            int fallbackCalls = 0;
            var fallbacks = new Il2CppManagedFallbacks
            {
                CameraRender = _ =>
                {
                    if (++fallbackCalls == 2) throw new InvalidOperationException("simulated right eye fallback throw");
                }
            };
            using var client = new Il2CppIcallClient(transport, fallbacks);
            var driver = new Il2CppStereoEyeDriver(client);

            var req = Request();

            bool threw = false;
            try { driver.RenderStereoPair(in req); }
            catch (InvalidOperationException ex) { threw = ex.Message.Contains("simulated right eye"); }
            Check(threw, "fallback exception propagated");
            Check(transport.CurrentTargetTexture == (IntPtr)0x1234, "targetTexture restored after fallback exception");
            Check(transport.ResetViewCount == 1 && transport.ResetProjCount == 1, "matrices reset after fallback exception");
        }

        // 4b. Mutate-then-throw fallback setter on Left eye: restoration intent recorded BEFORE setter ensures cleanup restores mutated property.
        {
            var originalProj = MakeDiagMatrix(1.6f, 1.6f, -1.005f, 0f);
            var transport = new StubTransport
            {
                CurrentTargetTexture = (IntPtr)0x4444,
                ExplicitProjMatrix = true,
                CurrentProj = originalProj,
                StripSetProjectionMatrix = true,
                RightRtCreated = true
            };
            int setProjFallbackCalls = 0;
            var fallbacks = new Il2CppManagedFallbacks
            {
                CameraSetProjectionMatrix = (_, m) =>
                {
                    setProjFallbackCalls++;
                    transport.ExplicitProjMatrix = true;
                    transport.CurrentProj = m; // mutates camera BEFORE throwing on left eye!
                    if (setProjFallbackCalls == 1)
                        throw new InvalidOperationException("mutate-then-throw left eye proj setter");
                }
            };
            using var client = new Il2CppIcallClient(transport, fallbacks);
            var driver = new Il2CppStereoEyeDriver(client);

            var req = Request(projection: RestoreMode.RestoreCapturedMatrix);

            bool threw = false;
            try { driver.RenderStereoPair(in req); }
            catch (InvalidOperationException ex) { threw = ex.Message.Contains("mutate-then-throw"); }
            Check(threw, "mutate-then-throw exception propagated");
            Check(setProjFallbackCalls == 2, "finally invoked CameraSetProjectionMatrix to restore mutated projection");
            Check(MatricesEqual(in transport.CurrentProj, in originalProj), "mutated projection matrix restored after left-eye throw");
            Check(transport.CurrentTargetTexture == (IntPtr)0x4444, "targetTexture restored after left-eye throw");
        }

        // 5. Restore error surfaced clearly (RestoredCleanly == false).
        {
            var transport = new StubTransport
            {
                CurrentTargetTexture = IntPtr.Zero,
                RightRtCreated = true,
                FailResetProjectionStatus = Il2CppStatus.DestroyedObject
            };
            using var client = new Il2CppIcallClient(transport);
            var driver = new Il2CppStereoEyeDriver(client);

            var req = Request();

            var outcome = driver.RenderStereoPair(in req);
            Check(!outcome.RestoredCleanly && outcome.RestoreStatus == Il2CppStatus.DestroyedObject &&
                  outcome.Status == Il2CppStatus.DestroyedObject, "restore failure surfaced");
        }

        Console.WriteLine("PASS managed Il2CppStereoEyeDriver transactional rendering & rollback checks");
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void RenderCallback();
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
        // The public diagnostics indices must survive catalog changes.
        Check((uint)Il2CppSymbolId.ComponentGetTransform == 1 && (uint)Il2CppSymbolId.CameraGetMain == 6 &&
              (uint)Il2CppSymbolId.TransformGetPosition == 27 && (uint)Il2CppSymbolId.RenderTextureCreate == 35 &&
              (uint)Il2CppSymbolId.TextureGetHeight == 40, "stable engine call IDs");
        IntPtr bridge = NativeLibrary.Load(bridgePath);
        try
        {
            for (uint i = 1; i < (uint)Il2CppSymbolId.Count; i++)
                NativeLibrary.GetExport(bridge, "UgevrIl2Cpp" + (Il2CppSymbolId)i);
        }
        finally { NativeLibrary.Free(bridge); }

        IntPtr fakeMod = NativeLibrary.Load(fakePath);
        try
        {
            var configure = Marshal.GetDelegateForFunctionPointer<ConfigureFakeFn>(
                NativeLibrary.GetExport(fakeMod, "FakeGameAssemblyConfigure"));
            var getRt = Marshal.GetDelegateForFunctionPointer<GetPtrFn>(
                NativeLibrary.GetExport(fakeMod, "FakeGameAssemblyGetRenderTexture"));
            var getRightRt = Marshal.GetDelegateForFunctionPointer<GetPtrFn>(
                NativeLibrary.GetExport(fakeMod, "FakeGameAssemblyGetRightRenderTexture"));
            var getCamTarget = Marshal.GetDelegateForFunctionPointer<GetPtrFn>(
                NativeLibrary.GetExport(fakeMod, "FakeGameAssemblyGetCameraTargetTexture"));
            var getRenderCount = Marshal.GetDelegateForFunctionPointer<GetIntFn>(
                NativeLibrary.GetExport(fakeMod, "FakeGameAssemblyGetRenderCount"));

            configure("2020.3.48f1", 0);
            using var transport = new NativeIl2CppIcallTransport(bridgePath);
            using var client = new Il2CppIcallClient(transport);
            Check(client.BindModule(fakeMod) == Il2CppStatus.Ok, "native BindModule");
            using (var duplicate = new NativeIl2CppIcallTransport(bridgePath))
            {
                Check(duplicate.BindModule(fakeMod, null) == Il2CppStatus.AlreadyBound, "second reference cannot acquire the session");
                Check(duplicate.CameraGetMain(out var stolen) == Il2CppStatus.NotBound && stolen == IntPtr.Zero,
                    "a rejected client cannot borrow the owner's camera");
            }
            Check(client.TryGetMainCamera(out var stillOwned) == Il2CppStatus.Ok && stillOwned != IntPtr.Zero,
                "disposing a rejected binding must not drain the native owner");
            using (var observer = new NativeIl2CppIcallTransport(bridgePath))
            {
                Check(observer.Drain() == Il2CppStatus.Ok && observer.BindModule(fakeMod, null) == Il2CppStatus.Drained,
                    "drain closes just the unbound client");
            }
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

            // End-to-end live P/Invoke stereo pair render + state restoration via Il2CppStereoEyeDriver.
            Check(client.TrySetCameraTargetTexture(cam, (IntPtr)0xABCD) == Il2CppStatus.Ok, "seed original targetTexture");
            var customProj = MakeDiagMatrix(1.85f, 2.05f, -1.004f, 0f);
            var customView = MakeDiagMatrix(0.95f, 1.0f, 0.95f, 1.0f);
            Check(client.TrySetCameraProjectionMatrix(cam, in customProj) == Il2CppStatus.Ok, "seed explicit proj");
            Check(client.TrySetCameraWorldToCameraMatrix(cam, in customView) == Il2CppStatus.Ok, "seed explicit view");

            var stereoDriver = new Il2CppStereoEyeDriver(client);
            var lView = MakeDiagMatrix(1f, 1f, 1f, 1f);
            var rView = MakeDiagMatrix(1f, 1f, 1f, 1f);
            var lProj = MakeDiagMatrix(1.25f, 1.35f, -1.01f, 0f);
            var rProj = MakeDiagMatrix(1.30f, 1.35f, -1.01f, 0f);

            // Explicit RestoreCapturedMatrix preserves pre-existing explicit matrices in native FakeGameAssembly.
            var preserveReq = new Il2CppStereoPassRequest(
                IntPtr.Zero,
                new Il2CppEyeRenderRequest(getRt(), in lView, in lProj),
                new Il2CppEyeRenderRequest(getRightRt(), in rView, in rProj),
                Il2CppCameraMatrixRestoreMode.RestoreCapturedMatrix,
                Il2CppCameraMatrixRestoreMode.RestoreCapturedMatrix);
            var stereoOutcome = stereoDriver.RenderStereoPair(in preserveReq);
            Check(stereoOutcome.Status == Il2CppStatus.Ok && stereoOutcome.BothEyesRendered && stereoOutcome.RestoredCleanly,
                "live native stereo pair succeeded & restored");
            Check(stereoOutcome.LeftEye.NativeTexturePtr == (IntPtr)0x12345678 && !stereoOutcome.LeftEye.CreatedRenderTexture,
                "live native left eye RT");
            Check(stereoOutcome.RightEye.NativeTexturePtr == new IntPtr(0x87654321L) && stereoOutcome.RightEye.CreatedRenderTexture,
                "live native right eye RT auto-created");
            Check(getRenderCount() == 3, "live native render count == 3");
            Check(getCamTarget() == (IntPtr)0xABCD, "live native targetTexture restored");
            Check(client.TryGetCameraProjectionMatrix(cam, out var postPreserveProj) == Il2CppStatus.Ok &&
                  MatricesEqual(in postPreserveProj, in customProj), "live native explicit projection preserved");
            Check(client.TryGetCameraWorldToCameraMatrix(cam, out var postPreserveView) == Il2CppStatus.Ok &&
                  MatricesEqual(in postPreserveView, in customView), "live native explicit view preserved");

            // Explicit ResetToAutomatic resets matrices back to automatic/identity in native FakeGameAssembly.
            var resetReq = new Il2CppStereoPassRequest(
                cam,
                new Il2CppEyeRenderRequest(getRt(), in lView, in lProj),
                new Il2CppEyeRenderRequest(getRightRt(), in rView, in rProj),
                Il2CppCameraMatrixRestoreMode.ResetToAutomatic,
                Il2CppCameraMatrixRestoreMode.ResetToAutomatic);
            var resetOutcome = stereoDriver.RenderStereoPair(in resetReq);
            Check(resetOutcome.Status == Il2CppStatus.Ok && resetOutcome.BothEyesRendered && resetOutcome.RestoredCleanly,
                "live native ResetToAutomatic stereo pair succeeded");
            Check(getRenderCount() == 5, "live native render count == 5");
            Check(client.TryGetCameraProjectionMatrix(cam, out var postProj) == Il2CppStatus.Ok && IsIdentity(in postProj),
                "live native projectionMatrix reset to identity");
            Check(client.TryGetCameraWorldToCameraMatrix(cam, out var postView) == Il2CppStatus.Ok && IsIdentity(in postView),
                "live native worldToCameraMatrix reset to identity");

            Check(transport.Drain() == Il2CppStatus.Ok && transport.Drain() == Il2CppStatus.Ok &&
                transport.CameraGetMain(out _) == Il2CppStatus.Drained && transport.BindModule(fakeMod, null) == Il2CppStatus.Drained &&
                transport.ReadDiagnostics(out var final) == Il2CppStatus.Ok && final.Drained == 1 && final.Bound == 0,
                "the owner drains once, keeps final diagnostics and cannot rebind");
            client.Dispose();
            Check(client.TryReadDiagnostics(out _) == Il2CppStatus.Drained, "post-dispose client diag drained");
            Check(transport.ReadDiagnostics(out _) == Il2CppStatus.Drained, "post-dispose transport diag drained");
            Check(transport.CameraGetMain(out _) == Il2CppStatus.Drained, "post-dispose transport call drained");

            using (var retry = new NativeIl2CppIcallTransport(bridgePath))
            {
                Check(retry.BindModule(fakeMod, null) == Il2CppStatus.Ok, "fresh owner after unload");
                bool refused = false;
                var worker = new Thread(() =>
                {
                    try { retry.Dispose(); }
                    catch (InvalidOperationException) { refused = true; }
                });
                worker.Start();
                worker.Join();
                Check(refused && retry.CameraGetMain(out _) == Il2CppStatus.Drained && retry.Drain() == Il2CppStatus.Ok,
                    "wrong-thread disposal stops admission and leaves drain to the owner");
            }

            using (var callbackTransport = new NativeIl2CppIcallTransport(bridgePath))
            using (var owner = new Il2CppIcallClient(callbackTransport))
            {
                Check(owner.BindModule(fakeMod) == Il2CppStatus.Ok, "callback owner bound");
                Check(owner.TryGetMainCamera(out var camera) == Il2CppStatus.Ok, "callback camera");
                int refused = 0;
                RenderCallback callback = () =>
                {
                    try { owner.Dispose(); } catch (InvalidOperationException) { refused++; }
                    try { callbackTransport.Dispose(); } catch (InvalidOperationException) { refused++; }
                };
                unsafe
                {
                    var setCallback = (delegate* unmanaged[Cdecl]<IntPtr, void>)
                        NativeLibrary.GetExport(fakeMod, "FakeGameAssemblySetRenderCallback");
                    setCallback(Marshal.GetFunctionPointerForDelegate(callback));
                    try
                    {
                        Check(owner.TryRenderCamera(camera) == Il2CppStatus.Ok && refused == 2,
                            "neither client nor transport can dispose from a render callback");
                    }
                    finally { setCallback(IntPtr.Zero); GC.KeepAlive(callback); }
                }
                owner.Dispose();
                Check(callbackTransport.ReadDiagnostics(out _) == Il2CppStatus.Drained, "owner can retry after render");
            }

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
        CheckStereoEyeDriverBehavior();
        CheckLiveNativeInteropIfAvailable();
        Console.WriteLine("ALL Il2CppIcall managed contract tests PASSED");
    }
}
