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
            if (!NativeInputRuntimeHost.Require(vrSystem != null, "HAPTICS", "openvr",
                "missing_openvr_system", logWarning)) return null;
            return TryCreateOpenVrRouter(true, new OpenVrSystemHapticsOutput(vrSystem), logInfo, logWarning);
        }

        public static NativeInputHapticsRouter TryCreateOpenVrRouter(
            bool optInEnabled,
            IOpenVrHapticsOutput hapticsOutput,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled) return null;
            if (!NativeInputRuntimeHost.Require(hapticsOutput?.IsAvailable == true, "HAPTICS", "openvr",
                "missing_openvr_haptics_output", logWarning)) return null;
            var sink = new NativeInputOpenVrHapticsSink(hapticsOutput);
            var router = new NativeInputHapticsRouter(true, sink);
            logInfo?.Invoke("NATIVE_INPUT_HAPTICS_ENABLED route=openvr");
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
            if (!NativeInputRuntimeHost.Require(hasOpenXrActionRoute, "HAPTICS", "openxr",
                "missing_openxr_action_route", logWarning)) return null;
            if (!NativeInputRuntimeHost.Require(hapticsOutput?.IsAvailable == true, "HAPTICS", "openxr",
                "missing_openxr_haptics_output", logWarning)) return null;
            var sink = new NativeInputOpenXrHapticsSink(hapticsOutput);
            var router = new NativeInputHapticsRouter(true, sink);
            logInfo?.Invoke("NATIVE_INPUT_HAPTICS_ENABLED route=openxr");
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
            if (!optInEnabled || host == null || !host.Active || host.HapticsRouter != null) return false;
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
            if (!optInEnabled || host == null || !host.Active || host.HapticsRouter != null) return false;
            var router = TryCreateOpenVrRouter(true, hapticsOutput, logInfo, logWarning);
            return router != null && host.AttachHapticsRouter(router);
        }

        public static bool TryShutdownHost(ref NativeInputRuntimeHost host, string reason, Action<string> logWarning)
        {
            NativeInputPointerRayState unused = default;
            return NativeInputRuntimeHost.TryRelease(ref host, ref unused, reason, logWarning);
        }
    }
}
