using System;

namespace Ugevr
{
    public interface ISrpCullingParametersSink
    {
        void BeginUpdate();
        void SetCullingPlaneCount(int count);
        void SetCullingPlane(int index, CullingPlane plane);
        void SetCullingMatrix(float[] columnMajor16);
        void Restore();
    }

    public interface ISrpShadowCascadeSink
    {
        void BeginUpdate();
        void SetCascadeCount(int count);
        void SetCascade(int cascadeIndex, StereoShadowCascade cascade);
        void Restore();
    }

    public sealed class SrpStereoCoordinatorOptions
    {
        static readonly double[] DefaultCascadeSplits = { 0.067, 0.2, 0.467, 1.0 };

        public bool EnablePostFxNeutralization { get; set; } = true;
        public bool EnableSharedStereoCulling { get; set; } = true;
        public bool EnableStereoShadowReuse { get; set; } = true;
        public double UnionFrustumSafetyMarginRadians { get; set; } = 0.0;
        public double[] CascadeSplitRatios { get; set; } = DefaultCascadeSplits;
    }

    public readonly struct StereoFrameDescriptor
    {
        public readonly int FrameCount;
        public readonly int CullingMask;
        public readonly bool UseOcclusionCulling;
        public readonly bool ConservativeTwoEyeOcclusionProven;
        public readonly RigidPose LeftPose;
        public readonly EyeFrustum LeftFrustum;
        public readonly RigidPose RightPose;
        public readonly EyeFrustum RightFrustum;
        public readonly double ShadowDistance;
        public readonly int CascadeCount;

        public StereoFrameDescriptor(
            int frameCount,
            int cullingMask,
            bool useOcclusionCulling,
            RigidPose leftPose,
            EyeFrustum leftFrustum,
            RigidPose rightPose,
            EyeFrustum rightFrustum,
            double shadowDistance,
            int cascadeCount,
            bool conservativeTwoEyeOcclusionProven = false)
        {
            FrameCount = frameCount;
            CullingMask = cullingMask;
            UseOcclusionCulling = useOcclusionCulling;
            ConservativeTwoEyeOcclusionProven = conservativeTwoEyeOcclusionProven;
            LeftPose = leftPose;
            LeftFrustum = leftFrustum;
            RightPose = rightPose;
            RightFrustum = rightFrustum;
            ShadowDistance = shadowDistance;
            CascadeCount = cascadeCount;
        }
    }

    public readonly struct SrpStereoFramePlan
    {
        public readonly RenderPipelineKind PipelineKind;
        public readonly StereoUnionFrustum UnionFrustum;
        public readonly int PlannedCascadeCount;

        public SrpStereoFramePlan(
            RenderPipelineKind pipelineKind,
            StereoUnionFrustum unionFrustum,
            int plannedCascadeCount)
        {
            PipelineKind = pipelineKind;
            UnionFrustum = unionFrustum;
            PlannedCascadeCount = plannedCascadeCount;
        }
    }

    public readonly struct SrpEyeExecutionSummary
    {
        public readonly int EyeIndex;
        public readonly RenderPipelineKind PipelineKind;
        public readonly StereoCullAction CullAction;
        public readonly ulong CullToken;
        public readonly string CullFallbackReason;
        public readonly ShadowEyeAction ShadowAction;
        public readonly ulong ShadowToken;
        public readonly string ShadowFallbackReason;
        public readonly int CameraBeginCallbacks;
        public readonly int CameraEndCallbacks;
        public readonly bool UsedFrameFallbackOnly;
        public readonly bool PipelineChangedDuringFrame;

        public SrpEyeExecutionSummary(
            int eyeIndex,
            RenderPipelineKind pipelineKind,
            StereoCullAction cullAction,
            ulong cullToken,
            string cullFallbackReason,
            ShadowEyeAction shadowAction,
            ulong shadowToken,
            string shadowFallbackReason,
            int cameraBeginCallbacks,
            int cameraEndCallbacks,
            bool usedFrameFallbackOnly,
            bool pipelineChangedDuringFrame)
        {
            EyeIndex = eyeIndex;
            PipelineKind = pipelineKind;
            CullAction = cullAction;
            CullToken = cullToken;
            CullFallbackReason = cullFallbackReason;
            ShadowAction = shadowAction;
            ShadowToken = shadowToken;
            ShadowFallbackReason = shadowFallbackReason;
            CameraBeginCallbacks = cameraBeginCallbacks;
            CameraEndCallbacks = cameraEndCallbacks;
            UsedFrameFallbackOnly = usedFrameFallbackOnly;
            PipelineChangedDuringFrame = pipelineChangedDuringFrame;
        }
    }

