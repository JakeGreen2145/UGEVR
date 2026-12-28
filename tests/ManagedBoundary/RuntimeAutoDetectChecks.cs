using System;
using System.Runtime.InteropServices;
using Ugevr;
using UnityEngine.Rendering;
using Kind = Ugevr.RenderPipelineKind;
using Preset = Ugevr.FoveatedRenderingPreset;
using Profile = Ugevr.NativeInputRoutingProfile;
using Auto = Ugevr.RuntimeAutoDetect;

static class RuntimeAutoDetectChecks
{
    sealed class UniversalRenderPipelineAsset { }
    sealed class HDRenderPipelineAsset { }
    static class LegacyGraphics
    {
        public static object renderPipelineAsset => new UniversalRenderPipelineAsset();
    }

    sealed class DiagnosticTransport : ID3D11NvapiVrsDiagnosticsTransport
    {
        public NvVrsStatus InitStatus = NvVrsStatus.Ok;
        public D3D11VrsBackendStatus BackendStatus;
        public int Calls;
        public uint GetAbiVersion() => 1;
        public NvVrsStatus Initialize(IntPtr texture, out uint owner, out IntPtr callback)
        {
            owner = InitStatus == NvVrsStatus.Ok ? 7u : 0u;
            callback = InitStatus == NvVrsStatus.Ok ? new IntPtr(9) : IntPtr.Zero;
            return InitStatus;
        }
        public NvVrsStatus QueueEye(uint owner, ref D3D11VrsEye eye, out int ticket)
        {
            ticket = ++Calls * 4;
            return NvVrsStatus.Ok;
        }
        public void Shutdown(uint owner) { }
        public bool IsCleanupPending() => false;
        public bool TryGetBackendStatus(out D3D11VrsBackendStatus status)
        {
            status = BackendStatus;
            return true;
        }
    }

    static string Empty(string key) => null;
    static string NoReuse(string key) => key == SrpCoordinatorConfig.EnvStereoReuse ? "0" : null;

    internal static void Run(Action<bool, string> check)
    {
        Pipelines(check);
        RoutingAndHud(check);
        Foveation(check);
        MultiVendorVrsCapabilityRouting(check);
        SteadyState(check);
    }

