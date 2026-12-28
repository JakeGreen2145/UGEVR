using System;
using UnityEngine;

namespace Ugevr
{
    internal sealed class AgentChatPanelTexture : IDisposable
    {
        const int Width = AgentChatOverlay.Width, Height = AgentChatOverlay.Height;
        static readonly Color32 Charcoal = new Color32(22, 23, 25, 255);
        static readonly Color32 Slate = new Color32(39, 48, 60, 255);
        static readonly Color32 Ink = new Color32(248, 252, 255, 255);
        static readonly Color32 Accent = new Color32(255, 164, 104, 255);
        static readonly Color32 Mint = new Color32(117, 231, 208, 255);
        static readonly Color32 Red = new Color32(255, 118, 119, 255);
        readonly Color32[] pixels = new Color32[Width * Height];
        Texture2D texture;
        int version = -1;

        internal Texture2D Render(AgentChatOverlay chat)
        {
            if (texture && version == chat.Version) return texture;
            if (!texture)
            {
                texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
                texture.name = "UGEVR Agent Studio";
                texture.wrapMode = TextureWrapMode.Clamp;
                texture.filterMode = FilterMode.Bilinear;
            }
            Rect(0, 0, Width, Height, Charcoal);
            Rect(0, 0, Width, 5, Accent);
            Text("UGEVR AGENT STUDIO", 20, 21, 4, Ink);
            Rect(480, 14, 228, 38, Slate);
            string badge = chat.Badge == "thinking" ? "THINKING..." : chat.Badge.ToUpperInvariant();
            Text(badge, 492, 22, 3, chat.Badge == "error" ? Red : Accent, 11);
            string mic = chat.Voice == "idle" ? chat.Mic ? "REQUESTED" : "OFF" : chat.Voice.ToUpperInvariant();
            Text("MIC: " + mic, 738, 22, 3, chat.Voice == "error" ? Red : Mint, 18);
            if (chat.Recording) Text("REC", 1110, 22, 3, Red);
            Text("SELECTED  " + (chat.Selection ?? "-"), 20, 68, 2, Mint, 40);
            if (!string.IsNullOrEmpty(chat.Notice)) Text(chat.Notice, 518, 68, 2, Accent, 55);

            Rect(16, 174, Width - 38, 274, new Color32(14, 18, 23, 255));
            if (chat.Lines.Count == 0) Text("Type a message or select MIC PTT to dictate.", 42, 207, 3, Ink);
            int end = chat.Lines.Count - chat.ScrollOffset;
            int start = Math.Max(0, end - AgentChatOverlay.VisibleLines);
            for (int i = start; i < end; ++i)
            {
                var line = chat.Lines[i];
                int top = 185 + (i - start) * 29;
                if (line.Role.Length != 0)
                {
                    Rect(28, top - 2, 104, 25, Slate);
                    Text(line.Role.ToUpperInvariant(), 40, top + 3, 2,
                        line.Role == "user" ? Accent : line.Role == "agent" ? Mint : Ink);
                }
                Text(line.Text, 150, top, 3, Ink, AgentChatOverlay.Columns);
            }
            int range = Math.Max(1, chat.Lines.Count - AgentChatOverlay.VisibleLines);
            Rect(1168, 184 + 208 * (range - chat.ScrollOffset) / range, 5, 46, Mint);
            Rect(16, 458, Width - 38, 48, Slate);
            string draft = chat.Draft;
            if (draft.Length > 60) draft = draft.Substring(draft.Length - 60);
            Text("> " + draft + "|", 32, 471, 3, Ink);

            for (int row = 0; row < chat.Rows.Length; ++row)
            {
                int pitch = chat.Pitch(row), top = AgentChatOverlay.Top(row), height = AgentChatOverlay.KeyHeight(row);
                for (int col = 0; col < chat.Rows[row].Length; ++col)
                {
                    bool focus = row == chat.Row && col == chat.Column;
                    string label = chat.Label(chat.Rows[row][col]);
                    int x = 16 + pitch * col, width = pitch - 6;
                    int scale = Math.Min(label.Length == 1 ? 5 : 3, width / (6 * label.Length));
                    Rect(x, top, width, height, focus ? Accent : Slate);
                    if (!focus && label == "SEND") Rect(x, top + height - 4, width, 4, Mint);
                    Text(label, x + (width - (label.Length * 6 - 1) * scale) / 2,
                        top + (height - 7 * scale) / 2, scale, focus ? Charcoal : Ink);
                }
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, false);
            version = chat.Version;
            return texture;
        }

        void Text(string text, int x, int y, int scale, Color32 color, int limit = 64)
        {
            for (int i = 0; i < text.Length && i < limit; ++i)
            {
                int glyph = RecenterPanelTexture.Letters.IndexOf(text[i]);
                if (glyph < 0) glyph = RecenterPanelTexture.Letters.IndexOf('?');
                for (int row = 0; row < 7; ++row)
                {
                    byte bits = RecenterPanelTexture.Glyphs[glyph * 7 + row];
                    for (int col = 0; col < 5; ++col)
                        if ((bits & (16 >> col)) != 0)
                            Rect(x + col * scale, y + row * scale, scale, scale, color);
                }
                x += 6 * scale;
            }
        }

        void Rect(int x, int y, int width, int height, Color32 color)
        {
            for (int row = y; row < y + height; ++row)
            {
                int start = (Height - 1 - row) * Width + x;
                for (int i = 0; i < width; ++i) pixels[start + i] = color;
            }
        }

        public void Dispose()
        {
            if (texture) UnityEngine.Object.Destroy(texture);
            texture = null;
        }
    }
}
