#if WINDOWS
using System.Drawing;
using System.Windows.Forms;

namespace UGEVR.Frontend;

internal static partial class Program
{
    internal sealed partial class DesktopLibrary
    {
        readonly Button play = ActionButton("Play"), browse = ActionButton("Library"), profiles = ActionButton("Profiles");
        readonly Button expand = ActionButton("Details");
        readonly Button viewSettings = ActionButton("View settings"), back = ActionButton("← Back to library");
        readonly Panel libraryPage = new() { Dock = DockStyle.Fill };
        readonly Panel gamePage = new() { Dock = DockStyle.Fill, AutoScroll = true };
        readonly DesktopBanner banner = new() { Dock = DockStyle.Top };
        readonly Label title = new() { AutoEllipsis = true, UseMnemonic = false, BackColor = Color.Transparent };
        readonly Label badge = new() { AutoSize = true, Padding = new(8, 4, 8, 4), UseMnemonic = false };
        readonly Label brand = new() { AutoSize = true, Text = "UGEVR", Padding = new(40, 6, 12, 6) };
        readonly TextBox search = new() { PlaceholderText = "Search games", AccessibleName = "Search games" };
        readonly FlowLayoutPanel filters = Row();
        readonly Label empty = new() { AutoSize = true, Padding = new(10), UseMnemonic = false };
        readonly Label scanning = Caption("Scanning for games…");
        readonly TextBox details = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            Visible = false, Dock = DockStyle.Top, AccessibleName = "Technical details" };
        readonly FlowLayoutPanel profileActions = Row(), heroActions = Row();
        readonly TableLayoutPanel comfort = new() { AutoSize = true, Dock = DockStyle.Top,
            ColumnCount = 2, Padding = new(20, 6, 20, 10) };
        readonly ToolTip help = new();
        Button? currentTab;
        int libraryScroll;
        string filter = "All";
        bool viewingSettings;

        static Button ActionButton(string text) => new() { AutoSize = true, Text = text };
        static FlowLayoutPanel Row() => new() { AutoSize = true, Dock = DockStyle.Top, Padding = new(20, 5, 20, 5) };
        static Label Caption(string text) => new() { AutoSize = true, Text = text, Margin = new(4, 8, 10, 4), UseMnemonic = false };

