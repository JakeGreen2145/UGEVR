using System;
using Valve.VR;

namespace Ugevr
{
    // Zero-allocation OpenVR haptic output transport.
    public interface IOpenVrHapticsOutput
    {
        bool IsAvailable { get; }
        bool TriggerPulse(bool rightHand, ushort durationMicroseconds, float amplitude, float frequencyHz);
        bool StopPulse(bool rightHand);
    }

    // Zero-allocation OpenXR haptic output transport (backed by OpenXRActionRoute /
    // xrApplyHapticFeedback & xrStopHapticFeedback in runtime builds).
    public interface IOpenXrHapticsOutput
    {
        bool IsAvailable { get; }
        bool ApplyHapticFeedback(bool rightHand, float amplitude, long durationNs, float frequencyHz);
        bool StopHapticFeedback(bool rightHand);
    }

    // The router retries an unconfirmed stop. Always attempt both hands,
    // even if the first controller has disconnected or the driver throws.
    public abstract class NativeInputHapticsSink : INativeInputHapticsSink, IHandStop
    {
        public const float MaxFrequencyHz = 500f;
        readonly string route;

        internal NativeInputHapticsSink(string route) { this.route = route; }

        public abstract bool Available { get; }
        public ulong LeftPulses { get; private set; }
        public ulong RightPulses { get; private set; }
        public ulong StopCalls { get; private set; }
        public ulong DroppedCalls { get; private set; }

        internal abstract bool Send(bool rightHand, float amplitude, float durationSeconds, float frequencyHz);
        internal abstract bool Stop(bool rightHand);

        bool IHandStop.StopHand(bool right) { return Available && Stop(right); }

        static bool PositiveFinite(float value)
        {
            return value > 0 && !float.IsInfinity(value);
        }

        public void EmitPulse(bool rightHand, float amplitude, float durationSeconds, float frequencyHz)
        {
            float frequency = PositiveFinite(frequencyHz) ? Math.Min(frequencyHz, MaxFrequencyHz) : 0f;
            if (!Available || !PositiveFinite(amplitude) || !PositiveFinite(durationSeconds) ||
                !Send(rightHand, Math.Min(amplitude, 1f), durationSeconds, frequency))
                ++DroppedCalls;
            else if (rightHand) ++RightPulses;
            else ++LeftPulses;
        }

        public void StopAll()
        {
            if (!Available) return;
            Exception firstError = null;
            bool left = false, right = false;
            try { left = Stop(false); }
            catch (Exception error) { firstError = error; }
            try { right = Stop(true); }
            catch (Exception error) { if (firstError == null) firstError = error; }
            if (!left || !right)
            {
                ++DroppedCalls;
                throw firstError ?? new InvalidOperationException(route + " haptic stop was not confirmed for one or both hands.");
            }
            ++StopCalls;
        }
    }

    // Concrete OpenVR CVRSystem haptic pulse transport (IVRSystem::TriggerHapticPulse).
    // Fail-closed when system is null or the controller role is not tracked.
    public sealed class OpenVrSystemHapticsOutput : IOpenVrHapticsOutput
    {
        private readonly CVRSystem system;
        private readonly uint[] pulsed = { OpenVR.k_unTrackedDeviceIndexInvalid, OpenVR.k_unTrackedDeviceIndexInvalid };

        public OpenVrSystemHapticsOutput(CVRSystem vrSystem)
        {
            system = vrSystem;
        }

        public bool IsAvailable { get { return system != null; } }