    static void Pipelines(Action<bool, string> check)
    {
        var old = GraphicsSettings.currentRenderPipeline;
        var legacy = GraphicsSettings.renderPipelineAsset;
        try
        {
            GraphicsSettings.renderPipelineAsset = new HDRenderPipelineAsset();
            foreach (var asset in new object[] { null, new UniversalRenderPipelineAsset(), new HDRenderPipelineAsset(), new object() })
            {
                GraphicsSettings.currentRenderPipeline = asset;
                var kind = Auto.Detect(UnityPipelineAccess.GetPipeline);
                bool urp = asset is UniversalRenderPipelineAsset, hdrp = asset is HDRenderPipelineAsset;
                check(kind == (urp ? Kind.Universal : hdrp ? Kind.HighDefinition : asset == null ? Kind.BuiltIn : Kind.CustomSrp),
                    "Effective quality asset takes precedence over the default asset");
                var srp = new Auto.Srp(kind, false, "auto", "auto", "auto", "auto", Empty);
                check(srp.Universal == urp && srp.HighDefinition == hdrp && srp.AutomaticPass == (urp || hdrp) &&
                    srp.Coordinator == srp.AutomaticPass && srp.Reuse == srp.AutomaticPass, "Only the matching SRP is enabled");
                var disabled = new Auto.Srp(kind, false, "false", "false", "auto", "auto", Empty);
                check(!disabled.Universal && !disabled.HighDefinition && !disabled.Coordinator && !disabled.Reuse,
                    "Legacy false camera flags veto automatic SRP");
                var veto = new Auto.Srp(kind, false, "auto", "auto", "auto", "auto", NoReuse);
                check(!veto.AutomaticPass && !veto.Coordinator && !veto.Reuse, "Environment veto suppresses automatic SRP");
            }
        }
        finally
        {
            GraphicsSettings.currentRenderPipeline = old;
            GraphicsSettings.renderPipelineAsset = legacy;
        }
        check(Auto.Detect(SrpReflection.BindPipelineGetter(typeof(LegacyGraphics), true)) == Kind.Universal,
            "Legacy GraphicsSettings.renderPipelineAsset");
        check(Auto.Detect(null) == Kind.CustomSrp && Auto.Detect(() => throw new InvalidOperationException()) == Kind.CustomSrp,
            "A missing or failed getter cannot admit Built-in features");
        var forced = new Auto.Srp(Kind.HighDefinition, false, "True", "auto", "false", "disabled", Empty);
        check(forced.Universal && !forced.HighDefinition && !forced.AutomaticPass && !forced.Coordinator && !forced.Reuse,
            "Explicit selection never adds a second pass");
        var independent = new Auto.Srp(Kind.Universal, false, "auto", "auto", "true", "false", Empty);
        check(independent.Universal && independent.Coordinator && !independent.Reuse, "Independent reuse opt-out");
        foreach (Kind kind in new[] { Kind.Universal, Kind.HighDefinition })
        foreach (string coordinator in new[] { "auto", "true", "false" })
        foreach (string reuse in new[] { "auto", "true", "false" })
        {
            var srp = new Auto.Srp(kind, false, "auto", "auto", coordinator, reuse, Empty);
            var resolved = new SrpCoordinatorConfig(srp.Coordinator, true, srp.Reuse, srp.Reuse, environment: srp.Environment);
            bool active = coordinator != "false", shared = active && reuse != "false";
            check(srp.AutomaticCoordinator == (coordinator == "auto") && resolved.Enabled == active &&
                resolved.SharedStereoCulling == shared && resolved.StereoShadowReuse == shared &&
                resolved.SingleContextStereo == shared, "URP and HDRP honor independent coordinator and reuse selections");
        }
        int reuseReads = 0, coordinatorReads = 0;
        string ReadOnce(string key)
        {
            if (key == SrpCoordinatorConfig.EnvStereoReuse) return ++reuseReads == 1 ? "1" : "0";
            if (key == SrpCoordinatorConfig.EnvEnableCoordinator) return ++coordinatorReads == 1 ? "1" : "0";
            return null;
        }
        var selected = new Auto.Srp(Kind.Universal, false, "auto", "auto", "auto", "auto", ReadOnce);
        var activeConfig = new SrpCoordinatorConfig(selected.Coordinator, true, false, false, environment: selected.Environment);
        check(reuseReads == 1 && coordinatorReads == 1 && !selected.AutomaticCoordinator &&
            activeConfig.Enabled && activeConfig.SharedStereoCulling && activeConfig.StereoShadowReuse,
            "Route selection and service binding use one sample of each master switch");
        var config = new SrpCoordinatorConfig(true, true, true, true, environment: new SrpEnvironment(NoReuse));
        check(config.Enabled && !config.SharedStereoCulling && !config.StereoShadowReuse && !config.SingleContextStereo,
            "Reuse veto survives an explicitly enabled coordinator");
    }

