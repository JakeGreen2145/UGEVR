using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using Ugevr;

static class AgentContextChecks
{
    public static void Run(Action<bool, string> check)
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Json(directory, check);
            Filters(check);
            PinsAndPoses(check);
            Commands(directory, check);
            Png(directory, check);
            Recorder(directory, check);
        }
        finally { Directory.Delete(directory, true); }
    }

    static void Json(string directory, Action<bool, string> check)
    {
        string path = Path.Combine(directory, "context.json");
        var culture = CultureInfo.CurrentCulture;
        const string text = "☃ / \" \n\\\t\0\ud83d\udd0e";
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            new AgentJson().Publish(path);
            new AgentJson { { "name", text }, { "position", new[] { 1.25, double.NaN, double.PositiveInfinity } } }.Publish(path);
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var position = doc.RootElement.GetProperty("position");
            check(doc.RootElement.GetProperty("name").GetString() == text && position[0].GetDouble() == 1.25 &&
                position[1].ValueKind == JsonValueKind.Null && position[2].ValueKind == JsonValueKind.Null,
                "Context uses invariant finite numbers and escaped strings");
            check(AgentJson.Read(path).Get("name", "") == text && !Directory.EnumerateFiles(directory, "*.tmp").Any(),
                "Atomic replacement round trip");
        }
        finally { CultureInfo.CurrentCulture = culture; }
        foreach (string json in new[] { "{\"a\":01}", "{\"a\":true,}", "{\"a\":1,\"a\":2}",
            "{\"a\":[[[[[1]]]]]}", "{\"a\":\"\\q\"}", "{\"a\":1e999}", "{\"a\":1} true", new string(' ', 16385) })
        {
            bool rejected = false;
            try { AgentJson.Parse(json); } catch (FormatException) { rejected = true; }
            check(rejected, "Reject malformed or unbounded agent JSON");
        }
    }

    static void Filters(Action<bool, string> check)
    {
        var query = new AgentSceneQuery(AgentJson.Parse("""
            {"request_id":"\u0041","name_contains":"GUN","component_contains":"render","tag":"Weapon",
             "layer":7,"radius_meters":2.5,"include_inactive":false,"max_results":500,"inspect_selector":null}
            """));
        check(query.Id == "A" && query.Matches("Gun A", true, 7, "Weapon", 2.5) && query.Limit == 100 &&
            query.MatchesComponent("UnityEngine.MeshRenderer") && !query.MatchesComponent("Canvas"), "Query filters");
        check(!query.Matches("Gun", false, 7, "Weapon", 1) && !query.Matches("Gun", true, 6, "Weapon", 1) &&
            !query.Matches("Gun", true, 7, "weapon", 1) && !query.Matches("Gun", true, 7, "Weapon", 3) &&
            !query.Matches("Barrel", true, 7, "Weapon", 1), "Reject mismatched object and inactive nodes");
        for (int i = 0; i < 4096; i++) if (!query.Visit()) throw new Exception("Early query cutoff");
        check(!query.Truncated && !query.Visit() && query.Truncated && query.Scanned == 4096 &&
            AgentSceneQuery.MaxNearby == 48, "Scene node and nearby limits");
        var inspect = new AgentSceneQuery(AgentJson.Parse("""
            {"layer":null,"radius_meters":null,"inspect_selector":{"scene":"S","path":["a/b","x"],"sibling_indices":[0,2]}}
            """));
        check(inspect.MatchesSelector("S", ["a/b", "x"], [0, 2]) &&
            !inspect.MatchesSelector("S", ["a/b", "x"], [0, 1]) && !inspect.MatchesSelector("T", ["a/b", "x"], [0, 2]),
            "Sibling-qualified inspection preserves literal slashes");
    }

    static void PinsAndPoses(Action<bool, string> check)
    {
        var pins = new AgentPins<object>();
        var selection = new object();
        check(!pins.Pin(null) && pins.Pin(selection) && pins.Pin(selection) && pins.Items.Count == 1, "Pin only a unique selection");
        for (int i = 1; i < 16; i++) pins.Pin(new object());
        check(!pins.Pin(new object()) && pins.Pin(selection) && pins.Items.Count == 16, "Pin cap and idempotence");
        check(pins.Items.Remove(selection) && pins.Pin(new object()), "Unpin frees a slot");
        pins.Items.Clear();
        check(pins.Items.Count == 0, "Clear pins");
        check(AgentHand.TryPose(new ActionPose { X = 1, Y = 2, Z = 3, Qx = 1, Qw = 1 }, out var pose) &&
            pose.Position.Z == -3 && pose.Rotation.X < 0 && pose.Rotation.W > 0, "OpenXR hand reflection");
        check(!AgentHand.TryPose(default, out _) && !AgentHand.TryPose(new ActionPose { X = float.NaN, Qw = 1 }, out _),
            "Invalid hand cannot move a target");
    }

    static void Commands(string directory, Action<bool, string> check)
    {
        string run = Guid.NewGuid().ToString();
        var session = new InjectorSession(run, directory, 123) { OpenXrFrame = true };
        Directory.CreateDirectory(session.AgentDirectory);
        File.WriteAllText(Path.Combine(session.AgentDirectory, "quick-action.json"), "{\"action\":\"pick\"}");
        var now = DateTime.UtcNow;
        int revision = 0;
        foreach (var operation in new[] { "context-snapshot", "scene-query", "editor-pin", "editor-unpin",
            "editor-clear-pins", "capture-eyes", "record-start", "record-stop" })
        {
            File.WriteAllText(Path.Combine(directory, "command.txt"),
                $"run_id={run}\nrevision={++revision}\nenabled=true\nextension={operation}\n");
            var command = session.Poll(now.AddSeconds(revision));
            check(command?.Extension == operation, "Flat protocol accepts " + operation);
            session.AcknowledgeExtension(command, true, operation);
        }
        check(AgentJson.Parse(session.TakeQuickAction()).Get("action", "") == "pick" &&
            session.TakeQuickAction() == null, "One-shot quick action coexists with revisioned commands");
        session.Publish(now, "test", true, true, true, 1, true);
        string status = File.ReadAllText(Path.Combine(directory, "injector-status.yaml"));
        check(status.Contains("runtime: 'openxr'") && status.Contains("extension_operation: 'record-stop'"),
            "OpenXR agent operation receipt");
    }

    static void Png(string directory, Action<bool, string> check)
    {
        var path = Path.Combine(directory, "test.png");
        var pixels = Enumerable.Range(1, 12).Select(i => (byte)i).ToArray();
        StoredPng.Write(path, new EyeSnapshot("", 2, 2, pixels));
        var bytes = File.ReadAllBytes(path);
        check(bytes.Take(8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }), "PNG signature");
        using var data = new MemoryStream();
        int offset = 8;
        string type = "";
        while (offset < bytes.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(offset));
            type = Encoding.ASCII.GetString(bytes, offset + 4, 4);
            var body = bytes.AsSpan(offset + 8, length);
            if (type == "IHDR") check(BinaryPrimitives.ReadInt32BigEndian(body) == 2 &&
                BinaryPrimitives.ReadInt32BigEndian(body[4..]) == 2 && body[8] == 8 && body[9] == 2, "PNG dimensions and RGB8");
            if (type == "IDAT") data.Write(body);
            uint crc = uint.MaxValue;
            foreach (byte b in bytes.AsSpan(offset + 4, length + 4))
            {
                crc ^= b;
                for (int i = 0; i < 8; ++i) crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320u;
            }
            check(BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset + 8 + length)) == ~crc, "PNG chunk CRC " + type);
            offset += 12 + length;
        }
        data.Position = 0;
        using var decoded = new MemoryStream();
        using (var z = new ZLibStream(data, CompressionMode.Decompress)) z.CopyTo(decoded);
        check(type == "IEND" && decoded.ToArray().SequenceEqual(new byte[] { 0,7,8,9,10,11,12,0,1,2,3,4,5,6 }),
            "Valid stored stream, Adler checksum, filter and Unity row order");
    }

    static void Recorder(string directory, Action<bool, string> check)
    {
        var defaults = new AgentClip(new AgentJson(), 3);
        check(defaults.Width == 512 && defaults.Stereo && defaults.Fps == 4 && defaults.Seconds == 5 &&
            defaults.Sample(3) && !defaults.Sample(3.24) && defaults.Sample(3.25) && !defaults.Sample(8),
            "Default recording pace and deadline");
        var clip = new AgentClip(AgentJson.Parse("""{"max_width":9999,"max_seconds":60,"target_fps":60,"stereo":false}"""), 0);
        for (int i = 0; i < 40; i++) if (!clip.Sample(i * .15)) throw new Exception("Early clip cutoff");
        check(clip.Width == 1024 && clip.Seconds == 10 && clip.Fps == 10 && !clip.Stereo && !clip.Sample(7),
            "Upper clamps and forty frame cap");
        var low = new AgentClip(AgentJson.Parse("""{"max_width":1,"max_seconds":0,"target_fps":-1}"""), 0);
        check(low.Width == 256 && low.Seconds == 1 && low.Fps == 1, "Lower clamps");

        AgentEyeRecorder.Frame Frame(bool stereo) => new() {
            Width = 1, Height = 1, Rgba = true, Flip = false, Metadata = new AgentJson { { "timestamp_utc", AgentJson.Timestamp() },
                { "fps", 90 }, { "head_pose", new AgentJson() }, { "active_camera", null }, { "selected_object", null } },
            Pixels = stereo ? [[1,2,3,4], [4,5,6,7]] : [[1,2,3,4]]
        };
        var one = new AgentEyeRecorder(directory, null, new EyeCaptureWriter());
        one.Submit(Frame(true));
        check(one.Join(5000) && one.Error == null && File.Exists((string)one.Latest["receipt_json"]) &&
            File.Exists((string)one.Latest["left_png"]) && File.Exists((string)one.Latest["right_png"]), "Stereo receipt and PNGs");
        var worker = new AgentEyeRecorder(directory, clip, new EyeCaptureWriter());
        worker.Submit(Frame(false));
        worker.Stop();
        check(worker.Join(5000) && worker.Error == null && !(bool)worker.Latest["active"], "Recording drains on stop");
        using var manifest = JsonDocument.Parse(File.ReadAllText((string)worker.Latest["manifest_json"]));
        check(manifest.RootElement.GetProperty("frame_count").GetInt32() == 1 &&
            manifest.RootElement.GetProperty("frames")[0].GetProperty("fps").GetInt32() == 90 &&
            File.Exists(Path.Combine(worker.DirectoryPath, "frame-000-eye-0.png")) &&
            !File.Exists(Path.Combine(worker.DirectoryPath, "frame-000-eye-1.png")), "Left-only manifest");
        using var release = new ManualResetEvent(false);
        var stereo = new AgentEyeRecorder(directory, defaults, new EyeCaptureWriter((file, image) =>
        {
            if (!release.WaitOne(5000)) throw new TimeoutException();
            StoredPng.Write(file, image);
        }));
        stereo.Submit(Frame(true));
        check(!stereo.Available && !File.Exists((string)stereo.Latest["manifest_json"]), "No backlog or early manifest");
        release.Set();
        check(SpinWait.SpinUntil(() => stereo.Available, 5000), "Frame writer released both eyes");
        stereo.Submit(Frame(true));
        stereo.Stop();
        check(stereo.Join(5000) && (int)stereo.Latest["frame_count"] == 2 &&
            File.Exists(Path.Combine(stereo.DirectoryPath, "frame-001-eye-0.png")) &&
            File.Exists(Path.Combine(stereo.DirectoryPath, "frame-001-eye-1.png")), "Contiguous stereo recording");
        var failed = new AgentEyeRecorder(directory, null, new EyeCaptureWriter((_, _) => throw new IOException("full")));
        failed.Submit(Frame(true));
        check(failed.Join(5000) && failed.Error == "full" && failed.Latest == null &&
            !File.Exists(Path.Combine(failed.DirectoryPath, "receipt.json")), "No false receipt after failure");
    }
}
