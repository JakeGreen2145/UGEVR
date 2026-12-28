using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace Ugevr
{
    // Both HDRP 7 structs and HDRP 14 classes can contain pooled references.
    internal delegate void HdrpCopyResults<T>(T source, ref T destination);

    // Zero-allocation generic call-site interceptor for HDRenderPipeline.TryCull
    // (inside HDRenderPipeline.Render on HDRP 7, or inside HDRenderPipeline.PrepareAndCullCamera on HDRP 14).
    // Supports BOTH value-type HDCullingResults (HDRP 7 struct) AND reference-type pooled HDCullingResults (HDRP 14 class)
    // without aliasing pooled containers or double-releasing to m_CullingResultsPool.
    internal static class HdrpTryCullInterceptor<THdCamera, TContext, TSkyManager, TCullParams, TAsset, THdCullResults>
        where TContext : struct
        where TCullParams : struct
    {
        public delegate bool TryCullDelegate(
            Camera camera,
            THdCamera hdCamera,
            TContext renderContext,
            TSkyManager skyManager,
            TCullParams cullingParams,
            TAsset hdrp,
            ref THdCullResults cullingResults);

#pragma warning disable 0649
        public static TryCullDelegate Original;
        public static SrpCullContext<THdCullResults> ActiveContext;
        public static HdrpCopyResults<THdCullResults> CopyReused;
        public static Action<TContext, Camera> BeginCameraRendering;
        public static Action<TSkyManager, THdCamera> UpdateSkySettings;
#pragma warning restore 0649

        static TContext capturedContext;
        static long capturedGeneration;

        public static bool Intercept(
            Camera camera,
            THdCamera hdCamera,
            TContext renderContext,
            TSkyManager skyManager,
            TCullParams cullingParams,
            TAsset hdrp,
            ref THdCullResults cullingResults)
        {
            var capture = ActiveContext;
            if (capture != null && capture.RightEyeBound)
            {
                var copy = CopyReused;
                if (copy != null && (typeof(THdCullResults).IsValueType || !ReferenceEquals(cullingResults, null)) &&
                    capture.Generation == capturedGeneration &&
                    SrpContextEquality<TContext>.AreEqual(ref renderContext, ref capturedContext) &&
                    capture.TryReuse(out var reused, camera))
                {
                    if (!typeof(THdCullResults).IsValueType && ReferenceEquals(reused, cullingResults))
                        throw new InvalidOperationException("HDRP supplied the same pooled results for both eyes.");
                    copy(reused, ref cullingResults);
                    BeginCameraRendering?.Invoke(renderContext, camera);
                    if (UpdateSkySettings != null && !ReferenceEquals(skyManager, null))
                        UpdateSkySettings(skyManager, hdCamera);
                    return true;
                }
                capture.Invalidate();
            }

            bool ok = Original(camera, hdCamera, renderContext, skyManager, cullingParams, hdrp, ref cullingResults);
            if (ok && capture != null && (typeof(THdCullResults).IsValueType || !ReferenceEquals(cullingResults, null)))
            {
                if (capture.CanRecord(camera))
                {
                    capturedContext = renderContext;
                    capturedGeneration = capture.Generation;
                    capture.Record(cullingResults, camera);
                }
                else
                {
                    capture.ObserveNativeCull(camera);
                    capture.Record(cullingResults, camera);
                }
            }
            return ok;
        }
    }

    // REA-verified HDRP shared stereo culling bridge implementing ISrpCullResultsBridge.
    // Verified against:
    //   - Unity.RenderPipelines.HighDefinition.Runtime.dll (HDRP 7, Unity 2019.4):
    //       HDRenderPipeline.Render(ctx, Camera[]) calling TryCull(..., ref struct HDCullingResults)
    //       + XRSystem.SetCustomLayout / SetupFrame
    //   - Unity.RenderPipelines.HighDefinition.Runtime.dll (HDRP 14.0.12, Unity 2022.3):
    //       HDRenderPipeline.Render(ctx, List<Camera>) -> PrepareAndCullCamera(...) calling TryCull(..., ref class HDCullingResults)
    //       + UnityEngine.Experimental.Rendering.XRSystem.SetLayoutOverride / XRPass
    //
    // Enforces strict single-ScriptableRenderContext lifetime (never reuses stale native CullingResults
    // across separate Camera.Render() calls), copies reference-type HDCullingResults fields safely into
    // Eye 1's own pooled container (avoiding m_CullingResultsPool double-release), and protects
    // XRSystem custom layout / layout override callbacks from external null wipes.
    public sealed class HdrpCullResultsBridge : ISrpCullResultsBridge, ISrpSingleContextCullNotifier, IDisposable
    {
        static HdrpCullResultsBridge activeInstance;

        readonly MethodInfo renderMethod;
        readonly SrpXrLayout layout;
        readonly MethodInfo tryCullCallerMethod;
        readonly SrpCullHook hook;
        readonly Type interceptorType;
        SrpCullContext capture => hook.Context;
        long setupFrameWipesBlocked;

        public bool IsValid => ReferenceEquals(activeInstance, this) && hook != null && hook.Valid;
        public bool IsInRenderContext => IsValid && capture.InRender;
        public bool IsRightEyeBound => IsValid && capture.RightEyeBound;
        public bool HasXrCustomLayoutSupport => layout != null;
        public bool HasActiveCustomLayout => IsValid && layout != null && layout.Active;
        public bool UsesSeparateTryCullCaller => tryCullCallerMethod != null && !ReferenceEquals(tryCullCallerMethod, renderMethod);
        public long CullCallsSkipped => capture.CullCallsSkipped;
        public long LeftCullCount => capture.LeftCullCount;
        public long RightCullCount => capture.RightCullCount;
        public long CrossContextRefusals => capture.CrossContextRefusals;
        public long SetupFrameWipesBlocked => setupFrameWipesBlocked;

        public static HdrpCullResultsBridge TryInstall(
            object pipelineAsset,
            Action<string> logWarning = null,
            Type hdRenderPipelineTypeOverride = null,
            Type hdCameraTypeOverride = null,
            Type xrSystemTypeOverride = null,
            Type xrPassTypeOverride = null)
        {
            return TryInstallInternal(
                pipelineAsset,
                logWarning,
                null,
                hdRenderPipelineTypeOverride,
                hdCameraTypeOverride,
                xrSystemTypeOverride,
                xrPassTypeOverride);
        }

        internal static HdrpCullResultsBridge TryInstallInternal(
            object pipelineAsset,
            Action<string> logWarning = null,
            ISrpHookBackend hookBackendOverride = null,
            Type hdRenderPipelineTypeOverride = null,
            Type hdCameraTypeOverride = null,
            Type xrSystemTypeOverride = null,
            Type xrPassTypeOverride = null)
        {
            if (pipelineAsset == null) return null;
            return SrpHookSet.TryInstall(activeInstance, "HDRP cull bridge", logWarning, () =>
            {
                var asm = pipelineAsset.GetType().Assembly;
                Type hdrpType = hdRenderPipelineTypeOverride ??
                                asm.GetType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline", false);
                Type hdCamType = hdCameraTypeOverride ??
                                 asm.GetType("UnityEngine.Rendering.HighDefinition.HDCamera", false);
                Type xrSystemType = xrSystemTypeOverride ??
                                    asm.GetType("UnityEngine.Rendering.HighDefinition.XRSystem", false) ??
                                    UnityPipelineAccess.FindLoadedType("UnityEngine.Experimental.Rendering.XRSystem");
                Type xrPassType = xrPassTypeOverride ??
                                  asm.GetType("UnityEngine.Rendering.HighDefinition.XRPass", false) ??
                                  UnityPipelineAccess.FindLoadedType("UnityEngine.Experimental.Rendering.XRPass");

                if (hdrpType == null || hdCamType == null || xrSystemType == null || xrPassType == null)
                    return null;

                return new HdrpCullResultsBridge(pipelineAsset, hookBackendOverride, hdrpType, hdCamType, xrSystemType, xrPassType);
            }, result => result.IsValid);
        }

        HdrpCullResultsBridge(
            object pipelineAsset,
            ISrpHookBackend hookBackendOverride,
            Type hdrpType,
            Type hdCamType,
            Type xrSystemType,
            Type xrPassType)
        {
            // Verify XRPass & HDCamera compatibility (REA-verified members required for multi-pass shared culling).
            const BindingFlags instAny = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            const BindingFlags statAny = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

            var cullingParamsProp = xrPassType.GetProperty("cullingParams", instAny);
            var singlePassProp = xrPassType.GetProperty("singlePassEnabled", instAny);
            var hdCamXrProp = hdCamType.GetProperty("xr", instAny);
            var hdCamGetter = HdrpCameraAccess.Bind(hdCamType);

            if (cullingParamsProp == null ||
                singlePassProp == null || singlePassProp.PropertyType != typeof(bool) ||
                hdCamXrProp == null || hdCamXrProp.PropertyType != xrPassType ||
                hdCamGetter == null)
                return;

            // Verify XRSystem custom layout API (HDRP 7 SetCustomLayout + SetupFrame, or SRP Core 14+ SetLayoutOverride).
            layout = SrpXrLayout.Bind(xrSystemType, xrPassType, instAny,
                allowCustom: FindSetupFrameMethod(xrSystemType, instAny) != null);
            if (layout == null) return;

            // Locate HDRenderPipeline.TryCull (7-arg static bool method ending in ref HDCullingResults).
            var tryCullMethod = FindTryCullMethod(hdrpType, hdCamType, statAny);
            if (tryCullMethod == null) return;

            var tcParams = tryCullMethod.GetParameters();
            Type contextType = tcParams[2].ParameterType;
            Type skyMgrType = tcParams[3].ParameterType;
            Type cullParamsType = tcParams[4].ParameterType;
            Type assetType = tcParams[5].ParameterType;
            Type hdCullResultsType = tcParams[6].ParameterType.GetElementType();

            if (!contextType.IsValueType || !cullParamsType.IsValueType || hdCullResultsType == null)
                return;

            // Prefer Render(ctx, List<Camera>) on HDRP 14 (where Render(ctx, Camera[]) only wraps into a List<Camera>),
            // falling back to Render(ctx, Camera[]) on HDRP 7.
            renderMethod = FindHdrpRenderMethod(hdrpType, contextType);
            if (renderMethod == null) return;

            // Locate the exact method calling TryCull: Render on HDRP 7, or PrepareAndCullCamera on HDRP 14.
            tryCullCallerMethod = FindTryCullCallerMethod(hdrpType, renderMethod, tryCullMethod, instAny);
            if (tryCullCallerMethod == null) return;

            var sceneCull = contextType.GetMethod("Cull", instAny, null, new[] { cullParamsType.MakeByRefType() }, null);
            if (sceneCull == null || sceneCull.ReturnType != hdCullResultsType.GetField("cullingResults", instAny)?.FieldType)
                return;
            var copyReusedDelegate = CompileCullResultsCopier(hdCullResultsType);
            if (copyReusedDelegate == null) return;
            Delegate beginCameraDelegate;
            if (!TryCompileTryCullBeginCameraRendering(tryCullMethod, contextType, out beginCameraDelegate))
                return;
            Delegate updateSkyDelegate = CompileOptionalUpdateSkySettings(skyMgrType, hdCamType);

            // Bind closed generic interceptor for HDRenderPipeline.TryCull (0 B steady-state).
            interceptorType = typeof(HdrpTryCullInterceptor<,,,,,>).MakeGenericType(
                hdCamType, contextType, skyMgrType, cullParamsType, assetType, hdCullResultsType);
            var delegateType = interceptorType.GetNestedType("TryCullDelegate").MakeGenericType(
                hdCamType, contextType, skyMgrType, cullParamsType, assetType, hdCullResultsType);
            var originalTryCullDelegate = Delegate.CreateDelegate(delegateType, tryCullMethod, false);
            if (originalTryCullDelegate == null) return;

            var hooks = new SrpHookSet(hookBackendOverride, "hdrp.cull");
            hook = new SrpCullHook(pipelineAsset, layout, hooks, interceptorType, tryCullMethod, originalTryCullDelegate);
            activeInstance = this;
            try
            {
                interceptorType.GetField("CopyReused").SetValue(null, copyReusedDelegate);
                interceptorType.GetField("BeginCameraRendering").SetValue(null, beginCameraDelegate);
                interceptorType.GetField("UpdateSkySettings").SetValue(null, updateSkyDelegate);
                var innerMethod = ReferenceEquals(tryCullCallerMethod, renderMethod) ? null : tryCullCallerMethod;
                hook.Install(typeof(HdrpCullResultsBridge), renderMethod, innerMethod);
                if (hook.Valid)
                    hooks.Patch(layout.Setter, typeof(HdrpCullResultsBridge).GetMethod(
                        nameof(BeforeSetCustomLayout), BindingFlags.Static | BindingFlags.NonPublic));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        // Installs a custom XRSystem multi-pass layout callback (e.g. multipassId=0/1 sharing cullingPassId=0,
        // singlePassEnabled=false) protected from HDRP's SetupFrame/Initialize null reset.
        public bool TrySetCustomXrLayout(Delegate layoutCallback) => IsValid && layout.TrySet(layoutCallback);

        public void ClearCustomXrLayout() => layout?.Clear();

        public bool TryCaptureLeftEyeCull(ulong cullToken, int cullingMask, ref object capturedHandle)
            => IsValid && hook.Capture(cullToken, ref capturedHandle);

        public bool TryBindRightEyeCull(ulong cullToken, object capturedHandle)
            => IsValid && hook.Bind(cullToken, capturedHandle);

        public void RestoreRightEyeCull() => capture.Restore();

        public void ReleaseCullHandle(ref object capturedHandle) => capture.Release(ref capturedHandle);

        void ISrpSingleContextCullNotifier.SetLeftEyeRecordedCallback(Action callback)
        {
            if (hook != null && capture != null)
                capture.OnRecorded = callback;
        }

        void ISrpSingleContextCullNotifier.AuthorizeCameras(Camera left, Camera right, bool disableOcclusion)
        {
            if (hook != null && capture != null)
                capture.AuthorizeCameras(left, right, disableOcclusion);
        }

        void ISrpSingleContextCullNotifier.ClearAuthorizedCameras()
        {
            if (hook != null && capture != null)
                capture.ClearAuthorizedCameras();
        }

        void ISrpSingleContextCullNotifier.OnCameraBegin(Camera camera)
        {
            if (hook != null && capture != null)
                capture.NotifyTwoPhaseCameraBegin(camera);
        }

        void ISrpSingleContextCullNotifier.OnCameraEnd() { }

        public void Dispose()
        {
            if (!ReferenceEquals(activeInstance, this)) return;
            activeInstance = null;
            try
            {
                if (interceptorType != null)
                {
                    interceptorType.GetField("CopyReused")?.SetValue(null, null);
                    interceptorType.GetField("BeginCameraRendering")?.SetValue(null, null);
                    interceptorType.GetField("UpdateSkySettings")?.SetValue(null, null);
                }
            }
            catch { }
            hook?.Dispose();
        }

        static bool BeforeSetCustomLayout(object __0)
        {
            var inst = activeInstance;
            if (inst == null || inst.layout.Mutating)
                return true;
            // HDRP 7's XRSystem.SetupFrame / SRP Core 14's XRSystem.Initialize can pass null.
            // Protect our actively installed custom stereo layout!
            if (__0 == null && inst.layout.Active)
            {
                ++inst.setupFrameWipesBlocked;
                return false;
            }
            return true;
        }

        static void BeforeRender() => activeInstance?.hook.BeginRender();

        static Exception AfterRender(Exception __exception)
        {
            activeInstance?.capture.EndRender();
            return __exception;
        }

        static IEnumerable<CodeInstruction> TranspileCull(IEnumerable<CodeInstruction> instructions)
            => activeInstance?.hook.Rewrite(instructions) ?? instructions;

        static MethodInfo FindHdrpRenderMethod(Type hdrpType, Type contextType)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var methods = hdrpType.GetMethods(flags);
            MethodInfo arrayOverload = null;
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "Render" || m.ReturnType != typeof(void)) continue;
                var ps = m.GetParameters();
                if (ps.Length != 2 || ps[0].ParameterType != contextType) continue;
                if (ps[1].ParameterType.IsGenericType &&
                    ps[1].ParameterType.GetGenericTypeDefinition() == typeof(List<>) &&
                    ps[1].ParameterType.GetGenericArguments()[0] == typeof(Camera))
                    return m;
                if (ps[1].ParameterType == typeof(Camera[]))
                    arrayOverload = m;
            }
            return arrayOverload;
        }

        static MethodInfo FindTryCullCallerMethod(Type hdrpType, MethodInfo renderMethod, MethodInfo tryCullMethod, BindingFlags instAny)
        {
            if (HdrpMethodBodyScanner.ContainsCallTo(renderMethod, tryCullMethod))
                return renderMethod;

            var methods = hdrpType.GetMethods(instAny);
            MethodInfo found = null;
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "PrepareAndCullCamera") continue;
                if (HdrpMethodBodyScanner.ContainsCallTo(m, tryCullMethod))
                {
                    if (found != null) return null;
                    found = m;
                }
            }
            return found;
        }

        internal static void CopyListContents<TItem>(List<TItem> src, ref List<TItem> dst)
        {
            if (src == null)
            {
                if (dst != null) dst.Clear();
                return;
            }
            if (dst == null || ReferenceEquals(dst, src))
                dst = new List<TItem>(src.Count);
            else
                dst.Clear();
            for (int i = 0; i < src.Count; ++i)
                dst.Add(src[i]);
        }

        static bool KnownListElement(Type item, Type results, bool probes)
        {
            // Numeric indices are copied by value. Other structures, including
            // blittable structures containing native handles, need an explicit contract.
            if (item == typeof(int) || item == typeof(uint)) return true;
            return probes
                ? item.FullName == "UnityEngine.Rendering.HighDefinition.HDProbe" && item.Assembly == results.Assembly
                : item.FullName == "UnityEngine.Rendering.VisibleLight" && item.Assembly == typeof(Camera).Assembly;
        }

        // HDRP 14 Reset() checks out or clears a per-camera CullResult. Its indexer
        // rents each Set from GenericPool. Only HDRP's Clear() may return those sets.
        // Copy the live indices, never the dictionary, sets or backing arrays.
        static Delegate BindDecals<THd, TResult, TSet>(FieldInfo field)
            where TResult : class where TSet : class
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var result = typeof(TResult);
            var set = typeof(TSet);
            // HDRP 7 has only the dictionary. HDRP 14 also stores the total count.
            bool legacy = typeof(THd).IsValueType;
            if (result.BaseType != typeof(object) || set.BaseType != typeof(object) ||
                result.GetFields(flags).Length != (legacy ? 1 : 2) || set.GetFields(flags).Length != 2 ||
                result.GetMethod("Clear", flags, null, Type.EmptyTypes, null)?.ReturnType != typeof(void))
                return null;

            var read = SrpReflection.TryCompile<Func<THd, TResult>>("ReadDecalResults", il =>
            {
                LoadSource(il, typeof(THd));
                il.Emit(OpCodes.Ldfld, field);
            });
            var requests = SrpReflection.BindFieldGetter<Dictionary<int, TSet>>(result.GetField("m_Requests", flags), false);
            var total = SrpReflection.TryBindFieldGetter<int>(result.GetField("m_NumResults", flags));
            var writeTotal = SrpReflection.TryBindFieldSetter<int>(result.GetField("m_NumResults", flags));
            var indices = SrpReflection.BindFieldGetter<int[]>(set.GetField("m_ResultIndices", flags), false);
            var writeIndices = SrpReflection.TryBindFieldSetter<int[]>(set.GetField("m_ResultIndices", flags));
            var count = SrpReflection.BindFieldGetter<int>(set.GetField("m_NumResults", flags), false);
            var writeCount = SrpReflection.TryBindFieldSetter<int>(set.GetField("m_NumResults", flags));
            var get = result.GetMethod("get_Item", flags, null, new[] { typeof(int) }, null);
            if (read == null || get?.ReturnType != set || writeIndices == null || writeCount == null ||
                (!legacy && (total == null || writeTotal == null)))
                return null;
            var rent = (Func<TResult, int, TSet>)Delegate.CreateDelegate(typeof(Func<TResult, int, TSet>), get);

            return new HdrpCopyResults<THd>((THd left, ref THd right) =>
            {
                var src = read(left);
                var dst = read(right);
                var sourceSets = src == null ? null : requests(src);
                var targetSets = dst == null ? null : requests(dst);
                if (sourceSets == null || targetSets == null || ReferenceEquals(sourceSets, targetSets) || targetSets.Count != 0)
                    throw new InvalidOperationException("HDRP decal pool did not provide independent reset results.");

                foreach (var entry in sourceSets)
                {
                    var from = entry.Value;
                    var to = rent(dst, entry.Key);
                    var n = count(from);
                    var input = indices(from);
                    var output = indices(to);
                    if (ReferenceEquals(from, to) || n < 0 || n > (input?.Length ?? 0))
                        throw new InvalidOperationException("Invalid pooled HDRP decal set.");
                    if (input != null && (output == null || output.Length < n || ReferenceEquals(input, output)))
                    {
                        output = new int[input.Length];
                        writeIndices(to, output);
                    }
                    if (n > 0) Array.Copy(input, output, n);
                    writeCount(to, n);
                }
                if (!legacy) writeTotal(dst, sourceSets.Count == 0 ? 0 : total(src));
            });
        }

        internal static Delegate CompileCullResultsCopier(Type type)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                var results = type.GetField("cullingResults", flags)?.FieldType;
                if ((!type.IsValueType && type.BaseType != typeof(object)) || results == null || !results.IsValueType) return null;
                Delegate decals = null;
                var nullableResults = typeof(Nullable<>).MakeGenericType(results);
                var action = typeof(HdrpCopyResults<>).MakeGenericType(type);
                var method = SrpReflection.NewMethod(action, "Ugevr_CopyHdrpCullResults");
                var il = method.GetILGenerator();
                var copy = typeof(HdrpCullResultsBridge).GetMethod(nameof(CopyListContents),
                    BindingFlags.Static | BindingFlags.NonPublic);

                foreach (var field in type.GetFields(flags))
                {
                    var t = field.FieldType;
                    if (field.Name == "decalCullResults")
                    {
                        if (t.Name != "CullResult" || t.DeclaringType?.Name != "DecalSystem" ||
                            t.Assembly != type.Assembly) return null;
                        var set = t.GetNestedType("Set", BindingFlags.Public);
                        if (set == null) return null;
                        decals = (Delegate)typeof(HdrpCullResultsBridge).GetMethod(nameof(BindDecals),
                            BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(type, t, set)
                            .Invoke(null, new object[] { field });
                        if (decals == null) return null;
                        continue;
                    }
                    if (((field.Name == "cullingResults" || field.Name == "uiCullingResults") && t == results) ||
                        (field.Name == "customPassCullingResults" && t == nullableResults))
                    {
                        LoadDestination(il, type);
                        LoadSource(il, type);
                        il.Emit(OpCodes.Ldfld, field);
                        il.Emit(OpCodes.Stfld, field);
                        continue;
                    }

                    // Even a blittable unknown field may own a native handle.
                    bool probes = field.Name == "hdProbeCullingResults";
                    if (!probes && field.Name != "visibleLights" && field.Name != "cullingSplitVisibleLights" &&
                        field.Name != "hdShadowCullingSplitVisibleLights") return null;
                    FieldInfo wrapper = null, list = field;
                    if (!IsList(t))
                    {
                        var members = t.GetFields(flags);
                        if ((!t.IsValueType && t.BaseType != typeof(object)) || members.Length != 1 ||
                            !IsList(members[0].FieldType) || (probes && members[0].Name != "m_VisibleProbes")) return null;
                        wrapper = field;
                        list = members[0];
                    }
                    var item = list.FieldType.GetGenericArguments()[0];
                    if (!KnownListElement(item, type, probes)) return null;
                    var copyList = copy.MakeGenericMethod(item);
                    if (wrapper != null && !t.IsValueType)
                    {
                        var ctor = t.GetConstructor(flags, null, Type.EmptyTypes, null);
                        if (ctor == null) return null;
                        EmitReferenceListCopy(il, type, wrapper, list, ctor, copyList);
                        continue;
                    }

                    LoadSource(il, type);
                    if (wrapper != null) il.Emit(OpCodes.Ldflda, wrapper);
                    il.Emit(OpCodes.Ldfld, list);
                    LoadDestination(il, type);
                    if (wrapper != null) il.Emit(OpCodes.Ldflda, wrapper);
                    il.Emit(OpCodes.Ldflda, list);
                    il.Emit(OpCodes.Call, copyList);
                }
                il.Emit(OpCodes.Ret);
                return Delegate.Combine(decals, method.CreateDelegate(action));
            }
            catch { return null; }
        }

        static bool IsList(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>);

        static void LoadSource(ILGenerator il, Type type)
        {
            if (type.IsValueType) il.Emit(OpCodes.Ldarga_S, (byte)0);
            else il.Emit(OpCodes.Ldarg_0);
        }

        static void LoadDestination(ILGenerator il, Type type)
        {
            il.Emit(OpCodes.Ldarg_1);
            if (!type.IsValueType) il.Emit(OpCodes.Ldind_Ref);
        }

        static void EmitReferenceListCopy(ILGenerator il, Type type, FieldInfo wrapper, FieldInfo list,
            ConstructorInfo ctor, MethodInfo copyList)
        {
            var src = il.DeclareLocal(wrapper.FieldType);
            var dst = il.DeclareLocal(wrapper.FieldType);
            var empty = il.DefineLabel();
            var create = il.DefineLabel();
            var ready = il.DefineLabel();
            var copy = il.DefineLabel();
            var done = il.DefineLabel();

            LoadSource(il, type);
            il.Emit(OpCodes.Ldfld, wrapper);
            il.Emit(OpCodes.Stloc, src);
            LoadDestination(il, type);
            il.Emit(OpCodes.Ldfld, wrapper);
            il.Emit(OpCodes.Stloc, dst);

            // Reuse the destination wrapper unless it is missing or shared with the source.
            il.Emit(OpCodes.Ldloc, src);
            il.Emit(OpCodes.Brfalse, empty);
            il.Emit(OpCodes.Ldloc, dst);
            il.Emit(OpCodes.Brfalse, create);
            il.Emit(OpCodes.Ldloc, dst);
            il.Emit(OpCodes.Ldloc, src);
            il.Emit(OpCodes.Bne_Un, ready);
            il.MarkLabel(create);
            il.Emit(OpCodes.Newobj, ctor);
            il.Emit(OpCodes.Stloc, dst);
            LoadDestination(il, type);
            il.Emit(OpCodes.Ldloc, dst);
            il.Emit(OpCodes.Stfld, wrapper);

            il.MarkLabel(ready);
            il.Emit(OpCodes.Ldloc, src);
            il.Emit(OpCodes.Ldfld, list);
            il.Emit(OpCodes.Br, copy);

            // A missing source clears stale entries without creating a new wrapper.
            il.MarkLabel(empty);
            il.Emit(OpCodes.Ldloc, dst);
            il.Emit(OpCodes.Brfalse, done);
            il.Emit(OpCodes.Ldnull);

            il.MarkLabel(copy);
            il.Emit(OpCodes.Ldloc, dst);
            il.Emit(OpCodes.Ldflda, list);
            il.Emit(OpCodes.Call, copyList);
            il.MarkLabel(done);
        }

        // HDRP 14 invokes RenderPipeline.BeginCameraRendering(renderContext, camera) inside TryCull,
        // whereas HDRP 7 invokes it in Render before calling TryCull. Inspect TryCull's IL: if it
        // invokes BeginCameraRendering, bind that exact static callback so Eye 1 cull reuse preserves
        // balanced Begin/EndCameraRendering for all subscribers, and fail closed if it cannot be bound.
        static bool TryCompileTryCullBeginCameraRendering(MethodInfo tryCullMethod, Type contextType, out Delegate callback)
        {
            callback = null;
            bool callsAnyBegin = HdrpMethodBodyScanner.ContainsCallMatching(tryCullMethod, m =>
                m != null && m.Name.IndexOf("BeginCameraRendering", StringComparison.Ordinal) >= 0);
            if (!callsAnyBegin)
                return true;

            var target = HdrpMethodBodyScanner.FindUniqueCallTarget(tryCullMethod, m =>
            {
                if (m == null || !m.IsStatic || m.ReturnType != typeof(void)) return false;
                if (m.Name != "BeginCameraRendering") return false;
                var ps = m.GetParameters();
                return ps.Length == 2 && ps[0].ParameterType == contextType && ps[1].ParameterType == typeof(Camera);
            });
            if (target == null)
                return false;

            try
            {
                var actionType = typeof(Action<,>).MakeGenericType(contextType, typeof(Camera));
                callback = Delegate.CreateDelegate(actionType, target, false);
                return callback != null;
            }
            catch
            {
                callback = null;
                return false;
            }
        }

        static Delegate CompileOptionalUpdateSkySettings(Type skyMgrType, Type hdCamType)
        {
            if (skyMgrType == null || hdCamType == null) return null;
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var method = skyMgrType.GetMethod("UpdateCurrentSkySettings", instAny, null, new[] { hdCamType }, null);
            if (method == null || method.ReturnType != typeof(void))
                return null;
            try
            {
                var actionType = typeof(Action<,>).MakeGenericType(skyMgrType, hdCamType);
                return Delegate.CreateDelegate(actionType, method, false);
            }
            catch
            {
                return null;
            }
        }

        static MethodInfo FindTryCullMethod(Type hdrpType, Type hdCamType, BindingFlags flags)
        {
            var methods = hdrpType.GetMethods(flags);
            MethodInfo found = null;
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "TryCull" || m.ReturnType != typeof(bool)) continue;
                var ps = m.GetParameters();
                if (ps.Length == 7 &&
                    ps[0].ParameterType == typeof(Camera) &&
                    ps[1].ParameterType == hdCamType &&
                    ps[6].ParameterType.IsByRef)
                {
                    if (found != null) return null;
                    found = m;
                }
            }
            return found;
        }

        static MethodInfo FindSetupFrameMethod(Type xrSystemType, BindingFlags flags)
        {
            var methods = xrSystemType.GetMethods(flags);
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "SetupFrame") continue;
                var ps = m.GetParameters();
                if (ps.Length >= 1 && ps[0].ParameterType == typeof(Camera[]))
                    return m;
            }
            return null;
        }
    }
}
