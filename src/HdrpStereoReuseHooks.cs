using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace Ugevr
{
    // REA-verified HDRP generation-only shadow pass suppressor implementing ISrpShadowPassSuppressor.
    // Verified against Unity.RenderPipelines.HighDefinition.Runtime.dll (HDRP 7, Unity 2019.4):
    //   - HDRenderPipeline.RenderShadowMaps calls:
    //       1) m_ShadowManager.RenderShadows(renderContext, cmd, cullResults, hdCamera)
    //       2) var param = PrepareShadowGlobalParameters(hdCamera)
    //       3) PushShadowGlobalParams(ref param, cmd) -> SyncData() + BindResources(cmd) + SetGlobalInt(_DirectionalShadowIndex)
    //
    // On Right-eye suppression, skips ONLY HDShadowManager.RenderShadows (preserving m_CascadeAtlas
    // and m_Atlas GPU contents) AND skips the paired HDShadowManager.SyncData() upload (preserving
    // Eye 0's m_ShadowDataBuffer and m_DirectionalShadowDataBuffer matching the rendered atlases),
    // while PrepareShadowGlobalParameters + PushShadowGlobalParams -> BindResources(cmd) +
    // _DirectionalShadowIndex STILL execute natively!
    // Fails closed if shadow request count, cascade count, buffers, or atlases change or are missing.
    public sealed class HdrpShadowPassSuppressor : ISrpShadowPassSuppressor, ISrpLeftEyeShadowCaptureGate, IDisposable
    {
        static HdrpShadowPassSuppressor activeInstance;
        static object skipNextSyncDataForManager;

        readonly ISrpHookBackend hookBackend;
        readonly object pipelineAsset;

        readonly MethodInfo renderShadowMapsMethod;
        readonly MethodInfo renderShadowsMethod;
        readonly MethodInfo syncDataMethod;
        readonly bool renderShadowsPatched;
        readonly bool syncDataPatched;
        readonly bool renderShadowMapsPatched;

        readonly Func<object, Camera> getHdCamera;
        readonly Func<object, int> getShadowRequestCount;
        readonly Func<object, int> getCascadeCount;
        readonly Func<object, object> getShadowDataBuffer;
        readonly Func<object, object> getDirectionalShadowDataBuffer;
        readonly Func<object, object> getCascadeAtlas;
        readonly Func<object, object> getPunctualAtlas;
        readonly Action<object, Vector4[]> readDirectionalSphereCascades;
        readonly Func<object, int, int[], int> readShadowRequestIdentities;
        readonly Func<int> getCameraRelativeRendering;
        readonly Vector4[] scratchDirectionalSpheres = new Vector4[StereoShadowCascadePlanner.MaxCascades];
        int[] capturedRequestIdentities;
        int[] scratchRequestIdentities;

        object capturedShadowManager;
        int capturedCascadeCount;
        int capturedShadowRequestCount;
        int capturedDirectionalLightId;
        bool hasEye0ShadowCapture;
        Camera leftEyeCaptureCamera;
        int leftEyeCaptureFrame = -1;
        long leftEyeCapturePairGen;
        int expectedLightInstanceId;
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

        long shadowPassesSkipped;
        long syncDataPreservedCount;
        long fallbackCount;

        public bool IsReady => !disposed && ready && ReferenceEquals(activeInstance, this);
        public bool IsSuppressed => !disposed && suppressed && suppressedCamera != null;
        public long ShadowPassesSkipped => shadowPassesSkipped;
        public long SyncDataPreservedCount => syncDataPreservedCount;
        public long FallbackCount => fallbackCount;

        public static HdrpShadowPassSuppressor TryInstall(
            object pipelineAsset,
            Action<string> logWarning = null,
            Type hdRenderPipelineTypeOverride = null,
            Type hdShadowManagerTypeOverride = null,
            Type hdCameraTypeOverride = null,
            Type hdShaderConfigTypeOverride = null)
        {
            return TryInstallInternal(
                pipelineAsset,
                logWarning,
                null,
                hdRenderPipelineTypeOverride,
                hdShadowManagerTypeOverride,
                hdCameraTypeOverride,
                hdShaderConfigTypeOverride);
        }

        internal static HdrpShadowPassSuppressor TryInstallInternal(
            object pipelineAsset,
            Action<string> logWarning = null,
            ISrpHookBackend hookBackendOverride = null,
            Type hdRenderPipelineTypeOverride = null,
            Type hdShadowManagerTypeOverride = null,
            Type hdCameraTypeOverride = null,
            Type hdShaderConfigTypeOverride = null)
        {
            if (pipelineAsset == null) return null;
            if (activeInstance != null)
            {
                if (logWarning != null)
                    logWarning("HDRP shadow suppressor already installed; refusing duplicate install.");
                return null;
            }

            try
            {
                var asm = pipelineAsset.GetType().Assembly;
                Type hdrpType = hdRenderPipelineTypeOverride ??
                                asm.GetType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline", false);
                Type mgrType = hdShadowManagerTypeOverride ??
                               asm.GetType("UnityEngine.Rendering.HighDefinition.HDShadowManager", false);
                Type hdCamType = hdCameraTypeOverride ??
                                 asm.GetType("UnityEngine.Rendering.HighDefinition.HDCamera", false);
                Type shaderConfigType = hdShaderConfigTypeOverride ?? ResolveHdrpShaderConfigType(asm);

                if (hdrpType == null || mgrType == null || hdCamType == null || shaderConfigType == null)
                    return null;

                var suppressor = new HdrpShadowPassSuppressor(
                    pipelineAsset, hookBackendOverride, hdrpType, mgrType, hdCamType, shaderConfigType);
                if (!suppressor.IsReady)
                {
                    suppressor.Dispose();
                    return null;
                }
                return suppressor;
            }
            catch (Exception ex)
            {
                if (logWarning != null)
                    logWarning("HDRP shadow suppressor failed closed during install: " + ex.Message);
                return null;
            }
        }

        HdrpShadowPassSuppressor(object pipelineAsset, ISrpHookBackend hookBackendOverride, Type hdrpType, Type mgrType, Type hdCamType, Type shaderConfigType)
        {
            this.pipelineAsset = pipelineAsset;
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            // HDRP 7 defaults to camera-relative rendering (ShaderConfig.s_CameraRelativeRendering == 1),
            // which subtracts camera.transform.position from both sphereCascades and GPU shadow transforms.
            // Reusing Left-eye GPU shadow buffers on Right eye would shift Right-eye shadows by IPD.
            // Require world-space HDRP (s_CameraRelativeRendering == 0); fail closed otherwise.
            getCameraRelativeRendering = CompileStaticIntFieldGetter(shaderConfigType, "s_CameraRelativeRendering");
            if (getCameraRelativeRendering == null || getCameraRelativeRendering() != 0)
                return;

            // Verify non-RenderGraph HDRenderPipeline.RenderShadowMaps(ScriptableRenderContext, CommandBuffer, CullingResults, HDCamera)
            renderShadowMapsMethod = FindFourArgShadowMethod(hdrpType, "RenderShadowMaps", hdCamType, instAny);
            renderShadowsMethod = FindFourArgShadowMethod(mgrType, "RenderShadows", hdCamType, instAny);
            syncDataMethod = mgrType.GetMethod("SyncData", instAny, null, Type.EmptyTypes, null);
            var bindResourcesMethod = FindSingleArgMethod(mgrType, "BindResources", instAny);

            if (renderShadowMapsMethod == null || renderShadowsMethod == null ||
                syncDataMethod == null || syncDataMethod.ReturnType != typeof(void) ||
                bindResourcesMethod == null)
                return;

            // Verify PrepareShadowGlobalParameters & PushShadowGlobalParams exist on HDRenderPipeline.
            var prepareParams = UrpShadowPassSuppressor.FindSingleMethodByName(hdrpType, "PrepareShadowGlobalParameters", instAny);
            var pushParams = UrpShadowPassSuppressor.FindSingleMethodByName(
                hdrpType, "PushShadowGlobalParams", BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (prepareParams == null || pushParams == null)
                return;

            // Bind HDCamera.camera (field in HDRP 7, property in some newer versions).
            getHdCamera = BindCameraAccessor(hdCamType);
            if (getHdCamera == null) return;

            // Bind HDShadowManager state/buffer/atlas fields.
            var reqCountField = mgrType.GetField("m_ShadowRequestCount", instAny);
            var cascadeCountField = mgrType.GetField("m_CascadeCount", instAny);
            var shadowBufField = mgrType.GetField("m_ShadowDataBuffer", instAny);
            var dirBufField = mgrType.GetField("m_DirectionalShadowDataBuffer", instAny);
            var cascadeAtlasField = mgrType.GetField("m_CascadeAtlas", instAny);
            var punctualAtlasField = mgrType.GetField("m_Atlas", instAny);

            if (reqCountField == null || reqCountField.FieldType != typeof(int) ||
                cascadeCountField == null || cascadeCountField.FieldType != typeof(int) ||
                shadowBufField == null || dirBufField == null ||
                cascadeAtlasField == null || punctualAtlasField == null)
                return;

            getShadowRequestCount = UrpShadowPassSuppressor.CompileFieldGetter<int>(mgrType, reqCountField);
            getCascadeCount = UrpShadowPassSuppressor.CompileFieldGetter<int>(mgrType, cascadeCountField);
            getShadowDataBuffer = UrpShadowPassSuppressor.CompileFieldGetter<object>(mgrType, shadowBufField);
            getDirectionalShadowDataBuffer = UrpShadowPassSuppressor.CompileFieldGetter<object>(mgrType, dirBufField);
            getCascadeAtlas = UrpShadowPassSuppressor.CompileFieldGetter<object>(mgrType, cascadeAtlasField);
            getPunctualAtlas = UrpShadowPassSuppressor.CompileFieldGetter<object>(mgrType, punctualAtlasField);
            readDirectionalSphereCascades = CompileDirectionalSphereCascadeReader(mgrType);
            readShadowRequestIdentities = CompileShadowRequestIdentityReader(mgrType);

            if (getShadowRequestCount == null || getCascadeCount == null ||
                getShadowDataBuffer == null || getDirectionalShadowDataBuffer == null ||
                getCascadeAtlas == null || getPunctualAtlas == null ||
                readDirectionalSphereCascades == null || readShadowRequestIdentities == null)
                return;

            var renderShadowParams = renderShadowsMethod.GetParameters();
            if (renderShadowParams == null || renderShadowParams.Length < 4)
                return;
            Type cullResultsParamType = renderShadowParams[2].ParameterType;
            bool cullResultsByRef = cullResultsParamType.IsByRef;
            Type cullResultsType = cullResultsByRef ? cullResultsParamType.GetElementType() : cullResultsParamType;
            MethodInfo beforeRender;
            MethodInfo afterRender;
            if (!BindHdrpCullingResultsHooks(cullResultsType, cullResultsByRef, out beforeRender, out afterRender))
                return;

            hookBackend = hookBackendOverride ?? new HarmonySrpHookBackend("dev.ugevr.srp.hdrp.shadow." + Guid.NewGuid().ToString("N"));
            activeInstance = this;
            skipNextSyncDataForManager = null;

            try
            {
                var beforeSync = typeof(HdrpShadowPassSuppressor).GetMethod("BeforeSyncData", BindingFlags.Static | BindingFlags.NonPublic);
                var afterShadowMaps = typeof(HdrpShadowPassSuppressor).GetMethod("AfterRenderShadowMaps", BindingFlags.Static | BindingFlags.NonPublic);

                hookBackend.Patch(renderShadowsMethod, beforeRender, afterRender, null, null);
                renderShadowsPatched = true;
                hookBackend.Patch(syncDataMethod, beforeSync, null, null, null);
                syncDataPatched = true;
                hookBackend.Patch(renderShadowMapsMethod, null, null, null, afterShadowMaps);
                renderShadowMapsPatched = true;

                ready = true;
            }
            catch
            {
                UnpatchAllSafe();
                activeInstance = null;
                skipNextSyncDataForManager = null;
                ready = false;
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
            this.expectedLightInstanceId = expectedLightInstanceId;
            leftEyeCaptureActive = true;
        }

        public bool EndLeftEyeShadowCapture(long pairGeneration)
        {
            leftEyeCaptureActive = false;
            leftEyeCaptureCamera = null;
            leftEyeCaptureFrame = -1;
            leftEyeCapturePairGen = 0;
            expectedLightInstanceId = 0;
            hasExpectedUnionCullingMatrix = false;
            expectedPlannedCascadeCount = 0;
            return IsReady && hasEye0ShadowCapture && pairGeneration > 0 && capturedPairGen == pairGeneration;
        }

        public void InvalidateShadowCapture()
        {
            leftEyeCaptureActive = false;
            leftEyeCaptureCamera = null;
            leftEyeCaptureFrame = -1;
            leftEyeCapturePairGen = 0;
            expectedLightInstanceId = 0;
            hasExpectedUnionCullingMatrix = false;
            expectedPlannedCascadeCount = 0;
            capturedPairGen = 0;
            capturedFrame = -1;
            capturedDirectionalLightId = 0;
            capturedShadowManager = null;
            hasEye0ShadowCapture = false;
        }

        void InvalidateSuppressionAfterNativeRender(bool incrementFallback)
        {
            suppressed = false;
            suppressedCamera = null;
            suppressedFrame = -1;
            skipNextSyncDataForManager = null;
            hasEye0ShadowCapture = false;
            capturedShadowManager = null;
            capturedPairGen = 0;
            capturedFrame = -1;
            capturedDirectionalLightId = 0;
            if (incrementFallback)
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
            if (!hasEye0ShadowCapture || capturedPairGen <= 0 ||
                (frame >= 0 && capturedFrame >= 0 && capturedFrame != frame))
            {
                RestoreRightEyeShadows();
                return false;
            }
            suppressedCamera = rightEyeCamera;
            suppressedFrame = frame;
            suppressed = true;
            skipNextSyncDataForManager = null;
            return true;
        }

        public void RestoreRightEyeShadows()
        {
            suppressed = false;
            suppressedCamera = null;
            suppressedFrame = -1;
            skipNextSyncDataForManager = null;
            InvalidateShadowCapture();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            ready = false;
            RestoreRightEyeShadows();
            UnpatchAllSafe();
            capturedShadowManager = null;
            hasEye0ShadowCapture = false;
            if (ReferenceEquals(activeInstance, this))
                activeInstance = null;
        }

        bool IsPipelineAssetStillCurrent()
        {
            if (UnityPipelineAccess.GetPipeline == null) return true;
            try { return ReferenceEquals(pipelineAsset, UnityPipelineAccess.GetPipeline()); }
            catch { return false; }
        }

        static int SafeFrameCount()
        {
            try { return Time.frameCount; }
            catch { return -1; }
        }

        internal static bool BeforeRenderShadowsCore<TCullingResults>(
            object __instance,
            SrpVisibleLightIdentity.RefIndexedIntReader<TCullingResults> readVisibleLightId,
            ref TCullingResults cullResults,
            object __3)
        {
            skipNextSyncDataForManager = null;
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || __instance == null || __3 == null)
                return true;

            if (!inst.suppressed || inst.suppressedCamera == null)
                return true;
            if (!inst.IsPipelineAssetStillCurrent())
                return true;

            int frame = SafeFrameCount();
            if (inst.suppressedFrame >= 0 && frame >= 0 && frame != inst.suppressedFrame)
                return true;

            Camera renderingCam;
            try { renderingCam = inst.getHdCamera(__3); }
            catch
            {
                inst.InvalidateSuppressionAfterNativeRender(true);
                return true;
            }

            if (!ReferenceEquals(renderingCam, inst.suppressedCamera))
            {
                // A nested probe or foreign camera rendering HDRP shadows while suppression is
                // armed overwrites m_CascadeAtlas / m_Atlas / m_ShadowDataBuffer; disarm immediately.
                inst.InvalidateSuppressionAfterNativeRender(true);
                return true;
            }

            if (!inst.hasEye0ShadowCapture || !ReferenceEquals(__instance, inst.capturedShadowManager) ||
                inst.capturedDirectionalLightId == 0)
            {
                ++inst.fallbackCount;
                return true;
            }

            try
            {
                if (inst.getCameraRelativeRendering() != 0)
                {
                    ++inst.fallbackCount;
                    return true;
                }
                int curRequests = inst.getShadowRequestCount(__instance);
                int curCascades = inst.getCascadeCount(__instance);
                int activeCascades = (curCascades >= 0 && curCascades < StereoShadowCascadePlanner.MaxCascades)
                    ? (curCascades + 1)
                    : 0;
                if (curRequests <= 0 ||
                    curRequests != activeCascades ||
                    curRequests != inst.capturedShadowRequestCount ||
                    curCascades != inst.capturedCascadeCount ||
                    inst.capturedRequestIdentities == null ||
                    inst.capturedRequestIdentities.Length < curRequests * 3 ||
                    inst.getShadowDataBuffer(__instance) == null ||
                    inst.getDirectionalShadowDataBuffer(__instance) == null ||
                    inst.getCascadeAtlas(__instance) == null ||
                    inst.getPunctualAtlas(__instance) == null)
                {
                    ++inst.fallbackCount;
                    return true;
                }

                // Verify directional-only cascade requests (shadowMapType == 0, sequential shadowIndex)
                // AND verify the actual selected directional light's stable VisibleLight.m_InstanceId
                // from cullResults.visibleLights[lightIndex] matches Eye 0 exactly.
                int needed = curRequests * 3;
                if (inst.scratchRequestIdentities == null || inst.scratchRequestIdentities.Length < needed)
                    inst.scratchRequestIdentities = new int[needed];
                int readCount = inst.readShadowRequestIdentities(__instance, curRequests, inst.scratchRequestIdentities);
                if (readCount != curRequests || !IsDirectionalCascadeOnlyRequests(inst.scratchRequestIdentities, curRequests))
                {
                    ++inst.fallbackCount;
                    return true;
                }
                for (int i = 0; i < needed; ++i)
                {
                    if (inst.scratchRequestIdentities[i] != inst.capturedRequestIdentities[i])
                    {
                        ++inst.fallbackCount;
                        return true;
                    }
                }
                int curStableLightId = readVisibleLightId != null
                    ? readVisibleLightId(ref cullResults, inst.scratchRequestIdentities[0])
                    : 0;
                if (curStableLightId == 0 || curStableLightId != inst.capturedDirectionalLightId)
                {
                    ++inst.fallbackCount;
                    return true;
                }

                // Skip caster draws while preserving Eye 0's m_ShadowDataBuffer / m_DirectionalShadowDataBuffer
                // on the immediately following PushShadowGlobalParams -> SyncData() call.
                skipNextSyncDataForManager = __instance;
                ++inst.shadowPassesSkipped;
                return false;
            }
            catch
            {
                skipNextSyncDataForManager = null;
                ++inst.fallbackCount;
                return true;
            }
        }

        internal static void AfterRenderShadowsCore<TCullingResults>(
            object __instance,
            SrpVisibleLightIdentity.RefIndexedIntReader<TCullingResults> readVisibleLightId,
            ref TCullingResults cullResults,
            object __3)
        {
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || __instance == null) return;

            int frame = SafeFrameCount();
            Camera renderingCam = null;
            if (__3 != null)
            {
                try { renderingCam = inst.getHdCamera(__3); }
                catch { renderingCam = null; }
            }

            if (inst.suppressed)
            {
                // Whenever native RenderShadows actually ran (skipNextSyncDataForManager == null),
                // whether on a foreign probe camera OR via a same-camera fallback, Eye 0's atlases
                // and buffers have been overwritten. Disarm suppression immediately so subsequent
                // passes cannot skip against overwritten resources.
                if (skipNextSyncDataForManager == null)
                    inst.InvalidateSuppressionAfterNativeRender(!ReferenceEquals(renderingCam, inst.suppressedCamera));
                return;
            }

            bool authorized = inst.leftEyeCaptureActive &&
                              inst.leftEyeCapturePairGen > 0 &&
                              inst.hasExpectedUnionCullingMatrix &&
                              inst.expectedPlannedCascadeCount > 0 &&
                              inst.IsPipelineAssetStillCurrent() &&
                              ReferenceEquals(renderingCam, inst.leftEyeCaptureCamera) &&
                              (inst.leftEyeCaptureFrame < 0 || frame < 0 || frame == inst.leftEyeCaptureFrame);
            if (!authorized)
            {
                // Any intervening desktop, reflection, or probe shadow pass invalidates prior captures.
                inst.hasEye0ShadowCapture = false;
                inst.capturedShadowManager = null;
                inst.capturedPairGen = 0;
                inst.capturedFrame = -1;
                inst.capturedDirectionalLightId = 0;
                return;
            }

            try
            {
                if (inst.getCameraRelativeRendering() != 0)
                {
                    inst.hasEye0ShadowCapture = false;
                    inst.capturedShadowManager = null;
                    inst.capturedPairGen = 0;
                    inst.capturedFrame = -1;
                    inst.capturedDirectionalLightId = 0;
                    ++inst.fallbackCount;
                    return;
                }
                int requests = inst.getShadowRequestCount(__instance);
                int cascades = inst.getCascadeCount(__instance);
                // HDRP 7 HDShadowManager stores 0-indexed max cascade index in m_CascadeCount and
                // publishes (m_CascadeCount + 1) to _CascadeShadowCount in BindResources().
                // Only directional-only shadow sets (requests == activeCascades, all CascadedDirectional)
                // with a verified stable VisibleLight.m_InstanceId can be safely reused across eyes.
                int activeCascades = (cascades >= 0 && cascades < StereoShadowCascadePlanner.MaxCascades)
                    ? (cascades + 1)
                    : 0;
                bool buffersPresent = requests > 0 &&
                                      requests == activeCascades &&
                                      activeCascades >= inst.expectedPlannedCascadeCount &&
                                      inst.getShadowDataBuffer(__instance) != null &&
                                      inst.getDirectionalShadowDataBuffer(__instance) != null &&
                                      inst.getCascadeAtlas(__instance) != null &&
                                      inst.getPunctualAtlas(__instance) != null;
                bool coverageVerified = false;
                int capturedLightId = 0;
                if (buffersPresent &&
                    StereoShadowCoverageVerifier.VerifyUnionCullingMatrix(
                        inst.leftEyeCaptureCamera, inst.expectedUnionCullingMatrix))
                {
                    int needed = requests * 3;
                    if (inst.capturedRequestIdentities == null || inst.capturedRequestIdentities.Length < needed)
                        inst.capturedRequestIdentities = new int[needed];
                    int readCount = inst.readShadowRequestIdentities(__instance, requests, inst.capturedRequestIdentities);
                    if (readCount == requests && IsDirectionalCascadeOnlyRequests(inst.capturedRequestIdentities, requests))
                    {
                        capturedLightId = readVisibleLightId != null
                            ? readVisibleLightId(ref cullResults, inst.capturedRequestIdentities[0])
                            : 0;
                        bool lightIdentityMatches = capturedLightId != 0 &&
                            (inst.expectedLightInstanceId == 0 || capturedLightId == inst.expectedLightInstanceId);
                        if (lightIdentityMatches)
                        {
                            inst.readDirectionalSphereCascades(__instance, inst.scratchDirectionalSpheres);
                            coverageVerified = StereoShadowCoverageVerifier.VerifyCascadeSpheresEnclosePlanned(
                                inst.scratchDirectionalSpheres,
                                activeCascades,
                                true,
                                inst.expectedPlannedCascades,
                                inst.expectedPlannedCascadeCount);
                        }
                    }
                }

                if (coverageVerified)
                {
                    inst.capturedShadowManager = __instance;
                    inst.capturedShadowRequestCount = requests;
                    inst.capturedCascadeCount = cascades;
                    inst.capturedDirectionalLightId = capturedLightId;
                    inst.capturedPairGen = inst.leftEyeCapturePairGen;
                    inst.capturedFrame = frame;
                    inst.hasEye0ShadowCapture = true;
                }
                else
                {
                    inst.hasEye0ShadowCapture = false;
                    inst.capturedShadowManager = null;
                    inst.capturedPairGen = 0;
                    inst.capturedFrame = -1;
                    inst.capturedDirectionalLightId = 0;
                    ++inst.fallbackCount;
                }
            }
            catch
            {
                inst.hasEye0ShadowCapture = false;
                inst.capturedPairGen = 0;
                inst.capturedFrame = -1;
                inst.capturedDirectionalLightId = 0;
            }
        }

        static bool BeforeSyncData(object __instance)
        {
            if (skipNextSyncDataForManager == null || !ReferenceEquals(__instance, skipNextSyncDataForManager))
                return true;

            skipNextSyncDataForManager = null;
            var inst = activeInstance;
            if (inst != null) ++inst.syncDataPreservedCount;
            // Skip ComputeBuffer.SetData so Eye 0's shadow matrices/indices remain synced with Eye 0's atlases.
            // PushShadowGlobalParams then immediately runs BindResources(cmd) and SetGlobalInt(_DirectionalShadowIndex).
            return false;
        }

        static Exception AfterRenderShadowMaps(Exception __exception)
        {
            // Never allow skipNextSyncDataForManager to leak past RenderShadowMaps on exception or early exit.
            skipNextSyncDataForManager = null;
            return __exception;
        }

        void UnpatchAllSafe()
        {
            if (hookBackend == null) return;
            try
            {
                if (renderShadowsPatched && renderShadowsMethod != null)
                    hookBackend.Unpatch(renderShadowsMethod);
            }
            catch { }
            try
            {
                if (syncDataPatched && syncDataMethod != null)
                    hookBackend.Unpatch(syncDataMethod);
            }
            catch { }
            try
            {
                if (renderShadowMapsPatched && renderShadowMapsMethod != null)
                    hookBackend.Unpatch(renderShadowMapsMethod);
            }
            catch { }
        }

        static MethodInfo FindFourArgShadowMethod(Type type, string name, Type hdCamType, BindingFlags flags)
        {
            var methods = type.GetMethods(flags);
            MethodInfo found = null;
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name != name || m.ReturnType != typeof(void)) continue;
                var ps = m.GetParameters();
                if (ps.Length == 4 && ps[3].ParameterType == hdCamType)
                {
                    if (found != null) return null;
                    found = m;
                }
            }
            return found;
        }

        static MethodInfo FindSingleArgMethod(Type type, string name, BindingFlags flags)
        {
            var methods = type.GetMethods(flags);
            for (int i = 0; i < methods.Length; ++i)
            {
                var m = methods[i];
                if (m.Name == name && m.ReturnType == typeof(void) && m.GetParameters().Length == 1)
                    return m;
            }
            return null;
        }

        static bool BindHdrpCullingResultsHooks(Type cullType, bool byRef, out MethodInfo beforeRender, out MethodInfo afterRender)
        {
            beforeRender = null;
            afterRender = null;
            if (cullType == null) return false;
            try
            {
                var helper = typeof(HdrpShadowPassSuppressor).GetMethod(
                    "BindHdrpCullingResultsHooksGeneric", BindingFlags.Static | BindingFlags.NonPublic);
                var methods = (MethodInfo[])helper.MakeGenericMethod(cullType).Invoke(null, new object[] { byRef });
                if (methods == null || methods.Length != 2 || methods[0] == null || methods[1] == null)
                    return false;
                beforeRender = methods[0];
                afterRender = methods[1];
                return true;
            }
            catch
            {
                return false;
            }
        }

        static MethodInfo[] BindHdrpCullingResultsHooksGeneric<TCullingResults>(bool byRef)
        {
            var reader = SrpVisibleLightIdentity.CompileCullingResultsLightIdReader<TCullingResults>();
            if (reader == null) return null;
            HdrpShadowHookHelper<TCullingResults>.ReadVisibleLightId = reader;
            var helperType = typeof(HdrpShadowHookHelper<TCullingResults>);
            return new[]
            {
                helperType.GetMethod(byRef ? "BeforeRenderShadowsByRef" : "BeforeRenderShadowsByVal", BindingFlags.Static | BindingFlags.Public),
                helperType.GetMethod(byRef ? "AfterRenderShadowsByRef" : "AfterRenderShadowsByVal", BindingFlags.Static | BindingFlags.Public)
            };
        }

        static bool IsDirectionalCascadeOnlyRequests(int[] packedIds, int count)
        {
            if (packedIds == null || count <= 0 || packedIds.Length < count * 3)
                return false;
            int expectedLight = packedIds[0];
            for (int i = 0; i < count; ++i)
            {
                int o = i * 3;
                int lightIndex = packedIds[o + 0];
                int shadowIndex = packedIds[o + 1];
                int mapType = packedIds[o + 2];
                // ShadowMapType.CascadedDirectional == 0; require single directional light and sequential cascade slots.
                if (mapType != 0 || shadowIndex != i || lightIndex != expectedLight)
                    return false;
            }
            return true;
        }

        static Type ResolveHdrpShaderConfigType(Assembly hdrpAsm)
        {
            const string fullName = "UnityEngine.Rendering.HighDefinition.ShaderConfig";
            var direct = Type.GetType(fullName + ", Unity.RenderPipelines.HighDefinition.Config.Runtime", false);
            if (direct != null) return direct;
            if (hdrpAsm != null)
            {
                var inSame = hdrpAsm.GetType(fullName, false);
                if (inSame != null) return inSame;
            }
            var loaded = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < loaded.Length; ++i)
            {
                try
                {
                    var found = loaded[i].GetType(fullName, false);
                    if (found != null) return found;
                }
                catch { }
            }
            return null;
        }

        static Func<int> CompileStaticIntFieldGetter(Type type, string fieldName)
        {
            if (type == null || string.IsNullOrEmpty(fieldName)) return null;
            var field = type.GetField(fieldName, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (field == null || field.FieldType != typeof(int)) return null;
            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_GetStaticInt_" + fieldName,
                    typeof(int),
                    Type.EmptyTypes,
                    typeof(HdrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                il.Emit(OpCodes.Ldsfld, field);
                il.Emit(OpCodes.Ret);
                return (Func<int>)dm.CreateDelegate(typeof(Func<int>));
            }
            catch
            {
                return null;
            }
        }

        static Func<object, int, int[], int> CompileShadowRequestIdentityReader(Type mgrType)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var reqsField = mgrType.GetField("m_ShadowRequests", instAny);
            if (reqsField == null || !reqsField.FieldType.IsArray)
                return null;

            var reqType = reqsField.FieldType.GetElementType();
            if (reqType == null || reqType.IsValueType)
                return null;

            var lightIdxField = reqType.GetField("lightIndex", instAny);
            var shadowIdxField = reqType.GetField("shadowIndex", instAny);
            var mapTypeField = reqType.GetField("shadowMapType", instAny);
            if (lightIdxField == null || lightIdxField.FieldType != typeof(int) ||
                shadowIdxField == null || shadowIdxField.FieldType != typeof(int) ||
                mapTypeField == null || (!mapTypeField.FieldType.IsEnum && mapTypeField.FieldType != typeof(int)))
                return null;
            if (mapTypeField.FieldType.IsEnum && Enum.GetUnderlyingType(mapTypeField.FieldType) != typeof(int))
                return null;

            try
            {
                // int Read(object mgr, int count, int[] dst) -> returns count read, or -1 if null/too short.
                var dm = new DynamicMethod(
                    "Ugevr_ReadHdrpShadowRequestIds",
                    typeof(int),
                    new[] { typeof(object), typeof(int), typeof(int[]) },
                    typeof(HdrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                var arrLocal = il.DeclareLocal(reqsField.FieldType);
                var idxLocal = il.DeclareLocal(typeof(int));
                var elemLocal = il.DeclareLocal(reqType);
                var failLabel = il.DefineLabel();
                var loopCheck = il.DefineLabel();
                var loopBody = il.DefineLabel();

                // arr = ((HDShadowManager)mgr).m_ShadowRequests;
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, mgrType);
                il.Emit(OpCodes.Ldfld, reqsField);
                il.Emit(OpCodes.Stloc, arrLocal);

                // if (arr == null || dst == null || count < 0 || arr.Length < count || dst.Length < count * 3) return -1;
                il.Emit(OpCodes.Ldloc, arrLocal);
                il.Emit(OpCodes.Brfalse, failLabel);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Brfalse, failLabel);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Blt, failLabel);
                il.Emit(OpCodes.Ldloc, arrLocal);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Blt, failLabel);
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldlen);
                il.Emit(OpCodes.Conv_I4);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ldc_I4_3);
                il.Emit(OpCodes.Mul);
                il.Emit(OpCodes.Blt, failLabel);

                // for (int i = 0; i < count; ++i)
                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Stloc, idxLocal);
                il.Emit(OpCodes.Br, loopCheck);

                il.MarkLabel(loopBody);
                // elem = arr[i]; if (elem == null) return -1;
                il.Emit(OpCodes.Ldloc, arrLocal);
                il.Emit(OpCodes.Ldloc, idxLocal);
                il.Emit(OpCodes.Ldelem_Ref);
                il.Emit(OpCodes.Stloc, elemLocal);
                il.Emit(OpCodes.Ldloc, elemLocal);
                il.Emit(OpCodes.Brfalse, failLabel);

                // dst[i*3 + 0] = elem.lightIndex;
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldloc, idxLocal);
                il.Emit(OpCodes.Ldc_I4_3);
                il.Emit(OpCodes.Mul);
                il.Emit(OpCodes.Ldloc, elemLocal);
                il.Emit(OpCodes.Ldfld, lightIdxField);
                il.Emit(OpCodes.Stelem_I4);

                // dst[i*3 + 1] = elem.shadowIndex;
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldloc, idxLocal);
                il.Emit(OpCodes.Ldc_I4_3);
                il.Emit(OpCodes.Mul);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Ldloc, elemLocal);
                il.Emit(OpCodes.Ldfld, shadowIdxField);
                il.Emit(OpCodes.Stelem_I4);

                // dst[i*3 + 2] = (int)elem.shadowMapType;
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldloc, idxLocal);
                il.Emit(OpCodes.Ldc_I4_3);
                il.Emit(OpCodes.Mul);
                il.Emit(OpCodes.Ldc_I4_2);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Ldloc, elemLocal);
                il.Emit(OpCodes.Ldfld, mapTypeField);
                il.Emit(OpCodes.Stelem_I4);

                // ++i
                il.Emit(OpCodes.Ldloc, idxLocal);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stloc, idxLocal);

                il.MarkLabel(loopCheck);
                il.Emit(OpCodes.Ldloc, idxLocal);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Blt, loopBody);

                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Ret);

                il.MarkLabel(failLabel);
                il.Emit(OpCodes.Ldc_I4_M1);
                il.Emit(OpCodes.Ret);

                return (Func<object, int, int[], int>)dm.CreateDelegate(typeof(Func<object, int, int[], int>));
            }
            catch
            {
                return null;
            }
        }

        static Action<object, Vector4[]> CompileDirectionalSphereCascadeReader(Type mgrType)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var dirDataField = mgrType.GetField("m_DirectionalShadowData", instAny);
            if (dirDataField == null || !dirDataField.FieldType.IsValueType)
                return null;

            var spheresField = dirDataField.FieldType.GetField("sphereCascades", instAny);
            if (spheresField == null || !spheresField.FieldType.IsValueType)
                return null;

            var fixedElemField = spheresField.FieldType.GetField("FixedElementField", instAny);
            if (fixedElemField == null || fixedElemField.FieldType != typeof(float))
                return null;

            var vecType = typeof(Vector4);
            var fx = vecType.GetField("x", BindingFlags.Instance | BindingFlags.Public);
            var fy = vecType.GetField("y", BindingFlags.Instance | BindingFlags.Public);
            var fz = vecType.GetField("z", BindingFlags.Instance | BindingFlags.Public);
            var fw = vecType.GetField("w", BindingFlags.Instance | BindingFlags.Public);
            if (fx == null || fy == null || fz == null || fw == null)
                return null;

            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_ReadHdrpDirectionalSpheres",
                    typeof(void),
                    new[] { typeof(object), typeof(Vector4[]) },
                    typeof(HdrpShadowPassSuppressor).Module,
                    true);
                var il = dm.GetILGenerator();
                var pinnedFloat = il.DeclareLocal(typeof(float).MakeByRefType(), true);
                var vecFields = new[] { fx, fy, fz, fw };

                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, mgrType);
                il.Emit(OpCodes.Ldflda, dirDataField);
                il.Emit(OpCodes.Ldflda, spheresField);
                il.Emit(OpCodes.Ldflda, fixedElemField);
                il.Emit(OpCodes.Stloc, pinnedFloat);

                for (int c = 0; c < StereoShadowCascadePlanner.MaxCascades; ++c)
                {
                    for (int comp = 0; comp < 4; ++comp)
                    {
                        int byteOffset = (c * 4 + comp) * 4;
                        il.Emit(OpCodes.Ldarg_1);
                        il.Emit(OpCodes.Ldc_I4, c);
                        il.Emit(OpCodes.Ldelema, vecType);
                        il.Emit(OpCodes.Ldloc, pinnedFloat);
                        il.Emit(OpCodes.Conv_U);
                        if (byteOffset != 0)
                        {
                            il.Emit(OpCodes.Ldc_I4, byteOffset);
                            il.Emit(OpCodes.Conv_U);
                            il.Emit(OpCodes.Add);
                        }
                        il.Emit(OpCodes.Ldind_R4);
                        il.Emit(OpCodes.Stfld, vecFields[comp]);
                    }
                }

                il.Emit(OpCodes.Ldc_I4_0);
                il.Emit(OpCodes.Conv_U);
                il.Emit(OpCodes.Stloc, pinnedFloat);
                il.Emit(OpCodes.Ret);
                return (Action<object, Vector4[]>)dm.CreateDelegate(typeof(Action<object, Vector4[]>));
            }
            catch
            {
                return null;
            }
        }

        internal static Func<object, Camera> BindCameraAccessor(Type hdCamType)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var field = hdCamType.GetField("camera", instAny);
            if (field != null && field.FieldType == typeof(Camera))
                return UrpShadowPassSuppressor.CompileFieldGetter<Camera>(hdCamType, field);

            var prop = hdCamType.GetProperty("camera", instAny);
            if (prop != null && prop.PropertyType == typeof(Camera))
            {
                try { return SrpReflection.BindGetter<Camera>(hdCamType, prop); }
                catch { return null; }
            }
            return null;
        }
    }

    internal static class HdrpShadowHookHelper<TCullingResults>
    {
        public static SrpVisibleLightIdentity.RefIndexedIntReader<TCullingResults> ReadVisibleLightId;

        public static bool BeforeRenderShadowsByVal(object __instance, TCullingResults __2, object __3)
        {
            return HdrpShadowPassSuppressor.BeforeRenderShadowsCore(__instance, ReadVisibleLightId, ref __2, __3);
        }

        public static bool BeforeRenderShadowsByRef(object __instance, ref TCullingResults __2, object __3)
        {
            return HdrpShadowPassSuppressor.BeforeRenderShadowsCore(__instance, ReadVisibleLightId, ref __2, __3);
        }

        public static void AfterRenderShadowsByVal(object __instance, TCullingResults __2, object __3)
        {
            HdrpShadowPassSuppressor.AfterRenderShadowsCore(__instance, ReadVisibleLightId, ref __2, __3);
        }

        public static void AfterRenderShadowsByRef(object __instance, ref TCullingResults __2, object __3)
        {
            HdrpShadowPassSuppressor.AfterRenderShadowsCore(__instance, ReadVisibleLightId, ref __2, __3);
        }
    }

    // Zero-allocation generic call-site interceptor for HDRenderPipeline.TryCull inside HDRenderPipeline.Render.
    // Enforces strict single-ScriptableRenderContext lifetime: captured HDCullingResults are invalidated
    // immediately when HDRenderPipeline.Render exits.
    internal static class HdrpTryCullInterceptor<THdCamera, TContext, TSkyManager, TCullParams, TAsset, THdCullResults>
        where TContext : struct
        where TCullParams : struct
        where THdCullResults : struct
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
        public static TryCullDelegate OriginalTryCull;
        public static HdrpCullResultsBridge ActiveBridge;
