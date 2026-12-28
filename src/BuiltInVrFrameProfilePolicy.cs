using System;

namespace Ugevr
{
    public enum BuiltInVrPerformanceMode
    {
        Off,
        Balanced,
        Performance,
        PerformanceLite,
        UltraFast
    }

    public readonly struct BuiltInVrProfileLimits
    {
        public readonly bool Enabled;
        public readonly float MaxShadowDistance;
        public readonly float MaxLodBias;
        public readonly int MaxPixelLightCount;
        public readonly int MaxShadowCascades;
        public readonly int MaxAntiAliasing;
        public readonly int MaxShadowResolution; // 0=Low, 1=Medium, 2=High, 3=VeryHigh
        public readonly int MaxShadowQuality;    // 0=Disable, 1=HardOnly, 2=All
        public readonly bool DisableSoftParticles;
        public readonly bool DisableRealtimeProbes;
        public readonly bool DisableAnisotropic;
        public readonly bool ZeroParticleRaycastBudget;
        public readonly bool TwoBoneSkinWeights;
        public readonly bool DisablePostProcessAntialiasing;
        public readonly bool DisableEntirePostProcessLayer;
        public readonly PostFxHazardKind PostFxHazards;

        public BuiltInVrProfileLimits(
            bool enabled,
            float maxShadowDistance,
            float maxLodBias,
            int maxPixelLightCount,
            int maxShadowCascades,
            int maxAntiAliasing,
            int maxShadowResolution,
            int maxShadowQuality,
            bool disableSoftParticles,
            bool disableRealtimeProbes,
            bool disableAnisotropic,
            bool zeroParticleRaycastBudget,
            bool twoBoneSkinWeights,
            bool disablePostProcessAntialiasing,
            bool disableEntirePostProcessLayer,
            PostFxHazardKind postFxHazards)
        {
            Enabled = enabled;
            MaxShadowDistance = maxShadowDistance;
            MaxLodBias = maxLodBias;
            MaxPixelLightCount = maxPixelLightCount;
            MaxShadowCascades = maxShadowCascades;
            MaxAntiAliasing = maxAntiAliasing;
            MaxShadowResolution = maxShadowResolution;
            MaxShadowQuality = maxShadowQuality;
            DisableSoftParticles = disableSoftParticles;
            DisableRealtimeProbes = disableRealtimeProbes;
            DisableAnisotropic = disableAnisotropic;
            ZeroParticleRaycastBudget = zeroParticleRaycastBudget;
            TwoBoneSkinWeights = twoBoneSkinWeights;
            DisablePostProcessAntialiasing = disablePostProcessAntialiasing;
            DisableEntirePostProcessLayer = disableEntirePostProcessLayer;
            PostFxHazards = postFxHazards;
        }
    }

    public static class BuiltInVrFrameProfilePolicy
    {
        static readonly string[] ExtraPerformanceEffectTokens =
        {
            "SunShaft",
            "GodRay",
            "AmplifyOcclusion",
            "HBAO",
            "HorizonBasedAmbientOcclusion",
            "TemporalAntiAliasing",
            "TemporalAA",
            "FXAA",
            "SMAA",
            "Antialiasing",
            "AntiAliasing"
        };

