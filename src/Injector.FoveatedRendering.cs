using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

public partial class Injector
{
    FoveatedRenderingPreset foveatedRendering;
    bool foveatedAlphaAndPostFx;
    bool? foveatedAlphaAndPostFxOverride;
    bool eyeTracked;
    float gazeDirtyThreshold;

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
        if (vrsCamera == null)
        {
            object activePipeline = UnityPipelineAccess.GetPipeline != null ? UnityPipelineAccess.GetPipeline() : null;
            vrsCamera = CreateD3D11VrsCamera(UseSrpVrsInstrumentation(srpCamera, activePipeline));
        }
        if (openXR != null)
        {
            openXR.VrsCamera = vrsCamera;
            if (vrsCamera != null) openXR.ConfigureEyeGaze(eyeTracked, gazeDirtyThreshold, msg => Logger.LogInfo(msg));
        }
        if (vrsPolicy == null)
            vrsPolicy = CreateVrsPolicy(vrsCamera, openXRRequested ? "openxr" : "openvr");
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

    D3D11VrsCamera CreateD3D11VrsCamera(bool srp)
    {
        var preset = FoveatedRenderingConfig.Resolve(foveatedRendering, false);
        if (preset == FoveatedRenderingPreset.Off) return null;
        var host = D3D11NvapiVrsRuntimeHost.TryStart(preset,
            SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11, msg => Logger.LogWarning(msg));
        if (host == null) return null;
        bool extended = FoveatedRenderingConfig.ResolveExtendedPasses(foveatedAlphaAndPostFx, preset, foveatedAlphaAndPostFxOverride);
        if (extended)
            Logger.LogInfo("D3D11_VRS_" + (srp ? "SRP" : "BUILTIN") + "_EXTENDED_PASSES preset=" + preset + " extended=true");
        return new D3D11VrsCamera(host, srp, msg => Logger.LogWarning(msg), extended);
    }

    SrpVrsPolicyWiring CreateVrsPolicy(D3D11VrsCamera camera, string route)
    {
        if (camera == null) return null;
        // A fixed preset works without the optional adaptive SRP coordinator.
        if (!SrpVrsPolicyWiring.IsEnabled(foveatedRendering)) return null;
        if ((srpCoordinator == null || srpCoordinator.FoveationPolicyAdapter == null) &&
            !SrpVrsPolicyWiring.IsEnvOptInEnabled()) return null;
        return SrpVrsPolicyWiring.TryCreateForSink(true, srpCoordinator, camera.Host, route,
            msg => Logger.LogInfo(msg), msg => Logger.LogWarning(msg));
    }
}
