using System;
using System.Globalization;

namespace Ugevr
{
    // One Mono activation. Resolve launch-only options once, but sample routing
    // again when acquiring an input host (including after a suspend).
    internal sealed partial class ResolvedSession
    {
        internal readonly UnifiedPerformancePreset PerformancePreset;
        internal SrpCoordinatorConfig Srp => PerformancePreset.Srp;
        internal readonly string MetricsPath, LocalAppData;
        internal readonly bool QuickSettings, FrameStandalone;
        readonly string frameRuntime, frameOpenXrId;
        internal FrameSettings Frame { get; private set; }

        internal readonly struct FrameSettings
        {
            internal readonly bool Hud, SinglePass, SharedCull;
            internal readonly int Interval;
            internal readonly HdrpVrPerformanceMode Mode;
            internal readonly float LodBias;

            internal FrameSettings(bool hud, int interval, bool singlePass, bool sharedCull, HdrpVrPerformanceMode mode, float lodBias)
            {
                Hud = hud;
                Interval = HdrpStereoCapability.ClampHudInterval(interval);
                SinglePass = singlePass;
                SharedCull = sharedCull;
                Mode = mode;
                LodBias = lodBias > 0 && !float.IsInfinity(lodBias) ? Math.Max(0.2f, Math.Min(2f, lodBias)) : 0;
            }
        }

        internal void BindFrame(FrameSettings settings)
        {
            Frame = settings;
            Record(SessionFeature.FrameHud, settings.Hud, true, null);
        }

        readonly string warpOverride, portalMode, portalLock, portalWidth, portalHeight, portalDistance;
        internal FoveatedRenderingPreset Preset => PerformancePreset.FoveatedRendering;
        internal readonly bool EyeTracked, ExtendedPasses, Adaptive;
        internal readonly FoveatedVrsPassScope VrsPassScope;
        internal readonly float GazeThreshold;

        internal ResolvedSession(SessionRoute route,
            Func<RenderPipelineKind, bool, UnifiedPerformancePresetInput> bind,
            bool eyeTracked, float gazeThreshold, Func<string, string> read = null, Action<string> log = null)
            : this(route, log, RuntimeSettings.Read("UGEVR_SESSION_ID", read),
                RuntimeSettings.Read("UGEVR_SESSION_DIRECTORY", read), read)
        {
            RefreshPipeline(UnityPipelineAccess.GetPipeline);
            FrameStandalone = RuntimeSettings.OptIn("UGEVR_FRAME_STANDALONE", read);
            if (FrameStandalone)
            {
                frameRuntime = RuntimeSettings.Read("UGEVR_FRAME_RUNTIME", read) ?? "openvr";
                if (frameRuntime == "openxr") frameOpenXrId = RuntimeSettings.Read("UGEVR_FRAME_OPENXR_ID", read);
            }
            FrameArm64 = (route.Name == SessionRoute.OpenVr || route.Name == SessionRoute.OpenXr) &&
                FrameStandalone &&
                string.Equals(RuntimeSettings.Read("UGEVR_LINUX_HOST_ARCH", read), "arm64", StringComparison.OrdinalIgnoreCase);
            MetricsPath = RuntimeSettings.Read(FrameTimeTracker.MetricsPathEnvironmentKey, read);
            LocalAppData = RuntimeSettings.Read("LOCALAPPDATA", read);
            QuickSettings = RuntimeSettings.OptIn(GamePreset.QuickSettingsEnvironmentKey, read);
            if (route.Name == SessionRoute.OpenVr)
            {
                string Portal(string key) => RuntimeSettings.Read(PortalModeSettings.EnvironmentKey(key), read);
                portalMode = Portal(PortalModeSettings.Mode);
                portalLock = Portal(PortalModeSettings.Lock);
                portalWidth = Portal(PortalModeSettings.Width);
                portalHeight = Portal(PortalModeSettings.Height);
                portalDistance = Portal(PortalModeSettings.Distance);
            }
            if (route.Name == SessionRoute.OpenXr)
            {
                warpOverride = RuntimeSettings.Read(OpenXRSpaceWarp.EnvironmentKey, read);
                // The standalone runtime owns its swapchains. The external provider
                // cannot borrow this session or submit a second set of layers.
                Record(SessionFeature.DepthMotion, RuntimeSettings.OptIn(OpenXrDepthMotionBridge.OptInEnvironmentKey, read),
                    false, "external_provider_unavailable");
            }
            bool v5 = route.Name == SessionRoute.V5;
            PerformancePreset = UnifiedPerformancePreset.Resolve(bind(Pipeline.Kind, FrameArm64), read);
            EyeTracked = route.Name == SessionRoute.OpenXr && eyeTracked && Preset != FoveatedRenderingPreset.Off;
            GazeThreshold = gazeThreshold;
            VrsPassScope = (!v5 && Preset != FoveatedRenderingPreset.Off)
                ? PerformancePreset.VrsPassScope
                : FoveatedVrsPassScope.OpaqueOnly;
            ExtendedPasses = VrsPassScope == FoveatedVrsPassScope.FullExtended;
            Adaptive = !v5 && Preset != FoveatedRenderingPreset.Off && SrpVrsPolicyWiring.IsEnabled(Preset, read);
        }

