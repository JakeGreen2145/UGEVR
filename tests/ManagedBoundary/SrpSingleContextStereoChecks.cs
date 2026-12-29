using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Ugevr;
using UnityEngine;
using static SrpPairFixture;

static class SrpSingleContextStereoChecks
{
    delegate void RefArrayPrefix(ref Camera[] cameras);
    delegate void RefListPrefix(ref List<Camera> cameras);
    delegate void RefCameraDataPrefix(ref CameraData data);

    // Chained hook backend modeling real HarmonyX 2.9 behavior where BOTH the cull bridge AND
    // the single-context stereo bridge patch the exact same Render(...) method.
    sealed class ChainedSrpHookBackend : ISrpHookBackend
    {
        public sealed class MethodHooks
        {
            public int PatchCount;
            public readonly List<MethodInfo> Prefixes = new List<MethodInfo>();
            public readonly List<MethodInfo> Finalizers = new List<MethodInfo>();
            public readonly List<Action> VoidPrefixes = new List<Action>();
            public readonly List<RefArrayPrefix> ArrayPrefixes = new List<RefArrayPrefix>();
            public readonly List<RefListPrefix> ListPrefixes = new List<RefListPrefix>();
            public readonly List<Action<CameraData>> CameraDataPrefixes = new List<Action<CameraData>>();
            public readonly List<RefCameraDataPrefix> RefCameraDataPrefixes = new List<RefCameraDataPrefix>();
            public readonly List<Func<object, bool>> BoolArg0Prefixes = new List<Func<object, bool>>();
            public readonly List<Func<Exception, Exception>> ExFinalizers = new List<Func<Exception, Exception>>();
            public Delegate CullInterceptor;
        }

        readonly Dictionary<MethodInfo, MethodHooks> map = new Dictionary<MethodInfo, MethodHooks>();
        int totalPatches;
        public int ActivePatchCount => totalPatches;

        public MethodHooks Get(MethodInfo target)
        {
            MethodHooks h;
            return target != null && map.TryGetValue(target, out h) ? h : null;
        }

        public void Patch(MethodInfo target, MethodInfo prefix, MethodInfo postfix, MethodInfo transpiler, MethodInfo finalizer)
        {
            MethodHooks h;
            if (!map.TryGetValue(target, out h))
                map[target] = h = new MethodHooks();

            if (prefix != null)
            {
                h.Prefixes.Add(prefix);
                var ps = prefix.GetParameters();
                if (prefix.ReturnType == typeof(void) && ps.Length == 0)
                    h.VoidPrefixes.Add((Action)Delegate.CreateDelegate(typeof(Action), prefix));
                else if (prefix.ReturnType == typeof(void) && ps.Length == 1 && ps[0].ParameterType == typeof(Camera[]).MakeByRefType())
                    h.ArrayPrefixes.Add((RefArrayPrefix)Delegate.CreateDelegate(typeof(RefArrayPrefix), prefix));
                else if (prefix.ReturnType == typeof(void) && ps.Length == 1 && ps[0].ParameterType == typeof(List<Camera>).MakeByRefType())
                    h.ListPrefixes.Add((RefListPrefix)Delegate.CreateDelegate(typeof(RefListPrefix), prefix));
                else if (prefix.ReturnType == typeof(void) && ps.Length == 1 && ps[0].ParameterType == typeof(CameraData))
                    h.CameraDataPrefixes.Add((Action<CameraData>)Delegate.CreateDelegate(typeof(Action<CameraData>), prefix));
                else if (prefix.ReturnType == typeof(void) && ps.Length == 1 && ps[0].ParameterType == typeof(CameraData).MakeByRefType())
                    h.RefCameraDataPrefixes.Add((RefCameraDataPrefix)Delegate.CreateDelegate(typeof(RefCameraDataPrefix), prefix));
                else if (prefix.ReturnType == typeof(bool) && ps.Length == 1 && ps[0].Name == "__0")
                    h.BoolArg0Prefixes.Add((Func<object, bool>)Delegate.CreateDelegate(typeof(Func<object, bool>), prefix));
            }

            if (finalizer != null)
            {
                h.Finalizers.Add(finalizer);
                var ps = finalizer.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType == typeof(Exception))
                    h.ExFinalizers.Add((Func<Exception, Exception>)Delegate.CreateDelegate(typeof(Func<Exception, Exception>), finalizer));
            }

            if (transpiler != null)
            {
                var orig = DecodeCallInstructions(target);
                var dm = new DynamicMethod("Ugevr_ScTranspile", typeof(void), Type.EmptyTypes, typeof(ChainedSrpHookBackend).Module, true);
                var il = dm.GetILGenerator();
                var tp = transpiler.GetParameters();
                object res = tp.Length == 2
                    ? transpiler.Invoke(null, new object[] { orig, il })
                    : transpiler.Invoke(null, new object[] { orig });
                foreach (var instr in (IEnumerable<CodeInstruction>)res)
                {
                    if (instr.opcode == OpCodes.Call && instr.operand is MethodInfo scene && scene.Name == "Hdrp")
                        hdrpSceneCull = (SceneCull)Delegate.CreateDelegate(typeof(SceneCull), scene);
                    if (instr.opcode == OpCodes.Call && instr.operand is MethodInfo beginCam && beginCam.Name == "InvokeBeginCamera")
                        hdrpBeginCamera = (Action<FakeScriptableRenderContext, Camera>)Delegate.CreateDelegate(typeof(Action<FakeScriptableRenderContext, Camera>), beginCam);
                    if (instr.opcode == OpCodes.Call && instr.operand is MethodInfo mi && mi.Name == "Intercept")
                    {
                        var delType = mi.DeclaringType.GetNestedType("CullDelegate") ??
                                      mi.DeclaringType.GetNestedType("TryCullDelegate");
                        if (delType != null)
                        {
                            var closed = delType.MakeGenericType(mi.DeclaringType.GetGenericArguments());
                            h.CullInterceptor = Delegate.CreateDelegate(closed, mi);
                        }
                    }
                }
            }

            ++h.PatchCount;
            ++totalPatches;
        }

        public void Unpatch(MethodInfo target)
        {
            if (target == null) return;
            if (target.Name == "TryCull")
            {
                hdrpSceneCull = null;
                hdrpBeginCamera = null;
            }
            MethodHooks h;
            if (map.TryGetValue(target, out h))
            {
                if (h.PatchCount > 0) --h.PatchCount;
                if (totalPatches > 0) --totalPatches;
                if (h.PatchCount == 0)
                    map.Remove(target);
            }
        }

        public void InvokeRenderArray(MethodInfo target, ref Camera[] cameras, Action<Camera[]> body)
        {
            var h = Get(target);
            Exception caught = null;
            try
            {
                if (h != null)
                {
                    for (int i = 0; i < h.ArrayPrefixes.Count; ++i) h.ArrayPrefixes[i](ref cameras);
                    for (int i = 0; i < h.VoidPrefixes.Count; ++i) h.VoidPrefixes[i]();
                }
                body(cameras);
            }
            catch (Exception ex)
            {
                caught = ex;
            }
            finally
            {
                if (h != null)
                {
                    for (int i = h.ExFinalizers.Count - 1; i >= 0; --i)
                        caught = h.ExFinalizers[i](caught);
                }
            }
            if (caught != null) throw caught;
        }

        public void InvokeRenderList(MethodInfo target, ref List<Camera> cameras, Action<List<Camera>> body)
        {
            var h = Get(target);
            Exception caught = null;
            try
            {
                if (h != null)
                {
                    for (int i = 0; i < h.ListPrefixes.Count; ++i) h.ListPrefixes[i](ref cameras);
                    for (int i = 0; i < h.VoidPrefixes.Count; ++i) h.VoidPrefixes[i]();
                }
                body(cameras);
            }
            catch (Exception ex)
            {
                caught = ex;
            }
            finally
            {
                if (h != null)
                {
                    for (int i = h.ExFinalizers.Count - 1; i >= 0; --i)
                        caught = h.ExFinalizers[i](caught);
                }
            }
            if (caught != null) throw caught;
        }

        public void EnterSingleCamera(MethodInfo target, Camera camera)
        {
            var h = Get(target);
            if (h == null) return;
            var data = new CameraData { camera = camera };
            for (int i = 0; i < h.CameraDataPrefixes.Count; ++i) h.CameraDataPrefixes[i](data);
            for (int i = 0; i < h.RefCameraDataPrefixes.Count; ++i) h.RefCameraDataPrefixes[i](ref data);
        }

        public void ExitSingleCamera(MethodInfo target, Exception caught = null)
        {
            var h = Get(target);
            if (h == null) return;
            for (int i = h.ExFinalizers.Count - 1; i >= 0; --i)
                h.ExFinalizers[i](caught);
        }

