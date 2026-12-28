using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;

static class SrpShadowMapHandoffChecks
{
    sealed class MockShadowTexture
    {
        public readonly string Label;
        public int Width;
        public int Height;
        public int Version;
        public bool Released;

        public MockShadowTexture(string label, int width, int height, int version = 0)
        {
            Label = label;
            Width = width;
            Height = height;
            Version = version;
        }
    }

    sealed class MockShadowGlobalBridge : ISrpShadowGlobalBridge
    {
        readonly Dictionary<string, int> nameToId = new Dictionary<string, int>();
        readonly Dictionary<int, object> textures = new Dictionary<int, object>();
        readonly Dictionary<int, ShadowMatrix4x4[]> matrixArrays = new Dictionary<int, ShadowMatrix4x4[]>();
        readonly Dictionary<int, int> matrixCounts = new Dictionary<int, int>();
        readonly Dictionary<int, ShadowVector4> vectors = new Dictionary<int, ShadowVector4>();
        int nextId = 1;

        public bool IsValid { get; set; } = true;
        public bool FailCopy { get; set; }
        public bool FailReadMatrixArray { get; set; }
        public int ThrowOnSetVectorId { get; set; } = -1;
        public bool MutateBeforeThrowOnSetVector { get; set; }
        public int CopyCount { get; private set; }
        public int ReleaseTextureCount { get; private set; }
        public List<string> WriteLog { get; set; }

        public int PropertyToId(string propertyName)
        {
            int id;
            if (!nameToId.TryGetValue(propertyName, out id))
            {
                id = nextId++;
                nameToId[propertyName] = id;
            }
            return id;
        }

        public object GetGlobalTexture(int propertyId)
        {
            object tex;
            return textures.TryGetValue(propertyId, out tex) ? tex : null;
        }

        public void SetGlobalTexture(int propertyId, object texture)
        {
            textures[propertyId] = texture;
            if (WriteLog != null)
            {
                var mt = texture as MockShadowTexture;
                WriteLog.Add("tex:" + propertyId + "=" + (mt != null ? mt.Label + "@v" + mt.Version : "null"));
            }
        }

        public bool CopyShadowTexture(object sourceTexture, ref object capturedTarget)
        {
            if (FailCopy) return false;
            var src = sourceTexture as MockShadowTexture;
            if (src == null) return false;

            var dst = capturedTarget as MockShadowTexture;
            if (dst == null || dst.Width != src.Width || dst.Height != src.Height)
            {
                if (dst != null) dst.Released = true;
                dst = new MockShadowTexture("captured_" + src.Label, src.Width, src.Height, src.Version);
                capturedTarget = dst;
            }
            else
            {
                dst.Version = src.Version;
            }
            ++CopyCount;
            return true;
        }

        public void ReleaseShadowTexture(ref object capturedTarget)
        {
            var dst = capturedTarget as MockShadowTexture;
            if (dst != null)
            {
                dst.Released = true;
                ++ReleaseTextureCount;
            }
            capturedTarget = null;
        }

        public bool TryReadGlobalMatrixArray(int propertyId, ShadowMatrix4x4[] destination, out int count)
        {
            if (FailReadMatrixArray)
            {
                count = 0;
                return false;
            }
            ShadowMatrix4x4[] src;
            int srcCount;
            if (!matrixArrays.TryGetValue(propertyId, out src) || !matrixCounts.TryGetValue(propertyId, out srcCount))
            {
                count = 0;
                return false;
            }
            int n = srcCount < destination.Length ? srcCount : destination.Length;
            for (int i = 0; i < n; ++i)
                destination[i] = src[i];
            count = n;
            return true;
        }

        public void SetGlobalMatrixArray(int propertyId, ShadowMatrix4x4[] matrices, int count)
        {
            ShadowMatrix4x4[] buf;
            if (!matrixArrays.TryGetValue(propertyId, out buf) || buf.Length < count)
            {
                buf = new ShadowMatrix4x4[UnitySrpShadowMapHandoff.MaxShadowMatrices];
                matrixArrays[propertyId] = buf;
            }
            for (int i = 0; i < count; ++i)
                buf[i] = matrices[i];
            matrixCounts[propertyId] = count;
            if (WriteLog != null)
                WriteLog.Add("mat:" + propertyId + "=" + count + ":" + matrices[0].M00);
        }

        public ShadowVector4 GetGlobalVector(int propertyId)
        {
            ShadowVector4 v;
            return vectors.TryGetValue(propertyId, out v) ? v : default(ShadowVector4);
        }

        public void SetGlobalVector(int propertyId, ShadowVector4 value)
        {
            if (propertyId == ThrowOnSetVectorId)
            {
                if (MutateBeforeThrowOnSetVector)
                {
                    vectors[propertyId] = value;
                    ThrowOnSetVectorId = -1; // Allow rollback restore call to succeed
                }
                throw new InvalidOperationException("Simulated SetGlobalVector fault on " + propertyId);
            }
            vectors[propertyId] = value;
            if (WriteLog != null)
                WriteLog.Add("vec:" + propertyId + "=" + value.X);
        }
    }

    sealed class MockUrpCameraData
    {
        public bool renderShadows = true;
    }

    // Generation-only shadow-pass skip hook: skips Right-eye shadow map generation while
    // keeping Right-eye shadow sampling enabled (unlike URP renderShadows = false).
    sealed class MockGenerationOnlyShadowPassSuppressor : ISrpShadowPassSuppressor
    {
        public bool IsReady { get; set; } = true;
        public bool IsSuppressed { get; private set; }
        public bool ShadowSamplingEnabled { get; private set; } = true;
        public int SuppressCount { get; private set; }
        public int RestoreCount { get; private set; }

        public bool SuppressRightEyeShadows(Camera rightEyeCamera)
        {
            if (!IsReady || rightEyeCamera == null) return false;
            IsSuppressed = true;
            ++SuppressCount;
            return true;
        }

