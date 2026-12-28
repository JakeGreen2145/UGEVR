using System;
using UnityEngine;

namespace Ugevr
{
    internal partial struct StereoFrameExecutor
    {
        internal bool LayoutPairCurrent => pair.Active && pair.Current;

        partial void CheckTargets(RenderTexture left, RenderTexture right, ref bool accepted)
        {
            // An enabled host that refused a nested pair must not be
            // mistaken for a route with no coordinator.
            accepted = pair.Active ? pair.AcceptTargets(left, right) : host == null || !host.Active;
        }

        partial void CheckGeneration(ref bool current)
        {
            current = !pair.Active || pair.Current;
        }
    }

    // Opt-in, fail-closed Unity runtime host around SrpStereoPipelineCoordinator.
    // Default behavior when disabled is 0 overhead (caller holds null host).
    // When enabled, any unexpected coordinator fault rolls back cleanly, detaches SRP hooks,
    // marks Faulted = true, and yields control back to standard UGEVR rendering.
    public sealed class SrpCoordinatorRuntimeHost : IDisposable
    {
        public struct PairLease : IDisposable
        {
            SrpCoordinatorRuntimeHost owner;
            readonly long generation;
            public readonly bool Active;

            internal PairLease(SrpCoordinatorRuntimeHost owner, long generation, bool active = true)
            {
                this.owner = owner;
                this.generation = generation;
                Active = active;
            }

            internal bool Current => owner != null && owner.IsCurrentPair(generation, Active);

            internal void Fault(string stage, Exception error)
            {
                if (Current) owner.TripFault(stage, error);
            }

            internal bool AcceptTargets(RenderTexture left, RenderTexture right) =>
                Active && Current && owner.validation.CheckFrameTargets(this, left, right);

            public void Dispose()
            {
                if (owner != null)
                {
                    var current = owner;
                    owner = null;
                    if (Active) current.EndPair(generation);
                }
            }
        }

        public struct EyeLease : IDisposable
        {
            SrpCoordinatorRuntimeHost owner;
            readonly long generation;
            public readonly bool Active;
            public readonly int EyeIndex;
            public ulong CullToken { get; }

            internal EyeLease(
                SrpCoordinatorRuntimeHost owner,
                ulong cullToken,
                long generation,
                int eyeIndex)
            {
                this.owner = owner;
                CullToken = cullToken;
                this.generation = generation;
                Active = true;
                EyeIndex = eyeIndex;
            }

            internal SrpOverlayStackStereoCoordinator.EyeScope TrackOverlay(
                Camera camera, Camera child, ViewmodelPass.Eye eye)
            {
                if (!Active || (owner != null && owner.overlayStackStereoCoordinator == null)) return default;
                if (owner == null || !owner.IsCurrentEye(generation, camera) || owner.overlay.Active)
                    throw new InvalidOperationException("Expected the current URP eye for overlay rendering.");
                var scope = owner.overlayStackStereoCoordinator.TrackAligned(camera, child, eye);
                if (!owner.KeepOverlay(scope, generation, camera))
                    throw new InvalidOperationException("The URP overlay no longer matches this eye.");
                return scope;
            }

            public void CommitLeftEyeIfAuthorized()
            {
                if (owner != null && EyeIndex == 0)
                    owner.CommitLeftEye(generation);
            }

            public void Dispose()
            {
                if (owner != null)
                {
                    var current = owner;
                    owner = null;
                    current.EndEye(generation);
                }
            }
        }

        readonly SrpCoordinatorConfig config;
        readonly SrpStereoPipelineCoordinator coordinator;
        readonly SrpPostFxTargets targets;
        readonly SrpStereoReuse reuse;
        readonly SrpDynamicResolutionGuard dynamicResolutionGuard;
        readonly SrpOverlayStackStereoCoordinator overlayStackStereoCoordinator;
        readonly SrpPairValidation validation;
        readonly SrpFrameQuality quality;
        readonly SrpStereoDiagnosticTelemetryExporter telemetryExporter;
        readonly bool ownsTelemetryExporter;
        readonly SrpPostFxStereoSafetyGuard postFxSafetyGuard;
        readonly SrpShaderKeywordAndGlobalStateGuard shaderGlobalStateGuard;
        readonly SrpCameraStackClassifier cameraStackClassifier;
        readonly Action<string> logWarning;
        readonly Action<string> logInfo;
        readonly int checkpointIntervalPairs;

        bool disposed;
        bool faulted;
        bool pairActive;
        bool eyeLeaseActive;
        long pairGeneration;
        long eyeLeaseGeneration;
        long pairsStarted;
        long lastLoggedCheckpointPair;
        int lastLoggedPipelineChangeCount;
        long rollbackCount;
        long faultCount;
        long overlayCamerasObserved;
        long cameraStackOverflows;
        SrpCameraClassification lastCameraClassification;
        // Bind the enabled steps once. Optional overlay and safety scopes can also
        // join the same restore stack after the eye lease has been published.
        delegate bool EyeStep(in EyeSetup eye);
        readonly EyeStep[] eyeSteps;
        SrpEyeSlot activeFeatures;
        readonly SrpEyeSlot<SrpStereoPipelineCoordinator.EyeScope> pipeline =
            new SrpEyeSlot<SrpStereoPipelineCoordinator.EyeScope>(EyeFeature.Pipeline, primary: true);
        readonly SrpEyeSlot<SrpStereoReuse.EyeScope> renderer =
            new SrpEyeSlot<SrpStereoReuse.EyeScope>(EyeFeature.Reuse, primary: true);
        readonly SrpEyeSlot<SrpDynamicResolutionGuard.Scope> resolution =
            new SrpEyeSlot<SrpDynamicResolutionGuard.Scope>(EyeFeature.DynamicResolution);
        readonly SrpEyeSlot<SrpOverlayStackStereoCoordinator.EyeScope> overlay =
            new SrpEyeSlot<SrpOverlayStackStereoCoordinator.EyeScope>(EyeFeature.OverlayStereo);
        readonly SrpEyeSlot<SrpPostFxStereoSafetyGuard.StereoPostFxScope> safety =
            new SrpEyeSlot<SrpPostFxStereoSafetyGuard.StereoPostFxScope>(EyeFeature.PostFxSafety);
        readonly SrpEyeSlot<SrpShaderKeywordAndGlobalStateGuard.StereoShaderStateScope> shader =
            new SrpEyeSlot<SrpShaderKeywordAndGlobalStateGuard.StereoShaderStateScope>(EyeFeature.ShaderState);
        bool changingEye, changingPair;
        internal SrpXrLayoutStereoAdapter XrLayout { get; private set; }
        internal bool LayoutOwned { get; private set; }
        public SrpXrLayoutStereoMode XrLayoutMode => XrLayout?.Mode ?? SrpXrLayoutStereoMode.FallbackSingleContext;

