using System;
using UnityEngine;

namespace Ugevr
{
    // Pair-scoped Unity resources for the coordinator's cull and shadow decisions.
    // A capture may outlive the left eye, but never the pair or its renderer hooks.
    internal sealed class SrpStereoReuse : IDisposable
    {
        readonly bool useCulling, useShadows, ownsBridges;
        internal readonly SrpLightFingerprintProvider Lights;
        internal readonly UnitySrpShadowMapHandoff Handoff;
        internal readonly ISrpShadowPassSuppressor Suppressor;
        internal readonly UnitySrpRightEyeCullConsumer Consumer;
        internal readonly UnityCameraCullingSink Culling = new UnityCameraCullingSink();
        internal SrpRendererHooks Hooks;

        readonly float[] view, projection, matrix;
        readonly StereoShadowCascade[] cascades;
        SrpStereoFramePlan plan;
        ISrpRightEyeCullConsumer activeConsumer;
        UnitySrpRightEyeCullConsumer UnityConsumer => activeConsumer as UnitySrpRightEyeCullConsumer;
        UnityShadowCascadeSink capturedSink, eyeSink;
        bool direct, suppressed, appliedUnion, gateActive, shadowWired;
        bool leftCullCommitted, preboundRightEyeCull, hasPreboundRightEyeDecision, rightEyeBegan;
        StereoCullDecision preboundRightEyeDecision;
        int cascadeCount, cullingMask;

        internal ulong LastCullToken;
        internal long ShadowsCaptured { get; private set; }
        internal long ShadowsApplied { get; private set; }
        internal long CullsCaptured { get; private set; }
        internal long CullsApplied { get; private set; }

        internal SrpStereoReuse(SrpCoordinatorConfig config, SrpLightFingerprintProvider lights,
            UnitySrpShadowMapHandoff handoff, ISrpShadowPassSuppressor suppressor,
            UnitySrpRightEyeCullConsumer consumer, bool ownsBridges = false)
        {
            useCulling = config.SharedStereoCulling;
            useShadows = config.StereoShadowReuse;
            this.ownsBridges = ownsBridges;
            Lights = lights;
            if (useCulling && Ready(consumer)) Consumer = consumer;
            if (!useShadows) return;
            Suppressor = Ready(suppressor) ? suppressor : null;
            Handoff = handoff;
            if (handoff == null || Suppressor == null) return;
            view = new float[16];
            projection = new float[16];
            matrix = new float[16];
            cascades = new StereoShadowCascade[StereoShadowCascadePlanner.MaxCascades];
        }

        internal static SrpStereoReuse ForUnity(SrpCoordinatorConfig config, SrpDispatchChokepoint chokepoint,
            ISrpShadowGlobalBridge globals, ISrpShadowPassSuppressor suppressor, ISrpCullResultsBridge cull)
        {
            var lights = config.StereoShadowReuse ? SrpLightFingerprintProvider.CreateForUnity() : null;
            UnitySrpShadowMapHandoff handoff = null;
            // Disable generation only. Disabling shadow sampling would make the right eye unlit.
            if (config.StereoShadowReuse && Ready(suppressor))
            {
                globals = globals ?? UnityShaderShadowGlobalBridge.CreateForUnity();
                try
                {
                    if (globals != null && globals.IsValid)
                    {
                        var kind = chokepoint.Descriptor.Kind;
                        if (kind == RenderPipelineKind.BuiltIn && UnityPipelineAccess.GetPipeline != null)
                        {
                            try { kind = SrpPipelineClassifier.ClassifyAsset(UnityPipelineAccess.GetPipeline()); }
                            catch { }
                        }
                        handoff = new UnitySrpShadowMapHandoff(globals, kind == RenderPipelineKind.HighDefinition
                            ? SrpShadowPropertyProfile.Hdrp : SrpShadowPropertyProfile.Urp);
                    }
                }
                catch { }
            }
            UnitySrpRightEyeCullConsumer consumer = null;
            if (config.SharedStereoCulling && cull != null)
            {
                try { if (cull.IsValid) consumer = new UnitySrpRightEyeCullConsumer(cull); }
                catch { }
            }
            return new SrpStereoReuse(config, lights, handoff, suppressor, consumer, ownsBridges: true);
        }

