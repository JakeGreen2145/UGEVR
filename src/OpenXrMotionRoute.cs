using System;
using System.Runtime.InteropServices;

namespace Ugevr
{
    // Full-pair production action route. The script-only route retains its
    // probe loader check and software recipient. Never load OpenVR for OpenXR.
    internal sealed class OpenXrMotionRoute : IOpenXrHapticsOutput, INativeInputAbiTransport
    {
        const string DllName = "UGEVR.OpenXR.dll";
        [DllImport(DllName)] static extern int UgevrXr11EnableMotion(IntPtr token, int haptics);
        [DllImport(DllName)] static extern int UgevrXr11Haptic(IntPtr token, uint hand,
            float amplitude, long duration, float frequency, long displayTime);

        readonly IntPtr token;
        readonly bool output;
        internal readonly OpenXrSixDofPoseAdapter Poses = new OpenXrSixDofPoseAdapter();
        long time;
        uint profile;
        ulong epoch, generation;

        internal OpenXrMotionRoute(IntPtr token, bool haptics)
        {
            if (Marshal.SizeOf(typeof(ActionPair)) != 184 || UgevrXr11EnableMotion(token, haptics ? 1 : 0) != 1)
                throw new InvalidOperationException("Live OpenXR actions unavailable.");
            this.token = token;
            output = haptics;
            Poses.SetAvailable(true);
        }

        internal bool Read(OpenXRStereo stereo, bool grips, out ActionPair pair, out bool changed)
        {
            var id = stereo.Id;
            ulong next;
            changed = false;
            if (OpenXRActionRoute.UgevrXr11ReadActions(token, ref id, out pair, out next) != 1 ||
                pair.Generation != id.Generation || pair.Number != id.Number || pair.DisplayTime != id.DisplayTime ||
                pair.DisplayTime <= time || (pair.Profile != 1 && pair.Profile != 2))
            {
                Poses.Clear();
                return false;
            }
            changed = profile != pair.Profile || generation != pair.Generation || epoch != next;
            profile = pair.Profile;
            generation = pair.Generation;
            epoch = next;
            time = pair.DisplayTime;
            var head = MotionInput.Hand(stereo.Head);
            head.Position.Z = -head.Position.Z;
            head.Rotation.X = -head.Rotation.X;
            head.Rotation.Y = -head.Rotation.Y;
            head.TimestampNs = (ulong)time;
            var left = Hand(grips ? pair.Left.Grip : pair.Left.Aim);
            var right = Hand(grips ? pair.Right.Grip : pair.Right.Aim);
            Poses.UpdatePoses((ulong)time, ref head, ref left, ref right);
            return true;
        }

        NativeInputHandPose Hand(ActionPose pose)
        {
            return new NativeInputHandPose {
                PoseValid = true, IsTracked = true, TimestampNs = (ulong)time,
                Position = new NativeInputVec3(pose.X, pose.Y, pose.Z),
                Rotation = new NativeInputQuat(pose.Qx, pose.Qy, pose.Qz, pose.Qw)
            };
        }

        public bool IsAvailable { get { return output; } }
        public bool ApplyHapticFeedback(bool right, float amplitude, long duration, float frequency)
        {
            return output && UgevrXr11Haptic(token, right ? 1u : 0u, amplitude, duration, frequency, time) == 1;
        }
        public bool StopHapticFeedback(bool right)
        {
            return output && UgevrXr11Haptic(token, right ? 1u : 0u, 0, 0, 0, time) == 1;
        }

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int UgevrInput_SetRoutingProfile(uint abiVersion, uint profile);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int UgevrInput_SetSixDofOwnership(ref NativeInputSixDofOwnership ownership);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int UgevrInput_UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int UgevrInput_BeginUnityFrame(uint abiVersion, float deltaSeconds);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int UgevrInput_ReadDiagnostics(ref NativeInputDiagnostics diagnostics);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void UgevrInput_Reset();

        public int SetRoutingProfile(uint abiVersion, uint profile) { return UgevrInput_SetRoutingProfile(abiVersion, profile); }
        public int SetSixDofOwnership(ref NativeInputSixDofOwnership ownership) { return UgevrInput_SetSixDofOwnership(ref ownership); }
        public int UpdateVrControllers(ref NativeInputControllerPair state, float deltaSeconds) { return UgevrInput_UpdateVrControllers(ref state, deltaSeconds); }
        public int BeginUnityFrame(uint abiVersion, float deltaSeconds) { return UgevrInput_BeginUnityFrame(abiVersion, deltaSeconds); }
        public int ReadDiagnostics(ref NativeInputDiagnostics diagnostics) { return UgevrInput_ReadDiagnostics(ref diagnostics); }
        public void Reset() { UgevrInput_Reset(); }
    }
}
