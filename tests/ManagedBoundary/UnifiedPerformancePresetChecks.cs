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
        CheckLaunchSettings(check);
        CheckDefaultAndAllTiers(check);
        CheckSteamFrameArm64Isolation(check);
        CheckExplicitConfigOverridePrecedence(check);
        CheckProductionConfigStringOptOuts(check);
        CheckEnvironmentOverridePrecedence(check);
        CheckInvalidEnvironmentFailClosed(check);
        CheckStartupLogFormat(check);
        CheckZeroSteadyStateAllocations(check);
    }

    static void CheckLaunchSettings(Action<bool, string> check)
    {
        var input = UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Performance);
        const string scope = "UGEVR_VRS_PASS_SCOPE";
        const string min = "UGEVR_DYNAMIC_RESOLUTION_MIN_SCALE";
        input.FoveatedPassScope = "Auto";
        check(UnifiedPerformancePreset.Resolve(input, Env((scope, "auto"))).VrsPassScope == FoveatedVrsPassScope.FullExtended,
            "Auto pass scope inherits the preset");
        input.FoveatedAlphaAndPostFxOverride = false;
        check(UnifiedPerformancePreset.Resolve(input, NoEnv).VrsPassScope == FoveatedVrsPassScope.OpaqueOnly,
            "Auto pass scope respects the legacy config");
        foreach (var token in new[] { "safe", " SafeExtended ", "SaFe" })
        {
            input.FoveatedPassScope = token;
            check(UnifiedPerformancePreset.Resolve(input, Env((scope, " AUTO "))).VrsPassScope == FoveatedVrsPassScope.SafeExtended,
                "Explicit pass scope overrides legacy config for " + token);
        }
        foreach (var token in new[] { "opaque", "OpaqueOnly", "invalid" })
            check(UnifiedPerformancePreset.Resolve(input, Env((scope, token))).VrsPassScope == FoveatedVrsPassScope.OpaqueOnly,
                "Opaque or invalid launch scope overrides safe config");
        foreach (var token in new[] { "FULL", "FullExtended" })
            check(UnifiedPerformancePreset.Resolve(input, Env((scope, token))).VrsPassScope == FoveatedVrsPassScope.FullExtended,
                "Full launch scope overrides safe config");
        input.DynamicResolutionMinScaleOverride = .76f;
        foreach (var token in new[] { "auto", "NaN", "Infinity", ".49", "1.01", "0,8", "invalid" })
            check(UnifiedPerformancePreset.Resolve(input, Env((min, token))).DynamicResolutionMinScale == .76f,
                "Invalid or automatic minimum retains configured scale for " + token);
        foreach (float value in new[] { .5f, .93f, 1f })
            check(UnifiedPerformancePreset.Resolve(input, Env((min, value.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("UGEVR_DYNRES_MIN_SCALE", ".64"))).DynamicResolutionMinScale == value,
                "Canonical minimum overrides config and legacy launch value");
        var auto = UnifiedPerformancePreset.Resolve(input, Env(("UGEVR_PERFORMANCE_PRESET", "auto")));
        check(auto.Profile == VrPerformanceProfile.Auto && !auto.InvalidEnvironmentPreset, "Launch preset accepts auto");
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
              custom.VrsPassScope == FoveatedVrsPassScope.OpaqueOnly &&
              !custom.FoveatedAlphaAndPostFx &&
              !custom.Srp.Enabled &&
              !custom.Srp.ReuseEnabled &&
              !custom.Srp.SingleContextStereo &&
              !custom.BuiltInShadowReuse &&
              !custom.DynamicResolution &&
              Math.Abs(custom.DynamicResolutionMinScale - 0.70f) < 1e-5f &&
              custom.VrQualityPreset == VrQualityPreset.Off &&
              custom.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off &&
              !custom.IsFrameArm64,
            "Custom tier leaves every feature at its explicit configured baseline");

        // Custom on Built-in keeps BuiltInShadowReuse off unless explicitly configured.
        var customBuiltIn = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Custom, RenderPipelineKind.BuiltIn, isD3d11: true),
            NoEnv);
        check(!customBuiltIn.BuiltInShadowReuse && !customBuiltIn.DynamicResolution &&
              customBuiltIn.VrsPassScope == FoveatedVrsPassScope.OpaqueOnly,
            "Custom tier on Built-in keeps BuiltInShadowReuse, DynRes, and VRS extended passes off by default");

        // Custom with manual feature selections preserves them exactly.
        customInput.ConfiguredFoveatedRendering = FoveatedRenderingPreset.Conservative;
        customInput.ConfiguredFoveatedAlphaAndPostFx = true;
        customInput.ConfiguredEnableSrpCoordinator = true;
        customInput.ConfiguredEnableSrpStereoReuse = true;
        customInput.ConfiguredSrpSingleContextStereo = false;
        customInput.ConfiguredBuiltInShadowReuse = true;
        customInput.ConfiguredDynamicResolution = true;
        customInput.ConfiguredDynamicResolutionMinScale = 0.80f;
        customInput.ConfiguredVrQualityPreset = VrQualityPreset.Quality;
        customInput.ConfiguredHdrpVrPerformanceMode = HdrpVrPerformanceMode.Forward;
        var customManual = UnifiedPerformancePreset.Resolve(customInput, NoEnv);
        check(customManual.Profile == VrPerformanceProfile.Custom &&
              customManual.FoveatedRendering == FoveatedRenderingPreset.Conservative &&
              customManual.VrsPassScope == FoveatedVrsPassScope.FullExtended &&
              customManual.FoveatedAlphaAndPostFx &&
              customManual.Srp.Enabled &&
              customManual.Srp.ReuseEnabled &&
              !customManual.Srp.SingleContextStereo &&
              customManual.BuiltInShadowReuse &&
              customManual.DynamicResolution &&
              Math.Abs(customManual.DynamicResolutionMinScale - 0.80f) < 1e-5f &&
              customManual.VrQualityPreset == VrQualityPreset.Quality &&
              customManual.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Forward,
            "Custom tier preserves all manual per-key settings");

        // 2. Auto tier on Desktop D3D11 Built-in: Balanced SafeExtended VRS, BuiltInShadowReuse on, high-floor 0.85 CAS DynRes on, no SRP overhead, Quality off.
        var autoBuiltIn = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true),
            NoEnv);
        check(autoBuiltIn.Profile == VrPerformanceProfile.Auto &&
              autoBuiltIn.FoveatedRendering == FoveatedRenderingPreset.Balanced &&
              autoBuiltIn.VrsPassScope == FoveatedVrsPassScope.SafeExtended &&
              !autoBuiltIn.FoveatedAlphaAndPostFx &&
              !autoBuiltIn.Srp.Enabled &&
              !autoBuiltIn.Srp.ReuseEnabled &&
              !autoBuiltIn.Srp.SingleContextStereo &&
              autoBuiltIn.BuiltInShadowReuse &&
              autoBuiltIn.DynamicResolution &&
              Math.Abs(autoBuiltIn.DynamicResolutionMinScale - 0.85f) < 1e-5f &&
              autoBuiltIn.DynamicResolutionUpscaler == DynamicResolutionUpscaler.Cas &&
              autoBuiltIn.VrQualityPreset == VrQualityPreset.Off &&
              autoBuiltIn.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off,
            "Auto on desktop D3D11 Built-in enables Balanced SafeExtended VRS, BuiltInShadowReuse, and 0.85x CAS DynRes safety net");

        // Auto tier on Desktop D3D12: vendor-neutral Tier-2 VRS enables Balanced SafeExtended automatically,
        // alongside BuiltInShadowReuse and 0.85x CAS DynRes safety net.
        var autoD3d12 = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: false, isD3d12: true),
            NoEnv);
        check(autoD3d12.Profile == VrPerformanceProfile.Auto &&
              autoD3d12.FoveatedRendering == FoveatedRenderingPreset.Balanced &&
              autoD3d12.VrsPassScope == FoveatedVrsPassScope.SafeExtended &&
              !autoD3d12.FoveatedAlphaAndPostFx &&
              !autoD3d12.Srp.Enabled &&
              autoD3d12.BuiltInShadowReuse &&
              autoD3d12.DynamicResolution &&
              Math.Abs(autoD3d12.DynamicResolutionMinScale - 0.85f) < 1e-5f,
            "Auto on desktop D3D12 enables vendor-neutral Balanced SafeExtended VRS alongside BuiltInShadowReuse and 0.85x DynRes");

        // Auto tier on unknown/non-D3D11/non-D3D12 backend keeps VRS Off and OpaqueOnly.
        var autoUnknownApi = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: false, isD3d12: false),
            NoEnv);
        check(autoUnknownApi.FoveatedRendering == FoveatedRenderingPreset.Off &&
              autoUnknownApi.VrsPassScope == FoveatedVrsPassScope.OpaqueOnly &&
              !autoUnknownApi.FoveatedAlphaAndPostFx,
            "Auto on non-D3D11/non-D3D12 backend keeps VRS Off and OpaqueOnly");

        // Auto tier on Desktop D3D11 URP: Balanced SafeExtended VRS + SRP coordinator/reuse/singleContext, 0.85 CAS DynRes on, BuiltInShadowReuse off (SRP).
        var autoUrp = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.Universal, isD3d11: true),
            NoEnv);
        check(autoUrp.Profile == VrPerformanceProfile.Auto &&
              autoUrp.FoveatedRendering == FoveatedRenderingPreset.Balanced &&
              autoUrp.VrsPassScope == FoveatedVrsPassScope.SafeExtended &&
              !autoUrp.FoveatedAlphaAndPostFx &&
              autoUrp.Srp.Enabled &&
              autoUrp.Srp.ReuseEnabled &&
              autoUrp.Srp.SharedStereoCulling &&
              autoUrp.Srp.StereoShadowReuse &&
              autoUrp.Srp.SingleContextStereo &&
              !autoUrp.BuiltInShadowReuse &&
              autoUrp.DynamicResolution &&
              Math.Abs(autoUrp.DynamicResolutionMinScale - 0.85f) < 1e-5f &&
              autoUrp.DynamicResolutionUpscaler == DynamicResolutionUpscaler.Cas &&
              autoUrp.VrQualityPreset == VrQualityPreset.Off &&
              autoUrp.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off,
            "Auto on desktop D3D11 URP enables Balanced SafeExtended VRS, SRP reuse/single-context, and 0.85x CAS DynRes");

        // 3. Quality tier on Desktop Unity 6 HDRP & Built-in: Conservative OpaqueOnly VRS, SRP reuse on (SRP), BuiltInShadowReuse on (BuiltIn), DynRes off, Quality off, HDRP Off.
        var qualityHdrp = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Quality, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: true),
            NoEnv);
        check(qualityHdrp.Profile == VrPerformanceProfile.Quality &&
              qualityHdrp.FoveatedRendering == FoveatedRenderingPreset.Conservative &&
              qualityHdrp.VrsPassScope == FoveatedVrsPassScope.OpaqueOnly &&
              !qualityHdrp.FoveatedAlphaAndPostFx &&
              qualityHdrp.Srp.Enabled &&
              qualityHdrp.Srp.ReuseEnabled &&
              qualityHdrp.Srp.SingleContextStereo &&
              !qualityHdrp.BuiltInShadowReuse &&
              !qualityHdrp.DynamicResolution &&
              Math.Abs(qualityHdrp.DynamicResolutionMinScale - 0.70f) < 1e-5f &&
              qualityHdrp.VrQualityPreset == VrQualityPreset.Off &&
              qualityHdrp.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off,
            "Quality tier selects Conservative OpaqueOnly VRS, SRP reuse, and keeps DynRes/VrQuality/HdrpMode off");

        var qualityBuiltIn = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Quality, RenderPipelineKind.BuiltIn, isD3d11: true),
            NoEnv);
        check(qualityBuiltIn.FoveatedRendering == FoveatedRenderingPreset.Conservative &&
              qualityBuiltIn.VrsPassScope == FoveatedVrsPassScope.OpaqueOnly &&
              qualityBuiltIn.BuiltInShadowReuse &&
              !qualityBuiltIn.DynamicResolution,
            "Quality tier on Built-in enables zero-loss BuiltInShadowReuse while keeping VRS OpaqueOnly and DynRes off");

        // 4. Balanced tier on Desktop Unity 6 HDRP & Built-in: Balanced SafeExtended VRS, SRP reuse on, DynRes on (0.80 CAS), VrQuality Balanced, HDRP Balanced.
        var balancedHdrp = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Balanced, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: true),
            NoEnv);
        check(balancedHdrp.Profile == VrPerformanceProfile.Balanced &&
              balancedHdrp.FoveatedRendering == FoveatedRenderingPreset.Balanced &&
              balancedHdrp.VrsPassScope == FoveatedVrsPassScope.SafeExtended &&
              !balancedHdrp.FoveatedAlphaAndPostFx &&
              balancedHdrp.Srp.Enabled &&
              balancedHdrp.Srp.ReuseEnabled &&
              balancedHdrp.Srp.SingleContextStereo &&
              balancedHdrp.DynamicResolution &&
              Math.Abs(balancedHdrp.DynamicResolutionMinScale - 0.80f) < 1e-5f &&
              balancedHdrp.DynamicResolutionUpscaler == DynamicResolutionUpscaler.Cas &&
              balancedHdrp.VrQualityPreset == VrQualityPreset.Balanced &&
              balancedHdrp.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Balanced,
            "Balanced tier selects Balanced SafeExtended VRS, SRP reuse, 0.80 CAS DynRes, VrQuality=Balanced, HdrpMode=Balanced");

        var balancedBuiltIn = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Balanced, RenderPipelineKind.BuiltIn, isD3d11: true),
            NoEnv);
        check(balancedBuiltIn.BuiltInShadowReuse &&
              balancedBuiltIn.VrsPassScope == FoveatedVrsPassScope.SafeExtended &&
              balancedBuiltIn.DynamicResolution &&
              Math.Abs(balancedBuiltIn.DynamicResolutionMinScale - 0.80f) < 1e-5f,
            "Balanced tier on Built-in enables BuiltInShadowReuse, SafeExtended VRS, and 0.80 CAS DynRes");

        // Balanced tier on non-Unity-6 HDRP (e.g. Unity 2019/2022) keeps HdrpVrPerformanceMode Off unless explicitly overridden.
        var balancedLegacyHdrp = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Balanced, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: false),
            NoEnv);
        check(balancedLegacyHdrp.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off &&
              balancedLegacyHdrp.VrQualityPreset == VrQualityPreset.Balanced &&
              balancedLegacyHdrp.Srp.ReuseEnabled,
            "Balanced tier keeps HdrpVrPerformanceMode Off on non-Unity-6 HDRP");

        // 5. Performance tier on Desktop Unity 6 HDRP: Performance VRS + FullExtended, SRP reuse on, DynRes enabled 0.70-1.0 CAS, VrQuality Performance, HDRP Performance.
        var perfHdrp = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Performance, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: true),
            NoEnv);
        check(perfHdrp.Profile == VrPerformanceProfile.Performance &&
              perfHdrp.FoveatedRendering == FoveatedRenderingPreset.Performance &&
              perfHdrp.VrsPassScope == FoveatedVrsPassScope.FullExtended &&
              perfHdrp.FoveatedAlphaAndPostFx &&
              perfHdrp.Srp.Enabled &&
              perfHdrp.Srp.ReuseEnabled &&
              perfHdrp.Srp.SingleContextStereo &&
              perfHdrp.DynamicResolution &&
              Math.Abs(perfHdrp.DynamicResolutionMinScale - 0.70f) < 1e-5f &&
              perfHdrp.DynamicResolutionUpscaler == DynamicResolutionUpscaler.Cas &&
              perfHdrp.VrQualityPreset == VrQualityPreset.Performance &&
              perfHdrp.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Performance,
            "Performance tier selects Performance VRS + FullExtended, SRP reuse, DynRes 0.70 CAS, VrQuality=Performance, HdrpMode=Performance");

        // Built-in Performance tier enables BuiltInShadowReuse, Built-in VrQualityPreset=Performance, and DynRes without activating SRP coordinator.
        var perfBuiltIn = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Performance, RenderPipelineKind.BuiltIn, isD3d11: true),
            NoEnv);
        check(perfBuiltIn.FoveatedRendering == FoveatedRenderingPreset.Performance &&
              perfBuiltIn.VrsPassScope == FoveatedVrsPassScope.FullExtended &&
              perfBuiltIn.FoveatedAlphaAndPostFx &&
              !perfBuiltIn.Srp.Enabled &&
              !perfBuiltIn.Srp.ReuseEnabled &&
              perfBuiltIn.BuiltInShadowReuse &&
              perfBuiltIn.DynamicResolution &&
              perfBuiltIn.VrQualityPreset == VrQualityPreset.Performance &&
              perfBuiltIn.HdrpVrPerformanceMode == HdrpVrPerformanceMode.Off,
            "Performance tier on Built-in activates VRS+FullExtended, BuiltInShadowReuse, DynRes, VrQuality=Performance, and skips SRP coordinator");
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
                isFrameArm64: true);

            // Even with explicit SRP env opt-in, an active Steam Frame HDRP stereo route must never double-patch.
            var resolved = UnifiedPerformancePreset.Resolve(input, Env(
                (UnifiedPerformancePreset.FrameStandaloneEnvironmentKey, "1"),
                (UnifiedPerformancePreset.LinuxHostArchEnvironmentKey, "arm64"),
                (SrpCoordinatorConfig.EnvEnableCoordinator, "1"),
                (SrpCoordinatorConfig.EnvStereoReuse, "1"),
                (SrpCoordinatorConfig.EnvSingleContextStereo, "1")));

            var effective = resolved.EffectiveSrp(frameHdrpOwned: true);
            check(resolved.IsFrameArm64 && resolved.EffectiveSrp(frameHdrpOwned: false).Enabled &&
                  !effective.Enabled && !effective.ReuseEnabled && !effective.SingleContextStereo,
                "Steam Frame HDRP stereo route blocks SRP Harmony coordinator/reuse/single-context under " + tier);

            check(resolved.HdrpVrPerformanceMode == HdrpVrPerformanceMode.PerformanceLite,
                "Steam Frame ARM64 Unity 6 HDRP preserves PerformanceLite default under " + tier);
        }

        // Steam Frame ARM64 D3D11 Auto leaves VRS Off (Adreno/DXVK without NVAPI) and enables DynRes (0.70 floor) to hold 72 Hz.
        var frameAuto = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto,
                RenderPipelineKind.HighDefinition,
                isD3d11: true,
                isUnity6: true,
                isFrameArm64: true),
            frameEnv);
        check(frameAuto.FoveatedRendering == FoveatedRenderingPreset.Off &&
              frameAuto.VrsPassScope == FoveatedVrsPassScope.OpaqueOnly &&
              !frameAuto.FoveatedAlphaAndPostFx &&
              frameAuto.DynamicResolution &&
              Math.Abs(frameAuto.DynamicResolutionMinScale - 0.70f) < 1e-5f &&
              frameAuto.HdrpVrPerformanceMode == HdrpVrPerformanceMode.PerformanceLite,
            "Steam Frame ARM64 D3D11 Auto preserves PerformanceLite, enables DynRes (0.70 floor), and keeps VRS off");

        // Steam Frame ARM64 D3D12 Auto enables vendor-neutral Tier-2 Balanced SafeExtended VRS (Adreno via VKD3D-Proton),
        // while keeping 0.70 DynRes, PerformanceLite, and explicit opt-outs intact.
        var frameAutoD3d12 = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto,
                RenderPipelineKind.HighDefinition,
                isD3d11: false,
                isD3d12: true,
                isUnity6: true,
                isFrameArm64: true),
            frameEnv);
        check(frameAutoD3d12.IsFrameArm64 &&
              frameAutoD3d12.FoveatedRendering == FoveatedRenderingPreset.Balanced &&
              frameAutoD3d12.VrsPassScope == FoveatedVrsPassScope.SafeExtended &&
              !frameAutoD3d12.FoveatedAlphaAndPostFx &&
              frameAutoD3d12.DynamicResolution &&
              Math.Abs(frameAutoD3d12.DynamicResolutionMinScale - 0.70f) < 1e-5f &&
              frameAutoD3d12.HdrpVrPerformanceMode == HdrpVrPerformanceMode.PerformanceLite,
            "Steam Frame ARM64 D3D12 Auto enables vendor-neutral Balanced SafeExtended VRS while keeping 0.70 DynRes and PerformanceLite");

        var frameD3d12EnvOptOut = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto,
                RenderPipelineKind.HighDefinition,
                isD3d11: false,
                isD3d12: true,
                isUnity6: true,
                isFrameArm64: true),
            Env(
                (UnifiedPerformancePreset.FrameStandaloneEnvironmentKey, "1"),
                (UnifiedPerformancePreset.LinuxHostArchEnvironmentKey, "arm64"),
                (D3D12FoveatedVrsBridge.OptInEnvironmentKey, "0")));
        check(frameD3d12EnvOptOut.FoveatedRendering == FoveatedRenderingPreset.Off &&
              frameD3d12EnvOptOut.VrsPassScope == FoveatedVrsPassScope.OpaqueOnly,
            "UGEVR_D3D12_VRS=0 disables auto-enabled VRS on Steam Frame ARM64 D3D12");

        var frameD3d12OverrideOff = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Auto,
            RenderPipelineKind.HighDefinition,
            isD3d11: false,
            isD3d12: true,
            isUnity6: true,
            isFrameArm64: true);
        frameD3d12OverrideOff.FoveatedRenderingOverride = FoveatedRenderingPreset.Off;
        check(UnifiedPerformancePreset.Resolve(frameD3d12OverrideOff, frameEnv).FoveatedRendering == FoveatedRenderingPreset.Off,
            "Explicit FoveatedRenderingOverride=Off disables auto-enabled VRS on Steam Frame ARM64 D3D12");

        var frameDynOptOutInput = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Auto,
            RenderPipelineKind.HighDefinition,
            isD3d11: true,
            isUnity6: true,
            isFrameArm64: true);
        frameDynOptOutInput.DynamicResolutionOverride = false;
        check(!UnifiedPerformancePreset.Resolve(frameDynOptOutInput, frameEnv).DynamicResolution,
            "Explicit DynamicResolution=false opts out on Steam Frame ARM64 Auto");

        // Steam Frame ARM64 explicit user override of HdrpVrPerformanceMode (e.g. UltraFast or Off) wins!
        var frameOverrideUltra = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Auto,
            RenderPipelineKind.HighDefinition,
            isD3d11: true,
            isUnity6: true,
            isFrameArm64: true);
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
                isFrameArm64: true),
            frameEnv);
        check(frameUrp.IsFrameArm64 &&
              frameUrp.Srp.Enabled &&
              frameUrp.Srp.ReuseEnabled &&
              frameUrp.Srp.SingleContextStereo &&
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
              resolved.Srp.Enabled &&
              resolved.Srp.ReuseEnabled &&
              !resolved.Srp.SingleContextStereo &&
              !resolved.DynamicResolution &&
              Math.Abs(resolved.DynamicResolutionMinScale - 0.82f) < 1e-5f &&
              resolved.VrQualityPreset == VrQualityPreset.Quality &&
              resolved.HdrpVrPerformanceMode == HdrpVrPerformanceMode.ForwardFast,
            "Explicit user config overrides win over Performance preset tier across all features");

        // Explicit user opt-in to DynamicResolution under Balanced uses Balanced's 0.80 floor unless min scale also overridden.
        var balancedDynOptIn = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Balanced, RenderPipelineKind.Universal, isD3d11: true);
        balancedDynOptIn.DynamicResolutionOverride = true;
        var resolvedBalancedOptIn = UnifiedPerformancePreset.Resolve(balancedDynOptIn, NoEnv);
        check(resolvedBalancedOptIn.DynamicResolution &&
              Math.Abs(resolvedBalancedOptIn.DynamicResolutionMinScale - 0.80f) < 1e-5f,
            "DynamicResolution under Balanced uses 0.80 floor unless min scale is overridden");

        // Explicit BuiltInShadowReuse=false opt-out under Auto/Quality/Balanced/Performance wins.
        var autoNoBuiltInShadow = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true);
        autoNoBuiltInShadow.BuiltInShadowReuseOverride = false;
        check(!UnifiedPerformancePreset.Resolve(autoNoBuiltInShadow, NoEnv).BuiltInShadowReuse,
            "Explicit BuiltInShadowReuse=false opts out under Auto preset");

        // Explicit FoveatedAlphaAndPostFx=false under Auto opts out of SafeExtended to OpaqueOnly.
        var autoOpaqueVrs = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true);
        autoOpaqueVrs.FoveatedAlphaAndPostFxOverride = false;
        var resolvedAutoOpaque = UnifiedPerformancePreset.Resolve(autoOpaqueVrs, NoEnv);
        check(resolvedAutoOpaque.FoveatedRendering == FoveatedRenderingPreset.Balanced &&
              resolvedAutoOpaque.VrsPassScope == FoveatedVrsPassScope.OpaqueOnly &&
              !resolvedAutoOpaque.FoveatedAlphaAndPostFx,
            "Explicit FoveatedAlphaAndPostFx=false opts Auto VRS back to OpaqueOnly");

        // Explicit user opt-out of SRP coordinator/reuse under Auto wins.
        var autoNoSrp = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Auto, RenderPipelineKind.Universal, isD3d11: true);
        autoNoSrp.EnableSrpStereoReuseOverride = false;
        var resolvedNoReuse = UnifiedPerformancePreset.Resolve(autoNoSrp, NoEnv);
        check(resolvedNoReuse.Srp.Enabled &&
              !resolvedNoReuse.Srp.ReuseEnabled &&
              !resolvedNoReuse.Srp.SingleContextStereo,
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
              !optOut.Srp.Enabled &&
              !optOut.Srp.ReuseEnabled &&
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
              !envDisableAll.Srp.Enabled &&
              !envDisableAll.Srp.ReuseEnabled &&
              !envDisableAll.Srp.SingleContextStereo &&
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
              vrsOpaqueOnly.VrsPassScope == FoveatedVrsPassScope.OpaqueOnly &&
              !vrsOpaqueOnly.FoveatedAlphaAndPostFx,
            "UGEVR_VRS_EXTENDED_PASSES=0 disables extended passes to OpaqueOnly under Performance preset");

        // 3b. UGEVR_VRS_PASS_SCOPE overrides tier defaults cleanly (opaque, safe, full) and overrides UGEVR_VRS_EXTENDED_PASSES.
        var scopeSafeUnderPerf = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Performance, RenderPipelineKind.BuiltIn, isD3d11: true),
            Env((FoveatedRenderingConfig.PassScopeEnvironmentKey, "safe"),
                (FoveatedRenderingConfig.ExtendedPassesEnvironmentKey, "1")));
        check(scopeSafeUnderPerf.VrsPassScope == FoveatedVrsPassScope.SafeExtended && !scopeSafeUnderPerf.FoveatedAlphaAndPostFx,
            "UGEVR_VRS_PASS_SCOPE=safe overrides Performance FullExtended and UGEVR_VRS_EXTENDED_PASSES=1");

        var scopeFullUnderAuto = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true),
            Env((FoveatedRenderingConfig.PassScopeEnvironmentKey, "full")));
        check(scopeFullUnderAuto.VrsPassScope == FoveatedVrsPassScope.FullExtended && scopeFullUnderAuto.FoveatedAlphaAndPostFx,
            "UGEVR_VRS_PASS_SCOPE=full promotes Auto to FullExtended");

        // 3c. UGEVR_BUILTIN_SHADOW_REUSE=0/1/invalid overrides preset and config cleanly.
        var builtInShadowEnvOff = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true),
            Env((BuiltInShadowReuseConfig.EnvEnable, "0")));
        check(!builtInShadowEnvOff.BuiltInShadowReuse, "UGEVR_BUILTIN_SHADOW_REUSE=0 disables BuiltInShadowReuse under Auto");
        var builtInShadowEnvOnCustom = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Custom, RenderPipelineKind.BuiltIn, isD3d11: true),
            Env((BuiltInShadowReuseConfig.EnvEnable, "1")));
        check(builtInShadowEnvOnCustom.BuiltInShadowReuse, "UGEVR_BUILTIN_SHADOW_REUSE=1 enables BuiltInShadowReuse under Custom");
        var builtInShadowEnvInvalid = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true),
            Env((BuiltInShadowReuseConfig.EnvEnable, "bogus")));
        check(!builtInShadowEnvInvalid.BuiltInShadowReuse, "Invalid UGEVR_BUILTIN_SHADOW_REUSE fails closed to false");

        // 4. UGEVR_SRP_STEREO_REUSE=0 and UGEVR_SRP_SINGLE_CONTEXT_STEREO=0 work independently under Auto.
        var srpNoSingleContext = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.Universal, isD3d11: true),
            Env((SrpCoordinatorConfig.EnvSingleContextStereo, "0")));
        check(srpNoSingleContext.Srp.Enabled &&
              srpNoSingleContext.Srp.ReuseEnabled &&
              !srpNoSingleContext.Srp.SingleContextStereo,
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

        var dynResCanonicalInvalid = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true),
            Env((SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution, "bogus")));
        check(!dynResCanonicalInvalid.DynamicResolution,
            "Invalid UGEVR_SRP_DYNAMIC_RESOLUTION fails closed to false under Auto");

        var dynResCanonicalWhitespace = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true),
            Env(
                (SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution, "   "),
                (UnifiedPerformancePreset.DynResEnabledEnvironmentKey, "1")));
        check(!dynResCanonicalWhitespace.DynamicResolution,
            "Whitespace-only UGEVR_SRP_DYNAMIC_RESOLUTION fails closed to false under Auto and blocks alias fallback");

        var dynResAliasWhitespace = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true),
            Env((UnifiedPerformancePreset.DynResEnabledEnvironmentKey, "\t  ")));
        check(!dynResAliasWhitespace.DynamicResolution,
            "Whitespace-only UGEVR_DYNRES_ENABLED fails closed to false under Auto");

        // 6. UGEVR_D3D12_VRS overrides on D3D12: 0 opts out, invalid fails closed to Off, and 1 promotes explicit Off to Balanced.
        var d3d12VrsOptOut = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: false, isD3d12: true),
            Env((D3D12FoveatedVrsBridge.OptInEnvironmentKey, "0")));
        check(d3d12VrsOptOut.FoveatedRendering == FoveatedRenderingPreset.Off &&
              d3d12VrsOptOut.VrsPassScope == FoveatedVrsPassScope.OpaqueOnly,
            "UGEVR_D3D12_VRS=0 opts out of Auto Balanced VRS on D3D12 and resets scope to OpaqueOnly");

        var d3d12VrsInvalid = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: false, isD3d12: true),
            Env((D3D12FoveatedVrsBridge.OptInEnvironmentKey, "bogus")));
        check(d3d12VrsInvalid.FoveatedRendering == FoveatedRenderingPreset.Off &&
              d3d12VrsInvalid.VrsPassScope == FoveatedVrsPassScope.OpaqueOnly,
            "Invalid UGEVR_D3D12_VRS fails closed to Off and OpaqueOnly on D3D12");

        var d3d12OffConfigInput = UnifiedPerformancePresetInput.Default(
            VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: false, isD3d12: true);
        d3d12OffConfigInput.FoveatedRenderingOverride = FoveatedRenderingPreset.Off;
        var d3d12ConfigOptOut = UnifiedPerformancePreset.Resolve(d3d12OffConfigInput, NoEnv);
        check(d3d12ConfigOptOut.FoveatedRendering == FoveatedRenderingPreset.Off &&
              d3d12ConfigOptOut.VrsPassScope == FoveatedVrsPassScope.OpaqueOnly,
            "Explicit FoveatedRendering=Off config opts out of Auto D3D12 VRS");

        var d3d12VrsEnv = UnifiedPerformancePreset.Resolve(
            d3d12OffConfigInput,
            Env((D3D12FoveatedVrsBridge.OptInEnvironmentKey, "1")));
        check(d3d12VrsEnv.FoveatedRendering == FoveatedRenderingPreset.Balanced &&
              d3d12VrsEnv.VrsPassScope == FoveatedVrsPassScope.SafeExtended,
            "UGEVR_D3D12_VRS=1 promotes explicit Off to Balanced SafeExtended on D3D12");

        var d3d12CustomEnv = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Custom, RenderPipelineKind.Universal, isD3d11: false, isD3d12: true),
            Env((D3D12FoveatedVrsBridge.OptInEnvironmentKey, "1")));
        check(d3d12CustomEnv.FoveatedRendering == FoveatedRenderingPreset.Balanced &&
              d3d12CustomEnv.VrsPassScope == FoveatedVrsPassScope.OpaqueOnly,
            "UGEVR_D3D12_VRS=1 promotes Custom Off to Balanced OpaqueOnly on D3D12");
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
                  !res.Srp.Enabled &&
                  !res.Srp.ReuseEnabled &&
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
              !badEnumRes.Srp.Enabled,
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
            check(Math.Abs(s.DynamicResolutionMinScale - 0.80f) < 1e-5f,
                "Invalid UGEVR_DYNRES_MIN_SCALE='" + badScale + "' is rejected cleanly");
        }
    }

    static void CheckProductionConfigStringOptOuts(Action<bool, string> check)
    {
        // Fresh Auto config strings inherit all tier defaults cleanly.
        var freshAuto = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePreset.BuildFromConfigStrings(
                VrPerformanceProfile.Auto, RenderPipelineKind.Universal,
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: false,
                rawFoveatedRendering: "Auto", rawFoveatedAlphaAndPostFx: "Auto",
                rawEnableSrpCoordinator: "Auto", rawEnableSrpStereoReuse: "Auto",
                rawSrpSharedStereoCulling: "Auto", rawSrpStereoShadowReuse: "Auto",
                rawSrpSingleContextStereo: "Auto", configuredSrpNeutralizePostFx: true,
                rawDynamicResolution: "Auto", rawDynamicResolutionMinScale: "Auto",
                rawVrQualityPreset: "Auto", rawHdrpVrPerformanceMode: "Auto",
                defaultHdrpMode: HdrpVrPerformanceMode.Off),
            NoEnv);
        check(freshAuto.FoveatedRendering == FoveatedRenderingPreset.Balanced &&
              freshAuto.VrsPassScope == FoveatedVrsPassScope.SafeExtended &&
              !freshAuto.FoveatedAlphaAndPostFx &&
              freshAuto.Srp.Enabled && freshAuto.Srp.ReuseEnabled &&
              freshAuto.Srp.SingleContextStereo && freshAuto.DynamicResolution &&
              Math.Abs(freshAuto.DynamicResolutionMinScale - 0.85f) < 1e-5f,
            "Fresh Auto config strings inherit Auto tier defaults (SafeExtended VRS + 0.85x CAS DynRes + SRP reuse)");

        // Auto Built-in config string opt-out of BuiltInShadowReuse and DynamicResolution works cleanly.
        var autoBuiltInOptOut = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePreset.BuildFromConfigStrings(
                VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn,
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: false,
                rawFoveatedRendering: "Auto", rawFoveatedAlphaAndPostFx: "Auto",
                rawEnableSrpCoordinator: "Auto", rawEnableSrpStereoReuse: "Auto",
                rawSrpSharedStereoCulling: "Auto", rawSrpStereoShadowReuse: "Auto",
                rawSrpSingleContextStereo: "Auto", configuredSrpNeutralizePostFx: true,
                rawDynamicResolution: "false", rawDynamicResolutionMinScale: "Auto",
                rawVrQualityPreset: "Auto", rawHdrpVrPerformanceMode: "Auto",
                defaultHdrpMode: HdrpVrPerformanceMode.Off,
                rawBuiltInShadowReuse: "false"),
            NoEnv);
        check(!autoBuiltInOptOut.BuiltInShadowReuse && !autoBuiltInOptOut.DynamicResolution &&
              autoBuiltInOptOut.VrsPassScope == FoveatedVrsPassScope.SafeExtended,
            "Explicit false config strings opt out of BuiltInShadowReuse and DynamicResolution under Auto");

        // P1 #9: Auto + explicit FoveatedRendering="Off" keeps VRS Off on desktop D3D11!
        var autoVrsOff = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePreset.BuildFromConfigStrings(
                VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn,
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: false,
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
                isD3d11: true, isD3d12: false, isUnity6: true, isFrameArm64: false,
                rawFoveatedRendering: "Auto", rawFoveatedAlphaAndPostFx: "Auto",
                rawEnableSrpCoordinator: "false", rawEnableSrpStereoReuse: "Auto",
                rawSrpSharedStereoCulling: "Auto", rawSrpStereoShadowReuse: "Auto",
                rawSrpSingleContextStereo: "Auto", configuredSrpNeutralizePostFx: true,
                rawDynamicResolution: "Auto", rawDynamicResolutionMinScale: "Auto",
                rawVrQualityPreset: "Auto", rawHdrpVrPerformanceMode: "Auto",
                defaultHdrpMode: HdrpVrPerformanceMode.Off),
            NoEnv);
        check(!autoSrpOff.Srp.Enabled && !autoSrpOff.Srp.ReuseEnabled &&
              !autoSrpOff.Srp.SharedStereoCulling && !autoSrpOff.Srp.StereoShadowReuse && !autoSrpOff.Srp.SingleContextStereo,
            "Explicit EnableSrpCoordinator=false opts out under Auto preset");

        // P1 #9: Performance + explicit DynamicResolution="false" + FoveatedAlphaAndPostFx="false" both stay false!
        var perfOptOutsInput = UnifiedPerformancePreset.BuildFromConfigStrings(
            VrPerformanceProfile.Performance, RenderPipelineKind.HighDefinition,
            isD3d11: true, isD3d12: false, isUnity6: true, isFrameArm64: false,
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
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: false,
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
              !migratedWave2.Srp.Enabled &&
              !migratedWave2.Srp.ReuseEnabled &&
              !migratedWave2.DynamicResolution,
            "Migrated pre-Wave-3 .cfg explicit Off/false entries are preserved without silent opt-in");

        // R6 merge regression checks: PerformancePreset=Custom and SrpUnifiedCoordinator/SrpStereoReuse opt-outs.
        string customCoordRaw = "auto";
        string customReuseRaw = "auto";
        var customUrpPreset = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePreset.BuildFromConfigStrings(
                VrPerformanceProfile.Custom, RenderPipelineKind.Universal,
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: false,
                rawFoveatedRendering: "Auto", rawFoveatedAlphaAndPostFx: "Auto",
                rawEnableSrpCoordinator: customCoordRaw, rawEnableSrpStereoReuse: customReuseRaw,
                rawSrpSharedStereoCulling: "Auto", rawSrpStereoShadowReuse: "Auto",
                rawSrpSingleContextStereo: "Auto", configuredSrpNeutralizePostFx: true,
                rawDynamicResolution: "Auto", rawDynamicResolutionMinScale: "Auto",
                rawVrQualityPreset: "Auto", rawHdrpVrPerformanceMode: "Auto",
                defaultHdrpMode: HdrpVrPerformanceMode.Off),
            NoEnv);
        var customUrpSrp = customUrpPreset.Srp;
        check(!customUrpSrp.Enabled && !customUrpSrp.SharedStereoCulling && !customUrpSrp.StereoShadowReuse,
            "PerformancePreset=Custom with Auto SRP keys keeps SRP coordinator and reuse disabled on D3D11 URP");

        string coordOff = "false";
        var autoCoordOffPreset = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePreset.BuildFromConfigStrings(
                VrPerformanceProfile.Auto, RenderPipelineKind.HighDefinition,
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: false,
                rawFoveatedRendering: "Auto", rawFoveatedAlphaAndPostFx: "Auto",
                rawEnableSrpCoordinator: coordOff, rawEnableSrpStereoReuse: "Auto",
                rawSrpSharedStereoCulling: "Auto", rawSrpStereoShadowReuse: "Auto",
                rawSrpSingleContextStereo: "Auto", configuredSrpNeutralizePostFx: true,
                rawDynamicResolution: "Auto", rawDynamicResolutionMinScale: "Auto",
                rawVrQualityPreset: "Auto", rawHdrpVrPerformanceMode: "Auto",
                defaultHdrpMode: HdrpVrPerformanceMode.Off),
            NoEnv);
        var autoCoordOffSrp = autoCoordOffPreset.Srp;
        check(!autoCoordOffSrp.Enabled && !autoCoordOffSrp.SharedStereoCulling && !autoCoordOffSrp.StereoShadowReuse,
            "Auto preset respects explicit SrpUnifiedCoordinator=false opt-out");

        string reuseOff = "false";
        var autoReuseOffPreset = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePreset.BuildFromConfigStrings(
                VrPerformanceProfile.Auto, RenderPipelineKind.HighDefinition,
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: false,
                rawFoveatedRendering: "Auto", rawFoveatedAlphaAndPostFx: "Auto",
                rawEnableSrpCoordinator: "Auto", rawEnableSrpStereoReuse: reuseOff,
                rawSrpSharedStereoCulling: "Auto", rawSrpStereoShadowReuse: "Auto",
                rawSrpSingleContextStereo: "Auto", configuredSrpNeutralizePostFx: true,
                rawDynamicResolution: "Auto", rawDynamicResolutionMinScale: "Auto",
                rawVrQualityPreset: "Auto", rawHdrpVrPerformanceMode: "Auto",
                defaultHdrpMode: HdrpVrPerformanceMode.Off),
            NoEnv);
        var autoReuseOffSrp = autoReuseOffPreset.Srp;
        check(autoReuseOffSrp.Enabled && !autoReuseOffSrp.SharedStereoCulling && !autoReuseOffSrp.StereoShadowReuse,
            "Auto preset respects explicit SrpStereoReuse=false opt-out while keeping coordinator active");

        var gameInput = UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.HighDefinition, isD3d11: true);
        gameInput.SuppressAutoSrp = true;
        var gamePresetSuppressed = UnifiedPerformancePreset.Resolve(gameInput, NoEnv).Srp;
        check(!gamePresetSuppressed.Enabled && !gamePresetSuppressed.SharedStereoCulling && !gamePresetSuppressed.StereoShadowReuse,
            "GamePreset suppression keeps Auto SRP disabled when not explicitly opted in");

        // W6 R1 P1 #1 & #2 end-to-end controller-emitted environment dictionary checks.
        // Mirrors ProfileModel.PerformanceEnvironment keys emitted by UGEVR.Controller.
        var controllerBalancedDynResOffEnv = Env(
            ("UGEVR_PERFORMANCE_PRESET", "balanced"),
            ("UGEVR_DYNAMIC_RESOLUTION", "false"),
            ("UGEVR_DYNAMIC_RESOLUTION_UPSCALER", "bilinear"),
            ("UGEVR_DYNAMIC_RESOLUTION_MIN_SCALE", "0.75"),
            ("UGEVR_DYNAMIC_RESOLUTION_SHARPNESS", "0.4"),
            ("UGEVR_VR_QUALITY_PRESET", "quality"),
            ("UGEVR_OPENXR_SPACE_WARP", "false"),
            ("UGEVR_BUILTIN_SHADOW_REUSE", "false"),
            ("UGEVR_HIDDEN_AREA_MESH", "false"),
            ("UGEVR_FOVEATED_MODE", "conservative"),
            ("UGEVR_VRS_PASS_SCOPE", "full"),
            ("UGEVR_FOVEATED_EYE_TRACKED", "false"));
        var balancedOptOut = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true),
            controllerBalancedDynResOffEnv);
        check(balancedOptOut.Profile == VrPerformanceProfile.Balanced &&
              !balancedOptOut.DynamicResolution &&
              balancedOptOut.DynamicResolutionUpscaler == DynamicResolutionUpscaler.Bilinear &&
              Math.Abs(balancedOptOut.DynamicResolutionMinScale - 0.75f) < 0.001f &&
              balancedOptOut.VrQualityPreset == VrQualityPreset.Quality &&
              !balancedOptOut.BuiltInShadowReuse &&
              balancedOptOut.FoveatedRendering == FoveatedRenderingPreset.Conservative &&
              balancedOptOut.VrsPassScope == FoveatedVrsPassScope.FullExtended,
            "Controller-emitted canonical env dictionary overrides Balanced preset across all performance keys");

        // Canonical UGEVR_DYNAMIC_RESOLUTION takes precedence over legacy aliases and fails closed when invalid.
        var canonicalOverLegacy = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Balanced, RenderPipelineKind.BuiltIn, isD3d11: true),
            Env(
                (UnifiedPerformancePreset.CanonicalDynResEnabledEnvironmentKey, "false"),
                (SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution, "1"),
                (UnifiedPerformancePreset.DynResEnabledEnvironmentKey, "1")));
        check(!canonicalOverLegacy.DynamicResolution,
            "UGEVR_DYNAMIC_RESOLUTION=false overrides legacy UGEVR_SRP_DYNAMIC_RESOLUTION=1 and UGEVR_DYNRES_ENABLED=1");

        var malformedCanonicalBlocksLegacy = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Balanced, RenderPipelineKind.BuiltIn, isD3d11: true),
            Env(
                (UnifiedPerformancePreset.CanonicalDynResEnabledEnvironmentKey, "   "),
                (SrpStereoDynamicResolutionConfig.EnvEnableDynamicResolution, "1")));
        check(!malformedCanonicalBlocksLegacy.DynamicResolution,
            "Malformed/whitespace UGEVR_DYNAMIC_RESOLUTION fails closed and blocks legacy alias fallback");

        // End-to-end ResolvedSession + VrPerformanceConfig.WithDynamic + DynamicEyeTargets honors canonical keys.
        var xrRoute = new SessionRoute(new[] { "game", "-ugevrOpenXR", @"C:\xr\openxr_loader.dll" });
        var controllerSession = new ResolvedSession(xrRoute,
            (kind, arm) => UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true, isFrameArm64: arm),
            eyeTracked: RuntimeAutoDetect.Enabled(controllerBalancedDynResOffEnv("UGEVR_FOVEATED_EYE_TRACKED"), true),
            gazeThreshold: FoveatedRenderingConfig.DefaultDirtyThreshold,
            read: controllerBalancedDynResOffEnv);
        controllerSession.BindHiddenArea(true);
        var firstPerf = controllerSession.Performance("Auto");
        var secondPerf = controllerSession.Performance("Auto");
        check(!firstPerf.Dynamic.Enabled && !secondPerf.Dynamic.Enabled &&
              Math.Abs(controllerSession.ResolveSharpness(0.6f) - 0.4f) < 0.001f &&
              !controllerSession.HiddenArea &&
              !controllerSession.EyeTracked &&
              controllerSession.ResolveSpaceWarp("Auto", true, true) == OpenXrSpaceWarpMode.Off &&
              controllerSession.DynamicResolutionUpscaler == DynamicResolutionUpscaler.Bilinear,
            "End-to-end ResolvedSession honors all controller-emitted env keys including repeated Performance() calls");

        // Balanced + UGEVR_DYNAMIC_RESOLUTION_UPSCALER=bilinear forces Bilinear even when native CAS is available.
        var balancedBilinearEnv = Env(
            ("UGEVR_PERFORMANCE_PRESET", "balanced"),
            ("UGEVR_DYNAMIC_RESOLUTION_UPSCALER", "bilinear"));
        var balancedBilinear = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true),
            balancedBilinearEnv);
        var resolvedMode = DynamicResolutionUpscalerConfig.ResolveMode(balancedBilinear.DynamicResolutionUpscaler, balancedBilinearEnv);
        var effectiveMode = DynamicResolutionUpscalerConfig.SelectEffective(resolvedMode, true, true, false);
        check(balancedBilinear.DynamicResolution &&
              balancedBilinear.DynamicResolutionUpscaler == DynamicResolutionUpscaler.Bilinear &&
              resolvedMode == DynamicResolutionUpscaler.Bilinear &&
              effectiveMode == DynamicResolutionUpscaler.Bilinear,
            "Balanced + UGEVR_DYNAMIC_RESOLUTION_UPSCALER=bilinear resolves Bilinear even when native CAS is available");
    }

    static void CheckStartupLogFormat(Action<bool, string> check)
    {
        var desktopPerf = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Performance, RenderPipelineKind.HighDefinition, isD3d11: true, isUnity6: true),
            NoEnv);
        string desktopLog = desktopPerf.FormatStartupLog();
        check(desktopLog ==
              "PERFORMANCE_PRESET profile=Performance ffr=Performance ffrScope=FullExtended ffrExtended=true srpReuse=true singleContext=true builtInShadowReuse=false dynRes=true dynResMin=0.7 hdrpMode=Performance frameArm64=false",
            "Desktop Performance startup log matches structured schema: " + desktopLog);

        var desktopAutoBuiltIn = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true),
            NoEnv);
        string autoBuiltInLog = desktopAutoBuiltIn.FormatStartupLog();
        check(autoBuiltInLog ==
              "PERFORMANCE_PRESET profile=Auto ffr=Balanced ffrScope=SafeExtended ffrExtended=false srpReuse=false singleContext=false builtInShadowReuse=true dynRes=true dynResMin=0.85 hdrpMode=Off frameArm64=false",
            "Desktop Auto Built-in startup log matches structured schema: " + autoBuiltInLog);

        var frameAuto = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto,
                RenderPipelineKind.HighDefinition,
                isD3d11: true,
                isUnity6: true,
                isFrameArm64: true),
            NoEnv);
        string frameLog = frameAuto.FormatStartupLog(frameHdrpOwned: true);
        check(frameLog ==
              "PERFORMANCE_PRESET profile=Auto ffr=Off ffrScope=OpaqueOnly ffrExtended=false srpReuse=false singleContext=false builtInShadowReuse=false dynRes=true dynResMin=0.7 hdrpMode=PerformanceLite frameArm64=true",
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
            isFrameArm64: true);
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
