using System;
using System.Collections.Generic;
using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityEngine
{
    public static partial class QualitySettings
    {
        public static AnisotropicFiltering anisotropicFiltering = AnisotropicFiltering.Enable;
        public static int particleRaycastBudget = 256;
        public static float lodBias = 1.5f;
        public static int maximumLODLevel = 0;
    }
}

namespace UnityEngine.Rendering.HighDefinition
{
    public enum FrameSettingsField
    {
        MotionVectors = 1,
        ObjectMotionVectors = 2,
        TransparentsWriteMotionVector = 3,
        Refraction = 4,
        SSR = 5,
        Bloom = 6,
        ShadowMaps = 7,
        CustomPass = 8,
        Postprocess = 9,
        LitShaderMode = 10,
        LODBiasMode = 11,
        LODBias = 12,
        MaximumLODLevelMode = 13,
        MaximumLODLevel = 14,
        MaterialQualityLevel = 15,
        Antialiasing = 16
    }

    public enum LitShaderMode { Forward, Deferred, Both }
    public enum LODBiasMode { FromQualitySettings, ScaleQualitySettings, OverrideQualitySettings }
    public enum MaximumLODLevelMode { FromQualitySettings, OverrideQualitySettings }
    public enum MaterialQuality { Low, Medium, High }

    public struct FakeBitArray
    {
        public ulong Bits;
        public bool this[uint index]
        {
            get => (Bits & (1UL << (int)index)) != 0;
            set
            {
                if (value) Bits |= 1UL << (int)index;
                else Bits &= ~(1UL << (int)index);
            }
        }
    }

    public struct FrameSettingsOverrideMask
    {
        public FakeBitArray mask;
    }

    public struct FrameSettings
    {
        public ulong EnabledMask;
        public LitShaderMode litShaderMode { get; set; }
        public LODBiasMode lodBiasMode;
        public float lodBias;
        public MaximumLODLevelMode maximumLODLevelMode;
        public int maximumLODLevel;
        public MaterialQuality materialQuality;

        public void SetEnabled(FrameSettingsField field, bool value)
        {
            ulong bit = 1UL << (int)field;
            if (value) EnabledMask |= bit;
            else EnabledMask &= ~bit;
        }

        public bool IsEnabled(FrameSettingsField field) => (EnabledMask & (1UL << (int)field)) != 0;
    }

    public struct RenderPipelineSettings
    {
        public LitShaderMode supportedLitShaderMode;
    }

    public sealed class HDRenderPipelineAsset
    {
        public RenderPipelineSettings currentPlatformRenderPipelineSettings { get; set; } =
            new RenderPipelineSettings { supportedLitShaderMode = LitShaderMode.Both };
    }

    public sealed class HDAdditionalCameraData : Component
    {
        public enum AntialiasingMode { None, FastApproximateAntialiasing, TemporalAntialiasing }
        public bool hasCustomRender { get; set; }
        public bool allowDynamicResolution;
        public bool fullscreenPassthrough;
        public AntialiasingMode antialiasing;
        public float taaSharpenStrength;
        public bool stopNaNs;
        public int SMAAQuality;
        public int flipYMode;
        public bool invertFaceCulling;
        public int probeLayerMask;
        public bool hasPersistentHistory;

        public bool customRenderingSettings;
        public FrameSettings m_RenderingPathCustomFrameSettings;
        public FrameSettingsOverrideMask renderingPathCustomFrameSettingsOverrideMask;

        public static HDAdditionalCameraData LastCopiedTarget;

        public void CopyTo(HDAdditionalCameraData destination)
        {
            destination.antialiasing = antialiasing;
            destination.allowDynamicResolution = allowDynamicResolution;
            destination.fullscreenPassthrough = fullscreenPassthrough;
            destination.customRenderingSettings = customRenderingSettings;
            destination.m_RenderingPathCustomFrameSettings = m_RenderingPathCustomFrameSettings;
            destination.renderingPathCustomFrameSettingsOverrideMask = renderingPathCustomFrameSettingsOverrideMask;
            LastCopiedTarget = destination;
        }
    }
}