        internal bool HooksCurrent
        {
            get
            {
                try { return Hooks == null || Hooks.Current; }
                catch { return false; }
            }
        }

        static bool Ready(UnitySrpRightEyeCullConsumer consumer)
        {
            try { return consumer != null && consumer.IsReady; }
            catch { return false; }
        }

        static bool Ready(ISrpShadowPassSuppressor suppressor)
        {
            try { return suppressor != null && suppressor.IsReady; }
            catch { return false; }
        }

        internal bool CullReady => HooksCurrent && Ready(Consumer);
        internal bool SingleContextReady
        {
            get
            {
                try { return HooksCurrent && Hooks?.SingleContext != null && Hooks.SingleContext.IsValid; }
                catch { return false; }
            }
        }
        internal ISrpSingleContextStereoBridge SingleContextBridge => SingleContextReady ? Hooks.SingleContext : null;
        internal ISrpSingleContextCullNotifier SingleContextCullNotifier =>
            (HooksCurrent ? Hooks?.Cull as ISrpSingleContextCullNotifier : null) ??
            (UnityConsumer?.Bridge as ISrpSingleContextCullNotifier);
        internal bool ShadowReady
        {
            get
            {
                try { return HooksCurrent && Handoff != null && Handoff.IsReady && Ready(Suppressor); }
                catch { return false; }
            }
        }

        internal bool CullBound => UnityConsumer != null && UnityConsumer.HasBoundRightEye;
        internal bool ShadowBound
        {
            get
            {
                if (!suppressed)
                    return capturedSink?.Handoff is UnitySrpShadowMapHandoff handoff && handoff.HasBoundRightEye;
                try { return Handoff.HasBoundRightEye && Suppressor.IsSuppressed; }
                catch { return false; }
            }
        }

        static int ClampCascades(int count) => Math.Max(0, Math.Min(count, StereoShadowCascadePlanner.MaxCascades));

        internal void BeginPair(SrpStereoPipelineCoordinator coordinator, ISrpRightEyeCullConsumer consumer,
            int frameCount, Camera camera, RigidPose left, EyeFrustum leftFrustum, RigidPose right,
            EyeFrustum rightFrustum, float shadowDistance, int count, bool disableOcclusion)
        {
            LastCullToken = 0;
            leftCullCommitted = false;
            preboundRightEyeCull = false;
            hasPreboundRightEyeDecision = false;
            preboundRightEyeDecision = default(StereoCullDecision);
            rightEyeBegan = false;
            activeConsumer = useCulling ? consumer ?? (CullReady ? Consumer : null) : null;
            bool cull = activeConsumer != null;
            bool occlusion = cull && !disableOcclusion && camera.useOcclusionCulling;
            var frame = new StereoFrameDescriptor(frameCount, cull ? camera.cullingMask : 0, occlusion,
                left, leftFrustum, right, rightFrustum, shadowDistance, ClampCascades(count));
            plan = coordinator.BeginStereoFrame(frame, cull, useShadows && ShadowReady);
            if (!cull) coordinator.CullSession.Invalidate();
        }

        internal void CheckRenderer(SrpStereoPipelineCoordinator coordinator)
        {
            if (HooksCurrent || UnityConsumer == null) return;
            coordinator.CullSession.Invalidate();
            ReleaseCull();
        }

