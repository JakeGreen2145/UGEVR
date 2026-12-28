using System;
using UnityEngine;

namespace Ugevr
{
    // REA-verified HDRP generation-only shadow pass suppressor implementing ISrpShadowPassSuppressor.
    // Verified against:
    //   1) Unity.RenderPipelines.HighDefinition.Runtime.dll (HDRP 7, Unity 2019.4, non-RenderGraph):
    //      HDRenderPipeline.RenderShadowMaps -> HDShadowManager.RenderShadows -> PushShadowGlobalParams -> SyncData + BindResources.
    //   2) Unity.RenderPipelines.HighDefinition.Runtime.dll (HDRP 14.0.12, Unity 2022.3.62f2, RenderGraph):
    //      HDShadowManager.PrepareGPUShadowDatas(CullingResults, HDCamera) uploads m_ShadowDataBuffer / m_DirectionalShadowDataBuffer,
    //      HDRenderPipeline.ExecuteWithRenderGraph -> HDShadowManager.RenderShadows(RenderGraph, in ShaderVariablesGlobal, HDCamera, CullingResults, ref ShadowResult)
    //      -> m_CascadeAtlas (m_UseSharedTexture == true, m_BlurAlgorithm == None) -> HDShadowAtlas.RenderShadowMaps -> RenderFunc callback.
    //
    // Supports BOTH world-space (ShaderConfig.s_CameraRelativeRendering == 0) AND camera-relative HDRP
    // (ShaderConfig.s_CameraRelativeRendering == 1):
    //   - Eye 0: adds +leftCamPos (HDCamera.mainViewConstants.worldSpaceCameraPos) to sphereCascades.xyz
    //     for world-space StereoShadowCoverageVerifier verification, and snapshots Eye 0's HDShadowData[0..N-1]
    //     and HDDirectionalShadowData.
    //   - Eye 1: shifts Eye 0's snapshot by delta = leftCamPos - rightCamPos:
    //       sphereCascades[c].xyz += delta  (for valid w > 0)
    //       HDShadowData[i].pos   -= (dot(rot0, delta), dot(rot1, delta), dot(rot2, delta))
    //       HDShadowData[i].shadowToWorld.m[j, 0..2] += delta.{x,y,z} * m[j, 3]   (j = 0..3)
    //     so Right-eye camera-relative sampling (P - rightCamPos) lands on the exact world-space texels of
    //     Eye 0's retained shadow atlas with ZERO IPD shadow shift, and restores any swapped CPU scratch cleanly.
    public sealed class HdrpShadowPassSuppressor : ISrpShadowPassSuppressor, ISrpLeftEyeShadowCaptureGate, IDisposable
    {
        static HdrpShadowPassSuppressor activeInstance;
        readonly SrpShadowCapture capture;
        readonly HdrpShadowBindings bindings;

        // Preparing HDRP 14 data does not prove that the matching atlas pass ran.
        enum GraphStage { Idle, Prepared, Recorded, AwaitingExecution }
        GraphStage graph;
        HdrpShadowBindings.ShadowPass source;
        long preparedGeneration;
        object rightRequests;
        Vector3 shift;
        bool syncPending;
        bool disposed;

        long shadowPassesSkipped;
        long syncDataPreservedCount;
        long cameraRelativeShiftsApplied;

        public bool IsReady => !disposed && bindings.Installed && ReferenceEquals(activeInstance, this);
        public bool IsSuppressed => !disposed && capture.Right != null;
        public bool IsCameraRelative => bindings.CameraRelative;
        public bool IsRenderGraphMode => bindings.RenderGraph;
        public long ShadowPassesSkipped => shadowPassesSkipped;
        public long SyncDataPreservedCount => syncDataPreservedCount;
        public long CameraRelativeShiftsApplied => cameraRelativeShiftsApplied;
        public long FallbackCount => capture.Fallbacks;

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
            return SrpHookSet.TryInstall(activeInstance, "HDRP shadow suppressor", logWarning, () =>
            {
                var asm = pipelineAsset.GetType().Assembly;
                Type hdrpType = hdRenderPipelineTypeOverride ??
                                asm.GetType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline", false);
                Type mgrType = hdShadowManagerTypeOverride ??
                               asm.GetType("UnityEngine.Rendering.HighDefinition.HDShadowManager", false);
                Type hdCamType = hdCameraTypeOverride ??
                                 asm.GetType("UnityEngine.Rendering.HighDefinition.HDCamera", false);
                Type shaderConfigType = hdShaderConfigTypeOverride ?? HdrpShadowBindings.ResolveHdrpShaderConfigType(asm);

                if (hdrpType == null || mgrType == null || hdCamType == null || shaderConfigType == null)
                    return null;

                return new HdrpShadowPassSuppressor(
                    pipelineAsset, hookBackendOverride, hdrpType, mgrType, hdCamType, shaderConfigType);
            }, result => result.IsReady);
        }