#pragma warning restore 0649

        static THdCullResults capturedResults;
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
            capturedResults = default(THdCullResults);
        }

        public static bool Intercept(
            Camera camera,
            THdCamera hdCamera,
            TContext renderContext,
            TSkyManager skyManager,
            TCullParams cullingParams,
            TAsset hdrp,
            ref THdCullResults cullingResults)
        {
            var bridge = ActiveBridge;
            if (bridge != null && bridge.CanConsumeRightEyeCull(capturedContextGeneration, hasCaptured))
            {
                cullingResults = capturedResults;
                bridge.RecordCullSkipped();
                return true;
            }

            bool ok = OriginalTryCull(camera, hdCamera, renderContext, skyManager, cullingParams, hdrp, ref cullingResults);

            if (ok && bridge != null && bridge.TryRecordLeftEyeCullCapture(out long gen))
            {
                capturedResults = cullingResults;
                capturedContextGeneration = gen;
                hasCaptured = true;
            }

            return ok;
        }
    }

    // REA-verified HDRP shared stereo culling bridge implementing ISrpCullResultsBridge.
    // Verified against Unity.RenderPipelines.HighDefinition.Runtime.dll (HDRP 7, Unity 2019.4):
    //   - HDRenderPipeline.Render + HDRenderPipeline.TryCull(..., ref HDCullingResults)
    //   - XRSystem.SetCustomLayout(CustomLayout) + XRSystem.SetupFrame(Camera[], bool, bool)
    //   - XRPass (multipassId, cullingPassId, cullingParams, singlePassEnabled) + HDCamera (camera, xr)
    //
    // Enforces strict single-ScriptableRenderContext lifetime (never reuses stale native CullingResults
    // across separate Camera.Render() calls), and guards XRSystem.SetCustomLayout against SetupFrame's
    // unconditional SetCustomLayout(null) wipe when an active custom multi-pass layout is installed.
    public sealed class HdrpCullResultsBridge : ISrpCullResultsBridge, IDisposable
    {
        sealed class CullHandleSlot
        {
            public ulong Token;
            public int CullingMask;
            public long ContextGeneration;
        }

        static HdrpCullResultsBridge activeInstance;
        static MethodInfo transpilerTargetTryCullMethod;
        static MethodInfo transpilerReplacementMethod;
        static int transpilerMatchedCalls;

        readonly ISrpHookBackend hookBackend;
        readonly object pipelineAsset;
        readonly MethodInfo renderMethod;
        readonly MethodInfo tryCullMethod;
        readonly MethodInfo setCustomLayoutMethod;
        readonly bool renderPatched;
        readonly bool setCustomLayoutPatched;
        readonly Func<long, bool> hasLiveCaptureDelegate;
        readonly Action clearCaptureDelegate;
        readonly Action clearInterceptorBindingDelegate;
        readonly bool hasXrCustomLayoutSupport;

        Delegate activeCustomLayout;
        bool internalLayoutMutation;

        int renderContextDepth;
        long activeContextGeneration;
        ulong boundToken;
        long boundContextGeneration;
        bool rightEyeBound;
        bool valid;
        bool disposed;

        long cullCallsSkipped;
        long crossContextRefusals;
        long setupFrameWipesBlocked;

        public bool IsValid => !disposed && valid && ReferenceEquals(activeInstance, this);
        public bool IsInRenderContext => !disposed && renderContextDepth > 0;
        public bool IsRightEyeBound => !disposed && rightEyeBound;
        public bool HasXrCustomLayoutSupport => hasXrCustomLayoutSupport;
        public bool HasActiveCustomLayout => !disposed && activeCustomLayout != null;
        public long CullCallsSkipped => cullCallsSkipped;
        public long CrossContextRefusals => crossContextRefusals;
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
            if (activeInstance != null)
            {
                if (logWarning != null)
                    logWarning("HDRP cull bridge already installed; refusing duplicate install.");
                return null;
            }

            try
            {
                var asm = pipelineAsset.GetType().Assembly;
                Type hdrpType = hdRenderPipelineTypeOverride ??
                                asm.GetType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline", false);
                Type hdCamType = hdCameraTypeOverride ??
                                 asm.GetType("UnityEngine.Rendering.HighDefinition.HDCamera", false);
                Type xrSystemType = xrSystemTypeOverride ??
                                    asm.GetType("UnityEngine.Rendering.HighDefinition.XRSystem", false) ??
                                    FindTypeAcrossLoadedAssemblies("UnityEngine.Experimental.Rendering.XRSystem");
                Type xrPassType = xrPassTypeOverride ??
                                  asm.GetType("UnityEngine.Rendering.HighDefinition.XRPass", false) ??
                                  FindTypeAcrossLoadedAssemblies("UnityEngine.Experimental.Rendering.XRPass");

                if (hdrpType == null || hdCamType == null || xrSystemType == null || xrPassType == null)
                    return null;

                var bridge = new HdrpCullResultsBridge(pipelineAsset, hookBackendOverride, hdrpType, hdCamType, xrSystemType, xrPassType);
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
                    logWarning("HDRP cull bridge failed closed during install: " + ex.Message);
                return null;
            }
        }

        HdrpCullResultsBridge(
            object pipelineAsset,
            ISrpHookBackend hookBackendOverride,
            Type hdrpType,
            Type hdCamType,
            Type xrSystemType,
            Type xrPassType)
        {
            this.pipelineAsset = pipelineAsset;

            // Verify XRPass & HDCamera compatibility (REA-verified members required for multi-pass shared culling).
            const BindingFlags instAny = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            const BindingFlags statAny = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

            var multipassProp = xrPassType.GetProperty("multipassId", instAny);
            var cullingPassProp = xrPassType.GetProperty("cullingPassId", instAny);
            var cullingParamsProp = xrPassType.GetProperty("cullingParams", instAny);
            var singlePassProp = xrPassType.GetProperty("singlePassEnabled", instAny);
            var hdCamXrProp = hdCamType.GetProperty("xr", instAny);
            var hdCamGetter = HdrpShadowPassSuppressor.BindCameraAccessor(hdCamType);

            if (multipassProp == null || multipassProp.PropertyType != typeof(int) ||
                cullingPassProp == null || cullingPassProp.PropertyType != typeof(int) ||
                cullingParamsProp == null ||
                singlePassProp == null || singlePassProp.PropertyType != typeof(bool) ||
                hdCamXrProp == null || hdCamXrProp.PropertyType != xrPassType ||
                hdCamGetter == null)
                return;

            // Verify XRSystem custom layout API (HDRP 7 SetCustomLayout + SetupFrame, or SRP Core 14+ SetLayoutOverride).
            var setCustom = xrSystemType.GetMethod("SetCustomLayout", statAny);
            var setupFrame = FindSetupFrameMethod(xrSystemType, instAny);
            var setOverride = xrSystemType.GetMethod("SetLayoutOverride", statAny);

            if (setCustom != null && setCustom.GetParameters().Length == 1 && setupFrame != null)
            {
                setCustomLayoutMethod = setCustom;
                hasXrCustomLayoutSupport = true;
            }
            else if (setOverride != null && setOverride.GetParameters().Length == 1)
            {
                setCustomLayoutMethod = setOverride;
                hasXrCustomLayoutSupport = true;
            }
            else
            {
                return;
            }

            // Locate HDRenderPipeline.TryCull (7-arg static bool method ending in ref HDCullingResults).
            tryCullMethod = FindTryCullMethod(hdrpType, hdCamType, statAny);
            if (tryCullMethod == null) return;

            var tcParams = tryCullMethod.GetParameters();
            Type contextType = tcParams[2].ParameterType;
            Type skyMgrType = tcParams[3].ParameterType;
            Type cullParamsType = tcParams[4].ParameterType;
            Type assetType = tcParams[5].ParameterType;
            Type hdCullResultsType = tcParams[6].ParameterType.GetElementType();

            if (!contextType.IsValueType || !cullParamsType.IsValueType ||
                hdCullResultsType == null || !hdCullResultsType.IsValueType)
                return;

            renderMethod = FindHdrpRenderMethod(hdrpType, contextType);
            if (renderMethod == null) return;

            // Bind closed generic interceptor for HDRenderPipeline.TryCull (0 B steady-state).
            var interceptorType = typeof(HdrpTryCullInterceptor<,,,,,>).MakeGenericType(
                hdCamType, contextType, skyMgrType, cullParamsType, assetType, hdCullResultsType);
            var delegateType = interceptorType.GetNestedType("TryCullDelegate").MakeGenericType(
                hdCamType, contextType, skyMgrType, cullParamsType, assetType, hdCullResultsType);
            var originalTryCullDelegate = Delegate.CreateDelegate(delegateType, tryCullMethod, false);
            if (originalTryCullDelegate == null) return;

            var originalField = interceptorType.GetField("OriginalTryCull", BindingFlags.Static | BindingFlags.Public);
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

            hookBackend = hookBackendOverride ?? new HarmonySrpHookBackend("dev.ugevr.srp.hdrp.cull." + Guid.NewGuid().ToString("N"));
            activeInstance = this;
            originalField.SetValue(null, originalTryCullDelegate);
            activeField.SetValue(null, this);

            try
            {
                transpilerTargetTryCullMethod = tryCullMethod;
                transpilerReplacementMethod = interceptMethod;
                transpilerMatchedCalls = 0;

                var renderPrefix = typeof(HdrpCullResultsBridge).GetMethod("BeforeHdrpRender", BindingFlags.Static | BindingFlags.NonPublic);
                var renderTranspiler = typeof(HdrpCullResultsBridge).GetMethod("TranspileHdrpRenderTryCull", BindingFlags.Static | BindingFlags.NonPublic);
                var renderFinalizer = typeof(HdrpCullResultsBridge).GetMethod("AfterHdrpRender", BindingFlags.Static | BindingFlags.NonPublic);

                hookBackend.Patch(renderMethod, renderPrefix, null, renderTranspiler, renderFinalizer);
                renderPatched = true;

                if (transpilerMatchedCalls <= 0)
                {
                    UnpatchAllSafe();
                    clearInterceptorBindingDelegate();
                    activeInstance = null;
                    return;
                }

                // Patch XRSystem.SetCustomLayout so HDRP 7's SetupFrame SetCustomLayout(null) cannot wipe
                // an actively installed UGEVR multi-pass layout callback.
                var layoutPrefix = typeof(HdrpCullResultsBridge).GetMethod("BeforeSetCustomLayout", BindingFlags.Static | BindingFlags.NonPublic);
                hookBackend.Patch(setCustomLayoutMethod, layoutPrefix, null, null, null);
                setCustomLayoutPatched = true;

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
                transpilerTargetTryCullMethod = null;
                transpilerReplacementMethod = null;
            }
        }

        // Installs a custom XRSystem multi-pass layout callback (e.g. multipassId=0/1 sharing cullingPassId=0,
        // singlePassEnabled=false) protected from HDRP 7's SetupFrame SetCustomLayout(null) reset.
        public bool TrySetCustomXrLayout(Delegate layoutCallback)
        {
            if (!IsValid || !hasXrCustomLayoutSupport || setCustomLayoutMethod == null || layoutCallback == null)
                return false;
            var expectedType = setCustomLayoutMethod.GetParameters()[0].ParameterType;
            if (!expectedType.IsInstanceOfType(layoutCallback))
                return false;
            try
            {
                internalLayoutMutation = true;
                activeCustomLayout = layoutCallback;
                setCustomLayoutMethod.Invoke(null, new object[] { layoutCallback });
                return true;
            }
            catch
            {
                activeCustomLayout = null;
                return false;
            }
            finally
            {
                internalLayoutMutation = false;
            }
        }

        public void ClearCustomXrLayout()
        {
            if (activeCustomLayout == null || setCustomLayoutMethod == null) return;
            try
            {
                internalLayoutMutation = true;
                activeCustomLayout = null;
                setCustomLayoutMethod.Invoke(null, new object[] { null });
            }
            catch
            {
                activeCustomLayout = null;
            }
            finally
            {
                internalLayoutMutation = false;
            }
        }

        public bool TryCaptureLeftEyeCull(ulong cullToken, int cullingMask, ref object capturedHandle)
        {
            if (!IsValid || cullToken == 0UL) return false;
            if (!IsPipelineAssetStillCurrent()) return false;

            // Strict single-ScriptableRenderContext lifetime enforcement.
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

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            valid = false;
            RestoreRightEyeCull();
            ClearCustomXrLayout();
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

        static bool BeforeSetCustomLayout(object __0)
        {
            var inst = activeInstance;
            if (inst == null || inst.disposed || inst.internalLayoutMutation)
                return true;
            // HDRP 7's XRSystem.SetupFrame calls SetCustomLayout(null) unconditionally when
            // testModeEnabled==false. Protect our actively installed custom stereo layout!
            if (__0 == null && inst.activeCustomLayout != null)
            {
                ++inst.setupFrameWipesBlocked;
                return false;
            }
            return true;
        }

        static void BeforeHdrpRender()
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

        static Exception AfterHdrpRender(Exception __exception)
        {
            var inst = activeInstance;
            if (inst == null) return __exception;
            if (inst.renderContextDepth > 0)
                --inst.renderContextDepth;
            if (inst.renderContextDepth == 0)
            {
                inst.RestoreRightEyeCull();
                if (inst.clearCaptureDelegate != null)
                    inst.clearCaptureDelegate();
            }
            return __exception;
        }

        static IEnumerable<CodeInstruction> TranspileHdrpRenderTryCull(IEnumerable<CodeInstruction> instructions)
        {
            var target = transpilerTargetTryCullMethod;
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
                if (renderPatched && renderMethod != null)
                    hookBackend.Unpatch(renderMethod);
            }
            catch { }
            try
            {
                if (setCustomLayoutPatched && setCustomLayoutMethod != null)
                    hookBackend.Unpatch(setCustomLayoutMethod);
            }
            catch { }
        }

        static MethodInfo FindHdrpRenderMethod(Type hdrpType, Type contextType)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var methods = hdrpType.GetMethods(flags);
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
