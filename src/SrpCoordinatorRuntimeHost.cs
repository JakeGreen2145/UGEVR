using System;
using UnityEngine;

namespace Ugevr
{
    public readonly struct SrpCoordinatorConfig
    {
        public const string EnvEnableCoordinator = "UGEVR_SRP_COORDINATOR";
        public const string EnvNeutralizePostFx = "UGEVR_SRP_NEUTRALIZE_POSTFX";
        public const string EnvPostFxAlias = "UGEVR_SRP_POSTFX";
        public const string EnvStereoReuse = "UGEVR_SRP_STEREO_REUSE";
        public const string EnvSharedStereoCulling = "UGEVR_SRP_SHARED_CULLING";
        public const string EnvCullReuseAlias = "UGEVR_SRP_CULL_REUSE";
        public const string EnvStereoShadowReuse = "UGEVR_SRP_SHADOW_REUSE";
        public const string EnvLockDynamicRes = "UGEVR_SRP_LOCK_DYNAMIC_RES";
        public const string EnvEnableOverlayStereo = SrpOverlayStackStereoConfig.EnvEnableOverlayStereo;
        public const string EnvEnableMsaaGuard = SrpMsaaAndHdrTargetGuardConfig.EnvEnableMsaaGuard;
        public const string EnvEnableSpiProbe = SrpSinglePassStereoProbeConfig.EnvEnableSpiProbe;
        public const string EnvEnableTelemetry = SrpTelemetryExporterConfig.EnvEnableTelemetry;
        public const string EnvEnablePostFxGuard = SrpPostFxSafetyGuardConfig.EnvEnablePostFxGuard;
        public const string EnvEnableRenderScaleGuard = SrpRenderScaleGuardConfig.EnvEnableRenderScaleGuard;
        public const string EnvEnableProjectionParityGuard = SrpStereoProjectionParityConfig.EnvEnableProjectionParityGuard;
        public const string EnvEnableShaderStateGuard = SrpShaderStateGuardConfig.EnvEnableShaderStateGuard;
        public const string EnvEnableQualityPreset = SrpStereoQualityPresetConfig.EnvEnableQualityPreset;
        public const string EnvEnableFoveationPolicy = SrpStereoFoveationPolicyConfig.EnvEnableFoveationPolicy;
        public const string EnvSingleContextStereo = "UGEVR_SRP_SINGLE_CONTEXT_STEREO";

        // Directly constructed configs can still inherit an install-time preset.
        // A resolved config already applied it, including both individual refusals.
        internal readonly bool ReuseResolved;
        public readonly bool Enabled;
        public readonly bool NeutralizePostFx;
        public readonly bool SharedStereoCulling;
        public bool EnableCullReuse => SharedStereoCulling;
        public readonly bool StereoShadowReuse;
        public bool EnableShadowReuse => StereoShadowReuse;
        public readonly bool EnableDynamicResolutionGuard;
        public readonly bool EnableOverlayStackStereo;
        public readonly bool EnableMsaaAndHdrGuard;
        public readonly bool EnableSinglePassStereoProbe;
        public readonly bool EnableDiagnosticTelemetry;
        public readonly bool EnablePostFxSafetyGuard;
        public readonly bool EnableRenderScaleGuard;
        public readonly bool EnableProjectionParityGuard;
        public readonly bool EnableShaderGlobalStateGuard;
        public readonly bool EnableQualityPresetController;
        public readonly bool EnableFoveationPolicyAdapter;
        public readonly bool SingleContextStereo;

        public SrpCoordinatorConfig(
            bool enabled,
            bool neutralizePostFx,
            bool sharedStereoCulling,
            bool stereoShadowReuse,
            bool enableDynamicResolutionGuard = false,
            bool enableOverlayStackStereo = false,
            bool enableMsaaAndHdrGuard = false,
            bool enableSinglePassStereoProbe = false,
            bool enableDiagnosticTelemetry = false,
            bool enablePostFxSafetyGuard = false,
            bool enableRenderScaleGuard = false,
            bool enableProjectionParityGuard = false,
            bool enableShaderGlobalStateGuard = false,
            bool enableQualityPresetController = false,
            bool enableFoveationPolicyAdapter = false,
            bool singleContextStereo = false)
        {
            ReuseResolved = false;
            Enabled = enabled;
            NeutralizePostFx = enabled && neutralizePostFx;
            SharedStereoCulling = enabled && sharedStereoCulling;
            StereoShadowReuse = enabled && stereoShadowReuse;
            EnableDynamicResolutionGuard = enabled && enableDynamicResolutionGuard;
            EnableOverlayStackStereo = enabled && enableOverlayStackStereo;
            EnableMsaaAndHdrGuard = enabled && enableMsaaAndHdrGuard;
            EnableSinglePassStereoProbe = enabled && enableSinglePassStereoProbe;
            EnableDiagnosticTelemetry = enabled && enableDiagnosticTelemetry;
            EnablePostFxSafetyGuard = enabled && enablePostFxSafetyGuard;
            EnableRenderScaleGuard = enabled && enableRenderScaleGuard;
            EnableProjectionParityGuard = enabled && enableProjectionParityGuard;
            EnableShaderGlobalStateGuard = enabled && enableShaderGlobalStateGuard;
            EnableQualityPresetController = enabled && enableQualityPresetController;
            EnableFoveationPolicyAdapter = enabled && enableFoveationPolicyAdapter;
            SingleContextStereo = enabled && singleContextStereo && (SharedStereoCulling || StereoShadowReuse);
        }

        public static SrpCoordinatorConfig Disabled => default(SrpCoordinatorConfig);

        public static SrpCoordinatorConfig Resolve(
            bool configEnabled,
            bool configNeutralizePostFx,
            bool configSharedCulling,
            bool configShadowReuse,
            Func<string, string> getEnv = null,
            bool configLockDynamicRes = false,
            bool configEnableOverlayStackStereo = false,
            bool configEnableMsaaAndHdrGuard = false,
            bool configEnableSinglePassStereoProbe = false,
            bool configEnableDiagnosticTelemetry = false,
            bool configEnablePostFxSafetyGuard = false,
            bool configEnableRenderScaleGuard = false,
            bool configEnableProjectionParityGuard = false,
            bool configEnableShaderGlobalStateGuard = false,
            bool configEnableQualityPresetController = false,
            bool configEnableFoveationPolicyAdapter = false,
            bool configSingleContextStereo = true)
        {
            if (!RuntimeSettings.Flag(EnvEnableCoordinator, configEnabled, getEnv)) return Disabled;
            var defaults = new SrpCoordinatorConfig(true, configNeutralizePostFx, configSharedCulling, configShadowReuse,
                configLockDynamicRes, configEnableOverlayStackStereo, configEnableMsaaAndHdrGuard,
                configEnableSinglePassStereoProbe, configEnableDiagnosticTelemetry, configEnablePostFxSafetyGuard,
                configEnableRenderScaleGuard, configEnableProjectionParityGuard, configEnableShaderGlobalStateGuard,
                configEnableQualityPresetController, configEnableFoveationPolicyAdapter, configSingleContextStereo);
            return new SrpCoordinatorConfig(defaults, getEnv);
        }

        SrpCoordinatorConfig(SrpCoordinatorConfig defaults, Func<string, string> read)
        {
            Enabled = true;
            ReuseResolved = true;
            bool? reuse = RuntimeSettings.ParseFlag(RuntimeSettings.Read(EnvStereoReuse, read));
            bool Flag(string key, bool fallback, string alias = null) => RuntimeSettings.Flag(key, fallback, read, alias);

            NeutralizePostFx = Flag(EnvNeutralizePostFx, defaults.NeutralizePostFx, EnvPostFxAlias);
            SharedStereoCulling = reuse != false && Flag(EnvSharedStereoCulling, reuse == true || defaults.SharedStereoCulling, EnvCullReuseAlias);
            StereoShadowReuse = reuse != false && Flag(EnvStereoShadowReuse, reuse == true || defaults.StereoShadowReuse);
            EnableDynamicResolutionGuard = Flag(EnvLockDynamicRes, defaults.EnableDynamicResolutionGuard);
            EnableOverlayStackStereo = Flag(EnvEnableOverlayStereo, defaults.EnableOverlayStackStereo);
            EnableMsaaAndHdrGuard = Flag(EnvEnableMsaaGuard, defaults.EnableMsaaAndHdrGuard);
            EnableSinglePassStereoProbe = Flag(EnvEnableSpiProbe, defaults.EnableSinglePassStereoProbe);
            EnableDiagnosticTelemetry = Flag(EnvEnableTelemetry, defaults.EnableDiagnosticTelemetry);
            EnablePostFxSafetyGuard = Flag(EnvEnablePostFxGuard, defaults.EnablePostFxSafetyGuard);
            EnableRenderScaleGuard = Flag(EnvEnableRenderScaleGuard, defaults.EnableRenderScaleGuard);
            EnableProjectionParityGuard = Flag(EnvEnableProjectionParityGuard, defaults.EnableProjectionParityGuard);
            EnableShaderGlobalStateGuard = Flag(EnvEnableShaderStateGuard, defaults.EnableShaderGlobalStateGuard);
            EnableQualityPresetController = Flag(EnvEnableQualityPreset, defaults.EnableQualityPresetController);
            EnableFoveationPolicyAdapter = Flag(EnvEnableFoveationPolicy, defaults.EnableFoveationPolicyAdapter);
            SingleContextStereo = (SharedStereoCulling || StereoShadowReuse) && Flag(EnvSingleContextStereo, defaults.SingleContextStereo);
        }
    }

