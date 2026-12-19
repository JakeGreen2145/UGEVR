using System;
using Valve.VR;

namespace Ugevr
{
    // Explicit lossy policy for RMBL only. Legacy pulses cannot reproduce a waveform.
    internal sealed class OpenVrLegacyFeedback : IOwnedFeedbackOutput
    {
        readonly OpenVrPulseOutput runtime;
        readonly LegacyPairSample admitted;
        readonly Func<bool> stillOwned;
        internal OpenVrPulseOutput.Result? Left { get; private set; }
        internal OpenVrPulseOutput.Result? Right { get; private set; }

        internal OpenVrLegacyFeedback(OpenVrPulseOutput runtime, LegacyPairSample admitted, Func<bool> stillOwned)
        {
            if (runtime == null) throw new ArgumentNullException("runtime");
            this.runtime = runtime;
            this.admitted = admitted;
            this.stillOwned = stillOwned;
        }

        public bool Pulse(FeedbackHand hand, float intensity, int frequencyHz, int milliseconds)
        {
            if (hand != FeedbackHand.Left && hand != FeedbackHand.Right) return false;
            bool left = hand == FeedbackHand.Left;
            var result = OpenVrPulseOutput.Result.InvalidPulse;
            if (intensity > 0 && intensity <= 1 && milliseconds == 100 && frequencyHz == (left ? 80 : 160))
            {
                int width = Math.Max(1, (int)Math.Round(intensity * 3999.0));
                result = runtime.Pulse(admitted, left ? ETrackedControllerRole.LeftHand :
                    ETrackedControllerRole.RightHand, width, stillOwned);
            }
            if (left) Left = result;
            else Right = result;
            return result == OpenVrPulseOutput.Result.Requested;
        }

        // No refresh or queued work. Runtime translation can change the duration of an in-flight pulse.
        public bool Stop(FeedbackHand hand)
        {
            return hand == FeedbackHand.Left || hand == FeedbackHand.Right;
        }
    }
}
