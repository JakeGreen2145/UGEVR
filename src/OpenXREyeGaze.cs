using System;
using System.Runtime.InteropServices;

namespace Ugevr
{
    internal sealed partial class OpenXRD3D11Host
    {
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int UgevrXr11EnableEyeGaze(IntPtr owner);

        internal bool EnableEyeGaze()
        {
            try { return UgevrXr11EnableEyeGaze(token) != 0; }
            catch (EntryPointNotFoundException) { return false; }
        }
    }

    internal sealed partial class OpenXRD3D11Scheduler
    {
        internal bool EnableEyeGaze() { return host.EnableEyeGaze(); }
    }

    internal sealed partial class OpenXRBuiltInOwner
    {
        [DllImport("UGEVR.OpenXR.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int UgevrReadOpenXrGaze(out OpenXrGazeSample sample);

        bool readGaze, reportedTracking;
        float gazeThreshold;
        EyeGazeFoveation leftGaze, rightGaze;
        Action<string> gazeLog;

        internal void ConfigureEyeGaze(bool enabled, float threshold, Action<string> log)
        {
            gazeThreshold = FoveatedRenderingConfig.Threshold(threshold);
            readGaze = enabled && scheduler.EnableEyeGaze();
            gazeLog = log;
            log("OPENXR_VRS eyeTracked=" + enabled + " gazeRequested=" + readGaze +
                " dirtyThreshold=" + gazeThreshold + " mode=FFR");
        }

        partial void PrepareEyeGaze(OpenXRStereo pair)
        {
            if (VrsCamera == null || !readGaze) return;
            OpenXrGazeSample sample;
            try { UgevrReadOpenXrGaze(out sample); }
            catch (EntryPointNotFoundException) { readGaze = false; return; }
            var id = pair.Id;
            leftGaze.Update(true, sample, id.Generation, id.Number, id.DisplayTime,
                pair.Left.Frustum(1, 2), pair.Left.EyeToHead.Rotation);
            rightGaze.Update(true, sample, id.Generation, id.Number, id.DisplayTime,
                pair.Right.Frustum(1, 2), pair.Right.EyeToHead.Rotation);
            VrsCamera.Host.SetEyeCenters(leftGaze, rightGaze, gazeThreshold);
            if (!reportedTracking && VrsCamera.Host.EyeTrackingActive)
            {
                reportedTracking = true;
                gazeLog("OPENXR_VRS mode=ETFR firstValidSample=true fallback=FFR");
            }
        }
    }
}
