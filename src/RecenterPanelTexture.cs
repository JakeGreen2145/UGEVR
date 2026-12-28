using System;
using UnityEngine;

namespace Ugevr
{
    // One Unity-thread owner. The returned texture is borrowed until the next render or disposal.
    internal sealed class RecenterPanelTexture : IDisposable
    {
        const int Width = RecenterPanel.Width, Height = RecenterPanel.Height;
        const int Margin = RecenterPanel.Margin, Split = RecenterPanel.Split;
        static readonly Color32 Background = new Color32(22, 23, 25, 255);
        static readonly Color32 Ink = new Color32(248, 252, 255, 255);
        static readonly Color32 Accent = new Color32(255, 164, 104, 255);
        static readonly Color32 Down = new Color32(255, 203, 93, 255);
        Color32[] pixels;
        Texture2D texture;
        PanelAction lastHover, lastPressed;
        ControlledPanelPlacement lastPreview;
        bool previousProfile, previousEditing, previousApply, previousSave, previousToggle, previousScaleDown, previousScaleUp;
        string previousStatus, previousValues, previousScale, previousSlot;
        string[] previousDetails;
        int previousDetailPage;
        bool previousRestart, previousPending;
        PanelAction previousFocus;
        int previousRestartFocus;
        string previousHelp;
        string[] previousRestartRows;
        bool uploaded, disposed, lastEditingPlacement, lastNavigation;
        string[] previousQuickSettings;
        int previousQuickFocus;

