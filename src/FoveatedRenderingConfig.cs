using System;

namespace Ugevr
{
    public enum FoveatedRenderingPreset { Off, Conservative, Balanced, Performance }

    public enum FoveatedVrsPassScope
    {
        OpaqueOnly = 0,
        SafeExtended = 1,
        FullExtended = 2
    }

    public static class FoveatedRenderingConfig
    {
        public const string ExtendedPassesEnvironmentKey = "UGEVR_VRS_EXTENDED_PASSES";
        public const string PassScopeEnvironmentKey = "UGEVR_VRS_PASS_SCOPE";
        public const float DefaultDirtyThreshold = 0.005f;
        internal static FoveatedVrsPassScope? SessionPassScope;

        public static float Threshold(float value)
        {
            return value >= 0f && value <= 0.1f ? value : DefaultDirtyThreshold;
        }

        public const string Description =
            "Hardware foveated shading for D3D11 (NVIDIA NVAPI or DXVK Vulkan FSR probe) or vendor-neutral D3D12 Tier 2 scene command-list hook (excluding V5 4x MSAA). " +
            "Conservative keeps the widest sharp region. Performance reduces more peripheral detail. " +
            "UGEVR_D3D11_VRS or UGEVR_D3D12_VRS overrides the selected API (0 disables, 1 enables). Restart required.";

        public const string ExtendedPassesDescription =
            "Extend VRS beyond opaque geometry on D3D11 and D3D12. Auto and Balanced use SafeExtended (opaque + deferred lighting + opaque image effects, " +
            "keeping transparents and final post-FX/UI at 1x1). Performance or FoveatedAlphaAndPostFx=true enables FullExtended (adds transparents and post-FX). " +
            "UGEVR_VRS_PASS_SCOPE (opaque, safe, full) or UGEVR_VRS_EXTENDED_PASSES (0/1) overrides this. Restart required.";

        public static FoveatedRenderingPreset Resolve(FoveatedRenderingPreset configured, bool d3d12,
            Func<string, string> getEnv = null)
        {
            var key = d3d12 ? D3D12FoveatedVrsBridge.OptInEnvironmentKey : D3D11NvapiVrsBridge.OptInEnvironmentKey;
            string raw = RuntimeSettings.Read(key, getEnv);
            if ((uint)configured > 3) return FoveatedRenderingPreset.Off;
            if (string.IsNullOrEmpty(raw)) return configured;
            if (raw != "1") return FoveatedRenderingPreset.Off;
            return configured == FoveatedRenderingPreset.Off ? FoveatedRenderingPreset.Balanced : configured;
        }

        public static bool TryParsePassScope(string raw, out FoveatedVrsPassScope scope)
        {
            scope = FoveatedVrsPassScope.OpaqueOnly;
            if (string.IsNullOrEmpty(raw)) return false;
            string trimmed = TrimIfNeeded(raw);
            if (trimmed.Length == 0) return false;
            if (string.Equals(trimmed, "opaque", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "opaqueonly", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "opaque_only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "opaque-only", StringComparison.OrdinalIgnoreCase) ||
                trimmed == "0")
            {
                scope = FoveatedVrsPassScope.OpaqueOnly;
                return true;
            }
            if (string.Equals(trimmed, "safe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "safeextended", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "safe_extended", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "safe-extended", StringComparison.OrdinalIgnoreCase) ||
                trimmed == "1")
            {
                scope = FoveatedVrsPassScope.SafeExtended;
                return true;
            }
            if (string.Equals(trimmed, "full", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "fullextended", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "full_extended", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "full-extended", StringComparison.OrdinalIgnoreCase) ||
                trimmed == "2")
            {
                scope = FoveatedVrsPassScope.FullExtended;
                return true;
            }
            return false;
        }

        public static FoveatedVrsPassScope ResolvePassScope(
            FoveatedVrsPassScope defaultScope,
            FoveatedRenderingPreset resolvedPreset,
            bool? legacyExtendedOverride = null,
            Func<string, string> getEnv = null)
        {
            if (resolvedPreset == FoveatedRenderingPreset.Off || (uint)resolvedPreset > 3)
                return FoveatedVrsPassScope.OpaqueOnly;

            string rawScope = RuntimeSettings.Read(PassScopeEnvironmentKey, getEnv);
            if (!string.IsNullOrEmpty(rawScope) && TrimIfNeeded(rawScope).Length > 0)
            {
                FoveatedVrsPassScope parsed;
                return TryParsePassScope(rawScope, out parsed)
                    ? parsed
                    : FoveatedVrsPassScope.OpaqueOnly;
            }

            string rawExtended = RuntimeSettings.Read(ExtendedPassesEnvironmentKey, getEnv);
            if (!string.IsNullOrEmpty(rawExtended) && TrimIfNeeded(rawExtended).Length > 0)
                return RuntimeSettings.ParseFlag(rawExtended) == true
                    ? FoveatedVrsPassScope.FullExtended
                    : FoveatedVrsPassScope.OpaqueOnly;

            if (legacyExtendedOverride.HasValue)
                return legacyExtendedOverride.Value
                    ? FoveatedVrsPassScope.FullExtended
                    : FoveatedVrsPassScope.OpaqueOnly;

            if ((uint)defaultScope > (uint)FoveatedVrsPassScope.FullExtended)
                return FoveatedVrsPassScope.OpaqueOnly;

            return defaultScope;
        }

        public static bool ResolveExtendedPasses(bool configured, FoveatedRenderingPreset resolvedPreset,
            Func<string, string> getEnv = null)
        {
            return ResolveExtendedPasses(configured, resolvedPreset, null, getEnv);
        }

        public static bool ResolveExtendedPasses(bool configured, FoveatedRenderingPreset resolvedPreset,
            bool? explicitOverride, Func<string, string> getEnv = null)
        {
            if (resolvedPreset == FoveatedRenderingPreset.Off || (uint)resolvedPreset > 3)
                return false;
            string rawScope = RuntimeSettings.Read(PassScopeEnvironmentKey, getEnv);
            if (!string.IsNullOrEmpty(rawScope) && TrimIfNeeded(rawScope).Length > 0)
            {
                FoveatedVrsPassScope parsed;
                return TryParsePassScope(rawScope, out parsed) && parsed == FoveatedVrsPassScope.FullExtended;
            }
            string raw = RuntimeSettings.Read(ExtendedPassesEnvironmentKey, getEnv);
            if (!string.IsNullOrEmpty(raw))
                return RuntimeSettings.ParseFlag(raw) == true;
            if (explicitOverride.HasValue)
                return explicitOverride.Value;
            return configured || resolvedPreset == FoveatedRenderingPreset.Performance;
        }

        internal static FoveatedVrsPassScope ResolveCameraPassScope(bool extendedPasses)
        {
            if (extendedPasses) return FoveatedVrsPassScope.FullExtended;
            if (SessionPassScope.HasValue && SessionPassScope.Value == FoveatedVrsPassScope.SafeExtended)
                return FoveatedVrsPassScope.SafeExtended;
            return FoveatedVrsPassScope.OpaqueOnly;
        }

        static string TrimIfNeeded(string value)
        {
            if (value.Length == 0) return value;
            if (!char.IsWhiteSpace(value[0]) && !char.IsWhiteSpace(value[value.Length - 1]))
                return value;
            return value.Trim();
        }
    }
}