        long layoutGeneration;
        internal bool LayoutAdmitted => LayoutOwned && config.AllowSharedLayout &&
            layoutGeneration == reuse.LayoutAdmission.SceneGeneration;

        internal bool TryOwnLayout(Camera camera, Camera right = null)
        {
            if (!config.AllowSharedLayout || !Active || !pairActive || eyeLeaseActive || changingEye || changingPair || LayoutOwned ||
                !camera || reuse.CullBound || reuse.ShadowBound || lastCameraClassification.OverlayCount > 0)
                return false;
            bool occlusion = camera.useOcclusionCulling || (right && right.useOcclusionCulling);
            if (!reuse.LayoutAdmission.Admit(occlusion, out layoutGeneration)) return false;
            LayoutOwned = true;
            return true;
        }

        internal void ReleaseLayout() => LayoutOwned = false;

        internal void AttachLayout(object asset, IXrLayoutRenderer renderer, ISrpHookBackend backend = null)
        {
            if (!config.AllowSharedLayout)
            {
                renderer.Dispose();
                return;
            }
            if (XrLayout != null || !Active) throw new InvalidOperationException("xr_layout_already_owned");
            XrLayout = new SrpXrLayoutStereoAdapter(this, asset, renderer, logWarning, backend);
        }

        Camera activeEyeCamera;
        int activeEyeIndex = -1;
        StereoCullAction activeEyeCullAction;
        string leftCullFallback, rightCullFallback;

        public SrpCoordinatorConfig Config => config;
        public SrpStereoPipelineCoordinator Coordinator => coordinator;
        public PostFxNeutralizer PostFx => targets?.Effects;
        public UnityCameraCullingSink CullingSink => reuse.Culling;
        public SrpEyeTargetParityValidator EyeTargetParityValidator => validation.Targets;
        public long EyeTargetParityFailures => validation.Targets.FailedChecks;
        public SrpEyeTargetParityIssue LastEyeTargetParityStatus => validation.Targets.LastIssues;
        public SrpCameraStackClassifier CameraStackClassifier => cameraStackClassifier;
        public SrpCameraClassification LastCameraClassification => lastCameraClassification;
        public long OverlayCamerasObserved => overlayCamerasObserved;
        public long CameraStackOverflows => cameraStackOverflows;
        public SrpDynamicResolutionGuard DynamicResolutionGuard => dynamicResolutionGuard;
        public bool HasActiveDynamicResolutionSuppression =>
            Active && dynamicResolutionGuard?.IsSuppressedInScope == true;
        public long DynamicResolutionScopesApplied =>
            dynamicResolutionGuard?.SuppressionsApplied ?? 0L;
        public long DynamicResolutionRollbackFailures => dynamicResolutionGuard?.RollbackFailures ?? 0L;

        public SrpOverlayStackStereoCoordinator OverlayStackStereoCoordinator => overlayStackStereoCoordinator;
        public bool HasActiveOverlayStackStereo =>
            Active && overlayStackStereoCoordinator?.IsInScope == true;
        public long OverlayStereoScopesApplied =>
            overlayStackStereoCoordinator?.ScopesStarted ?? 0L;
        public long OverlayStereoRollbackFailures =>
            overlayStackStereoCoordinator?.RollbackFailures ?? 0L;
        public SrpMsaaAndHdrTargetGuard MsaaAndHdrTargetGuard => validation.Msaa;
        public SrpMsaaAndHdrCheckResult LastMsaaHdrResult => validation.LastMsaa;
        public SrpMsaaHdrStatus LastMsaaHdrStatus => validation.LastMsaa.Status;
        public SrpMsaaHdrMismatchFlags LastMsaaHdrFlags => validation.LastMsaa.Flags;
        public long MsaaHdrMismatches => validation.Msaa?.FailedChecks ?? 0L;
        public SrpSinglePassStereoCapabilityDetector SinglePassStereoDetector => validation.Capability;
        public SrpSinglePassCapabilitySnapshot LastStereoCapabilitySnapshot => validation.LastCapability;
        public SrpStereoRenderCapability LastStereoCapability => validation.LastCapability.Capability;
        public SrpStereoCapabilityFlags LastStereoCapabilityFlags => validation.LastCapability.Flags;
        public SrpStereoDiagnosticTelemetryExporter TelemetryExporter => telemetryExporter;
        public SrpPostFxStereoSafetyGuard PostFxSafetyGuard => postFxSafetyGuard;
        public bool HasActivePostFxSafetyScope =>
            Active && postFxSafetyGuard?.IsInScope == true;
        public long PostFxScopesApplied =>
            postFxSafetyGuard?.ScopesApplied ?? 0L;
        public long PostFxRollbackFailures =>
            postFxSafetyGuard?.RollbackFailures ?? 0L;
        public SrpRenderScaleAndViewportGuard RenderScaleGuard => validation.Scale;
        public SrpRenderScaleCheckResult LastRenderScaleResult => validation.LastScale;
        public SrpRenderScaleStatus LastRenderScaleStatus => validation.LastScale.Status;
        public SrpRenderScaleFlags LastRenderScaleFlags => validation.LastScale.Flags;
        public long RenderScaleChecks =>
            validation.Scale?.TotalChecks ?? 0L;
        public long RenderScaleFailures => validation.Scale?.FailedChecks ?? 0L;
        public SrpStereoProjectionParityGuard ProjectionParityGuard => validation.Projection;
        public SrpStereoProjectionParityResult LastProjectionParityResult => validation.LastProjection;
        public SrpStereoProjectionParityStatus LastProjectionParityStatus => validation.LastProjection.Status;
        public SrpStereoProjectionParityFlags LastProjectionParityFlags => validation.LastProjection.Flags;
        public long ProjectionParityChecks =>
            validation.Projection?.TotalChecks ?? 0L;
        public long ProjectionParityFailures => validation.Projection?.FailedChecks ?? 0L;
        public SrpShaderKeywordAndGlobalStateGuard ShaderGlobalStateGuard => shaderGlobalStateGuard;
        public bool HasActiveShaderGlobalStateScope =>
            Active && shaderGlobalStateGuard?.IsInScope == true;
        public long ShaderStateScopesApplied =>
            shaderGlobalStateGuard?.ScopesApplied ?? 0L;
        public long ShaderStateRollbackFailures =>
            shaderGlobalStateGuard?.RollbackFailures ?? 0L;
        public SrpStereoQualityPresetController QualityPresetController => quality.Controller;
        internal VrPerformancePresetHost PerformancePresets { get => quality.Cadence; set => quality.Cadence = value; }
        SrpStereoQualityRecommendation CurrentQuality => quality.Current(Active);
        public SrpStereoQualityPreset LastQualityPreset => CurrentQuality.Preset;
        public SrpStereoHeadroomState LastHeadroomState => CurrentQuality.Headroom;
        public float LastRecommendedRenderScale => CurrentQuality.RenderScale;
        public int LastRecommendedMaxMsaaSamples => CurrentQuality.MaxMsaaSamples;
        public SrpStereoFoveationPolicyAdapter FoveationPolicyAdapter => quality.Foveation;
        public SrpStereoFoveationDecision CurrentFoveationDecision =>
            quality.Foveation != null && Active
                ? quality.Foveation.GetCurrentDecision()
                : default(SrpStereoFoveationDecision);
        public SrpFoveationTier LastFoveationTier =>
            quality.Foveation != null && Active ? quality.Foveation.ActiveTier : SrpFoveationTier.Disabled;
        public SrpFoveationAggressiveness LastFoveationAggressiveness =>
            quality.Foveation != null && Active ? quality.Foveation.Aggressiveness : SrpFoveationAggressiveness.Off;
        public SrpLightFingerprintProvider LightFingerprintProvider => reuse.Lights;
        public bool CullBridgeReady => Active && !LayoutOwned && reuse.CullReady;
        public bool ShadowBridgeReady => Active && !LayoutOwned && reuse.ShadowReady;
        public bool SingleContextStereoReady => SingleContextBridge != null;
        public ISrpSingleContextStereoBridge SingleContextBridge =>
            Active && !LayoutOwned && config.SingleContextStereo
                ? reuse.SingleContextBridge ?? (XrLayout?.IsValid == true ? XrLayout : null)
                : null;
        internal SrpCullContext SingleContextCull => Active && !LayoutOwned ? reuse.SingleContextCull : null;
        public UnitySrpShadowMapHandoff ShadowMapHandoff => reuse.Handoff;
        public ISrpShadowPassSuppressor ShadowPassSuppressor => reuse.Suppressor;
        public bool HasActiveShadowHandoff => Active && coordinator.IsEyeActive && reuse.ShadowBound;
        public bool HasActiveCullReuse => Active && coordinator.IsEyeActive && reuse.CullBound;
        public SrpVolumeScanSummary LastVolumeScan => targets?.Volume ?? default;
        public SrpRendererFeatureScanSummary LastRendererFeatureScan => targets?.RendererFeature ?? default;
        public SrpHdrpFrameSettingsScanSummary LastHdrpFrameSettingsScan => targets?.HdrpFrameSettings ?? default;
        public SrpLegacyPostProcessScanSummary LastLegacyPostProcessScan => targets?.LegacyPostProcess ?? default;
        public ulong LastCommittedCullToken => reuse.LastCullToken;
        public bool Faulted => faulted;
        public bool Active => !disposed && !faulted && config.Enabled;

