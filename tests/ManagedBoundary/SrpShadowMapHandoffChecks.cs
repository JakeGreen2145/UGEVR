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

    sealed class MockUniversalRenderPipelineAsset { }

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
            }
        }
        finally
        {
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }
}
