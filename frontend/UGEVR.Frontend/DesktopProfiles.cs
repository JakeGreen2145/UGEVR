#if WINDOWS
using System.Text.Json;
using System.Windows.Forms;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    internal sealed partial class DesktopLibrary
    {
        sealed record LaunchChoice(string Target, string Label)
        {
            public override string ToString() => Label;
        }
        LaunchChoice? activeLaunchChoice;

        void LoadChoices(ProfileStore store, ProfileResolution saved)
        {
            var active = saved.Metadata.GetValueOrDefault("shared_alternate", "default");
            bool shared = saved.Metadata.GetValueOrDefault("shared_profile") is not (null or "absent");
            launchProfile.Items.Add(new LaunchChoice("default", shared ? "Default shared + personal" : "Personal + defaults"));
            launchProfile.SelectedIndex = 0;
            if (!shared) return;
            string folder = Path.Combine(store.GameDirectory, "shared-alternates");
            ProfileStore.CheckPath(folder);
            if (!Directory.Exists(folder)) return;
            // File names are candidates only. The controller validates the package,
            // game, build and original selection again before any change.
            foreach (var path in Directory.EnumerateFiles(folder, "*.zip").Order(StringComparer.Ordinal))
            {
                var id = Path.GetFileNameWithoutExtension(path);
                if (!Guid.TryParseExact(id, "D", out var parsed) || parsed == Guid.Empty || parsed.ToString("D") != id) continue;
                int index = launchProfile.Items.Add(new LaunchChoice(id, $"Shared {id[..8]} + personal"));
                if (active == id) launchProfile.SelectedIndex = index;
            }
        }

        async Task SelectLaunchProfile()
        {
            if (busy || selected is not { } game || activeLaunchChoice == null || !launchProfile.Enabled) return;
            if (launchProfile.SelectedItem is string)
            {
                // Restore the real selection before opening the editor. The action
                // is never a profile and must not replace the current launch choice.
                launchProfile.SelectedItem = activeLaunchChoice;
                BeginInvoke(() =>
                {
                    if (!IsDisposed && selected == game && launchProfile.Enabled) EditSelectedProfile();
                });
                return;
            }
            if (launchProfile.SelectedItem is not LaunchChoice choice || choice == activeLaunchChoice) return;
            busy = true;
            add.Enabled = false;
            RefreshLaunchActions();
            try
            {
                var build = await ProfileBuild(game.Executable);
                if (IsDisposed || selected != game) return;
                if (await DesktopProfiles.ReviewShared(this, game, ProfilesRoot, build, choice.Target, null))
                    status.Text = "Launch profile saved for the next launch.";
            }
            catch (Exception error) when (IsLibraryError(error))
            {
                if (!IsDisposed) ShowError(error);
            }
            finally
            {
                busy = false;
                if (!IsDisposed)
                {
                    add.Enabled = true;
                    BindProfile();
                    ReadSpectatorChoice();
                    RefreshLaunchActions();
                }
            }
        }

        async Task OpenProfiles(string operation)
        {
            if (busy || selected is not { } game) return;
            busy = true;
            add.Enabled = false;
            ShowSelection("Checking profile compatibility…");
            try
            {
                var build = await ProfileBuild(game.Executable);
                if (IsDisposed) return;
                using var dialog = new DesktopProfiles(game, build, ProfilesRoot, Font, operation);
                dialog.ShowDialog(this);
                if (build != inspectionBuild) motionSupported = false;
                inspectionBuild = build;
                ShowSelection();
            }
            catch (Exception error) when (IsLibraryError(error))
            {
                if (!IsDisposed) ShowError(error);
            }
            finally
            {
                busy = false;
                if (!IsDisposed)
                {
                    add.Enabled = true;
                    RefreshLaunchActions();
                }
            }
        }
    }

    static async Task<string> ProfileBuild(string executable)
    {
        var (exit, text) = await Query("inspect", "--game-exe", executable, "--format", "json");
        using var document = JsonDocument.Parse(text);
        var report = document.RootElement;
        if (exit != 0 || report.GetProperty("schema_version").GetInt32() != 1 ||
            report.GetProperty("command").GetString() != "inspect" ||
            !report.GetProperty("evidence_complete").GetBoolean() ||
            !report.GetProperty("selected_executable").TryGetProperty("sha256", out var digest) ||
            digest.GetString() is not { } hash || !ProfileStore.ValidHash(hash))
            throw new IOException("Profile packages require complete inspection of the selected game build.");
        return hash;
    }

    internal sealed class DesktopProfiles : Form
    {
        readonly record struct SettingDisplayKey(string Name, string Key, string SourceKey);

        static readonly SettingDisplayKey[] LiveSettingKeys = BuildSettingDisplayKeys(ApplyRequirement.Live);
        static readonly SettingDisplayKey[] RestartSettingKeys = BuildSettingDisplayKeys(ApplyRequirement.Restart);

        static SettingDisplayKey[] BuildSettingDisplayKeys(ApplyRequirement requirement)
        {
            var list = new List<SettingDisplayKey>();
            foreach (var setting in ProfileModel.Settings.Values)
            {
                if (setting.Apply == requirement)
                {
                    var key = setting.Name.Replace('.', '_');
                    list.Add(new(setting.Name, key, key + "_source"));
                }
            }
            return list.ToArray();
        }

        const string ConvertedSetting = "OpenXR_ResolutionScale";
        readonly LibraryGame game;
        readonly string build, root;
        readonly FlowLayoutPanel commands = new() { Dock = DockStyle.Top, AutoSize = true };
        readonly TextBox details = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
        readonly TextBox rollbackId = new() { Width = 430, AccessibleName = "Rollback ID", PlaceholderText = "Rollback ID" };
        readonly Label notice = new() { AutoSize = true, Dock = DockStyle.Bottom };
        string? sharedProfile;
        bool pending;

        internal static readonly string[] Operations = ["Review", "Import ZIP", "Add alternate", "Export shared", "Convert UEVR", "Rollback", "Modding && Lua"];

        internal DesktopProfiles(LibraryGame game, string build, string root, System.Drawing.Font? font = null,
            string operation = "Review")
        {
            if (font != null) Font = font;
            DesktopTheme.Apply(this);
            DesktopTheme.Style(details);
            DesktopTheme.Style(rollbackId);
            this.game = game;
            this.build = build;
            this.root = root;
            Text = "Profiles · " + Display(Path.GetFileNameWithoutExtension(game.Executable));
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new(760, 460);
            MinimumSize = new(620, 360);
            void FitNotice() => notice.MaximumSize = new System.Drawing.Size(Math.Max(1, ClientSize.Width - 16), 0);
            ClientSizeChanged += (_, _) => FitNotice();
            FitNotice();
            Controls.Add(details);
            Controls.Add(notice);
            Controls.Add(commands);
            Func<Task> Command(string name) => name switch
            {
                "Import ZIP" => Import, "Add alternate" => StoreAlternate, "Export shared" => Export,
                "Modding && Lua" => Components, "Convert UEVR" => Convert, "Rollback" => Rollback, _ => Review
            };
            foreach (var name in Operations) Add(name, Command(name));
            commands.Controls.Add(rollbackId);
            Shown += async (_, _) =>
            {
                if (operation == "Rollback")
                {
                    await Perform(Review);
                    rollbackId.Focus();
                }
                else await Perform(Command(operation));
            };
            FormClosing += (_, args) => args.Cancel = pending;
        }

        void Add(string label, Func<Task> operation)
        {
            var button = new Button { Text = label, AutoSize = true };
            DesktopTheme.Style(button);
            button.Click += async (_, _) => await Perform(operation);
            commands.Controls.Add(button);
        }

        async Task Perform(Func<Task> operation)
        {
            if (pending) return;
            pending = true;
            commands.Enabled = false;
            notice.Text = "";
            try { await operation(); }
            catch (Exception error) when (DesktopLibrary.IsLibraryError(error))
            {
                notice.Text = Display(error.Message);
            }
            finally
            {
                pending = false;
                commands.Enabled = true;
            }
        }

        Task<Dictionary<string, string>> Profile(string operation, string[] options, bool useStore = true) =>
            Profile(game, build, root, operation, options, useStore);

        static async Task<Dictionary<string, string>> Profile(LibraryGame game, string build, string root,
            string operation, string[] options, bool useStore = true)
        {
            string[] scope = useStore ? ["--storage-root", root] : [];
            var (exit, text) = await Query(["profile", operation, "--game-id", game.GameId, "--build-sha256", build, .. scope, .. options]);
            var result = FlatYaml.Parse(text);
            if (exit != 0) throw new IOException(result.GetValueOrDefault("error", "Profile operation refused."));
            if (result.GetValueOrDefault("schema_version") != "1" || result.GetValueOrDefault("game_id") != game.GameId ||
                result.GetValueOrDefault("operation") != operation || result.GetValueOrDefault("runtime_applied") != "false")
                throw new IOException("Unexpected profile receipt.");
            return result;
        }

        async Task Review()
        {
            var profile = await Profile("resolve", []);
            sharedProfile = profile.GetValueOrDefault("shared_profile");
            var lines = new List<string> {
                "Selected launch profile for " + Display(game.Executable),
                "Shared profile: " + Display(sharedProfile ?? "absent"),
                "Personal revision: " + Display(profile["personal_revision"])
            };
            lines.Add("");
            lines.Add("Live");
            foreach (var item in LiveSettingKeys)
                lines.Add(Display($"{item.Name}: {profile[item.Key]} ({profile[item.SourceKey]})"));
            lines.Add("");
            lines.Add("Requires game restart");
            foreach (var item in RestartSettingKeys)
                lines.Add(Display($"{item.Name}: {profile[item.Key]} ({profile[item.SourceKey]})"));
            details.Lines = lines.ToArray();
        }

        bool Confirm(string title, string summary) => Confirm(this, title, summary);

        internal static bool Confirm(Form owner, string title, string summary)
        {
            using var review = new Form {
                Text = title, ClientSize = new(680, 340), StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false, MaximizeBox = false
            };
            var body = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Text = summary };
            review.Font = owner.Font;
            DesktopTheme.Apply(review);
            DesktopTheme.Style(body);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            var confirm = new Button { Text = "Confirm", AutoSize = true, DialogResult = DialogResult.OK };
            DesktopTheme.Style(cancel);
            DesktopTheme.Style(confirm, primary: true);
            actions.Controls.Add(cancel);
            actions.Controls.Add(confirm);
            review.Controls.Add(body);
            review.Controls.Add(actions);
            review.CancelButton = cancel;
            review.Shown += (_, _) => cancel.Focus();
            return review.ShowDialog(owner) == DialogResult.OK;
        }
        async Task VerifyBuild()
        {
            if (await ProfileBuild(game.Executable) != build)
                throw new IOException("The selected game build changed. Reopen Profiles to review it again.");
        }

        internal static async Task<bool> ReviewShared(Form owner, LibraryGame game, string root, string build,
            string? target, string? archive)
        {
            bool storing = archive != null;
            string[] options = storing ? ["--archive", archive!] : ["--profile-id", target!];
            var plan = await Profile(game, build, root, storing ? "inspect-alternate" : "inspect-shared-selection", options);
            if (owner.IsDisposed) return false;
            if (plan["build_sha256"] != build || plan["target"] != (target ?? plan["shared_profile"]) ||
                plan["package_schema_version"] != "1" || plan["executable_components"] != "none" ||
                plan["execution_authorized"] != "false" || !ProfileStore.ValidHash(plan["plan_sha256"]))
                throw new IOException("Unexpected shared profile review.");
            string title = storing ? "Store an alternate profile" : "Change launch profile";
            string summary = $"Game: {Display(game.Executable)}\r\nBuild: {build}\r\n" +
                $"Current: {plan["current_target"]}\r\nShared profile: {plan["shared_profile"]}\r\n" +
                (storing ? $"Store {Display(archive!)} without activating it?" :
                    "Use these settings next launch? Personal overrides remain in effect.") +
                "\r\n\r\n" + plan["settings"].ReplaceLineEndings();
            if (!Confirm(owner, title, summary)) return false;
            if (await ProfileBuild(game.Executable) != build || owner.IsDisposed)
                throw new IOException("The game changed during review.");
            var receipt = await Profile(game, build, root, storing ? "store-alternate" : "select-shared",
                [.. options, "--expected-plan", plan["plan_sha256"]]);
            if (receipt["plan_sha256"] != plan["plan_sha256"] || receipt["config_sha256"] != plan["config_sha256"] ||
                receipt["target"] != plan["target"] || receipt["execution_authorized"] != "false" ||
                receipt["current_target"] != (storing ? plan["current_target"] : target))
                throw new IOException("Profile change unconfirmed. Review the saved settings.");
            return true;
        }

        async Task StoreAlternate()
        {
            using var picker = new OpenFileDialog { Filter = "Settings packages (*.zip)|*.zip", CheckFileExists = true };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            if (await ReviewShared(this, game, root, build, null, picker.FileName))
                notice.Text = "Alternate stored. Select it under Launch profile to use it.";
        }

        async Task Components()
        {
            using var picker = new OpenFileDialog { Filter = "Component packages (*.zip)|*.zip", CheckFileExists = false,
                Title = "Review package or choose a missing ZIP path to revoke" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            string archive = picker.FileName;
            string[] scope = ["--archive", archive, "--storage-root", root, "--game-id", game.GameId];
            async Task<Dictionary<string, string>> Request(string operation, params string[] options)
            {
                var (exit, text) = await Query(["profile", operation, .. scope, .. options]);
                var receipt = FlatYaml.Parse(text);
                if (exit != 0) throw new IOException(receipt.GetValueOrDefault("error", "Component request refused."));
                if (receipt["schema_version"] != "1" || receipt["game_id"] != game.GameId ||
                    receipt["archive_path"] != archive || receipt["execution_authorized"] != "false")
                    throw new IOException("Unexpected component receipt.");
                return receipt;
            }

            using var dialog = new Form { Text = "Package components", Font = Font, ClientSize = new(700, 460),
                MinimumSize = new(460, 320), StartPosition = FormStartPosition.CenterParent };
            DesktopTheme.Apply(dialog);
            var report = new TextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true,
                ScrollBars = ScrollBars.Vertical, AccessibleName = "Component review" };
            DesktopTheme.Style(report);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
            var kind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Component type" };
            DesktopTheme.Style(kind);
            kind.Items.AddRange(["native", "managed", "lua"]);
            kind.SelectedIndex = 0;
            var approve = new Button { Text = "Approve selection", AutoSize = true, Enabled = false };
            var revoke = new Button { Text = "Revoke", AutoSize = true };
            DesktopTheme.Style(approve);
            DesktopTheme.Style(revoke);
            actions.Controls.AddRange([kind, approve, revoke]);
            dialog.Controls.AddRange([report, actions]);
            string summary = $"Game {game.GameId}   ·   {game.Executable}\r\nBuild {build}\r\n{archive}\r\n" +
                "Publisher unverified. Offline selection does not authorize execution.\r\n";
            Dictionary<string, string>? review = null;
            try
            {
                review = await Request("inspect-components", "--build-sha256", build);
                if (review["build_sha256"] != build || review["executable_components"] == "none")
                    throw new IOException("No compatible executable components.");
                if (review["publisher_trust"] != "unverified" || !ProfileStore.ValidHash(review["package_sha256"]))
                    throw new IOException("Invalid package identity.");
                summary += $"Package SHA-256 {review["package_sha256"]}\r\n";
                foreach (var name in review["executable_components"].Split(','))
                {
                    if (!kind.Items.Contains(name) || !ProfileStore.ValidHash(review[name + "_sha256"]) ||
                        !ProfileStore.ValidHash(review[name + "_plan_sha256"])) throw new IOException("Invalid component.");
                    summary += $"\r\n{name}  ·  {review[name + "_selection"]}  ·  {Display(review[name + "_path"])}" +
                        $"\r\nSHA-256 {review[name + "_sha256"]}\r\n";
                }
                kind.SelectedItem = review["executable_components"].Split(',')[0];
                void UpdateApproval() => approve.Enabled = review["executable_components"].Split(',').Contains(kind.Text);
                kind.SelectedIndexChanged += (_, _) => UpdateApproval();
                UpdateApproval();
            }
            catch (Exception error) when (DesktopLibrary.IsLibraryError(error))
            {
                summary += Display(error.Message) + " Only path-based revocation is available.";
            }
            report.Text = summary;
            approve.Click += (_, _) => dialog.DialogResult = DialogResult.Yes;
            revoke.Click += (_, _) => dialog.DialogResult = DialogResult.No;
            var result = dialog.ShowDialog(this);
            if (result is not (DialogResult.Yes or DialogResult.No)) return;
            bool select = result == DialogResult.Yes;
            string component = kind.Text;
            if (!Confirm(select ? "Approve offline selection" : "Revoke selection", summary +
                $"\r\n{(select ? "Approve these exact bytes for" : "Revoke all prior reviews at this path for")} {component}?")) return;
            string[] change = ["--component", component];
            if (select)
            {
                await VerifyBuild();
                change = [.. change, "--build-sha256", build, "--expected-plan", review![component + "_plan_sha256"]];
            }
            var saved = await Request(select ? "select-component" : "revoke-component", change);
            if (saved["component"] != component || saved["selection"] != (select ? "selected" : "unselected") ||
                select && (saved["plan_sha256"] != review![component + "_plan_sha256"] ||
                    saved["package_sha256"] != review["package_sha256"] || saved[component + "_sha256"] != review[component + "_sha256"]))
                throw new IOException("Component selection is unconfirmed. Review the package again.");
            details.Text = summary;
            notice.Text = $"{component} selection {(select ? "recorded" : "revoked")}. No code was executed.";
        }

        async Task Import()
        {
            using var picker = new OpenFileDialog { Filter = "Profile packages (*.zip)|*.zip", CheckFileExists = true };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            string[] options = ["--archive", picker.FileName];
            var plan = await Profile("inspect-package", options);
            if (plan["build_sha256"] != build || plan["package_schema_version"] is not ("1" or "2") ||
                plan["change"] is not ("install" or "replace" or "unchanged"))
                throw new IOException("Unexpected package review.");
            var lines = new List<string> {
                $"Package: {Display(picker.FileName)}", $"Game: {game.GameId}", $"Build: {build}",
                $"Shared profile: {Display(plan["shared_profile"])}", $"Operation: {plan["change"]}",
                "Shared settings only. Personal overrides remain in effect. Running sessions keep their current values."
            };
            var incomingKeys = new List<string>();
            foreach (var key in plan.Keys)
                if (key.StartsWith("incoming_", StringComparison.Ordinal)) incomingKeys.Add(key);
            incomingKeys.Sort(StringComparer.Ordinal);
            foreach (var key in incomingKeys)
            {
                var name = key["incoming_".Length..];
                lines.Add(Display($"{name}: {plan["current_" + name]} → {plan[key]} ({plan[name + "_apply"]})"));
            }
            if (plan["package_schema_version"] == "2")
            {
                lines.Add("This package can contain executable components. Settings import authorizes no execution.");
                foreach (var pair in plan)
                    if (pair.Key.EndsWith("_sha256", StringComparison.Ordinal) || pair.Key == "executable_components")
                        lines.Add(Display($"{pair.Key}: {pair.Value}"));
            }
            else if (plan["executable_components"] != "none") throw new IOException("Unexpected executable package contents.");
            details.Lines = lines.ToArray();
            if (plan["change"] == "unchanged") { notice.Text = "Shared settings already match."; return; }
            if (!Confirm("Import shared settings", string.Join(Environment.NewLine, lines))) return;
            await VerifyBuild();
            var receipt = await Profile("import", [..options, "--expected-plan", plan["plan_sha256"]]);
            if (receipt["config_sha256"] != plan["config_sha256"] || receipt["shared_profile"] != plan["shared_profile"] ||
                plan["package_schema_version"] == "2" && (receipt["package_sha256"] != plan["package_sha256"] ||
                    receipt["execution_authorized"] != "false"))
                throw new IOException("Unexpected import receipt. Review installed settings before retrying.");
            if (receipt.TryGetValue("rollback_id", out var id)) rollbackId.Text = id;
            await Review();
            notice.Text = "Shared settings imported.";
        }

        async Task Export()
        {
            using var picker = new SaveFileDialog { Filter = "Profile packages (*.zip)|*.zip", DefaultExt = "zip", AddExtension = true };
            if (picker.ShowDialog(this) != DialogResult.OK ||
                !Confirm("Export shared settings", $"Create a settings package at {Display(picker.FileName)}?")) return;
            await VerifyBuild();
            await Profile("export", ["--archive", picker.FileName]);
            notice.Text = "Shared settings package created.";
        }

        async Task Convert()
        {
            using var source = new OpenFileDialog { Filter = "UEVR configuration (*.txt;*.ini)|*.txt;*.ini|All files (*.*)|*.*",
                CheckFileExists = true };
            if (source.ShowDialog(this) != DialogResult.OK) return;
            using var target = new SaveFileDialog { Filter = "Profile packages (*.zip)|*.zip", DefaultExt = "zip", AddExtension = true };
            if (target.ShowDialog(this) != DialogResult.OK) return;
            var profile = await Profile("resolve", []);
            var installed = profile.GetValueOrDefault("shared_profile");
            var id = installed is null or "absent" ? Guid.NewGuid().ToString("D") : installed;
            string[] options = ["--profile-id", id, "--uevr-config", source.FileName, "--select-setting", ConvertedSetting,
                "--archive", target.FileName];
            var plan = await Profile("inspect-uevr", options, useStore: false);
            if (plan["build_sha256"] != build || plan["source_setting"] != ConvertedSetting ||
                plan["executable_components"] != "none") throw new IOException("Unexpected conversion review.");
            var summary = $"Source: {Display(source.FileName)}\nZIP: {Display(target.FileName)}\n" +
                $"{ConvertedSetting} → {Display(plan["target_setting"])} = {Display(plan["target_value"])}\n" +
                $"Excluded settings: {Display(plan["unsupported_settings"])}";
            details.Text = summary;
            if (!Confirm("Convert reviewed UEVR setting", summary)) return;
            await VerifyBuild();
            var receipt = await Profile("convert-uevr", [..options, "--expected-plan", plan["plan_sha256"]], useStore: false);
            if (receipt["plan_sha256"] != plan["plan_sha256"] || receipt["config_sha256"] != plan["config_sha256"])
                throw new IOException("Unexpected conversion receipt. Inspect the ZIP before retrying.");
            notice.Text = "Settings package created. Use Import to review and install it.";
        }

        async Task Rollback()
        {
            var id = rollbackId.Text.Trim();
            if (!ProfileStore.ValidHash(id)) throw new ArgumentException("Enter the rollback ID from the import receipt.");
            if (!Confirm("Restore previous shared settings",
                $"Restore the shared settings for {Display(Path.GetFileName(game.Executable))} using rollback ID {id}?")) return;
            await VerifyBuild();
            var receipt = await Profile("rollback", ["--rollback-id", id]);
            if (receipt["rollback_id"] != id || receipt["build_sha256"] != build) throw new IOException("Unexpected rollback receipt.");
            await Review();
            notice.Text = "Previous shared settings restored.";
        }
    }
}
#endif
