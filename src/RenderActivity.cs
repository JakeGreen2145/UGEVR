using System;

namespace Ugevr
{
    internal sealed class ScreenUiChangedException : InvalidOperationException
    {
        internal ScreenUiChangedException() : base("Screen UI changed during stereo rendering.") {}
    }

    // A restored, discarded panel pair may delay the next submit. Only a
    // successful submit can start or extend the input continuity interval.
    internal sealed class RenderActivity
    {
        const double RetrySeconds = 0.25;
        const double CameraSettleSeconds = 2;
        double lastSubmit, cameraSince;
        int submittedCamera;
        bool retrying;
        public bool Active { get; private set; }

        public void Submitted(double now, int cameraId = 0)
        {
            if (!Active || cameraId != submittedCamera || !(now >= lastSubmit && now - lastSubmit < RetrySeconds))
                cameraSince = now;
            submittedCamera = cameraId;
            lastSubmit = now;
            retrying = false;
            Active = true;
        }

        // A selected camera can already refer to a new scene while its
        // first stereo pair is still waiting for acknowledgement.
        public bool CameraReady(int cameraId, double now)
        {
            return Active && cameraId != 0 && cameraId == submittedCamera &&
                now >= lastSubmit && now - lastSubmit < RetrySeconds &&
                lastSubmit - cameraSince >= CameraSettleSeconds;
        }

        public void CameraChanged()
        {
            // Existing feeds may span a live camera switch. Even a recycled
            // instance ID must earn a new interval of acknowledged pairs.
            submittedCamera = 0;
        }

        public void SkipPanelPair()
        {
            retrying |= Active;
            Active = false;
        }

        public void Interrupt()
        {
            retrying = false;
            Active = false;
        }

        public bool AllowsInput(bool started, double now)
        {
            double age = now - lastSubmit;
            return Active || (started && retrying && age >= 0 && age < RetrySeconds);
        }
    }
}
