using System;

namespace Ugevr
{
    // Zero-allocation OpenXR haptic output transport (backed by OpenXRActionRoute /
    // xrApplyHapticFeedback & xrStopHapticFeedback in runtime builds).
    public interface IOpenXrHapticsOutput
    {
        bool IsAvailable { get; }
        bool ApplyHapticFeedback(bool rightHand, float amplitude, long durationNs, float frequencyHz);
        bool StopHapticFeedback(bool rightHand);
    }

    // Concrete, fail-closed, zero-allocation net35 INativeInputHapticsSink adapter
    // for OpenXR haptic feedback. Clamps amplitude, duration, and frequency to safe
    // OpenXR ranges and ensures StopAll() attempts both hands.
    public sealed class NativeInputOpenXrHapticsSink : INativeInputHapticsSink
    {
        public const float MinDurationSeconds = 0.001f;
        public const float MaxDurationSeconds = 0.5f;
        public const long MinDurationNanoseconds = 1000000L;
        public const long MaxDurationNanoseconds = 500000000L;
        public const float MaxFrequencyHz = 500.0f;

        private readonly IOpenXrHapticsOutput output;
        private ulong leftPulses;
        private ulong rightPulses;
        private ulong stopCalls;
        private ulong droppedCalls;

        public NativeInputOpenXrHapticsSink(IOpenXrHapticsOutput hapticsOutput)
        {
            output = hapticsOutput;
        }

        public bool Available { get { return output != null && output.IsAvailable; } }
        public ulong LeftPulses { get { return leftPulses; } }
        public ulong RightPulses { get { return rightPulses; } }
        public ulong StopCalls { get { return stopCalls; } }
        public ulong DroppedCalls { get { return droppedCalls; } }

        // Zero-allocation steady-state OpenXR haptic pulse dispatch.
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
            float clampedDurSec = durationSeconds < MinDurationSeconds
                ? MinDurationSeconds
                : (durationSeconds > MaxDurationSeconds ? MaxDurationSeconds : durationSeconds);
            long durationNs = (long)(clampedDurSec * 1000000000.0);
            if (durationNs < MinDurationNanoseconds) durationNs = MinDurationNanoseconds;
            if (durationNs > MaxDurationNanoseconds) durationNs = MaxDurationNanoseconds;

            float clampedFreq = (float.IsNaN(frequencyHz) || float.IsInfinity(frequencyHz) || frequencyHz < 0.0f)
                ? 0.0f
                : (frequencyHz > MaxFrequencyHz ? MaxFrequencyHz : frequencyHz);

            if (output.ApplyHapticFeedback(rightHand, clampedAmp, durationNs, clampedFreq))
            {
                if (rightHand) rightPulses++;
                else leftPulses++;
            }
            else
            {
                droppedCalls++;
            }
        }

        // Stops both hands even if the first StopHapticFeedback call fails or throws.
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
                leftStopped = output.StopHapticFeedback(false);
            }
            catch (Exception ex)
            {
                firstError = ex;
            }
            try
            {
                rightStopped = output.StopHapticFeedback(true);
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
                throw new InvalidOperationException("OpenXR haptic stop was not confirmed for one or both hands.");
            }
            stopCalls++;
        }
    }
}