        public void RestoreRightEyeShadows()
        {
            if (IsSuppressed)
            {
                IsSuppressed = false;
                ++RestoreCount;
            }
        }
    }

    sealed class MockUniversalRenderPipelineAsset { }
    sealed class MockHDRenderPipelineAsset { }

    struct MockUnityVec4
    {
        public float x, y, z, w;
        public MockUnityVec4(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }
    }

#pragma warning disable 0649
    struct MockUnityMat4
    {
        public float m00, m01, m02, m03;
        public float m10, m11, m12, m13;
        public float m20, m21, m22, m23;
        public float m30, m31, m32, m33;
    }
#pragma warning restore 0649

    class MockUnityTexture
    {
        int w;
        int h;
        public int WidthReads;
        public int HeightReads;
        public int width { get { ++WidthReads; return w; } set { w = value; } }
        public int height { get { ++HeightReads; return h; } set { h = value; } }
        public int Stamp;
    }

    sealed class MockUnityRenderTexture : MockUnityTexture
    {
        public bool Created { get; private set; }
        public bool Released { get; private set; }
        public static int TotalReleased;

        public MockUnityRenderTexture(int w, int h, int depth)
        {
            width = w;
            height = h;
        }

        public bool Create() { Created = true; return true; }
        public void Release() { Released = true; ++TotalReleased; }
    }

    static class MockUnityShader
    {
        static readonly Dictionary<string, int> ids = new Dictionary<string, int>();
        static readonly Dictionary<int, MockUnityTexture> textures = new Dictionary<int, MockUnityTexture>();
        static readonly Dictionary<int, List<MockUnityMat4>> matrices = new Dictionary<int, List<MockUnityMat4>>();
        static readonly Dictionary<int, MockUnityVec4> vectors = new Dictionary<int, MockUnityVec4>();
        static int nextId = 100;

        public static void Reset()
        {
            ids.Clear();
            textures.Clear();
            matrices.Clear();
            vectors.Clear();
            nextId = 100;
            MockUnityRenderTexture.TotalReleased = 0;
        }

        public static int PropertyToID(string name)
        {
            int id;
            if (!ids.TryGetValue(name, out id))
            {
                id = nextId++;
                ids[name] = id;
            }
            return id;
        }

        public static MockUnityTexture GetGlobalTexture(int id)
        {
            MockUnityTexture t;
            return textures.TryGetValue(id, out t) ? t : null;
        }

        public static void SetGlobalTexture(int id, MockUnityTexture tex)
        {
            textures[id] = tex;
        }

        public static void GetGlobalMatrixArray(int id, List<MockUnityMat4> dst)
        {
            dst.Clear();
            List<MockUnityMat4> src;
            if (matrices.TryGetValue(id, out src))
            {
                for (int i = 0; i < src.Count; ++i)
                    dst.Add(src[i]);
            }
        }

        public static void SetGlobalMatrixArray(int id, List<MockUnityMat4> src)
        {
            List<MockUnityMat4> dst;
            if (!matrices.TryGetValue(id, out dst))
            {
                dst = new List<MockUnityMat4>(5);
                matrices[id] = dst;
            }
            dst.Clear();
            for (int i = 0; i < src.Count; ++i)
                dst.Add(src[i]);
        }

        public static MockUnityVec4 GetGlobalVector(int id)
        {
            MockUnityVec4 v;
            return vectors.TryGetValue(id, out v) ? v : default(MockUnityVec4);
        }

        public static void SetGlobalVector(int id, MockUnityVec4 v)
        {
            vectors[id] = v;
        }
    }

    static class MockUnityGraphics
    {
        public static void CopyTexture(MockUnityTexture src, MockUnityTexture dst)
        {
            dst.Stamp = src.Stamp;
        }
    }