    // Opt-in, zero-allocation unified stereo rendering coordinator integrating:
    //  - SrpDispatchChokepoint (Built-in / URP / HDRP / Custom SRP dispatch & hot-swap)
    //  - PostFxNeutralizer (signature-based reversible VR-breaking post-FX suppression)
    //  - SharedStereoCullSession + StereoUnionFrustumBuilder (single-pass widened culling)
    //  - StereoShadowPassController + StereoShadowCascadePlanner (single-pass shadow reuse)
    public sealed class SrpStereoPipelineCoordinator : IDisposable
    {
        public struct EyeScope : IDisposable
        {
            SrpStereoPipelineCoordinator owner;
            readonly long generation;
            public readonly RenderPipelineKind PipelineKind;
            public readonly StereoCullDecision CullDecision;
            public readonly ShadowEyeDecision ShadowDecision;
            public readonly bool PipelineSwappedMidFrame;

            internal EyeScope(
                SrpStereoPipelineCoordinator owner,
                long generation,
                RenderPipelineKind pipelineKind,
                StereoCullDecision cullDecision,
                ShadowEyeDecision shadowDecision,
                bool pipelineSwappedMidFrame)
            {
                this.owner = owner;
                this.generation = generation;
                PipelineKind = pipelineKind;
                CullDecision = cullDecision;
                ShadowDecision = shadowDecision;
                PipelineSwappedMidFrame = pipelineSwappedMidFrame;
            }

            public void Dispose()
            {
                if (owner != null)
                {
                    var current = owner;
                    owner = null;
                    current.EndEyeFromDispose(generation);
                }
            }
        }

        readonly SrpDispatchChokepoint chokepoint;
        readonly PostFxNeutralizer postFx;
        readonly SharedStereoCullSession cullSession;
        readonly StereoShadowPassController shadowController;
        readonly SrpStereoCoordinatorOptions options;

        readonly StereoShadowCascade[] plannedCascades = new StereoShadowCascade[StereoShadowCascadePlanner.MaxCascades];
        readonly float[] scratchView16 = new float[16];
        readonly float[] scratchProj16 = new float[16];
        readonly float[] scratchCull16 = new float[16];

        bool disposed;
        bool frameActive;
        bool eyeActive;
        bool beginningEye, endingEye;
        long eyeScopeGeneration;

        int framePipelineChangeSnapshot;
        int plannedCascadeCount;
        int activeEyeIndex = -1;
        object activeEyeCamera;
        StereoCullDecision activeCullDecision;
        ShadowEyeDecision activeShadowDecision;

        bool hasShadowEyeScope;
        StereoShadowPassController.EyeScope activeShadowEyeScope;
        bool hasPostFxScope;
        PostFxNeutralizer.Scope activePostFxScope;
        ISrpCullingParametersSink activeCullingSink;
        ISrpShadowCascadeSink activeShadowSink;

        int eyeCameraBegins;
        int eyeCameraEnds;
        bool eyeFrameBegins;
        SrpEyeExecutionSummary lastEyeSummary;

        public SrpDispatchChokepoint Chokepoint => chokepoint;
        public PostFxNeutralizer PostFx => postFx;
        public SharedStereoCullSession CullSession => cullSession;
        public StereoShadowPassController ShadowController => shadowController;
        public SrpStereoCoordinatorOptions Options => options;
        public bool IsFrameActive => frameActive;
        public bool IsEyeActive => eyeActive;
        public int PlannedCascadeCount => plannedCascadeCount;
        public SrpEyeExecutionSummary LastEyeSummary => lastEyeSummary;

