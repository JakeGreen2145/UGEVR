using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ugevr;

namespace UGEVR.Controller;

// Pure declarative values. No engine, process, extension or runtime activation.
public enum ProfileValueType { Single, Boolean, CameraSlot, Millimeters, RenderScale, Milliseconds, Spectator, Meters, Motion, Overlay, PortalLock, Runtime, Preset }
public enum ApplyRequirement { Live, Restart }
public sealed record ProfileSetting(string Name, ProfileValueType Type, ApplyRequirement Apply, string DefaultValue, Func<string, string> Validate);
public sealed record ProfileValue(string Value, string Source);
public sealed record ProfileLayer(long Revision, IReadOnlyDictionary<string, string> Values);
public sealed record ProfileResolution(IReadOnlyDictionary<string, ProfileValue> Values,
    IReadOnlyDictionary<string, string> Metadata, long GlobalRevision, long PersonalRevision)
{
    public string LaunchDigest(string gameId, string build) => Convert.ToHexStringLower(SHA256.HashData(
        System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            gameId, build, GlobalRevision, PersonalRevision,
            Values = Values.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(),
            Metadata = Metadata.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray()
        })));
}
public sealed record ProfileResetEntry(string Key, string Stored, ProfileValue Before, ProfileValue After);

public static class ProfileModel
{
    public const string PluginDefault = "plugin";
    public const string PluginScale = PluginDefault;
    static ProfileSetting CameraPreset(int slot) => new("Tracking.CameraPreset" + slot,
        ProfileValueType.Millimeters, ApplyRequirement.Restart, "0,0,0", value => Ugevr.CameraOffset.Parse("custom:" + value).Millimeters);
    static ProfileSetting Overlay(string key) => new("Rendering." + key, ProfileValueType.Overlay,
        ApplyRequirement.Restart, PluginDefault, value => value == PluginDefault ? value : Ugevr.LiveComponents.Validate("Rendering_" + key, value));
    internal static readonly Dictionary<string, string> PerformanceEnvironment = new()
    {
        ["Rendering.PerformancePreset"] = "UGEVR_PERFORMANCE_PRESET",
        ["Rendering.DynamicResolution"] = "UGEVR_DYNAMIC_RESOLUTION",
        ["Rendering.DynamicResolutionUpscaler"] = "UGEVR_DYNAMIC_RESOLUTION_UPSCALER",
        ["Rendering.DynamicResolutionMinScale"] = "UGEVR_DYNAMIC_RESOLUTION_MIN_SCALE",
        ["Rendering.DynamicResolutionSharpness"] = "UGEVR_DYNAMIC_RESOLUTION_SHARPNESS",
        ["Rendering.VrQualityPreset"] = "UGEVR_VR_QUALITY_PRESET",
        ["Rendering.OpenXrSpaceWarp"] = "UGEVR_OPENXR_SPACE_WARP",
        ["Rendering.BuiltInShadowReuse"] = "UGEVR_BUILTIN_SHADOW_REUSE",
        ["Rendering.HiddenAreaMesh"] = "UGEVR_HIDDEN_AREA_MESH",
        ["FoveatedRendering.Mode"] = "UGEVR_FOVEATED_MODE",
        ["FoveatedRendering.EyeTracked"] = "UGEVR_FOVEATED_EYE_TRACKED",
        ["FoveatedRendering.PassScope"] = "UGEVR_VRS_PASS_SCOPE"
    };

    static ProfileSetting Choice(string key, ProfileValueType type, params string[] choices) =>
        new(key, type, ApplyRequirement.Restart, choices[0], value =>
            choices.FirstOrDefault(choice => choice.Equals(value, StringComparison.OrdinalIgnoreCase))
                ?? throw new FormatException($"{key} requires one of {string.Join(", ", choices)}."));