        // Keep URP post-processing refusal conservatively fail-closed: camera-ID-cached
        // Volume scanning cannot guarantee scene-wide dynamic Volume or RendererFeature coverage.
        public bool HasVerifiedUrpPostFxNeutralization => false;

        bool IsSuppressed(PostFxTargetKind kind) =>
            Active && coordinator.IsEyeActive && PostFx != null && PostFx.IsInScope &&
            PostFx.CountActiveSuppressedByKind(kind) > 0 && PostFx.GetReport().GameMutatedCount == 0;

        public bool HasActiveVolumeNeutralization =>
            LastVolumeScan.Succeeded && LastVolumeScan.ProfilesScanned > 0 && IsSuppressed(PostFxTargetKind.VolumeComponent);
        public bool HasActiveRendererFeatureNeutralization =>
            LastRendererFeatureScan.Succeeded && IsSuppressed(PostFxTargetKind.RendererFeature);
        public bool HasActiveHdrpFrameSettingsNeutralization =>
            LastHdrpFrameSettingsScan.Succeeded && IsSuppressed(PostFxTargetKind.HdrpFrameSettings);
        public bool HasActiveLegacyPostProcessNeutralization =>
            LastLegacyPostProcessScan.Succeeded && IsSuppressed(PostFxTargetKind.LegacyPostProcess);

        public string LastFaultMessage { get; private set; }
        public Exception LastFaultException { get; private set; }

        internal static SrpCoordinatorRuntimeHost CreateForUnity(SrpCoordinatorConfig config,
            SrpStereoReuseInstaller hooks = null, Action<string> logWarning = null,
            Action<string> logInfo = null, SrpCameraStackClassifier stack = null)
        {
            if (!config.Enabled) return null;
            var chokepoint = SrpDispatchChokepoint.CreateForUnity();
            var scanner = config.NeutralizePostFx || config.EnablePostFxSafetyGuard ? SrpVolumePostFxScanner.CreateForUnity() : null;
            var featureScanner = config.NeutralizePostFx ? SrpRendererFeatureScanner.CreateForUnity() : null;
            var hdrpScanner = config.NeutralizePostFx ? SrpHdrpFrameSettingsScanner.CreateForUnity() : null;
            var legacyScanner = config.NeutralizePostFx ? SrpLegacyPostProcessScanner.CreateForUnity() : null;
            var reuse = SrpStereoReuse.ForUnity(config, chokepoint, hooks?.Globals, hooks?.Shadows, hooks);
            var host = new SrpCoordinatorRuntimeHost(config, chokepoint, scanner, featureScanner,
                hdrpScanner, legacyScanner, reuse, logWarning, logInfo, 120, stack);
#if !NETCOREAPP
            if (config.AllowSharedLayout)
            {
                try
                {
                    var asset = UnityPipelineAccess.Read(UnityPipelineAccess.GetPipeline);
                    var renderer = HdrpXrLayout.TryCreateCoordinated(asset, host, logInfo);
                    if (renderer != null)
                        host.AttachLayout(asset, renderer);
                }
                catch (Exception ex)
                {
                    logWarning?.Invoke("SRP_XRLAYOUT mode=FallbackSingleContext reason=" + ex.GetType().Name);
                }
            }
#endif
            return host;
        }

