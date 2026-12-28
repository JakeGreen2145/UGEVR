using System;

namespace Ugevr
{
    // Single-owner host state. Faults stop polling but still permit shutdown.
    // Native calls and lease disposal can reenter shutdown on the same thread.
    internal struct GpuFeatureLifetime
    {
        enum Phase { Active, Faulted, Stopping, Draining, Stopped }
        Phase phase;

        internal bool Active => phase == Phase.Active;
        internal bool Draining => phase == Phase.Draining || phase == Phase.Stopping;
        internal bool Stopped => phase == Phase.Stopped;

        // Diagnostics must never strand an owner between native acquisition
        // and returning the host to the caller, or interrupt a drain retry.
        internal static void SafeLog(Action<string> logger, string message)
        {
            if (logger == null || string.IsNullOrEmpty(message)) return;
            try { logger(message); }
            catch { }
        }

        internal bool Fault()
        {
            if (!Active) return false;
            phase = Phase.Faulted;
            return true;
        }

        internal bool BeginShutdown()
        {
            if (Stopped || phase == Phase.Stopping) return false;
            phase = Phase.Stopping;
            return true;
        }

        internal void ResumeAfterRebind() => phase = Phase.Active;

        internal void FinishShutdown(bool released)
        {
            phase = released ? Phase.Stopped : Phase.Draining;
        }
    }
}
