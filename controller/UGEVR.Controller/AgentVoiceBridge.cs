#nullable enable
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace UGEVR.Controller;

internal interface ISpeechToTextProvider
{
    Task<string> TranscribeAsync(string wavPath, CancellationToken cancellationToken);
}

internal interface IVoiceCapture
{
    Task RecordAsync(string wavPath, Func<bool> stop, CancellationToken cancellationToken);
}

// Lives in the controller process. Only an explicit request opens the microphone.
internal sealed class AgentVoiceBridge
{
    private readonly AgentChatIpc chat;
    private readonly IVoiceCapture capture;
    private readonly ISpeechToTextProvider? provider;
    internal string? LastWavPath { get; private set; }

    public AgentVoiceBridge(string sessionDirectory, ISpeechToTextProvider? provider = null, IVoiceCapture? capture = null)
    {
        chat = new(sessionDirectory);
        this.provider = provider;
        this.capture = capture ?? new WaveInCapture();
    }

    public async Task MonitorAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(150));
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            try
            {
                if (chat.ReadState().VoiceRequested)
                    await RunAsync(true, cancellationToken);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or
                InvalidDataException or DecoderFallbackException)
            {
                // A sharing violation or a temporarily malformed state must not kill the agent loop.
                Trace.TraceWarning("Voice request unavailable ({0}).", e.GetType().Name);
            }
        }
    }

    public Task<string?> RecordAndTranscribeAsync(CancellationToken cancellationToken = default) =>
        RunAsync(false, cancellationToken);

    private async Task<string?> RunAsync(bool requested, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string directory = Path.Combine(chat.ChatDirectory, "voice");
        Directory.CreateDirectory(directory);
        using var lease = new FileStream(Path.Combine(directory, "capture.lock"), FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.None);
        if (requested && !chat.ReadState().VoiceRequested) return null;
        LastWavPath = null;
        string path = Path.Combine(directory, $"ptt-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}.wav");
        chat.UpdateState(s => s with { VoiceRequested = true, VoiceState = "listening", VoiceError = null });
        try
        {
            await capture.RecordAsync(path, () => !chat.ReadState().VoiceRequested, token);
            LastWavPath = path;
            chat.UpdateState(s => s with { VoiceRequested = false, VoiceState = "transcribing" });
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(90));
            var stt = provider ?? HttpSpeechProvider.FromEnvironment();
            string text = (await stt.TranscribeAsync(path, deadline.Token)).Trim();
            token.ThrowIfCancellationRequested();
            if (text.Length == 0) throw new InvalidOperationException("No speech recognized. Check your microphone and retry.");
            chat.AppendInbox(text, "vr-voice", true);
            Idle();
            return text;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Idle();
            throw;
        }
        catch (Exception e)
        {
            string error = e switch
            {
                InvalidOperationException => e.Message,
                OperationCanceledException => "Speech recognition timed out.",
                HttpRequestException => "Speech service unavailable. Check UGEVR_STT_URL and credentials.",
                _ => "Voice unavailable. Check microphone access and speech configuration."
            };
            if (LastWavPath != null) error += " Saved voice/" + Path.GetFileName(path);
            chat.UpdateState(s => s with { VoiceRequested = false, VoiceState = "error", VoiceError = error });
            return null;
        }
    }

    private void Idle() => chat.UpdateState(s => s with { VoiceRequested = false, VoiceState = "idle", VoiceError = null });
}

internal sealed class HttpSpeechProvider(HttpClient client, Uri endpoint, string model, string? key) : ISpeechToTextProvider
{
    private static readonly HttpClient Shared = new(new HttpClientHandler { AllowAutoRedirect = false });

    internal static ISpeechToTextProvider FromEnvironment() => Create(Shared, Environment.GetEnvironmentVariable);

    internal static ISpeechToTextProvider Create(HttpClient client, Func<string, string?> get)
    {
        string? url = get("UGEVR_STT_URL")?.Trim().TrimEnd('/');
        string? key = get("OPENAI_API_KEY");
        if (string.IsNullOrEmpty(url))
        {
            if (string.IsNullOrWhiteSpace(key)) return new WindowsSpeechProvider();
            url = "https://api.openai.com";
        }
        if (!url.EndsWith("/audio/transcriptions", StringComparison.OrdinalIgnoreCase))
            url += url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? "/audio/transcriptions" : "/v1/audio/transcriptions";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("Set UGEVR_STT_URL to an HTTP or HTTPS speech endpoint.");
        // Never forward an unrelated OpenAI credential to a custom service.
        if (uri.GetLeftPart(UriPartial.Authority) != "https://api.openai.com") key = get("UGEVR_STT_KEY");
        string? model = get("UGEVR_STT_MODEL");
        return new HttpSpeechProvider(client, uri, string.IsNullOrWhiteSpace(model) ? "whisper-1" : model, key);
    }

    public async Task<string> TranscribeAsync(string wavPath, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(model), "model");
        var audio = new StreamContent(File.OpenRead(wavPath));
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audio, "file", Path.GetFileName(wavPath));
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = form };
        if (!string.IsNullOrWhiteSpace(key)) request.Headers.Authorization = new("Bearer", key);
        using var response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        return json.RootElement.GetProperty("text").GetString() ?? "";
    }
}

