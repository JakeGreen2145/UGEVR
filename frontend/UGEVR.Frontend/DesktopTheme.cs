#if WINDOWS
using System.Drawing;
using System.Windows.Forms;

namespace UGEVR.Frontend;

internal static class DesktopTheme
{
    internal static Color Window => SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(20, 21, 25);
    internal static Color Surface => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(16, 17, 21);
    internal static Color Card => SystemInformation.HighContrast ? SystemColors.Control : Color.FromArgb(32, 33, 39);
    internal static Color Ink => SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(245, 245, 247);
    internal static Color Accent => SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(255, 145, 85);
    internal static Color Edge => SystemInformation.HighContrast ? SystemColors.WindowFrame : Color.FromArgb(61, 63, 72);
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
        button.Padding = new Padding(8, 4, 8, 4);
        button.Paint += (_, e) =>
        {
            if (!button.Focused || !button.Enabled) return;
            using var focus = new Pen(button.ForeColor, button.LogicalToDeviceUnits(2));
            e.Graphics.DrawRectangle(focus, Rectangle.Inflate(button.ClientRectangle, -3, -3));
        };
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = primary ? Accent : Edge;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(255, 184, 139) : Color.FromArgb(56, 58, 67);
        button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(229, 141, 85) : Surface;
        button.UseVisualStyleBackColor = false;
        button.BackColor = primary ? Accent : Color.FromArgb(39, 41, 47);
        button.ForeColor = primary ? Color.FromArgb(32, 21, 15) : Ink;
    }

    internal static void Style(ComboBox box)
    {
        if (SystemInformation.HighContrast) return;
        box.DrawMode = DrawMode.OwnerDrawFixed;
        box.ItemHeight = box.Font.Height + box.LogicalToDeviceUnits(6);
        box.FontChanged += (_, _) => box.ItemHeight = box.Font.Height + box.LogicalToDeviceUnits(6);
        box.DrawItem += (_, e) =>
        {
            bool selected = (e.State & DrawItemState.Selected) != 0 && box.DroppedDown;
            using var background = new SolidBrush(selected ? Edge : Card);
            e.Graphics.FillRectangle(background, e.Bounds);
            if (e.Index < 0 || e.Index >= box.Items.Count) return;
            TextRenderer.DrawText(e.Graphics, box.GetItemText(box.Items[e.Index]), box.Font, e.Bounds,
                box.Enabled ? Ink : Color.FromArgb(185, 188, 199), TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            if ((e.State & DrawItemState.Focus) != 0)
                ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds, Ink, Card);
        };
        box.FlatStyle = FlatStyle.Flat;
        box.BackColor = Card;
        box.ForeColor = Ink;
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

#endif
