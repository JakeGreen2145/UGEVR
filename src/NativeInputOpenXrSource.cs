using System;

namespace Ugevr
{
    public struct OpenXrHandSnapshot
    {
        public bool Connected;
        public float ThumbstickX;
        public float ThumbstickY;
        public float Trigger;
        public float Squeeze;
        public uint Buttons;
    }

    public struct OpenXrControllerSnapshot
    {
        public ulong TimestampNs;
        public OpenXrHandSnapshot Left;
        public OpenXrHandSnapshot Right;
        public bool Valid;
    }

    // Zero-allocation OpenXR controller state sampler for NativeInputRuntimeHost.
    // Mirrors OpenVrNativeInputControllerSource for the Built-in OpenXR pump.
    public sealed class OpenXrNativeInputControllerSource : INativeInputControllerSource
    {
        private OpenXrControllerSnapshot latest;

        // Shared startup gate used by Injector.OpenXR.cs: refuses activation with
        // an explicit diagnostic if routing is opted-in without an active OpenXR
        // action route (-ugevrPairedActions), preventing silent no-input "enabled" state.
        public static NativeInputRuntimeHost TryStartHost(
            NativeInputRoutingConfig routing,
            bool hasOpenXrActionRoute,
            OpenXrNativeInputControllerSource source,
            INativeInputAbiTransport customTransport,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            return TryStartHost(
                routing,
                hasOpenXrActionRoute,
                source,
                customTransport,
                null,
                null,
                logInfo,
                logWarning);
        }

        public static NativeInputRuntimeHost TryStartHost(
            NativeInputRoutingConfig routing,
            bool hasOpenXrActionRoute,
            OpenXrNativeInputControllerSource source,
            INativeInputAbiTransport customTransport,
            NativeInputHapticsRouter optionalHapticsRouter,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            return TryStartHost(
                routing,
                hasOpenXrActionRoute,
                source,
                customTransport,
                optionalHapticsRouter,
                null,
                logInfo,
                logWarning);
        }

        public static NativeInputRuntimeHost TryStartHost(
            NativeInputRoutingConfig routing,
            bool hasOpenXrActionRoute,
            OpenXrNativeInputControllerSource source,
            INativeInputAbiTransport customTransport,
            NativeInputHapticsRouter optionalHapticsRouter,
            NativeInputSixDofPoseProvider optionalSixDofProvider,
            Action<string> logInfo,
            Action<string> logWarning)
        {
            if (!routing.Enabled) return null;
            if (!hasOpenXrActionRoute || source == null)
            {
                if (logWarning != null)
                {
                    logWarning("NATIVE_INPUT_DISABLED reason=missing_openxr_action_route profile=" +
                        routing.Profile + " prerequisite=-ugevrPairedActions");
                }
                return null;
            }
            var bridge = new NativeInputCoordinatorBridge(true, customTransport);
            var host = new NativeInputRuntimeHost(
                routing,
                bridge,
                source,
                optionalHapticsRouter,
                optionalSixDofProvider,
                logInfo,
                logWarning);
            if (!host.Start())
            {
                return null;
            }
            return host;
        }

        public void Clear()
        {
            latest = default(OpenXrControllerSnapshot);
        }

        public void UpdateSnapshot(ref OpenXrControllerSnapshot snapshot)
        {
            latest = snapshot;
        }

        public void UpdateFromActionValues(
            bool valid,
            long displayTimeNs,
            bool leftConnected,
            float leftX,
            float leftY,
            float leftTrigger,
            float leftSqueeze,
            uint leftPrimary,
            bool rightConnected,
            float rightX,
            float rightY,
            float rightTrigger,
            float rightSqueeze,
            uint rightPrimary)
        {
            if (!valid || (!leftConnected && !rightConnected))
            {
                latest = default(OpenXrControllerSnapshot);
                return;
            }

            latest.Valid = true;
            latest.TimestampNs = displayTimeNs > 0L ? (ulong)displayTimeNs : 0UL;

            latest.Left.Connected = leftConnected;
            latest.Left.ThumbstickX = leftConnected ? SanitizeAxis(leftX, -1.0f, 1.0f) : 0.0f;
            latest.Left.ThumbstickY = leftConnected ? SanitizeAxis(leftY, -1.0f, 1.0f) : 0.0f;
            latest.Left.Trigger = leftConnected ? SanitizeAxis(leftTrigger, 0.0f, 1.0f) : 0.0f;
            latest.Left.Squeeze = leftConnected ? SanitizeAxis(leftSqueeze, 0.0f, 1.0f) : 0.0f;
            latest.Left.Buttons = (leftConnected && leftPrimary != 0u) ? (uint)NativeInputHandButtons.Primary : 0u;

            latest.Right.Connected = rightConnected;
            latest.Right.ThumbstickX = rightConnected ? SanitizeAxis(rightX, -1.0f, 1.0f) : 0.0f;
            latest.Right.ThumbstickY = rightConnected ? SanitizeAxis(rightY, -1.0f, 1.0f) : 0.0f;
            latest.Right.Trigger = rightConnected ? SanitizeAxis(rightTrigger, 0.0f, 1.0f) : 0.0f;
            latest.Right.Squeeze = rightConnected ? SanitizeAxis(rightSqueeze, 0.0f, 1.0f) : 0.0f;
            latest.Right.Buttons = (rightConnected && rightPrimary != 0u) ? (uint)NativeInputHandButtons.Primary : 0u;
        }

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            if (!latest.Valid || (!latest.Left.Connected && !latest.Right.Connected))
            {
                pair.Left = default(NativeInputHandState);
                pair.Right = default(NativeInputHandState);
                return false;
            }

            pair.TimestampNs = latest.TimestampNs;
            CopyHand(ref latest.Left, out pair.Left);
            CopyHand(ref latest.Right, out pair.Right);
            return true;
        }

        private static void CopyHand(ref OpenXrHandSnapshot src, out NativeInputHandState dst)
        {
            dst = default(NativeInputHandState);
            if (!src.Connected) return;
            dst.Connected = 1u;
            dst.ThumbstickX = SanitizeAxis(src.ThumbstickX, -1.0f, 1.0f);
            dst.ThumbstickY = SanitizeAxis(src.ThumbstickY, -1.0f, 1.0f);
            dst.Trigger = SanitizeAxis(src.Trigger, 0.0f, 1.0f);
            dst.Grip = SanitizeAxis(src.Squeeze, 0.0f, 1.0f);
            dst.Buttons = src.Buttons;
        }

        private static float SanitizeAxis(float value, float min, float max)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return 0.0f;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}