static class FrameOpenXrSpaceWarpChecks
{
    static class HdrpEventHub
    {
        public static event Action<ScriptableRenderContext, Camera> beginCameraRendering;
        public static event Action<ScriptableRenderContext, Camera> endCameraRendering;

        public static void RaiseBegin(Camera camera) => beginCameraRendering?.Invoke(default, camera);
        public static void RaiseEnd(Camera camera) => endCameraRendering?.Invoke(default, camera);
    }

    static void Near(Action<bool, string> assert, double actual, double expected, string message) =>
        assert(Math.Abs(actual - expected) < 1e-6, message + ": actual=" + actual + ", expected=" + expected);

    public static void Run(Action<bool, string> assert)
    {
        ResolveTriStateChecks(assert);
        ResolvedSessionSpaceWarpChecks(assert);
        HdrpVrFrameProfileMotionVectorChecks(assert);
        HighDefinitionPassSpaceWarpMotionChecks(assert);
        SpaceWarpContinuityChecks(assert);
    }

    static void ResolveTriStateChecks(Action<bool, string> assert)
    {
        // Auto on ARM64 Steam Frame vs x64 desktop.
        assert(OpenXRSpaceWarp.Resolve("Auto", null, true), "Auto enables SpaceWarp on ARM64 Steam Frame");
        assert(OpenXRSpaceWarp.Resolve(" auto ", null, true), "Auto trims and ignores case");
        assert(OpenXRSpaceWarp.Resolve(null, null, true), "Missing config defaults to Auto on ARM64 Steam Frame");
        assert(OpenXRSpaceWarp.Resolve("", null, true), "Empty config defaults to Auto on ARM64 Steam Frame");
        assert(!OpenXRSpaceWarp.Resolve("Auto", null, false), "Auto keeps SpaceWarp off on x64 desktop");
        assert(!OpenXRSpaceWarp.Resolve(null, null, false), "Missing config keeps SpaceWarp off on x64 desktop");

        // Explicit opt-out on ARM64 Steam Frame (fail-closed).
        foreach (string off in new[] { "false", "FALSE", "0", "off", "OFF", "no", "NO", " false " })
        {
            assert(!OpenXRSpaceWarp.Resolve(off, null, true), "Config '" + off + "' disables SpaceWarp on ARM64 Frame");
            assert(!OpenXRSpaceWarp.Resolve("Auto", off, true), "Env '" + off + "' overrides Auto on ARM64 Frame");
            assert(!OpenXRSpaceWarp.Resolve("true", off, true), "Env '" + off + "' overrides config true");
        }

        // Explicit opt-in on x64 desktop.
        foreach (string on in new[] { "true", "TRUE", "1", "on", "ON", "yes", "YES", " true " })
        {
            assert(OpenXRSpaceWarp.Resolve(on, null, false), "Config '" + on + "' enables SpaceWarp on desktop OpenXR");
            assert(OpenXRSpaceWarp.Resolve("Auto", on, false), "Env '" + on + "' overrides Auto on desktop OpenXR");
            assert(OpenXRSpaceWarp.Resolve("false", on, false), "Env '" + on + "' overrides config false");
        }

        // Env Auto overrides explicit config to platform Auto default.
        assert(OpenXRSpaceWarp.Resolve("false", "Auto", true), "Env Auto overrides config false on ARM64 Frame");
        assert(!OpenXRSpaceWarp.Resolve("true", "Auto", false), "Env Auto overrides config true on desktop");

        // Empty/whitespace env defers to config.
        assert(!OpenXRSpaceWarp.Resolve("false", "", true), "Empty env defers to config false");
        assert(OpenXRSpaceWarp.Resolve("true", "   ", false), "Whitespace env defers to config true");

        // Unrecognized values fail closed.
        assert(!OpenXRSpaceWarp.Resolve("unknown", null, true), "Unrecognized config fails closed even on ARM64 Frame");
        assert(!OpenXRSpaceWarp.Resolve("true", "maybe", true), "Unrecognized env fails closed over config true");

        // Legacy Enabled(bool, string) compatibility preserved.
        assert(!OpenXRSpaceWarp.Enabled(false, null) && OpenXRSpaceWarp.Enabled(true, null) &&
            !OpenXRSpaceWarp.Enabled(true, "0") && OpenXRSpaceWarp.Enabled(false, "1") &&
            OpenXRSpaceWarp.Enabled(false, "true") && !OpenXRSpaceWarp.Enabled(true, "unknown"),
            "Legacy OpenXRSpaceWarp.Enabled remains backward compatible");
    }

