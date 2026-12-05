using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MeshPilot;

public enum IconState { Disconnected, Pinned, Other, Busy }

/// <summary>
/// Draws the "network node" glyph (one node branching to two) at runtime.
/// Colour = state, number of filled nodes = signal strength.
/// </summary>
public static class TrayIcons
{
    static readonly Dictionary<(IconState, int), Icon> Cache = new();

    public static Color ColorOf(IconState s) => s switch
    {
        IconState.Pinned => Color.FromArgb(34, 197, 94),    // green: on the pinned node
        IconState.Other => Color.FromArgb(245, 158, 11),    // amber: on another node
        IconState.Busy => Color.FromArgb(59, 130, 246),     // blue: testing / switching
        _ => Color.FromArgb(148, 163, 184),                 // slate: not connected
    };

    public static int Level(int quality) => quality >= 75 ? 3 : quality >= 50 ? 2 : quality > 0 ? 1 : 0;

    public static Icon Get(IconState state, int quality)
    {
        var key = (state, Level(quality));
        if (Cache.TryGetValue(key, out var ic)) return ic;
        int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) DrawGlyph(g, new RectangleF(0, 0, size, size), ColorOf(state), key.Item2, size <= 20 ? 2.6f : 2.2f);
        ic = ToIcon(bmp);
        Cache[key] = ic;
        return ic;
    }

    /// <summary>Draws the glyph in a 24-unit design grid scaled into <paramref name="r"/>.</summary>
    public static void DrawGlyph(Graphics g, RectangleF r, Color c, int filled, float strokeUnits = 2.2f)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float u = Math.Min(r.Width, r.Height) / 24f;
        PointF P(float x, float y) => new(r.X + x * u, r.Y + y * u);
        float nr = 3.6f;                                     // node radius (grid units)
        var top = (x: 12f, y: 5.2f); var left = (x: 5.2f, y: 18.8f); var right = (x: 18.8f, y: 18.8f);
        var hub = (x: 12f, y: 12.6f);

        using var pen = new Pen(c, strokeUnits * u) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        // stem: top node -> hub, then hub -> each bottom node (lines stop at node edges)
        g.DrawLine(pen, P(top.x, top.y + nr), P(hub.x, hub.y));
        foreach (var n in new[] { left, right })
        {
            float dx = n.x - hub.x, dy = n.y - hub.y, len = MathF.Sqrt(dx * dx + dy * dy);
            g.DrawLine(pen, P(hub.x, hub.y), P(n.x - dx / len * nr, n.y - dy / len * nr));
        }
        // nodes: bottom-left, bottom-right, top fill in that order as signal rises
        var order = new[] { left, right, top };
        using var fill = new SolidBrush(c);
        for (int i = 0; i < 3; i++)
        {
            var n = order[i];
            float rad = nr - strokeUnits / 2;
            var rect = new RectangleF(P(n.x - rad, n.y - rad), new SizeF(rad * 2 * u, rad * 2 * u));
            if (i < filled) g.FillEllipse(fill, RectangleF.Inflate(rect, strokeUnits / 2 * u, strokeUnits / 2 * u));
            else g.DrawEllipse(pen, rect);
        }
    }

    /// <summary>App icon artwork: rounded tile with the glyph in white, all nodes filled.</summary>
    public static Bitmap AppArt(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rc = new RectangleF(size * 0.03f, size * 0.03f, size * 0.94f, size * 0.94f);
        using (var path = RoundRect(rc, size * 0.22f))
        using (var br = new LinearGradientBrush(rc, Color.FromArgb(16, 185, 129), Color.FromArgb(37, 99, 235), 45f))
            g.FillPath(br, path);
        float pad = size * 0.2f;
        DrawGlyph(g, new RectangleF(pad, pad, size - 2 * pad, size - 2 * pad), Color.White, 3, size <= 24 ? 2.8f : 2.2f);
        return bmp;
    }

    /// <summary>Writes a multi-resolution .ico (PNG-compressed entries).</summary>
    public static void WriteIco(string path, params int[] sizes)
    {
        var pngs = sizes.Select(s => { using var b = AppArt(s); using var ms = new MemoryStream(); b.Save(ms, ImageFormat.Png); return ms.ToArray(); }).ToList();
        using var w = new BinaryWriter(File.Create(path));
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset); offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }

    public static GraphicsPath RoundRect(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static Icon ToIcon(Bitmap bmp)
    {
        var h = bmp.GetHicon();
        var ic = (Icon)Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        return ic;
    }

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
}
