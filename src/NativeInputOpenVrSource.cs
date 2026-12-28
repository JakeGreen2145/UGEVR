using System.Diagnostics;
using System.Text;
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

        readonly CVRSystem system;
        readonly TrackedDevicePose_t[] poses;
        readonly OpenVrSixDofPoseAdapter adapter;
        bool rolesPrepared;
        internal uint LeftIndex { get; private set; } = OpenVR.k_unTrackedDeviceIndexInvalid;
        internal uint RightIndex { get; private set; } = OpenVR.k_unTrackedDeviceIndexInvalid;

        internal OpenVrNativeInputControllerSource(CVRSystem system, TrackedDevicePose_t[] poses, OpenVrSixDofPoseAdapter adapter)
        {
            this.system = system;
            this.poses = poses;
            this.adapter = adapter;
        }

        internal string DetectProfile()
        {
            uint index = system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand);
            if (index == OpenVR.k_unTrackedDeviceIndexInvalid) return null;
            var err = ETrackedPropertyError.TrackedProp_Success;
            var sb = new StringBuilder(128);
            uint len = system.GetStringTrackedDeviceProperty(
                index,
                ETrackedDeviceProperty.Prop_ControllerType_String,
                sb,
                (uint)sb.Capacity,
                ref err);
            if (err != ETrackedPropertyError.TrackedProp_Success || len <= 1u) return null;
            return sb.ToString();
        }

        // Resolve once before the tick so a role change can suspend motion and
        // retire feedback before the host accepts input from the new devices.
        internal bool ResolveRoles()
        {
            uint left = system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.LeftHand);
            uint right = system.GetTrackedDeviceIndexForControllerRole(ETrackedControllerRole.RightHand);
            bool changed = left != LeftIndex || right != RightIndex;
            LeftIndex = left;
            RightIndex = right;
            rolesPrepared = true;
            return changed;
        }

        public bool TrySampleControllers(ref NativeInputControllerPair pair)
            => Sample((ulong)(Stopwatch.GetTimestamp() * TicksToNanoseconds), ref pair);

        internal bool Sample(ulong time, ref NativeInputControllerPair pair)
        {
            // Only motion preflights the mapping. Normal input resolves it inside
            // the host's fault boundary, and never reuses a previous tick.
            if (!rolesPrepared) ResolveRoles();
            rolesPrepared = false;
            NativeInputHandState left = default, right = default;
            if (LeftIndex != RightIndex)
            {
                left = SampleHand(system, LeftIndex, ETrackedControllerRole.LeftHand);
                right = SampleHand(system, RightIndex, ETrackedControllerRole.RightHand);
                // Roles can change between sequential polls. Retire just the affected hand.
                if (left.Connected != 0 && !OpenVrController.RoleContext(system, ETrackedControllerRole.LeftHand, LeftIndex)) left = default;
                if (right.Connected != 0 && !OpenVrController.RoleContext(system, ETrackedControllerRole.RightHand, RightIndex)) right = default;
            }
            adapter?.UpdateFromTrackedPoses(poses,
                left.Connected != 0 ? LeftIndex : OpenVR.k_unTrackedDeviceIndexInvalid,
                right.Connected != 0 ? RightIndex : OpenVR.k_unTrackedDeviceIndexInvalid, time);
            return pair.Publish(time, left, right);
        }

        private static NativeInputHandState SampleHand(CVRSystem system, uint index, ETrackedControllerRole role)
        {
            if (index == OpenVR.k_unTrackedDeviceIndex_Hmd || !OpenVrController.IsController(system, index, role) ||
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
