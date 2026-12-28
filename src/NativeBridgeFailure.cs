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
}
