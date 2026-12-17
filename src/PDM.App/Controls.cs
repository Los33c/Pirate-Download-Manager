using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using PDM.Core;

namespace PDM.App;

internal static class Ui
{
    public static DialogResult Message(IWin32Window? owner, string text, string title, MessageBoxButtons buttons, MessageBoxIcon icon) =>
        MessageBox.Show(owner, text, title, buttons, icon, MessageBoxDefaultButton.Button1,
            L.IsRightToLeft ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : 0);
}

/// <summary>Base for every dialog: fixed size, theme colours, 96 DPI design coordinates and short helpers to place controls.</summary>
internal class DialogBase : Form
{
    protected DialogBase(string title, int width, int height)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Theme.Font;
        Text = title;
        Icon = Icons.App;
        ClientSize = new Size(width, height);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Window;
        ForeColor = Theme.Text;
        if (L.IsRightToLeft) RightToLeft = RightToLeft.Yes;
    }

    /// <summary>Call at the end of the constructor so everything is scaled once.</summary>
    protected void Done()
    {
        // English is laid out to fit, except a tab strip that gained a tab, which widens the dialog as other languages do.
        if (L.Code != "en" || Descendants(this).OfType<TabPanel>().Any(t => !Fits(t, 1, ScreenUnit))) Stretch();
        if (L.IsRightToLeft) Mirror(this, ClientSize.Width);
        ResumeLayout(false);
        PerformLayout();
    }

    // ---------------------------------------------------------------- other languages

    private const double MaxStretch = 1.6;
    private readonly HashSet<Control> _data = [];
    private readonly Dictionary<Control, string[]> _alternatives = [];

    /// <summary>A label for names and values, which are cut off instead of making the dialog wider.</summary>
    protected Label AddData(string text, int x, int y, int w, int h = 18)
    {
        var l = AddLabel(text, x, y, w, h: h);
        _data.Add(l);
        return l;
    }

    /// <summary>Texts a control shows later, so there is room for them too.</summary>
    protected void AlsoFits(Control c, params string[] texts) => _alternatives[c] = texts;

    /// <summary>Texts are measured in screen pixels, the design is in 96 DPI.</summary>
    private static float ScreenUnit { get { using var screen = Graphics.FromHwnd(0); return screen.DpiX / 96; } }

    /// <summary>The design is laid out for English. Most languages need more room, so the whole dialog grows sideways until the texts fit.</summary>
    private void Stretch()
    {
        var unit = ScreenUnit;
        var all = Descendants(this).ToArray();
        var factor = 1.0;
        while (factor < MaxStretch && !all.All(c => Fits(c, factor, unit))) factor += 0.04;

        // A container only ever moves its children along when it is resized itself, so the order does not matter.
        foreach (var c in all)
        {
            if (c is Panel) continue; // the tab strip lays out its pages
            c.SetBounds((int)Math.Round(c.Left * factor), 0, (int)Math.Round(c.Width * factor), 0, BoundsSpecified.X | BoundsSpecified.Width);
            if (c is GridList g) foreach (ColumnHeader h in g.Columns) h.Width = (int)(h.Width * factor);
        }
        ClientSize = new Size((int)Math.Round(ClientSize.Width * factor), ClientSize.Height);
        foreach (var c in all)
            for (var size = c.Font.Size - 0.5f; size >= 6.5f && !Fits(c, 1, unit); size -= 0.5f) c.Font = new Font(c.Font.FontFamily, size, c.Font.Style);
    }

    private bool Fits(Control c, double factor, float unit)
    {
        if (c is TabPanel t) return t.StripWidth / unit <= c.Width * factor;
        if (_data.Contains(c) || c is not (Label or Button or CheckBox)) return true;
        var room = (int)((c.Width * factor - c switch { Button => 10, CheckBox => 20, _ => 7 }) * unit);
        if (c is Label && c.Height >= 30)
            return TextRenderer.MeasureText(c.Text, c.Font, new Size(room, int.MaxValue), TextFormatFlags.WordBreak).Height <= c.Height * unit;
        return _alternatives.GetValueOrDefault(c, []).Append(c.Text).All(s => TextRenderer.MeasureText(s, c.Font, Size.Empty, TextFormatFlags.NoPadding).Width <= room);
    }

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent is Form or TabPanel or Panel or GroupBox ? parent.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c)) : [];

    /// <summary>Right-to-left languages read the dialog from the other side.</summary>
    private static void Mirror(Control parent, int width)
    {
        foreach (Control c in parent.Controls)
        {
            if (parent is not TabPanel) c.Left = width - c.Right;
            if (c is TabPanel or Panel or GroupBox) Mirror(c, c.Width);
        }
    }

    // ---------------------------------------------------------------- placing

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (Modal && Owner is { } o)
            Location = new Point(o.Left + (o.Width - Width) / 2, Math.Max(Screen.FromControl(o).WorkingArea.Top, o.Top + (o.Height - Height) / 2));
    }

    protected T Place<T>(T c, int x, int y, int w, int h, Control? parent = null) where T : Control
    {
        c.SetBounds(x, y, w, h);
        (parent ?? this).Controls.Add(c);
        return c;
    }

    protected Label AddLabel(string text, int x, int y, int w, Control? parent = null, ContentAlignment align = ContentAlignment.MiddleLeft, int h = 18) =>
        Place(new Label { Text = text, TextAlign = align, AutoEllipsis = true, UseMnemonic = false }, x, y, w, h, parent);

    protected TextBox AddInput(string text, int x, int y, int w, Control? parent = null, int h = 21)
    {
        var t = new TextBox { Text = text, BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Multiline = h > 24, RightToLeft = RightToLeft.No };
        if (h > 24) t.ScrollBars = ScrollBars.Vertical;
        return Place(t, x, y, w, h, parent);
    }

    protected Button AddButton(string text, int x, int y, int w, Action click, Control? parent = null)
    {
        var b = Place(new Button { Text = text, UseVisualStyleBackColor = true }, x, y, w, 24, parent);
        b.Click += (_, _) => click();
        return b;
    }

    protected CheckBox AddCheck(string text, bool on, int x, int y, int w, Control? parent = null) =>
        Place(new CheckBox { Text = text, Checked = on }, x, y, w, 20, parent);

    protected NumericUpDown AddNumber(int value, int min, int max, int x, int y, int w, Control? parent = null)
    {
        var n = new NumericUpDown { Minimum = min, Maximum = max, BackColor = Theme.Input, ForeColor = Theme.Text };
        n.Value = Math.Clamp(value, min, max);
        return Place(n, x, y, w, 21, parent);
    }

    protected ComboBox AddCombo(IEnumerable<string> items, string selected, int x, int y, int w, Control? parent = null)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FormattingEnabled = true };
        c.Format += (_, e) => e.Value = L.T((string)e.ListItem!); // category names stay English underneath
        c.Items.AddRange([.. items]);
        Place(c, x, y, w, 21, parent);
        c.SelectedItem = selected;
        return c;
    }

    protected static IEnumerable<string> CategoryNames => Categories.All.Select(c => c.Name).Prepend(Categories.General);

    protected void Warn(string text) => Ui.Message(this, text, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
}