    static ProfileSetting BoundedFloat(string key, string fallback, decimal min, decimal max) =>
        new(key, ProfileValueType.Single, ApplyRequirement.Restart, fallback, value =>
        {
            if (value.Equals(fallback, StringComparison.OrdinalIgnoreCase)) return fallback;
            if (string.IsNullOrEmpty(value) || value.Length > 16 ||
                !decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ||
                number < min || number > max || !float.IsFinite((float)number))
                throw new FormatException(
                    $"{key} requires {fallback} or a decimal from {min.ToString("0.###############", CultureInfo.InvariantCulture)} to {max.ToString("0.###############", CultureInfo.InvariantCulture)}.");
            return number.ToString("0.###############", CultureInfo.InvariantCulture);
        });

    static ProfileSetting Motion(string key) => new("Motion." + key, ProfileValueType.Motion,
        ApplyRequirement.Restart, PluginDefault, value => value == PluginDefault || (key == "Aim" && value == "auto")
            ? value : Ugevr.MotionSettings.Validate(key, value));
    internal static readonly string[] PortalKeys = [PortalModeSettings.Mode, PortalModeSettings.Width,
        PortalModeSettings.Height, PortalModeSettings.Distance, PortalModeSettings.Lock];
    static ProfileSetting PortalMeters(string key, float fallback) => new("Rendering." + key, ProfileValueType.Meters,
        ApplyRequirement.Restart, fallback.ToString("R", CultureInfo.InvariantCulture), PortalModeSettings.ValidateMeters);
    public static readonly IReadOnlyDictionary<string, ProfileSetting> Settings =
        new System.Collections.ObjectModel.ReadOnlyDictionary<string, ProfileSetting>(new Dictionary<string, ProfileSetting>(StringComparer.Ordinal)
        {
            [RuntimeSelection.Setting] = new(RuntimeSelection.Setting, ProfileValueType.Runtime, ApplyRequirement.Restart,
                "auto", RuntimeDiscovery.Validate),
            ["Rendering.PerformancePreset"] = Choice("Rendering.PerformancePreset", ProfileValueType.Preset, "auto", "quality", "balanced", "performance", "custom"),
            ["Rendering.DynamicResolution"] = Choice("Rendering.DynamicResolution", ProfileValueType.Boolean, "auto", "true", "false"),
            ["Rendering.DynamicResolutionUpscaler"] = Choice("Rendering.DynamicResolutionUpscaler", ProfileValueType.Preset, "auto", "cas", "bilinear"),
            ["Rendering.DynamicResolutionMinScale"] = BoundedFloat("Rendering.DynamicResolutionMinScale", "auto", 0.5m, 1m),
            ["Rendering.DynamicResolutionSharpness"] = BoundedFloat("Rendering.DynamicResolutionSharpness", PluginDefault, 0m, 1m),
            ["Rendering.VrQualityPreset"] = Choice("Rendering.VrQualityPreset", ProfileValueType.Preset, "auto", "off", "quality", "balanced", "performance"),
            ["Rendering.OpenXrSpaceWarp"] = Choice("Rendering.OpenXrSpaceWarp", ProfileValueType.Boolean, "auto", "true", "false"),
            ["Rendering.BuiltInShadowReuse"] = Choice("Rendering.BuiltInShadowReuse", ProfileValueType.Boolean, "auto", "true", "false"),
            ["Rendering.HiddenAreaMesh"] = Choice("Rendering.HiddenAreaMesh", ProfileValueType.Boolean, PluginDefault, "true", "false"),
            ["FoveatedRendering.Mode"] = Choice("FoveatedRendering.Mode", ProfileValueType.Preset, "auto", "off", "conservative", "balanced", "performance"),
            ["FoveatedRendering.EyeTracked"] = Choice("FoveatedRendering.EyeTracked", ProfileValueType.Boolean, PluginDefault, "true", "false"),
            ["FoveatedRendering.PassScope"] = Choice("FoveatedRendering.PassScope", ProfileValueType.Preset, "auto", "opaque", "safe", "full"),
            ["Motion.Aim"] = Motion("Aim"),
            ["Motion.AimTarget"] = Motion("AimTarget"),
            ["Motion.AutoHeldAttachment"] = Motion("AutoHeldAttachment"),
            ["Motion.VisibleSurfaceSnapping"] = Motion("VisibleSurfaceSnapping"),
            ["Motion.HandBumpInteraction"] = Motion("HandBumpInteraction"),
            ["Motion.HandBumpHaptics"] = Motion("HandBumpHaptics"),
            ["Motion.HandBumpAction"] = Motion("HandBumpAction"),
            ["Motion.Movement"] = Motion("Movement"),
            ["Motion.MoveSpeed"] = Motion("MoveSpeed"),
            ["Motion.Turn"] = Motion("Turn"),
            ["Motion.SnapDegrees"] = Motion("SnapDegrees"),
            ["Motion.SmoothDegreesPerSecond"] = Motion("SmoothDegreesPerSecond"),
            ["Motion.Haptics"] = Motion("Haptics"),
            ["Motion.Roomscale"] = Motion("Roomscale"),
            ["Motion.BlockingLayers"] = Motion("BlockingLayers"),
            ["Rendering.OverlayPlaneDistanceMeters"] = Overlay("OverlayPlaneDistanceMeters"),
            ["Rendering.OverlayPanelWidthMeters"] = Overlay("OverlayPanelWidthMeters"),
            ["Rendering.OverlayFollow"] = Overlay("OverlayFollow"),
            ["Rendering.RenderScale"] = new("Rendering.RenderScale", ProfileValueType.RenderScale, ApplyRequirement.Restart, PluginScale,
                value => value == PluginScale ? value : Ugevr.EyeTargetSize.ValidateScale(value)),
            ["Rendering.PortalMode"] = new("Rendering.PortalMode", ProfileValueType.Boolean, ApplyRequirement.Restart, "false",
                value => bool.TryParse(value, out var flag) ? flag ? "true" : "false" : throw new FormatException("PortalMode must be true or false.")),
            ["Rendering.PortalWidthMeters"] = PortalMeters(PortalModeSettings.Width, PortalModeSettings.DefaultWidth),
            ["Rendering.PortalHeightMeters"] = PortalMeters(PortalModeSettings.Height, PortalModeSettings.DefaultHeight),
            ["Rendering.PortalDistanceMeters"] = PortalMeters(PortalModeSettings.Distance, PortalModeSettings.DefaultDistance),
            ["Rendering.PortalLockMode"] = new("Rendering.PortalLockMode", ProfileValueType.PortalLock, ApplyRequirement.Restart,
                PortalModeSettings.WorldLocked, PortalModeSettings.ValidateLock),
            ["Rendering.EyeNearClipLimitMeters"] = new("Rendering.EyeNearClipLimitMeters", ProfileValueType.Meters,
                ApplyRequirement.Restart, PluginDefault, value => value == PluginDefault ? value : Ugevr.EyeClipLimit.Validate(value)),
            ["Rendering.Spectator"] = new("Rendering.Spectator", ProfileValueType.Spectator, ApplyRequirement.Restart, PluginDefault,
                value => value == PluginDefault ? value : Ugevr.SpectatorSettings.Validate(value)),
            ["Rendering.SuppressRedundantDesktopRender"] = new("Rendering.SuppressRedundantDesktopRender", ProfileValueType.Boolean,
                ApplyRequirement.Restart, PluginDefault, value => value == PluginDefault ? value : Ugevr.SpectatorSettings.ValidateSuppression(value)),
            ["Rendering.PoseCompletionWaitMs"] = new("Rendering.PoseCompletionWaitMs", ProfileValueType.Milliseconds, ApplyRequirement.Restart, PluginDefault,
                value => value == PluginDefault ? value : Ugevr.PoseCompletionBudget.Validate(value)),
            ["Tracking.BaseXHalfLifeMs"] = new("Tracking.BaseXHalfLifeMs", ProfileValueType.Milliseconds, ApplyRequirement.Restart, "0", Ugevr.CameraMotionSettings.Validate),
            ["Tracking.BaseYHalfLifeMs"] = new("Tracking.BaseYHalfLifeMs", ProfileValueType.Milliseconds, ApplyRequirement.Restart, "0", Ugevr.CameraMotionSettings.Validate),
            ["Tracking.BaseZHalfLifeMs"] = new("Tracking.BaseZHalfLifeMs", ProfileValueType.Milliseconds, ApplyRequirement.Restart, "0", Ugevr.CameraMotionSettings.Validate),
            ["Tracking.BaseYawHalfLifeMs"] = new("Tracking.BaseYawHalfLifeMs", ProfileValueType.Milliseconds, ApplyRequirement.Restart, "0", Ugevr.CameraMotionSettings.Validate),
            ["Tracking.CameraPreset1"] = CameraPreset(1),
            ["Tracking.CameraPreset2"] = CameraPreset(2),
            ["Tracking.CameraPreset3"] = CameraPreset(3),
            ["Tracking.CameraSlot"] = new("Tracking.CameraSlot", ProfileValueType.CameraSlot, ApplyRequirement.Live, "0", Ugevr.CameraOffset.ValidateSlot),
            ["Tracking.UnitsPerMeter"] = new("Tracking.UnitsPerMeter", ProfileValueType.Single, ApplyRequirement.Live, "1", value =>
                float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && float.IsFinite(number) && number > 0
                    ? number.ToString("R", CultureInfo.InvariantCulture) : throw new FormatException("Tracking.UnitsPerMeter must be finite and positive.")),
            ["Tracking.RetainGamePitchAndRoll"] = new("Tracking.RetainGamePitchAndRoll", ProfileValueType.Boolean, ApplyRequirement.Live, "false", value =>
                bool.TryParse(value, out var flag) ? flag ? "true" : "false" : throw new FormatException("Tracking.RetainGamePitchAndRoll must be true or false."))
        });

    public static string Validate(string key, string value)
    {
        for (int i = 0; i < value.Length; ++i)
            if (char.IsControl(value[i])) throw new FormatException("Profile values cannot contain control characters.");
        return Settings.TryGetValue(key, out var setting) ? setting.Validate(value) : throw new FormatException("Unsupported profile setting: " + key);
    }

    public static ProfileLayer Parse(string content)
    {
        if (Encoding.UTF8.GetByteCount(content) > 65536) throw new FormatException("Profile settings exceed 64 KiB.");
        for (int i = 0; i < content.Length; ++i)
        {
            char c = content[i];
            if (char.IsControl(c) && c is not ('\r' or '\n' or '\t'))
                throw new FormatException("Profile text contains unsupported control characters.");
        }
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        string? section = null; var sections = new HashSet<string>(StringComparer.Ordinal); long revision = 0; bool revisionSeen = false;
        var remaining = content.AsSpan().TrimStart('\uFEFF');
        const string revisionPrefix = "# UGEVR profile revision: ";
        while (true)
        {
            int newline = remaining.IndexOf('\n');
            ReadOnlySpan<char> line;
            bool last;
            if (newline >= 0)
            {
                line = remaining[..newline].Trim();
                remaining = remaining[(newline + 1)..];
                last = false;
            }
            else
            {
                line = remaining.Trim();
                last = true;
            }

            if (line.StartsWith(revisionPrefix, StringComparison.Ordinal))
            {
                if (revisionSeen || !long.TryParse(line[revisionPrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out revision) || revision < 0)
                    throw new FormatException("Invalid or duplicate profile revision.");
                revisionSeen = true;
            }
            else if (line.Length != 0 && line[0] != '#' && line[0] != ';')
            {
                if (line[0] == '[' && line[^1] == ']')
                {
                    section = line[1..^1].ToString();
                    if (section is not ("Tracking" or "Rendering" or "Motion" or "FoveatedRendering") || !sections.Add(section)) throw new FormatException("Unsupported or duplicate profile section.");
                }
                else
                {
                    var equal = line.IndexOf('=');
                    if (section == null || equal <= 0) throw new FormatException("Expected [Tracking], [Motion], [FoveatedRendering] or [Rendering] and key=value settings.");
                    var key = section + "." + line[..equal].Trim().ToString();
                    if (!values.TryAdd(key, Validate(key, line[(equal + 1)..].Trim().ToString()))) throw new FormatException("Duplicate profile setting: " + key);
                }
            }

            if (last) break;
        }
        return new(revision, new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(values));
    }

    public static string Serialize(ProfileLayer layer)
    {
        if (layer.Revision < 0) throw new FormatException("Invalid profile revision.");
        var text = new StringBuilder(128);
        text.Append("# UGEVR profile revision: ").Append(layer.Revision.ToString(CultureInfo.InvariantCulture)).Append('\n');
        var pairs = new List<KeyValuePair<string, string>>(layer.Values.Count);
        foreach (var pair in layer.Values) pairs.Add(pair);
        pairs.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Key, b.Key));
        ReadOnlySpan<char> section = default;
        for (int i = 0; i < pairs.Count; ++i)
        {
            var pair = pairs[i];
            var value = Validate(pair.Key, pair.Value);
            int dot = pair.Key.IndexOf('.');
            var next = pair.Key.AsSpan(0, dot);
            if (!section.SequenceEqual(next))
            {
                section = next;
                text.Append('[').Append(section).Append("]\n");
            }
            text.Append(pair.Key.AsSpan(dot + 1)).Append('=').Append(value).Append('\n');
        }
        return text.ToString();
    }

