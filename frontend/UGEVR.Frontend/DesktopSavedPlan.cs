#if WINDOWS
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal sealed class DesktopSavedPlan : Label
{
    string? reviewedRun, reviewedRevision;
    (long Global, long Personal) reviewedSaved;

    internal DesktopSavedPlan()
    {
        Dock = DockStyle.Top;
        AutoSize = true;
        MaximumSize = new Size(550, 0);
        Padding = new Padding(4);
        AccessibleName = "Saved profile plan";
    }

    internal void ShowResult(IReadOnlyDictionary<string, string> plan, IReadOnlyDictionary<string, string> view,
        ProfileResolution saved, DateTime now)
    {
        string? Get(string key) => plan.GetValueOrDefault(key);
        string? run = Get("run_id"), revision = Get("acknowledged_revision");
        if (Get("schema_version") != "1" || !Guid.TryParseExact(run, "D", out var id) || id == Guid.Empty ||
            run != view.GetValueOrDefault("run_id") ||
            !long.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
            revision != view.GetValueOrDefault("acknowledged_revision") ||
            Get("global_revision") != saved.GlobalRevision.ToString(CultureInfo.InvariantCulture) ||
            Get("personal_revision") != saved.PersonalRevision.ToString(CultureInfo.InvariantCulture) ||
            Get("plan_sha256") is not { } digest || !ProfileStore.ValidHash(digest))
        {
            ShowUnavailable("The saved plan or session changed. Review again.");
            return;
        }

        string? summary = Get("operation_result") switch
        {
            "restart_required" => "The whole saved plan requires a game restart, including any live-capable changes. This review sent no command.",
            "live_pending" => "Saved changes can be applied live with separate approval. This review sent no command.",
            "unchanged" => "The saved plan matched the session at review.",
            _ => null
        };
        if (summary == null)
        {
            ShowUnavailable("The controller did not return a supported saved plan result.");
            return;
        }
        reviewedRun = run;
        reviewedRevision = revision;
        reviewedSaved = (saved.GlobalRevision, saved.PersonalRevision);
        Text = summary;
        InvalidateIfChanged(view, now, () => saved);
    }

    internal void InvalidateIfChanged(IReadOnlyDictionary<string, string>? current, DateTime now,
        Func<ProfileResolution> readSaved)
    {
        if (reviewedRun == null) return;
        string? Get(string key) => current?.GetValueOrDefault(key);
        if (Get("run_id") != reviewedRun || Get("state") != "active" ||
            Get("acknowledged_revision") != reviewedRevision || Get("last_command_revision") != reviewedRevision ||
            Get("injector_status") != "fresh" || Get("rendering_active") != "true" ||
            !long.TryParse(Get("injector_sample_utc_ticks"), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
            ticks <= 0 || ticks > now.Ticks || now.Ticks - ticks > TimeSpan.FromSeconds(10).Ticks)
        {
            ShowUnavailable("The session changed or its evidence expired. Review the saved plan again.");
            return;
        }

        try
        {
            var saved = readSaved();
            if (reviewedSaved != (saved.GlobalRevision, saved.PersonalRevision))
                ShowUnavailable("Saved settings changed. Reopen the editor and review the saved plan again.");
        }
        catch (Exception error) when (Program.DesktopLibrary.IsLibraryError(error))
        {
            ShowUnavailable("Could not verify the saved revisions. Review the saved plan again.");
        }
    }

    internal void ShowUnavailable(string message)
    {
        reviewedRun = reviewedRevision = null;
        Text = message;
    }
}
#endif
