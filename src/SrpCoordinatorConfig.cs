using System;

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
}
