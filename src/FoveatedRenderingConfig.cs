using System;

namespace Ugevr
{
    public enum FoveatedRenderingPreset { Off, Conservative, Balanced, Performance }

    public static class FoveatedRenderingConfig
    {
        public const float DefaultDirtyThreshold = 0.005f;
        public static float Threshold(float value)
        {
            return value >= 0f && value <= 0.1f ? value : DefaultDirtyThreshold;
        }

        public const string Description =
            "Hardware foveated shading for D3D11 NVIDIA VRS or D3D12 Tier 2 where the renderer exposes scene commands. " +
            "Conservative keeps the widest sharp region. Performance reduces more peripheral detail. Unity 2019 V5 can only probe D3D12 support. " +
            "UGEVR_D3D11_VRS or UGEVR_D3D12_VRS overrides the selected API (0 disables, 1 enables). Restart required.";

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
    }
}
