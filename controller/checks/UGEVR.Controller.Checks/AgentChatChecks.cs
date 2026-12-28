using System.Net;
using System.Text;
using System.Text.Json;
using UGEVR.Controller;

internal static class AgentChatChecks
{
    internal static async Task Run(string root, Action<bool, string> check)
    {
        var session = Path.Combine(root, "agent");
        var chat = new AgentChatIpc(session);
        check(chat.ReadState() == new AgentChatState() && !chat.ReadNewInbox().Any(), "empty chat session");
        chat.UpdateState(s => s with { OverlayOpen = true, AgentActivity = "inspecting" });
        var first = chat.AppendInbox("Look \"here\"\n🎤", includeEyes: false);
        var reply = chat.AppendOutbox("Done", "tool", "applied", "updated scale");
        check(chat.ReadNewInbox().Single() == first && chat.ReadNewOutbox().Single() == reply &&
            !chat.ReadNewInbox().Any() && !chat.ReadNewOutbox().Any(), "independent JSONL cursors and escape handling");
        var state = chat.ReadState();
        check(state.OverlayOpen && state.LastInboxId == first.Id && state.LastOutboxId == reply.Id &&
            state.UpdatedUtc.Kind == DateTimeKind.Utc, "cursor updates preserve independent fields");
        string inbox = Path.Combine(chat.ChatDirectory, "inbox.jsonl");
        string line = File.ReadAllText(inbox);
        check(line.StartsWith("{\"id\":") && line.Contains("\"include_eyes\":false") &&
            line.Contains("\"capture_id\":null") && line.Contains("\"recording_id\":null"), "wire names and explicit nulls");
        byte[] split = Encoding.UTF8.GetBytes(line.Replace("Look", "é"));
        int cut = Array.IndexOf(split, (byte)0xc3) + 1;
        using (var writer = new FileStream(inbox, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            writer.Write(split, 0, cut);
            writer.Flush();
            check(!chat.ReadNewInbox().Any(), "unterminated UTF-8 record stays pending");
            writer.Write(split, cut, split.Length - cut);
            writer.Write([0xff, 10]);
            writer.Write(Encoding.UTF8.GetBytes("broken\n" + new string('x', 33000) + "\n"));
            writer.Flush();
            check(chat.ReadNewInbox().Single().Text.StartsWith("é"), "partial code point restored and damaged records skipped");
        }
        try { chat.AppendInbox(new string('x', 32768)); throw new Exception("oversize accepted"); }
        catch (InvalidDataException) { }
        Parallel.For(0, 32, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var peer = new AgentChatIpc(session);
            peer.AppendInbox("parallel " + i);
            peer.UpdateState(s => s with { AgentActivity = s.AgentActivity + "." });
        });
        check(chat.ReadNewInbox().Select(m => m.Text).Distinct().Count() == 32 &&
            chat.ReadState().AgentActivity == "inspecting" + new string('.', 32), "concurrent append and state merge");
        File.WriteAllText(inbox, line);
        check(chat.ReadNewInbox().Single() == first, "truncated log resets cursor");
        chat.AppendInbox("Inspect", selectedSelector: JsonSerializer.SerializeToElement(new { path = new[] { "Rig" } }));
        check(chat.ReadNewInbox().Single().SelectedSelector?.GetProperty("path")[0].GetString() == "Rig",
            "structured selection survives controller round trip");

        using var wav = new MemoryStream();
        WaveInCapture.WriteWav(wav, [1, 2, 3, 4]);
        var bytes = wav.ToArray();
        check(bytes.Length == 48 && Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" &&
            BitConverter.ToUInt32(bytes, 4) == 40 && Encoding.ASCII.GetString(bytes, 8, 8) == "WAVEfmt " &&
            BitConverter.ToUInt16(bytes, 20) == 1 && BitConverter.ToUInt16(bytes, 22) == 1 &&
            BitConverter.ToUInt32(bytes, 24) == 16000 && BitConverter.ToUInt32(bytes, 28) == 32000 &&
            BitConverter.ToUInt16(bytes, 32) == 2 && BitConverter.ToUInt16(bytes, 34) == 16 &&
            Encoding.ASCII.GetString(bytes, 36, 4) == "data" && BitConverter.ToUInt32(bytes, 40) == 4 &&
            bytes[47] == 4, "16 kHz mono PCM WAV header and payload");

        var fake = new TestCapture(chat);
        var offline = new TestSpeech(chat);
        var bridge = new AgentVoiceBridge(session, offline, fake);
        check(await bridge.RecordAndTranscribeAsync() == "change scale" && File.Exists(bridge.LastWavPath) &&
            chat.ReadNewInbox().Single() is { Source: "vr-voice", IncludeEyes: true, Text: "change scale" } &&
            chat.ReadState() is { VoiceRequested: false, VoiceState: "idle", OverlayOpen: true, VoiceError: null },
            "offline dictation transitions, preserved recording and delivery");
        offline.Fail = true;
        check(await bridge.RecordAndTranscribeAsync() == null && File.Exists(bridge.LastWavPath) &&
            chat.ReadState() is { VoiceRequested: false, VoiceState: "error" } error &&
            error.VoiceError.Contains(Path.GetFileName(bridge.LastWavPath)) && !chat.ReadNewInbox().Any(),
            "recognizer failure retains WAV and reports saved name");
        fake.Missing = true;
        check(await bridge.RecordAndTranscribeAsync() == null && bridge.LastWavPath == null &&
            chat.ReadState() is { VoiceRequested: false, VoiceState: "error", VoiceError: "No microphone" },
            "no microphone resets request without invoking transcription");
        fake.Missing = false;

        using var client = new HttpClient(new MockWhisper());
        var http = HttpSpeechProvider.Create(client, key => key switch
        {
            "UGEVR_STT_URL" => "http://localhost:1234/v1/",
            "UGEVR_STT_MODEL" => "test-model",
            "OPENAI_API_KEY" => "must-not-forward",
            _ => null
        });
        check(HttpSpeechProvider.Create(client, _ => null) is WindowsSpeechProvider, "offline provider selected without credentials");
        bridge = new AgentVoiceBridge(session, http, fake);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var monitor = bridge.MonitorAsync(timeout.Token);
        chat.UpdateState(s => s with { VoiceRequested = true });
        while (chat.ReadState() is not { VoiceRequested: false, VoiceState: "idle" })
            await Task.Delay(20, timeout.Token);
        timeout.Cancel();
        try { await monitor; } catch (OperationCanceledException) { }
        check(chat.ReadNewInbox().Single().Text == "HTTP speech", "monitor consumes request once via custom multipart endpoint");

        fake.Wait = true;
        using var cancel = new CancellationTokenSource();
        var recording = bridge.RecordAndTranscribeAsync(cancel.Token);
        cancel.Cancel();
        try { await recording; throw new Exception("cancellation ignored"); }
        catch (OperationCanceledException) { }
        check(chat.ReadState() is { VoiceRequested: false, VoiceState: "idle" } && !chat.ReadNewInbox().Any(),
            "cancellation releases microphone state without sending");
        fake.Wait = false;
        using var cloudClient = new HttpClient(new MockWhisper(cloud: true));
        var cloud = HttpSpeechProvider.Create(cloudClient, key => key == "OPENAI_API_KEY" ? "fixture-key" : null);
        bridge = new AgentVoiceBridge(session, cloud, fake);
        check(await bridge.RecordAndTranscribeAsync() == "HTTP speech" && chat.ReadNewInbox().Count == 1,
            "default Whisper route sends the expected token, model and WAV");
    }