        internal static SrpCoordinatorRuntimeHost CreateForTargets(
            SrpCoordinatorConfig config,
            SrpBindingTargets targets,
            Action<string> logWarning = null,
            SrpVolumePostFxScanner volumeScanner = null,
            SrpLightFingerprintProvider lightFingerprintProvider = null,
            SrpRendererFeatureScanner rendererFeatureScanner = null,
            Action<string> logInfo = null,
            int checkpointIntervalPairs = 120,
            SrpHdrpFrameSettingsScanner hdrpFrameSettingsScanner = null,
            SrpLegacyPostProcessScanner legacyPostProcessScanner = null,
            UnitySrpShadowMapHandoff shadowMapHandoff = null,
            ISrpShadowPassSuppressor shadowPassSuppressor = null,
            SrpCullBridge rightEyeCullConsumer = null,
            SrpCameraStackClassifier cameraStackClassifier = null,
            SrpDynamicResolutionGuard dynamicResolutionGuard = null,
            SrpOverlayStackStereoCoordinator overlayStackStereoCoordinator = null,
            SrpMsaaAndHdrTargetGuard msaaAndHdrTargetGuard = null,
            SrpSinglePassStereoCapabilityDetector singlePassStereoDetector = null,
            SrpStereoDiagnosticTelemetryExporter telemetryExporter = null,
            SrpPostFxStereoSafetyGuard postFxSafetyGuard = null,
            SrpRenderScaleAndViewportGuard renderScaleGuard = null,
            SrpStereoProjectionParityGuard projectionParityGuard = null,
            SrpShaderKeywordAndGlobalStateGuard shaderGlobalStateGuard = null,
            SrpStereoQualityPresetController qualityPresetController = null,
            SrpStereoFoveationPolicyAdapter foveationPolicyAdapter = null)
        {
            if (!config.Enabled) return null;
            return new SrpCoordinatorRuntimeHost(config, new SrpDispatchChokepoint(targets),
                volumeScanner, rendererFeatureScanner, hdrpFrameSettingsScanner, legacyPostProcessScanner,
                new SrpStereoReuse(config, lightFingerprintProvider, shadowMapHandoff, shadowPassSuppressor, rightEyeCullConsumer),
                logWarning, logInfo, checkpointIntervalPairs,
                cameraStackClassifier, dynamicResolutionGuard, overlayStackStereoCoordinator,
                msaaAndHdrTargetGuard, singlePassStereoDetector, telemetryExporter, postFxSafetyGuard,
                renderScaleGuard, projectionParityGuard, shaderGlobalStateGuard, qualityPresetController,
                foveationPolicyAdapter);
        }

        SrpCoordinatorRuntimeHost(
            SrpCoordinatorConfig config,
            SrpDispatchChokepoint chokepoint,
            SrpVolumePostFxScanner volumeScanner,
            SrpRendererFeatureScanner rendererFeatureScanner,
            SrpHdrpFrameSettingsScanner hdrpFrameSettingsScanner,
            SrpLegacyPostProcessScanner legacyPostProcessScanner,
            SrpStereoReuse reuse,
            Action<string> logWarning,
            Action<string> logInfo,
            int checkpointIntervalPairs,
            SrpCameraStackClassifier cameraStackClassifier = null,
            SrpDynamicResolutionGuard dynamicResolutionGuard = null,
            SrpOverlayStackStereoCoordinator overlayStackStereoCoordinator = null,
            SrpMsaaAndHdrTargetGuard msaaAndHdrTargetGuard = null,
            SrpSinglePassStereoCapabilityDetector singlePassStereoDetector = null,
            SrpStereoDiagnosticTelemetryExporter telemetryExporter = null,
            SrpPostFxStereoSafetyGuard postFxSafetyGuard = null,
            SrpRenderScaleAndViewportGuard renderScaleGuard = null,
            SrpStereoProjectionParityGuard projectionParityGuard = null,
            SrpShaderKeywordAndGlobalStateGuard shaderGlobalStateGuard = null,
            SrpStereoQualityPresetController qualityPresetController = null,
            SrpStereoFoveationPolicyAdapter foveationPolicyAdapter = null)
        {
            this.config = config;
            this.reuse = reuse;
            // Resolve each opt-in once for both factories. Injected components remain caller-owned.
            this.cameraStackClassifier = cameraStackClassifier ?? SrpCameraStackClassifier.CreateForUnity();
            if (config.EnableDynamicResolutionGuard)
                this.dynamicResolutionGuard = dynamicResolutionGuard ??
                    SrpDynamicResolutionGuard.CreateForUnity();
            if (config.EnableOverlayStackStereo)
                this.overlayStackStereoCoordinator = overlayStackStereoCoordinator ??
                    new SrpOverlayStackStereoCoordinator(new SrpOverlayStackStereoConfig(true), this.cameraStackClassifier);
            if (config.EnableSinglePassStereoProbe && singlePassStereoDetector == null)
                singlePassStereoDetector = SrpSinglePassStereoCapabilityDetector.CreateForUnity(
                    new SrpSinglePassStereoProbeConfig(true), () => XrLayoutMode == SrpXrLayoutStereoMode.SinglePassInstanced);
            validation = new SrpPairValidation(config, msaaAndHdrTargetGuard, singlePassStereoDetector,
                renderScaleGuard, projectionParityGuard);
            quality = new SrpFrameQuality(config, qualityPresetController, foveationPolicyAdapter);
            if (config.EnableDiagnosticTelemetry)
                this.telemetryExporter = telemetryExporter ??
                    SrpStereoDiagnosticTelemetryExporter.CreateForUnity(new SrpTelemetryExporterConfig(true), logInfo);
            ownsTelemetryExporter = this.telemetryExporter != null && telemetryExporter == null;
            if (config.EnablePostFxSafetyGuard)
                this.postFxSafetyGuard = postFxSafetyGuard ??
                    SrpPostFxStereoSafetyGuard.CreateForUnity(new SrpPostFxSafetyGuardConfig(true));
            if (config.EnableShaderGlobalStateGuard)
                this.shaderGlobalStateGuard = shaderGlobalStateGuard ??
                    SrpShaderKeywordAndGlobalStateGuard.CreateForUnity(new SrpShaderStateGuardConfig(true));

            this.logWarning = logWarning;
            this.logInfo = logInfo;
            this.checkpointIntervalPairs = checkpointIntervalPairs > 0 ? checkpointIntervalPairs : 120;
            if (config.NeutralizePostFx || (this.postFxSafetyGuard != null && volumeScanner != null))
                targets = new SrpPostFxTargets(chokepoint, config.NeutralizePostFx, this.postFxSafetyGuard,
                    volumeScanner, rendererFeatureScanner, hdrpFrameSettingsScanner, legacyPostProcessScanner);
            var options = new SrpStereoCoordinatorOptions
            {
                EnablePostFxNeutralization = config.NeutralizePostFx,
                EnableSharedStereoCulling = config.SharedStereoCulling,
                EnableStereoShadowReuse = config.StereoShadowReuse
            };
            coordinator = new SrpStereoPipelineCoordinator(chokepoint, PostFx, null, null, options);
            var steps = new System.Collections.Generic.List<EyeStep>(4);
            if (this.dynamicResolutionGuard != null) steps.Add(BeginResolution);
            steps.Add(BeginPipeline);
            if (this.shaderGlobalStateGuard != null) steps.Add(BeginShader);
            if (this.postFxSafetyGuard != null && targets != null) steps.Add(BeginSafety);
            eyeSteps = steps.ToArray();
            coordinator.Attach();
            lastLoggedPipelineChangeCount = chokepoint.PipelineChangeCount;
        }