        void BuildShell()
        {
            DesktopTheme.Apply(this);
            foreach (var button in new[] { play, browse, profiles, edit, largerText, back,
                viewSettings, expand, exportSupport, recenter, stop })
                DesktopTheme.Style(button);
            foreach (var button in new[] { launch, retryPreflight, toggleVr, add }) DesktopTheme.Style(button, primary: true);
            var header = Row();
            header.BackColor = DesktopTheme.Surface;
            brand.Paint += (_, e) => DesktopArtwork.Mark(e.Graphics,
                new(0, (brand.Height - LogicalToDeviceUnits(26)) / 2, LogicalToDeviceUnits(32), LogicalToDeviceUnits(26)),
                DesktopTheme.Accent);
            header.Controls.Add(brand);
            back.Click += (_, _) => Navigate(browse);
            help.SetToolTip(back, "Back to library (Alt+Left or Esc)");
            header.Controls.Add(back);
            foreach (var button in new[] { play, browse, profiles })
            {
                button.Click += (_, _) => Navigate(button);
                button.FlatAppearance.BorderSize = 0;
                button.Paint += (_, e) =>
                {
                    if (currentTab != button) return;
                    using var pen = new Pen(DesktopTheme.Accent, button.LogicalToDeviceUnits(3));
                    e.Graphics.DrawLine(pen, 6, button.Height - 2, button.Width - 6, button.Height - 2);
                };
                header.Controls.Add(button);
            }
            header.Controls.Add(largerText);
            Shown += (_, _) => search.Focus();
            header.Layout += (_, _) =>
            {
                int room = header.ClientSize.Width - header.Padding.Horizontal - brand.Width - brand.Margin.Horizontal;
                if (back.Visible) room -= back.Width + back.Margin.Horizontal;
                foreach (var item in new[] { browse, profiles, largerText })
                    room -= item.Width + item.Margin.Horizontal;
                play.Margin = new Padding(Math.Max(3, room - play.Width - 4), 3, 3, 3);
            };
            largerText.Click += (_, _) => ChangeTextSize(!ReferenceEquals(Font, largerFont));
            var tools = Row();
            tools.Padding = new(20, 16, 20, 4);
            var heading = Caption("Detected games");
            heading.Font = SectionFont;
            tools.Controls.Add(heading);
            search.Margin = new(14, 8, 10, 4);
            DesktopTheme.Style(search);
            tools.Controls.Add(search);
            tools.Controls.Add(add);
            tools.Controls.Add(scanning);
            search.TextChanged += (_, _) => FilterGames();
            foreach (var name in new[] { "All", "Steam", "Epic", "GOG", "Xbox", "Manual" })
            {
                var chip = ActionButton(name);
                DesktopTheme.Style(chip);
                chip.Click += (_, _) => { filter = name; FilterGames(); };
                filters.Controls.Add(chip);
            }
            games.Controls.Add(empty);
            libraryPage.Controls.AddRange([games, filters, tools]);
            games.ClientSizeChanged += (_, _) => FitTiles();

            heroActions.BackColor = Color.Transparent;
            heroActions.Dock = DockStyle.Bottom;
            heroActions.Padding = new(20, 4, 20, 18);
            heroActions.Controls.AddRange([launch, retryPreflight, expand]);
            banner.Controls.AddRange([title, badge, heroActions]);
            banner.SizeChanged += (_, _) => FitBanner();
            expand.Click += (_, _) =>
            {
                details.Visible = !details.Visible;
                UpdateDetails();
                if (details.Visible) details.Focus();
            };
            DesktopTheme.Style(details);
            profileActions.Controls.Add(edit);
            foreach (var operation in DesktopProfiles.Operations)
            {
                var button = ActionButton(operation);
                DesktopTheme.Style(button);
                button.Click += async (_, _) => await OpenProfiles(operation);
                profileActions.Controls.Add(button);
            }
            var profileRow = Row();
            profileRow.Padding = new(20, 14, 20, 5);
            var profileCaption = Caption("Launch profile");
            profileCaption.Font = SectionFont;
            profileRow.Controls.AddRange([profileCaption, launchProfile, viewSettings]);
            viewSettings.Click += (_, _) => { viewingSettings = !viewingSettings; ShowSettings(); };
            BuildSettings();
            BuildSessionControls();
            gamePage.Controls.AddRange([settings, comfort, profileActions, profileRow, sessionControls, details, banner]);
            banner.TabIndex = tools.TabIndex = 0;
            details.TabIndex = filters.TabIndex = 1;
            profileRow.TabIndex = games.TabIndex = 2;
            comfort.TabIndex = profileActions.TabIndex = 3;
            settings.TabIndex = 4;

            var footer = new Panel { Dock = DockStyle.Bottom, AutoSize = true, BackColor = DesktopTheme.Surface };
            footer.Controls.Add(status);
            status.TextChanged += (_, _) => status.Visible = status.Text.Length != 0;
            status.Visible = false;
            AddSessionBar(footer);
            Controls.AddRange([gamePage, libraryPage, footer, header]);
            header.TabIndex = 0;
            gamePage.TabIndex = libraryPage.TabIndex = 1;
            footer.TabIndex = 2;
            ClientSizeChanged += (_, _) => FitShell();
            DpiChanged += (_, _) => FitShell();

            Navigate(browse);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (currentTab != browse && keyData is (Keys.Alt | Keys.Left) or Keys.BrowserBack or Keys.Escape &&
                ActiveControl is not ComboBox { DroppedDown: true })
            {
                Navigate(browse);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void Navigate(Button tab)
        {
            if (tab != browse && selected == null) return;
            bool returning = currentTab != null && currentTab != browse && tab == browse;
            if (currentTab == browse && tab != browse)
                libraryScroll = -games.AutoScrollPosition.Y;
            currentTab = tab;
            back.Visible = tab != browse;
            ShowSessionControls();
            foreach (var item in new[] { play, browse, profiles })
            {
                if (!SystemInformation.HighContrast)
                {
                    item.BackColor = DesktopTheme.Surface;
                    item.ForeColor = item == tab ? DesktopTheme.Accent : DesktopTheme.Ink;
                }
                item.AccessibleDescription = item == tab ? "Selected tab" : "Open tab";
                item.Invalidate();
            }
            libraryPage.Visible = tab == browse;
            gamePage.Visible = tab != browse;
            if (tab == browse)
            {
                FilterGames();
                if (returning)
                {
                    games.AutoScrollPosition = new Point(0, libraryScroll);
                    if (banner.Tile is { CanFocus: true } tile && games.ClientRectangle.IntersectsWith(tile.Bounds))
                        tile.Focus();
                    else search.Focus();
                    // WinForms scrolls focused buttons fully into view, even partially visible covers.
                    games.AutoScrollPosition = new Point(0, libraryScroll);
                }
                else if (Visible) search.Focus();
                return;
            }
            gamePage.AutoScrollPosition = Point.Empty;
            heroActions.Visible = comfort.Visible = viewSettings.Visible = tab == play;
            profileActions.Visible = tab == profiles;
            var actions = tab == play ? heroActions : profileActions;
            if (expand.Parent != actions) actions.Controls.Add(expand);
            details.Visible = false;
            BindTitle();
            FitBanner();
            ShowSettings();
            if (tab == profiles) edit.Focus();
            else if (launch.CanFocus) launch.Focus();
            else if (retryPreflight.CanFocus) retryPreflight.Focus();
            else expand.Focus();
            if (selected != inspectedGame) _ = InspectSelection();
        }

        static string StoreLabel(string? store) => store switch
        {
            "Epic Games Store" => "Epic", "GOG Galaxy" => "GOG", null => "Manual", _ => store
        };

        void FilterGames()
        {
            games.SuspendLayout();
            int count = 0;
            foreach (var tile in tiles.Values)
            {
                bool match = (filter == "All" || tile.Store == filter) &&
                    tile.Title.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);
                tile.Visible = match;
                if (match) count++;
            }
            foreach (Button chip in filters.Controls)
            {
                chip.AccessibleDescription = filter == chip.Text ? "Selected filter" : "Filter games";
                if (!SystemInformation.HighContrast)
                {
                    chip.FlatAppearance.BorderColor = filter == chip.Text ? DesktopTheme.Accent : DesktopTheme.Edge;
                    chip.ForeColor = filter == chip.Text ? DesktopTheme.Accent : DesktopTheme.Ink;
                }
            }
            empty.Text = tiles.Count == 0 ? "Choose Add game to inspect a game executable." : "No matching games. Try another store or search.";
            empty.Visible = count == 0 && !scanning.Visible;
            FitTiles();
            games.ResumeLayout();
        }

        void FitTiles()
        {
            int width = games.Width - games.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth;
            if (width <= 0) return;
            int columns = Math.Max(1, width / Math.Max(LogicalToDeviceUnits(160), Font.Height * 10));
            games.SuspendLayout();
            foreach (var tile in tiles.Values)
            {
                tile.Width = Math.Max(1, width / columns - tile.Margin.Horizontal);
                tile.FitText();
            }
            games.ResumeLayout();
        }

        void FitShell()
        {
            if (IsDisposed) return;
            status.MaximumSize = new Size(Math.Max(1, ClientSize.Width - 24), 0);
            search.Width = Math.Clamp(ClientSize.Width / 3, LogicalToDeviceUnits(160), LogicalToDeviceUnits(400));
            launchProfile.Width = Math.Max(LogicalToDeviceUnits(245), Font.Height * 14);
            turning.Width = movement.Width = spectator.Width = Math.Max(LogicalToDeviceUnits(154), Font.Height * 9);
            details.Height = Font.Height * 7;
            bool large = ReferenceEquals(Font, largerFont);
            brand.Font = large ? LargeBrand : StandardBrand;
            title.Font = large ? LargeTitle : StandardTitle;
            FitBanner();
            FitTiles();
        }

        static readonly Font SectionFont = new(DefaultFont.FontFamily, 13, FontStyle.Bold);
        static readonly Font StandardBrand = new(DefaultFont.FontFamily, 15, FontStyle.Bold | FontStyle.Italic);
        static readonly Font LargeBrand = new(DefaultFont.FontFamily, 19, FontStyle.Bold | FontStyle.Italic);
        static readonly Font StandardTitle = new(DefaultFont.FontFamily, 29, FontStyle.Bold);
        static readonly Font LargeTitle = new(DefaultFont.FontFamily, 33, FontStyle.Bold);

        void FitBanner()
        {
            int x = LogicalToDeviceUnits(24);
            title.Bounds = new(x, x, Math.Max(1, banner.Width * 62 / 100 - x), title.Font.Height + 6);
            badge.Location = new(x, title.Bottom + 6);
            badge.MaximumSize = new(Math.Max(1, banner.Width - 2 * x), 0);
            int required = badge.Bottom + x + (currentTab == play ? heroActions.PreferredSize.Height : 0);
            banner.Height = Math.Max(required, Math.Min(banner.Width / 4, ClientSize.Height * 2 / 5));
        }

        void BindTitle()
        {
            if (selected == null) return;
            var tile = tiles[selected.Executable];
            if (banner.Tile != tile)
            {
                banner.Tile = tile;
                banner.Invalidate(true);
            }
            _ = LoadBanner(discovered.GetValueOrDefault(selected.Executable));
            title.Text = tile.Title + (currentTab == profiles ? " profiles" : "");
            bool blocked = firstPreflightRefusals.ContainsKey(selected);
            string state = observedSession?.Game == selected ? "Session detected" : blocked ? "Launch blocked" : tile.State;
            // Session polls also run while idle. Assign the final text once so the
            // auto-sized badge doesn't shrink and expand over the banner on every tick.
            var summary = tile.Store + "   ·   " + state +
                (tile.State == "Needs attention" && observedSession?.Game != selected ? "   ·   " + tile.AccessibleDescription : "");
            if (profile != null && currentTab == play)
            {
                var runtime = trackingView?.GetValueOrDefault("requested_runtime") ?? profile.Values["Rendering.Runtime"].Value;
                if (adapterRoute != null) summary += "   ·   " + Display(adapterRoute.Replace('_', ' '));
                var aim = motionSupported ? Friendly(profile.Values["Motion.Aim"].Value) : "unverified";
                summary += $"   ·   VR {Display(runtime)}   ·   6DOF aim {aim}   ·   {activeLaunchChoice?.Label}";
            }
            if (badge.Text != summary)
            {
                badge.Text = summary;
                FitBanner();
            }
            badge.BackColor = blocked || tile.State == "Needs attention" ? DesktopTheme.Restart : DesktopTheme.Live;
            UpdateDetails();
        }

        void ShowSettings()
        {
            settings.Visible = currentTab == profiles || viewingSettings;
            viewSettings.Text = viewingSettings ? "Hide settings" : "View settings";
        }
    }
}
#endif
