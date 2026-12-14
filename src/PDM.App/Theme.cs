using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace PDM.App;

/// <summary>Colours of the classic light look and of the dark look.</summary>
internal static class Theme
{
    public static bool Dark => Application.IsDarkModeEnabled;
    private static Color Pick(int dark, int light) => Color.FromArgb(unchecked((int)0xFF000000) | (Dark ? dark : light));

    public static Color Window => Pick(0x3B3B3B, 0xF0F0F0);
    public static Color Text => Pick(0xFFFFFF, 0x000000);
    public static Color Dim => Pick(0x9A9A9A, 0x7A7A7A);
    public static Color MenuBar => Pick(0x383838, 0xFFFFFF);
    public static Color Menu => Pick(0x545454, 0xF9F9F9);
    public static Color MenuHot => Pick(0x6C6C6C, 0xCDE8FF);
    public static Color Line => Pick(0xDCDCDC, 0xA0A0A0);
    public static Color ToolbarTop => Pick(0x646464, 0xFDFDFD);
    public static Color ToolbarBottom => Pick(0x5A5A5A, 0xE3E9F1);
    public static Color Input => Pick(0x2D2D2D, 0xFFFFFF);
    public static Color List => Pick(0x5F5F5F, 0xFFFFFF);
    public static Color Header => Pick(0x313131, 0xF5F5F5);
    public static Color Grid => Pick(0x757575, 0xE4E4E4);
    public static Color Selected => Pick(0x4F809E, 0x0078D7);
    public static Color SelectedText => Color.White;
    public static Color Accent => Pick(0x3FC7D4, 0x2563C9);
    public static Color Progress => Color.FromArgb(6, 176, 37);
    public static Color Segment => Pick(0x4C9BE8, 0x1F5FD0);

    public static readonly Font Font = new("Tahoma", 8.25f);
    public static readonly Font Bold = new("Tahoma", 8.25f, FontStyle.Bold);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(nint h, string? app, string? id);
    /// <summary>Dark scroll bars for lists and trees.</summary>
    public static void DarkScroll(Control c)
    {
        void Apply() { if (Dark) SetWindowTheme(c.Handle, "DarkMode_Explorer", null); }
        if (c.IsHandleCreated) Apply();
        c.HandleCreated += (_, _) => Apply();
    }
}

internal sealed class PdmRenderer : ToolStripProfessionalRenderer
{
    public PdmRenderer() => RoundedEdges = false;

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        var r = new Rectangle(Point.Empty, e.ToolStrip.Size);
        if (r.Width == 0 || r.Height == 0) return;
        if (e.ToolStrip is MenuStrip) Fill(Theme.MenuBar);
        else if (e.ToolStrip is ToolStripDropDown) Fill(Theme.Menu);
        else
        {
            using var b = new LinearGradientBrush(r, Theme.ToolbarTop, Theme.ToolbarBottom, 90f);
            e.Graphics.FillRectangle(b, r);
        }
        void Fill(Color c) { using var b = new SolidBrush(c); e.Graphics.FillRectangle(b, r); }
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var p = new Pen(Theme.Dark ? Color.FromArgb(0x75, 0x75, 0x75) : Theme.Line);
        if (e.ToolStrip is ToolStripDropDown) e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        else if (e.ToolStrip is MenuStrip)
        {
            using var line = new Pen(Theme.Line);
            e.Graphics.DrawLine(line, 0, e.ToolStrip.Height - 1, e.ToolStrip.Width, e.ToolStrip.Height - 1);
        }
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Enabled || !(e.Item.Selected || e.Item.Pressed)) return;
        using var b = new SolidBrush(Theme.MenuHot);
        e.Graphics.FillRectangle(b, 2, 0, e.Item.Width - 4, e.Item.Height);
    }

    protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Enabled || !(e.Item.Selected || e.Item.Pressed)) return;
        using var b = new SolidBrush(Color.FromArgb(e.Item.Pressed ? 70 : 40, Theme.Dark ? Color.White : Color.SteelBlue));
        e.Graphics.FillRectangle(b, 1, 1, e.Item.Width - 2, e.Item.Height - 2);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var p = new Pen(Theme.Dark ? Color.FromArgb(0x78, 0x78, 0x78) : Color.Gainsboro);
        e.Graphics.DrawLine(p, 4, e.Item.Height / 2, e.Item.Width - 4, e.Item.Height / 2);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, e.Item.Enabled ? Theme.Text : Theme.Dim, e.TextFormat);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Theme.Text;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        using var p = new Pen(Theme.Text, 1.6f);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawLines(p, [new PointF(r.Left + 3, r.Top + r.Height / 2f), new PointF(r.Left + r.Width * .42f, r.Bottom - 4), new PointF(r.Right - 3, r.Top + 4)]);
    }
}