    static void RoutingAndHud(Action<bool, string> check)
    {
        var bridge = new NativeInputFixtures.RecordingTransport();
        check(Auto.InputAvailable(bridge), "An idle native coordinator is available");
        bridge.Profile = (uint)Profile.GamepadFirst;
        check(!Auto.InputAvailable(bridge) && bridge.SetProfileCalls == 0 && bridge.ResetCalls == 0,
            "Leave a cooperating input provider's active profile untouched");
        bridge.ThrowMissingDiagnosticsExport = true;
        check(!Auto.InputAvailable(bridge), "A missing ownership query cannot establish an idle coordinator");
        foreach (var name in new[] { GamePreset.ObservedFirewatch, GamePreset.AnalogOuter })
        {
            var game = GamePreset.Parse(name);
            var srp = new Auto.Srp(Kind.HighDefinition, game != null, "auto", "auto", "auto", "auto", Empty);
            var hud = new OverlayStartup();
            hud.ApplyPreset(game.Render);
            check(!srp.Coordinator && !srp.AutomaticPass && !Auto.Input("auto", true, game != null).Enabled &&
                hud.DepthSlice &&
                hud.CaptureOverlayCanvases && !hud.CaptureScreenCameraCanvases, "Preserve named preset " + name);
        }
        foreach (bool present in new[] { false, true })
        foreach (bool claimed in new[] { false, true })
        {
            check(Auto.Input("auto", present, claimed).Profile == (present && !claimed ? Profile.GamepadFirst : Profile.Disabled),
                "Automatic routing requires an unclaimed controller");
            foreach (string value in new[] { "disabled", "gamepad", "kbm", "hybrid", "invalid" })
            {
                var expected = NativeInputRoutingConfig.ParseProfile(value);
                check(Auto.Input(Auto.InputPreference("gamepad", value), present, claimed).Profile == expected &&
                    Auto.Input(Auto.InputPreference(value, null), present, claimed).Profile == expected,
                    "Explicit environment or config routing " + value);
            }
        }
        check(Auto.Input(Auto.InputPreference("disabled", "AUTO"), true, false).Enabled, "Environment can restore auto");
        foreach (string mode in new[] { "auto", "on", "off", "invalid" })
        foreach (bool eligible in new[] { false, true })
        {
            var hud = new Auto.Hud(mode, "auto", "auto", eligible);
            bool expected = eligible && (mode == "auto" || mode == "on");
            check(hud.Screen == expected && hud.Overlay == expected && hud.Automatic == (expected && mode == "auto"),
                "Isolated screen capture requires eligible Built-in rendering");
            check(!new Auto.Hud(mode, "false", "auto", eligible).Screen &&
                !new Auto.Hud(mode, "auto", "false", eligible).Overlay, "Either legacy refusal vetoes automatic capture");
        }
        var overlay = new Auto.Hud("auto", "true", "auto", true);
        check(overlay.Overlay && !overlay.Screen && new Auto.Hud("auto", "auto", "true", true).Overlay,
            "Preserve legacy overlay-only and isolated screen routes");
        check(!new Auto.Hud("off", "true", "true", true).Overlay, "The global opt-out disables both canvas routes");
    }

    static void Foveation(Action<bool, string> check)
    {
        var preset = UnifiedPerformancePreset.Resolve(
            UnifiedPerformancePresetInput.Default(VrPerformanceProfile.Auto, RenderPipelineKind.BuiltIn, isD3d11: true),
            _ => null).FoveatedRendering;
        var route = new SessionRoute(new[] { "game", "-ugevrOpenXR", @"C:\xr\openxr_loader.dll" });
        ResolvedSession Resolve(string gaze, string env) => new ResolvedSession(route, default, preset,
            Auto.Enabled(gaze, true), .005f, false, key => key == D3D11NvapiVrsBridge.OptInEnvironmentKey ? env : null);
        check(Resolve("auto", null).EyeTracked && !Resolve("false", null).EyeTracked &&
            !Resolve("auto", "0").EyeTracked && Resolve("auto", "0").Preset == Preset.Off, "OpenXR gaze requires enabled VRS");
        var fake = new D3D11NvapiVrsChecks.Fake { Status = NvVrsStatus.Unsupported };
        var packet = new D3D11VrsEye { Width = 1024, Height = 1024 };
        using (var failed = D3D11NvapiVrsRuntimeHost.TryStart(preset, true, null, fake))
        {
            check(Auto.VrsMode(failed, true) == "pending" && !failed.QueueEye(new IntPtr(1), ref packet, out _) &&
                Auto.VrsMode(failed, true) == "off" && fake.Calls == 0, "Unsupported hardware never binds shading");
        }
        fake.Status = NvVrsStatus.Ok;
        using var host = D3D11NvapiVrsRuntimeHost.TryStart(preset, true, null, fake);
        check(host.QueueEye(new IntPtr(1), ref packet, out _) && fake.Input.Preset == (uint)Preset.Balanced &&
            Auto.VrsMode(host, true) == "ffr" && Auto.VrsMode(host, false) == "off", "Confirmed device starts in fixed mode");
        var eye = new EyeGazeFoveation();
        var ray = new OpenXrGazeSample { Valid = 1, Generation = 1, Number = 2, DisplayTime = 3, SampleTime = 3, X = .4f, Z = -1 };
        var frustum = new EyeFrustum(-1, 1, -1, 1, 1, 2);
        eye.Update(true, ray, 1, 2, 3, frustum, Orientation.Identity);
        host.SetEyeCenters(eye, eye, .005f);
        check(Auto.VrsMode(host, true) == "etfr" && host.QueueEye(IntPtr.Zero, ref packet, out _) &&
            fake.Input.GazeValid == 1 && fake.Input.X > .5f, "Tracked gaze moves the shading center");
        for (int i = 0; i < 16; i++) eye.Update(true, default, 1, 2, 3, frustum, Orientation.Identity);
        host.SetEyeCenters(eye, eye, .005f);
        check(Auto.VrsMode(host, true) == "ffr" && host.QueueEye(IntPtr.Zero, ref packet, out _) &&
            fake.Input.GazeValid == 0 && fake.Input.X == .5f, "Gaze loss returns to centered FFR");
    }