        public static BuiltInVrProfileLimits Resolve(BuiltInVrPerformanceMode mode)
        {
            switch (mode)
            {
                case BuiltInVrPerformanceMode.Balanced:
                    return new BuiltInVrProfileLimits(
                        enabled: true,
                        maxShadowDistance: 60f,
                        maxLodBias: 1.0f,
                        maxPixelLightCount: 2,
                        maxShadowCascades: 2,
                        maxAntiAliasing: 2,
                        maxShadowResolution: 1, // Medium
                        maxShadowQuality: 2,    // All
                        disableSoftParticles: true,
                        disableRealtimeProbes: false,
                        disableAnisotropic: false,
                        zeroParticleRaycastBudget: false,
                        twoBoneSkinWeights: false,
                        disablePostProcessAntialiasing: false,
                        disableEntirePostProcessLayer: false,
                        postFxHazards: PostFxHazardKind.DefaultVrBreaking | PostFxHazardKind.DepthOfField | PostFxHazardKind.FilmGrain);

                case BuiltInVrPerformanceMode.Performance:
                    return new BuiltInVrProfileLimits(
                        enabled: true,
                        maxShadowDistance: 45f,
                        maxLodBias: 0.75f,
                        maxPixelLightCount: 2,
                        maxShadowCascades: 2,
                        maxAntiAliasing: 0,
                        maxShadowResolution: 1, // Medium
                        maxShadowQuality: 1,    // HardOnly
                        disableSoftParticles: true,
                        disableRealtimeProbes: true,
                        disableAnisotropic: false,
                        zeroParticleRaycastBudget: false,
                        twoBoneSkinWeights: false,
                        disablePostProcessAntialiasing: true,
                        disableEntirePostProcessLayer: false,
                        postFxHazards: PostFxHazardKind.DefaultVrBreaking | PostFxHazardKind.DepthOfField |
                            PostFxHazardKind.FilmGrain | PostFxHazardKind.AmbientOcclusion);

                case BuiltInVrPerformanceMode.PerformanceLite:
                    return new BuiltInVrProfileLimits(
                        enabled: true,
                        maxShadowDistance: 35f,
                        maxLodBias: 0.60f,
                        maxPixelLightCount: 1,
                        maxShadowCascades: 1,
                        maxAntiAliasing: 0,
                        maxShadowResolution: 0, // Low
                        maxShadowQuality: 1,    // HardOnly
                        disableSoftParticles: true,
                        disableRealtimeProbes: true,
                        disableAnisotropic: true,
                        zeroParticleRaycastBudget: true,
                        twoBoneSkinWeights: true,
                        disablePostProcessAntialiasing: true,
                        disableEntirePostProcessLayer: false,
                        postFxHazards: PostFxHazardKind.DefaultVrBreaking | PostFxHazardKind.DepthOfField |
                            PostFxHazardKind.FilmGrain | PostFxHazardKind.AmbientOcclusion | PostFxHazardKind.Bloom);

                case BuiltInVrPerformanceMode.UltraFast:
                    return new BuiltInVrProfileLimits(
                        enabled: true,
                        maxShadowDistance: 0f,
                        maxLodBias: 0.45f,
                        maxPixelLightCount: 1,
                        maxShadowCascades: 0,
                        maxAntiAliasing: 0,
                        maxShadowResolution: 0, // Low
                        maxShadowQuality: 0,    // Disable
                        disableSoftParticles: true,
                        disableRealtimeProbes: true,
                        disableAnisotropic: true,
                        zeroParticleRaycastBudget: true,
                        twoBoneSkinWeights: true,
                        disablePostProcessAntialiasing: true,
                        disableEntirePostProcessLayer: true,
                        postFxHazards: PostFxHazardKind.DefaultVrBreaking | PostFxHazardKind.DepthOfField |
                            PostFxHazardKind.FilmGrain | PostFxHazardKind.AmbientOcclusion | PostFxHazardKind.Bloom);

                default:
                    return default(BuiltInVrProfileLimits);
            }
        }

        public static bool ShouldDisableCameraEffect(string typeName, BuiltInVrPerformanceMode mode, PostFxSignatureCatalog catalog = null)
        {
            if (mode == BuiltInVrPerformanceMode.Off || string.IsNullOrEmpty(typeName))
                return false;
            // Never treat PostProcessLayer itself as a generic behaviour; it is handled explicitly.
            if (typeName.IndexOf("PostProcessLayer", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;

            var limits = Resolve(mode);
            var cat = catalog ?? new PostFxSignatureCatalog();
            if ((cat.ClassifyName(typeName) & limits.PostFxHazards) != PostFxHazardKind.None)
                return true;

            if (mode == BuiltInVrPerformanceMode.Performance ||
                mode == BuiltInVrPerformanceMode.PerformanceLite ||
                mode == BuiltInVrPerformanceMode.UltraFast)
            {
                for (int i = 0; i < ExtraPerformanceEffectTokens.Length; ++i)
                {
                    if (typeName.IndexOf(ExtraPerformanceEffectTokens[i], StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            return false;
        }
    }
}