/// <summary>Classic looking tab strip plus pages. The stock TabControl has no usable dark look.</summary>
internal sealed class TabPanel : Control
{
    private readonly List<(string Title, Panel Page)> _tabs = [];
    private int _selected = -1;

    public TabPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = Theme.Window;
        ForeColor = Theme.Text;
    }

    private static Color PageColor => Theme.Dark ? Theme.Window : Color.White;
    private int StripHeight => LogicalToDeviceUnits(23);

    public Panel AddPage(string title)
    {
        var p = new Panel { BackColor = PageColor, ForeColor = Theme.Text, Visible = false };
        _tabs.Add((title, p));
        Controls.Add(p);
        LayoutPages();
        if (_selected < 0) SelectPage(0);
        return p;
    }

    public void SelectPage(int index)
    {
        if (index < 0 || index >= _tabs.Count) return;
        _selected = index;
        for (var i = 0; i < _tabs.Count; i++) _tabs[i].Page.Visible = i == index;
        Invalidate();
    }

    private void LayoutPages()
    {
        foreach (var (_, p) in _tabs) p.SetBounds(1, StripHeight, Math.Max(0, Width - 2), Math.Max(0, Height - StripHeight - 1));
    }

    protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); LayoutPages(); }

    /// <summary>Room the tabs need, in pixels.</summary>
    public int StripWidth => _tabs.Sum(t => TabWidth(t.Title)) + 4;
    private int TabWidth(string title) => TextRenderer.MeasureText(title, Font).Width + LogicalToDeviceUnits(12);

    private IEnumerable<Rectangle> TabRects()
    {
        var x = 2;
        foreach (var (title, _) in _tabs)
        {
            var w = TabWidth(title);
            yield return new Rectangle(RightToLeft == RightToLeft.Yes ? Width - x - w - 1 : x, 2, w, StripHeight - 2);
            x += w;
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var i = 0;
        foreach (var r in TabRects())
        {
            if (r.Contains(e.Location)) { SelectPage(i); return; }
            i++;
        }
    }

    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var forward = RightToLeft == RightToLeft.Yes ? Keys.Left : Keys.Right;
        if (e.KeyCode is Keys.Left or Keys.Right) SelectPage(_selected + (e.KeyCode == forward ? 1 : -1));
        base.OnKeyDown(e);
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using var border = new Pen(Theme.Dark ? Color.FromArgb(0x80, 0x80, 0x80) : Color.FromArgb(0xC8, 0xC8, 0xC8));
        using var pageBrush = new SolidBrush(PageColor);
        using var offBrush = new SolidBrush(Theme.Dark ? Color.FromArgb(0x2D, 0x2D, 0x2D) : Color.FromArgb(0xF0, 0xF0, 0xF0));
        g.DrawRectangle(border, 0, StripHeight - 1, Width - 1, Height - StripHeight);
        var i = 0;
        foreach (var rect in TabRects())
        {
            var r = rect;
            var on = i == _selected;
            if (!on) { r.Y += 2; r.Height -= 3; }
            g.FillRectangle(on ? pageBrush : offBrush, r);
            g.DrawLines(border, [new Point(r.Left, r.Bottom), r.Location, new Point(r.Right, r.Top), new Point(r.Right, r.Bottom)]);
            if (on) g.FillRectangle(pageBrush, r.Left + 1, r.Bottom - 2, r.Width - 1, 3);
            TextRenderer.DrawText(g, _tabs[i].Title, Font, r, Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (on && Focused) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(r, -3, -3), Theme.Text, PageColor);
            i++;
        }
    }
}

