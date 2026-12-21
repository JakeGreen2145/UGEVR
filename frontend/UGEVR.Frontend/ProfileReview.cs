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
        var fields = plan.Keys.Where(k => k.StartsWith("desired_", StringComparison.Ordinal)).Order().ToArray();
        if (fields.Length == 0) throw new FormatException("Empty profile plan.");
        foreach (var requirement in new[] { ApplyRequirement.Live, ApplyRequirement.Restart })
        {
            var apply = requirement.ToString().ToLowerInvariant();
            var group = fields.Where(key => plan[key["desired_".Length..] + "_apply"] == apply).ToArray();
            if (group.Length == 0) continue;
            Console.WriteLine(requirement == ApplyRequirement.Live ? "Live" : "Requires game restart");
            foreach (var key in group)
            {
                var field = key["desired_".Length..];
                var current = plan["current_" + field];
                var source = plan[field + "_source"];
                var pending = plan[field + "_pending"] == "true";
                var label = field switch
                {
                    "spectator_mode" => "Rendering.Spectator",
                    "eye_near_clip_limit_meters" => "Rendering.EyeNearClipLimitMeters",
                    "pose_completion_wait_ms" => "Rendering.PoseCompletionWaitMs",
                    "render_scale" => "Rendering.RenderScale",
                    _ => field.Replace('_', '.')
                };
                var saved = pending
                    ? requirement == ApplyRequirement.Restart || plan["operation_result"] == "restart_required"
                        ? "Saved for next launch" : "Saved, awaiting live apply"
                    : "Saved, matches current session";
                preferences.Field(Display(label), Display($"Current session {current} | {saved} {plan[key]} ({source})"));
            }
        }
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
        if (RequireActive(await ReadStatus(directory, target), "Apply") != revision)
            throw new IOException("Command revision changed. Review again.");
        var digest = plan["plan_sha256"];
        var (exit, output) = await Query(25, ["profile", "apply", .. arguments, "--expected-plan", digest, "--timeout-seconds", "5"]);
        var receipt = FlatYaml.Parse(output);
        if (receipt.TryGetValue("error", out var error)) throw new IOException(error);
        if (Identify(receipt) != target) throw new IOException("Session identity changed during apply.");
        if (exit == 4)
        {
            Console.WriteLine("Command pending. Inspect the session before another review.");
            return 4;
        }
        if (exit != 0 || receipt["operation_result"] != "acknowledged" || receipt["applied_plan_sha256"] != digest ||
            receipt["requested_revision"] != receipt["acknowledged_revision"] ||
            RequireActive(receipt, "Apply") <= revision)
            throw new IOException("Missing matching acknowledgement. Inspect the session before another review.");
        Console.WriteLine($"Settings acknowledged at revision {receipt["acknowledged_revision"]}.");
        return 0;
    }
}
