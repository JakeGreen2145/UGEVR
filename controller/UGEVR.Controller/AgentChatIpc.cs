#nullable enable
using System.Text.Json;
using Ugevr;

namespace UGEVR.Controller;

internal sealed record AgentInboxMessage(string Id, DateTime TimestampUtc, string Source, string Text,
    bool IncludeEyes, JsonElement? SelectedSelector, string? CaptureId, string? RecordingId);

internal sealed record AgentOutboxMessage(string Id, DateTime TimestampUtc, string Role, string Text,
    string? ActionSummary, string Status);

internal sealed record AgentChatState(bool OverlayOpen = false, bool VoiceRequested = false,
    string VoiceState = "idle", string? VoiceError = null, string AgentState = "idle",
    string? AgentActivity = null, string? LastInboxId = null, string? LastOutboxId = null,
    DateTime UpdatedUtc = default);

internal sealed class AgentChatIpc
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly string statePath, inboxPath, outboxPath;
    private readonly AgentChatFiles.Tail inbox, outbox;
    internal string ChatDirectory { get; }

    public AgentChatIpc(string sessionDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionDirectory);
        ChatDirectory = Path.Combine(Path.GetFullPath(sessionDirectory), "agent-chat");
        statePath = Path.Combine(ChatDirectory, "state.json");
        inboxPath = Path.Combine(ChatDirectory, "inbox.jsonl");
        outboxPath = Path.Combine(ChatDirectory, "outbox.jsonl");
        inbox = new(inboxPath);
        outbox = new(outboxPath);
    }

    public AgentChatState ReadState()
    {
        if (!File.Exists(statePath)) return new();
        try
        {
            return JsonSerializer.Deserialize<AgentChatState>(AgentChatFiles.Read(statePath), Json)
                ?? throw new JsonException("Expected chat state.");
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    public AgentChatState UpdateState(Func<AgentChatState, AgentChatState> update)
    {
        using var lease = AgentChatFiles.Lock(ChatDirectory, 500);
        return Save(update(ReadState()));
    }

    private AgentChatState Save(AgentChatState state)
    {
        state = state with { UpdatedUtc = DateTime.UtcNow };
        AgentChatFiles.Replace(statePath, JsonSerializer.Serialize(state, Json));
        return state;
    }

    public AgentInboxMessage AppendInbox(string text, string source = "desktop", bool includeEyes = true,
        JsonElement? selectedSelector = null, string? captureId = null, string? recordingId = null)
    {
        if (source is not ("desktop" or "vr-keyboard" or "vr-voice")) throw new ArgumentException(nameof(source));
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        using var lease = AgentChatFiles.Lock(ChatDirectory, 500);
        var message = new AgentInboxMessage(Guid.NewGuid().ToString(), DateTime.UtcNow, source, text,
            includeEyes, selectedSelector, captureId, recordingId);
        AgentChatFiles.Append(inboxPath, JsonSerializer.Serialize(message, Json));
        UpdateCursor(message.Id, true);
        return message;
    }

    public AgentOutboxMessage AppendOutbox(string text, string role = "agent", string status = "idle",
        string? actionSummary = null)
    {
        if (role is not ("agent" or "system" or "tool")) throw new ArgumentException(nameof(role));
        if (status is not ("thinking" or "applied" or "error" or "idle")) throw new ArgumentException(nameof(status));
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        using var lease = AgentChatFiles.Lock(ChatDirectory, 500);
        var message = new AgentOutboxMessage(Guid.NewGuid().ToString(), DateTime.UtcNow, role, text, actionSummary, status);
        AgentChatFiles.Append(outboxPath, JsonSerializer.Serialize(message, Json));
        UpdateCursor(message.Id, false);
        return message;
    }

    private void UpdateCursor(string id, bool incoming)
    {
        // The durable log is authoritative. A failed cursor hint must not
        // make the caller retry a message that was already committed.
        try
        {
            var state = ReadState();
            Save(incoming ? state with { LastInboxId = id } : state with { LastOutboxId = id });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
    }

    public IReadOnlyList<AgentInboxMessage> ReadNewInbox() =>
        Read<AgentInboxMessage>(inbox, m => Guid.TryParse(m.Id, out _) && m.TimestampUtc != default &&
            m.Source is "desktop" or "vr-keyboard" or "vr-voice" && !string.IsNullOrWhiteSpace(m.Text));

    public IReadOnlyList<AgentOutboxMessage> ReadNewOutbox() =>
        Read<AgentOutboxMessage>(outbox, m => Guid.TryParse(m.Id, out _) && m.TimestampUtc != default &&
            m.Role is "agent" or "system" or "tool" && !string.IsNullOrWhiteSpace(m.Text));

    private static List<T> Read<T>(AgentChatFiles.Tail tail, Predicate<T> valid) where T : class
    {
        var result = new List<T>();
        lock (tail)
        {
            tail.ReadNew(line =>
            {
                try
                {
                    if (JsonSerializer.Deserialize<T>(line, Json) is { } message && valid(message)) result.Add(message);
                }
                catch (JsonException) { } // A damaged record must not wedge the stream.
            });
        }
        return result;
    }
}
