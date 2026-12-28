using System.Diagnostics;
using System.Runtime.InteropServices;
using Valve.VR;

namespace Ugevr
{
    // Zero-allocation OpenVR controller sampler for NativeInputRuntimeHost.
    internal sealed class OpenVrNativeInputControllerSource : INativeInputControllerSource
    {
        private static readonly uint ControllerStateSize = (uint)Marshal.SizeOf(typeof(VRControllerState_t));
        private static readonly double TicksToNanoseconds = 1000000000.0 / (double)Stopwatch.Frequency;

        private const ulong PrimaryButtonMask = 1UL << (int)EVRButtonId.k_EButton_A;
        private const ulong SecondaryButtonMask = 1UL << (int)EVRButtonId.k_EButton_ApplicationMenu;
        private const ulong ThumbstickClickMask = 1UL << (int)EVRButtonId.k_EButton_SteamVR_Touchpad;
        private const ulong MenuButtonMask = 1UL << (int)EVRButtonId.k_EButton_System;
        private const ulong GripButtonMask = 1UL << (int)EVRButtonId.k_EButton_Grip;

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            CVRSystem system = OpenVR.System;
            if (system == null)
            {
                pair.Left = default(NativeInputHandState);
                pair.Right = default(NativeInputHandState);
                return false;
            }

            pair.TimestampNs = (ulong)(Stopwatch.GetTimestamp() * TicksToNanoseconds);
            bool leftOk = SampleHand(system, ETrackedControllerRole.LeftHand, out pair.Left);
            bool rightOk = SampleHand(system, ETrackedControllerRole.RightHand, out pair.Right);
            return leftOk || rightOk;
        }

        private static bool SampleHand(CVRSystem system, ETrackedControllerRole role, out NativeInputHandState hand)
        {
            hand = default(NativeInputHandState);
            uint index = system.GetTrackedDeviceIndexForControllerRole(role);
            if (index >= OpenVR.k_unMaxTrackedDeviceCount) return false;
            if (system.GetTrackedDeviceClass(index) != ETrackedDeviceClass.Controller) return false;

            VRControllerState_t state = default(VRControllerState_t);
            TrackedDevicePose_t pose = default(TrackedDevicePose_t);
            if (!system.GetControllerStateWithPose(
                    ETrackingUniverseOrigin.TrackingUniverseStanding,
                    index,
                    ref state,
                    ControllerStateSize,
                    ref pose))
            {
                return false;
            }
            if (!pose.bDeviceIsConnected || !pose.bPoseIsValid) return false;
            return TryDecode(state, out hand);
        }

        internal static bool TryDecode(VRControllerState_t state, out NativeInputHandState hand)
        {
            hand = default(NativeInputHandState);
            // An invalid stick is not evidence that the user returned it to center.
            if (float.IsNaN(state.rAxis0.x) || float.IsInfinity(state.rAxis0.x) ||
                float.IsNaN(state.rAxis0.y) || float.IsInfinity(state.rAxis0.y)) return false;
            hand.Connected = 1u;
            hand.ThumbstickX = SanitizeAxis(state.rAxis0.x, -1.0f, 1.0f);
            hand.ThumbstickY = SanitizeAxis(state.rAxis0.y, -1.0f, 1.0f);
            hand.Trigger = SanitizeAxis(state.rAxis1.x, 0.0f, 1.0f);
            hand.Grip = (state.ulButtonPressed & GripButtonMask) != 0UL
                ? 1.0f
                : SanitizeAxis(state.rAxis2.x, 0.0f, 1.0f);

            uint buttons = 0u;
            if ((state.ulButtonPressed & PrimaryButtonMask) != 0UL) buttons |= (uint)NativeInputHandButtons.Primary;
            if ((state.ulButtonPressed & SecondaryButtonMask) != 0UL) buttons |= (uint)NativeInputHandButtons.Secondary;
            if ((state.ulButtonPressed & ThumbstickClickMask) != 0UL) buttons |= (uint)NativeInputHandButtons.ThumbstickClick;
            if ((state.ulButtonPressed & MenuButtonMask) != 0UL) buttons |= (uint)NativeInputHandButtons.Menu;
            hand.Buttons = buttons;
            return true;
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
