using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace WhipCursor;

/// <summary>App/tray icon: a black flogger on a deep red disc, drawn at any size.</summary>
internal static class IconArt
{
    public static void Draw(Graphics g, int size)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float s = size;

        using (var bg = new LinearGradientBrush(new RectangleF(0, 0, s, s), Color.FromArgb(200, 46, 36), Color.FromArgb(74, 11, 9), 55f))
            g.FillEllipse(bg, s * 0.02f, s * 0.02f, s * 0.96f, s * 0.96f);

        var hub = new PointF(s * 0.47f, s * 0.47f);
        (float x, float y)[] ends = { (0.44f, 0.92f), (0.58f, 0.91f), (0.71f, 0.86f), (0.82f, 0.76f), (0.89f, 0.62f) };
        float rim = Math.Max(1.2f, s * 0.085f), core = Math.Max(0.8f, s * 0.05f);
        using var rimPen = new Pen(Color.FromArgb(235, 226, 196, 168), rim) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var corePen = new Pen(Color.FromArgb(255, 14, 12, 11), core) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        foreach (var (ex, ey) in ends)
        {
            var end = new PointF(s * ex, s * ey);
            var c1 = new PointF(hub.X + s * 0.10f, hub.Y + s * 0.10f);
            var c2 = new PointF(end.X - s * 0.06f, end.Y - s * 0.16f);
            g.DrawBezier(rimPen, hub, c1, c2, end);
        }
        foreach (var (ex, ey) in ends)
        {
            var end = new PointF(s * ex, s * ey);
            var c1 = new PointF(hub.X + s * 0.10f, hub.Y + s * 0.10f);
            var c2 = new PointF(end.X - s * 0.06f, end.Y - s * 0.16f);
            g.DrawBezier(corePen, hub, c1, c2, end);
        }

        var a = new PointF(s * 0.16f, s * 0.15f);
        using (var hr = new Pen(Color.FromArgb(240, 226, 196, 168), s * 0.17f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(hr, a, hub);
        using (var hc = new Pen(Color.FromArgb(255, 18, 16, 15), s * 0.11f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(hc, a, hub);
        if (size >= 24)
            using (var hl = new Pen(Color.FromArgb(110, 255, 240, 220), Math.Max(1f, s * 0.025f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(hl, a.X + s * 0.02f, a.Y - s * 0.01f, hub.X - s * 0.03f, hub.Y - s * 0.05f);
    }

    public static Bitmap Render(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        Draw(g, size);
        return bmp;
    }

    public static Icon CreateIcon(int size)
    {
        using var bmp = Render(size);
        return Icon.FromHandle(bmp.GetHicon());
    }

    /// <summary>Writes a multi-resolution .ico with PNG-compressed entries.</summary>
    public static void SaveIco(string path)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var pngs = sizes.Select(sz =>
        {
            using var bmp = Render(sz);
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }).ToArray();

        using var w = new BinaryWriter(File.Create(path));
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }
}