/// <summary>Plain green progress bar.</summary>
internal sealed class ProgressStrip : Control
{
    private double _percent;

    public ProgressStrip() => SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double Percent
    {
        get => _percent;
        set { if (Math.Abs(_percent - value) >= 0.01) { _percent = value; Invalidate(); } }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        using var back = new SolidBrush(Theme.Dark ? Theme.Input : Color.FromArgb(0xE6, 0xE6, 0xE6));
        e.Graphics.FillRectangle(back, r);
        var w = (int)(r.Width * _percent / 100);
        if (w > 0)
        {
            using var b = new LinearGradientBrush(r, ControlPaint.Light(Theme.Progress, .6f), Theme.Progress, 90f);
            e.Graphics.FillRectangle(b, 1, 1, w, r.Height - 1);
        }
        using var p = new Pen(Theme.Dark ? Color.FromArgb(0x80, 0x80, 0x80) : Color.FromArgb(0xBC, 0xBC, 0xBC));
        e.Graphics.DrawRectangle(p, r);
    }
}

/// <summary>Shows which parts of the file are here and where each connection is writing.</summary>
internal sealed class SegmentStrip : Control
{
    private SegmentView[] _segments = [];
    private long _total;

    public SegmentStrip() => SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

    public void SetSegments(SegmentView[] segments, long total) { _segments = segments; _total = total; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Dark ? Theme.Input : Color.White);
        if (_total > 0)
        {
            using var done = new SolidBrush(Theme.Segment);
            using var head = new SolidBrush(Theme.Dark ? Color.FromArgb(0xFF, 0x8A, 0x5C) : Color.FromArgb(0xE0, 0x30, 0x20));
            var scale = (Width - 2f) / _total;
            foreach (var s in _segments)
                if (s.Pos > s.Start) g.FillRectangle(done, 1 + s.Start * scale, 1, Math.Max(1, (s.Pos - s.Start) * scale), Height - 2);
            foreach (var s in _segments)
                if (s.Active && s.Pos <= s.End) g.FillRectangle(head, 1 + s.Pos * scale, 1, 2, Height - 2);
        }
        using var p = new Pen(Theme.Dark ? Color.FromArgb(0x80, 0x80, 0x80) : Color.FromArgb(0xBC, 0xBC, 0xBC));
        g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
    }
}