        public StereoShadowCascade GetPlannedCascade(int index)
        {
            if (index < 0 || index >= plannedCascadeCount)
                throw new ArgumentOutOfRangeException("index");
            return plannedCascades[index];
        }

        public SrpStereoPipelineCoordinator(
            SrpDispatchChokepoint chokepoint,
            PostFxNeutralizer postFx = null,
            SharedStereoCullSession cullSession = null,
            StereoShadowPassController shadowController = null,
            SrpStereoCoordinatorOptions options = null)
        {
            if (chokepoint == null) throw new ArgumentNullException("chokepoint");
            this.chokepoint = chokepoint;
            this.postFx = postFx;
            this.cullSession = cullSession ?? new SharedStereoCullSession();
            this.shadowController = shadowController ?? new StereoShadowPassController();
            this.options = options ?? new SrpStereoCoordinatorOptions();
            this.chokepoint.SetListener(OnChokepointEvent);
        }

        public void Attach()
        {
            if (disposed) throw new ObjectDisposedException("SrpStereoPipelineCoordinator");
            chokepoint.Attach();
        }

        public void Detach()
        {
            if (eyeActive || frameActive)
                throw new InvalidOperationException("Cannot detach SrpStereoPipelineCoordinator while a stereo frame or eye is active.");
            chokepoint.Detach();
        }

        public SrpStereoFramePlan BeginStereoFrame(StereoFrameDescriptor frame)
            => BeginStereoFrame(frame, true, true);

        internal SrpStereoFramePlan BeginStereoFrame(StereoFrameDescriptor frame, bool hasCullConsumer, bool hasShadowBridge = false)
        {
            if (disposed) throw new ObjectDisposedException("SrpStereoPipelineCoordinator");
            if (frameActive || eyeActive)
                throw new InvalidOperationException("Stereo frame is already active.");

            chokepoint.PollPipelineChange();
            framePipelineChangeSnapshot = chokepoint.PipelineChangeCount;

            StereoUnionFrustum union = default(StereoUnionFrustum);
            bool buildUnionForCull = options.EnableSharedStereoCulling && hasCullConsumer;
            if (buildUnionForCull || (options.EnableStereoShadowReuse && hasShadowBridge))
            {
                union = StereoUnionFrustumBuilder.Build(
                    frame.LeftPose,
                    frame.LeftFrustum,
                    frame.RightPose,
                    frame.RightFrustum,
                    options.UnionFrustumSafetyMarginRadians);
                if (buildUnionForCull)
                {
                    cullSession.BeginStereoPair(
                        frame.FrameCount,
                        frame.CullingMask,
                        frame.UseOcclusionCulling,
                        union,
                        frame.ConservativeTwoEyeOcclusionProven);
                }
            }

            plannedCascadeCount = 0;
            if (options.EnableStereoShadowReuse)
            {
                if (frame.ShadowDistance > 0 && frame.CascadeCount > 0 &&
                    frame.CascadeCount <= StereoShadowCascadePlanner.MaxCascades &&
                    options.CascadeSplitRatios != null &&
                    options.CascadeSplitRatios.Length >= frame.CascadeCount)
                {
                    plannedCascadeCount = StereoShadowCascadePlanner.PlanCascades(
                        frame.LeftPose,
                        frame.LeftFrustum,
                        frame.RightPose,
                        frame.RightFrustum,
                        frame.ShadowDistance,
                        frame.CascadeCount,
                        options.CascadeSplitRatios,
                        plannedCascades);
                }
                shadowController.BeginStereoPair();
            }

            frameActive = true;
            return new SrpStereoFramePlan(chokepoint.CachedDescriptor.Kind, union, plannedCascadeCount);
        }

