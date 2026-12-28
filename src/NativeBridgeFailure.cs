using System;

namespace Ugevr
{
    // Only binding failures disable an optional bridge. Propagate transport
    // faults and let each owner retain its resources until shutdown succeeds.
    internal static class NativeBridgeFailure
    {
        internal static bool Unavailable(Exception error) =>
            error is DllNotFoundException || error is EntryPointNotFoundException || error is BadImageFormatException;
    }

    // A missing export disables normal work but must not prevent cleanup.
    // A successful cleanup cannot make the missing export available again.
    internal struct NativeBridgeState
    {
        readonly int unavailableStatus;
        internal readonly bool Enabled;
        internal bool Available { get; private set; }
        internal int LastStatus { get; private set; }

        internal NativeBridgeState(bool enabled, int unavailableStatus)
        {
            Enabled = Available = enabled;
            this.unavailableStatus = unavailableStatus;
            LastStatus = 0;
        }

        internal bool Record(int status)
        {
            if (Available || status != 0) LastStatus = status;
            return status == 0;
        }

        internal bool MarkUnavailable()
        {
            Available = false;
            LastStatus = unavailableStatus;
            return false;
        }
    }
}
