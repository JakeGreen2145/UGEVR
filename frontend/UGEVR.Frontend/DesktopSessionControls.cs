#if WINDOWS
using System.Windows.Forms;
using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static partial class Program
{
    internal sealed partial class DesktopLibrary
    {
        readonly Button sessionDrawer = ActionButton("Session controls");
        readonly FlowLayoutPanel sessionControls = Row();
        readonly TextBox luaHash = new() { AccessibleName = "Reviewed Lua SHA-256", PlaceholderText = "Reviewed Lua SHA-256" };
        readonly TextBox hostReceipt = new() { AccessibleName = "Cooperative host status", ReadOnly = true,
            Multiline = true, ScrollBars = ScrollBars.Vertical };
        readonly Label hostStatus = DesktopTheme.Section("", DesktopTheme.Card);
        readonly List<Control> attachmentActions = [], luaActions = [];
        string? drawerRun;

        void ShowSessionControls()
        {
            if (drawerRun != action?.Target.Run)
            {
                drawerRun = null;
                luaHash.Clear();
                hostReceipt.Clear();
            }
            sessionDrawer.Visible = currentTab == play && trackingView?.GetValueOrDefault("requested_runtime") != "openxr" &&
                action is { Resume: false, RecoverCancelled: false };
            sessionControls.Visible = sessionDrawer.Visible && drawerRun != null;
            string? attachment = trackingView?.GetValueOrDefault("attachment_host");
            bool lua = trackingView?.GetValueOrDefault("lua_host") == "available";
            hostStatus.Text = $"Attachment: {attachment ?? "no host"}   |   Lua: {(lua ? "host available" : "no host")}";
            foreach (var control in attachmentActions) control.Enabled = attachment != null;
            foreach (var control in luaActions) control.Enabled = lua;
            sessionControls.Enabled = sessionDrawer.Enabled = !readingSession && !changingVr && !busy;
        }

        void BuildSessionControls()
        {
            DesktopTheme.Style(sessionDrawer);
            sessionDrawer.Click += (_, _) =>
            {
                drawerRun = drawerRun == null ? action?.Target.Run : null;
                ShowSessionControls();
            };
            sessionControls.BackColor = DesktopTheme.Surface;
            sessionControls.Visible = sessionDrawer.Visible = false;
            Button Add(string label, Func<Task> run)
            {
                var button = ActionButton(label);
                DesktopTheme.Style(button);
                button.Click += async (_, _) => await run();
                sessionControls.Controls.Add(button);
                return button;
            }
            void Select(string label, string option, params string[] values)
            {
                var box = Choice(label);
                DesktopTheme.Style(box);
                box.Width = Font.Height * 9;
                box.Items.AddRange(values);
                box.SelectedIndex = 0;
                sessionControls.Controls.Add(box);
                Add(label, () => ChangeVr(option, box.Text));
            }
            Select("Recenter view", "--recenter", "position", "horizontal", "height", "yaw", "horizon", "rotation", "reset-horizon");
            Select("Camera slot", "--camera-preset", "0", "1", "2", "3");
            Select("Retain game tilt", "--retain-game-tilt", "false", "true");
            var scale = new TextBox { AccessibleName = "Live units per meter", PlaceholderText = "Units per meter", Width = Font.Height * 9 };
            DesktopTheme.Style(scale);
            sessionControls.Controls.Add(scale);
            Add("Set world scale", () => ChangeVr("--units-per-meter", scale.Text));
            sessionControls.SetFlowBreak(sessionControls.Controls[^1], true);
            sessionControls.Controls.Add(hostStatus);
            Add("Inspect target", () => ChangeVr(extension: "inspect"));
            attachmentActions.Add(Add("Reload attachment", () => ChangeVr(extension: "attachment-reload")));
            attachmentActions.Add(Add("Detach", () => ChangeVr(extension: "attachment-detach")));
            sessionControls.SetFlowBreak(sessionControls.Controls[^1], true);
            luaActions.Add(Add("Lua status", () => ChangeVr(extension: "lua-status")));
            luaActions.Add(Add("Disable Lua", () => ChangeVr(extension: "lua-disable")));
            DesktopTheme.Style(luaHash);
            luaHash.Width = Font.Height * 15;
            sessionControls.Controls.Add(luaHash);
            luaActions.Add(luaHash);
            luaActions.Add(Add("Reload Lua", async () =>
            {
                string hash = luaHash.Text.Trim();
                if (!ProfileStore.ValidHash(hash))
                {
                    status.Text = "Enter the reviewed Lua source SHA-256 in lowercase.";
                    return;
                }
                var run = drawerRun;
                if (DesktopProfiles.Confirm(this, "Reload Lua", $"Execute reviewed Lua in {selected?.Executable}?\r\nSHA-256 {hash}") &&
                    run != null && action?.Target.Run == run)
                    await ChangeVr("--approved-sha256", hash, "lua-reload");
            }));
            sessionControls.SetFlowBreak(sessionControls.Controls[^1], true);
            DesktopTheme.Style(hostReceipt);
            hostReceipt.Height = Font.Height * 4;
            hostReceipt.PlaceholderText = "Inspect a target or request Lua status to check the host.";
            sessionControls.Controls.Add(hostReceipt);
            sessionControls.ClientSizeChanged += (_, _) =>
                hostReceipt.Width = Math.Max(1, sessionControls.ClientSize.Width - sessionControls.Padding.Horizontal - hostReceipt.Margin.Horizontal);
        }
    }
}
#endif