    public static void Run(Action<bool, string> check)
    {
        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockUniversalRenderPipelineAsset();

            var bridge = new MockShadowGlobalBridge();
            int texId = bridge.PropertyToId("_MainLightShadowmapTexture");
            int matId = bridge.PropertyToId("_MainLightWorldToShadow");
            int paramsId = bridge.PropertyToId("_MainLightShadowParams");
            int sizeId = bridge.PropertyToId("_MainLightShadowmapSize");
            int split0Id = bridge.PropertyToId("_CascadeShadowSplitSpheres0");

            var leftShadowTex = new MockShadowTexture("urp_main_shadow", 2048, 2048, 42);
            var priorShadowTex = new MockShadowTexture("urp_default_shadow", 1024, 1024, 1);
            var leftMats = new ShadowMatrix4x4[5];
            leftMats[0] = new ShadowMatrix4x4(1, 0, 0, 10, 0, 1, 0, 20, 0, 0, 1, 30, 0, 0, 0, 1);
            leftMats[1] = new ShadowMatrix4x4(2, 0, 0, 11, 0, 2, 0, 21, 0, 0, 2, 31, 0, 0, 0, 1);
            leftMats[2] = new ShadowMatrix4x4(3, 0, 0, 12, 0, 3, 0, 22, 0, 0, 3, 32, 0, 0, 0, 1);
            leftMats[3] = new ShadowMatrix4x4(4, 0, 0, 13, 0, 4, 0, 23, 0, 0, 4, 33, 0, 0, 0, 1);

            var priorMats = new ShadowMatrix4x4[5];
            priorMats[0] = new ShadowMatrix4x4(99, 0, 0, 0, 0, 99, 0, 0, 0, 0, 99, 0, 0, 0, 0, 1);

            // 1. Capture -> Right-eye bind -> Release restores exact prior globals
            using (var handoff = new UnitySrpShadowMapHandoff(bridge, SrpShadowPropertyProfile.Urp))
            {
                check(handoff.IsReady && !handoff.HasCapturedShadowMaps,
                    "UnitySrpShadowMapHandoff starts ready with no captured shadow maps");

                // Missing texture -> fail-closed
                check(!handoff.CaptureLeftEyeShadows(4) && !handoff.HasCapturedShadowMaps,
                    "CaptureLeftEyeShadows fails closed when global shadow texture is null");

                // Seed Left-eye rendered shadow state
                bridge.SetGlobalTexture(texId, leftShadowTex);
                bridge.SetGlobalMatrixArray(matId, leftMats, 4);
                bridge.SetGlobalVector(paramsId, new ShadowVector4(1.0f, 0.5f, 0.25f, 0.1f));
                bridge.SetGlobalVector(sizeId, new ShadowVector4(1f / 2048f, 1f / 2048f, 2048f, 2048f));
                bridge.SetGlobalVector(split0Id, new ShadowVector4(0f, 1.6f, 0f, 25f));

                check(handoff.CaptureLeftEyeShadows(4) && handoff.HasCapturedShadowMaps && handoff.CapturedCascadeCount == 4,
                    "CaptureLeftEyeShadows captures URP shadow texture, matrices, and cascade vectors");

                // Mutate globals between eyes (simulating Unity clearing/changing state before Right eye)
                bridge.SetGlobalTexture(texId, priorShadowTex);
                bridge.SetGlobalMatrixArray(matId, priorMats, 1);
                bridge.SetGlobalVector(paramsId, new ShadowVector4(0f, 0f, 0f, 0f));

                check(handoff.BindCapturedShadowsForRightEye() && handoff.HasBoundRightEye,
                    "BindCapturedShadowsForRightEye succeeds");
                var boundTex = bridge.GetGlobalTexture(texId) as MockShadowTexture;
                check(boundTex != null && boundTex.Label == "captured_urp_main_shadow" && boundTex.Version == 42,
                    "Right eye sees captured Left-eye shadow map texture");
                var readMats = new ShadowMatrix4x4[5];
                int readCount;
                check(bridge.TryReadGlobalMatrixArray(matId, readMats, out readCount) &&
                      readCount == 4 && readMats[0].Equals(leftMats[0]) && readMats[3].Equals(leftMats[3]),
                    "Right eye sees captured Left-eye cascade matrices");
                check(bridge.GetGlobalVector(paramsId).Equals(new ShadowVector4(1.0f, 0.5f, 0.25f, 0.1f)),
                    "Right eye sees captured Left-eye shadow params");

                // Release restores exact prior globals and clears HasCapturedShadowMaps
                handoff.ReleaseCapturedShadows();
                check(!handoff.HasBoundRightEye && !handoff.HasCapturedShadowMaps,
                    "ReleaseCapturedShadows clears bound & captured state");
                check(ReferenceEquals(bridge.GetGlobalTexture(texId), priorShadowTex),
                    "ReleaseCapturedShadows restores exact prior shadow texture");
                check(bridge.TryReadGlobalMatrixArray(matId, readMats, out readCount) &&
                      readCount == 1 && readMats[0].Equals(priorMats[0]),
                    "ReleaseCapturedShadows restores exact prior shadow matrices");
                check(bridge.GetGlobalVector(paramsId).Equals(new ShadowVector4(0f, 0f, 0f, 0f)),
                    "ReleaseCapturedShadows restores exact prior shadow params");
            }
            check(bridge.ReleaseTextureCount == 1,
                "Dispose releases the owned GPU shadow texture cleanly");

            // 2. Partial bind fault rolls back ALL already-written globals in exact reverse order
            var faultBridge = new MockShadowGlobalBridge();
            int fTexId = faultBridge.PropertyToId("_MainLightShadowmapTexture");
            int fMatId = faultBridge.PropertyToId("_MainLightWorldToShadow");
            int fParamsId = faultBridge.PropertyToId("_MainLightShadowParams");
            int fSizeId = faultBridge.PropertyToId("_MainLightShadowmapSize");

            using (var handoff = new UnitySrpShadowMapHandoff(faultBridge, SrpShadowPropertyProfile.Urp))
            {
                faultBridge.SetGlobalTexture(fTexId, leftShadowTex);
                faultBridge.SetGlobalMatrixArray(fMatId, leftMats, 4);
                faultBridge.SetGlobalVector(fParamsId, new ShadowVector4(7f, 0f, 0f, 0f));
                faultBridge.SetGlobalVector(fSizeId, new ShadowVector4(8f, 0f, 0f, 0f));
                check(handoff.CaptureLeftEyeShadows(4), "Fault test: capture succeeded");

                faultBridge.SetGlobalTexture(fTexId, priorShadowTex);
                faultBridge.SetGlobalMatrixArray(fMatId, priorMats, 1);
                faultBridge.SetGlobalVector(fParamsId, new ShadowVector4(1f, 0f, 0f, 0f));
                faultBridge.SetGlobalVector(fSizeId, new ShadowVector4(2f, 0f, 0f, 0f));

                // Fault when writing _MainLightShadowmapSize: mutate global first, THEN throw!
                // Rollback must restore _MainLightShadowmapSize itself as well as all earlier properties.
                faultBridge.ThrowOnSetVectorId = fSizeId;
                faultBridge.MutateBeforeThrowOnSetVector = true;
                var log = new List<string>();
                faultBridge.WriteLog = log;

                check(!handoff.BindCapturedShadowsForRightEye(),
                    "Mid-bind mutate-then-throw SetGlobalVector fault returns false");
                check(!handoff.HasBoundRightEye && handoff.FaultCount == 1,
                    "Mid-bind fault increments FaultCount and leaves HasBoundRightEye false");
                check(faultBridge.GetGlobalVector(fSizeId).Equals(new ShadowVector4(2f, 0f, 0f, 0f)),
                    "Mutate-then-throw rollback restored the throwing vector property itself to prior value");
                check(ReferenceEquals(faultBridge.GetGlobalTexture(fTexId), priorShadowTex),
                    "Mid-bind fault rolled back shadow texture to prior value");
                var rolledMats = new ShadowMatrix4x4[5];
                int rolledCount;
                check(faultBridge.TryReadGlobalMatrixArray(fMatId, rolledMats, out rolledCount) &&
                      rolledCount == 1 && rolledMats[0].Equals(priorMats[0]),
                    "Mid-bind fault rolled back shadow matrices to prior value");
                check(faultBridge.GetGlobalVector(fParamsId).Equals(new ShadowVector4(1f, 0f, 0f, 0f)),
                    "Mid-bind fault rolled back _MainLightShadowParams to prior value");

                // 2b. Unreadable prior matrix array -> refuse bind without mutating any globals
                faultBridge.FailReadMatrixArray = true;
                check(!handoff.BindCapturedShadowsForRightEye(),
                    "BindCapturedShadowsForRightEye refuses bind when prior matrix array cannot be read");
                check(!handoff.HasBoundRightEye,
                    "Refused bind leaves HasBoundRightEye false");
                check(ReferenceEquals(faultBridge.GetGlobalTexture(fTexId), priorShadowTex) &&
                      faultBridge.GetGlobalVector(fParamsId).Equals(new ShadowVector4(1f, 0f, 0f, 0f)),
                    "Refused bind leaves all existing globals untouched");
                faultBridge.FailReadMatrixArray = false;
            }

            // 3. End-to-end integration with SrpCoordinatorRuntimeHost + UnityShadowCascadeSink + 0 B hot path!
            var intBridge = new MockShadowGlobalBridge();
            int iTexId = intBridge.PropertyToId("_MainLightShadowmapTexture");
            int iMatId = intBridge.PropertyToId("_MainLightWorldToShadow");
            int iParamsId = intBridge.PropertyToId("_MainLightShadowParams");
            intBridge.SetGlobalTexture(iTexId, leftShadowTex);
            intBridge.SetGlobalMatrixArray(iMatId, leftMats, 4);
            intBridge.SetGlobalVector(iParamsId, new ShadowVector4(1f, 1f, 1f, 1f));

            var urpCamData = new MockUrpCameraData { renderShadows = true };
            var cam = new Camera { enabled = true, cullingMask = -1, nearClipPlane = 0.05f, farClipPlane = 250f };
            var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
            var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.05, 0.88, -0.95, 0.98, 0.05, 250.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.88, 1.05, -0.95, 0.98, 0.05, 250.0);

