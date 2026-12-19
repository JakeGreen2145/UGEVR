using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace UGEVR.Controller;

internal static class AttachmentCli
{
    public static int Run(string[] args)
    {
        if (args.Length == 0 || args[0] is not ("save" or "load" or "remove" or "save-calibration" or "load-calibration" or "resolve"))
            throw new ArgumentException("Use attachment save|load|remove|save-calibration|load-calibration|resolve.");
        var action = args[0];
        bool calibration = action is "save-calibration" or "load-calibration";
        bool write = action is "save" or "remove" or "save-calibration";
        var options = new Options(args[1..]);
        List<string> allowed = ["storage-root", "game-id", "build-sha256", "selector-revision", "selector-role"];
        if (write) allowed.Add("expected-revision");
        if (action == "resolve") allowed.AddRange(["rule-revision", "calibration-revision"]);
        if (calibration || action == "save") allowed.Add("source");
        if (action == "save-calibration") allowed.AddRange(["offset-world", "rotation-xyzw", "rule-revision"]);
        options.Allow(allowed.ToArray());

        var store = new ProfileStore(options.Required("storage-root"), options.Required("game-id"));
        var build = options.Required("build-sha256");
        if (!ProfileStore.ValidHash(build)) throw new ArgumentException("Invalid --build-sha256.");
        var revision = options.Required("selector-revision");
        var expected = write ? Revision(options.Required("expected-revision"), allowZero: true) : 0;
        var source = calibration || action == "save" ? Source(options.Required("source")) : null;
        var role = AuthoringCli.SelectorRole(options, "attachment");

        // Serialize selection changes and both kinds of edits under the selector writer's lease.
        var selector = AuthoringCli.SelectorFile(store, build, role);
        using var lease = AuthoringCli.LockSelector(selector);
        var fields = AuthoringCli.Read(selector, store.GameId, build, stored: true, role: role).Fields;
        if (fields["revision"] != revision) throw new InvalidOperationException("Stale selector revision.");
        if (fields["component_type"] != "") throw new InvalidOperationException("Visual attachment requires a GameObject selector.");

        var canonical = FlatYaml.Encode(fields.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary());
        var identity = new Dictionary<string, string>
        {
            ["schema_version"] = "1", ["game_id"] = store.GameId, ["build_sha256"] = build,
            ["selector_revision"] = revision,
            ["selector_sha256"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))),
            ["kind"] = calibration ? "personal_calibration" : "visual_attachment"
        };
        if (calibration) identity["source"] = source!;
        if (role != null) identity["selector_role"] = role;
        var directory = Path.Combine(store.GameDirectory, "personal", "attachments", role ?? "", build, revision);
        var file = Path.Combine(directory, calibration ? source + ".yaml" : "rule.yaml");
        ProfileStore.CheckPath(file);
        var current = Path.Exists(file) ? Read(file, identity, calibration) : null;
        if (!write)
        {
            if (current == null) throw new InvalidOperationException("No saved record for this selection.");
            FlatYaml.Print(action == "resolve" ? Resolve(options, directory, fields, identity, current) : current);
            return 0;
        }

        if (expected != (current == null ? 0 : Revision(current["revision"], allowZero: false)))
            throw new InvalidOperationException("Stale attachment or calibration revision.");
        var next = new Dictionary<string, string>(identity)
        {
            ["revision"] = checked(expected + 1).ToString(CultureInfo.InvariantCulture)
        };
        if (calibration)
        {
            if (options.Has("rule-revision"))
            {
                var ruleFile = Path.Combine(directory, "rule.yaml");
                ProfileStore.CheckPath(ruleFile);
                if (!Path.Exists(ruleFile)) throw new InvalidOperationException("No saved rule for this calibration.");
                var ruleIdentity = new Dictionary<string, string>(identity) { ["kind"] = "visual_attachment" };
                ruleIdentity.Remove("source");
                var rule = Read(ruleFile, ruleIdentity, calibration: false);
                if (rule["revision"] != options.Required("rule-revision") ||
                    rule.GetValueOrDefault("source") != source)
                    throw new InvalidOperationException("Stale rule or source for this calibration.");
            }
            next["offset_world"] = Vector(options.Required("offset-world"), 3);
            next["rotation_xyzw"] = Vector(options.Required("rotation-xyzw"), 4);
        }
        else if (action == "remove")
        {
            if (current == null || !current.ContainsKey("source"))
                throw new InvalidOperationException("No visual attachment rule to remove.");
            // Keep the revision so an old create or update cannot resurrect the rule.
            next["removed"] = "true";
        }
        else next["source"] = source!;

        Directory.CreateDirectory(directory);
        ProfileStore.CheckPath(file);
        FlatYaml.Write(file, next);
        FlatYaml.Print(next);
        return 0;
    }

    static Dictionary<string, string> Resolve(Options options, string directory, Dictionary<string, string> selector,
        Dictionary<string, string> identity, Dictionary<string, string> rule)
    {
        if (!rule.TryGetValue("source", out var source))
            throw new InvalidOperationException("Visual attachment rule was removed.");
        if (rule["revision"] != options.Required("rule-revision"))
            throw new InvalidOperationException("Stale rule revision.");

        var file = Path.Combine(directory, source + ".yaml");
        ProfileStore.CheckPath(file);
        var calibration = Read(file, new(identity) { ["kind"] = "personal_calibration", ["source"] = source }, calibration: true);
        if (calibration["revision"] != options.Required("calibration-revision"))
            throw new InvalidOperationException("Stale calibration revision.");

        var snapshot = new Dictionary<string, string>(selector)
        {
            ["kind"] = "visual_attachment_snapshot",
            ["selector_revision"] = selector["revision"],
            ["selector_sha256"] = identity["selector_sha256"],
            ["rule_revision"] = rule["revision"],
            ["calibration_revision"] = calibration["revision"],
            ["source"] = source,
            ["offset_world"] = calibration["offset_world"],
            ["rotation_xyzw"] = calibration["rotation_xyzw"]
        };
        snapshot.Remove("revision");
        return snapshot;
    }

    static Dictionary<string, string> Read(string file, Dictionary<string, string> identity, bool calibration)
    {
        var row = AuthoringCli.ReadStrings(file);
        foreach (var pair in identity)
            if (row.GetValueOrDefault(pair.Key) != pair.Value)
                throw new FormatException("Attachment identity mismatch: " + pair.Key);
        Revision(row.GetValueOrDefault("revision"), allowZero: false);
        if (row.Count != identity.Count + (calibration ? 3 : 2))
            throw new FormatException("Unexpected attachment fields.");
        if (calibration)
        {
            Vector(row.GetValueOrDefault("offset_world"), 3);
            Vector(row.GetValueOrDefault("rotation_xyzw"), 4);
        }
        else if (row.GetValueOrDefault("removed") != "true") Source(row.GetValueOrDefault("source"));
        return row;
    }

    static string Source(string? value) => value is "Hmd" or "LeftAim" or "LeftGrip" or "RightAim" or "RightGrip"
        ? value : throw new FormatException("Invalid visual source.");

    static long Revision(string? text, bool allowZero)
    {
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            || text != value.ToString(CultureInfo.InvariantCulture) || (!allowZero && value == 0))
            throw new FormatException("Invalid record revision.");
        return value;
    }

    internal static string Vector(string? text, int count)
    {
        var parts = text?.Split(',');
        if (parts == null || parts.Length != count) throw new FormatException($"Expected {count} components.");
        double sum = 0;
        for (int i = 0; i < count; i++)
        {
            if (parts[i].Contains('\0') || !double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                || !double.IsFinite(n) || Math.Abs(n) > float.MaxValue)
                throw new FormatException("Invalid calibration component.");
            sum += n * n;
            parts[i] = n.ToString("R", CultureInfo.InvariantCulture);
        }
        if (count == 4 && Math.Abs(sum - 1) > 1e-6)
            throw new FormatException("Expected a unit quaternion in XYZW order.");
        return string.Join(',', parts);
    }
}