    static void MultiVendorVrsCapabilityRouting(Action<bool, string> check)
    {
        check(Marshal.SizeOf<D3D11VrsBackendStatus>() == D3D11VrsBackendStatus.StructSize,
            "D3D11VrsBackendStatus matches native 64-byte ABI layout");

        // GPU vendor ID classification across all supported PCI/ACPI vendor IDs.
        check(Auto.ClassifyGpuVendor(0x10DE) == Auto.GpuVendorKind.Nvidia, "NVIDIA PCI vendor ID");
        check(Auto.ClassifyGpuVendor(0x1002) == Auto.GpuVendorKind.Amd &&
            Auto.ClassifyGpuVendor(0x1022) == Auto.GpuVendorKind.Amd, "AMD PCI vendor IDs");
        check(Auto.ClassifyGpuVendor(0x8086) == Auto.GpuVendorKind.Intel, "Intel PCI vendor ID");
        check(Auto.ClassifyGpuVendor(0x5143) == Auto.GpuVendorKind.Qualcomm &&
            Auto.ClassifyGpuVendor(0x4D4F4351) == Auto.GpuVendorKind.Qualcomm, "Qualcomm PCI and ACPI vendor IDs");
        check(Auto.ClassifyGpuVendor(0x1414) == Auto.GpuVendorKind.SoftwareWarp, "Microsoft WARP vendor ID");
        check(Auto.ClassifyGpuVendor(0x0000) == Auto.GpuVendorKind.Unknown, "Unknown vendor ID");

        // Runtime environment classification (WindowsNative vs ProtonDxvk vs SteamFrameLinux).
        check(Auto.DetectRuntimeEnvironment(Empty) == Auto.RuntimeEnvironmentKind.WindowsNative,
            "Clean environment defaults to WindowsNative");
        check(Auto.DetectRuntimeEnvironment(k => k == "STEAM_COMPAT_DATA_PATH" ? "/compatdata/1" : null) == Auto.RuntimeEnvironmentKind.ProtonDxvk,
            "STEAM_COMPAT_DATA_PATH detects ProtonDxvk");
        check(Auto.DetectRuntimeEnvironment(k => k == "DXVK_HUD" ? "fps" : null) == Auto.RuntimeEnvironmentKind.ProtonDxvk,
            "DXVK_HUD detects ProtonDxvk");
        check(Auto.DetectRuntimeEnvironment(k => k == UnifiedPerformancePreset.FrameStandaloneEnvironmentKey ? "1" : null) == Auto.RuntimeEnvironmentKind.SteamFrameLinux,
            "UGEVR_FRAME_STANDALONE detects SteamFrameLinux");

        // Graphics API classification.
        check(Auto.ClassifyGraphicsApi(true, false) == Auto.GraphicsApiKind.D3D11 &&
            Auto.ClassifyGraphicsApi(false, true) == Auto.GraphicsApiKind.D3D12 &&
            Auto.ClassifyGraphicsApi(false, false, true) == Auto.GraphicsApiKind.Vulkan &&
            Auto.ClassifyGraphicsApi("Direct3D11") == Auto.GraphicsApiKind.D3D11 &&
            Auto.ClassifyGraphicsApi("Direct3D12") == Auto.GraphicsApiKind.D3D12 &&
            Auto.ClassifyGraphicsApi("Vulkan") == Auto.GraphicsApiKind.Vulkan,
            "Graphics API classification covers D3D11, D3D12, and Vulkan");

        var hwVendors = new[]
        {
            Auto.GpuVendorKind.Nvidia,
            Auto.GpuVendorKind.Amd,
            Auto.GpuVendorKind.Intel,
            Auto.GpuVendorKind.Qualcomm
        };

        // 1. D3D11 + WindowsNative: NVIDIA uses NvapiD3D11; AMD/Intel/Qualcomm report d3d11_vendor_no_vrs_api + D3D12/CAS recommendation.
        var winNvD3d11 = Auto.ResolveVrsCapability(Auto.GpuVendorKind.Nvidia, Auto.GraphicsApiKind.D3D11, Auto.RuntimeEnvironmentKind.WindowsNative);
        check(winNvD3d11.HardwareVrsEligible && winNvD3d11.Backend == Auto.VrsRouteBackend.NvapiD3D11 &&
            winNvD3d11.BackendToken == "nvapi" && !winNvD3d11.RecommendsD3D12VrsOrCas,
            "Windows D3D11 NVIDIA routes to NvapiD3D11");
        foreach (var vendor in new[] { Auto.GpuVendorKind.Amd, Auto.GpuVendorKind.Intel, Auto.GpuVendorKind.Qualcomm })
        {
            var route = Auto.ResolveVrsCapability(vendor, Auto.GraphicsApiKind.D3D11, Auto.RuntimeEnvironmentKind.WindowsNative);
            check(!route.HardwareVrsEligible && route.Backend == Auto.VrsRouteBackend.None &&
                route.BackendToken == "none" && route.Reason == "d3d11_vendor_no_vrs_api" &&
                route.RecommendsD3D12VrsOrCas,
                "Windows native D3D11 " + vendor + " reports d3d11_vendor_no_vrs_api and recommends D3D12 VRS / CAS");
        }

        // 2. D3D11 + ProtonDxvk / SteamFrameLinux: ALL hardware vendors (AMD/Intel/Qualcomm/NVIDIA) route to DxvkVulkanFsr probe.
        foreach (var env in new[] { Auto.RuntimeEnvironmentKind.ProtonDxvk, Auto.RuntimeEnvironmentKind.SteamFrameLinux })
        foreach (var vendor in hwVendors)
        {
            var route = Auto.ResolveVrsCapability(vendor, Auto.GraphicsApiKind.D3D11, env);
            check(route.HardwareVrsEligible && route.RequiresRuntimeProbe &&
                route.Backend == Auto.VrsRouteBackend.DxvkVulkanFsr &&
                route.BackendToken == "dxvk_vk_fsr" && route.Reason == "dxvk_vk_fsr_probe",
                env + " D3D11 " + vendor + " routes to DxvkVulkanFsr runtime probe");
        }

        // 3. D3D12 + ANY hardware vendor (NVIDIA / AMD RDNA / Intel Arc / Qualcomm): vendor-neutral D3D12 Tier-2 VRS.
        foreach (var env in new[] { Auto.RuntimeEnvironmentKind.WindowsNative, Auto.RuntimeEnvironmentKind.ProtonDxvk, Auto.RuntimeEnvironmentKind.SteamFrameLinux })
        foreach (var vendor in hwVendors)
        {
            var route = Auto.ResolveVrsCapability(vendor, Auto.GraphicsApiKind.D3D12, env);
            check(route.HardwareVrsEligible && route.Backend == Auto.VrsRouteBackend.D3D12Tier2Vrs &&
                route.BackendToken == "d3d12_vrs" && !route.RecommendsD3D12VrsOrCas,
                env + " D3D12 " + vendor + " routes to vendor-neutral D3D12 Tier-2 VRS");
        }

        // 4. WARP software adapter is always rejected cleanly without D3D12/CAS hardware hint.
        foreach (var api in new[] { Auto.GraphicsApiKind.D3D11, Auto.GraphicsApiKind.D3D12, Auto.GraphicsApiKind.Vulkan })
        {
            var warp = Auto.ResolveVrsCapability(Auto.GpuVendorKind.SoftwareWarp, api, Auto.RuntimeEnvironmentKind.WindowsNative);
            check(!warp.HardwareVrsEligible && warp.Backend == Auto.VrsRouteBackend.None &&
                warp.Reason == "warp_adapter" && !warp.RecommendsD3D12VrsOrCas,
                "WARP adapter on " + api + " reports warp_adapter");
        }

        // 5. RuntimeHost surfaces active backend (dxvk_vk_fsr / nvapi / none) and structured refusal reasons cleanly.
        var packet = new D3D11VrsEye { Width = 1024, Height = 1024 };
        string warning = null;

        // 5a. Windows AMD native D3D11 structured refusal + recommendation.
        var amdRefusal = new DiagnosticTransport
        {
            InitStatus = NvVrsStatus.NonNvidia,
            BackendStatus = new D3D11VrsBackendStatus
            {
                Size = D3D11VrsBackendStatus.StructSize,
                Version = D3D11VrsBackendStatus.StructVersion,
                Backend = D3D11VrsBackend.None,
                ProbedBackend = D3D11VrsBackend.None,
                Reason = D3D11VrsStatusReason.D3D11VendorNoVrsApi,
                Status = NvVrsStatus.NonNvidia,
                VendorId = Auto.VendorIdAmd,
                Flags = D3D11VrsBackendFlags.RecommendsD3D12VrsOrCas
            }
        };
        using (var host = D3D11NvapiVrsRuntimeHost.TryStart(Preset.Balanced, true, s => warning = s, amdRefusal))
        {
            check(!host.QueueEye(new IntPtr(1), ref packet, out _) &&
                host.Backend == D3D11VrsBackend.None &&
                host.BackendName == "none" &&
                host.RefusalReason == "d3d11_vendor_no_vrs_api" &&
                host.RecommendsD3D12VrsOrCas &&
                Auto.VrsBackend(host) == "none" &&
                Auto.VrsReason(host) == "d3d11_vendor_no_vrs_api" &&
                warning.Contains("backend=none") &&
                warning.Contains("reason=d3d11_vendor_no_vrs_api") &&
                warning.Contains("vendor=0x1002") &&
                warning.Contains("recommendation=d3d12_vrs_or_cas"),
                "AMD Windows D3D11 refusal surfaces structured reason and D3D12/CAS recommendation");
        }

        // 5b. DXVK Vulkan FSR capable GPU without synchronous VkCommandBuffer hook fails closed honestly.
        warning = null;
        var dxvkNoHook = new DiagnosticTransport
        {
            InitStatus = NvVrsStatus.Unsupported,
            BackendStatus = new D3D11VrsBackendStatus
            {
                Size = D3D11VrsBackendStatus.StructSize,
                Version = D3D11VrsBackendStatus.StructVersion,
                Backend = D3D11VrsBackend.None,
                ProbedBackend = D3D11VrsBackend.DxvkVulkanFsr,
                Reason = D3D11VrsStatusReason.DxvkFsrCapableNoCmdBufHook,
                Status = NvVrsStatus.Unsupported,
                VendorId = Auto.VendorIdAmd,
                TileWidth = 16,
                TileHeight = 16,
                Flags = D3D11VrsBackendFlags.DxvkInteropDetected |
                    D3D11VrsBackendFlags.VkFsrAttachmentSupported |
                    D3D11VrsBackendFlags.VkCmdSetFsrResolved |
                    D3D11VrsBackendFlags.RecommendsD3D12VrsOrCas
            }
        };
        using (var host = D3D11NvapiVrsRuntimeHost.TryStart(Preset.Balanced, true, s => warning = s, dxvkNoHook))
        {
            check(!host.QueueEye(new IntPtr(1), ref packet, out _) &&
                host.Backend == D3D11VrsBackend.None &&
                host.RefusalReason == "dxvk_fsr_capable_no_cmdbuf_hook" &&
                host.RecommendsD3D12VrsOrCas &&
                warning.Contains("backend=none") &&
                warning.Contains("probed_backend=dxvk_vk_fsr") &&
                warning.Contains("reason=dxvk_fsr_capable_no_cmdbuf_hook"),
                "DXVK Vulkan FSR without cmdbuf hook fails closed with honest structured diagnostics");
        }

        // 5c. DXVK Vulkan FSR active backend reports dxvk_vk_fsr + dxvk_fsr_active.
        var dxvkActive = new DiagnosticTransport
        {
            InitStatus = NvVrsStatus.Ok,
            BackendStatus = new D3D11VrsBackendStatus
            {
                Size = D3D11VrsBackendStatus.StructSize,
                Version = D3D11VrsBackendStatus.StructVersion,
                Backend = D3D11VrsBackend.DxvkVulkanFsr,
                ProbedBackend = D3D11VrsBackend.DxvkVulkanFsr,
                Reason = D3D11VrsStatusReason.DxvkFsrActive,
                Status = NvVrsStatus.Ok,
                VendorId = Auto.VendorIdAmd,
                TileWidth = 8,
                TileHeight = 8,
                Flags = D3D11VrsBackendFlags.DxvkInteropDetected |
                    D3D11VrsBackendFlags.VkFsrAttachmentSupported |
                    D3D11VrsBackendFlags.VkCmdSetFsrResolved |
                    D3D11VrsBackendFlags.DxvkCmdBufHookAttached
            }
        };
        using (var host = D3D11NvapiVrsRuntimeHost.TryStart(Preset.Balanced, true, null, dxvkActive))
        {
            check(host.QueueEye(new IntPtr(1), ref packet, out _) &&
                host.Backend == D3D11VrsBackend.DxvkVulkanFsr &&
                host.BackendName == "dxvk_vk_fsr" &&
                Auto.VrsBackend(host) == "dxvk_vk_fsr" &&
                Auto.VrsReason(host) == "dxvk_fsr_active" &&
                !host.RecommendsD3D12VrsOrCas,
                "Active DXVK Vulkan FSR host surfaces dxvk_vk_fsr backend telemetry");
        }
    }

