using System;
using Ugevr;
using UnityEngine;

internal static class HdrpStereoCapabilityChecks
{
    internal static void Run(Action<bool, string> assert)
    {
        CheckLayoutOwnership(assert);
        var hybridInput = new HdrpStereoProbeInput
        {
            IsUnity6 = true,
            IsHdrp = true,
            IsD3D11 = true,
            Supports2DArray = true,
            XrMaxViews = 2,
            KeywordApiAvailable = true,
            HasGlobalStereoInstancingKeyword = true,
            HasDefaultShader = true,
            DefaultShaderSupportsStereoInstancing = true,
            InspectedSceneShaders = 12,
            StereoInstancingSceneShaders = 8,
            SpiRequested = true,
            MultiPassRequested = true
        };

        // 1. Hybrid XR-shader Unity 6 HDRP build admits SPI with Multi-Pass XRLayout fallback.
        var hybrid = HdrpStereoCapability.Evaluate(hybridInput);
        assert(hybrid.SpiAdmitted && hybrid.Route == HdrpStereoRoute.SinglePassInstanced,
            "Verified STEREO_INSTANCING_ON shaders admit SPI");
        assert(hybrid.MultiPassAdmitted && hybrid.FallbackRoute == HdrpStereoRoute.MultiPassXrLayout,
            "Admitted SPI retains Multi-Pass XRLayout as fallback");
        assert(hybrid.Reason == "spi_stereo_instancing_verified",
            "Verified SPI reports explicit admission reason");

        // 2. Flat-screen Unity 6 HDRP build with s_XrMaxViews=2 and internal global keyword only
        //    (default HDRP/Lit stripped of STEREO_INSTANCING_ON) fails closed to Multi-Pass XRLayout.
        var flatStrippedDefault = hybridInput;
        flatStrippedDefault.DefaultShaderSupportsStereoInstancing = false;
        flatStrippedDefault.StereoInstancingSceneShaders = 0;
        var flatDecision = HdrpStereoCapability.Evaluate(flatStrippedDefault);
        assert(!flatDecision.SpiAdmitted && flatDecision.Route == HdrpStereoRoute.MultiPassXrLayout,
            "Stripped default HDRP shader refuses SPI and falls back to Multi-Pass XRLayout");
        assert(flatDecision.MultiPassAdmitted && flatDecision.Reason == "spi_default_shader_missing_stereo_instancing",
            "Stripped default HDRP shader reports exact refusal reason");

        // 3. Default shader passing with zero stereo scene shaders must ALSO refuse SPI (no false positive).
        var defaultOnlyNoScene = hybridInput;
        defaultOnlyNoScene.InspectedSceneShaders = 10;
        defaultOnlyNoScene.StereoInstancingSceneShaders = 0;
        var defaultOnlyDecision = HdrpStereoCapability.Evaluate(defaultOnlyNoScene);
        assert(!defaultOnlyDecision.SpiAdmitted && defaultOnlyDecision.Route == HdrpStereoRoute.MultiPassXrLayout,
            "Zero stereo scene shaders refuses SPI even when default shader reports keyword");
        assert(defaultOnlyDecision.Reason == "spi_scene_shaders_missing_stereo_instancing",
            "Zero stereo scene shaders reports exact refusal reason");

        // 3b. Flat-screen build where defaultShader is absent and no non-internal scene shaders
        //     have STEREO_INSTANCING_ON also refuses SPI and falls back to Multi-Pass XRLayout.
        var noDefaultNoScene = hybridInput;
        noDefaultNoScene.HasDefaultShader = false;
        noDefaultNoScene.DefaultShaderSupportsStereoInstancing = false;
        noDefaultNoScene.InspectedSceneShaders = 10;
        noDefaultNoScene.StereoInstancingSceneShaders = 0;
        var noSceneDecision = HdrpStereoCapability.Evaluate(noDefaultNoScene);
        assert(!noSceneDecision.SpiAdmitted && noSceneDecision.Route == HdrpStereoRoute.MultiPassXrLayout,
            "Missing scene STEREO_INSTANCING_ON refuses SPI and falls back to Multi-Pass XRLayout");
        assert(noSceneDecision.Reason == "spi_scene_shaders_missing_stereo_instancing",
            "Missing scene stereo shaders reports exact refusal reason");

        // 3c. Independent MultiPassRequested=false is honored when SPI is refused.
        var spiOnlyRefused = flatStrippedDefault;
        spiOnlyRefused.MultiPassRequested = false;
        var spiOnlyDecision = HdrpStereoCapability.Evaluate(spiOnlyRefused);
        assert(!spiOnlyDecision.SpiAdmitted && !spiOnlyDecision.MultiPassAdmitted &&
            spiOnlyDecision.Route == HdrpStereoRoute.Sequential &&
            spiOnlyDecision.FallbackRoute == HdrpStereoRoute.Sequential,
            "Disabling HdrpSharedStereoCull routes refused SPI to Sequential instead of forcing Multi-Pass");

        // 4. Custom HDRP without defaultShader still admits SPI when real scene shaders verify keyword.
        var noDefaultWithScene = noDefaultNoScene;
        noDefaultWithScene.StereoInstancingSceneShaders = 3;
        var customSceneDecision = HdrpStereoCapability.Evaluate(noDefaultWithScene);
        assert(customSceneDecision.SpiAdmitted && customSceneDecision.Route == HdrpStereoRoute.SinglePassInstanced,
            "Custom HDRP without defaultShader admits SPI when verified scene shaders exist");

        // 5. Missing global STEREO_INSTANCING_ON keyword refuses SPI even if flags look enabled.
        var noGlobal = hybridInput;
        noGlobal.HasGlobalStereoInstancingKeyword = false;
        var noGlobalDecision = HdrpStereoCapability.Evaluate(noGlobal);
        assert(!noGlobalDecision.SpiAdmitted && noGlobalDecision.Route == HdrpStereoRoute.MultiPassXrLayout &&
            noGlobalDecision.Reason == "spi_global_stereo_instancing_keyword_missing",
            "Missing global STEREO_INSTANCING_ON keyword refuses SPI and falls back");

        // 6. Unavailable Unity keyword reflection API fails closed to Multi-Pass XRLayout.
        var noApi = hybridInput;
        noApi.KeywordApiAvailable = false;
        var noApiDecision = HdrpStereoCapability.Evaluate(noApi);
        assert(!noApiDecision.SpiAdmitted && noApiDecision.Route == HdrpStereoRoute.MultiPassXrLayout &&
            noApiDecision.Reason == "spi_shader_keyword_api_unavailable",
            "Unavailable shader keyword API fails closed to Multi-Pass XRLayout");

        // 7. s_XrMaxViews < 2 or missing 2DArray support refuses SPI and falls back to Multi-Pass XRLayout.
        var lowViews = hybridInput;
        lowViews.XrMaxViews = 1;
        var lowViewsDecision = HdrpStereoCapability.Evaluate(lowViews);
        assert(!lowViewsDecision.SpiAdmitted && lowViewsDecision.Route == HdrpStereoRoute.MultiPassXrLayout &&
            lowViewsDecision.Reason == "spi_shader_config_xr_max_views_lt_2",
            "s_XrMaxViews < 2 refuses SPI and falls back");

        var noArray = hybridInput;
        noArray.Supports2DArray = false;
        var noArrayDecision = HdrpStereoCapability.Evaluate(noArray);
        assert(!noArrayDecision.SpiAdmitted && noArrayDecision.Route == HdrpStereoRoute.MultiPassXrLayout &&
            noArrayDecision.Reason == "spi_no_2d_array_textures",
            "Missing Texture2DArray support refuses SPI and falls back");

        // 8. Explicit Multi-Pass only (SPI disabled) selects Multi-Pass XRLayout without probing SPI.
        var multiOnly = hybridInput;
        multiOnly.SpiRequested = false;
        multiOnly.MultiPassRequested = true;
        var multiDecision = HdrpStereoCapability.Evaluate(multiOnly);
        assert(!multiDecision.SpiAdmitted && multiDecision.MultiPassAdmitted &&
            multiDecision.Route == HdrpStereoRoute.MultiPassXrLayout && multiDecision.Reason == "multipass_selected",
            "Explicit Multi-Pass only selects Multi-Pass XRLayout");

        // 9. Both disabled or non-Unity6/non-HDRP/non-D3D11 stay on Sequential.
        var noneRequested = hybridInput;
        noneRequested.SpiRequested = false;
        noneRequested.MultiPassRequested = false;
        assert(HdrpStereoCapability.Evaluate(noneRequested).Route == HdrpStereoRoute.Sequential,
            "Disabled SPI and Multi-Pass stay on sequential rendering");

        var unity2019 = hybridInput;
        unity2019.IsUnity6 = false;
        assert(HdrpStereoCapability.Evaluate(unity2019).Route == HdrpStereoRoute.Sequential,
            "Non-Unity-6 players stay on sequential rendering");

        var nonHdrp = hybridInput;
        nonHdrp.IsHdrp = false;
        assert(HdrpStereoCapability.Evaluate(nonHdrp).Route == HdrpStereoRoute.Sequential,
            "Non-HDRP pipelines stay on sequential rendering");

        var nonD3d11 = hybridInput;
        nonD3d11.IsD3D11 = false;
        assert(HdrpStereoCapability.Evaluate(nonD3d11).Route == HdrpStereoRoute.Sequential,
            "Non-D3D11 graphics APIs stay on sequential rendering");

        // 10. Scene shader filter excludes Unity built-in error/internal/UI shaders.
        assert(!HdrpStereoCapability.IsSceneShaderName(null) && !HdrpStereoCapability.IsSceneShaderName(""),
            "Empty shader names are excluded");
        assert(!HdrpStereoCapability.IsSceneShaderName("Hidden/InternalErrorShader"),
            "Hidden shaders are excluded from scene stereo evidence");
        assert(!HdrpStereoCapability.IsSceneShaderName("UI/Default") &&
            !HdrpStereoCapability.IsSceneShaderName("Sprites/Default") &&
            !HdrpStereoCapability.IsSceneShaderName("GUI/Text Shader") &&
            !HdrpStereoCapability.IsSceneShaderName("TextMeshPro/Distance Field"),
            "UI/sprite/TMP shaders are excluded from scene stereo evidence");
        assert(HdrpStereoCapability.IsSceneShaderName("HDRP/Lit") &&
            HdrpStereoCapability.IsSceneShaderName("Shader Graphs/RoomWall"),
            "Real HDRP and ShaderGraph shaders qualify as scene shaders");

        // 11. HUD redraw interval clamping stays within 1..12.
        assert(HdrpStereoCapability.ClampHudInterval(-5) == 1 &&
            HdrpStereoCapability.ClampHudInterval(0) == 1 &&
            HdrpStereoCapability.ClampHudInterval(6) == 6 &&
            HdrpStereoCapability.ClampHudInterval(12) == 12 &&
            HdrpStereoCapability.ClampHudInterval(99) == 12,
            "FrameCompositorHudInterval clamps cleanly to 1..12");

        // 12. EyeNearClipScope passed by ref applies and restores cleanly (regression for value-copy leak).
        var clipCamera = new Camera { nearClipPlane = 0.3f, farClipPlane = 1000f };
        var scope = new EyeNearClipScope(clipCamera, 0.04f, 1.0);
        try
        {
            ApplyNearClipByRef(ref scope);
            assert(Math.Abs(clipCamera.nearClipPlane - 0.04f) < 1e-6f,
                "Ref-passed EyeNearClipScope clamps camera near clip plane");
        }
        finally
        {
            scope.Dispose();
        }
        assert(Math.Abs(clipCamera.nearClipPlane - 0.3f) < 1e-6f,
            "Ref-passed EyeNearClipScope restores original camera near clip plane without conflict");

        // 13. Mismatched HUD capture (frames 6, 12, 18) vs stereo submission (odd frames 5, 7, 9, 11, 13, 19)
        //     delivers every pending capture without stalling or redundant re-uploads, and hides when stale.
        bool hide;
        assert(!HdrpStereoCapability.ShouldPresentHudUpdate(5, -1, -1, 6, false, out hide) && hide,
            "Undrawn HUD stays hidden before first capture");
        assert(HdrpStereoCapability.ShouldPresentHudUpdate(7, 6, -1, 6, false, out hide) && !hide,
            "Capture on frame 6 presents on next stereo submission at frame 7");
        assert(!HdrpStereoCapability.ShouldPresentHudUpdate(9, 6, 6, 6, true, out hide) && !hide,
            "Already-presented capture stays visible without re-uploading at frame 9");
        assert(!HdrpStereoCapability.ShouldPresentHudUpdate(11, 6, 6, 6, true, out hide) && !hide,
            "Already-presented capture stays visible without re-uploading at frame 11");
        assert(HdrpStereoCapability.ShouldPresentHudUpdate(13, 12, 6, 6, true, out hide) && !hide,
            "New capture on frame 12 presents on next stereo submission at frame 13");
        assert(HdrpStereoCapability.ShouldPresentHudUpdate(19, 18, 12, 6, true, out hide) && !hide,
            "New capture on frame 18 presents on next stereo submission at frame 19");
        assert(!HdrpStereoCapability.ShouldPresentHudUpdate(26, 18, 18, 6, true, out hide) && hide,
            "Stale capture beyond interval+2 hides cleanly");

        // 14. Supported HDRP Unity versions cover Unity 2022.3+ and Unity 6 (6000.x), excluding older releases.
        assert(HdrpStereoCapability.IsSupportedHdrpUnityVersion("2022.3.62f2") &&
            HdrpStereoCapability.IsSupportedHdrpUnityVersion("6000.0.83f1") &&
            HdrpStereoCapability.IsSupportedHdrpUnityVersion("6000.3.13f1"),
            "Unity 2022.3 and Unity 6 versions are admitted for HDRP stereo routes");
        assert(!HdrpStereoCapability.IsSupportedHdrpUnityVersion("2017.4.40f1") &&
            !HdrpStereoCapability.IsSupportedHdrpUnityVersion("2018.4.1f1") &&
            !HdrpStereoCapability.IsSupportedHdrpUnityVersion("2019.4.39f1") &&
            !HdrpStereoCapability.IsSupportedHdrpUnityVersion("2021.3.45f2") &&
            !HdrpStereoCapability.IsSupportedHdrpUnityVersion("2022.2.21f1") &&
            !HdrpStereoCapability.IsSupportedHdrpUnityVersion("") &&
            !HdrpStereoCapability.IsSupportedHdrpUnityVersion(null),
            "Older Unity versions and empty strings are refused for HDRP stereo routes");

        // 15. BuiltInVrFrameProfilePolicy monotonic limits and camera image-effect classification.
        var offLimits = BuiltInVrFrameProfilePolicy.Resolve(BuiltInVrPerformanceMode.Off);
        var balLimits = BuiltInVrFrameProfilePolicy.Resolve(BuiltInVrPerformanceMode.Balanced);
        var perfLimits = BuiltInVrFrameProfilePolicy.Resolve(BuiltInVrPerformanceMode.Performance);
        var liteLimits = BuiltInVrFrameProfilePolicy.Resolve(BuiltInVrPerformanceMode.PerformanceLite);
        var ultraLimits = BuiltInVrFrameProfilePolicy.Resolve(BuiltInVrPerformanceMode.UltraFast);
        assert(!offLimits.Enabled && balLimits.Enabled && perfLimits.Enabled && liteLimits.Enabled && ultraLimits.Enabled,
            "Built-in VR performance modes resolve enabled state cleanly");
        assert(balLimits.MaxShadowDistance > perfLimits.MaxShadowDistance &&
            perfLimits.MaxShadowDistance > liteLimits.MaxShadowDistance &&
            liteLimits.MaxShadowDistance > ultraLimits.MaxShadowDistance &&
            ultraLimits.MaxShadowDistance == 0f,
            "Built-in VR shadow distance caps tighten monotonically across presets");
        assert(balLimits.MaxShadowCascades >= perfLimits.MaxShadowCascades &&
            perfLimits.MaxShadowCascades >= liteLimits.MaxShadowCascades &&
            liteLimits.MaxShadowCascades == 1 && ultraLimits.MaxShadowCascades == 0,
            "Built-in VR shadow cascade caps tighten monotonically across presets");
        assert(!balLimits.DisablePostProcessAntialiasing && perfLimits.DisablePostProcessAntialiasing &&
            liteLimits.DisablePostProcessAntialiasing && ultraLimits.DisableEntirePostProcessLayer &&
            !liteLimits.DisableEntirePostProcessLayer,
            "Built-in VR post-processing controls match preset aggressiveness");
        assert(BuiltInVrFrameProfilePolicy.ShouldDisableCameraEffect("SunShafts", BuiltInVrPerformanceMode.PerformanceLite) &&
            BuiltInVrFrameProfilePolicy.ShouldDisableCameraEffect("AmplifyOcclusionEffect", BuiltInVrPerformanceMode.PerformanceLite) &&
            BuiltInVrFrameProfilePolicy.ShouldDisableCameraEffect("SSAOPro", BuiltInVrPerformanceMode.PerformanceLite) &&
            BuiltInVrFrameProfilePolicy.ShouldDisableCameraEffect("DepthOfField", BuiltInVrPerformanceMode.Balanced) &&
            BuiltInVrFrameProfilePolicy.ShouldDisableCameraEffect("VignetteAndChromaticAberration", BuiltInVrPerformanceMode.Balanced) &&
            BuiltInVrFrameProfilePolicy.ShouldDisableCameraEffect("Bloom", BuiltInVrPerformanceMode.PerformanceLite) &&
            !BuiltInVrFrameProfilePolicy.ShouldDisableCameraEffect("Bloom", BuiltInVrPerformanceMode.Balanced),
            "Built-in VR camera effect classifier disables heavy/VR-breaking image effects per mode");
        assert(!BuiltInVrFrameProfilePolicy.ShouldDisableCameraEffect("PostProcessLayer", BuiltInVrPerformanceMode.UltraFast) &&
            !BuiltInVrFrameProfilePolicy.ShouldDisableCameraEffect("Camera", BuiltInVrPerformanceMode.PerformanceLite) &&
            !BuiltInVrFrameProfilePolicy.ShouldDisableCameraEffect("AudioListener", BuiltInVrPerformanceMode.PerformanceLite) &&
            !BuiltInVrFrameProfilePolicy.ShouldDisableCameraEffect("MenuScene", BuiltInVrPerformanceMode.PerformanceLite) &&
            !BuiltInVrFrameProfilePolicy.ShouldDisableCameraEffect("SunShafts", BuiltInVrPerformanceMode.Off),
            "Built-in VR camera effect classifier never disables PostProcessLayer, core components, or effects when Off");
    }

