using System;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    OpenXrNativeInputControllerSource openXrInputSource;
    internal IOpenXrHapticsOutput OpenXrHapticsOutput { get; set; }
    internal ISixDofPoseSource OpenXrSixDofPoseFeed { get; set; }
    OpenXrDepthMotionRuntimeHost openXrDepthHost;
    D3D12FoveatedVrsRuntimeHost openXrVrsHost;
    SrpVrsPolicyWiring openXrVrsPolicyWiring;

    void InitializeOpenXrNativeInputHost()
    {
        if (nativeInputHost != null && !nativeInputHost.Active)
            ShutdownNativeInputHost("openxr_resume_retry");
        if (nativeInputHost != null) return;
        string configured = Config.Bind("Input", "NativeInputRouting", "disabled",
            "Opt-in universal native VR input fallback routing (disabled|gamepad|kbm|hybrid). Overridden by UGEVR_NATIVE_INPUT_ROUTING. Off by default.").Value;
        var routing = NativeInputRoutingConfig.Resolve(configured);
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
                msg => Logger.LogInfo(msg),
                msg => Logger.LogWarning(msg));
        }
        NativeInputSixDofPoseProvider sixDofProvider = null;
        if (NativeInputSixDofPoseProvider.IsEnvOptInEnabled())
        {
            sixDofProvider = NativeInputSixDofWiring.TryCreateOpenXrProvider(
                true,
                hasActionRoute,
                OpenXrSixDofPoseFeed,
                msg => Logger.LogInfo(msg),
                msg => Logger.LogWarning(msg));
        }
        nativeInputHost = OpenXrNativeInputControllerSource.TryStartHost(
            routing,
            hasActionRoute,
            candidateSource,
            null,
            hapticsRouter,
            sixDofProvider,
            msg => Logger.LogInfo(msg),
            msg => Logger.LogWarning(msg));
        openXrInputSource = nativeInputHost != null ? candidateSource : null;
        if (nativeInputHost != null)
        {
            terminalPointerRayState = default(NativeInputPointerRayState);
            ResolveControllerProfile("openxr", null);
            AttachComfortController("openxr");
            AttachWeaponMountController("openxr");
            AttachHeightCalibrator("openxr");
            AttachPointerRayRouter("openxr");
        }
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
            msg => Logger.LogInfo(msg),
            msg => Logger.LogWarning(msg));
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
        if (!D3D12FoveatedVrsBridge.IsEnvOptInEnabled()) return;
        // Built-in OpenXR runs on D3D11 and does not yet expose an ID3D12Device*
        // to managed code; pass honest prerequisites so TryStart fails closed
        // with an explicit diagnostic until a D3D12 device provider is wired.
        var prerequisites = new D3D12FoveatedVrsPrerequisites
        {
            D3D12Device = IntPtr.Zero,
            Preset = 2u, // Balanced
        };
        openXrVrsHost = D3D12FoveatedVrsRuntimeHost.TryStart(
            true,
            prerequisites,
            null,
            msg => Logger.LogInfo(msg),
            msg => Logger.LogWarning(msg));
    }

    void InitializeOpenXrVrsPolicyWiring()
    {
        if (openXrVrsPolicyWiring != null) return;
        if (!SrpVrsPolicyWiring.IsEnvOptInEnabled()) return;
        openXrVrsPolicyWiring = SrpVrsPolicyWiring.TryCreate(
            true,
            srpCoordinator,
            openXrVrsHost,
            "openxr",
            msg => Logger.LogInfo(msg),
            msg => Logger.LogWarning(msg));
    }

    void ShutdownOpenXrVrsPolicyWiring()
    {
        if (openXrVrsPolicyWiring == null) return;
        openXrVrsPolicyWiring.Dispose();
        openXrVrsPolicyWiring = null;
    }

    void ShutdownOpenXrVrsHost(string reason)
    {
        ShutdownOpenXrVrsPolicyWiring();
        if (openXrVrsHost == null) return;
        if (openXrVrsHost.TryShutdown(reason) || !openXrVrsHost.Draining)
        {
            openXrVrsHost = null;
        }
    }
}
