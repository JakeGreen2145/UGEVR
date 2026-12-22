using System;
using Valve.VR;

namespace Ugevr
{
    // Opt-in, fail-closed factory & teardown helper for wiring concrete OpenVR and
    // OpenXR INativeInputHapticsSink adapters into Injector.cs / Injector.OpenXR.cs.
    // Disabled by default (UGEVR_NATIVE_INPUT_HAPTICS=1): returns null with 0 B alloc.
    public static class NativeInputHapticsWiring
    {
        public static NativeInputHapticsRouter TryCreateOpenVrRouter(
            bool optInEnabled,
            CVRSystem vrSystem,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled) return null;
            if (vrSystem == null)
            {
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_HAPTICS_DISABLED route=openvr reason=missing_openvr_system");
                }
                return null;
            }
            return TryCreateOpenVrRouter(true, new OpenVrSystemHapticsOutput(vrSystem), logInfo, logWarning);
        }

        public static NativeInputHapticsRouter TryCreateOpenVrRouter(
            bool optInEnabled,
            IOpenVrHapticsOutput hapticsOutput,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled) return null;
            if (hapticsOutput == null || !hapticsOutput.IsAvailable)
            {
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_HAPTICS_DISABLED route=openvr reason=missing_openvr_haptics_output");
                }
                return null;
            }
            var sink = new NativeInputOpenVrHapticsSink(hapticsOutput);
            var router = new NativeInputHapticsRouter(true, sink);
            if (logInfo != null)
            {
                logInfo("NATIVE_INPUT_HAPTICS_ENABLED route=openvr");
            }
            return router;
        }

        public static NativeInputHapticsRouter TryCreateOpenXrRouter(
            bool optInEnabled,
            bool hasOpenXrActionRoute,
            IOpenXrHapticsOutput hapticsOutput,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled) return null;
            if (!hasOpenXrActionRoute)
            {
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_HAPTICS_DISABLED route=openxr reason=missing_openxr_action_route");
                }
                return null;
            }
            if (hapticsOutput == null || !hapticsOutput.IsAvailable)
            {
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_HAPTICS_DISABLED route=openxr reason=missing_openxr_haptics_output");
                }
                return null;
            }
            var sink = new NativeInputOpenXrHapticsSink(hapticsOutput);
            var router = new NativeInputHapticsRouter(true, sink);
            if (logInfo != null)
            {
                logInfo("NATIVE_INPUT_HAPTICS_ENABLED route=openxr");
            }
            return router;
        }

        // Attaches an opt-in OpenVR haptics router to an already-active host once
        // OpenVR.Init() has produced a live CVRSystem.
        public static bool TryAttachOpenVrRouter(
            NativeInputRuntimeHost host,
            bool optInEnabled,
            CVRSystem vrSystem,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled || host == null || !host.Active || host.HapticsRouter != null)
            {
                return false;
            }
            var router = TryCreateOpenVrRouter(true, vrSystem, logInfo, logWarning);
            return router != null && host.AttachHapticsRouter(router);
        }

        public static bool TryAttachOpenVrRouter(
            NativeInputRuntimeHost host,
            bool optInEnabled,
            IOpenVrHapticsOutput hapticsOutput,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled || host == null || !host.Active || host.HapticsRouter != null)
            {
                return false;
            }
            var router = TryCreateOpenVrRouter(true, hapticsOutput, logInfo, logWarning);
            return router != null && host.AttachHapticsRouter(router);
        }

        // Attempts clean NativeInputRuntimeHost shutdown without letting a haptics
        // StopAll() exception or weapon-mount restore failure abort surrounding injector
        // teardown. Retains the host reference until TryShutdown() returns true.
        public static bool TryShutdownHost(
            ref NativeInputRuntimeHost host,
            string reason,
            Action<string> logWarning)
        {
            if (host == null) return true;
            try
            {
                if (host.TryShutdown(reason))
                {
                    host = null;
                    return true;
                }
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_HAPTICS_STOP_RETRY_PENDING reason=" +
                        (reason ?? "unspecified") +
                        " weaponMountRestorePending=" + host.WeaponMountRestorePending);
                }
                return false;
            }
            catch (Exception ex)
            {
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_HAPTICS_STOP_RETRY_PENDING reason=" +
                        (reason ?? "unspecified") + " error=" + ex.GetType().Name);
                }
                return false;
            }
        }
    }
}
