using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace Ugevr
{
    // Bridge that expands a single-camera Render(ScriptableRenderContext, Camera[]|List<Camera>)
    // invocation for Eye 0 into [eye0, eye1] inside the SAME live ScriptableRenderContext.
    // Strictly opt-in, one-shot per arm, fail-closed, and 0 B steady-state allocation.
    public interface ISrpSingleContextStereoBridge
    {
        bool IsValid { get; }
        RenderPipelineKind PipelineKind { get; }
        bool UsesCameraList { get; }
        bool IsArmed { get; }
        bool IsExpanding { get; }
        bool LastRenderExpanded { get; }
        bool LastRenderFaulted { get; }
        long PairsExpanded { get; }
        long PairsCompleted { get; }
        long Fallbacks { get; }

        bool Arm(Camera eye0, Camera eye1);
        void Disarm();
        void RecordPairCompleted();
        void RecordFallback();
    }

    // Internal notification seam implemented by HdrpCullResultsBridge so HDRP's two-phase
    // Render loop (TryCull(eye0) -> TryCull(eye1) -> Execute(eye0) -> Execute(eye1))
    // can commit Eye 0's live CullingResults and bind Eye 1 immediately after TryCull(eye0)
    // and BEFORE TryCull(eye1) executes.
    internal interface ISrpSingleContextCullNotifier
    {
        long CullCallsSkipped { get; }
        long LeftCullCount { get; }
        long RightCullCount { get; }
        void SetLeftEyeRecordedCallback(Action callback);
        void AuthorizeCameras(Camera left, Camera right, bool disableOcclusion);
        void ClearAuthorizedCameras();
        void OnCameraBegin(Camera camera);
        void OnCameraEnd();
    }

    // REA-verified Harmony Prefix + Finalizer bridge on:
    //   - UniversalRenderPipeline.Render(ScriptableRenderContext, Camera[])        (URP 7)
    //   - UniversalRenderPipeline.Render(ScriptableRenderContext, List<Camera>)    (URP 12-17)
    //   - HDRenderPipeline.Render(ScriptableRenderContext, Camera[])               (HDRP 7)
    //   - HDRenderPipeline.Render(ScriptableRenderContext, List<Camera>)           (HDRP 14)
    //
    // When armed for (eye0, eye1) on the exact active pipeline asset and outer render depth 0,
    // replaces a single-camera [eye0] argument with a preallocated 2-element [eye0, eye1]
    // container (0 B steady-state) so both eyes execute inside ONE live ScriptableRenderContext.
    public sealed class SrpSingleContextStereoBridge : ISrpSingleContextStereoBridge, IDisposable
    {
        static SrpSingleContextStereoBridge activeInstance;

        readonly RenderPipelineKind pipelineKind;
        readonly object pipelineAsset;
        readonly SrpHookSet hooks;
        readonly bool usesCameraList;

        // Preallocated containers reused across frames for 0 B steady-state allocations.
        readonly Camera[] expandedArray = new Camera[2];
        readonly List<Camera> expandedList = new List<Camera>(2);

        Camera armedEye0;
        Camera armedEye1;
        bool armed;
        int renderDepth;
        bool expandingCurrentRender;
        bool lastRenderExpanded;
        bool lastRenderFaulted;
        bool ready;
        bool disposed;

        long pairsExpanded;
        long pairsCompleted;
        long fallbacks;

        public bool IsValid => !disposed && ready && ReferenceEquals(activeInstance, this);
        public RenderPipelineKind PipelineKind => pipelineKind;
        public bool UsesCameraList => usesCameraList;
        public bool IsArmed => IsValid && armed;
        public bool IsExpanding => IsValid && expandingCurrentRender;
        public bool LastRenderExpanded => lastRenderExpanded;
        public bool LastRenderFaulted => lastRenderFaulted;
        public long PairsExpanded => pairsExpanded;
        public long PairsCompleted => pairsCompleted;
        public long Fallbacks => fallbacks;

        public static SrpSingleContextStereoBridge TryInstall(
            object pipelineAsset,
            Action<string> logWarning = null,
            Type pipelineTypeOverride = null,
            Type scriptableRenderContextTypeOverride = null)
        {
            return TryInstallInternal(
                pipelineAsset,
                logWarning,
                null,
                pipelineTypeOverride,
                scriptableRenderContextTypeOverride);
        }

        internal static SrpSingleContextStereoBridge TryInstallInternal(
            object pipelineAsset,
            Action<string> logWarning = null,
            ISrpHookBackend hookBackendOverride = null,
            Type pipelineTypeOverride = null,
            Type scriptableRenderContextTypeOverride = null)
        {
            if (pipelineAsset == null) return null;
            if (activeInstance != null)
            {
                if (logWarning != null)
                    logWarning("SRP single-context stereo bridge already installed; refusing duplicate install.");
                return null;
            }

            var kind = SrpPipelineClassifier.ClassifyAsset(pipelineAsset);
            if (kind != RenderPipelineKind.Universal && kind != RenderPipelineKind.HighDefinition)
                return null;

            try
            {
                var asm = pipelineAsset.GetType().Assembly;
                Type pipelineType = pipelineTypeOverride ??
                    (kind == RenderPipelineKind.Universal
                        ? asm.GetType("UnityEngine.Rendering.Universal.UniversalRenderPipeline", false)
                        : asm.GetType("UnityEngine.Rendering.HighDefinition.HDRenderPipeline", false));
                if (pipelineType == null) return null;

                var coreAsm = typeof(Camera).Assembly;
                Type contextType = scriptableRenderContextTypeOverride ??
                    coreAsm.GetType("UnityEngine.Rendering.ScriptableRenderContext", false) ??
                    Type.GetType("UnityEngine.Rendering.ScriptableRenderContext, UnityEngine.CoreModule", false);
                if (contextType == null || !contextType.IsValueType)
                    return null;

                var renderMethod = SrpCullHook.FindRenderMethod(pipelineType, contextType);
                if (renderMethod == null)
                    return null;

                var ps = renderMethod.GetParameters();
                if (ps.Length != 2) return null;
                bool isList = ps[1].ParameterType != typeof(Camera[]);
                if (isList && (!ps[1].ParameterType.IsGenericType ||
                    ps[1].ParameterType.GetGenericTypeDefinition() != typeof(List<>) ||
                    ps[1].ParameterType.GetGenericArguments()[0] != typeof(Camera)))
                    return null;

                var bridge = new SrpSingleContextStereoBridge(
                    kind,
                    pipelineAsset,
                    hookBackendOverride,
                    renderMethod,
                    isList);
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
                    logWarning("SRP single-context stereo bridge failed closed during install: " + ex.Message);
                return null;
            }
        }

        SrpSingleContextStereoBridge(
            RenderPipelineKind pipelineKind,
            object pipelineAsset,
            ISrpHookBackend hookBackendOverride,
            MethodInfo renderMethod,
            bool usesCameraList)
        {
            this.pipelineKind = pipelineKind;
            this.pipelineAsset = pipelineAsset;
            this.usesCameraList = usesCameraList;
            hooks = new SrpHookSet(hookBackendOverride, pipelineKind == RenderPipelineKind.Universal ? "urp.singlectx" : "hdrp.singlectx");
            activeInstance = this;

            try
            {
                const BindingFlags statNonPub = BindingFlags.Static | BindingFlags.NonPublic;
                var prefix = typeof(SrpSingleContextStereoBridge).GetMethod(
                    usesCameraList ? nameof(BeforeRenderList) : nameof(BeforeRenderArray), statNonPub);
                var finalizer = typeof(SrpSingleContextStereoBridge).GetMethod(
                    nameof(AfterRender), statNonPub);
                if (prefix == null || finalizer == null)
                    return;

                hooks.Patch(renderMethod, prefix: prefix, finalizer: finalizer);
                ready = true;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public bool Arm(Camera eye0, Camera eye1)
        {
            if (!IsValid || armed || renderDepth != 0 ||
                eye0 == null || eye1 == null || ReferenceEquals(eye0, eye1))
                return false;
            if (!UnityPipelineAccess.IsCurrent(pipelineAsset))
                return false;

            armedEye0 = eye0;
            armedEye1 = eye1;
            armed = true;
            expandingCurrentRender = false;
            lastRenderExpanded = false;
            lastRenderFaulted = false;
            return true;
        }

        public void Disarm()
        {
            armed = false;
            armedEye0 = null;
            armedEye1 = null;
            if (renderDepth == 0)
            {
                expandingCurrentRender = false;
                expandedArray[0] = null;
                expandedArray[1] = null;
                expandedList.Clear();
            }
        }

        public void RecordPairCompleted()
        {
            if (!disposed) ++pairsCompleted;
        }

        public void RecordFallback()
        {
            if (!disposed) ++fallbacks;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            ready = false;
            renderDepth = 0;
            Disarm();
            hooks?.Dispose();
            if (ReferenceEquals(activeInstance, this))
                activeInstance = null;
        }

        static void BeforeRenderArray(ref Camera[] __1)
        {
            var inst = activeInstance;
            if (inst == null || !inst.IsValid) return;

            int depth = inst.renderDepth++;
            if (depth != 0) return;

            inst.expandingCurrentRender = false;
            inst.lastRenderExpanded = false;
            inst.lastRenderFaulted = false;

            if (!inst.armed || __1 == null || __1.Length != 1 ||
                !ReferenceEquals(__1[0], inst.armedEye0) ||
                inst.armedEye1 == null || ReferenceEquals(inst.armedEye0, inst.armedEye1) ||
                !UnityPipelineAccess.IsCurrent(inst.pipelineAsset))
                return;

            inst.expandedArray[0] = inst.armedEye0;
            inst.expandedArray[1] = inst.armedEye1;
            __1 = inst.expandedArray;
            inst.armed = false;
            inst.expandingCurrentRender = true;
            inst.lastRenderExpanded = true;
            ++inst.pairsExpanded;
        }

        static void BeforeRenderList(ref List<Camera> __1)
        {
            var inst = activeInstance;
            if (inst == null || !inst.IsValid) return;

            int depth = inst.renderDepth++;
            if (depth != 0) return;

            inst.expandingCurrentRender = false;
            inst.lastRenderExpanded = false;
            inst.lastRenderFaulted = false;

            if (!inst.armed || __1 == null || __1.Count != 1 ||
                !ReferenceEquals(__1[0], inst.armedEye0) ||
                inst.armedEye1 == null || ReferenceEquals(inst.armedEye0, inst.armedEye1) ||
                !UnityPipelineAccess.IsCurrent(inst.pipelineAsset))
                return;

            inst.expandedList.Clear();
            inst.expandedList.Add(inst.armedEye0);
            inst.expandedList.Add(inst.armedEye1);
            __1 = inst.expandedList;
            inst.armed = false;
            inst.expandingCurrentRender = true;
            inst.lastRenderExpanded = true;
            ++inst.pairsExpanded;
        }

        static Exception AfterRender(Exception __exception)
        {
            var inst = activeInstance;
            if (inst == null) return __exception;

            if (inst.renderDepth > 0 && --inst.renderDepth == 0)
            {
                if (__exception != null && inst.expandingCurrentRender)
                {
                    inst.lastRenderFaulted = true;
                    ++inst.fallbacks;
                }
                inst.expandingCurrentRender = false;
                inst.armed = false;
                inst.armedEye0 = null;
                inst.armedEye1 = null;
                inst.expandedArray[0] = null;
                inst.expandedArray[1] = null;
                inst.expandedList.Clear();
            }
            return __exception;
        }
    }

    // Reusable, zero-allocation orchestrator for executing both eyes inside a single
    // ScriptableRenderContext across BOTH:
    //   - Sequential URP: Begin(eye0) -> Cull(eye0) -> Shadows(eye0) -> Draw(eye0) -> End(eye0)
    //                     -> Begin(eye1) -> [Cull skipped] -> [Shadows skipped] -> Draw(eye1) -> End(eye1)
    //   - Two-phase HDRP: Phase 1: TryCull(eye0) -> [OnLeftEyeCulled prebinds eye1 cull] -> TryCull(eye1) [skipped]
    //                     Phase 2: Execute(eye0) -> End(eye0) -> [commit shadows & arm eye1] -> Execute(eye1) -> End(eye1)
    public sealed class SrpSingleContextEyeSession : IDisposable
    {
        readonly SrpEventPair cameraEvents;
        readonly Action leftEyeCulledHandler;

        // Per-pair transient state (zero heap allocations; always cleared in finally).
        ISrpSingleContextStereoBridge activeBridge;
        SrpCoordinatorRuntimeHost activeHost;
        ISrpSingleContextCullNotifier activeCullNotifier;
        Camera activeEye0;
        Camera activeEye1;
        Camera predictedEye0, predictedEye1;
        RenderTexture eye0ExpectedTarget;
        RenderTexture eye1ExpectedTarget;
        float eye0ExpectedNear, eye0ExpectedFar;
        float eye1ExpectedNear, eye1ExpectedFar;
        Matrix4x4 eye0ExpectedView, eye0ExpectedProj;
        Matrix4x4 eye1ExpectedView, eye1ExpectedProj;
        Rect eye0ExpectedRect, eye1ExpectedRect;
        object expectedPipeline;
        int activeFrameCount;
        float activeShadowDistance;
        int activeCascadeCount;
        bool activeShadowsEnabled;
        bool activeDisableOcclusion;
        bool activeTwoPhase;
        Action<int, Camera> activeOnEyeBegin;
        Action activeOnEye0End;
        Action activeOnEye1Begin;
        Action activeOnEye1End;

        SrpCoordinatorRuntimeHost.EyeLease eye0Lease;
        SrpCoordinatorRuntimeHost.EyeLease eye1Lease;
        bool eye0PeripheralsClosed;
        bool eye1PeripheralsOpened;
        bool eye1PeripheralsClosed;
        bool sawEye0Begin;
        bool sawEye0End;
        bool sawEye1Begin;
        bool sawEye1End;
        bool transitionedToEye1;
        bool transitionFaulted;
        bool disposed;

        public bool IsValid => !disposed && cameraEvents != null;
        public bool SawEye0Begin => sawEye0Begin;
        public bool SawEye0End => sawEye0End;
        public bool SawEye1Begin => sawEye1Begin;
        public bool SawEye1End => sawEye1End;
        public bool TransitionedToEye1 => transitionedToEye1;

        public static SrpSingleContextEyeSession TryCreate(Type renderPipelineManagerTypeOverride = null)
        {
            var session = new SrpSingleContextEyeSession(renderPipelineManagerTypeOverride);
            return session.IsValid ? session : null;
        }

        SrpSingleContextEyeSession(Type renderPipelineManagerTypeOverride)
        {
            renderLeft = RenderLeft;
            beginLeft = BeginLeft;
            beginRight = BeginRight;
            endDraw = EndDraw;
            observe = Observe;
            leftEyeCulledHandler = OnLeftEyeCulled;
            cameraEvents = SrpCameraPass.BindCameraEvents(
                renderPipelineManagerTypeOverride,
                HandleCameraBegin,
                HandleCameraEnd,
                false);
        }

        // Borrowed, URP and private HDRP cameras share one synchronous feature
        // lifetime. HDRP begins both cameras before the first draw completes.
        readonly Action renderLeft, beginLeft, beginRight, endDraw;
        readonly Action<int, Camera> observe;
        StereoDrawFeatures leftFeatures, rightFeatures;
        StereoDrawFeatures.Scope draw;
        Matrix4x4 leftProjection, rightProjection;
        RenderTexture leftTarget, rightTarget;
        EyeView sample;

        internal SrpSingleContextOutcome ExecuteCameras(StereoFrameExecutor frame, ISrpSingleContextStereoBridge bridge,
            Camera left, Camera right, ref SrpEyeView leftView, ref SrpEyeView rightView,
            D3D11VrsCamera vrs, EyeView evidence = null, bool privateLeft = false,
            Camera predictedLeft = null, Camera predictedRight = null)
        {
            if (activeBridge != null) return SrpSingleContextOutcome.NotAttempted;
            leftTarget = leftView.Target;
            rightTarget = rightView.Target;
            leftFeatures = new StereoDrawFeatures(leftView.Mask, vrs);
            rightFeatures = new StereoDrawFeatures(rightView.Mask, vrs);
            leftProjection = leftView.Projection;
            rightProjection = rightView.Projection;
            sample = evidence;
            try
            {
                bool shadows = frame.UseShadows;
                var result = Execute(frame.Host, bridge, left, right, Time.frameCount,
                    shadows ? QualitySettings.shadowDistance : 0, shadows ? QualitySettings.shadowCascades : 0,
                    shadows && QualitySettings.shadows != ShadowQuality.Disable, !privateLeft && frame.DisableOcclusion,
                    renderLeft, evidence == null ? null : observe, endDraw, beginRight, endDraw, beginLeft,
                    predictedLeft, predictedRight);
                if (result == SrpSingleContextOutcome.CompletedBothEyes &&
                    (!right || right.enabled || !rightTarget || right.targetTexture != rightTarget || !rightTarget.IsCreated()))
                    return SrpSingleContextOutcome.FailedMidPair;
                if ((result == SrpSingleContextOutcome.CompletedBothEyes || result == SrpSingleContextOutcome.LeftEyeOnlyFallback) &&
                    (!left || (privateLeft && left.enabled) || !leftTarget || left.targetTexture != leftTarget || !leftTarget.IsCreated()))
                    return SrpSingleContextOutcome.FailedMidPair;
                return result;
            }
            finally
            {
                try { EndDraw(); } catch { }
                leftTarget = rightTarget = null;
                leftFeatures = rightFeatures = default;
                sample = null;
            }
        }

        void RenderLeft() => activeEye0.Render();
        void BeginLeft() => draw = leftFeatures.Begin(activeEye0, leftTarget, 0, leftProjection,
            ignoredSibling: activeTwoPhase ? activeEye1 : null);
        void BeginRight() => draw = rightFeatures.Begin(activeEye1, rightTarget, 1, rightProjection,
            alreadyBegun: activeTwoPhase);
        void EndDraw()
        {
            var previous = draw;
            draw = default;
            previous.Dispose();
        }

        void Observe(int index, Camera camera)
        {
            sample.Eye = index;
            if (activeTwoPhase) sample.RecordEye(camera);
            else sample.Observe(camera);
        }

        public SrpSingleContextOutcome Execute(
            SrpCoordinatorRuntimeHost host,
            ISrpSingleContextStereoBridge bridge,
            Camera eye0,
            Camera eye1,
            int frameCount,
            float shadowDistance,
            int cascadeCount,
            bool shadowsEnabled,
            bool disableOcclusion,
            Action renderEye0,
            Action<int, Camera> onEyeBegin = null,
            Action onEye0End = null,
            Action onEye1Begin = null,
            Action onEye1End = null,
            Action onBeforeArmEye0 = null,
            Camera predictedLeft = null, Camera predictedRight = null)
        {
            if (disposed || cameraEvents == null || host == null || !host.Active ||
                bridge == null || !bridge.IsValid ||
                eye0 == null || eye1 == null || ReferenceEquals(eye0, eye1) || renderEye0 == null)
                return SrpSingleContextOutcome.NotAttempted;

            // Require an active cull notifier to prove per-eye execution (never rely on
            // Begin/EndCameraRendering callbacks alone without cull interception).
            var cullNotifier = host.SingleContextCullNotifier;
            if (cullNotifier == null)
                return SrpSingleContextOutcome.NotAttempted;

            if (activeBridge != null)
                return SrpSingleContextOutcome.NotAttempted;

            activeBridge = bridge;
            activeHost = host;
            activeCullNotifier = cullNotifier;
            activeEye0 = eye0;
            activeEye1 = eye1;
            predictedEye0 = predictedLeft;
            predictedEye1 = predictedRight;
            activeFrameCount = frameCount;
            activeShadowDistance = shadowDistance;
            activeCascadeCount = cascadeCount;
            activeShadowsEnabled = shadowsEnabled;
            activeDisableOcclusion = disableOcclusion;
            activeTwoPhase = bridge.PipelineKind == RenderPipelineKind.HighDefinition;
            activeOnEyeBegin = onEyeBegin;
            activeOnEye0End = onEye0End;
            activeOnEye1Begin = onEye1Begin;
            activeOnEye1End = onEye1End;

            eye0Lease = default(SrpCoordinatorRuntimeHost.EyeLease);
            eye1Lease = default(SrpCoordinatorRuntimeHost.EyeLease);
            eye0PeripheralsClosed = false;
            eye1PeripheralsOpened = false;
            eye1PeripheralsClosed = false;
            sawEye0Begin = false;
            sawEye0End = false;
            sawEye1Begin = false;
            sawEye1End = false;
            transitionedToEye1 = false;
            transitionFaulted = false;

            bool armed = false;
            bool attached = false;
            long cullSkipsBefore = 0;
            bool reconcileCullHit = false;
            try
            {
                expectedPipeline = UnityPipelineAccess.GetPipeline != null ? UnityPipelineAccess.GetPipeline() : null;
                if (!bridge.Arm(eye0, eye1))
                    return SrpSingleContextOutcome.NotArmed;
                armed = true;

                eye0Lease = host.BeginEye(
                    0, eye0, frameCount, shadowDistance, cascadeCount,
                    0UL, shadowsEnabled, disableOcclusion);

                onBeforeArmEye0?.Invoke();

                // Snapshot expected render-time invariants for both eyes right before
                // rendering begins (matching SrpCameraPass callback-time validation).
                eye0ExpectedTarget = eye0.targetTexture;
                eye0ExpectedNear = eye0.nearClipPlane;
                eye0ExpectedFar = eye0.farClipPlane;
                eye0ExpectedView = eye0.worldToCameraMatrix;
                eye0ExpectedProj = eye0.projectionMatrix;
                eye0ExpectedRect = eye0.rect;
                eye1ExpectedTarget = eye1.targetTexture;
                eye1ExpectedNear = eye1.nearClipPlane;
                eye1ExpectedFar = eye1.farClipPlane;
                eye1ExpectedView = eye1.worldToCameraMatrix;
                eye1ExpectedProj = eye1.projectionMatrix;
                eye1ExpectedRect = eye1.rect;
                expectedPipeline = UnityPipelineAccess.GetPipeline != null ? UnityPipelineAccess.GetPipeline() : null;
                if (!ReferenceEquals(predictedLeft, null) &&
                    (!MatchesExpectedEye(eye0, eye0ExpectedTarget, eye0ExpectedNear, eye0ExpectedFar,
                        eye0ExpectedView, eye0ExpectedProj, eye0ExpectedRect) ||
                     !MatchesExpectedEye(eye1, eye1ExpectedTarget, eye1ExpectedNear, eye1ExpectedFar,
                        eye1ExpectedView, eye1ExpectedProj, eye1ExpectedRect)))
                    return SrpSingleContextOutcome.FailedMidPair;

                cullSkipsBefore = activeCullNotifier.CullCallsSkipped;
                reconcileCullHit = true;
                long leftCullBefore = activeCullNotifier.LeftCullCount;
                long rightCullBefore = activeCullNotifier.RightCullCount;
                activeCullNotifier.AuthorizeCameras(eye0, eye1, disableOcclusion);
                if (activeTwoPhase)
                    activeCullNotifier.SetLeftEyeRecordedCallback(leftEyeCulledHandler);

                cameraEvents.Attach();
                attached = true;

                renderEye0();

                if (!bridge.LastRenderExpanded)
                {
                    CloseEye0PeripheralsSafe();
                    bool leftCullVerified = activeCullNotifier.LeftCullCount > leftCullBefore;
                    bool leftStateIntact = MatchesExpectedEye(
                        eye0, eye0ExpectedTarget, eye0ExpectedNear, eye0ExpectedFar,
                        eye0ExpectedView, eye0ExpectedProj, eye0ExpectedRect);
                    bool leftRendered = sawEye0Begin && sawEye0End && leftCullVerified && leftStateIntact &&
                        !transitionFaulted && !bridge.LastRenderFaulted;
                    if (eye0Lease.Active)
                    {
                        if (leftRendered)
                            eye0Lease.CommitLeftEyeIfAuthorized();
                        eye0Lease.Dispose();
                        eye0Lease = default(SrpCoordinatorRuntimeHost.EyeLease);
                    }
                    bridge.RecordFallback();
                    return leftRendered
                        ? SrpSingleContextOutcome.LeftEyeOnlyFallback
                        : SrpSingleContextOutcome.FailedMidPair;
                }

                // Ensure Eye 1 peripherals and lease are cleanly closed even if EndCameraRendering(eye1) was missed.
                CloseEye1PeripheralsSafe();
                if (eye1Lease.Active)
                {
                    eye1Lease.Dispose();
                    eye1Lease = default(SrpCoordinatorRuntimeHost.EyeLease);
                }

                // If right-eye reuse was bound optimistically but subsequently disarmed (e.g. procedural probe
                // or post-bind Eye 1 mutation), revert the unconsumed SharedCullHits increment so telemetry stays exact.
                bool rightCullSkipped = activeCullNotifier.CullCallsSkipped > cullSkipsBefore;
                reconcileCullHit = false;
                if (!rightCullSkipped)
                    host.RevertUnconsumedRightEyeCullHit();

                bool eye1BeginVerified = sawEye1Begin;
                bool leftCullDone = activeCullNotifier.LeftCullCount > leftCullBefore;
                bool rightCullDone = activeCullNotifier.RightCullCount > rightCullBefore;
                bool eyesIntact =
                    MatchesExpectedEye(eye0, eye0ExpectedTarget, eye0ExpectedNear, eye0ExpectedFar,
                        eye0ExpectedView, eye0ExpectedProj, eye0ExpectedRect) &&
                    MatchesExpectedEye(eye1, eye1ExpectedTarget, eye1ExpectedNear, eye1ExpectedFar,
                        eye1ExpectedView, eye1ExpectedProj, eye1ExpectedRect);
                if (!transitionFaulted && sawEye0Begin && sawEye0End && leftCullDone &&
                    transitionedToEye1 && eye1BeginVerified && sawEye1End && rightCullDone &&
                    eyesIntact && !bridge.LastRenderFaulted)
                {
                    bridge.RecordPairCompleted();
                    return SrpSingleContextOutcome.CompletedBothEyes;
                }

                bridge.RecordFallback();
                return SrpSingleContextOutcome.FailedMidPair;
            }
            catch
            {
                if (armed && !bridge.LastRenderFaulted)
                    bridge.RecordFallback();
                throw;
            }
            finally
            {
                if (attached)
                {
                    try { cameraEvents.Dispose(); } catch { }
                }
                if (reconcileCullHit && activeCullNotifier != null && activeHost != null &&
                    activeCullNotifier.CullCallsSkipped == cullSkipsBefore)
                {
                    try { activeHost.RevertUnconsumedRightEyeCullHit(); } catch { }
                }
                if (activeCullNotifier != null)
                {
                    try { activeCullNotifier.SetLeftEyeRecordedCallback(null); } catch { }
                    try { activeCullNotifier.ClearAuthorizedCameras(); } catch { }
                }
                if (armed)
                {
                    try { bridge.Disarm(); } catch { }
                }
                CloseEye1PeripheralsSafe();
                if (eye1Lease.Active)
                {
                    try { eye1Lease.Dispose(); } catch { }
                    eye1Lease = default(SrpCoordinatorRuntimeHost.EyeLease);
                }
                CloseEye0PeripheralsSafe();
                if (eye0Lease.Active)
                {
                    try { eye0Lease.Dispose(); } catch { }
                    eye0Lease = default(SrpCoordinatorRuntimeHost.EyeLease);
                }

                activeBridge = null;
                activeHost = null;
                activeCullNotifier = null;
                activeEye0 = null;
                activeEye1 = null;
                predictedEye0 = predictedEye1 = null;
                eye0ExpectedTarget = null;
                eye1ExpectedTarget = null;
                expectedPipeline = null;
                activeOnEyeBegin = null;
                activeOnEye0End = null;
                activeOnEye1Begin = null;
                activeOnEye1End = null;
            }
        }

        void OnLeftEyeCulled()
        {
            // Called synchronously inside HDRP Phase 1 right after TryCull(eye0) records
            // Eye 0's live HDCullingResults and BEFORE TryCull(eye1) executes.
            try
            {
                var host = activeHost;
                var bridge = activeBridge;
                var eye1 = activeEye1;
                if (host == null || bridge == null || !bridge.IsExpanding || eye1 == null)
                    return;
                if (transitionFaulted || !sawEye0Begin || sawEye1Begin ||
                    !MatchesExpectedEye(activeEye0, eye0ExpectedTarget, eye0ExpectedNear, eye0ExpectedFar,
                        eye0ExpectedView, eye0ExpectedProj, eye0ExpectedRect) ||
                    !MatchesExpectedEye(eye1, eye1ExpectedTarget, eye1ExpectedNear, eye1ExpectedFar,
                        eye1ExpectedView, eye1ExpectedProj, eye1ExpectedRect))
                {
                    transitionFaulted = true;
                    return;
                }
                host.TryCommitAndBindSingleContextRightEyeCull(eye1, activeFrameCount, activeDisableOcclusion);
            }
            catch
            {
                // Fail closed: leave Eye 1 to run native TryCull(eye1).
            }
        }

        bool MatchesExpectedEye(Camera camera, RenderTexture expectedTarget, float expectedNear, float expectedFar,
            Matrix4x4 expectedView, Matrix4x4 expectedProj, Rect expectedRect)
        {
            if (camera == null) return false;
            if (expectedPipeline != null && !UnityPipelineAccess.IsCurrent(expectedPipeline)) return false;
            var predicted = ReferenceEquals(camera, activeEye0) ? predictedEye0 : predictedEye1;
            if (!ReferenceEquals(predicted, null) && (!predicted || predicted.targetTexture != expectedTarget ||
                predicted.nearClipPlane != expectedNear || predicted.farClipPlane != expectedFar ||
                !UnityValue.Same(predicted.rect, expectedRect) ||
                !UnityValue.ExactFiniteMatrixEqual(predicted.worldToCameraMatrix, expectedView) ||
                !UnityValue.ExactFiniteMatrixEqual(predicted.projectionMatrix, expectedProj))) return false;
            if (camera.targetTexture != expectedTarget) return false;
            if (!ReferenceEquals(expectedTarget, null) && (!expectedTarget || !expectedTarget.IsCreated())) return false;
            return camera.nearClipPlane == expectedNear &&
                   camera.farClipPlane == expectedFar &&
                   UnityValue.Same(camera.rect, expectedRect) &&
                   UnityValue.ExactFiniteMatrixEqual(camera.worldToCameraMatrix, expectedView) &&
                   UnityValue.ExactFiniteMatrixEqual(camera.projectionMatrix, expectedProj);
        }

        void HandleCameraBegin(Camera camera)
        {
            if (camera == null) return;
            try
            {
                activeCullNotifier?.OnCameraBegin(camera);
                if (ReferenceEquals(camera, activeEye0))
                {
                    if (sawEye0Begin || !MatchesExpectedEye(
                        camera, eye0ExpectedTarget, eye0ExpectedNear, eye0ExpectedFar,
                        eye0ExpectedView, eye0ExpectedProj, eye0ExpectedRect))
                    {
                        transitionFaulted = true;
                        return;
                    }
                    sawEye0Begin = true;
                    activeOnEyeBegin?.Invoke(0, camera);
                }
                else if (ReferenceEquals(camera, activeEye1))
                {
                    if (!sawEye0Begin || (!activeTwoPhase && !sawEye0End) || sawEye1Begin || !MatchesExpectedEye(
                        camera, eye1ExpectedTarget, eye1ExpectedNear, eye1ExpectedFar,
                        eye1ExpectedView, eye1ExpectedProj, eye1ExpectedRect))
                    {
                        transitionFaulted = true;
                        return;
                    }
                    sawEye1Begin = true;
                    activeOnEyeBegin?.Invoke(1, camera);
                }
            }
            catch
            {
                transitionFaulted = true;
            }
        }

        void HandleCameraEnd(Camera camera)
        {
            if (camera == null) return;
            try
            {
                activeCullNotifier?.OnCameraEnd();
                if (ReferenceEquals(camera, activeEye0))
                {
                    if (!sawEye0Begin || sawEye0End)
                    {
                        transitionFaulted = true;
                        return;
                    }
                    sawEye0End = true;

                    bool eye0Valid = MatchesExpectedEye(
                        camera, eye0ExpectedTarget, eye0ExpectedNear, eye0ExpectedFar,
                        eye0ExpectedView, eye0ExpectedProj, eye0ExpectedRect);
                    if (!eye0Valid)
                    {
                        transitionFaulted = true;
                        CloseEye0PeripheralsSafe();
                        if (eye0Lease.Active)
                        {
                            eye0Lease.Dispose();
                            eye0Lease = default(SrpCoordinatorRuntimeHost.EyeLease);
                        }
                        return;
                    }

                    var bridge = activeBridge;
                    if (bridge == null || !bridge.IsExpanding)
                        return;

                    CloseEye0PeripheralsSafe();
                    if (eye0Lease.Active)
                    {
                        eye0Lease.CommitLeftEyeIfAuthorized();
                        eye0Lease.Dispose();
                        eye0Lease = default(SrpCoordinatorRuntimeHost.EyeLease);
                    }

                    var host = activeHost;
                    var eye1 = activeEye1;
                    if (host == null || !host.Active || eye1 == null ||
                        !MatchesExpectedEye(eye1, eye1ExpectedTarget, eye1ExpectedNear, eye1ExpectedFar,
                            eye1ExpectedView, eye1ExpectedProj, eye1ExpectedRect))
                    {
                        transitionFaulted = true;
                        return;
                    }

                    eye1Lease = host.BeginEye(
                        1, eye1, activeFrameCount, activeShadowDistance, activeCascadeCount,
                        0UL, activeShadowsEnabled, activeDisableOcclusion);
                    transitionedToEye1 = true;

                    eye1PeripheralsOpened = true;
                    activeOnEye1Begin?.Invoke();
                }
                else if (ReferenceEquals(camera, activeEye1))
                {
                    if (!sawEye0End || !transitionedToEye1 || !sawEye1Begin || sawEye1End)
                    {
                        transitionFaulted = true;
                        return;
                    }
                    if (!MatchesExpectedEye(
                        camera, eye1ExpectedTarget, eye1ExpectedNear, eye1ExpectedFar,
                        eye1ExpectedView, eye1ExpectedProj, eye1ExpectedRect))
                    {
                        transitionFaulted = true;
                    }
                    sawEye1End = true;
                    CloseEye1PeripheralsSafe();
                    if (eye1Lease.Active)
                    {
                        eye1Lease.Dispose();
                        eye1Lease = default(SrpCoordinatorRuntimeHost.EyeLease);
                    }
                }
            }
            catch
            {
                transitionFaulted = true;
            }
        }

        void CloseEye0PeripheralsSafe()
        {
            if (eye0PeripheralsClosed) return;
            eye0PeripheralsClosed = true;
            var cb = activeOnEye0End;
            if (cb != null)
            {
                try { cb(); } catch { transitionFaulted = true; }
            }
        }

        void CloseEye1PeripheralsSafe()
        {
            if (!eye1PeripheralsOpened || eye1PeripheralsClosed) return;
            eye1PeripheralsClosed = true;
            var cb = activeOnEye1End;
            if (cb != null)
            {
                try { cb(); } catch { transitionFaulted = true; }
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { cameraEvents?.Dispose(); } catch { }
        }
    }

    // Reusable private disabled secondary eye camera (Eye 1) for URP and general HDRP
    // single-context stereo rendering. Binds additional camera data copiers once (0 B
    // steady-state) and fails closed if stacked cameras, custom renders, or unsupported
    // additional data layouts are detected.
    internal sealed class SrpSecondaryEyeCamera : IDisposable
    {
        readonly RenderPipelineKind kind;
        readonly Type additionalDataType;

        // URP accessors (bound once)
        readonly Func<object, object> urpGetStack;
        readonly Func<object, bool> urpIsBase;
        readonly Func<object, bool> urpGetPost;
        readonly Action<object, object> urpCopyFields;

        // HDRP accessors (bound once)
        readonly Func<object, bool> hdrpGetCustom;
        readonly Action<object, object> hdrpCopyTo;
        readonly Action<object, object> hdrpCopyExtra;

        readonly bool valid;
        Camera eye1;
        Component eye1Additional;
        Camera lastSource;
        Component lastSourceAdditional;
        bool disposed;

        public bool IsValid => !disposed && valid;
        public Camera Camera => eye1;

        public SrpSecondaryEyeCamera(RenderPipelineKind kind, Type additionalDataTypeOverride = null)
        {
            this.kind = kind;
            if (kind == RenderPipelineKind.Universal)
            {
                additionalDataType = additionalDataTypeOverride ??
                    Type.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData, Unity.RenderPipelines.Universal.Runtime", false);
                if (additionalDataType == null) return;
                var renderTypeProp = additionalDataType.GetProperty("renderType");
                var stackProp = additionalDataType.GetProperty("cameraStack");
                var postProp = additionalDataType.GetProperty("renderPostProcessing");
                if (renderTypeProp == null || stackProp == null || postProp == null) return;
                try
                {
                    urpGetStack = SrpReflection.BindObjectGetter(additionalDataType, stackProp);
                    urpIsBase = SrpReflection.BindEnumEquals(additionalDataType, renderTypeProp, Enum.Parse(renderTypeProp.PropertyType, "Base"));
                    urpGetPost = SrpReflection.BindGetter<bool>(additionalDataType, postProp);
                    urpCopyFields = CompileUrpFieldCopier(additionalDataType);
                    valid = urpCopyFields != null;
                }
                catch { valid = false; }
            }
            else if (kind == RenderPipelineKind.HighDefinition)
            {
                additionalDataType = additionalDataTypeOverride ??
                    Type.GetType("UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData, Unity.RenderPipelines.HighDefinition.Runtime", false);
                if (additionalDataType == null) return;
                var copy = additionalDataType.GetMethod("CopyTo", new[] { additionalDataType });
                var custom = additionalDataType.GetProperty("hasCustomRender");
                if (copy == null || custom == null) return;
                try
                {
                    hdrpCopyTo = SrpReflection.BindSameTypeAction(additionalDataType, copy);
                    hdrpGetCustom = SrpReflection.BindGetter<bool>(additionalDataType, custom);
                    hdrpCopyExtra = CompileHdrpExtraCopier(additionalDataType);
                    valid = hdrpCopyTo != null && hdrpGetCustom != null;
                }
                catch { valid = false; }
            }
        }

        public bool Prepare(
            Camera source,
            RenderTexture rightTarget,
            Vector3 rightPosition,
            Quaternion rightRotation,
            Matrix4x4 rightView,
            Matrix4x4 rightProjection,
            bool requireNoPostProcessing,
            bool disableOcclusionCulling,
            out Camera preparedEye1)
        {
            preparedEye1 = null;
            if (!IsValid || source == null || rightTarget == null)
                return false;

            if (float.IsNaN(source.depth) || float.IsInfinity(source.depth) ||
                source.depth < -1000000f || source.depth > 1000000f)
                return false;

            Component srcData = ReferenceEquals(lastSource, source) && lastSourceAdditional != null
                ? lastSourceAdditional
                : source.GetComponent(additionalDataType);
            lastSource = source;
            lastSourceAdditional = srcData;

            if (kind == RenderPipelineKind.Universal)
            {
                if (srcData != null)
                {
                    if (!urpIsBase(srcData)) return false;
                    if (requireNoPostProcessing && urpGetPost(srcData)) return false;
                    if (urpGetStack(srcData) is IList stack && stack.Count > 0) return false;
                }
            }
            else if (kind == RenderPipelineKind.HighDefinition)
            {
                if (srcData == null || hdrpGetCustom(srcData))
                    return false;
            }

            if (eye1 == null)
            {
                var go = new GameObject("UGEVR SRP eye 1");
                go.hideFlags = HideFlags.HideAndDontSave;
                try
                {
                    eye1 = go.AddComponent<Camera>();
                    eye1.enabled = false;
                    if (srcData != null)
                        eye1Additional = go.AddComponent(additionalDataType);
                }
                catch
                {
                    UnityEngine.Object.Destroy(go);
                    eye1 = null;
                    eye1Additional = null;
                    return false;
                }
            }
            else if (srcData != null && eye1Additional == null)
            {
                try { eye1Additional = eye1.gameObject.AddComponent(additionalDataType); }
                catch { return false; }
            }

            eye1.CopyFrom(source);
            eye1.enabled = false;
            if (disableOcclusionCulling) eye1.useOcclusionCulling = false;
            eye1.rect = source.rect.width > 0f && source.rect.height > 0f
                ? source.rect : new Rect(0, 0, 1, 1);
            eye1.targetTexture = rightTarget;
            eye1.transform.position = rightPosition;
            eye1.transform.rotation = rightRotation;
            eye1.worldToCameraMatrix = rightView;
            eye1.projectionMatrix = rightProjection;
            eye1.ResetCullingMatrix();
            // URP's SortCameras compares (int)cam1.depth - (int)cam2.depth.
            // Guarantee Eye 0 always sorts strictly before Eye 1.
            if (kind == RenderPipelineKind.Universal)
                eye1.depth = ((int)source.depth) + 1f;

            if (srcData != null && eye1Additional != null)
            {
                if (kind == RenderPipelineKind.Universal)
                {
                    urpCopyFields(srcData, eye1Additional);
                }
                else if (kind == RenderPipelineKind.HighDefinition)
                {
                    hdrpCopyTo(srcData, eye1Additional);
                    hdrpCopyExtra?.Invoke(srcData, eye1Additional);
                }
            }

            preparedEye1 = eye1;
            return true;
        }

        public void ReleaseTarget()
        {
            if (eye1 != null)
            {
                eye1.targetTexture = null;
                eye1.rect = new Rect(0, 0, 1, 1);
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (eye1 != null)
            {
                try
                {
                    eye1.enabled = false;
                    eye1.targetTexture = null;
                    UnityEngine.Object.Destroy(eye1.gameObject);
                }
                catch { }
            }
            eye1 = null;
            eye1Additional = null;
            lastSource = null;
            lastSourceAdditional = null;
        }

        internal static Action<object, object> CompileUrpFieldCopier(Type additionalType)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            // Safe scalar/value/reference settings on UniversalAdditionalCameraData across URP 7-17.
            // Intentionally excludes m_Cameras (cameraStack) so eye1 always has an empty stack.
            string[] fieldNames =
            {
                "m_RenderShadows",
                "m_RequiresDepthTextureOption",
                "m_RequiresOpaqueTextureOption",
                "m_CameraType",
                "m_RendererIndex",
                "m_VolumeLayerMask",
                "m_VolumeTrigger",
                "m_RenderPostProcessing",
                "m_Antialiasing",
                "m_AntialiasingQuality",
                "m_StopNaN",
                "m_Dithering",
                "m_ClearDepth",
                "m_RequiresDepthTexture",
                "m_RequiresColorTexture"
            };
            var fields = new List<FieldInfo>(fieldNames.Length);
            for (int i = 0; i < fieldNames.Length; ++i)
            {
                var f = additionalType.GetField(fieldNames[i], instAny);
                if (f != null && !f.IsStatic && !f.IsInitOnly)
                    fields.Add(f);
            }
            if (fields.Count == 0) return null;

            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_CopyUrpAdditionalData",
                    typeof(void),
                    new[] { typeof(object), typeof(object) },
                    typeof(SrpSecondaryEyeCamera).Module,
                    true);
                var il = dm.GetILGenerator();
                var src = il.DeclareLocal(additionalType);
                var dst = il.DeclareLocal(additionalType);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, additionalType);
                il.Emit(OpCodes.Stloc, src);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Castclass, additionalType);
                il.Emit(OpCodes.Stloc, dst);
                for (int i = 0; i < fields.Count; ++i)
                {
                    il.Emit(OpCodes.Ldloc, dst);
                    il.Emit(OpCodes.Ldloc, src);
                    il.Emit(OpCodes.Ldfld, fields[i]);
                    il.Emit(OpCodes.Stfld, fields[i]);
                }
                il.Emit(OpCodes.Ret);
                return (Action<object, object>)dm.CreateDelegate(typeof(Action<object, object>));
            }
            catch { return null; }
        }

        static Action<object, object> CompileHdrpExtraCopier(Type additionalType)
        {
            const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            string[] extraNames =
            {
                "taaSharpenStrength",
                "stopNaNs",
                "SMAAQuality",
                "flipYMode",
                "invertFaceCulling",
                "probeLayerMask"
            };
            var fields = new List<FieldInfo>(extraNames.Length);
            for (int i = 0; i < extraNames.Length; ++i)
            {
                var f = additionalType.GetField(extraNames[i], instAny);
                if (f != null && !f.IsStatic && !f.IsInitOnly)
                    fields.Add(f);
            }
            var persistent = additionalType.GetField("hasPersistentHistory", instAny);
            bool setPersistent = persistent != null && !persistent.IsStatic && !persistent.IsInitOnly && persistent.FieldType == typeof(bool);
            if (fields.Count == 0 && !setPersistent) return null;

            try
            {
                var dm = new DynamicMethod(
                    "Ugevr_CopyHdrpSecondaryExtra",
                    typeof(void),
                    new[] { typeof(object), typeof(object) },
                    typeof(SrpSecondaryEyeCamera).Module,
                    true);
                var il = dm.GetILGenerator();
                var src = il.DeclareLocal(additionalType);
                var dst = il.DeclareLocal(additionalType);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Castclass, additionalType);
                il.Emit(OpCodes.Stloc, src);
                il.Emit(OpCodes.Ldarg_1);
                il.Emit(OpCodes.Castclass, additionalType);
                il.Emit(OpCodes.Stloc, dst);
                for (int i = 0; i < fields.Count; ++i)
                {
                    il.Emit(OpCodes.Ldloc, dst);
                    il.Emit(OpCodes.Ldloc, src);
                    il.Emit(OpCodes.Ldfld, fields[i]);
                    il.Emit(OpCodes.Stfld, fields[i]);
                }
                if (setPersistent)
                {
                    il.Emit(OpCodes.Ldloc, dst);
                    il.Emit(OpCodes.Ldc_I4_1);
                    il.Emit(OpCodes.Stfld, persistent);
                }
                il.Emit(OpCodes.Ret);
                return (Action<object, object>)dm.CreateDelegate(typeof(Action<object, object>));
            }
            catch { return null; }
        }
    }
}
