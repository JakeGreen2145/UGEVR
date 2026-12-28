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
    //   - Optional AdditionalLightsShadowCasterPass.RenderAdditionalShadowmapAtlas -> ShadowUtils.RenderShadowSlice
    //     + SetupAdditionalLightsShadowReceiverConstants
    //
    // On Right-eye suppression, skips ONLY ShadowUtils.RenderShadowSlice caster draws while
    // keeping CoreUtils.SetKeyword + SetupMainLightShadowReceiverConstants active with Eye 0's
    // retained shadowmap texture, cascade slices, and split spheres. Never touches
    // UniversalAdditionalCameraData.renderShadows (which would disable sampling).
    // Fails closed and unpatches cleanly on any signature mismatch, pipeline swap, exception, or Dispose().
    public sealed class UrpShadowPassSuppressor : ISrpShadowPassSuppressor, ISrpLeftEyeShadowCaptureGate, IDisposable
    {
        const string MainLightShadowmapProperty = "_MainLightShadowmapTexture";
        const string AdditionalLightsShadowmapProperty = "_AdditionalLightsShadowmapTexture";

        static UrpShadowPassSuppressor activeInstance;
        static bool mainLightSkipActive;
        static bool additionalLightSkipActive;

        // Transpiler counters used synchronously during Harmony.Patch to fail closed on 0 matches.
        static int transpiledMainSliceCalls;
        static int transpiledMainReceiverCalls;
        static int transpiledAdditionalSliceCalls;
        static int transpiledAdditionalReceiverCalls;

        readonly ISrpHookBackend hookBackend;
        readonly object pipelineAsset;
        readonly ISrpShadowGlobalBridge shadowBridge;
        readonly int mainShadowMapPropId;
        readonly int additionalShadowMapPropId;

        readonly MethodInfo mainRenderMethod;
        readonly bool mainPassPatched;
        readonly Func<object, object> getMainTex;
        readonly Action<object, object> setMainTex;
        readonly Type mainTexFieldType;
        readonly Func<object, Array> getMainSlices;
        readonly Func<object, Vector4[]> getMainSplitDistances;
        readonly Func<object, int> getMainCascadeCount;
        readonly Func<object, int> getMainWidth;
        readonly Func<object, int> getMainHeight;

        readonly MethodInfo additionalRenderMethod;
        readonly Func<object, object> getAdditionalTex;
        readonly Action<object, object> setAdditionalTex;
        readonly Type additionalTexFieldType;
        readonly Func<object, Array> getAdditionalSlices;
        readonly Func<object, Vector4[]> getAdditionalParams;
        readonly Func<object, List<int>> getAdditionalLightIndicesList;
        readonly Func<object, int[]> getAdditionalLightIndicesArray;
        readonly Func<object, int> getAdditionalWidth;
        readonly Func<object, int> getAdditionalHeight;
        readonly bool additionalPassPatched;

        // Preallocated buffers for 0 B steady-state snapshot & restore.
        object capturedMainPass;
        Array capturedMainSlices;
        Array savedRightMainSlices;
        Vector4[] capturedMainSplitDistances;
        Vector4[] savedRightMainSplitDistances;
        int capturedMainCascadeCount;
        int capturedMainWidth;
        int capturedMainHeight;
        bool hasEye0MainSnapshot;
        bool mainSwapActive;
        object savedRightMainTex;

        object capturedAdditionalPass;
        object retainedAdditionalShadowTex;
        Array capturedAdditionalSlices;
        Array savedRightAdditionalSlices;
        Vector4[] capturedAdditionalParams;
        Vector4[] savedRightAdditionalParams;
        int[] capturedAdditionalLightIndices;
        int capturedAdditionalLightCount;
        int capturedAdditionalWidth;
        int capturedAdditionalHeight;
        bool hasEye0AdditionalSnapshot;
        bool additionalSwapActive;
        object savedRightAdditionalTex;

        // Active camera guard (prevents suppressing nested reflection/probe cameras during Eye 1).
        readonly Camera[] cameraStack = new Camera[8];
        int cameraStackDepth;
        readonly Action removeBeginCameraEvent;
        readonly Action removeEndCameraEvent;

        Camera leftEyeCaptureCamera;
        int leftEyeCaptureFrame = -1;
        long leftEyeCapturePairGen;
        bool leftEyeCaptureActive;
        readonly float[] expectedUnionCullingMatrix = new float[16];
        bool hasExpectedUnionCullingMatrix;
        readonly StereoShadowCascade[] expectedPlannedCascades = new StereoShadowCascade[StereoShadowCascadePlanner.MaxCascades];
        int expectedPlannedCascadeCount;
        long capturedPairGen;
        int capturedFrame = -1;

        Camera suppressedCamera;
        int suppressedFrame = -1;
        bool suppressed;
        bool ready;
        bool disposed;

        long mainLightPassesSkipped;
        long mainLightSlicesSkipped;
        long additionalLightPassesSkipped;
        long additionalLightSlicesSkipped;
        long fallbackCount;

        public bool IsReady => !disposed && ready && ReferenceEquals(activeInstance, this);
        public bool IsSuppressed => !disposed && suppressed && suppressedCamera != null;
        public bool HasAdditionalLightsHook => additionalPassPatched;
        public long MainLightPassesSkipped => mainLightPassesSkipped;
        public long MainLightSlicesSkipped => mainLightSlicesSkipped;
        public long AdditionalLightPassesSkipped => additionalLightPassesSkipped;
        public long AdditionalLightSlicesSkipped => additionalLightSlicesSkipped;
        public long FallbackCount => fallbackCount;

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

                Type additionalType = additionalLightsPassTypeOverride ??
                                      asm.GetType("UnityEngine.Rendering.Universal.Internal.AdditionalLightsShadowCasterPass", false);

                var instance = new UrpShadowPassSuppressor(
                    pipelineAsset,
                    shadowGlobalBridge,
                    hookBackendOverride,
                    mainType,
                    additionalType,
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
            Type additionalLightsPassType,
            Type renderPipelineManagerTypeOverride)
        {
            this.pipelineAsset = pipelineAsset;
            shadowBridge = shadowGlobalBridge;
            mainShadowMapPropId = shadowGlobalBridge.PropertyToId(MainLightShadowmapProperty);
            additionalShadowMapPropId = shadowGlobalBridge.PropertyToId(AdditionalLightsShadowmapProperty);
            if (mainShadowMapPropId < 0) return;

            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            mainRenderMethod = FindSingleMethodByName(mainLightPassType, "RenderMainLightCascadeShadowmap", instAny);
            var mainReceiverMethod = FindSingleMethodByName(mainLightPassType, "SetupMainLightShadowReceiverConstants", instAny);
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
            getMainTex = CompileFieldGetter<object>(mainLightPassType, mainTexField);
            setMainTex = CompileFieldSetter(mainLightPassType, mainTexField);
            getMainSlices = CompileFieldGetter<Array>(mainLightPassType, mainSlicesField);
            getMainSplitDistances = CompileFieldGetter<Vector4[]>(mainLightPassType, mainSplitField);
            getMainCascadeCount = CompileFieldGetter<int>(mainLightPassType, mainCascadeCountField);
            getMainWidth = CompileFieldGetter<int>(mainLightPassType, mainWidthField);
            getMainHeight = CompileFieldGetter<int>(mainLightPassType, mainHeightField);

            if (getMainTex == null || setMainTex == null || getMainSlices == null ||
                getMainSplitDistances == null || getMainCascadeCount == null ||
                getMainWidth == null || getMainHeight == null)
                return;

            hookBackend = hookBackendOverride ?? new HarmonySrpHookBackend("dev.ugevr.srp.urp.shadow." + Guid.NewGuid().ToString("N"));
            activeInstance = this;

            try
            {
                transpiledMainSliceCalls = 0;
                transpiledMainReceiverCalls = 0;

                var mainPrefix = typeof(UrpShadowPassSuppressor).GetMethod("BeforeRenderMainLight", BindingFlags.Static | BindingFlags.NonPublic);
                var mainTranspiler = typeof(UrpShadowPassSuppressor).GetMethod("TranspileRenderMainLight", BindingFlags.Static | BindingFlags.NonPublic);
                var mainFinalizer = typeof(UrpShadowPassSuppressor).GetMethod("AfterRenderMainLight", BindingFlags.Static | BindingFlags.NonPublic);

                hookBackend.Patch(mainRenderMethod, mainPrefix, null, mainTranspiler, mainFinalizer);
                mainPassPatched = true;

                if (transpiledMainSliceCalls <= 0 || transpiledMainReceiverCalls <= 0)
                {
                    UnpatchAllSafe();
                    activeInstance = null;
                    return;
                }

                // Optionally bind AdditionalLightsShadowCasterPass if present and compatible.
                if (additionalLightsPassType != null)
                {
                    var addRender = FindSingleMethodByName(additionalLightsPassType, "RenderAdditionalShadowmapAtlas", instAny);
                    var addReceiver = FindSingleMethodByName(additionalLightsPassType, "SetupAdditionalLightsShadowReceiverConstants", instAny);
                    var addTexField = additionalLightsPassType.GetField("m_AdditionalLightsShadowmapTexture", instAny);
                    var addSlicesField = additionalLightsPassType.GetField("m_AdditionalLightsShadowSlices", instAny);
                    var addParamsField = additionalLightsPassType.GetField("m_AdditionalLightsShadowParams", instAny);
                    var addIndicesField = additionalLightsPassType.GetField("m_AdditionalShadowCastingLightIndices", instAny);
                    var addWidthField = additionalLightsPassType.GetField("m_ShadowmapWidth", instAny);
                    var addHeightField = additionalLightsPassType.GetField("m_ShadowmapHeight", instAny);

                    if (addRender != null && addReceiver != null && addRender.ReturnType == typeof(void) &&
                        addTexField != null && !addTexField.FieldType.IsValueType &&
                        addSlicesField != null && addSlicesField.FieldType.IsArray &&
                        addParamsField != null && addParamsField.FieldType == typeof(Vector4[]) &&
                        addIndicesField != null &&
                        (addIndicesField.FieldType == typeof(List<int>) || addIndicesField.FieldType == typeof(int[])) &&
                        addWidthField != null && addWidthField.FieldType == typeof(int) &&
                        addHeightField != null && addHeightField.FieldType == typeof(int))
                    {
                        var gTex = CompileFieldGetter<object>(additionalLightsPassType, addTexField);
                        var sTex = CompileFieldSetter(additionalLightsPassType, addTexField);
                        var gSlices = CompileFieldGetter<Array>(additionalLightsPassType, addSlicesField);
                        var gParams = CompileFieldGetter<Vector4[]>(additionalLightsPassType, addParamsField);
                        var gIndicesList = addIndicesField.FieldType == typeof(List<int>)
                            ? CompileFieldGetter<List<int>>(additionalLightsPassType, addIndicesField)
                            : null;
                        var gIndicesArray = addIndicesField.FieldType == typeof(int[])
                            ? CompileFieldGetter<int[]>(additionalLightsPassType, addIndicesField)
                            : null;
                        var gW = CompileFieldGetter<int>(additionalLightsPassType, addWidthField);
                        var gH = CompileFieldGetter<int>(additionalLightsPassType, addHeightField);

                        if (gTex != null && sTex != null && gSlices != null && gParams != null &&
                            (gIndicesList != null || gIndicesArray != null) && gW != null && gH != null)
                        {
                            additionalRenderMethod = addRender;
                            additionalTexFieldType = addTexField.FieldType;
                            getAdditionalTex = gTex;
                            setAdditionalTex = sTex;
                            getAdditionalSlices = gSlices;
                            getAdditionalParams = gParams;
                            getAdditionalLightIndicesList = gIndicesList;
                            getAdditionalLightIndicesArray = gIndicesArray;
                            getAdditionalWidth = gW;
                            getAdditionalHeight = gH;

                            transpiledAdditionalSliceCalls = 0;
                            transpiledAdditionalReceiverCalls = 0;
                            var addPrefix = typeof(UrpShadowPassSuppressor).GetMethod("BeforeRenderAdditionalLights", BindingFlags.Static | BindingFlags.NonPublic);
                            var addTranspiler = typeof(UrpShadowPassSuppressor).GetMethod("TranspileRenderAdditionalLights", BindingFlags.Static | BindingFlags.NonPublic);
                            var addFinalizer = typeof(UrpShadowPassSuppressor).GetMethod("AfterRenderAdditionalLights", BindingFlags.Static | BindingFlags.NonPublic);

                            bool addPatchedNow = false;
                            try
                            {
                                hookBackend.Patch(additionalRenderMethod, addPrefix, null, addTranspiler, addFinalizer);
                                addPatchedNow = true;

                                if (transpiledAdditionalSliceCalls > 0 && transpiledAdditionalReceiverCalls > 0)
                                {
                                    additionalPassPatched = true;
                                }
                                else
                                {
                                    hookBackend.Unpatch(additionalRenderMethod);
                                    additionalRenderMethod = null;
                                }
                            }
                            catch
                            {
                                if (addPatchedNow)
                                    try { hookBackend.Unpatch(additionalRenderMethod); } catch { }
                                additionalRenderMethod = null;
                                additionalPassPatched = false;
                            }
                        }
                    }
                }

                // Subscribe to RenderPipelineManager camera begin/end for positive camera identity.
                // Fail closed in production when camera event subscription is unavailable (unit tests
                // with hookBackendOverride drive NotifyCameraRenderBegin/End explicitly and still require
                // cameraStackDepth > 0 on every capture/suppression check).
                TryBindCameraEvents(renderPipelineManagerTypeOverride, out removeBeginCameraEvent, out removeEndCameraEvent);
                if (hookBackendOverride == null && (removeBeginCameraEvent == null || removeEndCameraEvent == null))
                {
                    try { if (removeBeginCameraEvent != null) removeBeginCameraEvent(); } catch { }
                    try { if (removeEndCameraEvent != null) removeEndCameraEvent(); } catch { }
                    removeBeginCameraEvent = null;
                    removeEndCameraEvent = null;
                    UnpatchAllSafe();
                    activeInstance = null;
                    return;
                }
                ready = true;
            }
            catch
            {
                UnpatchAllSafe();
                activeInstance = null;
                ready = false;
            }
        }

        public void BeginLeftEyeShadowCapture(
            Camera leftEyeCamera,
            int frameCount,
            long pairGeneration,
            float[] expectedCullingMatrix,
            StereoShadowCascade[] plannedCascades,
            int plannedCascadeCount)
        {
            InvalidateShadowCapture();
            if (!IsReady || leftEyeCamera == null || pairGeneration <= 0 ||
                expectedCullingMatrix == null || expectedCullingMatrix.Length < 16 ||
                plannedCascades == null || plannedCascadeCount <= 0 ||
                plannedCascadeCount > expectedPlannedCascades.Length ||
                plannedCascades.Length < plannedCascadeCount)
                return;
            Array.Copy(expectedCullingMatrix, 0, expectedUnionCullingMatrix, 0, 16);
            hasExpectedUnionCullingMatrix = true;
            for (int c = 0; c < plannedCascadeCount; ++c)
                expectedPlannedCascades[c] = plannedCascades[c];
            expectedPlannedCascadeCount = plannedCascadeCount;
            leftEyeCaptureCamera = leftEyeCamera;
            int unityFrame = SafeFrameCount();
            leftEyeCaptureFrame = unityFrame >= 0 ? unityFrame : frameCount;
            leftEyeCapturePairGen = pairGeneration;
            leftEyeCaptureActive = true;
        }

        public bool EndLeftEyeShadowCapture(long pairGeneration)
        {
            leftEyeCaptureActive = false;
            leftEyeCaptureCamera = null;
            leftEyeCaptureFrame = -1;
            leftEyeCapturePairGen = 0;
            hasExpectedUnionCullingMatrix = false;
            expectedPlannedCascadeCount = 0;
            return IsReady && hasEye0MainSnapshot && pairGeneration > 0 && capturedPairGen == pairGeneration;
        }

        public void InvalidateShadowCapture()
        {
            leftEyeCaptureActive = false;
            leftEyeCaptureCamera = null;
            leftEyeCaptureFrame = -1;
            leftEyeCapturePairGen = 0;
            hasExpectedUnionCullingMatrix = false;
            expectedPlannedCascadeCount = 0;
            capturedPairGen = 0;
            capturedFrame = -1;
            hasEye0MainSnapshot = false;
            hasEye0AdditionalSnapshot = false;
            capturedMainPass = null;
            capturedAdditionalPass = null;
        }

        void InvalidateSuppressionOnForeignShadowPass()
        {
            suppressed = false;
            suppressedCamera = null;
            suppressedFrame = -1;
            mainLightSkipActive = false;
            additionalLightSkipActive = false;
            hasEye0MainSnapshot = false;
            hasEye0AdditionalSnapshot = false;
            capturedMainPass = null;
            capturedAdditionalPass = null;
            capturedPairGen = 0;
            capturedFrame = -1;
            ++fallbackCount;
        }

        public bool SuppressRightEyeShadows(Camera rightEyeCamera)
        {
            if (!IsReady || rightEyeCamera == null) return false;
            if (!IsPipelineAssetStillCurrent())
            {
                RestoreRightEyeShadows();
                return false;
            }
            int frame = SafeFrameCount();
            if (!hasEye0MainSnapshot || capturedPairGen <= 0 ||
                (frame >= 0 && capturedFrame >= 0 && capturedFrame != frame))
            {
                RestoreRightEyeShadows();
                return false;
            }
            suppressedCamera = rightEyeCamera;
            suppressedFrame = frame;
            suppressed = true;
            mainLightSkipActive = false;
            additionalLightSkipActive = false;
            return true;
        }

        public void RestoreRightEyeShadows()
        {
            suppressed = false;
            suppressedCamera = null;
            suppressedFrame = -1;
            mainLightSkipActive = false;
            additionalLightSkipActive = false;
            InvalidateShadowCapture();
        }

        // Exposed for deterministic unit testing and optional external camera tracking.
        internal void NotifyCameraRenderBegin(Camera camera)
        {
            if (cameraStackDepth < cameraStack.Length)
                cameraStack[cameraStackDepth] = camera;
            ++cameraStackDepth;
        }

        internal void NotifyCameraRenderEnd(Camera camera)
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
            try { if (removeBeginCameraEvent != null) removeBeginCameraEvent(); } catch { }
            try { if (removeEndCameraEvent != null) removeEndCameraEvent(); } catch { }
            UnpatchAllSafe();
            try
            {
                if (retainedAdditionalShadowTex != null && shadowBridge != null)
                    shadowBridge.ReleaseShadowTexture(ref retainedAdditionalShadowTex);
            }
            catch
            {
                retainedAdditionalShadowTex = null;
            }
            capturedMainPass = null;
            capturedAdditionalPass = null;
            hasEye0MainSnapshot = false;
            hasEye0AdditionalSnapshot = false;
            if (ReferenceEquals(activeInstance, this))
                activeInstance = null;
        }

        bool IsPipelineAssetStillCurrent()
        {
            if (UnityPipelineAccess.GetPipeline == null) return true;
            try { return ReferenceEquals(pipelineAsset, UnityPipelineAccess.GetPipeline()); }
            catch { return false; }
        }

        bool IsAuthorizedLeftEyeCaptureActive()
        {
            if (!leftEyeCaptureActive || leftEyeCaptureCamera == null || leftEyeCapturePairGen <= 0)
                return false;
            if (!IsPipelineAssetStillCurrent())
                return false;
            int frame = SafeFrameCount();
            if (leftEyeCaptureFrame >= 0 && frame >= 0 && frame != leftEyeCaptureFrame)
                return false;
            // Require positive camera identification on the active render stack (never fail open).
            if (cameraStackDepth <= 0 || cameraStackDepth > cameraStack.Length)
                return false;
            return ReferenceEquals(cameraStack[cameraStackDepth - 1], leftEyeCaptureCamera);
        }

        bool IsTargetRightEyeActive()
        {
            if (!suppressed || suppressedCamera == null) return false;
            if (!IsPipelineAssetStillCurrent()) return false;
            int frame = SafeFrameCount();
            if (suppressedFrame >= 0 && frame >= 0 && frame != suppressedFrame)
                return false;
            // Require positive camera identification on the active render stack (never fail open).
            if (cameraStackDepth <= 0 || cameraStackDepth > cameraStack.Length)
                return false;
            return ReferenceEquals(cameraStack[cameraStackDepth - 1], suppressedCamera);
        }

        static int SafeFrameCount()
        {
            try { return Time.frameCount; }
            catch { return -1; }
        }

        static bool ShouldSkipMainLightShadowSlice()
        {
            if (!mainLightSkipActive) return false;
            var inst = activeInstance;
            if (inst != null) ++inst.mainLightSlicesSkipped;
            return true;
        }

        static bool ShouldSkipAdditionalLightShadowSlice()
        {
            if (!additionalLightSkipActive) return false;
            var inst = activeInstance;
            if (inst != null) ++inst.additionalLightSlicesSkipped;
            return true;
        }

        static void BeforeRenderMainLight(object __instance)
        {
            mainLightSkipActive = false;
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || __instance == null) return;
            inst.mainSwapActive = false;

            if (!inst.IsTargetRightEyeActive())
            {
                // A nested reflection probe or foreign camera rendering shadows during the
                // Right-eye suppression window can overwrite global shadow textures/uniforms.
                // Disarm suppression immediately so the Right eye renders its own shadows safely.
                if (inst.suppressed)
                    inst.InvalidateSuppressionOnForeignShadowPass();
                return;
            }

            if (!inst.hasEye0MainSnapshot || !ReferenceEquals(__instance, inst.capturedMainPass))
            {
                ++inst.fallbackCount;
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
                    ++inst.fallbackCount;
                    return;
                }

                object retainedTex = inst.shadowBridge.GetGlobalTexture(inst.mainShadowMapPropId);
                if (retainedTex == null || !inst.mainTexFieldType.IsInstanceOfType(retainedTex))
                {
                    ++inst.fallbackCount;
                    return;
                }

                Array curSlices = inst.getMainSlices(__instance);
                Vector4[] curSplits = inst.getMainSplitDistances(__instance);
                if (curSlices == null || curSplits == null ||
                    inst.capturedMainSlices == null || inst.capturedMainSplitDistances == null ||
                    curSlices.Length < curCascades || inst.capturedMainSlices.Length < curCascades ||
                    curSplits.Length < curCascades || inst.capturedMainSplitDistances.Length < curCascades)
                {
                    ++inst.fallbackCount;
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
                ++inst.fallbackCount;
            }
        }

        static Exception AfterRenderMainLight(object __instance, Exception __exception)
        {
            mainLightSkipActive = false;
            var inst = activeInstance;
            if (inst == null || __instance == null) return __exception;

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
            // Any intervening desktop, probe, or foreign camera shadow pass invalidates prior captures.
            if (!inst.IsReady)
                return __exception;
            if (inst.suppressed)
            {
                if (!inst.IsTargetRightEyeActive())
                    inst.InvalidateSuppressionOnForeignShadowPass();
                return __exception;
            }
            if (__exception != null || !inst.IsAuthorizedLeftEyeCaptureActive() ||
                !inst.hasExpectedUnionCullingMatrix || inst.expectedPlannedCascadeCount <= 0)
            {
                inst.hasEye0MainSnapshot = false;
                inst.hasEye0AdditionalSnapshot = false;
                inst.capturedMainPass = null;
                inst.capturedAdditionalPass = null;
                inst.capturedPairGen = 0;
                inst.capturedFrame = -1;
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
                    StereoShadowCoverageVerifier.VerifyUnionCullingMatrix(
                        inst.leftEyeCaptureCamera, inst.expectedUnionCullingMatrix) &&
                    StereoShadowCoverageVerifier.VerifyCascadeSpheresEnclosePlanned(
                        splits, cascades, false, inst.expectedPlannedCascades, inst.expectedPlannedCascadeCount);
                if (coverageVerified)
                {
                    if (inst.capturedMainSlices == null || inst.capturedMainSlices.Length < slices.Length)
                        inst.capturedMainSlices = Array.CreateInstance(slices.GetType().GetElementType(), slices.Length);
                    if (inst.capturedMainSplitDistances == null || inst.capturedMainSplitDistances.Length < splits.Length)
                        inst.capturedMainSplitDistances = new Vector4[splits.Length];

                    Array.Copy(slices, 0, inst.capturedMainSlices, 0, slices.Length);
                    Array.Copy(splits, 0, inst.capturedMainSplitDistances, 0, splits.Length);
                    inst.capturedMainPass = __instance;
                    inst.capturedMainCascadeCount = cascades;
                    inst.capturedMainWidth = w;
                    inst.capturedMainHeight = h;
                    inst.capturedPairGen = inst.leftEyeCapturePairGen;
                    inst.capturedFrame = SafeFrameCount();
                    inst.hasEye0MainSnapshot = true;
                }
                else
                {
                    inst.hasEye0MainSnapshot = false;
                    inst.capturedPairGen = 0;
                    inst.capturedFrame = -1;
                    ++inst.fallbackCount;
                }
            }
            catch
            {
                inst.hasEye0MainSnapshot = false;
                inst.capturedPairGen = 0;
                inst.capturedFrame = -1;
            }

            return __exception;
        }

        static void BeforeRenderAdditionalLights(object __instance)
        {
            additionalLightSkipActive = false;
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || !inst.additionalPassPatched || __instance == null) return;
            inst.additionalSwapActive = false;

            if (!inst.IsTargetRightEyeActive())
            {
                if (inst.suppressed)
                    inst.InvalidateSuppressionOnForeignShadowPass();
                return;
            }

            if (!inst.hasEye0AdditionalSnapshot || !ReferenceEquals(__instance, inst.capturedAdditionalPass) ||
                inst.retainedAdditionalShadowTex == null ||
                !inst.additionalTexFieldType.IsInstanceOfType(inst.retainedAdditionalShadowTex))
                return;

            try
            {
                int curCount;
                List<int> listIndices = null;
                int[] arrIndices = null;
                if (inst.getAdditionalLightIndicesList != null)
                {
                    listIndices = inst.getAdditionalLightIndicesList(__instance);
                    curCount = listIndices != null ? listIndices.Count : 0;
                }
                else
                {
                    arrIndices = inst.getAdditionalLightIndicesArray(__instance);
                    curCount = arrIndices != null ? arrIndices.Length : 0;
                }
                int curW = inst.getAdditionalWidth(__instance);
                int curH = inst.getAdditionalHeight(__instance);
                if (curCount <= 0 || curCount != inst.capturedAdditionalLightCount ||
                    curW != inst.capturedAdditionalWidth || curH != inst.capturedAdditionalHeight ||
                    inst.capturedAdditionalLightIndices == null || inst.capturedAdditionalLightIndices.Length < curCount)
                {
                    ++inst.fallbackCount;
                    return;
                }

                // Verify exact ordered light identity across Eye 0 -> Eye 1 (no reordered or swapped lights).
                for (int i = 0; i < curCount; ++i)
                {
                    int curLight = listIndices != null ? listIndices[i] : arrIndices[i];
                    if (curLight != inst.capturedAdditionalLightIndices[i])
                    {
                        ++inst.fallbackCount;
                        return;
                    }
                }

                Array curSlices = inst.getAdditionalSlices(__instance);
                Vector4[] curParams = inst.getAdditionalParams(__instance);
                if (curSlices == null || curParams == null ||
                    inst.capturedAdditionalSlices == null || inst.capturedAdditionalParams == null ||
                    curSlices.Length != inst.capturedAdditionalSlices.Length ||
                    curParams.Length != inst.capturedAdditionalParams.Length)
                {
                    ++inst.fallbackCount;
                    return;
                }

                if (inst.savedRightAdditionalSlices == null || inst.savedRightAdditionalSlices.Length < curSlices.Length)
                    inst.savedRightAdditionalSlices = Array.CreateInstance(curSlices.GetType().GetElementType(), curSlices.Length);
                if (inst.savedRightAdditionalParams == null || inst.savedRightAdditionalParams.Length < curParams.Length)
                    inst.savedRightAdditionalParams = new Vector4[curParams.Length];

                inst.savedRightAdditionalTex = inst.getAdditionalTex(__instance);
                Array.Copy(curSlices, 0, inst.savedRightAdditionalSlices, 0, curSlices.Length);
                Array.Copy(curParams, 0, inst.savedRightAdditionalParams, 0, curParams.Length);

                inst.setAdditionalTex(__instance, inst.retainedAdditionalShadowTex);
                Array.Copy(inst.capturedAdditionalSlices, 0, curSlices, 0, curSlices.Length);
                Array.Copy(inst.capturedAdditionalParams, 0, curParams, 0, curParams.Length);

                inst.additionalSwapActive = true;
                additionalLightSkipActive = true;
                ++inst.additionalLightPassesSkipped;
            }
            catch
            {
                additionalLightSkipActive = false;
                inst.additionalSwapActive = false;
            }
        }

        static Exception AfterRenderAdditionalLights(object __instance, Exception __exception)
        {
            additionalLightSkipActive = false;
            var inst = activeInstance;
            if (inst == null || !inst.additionalPassPatched || __instance == null) return __exception;

            if (inst.additionalSwapActive)
            {
                inst.additionalSwapActive = false;
                try
                {
                    inst.setAdditionalTex(__instance, inst.savedRightAdditionalTex);
                    Array curSlices = inst.getAdditionalSlices(__instance);
                    if (curSlices != null && inst.savedRightAdditionalSlices != null && inst.savedRightAdditionalSlices.Length >= curSlices.Length)
                        Array.Copy(inst.savedRightAdditionalSlices, 0, curSlices, 0, curSlices.Length);
                    Vector4[] curParams = inst.getAdditionalParams(__instance);
                    if (curParams != null && inst.savedRightAdditionalParams != null && inst.savedRightAdditionalParams.Length >= curParams.Length)
                        Array.Copy(inst.savedRightAdditionalParams, 0, curParams, 0, curParams.Length);
                }
                catch { }
                finally
                {
                    inst.savedRightAdditionalTex = null;
                }
                return __exception;
            }

            if (!inst.IsReady)
                return __exception;
            if (inst.suppressed)
            {
                if (!inst.IsTargetRightEyeActive())
                    inst.InvalidateSuppressionOnForeignShadowPass();
                return __exception;
            }
            if (__exception != null || !inst.IsAuthorizedLeftEyeCaptureActive() ||
                !inst.hasExpectedUnionCullingMatrix ||
                !StereoShadowCoverageVerifier.VerifyUnionCullingMatrix(
                    inst.leftEyeCaptureCamera, inst.expectedUnionCullingMatrix))
            {
                inst.hasEye0AdditionalSnapshot = false;
                inst.capturedAdditionalPass = null;
                return __exception;
            }

            try
            {
                int count;
                List<int> listIndices = null;
                int[] arrIndices = null;
                if (inst.getAdditionalLightIndicesList != null)
                {
                    listIndices = inst.getAdditionalLightIndicesList(__instance);
                    count = listIndices != null ? listIndices.Count : 0;
                }
                else
                {
                    arrIndices = inst.getAdditionalLightIndicesArray(__instance);
                    count = arrIndices != null ? arrIndices.Length : 0;
                }
                int w = inst.getAdditionalWidth(__instance);
                int h = inst.getAdditionalHeight(__instance);
                object srcTex = inst.getAdditionalTex(__instance);
                if (srcTex == null && inst.additionalShadowMapPropId >= 0)
                    srcTex = inst.shadowBridge.GetGlobalTexture(inst.additionalShadowMapPropId);
                Array slices = inst.getAdditionalSlices(__instance);
                Vector4[] shadowParams = inst.getAdditionalParams(__instance);

                if (count > 0 && w > 0 && h > 0 && srcTex != null && slices != null && shadowParams != null &&
                    inst.shadowBridge.CopyShadowTexture(srcTex, ref inst.retainedAdditionalShadowTex) &&
                    inst.retainedAdditionalShadowTex != null)
                {
                    if (inst.capturedAdditionalLightIndices == null || inst.capturedAdditionalLightIndices.Length < count)
                        inst.capturedAdditionalLightIndices = new int[count];
                    for (int i = 0; i < count; ++i)
                        inst.capturedAdditionalLightIndices[i] = listIndices != null ? listIndices[i] : arrIndices[i];
                    if (inst.capturedAdditionalSlices == null || inst.capturedAdditionalSlices.Length < slices.Length)
                        inst.capturedAdditionalSlices = Array.CreateInstance(slices.GetType().GetElementType(), slices.Length);
                    if (inst.capturedAdditionalParams == null || inst.capturedAdditionalParams.Length < shadowParams.Length)
                        inst.capturedAdditionalParams = new Vector4[shadowParams.Length];

                    Array.Copy(slices, 0, inst.capturedAdditionalSlices, 0, slices.Length);
                    Array.Copy(shadowParams, 0, inst.capturedAdditionalParams, 0, shadowParams.Length);
                    inst.capturedAdditionalPass = __instance;
                    inst.capturedAdditionalLightCount = count;
                    inst.capturedAdditionalWidth = w;
                    inst.capturedAdditionalHeight = h;
                    inst.hasEye0AdditionalSnapshot = true;
                }
                else
                {
                    inst.hasEye0AdditionalSnapshot = false;
                }
            }
            catch
            {
                inst.hasEye0AdditionalSnapshot = false;
            }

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

        static IEnumerable<CodeInstruction> TranspileRenderAdditionalLights(IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            var skipCheck = typeof(UrpShadowPassSuppressor).GetMethod(
                "ShouldSkipAdditionalLightShadowSlice", BindingFlags.Static | BindingFlags.NonPublic);
            return TranspileShadowSliceCalls(
                instructions,
                il,
                skipCheck,
                "SetupAdditionalLightsShadowReceiverConstants",
                ref transpiledAdditionalSliceCalls,
                ref transpiledAdditionalReceiverCalls);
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

        void TryBindCameraEvents(Type managerOverride, out Action removeBegin, out Action removeEnd)
        {
            removeBegin = null;
            removeEnd = null;
            try
            {
                Type manager = managerOverride ??
                               typeof(Camera).Assembly.GetType("UnityEngine.Rendering.RenderPipelineManager", false);
                if (manager == null) return;
                EventInfo beginEv = manager.GetEvent("beginCameraRendering");
                EventInfo endEv = manager.GetEvent("endCameraRendering");
                if (beginEv == null || endEv == null) return;

                Delegate onBegin = BindCameraEventDelegate(beginEv, "OnBeginCameraRendering");
                Delegate onEnd = BindCameraEventDelegate(endEv, "OnEndCameraRendering");
                if (onBegin == null || onEnd == null) return;

                Action addBegin, addEnd;
                SrpReflection.BindStaticEvent(beginEv, onBegin, out addBegin, out removeBegin);
                SrpReflection.BindStaticEvent(endEv, onEnd, out addEnd, out removeEnd);
                addBegin();
                addEnd();
            }
            catch
            {
                if (removeBegin != null) { try { removeBegin(); } catch { } }
                if (removeEnd != null) { try { removeEnd(); } catch { } }
                removeBegin = null;
                removeEnd = null;
            }
        }

        Delegate BindCameraEventDelegate(EventInfo ev, string handlerName)
        {
            var invoke = ev.EventHandlerType.GetMethod("Invoke");
            if (invoke == null) return null;
            var args = invoke.GetParameters();
            if (args.Length != 2 || args[1].ParameterType != typeof(Camera))
                return null;
            var method = typeof(UrpShadowPassSuppressor).GetMethod(handlerName, BindingFlags.Instance | BindingFlags.NonPublic);
            return Delegate.CreateDelegate(ev.EventHandlerType, this, method.MakeGenericMethod(args[0].ParameterType));
        }

        void OnBeginCameraRendering<TContext>(TContext context, Camera camera)
        {
            NotifyCameraRenderBegin(camera);
        }

        void OnEndCameraRendering<TContext>(TContext context, Camera camera)
        {
            NotifyCameraRenderEnd(camera);
        }

        void UnpatchAllSafe()
        {
            if (hookBackend == null) return;
            try
            {
                if (mainPassPatched && mainRenderMethod != null)
                    hookBackend.Unpatch(mainRenderMethod);
            }
            catch { }
            try
            {
                if (additionalPassPatched && additionalRenderMethod != null)
                    hookBackend.Unpatch(additionalRenderMethod);
            }
            catch { }
        }

        internal static MethodInfo FindSingleMethodByName(Type type, string name, BindingFlags flags)
        {
            MethodInfo found = null;
            var methods = type.GetMethods(flags);
            for (int i = 0; i < methods.Length; ++i)
            {
                if (methods[i].Name != name) continue;
                if (found != null) return null;
                found = methods[i];
            }
            return found;
        }

        internal static Func<object, TResult> CompileFieldGetter<TResult>(Type ownerType, FieldInfo field)
        {
            if (ownerType == null || field == null || field.IsStatic) return null;
            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_Get_" + ownerType.Name + "_" + field.Name,
                    typeof(TResult),
                    new[] { typeof(object) },
                    typeof(UrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, ownerType);
                il.Emit(OpCodes.Ldfld, field);
                if (!typeof(TResult).IsAssignableFrom(field.FieldType))
                {
                    if (field.FieldType.IsValueType && !typeof(TResult).IsValueType)
                        il.Emit(OpCodes.Box, field.FieldType);
                    else
                        il.Emit(OpCodes.Castclass, typeof(TResult));
                }
                il.Emit(OpCodes.Ret);
                return (Func<object, TResult>)dm.CreateDelegate(typeof(Func<object, TResult>));
            }
            catch
            {
                return null;
            }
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
        public static CullDelegate OriginalCull;
        public static UrpCullResultsBridge ActiveBridge;
#pragma warning restore 0649

        static TResults capturedResults;
        static long capturedContextGeneration;
        static bool hasCaptured;

        public static bool HasLiveCapture(long currentContextGeneration)
        {
            return hasCaptured && currentContextGeneration > 0L && capturedContextGeneration == currentContextGeneration;
        }

        public static void ClearCapture()
        {
            hasCaptured = false;
            capturedContextGeneration = 0L;
            capturedResults = default(TResults);
        }

        public static TResults Intercept(ref TContext context, ref TParams parameters)
        {
            var bridge = ActiveBridge;
            if (bridge != null && bridge.CanConsumeRightEyeCull(capturedContextGeneration, hasCaptured))
            {
                bridge.RecordCullSkipped();
                return capturedResults;
            }

            TResults results = OriginalCull(ref context, ref parameters);

            if (bridge != null && bridge.TryRecordLeftEyeCullCapture(out long gen))
            {
                capturedResults = results;
                capturedContextGeneration = gen;
                hasCaptured = true;
            }

            return results;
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
    public sealed class UrpCullResultsBridge : ISrpCullResultsBridge, IDisposable
    {
        sealed class CullHandleSlot
        {
            public ulong Token;
            public int CullingMask;
            public long ContextGeneration;
        }

        static UrpCullResultsBridge activeInstance;
        static MethodInfo transpilerTargetCullMethod;
        static MethodInfo transpilerReplacementMethod;
        static int transpilerMatchedCalls;

        readonly ISrpHookBackend hookBackend;
        readonly object pipelineAsset;
        readonly MethodInfo renderMethod;
        readonly MethodInfo renderSingleCameraMethod;
        readonly bool renderMethodPatched;
        readonly bool renderSingleCameraPatched;
        readonly Func<long, bool> hasLiveCaptureDelegate;
        readonly Action clearCaptureDelegate;
        readonly Action clearInterceptorBindingDelegate;

        // Optional SRP Core 14+/17+ XRSystem.SetLayoutOverride reflection surface.
        readonly MethodInfo modernXrSetLayoutOverrideMethod;
        readonly bool hasModernXrLayoutOverride;
        Delegate activeModernXrLayoutOverride;

        int renderContextDepth;
        long activeContextGeneration;
        ulong boundToken;
        long boundContextGeneration;
        bool rightEyeBound;
        bool valid;
        bool disposed;

        long cullCallsSkipped;
        long crossContextRefusals;

        public bool IsValid => !disposed && valid && ReferenceEquals(activeInstance, this);
        public bool IsInRenderContext => !disposed && renderContextDepth > 0;
        public bool IsRightEyeBound => !disposed && rightEyeBound;
        public bool HasModernXrLayoutOverride => hasModernXrLayoutOverride;
        public bool HasActiveModernXrLayoutOverride => !disposed && activeModernXrLayoutOverride != null;
        public long CullCallsSkipped => cullCallsSkipped;
        public long CrossContextRefusals => crossContextRefusals;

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
                                    FindTypeAcrossLoadedAssemblies("UnityEngine.Experimental.Rendering.XRSystem");
                Type xrPassType = modernXrPassTypeOverride ??
                                  FindTypeAcrossLoadedAssemblies("UnityEngine.Experimental.Rendering.XRPass");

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
            this.pipelineAsset = pipelineAsset;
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

            renderMethod = FindUrpRenderMethod(urpType, contextType);
            renderSingleCameraMethod = FindUrpRenderSingleCameraMethod(urpType, contextType, any);
            if (renderMethod == null || renderSingleCameraMethod == null)
                return;

            // Probe SRP Core 14+/17+ XRSystem.SetLayoutOverride + XRPass multi-pass shared culling surface.
            if (modernXrSystemType != null && modernXrPassType != null)
            {
                var setOverride = modernXrSystemType.GetMethod(
                    "SetLayoutOverride",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                var passMultipass = modernXrPassType.GetProperty("multipassId", pubInst);
                var passCulling = modernXrPassType.GetProperty("cullingPassId", pubInst);
                var assignCulling = modernXrPassType.GetMethod(
                    "AssignCullingParams",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (setOverride != null && setOverride.GetParameters().Length == 1 &&
                    passMultipass != null && passMultipass.PropertyType == typeof(int) &&
                    passCulling != null && passCulling.PropertyType == typeof(int) &&
                    assignCulling != null)
                {
                    modernXrSetLayoutOverrideMethod = setOverride;
                    hasModernXrLayoutOverride = true;
                }
            }

            // Bind closed generic interceptor + compiled original Cull delegate (0 B steady-state).
            var interceptorType = typeof(UrpCullCallInterceptor<,,>).MakeGenericType(contextType, paramsType, resultsType);
            var delegateType = interceptorType.GetNestedType("CullDelegate").MakeGenericType(contextType, paramsType, resultsType);
            var originalCullDelegate = CompileStructCullDelegate(delegateType, cullMethod, contextType, paramsType, resultsType);
            if (originalCullDelegate == null)
                return;

            var originalField = interceptorType.GetField("OriginalCull", BindingFlags.Static | BindingFlags.Public);
            var activeField = interceptorType.GetField("ActiveBridge", BindingFlags.Static | BindingFlags.Public);
            var interceptMethod = interceptorType.GetMethod("Intercept", BindingFlags.Static | BindingFlags.Public);
            var hasLiveMethod = interceptorType.GetMethod("HasLiveCapture", BindingFlags.Static | BindingFlags.Public);
            var clearMethod = interceptorType.GetMethod("ClearCapture", BindingFlags.Static | BindingFlags.Public);
            if (originalField == null || activeField == null || interceptMethod == null ||
                hasLiveMethod == null || clearMethod == null)
                return;

            hasLiveCaptureDelegate = (Func<long, bool>)Delegate.CreateDelegate(typeof(Func<long, bool>), hasLiveMethod);
            clearCaptureDelegate = (Action)Delegate.CreateDelegate(typeof(Action), clearMethod);
            clearInterceptorBindingDelegate = () =>
            {
                clearMethod.Invoke(null, null);
                if (ReferenceEquals(activeField.GetValue(null), this))
                    activeField.SetValue(null, null);
            };

            hookBackend = hookBackendOverride ?? new HarmonySrpHookBackend("dev.ugevr.srp.urp.cull." + Guid.NewGuid().ToString("N"));
            activeInstance = this;
            originalField.SetValue(null, originalCullDelegate);
            activeField.SetValue(null, this);

            try
            {
                var renderPrefix = typeof(UrpCullResultsBridge).GetMethod("BeforeUrpRender", BindingFlags.Static | BindingFlags.NonPublic);
                var renderFinalizer = typeof(UrpCullResultsBridge).GetMethod("AfterUrpRender", BindingFlags.Static | BindingFlags.NonPublic);
                hookBackend.Patch(renderMethod, renderPrefix, null, null, renderFinalizer);
                renderMethodPatched = true;

                transpilerTargetCullMethod = cullMethod;
                transpilerReplacementMethod = interceptMethod;
                transpilerMatchedCalls = 0;

                var cullTranspiler = typeof(UrpCullResultsBridge).GetMethod("TranspileRenderSingleCameraCull", BindingFlags.Static | BindingFlags.NonPublic);
                hookBackend.Patch(renderSingleCameraMethod, null, null, cullTranspiler, null);
                renderSingleCameraPatched = true;

                if (transpilerMatchedCalls <= 0)
                {
                    UnpatchAllSafe();
                    clearInterceptorBindingDelegate();
                    activeInstance = null;
                    return;
                }

                valid = true;
            }
            catch
            {
                UnpatchAllSafe();
                try { clearInterceptorBindingDelegate(); } catch { }
                activeInstance = null;
                valid = false;
            }
            finally
            {
                transpilerTargetCullMethod = null;
                transpilerReplacementMethod = null;
            }
        }

        public bool TryCaptureLeftEyeCull(ulong cullToken, int cullingMask, ref object capturedHandle)
        {
            if (!IsValid || cullToken == 0UL) return false;
            if (!IsPipelineAssetStillCurrent()) return false;

            // Strict single-ScriptableRenderContext lifetime enforcement:
            // Refuse capture if UniversalRenderPipeline.Render already exited (native CullingResults
            // cannot survive across separate Camera.Render() calls).
            if (renderContextDepth <= 0 || !hasLiveCaptureDelegate(activeContextGeneration))
            {
                ++crossContextRefusals;
                return false;
            }

            var slot = capturedHandle as CullHandleSlot;
            if (slot == null)
            {
                slot = new CullHandleSlot();
                capturedHandle = slot;
            }
            slot.Token = cullToken;
            slot.CullingMask = cullingMask;
            slot.ContextGeneration = activeContextGeneration;
            return true;
        }

        public bool TryBindRightEyeCull(ulong cullToken, object capturedHandle)
        {
            if (!IsValid || cullToken == 0UL) return false;
            if (!IsPipelineAssetStillCurrent()) return false;

            var slot = capturedHandle as CullHandleSlot;
            if (slot == null || slot.Token != cullToken || slot.ContextGeneration <= 0L)
                return false;

            // Strict single-ScriptableRenderContext lifetime enforcement:
            // Only bind if we are STILL inside the EXACT SAME ScriptableRenderContext generation.
            if (renderContextDepth <= 0 ||
                slot.ContextGeneration != activeContextGeneration ||
                !hasLiveCaptureDelegate(activeContextGeneration))
            {
                ++crossContextRefusals;
                return false;
            }

            boundToken = cullToken;
            boundContextGeneration = slot.ContextGeneration;
            rightEyeBound = true;
            return true;
        }

        public void RestoreRightEyeCull()
        {
            rightEyeBound = false;
            boundToken = 0UL;
            boundContextGeneration = 0L;
        }

        public void ReleaseCullHandle(ref object capturedHandle)
        {
            var slot = capturedHandle as CullHandleSlot;
            if (slot != null)
            {
                slot.Token = 0UL;
                slot.CullingMask = 0;
                slot.ContextGeneration = 0L;
            }
            capturedHandle = null;
        }

        public bool TrySetModernXrLayoutOverride(Delegate layoutOverride)
        {
            if (!IsValid || !hasModernXrLayoutOverride || modernXrSetLayoutOverrideMethod == null || layoutOverride == null)
                return false;
            var expectedType = modernXrSetLayoutOverrideMethod.GetParameters()[0].ParameterType;
            if (!expectedType.IsInstanceOfType(layoutOverride))
                return false;
            try
            {
                modernXrSetLayoutOverrideMethod.Invoke(null, new object[] { layoutOverride });
                activeModernXrLayoutOverride = layoutOverride;
                return true;
            }
            catch
            {
                activeModernXrLayoutOverride = null;
                return false;
            }
        }

        public void ClearModernXrLayoutOverride()
        {
            if (activeModernXrLayoutOverride == null || modernXrSetLayoutOverrideMethod == null) return;
            try
            {
                activeModernXrLayoutOverride = null;
                modernXrSetLayoutOverrideMethod.Invoke(null, new object[] { null });
            }
            catch
            {
                activeModernXrLayoutOverride = null;
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            valid = false;
            RestoreRightEyeCull();
            ClearModernXrLayoutOverride();
            renderContextDepth = 0;
            UnpatchAllSafe();
            try
            {
                if (clearInterceptorBindingDelegate != null)
                    clearInterceptorBindingDelegate();
            }
            catch { }
            if (ReferenceEquals(activeInstance, this))
                activeInstance = null;
        }

        internal bool CanConsumeRightEyeCull(long capturedGen, bool hasCaptured)
        {
            return !disposed &&
                   valid &&
                   rightEyeBound &&
                   hasCaptured &&
                   renderContextDepth > 0 &&
                   activeContextGeneration > 0L &&
                   capturedGen == activeContextGeneration &&
                   boundContextGeneration == activeContextGeneration;
        }

        internal bool TryRecordLeftEyeCullCapture(out long generation)
        {
            if (!disposed && valid && renderContextDepth > 0 && !rightEyeBound && activeContextGeneration > 0L)
            {
                generation = activeContextGeneration;
                return true;
            }
            generation = 0L;
            return false;
        }

        internal void RecordCullSkipped()
        {
            ++cullCallsSkipped;
        }

        bool IsPipelineAssetStillCurrent()
        {
            if (UnityPipelineAccess.GetPipeline == null) return true;
            try { return ReferenceEquals(pipelineAsset, UnityPipelineAccess.GetPipeline()); }
            catch { return false; }
        }

        static void BeforeUrpRender()
        {
            var inst = activeInstance;
            if (inst == null || inst.disposed) return;
            if (inst.renderContextDepth == 0)
            {
                ++inst.activeContextGeneration;
                inst.RestoreRightEyeCull();
                inst.clearCaptureDelegate();
            }
            ++inst.renderContextDepth;
        }

        static Exception AfterUrpRender(Exception __exception)
        {
            var inst = activeInstance;
            if (inst == null) return __exception;
            if (inst.renderContextDepth > 0)
                --inst.renderContextDepth;
            if (inst.renderContextDepth == 0)
            {
                // Immediately invalidate native CullingResults as soon as ScriptableRenderContext ends.
                inst.RestoreRightEyeCull();
                if (inst.clearCaptureDelegate != null)
                    inst.clearCaptureDelegate();
            }
            return __exception;
        }

        static IEnumerable<CodeInstruction> TranspileRenderSingleCameraCull(IEnumerable<CodeInstruction> instructions)
        {
            var target = transpilerTargetCullMethod;
            var replacement = transpilerReplacementMethod;
            var output = new List<CodeInstruction>();
            foreach (var instr in instructions)
            {
                if ((instr.opcode == OpCodes.Call || instr.opcode == OpCodes.Callvirt) &&
                    Equals(instr.operand, target))
                {
                    ++transpilerMatchedCalls;
                    var callInstr = new CodeInstruction(OpCodes.Call, replacement);
                    if (instr.labels != null && instr.labels.Count > 0)
                        callInstr.labels.AddRange(instr.labels);
                    if (instr.blocks != null && instr.blocks.Count > 0)
                        callInstr.blocks.AddRange(instr.blocks);
                    output.Add(callInstr);
                    continue;
                }
                output.Add(instr);
            }
            return output;
        }

        void UnpatchAllSafe()
        {
            if (hookBackend == null) return;
            try
            {
                if (renderMethodPatched && renderMethod != null)
                    hookBackend.Unpatch(renderMethod);
            }
            catch { }
            try
            {
                if (renderSingleCameraPatched && renderSingleCameraMethod != null)
                    hookBackend.Unpatch(renderSingleCameraMethod);
            }
            catch { }
        }

        static MethodInfo FindUrpRenderMethod(Type urpType, Type contextType)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var methods = urpType.GetMethods(flags);
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != "Render" || m.ReturnType != typeof(void)) continue;
                var ps = m.GetParameters();
                if (ps.Length == 2 && ps[0].ParameterType == contextType &&
                    (ps[1].ParameterType == typeof(Camera[]) ||
                     (ps[1].ParameterType.IsGenericType && ps[1].ParameterType.GetGenericTypeDefinition() == typeof(List<>))))
                    return m;
            }
            return null;
        }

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

        static Type FindTypeAcrossLoadedAssemblies(string fullName)
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < assemblies.Length; ++i)
            {
                try
                {
                    var t = assemblies[i].GetType(fullName, false);
                    if (t != null) return t;
                }
                catch { }
            }
            return null;
        }
    }
}
