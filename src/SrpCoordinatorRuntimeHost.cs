using System;
using System.Collections.Generic;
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
        public const string EnvEnableOverlayStereo = "UGEVR_SRP_OVERLAY_STEREO";
        public const string EnvEnableMsaaGuard = "UGEVR_SRP_MSAA_GUARD";
        public const string EnvEnableSpiProbe = "UGEVR_SRP_SPI_PROBE";
        public const string EnvEnableTelemetry = "UGEVR_SRP_TELEMETRY";
        public const string EnvEnablePostFxGuard = "UGEVR_SRP_POSTFX_GUARD";
        public const string EnvEnableRenderScaleGuard = "UGEVR_SRP_RENDER_SCALE_GUARD";
        public const string EnvEnableProjectionParityGuard = "UGEVR_SRP_PROJECTION_PARITY_GUARD";
        public const string EnvEnableShaderStateGuard = "UGEVR_SRP_SHADER_STATE_GUARD";
        public const string EnvEnableQualityPreset = "UGEVR_SRP_QUALITY_PRESET";
        public const string EnvEnableFoveationPolicy = "UGEVR_SRP_FOVEATION_POLICY";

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
            bool enableFoveationPolicyAdapter = false)
        {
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
        }

        public static SrpCoordinatorConfig Disabled => new SrpCoordinatorConfig(false, false, false, false, false, false, false, false, false);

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
            bool configEnableFoveationPolicyAdapter = false)
        {
            Func<string, string> env = getEnv ?? Environment.GetEnvironmentVariable;
            bool enabled = ParseEnvOverride(env(EnvEnableCoordinator), configEnabled);
            if (!enabled) return Disabled;
            string postFxRaw = env(EnvNeutralizePostFx);
            if (string.IsNullOrEmpty(postFxRaw))
                postFxRaw = env(EnvPostFxAlias);
            bool postFx = ParseEnvOverride(postFxRaw, configNeutralizePostFx);
            string cullRaw = env(EnvSharedStereoCulling);
            if (string.IsNullOrEmpty(cullRaw))
                cullRaw = env(EnvCullReuseAlias);
            string reuseRaw = env(EnvStereoReuse);
            bool reuseExplicitlyOff = !string.IsNullOrEmpty(reuseRaw) && !ParseEnvOverride(reuseRaw, true);
            bool reuse = ParseEnvOverride(reuseRaw, false);
            bool sharedCull = reuseExplicitlyOff ? false : ParseEnvOverride(cullRaw, reuse || configSharedCulling);
            bool shadowReuse = reuseExplicitlyOff ? false : ParseEnvOverride(env(EnvStereoShadowReuse), reuse || configShadowReuse);
            bool lockDynamicRes = ParseEnvOverride(env(EnvLockDynamicRes), configLockDynamicRes);
            bool overlayStereo = ParseEnvOverride(env(EnvEnableOverlayStereo), configEnableOverlayStackStereo);
            bool msaaGuard = ParseEnvOverride(env(EnvEnableMsaaGuard), configEnableMsaaAndHdrGuard);
            bool spiProbe = ParseEnvOverride(env(EnvEnableSpiProbe), configEnableSinglePassStereoProbe);
            bool telemetry = ParseEnvOverride(env(EnvEnableTelemetry), configEnableDiagnosticTelemetry);
            bool postFxSafety = ParseEnvOverride(env(EnvEnablePostFxGuard), configEnablePostFxSafetyGuard);
            bool renderScaleGuard = ParseEnvOverride(env(EnvEnableRenderScaleGuard), configEnableRenderScaleGuard);
            bool projectionParityGuard = ParseEnvOverride(env(EnvEnableProjectionParityGuard), configEnableProjectionParityGuard);
            bool shaderStateGuard = ParseEnvOverride(env(EnvEnableShaderStateGuard), configEnableShaderGlobalStateGuard);
            bool qualityPreset = ParseEnvOverride(env(EnvEnableQualityPreset), configEnableQualityPresetController);
            bool foveationPolicy = ParseEnvOverride(env(EnvEnableFoveationPolicy), configEnableFoveationPolicyAdapter);
            return new SrpCoordinatorConfig(true, postFx, sharedCull, shadowReuse, lockDynamicRes, overlayStereo, msaaGuard, spiProbe, telemetry, postFxSafety, renderScaleGuard, projectionParityGuard, shaderStateGuard, qualityPreset, foveationPolicy);
        }

        static bool ParseEnvOverride(string raw, bool fallback)
        {
            if (string.IsNullOrEmpty(raw)) return fallback;
            string trimmed = raw.Trim();
            if (trimmed == "1" ||
                string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase))
                return true;
            if (trimmed == "0" ||
                string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "no", StringComparison.OrdinalIgnoreCase))
                return false;
            return fallback;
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

        public SrpRendererHooks(object pipelineAsset, ISrpCullResultsBridge cull,
            ISrpShadowGlobalBridge globals, ISrpShadowPassSuppressor shadows)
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
            installed = this;
        }

        internal bool Current => ReferenceEquals(installed, this) && UnityPipelineAccess.GetPipeline != null &&
            ReferenceEquals(asset, UnityPipelineAccess.GetPipeline());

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
            wasAutomatic = Equal(savedCulling, target.cullingMatrix);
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

        static bool Equal(Matrix4x4 a, Matrix4x4 b)
        {
            for (int i = 0; i < 16; ++i)
                if (a[i] != b[i]) return false;
            return true;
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

            internal PairLease(SrpCoordinatorRuntimeHost owner, long generation, bool active)
            {
                this.owner = owner;
                this.generation = generation;
                Active = active;
            }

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
            SrpStereoPipelineCoordinator.EyeScope scope;
            readonly long generation;
            readonly bool hasCullingSink;
            readonly bool hasShadowSink;
            readonly int shadowCascadeCount;
            readonly int cameraCullingMask;
            readonly UnityShadowCascadeSink unityShadowSink;
            readonly UnitySrpShadowMapHandoff directShadowHandoff;
            public readonly bool Active;
            public readonly int EyeIndex;
            public ulong CullToken => Active ? scope.CullDecision.CullToken : 0UL;

            internal EyeLease(
                SrpCoordinatorRuntimeHost owner,
                SrpStereoPipelineCoordinator.EyeScope scope,
                long generation,
                int eyeIndex,
                bool hasCullingSink,
                bool hasShadowSink,
                UnityShadowCascadeSink unityShadowSink = null,
                UnitySrpShadowMapHandoff directShadowHandoff = null,
                int shadowCascadeCount = 0,
                int cameraCullingMask = 0)
            {
                this.owner = owner;
                this.scope = scope;
                this.generation = generation;
                this.hasCullingSink = hasCullingSink;
                this.hasShadowSink = hasShadowSink;
                this.unityShadowSink = unityShadowSink;
                this.directShadowHandoff = directShadowHandoff;
                this.shadowCascadeCount = shadowCascadeCount;
                this.cameraCullingMask = cameraCullingMask;
                Active = true;
                EyeIndex = eyeIndex;
            }

            public void CommitLeftEyeIfAuthorized()
            {
                if (!Active || owner == null || EyeIndex != 0) return;
                if (!owner.IsCurrentEyeLease(generation) || !owner.HooksCurrent) return;
                bool shadowCaptureOk = false;
                if (hasShadowSink && scope.ShadowDecision.Action == ShadowEyeAction.RenderAndCapture)
                {
                    try
                    {
                        if (unityShadowSink != null)
                            shadowCaptureOk = unityShadowSink.CommitLeftEyeCapture();
                        else if (directShadowHandoff != null)
                            shadowCaptureOk = owner.EndLeftEyeShadowCaptureGateIfActive() &&
                                              directShadowHandoff.CaptureLeftEyeShadows(shadowCascadeCount);
                        else
                            shadowCaptureOk = true;
                    }
                    catch (Exception ex)
                    {
                        owner.TripFault("CommitLeftEyeCapture", ex);
                        return;
                    }
                }
                owner.CommitLeftEyeIfAuthorized(
                    hasCullingSink ? scope.CullDecision.Action : StereoCullAction.FallbackPerEyeCull,
                    shadowCaptureOk ? scope.ShadowDecision.Action : ShadowEyeAction.FallbackRenderPerEye,
                    shadowCaptureOk && (unityShadowSink != null || directShadowHandoff != null),
                    cameraCullingMask);
            }

            public void Dispose()
            {
                if (owner != null)
                {
                    var current = owner;
                    owner = null;
                    current.EndEye(generation, EyeIndex, ref scope, unityShadowSink, directShadowHandoff);
                }
            }
        }

        readonly SrpCoordinatorConfig config;
        readonly SrpStereoPipelineCoordinator coordinator;
        readonly PostFxNeutralizer postFx;
        readonly SrpVolumePostFxScanner volumeScanner;
        readonly SrpRendererFeatureScanner rendererFeatureScanner;
        readonly SrpHdrpFrameSettingsScanner hdrpFrameSettingsScanner;
        readonly SrpLegacyPostProcessScanner legacyPostProcessScanner;
        readonly SrpLightFingerprintProvider lightFingerprintProvider;
        readonly UnitySrpShadowMapHandoff hostShadowMapHandoff;
        readonly ISrpShadowPassSuppressor hostShadowPassSuppressor;
        readonly bool ownsShadowMapHandoff;
        readonly UnitySrpRightEyeCullConsumer hostRightEyeCullConsumer;
        readonly bool ownsRightEyeCullConsumer;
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
        readonly UnityCameraCullingSink cullingSink = new UnityCameraCullingSink();
        readonly SrpEyeTargetParityValidator eyeTargetParityValidator = new SrpEyeTargetParityValidator();
        readonly SrpCameraStackClassifier cameraStackClassifier;
        readonly List<MonoBehaviour> scratchBehaviours = new List<MonoBehaviour>(16);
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
        bool loggedFaultDiagnostics;
        long rollbackCount;
        long faultCount;
        long shadowHandoffsCaptured;
        long shadowHandoffsApplied;
        long cullHandoffsCaptured;
        long cullHandoffsApplied;
        long overlayCamerasObserved;
        long cameraStackOverflows;
        SrpCameraClassification lastCameraClassification;
        long hostDynamicResolutionRollbackFailures;
        SrpDynamicResolutionGuard.Scope activeDynamicResolutionScope;
        SrpOverlayStackStereoCoordinator.EyeScope activeOverlayStereoScope;
        Camera activeEyeCamera;
        SrpMsaaAndHdrCheckResult lastMsaaHdrResult;
        SrpSinglePassCapabilitySnapshot lastStereoCapabilitySnapshot;
        SrpPostFxStereoSafetyGuard.StereoPostFxScope activePostFxSafetyScope;
        SrpRenderScaleCheckResult lastRenderScaleResult;
        SrpStereoProjectionParityResult lastProjectionParityResult;
        SrpShaderKeywordAndGlobalStateGuard.StereoShaderStateScope activeShaderStateScope;
        int scannedCameraId;
        int scannedPipelineChangeCount;
        bool hasScannedCamera;
        bool scannedSourceHdrpCustomEnabled;
        bool scannedSourceLegacyLayerEnabled;
        Camera scannedSourceCamera;
        readonly int[] scannedHdrpEyeCameraIds = new int[2];
        readonly int[] scannedHdrpEyePipelineChanges = new int[2];
        readonly bool[] hasScannedHdrpEyeCamera = new bool[2];
        readonly bool[] scannedHdrpEyeCustomEnabled = new bool[2];
        readonly int[] scannedLegacyEyeCameraIds = new int[2];
        readonly int[] scannedLegacyEyePipelineChanges = new int[2];
        readonly bool[] hasScannedLegacyEyeCamera = new bool[2];
        readonly bool[] scannedLegacyEyeLayerEnabled = new bool[2];
        SrpVolumeScanSummary lastVolumeScan;
        SrpRendererFeatureScanSummary lastRendererFeatureScan;
        SrpHdrpFrameSettingsScanSummary lastHdrpFrameSettingsScan;
        SrpLegacyPostProcessScanSummary lastLegacyPostProcessScan;
        ISrpRightEyeCullConsumer activeRightEyeCullConsumer;
        UnitySrpRightEyeCullConsumer activeUnityCullConsumer;
        UnityShadowCascadeSink activeUnityShadowSink;
        ulong lastCommittedCullToken;
        UnitySrpShadowMapHandoff activeShadowHandoff;
        bool rightEyeShadowsSuppressed;
        bool directShadowUnionCullingApplied;
        bool leftEyeShadowCaptureGateActive;
        SrpStereoFramePlan currentFramePlan;
        readonly float[] shadowUnionViewScratch = new float[16];
        readonly float[] shadowUnionProjScratch = new float[16];
        readonly float[] shadowUnionCullScratch = new float[16];
        readonly StereoShadowCascade[] plannedCascadeScratch = new StereoShadowCascade[StereoShadowCascadePlanner.MaxCascades];

        public SrpCoordinatorConfig Config => config;
        public SrpStereoPipelineCoordinator Coordinator => coordinator;
        public PostFxNeutralizer PostFx => postFx;
        public UnityCameraCullingSink CullingSink => cullingSink;
        public SrpEyeTargetParityValidator EyeTargetParityValidator => eyeTargetParityValidator;
        public long EyeTargetParityFailures => eyeTargetParityValidator.FailedChecks;
        public SrpEyeTargetParityIssue LastEyeTargetParityStatus => eyeTargetParityValidator.LastIssues;
        public SrpCameraStackClassifier CameraStackClassifier => cameraStackClassifier;
        public SrpCameraClassification LastCameraClassification => lastCameraClassification;
        public long OverlayCamerasObserved => overlayCamerasObserved;
        public long CameraStackOverflows => cameraStackOverflows;
        public SrpDynamicResolutionGuard DynamicResolutionGuard => dynamicResolutionGuard;
        public bool HasActiveDynamicResolutionSuppression =>
            Active &&
            config.EnableDynamicResolutionGuard &&
            dynamicResolutionGuard != null &&
            dynamicResolutionGuard.IsSuppressedInScope;
        public long DynamicResolutionScopesApplied =>
            dynamicResolutionGuard != null ? dynamicResolutionGuard.SuppressionsApplied : 0L;
        public long DynamicResolutionRollbackFailures =>
            (dynamicResolutionGuard != null ? dynamicResolutionGuard.RollbackFailures : 0L) +
            hostDynamicResolutionRollbackFailures;
        public SrpOverlayStackStereoCoordinator OverlayStackStereoCoordinator => overlayStackStereoCoordinator;
        public bool HasActiveOverlayStackStereo =>
            Active &&
            config.EnableOverlayStackStereo &&
            overlayStackStereoCoordinator != null &&
            overlayStackStereoCoordinator.IsInScope;
        public long OverlayStereoScopesApplied =>
            overlayStackStereoCoordinator != null ? overlayStackStereoCoordinator.ReadDiagnostics().ScopesStarted : 0L;
        public long OverlayStereoRollbackFailures =>
            overlayStackStereoCoordinator != null ? overlayStackStereoCoordinator.ReadDiagnostics().RollbackFailures : 0L;
        public SrpMsaaAndHdrTargetGuard MsaaAndHdrTargetGuard => msaaAndHdrTargetGuard;
        public SrpMsaaAndHdrCheckResult LastMsaaHdrResult => lastMsaaHdrResult;
        public SrpMsaaHdrStatus LastMsaaHdrStatus =>
            msaaAndHdrTargetGuard != null ? lastMsaaHdrResult.Status : SrpMsaaHdrStatus.Disabled;
        public SrpMsaaHdrMismatchFlags LastMsaaHdrFlags =>
            msaaAndHdrTargetGuard != null ? lastMsaaHdrResult.Flags : SrpMsaaHdrMismatchFlags.None;
        public long MsaaHdrMismatches
        {
            get
            {
                if (msaaAndHdrTargetGuard == null) return 0L;
                var d = msaaAndHdrTargetGuard.ReadDiagnostics();
                return d.TotalChecks - d.OkCount;
            }
        }
        public SrpSinglePassStereoCapabilityDetector SinglePassStereoDetector => singlePassStereoDetector;
        public SrpSinglePassCapabilitySnapshot LastStereoCapabilitySnapshot => lastStereoCapabilitySnapshot;
        public SrpStereoRenderCapability LastStereoCapability =>
            singlePassStereoDetector != null ? lastStereoCapabilitySnapshot.Capability : SrpStereoRenderCapability.Disabled;
        public SrpStereoCapabilityFlags LastStereoCapabilityFlags =>
            singlePassStereoDetector != null ? lastStereoCapabilitySnapshot.Flags : SrpStereoCapabilityFlags.None;
        public SrpStereoDiagnosticTelemetryExporter TelemetryExporter => telemetryExporter;
        public SrpPostFxStereoSafetyGuard PostFxSafetyGuard => postFxSafetyGuard;
        public bool HasActivePostFxSafetyScope =>
            Active &&
            config.EnablePostFxSafetyGuard &&
            postFxSafetyGuard != null &&
            postFxSafetyGuard.IsInScope;
        public long PostFxScopesApplied =>
            postFxSafetyGuard != null ? postFxSafetyGuard.ReadDiagnostics().ScopesApplied : 0L;
        public long PostFxRollbackFailures =>
            postFxSafetyGuard != null ? postFxSafetyGuard.ReadDiagnostics().RollbackFailures : 0L;
        public SrpRenderScaleAndViewportGuard RenderScaleGuard => renderScaleGuard;
        public SrpRenderScaleCheckResult LastRenderScaleResult => lastRenderScaleResult;
        public SrpRenderScaleStatus LastRenderScaleStatus =>
            renderScaleGuard != null ? lastRenderScaleResult.Status : SrpRenderScaleStatus.Disabled;
        public SrpRenderScaleFlags LastRenderScaleFlags =>
            renderScaleGuard != null ? lastRenderScaleResult.Flags : SrpRenderScaleFlags.None;
        public long RenderScaleChecks =>
            renderScaleGuard != null ? renderScaleGuard.ReadDiagnostics().TotalChecks : 0L;
        public long RenderScaleFailures
        {
            get
            {
                if (renderScaleGuard == null) return 0L;
                var d = renderScaleGuard.ReadDiagnostics();
                return d.TotalChecks - d.OkCount;
            }
        }
        public SrpStereoProjectionParityGuard ProjectionParityGuard => projectionParityGuard;
        public SrpStereoProjectionParityResult LastProjectionParityResult => lastProjectionParityResult;
        public SrpStereoProjectionParityStatus LastProjectionParityStatus =>
            projectionParityGuard != null ? lastProjectionParityResult.Status : SrpStereoProjectionParityStatus.Disabled;
        public SrpStereoProjectionParityFlags LastProjectionParityFlags =>
            projectionParityGuard != null ? lastProjectionParityResult.Flags : SrpStereoProjectionParityFlags.None;
        public long ProjectionParityChecks =>
            projectionParityGuard != null ? projectionParityGuard.ReadDiagnostics().TotalChecks : 0L;
        public long ProjectionParityFailures
        {
            get
            {
                if (projectionParityGuard == null) return 0L;
                var d = projectionParityGuard.ReadDiagnostics();
                return d.TotalChecks - d.OkCount;
            }
        }
        public SrpShaderKeywordAndGlobalStateGuard ShaderGlobalStateGuard => shaderGlobalStateGuard;
        public bool HasActiveShaderGlobalStateScope =>
            Active &&
            config.EnableShaderGlobalStateGuard &&
            shaderGlobalStateGuard != null &&
            shaderGlobalStateGuard.IsInScope;
        public long ShaderStateScopesApplied =>
            shaderGlobalStateGuard != null ? shaderGlobalStateGuard.ReadDiagnostics().ScopesApplied : 0L;
        public long ShaderStateRollbackFailures =>
            shaderGlobalStateGuard != null ? shaderGlobalStateGuard.ReadDiagnostics().RollbackFailures : 0L;
        public SrpStereoQualityPresetController QualityPresetController => qualityPresetController;
        // Pair cadence includes runtime waits. Keep it separate from the VRS
        // controller's active-work samples so neither EMA sees two ticks per pair.
        internal VrPerformancePresetHost PerformancePresets { get; set; }
        public SrpStereoQualityPreset LastQualityPreset =>
            qualityPresetController != null && Active ? qualityPresetController.ActivePreset : SrpStereoQualityPreset.Balanced;
        public SrpStereoHeadroomState LastHeadroomState =>
            qualityPresetController != null && Active ? qualityPresetController.GetRecommendation().Headroom : SrpStereoHeadroomState.Disabled;
        public float LastRecommendedRenderScale =>
            qualityPresetController != null && Active ? qualityPresetController.GetRecommendation().RenderScale : 1.0f;
        public int LastRecommendedMaxMsaaSamples =>
            qualityPresetController != null && Active ? qualityPresetController.GetRecommendation().MaxMsaaSamples : 1;
        public SrpStereoFoveationPolicyAdapter FoveationPolicyAdapter => foveationPolicyAdapter;
        public SrpStereoFoveationDecision CurrentFoveationDecision =>
            foveationPolicyAdapter != null && Active
                ? foveationPolicyAdapter.GetCurrentDecision()
                : default(SrpStereoFoveationDecision);
        public SrpFoveationTier LastFoveationTier =>
            foveationPolicyAdapter != null && Active ? foveationPolicyAdapter.ActiveTier : SrpFoveationTier.Disabled;
        public SrpFoveationAggressiveness LastFoveationAggressiveness =>
            foveationPolicyAdapter != null && Active ? foveationPolicyAdapter.Aggressiveness : SrpFoveationAggressiveness.Off;
        public SrpLightFingerprintProvider LightFingerprintProvider => lightFingerprintProvider;
        // Injector supplies no per-call consumers. Only prepare inputs for installed bridges.
        SrpRendererHooks rendererHooks;
        bool HooksCurrent
        {
            get
            {
                if (rendererHooks == null) return true;
                try { return rendererHooks.Current; }
                catch { return false; }
            }
        }
        static bool SafeReady(UnitySrpRightEyeCullConsumer consumer)
        {
            if (consumer == null) return false;
            try { return consumer.IsReady; }
            catch { return false; }
        }
        static bool SafeReady(UnitySrpShadowMapHandoff handoff)
        {
            if (handoff == null) return false;
            try { return handoff.IsReady; }
            catch { return false; }
        }
        static bool SafeReady(ISrpShadowPassSuppressor suppressor)
        {
            if (suppressor == null) return false;
            try { return suppressor.IsReady; }
            catch { return false; }
        }
        static bool SafeSuppressed(ISrpShadowPassSuppressor suppressor)
        {
            if (suppressor == null) return false;
            try { return suppressor.IsSuppressed; }
            catch { return false; }
        }
        public bool CullBridgeReady => HooksCurrent && SafeReady(hostRightEyeCullConsumer);
        public bool ShadowBridgeReady => HooksCurrent && SafeReady(hostShadowMapHandoff) && SafeReady(hostShadowPassSuppressor);
        public UnitySrpShadowMapHandoff ShadowMapHandoff => hostShadowMapHandoff;
        public ISrpShadowPassSuppressor ShadowPassSuppressor => hostShadowPassSuppressor;
        public bool HasActiveShadowHandoff =>
            Active &&
            config.StereoShadowReuse &&
            coordinator.IsEyeActive &&
            activeShadowHandoff != null &&
            activeShadowHandoff.HasBoundRightEye &&
            (activeUnityShadowSink != null || SafeSuppressed(hostShadowPassSuppressor));
        public UnitySrpRightEyeCullConsumer RightEyeCullConsumer => hostRightEyeCullConsumer;
        public bool HasActiveCullReuse =>
            Active &&
            config.SharedStereoCulling &&
            coordinator.IsEyeActive &&
            activeUnityCullConsumer != null &&
            activeUnityCullConsumer.HasBoundRightEye;
        public SrpVolumeScanSummary LastVolumeScan => lastVolumeScan;
        public SrpRendererFeatureScanSummary LastRendererFeatureScan => lastRendererFeatureScan;
        public SrpHdrpFrameSettingsScanSummary LastHdrpFrameSettingsScan => lastHdrpFrameSettingsScan;
        public SrpLegacyPostProcessScanSummary LastLegacyPostProcessScan => lastLegacyPostProcessScan;
        public ulong LastCommittedCullToken => lastCommittedCullToken;
        public bool Faulted => faulted;
        public bool Active => !disposed && !faulted && config.Enabled;

        // Keep URP post-processing refusal conservatively fail-closed: camera-ID-cached
        // Volume scanning cannot guarantee scene-wide dynamic Volume or RendererFeature coverage.
        public bool HasVerifiedUrpPostFxNeutralization => false;

        // Diagnostic indicator: true only when at least one non-empty Volume profile has
        // a VolumeComponent actually suppressed inside the current eye scope without mutations.
        public bool HasActiveVolumeNeutralization =>
            Active &&
            lastVolumeScan.Succeeded &&
            lastVolumeScan.ProfilesScanned > 0 &&
            coordinator.IsEyeActive &&
            postFx != null &&
            postFx.IsInScope &&
            postFx.CountActiveSuppressedByKind(PostFxTargetKind.VolumeComponent) > 0 &&
            postFx.GetReport().GameMutatedCount == 0;

        // Diagnostic indicator: true only when at least one ScriptableRendererFeature is
        // actually suppressed inside the current eye scope without mutations.
        public bool HasActiveRendererFeatureNeutralization =>
            Active &&
            lastRendererFeatureScan.Succeeded &&
            coordinator.IsEyeActive &&
            postFx != null &&
            postFx.IsInScope &&
            postFx.CountActiveSuppressedByKind(PostFxTargetKind.RendererFeature) > 0 &&
            postFx.GetReport().GameMutatedCount == 0;

        // Diagnostic indicator: true only when at least one HDRP FrameSettings hazard bit
        // is actually suppressed inside the current eye scope without mutations.
        public bool HasActiveHdrpFrameSettingsNeutralization =>
            Active &&
            lastHdrpFrameSettingsScan.Succeeded &&
            coordinator.IsEyeActive &&
            postFx != null &&
            postFx.IsInScope &&
            postFx.CountActiveSuppressedByKind(PostFxTargetKind.HdrpFrameSettings) > 0 &&
            postFx.GetReport().GameMutatedCount == 0;

        // Diagnostic indicator: true only when at least one Built-in Post-Processing Stack v2
        // effect setting is actually suppressed inside the current eye scope without mutations.
        public bool HasActiveLegacyPostProcessNeutralization =>
            Active &&
            lastLegacyPostProcessScan.Succeeded &&
            coordinator.IsEyeActive &&
            postFx != null &&
            postFx.IsInScope &&
            postFx.CountActiveSuppressedByKind(PostFxTargetKind.LegacyPostProcess) > 0 &&
            postFx.GetReport().GameMutatedCount == 0;

        public string LastFaultMessage { get; private set; }
        public Exception LastFaultException { get; private set; }

        internal static SrpCoordinatorRuntimeHost CreateForInjector(SrpCoordinatorConfig config,
            Action<string> logWarning = null, Action<string> logInfo = null, bool stacked = false)
        {
            if (!config.Enabled) return null;
            // After a stack Render returns the last cull and shader globals may
            // belong to the overlay. Never pass those to the next base camera.
            var hooks = stacked || (!config.SharedStereoCulling && !config.StereoShadowReuse)
                ? null : SrpRendererHooks.CurrentHooks;
            var host = CreateForUnity(config, logWarning, logInfo,
                shadowGlobalBridge: hooks?.Globals, shadowPassSuppressor: hooks?.Shadows,
                cullResultsBridge: hooks?.Cull);
            host.rendererHooks = hooks;
            return host;
        }

        public static SrpCoordinatorRuntimeHost CreateForUnity(
            SrpCoordinatorConfig config,
            Action<string> logWarning = null,
            Action<string> logInfo = null,
            int checkpointIntervalPairs = 120,
            ISrpShadowGlobalBridge shadowGlobalBridge = null,
            ISrpShadowPassSuppressor shadowPassSuppressor = null,
            ISrpCullResultsBridge cullResultsBridge = null)
        {
            if (!config.Enabled) return null;
            var chokepoint = SrpDispatchChokepoint.CreateForUnity();
            var scanner = config.NeutralizePostFx ? SrpVolumePostFxScanner.CreateForUnity() : null;
            var featureScanner = config.NeutralizePostFx ? SrpRendererFeatureScanner.CreateForUnity() : null;
            var hdrpScanner = config.NeutralizePostFx ? SrpHdrpFrameSettingsScanner.CreateForUnity() : null;
            var legacyScanner = config.NeutralizePostFx ? SrpLegacyPostProcessScanner.CreateForUnity() : null;
            var lightProvider = config.StereoShadowReuse ? SrpLightFingerprintProvider.CreateForUnity() : null;
            UnitySrpShadowMapHandoff shadowHandoff = null;
            ISrpShadowPassSuppressor resolvedSuppressor = null;
            bool ownsHandoff = false;
            if (config.StereoShadowReuse)
            {
                // Fail-closed: only activate direct shadow-map handoff when an explicit
                // generation-only ISrpShadowPassSuppressor is injected. URP's
                // UniversalAdditionalCameraData.renderShadows = false disables shadow sampling
                // as well as generation and therefore cannot be used as a default suppressor.
                resolvedSuppressor = shadowPassSuppressor;
                if (SafeReady(resolvedSuppressor))
                {
                    var bridge = shadowGlobalBridge ?? UnityShaderShadowGlobalBridge.CreateForUnity();
                    bool bridgeValid = false;
                    if (bridge != null)
                    {
                        try { bridgeValid = bridge.IsValid; }
                        catch { bridgeValid = false; }
                    }
                    if (bridgeValid)
                    {
                        var resolvedKind = chokepoint.Descriptor.Kind;
                        if (resolvedKind == RenderPipelineKind.BuiltIn && UnityPipelineAccess.GetPipeline != null)
                        {
                            try { resolvedKind = SrpPipelineClassifier.ClassifyAsset(UnityPipelineAccess.GetPipeline()); }
                            catch { }
                        }
                        var profile = resolvedKind == RenderPipelineKind.HighDefinition
                            ? SrpShadowPropertyProfile.Hdrp
                            : SrpShadowPropertyProfile.Urp;
                        try
                        {
                            shadowHandoff = new UnitySrpShadowMapHandoff(bridge, profile);
                            ownsHandoff = true;
                        }
                        catch
                        {
                            shadowHandoff = null;
                            ownsHandoff = false;
                        }
                    }
                }
            }
            UnitySrpRightEyeCullConsumer cullConsumer = null;
            bool ownsCullConsumer = false;
            if (config.SharedStereoCulling)
            {
                // Reflection without renderer callbacks can never supply a result.
                var cullBridge = cullResultsBridge;
                bool cullBridgeValid = false;
                if (cullBridge != null)
                {
                    try { cullBridgeValid = cullBridge.IsValid; }
                    catch { cullBridgeValid = false; }
                }
                if (cullBridgeValid)
                {
                    try
                    {
                        cullConsumer = new UnitySrpRightEyeCullConsumer(cullBridge);
                        ownsCullConsumer = true;
                    }
                    catch
                    {
                        cullConsumer = null;
                        ownsCullConsumer = false;
                    }
                }
            }
            var stackClassifier = SrpCameraStackClassifier.CreateForUnity();
            var dynResGuard = config.EnableDynamicResolutionGuard ? SrpDynamicResolutionGuard.CreateForUnity() : null;
            var overlayStereo = config.EnableOverlayStackStereo
                ? new SrpOverlayStackStereoCoordinator(new SrpOverlayStackStereoConfig(true), stackClassifier)
                : null;
            var msaaHdrGuard = config.EnableMsaaAndHdrGuard
                ? SrpMsaaAndHdrTargetGuard.CreateForUnity(new SrpMsaaAndHdrTargetGuardConfig(true))
                : null;
            var spiDetector = config.EnableSinglePassStereoProbe
                ? SrpSinglePassStereoCapabilityDetector.CreateForUnity(new SrpSinglePassStereoProbeConfig(true))
                : null;
            var telemetry = config.EnableDiagnosticTelemetry
                ? SrpStereoDiagnosticTelemetryExporter.CreateForUnity(new SrpTelemetryExporterConfig(true), logInfo)
                : null;
            var postFxSafety = config.EnablePostFxSafetyGuard
                ? SrpPostFxStereoSafetyGuard.CreateForUnity(new SrpPostFxSafetyGuardConfig(true))
                : null;
            var renderScaleGuard = config.EnableRenderScaleGuard
                ? SrpRenderScaleAndViewportGuard.CreateForUnity(new SrpRenderScaleGuardConfig(true))
                : null;
            var projectionParityGuard = config.EnableProjectionParityGuard
                ? SrpStereoProjectionParityGuard.CreateForUnity(new SrpStereoProjectionParityConfig(true))
                : null;
            var shaderStateGuard = config.EnableShaderGlobalStateGuard
                ? SrpShaderKeywordAndGlobalStateGuard.CreateForUnity(new SrpShaderStateGuardConfig(true))
                : null;
            var qualityPreset = config.EnableQualityPresetController
                ? SrpStereoQualityPresetController.CreateForUnity(new SrpStereoQualityPresetConfig(true))
                : null;
            var foveationPolicy = config.EnableFoveationPolicyAdapter
                ? SrpStereoFoveationPolicyAdapter.CreateForUnity(new SrpStereoFoveationPolicyConfig(true))
                : null;
            return new SrpCoordinatorRuntimeHost(config, chokepoint, scanner, featureScanner, hdrpScanner, legacyScanner, lightProvider, shadowHandoff, resolvedSuppressor, ownsHandoff, cullConsumer, ownsCullConsumer, stackClassifier, dynResGuard, overlayStereo, msaaHdrGuard, spiDetector, telemetry, telemetry != null, postFxSafety, renderScaleGuard, projectionParityGuard, shaderStateGuard, qualityPreset, foveationPolicy, logWarning, logInfo, checkpointIntervalPairs);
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
            var chokepoint = new SrpDispatchChokepoint(targets);
            var resolvedClassifier = cameraStackClassifier ?? SrpCameraStackClassifier.CreateForUnity();
            var resolvedDynResGuard = config.EnableDynamicResolutionGuard
                ? (dynamicResolutionGuard ?? SrpDynamicResolutionGuard.CreateForUnity())
                : null;
            var resolvedOverlayStereo = config.EnableOverlayStackStereo
                ? (overlayStackStereoCoordinator ?? new SrpOverlayStackStereoCoordinator(new SrpOverlayStackStereoConfig(true), resolvedClassifier))
                : null;
            var resolvedMsaaHdrGuard = config.EnableMsaaAndHdrGuard
                ? (msaaAndHdrTargetGuard ?? SrpMsaaAndHdrTargetGuard.CreateForUnity(new SrpMsaaAndHdrTargetGuardConfig(true)))
                : null;
            var resolvedSpiDetector = config.EnableSinglePassStereoProbe
                ? (singlePassStereoDetector ?? SrpSinglePassStereoCapabilityDetector.CreateForUnity(new SrpSinglePassStereoProbeConfig(true)))
                : null;
            var resolvedTelemetry = config.EnableDiagnosticTelemetry
                ? (telemetryExporter ?? SrpStereoDiagnosticTelemetryExporter.CreateForUnity(new SrpTelemetryExporterConfig(true), logInfo))
                : null;
            bool ownsTelemetry = config.EnableDiagnosticTelemetry && telemetryExporter == null && resolvedTelemetry != null;
            var resolvedPostFxSafety = config.EnablePostFxSafetyGuard
                ? (postFxSafetyGuard ?? SrpPostFxStereoSafetyGuard.CreateForUnity(new SrpPostFxSafetyGuardConfig(true)))
                : null;
            var resolvedRenderScaleGuard = config.EnableRenderScaleGuard
                ? (renderScaleGuard ?? SrpRenderScaleAndViewportGuard.CreateForUnity(new SrpRenderScaleGuardConfig(true)))
                : null;
            var resolvedProjectionParityGuard = config.EnableProjectionParityGuard
                ? (projectionParityGuard ?? SrpStereoProjectionParityGuard.CreateForUnity(new SrpStereoProjectionParityConfig(true)))
                : null;
            var resolvedShaderStateGuard = config.EnableShaderGlobalStateGuard
                ? (shaderGlobalStateGuard ?? SrpShaderKeywordAndGlobalStateGuard.CreateForUnity(new SrpShaderStateGuardConfig(true)))
                : null;
            var resolvedQualityPreset = config.EnableQualityPresetController
                ? (qualityPresetController ?? SrpStereoQualityPresetController.CreateForUnity(new SrpStereoQualityPresetConfig(true)))
                : null;
            var resolvedFoveationPolicy = config.EnableFoveationPolicyAdapter
                ? (foveationPolicyAdapter ?? SrpStereoFoveationPolicyAdapter.CreateForUnity(new SrpStereoFoveationPolicyConfig(true)))
                : null;
            return new SrpCoordinatorRuntimeHost(config, chokepoint, volumeScanner, rendererFeatureScanner, hdrpFrameSettingsScanner, legacyPostProcessScanner, lightFingerprintProvider, shadowMapHandoff, shadowPassSuppressor, false, rightEyeCullConsumer, false, resolvedClassifier, resolvedDynResGuard, resolvedOverlayStereo, resolvedMsaaHdrGuard, resolvedSpiDetector, resolvedTelemetry, ownsTelemetry, resolvedPostFxSafety, resolvedRenderScaleGuard, resolvedProjectionParityGuard, resolvedShaderStateGuard, resolvedQualityPreset, resolvedFoveationPolicy, logWarning, logInfo, checkpointIntervalPairs);
        }

        SrpCoordinatorRuntimeHost(
            SrpCoordinatorConfig config,
            SrpDispatchChokepoint chokepoint,
            SrpVolumePostFxScanner volumeScanner,
            SrpRendererFeatureScanner rendererFeatureScanner,
            SrpHdrpFrameSettingsScanner hdrpFrameSettingsScanner,
            SrpLegacyPostProcessScanner legacyPostProcessScanner,
            SrpLightFingerprintProvider lightFingerprintProvider,
            UnitySrpShadowMapHandoff shadowMapHandoff,
            ISrpShadowPassSuppressor shadowPassSuppressor,
            bool ownsShadowMapHandoff,
            UnitySrpRightEyeCullConsumer rightEyeCullConsumer,
            bool ownsRightEyeCullConsumer,
            SrpCameraStackClassifier cameraStackClassifier,
            SrpDynamicResolutionGuard dynamicResolutionGuard,
            SrpOverlayStackStereoCoordinator overlayStackStereoCoordinator,
            SrpMsaaAndHdrTargetGuard msaaAndHdrTargetGuard,
            SrpSinglePassStereoCapabilityDetector singlePassStereoDetector,
            SrpStereoDiagnosticTelemetryExporter telemetryExporter,
            bool ownsTelemetryExporter,
            SrpPostFxStereoSafetyGuard postFxSafetyGuard,
            SrpRenderScaleAndViewportGuard renderScaleGuard,
            SrpStereoProjectionParityGuard projectionParityGuard,
            SrpShaderKeywordAndGlobalStateGuard shaderGlobalStateGuard,
            SrpStereoQualityPresetController qualityPresetController,
            SrpStereoFoveationPolicyAdapter foveationPolicyAdapter,
            Action<string> logWarning,
            Action<string> logInfo,
            int checkpointIntervalPairs)
        {
            this.config = config;
            this.volumeScanner = volumeScanner;
            this.rendererFeatureScanner = rendererFeatureScanner;
            this.hdrpFrameSettingsScanner = hdrpFrameSettingsScanner;
            this.legacyPostProcessScanner = legacyPostProcessScanner;
            this.lightFingerprintProvider = lightFingerprintProvider;
            this.cameraStackClassifier = cameraStackClassifier;
            // Strictly opt-in: ignore shadow handoff & suppressor unless StereoShadowReuse is enabled.
            this.hostShadowPassSuppressor = config.StereoShadowReuse && SafeReady(shadowPassSuppressor)
                ? shadowPassSuppressor
                : null;
            this.hostShadowMapHandoff = config.StereoShadowReuse ? shadowMapHandoff : null;
            this.ownsShadowMapHandoff = config.StereoShadowReuse && ownsShadowMapHandoff && shadowMapHandoff != null;
            // Strictly opt-in: ignore cull consumer unless SharedStereoCulling (EnableCullReuse) is enabled.
            this.hostRightEyeCullConsumer = config.SharedStereoCulling && SafeReady(rightEyeCullConsumer)
                ? rightEyeCullConsumer
                : null;
            this.ownsRightEyeCullConsumer = this.hostRightEyeCullConsumer != null && ownsRightEyeCullConsumer;
            // Strictly opt-in: ignore dynamic-resolution guard unless EnableDynamicResolutionGuard is enabled.
            this.dynamicResolutionGuard = config.EnableDynamicResolutionGuard ? dynamicResolutionGuard : null;
            // Strictly opt-in: ignore overlay-stack stereo coordinator unless EnableOverlayStackStereo is enabled.
            this.overlayStackStereoCoordinator = config.EnableOverlayStackStereo ? overlayStackStereoCoordinator : null;
            // Strictly opt-in: ignore MSAA/HDR target guard unless EnableMsaaAndHdrGuard is enabled.
            this.msaaAndHdrTargetGuard = config.EnableMsaaAndHdrGuard ? msaaAndHdrTargetGuard : null;
            // Strictly opt-in: ignore SPI capability detector unless EnableSinglePassStereoProbe is enabled.
            this.singlePassStereoDetector = config.EnableSinglePassStereoProbe ? singlePassStereoDetector : null;
            // Strictly opt-in: ignore diagnostic telemetry exporter unless EnableDiagnosticTelemetry is enabled.
            this.telemetryExporter = config.EnableDiagnosticTelemetry ? telemetryExporter : null;
            this.ownsTelemetryExporter = this.telemetryExporter != null && ownsTelemetryExporter;
            // Strictly opt-in: ignore Post-FX stereo safety guard unless EnablePostFxSafetyGuard is enabled.
            this.postFxSafetyGuard = config.EnablePostFxSafetyGuard ? postFxSafetyGuard : null;
            // Strictly opt-in: ignore render-scale/viewport guard unless EnableRenderScaleGuard is enabled.
            this.renderScaleGuard = config.EnableRenderScaleGuard ? renderScaleGuard : null;
            // Strictly opt-in: ignore stereo projection parity guard unless EnableProjectionParityGuard is enabled.
            this.projectionParityGuard = config.EnableProjectionParityGuard ? projectionParityGuard : null;
            // Strictly opt-in: ignore shader global state guard unless EnableShaderGlobalStateGuard is enabled.
            this.shaderGlobalStateGuard = config.EnableShaderGlobalStateGuard ? shaderGlobalStateGuard : null;
            // Strictly opt-in: ignore quality preset controller unless EnableQualityPresetController is enabled.
            this.qualityPresetController = config.EnableQualityPresetController ? qualityPresetController : null;
            // Strictly opt-in: ignore foveation policy adapter unless EnableFoveationPolicyAdapter is enabled.
            this.foveationPolicyAdapter = config.EnableFoveationPolicyAdapter ? foveationPolicyAdapter : null;
            this.logWarning = logWarning;
            this.logInfo = logInfo;
            this.checkpointIntervalPairs = checkpointIntervalPairs > 0 ? checkpointIntervalPairs : 120;
            postFx = config.NeutralizePostFx
                ? new PostFxNeutralizer(SrpRendererFeatureScanner.DefaultRendererFeatureHazards)
                : null;
            var options = new SrpStereoCoordinatorOptions
            {
                EnablePostFxNeutralization = config.NeutralizePostFx,
                EnableSharedStereoCulling = config.SharedStereoCulling,
                EnableStereoShadowReuse = config.StereoShadowReuse
            };
            coordinator = new SrpStereoPipelineCoordinator(chokepoint, postFx, null, null, options);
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
            if (!Active || camera == null)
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

            bool msaaHdrFailed = false;
            if (msaaAndHdrTargetGuard != null)
            {
                lastMsaaHdrResult = msaaAndHdrTargetGuard.CheckTargets(leftEyeTarget, rightEyeTarget);
                msaaHdrFailed = !lastMsaaHdrResult.IsOk;
            }

            if (!parityResult.IsValid || msaaHdrFailed)
                return default(PairLease);

            return BeginPair(
                frameCount,
                camera,
                leftPose,
                leftFrustum,
                rightPose,
                rightFrustum,
                shadowDistance,
                cascadeCount,
                disableOcclusionCulling,
                rightEyeCullConsumer);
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
            if (!Active || camera == null)
                return default(PairLease);

            try
            {
                EnsureCameraPostFxScanned(camera);
                if (cameraStackClassifier != null)
                {
                    var pipelineKind = postFx != null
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
                lastCommittedCullToken = 0UL;
                var effectiveConsumer = rightEyeCullConsumer ?? (CullBridgeReady ? hostRightEyeCullConsumer : null);
                activeRightEyeCullConsumer = config.SharedStereoCulling ? effectiveConsumer : null;
                activeUnityCullConsumer = activeRightEyeCullConsumer as UnitySrpRightEyeCullConsumer;
                bool occlusion = activeRightEyeCullConsumer != null && !disableOcclusionCulling && camera.useOcclusionCulling;
                int cullingMask = activeRightEyeCullConsumer != null ? camera.cullingMask : 0;
                int clampedCascades = cascadeCount < 0 ? 0 :
                    (cascadeCount > StereoShadowCascadePlanner.MaxCascades ? StereoShadowCascadePlanner.MaxCascades : cascadeCount);
                var frame = new StereoFrameDescriptor(
                    frameCount,
                    cullingMask,
                    occlusion,
                    leftPose,
                    leftFrustum,
                    rightPose,
                    rightFrustum,
                    shadowDistance,
                    clampedCascades);
                currentFramePlan = coordinator.BeginStereoFrame(
                    frame,
                    activeRightEyeCullConsumer != null,
                    config.StereoShadowReuse && ShadowBridgeReady);
                if (activeRightEyeCullConsumer == null)
                    coordinator.CullSession.Invalidate();
                pairActive = true;
                ++pairsStarted;
                long gen = ++pairGeneration;
                if (singlePassStereoDetector != null)
                {
                    var probed = singlePassStereoDetector.Probe();
                    if (!Active || !pairActive || pairGeneration != gen)
                        return default(PairLease);
                    lastStereoCapabilitySnapshot = probed;
                }
                MaybeLogPipelineSwapDiagnostics();
                if (!Active || !pairActive || pairGeneration != gen)
                    return default(PairLease);
                return new PairLease(this, gen, true);
            }
            catch (Exception ex)
            {
                activeRightEyeCullConsumer = null;
                TripFault("BeginPair", ex);
                return default(PairLease);
            }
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
            if (!Active || !pairActive || camera == null)
                return default(EyeLease);

            SrpDynamicResolutionGuard.Scope dynResScope = default(SrpDynamicResolutionGuard.Scope);
            try
            {
                if (!HooksCurrent && activeUnityCullConsumer != null)
                {
                    coordinator.CullSession.Invalidate();
                    ReleaseActiveCullCapture();
                }
                EnsureEyeHdrpFrameSettingsScanned(eyeIndex, camera);
                EnsureEyeLegacyPostProcessScanned(eyeIndex, camera);
                if (dynamicResolutionGuard != null)
                    dynResScope = dynamicResolutionGuard.BeginScope(camera);
                bool occlusion = activeRightEyeCullConsumer != null && !disableOcclusionCulling && camera.useOcclusionCulling;
                int clampedCascades = cascadeCount < 0 ? 0 :
                    (cascadeCount > StereoShadowCascadePlanner.MaxCascades ? StereoShadowCascadePlanner.MaxCascades : cascadeCount);

                // Gate shadow reuse strictly on an actual capture/consumption sink OR a host-wired
                // UnitySrpShadowMapHandoff paired with a ready ISrpShadowPassSuppressor proving
                // Right-eye shadow rendering will be suppressed (fail-closed otherwise!).
                var unityShadowSink = shadowSink as UnityShadowCascadeSink;
                var directHandoff = shadowSink == null && ShadowBridgeReady
                    ? hostShadowMapHandoff
                    : null;
                bool sinkReady = (shadowSink != null && (unityShadowSink == null || unityShadowSink.IsWiredForReuse)) ||
                                 directHandoff != null;

                // Compute deterministic light-state fingerprint from provider only when shadow reuse
                // is enabled and wired (avoids per-eye RenderSettings/Light native queries when unused).
                ulong effectiveLightHash = lightStateHash;
                if (config.StereoShadowReuse && sinkReady && effectiveLightHash == 0UL && lightFingerprintProvider != null)
                    effectiveLightHash = lightFingerprintProvider.ComputeFingerprint(shadowDistance, clampedCascades);

                bool shadowPathWired = config.StereoShadowReuse && sinkReady && effectiveLightHash != 0UL;
                if (shadowPathWired && unityShadowSink != null)
                    activeUnityShadowSink = unityShadowSink;
                if (shadowPathWired && directHandoff != null)
                    activeShadowHandoff = directHandoff;

                int cullingMask = (activeRightEyeCullConsumer != null || shadowPathWired) ? camera.cullingMask : 0;
                var shadowState = new ShadowStateFingerprint(
                    frameCount,
                    cullingMask,
                    clampedCascades,
                    shadowDistance,
                    effectiveLightHash,
                    shadowsEnabled && shadowPathWired);

                // Gate shared stereo culling strictly on a wired right-eye cull consumer
                // so ordinary right-eye renders never emit false SharedCullHits receipts.
                bool cullPathWired = activeRightEyeCullConsumer != null;
                ISrpCullingParametersSink sink = null;
                if (cullPathWired)
                {
                    cullingSink.Bind(camera);
                    sink = cullingSink;
                }

                // Direct shadow handoff (without a pipeline cascade sink) requires verified stereo
                // union frustum coverage on Eye 0 so URP/HDRP shadow cascades enclose both eyes.
                // Fail closed to per-eye shadow rendering if stereo coverage cannot be applied.
                bool directShadowNeedsUnion = eyeIndex == 0 && shadowPathWired && directHandoff != null;
                bool occlusionBlocksDirectShadowUnion = !disableOcclusionCulling && camera.useOcclusionCulling;
                if (directShadowNeedsUnion &&
                    (currentFramePlan.PlannedCascadeCount <= 0 ||
                     currentFramePlan.UnionFrustum.UnionVolume <= 0 ||
                     occlusionBlocksDirectShadowUnion))
                {
                    shadowPathWired = false;
                    directHandoff = null;
                    activeShadowHandoff = null;
                    shadowState = new ShadowStateFingerprint(
                        frameCount,
                        cullingMask,
                        clampedCascades,
                        shadowDistance,
                        effectiveLightHash,
                        false);
                }

                var scope = coordinator.BeginEye(
                    eyeIndex,
                    camera,
                    frameCount,
                    cullingMask,
                    occlusion,
                    shadowState,
                    sink,
                    shadowPathWired ? shadowSink : null);

                if (eyeIndex == 0 && shadowPathWired && directHandoff != null &&
                    scope.ShadowDecision.Action == ShadowEyeAction.RenderAndCapture)
                {
                    currentFramePlan.UnionFrustum.WriteCullingMatrix(
                        shadowUnionCullScratch, shadowUnionViewScratch, shadowUnionProjScratch);
                    bool stereoCoverageApplied = cullPathWired &&
                                                 scope.CullDecision.Action == StereoCullAction.ExecuteUnionCull &&
                                                 cullingSink.HasActiveSnapshot;
                    if (!stereoCoverageApplied && !cullPathWired && !cullingSink.HasActiveSnapshot)
                    {
                        try
                        {
                            cullingSink.Bind(camera);
                            cullingSink.BeginUpdate();
                            cullingSink.SetCullingMatrix(shadowUnionCullScratch);
                            directShadowUnionCullingApplied = true;
                            stereoCoverageApplied = true;
                        }
                        catch
                        {
                            if (cullingSink.HasActiveSnapshot)
                                try { cullingSink.Restore(); } catch { }
                            directShadowUnionCullingApplied = false;
                            stereoCoverageApplied = false;
                        }
                    }

                    int plannedCount = coordinator.PlannedCascadeCount;
                    if (!stereoCoverageApplied || plannedCount <= 0 || plannedCount > plannedCascadeScratch.Length)
                    {
                        shadowPathWired = false;
                        directHandoff = null;
                        activeShadowHandoff = null;
                    }
                    else if (hostShadowPassSuppressor is ISrpLeftEyeShadowCaptureGate captureGate)
                    {
                        for (int c = 0; c < plannedCount; ++c)
                            plannedCascadeScratch[c] = coordinator.GetPlannedCascade(c);
                        captureGate.BeginLeftEyeShadowCapture(
                            camera,
                            frameCount,
                            pairGeneration,
                            shadowUnionCullScratch,
                            plannedCascadeScratch,
                            plannedCount);
                        leftEyeShadowCaptureGateActive = true;
                    }
                }

                if (eyeIndex == 1 && cullPathWired &&
                    scope.CullDecision.Action == StereoCullAction.ReuseLeftEyeCull)
                {
                    bool consumed = false;
                    try
                    {
                        consumed = activeRightEyeCullConsumer.ConsumeCullToken(scope.CullDecision.CullToken);
                    }
                    catch
                    {
                        coordinator.CullSession.RevertRightEyeReuse();
                        scope.Dispose();
                        throw;
                    }
                    if (!consumed)
                    {
                        coordinator.CullSession.RevertRightEyeReuse();
                        scope.Dispose();
                        throw new InvalidOperationException("Right-eye cull consumer rejected shared cull token.");
                    }
                    ++cullHandoffsApplied;
                }

                if (eyeIndex == 1 && shadowPathWired &&
                    scope.ShadowDecision.Action == ShadowEyeAction.ReuseCapturedShadows)
                {
                    if (unityShadowSink != null)
                    {
                        bool suppressed = false;
                        try
                        {
                            suppressed = unityShadowSink.TrySuppressRightEyeShadowPass();
                        }
                        catch
                        {
                            coordinator.ShadowController.RevertRightEyeReuse();
                            if (unityShadowSink.HasActiveSnapshot) unityShadowSink.Restore();
                            unityShadowSink.ReleaseCapturedShadows();
                            activeShadowHandoff = null;
                            scope.Dispose();
                            throw;
                        }
                        if (!suppressed)
                        {
                            coordinator.ShadowController.RevertRightEyeReuse();
                            if (unityShadowSink.HasActiveSnapshot) unityShadowSink.Restore();
                            unityShadowSink.ReleaseCapturedShadows();
                            activeShadowHandoff = null;
                            scope.Dispose();
                            throw new InvalidOperationException("Shadow handoff rejected Right-eye shadow map rebind.");
                        }
                        activeShadowHandoff = unityShadowSink.Handoff as UnitySrpShadowMapHandoff;
                        ++shadowHandoffsApplied;
                    }
                    else if (directHandoff != null)
                    {
                        bool suppressed = false;
                        try
                        {
                            if (hostShadowPassSuppressor != null)
                            {
                                rightEyeShadowsSuppressed = true;
                                suppressed = hostShadowPassSuppressor.SuppressRightEyeShadows(camera);
                            }
                        }
                        catch
                        {
                            rightEyeShadowsSuppressed = false;
                            if (hostShadowPassSuppressor != null)
                            {
                                try { hostShadowPassSuppressor.RestoreRightEyeShadows(); }
                                catch { }
                            }
                            coordinator.ShadowController.RevertRightEyeReuse();
                            directHandoff.ReleaseCapturedShadows();
                            activeShadowHandoff = null;
                            scope.Dispose();
                            throw;
                        }
                        if (!suppressed)
                        {
                            rightEyeShadowsSuppressed = false;
                            if (hostShadowPassSuppressor != null)
                            {
                                try { hostShadowPassSuppressor.RestoreRightEyeShadows(); }
                                catch { }
                            }
                            coordinator.ShadowController.RevertRightEyeReuse();
                            directHandoff.ReleaseCapturedShadows();
                            activeShadowHandoff = null;
                            scope.Dispose();
                            throw new InvalidOperationException("Shadow-pass suppressor failed to suppress Right-eye shadow rendering.");
                        }

                        bool bound = false;
                        try
                        {
                            bound = directHandoff.BindCapturedShadowsForRightEye();
                        }
                        catch
                        {
                            rightEyeShadowsSuppressed = false;
                            if (hostShadowPassSuppressor != null)
                            {
                                try { hostShadowPassSuppressor.RestoreRightEyeShadows(); }
                                catch { }
                            }
                            coordinator.ShadowController.RevertRightEyeReuse();
                            directHandoff.ReleaseCapturedShadows();
                            activeShadowHandoff = null;
                            scope.Dispose();
                            throw;
                        }
                        if (!bound)
                        {
                            rightEyeShadowsSuppressed = false;
                            if (hostShadowPassSuppressor != null)
                            {
                                try { hostShadowPassSuppressor.RestoreRightEyeShadows(); }
                                catch { }
                            }
                            coordinator.ShadowController.RevertRightEyeReuse();
                            directHandoff.ReleaseCapturedShadows();
                            activeShadowHandoff = null;
                            scope.Dispose();
                            throw new InvalidOperationException("Host shadow handoff rejected Right-eye shadow map rebind.");
                        }
                        activeShadowHandoff = directHandoff;
                        ++shadowHandoffsApplied;
                    }
                }

                activeDynamicResolutionScope = dynResScope;
                activeEyeCamera = camera;
                eyeLeaseActive = true;
                long leaseGen = ++eyeLeaseGeneration;

                if (shaderGlobalStateGuard != null && shaderGlobalStateGuard.IsReady)
                {
                    SrpShaderKeywordAndGlobalStateGuard.StereoShaderStateScope shaderScope;
                    try
                    {
                        shaderScope = shaderGlobalStateGuard.BeginEye(eyeIndex, setStereoEyeIndex: true);
                    }
                    catch
                    {
                        try { scope.Dispose(); }
                        catch { }
                        throw;
                    }
                    if (!Active || !eyeLeaseActive || eyeLeaseGeneration != leaseGen ||
                        !ReferenceEquals(camera, activeEyeCamera) || activeShaderStateScope.Active)
                    {
                        if (shaderScope.Active)
                        {
                            try
                            {
                                shaderScope.Dispose();
                            }
                            catch (Exception rollbackEx)
                            {
                                ++rollbackCount;
                                if (disposed || faulted)
                                {
                                    LastFaultException = LastFaultException != null
                                        ? new SrpShaderStateRollbackException(LastFaultException, rollbackEx)
                                        : rollbackEx;
                                    if (string.IsNullOrEmpty(LastFaultMessage))
                                        LastFaultMessage = "BeginEyeShaderStateReentrantRestore: " + rollbackEx.Message;
                                }
                                else
                                {
                                    TripFault("BeginEyeShaderStateReentrantRestore", rollbackEx);
                                }
                            }
                        }
                        return default(EyeLease);
                    }
                    if (shaderScope.Active)
                        activeShaderStateScope = shaderScope;
                }

                int leaseCullingMask = (cullPathWired && eyeIndex == 0 && activeUnityCullConsumer != null)
                    ? camera.cullingMask
                    : cullingMask;
                return new EyeLease(this, scope, leaseGen, eyeIndex, cullPathWired, shadowPathWired, unityShadowSink, directHandoff, clampedCascades, leaseCullingMask);
            }
            catch (Exception ex)
            {
                Exception faultEx = ex;
                if (dynResScope.Active)
                {
                    try { dynResScope.Dispose(); }
                    catch (Exception rollbackEx)
                    {
                        ++hostDynamicResolutionRollbackFailures;
                        faultEx = new SrpDynamicResolutionRollbackException(ex, rollbackEx);
                    }
                }
                activeDynamicResolutionScope = default(SrpDynamicResolutionGuard.Scope);
                activeEyeCamera = null;
                eyeLeaseActive = false;
                ++rollbackCount;
                if (disposed || faulted)
                {
                    LastFaultException = LastFaultException != null
                        ? new SrpShaderStateRollbackException(LastFaultException, faultEx)
                        : faultEx;
                    if (string.IsNullOrEmpty(LastFaultMessage))
                        LastFaultMessage = "BeginEye: " + faultEx.Message;
                }
                else
                {
                    TripFault("BeginEye", faultEx);
                }
                return default(EyeLease);
            }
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
            var postReport = postFx != null ? postFx.GetReport() : default(PostFxNeutralizationReport);
            var overlayDiag = overlayStackStereoCoordinator != null
                ? overlayStackStereoCoordinator.ReadDiagnostics()
                : default(SrpOverlayStackStereoDiagnostics);
            var postFxSafetyDiag = postFxSafetyGuard != null
                ? postFxSafetyGuard.ReadDiagnostics()
                : default(SrpPostFxSafetyDiagnostics);
            var renderScaleDiag = renderScaleGuard != null
                ? renderScaleGuard.ReadDiagnostics()
                : default(SrpRenderScaleDiagnostics);
            var projectionParityDiag = projectionParityGuard != null
                ? projectionParityGuard.ReadDiagnostics()
                : default(SrpStereoProjectionParityDiagnostics);
            var shaderStateDiag = shaderGlobalStateGuard != null
                ? shaderGlobalStateGuard.ReadDiagnostics()
                : default(SrpShaderStateGuardDiagnostics);
            bool qualityActive = qualityPresetController != null && Active;
            var qualityRec = qualityActive
                ? qualityPresetController.GetRecommendation()
                : new SrpStereoQualityRecommendation(false, SrpStereoQualityPreset.Balanced, SrpStereoHeadroomState.Disabled, 1.0f, SrpPostFxSafetyMask.None, 1, 0f, 0f);
            var performance = PerformancePresets;
            if (Active && performance != null && performance.Recommendation.Enabled)
                qualityRec = performance.Recommendation;
            bool foveationActive = foveationPolicyAdapter != null && Active;
            var foveationTier = foveationActive ? foveationPolicyAdapter.ActiveTier : SrpFoveationTier.Disabled;
            var foveationMode = foveationActive ? foveationPolicyAdapter.Aggressiveness : SrpFoveationAggressiveness.Off;
            var choke = coordinator.Chokepoint;
            var cull = coordinator.CullSession;
            var shadow = coordinator.ShadowController;

            return new SrpCoordinatorDiagnostics(
                choke.Descriptor.Kind,
                Active,
                faulted,
                lastVolumeScan.VolumesInspected,
                lastVolumeScan.ProfilesScanned,
                lastVolumeScan.HazardsRegistered,
                lastRendererFeatureScan.FeaturesInspected,
                lastRendererFeatureScan.HazardsRegistered,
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
                lastHdrpFrameSettingsScan.TargetsRegistered,
                lastLegacyPostProcessScan.TargetsRegistered,
                shadowHandoffsCaptured,
                shadowHandoffsApplied,
                HasActiveShadowHandoff,
                cullHandoffsCaptured,
                cullHandoffsApplied,
                HasActiveCullReuse,
                eyeTargetParityValidator.FailedChecks,
                eyeTargetParityValidator.LastIssues,
                overlayCamerasObserved,
                cameraStackOverflows,
                DynamicResolutionScopesApplied,
                DynamicResolutionRollbackFailures,
                overlayDiag.ScopesStarted,
                overlayDiag.RollbackFailures,
                MsaaHdrMismatches,
                LastMsaaHdrStatus,
                LastMsaaHdrFlags,
                LastStereoCapability,
                LastStereoCapabilityFlags,
                postFxSafetyDiag.ScopesApplied,
                postFxSafetyDiag.RollbackFailures,
                renderScaleDiag.TotalChecks,
                renderScaleDiag.TotalChecks - renderScaleDiag.OkCount,
                LastRenderScaleStatus,
                LastRenderScaleFlags,
                projectionParityDiag.TotalChecks,
                projectionParityDiag.TotalChecks - projectionParityDiag.OkCount,
                LastProjectionParityStatus,
                LastProjectionParityFlags,
                shaderStateDiag.ScopesApplied,
                shaderStateDiag.RollbackFailures,
                qualityRec.Preset,
                qualityRec.Headroom,
                qualityRec.RenderScale,
                qualityRec.MaxMsaaSamples,
                foveationTier,
                foveationMode,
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
            if (accepted && foveationPolicyAdapter != null)
            {
                SrpStereoFoveationDecision ignored;
                foveationPolicyAdapter.Evaluate(ref recommendation, out ignored);
            }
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
            if (!Active || foveationPolicyAdapter == null)
                return false;
            return foveationPolicyAdapter.SetAggressiveness(mode);
        }

        // Switches the active stereo quality preset when the host is active and the controller
        // is enabled. Fails closed (returns false, zero mutations) after Dispose() / TripFault()
        // or on undefined enum values.
        public bool TrySetQualityPreset(SrpStereoQualityPreset preset)
        {
            if (!Active || qualityPresetController == null)
                return false;
            return qualityPresetController.SetPreset(preset);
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
            if (!Active || !pairActive || projectionParityGuard == null)
            {
                result = default(SrpStereoProjectionParityResult);
                return false;
            }

            long expectedPairGen = pairGeneration;
            SrpStereoProjectionParityResult checkResult;
            try
            {
                checkResult = checkBaseline
                    ? projectionParityGuard.ValidateCameras(leftEyeCamera, rightEyeCamera, worldUnitsPerMeter)
                    : projectionParityGuard.ValidateCameras(leftEyeCamera, rightEyeCamera);
            }
            catch (Exception ex)
            {
                result = default(SrpStereoProjectionParityResult);
                if (Active && pairActive && pairGeneration == expectedPairGen)
                    TripFault("CheckPairStereoProjectionParity", ex);
                return false;
            }

            if (!Active || !pairActive || pairGeneration != expectedPairGen)
            {
                result = default(SrpStereoProjectionParityResult);
                return false;
            }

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
            if (!Active || !pairActive || renderScaleGuard == null)
            {
                result = default(SrpRenderScaleCheckResult);
                return false;
            }

            long expectedPairGen = pairGeneration;
            SrpRenderScaleCheckResult checkResult;
            try
            {
                checkResult = renderScaleGuard.Validate(leftEyeCamera, rightEyeCamera);
            }
            catch (Exception ex)
            {
                result = default(SrpRenderScaleCheckResult);
                if (!disposed && !faulted)
                    TripFault("CheckPairRenderScaleAndViewport", ex);
                return false;
            }

            if (!Active || !pairActive || pairGeneration != expectedPairGen)
            {
                result = default(SrpRenderScaleCheckResult);
                return false;
            }

            lastRenderScaleResult = checkResult;
            result = checkResult;
            return checkResult.IsOk;
        }

        // Begins a reversible per-eye Post-FX stereo safety scope bound strictly to the active
        // EyeLease and activeEyeCamera. Refuses mismatched camera or inactive eye before any mutation,
        // revalidates the eye lease generation after setup (immediately disposing the scope if a
        // reentrant getter/setter disposed the host or ended the eye), and ties transactional
        // restoration into EndEye(), EndPair(), TripFault(), and Dispose().
        public bool TryBeginEyePostFxSafetyScope(Camera eyeCamera, object[] components, int count)
        {
            if (!Active || !eyeLeaseActive || postFxSafetyGuard == null ||
                activePostFxSafetyScope.Active || !ReferenceEquals(eyeCamera, activeEyeCamera))
                return false;

            long expectedEyeGen = eyeLeaseGeneration;
            try
            {
                var scope = postFxSafetyGuard.BeginScope(components, count);
                if (!scope.Active)
                    return false;

                // Revalidate that the exact same eye lease is still active after component
                // getters/setters ran. A reentrant callback may have disposed the host, faulted,
                // or ended/rotated the eye lease before this method stored activePostFxSafetyScope.
                if (!Active || !eyeLeaseActive || eyeLeaseGeneration != expectedEyeGen ||
                    !ReferenceEquals(eyeCamera, activeEyeCamera) || activePostFxSafetyScope.Active)
                {
                    try
                    {
                        scope.Dispose();
                    }
                    catch (Exception rollbackEx)
                    {
                        ++rollbackCount;
                        if (disposed || faulted)
                        {
                            LastFaultException = LastFaultException != null
                                ? new SrpPostFxSafetyRollbackException(LastFaultException, rollbackEx)
                                : rollbackEx;
                            if (string.IsNullOrEmpty(LastFaultMessage))
                                LastFaultMessage = "BeginEyePostFxSafetyReentrantRestore: " + rollbackEx.Message;
                        }
                        else
                        {
                            TripFault("BeginEyePostFxSafetyReentrantRestore", rollbackEx);
                        }
                    }
                    return false;
                }

                activePostFxSafetyScope = scope;
                return true;
            }
            catch (Exception ex)
            {
                ++rollbackCount;
                if (disposed || faulted)
                {
                    LastFaultException = LastFaultException != null
                        ? new SrpPostFxSafetyRollbackException(LastFaultException, ex)
                        : ex;
                    if (string.IsNullOrEmpty(LastFaultMessage))
                        LastFaultMessage = "BeginEyePostFxSafety: " + ex.Message;
                }
                else
                {
                    TripFault("BeginEyePostFxSafety", ex);
                }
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
            if (!Active || !eyeLeaseActive || overlayStackStereoCoordinator == null ||
                activeOverlayStereoScope.Active || !ReferenceEquals(baseCamera, activeEyeCamera))
                return false;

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
                if (scope.Overflowed)
                {
                    ++cameraStackOverflows;
                    return false;
                }
                if (!scope.Active)
                    return false;
                activeOverlayStereoScope = scope;
                return true;
            }
            catch (Exception ex)
            {
                ++rollbackCount;
                TripFault("BeginEyeOverlayStereo", ex);
                return false;
            }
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
            if (logInfo == null || disposed) return;
            SrpCoordinatorDiagnostics diag;
            if (TryReadDiagnostics(out diag))
            {
                try { logInfo(SrpCoordinatorDiagnostics.FormatLine(ref diag)); }
                catch { }
            }
        }

        void MaybeLogPairCheckpoint()
        {
            if (logInfo == null || disposed) return;
            long pair = pairsStarted;
            if (pair == lastLoggedCheckpointPair || !ShouldLogCheckpoint(pair, checkpointIntervalPairs))
                return;
            lastLoggedCheckpointPair = pair;
            SrpCoordinatorDiagnostics diag;
            if (TryReadDiagnostics(out diag))
            {
                try { logInfo(SrpCoordinatorDiagnostics.FormatLine(ref diag)); }
                catch { }
            }
        }

        bool IsCurrentEyeLease(long generation)
        {
            return eyeLeaseActive && generation == eyeLeaseGeneration;
        }

        void EndEye(
            long generation,
            int eyeIndex,
            ref SrpStereoPipelineCoordinator.EyeScope scope,
            UnityShadowCascadeSink unityShadowSink,
            UnitySrpShadowMapHandoff directShadowHandoff)
        {
            // Ignore stale or copied EyeLease structs from earlier eyes/pairs.
            if (!eyeLeaseActive || generation != eyeLeaseGeneration)
                return;
            try
            {
                try
                {
                    if (eyeIndex == 0)
                    {
                        if (leftEyeShadowCaptureGateActive)
                        {
                            leftEyeShadowCaptureGateActive = false;
                            if (hostShadowPassSuppressor is ISrpLeftEyeShadowCaptureGate gate)
                                gate.InvalidateShadowCapture();
                        }
                        if (directShadowUnionCullingApplied)
                        {
                            directShadowUnionCullingApplied = false;
                            if (cullingSink.HasActiveSnapshot)
                                cullingSink.Restore();
                        }
                    }
                    if (eyeIndex == 1)
                    {
                        if (unityShadowSink != null)
                        {
                            if (unityShadowSink.HasActiveSnapshot)
                                unityShadowSink.Restore();
                            unityShadowSink.ReleaseCapturedShadows();
                        }
                        if (directShadowHandoff != null)
                        {
                            rightEyeShadowsSuppressed = false;
                            if (hostShadowPassSuppressor != null)
                                hostShadowPassSuppressor.RestoreRightEyeShadows();
                            directShadowHandoff.ReleaseCapturedShadows();
                        }
                        activeShadowHandoff = null;
                    }
                    if (eyeIndex == 1 && activeUnityCullConsumer != null)
                        activeUnityCullConsumer.ReleaseCapturedCullResults();
                }
                catch (Exception ex) { TripFault("EndEyeShadowRestore", ex); }
                try { scope.Dispose(); }
                catch (Exception ex) { TripFault("EndEye", ex); }
                var shaderStateEx = TryReleaseActiveShaderStateScope();
                if (shaderStateEx != null)
                    TripFault("EndEyeShaderStateRestore", shaderStateEx);
                var postFxSafetyEx = TryReleaseActivePostFxSafetyScope();
                if (postFxSafetyEx != null)
                    TripFault("EndEyePostFxSafetyRestore", postFxSafetyEx);
                var overlayEx = TryReleaseActiveOverlayStereoScope();
                if (overlayEx != null)
                    TripFault("EndEyeOverlayStereoRestore", overlayEx);
                var dynResEx = TryReleaseActiveDynamicResolutionScope();
                if (dynResEx != null)
                    TripFault("EndEyeDynamicResolutionRestore", dynResEx);
            }
            finally
            {
                activeEyeCamera = null;
                eyeLeaseActive = false;
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            pairActive = false;
            eyeLeaseActive = false;
            activeEyeCamera = null;
            lastCommittedCullToken = 0UL;
            lastMsaaHdrResult = default(SrpMsaaAndHdrCheckResult);
            lastStereoCapabilitySnapshot = default(SrpSinglePassCapabilitySnapshot);
            lastRenderScaleResult = default(SrpRenderScaleCheckResult);
            lastProjectionParityResult = default(SrpStereoProjectionParityResult);
            try { if (qualityPresetController != null) qualityPresetController.Reset(); } catch { }
            PerformancePresets?.Dispose();
            try { if (foveationPolicyAdapter != null) foveationPolicyAdapter.Reset(); } catch { }
            var shaderStateEx = TryReleaseActiveShaderStateScope();
            if (shaderStateEx != null)
            {
                LastFaultException = LastFaultException != null
                    ? new SrpShaderStateRollbackException(LastFaultException, shaderStateEx)
                    : shaderStateEx;
                LastFaultMessage = "DisposeShaderStateRestore: " + LastFaultException.Message;
            }
            var postFxSafetyEx = TryReleaseActivePostFxSafetyScope();
            if (postFxSafetyEx != null)
            {
                LastFaultException = LastFaultException != null
                    ? new SrpPostFxSafetyRollbackException(LastFaultException, postFxSafetyEx)
                    : postFxSafetyEx;
                LastFaultMessage = "DisposePostFxSafetyRestore: " + LastFaultException.Message;
            }
            var overlayEx = TryReleaseActiveOverlayStereoScope();
            if (overlayEx != null)
            {
                LastFaultException = LastFaultException != null
                    ? new SrpOverlayStereoRollbackException(LastFaultException, overlayEx)
                    : overlayEx;
                LastFaultMessage = "DisposeOverlayStereoRestore: " + LastFaultException.Message;
            }
            var dynResEx = TryReleaseActiveDynamicResolutionScope();
            if (dynResEx != null)
            {
                LastFaultException = LastFaultException != null
                    ? new SrpDynamicResolutionRollbackException(LastFaultException, dynResEx)
                    : dynResEx;
                LastFaultMessage = "DisposeDynamicResolutionRestore: " + LastFaultException.Message;
            }
            try { ReleaseActiveCullCapture(); } catch { }
            try { ReleaseActiveShadowCapture(); } catch { }
            try { if (ownsShadowMapHandoff && hostShadowMapHandoff != null) hostShadowMapHandoff.Dispose(); } catch { }
            try { if (ownsRightEyeCullConsumer && hostRightEyeCullConsumer != null) hostRightEyeCullConsumer.Dispose(); } catch { }
            try { if (hdrpFrameSettingsScanner != null) hdrpFrameSettingsScanner.ClearCameraDataCache(); } catch { }
            try { if (legacyPostProcessScanner != null) legacyPostProcessScanner.ClearCameraLayerCache(); } catch { }
            try { if (cameraStackClassifier != null) cameraStackClassifier.ClearCache(); } catch { }
            try
            {
                if (telemetryExporter != null)
                {
                    var terminalDiag = BuildDiagnosticsSnapshot();
                    if (telemetryExporter.Record(terminalDiag) == SrpTelemetryTransitionReason.None)
                        telemetryExporter.Flush();
                    if (ownsTelemetryExporter)
                        telemetryExporter.Dispose();
                }
            }
            catch { }
            finally
            {
                try { coordinator.Dispose(); } catch { }
            }
        }

        bool EndLeftEyeShadowCaptureGateIfActive()
        {
            if (!(hostShadowPassSuppressor is ISrpLeftEyeShadowCaptureGate gate))
                return true;
            if (!leftEyeShadowCaptureGateActive)
                return false;
            leftEyeShadowCaptureGateActive = false;
            return gate.EndLeftEyeShadowCapture(pairGeneration);
        }

        void CommitLeftEyeIfAuthorized(StereoCullAction cullAction, ShadowEyeAction shadowAction, bool recordHandoffCapture, int cameraCullingMask)
        {
            if (!Active || !pairActive) return;
            try
            {
                if (cullAction == StereoCullAction.ExecuteUnionCull)
                {
                    ulong token = coordinator.CommitLeftEyeUnionCull();
                    if (activeUnityCullConsumer != null)
                    {
                        if (activeUnityCullConsumer.CaptureLeftEyeCullResults(token, cameraCullingMask))
                        {
                            lastCommittedCullToken = token;
                            ++cullHandoffsCaptured;
                        }
                        else
                        {
                            lastCommittedCullToken = 0UL;
                            coordinator.CullSession.Invalidate();
                        }
                    }
                    else
                    {
                        lastCommittedCullToken = token;
                    }
                }
                if (shadowAction == ShadowEyeAction.RenderAndCapture)
                {
                    coordinator.CommitLeftEyeShadowCapture();
                    if (recordHandoffCapture)
                        ++shadowHandoffsCaptured;
                }
            }
            catch (Exception ex)
            {
                TripFault("CommitLeftEye", ex);
            }
        }

        void EndPair(long generation)
        {
            if (!pairActive || generation != pairGeneration) return;
            pairActive = false;
            eyeLeaseActive = false;
            activeEyeCamera = null;
            lastCommittedCullToken = 0UL;
            var shaderStateEx = TryReleaseActiveShaderStateScope();
            var postFxSafetyEx = TryReleaseActivePostFxSafetyScope();
            var overlayEx = TryReleaseActiveOverlayStereoScope();
            var dynResEx = TryReleaseActiveDynamicResolutionScope();
            ReleaseActiveCullCapture();
            ReleaseActiveShadowCapture();
            try
            {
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
                Exception wrapped = ex;
                if (shaderStateEx != null)
                    wrapped = new SrpShaderStateRollbackException(wrapped, shaderStateEx);
                if (postFxSafetyEx != null)
                    wrapped = new SrpPostFxSafetyRollbackException(wrapped, postFxSafetyEx);
                if (overlayEx != null)
                    wrapped = new SrpOverlayStereoRollbackException(wrapped, overlayEx);
                if (dynResEx != null)
                    wrapped = new SrpDynamicResolutionRollbackException(wrapped, dynResEx);
                TripFault("EndPair", wrapped);
                return;
            }
            if (disposed)
            {
                if (shaderStateEx != null)
                {
                    LastFaultException = LastFaultException != null
                        ? new SrpShaderStateRollbackException(LastFaultException, shaderStateEx)
                        : shaderStateEx;
                    LastFaultMessage = "EndPairShaderStateRestore: " + LastFaultException.Message;
                }
                if (postFxSafetyEx != null)
                {
                    LastFaultException = LastFaultException != null
                        ? new SrpPostFxSafetyRollbackException(LastFaultException, postFxSafetyEx)
                        : postFxSafetyEx;
                    LastFaultMessage = "EndPairPostFxSafetyRestore: " + LastFaultException.Message;
                }
                if (overlayEx != null)
                {
                    LastFaultException = LastFaultException != null
                        ? new SrpOverlayStereoRollbackException(LastFaultException, overlayEx)
                        : overlayEx;
                    LastFaultMessage = "EndPairOverlayStereoRestore: " + LastFaultException.Message;
                }
                if (dynResEx != null)
                {
                    LastFaultException = LastFaultException != null
                        ? new SrpDynamicResolutionRollbackException(LastFaultException, dynResEx)
                        : dynResEx;
                    LastFaultMessage = "EndPairDynamicResolutionRestore: " + LastFaultException.Message;
                }
                return;
            }
            if (shaderStateEx != null)
            {
                Exception wrapped = shaderStateEx;
                if (postFxSafetyEx != null)
                    wrapped = new SrpPostFxSafetyRollbackException(wrapped, postFxSafetyEx);
                if (overlayEx != null)
                    wrapped = new SrpOverlayStereoRollbackException(wrapped, overlayEx);
                if (dynResEx != null)
                    wrapped = new SrpDynamicResolutionRollbackException(wrapped, dynResEx);
                TripFault("EndPairShaderStateRestore", wrapped);
                return;
            }
            if (postFxSafetyEx != null)
            {
                Exception wrapped = postFxSafetyEx;
                if (overlayEx != null)
                    wrapped = new SrpOverlayStereoRollbackException(wrapped, overlayEx);
                if (dynResEx != null)
                    wrapped = new SrpDynamicResolutionRollbackException(wrapped, dynResEx);
                TripFault("EndPairPostFxSafetyRestore", wrapped);
                return;
            }
            if (overlayEx != null)
            {
                TripFault(
                    "EndPairOverlayStereoRestore",
                    dynResEx != null ? new SrpDynamicResolutionRollbackException(overlayEx, dynResEx) : overlayEx);
                return;
            }
            if (dynResEx != null)
                TripFault("EndPairDynamicResolutionRestore", dynResEx);
        }

        Exception TryReleaseActiveShaderStateScope()
        {
            if (!activeShaderStateScope.Active) return null;
            var scope = activeShaderStateScope;
            activeShaderStateScope = default(SrpShaderKeywordAndGlobalStateGuard.StereoShaderStateScope);
            try
            {
                scope.Dispose();
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        Exception TryReleaseActivePostFxSafetyScope()
        {
            if (!activePostFxSafetyScope.Active) return null;
            var scope = activePostFxSafetyScope;
            activePostFxSafetyScope = default(SrpPostFxStereoSafetyGuard.StereoPostFxScope);
            try
            {
                scope.Dispose();
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        Exception TryReleaseActiveOverlayStereoScope()
        {
            if (!activeOverlayStereoScope.Active) return null;
            var scope = activeOverlayStereoScope;
            activeOverlayStereoScope = default(SrpOverlayStackStereoCoordinator.EyeScope);
            try
            {
                scope.Dispose();
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        Exception TryReleaseActiveDynamicResolutionScope()
        {
            if (!activeDynamicResolutionScope.Active) return null;
            var scope = activeDynamicResolutionScope;
            activeDynamicResolutionScope = default(SrpDynamicResolutionGuard.Scope);
            try
            {
                scope.Dispose();
                return null;
            }
            catch (Exception ex)
            {
                ++hostDynamicResolutionRollbackFailures;
                return ex;
            }
        }

        void ReleaseActiveCullCapture()
        {
            var cullConsumer = activeUnityCullConsumer ?? (activeRightEyeCullConsumer as UnitySrpRightEyeCullConsumer);
            activeRightEyeCullConsumer = null;
            activeUnityCullConsumer = null;
            if (cullConsumer != null)
            {
                try { cullConsumer.ReleaseCapturedCullResults(); }
                catch { }
            }
            if (hostRightEyeCullConsumer != null)
            {
                try
                {
                    if (hostRightEyeCullConsumer.HasCapturedCullResults)
                        hostRightEyeCullConsumer.ReleaseCapturedCullResults();
                }
                catch { }
            }
        }

        void ReleaseActiveShadowCapture()
        {
            var sink = activeUnityShadowSink;
            activeUnityShadowSink = null;
            if (sink != null)
            {
                try { sink.ReleaseCapturedShadows(); }
                catch { }
            }
            bool shouldRestoreShadows = rightEyeShadowsSuppressed;
            rightEyeShadowsSuppressed = false;
            leftEyeShadowCaptureGateActive = false;
            if (directShadowUnionCullingApplied)
            {
                directShadowUnionCullingApplied = false;
                try { if (cullingSink.HasActiveSnapshot) cullingSink.Restore(); }
                catch { }
            }
            if (hostShadowPassSuppressor is ISrpLeftEyeShadowCaptureGate captureGate)
            {
                try { captureGate.InvalidateShadowCapture(); }
                catch { }
            }
            if (hostShadowPassSuppressor != null)
            {
                if (!shouldRestoreShadows)
                {
                    try { shouldRestoreShadows = hostShadowPassSuppressor.IsSuppressed; }
                    catch { shouldRestoreShadows = true; }
                }
                if (shouldRestoreShadows)
                {
                    try { hostShadowPassSuppressor.RestoreRightEyeShadows(); }
                    catch { }
                }
            }
            var handoff = activeShadowHandoff;
            activeShadowHandoff = null;
            if (handoff != null)
            {
                try { handoff.ReleaseCapturedShadows(); }
                catch { }
            }
            if (hostShadowMapHandoff != null)
            {
                try
                {
                    if (hostShadowMapHandoff.HasCapturedShadowMaps)
                        hostShadowMapHandoff.ReleaseCapturedShadows();
                }
                catch { }
            }
        }

        void EnsureCameraPostFxScanned(Camera camera)
        {
            if (postFx == null) return;
            coordinator.Chokepoint.PollPipelineChange();
            int id = camera.GetInstanceID();
            int pipelineChanges = coordinator.Chokepoint.PipelineChangeCount;
            bool isBuiltIn = coordinator.Chokepoint.CachedDescriptor.Kind == RenderPipelineKind.BuiltIn;
            bool sourceHdrpCustomNow = hdrpFrameSettingsScanner != null &&
                                       hdrpFrameSettingsScanner.IsCustomRenderingSettingsEnabled(camera);
            bool hdrpCustomChanged = scannedSourceHdrpCustomEnabled != sourceHdrpCustomNow;
            bool sourceLegacyLayerNow = isBuiltIn && legacyPostProcessScanner != null &&
                                        legacyPostProcessScanner.IsLayerEnabled(camera);
            bool legacyLayerChanged = scannedSourceLegacyLayerEnabled != sourceLegacyLayerNow;
            if (hasScannedCamera && scannedCameraId == id &&
                scannedPipelineChangeCount == pipelineChanges &&
                !hdrpCustomChanged && !legacyLayerChanged)
                return;
            hasScannedCamera = true;
            scannedCameraId = id;
            scannedSourceCamera = camera;
            scannedPipelineChangeCount = pipelineChanges;
            scannedSourceHdrpCustomEnabled = sourceHdrpCustomNow;
            scannedSourceLegacyLayerEnabled = sourceLegacyLayerNow;
            hasScannedHdrpEyeCamera[0] = false;
            hasScannedHdrpEyeCamera[1] = false;
            scannedHdrpEyeCustomEnabled[0] = false;
            scannedHdrpEyeCustomEnabled[1] = false;
            hasScannedLegacyEyeCamera[0] = false;
            hasScannedLegacyEyeCamera[1] = false;
            scannedLegacyEyeLayerEnabled[0] = false;
            scannedLegacyEyeLayerEnabled[1] = false;
            postFx.Clear();

            scratchBehaviours.Clear();
            camera.GetComponents(scratchBehaviours);
            for (int i = 0; i < scratchBehaviours.Count; ++i)
            {
                var comp = scratchBehaviours[i];
                if (comp != null)
                    postFx.RegisterTarget(comp);
            }
            scratchBehaviours.Clear();

            bool useLegacyBuiltIn = isBuiltIn && legacyPostProcessScanner != null && legacyPostProcessScanner.IsBindingValid;
            if (useLegacyBuiltIn)
            {
                lastLegacyPostProcessScan = legacyPostProcessScanner.ScanAndRegister(camera, postFx);
                lastVolumeScan = default(SrpVolumeScanSummary);
            }
            else
            {
                lastLegacyPostProcessScan = default(SrpLegacyPostProcessScanSummary);
                lastVolumeScan = volumeScanner != null
                    ? volumeScanner.ScanAndRegister(postFx)
                    : default(SrpVolumeScanSummary);
            }

            lastRendererFeatureScan = rendererFeatureScanner != null
                ? rendererFeatureScanner.ScanAndRegister(camera, postFx)
                : default(SrpRendererFeatureScanSummary);

            lastHdrpFrameSettingsScan = hdrpFrameSettingsScanner != null
                ? hdrpFrameSettingsScanner.ScanAndRegister(camera, postFx)
                : default(SrpHdrpFrameSettingsScanSummary);
        }

        // When HDRP renders via private eye cameras (HighDefinitionCameraPass.eyes[eye])
        // distinct from the desktop source camera, scan and register the private eye camera's
        // HDAdditionalCameraData before BeginEye() enters PostFxNeutralizer.BeginScope().
        // Automatically rescans if customRenderingSettings flips false -> true, and evicts
        // retired private eye FrameSettings registrations if an eye camera is replaced.
        void EnsureEyeHdrpFrameSettingsScanned(int eyeIndex, Camera eyeCamera)
        {
            if (hdrpFrameSettingsScanner == null || postFx == null || eyeCamera == null)
                return;
            if (eyeIndex != 0 && eyeIndex != 1)
                return;
            int eyeId = eyeCamera.GetInstanceID();
            if (hasScannedCamera && eyeId == scannedCameraId)
                return;
            int pipelineChanges = coordinator.Chokepoint.PipelineChangeCount;
            bool customNow = hdrpFrameSettingsScanner.IsCustomRenderingSettingsEnabled(eyeCamera);
            bool customChanged = scannedHdrpEyeCustomEnabled[eyeIndex] != customNow;
            bool customTurnedOff = scannedHdrpEyeCustomEnabled[eyeIndex] && !customNow;
            bool cameraReplaced = hasScannedHdrpEyeCamera[eyeIndex] && scannedHdrpEyeCameraIds[eyeIndex] != eyeId;

            if (hasScannedHdrpEyeCamera[eyeIndex] &&
                !cameraReplaced &&
                scannedHdrpEyePipelineChanges[eyeIndex] == pipelineChanges &&
                !customChanged)
                return;

            if (cameraReplaced || customTurnedOff)
            {
                // Evict all old HdrpFrameSettings targets so retired or customRenderingSettings=false
                // private eye cameras are never mutated by later scopes, then re-register the active
                // source camera (if any) before registering the current eye camera.
                postFx.RemoveTargetsByKind(PostFxTargetKind.HdrpFrameSettings);
                hdrpFrameSettingsScanner.ClearCameraDataCache();
                hasScannedHdrpEyeCamera[0] = false;
                hasScannedHdrpEyeCamera[1] = false;
                scannedHdrpEyeCustomEnabled[0] = false;
                scannedHdrpEyeCustomEnabled[1] = false;
                lastHdrpFrameSettingsScan = scannedSourceCamera != null
                    ? hdrpFrameSettingsScanner.ScanAndRegister(scannedSourceCamera, postFx)
                    : default(SrpHdrpFrameSettingsScanSummary);
            }

            hasScannedHdrpEyeCamera[eyeIndex] = true;
            scannedHdrpEyeCameraIds[eyeIndex] = eyeId;
            scannedHdrpEyePipelineChanges[eyeIndex] = pipelineChanges;
            scannedHdrpEyeCustomEnabled[eyeIndex] = customNow;

            var eyeScan = hdrpFrameSettingsScanner.ScanAndRegister(eyeCamera, postFx);
            if (eyeScan.Succeeded && eyeScan.TargetsRegistered > 0)
            {
                lastHdrpFrameSettingsScan = new SrpHdrpFrameSettingsScanSummary(
                    lastHdrpFrameSettingsScan.CamerasInspected + eyeScan.CamerasInspected,
                    lastHdrpFrameSettingsScan.FieldsInspected + eyeScan.FieldsInspected,
                    lastHdrpFrameSettingsScan.TargetsRegistered + eyeScan.TargetsRegistered,
                    true);
            }
        }

        // When Built-in RP renders via a separate eye camera carrying its own PostProcessLayer,
        // scan and register matching PostProcessVolume settings before BeginEye() enters scope.
        // Handles layer enabled toggles (false -> true and true -> false eviction) and camera
        // replacement eviction cleanly with 0 B steady-state allocations.
        void EnsureEyeLegacyPostProcessScanned(int eyeIndex, Camera eyeCamera)
        {
            if (legacyPostProcessScanner == null || postFx == null || eyeCamera == null)
                return;
            if (coordinator.Chokepoint.Descriptor.Kind != RenderPipelineKind.BuiltIn)
                return;
            if (eyeIndex != 0 && eyeIndex != 1)
                return;
            int eyeId = eyeCamera.GetInstanceID();
            if (hasScannedCamera && eyeId == scannedCameraId)
                return;
            int pipelineChanges = coordinator.Chokepoint.PipelineChangeCount;
            bool layerNow = legacyPostProcessScanner.IsLayerEnabled(eyeCamera);
            bool layerChanged = scannedLegacyEyeLayerEnabled[eyeIndex] != layerNow;
            bool layerTurnedOff = scannedLegacyEyeLayerEnabled[eyeIndex] && !layerNow;
            bool cameraReplaced = hasScannedLegacyEyeCamera[eyeIndex] && scannedLegacyEyeCameraIds[eyeIndex] != eyeId;

            if (hasScannedLegacyEyeCamera[eyeIndex] &&
                !cameraReplaced &&
                scannedLegacyEyePipelineChanges[eyeIndex] == pipelineChanges &&
                !layerChanged)
                return;

            if (cameraReplaced || layerTurnedOff)
            {
                postFx.RemoveTargetsByKind(PostFxTargetKind.LegacyPostProcess);
                legacyPostProcessScanner.ClearCameraLayerCache();
                hasScannedLegacyEyeCamera[0] = false;
                hasScannedLegacyEyeCamera[1] = false;
                scannedLegacyEyeLayerEnabled[0] = false;
                scannedLegacyEyeLayerEnabled[1] = false;
                lastLegacyPostProcessScan = scannedSourceCamera != null
                    ? legacyPostProcessScanner.ScanAndRegister(scannedSourceCamera, postFx)
                    : default(SrpLegacyPostProcessScanSummary);
            }

            hasScannedLegacyEyeCamera[eyeIndex] = true;
            scannedLegacyEyeCameraIds[eyeIndex] = eyeId;
            scannedLegacyEyePipelineChanges[eyeIndex] = pipelineChanges;
            scannedLegacyEyeLayerEnabled[eyeIndex] = layerNow;

            var eyeScan = legacyPostProcessScanner.ScanAndRegister(eyeCamera, postFx);
            if (eyeScan.Succeeded && eyeScan.TargetsRegistered > 0)
            {
                lastLegacyPostProcessScan = new SrpLegacyPostProcessScanSummary(
                    lastLegacyPostProcessScan.CamerasInspected + eyeScan.CamerasInspected,
                    lastLegacyPostProcessScan.LayersActive + eyeScan.LayersActive,
                    lastLegacyPostProcessScan.VolumesInspected + eyeScan.VolumesInspected,
                    lastLegacyPostProcessScan.ProfilesScanned + eyeScan.ProfilesScanned,
                    lastLegacyPostProcessScan.TargetsRegistered + eyeScan.TargetsRegistered,
                    true);
            }
        }

        public void InvalidatePostFxScan()
        {
            hasScannedCamera = false;
            scannedSourceCamera = null;
            scannedSourceHdrpCustomEnabled = false;
            scannedSourceLegacyLayerEnabled = false;
            hasScannedHdrpEyeCamera[0] = false;
            hasScannedHdrpEyeCamera[1] = false;
            scannedHdrpEyeCustomEnabled[0] = false;
            scannedHdrpEyeCustomEnabled[1] = false;
            hasScannedLegacyEyeCamera[0] = false;
            hasScannedLegacyEyeCamera[1] = false;
            scannedLegacyEyeLayerEnabled[0] = false;
            scannedLegacyEyeLayerEnabled[1] = false;
            lastVolumeScan = default(SrpVolumeScanSummary);
            lastRendererFeatureScan = default(SrpRendererFeatureScanSummary);
            lastHdrpFrameSettingsScan = default(SrpHdrpFrameSettingsScanSummary);
            if (hdrpFrameSettingsScanner != null)
                hdrpFrameSettingsScanner.ClearCameraDataCache();
            if (legacyPostProcessScanner != null)
                legacyPostProcessScanner.ClearCameraLayerCache();
            if (cameraStackClassifier != null)
                cameraStackClassifier.ClearCache();
            lastLegacyPostProcessScan = default(SrpLegacyPostProcessScanSummary);
        }

        void TripFault(string stage, Exception ex)
        {
            ++faultCount;
            if (faulted) return;
            faulted = true;
            pairActive = false;
            eyeLeaseActive = false;
            activeEyeCamera = null;
            lastCommittedCullToken = 0UL;
            lastMsaaHdrResult = default(SrpMsaaAndHdrCheckResult);
            lastStereoCapabilitySnapshot = default(SrpSinglePassCapabilitySnapshot);
            lastRenderScaleResult = default(SrpRenderScaleCheckResult);
            lastProjectionParityResult = default(SrpStereoProjectionParityResult);
            if (qualityPresetController != null)
                qualityPresetController.Reset();
            PerformancePresets?.Dispose();
            if (foveationPolicyAdapter != null)
                foveationPolicyAdapter.Reset();
            var shaderStateRollbackEx = TryReleaseActiveShaderStateScope();
            var postFxSafetyRollbackEx = TryReleaseActivePostFxSafetyScope();
            var overlayRollbackEx = TryReleaseActiveOverlayStereoScope();
            var dynResRollbackEx = TryReleaseActiveDynamicResolutionScope();
            Exception effectiveEx = ex;
            if (shaderStateRollbackEx != null)
                effectiveEx = effectiveEx != null ? new SrpShaderStateRollbackException(effectiveEx, shaderStateRollbackEx) : shaderStateRollbackEx;
            if (postFxSafetyRollbackEx != null)
                effectiveEx = effectiveEx != null ? new SrpPostFxSafetyRollbackException(effectiveEx, postFxSafetyRollbackEx) : postFxSafetyRollbackEx;
            if (overlayRollbackEx != null)
                effectiveEx = effectiveEx != null ? new SrpOverlayStereoRollbackException(effectiveEx, overlayRollbackEx) : overlayRollbackEx;
            if (dynResRollbackEx != null)
                effectiveEx = effectiveEx != null ? new SrpDynamicResolutionRollbackException(effectiveEx, dynResRollbackEx) : dynResRollbackEx;
            try { ReleaseActiveCullCapture(); } catch { }
            try { ReleaseActiveShadowCapture(); } catch { }
            try { if (ownsShadowMapHandoff && hostShadowMapHandoff != null) hostShadowMapHandoff.Dispose(); } catch { }
            try { if (ownsRightEyeCullConsumer && hostRightEyeCullConsumer != null) hostRightEyeCullConsumer.Dispose(); } catch { }
            lastVolumeScan = default(SrpVolumeScanSummary);
            lastRendererFeatureScan = default(SrpRendererFeatureScanSummary);
            lastHdrpFrameSettingsScan = default(SrpHdrpFrameSettingsScanSummary);
            if (hdrpFrameSettingsScanner != null)
                hdrpFrameSettingsScanner.ClearCameraDataCache();
            if (legacyPostProcessScanner != null)
                legacyPostProcessScanner.ClearCameraLayerCache();
            if (cameraStackClassifier != null)
                cameraStackClassifier.ClearCache();
            lastLegacyPostProcessScan = default(SrpLegacyPostProcessScanSummary);
            LastFaultException = effectiveEx;
            LastFaultMessage = stage + ": " + effectiveEx.Message;
            if (!loggedFaultDiagnostics && logInfo != null && !disposed)
            {
                loggedFaultDiagnostics = true;
                SrpCoordinatorDiagnostics diag;
                if (TryReadDiagnostics(out diag))
                {
                    try { logInfo(SrpCoordinatorDiagnostics.FormatLine(diag)); }
                    catch { }
                }
            }
            if (telemetryExporter != null && !disposed)
            {
                SrpCoordinatorDiagnostics faultDiag;
                if (TryReadDiagnostics(out faultDiag))
                {
                    if (telemetryExporter.Record(faultDiag) == SrpTelemetryTransitionReason.None)
                        telemetryExporter.Flush();
                }
            }
            try { coordinator.Dispose(); }
            catch { }
            var log = logWarning;
            if (log != null)
            {
                try { log("SRP_COORDINATOR_FAIL_CLOSED stage=" + stage + " error=" + effectiveEx.Message); }
                catch { }
            }
        }
    }
}