        // The host registers the pipeline scope before binding any renderer resources.
        internal SrpStereoPipelineCoordinator.EyeScope BeginEye(SrpStereoPipelineCoordinator coordinator, int eye,
            Camera camera, int frameCount, float distance, int count, ulong lightHash,
            bool enabled, bool disableOcclusion, ISrpShadowCascadeSink sink,
            out int lightId)
        {
            bool cull = activeConsumer != null;
            bool occlusion = cull && !disableOcclusion && camera.useOcclusionCulling;
            cascadeCount = ClampCascades(count);
            eyeSink = sink as UnityShadowCascadeSink;
            direct = sink == null && ShadowReady;
            shadowWired = useShadows && (direct || (sink != null && (eyeSink == null || eyeSink.IsWiredForReuse)));
            lightId = 0;
            if (shadowWired && lightHash == 0 && Lights != null)
            {
                lightHash = Lights.ComputeFingerprint(distance, cascadeCount);
                lightId = Lights.LastFingerprintedLightInstanceId;
            }
            shadowWired &= lightHash != 0;
            if (shadowWired && eyeSink != null) capturedSink = eyeSink;

            cullingMask = cull || shadowWired ? camera.cullingMask : 0;
            if (cull) Culling.Bind(camera);
            // Direct shadow capture needs a widened, unoccluded left frustum.
            if (eye == 0 && direct && shadowWired && (plan.PlannedCascadeCount <= 0 ||
                plan.UnionFrustum.UnionVolume <= 0 || (!disableOcclusion && camera.useOcclusionCulling)))
                shadowWired = false;

            var state = new ShadowStateFingerprint(frameCount, cullingMask, cascadeCount, distance,
                lightHash, enabled && shadowWired);
            if (eye == 1 && hasPreboundRightEyeDecision)
            {
                rightEyeBegan = true;
                return coordinator.BeginEyeWithPreacquiredCull(eye, camera, frameCount, cullingMask, occlusion,
                    state, cull ? Culling : null, shadowWired ? sink : null, preboundRightEyeDecision);
            }
            if (eye == 1) rightEyeBegan = true;
            return coordinator.BeginEye(eye, camera, frameCount, cullingMask, occlusion,
                state, cull ? Culling : null, shadowWired ? sink : null);
        }

        internal void BindEye(SrpStereoPipelineCoordinator coordinator, SrpStereoPipelineCoordinator.EyeScope scope,
            long pair, int eye, Camera camera, int frameCount, int lightId)
        {
            if (eye == 0)
            {
                if (direct && shadowWired && scope.ShadowDecision.Action == ShadowEyeAction.RenderAndCapture)
                    shadowWired = BeginCapture(coordinator, scope.CullDecision.Action, camera, frameCount, pair, lightId);
                return;
            }
            if (activeConsumer != null && !preboundRightEyeCull && scope.CullDecision.Action == StereoCullAction.ReuseLeftEyeCull)
            {
                try
                {
                    if (!activeConsumer.ConsumeCullToken(scope.CullDecision.CullToken))
                        throw new InvalidOperationException("Right-eye cull consumer rejected shared cull token.");
                    ++CullsApplied;
                }
                catch
                {
                    coordinator.CullSession.RevertRightEyeReuse();
                    throw;
                }
            }
            if (shadowWired && (eyeSink != null || direct) &&
                scope.ShadowDecision.Action == ShadowEyeAction.ReuseCapturedShadows)
                ApplyShadows(coordinator, camera);
        }

        bool BeginCapture(SrpStereoPipelineCoordinator coordinator, StereoCullAction action, Camera camera,
            int frameCount, long pair, int lightId)
        {
            plan.UnionFrustum.WriteCullingMatrix(matrix, view, projection);
            if (activeConsumer != null)
            {
                if (action != StereoCullAction.ExecuteUnionCull || !Culling.HasActiveSnapshot) return false;
            }
            else
            {
                if (Culling.HasActiveSnapshot) return false;
                try
                {
                    Culling.Bind(camera);
                    Culling.BeginUpdate();
                    Culling.SetCullingMatrix(matrix);
                    appliedUnion = true;
                }
                catch
                {
                    try { if (Culling.HasActiveSnapshot) Culling.Restore(); } catch { }
                    return false;
                }
            }

            int count = coordinator.PlannedCascadeCount;
            if (count <= 0 || count > cascades.Length) return false;
            if (Suppressor is ISrpLeftEyeShadowCaptureGate gate)
            {
                for (int c = 0; c < count; ++c) cascades[c] = coordinator.GetPlannedCascade(c);
                gate.BeginLeftEyeShadowCapture(camera, frameCount, pair, matrix, cascades, count, lightId);
                gateActive = true;
            }
            return true;
        }

