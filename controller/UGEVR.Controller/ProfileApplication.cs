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
        public readonly HotReloadTier Tier;
        public readonly bool IsBaseOffset;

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
            Tier = ProfileHotReload.ClassifyProfileSetting(profileKey);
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
            if (key.StartsWith("Tracking.", StringComparison.Ordinal) || key.StartsWith("Motion.", StringComparison.Ordinal) ||
                key.StartsWith("Rendering.Overlay", StringComparison.Ordinal))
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
        map["runtime_preference"] = new SettingFieldMeta("runtime_preference", RuntimeSelection.Setting);
        map["render_scale"] = new SettingFieldMeta("render_scale", "Rendering.RenderScale");
        map["eye_near_clip_limit_meters"] = new SettingFieldMeta("eye_near_clip_limit_meters", "Rendering.EyeNearClipLimitMeters");
        map["pose_completion_wait_ms"] = new SettingFieldMeta("pose_completion_wait_ms", "Rendering.PoseCompletionWaitMs");
        map["spectator_mode"] = new SettingFieldMeta("spectator_mode", "Rendering.Spectator");
        map["suppress_redundant_desktop_render"] = new SettingFieldMeta("suppress_redundant_desktop_render", "Rendering.SuppressRedundantDesktopRender");
        foreach (var key in ProfileModel.PortalKeys)
            map["Rendering_" + key] = new SettingFieldMeta("Rendering_" + key, "Rendering." + key);
        foreach (var key in ProfileModel.PerformanceEnvironment.Keys)
        {
            var field = key.Replace('.', '_');
            map[field] = new SettingFieldMeta(field, key);
        }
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
        settings["runtime_preference"] = profile.Values[RuntimeSelection.Setting];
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
        foreach (var key in ProfileModel.PortalKeys)
        {
            var setting = profile.Values["Rendering." + key];
            settings["Rendering_" + key] = setting.Source == "built_in" ? new("", "plugin") : setting;
        }
        foreach (var key in ProfileModel.PerformanceEnvironment.Keys)
            settings[key.Replace('.', '_')] = profile.Values[key];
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
        return await ApplyProfile(options);
    }

    static IEnumerable<SettingFieldMeta> LiveFields(Dictionary<string,string> preview) =>
        PreviewFieldMetas.Values.Where(meta => preview[meta.PendingKey] == "true" && preview[meta.ApplyKey] == "live");

    static HotReloadPlan PlanProfile(Dictionary<string,string> preview) =>
        ProfileHotReloadExecutor.LivePlan(PreviewFieldMetas.Values
            .Where(meta => preview[meta.PendingKey] == "true")
            .Select(meta => preview[meta.ApplyKey] == "live" ? meta.Tier : HotReloadTier.GameRestart));

    static async Task<int> ApplyProfile(Options options, bool emit = true, TimeSpan? commandTimeout = null,
        IReadOnlySet<string>? selected = null, Action<Dictionary<string, string>>? report = null,
        CancellationToken? cancellation = null)
    {
        var directory = DirectoryPath(options);
        var path = Path.Combine(directory, "command.txt");
        var timeout = commandTimeout ?? Timeout(options);
        var deadline = DateTime.UtcNow + timeout;
        var applyToken = cancellation ?? Cancellation.Token;
        using var enableLease = await CommandLease(directory, "enable.lock", deadline, cancellation: applyToken);
        using var writer = await CommandLease(directory, "command.lock", deadline, cancellation: applyToken);
        var preview = Preview(options, selected);
        var digest = options.Required("expected-plan");
        if (preview["plan_sha256"] != digest)
            throw new InvalidOperationException("Profile preview is stale or belongs to another run.");
        var plan = PlanProfile(preview);
        if (plan.Execution.Count == 0)
        {
            if (emit) FlatYaml.Print(preview);
            report?.Invoke(preview);
            return preview["restart_fields"].Length != 0 ? 4 : 0;
        }

        var run = preview["run_id"];
        var session = ReadSession(directory);
        CheckRun(session, run);
        var revision = LastCommand(path).Revision;
        if (revision >= long.MaxValue - 2 * plan.Execution.Count)
            throw new InvalidOperationException("Insufficient command revisions to apply and roll back.");
        var published = new HashSet<HotReloadTier>();
        var components = LiveFields(preview).Where(meta => meta.Tier == HotReloadTier.ComponentReload).ToArray();
        var desiredCamera = preview["Tracking_CameraSlot_apply"] == "live" &&
            (selected == null || preview["Tracking_CameraSlot_pending"] == "true")
            ? Preset(session, preview["desired_Tracking_CameraSlot"]).ToString() : preview["camera_offset"];
        Dictionary<string,string>? heartbeat = null;
        long lastApply = revision;

        void RecheckRemaining()
        {
            // Our earlier steps changed the command revision and their live values.
            // All saved sources and unapplied settings must still match the review.
            var next = Preview(options, selected);
            if (next["run_id"] != run || next["global_revision"] != preview["global_revision"] ||
                next["personal_revision"] != preview["personal_revision"] ||
                next["restart_fields"] != preview["restart_fields"] ||
                PreviewFieldMetas.Values.Any(meta =>
                    next[meta.DesiredKey] != preview[meta.DesiredKey] ||
                    next[meta.SourceKey] != preview[meta.SourceKey] ||
                    next[meta.ApplyKey] != preview[meta.ApplyKey] ||
                    next[meta.CurrentKey] != preview[published.Contains(meta.Tier) && preview[meta.ApplyKey] == "live"
                        ? meta.DesiredKey : meta.CurrentKey]))
                throw new InvalidOperationException("Profile changed between live commands. Review the plan again.");
        }

        async Task Step(HotReloadTier tier, bool rollback)
        {
            if (rollback && !published.Contains(tier)) return;
            var until = rollback ? DateTime.UtcNow + timeout : deadline;
            var token = rollback ? CancellationToken.None : applyToken;
            token.ThrowIfCancellationRequested();
            var prefix = rollback ? "current_" : "desired_";
            var camera = rollback ? preview["camera_offset"] : desiredCamera;
            var payload = tier switch
            {
                HotReloadTier.Instant => $"camera={camera}\nunits_per_meter={InstantValue("Tracking_UnitsPerMeter")}\n" +
                    $"retain_game_tilt={InstantValue("Tracking_RetainGamePitchAndRoll")}\n",
                HotReloadTier.ComponentReload => string.Concat(components.Select(meta =>
                    $"component_{meta.Field}={preview[prefix + meta.Field]}\n")),
                HotReloadTier.VrReinit => $"render_scale={preview[prefix + "render_scale"]}\n",
                _ => throw new InvalidOperationException("Unsupported live tier.")
            };
            var number = revision + 1;
            // Release the writer between steps so disable always has priority.
            using (published.Count == 0 ? writer : await CommandLease(directory, "command.lock", until, rollback, token))
            {
                var current = View(directory);
                CheckRun(current, run);
                if (current["process_alive"] != "true" || LastCommand(path) != (revision, false) ||
                    File.Exists(Path.Combine(directory, "stop-request.yaml")) ||
                    current["state"] is "failed" or "stopping" or "stopped" ||
                    (long.TryParse(current.GetValueOrDefault("cancelled_revision"), out long cancelled) && cancelled >= revision) ||
                    !rollback && (current["injector_status"] != "fresh" || current["rendering_active"] != "true" ||
                        current["acknowledged_revision"] != Number(revision)))
                    throw new InvalidOperationException("The session ended or a newer action interrupted profile application.");
                if (!rollback && published.Count != 0) RecheckRemaining();
                token.ThrowIfCancellationRequested();
                FlatYaml.AtomicText(path, $"run_id={run}\nrevision={number}\nenabled=true\n" + payload);
                published.Add(tier);
                revision = number;
                if (!rollback) lastApply = number;
            }

            while (DateTime.UtcNow < until)
            {
                var view = View(directory);
                CheckRun(view, run);
                if (view["process_alive"] != "true" || view["state"] is "failed" or "stopping" or "stopped")
                    throw new InvalidOperationException("The session ended before acknowledging the profile command.");
                if (view["injector_status"] == "fresh")
                {
                    if (long.TryParse(view.GetValueOrDefault("cancelled_revision"), out long cancelled) && cancelled >= number ||
                        long.Parse(view["acknowledged_revision"], System.Globalization.CultureInfo.InvariantCulture) > number)
                        throw new InvalidOperationException("The profile command was cancelled or superseded.");
                    if (view["acknowledged_revision"] == Number(number))
                    {
                        if (view.TryGetValue("reload_error", out var error)) throw new InvalidOperationException(error);
                        bool matches = tier switch
                        {
                            HotReloadTier.Instant => view.GetValueOrDefault("camera_offset") == camera &&
                                view.GetValueOrDefault("tracking_revision") == Number(number) &&
                                view.GetValueOrDefault("live_Tracking_UnitsPerMeter") == InstantValue("Tracking_UnitsPerMeter") &&
                                view.GetValueOrDefault("live_Tracking_RetainGamePitchAndRoll") == InstantValue("Tracking_RetainGamePitchAndRoll"),
                            HotReloadTier.ComponentReload => view.GetValueOrDefault("component_revision") == Number(number) &&
                                components.All(meta => view.GetValueOrDefault(meta.LiveKey) == preview[prefix + meta.Field]),
                            HotReloadTier.VrReinit => view.GetValueOrDefault("render_scale_revision") == Number(number) &&
                                view.GetValueOrDefault("live_Rendering_RenderScale") == preview[prefix + "render_scale"],
                            _ => false
                        };
                        if (!matches) throw new InvalidOperationException("The heartbeat acknowledged different profile settings.");
                        // A drained resize publishes the allocation before the next submitted pair.
                        if (view["rendering_active"] == "true")
                        {
                            heartbeat = view;
                            return;
                        }
                    }
                }
                await Task.Delay(100, token);
            }
            throw new TimeoutException("The injector did not acknowledge the profile command in time.");

            string InstantValue(string field) => preview[selected != null && !selected.Contains(PreviewFieldMetas[field].ProfileKey)
                ? "current_" + field : prefix + field];
        }

        var receipt = await ProfileHotReloadExecutor.ExecuteLiveAsync(plan, Step);
        var result = heartbeat ?? preview;
        result["requested_revision"] = Number(lastApply);
        result["restart_fields"] = preview["restart_fields"];
        result["live_tiers"] = preview["live_tiers"];
        if (receipt.Outcome == HotReloadOutcome.Succeeded)
        {
            result["operation_result"] = "acknowledged";
            result["applied_plan_sha256"] = digest;
            if (emit) FlatYaml.Print(result);
            report?.Invoke(result);
            return 0;
        }
        result["operation_result"] = "apply_failed";
        result["apply_error"] = receipt.PrimaryFailure!.Message;
        if (published.Count != 0)
        {
            var errors = receipt.Rollback.Where(step => step.Failure != null)
                .Select(step => $"{step.Tier}: {step.Failure!.Message}").ToArray();
            result["rollback_result"] = errors.Length == 0 ? "acknowledged" : "failed";
            if (errors.Length != 0) result["rollback_error"] = string.Join(" | ", errors);
            else result["rollback_revision"] = Number(revision);
        }
        if (emit) FlatYaml.Print(result);
        report?.Invoke(result);
        return receipt.PrimaryFailure.ExceptionType == typeof(OperationCanceledException).FullName ||
            receipt.PrimaryFailure.ExceptionType == typeof(TaskCanceledException).FullName ? 130 : 4;
    }

    // Apply recomputes this snapshot under both command leases before publishing.
    static Dictionary<string,string> Preview(Options options, IReadOnlySet<string>? selected = null)
    {
        var directory = DirectoryPath(options);
        var view = View(directory);
        if (view.GetValueOrDefault("requested_runtime") == "openxr")
            throw new InvalidOperationException("Standalone OpenXR profile changes require a new launch.");
        var store = new ProfileStore(options.Required("storage-root"), options.Required("game-id"));
        string? overlay = options.Has("session-config") ? options.Required("session-config") : null;
        var binding = ProfileBinding(store, overlay);
        if (view.GetValueOrDefault("profile_binding") != binding || !Directory.Exists(store.Root))
            throw new InvalidOperationException("Use the original explicit launch store, game and session overlay.");
        var prior = LastCommand(Path.Combine(directory, "command.txt"));
        if (!new SessionStatus(view).CanChange(Number(prior.Revision)) ||
            prior.Disabled || File.Exists(Path.Combine(directory, "stop-request.yaml")) ||
            !view.ContainsKey("camera_offset") || !view.ContainsKey("render_scale"))
            throw new InvalidOperationException("Expected a fresh active session with no pending commands.");
        var profile = store.Resolve(overlay, view["executable_sha256"]);
        if (view.GetValueOrDefault("shared_alternate") != profile.Metadata.GetValueOrDefault("shared_alternate"))
            throw new InvalidOperationException("The saved shared profile selection changed. Launch again to use it.");
        var plan = new Dictionary<string,string>
        {
            ["schema_version"] = "1", ["run_id"] = view["run_id"], ["profile_binding"] = binding,
            ["acknowledged_revision"] = view["acknowledged_revision"],
            ["global_revision"] = Number(profile.GlobalRevision), ["personal_revision"] = Number(profile.PersonalRevision),
            ["camera_offset"] = view["camera_offset"], ["render_scale"] = view["render_scale"]
        };

        foreach (var (field, setting) in SelectedSettings(view, profile))
        {
            var meta = PreviewFieldMetas[field];
            string liveField = field == "render_scale" ? "Rendering_RenderScale" : field;
            var desired = setting.Value;
            bool supported = view.TryGetValue("live_" + liveField, out var actual);
            string current = field switch
            {
                "runtime_preference" => view.GetValueOrDefault(meta.RequestedKey, "auto"),
                "Tracking_CameraSlot" => Ugevr.CameraOffset.Parse(view["camera_offset"]).Slot,
                "Tracking_UnitsPerMeter" or "Tracking_RetainGamePitchAndRoll" =>
                    ProfileModel.Validate(meta.ProfileKey, view.GetValueOrDefault(meta.LiveKey, view[field])),
                // Sessions predating this descriptor leave the plugin in control.
                "eye_near_clip_limit_meters" or "pose_completion_wait_ms" or "spectator_mode" or
                    "suppress_redundant_desktop_render" => view.GetValueOrDefault(meta.RequestedKey, ""),
                _ when supported && meta.Tier is HotReloadTier.ComponentReload or HotReloadTier.VrReinit => actual!,
                _ when meta.Tier == HotReloadTier.ComponentReload => view.GetValueOrDefault(meta.RequestedKey, ProfileModel.PluginDefault),
                _ when field.StartsWith("Motion_", StringComparison.Ordinal) => view.GetValueOrDefault(meta.RequestedKey, ProfileModel.PluginDefault),
                _ when field.StartsWith("Rendering_Portal", StringComparison.Ordinal) => view.GetValueOrDefault(meta.RequestedKey, ""),
                _ when ProfileModel.PerformanceEnvironment.ContainsKey(meta.ProfileKey) =>
                    view.GetValueOrDefault(meta.RequestedKey, ProfileModel.Settings[meta.ProfileKey].DefaultValue),
                _ when meta.IsBaseOffset => view.GetValueOrDefault(meta.RequestedKey, "0"),
                _ => view[meta.RequestedKey]
            };
            // Only restore plugin defaults when the injector observed them at startup.
            if (supported && meta.Tier is HotReloadTier.ComponentReload or HotReloadTier.VrReinit &&
                (desired is "" or ProfileModel.PluginDefault) &&
                view.GetValueOrDefault(meta.RequestedKey, "") is "" or ProfileModel.PluginDefault)
                desired = view["startup_" + liveField];
            bool live = meta.Tier == HotReloadTier.Instant ||
                (supported && meta.Tier is HotReloadTier.ComponentReload or HotReloadTier.VrReinit &&
                 desired is not ("" or ProfileModel.PluginDefault) && !(field == "Motion_Movement" && desired == "off"));
            var pending = desired != current;
            plan[meta.CurrentKey] = current.Length == 0 ? ProfileModel.PluginDefault : current;
            plan[meta.DesiredKey] = desired.Length == 0 ? ProfileModel.PluginDefault : desired;
            plan[meta.SourceKey] = setting.Source;
            plan[meta.ApplyKey] = live ? "live" : "restart";
            plan[field + "_tier"] = (live ? meta.Tier : HotReloadTier.GameRestart).ToString();
            plan[meta.PendingKey] = pending ? "true" : "false";
        }
        var slot = plan["desired_Tracking_CameraSlot"];
        if (slot != "0" && plan["Tracking_CameraPreset" + slot + "_pending"] == "true")
        {
            plan["Tracking_CameraSlot_apply"] = "restart";
            plan["Tracking_CameraSlot_tier"] = HotReloadTier.GameRestart.ToString();
        }
        if (selected != null)
        {
            foreach (var meta in PreviewFieldMetas.Values.Where(meta => !selected.Contains(meta.ProfileKey)))
            {
                plan[meta.PendingKey] = "false";
                plan[meta.DesiredKey] = plan[meta.CurrentKey];
            }
        }
        var execution = PlanProfile(plan);
        plan["live_tiers"] = string.Join(",", execution.Execution);
        plan["restart_fields"] = string.Join(",", PreviewFieldMetas.Values
            .Where(meta => plan[meta.PendingKey] == "true" && plan[meta.ApplyKey] == "restart").Select(meta => meta.ProfileKey));
        plan["operation_result"] = execution.Execution.Count != 0 ? "live_pending" :
            plan["restart_fields"].Length != 0 ? "restart_required" : "unchanged";
        plan["plan_sha256"] = Digest(plan);
        return plan;
    }
}
