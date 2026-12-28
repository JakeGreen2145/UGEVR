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

    // Only the enclosing Render may share TryCull results. HDRP 14 gives each
    // eye a pooled container, so copy supported fields and retain its identity.
    internal sealed class HdrpCullResultsBridge : SrpCullBridge
    {
        static HdrpCullResultsBridge activeInstance;

        readonly Type interceptorType;

        public override bool IsValid => ReferenceEquals(activeInstance, this) && hook != null && hook.Valid;
        internal static HdrpCullResultsBridge TryInstall(
            object pipelineAsset,
            Action<string> logWarning = null,
            ISrpHookBackend hookBackendOverride = null,
            Type hdRenderPipelineTypeOverride = null,
            Type hdCameraTypeOverride = null)
        {
            if (pipelineAsset == null) return null;
            return SrpHookSet.TryInstall(activeInstance, "HDRP cull bridge", logWarning, () =>
            {
                var asm = pipelineAsset.GetType().Assembly;
                Type hdrpType = hdRenderPipelineTypeOverride ??
                                asm.GetType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline", false);
                Type hdCamType = hdCameraTypeOverride ??
                                 asm.GetType("UnityEngine.Rendering.HighDefinition.HDCamera", false);
                if (hdrpType == null || hdCamType == null)
                    return null;

                return new HdrpCullResultsBridge(pipelineAsset, hookBackendOverride, hdrpType, hdCamType);
            }, result => result.IsValid);
        }

        HdrpCullResultsBridge(
            object pipelineAsset,
            ISrpHookBackend hookBackendOverride,
            Type hdrpType,
            Type hdCamType)
        {
            const BindingFlags instAny = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            const BindingFlags statAny = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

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
            var renderMethod = SrpCullHook.FindRenderMethod(hdrpType, contextType);
            if (renderMethod == null) return;

            // Locate the exact method calling TryCull: Render on HDRP 7, or PrepareAndCullCamera on HDRP 14.
            var tryCullCallerMethod = FindTryCullCallerMethod(hdrpType, renderMethod, tryCullMethod, instAny);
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
            hook = new SrpCullHook(pipelineAsset, hooks, interceptorType, tryCullMethod, originalTryCullDelegate);
            activeInstance = this;
            try
            {
                interceptorType.GetField("CopyReused").SetValue(null, copyReusedDelegate);
                interceptorType.GetField("UpdateSkySettings").SetValue(null, updateSkyDelegate);
                var innerMethod = ReferenceEquals(tryCullCallerMethod, renderMethod) ? null : tryCullCallerMethod;
                hook.Install(typeof(HdrpCullResultsBridge), renderMethod, innerMethod);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public override void Dispose()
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
            ReleaseHook();
        }

        static void BeforeRender() => activeInstance?.hook.BeginRender();

        static Exception AfterRender(Exception __exception)
        {
            activeInstance?.Context.EndRender();
            return __exception;
        }

        static IEnumerable<CodeInstruction> TranspileCull(IEnumerable<CodeInstruction> instructions)
            => activeInstance?.hook.Rewrite(instructions) ?? instructions;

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
    }
}
