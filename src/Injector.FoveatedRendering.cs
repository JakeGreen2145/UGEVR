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

    void StartD3D11Vrs()
    {
        if (openXRRequested && openXR == null) return;
        object activePipeline = UnityPipelineAccess.GetPipeline != null ? UnityPipelineAccess.GetPipeline() : null;
        bool srp = UseSrpVrsInstrumentation(srpCamera, activePipeline);
        if (vrsCamera == null && resolved.Preset != FoveatedRenderingPreset.Off)
        {
            var host = D3D11NvapiVrsRuntimeHost.TryStart(resolved.Preset,
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11, msg => Logger.LogWarning(msg));
            if (host != null)
            {
                if (resolved.ExtendedPasses)
                    Logger.LogInfo("D3D11_VRS_" + (srp ? "SRP" : "BUILTIN") + "_EXTENDED_PASSES preset=" + resolved.Preset + " extended=true");
                vrsCamera = new D3D11VrsCamera(host, srp, msg => Logger.LogWarning(msg), resolved.ExtendedPasses);
            }
        }
        if (openXR != null)
        {
            openXR.VrsCamera = vrsCamera;
            if (vrsCamera != null) openXR.ConfigureEyeGaze(resolved.EyeTracked, resolved.GazeThreshold, msg => Logger.LogInfo(msg));
        }
        if (vrsPolicy == null && vrsCamera != null && resolved.Adaptive)
            vrsPolicy = SrpVrsPolicyWiring.TryCreateForSink(true, srpCoordinator, vrsCamera.Host,
                resolved.RouteLabel, msg => Logger.LogInfo(msg), msg => Logger.LogWarning(msg));
        resolved.ReportVrs(vrsCamera != null, srp, vrsPolicy != null && vrsPolicy.Active);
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
