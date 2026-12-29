#if WINDOWS
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace UGEVR.Frontend;

internal static class DesktopArtwork
{
    internal static void Mark(Graphics graphics, Rectangle area, Color color)
    {
        var state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TranslateTransform(area.X, area.Y);
        graphics.ScaleTransform(area.Width / 32f, area.Height / 26f);
        using var brush = new SolidBrush(color);
        graphics.FillPolygon(brush, new Point[] { new(4, 2), new(11, 2), new(7, 15), new(12, 20),
            new(18, 2), new(24, 2), new(16, 25), new(8, 25), new(0, 17) });
        graphics.FillPolygon(brush, new Point[] { new(26, 2), new(32, 2), new(24, 25), new(18, 25) });
        graphics.Restore(state);
    }

    internal static void Fill(Graphics g, Rectangle bounds, Image image)
    {
        // Crop symmetrically instead of distorting covers or wide hero art.
        float scale = Math.Max((float)bounds.Width / image.Width, (float)bounds.Height / image.Height);
        float w = bounds.Width / scale, h = bounds.Height / scale;
        var state = g.Save();
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(image, bounds, (image.Width - w) / 2, (image.Height - h) / 2, w, h, GraphicsUnit.Pixel);
        g.Restore(state);
    }

    internal static void Fallback(Graphics g, Rectangle bounds)
    {
        using var backdrop = new LinearGradientBrush(bounds, DesktopTheme.Surface, Color.FromArgb(61, 52, 64), 45f);
        g.FillRectangle(backdrop, bounds);
        int size = Math.Min(bounds.Width, bounds.Height) / 3;
        Mark(g, new(bounds.Right - bounds.Width / 2 - size / 2, bounds.Top + bounds.Height / 3 - size / 2,
            size, size * 26 / 32), Color.FromArgb(150, DesktopTheme.Accent));
    }
}

internal sealed class DesktopBanner : Panel
{
    internal DesktopGameTile? Tile;
    internal Bitmap? Artwork { get; private set; }

    internal void SetArtwork(Bitmap? artwork)
    {
        Artwork?.Dispose();
        Artwork = artwork;
        Invalidate(true);
    }

    internal DesktopBanner()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = DesktopTheme.Surface;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Artwork?.Dispose();
            Artwork = null;
        }
        base.Dispose(disposing);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        if (SystemInformation.HighContrast || Width <= 0 || Height <= 0) return;
        var g = e.Graphics;
        if (Artwork != null)
            DesktopArtwork.Fill(g, ClientRectangle, Artwork);
        else if (Tile?.Image is { } cover)
        {
            int width = Math.Min(Width, Height * cover.Width / cover.Height);
            g.DrawImage(cover, Width - width, 0, width, Height);
        }
        else
        {
            int size = Height / 2;
            DesktopArtwork.Mark(g, new(Width - size * 2, (Height - size) / 2, size, size * 26 / 32),
                Color.FromArgb(90, DesktopTheme.Accent));
        }
        using var shade = new LinearGradientBrush(ClientRectangle, Color.FromArgb(235, DesktopTheme.Surface),
            Color.FromArgb(0, DesktopTheme.Surface), LinearGradientMode.Horizontal);
        shade.Blend = new Blend { Positions = [0, .35f, .8f, 1], Factors = [0, .21f, .95f, 1] };
        g.FillRectangle(shade, ClientRectangle);
    }
}

internal sealed class DesktopGameTile : Button
{
    internal string Store = "Manual";
    internal string State = "Detected";
    internal bool Selected;
    internal string Title => Text.Split('\n', 2)[0].TrimEnd('\r');

    internal void FitText()
    {
        Height = Width * 3 / 2;
        AccessibleName = $"{Title}, {Store}, {State}";
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width <= 0 || Height <= 0) return;
        var g = e.Graphics;
        bool hover = Enabled && ClientRectangle.Contains(PointToClient(MousePosition));
        bool poster = !SystemInformation.HighContrast && Image is { } image && image.Width < image.Height;
        g.Clear(DesktopTheme.Card);
        if (poster)
            DesktopArtwork.Fill(g, ClientRectangle, Image!);
        else if (!SystemInformation.HighContrast)
        {
            DesktopArtwork.Fallback(g, ClientRectangle);
            if (Image != null)
            {
                int height = Width * Image.Height / Image.Width;
                g.DrawImage(Image, 0, (Height / 2 - height) / 2, Width, height);
            }
        }

        if (!poster || hover || Focused)
        {
            int inset = LogicalToDeviceUnits(10);
            int top = Math.Max(0, Height - Font.Height * 3 - inset * 3);
            if (poster)
            {
                using var shade = new LinearGradientBrush(new Rectangle(0, top, Width, Height - top),
                    Color.Transparent, Color.FromArgb(250, DesktopTheme.Surface), LinearGradientMode.Vertical);
                shade.Blend = new Blend { Positions = [0, .36f, 1], Factors = [0, .9f, 1] };
                g.FillRectangle(shade, 0, top, Width, Height - top);
            }
            var line = new Rectangle(inset, Height - inset - Font.Height, Width - inset * 2, Font.Height);
            const TextFormatFlags flags = TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            TextRenderer.DrawText(g, Title, Font, Rectangle.FromLTRB(inset, poster ? top + inset : Height / 2,
                line.Right, line.Top - inset / 2), DesktopTheme.Ink, flags | TextFormatFlags.WordBreak | TextFormatFlags.Bottom);
            TextRenderer.DrawText(g, $"{Store} · {State}", Font, line, DesktopTheme.Ink, flags | TextFormatFlags.SingleLine);
        }
        if (Focused || hover || Selected)
        {
            using var border = new Pen(Focused ? DesktopTheme.Ink : DesktopTheme.Accent,
                LogicalToDeviceUnits(3)) { Alignment = PenAlignment.Inset };
            g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); FitText(); }
}
#endif
