using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Ugevr
{
    // Unity-thread model. The same key rectangles drive rendering, ray hits and stick navigation.
    internal sealed class AgentChatOverlay
    {
        internal const int Width = 1200, Height = 900, VisibleLines = 9, Columns = 56;
        internal const double PixelsPerMeter = 900, Distance = 1.35;
        const int MaxLines = 320, MaxDraft = 2048;
        static readonly string[][] Letters = {
            new[] { "MIC PTT", "CAPTURE EYES", "REC 5S", "PICK OBJ", "PIN SELECTED", "ATTACH EYES" },
            new[] { "PAGE UP", "PAGE DOWN", "CLEAR", "MIC PTT", "SEND", "CLOSE" },
            Keys("QWERTYUIOP"), Keys("ASDFGHJKL"), Keys("ZXCVBNM,.?"),
            new[] { "123", "SHIFT", "SPACE", "BKSP", "SEND" }
        };
        static readonly string[][] Symbols = {
            Letters[0], Letters[1], Keys("1234567890"), Keys("!@#$%^&*()"), Keys("-_+=/:;\"'\\"),
            new[] { "ABC", "SHIFT", "SPACE", "BKSP", "SEND" }
        };
        static readonly string[][] MoreSymbols = {
            Letters[0], Letters[1], Symbols[2], Keys("[]{}<>|~\u0060"), Keys(",.?!\"'/:;\\"),
            Symbols[5]
        };

        internal struct Line
        {
            internal DateTime Time;
            internal string Id, Role, Text;
        }
        internal readonly List<Line> Lines = new List<Line>();
        internal int ScrollOffset { get; private set; }
        internal string Draft { get; private set; } = "";
        internal bool IncludeEyes { get; private set; } = true;
        internal bool Open { get; private set; }
        internal bool Mic { get; private set; }
        internal bool Recording { get; private set; }
        internal string Voice { get; private set; } = "idle";
        internal string Agent { get; private set; } = "idle";
        internal string Selection { get; private set; }
        internal string Error { get; private set; }
        internal string Activity { get; private set; }
        internal int Version { get; private set; }
        internal int Row { get; private set; } = 2;
        internal int Column { get; private set; }
        internal string[][] Rows => symbols ? (shift ? MoreSymbols : Symbols) : Letters;
        bool symbols, shift, armed, stick;
        bool? pendingOpen;
        int lastHit = -1;
        DateTime latestAgent;
        string latestStatus, selector, captureId, recordingId, voiceError;
        AgentChatJson objectSelector;
        internal string Notice => Error ?? voiceError ?? Activity;
        internal string Badge => Agent == "idle" && (latestStatus == "applied" || latestStatus == "error")
            ? latestStatus : Agent;
        readonly string directory, inboxPath, actionPath;
        readonly FileInfo state, context;
        readonly AgentChatFiles.Tail inbox, outbox;
        readonly Action<string> readInbox, readOutbox;
        DateTime stateStamp, contextStamp;
        double nextPoll;

        internal AgentChatOverlay(string session)
        {
            directory = Path.Combine(session, "agent-chat");
            string scene = Path.Combine(session, "agent-context");
            state = new FileInfo(Path.Combine(directory, "state.json"));
            context = new FileInfo(Path.Combine(scene, "context.json"));
            actionPath = Path.Combine(scene, "quick-action.json");
            inboxPath = Path.Combine(directory, "inbox.jsonl");
            inbox = new AgentChatFiles.Tail(inboxPath, true);
            outbox = new AgentChatFiles.Tail(Path.Combine(directory, "outbox.jsonl"), true);
            readInbox = json => Receive(json, true);
            readOutbox = json => Receive(json, false);
        }

        static string[] Keys(string text)
        {
            var keys = new string[text.Length];
            for (int i = 0; i < keys.Length; ++i) keys[i] = text[i].ToString();
            return keys;
        }

        static string Timestamp() => DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        static bool FileError(Exception e) => e is IOException || e is UnauthorizedAccessException ||
            e is FormatException || e is InvalidDataException || e is ArgumentException;

        static readonly AgentChatJson Defaults = AgentChatJson.Parse(
            "{\"overlay_open\":false,\"voice_requested\":false,\"voice_state\":\"idle\",\"voice_error\":null," +
            "\"agent_state\":\"idle\",\"agent_activity\":null,\"last_inbox_id\":null,\"last_outbox_id\":null}");

        static AgentChatJson ReadState(string path) =>
            File.Exists(path) ? AgentChatJson.Parse(AgentChatFiles.Read(path)) : new AgentChatJson();

        void ApplyState(AgentChatJson json)
        {
            bool open = json.Flag("overlay_open"), mic = json.Flag("voice_requested");
            string voice = json.Text("voice_state", "idle"), error = json.Text("voice_error");
            string agent = json.Text("agent_state", "idle"), activity = json.Text("agent_activity");
            if (open != Open || mic != Mic || voice != Voice || error != voiceError || agent != Agent ||
                activity != Activity) ++Version;
            Open = open;
            Mic = mic;
            Voice = voice;
            voiceError = error;
            Agent = agent;
            Activity = activity;
        }

        void UpdateState(Action<AgentChatJson> edit)
        {
            var json = ReadState(state.FullName);
            json.FillMissing(Defaults);
            edit(json);
            json.Set("updated_utc", Timestamp());
            AgentChatFiles.Replace(state.FullName, json.ToString());
            ApplyState(json);
        }

        internal void SetOpen(bool open)
        {
            Disarm();
            Open = open;
            pendingOpen = open;
            ++Version;
            try
            {
                using (AgentChatFiles.Lock(directory, 3))
                    UpdateState(json => {
                        json.Set("overlay_open", open);
                        if (!open) json.Set("voice_requested", false);
                    });
                pendingOpen = null;
                Error = null;
            }
            catch (Exception e) when (FileError(e)) { Error = "Cannot update chat state"; }
        }

        internal void Poll(double now)
        {
            if (now < nextPoll) return;
            nextPoll = now + .25;
            try
            {
                if (pendingOpen.HasValue)
                {
                    SetOpen(pendingOpen.Value);
                    if (pendingOpen.HasValue) return;
                }
                state.Refresh();
                if (state.Exists && stateStamp != state.LastWriteTimeUtc)
                {
                    ApplyState(ReadState(state.FullName));
                    stateStamp = state.LastWriteTimeUtc;
                }
                if (!Open) return;
                inbox.ReadNew(readInbox);
                outbox.ReadNew(readOutbox);
                context.Refresh();
                if (!context.Exists)
                {
                    if (contextStamp != default(DateTime))
                    {
                        Selection = selector = captureId = recordingId = null;
                        objectSelector = null;
                        Recording = false;
                        contextStamp = default(DateTime);
                        ++Version;
                    }
                    return;
                }
                if (contextStamp == context.LastWriteTimeUtc) return;
                var scene = AgentChatJson.Parse(AgentChatFiles.Read(context.FullName, 1024 * 1024));
                var selected = scene.Child("selected_object") ?? scene.Child("selected") ?? scene.Child("selection");
                var recording = scene.Child("latest_recording") ?? scene.Child("recording");
                var capture = scene.Child("latest_capture") ?? scene.Child("capture");
                string name = selected?.Text("name") ?? scene.Text("selected_name") ?? scene.Text("selected_object");
                selector = selected?.Text("selector") ?? scene.Text("selected_selector");
                objectSelector = selected?.Child("selector") ?? scene.Child("selected_selector");
                bool active = scene.Flag("recording") || scene.Flag("recording_active") || recording?.Flag("active") == true;
                recordingId = scene.Text("recording_id") ?? recording?.Text("recording_id") ?? recording?.Text("id");
                captureId = scene.Text("capture_id") ?? capture?.Text("capture_id") ?? capture?.Text("id");
                contextStamp = context.LastWriteTimeUtc;
                if (name != Selection || active != Recording) ++Version;
                Selection = name;
                Recording = active;
            }
            catch (Exception e) when (FileError(e)) { Error = "Chat or context unavailable"; ++Version; }
        }

        void Receive(string line, bool user)
        {
            AgentChatJson json;
            try { json = AgentChatJson.Parse(line); }
            catch (FormatException) { return; }
            string text = json.Text("text"), role = user ? "user" : json.Text("role");
            if (string.IsNullOrEmpty(text) || (role != "agent" && role != "tool" && role != "system" && !user)) return;
            DateTime time;
            if (!DateTime.TryParse(json.Text("timestamp_utc"), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out time)) return;
            if (!user && time >= latestAgent)
            {
                latestAgent = time;
                latestStatus = json.Text("status");
            }
            string summary = json.Text("action_summary");
            if (!string.IsNullOrEmpty(summary)) text += "\n" + summary;
            // Streaming replies may append successive snapshots of one message.
            string id = json.Text("id");
            if (!user && !string.IsNullOrEmpty(id))
                for (int i = Lines.Count - 1; i >= 0; --i)
                    if (Lines[i].Id == id)
                    {
                        if (i >= Lines.Count - ScrollOffset) --ScrollOffset;
                        Lines.RemoveAt(i);
                    }
            int insertion = Lines.Count;
            while (insertion > 0 && Lines[insertion - 1].Time > time) --insertion;
            int previous = insertion;
            foreach (var part in Wrap(text, Columns))
            {
                Lines.Insert(insertion++, new Line { Time = time, Id = id, Role = role, Text = part });
                role = "";
            }
            if (ScrollOffset > 0 && insertion > Lines.Count - ScrollOffset)
                ScrollOffset += insertion - previous;
            if (Lines.Count > MaxLines) Lines.RemoveRange(0, Lines.Count - MaxLines);
            Scroll(0);
        }

        internal static IEnumerable<string> Wrap(string text, int width)
        {
            foreach (var line in text.Replace("\r", "").Replace('\t', ' ').Split('\n'))
            {
                int start = 0;
                while (line.Length - start > width)
                {
                    int split = line.LastIndexOf(' ', start + width, width);
                    if (split <= start) split = start + width;
                    yield return line.Substring(start, split - start);
                    start = split;
                    while (start < line.Length && line[start] == ' ') ++start;
                }
                if (start < line.Length || line.Length == 0) yield return line.Substring(start);
            }
        }

        internal void Scroll(int delta)
        {
            ScrollOffset = Math.Max(0, Math.Min(Lines.Count - VisibleLines, ScrollOffset + delta));
            ++Version;
        }

        internal void Type(string input)
        {
            if (string.IsNullOrEmpty(input)) return;
            foreach (char c in input)
            {
                if (c == '\b' && Draft.Length > 0)
                {
                    int count = Draft.Length >= 2 && char.IsSurrogatePair(Draft, Draft.Length - 2) ? 2 : 1;
                    Draft = Draft.Substring(0, Draft.Length - count);
                }
                else if (c == '\n' || c == '\r') { Send(); break; }
                else if (!char.IsControl(c) && Draft.Length < MaxDraft) Draft += c;
            }
            ++Version;
        }

        void Send()
        {
            if (Draft.Trim().Length == 0) return;
            string id = Guid.NewGuid().ToString();
            var json = new AgentChatJson();
            json.Set("id", id);
            json.Set("timestamp_utc", Timestamp());
            json.Set("source", "vr-keyboard");
            json.Set("text", Draft);
            json.Set("include_eyes", IncludeEyes);
            if (objectSelector != null) json.SetObject("selected_selector", objectSelector);
            else json.Set("selected_selector", selector);
            json.Set("capture_id", IncludeEyes ? captureId : null);
            json.Set("recording_id", IncludeEyes ? recordingId : null);
            try
            {
                using (AgentChatFiles.Lock(directory, 3))
                {
                    AgentChatFiles.Append(inboxPath, json.ToString());
                    Draft = "";
                    Error = null;
                    ScrollOffset = 0;
                    nextPoll = 0;
                    UpdateState(s => s.Set("last_inbox_id", id));
                }
            }
            catch (Exception e) when (FileError(e))
            {
                Error = Draft.Length == 0 ? "Sent. State update failed" : "Send failed. Retry";
            }
        }

        void Action(string name)
        {
            var request = new AgentChatJson();
            request.Set("id", Guid.NewGuid().ToString());
            request.Set("action", name);
            request.Set("timestamp_utc", Timestamp());
            Directory.CreateDirectory(Path.GetDirectoryName(actionPath));
            AgentChatFiles.Replace(actionPath, request.ToString());
        }

        internal void Press(string key)
        {
            Error = null;
            ++Version;
            try
            {
                switch (key)
                {
                    case "CLOSE": SetOpen(false); break;
                    case "MIC PTT":
                        if (Voice == "transcribing") break;
                        using (AgentChatFiles.Lock(directory, 3))
                            UpdateState(s => s.Set("voice_requested", !s.Flag("voice_requested")));
                        break;
                    case "CAPTURE EYES": Action("capture-eyes"); IncludeEyes = true; break;
                    case "REC 5S": Action("record-toggle"); break;
                    case "PICK OBJ": Action("editor-toggle"); SetOpen(false); break;
                    case "PIN SELECTED": Action("editor-pin"); break;
                    case "ATTACH EYES": IncludeEyes = !IncludeEyes; break;
                    case "PAGE UP": Scroll(VisibleLines - 1); break;
                    case "PAGE DOWN": Scroll(1 - VisibleLines); break;
                    case "CLEAR": Draft = ""; break;
                    case "SEND": Send(); break;
                    case "SPACE": Type(" "); break;
                    case "BKSP": Type("\b"); break;
                    case "SHIFT": shift = !shift; break;
                    case "ABC": case "123": symbols = !symbols; shift = false; break;
                    default: Type(shift || symbols ? key : key.ToLowerInvariant()); break;
                }
            }
            catch (Exception e) when (FileError(e)) { Error = "Action failed. Retry"; }
        }

        internal string Label(string key)
        {
            switch (key)
            {
                case "ATTACH EYES": return IncludeEyes ? "ATTACH EYES:ON" : "ATTACH EYES:OFF";
                case "MIC PTT": return Mic ? "STOP MIC" : key;
                case "REC 5S": return Recording ? "STOP REC" : key;
                case "SHIFT": return shift ? "SHIFT ON" : key;
                default: return key;
            }
        }

        internal static int Top(int row) => row == 0 ? 104 : row == 1 ? 518 : 592 + (row - 2) * 76;
        internal static int KeyHeight(int row) => row < 2 ? 56 : 68;
        internal int Pitch(int row) => (Width - 32) / Rows[row].Length;

        internal int Hit(RigidPose anchor, RigidPose aim)
        {
            if (!RecenterPanel.Valid(aim) || !RecenterPanel.Valid(anchor)) return -1;
            var inverse = anchor.Rotation.Inverse();
            var origin = inverse.Rotate(aim.Position - anchor.Position);
            var direction = inverse.Rotate(aim.Rotation.Rotate(new Position(0, 0, 1)));
            if (!(origin.Z < 0 && direction.Z > 1e-6)) return -1;
            var hit = origin + direction * (-origin.Z / direction.Z);
            double x = Width / 2 + hit.X * PixelsPerMeter - 16, y = Height / 2 - hit.Y * PixelsPerMeter;
            if (!(x >= 0 && x < Width - 32)) return -1;
            for (int i = 0; i < Rows.Length; ++i)
            {
                if (y < Top(i) || y >= Top(i) + KeyHeight(i)) continue;
                int pitch = Pitch(i), col = (int)x / pitch;
                if (col < Rows[i].Length && x % pitch < pitch - 6) return i * 16 + col;
            }
            return -1;
        }

        internal void Disarm() { armed = false; lastHit = -1; stick = false; }

        internal void Controller(RigidPose anchor, RigidPose aim, double x, double y, double trigger)
        {
            int hit = Hit(anchor, aim);
            if (hit != lastHit)
            {
                if (hit >= 0)
                {
                    Row = hit / 16;
                    Column = hit % 16;
                    stick = false;
                    ++Version;
                }
                lastHit = hit;
            }
            if (Math.Abs(x) < .3 && Math.Abs(y) < .3 && trigger < .3) { armed = true; return; }
            if (!armed) return;
            if (trigger >= .65)
            {
                armed = false;
                if (stick || hit >= 0) Press(Rows[Row][Column]);
            }
            else if (Math.Max(Math.Abs(x), Math.Abs(y)) >= .7)
            {
                stick = true;
                armed = false;
                if (Math.Abs(y) > Math.Abs(x))
                {
                    double center = (Column + .5) / Rows[Row].Length;
                    Row = (Row + (y > 0 ? -1 : 1) + Rows.Length) % Rows.Length;
                    Column = (int)(center * Rows[Row].Length);
                }
                else Column = (Column + (x > 0 ? 1 : -1) + Rows[Row].Length) % Rows[Row].Length;
                ++Version;
            }
        }
    }
}