        public EyeScope BeginEye(
            int eyeIndex,
            object camera,
            int frameCount,
            int cullingMask,
            bool useOcclusionCulling,
            ShadowStateFingerprint shadowState,
            ISrpCullingParametersSink cullingSink = null,
            ISrpShadowCascadeSink shadowSink = null)
        {
            return BeginEyeCore(
                eyeIndex, camera, frameCount, cullingMask, useOcclusionCulling,
                shadowState, cullingSink, shadowSink, false, default(StereoCullDecision));
        }

        internal EyeScope BeginEyeWithPreacquiredCull(
            int eyeIndex,
            object camera,
            int frameCount,
            int cullingMask,
            bool useOcclusionCulling,
            ShadowStateFingerprint shadowState,
            ISrpCullingParametersSink cullingSink,
            ISrpShadowCascadeSink shadowSink,
            StereoCullDecision preacquiredCullDecision)
        {
            return BeginEyeCore(
                eyeIndex, camera, frameCount, cullingMask, useOcclusionCulling,
                shadowState, cullingSink, shadowSink, true, preacquiredCullDecision);
        }

        EyeScope BeginEyeCore(
            int eyeIndex,
            object camera,
            int frameCount,
            int cullingMask,
            bool useOcclusionCulling,
            ShadowStateFingerprint shadowState,
            ISrpCullingParametersSink cullingSink,
            ISrpShadowCascadeSink shadowSink,
            bool hasPreacquiredCullDecision,
            StereoCullDecision preacquiredCullDecision)
        {
            if (disposed) throw new ObjectDisposedException("SrpStereoPipelineCoordinator");
            if (eyeIndex != 0 && eyeIndex != 1)
                throw new ArgumentOutOfRangeException("eyeIndex");
            if (!frameActive)
                throw new InvalidOperationException("BeginStereoFrame must be called before BeginEye.");
            if (eyeActive)
                throw new InvalidOperationException("Nested stereo eye scope is not supported.");

            chokepoint.PollPipelineChange();
            if (disposed) return default;
            bool pipelineSwapped = chokepoint.PipelineChangeCount != framePipelineChangeSnapshot;
            if (pipelineSwapped)
                cullSession.Invalidate();

            beginningEye = eyeActive = true;
            long gen = ++eyeScopeGeneration;
            activeEyeIndex = eyeIndex;
            activeEyeCamera = camera;
            eyeCameraBegins = 0;
            eyeCameraEnds = 0;
            eyeFrameBegins = false;
            hasShadowEyeScope = false;
            hasPostFxScope = false;
            activeCullingSink = null;
            activeShadowSink = null;

            try
            {
                bool invokedCallbacks = false;

                // 1. Shared stereo culling decision
                if (!options.EnableSharedStereoCulling)
                {
                    activeCullDecision = new StereoCullDecision(StereoCullAction.FallbackPerEyeCull, 0, "shared_culling_disabled");
                }
                else if (pipelineSwapped)
                {
                    activeCullDecision = new StereoCullDecision(StereoCullAction.FallbackPerEyeCull, 0, "pipeline_swapped_mid_frame");
                }
                else if (hasPreacquiredCullDecision && eyeIndex == 1)
                {
                    activeCullDecision = preacquiredCullDecision;
                }
                else
                {
                    activeCullDecision = cullSession.AcquireForEye(eyeIndex, frameCount, cullingMask, useOcclusionCulling);
                    if (activeCullDecision.Action == StereoCullAction.ExecuteUnionCull && cullingSink != null)
                    {
                        invokedCallbacks = true;
                        ApplyUnionFrustumToSink(cullSession.ActiveUnion, cullingSink);
                    }
                }

                // 2. Stereo shadow-pass reuse decision
                if (!options.EnableStereoShadowReuse)
                {
                    activeShadowDecision = new ShadowEyeDecision(ShadowEyeAction.FallbackRenderPerEye, 0, "shadow_reuse_disabled");
                }
                else if (pipelineSwapped)
                {
                    activeShadowDecision = new ShadowEyeDecision(ShadowEyeAction.FallbackRenderPerEye, 0, "pipeline_swapped_mid_frame");
                }
                else
                {
                    activeShadowEyeScope = shadowController.BeginEye(eyeIndex, shadowState);
                    hasShadowEyeScope = true;
                    activeShadowDecision = activeShadowEyeScope.Decision;
                    if (activeShadowDecision.Action == ShadowEyeAction.RenderAndCapture &&
                        shadowSink != null && plannedCascadeCount > 0)
                    {
                        invokedCallbacks = true;
                        ApplyUnionCascadesToSink(shadowSink);
                    }
                }

                // 3. Reversible VR-breaking Post-FX neutralization
                if (options.EnablePostFxNeutralization && postFx != null)
                {
                    invokedCallbacks = true;
                    activePostFxScope = postFx.BeginScope();
                    hasPostFxScope = true;
                }

                if (disposed) return default;
                if (invokedCallbacks) chokepoint.PollPipelineChange();
                if (!pipelineSwapped && chokepoint.PipelineChangeCount != framePipelineChangeSnapshot)
                {
                    // A game setter may have replaced the pipeline during setup. Neither
                    // renderer can consume captures made for the previous pipeline.
                    pipelineSwapped = true;
                    cullSession.RevertRightEyeReuse();
                    cullSession.Invalidate();
                    shadowController.RevertRightEyeReuse();
                    activeCullDecision = new StereoCullDecision(StereoCullAction.FallbackPerEyeCull, 0, "pipeline_swapped_mid_frame");
                    activeShadowDecision = new ShadowEyeDecision(ShadowEyeAction.FallbackRenderPerEye, 0, "pipeline_swapped_mid_frame");
                }

                return new EyeScope(
                    this,
                    gen,
                    chokepoint.CachedDescriptor.Kind,
                    activeCullDecision,
                    activeShadowDecision,
                    pipelineSwapped);
            }
            catch (Exception primary)
            {
                Exception cleanup = EndEyeCore();
                if (cleanup != null)
                {
                    throw new PostFxScopeException(
                        "SrpStereoPipelineCoordinator BeginEye failed and reverse cleanup also threw.",
                        primary,
                        cleanup);
                }
                throw;
            }
            finally
            {
                beginningEye = false;
                if (disposed) Release();
            }
        }

