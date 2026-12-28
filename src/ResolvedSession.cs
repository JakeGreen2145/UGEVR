using System;

namespace Ugevr
{
    // One Mono activation. Resolve launch-only options once, but sample routing
    // again when acquiring an input host (including after a suspend).
    internal sealed class ResolvedSession
    {
        internal readonly SrpCoordinatorConfig Srp;
        internal readonly bool DepthMotion;
        internal readonly FoveatedRenderingPreset Preset;
        internal readonly bool EyeTracked, ExtendedPasses, Adaptive, ExplicitAdaptive;
        internal readonly float GazeThreshold;
        readonly Func<string, string> read;

        internal ResolvedSession(SessionRoute route, SrpCoordinatorConfig srp, FoveatedRenderingPreset configured, bool eyeTracked,
            float gazeThreshold, bool extended, Func<string, string> read = null)
        {
            Srp = srp;
            DepthMotion = route.Name == SessionRoute.OpenXr &&
                RuntimeSettings.OptIn(OpenXrDepthMotionBridge.OptInEnvironmentKey, read);
            this.read = read;
            bool v5 = route.Name == SessionRoute.V5;
            Preset = FoveatedRenderingConfig.Resolve(configured, v5, read);
            EyeTracked = route.Name == SessionRoute.OpenXr && eyeTracked && Preset != FoveatedRenderingPreset.Off;
            GazeThreshold = gazeThreshold;
            ExtendedPasses = !v5 && FoveatedRenderingConfig.ResolveExtendedPasses(extended, Preset, read);
            string adaptive = RuntimeSettings.Read(SrpVrsPolicyWiring.EnvEnableDynamicVrs, read);
            ExplicitAdaptive = RuntimeSettings.ParseFlag(adaptive) == true;
            Adaptive = !v5 && Preset != FoveatedRenderingPreset.Off &&
                SrpVrsPolicyWiring.IsEnabled(configured, _ => adaptive);
        }

        internal NativeInputRoutingConfig Routing(string configured, bool motion)
        {
            var routing = NativeInputRoutingConfig.Resolve(configured,
                RuntimeSettings.Read(NativeInputRoutingConfig.RoutingEnvironmentKey, read));
            if (!routing.Enabled && motion) routing.Profile = NativeInputRoutingProfile.GamepadFirst;
            return routing;
        }

        internal NativeInputSessionOptions InputOptions() => new NativeInputSessionOptions(read);
    }
}