        // Optional BeginPair overload with zero-alloc L/R RenderTexture parity validation.
        // Never invokes GetNativeTexturePtr() per-frame; callers may supply creation-time
        // native texture IDs. Fails closed (returns inactive PairLease) on parity failure.
        public PairLease BeginPair(
            int frameCount,
            Camera camera,
            RigidPose leftPose,
            EyeFrustum leftFrustum,
            RigidPose rightPose,
            EyeFrustum rightFrustum,
            float shadowDistance,
            int cascadeCount,
            bool disableOcclusionCulling,
            RenderTexture leftEyeTarget,
            RenderTexture rightEyeTarget,
            out SrpEyeTargetParityResult parityResult,
            bool requireDepthBuffer = false,
            IntPtr leftNativeTexturePtr = default(IntPtr),
            IntPtr rightNativeTexturePtr = default(IntPtr),
            ISrpRightEyeCullConsumer rightEyeCullConsumer = null)
        {
            if (!CanBeginPair(camera))
            {
                parityResult = default(SrpEyeTargetParityResult);
                return default(PairLease);
            }

            parityResult = validation.Targets.Validate(
                leftEyeTarget,
                rightEyeTarget,
                camera,
                coordinator.Chokepoint.Descriptor.Kind,
                requireDepthBuffer,
                leftNativeTexturePtr,
                rightNativeTexturePtr);

            if (!validation.AcceptTargets(new PairLease(this, pairGeneration, false), parityResult))
                return default;
            return BeginPair(frameCount, camera, leftPose, leftFrustum, rightPose, rightFrustum,
                shadowDistance, cascadeCount, disableOcclusionCulling, rightEyeCullConsumer);
        }

        public PairLease BeginPair(
            int frameCount,
            Camera camera,
            RigidPose leftPose,
            EyeFrustum leftFrustum,
            RigidPose rightPose,
            EyeFrustum rightFrustum,
            float shadowDistance,
            int cascadeCount,
            bool disableOcclusionCulling,
            ISrpRightEyeCullConsumer rightEyeCullConsumer = null)
        {
            if (!CanBeginPair(camera)) return default;
            changingPair = true;
            try
            {
                targets?.ScanSource(camera);
                if (cameraStackClassifier != null)
                {
                    var pipelineKind = targets != null
                        ? coordinator.Chokepoint.CachedDescriptor.Kind
                        : coordinator.Chokepoint.Descriptor.Kind;
                    lastCameraClassification = cameraStackClassifier.Classify(
                        camera,
                        pipelineKind);
                    if (lastCameraClassification.OverlayCount > 0)
                        overlayCamerasObserved += lastCameraClassification.OverlayCount;
                }
                else
                {
                    lastCameraClassification = default(SrpCameraClassification);
                }
                validation.Expect(camera, coordinator.Chokepoint.CachedDescriptor.Kind);
                reuse.BeginPair(coordinator, rightEyeCullConsumer, frameCount, camera, leftPose, leftFrustum,
                    rightPose, rightFrustum, shadowDistance, cascadeCount, disableOcclusionCulling);
                pairActive = true;
                ++pairsStarted;
                long gen = ++pairGeneration;
                var lease = new PairLease(this, gen);
                if (!validation.Probe(lease)) return default;
                MaybeLogPipelineSwapDiagnostics();
                if (!IsCurrentPair(gen))
                    return default(PairLease);
                return lease;
            }
            catch (Exception ex)
            {
                TripFault("BeginPair", ex);
                return default;
            }
            finally { changingPair = false; }
        }

        bool CanBeginPair(Camera camera) =>
            Active && !LayoutOwned && !changingPair && !changingEye && !pairActive && camera != null;

        struct EyeSetup
        {
            internal long Pair, Generation;
            internal int Index, Frame, Cascades;
            internal Camera Camera;
            internal float ShadowDistance;
            internal ulong LightHash;
            internal bool Shadows, DisableOcclusion;
            internal ISrpShadowCascadeSink Sink;
        }

        bool BeginResolution(in EyeSetup eye)
        {
            var scope = dynamicResolutionGuard.BeginScope(eye.Camera);
            bool current = IsCurrentPair(eye.Pair);
            return scope.Active ? KeepFeature(resolution, scope, current) : current;
        }

        bool BeginPipeline(in EyeSetup eye)
        {
            var scope = reuse.BeginEye(coordinator, eye.Index, eye.Camera, eye.Frame, eye.ShadowDistance,
                eye.Cascades, eye.LightHash, eye.Shadows, eye.DisableOcclusion, eye.Sink, out var lightId);
            if (!KeepFeature(pipeline, scope, IsCurrentPair(eye.Pair))) return false;
            // Publish the cleanup before callbacks that can partially bind or revoke the pair.
            renderer.Push(ref activeFeatures, new SrpStereoReuse.EyeScope(reuse, eye.Index));
            reuse.BindEye(coordinator, scope, eye.Pair, eye.Index, eye.Camera, eye.Frame, lightId);
            if (!IsCurrentPair(eye.Pair)) return false;
            activeEyeCamera = eye.Camera;
            activeEyeIndex = eye.Index;
            activeEyeCullAction = scope.CullDecision.Action;
            if (eye.Index == 0)
            {
                leftCullFallback = scope.CullDecision.FallbackReason;
                rightCullFallback = null;
            }
            else rightCullFallback = scope.CullDecision.FallbackReason;
            eyeLeaseActive = true;
            eyeLeaseGeneration = eye.Generation;
            return true;
        }

        bool BeginShader(in EyeSetup eye)
        {
            if (!shaderGlobalStateGuard.IsReady) return IsCurrentEye(eye.Generation, eye.Camera);
            var scope = shaderGlobalStateGuard.BeginEye(eye.Index, setStereoEyeIndex: true);
            bool current = IsCurrentEye(eye.Generation, eye.Camera);
            return scope.Active ? KeepFeature(shader, scope, current) : current;
        }

        bool BeginSafety(in EyeSetup eye)
        {
            var components = targets.SafetyComponents;
            if (components != null && components.Count > 0)
                TryBeginEyePostFxSafetyScope(eye.Camera, components, components.Count);
            return IsCurrentEye(eye.Generation, eye.Camera);
        }

