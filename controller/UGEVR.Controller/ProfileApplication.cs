using System.Security.Cryptography;
using System.Text.Json;

namespace UGEVR.Controller;

internal static partial class Program
{
    static string Digest(object value)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value), hash);
        return Convert.ToHexStringLower(hash);
    }

    static string ProfileBinding(ProfileStore store, string? overlay) =>
        Digest(new { root = Path.TrimEndingDirectorySeparator(store.Root), store.GameId,
            overlay = overlay == null ? null : Path.GetFullPath(overlay) });

    sealed class SettingFieldMeta
    {
        public readonly string Field;
        public readonly string ProfileKey;
        public readonly string BaselineKey;
        public readonly string LiveKey;
        public readonly string RequestedKey;
        public readonly string CurrentKey;
        public readonly string DesiredKey;
        public readonly string SourceKey;
        public readonly string ApplyKey;
        public readonly string PendingKey;
        public readonly string ApplyValue;
        public readonly bool IsBaseOffset;
        public readonly bool RequiresRestart;

        public SettingFieldMeta(string field, string profileKey)
        {
            Field = field;
            ProfileKey = profileKey;
            BaselineKey = "baseline_" + field;
            LiveKey = "live_" + field;
            RequestedKey = "requested_" + field;
            CurrentKey = "current_" + field;
            DesiredKey = "desired_" + field;
            SourceKey = field + "_source";
            ApplyKey = field + "_apply";
            PendingKey = field + "_pending";
            IsBaseOffset = field.StartsWith("Tracking_Base", StringComparison.Ordinal);
            RequiresRestart = ProfileModel.Settings[profileKey].Apply == ApplyRequirement.Restart;
            ApplyValue = RequiresRestart ? "restart" : "live";
        }
    }

    static readonly SettingFieldMeta[] TrackingFieldMetas = BuildTrackingFieldMetas();
    static readonly string[] TrackingFields = BuildTrackingFields();
    static readonly Dictionary<string, SettingFieldMeta> PreviewFieldMetas = BuildPreviewFieldMetas();

    static SettingFieldMeta[] BuildTrackingFieldMetas()
    {
        var list = new List<SettingFieldMeta>();
        foreach (var key in ProfileModel.Settings.Keys)
        {
            if (key.StartsWith("Tracking.", StringComparison.Ordinal) || key.StartsWith("Motion.", StringComparison.Ordinal))
                list.Add(new SettingFieldMeta(key.Replace('.', '_'), key));
        }
        return list.ToArray();
    }

    static string[] BuildTrackingFields()
    {
        var fields = new string[TrackingFieldMetas.Length];
        for (int i = 0; i < TrackingFieldMetas.Length; i++)
            fields[i] = TrackingFieldMetas[i].Field;
        return fields;
    }

    static Dictionary<string, SettingFieldMeta> BuildPreviewFieldMetas()
    {
        var map = new Dictionary<string, SettingFieldMeta>(TrackingFieldMetas.Length + 5, StringComparer.Ordinal);
        foreach (var meta in TrackingFieldMetas) map[meta.Field] = meta;
        map["render_scale"] = new SettingFieldMeta("render_scale", "Rendering.RenderScale");
        map["eye_near_clip_limit_meters"] = new SettingFieldMeta("eye_near_clip_limit_meters", "Rendering.EyeNearClipLimitMeters");
        map["pose_completion_wait_ms"] = new SettingFieldMeta("pose_completion_wait_ms", "Rendering.PoseCompletionWaitMs");
        map["spectator_mode"] = new SettingFieldMeta("spectator_mode", "Rendering.Spectator");
        map["suppress_redundant_desktop_render"] = new SettingFieldMeta("suppress_redundant_desktop_render", "Rendering.SuppressRedundantDesktopRender");
        return map;
    }

    static Dictionary<string, ProfileValue> SelectedSettings(Dictionary<string,string> session, ProfileResolution profile)
    {
        var settings = new Dictionary<string, ProfileValue>(TrackingFieldMetas.Length + 5, StringComparer.Ordinal);
        foreach (var meta in TrackingFieldMetas)
        {
            var value = profile.Values[meta.ProfileKey];
            var baseline = meta.IsBaseOffset ? "" : session.GetValueOrDefault(meta.BaselineKey, "");
            settings[meta.Field] = baseline.Length > 0 && value.Source == "built_in"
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
        var suppression = profile.Values["Rendering.SuppressRedundantDesktopRender"];
        settings["suppress_redundant_desktop_render"] = new(suppression.Value == ProfileModel.PluginDefault ? "" : suppression.Value, suppression.Source);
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
            var meta = PreviewFieldMetas[field];
            string current = field switch
            {
                "Tracking_CameraSlot" => Ugevr.CameraOffset.Parse(view["camera_offset"]).Slot,
                "Tracking_UnitsPerMeter" or "Tracking_RetainGamePitchAndRoll" =>
                    ProfileModel.Validate(meta.ProfileKey, view.GetValueOrDefault(meta.LiveKey, view[field])),
                // Sessions predating this descriptor leave the plugin in control.
                "eye_near_clip_limit_meters" or "pose_completion_wait_ms" or "spectator_mode" or
                    "suppress_redundant_desktop_render" => view.GetValueOrDefault(meta.RequestedKey, ""),
                _ when field.StartsWith("Motion_", StringComparison.Ordinal) => view.GetValueOrDefault(meta.RequestedKey, ProfileModel.PluginDefault),
                _ when meta.IsBaseOffset => view.GetValueOrDefault(meta.RequestedKey, "0"),
                _ => view[meta.RequestedKey]
            };
            var pending = setting.Value != current;
            changed |= pending;
            restart |= pending && meta.RequiresRestart;
            plan[meta.CurrentKey] = current.Length == 0 ? ProfileModel.PluginDefault : current;
            plan[meta.DesiredKey] = setting.Value.Length == 0 ? ProfileModel.PluginDefault : setting.Value;
            plan[meta.SourceKey] = setting.Source;
            plan[meta.ApplyKey] = meta.ApplyValue;
            plan[meta.PendingKey] = pending ? "true" : "false";
        }
        plan["operation_result"] = restart ? "restart_required" : changed ? "live_pending" : "unchanged";
        plan["plan_sha256"] = Digest(plan);
        return plan;
    }
}