        static List<CodeInstruction> DecodeCallInstructions(MethodInfo method)
        {
            var list = new List<CodeInstruction>();
            var body = method.GetMethodBody();
            if (body == null) return list;
            byte[] il = body.GetILAsByteArray();
            if (il == null) return list;
            var module = method.Module;
            for (int i = 0; i < il.Length; ++i)
            {
                byte op = il[i];
                if ((op == 0x28 || op == 0x6F) && i + 4 < il.Length)
                {
                    int token = il[i + 1] | (il[i + 2] << 8) | (il[i + 3] << 16) | (il[i + 4] << 24);
                    try
                    {
                        var resolved = module.ResolveMethod(token);
                        if (resolved != null)
                        {
                            list.Add(new CodeInstruction(op == 0x28 ? OpCodes.Call : OpCodes.Callvirt, resolved));
                            i += 4;
                        }
                    }
                    catch { }
                }
            }
            return list;
        }
    }

    // ---- Shared fake Unity SRP types ----
    [Flags]
    enum FakeOptions { OcclusionCull = 2, NeedsLighting = 4, Stereo = 16, ShadowCasters = 64, ForceEvenIfCameraIsNotActive = 128 }

    delegate FakeCullingResults SceneCull(ref FakeScriptableRenderContext ctx,
        ref FakeScriptableCullingParameters parameters, Camera camera);
    static SceneCull hdrpSceneCull;
    static Action<FakeScriptableRenderContext, Camera> hdrpBeginCamera;

    struct FakePlane
    {
        public Vector3 normal { get; set; }
        public float distance { get; set; }
    }

    struct FakeLod
    {
        public bool isOrthographic { get; set; }
        public int cameraPixelHeight { get; set; }
        public float fieldOfView { get; set; }
        public Vector3 cameraPosition { get; set; }
    }

    struct FakeScriptableCullingParameters
    {
        public FakeOptions cullingOptions { get; set; }
        public Matrix4x4 cullingMatrix { get; set; }
        public uint cullingMask { get; set; }
        public int cullingPlaneCount { get; set; }
        public bool isOrthographic { get; set; }

        public Vector3 origin { get; set; }
        public int maximumVisibleLights { get; set; }
        public float shadowDistance { get; set; }
        public FakeLod lodParameters { get; set; }
        public bool MutatePlane;
        public float LayerDistance;
        public float GetLayerCullingDistance(int index) => index == 3 ? LayerDistance : 0;
        public FakePlane GetCullingPlane(int index)
        {
            var m = cullingMatrix;
            int row = index / 2;
            float sign = index % 2 == 0 ? 1 : -1;
            var v = new Vector3(m[3, 0] + sign * m[row, 0], m[3, 1] + sign * m[row, 1],
                m[3, 2] + sign * m[row, 2]);
            float scale = 1f / (float)Math.Sqrt(v.sqrMagnitude);
            return new FakePlane
            {
                normal = v * scale,
                distance = (m[3, 3] + sign * m[row, 3]) * scale - (MutatePlane && index == 3 ? 1 : 0)
            };
        }

        internal static FakeScriptableCullingParameters From(Camera camera) => new FakeScriptableCullingParameters
        {
            cullingMatrix = camera.cullingMatrix, cullingMask = unchecked((uint)camera.cullingMask),
            cullingPlaneCount = 6, isOrthographic = camera.orthographic,
            maximumVisibleLights = 128, shadowDistance = 50,
            lodParameters = new FakeLod { cameraPixelHeight = 1024, fieldOfView = 90 },
            cullingOptions = FakeOptions.NeedsLighting | (camera.useOcclusionCulling ? FakeOptions.OcclusionCull : 0)
        };

        public int Stamp;
    }

    struct FakeCullingResults
    {
        public int Id;
    }

    struct FakeScriptableRenderContext
    {
        public static int NativeCullCalls;
        public static int NextResultId = 100;
        public static FakeOptions LastOptions;

        public FakeCullingResults Cull(ref FakeScriptableCullingParameters parameters)
        {
            ++NativeCullCalls;
            LastOptions = parameters.cullingOptions;
            return new FakeCullingResults { Id = ++NextResultId };
        }
    }

    sealed class FakeCameraWithTryGet
    {
        public bool TryGetCullingParameters(out FakeScriptableCullingParameters parameters)
        {
            parameters = new FakeScriptableCullingParameters { Stamp = 1 };
            return true;
        }
    }

    static class FakeSrpRenderPipelineManager
    {
        public static event Action<FakeScriptableRenderContext, Camera> beginCameraRendering;
        public static event Action<FakeScriptableRenderContext, Camera> endCameraRendering;
        public static event Action<FakeScriptableRenderContext, Camera[]> beginFrameRendering;
        public static event Action<FakeScriptableRenderContext, Camera[]> endFrameRendering;

        public static void RaiseBeginFrame(FakeScriptableRenderContext ctx, Camera[] cams) => beginFrameRendering?.Invoke(ctx, cams);
        public static void RaiseEndFrame(FakeScriptableRenderContext ctx, Camera[] cams) => endFrameRendering?.Invoke(ctx, cams);
        public static void BeginCameraRendering(FakeScriptableRenderContext ctx, Camera cam) => beginCameraRendering?.Invoke(ctx, cam);
        public static void RaiseBeginCamera(FakeScriptableRenderContext ctx, Camera cam) => BeginCameraRendering(ctx, cam);
        public static void RaiseEndCamera(FakeScriptableRenderContext ctx, Camera cam) => endCameraRendering?.Invoke(ctx, cam);

        public static void Reset()
        {
            beginCameraRendering = null;
            endCameraRendering = null;
            beginFrameRendering = null;
            endFrameRendering = null;
        }
    }

    static class FakeGraphicsSettings
    {
        public static object currentRenderPipeline
        {
            get => UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            set => UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = value;
        }
    }

    sealed class FakeUniversalRenderPipelineAsset
    {
        public int msaaSampleCount => 1;
        public bool supportsHDR => false;
    }
    sealed class FakeHDRenderPipelineAsset { }
    sealed class FakeCustomRenderPipelineAsset { }

    // ---- Fake URP 7 (Camera[]) and URP 14 (Camera[] + List<Camera>) ----
    struct CameraData
    {
        public Camera camera;
    }

    sealed class FakeUrp7Pipeline
    {
        public void Render(FakeScriptableRenderContext ctx, Camera[] cameras)
        {
            RenderSingleCamera(ctx, new CameraData { camera = cameras != null && cameras.Length > 0 ? cameras[0] : null }, false);
        }

        static void RenderSingleCamera(FakeScriptableRenderContext ctx, CameraData data, bool anyPost)
        {
            var p = new FakeScriptableCullingParameters { Stamp = 1 };
            ctx.Cull(ref p);
        }
    }

    sealed class FakeUrp14Pipeline
    {
        public void Render(FakeScriptableRenderContext ctx, Camera[] cameras)
        {
            Render(ctx, new List<Camera>(cameras));
        }

        public void Render(FakeScriptableRenderContext ctx, List<Camera> cameras)
        {
            var data = new CameraData();
            RenderSingleCamera(ctx, ref data);
        }

        static void RenderSingleCamera(FakeScriptableRenderContext ctx, ref CameraData data)
        {
            var p = new FakeScriptableCullingParameters { Stamp = 1 };
            ctx.Cull(ref p);
        }
    }

    // ---- Fake HDRP 7 (Camera[], struct HDCullingResults) & HDRP 14 (List<Camera>, class HDCullingResults) ----
    sealed class FakeHdCamera
    {
        public Camera camera;
    }

    sealed class FakeSkyManager
    {
        public int UpdateSkyCalls;
        public Camera LastSkyCamera;
        public void UpdateCurrentSkySettings(FakeHdCamera hdCamera)
        {
            ++UpdateSkyCalls;
            LastSkyCamera = hdCamera?.camera;
        }
    }

    struct FakeHdrp7CullingResults
    {
        public FakeCullingResults cullingResults;
    }

    static class Legacy
    {
        public static class DecalSystem
        {
            public sealed class CullResult
            {
                public sealed class Set
                {
                    public int m_NumResults;
                    public int[] m_ResultIndices = null;
                }

                public Dictionary<int, Set> m_Requests = new Dictionary<int, Set>();
                public Set this[int key] => m_Requests.TryGetValue(key, out var set) ? set : m_Requests[key] = new Set();
                public void Clear() => m_Requests.Clear();
            }
        }

        public struct Results
        {
            public FakeCullingResults cullingResults;
            public DecalSystem.CullResult decalCullResults;
        }
    }

    sealed class FakeHdrp7Pipeline
    {
        public static int NativeTryCullCalls;

        public void Render(FakeScriptableRenderContext ctx, Camera[] cameras)
        {
            var p = new FakeScriptableCullingParameters();
            var r = default(FakeHdrp7CullingResults);
            TryCull(null, null, ctx, null, p, null, ref r);
        }

        static bool TryCull(Camera camera, FakeHdCamera hdCamera, FakeScriptableRenderContext ctx,
            FakeSkyManager sky, FakeScriptableCullingParameters cullingParams, FakeHDRenderPipelineAsset asset,
            ref FakeHdrp7CullingResults results)
        {
            ++NativeTryCullCalls;
            if (hdrpBeginCamera == null) FakeSrpRenderPipelineManager.BeginCameraRendering(ctx, camera);
            else hdrpBeginCamera(ctx, camera);
            results = new FakeHdrp7CullingResults
            {
                cullingResults = hdrpSceneCull == null ? ctx.Cull(ref cullingParams) : hdrpSceneCull(ref ctx, ref cullingParams, camera)
            };
            return true;
        }
    }

    sealed class FakeProbeCullingWrapper
    {
        public List<int> m_VisibleProbes = new List<int>();
    }

    static class DecalSystem
    {
        public sealed class CullResult
        {
            public sealed class Set
            {
                public int m_NumResults;
                public int[] m_ResultIndices = new int[4];
            }

            static readonly Stack<Set> pool = new Stack<Set>();
            public readonly Dictionary<int, Set> m_Requests = new Dictionary<int, Set>();
            public int m_NumResults;

            public Set this[int key]
            {
                get
                {
                    if (!m_Requests.TryGetValue(key, out var set))
                        m_Requests.Add(key, set = pool.Count == 0 ? new Set() : pool.Pop());
                    return set;
                }
            }

            public void Clear()
            {
                foreach (var entry in m_Requests)
                {
                    if (pool.Contains(entry.Value)) throw new Exception("Double release of decal set");
                    entry.Value.m_NumResults = 0;
                    pool.Push(entry.Value);
                }
                m_Requests.Clear();
            }
        }
    }

    sealed class FakeHdrp14CleanCullingResults
    {
        public FakeCullingResults cullingResults;
        public FakeCullingResults? customPassCullingResults = null;
        public FakeCullingResults uiCullingResults = default;
        public List<int> visibleLights = new List<int>();
        public DecalSystem.CullResult decalCullResults = new DecalSystem.CullResult();
        public FakeProbeCullingWrapper hdProbeCullingResults = new FakeProbeCullingWrapper();
    }

    sealed class FakeHdrp14CleanPipeline
    {
        public static int NativeTryCullCalls;

        public void Render(FakeScriptableRenderContext ctx, Camera[] cameras)
        {
            Render(ctx, new List<Camera>(cameras));
        }

        public void Render(FakeScriptableRenderContext ctx, List<Camera> cameras)
        {
            PrepareAndCullCamera(null, ctx);
        }

        bool PrepareAndCullCamera(Camera cam, FakeScriptableRenderContext ctx)
        {
            var p = new FakeScriptableCullingParameters();
            var r = new FakeHdrp14CleanCullingResults();
            return TryCull(cam, null, ctx, null, p, null, ref r);
        }

        static bool TryCull(Camera camera, FakeHdCamera hdCamera, FakeScriptableRenderContext ctx,
            FakeSkyManager sky, FakeScriptableCullingParameters cullingParams, FakeHDRenderPipelineAsset asset,
            ref FakeHdrp14CleanCullingResults results)
        {
            ++NativeTryCullCalls;
            if (hdrpBeginCamera == null) FakeSrpRenderPipelineManager.BeginCameraRendering(ctx, camera);
            else hdrpBeginCamera(ctx, camera);
            results.cullingResults = hdrpSceneCull == null ? ctx.Cull(ref cullingParams) : hdrpSceneCull(ref ctx, ref cullingParams, camera);
            results.visibleLights.Clear();
            results.visibleLights.Add(73);
            var decals = results.decalCullResults;
            decals.m_NumResults = decals[17].m_NumResults = 1;
            decals[17].m_ResultIndices[0] = 123;
            results.hdProbeCullingResults.m_VisibleProbes.Clear();
            results.hdProbeCullingResults.m_VisibleProbes.Add(42);
            results.hdProbeCullingResults.m_VisibleProbes.Add(99);
            return true;
        }
    }

    sealed class UnknownResults
    {
        public FakeCullingResults cullingResults = default;
        public DecalSystem.CullResult decalCullResults = new DecalSystem.CullResult();
        public List<int> unknownPool = new List<int>();
    }

    sealed class OpaqueLightResults
    {
        public FakeCullingResults cullingResults = default;
        public List<IntPtr> visibleLights = new List<IntPtr>();
    }

    sealed class FakeDecalCullResult
    {
        public int DecalCount = 0;
        public object PooledJobHandle = null;
    }

    sealed class FakeHdrp14DecalCullingResults
    {
        public FakeCullingResults cullingResults = default;
        public FakeDecalCullResult decalCullResults = new FakeDecalCullResult();
    }

    sealed class FakeHdrp14DecalPipeline
    {
        public void Render(FakeScriptableRenderContext ctx, Camera[] cameras)
        {
            Render(ctx, new List<Camera>(cameras));
        }

        public void Render(FakeScriptableRenderContext ctx, List<Camera> cameras)
        {
            PrepareAndCullCamera(null, ctx);
        }

        void PrepareAndCullCamera(Camera cam, FakeScriptableRenderContext ctx)
        {
            var p = new FakeScriptableCullingParameters();
            var r = new FakeHdrp14DecalCullingResults();
            TryCull(cam, null, ctx, null, p, null, ref r);
        }

        static bool TryCull(Camera camera, FakeHdCamera hdCamera, FakeScriptableRenderContext ctx,
            FakeSkyManager sky, FakeScriptableCullingParameters cullingParams, FakeHDRenderPipelineAsset asset,
            ref FakeHdrp14DecalCullingResults results)
        {
            return true;
        }
    }

    // ---- Fake AdditionalCameraData types for SrpSecondaryEyeCamera ----
    enum FakeUrpCameraRenderType { Base = 0, Overlay = 1 }

    sealed class FakeUniversalAdditionalCameraData : Component
    {
        public FakeUrpCameraRenderType m_CameraType = FakeUrpCameraRenderType.Base;
        public List<Camera> m_Cameras = new List<Camera>();
        public bool m_RenderPostProcessing;
        public bool m_RenderShadows = true;
        public int m_RendererIndex = 2;
        public bool m_StopNaN = true;

        public FakeUrpCameraRenderType renderType => m_CameraType;
        public List<Camera> cameraStack => m_Cameras;
        public bool renderPostProcessing => m_RenderPostProcessing;
    }

    sealed class FakeHdAdditionalCameraData : Component
    {
        public enum Mode { None, TemporalAntialiasing }
        public Mode antialiasing = Mode.None;
        public bool allowDynamicResolution = false, fullscreenPassthrough = false;
        public int SMAAQuality = 0, flipYMode = 0, probeLayerMask = -1;
        public bool invertFaceCulling = false;
        public bool hasCustomRender { get; set; }
        public int copiedToken;
        public float taaSharpenStrength = 0.5f;
        public bool stopNaNs = true;
        public bool hasPersistentHistory = false;

        public void CopyTo(FakeHdAdditionalCameraData destination)
        {
            destination.copiedToken = copiedToken;
            destination.allowDynamicResolution = allowDynamicResolution;
            destination.fullscreenPassthrough = fullscreenPassthrough;
        }
    }

    sealed class FakeReadOnlyDynResHdAdditionalCameraData : Component
    {
        public enum Mode { None, TemporalAntialiasing }
        public Mode antialiasing = Mode.None;
        public readonly bool allowDynamicResolution;
        public bool fullscreenPassthrough = false;
        public int SMAAQuality = 0, flipYMode = 0, probeLayerMask = -1;
        public bool invertFaceCulling = false;
        public bool hasCustomRender { get; set; }
        public float taaSharpenStrength = 0.5f;
        public bool stopNaNs = true;
        public bool hasPersistentHistory = false;

        public FakeReadOnlyDynResHdAdditionalCameraData() : this(false) { }
        public FakeReadOnlyDynResHdAdditionalCameraData(bool allowDynamicResolution) =>
            this.allowDynamicResolution = allowDynamicResolution;

        public void CopyTo(FakeReadOnlyDynResHdAdditionalCameraData destination)
        {
            destination.fullscreenPassthrough = fullscreenPassthrough;
        }
    }

    static Matrix4x4 RightEyeMatrix()
    {
        var view = new Matrix4x4();
        view[0, 0] = view[1, 1] = view[3, 3] = 1;
        view[2, 2] = -1;
        view[0, 3] = -.032f;
        view[1, 3] = -1.6f;
        return Matrix4x4.Frustum(-.8f, .8f, -.8f, .8f, .1f, 100f) * view;
    }

    static RigidPose LeftPose => new RigidPose(new Position(-0.032, 1.6, 0.0), Orientation.Identity);
    static RigidPose RightPose => new RigidPose(new Position(0.032, 1.6, 0.0), Orientation.Identity);
    static EyeFrustum SymFrustum => new EyeFrustum(-0.8, 0.8, -0.8, 0.8, 0.1, 100.0);

    static SrpBindingTargets CreateFakeTargets() => new SrpBindingTargets
    {
        GraphicsSettingsType = typeof(FakeGraphicsSettings),
        RenderPipelineManagerType = typeof(FakeSrpRenderPipelineManager),
        CameraType = typeof(Camera)
    };

    static PipelineCapabilities Capabilities(object asset) =>
        new(asset, SrpPipelineClassifier.ClassifyAsset(asset), true);

    static void ResetGlobals(object activeAsset)
    {
        FakeSrpRenderPipelineManager.Reset();
        UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = activeAsset;
        FakeScriptableRenderContext.NativeCullCalls = 0;
        FakeHdrp7Pipeline.NativeTryCullCalls = 0;
        FakeHdrp14CleanPipeline.NativeTryCullCalls = 0;
        Time.frameCount = 1;
    }

    public static void Run(Action<bool, string> assert)
    {
        var origAsset = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        try
        {
            TestConfigAndFailClosedGating(assert);
            TestNativeOcclusionGuard(assert);
            TestOpenXrSingleContext(assert);
            TestUrpArraySingleContextCullHit(assert);
            TestUrpListSingleContextCullHit(assert);
            TestHdrp7TwoPhaseArraySingleContextCullHit(assert);
            TestHdrp14TwoPhaseListSingleContextAndDecalBoundary(assert);
            TestExceptionRollbackAndMidPairFallback(assert);
            TestSecondaryEyeCameraAndDepthSorting(assert);
            TestZeroSteadyStateAllocation500Pairs(assert);
        }
        finally
        {
            FakeSrpRenderPipelineManager.Reset();
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = origAsset;
        }
    }

    static void TestNativeOcclusionGuard(Action<bool, string> assert)
    {
        assert(SrpCullContext.AllowsUnion(null) && SrpCullContext.AllowsUnion("1") &&
            !SrpCullContext.AllowsUnion("0") && !SrpCullContext.AllowsUnion("invalid"),
            "Occlusion kill switch and malformed overrides preserve per-eye culling");
        var left = new Camera { useOcclusionCulling = true, cullingMask = 7 };
        var right = new Camera { useOcclusionCulling = true, cullingMask = 7 };
        left.cullingMatrix = Matrix4x4.Frustum(-.2f, .2f, -.2f, .2f, .1f, 100);
        right.cullingMatrix = Matrix4x4.Frustum(-.1f, .1f, -.1f, .1f, .2f, 80);
        var ctx = default(FakeScriptableRenderContext);
        var owner = new SrpCullContext<FakeCullingResults> { HasParameterGuard = true };
        int observers = UnityEngine.SceneManagement.SceneManager.LoadObservers;
        object handle = null;
        try
        {
            SrpNativeCull<FakeScriptableRenderContext, FakeScriptableCullingParameters, FakeCullingResults>.HdrpContext = owner;
            foreach (string mode in new[] { "stereo", "mask", "matrix", "planes", "orthographic", "unobserved",
                "singlePlane", "invalidLights", "changedRight", "scene", "alreadyClear", "normal",
                "unlimitedBoth", "unlimitedLeftCappedRight", "defaultFarLayerDistance", "rightMask", "rightFlags",
                "rightShadowCasters", "rightPlane", "rightLights", "rightUnlimitedWhenLeftCapped",
                "rightShadows", "rightOutside", "rightLod", "rightLayer", "rightTightLayerOffsetOrigin",
                "rightSphericalDefaultFar", "rightOrigin", "rightOrthographic", "rightReduced" })
            {
                left.farClipPlane = 100f;
                right.farClipPlane = 100f;
                left.layerCullSpherical = mode == "rightSphericalDefaultFar";
                right.layerCullSpherical = mode == "rightSphericalDefaultFar";
                left.transform.position = new Vector3(-0.032f, 0f, 0f);
                right.transform.position = new Vector3(0.032f, 0f, 0f);
                assert(owner.CanRemoveOcclusion(), "Eligible union parameters");
                owner.ArmUnion(left, true);
                owner.AuthorizeCameras(left, right);
                owner.BeginRender();
                var cp = FakeScriptableCullingParameters.From(left);
                switch (mode)
                {
                    case "stereo": cp.cullingOptions |= FakeOptions.Stereo; break;
                    case "mask": cp.cullingMask = 3; break;
                    case "matrix": cp.cullingMatrix = new Matrix4x4 { Marker = 456 }; break;
                    case "planes": cp.cullingPlaneCount = 7; break;
                    case "singlePlane": cp.MutatePlane = true; break;
                    case "invalidLights": cp.maximumVisibleLights = -2; break;
                    case "orthographic": cp.isOrthographic = true; break;
                    case "alreadyClear": cp.cullingOptions &= ~FakeOptions.OcclusionCull; break;
                    case "unlimitedBoth":
                    case "unlimitedLeftCappedRight": cp.maximumVisibleLights = -1; break;
                    case "defaultFarLayerDistance":
                    case "rightSphericalDefaultFar":
                        cp.LayerDistance = 100f;
                        cp.origin = left.transform.position;
                        cp.lodParameters = new FakeLod { cameraPixelHeight = 1024, fieldOfView = 90, cameraPosition = left.transform.position };
                        break;
                    case "rightTightLayerOffsetOrigin":
                        cp.LayerDistance = 25f;
                        cp.origin = left.transform.position;
                        cp.lodParameters = new FakeLod { cameraPixelHeight = 1024, fieldOfView = 90, cameraPosition = left.transform.position };
                        break;
                }
                var flags = cp.cullingOptions;
                var result = mode == "unobserved" ? ctx.Cull(ref cp) :
                    SrpNativeCull<FakeScriptableRenderContext, FakeScriptableCullingParameters, FakeCullingResults>.Hdrp(
                        ref ctx, ref cp, left);
                owner.Record(result, left);
                bool captured = owner.Capture(1, ref handle);
                bool valid = mode.StartsWith("right", StringComparison.Ordinal) || mode == "normal" ||
                    mode == "alreadyClear" || mode == "changedRight" || mode == "scene" ||
                    mode == "unlimitedBoth" || mode == "unlimitedLeftCappedRight" || mode == "defaultFarLayerDistance";
                assert(captured == valid && cp.cullingOptions == flags &&
                    FakeScriptableRenderContext.LastOptions == (valid ? FakeOptions.NeedsLighting : flags),
                    "Only the verified union can be shared or have its options changed for " + mode);
                if (captured)
                {
                    assert(owner.Bind(1, handle), "Verified union binds");
                    if (mode == "changedRight") right.useOcclusionCulling = false;
                    if (mode == "scene") UnityEngine.SceneManagement.SceneManager.Load(default);
                    var incoming = FakeScriptableCullingParameters.From(right);
                    switch (mode)
                    {
                        case "unlimitedBoth": incoming.maximumVisibleLights = -1; break;
                        case "unlimitedLeftCappedRight": incoming.maximumVisibleLights = 16; break;
                        case "defaultFarLayerDistance":
                        case "rightSphericalDefaultFar":
                            incoming.LayerDistance = 100f;
                            incoming.origin = right.transform.position;
                            incoming.lodParameters = new FakeLod { cameraPixelHeight = 1024, fieldOfView = 90, cameraPosition = right.transform.position };
                            break;
                        case "rightTightLayerOffsetOrigin":
                            incoming.LayerDistance = 25f;
                            incoming.origin = right.transform.position;
                            incoming.lodParameters = new FakeLod { cameraPixelHeight = 1024, fieldOfView = 90, cameraPosition = right.transform.position };
                            break;
                        case "rightMask": incoming.cullingMask = 3; break;
                        case "rightFlags": incoming.cullingOptions |= FakeOptions.ForceEvenIfCameraIsNotActive; break;
                        case "rightShadowCasters": incoming.cullingOptions |= FakeOptions.ShadowCasters; break;
                        case "rightPlane": incoming.MutatePlane = true; break;
                        case "rightLights": ++incoming.maximumVisibleLights; break;
                        case "rightUnlimitedWhenLeftCapped": incoming.maximumVisibleLights = -1; break;
                        case "rightShadows": ++incoming.shadowDistance; break;
                        case "rightOutside": incoming.cullingMatrix = Matrix4x4.Frustum(-1, 1, -1, 1, .1f, 80); break;
                        case "rightLod": incoming.lodParameters = new FakeLod { cameraPixelHeight = 4096, fieldOfView = 90 }; break;
                        case "rightLayer": incoming.LayerDistance = 10; break;
                        case "rightOrigin": incoming.origin = new Vector3(1, 2, 3); break;
                        case "rightOrthographic": incoming.isOrthographic = true; break;
                        case "rightReduced": --incoming.maximumVisibleLights; --incoming.shadowDistance; break;
                    }
                    bool reused = owner.TryReuse(ref incoming, out var reusedResult, right);
                    if (!reused && mode.StartsWith("right", StringComparison.Ordinal))
                    {
                        assert(owner.OcclusionReason.StartsWith("native_", StringComparison.Ordinal) && !owner.RightEyeBound,
                            "Native refusal disarms right eye with a diagnostic for " + mode);
                        if (mode == "rightSphericalDefaultFar" || mode == "rightTightLayerOffsetOrigin")
                            assert(owner.NativeRightRefusal == "native_layer_distance",
                                "Expected native_layer_distance refusal for " + mode + ", got " + owner.NativeRightRefusal);
                    }
                    assert(reused == (mode == "normal" || mode == "alreadyClear" || mode == "rightReduced" ||
                        mode == "unlimitedBoth" || mode == "unlimitedLeftCappedRight" || mode == "defaultFarLayerDistance") &&
                        (!reused || reusedResult.Id == result.Id), "Recheck at consumption for " + mode);
                    right.useOcclusionCulling = true;
                }
                owner.EndRender();
                owner.ClearAuthorizedCameras();
            }
        }
        finally
        {
            owner.Close();
            SrpNativeCull<FakeScriptableRenderContext, FakeScriptableCullingParameters, FakeCullingResults>.HdrpContext = null;
        }
        assert(UnityEngine.SceneManagement.SceneManager.LoadObservers == observers,
            "The culling hook releases scene invalidation observers");
    }

    static void TestConfigAndFailClosedGating(Action<bool, string> assert)
    {
        // 1. Disabled coordinator => SingleContextStereo false.
        var disabled = new SrpCoordinatorConfig(false, true, true, true);
        assert(!disabled.SingleContextStereo, "Disabled coordinator keeps SingleContextStereo false");

        // 2. Enabled coordinator without reuse => SingleContextStereo false.
        var noReuse = new SrpCoordinatorConfig(true, true, false, false);
        assert(!noReuse.SingleContextStereo, "SingleContextStereo stays false when neither culling nor shadow reuse is active");

        // 3. Enabled coordinator + reuse => SingleContextStereo defaults true, overridable by env=0.
        var reuseOn = new SrpCoordinatorConfig(true, true, true, true);
        assert(reuseOn.SingleContextStereo, "SingleContextStereo defaults true when coordinator + stereo reuse are enabled");

        var envOff = new SrpCoordinatorConfig(true, true, true, true, environment: new SrpEnvironment(k => k == SrpCoordinatorConfig.EnvSingleContextStereo ? "0" : null));
        assert(!envOff.SingleContextStereo, "UGEVR_SRP_SINGLE_CONTEXT_STEREO=0 disables SingleContextStereo");

        var envOn = new SrpCoordinatorConfig(true, true, true, false, singleContextStereo: false, environment: new SrpEnvironment(k => k == SrpCoordinatorConfig.EnvSingleContextStereo ? "1" : null));
        assert(envOn.SingleContextStereo, "UGEVR_SRP_SINGLE_CONTEXT_STEREO=1 overrides config false");

        // 4. Stacked URP fails closed in installer (never installs single-context or cull hooks).
        var urpAsset = new FakeUniversalRenderPipelineAsset();
        ResetGlobals(urpAsset);
        var backend = new ChainedSrpHookBackend();
        var stackedInstaller = SrpStereoReuseInstaller.TryInstall(
            Capabilities(urpAsset), reuseOn, stacked: true, hookBackendOverride: backend,
            urpPipelineTypeOverride: typeof(FakeUrp7Pipeline),
            scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext),
            cullingResultsTypeOverride: typeof(FakeCullingResults),
            cullingParametersTypeOverride: typeof(FakeScriptableCullingParameters),
            cameraTypeOverride: typeof(FakeCameraWithTryGet));
        assert(stackedInstaller == null && backend.ActivePatchCount == 0, "Stacked URP fails closed without installing single-context hooks");

        // 5. Custom SRP asset fails closed.
        var customAsset = new FakeCustomRenderPipelineAsset();
        ResetGlobals(customAsset);
        assert(SrpStereoReuseInstaller.TryInstall(Capabilities(urpAsset), reuseOn, false, hookBackendOverride: backend) == null &&
            backend.ActivePatchCount == 0, "A changed pipeline cannot install hooks from an earlier session snapshot");
        var customBridge = SrpSingleContextStereoBridge.TryInstall(
            customAsset, hookBackendOverride: backend,
            pipelineTypeOverride: typeof(FakeUrp7Pipeline),
            scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext));
        assert(customBridge == null && backend.ActivePatchCount == 0, "Custom SRP asset fails closed for single-context bridge");

        // 6. Duplicate install refused; non-matching camera / multi-camera / nested render / pipeline swap ignored.
        ResetGlobals(urpAsset);
        using (var bridge = SrpSingleContextStereoBridge.TryInstall(
            urpAsset, hookBackendOverride: backend,
            pipelineTypeOverride: typeof(FakeUrp7Pipeline),
            scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext)))
        {
            assert(bridge != null && bridge.IsValid && !bridge.UsesCameraList, "URP 7 single-context bridge installs on Camera[]");
            var dup = SrpSingleContextStereoBridge.TryInstall(
                urpAsset, hookBackendOverride: backend,
                pipelineTypeOverride: typeof(FakeUrp7Pipeline),
                scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext));
            assert(dup == null, "Duplicate single-context bridge install refused");

            var renderMethod = typeof(FakeUrp7Pipeline).GetMethod("Render");
            var eye0 = new Camera { name = "eye0" };
            var eye1 = new Camera { name = "eye1" };
            var other = new Camera { name = "other" };

            assert(!bridge.Arm(eye0, eye0), "Cannot arm with identical eye0 and eye1");
            assert(!bridge.Arm(null, eye1), "Cannot arm with null eye0");

            // Non-matching camera does not expand.
            assert(bridge.Arm(eye0, eye1), "Arm succeeds for distinct cameras");
            var cams = new[] { other };
            int seenCount = 0;
            backend.InvokeRenderArray(renderMethod, ref cams, arr => { seenCount = arr.Length; });
            assert(seenCount == 1 && !bridge.LastRenderExpanded && bridge.PairsExpanded == 0,
                "Non-matching camera passes through unexpanded");

            // Multi-camera desktop batch does not expand.
            assert(bridge.Arm(eye0, eye1), "Re-arm after non-matching render succeeds");
            cams = new[] { eye0, other };
            backend.InvokeRenderArray(renderMethod, ref cams, arr => { seenCount = arr.Length; });
            assert(seenCount == 2 && ReferenceEquals(cams[1], other) && !bridge.LastRenderExpanded,
                "Multi-camera desktop batch passes through untouched");

            // Nested Render does not expand.
            assert(bridge.Arm(eye0, eye1), "Arm for nested render test");
            var outerCams = new[] { other };
            int innerSeen = 0;
            backend.InvokeRenderArray(renderMethod, ref outerCams, _ =>
            {
                var innerCams = new[] { eye0 };
                backend.InvokeRenderArray(renderMethod, ref innerCams, innerArr => { innerSeen = innerArr.Length; });
            });
            assert(innerSeen == 1 && bridge.PairsExpanded == 0, "Nested Render call never expands");

            // Pipeline asset swap refuses arm & expansion.
            FakeGraphicsSettings.currentRenderPipeline = new FakeUniversalRenderPipelineAsset();
            assert(!bridge.Arm(eye0, eye1), "Pipeline swap refuses Arm");
            FakeGraphicsSettings.currentRenderPipeline = urpAsset;
        }
        assert(backend.ActivePatchCount == 0, "Single-context bridge unpatches cleanly on Dispose");
    }

    static class OpenXrCameraEvents
    {
        public static event Action<UnityEngine.Rendering.ScriptableRenderContext, Camera> beginCameraRendering;
        public static event Action<UnityEngine.Rendering.ScriptableRenderContext, Camera> endCameraRendering;
        public static void Begin(Camera camera) => beginCameraRendering?.Invoke(default, camera);
        public static void End(Camera camera) => endCameraRendering?.Invoke(default, camera);
    }

    struct OpenXrPair : ISingleContextEyePass
    {
        internal OpenXrSrpEyes Adapter;
        internal Camera Source, Left, Right;
        internal SrpSingleContextOutcome Outcome;
        internal int Attempts, SequentialDraws;
        public bool Current => Adapter.Current && Source.targetTexture == null && Source.nearClipPlane == 1 &&
            Source.farClipPlane == 2500 && Source.useOcclusionCulling;

        public SrpSingleContextOutcome TryRenderSingleContextPair(RenderTexture left, RenderTexture right, StereoFrameExecutor frame)
        {
            ++Attempts;
            return Outcome = Adapter.TryRenderSingleContextPair(Source, Left, Right, default, frame);
        }

        public bool Draw(int index, RenderTexture target, StereoFrameExecutor frame)
        {
            SequentialDraws |= 1 << index;
            Adapter.Draw(Source, index == 0 ? Left : Right, index, default, frame);
            return true;
        }

        public bool Run(SrpCoordinatorRuntimeHost host)
        {
            ++Time.frameCount;
            SequentialDraws = Attempts = 0;
            var left = Left.targetTexture;
            var right = Right.targetTexture;
            Adapter.BeginPair(left, right);
            using (var frame = new StereoFrameExecutor(host, Source, LeftPose, SymFrustum, RightPose, SymFrustum, true))
                return frame.ExecuteSingleContext(ref this, left, right);
        }
    }

    static Camera Predicted(float marker) => new Camera
    {
        nearClipPlane = 0.1f, farClipPlane = 100, rect = new Rect(0, 0, 1, 1),
        projectionMatrix = new Matrix4x4 { Marker = marker }, worldToCameraMatrix = new Matrix4x4 { Marker = marker + 10 },
        targetTexture = new RenderTexture { width = 128, height = 128 }
    };

    static void TestOpenXrSingleContext(Action<bool, string> assert)
    {
        var asset = new FakeUniversalRenderPipelineAsset();
        ResetGlobals(asset);
        var backend = new ChainedSrpHookBackend();
        var render = typeof(FakeUrp7Pipeline).GetMethod("Render");
        var single = typeof(FakeUrp7Pipeline).GetMethod("RenderSingleCamera", BindingFlags.Static | BindingFlags.NonPublic);
        var config = new SrpCoordinatorConfig(true, false, true, false, enableMsaaAndHdrGuard: true, singleContextStereo: true);
        using var installer = SrpStereoReuseInstaller.TryInstall(Capabilities(asset), config, false, hookBackendOverride: backend,
            urpPipelineTypeOverride: typeof(FakeUrp7Pipeline), scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext),
            cullingResultsTypeOverride: typeof(FakeCullingResults), cullingParametersTypeOverride: typeof(FakeScriptableCullingParameters),
            cameraTypeOverride: typeof(FakeCameraWithTryGet));
        using var host = SrpCoordinatorRuntimeHost.CreateForUnity(config, installer);
        using var adapter = new OpenXrSrpEyes(new UniversalCameraPass(typeof(FakeUniversalAdditionalCameraData).AssemblyQualifiedName,
            asset.GetType().FullName, typeof(OpenXrCameraEvents)));
        var cull = (UrpCullCallInterceptor<FakeScriptableRenderContext, FakeScriptableCullingParameters, FakeCullingResults>.CullDelegate)
            backend.Get(single).CullInterceptor;
        var source = new Camera { useOcclusionCulling = true, AttachedComponents = new Component[] { new FakeUniversalAdditionalCameraData() } };
        var pair = new OpenXrPair { Adapter = adapter, Source = source, Left = Predicted(3), Right = Predicted(4) };
        var normal = new[] { source };
        var unexpanded = new[] { source, new Camera() };
        int renders = 0;
        bool fallback = false, corrupt = false;
        Camera privateRight = null;
        Action<Camera[]> body = batch =>
        {
            var ctx = default(FakeScriptableRenderContext);
            var cp = FakeScriptableCullingParameters.From(batch[0]);
            int count = ReferenceEquals(batch, unexpanded) ? 1 : batch.Length;
            if (count == 2) privateRight = batch[1];
            for (int i = 0; i < count; ++i)
            {
                var cam = batch[i];
                backend.EnterSingleCamera(single, cam);
                OpenXrCameraEvents.Begin(cam);
                cull(ref ctx, ref cp);
                if (corrupt && i == 0) batch[1].nearClipPlane = 3;
                OpenXrCameraEvents.End(cam);
                if (corrupt && i == 0) batch[1].nearClipPlane = 0.1f;
                backend.ExitSingleCamera(single);
            }
        };
        source.RenderAction = () =>
        {
            ++renders;
            var input = fallback && source.targetTexture == pair.Left.targetTexture ? unexpanded : normal;
            backend.InvokeRenderArray(render, ref input, body);
        };
        assert(pair.Run(host) && pair.Outcome == SrpSingleContextOutcome.CompletedBothEyes && renders == 1 &&
            pair.SequentialDraws == 0 && FakeScriptableRenderContext.NativeCullCalls == 1 && pair.Current,
            $"OpenXR predicted URP views complete in one render and restore desktop camera ({pair.Outcome}, renders={renders}, culls={FakeScriptableRenderContext.NativeCullCalls}, targets={host.LastMsaaHdrStatus})");
        var firstRight = privateRight;
        assert(firstRight && firstRight != pair.Right && firstRight.targetTexture == null && !firstRight.enabled,
            "The borrowed camera session releases its private right target after success");
        fallback = true;
        assert(pair.Run(host) && pair.Outcome == SrpSingleContextOutcome.LeftEyeOnlyFallback && renders == 3 &&
            pair.SequentialDraws == 2 && pair.Current, "OpenXR unexpanded render redraws only Eye 1");
        fallback = false;
        corrupt = true;
        assert(!pair.Run(host) && pair.Outcome == SrpSingleContextOutcome.FailedMidPair && renders == 4 &&
            pair.SequentialDraws == 0 && pair.Current, "OpenXR refuses transient pre-Eye-1 clip corruption without submitting or retrying");
        assert(ReferenceEquals(firstRight, privateRight) && privateRight.targetTexture == null &&
            UnityValue.Same(privateRight.rect, new Rect(0, 0, 1, 1)),
            "A failed pair releases the reused private target and viewport before retry");
        corrupt = false;
        pair.Right.targetTexture.width = 64;
        assert(!pair.Run(host) && pair.Attempts == 0 && renders == 4, "OpenXR rejects target parity before single-context rendering");
        pair.Right.targetTexture.width = 128;
        for (int i = 0; i < 5; ++i) pair.Run(host);
        NoAllocations.OnCurrentThread(assert, 500, _ =>
        {
            if (!pair.Run(host) || pair.Outcome != SrpSingleContextOutcome.CompletedBothEyes)
                throw new Exception("OpenXR failed to recover after invalid pair");
        });
    }

    static void TestUrpArraySingleContextCullHit(Action<bool, string> assert)
    {
        var asset = new FakeUniversalRenderPipelineAsset();
        ResetGlobals(asset);
        var backend = new ChainedSrpHookBackend();
        var renderMethod = typeof(FakeUrp7Pipeline).GetMethod("Render");
        var renderSingle = typeof(FakeUrp7Pipeline).GetMethod("RenderSingleCamera", BindingFlags.Static | BindingFlags.NonPublic);

        var config = new SrpCoordinatorConfig(true, false, true, false);
        using (var installer = SrpStereoReuseInstaller.TryInstall(
            Capabilities(asset), config, stacked: false, hookBackendOverride: backend,
            urpPipelineTypeOverride: typeof(FakeUrp7Pipeline),
            scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext),
            cullingResultsTypeOverride: typeof(FakeCullingResults),
            cullingParametersTypeOverride: typeof(FakeScriptableCullingParameters),
            cameraTypeOverride: typeof(FakeCameraWithTryGet)))
        {
            assert(installer != null && installer.CullInstalled && installer.SingleContextInstalled,
                "URP 7 installer installs both cull bridge and single-context bridge");
            var urpCull = installer.CullBridge as UrpCullResultsBridge;
            var scBridge = installer.SingleContextBridge;
            assert(urpCull != null && scBridge != null && !scBridge.UsesCameraList, "URP 7 uses Camera[] overload");

            var cullDel = (UrpCullCallInterceptor<FakeScriptableRenderContext, FakeScriptableCullingParameters, FakeCullingResults>.CullDelegate)
                backend.Get(renderSingle).CullInterceptor;
            assert(cullDel != null, "URP cull interceptor bound");

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                config, CreateFakeTargets(), rightEyeCullConsumer: urpCull))
            using (var session = SrpSingleContextEyeSession.TryCreate(typeof(FakeSrpRenderPipelineManager)))
            {
                assert(session != null && session.IsValid, "Single-context session created");

                var eye0 = new Camera { name = "URP_Eye0", cullingMask = 0x7F, useOcclusionCulling = false };
                var eye1 = new Camera { name = "URP_Eye1", cullingMask = 0x7F, useOcclusionCulling = false };
                eye1.cullingMatrix = RightEyeMatrix();
                var events = new List<string>();
                int eye0CullId = 0, eye1CullId = 0;

                using (var pair = host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    assert(pair.Active, "Pair lease active");
                    var outcome = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () =>
                        {
                            var cams = new[] { eye0 };
                            backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                            {
                                assert(batch.Length == 2 && ReferenceEquals(batch[0], eye0) && ReferenceEquals(batch[1], eye1),
                                    "URP 7 Render expanded [eye0] to [eye0, eye1]");
                                var ctx = default(FakeScriptableRenderContext);
                                FakeSrpRenderPipelineManager.RaiseBeginFrame(ctx, batch);
                                for (int i = 0; i < batch.Length; ++i)
                                {
                                    var cam = batch[i];
                                    backend.EnterSingleCamera(renderSingle, cam);
                                    try
                                    {
                                        FakeSrpRenderPipelineManager.RaiseBeginCamera(ctx, cam);
                                        var cp = FakeScriptableCullingParameters.From(batch[i]);
                                        var res = cullDel(ref ctx, ref cp);
                                        if (i == 0) eye0CullId = res.Id;
                                        else eye1CullId = res.Id;
                                        FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, cam);
                                    }
                                    finally { backend.ExitSingleCamera(renderSingle); }
                                }
                                FakeSrpRenderPipelineManager.RaiseEndFrame(ctx, batch);
                            });
                        },
                        onEyeBegin: (idx, cam) => events.Add("begin_" + idx),
                        onEye0End: () => events.Add("periph0_close"),
                        onEye1Begin: () => events.Add("periph1_open"),
                        onEye1End: () => events.Add("periph1_close"),
                        onBeforeArmEye0: () => events.Add("periph0_open"));

                    assert(outcome == SrpSingleContextOutcome.CompletedBothEyes, "URP 7 single-context pair completed both eyes");
                }

                assert(FakeScriptableRenderContext.NativeCullCalls == 1,
                    "URP 7 native context.Cull invoked ONCE instead of twice (actual=" + FakeScriptableRenderContext.NativeCullCalls + ")");
                assert(eye0CullId != 0 && eye1CullId == eye0CullId, "URP 7 Eye 1 received Eye 0's exact live CullingResults");
                assert(urpCull.CullCallsSkipped == 1 && urpCull.CrossContextRefusals == 0,
                    "URP 7 cull bridge skipped Eye 1 cull with zero cross-context refusals");
                assert(scBridge.PairsExpanded == 1 && scBridge.PairsCompleted == 1 && scBridge.Fallbacks == 0,
                    "URP 7 single-context bridge telemetry matches");

                SrpCoordinatorDiagnostics diag;
                assert(host.TryReadDiagnostics(out diag), "Read URP 7 diagnostics");
                assert(diag.SharedCullHits == 1 && diag.SharedCullFallbacks == 0 &&
                       diag.CullHandoffsCaptured == 1 && diag.CullHandoffsApplied == 1,
                    "URP 7 coordinator diagnostics record cullHits=1, cullFallbacks=0");

                string seq = string.Join(",", events.ToArray());
                assert(seq == "periph0_open,begin_0,periph0_close,periph1_open,begin_1,periph1_close",
                    "URP 7 peripheral lifecycle cleanly paired across Eye 0 -> Eye 1: " + seq);
                assert(!urpCull.IsInRenderContext && !urpCull.IsRightEyeBound, "URP 7 render context closed after Render");

                // Regression (R2 P1 #1): procedural RenderSingleCamera(probeData) bypassing RenderPipelineManager
                // events MUST NOT overwrite Eye 0's capture OR steal Eye 1's armed culling results.
                ++Time.frameCount;
                var procProbe = new Camera { name = "ProceduralProbe", cullingMask = 0x7F };
                int nativeBeforeProc = FakeScriptableRenderContext.NativeCullCalls;
                long skipsBeforeProc = urpCull.CullCallsSkipped;
                int procEye0Id = 0, procProbeId = 0, procEye1Id = 0;
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var procOutcome = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () =>
                        {
                            var cams = new[] { eye0 };
                            backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                            {
                                var ctx = default(FakeScriptableRenderContext);
                                // Eye 0 renders normally
                                backend.EnterSingleCamera(renderSingle, batch[0]);
                                try
                                {
                                    FakeSrpRenderPipelineManager.RaiseBeginCamera(ctx, batch[0]);
                                    var cp0 = FakeScriptableCullingParameters.From(batch[0]);
                                    procEye0Id = cullDel(ref ctx, ref cp0).Id;
                                    FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                                }
                                finally { backend.ExitSingleCamera(renderSingle); }

                                // Procedural RenderSingleCamera runs right after Eye 0 EndCameraRendering
                                // (while RightEyeBound is armed!) WITHOUT raising BeginCameraRendering!
                                backend.EnterSingleCamera(renderSingle, procProbe);
                                try
                                {
                                    var cpP = new FakeScriptableCullingParameters { Stamp = 99 };
                                    procProbeId = cullDel(ref ctx, ref cpP).Id;
                                }
                                finally { backend.ExitSingleCamera(renderSingle); }

                                // Eye 1 must now run native context.Cull because procedural probe disarmed reuse.
                                backend.EnterSingleCamera(renderSingle, batch[1]);
                                try
                                {
                                    FakeSrpRenderPipelineManager.RaiseBeginCamera(ctx, batch[1]);
                                    var cp1 = FakeScriptableCullingParameters.From(batch[1]);
                                    procEye1Id = cullDel(ref ctx, ref cp1).Id;
                                    FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[1]);
                                }
                                finally { backend.ExitSingleCamera(renderSingle); }
                            });
                        });
                    SrpCoordinatorDiagnostics diagAfterProc;
                    host.TryReadDiagnostics(out diagAfterProc);
                    assert(procOutcome == SrpSingleContextOutcome.CompletedBothEyes &&
                           urpCull.CullCallsSkipped == skipsBeforeProc &&
                           FakeScriptableRenderContext.NativeCullCalls == nativeBeforeProc + 3 &&
                           procProbeId != procEye0Id && procEye1Id != procEye0Id &&
                           diagAfterProc.SharedCullHits == diag.SharedCullHits,
                        "URP procedural RenderSingleCamera without camera events cannot steal Eye 1 cull, disarms reuse, and reverts SharedCullHits");
                }

                // Regression (R3 P1 #4 + P2): Eye 1 BeginCameraRendering callback mutating cullingMask or enabling
                // useOcclusionCulling AFTER Eye 1 was bound at Eye 0's end MUST disarm TryReuse, run native cull,
                // and revert SharedCullHits cleanly.
                foreach (bool nativeOnly in new[] { false, true })
                {
                    ++Time.frameCount;
                    SrpCoordinatorDiagnostics diagBeforeMut;
                    host.TryReadDiagnostics(out diagBeforeMut);
                    int nativeBeforeMut = FakeScriptableRenderContext.NativeCullCalls;
                    long skipsBeforeMut = urpCull.CullCallsSkipped;
                    int mutEye0Id = 0, mutEye1Id = 0;
                    using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                    {
                        var mutOutcome = session.Execute(
                            host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                            renderEye0: () =>
                            {
                                var cams = new[] { eye0 };
                                backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                                {
                                    var ctx = default(FakeScriptableRenderContext);
                                    backend.EnterSingleCamera(renderSingle, batch[0]);
                                    try
                                    {
                                        FakeSrpRenderPipelineManager.RaiseBeginCamera(ctx, batch[0]);
                                        var cp0 = FakeScriptableCullingParameters.From(batch[0]);
                                        mutEye0Id = cullDel(ref ctx, ref cp0).Id;
                                        FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                                    }
                                    finally { backend.ExitSingleCamera(renderSingle); }

                                    backend.EnterSingleCamera(renderSingle, batch[1]);
                                    try
                                    {
                                        FakeSrpRenderPipelineManager.RaiseBeginCamera(ctx, batch[1]);
                                        if (!nativeOnly) batch[1].cullingMask = 0x1F;
                                        var cp1 = FakeScriptableCullingParameters.From(batch[1]);
                                        if (nativeOnly) ++cp1.maximumVisibleLights;
                                        mutEye1Id = cullDel(ref ctx, ref cp1).Id;
                                        FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[1]);
                                    }
                                    finally
                                    {
                                        batch[1].cullingMask = 0x7F;
                                        backend.ExitSingleCamera(renderSingle);
                                    }
                                });
                            });
                        SrpCoordinatorDiagnostics diagAfterMut;
                        host.TryReadDiagnostics(out diagAfterMut);
                        assert(mutOutcome == SrpSingleContextOutcome.CompletedBothEyes &&
                               urpCull.CullCallsSkipped == skipsBeforeMut &&
                               FakeScriptableRenderContext.NativeCullCalls == nativeBeforeMut + 2 &&
                               mutEye1Id != mutEye0Id &&
                               (!nativeOnly || diagAfterMut.RightCullFallback == "native_light_limit") &&
                               diagAfterMut.SharedCullHits == diagBeforeMut.SharedCullHits,
                            "Eye 1 camera or native parameter mutation disarms TryReuse, runs native cull, and reverts SharedCullHits");
                    }
                }

                // Regression (R4 P1 #3): Both eyes enabling useOcclusionCulling in begin-render callbacks
                // after a camera-disabled pair was planned must still disarm TryReuse.
                ++Time.frameCount;
                SrpCoordinatorDiagnostics diagBeforeOcc;
                host.TryReadDiagnostics(out diagBeforeOcc);
                int nativeBeforeOcc = FakeScriptableRenderContext.NativeCullCalls;
                long skipsBeforeOcc = urpCull.CullCallsSkipped;
                int occEye0Id = 0, occEye1Id = 0;
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, false))
                {
                    var occOutcome = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, false,
                        renderEye0: () =>
                        {
                            var cams = new[] { eye0 };
                            backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                            {
                                var ctx = default(FakeScriptableRenderContext);
                                backend.EnterSingleCamera(renderSingle, batch[0]);
                                try
                                {
                                    FakeSrpRenderPipelineManager.RaiseBeginCamera(ctx, batch[0]);
                                    batch[0].useOcclusionCulling = true;
                                    var cp0 = FakeScriptableCullingParameters.From(batch[0]);
                                    occEye0Id = cullDel(ref ctx, ref cp0).Id;
                                    FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                                }
                                finally
                                {
                                    batch[0].useOcclusionCulling = false;
                                    backend.ExitSingleCamera(renderSingle);
                                }

                                backend.EnterSingleCamera(renderSingle, batch[1]);
                                try
                                {
                                    FakeSrpRenderPipelineManager.RaiseBeginCamera(ctx, batch[1]);
                                    batch[1].useOcclusionCulling = true;
                                    var cp1 = FakeScriptableCullingParameters.From(batch[1]);
                                    occEye1Id = cullDel(ref ctx, ref cp1).Id;
                                    FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[1]);
                                }
                                finally
                                {
                                    batch[1].useOcclusionCulling = false;
                                    backend.ExitSingleCamera(renderSingle);
                                }
                            });
                        });
                    SrpCoordinatorDiagnostics diagAfterOcc;
                    host.TryReadDiagnostics(out diagAfterOcc);
                    assert(occOutcome == SrpSingleContextOutcome.CompletedBothEyes &&
                           urpCull.CullCallsSkipped == skipsBeforeOcc &&
                           FakeScriptableRenderContext.NativeCullCalls == nativeBeforeOcc + 2 &&
                           occEye1Id != occEye0Id &&
                           diagAfterOcc.SharedCullHits == diagBeforeOcc.SharedCullHits,
                        "Both eyes enabling occlusion in callbacks rejects shared cull reuse even when disableOcclusion=false");
                }

                // Regression (R4 P1 #4): Temporary target redirection during Eye 1 render restored before return
                // MUST be detected at callback time and return FailedMidPair.
                ++Time.frameCount;
                var tempRt = new RenderTexture { width = 64, height = 64 };
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var redirectOutcome = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () =>
                        {
                            var cams = new[] { eye0 };
                            backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                            {
                                var ctx = default(FakeScriptableRenderContext);
                                backend.EnterSingleCamera(renderSingle, batch[0]);
                                try
                                {
                                    FakeSrpRenderPipelineManager.RaiseBeginCamera(ctx, batch[0]);
                                    var cp0 = FakeScriptableCullingParameters.From(batch[0]);
                                    cullDel(ref ctx, ref cp0);
                                    FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                                }
                                finally { backend.ExitSingleCamera(renderSingle); }

                                backend.EnterSingleCamera(renderSingle, batch[1]);
                                var origRt = batch[1].targetTexture;
                                try
                                {
                                    batch[1].targetTexture = tempRt;
                                    FakeSrpRenderPipelineManager.RaiseBeginCamera(ctx, batch[1]);
                                    var cp1 = FakeScriptableCullingParameters.From(batch[1]);
                                    cullDel(ref ctx, ref cp1);
                                    FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[1]);
                                }
                                finally
                                {
                                    batch[1].targetTexture = origRt;
                                    backend.ExitSingleCamera(renderSingle);
                                }
                            });
                        });
                    assert(redirectOutcome == SrpSingleContextOutcome.FailedMidPair,
                        "Temporary Eye 1 targetTexture redirection restored before return is caught at callback time");
                }

                // Regression (R4 P2 #1): Exception thrown after right-eye reuse binding but before TryReuse
                // consumption MUST reconcile SharedCullHits in exception-safe finally.
                ++Time.frameCount;
                SrpCoordinatorDiagnostics diagBeforeEx;
                host.TryReadDiagnostics(out diagBeforeEx);
                bool caughtEx = false;
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    try
                    {
                        session.Execute(
                            host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                            renderEye0: () =>
                            {
                                var cams = new[] { eye0 };
                                backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                                {
                                    var ctx = default(FakeScriptableRenderContext);
                                    backend.EnterSingleCamera(renderSingle, batch[0]);
                                    try
                                    {
                                        FakeSrpRenderPipelineManager.RaiseBeginCamera(ctx, batch[0]);
                                        var cp0 = FakeScriptableCullingParameters.From(batch[0]);
                                        cullDel(ref ctx, ref cp0);
                                        FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                                    }
                                    finally { backend.ExitSingleCamera(renderSingle); }

                                    throw new InvalidOperationException("Simulated URP failure before Eye 1 cull");
                                });
                            });
                    }
                    catch (InvalidOperationException) { caughtEx = true; }
                    SrpCoordinatorDiagnostics diagAfterEx;
                    host.TryReadDiagnostics(out diagAfterEx);
                    assert(caughtEx && diagAfterEx.SharedCullHits == diagBeforeEx.SharedCullHits,
                        "Exception after Eye 1 cull binding but before consumption reverts SharedCullHits");
                }

                // Regression (R3 P1 #1): shadow-only host without a cull notifier declines single-context (NotAttempted).
                using (var noCullHost = SrpCoordinatorRuntimeHost.CreateForTargets(config, CreateFakeTargets()))
                using (noCullHost.BeginPair(++Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var noCullRes = session.Execute(
                        noCullHost, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () => { });
                    assert(noCullRes == SrpSingleContextOutcome.NotAttempted,
                        "Single-context session declines execution when no cull bridge notifier is present");
                }
            }
        }
    }

    static void TestUrpListSingleContextCullHit(Action<bool, string> assert)
    {
        var asset = new FakeUniversalRenderPipelineAsset();
        ResetGlobals(asset);
        var backend = new ChainedSrpHookBackend();
        var renderListMethod = typeof(FakeUrp14Pipeline).GetMethod("Render", new[] { typeof(FakeScriptableRenderContext), typeof(List<Camera>) });
        var renderSingle = typeof(FakeUrp14Pipeline).GetMethod("RenderSingleCamera", BindingFlags.Static | BindingFlags.NonPublic);

        var config = new SrpCoordinatorConfig(true, false, true, false);
        using (var installer = SrpStereoReuseInstaller.TryInstall(
            Capabilities(asset), config, stacked: false, hookBackendOverride: backend,
            urpPipelineTypeOverride: typeof(FakeUrp14Pipeline),
            scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext),
            cullingResultsTypeOverride: typeof(FakeCullingResults),
            cullingParametersTypeOverride: typeof(FakeScriptableCullingParameters),
            cameraTypeOverride: typeof(FakeCameraWithTryGet)))
        {
            assert(installer != null && installer.CullInstalled && installer.SingleContextInstalled,
                "URP 14 installer installs cull + single-context bridges");
            var urpCull = installer.CullBridge as UrpCullResultsBridge;
            var scBridge = installer.SingleContextBridge;
            assert(scBridge.UsesCameraList, "URP 14 prefers Render(ctx, List<Camera>) over Camera[]");

            var cullDel = (UrpCullCallInterceptor<FakeScriptableRenderContext, FakeScriptableCullingParameters, FakeCullingResults>.CullDelegate)
                backend.Get(renderSingle).CullInterceptor;

            using (var host = SrpCoordinatorRuntimeHost.CreateForTargets(
                config, CreateFakeTargets(), rightEyeCullConsumer: urpCull))
            using (var session = SrpSingleContextEyeSession.TryCreate(typeof(FakeSrpRenderPipelineManager)))
            {
                var eye0 = new Camera { name = "URP14_Eye0", cullingMask = 0xFF, useOcclusionCulling = false };
                var eye1 = new Camera { name = "URP14_Eye1", cullingMask = 0xFF, useOcclusionCulling = false };
                eye1.cullingMatrix = RightEyeMatrix();
                var unityScratchList = new List<Camera>(1);

                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var outcome = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () =>
                        {
                            unityScratchList.Clear();
                            unityScratchList.Add(eye0);
                            var arg = unityScratchList;
                            backend.InvokeRenderList(renderListMethod, ref arg, batch =>
                            {
                                assert(batch.Count == 2 && ReferenceEquals(batch[0], eye0) && ReferenceEquals(batch[1], eye1),
                                    "URP 14 List<Camera> expanded to [eye0, eye1]");
                                assert(unityScratchList.Count == 1, "Unity's static s_Cameras list is not mutated by ref swap");
                                var ctx = default(FakeScriptableRenderContext);
                                for (int i = 0; i < batch.Count; ++i)
                                {
                                    backend.EnterSingleCamera(renderSingle, batch[i]);
                                    try
                                    {
                                        FakeSrpRenderPipelineManager.RaiseBeginCamera(ctx, batch[i]);
                                        var cp = FakeScriptableCullingParameters.From(batch[i]);
                                        cullDel(ref ctx, ref cp);
                                        FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[i]);
                                    }
                                    finally { backend.ExitSingleCamera(renderSingle); }
                                }
                            });
                        });
                    assert(outcome == SrpSingleContextOutcome.CompletedBothEyes, "URP 14 List<Camera> pair completed");
                }

                SrpCoordinatorDiagnostics diag;
                host.TryReadDiagnostics(out diag);
                assert(FakeScriptableRenderContext.NativeCullCalls == 1 && urpCull.CullCallsSkipped == 1 && diag.SharedCullHits == 1,
                    "URP 14 List<Camera> skipped Eye 1 cull and recorded cullHits=1");
            }
        }
    }

    static void TestHdrp7TwoPhaseArraySingleContextCullHit(Action<bool, string> assert)
    {
        var copy = (HdrpCopyResults<Legacy.Results>)HdrpCullResultsBridge.CompileCullResultsCopier(typeof(Legacy.Results));
        var src = new Legacy.Results { cullingResults = new FakeCullingResults { Id = 1 }, decalCullResults = new Legacy.DecalSystem.CullResult() };
        var dst = new Legacy.Results { decalCullResults = new Legacy.DecalSystem.CullResult() };
        src.decalCullResults[1].m_ResultIndices = new[] { 123 };
        src.decalCullResults[1].m_NumResults = 1;
        copy(src, ref dst);
        src.decalCullResults[1].m_ResultIndices[0] = 0;
        src.decalCullResults.Clear();
        assert(dst.cullingResults.Id == 1 && dst.decalCullResults[1].m_ResultIndices[0] == 123,
            "HDRP 7 struct copy preserves independent decal sets without a total count field");

        var asset = new FakeHDRenderPipelineAsset();
        ResetGlobals(asset);
        var backend = new ChainedSrpHookBackend();
        var renderMethod = typeof(FakeHdrp7Pipeline).GetMethod("Render");

        var config = new SrpCoordinatorConfig(true, false, true, false);
        using (var installer = SrpStereoReuseInstaller.TryInstall(
            Capabilities(asset), config, stacked: false, hookBackendOverride: backend,
            hdrpPipelineTypeOverride: typeof(FakeHdrp7Pipeline),
            hdrpCameraTypeOverride: typeof(FakeHdCamera),
            scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext)))
        {
            assert(installer != null && installer.CullInstalled && installer.SingleContextInstalled,
                "HDRP 7 installer installs cull + single-context bridges");
            using (var independent = SrpCoordinatorRuntimeHost.CreateForUnity(config))
                assert(!independent.CullBridgeReady && !independent.SingleContextStereoReady,
                    "A coordinator cannot inherit hooks from another session");
            using (var owner = SrpCoordinatorRuntimeHost.CreateForUnity(config, installer))
            {
                var camera = new Camera();
                var first = SrpPairFixture.BeginFrame(owner, camera);
                var stale = first;
                first.Dispose();
                using var next = SrpPairFixture.BeginFrame(owner, camera);
                assert(next.SingleContextReady && stale.Host == null && !stale.SingleContextReady,
                    "A copied executor cannot use the next pair's installed hooks");
            }
            var hdrpCull = installer.CullBridge as HdrpCullResultsBridge;
            var scBridge = installer.SingleContextBridge;
            assert(hdrpCull != null && scBridge != null && !scBridge.UsesCameraList, "HDRP 7 uses Camera[] overload");

            var tryCullDel = (HdrpTryCullInterceptor<FakeHdCamera, FakeScriptableRenderContext, FakeSkyManager,
                FakeScriptableCullingParameters, FakeHDRenderPipelineAsset, FakeHdrp7CullingResults>.TryCullDelegate)
                backend.Get(renderMethod).CullInterceptor;
            assert(tryCullDel != null, "HDRP 7 TryCull interceptor bound");

            using (var session = SrpSingleContextEyeSession.TryCreate(typeof(FakeSrpRenderPipelineManager)))
            using (var injectorHost = SrpCoordinatorRuntimeHost.CreateForUnity(config, installer))
            {
                var eye0 = new Camera { name = "HDRP7_Eye0", cullingMask = 0x3F, useOcclusionCulling = false };
                var eye1 = new Camera { name = "HDRP7_Eye1", cullingMask = 0x3F, useOcclusionCulling = false };
                var hd0 = new FakeHdCamera { camera = eye0 };
                var hd1 = new FakeHdCamera { camera = eye1 };
                var sky = new FakeSkyManager();

                assert(injectorHost != null && injectorHost.CullBridgeReady && injectorHost.SingleContextStereoReady,
                    "CreateForUnity exposes CullBridgeReady and SingleContextStereoReady");

                var res0 = default(FakeHdrp7CullingResults);
                var res1 = default(FakeHdrp7CullingResults);
                eye1.cullingMatrix = RightEyeMatrix();
                bool changeShadowDistance = false;
                void RenderPair()
                {
                    var cams = new[] { eye0 };
                    backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                    {
                        assert(batch.Length == 2, "HDRP 7 expanded [eye0] to [eye0, eye1]");
                        var ctx = default(FakeScriptableRenderContext);
                        var cp = FakeScriptableCullingParameters.From(batch[0]);

                        // HDRP Phase 1: Cull ALL cameras back-to-back BEFORE Phase 2 executes.
                        bool ok0 = tryCullDel(batch[0], hd0, ctx, sky, cp, asset, ref res0);
                        cp = FakeScriptableCullingParameters.From(batch[1]);
                        if (changeShadowDistance) ++cp.shadowDistance;
                        bool ok1 = tryCullDel(batch[1], hd1, ctx, sky, cp, asset, ref res1);
                        assert(ok0 && ok1, "Both HDRP 7 TryCull calls succeeded");

                        // HDRP Phase 2: ExecuteRenderRequest(eye0) -> EndCameraRendering(eye0) -> Execute(eye1) -> End(eye1)
                        FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                        FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[1]);
                    });
                }

                using (injectorHost.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var outcome = session.Execute(
                        injectorHost, injectorHost.SingleContextBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: RenderPair);
                    assert(outcome == SrpSingleContextOutcome.CompletedBothEyes, "HDRP 7 two-phase single-context pair completed");
                }

                assert(FakeHdrp7Pipeline.NativeTryCullCalls == 1 && FakeScriptableRenderContext.NativeCullCalls == 1,
                    "HDRP 7 Phase 1 skipped native TryCull on Eye 1 (nativeTryCull=" + FakeHdrp7Pipeline.NativeTryCullCalls + ")");
                assert(res0.cullingResults.Id != 0 && res1.cullingResults.Id == res0.cullingResults.Id,
                    "HDRP 7 Eye 1 received Eye 0's live CullingResults");
                assert(sky.UpdateSkyCalls == 1 && ReferenceEquals(sky.LastSkyCamera, eye1),
                    "HDRP 7 UpdateCurrentSkySettings ran for Eye 1");
                assert(hdrpCull.CullCallsSkipped == 1 && hdrpCull.CrossContextRefusals == 0,
                    "HDRP 7 cull bridge skipped Eye 1 with zero cross-context refusals");

                SrpCoordinatorDiagnostics diag;
                injectorHost.TryReadDiagnostics(out diag);
                assert(diag.SharedCullHits == 1 && diag.SharedCullFallbacks == 0,
                    "HDRP 7 two-phase handoff records exact cullHits=1 (no double-count), actual=" + diag.SharedCullHits);

                changeShadowDistance = true;
                using (injectorHost.BeginPair(++Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var outcome = session.Execute(injectorHost, injectorHost.SingleContextBridge,
                        eye0, eye1, Time.frameCount, 0f, 0, false, true, RenderPair);
                    injectorHost.TryReadDiagnostics(out diag);
                    assert(outcome == SrpSingleContextOutcome.CompletedBothEyes &&
                        FakeHdrp7Pipeline.NativeTryCullCalls == 3 && FakeScriptableRenderContext.NativeCullCalls == 3 &&
                        res0.cullingResults.Id != res1.cullingResults.Id && diag.SharedCullHits == 1 &&
                        diag.RightCullFallback == "native_shadow_distance",
                        "HDRP invokes native TryCull for a longer Eye 1 shadow distance");
                }
            }
        }
    }

    static void TestHdrp14TwoPhaseListSingleContextAndDecalBoundary(Action<bool, string> assert)
    {
        // Part A: Compatible HDRP 14 List<Camera> class HDCullingResults (deep-copy probe list without aliasing).
        var asset = new FakeHDRenderPipelineAsset();
        ResetGlobals(asset);
        var backend = new ChainedSrpHookBackend();
        var renderListMethod = typeof(FakeHdrp14CleanPipeline).GetMethod("Render", new[] { typeof(FakeScriptableRenderContext), typeof(List<Camera>) });
        var prepMethod = typeof(FakeHdrp14CleanPipeline).GetMethod("PrepareAndCullCamera", BindingFlags.Instance | BindingFlags.NonPublic);

        var config = new SrpCoordinatorConfig(true, false, true, false);
        using (var installer = SrpStereoReuseInstaller.TryInstall(
            Capabilities(asset), config, stacked: false, hookBackendOverride: backend,
            hdrpPipelineTypeOverride: typeof(FakeHdrp14CleanPipeline),
            hdrpCameraTypeOverride: typeof(FakeHdCamera),
            scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext)))
        {
            assert(installer != null && installer.CullInstalled && installer.SingleContextInstalled,
                "HDRP 14 clean installer installs cull + single-context bridges");
            var hdrpCull = installer.CullBridge as HdrpCullResultsBridge;
            assert(backend.Get(prepMethod)?.CullInterceptor != null && installer.SingleContextBridge.UsesCameraList,
                "HDRP 14 binds List<Camera> Render and PrepareAndCullCamera TryCull caller");

            var tryCullDel = (HdrpTryCullInterceptor<FakeHdCamera, FakeScriptableRenderContext, FakeSkyManager,
                FakeScriptableCullingParameters, FakeHDRenderPipelineAsset, FakeHdrp14CleanCullingResults>.TryCullDelegate)
                backend.Get(prepMethod).CullInterceptor;

            using (var host = SrpCoordinatorRuntimeHost.CreateForUnity(config, installer))
            using (var session = SrpSingleContextEyeSession.TryCreate(typeof(FakeSrpRenderPipelineManager)))
            {
                var eye0 = new Camera { name = "HDRP14_Eye0", cullingMask = 0xFF, useOcclusionCulling = false };
                var eye1 = new Camera { name = "HDRP14_Eye1", cullingMask = 0xFF, useOcclusionCulling = false };
                var hd0 = new FakeHdCamera { camera = eye0 };
                var hd1 = new FakeHdCamera { camera = eye1 };
                var sky = new FakeSkyManager();
                var pool0 = new FakeHdrp14CleanCullingResults();
                var pool1 = new FakeHdrp14CleanCullingResults();
                var scratchList = new List<Camera>(1);

                int externalEye0Begins = 0, externalEye1Begins = 0;
                Action<FakeScriptableRenderContext, Camera> externalBegin = (c, cam) =>
                {
                    if (ReferenceEquals(cam, eye0)) ++externalEye0Begins;
                    else if (ReferenceEquals(cam, eye1)) ++externalEye1Begins;
                };
                FakeSrpRenderPipelineManager.beginCameraRendering += externalBegin;
                try
                {
                    using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                    {
                        var outcome = session.Execute(
                            host, host.SingleContextBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                            renderEye0: () =>
                            {
                                scratchList.Clear();
                                scratchList.Add(eye0);
                                var arg = scratchList;
                                backend.InvokeRenderList(renderListMethod, ref arg, batch =>
                                {
                                    assert(batch.Count == 2, "HDRP 14 List<Camera> expanded to 2");
                                    var ctx = default(FakeScriptableRenderContext);
                                    var cp = FakeScriptableCullingParameters.From(batch[0]);
                                    tryCullDel(batch[0], hd0, ctx, sky, cp, asset, ref pool0);
                                    tryCullDel(batch[1], hd1, ctx, sky, cp, asset, ref pool1);
                                    FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                                    FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[1]);
                                });
                            });
                        assert(outcome == SrpSingleContextOutcome.CompletedBothEyes, "HDRP 14 clean single-context pair completed");
                    }
                    assert(externalEye0Begins == 1 && externalEye1Begins == 1,
                        "HDRP 14 cull reuse preserves balanced BeginCameraRendering for external subscribers on both eyes");
                }
                finally { FakeSrpRenderPipelineManager.beginCameraRendering -= externalBegin; }

                assert(FakeHdrp14CleanPipeline.NativeTryCullCalls == 1 && hdrpCull.CullCallsSkipped == 1,
                    "HDRP 14 skipped native TryCull on Eye 1");
                assert(pool1.cullingResults.Id == pool0.cullingResults.Id, "HDRP 14 Eye 1 copied CullingResults");
                assert(!ReferenceEquals(pool0, pool1) &&
                       !ReferenceEquals(pool0.hdProbeCullingResults, pool1.hdProbeCullingResults) &&
                       !ReferenceEquals(pool0.hdProbeCullingResults.m_VisibleProbes, pool1.hdProbeCullingResults.m_VisibleProbes) &&
                       pool1.hdProbeCullingResults.m_VisibleProbes.Count == 2 &&
                       pool1.hdProbeCullingResults.m_VisibleProbes[0] == 42,
                    "HDRP 14 deep-copied pooled probe list into Eye 1's own container without aliasing");

                var left = pool0.decalCullResults;
                var right = pool1.decalCullResults;
                assert(!ReferenceEquals(left, right) && !ReferenceEquals(left.m_Requests, right.m_Requests) &&
                       !ReferenceEquals(left[17], right[17]) &&
                       !ReferenceEquals(left[17].m_ResultIndices, right[17].m_ResultIndices) &&
                       !ReferenceEquals(pool0.visibleLights, pool1.visibleLights), "Independent pooled HDRP results");
                left[17].m_ResultIndices[0] = -1;
                left.Clear();
                pool0.visibleLights.Clear();
                assert(right.m_NumResults == 1 && right[17].m_NumResults == 1 &&
                       right[17].m_ResultIndices[0] == 123 && pool1.visibleLights[0] == 73,
                    "Releasing Eye 0 preserves Eye 1 decals and lights");
                right.Clear();

                SrpCoordinatorDiagnostics diag;
                host.TryReadDiagnostics(out diag);
                assert(diag.SharedCullHits == 1 && diag.SharedCullFallbacks == 0, "HDRP 14 recorded cullHits=1");
                assert(diag.SingleContextPairs == 1 && diag.SingleContextFallbacks == 0 &&
                    SrpCoordinatorDiagnostics.FormatLine(diag).Contains("singleContextPairs=1 singleContextFallbacks=0 leftCullFallback=none rightCullFallback=none"),
                    "HDRP 14 reports completed camera pairs separately from reuse decisions");

                // Regression (Wave 4 R2 P1): Eye 1 BeginCameraRendering callback mutating cullingMask
                // or useOcclusionCulling MUST refuse HDRP 14 reuse and run native TryCull while firing
                // BeginCameraRendering exactly once for Eye 1.
                int beforeMutationTryCulls = FakeHdrp14CleanPipeline.NativeTryCullCalls;
                long beforeMutationSkips = hdrpCull.CullCallsSkipped;
                int mutatedEye0Begins = 0, mutatedEye1Begins = 0;
                Action<FakeScriptableRenderContext, Camera> mutatingBegin = (c, cam) =>
                {
                    if (ReferenceEquals(cam, eye0)) ++mutatedEye0Begins;
                    else if (ReferenceEquals(cam, eye1))
                    {
                        ++mutatedEye1Begins;
                        cam.cullingMask = 0x0F;
                    }
                };
                FakeSrpRenderPipelineManager.beginCameraRendering += mutatingBegin;
                try
                {
                    eye0.cullingMask = 0xFF;
                    eye1.cullingMask = 0xFF;
                    using (host.BeginPair(Time.frameCount + 1, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                    {
                        var outcome = session.Execute(
                            host, host.SingleContextBridge, eye0, eye1, Time.frameCount + 1, 0f, 0, false, true,
                            renderEye0: () =>
                            {
                                scratchList.Clear();
                                scratchList.Add(eye0);
                                var arg = scratchList;
                                backend.InvokeRenderList(renderListMethod, ref arg, batch =>
                                {
                                    var ctx = default(FakeScriptableRenderContext);
                                    var cp0 = FakeScriptableCullingParameters.From(batch[0]);
                                    var cp1 = FakeScriptableCullingParameters.From(batch[1]);
                                    tryCullDel(batch[0], hd0, ctx, sky, cp0, asset, ref pool0);
                                    tryCullDel(batch[1], hd1, ctx, sky, cp1, asset, ref pool1);
                                    FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                                    FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[1]);
                                });
                            });
                        assert(outcome == SrpSingleContextOutcome.CompletedBothEyes,
                            "HDRP 14 Eye 1 callback mutation falls back cleanly to native TryCull");
                    }
                    assert(mutatedEye0Begins == 1 && mutatedEye1Begins == 1,
                        "HDRP 14 Eye 1 callback mutation fires BeginCameraRendering exactly once per eye");
                    assert(FakeHdrp14CleanPipeline.NativeTryCullCalls == beforeMutationTryCulls + 2 &&
                        hdrpCull.CullCallsSkipped == beforeMutationSkips,
                        "HDRP 14 refuses reuse and runs native TryCull when BeginCameraRendering mutates Eye 1");
                }
                finally
                {
                    FakeSrpRenderPipelineManager.beginCameraRendering -= mutatingBegin;
                    eye1.cullingMask = 0xFF;
                    pool0.decalCullResults.Clear();
                    pool1.decalCullResults.Clear();
                }

                var version = Application.unityVersion;
                var previousRender = Camera.PipelineRender;
                Action<FakeScriptableRenderContext, Camera> forwardBegin = (c, cam) => OpenXrCameraEvents.Begin(cam);
                FakeSrpRenderPipelineManager.beginCameraRendering += forwardBegin;
                try
                {
                    Application.unityVersion = "2022.3.40f1";
                    var hdrpPass = new HighDefinitionCameraPass(typeof(FakeHdAdditionalCameraData).AssemblyQualifiedName,
                        asset.GetType().FullName, typeof(OpenXrCameraEvents));
                    var hdrpEyeAdditional = (Component[])typeof(HighDefinitionCameraPass)
                        .GetField("eyeAdditional", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(hdrpPass);
                    using var adapter = new OpenXrSrpEyes(hdrpPass);
                    var sourceData = new FakeHdAdditionalCameraData();
                    var source = new Camera { useOcclusionCulling = true, AttachedComponents = new Component[] { sourceData } };
                    var pair = new OpenXrPair { Adapter = adapter, Source = source, Left = Predicted(5), Right = Predicted(6) };
                    int renders = 0;
                    bool redirect = false;
                    Camera.PipelineRender = camera =>
                    {
                        ++renders;
                        scratchList.Clear();
                        scratchList.Add(camera);
                        var arg = scratchList;
                        backend.InvokeRenderList(renderListMethod, ref arg, batch =>
                        {
                            assert(batch.Count == 2 && batch[0] != source && batch[1] != source &&
                                batch[0].targetTexture == pair.Left.targetTexture && batch[1].targetTexture == pair.Right.targetTexture,
                                "OpenXR HDRP uses ordered private history cameras");
                            hd0.camera = batch[0];
                            hd1.camera = batch[1];
                            var ctx = default(FakeScriptableRenderContext);
                            var cp = FakeScriptableCullingParameters.From(batch[0]);
                            var original = batch[1].targetTexture;
                            if (redirect) batch[1].targetTexture = batch[0].targetTexture;
                            tryCullDel(batch[0], hd0, ctx, sky, cp, asset, ref pool0);
                            batch[1].targetTexture = original;
                            tryCullDel(batch[1], hd1, ctx, sky, cp, asset, ref pool1);
                            OpenXrCameraEvents.End(batch[0]);
                            OpenXrCameraEvents.End(batch[1]);
                            left.Clear();
                            right.Clear();
                        });
                    };
                    assert(pair.Run(host) && pair.Outcome == SrpSingleContextOutcome.CompletedBothEyes &&
                        pair.Current && renders == 1 && hdrpCull.CullCallsSkipped == 2,
                        "OpenXR HDRP shares a scene cull across private history cameras");

                    // Desktop allowDynamicResolution=true is admitted on single-context HDRP while
                    // private eyes have allowDynamicResolution forced false and desktop stays untouched.
                    source.allowDynamicResolution = true;
                    sourceData.allowDynamicResolution = true;
                    int desktopDynResWrites = source.DynResWrites;
                    hd0.camera.allowDynamicResolution = true;
                    hd1.camera.allowDynamicResolution = true;
                    assert(pair.Run(host) && pair.Outcome == SrpSingleContextOutcome.CompletedBothEyes &&
                        pair.Current && renders == 2 && hdrpCull.CullCallsSkipped == 3,
                        "OpenXR HDRP single-context admits desktop allowDynamicResolution=true");
                    var scEye0Data = (FakeHdAdditionalCameraData)hdrpEyeAdditional[0];
                    var scEye1Data = (FakeHdAdditionalCameraData)hdrpEyeAdditional[1];
                    assert(source.allowDynamicResolution && source.DynResWrites == desktopDynResWrites &&
                        sourceData.allowDynamicResolution,
                        "OpenXR HDRP single-context leaves desktop allowDynamicResolution untouched");
                    assert(!hd0.camera.allowDynamicResolution && !hd1.camera.allowDynamicResolution &&
                        scEye0Data != null && scEye1Data != null &&
                        !scEye0Data.allowDynamicResolution && !scEye1Data.allowDynamicResolution,
                        "OpenXR HDRP single-context forces private eye allowDynamicResolution=false");

                    sourceData.allowDynamicResolution = false;
                    source.allowDynamicResolution = false;

                    // Rotate both targets to force a fresh HDRP camera and event session generation.
                    var previousRight = hd1.camera;
                    pair.Left = Predicted(7);
                    pair.Right = Predicted(8);
                    assert(pair.Run(host) && pair.Outcome == SrpSingleContextOutcome.CompletedBothEyes &&
                        pair.Current && renders == 3 && hdrpCull.CullCallsSkipped == 4 &&
                        !ReferenceEquals(hd1.camera, previousRight) && hd1.camera.targetTexture == null,
                        "HDRP resets camera history and rebinds the session after target replacement");

                    // P1 #2 regression: reduced SubRect on OpenXR HDRP single-context passes when matching and rejects rect drift.
                    var subRect = new Rect(0f, 0f, 0.75f, 0.75f);
                    pair.Left.rect = subRect;
                    pair.Right.rect = subRect;
                    assert(pair.Run(host) && pair.Outcome == SrpSingleContextOutcome.CompletedBothEyes &&
                        pair.Current && renders == 4 && hdrpCull.CullCallsSkipped == 5,
                        "OpenXR HDRP single-context accepts matching reduced SubRect");
                    pair.Right.rect = new Rect(0f, 0f, 1f, 1f);
                    assert(!pair.Run(host) && pair.Outcome == SrpSingleContextOutcome.FailedMidPair,
                        "OpenXR HDRP single-context rejects mismatched right-eye SubRect");
                    pair.Left.rect = new Rect(0f, 0f, 1f, 1f);

                    redirect = true;
                    assert(!pair.Run(host) && pair.Outcome == SrpSingleContextOutcome.FailedMidPair &&
                        hdrpCull.CullCallsSkipped == 5 && pair.SequentialDraws == 0,
                        "HDRP rejects a temporary redirect before authorizing Eye 1 culling");
                    redirect = false;

                    bool DeclinedAndFailedClosed(ref OpenXrPair candidate)
                    {
                        try { candidate.Run(host); return false; }
                        catch (InvalidOperationException)
                        {
                            return candidate.Outcome == SrpSingleContextOutcome.NotAttempted;
                        }
                    }

                    // Passthrough and customRender still decline single-context and fail closed on fallback.
                    sourceData.fullscreenPassthrough = true;
                    assert(DeclinedAndFailedClosed(ref pair),
                        "OpenXR HDRP single-context declines fullscreenPassthrough and fails closed");
                    sourceData.fullscreenPassthrough = false;
                    sourceData.hasCustomRender = true;
                    assert(DeclinedAndFailedClosed(ref pair),
                        "OpenXR HDRP single-context declines hasCustomRender and fails closed");
                    sourceData.hasCustomRender = false;

                    // Missing dynamic resolution setter declines single-context and fails closed when source enables it.
                    using (var readOnlyAdapter = new OpenXrSrpEyes(new HighDefinitionCameraPass(
                        typeof(FakeReadOnlyDynResHdAdditionalCameraData).AssemblyQualifiedName,
                        asset.GetType().FullName, typeof(OpenXrCameraEvents))))
                    {
                        var roSource = new Camera
                        {
                            useOcclusionCulling = true,
                            AttachedComponents = new Component[] { new FakeReadOnlyDynResHdAdditionalCameraData(true) }
                        };
                        var roPair = new OpenXrPair { Adapter = readOnlyAdapter, Source = roSource, Left = Predicted(5), Right = Predicted(6) };
                        assert(DeclinedAndFailedClosed(ref roPair),
                            "OpenXR HDRP single-context declines allowDynamicResolution=true when setter is unavailable and fails closed");
                    }
                }
                finally
                {
                    FakeSrpRenderPipelineManager.beginCameraRendering -= forwardBegin;
                    Camera.PipelineRender = previousRender;
                    Application.unityVersion = version;
                }
            }
        }

        // Unknown handles and unverified decal layouts must decline before patching.
        assert(HdrpCullResultsBridge.CompileCullResultsCopier(typeof(UnknownResults)) == null,
            "Unknown pooled fields decline even when they look copyable");
        assert(HdrpCullResultsBridge.CompileCullResultsCopier(typeof(OpaqueLightResults)) == null,
            "A recognized list name cannot authorize opaque native handles");
        assert(SrpStereoReuseInstaller.TryInstall(Capabilities(asset), SrpCoordinatorConfig.Disabled, false, hookBackendOverride: backend,
            hdrpPipelineTypeOverride: typeof(FakeHdrp14CleanPipeline), hdrpCameraTypeOverride: typeof(FakeHdCamera),
            scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext)) == null &&
            backend.ActivePatchCount == 0, "Steam Frame stereo owns HDRP without any coordinator patches");
        ResetGlobals(asset);
        var decalBackend = new ChainedSrpHookBackend();
        var decalCullBridge = HdrpCullResultsBridge.TryInstall(
            asset, hookBackendOverride: decalBackend,
            hdRenderPipelineTypeOverride: typeof(FakeHdrp14DecalPipeline),
            hdCameraTypeOverride: typeof(FakeHdCamera));
        assert(decalCullBridge == null && decalBackend.ActivePatchCount == 0,
            "HDRP 14 decalCullResults fail-closed boundary remains intact (never drops decals or aliases pooled containers)");
    }

    static void TestExceptionRollbackAndMidPairFallback(Action<bool, string> assert)
    {
        var asset = new FakeHDRenderPipelineAsset();
        ResetGlobals(asset);
        var backend = new ChainedSrpHookBackend();
        var renderMethod = typeof(FakeHdrp7Pipeline).GetMethod("Render");
        var config = new SrpCoordinatorConfig(true, false, true, false);

        using (var installer = SrpStereoReuseInstaller.TryInstall(
            Capabilities(asset), config, stacked: false, hookBackendOverride: backend,
            hdrpPipelineTypeOverride: typeof(FakeHdrp7Pipeline),
            hdrpCameraTypeOverride: typeof(FakeHdCamera),
            scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext)))
        {
            var hdrpCull = installer.CullBridge as HdrpCullResultsBridge;
            var scBridge = installer.SingleContextBridge;
            var tryCullDel = (HdrpTryCullInterceptor<FakeHdCamera, FakeScriptableRenderContext, FakeSkyManager,
                FakeScriptableCullingParameters, FakeHDRenderPipelineAsset, FakeHdrp7CullingResults>.TryCullDelegate)
                backend.Get(renderMethod).CullInterceptor;

            using (var host = SrpCoordinatorRuntimeHost.CreateForUnity(config, installer))
            using (var session = SrpSingleContextEyeSession.TryCreate(typeof(FakeSrpRenderPipelineManager)))
            {
                var eye0 = new Camera { name = "Ex_Eye0", cullingMask = 0xFF, useOcclusionCulling = false };
                var eye1 = new Camera { name = "Ex_Eye1", cullingMask = 0xFF, useOcclusionCulling = false };
                var hd0 = new FakeHdCamera { camera = eye0 };
                var hd1 = new FakeHdCamera { camera = eye1 };
                var sky = new FakeSkyManager();

                // 1. Exception during HDRP Phase 2 (after Phase 1 pre-bound Eye 1 cull, before Eye 1 renders):
                //    Must roll back SharedCullHits cleanly, close peripherals, disarm bridge, and recover next frame!
                int p0Closed = 0;
                bool threw = false;
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    try
                    {
                        session.Execute(
                            host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                            renderEye0: () =>
                            {
                                var cams = new[] { eye0 };
                                backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                                {
                                    var ctx = default(FakeScriptableRenderContext);
                                    var cp = FakeScriptableCullingParameters.From(batch[0]);
                                    var r0 = default(FakeHdrp7CullingResults);
                                    var r1 = default(FakeHdrp7CullingResults);
                                    tryCullDel(batch[0], hd0, ctx, sky, cp, asset, ref r0);
                                    tryCullDel(batch[1], hd1, ctx, sky, cp, asset, ref r1);
                                    throw new InvalidOperationException("Simulated Phase 2 GPU fault");
                                });
                            },
                            onEye0End: () => ++p0Closed);
                    }
                    catch (InvalidOperationException) { threw = true; }
                }

                assert(threw, "Mid-pair exception propagates cleanly without being swallowed");
                assert(p0Closed == 1, "Eye 0 peripherals closed cleanly on exception");
                assert(!scBridge.IsArmed && !scBridge.IsExpanding && scBridge.LastRenderFaulted && scBridge.Fallbacks == 1,
                    "Bridge disarmed and recorded fallback on exception");
                assert(!hdrpCull.IsInRenderContext && !hdrpCull.IsRightEyeBound,
                    "HDRP cull bridge closed cleanly on exception");

                SrpCoordinatorDiagnostics diagAfterFault;
                host.TryReadDiagnostics(out diagAfterFault);
                assert(diagAfterFault.SharedCullHits == 0 && diagAfterFault.SharedCullFallbacks == 1,
                    "Phase 2 fault before Eye 1 renders reverts pre-bound SharedCullHits cleanly (hits=" + diagAfterFault.SharedCullHits + ")");

                // 2. Unexpanded render (e.g. batch has extra camera so single-context declines expansion,
                //    while Eye 0 still actually culled & rendered) => LeftEyeOnlyFallback!
                ++Time.frameCount;
                var extraCam = new Camera { name = "ExtraUnexpandedCam" };
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var outcome = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () =>
                        {
                            var camsTwo = new[] { eye0, extraCam };
                            var ctx = default(FakeScriptableRenderContext);
                            var cp = FakeScriptableCullingParameters.From(eye0);
                            var r0 = default(FakeHdrp7CullingResults);
                            backend.InvokeRenderArray(renderMethod, ref camsTwo, batch =>
                            {
                                tryCullDel(eye0, hd0, ctx, sky, cp, asset, ref r0);
                                FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, eye0);
                            });
                        });
                    assert(outcome == SrpSingleContextOutcome.LeftEyeOnlyFallback,
                        "Unexpanded single-context call with verified Eye 0 cull returns LeftEyeOnlyFallback");
                }

                // 2b. Regression (R1 P1 #4): Unexpanded render where a competing patch skipped Eye 0 (no Begin/End callbacks)
                // MUST return FailedMidPair, NEVER LeftEyeOnlyFallback (which would submit a stale left eye!).
                ++Time.frameCount;
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var skippedOutcome = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () => { /* competing patch skipped original RenderSingleCamera */ });
                    assert(skippedOutcome == SrpSingleContextOutcome.FailedMidPair,
                        "Skipped left eye with no callbacks returns FailedMidPair instead of LeftEyeOnlyFallback");
                }

                // 2c. Regression (R1 P1 #4): Expanded render missing Eye 0 BeginCameraRendering callback returns FailedMidPair!
                ++Time.frameCount;
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var missingBegin = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () =>
                        {
                            var cams = new[] { eye0 };
                            backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                            {
                                var ctx = default(FakeScriptableRenderContext);
                                // Omit BeginCameraRendering(eye0) while raising EndCameraRendering
                                FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                                FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[1]);
                            });
                        });
                    assert(missingBegin == SrpSingleContextOutcome.FailedMidPair,
                        "Expanded render missing Eye 0 BeginCameraRendering returns FailedMidPair");
                }

                // 2c-ii. Regression (Wave 3 R1 P1 #8): Expanded HDRP render missing Eye 1 BeginCameraRendering
                // MUST return FailedMidPair even in two-phase mode (strictly balanced callbacks required).
                ++Time.frameCount;
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var missingEye1Begin = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () =>
                        {
                            var cams = new[] { eye0 };
                            backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                            {
                                var ctx = default(FakeScriptableRenderContext);
                                var cp = FakeScriptableCullingParameters.From(batch[0]);
                                var r0 = default(FakeHdrp7CullingResults);
                                tryCullDel(batch[0], hd0, ctx, sky, cp, asset, ref r0);
                                // Omit BeginCameraRendering(eye1) while raising EndCameraRendering for both eyes
                                FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                                FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[1]);
                            });
                        });
                    assert(missingEye1Begin == SrpSingleContextOutcome.FailedMidPair,
                        "Expanded HDRP render missing Eye 1 BeginCameraRendering returns FailedMidPair");
                }

                // 2d. Regression (R1 P1 #5): Foreign probe camera calling TryCull while RightEyeBound is armed
                // MUST NOT consume Eye 1's culling results and MUST disarm reuse so Eye 1 runs native TryCull.
                ++Time.frameCount;
                var foreignProbe = new Camera { name = "HdrpForeignProbe", cullingMask = 0xFF };
                var hdProbe = new FakeHdCamera { camera = foreignProbe };
                int nativeBeforeProbe = FakeHdrp7Pipeline.NativeTryCullCalls;
                long skipsBeforeProbe = hdrpCull.CullCallsSkipped;
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var probeOutcome = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () =>
                        {
                            var cams = new[] { eye0 };
                            backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                            {
                                var ctx = default(FakeScriptableRenderContext);
                                var cp = FakeScriptableCullingParameters.From(batch[0]);
                                var r0 = default(FakeHdrp7CullingResults);
                                var rProbe = default(FakeHdrp7CullingResults);
                                var r1 = default(FakeHdrp7CullingResults);
                                tryCullDel(batch[0], hd0, ctx, sky, cp, asset, ref r0);
                                // Intervening foreign probe tries to cull while RightEyeBound is armed
                                tryCullDel(foreignProbe, hdProbe, ctx, sky, cp, asset, ref rProbe);
                                tryCullDel(batch[1], hd1, ctx, sky, cp, asset, ref r1);
                                FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                                FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[1]);
                            });
                        });
                    assert(probeOutcome == SrpSingleContextOutcome.CompletedBothEyes &&
                           hdrpCull.CullCallsSkipped == skipsBeforeProbe &&
                           FakeHdrp7Pipeline.NativeTryCullCalls == nativeBeforeProbe + 3,
                        "Foreign probe camera cannot steal right-eye cull and disarms reuse so Eye 1 runs native TryCull");
                }

                // 2d-ii. Regression (R5 P1 #1): Reversed HDRP eye completion order (EndCameraRendering(eye1)
                // before EndCameraRendering(eye0)) MUST fault and return FailedMidPair.
                ++Time.frameCount;
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var reversedOutcome = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () =>
                        {
                            var cams = new[] { eye0 };
                            backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                            {
                                var ctx = default(FakeScriptableRenderContext);
                                var cp = FakeScriptableCullingParameters.From(batch[0]);
                                var r0 = default(FakeHdrp7CullingResults);
                                var r1 = default(FakeHdrp7CullingResults);
                                tryCullDel(batch[0], hd0, ctx, sky, cp, asset, ref r0);
                                tryCullDel(batch[1], hd1, ctx, sky, cp, asset, ref r1);
                                // Reversed order: Eye 1 ends before Eye 0!
                                FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[1]);
                                FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                            });
                        });
                    assert(reversedOutcome == SrpSingleContextOutcome.FailedMidPair,
                        "HDRP reversed EndCameraRendering(eye1) before EndCameraRendering(eye0) returns FailedMidPair");
                }

                // 2d-iii. Regression (R5 P1 #2): HDRP cull-hit skips Eye 1's native TryCull begin callback;
                // redirecting Eye 1's targetTexture before Eye 0 ends and restoring it before Eye 1 ends
                // MUST be caught right before opening Eye 1's lease and return FailedMidPair.
                ++Time.frameCount;
                var hdrpTempRt = new RenderTexture { width = 64, height = 64 };
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var hdrpRedirectOutcome = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () =>
                        {
                            var cams = new[] { eye0 };
                            backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                            {
                                var ctx = default(FakeScriptableRenderContext);
                                var cp = FakeScriptableCullingParameters.From(batch[0]);
                                var r0 = default(FakeHdrp7CullingResults);
                                var r1 = default(FakeHdrp7CullingResults);
                                tryCullDel(batch[0], hd0, ctx, sky, cp, asset, ref r0);
                                // Right eye hits shared cull (skipping native TryCull & BeginCameraRendering(eye1))
                                tryCullDel(batch[1], hd1, ctx, sky, cp, asset, ref r1);
                                var origEye1Rt = batch[1].targetTexture;
                                try
                                {
                                    // Redirect Eye 1 target during Eye 0 -> Eye 1 transition, then restore before EndCamera(eye1)
                                    batch[1].targetTexture = hdrpTempRt;
                                    FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                                    batch[1].targetTexture = origEye1Rt;
                                    FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[1]);
                                }
                                finally
                                {
                                    batch[1].targetTexture = origEye1Rt;
                                }
                            });
                        });
                    assert(hdrpRedirectOutcome == SrpSingleContextOutcome.FailedMidPair,
                        "HDRP cull-hit Eye 1 targetTexture redirection before transition restored before EndCamera returns FailedMidPair");
                }

                // 2f. Regression (R2 P1 #2): Unexpanded render where Begin/End callbacks fired WITHOUT
                // any actual cull/draw execution (e.g. URP returned early on missing renderer) MUST return FailedMidPair.
                ++Time.frameCount;
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var noCullOutcome = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () =>
                        {
                            var ctx = default(FakeScriptableRenderContext);
                            FakeSrpRenderPipelineManager.RaiseBeginCamera(ctx, eye0);
                            FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, eye0);
                        });
                    assert(noCullOutcome == SrpSingleContextOutcome.FailedMidPair,
                        "Unexpanded render with callbacks but zero cull execution returns FailedMidPair (blocks stale left eye)");
                }

                // 3. Recovery: next stereo pair succeeds cleanly!
                SrpCoordinatorDiagnostics diagBeforeRecover;
                host.TryReadDiagnostics(out diagBeforeRecover);
                long skipsBeforeRecover = hdrpCull.CullCallsSkipped;
                ++Time.frameCount;
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var outcome = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () =>
                        {
                            var cams = new[] { eye0 };
                            backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                            {
                                var ctx = default(FakeScriptableRenderContext);
                                var cp = FakeScriptableCullingParameters.From(batch[0]);
                                var r0 = default(FakeHdrp7CullingResults);
                                var r1 = default(FakeHdrp7CullingResults);
                                tryCullDel(batch[0], hd0, ctx, sky, cp, asset, ref r0);
                                tryCullDel(batch[1], hd1, ctx, sky, cp, asset, ref r1);
                                FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                                FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[1]);
                            });
                        });
                    assert(outcome == SrpSingleContextOutcome.CompletedBothEyes, "Single-context recovers cleanly on next pair after exception & fallback");
                }

                SrpCoordinatorDiagnostics diagAfterRecover;
                host.TryReadDiagnostics(out diagAfterRecover);
                assert(diagAfterRecover.SharedCullHits == diagBeforeRecover.SharedCullHits + 1 &&
                       hdrpCull.CullCallsSkipped == skipsBeforeRecover + 1, "Recovered pair records cullHits+1 and skips Eye 1 TryCull");

                // 4. Mid-pair missing Eye 1 EndCameraRendering callback => FailedMidPair with clean peripheral teardown.
                ++Time.frameCount;
                int p1Opened = 0, p1Closed = 0;
                using (host.BeginPair(Time.frameCount, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, 0f, 0, true))
                {
                    var outcome = session.Execute(
                        host, scBridge, eye0, eye1, Time.frameCount, 0f, 0, false, true,
                        renderEye0: () =>
                        {
                            var cams = new[] { eye0 };
                            backend.InvokeRenderArray(renderMethod, ref cams, batch =>
                            {
                                var ctx = default(FakeScriptableRenderContext);
                                var cp = FakeScriptableCullingParameters.From(batch[0]);
                                var r0 = default(FakeHdrp7CullingResults);
                                var r1 = default(FakeHdrp7CullingResults);
                                tryCullDel(batch[0], hd0, ctx, sky, cp, asset, ref r0);
                                tryCullDel(batch[1], hd1, ctx, sky, cp, asset, ref r1);
                                FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                                // Intentionally omit EndCameraRendering(eye1)
                            });
                        },
                        onEye1Begin: () => ++p1Opened,
                        onEye1End: () => ++p1Closed);
                    assert(outcome == SrpSingleContextOutcome.FailedMidPair,
                        "Missing Eye 1 EndCameraRendering callback returns FailedMidPair");
                    assert(p1Opened == 1 && p1Closed == 1,
                        "Eye 1 peripherals are still closed cleanly in finally on FailedMidPair");
                }
            }

            // 5. Pipeline swap disposes and unpatches single-context bridge cleanly.
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new FakeHDRenderPipelineAsset();
            assert(!installer.ValidateOrDisposeOnPipelineSwap(), "Pipeline swap disposes installer");
            assert(!installer.SingleContextInstalled && !scBridge.IsValid && backend.ActivePatchCount == 0,
                "Pipeline swap unpatches single-context bridge cleanly");
        }
    }

    static void TestSecondaryEyeCameraAndDepthSorting(Action<bool, string> assert)
    {
        // 1. URP SrpSecondaryEyeCamera: guarantees (int)eye0.depth < (int)eye1.depth even for negative fractional depths!
        using (var urpSec = new SrpSecondaryEyeCamera(RenderPipelineKind.Universal, typeof(FakeUniversalAdditionalCameraData)))
        {
            assert(urpSec.IsValid, "URP SrpSecondaryEyeCamera binds additional camera data");
            var src = new Camera { depth = -0.5f, cullingMask = 0x55, useOcclusionCulling = true };
            var uacd = new FakeUniversalAdditionalCameraData
            {
                m_CameraType = FakeUrpCameraRenderType.Base,
                m_RenderPostProcessing = false,
                m_RendererIndex = 3,
                m_StopNaN = true
            };
            src.AttachedComponents = new Component[] { uacd };
            var rt = new RenderTexture { width = 1024, height = 1024 };

            Camera eye1;
            var right = new SrpEyeView(src, rt, Matrix4x4.identity, null);
            bool ok = urpSec.Prepare(src, ref right, requireNoPostProcessing: true, disableOcclusionCulling: true, out eye1);
            assert(ok && eye1 != null && !eye1.enabled && ReferenceEquals(eye1.targetTexture, rt),
                "URP secondary eye prepared and disabled with right target");
            assert(((int)src.depth) < ((int)eye1.depth),
                "URP SortCameras depth invariant holds for negative fractional depth: (int)-0.5=0 < (int)" + eye1.depth);
            assert(!eye1.useOcclusionCulling, "disableOcclusionCulling applied to secondary eye");

            // Stacked URP camera fails closed!
            uacd.m_Cameras.Add(new Camera { name = "OverlayCam" });
            assert(!urpSec.Prepare(src, ref right, true, true, out _),
                "Stacked URP camera fails closed in SrpSecondaryEyeCamera");
            uacd.m_Cameras.Clear();

            // Post-processing when disallowed fails closed!
            uacd.m_RenderPostProcessing = true;
            assert(!urpSec.Prepare(src, ref right, requireNoPostProcessing: true, disableOcclusionCulling: true, out _),
                "URP post-processing fails closed when requireNoPostProcessing=true");
        }

        // 2. HDRP SrpSecondaryEyeCamera: copies HDAdditionalCameraData + extra fields, rejects hasCustomRender.
        using (var hdrpSec = new SrpSecondaryEyeCamera(RenderPipelineKind.HighDefinition, typeof(FakeHdAdditionalCameraData)))
        {
            assert(hdrpSec.IsValid, "HDRP SrpSecondaryEyeCamera binds HDAdditionalCameraData");
            var src = new Camera { depth = 0f };
            var hd = new FakeHdAdditionalCameraData { copiedToken = 77, hasCustomRender = false };
            src.AttachedComponents = new Component[] { hd };
            var rt = new RenderTexture { width = 1024, height = 1024 };

            Camera eye1;
            var right = new SrpEyeView(src, rt, Matrix4x4.identity, null);
            assert(hdrpSec.Prepare(src, ref right, false, true, out eye1) && eye1 != null,
                "HDRP secondary eye prepared");

            hd.hasCustomRender = true;
            assert(!hdrpSec.Prepare(src, ref right, false, true, out _),
                "HDRP custom render camera fails closed in SrpSecondaryEyeCamera");
        }
    }

    static void CheckWarmedPairs(Action<bool, string> assert, SrpCoordinatorRuntimeHost host,
        SrpSingleContextEyeSession session, SrpCullBridge cull, Camera eye0, Camera eye1)
    {
        const int count = 500;
        var bridge = host.SingleContextBridge;
        eye0.targetTexture = new RenderTexture { width = 64, height = 64 };
        eye1.targetTexture = new RenderTexture { width = 64, height = 64 };
        var left = new SrpEyeView(eye0, eye0.targetTexture, eye0.projectionMatrix, null);
        var right = new SrpEyeView(eye1, eye1.targetTexture, eye1.projectionMatrix, null);
        eye0.enabled = eye1.enabled = false;
        void Tick(int index)
        {
            ++Time.frameCount;
            using var frame = new StereoFrameExecutor(host, eye0, LeftPose, SymFrustum, RightPose, SymFrustum, false, true);
            var outcome = session.ExecuteCameras(frame, bridge, eye0, eye1, ref left, ref right,
                null, privateLeft: bridge.PipelineKind == RenderPipelineKind.HighDefinition);
            if (outcome != SrpSingleContextOutcome.CompletedBothEyes)
                throw new Exception($"{bridge.PipelineKind} pair failed at iteration {index}: {outcome}");
        }

        for (int i = 0; i < 5; ++i) Tick(i);
        long skipped = cull.CullCallsSkipped;
        long expanded = bridge.PairsExpanded;
        long completed = bridge.PairsCompleted;
        NoAllocations.OnCurrentThread(assert, count, Tick);
        assert(eye0.useOcclusionCulling && eye1.useOcclusionCulling &&
            FakeScriptableRenderContext.LastOptions == FakeOptions.NeedsLighting &&
            cull.Context.OcclusionReason == "occlusion_union_cleared",
            "Union strips only occlusion without mutating either camera");
        assert(cull.CullCallsSkipped - skipped == count && bridge.PairsExpanded - expanded == count &&
            bridge.PairsCompleted - completed == count, $"{bridge.PipelineKind} shared a cull and completed all {count} pairs");
    }

    static void TestZeroSteadyStateAllocation500Pairs(Action<bool, string> assert)
    {
        // A. URP Camera[] — 500 warmed pairs with 0 B steady-state allocations.
        {
            var asset = new FakeUniversalRenderPipelineAsset();
            ResetGlobals(asset);
            var backend = new ChainedSrpHookBackend();
            var renderMethod = typeof(FakeUrp7Pipeline).GetMethod("Render");
            var renderSingle = typeof(FakeUrp7Pipeline).GetMethod("RenderSingleCamera", BindingFlags.Static | BindingFlags.NonPublic);
            var config = new SrpCoordinatorConfig(true, false, true, false);

            using (var installer = SrpStereoReuseInstaller.TryInstall(
                Capabilities(asset), config, stacked: false, hookBackendOverride: backend,
                urpPipelineTypeOverride: typeof(FakeUrp7Pipeline),
                scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext),
                cullingResultsTypeOverride: typeof(FakeCullingResults),
                cullingParametersTypeOverride: typeof(FakeScriptableCullingParameters),
                cameraTypeOverride: typeof(FakeCameraWithTryGet)))
            using (var host = SrpCoordinatorRuntimeHost.CreateForUnity(config, installer))
            using (var session = SrpSingleContextEyeSession.TryCreate(typeof(FakeSrpRenderPipelineManager)))
            {
                var cullDel = (UrpCullCallInterceptor<FakeScriptableRenderContext, FakeScriptableCullingParameters, FakeCullingResults>.CullDelegate)
                    backend.Get(renderSingle).CullInterceptor;
                var eye0 = new Camera { name = "AllocUrp0", cullingMask = 0xFF, useOcclusionCulling = true };
                var eye1 = new Camera { name = "AllocUrp1", cullingMask = 0xFF, useOcclusionCulling = true };
                eye1.cullingMatrix = RightEyeMatrix();
                var singleEyeInput = new[] { eye0 };

                Action<Camera[]> renderBody = batch =>
                {
                    var ctx = default(FakeScriptableRenderContext);
                    for (int i = 0; i < batch.Length; ++i)
                    {
                        var cp = FakeScriptableCullingParameters.From(batch[i]);
                        backend.EnterSingleCamera(renderSingle, batch[i]);
                        try
                        {
                            FakeSrpRenderPipelineManager.RaiseBeginCamera(ctx, batch[i]);
                            cullDel(ref ctx, ref cp);
                            if (cp.cullingOptions != (FakeOptions.OcclusionCull | FakeOptions.NeedsLighting))
                                throw new Exception("Caller culling options changed");
                            FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[i]);
                        }
                        finally { backend.ExitSingleCamera(renderSingle); }
                    }
                };
                eye0.RenderAction = () =>
                {
                    var arg = singleEyeInput;
                    backend.InvokeRenderArray(renderMethod, ref arg, renderBody);
                };

                CheckWarmedPairs(assert, host, session, installer.CullBridge, eye0, eye1);
            }
        }

        // B. HDRP 14 List<Camera> — 500 warmed pairs with 0 B steady-state allocations.
        {
            var asset = new FakeHDRenderPipelineAsset();
            ResetGlobals(asset);
            var backend = new ChainedSrpHookBackend();
            var renderListMethod = typeof(FakeHdrp14CleanPipeline).GetMethod("Render", new[] { typeof(FakeScriptableRenderContext), typeof(List<Camera>) });
            var prepMethod = typeof(FakeHdrp14CleanPipeline).GetMethod("PrepareAndCullCamera", BindingFlags.Instance | BindingFlags.NonPublic);
            var config = new SrpCoordinatorConfig(true, false, true, false);

            using (var installer = SrpStereoReuseInstaller.TryInstall(
                Capabilities(asset), config, stacked: false, hookBackendOverride: backend,
                hdrpPipelineTypeOverride: typeof(FakeHdrp14CleanPipeline),
                hdrpCameraTypeOverride: typeof(FakeHdCamera),
                scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext)))
            using (var host = SrpCoordinatorRuntimeHost.CreateForUnity(config, installer))
            using (var session = SrpSingleContextEyeSession.TryCreate(typeof(FakeSrpRenderPipelineManager)))
            {
                var tryCullDel = (HdrpTryCullInterceptor<FakeHdCamera, FakeScriptableRenderContext, FakeSkyManager,
                    FakeScriptableCullingParameters, FakeHDRenderPipelineAsset, FakeHdrp14CleanCullingResults>.TryCullDelegate)
                    backend.Get(prepMethod).CullInterceptor;
                var eye0 = new Camera { name = "AllocHdrp0", cullingMask = 0xFF, useOcclusionCulling = true };
                var eye1 = new Camera { name = "AllocHdrp1", cullingMask = 0xFF, useOcclusionCulling = true };
                var hd0 = new FakeHdCamera { camera = eye0 };
                var hd1 = new FakeHdCamera { camera = eye1 };
                var sky = new FakeSkyManager();
                var pool0 = new FakeHdrp14CleanCullingResults();
                var pool1 = new FakeHdrp14CleanCullingResults();
                var unityList = new List<Camera>(1) { eye0 };

                Action<List<Camera>> renderBody = batch =>
                {
                    var ctx = default(FakeScriptableRenderContext);
                    var cp = FakeScriptableCullingParameters.From(batch[0]);
                    tryCullDel(batch[0], hd0, ctx, sky, cp, asset, ref pool0);
                    tryCullDel(batch[1], hd1, ctx, sky, cp, asset, ref pool1);
                    FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[0]);
                    FakeSrpRenderPipelineManager.RaiseEndCamera(ctx, batch[1]);
                    pool0.decalCullResults.Clear();
                    pool1.decalCullResults.Clear();
                };
                eye0.RenderAction = () =>
                {
                    var arg = unityList;
                    backend.InvokeRenderList(renderListMethod, ref arg, renderBody);
                };

                CheckWarmedPairs(assert, host, session, installer.CullBridge, eye0, eye1);
            }
        }
    }
}
