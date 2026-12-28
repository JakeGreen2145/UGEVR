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

    internal static void Draw(Graphics g, Rectangle bounds, Image? image, bool banner)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 || SystemInformation.HighContrast) return;
        using var backdrop = new LinearGradientBrush(bounds, DesktopTheme.Surface, Color.FromArgb(61, 52, 64), 12f);
        g.FillRectangle(backdrop, bounds);
        if (image != null)
        {
            // Preserve the entire local cover, including portrait covers and header text.
            double scale = Math.Min((banner ? bounds.Width * .37 : bounds.Width) / image.Width,
                (double)bounds.Height / image.Height);
            int w = Math.Max(1, (int)(image.Width * scale)), h = Math.Max(1, (int)(image.Height * scale));
            int x = banner ? bounds.Right - w : bounds.Left + (bounds.Width - w) / 2;
            g.DrawImage(image, x, bounds.Top + (bounds.Height - h) / 2, w, h);
        }
        else
        {
            int size = Math.Min(bounds.Width / 3, bounds.Height) / 2;
            int x = banner ? bounds.Right - size * 2 : bounds.Left + (bounds.Width - size) / 2;
            Mark(g, new Rectangle(x, bounds.Top + (bounds.Height - size) / 2, size, size * 26 / 32),
                Color.FromArgb(112, DesktopTheme.Accent));
        }
    }
}

internal sealed class DesktopBanner : Panel
{
    internal DesktopGameTile? Tile;

    internal DesktopBanner()
    {
        DoubleBuffered = true;
        BackColor = DesktopTheme.Surface;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        DesktopArtwork.Draw(e.Graphics, ClientRectangle, Tile?.Image, banner: true);
    }
}

internal sealed class DesktopGameTile : Button
{
    internal string Store = "Manual";
    internal string State = "Detected";
    internal bool Selected;
    internal string Title => Text.Split('\n', 2)[0].TrimEnd('\r');
    int Inset => LogicalToDeviceUnits(12);
    int CoverHeight => Math.Clamp(Width / 2, LogicalToDeviceUnits(100), LogicalToDeviceUnits(220));

    internal void FitText()
    {
        Height = CoverHeight + Font.Height * 2 + Inset * 3;
        AccessibleName = $"{Title}, {Store}, {State}";
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        bool highlight = Selected || (Enabled && ClientRectangle.Contains(PointToClient(MousePosition)));
        g.Clear(DesktopTheme.Card);
        DesktopArtwork.Draw(g, new Rectangle(0, 0, Width, CoverHeight), Image, banner: false);
        var title = new Rectangle(Inset, CoverHeight + Inset, Width - Inset * 2, Font.Height + 3);
        const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g, Title, Font, title, DesktopTheme.Ink, flags);
        var chip = new Rectangle(Inset, Height - Inset - Font.Height - 4,
            Math.Min(Width / 2, TextRenderer.MeasureText(Store, Font).Width + Inset), Font.Height + 6);
        TextRenderer.DrawText(g, Store, Font, chip, DesktopTheme.Ink, DesktopTheme.Live, flags | TextFormatFlags.HorizontalCenter);
        var state = Rectangle.FromLTRB(chip.Right + Inset / 2, chip.Top, Width - Inset, chip.Bottom);
        TextRenderer.DrawText(g, State, Font, state, DesktopTheme.Ink, flags | TextFormatFlags.Right);
        using var border = new Pen(Focused ? DesktopTheme.Ink : highlight ? DesktopTheme.Accent : DesktopTheme.Edge,
            LogicalToDeviceUnits(Focused || highlight ? 3 : 1));
        g.DrawRectangle(border, 1, 1, Width - 3, Height - 3);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); FitText(); }
}
#endif