    static void CheckLayoutOwnership(Action<bool, string> assert)
    {
        var left = new object();
        var right = new object();
        var layout = new object();
        foreach (bool singlePass in new[] { true, false })
        {
            int transferred = 0, released = 0;
            bool failRight = false;
            var lease = new XrLayoutPasses(singlePass, (target, pass) =>
            {
                if (target != layout || pass != (transferred == 0 ? left : right))
                    throw new InvalidOperationException("XR pass order or owner changed");
                if (failRight && pass == right) throw new ApplicationException();
                ++transferred;
            }, pass => released = released * 10 + (pass == left ? 1 : 2));

            using (lease)
            {
                lease.Own(left);
                if (!singlePass) lease.Own(right);
            }
            assert(released == (singlePass ? 1 : 21), "Missing XR callback releases unregistered passes in reverse order");
            released = 0;
            using (lease)
            {
                lease.Own(left);
                if (!singlePass) lease.Own(right);
                lease.Register(layout);
                lease.Register(layout);
                assert(lease.Complete && transferred == (singlePass ? 1 : 2), "XRLayout owns each pass once");
            }
            assert(!lease.Complete && released == 0, "Recycling an XR pair leaves Unity-owned passes alone");
            if (singlePass) continue;
            transferred = 0;
            failRight = true;
            try
            {
                using (lease)
                {
                    lease.Own(left);
                    lease.Own(right);
                    lease.Register(layout);
                }
            }
            catch (ApplicationException) { }
            assert(transferred == 1 && released == 2, "Failed second AddPass releases only the unregistered eye");
        }
    }

    static void ApplyNearClipByRef(ref EyeNearClipScope scope)
    {
        scope.Apply();
    }
}