        internal DynamicResolutionUpscaler DynamicResolutionUpscaler => PerformancePreset.DynamicResolutionUpscaler;
        internal bool BuiltInShadowReuse => PerformancePreset.BuiltInShadowReuse;

        bool performanceStarted;

        // Only this live control and its environment override can change when
        // the performance owner is replaced. All other policy stays session-scoped.
        internal VrPerformanceConfig Performance(string dynamicSetting)
        {
            if (!performanceStarted)
            {
                performanceStarted = true;
                return AdmitPerformance(PerformancePreset.Performance);
            }
            bool configured = UnifiedPerformancePreset.ParseTriStateBool(dynamicSetting, false, out _) ??
                UnifiedPerformancePreset.DefaultDynamicResolution(PerformancePreset.Profile, PerformancePreset.IsFrameArm64);
            return AdmitPerformance(PerformancePreset.Performance.WithDynamic(configured, read));
        }

        bool pipelineSampled;

        // Classifying an asset inspects its assembly. Only do that on identity
        // changes, never on the steady-state frame path.
        internal bool RefreshPipeline(Func<object> getter)
        {
            object asset = null;
            bool available = getter != null && UnityPipelineAccess.TryRead(getter, out asset);
            if (pipelineSampled && Pipeline.Available == available && ReferenceEquals(Pipeline.Asset, asset)) return false;
            pipelineSampled = true;
            var kind = available ? SrpPipelineClassifier.ClassifyAsset(asset) : RenderPipelineKind.CustomSrp;
            Pipeline = new PipelineCapabilities(asset, kind, available);
            if (hiddenAreaRequested.HasValue) BindHiddenArea(hiddenAreaRequested.Value);
            if (log != null) log("SESSION_PIPELINE route=" + Route.Name + " kind=" +
                (available ? kind.ToString() : "unavailable"));
            return true;
        }

        internal void ReportPipeline(SrpCoordinatorRuntimeHost host, bool changed = false, bool frameHdrpOwned = false)
        {
            bool active = !frameHdrpOwned && host != null && host.Active;
            Record(SessionFeature.Coordinator, Srp.Enabled, active,
                frameHdrpOwned ? "frame_hdrp_owned" : host == null ? "startup_failed" : "inactive");
            Record(SessionFeature.Culling, Srp.SharedStereoCulling, active && !changed && host.CullBridgeReady,
                frameHdrpOwned ? "frame_hdrp_owned" : changed ? "pipeline_changed" : "cull_bridge_unavailable");
            Record(SessionFeature.Shadows, Srp.StereoShadowReuse, active && !changed && host.ShadowBridgeReady,
                frameHdrpOwned ? "frame_hdrp_owned" : changed ? "pipeline_changed" : "shadow_bridge_unavailable");
            Record(SessionFeature.SrpXrLayout, Srp.AllowSharedLayout,
                active && !changed && host.XrLayout?.IsValid == true,
                frameHdrpOwned ? "frame_hdrp_owned" : changed ? "pipeline_changed" : "layout_unavailable");
            Record(SessionFeature.SingleContext, Srp.SingleContextStereo, active && !changed && host.SingleContextStereoReady,
                frameHdrpOwned ? "frame_hdrp_owned" : changed ? "pipeline_changed" : "hook_unavailable");
        }

