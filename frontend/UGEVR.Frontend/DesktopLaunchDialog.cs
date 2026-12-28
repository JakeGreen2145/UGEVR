#if WINDOWS
using System.Drawing;
using System.Windows.Forms;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal sealed class DesktopLaunchDialog : Form
{
    readonly ToolTip help = new();

    readonly CheckBox? quickSettings;
    readonly QuickSettingsTarget? offeredMenu;
    internal QuickSettingsTarget? QuickSettings => quickSettings?.Checked == true ? offeredMenu : null;

    internal DesktopLaunchDialog(string executable, ProfileResolution profile, IReadOnlyList<string> diagnostics,
        QuickSettingsTarget? offer, Font? font = null, bool deploy = false)
    {
        if (font != null) Font = font;
        Text = "Launch in VR";
        ClientSize = new(700, 520);
        MinimumSize = new(600, 420);
        StartPosition = FormStartPosition.CenterParent;
        DesktopTheme.Apply(this);
        var header = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new(12, 9, 12, 8),
            BackColor = DesktopTheme.Surface,
            Text = Path.GetFileName(executable) + Environment.NewLine + executable + Environment.NewLine + "Launch profile · " +
                (profile.Metadata.GetValueOrDefault("shared_profile") is { } shared && shared != "absent"
                    ? shared + " + personal settings" : "Personal settings and defaults") };
        var list = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new(12, 0, 12, 0) };
        list.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(530, 0),
            Text = deploy
                ? "Temporary setup for this launch. UGEVR will add its loader and VR files beside the game, then remove unchanged files it added when the game exits. Conflicting files stop launch."
                : "Using the existing VR installation. UGEVR will check it before starting the game." });
        if (offer != null)
        {
            offeredMenu = offer;
            quickSettings = new CheckBox { AutoSize = true, Text = offer.IsGeneric ? "Enable in-headset Quick Settings for this launch" : $"Enable {offer.Title} Quick Settings for this launch" };
            list.Controls.Add(quickSettings);
            string controls = offer.SteamAppId == "383870"
                ? "Uses paired Rewired controllers. Aim and pull the right trigger to select."
                : "Adds a Unity Input System gamepad for the paired controllers. Move the right stick to navigate, pull the right trigger to select and click the left trigger to go back.";
            list.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(530, 0),
                Text = offer.IsGeneric
                    ? "Press F10 or click the left stick while pressing the right menu button. Use the arrow keys and Enter, or the right stick and trigger. Save Profile stores live tracking changes for this game."
                    : $"Uses {offer.Preset} to fill unset tracking and render scale values. {controls} " +
                    "Click the right stick to open or close. Paired gameplay input stays neutral until you close and release both hands. " +
                    "In-headset Save Profile writes acknowledged changes to this game's stored profile." });
        }
        foreach (var requirement in new[] { ApplyRequirement.Live, ApplyRequirement.Restart })
        {
            list.Controls.Add(requirement == ApplyRequirement.Live
                ? DesktopTheme.Section("Live (applies immediately)", DesktopTheme.Live)
                : DesktopTheme.Section("Requires game restart", DesktopTheme.Restart));
            foreach (var descriptor in ProfileModel.Settings.Values.Where(setting => setting.Apply == requirement))
            {
                var value = profile.Values[descriptor.Name];
                AddSettingRow(descriptor.Name, $"Next launch: {value.Value}   ({value.Source})",
                    $"{descriptor.Type}. Default {descriptor.DefaultValue}. Source: {value.Source}.");
            }
        }
        list.Controls.Add(DesktopTheme.Section("Pre-launch comfort", DesktopTheme.Surface));
        list.Controls.Add(new Label { AutoSize = true, Text = "This launch route has no gameplay input adapter for these settings." });
        foreach (var setting in DesktopLaunchReview.UnavailableComfort)
            AddSettingRow(setting.Name, "Unavailable (game controls input)", setting.Help);

        void AddSettingRow(string name, string value, string description)
        {
            var row = new TextBox { Multiline = true, ReadOnly = true, Text = $"{name}   {value}",
                AccessibleName = name, AccessibleDescription = description, Margin = new Padding(3, 2, 3, 2) };
            DesktopTheme.Style(row);
            help.SetToolTip(row, description);
            row.Enter += (_, _) => help.Show(row.AccessibleDescription, row, 0, row.Height, 3500);
            row.Leave += (_, _) => help.Hide(row);
            list.Controls.Add(row);
        }
        void FitRows()
        {
            header.MaximumSize = new Size(Math.Max(1, ClientSize.Width), 0);
            int width = Math.Max(1, list.ClientSize.Width - list.Padding.Horizontal -
                SystemInformation.VerticalScrollBarWidth - 8);
            foreach (var row in list.Controls.OfType<TextBox>())
            {
                row.Width = width;
                row.Height = TextRenderer.MeasureText(row.Text, row.Font, new Size(Math.Max(1, width - 10), int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + 8;
            }
        }
        if (quickSettings != null && offer != null)
        {
            var presetValues = offer.LaunchValues(profile);
            quickSettings.CheckedChanged += (_, _) =>
            {
                var values = quickSettings.Checked ? presetValues : profile.Values;
                foreach (var row in list.Controls.OfType<TextBox>())
                {
                    if (row.AccessibleName is not { } name || !values.TryGetValue(name, out var value)) continue;
                    var descriptor = ProfileModel.Settings[name];
                    row.Text = $"{name}   Next launch: {value.Value}   ({value.Source})";
                    row.AccessibleDescription = $"{descriptor.Type}. Default {descriptor.DefaultValue}. Source: {value.Source}.";
                    help.SetToolTip(row, row.AccessibleDescription);
                }
                FitRows();
            };
        }
        ClientSizeChanged += (_, _) => FitRows();

        var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true, Padding = new(8), BackColor = DesktopTheme.Surface };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var launch = new Button { Text = deploy ? "Set up and launch in VR" : "Launch in VR", DialogResult = DialogResult.OK, AutoSize = true };
        var expand = new Button { Text = "Show Details", AutoSize = true };
        var details = new TextBox { Dock = DockStyle.Bottom, Height = 145, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Vertical, Visible = false, Lines = diagnostics.ToArray() };
        DesktopTheme.Style(cancel);
        DesktopTheme.Style(launch, primary: true);
        DesktopTheme.Style(expand);
        DesktopTheme.Style(details);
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