        public Texture2D Render(PanelAction hover, PanelAction pressed, bool editingPlacement = false,
            ControlledPanelPlacement preview = ControlledPanelPlacement.Fixed, bool navigation = false, RecenterPanel panel = null)
        {
            if (disposed) throw new ObjectDisposedException("RecenterPanelTexture");
            var quickSettings = panel == null ? null : panel.QuickSettingsRows;
            int quickFocus = quickSettings == null ? -1 : panel.QuickSettingsFocus;
            bool details = panel != null && panel.ShowingDetails;
            bool profile = panel != null && panel.ProfileAvailable;
            bool editing = profile && panel.EditingProfile;
            bool canApply = editing && panel.CanApplyProfile, canSave = editing && panel.CanSaveTilt;
            bool canToggle = editing && panel.CanToggleTilt;
            string status = editing ? panel.ProfileStatus : "", values = editing ? panel.ProfileValues : "";
            bool canScaleDown = editing && panel.CanScaleDown, canScaleUp = editing && panel.CanScaleUp;
            string scale = editing ? panel.ProfileScale : "", slot = editing ? panel.ProfileSlot : "";
            bool restart = editing && panel.EditingRestart, pending = editing && panel.ProfileRequestPending;
            PanelAction focus = editing ? panel.ProfileFocus : PanelAction.None;
            int restartFocus = restart ? panel.RestartFocus : -1;
            var restartRows = restart ? panel.RestartRows : null;
            string help = editing ? panel.ProfileHelp : null;
            if (editingPlacement)
            {
                if (hover < PanelAction.PreviewFixed || hover > PanelAction.Cancel) hover = PanelAction.None;
            }
            else
            {
                if (!profile && !details && hover != PanelAction.Recenter && hover != PanelAction.Close) hover = PanelAction.None;
                preview = ControlledPanelPlacement.Fixed;
                navigation = false;
            }
            if (pressed != hover) pressed = PanelAction.None;
            if (texture && uploaded && hover == lastHover && pressed == lastPressed &&
                editingPlacement == lastEditingPlacement && preview == lastPreview && navigation == lastNavigation && profile == previousProfile && editing == previousEditing &&
                canApply == previousApply && canSave == previousSave && canToggle == previousToggle && status == previousStatus && values == previousValues &&
                canScaleDown == previousScaleDown && canScaleUp == previousScaleUp &&
                scale == previousScale && slot == previousSlot &&
                ReferenceEquals(previousDetails, details ? panel.DetailLines : null) &&
                (!details || previousDetailPage == panel.DetailPage) &&
                restart == previousRestart && pending == previousPending && focus == previousFocus &&
                restartFocus == previousRestartFocus && help == previousHelp &&
                ReferenceEquals(previousRestartRows, restartRows) &&
                ReferenceEquals(previousQuickSettings, quickSettings) && previousQuickFocus == quickFocus) return texture;

            uploaded = false;
            if (pixels == null) pixels = new Color32[Width * Height];
            if (!texture)
            {
                texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
                texture.name = "UGEVR Recenter panel";
                texture.wrapMode = TextureWrapMode.Clamp;
                texture.filterMode = FilterMode.Bilinear;
            }
            Rect(0, 0, Width, Height, Background);
            if (quickSettings != null)
            {
                Label("QUICK SETTINGS", Width / 2, 4, 3, Ink);
                for (int i = 0; i < quickSettings.Length; ++i)
                {
                    int top = 26 + 17 * i;
                    if (i == quickFocus) Rect(Margin, top, Width - 2 * Margin, 17, Accent);
                    Label(quickSettings[i], Width / 2, top + 2, 2, i == quickFocus ? Background : Ink);
                }
            }
            else if (editingPlacement)
            {
                PlacementButton(PanelAction.PreviewFixed, "FIXED", preview == ControlledPanelPlacement.Fixed, hover, pressed, navigation);
                PlacementButton(PanelAction.PreviewFollow, "FOLLOW", preview == ControlledPanelPlacement.HeadFollow, hover, pressed, navigation);
                PlacementButton(PanelAction.Apply, "APPLY", false, hover, pressed, navigation);
                PlacementButton(PanelAction.Cancel, "CANCEL", false, hover, pressed, navigation);
            }
            else if (details)
            {
                Label("DETAILS " + (panel.DetailPage + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) +
                    "/" + panel.DetailPageCount.ToString(System.Globalization.CultureInfo.InvariantCulture), Width / 2, 5, 3, Ink);
                for (int row = 0; row < 6; row++) Label(panel.DetailLine(row), Width / 2, 28 + 17 * row, 2, Ink);
                DrawDetailButton(0, "PREVIOUS", PanelAction.PreviousDetails, panel.DetailPage > 0, hover, pressed);
                DrawDetailButton(1, "NEXT", PanelAction.NextDetails, panel.DetailPage + 1 < panel.DetailPageCount, hover, pressed);
                DrawDetailButton(2, "CLOSE", PanelAction.Close, true, hover, pressed);
            }
            else if (restart)
            {
                Label("REQUIRES GAME RESTART", Width / 2, 5, 3, Ink);
                if (restartRows == null) Label(status, Width / 2, 78, 2, Ink);
                else
                    for (int row = 0; row < restartRows.Length; row++)
                    {
                        int top = RecenterPanel.RestartRowTop + row * RecenterPanel.RestartRowHeight;
                        if (row == restartFocus) Rect(Margin, top, Width - 2 * Margin, RecenterPanel.RestartRowHeight,
                            new Color32(62, 65, 72, 255));
                        string text = restartRows[row];
                        Label(text, Width / 2, top + 2, text.Length <= 46 ? 2 : 1, Ink);
                    }
                RestartButton(0, "LIVE", PanelAction.ShowLive, !pending, focus, pressed);
                RestartButton(1, "REVIEW", PanelAction.ReviewProfile, !pending, focus, pressed);
                RestartButton(3, "CLOSE", PanelAction.Close, true, focus, pressed);
                Label(help ?? "READ ONLY  EDIT ON DESKTOP", Width / 2, 184, 2, Accent);
            }
            else if (editing)
            {
                Label(status, 220, 3, 2, Ink);
                TextButton(RecenterPanel.RestartTabLeft, RecenterPanel.RestartTabTop, RecenterPanel.ProfileButtonWidth,
                    RecenterPanel.RestartTabHeight, "RESTART", !pending, focus == PanelAction.ShowRestart,
                    pressed == PanelAction.ShowRestart, 2);
                Label(values, 220, 22, 2, Ink);
                Label(scale, 220, 39, scale.Length <= 36 ? 2 : 1, Ink);
                Label(slot, Width / 2, 58, 2, Ink);
                Label("SLOT POSITIONS REQUIRE RESTART", Width / 2, 74, 1, Ink);
                ProfileButton(0, PanelAction.ReviewProfile, "REVIEW", true, focus != PanelAction.None ? focus : hover, pressed);
                ProfileButton(1, PanelAction.ApplyProfile, "APPLY", canApply, focus != PanelAction.None ? focus : hover, pressed);
                ProfileButton(2, PanelAction.SaveProfile, "SAVE PROFILE", canSave, focus != PanelAction.None ? focus : hover, pressed);
                ProfileButton(3, PanelAction.Close, "CLOSE", true, focus != PanelAction.None ? focus : hover, pressed);
                ProfileButton(4, PanelAction.ToggleTilt, "TOGGLE TILT", canToggle, focus != PanelAction.None ? focus : hover, pressed);
                ProfileButton(5, PanelAction.ScaleDown, "SCALE -", canScaleDown, focus != PanelAction.None ? focus : hover, pressed);
                ProfileButton(6, PanelAction.ScaleUp, "SCALE +", canScaleUp, focus != PanelAction.None ? focus : hover, pressed);
                ProfileButton(7, PanelAction.NextSlot, "NEXT SLOT", canToggle, focus != PanelAction.None ? focus : hover, pressed);
                Label(help ?? "", Width / 2, 184, 2, Accent);
            }
            else if (profile)
            {
                Button(PanelAction.Recenter, Margin, 220, "RECENTER", 4, hover, pressed);
                TextButton(220, Margin, Split - Margin - 220, Height - 2 * Margin, "LIVE", true, hover == PanelAction.Profiles, pressed == PanelAction.Profiles, 4);
                Button(PanelAction.Close, Split, Width - Margin, "CLOSE", 4, hover, pressed);
            }
            else
            {
                Button(PanelAction.Recenter, Margin, Split - Margin, "RECENTER VIEW", 4, hover, pressed);
                Button(PanelAction.Close, Split, Width - Margin, "CLOSE", 4, hover, pressed);
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            lastHover = hover;
            lastPressed = pressed;
            lastEditingPlacement = editingPlacement;
            lastPreview = preview;
            lastNavigation = navigation;
            previousProfile = profile;
            previousEditing = editing;
            previousApply = canApply;
            previousSave = canSave;
            previousToggle = canToggle;
            previousScaleDown = canScaleDown;
            previousScaleUp = canScaleUp;
            previousScale = scale;
            previousSlot = slot;
            previousDetails = details ? panel.DetailLines : null;
            previousDetailPage = details ? panel.DetailPage : 0;
            previousRestart = restart;
            previousPending = pending;
            previousFocus = focus;
            previousRestartFocus = restartFocus;
            previousHelp = help;
            previousRestartRows = restartRows;
            previousQuickSettings = quickSettings;
            previousQuickFocus = quickFocus;
            previousStatus = status;
            previousValues = values;
            uploaded = true;
            return texture;
        }

        void DrawDetailButton(int index, string label, PanelAction action, bool available, PanelAction hover, PanelAction pressed)
        {
            TextButton(RecenterPanel.DetailButtonLeft(index), RecenterPanel.DetailButtonTop,
                RecenterPanel.DetailButtonWidth, RecenterPanel.DetailButtonHeight,
                label, available, hover == action, pressed == action, 3);
        }
        void RestartButton(int index, string label, PanelAction action, bool available, PanelAction focus, PanelAction pressed)
        {
            TextButton(RecenterPanel.ProfileButtonLeft(index), RecenterPanel.RestartButtonTop,
                RecenterPanel.ProfileButtonWidth, RecenterPanel.ProfileButtonHeight,
                label, available, focus == action, pressed == action, 2);
        }
        void ProfileButton(int index, PanelAction action, string label, bool available, PanelAction hover, PanelAction pressed)
        {
            TextButton(RecenterPanel.ProfileButtonLeft(index), RecenterPanel.ProfileButtonTop(index),
                RecenterPanel.ProfileButtonWidth, RecenterPanel.ProfileButtonHeight,
                label, available, hover == action, pressed == action, 2);
        }

        void TextButton(int left, int top, int width, int height, string label, bool available, bool hot, bool down, int scale)
        {
            var muted = new Color32(126, 129, 132, 255);
            Rect(left, top, width, height, hot ? Ink : muted);
            int edge = hot ? 5 : 2;
            Rect(left + edge, top + edge, width - 2 * edge, height - 2 * edge, down ? Down : new Color32(43, 44, 47, 255));
            Label(label, left + width / 2, top + (height - 7 * scale) / 2, scale, down ? Background : available ? Ink : muted);
        }
        void PlacementButton(PanelAction action, string text, bool selected, PanelAction hover, PanelAction pressed, bool navigation)
        {
            int left, top;
            RecenterPanel.PlacementButtonBounds(action, out left, out top);
            const int width = RecenterPanel.PlacementButtonWidth, height = RecenterPanel.PlacementButtonHeight;
            bool down = pressed == action, hot = hover == action;
            int edge = selected || hot ? 5 : 2;
            Rect(left, top, width, height, hot && navigation ? Ink : selected || hot ? Accent : new Color32(84, 110, 134, 255));
            Rect(left + edge, top + edge, width - 2 * edge, height - 2 * edge,
                down ? Down : selected || hot ? new Color32(14, 77, 87, 255) : new Color32(24, 43, 63, 255));
            Label(text, left + width / 2, top + (height - 35) / 2, 5, down ? Background : Ink);
        }

        // AtPixel uses top-left coordinates. Unity SetPixels32 starts at the bottom left.
        void Rect(int x, int y, int width, int height, Color32 color)
        {
            for (int row = y; row < y + height; ++row)
            {
                int index = (Height - 1 - row) * Width + x;
                for (int i = 0; i < width; ++i) pixels[index + i] = color;
            }
        }

        void Button(PanelAction action, int left, int right, string text, int scale,
                    PanelAction hover, PanelAction pressed)
        {
            bool hot = hover == action, down = pressed == action;
            int edge = hot ? 5 : 2;
            int width = right - left, height = Height - 2 * Margin;
            var border = down || hot ? Ink : new Color32(104, 105, 108, 255);
            var fill = down ? Down : action == PanelAction.Recenter ? Accent : new Color32(43, 44, 47, 255);
            Rect(left, Margin, width, height, border);
            Rect(left + edge, Margin + edge, width - 2 * edge, height - 2 * edge, fill);

            int cx = left + width / 2, shift = down ? 4 : 0;
            int cy = Height / 2 - 34 + shift;
            var label = down || action == PanelAction.Recenter ? Background : Ink;
            if (action == PanelAction.Recenter)
            {
                for (int y = -22; y <= 22; ++y)
                    for (int x = -22; x <= 22; ++x)
                    {
                        int r = x*x + y*y;
                        if (r >= 17*17 && r <= 22*22) Rect(cx + x, cy + y, 1, 1, label);
                    }
                Rect(cx - 3, cy - 3, 7, 7, label);
                Rect(cx - 28, cy - 2, 16, 5, label);
                Rect(cx + 13, cy - 2, 16, 5, label);
                Rect(cx - 2, cy - 28, 5, 16, label);
                Rect(cx - 2, cy + 13, 5, 16, label);
            }
            else
                for (int y = -19; y <= 19; ++y)
                {
                    Rect(cx - 4 + y, cy + y, 9, 1, label);
                    Rect(cx - 4 - y, cy + y, 9, 1, label);
                }

            Label(text, cx, Height / 2 + 32 - 7 * scale / 2 + shift, scale, label);
        }

        void Label(string text, int centerX, int top, int scale, Color32 color)
        {
            int start = centerX - (text.Length * 6 - 1) * scale / 2;
            foreach (char letter in text)
            {
                int glyph = Letters.IndexOf(letter);
                int first = (glyph >= 0 ? glyph : Letters.IndexOf('?')) * 7;
                for (int row = 0; row < 7; ++row)
                    for (int col = 0; col < 5; ++col)
                        if ((Glyphs[first + row] & (16 >> col)) != 0)
                            Rect(start + col * scale, top + row * scale, scale, scale, color);
                start += 6 * scale;
            }
        }

        // Five bits per scanline, top to bottom. No font asset, canvas or scene dependency.
        internal const string Letters = "RECNTLOSFIXDWAPYV UQGMHBKZJ0123456789.+/_?-:," +
            "abcdefghijklmnopqrstuvwxyz!\"#$%&'()*;<=>@[\\]^\u0060{|}~";
        internal static readonly byte[] Glyphs = {
            30, 17, 17, 30, 20, 18, 17, // R
            31, 16, 16, 30, 16, 16, 31, // E
            15, 16, 16, 16, 16, 16, 15, // C
            17, 25, 25, 21, 19, 19, 17, // N
            31,  4,  4,  4,  4,  4,  4, // T
            16, 16, 16, 16, 16, 16, 31, // L
            14, 17, 17, 17, 17, 17, 14, // O
            15, 16, 16, 14,  1,  1, 30, // S
            31, 16, 16, 30, 16, 16, 16, // F
            31,  4,  4,  4,  4,  4, 31, // I
            17, 17, 10,  4, 10, 17, 17, // X
            30, 17, 17, 17, 17, 17, 30, // D
            17, 17, 17, 21, 21, 21, 10, // W
             4, 10, 17, 31, 17, 17, 17, // A
            30, 17, 17, 30, 16, 16, 16, // P
            17, 17, 10,  4,  4,  4,  4, // Y
            17, 17, 17, 17, 17, 10,  4, // V
             0,  0,  0,  0,  0,  0,  0, // Space
            17, 17, 17, 17, 17, 17, 14, // U
            14, 17, 17, 17, 21, 18, 13, // Q
            14, 17, 16, 23, 17, 17, 14, // G
            17, 27, 21, 21, 17, 17, 17, // M
            17, 17, 17, 31, 17, 17, 17, // H
            30, 17, 17, 30, 17, 17, 30, // B
            17, 18, 20, 24, 20, 18, 17, // K
            31,  1,  2,  4,  8, 16, 31, // Z
             7,  2,  2,  2, 18, 18, 12, // J
            14, 17, 17, 17, 17, 17, 14, // 0
             4, 12,  4,  4,  4,  4, 14, // 1
            14, 17,  1,  2,  4,  8, 31, // 2
            30,  1,  1, 14,  1,  1, 30, // 3
             2,  6, 10, 18, 31,  2,  2, // 4
            31, 16, 16, 30,  1,  1, 30, // 5
            14, 16, 16, 30, 17, 17, 14, // 6
            31,  1,  2,  4,  8,  8,  8, // 7
            14, 17, 17, 14, 17, 17, 14, // 8
            14, 17, 17, 15,  1,  1, 14, // 9
             0,  0,  0,  0,  0,  0,  4, // .
             0,  4,  4, 31,  4,  4,  0, // +
             0,  1,  2,  4,  8, 16,  0, // /
             0,  0,  0,  0,  0,  0, 31, // _
            14, 17,  1,  2,  4,  0,  4, // ?
             0,  0,  0, 31,  0,  0,  0, // -
             0,  4,  4,  0,  4,  4,  0, // :
             0,  0,  0,  0,  0,  4,  8, // ,
             0,  0, 14,  1, 15, 17, 15, // a
            16, 16, 30, 17, 17, 17, 30,
             0,  0, 15, 16, 16, 16, 15,
             1,  1, 15, 17, 17, 17, 15,
             0,  0, 14, 17, 31, 16, 14,
             6,  8,  8, 30,  8,  8,  8,
             0,  0, 15, 17, 15,  1, 14,
            16, 16, 30, 17, 17, 17, 17,
             4,  0, 12,  4,  4,  4, 14,
             2,  0,  6,  2,  2, 18, 12,
            16, 16, 18, 20, 24, 20, 18,
            12,  4,  4,  4,  4,  4, 14,
             0,  0, 26, 21, 21, 21, 21,
             0,  0, 30, 17, 17, 17, 17,
             0,  0, 14, 17, 17, 17, 14,
             0,  0, 30, 17, 30, 16, 16,
             0,  0, 15, 17, 15,  1,  1,
             0,  0, 22, 25, 16, 16, 16,
             0,  0, 15, 16, 14,  1, 30,
             8,  8, 30,  8,  8,  8,  6,
             0,  0, 17, 17, 17, 19, 13,
             0,  0, 17, 17, 17, 10,  4,
             0,  0, 17, 17, 21, 21, 10,
             0,  0, 17, 10,  4, 10, 17,
             0,  0, 17, 17, 15,  1, 14,
             0,  0, 31,  2,  4,  8, 31, // z
             4,  4,  4,  4,  4,  0,  4, // !
            10, 10, 10,  0,  0,  0,  0, // "
            10, 10, 31, 10, 31, 10, 10, // #
             4, 15, 20, 14,  5, 30,  4, // $
            25, 25,  2,  4,  8, 19, 19, // %
            12, 18, 20,  8, 21, 18, 13, // &
             4,  4,  8,  0,  0,  0,  0, // '
             2,  4,  8,  8,  8,  4,  2, // (
             8,  4,  2,  2,  2,  4,  8, // )
             0, 21, 14, 31, 14, 21,  0, // *
             0,  4,  4,  0,  4,  4,  8, // ;
             1,  2,  4,  8,  4,  2,  1, // <
             0,  0, 31,  0, 31,  0,  0, // =
            16,  8,  4,  2,  4,  8, 16, // >
            14, 17, 23, 21, 23, 16, 14, // @
            14,  8,  8,  8,  8,  8, 14, // [
             0, 16,  8,  4,  2,  1,  0, // backslash
            14,  2,  2,  2,  2,  2, 14, // ]
             4, 10, 17,  0,  0,  0,  0, // ^
             8,  4,  2,  0,  0,  0,  0, // grave
             3,  4,  4,  8,  4,  4,  3, // {
             4,  4,  4,  4,  4,  4,  4, // |
            24,  4,  4,  2,  4,  4, 24, // }
             0,  0,  9, 22,  0,  0,  0  // ~
        };

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            pixels = null;
            if (texture) UnityEngine.Object.Destroy(texture);
            texture = null;
        }
    }
}