        HdrpShadowPassSuppressor(
            object pipelineAsset,
            ISrpHookBackend hookBackendOverride,
            Type hdrpType,
            Type mgrType,
            Type hdCamType,
            Type shaderConfigType)
        {
            capture = new SrpShadowCapture(pipelineAsset);
            bindings = new HdrpShadowBindings(hookBackendOverride, hdrpType, mgrType, hdCamType, shaderConfigType);
            if (bindings.Installed) activeInstance = this;
        }

        public void BeginLeftEyeShadowCapture(
            Camera leftEyeCamera, int frameCount, long pairGeneration, float[] expectedCullingMatrix,
            StereoShadowCascade[] plannedCascades, int plannedCascadeCount, int expectedLightInstanceId = 0)
        {
            if (!IsReady) return;
            ClearResources();
            capture.Begin(leftEyeCamera, frameCount, pairGeneration, expectedCullingMatrix,
                plannedCascades, plannedCascadeCount, expectedLightInstanceId);
        }

        public bool EndLeftEyeShadowCapture(long pairGeneration)
        {
            if (IsReady && graph == GraphStage.Idle && capture.End(pairGeneration)) return true;
            InvalidateShadowCapture();
            return false;
        }

        public void InvalidateShadowCapture()
        {
            capture.Reset();
            ClearResources();
        }

        void ClearResources()
        {
            syncPending = false;
            graph = GraphStage.Idle;
            rightRequests = null;
            source = default;
            preparedGeneration = 0;
            shift = default;
            if (bindings.Buffers == null) return;
            if (bindings.Buffers.HasPendingCpuRestore)
                bindings.Buffers.RestoreManagerAfterSyncData(null);
            bindings.Buffers.ClearSnapshot();
        }

        // Drop an overwritten atlas without closing a still-active left bracket.
        void Discard(bool fallback = false)
        {
            capture.Discard(fallback);
            ClearResources();
        }

        public bool SuppressRightEyeShadows(Camera rightEyeCamera)
        {
            if (!IsReady) return false;
            if (capture.Suppress(rightEyeCamera)) return true;
            ClearResources();
            return false;
        }