        internal void ReportVrs(bool available, bool adaptive, bool isD3D12 = false)
        {
            available &= Pipeline.Supported;
            Record(SessionFeature.Vrs, Preset != FoveatedRenderingPreset.Off, available,
                Route.Name == SessionRoute.V5 ? "d3d12_host_unavailable" :
                !Pipeline.Supported ? Pipeline.Refusal :
                isD3D12 ? "d3d12_vrs_unavailable" : "d3d11_host_unavailable");
            Record(SessionFeature.ExtendedVrs, VrsPassScope >= FoveatedVrsPassScope.SafeExtended, available,
                !Pipeline.Supported ? Pipeline.Refusal : "vrs_unavailable");
            Record(SessionFeature.AdaptiveVrs, Adaptive, available && adaptive,
                available ? "srp_policy_unavailable" : "vrs_unavailable");
        }

        internal InjectorSession CreateReporter(int processId, string frameId = null)
        {
            return new InjectorSession(frameId ?? LaunchId, Directory, processId, read)
            {
                FeatureSummary = Summary,
                OpenXrFrame = frameId != null
            };
        }

        internal string FrameReportingId()
        {
            if (!FrameStandalone) return null;
            string requested = frameRuntime;
            if (requested == "openvr" && Route.Name == SessionRoute.OpenVr) return null;
            if (requested != "openxr" || Route.Name != SessionRoute.OpenXr)
                throw new InvalidOperationException("Frame runtime does not match the explicit OpenXR loader selection.");
            string id = frameOpenXrId;
            if (String.IsNullOrEmpty(id) || String.IsNullOrEmpty(Directory))
                throw new InvalidOperationException("Missing Frame OpenXR reporting identity.");
            return id;
        }

        internal bool PortalRequested(bool configured)
        {
            bool requested = portalMode == null ? configured : portalMode == "1";
            if (requested && Route.Name == SessionRoute.OpenVr) return true;
            return Record(SessionFeature.Portal, requested, false, "requires_openvr");
        }

