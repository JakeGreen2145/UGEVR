using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

public partial class Injector
{
    // The injector admits a single runtime route. Its D3D11 camera and
    // adaptive policy are acquired together and released before a handoff.
    D3D11VrsCamera vrsCamera;
    SrpVrsPolicyWiring vrsPolicy;

    void StartD3D11Vrs()
    {
        if (openXRRequested && openXR == null) return;
        if (vrsCamera == null)
            vrsCamera = CreateD3D11VrsCamera(!openXRRequested && srpCamera != null);
        decisions.Record(SessionFeature.Vrs, resolved.Preset != FoveatedRenderingPreset.Off,
            vrsCamera != null, "d3d11_host_unavailable");
        if (openXR != null)
        {
            openXR.VrsCamera = vrsCamera;
            if (vrsCamera != null) openXR.ConfigureEyeGaze(resolved.EyeTracked, resolved.GazeThreshold, msg => Logger.LogInfo(msg));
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
        var preset = resolved.Preset;
        if (preset == FoveatedRenderingPreset.Off) return null;
        var host = D3D11NvapiVrsRuntimeHost.TryStart(preset,
            SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11, msg => Logger.LogWarning(msg));
        if (host == null) return null;
        bool extendedBuiltIn = !srp && resolved.ExtendedPasses;
        if (extendedBuiltIn)
            Logger.LogInfo("D3D11_VRS_BUILTIN_EXTENDED_PASSES preset=" + preset + " extended=true");
        return new D3D11VrsCamera(host, srp, msg => Logger.LogWarning(msg), extendedBuiltIn);
    }

    SrpVrsPolicyWiring CreateVrsPolicy(D3D11VrsCamera camera, string route)
    {
        if (camera == null) return null;
        // A fixed preset works without the optional adaptive SRP coordinator.
        if (!resolved.Adaptive) return null;
        if ((srpCoordinator == null || srpCoordinator.FoveationPolicyAdapter == null) &&
            !resolved.ExplicitAdaptive) return null;
        return SrpVrsPolicyWiring.TryCreateForSink(true, srpCoordinator, camera.Host, route,
            msg => Logger.LogInfo(msg), msg => Logger.LogWarning(msg));
    }
}