    // Installed on the Unity main thread before Injector initialization by a
    // renderer integration. Camera events alone expose neither the result of
    // context.Cull nor a way to omit only the shadow caster pass.
    public sealed class SrpRendererHooks : IDisposable
    {
        static SrpRendererHooks installed;
        readonly object asset;
        internal readonly ISrpCullResultsBridge Cull;
        internal readonly ISrpShadowGlobalBridge Globals;
        internal readonly ISrpShadowPassSuppressor Shadows;
        internal readonly ISrpSingleContextStereoBridge SingleContext;

        public SrpRendererHooks(object pipelineAsset, ISrpCullResultsBridge cull,
            ISrpShadowGlobalBridge globals, ISrpShadowPassSuppressor shadows,
            ISrpSingleContextStereoBridge singleContext = null)
        {
            var kind = SrpPipelineClassifier.ClassifyAsset(pipelineAsset);
            if (kind != RenderPipelineKind.Universal && kind != RenderPipelineKind.HighDefinition)
                throw new ArgumentException("Expected a URP or HDRP asset.");
            if ((globals == null) != (shadows == null))
                throw new ArgumentException("Shadow hooks require both atlas access and generation-only suppression.");
            if (installed != null) throw new InvalidOperationException("SRP hooks already installed.");
            asset = pipelineAsset;
            Cull = cull;
            Globals = globals;
            Shadows = shadows;
            SingleContext = singleContext;
            installed = this;
        }

