#if WINDOWS
using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    internal sealed partial class DesktopLibrary
    {
        DesktopAgentStudio? agentStudio;

        Button BuildAgentStudioButton()
        {
            var button = ActionButton("Agent Studio");
            DesktopTheme.Style(button);
            button.Click += (_, _) =>
            {
                if (agentStudio is { IsDisposed: false }) { agentStudio.Activate(); return; }
                agentStudio = new DesktopAgentStudio(() =>
                {
                    return observedSession is { Run: { } run } target && target.Game == selected
                        ? new(target.Directory, run, ProfilesRoot, target.Game.GameId) : null;
                });
                agentStudio.Show(this);
            };
            return button;
        }
    }
}

internal sealed record DesktopAgentTarget(string Directory, string Run, string StorageRoot, string GameId);

internal sealed class DesktopAgentStudio : Form
{
    readonly Func<DesktopAgentTarget?> selected;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 550 };
    readonly TextBox transcript = ReadOnlyText("Agent transcript", multiline: true);
    readonly TextBox message = new() { Dock = DockStyle.Fill, MaxLength = 8192, AccessibleName = "Message to agent",
        PlaceholderText = "Message the agent" };
    readonly TextBox capturePath = ReadOnlyText("Eye capture path");
    readonly TextBox selection = ReadOnlyText("Selected object", multiline: true);
    readonly Label status = new() { AutoSize = true, MaximumSize = new(760, 0), UseMnemonic = false };
    readonly CheckBox includeEyes = new() { Text = "Include eye view", AutoSize = true };
    readonly Button send = Button("Send"), copy = Button("Copy MCP configuration"), start = Button("Start local agent"),
        stop = Button("Stop local agent");
    readonly ComboBox provider = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110, AccessibleName = "Model provider" };
    readonly PictureBox thumbnail = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "Latest eye capture" };
    Process? bridge;
    DesktopAgentTarget? bridgeTarget;
    DesktopAgentTarget? target;
    string? loadedPath;
    string? bridgeStatus;
    bool stopping;
    bool closeWhenStopped;

    internal DesktopAgentStudio(Func<DesktopAgentTarget?> selected)
    {
        this.selected = selected;
        Text = "Agent Studio";
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(840, 600);
        MinimumSize = new Size(640, 480);
        DesktopTheme.Apply(this);
        foreach (var button in new[] { send, copy, start, stop }) DesktopTheme.Style(button, button == send);
        foreach (var box in new[] { transcript, message, capturePath, selection }) DesktopTheme.Style(box);
        provider.Items.AddRange(["OpenAI", "Anthropic"]);
        provider.SelectedIndex = 0;
        var header = Row(copy, provider, start, stop);
        var composer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3 };
        composer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        composer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        composer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        composer.Controls.Add(message, 0, 0);
        composer.Controls.Add(includeEyes, 1, 0);
        composer.Controls.Add(send, 2, 0);

        var detail = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new(8, 0, 0, 0) };
        detail.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        detail.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));
        detail.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        detail.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        detail.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        detail.Controls.Add(Caption("Selected object"), 0, 0);
        detail.Controls.Add(selection, 0, 1);
        detail.Controls.Add(Caption("Latest eye capture"), 0, 2);
        detail.Controls.Add(thumbnail, 0, 3);
        detail.Controls.Add(capturePath, 0, 4);

        var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        body.Controls.Add(transcript, 0, 0);
        body.Controls.Add(detail, 1, 0);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), ColumnCount = 1, RowCount = 4 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(header, 0, 0);
        root.Controls.Add(body, 0, 1);
        root.Controls.Add(composer, 0, 2);
        root.Controls.Add(status, 0, 3);
        Controls.Add(root);

        timer.Tick += (_, _) => RefreshStudio();
        Shown += (_, _) => { RefreshStudio(); timer.Start(); };
        send.Click += (_, _) => Send();
        message.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            Send();
        };
        copy.Click += (_, _) => CopyConfig();
        start.Click += async (_, _) => await StartBridge();
        stop.Click += async (_, _) => await StopBridge();
        FormClosing += OnClosing;
    }

    static Button Button(string text) => new() { Text = text, AutoSize = true };
    static TextBox ReadOnlyText(string name, bool multiline = false) => new()
    {
        ReadOnly = true, Dock = DockStyle.Fill, Multiline = multiline,
        ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None, AccessibleName = name
    };
    static Label Caption(string name) => new() { Text = name, AutoSize = true, UseMnemonic = false };
    static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        row.Controls.AddRange(controls);
        return row;
    }

    void RefreshStudio()
    {
        try
        {
            var current = selected();
            if (current != target)
            {
                target = current;
                SetThumbnail(null);
                transcript.Clear();
                selection.Clear();
                bridgeStatus = null;
            }
            bool connected = current != null;
            message.Enabled = includeEyes.Enabled = send.Enabled = copy.Enabled = connected;
            start.Enabled = connected && bridge == null && !stopping;
            stop.Enabled = bridge != null && !stopping;
            provider.Enabled = bridge == null && !stopping;
            if (current == null)
            {
                status.Text = bridgeStatus ?? "Launch or select a game with an active VR session.";
                return;
            }
            var files = new AgentSessionFiles(current.Directory);
            var context = files.ReadContext();
            var selectedObject = Field(context, "selected_object");
            selection.Text = selectedObject is { ValueKind: JsonValueKind.Object } obj
                ? string.Join(Environment.NewLine, new[] { TextField(obj, "name"), TextField(obj, "hierarchy_path") }.OfType<string>()).Trim()
                : "";
            if (selection.Text.Length == 0)
                selection.Text = selectedObject is { ValueKind: not JsonValueKind.Null } value ? value.GetRawText() : "No object selected";
            SetThumbnail(files.LatestEyePath());

            var rows = files.RecentChat(true).Select(row => (Row: row, IsUser: true))
                .Concat(files.RecentChat(false).GroupBy(row => TextField(row, "id")).Select(group => (Row: group.Last(), IsUser: false)))
                .OrderBy(item => DateTimeOffset.TryParse(TextField(item.Row, "timestamp_utc"), out var date) ? date : DateTimeOffset.MinValue)
                .TakeLast(150);
            var output = string.Join(Environment.NewLine + Environment.NewLine, rows.Select(item =>
            {
                var label = item.IsUser ? TextField(item.Row, "source") ?? "User" : TextField(item.Row, "role") ?? "Agent";
                var text = TextField(item.Row, "text") ?? "";
                return label + Environment.NewLine + text;
            }));
            if (transcript.Text != output)
            {
                bool follow = transcript.SelectionStart + transcript.SelectionLength == transcript.TextLength;
                int anchor = transcript.SelectionStart, range = transcript.SelectionLength;
                transcript.Text = output;
                if (follow) { transcript.Select(transcript.TextLength, 0); transcript.ScrollToCaret(); }
                else transcript.Select(Math.Min(anchor, transcript.TextLength), range);
            }
            var state = files.ReadState();
            var activity = TextField(state, "agent_activity");
            status.Text = bridgeTarget != null && bridgeTarget != target ? "The local agent is running for another session." :
                bridgeStatus ?? (string.IsNullOrWhiteSpace(activity) ? "Agent " + (TextField(state, "agent_state") ?? "idle") : activity);
        }
        catch (Exception error) when (Expected(error)) { status.Text = error.Message; }
    }

    void SetThumbnail(string? path)
    {
        if (path == loadedPath) return;
        Image? image = null;
        if (path != null)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length <= 12 * 1024 * 1024)
            {
                using var source = Image.FromStream(file);
                if (source.Width <= 8192 && source.Height <= 8192)
                {
                    var factor = Math.Min(1d, 420d / Math.Max(source.Width, source.Height));
                    image = new Bitmap(source, Math.Max(1, (int)(source.Width * factor)), Math.Max(1, (int)(source.Height * factor)));
                }
            }
        }
        thumbnail.Image?.Dispose();
        thumbnail.Image = image;
        capturePath.Text = path ?? "";
        loadedPath = path;
    }

    void Send()
    {
        if (target is not { } current || selected() != current || string.IsNullOrWhiteSpace(message.Text)) return;
        try
        {
            new AgentSessionFiles(current.Directory).SendDesktopMessage(message.Text, includeEyes.Checked);
            message.Clear();
            bridgeStatus = null;
            RefreshStudio();
        }
        catch (Exception error) when (Expected(error)) { status.Text = error.Message; }
    }

    static (string Command, string[] Args) Controller(string operation, DesktopAgentTarget current)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "UGEVR.Controller.exe");
        string[] args = [operation, "--session-dir", current.Directory, "--storage-root", current.StorageRoot, "--game-id", current.GameId];
        return File.Exists(executable) ? (executable, args) :
            ("dotnet", [Path.Combine(AppContext.BaseDirectory, "UGEVR.Controller.dll"), .. args]);
    }

    void CopyConfig()
    {
        if (target is not { } current || selected() != current) return;
        try
        {
            var (command, args) = Controller("mcp", current);
            Clipboard.SetText(JsonSerializer.Serialize(new { mcpServers = new { ugevr = new { command, args } } },
                new JsonSerializerOptions { WriteIndented = true }));
            bridgeStatus = "MCP configuration copied.";
            RefreshStudio();
        }
        catch (Exception error) when (Expected(error)) { status.Text = error.Message; }
    }

    async Task StartBridge()
    {
        if (target is not { } current || selected() != current || bridge != null) return;
        try
        {
            var (command, args) = Controller("agent", current);
            var info = new ProcessStartInfo(command)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true
            };
            foreach (var argument in args) info.ArgumentList.Add(argument);
            info.ArgumentList.Add("--provider");
            info.ArgumentList.Add(provider.SelectedIndex == 1 ? "anthropic" : "openai");
            info.ArgumentList.Add("--stop-on-stdin-eof");
            info.ArgumentList.Add("true");
            var process = Process.Start(info) ?? throw new IOException("The local agent did not start.");
            bridge = process;
            bridgeTarget = current;
            bridgeStatus = null;
            RefreshStudio();
            var errorOutput = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var error = (await errorOutput).Trim();
            bridgeStatus = process.ExitCode == 0 ? "Local agent stopped." : error.Length > 0 ? error : "Local agent exited.";
        }
        catch (Exception error) when (Expected(error)) { bridgeStatus = error.Message; }
        finally
        {
            bridge?.Dispose();
            bridge = null;
            bridgeTarget = null;
            if (!IsDisposed)
            {
                if (closeWhenStopped) Close();
                else RefreshStudio();
            }
        }
    }

    async Task StopBridge()
    {
        if (bridge is not { } process || stopping) return;
        stopping = true;
        stop.Enabled = false;
        try
        {
            process.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { if (!process.HasExited) process.Kill(); }
        }
        catch (Exception error) when (Expected(error)) { bridgeStatus = error.Message; }
        finally { stopping = false; }
    }

    async void OnClosing(object? sender, FormClosingEventArgs args)
    {
        if (bridge == null || args.CloseReason == CloseReason.FormOwnerClosing) return;
        args.Cancel = true;
        closeWhenStopped = true;
        if (!stopping) await StopBridge();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            thumbnail.Image?.Dispose();
            if (bridge is { } process)
            {
                try { process.StandardInput.Close(); }
                catch (Exception error) when (Expected(error)) { }
            }
        }
        base.Dispose(disposing);
    }

    static JsonElement? Field(JsonElement? obj, string key) =>
        obj is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(key, out var field) ? field : null;
    static string? TextField(JsonElement? obj, string key) => Field(obj, key) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;
    static bool Expected(Exception error) => error is IOException or ArgumentException or InvalidOperationException or
        UnauthorizedAccessException or JsonException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException;
}
#endif