    static void ResolvedSessionSpaceWarpChecks(Action<bool, string> assert)
    {
        var xrRoute = new SessionRoute(new[] { "game", "-ugevrOpenXR", @"C:\xr\openxr_loader.dll" });
        var vrRoute = new SessionRoute(new[] { "game" });
        var env = new Dictionary<string, string>();
        ResolvedSession Make(SessionRoute route) => new ResolvedSession(route,
            (kind, arm) => UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, kind, isFrameArm64: arm),
            false, 0f, key => env.TryGetValue(key, out var v) ? v : null);

        // ARM64 Steam Frame OpenXR: Auto enables when pipeline & motion vectors supported.
        env["UGEVR_FRAME_STANDALONE"] = "1";
        env["UGEVR_LINUX_HOST_ARCH"] = "arm64";
        env["UGEVR_FRAME_RUNTIME"] = "openxr";
        var frameXr = Make(xrRoute);
        assert(frameXr.FrameArm64, "ARM64 Steam Frame OpenXR sets FrameArm64");
        assert(frameXr.SpaceWarp("Auto", true, true) && frameXr.Summary().Contains("SpaceWarp=enabled"),
            "ARM64 Steam Frame OpenXR auto-enables SpaceWarp");
        assert(!frameXr.SpaceWarp("Auto", false, true) && frameXr.Summary().Contains("SpaceWarp=unsupported_pipeline"),
            "Unsupported pipeline records unsupported_pipeline refusal");
        assert(!frameXr.SpaceWarp("Auto", true, false) && frameXr.Summary().Contains("SpaceWarp=missing_motion_vectors"),
            "Missing motion vectors records missing_motion_vectors refusal");
        assert(!frameXr.SpaceWarp("false", true, true) && frameXr.Summary().Contains("SpaceWarp=off"),
            "Explicit config false opts out on ARM64 Steam Frame OpenXR");

        // Explicit env opt-out overrides both Auto and explicit config true.
        env["UGEVR_OPENXR_SPACE_WARP"] = "0";
        var frameXrOptOut = Make(xrRoute);
        assert(!frameXrOptOut.SpaceWarp("Auto", true, true) && frameXrOptOut.Summary().Contains("SpaceWarp=off"),
            "UGEVR_OPENXR_SPACE_WARP=0 opts out of Auto on ARM64 Frame");
        assert(!frameXrOptOut.SpaceWarp("true", true, true) && frameXrOptOut.Summary().Contains("SpaceWarp=off"),
            "UGEVR_OPENXR_SPACE_WARP=0 overrides config true on ARM64 Frame");

        // ARM64 Steam Frame OpenVR: Auto stays off, explicit true reports unsupported_route.
        env.Remove("UGEVR_OPENXR_SPACE_WARP");
        env["UGEVR_FRAME_RUNTIME"] = "openvr";
        var frameVr = Make(vrRoute);
        assert(frameVr.FrameArm64, "ARM64 Steam Frame OpenVR sets FrameArm64");
        assert(!frameVr.SpaceWarp("Auto", true, true) && frameVr.Summary().Contains("SpaceWarp=off"),
            "Auto does not request SpaceWarp on OpenVR even on ARM64 Frame");
        assert(!frameVr.SpaceWarp("true", true, true) && frameVr.Summary().Contains("SpaceWarp=unsupported_route"),
            "Explicit SpaceWarp on OpenVR refuses with unsupported_route");

