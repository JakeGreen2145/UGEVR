using System;

namespace Ugevr
{
    // Route selection and hook installation must agree even when a launcher
    // changes the process environment between sessions.
    internal readonly struct SrpEnvironment
    {
        readonly Func<string, string> read;
        internal readonly bool? Coordinator, Reuse;

        internal SrpEnvironment(Func<string, string> read)
        {
            this.read = read;
            Coordinator = RuntimeSettings.ParseFlag(read(SrpCoordinatorConfig.EnvEnableCoordinator));
            Reuse = RuntimeSettings.ParseFlag(read(SrpCoordinatorConfig.EnvStereoReuse));
        }

        internal bool Flag(string key, bool fallback) =>
            read == null ? fallback : RuntimeSettings.Flag(key, fallback, read);
    }

    public readonly struct SrpCoordinatorConfig
    {
        public const string EnvEnableCoordinator = "UGEVR_SRP_COORDINATOR";
        public const string EnvNeutralizePostFx = "UGEVR_SRP_NEUTRALIZE_POSTFX";
        public const string EnvStereoReuse = "UGEVR_SRP_STEREO_REUSE";
        public const string EnvSharedStereoCulling = "UGEVR_SRP_SHARED_CULLING";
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

        public readonly bool Enabled;
        public readonly bool NeutralizePostFx;
        public readonly bool SharedStereoCulling;
        public readonly bool StereoShadowReuse;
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

        internal SrpCoordinatorConfig(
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
            bool singleContextStereo = true,
            SrpEnvironment environment = default)
        {
            this = default;
            if (!(environment.Coordinator ?? enabled)) return;
            Enabled = true;
            NeutralizePostFx = environment.Flag(EnvNeutralizePostFx, neutralizePostFx);
            SharedStereoCulling = environment.Reuse != false &&
                environment.Flag(EnvSharedStereoCulling, environment.Reuse == true || sharedStereoCulling);
            StereoShadowReuse = environment.Reuse != false &&
                environment.Flag(EnvStereoShadowReuse, environment.Reuse == true || stereoShadowReuse);
            EnableDynamicResolutionGuard = environment.Flag(EnvLockDynamicRes, enableDynamicResolutionGuard);
            EnableOverlayStackStereo = environment.Flag(EnvEnableOverlayStereo, enableOverlayStackStereo);
            EnableMsaaAndHdrGuard = environment.Flag(EnvEnableMsaaGuard, enableMsaaAndHdrGuard);
            EnableSinglePassStereoProbe = environment.Flag(EnvEnableSpiProbe, enableSinglePassStereoProbe);
            EnableDiagnosticTelemetry = environment.Flag(EnvEnableTelemetry, enableDiagnosticTelemetry);
            EnablePostFxSafetyGuard = environment.Flag(EnvEnablePostFxGuard, enablePostFxSafetyGuard);
            EnableRenderScaleGuard = environment.Flag(EnvEnableRenderScaleGuard, enableRenderScaleGuard);
            EnableProjectionParityGuard = environment.Flag(EnvEnableProjectionParityGuard, enableProjectionParityGuard);
            EnableShaderGlobalStateGuard = environment.Flag(EnvEnableShaderStateGuard, enableShaderGlobalStateGuard);
            EnableQualityPresetController = environment.Flag(EnvEnableQualityPreset, enableQualityPresetController);
            EnableFoveationPolicyAdapter = environment.Flag(EnvEnableFoveationPolicy, enableFoveationPolicyAdapter);
            SingleContextStereo = (SharedStereoCulling || StereoShadowReuse) &&
                environment.Flag(EnvSingleContextStereo, singleContextStereo);
        }

        public static SrpCoordinatorConfig Disabled => default;
    }
}
