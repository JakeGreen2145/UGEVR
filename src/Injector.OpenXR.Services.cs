using System;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    OpenXrNativeInputControllerSource openXrInputSource;
    internal IOpenXrHapticsOutput OpenXrHapticsOutput { get; set; }
    internal ISixDofPoseSource OpenXrSixDofPoseFeed { get; set; }
    OpenXrDepthMotionRuntimeHost openXrDepthHost;
    D3D11VrsCamera openXrVrsHost;
    SrpVrsPolicyWiring openXrVrsPolicyWiring;

    void InitializeOpenXrNativeInputHost()
    {
        if (nativeInputHost != null && !nativeInputHost.Active)
            ShutdownNativeInputHost("openxr_resume_retry");
        if (nativeInputHost != null) return;
        var routing = ReadNativeInputRouting();
        if (!routing.Enabled) return;
        bool hasActionRoute = openXR != null && openXR.ActionRoute != null;
        var candidateSource = new OpenXrNativeInputControllerSource();
        NativeInputHapticsRouter hapticsRouter = null;
        if (NativeInputHapticsRouter.IsEnvOptInEnabled())
        {
            hapticsRouter = NativeInputHapticsWiring.TryCreateOpenXrRouter(
                true,
                hasActionRoute,
                OpenXrHapticsOutput,
                Logger.LogInfo, Logger.LogWarning);
        }
        NativeInputSixDofPoseProvider sixDofProvider = null;
        if (NativeInputSixDofPoseProvider.IsEnvOptInEnabled())
        {
            sixDofProvider = NativeInputSixDofWiring.TryCreateOpenXrProvider(
                true,
                hasActionRoute,
                OpenXrSixDofPoseFeed,
                Logger.LogInfo, Logger.LogWarning);
        }
        nativeInputHost = OpenXrNativeInputControllerSource.TryStartHost(
            routing,
            hasActionRoute,
            candidateSource,
            null,
            hapticsRouter,
            sixDofProvider,
            Logger.LogInfo, Logger.LogWarning);
        openXrInputSource = nativeInputHost != null ? candidateSource : null;
        if (nativeInputHost != null) AttachInputControllers("openxr", null, true);
    }

    void TickOpenXrNativeInputHost()
    {
        if (nativeInputHost == null || !nativeInputHost.Active) return;
        ActionPair snap;
        if (openXR != null && openXR.ActionRoute != null && openXR.ActionRoute.TryReadLatestSnapshot(out snap))
        {
            openXrInputSource.UpdateFromActionValues(
                true,
                snap.DisplayTime,
                true, snap.Left.X, snap.Left.Y, snap.Left.Trigger, snap.Left.Squeeze, snap.Left.Primary,
                true, snap.Right.X, snap.Right.Y, snap.Right.Trigger, snap.Right.Squeeze, snap.Right.Primary);
        }
        else if (openXrInputSource != null)
        {
            openXrInputSource.Clear();
        }
        bool activeFocused = !stopXR && isActiveAndEnabled && Application.isFocused;
        nativeInputHost.Tick(Time.unscaledDeltaTime, activeFocused, NativeInputSixDofFlags.None);
    }

    void InitializeOpenXrDepthMotionHost()
    {
        if (openXrDepthHost != null) return;
        if (!OpenXrDepthMotionBridge.IsEnvOptInEnabled()) return;
        // Built-in D3D11 OpenXR does not yet expose a raw ID3D11Device* or
        // SpaceWarp extension negotiation to managed code; pass honest
        // prerequisites so TryStart fails closed with an explicit diagnostic.
        var prerequisites = new OpenXrDepthMotionPrerequisites
        {
            BackendApi = OpenXrDepthBackendApi.D3D11,
            NativeDevice = IntPtr.Zero,
            DepthExtensionEnabled = false,
            SpaceWarpExtensionEnabled = false,
            ExpectedWidth = 0u,
            ExpectedHeight = 0u,
            MinSceneDrawCalls = 2u,
        };
        openXrDepthHost = OpenXrDepthMotionRuntimeHost.TryStart(
            true,
            prerequisites,
            null,
            Logger.LogInfo, Logger.LogWarning);
    }

    void ShutdownOpenXrDepthMotionHost(string reason)
    {
        if (openXrDepthHost == null) return;
        if (openXrDepthHost.TryShutdown(1000u, reason) || !openXrDepthHost.Draining)
        {
            openXrDepthHost = null;
        }
    }

    void InitializeOpenXrVrsHost()
    {
        if (openXrVrsHost != null) return;
        openXrVrsHost = CreateD3D11VrsCamera(false);
        openXR.VrsCamera = openXrVrsHost;
    }

    void InitializeOpenXrVrsPolicyWiring()
    {
        if (openXrVrsPolicyWiring != null) return;
        openXrVrsPolicyWiring = CreateVrsPolicy(openXrVrsHost, "openxr");
    }

    void ShutdownOpenXrVrsHost(string reason)
    {
        ShutdownVrsPolicy(ref openXrVrsPolicyWiring);
        if (openXrVrsHost == null) return;
        if (openXR != null) openXR.VrsCamera = null;
        openXrVrsHost.Dispose();
        openXrVrsHost = null;
    }
}