        internal bool Current => ReferenceEquals(installed, this) && UnityPipelineAccess.GetPipeline != null &&
            UnityPipelineAccess.IsCurrent(asset);

        internal static SrpRendererHooks CurrentHooks => installed != null && installed.Current ? installed : null;

        public void Dispose()
        {
            if (ReferenceEquals(installed, this)) installed = null;
        }
    }

    // Explicit consumer contract for right-eye stereo culling handoff (e.g. SRP
    // ScriptableRenderContext reusing Left eye's CullingResults). Shared stereo culling
    // stays inactive unless a real right-eye consumer is wired.
    public interface ISrpRightEyeCullConsumer
    {
        bool ConsumeCullToken(ulong cullToken);
    }

    // Reusable, zero-allocation transactional culling sink targeting UnityEngine.Camera.cullingMatrix.
    // Snapshots prior culling matrix (including automatic vs explicit override state) in BeginUpdate()
    // and restores exact prior state on partial failure, downstream Post-FX failure, or EyeScope.Dispose().
    public sealed class UnityCameraCullingSink : ISrpCullingParametersSink
    {
        Camera target;
        bool hasSnapshot;
        bool wasAutomatic;
        Matrix4x4 savedCulling;
        int lastPlaneCount;

        public int LastPlaneCount => lastPlaneCount;
        public bool HasActiveSnapshot => hasSnapshot;

        public void Bind(Camera camera)
        {
            if (hasSnapshot)
                throw new InvalidOperationException("Cannot rebind UnityCameraCullingSink while a snapshot is active.");
            target = camera;
        }

        public void BeginUpdate()
        {
            if (target == null)
                throw new InvalidOperationException("UnityCameraCullingSink is not bound to a Camera.");
            if (hasSnapshot)
                throw new InvalidOperationException("Nested UnityCameraCullingSink.BeginUpdate() is not supported.");

            savedCulling = target.cullingMatrix;
            target.ResetCullingMatrix();
            wasAutomatic = UnityValue.ExactFiniteMatrixEqual(savedCulling, target.cullingMatrix);
            if (!wasAutomatic)
                target.cullingMatrix = savedCulling;
            hasSnapshot = true;
        }

        public void SetCullingPlaneCount(int count)
        {
            lastPlaneCount = count;
        }

        public void SetCullingPlane(int index, CullingPlane plane)
        {
            // Camera.cullingMatrix encodes the 6 frustum planes for Built-in/SRP Camera.Render().
        }

        public void SetCullingMatrix(float[] m)
        {
            if (target == null || !hasSnapshot)
                throw new InvalidOperationException("UnityCameraCullingSink.BeginUpdate() must precede SetCullingMatrix().");
            if (m == null || m.Length < 16)
                throw new ArgumentException("Expected 16-element column-major culling matrix.");

            var mat = new Matrix4x4();
            for (int col = 0; col < 4; ++col)
                for (int row = 0; row < 4; ++row)
                    mat[row, col] = m[row + 4 * col];
            target.cullingMatrix = mat;
        }

        public void Restore()
        {
            if (!hasSnapshot) return;
            hasSnapshot = false;
            if (target == null) return;
            if (wasAutomatic)
                target.ResetCullingMatrix();
            else
                target.cullingMatrix = savedCulling;
        }
    }

    internal partial struct StereoFrameExecutor
    {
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

            internal PairLease(SrpCoordinatorRuntimeHost owner, long generation)
            {
                this.owner = owner;
                this.generation = generation;
                Active = true;
            }

            internal bool Current => owner != null && owner.IsCurrentPair(generation);

            internal bool AcceptTargets(RenderTexture left, RenderTexture right) =>
                Current && owner.CheckFrameTargets(left, right);

