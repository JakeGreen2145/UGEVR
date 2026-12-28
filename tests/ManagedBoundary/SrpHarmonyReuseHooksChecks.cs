using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Ugevr;
using UnityEngine;

static class SrpHarmonyReuseHooksChecks
{
    // Test ISrpHookBackend for .NET 10 ManagedBoundary:
    // Executes our exact production Harmony Transpilers (against real decoded IL from each target
    // MethodBody), verifies IL output, and binds zero-allocation delegates for Prefix, Postfix,
    // Finalizer, and transpiler-emitted interceptors without invoking MonoMod 21.x's broken
    // CoreCLR 10 native JIT detour.
    sealed class TestSrpHookBackend : ISrpHookBackend
    {
        public bool FailAfterRegistration;
        public delegate void PrefixInstanceRefLightDataDelegate(object instance, ref FakeLightData lightData);

        public sealed class HookRecord
        {
            public MethodInfo Target;
            public MethodInfo Prefix;
            public MethodInfo Postfix;
            public MethodInfo Transpiler;
            public MethodInfo Finalizer;
            public List<CodeInstruction> TranspiledInstructions;

            public Action PrefixVoid;
            public Action<object> PrefixInstance;
            public PrefixInstanceRefLightDataDelegate PrefixInstanceRefLightData;
            public Func<object, bool> PrefixBoolInstance;
            public Func<object, object, bool> PrefixBoolInstanceArg;
            public Func<object, FakeCullingResults, object, bool> PrefixBoolInstanceCullArg;
            public Action<object, object> PostfixInstanceArg;
            public Action<object, FakeCullingResults, object> PostfixInstanceCullArg;
            public Func<Exception, Exception> FinalizerEx;
            public Func<object, Exception, Exception> FinalizerInstanceEx;
            public Func<bool> SkipPredicate;
            public Delegate CullInterceptor;
        }

        readonly Dictionary<MethodInfo, HookRecord> hooks = new Dictionary<MethodInfo, HookRecord>();
        public int ActivePatchCount => hooks.Count;

        public HookRecord Get(MethodInfo target)
        {
            HookRecord rec;
            return target != null && hooks.TryGetValue(target, out rec) ? rec : null;
        }

        public void Patch(MethodInfo target, MethodInfo prefix, MethodInfo postfix, MethodInfo transpiler, MethodInfo finalizer)
        {
            var rec = new HookRecord
            {
                Target = target,
                Prefix = prefix,
                Postfix = postfix,
                Transpiler = transpiler,
                Finalizer = finalizer
            };

            if (prefix != null)
            {
                var ps = prefix.GetParameters();
                if (prefix.ReturnType == typeof(void) && ps.Length == 0)
                    rec.PrefixVoid = (Action)Delegate.CreateDelegate(typeof(Action), prefix);
                else if (prefix.ReturnType == typeof(void) && ps.Length == 1)
                    rec.PrefixInstance = (Action<object>)Delegate.CreateDelegate(typeof(Action<object>), prefix);
                else if (prefix.ReturnType == typeof(void) && ps.Length == 2 && ps[1].ParameterType == typeof(FakeLightData).MakeByRefType())
                    rec.PrefixInstanceRefLightData = (PrefixInstanceRefLightDataDelegate)Delegate.CreateDelegate(typeof(PrefixInstanceRefLightDataDelegate), prefix);
                else if (prefix.ReturnType == typeof(bool) && ps.Length == 1)
                    rec.PrefixBoolInstance = (Func<object, bool>)Delegate.CreateDelegate(typeof(Func<object, bool>), prefix);
                else if (prefix.ReturnType == typeof(bool) && ps.Length == 2)
                    rec.PrefixBoolInstanceArg = (Func<object, object, bool>)Delegate.CreateDelegate(typeof(Func<object, object, bool>), prefix);
                else if (prefix.ReturnType == typeof(bool) && ps.Length == 3 && ps[1].ParameterType == typeof(FakeCullingResults))
                    rec.PrefixBoolInstanceCullArg = (Func<object, FakeCullingResults, object, bool>)Delegate.CreateDelegate(typeof(Func<object, FakeCullingResults, object, bool>), prefix);
            }

            if (postfix != null)
            {
                var ps = postfix.GetParameters();
                if (postfix.ReturnType == typeof(void) && ps.Length == 2)
                    rec.PostfixInstanceArg = (Action<object, object>)Delegate.CreateDelegate(typeof(Action<object, object>), postfix);
                else if (postfix.ReturnType == typeof(void) && ps.Length == 3 && ps[1].ParameterType == typeof(FakeCullingResults))
                    rec.PostfixInstanceCullArg = (Action<object, FakeCullingResults, object>)Delegate.CreateDelegate(typeof(Action<object, FakeCullingResults, object>), postfix);
            }

            if (finalizer != null)
            {
                var ps = finalizer.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType == typeof(Exception))
                    rec.FinalizerEx = (Func<Exception, Exception>)Delegate.CreateDelegate(typeof(Func<Exception, Exception>), finalizer);
                else if (ps.Length == 2 && ps[1].ParameterType == typeof(Exception))
                    rec.FinalizerInstanceEx = (Func<object, Exception, Exception>)Delegate.CreateDelegate(typeof(Func<object, Exception, Exception>), finalizer);
            }