        void ApplyShadows(SrpStereoPipelineCoordinator coordinator, Camera camera)
        {
            try
            {
                if (eyeSink != null)
                {
                    if (!eyeSink.TrySuppressRightEyeShadowPass())
                        throw new InvalidOperationException("Shadow handoff rejected Right-eye shadow map rebind.");
                }
                else
                {
                    suppressed = true;
                    if (!Suppressor.SuppressRightEyeShadows(camera))
                        throw new InvalidOperationException("Shadow-pass suppressor failed to suppress Right-eye shadow rendering.");
                    if (!Handoff.BindCapturedShadowsForRightEye())
                        throw new InvalidOperationException("Host shadow handoff rejected Right-eye shadow map rebind.");
                }
                ++ShadowsApplied;
            }
            catch
            {
                coordinator.ShadowController.RevertRightEyeReuse();
                throw;
            }
        }

        internal void SnapshotCullMask(Camera camera)
        {
            if (UnityConsumer != null) cullingMask = camera.cullingMask;
        }

        internal bool CaptureShadows(long pair)
        {
            if (!shadowWired) return false;
            if (eyeSink != null) return eyeSink.CommitLeftEyeCapture();
            if (!direct) return true; // A custom cascade sink owns capture.
            if (Suppressor is ISrpLeftEyeShadowCaptureGate gate)
            {
                if (!gateActive) return false;
                gateActive = false;
                if (!gate.EndLeftEyeShadowCapture(pair)) return false;
            }
            return Handoff.CaptureLeftEyeShadows(cascadeCount);
        }

        // Two-phase HDRP single-context handoff: called immediately after Eye 0's TryCull
        // records live HDCullingResults and BEFORE Eye 1's TryCull executes in the same context.
        // Commits Eye 0's union cull and binds Eye 1 without ending Eye 0's shadow/cullingMatrix scope.
        internal bool TryPrebindRightEyeCull(SrpStereoPipelineCoordinator coordinator, StereoCullAction eye0Action,
            Camera rightEyeCamera, int frameCount, bool disableOcclusion)
        {
            if (activeConsumer == null || leftCullCommitted || preboundRightEyeCull ||
                eye0Action != StereoCullAction.ExecuteUnionCull || rightEyeCamera == null)
                return false;

            ulong token = coordinator.CommitLeftEyeUnionCull();
            leftCullCommitted = true;

            if (UnityConsumer == null)
            {
                LastCullToken = token;
            }
            else if (UnityConsumer.CaptureLeftEyeCullResults(token, cullingMask))
            {
                LastCullToken = token;
                ++CullsCaptured;
            }
            else
            {
                LastCullToken = 0;
                coordinator.CullSession.Invalidate();
                return false;
            }

            bool rightOcclusion = !disableOcclusion && rightEyeCamera.useOcclusionCulling;
            var rightDecision = coordinator.CullSession.AcquireForEye(1, frameCount, rightEyeCamera.cullingMask, rightOcclusion);
            if (rightDecision.Action != StereoCullAction.ReuseLeftEyeCull)
            {
                preboundRightEyeDecision = rightDecision;
                hasPreboundRightEyeDecision = true;
                return false;
            }

            try
            {
                if (!activeConsumer.ConsumeCullToken(rightDecision.CullToken))
                {
                    coordinator.CullSession.RevertRightEyeReuse();
                    preboundRightEyeDecision = new StereoCullDecision(StereoCullAction.FallbackPerEyeCull, 0, "right_eye_cull_bind_rejected");
                    hasPreboundRightEyeDecision = true;
                    return false;
                }
                ++CullsApplied;
                preboundRightEyeCull = true;
                preboundRightEyeDecision = rightDecision;
                hasPreboundRightEyeDecision = true;
                return true;
            }
            catch
            {
                coordinator.CullSession.RevertRightEyeReuse();
                preboundRightEyeDecision = new StereoCullDecision(StereoCullAction.FallbackPerEyeCull, 0, "right_eye_cull_bind_fault");
                hasPreboundRightEyeDecision = true;
                return false;
            }
        }