    static void SteadyState(Action<bool, string> check)
    {
        var telemetry = new Auto.Telemetry();
        var hud = new OverlayStartup { CaptureScreenCameraCanvases = true, CaptureOverlayCanvases = true };
        var session = new ResolvedSession(new SessionRoute(new[] { "game" }), null);
        Func<object> read = () => null;
        session.RefreshPipeline(read);
        var pipeline = session.Pipeline;
        telemetry.Update(pipeline, false, Profile.GamepadFirst, hud, "off");
        string summary = telemetry.Summary("openvr");
        check(summary == "openvr detected_pipeline=builtin auto_srp_enabled=0 auto_input_mode=gamepad auto_ui_mode=screen auto_vrs_mode=off",
            "Stable session fields");
        bool changed = false;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; ++i)
        {
            var routing = Auto.Input("auto", true, false);
            changed |= session.RefreshPipeline(read);
            changed |= telemetry.Update(session.Pipeline, false, routing.Profile, hud, Auto.VrsMode(null, true));
            changed |= !ReferenceEquals(summary, telemetry.Summary("openvr"));
        }
        check(GC.GetAllocatedBytesForCurrentThread() == before && !changed, "Zero-byte steady-state auto routing and telemetry");
        check(telemetry.Update(pipeline, false, Profile.Disabled, hud, "ffr") &&
            telemetry.Summary("openvr").Contains("auto_input_mode=disabled auto_ui_mode=screen auto_vrs_mode=ffr"),
            "Refresh the heartbeat on capability changes");

        // Extended telemetry overload surfaces backend and reason with zero steady-state allocations.
        check(telemetry.Update(pipeline, false, Profile.Disabled, hud, "ffr", "dxvk_vk_fsr", "dxvk_fsr_active") &&
            telemetry.Fields.Contains("auto_vrs_backend=dxvk_vk_fsr auto_vrs_reason=dxvk_fsr_active"),
            "Extended telemetry records VRS backend and reason");
        string extendedSummary = telemetry.Summary("openxr");
        long beforeExtended = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; ++i)
        {
            changed |= telemetry.Update(pipeline, false, Profile.Disabled, hud, "ffr", "dxvk_vk_fsr", "dxvk_fsr_active");
            changed |= !ReferenceEquals(extendedSummary, telemetry.Summary("openxr"));
        }
        check(GC.GetAllocatedBytesForCurrentThread() == beforeExtended && !changed,
            "Zero-byte steady-state extended VRS backend telemetry");
    }
}