            if (transpiler != null)
            {
                var originalInstructions = DecodeCallInstructions(target);
                var dm = new DynamicMethod("Ugevr_TranspileVerify", typeof(void), Type.EmptyTypes, typeof(TestSrpHookBackend).Module, true);
                var il = dm.GetILGenerator();
                var tp = transpiler.GetParameters();
                object result = tp.Length == 2
                    ? transpiler.Invoke(null, new object[] { originalInstructions, il })
                    : transpiler.Invoke(null, new object[] { originalInstructions });

                var emitted = new List<CodeInstruction>((IEnumerable<CodeInstruction>)result);
                rec.TranspiledInstructions = emitted;

                // Extract transpiler-emitted predicate (ShouldSkip*) or call-site interceptor (Intercept).
                for (int i = 0; i < emitted.Count; ++i)
                {
                    var instr = emitted[i];
                    if (instr.opcode == OpCodes.Call && instr.operand is MethodInfo mi)
                    {
                        if (mi.ReturnType == typeof(bool) && mi.GetParameters().Length == 0 &&
                            mi.Name.StartsWith("ShouldSkip", StringComparison.Ordinal))
                        {
                            rec.SkipPredicate = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), mi);
                        }
                        else if (mi.Name == "Intercept")
                        {
                            var delType = mi.DeclaringType.GetNestedType("CullDelegate") ??
                                          mi.DeclaringType.GetNestedType("TryCullDelegate");
                            if (delType != null)
                            {
                                var closedDel = delType.MakeGenericType(mi.DeclaringType.GetGenericArguments());
                                rec.CullInterceptor = Delegate.CreateDelegate(closedDel, mi);
                            }
                        }
                    }
                }
            }

            hooks[target] = rec;
            if (FailAfterRegistration)
            {
                FailAfterRegistration = false;
                throw new InvalidOperationException("post-registration failure");
            }
        }

        public bool ReapplyCullPatch()
        {
            foreach (var rec in hooks.Values)
            {
                if (rec.CullInterceptor == null) continue;
                Patch(rec.Target, rec.Prefix, rec.Postfix, rec.Transpiler, rec.Finalizer);
                return Get(rec.Target).CullInterceptor?.Method == rec.CullInterceptor.Method;
            }
            return false;
        }

        public void Unpatch(MethodInfo target)
        {
            if (target != null)
                hooks.Remove(target);
        }

        // Decodes call / callvirt instructions (with exact resolved MethodBase operands) from a
        // MethodInfo's real CIL bytecode so production Harmony Transpilers inspect real compiled IL.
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
                if (op == 0x28 || op == 0x6F) // call (0x28) or callvirt (0x6F)
                {
                    if (i + 4 < il.Length)
                    {
                        int token = il[i + 1] | (il[i + 2] << 8) | (il[i + 3] << 16) | (il[i + 4] << 24);
                        try
                        {
                            MethodBase resolved = module.ResolveMethod(token);
                            if (resolved != null)
                            {
                                list.Add(new CodeInstruction(op == 0x28 ? OpCodes.Call : OpCodes.Callvirt, resolved));
                                i += 4;
                                continue;
                            }
                        }
                        catch { }
                    }
                }
            }
            return list;
        }
    }

    static TestSrpHookBackend activeBackend;

    sealed class FakeUniversalRenderPipelineAsset { }
    sealed class FakeHDRenderPipelineAsset { }
    sealed class FakeCustomRenderPipelineAsset { }

    sealed class FakeShadowTexture
    {
        public readonly string Name;
        public int Stamp;
        public int Width;
        public int Height;
        public bool Released;

        public FakeShadowTexture(string name, int width, int height, int stamp)
        {
            Name = name;
            Width = width;
            Height = height;
            Stamp = stamp;
        }
    }

    sealed class FakeShadowGlobalBridge : ISrpShadowGlobalBridge
    {
        readonly Dictionary<string, int> ids = new Dictionary<string, int>();
        readonly Dictionary<int, object> textures = new Dictionary<int, object>();
        readonly Dictionary<int, ShadowMatrix4x4[]> matrices = new Dictionary<int, ShadowMatrix4x4[]>();
        readonly Dictionary<int, int> matrixCounts = new Dictionary<int, int>();
        readonly Dictionary<int, ShadowVector4> vectors = new Dictionary<int, ShadowVector4>();
        int nextId = 1;

        public bool IsValid { get; set; } = true;
        public int CopyCount { get; private set; }
        public int ReleaseCount { get; private set; }

        public int PropertyToId(string propertyName)
        {
            int id;
            if (!ids.TryGetValue(propertyName, out id))
            {
                id = nextId++;
                ids[propertyName] = id;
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
        }

        public bool CopyShadowTexture(object sourceTexture, ref object capturedTarget)
        {
            var src = sourceTexture as FakeShadowTexture;
            if (src == null) return false;
            var dst = capturedTarget as FakeShadowTexture;
            if (dst == null || dst.Width != src.Width || dst.Height != src.Height)
            {
                if (dst != null) dst.Released = true;
                dst = new FakeShadowTexture("retained_" + src.Name, src.Width, src.Height, src.Stamp);
                capturedTarget = dst;
            }
            else
            {
                dst.Stamp = src.Stamp;
            }
            ++CopyCount;
            return true;
        }

        public void ReleaseShadowTexture(ref object capturedTarget)
        {
            var dst = capturedTarget as FakeShadowTexture;
            if (dst != null)
            {
                dst.Released = true;
                ++ReleaseCount;
            }
            capturedTarget = null;
        }

        public bool TryReadGlobalMatrixArray(int propertyId, ShadowMatrix4x4[] destination, out int count)
        {
            ShadowMatrix4x4[] src;
            int srcCount;
            if (!matrices.TryGetValue(propertyId, out src) || !matrixCounts.TryGetValue(propertyId, out srcCount))
            {
                count = 0;
                return false;
            }
            int n = srcCount < destination.Length ? srcCount : destination.Length;
            for (int i = 0; i < n; ++i) destination[i] = src[i];
            count = n;
            return true;
        }

        public void SetGlobalMatrixArray(int propertyId, ShadowMatrix4x4[] src, int count)
        {
            ShadowMatrix4x4[] dst;
            if (!matrices.TryGetValue(propertyId, out dst) || dst.Length < count)
            {
                dst = new ShadowMatrix4x4[UnitySrpShadowMapHandoff.MaxShadowMatrices];
                matrices[propertyId] = dst;
            }
            for (int i = 0; i < count; ++i) dst[i] = src[i];
            matrixCounts[propertyId] = count;
        }

        public ShadowVector4 GetGlobalVector(int propertyId)
        {
            ShadowVector4 v;
            return vectors.TryGetValue(propertyId, out v) ? v : default(ShadowVector4);
        }

        public void SetGlobalVector(int propertyId, ShadowVector4 value)
        {
            vectors[propertyId] = value;
        }
    }

    // --- Realistic Fake URP 7 Types (matching REA-verified Unity.RenderPipelines.Universal.Runtime.dll) ---
    struct FakeShadowSliceData
    {
        public int SliceId;
        public float TransformTag;
    }

    struct FakeScriptableCullingParameters
    {
        public int CullingMask;
    }

    struct FakeVisibleLight
    {
        public int m_InstanceId;
    }

    struct FakeNativeArray<T>
    {
        readonly T[] items;
        public bool IsCreated => items != null;
        public int Length => items != null ? items.Length : 0;
        public T this[int index] => items[index];
        public FakeNativeArray(T[] items) { this.items = items; }
    }

    struct FakeLightData
    {
        public int mainLightIndex;
        public FakeNativeArray<FakeVisibleLight> visibleLights;
    }

    struct FakeShadowData
    {
        public FakeShadowGlobalBridge Bridge;
        public int TexPropId;
        public int MatPropId;
    }

    struct FakeCullingResults
    {
        public int CullGenerationId;
        public int Mask;
        public FakeNativeArray<FakeVisibleLight> visibleLights { get; set; }
    }

    struct FakeScriptableRenderContext
    {
        public static int TotalCullCalls;
        public static int NextCullId;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public FakeCullingResults Cull(ref FakeScriptableCullingParameters parameters)
        {
            ++TotalCullCalls;
            return new FakeCullingResults { CullGenerationId = ++NextCullId, Mask = parameters.CullingMask };
        }
    }

    sealed class FakeSrpCameraApi
    {
        public bool TryGetCullingParameters(out FakeScriptableCullingParameters parameters)
        {
            parameters = default(FakeScriptableCullingParameters);
            return true;
        }
    }

    static class FakeShadowUtils
    {
        public static int MainSliceDraws;
        public static int AdditionalSliceDraws;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void RenderShadowSlice(int passKind, int sliceIndex, float tag)
        {
            if (passKind == 0) ++MainSliceDraws;
            else ++AdditionalSliceDraws;
        }
    }

    sealed class FakeMainLightShadowCasterPass
    {
        static readonly MethodInfo RenderMethod = typeof(FakeMainLightShadowCasterPass).GetMethod("RenderMainLightCascadeShadowmap");

#pragma warning disable 0414
        public FakeShadowTexture m_MainLightShadowmapTexture;
        public Matrix4x4[] m_MainLightShadowMatrices = new Matrix4x4[5];
        public FakeShadowSliceData[] m_CascadeSlices = new FakeShadowSliceData[4];
        public Vector4[] m_CascadeSplitDistances = new Vector4[4];
        public int m_ShadowCasterCascadesCount = 4;
        public int m_ShadowmapWidth = 2048;
        public int m_ShadowmapHeight = 2048;
#pragma warning restore 0414

        readonly ShadowMatrix4x4[] scratchMats = new ShadowMatrix4x4[1];
        readonly FakeVisibleLight[] defaultVisibleLights = new[] { new FakeVisibleLight { m_InstanceId = 1001 } };
        public FakeLightData CurrentLightData;
        public int ReceiverConstantsCalls;
        public FakeShadowTexture LastBoundTexture;
        public float LastBoundSlice0Tag;
        public Vector4 LastBoundSplit0;
        public bool ThrowInReceiverConstants;

        public FakeMainLightShadowCasterPass()
        {
            CurrentLightData = new FakeLightData { mainLightIndex = 0, visibleLights = new FakeNativeArray<FakeVisibleLight>(defaultVisibleLights) };
        }

        public void RenderTest(FakeShadowGlobalBridge bridge, int texPropId, int matPropId)
        {
            var ctx = default(FakeScriptableRenderContext);
            var cull = default(FakeCullingResults);
            var shadow = new FakeShadowData { Bridge = bridge, TexPropId = texPropId, MatPropId = matPropId };
            RenderMainLightCascadeShadowmap(ref ctx, ref cull, ref CurrentLightData, ref shadow);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void RenderMainLightCascadeShadowmap(
            ref FakeScriptableRenderContext context,
            ref FakeCullingResults cullResults,
            ref FakeLightData lightData,
            ref FakeShadowData shadowData)
        {
            var hook = activeBackend != null ? activeBackend.Get(RenderMethod) : null;
            if (hook != null && hook.PrefixInstanceRefLightData != null)
                hook.PrefixInstanceRefLightData(this, ref lightData);
            else if (hook != null && hook.PrefixInstance != null)
                hook.PrefixInstance(this);
            Exception caught = null;
            try
            {
                for (int i = 0; i < m_ShadowCasterCascadesCount; ++i)
                {
                    if (hook == null || hook.SkipPredicate == null || !hook.SkipPredicate())
                        FakeShadowUtils.RenderShadowSlice(0, i, m_CascadeSlices[i].TransformTag);
                }
                SetupMainLightShadowReceiverConstants(shadowData.Bridge, shadowData.TexPropId, shadowData.MatPropId);
            }
            catch (Exception ex)
            {
                caught = ex;
                throw;
            }
            finally
            {
                if (hook != null && hook.FinalizerInstanceEx != null)
                    hook.FinalizerInstanceEx(this, caught);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void SetupMainLightShadowReceiverConstants(FakeShadowGlobalBridge bridge, int texPropId, int matPropId)
        {
            if (ThrowInReceiverConstants)
                throw new InvalidOperationException("Simulated receiver constants exception");

            ++ReceiverConstantsCalls;
            LastBoundTexture = m_MainLightShadowmapTexture;
            LastBoundSlice0Tag = m_CascadeSlices[0].TransformTag;
            LastBoundSplit0 = m_CascadeSplitDistances[0];

            if (bridge != null)
            {
                bridge.SetGlobalTexture(texPropId, m_MainLightShadowmapTexture);
                scratchMats[0] = new ShadowMatrix4x4(
                    m_CascadeSlices[0].TransformTag, 0, 0, 0,
                    0, 1, 0, 0,
                    0, 0, 1, 0,
                    0, 0, 0, 1);
                bridge.SetGlobalMatrixArray(matPropId, scratchMats, 1);
            }
        }
    }

    sealed class FakeAdditionalLightsShadowCasterPass
    {
        static readonly MethodInfo RenderMethod = typeof(FakeAdditionalLightsShadowCasterPass).GetMethod("RenderAdditionalShadowmapAtlas");

        public FakeShadowTexture m_AdditionalLightsShadowmapTexture;
        public FakeShadowSliceData[] m_AdditionalLightsShadowSlices = new FakeShadowSliceData[2];
        public Vector4[] m_AdditionalLightsShadowParams = new Vector4[2];
        public List<int> m_AdditionalShadowCastingLightIndices = new List<int> { 1, 2 };
        public int m_ShadowmapWidth = 1024;
        public int m_ShadowmapHeight = 1024;

        public int ReceiverConstantsCalls;
        public FakeShadowTexture LastBoundTexture;
        public float LastBoundSlice0Tag;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void RenderAdditionalShadowmapAtlas()
        {
            var hook = activeBackend != null ? activeBackend.Get(RenderMethod) : null;
            if (hook != null && hook.PrefixInstance != null)
                hook.PrefixInstance(this);
            Exception caught = null;
            try
            {
                for (int i = 0; i < m_AdditionalShadowCastingLightIndices.Count; ++i)
                {
                    if (hook == null || hook.SkipPredicate == null || !hook.SkipPredicate())
                        FakeShadowUtils.RenderShadowSlice(1, i, m_AdditionalLightsShadowSlices[i].TransformTag);
                }
                SetupAdditionalLightsShadowReceiverConstants();
            }
            catch (Exception ex)
            {
                caught = ex;
                throw;
            }
            finally
            {
                if (hook != null && hook.FinalizerInstanceEx != null)
                    hook.FinalizerInstanceEx(this, caught);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void SetupAdditionalLightsShadowReceiverConstants()
        {
            ++ReceiverConstantsCalls;
            LastBoundTexture = m_AdditionalLightsShadowmapTexture;
            LastBoundSlice0Tag = m_AdditionalLightsShadowSlices[0].TransformTag;
        }
    }

    struct CameraData
    {
        public Camera camera;
    }

    sealed class FakeUniversalRenderPipeline
    {
        static readonly MethodInfo RenderMethod = typeof(FakeUniversalRenderPipeline).GetMethod("Render");
        static readonly MethodInfo RenderSingleMethod = typeof(FakeUniversalRenderPipeline).GetMethod("RenderSingleCamera");

        public readonly FakeCullingResults[] LastResults = new FakeCullingResults[2];
        public Action<int, FakeUniversalRenderPipeline> PerCameraCallback;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Render(FakeScriptableRenderContext context, Camera[] cameras)
        {
            var hook = activeBackend != null ? activeBackend.Get(RenderMethod) : null;
            if (hook != null && hook.PrefixVoid != null)
                hook.PrefixVoid();
            Exception caught = null;
            try
            {
                for (int i = 0; i < cameras.Length; ++i)
                {
                    var data = new CameraData { camera = cameras[i] };
                    if (PerCameraCallback != null)
                        PerCameraCallback(i, this);
                    RenderSingleCamera(context, data, false);
                }
            }
            catch (Exception ex)
            {
                caught = ex;
                throw;
            }
            finally
            {
                if (hook != null && hook.FinalizerEx != null)
                    hook.FinalizerEx(caught);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void RenderSingleCamera(FakeScriptableRenderContext context, CameraData cameraData, bool anyPostProcessing)
        {
            var p = new FakeScriptableCullingParameters { CullingMask = cameraData.camera != null ? cameraData.camera.cullingMask : -1 };
            var hook = activeBackend != null ? activeBackend.Get(RenderSingleMethod) : null;
            FakeCullingResults res;
            if (hook != null && hook.CullInterceptor is UrpCullCallInterceptor<FakeScriptableRenderContext, FakeScriptableCullingParameters, FakeCullingResults>.CullDelegate intercept)
                res = intercept(ref context, ref p);
            else
                res = context.Cull(ref p);

            int slot = cameraData.camera != null && cameraData.camera.name == "RightEye" ? 1 : 0;
            LastResults[slot] = res;
        }
    }

    // Realistic Fake SRP Core 14+/17+ XRSystem & XRPass
    sealed class FakeModernXRLayout { }
    sealed class FakeModernXRPass
    {
        public int multipassId { get; private set; }
        public int cullingPassId { get; private set; }
        public FakeScriptableCullingParameters cullingParams { get; private set; }
        public bool singlePassEnabled => false;
        public void AssignCullingParams(int id, FakeScriptableCullingParameters p)
        {
            cullingPassId = id;
            cullingParams = p;
        }
    }
    static class FakeModernXRSystem
    {
        public static Action<FakeModernXRLayout, Camera> CurrentOverride;
        static void SetLayoutOverride(Action<FakeModernXRLayout, Camera> action)
        {
            CurrentOverride = action;
        }
    }

    // --- Realistic Fake HDRP 7 Types (matching REA-verified Unity.RenderPipelines.HighDefinition.Runtime.dll) ---
    struct FakeHDCullingResults
    {
        public int CullId;
        public int Mask;
    }

    sealed class FakeSkyManager { }

    sealed class FakeHdrpXRPass
    {
        public int multipassId { get; set; }
        public int cullingPassId { get; set; }
        public FakeScriptableCullingParameters cullingParams { get; set; }
        public bool singlePassEnabled { get; set; }
    }

    sealed class FakeHdrpXRSystem
    {
        static readonly MethodInfo SetCustomLayoutMethod = typeof(FakeHdrpXRSystem).GetMethod(
            "SetCustomLayout", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        public delegate bool CustomLayout(object layout);
        public static CustomLayout ActiveCustomLayout;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void SetCustomLayout(CustomLayout cb)
        {
            var hook = activeBackend != null ? activeBackend.Get(SetCustomLayoutMethod) : null;
            if (hook != null && hook.PrefixBoolInstance != null && !hook.PrefixBoolInstance(cb))
                return;
            ActiveCustomLayout = cb;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal List<FakeHdrpXRPass> SetupFrame(Camera[] cameras, bool singlePassAllowed, bool singlePassTestModeActive)
        {
            // Mirrors real HDRP 7 XRSystem.SetupFrame IL_0049: wipes customLayout to null when testMode is false!
            SetCustomLayout(null);
            var list = new List<FakeHdrpXRPass>(cameras.Length);
            for (int i = 0; i < cameras.Length; ++i)
                list.Add(new FakeHdrpXRPass { multipassId = i, cullingPassId = 0, singlePassEnabled = false });
            return list;
        }
    }

    sealed class FakeHDCamera
    {
        public Camera camera;
        public FakeHdrpXRPass xr { get; set; }
    }

    sealed class FakeCommandBuffer { }
    sealed class FakeComputeBuffer { public int UploadCount; public int LastTag; }
    sealed class FakeHDShadowAtlas { public int DrawCount; public int BindCount; }

    static class FakeHdrpShaderConfig
    {
        public static int s_CameraRelativeRendering = 0;
    }

    static class FakeHdrpCameraRelativeShaderConfig
    {
        public static int s_CameraRelativeRendering = 1;
    }

    enum FakeHDShadowMapType { CascadedDirectional = 0, PunctualAtlas = 1, AreaLightAtlas = 2 }

    sealed class FakeHDShadowRequest
    {
        public int lightIndex;
        public int shadowIndex;
        public FakeHDShadowMapType shadowMapType;
    }

    unsafe struct FakeHDDirectionalShadowData
    {
        public fixed float sphereCascades[16];
    }

    sealed class FakeHDShadowManager
    {
        static readonly MethodInfo RenderShadowsMethod = typeof(FakeHDShadowManager).GetMethod("RenderShadows");
        static readonly MethodInfo SyncDataMethod = typeof(FakeHDShadowManager).GetMethod("SyncData");

        // HDRP 7 HDShadowManager stores 0-indexed max cascade index in m_CascadeCount (3 => 4 active cascades).
        public int m_ShadowRequestCount = 4;
        public int m_CascadeCount = 3;
        public FakeHDShadowRequest[] m_ShadowRequests = new[]
        {
            new FakeHDShadowRequest { lightIndex = 0, shadowIndex = 0, shadowMapType = FakeHDShadowMapType.CascadedDirectional },
            new FakeHDShadowRequest { lightIndex = 0, shadowIndex = 1, shadowMapType = FakeHDShadowMapType.CascadedDirectional },
            new FakeHDShadowRequest { lightIndex = 0, shadowIndex = 2, shadowMapType = FakeHDShadowMapType.CascadedDirectional },
            new FakeHDShadowRequest { lightIndex = 0, shadowIndex = 3, shadowMapType = FakeHDShadowMapType.CascadedDirectional },
            new FakeHDShadowRequest { lightIndex = 5, shadowIndex = 4, shadowMapType = FakeHDShadowMapType.PunctualAtlas },
            new FakeHDShadowRequest { lightIndex = 6, shadowIndex = 5, shadowMapType = FakeHDShadowMapType.PunctualAtlas }
        };
        public FakeHDDirectionalShadowData m_DirectionalShadowData = default(FakeHDDirectionalShadowData);
        public FakeComputeBuffer m_ShadowDataBuffer = new FakeComputeBuffer();
        public FakeComputeBuffer m_DirectionalShadowDataBuffer = new FakeComputeBuffer();
        public FakeHDShadowAtlas m_CascadeAtlas = new FakeHDShadowAtlas();
        public FakeHDShadowAtlas m_Atlas = new FakeHDShadowAtlas();

        public unsafe void SetCascadeSphere(int cascadeIndex, float cx, float cy, float cz, float radius)
        {
            fixed (float* p = m_DirectionalShadowData.sphereCascades)
            {
                int o = cascadeIndex * 4;
                p[o + 0] = cx;
                p[o + 1] = cy;
                p[o + 2] = cz;
                p[o + 3] = radius * radius;
            }
        }

        public int RenderShadowsCalls;
        public int SyncDataCalls;
        public int BindResourcesCalls;
        public int CurrentEyeTag;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void RenderShadows(FakeScriptableRenderContext ctx, FakeCommandBuffer cmd, FakeCullingResults cull, FakeHDCamera hdCamera)
        {
            var hook = activeBackend != null ? activeBackend.Get(RenderShadowsMethod) : null;
            bool runOriginal = true;
            if (hook != null && hook.PrefixBoolInstanceCullArg != null)
                runOriginal = hook.PrefixBoolInstanceCullArg(this, cull, hdCamera);
            else if (hook != null && hook.PrefixBoolInstanceArg != null)
                runOriginal = hook.PrefixBoolInstanceArg(this, hdCamera);
            if (runOriginal)
            {
                ++RenderShadowsCalls;
                ++m_CascadeAtlas.DrawCount;
                ++m_Atlas.DrawCount;
            }
            if (hook != null && hook.PostfixInstanceCullArg != null)
                hook.PostfixInstanceCullArg(this, cull, hdCamera);
            else if (hook != null && hook.PostfixInstanceArg != null)
                hook.PostfixInstanceArg(this, hdCamera);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void SyncData()
        {
            var hook = activeBackend != null ? activeBackend.Get(SyncDataMethod) : null;
            if (hook != null && hook.PrefixBoolInstance != null && !hook.PrefixBoolInstance(this))
                return;
            ++SyncDataCalls;
            ++m_ShadowDataBuffer.UploadCount;
            m_ShadowDataBuffer.LastTag = CurrentEyeTag;
            ++m_DirectionalShadowDataBuffer.UploadCount;
            m_DirectionalShadowDataBuffer.LastTag = CurrentEyeTag;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void BindResources(FakeCommandBuffer cmd)
        {
            ++BindResourcesCalls;
            ++m_CascadeAtlas.BindCount;
            ++m_Atlas.BindCount;
        }
    }

    sealed class FakeHDRenderPipeline
    {
        static readonly MethodInfo RenderShadowMapsMethod = typeof(FakeHDRenderPipeline).GetMethod("RenderShadowMaps");
        static readonly MethodInfo RenderMethod = typeof(FakeHDRenderPipeline).GetMethod("Render");

        struct ShadowGlobalParameters
        {
            public FakeHDShadowManager shadowManager;
            public int sunLightIndex;
        }

        public readonly FakeHDShadowManager m_ShadowManager = new FakeHDShadowManager();
        public readonly FakeHdrpXRSystem m_XRSystem = new FakeHdrpXRSystem();
        public readonly FakeSkyManager m_SkyManager = new FakeSkyManager();
        public readonly FakeHDRenderPipelineAsset m_Asset = new FakeHDRenderPipelineAsset();
        public readonly FakeHDCullingResults[] LastCullResults = new FakeHDCullingResults[2];

        readonly FakeHDCamera[] cachedHdCameras = new[] { new FakeHDCamera(), new FakeHDCamera() };
        public int PrepareShadowParamsCalls;
        public int PushShadowParamsCalls;
        public int LastDirectionalShadowIndex = -1;
        public bool ThrowInPushShadowParams;
        public bool SkipSetupFrameForZeroAllocLoop;
        public Action<int, FakeHDRenderPipeline> PerCameraCallback;

        public static int TotalTryCullCalls;
        public static int NextTryCullId;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void RenderShadowMaps(FakeScriptableRenderContext ctx, FakeCommandBuffer cmd, FakeCullingResults cull, FakeHDCamera hdCamera)
        {
            var hook = activeBackend != null ? activeBackend.Get(RenderShadowMapsMethod) : null;
            Exception caught = null;
            try
            {
                m_ShadowManager.RenderShadows(ctx, cmd, cull, hdCamera);
                var param = PrepareShadowGlobalParameters(hdCamera);
                PushShadowGlobalParams(ref param, cmd);
            }
            catch (Exception ex)
            {
                caught = ex;
                throw;
            }
            finally
            {
                if (hook != null && hook.FinalizerEx != null)
                    hook.FinalizerEx(caught);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        ShadowGlobalParameters PrepareShadowGlobalParameters(FakeHDCamera hdCamera)
        {
            ++PrepareShadowParamsCalls;
            return new ShadowGlobalParameters { shadowManager = m_ShadowManager, sunLightIndex = 3 };
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void PushShadowGlobalParams(ref ShadowGlobalParameters param, FakeCommandBuffer cmd)
        {
            ++PushShadowParamsCalls;
            if (ThrowInPushShadowParams)
                throw new InvalidOperationException("Simulated PushShadowGlobalParams exception");
            param.shadowManager.SyncData();
            param.shadowManager.BindResources(cmd);
            LastDirectionalShadowIndex = param.sunLightIndex;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Render(FakeScriptableRenderContext context, Camera[] cameras)
        {
            var hook = activeBackend != null ? activeBackend.Get(RenderMethod) : null;
            if (hook != null && hook.PrefixVoid != null)
                hook.PrefixVoid();
            Exception caught = null;
            try
            {
                List<FakeHdrpXRPass> passes = SkipSetupFrameForZeroAllocLoop ? null : m_XRSystem.SetupFrame(cameras, false, false);
                var intercept = hook != null
                    ? hook.CullInterceptor as HdrpTryCullInterceptor<FakeHDCamera, FakeScriptableRenderContext, FakeSkyManager, FakeScriptableCullingParameters, FakeHDRenderPipelineAsset, FakeHDCullingResults>.TryCullDelegate
                    : null;

                for (int i = 0; i < cameras.Length; ++i)
                {
                    if (PerCameraCallback != null)
                        PerCameraCallback(i, this);
                    var hdCam = cachedHdCameras[i & 1];
                    hdCam.camera = cameras[i];
                    if (passes != null) hdCam.xr = passes[i];
                    var cullParams = new FakeScriptableCullingParameters { CullingMask = cameras[i].cullingMask };
                    var results = default(FakeHDCullingResults);
                    if (intercept != null)
                        intercept(cameras[i], hdCam, context, m_SkyManager, cullParams, m_Asset, ref results);
                    else
                        TryCull(cameras[i], hdCam, context, m_SkyManager, cullParams, m_Asset, ref results);

                    int slot = cameras[i].name == "RightEye" ? 1 : 0;
                    LastCullResults[slot] = results;
                }
            }
            catch (Exception ex)
            {
                caught = ex;
                throw;
            }
            finally
            {
                if (hook != null && hook.FinalizerEx != null)
                    hook.FinalizerEx(caught);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool TryCull(
            Camera camera,
            FakeHDCamera hdCamera,
            FakeScriptableRenderContext renderContext,
            FakeSkyManager skyManager,
            FakeScriptableCullingParameters cullingParams,
            FakeHDRenderPipelineAsset hdrp,
            ref FakeHDCullingResults cullingResults)
        {
            ++TotalTryCullCalls;
            cullingResults = new FakeHDCullingResults { CullId = ++NextTryCullId, Mask = cullingParams.CullingMask };
            return true;
        }
    }

    // Incompatible / missing-signature fake classes to verify fail-closed behavior.
    sealed class IncompatibleMainLightPass
    {
        public void RenderMainLightCascadeShadowmap() { }
    }
    sealed class IncompatibleHdrpPipeline
    {
        public void Render(FakeScriptableRenderContext ctx, Camera[] cams) { }
    }

    static void PopulateUrpUnionSpheres(SrpCoordinatorRuntimeHost host, FakeMainLightShadowCasterPass pass, float radiusScale = 1.02f)
    {
        int count = host.Coordinator.PlannedCascadeCount;
        for (int c = 0; c < count; ++c)
        {
            var s = host.Coordinator.GetPlannedCascade(c).CullingSphere;
            pass.m_CascadeSplitDistances[c] = new Vector4
            {
                x = (float)s.Center.X,
                y = (float)s.Center.Y,
                z = (float)s.Center.Z,
                w = (float)(s.Radius * radiusScale)
            };
        }
    }

    static void PopulateHdrpUnionSpheres(SrpCoordinatorRuntimeHost host, FakeHDShadowManager mgr, float radiusScale = 1.02f)
    {
        int count = host.Coordinator.PlannedCascadeCount;
        for (int c = 0; c < count; ++c)
        {
            var s = host.Coordinator.GetPlannedCascade(c).CullingSphere;
            mgr.SetCascadeSphere(c, (float)s.Center.X, (float)s.Center.Y, (float)s.Center.Z, (float)(s.Radius * radiusScale));
        }
    }

    public static void Run(Action<bool, string> check)
    {
        var prevPipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
        activeBackend = new TestSrpHookBackend();
        try
        {
            CheckCullHandleLifetime(check);
            RunUrpEndToEndChecks(check);
            RunHdrpEndToEndChecks(check);
            RunFailClosedAndLifecycleChecks(check);
            check(activeBackend.ActivePatchCount == 0,
                "All Harmony hooks unpatched cleanly after tests (remaining=" + activeBackend.ActivePatchCount + ")");
        }
        finally
        {
            activeBackend = null;
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = prevPipeline;
        }
    }

    static void CheckCullHandleLifetime(Action<bool, string> check)
    {
        var first = new SrpCullContext<int>();
        var second = new SrpCullContext<int>();
        object handle = null;
        first.BeginRender();
        first.Record(41);
        check(first.Capture(7, ref handle), "Live left eye produces a cull handle");
        second.BeginRender();
        second.Record(42);
        check(!second.Bind(7, handle), "Matching token and generation cannot cross pipelines");
        first.BeginRender();
        check(first.Bind(7, handle) && first.TryReuse(out var value) && value == 41,
            "Nested render shares the outer cull context");
        first.EndRender();
        check(first.RightEyeBound, "Nested exit preserves outer binding");
        first.EndRender();
        first.BeginRender();
        first.Record(43);
        check(!first.Bind(7, handle), "Reusing a token cannot revive an earlier render's handle");
        first.Release(ref handle);
        first.Close();
        second.Close();
    }

    static void RunUrpEndToEndChecks(Action<bool, string> check)
    {
        var urpAsset = new FakeUniversalRenderPipelineAsset();
        UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = urpAsset;
        var capture = new SrpShadowCapture(urpAsset);
        var camera = new Camera();
        capture.Begin(camera, 1, 7, new float[16], new StereoShadowCascade[1], 1, 91);
        capture.Record(new object(), 91);
        check(!capture.End(8) && !capture.Suppress(camera),
            "Rejecting a mismatched pair generation also invalidates the captured atlas");

        var globalBridge = new FakeShadowGlobalBridge();
        int mainTexId = globalBridge.PropertyToId("_MainLightShadowmapTexture");
        int mainMatId = globalBridge.PropertyToId("_MainLightWorldToShadow");

        var cfg = new SrpCoordinatorConfig(true, false, true, true);
        using (var installer = SrpStereoReuseInstaller.TryInstallInternal(
            cfg,
            true,
            false,
            null,
            null,
            null,
            globalBridge,
            activeBackend,
            renderPipelineManagerTypeOverride: typeof(MockPollingOnlySrpManager),
            urpMainLightPassTypeOverride: typeof(FakeMainLightShadowCasterPass),
            urpAdditionalLightsPassTypeOverride: typeof(FakeAdditionalLightsShadowCasterPass),
            urpPipelineTypeOverride: typeof(FakeUniversalRenderPipeline),
            scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext),
            cullingResultsTypeOverride: typeof(FakeCullingResults),
            cullingParametersTypeOverride: typeof(FakeScriptableCullingParameters),
            cameraTypeOverride: typeof(FakeSrpCameraApi),
            modernXrSystemTypeOverride: typeof(FakeModernXRSystem),
            modernXrPassTypeOverride: typeof(FakeModernXRPass)))
        {
            check(installer != null && installer.IsActive && installer.CullInstalled && installer.ShadowInstalled,
                "URP installer activates both shadow and cull hooks");

            var urpSuppressor = installer.ShadowSuppressor as UrpShadowPassSuppressor;
            var urpCullBridge = installer.CullBridge as UrpCullResultsBridge;
            check(activeBackend.ReapplyCullPatch(), "URP preserves the cull redirect when Harmony rebuilds the method");
            check(urpSuppressor != null && !urpSuppressor.HasAdditionalLightsHook,
                "URP shadow suppressor binds directional MainLight pass only (leaving AdditionalLights independent per eye)");
            check(urpCullBridge != null && urpCullBridge.HasModernXrLayoutOverride,
                "URP cull bridge detects SRP Core 14+/17+ XRSystem.SetLayoutOverride");

            // Verify transpiler emitted stack-balanced skip branch + 3 Pops for 3-arg RenderShadowSlice
            var mainHook = activeBackend.Get(typeof(FakeMainLightShadowCasterPass).GetMethod("RenderMainLightCascadeShadowmap"));
            int popCount = 0;
            bool hasBrtrue = false;
            for (int i = 0; i < mainHook.TranspiledInstructions.Count; ++i)
            {
                if (mainHook.TranspiledInstructions[i].opcode == OpCodes.Brtrue) hasBrtrue = true;
                if (mainHook.TranspiledInstructions[i].opcode == OpCodes.Pop) ++popCount;
            }
            check(hasBrtrue && popCount == 3,
                "URP MainLight transpiler emits Brtrue + exact 3 Pop stack cleanup for 3-arg RenderShadowSlice");

            // Test modern XRSystem.SetLayoutOverride set & clear
            Action<FakeModernXRLayout, Camera> dummyOverride = (layout, c) => { };
            check(urpCullBridge.TrySetModernXrLayoutOverride(dummyOverride) &&
                  ReferenceEquals(FakeModernXRSystem.CurrentOverride, dummyOverride),
                "URP cull bridge installs modern XRSystem.SetLayoutOverride");
            urpCullBridge.ClearModernXrLayoutOverride();
            check(FakeModernXRSystem.CurrentOverride == null,
                "URP cull bridge clears modern XRSystem.SetLayoutOverride cleanly");

            using (var host = SrpCoordinatorRuntimeHost.CreateForInjector(cfg))
            {
                check(host != null && host.ShadowBridgeReady && host.CullBridgeReady,
                    "SrpCoordinatorRuntimeHost reports ShadowBridgeReady==true AND CullBridgeReady==true with URP Harmony hooks");

                var leftCam = new Camera { name = "LeftEye", enabled = true, cullingMask = 0xFF, nearClipPlane = 0.05f, farClipPlane = 200f, useOcclusionCulling = false };
                var rightCam = new Camera { name = "RightEye", enabled = true, cullingMask = 0xFF, nearClipPlane = 0.05f, farClipPlane = 200f, useOcclusionCulling = false };
                var probeCam = new Camera { name = "ReflectionProbe", enabled = true, cullingMask = 0xFF };
                var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
                var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
                var leftF = EyeProjection.FromOpenVrRaw(-1.0, 0.9, -0.95, 0.95, 0.05, 200.0);
                var rightF = EyeProjection.FromOpenVrRaw(-0.9, 1.0, -0.95, 0.95, 0.05, 200.0);

                var mainPass = new FakeMainLightShadowCasterPass();
                var addPass = new FakeAdditionalLightsShadowCasterPass();
                var leftMainTex = new FakeShadowTexture("eye0_main", 2048, 2048, 100);
                var rightMainTex = new FakeShadowTexture("eye1_main_blank", 2048, 2048, 200);
                var leftAddTex = new FakeShadowTexture("eye0_add", 1024, 1024, 300);
                var rightAddTex = new FakeShadowTexture("eye1_add_blank", 1024, 1024, 400);

                FakeShadowUtils.MainSliceDraws = 0;
                FakeShadowUtils.AdditionalSliceDraws = 0;

                // 1. URP Shadow pass suppression: Eye 0 renders casters with verified union cascade coverage,
                //    Eye 1 skips casters while STILL running SetupMainLightShadowReceiverConstants
                const ulong lightHash = 0x1122334455667788UL;
                float capturedSplit0W;
                using (var pair = host.BeginPair(1, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 1, 80f, 4, lightHash, true, true))
                    {
                        MockPollingOnlySrpManager.FireCameraBegin(leftCam);
                        mainPass.m_MainLightShadowmapTexture = leftMainTex;
                        mainPass.m_CascadeSlices[0] = new FakeShadowSliceData { SliceId = 0, TransformTag = 42.5f };
                        PopulateUrpUnionSpheres(host, mainPass);
                        capturedSplit0W = mainPass.m_CascadeSplitDistances[0].w;
                        mainPass.RenderTest(globalBridge, mainTexId, mainMatId);

                        addPass.m_AdditionalLightsShadowmapTexture = leftAddTex;
                        addPass.m_AdditionalLightsShadowSlices[0] = new FakeShadowSliceData { SliceId = 0, TransformTag = 99.5f };
                        addPass.RenderAdditionalShadowmapAtlas();
                        MockPollingOnlySrpManager.FireCameraEnd(leftCam);

                        eye0.CommitLeftEyeIfAuthorized();
                    }

                    check(FakeShadowUtils.MainSliceDraws == 4 && FakeShadowUtils.AdditionalSliceDraws == 2 &&
                          mainPass.ReceiverConstantsCalls == 1 && addPass.ReceiverConstantsCalls == 1,
                        "URP Eye 0 renders all shadow slices and receiver constants normally");

                    using (var eye1 = host.BeginEye(1, rightCam, 1, 80f, 4, lightHash, true, true))
                    {
                        check(host.HasActiveShadowHandoff && urpSuppressor.IsSuppressed,
                            "URP Eye 1 activates shadow handoff and suppressor");

                        // Actual Right eye: skip ALL shadow caster draws while STILL executing receiver constants with Left-eye atlas & matrices!
                        MockPollingOnlySrpManager.FireCameraBegin(rightCam);
                        mainPass.m_MainLightShadowmapTexture = rightMainTex;
                        mainPass.m_CascadeSlices[0] = new FakeShadowSliceData { SliceId = 0, TransformTag = 999f };
                        mainPass.m_CascadeSplitDistances[0] = new Vector4 { x = 9f, y = 9f, z = 9f, w = 99f };
                        mainPass.RenderTest(globalBridge, mainTexId, mainMatId);

                        addPass.m_AdditionalLightsShadowmapTexture = rightAddTex;
                        addPass.m_AdditionalLightsShadowSlices[0] = new FakeShadowSliceData { SliceId = 0, TransformTag = 888f };
                        addPass.RenderAdditionalShadowmapAtlas();
                        MockPollingOnlySrpManager.FireCameraEnd(rightCam);

                        check(FakeShadowUtils.MainSliceDraws == 4,
                            "URP Eye 1 skipped all 4 main-light shadow caster slice draws");
                        check(FakeShadowUtils.AdditionalSliceDraws == 4,
                            "URP Eye 1 renders AdditionalLights independently (no visible-light index aliasing)");
                        check(mainPass.ReceiverConstantsCalls == 2 &&
                              mainPass.LastBoundTexture != null &&
                              mainPass.LastBoundTexture.Stamp == 100 &&
                              mainPass.LastBoundSlice0Tag == 42.5f &&
                              Math.Abs(mainPass.LastBoundSplit0.w - capturedSplit0W) < 1e-4f,
                            "URP Eye 1 still ran SetupMainLightShadowReceiverConstants with Left-eye retained atlas & cascade slices");
                        check(ReferenceEquals(mainPass.m_MainLightShadowmapTexture, rightMainTex) &&
                              mainPass.m_CascadeSlices[0].TransformTag == 999f,
                            "URP Eye 1 Finalizer restored URP's temp shadow texture & slices so FrameCleanup never frees Eye 0's retained RT");
                        check(addPass.ReceiverConstantsCalls == 2 &&
                              ReferenceEquals(addPass.LastBoundTexture, rightAddTex) &&
                              addPass.LastBoundSlice0Tag == 888f,
                            "URP Eye 1 AdditionalLights bound its own Eye 1 shadow atlas and slices independently");

                        // Mid-eye exception inside SetupMainLightShadowReceiverConstants still restores texture/state cleanly!
                        mainPass.ThrowInReceiverConstants = true;
                        bool threw = false;
                        MockPollingOnlySrpManager.FireCameraBegin(rightCam);
                        try { mainPass.RenderTest(globalBridge, mainTexId, mainMatId); }
                        catch (InvalidOperationException) { threw = true; }
                        finally
                        {
                            MockPollingOnlySrpManager.FireCameraEnd(rightCam);
                            mainPass.ThrowInReceiverConstants = false;
                        }
                        check(threw && ReferenceEquals(mainPass.m_MainLightShadowmapTexture, rightMainTex),
                            "URP Finalizer restores m_MainLightShadowmapTexture cleanly on mid-eye exception");

                        // Changed cascade count between Eye 0 and Eye 1 fails closed AND disarms suppression
                        // so subsequent passes cannot skip against overwritten global shadow maps!
                        mainPass.m_ShadowCasterCascadesCount = 2;
                        MockPollingOnlySrpManager.FireCameraBegin(rightCam);
                        mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                        MockPollingOnlySrpManager.FireCameraEnd(rightCam);
                        check(FakeShadowUtils.MainSliceDraws == 6 && urpSuppressor.FallbackCount >= 1 && !urpSuppressor.IsSuppressed,
                            "Changed cascade count on Eye 1 fails closed to normal shadow caster draw and disarms suppression");
                        mainPass.m_ShadowCasterCascadesCount = 4;

                        // Restoring cascade count after a same-camera fallback MUST NOT skip against overwritten globals!
                        MockPollingOnlySrpManager.FireCameraBegin(rightCam);
                        mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                        MockPollingOnlySrpManager.FireCameraEnd(rightCam);
                        check(FakeShadowUtils.MainSliceDraws == 10,
                            "URP same-camera fallback permanently disarmed pair suppression instead of reusing overwritten globals");

                        // AdditionalLights always renders independently regardless of light index order
                        int addDrawsBeforeReorder = FakeShadowUtils.AdditionalSliceDraws;
                        addPass.m_AdditionalShadowCastingLightIndices[0] = 2;
                        addPass.m_AdditionalShadowCastingLightIndices[1] = 1;
                        MockPollingOnlySrpManager.FireCameraBegin(rightCam);
                        addPass.m_AdditionalLightsShadowmapTexture = rightAddTex;
                        addPass.RenderAdditionalShadowmapAtlas();
                        MockPollingOnlySrpManager.FireCameraEnd(rightCam);
                        check(FakeShadowUtils.AdditionalSliceDraws == addDrawsBeforeReorder + 2 &&
                              ReferenceEquals(addPass.LastBoundTexture, rightAddTex),
                            "URP AdditionalLights with reordered light indices fails closed and renders independently");
                        addPass.m_AdditionalShadowCastingLightIndices[0] = 1;
                        addPass.m_AdditionalShadowCastingLightIndices[1] = 2;
                    }
                    check(!urpSuppressor.IsSuppressed, "URP shadow suppressor restored after Right-eye EndEye");
                }

                // 1a-lightid. URP same mainLightIndex==0 across eyes but DIFFERENT VisibleLight.m_InstanceId MUST fail closed!
                using (var pair = host.BeginPair(4, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    var eye0Lights = new FakeNativeArray<FakeVisibleLight>(new[] { new FakeVisibleLight { m_InstanceId = 1001 } });
                    var eye1DifferentLights = new FakeNativeArray<FakeVisibleLight>(new[] { new FakeVisibleLight { m_InstanceId = 2002 } });
                    var savedLightData = mainPass.CurrentLightData;
                    try
                    {
                        mainPass.CurrentLightData = new FakeLightData { mainLightIndex = 0, visibleLights = eye0Lights };
                        using (var eye0 = host.BeginEye(0, leftCam, 4, 80f, 4, lightHash, true, true))
                        {
                            MockPollingOnlySrpManager.FireCameraBegin(leftCam);
                            mainPass.m_MainLightShadowmapTexture = leftMainTex;
                            PopulateUrpUnionSpheres(host, mainPass);
                            mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                            MockPollingOnlySrpManager.FireCameraEnd(leftCam);
                            eye0.CommitLeftEyeIfAuthorized();
                        }
                        using (var eye1 = host.BeginEye(1, rightCam, 4, 80f, 4, lightHash, true, true))
                        {
                            check(urpSuppressor.IsSuppressed, "URP Eye 1 is freshly armed prior to different directional light test");
                            int drawsBeforeDiffLight = FakeShadowUtils.MainSliceDraws;
                            mainPass.CurrentLightData = new FakeLightData { mainLightIndex = 0, visibleLights = eye1DifferentLights };
                            MockPollingOnlySrpManager.FireCameraBegin(rightCam);
                            mainPass.m_MainLightShadowmapTexture = rightMainTex;
                            mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                            MockPollingOnlySrpManager.FireCameraEnd(rightCam);
                            check(FakeShadowUtils.MainSliceDraws == drawsBeforeDiffLight + 4 &&
                                  ReferenceEquals(mainPass.LastBoundTexture, rightMainTex) &&
                                  !urpSuppressor.IsSuppressed,
                                "URP different directional light occupying same mainLightIndex==0 fails closed, renders natively, and disarms suppression");
                        }
                    }
                    finally
                    {
                        mainPass.CurrentLightData = savedLightData;
                    }
                }

                // 1a-probe. Fresh armed URP pair: nested probe rendering WITH real globalBridge during Eye 1
                //           MUST render normally AND disarm Right-eye suppression; and an untracked camera
                //           (empty camera stack) MUST fail closed instead of skipping slices!
                using (var pair = host.BeginPair(2, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 2, 80f, 4, lightHash, true, true))
                    {
                        MockPollingOnlySrpManager.FireCameraBegin(leftCam);
                        mainPass.m_MainLightShadowmapTexture = leftMainTex;
                        PopulateUrpUnionSpheres(host, mainPass);
                        mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                        MockPollingOnlySrpManager.FireCameraEnd(leftCam);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 2, 80f, 4, lightHash, true, true))
                    {
                        check(urpSuppressor.IsSuppressed, "URP Eye 1 is actively armed prior to nested probe");
                        int drawsBeforeProbe = FakeShadowUtils.MainSliceDraws;
                        var probeShadowTex = new FakeShadowTexture("probe_main", 2048, 2048, 777);
                        MockPollingOnlySrpManager.FireCameraBegin(probeCam);
                        mainPass.m_MainLightShadowmapTexture = probeShadowTex;
                        mainPass.m_CascadeSlices[0] = new FakeShadowSliceData { SliceId = 0, TransformTag = 777f };
                        mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                        MockPollingOnlySrpManager.FireCameraEnd(probeCam);
                        check(FakeShadowUtils.MainSliceDraws == drawsBeforeProbe + 4 && !urpSuppressor.IsSuppressed,
                            "Nested URP probe shadow render during armed Eye 1 renders normally and disarms Right-eye suppression");

                        MockPollingOnlySrpManager.FireCameraBegin(rightCam);
                        mainPass.m_MainLightShadowmapTexture = rightMainTex;
                        mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                        MockPollingOnlySrpManager.FireCameraEnd(rightCam);
                        check(FakeShadowUtils.MainSliceDraws == drawsBeforeProbe + 8 && ReferenceEquals(mainPass.LastBoundTexture, rightMainTex),
                            "URP Right eye after nested probe overwrite renders its own full shadow maps instead of sampling probe globals");
                    }
                }

                // Untracked camera (empty camera stack) MUST NOT skip slices or bind Eye 0 texture!
                using (var pair = host.BeginPair(3, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 3, 80f, 4, lightHash, true, true))
                    {
                        MockPollingOnlySrpManager.FireCameraBegin(leftCam);
                        mainPass.m_MainLightShadowmapTexture = leftMainTex;
                        PopulateUrpUnionSpheres(host, mainPass);
                        mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                        MockPollingOnlySrpManager.FireCameraEnd(leftCam);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 3, 80f, 4, lightHash, true, true))
                    {
                        check(urpSuppressor.IsSuppressed, "URP Eye 1 is actively armed prior to untracked probe");
                        int drawsBeforeUntracked = FakeShadowUtils.MainSliceDraws;
                        var untrackedTex = new FakeShadowTexture("untracked_probe", 2048, 2048, 888);
                        mainPass.m_MainLightShadowmapTexture = untrackedTex;
                        mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                        check(FakeShadowUtils.MainSliceDraws == drawsBeforeUntracked + 4 &&
                              ReferenceEquals(mainPass.LastBoundTexture, untrackedTex) &&
                              !urpSuppressor.IsSuppressed,
                            "URP untracked camera (empty camera stack) fails closed, renders all slices, and disarms suppression");
                    }
                }

                // 1b. Left-eye ownership & intervening desktop/probe invalidation + stereo union coverage checks
                check(!urpSuppressor.SuppressRightEyeShadows(rightCam),
                    "URP SuppressRightEyeShadows fails closed when no authorized Left-eye capture occurred");

                int drawsBeforeIntervening = FakeShadowUtils.MainSliceDraws;
                using (var pair = host.BeginPair(101, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 101, 80f, 4, lightHash, true, true))
                    {
                        MockPollingOnlySrpManager.FireCameraBegin(leftCam);
                        mainPass.m_MainLightShadowmapTexture = leftMainTex;
                        PopulateUrpUnionSpheres(host, mainPass);
                        mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                        MockPollingOnlySrpManager.FireCameraEnd(leftCam);
                        eye0.CommitLeftEyeIfAuthorized();
                    }

                    // Intervening desktop/probe shadow render between Eye 0 and Eye 1 invalidates the Left-eye snapshot!
                    MockPollingOnlySrpManager.FireCameraBegin(probeCam);
                    mainPass.m_MainLightShadowmapTexture = rightMainTex;
                    mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                    MockPollingOnlySrpManager.FireCameraEnd(probeCam);

                    using (var eye1 = host.BeginEye(1, rightCam, 101, 80f, 4, lightHash, true, true))
                    {
                        check(!urpSuppressor.IsSuppressed && !host.HasActiveShadowHandoff,
                            "Intervening non-eye shadow render invalidates Left-eye snapshot and prevents stale Right-eye suppression");
                    }
                }
                check(FakeShadowUtils.MainSliceDraws == drawsBeforeIntervening + 8,
                    "Intervening probe render executed normally without poisoning snapshot");

                // 1c. Renderer-level stereo coverage verification:
                //     (i) useOcclusionCulling=true blocks direct shadow reuse;
                //     (ii) callback replacing Camera.cullingMatrix on Eye 0 fails closed;
                //     (iii) under-sized Left-eye-only cascade spheres on Eye 0 fail closed;
                //     (iv) intact union cullingMatrix + enclosing cascade spheres authorize Right-eye reuse.
                using (var shadowHost = SrpCoordinatorRuntimeHost.CreateForInjector(new SrpCoordinatorConfig(true, false, false, true)))
                {
                    var occCam = new Camera { name = "OccEye", enabled = true, cullingMask = 0xFF, nearClipPlane = 0.05f, farClipPlane = 200f, useOcclusionCulling = true };
                    using (var pair = shadowHost.BeginPair(102, occCam, leftPose, leftF, rightPose, rightF, 80f, 4, false))
                    {
                        using (var eye0 = shadowHost.BeginEye(0, occCam, 102, 80f, 4, lightHash, true, false))
                        {
                            MockPollingOnlySrpManager.FireCameraBegin(occCam);
                            mainPass.m_MainLightShadowmapTexture = leftMainTex;
                            PopulateUrpUnionSpheres(shadowHost, mainPass);
                            mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                            MockPollingOnlySrpManager.FireCameraEnd(occCam);
                            eye0.CommitLeftEyeIfAuthorized();
                        }
                        using (var eye1 = shadowHost.BeginEye(1, rightCam, 102, 80f, 4, lightHash, true, false))
                        {
                            check(!shadowHost.HasActiveShadowHandoff && !urpSuppressor.IsSuppressed,
                                "URP direct shadow reuse fails closed when useOcclusionCulling=true blocks stereo union coverage");
                        }
                    }

                    // (ii) Pipeline or camera callback overwrites Camera.cullingMatrix before shadow pass -> fails closed!
                    using (var pair = shadowHost.BeginPair(103, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                    {
                        using (var eye0 = shadowHost.BeginEye(0, leftCam, 103, 80f, 4, lightHash, true, true))
                        {
                            leftCam.ResetCullingMatrix(); // simulated callback clobbering union matrix
                            MockPollingOnlySrpManager.FireCameraBegin(leftCam);
                            mainPass.m_MainLightShadowmapTexture = leftMainTex;
                            PopulateUrpUnionSpheres(shadowHost, mainPass);
                            mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                            MockPollingOnlySrpManager.FireCameraEnd(leftCam);
                            eye0.CommitLeftEyeIfAuthorized();
                        }
                        using (var eye1 = shadowHost.BeginEye(1, rightCam, 103, 80f, 4, lightHash, true, true))
                        {
                            check(!shadowHost.HasActiveShadowHandoff && !urpSuppressor.IsSuppressed,
                                "URP Eye 0 capture fails closed when callback overwrites Camera.cullingMatrix");
                        }
                    }

                    // (iii) Under-sized Left-eye-only cascade spheres (0.5x radius) fail renderer-level stereo coverage verification!
                    using (var pair = shadowHost.BeginPair(104, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                    {
                        using (var eye0 = shadowHost.BeginEye(0, leftCam, 104, 80f, 4, lightHash, true, true))
                        {
                            MockPollingOnlySrpManager.FireCameraBegin(leftCam);
                            mainPass.m_MainLightShadowmapTexture = leftMainTex;
                            PopulateUrpUnionSpheres(shadowHost, mainPass, radiusScale: 0.5f);
                            mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                            MockPollingOnlySrpManager.FireCameraEnd(leftCam);
                            eye0.CommitLeftEyeIfAuthorized();
                        }
                        using (var eye1 = shadowHost.BeginEye(1, rightCam, 104, 80f, 4, lightHash, true, true))
                        {
                            check(!shadowHost.HasActiveShadowHandoff && !urpSuppressor.IsSuppressed,
                                "URP Eye 0 capture fails closed when rendered cascade spheres do not enclose planned two-eye union cascades");
                        }
                    }

                    // (iv) Verified union cullingMatrix + enclosing rendered cascade spheres authorize Right-eye reuse
                    int writesBefore = leftCam.CullingWrites;
                    using (var pair = shadowHost.BeginPair(105, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                    {
                        using (var eye0 = shadowHost.BeginEye(0, leftCam, 105, 80f, 4, lightHash, true, true))
                        {
                            check(leftCam.CullingWrites > writesBefore && !leftCam.AutomaticCulling,
                                "URP direct shadow-only Eye 0 applies stereo union cullingMatrix for two-eye shadow coverage");
                            MockPollingOnlySrpManager.FireCameraBegin(leftCam);
                            mainPass.m_MainLightShadowmapTexture = leftMainTex;
                            PopulateUrpUnionSpheres(shadowHost, mainPass);
                            mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                            MockPollingOnlySrpManager.FireCameraEnd(leftCam);
                            eye0.CommitLeftEyeIfAuthorized();
                        }
                        check(leftCam.AutomaticCulling,
                            "URP direct shadow-only Eye 0 restores Camera.cullingMatrix on EndEye");
                        using (var eye1 = shadowHost.BeginEye(1, rightCam, 105, 80f, 4, lightHash, true, true))
                        {
                            check(shadowHost.HasActiveShadowHandoff && urpSuppressor.IsSuppressed,
                                "URP direct shadow-only Eye 1 reuses Left-eye shadows after verified stereo union coverage");
                        }
                    }
                }
            }

            // Fresh host for URP culling and 0 B allocation checks (previous host faulted on intervening-render refusal).
            using (var host = SrpCoordinatorRuntimeHost.CreateForInjector(cfg))
            {
                var leftCam = new Camera { name = "LeftEye", enabled = true, cullingMask = 0xFF, nearClipPlane = 0.05f, farClipPlane = 200f, useOcclusionCulling = false };
                var rightCam = new Camera { name = "RightEye", enabled = true, cullingMask = 0xFF, nearClipPlane = 0.05f, farClipPlane = 200f, useOcclusionCulling = false };
                var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
                var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
                var leftF = EyeProjection.FromOpenVrRaw(-1.0, 0.9, -0.95, 0.95, 0.05, 200.0);
                var rightF = EyeProjection.FromOpenVrRaw(-0.9, 1.0, -0.95, 0.95, 0.05, 200.0);
                var mainPass = new FakeMainLightShadowCasterPass();
                var addPass = new FakeAdditionalLightsShadowCasterPass();
                var leftMainTex = new FakeShadowTexture("eye0_main", 2048, 2048, 100);
                var rightMainTex = new FakeShadowTexture("eye1_main_blank", 2048, 2048, 200);
                var leftAddTex = new FakeShadowTexture("eye0_add", 1024, 1024, 300);
                var rightAddTex = new FakeShadowTexture("eye1_add_blank", 1024, 1024, 400);
                const ulong lightHash = 0x1122334455667788UL;

                // 2. URP Single-Context Shared Culling vs Cross-Camera.Render() Safety Enforcement
                var urp = new FakeUniversalRenderPipeline();
                var ctx = default(FakeScriptableRenderContext);
                FakeScriptableRenderContext.TotalCullCalls = 0;

                using (var pair = host.BeginPair(2, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    var eye0Lease = host.BeginEye(0, leftCam, 2, 80f, 4, 0UL, false, true);
                    SrpCoordinatorRuntimeHost.EyeLease eye1Lease = default(SrpCoordinatorRuntimeHost.EyeLease);
                    urp.PerCameraCallback = (idx, pipe) =>
                    {
                        if (idx == 1)
                        {
                            eye0Lease.CommitLeftEyeIfAuthorized();
                            eye0Lease.Dispose();
                            eye1Lease = host.BeginEye(1, rightCam, 2, 80f, 4, 0UL, false, true);
                        }
                    };
                    try
                    {
                        urp.Render(ctx, new[] { leftCam, rightCam });
                    }
                    finally
                    {
                        urp.PerCameraCallback = null;
                        if (eye1Lease.Active) eye1Lease.Dispose();
                        if (eye0Lease.Active) eye0Lease.Dispose();
                    }
                }
                check(FakeScriptableRenderContext.TotalCullCalls == 1 &&
                      urp.LastResults[0].CullGenerationId > 0 &&
                      urp.LastResults[1].CullGenerationId == urp.LastResults[0].CullGenerationId &&
                      urpCullBridge.CullCallsSkipped == 1,
                    "URP single-context stereo render reuses Left-eye CullingResults on Right eye and skips redundant Cull");

                // Cross-Camera.Render() MUST REFUSE stale reuse!
                FakeScriptableRenderContext.TotalCullCalls = 0;
                long refusalsBefore = urpCullBridge.CrossContextRefusals;
                using (var pair = host.BeginPair(3, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 3, 80f, 4, 0UL, false, true))
                    {
                        urp.Render(ctx, new[] { leftCam });
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 3, 80f, 4, 0UL, false, true))
                    {
                        check(!host.HasActiveCullReuse,
                            "Separate Camera.Render() calls refuse cross-context CullingResults reuse");
                        urp.Render(ctx, new[] { rightCam });
                    }
                }
                check(FakeScriptableRenderContext.TotalCullCalls == 2 &&
                      urpCullBridge.CrossContextRefusals > refusalsBefore,
                    "Cross-Camera.Render() fallback runs per-eye Cull and records cross-context refusal");

                // 3. Zero steady-state allocations on 500 warmed URP shadow pairs AND 500 single-context cull pairs
                var shadowOnlyCfg = new SrpCoordinatorConfig(true, false, false, true);
                using (var shadowHost = SrpCoordinatorRuntimeHost.CreateForInjector(shadowOnlyCfg))
                {
                    using (var initPair = shadowHost.BeginPair(9, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                        PopulateUrpUnionSpheres(shadowHost, mainPass);
                    Action<int> runWarmedUrpShadowPair = f =>
                    {
                        using (var p = shadowHost.BeginPair(f, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                        {
                            using (var e0 = shadowHost.BeginEye(0, leftCam, f, 80f, 4, lightHash, true, true))
                            {
                                MockPollingOnlySrpManager.FireCameraBegin(leftCam);
                                mainPass.m_MainLightShadowmapTexture = leftMainTex;
                                mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                                addPass.m_AdditionalLightsShadowmapTexture = leftAddTex;
                                addPass.RenderAdditionalShadowmapAtlas();
                                MockPollingOnlySrpManager.FireCameraEnd(leftCam);
                                e0.CommitLeftEyeIfAuthorized();
                            }
                            using (var e1 = shadowHost.BeginEye(1, rightCam, f, 80f, 4, lightHash, true, true))
                            {
                                MockPollingOnlySrpManager.FireCameraBegin(rightCam);
                                mainPass.m_MainLightShadowmapTexture = rightMainTex;
                                mainPass.RenderTest(globalBridge, mainTexId, mainMatId);
                                addPass.m_AdditionalLightsShadowmapTexture = rightAddTex;
                                addPass.RenderAdditionalShadowmapAtlas();
                                MockPollingOnlySrpManager.FireCameraEnd(rightCam);
                            }
                        }
                    };
                    runWarmedUrpShadowPair(10);
                    runWarmedUrpShadowPair(11);
                    long shadowAllocBefore = GC.GetAllocatedBytesForCurrentThread();
                    for (int f = 12; f < 512; ++f)
                        runWarmedUrpShadowPair(f);
                    long shadowAllocAfter = GC.GetAllocatedBytesForCurrentThread();
                    check(shadowAllocAfter == shadowAllocBefore,
                        "Expected 0 B steady-state allocation across 500 warmed URP shadow reuse pairs, got " + (shadowAllocAfter - shadowAllocBefore));
                }

                var pairCameras = new[] { leftCam, rightCam };
                var urpCullConsumer = host.RightEyeCullConsumer;
                ulong curCullToken = 100UL;
                urp.PerCameraCallback = (idx, pipe) =>
                {
                    if (idx == 1)
                    {
                        if (!urpCullConsumer.CaptureLeftEyeCullResults(curCullToken, 0xFF))
                            throw new InvalidOperationException("URP cull capture failed");
                        if (!urpCullConsumer.ConsumeCullToken(curCullToken))
                            throw new InvalidOperationException("URP cull consume failed");
                    }
                };
                urp.Render(ctx, pairCameras);
                urpCullConsumer.ReleaseCapturedCullResults();
                long cullAllocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 1; f <= 500; ++f)
                {
                    curCullToken = (ulong)(1000 + f);
                    urp.Render(ctx, pairCameras);
                    urpCullConsumer.ReleaseCapturedCullResults();
                }
                long cullAllocAfter = GC.GetAllocatedBytesForCurrentThread();
                urp.PerCameraCallback = null;
                check(cullAllocAfter == cullAllocBefore,
                    "Expected 0 B steady-state allocation across 500 warmed URP single-context cull pairs, got " + (cullAllocAfter - cullAllocBefore));
            }
        }

        check(!MockPollingOnlySrpManager.HasSubscribers, "URP disposal removes camera callbacks");
        // Verify unpatch after Dispose: subsequent URP calls execute normally with zero interception
        var postDisposeMain = new FakeMainLightShadowCasterPass();
        postDisposeMain.m_MainLightShadowmapTexture = new FakeShadowTexture("after_dispose", 512, 512, 1);
        int drawsBeforeDisposeCheck = FakeShadowUtils.MainSliceDraws;
        postDisposeMain.RenderTest(null, mainTexId, mainMatId);
        check(FakeShadowUtils.MainSliceDraws == drawsBeforeDisposeCheck + 4 && activeBackend.ActivePatchCount == 0,
            "URP Dispose cleanly removes all Harmony patches");
    }

    static void RunHdrpEndToEndChecks(Action<bool, string> check)
    {
        var hdrpAsset = new FakeHDRenderPipelineAsset();
        UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = hdrpAsset;

        var globalBridge = new FakeShadowGlobalBridge();
        int atlasPropId = globalBridge.PropertyToId("_ShadowmapAtlas");
        globalBridge.SetGlobalTexture(atlasPropId, new FakeShadowTexture("hdrp_atlas", 4096, 4096, 55));

        var cfg = new SrpCoordinatorConfig(true, false, true, true);
        // Camera-relative HDRP (default ShaderConfig.s_CameraRelativeRendering == 1) MUST fail closed for shadow reuse!
        using (var camRelInstaller = SrpStereoReuseInstaller.TryInstallInternal(
            new SrpCoordinatorConfig(true, false, false, true),
            true,
            false,
            null,
            null,
            null,
            globalBridge,
            activeBackend,
            hdrpPipelineTypeOverride: typeof(FakeHDRenderPipeline),
            hdrpShadowManagerTypeOverride: typeof(FakeHDShadowManager),
            hdrpCameraTypeOverride: typeof(FakeHDCamera),
            hdrpXrSystemTypeOverride: typeof(FakeHdrpXRSystem),
            hdrpXrPassTypeOverride: typeof(FakeHdrpXRPass),
            hdrpShaderConfigTypeOverride: typeof(FakeHdrpCameraRelativeShaderConfig)))
        {
            check(camRelInstaller == null && activeBackend.ActivePatchCount == 0,
                "Camera-relative HDRP (ShaderConfig.s_CameraRelativeRendering == 1) fails closed for shadow reuse");
        }

        using (var installer = SrpStereoReuseInstaller.TryInstallInternal(
            cfg,
            true,
            false,
            null,
            null,
            null,
            globalBridge,
            activeBackend,
            hdrpPipelineTypeOverride: typeof(FakeHDRenderPipeline),
            hdrpShadowManagerTypeOverride: typeof(FakeHDShadowManager),
            hdrpCameraTypeOverride: typeof(FakeHDCamera),
            hdrpXrSystemTypeOverride: typeof(FakeHdrpXRSystem),
            hdrpXrPassTypeOverride: typeof(FakeHdrpXRPass),
            hdrpShaderConfigTypeOverride: typeof(FakeHdrpShaderConfig)))
        {
            check(installer != null && installer.IsActive && installer.CullInstalled && installer.ShadowInstalled,
                "HDRP installer activates both shadow and cull hooks");

            var hdrpSuppressor = installer.ShadowSuppressor as HdrpShadowPassSuppressor;
            var hdrpCullBridge = installer.CullBridge as HdrpCullResultsBridge;
            check(activeBackend.ReapplyCullPatch(), "HDRP preserves the cull redirect when Harmony rebuilds the method");
            check(hdrpSuppressor != null && hdrpCullBridge != null && hdrpCullBridge.HasXrCustomLayoutSupport,
                "HDRP shadow suppressor and XRSystem custom-layout cull bridge installed");

            // Verify XRSystem.SetCustomLayout survives HDRP 7's SetupFrame SetCustomLayout(null) wipe!
            FakeHdrpXRSystem.CustomLayout customLayout = layout => true;
            check(hdrpCullBridge.TrySetCustomXrLayout(customLayout) &&
                  ReferenceEquals(FakeHdrpXRSystem.ActiveCustomLayout, customLayout),
                "HDRP cull bridge installs XRSystem.SetCustomLayout");

            var hdrp = new FakeHDRenderPipeline();
            var leftCam = new Camera { name = "LeftEye", enabled = true, cullingMask = 0x7F, nearClipPlane = 0.05f, farClipPlane = 200f, useOcclusionCulling = false };
            var rightCam = new Camera { name = "RightEye", enabled = true, cullingMask = 0x7F, nearClipPlane = 0.05f, farClipPlane = 200f, useOcclusionCulling = false };
            var leftPose = new RigidPose(new Position(-0.032, 1.6, 0), Orientation.Identity);
            var rightPose = new RigidPose(new Position(+0.032, 1.6, 0), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.0, 0.9, -0.95, 0.95, 0.05, 200.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.9, 1.0, -0.95, 0.95, 0.05, 200.0);
            var ctx = default(FakeScriptableRenderContext);
            var cmd = new FakeCommandBuffer();
            var dummyCull = new FakeCullingResults
            {
                visibleLights = new FakeNativeArray<FakeVisibleLight>(new[] { new FakeVisibleLight { m_InstanceId = 1001 } })
            };
            var leftHdCam = new FakeHDCamera { camera = leftCam, xr = new FakeHdrpXRPass { multipassId = 0, cullingPassId = 0 } };
            var rightHdCam = new FakeHDCamera { camera = rightCam, xr = new FakeHdrpXRPass { multipassId = 1, cullingPassId = 0 } };

            hdrp.m_XRSystem.SetupFrame(new[] { leftCam, rightCam }, false, false);
            check(ReferenceEquals(FakeHdrpXRSystem.ActiveCustomLayout, customLayout) &&
                  hdrpCullBridge.SetupFrameWipesBlocked >= 1,
                "HDRP cull bridge protects custom XR layout from SetupFrame's SetCustomLayout(null) wipe");

            using (var host = SrpCoordinatorRuntimeHost.CreateForInjector(cfg))
            {
                check(host != null && host.ShadowBridgeReady && host.CullBridgeReady,
                    "SrpCoordinatorRuntimeHost reports ShadowBridgeReady==true AND CullBridgeReady==true with HDRP Harmony hooks");

                const ulong lightHash = 0xCAFEBABE12345678UL;

                // 1. HDRP Shadow pass suppression (with verified union cascade spheres)
                using (var pair = host.BeginPair(1, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 1, 80f, 4, lightHash, true, true))
                    {
                        hdrp.m_ShadowManager.CurrentEyeTag = 101;
                        PopulateHdrpUnionSpheres(host, hdrp.m_ShadowManager);
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                        eye0.CommitLeftEyeIfAuthorized();
                    }

                    check(hdrp.m_ShadowManager.RenderShadowsCalls == 1 &&
                          hdrp.m_ShadowManager.SyncDataCalls == 1 &&
                          hdrp.m_ShadowManager.BindResourcesCalls == 1 &&
                          hdrp.m_ShadowManager.m_ShadowDataBuffer.LastTag == 101 &&
                          hdrp.PrepareShadowParamsCalls == 1 &&
                          hdrp.PushShadowParamsCalls == 1 &&
                          hdrp.LastDirectionalShadowIndex == 3,
                        "HDRP Eye 0 renders shadows, syncs buffers, and pushes global shadow params normally");

                    using (var eye1 = host.BeginEye(1, rightCam, 1, 80f, 4, lightHash, true, true))
                    {
                        check(host.HasActiveShadowHandoff && hdrpSuppressor.IsSuppressed,
                            "HDRP Eye 1 activates shadow handoff and suppressor");

                        hdrp.m_ShadowManager.CurrentEyeTag = 202;
                        hdrp.LastDirectionalShadowIndex = -1;
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, rightHdCam);

                        check(hdrp.m_ShadowManager.RenderShadowsCalls == 1 &&
                              hdrp.m_ShadowManager.m_CascadeAtlas.DrawCount == 1 &&
                              hdrp.m_ShadowManager.m_Atlas.DrawCount == 1,
                            "HDRP Eye 1 skipped HDShadowManager.RenderShadows caster draws while preserving atlases");
                        check(hdrp.m_ShadowManager.SyncDataCalls == 1 &&
                              hdrp.m_ShadowManager.m_ShadowDataBuffer.LastTag == 101 &&
                              hdrp.m_ShadowManager.m_DirectionalShadowDataBuffer.LastTag == 101,
                            "HDRP Eye 1 preserved Eye 0's m_ShadowDataBuffer and m_DirectionalShadowDataBuffer");
                        check(hdrp.PrepareShadowParamsCalls == 2 &&
                              hdrp.PushShadowParamsCalls == 2 &&
                              hdrp.m_ShadowManager.BindResourcesCalls == 2 &&
                              hdrp.LastDirectionalShadowIndex == 3,
                            "HDRP Eye 1 still invoked PrepareShadowGlobalParameters, PushShadowGlobalParams, BindResources, and _DirectionalShadowIndex");

                        // Changed shadow request count fails closed to full shadow render AND immediately
                        // disarms suppression so overwritten atlases/buffers can never be reused!
                        hdrp.m_ShadowManager.m_ShadowRequestCount = 6;
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, rightHdCam);
                        check(hdrp.m_ShadowManager.RenderShadowsCalls == 2 &&
                              hdrpSuppressor.FallbackCount >= 1 &&
                              !hdrpSuppressor.IsSuppressed,
                            "HDRP changed m_ShadowRequestCount fails closed, renders shadows normally, and disarms suppression");
                        hdrp.m_ShadowManager.m_ShadowRequestCount = 4;

                        // Restoring matching requests after same-camera fallback MUST NOT skip against overwritten buffers!
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, rightHdCam);
                        check(hdrp.m_ShadowManager.RenderShadowsCalls == 3,
                            "HDRP same-camera fallback prevents subsequent skip against overwritten shadow buffers");
                    }
                }

                // 1a-exception. Freshly armed HDRP pair: exception inside PushShadowGlobalParams clears SyncData suppression via Finalizer
                using (var pair = host.BeginPair(89, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 89, 80f, 4, lightHash, true, true))
                    {
                        PopulateHdrpUnionSpheres(host, hdrp.m_ShadowManager);
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 89, 80f, 4, lightHash, true, true))
                    {
                        check(hdrpSuppressor.IsSuppressed, "HDRP Eye 1 is freshly armed prior to PushShadowGlobalParams exception test");
                        hdrp.ThrowInPushShadowParams = true;
                        bool threw = false;
                        try { hdrp.RenderShadowMaps(ctx, cmd, dummyCull, rightHdCam); }
                        catch (InvalidOperationException) { threw = true; }
                        finally { hdrp.ThrowInPushShadowParams = false; }
                        check(threw, "Simulated PushShadowGlobalParams exception propagates cleanly");

                        int syncBefore = hdrp.m_ShadowManager.SyncDataCalls;
                        hdrp.m_ShadowManager.SyncData();
                        check(hdrp.m_ShadowManager.SyncDataCalls == syncBefore + 1,
                            "HDRP RenderShadowMaps Finalizer cleared SyncData suppression immediately after exception (prior to Eye 1 disposal)");
                    }
                }

                // 1a-requests. Freshly armed HDRP pairs: reordered directional requests AND punctual/area
                //              shadow requests MUST fail closed and render independently!
                using (var pair = host.BeginPair(90, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 90, 80f, 4, lightHash, true, true))
                    {
                        PopulateHdrpUnionSpheres(host, hdrp.m_ShadowManager);
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 90, 80f, 4, lightHash, true, true))
                    {
                        check(hdrpSuppressor.IsSuppressed, "HDRP Eye 1 is freshly armed prior to request reorder check");
                        int callsBeforeSwap = hdrp.m_ShadowManager.RenderShadowsCalls;
                        var savedReq0 = hdrp.m_ShadowManager.m_ShadowRequests[0];
                        hdrp.m_ShadowManager.m_ShadowRequests[0] = hdrp.m_ShadowManager.m_ShadowRequests[1];
                        hdrp.m_ShadowManager.m_ShadowRequests[1] = savedReq0;
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, rightHdCam);
                        check(hdrp.m_ShadowManager.RenderShadowsCalls == callsBeforeSwap + 1,
                            "HDRP reordered m_ShadowRequests on freshly armed Eye 1 fails closed and renders independently");
                        hdrp.m_ShadowManager.m_ShadowRequests[1] = hdrp.m_ShadowManager.m_ShadowRequests[0];
                        hdrp.m_ShadowManager.m_ShadowRequests[0] = savedReq0;
                    }
                }

                // Punctual shadow request present on Eye 0 MUST fail closed (refuse capture so Eye 1 renders independently)
                using (var pair = host.BeginPair(91, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    hdrp.m_ShadowManager.m_ShadowRequestCount = 5; // 4 directional cascades + 1 punctual light
                    using (var eye0 = host.BeginEye(0, leftCam, 91, 80f, 4, lightHash, true, true))
                    {
                        PopulateHdrpUnionSpheres(host, hdrp.m_ShadowManager);
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 91, 80f, 4, lightHash, true, true))
                    {
                        check(!hdrpSuppressor.IsSuppressed && !host.HasActiveShadowHandoff,
                            "HDRP scene with punctual shadow request fails closed instead of reusing per-eye culled punctual indices");
                    }
                    hdrp.m_ShadowManager.m_ShadowRequestCount = 4;
                }

                // Equal-count non-directional HDRP request (m_ShadowRequestCount == activeCascades == 4, slot 3 is PunctualAtlas) MUST fail closed!
                using (var pair = host.BeginPair(92, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    var savedType = hdrp.m_ShadowManager.m_ShadowRequests[3].shadowMapType;
                    hdrp.m_ShadowManager.m_ShadowRequests[3].shadowMapType = FakeHDShadowMapType.PunctualAtlas;
                    try
                    {
                        using (var eye0 = host.BeginEye(0, leftCam, 92, 80f, 4, lightHash, true, true))
                        {
                            PopulateHdrpUnionSpheres(host, hdrp.m_ShadowManager);
                            hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                            eye0.CommitLeftEyeIfAuthorized();
                        }
                        using (var eye1 = host.BeginEye(1, rightCam, 92, 80f, 4, lightHash, true, true))
                        {
                            check(!hdrpSuppressor.IsSuppressed && !host.HasActiveShadowHandoff,
                                "HDRP equal-count request set containing a non-directional request fails closed");
                        }
                    }
                    finally
                    {
                        hdrp.m_ShadowManager.m_ShadowRequests[3].shadowMapType = savedType;
                    }
                }

                // Different directional light occupying the SAME lightIndex==0 across independent eye culls MUST fail closed!
                using (var pair = host.BeginPair(93, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    var rightDifferentLightCull = new FakeCullingResults
                    {
                        visibleLights = new FakeNativeArray<FakeVisibleLight>(new[] { new FakeVisibleLight { m_InstanceId = 2002 } })
                    };
                    using (var eye0 = host.BeginEye(0, leftCam, 93, 80f, 4, lightHash, true, true))
                    {
                        PopulateHdrpUnionSpheres(host, hdrp.m_ShadowManager);
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 93, 80f, 4, lightHash, true, true))
                    {
                        check(hdrpSuppressor.IsSuppressed, "HDRP Eye 1 is freshly armed prior to different directional light test");
                        int callsBeforeDiffLight = hdrp.m_ShadowManager.RenderShadowsCalls;
                        hdrp.RenderShadowMaps(ctx, cmd, rightDifferentLightCull, rightHdCam);
                        check(hdrp.m_ShadowManager.RenderShadowsCalls == callsBeforeDiffLight + 1 &&
                              !hdrpSuppressor.IsSuppressed,
                            "HDRP different directional light occupying same lightIndex==0 fails closed, renders natively, and disarms suppression");
                    }
                }

                // Expected fingerprinted light mismatch on Eye 0 MUST fail closed (refuse capture when renderer selects another light)!
                using (var pair = host.BeginPair(94, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    var expectedMat = new float[16];
                    expectedMat[0] = expectedMat[5] = expectedMat[10] = expectedMat[15] = 1f;
                    var planned = new StereoShadowCascade[4];
                    for (int c = 0; c < 4; ++c)
                        planned[c] = host.Coordinator.GetPlannedCascade(c);
                    var prevMat = leftCam.cullingMatrix;
                    leftCam.cullingMatrix = Matrix4x4.identity;
                    try
                    {
                        PopulateHdrpUnionSpheres(host, hdrp.m_ShadowManager);
                        hdrpSuppressor.BeginLeftEyeShadowCapture(leftCam, 94, 94, expectedMat, planned, 4, expectedLightInstanceId: 9999);
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                        check(!hdrpSuppressor.EndLeftEyeShadowCapture(94),
                            "HDRP Eye 0 refuses capture when actual selected VisibleLight.m_InstanceId differs from fingerprinted light");
                    }
                    finally
                    {
                        leftCam.cullingMatrix = prevMat;
                        hdrpSuppressor.InvalidateShadowCapture();
                    }
                }

                // 1b. HDRP left-eye ownership, nested probe invalidation during Eye 1, and renderer-level stereo coverage checks
                check(!hdrpSuppressor.SuppressRightEyeShadows(rightCam),
                    "HDRP SuppressRightEyeShadows fails closed when no authorized Left-eye capture occurred");
                using (var ownershipHost = SrpCoordinatorRuntimeHost.CreateForInjector(new SrpCoordinatorConfig(true, false, false, true)))
                {
                    var desktopCam = new Camera { name = "Desktop", enabled = true, cullingMask = 0x7F };
                    var desktopHdCam = new FakeHDCamera { camera = desktopCam };
                    var probeCam = new Camera { name = "HdrpProbe", enabled = true, cullingMask = 0x7F };
                    var probeHdCam = new FakeHDCamera { camera = probeCam };

                    // Nested probe during Eye 1 suppression overwrites atlases/buffers -> disarms Right-eye suppression immediately!
                    using (var pair = ownershipHost.BeginPair(100, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                    {
                        using (var eye0 = ownershipHost.BeginEye(0, leftCam, 100, 80f, 4, lightHash, true, true))
                        {
                            PopulateHdrpUnionSpheres(ownershipHost, hdrp.m_ShadowManager);
                            hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                            eye0.CommitLeftEyeIfAuthorized();
                        }
                        using (var eye1 = ownershipHost.BeginEye(1, rightCam, 100, 80f, 4, lightHash, true, true))
                        {
                            check(hdrpSuppressor.IsSuppressed, "HDRP Eye 1 armed before nested probe");
                            int callsBeforeProbe = hdrp.m_ShadowManager.RenderShadowsCalls;
                            hdrp.RenderShadowMaps(ctx, cmd, dummyCull, probeHdCam);
                            check(hdrp.m_ShadowManager.RenderShadowsCalls == callsBeforeProbe + 1 && !hdrpSuppressor.IsSuppressed,
                                "HDRP nested probe during Eye 1 renders normally and immediately disarms Right-eye suppression");
                            hdrp.RenderShadowMaps(ctx, cmd, dummyCull, rightHdCam);
                            check(hdrp.m_ShadowManager.RenderShadowsCalls == callsBeforeProbe + 2,
                                "HDRP Right eye after nested probe overwrite renders its own full shadow maps");
                        }
                    }

                    // Under-sized Left-eye-only HDRP sphereCascades fail renderer-level coverage verification
                    using (var pair = ownershipHost.BeginPair(101, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                    {
                        using (var eye0 = ownershipHost.BeginEye(0, leftCam, 101, 80f, 4, lightHash, true, true))
                        {
                            PopulateHdrpUnionSpheres(ownershipHost, hdrp.m_ShadowManager, radiusScale: 0.5f);
                            hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                            eye0.CommitLeftEyeIfAuthorized();
                        }
                        using (var eye1 = ownershipHost.BeginEye(1, rightCam, 101, 80f, 4, lightHash, true, true))
                        {
                            check(!hdrpSuppressor.IsSuppressed && !ownershipHost.HasActiveShadowHandoff,
                                "HDRP Eye 0 capture fails closed when m_DirectionalShadowData.sphereCascades do not enclose two-eye union cascades");
                        }
                    }

                    // Regression (R3 #2): insufficient reported active cascade count (m_CascadeCount=0 => 1 active cascade
                    // vs 4 planned, even with stale enclosing spheres left in slots 0..3) MUST fail closed!
                    using (var pair = ownershipHost.BeginPair(104, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                    {
                        hdrp.m_ShadowManager.m_CascadeCount = 0; // 1 active cascade
                        hdrp.m_ShadowManager.m_ShadowRequestCount = 2;
                        using (var eye0 = ownershipHost.BeginEye(0, leftCam, 104, 80f, 4, lightHash, true, true))
                        {
                            PopulateHdrpUnionSpheres(ownershipHost, hdrp.m_ShadowManager);
                            hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                            eye0.CommitLeftEyeIfAuthorized();
                        }
                        using (var eye1 = ownershipHost.BeginEye(1, rightCam, 104, 80f, 4, lightHash, true, true))
                        {
                            check(!hdrpSuppressor.IsSuppressed && !ownershipHost.HasActiveShadowHandoff,
                                "HDRP Eye 0 capture fails closed when active cascade count (m_CascadeCount+1) is fewer than planned cascades even with stale slots populated");
                        }
                        hdrp.m_ShadowManager.m_CascadeCount = 3;
                        hdrp.m_ShadowManager.m_ShadowRequestCount = 4;
                    }

                    // Callback replacing Camera.cullingMatrix on Eye 0 fails renderer-level coverage verification
                    using (var pair = ownershipHost.BeginPair(102, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                    {
                        using (var eye0 = ownershipHost.BeginEye(0, leftCam, 102, 80f, 4, lightHash, true, true))
                        {
                            leftCam.ResetCullingMatrix();
                            PopulateHdrpUnionSpheres(ownershipHost, hdrp.m_ShadowManager);
                            hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                            eye0.CommitLeftEyeIfAuthorized();
                        }
                        using (var eye1 = ownershipHost.BeginEye(1, rightCam, 102, 80f, 4, lightHash, true, true))
                        {
                            check(!hdrpSuppressor.IsSuppressed && !ownershipHost.HasActiveShadowHandoff,
                                "HDRP Eye 0 capture fails closed when callback overwrites Camera.cullingMatrix");
                        }
                    }

                    // Intervening desktop shadow render between Eye 0 and Eye 1 invalidates HDRP's Left-eye snapshot
                    using (var pair = ownershipHost.BeginPair(103, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                    {
                        using (var eye0 = ownershipHost.BeginEye(0, leftCam, 103, 80f, 4, lightHash, true, true))
                        {
                            PopulateHdrpUnionSpheres(ownershipHost, hdrp.m_ShadowManager);
                            hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                            eye0.CommitLeftEyeIfAuthorized();
                        }
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, desktopHdCam);
                        using (var eye1 = ownershipHost.BeginEye(1, rightCam, 103, 80f, 4, lightHash, true, true))
                        {
                            check(!hdrpSuppressor.IsSuppressed && !ownershipHost.HasActiveShadowHandoff,
                                "HDRP intervening non-eye shadow render invalidates snapshot and prevents stale Right-eye suppression");
                        }
                    }
                }

                // 2. HDRP Single-Context TryCull Reuse vs Cross-Render Safety
                FakeHDRenderPipeline.TotalTryCullCalls = 0;
                using (var pair = host.BeginPair(2, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    var eye0Lease = host.BeginEye(0, leftCam, 2, 80f, 4, 0UL, false, true);
                    SrpCoordinatorRuntimeHost.EyeLease eye1Lease = default(SrpCoordinatorRuntimeHost.EyeLease);
                    hdrp.PerCameraCallback = (idx, pipe) =>
                    {
                        if (idx == 1)
                        {
                            eye0Lease.CommitLeftEyeIfAuthorized();
                            eye0Lease.Dispose();
                            eye1Lease = host.BeginEye(1, rightCam, 2, 80f, 4, 0UL, false, true);
                        }
                    };
                    try
                    {
                        hdrp.Render(ctx, new[] { leftCam, rightCam });
                    }
                    finally
                    {
                        hdrp.PerCameraCallback = null;
                        if (eye1Lease.Active) eye1Lease.Dispose();
                        if (eye0Lease.Active) eye0Lease.Dispose();
                    }
                }
                check(FakeHDRenderPipeline.TotalTryCullCalls == 1 &&
                      hdrp.LastCullResults[0].CullId > 0 &&
                      hdrp.LastCullResults[1].CullId == hdrp.LastCullResults[0].CullId &&
                      hdrpCullBridge.CullCallsSkipped == 1,
                    "HDRP single-context Render reuses Left-eye HDCullingResults on Right eye and skips redundant TryCull");

                // Cross-Render() call refuses stale reuse
                FakeHDRenderPipeline.TotalTryCullCalls = 0;
                long refusalsBefore = hdrpCullBridge.CrossContextRefusals;
                using (var pair = host.BeginPair(3, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 3, 80f, 4, 0UL, false, true))
                    {
                        hdrp.Render(ctx, new[] { leftCam });
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 3, 80f, 4, 0UL, false, true))
                    {
                        check(!host.HasActiveCullReuse, "HDRP refuses cross-Camera.Render() stale HDCullingResults reuse");
                        hdrp.Render(ctx, new[] { rightCam });
                    }
                }
                check(FakeHDRenderPipeline.TotalTryCullCalls == 2 &&
                      hdrpCullBridge.CrossContextRefusals > refusalsBefore,
                    "HDRP cross-context fallback runs per-eye TryCull and records refusal");

                // 3. Zero steady-state allocations on 500 warmed HDRP shadow pairs AND 500 single-context cull pairs
                var shadowOnlyCfg = new SrpCoordinatorConfig(true, false, false, true);
                using (var shadowHost = SrpCoordinatorRuntimeHost.CreateForInjector(shadowOnlyCfg))
                {
                    Action<int> runWarmedHdrpShadowPair = f =>
                    {
                        using (var p = shadowHost.BeginPair(f, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                        {
                            using (var e0 = shadowHost.BeginEye(0, leftCam, f, 80f, 4, lightHash, true, true))
                            {
                                hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                                e0.CommitLeftEyeIfAuthorized();
                            }
                            using (var e1 = shadowHost.BeginEye(1, rightCam, f, 80f, 4, lightHash, true, true))
                            {
                                hdrp.RenderShadowMaps(ctx, cmd, dummyCull, rightHdCam);
                            }
                        }
                    };
                    runWarmedHdrpShadowPair(20);
                    runWarmedHdrpShadowPair(21);
                    long shadowAllocBefore = GC.GetAllocatedBytesForCurrentThread();
                    for (int f = 22; f < 522; ++f)
                        runWarmedHdrpShadowPair(f);
                    long shadowAllocAfter = GC.GetAllocatedBytesForCurrentThread();
                    check(shadowAllocAfter == shadowAllocBefore,
                        "Expected 0 B steady-state allocation across 500 warmed HDRP shadow reuse pairs, got " + (shadowAllocAfter - shadowAllocBefore));
                }

                var pairCameras = new[] { leftCam, rightCam };
                hdrp.SkipSetupFrameForZeroAllocLoop = true;
                var hdrpCullConsumer = host.RightEyeCullConsumer;
                ulong curCullToken = 200UL;
                hdrp.PerCameraCallback = (idx, pipe) =>
                {
                    if (idx == 1)
                    {
                        if (!hdrpCullConsumer.CaptureLeftEyeCullResults(curCullToken, 0x7F))
                            throw new InvalidOperationException("HDRP cull capture failed");
                        if (!hdrpCullConsumer.ConsumeCullToken(curCullToken))
                            throw new InvalidOperationException("HDRP cull consume failed");
                    }
                };
                hdrp.Render(ctx, pairCameras);
                hdrpCullConsumer.ReleaseCapturedCullResults();
                long cullAllocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 1; f <= 500; ++f)
                {
                    curCullToken = (ulong)(2000 + f);
                    hdrp.Render(ctx, pairCameras);
                    hdrpCullConsumer.ReleaseCapturedCullResults();
                }
                long cullAllocAfter = GC.GetAllocatedBytesForCurrentThread();
                hdrp.PerCameraCallback = null;
                hdrp.SkipSetupFrameForZeroAllocLoop = false;
                check(cullAllocAfter == cullAllocBefore,
                    "Expected 0 B steady-state allocation across 500 warmed HDRP single-context cull pairs, got " + (cullAllocAfter - cullAllocBefore));
            }
        }

        check(FakeHdrpXRSystem.ActiveCustomLayout == null && activeBackend.ActivePatchCount == 0,
            "HDRP Dispose cleanly clears custom XR layout and removes all Harmony patches");
    }

    static void RunFailClosedAndLifecycleChecks(Action<bool, string> check)
    {
        var globalBridge = new FakeShadowGlobalBridge();
        var cfg = new SrpCoordinatorConfig(true, false, true, true);

        // 1. Incompatible / missing signatures fail closed cleanly without throwing
        var urpAsset = new FakeUniversalRenderPipelineAsset();
        UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = urpAsset;
        using (var badUrp = SrpStereoReuseInstaller.TryInstallInternal(
            cfg,
            true,
            false,
            null,
            null,
            null,
            globalBridge,
            activeBackend,
            urpMainLightPassTypeOverride: typeof(IncompatibleMainLightPass),
            urpPipelineTypeOverride: typeof(IncompatibleHdrpPipeline),
            scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext),
            cullingResultsTypeOverride: typeof(FakeCullingResults),
            cullingParametersTypeOverride: typeof(FakeScriptableCullingParameters),
            cameraTypeOverride: typeof(FakeSrpCameraApi)))
        {
            check(badUrp == null && activeBackend.ActivePatchCount == 0,
                "Incompatible URP signatures fail closed and return null without throwing or leaking patches");
            using (var host = SrpCoordinatorRuntimeHost.CreateForInjector(cfg))
                check(!host.ShadowBridgeReady && !host.CullBridgeReady,
                    "Host reports ShadowBridgeReady==false and CullBridgeReady==false after URP fail-closed");
        }

        var hdrpAsset = new FakeHDRenderPipelineAsset();
        UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = hdrpAsset;
        using (var badHdrp = SrpStereoReuseInstaller.TryInstallInternal(
            cfg,
            true,
            false,
            null,
            null,
            null,
            globalBridge,
            activeBackend,
            hdrpPipelineTypeOverride: typeof(IncompatibleHdrpPipeline),
            hdrpShadowManagerTypeOverride: typeof(IncompatibleMainLightPass),
            hdrpCameraTypeOverride: typeof(IncompatibleMainLightPass),
            hdrpXrSystemTypeOverride: typeof(IncompatibleMainLightPass),
            hdrpXrPassTypeOverride: typeof(IncompatibleMainLightPass)))
        {
            check(badHdrp == null && activeBackend.ActivePatchCount == 0,
                "Incompatible HDRP signatures fail closed and return null without throwing or leaking patches");
            using (var host = SrpCoordinatorRuntimeHost.CreateForInjector(cfg))
                check(!host.ShadowBridgeReady && !host.CullBridgeReady,
                    "Host reports ShadowBridgeReady==false and CullBridgeReady==false after HDRP fail-closed");
        }

        // 2. Built-in & Custom SRP fail closed
        UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = null;
        check(SrpStereoReuseInstaller.TryInstallInternal(cfg, true, false, null, null, null, globalBridge, activeBackend) == null,
            "Built-in pipeline fails closed cleanly");
        UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new FakeCustomRenderPipelineAsset();
        check(SrpStereoReuseInstaller.TryInstallInternal(cfg, true, false, null, null, null, globalBridge, activeBackend) == null,
            "Unknown Custom SRP fails closed cleanly");

        // 3. Stacked URP refuses reuse installation
        UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = urpAsset;
        check(SrpStereoReuseInstaller.TryInstallInternal(
            cfg, true, true, null, null, null, globalBridge, activeBackend,
            renderPipelineManagerTypeOverride: typeof(MockPollingOnlySrpManager),
            urpMainLightPassTypeOverride: typeof(FakeMainLightShadowCasterPass),
            urpPipelineTypeOverride: typeof(FakeUniversalRenderPipeline),
            scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext),
            cullingResultsTypeOverride: typeof(FakeCullingResults),
            cullingParametersTypeOverride: typeof(FakeScriptableCullingParameters),
            cameraTypeOverride: typeof(FakeSrpCameraApi)) == null,
            "Stacked URP refuses automatic stereo reuse installation");

        activeBackend.FailAfterRegistration = true;
        using (var failed = UrpShadowPassSuppressor.TryInstallInternal(
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline, globalBridge, null, activeBackend,
            typeof(FakeMainLightShadowCasterPass)))
            check(!activeBackend.FailAfterRegistration && failed == null && activeBackend.ActivePatchCount == 0,
                "Rollback removes a patch even when the backend throws after registration");

        var failedInstaller = SrpStereoReuseInstaller.TryInstallInternal(
            cfg, true, false, _ => throw new InvalidOperationException("log failure"), null, null, globalBridge, activeBackend,
            urpMainLightPassTypeOverride: typeof(FakeMainLightShadowCasterPass),
            urpPipelineTypeOverride: typeof(FakeUniversalRenderPipeline),
            scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext),
            cullingResultsTypeOverride: typeof(FakeCullingResults),
            cullingParametersTypeOverride: typeof(FakeScriptableCullingParameters),
            cameraTypeOverride: typeof(FakeSrpCameraApi));
        check(failedInstaller == null && SrpRendererHooks.CurrentHooks == null && activeBackend.ActivePatchCount == 0,
            "Installer rolls back registration and Harmony patches after a late failure");

        // 4. Pipeline asset swap triggers clean disposal & unpatch
        var swappedInstaller = SrpStereoReuseInstaller.TryInstallInternal(
            cfg, true, false, null, null, null, globalBridge, activeBackend,
            renderPipelineManagerTypeOverride: typeof(MockPollingOnlySrpManager),
            urpMainLightPassTypeOverride: typeof(FakeMainLightShadowCasterPass),
            urpPipelineTypeOverride: typeof(FakeUniversalRenderPipeline),
            scriptableRenderContextTypeOverride: typeof(FakeScriptableRenderContext),
            cullingResultsTypeOverride: typeof(FakeCullingResults),
            cullingParametersTypeOverride: typeof(FakeScriptableCullingParameters),
            cameraTypeOverride: typeof(FakeSrpCameraApi));
        check(swappedInstaller != null && swappedInstaller.IsActive && activeBackend.ActivePatchCount > 0,
            "URP installer active prior to pipeline asset swap");

        using (var host = SrpCoordinatorRuntimeHost.CreateForInjector(cfg))
        {
            check(host.ShadowBridgeReady && host.CullBridgeReady,
                "Host bridges ready prior to pipeline asset swap");

            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = new FakeUniversalRenderPipelineAsset();
            check(!swappedInstaller.ValidateOrDisposeOnPipelineSwap() && !swappedInstaller.IsActive &&
                  activeBackend.ActivePatchCount == 0 && !MockPollingOnlySrpManager.HasSubscribers,
                "ValidateOrDisposeOnPipelineSwap disposes and unpatches cleanly on asset swap");
            check(!host.ShadowBridgeReady && !host.CullBridgeReady,
                "Host immediately drops ShadowBridgeReady and CullBridgeReady after pipeline swap");
        }

        // 5. Env override resolution check (UGEVR_SRP_STEREO_REUSE=0 takes authoritative precedence)
        var disabledReuseCfg = new SrpCoordinatorConfig(true, true, false, false);
        check(!SrpStereoReuseInstaller.ResolveReuseEnabled(false, _ => null),
            "ResolveReuseEnabled stays false when config and env are off");
        check(SrpStereoReuseInstaller.ResolveReuseEnabled(true, _ => null),
            "ResolveReuseEnabled honors config=true when env is unset");
        check(SrpStereoReuseInstaller.ResolveReuseEnabled(false, k => k == SrpCoordinatorConfig.EnvStereoReuse ? "1" : null),
            "ResolveReuseEnabled honors UGEVR_SRP_STEREO_REUSE=1 over config=false");
        check(!SrpStereoReuseInstaller.ResolveReuseEnabled(true, k => k == SrpCoordinatorConfig.EnvStereoReuse ? "0" : null),
            "ResolveReuseEnabled honors UGEVR_SRP_STEREO_REUSE=0 over config=true");
        check(!SrpStereoReuseInstaller.IsReuseRequested(disabledReuseCfg, false, _ => null),
            "Reuse stays off by default when config and env are off");
        check(SrpStereoReuseInstaller.IsReuseRequested(disabledReuseCfg, true, _ => null),
            "EnableSrpStereoReuse config requests reuse when coordinator is enabled");
        check(SrpStereoReuseInstaller.IsReuseRequested(disabledReuseCfg, false, k => k == SrpCoordinatorConfig.EnvStereoReuse ? "1" : null),
            "UGEVR_SRP_STEREO_REUSE=1 env override requests reuse");
        check(!SrpStereoReuseInstaller.IsReuseRequested(disabledReuseCfg, true, k => k == SrpCoordinatorConfig.EnvStereoReuse ? "0" : null),
            "UGEVR_SRP_STEREO_REUSE=0 env override disables reuse");
        var killedCfg = SrpCoordinatorConfig.Resolve(true, true, true, true,
            k => k == SrpCoordinatorConfig.EnvStereoReuse ? "0" : null);
        check(killedCfg.Enabled && !killedCfg.SharedStereoCulling && !killedCfg.StereoShadowReuse,
            "UGEVR_SRP_STEREO_REUSE=0 globally disables individual shared culling and shadow reuse settings");
    }
}
