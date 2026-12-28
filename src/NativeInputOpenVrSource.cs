using System.Diagnostics;
using Valve.VR;

namespace Ugevr
{
    // Zero-allocation OpenVR controller sampler for NativeInputRuntimeHost.
    internal sealed class OpenVrNativeInputControllerSource : INativeInputControllerSource
    {
        private static readonly double TicksToNanoseconds = 1000000000.0 / (double)Stopwatch.Frequency;

        private const ulong PrimaryButtonMask = 1UL << (int)EVRButtonId.k_EButton_A;
        private const ulong SecondaryButtonMask = 1UL << (int)EVRButtonId.k_EButton_ApplicationMenu;
        private const ulong ThumbstickClickMask = 1UL << (int)EVRButtonId.k_EButton_SteamVR_Touchpad;
        private const ulong MenuButtonMask = 1UL << (int)EVRButtonId.k_EButton_System;
        private const ulong GripButtonMask = 1UL << (int)EVRButtonId.k_EButton_Grip;

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
        {
            return Sample(OpenVR.System, (ulong)(Stopwatch.GetTimestamp() * TicksToNanoseconds), ref pair);
        }

        internal static bool Sample(CVRSystem system, ulong time, ref NativeInputControllerPair pair)
        {
            NativeInputHandState left = default, right = default;
            if (system != null)
            {
                uint leftIndex = system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.LeftHand);
                uint rightIndex = system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand);
                if (leftIndex != rightIndex)
                {
                    left = SampleHand(system, leftIndex, ETrackedControllerRole.LeftHand);
                    right = SampleHand(system, rightIndex, ETrackedControllerRole.RightHand);
                    // Roles can change between sequential polls. Retire just the affected hand.
                    if (left.Connected != 0 && !OpenVrController.RoleContext(system, ETrackedControllerRole.LeftHand, leftIndex)) left = default;
                    if (right.Connected != 0 && !OpenVrController.RoleContext(system, ETrackedControllerRole.RightHand, rightIndex)) right = default;
                }
            }
            return pair.Publish(time, left, right);
        }

        private static NativeInputHandState SampleHand(CVRSystem system, uint index, ETrackedControllerRole role)
        {
            if (!OpenVrController.IsController(system, index, role) ||
                OpenVrController.ReadJoint(system, index, out var state, out _) != null) return default;
            TryDecode(state, out var hand);
            return hand;
        }

        internal static bool TryDecode(VRControllerState_t state, out NativeInputHandState hand)
        {
            hand = default(NativeInputHandState);
            // An invalid stick is not evidence that the user returned it to center.
            if (float.IsNaN(state.rAxis0.x) || float.IsInfinity(state.rAxis0.x) ||
                float.IsNaN(state.rAxis0.y) || float.IsInfinity(state.rAxis0.y)) return false;
            uint buttons = 0u;
            if ((state.ulButtonPressed & PrimaryButtonMask) != 0UL) buttons |= (uint)NativeInputHandButtons.Primary;
            if ((state.ulButtonPressed & SecondaryButtonMask) != 0UL) buttons |= (uint)NativeInputHandButtons.Secondary;
            if ((state.ulButtonPressed & ThumbstickClickMask) != 0UL) buttons |= (uint)NativeInputHandButtons.ThumbstickClick;
            if ((state.ulButtonPressed & MenuButtonMask) != 0UL) buttons |= (uint)NativeInputHandButtons.Menu;
            float grip = (state.ulButtonPressed & GripButtonMask) != 0UL ? 1f : state.rAxis2.x;
            hand = NativeInputHandState.FromConnectedHand(state.rAxis0.x, state.rAxis0.y, state.rAxis1.x, grip, buttons);
            return true;
        }
    }
}
