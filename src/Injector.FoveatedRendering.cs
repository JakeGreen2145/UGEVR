using Ugevr;
using UnityEngine;
using UnityEngine.Rendering;

public partial class Injector
{
    FoveatedRenderingPreset foveatedRendering;

    D3D11VrsCamera CreateD3D11VrsCamera(bool srp)
    {
        var preset = FoveatedRenderingConfig.Resolve(foveatedRendering, false);
        if (preset == FoveatedRenderingPreset.Off) return null;
        var host = D3D11NvapiVrsRuntimeHost.TryStart(preset,
            SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11, msg => Logger.LogWarning(msg));
        return host == null ? null : new D3D11VrsCamera(host, srp, msg => Logger.LogWarning(msg));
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
