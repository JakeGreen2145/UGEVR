using System;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    SrpHdrpFrameSettingsScanner.MotionBlurOverride stereoBlur;
    bool blurUnavailable;

    void PrepareStereoCamera(Camera camera)
    {
        // Only OpenVR's borrowed scene camera carries eye history back into
        // desktop rendering. Private history cameras have their own lifetime.
        if (srpCamera != null || !resolved.Pipeline.Supported ||
            resolved.Pipeline.Kind != RenderPipelineKind.HighDefinition)
        {
            RestoreStereoCamera();
            return;
        }
        if (blurUnavailable) return;
        try
        {
            if (stereoBlur == null) stereoBlur = SrpHdrpFrameSettingsScanner.MotionBlurOverride.CreateForUnity();
            resolved.Record(SessionFeature.HdrpMotionBlurSuppression, true, stereoBlur.Select(camera), "override_unavailable");
        }
        catch (Exception error)
        {
            blurUnavailable = true;
            RestoreStereoCamera();
            resolved.Record(SessionFeature.HdrpMotionBlurSuppression, true, false, "override_failed");
            Logger.LogWarning("HDRP motion blur override unavailable: " + error.Message);
        }
    }

    void RestoreStereoCamera()
    {
        if (stereoBlur == null) return;
        try
        {
            stereoBlur.Release();
            resolved.Record(SessionFeature.HdrpMotionBlurSuppression, false, false, null);
        }
        catch (Exception error) { Logger.LogWarning("HDRP motion blur restoration failed: " + error.Message); }
    }
}
