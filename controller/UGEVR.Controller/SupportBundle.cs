using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace UGEVR.Controller;

internal static partial class Program
{
    static int ExportSupportBundle(Options options)
    {
        options.Allow("session-dir", "expected-run-id", "archive");
        string directory = DirectoryPath(options);
        string run = options.Required("expected-run-id");
        string archive = Path.GetFullPath(options.Required("archive"));
        if (!Path.GetExtension(archive).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a .zip destination.");
        ProfileStore.CheckPath(archive);
        var receipt = ReadReceipt();
        string pid = receipt["process_id"];
        if (!int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out var process) || process <= 0)
            throw new FormatException("The selected session has no recorded process.");

        var timeline = ReadSupportSnapshot(Path.Combine(directory, "injector-timeline.yaml"));
        var heartbeat = ReadSupportSnapshot(Path.Combine(directory, "injector-status.yaml"));
        if (timeline == null && heartbeat == null)
            throw new IOException("No diagnostic snapshots are available for this session.");

        string? transitions = timeline == null ? null : SupportTimeline(timeline, run, pid);
        var eyes = new Dictionary<string, string> { ["schema_version"] = "1" };
        if (heartbeat != null)
        {
            var status = FlatYaml.Parse(heartbeat);
            CheckSupportIdentity(status, run, pid);
            if (status.GetValueOrDefault("runtime") is "openvr" or "openxr")
                eyes["runtime"] = status["runtime"];
            foreach (var key in new[] { "recommended_width", "recommended_height", "eye_width", "eye_height", "submitted_pairs",
                "eye_submit_generation", "eye_submit_frame" })
                if (ulong.TryParse(status.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                    eyes[key] = value.ToString(CultureInfo.InvariantCulture);
            foreach (var key in new[] { "eye_submit_status", "left_submit_error", "right_submit_error" })
                if (int.TryParse(status.GetValueOrDefault(key), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
                    eyes[key] = value.ToString(CultureInfo.InvariantCulture);
        }
        eyes["submit_evidence"] = eyes.ContainsKey("left_submit_error") && eyes.ContainsKey("right_submit_error")
            && eyes.ContainsKey("eye_submit_generation") && eyes.ContainsKey("eye_submit_frame")
            && eyes.ContainsKey("eye_submit_status") ? "last_observed_callback" : "unavailable";
        eyes["compositor_timing"] = eyes["streaming_timing"] = "unavailable";

        string temporary = archive + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                Write("summary.yaml", FlatYaml.Encode(new()
                {
                    ["schema_version"] = "1", ["run_id"] = run,
                    ["timeline"] = transitions == null ? "unavailable" : "included",
                    ["eye_diagnostics"] = heartbeat == null ? "unavailable" : "included"
                }));
                if (transitions != null) Write("timeline.yaml", transitions);
                if (heartbeat != null) Write("eye-diagnostics.yaml", FlatYaml.Encode(eyes));

                void Write(string name, string yaml)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(yaml);
                }
            }
            if (ReadReceipt()["process_id"] != pid)
                throw new IOException("The session process changed during export.");
            File.Move(temporary, archive);
        }
        finally { File.Delete(temporary); }

        FlatYaml.Print(new() { ["operation_result"] = "exported", ["run_id"] = run });
        return 0;

        Dictionary<string, string> ReadReceipt()
        {
            var text = ReadSupportSnapshot(SessionPath(directory)) ?? throw new IOException("The selected session receipt is unavailable.");
            var saved = FlatYaml.Parse(text);
            CheckRun(saved, run);
            if (saved.GetValueOrDefault("schema_version") != "1") throw new FormatException("Invalid session schema.");
            return saved;
        }
    }

    static string? ReadSupportSnapshot(string path)
    {
        ProfileStore.CheckPath(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] bytes = new byte[64 * 1024 + 1];
            int count = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (count == bytes.Length) throw new FormatException("Diagnostic snapshot exceeds 64 KiB.");
            return Encoding.UTF8.GetString(bytes, 0, count);
        }
        catch (FileNotFoundException) { return null; }
    }

    static void CheckSupportIdentity(Dictionary<string, string> snapshot, string run, string pid)
    {
        if (snapshot.GetValueOrDefault("schema_version") != "1" || snapshot.GetValueOrDefault("run_id") != run ||
            snapshot.GetValueOrDefault("process_id") != pid)
            throw new FormatException("A diagnostic snapshot belongs to a different session or schema.");
    }

    static string SupportTimeline(string text, string run, string pid)
    {
        var sections = text.Replace("\r\n", "\n").Split("\nevents:\n", 2, StringSplitOptions.None);
        if (sections.Length != 2) throw new FormatException("Invalid timeline format.");
        var header = FlatYaml.Parse(sections[0]);
        CheckSupportIdentity(header, run, pid);
        var result = new StringBuilder("schema_version: 1\nclock: stopwatch\n");
        foreach (var key in new[] { "ticks_per_second", "capacity", "total", "dropped", "write_failures" })
            result.Append(key).Append(": ").Append(SupportCounter(header, key)).Append('\n');
        var events = sections[1].Split("\n  - sequence: ", StringSplitOptions.None);
        if (events.Length > 128 || !events[0].StartsWith("  - sequence: ", StringComparison.Ordinal))
            throw new FormatException("Invalid bounded timeline events.");
        result.Append("events:\n");
        foreach (var entry in events)
        {
            const string prefix = "  - sequence: ";
            var row = FlatYaml.Parse("sequence: " + (entry.StartsWith(prefix, StringComparison.Ordinal) ? entry[prefix.Length..] : entry)
                .Replace("\n    ", "\n", StringComparison.Ordinal));
            string kind = row.GetValueOrDefault("kind", "");
            string value = row.GetValueOrDefault("value", "");
            switch (kind)
            {
                case "camera": value = "changed"; break;
                case "exception" when value is "NullReferenceException" or "MissingReferenceException" or "other": break;
                case "session" when value is "rendering" or "runtime_ready" or "engine_ready" or "starting": break;
                case "input" when value is "waiting" or "active" or "recovering" or "recovered" or "expired"
                    or "releasing" or "disabled" or "stopped" or "cleanup_unconfirmed" or "unavailable": break;
                default: throw new FormatException("Unknown timeline event.");
            }
            result.Append("  - sequence: ").Append(SupportCounter(row, "sequence")).Append('\n')
                .Append("    kind: ").Append(kind).Append("\n    value: ").Append(value).Append('\n');
            foreach (var key in new[] { "ticks", "generation", "frame", "submitted_pairs", "revision" })
                result.Append("    ").Append(key).Append(": ").Append(SupportCounter(row, key)).Append('\n');
        }
        return result.ToString();
    }

    static string SupportCounter(Dictionary<string, string> fields, string key) =>
        ulong.TryParse(fields.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value.ToString(CultureInfo.InvariantCulture) : throw new FormatException("Invalid diagnostic counter.");
}
