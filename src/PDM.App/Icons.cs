using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace PDM.App;

internal enum Glyph { Add, AddMany, Resume, Stop, StopAll, Delete, DeleteDone, Options, QueueStart, QueueStop }

/// <summary>All toolbar and tree pictures are drawn here as outlines on a 32 x 32 grid, so they stay sharp at any DPI.</summary>
internal static class Icons
{
    public static readonly Icon App = new(typeof(Icons).Assembly.GetManifestResourceStream("app.ico")!);

    public static Bitmap Toolbar(Glyph glyph, int size, bool enabled)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(size / 32f, size / 32f);
        var (a, b) = !enabled ? (Theme.Dim, Theme.Dim)
            : Theme.Dark ? (Color.FromArgb(0x6F, 0xF0, 0xE0), Color.FromArgb(0xD7, 0xB4, 0xFF))
            : (Color.FromArgb(0x0E, 0x8F, 0xA8), Color.FromArgb(0x5B, 0x3F, 0xC4));
        if (enabled && glyph is Glyph.Delete or Glyph.DeleteDone or Glyph.Stop or Glyph.StopAll or Glyph.QueueStop && enabled)
            (a, b) = Theme.Dark ? (Color.FromArgb(0xFF, 0xB0, 0x8A), Color.FromArgb(0xE8, 0x8C, 0xFF)) : (Color.FromArgb(0xD8, 0x4A, 0x2B), Color.FromArgb(0x9B, 0x2F, 0xB5));
        using var brush = new LinearGradientBrush(new RectangleF(0, 0, 32, 32), a, b, 60f);
        using var p = new Pen(brush, 1.9f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        switch (glyph)
        {
            case Glyph.Add:
                g.DrawPolygon(p, [P(12.5, 3), P(19.5, 3), P(19.5, 12.5), P(29, 12.5), P(29, 19.5), P(19.5, 19.5), P(19.5, 29), P(12.5, 29), P(12.5, 19.5), P(3, 19.5), P(3, 12.5), P(12.5, 12.5)]);
                break;
            case Glyph.AddMany: // a list with a plus
                g.DrawLine(p, 3, 6, 25, 6);
                g.DrawLine(p, 3, 14, 25, 14);
                g.DrawLine(p, 3, 22, 14, 22);
                g.DrawLine(p, 23, 18.5f, 23, 29.5f);
                g.DrawLine(p, 17.5f, 24, 28.5f, 24);
                break;
            case Glyph.Resume:
                g.DrawEllipse(p, 3, 3, 26, 26);
                Arrow(g, p, 16, 9, 22.5f);
                break;
            case Glyph.Stop:
                g.DrawEllipse(p, 3, 3, 26, 26);
                Round(g, p, 11, 11, 10, 10, 2);
                break;
            case Glyph.StopAll:
                g.DrawPolygon(p, [P(10.5, 3), P(21.5, 3), P(29, 10.5), P(29, 21.5), P(21.5, 29), P(10.5, 29), P(3, 21.5), P(3, 10.5)]);
                g.DrawLine(p, 12.5f, 11, 12.5f, 21);
                g.DrawLine(p, 19.5f, 11, 19.5f, 21);
                break;
            case Glyph.Delete:
                Bin(g, p);
                g.DrawLine(p, 13, 14, 13, 23);
                g.DrawLine(p, 19, 14, 19, 23);
                break;
            case Glyph.DeleteDone:
                Bin(g, p);
                g.DrawLines(p, [P(11.5, 18.5), P(15, 22), P(21, 14.5)]);
                break;
            case Glyph.Options:
                var teeth = new PointF[48];
                for (var i = 0; i < 48; i++)
                {
                    var r = i % 6 < 3 ? 13.2 : 10.2;
                    var t = (i - 1) * Math.PI / 24;
                    teeth[i] = P(16 + r * Math.Cos(t), 16 + r * Math.Sin(t));
                }
                g.DrawPolygon(p, teeth);
                g.DrawEllipse(p, 11.5f, 11.5f, 9, 9);
                break;
            case Glyph.QueueStart or Glyph.QueueStop:
                g.DrawLines(p, [P(6, 23), P(4, 23), P(4, 4), P(23, 4), P(23, 6)]);
                Round(g, p, 9, 9, 20, 20, 2.5f);
                if (glyph == Glyph.QueueStart) Arrow(g, p, 19, 13.5f, 24.5f);
                else Round(g, p, 15, 15, 8, 8, 1.5f);
                break;
        }
        return bmp;
    }

    private static PointF P(double x, double y) => new((float)x, (float)y);

    private static void Arrow(Graphics g, Pen p, float x, float top, float bottom)
    {
        g.DrawLine(p, x, top, x, bottom);
        g.DrawLines(p, [P(x - 4.5, bottom - 4.5), P(x, bottom), P(x + 4.5, bottom - 4.5)]);
    }

    private static void Bin(Graphics g, Pen p)
    {
        g.DrawLine(p, 4, 8, 28, 8);
        g.DrawLines(p, [P(12, 8), P(12, 4), P(20, 4), P(20, 8)]);
        g.DrawLines(p, [P(6.5, 8), P(7.5, 28.5), P(24.5, 28.5), P(25.5, 8)]);
    }

    private static void Round(Graphics g, Pen p, float x, float y, float w, float h, float r)
    {
        using var path = new GraphicsPath();
        path.AddArc(x, y, r * 2, r * 2, 180, 90);
        path.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
        path.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
        path.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
        path.CloseFigure();
        g.DrawPath(p, path);
    }

    /// <summary>Small tree picture: a folder with an optional coloured badge.</summary>
    public static Bitmap Folder(int size, Color? badge)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(size / 16f, size / 16f);
        using var back = new SolidBrush(Color.FromArgb(0xE5, 0xB5, 0x3A));
        using var front = new SolidBrush(Color.FromArgb(0xFF, 0xDD, 0x75));
        g.FillPolygon(back, [P(1, 3), P(6, 3), P(7.5, 4.5), P(15, 4.5), P(15, 13), P(1, 13)]);
        g.FillRectangle(front, 1, 6, 14, 7.5f);
        if (badge is { } c)
        {
            using var b = new SolidBrush(c);
            g.FillEllipse(Brushes.White, 7.5f, 7.5f, 8.5f, 8.5f);
            g.FillEllipse(b, 8.5f, 8.5f, 6.5f, 6.5f);
        }
        return bmp;
    }

    // ---------------------------------------------------------------- shell file icons

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public nint hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, int size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint h);

    private static readonly Dictionary<(string, bool), Image> Cache = [];

    /// <summary>The icon Windows shows for this file type.</summary>
    public static Image ForFile(string fileName, bool large = false)
    {
        var key = (Path.GetExtension(fileName).ToLowerInvariant(), large);
        if (Cache.TryGetValue(key, out var cached)) return cached;
        var info = new SHFILEINFO();
        const uint USEFILEATTRIBUTES = 0x10, ICON = 0x100, SMALL = 1;
        SHGetFileInfo("x" + key.Item1, 0x80, ref info, Marshal.SizeOf<SHFILEINFO>(), USEFILEATTRIBUTES | ICON | (large ? 0 : SMALL));
        Image image;
        if (info.hIcon == 0) image = SystemIcons.Application.ToBitmap();
        else
        {
            using (var icon = Icon.FromHandle(info.hIcon)) image = icon.ToBitmap();
            DestroyIcon(info.hIcon);
        }
        return Cache[key] = image;
    }
}