            public void Dispose()
            {
                if (owner != null)
                {
                    var current = owner;
                    owner = null;
                    current.EndPair(generation);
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
        readonly SrpMsaaAndHdrTargetGuard msaaAndHdrTargetGuard;
        readonly SrpSinglePassStereoCapabilityDetector singlePassStereoDetector;
        readonly SrpStereoDiagnosticTelemetryExporter telemetryExporter;
        readonly bool ownsTelemetryExporter;
        readonly SrpPostFxStereoSafetyGuard postFxSafetyGuard;
        readonly SrpRenderScaleAndViewportGuard renderScaleGuard;
        readonly SrpStereoProjectionParityGuard projectionParityGuard;
        readonly SrpShaderKeywordAndGlobalStateGuard shaderGlobalStateGuard;
        readonly SrpStereoQualityPresetController qualityPresetController;
        readonly SrpStereoFoveationPolicyAdapter foveationPolicyAdapter;
        readonly SrpEyeTargetParityValidator eyeTargetParityValidator = new SrpEyeTargetParityValidator();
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
        Camera activeEyeCamera;
        int activeEyeIndex = -1;
        StereoCullAction activeEyeCullAction;
        SrpEyeTargetCameraExpectation targetExpectation;
        SrpMsaaAndHdrCheckResult lastMsaaHdrResult;
        SrpSinglePassCapabilitySnapshot lastStereoCapabilitySnapshot;
        SrpRenderScaleCheckResult lastRenderScaleResult;
        bool leftObserved;
        SrpRenderScaleAndViewportGuard.Viewport leftViewport;
        SrpStereoProjectionParityGuard.Eye leftProjection;
        SrpStereoProjectionParityResult lastProjectionParityResult;

        public SrpCoordinatorConfig Config => config;
        public SrpStereoPipelineCoordinator Coordinator => coordinator;
        public PostFxNeutralizer PostFx => targets?.Effects;
        public UnityCameraCullingSink CullingSink => reuse.Culling;
        public SrpEyeTargetParityValidator EyeTargetParityValidator => eyeTargetParityValidator;
        public long EyeTargetParityFailures => eyeTargetParityValidator.FailedChecks;
        public SrpEyeTargetParityIssue LastEyeTargetParityStatus => eyeTargetParityValidator.LastIssues;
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
        public SrpMsaaAndHdrTargetGuard MsaaAndHdrTargetGuard => msaaAndHdrTargetGuard;
        public SrpMsaaAndHdrCheckResult LastMsaaHdrResult => lastMsaaHdrResult;
        public SrpMsaaHdrStatus LastMsaaHdrStatus => lastMsaaHdrResult.Status;
        public SrpMsaaHdrMismatchFlags LastMsaaHdrFlags => lastMsaaHdrResult.Flags;
        public long MsaaHdrMismatches => msaaAndHdrTargetGuard?.FailedChecks ?? 0L;
        public SrpSinglePassStereoCapabilityDetector SinglePassStereoDetector => singlePassStereoDetector;
        public SrpSinglePassCapabilitySnapshot LastStereoCapabilitySnapshot => lastStereoCapabilitySnapshot;
        public SrpStereoRenderCapability LastStereoCapability => lastStereoCapabilitySnapshot.Capability;
        public SrpStereoCapabilityFlags LastStereoCapabilityFlags => lastStereoCapabilitySnapshot.Flags;
        public SrpStereoDiagnosticTelemetryExporter TelemetryExporter => telemetryExporter;
        public SrpPostFxStereoSafetyGuard PostFxSafetyGuard => postFxSafetyGuard;
        public bool HasActivePostFxSafetyScope =>
            Active && postFxSafetyGuard?.IsInScope == true;
        public long PostFxScopesApplied =>
            postFxSafetyGuard?.ScopesApplied ?? 0L;
        public long PostFxRollbackFailures =>
            postFxSafetyGuard?.RollbackFailures ?? 0L;
        public SrpRenderScaleAndViewportGuard RenderScaleGuard => renderScaleGuard;
        public SrpRenderScaleCheckResult LastRenderScaleResult => lastRenderScaleResult;
        public SrpRenderScaleStatus LastRenderScaleStatus => lastRenderScaleResult.Status;
        public SrpRenderScaleFlags LastRenderScaleFlags => lastRenderScaleResult.Flags;
        public long RenderScaleChecks =>
            renderScaleGuard?.TotalChecks ?? 0L;
        public long RenderScaleFailures => renderScaleGuard?.FailedChecks ?? 0L;
        public SrpStereoProjectionParityGuard ProjectionParityGuard => projectionParityGuard;
        public SrpStereoProjectionParityResult LastProjectionParityResult => lastProjectionParityResult;
        public SrpStereoProjectionParityStatus LastProjectionParityStatus => lastProjectionParityResult.Status;
        public SrpStereoProjectionParityFlags LastProjectionParityFlags => lastProjectionParityResult.Flags;
        public long ProjectionParityChecks =>
            projectionParityGuard?.TotalChecks ?? 0L;
        public long ProjectionParityFailures => projectionParityGuard?.FailedChecks ?? 0L;
        public SrpShaderKeywordAndGlobalStateGuard ShaderGlobalStateGuard => shaderGlobalStateGuard;
        public bool HasActiveShaderGlobalStateScope =>
            Active && shaderGlobalStateGuard?.IsInScope == true;
        public long ShaderStateScopesApplied =>
            shaderGlobalStateGuard?.ScopesApplied ?? 0L;
        public long ShaderStateRollbackFailures =>
            shaderGlobalStateGuard?.RollbackFailures ?? 0L;
        public SrpStereoQualityPresetController QualityPresetController => qualityPresetController;
        // Pair cadence includes runtime waits. Keep it separate from the VRS
        // controller's active-work samples so neither EMA sees two ticks per pair.
        internal VrPerformancePresetHost PerformancePresets { get; set; }
        // Report the policy controlling scale until it relinquishes ownership.
        // The foveation adapter always consumes active-work recommendations.
        SrpStereoQualityRecommendation CurrentQuality
        {
            get
            {
                if (Active)
                {
                    var performance = PerformancePresets;
                    if (performance != null && !performance.Stopped)
                    {
                        var cadence = performance.Recommendation;
                        if (cadence.Enabled) return cadence;
                    }
                    if (qualityPresetController != null) return qualityPresetController.GetRecommendation();
                }
                return new SrpStereoQualityRecommendation(false, SrpStereoQualityPreset.Balanced,
                    SrpStereoHeadroomState.Disabled, 1f, SrpPostFxSafetyMask.None, 1, 0f, 0f);
            }
        }

        public SrpStereoQualityPreset LastQualityPreset => CurrentQuality.Preset;
        public SrpStereoHeadroomState LastHeadroomState => CurrentQuality.Headroom;
        public float LastRecommendedRenderScale => CurrentQuality.RenderScale;
        public int LastRecommendedMaxMsaaSamples => CurrentQuality.MaxMsaaSamples;
        public SrpStereoFoveationPolicyAdapter FoveationPolicyAdapter => foveationPolicyAdapter;
        public SrpStereoFoveationDecision CurrentFoveationDecision =>
            foveationPolicyAdapter != null && Active
                ? foveationPolicyAdapter.GetCurrentDecision()
                : default(SrpStereoFoveationDecision);
        public SrpFoveationTier LastFoveationTier =>
            foveationPolicyAdapter != null && Active ? foveationPolicyAdapter.ActiveTier : SrpFoveationTier.Disabled;
        public SrpFoveationAggressiveness LastFoveationAggressiveness =>
            foveationPolicyAdapter != null && Active ? foveationPolicyAdapter.Aggressiveness : SrpFoveationAggressiveness.Off;
        public SrpLightFingerprintProvider LightFingerprintProvider => reuse.Lights;
        public bool CullBridgeReady => reuse.CullReady;
        public bool ShadowBridgeReady => reuse.ShadowReady;
        public bool SingleContextStereoReady => Active && config.SingleContextStereo && reuse.SingleContextReady;
        public ISrpSingleContextStereoBridge SingleContextBridge => SingleContextStereoReady ? reuse.SingleContextBridge : null;
        internal ISrpSingleContextCullNotifier SingleContextCullNotifier => Active ? reuse.SingleContextCullNotifier : null;
        public UnitySrpShadowMapHandoff ShadowMapHandoff => reuse.Handoff;
        public ISrpShadowPassSuppressor ShadowPassSuppressor => reuse.Suppressor;
        public bool HasActiveShadowHandoff => Active && coordinator.IsEyeActive && reuse.ShadowBound;
        public UnitySrpRightEyeCullConsumer RightEyeCullConsumer => reuse.Consumer;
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

        internal static SrpCoordinatorRuntimeHost CreateForInjector(SrpCoordinatorConfig config,
            Action<string> logWarning = null, Action<string> logInfo = null, bool stacked = false,
            SrpCameraStackClassifier stack = null)
        {
            if (!config.Enabled) return null;
            // After a stack Render returns the last cull and shader globals may
            // belong to the overlay. Never pass those to the next base camera.
            var hooks = stacked || (!config.SharedStereoCulling && !config.StereoShadowReuse)
                ? null : SrpRendererHooks.CurrentHooks;
            var host = CreateRuntime(config, logWarning, logInfo, 120, hooks?.Globals, hooks?.Shadows, hooks?.Cull, stack);
            host.reuse.Hooks = hooks;
            return host;
        }

        public static SrpCoordinatorRuntimeHost CreateForUnity(
            SrpCoordinatorConfig config,
            Action<string> logWarning = null,
            Action<string> logInfo = null,
            int checkpointIntervalPairs = 120,
            ISrpShadowGlobalBridge shadowGlobalBridge = null,
            ISrpShadowPassSuppressor shadowPassSuppressor = null,
            ISrpCullResultsBridge cullResultsBridge = null) =>
            CreateRuntime(config, logWarning, logInfo, checkpointIntervalPairs, shadowGlobalBridge,
                shadowPassSuppressor, cullResultsBridge, null);

        static SrpCoordinatorRuntimeHost CreateRuntime(SrpCoordinatorConfig config,
            Action<string> logWarning, Action<string> logInfo, int checkpointIntervalPairs,
            ISrpShadowGlobalBridge shadowGlobalBridge, ISrpShadowPassSuppressor shadowPassSuppressor,
            ISrpCullResultsBridge cullResultsBridge, SrpCameraStackClassifier stack)
        {
            if (!config.Enabled) return null;
            var chokepoint = SrpDispatchChokepoint.CreateForUnity();
            var scanner = config.NeutralizePostFx || config.EnablePostFxSafetyGuard ? SrpVolumePostFxScanner.CreateForUnity() : null;
            var featureScanner = config.NeutralizePostFx ? SrpRendererFeatureScanner.CreateForUnity() : null;
            var hdrpScanner = config.NeutralizePostFx ? SrpHdrpFrameSettingsScanner.CreateForUnity() : null;
            var legacyScanner = config.NeutralizePostFx ? SrpLegacyPostProcessScanner.CreateForUnity() : null;
            var reuse = SrpStereoReuse.ForUnity(config, chokepoint, shadowGlobalBridge, shadowPassSuppressor, cullResultsBridge);
            return new SrpCoordinatorRuntimeHost(config, chokepoint, scanner, featureScanner,
                hdrpScanner, legacyScanner, reuse, logWarning, logInfo, checkpointIntervalPairs, stack);
        }

        public static SrpCoordinatorRuntimeHost CreateForTargets(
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
            UnitySrpRightEyeCullConsumer rightEyeCullConsumer = null,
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
            if (config.EnableMsaaAndHdrGuard)
                this.msaaAndHdrTargetGuard = msaaAndHdrTargetGuard ??
                    SrpMsaaAndHdrTargetGuard.CreateForUnity(new SrpMsaaAndHdrTargetGuardConfig(true));
            if (config.EnableSinglePassStereoProbe)
                this.singlePassStereoDetector = singlePassStereoDetector ??
                    SrpSinglePassStereoCapabilityDetector.CreateForUnity(new SrpSinglePassStereoProbeConfig(true));
            if (config.EnableDiagnosticTelemetry)
                this.telemetryExporter = telemetryExporter ??
                    SrpStereoDiagnosticTelemetryExporter.CreateForUnity(new SrpTelemetryExporterConfig(true), logInfo);
            ownsTelemetryExporter = this.telemetryExporter != null && telemetryExporter == null;
            if (config.EnablePostFxSafetyGuard)
                this.postFxSafetyGuard = postFxSafetyGuard ??
                    SrpPostFxStereoSafetyGuard.CreateForUnity(new SrpPostFxSafetyGuardConfig(true));
            if (config.EnableRenderScaleGuard)
                this.renderScaleGuard = renderScaleGuard ??
                    SrpRenderScaleAndViewportGuard.CreateForUnity(new SrpRenderScaleGuardConfig(true));
            if (config.EnableProjectionParityGuard)
                this.projectionParityGuard = projectionParityGuard ??
                    SrpStereoProjectionParityGuard.CreateForUnity(new SrpStereoProjectionParityConfig(true));
            if (config.EnableShaderGlobalStateGuard)
                this.shaderGlobalStateGuard = shaderGlobalStateGuard ??
                    SrpShaderKeywordAndGlobalStateGuard.CreateForUnity(new SrpShaderStateGuardConfig(true));
            if (config.EnableQualityPresetController)
                this.qualityPresetController = qualityPresetController ??
                    SrpStereoQualityPresetController.CreateForUnity(new SrpStereoQualityPresetConfig(true));
            if (config.EnableFoveationPolicyAdapter)
                this.foveationPolicyAdapter = foveationPolicyAdapter ??
                    SrpStereoFoveationPolicyAdapter.CreateForUnity(new SrpStereoFoveationPolicyConfig(true));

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

            parityResult = eyeTargetParityValidator.Validate(
                leftEyeTarget,
                rightEyeTarget,
                camera,
                coordinator.Chokepoint.Descriptor.Kind,
                requireDepthBuffer,
                leftNativeTexturePtr,
                rightNativeTexturePtr);

            if (!AcceptTargets(parityResult))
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
                if (msaaAndHdrTargetGuard != null)
                    targetExpectation = new SrpEyeTargetCameraExpectation(camera.allowHDR, camera.allowMSAA,
                        coordinator.Chokepoint.CachedDescriptor.Kind);
                reuse.BeginPair(coordinator, rightEyeCullConsumer, frameCount, camera, leftPose, leftFrustum,
                    rightPose, rightFrustum, shadowDistance, cascadeCount, disableOcclusionCulling);
                pairActive = true;
                leftObserved = false;
                ++pairsStarted;
                long gen = ++pairGeneration;
                if (singlePassStereoDetector != null)
                {
                    var probed = singlePassStereoDetector.Probe();
                    if (!IsCurrentPair(gen))
                        return default(PairLease);
                    lastStereoCapabilitySnapshot = probed;
                }
                MaybeLogPipelineSwapDiagnostics();
                if (!IsCurrentPair(gen))
                    return default(PairLease);
                return new PairLease(this, gen);
            }
            catch (Exception ex)
            {
                TripFault("BeginPair", ex);
                return default;
            }
            finally { changingPair = false; }
        }

        bool CheckFrameTargets(RenderTexture left, RenderTexture right)
        {
            if (msaaAndHdrTargetGuard == null) return true;
            var parity = eyeTargetParityValidator.Validate(SrpEyeTargetParityValidator.Describe(left),
                SrpEyeTargetParityValidator.Describe(right), targetExpectation);
            return AcceptTargets(parity);
        }

        bool AcceptTargets(in SrpEyeTargetParityResult parity)
        {
            if (msaaAndHdrTargetGuard == null) return parity.IsValid;
            long generation = pairGeneration;
            bool started = pairActive;
            var result = msaaAndHdrTargetGuard.CheckTargets(parity);
            // An injected pipeline getter may have ended or replaced this pair.
            if (!Active || pairGeneration != generation || started != pairActive) return false;
            lastMsaaHdrResult = result;
            return parity.IsValid && result.IsOk;
        }

        bool CanBeginPair(Camera camera) =>
            Active && !changingPair && !changingEye && !pairActive && camera != null;

        // The same camera may be repurposed for the second eye. Read only enabled
        // diagnostics and compare each left snapshot at most once within its pair.
        bool ObserveEye(long pair, int index, Camera camera)
        {
            if (index != 0 && (index != 1 || !leftObserved)) return true;
            var viewport = renderScaleGuard == null ? default : new SrpRenderScaleAndViewportGuard.Viewport(camera);
            var projection = projectionParityGuard == null ? default : new SrpStereoProjectionParityGuard.Eye(camera);
            if (!IsCurrentPair(pair)) return false;
            leftObserved = index == 0;
            if (leftObserved)
            {
                leftViewport = viewport;
                leftProjection = projection;
                return true;
            }

            if (renderScaleGuard != null)
            {
                var result = renderScaleGuard.Validate(leftViewport, viewport);
                if (!IsCurrentPair(pair)) return false;
                lastRenderScaleResult = result;
            }
            if (projectionParityGuard != null)
                lastProjectionParityResult = projectionParityGuard.Validate(leftProjection, projection);
            return true;
        }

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
            if (!Active || !pairActive || eyeLeaseActive || changingEye || changingPair || camera == null)
                return default(EyeLease);

            changingEye = true;
            long pair = pairGeneration;
            try
            {
                reuse.CheckRenderer(coordinator);
                targets?.ScanEye(eyeIndex, camera);
                if (!IsCurrentPair(pair)) return default;
                if ((renderScaleGuard != null || projectionParityGuard != null) &&
                    !ObserveEye(pair, eyeIndex, camera)) return default;
                var eye = new EyeSetup
                {
                    Pair = pair, Generation = eyeLeaseGeneration + 1, Index = eyeIndex, Camera = camera,
                    Frame = frameCount, ShadowDistance = shadowDistance, Cascades = cascadeCount,
                    LightHash = lightStateHash, Shadows = shadowsEnabled, DisableOcclusion = disableOcclusionCulling,
                    Sink = shadowSink
                };
                foreach (var begin in eyeSteps)
                    if (!begin(in eye)) return default;
                if (eyeIndex == 0) reuse.SnapshotCullMask(camera);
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
                eyeTargetParityValidator.FailedChecks,
                eyeTargetParityValidator.LastIssues,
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
                performance != null ? performance.Scale.ApplyCount : 0);
        }

