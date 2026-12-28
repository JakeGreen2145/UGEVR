using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace Ugevr
{
    // REA-verified URP generation-only shadow pass suppressor implementing ISrpShadowPassSuppressor.
    // Verified against Unity.RenderPipelines.Universal.Runtime.dll (URP 7, Unity 2019.4):
    //   - MainLightShadowCasterPass.RenderMainLightCascadeShadowmap -> ShadowUtils.RenderShadowSlice
    //     + SetupMainLightShadowReceiverConstants
    //
    // On Right-eye suppression, skips ONLY ShadowUtils.RenderShadowSlice caster draws while
    // keeping CoreUtils.SetKeyword + SetupMainLightShadowReceiverConstants active with Eye 0's
    // retained shadowmap texture, cascade slices, and split spheres. Never touches
    // UniversalAdditionalCameraData.renderShadows (which would disable sampling).
    // AdditionalLightsShadowCasterPass is intentionally left unpatched so punctual/spot lights
    // render independently per eye without visible-light index aliasing.
    // Fails closed and unpatches cleanly on any signature mismatch, pipeline swap, exception, or Dispose().
    public sealed class UrpShadowPassSuppressor : ISrpShadowPassSuppressor, ISrpLeftEyeShadowCaptureGate, IDisposable
    {
        const string MainLightShadowmapProperty = "_MainLightShadowmapTexture";

        static UrpShadowPassSuppressor activeInstance;
        static bool mainLightSkipActive;

        // Transpiler counters used synchronously during Harmony.Patch to fail closed on 0 matches.
        static int transpiledMainSliceCalls;
        static int transpiledMainReceiverCalls;

        readonly SrpHookSet hooks;
        readonly SrpShadowCapture capture;
        readonly ISrpShadowGlobalBridge shadowBridge;
        readonly int mainShadowMapPropId;

        readonly Func<object, object> getMainTex;
        readonly Action<object, object> setMainTex;
        readonly Type mainTexFieldType;
        readonly Func<object, Array> getMainSlices;
        readonly Func<object, Vector4[]> getMainSplitDistances;
        readonly Func<object, int> getMainCascadeCount;
        readonly Func<object, int> getMainWidth;
        readonly Func<object, int> getMainHeight;

        // Preallocated buffers for 0 B steady-state snapshot & restore.
        Array capturedMainSlices;
        Array savedRightMainSlices;
        Vector4[] capturedMainSplitDistances;
        Vector4[] savedRightMainSplitDistances;
        int capturedMainCascadeCount;
        int capturedMainWidth;
        int capturedMainHeight;
        int currentCallMainLightId;
        bool mainSwapActive;
        object savedRightMainTex;

        // Active camera guard (prevents suppressing nested reflection/probe cameras during Eye 1).
        readonly Camera[] cameraStack = new Camera[8];
        int cameraStackDepth;
        readonly SrpEventPair cameraEvents;

        bool ready;
        bool disposed;

        long mainLightPassesSkipped;
        long mainLightSlicesSkipped;

        public bool IsReady => !disposed && ready && ReferenceEquals(activeInstance, this);
        public bool IsSuppressed => !disposed && capture.Right != null;
        public bool HasAdditionalLightsHook => false;
        public long MainLightPassesSkipped => mainLightPassesSkipped;
        public long MainLightSlicesSkipped => mainLightSlicesSkipped;
        public long AdditionalLightPassesSkipped => 0;
        public long AdditionalLightSlicesSkipped => 0;
        public long FallbackCount => capture.Fallbacks;

        public static UrpShadowPassSuppressor TryInstall(
            object pipelineAsset,
            ISrpShadowGlobalBridge shadowGlobalBridge,
            Action<string> logWarning = null,
            Type mainLightPassTypeOverride = null,
            Type additionalLightsPassTypeOverride = null,
            Type renderPipelineManagerTypeOverride = null)
        {
            return TryInstallInternal(
                pipelineAsset,
                shadowGlobalBridge,
                logWarning,
                null,
                mainLightPassTypeOverride,
                additionalLightsPassTypeOverride,
                renderPipelineManagerTypeOverride);
        }

        internal static UrpShadowPassSuppressor TryInstallInternal(
            object pipelineAsset,
            ISrpShadowGlobalBridge shadowGlobalBridge,
            Action<string> logWarning = null,
            ISrpHookBackend hookBackendOverride = null,
            Type mainLightPassTypeOverride = null,
            Type additionalLightsPassTypeOverride = null,
            Type renderPipelineManagerTypeOverride = null)
        {
            if (pipelineAsset == null || shadowGlobalBridge == null || !shadowGlobalBridge.IsValid)
                return null;
            if (activeInstance != null)
            {
                if (logWarning != null)
                    logWarning("URP shadow suppressor already installed; refusing duplicate install.");
                return null;
            }

            try
            {
                var asm = pipelineAsset.GetType().Assembly;
                Type mainType = mainLightPassTypeOverride ??
                                asm.GetType("UnityEngine.Rendering.Universal.Internal.MainLightShadowCasterPass", false);
                if (mainType == null)
                    return null;

                var instance = new UrpShadowPassSuppressor(
                    pipelineAsset,
                    shadowGlobalBridge,
                    hookBackendOverride,
                    mainType,
                    renderPipelineManagerTypeOverride);

                if (!instance.IsReady)
                {
                    instance.Dispose();
                    return null;
                }
                return instance;
            }
            catch (Exception ex)
            {
                if (logWarning != null)
                    logWarning("URP shadow suppressor failed closed during install: " + ex.Message);
                return null;
            }
        }

        UrpShadowPassSuppressor(
            object pipelineAsset,
            ISrpShadowGlobalBridge shadowGlobalBridge,
            ISrpHookBackend hookBackendOverride,
            Type mainLightPassType,
            Type renderPipelineManagerTypeOverride)
        {
            capture = new SrpShadowCapture(pipelineAsset);
            shadowBridge = shadowGlobalBridge;
            mainShadowMapPropId = shadowGlobalBridge.PropertyToId(MainLightShadowmapProperty);
            if (mainShadowMapPropId < 0) return;

            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            var mainRenderMethod = SrpReflection.FindSingleMethodByName(mainLightPassType, "RenderMainLightCascadeShadowmap", instAny);
            var mainReceiverMethod = SrpReflection.FindSingleMethodByName(mainLightPassType, "SetupMainLightShadowReceiverConstants", instAny);
            if (mainRenderMethod == null || mainReceiverMethod == null || mainRenderMethod.ReturnType != typeof(void))
                return;

            var mainTexField = mainLightPassType.GetField("m_MainLightShadowmapTexture", instAny);
            var mainSlicesField = mainLightPassType.GetField("m_CascadeSlices", instAny);
            var mainSplitField = mainLightPassType.GetField("m_CascadeSplitDistances", instAny);
            var mainCascadeCountField = mainLightPassType.GetField("m_ShadowCasterCascadesCount", instAny);
            var mainWidthField = mainLightPassType.GetField("m_ShadowmapWidth", instAny);
            var mainHeightField = mainLightPassType.GetField("m_ShadowmapHeight", instAny);

            if (mainTexField == null || mainSlicesField == null || mainSplitField == null ||
                mainCascadeCountField == null || mainWidthField == null || mainHeightField == null)
                return;
            if (mainTexField.FieldType.IsValueType || !mainSlicesField.FieldType.IsArray ||
                mainSplitField.FieldType != typeof(Vector4[]) ||
                mainCascadeCountField.FieldType != typeof(int) ||
                mainWidthField.FieldType != typeof(int) ||
                mainHeightField.FieldType != typeof(int))
                return;

            mainTexFieldType = mainTexField.FieldType;
            getMainTex = SrpReflection.BindFieldGetter<object>(mainTexField, false);
            setMainTex = CompileFieldSetter(mainLightPassType, mainTexField);
            getMainSlices = SrpReflection.BindFieldGetter<Array>(mainSlicesField, false);
            getMainSplitDistances = SrpReflection.BindFieldGetter<Vector4[]>(mainSplitField, false);
            getMainCascadeCount = SrpReflection.BindFieldGetter<int>(mainCascadeCountField, false);
            getMainWidth = SrpReflection.BindFieldGetter<int>(mainWidthField, false);
            getMainHeight = SrpReflection.BindFieldGetter<int>(mainHeightField, false);

            if (setMainTex == null) return;

            var mainParams = mainRenderMethod.GetParameters();
            if (mainParams == null || mainParams.Length < 3)
                return;
            Type lightDataParamType = mainParams[2].ParameterType;
            bool lightDataByRef = lightDataParamType.IsByRef;
            Type lightDataType = lightDataByRef ? lightDataParamType.GetElementType() : lightDataParamType;
            var mainPrefix = BindUrpLightDataPrefix(lightDataType, lightDataByRef);
            if (mainPrefix == null)
                return;

            hooks = new SrpHookSet(hookBackendOverride, "urp.shadow");
            activeInstance = this;

            try
            {
                transpiledMainSliceCalls = 0;
                transpiledMainReceiverCalls = 0;

                var mainTranspiler = typeof(UrpShadowPassSuppressor).GetMethod("TranspileRenderMainLight", BindingFlags.Static | BindingFlags.NonPublic);
                var mainFinalizer = typeof(UrpShadowPassSuppressor).GetMethod("AfterRenderMainLight", BindingFlags.Static | BindingFlags.NonPublic);

                hooks.Patch(mainRenderMethod, mainPrefix, null, mainTranspiler, mainFinalizer);

                if (transpiledMainSliceCalls <= 0 || transpiledMainReceiverCalls <= 0) return;

                // Suppression requires positive camera identity from both callbacks.
                cameraEvents = SrpCameraPass.BindCameraEvents(renderPipelineManagerTypeOverride,
                    NotifyCameraRenderBegin, NotifyCameraRenderEnd, false)?.Attach();
                ready = cameraEvents != null;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void BeginLeftEyeShadowCapture(
            Camera leftEyeCamera,
            int frameCount,
            long pairGeneration,
            float[] expectedCullingMatrix,
            StereoShadowCascade[] plannedCascades,
            int plannedCascadeCount,
            int expectedLightInstanceId = 0)
        {
            if (!IsReady) return;
            currentCallMainLightId = 0;
            capture.Begin(leftEyeCamera, frameCount, pairGeneration, expectedCullingMatrix,
                plannedCascades, plannedCascadeCount, expectedLightInstanceId);
        }

        public bool EndLeftEyeShadowCapture(long pairGeneration) => IsReady && capture.End(pairGeneration);

        public void InvalidateShadowCapture()
        {
            capture.Reset();
            currentCallMainLightId = 0;
        }

        public bool SuppressRightEyeShadows(Camera rightEyeCamera)
        {
            if (!IsReady || rightEyeCamera == null) return false;
            mainLightSkipActive = false;
            return capture.Suppress(rightEyeCamera);
        }

        public void RestoreRightEyeShadows()
        {
            mainLightSkipActive = false;
            InvalidateShadowCapture();
        }

        // Exposed for deterministic unit testing and optional external camera tracking.
        void NotifyCameraRenderBegin(Camera camera)
        {
            if (cameraStackDepth < cameraStack.Length)
                cameraStack[cameraStackDepth] = camera;
            ++cameraStackDepth;
        }

        void NotifyCameraRenderEnd(Camera camera)
        {
            if (cameraStackDepth <= 0) return;
            --cameraStackDepth;
            if (cameraStackDepth < cameraStack.Length)
                cameraStack[cameraStackDepth] = null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            ready = false;
            RestoreRightEyeShadows();
            try { cameraEvents?.Dispose(); } catch { }
            hooks?.Dispose();
            if (ReferenceEquals(activeInstance, this))
                activeInstance = null;
        }

        // Nested probes must not consume or replace another camera's capture.
        Camera CurrentCamera => cameraStackDepth > 0 && cameraStackDepth <= cameraStack.Length
            ? cameraStack[cameraStackDepth - 1] : null;

        bool IsTargetRightEyeActive() => capture.IsCurrentRight && ReferenceEquals(CurrentCamera, capture.Right);

        static bool ShouldSkipMainLightShadowSlice()
        {
            if (!mainLightSkipActive) return false;
            var inst = activeInstance;
            if (inst != null) ++inst.mainLightSlicesSkipped;
            return true;
        }

        internal static void BeforeRenderMainLightCore(object __instance, int selectedLightId)
        {
            mainLightSkipActive = false;
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || __instance == null) return;
            inst.mainSwapActive = false;
            inst.currentCallMainLightId = 0;

            if (!inst.IsTargetRightEyeActive())
            {
                // A nested reflection probe or foreign camera rendering shadows during the
                // Right-eye suppression window can overwrite global shadow textures/uniforms.
                // Disarm suppression immediately so the Right eye renders its own shadows safely.
                if (inst.capture.Suppressed)
                    inst.capture.Discard(true);
                else if (inst.capture.Authorizes(inst.CurrentCamera))
                    inst.currentCallMainLightId = selectedLightId;
                return;
            }

            if (!inst.capture.Owns(__instance) ||
                selectedLightId == 0 || selectedLightId != inst.capture.Light)
            {
                ++inst.capture.Fallbacks;
                return;
            }

            try
            {
                int curCascades = inst.getMainCascadeCount(__instance);
                int curW = inst.getMainWidth(__instance);
                int curH = inst.getMainHeight(__instance);
                if (curCascades <= 0 || curCascades != inst.capturedMainCascadeCount ||
                    curW != inst.capturedMainWidth || curH != inst.capturedMainHeight)
                {
                    ++inst.capture.Fallbacks;
                    return;
                }

                object retainedTex = inst.shadowBridge.GetGlobalTexture(inst.mainShadowMapPropId);
                if (retainedTex == null || !inst.mainTexFieldType.IsInstanceOfType(retainedTex))
                {
                    ++inst.capture.Fallbacks;
                    return;
                }

                Array curSlices = inst.getMainSlices(__instance);
                Vector4[] curSplits = inst.getMainSplitDistances(__instance);
                if (curSlices == null || curSplits == null ||
                    inst.capturedMainSlices == null || inst.capturedMainSplitDistances == null ||
                    curSlices.Length < curCascades || inst.capturedMainSlices.Length < curSlices.Length ||
                    curSlices.GetType() != inst.capturedMainSlices.GetType() ||
                    curSplits.Length < curCascades || inst.capturedMainSplitDistances.Length < curSplits.Length)
                {
                    ++inst.capture.Fallbacks;
                    return;
                }

                if (inst.savedRightMainSlices == null || inst.savedRightMainSlices.Length < curSlices.Length)
                    inst.savedRightMainSlices = Array.CreateInstance(curSlices.GetType().GetElementType(), curSlices.Length);
                if (inst.savedRightMainSplitDistances == null || inst.savedRightMainSplitDistances.Length < curSplits.Length)
                    inst.savedRightMainSplitDistances = new Vector4[curSplits.Length];

                inst.savedRightMainTex = inst.getMainTex(__instance);
                Array.Copy(curSlices, 0, inst.savedRightMainSlices, 0, curSlices.Length);
                Array.Copy(curSplits, 0, inst.savedRightMainSplitDistances, 0, curSplits.Length);

                inst.setMainTex(__instance, retainedTex);
                Array.Copy(inst.capturedMainSlices, 0, curSlices, 0, curSlices.Length);
                Array.Copy(inst.capturedMainSplitDistances, 0, curSplits, 0, curSplits.Length);

                inst.mainSwapActive = true;
                mainLightSkipActive = true;
                ++inst.mainLightPassesSkipped;
            }
            catch
            {
                mainLightSkipActive = false;
                inst.mainSwapActive = false;
                ++inst.capture.Fallbacks;
            }
        }

        static Exception AfterRenderMainLight(object __instance, Exception __exception)
        {
            mainLightSkipActive = false;
            var inst = activeInstance;
            if (inst == null || __instance == null) return __exception;
            int callLightId = inst.currentCallMainLightId;
            inst.currentCallMainLightId = 0;

            if (inst.mainSwapActive)
            {
                inst.mainSwapActive = false;
                try
                {
                    inst.setMainTex(__instance, inst.savedRightMainTex);
                    Array curSlices = inst.getMainSlices(__instance);
                    if (curSlices != null && inst.savedRightMainSlices != null && inst.savedRightMainSlices.Length >= curSlices.Length)
                        Array.Copy(inst.savedRightMainSlices, 0, curSlices, 0, curSlices.Length);
                    Vector4[] curSplits = inst.getMainSplitDistances(__instance);
                    if (curSplits != null && inst.savedRightMainSplitDistances != null && inst.savedRightMainSplitDistances.Length >= curSplits.Length)
                        Array.Copy(inst.savedRightMainSplitDistances, 0, curSplits, 0, curSplits.Length);
                }
                catch { }
                finally
                {
                    inst.savedRightMainTex = null;
                }
                return __exception;
            }

            // Left-eye / non-suppressed path: only capture inside an authorized left-eye bracket.
            // Any intervening desktop, probe, foreign camera, or same-camera fallback shadow pass
            // overwrites global shadow textures/uniforms and invalidates prior captures/suppression.
            if (!inst.IsReady)
                return __exception;
            if (inst.capture.Suppressed)
            {
                inst.capture.Discard(!inst.IsTargetRightEyeActive());
                return __exception;
            }
            long generation = inst.capture.Generation;
            if (__exception != null || !inst.capture.Authorizes(inst.CurrentCamera) ||
                !inst.capture.MatchesLight(callLightId))
            {
                inst.capture.Discard();
                return __exception;
            }

            try
            {
                int cascades = inst.getMainCascadeCount(__instance);
                int w = inst.getMainWidth(__instance);
                int h = inst.getMainHeight(__instance);
                Array slices = inst.getMainSlices(__instance);
                Vector4[] splits = inst.getMainSplitDistances(__instance);
                bool coverageVerified =
                    cascades > 0 && w > 0 && h > 0 && slices != null && splits != null &&
                    slices.Length >= cascades && splits.Length >= cascades &&
                    inst.capture.CoversUnion() && inst.capture.CoversCascades(splits, cascades, false);
                if (coverageVerified)
                {
                    if (inst.capturedMainSlices == null || inst.capturedMainSlices.Length < slices.Length)
                        inst.capturedMainSlices = Array.CreateInstance(slices.GetType().GetElementType(), slices.Length);
                    if (inst.capturedMainSplitDistances == null || inst.capturedMainSplitDistances.Length < splits.Length)
                        inst.capturedMainSplitDistances = new Vector4[splits.Length];

                    Array.Copy(slices, 0, inst.capturedMainSlices, 0, slices.Length);
                    Array.Copy(splits, 0, inst.capturedMainSplitDistances, 0, splits.Length);
                    inst.capturedMainCascadeCount = cascades;
                    inst.capturedMainWidth = w;
                    inst.capturedMainHeight = h;
                    if (!inst.capture.Record(generation, __instance, callLightId))
                        inst.capture.Discard(true);
                }
                else inst.capture.Discard(true);
            }
            catch { inst.capture.Discard(); }

            return __exception;
        }

        static IEnumerable<CodeInstruction> TranspileRenderMainLight(IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            var skipCheck = typeof(UrpShadowPassSuppressor).GetMethod(
                "ShouldSkipMainLightShadowSlice", BindingFlags.Static | BindingFlags.NonPublic);
            return TranspileShadowSliceCalls(
                instructions,
                il,
                skipCheck,
                "SetupMainLightShadowReceiverConstants",
                ref transpiledMainSliceCalls,
                ref transpiledMainReceiverCalls);
        }

        static IEnumerable<CodeInstruction> TranspileShadowSliceCalls(
            IEnumerable<CodeInstruction> instructions,
            ILGenerator il,
            MethodInfo skipPredicate,
            string receiverMethodName,
            ref int matchedSliceCalls,
            ref int matchedReceiverCalls)
        {
            var output = new List<CodeInstruction>();
            foreach (var instr in instructions)
            {
                if ((instr.opcode == OpCodes.Call || instr.opcode == OpCodes.Callvirt) &&
                    instr.operand is MethodInfo callee)
                {
                    if (callee.Name == receiverMethodName)
                    {
                        ++matchedReceiverCalls;
                        output.Add(instr);
                        continue;
                    }

                    if (callee.Name == "RenderShadowSlice" && callee.ReturnType == typeof(void))
                    {
                        ++matchedSliceCalls;
                        Label skipLabel = il.DefineLabel();
                        Label afterLabel = il.DefineLabel();

                        var checkInstr = new CodeInstruction(OpCodes.Call, skipPredicate);
                        if (instr.labels != null && instr.labels.Count > 0)
                        {
                            checkInstr.labels.AddRange(instr.labels);
                            instr.labels.Clear();
                        }
                        if (instr.blocks != null && instr.blocks.Count > 0)
                        {
                            checkInstr.blocks.AddRange(instr.blocks);
                            instr.blocks.Clear();
                        }

                        output.Add(checkInstr);
                        output.Add(new CodeInstruction(OpCodes.Brtrue, skipLabel));
                        output.Add(instr);
                        output.Add(new CodeInstruction(OpCodes.Br, afterLabel));

                        int popCount = callee.GetParameters().Length + (callee.IsStatic ? 0 : 1);
                        for (int p = 0; p < popCount; ++p)
                        {
                            var popInstr = new CodeInstruction(OpCodes.Pop);
                            if (p == 0) popInstr.labels.Add(skipLabel);
                            output.Add(popInstr);
                        }

                        var nopAfter = new CodeInstruction(OpCodes.Nop);
                        if (popCount == 0) nopAfter.labels.Add(skipLabel);
                        nopAfter.labels.Add(afterLabel);
                        output.Add(nopAfter);
                        continue;
                    }
                }

                output.Add(instr);
            }
            return output;
        }

        static MethodInfo BindUrpLightDataPrefix(Type lightDataType, bool byRef)
        {
            if (lightDataType == null) return null;
            try
            {
                var helper = typeof(UrpShadowPassSuppressor).GetMethod(
                    "BindUrpLightDataPrefixGeneric", BindingFlags.Static | BindingFlags.NonPublic);
                return (MethodInfo)helper.MakeGenericMethod(lightDataType).Invoke(null, new object[] { byRef });
            }
            catch
            {
                return null;
            }
        }

        static MethodInfo BindUrpLightDataPrefixGeneric<TLightData>(bool byRef)
        {
            var reader = SrpVisibleLightIdentity.CompileLightDataMainLightIdReader<TLightData>();
            if (reader == null) return null;
            UrpMainLightHookHelper<TLightData>.ReadMainLightId = reader;
            return typeof(UrpMainLightHookHelper<TLightData>).GetMethod(
                byRef ? "BeforeRenderMainLightByRef" : "BeforeRenderMainLightByVal",
                BindingFlags.Static | BindingFlags.Public);
        }

        internal static Action<object, object> CompileFieldSetter(Type ownerType, FieldInfo field)
        {
            if (ownerType == null || field == null || field.IsStatic || field.FieldType.IsValueType) return null;
            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_Set_" + ownerType.Name + "_" + field.Name,
                    typeof(void),
                    new[] { typeof(object), typeof(object) },
                    typeof(UrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, ownerType);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Castclass, field.FieldType);
                il.Emit(OpCodes.Stfld, field);
                il.Emit(OpCodes.Ret);
                return (Action<object, object>)dm.CreateDelegate(typeof(Action<object, object>));
            }
            catch
            {
                return null;
            }
        }
    }

    internal static class UrpMainLightHookHelper<TLightData>
    {
        public static SrpVisibleLightIdentity.RefIntReader<TLightData> ReadMainLightId;

        public static void BeforeRenderMainLightByRef(object __instance, ref TLightData __2)
        {
            int lightId = 0;
            try
            {
                var reader = ReadMainLightId;
                if (reader != null)
                    lightId = reader(ref __2);
            }
            catch { lightId = 0; }
            UrpShadowPassSuppressor.BeforeRenderMainLightCore(__instance, lightId);
        }

        public static void BeforeRenderMainLightByVal(object __instance, TLightData __2)
        {
            int lightId = 0;
            try
            {
                var reader = ReadMainLightId;
                if (reader != null)
                    lightId = reader(ref __2);
            }
            catch { lightId = 0; }
            UrpShadowPassSuppressor.BeforeRenderMainLightCore(__instance, lightId);
        }
    }

    // Zero-allocation generic call-site interceptor for ScriptableRenderContext.Cull(ref ScriptableCullingParameters)
    // inside UniversalRenderPipeline.RenderSingleCamera. Enforces strict single-ScriptableRenderContext lifetime:
    // captured native CullingResults are invalidated immediately when UniversalRenderPipeline.Render exits.
    internal static class UrpCullCallInterceptor<TContext, TParams, TResults>
        where TContext : struct
        where TParams : struct
        where TResults : struct
    {
        public delegate TResults CullDelegate(ref TContext context, ref TParams parameters);

#pragma warning disable 0649
        public static CullDelegate Original;
        public static SrpCullContext<TResults> ActiveContext;
#pragma warning restore 0649

        static TContext capturedContext;
        static long capturedGeneration;

        public static TResults Intercept(ref TContext context, ref TParams parameters)
        {
            var capture = ActiveContext;
            if (capture != null && capture.RightEyeBound)
            {
                if (capture.Generation == capturedGeneration &&
                    SrpContextEquality<TContext>.AreEqual(ref context, ref capturedContext))
                {
                    if (capture.TryReuse(out var reused)) return reused;
                }
                else
                {
                    capture.Invalidate();
                }
            }

            TResults results = Original(ref context, ref parameters);
            if (capture != null)
            {
                if (capture.CanRecord())
                {
                    capturedContext = context;
                    capturedGeneration = capture.Generation;
                    capture.Record(results);
                }
                else
                {
                    capture.ObserveNativeCull();
                    capture.Record(results);
                }
            }
            return results;
        }
    }

    // Zero-allocation RenderSingleCamera tracker binding exact CameraData.camera identity
    // even for procedural RenderSingleCamera calls that bypass RenderPipelineManager events.
    internal static class UrpSingleCameraTracker<TCameraData>
    {
        public delegate Camera ReadCameraDelegate(ref TCameraData data);
#pragma warning disable 0649
        public static ReadCameraDelegate ReadCamera;
        public static SrpCullContext ActiveContext;
#pragma warning restore 0649

        static void BeforeByVal(TCameraData __1)
        {
            var ctx = ActiveContext;
            var reader = ReadCamera;
            if (ctx != null && reader != null) ctx.BeginCamera(reader(ref __1));
        }

        static void BeforeByRef(ref TCameraData __1)
        {
            var ctx = ActiveContext;
            var reader = ReadCamera;
            if (ctx != null && reader != null) ctx.BeginCamera(reader(ref __1));
        }

        static Exception After(Exception __exception)
        {
            ActiveContext?.EndCamera();
            return __exception;
        }
    }

    // REA-verified URP shared stereo culling bridge implementing ISrpCullResultsBridge.
    // Supports:
    //   1. Harmony interception of ScriptableRenderContext.Cull inside UniversalRenderPipeline.RenderSingleCamera,
    //      STRICTLY bounded to a single live UniversalRenderPipeline.Render(context, ...) ScriptableRenderContext
    //      lifetime (immediately invalidating native CullingResults on Render exit so cross-Camera.Render() stale
    //      reuse is always refused!).
    //   2. SRP Core 14+/17+ UnityEngine.Experimental.Rendering.XRSystem.SetLayoutOverride / XRPass multi-pass
    //      shared culling capability probing & lifecycle management where present.
    public sealed class UrpCullResultsBridge : ISrpCullResultsBridge, ISrpSingleContextCullNotifier, IDisposable
    {
        static UrpCullResultsBridge activeInstance;

        readonly SrpXrLayout layout;
        readonly SrpCullHook hook;
        readonly Type singleCameraTrackerType;
        SrpCullContext capture => hook.Context;

        public bool IsValid => ReferenceEquals(activeInstance, this) && hook != null && hook.Valid;
        public bool IsInRenderContext => IsValid && capture.InRender;
        public bool IsRightEyeBound => IsValid && capture.RightEyeBound;
        public bool HasModernXrLayoutOverride => layout != null;
        public bool HasActiveModernXrLayoutOverride => IsValid && layout != null && layout.Active;
        public long CullCallsSkipped => capture.CullCallsSkipped;
        public long LeftCullCount => capture.LeftCullCount;
        public long RightCullCount => capture.RightCullCount;
        public long CrossContextRefusals => capture.CrossContextRefusals;

        public static UrpCullResultsBridge TryInstall(
            object pipelineAsset,
            Action<string> logWarning = null,
            Type universalRenderPipelineTypeOverride = null,
            Type scriptableRenderContextTypeOverride = null,
            Type cullingResultsTypeOverride = null,
            Type cullingParametersTypeOverride = null,
            Type cameraTypeOverride = null,
            Type modernXrSystemTypeOverride = null,
            Type modernXrPassTypeOverride = null)
        {
            return TryInstallInternal(
                pipelineAsset,
                logWarning,
                null,
                universalRenderPipelineTypeOverride,
                scriptableRenderContextTypeOverride,
                cullingResultsTypeOverride,
                cullingParametersTypeOverride,
                cameraTypeOverride,
                modernXrSystemTypeOverride,
                modernXrPassTypeOverride);
        }

        internal static UrpCullResultsBridge TryInstallInternal(
            object pipelineAsset,
            Action<string> logWarning = null,
            ISrpHookBackend hookBackendOverride = null,
            Type universalRenderPipelineTypeOverride = null,
            Type scriptableRenderContextTypeOverride = null,
            Type cullingResultsTypeOverride = null,
            Type cullingParametersTypeOverride = null,
            Type cameraTypeOverride = null,
            Type modernXrSystemTypeOverride = null,
            Type modernXrPassTypeOverride = null)
        {
            if (pipelineAsset == null) return null;
            if (activeInstance != null)
            {
                if (logWarning != null)
                    logWarning("URP cull bridge already installed; refusing duplicate install.");
                return null;
            }

            try
            {
                var urpAsm = pipelineAsset.GetType().Assembly;
                Type urpType = universalRenderPipelineTypeOverride ??
                               urpAsm.GetType("UnityEngine.Rendering.Universal.UniversalRenderPipeline", false);
                if (urpType == null) return null;

                var coreAsm = typeof(Camera).Assembly;
                Type contextType = scriptableRenderContextTypeOverride ??
                                   coreAsm.GetType("UnityEngine.Rendering.ScriptableRenderContext", false) ??
                                   Type.GetType("UnityEngine.Rendering.ScriptableRenderContext, UnityEngine.CoreModule", false);
                Type resultsType = cullingResultsTypeOverride ??
                                   coreAsm.GetType("UnityEngine.Rendering.CullingResults", false) ??
                                   Type.GetType("UnityEngine.Rendering.CullingResults, UnityEngine.CoreModule", false);
                Type paramsType = cullingParametersTypeOverride ??
                                  coreAsm.GetType("UnityEngine.Rendering.ScriptableCullingParameters", false) ??
                                  Type.GetType("UnityEngine.Rendering.ScriptableCullingParameters, UnityEngine.CoreModule", false);
                Type camType = cameraTypeOverride ?? typeof(Camera);

                if (contextType == null || resultsType == null || paramsType == null || camType == null)
                    return null;

                Type xrSystemType = modernXrSystemTypeOverride ??
                                    UnityPipelineAccess.FindLoadedType("UnityEngine.Experimental.Rendering.XRSystem");
                Type xrPassType = modernXrPassTypeOverride ??
                                  UnityPipelineAccess.FindLoadedType("UnityEngine.Experimental.Rendering.XRPass");

                var bridge = new UrpCullResultsBridge(
                    pipelineAsset,
                    hookBackendOverride,
                    urpType,
                    contextType,
                    resultsType,
                    paramsType,
                    camType,
                    xrSystemType,
                    xrPassType);

                if (!bridge.IsValid)
                {
                    bridge.Dispose();
                    return null;
                }
                return bridge;
            }
            catch (Exception ex)
            {
                if (logWarning != null)
                    logWarning("URP cull bridge failed closed during install: " + ex.Message);
                return null;
            }
        }

        UrpCullResultsBridge(
            object pipelineAsset,
            ISrpHookBackend hookBackendOverride,
            Type urpType,
            Type contextType,
            Type resultsType,
            Type paramsType,
            Type cameraType,
            Type modernXrSystemType,
            Type modernXrPassType)
        {
            if (!contextType.IsValueType || !resultsType.IsValueType || !paramsType.IsValueType)
                return;

            const BindingFlags pubInst = BindingFlags.Public | BindingFlags.Instance;
            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

            var refParamsType = paramsType.MakeByRefType();
            var cullMethod = contextType.GetMethod("Cull", pubInst, null, new[] { refParamsType }, null);
            var tryGetSingle = cameraType.GetMethod("TryGetCullingParameters", pubInst, null, new[] { refParamsType }, null);
            var tryGetStereo = cameraType.GetMethod("TryGetCullingParameters", pubInst, null, new[] { typeof(bool), refParamsType }, null);

            if (cullMethod == null || cullMethod.ReturnType != resultsType ||
                (tryGetSingle == null && tryGetStereo == null))
                return;

            var renderMethod = SrpCullHook.FindRenderMethod(urpType, contextType);
            var renderSingleCameraMethod = FindUrpRenderSingleCameraMethod(urpType, contextType, any);
            if (renderMethod == null || renderSingleCameraMethod == null)
                return;

            var singlePs = renderSingleCameraMethod.GetParameters();
            bool cameraDataByRef = singlePs[1].ParameterType.IsByRef;
            Type cameraDataType = cameraDataByRef ? singlePs[1].ParameterType.GetElementType() : singlePs[1].ParameterType;
            var trackerType = typeof(UrpSingleCameraTracker<>).MakeGenericType(cameraDataType);
            var readCamDelegateType = trackerType.GetNestedType("ReadCameraDelegate").MakeGenericType(cameraDataType);
            var readCamDelegate = CompileCameraDataCameraReader(readCamDelegateType, cameraDataType);
            if (readCamDelegate == null)
                return;
            var innerPrefix = trackerType.GetMethod(cameraDataByRef ? "BeforeByRef" : "BeforeByVal", BindingFlags.Static | BindingFlags.NonPublic);
            var innerFinalizer = trackerType.GetMethod("After", BindingFlags.Static | BindingFlags.NonPublic);
            if (innerPrefix == null || innerFinalizer == null)
                return;

            // Probe SRP Core 14+/17+ XRSystem.SetLayoutOverride + XRPass multi-pass shared culling surface.
            if (modernXrSystemType != null && modernXrPassType != null &&
                modernXrPassType.GetMethod("AssignCullingParams", pubInst | BindingFlags.NonPublic) != null)
                layout = SrpXrLayout.Bind(modernXrSystemType, modernXrPassType, pubInst, allowCustom: false);

            // Bind closed generic interceptor + compiled original Cull delegate (0 B steady-state).
            var interceptorType = typeof(UrpCullCallInterceptor<,,>).MakeGenericType(contextType, paramsType, resultsType);
            var delegateType = interceptorType.GetNestedType("CullDelegate").MakeGenericType(contextType, paramsType, resultsType);
            var originalCullDelegate = CompileStructCullDelegate(delegateType, cullMethod, contextType, paramsType, resultsType);
            if (originalCullDelegate == null)
                return;

            var hooks = new SrpHookSet(hookBackendOverride, "urp.cull");
            hook = new SrpCullHook(pipelineAsset, layout, hooks, interceptorType, cullMethod, originalCullDelegate);
            singleCameraTrackerType = trackerType;
            trackerType.GetField("ReadCamera").SetValue(null, readCamDelegate);
            trackerType.GetField("ActiveContext").SetValue(null, hook.Context);
            activeInstance = this;
            try
            {
                hook.Install(typeof(UrpCullResultsBridge), renderMethod, renderSingleCameraMethod, innerPrefix, innerFinalizer);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public bool TryCaptureLeftEyeCull(ulong cullToken, int cullingMask, ref object capturedHandle)
            => IsValid && hook.Capture(cullToken, ref capturedHandle);

        public bool TryBindRightEyeCull(ulong cullToken, object capturedHandle)
            => IsValid && hook.Bind(cullToken, capturedHandle);

        public void RestoreRightEyeCull() => capture.Restore();

        public void ReleaseCullHandle(ref object capturedHandle) => capture.Release(ref capturedHandle);

        void ISrpSingleContextCullNotifier.SetLeftEyeRecordedCallback(Action callback)
        {
            if (capture != null) capture.OnRecorded = callback;
        }

        void ISrpSingleContextCullNotifier.AuthorizeCameras(Camera left, Camera right, bool disableOcclusion)
        {
            capture?.AuthorizeCameras(left, right, disableOcclusion);
        }

        void ISrpSingleContextCullNotifier.ClearAuthorizedCameras()
        {
            capture?.ClearAuthorizedCameras();
        }

        void ISrpSingleContextCullNotifier.OnCameraBegin(Camera camera)
        {
            // RenderSingleCamera Prefix/Finalizer owns cameraDepth & currentCamera directly from CameraData.camera;
            // only check for foreign camera events here without double-counting cameraDepth.
            capture?.NotifyTwoPhaseCameraBegin(camera);
        }

        void ISrpSingleContextCullNotifier.OnCameraEnd() { }

        public bool TrySetModernXrLayoutOverride(Delegate layoutOverride) =>
            IsValid && layout != null && layout.TrySet(layoutOverride);

        public void ClearModernXrLayoutOverride() => layout?.Clear();

        public void Dispose()
        {
            if (!ReferenceEquals(activeInstance, this)) return;
            activeInstance = null;
            if (singleCameraTrackerType != null)
            {
                try
                {
                    var f = singleCameraTrackerType.GetField("ActiveContext");
                    if (f != null && ReferenceEquals(f.GetValue(null), capture)) f.SetValue(null, null);
                }
                catch { }
            }
            hook.Dispose();
        }

        static void BeforeRender() => activeInstance?.hook.BeginRender();

        static Exception AfterRender(Exception __exception)
        {
            activeInstance?.capture.EndRender();
            return __exception;
        }

        static IEnumerable<CodeInstruction> TranspileCull(IEnumerable<CodeInstruction> instructions)
            => activeInstance?.hook.Rewrite(instructions) ?? instructions;

        static MethodInfo FindUrpRenderSingleCameraMethod(Type urpType, Type contextType, BindingFlags flags)
        {
            // URP 7-12: private static void RenderSingleCamera(ScriptableRenderContext, CameraData, bool)
            // URP 14+:  private static void RenderSingleCamera(ScriptableRenderContext, ref CameraData)
            var methods = urpType.GetMethods(flags);
            MethodInfo candidate = null;
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if ((m.Name != "RenderSingleCamera" && m.Name != "RenderSingleCameraInternal") ||
                    m.ReturnType != typeof(void))
                    continue;
                var ps = m.GetParameters();
                if (ps.Length < 2 || ps[0].ParameterType != contextType) continue;
                Type p1 = ps[1].ParameterType.IsByRef ? ps[1].ParameterType.GetElementType() : ps[1].ParameterType;
                if (p1 != null && p1.Name == "CameraData")
                {
                    if (candidate != null) return null;
                    candidate = m;
                }
            }
            return candidate;
        }

        static Delegate CompileCameraDataCameraReader(Type delegateType, Type cameraDataType)
        {
            try
            {
                const BindingFlags inst = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                var field = cameraDataType.GetField("camera", inst);
                var prop = field == null ? cameraDataType.GetProperty("camera", inst) : null;
                var getter = prop != null ? prop.GetGetMethod(true) : null;
                if ((field == null || field.FieldType != typeof(Camera)) &&
                    (getter == null || getter.ReturnType != typeof(Camera)))
                    return null;

                var dm = new DynamicMethod(
                    "Ugevr_UrpReadCameraDataCamera",
                    typeof(Camera),
                    new[] { cameraDataType.MakeByRefType() },
                    typeof(UrpCullResultsBridge).Module,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                if (!cameraDataType.IsValueType) il.Emit(OpCodes.Ldind_Ref);
                if (field != null) il.Emit(OpCodes.Ldfld, field);
                else il.Emit(cameraDataType.IsValueType ? OpCodes.Call : OpCodes.Callvirt, getter);
                il.Emit(OpCodes.Ret);
                return dm.CreateDelegate(delegateType);
            }
            catch { return null; }
        }

        static Delegate CompileStructCullDelegate(
            Type delegateType,
            MethodInfo cullMethod,
            Type contextType,
            Type paramsType,
            Type resultsType)
        {
            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_UrpOriginalCull",
                    resultsType,
                    new[] { contextType.MakeByRefType(), paramsType.MakeByRefType() },
                    typeof(UrpCullResultsBridge).Module,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Call, cullMethod);
                il.Emit(OpCodes.Ret);
                return dm.CreateDelegate(delegateType);
            }
            catch
            {
                return null;
            }
        }
    }
}
