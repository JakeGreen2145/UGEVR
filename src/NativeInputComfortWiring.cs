using System;

namespace Ugevr
{
    // Opt-in, fail-closed factory & attachment helper for wiring
    // NativeInputLocomotionComfortController into Injector.cs / Injector.OpenXR.cs.
    // Disabled by default (UGEVR_NATIVE_COMFORT=1): returns false with 0 B alloc.
    public static class NativeInputComfortWiring
    {
        public static bool TryAttachComfortController(
            NativeInputRuntimeHost host,
            bool optInEnabled,
            string route,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled) return false;
            return TryAttachComfortController(
                host,
                true,
                route,
                NativeInputLocomotionComfortConfig.DefaultSnapTurn(),
                logInfo,
                logWarning);
        }

        public static bool TryAttachComfortController(
            NativeInputRuntimeHost host,
            bool optInEnabled,
            string route,
            NativeInputLocomotionComfortConfig config,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled) return false;
            if (host != null && host.ComfortController != null)
            {
                return false;
            }
            if (host == null || !host.Active)
            {
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_COMFORT_DISABLED route=" + (route ?? "unknown") +
                        " reason=host_inactive");
                }
                return false;
            }

            var controller = new NativeInputLocomotionComfortController(true, config);
            if (!host.AttachComfortController(controller))
            {
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_COMFORT_DISABLED route=" + (route ?? "unknown") +
                        " reason=attach_refused");
                }
                return false;
            }

            if (logInfo != null)
            {
                logInfo("NATIVE_INPUT_COMFORT_ENABLED route=" + (route ?? "unknown") +
                    " turnMode=" + config.TurnMode +
                    " vignette=" + config.VignetteEnabled);
            }
            return true;
        }
    }
}
