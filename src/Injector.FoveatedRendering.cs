using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

public partial class Injector
{
    // The injector admits a single runtime route. Its D3D11 camera and
    // adaptive policy are acquired together and released before a handoff.
    D3D11VrsCamera vrsCamera;
    SrpVrsPolicyWiring vrsPolicy;

    internal static bool UseSrpVrsInstrumentation(SrpCameraPass cameraPass, object activePipelineAsset)
    {
        if (cameraPass != null) return true;
        var kind = SrpPipelineClassifier.ClassifyAsset(activePipelineAsset);
        return kind == RenderPipelineKind.Universal || kind == RenderPipelineKind.HighDefinition;
    }

    // Called before any frame work or eye leases are opened. A quality
    // override can replace the asset without changing the adapter or its kind.
    void RefreshPipelineServices()
    {
        if (!resolved.RefreshPipeline(UnityPipelineAccess.GetPipeline)) return;
        var pipeline = resolved.Pipeline;
        if (!openXRRequested)
        {
            RestoreStereoCamera();
            blurUnavailable = false;
            InitializeFrameStereoRoutes();
        }
        var mask = openXRRequested ? openXR?.HiddenArea : hiddenArea;
        mask?.RebindPipeline(pipeline.Kind, resolved.HiddenArea);
        if (vrsPolicy != null)
        {
            var previous = vrsPolicy;
            vrsPolicy = null;
            previous.Dispose();
        }
        vrsCamera?.RebindPipeline(!pipeline.IsBuiltIn, pipeline.Supported);
        StartD3D11Vrs();
    }

    void StartD3D11Vrs()
    {
#if UGEVR_UNITY51
        resolved.ReportVrs(false, false);
#else
        if (openXRRequested && openXR == null) return;
        var pipeline = resolved.Pipeline;
        if (!pipeline.Supported)
        {
            resolved.ReportVrs(false, false);
            return;
        }
        object activePipeline = pipeline.Asset;
        bool srp = UseSrpVrsInstrumentation(srpCamera, activePipeline);
        if (vrsCamera == null && resolved.Preset != FoveatedRenderingPreset.Off)
        {
            var host = D3D11NvapiVrsRuntimeHost.TryStart(resolved.Preset,
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11, msg => Logger.LogWarning(msg));
            if (host != null)
            {
                if (resolved.VrsPassScope != FoveatedVrsPassScope.OpaqueOnly)
                    Logger.LogInfo("D3D11_VRS_" + (srp ? "SRP" : "BUILTIN") + "_EXTENDED_PASSES preset=" + resolved.Preset +
                        " scope=" + resolved.VrsPassScope + " extended=" + (resolved.ExtendedPasses ? "true" : "false"));
                vrsCamera = new D3D11VrsCamera(host, srp, msg => Logger.LogWarning(msg), resolved.VrsPassScope);
            }
        }
        // Gaze negotiation is legal only while the native host is Created.
        // A pipeline swap retains the same camera and its negotiated gaze.
        if (openXR != null && !ReferenceEquals(openXR.VrsCamera, vrsCamera))
        {
            openXR.VrsCamera = vrsCamera;
            if (vrsCamera != null) openXR.ConfigureEyeGaze(resolved.EyeTracked, resolved.GazeThreshold, msg => Logger.LogInfo(msg));
        }
        if (vrsPolicy == null && vrsCamera != null && resolved.Adaptive)
            vrsPolicy = SrpVrsPolicyWiring.TryCreateForSink(true, srpCoordinator, vrsCamera.Host,
                resolved.RouteLabel, msg => Logger.LogInfo(msg), msg => Logger.LogWarning(msg));
        resolved.ReportVrs(vrsCamera != null && vrsCamera.Host.IsAvailable, vrsPolicy != null && vrsPolicy.Active);
#endif
    }

    void StopD3D11Vrs()
    {
        var policy = vrsPolicy;
        var camera = vrsCamera;
        vrsPolicy = null;
        vrsCamera = null;
        if (openXR != null) openXR.VrsCamera = null;
        try { if (policy != null) policy.Dispose(); }
        finally { if (camera != null) camera.Dispose(); }
    }
}
