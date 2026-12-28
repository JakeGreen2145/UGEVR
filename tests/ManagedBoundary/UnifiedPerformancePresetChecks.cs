using System;
using System.Collections.Generic;
using Ugevr;

static class UnifiedPerformancePresetChecks
{
    static string NoEnv(string key) => null;

    static Func<string, string> Env(params (string Key, string Value)[] pairs)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < pairs.Length; ++i)
            map[pairs[i].Key] = pairs[i].Value;
        return key => map.TryGetValue(key, out string value) ? value : null;
    }

    public static void Run(Action<bool, string> check)
    {
        CheckDefaultAndAllTiers(check);
        CheckSteamFrameArm64Isolation(check);
        CheckExplicitConfigOverridePrecedence(check);
        CheckProductionConfigStringOptOuts(check);
        CheckEnvironmentOverridePrecedence(check);
        CheckInvalidEnvironmentFailClosed(check);
        CheckStartupLogFormat(check);
        CheckZeroSteadyStateAllocations(check);
    }

    static void CheckDefaultAndAllTiers(Action<bool, string> check)
    {
        check(UnifiedPerformancePreset.DefaultProfile == VrPerformanceProfile.Auto,
            "Unified PerformancePreset defaults to Auto");

        // 1. Custom tier preserves exact configured baseline without injecting preset overrides.
        var customInput = UnifiedPerformancePresetInput.Default(
            configuredProfile: VrPerformanceProfile.Custom,
            pipeline: RenderPipelineKind.HighDefinition,
            isD3d11: true,
            isUnity6: true);
        var custom = UnifiedPerformancePreset.Resolve(customInput, NoEnv);
        check(custom.Profile == VrPerformanceProfile.Custom &&
              !custom.InvalidEnvironmentPreset &&
              custom.FoveatedRendering == FoveatedRenderingPreset.Off &&
              !custom.FoveatedAlphaAndPostFx &&
              !custom.EnableSrpCoordinator &&
              !custom.EnableSrpStereoReuse &&
              !custom.SrpSingleContextStereo &&
              !custom.DynamicResolution &&
              Math.Abs(custom.DynamicResolutionMinScale - 0.70f) < 1e-5f &&
              custom.VrQualityPreset == VrQualityPreset.Off &&
              custom.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off &&
              !custom.IsFrameArm64,
            "Custom tier leaves every feature at its explicit configured baseline");

        // Custom with manual feature selections preserves them exactly.
        customInput.ConfiguredFoveatedRendering = FoveatedRenderingPreset.Conservative;
        customInput.ConfiguredFoveatedAlphaAndPostFx = true;
        customInput.ConfiguredEnableSrpCoordinator = true;
        customInput.ConfiguredEnableSrpStereoReuse = true;
        customInput.ConfiguredSrpSingleContextStereo = false;
        customInput.ConfiguredDynamicResolution = true;
        customInput.ConfiguredDynamicResolutionMinScale = 0.80f;
        customInput.ConfiguredVrQualityPreset = VrQualityPreset.Quality;
        customInput.ConfiguredHdrpVrPerformanceMode = HdrpVrPerformanceMode.Forward;
        var customManual = UnifiedPerformancePreset.Resolve(customInput, NoEnv);
        check(customManual.Profile == VrPerformanceProfile.Custom &&
              customManual.FoveatedRendering == FoveatedRenderingPreset.Conservative &&
              customManual.FoveatedAlphaAndPostFx &&
              customManual.EnableSrpCoordinator &&
              customManual.EnableSrpStereoReuse &&
              !customManual.SrpSingleContextStereo &&
              customManual.DynamicResolution &&
              Math.Abs(customManual.DynamicResolutionMinScale - 0.80f) < 1e-5f &&
              customManual.VrQualityPreset == VrQualityPreset.Quality &&
              customManual.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Forward,
            "Custom tier preserves all manual per-key settings");

        // 2. Auto tier on Desktop D3D11 Built-in: Balanced opaque-only VRS, no SRP overhead, DynRes off, Quality off.
        var autoBuiltIn = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true),
            NoEnv);
        check(autoBuiltIn.Profile == VrPerformanceProfile.Auto &&
              autoBuiltIn.FoveatedRendering == FoveatedRenderingPreset.Balanced &&
              !autoBuiltIn.FoveatedAlphaAndPostFx &&
              !autoBuiltIn.EnableSrpCoordinator &&
              !autoBuiltIn.EnableSrpStereoReuse &&
              !autoBuiltIn.SrpSingleContextStereo &&
              !autoBuiltIn.DynamicResolution &&
              autoBuiltIn.VrQualityPreset == VrQualityPreset.Off &&
              autoBuiltIn.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off,
            "Auto on desktop D3D11 Built-in enables Balanced opaque-only VRS and skips SRP/DynRes/Quality mutation");

        // Auto tier on Desktop D3D12 (non-D3D11): VRS stays Off automatically.
        var autoD3d12 = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: false, isD3d12: true),
            NoEnv);
        check(autoD3d12.Profile == VrPerformanceProfile.Auto &&
              autoD3d12.FoveatedRendering == FoveatedRenderingPreset.Off &&
              !autoD3d12.FoveatedAlphaAndPostFx &&
              !autoD3d12.EnableSrpCoordinator &&
              !autoD3d12.DynamicResolution,
            "Auto on non-D3D11 (D3D12) leaves VRS Off by default");

        // Auto tier on Desktop D3D11 URP: Balanced VRS + SRP coordinator/reuse/singleContext, DynRes off.
        var autoUrp = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.Universal, isD3d11: true),
            NoEnv);
        check(autoUrp.Profile == VrPerformanceProfile.Auto &&
              autoUrp.FoveatedRendering == FoveatedRenderingPreset.Balanced &&
              !autoUrp.FoveatedAlphaAndPostFx &&
              autoUrp.EnableSrpCoordinator &&
              autoUrp.EnableSrpStereoReuse &&
              autoUrp.SrpSharedStereoCulling &&
              autoUrp.SrpStereoShadowReuse &&
              autoUrp.SrpSingleContextStereo &&
              !autoUrp.DynamicResolution &&
              autoUrp.VrQualityPreset == VrQualityPreset.Off &&
              autoUrp.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off,
            "Auto on desktop D3D11 URP enables Balanced VRS and SRP stereo reuse/single-context without DynRes");

        // 3. Quality tier on Desktop Unity 6 HDRP: Conservative opaque-only VRS, SRP reuse on, DynRes off, Quality off, HDRP Off.
        var qualityHdrp = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Quality, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: true),
            NoEnv);
        check(qualityHdrp.Profile == VrPerformanceProfile.Quality &&
              qualityHdrp.FoveatedRendering == FoveatedRenderingPreset.Conservative &&
              !qualityHdrp.FoveatedAlphaAndPostFx &&
              qualityHdrp.EnableSrpCoordinator &&
              qualityHdrp.EnableSrpStereoReuse &&
              qualityHdrp.SrpSingleContextStereo &&
              !qualityHdrp.DynamicResolution &&
              Math.Abs(qualityHdrp.DynamicResolutionMinScale - 0.70f) < 1e-5f &&
              qualityHdrp.VrQualityPreset == VrQualityPreset.Off &&
              qualityHdrp.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off,
            "Quality tier selects Conservative opaque-only VRS, SRP reuse, and keeps DynRes/VrQuality/HdrpMode off");

        // 4. Balanced tier on Desktop Unity 6 HDRP: Balanced opaque-only VRS, SRP reuse on, DynRes off (gentle 0.85 floor), VrQuality Balanced, HDRP Balanced.
        var balancedHdrp = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Balanced, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: true),
            NoEnv);
        check(balancedHdrp.Profile == VrPerformanceProfile.Balanced &&
              balancedHdrp.FoveatedRendering == FoveatedRenderingPreset.Balanced &&
              !balancedHdrp.FoveatedAlphaAndPostFx &&
              balancedHdrp.EnableSrpCoordinator &&
              balancedHdrp.EnableSrpStereoReuse &&
              balancedHdrp.SrpSingleContextStereo &&
              !balancedHdrp.DynamicResolution &&
              Math.Abs(balancedHdrp.DynamicResolutionMinScale - 0.85f) < 1e-5f &&
              balancedHdrp.VrQualityPreset == VrQualityPreset.Balanced &&
              balancedHdrp.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Balanced,
            "Balanced tier selects Balanced VRS, SRP reuse, gentle 0.85 DynRes floor (off), VrQuality=Balanced, HdrpMode=Balanced");

        // Balanced tier on non-Unity-6 HDRP (e.g. Unity 2019/2022) keeps HdrpVrPerformanceMode Off unless explicitly overridden.
        var balancedLegacyHdrp = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Balanced, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: false),
            NoEnv);
        check(balancedLegacyHdrp.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off &&
              balancedLegacyHdrp.VrQualityPreset == VrQualityPreset.Balanced &&
              balancedLegacyHdrp.EnableSrpStereoReuse,
            "Balanced tier keeps HdrpVrPerformanceMode Off on non-Unity-6 HDRP");

        // 5. Performance tier on Desktop Unity 6 HDRP: Performance VRS + extended alpha/post-FX, SRP reuse on, DynRes enabled 0.70-1.0, VrQuality Performance, HDRP Performance.
        var perfHdrp = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Performance, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: true),
            NoEnv);
        check(perfHdrp.Profile == VrPerformanceProfile.Performance &&
              perfHdrp.FoveatedRendering == FoveatedRenderingPreset.Performance &&
              perfHdrp.FoveatedAlphaAndPostFx &&
              perfHdrp.EnableSrpCoordinator &&
              perfHdrp.EnableSrpStereoReuse &&
              perfHdrp.SrpSingleContextStereo &&
              perfHdrp.DynamicResolution &&
              Math.Abs(perfHdrp.DynamicResolutionMinScale - 0.70f) < 1e-5f &&
              perfHdrp.VrQualityPreset == VrQualityPreset.Performance &&
              perfHdrp.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Performance,
            "Performance tier selects Performance VRS + extended passes, SRP reuse, DynRes 0.70, VrQuality=Performance, HdrpMode=Performance");

        // Built-in Performance tier enables Built-in VrQualityPreset=Performance and DynRes without activating SRP coordinator.
        var perfBuiltIn = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Performance, RenderPipelineKind.BuiltIn, isD3d11: true),
            NoEnv);
        check(perfBuiltIn.FoveatedRendering == FoveatedRenderingPreset.Performance &&
              perfBuiltIn.FoveatedAlphaAndPostFx &&
              !perfBuiltIn.EnableSrpCoordinator &&
              !perfBuiltIn.EnableSrpStereoReuse &&
              perfBuiltIn.DynamicResolution &&
              perfBuiltIn.VrQualityPreset == VrQualityPreset.Performance &&
              perfBuiltIn.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off,
            "Performance tier on Built-in activates VRS+extended, DynRes, VrQuality=Performance, and skips SRP coordinator");
    }

    static void CheckSteamFrameArm64Isolation(Action<bool, string> check)
    {
        var frameEnv = Env(
            (UnifiedPerformancePreset.FrameStandaloneEnvironmentKey, "1"),
            (UnifiedPerformancePreset.LinuxHostArchEnvironmentKey, "arm64"));
        check(UnifiedPerformancePreset.IsFrameArm64Session(frameEnv),
            "IsFrameArm64Session detects UGEVR_FRAME_STANDALONE=1 + UGEVR_LINUX_HOST_ARCH=arm64");

        var x64LinuxEnv = Env(
            (UnifiedPerformancePreset.FrameStandaloneEnvironmentKey, "1"),
            (UnifiedPerformancePreset.LinuxHostArchEnvironmentKey, "x64"));
        check(!UnifiedPerformancePreset.IsFrameArm64Session(x64LinuxEnv),
            "Desktop x64 Linux Proton session is not misclassified as ARM64 Steam Frame");

        // Steam Frame ARM64 Unity 6 HDRP with HdrpSinglePassStereo/HdrpSharedStereoCull active:
        // NEVER enable SRP coordinator/reuse/single-context (zero double-patching Harmony hooks),
        // and ALWAYS preserve PerformanceLite across Auto/Quality/Balanced/Performance.
        foreach (var tier in new[]
        {
            VrPerformanceProfile.Custom,
            VrPerformanceProfile.Auto,
            VrPerformanceProfile.Quality,
            VrPerformanceProfile.Balanced,
            VrPerformanceProfile.Performance
        })
        {
            var input = UnifiedPerformancePresetInput.Default(
                configuredProfile: tier,
                pipeline: RenderPipelineKind.HighDefinition,
                isD3d11: true,
                isUnity6: true,
                isFrameArm64: true,
                frameHdrpStereoRouteActive: true);

            // Even with explicit SRP env opt-in, an active Steam Frame HDRP stereo route must never double-patch.
            var resolved = UnifiedPerformancePreset.Resolve(input, Env(
                (UnifiedPerformancePreset.FrameStandaloneEnvironmentKey, "1"),
                (UnifiedPerformancePreset.LinuxHostArchEnvironmentKey, "arm64"),
                (SrpCoordinatorConfig.EnvEnableCoordinator, "1"),
                (SrpCoordinatorConfig.EnvStereoReuse, "1"),
                (SrpCoordinatorConfig.EnvSingleContextStereo, "1")));

            check(resolved.IsFrameArm64 &&
                  resolved.FrameHdrpStereoRouteActive &&
                  !resolved.EnableSrpCoordinator &&
                  !resolved.EnableSrpStereoReuse &&
                  !resolved.SrpSharedStereoCulling &&
                  !resolved.SrpStereoShadowReuse &&
                  !resolved.SrpSingleContextStereo,
                "Steam Frame HDRP stereo route blocks SRP Harmony coordinator/reuse/single-context under " + tier);

            check(resolved.HdrpVrPerformanceMode == HdrpVrPerformanceMode.PerformanceLite,
                "Steam Frame ARM64 Unity 6 HDRP preserves PerformanceLite default under " + tier);
        }

        // Steam Frame ARM64 Auto leaves VRS Off (Adreno/DXVK without NVAPI) and enables DynRes (0.70 floor) to hold 72 Hz.
        var frameAuto = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto,
                RenderPipelineKind.HighDefinition,
                isD3d11: true,
                isUnity6: true,
                isFrameArm64: true,
                frameHdrpStereoRouteActive: true),
            frameEnv);
        check(frameAuto.FoveatedRendering == FoveatedRenderingPreset.Off &&
              !frameAuto.FoveatedAlphaAndPostFx &&
              frameAuto.DynamicResolution &&
              Math.Abs(frameAuto.DynamicResolutionMinScale - 0.70f) < 1e-5f &&
              frameAuto.HdrpVrPerformanceMode == HdrpVrPerformanceMode.PerformanceLite,
            "Steam Frame ARM64 Auto preserves PerformanceLite, enables DynRes (0.70 floor), and keeps VRS off");

        var frameDynOptOutInput = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Auto,
            RenderPipelineKind.HighDefinition,
            isD3d11: true,
            isUnity6: true,
            isFrameArm64: true,
            frameHdrpStereoRouteActive: true);
        frameDynOptOutInput.DynamicResolutionOverride = false;
        check(!UnifiedPerformancePreset.Resolve(frameDynOptOutInput, frameEnv).DynamicResolution,
            "Explicit DynamicResolution=false opts out on Steam Frame ARM64 Auto");

        // Steam Frame ARM64 explicit user override of HdrpVrPerformanceMode (e.g. UltraFast or Off) wins!
        var frameOverrideUltra = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Auto,
            RenderPipelineKind.HighDefinition,
            isD3d11: true,
            isUnity6: true,
            isFrameArm64: true,
            frameHdrpStereoRouteActive: true);
        frameOverrideUltra.ConfiguredHdrpVrPerformanceMode = HdrpVrPerformanceMode.UltraFast;
        frameOverrideUltra.HdrpVrPerformanceModeOverride = UnifiedPerformancePreset.ExplicitOverride(
            HdrpVrPerformanceMode.UltraFast, HdrpVrPerformanceMode.PerformanceLite);
        check(UnifiedPerformancePreset.Resolve(frameOverrideUltra, frameEnv).HdrpVrPerformanceMode == HdrpVrPerformanceMode.UltraFast,
            "Explicit user HdrpVrPerformanceMode=UltraFast overrides Steam Frame PerformanceLite default");

        var frameOverrideOff = frameOverrideUltra;
        frameOverrideOff.ConfiguredHdrpVrPerformanceMode = HdrpVrPerformanceMode.Off;
        frameOverrideOff.HdrpVrPerformanceModeOverride = UnifiedPerformancePreset.ExplicitOverride(
            HdrpVrPerformanceMode.Off, HdrpVrPerformanceMode.PerformanceLite);
        check(UnifiedPerformancePreset.Resolve(frameOverrideOff, frameEnv).HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off,
            "Explicit user HdrpVrPerformanceMode=Off overrides Steam Frame PerformanceLite default");

        // Non-HDRP URP game on Steam Frame ARM64 (no Frame HDRP stereo route active) still benefits from SRP reuse.
        var frameUrp = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto,
                RenderPipelineKind.Universal,
                isD3d11: true,
                isUnity6: false,
                isFrameArm64: true,
                frameHdrpStereoRouteActive: false),
            frameEnv);
        check(frameUrp.IsFrameArm64 &&
              !frameUrp.FrameHdrpStereoRouteActive &&
              frameUrp.EnableSrpCoordinator &&
              frameUrp.EnableSrpStereoReuse &&
              frameUrp.SrpSingleContextStereo &&
              frameUrp.FoveatedRendering == FoveatedRenderingPreset.Off &&
              frameUrp.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off,
            "Non-HDRP URP on Steam Frame ARM64 allows SRP stereo reuse without HDRP mode");
    }

    static void CheckExplicitConfigOverridePrecedence(Action<bool, string> check)
    {
        check(!UnifiedPerformancePreset.ExplicitOverride(FoveatedRenderingPreset.Off, FoveatedRenderingPreset.Off).HasValue &&
              UnifiedPerformancePreset.ExplicitOverride(FoveatedRenderingPreset.Conservative, FoveatedRenderingPreset.Off) == FoveatedRenderingPreset.Conservative,
            "ExplicitOverride returns null for untouched default and value for user edit");
        check(!UnifiedPerformancePreset.ExplicitFloatOverride(0.70f, 0.70f).HasValue &&
              UnifiedPerformancePreset.ExplicitFloatOverride(0.82f, 0.70f) == 0.82f &&
              !UnifiedPerformancePreset.ExplicitFloatOverride(float.NaN, 0.70f).HasValue,
            "ExplicitFloatOverride handles tolerance and non-finite inputs cleanly");

        // Explicit user-modified per-feature config keys win over Performance preset.
        var input = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Performance,
            RenderPipelineKind.HighDefinition,
            isD3d11: true,
            isUnity6: true);
        input.FoveatedRenderingOverride = FoveatedRenderingPreset.Conservative;
        input.FoveatedAlphaAndPostFxOverride = true;
        input.SrpSingleContextStereoOverride = false;
        input.DynamicResolutionOverride = false;
        input.DynamicResolutionMinScaleOverride = 0.82f;
        input.VrQualityPresetOverride = VrQualityPreset.Quality;
        input.HdrpVrPerformanceModeOverride = HdrpVrPerformanceMode.ForwardFast;

        var resolved = UnifiedPerformancePreset.Resolve(input, NoEnv);
        check(resolved.Profile == VrPerformanceProfile.Performance &&
              resolved.FoveatedRendering == FoveatedRenderingPreset.Conservative &&
              resolved.FoveatedAlphaAndPostFx &&
              resolved.EnableSrpCoordinator &&
              resolved.EnableSrpStereoReuse &&
              !resolved.SrpSingleContextStereo &&
              !resolved.DynamicResolution &&
              Math.Abs(resolved.DynamicResolutionMinScale - 0.82f) < 1e-5f &&
              resolved.VrQualityPreset == VrQualityPreset.Quality &&
              resolved.HdrpVrPerformanceMode == HdrpVrPerformanceMode.ForwardFast,
            "Explicit user config overrides win over Performance preset tier across all features");

        // Explicit user opt-in to DynamicResolution under Balanced uses Balanced's gentle 0.85 floor unless min scale also overridden.
        var balancedDynOptIn = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Balanced, RenderPipelineKind.Universal, isD3d11: true);
        balancedDynOptIn.DynamicResolutionOverride = true;
        var resolvedBalancedOptIn = UnifiedPerformancePreset.Resolve(balancedDynOptIn, NoEnv);
        check(resolvedBalancedOptIn.DynamicResolution &&
              Math.Abs(resolvedBalancedOptIn.DynamicResolutionMinScale - 0.85f) < 1e-5f,
            "DynamicResolution opt-in under Balanced inherits gentle 0.85 floor");

        // Explicit user opt-out of SRP coordinator/reuse under Auto wins.
        var autoNoSrp = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Auto, RenderPipelineKind.Universal, isD3d11: true);
        autoNoSrp.EnableSrpStereoReuseOverride = false;
        var resolvedNoReuse = UnifiedPerformancePreset.Resolve(autoNoSrp, NoEnv);
        check(resolvedNoReuse.EnableSrpCoordinator &&
              !resolvedNoReuse.EnableSrpStereoReuse &&
              !resolvedNoReuse.SrpSingleContextStereo,
            "Explicit EnableSrpStereoReuse=false disables reuse while preserving coordinator");
    }

    static void CheckEnvironmentOverridePrecedence(Action<bool, string> check)
    {
        // 1. UGEVR_PERFORMANCE_PRESET overrides config profile (case-insensitive, trimmed).
        var baseInput = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Quality, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: true);
        var envPerf = UnifiedPerformancePreset.Resolve(baseInput, Env(
            (UnifiedPerformancePreset.EnvironmentKey, "  performance  ")));
        check(envPerf.Profile == VrPerformanceProfile.Performance &&
              !envPerf.InvalidEnvironmentPreset &&
              envPerf.FoveatedRendering == FoveatedRenderingPreset.Performance &&
              envPerf.DynamicResolution &&
              envPerf.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Performance,
            "UGEVR_PERFORMANCE_PRESET overrides configured profile");

        // UGEVR_PERFORMANCE_PRESET=Custom cleanly opts out of Auto defaults.
        var optOut = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.Universal, isD3d11: true),
            Env((UnifiedPerformancePreset.EnvironmentKey, "Custom")));
        check(optOut.Profile == VrPerformanceProfile.Custom &&
              optOut.FoveatedRendering == FoveatedRenderingPreset.Off &&
              !optOut.EnableSrpCoordinator &&
              !optOut.EnableSrpStereoReuse &&
              !optOut.DynamicResolution,
            "UGEVR_PERFORMANCE_PRESET=Custom cleanly opts out of Auto defaults");

        // 2. Per-feature env vars win over BOTH unified preset AND explicit user config overrides.
        var overridden = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Performance, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: true);
        overridden.FoveatedRenderingOverride = FoveatedRenderingPreset.Balanced;
        overridden.FoveatedAlphaAndPostFxOverride = true;
        overridden.EnableSrpCoordinatorOverride = true;
        overridden.EnableSrpStereoReuseOverride = true;
        overridden.SrpSingleContextStereoOverride = true;
        overridden.DynamicResolutionOverride = true;
        overridden.DynamicResolutionMinScaleOverride = 0.80f;
        overridden.VrQualityPresetOverride = VrQualityPreset.Performance;
        overridden.HdrpVrPerformanceModeOverride = HdrpVrPerformanceMode.Performance;

        var envDisableAll = UnifiedPerformancePreset.Resolve(overridden, Env(
            (D3D11NvapiVrsBridge.OptInEnvironmentKey, "0"),
            (FoveatedRenderingConfig.ExtendedPassesEnvironmentKey, "0"),
            (SrpCoordinatorConfig.EnvEnableCoordinator, "0"),
            (SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution, "0"),
            (UnifiedPerformancePreset.DynResMinScaleEnvironmentKey, "0.65"),
            (SrpStereoQualityPresetConfig.EnvEnableQualityPreset, "0"),
            (UnifiedPerformancePreset.HdrpModeEnvironmentKey, "Off")));

        check(envDisableAll.FoveatedRendering == FoveatedRenderingPreset.Off &&
              !envDisableAll.FoveatedAlphaAndPostFx &&
              !envDisableAll.EnableSrpCoordinator &&
              !envDisableAll.EnableSrpStereoReuse &&
              !envDisableAll.SrpSingleContextStereo &&
              !envDisableAll.DynamicResolution &&
              Math.Abs(envDisableAll.DynamicResolutionMinScale - 0.65f) < 1e-5f &&
              envDisableAll.VrQualityPreset == VrQualityPreset.Off &&
              envDisableAll.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off,
            "Explicit UGEVR_* environment variables win over both unified preset and explicit config overrides");

        // 3. Fine-grained env overrides: UGEVR_VRS_EXTENDED_PASSES=0 under Performance keeps VRS Performance but opaque-only.
        var vrsOpaqueOnly = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Performance, RenderPipelineKind.BuiltIn, isD3d11: true),
            Env((FoveatedRenderingConfig.ExtendedPassesEnvironmentKey, "0")));
        check(vrsOpaqueOnly.FoveatedRendering == FoveatedRenderingPreset.Performance &&
              !vrsOpaqueOnly.FoveatedAlphaAndPostFx,
            "UGEVR_VRS_EXTENDED_PASSES=0 disables extended passes under Performance preset");

        // 4. UGEVR_SRP_STEREO_REUSE=0 and UGEVR_SRP_SINGLE_CONTEXT_STEREO=0 work independently under Auto.
        var srpNoSingleContext = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.Universal, isD3d11: true),
            Env((SrpCoordinatorConfig.EnvSingleContextStereo, "0")));
        check(srpNoSingleContext.EnableSrpCoordinator &&
              srpNoSingleContext.EnableSrpStereoReuse &&
              !srpNoSingleContext.SrpSingleContextStereo,
            "UGEVR_SRP_SINGLE_CONTEXT_STEREO=0 disables single-context while keeping SRP reuse active");

        // 5. UGEVR_DYNRES_ENABLED alias works when UGEVR_SRP_DYNAMIC_RESOLUTION is unset, and canonical wins if both set.
        var dynResAliasOff = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Performance, RenderPipelineKind.BuiltIn, isD3d11: true),
            Env((UnifiedPerformancePreset.DynResEnabledEnvironmentKey, "0")));
        check(!dynResAliasOff.DynamicResolution,
            "UGEVR_DYNRES_ENABLED=0 disables DynamicResolution under Performance preset");

        var dynResCanonicalWins = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Quality, RenderPipelineKind.BuiltIn, isD3d11: true),
            Env(
                (SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution, "1"),
                (UnifiedPerformancePreset.DynResEnabledEnvironmentKey, "0")));
        check(dynResCanonicalWins.DynamicResolution,
            "Canonical UGEVR_SRP_DYNAMIC_RESOLUTION takes precedence over UGEVR_DYNRES_ENABLED");

        // 6. UGEVR_D3D12_VRS=1 enables VRS on D3D12 under Auto.
        var d3d12VrsEnv = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: false, isD3d12: true),
            Env((D3D12FoveatedVrsBridge.OptInEnvironmentKey, "1")));
        check(d3d12VrsEnv.FoveatedRendering == FoveatedRenderingPreset.Balanced,
            "UGEVR_D3D12_VRS=1 promotes Off to Balanced on D3D12");
    }

    static void CheckInvalidEnvironmentFailClosed(Action<bool, string> check)
    {
        foreach (string bad in new[] { "turbo", "99", "-1", "1", "true", "off", "Quality,Balanced" })
        {
            var res = UnifiedPerformancePreset.Resolve(
                UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Performance, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: true),
                Env((UnifiedPerformancePreset.EnvironmentKey, bad)));
            check(res.Profile == VrPerformanceProfile.Custom &&
                  res.InvalidEnvironmentPreset &&
                  res.FoveatedRendering == FoveatedRenderingPreset.Off &&
                  !res.EnableSrpCoordinator &&
                  !res.EnableSrpStereoReuse &&
                  !res.DynamicResolution &&
                  res.VrQualityPreset == VrQualityPreset.Off &&
                  res.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off,
                "Invalid UGEVR_PERFORMANCE_PRESET='" + bad + "' fails closed to Custom");
        }

        // Out-of-range configured enum fails closed to Custom.
        var badEnum = UnifiedPerformancePresetInput.Default(
            (VrPerformanceProfile)99, RenderPipelineKind.Universal, isD3d11: true);
        var badEnumRes = UnifiedPerformancePreset.Resolve(badEnum, NoEnv);
        check(badEnumRes.Profile == VrPerformanceProfile.Custom &&
              !badEnumRes.InvalidEnvironmentPreset &&
              badEnumRes.FoveatedRendering == FoveatedRenderingPreset.Off &&
              !badEnumRes.EnableSrpCoordinator,
            "Out-of-range configured VrPerformanceProfile enum fails closed to Custom");

        // Invalid sub-feature env values fail closed safely without throwing.
        var invalidSubs = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Performance, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: true),
            Env(
                (D3D11NvapiVrsBridge.OptInEnvironmentKey, "bogus"),
                (FoveatedRenderingConfig.ExtendedPassesEnvironmentKey, "bogus"),
                (UnifiedPerformancePreset.DynResEnabledEnvironmentKey, "bogus"),
                (UnifiedPerformancePreset.DynResMinScaleEnvironmentKey, "NaN"),
                (UnifiedPerformancePreset.HdrpModeEnvironmentKey, "UltraTurbo")));
        check(invalidSubs.FoveatedRendering == FoveatedRenderingPreset.Off &&
              !invalidSubs.FoveatedAlphaAndPostFx &&
              !invalidSubs.DynamicResolution &&
              Math.Abs(invalidSubs.DynamicResolutionMinScale - 0.70f) < 1e-5f &&
              invalidSubs.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off,
            "Invalid sub-feature env vars fail closed cleanly without throwing");

        // Out-of-range UGEVR_DYNRES_MIN_SCALE is ignored rather than poisoning min scale.
        foreach (string badScale in new[] { "0.1", "2.5", "-0.7", "abc", "Infinity" })
        {
            var s = UnifiedPerformancePreset.Resolve(
                UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Balanced, RenderPipelineKind.BuiltIn, isD3d11: true),
                Env((UnifiedPerformancePreset.DynResMinScaleEnvironmentKey, badScale)));
            check(Math.Abs(s.DynamicResolutionMinScale - 0.85f) < 1e-5f,
                "Invalid UGEVR_DYNRES_MIN_SCALE='" + badScale + "' is rejected cleanly");
        }
    }

    static void CheckProductionConfigStringOptOuts(Action<bool, string> check)
    {
        // Fresh Auto config strings inherit all tier defaults cleanly.
        var freshAuto = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePreset.BuildFromConfigStrings(
                VrPerformanceProfile.Auto, RenderPipelineKind.Universal,
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: false, frameHdrpStereoRouteActive: false,
                rawFoveatedRendering: "Auto", rawFoveatedAlphaAndPostFx: "Auto",
                rawEnableSrpCoordinator: "Auto", rawEnableSrpStereoReuse: "Auto",
                rawSrpSharedStereoCulling: "Auto", rawSrpStereoShadowReuse: "Auto",
                rawSrpSingleContextStereo: "Auto", configuredSrpNeutralizePostFx: true,
                rawDynamicResolution: "Auto", rawDynamicResolutionMinScale: "Auto",
                rawVrQualityPreset: "Auto", rawHdrpVrPerformanceMode: "Auto",
                defaultHdrpMode: HdrpVrPerformanceMode.Off),
            NoEnv);
        check(freshAuto.FoveatedRendering == FoveatedRenderingPreset.Balanced &&
              !freshAuto.FoveatedAlphaAndPostFx &&
              freshAuto.EnableSrpCoordinator && freshAuto.EnableSrpStereoReuse &&
              freshAuto.SrpSingleContextStereo && !freshAuto.DynamicResolution,
            "Fresh Auto config strings inherit Auto tier defaults");

        // P1 #9: Auto + explicit FoveatedRendering="Off" keeps VRS Off on desktop D3D11!
        var autoVrsOff = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePreset.BuildFromConfigStrings(
                VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn,
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: false, frameHdrpStereoRouteActive: false,
                rawFoveatedRendering: "Off", rawFoveatedAlphaAndPostFx: "Auto",
                rawEnableSrpCoordinator: "Auto", rawEnableSrpStereoReuse: "Auto",
                rawSrpSharedStereoCulling: "Auto", rawSrpStereoShadowReuse: "Auto",
                rawSrpSingleContextStereo: "Auto", configuredSrpNeutralizePostFx: true,
                rawDynamicResolution: "Auto", rawDynamicResolutionMinScale: "Auto",
                rawVrQualityPreset: "Auto", rawHdrpVrPerformanceMode: "Auto",
                defaultHdrpMode: HdrpVrPerformanceMode.Off),
            NoEnv);
        check(autoVrsOff.FoveatedRendering == FoveatedRenderingPreset.Off && !autoVrsOff.FoveatedAlphaAndPostFx,
            "Explicit FoveatedRendering=Off opts out under Auto preset");

        // P1 #9: Auto + explicit EnableSrpCoordinator="false" prevents installing SRP coordinator and reuse hooks!
        var autoSrpOff = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePreset.BuildFromConfigStrings(
                VrPerformanceProfile.Auto, RenderPipelineKind.HighDefinition,
                isD3d11: true, isD3d12: false, isUnity6: true, isFrameArm64: false, frameHdrpStereoRouteActive: false,
                rawFoveatedRendering: "Auto", rawFoveatedAlphaAndPostFx: "Auto",
                rawEnableSrpCoordinator: "false", rawEnableSrpStereoReuse: "Auto",
                rawSrpSharedStereoCulling: "Auto", rawSrpStereoShadowReuse: "Auto",
                rawSrpSingleContextStereo: "Auto", configuredSrpNeutralizePostFx: true,
                rawDynamicResolution: "Auto", rawDynamicResolutionMinScale: "Auto",
                rawVrQualityPreset: "Auto", rawHdrpVrPerformanceMode: "Auto",
                defaultHdrpMode: HdrpVrPerformanceMode.Off),
            NoEnv);
        check(!autoSrpOff.EnableSrpCoordinator && !autoSrpOff.EnableSrpStereoReuse &&
              !autoSrpOff.SrpSharedStereoCulling && !autoSrpOff.SrpStereoShadowReuse && !autoSrpOff.SrpSingleContextStereo,
            "Explicit EnableSrpCoordinator=false opts out under Auto preset");

        // P1 #9: Performance + explicit DynamicResolution="false" + FoveatedAlphaAndPostFx="false" both stay false!
        var perfOptOutsInput = UnifiedPerformancePreset.BuildFromConfigStrings(
            VrPerformanceProfile.Performance, RenderPipelineKind.HighDefinition,
            isD3d11: true, isD3d12: false, isUnity6: true, isFrameArm64: false, frameHdrpStereoRouteActive: false,
            rawFoveatedRendering: "Auto", rawFoveatedAlphaAndPostFx: "false",
            rawEnableSrpCoordinator: "Auto", rawEnableSrpStereoReuse: "Auto",
            rawSrpSharedStereoCulling: "Auto", rawSrpStereoShadowReuse: "Auto",
            rawSrpSingleContextStereo: "Auto", configuredSrpNeutralizePostFx: true,
            rawDynamicResolution: "false", rawDynamicResolutionMinScale: "Auto",
            rawVrQualityPreset: "Off", rawHdrpVrPerformanceMode: "Off",
            defaultHdrpMode: HdrpVrPerformanceMode.Off);
        var perfOptOuts = UnifiedPerformancePreset.Resolve(perfOptOutsInput, NoEnv);
        check(perfOptOuts.FoveatedRendering == FoveatedRenderingPreset.Performance &&
              !perfOptOuts.FoveatedAlphaAndPostFx &&
              !perfOptOuts.DynamicResolution &&
              perfOptOuts.VrQualityPreset == VrQualityPreset.Off &&
              perfOptOuts.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off,
            "Explicit false/Off overrides opt out of DynRes, FoveatedAlphaAndPostFx, VrQuality, and HdrpMode under Performance");

        // Final FoveatedRenderingConfig.ResolveExtendedPasses also respects explicit false under Performance VRS,
        // while UGEVR_VRS_EXTENDED_PASSES=1 still takes highest precedence.
        check(!FoveatedRenderingConfig.ResolveExtendedPasses(false, FoveatedRenderingPreset.Performance, false, NoEnv),
            "ResolveExtendedPasses respects explicit false opt-out under Performance VRS");
        check(FoveatedRenderingConfig.ResolveExtendedPasses(false, FoveatedRenderingPreset.Performance, false,
            Env((FoveatedRenderingConfig.ExtendedPassesEnvironmentKey, "1"))),
            "UGEVR_VRS_EXTENDED_PASSES=1 overrides explicit false config opt-out");

        // Existing Wave 2 .cfg migration (explicit Off/false values saved in prior releases stay off).
        var migratedWave2 = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePreset.BuildFromConfigStrings(
                VrPerformanceProfile.Auto, RenderPipelineKind.Universal,
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: false, frameHdrpStereoRouteActive: false,
                rawFoveatedRendering: "Off", rawFoveatedAlphaAndPostFx: "false",
                rawEnableSrpCoordinator: "false", rawEnableSrpStereoReuse: "false",
                rawSrpSharedStereoCulling: "false", rawSrpStereoShadowReuse: "false",
                rawSrpSingleContextStereo: "true", configuredSrpNeutralizePostFx: true,
                rawDynamicResolution: "false", rawDynamicResolutionMinScale: "0.7",
                rawVrQualityPreset: "Off", rawHdrpVrPerformanceMode: "Off",
                defaultHdrpMode: HdrpVrPerformanceMode.Off),
            NoEnv);
        check(migratedWave2.FoveatedRendering == FoveatedRenderingPreset.Off &&
              !migratedWave2.FoveatedAlphaAndPostFx &&
              !migratedWave2.EnableSrpCoordinator &&
              !migratedWave2.EnableSrpStereoReuse &&
              !migratedWave2.DynamicResolution,
            "Migrated pre-Wave-3 .cfg explicit Off/false entries are preserved without silent opt-in");

        // R6 merge regression checks: PerformancePreset=Custom and SrpUnifiedCoordinator/SrpStereoReuse alias opt-outs.
        string customCoordRaw = UnifiedPerformancePreset.MergeConfigAlias("Auto", "auto");
        string customReuseRaw = UnifiedPerformancePreset.MergeConfigAlias("Auto", "auto");
        var customUrpPreset = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePreset.BuildFromConfigStrings(
                VrPerformanceProfile.Custom, RenderPipelineKind.Universal,
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: false, frameHdrpStereoRouteActive: false,
                rawFoveatedRendering: "Auto", rawFoveatedAlphaAndPostFx: "Auto",
                rawEnableSrpCoordinator: customCoordRaw, rawEnableSrpStereoReuse: customReuseRaw,
                rawSrpSharedStereoCulling: "Auto", rawSrpStereoShadowReuse: "Auto",
                rawSrpSingleContextStereo: "Auto", configuredSrpNeutralizePostFx: true,
                rawDynamicResolution: "Auto", rawDynamicResolutionMinScale: "Auto",
                rawVrQualityPreset: "Auto", rawHdrpVrPerformanceMode: "Auto",
                defaultHdrpMode: HdrpVrPerformanceMode.Off),
            NoEnv);
        var customUrpSrp = UnifiedPerformancePreset.ResolveSrpCoordinatorConfig(
            customUrpPreset, suppressAutoSrp: false,
            effectiveCoordRaw: customCoordRaw, effectiveReuseRaw: customReuseRaw,
            effectiveCullRaw: "Auto", effectiveShadowRaw: "Auto", getEnv: NoEnv);
        check(!customUrpSrp.Enabled && !customUrpSrp.SharedStereoCulling && !customUrpSrp.StereoShadowReuse,
            "PerformancePreset=Custom with Auto SRP keys keeps SRP coordinator and reuse disabled on D3D11 URP");

        string aliasCoordOff = UnifiedPerformancePreset.MergeConfigAlias("Auto", "false");
        var autoAliasCoordOffPreset = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePreset.BuildFromConfigStrings(
                VrPerformanceProfile.Auto, RenderPipelineKind.HighDefinition,
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: false, frameHdrpStereoRouteActive: false,
                rawFoveatedRendering: "Auto", rawFoveatedAlphaAndPostFx: "Auto",
                rawEnableSrpCoordinator: aliasCoordOff, rawEnableSrpStereoReuse: "Auto",
                rawSrpSharedStereoCulling: "Auto", rawSrpStereoShadowReuse: "Auto",
                rawSrpSingleContextStereo: "Auto", configuredSrpNeutralizePostFx: true,
                rawDynamicResolution: "Auto", rawDynamicResolutionMinScale: "Auto",
                rawVrQualityPreset: "Auto", rawHdrpVrPerformanceMode: "Auto",
                defaultHdrpMode: HdrpVrPerformanceMode.Off),
            NoEnv);
        var autoAliasCoordOffSrp = UnifiedPerformancePreset.ResolveSrpCoordinatorConfig(
            autoAliasCoordOffPreset, suppressAutoSrp: false,
            effectiveCoordRaw: aliasCoordOff, effectiveReuseRaw: "Auto",
            effectiveCullRaw: "Auto", effectiveShadowRaw: "Auto", getEnv: NoEnv);
        check(!autoAliasCoordOffSrp.Enabled && !autoAliasCoordOffSrp.SharedStereoCulling && !autoAliasCoordOffSrp.StereoShadowReuse,
            "Auto preset respects explicit SrpUnifiedCoordinator=false alias opt-out");

        string aliasReuseOff = UnifiedPerformancePreset.MergeConfigAlias("Auto", "false");
        var autoAliasReuseOffPreset = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePreset.BuildFromConfigStrings(
                VrPerformanceProfile.Auto, RenderPipelineKind.HighDefinition,
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: false, frameHdrpStereoRouteActive: false,
                rawFoveatedRendering: "Auto", rawFoveatedAlphaAndPostFx: "Auto",
                rawEnableSrpCoordinator: "Auto", rawEnableSrpStereoReuse: aliasReuseOff,
                rawSrpSharedStereoCulling: "Auto", rawSrpStereoShadowReuse: "Auto",
                rawSrpSingleContextStereo: "Auto", configuredSrpNeutralizePostFx: true,
                rawDynamicResolution: "Auto", rawDynamicResolutionMinScale: "Auto",
                rawVrQualityPreset: "Auto", rawHdrpVrPerformanceMode: "Auto",
                defaultHdrpMode: HdrpVrPerformanceMode.Off),
            NoEnv);
        var autoAliasReuseOffSrp = UnifiedPerformancePreset.ResolveSrpCoordinatorConfig(
            autoAliasReuseOffPreset, suppressAutoSrp: false,
            effectiveCoordRaw: "Auto", effectiveReuseRaw: aliasReuseOff,
            effectiveCullRaw: "Auto", effectiveShadowRaw: "Auto", getEnv: NoEnv);
        check(autoAliasReuseOffSrp.Enabled && !autoAliasReuseOffSrp.SharedStereoCulling && !autoAliasReuseOffSrp.StereoShadowReuse,
            "Auto preset respects explicit SrpStereoReuse=false alias opt-out while keeping coordinator active");

        string primaryOffBeatsAliasOn = UnifiedPerformancePreset.MergeConfigAlias("false", "true");
        check(primaryOffBeatsAliasOn == "false",
            "Explicit primary EnableSrpCoordinator=false wins over SrpUnifiedCoordinator=true alias");

        var gamePresetSuppressed = UnifiedPerformancePreset.ResolveSrpCoordinatorConfig(
            UnifiedPerformancePreset.Resolve(
                UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.HighDefinition, isD3d11: true),
                NoEnv),
            suppressAutoSrp: true,
            effectiveCoordRaw: "Auto", effectiveReuseRaw: "Auto",
            effectiveCullRaw: "Auto", effectiveShadowRaw: "Auto", getEnv: NoEnv);
        check(!gamePresetSuppressed.Enabled && !gamePresetSuppressed.SharedStereoCulling && !gamePresetSuppressed.StereoShadowReuse,
            "GamePreset suppression keeps Auto SRP disabled when not explicitly opted in");
    }

    static void CheckStartupLogFormat(Action<bool, string> check)
    {
        var desktopPerf = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Performance, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: true),
            NoEnv);
        string desktopLog = desktopPerf.FormatStartupLog();
        check(desktopLog ==
              "PERFORMANCE_PRESET profile=Performance ffr=Performance ffrExtended=true srpReuse=true singleContext=true dynRes=true hdrpMode=Performance frameArm64=false",
            "Desktop Performance startup log matches structured schema: " + desktopLog);

        var frameAuto = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto,
                RenderPipelineKind.HighDefinition,
                isD3d11: true,
                isUnity6: true,
                isFrameArm64: true,
                frameHdrpStereoRouteActive: true),
            NoEnv);
        string frameLog = frameAuto.FormatStartupLog();
        check(frameLog ==
              "PERFORMANCE_PRESET profile=Auto ffr=Off ffrExtended=false srpReuse=false singleContext=false dynRes=true hdrpMode=PerformanceLite frameArm64=true",
            "Steam Frame ARM64 Auto startup log matches structured schema: " + frameLog);
    }

    static void CheckZeroSteadyStateAllocations(Action<bool, string> check)
    {
        var desktopAuto = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Auto, RenderPipelineKind.Universal, isD3d11: true);
        var desktopPerf = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Performance, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: true);
        var frameAuto = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Auto, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: true,
            isFrameArm64: true, frameHdrpStereoRouteActive: true);
        Func<string, string> env = Env(
            (UnifiedPerformancePreset.EnvironmentKey, "Balanced"),
            (UnifiedPerformancePreset.DynResMinScaleEnvironmentKey, "0.80"),
            (UnifiedPerformancePreset.HdrpModeEnvironmentKey, "Balanced"));

        // Warm up JIT before measuring steady-state allocations.
        var warm = UnifiedPerformancePreset.Resolve(desktopAuto, NoEnv);
        warm = UnifiedPerformancePreset.Resolve(desktopPerf, env);
        warm = UnifiedPerformancePreset.Resolve(frameAuto, NoEnv);
        check(warm.IsFrameArm64, "Warmup resolution succeeded");

        NoAllocations.OnCurrentThread(check, 1000, i =>
        {
            var r = (i % 3) switch
            {
                0 => UnifiedPerformancePreset.Resolve(desktopAuto, NoEnv),
                1 => UnifiedPerformancePreset.Resolve(desktopPerf, env),
                _ => UnifiedPerformancePreset.Resolve(frameAuto, NoEnv)
            };
            if (r.DynamicResolutionMinScale < 0.5f)
                throw new InvalidOperationException("Unexpected scale");
        });
    }
}
