using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace Ugevr
{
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
        public static Action<THdCullResults, THdCullResults> CopyReused;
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
                if (capture.Generation == capturedGeneration &&
                    SrpContextEquality<TContext>.AreEqual(ref renderContext, ref capturedContext) &&
                    capture.TryReuse(out var reused, camera))
                {
                    if (CopyReused != null &&
                        !ReferenceEquals(cullingResults, null) &&
                        !ReferenceEquals(reused, null))
                    {
                        CopyReused(reused, cullingResults);
                    }
                    else
                    {
                        cullingResults = reused;
                    }
                    if (UpdateSkySettings != null && !ReferenceEquals(skyManager, null))
                        UpdateSkySettings(skyManager, hdCamera);
                    return true;
                }
                capture.Invalidate();
            }

            bool ok = Original(camera, hdCamera, renderContext, skyManager, cullingParams, hdrp, ref cullingResults);
            if (ok && capture != null)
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

            Delegate copyReusedDelegate = null;
            if (!hdCullResultsType.IsValueType)
            {
                copyReusedDelegate = CompileReferenceCullResultsCopier(hdCullResultsType);
                if (copyReusedDelegate == null) return;
            }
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

        static bool IsUnmanagedValueType(Type type, int depth = 0)
        {
            if (type == null || depth > 8) return false;
            if (type.IsPrimitive || type.IsEnum || type == typeof(IntPtr) || type == typeof(UIntPtr))
                return true;
            if (!type.IsValueType) return false;
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var fields = type.GetFields(instAny);
            for (int i = 0; i < fields.Length; ++i)
            {
                var ft = fields[i].FieldType;
                if (ft == type) continue;
                if (!IsUnmanagedValueType(ft, depth + 1))
                    return false;
            }
            return true;
        }

        internal static Delegate CompileReferenceCullResultsCopier(Type type)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                var results = type.GetField("cullingResults", flags)?.FieldType;
                if (results == null || !results.IsValueType) return null;
                var nullableResults = typeof(Nullable<>).MakeGenericType(results);
                var action = typeof(Action<,>).MakeGenericType(type, type);
                var method = SrpReflection.NewMethod(action, "Ugevr_CopyHdrpClassCullResults");
                var il = method.GetILGenerator();
                var copy = typeof(HdrpCullResultsBridge).GetMethod(nameof(CopyListContents),
                    BindingFlags.Static | BindingFlags.NonPublic);

                foreach (var field in type.GetFields(flags))
                {
                    var t = field.FieldType;
                    if (t == results || t == nullableResults || IsUnmanagedValueType(t))
                    {
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldarg_0);
                        il.Emit(OpCodes.Ldfld, field);
                        il.Emit(OpCodes.Stfld, field);
                        continue;
                    }

                    // Only lists and single-list wrappers can be copied independently.
                    // Reject the entire layout for other mutable state (e.g. decal results).
                    FieldInfo wrapper = null, list = field;
                    if (!IsList(t))
                    {
                        var members = t.GetFields(flags);
                        if (members.Length != 1 || !IsList(members[0].FieldType)) return null;
                        wrapper = field;
                        list = members[0];
                    }
                    var copyList = copy.MakeGenericMethod(list.FieldType.GetGenericArguments());
                    if (wrapper != null && !t.IsValueType)
                    {
                        var ctor = t.GetConstructor(flags, null, Type.EmptyTypes, null);
                        if (ctor == null) return null;
                        EmitReferenceListCopy(il, wrapper, list, ctor, copyList);
                        continue;
                    }

                    il.Emit(OpCodes.Ldarg_0);
                    if (wrapper != null) il.Emit(OpCodes.Ldflda, wrapper);
                    il.Emit(OpCodes.Ldfld, list);
                    il.Emit(OpCodes.Ldarg_1);
                    if (wrapper != null) il.Emit(OpCodes.Ldflda, wrapper);
                    il.Emit(OpCodes.Ldflda, list);
                    il.Emit(OpCodes.Call, copyList);
                }
                il.Emit(OpCodes.Ret);
                return method.CreateDelegate(action);
            }
            catch { return null; }
        }

        static bool IsList(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>);

        static void EmitReferenceListCopy(ILGenerator il, FieldInfo wrapper, FieldInfo list,
            ConstructorInfo ctor, MethodInfo copyList)
        {
            var src = il.DeclareLocal(wrapper.FieldType);
            var dst = il.DeclareLocal(wrapper.FieldType);
            var empty = il.DefineLabel();
            var create = il.DefineLabel();
            var ready = il.DefineLabel();
            var copy = il.DefineLabel();
            var done = il.DefineLabel();

            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, wrapper);
            il.Emit(OpCodes.Stloc, src);
            il.Emit(OpCodes.Ldarg_1);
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
            il.Emit(OpCodes.Ldarg_1);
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
