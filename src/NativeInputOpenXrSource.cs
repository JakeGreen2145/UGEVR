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

        internal OpenXrHandSnapshot(bool connected, float x, float y, float trigger, float squeeze, uint buttons)
        {
            Connected = connected;
            ThumbstickX = x;
            ThumbstickY = y;
            Trigger = trigger;
            Squeeze = squeeze;
            Buttons = buttons;
        }

        private NativeInputHandState ToNative()
        {
            return Connected
                ? NativeInputHandState.FromConnectedHand(ThumbstickX, ThumbstickY, Trigger, Squeeze, Buttons)
                : default(NativeInputHandState);
        }

        // Both OpenXR and V5 use this hand layout. Keep the caller's ABI header
        // and release both hands on invalid snapshots without publishing a new timestamp.
        internal static bool TryCopyPair(ref NativeInputControllerPair pair, bool valid, ulong timestampNs,
                                         ref OpenXrHandSnapshot left, ref OpenXrHandSnapshot right)
        {
            if (!valid || (!left.Connected && !right.Connected))
            {
                pair.Left = pair.Right = default(NativeInputHandState);
                return false;
            }
            pair.TimestampNs = timestampNs;
            pair.Left = left.ToNative();
            pair.Right = right.ToNative();
            return true;
        }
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
            return NativeInputRuntimeHost.TryStart(routing, source, customTransport, logInfo, logWarning,
                                                   optionalHapticsRouter, optionalSixDofProvider);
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
            latest.Valid = valid;
            latest.TimestampNs = displayTimeNs > 0L ? (ulong)displayTimeNs : 0UL;
            latest.Left = new OpenXrHandSnapshot(leftConnected, leftX, leftY, leftTrigger, leftSqueeze,
                leftPrimary != 0u ? (uint)NativeInputHandButtons.Primary : 0u);
            latest.Right = new OpenXrHandSnapshot(rightConnected, rightX, rightY, rightTrigger, rightSqueeze,
                rightPrimary != 0u ? (uint)NativeInputHandButtons.Primary : 0u);
        }

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            return OpenXrHandSnapshot.TryCopyPair(ref pair, latest.Valid, latest.TimestampNs,
                                                  ref latest.Left, ref latest.Right);
        }
    }
}