        // Records a live stereo frame time (ms) into the opt-in quality preset controller and
        // returns its bounded POD recommendation. When FoveationPolicyAdapter is also enabled
        // and the sample is accepted, automatically evaluates the recommendation through the
        // foveation policy adapter. Fails closed (returns false, zero mutations) when disabled,
        // disposed, faulted, or given non-finite / <=0 input.
        public bool TryRecordStereoFrameTimeMs(
            float frameTimeMs,
            out SrpStereoQualityRecommendation recommendation)
        {
            if (!Active || qualityPresetController == null)
            {
                recommendation = default(SrpStereoQualityRecommendation);
                return false;
            }

            bool accepted = qualityPresetController.RecordFrameTimeMs(frameTimeMs);
            recommendation = qualityPresetController.GetRecommendation();
            if (accepted) foveationPolicyAdapter?.Evaluate(ref recommendation, out _);
            return accepted;
        }

        // Evaluates a quality recommendation through the opt-in foveation policy adapter.
        // Fails closed (returns false, zero mutations) when disabled, disposed, or faulted.
        public bool TryEvaluateFoveationPolicy(
            ref SrpStereoQualityRecommendation recommendation,
            out SrpStereoFoveationDecision decision)
        {
            if (!Active || foveationPolicyAdapter == null)
            {
                decision = default(SrpStereoFoveationDecision);
                return false;
            }

            return foveationPolicyAdapter.Evaluate(ref recommendation, out decision);
        }

