using System;
using System.Globalization;
using System.Runtime.InteropServices;
using UnityEngine;

// Staged only for -ScaledDepth. The injector owns every pump and the drain.
public sealed partial class OpenXRProbe
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int ReadScale(out float near, out float far, out uint raw, out uint samples);
    ReadScale readScale;
    int eyeDraws;
    bool invalidEye, changedClip;

    partial void StartScaleObservation()
    {
        if (!injected || !matchedDepth || !SystemInfo.usesReversedZBuffer || (double)Field(owner, "scale") != 1)
            throw new InvalidOperationException("Scaled fixture requires the reversed packaged depth route");
        readScale = (ReadScale)Marshal.GetDelegateForFunctionPointer(
            GetProcAddress(module, "ProbeScaledDepth"), typeof(ReadScale));
        Camera.onPreRender += ObserveScaleEye;
    }

    void ObserveScaleEye(Camera camera)
    {
        if (!camera || camera.name != "UGEVR OpenXR eye") return;
        bool left = (eyeDraws++ % 2) == 0;
        invalidEye |= changedClip || camera.enabled || !camera.targetTexture ||
            camera.targetTexture != (RenderTexture)Field(owner, left ? "left" : "right") ||
            camera.nearClipPlane != .05f || camera.farClipPlane != 10 ||
            !((camera.transform.position - new Vector3(left ? -.032f : .032f, 0, 0)).sqrMagnitude < 1e-10f);
    }

    partial void ArmClipChange(ref bool deferred)
    {
        if (invalidEye || eyeDraws != 16 || desktop.nearClipPlane != .05f || desktop.farClipPlane != 10)
            throw new InvalidOperationException("Scaled fixture changed camera calibration");
        changedClip = deferred = true;
        desktop.nearClipPlane = .1f;
        Debug.Log("OPENXR_SCALE_ARM pairs=8 draws=16 near=0.05 far=10 ipd=0.064 staleNear=0.1");
    }

    partial void ObserveClipRefusal()
    {
        if (!changedClip || !ReferenceEquals(owner, Field(injector, "openXR")) ||
            !(bool)Field(injector, "stopXR") || (bool)Field(injector, "restartedXR") ||
            !(bool)owner.GetType().GetProperty("Drained", Instance).GetValue(owner, null) ||
            (ulong)owner.GetType().GetProperty("Submitted", Instance).GetValue(owner, null) != 8 ||
            (string)owner.GetType().GetProperty("Failure", Instance).GetValue(owner, null) !=
                "OpenXR depth mismatch. Expected 0.05/10 m reversed=True, observed 0.1/10 m reversed=True." ||
            desktop.nearClipPlane != .1f || desktop.farClipPlane != 10 || eyeDraws != 16 || invalidEye ||
            Field(owner, "left") != null || Field(owner, "right") != null ||
            Field(injector, "system") != null || (bool)Field(injector, "runtimeReady") ||
            GetModuleHandle("openvr_api.dll") != IntPtr.Zero || GetModuleHandle("UnityVRRenderBridge.dll") != IntPtr.Zero)
            throw new InvalidOperationException("Missing isolated pre-draw depth refusal");
        float near, far;
        uint raw, samples;
        if (readScale(out near, out far, out raw, out samples) != 1 ||
            near != .0625f || far != 12.5f || samples != 7056)
            throw new InvalidOperationException("Missing scaled layer, empty ends or depth cleanup");
        RestoreScaleChart();
        Debug.Log("OPENXR_PROBE_INJECTOR camera=main pairs=8 openvr=absent stop=stale-clip");
        Debug.Log(String.Format(CultureInfo.InvariantCulture,
            "OPENXR_SCALE_RESULT near={0:R} far={1:R} raw={2} samples={3} staleDraws=0 empty=2 drain=yes",
            near, far, raw, samples));
        stopping = true;
    }

    void RestoreScaleChart()
    {
        Camera.onPreRender -= ObserveScaleEye;
        if (changedClip && desktop && desktop.nearClipPlane == .1f) desktop.nearClipPlane = .05f;
        changedClip = false;
    }

    void OnDisable() { RestoreScaleChart(); }
}
