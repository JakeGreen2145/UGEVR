using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    static async Task<int> ReviewProfile(string[] arguments)
    {
        var options = new Options(arguments);
        options.Allow("session-dir", "game-id", "storage-root", "session-config");
        foreach (var key in new[] { "session-dir", "storage-root", "session-config" })
            if ((key != "session-config" || options.Has(key)) && !Path.IsPathFullyQualified(options.Required(key)))
                throw new ArgumentException($"Use an absolute path for --{key}.");
        var directory = options.Required("session-dir");
        var view = await ReadStatus(directory, null);
        var revision = RequireActive(view, "Profile review");
        var target = ShowStatus(view);
        preferences.Field("Game ID", Display(options.Required("game-id")));
        var (code, text) = await Query(["profile", "preview", .. arguments]);
        var plan = FlatYaml.Parse(text);
        if (code != 0) throw new IOException(plan.GetValueOrDefault("error", "Preview failed."));
        if (plan["schema_version"] != "1" || plan["run_id"] != target.Run ||
            plan["acknowledged_revision"] != view["acknowledged_revision"])
            throw new IOException("Session changed while preparing the preview. Review again.");

        preferences.Field("Saved revisions", Display($"global {plan["global_revision"]}, personal {plan["personal_revision"]}"));
        var liveFields = new List<string>();
        var restartFields = new List<string>();
        int desiredCount = 0;
        foreach (var key in plan.Keys)
        {
            if (!key.StartsWith("desired_", StringComparison.Ordinal)) continue;
            desiredCount++;
            var field = key["desired_".Length..];
            var apply = plan[field + "_apply"];
            if (apply == "live") liveFields.Add(key);
            else if (apply == "restart") restartFields.Add(key);
        }
        if (desiredCount == 0) throw new FormatException("Empty profile plan.");
        liveFields.Sort(StringComparer.Ordinal);
        restartFields.Sort(StringComparer.Ordinal);
        void PrintGroup(string heading, List<string> group, bool isRestart)
        {
            if (group.Count == 0) return;
            Console.WriteLine(heading);
            foreach (var key in group)
            {
                var field = key["desired_".Length..];
                var current = plan["current_" + field];
                var source = plan[field + "_source"];
                var pending = plan[field + "_pending"] == "true";
                var label = ProfileFieldLabel(field);
                var saved = pending
                    ? isRestart || plan["operation_result"] == "restart_required"
                        ? "Saved for next launch" : "Saved, awaiting live apply"
                    : "Saved, matches current session";
                preferences.Field(Display(label), Display($"Current session {current} | {saved} {plan[key]} ({source})"));
            }
        }
        PrintGroup("Live (applies immediately)", liveFields, isRestart: false);
        PrintGroup("Requires game restart", restartFields, isRestart: true);

        switch (plan["operation_result"])
        {
            case "unchanged":
                Console.WriteLine("Saved settings already match. No command sent.");
                return 0;
            case "restart_required":
                Console.WriteLine("Restart required. No settings were applied. Relaunch with this profile to apply the complete plan.");
                return 4;
            case "live_pending": break;
            default: throw new FormatException("Unsupported profile plan.");
        }

        string confirmation = "APPLY " + target.Run;
        Console.WriteLine($"Type {confirmation} to apply the displayed settings once. Enter cancels.");
        if (Console.ReadLine() != confirmation)
        {
            Console.WriteLine("Cancelled. No command sent.");
            return 2;
        }
        var acknowledged = await ApplyReviewedProfile(arguments, directory, target, revision, plan["plan_sha256"]);
        if (acknowledged == null)
        {
            Console.WriteLine("Command pending. Inspect the session before another review.");
            return 4;
        }
        Console.WriteLine($"Settings acknowledged at revision {acknowledged}.");
        return 0;
    }

    internal static string ProfileFieldLabel(string field) => field switch
    {
        "runtime_preference" => "Rendering.Runtime",
        "spectator_mode" => "Rendering.Spectator",
        "suppress_redundant_desktop_render" => "Rendering.SuppressRedundantDesktopRender",
        "eye_near_clip_limit_meters" => "Rendering.EyeNearClipLimitMeters",
        "pose_completion_wait_ms" => "Rendering.PoseCompletionWaitMs",
        "render_scale" => "Rendering.RenderScale",
        _ => field.Replace('_', '.')
    };

    static async Task<string?> ApplyReviewedProfile(string[] arguments, string directory, Identity target, long revision,
        string digest)
    {
        if (!ProfileStore.ValidHash(digest)) throw new IOException("Invalid profile plan. Review again.");
        if (RequireActive(await ReadStatus(directory, target), "Apply") != revision)
            throw new IOException("Command revision changed. Review again.");
        var (exit, output) = await Query(25, ["profile", "apply", .. arguments, "--expected-plan", digest, "--timeout-seconds", "5"]);
        var receipt = FlatYaml.Parse(output);
        if (receipt.TryGetValue("error", out var error)) throw new IOException(error);
        if (Identify(receipt) != target) throw new IOException("Session identity changed during apply.");
        if (exit == 4) return null;
        if (exit != 0 || receipt["operation_result"] != "acknowledged" || receipt["applied_plan_sha256"] != digest ||
            receipt["requested_revision"] != receipt["acknowledged_revision"] ||
            RequireActive(receipt, "Apply") <= revision)
            throw new IOException("Missing matching acknowledgement. Inspect the session before another review.");
        return receipt["acknowledged_revision"];
    }
}