        // Switches the foveation aggressiveness mode when the host is active and the adapter
        // is enabled. Fails closed (returns false, zero mutations) after Dispose() / TripFault()
        // or on undefined enum values.
        public bool TrySetFoveationAggressiveness(SrpFoveationAggressiveness mode)
        {
            return Active && foveationPolicyAdapter?.SetAggressiveness(mode) == true;
        }

        // Switches the active stereo quality preset when the host is active and the controller
        // is enabled. Fails closed (returns false, zero mutations) after Dispose() / TripFault()
        // or on undefined enum values.
        public bool TrySetQualityPreset(SrpStereoQualityPreset preset)
        {
            return Active && qualityPresetController?.SetPreset(preset) == true;
        }

        // Validates Left/Right stereo camera projection & view matrices, clip planes, focal scale,
        // and determinants within an active stereo pair (without transform baseline check).
        // Strictly opt-in (EnableProjectionParityGuard), zero steady-state allocations, and
        // revalidates host & pair lease generation after validation so a reentrant Dispose()/EndPair()
        // never publishes a stale result.
        public bool TryCheckPairStereoProjectionParity(
            Camera leftEyeCamera,
            Camera rightEyeCamera,
            out SrpStereoProjectionParityResult result)
        {
            return TryCheckPairStereoProjectionParityCore(leftEyeCamera, rightEyeCamera, false, 1.0f, out result);
        }