internal sealed class WindowsSpeechProvider : ISpeechToTextProvider
{
    private const string Hint = "Install a Windows speech recognizer language pack or set UGEVR_STT_URL.";
    private const string Script = """
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        Add-Type -AssemblyName System.Speech
        $engine = [System.Speech.Recognition.SpeechRecognitionEngine]::new()
        try {
            $engine.LoadGrammar([System.Speech.Recognition.DictationGrammar]::new())
            $engine.SetInputToWaveFile($env:UGEVR_DICTATION_FILE)
            while ($null -ne ($result = $engine.Recognize())) { $result.Text }
        } finally { $engine.Dispose() }
        """;

    public async Task<string> TranscribeAsync(string wavPath, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(Hint);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(Script)));
        start.Environment["UGEVR_DICTATION_FILE"] = wavPath;
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException(Hint);
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(cancellationToken); }
            finally { if (!process.HasExited) process.Kill(true); }
            await errors;
            if (process.ExitCode != 0) throw new InvalidOperationException(Hint);
            return (await output).Trim();
        }
        catch (System.ComponentModel.Win32Exception) { throw new InvalidOperationException(Hint); }
    }
}

internal sealed class WaveInCapture : IVoiceCapture
{
    private const int Rate = 16000, BytesPerSecond = Rate * 2, Capacity = 30 * BytesPerSecond;
    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<WaveHeader>();

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Format, Channels;
        public uint SamplesPerSecond, AverageBytesPerSecond;
        public ushort BlockAlign, BitsPerSample, Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public IntPtr Data;
        public uint Length, Recorded;
        public UIntPtr User;
        public uint Flags, Loops;
        public IntPtr Next;
        public UIntPtr Reserved;
    }

    [DllImport("winmm.dll")] private static extern uint waveInOpen(out IntPtr handle, uint device,
        ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] private static extern uint waveInPrepareHeader(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveInUnprepareHeader(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveInAddBuffer(IntPtr handle, IntPtr header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveInStart(IntPtr handle);
    [DllImport("winmm.dll")] private static extern uint waveInStop(IntPtr handle);
    [DllImport("winmm.dll")] private static extern uint waveInReset(IntPtr handle);
    [DllImport("winmm.dll")] private static extern uint waveInClose(IntPtr handle);

    private static void Check(uint code)
    {
        if (code != 0) throw new InvalidOperationException($"Microphone unavailable ({code}). Check Windows input device and microphone permissions.");
    }

    public async Task RecordAsync(string wavPath, Func<bool> stop, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Microphone capture requires Windows.");
        var format = new WaveFormat { Format = 1, Channels = 1, SamplesPerSecond = Rate,
            AverageBytesPerSecond = BytesPerSecond, BlockAlign = 2, BitsPerSample = 16 };
        Check(waveInOpen(out var handle, uint.MaxValue, ref format, IntPtr.Zero, IntPtr.Zero, 0));
        IntPtr data = IntPtr.Zero, header = IntPtr.Zero;
        bool prepared = false, queued = false;
        try
        {
            // Both pointers must remain stable across awaits until the driver returns the buffer.
            data = Marshal.AllocHGlobal(Capacity);
            header = Marshal.AllocHGlobal((int)HeaderSize);
            Marshal.StructureToPtr(new WaveHeader { Data = data, Length = Capacity }, header, false);
            Check(waveInPrepareHeader(handle, header, HeaderSize));
            prepared = true;
            Check(waveInAddBuffer(handle, header, HeaderSize));
            queued = true;
            Check(waveInStart(handle));
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < TimeSpan.FromSeconds(30) && !stop())
                await Task.Delay(80, cancellationToken);
            Check(waveInStop(handle));
            Check(waveInReset(handle));
            queued = false;
            uint count = Marshal.PtrToStructure<WaveHeader>(header).Recorded;
            if (count is 0 or > Capacity || count % 2 != 0)
                throw new InvalidOperationException("No microphone audio. Check Windows recording settings.");
            var pcm = new byte[count];
            Marshal.Copy(data, pcm, 0, pcm.Length);
            using var file = new FileStream(wavPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            WriteWav(file, pcm);
        }
        finally
        {
            if (queued) waveInReset(handle);
            bool returned = !prepared || waveInUnprepareHeader(handle, header, HeaderSize) == 0;
            // Never free memory still owned by a failing device driver.
            if (waveInClose(handle) == 0 || returned)
            {
                Marshal.FreeHGlobal(header);
                Marshal.FreeHGlobal(data);
            }
        }
    }

    internal static void WriteWav(Stream stream, ReadOnlySpan<byte> pcm)
    {
        if (pcm.Length % 2 != 0 || pcm.Length > Capacity) throw new ArgumentException(nameof(pcm));
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(36 + pcm.Length);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Rate);
        writer.Write(BytesPerSecond);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(pcm.Length);
        writer.Write(pcm);
    }
}
