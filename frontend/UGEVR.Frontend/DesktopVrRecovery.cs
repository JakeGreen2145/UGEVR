using System.Globalization;

namespace UGEVR.Frontend;

internal static class DesktopVrRecovery
{
    internal static bool TryGetCancelledRevision(IReadOnlyDictionary<string, string> view, out long revision)
    {
        revision = 0;
        if (view.GetValueOrDefault("state") != "active" ||
            view.GetValueOrDefault("owned_process") != "true" ||
            view.GetValueOrDefault("process_identity") != "matched" ||
            view.GetValueOrDefault("injector_status") != "fresh" ||
            view.GetValueOrDefault("runtime_ready") != "true" ||
            view.GetValueOrDefault("rendering_requested") != "true" ||
            !long.TryParse(view.GetValueOrDefault("last_command_revision"), NumberStyles.None,
                CultureInfo.InvariantCulture, out long last) ||
            !long.TryParse(view.GetValueOrDefault("acknowledged_revision"), NumberStyles.None,
                CultureInfo.InvariantCulture, out long acknowledged) || last <= acknowledged ||
            !long.TryParse(view.GetValueOrDefault("cancelled_revision"), NumberStyles.None,
                CultureInfo.InvariantCulture, out long cancelled) || cancelled != last)
            return false;
        revision = last;
        return true;
    }
}
