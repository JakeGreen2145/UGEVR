#if WINDOWS
using System.ComponentModel;
using System.Drawing;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Forms;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    static int ShowDesktopLibrary()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var library = new DesktopLibrary();
        Application.Run(library);
        return 0;
    }

    internal sealed partial class DesktopLibrary : Form
    {
        readonly FlowLayoutPanel games = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(18, 6, 18, 12) };
        readonly Button add = new() { Text = "Add game", AutoSize = true };
        readonly Label status = new() { Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(740, 0), Padding = new Padding(16, 8, 16, 8), UseMnemonic = false };
        readonly Button largerText = new() { Text = "&Larger text", AutoSize = true };
        Font? largerFont;
        readonly string DataRoot;
        readonly DesktopLibraryStore library;
        readonly Func<string[], bool, ApproveDesktopLaunch?, Task<int>> launchGame;
        readonly Button edit = new() { Text = "Edit profile", AutoSize = true, Enabled = false };
        readonly Button launch = new() { Text = "Launch in VR", AutoSize = true, Enabled = false };
        readonly Button retryPreflight = new() { Text = "Retry preflight", AutoSize = true, Visible = false };
        readonly Dictionary<LibraryGame, string> firstPreflightRefusals = new();
        LibraryGame? selected;
        string? sessionDirectory;
        string? unconfirmedDirectory;
        bool busy;

        readonly Dictionary<string, DesktopGameTile> tiles = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, SteamUnityGame> discovered = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, StoreUnityGame> otherStores = new(StringComparer.OrdinalIgnoreCase);
        readonly CancellationTokenSource libraryLifetime = new();

        internal DesktopLibrary() : this(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UGEVR"),
            Launch, ScanSteam, StoreGameDiscovery.DiscoverEpic,
            () => StoreGameDiscovery.DiscoverGog(StoreGameDiscovery.GogInstalls()),
            StoreGameDiscovery.DiscoverXbox) { }

        internal DesktopLibrary(string dataRoot) : this(dataRoot, Launch) { }

        internal DesktopLibrary(string dataRoot,
            Func<string[], bool, ApproveDesktopLaunch?, Task<int>> launchGame,
            Func<CancellationToken, ChannelReader<SteamUnityGame>>? scanSteam = null,
            params Func<StoreUnityGame[]>[] storeScans)
        {
            DataRoot = dataRoot;
            library = new(Path.Combine(dataRoot, "Frontend", "library.json"));
            this.launchGame = launchGame;
            Text = "UGEVR";
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            ClientSize = new Size(1040, 680);
            MinimumSize = new Size(760, 520);
            BuildShell();
            ApplyTextSize(DisplayPreferences.LoadLargerDesktopText());
            add.Click += async (_, _) => await AddGame();
            edit.Click += (_, _) => EditSelectedProfile();
            launch.Click += async (_, _) => await LaunchSelected();
            retryPreflight.Click += async (_, _) => await LaunchSelected();
            Shown += async (_, _) => await LoadStoreGames(scanSteam ?? ScanSteam, storeScans);
            Disposed += ReleaseLibrary;
            void ReleaseLibrary(object? sender, EventArgs args)
            {
                Disposed -= ReleaseLibrary;
                libraryLifetime.Cancel();
                libraryLifetime.Dispose();
                foreach (var tile in tiles.Values) tile.Image?.Dispose();
                largerFont?.Dispose();
                help.Dispose();
            }
            try
            {
                var saved = library.Read();
                games.SuspendLayout();
                try
                {
                    foreach (var game in saved.Games) AddTile(game);
                }
                finally { games.ResumeLayout(); }
                FilterGames();
                selected = saved.Games.SingleOrDefault(game => game.Executable == saved.Selected);
                ShowSelection();
            }
            catch (Exception error) when (IsLibraryError(error)) { ShowError(error); }
        }

        void ApplyTextSize(bool larger)
        {
            if (larger)
                Font = largerFont ??= new Font(DefaultFont.FontFamily, DefaultFont.SizeInPoints * 1.35f, DefaultFont.Style);
            else if (largerFont != null)
                Font = DefaultFont;
            largerText.Text = larger ? "&Reset text size" : "&Larger text";
            FitShell();
        }

        void ChangeTextSize(bool larger)
        {
            try
            {
                DisplayPreferences.SaveDesktopText(larger);
                ApplyTextSize(larger);
            }
            catch (Exception error) when (IsLibraryError(error))
            {
                if (!larger) ApplyTextSize(false);
                ShowError(new IOException("Could not save desktop text size. " + error.Message));
            }
        }

        async Task AddGame()
        {
            // Avoid the shell's recent locations, which may include offline shares.
            using var picker = new OpenFileDialog
            {
                Title = "Choose game executable", Filter = "Executables (*.exe)|*.exe",
                CheckFileExists = true, AutoUpgradeEnabled = false, RestoreDirectory = true,
                InitialDirectory = Path.GetPathRoot(Environment.SystemDirectory)
            };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            if (observedSession != null || busy || changingVr) return;
            string path = picker.FileName;
            busy = true;
            RefreshLaunchActions();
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
                discovered.TryGetValue(path, out var steam);
                otherStores.TryGetValue(path, out var store);
                selected = library.Select(path, add: true, discoveredGameId: steam?.GameId ?? store?.GameId, store: SavedStore(store?.Store));
                AddTile(selected);
                ShowSelection();
                inspectedGame = selected;
                PresentInspection(report);
                Navigate(play);
            }
            catch (Win32Exception)
            {
                if (!IsDisposed) status.Text = "Could not start the controller. Check that .NET 10 is installed and dotnet is available on PATH.";
            }
            catch (Exception error) when (IsLibraryError(error))
            {
                if (!IsDisposed) status.Text = "Inspection failed. " + Display(error.Message);
            }
            finally
            {
                busy = false;
                if (!IsDisposed)
                {
                    add.Enabled = true;
                    RefreshLaunchActions();
                    await RefreshSession();
                }
            }
        }

        static string? SteamRoot()
        {
            var injected = Environment.GetEnvironmentVariable("UGEVR_STEAM_ROOT");
            if (injected != null) return injected;
            try
            {
                using var userKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam", writable: false);
                if (userKey?.GetValue("SteamPath") is string path && Path.IsPathFullyQualified(path)) return path;
            }
            catch (Exception error) when (SteamGameDiscovery.Unavailable(error)) { }
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            return string.IsNullOrEmpty(programs) ? null : Path.Combine(programs, "Steam");
        }

        // Single-owner handoff so a decoded Bitmap is disposed on the thread pool
        // even if the WinForms message loop exits while artwork is in flight.
        sealed class ArtworkSlot
        {
            Bitmap? bitmap;
            int closed;

            internal void Store(Bitmap? value)
            {
                if (value == null) return;
                Interlocked.Exchange(ref bitmap, value);
                if (Volatile.Read(ref closed) != 0)
                    Interlocked.Exchange(ref bitmap, null)?.Dispose();
            }

            internal Bitmap? Take()
            {
                if (Interlocked.Exchange(ref closed, 1) != 0) return null;
                return Interlocked.Exchange(ref bitmap, null);
            }

            internal void Dispose()
            {
                Interlocked.Exchange(ref closed, 1);
                Interlocked.Exchange(ref bitmap, null)?.Dispose();
            }
        }

        static ChannelReader<SteamUnityGame> ScanSteam(CancellationToken token)
        {
            // Discover emits at most 256 results. Keep scanning while the UI loads artwork.
            var results = Channel.CreateUnbounded<SteamUnityGame>();
            _ = Task.Run(() =>
            {
                try
                {
                    SteamGameDiscovery.Discover(SteamRoot(), onDetected: game => results.Writer.TryWrite(game), token: token);
                    results.Writer.Complete();
                }
                catch (Exception error) { results.Writer.TryComplete(error); }
            });
            return results.Reader;
        }

        async Task LoadStoreGames(Func<CancellationToken, ChannelReader<SteamUnityGame>> scanSteam,
            Func<StoreUnityGame[]>[] storeScans)
        {
            var token = libraryLifetime.Token;
            try
            {
                FilterGames();
                var saved = library.Read().Games;
                var savedByGameId = new Dictionary<string, string?>(saved.Length, StringComparer.Ordinal);
                foreach (var entry in saved)
                    savedByGameId[entry.GameId] = savedByGameId.TryGetValue(entry.GameId, out var existing) &&
                        !string.Equals(existing, entry.Executable, StringComparison.OrdinalIgnoreCase)
                        ? null : entry.Executable;

                // Each scan resumes on the UI thread as soon as it has results.
                var scans = storeScans.Select(scan => LoadStore(scan, savedByGameId, token)).ToList();
                scans.Add(LoadSteam(scanSteam(token), savedByGameId, token));
                await Task.WhenAll(scans);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (IsLibraryError(error))
            {
                if (!IsDisposed && selected == null && !busy) status.Text = "Store discovery unavailable. Use Add game to select a player.";
            }
            finally
            {
                if (!IsDisposed)
                {
                    scanning.Visible = false;
                    FilterGames();
                }
            }
        }

        async Task LoadSteam(ChannelReader<SteamUnityGame> detected,
            Dictionary<string, string?> savedByGameId, CancellationToken token)
        {
            while (await detected.WaitToReadAsync(token))
            {
                if (IsDisposed || token.IsCancellationRequested) return;
                var pendingArtwork = new List<(SteamUnityGame Game, DesktopGameTile Tile)>();
                games.SuspendLayout();
                try
                {
                    while (detected.TryRead(out var game))
                    {
                        if (savedByGameId.TryGetValue(game.GameId, out var savedExe) &&
                            !string.Equals(savedExe, game.Executable, StringComparison.OrdinalIgnoreCase))
                            continue;
                        otherStores.Remove(game.Executable);
                        discovered[game.Executable] = game;
                        var tile = AddTile(new LibraryGame(game.Executable, game.GameId));
                        tile.Store = "Steam";
                        tile.Text = Display(game.Name);
                        pendingArtwork.Add((game, tile));
                    }
                }
                finally { games.ResumeLayout(); }
                FilterGames();
                BindTitle();
                await LoadArtwork(pendingArtwork, token);
            }
        }

        // Preserve the original Steam > Epic > GOG > Xbox precedence regardless of scan order.
        static int StorePriority(string store) => store switch
        {
            "Epic Games Store" => 0, "GOG Galaxy" => 1, _ => 2
        };

        async Task LoadStore(Func<StoreUnityGame[]> scan,
            Dictionary<string, string?> savedByGameId, CancellationToken token)
        {
            var storeGames = await Task.Run(scan, token);
            if (IsDisposed || token.IsCancellationRequested) return;
            games.SuspendLayout();
            try
            {
                foreach (var game in storeGames)
                {
                    if (discovered.ContainsKey(game.Executable) ||
                        (otherStores.TryGetValue(game.Executable, out var current) &&
                         StorePriority(current.Store) <= StorePriority(game.Store)) ||
                        (savedByGameId.TryGetValue(game.GameId, out var savedExe) &&
                         !string.Equals(savedExe, game.Executable, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    otherStores[game.Executable] = game;
                    var tile = AddTile(new LibraryGame(game.Executable, game.GameId) { Store = game.Store });
                    tile.Store = StoreLabel(game.Store);
                    tile.Text = TileLabel(game.Name, game.Store);
                    tile.FitText();
                }
            }
            finally { games.ResumeLayout(); }

            FilterGames();
            BindTitle();
        }

        async Task LoadArtwork(List<(SteamUnityGame Game, DesktopGameTile Tile)> pendingArtwork, CancellationToken token)
        {
            var inFlight = new List<Task<(DesktopGameTile Tile, ArtworkSlot Slot, CancellationTokenRegistration Registration)>>();
            try
            {
                int maxConcurrency = Math.Clamp(Environment.ProcessorCount, 1, 4);
                int next = 0;
                while (next < pendingArtwork.Count || inFlight.Count > 0)
                {
                    if (IsDisposed || token.IsCancellationRequested) return;
                    while (next < pendingArtwork.Count && inFlight.Count < maxConcurrency)
                    {
                        var (game, tile) = pendingArtwork[next++];
                        var slot = new ArtworkSlot();
                        var registration = token.Register(slot.Dispose);
                        inFlight.Add(Task.Run(() =>
                        {
                            if (!token.IsCancellationRequested)
                                slot.Store(SteamTileArtwork.Load(game));
                            return (tile, slot, registration);
                        }, CancellationToken.None));
                    }
                    var completed = await Task.WhenAny(inFlight);
                    inFlight.Remove(completed);
                    var (targetTile, completedSlot, completedRegistration) = await completed;
                    completedRegistration.Dispose();
                    var artwork = completedSlot.Take();
                    if (artwork == null) continue;
                    if (IsDisposed || targetTile.IsDisposed || token.IsCancellationRequested)
                    {
                        artwork.Dispose();
                        return;
                    }
                    targetTile.Image?.Dispose();
                    targetTile.Image = artwork;
                    targetTile.Invalidate();
                    if (banner.Tile == targetTile && banner.Artwork == null) banner.Invalidate(true);
                }
            }
            finally
            {
                foreach (var task in inFlight)
                    _ = task.ContinueWith(
                        static t =>
                        {
                            if (!t.IsCompletedSuccessfully) return;
                            t.Result.Registration.Dispose();
                            t.Result.Slot.Dispose();
                        },
                        CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        SteamUnityGame? bannerGame;

        async Task LoadBanner(SteamUnityGame? game)
        {
            if (bannerGame == game) return;
            bannerGame = game;
            banner.SetArtwork(null);
            if (game == null) return;

            var slot = new ArtworkSlot();
            var token = libraryLifetime.Token;
            using var registration = token.Register(slot.Dispose);
            await Task.Run(() => slot.Store(SteamTileArtwork.LoadBanner(game)));
            if (token.IsCancellationRequested || bannerGame != game)
                slot.Dispose();
            else
                banner.SetArtwork(slot.Take());
        }

        // The current library schema only accepts Epic and GOG labels. Xbox
        // retains its stable game ID and gets its label from store discovery.
        internal static string? SavedStore(string? store) => store is "Epic Games Store" or "GOG Galaxy" ? store : null;

        static string TileLabel(string name, string? store) =>
            Display(name) + (store == null ? "" : Environment.NewLine + store);

        DesktopGameTile AddTile(LibraryGame game)
        {
            if (tiles.TryGetValue(game.Executable, out var existing)) return existing;
            var tile = new DesktopGameTile
            {
                Text = TileLabel(Path.GetFileNameWithoutExtension(game.Executable), game.Store), Size = new Size(150, 225),
                Store = game.GameId.StartsWith("steam:", StringComparison.Ordinal) ? "Steam" : StoreLabel(game.Store),
                BackColor = DesktopTheme.Card, ForeColor = DesktopTheme.Ink, Margin = new Padding(LogicalToDeviceUnits(6))
            };
            tile.AccessibleDescription = "Open Play to review this game.";
            tile.Click += async (_, _) =>
            {
                if (busy || changingVr) return;
                if (observedSession?.Game == selected && selected != null &&
                    !string.Equals(game.Executable, selected.Executable, StringComparison.OrdinalIgnoreCase))
                {
                    status.Text = "Finish the current game and wait for cleanup before switching games.";
                    Navigate(play);
                    return;
                }
                try
                {
                    discovered.TryGetValue(game.Executable, out var steam);
                    otherStores.TryGetValue(game.Executable, out var store);
                    selected = library.Select(game.Executable, add: steam != null || store != null,
                        discoveredGameId: steam?.GameId ?? store?.GameId, store: SavedStore(store?.Store));
                    ShowSelection();
                    Navigate(play);
                    await RefreshSession();
                }
                catch (Exception error) when (IsLibraryError(error))
                {
                    if (!IsDisposed) ShowError(error);
                }
            };
            tiles.Add(game.Executable, tile);
            games.Controls.Add(tile);
            tile.FitText();
            return tile;
        }

        void ShowSelection(string? summary = null)
        {
            if (supportSession?.Game != selected) supportSession = null;
            ReadSpectatorChoice();
            foreach (var (exe, tile) in tiles)
            {
                tile.Selected = string.Equals(exe, selected?.Executable, StringComparison.OrdinalIgnoreCase);
                tile.Invalidate();
            }
            if (banner.Tile != (selected == null ? null : tiles[selected.Executable]))
            {
                inspectionVersion++;
                inspectedGame = null;
                inspection = "";
                adapterRoute = null;
                inspectionBuild = null;
                profileError = sessionError = "";
                motionSupported = false;
                ShowConnection("Checking for a VR session…");
                details.Visible = false;
                viewingSettings = false;
            }
            status.Text = summary ?? "";
            BindTitle();
            BindProfile();
            RefreshLaunchActions();
        }

        void ShowPreflightRefusal(LibraryGame game, IOException error)
        {
            if (IsDisposed) return;
            var message = Display(error.Message);
            firstPreflightRefusals.TryAdd(game, message);
            sessionError = message;
            ShowSelection("Launch blocked. Check Details, correct the problem and choose Retry preflight.");
        }

        void RefreshLaunchActions()
        {
            add.Enabled = !busy && !changingVr && observedSession == null;
            bool canAct = selected != null && !busy && !changingVr;
            spectator.Enabled = canAct;
            exportSupport.Visible = supportSession != null;
            exportSupport.Enabled = canAct && !exportingSupport && supportSession is { } support && support.Game == selected;
            bool canRetry = selected != null && sessionDirectory == null && firstPreflightRefusals.ContainsKey(selected);
            profiles.Enabled = play.Enabled = canAct;
            profileActions.Enabled = edit.Enabled = canAct;
            canAct &= observedSession?.Game != selected;
            launchProfile.Enabled = canAct && profile != null;
            turning.Enabled = movement.Enabled = canAct && motionSupported && profile != null;
            retryPreflight.Visible = canRetry;
            retryPreflight.Enabled = canAct && canRetry;
            launch.Visible = !canRetry && observedSession?.Game != selected;
            launch.Enabled = canAct && !canRetry;
            recenter.Visible = action is { Resume: false, RecoverCancelled: false };
            ShowSessionControls();
            stop.Visible = stopTarget != null;
            recenter.Enabled = stop.Enabled = !readingSession && !changingVr && !busy;
            BindTitle();
        }

        internal static bool IsLibraryError(Exception error) =>
            error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
                or FormatException or ArgumentException or KeyNotFoundException or Win32Exception;

        void ShowError(Exception error)
        {
            sessionError = Display(error.Message);
            status.Text = selected == null ? sessionError : "Could not complete the request. Check Details and try again.";
            UpdateDetails();
        }

        void EditSelectedProfile()
        {
            if (busy || selected is not { } game) return;
            try
            {
                var store = new ProfileStore(Path.Combine(DataRoot, "profiles"), game.GameId);
                using var dialog = new Form { Text = "Edit game profile", ClientSize = new Size(780, 570), MinimumSize = new Size(480, 360), Padding = new Padding(12),
                    StartPosition = FormStartPosition.CenterParent, AutoScaleMode = AutoScaleMode.Dpi };
                if (ReferenceEquals(Font, largerFont)) dialog.Font = Font;
                DesktopTheme.Apply(dialog);
                var target = new TextBox { Dock = DockStyle.Top, ReadOnly = true,
                    AccessibleName = "Profile executable", Text = Display(game.Executable) };
                var setting = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList,
                    BackColor = DesktopTheme.Card, ForeColor = DesktopTheme.Ink };
                DesktopTheme.Style(setting);
                ProfileSetting[] descriptors = [];
                setting.AccessibleName = "Profile setting";
                var categories = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
                var choices = Choice("Setting options");
                choices.Dock = DockStyle.Top;
                DesktopTheme.Style(choices);
                var hint = DesktopTheme.Section("", DesktopTheme.Card);
                hint.Dock = DockStyle.Top;
                hint.UseMnemonic = false;
                var value = new TextBox { Dock = DockStyle.Top, AccessibleName = "Profile value" };
                DesktopTheme.Style(target);
                DesktopTheme.Style(value);
                var effect = new Label { Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(550, 0), Padding = new Padding(4),
                    AccessibleName = "Effect of saving this setting" };
                var evidence = new Label { Dock = DockStyle.Top, AutoSize = true, MaximumSize = new Size(550, 0), Padding = new Padding(4),
                    AccessibleName = "Injector acknowledgment" };
                var plan = new DesktopSavedPlan();
                var reviewPlan = new Button { Text = "&Review saved plan", AutoSize = true };
                var save = new Button { Text = "Save profile", AutoSize = true };
                var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, BackColor = DesktopTheme.Surface };
                DesktopTheme.Style(save, primary: true);
                DesktopTheme.Style(reviewPlan);
                actions.Controls.Add(save);
                actions.Controls.Add(reviewPlan);
                var done = ActionButton("Done");
                DesktopTheme.Style(done);
                done.DialogResult = DialogResult.Cancel;
                dialog.CancelButton = done;
                actions.Controls.Add(done);
                var resolved = store.Resolve(null, null);
                void RefreshEvidence()
                {
                    if (setting.SelectedIndex < 0 || selected != game) { evidence.Text = ""; return; }
                    var key = descriptors[setting.SelectedIndex].Name;
                    var saved = resolved.Values[key].Value;
                    string state = value.Text == saved ? "" : $"Unsaved edit: {Display(value.Text)}. ";
                    if (CurrentValue(key) is { } current) state += $"Current session: {Display(current)}. ";
                    var acknowledged = DesktopTrackingEvidence.Read(game, trackingView, key, resolved, DateTime.UtcNow);
                    evidence.Text = state + "Saved for next launch: " + saved +
                        (acknowledged == null ? "" : Environment.NewLine + acknowledged);
                }
                value.TextChanged += (_, _) => RefreshEvidence();
                choices.SelectedIndexChanged += (_, _) =>
                {
                    if (choices.SelectedItem is string option) value.Text = option;
                };
                setting.SelectedIndexChanged += (_, _) =>
                {
                    if (setting.SelectedIndex < 0) return;
                    var descriptor = descriptors[setting.SelectedIndex];
                    var options = DesktopProfileEdit.Choices(descriptor);
                    choices.Items.Clear();
                    choices.Items.AddRange(options);
                    choices.Visible = options.Length > 0;
                    value.Visible = options.Length == 0;
                    hint.Text = DesktopProfileEdit.Hint(descriptor) +
                        (descriptor.DefaultValue == "plugin" ? "  ·  plugin = game default" : "");
                    value.Text = resolved.Values[descriptor.Name].Value;
                    choices.SelectedItem = value.Text;
                    effect.Text = DesktopProfileEdit.SaveEffect(descriptor);
                    effect.BackColor = descriptor.Apply == ApplyRequirement.Live ? DesktopTheme.Live : DesktopTheme.Restart;
                    RefreshEvidence();
                };
                var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
                body.Controls.AddRange([plan, evidence, effect, choices, value, hint, setting, categories, target]);
                dialog.Controls.Add(body);
                dialog.Controls.Add(actions);
                body.ClientSizeChanged += (_, _) =>
                    hint.MaximumSize = effect.MaximumSize = evidence.MaximumSize =
                        new Size(Math.Max(1, body.ClientSize.Width - SystemInformation.VerticalScrollBarWidth), 0);
                void SelectCategory(string category)
                {
                    setting.Items.Clear();
                    descriptors = ProfileModel.Settings.Values
                        .Where(entry => category == "All" || DesktopProfileEdit.Category(entry.Name) == category)
                        .OrderBy(entry => entry.Apply).ThenBy(entry => entry.Name).ToArray();
                    foreach (var descriptor in descriptors)
                        setting.Items.Add(DesktopProfileEdit.Label(descriptor));
                    setting.SelectedIndex = 0;
                    foreach (Button button in categories.Controls)
                    {
                        button.AccessibleDescription = button.Text == category ? "Selected category" : "Show settings";
                        if (!SystemInformation.HighContrast)
                            button.FlatAppearance.BorderColor = button.Text == category ? DesktopTheme.Accent : DesktopTheme.Edge;
                    }
                }
                foreach (var category in new[] { "All", "Runtime && Graphics", "Motion && Interaction", "HUD && Tracking" })
                {
                    var button = ActionButton(category);
                    DesktopTheme.Style(button);
                    button.Click += (_, _) => SelectCategory(category);
                    categories.Controls.Add(button);
                }
                SelectCategory("All");
                ProfileResolution ReadSaved()
                {
                    if (!Directory.Exists(store.Root)) throw new IOException("The selected profile store is unavailable.");
                    return store.Resolve(null, null);
                }
                reviewPlan.Click += async (_, _) =>
                {
                    save.Enabled = reviewPlan.Enabled = false;
                    plan.ShowMessage("Reviewing saved settings against the selected session...");
                    try
                    {
                        if (trackingDirectory is not { } directory || trackingView is not { } start)
                            throw new IOException("A verified running VR session is required.");
                        var identity = Identify(start);
                        var revision = RequireActive(start, "Review saved plan");
                        string[] selection = ["--session-dir", directory, "--storage-root", store.Root, "--game-id", game.GameId];
                        var (exit, text) = await Query(["profile", "preview", .. selection]);
                        if (dialog.IsDisposed || IsDisposed || selected != game) return;
                        var preview = FlatYaml.Parse(text);
                        if (exit != 0)
                            throw new IOException(preview.GetValueOrDefault("error", "Profile preview refused."));
                        var current = await ReadStatus(directory, identity);
                        if (dialog.IsDisposed || IsDisposed || selected != game) return;
                        if (trackingDirectory != directory || RequireActive(current, "Review saved plan") != revision ||
                            !DesktopLaunchReview.Matches(resolved, ReadSaved()))
                            throw new IOException("The saved plan or session changed. Reopen the editor and review again.");
                        bool ConfirmApply(string changes) => DesktopSavedPlan.Confirm(dialog, Display(game.Executable), changes);
                        if (!plan.ShowResult(preview, current, resolved, DateTime.UtcNow, ConfirmApply)) return;
                        if (dialog.IsDisposed || IsDisposed || selected != game) return;
                        if (trackingDirectory != directory || !DesktopLaunchReview.Matches(resolved, ReadSaved()))
                            throw new IOException("The saved plan or session changed. Reopen the editor and review again.");
                        string digest = preview["plan_sha256"];
                        await plan.ApplyConfirmed(() => ApplyReviewedProfile(selection, directory, identity, revision, digest),
                            preview.GetValueOrDefault("restart_fields") is { Length: > 0 });
                    }
                    catch (Exception error) when (IsLibraryError(error))
                    {
                        if (!dialog.IsDisposed) plan.ShowMessage("Saved plan unavailable. " + Display(error.Message));
                    }
                    finally { if (!dialog.IsDisposed) save.Enabled = reviewPlan.Enabled = true; }
                };
                string? savedSummary = null;
                save.Click += (_, _) =>
                {
                    try
                    {
                        const string scope = "personal";
                        var descriptor = descriptors[setting.SelectedIndex];
                        string key = descriptor.Name;
                        string next = ProfileModel.Validate(key, value.Text);
                        var preview = store.PreviewEdit(scope, key, next);
                        if (MessageBox.Show(dialog, $"{key}: {preview.Before.Value} → {preview.After.Value}\nSave profile for {Display(game.Executable)}?\n\n{DesktopProfileEdit.SaveEffect(descriptor)}",
                            "Review profile change", MessageBoxButtons.OKCancel, MessageBoxIcon.Question,
                            MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                        if (store.PreviewEdit(scope, key, next) != preview)
                            throw new IOException("The profile changed during review. Review the change again.");
                        store.Edit(scope, preview.Revision, key, next, false);
                        savedSummary = DesktopProfileEdit.Saved(descriptor, preview.After.Value);
                        resolved = ReadSaved();
                        value.Text = next;
                        plan.ShowMessage(savedSummary);
                        RefreshEvidence();
                    }
                    catch (Exception error) when (IsLibraryError(error))
                    {
                        MessageBox.Show(dialog, Display(error.Message), "Could not save profile");
                    }
                };
                refreshTrackingEvidence = () =>
                {
                    plan.InvalidateIfChanged(trackingView, DateTime.UtcNow, ReadSaved);
                    RefreshEvidence();
                };
                try { dialog.ShowDialog(this); }
                finally { refreshTrackingEvidence = null; }
                if (savedSummary != null) ShowSelection(savedSummary);
            }
            catch (Exception error) when (IsLibraryError(error)) { ShowError(error); }
        }

        async Task LaunchSelected()
        {
            if (selected is not { } game || busy || changingVr || observedSession?.Game == game) return;
            busy = true;
            add.Enabled = false;
            ShowConnection("Checking for an existing session…");
            ShowSelection("Checking the game and its VR setup…");
            try
            {
                if (sessionDirectory != null)
                {
                    var prior = await ReadStatus(sessionDirectory, null);
                    if (prior.GetValueOrDefault("cleanup_complete") != "true" &&
                        !DesktopSessionDiscovery.RecoveredAfterCrash(sessionDirectory, prior))
                        throw new IOException("The previous launch is still running or awaiting cleanup. Check its session before trying again.");
                    sessionDirectory = null;
                }
                var sessions = Path.Combine(DataRoot, "sessions");
                if (Directory.Exists(sessions))
                {
                    await foreach (var (existing, saved) in DesktopSessionDiscovery.Find(sessions, game, () => IsDisposed))
                    {
                        if (saved.GetValueOrDefault("cleanup_complete") == "true")
                            throw new IOException(DesktopSessionDiscovery.RecoveryMessage(existing));
                        throw new IOException($"This game has an unfinished session. Check {existing} before relaunching.");
                    }
                    if (IsDisposed) return;
                }
                var directory = Path.Combine(sessions, Guid.NewGuid().ToString("D"));
                var profilesRoot = ProfilesRoot;
                var arguments = DesktopLaunchReview.Arguments(game, directory, profilesRoot);
                int result = await launchGame(arguments, false, (executable, build, diagnostics, deployment) =>
                {
                    if (IsDisposed || selected != game) return null;
                    if (!string.Equals(executable, game.Executable, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The inspected executable does not match the selected game.");
                    var resolved = DesktopLaunchReview.Resolve(profilesRoot, game, build);
                    if (firstPreflightRefusals.TryGetValue(game, out var first))
                        diagnostics = ["First preflight refusal: " + first, .. diagnostics];
                    using var review = new DesktopLaunchDialog(executable, resolved, diagnostics,
                        DesktopLaunchReview.OfferQuickSettings(game, build, resolved),
                        ReferenceEquals(Font, largerFont) ? Font : null, deploy: deployment != null,
                        motionSupported: diagnostics.Contains("Adapter route: " + AdapterLaunch.MonoCandidate));
                    if (review.ShowDialog(this) != DialogResult.OK || selected != game) return null;
                    if (!DesktopLaunchReview.Matches(resolved, DesktopLaunchReview.Resolve(profilesRoot, game, build)))
                        throw new IOException("The profile changed during review. Reopen Launch in VR.");
                    try { deployment?.Verify(); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                    {
                        throw new LaunchPreflightRefusal("Check the extracted UGEVR package. " + error.Message);
                    }
                    ProfileStore.CheckPath(profilesRoot);
                    Directory.CreateDirectory(profilesRoot);
                    sessionDirectory = unconfirmedDirectory = directory;
                    supportSession = null;
                    ShowConnection("Starting the game and waiting for VR rendering…");
                    return new DesktopLaunchApproval(resolved.LaunchDigest(game.GameId, build), review.QuickSettings);
                });
                if (IsDisposed) return;
                if (sessionDirectory == directory) observedSession = (game, directory, null);
                if (result == 0) unconfirmedDirectory = null;
                var outcome = result switch
                {
                    0 => "Exit the game normally when finished. Wait for cleanup before launching again.",
                    2 when sessionDirectory == null => "Launch cancelled.",
                    4 => $"VR startup timed out. The game may be running. Check session {directory}.",
                    _ => $"Launch did not confirm rendering. Check session {directory}."
                };
                if (result == 3 && sessionDirectory != null)
                {
                    var failure = await ReadStatus(directory, null);
                    if (IsDisposed) return;
                    if (failure.GetValueOrDefault("last_error") is { Length: > 0 } reason)
                        outcome = Display(reason) + Environment.NewLine + outcome;
                }
                if (sessionDirectory != null) firstPreflightRefusals.Remove(game);
                if (result != 0 && (result != 2 || sessionDirectory != null))
                {
                    sessionError = outcome;
                    outcome = "VR startup was not confirmed. Check the game and headset, then review Details.";
                }
                ShowSelection(outcome);
            }
            catch (LaunchPreflightRefusal error) when (sessionDirectory == null)
            {
                ShowPreflightRefusal(game, error);
            }
            catch (ControllerLaunchRefusal error)
            {
                // The completed controller refused. If its durable session directory
                // exists (or cannot be inspected), ownership still needs reconciliation.
                if (sessionDirectory is { } pending && DesktopLibraryStore.IsMissingSessionDirectory(pending))
                {
                    sessionDirectory = null;
                    ShowPreflightRefusal(game, error);
                }
                else if (!IsDisposed) ShowError(error);
            }
            catch (Exception error) when (IsLibraryError(error))
            {
                if (!IsDisposed) ShowError(error);
            }
            finally
            {
                busy = false;
                if (!IsDisposed) RefreshLaunchActions();
                await RefreshSession();
                if (!IsDisposed && currentTab == play)
                {
                    if (retryPreflight.CanFocus) retryPreflight.Focus();
                    else if (launch.CanFocus) launch.Focus();
                }
            }
        }
    }
}
#endif
