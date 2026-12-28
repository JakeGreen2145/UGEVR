using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Ugevr;

static class FrameOpenXrEtfrChecks
{
    static Func<string, string> Env(params (string Key, string Value)[] pairs)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < pairs.Length; ++i)
            map[pairs[i].Key] = pairs[i].Value;
        return key => map.TryGetValue(key, out string value) ? value : null;
    }

    public static void Run(Action<bool, string> check)
    {
        CheckAutoPresetMatrix(check);
        CheckResolvedSessionFrameOpenXrD3d12(check);
        CheckD3d12ReportVrsDiagnostics(check);
        CheckEyeGazeFoveationZeroAlloc(check);
        CheckFrameOpenXrReviewRegressions(check);
    }

    static void CheckAutoPresetMatrix(Action<bool, string> check)
    {
        var frameEnv = Env(
            (UnifiedPerformancePreset.FrameStandaloneEnvironmentKey, "1"),
            (UnifiedPerformancePreset.LinuxHostArchEnvironmentKey, "arm64"));
        var desktopEnv = Env();

        // 1. Frame ARM64 + D3D12 under Auto -> Balanced (opaque-only).
        var frameD3d12 = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn,
                isD3d11: false, isD3d12: true, isUnity6: false, isFrameArm64: true),
            frameEnv);
        check(frameD3d12.FoveatedRendering == FoveatedRenderingPreset.Balanced && !frameD3d12.FoveatedAlphaAndPostFx,
            "Auto on ARM64 Steam Frame D3D12 resolves Balanced opaque-only VRS");

        // 2. Frame ARM64 + D3D11 under Auto -> Off (DXVK lacks NVAPI VRS).
        var frameD3d11 = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn,
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: true),
            frameEnv);
        check(frameD3d11.FoveatedRendering == FoveatedRenderingPreset.Off,
            "Auto on ARM64 Steam Frame D3D11 keeps VRS Off");

        // 3. Desktop + D3D12 under Auto -> Balanced (SafeExtended, vendor-neutral Tier-2 VRS).
        var desktopD3d12 = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn,
                isD3d11: false, isD3d12: true, isUnity6: false, isFrameArm64: false),
            desktopEnv);
        check(desktopD3d12.FoveatedRendering == FoveatedRenderingPreset.Balanced &&
              desktopD3d12.VrsPassScope == FoveatedVrsPassScope.SafeExtended &&
              !desktopD3d12.FoveatedAlphaAndPostFx,
            "Auto on desktop D3D12 resolves Balanced SafeExtended VRS");

        // 4. Desktop + D3D11 under Auto -> Balanced (existing desktop behavior unchanged).
        var desktopD3d11 = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn,
                isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: false),
            desktopEnv);
        check(desktopD3d11.FoveatedRendering == FoveatedRenderingPreset.Balanced && !desktopD3d11.FoveatedAlphaAndPostFx,
            "Auto on desktop D3D11 keeps Balanced opaque-only VRS");

        // 5. Explicit opt-outs via UGEVR_D3D12_VRS=0, FoveatedRenderingOverride=Off, and config string "Off".
        var envOptOut = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, RenderPipelineKind.HighDefinition,
                isD3d11: false, isD3d12: true, isUnity6: true, isFrameArm64: true),
            Env(
                (UnifiedPerformancePreset.FrameStandaloneEnvironmentKey, "1"),
                (UnifiedPerformancePreset.LinuxHostArchEnvironmentKey, "arm64"),
                (D3D12FoveatedVrsBridge.OptInEnvironmentKey, "0")));
        check(envOptOut.FoveatedRendering == FoveatedRenderingPreset.Off,
            "UGEVR_D3D12_VRS=0 opts out of Auto D3D12 VRS on ARM64 Steam Frame");

        var cfgOptOut = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePreset.BuildFromConfigStrings(
                VrPerformanceProfile.Auto, RenderPipelineKind.HighDefinition,
                isD3d11: false, isD3d12: true, isUnity6: true, isFrameArm64: true,
                rawFoveatedRendering: "Off", rawFoveatedAlphaAndPostFx: "Auto",
                rawEnableSrpCoordinator: "Auto", rawEnableSrpStereoReuse: "Auto",
                rawSrpSharedStereoCulling: "Auto", rawSrpStereoShadowReuse: "Auto",
                rawSrpSingleContextStereo: "Auto", configuredSrpNeutralizePostFx: true,
                rawDynamicResolution: "Auto", rawDynamicResolutionMinScale: "Auto",
                rawVrQualityPreset: "Auto", rawHdrpVrPerformanceMode: "Auto",
                defaultHdrpMode: HdrpVrPerformanceMode.PerformanceLite),
            frameEnv);
        check(cfgOptOut.FoveatedRendering == FoveatedRenderingPreset.Off,
            "Explicit FoveatedRendering=Off (or UGEVR_FOVEATED_MODE=Off) opts out on ARM64 Steam Frame D3D12");
    }

    static void CheckResolvedSessionFrameOpenXrD3d12(Action<bool, string> check)
    {
        var openXrRoute = new SessionRoute(new[] { "game", "-ugevrOpenXR", @"C:\xr\openxr_loader.dll" });
        var openVrRoute = new SessionRoute(new[] { "game" });

        var frameOpenXrEnv = Env(
            (UnifiedPerformancePreset.FrameStandaloneEnvironmentKey, "1"),
            (UnifiedPerformancePreset.LinuxHostArchEnvironmentKey, "arm64"),
            ("UGEVR_FRAME_RUNTIME", "openxr"));

        // OpenXR + ARM64 Frame + D3D12 with EyeTracked=auto (true) -> Preset=Balanced, EyeTracked=true.
        var session = new ResolvedSession(openXrRoute,
            (kind, arm) => UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, kind, isD3d11: false, isD3d12: true, isUnity6: true, isFrameArm64: arm),
            eyeTracked: RuntimeAutoDetect.Enabled(frameOpenXrEnv("UGEVR_FOVEATED_EYE_TRACKED") ?? "auto", true),
            gazeThreshold: FoveatedRenderingConfig.DefaultDirtyThreshold,
            read: frameOpenXrEnv);
        check(session.FrameArm64 &&
              session.Preset == FoveatedRenderingPreset.Balanced &&
              session.EyeTracked &&
              !session.ExtendedPasses,
            "ResolvedSession on OpenXR + ARM64 Frame + D3D12 auto-enables Balanced VRS and EyeTracked ETFR");

        // Honors UGEVR_FOVEATED_EYE_TRACKED=0 while preserving Balanced FFR.
        var noEyeTrackEnv = Env(
            (UnifiedPerformancePreset.FrameStandaloneEnvironmentKey, "1"),
            (UnifiedPerformancePreset.LinuxHostArchEnvironmentKey, "arm64"),
            ("UGEVR_FRAME_RUNTIME", "openxr"),
            ("UGEVR_FOVEATED_EYE_TRACKED", "0"));
        var ffrOnly = new ResolvedSession(openXrRoute,
            (kind, arm) => UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, kind, isD3d11: false, isD3d12: true, isUnity6: true, isFrameArm64: arm),
            eyeTracked: RuntimeAutoDetect.Enabled(noEyeTrackEnv("UGEVR_FOVEATED_EYE_TRACKED") ?? "auto", true),
            gazeThreshold: FoveatedRenderingConfig.DefaultDirtyThreshold,
            read: noEyeTrackEnv);
        check(ffrOnly.FrameArm64 &&
              ffrOnly.Preset == FoveatedRenderingPreset.Balanced &&
              !ffrOnly.EyeTracked,
            "UGEVR_FOVEATED_EYE_TRACKED=0 disables ETFR while preserving Balanced D3D12 FFR");

        // Honors UGEVR_D3D12_VRS=0 -> Preset=Off and EyeTracked=false.
        var noVrsEnv = Env(
            (UnifiedPerformancePreset.FrameStandaloneEnvironmentKey, "1"),
            (UnifiedPerformancePreset.LinuxHostArchEnvironmentKey, "arm64"),
            ("UGEVR_FRAME_RUNTIME", "openxr"),
            (D3D12FoveatedVrsBridge.OptInEnvironmentKey, "0"));
        var vrsDisabled = new ResolvedSession(openXrRoute,
            (kind, arm) => UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, kind, isD3d11: false, isD3d12: true, isUnity6: false, isFrameArm64: arm),
            eyeTracked: true,
            gazeThreshold: FoveatedRenderingConfig.DefaultDirtyThreshold,
            read: noVrsEnv);
        check(vrsDisabled.Preset == FoveatedRenderingPreset.Off && !vrsDisabled.EyeTracked,
            "UGEVR_D3D12_VRS=0 disables both VRS preset and EyeTracked on OpenXR ARM64 Frame D3D12");

        // OpenVR + ARM64 Frame + D3D12 -> Preset=Balanced, EyeTracked=false (eye gaze requires OpenXR).
        var frameOpenVr = new ResolvedSession(openVrRoute,
            (kind, arm) => UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, kind, isD3d11: false, isD3d12: true, isUnity6: false, isFrameArm64: arm),
            eyeTracked: true,
            gazeThreshold: FoveatedRenderingConfig.DefaultDirtyThreshold,
            read: Env(
                (UnifiedPerformancePreset.FrameStandaloneEnvironmentKey, "1"),
                (UnifiedPerformancePreset.LinuxHostArchEnvironmentKey, "arm64")));
        check(frameOpenVr.FrameArm64 &&
              frameOpenVr.Preset == FoveatedRenderingPreset.Balanced &&
              !frameOpenVr.EyeTracked,
            "OpenVR on ARM64 Frame D3D12 keeps EyeTracked disabled while allowing Balanced FFR");

        // OpenXR + ARM64 Frame + D3D11 -> Preset=Off, EyeTracked=false (DXVK lacks NVAPI VRS).
        var frameD3d11Xr = new ResolvedSession(openXrRoute,
            (kind, arm) => UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, kind, isD3d11: true, isD3d12: false, isUnity6: false, isFrameArm64: arm),
            eyeTracked: true,
            gazeThreshold: FoveatedRenderingConfig.DefaultDirtyThreshold,
            read: frameOpenXrEnv);
        check(frameD3d11Xr.FrameArm64 &&
              frameD3d11Xr.Preset == FoveatedRenderingPreset.Off &&
              !frameD3d11Xr.EyeTracked,
            "OpenXR on ARM64 Frame D3D11 keeps VRS and EyeTracked Off under Auto");
    }

    static void CheckD3d12ReportVrsDiagnostics(Action<bool, string> check)
    {
        var openXrRoute = new SessionRoute(new[] { "game", "-ugevrOpenXR", @"C:\xr\openxr_loader.dll" });
        var frameEnv = Env(
            (UnifiedPerformancePreset.FrameStandaloneEnvironmentKey, "1"),
            (UnifiedPerformancePreset.LinuxHostArchEnvironmentKey, "arm64"),
            ("UGEVR_FRAME_RUNTIME", "openxr"));

        var d3d12Enabled = new ResolvedSession(openXrRoute,
            (kind, arm) => UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, kind, isD3d11: false, isD3d12: true, isFrameArm64: arm),
            eyeTracked: true, gazeThreshold: FoveatedRenderingConfig.DefaultDirtyThreshold, read: frameEnv);
        d3d12Enabled.ReportVrs(true, false, isD3D12: true);
        check(d3d12Enabled.Summary().Contains("Vrs=enabled"),
            "ReportVrs(true, false, isD3D12: true) records Vrs=enabled");

        var d3d12Unavailable = new ResolvedSession(openXrRoute,
            (kind, arm) => UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, kind, isD3d11: false, isD3d12: true, isFrameArm64: arm),
            eyeTracked: true, gazeThreshold: FoveatedRenderingConfig.DefaultDirtyThreshold, read: frameEnv);
        d3d12Unavailable.ReportVrs(false, false, isD3D12: true);
        check(d3d12Unavailable.Summary().Contains("Vrs=d3d12_vrs_unavailable") &&
              !d3d12Unavailable.Summary().Contains("d3d11_host_unavailable"),
            "ReportVrs(false, false, isD3D12: true) records d3d12_vrs_unavailable instead of d3d11_host_unavailable");

        var d3d11Unavailable = new ResolvedSession(openXrRoute,
            (kind, arm) => UnifiedPerformancePresetInput.Default(
                VrPerformanceProfile.Auto, kind, isD3d11: true, isD3d12: false, isFrameArm64: false),
            eyeTracked: true, gazeThreshold: FoveatedRenderingConfig.DefaultDirtyThreshold, read: Env());
        d3d11Unavailable.ReportVrs(false, false);
        check(d3d11Unavailable.Summary().Contains("Vrs=d3d11_host_unavailable"),
            "ReportVrs(false, false) preserves d3d11_host_unavailable on D3D11");
    }

    static void CheckEyeGazeFoveationZeroAlloc(Action<bool, string> check)
    {
        var filter = new EyeGazeFoveation();
        var frustum = new EyeFrustum(-1, 1, -1, 1, 1, 2);
        var sample = new OpenXrGazeSample
        {
            Generation = 1,
            Number = 1,
            DisplayTime = 100_000_000L,
            SampleTime = 99_000_000L,
            X = 0.4f,
            Y = 0.2f,
            Z = -1.0f,
            Valid = 1
        };
        // Warmup once, then verify steady-state 0 B allocation across 1000 updates.
        filter.Update(true, sample, 1, 1, 100_000_000L, frustum, Orientation.Identity);
        check(filter.Tracking && filter.X > 0.65f && filter.Y < 0.45f,
            "EyeGazeFoveation projects valid OpenXR gaze onto D3D UV center");

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (ulong i = 2; i < 1002; ++i)
        {
            sample.Number = i;
            sample.DisplayTime = 100_000_000L + (long)i * 13_888_888L;
            sample.SampleTime = sample.DisplayTime - 1_000_000L;
            filter.Update(true, sample, 1, i, sample.DisplayTime, frustum, Orientation.Identity);
        }
        long alloc = GC.GetAllocatedBytesForCurrentThread() - before;
        check(alloc == 0 && filter.Tracking, "EyeGazeFoveation steady-state updates allocate 0 B");

        // Dropout eases back to exact centered FFR (0.5, 0.5).
        sample.Valid = 0;
        for (ulong i = 1002; i < 1060; ++i)
        {
            sample.Number = i;
            filter.Update(true, sample, 1, i, sample.DisplayTime, frustum, Orientation.Identity);
        }
        check(!filter.Tracking && filter.X == 0.5f && filter.Y == 0.5f,
            "EyeGazeFoveation eases cleanly back to exact centered FFR on tracking loss");
    }

    static void CheckFrameOpenXrReviewRegressions(Action<bool, string> check, [CallerFilePath] string fixture = "")
    {
        string srcRoot = Path.Combine(Path.GetDirectoryName(fixture), "../../src");

        // 1. D3D11VrsSrpDraws latches dynamic scene camera ownership through End() instead of resetting in CameraEnd.
        string srpDraws = File.ReadAllText(Path.Combine(srcRoot, "D3D11VrsSrpDraws.cs"));
        int cameraEndStart = srpDraws.IndexOf("void CameraEnd(", StringComparison.Ordinal);
        int beforeStart = srpDraws.IndexOf("static void Before(", StringComparison.Ordinal);
        check(cameraEndStart > 0 && beforeStart > cameraEndStart,
            "D3D11VrsSrpDraws locates CameraEnd body");
        string cameraEndBody = srpDraws.Substring(cameraEndStart, beforeStart - cameraEndStart);
        check(!cameraEndBody.Contains("matchedCamera = null"),
            "D3D11VrsSrpDraws keeps dynamically matched scene camera latched until End()");

        // 2. UnityD3D12VrsCamera re-probes OpenXR gaze availability when session generation changes.
        string d3d12Vrs = File.ReadAllText(Path.Combine(srcRoot, "UnityD3D12VrsCamera.cs"));
        check(d3d12Vrs.Contains("ulong probedGeneration;") &&
              d3d12Vrs.Contains("pair.Id.Generation != probedGeneration") &&
              d3d12Vrs.Contains("probedGeneration = pair.Id.Generation;"),
            "UnityD3D12VrsCamera resets and re-probes gaze state on OpenXR session generation change");

        // 3. OpenXR Built-in automatic HUD refuses setup/validation/restoration failures and rejects the affected pair.
        string openXrUi = File.ReadAllText(Path.Combine(srcRoot, "Injector.OpenXR.Ui.cs"));
        int beginHudStart = openXrUi.IndexOf("partial void BeginHud(", StringComparison.Ordinal);
        int beforeHudStart = openXrUi.IndexOf("partial void BeforeHudEye(", StringComparison.Ordinal);
        check(beginHudStart > 0 && beforeHudStart > beginHudStart,
            "Injector.OpenXR.Ui locates BeginHud body");
        string beginHudBody = openXrUi.Substring(beginHudStart, beforeHudStart - beginHudStart);
        check(openXrUi.Contains("bool hudAutomaticRefused;") &&
              openXrUi.Contains("partial void RestoreHud(ref bool rejected)") &&
              openXrUi.Contains("UiOwner.TryRefuseAutomaticOpenXrHud(error)") &&
              beginHudBody.Contains("hudAutomaticRefused = true;") &&
              beginHudBody.Contains("throw new ScreenUiChangedException();") &&
              !beginHudBody.Contains("hud = null;"),
            "Injector.OpenXR.Ui preserves scope for restoration and rejects pair on automatic HUD setup failure");
    }
}
