using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.Versioning;
using Couch.Core.Design;

namespace Couch.Agent;

/// <summary>
/// Draws Maru's mark (Couch.Core.Design.AppGlyph) for the tray and writes it as an .ico.
/// maru.ico next to this file, the program's own icon (and so the Start menu shortcut's, the
/// installer's and the shell window's), is made with `maru-agent icon-capture src\Couch.Agent\maru.ico`
/// whenever AppGlyph changes.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public static class MaruIcon
{
    /// <summary>The sizes an .ico carries: Windows picks the closest for the tray, Explorer and Start.</summary>
    public static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 256];

    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        using (var tile = RoundedSquare(0, 0, size, size * AppGlyph.TileCornerShare))
        using (var fill = new SolidBrush(ToColor(AppGlyph.Tile)))
            g.FillPath(fill, tile);

        float scale = size * AppGlyph.MarkShare / 32f;
        float offset = (size - 32f * scale) / 2f;
        using var mark = new SolidBrush(ToColor(AppGlyph.Mark));
        foreach (var shape in AppGlyph.Shapes)
            g.FillPolygon(mark, shape.Select(p => new PointF(offset + p.X * scale, offset + p.Y * scale)).ToArray());
        return bmp;
    }

    /// <summary>An .ico with one PNG image per size (the format Windows Vista and later read).</summary>
    public static byte[] IcoBytes(IEnumerable<int>? sizes = null)
    {
        var images = (sizes ?? Sizes).Select(s =>
        {
            using var bmp = Draw(s);
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return (Size: s, Png: ms.ToArray());
        }).ToArray();

        using var output = new MemoryStream();
        using var w = new BinaryWriter(output);
        w.Write((short)0);            // reserved
        w.Write((short)1);            // 1 = icon
        w.Write((short)images.Length);
        int offset = 6 + 16 * images.Length;
        foreach (var (s, png) in images)
        {
            w.Write((byte)(s >= 256 ? 0 : s)); // 0 means 256
            w.Write((byte)(s >= 256 ? 0 : s));
            w.Write((byte)0);         // no palette
            w.Write((byte)0);
            w.Write((short)1);        // planes
            w.Write((short)32);       // bits per pixel
            w.Write(png.Length);
            w.Write(offset);
            offset += png.Length;
        }
        foreach (var (_, png) in images) w.Write(png);
        w.Flush();
        return output.ToArray();
    }

    /// <summary>
    /// A review sheet at 3840 x 2160 (`maru-agent icon-sheet file.png`): every size of the .ico at
    /// its real pixels along the top, on the dark page and on a light taskbar, and below them the
    /// same images enlarged without smoothing, so each pixel of the 16 px tray icon can be seen.
    /// </summary>
    public static Bitmap Sheet()
    {
        var bmp = new Bitmap(3840, 2160, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(ToColor(DesignTokens.Colors.BgBase));
        using (var light = new SolidBrush(Color.FromArgb(243, 243, 243)))
            g.FillRectangle(light, 0, 1080, 3840, 1080);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        foreach (var (top, bigTop) in new[] { (160, 520), (1240, 1600) })
        {
            int x = 192;
            foreach (int s in Sizes)
            {
                using var icon = Draw(s);
                g.DrawImageUnscaled(icon, x, top + (256 - s) / 2);
                int zoom = s <= 64 ? Math.Max(2, 256 / s) : 1;
                if (s < 256) g.DrawImage(icon, new Rectangle(x, bigTop, s * zoom, s * zoom));
                x += Math.Max(s, s < 256 ? s * zoom : s) + 96;
            }
        }
        return bmp;
    }

    /// <summary>The tray's icon at the size Windows asks for.</summary>
    public static Icon ForTray()
    {
        using var ms = new MemoryStream(IcoBytes());
        return new Icon(ms, SystemInformation.SmallIconSize);
    }

    private static GraphicsPath RoundedSquare(float x, float y, float side, float radius)
    {
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + side - d, y, d, d, 270, 90);
        p.AddArc(x + side - d, y + side - d, d, d, 0, 90);
        p.AddArc(x, y + side - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static Color ToColor(DesignColor c) => Color.FromArgb(c.A, c.R, c.G, c.B);
}