        // x64 Desktop OpenXR: Auto stays off, explicit config true and env=1 enable.
        env.Clear();
        env["UGEVR_LINUX_HOST_ARCH"] = "x64";
        var desktopXr = Make(xrRoute);
        assert(!desktopXr.FrameArm64, "x64 desktop does not set FrameArm64");
        assert(!desktopXr.SpaceWarp("Auto", true, true) && desktopXr.Summary().Contains("SpaceWarp=off"),
            "Desktop OpenXR keeps SpaceWarp off under Auto");
        assert(desktopXr.SpaceWarp("true", true, true) && desktopXr.Summary().Contains("SpaceWarp=enabled"),
            "Desktop OpenXR allows explicit config true");
        assert(!desktopXr.SpaceWarp(false, true, true) && desktopXr.SpaceWarp(true, true, true),
            "Legacy bool SpaceWarp overload remains compatible");

        env["UGEVR_OPENXR_SPACE_WARP"] = "1";
        var desktopXrEnv = Make(xrRoute);
        assert(desktopXrEnv.SpaceWarp("Auto", true, true) && desktopXrEnv.SpaceWarp("false", true, true),
            "UGEVR_OPENXR_SPACE_WARP=1 enables SpaceWarp on desktop OpenXR");
    }

    static void HdrpVrFrameProfileMotionVectorChecks(Action<bool, string> assert)
    {
        var asset = new UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset();
        var logs = new List<string>();
        var defaultProfile = new HdrpVrFrameProfile(asset, HdrpVrPerformanceMode.PerformanceLite, 0f, logs.Add, preserveMotionVectors: false);
        var warpProfile = new HdrpVrFrameProfile(asset, HdrpVrPerformanceMode.PerformanceLite, 0f, logs.Add, preserveMotionVectors: true);

        assert(defaultProfile.Valid && !defaultProfile.PreserveMotionVectors, "Default HDRP VR profile initializes cleanly");
        assert(warpProfile.Valid && warpProfile.PreserveMotionVectors, "SpaceWarp HDRP VR profile initializes cleanly");
        assert(warpProfile.DisabledFieldCount == defaultProfile.DisabledFieldCount - 3,
            "preserveMotionVectors omits exactly the three motion vector FrameSettings fields");

        var initialSettings = new UnityEngine.Rendering.HighDefinition.FrameSettings();
        foreach (UnityEngine.Rendering.HighDefinition.FrameSettingsField field in
            Enum.GetValues(typeof(UnityEngine.Rendering.HighDefinition.FrameSettingsField)))
            initialSettings.SetEnabled(field, true);

        var data = new UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData
        {
            customRenderingSettings = false,
            antialiasing = UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing,
            m_RenderingPathCustomFrameSettings = initialSettings,
            renderingPathCustomFrameSettingsOverrideMask = default
        };
        var balancedProfile = new HdrpVrFrameProfile(asset, HdrpVrPerformanceMode.Balanced, 0f, logs.Add, preserveMotionVectors: false);
        var camera = new Camera { AttachedComponents = new Component[] { data } };

        var origShadows = QualitySettings.shadows;
        var origShadowDistance = QualitySettings.shadowDistance;
        var origAniso = QualitySettings.anisotropicFiltering;
        var origSoftParticles = QualitySettings.softParticles;
        var origRealtimeProbes = QualitySettings.realtimeReflectionProbes;
        var origParticleBudget = QualitySettings.particleRaycastBudget;
        var origLodBias = QualitySettings.lodBias;
        var origMaxLod = QualitySettings.maximumLODLevel;
        try
        {
            QualitySettings.shadows = ShadowQuality.All;
            QualitySettings.shadowDistance = 120f;
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;
            QualitySettings.softParticles = true;
            QualitySettings.realtimeReflectionProbes = true;
            QualitySettings.particleRaycastBudget = 512;
            QualitySettings.lodBias = 1.5f;
            QualitySettings.maximumLODLevel = 0;

            // Without preserveMotionVectors: motion vector fields ARE disabled.
            using (defaultProfile.Begin(camera))
            {
                assert(data.customRenderingSettings, "Default profile enables customRenderingSettings during Begin");
                var fs = data.m_RenderingPathCustomFrameSettings;
                var mask = data.renderingPathCustomFrameSettingsOverrideMask.mask;
                assert(!fs.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.MotionVectors) &&
                    mask[(uint)UnityEngine.Rendering.HighDefinition.FrameSettingsField.MotionVectors],
                    "Default profile disables MotionVectors");
                assert(!fs.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.ObjectMotionVectors) &&
                    mask[(uint)UnityEngine.Rendering.HighDefinition.FrameSettingsField.ObjectMotionVectors],
                    "Default profile disables ObjectMotionVectors");
                assert(!fs.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.TransparentsWriteMotionVector) &&
                    mask[(uint)UnityEngine.Rendering.HighDefinition.FrameSettingsField.TransparentsWriteMotionVector],
                    "Default profile disables TransparentsWriteMotionVector");
                assert(!fs.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.SSR) &&
                    !fs.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.ShadowMaps) &&
                    !fs.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.CustomPass) &&
                    !fs.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.Antialiasing),
                    "Default profile disables other HDRP VR fields including Antialiasing");
                assert(data.antialiasing == UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData.AntialiasingMode.None,
                    "PerformanceLite reversibly sets antialiasing=None while FrameSettings.Antialiasing is disabled");
                assert(QualitySettings.shadows == ShadowQuality.Disable && QualitySettings.shadowDistance == 0f,
                    "PerformanceLite disables shadows during Begin");
            }
            assert(!data.customRenderingSettings &&
                data.antialiasing == UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing &&
                data.m_RenderingPathCustomFrameSettings.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.MotionVectors) &&
                data.renderingPathCustomFrameSettingsOverrideMask.mask.Bits == 0 &&
                QualitySettings.shadows == ShadowQuality.All && QualitySettings.shadowDistance == 120f,
                "End restores exact original HDAdditionalCameraData, antialiasing, and shadow settings");

            // Balanced mode does not disable FrameSettings.Antialiasing, so it leaves antialiasing untouched.
            using (balancedProfile.Begin(camera))
            {
                assert(data.antialiasing == UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing,
                    "Balanced profile preserves antialiasing mode when FrameSettings.Antialiasing stays enabled");
            }
            assert(data.antialiasing == UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing,
                "Balanced profile End preserves antialiasing mode");

            // With preserveMotionVectors=true: motion vector fields stay enabled while other VR speedups remain active.
            using (warpProfile.Begin(camera))
            {
                assert(data.customRenderingSettings, "SpaceWarp profile enables customRenderingSettings during Begin");
                var fs = data.m_RenderingPathCustomFrameSettings;
                var mask = data.renderingPathCustomFrameSettingsOverrideMask.mask;
                assert(fs.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.MotionVectors) &&
                    !mask[(uint)UnityEngine.Rendering.HighDefinition.FrameSettingsField.MotionVectors],
                    "SpaceWarp profile preserves MotionVectors");
                assert(fs.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.ObjectMotionVectors) &&
                    !mask[(uint)UnityEngine.Rendering.HighDefinition.FrameSettingsField.ObjectMotionVectors],
                    "SpaceWarp profile preserves ObjectMotionVectors");
                assert(fs.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.TransparentsWriteMotionVector) &&
                    !mask[(uint)UnityEngine.Rendering.HighDefinition.FrameSettingsField.TransparentsWriteMotionVector],
                    "SpaceWarp profile preserves TransparentsWriteMotionVector");
                assert(!fs.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.SSR) &&
                    !fs.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.Bloom) &&
                    !fs.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.ShadowMaps) &&
                    !fs.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.CustomPass) &&
                    mask[(uint)UnityEngine.Rendering.HighDefinition.FrameSettingsField.SSR],
                    "SpaceWarp profile retains all other HDRP VR speedups");
            }
            assert(!data.customRenderingSettings && QualitySettings.shadows == ShadowQuality.All,
                "SpaceWarp profile End restores camera and shadow settings");

            // Session quality tuning applies and restores cleanly.
            warpProfile.EnsureSessionQuality();
            assert(QualitySettings.anisotropicFiltering == AnisotropicFiltering.Disable &&
                !QualitySettings.softParticles && !QualitySettings.realtimeReflectionProbes &&
                QualitySettings.particleRaycastBudget == 0 && QualitySettings.lodBias <= 0.351f &&
                QualitySettings.maximumLODLevel == 1,
                "EnsureSessionQuality applies PerformanceLite quality caps");
            warpProfile.RestoreSessionQuality();
            assert(QualitySettings.anisotropicFiltering == AnisotropicFiltering.ForceEnable &&
                QualitySettings.softParticles && QualitySettings.realtimeReflectionProbes &&
                QualitySettings.particleRaycastBudget == 512 && QualitySettings.lodBias == 1.5f &&
                QualitySettings.maximumLODLevel == 0,
                "RestoreSessionQuality restores exact original QualitySettings");
        }
        finally
        {
            warpProfile.RestoreSessionQuality();
            QualitySettings.shadows = origShadows;
            QualitySettings.shadowDistance = origShadowDistance;
            QualitySettings.anisotropicFiltering = origAniso;
            QualitySettings.softParticles = origSoftParticles;
            QualitySettings.realtimeReflectionProbes = origRealtimeProbes;
            QualitySettings.particleRaycastBudget = origParticleBudget;
            QualitySettings.lodBias = origLodBias;
            QualitySettings.maximumLODLevel = origMaxLod;
        }
    }

    static void HighDefinitionPassSpaceWarpMotionChecks(Action<bool, string> assert)
    {
        var asset = new UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset();
        var prevPipeline = GraphicsSettings.currentRenderPipeline;
        var prevVersion = Application.unityVersion;
        var prevRender = Camera.PipelineRender;
        var origAniso = QualitySettings.anisotropicFiltering;
        var origLodBias = QualitySettings.lodBias;
        var origMaxLod = QualitySettings.maximumLODLevel;
        var origShadows = QualitySettings.shadows;
        var origShadowDistance = QualitySettings.shadowDistance;

        try
        {
            GraphicsSettings.currentRenderPipeline = asset;
            Application.unityVersion = "6000.0.40f1";
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.Enable;
            QualitySettings.lodBias = 1.0f;
            QualitySettings.maximumLODLevel = 0;
            QualitySettings.shadows = ShadowQuality.All;
            QualitySettings.shadowDistance = 100f;

            var initialSettings = new UnityEngine.Rendering.HighDefinition.FrameSettings();
            foreach (UnityEngine.Rendering.HighDefinition.FrameSettingsField field in
                Enum.GetValues(typeof(UnityEngine.Rendering.HighDefinition.FrameSettingsField)))
                initialSettings.SetEnabled(field, true);

            var sourceData = new UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData
            {
                antialiasing = UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData.AntialiasingMode.None,
                customRenderingSettings = false,
                m_RenderingPathCustomFrameSettings = initialSettings
            };
            var source = new Camera
            {
                enabled = true,
                nearClipPlane = 0.2f,
                farClipPlane = 500f,
                AttachedComponents = new Component[] { sourceData }
            };

            var leftTarget = new RenderTexture { width = 1024, height = 1024 };
            var rightTarget = new RenderTexture { width = 1024, height = 1024 };
            var proj = Matrix4x4.Frustum(-0.8f, 0.8f, -0.7f, 0.7f, 0.2f, 500f);
            var predicted = new Camera
            {
                enabled = false,
                nearClipPlane = 0.2f,
                farClipPlane = 500f,
                targetTexture = leftTarget,
                rect = new Rect(0, 0, 1, 1),
                projectionMatrix = proj,
                worldToCameraMatrix = Matrix4x4.identity
            };

            var profile = new HdrpVrFrameProfile(asset, HdrpVrPerformanceMode.PerformanceLite, 0f, null, preserveMotionVectors: true);
            var pass = new HighDefinitionCameraPass(
                typeof(UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData).AssemblyQualifiedName,
                typeof(UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset).FullName,
                typeof(HdrpEventHub));

            Camera observedEye = null;
            bool observedProfileApplied = false;
            bool observedMotionVectorsPreserved = false;
            bool observedMotionDepthMode = false;
            bool observedNonJittered = false;

            UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData.LastCopiedTarget = null;
            Camera.PipelineRender = cam =>
            {
                HdrpEventHub.RaiseBegin(cam);
                observedEye = cam;
                const DepthTextureMode required = DepthTextureMode.Depth | DepthTextureMode.MotionVectors;
                observedMotionDepthMode = (cam.depthTextureMode & required) == required;
                observedNonJittered = UnityValue.Same(cam.nonJitteredProjectionMatrix, proj);
                var eyeData = UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData.LastCopiedTarget;
                if (eyeData != null && ReferenceEquals(eyeData.gameObject, cam.gameObject))
                {
                    observedProfileApplied = eyeData.customRenderingSettings &&
                        !eyeData.m_RenderingPathCustomFrameSettings.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.SSR);
                    observedMotionVectorsPreserved =
                        eyeData.m_RenderingPathCustomFrameSettings.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.MotionVectors) &&
                        eyeData.m_RenderingPathCustomFrameSettings.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.ObjectMotionVectors) &&
                        eyeData.m_RenderingPathCustomFrameSettings.IsEnabled(UnityEngine.Rendering.HighDefinition.FrameSettingsField.TransparentsWriteMotionVector);
                }
                HdrpEventHub.RaiseEnd(cam);
            };

            using (var adapter = new OpenXrSrpEyes(pass) { HdrpProfile = profile })
            {
                adapter.BeginPair(leftTarget, rightTarget);
                assert(QualitySettings.anisotropicFiltering == AnisotropicFiltering.Disable,
                    "OpenXrSrpEyes.BeginPair applies HDRP session quality");

                var rendered = adapter.Draw(source, predicted, 0, default, default, requestMotion: true);
                assert(rendered != null && rendered == observedEye && rendered != source && !rendered.enabled,
                    "HDRP SpaceWarp draw renders on private eye camera");
                assert(observedMotionDepthMode,
                    "HighDefinitionCameraPass sets Depth|MotionVectors on AA=None private eye when requestMotion is true");
                assert(observedNonJittered,
                    "HighDefinitionCameraPass sets nonJitteredProjectionMatrix on AA=None private eye when requestMotion is true");
                assert(observedProfileApplied && observedMotionVectorsPreserved,
                    "OpenXrSrpEyes applies HdrpVrFrameProfile with preserved MotionVectors to private HDRP eye");
                assert(!sourceData.customRenderingSettings && QualitySettings.shadows == ShadowQuality.All,
                    "OpenXrSrpEyes restores source HDAdditionalCameraData and shadows immediately after Draw");
            }
            assert(QualitySettings.anisotropicFiltering == AnisotropicFiltering.Enable &&
                QualitySettings.lodBias == 1.0f && QualitySettings.maximumLODLevel == 0,
                "OpenXrSrpEyes.Dispose restores HDRP session quality");
        }
        finally
        {
            GraphicsSettings.currentRenderPipeline = prevPipeline;
            Application.unityVersion = prevVersion;
            Camera.PipelineRender = prevRender;
            QualitySettings.anisotropicFiltering = origAniso;
            QualitySettings.lodBias = origLodBias;
            QualitySettings.maximumLODLevel = origMaxLod;
            QualitySettings.shadows = origShadows;
            QualitySettings.shadowDistance = origShadowDistance;
        }
    }

    static void SpaceWarpContinuityChecks(Action<bool, string> assert)
    {
        var warp = new OpenXRSpaceWarp();
        var origin = new TrackingOrigin();
        var pose = new RigidPose(new Position(1, 2, 3), Orientation.Yaw(Math.PI / 2));

        var first = warp.Sample(pose, origin, 2, true, 10, 1, true);
        assert(first.Continuity == 1 && first.Qw == 1f, "First sample starts history with continuity=1");

        var stationary = warp.Sample(pose, origin, 2, true, 10, 2, true);
        assert(stationary.Continuity == 2, "Consecutive stationary frame establishes continuity=2");
        Near(assert, stationary.Qw, 1, "Stationary delta Qw");
        Near(assert, stationary.X, 0, "Stationary delta X");
        Near(assert, stationary.Y, 0, "Stationary delta Y");
        Near(assert, stationary.Z, 0, "Stationary delta Z");

        var moved = new RigidPose(new Position(1.4, 2.2, 3), Orientation.Yaw(Math.PI / 2 + 0.2));
        var delta = warp.Sample(moved, origin, 2, true, 10, 3, true);
        assert(delta.Continuity == 2, "Consecutive moving frame keeps continuity=2");
        Near(assert, delta.X, 0, "Moved delta X");
        Near(assert, delta.Y, 0.1, "Moved delta Y");
        Near(assert, delta.Z, -0.2, "Moved delta Z");
        Near(assert, delta.Qy, -Math.Sin(0.1), "Moved delta Qy");
        Near(assert, delta.Qw, Math.Cos(0.1), "Moved delta Qw");

        // Camera switch resets continuity to 1, next frame recovers to 2.
        assert(warp.Sample(moved, origin, 2, true, 11, 4, true).Continuity == 1, "Camera switch resets continuity");
        assert(warp.Sample(moved, origin, 2, true, 11, 5, true).Continuity == 2, "Camera switch recovers on next frame");

        // Frame gap resets continuity.
        assert(warp.Sample(moved, origin, 2, true, 11, 7, true).Continuity == 1, "Frame gap resets continuity");
        assert(warp.Sample(moved, origin, 2, true, 11, 8, true).Continuity == 2, "Recovers after frame gap");

        // Not playing or invalid camera clears history (continuity=0) and requires fresh continuity=1.
        assert(warp.Sample(moved, origin, 2, true, 11, 9, false).Continuity == 0, "Paused/unfocused emits continuity=0");
        assert(warp.Sample(moved, origin, 2, true, 11, 10, true).Continuity == 1, "Resume starts fresh continuity=1");
        assert(warp.Sample(moved, origin, 2, true, 11, 11, true).Continuity == 2, "Second resumed frame reaches continuity=2");
        assert(warp.Sample(moved, origin, 2, true, 0, 12, true).Continuity == 0, "Invalid camera selection emits continuity=0");
        assert(warp.Sample(moved, origin, 2, true, 11, 13, true).Continuity == 1, "Valid camera after invalid restarts history");

        // Origin recenter, scale change, and camera offset change all break continuity cleanly.
        assert(warp.Sample(moved, origin, 2, true, 11, 14, true).Continuity == 2, "Re-established before recenter");
        origin.RecenterPosition(new Position(0, 1, 0));
        assert(warp.Sample(moved, origin, 2, true, 11, 15, true).Continuity == 1, "Origin recenter resets continuity");
        assert(warp.Sample(moved, origin, 2, true, 11, 16, true).Continuity == 2, "Re-established before scale change");
        assert(warp.Sample(moved, origin, 1, true, 11, 17, true).Continuity == 1, "Tracking scale change resets continuity");
        assert(warp.Sample(moved, origin, 1, true, 11, 18, true).Continuity == 2, "Re-established before offset change");
        origin.Offset = CameraOffset.Parse("custom:10,20,30");
        assert(warp.Sample(moved, origin, 1, true, 11, 19, true).Continuity == 1, "Camera offset change resets continuity");

        // Zero steady-state allocations on Sample().
        int frame = 20;
        warp.Sample(moved, origin, 1, true, 11, frame++, true);
        NoAllocations.OnCurrentThread(assert, 2000, i =>
        {
            var s = warp.Sample(moved, origin, 1, true, 11, frame + i, true);
            if (s.Continuity != 2) throw new Exception("Expected continuous steady-state sample");
        });
    }
}
