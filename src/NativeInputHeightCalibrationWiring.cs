using System;

namespace Ugevr
{
    // Opt-in, fail-closed factory & late-attachment helper for wiring
    // NativeInputSeatedStandingHeightCalibrator into Injector.cs / Injector.OpenXR.cs.
    // Disabled by default (UGEVR_NATIVE_HEIGHT_CALIBRATION=1): returns false with 0 B alloc.
    public static class NativeInputHeightCalibrationWiring
    {
        public static bool TryAttachHeightCalibrator(
            NativeInputRuntimeHost host,
            bool optInEnabled,
            string route,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            return optInEnabled && TryAttachHeightCalibrator(host, true, route,
                NativeInputHeightCalibratorConfig.DefaultStanding(), logInfo, logWarning);
        }

        public static bool TryAttachHeightCalibrator(
            NativeInputRuntimeHost host,
            bool optInEnabled,
            string route,
            NativeInputHeightCalibratorConfig config,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled || host?.HeightCalibrator != null) return false;
            if (host == null || !host.Active) return false;
            if (!host.HasPoseSource("HEIGHT_CALIBRATION", route, logWarning)) return false;

            var controller = new NativeInputSeatedStandingHeightCalibrator(true, config);
            if (!host.AttachHeightCalibrator(controller)) return false;
            logInfo?.Invoke("NATIVE_INPUT_HEIGHT_CALIBRATION_ENABLED route=" + (route ?? "unknown") +
                " mode=" + config.Mode);
            return true;
        }
    }
}
