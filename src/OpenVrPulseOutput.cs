using System;
using System.Diagnostics;
using Valve.VR;

namespace Ugevr
{
    // One serialized output per runtime. Keep cooldowns across route changes.
    internal sealed class OpenVrPulseOutput
    {
        internal enum Result { Requested, InvalidPulse, Inactive, PairChanged, InputUnavailable, CoolingDown, Unconfirmed }
        readonly CVRSystem system;
        readonly Func<long> clock;
        readonly long[] next = new long[OpenVR.k_unMaxTrackedDeviceCount];
        // IVRSystem::TriggerHapticPulse requires 5 ms between calls per device and axis.
        internal static readonly long Interval = (Stopwatch.Frequency + 199) / 200;

        internal OpenVrPulseOutput(CVRSystem system) : this(system, Stopwatch.GetTimestamp) {}
        internal OpenVrPulseOutput(CVRSystem system, Func<long> clock)
        {
            this.system = system;
            this.clock = clock;
        }

        static bool Same(LegacyHandSample expected, LegacyHandSample current)
        {
            return expected.Available && current.Available && expected.Index == current.Index &&
                expected.Role == current.Role && expected.Axis0Type == current.Axis0Type &&
                expected.Identity == current.Identity;
        }

        // No queue or sustained output. The owner must gate every call on its current
        // session, focus, gameplay context and owned gamepad, including after a rebind.
        internal Result Pulse(LegacyPairSample admitted, ETrackedControllerRole hand,
                              int microseconds, Func<bool> stillOwned)
        {
            if (hand != ETrackedControllerRole.LeftHand && hand != ETrackedControllerRole.RightHand ||
                microseconds < 1 || microseconds > 3999) return Result.InvalidPulse;
            if (system == null || !admitted.Available || stillOwned == null) return Result.Inactive;
            try
            {
                if (!stillOwned()) return Result.Inactive;
                var current = OpenVrLegacyPairReader.ReadSafely(system);
                if (!current.Available || !Same(admitted.Left, current.Left) || !Same(admitted.Right, current.Right))
                    return Result.PairChanged;
                uint index = hand == ETrackedControllerRole.LeftHand ? current.Left.Index : current.Right.Index;
                if (!system.IsInputAvailable()) return Result.InputUnavailable;
                if (!stillOwned()) return Result.Inactive;
                if (clock() < next[index]) return Result.CoolingDown;
                // A failed call may have reached the driver. No immediate repeat.
                try { system.TriggerHapticPulse(index, 0, (ushort)microseconds); }
                finally { next[index] = checked(clock() + Interval); }
                return Result.Requested;
            }
            catch (Exception) { return Result.Unconfirmed; }
        }
    }
}