        internal PortalModeHost Portal(Func<string, float, float> bind, string lockMode)
        {
            float Meters(string key, string value, float fallback)
            {
                float configured = bind(key, fallback);
                return Single.Parse(PortalModeSettings.ValidateMeters(value ??
                    configured.ToString("R", CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
            }
            return new PortalModeHost(
                Meters(PortalModeSettings.Width, portalWidth, PortalModeSettings.DefaultWidth),
                Meters(PortalModeSettings.Height, portalHeight, PortalModeSettings.DefaultHeight),
                Meters(PortalModeSettings.Distance, portalDistance, PortalModeSettings.DefaultDistance),
                PortalModeSettings.ValidateLock(portalLock ?? lockMode) == PortalModeSettings.RecenterOnCommand);
        }

        internal bool AllowPortal(bool builtIn, bool stacked, bool shader)
        {
            return Record(SessionFeature.Portal, true, Route.Name == SessionRoute.OpenVr && builtIn && !stacked && shader,
                !builtIn ? "requires_builtin" : stacked ? "camera_stack" : "shader_unavailable");
        }

        internal OpenXrSpaceWarpMode SpaceWarpConfiguredMode { get; private set; }
        internal OpenXrSpaceWarpMode SpaceWarpMode { get; private set; }
        internal string SpaceWarpUnavailableReason { get; private set; }

        internal bool SpaceWarp(bool configured, bool supportedPipeline, bool motionVectors)
        {
            return SpaceWarp(configured ? "true" : "false", supportedPipeline, motionVectors);
        }

        internal bool SpaceWarp(string configured, bool supportedPipeline, bool motionVectors)
        {
            bool requested = OpenXRSpaceWarp.Resolve(configured, warpOverride, FrameArm64 && Route.Name == SessionRoute.OpenXr);
            return AdmitSpaceWarp(requested ? OpenXrSpaceWarpMode.Always : OpenXrSpaceWarpMode.Off,
                supportedPipeline, motionVectors, "missing_motion_vectors") != OpenXrSpaceWarpMode.Off;
        }

        internal OpenXrSpaceWarpMode ResolveSpaceWarp(string configured, bool supportedPipeline, bool motionVectors)
        {
            return AdmitSpaceWarp(OpenXRSpaceWarp.ResolveMode(configured, warpOverride),
                supportedPipeline, motionVectors, "motion_vectors_unsupported");
        }

        OpenXrSpaceWarpMode AdmitSpaceWarp(OpenXrSpaceWarpMode requestedMode, bool supportedPipeline,
            bool motionVectors, string motionRefusal)
        {
            SpaceWarpConfiguredMode = requestedMode;
            bool requested = requestedMode != OpenXrSpaceWarpMode.Off;
            string refusal = !requested ? "disabled_by_config" :
                Route.Name != SessionRoute.OpenXr ? "unsupported_route" :
                !supportedPipeline ? "unsupported_pipeline" :
                !motionVectors ? motionRefusal : null;
            bool admitted = Record(SessionFeature.SpaceWarp, requested, refusal == null, refusal);
            SpaceWarpMode = admitted ? requestedMode : OpenXrSpaceWarpMode.Off;
            SpaceWarpUnavailableReason = admitted ? null : refusal;
            return SpaceWarpMode;
        }

        internal NativeInputRoutingConfig Routing(string configured, bool motion)
        {
            var routing = NativeInputRoutingConfig.Resolve(configured,
                RuntimeSettings.Read(NativeInputRoutingConfig.RoutingEnvironmentKey, read));
            if (!routing.Enabled && motion) routing.Profile = NativeInputRoutingProfile.GamepadFirst;
            return routing;
        }

        internal string RouteLabel => Route.Name == SessionRoute.OpenVr ? "openvr" :
            Route.Name == SessionRoute.V5 ? "v5" : "openxr";

        internal NativeInputSessionOptions InputOptions(MotionSettings motion) => new NativeInputSessionOptions(read, motion);

        internal void Input(InputAdmission admission, NativeInputSessionOptions requests = default,
            NativeInputRuntimeHost host = null, bool profiles = false)
        {
            bool requested = admission != InputAdmission.Off;
            bool active = admission == InputAdmission.Enabled && host?.Active == true;
            Record(SessionFeature.Input, requested, active, admission == InputAdmission.NoActions ? "missing_action_route" :
                admission == InputAdmission.GripInUse ? "grip_in_use" : "bridge_unavailable");
            void Result(SessionFeature feature, bool wanted, bool available, string reason)
            {
                Record(feature, requested && wanted, active && available, active ? reason : "input_unavailable");
            }
            Result(SessionFeature.Poses, requests.Poses, host?.SixDofEnabled == true, "missing_pose_feed");
            Result(SessionFeature.Haptics, requests.Haptics, host?.HapticsEnabled == true, "missing_haptics_output");
            Result(SessionFeature.Profiles, requests.Profiles, profiles, "profile_unavailable");
            Result(SessionFeature.Comfort, requests.Comfort, host?.ComfortEnabled == true, "attach_refused");
            Result(SessionFeature.WeaponMount, requests.WeaponMount, host?.WeaponMountEnabled == true, "attach_refused");
            Result(SessionFeature.Height, requests.Height, host?.HeightCalibrationEnabled == true, "attach_refused");
            Result(SessionFeature.Pointer, requests.Pointer, host?.PointerRayEnabled == true, "attach_refused");
        }
    }
}
