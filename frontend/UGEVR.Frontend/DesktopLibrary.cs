#if WINDOWS
using System.ComponentModel;
using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;

namespace UGEVR.Frontend;

internal static partial class Program
{
    static int ShowDesktopLibrary()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var library = new DesktopLibrary();
        Application.Run(library);
        return 0;
    }

    sealed class DesktopLibrary : Form
    {
        readonly FlowLayoutPanel games = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(16) };
        readonly Button add = new() { Text = "Add game", AutoSize = true, BackColor = Color.FromArgb(255, 164, 104), ForeColor = Color.Black };
        readonly Label status = new() { AutoSize = true, MaximumSize = new Size(740, 0), Padding = new Padding(16, 8, 16, 8) };
        readonly Dictionary<string, Button> tiles = new(StringComparer.OrdinalIgnoreCase);

        internal DesktopLibrary()
        {
            Text = "UGEVR";
            ClientSize = new Size(800, 520);
            MinimumSize = new Size(640, 400);
            BackColor = Color.FromArgb(22, 23, 25);
            ForeColor = Color.WhiteSmoke;
            Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 11);
            var header = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 56, Padding = new Padding(16, 8, 16, 8) };
            header.Controls.Add(new Label { Text = "Game library", AutoSize = true, Padding = new Padding(0, 6, 16, 0) });
            header.Controls.Add(add);
            status.Text = "Choose a game executable to inspect.";
            var footer = new Panel { Dock = DockStyle.Bottom, AutoSize = true };
            footer.Controls.Add(status);
            Controls.Add(games);
            Controls.Add(footer);
            Controls.Add(header);
            add.Click += async (_, _) => await AddGame();
        }

        async Task AddGame()
        {
            using var picker = new OpenFileDialog { Title = "Choose game executable", Filter = "Executables (*.exe)|*.exe", CheckFileExists = true };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            string path = picker.FileName;
            add.Enabled = false;
            status.Text = "Inspecting game…";
            try
            {
                var (exit, output) = await Query("inspect", "--game-exe", path, "--format", "json");
                if (IsDisposed) return;
                using var document = JsonDocument.Parse(output);
                var report = document.RootElement;
                if (exit != 0)
                {
                    string reason = report.TryGetProperty("reason_code", out var code) ? code.ToString() : "file inspection incomplete";
                    status.Text = $"Could not inspect this executable ({Display(reason)}). Check the selected player path and read access.";
                    return;
                }
                if (report.GetProperty("schema_version").GetInt32() != 1 ||
                    report.GetProperty("command").GetString() != "inspect")
                    throw new FormatException("Unexpected game inspection response.");
                bool complete = report.GetProperty("evidence_complete").GetBoolean();
                string summary = complete ? "File inspection complete. Runtime support is unverified." :
                    "File inventory is incomplete. Check game files and permissions.";
                if (!tiles.TryGetValue(path, out var tile))
                {
                    tile = new Button {
                        Text = Display(Path.GetFileNameWithoutExtension(path)), Size = new Size(220, 88),
                        BackColor = Color.FromArgb(43, 44, 47), ForeColor = Color.WhiteSmoke,
                        UseVisualStyleBackColor = false, Margin = new Padding(8)
                    };
                    tile.Click += (_, _) => ShowGame(path, (string)tile.Tag!);
                    tiles.Add(path, tile);
                    games.Controls.Add(tile);
                }
                tile.Tag = summary;
                ShowGame(path, summary);
                tile.Focus();
            }
            catch (Win32Exception)
            {
                if (!IsDisposed) status.Text = "Could not start the controller. Check that .NET 10 is installed and dotnet is available on PATH.";
            }
            catch (Exception error) when (error is IOException or JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
            {
                if (!IsDisposed) status.Text = "Inspection failed. " + Display(error.Message);
            }
            finally
            {
                if (!IsDisposed) add.Enabled = true;
            }
        }

        void ShowGame(string path, string summary) =>
            status.Text = Display(Path.GetFileName(path)) + Environment.NewLine + summary;
    }
}
#endif
