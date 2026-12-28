using System;
using Valve.VR;

namespace Ugevr
{
    // Opt-in, fail-closed factory & late-attachment helper for wiring OpenVR and
    // OpenXR NativeInputSixDofPoseProvider adapters into Injector.cs / Injector.OpenXR.cs.
    // Disabled by default (UGEVR_NATIVE_INPUT_SIXDOF=1): returns null with 0 B alloc.
    public static class NativeInputSixDofWiring
    {
        public static NativeInputSixDofPoseProvider TryCreateOpenVrProvider(
            bool optInEnabled,
            CVRSystem vrSystem,
            Action<string> logInfo,
            Action<string> logWarning,
            out OpenVrSixDofPoseAdapter adapter)
        {
            adapter = null;
            if (!optInEnabled) return null;
            if (!NativeInputRuntimeHost.Require(vrSystem != null, "SIXDOF", "openvr",
                "missing_openvr_system", logWarning)) return null;
            var created = new OpenVrSixDofPoseAdapter();
            var provider = TryCreateOpenVrProvider(true, created, logInfo, logWarning);
            if (provider != null)
            {
                adapter = created;
            }
            return provider;
        }

        public static NativeInputSixDofPoseProvider TryCreateOpenVrProvider(
            bool optInEnabled,
            ISixDofPoseSource poseSource,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled) return null;
            if (!NativeInputRuntimeHost.Require(poseSource != null, "SIXDOF", "openvr",
                "missing_openvr_pose_source", logWarning)) return null;
            var provider = new NativeInputSixDofPoseProvider(true, poseSource);
            logInfo?.Invoke("NATIVE_INPUT_SIXDOF_ENABLED route=openvr");
            return provider;
        }

        // Late-binds an opt-in OpenVR 6DOF pose provider onto an already-active host
        // once OpenVR.Init() has produced a live CVRSystem.
        public static bool TryAttachOpenVrProvider(
            NativeInputRuntimeHost host,
            bool optInEnabled,
            CVRSystem vrSystem,
            Action<string> logInfo,
            Action<string> logWarning,
            out OpenVrSixDofPoseAdapter adapter)
        {
            adapter = null;
            if (!optInEnabled || host == null || !host.Active || host.SixDofProvider != null) return false;
            OpenVrSixDofPoseAdapter candidate;
            var provider = TryCreateOpenVrProvider(true, vrSystem, logInfo, logWarning, out candidate);
            if (provider == null || !host.AttachSixDofProvider(provider))
            {
                return false;
            }
            adapter = candidate;
            return true;
        }

        public static bool TryAttachOpenVrProvider(
            NativeInputRuntimeHost host,
            bool optInEnabled,
            ISixDofPoseSource poseSource,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled || host == null || !host.Active || host.SixDofProvider != null) return false;
            var provider = TryCreateOpenVrProvider(true, poseSource, logInfo, logWarning);
            return provider != null && host.AttachSixDofProvider(provider);
        }

        public static NativeInputSixDofPoseProvider TryCreateOpenXrProvider(
            bool optInEnabled,
            bool hasOpenXrActionRoute,
            ISixDofPoseSource poseFeed,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!optInEnabled) return null;
            if (!NativeInputRuntimeHost.Require(hasOpenXrActionRoute, "SIXDOF", "openxr",
                "missing_openxr_action_route", logWarning)) return null;
            if (!NativeInputRuntimeHost.Require(poseFeed?.IsAvailable == true, "SIXDOF", "openxr",
                "missing_openxr_sixdof_pose_feed", logWarning)) return null;
            var provider = new NativeInputSixDofPoseProvider(true, poseFeed);
            logInfo?.Invoke("NATIVE_INPUT_SIXDOF_ENABLED route=openxr");
            return provider;
        }
    }
}