        public EyeLease BeginEye(
            int eyeIndex,
            Camera camera,
            int frameCount,
            float shadowDistance,
            int cascadeCount,
            ulong lightStateHash,
            bool shadowsEnabled,
            bool disableOcclusionCulling,
            ISrpShadowCascadeSink shadowSink = null)
        {
            if (!Active || !pairActive || LayoutOwned || eyeLeaseActive || changingEye || changingPair || camera == null)
                return default(EyeLease);

            changingEye = true;
            long pair = pairGeneration;
            try
            {
                reuse.CheckRenderer(coordinator);
                targets?.ScanEye(eyeIndex, camera);
                if (!IsCurrentPair(pair)) return default;
                if (!validation.ObserveEye(new PairLease(this, pair), eyeIndex, camera)) return default;
                var eye = new EyeSetup
                {
                    Pair = pair, Generation = eyeLeaseGeneration + 1, Index = eyeIndex, Camera = camera,
                    Frame = frameCount, ShadowDistance = shadowDistance, Cascades = cascadeCount,
                    LightHash = lightStateHash, Shadows = shadowsEnabled, DisableOcclusion = disableOcclusionCulling,
                    Sink = shadowSink
                };
                foreach (var begin in eyeSteps)
                    if (!begin(in eye)) return default;
                return new EyeLease(this, pipeline.Scope.CullDecision.CullToken, eye.Generation, eyeIndex);
            }
            catch (Exception ex)
            {
                CloseEyeLease();
                RecordEyeFailure("BeginEye", ex, EyeFeature.Pipeline);
                return default;
            }
            finally { changingEye = false; }
        }

        // Zero-allocation snapshot of all coordinator, scanner, Post-FX, culling,
        // shadow-reuse, and fault/rollback telemetry. Returns false after Dispose().
        public bool TryReadDiagnostics(out SrpCoordinatorDiagnostics snapshot)
        {
            if (disposed)
            {
                snapshot = default(SrpCoordinatorDiagnostics);
                return false;
            }

            snapshot = BuildDiagnosticsSnapshot();
            return true;
        }

        SrpCoordinatorDiagnostics BuildDiagnosticsSnapshot()
        {
            var postReport = PostFx?.GetReport() ?? default;
            var qualityRec = CurrentQuality;
            var performance = PerformancePresets;
            var choke = coordinator.Chokepoint;
            var cull = coordinator.CullSession;
            var shadow = coordinator.ShadowController;
            var bridge = reuse.SingleContextBridge ?? XrLayout;

            return new SrpCoordinatorDiagnostics(
                choke.Descriptor.Kind,
                Active,
                faulted,
                LastVolumeScan.VolumesInspected,
                LastVolumeScan.ProfilesScanned,
                LastVolumeScan.HazardsRegistered,
                LastRendererFeatureScan.FeaturesInspected,
                LastRendererFeatureScan.HazardsRegistered,
                postReport.RegisteredTargets,
                postReport.ActiveSuppressed,
                postReport.GameMutatedCount,
                pairsStarted,
                cull.SharedCullHits,
                cull.Fallbacks,
                shadow.ShadowPassesSaved,
                shadow.FallbackCount,
                rollbackCount,
                faultCount,
                choke.EventCount,
                choke.PipelineChangeCount,
                LastHdrpFrameSettingsScan.TargetsRegistered,
                LastLegacyPostProcessScan.TargetsRegistered,
                reuse.ShadowsCaptured,
                reuse.ShadowsApplied,
                HasActiveShadowHandoff,
                reuse.CullsCaptured,
                reuse.CullsApplied,
                HasActiveCullReuse,
                validation.Targets.FailedChecks,
                validation.Targets.LastIssues,
                overlayCamerasObserved,
                cameraStackOverflows,
                DynamicResolutionScopesApplied,
                DynamicResolutionRollbackFailures,
                OverlayStereoScopesApplied,
                OverlayStereoRollbackFailures,
                MsaaHdrMismatches,
                LastMsaaHdrStatus,
                LastMsaaHdrFlags,
                LastStereoCapability,
                LastStereoCapabilityFlags,
                PostFxScopesApplied,
                PostFxRollbackFailures,
                RenderScaleChecks,
                RenderScaleFailures,
                LastRenderScaleStatus,
                LastRenderScaleFlags,
                ProjectionParityChecks,
                ProjectionParityFailures,
                LastProjectionParityStatus,
                LastProjectionParityFlags,
                ShaderStateScopesApplied,
                ShaderStateRollbackFailures,
                qualityRec.Preset,
                qualityRec.Headroom,
                qualityRec.RenderScale,
                qualityRec.MaxMsaaSamples,
                LastFoveationTier,
                LastFoveationAggressiveness,
                performance != null ? performance.PairSamples : 0,
                performance != null ? performance.Scale.ApplyCount : 0,
                bridge?.PairsCompleted ?? 0, bridge?.Fallbacks ?? 0,
                leftCullFallback, rightCullFallback);
        }

        public bool TryRecordStereoFrameTimeMs(float frameTimeMs, out SrpStereoQualityRecommendation recommendation) =>
            quality.Record(Active, frameTimeMs, out recommendation);

        public bool TryEvaluateFoveationPolicy(ref SrpStereoQualityRecommendation recommendation,
            out SrpStereoFoveationDecision decision)
        {
            decision = default;
            return Active && quality.Foveation != null && quality.Foveation.Evaluate(ref recommendation, out decision);
        }

        public bool TrySetFoveationAggressiveness(SrpFoveationAggressiveness mode) =>
            Active && quality.Foveation?.SetAggressiveness(mode) == true;

        public bool TrySetQualityPreset(SrpStereoQualityPreset preset) =>
            Active && quality.Controller?.SetPreset(preset) == true;

        public bool TryCheckPairStereoProjectionParity(Camera leftEyeCamera, Camera rightEyeCamera,
            out SrpStereoProjectionParityResult result) =>
            validation.CheckProjection(new PairLease(this, pairGeneration), leftEyeCamera, rightEyeCamera, null, out result);

        public bool TryCheckPairStereoProjectionParity(Camera leftEyeCamera, Camera rightEyeCamera,
            float worldUnitsPerMeter, out SrpStereoProjectionParityResult result) =>
            validation.CheckProjection(new PairLease(this, pairGeneration), leftEyeCamera, rightEyeCamera, worldUnitsPerMeter, out result);

        public bool TryCheckPairRenderScaleAndViewport(Camera leftEyeCamera, Camera rightEyeCamera,
            out SrpRenderScaleCheckResult result) =>
            validation.CheckScale(new PairLease(this, pairGeneration), leftEyeCamera, rightEyeCamera, out result);

        public bool TryBeginEyePostFxSafetyScope(Camera eyeCamera, object[] components, int count) =>
            TryBeginEyePostFxSafetyScope(eyeCamera, (System.Collections.IList)components, count);