        public ulong CommitLeftEyeUnionCull()
        {
            if (!frameActive || !eyeActive || activeEyeIndex != 0 ||
                activeCullDecision.Action != StereoCullAction.ExecuteUnionCull)
                throw new InvalidOperationException("CommitLeftEyeUnionCull requires an active Left eye executing a union cull.");
            return cullSession.CommitLeftEyeCull();
        }

        public ulong CommitLeftEyeShadowCapture()
        {
            if (!frameActive || !eyeActive || activeEyeIndex != 0 || !hasShadowEyeScope ||
                activeShadowDecision.Action != ShadowEyeAction.RenderAndCapture)
                throw new InvalidOperationException("CommitLeftEyeShadowCapture requires an active Left eye authorized for RenderAndCapture.");
            return shadowController.CommitLeftEyeShadowCapture();
        }

        public void EndStereoFrame()
        {
            if (eyeActive)
                throw new InvalidOperationException("Cannot end stereo frame while an eye scope is active.");
            if (!frameActive) return;
            frameActive = false;
            plannedCascadeCount = 0;
            cullSession.EndStereoPair();
            if (options.EnableStereoShadowReuse)
                shadowController.EndStereoPair();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            // A setter can retire the host before its reversible scope is returned.
            // Let BeginEye finish publishing that scope before releasing it.
            if (!beginningEye) Release();
        }

        void Release()
        {
            try
            {
                if (eyeActive) EndEyeCore();
            }
            finally
            {
                if (frameActive)
                {
                    frameActive = false;
                    cullSession.Invalidate();
                    if (options.EnableStereoShadowReuse)
                    {
                        try { shadowController.EndStereoPair(); }
                        catch { }
                    }
                }
                chokepoint.Dispose();
            }
        }

        void EndEyeFromDispose(long generation)
        {
            if (!eyeActive || generation != eyeScopeGeneration)
                return;
            Exception cleanup = EndEyeCore();
            if (cleanup != null)
                throw cleanup;
        }