    private sealed class TestCapture(AgentChatIpc chat) : IVoiceCapture
    {
        internal bool Missing, Wait;
        public async Task RecordAsync(string path, Func<bool> stop, CancellationToken token)
        {
            if (Missing) throw new InvalidOperationException("No microphone");
            if (stop() || chat.ReadState().VoiceState != "listening") throw new Exception("listening state");
            if (Wait) await Task.Delay(Timeout.Infinite, token);
            chat.UpdateState(s => s with { VoiceRequested = false });
            if (!stop()) throw new Exception("PTT release ignored");
            using var file = File.Create(path);
            WaveInCapture.WriteWav(file, [1, 2]);
        }
    }

    private sealed class TestSpeech(AgentChatIpc chat) : ISpeechToTextProvider
    {
        internal bool Fail;
        public Task<string> TranscribeAsync(string path, CancellationToken token)
        {
            if (chat.ReadState().VoiceState != "transcribing" || !File.Exists(path)) throw new Exception("transcription state");
            if (Fail) throw new InvalidOperationException("Missing recognizer");
            return Task.FromResult("  change scale  ");
        }
    }

    private sealed class MockWhisper(bool cloud = false) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var form = (MultipartFormDataContent)request.Content;
            string origin = cloud ? "https://api.openai.com" : "http://localhost:1234";
            if (request.RequestUri.AbsoluteUri != origin + "/v1/audio/transcriptions" ||
                request.Method != HttpMethod.Post ||
                request.Headers.Authorization?.ToString() != (cloud ? "Bearer fixture-key" : null) ||
                await form.First().ReadAsStringAsync(token) != (cloud ? "whisper-1" : "test-model") ||
                form.Last().Headers.ContentType.MediaType != "audio/wav" ||
                (await form.Last().ReadAsByteArrayAsync(token)).Length != 46)
                throw new Exception("incorrect speech request");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"text\":\"HTTP speech\"}") };
        }
    }
}