/// <summary>Details list with IDM's cell grid, dark header and no flicker.</summary>
internal sealed class GridList : ListView
{
    private const int WM_PAINT = 0xF;

    [DllImport("user32.dll")] private static extern int GetScrollPos(nint h, int bar);

    /// <summary>Picture for the first column, or null.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<ListViewItem, Image?>? RowImage { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public (int Column, bool Descending)? SortMark { get; set; }

    public GridList()
    {
        View = View.Details;
        FullRowSelect = true;
        HideSelection = false;
        OwnerDraw = true;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BorderStyle = BorderStyle.FixedSingle;
        BackColor = Theme.List;
        ForeColor = Theme.Text;
        Theme.DarkScroll(this);
    }

    protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
    {
        var r = e.Bounds;
        if (r.Right >= Columns.Cast<ColumnHeader>().Sum(c => c.Width)) r.Width = Math.Max(r.Width, Width - r.Left);
        using var b = new SolidBrush(Theme.Header);
        e.Graphics.FillRectangle(b, r);
        using var p = new Pen(Theme.Dark ? Color.FromArgb(0x80, 0x80, 0x80) : Color.FromArgb(0xD0, 0xD0, 0xD0));
        e.Graphics.DrawLine(p, e.Bounds.Right - 1, r.Top, e.Bounds.Right - 1, r.Bottom);
        e.Graphics.DrawLine(p, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
        var mark = SortMark is { } s && s.Column == e.ColumnIndex ? s.Descending ? " ▾" : " ▴" : "";
        TextRenderer.DrawText(e.Graphics, e.Header!.Text + mark, Font, Rectangle.Inflate(e.Bounds, -3, 0), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    protected override void OnDrawItem(DrawListViewItemEventArgs e) { } // cells paint everything

    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
    {
        var r = e.Bounds;
        if (e.ColumnIndex == 0) r.Width = Columns[0].Width;
        var selected = e.Item!.Selected;
        using (var b = new SolidBrush(selected ? Theme.Selected : Theme.List)) e.Graphics.FillRectangle(b, r);
        using (var p = new Pen(Theme.Grid))
        {
            e.Graphics.DrawLine(p, r.Right - 1, r.Top, r.Right - 1, r.Bottom);
            e.Graphics.DrawLine(p, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
        }
        var text = Rectangle.Inflate(r, -3, 0);
        if (e.ColumnIndex == 0 && RowImage?.Invoke(e.Item) is { } img)
        {
            var size = Math.Min(r.Height - 1, LogicalToDeviceUnits(16));
            e.Graphics.DrawImage(img, r.Left + 2, r.Top + (r.Height - size) / 2, size, size);
            text = new Rectangle(r.Left + size + 4, r.Top, Math.Max(0, r.Width - size - 6), r.Height);
        }
        TextRenderer.DrawText(e.Graphics, e.SubItem!.Text, Font, text, selected ? Theme.SelectedText : ForeColor,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    /// <summary>Continues the grid below the last row, like IDM.</summary>
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != WM_PAINT || Columns.Count == 0) return;
        int top, row;
        if (Items.Count > 0)
        {
            var last = Items[^1].Bounds;
            (top, row) = (last.Bottom, last.Height);
        }
        else (top, row) = (LogicalToDeviceUnits(24), LogicalToDeviceUnits(17));
        if (top >= ClientSize.Height || row <= 0) return;
        using var g = CreateGraphics();
        using var p = new Pen(Theme.Grid);
        for (var y = top + row - 1; y < ClientSize.Height; y += row) g.DrawLine(p, 0, y, ClientSize.Width, y);
        var x = -GetScrollPos(Handle, 0);
        foreach (var c in Columns.Cast<ColumnHeader>().OrderBy(c => c.DisplayIndex))
        {
            x += c.Width;
            g.DrawLine(p, x - 1, top, x - 1, ClientSize.Height);
        }
    }

    public static void SetText(ListViewItem item, int column, string text)
    {
        if (item.SubItems[column].Text != text) item.SubItems[column].Text = text;
    }
}
