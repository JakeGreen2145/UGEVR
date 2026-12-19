using System.Security.Cryptography;
using System.Text.Json;

namespace UGEVR.Controller;

internal static partial class Program
{
    static string Digest(object value) => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(value))).ToLowerInvariant();

    static string ProfileBinding(ProfileStore store, string? overlay) =>
        Digest(new { root = Path.TrimEndingDirectorySeparator(store.Root), store.GameId,
            overlay = overlay == null ? null : Path.GetFullPath(overlay) });

    static readonly string[] TrackingFields = ProfileModel.Settings.Keys
        .Where(key => key.StartsWith("Tracking.", StringComparison.Ordinal))
        .Select(key => key.Replace('.', '_')).ToArray();

    static Dictionary<string, ProfileValue> SelectedSettings(Dictionary<string,string> session, ProfileResolution profile)
    {
        var settings = new Dictionary<string, ProfileValue>();
        foreach (var field in TrackingFields)
        {
            var value = profile.Values[field.Replace('_', '.')];
            var baseline = field.StartsWith("Tracking_Base", StringComparison.Ordinal) ? "" : session["baseline_" + field];
            settings[field] = baseline.Length > 0 && value.Source == "built_in"
                ? new(baseline, session["requested_game_preset"]) : value;
        }
        var scale = profile.Values["Rendering.RenderScale"];
        var source = session["baseline_scale_source"];
        settings["render_scale"] = source == "command_line" ||
            (scale.Value == ProfileModel.PluginScale && session["baseline_scale"].Length > 0)
            ? new(session["baseline_scale"], source)
            : new(scale.Value == ProfileModel.PluginScale ? "" : scale.Value, scale.Source);
        var clip = profile.Values["Rendering.EyeNearClipLimitMeters"];
        var limit = clip.Value == ProfileModel.PluginDefault ? "" : clip.Value;
        Ugevr.EyeClipLimit.CheckPreset(session.ContainsKey("requested_game_preset"), limit);
        settings["eye_near_clip_limit_meters"] = new(limit, clip.Source);
        var wait = profile.Values["Rendering.PoseCompletionWaitMs"];
        settings["pose_completion_wait_ms"] = new(wait.Value == ProfileModel.PluginDefault ? "" : wait.Value, wait.Source);
        var spectator = profile.Values["Rendering.Spectator"];
        settings["spectator_mode"] = new(spectator.Value == ProfileModel.PluginDefault ? "" : spectator.Value, spectator.Source);
        return settings;
    }

    static async Task<int> ProfileCommand(Options options, bool apply)
    {
        options.Allow("game-id", "storage-root", "session-config", "session-dir", "expected-plan", "timeout-seconds");
        if (!apply)
        {
            if (options.Has("expected-plan") || options.Has("timeout-seconds"))
                throw new ArgumentException("Only apply accepts an expected plan or timeout.");
            FlatYaml.Print(Preview(options));
            return 0;
        }
        if (!ProfileStore.ValidHash(options.Required("expected-plan")))
            throw new ArgumentException("Use the plan_sha256 returned by profile preview.");
        var command = new Options(["--session-dir", DirectoryPath(options), "--timeout-seconds",
            options.Has("timeout-seconds") ? options.Required("timeout-seconds") : "30"]);
        return await Command(command, true, null, apply: options);
    }

    // Apply recomputes this snapshot under both command leases before publishing.
    static Dictionary<string,string> Preview(Options options)
    {
        var directory = DirectoryPath(options);
        var view = View(directory);
        var store = new ProfileStore(options.Required("storage-root"), options.Required("game-id"));
        string? overlay = options.Has("session-config") ? options.Required("session-config") : null;
        var binding = ProfileBinding(store, overlay);
        if (view.GetValueOrDefault("profile_binding") != binding || !Directory.Exists(store.Root))
            throw new InvalidOperationException("Use the original explicit launch store, game and session overlay.");
        var prior = LastCommand(Path.Combine(directory, "command.txt"));
        if (!LaunchReady(view) || view["injector_status"] != "fresh" || view["process_alive"] != "true" ||
            view["rendering_active"] != "true" || view["acknowledged_revision"] != Number(prior.Revision) ||
            prior.Disabled || File.Exists(Path.Combine(directory, "stop-request.yaml")) ||
            !view.ContainsKey("camera_offset") || !view.ContainsKey("render_scale"))
            throw new InvalidOperationException("Expected a fresh active session with no pending commands.");
        var profile = store.Resolve(overlay, view["executable_sha256"]);
        var plan = new Dictionary<string,string>
        {
            ["schema_version"] = "1", ["run_id"] = view["run_id"], ["profile_binding"] = binding,
            ["acknowledged_revision"] = view["acknowledged_revision"],
            ["global_revision"] = Number(profile.GlobalRevision), ["personal_revision"] = Number(profile.PersonalRevision),
            ["camera_offset"] = view["camera_offset"], ["render_scale"] = view["render_scale"]
        };
        bool changed = false, restart = false;
        foreach (var (field, setting) in SelectedSettings(view, profile))
        {
            var key = field switch
            {
                "render_scale" => "Rendering.RenderScale",
                "spectator_mode" => "Rendering.Spectator",
                "eye_near_clip_limit_meters" => "Rendering.EyeNearClipLimitMeters",
                "pose_completion_wait_ms" => "Rendering.PoseCompletionWaitMs",
                _ => field.Replace('_', '.')
            };
            var descriptor = ProfileModel.Settings[key];
            string current = field switch
            {
                "Tracking_CameraSlot" => Ugevr.CameraOffset.Parse(view["camera_offset"]).Slot,
                "Tracking_UnitsPerMeter" or "Tracking_RetainGamePitchAndRoll" =>
                    ProfileModel.Validate(key, view.GetValueOrDefault("live_" + field, view[field])),
                // Sessions predating this descriptor leave the plugin in control.
                "eye_near_clip_limit_meters" or "pose_completion_wait_ms" or "spectator_mode" => view.GetValueOrDefault("requested_" + field, ""),
                _ when field.StartsWith("Tracking_Base", StringComparison.Ordinal) => view.GetValueOrDefault("requested_" + field, "0"),
                _ => view["requested_" + field]
            };
            var pending = setting.Value != current;
            changed |= pending;
            restart |= pending && descriptor.Apply == ApplyRequirement.Restart;
            plan["current_" + field] = current.Length == 0 ? ProfileModel.PluginDefault : current;
            plan["desired_" + field] = setting.Value.Length == 0 ? ProfileModel.PluginDefault : setting.Value;
            plan[field + "_source"] = setting.Source;
            plan[field + "_apply"] = descriptor.Apply.ToString().ToLowerInvariant();
            plan[field + "_pending"] = pending ? "true" : "false";
        }
        plan["operation_result"] = restart ? "restart_required" : changed ? "live_pending" : "unchanged";
        plan["plan_sha256"] = Digest(plan);
        return plan;
    }
}
