#if WINDOWS
using System.Drawing;
using System.Windows.Forms;

namespace UGEVR.Frontend;

internal static class DesktopTheme
{
    internal static Color Window => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(24, 25, 28);
    internal static Color Surface => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(33, 35, 40);
    internal static Color Card => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(44, 47, 54);
    internal static Color Ink => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(247, 244, 241);
    internal static Color Accent => Color.FromArgb(255, 164, 104);
    internal static Color Edge => Color.FromArgb(96, 99, 107);
    internal static Color Live => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(37, 68, 63);
    internal static Color Restart => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(75, 56, 43);

    internal static void Apply(Form form)
    {
        form.BackColor = Window;
        form.ForeColor = Ink;
    }

    internal static void Style(Button button, bool primary = false)
    {
        if (SystemInformation.HighContrast) return;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = primary ? Accent : Edge;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(255, 184, 139) : Card;
        button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(229, 141, 85) : Surface;
        button.UseVisualStyleBackColor = false;
        button.BackColor = primary ? Accent : Surface;
        button.ForeColor = primary ? Color.FromArgb(32, 21, 15) : Ink;
    }

    internal static void Style(TextBox box)
    {
        box.BackColor = Card;
        box.ForeColor = Ink;
        box.BorderStyle = BorderStyle.FixedSingle;
    }

    internal static Label Section(string text, Color background) => new()
    {
        AutoSize = true, Text = text, BackColor = background, ForeColor = Ink,
        Margin = new Padding(3, 12, 3, 4), Padding = new Padding(8, 4, 8, 4)
    };
}

internal sealed class DesktopGameTile : Button
{
    internal string? Store;
    internal bool Selected;
    const TextFormatFlags TitleFlags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

    int Inset => LogicalToDeviceUnits(12);
    string Title => Text.Split('\n', 2)[0].TrimEnd('\r');
    int TitleWidth => Math.Max(1, ClientSize.Width - Inset * 2 - (Image == null ? 0 : Image.Width + Inset));
    int ChipHeight => Store == null ? 0 : Font.Height + Inset;

    internal void FitText()
    {
        var height = TextRenderer.MeasureText(Title, Font, new Size(TitleWidth, int.MaxValue), TitleFlags).Height;
        Height = Math.Max(LogicalToDeviceUnits(88), height + ChipHeight + Inset * 2);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (SystemInformation.HighContrast)
        {
            base.OnPaint(e);
            return;
        }

        bool hovered = Enabled && ClientRectangle.Contains(PointToClient(MousePosition));
        var surface = Selected || hovered ? DesktopTheme.Surface : DesktopTheme.Card;
        e.Graphics.Clear(surface);
        using var border = new Pen(Selected ? DesktopTheme.Accent : DesktopTheme.Edge);
        e.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        int x = Inset;
        if (Image is { } artwork)
        {
            e.Graphics.DrawImageUnscaled(artwork, x, Math.Max(0, (Height - artwork.Height) / 2));
            x += artwork.Width + Inset;
        }
        var title = new Rectangle(x, Inset, TitleWidth, Math.Max(1, Height - ChipHeight - Inset * 2));
        TextRenderer.DrawText(e.Graphics, Title, Font, title, DesktopTheme.Ink, TitleFlags);
        if (Store is { } store)
        {
            int horizontalPadding = LogicalToDeviceUnits(6);
            int width = Math.Min(TitleWidth, TextRenderer.MeasureText(store, Font).Width + 2 * horizontalPadding);
            var chip = new Rectangle(x, Height - Inset - Font.Height - 3, width, Font.Height + 3);
            using var fill = new SolidBrush(DesktopTheme.Live);
            e.Graphics.FillRectangle(fill, chip);
            chip.Inflate(-Math.Min(horizontalPadding, width / 3), 0);
            TextRenderer.DrawText(e.Graphics, store, Font, chip, DesktopTheme.Ink,
                TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4), DesktopTheme.Ink, surface);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        Invalidate();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        FitText();
    }
}
#endif