        public void RestoreRightEyeShadows() => InvalidateShadowCapture();

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { RestoreRightEyeShadows(); }
            finally
            {
                bindings.Dispose();
                if (ReferenceEquals(activeInstance, this)) activeInstance = null;
            }
        }

        bool SameResources(in HdrpShadowBindings.ShadowPass pass) =>
            ReferenceEquals(source.Atlas, pass.Atlas) && ReferenceEquals(source.ShadowBuffer, pass.ShadowBuffer) &&
            ReferenceEquals(source.DirectionalBuffer, pass.DirectionalBuffer) && source.Width == pass.Width &&
            source.Height == pass.Height && source.Count == pass.Count && source.LightIndex == pass.LightIndex;

        bool PrepareLeft<T>(object manager, object hdCamera,
            SrpVisibleLightIdentity.RefIndexedIntReader<T> readLight, ref T results)
        {
            long generation = capture.Generation;
            if (!bindings.ReadPass(manager, capture.CascadeCount, hdCamera, readLight, ref results, out var pass) ||
                !capture.MatchesLight(pass.Light) || !capture.CoversUnion()) return false;
            if (!bindings.TrySnapshot(capture, pass)) return false;

            source = pass;
            preparedGeneration = generation;
            if (!bindings.RenderGraph) return Publish();
            graph = GraphStage.Prepared;
            return true;
        }

        bool Publish()
        {
            graph = GraphStage.Idle;
            return capture.Record(preparedGeneration, source.Manager, source.Light);
        }

        bool PrepareRight<T>(object manager, object hdCamera,
            SrpVisibleLightIdentity.RefIndexedIntReader<T> readLight, ref T results)
        {
            if (!capture.Owns(manager) || !bindings.ReadPass(manager, capture.CascadeCount, hdCamera, readLight, ref results, out var pass) ||
                !SameResources(pass) || pass.Light != capture.Light) return false;

            if ((bindings.CameraRelative || bindings.RenderGraph) && (!bindings.Buffers.HasEye0Snapshot ||
                !bindings.Buffers.CanAccessShadowDatas(manager, pass.Count))) return false;
            shift = source.Position - pass.Position;
            if (!HdrpShadowBindings.IsFinite(shift) || !capture.IsCurrentRight) return false;
            if (bindings.RenderGraph)
            {
                rightRequests = pass.AtlasRequests;
                graph = GraphStage.Prepared;
            }
            else syncPending = true;
            return true;
        }

        // HDRP 7 calls this around the native shadow draw. HDRP 14 calls it once
        // after preparing shadow data and defers publication or upload to execution.
        void Prepare<T>(object manager, object hdCamera,
            SrpVisibleLightIdentity.RefIndexedIntReader<T> readLight, ref T results)
        {
            var camera = bindings.CameraOf(hdCamera);
            if (capture.Suppressed)
            {
                if (!capture.IsCurrentRight) { Discard(); return; }
                if (!ReferenceEquals(camera, capture.Right)) { Discard(true); return; }
                try { if (PrepareRight(manager, hdCamera, readLight, ref results)) return; }
                catch { }
            }
            else
            {
                if (!capture.Authorizes(camera)) { Discard(); return; }
                // A new draw invalidates the previously recorded atlas, even
                // when the replacement graph is later culled or throws.
                Discard();
                try { if (PrepareLeft(manager, hdCamera, readLight, ref results)) return; }
                catch { }
            }
            Discard(true);
        }

        // HDRP 7 runs a direct shadow draw followed by a separate GPU sync.
        internal static bool BeforeRenderShadowsCore<TCullingResults>(
            object __instance,
            SrpVisibleLightIdentity.RefIndexedIntReader<TCullingResults> readVisibleLightId,
            ref TCullingResults cullResults,
            object __3)
        {
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || inst.IsRenderGraphMode || !inst.capture.Suppressed)
                return true;
            inst.syncPending = false;
            inst.Prepare(__instance, __3, readVisibleLightId, ref cullResults);
            if (!inst.syncPending) return true;
            ++inst.shadowPassesSkipped;
            return false;
        }

        internal static void AfterRenderShadowsCore<TCullingResults>(
            object __instance,
            SrpVisibleLightIdentity.RefIndexedIntReader<TCullingResults> readVisibleLightId,
            ref TCullingResults cullResults,
            object __3,
            bool __runOriginal)
        {
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || inst.IsRenderGraphMode) return;
            if (inst.capture.Suppressed)
            {
                if (__runOriginal || !inst.syncPending) inst.Discard(true);
                return;
            }
            if (!__runOriginal)
            {
                inst.Discard(inst.capture.Generation != 0);
                return;
            }
            inst.Prepare(__instance, __3, readVisibleLightId, ref cullResults);
        }

        static bool BeforeSyncData(object __instance)
        {
            var inst = activeInstance;
            if (inst == null || !inst.syncPending || !inst.capture.Owns(__instance)) return true;
            inst.syncPending = false;
            if (!inst.capture.IsCurrentRight)
            {
                inst.Discard(true);
                return true;
            }
            if (!inst.IsCameraRelative)
            {
                ++inst.syncDataPreservedCount;
                return false; // Keep the left eye's world-space GPU data.
            }

            try
            {
                if (inst.bindings.Buffers.SwapEye0IntoManagerForSyncData(__instance, true, inst.shift))
                {
                    ++inst.syncDataPreservedCount;
                    ++inst.cameraRelativeShiftsApplied;
                    return true; // Upload shifted data, then restore the right eye's CPU state.
                }
            }
            catch { }
            inst.Discard(true);
            return true;
        }

        static void AfterSyncData(object __instance)
        {
            var adapter = activeInstance?.bindings.Buffers;
            if (adapter != null && adapter.HasPendingCpuRestore)
                adapter.RestoreManagerAfterSyncData(__instance);
        }

        static Exception AfterRenderShadowMaps(Exception __exception)
        {
            var inst = activeInstance;
            if (inst == null) return __exception;
            inst.syncPending = false;
            AfterSyncData(null);
            if (__exception != null) inst.Discard();
            return __exception;
        }

        // HDRP 14 records a shared cascade atlas pass and executes it later.
        internal static void AfterPrepareGpuShadowDatasCore<TCullingResults>(
            object __instance,
            SrpVisibleLightIdentity.RefIndexedIntReader<TCullingResults> readVisibleLightId,
            ref TCullingResults cullResults,
            object __1)
        {
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || !inst.IsRenderGraphMode) return;
            inst.Prepare(__instance, __1, readVisibleLightId, ref cullResults);
        }

        bool MatchesGraph(object manager, object hdCamera)
        {
            if (!ReferenceEquals(manager, source.Manager)) return false;
            var camera = bindings.CameraOf(hdCamera);
            return capture.Suppressed
                ? capture.IsCurrentRight && ReferenceEquals(camera, capture.Right)
                : capture.Authorizes(camera);
        }

        static void BeforeRenderShadowsRg(object __instance, object __2)
        {
            var inst = activeInstance;
            if (inst == null || !inst.IsReady || !inst.IsRenderGraphMode) return;
            if (inst.graph != GraphStage.Prepared || !inst.MatchesGraph(__instance, __2))
                inst.Discard(inst.graph != GraphStage.Idle);
        }

        static void AfterAtlasRenderShadowMaps(object __instance)
        {
            var inst = activeInstance;
            if (inst != null && inst.graph == GraphStage.Prepared && ReferenceEquals(__instance, inst.source.Atlas))
                inst.graph = GraphStage.Recorded;
        }

        static void AfterRenderShadowsRg(object __instance, object __2)
        {
            var inst = activeInstance;
            if (inst == null || inst.graph == GraphStage.Idle) return;
            if (inst.graph == GraphStage.Recorded && inst.MatchesGraph(__instance, __2))
                inst.graph = GraphStage.AwaitingExecution;
            else inst.Discard(true);
        }

        // Recheck mutable resources at execution. Neither recording nor an unrelated
        // pass proves that the original cascade atlas is still the one being drawn.
        bool GraphResourcesCurrent(object requests) =>
            bindings.ReadResources(source.Manager, capture.CascadeCount, out var current) && SameResources(current) &&
            ReferenceEquals(requests, current.AtlasRequests);

        static bool BeforeAtlasRenderShadowMapsFunc(object __0)
        {
            var inst = activeInstance;
            if (inst == null || inst.graph != GraphStage.AwaitingExecution ||
                !inst.capture.Suppressed || __0 == null) return true;
            try
            {
                var requests = inst.bindings.PassRequests(__0);
                if (!ReferenceEquals(requests, inst.rightRequests)) return true;
                inst.graph = GraphStage.Idle;
                if (inst.GraphResourcesCurrent(requests) && inst.capture.IsCurrentRight &&
                    inst.capture.Owns(inst.source.Manager) &&
                    inst.bindings.Buffers.UploadEye0ToGpuBuffers(inst.source.Manager, inst.IsCameraRelative, inst.shift))
                {
                    ++inst.syncDataPreservedCount;
                    if (inst.IsCameraRelative) ++inst.cameraRelativeShiftsApplied;
                    ++inst.shadowPassesSkipped;
                    return false;
                }
            }
            catch { }
            inst.Discard(true);
            return true;
        }

        // HarmonyX only supplies __runOriginal to the postfix. Exceptions arrive
        // through the finalizer, including errors swallowed by the render graph.
        static void AfterAtlasRenderShadowMapsFunc(object __0, bool __runOriginal)
        {
            var inst = activeInstance;
            if (inst == null || inst.graph != GraphStage.AwaitingExecution ||
                inst.capture.Suppressed || __0 == null) return;
            try
            {
                var requests = inst.bindings.PassRequests(__0);
                if (!ReferenceEquals(requests, inst.source.AtlasRequests)) return;
                if (__runOriginal && inst.GraphResourcesCurrent(requests) && inst.Publish()) return;
            }
            catch { }
            inst.Discard(true);
        }

        static Exception FinalizeAtlasRenderShadowMapsFunc(object __0, Exception __exception)
        {
            if (__exception != null) AfterAtlasRenderShadowMapsFunc(__0, false);
            return __exception;
        }

        static Exception AfterExecuteWithRenderGraph(Exception __exception)
        {
            var inst = activeInstance;
            if (inst != null && (inst.graph != GraphStage.Idle || __exception != null))
                inst.Discard(inst.graph != GraphStage.Idle || inst.capture.Generation != 0);
            return __exception;
        }

    }
}
