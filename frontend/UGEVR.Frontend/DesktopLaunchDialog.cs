#if WINDOWS
using System.Drawing;
using System.Windows.Forms;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal sealed class DesktopLaunchDialog : Form
{
    readonly ToolTip help = new();

    readonly CheckBox? firewatchQuickSettings;
    internal bool FirewatchQuickSettings => firewatchQuickSettings?.Checked == true;

    internal DesktopLaunchDialog(string executable, ProfileResolution profile, IReadOnlyList<string> diagnostics,
        bool offerFirewatchQuickSettings, Font? font = null, bool deploy = false)
    {
        if (font != null) Font = font;
        Text = "Launch in VR";
        ClientSize = new(700, 520);
        MinimumSize = new(600, 420);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(22, 23, 25);
        ForeColor = Color.WhiteSmoke;
        var header = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new(12, 9, 12, 8),
            Text = Path.GetFileName(executable) + Environment.NewLine + executable + Environment.NewLine + "Launch profile · " +
                (profile.Metadata.GetValueOrDefault("shared_profile") is { } shared && shared != "absent"
                    ? shared + " + personal settings" : "Personal settings and defaults") };
        var list = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new(12, 0, 12, 0) };
        list.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(530, 0),
            Text = deploy
                ? "Temporary setup for this launch. UGEVR will add its loader and VR files beside the game, then remove unchanged files it added when the game exits. Conflicting files stop launch."
                : "Using the existing VR installation. UGEVR will check it before starting the game." });
        if (offerFirewatchQuickSettings)
        {
            firewatchQuickSettings = new CheckBox { AutoSize = true, Text = "Enable Firewatch Quick Settings for this launch" };
            list.Controls.Add(firewatchQuickSettings);
            list.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(530, 0),
                Text = "Uses the tested Firewatch rendering preset and paired Rewired controllers. The preset fills unset tracking and render scale values. " +
                    "The panel reserves the right stick click and pauses gameplay input while open. " +
                    "In-headset Save Profile writes acknowledged changes to this game's stored profile." });
        }
        foreach (var requirement in new[] { ApplyRequirement.Live, ApplyRequirement.Restart })
        {
            list.Controls.Add(new Label { AutoSize = true, Text = requirement == ApplyRequirement.Live
                ? "Live" : "Requires game restart" });
            foreach (var descriptor in ProfileModel.Settings.Values.Where(setting => setting.Apply == requirement))
            {
                var value = profile.Values[descriptor.Name];
                AddSettingRow(descriptor.Name, $"{value.Value}   ({value.Source})",
                    $"{descriptor.Type}. Default {descriptor.DefaultValue}. Source: {value.Source}.");
            }
        }
        list.Controls.Add(new Label { AutoSize = true, Text = "Pre-launch comfort" });
        list.Controls.Add(new Label { AutoSize = true, Text = "This launch route has no gameplay input adapter for these settings." });
        foreach (var setting in DesktopLaunchReview.UnavailableComfort)
            AddSettingRow(setting.Name, "Unavailable (game controls input)", setting.Help);

        void AddSettingRow(string name, string value, string description)
        {
            var row = new TextBox { Multiline = true, ReadOnly = true, Text = $"{name}   {value}",
                AccessibleName = name, AccessibleDescription = description,
                BackColor = Color.FromArgb(43, 44, 47), ForeColor = Color.WhiteSmoke };
            help.SetToolTip(row, description);
            row.Enter += (_, _) => help.Show(description, row, 0, row.Height, 3500);
            row.Leave += (_, _) => help.Hide(row);
            list.Controls.Add(row);
        }
        void FitRows()
        {
            header.MaximumSize = new Size(Math.Max(1, ClientSize.Width), 0);
            int width = Math.Max(1, ClientSize.Width - 48);
            foreach (var row in list.Controls.OfType<TextBox>())
            {
                row.Width = width;
                row.Height = TextRenderer.MeasureText(row.Text, row.Font, new Size(Math.Max(1, width - 10), int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + 8;
            }
        }
        ClientSizeChanged += (_, _) => FitRows();

        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true, Padding = new(8) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var launch = new Button { Text = deploy ? "Set up and launch in VR" : "Launch in VR", DialogResult = DialogResult.OK, AutoSize = true,
            BackColor = Color.FromArgb(255, 164, 104), ForeColor = Color.Black };
        var expand = new Button { Text = "Show Details", AutoSize = true };
        var details = new TextBox { Dock = DockStyle.Bottom, Height = 145, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Vertical, Visible = false, Lines = diagnostics.ToArray() };
        expand.Click += (_, _) =>
        {
            details.Visible = !details.Visible;
            expand.Text = details.Visible ? "Hide Details" : "Show Details";
        };
        footer.Controls.Add(cancel);
        footer.Controls.Add(launch);
        footer.Controls.Add(expand);
        Controls.Add(list);
        Controls.Add(details);
        Controls.Add(footer);
        Controls.Add(header);
        FitRows();
        CancelButton = cancel;
        Shown += (_, _) => cancel.Focus();
        Disposed += (_, _) => help.Dispose();
    }
}
#endif
