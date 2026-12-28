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
            public Action<object, object> PrefixInstanceArg;
            public PrefixInstanceRefLightDataDelegate PrefixInstanceRefLightData;
            public Func<object, bool> PrefixBoolInstance;
            public Func<object, bool> PrefixBoolArg0;
            public Func<object, object, bool> PrefixBoolInstanceArg;
            public Func<object, FakeCullingResults, object, bool> PrefixBoolInstanceCullArg;
            public Action<object> PostfixInstance;
            public Action<object, object> PostfixInstanceArg;
            public Action<object, bool> PostfixArg0RunOriginal;
            public Action<object, FakeCullingResults, object> PostfixInstanceCullArg;
            public Action<object, FakeCullingResults, object, bool> PostfixInstanceCullArgRunOriginal;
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
                else if (prefix.ReturnType == typeof(void) && ps.Length == 2)
                    rec.PrefixInstanceArg = (Action<object, object>)Delegate.CreateDelegate(typeof(Action<object, object>), prefix);
                else if (prefix.ReturnType == typeof(bool) && ps.Length == 1)
                {
                    var d = (Func<object, bool>)Delegate.CreateDelegate(typeof(Func<object, bool>), prefix);
                    if (ps[0].Name == "__0")
                        rec.PrefixBoolArg0 = d;
                    else
                        rec.PrefixBoolInstance = d;
                }
                else if (prefix.ReturnType == typeof(bool) && ps.Length == 2)
                    rec.PrefixBoolInstanceArg = (Func<object, object, bool>)Delegate.CreateDelegate(typeof(Func<object, object, bool>), prefix);
                else if (prefix.ReturnType == typeof(bool) && ps.Length == 3 && ps[1].ParameterType == typeof(FakeCullingResults))
                    rec.PrefixBoolInstanceCullArg = (Func<object, FakeCullingResults, object, bool>)Delegate.CreateDelegate(typeof(Func<object, FakeCullingResults, object, bool>), prefix);
            }

            if (postfix != null)
            {
                var ps = postfix.GetParameters();
                if (postfix.ReturnType == typeof(void) && ps.Length == 1)
                    rec.PostfixInstance = (Action<object>)Delegate.CreateDelegate(typeof(Action<object>), postfix);
                else if (postfix.ReturnType == typeof(void) && ps.Length == 2 && ps[1].ParameterType == typeof(bool))
                    rec.PostfixArg0RunOriginal = (Action<object, bool>)Delegate.CreateDelegate(typeof(Action<object, bool>), postfix);
                else if (postfix.ReturnType == typeof(void) && ps.Length == 2)
                    rec.PostfixInstanceArg = (Action<object, object>)Delegate.CreateDelegate(typeof(Action<object, object>), postfix);
                else if (postfix.ReturnType == typeof(void) && ps.Length == 3 && ps[1].ParameterType == typeof(FakeCullingResults))
                    rec.PostfixInstanceCullArg = (Action<object, FakeCullingResults, object>)Delegate.CreateDelegate(typeof(Action<object, FakeCullingResults, object>), postfix);
                else if (postfix.ReturnType == typeof(void) && ps.Length == 4 && ps[1].ParameterType == typeof(FakeCullingResults) && ps[3].ParameterType == typeof(bool))
                    rec.PostfixInstanceCullArgRunOriginal = (Action<object, FakeCullingResults, object, bool>)Delegate.CreateDelegate(typeof(Action<object, FakeCullingResults, object, bool>), postfix);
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
        static readonly MethodInfo SetLayoutOverrideMethod = typeof(FakeModernXRSystem).GetMethod(
            "SetLayoutOverride", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

        public static Action<FakeModernXRLayout, Camera> CurrentOverride;
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void SetLayoutOverride(Action<FakeModernXRLayout, Camera> action)
        {
            var hook = activeBackend != null ? activeBackend.Get(SetLayoutOverrideMethod) : null;
            if (hook != null && hook.PrefixBoolArg0 != null && !hook.PrefixBoolArg0(action))
                return;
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
            if (hook != null && ((hook.PrefixBoolArg0 != null && !hook.PrefixBoolArg0(cb)) ||
                                 (hook.PrefixBoolInstance != null && !hook.PrefixBoolInstance(cb))))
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
            if (hook != null && hook.PostfixInstanceCullArgRunOriginal != null)
                hook.PostfixInstanceCullArgRunOriginal(this, cull, hdCamera, runOriginal);
            else if (hook != null && hook.PostfixInstanceCullArg != null)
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

    // --- Realistic Fake Camera-Relative HDRP 7 Types (matching HDRP 7 IL with s_CameraRelativeRendering == 1) ---
#pragma warning disable 0649, 0414
    struct FakeHDViewConstants
    {
        public Vector3 worldSpaceCameraPos;
    }

    struct FakeHDShadowData
    {
        public Vector3 rot0;
        public Vector3 rot1;
        public Vector3 rot2;
        public Vector3 pos;
        public Vector4 proj;
        public Vector2 atlasOffset;
        public float worldTexelSize;
        public float normalBias;
        public Vector4 zBufferParam;
        public Vector4 shadowMapSize;
        public Vector4 shadowFilterParams0;
        public Vector3 cacheTranslationDelta;
        public float isInCachedAtlas;
        public Matrix4x4 shadowToWorld;
    }

    unsafe struct FakeCamRelHDDirectionalShadowData
    {
        public fixed float sphereCascades[16];
        public Vector4 cascadeDirection;
        public fixed float cascadeBorders[4];
        public float fadeScale;
        public float fadeBias;
    }

    sealed class FakeCamRelHDCamera
    {
        public Camera camera;
        public FakeHDViewConstants mainViewConstants;
        public FakeHdrpXRPass xr { get; set; }
    }

    sealed class FakeTypedComputeBuffer
    {
        public int UploadCount;
        public int LastListCount;
        public bool ThrowOnceOnArraySetData;
        public readonly FakeHDShadowData[] UploadedShadowDatas = new FakeHDShadowData[8];
        public FakeCamRelHDDirectionalShadowData UploadedDirData;

        public void SetData<T>(List<T> data) where T : struct
        {
            ++UploadCount;
            if (data == null) { LastListCount = 0; return; }
            LastListCount = data.Count;
            if (typeof(T) == typeof(FakeHDShadowData))
            {
                var typed = (List<FakeHDShadowData>)(object)data;
                int n = typed.Count < UploadedShadowDatas.Length ? typed.Count : UploadedShadowDatas.Length;
                for (int i = 0; i < n; ++i)
                    UploadedShadowDatas[i] = typed[i];
            }
        }

        public void SetData(Array data)
        {
            ++UploadCount;
            if (ThrowOnceOnArraySetData)
            {
                ThrowOnceOnArraySetData = false;
                throw new InvalidOperationException("Simulated directional shadow ComputeBuffer.SetData failure");
            }
            if (data is FakeCamRelHDDirectionalShadowData[] arr && arr.Length > 0)
                UploadedDirData = arr[0];
        }
    }

    sealed class FakeCamRelHDShadowManager
    {
        static readonly MethodInfo RenderShadowsMethod = typeof(FakeCamRelHDShadowManager).GetMethod("RenderShadows");
        static readonly MethodInfo SyncDataMethod = typeof(FakeCamRelHDShadowManager).GetMethod("SyncData");

        public int m_ShadowRequestCount = 4;
        public int m_CascadeCount = 3;
        public FakeHDShadowRequest[] m_ShadowRequests = new[]
        {
            new FakeHDShadowRequest { lightIndex = 0, shadowIndex = 0, shadowMapType = FakeHDShadowMapType.CascadedDirectional },
            new FakeHDShadowRequest { lightIndex = 0, shadowIndex = 1, shadowMapType = FakeHDShadowMapType.CascadedDirectional },
            new FakeHDShadowRequest { lightIndex = 0, shadowIndex = 2, shadowMapType = FakeHDShadowMapType.CascadedDirectional },
            new FakeHDShadowRequest { lightIndex = 0, shadowIndex = 3, shadowMapType = FakeHDShadowMapType.CascadedDirectional }
        };
        public List<FakeHDShadowData> m_ShadowDatas = new List<FakeHDShadowData>(4)
        {
            default(FakeHDShadowData), default(FakeHDShadowData), default(FakeHDShadowData), default(FakeHDShadowData)
        };
        public FakeCamRelHDDirectionalShadowData m_DirectionalShadowData = default(FakeCamRelHDDirectionalShadowData);
        public FakeCamRelHDDirectionalShadowData[] m_CachedDirectionalShadowData = new FakeCamRelHDDirectionalShadowData[1];
        public FakeTypedComputeBuffer m_ShadowDataBuffer = new FakeTypedComputeBuffer();
        public FakeTypedComputeBuffer m_DirectionalShadowDataBuffer = new FakeTypedComputeBuffer();
        public FakeHDShadowAtlas m_CascadeAtlas = new FakeHDShadowAtlas();
        public FakeHDShadowAtlas m_Atlas = new FakeHDShadowAtlas();

        public int RenderShadowsCalls;
        public int SyncDataCalls;
        public int BindResourcesCalls;
        public bool ThrowInSyncData;
        public bool ExternalPrefixSkipsRenderShadows;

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

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void RenderShadows(FakeScriptableRenderContext ctx, FakeCommandBuffer cmd, FakeCullingResults cull, FakeCamRelHDCamera hdCamera)
        {
            var hook = activeBackend != null ? activeBackend.Get(RenderShadowsMethod) : null;
            bool runOriginal = !ExternalPrefixSkipsRenderShadows;
            if (runOriginal && hook != null && hook.PrefixBoolInstanceCullArg != null)
                runOriginal = hook.PrefixBoolInstanceCullArg(this, cull, hdCamera);
            if (runOriginal)
            {
                ++RenderShadowsCalls;
                ++m_CascadeAtlas.DrawCount;
                ++m_Atlas.DrawCount;
            }
            if (hook != null && hook.PostfixInstanceCullArgRunOriginal != null)
                hook.PostfixInstanceCullArgRunOriginal(this, cull, hdCamera, runOriginal);
            else if (hook != null && hook.PostfixInstanceCullArg != null)
                hook.PostfixInstanceCullArg(this, cull, hdCamera);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void SyncData()
        {
            var hook = activeBackend != null ? activeBackend.Get(SyncDataMethod) : null;
            if (hook != null && hook.PrefixBoolInstance != null && !hook.PrefixBoolInstance(this))
                return;
            if (ThrowInSyncData)
                throw new InvalidOperationException("Simulated camera-relative SyncData exception");
            ++SyncDataCalls;
            m_ShadowDataBuffer.SetData(m_ShadowDatas);
            m_CachedDirectionalShadowData[0] = m_DirectionalShadowData;
            m_DirectionalShadowDataBuffer.SetData(m_CachedDirectionalShadowData);
            if (hook != null && hook.PostfixInstance != null)
                hook.PostfixInstance(this);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void BindResources(FakeCommandBuffer cmd)
        {
            ++BindResourcesCalls;
            ++m_CascadeAtlas.BindCount;
            ++m_Atlas.BindCount;
        }
    }

    sealed class FakeCamRelHDRenderPipeline
    {
        static readonly MethodInfo RenderShadowMapsMethod = typeof(FakeCamRelHDRenderPipeline).GetMethod("RenderShadowMaps");

        struct ShadowGlobalParameters
        {
            public FakeCamRelHDShadowManager shadowManager;
        }

        public readonly FakeCamRelHDShadowManager m_ShadowManager = new FakeCamRelHDShadowManager();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void RenderShadowMaps(FakeScriptableRenderContext ctx, FakeCommandBuffer cmd, FakeCullingResults cull, FakeCamRelHDCamera hdCamera)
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

        ShadowGlobalParameters PrepareShadowGlobalParameters(FakeCamRelHDCamera hdCamera)
            => new ShadowGlobalParameters { shadowManager = m_ShadowManager };

        void PushShadowGlobalParams(ref ShadowGlobalParameters param, FakeCommandBuffer cmd)
        {
            param.shadowManager.SyncData();
            param.shadowManager.BindResources(cmd);
        }
    }

    // --- Realistic Fake HDRP 14 (Lethal Company HDRP 14.0.12) RenderGraph + Class Culling Types ---
    struct FakeHdrp14ProbeCullResults
    {
        public List<int> m_VisibleProbes;
        public void Reset()
        {
            if (m_VisibleProbes == null) m_VisibleProbes = new List<int>(4);
            else m_VisibleProbes.Clear();
        }
    }

    sealed class FakeHdrp14DecalCullResult
    {
        public int DecalCount;
        public int ClearCalls;
        public void Clear() { DecalCount = 0; ++ClearCalls; }
    }

    // Supported pooled class HDCullingResults layout (unmanaged/CullingResults fields + deep-copied List probe wrapper).
    sealed class FakeHdrp14CullingResults
    {
        public FakeCullingResults cullingResults;
        public FakeCullingResults uiCullingResults;
        public FakeCullingResults? customPassCullingResults;
        public FakeHdrp14ProbeCullResults hdProbeCullingResults = new FakeHdrp14ProbeCullResults { m_VisibleProbes = new List<int>(4) };
        public int PoolTag;
        public bool InPool;
    }

    // Real HDRP 14 pooled class HDCullingResults carrying uncopyable DecalSystem.CullResult (must fail closed).
    sealed class FakeHdrp14CullingResultsWithDecals
    {
        public FakeCullingResults cullingResults;
        public FakeCullingResults uiCullingResults;
        public FakeCullingResults? customPassCullingResults;
        public FakeHdrp14ProbeCullResults hdProbeCullingResults = new FakeHdrp14ProbeCullResults { m_VisibleProbes = new List<int>(4) };
        public FakeHdrp14DecalCullResult decalCullResults = new FakeHdrp14DecalCullResult();
    }

    sealed class FakeHdrp14RenderPipelineWithDecals
    {
        public void Render(FakeScriptableRenderContext renderContext, List<Camera> cameras) { }
        public void ExecuteWithRenderGraph(FakeHdrp14Camera hdCamera, FakeCullingResults cullResults, FakeCommandBuffer cmd) { }
        bool PrepareAndCullCamera(Camera camera, FakeHdrp14Camera hdCamera, FakeScriptableRenderContext renderContext, ref FakeHdrp14CullingResultsWithDecals results)
            => TryCull(camera, hdCamera, renderContext, null, default(FakeScriptableCullingParameters), null, ref results);
        static bool TryCull(Camera camera, FakeHdrp14Camera hdCamera, FakeScriptableRenderContext renderContext, FakeHdrp14SkyManager skyManager,
            FakeScriptableCullingParameters cullingParams, FakeHDRenderPipelineAsset hdrp, ref FakeHdrp14CullingResultsWithDecals cullingResults) => true;
    }

    unsafe struct ShortSphereCascadesDirShadowData
    {
        public fixed float sphereCascades[8];
        public Vector3 cascadeDirection;
        public Vector4 cascadeBorders;
    }

    sealed class ShortSphereCascadesShadowManager
    {
        public int m_ShadowRequestCount = 4;
        public int m_CascadeCount = 3;
        public FakeHDShadowRequest[] m_ShadowRequests = new FakeHDShadowRequest[4];
        public List<FakeHDShadowData> m_ShadowDatas = new List<FakeHDShadowData>(4);
        public ShortSphereCascadesDirShadowData m_DirectionalShadowData = default(ShortSphereCascadesDirShadowData);
        public FakeTypedComputeBuffer m_ShadowDataBuffer = new FakeTypedComputeBuffer();
        public FakeTypedComputeBuffer m_DirectionalShadowDataBuffer = new FakeTypedComputeBuffer();
        public object m_CascadeAtlas = new object();
        public object m_Atlas = new object();
        public void RenderShadows(FakeScriptableRenderContext ctx, FakeCommandBuffer cmd, FakeCullingResults cullResults, FakeCamRelHDCamera cam) { }
        public void SyncData() { }
        public void BindResources(FakeCommandBuffer cmd) { }
    }

    sealed class FakeHdrp14SkyManager
    {
        public int UpdateSkySettingsCalls;
        public void UpdateCurrentSkySettings(FakeHdrp14Camera hdCamera)
        {
            ++UpdateSkySettingsCalls;
        }
    }

    sealed class FakeHdrp14Camera
    {
        public Camera camera;
        public FakeHDViewConstants mainViewConstants;
        public FakeModernXRPass xr { get; set; }
    }

    struct FakeHdrp14TextureHandle
    {
        public int HandleId;
        public bool IsValid => HandleId > 0;
    }

    struct FakeHdrp14ShaderVariablesGlobal
    {
        public int FrameIndex;
    }

    struct FakeHdrp14FrameSettings
    {
        public bool ShadowsEnabled;
    }

    struct FakeHdrp14ShadowResult
    {
        public FakeHdrp14TextureHandle directionalShadowResult;
        public FakeHdrp14TextureHandle punctualShadowResult;
    }

    sealed class FakeHdrp14RenderGraphContext
    {
        public FakeCommandBuffer cmd = new FakeCommandBuffer();
    }

    sealed class FakeHdrp14ShadowRequest
    {
        public int lightIndex;
        public int shadowIndex;
        public FakeHDShadowMapType shadowMapType;
        public bool isInCachedAtlas;
        public bool isMixedCached;
        public bool shouldUseCachedShadowData;
    }

    sealed class FakeHdrp14RenderGraph
    {
        public delegate void RenderFunc<TData>(TData data, FakeHdrp14RenderGraphContext ctx) where TData : class;

        readonly FakeHdrp14RenderGraphContext ctx = new FakeHdrp14RenderGraphContext();
        object pendingData;
        Delegate pendingFunc;
        MethodInfo pendingFuncMethod;

        public void RecordPass<TData>(TData data, RenderFunc<TData> func) where TData : class
        {
            pendingData = data;
            pendingFunc = func;
            pendingFuncMethod = func != null ? func.Method : null;
        }

        public bool SkipCallbackExecution;
        public bool ExternalPrefixSkipsCallback;
        public bool ThrowAndSwallowInCallback;
        public bool OverridePassDataMismatchOnNextExecute;
        readonly List<FakeHdrp14ShadowRequest> foreignRequests = new List<FakeHdrp14ShadowRequest>();

        public void ExecuteRecordedPass()
        {
            var data = pendingData;
            var func = pendingFunc;
            var method = pendingFuncMethod;
            pendingData = null;
            pendingFunc = null;
            pendingFuncMethod = null;
            if (func == null || SkipCallbackExecution) return;

            var passData = data as FakeHdrp14ShadowAtlas.RenderShadowMapsPassData;
            List<FakeHdrp14ShadowRequest> savedRequests = null;
            if (OverridePassDataMismatchOnNextExecute && passData != null)
            {
                OverridePassDataMismatchOnNextExecute = false;
                savedRequests = passData.shadowRequests;
                passData.shadowRequests = foreignRequests;
            }

            var hook = activeBackend != null && method != null ? activeBackend.Get(method) : null;
            try
            {
                bool runOriginal = !ExternalPrefixSkipsCallback;
                if (runOriginal && hook != null && hook.PrefixBoolArg0 != null && !hook.PrefixBoolArg0(data))
                    runOriginal = false;

                Exception caught = null;
                try
                {
                    if (runOriginal)
                    {
                        if (ThrowAndSwallowInCallback)
                            throw new InvalidOperationException("Simulated RenderGraph pass exception caught by RenderGraph");
                        var typed = func as RenderFunc<FakeHdrp14ShadowAtlas.RenderShadowMapsPassData>;
                        if (typed != null)
                            typed(passData, ctx);
                    }
                    // Harmony runs Postfixes whenever no exception was thrown, passing __runOriginal.
                    if (hook != null && hook.PostfixArg0RunOriginal != null)
                        hook.PostfixArg0RunOriginal(data, runOriginal);
                }
                catch (Exception ex)
                {
                    caught = ex;
                    if (!ThrowAndSwallowInCallback)
                        throw;
                }
                finally
                {
                    if (hook != null && hook.FinalizerInstanceEx != null)
                        hook.FinalizerInstanceEx(data, caught);
                }
            }
            finally
            {
                if (savedRequests != null && passData != null)
                    passData.shadowRequests = savedRequests;
            }
        }

        public void ClearPending()
        {
            pendingData = null;
            pendingFunc = null;
            pendingFuncMethod = null;
        }
    }

    class FakeHdrp14ShadowAtlas
    {
        public enum BlurAlgorithm { None = 0, EVSM = 1, IM = 2 }

        internal sealed class RenderShadowMapsPassData
        {
            public FakeHdrp14TextureHandle atlasTexture;
            public List<FakeHdrp14ShadowRequest> shadowRequests;
            public FakeHdrp14ShadowAtlas ownerAtlas;
        }

        static readonly MethodInfo RenderShadowMapsMethod = typeof(FakeHdrp14ShadowAtlas).GetMethod(
            "RenderShadowMaps", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        protected List<FakeHdrp14ShadowRequest> m_ShadowRequests = new List<FakeHdrp14ShadowRequest>(4);
        private bool m_UseSharedTexture = true;
        private BlurAlgorithm m_BlurAlgorithm = BlurAlgorithm.None;
        readonly RenderShadowMapsPassData cachedPassData = new RenderShadowMapsPassData();

        public int width { get; private set; } = 2048;
        public int height { get; private set; } = 2048;
        public int SharedHandleId = 77;
        public int DrawCount;
        public int PassRecordedCount;

        public void Configure(bool useShared, BlurAlgorithm blur, int w, int h)
        {
            m_UseSharedTexture = useShared;
            m_BlurAlgorithm = blur;
            width = w;
            height = h;
        }

        public List<FakeHdrp14ShadowRequest> Requests => m_ShadowRequests;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal FakeHdrp14TextureHandle RenderShadowMaps(
            FakeHdrp14RenderGraph renderGraph,
            FakeCullingResults cullResults,
            in FakeHdrp14ShaderVariablesGlobal globalCBData,
            FakeHdrp14FrameSettings frameSettings,
            string shadowPassName)
        {
            ++PassRecordedCount;
            var handle = new FakeHdrp14TextureHandle { HandleId = m_UseSharedTexture ? SharedHandleId : 99 };
            cachedPassData.atlasTexture = handle;
            cachedPassData.shadowRequests = m_ShadowRequests;
            cachedPassData.ownerAtlas = this;

            // Real compiler-generated <>c.<RenderShadowMaps>b__* lambda discovered via IL ldftn scan!
            renderGraph.RecordPass(cachedPassData, (data, ctx) =>
            {
                ++data.ownerAtlas.DrawCount;
            });

            var hook = activeBackend != null ? activeBackend.Get(RenderShadowMapsMethod) : null;
            if (hook != null && hook.PostfixInstance != null)
                hook.PostfixInstance(this);
            return handle;
        }
    }

    sealed class FakeHdrp14DynamicShadowAtlas : FakeHdrp14ShadowAtlas { }

    sealed class FakeHdrp14ShadowManager
    {
        static readonly MethodInfo PrepareGpuMethod = typeof(FakeHdrp14ShadowManager).GetMethod("PrepareGPUShadowDatas");
        static readonly MethodInfo RenderShadowsMethod = typeof(FakeHdrp14ShadowManager).GetMethod("RenderShadows");

        public int m_ShadowRequestCount = 4;
        public int m_CascadeCount = 3;
        public FakeHdrp14ShadowRequest[] m_ShadowRequests = new[]
        {
            new FakeHdrp14ShadowRequest { lightIndex = 0, shadowIndex = 0, shadowMapType = FakeHDShadowMapType.CascadedDirectional },
            new FakeHdrp14ShadowRequest { lightIndex = 0, shadowIndex = 1, shadowMapType = FakeHDShadowMapType.CascadedDirectional },
            new FakeHdrp14ShadowRequest { lightIndex = 0, shadowIndex = 2, shadowMapType = FakeHDShadowMapType.CascadedDirectional },
            new FakeHdrp14ShadowRequest { lightIndex = 0, shadowIndex = 3, shadowMapType = FakeHDShadowMapType.CascadedDirectional }
        };
        public List<FakeHDShadowData> m_ShadowDatas = new List<FakeHDShadowData>(4)
        {
            default(FakeHDShadowData), default(FakeHDShadowData), default(FakeHDShadowData), default(FakeHDShadowData)
        };
        public FakeCamRelHDDirectionalShadowData m_DirectionalShadowData = default(FakeCamRelHDDirectionalShadowData);
        public FakeCamRelHDDirectionalShadowData[] m_CachedDirectionalShadowData = new FakeCamRelHDDirectionalShadowData[1];
        public FakeTypedComputeBuffer m_ShadowDataBuffer = new FakeTypedComputeBuffer();
        public FakeTypedComputeBuffer m_DirectionalShadowDataBuffer = new FakeTypedComputeBuffer();
        public FakeHdrp14DynamicShadowAtlas m_CascadeAtlas = new FakeHdrp14DynamicShadowAtlas();
        public FakeHdrp14DynamicShadowAtlas m_Atlas = new FakeHdrp14DynamicShadowAtlas();

        public int PrepareGpuCalls;
        public int PushGlobalCalls;
        public int RenderShadowsCalls;

        public FakeHdrp14ShadowManager()
        {
            for (int i = 0; i < 4; ++i)
                m_CascadeAtlas.Requests.Add(m_ShadowRequests[i]);
        }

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

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void PrepareGPUShadowDatas(FakeCullingResults cullResults, FakeHdrp14Camera camera)
        {
            ++PrepareGpuCalls;
            m_ShadowDataBuffer.SetData(m_ShadowDatas);
            m_CachedDirectionalShadowData[0] = m_DirectionalShadowData;
            m_DirectionalShadowDataBuffer.SetData(m_CachedDirectionalShadowData);

            var hook = activeBackend != null ? activeBackend.Get(PrepareGpuMethod) : null;
            if (hook != null && hook.PostfixInstanceCullArg != null)
                hook.PostfixInstanceCullArg(this, cullResults, camera);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void PushGlobalParameters(FakeCommandBuffer cmd)
        {
            ++PushGlobalCalls;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void RenderShadows(
            FakeHdrp14RenderGraph renderGraph,
            in FakeHdrp14ShaderVariablesGlobal globalCB,
            FakeHdrp14Camera hdCamera,
            FakeCullingResults cullResults,
            ref FakeHdrp14ShadowResult result)
        {
            var hook = activeBackend != null ? activeBackend.Get(RenderShadowsMethod) : null;
            if (hook != null && hook.PrefixInstanceArg != null)
                hook.PrefixInstanceArg(this, hdCamera);

            ++RenderShadowsCalls;
            var frameSettings = new FakeHdrp14FrameSettings { ShadowsEnabled = true };
            if (m_ShadowRequestCount > 0 && m_CascadeAtlas.Requests.Count > 0)
                result.directionalShadowResult = m_CascadeAtlas.RenderShadowMaps(renderGraph, cullResults, in globalCB, frameSettings, "Directional Light Shadows rendering");

            if (hook != null && hook.PostfixInstanceArg != null)
                hook.PostfixInstanceArg(this, hdCamera);
        }
    }

    sealed class FakeHdrp14RenderPipeline
    {
        static readonly MethodInfo RenderListMethod = typeof(FakeHdrp14RenderPipeline).GetMethod(
            "Render", new[] { typeof(FakeScriptableRenderContext), typeof(List<Camera>) });
        static readonly MethodInfo PrepareAndCullMethod = typeof(FakeHdrp14RenderPipeline).GetMethod(
            "PrepareAndCullCamera", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        static readonly MethodInfo ExecuteRgMethod = typeof(FakeHdrp14RenderPipeline).GetMethod(
            "ExecuteWithRenderGraph", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        public readonly FakeHdrp14ShadowManager m_ShadowManager = new FakeHdrp14ShadowManager();
        public readonly FakeHdrp14SkyManager m_SkyManager = new FakeHdrp14SkyManager();
        public readonly FakeHDRenderPipelineAsset m_Asset = new FakeHDRenderPipelineAsset();
        public readonly FakeHdrp14RenderGraph m_RenderGraph = new FakeHdrp14RenderGraph();

        // Preallocated pooled FakeHdrp14CullingResults containers (simulating HDRP 14 ObjectPool<HDCullingResults>).
        readonly FakeHdrp14CullingResults[] cullPool = new[]
        {
            new FakeHdrp14CullingResults { PoolTag = 1 },
            new FakeHdrp14CullingResults { PoolTag = 2 }
        };
        readonly FakeHdrp14Camera[] cachedHdCameras = new[]
        {
            new FakeHdrp14Camera { xr = new FakeModernXRPass() },
            new FakeHdrp14Camera { xr = new FakeModernXRPass() }
        };
        public readonly FakeHdrp14CullingResults[] LastCapturedContainers = new FakeHdrp14CullingResults[2];
        public readonly List<int>[] LastProbeLists = new List<int>[2];
        public readonly int[] LastProbeCountsBeforeRelease = new int[2];
        public readonly int[] LastSeenLightIds = new int[2];
        public int DoubleReleaseErrors;
        public bool ThrowInExecuteRenderGraph;
        public FakeHdrp14ShadowResult LastShadowResult;
        public Action<int, FakeHdrp14RenderPipeline> PerCameraCallback;

        public static int TotalTryCullCalls;
        public static int NextCullLightId = 5000;

        public void Render(FakeScriptableRenderContext renderContext, Camera[] cameras)
        {
            Render(renderContext, new List<Camera>(cameras));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Render(FakeScriptableRenderContext renderContext, List<Camera> cameras)
        {
            var hook = activeBackend != null ? activeBackend.Get(RenderListMethod) : null;
            if (hook != null && hook.PrefixVoid != null)
                hook.PrefixVoid();
            Exception caught = null;
            try
            {
                int n = cameras.Count < 2 ? cameras.Count : 2;
                for (int i = 0; i < n; ++i)
                {
                    if (PerCameraCallback != null)
                        PerCameraCallback(i, this);
                    var container = cullPool[i];
                    container.InPool = false;
                    container.hdProbeCullingResults.Reset();
                    var hdCam = cachedHdCameras[i];
                    hdCam.camera = cameras[i];
                    PrepareAndCullCamera(cameras[i], hdCam, renderContext, ref container);
                    int slot = cameras[i].name == "RightEye" ? 1 : 0;
                    LastCapturedContainers[slot] = container;
                    LastProbeLists[slot] = container.hdProbeCullingResults.m_VisibleProbes;
                }

                // Execute then EndRenderRequest in Eye 0 -> Eye 1 order (exact HDRP 14 loop!).
                // Release the container actually returned by PrepareAndCullCamera (never bypassing ref writes)
                // and reset Eye 0's probes before reading Eye 1's probes so any aliasing is caught immediately!
                for (int i = 0; i < n; ++i)
                {
                    int slot = cameras[i].name == "RightEye" ? 1 : 0;
                    var container = LastCapturedContainers[slot];
                    LastSeenLightIds[slot] = container.cullingResults.visibleLights.Length > 0
                        ? container.cullingResults.visibleLights[0].m_InstanceId
                        : 0;
                    LastProbeCountsBeforeRelease[slot] = container.hdProbeCullingResults.m_VisibleProbes != null
                        ? container.hdProbeCullingResults.m_VisibleProbes.Count
                        : 0;
                    EndRenderRequest(container);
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
        bool PrepareAndCullCamera(Camera camera, FakeHdrp14Camera hdCamera, FakeScriptableRenderContext renderContext, ref FakeHdrp14CullingResults results)
        {
            var hook = activeBackend != null ? activeBackend.Get(PrepareAndCullMethod) : null;
            var intercept = hook != null
                ? hook.CullInterceptor as HdrpTryCullInterceptor<FakeHdrp14Camera, FakeScriptableRenderContext, FakeHdrp14SkyManager, FakeScriptableCullingParameters, FakeHDRenderPipelineAsset, FakeHdrp14CullingResults>.TryCullDelegate
                : null;
            var cullParams = new FakeScriptableCullingParameters { CullingMask = camera.cullingMask };
            if (intercept != null)
                return intercept(camera, hdCamera, renderContext, m_SkyManager, cullParams, m_Asset, ref results);
            return TryCull(camera, hdCamera, renderContext, m_SkyManager, cullParams, m_Asset, ref results);
        }

        void EndRenderRequest(FakeHdrp14CullingResults container)
        {
            if (container.InPool)
                ++DoubleReleaseErrors;
            container.hdProbeCullingResults.Reset();
            container.InPool = true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void ExecuteWithRenderGraph(
            FakeHdrp14Camera hdCamera,
            FakeCullingResults cullResults,
            FakeCommandBuffer cmd)
        {
            var hook = activeBackend != null ? activeBackend.Get(ExecuteRgMethod) : null;
            Exception caught = null;
            try
            {
                m_ShadowManager.PushGlobalParameters(cmd);
                var globalCb = new FakeHdrp14ShaderVariablesGlobal { FrameIndex = 1 };
                var shadowResult = default(FakeHdrp14ShadowResult);
                m_ShadowManager.RenderShadows(m_RenderGraph, in globalCb, hdCamera, cullResults, ref shadowResult);
                LastShadowResult = shadowResult;
                if (ThrowInExecuteRenderGraph)
                    throw new InvalidOperationException("Simulated ExecuteWithRenderGraph exception");
                m_RenderGraph.ExecuteRecordedPass();
            }
            catch (Exception ex)
            {
                caught = ex;
                m_RenderGraph.ClearPending();
                throw;
            }
            finally
            {
                if (hook != null && hook.FinalizerEx != null)
                    hook.FinalizerEx(caught);
            }
        }

        static readonly FakeNativeArray<FakeVisibleLight> PoolLightA =
            new FakeNativeArray<FakeVisibleLight>(new[] { new FakeVisibleLight { m_InstanceId = 5001 } });
        static readonly FakeNativeArray<FakeVisibleLight> PoolLightB =
            new FakeNativeArray<FakeVisibleLight>(new[] { new FakeVisibleLight { m_InstanceId = 5002 } });

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool TryCull(
            Camera camera,
            FakeHdrp14Camera hdCamera,
            FakeScriptableRenderContext renderContext,
            FakeHdrp14SkyManager skyManager,
            FakeScriptableCullingParameters cullingParams,
            FakeHDRenderPipelineAsset hdrp,
            ref FakeHdrp14CullingResults cullingResults)
        {
            ++TotalTryCullCalls;
            cullingResults.cullingResults = new FakeCullingResults
            {
                visibleLights = (TotalTryCullCalls & 1) == 1 ? PoolLightA : PoolLightB
            };
            cullingResults.hdProbeCullingResults.Reset();
            cullingResults.hdProbeCullingResults.m_VisibleProbes.Add(101);
            cullingResults.hdProbeCullingResults.m_VisibleProbes.Add(102);
            cullingResults.hdProbeCullingResults.m_VisibleProbes.Add(103);
            return true;
        }
    }

    // Broken HDRP 14 RenderGraph double without RenderShadowMaps lambda (verifies fail-closed).
    class BrokenHdrp14ShadowAtlas
    {
        protected List<FakeHdrp14ShadowRequest> m_ShadowRequests = new List<FakeHdrp14ShadowRequest>();
        private bool m_UseSharedTexture = true;
        private int m_BlurAlgorithm = 0;
        public int width => 2048;
        public int height => 2048;
        internal FakeHdrp14TextureHandle RenderShadowMaps(
            FakeHdrp14RenderGraph renderGraph,
            FakeCullingResults cullResults,
            in FakeHdrp14ShaderVariablesGlobal globalCBData,
            FakeHdrp14FrameSettings frameSettings,
            string shadowPassName)
            => default(FakeHdrp14TextureHandle);
    }

    sealed class BrokenHdrp14ShadowManager
    {
        public int m_ShadowRequestCount = 4;
        public int m_CascadeCount = 3;
        public FakeHdrp14ShadowRequest[] m_ShadowRequests = new FakeHdrp14ShadowRequest[4];
        public List<FakeHDShadowData> m_ShadowDatas = new List<FakeHDShadowData>();
        public FakeCamRelHDDirectionalShadowData m_DirectionalShadowData;
        public FakeCamRelHDDirectionalShadowData[] m_CachedDirectionalShadowData = new FakeCamRelHDDirectionalShadowData[1];
        public FakeTypedComputeBuffer m_ShadowDataBuffer = new FakeTypedComputeBuffer();
        public FakeTypedComputeBuffer m_DirectionalShadowDataBuffer = new FakeTypedComputeBuffer();
        public BrokenHdrp14ShadowAtlas m_CascadeAtlas = new BrokenHdrp14ShadowAtlas();
        public BrokenHdrp14ShadowAtlas m_Atlas = new BrokenHdrp14ShadowAtlas();

        public void PrepareGPUShadowDatas(FakeCullingResults cullResults, FakeHdrp14Camera camera) { }
        public void PushGlobalParameters(FakeCommandBuffer cmd) { }
        public void RenderShadows(FakeHdrp14RenderGraph rg, in FakeHdrp14ShaderVariablesGlobal cb, FakeHdrp14Camera cam, FakeCullingResults cull, ref FakeHdrp14ShadowResult result) { }
    }
#pragma warning restore 0649, 0414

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
            RunHdrpCameraRelativeChecks(check);
            RunHdrp14RenderGraphChecks(check);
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
        // Camera-relative HDRP missing required mainViewConstants / m_ShadowDatas fields MUST fail closed!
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
                "Camera-relative HDRP lacking mainViewConstants / m_ShadowDatas fails closed for shadow reuse");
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

    static float V3Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
    static float V3Mag(Vector3 v) => (float)Math.Sqrt(v.x * v.x + v.y * v.y + v.z * v.z);
    static float V2Mag(Vector2 a, Vector2 b)
    {
        float dx = a.x - b.x, dy = a.y - b.y;
        return (float)Math.Sqrt(dx * dx + dy * dy);
    }
    static Vector3 V3Norm(Vector3 v)
    {
        float m = V3Mag(v);
        return m > 1e-7f ? new Vector3(v.x / m, v.y / m, v.z / m) : default(Vector3);
    }
    static Vector3 V3Cross(Vector3 a, Vector3 b)
        => new Vector3(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);

    static Matrix4x4 MatIdentity()
    {
        var m = new Matrix4x4();
        m[0, 0] = 1f; m[1, 1] = 1f; m[2, 2] = 1f; m[3, 3] = 1f;
        return m;
    }

    static Matrix4x4 MatTranspose(Matrix4x4 a)
    {
        var r = new Matrix4x4();
        for (int i = 0; i < 4; ++i)
            for (int j = 0; j < 4; ++j)
                r[i, j] = a[j, i];
        return r;
    }

    static FakeHDShadowData BuildRealisticHdrpCameraRelativeShadowData(int cascadeIndex, Vector3 camPos, float eyeSalt)
    {
        // Build an orthonormal tilted directional light view basis (simulating a real 3D sun direction).
        Vector3 forward = V3Norm(new Vector3(0.35f, -0.82f, 0.453f));
        Vector3 upRef = new Vector3(0f, 1f, 0f);
        Vector3 right = V3Norm(V3Cross(upRef, forward));
        Vector3 up = V3Norm(V3Cross(forward, right));

        Vector3 lightAnchorW = new Vector3(
            5.0f + cascadeIndex * 3.5f + eyeSalt,
            25.0f + cascadeIndex * 2.0f,
            -12.0f - cascadeIndex * 4.2f);

        // World-space view matrix V_W (rows = right, up, -forward; translation = -R * lightAnchorW)
        Matrix4x4 viewW = MatIdentity();
        viewW[0, 0] = right.x;    viewW[0, 1] = right.y;    viewW[0, 2] = right.z;    viewW[0, 3] = -V3Dot(right, lightAnchorW);
        viewW[1, 0] = up.x;       viewW[1, 1] = up.y;       viewW[1, 2] = up.z;       viewW[1, 3] = -V3Dot(up, lightAnchorW);
        viewW[2, 0] = -forward.x; viewW[2, 1] = -forward.y; viewW[2, 2] = -forward.z; viewW[2, 3] = V3Dot(forward, lightAnchorW);

        // Mirror HDRP CoreMatrixUtils.MatrixTimesTranslation(ref view, camPos): V_cam = V_W * T(+camPos)
        Matrix4x4 viewCam = viewW;
        viewCam[0, 3] += viewCam[0, 0] * camPos.x + viewCam[0, 1] * camPos.y + viewCam[0, 2] * camPos.z;
        viewCam[1, 3] += viewCam[1, 0] * camPos.x + viewCam[1, 1] * camPos.y + viewCam[1, 2] * camPos.z;
        viewCam[2, 3] += viewCam[2, 0] * camPos.x + viewCam[2, 1] * camPos.y + viewCam[2, 2] * camPos.z;

        // Ortho projection matrix for this cascade
        float scale = 1.0f / (10.0f + cascadeIndex * 18.0f);
        float zScale = -0.005f;
        float zOffset = 0.5f;
        Matrix4x4 projMat = MatIdentity();
        projMat[0, 0] = scale;
        projMat[1, 1] = scale;
        projMat[2, 2] = zScale;
        projMat[2, 3] = zOffset;

        // Exact analytic inverse of rigid-view * ortho-proj:
        // invViewW = [R^T | lightAnchorW; 0 0 0 1], invProj = diag(1/scale, 1/scale, 1/zScale, 1) with m23 = -zOffset/zScale
        Matrix4x4 invViewW = MatIdentity();
        invViewW[0, 0] = right.x; invViewW[0, 1] = up.x; invViewW[0, 2] = -forward.x; invViewW[0, 3] = lightAnchorW.x;
        invViewW[1, 0] = right.y; invViewW[1, 1] = up.y; invViewW[1, 2] = -forward.y; invViewW[1, 3] = lightAnchorW.y;
        invViewW[2, 0] = right.z; invViewW[2, 1] = up.z; invViewW[2, 2] = -forward.z; invViewW[2, 3] = lightAnchorW.z;

        Matrix4x4 invProj = MatIdentity();
        invProj[0, 0] = 1f / scale;
        invProj[1, 1] = 1f / scale;
        invProj[2, 2] = 1f / zScale;
        invProj[2, 3] = -zOffset / zScale;

        // invVP_W = invViewW * invProj, then CoreMatrixUtils.TranslationTimesMatrix(ref invVP, -camPos)
        Matrix4x4 invVpCam = invViewW * invProj;
        for (int col = 0; col < 4; ++col)
        {
            float m3 = invVpCam[3, col];
            invVpCam[0, col] += -camPos.x * m3;
            invVpCam[1, col] += -camPos.y * m3;
            invVpCam[2, col] += -camPos.z * m3;
        }

        // HDRP stores shadowToWorld = invViewProjection.transpose
        return new FakeHDShadowData
        {
            rot0 = new Vector3(viewCam[0, 0], viewCam[0, 1], viewCam[0, 2]),
            rot1 = new Vector3(viewCam[1, 0], viewCam[1, 1], viewCam[1, 2]),
            rot2 = new Vector3(viewCam[2, 0], viewCam[2, 1], viewCam[2, 2]),
            pos = new Vector3(viewCam[0, 3], viewCam[1, 3], viewCam[2, 3]),
            proj = new Vector4 { x = projMat[0, 0], y = projMat[1, 1], z = projMat[2, 2], w = projMat[2, 3] },
            atlasOffset = new Vector2((cascadeIndex & 1) * 0.5f, (cascadeIndex >> 1) * 0.5f),
            worldTexelSize = 0.02f * (cascadeIndex + 1),
            normalBias = 0.5f,
            shadowMapSize = new Vector4 { x = 0.5f, y = 0.5f, z = 2f, w = 2f },
            shadowToWorld = MatTranspose(invVpCam)
        };
    }

    static unsafe void AssertExactZeroIpdShadowShift(
        Action<bool, string> check,
        string label,
        FakeHDShadowData[] eye0Data,
        FakeCamRelHDDirectionalShadowData eye0Dir,
        Vector3 leftCamPos,
        FakeHDShadowData[] eye1ShiftedData,
        FakeCamRelHDDirectionalShadowData eye1ShiftedDir,
        Vector3 rightCamPos)
    {
        Vector3[] worldTestPoints = new[]
        {
            new Vector3(15.2f, 0.5f, -30.1f),
            new Vector3(-4.8f, 3.2f, -12.7f),
            new Vector3(42.0f, -2.5f, 11.4f)
        };

        float maxLightSpaceErr = 0f;
        float maxUvErr = 0f;
        float maxSphereDistErr = 0f;
        float maxReconstructErr = 0f;

        for (int c = 0; c < 4; ++c)
        {
            var d0 = eye0Data[c];
            var d1 = eye1ShiftedData[c];

            Vector4 s0, s1;
            {
                float* p0 = eye0Dir.sphereCascades;
                float* p1 = eye1ShiftedDir.sphereCascades;
                int o = c * 4;
                s0 = new Vector4 { x = p0[o + 0], y = p0[o + 1], z = p0[o + 2], w = p0[o + 3] };
                s1 = new Vector4 { x = p1[o + 0], y = p1[o + 1], z = p1[o + 2], w = p1[o + 3] };
            }
            check(Math.Abs(s0.w - s1.w) < 1e-5f, label + ": cascade " + c + " radius^2 preserved");

            for (int pi = 0; pi < worldTestPoints.Length; ++pi)
            {
                Vector3 pw = worldTestPoints[pi];
                Vector3 p0 = pw - leftCamPos;
                Vector3 p1 = pw - rightCamPos;

                // 1. Light-space XYZ (exact HDRP EvalShadow_GetTexcoordsAtlas)
                Vector3 l0 = new Vector3(
                    V3Dot(p0, d0.rot0) + d0.pos.x,
                    V3Dot(p0, d0.rot1) + d0.pos.y,
                    V3Dot(p0, d0.rot2) + d0.pos.z);
                Vector3 l1 = new Vector3(
                    V3Dot(p1, d1.rot0) + d1.pos.x,
                    V3Dot(p1, d1.rot1) + d1.pos.y,
                    V3Dot(p1, d1.rot2) + d1.pos.z);
                float lsErr = V3Mag(l0 - l1);
                if (lsErr > maxLightSpaceErr) maxLightSpaceErr = lsErr;

                // 2. Shadow atlas UV & depth
                Vector3 clip0 = new Vector3(l0.x * d0.proj.x, l0.y * d0.proj.y, l0.z * d0.proj.z + d0.proj.w);
                Vector3 clip1 = new Vector3(l1.x * d1.proj.x, l1.y * d1.proj.y, l1.z * d1.proj.z + d1.proj.w);
                Vector2 uv0 = new Vector2((clip0.x * 0.5f + 0.5f) * d0.shadowMapSize.x + d0.atlasOffset.x,
                                          (clip0.y * 0.5f + 0.5f) * d0.shadowMapSize.y + d0.atlasOffset.y);
                Vector2 uv1 = new Vector2((clip1.x * 0.5f + 0.5f) * d1.shadowMapSize.x + d1.atlasOffset.x,
                                          (clip1.y * 0.5f + 0.5f) * d1.shadowMapSize.y + d1.atlasOffset.y);
                float uvErr = V2Mag(uv0, uv1) + Math.Abs(clip0.z - clip1.z);
                if (uvErr > maxUvErr) maxUvErr = uvErr;

                // 3. Cascade selection sphere squared distance (|P_cam - sphere.xyz|^2)
                Vector3 ds0 = new Vector3(p0.x - s0.x, p0.y - s0.y, p0.z - s0.z);
                Vector3 ds1 = new Vector3(p1.x - s1.x, p1.y - s1.y, p1.z - s1.z);
                float sphErr = Math.Abs(V3Dot(ds0, ds0) - V3Dot(ds1, ds1));
                if (sphErr > maxSphereDistErr) maxSphereDistErr = sphErr;

                // 4. Inverse shadowToWorld reconstruction (HLSL mul(float4(clip, 1), shadowToWorld) + camPos == P_W)
                Vector4 sc0 = new Vector4 { x = clip0.x, y = clip0.y, z = clip0.z, w = 1f };
                Vector4 sc1 = new Vector4 { x = clip1.x, y = clip1.y, z = clip1.z, w = 1f };
                Vector3 rec0 = MulRowVectorMatrix3(sc0, d0.shadowToWorld) + leftCamPos;
                Vector3 rec1 = MulRowVectorMatrix3(sc1, d1.shadowToWorld) + rightCamPos;
                float recErr = V3Mag(rec0 - pw) + V3Mag(rec1 - pw);
                if (recErr > maxReconstructErr) maxReconstructErr = recErr;
            }
        }

        check(maxLightSpaceErr < 1e-4f, label + ": Eye 0 and Eye 1 light-space coords match identically (maxErr=" + maxLightSpaceErr + ")");
        check(maxUvErr < 1e-4f, label + ": Eye 0 and Eye 1 shadow atlas UV & depth match with 0 IPD shift (maxErr=" + maxUvErr + ")");
        check(maxSphereDistErr < 1e-3f, label + ": Eye 0 and Eye 1 cascade sphere selection matches identically (maxErr=" + maxSphereDistErr + ")");
        check(maxReconstructErr < 1e-3f, label + ": Eye 0 and Eye 1 shadowToWorld reconstruct identical world point P_W (maxErr=" + maxReconstructErr + ")");
    }

    static Vector3 MulRowVectorMatrix3(Vector4 v, Matrix4x4 m)
    {
        float w = v.x * m[0, 3] + v.y * m[1, 3] + v.z * m[2, 3] + v.w * m[3, 3];
        float invW = Math.Abs(w) > 1e-7f ? (1f / w) : 1f;
        return new Vector3(
            (v.x * m[0, 0] + v.y * m[1, 0] + v.z * m[2, 0] + v.w * m[3, 0]) * invW,
            (v.x * m[0, 1] + v.y * m[1, 1] + v.z * m[2, 1] + v.w * m[3, 1]) * invW,
            (v.x * m[0, 2] + v.y * m[1, 2] + v.z * m[2, 2] + v.w * m[3, 2]) * invW);
    }

    static void PopulateCamRelSpheres(SrpCoordinatorRuntimeHost host, Action<int, float, float, float, float> setter, Vector3 camPos, float radiusScale = 1.02f)
    {
        int count = host.Coordinator.PlannedCascadeCount;
        for (int c = 0; c < count; ++c)
        {
            var s = host.Coordinator.GetPlannedCascade(c).CullingSphere;
            setter(
                c,
                (float)s.Center.X - camPos.x,
                (float)s.Center.Y - camPos.y,
                (float)s.Center.Z - camPos.z,
                (float)(s.Radius * radiusScale));
        }
    }

    static void RunHdrpCameraRelativeChecks(Action<bool, string> check)
    {
        var hdrpAsset = new FakeHDRenderPipelineAsset();
        UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = hdrpAsset;
        var globalBridge = new FakeShadowGlobalBridge();
        globalBridge.SetGlobalTexture(globalBridge.PropertyToId("_ShadowmapAtlas"), new FakeShadowTexture("hdrp_camrel_atlas", 4096, 4096, 56));
        var cfg = new SrpCoordinatorConfig(true, false, false, true);

        using (var installer = SrpStereoReuseInstaller.TryInstallInternal(
            cfg,
            true,
            false,
            null,
            null,
            null,
            globalBridge,
            activeBackend,
            hdrpPipelineTypeOverride: typeof(FakeCamRelHDRenderPipeline),
            hdrpShadowManagerTypeOverride: typeof(FakeCamRelHDShadowManager),
            hdrpCameraTypeOverride: typeof(FakeCamRelHDCamera),
            hdrpShaderConfigTypeOverride: typeof(FakeHdrpCameraRelativeShaderConfig)))
        {
            check(installer != null && installer.IsActive && installer.ShadowInstalled,
                "Camera-relative HDRP 7 installer activates shadow reuse cleanly");
            var suppressor = installer.ShadowSuppressor as HdrpShadowPassSuppressor;
            check(suppressor != null && suppressor.IsCameraRelative && !suppressor.IsRenderGraphMode,
                "Camera-relative HDRP 7 suppressor reports IsCameraRelative==true, IsRenderGraphMode==false");

            var hdrp = new FakeCamRelHDRenderPipeline();
            var leftCam = new Camera { name = "LeftEye", enabled = true, cullingMask = 0x7F, nearClipPlane = 0.05f, farClipPlane = 200f, useOcclusionCulling = false };
            var rightCam = new Camera { name = "RightEye", enabled = true, cullingMask = 0x7F, nearClipPlane = 0.05f, farClipPlane = 200f, useOcclusionCulling = false };
            Vector3 leftCamPos = new Vector3(12.4f, 1.75f, -38.2f);
            Vector3 rightCamPos = new Vector3(12.464f, 1.75f, -38.185f);
            var leftPose = new RigidPose(new Position(leftCamPos.x, leftCamPos.y, leftCamPos.z), Orientation.Identity);
            var rightPose = new RigidPose(new Position(rightCamPos.x, rightCamPos.y, rightCamPos.z), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.0, 0.9, -0.95, 0.95, 0.05, 200.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.9, 1.0, -0.95, 0.95, 0.05, 200.0);
            var ctx = default(FakeScriptableRenderContext);
            var cmd = new FakeCommandBuffer();
            var dummyCull = new FakeCullingResults
            {
                visibleLights = new FakeNativeArray<FakeVisibleLight>(new[] { new FakeVisibleLight { m_InstanceId = 3001 } })
            };
            var leftHdCam = new FakeCamRelHDCamera { camera = leftCam, mainViewConstants = new FakeHDViewConstants { worldSpaceCameraPos = leftCamPos } };
            var rightHdCam = new FakeCamRelHDCamera { camera = rightCam, mainViewConstants = new FakeHDViewConstants { worldSpaceCameraPos = rightCamPos } };
            const ulong lightHash = 0xA1B2C3D4E5F60718UL;

            using (var host = SrpCoordinatorRuntimeHost.CreateForInjector(cfg))
            {
                check(host != null && host.ShadowBridgeReady,
                    "Host reports ShadowBridgeReady==true for camera-relative HDRP 7");

                // 1. Exact mathematical 0-IPD-shift verification + CPU buffer restoration!
                var eye0DataSnapshot = new FakeHDShadowData[4];
                FakeCamRelHDDirectionalShadowData eye0DirSnapshot;
                var eye1OriginalData = new FakeHDShadowData[4];
                using (var pair = host.BeginPair(1, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 1, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        for (int c = 0; c < 4; ++c)
                        {
                            var d = BuildRealisticHdrpCameraRelativeShadowData(c, leftCamPos, 0f);
                            hdrp.m_ShadowManager.m_ShadowDatas[c] = d;
                            eye0DataSnapshot[c] = d;
                        }
                        eye0DirSnapshot = hdrp.m_ShadowManager.m_DirectionalShadowData;
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                        eye0.CommitLeftEyeIfAuthorized();
                    }

                    using (var eye1 = host.BeginEye(1, rightCam, 1, 80f, 4, lightHash, true, true))
                    {
                        check(host.HasActiveShadowHandoff && suppressor.IsSuppressed,
                            "Camera-relative HDRP 7 Eye 1 activates shadow handoff and suppressor");

                        // Populate distinct Eye 1 CPU buffers (deliberately different eyeSalt=77f) to verify
                        // both that GPU upload receives shifted Eye 0 data AND CPU lists are restored cleanly!
                        PopulateCamRelSpheres(host, hdrp.m_ShadowManager.SetCascadeSphere, rightCamPos, radiusScale: 1.5f);
                        for (int c = 0; c < 4; ++c)
                        {
                            var d1Orig = BuildRealisticHdrpCameraRelativeShadowData(c, rightCamPos, 77f);
                            hdrp.m_ShadowManager.m_ShadowDatas[c] = d1Orig;
                            eye1OriginalData[c] = d1Orig;
                        }
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, rightHdCam);

                        check(hdrp.m_ShadowManager.RenderShadowsCalls == 1 &&
                              hdrp.m_ShadowManager.SyncDataCalls == 2 &&
                              suppressor.ShadowPassesSkipped == 1 &&
                              suppressor.CameraRelativeShiftsApplied == 1,
                            "Camera-relative HDRP 7 Eye 1 skipped caster draws and ran SyncData with shifted Eye 0 buffers");

                        AssertExactZeroIpdShadowShift(
                            check,
                            "HDRP 7 Camera-Relative",
                            eye0DataSnapshot,
                            eye0DirSnapshot,
                            leftCamPos,
                            hdrp.m_ShadowManager.m_ShadowDataBuffer.UploadedShadowDatas,
                            hdrp.m_ShadowManager.m_DirectionalShadowDataBuffer.UploadedDirData,
                            rightCamPos);

                        // Verify CPU m_ShadowDatas restored cleanly to Eye 1's pre-SyncData values!
                        check(Math.Abs(hdrp.m_ShadowManager.m_ShadowDatas[0].pos.x - eye1OriginalData[0].pos.x) < 1e-6f &&
                              Math.Abs(hdrp.m_ShadowManager.m_ShadowDatas[3].shadowToWorld[3, 0] - eye1OriginalData[3].shadowToWorld[3, 0]) < 1e-6f,
                            "Camera-relative HDRP 7 restores Eye 1 CPU m_ShadowDatas cleanly after SyncData");
                    }
                }

                // 2. Unshifted spheres on camera-relative Eye 0 MUST fail closed!
                using (var pair = host.BeginPair(2, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 2, 80f, 4, lightHash, true, true))
                    {
                        // Pass world-space spheres (camPos == zero) while leftCamPos is (12.4, 1.75, -38.2) -> +leftCamPos shifts them off-center!
                        PopulateCamRelSpheres(host, hdrp.m_ShadowManager.SetCascadeSphere, default(Vector3));
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 2, 80f, 4, lightHash, true, true))
                    {
                        check(!suppressor.IsSuppressed && !host.HasActiveShadowHandoff,
                            "Camera-relative HDRP 7 fails closed when Eye 0 spheres are unshifted (world-space instead of camera-relative)");
                    }
                }

                // 3. Under-sized camera-relative spheres on Eye 0 MUST fail closed!
                using (var pair = host.BeginPair(3, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 3, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp.m_ShadowManager.SetCascadeSphere, leftCamPos, radiusScale: 0.5f);
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 3, 80f, 4, lightHash, true, true))
                    {
                        check(!suppressor.IsSuppressed && !host.HasActiveShadowHandoff,
                            "Camera-relative HDRP 7 fails closed when Eye 0 camera-relative spheres are under-sized");
                    }
                }

                // 3b. Another Harmony prefix skipping Eye 0 RenderShadows (__runOriginal == false) MUST NOT authorize Eye 1 reuse!
                using (var pair = host.BeginPair(301, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 301, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        for (int c = 0; c < 4; ++c)
                            hdrp.m_ShadowManager.m_ShadowDatas[c] = BuildRealisticHdrpCameraRelativeShadowData(c, leftCamPos, 0f);
                        hdrp.m_ShadowManager.ExternalPrefixSkipsRenderShadows = true;
                        try { hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam); }
                        finally { hdrp.m_ShadowManager.ExternalPrefixSkipsRenderShadows = false; }
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 301, 80f, 4, lightHash, true, true))
                    {
                        check(!suppressor.IsSuppressed && !host.HasActiveShadowHandoff,
                            "Camera-relative HDRP 7 refuses reuse when another Harmony prefix skipped Eye 0 RenderShadows (__runOriginal == false)");
                    }
                }

                // 4. Mid-eye exception inside SyncData restores CPU m_ShadowDatas cleanly via Finalizer!
                using (var pair = host.BeginPair(4, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 4, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        for (int c = 0; c < 4; ++c)
                            hdrp.m_ShadowManager.m_ShadowDatas[c] = BuildRealisticHdrpCameraRelativeShadowData(c, leftCamPos, 0f);
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 4, 80f, 4, lightHash, true, true))
                    {
                        var sentinel = BuildRealisticHdrpCameraRelativeShadowData(0, rightCamPos, 99f);
                        hdrp.m_ShadowManager.m_ShadowDatas[0] = sentinel;
                        hdrp.m_ShadowManager.ThrowInSyncData = true;
                        bool threw = false;
                        try { hdrp.RenderShadowMaps(ctx, cmd, dummyCull, rightHdCam); }
                        catch (InvalidOperationException) { threw = true; }
                        finally { hdrp.m_ShadowManager.ThrowInSyncData = false; }

                        check(threw &&
                              Math.Abs(hdrp.m_ShadowManager.m_ShadowDatas[0].pos.x - sentinel.pos.x) < 1e-6f &&
                              !suppressor.IsSuppressed,
                            "Camera-relative HDRP 7 Finalizer restores CPU m_ShadowDatas and disarms cleanly on SyncData exception");
                    }
                }

                // 5. Non-matching VisibleLight.m_InstanceId on Eye 1 fails closed and renders natively!
                using (var pair = host.BeginPair(5, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    var wrongLightCull = new FakeCullingResults
                    {
                        visibleLights = new FakeNativeArray<FakeVisibleLight>(new[] { new FakeVisibleLight { m_InstanceId = 4004 } })
                    };
                    using (var eye0 = host.BeginEye(0, leftCam, 5, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 5, 80f, 4, lightHash, true, true))
                    {
                        int drawsBefore = hdrp.m_ShadowManager.RenderShadowsCalls;
                        long shiftsBefore = suppressor.CameraRelativeShiftsApplied;
                        hdrp.RenderShadowMaps(ctx, cmd, wrongLightCull, rightHdCam);
                        check(hdrp.m_ShadowManager.RenderShadowsCalls == drawsBefore + 1 &&
                              suppressor.CameraRelativeShiftsApplied == shiftsBefore &&
                              !suppressor.IsSuppressed,
                            "Camera-relative HDRP 7 fails closed on non-matching VisibleLight.m_InstanceId");
                    }
                }

                // 6. 0 B steady-state allocation across 500 warmed camera-relative HDRP shadow pairs!
                using (var initP = host.BeginPair(19, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    PopulateCamRelSpheres(host, hdrp.m_ShadowManager.SetCascadeSphere, leftCamPos);
                    for (int c = 0; c < 4; ++c)
                        hdrp.m_ShadowManager.m_ShadowDatas[c] = BuildRealisticHdrpCameraRelativeShadowData(c, leftCamPos, 0f);
                }
                Action<int> runCamRelPair = f =>
                {
                    using (var p = host.BeginPair(f, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                    {
                        using (var e0 = host.BeginEye(0, leftCam, f, 80f, 4, lightHash, true, true))
                        {
                            hdrp.RenderShadowMaps(ctx, cmd, dummyCull, leftHdCam);
                            e0.CommitLeftEyeIfAuthorized();
                        }
                        using (var e1 = host.BeginEye(1, rightCam, f, 80f, 4, lightHash, true, true))
                        {
                            hdrp.RenderShadowMaps(ctx, cmd, dummyCull, rightHdCam);
                        }
                    }
                };
                runCamRelPair(20);
                runCamRelPair(21);
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 22; f < 522; ++f)
                    runCamRelPair(f);
                long allocAfter = GC.GetAllocatedBytesForCurrentThread();
                check(allocAfter == allocBefore,
                    "Expected 0 B steady-state allocation across 500 warmed camera-relative HDRP 7 pairs, got " + (allocAfter - allocBefore));
            }
        }
        check(activeBackend.ActivePatchCount == 0,
            "Camera-relative HDRP 7 Dispose cleanly removes all Harmony patches");
    }

    static void RunHdrp14RenderGraphChecks(Action<bool, string> check)
    {
        var hdrpAsset = new FakeHDRenderPipelineAsset();
        UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline = hdrpAsset;
        var globalBridge = new FakeShadowGlobalBridge();
        globalBridge.SetGlobalTexture(globalBridge.PropertyToId("_ShadowmapAtlas"), new FakeShadowTexture("hdrp14_rg_atlas", 2048, 2048, 77));
        var cfg = new SrpCoordinatorConfig(true, false, true, true);

        // 1. Broken HDRP 14 RenderGraph missing RenderShadowMaps lambda fails closed with 0 leaked patches!
        using (var broken = SrpStereoReuseInstaller.TryInstallInternal(
            new SrpCoordinatorConfig(true, false, false, true),
            true,
            false,
            null,
            null,
            null,
            globalBridge,
            activeBackend,
            hdrpPipelineTypeOverride: typeof(FakeHdrp14RenderPipeline),
            hdrpShadowManagerTypeOverride: typeof(BrokenHdrp14ShadowManager),
            hdrpCameraTypeOverride: typeof(FakeHdrp14Camera),
            hdrpShaderConfigTypeOverride: typeof(FakeHdrpCameraRelativeShaderConfig)))
        {
            check(broken == null && activeBackend.ActivePatchCount == 0,
                "HDRP 14 RenderGraph without matching RenderShadowMaps RenderFunc lambda fails closed with 0 leaked patches");
        }

        // 1b. Short fixed float sphereCascades[8] (< 16 floats) fails closed cleanly on both world-space and cam-rel!
        using (var shortBufWorld = HdrpShadowPassSuppressor.TryInstallInternal(
            hdrpAsset,
            null,
            activeBackend,
            typeof(FakeCamRelHDRenderPipeline),
            typeof(ShortSphereCascadesShadowManager),
            typeof(FakeCamRelHDCamera),
            typeof(FakeHdrpShaderConfig)))
        {
            check(shortBufWorld == null && activeBackend.ActivePatchCount == 0,
                "Short fixed float sphereCascades[8] fails closed on world-space HDRP without unsafe out-of-bounds read/write");
        }
        using (var shortBufCamRel = HdrpShadowPassSuppressor.TryInstallInternal(
            hdrpAsset,
            null,
            activeBackend,
            typeof(FakeCamRelHDRenderPipeline),
            typeof(ShortSphereCascadesShadowManager),
            typeof(FakeCamRelHDCamera),
            typeof(FakeHdrpCameraRelativeShaderConfig)))
        {
            check(shortBufCamRel == null && activeBackend.ActivePatchCount == 0,
                "Short fixed float sphereCascades[8] fails closed on camera-relative HDRP without unsafe out-of-bounds read/write");
        }

        // 1c. Pooled class HDCullingResults containing uncopyable DecalSystem.CullResult refuses cull reuse
        //     (never dropping decals or aliasing) while RenderGraph shadow reuse still installs independently!
        using (var withDecals = SrpStereoReuseInstaller.TryInstallInternal(
            cfg,
            true,
            false,
            null,
            null,
            null,
            globalBridge,
            activeBackend,
            hdrpPipelineTypeOverride: typeof(FakeHdrp14RenderPipelineWithDecals),
            hdrpShadowManagerTypeOverride: typeof(FakeHdrp14ShadowManager),
            hdrpCameraTypeOverride: typeof(FakeHdrp14Camera),
            hdrpXrSystemTypeOverride: typeof(FakeModernXRSystem),
            hdrpXrPassTypeOverride: typeof(FakeModernXRPass),
            hdrpShaderConfigTypeOverride: typeof(FakeHdrpCameraRelativeShaderConfig)))
        {
            check(withDecals != null && !withDecals.CullInstalled && withDecals.ShadowInstalled,
                "Pooled HDRP 14 HDCullingResults with uncopyable decalCullResults fails closed for culling while keeping RenderGraph shadow reuse active");
        }
        check(activeBackend.ActivePatchCount == 0,
            "Disposing HDRP 14 installer with failed-closed decal culling leaves 0 leaked patches");

        // 2. Full HDRP 14 (Lethal Company IL contract): RenderGraph camera-relative shadow reuse + PrepareAndCullCamera class culling!
        using (var installer = SrpStereoReuseInstaller.TryInstallInternal(
            cfg,
            true,
            false,
            null,
            null,
            null,
            globalBridge,
            activeBackend,
            hdrpPipelineTypeOverride: typeof(FakeHdrp14RenderPipeline),
            hdrpShadowManagerTypeOverride: typeof(FakeHdrp14ShadowManager),
            hdrpCameraTypeOverride: typeof(FakeHdrp14Camera),
            hdrpXrSystemTypeOverride: typeof(FakeModernXRSystem),
            hdrpXrPassTypeOverride: typeof(FakeModernXRPass),
            hdrpShaderConfigTypeOverride: typeof(FakeHdrpCameraRelativeShaderConfig)))
        {
            check(installer != null && installer.IsActive && installer.ShadowInstalled && installer.CullInstalled,
                "HDRP 14 installer activates BOTH RenderGraph shadow reuse and PrepareAndCullCamera cull bridge");

            var rgSuppressor = installer.ShadowSuppressor as HdrpShadowPassSuppressor;
            var rgCullBridge = installer.CullBridge as HdrpCullResultsBridge;
            check(rgSuppressor != null && rgSuppressor.IsRenderGraphMode && rgSuppressor.IsCameraRelative,
                "HDRP 14 suppressor reports IsRenderGraphMode==true and IsCameraRelative==true");
            check(rgCullBridge != null && rgCullBridge.UsesSeparateTryCullCaller && rgCullBridge.HasXrCustomLayoutSupport,
                "HDRP 14 cull bridge binds PrepareAndCullCamera TryCull call site and SRP Core 14 XRSystem.SetLayoutOverride");
            check(activeBackend.ReapplyCullPatch(),
                "HDRP 14 preserves PrepareAndCullCamera TryCull redirect when Harmony rebuilds the method");

            // Verify SRP Core 14 SetLayoutOverride install and null-wipe protection!
            Action<FakeModernXRLayout, Camera> layoutOverride = (layout, c) => { };
            check(rgCullBridge.TrySetCustomXrLayout(layoutOverride) &&
                  ReferenceEquals(FakeModernXRSystem.CurrentOverride, layoutOverride),
                "HDRP 14 cull bridge installs SRP Core 14 XRSystem.SetLayoutOverride");
            FakeModernXRSystem.SetLayoutOverride(null);
            check(ReferenceEquals(FakeModernXRSystem.CurrentOverride, layoutOverride) &&
                  rgCullBridge.SetupFrameWipesBlocked >= 1,
                "HDRP 14 cull bridge blocks external SetLayoutOverride(null) wipe while custom layout is active");

            var hdrp14 = new FakeHdrp14RenderPipeline();
            var leftCam = new Camera { name = "LeftEye", enabled = true, cullingMask = 0x7F, nearClipPlane = 0.05f, farClipPlane = 200f, useOcclusionCulling = false };
            var rightCam = new Camera { name = "RightEye", enabled = true, cullingMask = 0x7F, nearClipPlane = 0.05f, farClipPlane = 200f, useOcclusionCulling = false };
            Vector3 leftCamPos = new Vector3(-24.6f, 2.1f, 51.3f);
            Vector3 rightCamPos = new Vector3(-24.535f, 2.1f, 51.288f);
            var leftPose = new RigidPose(new Position(leftCamPos.x, leftCamPos.y, leftCamPos.z), Orientation.Identity);
            var rightPose = new RigidPose(new Position(rightCamPos.x, rightCamPos.y, rightCamPos.z), Orientation.Identity);
            var leftF = EyeProjection.FromOpenVrRaw(-1.0, 0.9, -0.95, 0.95, 0.05, 200.0);
            var rightF = EyeProjection.FromOpenVrRaw(-0.9, 1.0, -0.95, 0.95, 0.05, 200.0);
            var ctx = default(FakeScriptableRenderContext);
            var cmd = new FakeCommandBuffer();
            var dummyCull = new FakeCullingResults
            {
                visibleLights = new FakeNativeArray<FakeVisibleLight>(new[] { new FakeVisibleLight { m_InstanceId = 7001 } })
            };
            var leftHdCam = new FakeHdrp14Camera { camera = leftCam, mainViewConstants = new FakeHDViewConstants { worldSpaceCameraPos = leftCamPos }, xr = new FakeModernXRPass() };
            var rightHdCam = new FakeHdrp14Camera { camera = rightCam, mainViewConstants = new FakeHDViewConstants { worldSpaceCameraPos = rightCamPos }, xr = new FakeModernXRPass() };
            const ulong lightHash = 0x5566778899AABBCCUL;

            using (var host = SrpCoordinatorRuntimeHost.CreateForInjector(cfg))
            {
                check(host != null && host.ShadowBridgeReady && host.CullBridgeReady,
                    "Host reports ShadowBridgeReady==true AND CullBridgeReady==true on HDRP 14 RenderGraph");

                // 2a. HDRP 14 RenderGraph Eye 0 capture + Eye 1 shifted GPU upload + RenderFunc suppression preserving TextureHandle!
                var eye0DataSnapshot = new FakeHDShadowData[4];
                FakeCamRelHDDirectionalShadowData eye0DirSnapshot;
                using (var pair = host.BeginPair(1, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 1, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp14.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        for (int c = 0; c < 4; ++c)
                        {
                            var d = BuildRealisticHdrpCameraRelativeShadowData(c, leftCamPos, 0f);
                            hdrp14.m_ShadowManager.m_ShadowDatas[c] = d;
                            eye0DataSnapshot[c] = d;
                        }
                        eye0DirSnapshot = hdrp14.m_ShadowManager.m_DirectionalShadowData;
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, leftHdCam);
                        hdrp14.ExecuteWithRenderGraph(leftHdCam, dummyCull, cmd);
                        eye0.CommitLeftEyeIfAuthorized();
                    }

                    check(hdrp14.m_ShadowManager.m_CascadeAtlas.DrawCount == 1 &&
                          hdrp14.m_ShadowManager.m_CascadeAtlas.PassRecordedCount == 1 &&
                          hdrp14.LastShadowResult.directionalShadowResult.HandleId == 77,
                        "HDRP 14 Eye 0 records RenderGraph shadow pass and draws shadow atlas normally");

                    using (var eye1 = host.BeginEye(1, rightCam, 1, 80f, 4, lightHash, true, true))
                    {
                        check(host.HasActiveShadowHandoff && rgSuppressor.IsSuppressed,
                            "HDRP 14 Eye 1 activates RenderGraph shadow handoff and suppressor");

                        PopulateCamRelSpheres(host, hdrp14.m_ShadowManager.SetCascadeSphere, rightCamPos, radiusScale: 1.4f);
                        for (int c = 0; c < 4; ++c)
                            hdrp14.m_ShadowManager.m_ShadowDatas[c] = BuildRealisticHdrpCameraRelativeShadowData(c, rightCamPos, 55f);

                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, rightHdCam);
                        hdrp14.ExecuteWithRenderGraph(rightHdCam, dummyCull, cmd);

                        check(hdrp14.m_ShadowManager.m_CascadeAtlas.PassRecordedCount == 2 &&
                              hdrp14.LastShadowResult.directionalShadowResult.HandleId == 77 &&
                              hdrp14.m_ShadowManager.m_CascadeAtlas.DrawCount == 1 &&
                              rgSuppressor.ShadowPassesSkipped == 1 &&
                              rgSuppressor.CameraRelativeShiftsApplied == 1,
                            "HDRP 14 Eye 1 registers valid shared TextureHandle in RenderGraph while skipping caster DrawShadows callback");

                        AssertExactZeroIpdShadowShift(
                            check,
                            "HDRP 14 RenderGraph Camera-Relative",
                            eye0DataSnapshot,
                            eye0DirSnapshot,
                            leftCamPos,
                            hdrp14.m_ShadowManager.m_ShadowDataBuffer.UploadedShadowDatas,
                            hdrp14.m_ShadowManager.m_DirectionalShadowDataBuffer.UploadedDirData,
                            rightCamPos);
                    }
                }

                // 2b. HDRP 14 fail-closed safety cases:
                //     - m_UseSharedTexture == false
                //     - m_BlurAlgorithm == EVSM
                //     - Atlas resized between Eye 0 and Eye 1
                //     - isMixedCached == true on a shadow request
                //     - ExecuteWithRenderGraph exception finalizer cleanup
                hdrp14.m_ShadowManager.m_CascadeAtlas.Configure(false, FakeHdrp14ShadowAtlas.BlurAlgorithm.None, 2048, 2048);
                using (var pair = host.BeginPair(2, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 2, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp14.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, leftHdCam);
                        hdrp14.ExecuteWithRenderGraph(leftHdCam, dummyCull, cmd);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 2, 80f, 4, lightHash, true, true))
                        check(!rgSuppressor.IsSuppressed, "HDRP 14 fails closed when m_CascadeAtlas.m_UseSharedTexture == false");
                }

                hdrp14.m_ShadowManager.m_CascadeAtlas.Configure(true, FakeHdrp14ShadowAtlas.BlurAlgorithm.EVSM, 2048, 2048);
                using (var pair = host.BeginPair(3, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 3, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp14.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, leftHdCam);
                        hdrp14.ExecuteWithRenderGraph(leftHdCam, dummyCull, cmd);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 3, 80f, 4, lightHash, true, true))
                        check(!rgSuppressor.IsSuppressed, "HDRP 14 fails closed when m_CascadeAtlas.m_BlurAlgorithm != None");
                }
                hdrp14.m_ShadowManager.m_CascadeAtlas.Configure(true, FakeHdrp14ShadowAtlas.BlurAlgorithm.None, 2048, 2048);

                // Cached shadow request flag (isMixedCached == true) fails closed!
                hdrp14.m_ShadowManager.m_ShadowRequests[2].isMixedCached = true;
                using (var pair = host.BeginPair(4, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 4, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp14.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, leftHdCam);
                        hdrp14.ExecuteWithRenderGraph(leftHdCam, dummyCull, cmd);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 4, 80f, 4, lightHash, true, true))
                        check(!rgSuppressor.IsSuppressed, "HDRP 14 fails closed when any directional request has isMixedCached == true");
                }
                hdrp14.m_ShadowManager.m_ShadowRequests[2].isMixedCached = false;

                // Atlas resized between Eye 0 and Eye 1 fails closed and draws natively!
                using (var pair = host.BeginPair(5, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 5, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp14.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, leftHdCam);
                        hdrp14.ExecuteWithRenderGraph(leftHdCam, dummyCull, cmd);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 5, 80f, 4, lightHash, true, true))
                    {
                        hdrp14.m_ShadowManager.m_CascadeAtlas.Configure(true, FakeHdrp14ShadowAtlas.BlurAlgorithm.None, 4096, 4096);
                        int drawsBeforeResize = hdrp14.m_ShadowManager.m_CascadeAtlas.DrawCount;
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, rightHdCam);
                        hdrp14.ExecuteWithRenderGraph(rightHdCam, dummyCull, cmd);
                        check(hdrp14.m_ShadowManager.m_CascadeAtlas.DrawCount == drawsBeforeResize + 1 && !rgSuppressor.IsSuppressed,
                            "HDRP 14 fails closed and draws natively when cascade atlas dimensions change between eyes");
                    }
                }
                hdrp14.m_ShadowManager.m_CascadeAtlas.Configure(true, FakeHdrp14ShadowAtlas.BlurAlgorithm.None, 2048, 2048);

                // ExecuteWithRenderGraph exception clears armed RenderFunc suppression cleanly via Finalizer!
                using (var pair = host.BeginPair(6, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 6, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp14.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, leftHdCam);
                        hdrp14.ExecuteWithRenderGraph(leftHdCam, dummyCull, cmd);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 6, 80f, 4, lightHash, true, true))
                    {
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, rightHdCam);
                        hdrp14.ThrowInExecuteRenderGraph = true;
                        bool threw = false;
                        try { hdrp14.ExecuteWithRenderGraph(rightHdCam, dummyCull, cmd); }
                        catch (InvalidOperationException) { threw = true; }
                        finally { hdrp14.ThrowInExecuteRenderGraph = false; }

                        int drawsAfterEx = hdrp14.m_ShadowManager.m_CascadeAtlas.DrawCount;
                        hdrp14.ExecuteWithRenderGraph(rightHdCam, dummyCull, cmd);
                        check(threw && !rgSuppressor.IsSuppressed &&
                              hdrp14.m_ShadowManager.m_CascadeAtlas.DrawCount == drawsAfterEx + 1,
                            "HDRP 14 ExecuteWithRenderGraph Finalizer clears armed RenderFunc suppression on exception");
                    }
                }

                // Eye 0 pass recorded but NOT executed (e.g. RenderGraph culled pass) MUST NOT authorize Eye 1 reuse!
                using (var pair = host.BeginPair(601, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 601, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp14.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, leftHdCam);
                        hdrp14.m_RenderGraph.SkipCallbackExecution = true;
                        try { hdrp14.ExecuteWithRenderGraph(leftHdCam, dummyCull, cmd); }
                        finally { hdrp14.m_RenderGraph.SkipCallbackExecution = false; }
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 601, 80f, 4, lightHash, true, true))
                        check(!rgSuppressor.IsSuppressed, "HDRP 14 refuses reuse when Eye 0 RenderShadowMaps callback never executed");
                }

                // Eye 0 RenderShadowMaps callback throws and RenderGraph catches it internally -> MUST NOT authorize reuse!
                using (var pair = host.BeginPair(602, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 602, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp14.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, leftHdCam);
                        hdrp14.m_RenderGraph.ThrowAndSwallowInCallback = true;
                        try { hdrp14.ExecuteWithRenderGraph(leftHdCam, dummyCull, cmd); }
                        finally { hdrp14.m_RenderGraph.ThrowAndSwallowInCallback = false; }
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 602, 80f, 4, lightHash, true, true))
                        check(!rgSuppressor.IsSuppressed, "HDRP 14 refuses reuse when Eye 0 RenderShadowMaps callback threw an internally caught RenderGraph exception");
                }

                // Eye 1 RenderShadowMaps callback mismatch (fallback to native draw) MUST leave Eye 1's OWN GPU shadow buffers untouched!
                using (var pair = host.BeginPair(603, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 603, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp14.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        for (int c = 0; c < 4; ++c)
                            hdrp14.m_ShadowManager.m_ShadowDatas[c] = BuildRealisticHdrpCameraRelativeShadowData(c, leftCamPos, 0f);
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, leftHdCam);
                        hdrp14.ExecuteWithRenderGraph(leftHdCam, dummyCull, cmd);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 603, 80f, 4, lightHash, true, true))
                    {
                        check(rgSuppressor.IsSuppressed, "HDRP 14 armed before Eye 1 callback mismatch fallback check");
                        PopulateCamRelSpheres(host, hdrp14.m_ShadowManager.SetCascadeSphere, rightCamPos, radiusScale: 1.5f);
                        var eye1Native0 = BuildRealisticHdrpCameraRelativeShadowData(0, rightCamPos, 88f);
                        for (int c = 0; c < 4; ++c)
                            hdrp14.m_ShadowManager.m_ShadowDatas[c] = BuildRealisticHdrpCameraRelativeShadowData(c, rightCamPos, 88f);
                        int drawsBeforeMismatch = hdrp14.m_ShadowManager.m_CascadeAtlas.DrawCount;
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, rightHdCam);
                        hdrp14.m_RenderGraph.OverridePassDataMismatchOnNextExecute = true;
                        hdrp14.ExecuteWithRenderGraph(rightHdCam, dummyCull, cmd);
                        var uploaded0 = hdrp14.m_ShadowManager.m_ShadowDataBuffer.UploadedShadowDatas[0];
                        check(hdrp14.m_ShadowManager.m_CascadeAtlas.DrawCount == drawsBeforeMismatch + 1 &&
                              !rgSuppressor.IsSuppressed &&
                              Math.Abs(uploaded0.pos.x - eye1Native0.pos.x) < 1e-5f &&
                              Math.Abs(uploaded0.pos.y - eye1Native0.pos.y) < 1e-5f &&
                              Math.Abs(uploaded0.pos.z - eye1Native0.pos.z) < 1e-5f,
                            "HDRP 14 right-eye RenderShadowMaps mismatch renders natively and preserves Eye 1 GPU shadow buffers untouched");
                    }
                }

                // Eye 0 RenderShadowMaps callback skipped by another Harmony prefix (__runOriginal == false, no exception)
                // MUST NOT authorize Eye 1 reuse!
                using (var pair = host.BeginPair(604, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 604, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp14.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, leftHdCam);
                        hdrp14.m_RenderGraph.ExternalPrefixSkipsCallback = true;
                        try { hdrp14.ExecuteWithRenderGraph(leftHdCam, dummyCull, cmd); }
                        finally { hdrp14.m_RenderGraph.ExternalPrefixSkipsCallback = false; }
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 604, 80f, 4, lightHash, true, true))
                        check(!rgSuppressor.IsSuppressed, "HDRP 14 refuses reuse when another Harmony prefix skipped Eye 0 RenderShadowMaps callback (__runOriginal == false)");
                }

                // Eye 1 second GPU SetData (m_DirectionalShadowDataBuffer) throws after first SetData succeeded ->
                // MUST roll back m_ShadowDataBuffer to Eye 1's native CPU m_ShadowDatas and draw natively!
                using (var pair = host.BeginPair(605, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 605, 80f, 4, lightHash, true, true))
                    {
                        PopulateCamRelSpheres(host, hdrp14.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        for (int c = 0; c < 4; ++c)
                            hdrp14.m_ShadowManager.m_ShadowDatas[c] = BuildRealisticHdrpCameraRelativeShadowData(c, leftCamPos, 0f);
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, leftHdCam);
                        hdrp14.ExecuteWithRenderGraph(leftHdCam, dummyCull, cmd);
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 605, 80f, 4, lightHash, true, true))
                    {
                        check(rgSuppressor.IsSuppressed, "HDRP 14 armed before second-SetData rollback check");
                        PopulateCamRelSpheres(host, hdrp14.m_ShadowManager.SetCascadeSphere, rightCamPos, radiusScale: 1.5f);
                        var eye1Native0 = BuildRealisticHdrpCameraRelativeShadowData(0, rightCamPos, 73f);
                        for (int c = 0; c < 4; ++c)
                            hdrp14.m_ShadowManager.m_ShadowDatas[c] = BuildRealisticHdrpCameraRelativeShadowData(c, rightCamPos, 73f);
                        int drawsBeforeFail = hdrp14.m_ShadowManager.m_CascadeAtlas.DrawCount;
                        hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, rightHdCam);
                        hdrp14.m_ShadowManager.m_DirectionalShadowDataBuffer.ThrowOnceOnArraySetData = true;
                        hdrp14.ExecuteWithRenderGraph(rightHdCam, dummyCull, cmd);
                        var uploaded0 = hdrp14.m_ShadowManager.m_ShadowDataBuffer.UploadedShadowDatas[0];
                        check(hdrp14.m_ShadowManager.m_CascadeAtlas.DrawCount == drawsBeforeFail + 1 &&
                              !rgSuppressor.IsSuppressed &&
                              Math.Abs(uploaded0.pos.x - eye1Native0.pos.x) < 1e-5f &&
                              Math.Abs(uploaded0.pos.y - eye1Native0.pos.y) < 1e-5f &&
                              Math.Abs(uploaded0.pos.z - eye1Native0.pos.z) < 1e-5f,
                            "HDRP 14 rolls back m_ShadowDataBuffer to Eye 1 native data when second SetData throws and falls back cleanly");
                    }
                }

                // 2c. HDRP 14 Single-Context Culling (Render(ctx, List<Camera>) -> PrepareAndCullCamera -> TryCull with class HDCullingResults)!
                FakeHdrp14RenderPipeline.TotalTryCullCalls = 0;
                hdrp14.m_SkyManager.UpdateSkySettingsCalls = 0;
                hdrp14.DoubleReleaseErrors = 0;
                var pairList = new List<Camera> { leftCam, rightCam };
                using (var pair = host.BeginPair(7, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    var eye0Lease = host.BeginEye(0, leftCam, 7, 80f, 4, 0UL, false, true);
                    SrpCoordinatorRuntimeHost.EyeLease eye1Lease = default(SrpCoordinatorRuntimeHost.EyeLease);
                    hdrp14.PerCameraCallback = (idx, pipe) =>
                    {
                        if (idx == 1)
                        {
                            eye0Lease.CommitLeftEyeIfAuthorized();
                            eye0Lease.Dispose();
                            eye1Lease = host.BeginEye(1, rightCam, 7, 80f, 4, 0UL, false, true);
                        }
                    };
                    try { hdrp14.Render(ctx, pairList); }
                    finally
                    {
                        hdrp14.PerCameraCallback = null;
                        if (eye1Lease.Active) eye1Lease.Dispose();
                        if (eye0Lease.Active) eye0Lease.Dispose();
                    }
                }
                check(FakeHdrp14RenderPipeline.TotalTryCullCalls == 1 &&
                      rgCullBridge.CullCallsSkipped == 1 &&
                      hdrp14.DoubleReleaseErrors == 0 &&
                      !ReferenceEquals(hdrp14.LastCapturedContainers[0], hdrp14.LastCapturedContainers[1]) &&
                      !ReferenceEquals(hdrp14.LastProbeLists[0], hdrp14.LastProbeLists[1]) &&
                      hdrp14.LastProbeCountsBeforeRelease[0] == 3 &&
                      hdrp14.LastProbeCountsBeforeRelease[1] == 3 &&
                      hdrp14.LastSeenLightIds[0] == 5001 &&
                      hdrp14.LastSeenLightIds[1] == 5001 &&
                      hdrp14.m_SkyManager.UpdateSkySettingsCalls == 1,
                    "HDRP 14 single-context Render(List<Camera>) skips Eye 1 TryCull, deep-copies probes into distinct pooled HDCullingResults without aliasing or double-release, and updates SkySettings");

                // Cross-Render() call refuses stale class HDCullingResults reuse!
                FakeHdrp14RenderPipeline.TotalTryCullCalls = 0;
                long refusalsBefore = rgCullBridge.CrossContextRefusals;
                using (var pair = host.BeginPair(8, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                {
                    using (var eye0 = host.BeginEye(0, leftCam, 8, 80f, 4, 0UL, false, true))
                    {
                        hdrp14.Render(ctx, new[] { leftCam });
                        eye0.CommitLeftEyeIfAuthorized();
                    }
                    using (var eye1 = host.BeginEye(1, rightCam, 8, 80f, 4, 0UL, false, true))
                    {
                        check(!host.HasActiveCullReuse, "HDRP 14 refuses cross-Camera.Render() stale HDCullingResults reuse");
                        hdrp14.Render(ctx, new[] { rightCam });
                    }
                }
                check(FakeHdrp14RenderPipeline.TotalTryCullCalls == 2 &&
                      rgCullBridge.CrossContextRefusals > refusalsBefore,
                    "HDRP 14 cross-context fallback runs per-eye TryCull and records refusal");

                // 2d. 0 B steady-state allocation across 500 warmed HDRP 14 RenderGraph shadow pairs AND 500 cull pairs!
                using (var rgShadowHost = SrpCoordinatorRuntimeHost.CreateForInjector(new SrpCoordinatorConfig(true, false, false, true)))
                {
                    using (var initP = rgShadowHost.BeginPair(19, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                    {
                        PopulateCamRelSpheres(rgShadowHost, hdrp14.m_ShadowManager.SetCascadeSphere, leftCamPos);
                        for (int c = 0; c < 4; ++c)
                            hdrp14.m_ShadowManager.m_ShadowDatas[c] = BuildRealisticHdrpCameraRelativeShadowData(c, leftCamPos, 0f);
                    }
                    Action<int> runRgShadowPair = f =>
                    {
                        using (var p = rgShadowHost.BeginPair(f, leftCam, leftPose, leftF, rightPose, rightF, 80f, 4, true))
                        {
                            using (var e0 = rgShadowHost.BeginEye(0, leftCam, f, 80f, 4, lightHash, true, true))
                            {
                                hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, leftHdCam);
                                hdrp14.ExecuteWithRenderGraph(leftHdCam, dummyCull, cmd);
                                e0.CommitLeftEyeIfAuthorized();
                            }
                            using (var e1 = rgShadowHost.BeginEye(1, rightCam, f, 80f, 4, lightHash, true, true))
                            {
                                hdrp14.m_ShadowManager.PrepareGPUShadowDatas(dummyCull, rightHdCam);
                                hdrp14.ExecuteWithRenderGraph(rightHdCam, dummyCull, cmd);
                            }
                        }
                    };
                    runRgShadowPair(20);
                    runRgShadowPair(21);
                    long rgShadowAllocBefore = GC.GetAllocatedBytesForCurrentThread();
                    for (int f = 22; f < 522; ++f)
                        runRgShadowPair(f);
                    long rgShadowAllocAfter = GC.GetAllocatedBytesForCurrentThread();
                    check(rgShadowAllocAfter == rgShadowAllocBefore,
                        "Expected 0 B steady-state allocation across 500 warmed HDRP 14 RenderGraph camera-relative shadow pairs, got " + (rgShadowAllocAfter - rgShadowAllocBefore));
                }

                var cullConsumer = host.RightEyeCullConsumer;
                ulong curToken = 300UL;
                hdrp14.PerCameraCallback = (idx, pipe) =>
                {
                    if (idx == 1)
                    {
                        if (!cullConsumer.CaptureLeftEyeCullResults(curToken, 0x7F))
                            throw new InvalidOperationException("HDRP 14 cull capture failed");
                        if (!cullConsumer.ConsumeCullToken(curToken))
                            throw new InvalidOperationException("HDRP 14 cull consume failed");
                    }
                };
                hdrp14.Render(ctx, pairList);
                cullConsumer.ReleaseCapturedCullResults();
                long rgCullAllocBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 1; f <= 500; ++f)
                {
                    curToken = (ulong)(3000 + f);
                    hdrp14.Render(ctx, pairList);
                    cullConsumer.ReleaseCapturedCullResults();
                }
                long rgCullAllocAfter = GC.GetAllocatedBytesForCurrentThread();
                hdrp14.PerCameraCallback = null;
                check(rgCullAllocAfter == rgCullAllocBefore,
                    "Expected 0 B steady-state allocation across 500 warmed HDRP 14 single-context cull pairs, got " + (rgCullAllocAfter - rgCullAllocBefore));
            }
        }
        check(FakeModernXRSystem.CurrentOverride == null && activeBackend.ActivePatchCount == 0,
            "HDRP 14 Dispose cleanly clears SetLayoutOverride and removes all Harmony patches");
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
