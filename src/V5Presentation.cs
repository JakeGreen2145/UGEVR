using UnityEngine;

namespace Ugevr
{
    internal static class V5Presentation
    {
        // A pending fence keeps pacing but never buys a second desktop skip.
        // A reset, detached binding or no-render prediction leaves no pair in flight.
        internal static void AfterTick(RuntimePacing pacing, DesktopRenderSuppression desktop,
            bool retired, bool submitting, Camera source, long selection, ulong generation, Camera selected)
        {
            if (!submitting)
            {
                pacing?.Suspend();
                return;
            }
            if (!retired) return;
            pacing?.OnValidPose();
            if (desktop == null || !CameraLifetime.DesktopCandidate(source)) return;
            desktop.AfterPair(source, selection, generation);
            desktop.BeforeDesktop(selected, false);
        }
    }
}