        bool TryBeginEyePostFxSafetyScope(Camera eyeCamera, System.Collections.IList components, int count)
        {
            long generation = eyeLeaseGeneration;
            if (postFxSafetyGuard == null || safety.Active ||
                !IsCurrentEye(generation, eyeCamera)) return false;

            try
            {
                var scope = postFxSafetyGuard.BeginScope(components, count);
                return scope.Active && KeepFeature(safety,
                    scope, IsCurrentEye(generation, eyeCamera) && !safety.Active);
            }
            catch (Exception ex)
            {
                RecordEyeFailure("BeginEyePostFxSafety", ex, EyeFeature.PostFxSafety);
                return false;
            }
        }

        // Begins a reversible per-eye overlay-stack stereo pose/projection scope within the active
        // EyeLease. Strictly opt-in (EnableOverlayStackStereo), enforces explicit ResetToAutomatic /
        // RestoreCapturedMatrix restore modes (failing closed on Unspecified or out-of-range values),
        // and ties transactional restoration into EndEye(), EndPair(), TripFault(), and Dispose().
        public bool TryBeginEyeOverlayStereo(
            Camera baseCamera,
            Vector3 eyePosition,
            Quaternion eyeRotation,
            Matrix4x4 eyeProjection,
            SrpOverlayMatrixRestoreMode projectionRestoreMode,
            bool applyWorldToCameraMatrix = false,
            Matrix4x4 eyeWorldToCamera = default(Matrix4x4),
            SrpOverlayMatrixRestoreMode viewRestoreMode = SrpOverlayMatrixRestoreMode.Unspecified)
        {
            long generation = eyeLeaseGeneration;
            if (overlayStackStereoCoordinator == null || overlay.Active ||
                !IsCurrentEye(generation, baseCamera)) return false;

            try
            {
                var scope = overlayStackStereoCoordinator.BeginEye(
                    baseCamera,
                    eyePosition,
                    eyeRotation,
                    eyeProjection,
                    projectionRestoreMode,
                    applyWorldToCameraMatrix,
                    eyeWorldToCamera,
                    viewRestoreMode);
                return KeepOverlay(scope, generation, baseCamera);
            }
            catch (Exception ex)
            {
                RecordEyeFailure("BeginEyeOverlayStereo", ex, EyeFeature.OverlayStereo);
                return false;
            }
        }

        bool KeepOverlay(SrpOverlayStackStereoCoordinator.EyeScope scope, long generation, Camera camera)
        {
            if (scope.Overflowed) ++cameraStackOverflows;
            return scope.Active && KeepFeature(overlay,
                scope, IsCurrentEye(generation, camera) && !overlay.Active);
        }

        // Classifies a camera (WorldBase / Overlay / OffscreenTarget / Inactive) against the
        // active pipeline descriptor using the host's cached zero-alloc classifier.
        // Returns default when host is inactive/disposed (zero cost).
        public SrpCameraClassification ClassifyCamera(Camera camera, Camera stackBaseCamera = null)
        {
            if (!Active || cameraStackClassifier == null || camera == null)
                return default(SrpCameraClassification);
            return cameraStackClassifier.Classify(
                camera,
                coordinator.Chokepoint.Descriptor.Kind,
                stackBaseCamera);
        }

        // Reads the URP overlay camera stack for baseCamera into destination without allocating.
        // Preserves overflow refusal semantics: returns false with truncated=true and requiredCount
        // when more eligible overlays exist than destination.Length, and increments CameraStackOverflows.
        public bool TryReadOverlayStack(
            Camera baseCamera,
            Camera[] destination,
            out int writtenCount,
            out int requiredCount,
            out bool truncated)
        {
            if (!Active || cameraStackClassifier == null || baseCamera == null)
            {
                writtenCount = 0;
                requiredCount = 0;
                truncated = false;
                return false;
            }
            bool ok = cameraStackClassifier.TryReadOverlayStack(
                baseCamera,
                destination,
                out writtenCount,
                out requiredCount,
                out truncated);
            if (!ok && truncated)
                ++cameraStackOverflows;
            return ok;
        }

        // Zero-allocation cadence check for periodic checkpoint logging (first pair and every intervalPairs).
        public bool ShouldLogCheckpoint(long pairNumber, int intervalPairs = 120)
        {
            if (disposed || pairNumber <= 0 || intervalPairs <= 0) return false;
            return pairNumber == 1 || (pairNumber % intervalPairs) == 0;
        }

        void MaybeLogPipelineSwapDiagnostics()
        {
            int changes = coordinator.Chokepoint.PipelineChangeCount;
            if (changes == lastLoggedPipelineChangeCount) return;
            lastLoggedPipelineChangeCount = changes;
            LogDiagnostics();
        }

        void MaybeLogPairCheckpoint()
        {
            if (logInfo == null || disposed) return;
            long pair = pairsStarted;
            if (pair == lastLoggedCheckpointPair || !ShouldLogCheckpoint(pair, checkpointIntervalPairs))
                return;
            lastLoggedCheckpointPair = pair;
            LogDiagnostics();
        }

        void LogDiagnostics()
        {
            if (logInfo == null || disposed) return;
            try { logInfo(SrpCoordinatorDiagnostics.FormatLine(BuildDiagnosticsSnapshot())); }
            catch { }
        }

        bool IsCurrentPair(long generation, bool started = true) =>
            Active && started == pairActive && generation == pairGeneration;

        bool IsCurrentEyeLease(long generation) => Active && eyeLeaseActive && generation == eyeLeaseGeneration;

        bool IsCurrentEye(long generation, Camera camera) =>
            IsCurrentEyeLease(generation) && ReferenceEquals(camera, activeEyeCamera);

        void EndEye(long generation)
        {
            if (!IsCurrentEyeLease(generation)) return;
            changingEye = true;
            CloseEyeLease();
            try { FinishRestores("EndEye", RestoreScopes()); }
            finally { changingEye = false; }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            EndSession(null, null);
        }

        void CommitLeftEye(long generation)
        {
            if (!IsCurrentEyeLease(generation) || !reuse.HooksCurrent) return;
            var scope = pipeline.Scope;
            bool shadows;
            try
            {
                shadows = scope.ShadowDecision.Action == ShadowEyeAction.RenderAndCapture &&
                    reuse.CaptureShadows(pairGeneration);
            }
            catch (Exception ex) { TripFault("CommitLeftEyeCapture", ex); return; }
            // A renderer callback may have revoked the lease while capturing.
            if (!IsCurrentEyeLease(generation)) return;
            try { reuse.Commit(coordinator, scope.CullDecision.Action, shadows); }
            catch (Exception ex) { TripFault("CommitLeftEye", ex); }
        }