    public static IReadOnlyDictionary<string, ProfileValue> Resolve(params (string Source, ProfileLayer Layer)[] layers)
    {
        var result = new Dictionary<string, ProfileValue>(Settings.Count, StringComparer.Ordinal);
        foreach (var pair in Settings)
            result.Add(pair.Key, new ProfileValue(pair.Value.DefaultValue, "built_in"));
        foreach (var (source, layer) in layers)
            foreach (var pair in layer.Values) result[pair.Key] = new(Validate(pair.Key, pair.Value), source);
        return new System.Collections.ObjectModel.ReadOnlyDictionary<string, ProfileValue>(result);
    }
}

public sealed class ProfileStore
{
    public string Root { get; }
    public string GameId { get; }
    public string GameDirectory { get; }
    public ProfileStore(string root, string gameId)
    {
        if (!ValidGameId(gameId)) throw new ArgumentException("Use steam:POSITIVE_APP_ID or assigned:LOWERCASE_GUID for --game-id.");
        Root = Path.GetFullPath(root); GameId = gameId;
        Span<byte> utf8 = stackalloc byte[64];
        int byteCount = Encoding.UTF8.GetBytes(gameId.AsSpan(), utf8);
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(utf8[..byteCount], hash);
        var digest = Convert.ToHexStringLower(hash);
        GameDirectory = Path.Combine(Root, "games", digest); CheckPath(GameDirectory);
    }
    static bool ValidGameId(string id)
    {
        Span<char> formatted = stackalloc char[36];
        if (id.StartsWith("steam:", StringComparison.Ordinal))
        {
            var suffix = id.AsSpan(6);
            return uint.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var app) &&
                app > 0 && app.TryFormat(formatted, out int written, default, CultureInfo.InvariantCulture) &&
                formatted[..written].SequenceEqual(suffix);
        }
        if (id.StartsWith("assigned:", StringComparison.Ordinal))
        {
            var suffix = id.AsSpan(9);
            return Guid.TryParseExact(suffix, "D", out var guid) && guid != Guid.Empty &&
                guid.TryFormat(formatted, out int written, "D") && formatted[..written].SequenceEqual(suffix);
        }
        return false;
    }
    public static void CheckPath(string path)
    {
        bool leaf = true;
        for (string? current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
        {
            if (Path.Exists(current))
            {
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Profile path contains a reparse point.");
                if (!leaf && (attributes & FileAttributes.Directory) == 0) throw new IOException("Profile path contains a non-directory ancestor.");
            }
            leaf = false;
        }
    }
    static readonly ProfileLayer EmptyLayer = new(0, new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(new Dictionary<string, string>()));
    static ProfileLayer Empty() => EmptyLayer;
    public static ProfileLayer Read(string file)
    {
        CheckPath(file);
        if (Directory.Exists(file)) throw new IOException("Profile settings path is a directory.");
        if (!File.Exists(file)) return Empty();
        return ProfileModel.Parse(ReadRawTextChecked(file));
    }
    static readonly UTF8Encoding StrictUtf8 = new(false, true);
    internal static string ReadRawText(string file)
    {
        CheckPath(file);
        return ReadRawTextChecked(file);
    }
    static string ReadRawTextChecked(string file)
    {
        using var stream = OpenRead(file);
        if (stream.Length > 65536) throw new FormatException("Profile settings exceed 64 KiB.");
        using var reader = new StreamReader(stream, StrictUtf8, false);
        return reader.ReadToEnd();
    }
    static FileStream OpenRead(string file)
    {
        for (int attempt = 0; ; attempt++)
        {
            // Atomic replacement can publish a new file while this handle keeps
            // the old complete snapshot. In-place writes remain excluded.
            try { return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
            catch (IOException error) when (attempt < 20 && (error.HResult & 0xffff) is 32 or 33) { Thread.Sleep(5); }
        }
    }
    public string ScopeFile(string scope) => scope switch
    {
        "global" => Path.Combine(Root, "global", "config.txt"),
        "personal" => Path.Combine(GameDirectory, "personal", "config.txt"),
        _ => throw new ArgumentException("Editable profile scope must be global or personal.")
    };
    public Dictionary<string, string> SharedMetadata(string? requestedBuild)
    {
        var directory = Path.Combine(GameDirectory, "shared"); var metadata = Path.Combine(directory, "profile.yaml");
        CheckPath(metadata);
        if (!File.Exists(metadata))
        {
            if (Directory.Exists(directory)) throw new FormatException("Shared profile directory needs profile.yaml identity metadata.");
            return new() { ["shared_profile"] = "absent", ["build_evidence"] = "unverified" };
        }
        return ValidateMetadata(FlatYaml.Parse(ReadRawTextChecked(metadata).TrimStart('\uFEFF')), requestedBuild);
    }
    internal Dictionary<string, string> ValidateMetadata(Dictionary<string, string> data, string? requestedBuild)
    {
        foreach (var key in data.Keys)
            if (key is not ("schema_version" or "profile_id" or "game_id" or "build_sha256"))
                throw new FormatException("Unsupported profile metadata field.");
        if (data.GetValueOrDefault("schema_version") != "1") throw new FormatException("Unsupported profile schema version.");
        if (!Guid.TryParseExact(data.GetValueOrDefault("profile_id"), "D", out var profile) || profile == Guid.Empty || profile.ToString("D") != data.GetValueOrDefault("profile_id")) throw new FormatException("Invalid profile ID.");
        if (data.GetValueOrDefault("game_id") != GameId) throw new FormatException("Shared profile game identity mismatch.");
        var build = data.GetValueOrDefault("build_sha256");
        if (build != null && !ValidHash(build)) throw new FormatException("Invalid build fingerprint.");
        if (requestedBuild != null && !ValidHash(requestedBuild)) throw new ArgumentException("--build-sha256 must contain 64 lowercase hexadecimal characters.");
        if (build != null && requestedBuild != null && build != requestedBuild) throw new FormatException("Shared profile build changed; revalidation is required.");
        return new() { ["shared_profile"] = profile.ToString("D"), ["build_evidence"] = build == null || requestedBuild == null ? "unverified" : "fingerprint_match_not_runtime_validation" };
    }
    public static bool ValidHash(string value)
    {
        if (value.Length != 64) return false;
        for (int i = 0; i < 64; ++i)
        {
            char c = value[i];
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        }
        return true;
    }
    public (long Revision, string? Previous, ProfileValue Before, ProfileValue After) PreviewEdit(
        string scope, string key, string? value)
    {
        _ = ScopeFile(scope);
        if (!ProfileModel.Settings.ContainsKey(key)) throw new FormatException("Unsupported profile setting.");
        var (global, shared, personal, _, _) = ReadLayers(null, null);
        var layer = scope == "global" ? global : personal;
        var proposed = new Dictionary<string, string>(layer.Values, StringComparer.Ordinal);
        if (value == null) proposed.Remove(key);
        else proposed[key] = ProfileModel.Validate(key, value);
        var before = ProfileModel.Resolve(("global", global), ("shared", shared), ("personal", personal))[key];
        var updated = layer with { Values = proposed };
        var after = ProfileModel.Resolve(("global", scope == "global" ? updated : global), ("shared", shared),
            ("personal", scope == "personal" ? updated : personal))[key];
        if (layer.Revision == long.MaxValue) throw new InvalidOperationException("Profile revision exhausted.");
        return (layer.Revision, layer.Values.GetValueOrDefault(key), before, after);
    }

    public (long Revision, ProfileResetEntry[] Entries) PreviewReset(string scope)
    {
        _ = ScopeFile(scope);
        var (global, shared, personal, _, _) = ReadLayers(null, null);
        var layer = scope == "global" ? global : personal;
        if (layer.Values.Count == 0) return (layer.Revision, []);
        if (layer.Revision == long.MaxValue) throw new InvalidOperationException("Profile revision exhausted.");
        var before = ProfileModel.Resolve(("global", global), ("shared", shared), ("personal", personal));
        var after = ProfileModel.Resolve(("global", scope == "global" ? Empty() : global), ("shared", shared),
            ("personal", scope == "personal" ? Empty() : personal));
        var entries = new ProfileResetEntry[layer.Values.Count];
        int index = 0;
        foreach (var pair in layer.Values)
            entries[index++] = new ProfileResetEntry(pair.Key, pair.Value, before[pair.Key], after[pair.Key]);
        Array.Sort(entries, static (a, b) => StringComparer.Ordinal.Compare(a.Key, b.Key));
        return (layer.Revision, entries);
    }

    public long ResetReviewedScope(string scope, long expectedRevision, IReadOnlyList<ProfileResetEntry> expectedEntries)
    {
        var file = ScopeFile(scope);
        // Match the existing settings and shared-package writers. Acquire in
        // this order for either editable scope and keep every lease through publication.
        using var global = LockScope(ScopeFile("global"));
        using var personal = LockScope(ScopeFile("personal"));
        using var shared = ProfilePackages.LockShared(this);
        var current = PreviewReset(scope);
        if (current.Revision != expectedRevision || !current.Entries.SequenceEqual(expectedEntries))
            throw new IOException("Profile changed during review. Review again.");
        if (current.Entries.Length == 0) return current.Revision;
        CheckPath(file);
        return WriteLayer(file, current.Revision, new Dictionary<string, string>(StringComparer.Ordinal));
    }

    (ProfileLayer Global, ProfileLayer Shared, ProfileLayer Personal, ProfileLayer Session,
        Dictionary<string,string> Metadata) ReadLayers(string? sessionFile, string? build)
    {
        var alternate = ProfilePackages.ReadSelectedAlternate(this, build);
        var metadata = alternate?.Metadata ?? SharedMetadata(build);
        if (sessionFile != null && !File.Exists(sessionFile)) throw new FileNotFoundException("Selected session profile does not exist.");
        var global = Read(ScopeFile("global"));
        // A first import can publish the entire directory after the metadata check.
        var shared = alternate?.Layer ?? (metadata["shared_profile"] == "absent"
            ? Empty() : Read(Path.Combine(GameDirectory, "shared", "config.txt")));
        var personal = Read(ScopeFile("personal"));
        var session = sessionFile == null ? Empty() : Read(Path.GetFullPath(sessionFile));
        return (global, shared, personal, session, metadata);
    }

    public ProfileResolution Resolve(string? sessionFile, string? build)
    {
        var (global, shared, personal, session, metadata) = ReadLayers(sessionFile, build);
        var values = ProfileModel.Resolve(("global", global), ("shared", shared), ("personal", personal), ("session", session));
        return new(values, metadata, global.Revision, personal.Revision);
    }
    // A launch choice is one personal revision. Preserve authored camera and window geometry.
    public void SelectLaunchProfile(string slot, bool selectView = true)
    {
        var profile = Resolve(null, null);
        var changes = new Dictionary<string, string>();
        if (slot == "stereo-portal")
        {
            foreach (string key in ProfileModel.PortalKeys)
            {
                string name = "Rendering." + key;
                if (profile.Values[name].Source == "built_in")
                    changes[name] = ProfileModel.Settings[name].DefaultValue;
            }
            changes["Rendering.PortalMode"] = "true";
        }
        else
        {
            changes["Tracking.CameraSlot"] = ProfileModel.Validate("Tracking.CameraSlot", slot);
            string key = "Tracking.CameraPreset" + slot;
            if (slot is "1" or "2" && profile.Values[key].Source == "built_in")
                changes[key] = slot == "1" ? "0,150,0" : "0,-50,0";
            if (selectView && profile.Values["Rendering.PortalMode"].Value == "true")
                changes["Rendering.PortalMode"] = "false";
        }
        SavePersonalSettings(profile.PersonalRevision, changes);
    }

    public long Edit(string scope, long expectedRevision, string? key, string? value, bool reset)
    {
        if (expectedRevision < 0) throw new ArgumentException("Expected revision cannot be negative.");
        if (key != null) _ = ProfileModel.Validate(key, value ?? ProfileModel.Settings.GetValueOrDefault(key)?.DefaultValue ?? "");
        if (!reset && (key == null || value == null)) throw new ArgumentException("Saving a setting requires --setting and --value.");
        var file = ScopeFile(scope);
        using var lease = LockScope(file);
        var old = Read(file);
        if (old.Revision != expectedRevision) throw new InvalidOperationException("Stale profile edit; read the current scope revision first.");
        var values = new Dictionary<string, string>(old.Values, StringComparer.Ordinal);
        if (reset) { if (key == null) values.Clear(); else values.Remove(key); }
        else values[key!] = ProfileModel.Validate(key!, value!);
        return WriteLayer(file, old.Revision, values);
    }

    internal void SaveLiveSettings(long expectedRevision, IReadOnlyDictionary<string, string> changes)
        => SavePersonalSettings(expectedRevision, changes, liveOnly: true);

    internal long SavePersonalSettings(long expectedRevision, IReadOnlyDictionary<string, string> changes, bool liveOnly = false)
    {
        var file = ScopeFile("personal");
        using var lease = LockScope(file);
        var old = Read(file);
        if (old.Revision != expectedRevision) throw new InvalidOperationException("Stale profile edit; review the live values again.");
        var values = new Dictionary<string, string>(old.Values, StringComparer.Ordinal);
        foreach (var pair in changes)
        {
            if (liveOnly && (!ProfileModel.Settings.TryGetValue(pair.Key, out var descriptor) || descriptor.Apply != ApplyRequirement.Live))
                throw new ArgumentException("Quick Settings can save only live profile settings.");
            values[pair.Key] = ProfileModel.Validate(pair.Key, pair.Value);
        }
        return !liveOnly && values.Count == old.Values.Count && values.All(pair => old.Values.GetValueOrDefault(pair.Key) == pair.Value)
            ? old.Revision : WriteLayer(file, old.Revision, values);
    }
    static FileStream LockScope(string file)
    {
        CheckPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        CheckPath(file);
        CheckPath(file + ".lock");
        return new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    static long WriteLayer(string file, long revision, IReadOnlyDictionary<string, string> values)
    {
        long next = checked(revision + 1);
        FlatYaml.AtomicText(file, ProfileModel.Serialize(new(next, values)));
        return next;
    }
}

internal static class ProfileCli
{
    public static int Run(string[] args)
    {
        if (args.Length == 0) throw new ArgumentException("Use profile validate|resolve|save|reset|export|inspect-package|import|rollback|inspect-uevr|convert-uevr|inspect-alternate|store-alternate|inspect-shared-selection|select-shared.");
        var action = args[0]; var o = new Options(args[1..]);
        if (action == "inspect-lua-request") o.Allow("storage-root", "game-id", "build-sha256", "profile-id", "archive", "host-id");
        else if (action == "issue-lua-request") o.Allow("storage-root", "game-id", "build-sha256", "profile-id", "archive", "host-id", "expected-plan");
        else if (action == "inspect-components") o.Allow("storage-root", "game-id", "build-sha256", "archive");
        else if (action == "select-component") o.Allow("storage-root", "game-id", "build-sha256", "archive", "component", "expected-plan");
        else if (action == "revoke-component") o.Allow("storage-root", "game-id", "archive", "component");
        else if (action == "inspect-uevr") o.Allow("game-id", "build-sha256", "profile-id", "uevr-config", "select-setting", "archive", "authoring-selector", "lua-component");
        else if (action == "convert-uevr") o.Allow("game-id", "build-sha256", "profile-id", "uevr-config", "select-setting", "archive", "expected-plan", "authoring-selector", "lua-component");
        else if (action == "inspect-alternate") o.Allow("storage-root", "game-id", "build-sha256", "archive");
        else if (action == "store-alternate") o.Allow("storage-root", "game-id", "build-sha256", "archive", "expected-plan");
        else if (action == "inspect-shared-selection") o.Allow("storage-root", "game-id", "build-sha256", "profile-id");
        else if (action == "select-shared") o.Allow("storage-root", "game-id", "build-sha256", "profile-id", "expected-plan");
        else if (action == "import") o.Allow("storage-root", "game-id", "build-sha256", "archive", "expected-plan", "keep-shared");
        else if (action == "inspect-package") o.Allow("storage-root", "game-id", "build-sha256", "archive", "keep-shared");
        else if (action == "export") o.Allow("storage-root", "game-id", "build-sha256", "archive", "native-component", "managed-component", "lua-component", "authoring-selector");
        else if (action == "rollback") o.Allow("storage-root", "game-id", "build-sha256", "rollback-id");
        else o.Allow("storage-root", "game-id", "build-sha256", "session-config", "scope", "setting", "value", "expected-revision");
        var root = o.Has("storage-root") ? o.Required("storage-root") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UGEVR", "profiles");
        var store = new ProfileStore(root, o.Required("game-id"));
        string? build = o.Has("build-sha256") ? o.Required("build-sha256") : null;
        if (build != null && !ProfileStore.ValidHash(build)) throw new ArgumentException("--build-sha256 must contain 64 lowercase hexadecimal characters.");
        var output = new Dictionary<string, string> { ["schema_version"] = "1", ["game_id"] = store.GameId, ["operation"] = action, ["runtime_applied"] = "false" };
        if (action is "inspect-lua-request" or "issue-lua-request")
        {
            if (!Path.IsPathFullyQualified(o.Required("storage-root"))) throw new ArgumentException("Use an absolute store path.");
            ProfilePackages.RunLuaRequest(store, action, o, output);
        }
        else if (action is "inspect-components" or "select-component" or "revoke-component")
        {
            ProfilePackages.RunComponents(store, action, o, output);
        }
        else if (action is "inspect-uevr" or "convert-uevr")
        {
            var selected = o.Has("select-setting") ? o.Required("select-setting") : null;
            bool convert = action == "convert-uevr";
            bool extras = o.Has("authoring-selector") || o.Has("lua-component");
            if (!convert && selected == null && !extras && o.Has("archive"))
                throw new ArgumentException("Inspection accepts --archive with --select-setting.");
            ProfilePackages.ConvertUevr(store, o.Required("profile-id"), o.Required("build-sha256"), o.Required("uevr-config"),
                output, selected, convert || selected != null || extras ? o.Required("archive") : null,
                convert ? o.Required("expected-plan") : null, o);
        }
        else if (action is "inspect-alternate" or "store-alternate" or "inspect-shared-selection" or "select-shared")
        {
            ProfilePackages.RunSharedSelection(store, action, o, output);
        }
        else if (action is "export" or "inspect-package" or "import")
        {
            ProfilePackages.Run(store, action, o.Required("archive"), o.Required("build-sha256"), output,
                o.Has("expected-plan") ? o.Required("expected-plan") : null,
                o.Has("keep-shared") ? o.Required("keep-shared") : null, o);
        }
        else if (action == "rollback")
        {
            ProfilePackages.Rollback(store, o.Required("rollback-id"), o.Required("build-sha256"), output);
        }
        else if (action is "validate" or "resolve")
        {
            if (o.Has("scope") || o.Has("setting") || o.Has("value") || o.Has("expected-revision")) throw new ArgumentException("Read-only profile commands cannot edit a scope.");
            var resolved = store.Resolve(o.Has("session-config") ? o.Required("session-config") : null, build);
            if (build != null) output["launch_profile_sha256"] = resolved.LaunchDigest(store.GameId, build);
            foreach (var pair in resolved.Metadata) output[pair.Key] = pair.Value;
            if (!resolved.Metadata.ContainsKey("shared_alternate"))
                output["shared_profile_directory"] = Path.Combine(store.GameDirectory, "shared");
            foreach (var pair in resolved.Values)
            {
                string key = pair.Key.Replace('.', '_'); output[key] = pair.Value.Value; output[key + "_source"] = pair.Value.Source;
                var descriptor = ProfileModel.Settings[pair.Key];
                output[key + "_apply"] = descriptor.Apply.ToString().ToLowerInvariant();
                output[key + "_type"] = descriptor.Type.ToString();
            }
            output["global_revision"] = resolved.GlobalRevision.ToString(CultureInfo.InvariantCulture);
            output["personal_revision"] = resolved.PersonalRevision.ToString(CultureInfo.InvariantCulture);
        }
        else if (action is "save" or "reset")
        {
            if (o.Has("session-config") || o.Has("build-sha256")) throw new ArgumentException("Editing does not accept session data or change shared build constraints.");
            if (action == "reset" && o.Has("value")) throw new ArgumentException("Reset does not accept --value.");
            if (!long.TryParse(o.Required("expected-revision"), NumberStyles.None, CultureInfo.InvariantCulture, out var expectedRevision) || expectedRevision < 0)
                throw new ArgumentException("--expected-revision must be a nonnegative 64-bit integer.");
            long revision = store.Edit(o.Required("scope"), expectedRevision, o.Has("setting") ? o.Required("setting") : null, o.Has("value") ? o.Required("value") : null, action == "reset");
            output["scope"] = o.Required("scope"); output["revision"] = revision.ToString(CultureInfo.InvariantCulture);
        }
        else throw new ArgumentException("Unknown profile operation.");
        FlatYaml.Print(output); return 0;
    }
}