        public bool TriggerPulse(bool rightHand, ushort durationMicroseconds, float amplitude, float frequencyHz)
        {
            if (system == null || durationMicroseconds == 0) return false;
            ETrackedControllerRole role = rightHand
                ? ETrackedControllerRole.RightHand
                : ETrackedControllerRole.LeftHand;
            uint deviceIndex = system.GetTrackedDeviceIndexForControllerRole(role);
            if (deviceIndex == OpenVR.k_unTrackedDeviceIndexInvalid ||
                deviceIndex >= OpenVR.k_unMaxTrackedDeviceCount)
            {
                return false;
            }
            if (!system.IsInputAvailable() || !system.IsTrackedDeviceConnected(deviceIndex) ||
                system.GetTrackedDeviceClass(deviceIndex) != ETrackedDeviceClass.Controller ||
                system.GetControllerRoleForTrackedDeviceIndex(deviceIndex) != role) return false;
            pulsed[rightHand ? 1 : 0] = deviceIndex;
            system.TriggerHapticPulse(deviceIndex, 0u, durationMicroseconds);
            return true;
        }

        public bool StopPulse(bool rightHand)
        {
            if (system == null) return false;
            ETrackedControllerRole role = rightHand
                ? ETrackedControllerRole.RightHand
                : ETrackedControllerRole.LeftHand;
            int slot = rightHand ? 1 : 0;
            uint deviceIndex = pulsed[slot];
            // Never send a cleanup pulse to a replacement controller.
            if (deviceIndex < OpenVR.k_unMaxTrackedDeviceCount &&
                system.GetTrackedDeviceIndexForControllerRole(role) == deviceIndex &&
                system.GetControllerRoleForTrackedDeviceIndex(deviceIndex) == role)
                system.TriggerHapticPulse(deviceIndex, 0u, 0);
            pulsed[slot] = OpenVR.k_unTrackedDeviceIndexInvalid;
            return true;
        }
    }

    public sealed class NativeInputOpenVrHapticsSink : NativeInputHapticsSink
    {
        public const ushort MinDurationMicroseconds = 1;
        public const ushort MaxDurationMicroseconds = 3999;
        readonly IOpenVrHapticsOutput output;

        public NativeInputOpenVrHapticsSink(CVRSystem vrSystem)
            : this(vrSystem != null ? new OpenVrSystemHapticsOutput(vrSystem) : null) { }

        public NativeInputOpenVrHapticsSink(IOpenVrHapticsOutput hapticsOutput) : base("OpenVR")
        {
            output = hapticsOutput;
        }

        public override bool Available { get { return output != null && output.IsAvailable; } }
        internal override bool Stop(bool rightHand) { return output.StopPulse(rightHand); }

        internal override bool Send(bool rightHand, float amplitude, float durationSeconds, float frequencyHz)
        {
            // IVRSystem encodes strength in the duration of a single pulse.
            double micros = Math.Round(Math.Min(MaxDurationMicroseconds, durationSeconds * 1000000.0) * amplitude);
            ushort duration = (ushort)Math.Max(MinDurationMicroseconds, Math.Min(MaxDurationMicroseconds, micros));
            return output.TriggerPulse(rightHand, duration, amplitude, frequencyHz);
        }
    }

    public sealed class NativeInputOpenXrHapticsSink : NativeInputHapticsSink
    {
        public const float MinDurationSeconds = 0.001f;
        public const float MaxDurationSeconds = 0.5f;
        public const long MinDurationNanoseconds = 1000000L;
        public const long MaxDurationNanoseconds = 500000000L;
        readonly IOpenXrHapticsOutput output;

        public NativeInputOpenXrHapticsSink(IOpenXrHapticsOutput hapticsOutput) : base("OpenXR")
        {
            output = hapticsOutput;
        }

        public override bool Available { get { return output != null && output.IsAvailable; } }
        internal override bool Stop(bool rightHand) { return output.StopHapticFeedback(rightHand); }

        internal override bool Send(bool rightHand, float amplitude, float durationSeconds, float frequencyHz)
        {
            double ns = durationSeconds * 1000000000.0;
            long duration = (long)Math.Max(MinDurationNanoseconds, Math.Min(MaxDurationNanoseconds, ns));
            return output.ApplyHapticFeedback(rightHand, amplitude, duration, frequencyHz);
        }
    }
}
