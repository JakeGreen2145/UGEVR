#if WINDOWS
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal sealed class DesktopSavedPlan : TextBox
{
    string? reviewedRun, reviewedRevision;
    (long Global, long Personal) reviewedSaved;

    internal DesktopSavedPlan()
    {
        Dock = DockStyle.Top;
        Height = 155;
        Multiline = true;
        ReadOnly = true;
        ScrollBars = ScrollBars.Vertical;
        AccessibleName = "Saved profile plan";
        DesktopTheme.Style(this);
    }

    internal static bool Confirm(Form owner, string executable, string changes)
    {
        using var prompt = new Form
        {
            Text = "Apply saved changes to this session", Font = owner.Font, StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(12)
        };
        DesktopTheme.Apply(prompt);
        var content = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        content.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(520, 0), UseMnemonic = false,
            Text = $"Apply these saved changes to {executable} now?\n\n{changes}\n\nUnsaved edits are excluded." });
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        var cancel = new Button { AutoSize = true, Text = "Cancel", DialogResult = DialogResult.Cancel };
        actions.Controls.Add(cancel);
        var apply = new Button { AutoSize = true, Text = "Apply live", DialogResult = DialogResult.OK };
        DesktopTheme.Style(cancel);
        DesktopTheme.Style(apply, primary: true);
        actions.Controls.Add(apply);
        content.Controls.Add(actions);
        prompt.Controls.Add(content);
        prompt.CancelButton = cancel;
        prompt.Shown += (_, _) => cancel.Focus();
        return prompt.ShowDialog(owner) == DialogResult.OK;
    }

    internal bool ShowResult(IReadOnlyDictionary<string, string> plan, IReadOnlyDictionary<string, string> view,
        ProfileResolution saved, DateTime now, Func<string, bool>? confirmApply = null)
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
            ShowMessage("The saved plan or session changed. Review again.");
            return false;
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
            ShowMessage("The controller did not return a supported saved plan result.");
            return false;
        }
        reviewedRun = run;
        reviewedRevision = revision;
        reviewedSaved = (saved.GlobalRevision, saved.PersonalRevision);
        var lines = new List<string> { summary };
        foreach (var requirement in new[] { "live", "restart" })
        {
            var fields = plan.Keys.Where(key => key.StartsWith("desired_", StringComparison.Ordinal))
                .Select(key => key["desired_".Length..])
                .Where(field => Get(field + "_apply") == requirement && Get(field + "_pending") == "true")
                .OrderBy(field => field, StringComparer.Ordinal).ToArray();
            if (fields.Length == 0) continue;
            lines.Add("");
            lines.Add(requirement == "live" ? "Live (requires runtime acknowledgment)" : "Requires game restart");
            string savedState = requirement == "restart" || Get("operation_result") == "restart_required"
                ? "Saved for next launch" : "Saved for live apply";
            foreach (string field in fields)
                lines.Add($"{Program.ProfileFieldLabel(field)} | Current session {Get("current_" + field)} | {savedState} {Get("desired_" + field)}");
        }
        Lines = lines.ToArray();
        InvalidateIfChanged(view, now, () => saved);
        // A modal prompt still pumps refresh events, which may invalidate this review.
        return reviewedRun != null && Get("operation_result") == "live_pending" &&
            confirmApply != null && confirmApply(LiveChanges(plan)) && reviewedRun == run;
    }

    static string LiveChanges(IReadOnlyDictionary<string, string> preview)
    {
        var changes = new List<string>();
        var restart = new List<string>();
        foreach (var key in preview.Keys)
        {
            if (!key.StartsWith("desired_", StringComparison.Ordinal)) continue;
            var field = key["desired_".Length..];
            var current = preview.GetValueOrDefault("current_" + field);
            if (current == null || preview.GetValueOrDefault(field + "_pending") != (preview[key] == current ? "false" : "true"))
                throw new IOException("The plan has inconsistent changes. Review again.");
        }
        foreach (var (key, pending) in preview)
        {
            if (!key.EndsWith("_pending", StringComparison.Ordinal) || pending == "false") continue;
            var field = key[..^"_pending".Length];
            if (pending == "true" && preview.GetValueOrDefault(field + "_apply") == "restart")
            {
                if (!ProfileModel.Settings.ContainsKey(Program.ProfileFieldLabel(field)) ||
                    !preview.ContainsKey("desired_" + field))
                    throw new IOException("Incomplete restart change. Review again.");
                restart.Add(Program.ProfileFieldLabel(field));
                continue;
            }
            var label = field switch
            {
                "Tracking_UnitsPerMeter" => "Game units per meter",
                "Tracking_RetainGamePitchAndRoll" => "Keep game pitch and roll",
                "Tracking_CameraSlot" => "Camera slot",
                _ when ProfileModel.Settings.ContainsKey(Program.ProfileFieldLabel(field)) &&
                    ProfileHotReload.ClassifyProfileSetting(Program.ProfileFieldLabel(field)) is
                        HotReloadTier.ComponentReload or HotReloadTier.VrReinit => Program.ProfileFieldLabel(field),
                _ => throw new IOException("The plan includes a change that cannot be applied live.")
            };
            if (pending != "true" || preview.GetValueOrDefault(field + "_apply") != "live" ||
                preview.GetValueOrDefault("current_" + field) is not { Length: > 0 } current ||
                preview.GetValueOrDefault("desired_" + field) is not { Length: > 0 } desired ||
                current.Any(char.IsControl) || desired.Any(char.IsControl))
                throw new IOException("Incomplete live change. Review again.");
            changes.Add($"{label}: {current} → {desired}");
        }
        if (changes.Count == 0) throw new IOException("The plan did not identify any live changes.");
        if (restart.Count > 0)
            changes.Add("Saved for next launch (excluded from live apply): " + string.Join(", ", restart));
        return string.Join(Environment.NewLine, changes);
    }

    internal void InvalidateIfChanged(IReadOnlyDictionary<string, string>? current, DateTime now,
        Func<ProfileResolution> readSaved)
    {
        if (reviewedRun == null) return;
        string? Get(string key) => current?.GetValueOrDefault(key);
        if (current == null || Get("run_id") != reviewedRun || reviewedRevision == null ||
            Get("last_command_revision") != reviewedRevision || !new SessionStatus(current).CanChange(reviewedRevision) ||
            !long.TryParse(Get("injector_sample_utc_ticks"), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
            ticks <= 0 || ticks > now.Ticks || now.Ticks - ticks > TimeSpan.FromSeconds(10).Ticks)
        {
            ShowMessage("The session changed or its evidence expired. Review the saved plan again.");
            return;
        }

        try
        {
            var saved = readSaved();
            if (reviewedSaved != (saved.GlobalRevision, saved.PersonalRevision))
                ShowMessage("Saved settings changed. Reopen the editor and review the saved plan again.");
        }
        catch (Exception error) when (Program.DesktopLibrary.IsLibraryError(error))
        {
            ShowMessage("Could not verify the saved revisions. Review the saved plan again.");
        }
    }

    internal async Task ApplyConfirmed(Func<Task<string?>> apply, bool restartPending)
    {
        ShowMessage("Waiting for the game to acknowledge live changes…");
        string? acknowledged;
        try { acknowledged = await apply(); }
        catch (KeyNotFoundException)
        {
            // A failed apply may return a plan without a complete process identity.
            // Never infer partial success or retry a command without a new preview.
            acknowledged = null;
        }
        if (IsDisposed) return;
        ShowMessage(acknowledged == null
            ? "Live changes unconfirmed. Check session status and review the saved plan again."
            : $"Injector acknowledged live changes at revision {acknowledged}." +
                (restartPending ? " Restart changes remain saved for next launch." : ""));
    }

    internal void ShowMessage(string message)
    {
        reviewedRun = reviewedRevision = null;
        Text = message;
    }
}
#endif
