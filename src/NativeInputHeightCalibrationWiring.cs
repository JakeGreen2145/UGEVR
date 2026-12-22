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
            if (!optInEnabled) return false;
            return TryAttachHeightCalibrator(
                host,
                true,
                route,
                NativeInputHeightCalibratorConfig.DefaultStanding(),
                logInfo,
                logWarning);
        }

        public static bool TryAttachHeightCalibrator(
            NativeInputRuntimeHost host,
            bool optInEnabled,
            string route,
            NativeInputHeightCalibratorConfig config,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled) return false;
            if (host == null || !host.Active || host.HeightCalibrator != null)
            {
                return false;
            }
            if (!host.SixDofEnabled)
            {
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_HEIGHT_CALIBRATION_DISABLED route=" + (route ?? "unknown") +
                        " reason=missing_sixdof_provider prerequisite=UGEVR_NATIVE_INPUT_SIXDOF=1");
                }
                return false;
            }

            var calibrator = new NativeInputSeatedStandingHeightCalibrator(true, config);
            if (!host.AttachHeightCalibrator(calibrator))
            {
                return false;
            }

            if (logInfo != null)
            {
                logInfo("NATIVE_INPUT_HEIGHT_CALIBRATION_ENABLED route=" + (route ?? "unknown") +
                    " mode=" + config.Mode);
            }
            return true;
        }
    }
}
