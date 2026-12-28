using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Ugevr;

internal static class AgentChatChecks
{
    internal static void Run(Action<bool, string> check)
    {
        string session = Directory.CreateTempSubdirectory("ugevr-chat-").FullName;
        try
        {
            string dir = Directory.CreateDirectory(Path.Combine(session, "agent-chat")).FullName;
            string context = Directory.CreateDirectory(Path.Combine(session, "agent-context")).FullName;
            string state = Path.Combine(dir, "state.json");
            string inbox = Path.Combine(dir, "inbox.jsonl");
            string outbox = Path.Combine(dir, "outbox.jsonl");
            var chat = new AgentChatOverlay(session);
            chat.Poll(0);
            check(!chat.Open, "no implicit chat open");
            File.WriteAllText(state, """{"overlay_open":true,"voice_requested":false,"agent_state":"thinking","agent_activity":"Inspecting \u005bRig\u005d","extra":{"data":[true,2,null]}}""");
            File.WriteAllText(Path.Combine(context, "context.json"),
                """{"selected_object":{"name":"Rig","selector":{"path":["World","\"Rig\""],"sibling_indices":[0,2]}},"latest_recording":{"active":true,"recording_id":"r1"},"latest_capture":{"capture_id":"c1"}}""");
            chat.Poll(.1);
            check(!chat.Open, "throttled file polling");
            chat.Poll(.3);
            check(chat.Open && chat.Agent == "thinking" && chat.Selection == "Rig" && chat.Recording &&
                chat.Activity == "Inspecting [Rig]", "state open request and context");
            chat.Press("MIC PTT");
            using (var merged = JsonDocument.Parse(File.ReadAllText(state)))
                check(chat.Mic && merged.RootElement.GetProperty("extra").GetProperty("data")[1].GetInt32() == 2,
                    "microphone state preserves other writers' fields");
            chat.Press("MIC PTT");
            check(!chat.Mic, "microphone release");
            chat.Press("Q");
            chat.Press("SHIFT");
            chat.Press("W");
            chat.Press("SPACE");
            chat.Press("123");
            chat.Press(chat.Rows[2][2]);
            chat.Press(chat.Rows[3][0]);
            chat.Press("ABC");
            chat.Type("x💻\b\b");
            check(chat.Draft == "qW 3!", "shift, symbols, space and surrogate-safe backspace");
            chat.Press("BKSP");
            chat.Type("\"\\\t");
            chat.Press("SEND");
            using (var message = JsonDocument.Parse(File.ReadAllText(inbox)))
            {
                var m = message.RootElement;
                check(chat.Draft == "" && m.GetProperty("text").GetString() == "qW 3\"\\" &&
                    m.GetProperty("source").GetString() == "vr-keyboard" && m.GetProperty("include_eyes").GetBoolean() &&
                    m.GetProperty("selected_selector").GetProperty("path")[1].GetString() == "\"Rig\"" &&
                    m.GetProperty("capture_id").GetString() == "c1" && m.GetProperty("recording_id").GetString() == "r1" &&
                    m.GetProperty("timestamp_utc").GetDateTime().Kind == DateTimeKind.Utc && m.GetProperty("id").GetGuid() != Guid.Empty,
                    "keyboard JSONL schema and attachments");
            }
            chat.Press("ATTACH EYES");
            chat.Type("No images\r");
            using (var second = JsonDocument.Parse(File.ReadAllLines(inbox)[1]))
                check(!second.RootElement.GetProperty("include_eyes").GetBoolean() &&
                    second.RootElement.GetProperty("capture_id").ValueKind == JsonValueKind.Null, "detach and Enter");
            string reply = """{"timestamp_utc":"2020-01-01T00:00:00Z","role":"tool","text":"a\nb","action_summary":"ok","status":"applied"}""";
            File.WriteAllText(outbox, "{bad}\n" + reply);
            chat.Poll(1);
            check(chat.Lines.Count == 2, "skip malformed and wait for incomplete records");
            File.AppendAllText(outbox, "\n");
            chat.Poll(2);
            check(chat.Lines.Count == 5 && chat.Lines[0].Role == "tool" && chat.Lines[1].Text == "b" &&
                chat.Lines[2].Text == "ok" && chat.Lines[3].Role == "user", "chronological merge and multiline tool summary");
            check(AgentChatOverlay.Wrap("abc defghi\n\nxy", 4).SequenceEqual(new[] { "abc", "defg", "hi", "", "xy" }),
                "word wrapping, hard breaks, and blank lines");
            for (int i = 0; i < 18; ++i) File.AppendAllText(outbox, reply + "\n");
            chat.Poll(3);
            chat.Press("PAGE UP");
            int before = chat.ScrollOffset;
            chat.Type("follow up\n");
            chat.Poll(4);
            check(before > 0 && chat.ScrollOffset == 0, "sending returns to live tail");
            chat.Scroll(5);
            File.AppendAllText(outbox, reply.Replace("2020", "2099") + "\n");
            chat.Poll(5);
            check(chat.ScrollOffset == 8, "incoming messages preserve scrolled view");
            chat.Scroll(500);
            check(chat.ScrollOffset == chat.Lines.Count - AgentChatOverlay.VisibleLines, "bounded scroll");
            chat.Scroll(-500);
            check(chat.ScrollOffset == 0, "scroll to newest");

            var anchor = new RigidPose(new Position(0, 0, AgentChatOverlay.Distance), Orientation.Identity);
            RigidPose Ray(int row, int col) => new RigidPose(new Position(
                (16 + (col + .5) * chat.Pitch(row) - AgentChatOverlay.Width * .5) / AgentChatOverlay.PixelsPerMeter,
                (AgentChatOverlay.Height * .5 - AgentChatOverlay.Top(row) - 20) / AgentChatOverlay.PixelsPerMeter,
                0), Orientation.Identity);
            for (int i = 0; i < chat.Rows.Length; ++i)
                for (int j = 0; j < chat.Rows[i].Length; ++j)
                    check(chat.Hit(anchor, Ray(i, j)) == 16 * i + j, "ray hits key center");
            check(chat.Hit(anchor, new RigidPose(new Position(), Orientation.Yaw(Math.PI))) == -1 &&
                chat.Hit(anchor, default) == -1, "backward and invalid rays miss");
            var ray = Ray(2, 0);
            chat.Controller(anchor, ray, 0, 0, 1);
            check(chat.Draft == "", "opening trigger requires release");
            chat.Controller(anchor, ray, 0, 0, 0);
            chat.Controller(anchor, ray, 0, 0, 1);
            chat.Controller(anchor, ray, 0, 0, 1);
            chat.Controller(anchor, ray, 0, 0, 0);
            chat.Controller(anchor, ray, 1, 0, 0);
            chat.Controller(anchor, ray, 0, 0, 0);
            chat.Controller(anchor, ray, 0, 0, 1);
            check(chat.Draft == "qw", "laser single press and stick navigation");
            chat.Press("CLEAR");
            check(chat.Draft == "", "clear");
            foreach (var (key, action) in new[] { ("CAPTURE EYES", "capture-eyes"), ("REC 5S", "record-toggle"),
                ("PIN SELECTED", "editor-pin"), ("PICK OBJ", "editor-toggle") })
            {
                chat.Press(key);
                using var command = JsonDocument.Parse(File.ReadAllText(Path.Combine(context, "quick-action.json")));
                check(command.RootElement.GetProperty("action").GetString() == action &&
                    command.RootElement.GetProperty("id").GetGuid() != Guid.Empty &&
                    command.RootElement.GetProperty("timestamp_utc").GetDateTime().Kind == DateTimeKind.Utc, "quick action " + key);
            }
            check(chat.IncludeEyes && !chat.Open && !Directory.EnumerateFiles(context, "*.tmp").Any(),
                "capture reattaches eyes and pick releases chat");
            chat.SetOpen(true);
            chat.Poll(6);
            int version = chat.Version;
            chat.Poll(7);
            check(version == chat.Version, "unchanged files leave surface clean");
            File.AppendAllText(outbox,
                "{\"id\":\"stream\",\"timestamp_utc\":\"2099-02-01T00:00:00Z\",\"role\":\"agent\",\"text\":\"par\"}\n" +
                "{\"id\":\"stream\",\"timestamp_utc\":\"2099-02-01T00:00:01Z\",\"role\":\"agent\",\"text\":\"partial\"}\n");
            chat.Poll(8);
            check(chat.Lines.Count(l => l.Id == "stream") == 1 && chat.Lines.Last().Text == "partial",
                "successive snapshots of one reply replace the preceding text");
            version = chat.Version;
            File.SetLastWriteTimeUtc(state, DateTime.UtcNow.AddSeconds(1));
            chat.Poll(9);
            check(version == chat.Version, "unchanged display fields do not dirty the texture");
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 500; ++i)
            {
                chat.Poll(9.01);
                chat.Controller(anchor, ray, 0, 0, 0);
            }
            check(GC.GetAllocatedBytesForCurrentThread() == allocated, "stable frame has no managed allocation");
            using (AgentChatFiles.Lock(dir, 0))
            {
                chat.Type("busy\r");
                check(chat.Draft == "busy" && chat.Error != null, "contended writer preserves the draft");
                chat.SetOpen(false);
            }
            chat.Poll(10);
            using (var closed = JsonDocument.Parse(File.ReadAllText(state)))
                check(!closed.RootElement.GetProperty("overlay_open").GetBoolean() && !chat.Open,
                    "pending close survives contention with another state writer");
        }
        finally { Directory.Delete(session, true); }
    }
}
