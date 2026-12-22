using System;

namespace Ugevr
{
    // Opt-in, fail-closed factory & late-attachment helper for wiring
    // NativeInputPointerRayRouter into Injector.cs / Injector.OpenXR.cs.
    // Disabled by default (UGEVR_NATIVE_UI_RAY_INTERACTION=1): returns false with 0 B alloc.
    public static class NativeInputPointerRayWiring
    {
        public static bool TryAttachPointerRayRouter(
            NativeInputRuntimeHost host,
            bool optInEnabled,
            string route,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled) return false;
            return TryAttachPointerRayRouter(
                host,
                true,
                route,
                NativeInputPointerRayConfig.DefaultRightHand(),
                logInfo,
                logWarning);
        }

        public static bool TryAttachPointerRayRouter(
            NativeInputRuntimeHost host,
            bool optInEnabled,
            string route,
            NativeInputPointerRayConfig config,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled) return false;
            if (host != null && host.PointerRayRouter != null)
            {
                return false;
            }
            if (host == null || !host.Active)
            {
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_POINTER_RAY_DISABLED route=" + (route ?? "unknown") +
                        " reason=host_inactive");
                }
                return false;
            }
            if (!host.SixDofEnabled)
            {
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_POINTER_RAY_DISABLED route=" + (route ?? "unknown") +
                        " reason=missing_sixdof_provider prerequisite=UGEVR_NATIVE_INPUT_SIXDOF=1");
                }
                return false;
            }

            var router = new NativeInputPointerRayRouter(true, config);
            if (!host.AttachPointerRayRouter(router))
            {
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_POINTER_RAY_DISABLED route=" + (route ?? "unknown") +
                        " reason=attach_refused");
                }
                return false;
            }

            if (logInfo != null)
            {
                logInfo("NATIVE_INPUT_POINTER_RAY_ENABLED route=" + (route ?? "unknown") +
                    " hand=" + router.Config.Hand +
                    " smoothing=" + router.Config.SmoothingEnabled);
            }
            return true;
        }

        public static bool TryShutdownHostPreservingPointerRelease(
            ref NativeInputRuntimeHost host,
            ref NativeInputPointerRayState terminalPointerState,
            string reason,
            Action<string> logWarning)
        {
            if (host == null) return true;
            NativeInputRuntimeHost priorHost = host;
            bool shutdownComplete = NativeInputHapticsWiring.TryShutdownHost(ref host, reason, logWarning);
            if (priorHost.PointerRayEnabled)
            {
                NativeInputPointerRayState candidate = priorHost.LastPointerRayState;
                if (candidate.JustReleased || !terminalPointerState.JustReleased)
                {
                    terminalPointerState = candidate;
                }
            }
            return shutdownComplete;
        }

        public static NativeInputPointerRayState ReadPointerRayState(
            NativeInputRuntimeHost host,
            ref NativeInputPointerRayState terminalPointerState)
        {
            if (host != null && host.PointerRayEnabled)
            {
                return host.LastPointerRayState;
            }
            return terminalPointerState;
        }
    }
}