        // Validates Left/Right stereo cameras including inter-eye baseline distance derived from
        // camera transforms using the required explicit worldUnitsPerMeter scale factor.
        public bool TryCheckPairStereoProjectionParity(
            Camera leftEyeCamera,
            Camera rightEyeCamera,
            float worldUnitsPerMeter,
            out SrpStereoProjectionParityResult result)
        {
            return TryCheckPairStereoProjectionParityCore(leftEyeCamera, rightEyeCamera, true, worldUnitsPerMeter, out result);
        }

        bool TryCheckPairStereoProjectionParityCore(
            Camera leftEyeCamera,
            Camera rightEyeCamera,
            bool checkBaseline,
            float worldUnitsPerMeter,
            out SrpStereoProjectionParityResult result)
        {
            result = default;
            long expectedPairGen = pairGeneration;
            if (!IsCurrentPair(expectedPairGen) || projectionParityGuard == null) return false;
            SrpStereoProjectionParityResult checkResult;
            try
            {
                checkResult = checkBaseline
                    ? projectionParityGuard.ValidateCameras(leftEyeCamera, rightEyeCamera, worldUnitsPerMeter)
                    : projectionParityGuard.ValidateCameras(leftEyeCamera, rightEyeCamera);
            }
            catch (Exception ex)
            {
                if (IsCurrentPair(expectedPairGen))
                    TripFault("CheckPairStereoProjectionParity", ex);
                return false;
            }

            if (!IsCurrentPair(expectedPairGen)) return false;

            lastProjectionParityResult = checkResult;
            result = checkResult;
            return checkResult.IsOk;
        }