        void EndPair(long generation)
        {
            if (!pairActive || generation != pairGeneration) return;
            changingPair = true;
            RestoreFailure failures = null;
            try
            {
                failures = ReleasePair();
                coordinator.EndStereoFrame();
                MaybeLogPairCheckpoint();
                if (telemetryExporter != null && !disposed && !faulted)
                {
                    SrpCoordinatorDiagnostics diag;
                    if (TryReadDiagnostics(out diag))
                        telemetryExporter.Record(diag);
                }
            }
            catch (Exception ex)
            {
                TripFault("EndPair", failures?.Combine(ex) ?? ex);
                return;
            }
            finally { changingPair = false; }
            FinishRestores("EndPair", failures);
        }

        internal void RevertUnconsumedRightEyeCullHit()
        {
            if (!Active || !pairActive) return;
            var context = reuse.SingleContextCull;
            leftCullFallback = context?.NativeLeftRefusal ?? leftCullFallback;
            rightCullFallback = context?.NativeRightRefusal ?? rightCullFallback;
            try { coordinator.CullSession.RevertRightEyeReuse(); }
            catch { }
        }

        internal bool TryCommitAndBindSingleContextRightEyeCull(Camera rightEyeCamera, int frameCount, bool disableOcclusion)
        {
            if (!Active || !pairActive || !eyeLeaseActive || activeEyeIndex != 0 || changingEye || !reuse.HooksCurrent)
                return false;
            try
            {
                return reuse.TryPrebindRightEyeCull(coordinator, activeEyeCullAction, rightEyeCamera, frameCount, disableOcclusion);
            }
            catch (Exception ex)
            {
                TripFault("SingleContextPrebindRightEyeCull", ex);
                return false;
            }
        }

        void CloseEyeLease()
        {
            eyeLeaseActive = false;
            activeEyeCamera = null;
            activeEyeIndex = -1;
            activeEyeCullAction = StereoCullAction.FallbackPerEyeCull;
        }

        // Revoke leases before invoking any restore callbacks. The pair owns
        // captures that must survive the left eye but never the next pair.
        RestoreFailure ReleasePair()
        {
            pairActive = false;
            if (XrLayout?.LastRenderFaulted == true)
            {
                XrLayout.Dispose();
                XrLayout = null;
            }
            CloseEyeLease();
            reuse.LastCullToken = 0;
            validation.EndPair();
            var failures = RestoreScopes();
            reuse.ReleasePair(coordinator);
            return failures;
        }

        // Setters can end the eye, rotate its lease or dispose the whole host.
        // Never transfer such a scope to a different camera or a later generation.
        bool KeepFeature<T>(SrpEyeSlot<T> slot, T scope, bool current) where T : struct, IDisposable
        {
            if (current)
            {
                slot.Push(ref activeFeatures, scope);
                return true;
            }
            try { scope.Dispose(); }
            catch (Exception ex)
            {
                RecordEyeFailure("BeginEye" + slot.Feature + "ReentrantRestore", ex, slot.Feature);
            }
            return false;
        }

        void RecordEyeFailure(string stage, Exception error, EyeFeature feature)
        {
            ++rollbackCount;
            if (!disposed && !faulted)
            {
                TripFault(stage, error);
                return;
            }
            LastFaultException = SrpFeatureLifetime.Combine(feature, LastFaultException, error);
            if (string.IsNullOrEmpty(LastFaultMessage))
                LastFaultMessage = stage + ": " + error.Message;
        }

        // Only failures allocate. EndPair can still supply a primary error after unwind.
        sealed class RestoreFailure
        {
            public EyeFeature Feature;
            public Exception Error;
            public RestoreFailure Previous;
            public EyeFeature First => Previous == null ? Feature : Previous.First;
            public Exception Combine(Exception primary) =>
                SrpFeatureLifetime.Combine(Feature, Previous == null ? primary : Previous.Combine(primary), Error);
        }

        void FinishRestores(string stage, RestoreFailure failure)
        {
            if (failure == null) return;
            if (!disposed && !faulted)
                TripFault(stage + failure.First + "Restore", failure.Combine(null));
            else
            {
                LastFaultException = failure.Combine(LastFaultException);
                LastFaultMessage = stage + failure.Feature + "Restore: " + LastFaultException.Message;
            }
        }

        RestoreFailure RestoreScopes()
        {
            RestoreFailure failures = null;
            while (activeFeatures != null)
            {
                var slot = activeFeatures;
                var feature = slot.Feature;
                try { SrpEyeSlot.Pop(ref activeFeatures); }
                catch (Exception ex)
                {
                    // Pipeline and renderer errors are primary even though the inner
                    // feature scopes unwind first. Keep their typed rollback errors.
                    if (slot.Primary)
                        failures = new RestoreFailure { Feature = feature, Error = failures?.Combine(ex) ?? ex };
                    else
                        failures = new RestoreFailure { Feature = feature, Error = ex, Previous = failures };
                    // Dispose callbacks can inspect failures from earlier scopes.
                    if (disposed)
                    {
                        FinishRestores("Dispose", failures);
                        failures = null;
                    }
                }
            }
            return failures;
        }

        public void InvalidatePostFxScan()
        {
            targets?.Invalidate();
            cameraStackClassifier?.ClearCache();
        }

        void TripFault(string stage, Exception ex)
        {
            ++faultCount;
            if (faulted) return;
            faulted = true;
            EndSession(stage, ex);
            try { logWarning?.Invoke("SRP_COORDINATOR_FAIL_CLOSED stage=" + stage + " error=" + LastFaultException.Message); }
            catch { }
        }

        void EndSession(string stage, Exception fault)
        {
            XrLayout?.Dispose();
            XrLayout = null;
            validation.Reset();
            var failures = ReleasePair();
            quality.Dispose();
            reuse.Dispose();
            if (fault != null)
            {
                InvalidatePostFxScan();
                LastFaultException = failures?.Combine(fault) ?? fault;
                LastFaultMessage = stage + ": " + LastFaultException.Message;
                if (logInfo != null && !disposed)
                {
                    try { logInfo(SrpCoordinatorDiagnostics.FormatLine(BuildDiagnosticsSnapshot())); }
                    catch { }
                }
            }
            else
            {
                targets?.ClearCameraCaches();
                cameraStackClassifier?.ClearCache();
            }

            try
            {
                if (telemetryExporter != null && (fault == null || !disposed) &&
                    telemetryExporter.Record(BuildDiagnosticsSnapshot()) == SrpTelemetryTransitionReason.None)
                    telemetryExporter.Flush();
            }
            catch { }
            finally
            {
                if (fault == null && ownsTelemetryExporter)
                {
                    try { telemetryExporter?.Dispose(); } catch { }
                }
                try { coordinator.Dispose(); } catch { }
            }
        }
    }
}
