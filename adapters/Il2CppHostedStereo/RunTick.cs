using System;

namespace Ugevr;

internal sealed partial class StereoRun
{
    internal bool Tick()
    {
        if (busy || blocked || Environment.CurrentManagedThreadId != thread) return false;
        busy = true;
        try
        {
#if CHART_RECEIVER
            // Seal before Start or Pump, even if the queued pair never completes.
            // Only a lease that reached the barrier can use the normal detach oracle.
            if (!stopping && Detach && !AtBarrier)
            {
                stopping = cancelled = true;
                report("cancelled=before_barrier owner=" + (owner == null ? "none" : "bound"));
            }
#endif
            if (!stopping)
            {
                try { Advance(); }
                catch (Exception error) { Fail(error.ToString()); }
                return false;
            }
            if (owner != null)
            {
                if (!owner.TryDrain())
                {
                    Check(++drains < 120, "drain timeout");
                    return false;
                }
                Check(owner.Read(out var s), "missing final status");
                Finish(s, ReleaseBootstrap, VerifyPairResult);
            }
            else ReleaseBootstrap();
#if CHART_RECEIVER
            if (cancelled)
            {
                if (owner != null) VerifyDesktop();
                Check(GetModuleHandleW("openvr_api.dll") == IntPtr.Zero, "OpenVR conflict");
                report("cancelled=drained openvr=absent");
                return true;
            }
#endif
            if (!failed) report($"restored=yes drained=yes openvr=absent passes={passes}");
            return true;
        }
        catch (Exception error)
        {
            blocked = true;
            report("cleanup_failed=" + error);
            return false;
        }
        finally { busy = false; }
    }
}