        // Validates Left/Right stereo camera pixel dimensions, viewports, and active URP/HDRP
        // render-scale settings within an active stereo pair. Strictly opt-in (EnableRenderScaleGuard),
        // zero allocations in steady state, and revalidates host & pair lease generation after
        // guard.Validate() runs so a reentrant Dispose() / EndPair() / fault inside an injectable
        // pipeline-asset getter never publishes a stale result.
        public bool TryCheckPairRenderScaleAndViewport(
            Camera leftEyeCamera,
            Camera rightEyeCamera,
            out SrpRenderScaleCheckResult result)
        {
            result = default;
            long expectedPairGen = pairGeneration;
            if (!IsCurrentPair(expectedPairGen) || renderScaleGuard == null) return false;
            SrpRenderScaleCheckResult checkResult;
            try
            {
                checkResult = renderScaleGuard.Validate(leftEyeCamera, rightEyeCamera);
            }
            catch (Exception ex)
            {
                if (!disposed && !faulted)
                    TripFault("CheckPairRenderScaleAndViewport", ex);
                return false;
            }

            if (!IsCurrentPair(expectedPairGen)) return false;

            lastRenderScaleResult = checkResult;
            result = checkResult;
            return checkResult.IsOk;
        }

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

        bool IsCurrentPair(long generation) => Active && pairActive && generation == pairGeneration;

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
            CloseEyeLease();
            reuse.LastCullToken = 0;
            leftObserved = false;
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
            lastMsaaHdrResult = default;
            lastStereoCapabilitySnapshot = default;
            lastRenderScaleResult = default;
            lastProjectionParityResult = default;
            var failures = ReleasePair();
            try { qualityPresetController?.Reset(); } catch { }
            try { PerformancePresets?.Dispose(); } catch { }
            try { foveationPolicyAdapter?.Reset(); } catch { }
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