        // Strict reverse acquisition order cleanup:
        //  1. PostFxNeutralizer.Scope.Dispose()
        //  2. ISrpShadowCascadeSink.Restore()
        //  3. StereoShadowPassController.EyeScope.Dispose()
        //  4. ISrpCullingParametersSink.Restore()
        // Keeps eyeActive = true throughout so re-entrant callbacks cannot corrupt state.
        Exception EndEyeCore()
        {
            if (!eyeActive || endingEye) return null;
            endingEye = true;
            Exception firstCleanup = null;

            try
            {
                // A failed pipeline probe must not skip any outstanding restores.
                try { chokepoint.PollPipelineChange(); }
                catch (Exception ex) { firstCleanup = ex; }
                bool pipelineChanged = chokepoint.PipelineChangeCount != framePipelineChangeSnapshot;
                bool frameFallbackOnly = eyeFrameBegins && eyeCameraBegins == 0;
                lastEyeSummary = new SrpEyeExecutionSummary(
                    activeEyeIndex,
                    chokepoint.CachedDescriptor.Kind,
                    activeCullDecision.Action,
                    activeCullDecision.CullToken,
                    activeCullDecision.FallbackReason,
                    activeShadowDecision.Action,
                    activeShadowDecision.ShadowMapToken,
                    activeShadowDecision.FallbackReason,
                    eyeCameraBegins,
                    eyeCameraEnds,
                    frameFallbackOnly,
                    pipelineChanged);

                if (hasPostFxScope)
                {
                    hasPostFxScope = false;
                    try { activePostFxScope.Dispose(); }
                    catch (Exception ex) { if (firstCleanup == null) firstCleanup = ex; }
                }

                if (activeShadowSink != null)
                {
                    var sink = activeShadowSink;
                    activeShadowSink = null;
                    try { sink.Restore(); }
                    catch (Exception ex) { if (firstCleanup == null) firstCleanup = ex; }
                }

                if (hasShadowEyeScope)
                {
                    hasShadowEyeScope = false;
                    try { activeShadowEyeScope.Dispose(); }
                    catch (Exception ex) { if (firstCleanup == null) firstCleanup = ex; }
                }

                if (activeCullingSink != null)
                {
                    var sink = activeCullingSink;
                    activeCullingSink = null;
                    try { sink.Restore(); }
                    catch (Exception ex) { if (firstCleanup == null) firstCleanup = ex; }
                }
            }
            finally
            {
                activeEyeCamera = null;
                activeEyeIndex = -1;
                endingEye = false;
                eyeActive = false;
            }

            return firstCleanup;
        }

        void ApplyUnionFrustumToSink(StereoUnionFrustum union, ISrpCullingParametersSink sink)
        {
            sink.BeginUpdate();
            activeCullingSink = sink;
            sink.SetCullingPlaneCount(6);
            for (int i = 0; i < 6; ++i)
                sink.SetCullingPlane(i, union.GetPlane(i));
            union.WriteCullingMatrix(scratchCull16, scratchView16, scratchProj16);
            sink.SetCullingMatrix(scratchCull16);
        }

        void ApplyUnionCascadesToSink(ISrpShadowCascadeSink sink)
        {
            sink.BeginUpdate();
            activeShadowSink = sink;
            sink.SetCascadeCount(plannedCascadeCount);
            for (int i = 0; i < plannedCascadeCount; ++i)
                sink.SetCascade(i, plannedCascades[i]);
        }

        void OnChokepointEvent(SrpDispatchEvent evt)
        {
            if (!eyeActive) return;
            if (evt.Stage == SrpRenderStage.FrameBegin)
            {
                eyeFrameBegins = true;
                return;
            }
            if (activeEyeCamera != null && !ReferenceEquals(evt.Camera, activeEyeCamera))
                return;
            if (evt.Stage == SrpRenderStage.CameraBegin)
                ++eyeCameraBegins;
            else if (evt.Stage == SrpRenderStage.CameraEnd)
                ++eyeCameraEnds;
        }
    }
}
