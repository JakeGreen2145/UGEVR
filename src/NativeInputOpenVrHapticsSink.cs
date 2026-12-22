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

    // Concrete OpenVR CVRSystem haptic pulse transport (IVRSystem::TriggerHapticPulse).
    // Fail-closed when system is null or the controller role is not tracked.
    public sealed class OpenVrSystemHapticsOutput : IOpenVrHapticsOutput
    {
        private readonly CVRSystem system;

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
            system.TriggerHapticPulse(deviceIndex, 0u, durationMicroseconds);
            return true;
        }

        public bool StopPulse(bool rightHand)
        {
            if (system == null) return false;
            ETrackedControllerRole role = rightHand
                ? ETrackedControllerRole.RightHand
                : ETrackedControllerRole.LeftHand;
            uint deviceIndex = system.GetTrackedDeviceIndexForControllerRole(role);
            if (deviceIndex == OpenVR.k_unTrackedDeviceIndexInvalid ||
                deviceIndex >= OpenVR.k_unMaxTrackedDeviceCount)
            {
                return false;
            }
            system.TriggerHapticPulse(deviceIndex, 0u, 0);
            return true;
        }
    }

    // Concrete, fail-closed, zero-allocation net35 INativeInputHapticsSink adapter
    // for OpenVR haptic pulses. Clamps duration to [1, 3999] microseconds, scales
    // pulse energy by clamped amplitude, and ensures StopAll() attempts both hands.
    public sealed class NativeInputOpenVrHapticsSink : INativeInputHapticsSink
    {
        public const ushort MinDurationMicroseconds = 1;
        public const ushort MaxDurationMicroseconds = 3999;
        public const float MaxFrequencyHz = 500.0f;

        private readonly IOpenVrHapticsOutput output;
        private ulong leftPulses;
        private ulong rightPulses;
        private ulong stopCalls;
        private ulong droppedCalls;

        public NativeInputOpenVrHapticsSink(CVRSystem vrSystem)
            : this(vrSystem != null ? new OpenVrSystemHapticsOutput(vrSystem) : null)
        {
        }

        public NativeInputOpenVrHapticsSink(IOpenVrHapticsOutput hapticsOutput)
        {
            output = hapticsOutput;
        }

        public bool Available { get { return output != null && output.IsAvailable; } }
        public ulong LeftPulses { get { return leftPulses; } }
        public ulong RightPulses { get { return rightPulses; } }
        public ulong StopCalls { get { return stopCalls; } }
        public ulong DroppedCalls { get { return droppedCalls; } }

        // Zero-allocation steady-state OpenVR haptic pulse dispatch.
        public void EmitPulse(bool rightHand, float amplitude, float durationSeconds, float frequencyHz)
        {
            if (output == null || !output.IsAvailable)
            {
                droppedCalls++;
                return;
            }
            if (float.IsNaN(amplitude) || float.IsInfinity(amplitude) || amplitude <= 0.0f ||
                float.IsNaN(durationSeconds) || float.IsInfinity(durationSeconds) || durationSeconds <= 0.0f)
            {
                droppedCalls++;
                return;
            }

            float clampedAmp = amplitude > 1.0f ? 1.0f : amplitude;
            double scaledMicros = (double)durationSeconds * 1000000.0 * (double)clampedAmp;
            int microsInt = scaledMicros >= (double)MaxDurationMicroseconds
                ? (int)MaxDurationMicroseconds
                : (int)Math.Round(scaledMicros);
            if (microsInt < MinDurationMicroseconds) microsInt = MinDurationMicroseconds;
            ushort clampedMicros = (ushort)microsInt;

            float clampedFreq = (float.IsNaN(frequencyHz) || float.IsInfinity(frequencyHz) || frequencyHz < 0.0f)
                ? 0.0f
                : (frequencyHz > MaxFrequencyHz ? MaxFrequencyHz : frequencyHz);

            if (output.TriggerPulse(rightHand, clampedMicros, clampedAmp, clampedFreq))
            {
                if (rightHand) rightPulses++;
                else leftPulses++;
            }
            else
            {
                droppedCalls++;
            }
        }

        // Stops both hands even if the first StopPulse call fails or throws.
        // Surfaces unconfirmed (false) stop results as an exception so
        // NativeInputHapticsRouter keeps sinkStopped == false and retries.
        public void StopAll()
        {
            if (output == null || !output.IsAvailable) return;
            Exception firstError = null;
            bool leftStopped = false;
            bool rightStopped = false;
            try
            {
                leftStopped = output.StopPulse(false);
            }
            catch (Exception ex)
            {
                firstError = ex;
            }
            try
            {
                rightStopped = output.StopPulse(true);
            }
            catch (Exception ex)
            {
                if (firstError == null) firstError = ex;
            }
            if (firstError != null)
            {
                droppedCalls++;
                throw firstError;
            }
            if (!leftStopped || !rightStopped)
            {
                droppedCalls++;
                throw new InvalidOperationException("OpenVR haptic stop was not confirmed for one or both hands.");
            }
            stopCalls++;
        }
    }
}