            var targets = new SrpBindingTargets
            {
                GraphicsSettingsType = typeof(UnityEngine.Rendering.GraphicsSettings),
                CameraType = typeof(Camera)
            };
            var cfg = new SrpCoordinatorConfig(true, false, false, true);

            using (var handoff = new UnitySrpShadowMapHandoff(intBridge, SrpShadowPropertyProfile.Urp))
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(cfg, targets))
            {
                var shadowSink = new UnityShadowCascadeSink(typeof(MockUrpCameraData), "renderShadows");
                shadowSink.Bind(urpCamData, handoff);

                const ulong lightHash = 0xCAFEBABE12345678UL;

                // Pair 1: Left eye captures -> Right eye reuses & suppresses renderShadows -> Right eye dispose restores & releases
                using (var pair = host.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var left = host.BeginEye(0, cam, 1, 80f, 4, lightHash, true, false, shadowSink))
                    {
                        check(left.Active && urpCamData.renderShadows,
                            "Left eye renders shadows normally");
                        left.CommitLeftEyeIfAuthorized();
                        check(handoff.HasCapturedShadowMaps,
                            "Left eye commits shadow capture via UnitySrpShadowMapHandoff");
                    }

                    using (var right = host.BeginEye(1, cam, 1, 80f, 4, lightHash, true, false, shadowSink))
                    {
                        check(right.Active && !urpCamData.renderShadows && handoff.HasBoundRightEye,
                            "Right eye suppresses redundant shadow pass and binds captured shadow map");
                    }

                    check(urpCamData.renderShadows && !handoff.HasBoundRightEye && !handoff.HasCapturedShadowMaps,
                        "Right eye dispose restores renderShadows=true and releases captured shadow bindings");
                }

                SrpCoordinatorDiagnostics diag;
                check(host.TryReadDiagnostics(out diag) && diag.ShadowPassesSaved == 1 && diag.ShadowFallbacks == 0,
                    "Diagnostics records ShadowPassesSaved == 1 and ShadowFallbacks == 0 after real capture+handoff");

                // Warm 1,000 stereo pairs -> strictly 0 B managed allocations!
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 2; i < 1002; ++i)
                {
                    using (var pair = host.BeginPair(i, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var left = host.BeginEye(0, cam, i, 80f, 4, lightHash, true, false, shadowSink))
                        {
                            left.CommitLeftEyeIfAuthorized();
                        }
                        using (var right = host.BeginEye(1, cam, i, 80f, 4, lightHash, true, false, shadowSink))
                        {
                            if (urpCamData.renderShadows)
                                throw new InvalidOperationException("Right eye shadow pass was not suppressed");
                        }
                    }
                }
                long after = GC.GetAllocatedBytesForCurrentThread();
                check(after == before,
                    "Expected 0 B allocated across 1,000 URP shadow-handoff stereo pairs, got " + (after - before));
                check(handoff.CaptureCount == 1001 && handoff.BindCount == 1001 && handoff.ReleaseCount == 1001,
                    "Exact 1:1:1 capture/bind/release lifecycle across 1,001 stereo pairs");
                check(host.TryReadDiagnostics(out diag) &&
                      diag.ShadowHandoffsCaptured == 1001 &&
                      diag.ShadowHandoffsApplied == 1001 &&
                      !diag.HasActiveShadowHandoff,
                    "Sink-wired host diagnostics tracked all 1,001 captured and applied shadow handoffs");
            }

            // 4. Opt-in disabled path (UGEVR_SRP_SHADOW_REUSE unset / EnableShadowReuse == false):
            //    host ignores shadow handoff completely with zero cost and 0 B allocated.
            var disabledCfg = SrpCoordinatorConfig.Resolve(true, false, false, false, _ => null);
            check(!disabledCfg.EnableShadowReuse && !disabledCfg.StereoShadowReuse,
                "Shadow reuse defaults to false when UGEVR_SRP_SHADOW_REUSE is unset");
            using (var disabledHandoff = new UnitySrpShadowMapHandoff(intBridge, SrpShadowPropertyProfile.Urp))
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                disabledCfg, targets, null, null, null, null, null, 120, null, null, disabledHandoff))
            {
                check(host.ShadowMapHandoff == null && !host.HasActiveShadowHandoff,
                    "Host ignores UnitySrpShadowMapHandoff when EnableShadowReuse is false");
                using (var pair = host.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, cam, 1, 80f, 4, 0xABCD1234UL, true, false))
                    {
                        l.CommitLeftEyeIfAuthorized();
                    }
                    using (var r = host.BeginEye(1, cam, 1, 80f, 4, 0xABCD1234UL, true, false))
                    {
                        check(!host.HasActiveShadowHandoff, "Disabled shadow reuse never activates handoff");
                    }
                }
                SrpCoordinatorDiagnostics disabledDiag;
                check(host.TryReadDiagnostics(out disabledDiag) &&
                      disabledDiag.ShadowHandoffsCaptured == 0 &&
                      disabledDiag.ShadowHandoffsApplied == 0 &&
                      !disabledDiag.HasActiveShadowHandoff &&
                      disabledHandoff.CaptureCount == 0 &&
                      disabledHandoff.BindCount == 0,
                    "Disabled path never captures or binds shadow handoff");

                long beforeDis = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 2; i < 1002; ++i)
                {
                    using (var p = host.BeginPair(i, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, cam, i, 80f, 4, 0xABCD1234UL, true, false))
                            l.CommitLeftEyeIfAuthorized();
                        using (var r = host.BeginEye(1, cam, i, 80f, 4, 0xABCD1234UL, true, false)) { }
                    }
                }
                long afterDis = GC.GetAllocatedBytesForCurrentThread();
                check(afterDis == beforeDis,
                    "Expected 0 B allocated on disabled shadow-reuse path across 1,000 pairs, got " + (afterDis - beforeDis));
            }

            // 5. Opt-in direct host-wired UnitySrpShadowMapHandoff (UGEVR_SRP_SHADOW_REUSE=1, shadowSink == null):
            //    captures Left eye, rebinds Right eye globals, reports diagnostics, restores on EndEye, 0 B hot path.
            var optInCfg = SrpCoordinatorConfig.Resolve(
                true, false, false, false,
                name => name == SrpCoordinatorConfig.EnvStereoShadowReuse ? "1" : null);
            check(optInCfg.EnableShadowReuse && optInCfg.StereoShadowReuse,
                "UGEVR_SRP_SHADOW_REUSE=1 enables EnableShadowReuse");

            var directBridge = new MockShadowGlobalBridge();
            int dTexId = directBridge.PropertyToId("_MainLightShadowmapTexture");
            int dMatId = directBridge.PropertyToId("_MainLightWorldToShadow");
            int dParamsId = directBridge.PropertyToId("_MainLightShadowParams");
            directBridge.SetGlobalTexture(dTexId, leftShadowTex);
            directBridge.SetGlobalMatrixArray(dMatId, leftMats, 4);
            directBridge.SetGlobalVector(dParamsId, new ShadowVector4(3f, 2f, 1f, 0f));

            var directSuppressor = new MockGenerationOnlyShadowPassSuppressor();
            check(directSuppressor.IsReady && directSuppressor.ShadowSamplingEnabled,
                "MockGenerationOnlyShadowPassSuppressor starts ready with shadow sampling enabled");

            using (var directHandoff = new UnitySrpShadowMapHandoff(directBridge, SrpShadowPropertyProfile.Urp))
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                optInCfg, targets, null, null, null, null, null, 120, null, null, directHandoff, directSuppressor))
            {
                const ulong directLightHash = 0xDEADBEEF00001234UL;
                check(ReferenceEquals(host.ShadowMapHandoff, directHandoff),
                    "Host stores opt-in UnitySrpShadowMapHandoff when EnableShadowReuse is true");

                using (var pair = host.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, cam, 1, 80f, 4, directLightHash, true, false))
                    {
                        check(l.Active && !host.HasActiveShadowHandoff,
                            "Left eye does not report HasActiveShadowHandoff before Right-eye bind");
                        l.CommitLeftEyeIfAuthorized();
                        check(directHandoff.HasCapturedShadowMaps,
                            "Direct host-wired handoff captured Left-eye shadow map on CommitLeftEyeIfAuthorized");
                    }

                    // Mutate globals between eyes to verify Right-eye bind & restore
                    directBridge.SetGlobalTexture(dTexId, priorShadowTex);
                    directBridge.SetGlobalMatrixArray(dMatId, priorMats, 1);
                    directBridge.SetGlobalVector(dParamsId, new ShadowVector4(0f, 0f, 0f, 0f));

                    using (var r = host.BeginEye(1, cam, 1, 80f, 4, directLightHash, true, false))
                    {
                        check(r.Active && host.HasActiveShadowHandoff && directHandoff.HasBoundRightEye &&
                              directSuppressor.IsSuppressed && directSuppressor.ShadowSamplingEnabled,
                            "Right eye skips shadow generation while preserving shadow sampling and activates direct handoff");
                        check(directBridge.GetGlobalVector(dParamsId).Equals(new ShadowVector4(3f, 2f, 1f, 0f)),
                            "Right eye sees captured Left-eye shader globals");

                        SrpCoordinatorDiagnostics activeDiag;
                        check(host.TryReadDiagnostics(out activeDiag) &&
                              activeDiag.ShadowHandoffsCaptured == 1 &&
                              activeDiag.ShadowHandoffsApplied == 1 &&
                              activeDiag.HasActiveShadowHandoff &&
                              activeDiag.ShadowPassesSaved == 1,
                            "Diagnostics reports ShadowHandoffsCaptured=1, ShadowHandoffsApplied=1, HasActiveShadowHandoff=true");
                        string formatted = SrpCoordinatorDiagnostics.FormatLine(activeDiag);
                        check(formatted.IndexOf("shadowHandoffsCaptured=1", StringComparison.Ordinal) >= 0 &&
                              formatted.IndexOf("shadowHandoffsApplied=1", StringComparison.Ordinal) >= 0 &&
                              formatted.IndexOf("shadowHandoffActive=true", StringComparison.Ordinal) >= 0,
                            "FormatLine includes shadowHandoffsCaptured, shadowHandoffsApplied, and shadowHandoffActive");
                    }

                    check(!host.HasActiveShadowHandoff && !directHandoff.HasBoundRightEye &&
                          !directHandoff.HasCapturedShadowMaps && !directSuppressor.IsSuppressed,
                        "Right eye EndEye restores generation-only suppressor and releases direct host-wired shadow handoff");
                    check(ReferenceEquals(directBridge.GetGlobalTexture(dTexId), priorShadowTex) &&
                          directBridge.GetGlobalVector(dParamsId).Equals(new ShadowVector4(0f, 0f, 0f, 0f)),
                        "Right eye EndEye restored prior shader globals cleanly");
                }

                // Restore left-eye globals for steady-state 0 B loop
                directBridge.SetGlobalTexture(dTexId, leftShadowTex);
                directBridge.SetGlobalMatrixArray(dMatId, leftMats, 4);
                directBridge.SetGlobalVector(dParamsId, new ShadowVector4(3f, 2f, 1f, 0f));

                long beforeDirect = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 2; i < 1002; ++i)
                {
                    using (var p = host.BeginPair(i, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = host.BeginEye(0, cam, i, 80f, 4, directLightHash, true, false))
                            l.CommitLeftEyeIfAuthorized();
                        using (var r = host.BeginEye(1, cam, i, 80f, 4, directLightHash, true, false))
                        {
                            if (!host.HasActiveShadowHandoff || !directSuppressor.IsSuppressed)
                                throw new InvalidOperationException("Expected HasActiveShadowHandoff == true and suppressor active on Right eye");
                        }
                    }
                }
                long afterDirect = GC.GetAllocatedBytesForCurrentThread();
                check(afterDirect == beforeDirect,
                    "Expected 0 B allocated across 1,000 direct host-wired shadow-handoff pairs, got " + (afterDirect - beforeDirect));
            }

            // 6. Direct host-wired fault rollback: Right-eye bind refusal rolls back, never increments
            //    ShadowHandoffsApplied or ShadowPassesSaved, releases captured shadows, and fails closed;
            //    host Dispose() also releases unconsumed Left-eye captures cleanly.
            var failDirectBridge = new MockShadowGlobalBridge();
            int fdTexId = failDirectBridge.PropertyToId("_MainLightShadowmapTexture");
            int fdMatId = failDirectBridge.PropertyToId("_MainLightWorldToShadow");
            int fdParamsId = failDirectBridge.PropertyToId("_MainLightShadowParams");
            failDirectBridge.SetGlobalTexture(fdTexId, leftShadowTex);
            failDirectBridge.SetGlobalMatrixArray(fdMatId, leftMats, 4);
            failDirectBridge.SetGlobalVector(fdParamsId, new ShadowVector4(5f, 0f, 0f, 0f));

            using (var failHandoff = new UnitySrpShadowMapHandoff(failDirectBridge, SrpShadowPropertyProfile.Urp))
            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                optInCfg, targets, null, null, null, null, null, 120, null, null, failHandoff, directSuppressor))
            {
                const ulong hash = 0x1122334455667788UL;
                using (var pair = host.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = host.BeginEye(0, cam, 1, 80f, 4, hash, true, false))
                        l.CommitLeftEyeIfAuthorized();

                    failDirectBridge.FailReadMatrixArray = true;
                    using (var r = host.BeginEye(1, cam, 1, 80f, 4, hash, true, false))
                    {
                        check(!r.Active && host.Faulted && !host.HasActiveShadowHandoff &&
                              !failHandoff.HasCapturedShadowMaps && !directSuppressor.IsSuppressed,
                            "Right-eye direct handoff refusal fails closed, restores generation-only suppressor, and releases captured shadows");
                    }
                    failDirectBridge.FailReadMatrixArray = false;
                }

                SrpCoordinatorDiagnostics failDiag;
                check(host.TryReadDiagnostics(out failDiag) &&
                      failDiag.ShadowHandoffsCaptured == 1 &&
                      failDiag.ShadowHandoffsApplied == 0 &&
                      failDiag.ShadowPassesSaved == 0 &&
                      !failDiag.HasActiveShadowHandoff,
                    "Failed Right-eye direct handoff leaves ShadowHandoffsApplied == 0 and ShadowPassesSaved == 0");
            }

            // Host Dispose() after Left-eye capture (before Right eye) releases captured shadows cleanly
            using (var disposeHandoff = new UnitySrpShadowMapHandoff(failDirectBridge, SrpShadowPropertyProfile.Urp))
            {
                var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                    optInCfg, targets, null, null, null, null, null, 120, null, null, disposeHandoff, directSuppressor);
                var pair = host.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false);
                using (var l = host.BeginEye(0, cam, 1, 80f, 4, 0x99887766UL, true, false))
                    l.CommitLeftEyeIfAuthorized();
                check(disposeHandoff.HasCapturedShadowMaps, "Left eye captured shadows prior to host Dispose");
                host.Dispose();
                check(!disposeHandoff.HasCapturedShadowMaps,
                    "Host Dispose() cleanly releases unconsumed Left-eye shadow capture");
                pair.Dispose();
            }

            // 7. Production UnityShaderShadowGlobalBridge + CreateForUnity() wiring:
            //    - Missing Shader API fails closed (IsValid == false)
            //    - CreateForUnity() with EnableShadowReuse == false keeps ShadowMapHandoff == null (zero cost)
            //    - CreateForUnity() with EnableShadowReuse == true activates production handoff (URP & HDRP),
            //      runs 1,000 stereo pairs at 0 B allocated through real DynamicMethod delegates, and disposes owned RT.
            var invalidBridge = new UnityShaderShadowGlobalBridge(typeof(object), typeof(object), typeof(object), typeof(object), typeof(object), typeof(object));
            check(!invalidBridge.IsValid, "UnityShaderShadowGlobalBridge fails closed when required Shader APIs are missing");

            MockUnityShader.Reset();
            var prodBridge = new UnityShaderShadowGlobalBridge(
                typeof(MockUnityShader),
                typeof(MockUnityGraphics),
                typeof(MockUnityRenderTexture),
                typeof(MockUnityTexture),
                typeof(MockUnityMat4),
                typeof(MockUnityVec4));
            check(prodBridge.IsValid, "UnityShaderShadowGlobalBridge bound all DynamicMethod delegates cleanly");

            // CreateForUnity() with EnableShadowReuse == false -> ShadowMapHandoff stays null
            using (var disabledHost = SrpCoordinatorRuntimeHost.CreateForUnity(disabledCfg, null, null, 120, prodBridge))
            {
                check(disabledHost != null && disabledHost.ShadowMapHandoff == null && !disabledHost.HasActiveShadowHandoff,
                    "CreateForUnity() leaves ShadowMapHandoff null when EnableShadowReuse is false");
            }

            // CreateForUnity() with EnableShadowReuse == true on URP WITHOUT a ready shadow-pass suppressor
            // MUST fail closed: ShadowMapHandoff stays null, ShadowHandoffsApplied == 0, no reuse claimed!
            using (var unsuppressedHost = SrpCoordinatorRuntimeHost.CreateForUnity(optInCfg, null, null, 120, prodBridge, null))
            {
                check(unsuppressedHost != null && unsuppressedHost.ShadowMapHandoff == null && !unsuppressedHost.HasActiveShadowHandoff,
                    "CreateForUnity() fails closed (ShadowMapHandoff == null) when no shadow-pass suppressor is available");
                using (var p = unsuppressedHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = unsuppressedHost.BeginEye(0, cam, 1, 80f, 4, 0x12345678UL, true, false))
                        l.CommitLeftEyeIfAuthorized();
                    using (var r = unsuppressedHost.BeginEye(1, cam, 1, 80f, 4, 0x12345678UL, true, false))
                    {
                        check(!unsuppressedHost.HasActiveShadowHandoff,
                            "Unsuppressed host never claims HasActiveShadowHandoff");
                    }
                }
                SrpCoordinatorDiagnostics unsupDiag;
                check(unsuppressedHost.TryReadDiagnostics(out unsupDiag) &&
                      unsupDiag.ShadowHandoffsCaptured == 0 &&
                      unsupDiag.ShadowHandoffsApplied == 0 &&
                      unsupDiag.ShadowPassesSaved == 0,
                    "Without right-eye shadow suppression, ShadowHandoffsCaptured/Applied/ShadowPassesSaved all stay 0");
            }

            // CreateForTargets() with direct handoff but NO suppressor ALSO refuses reuse (fail-closed)
            using (var noSupHandoff = new UnitySrpShadowMapHandoff(directBridge, SrpShadowPropertyProfile.Urp))
            using (var noSupHost = SrpCoordinatorRuntimeHost.CreateForTargets(
                optInCfg, targets, null, null, null, null, null, 120, null, null, noSupHandoff, null))
            {
                using (var p = noSupHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = noSupHost.BeginEye(0, cam, 1, 80f, 4, 0x12345678UL, true, false))
                        l.CommitLeftEyeIfAuthorized();
                    using (var r = noSupHost.BeginEye(1, cam, 1, 80f, 4, 0x12345678UL, true, false))
                    {
                        check(!noSupHost.HasActiveShadowHandoff,
                            "Direct handoff without suppressor never claims HasActiveShadowHandoff");
                    }
                }
                SrpCoordinatorDiagnostics noSupDiag;
                check(noSupHost.TryReadDiagnostics(out noSupDiag) &&
                      noSupDiag.ShadowHandoffsCaptured == 0 &&
                      noSupDiag.ShadowHandoffsApplied == 0 &&
                      noSupDiag.ShadowPassesSaved == 0,
                    "CreateForTargets() without shadow-pass suppressor refuses reuse and leaves counters at 0");
            }

            // CreateForUnity() with EnableShadowReuse == true on URP WITH suppressor -> activates handoff, 0 B hot path, disposes owned RT
            int uTexId = MockUnityShader.PropertyToID("_MainLightShadowmapTexture");
            int uMatId = MockUnityShader.PropertyToID("_MainLightWorldToShadow");
            int uParamsId = MockUnityShader.PropertyToID("_MainLightShadowParams");
            var uSrcTex = new MockUnityTexture { width = 2048, height = 2048, Stamp = 77 };
            MockUnityShader.SetGlobalTexture(uTexId, uSrcTex);
            var uMatList = new List<MockUnityMat4> { new MockUnityMat4 { m00 = 1f, m11 = 1f, m22 = 1f, m33 = 1f, m03 = 42f } };
            MockUnityShader.SetGlobalMatrixArray(uMatId, uMatList);
            MockUnityShader.SetGlobalVector(uParamsId, new MockUnityVec4(1f, 0.5f, 0.25f, 0.1f));

            var registeredAsset = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            bool incompleteRejected = false;
            try { using (new SrpRendererHooks(registeredAsset, null, null, directSuppressor)) { } }
            catch (ArgumentException) { incompleteRejected = true; }
            check(incompleteRejected, "Generation suppression requires pipeline-owned atlas access");
            using (var registration = new SrpRendererHooks(registeredAsset, null, prodBridge, directSuppressor))
            using (var prodHost = SrpCoordinatorRuntimeHost.CreateForInjector(optInCfg))
            {
                check(prodHost != null && prodHost.ShadowMapHandoff != null && prodHost.ShadowMapHandoff.IsReady,
                    "CreateForUnity() activates production UnitySrpShadowMapHandoff when EnableShadowReuse and suppressor are ready");

                UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockUniversalRenderPipelineAsset();
                check(!prodHost.ShadowBridgeReady, "Same-type asset swap invalidates renderer hooks");
                UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = registeredAsset;
                const ulong prodHash = 0xAABBCCDDEEFF0011UL;
                // Warm one pair (allocates the reusable MockUnityRenderTexture once)
                using (var p = prodHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = prodHost.BeginEye(0, cam, 1, 80f, 4, prodHash, true, false))
                        l.CommitLeftEyeIfAuthorized();
                    using (var r = prodHost.BeginEye(1, cam, 1, 80f, 4, prodHash, true, false))
                    {
                        check(prodHost.HasActiveShadowHandoff &&
                              directSuppressor.IsSuppressed &&
                              directSuppressor.ShadowSamplingEnabled &&
                              MockUnityShader.GetGlobalTexture(uTexId).Stamp == 77,
                            "Production CreateForUnity() handoff suppressed Right-eye shadow generation while keeping sampling enabled");
                    }
                    check(!directSuppressor.IsSuppressed,
                        "Production CreateForUnity() restored generation-only suppressor after Right eye");
                }

                long beforeProd = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 2; i < 1002; ++i)
                {
                    using (var p = prodHost.BeginPair(i, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var l = prodHost.BeginEye(0, cam, i, 80f, 4, prodHash, true, false))
                            l.CommitLeftEyeIfAuthorized();
                        using (var r = prodHost.BeginEye(1, cam, i, 80f, 4, prodHash, true, false))
                        {
                            if (!prodHost.HasActiveShadowHandoff || !directSuppressor.IsSuppressed)
                                throw new InvalidOperationException("Expected HasActiveShadowHandoff == true and suppressor active on production Right eye");
                        }
                    }
                }
                long afterProd = GC.GetAllocatedBytesForCurrentThread();
                check(afterProd == beforeProd,
                    "Expected 0 B allocated across 1,000 production UnityShaderShadowGlobalBridge stereo pairs, got " + (afterProd - beforeProd));

                // Verify UnityShaderShadowGlobalBridge caches captured target dimensions on steady-state reuse
                // (0 width/height getter calls on capturedTarget) and still recreates on source resize.
                object cachedRt = null;
                var cacheSrc = new MockUnityTexture { width = 1024, height = 1024, Stamp = 11 };
                check(prodBridge.CopyShadowTexture(cacheSrc, ref cachedRt) && cachedRt != null,
                    "UnityShaderShadowGlobalBridge CopyShadowTexture creates initial target");
                var mockCachedRt = (MockUnityRenderTexture)cachedRt;
                int wReadsAfterCreate = mockCachedRt.WidthReads;
                int hReadsAfterCreate = mockCachedRt.HeightReads;
                cacheSrc.Stamp = 12;
                check(prodBridge.CopyShadowTexture(cacheSrc, ref cachedRt) && ReferenceEquals(cachedRt, mockCachedRt),
                    "UnityShaderShadowGlobalBridge CopyShadowTexture reuses cached target on matching dimensions");
                check(mockCachedRt.WidthReads == wReadsAfterCreate && mockCachedRt.HeightReads == hReadsAfterCreate && mockCachedRt.Stamp == 12,
                    "UnityShaderShadowGlobalBridge CopyShadowTexture skips capturedTarget width/height getters on steady-state reuse");
                cacheSrc.width = 2048;
                cacheSrc.height = 2048;
                cacheSrc.Stamp = 13;
                check(prodBridge.CopyShadowTexture(cacheSrc, ref cachedRt) && !ReferenceEquals(cachedRt, mockCachedRt) && mockCachedRt.Released,
                    "UnityShaderShadowGlobalBridge CopyShadowTexture releases and recreates target when source resizes");
                prodBridge.ReleaseShadowTexture(ref cachedRt);
                check(cachedRt == null, "UnityShaderShadowGlobalBridge ReleaseShadowTexture clears target reference");
            }
            check(MockUnityRenderTexture.TotalReleased == 3,
                "CreateForUnity() host Dispose() + resize test released all owned production RenderTextures");

            // CreateForUnity() on HDRP with suppressor selects HDRP profile (_ShadowmapAtlas)
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new MockHDRenderPipelineAsset();
            int hAtlasId = MockUnityShader.PropertyToID("_ShadowmapAtlas");
            var hSrcTex = new MockUnityTexture { width = 4096, height = 4096, Stamp = 99 };
            MockUnityShader.SetGlobalTexture(hAtlasId, hSrcTex);
            using (var hdrpHost = SrpCoordinatorRuntimeHost.CreateForUnity(optInCfg, null, null, 120, prodBridge, directSuppressor))
            {
                check(hdrpHost != null && hdrpHost.ShadowMapHandoff != null,
                    "CreateForUnity() activates production shadow handoff on HDRP when suppressor is ready");
                using (var p = hdrpHost.BeginPair(1, cam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                {
                    using (var l = hdrpHost.BeginEye(0, cam, 1, 80f, 4, 0x55556666UL, true, false))
                        l.CommitLeftEyeIfAuthorized();
                    using (var r = hdrpHost.BeginEye(1, cam, 1, 80f, 4, 0x55556666UL, true, false))
                    {
                        check(hdrpHost.HasActiveShadowHandoff &&
                              directSuppressor.IsSuppressed &&
                              MockUnityShader.GetGlobalTexture(hAtlasId).Stamp == 99,
                            "CreateForUnity() selected HDRP _ShadowmapAtlas profile and suppressed Right-eye shadow generation on HDRP");
                    }
                    check(!directSuppressor.IsSuppressed, "HDRP Right-eye generation-only suppressor restored cleanly");
                }
            }
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }
}
