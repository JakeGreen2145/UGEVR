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
        bool uploaded, disposed, lastEditingPlacement, lastNavigation;

        public Texture2D Render(PanelAction hover, PanelAction pressed, bool editingPlacement = false,
            ControlledPanelPlacement preview = ControlledPanelPlacement.Fixed, bool navigation = false)
        {
            if (disposed) throw new ObjectDisposedException("RecenterPanelTexture");
            if (editingPlacement)
            {
                if (hover < PanelAction.PreviewFixed || hover > PanelAction.Cancel) hover = PanelAction.None;
            }
            else
            {
                if (hover != PanelAction.Recenter && hover != PanelAction.Close) hover = PanelAction.None;
                preview = ControlledPanelPlacement.Fixed;
                navigation = false;
            }
            if (pressed != hover) pressed = PanelAction.None;
            if (texture && uploaded && hover == lastHover && pressed == lastPressed &&
                editingPlacement == lastEditingPlacement && preview == lastPreview && navigation == lastNavigation) return texture;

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
            if (editingPlacement)
            {
                PlacementButton(PanelAction.PreviewFixed, "FIXED", preview == ControlledPanelPlacement.Fixed, hover, pressed, navigation);
                PlacementButton(PanelAction.PreviewFollow, "FOLLOW", preview == ControlledPanelPlacement.HeadFollow, hover, pressed, navigation);
                PlacementButton(PanelAction.Apply, "APPLY", false, hover, pressed, navigation);
                PlacementButton(PanelAction.Cancel, "CANCEL", false, hover, pressed, navigation);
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
            uploaded = true;
            return texture;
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
                int first = Letters.IndexOf(letter) * 7;
                for (int row = 0; row < 7; ++row)
                    for (int col = 0; col < 5; ++col)
                        if ((Glyphs[first + row] & (16 >> col)) != 0)
                            Rect(start + col * scale, top + row * scale, scale, scale, color);
                start += 6 * scale;
            }
        }

        // Five bits per scanline, top to bottom. No font asset, canvas or scene dependency.
        const string Letters = "RECNTLOSFIXDWAPYV ";
        static readonly byte[] Glyphs = {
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
             0,  0,  0,  0,  0,  0,  0  // Space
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
