namespace Valve.VR
{
    internal enum EVREye { Eye_Left, Eye_Right }
    internal enum ETrackingResult { Running_OK }
    internal enum ETrackingUniverseOrigin { TrackingUniverseStanding }

    internal struct HmdMatrix34_t
    {
        public float m0, m1, m2, m3, m4, m5, m6, m7, m8, m9, m10, m11;
    }

    // Managed fixture only. No OpenVR binding or native runtime.
    internal sealed class CVRSystem
    {
        public bool IsInputAvailable() => true;
        public ETrackingUniverseOrigin GetTrackingSpace() => ETrackingUniverseOrigin.TrackingUniverseStanding;

        public void GetProjectionRaw(EVREye eye, ref float left, ref float right, ref float top, ref float bottom)
        {
            left = eye == EVREye.Eye_Left ? -1.2f : -.8f;
            right = left + 2;
            top = -1;
            bottom = 1;
        }

        public HmdMatrix34_t GetEyeToHeadTransform(EVREye eye)
        {
            return new HmdMatrix34_t {
                m0 = 1, m5 = 1, m10 = 1, m3 = eye == EVREye.Eye_Left ? -.032f : .032f,
                m1 = 0, m2 = 0, m4 = 0, m6 = 0, m7 = 0, m8 = 0, m9 = 0, m11 = 0
            };
        }
    }
}