        internal void Commit(SrpStereoPipelineCoordinator coordinator, StereoCullAction action, bool shadows)
        {
            if (!leftCullCommitted && activeConsumer != null && action == StereoCullAction.ExecuteUnionCull)
            {
                ulong token = coordinator.CommitLeftEyeUnionCull();
                leftCullCommitted = true;
                if (UnityConsumer == null) LastCullToken = token;
                else if (UnityConsumer.CaptureLeftEyeCullResults(token, cullingMask))
                {
                    LastCullToken = token;
                    ++CullsCaptured;
                }
                else
                {
                    LastCullToken = 0;
                    coordinator.CullSession.Invalidate();
                }
            }
            if (!shadows) return;
            coordinator.CommitLeftEyeShadowCapture();
            if (direct || eyeSink != null) ++ShadowsCaptured;
        }

        void RestoreUnion()
        {
            if (!appliedUnion) return;
            appliedUnion = false;
            if (Culling.HasActiveSnapshot) Culling.Restore();
        }

        internal readonly struct EyeScope : IDisposable
        {
            readonly SrpStereoReuse owner;
            readonly int eye;
            internal EyeScope(SrpStereoReuse owner, int eye) { this.owner = owner; this.eye = eye; }
            public void Dispose() => owner.EndEye(eye);
        }

        void EndEye(int eye)
        {
            if (eye == 0)
            {
                if (gateActive)
                {
                    gateActive = false;
                    ((ISrpLeftEyeShadowCaptureGate)Suppressor).InvalidateShadowCapture();
                }
                RestoreUnion();
                return;
            }
            if (eyeSink != null) ReleaseSink(eyeSink);
            if (direct)
            {
                suppressed = false;
                Suppressor.RestoreRightEyeShadows();
                Handoff.ReleaseCapturedShadows();
            }
            leftCullCommitted = false;
            preboundRightEyeCull = false;
            hasPreboundRightEyeDecision = false;
            preboundRightEyeDecision = default(StereoCullDecision);
            UnityConsumer?.ReleaseCapturedCullResults();
        }

        void ReleaseCull()
        {
            var consumer = UnityConsumer;
            activeConsumer = null;
            consumer?.ReleaseCapturedCullResults();
            if (!ReferenceEquals(consumer, Consumer)) Consumer?.ReleaseCapturedCullResults();
        }

        static void ReleaseSink(UnityShadowCascadeSink sink)
        {
            try { sink.Restore(); }
            finally { sink.ReleaseCapturedShadows(); }
        }

        internal void ReleasePair(SrpStereoPipelineCoordinator coordinator = null)
        {
            if (preboundRightEyeCull && !rightEyeBegan && coordinator != null)
            {
                try { coordinator.CullSession.RevertRightEyeReuse(); } catch { }
            }
            leftCullCommitted = false;
            preboundRightEyeCull = false;
            hasPreboundRightEyeDecision = false;
            preboundRightEyeDecision = default(StereoCullDecision);
            rightEyeBegan = false;
            ReleaseCull();
            var sink = capturedSink;
            capturedSink = eyeSink = null;
            if (sink != null)
                try { ReleaseSink(sink); } catch { }
            bool restore = suppressed;
            suppressed = gateActive = false;
            try { RestoreUnion(); } catch { }
            if (Suppressor is ISrpLeftEyeShadowCaptureGate gate)
                try { gate.InvalidateShadowCapture(); } catch { }
            if (Suppressor != null)
            {
                if (!restore)
                {
                    try { restore = Suppressor.IsSuppressed; }
                    catch { restore = true; }
                }
                if (restore)
                    try { Suppressor.RestoreRightEyeShadows(); } catch { }
            }
            try { Handoff?.ReleaseCapturedShadows(); } catch { }
        }

        public void Dispose()
        {
            if (!ownsBridges) return;
            try { Handoff?.Dispose(); } catch { }
            try { Consumer?.Dispose(); } catch { }
        }
    }
}
