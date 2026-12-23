using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Couch.Core.Design;
using L = Couch.Core.Design.LoadingLook;

namespace Couch.Agent.Curtain;

/// <summary>
/// Draws the loading screen with GDI+, from the design system's loading-screen values
/// (Couch.Core.Design.LoadingLook): the same picture the shell's
/// LoadingScreen draws, from the same layout (LoadingLook.Layout). The game's art is the file the
/// shell's BlurCache made (the same frosted pipeline as the top shelf), handed over in
/// splash.art. What does not move (ground, art, its dim, the wordmark, the logo) is drawn once
/// into one bitmap; each frame copies it and draws the spinner and the wording. Only the look
/// lives here; when and where the curtain shows is CouchCurtain's (and CurtainDirector's)
/// business. Every pixel is fully opaque. With the reduced-motion setting the
/// spinner turns slowly and the wording fades in without rising (AccessibilityLook).
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class CurtainPainter(DesignTokens.ThemePalette? theme = null, bool reduceMotion = false) : IDisposable
{
    /// <summary>What to draw at one moment.</summary>
    /// <param name="Time">Seconds on the curtain's clock.</param>
    /// <param name="ShownAt">When the screen came to the front (the spinner fades in from here).</param>
    /// <param name="TextAt">When the wording last changed (it rises in from here).</param>
    /// <param name="Detail">A quiet line under the wording ("" for none).</param>
    /// <param name="ArtVisible">False while waiting behind a game: the ground only.</param>
    public readonly record struct Frame(double Time, double ShownAt, double TextAt, string Text, bool ArtVisible, bool Settled = false, string Detail = "");

    private readonly DesignTokens.ThemePalette _theme = theme ?? DesignTokens.Themes.Dark;
    private Bitmap? _still;
    private string _stillKey = "";
    private Color _edge = ToColor(L.Ground);
    private Font? _font;
    private float _fontPx;
    private Font? _detailFont;
    private float _detailPx;
    private Font? _mark, _hangul;
    private float _markPx;
    private string? _artFile, _logoFile;
    private Bitmap? _art, _logo;

    /// <summary>Where the wording's typeface came from, for curtain.log.</summary>
    public string FontSource => CurtainFont.TextSource;

    /// <summary>The game's art is showing (for curtain.log).</summary>
    public bool HasArt => _art is not null;

    public static Color ToColor(DesignColor c, int? alpha = null) => Color.FromArgb(alpha ?? c.A, c.R, c.G, c.B);

    private static int A(double alpha, double fade) => Math.Clamp((int)Math.Round(alpha * fade), 0, 255);

    /// <summary>
    /// The game this screen is for: its frosted art (a PNG from the shell's BlurCache) and logo,
    /// either null. Each file is read once; one that cannot be read is left out, and the
    /// problem returned for the log.
    /// </summary>
    public string? SetGame(string? artFile, string? logoFile)
    {
        string? problem = null;
        if (artFile != _artFile)
        {
            _artFile = artFile;
            _art?.Dispose();
            _art = Load(artFile, ref problem);
        }
        if (logoFile != _logoFile)
        {
            _logoFile = logoFile;
            _logo?.Dispose();
            _logo = Load(logoFile, ref problem);
        }
        return problem;
    }

    private static Bitmap? Load(string? file, ref string? problem)
    {
        if (string.IsNullOrEmpty(file)) return null;
        try
        {
            // Read into memory: GDI+ would otherwise keep the shell's cache file locked.
            using var ms = new MemoryStream(File.ReadAllBytes(file));
            using var img = Image.FromStream(ms);
            var copy = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(copy)) g.DrawImage(img, 0, 0, img.Width, img.Height);
            return copy;
        }
        catch (Exception ex)
        {
            problem = "could not read " + file + ": " + ex.Message;
            return null;
        }
    }

    /// <summary>
    /// Paints a whole frame. (ox, oy) is where the main display's top-left corner is in the
    /// drawing; pw x ph is the main display's size. Anything outside it gets the ground's
    /// average colour so no black edge can show mid-switch.
    /// </summary>
    public void Paint(Graphics g, int ox, int oy, int pw, int ph, Frame f)
    {
        if (pw <= 0 || ph <= 0) { g.Clear(ToColor(L.GroundFor(_theme))); return; }
        try { EnsureStill(pw, ph, f.ArtVisible); } catch { }
        g.Clear(_edge);
        try
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            if (_still != null) g.DrawImage(_still, new Rectangle(ox, oy, pw, ph), 0, 0, pw, ph, GraphicsUnit.Pixel);
        }
        catch { }
        g.CompositingMode = CompositingMode.SourceOver;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        if (!f.ArtVisible) return;

        double t = f.Time;
        double fade = f.Settled ? 1 : L.ContentFade(t - f.ShownAt);
        var lay = L.Layout(pw, ph, _logo?.Width ?? 0, _logo?.Height ?? 0);
        float cx = ox + (float)lay.CenterX, cy = oy + (float)lay.SpinnerCenterY, r = (float)lay.SpinnerRadius, stroke = (float)lay.SpinnerStroke;

        // The design system's spinner: a quiet track and the accent's arc going round.
        var arcColor = L.SpinnerArcFor(_theme);
        using (var track = new Pen(ToColor(L.SpinnerTrack, A(L.SpinnerTrack.A, fade)), stroke))
            g.DrawEllipse(track, cx - r, cy - r, r * 2f, r * 2f);
        using (var arc = new Pen(ToColor(arcColor, A(arcColor.A, fade)), stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(arc, cx - r, cy - r, r * 2f, r * 2f, (float)(L.SpinnerAngle(t, reduceMotion) - 90), (float)L.SpinnerArcDegrees);

        // The wording, rising slightly into place, on one line inside the safe area.
        double textFade = f.Settled ? 1 : L.TextFade(t, f.ShownAt, f.TextAt);
        string words = L.Wording(f.Text);
        if (words.Length == 0 || textFade <= 0) return;
        float px = (float)lay.TextSize;
        if (_font == null || Math.Abs(_fontPx - px) > 0.01f)
        {
            _font?.Dispose();
            _font = new Font(CurtainFont.TextFamily, px, FontStyle.Regular, GraphicsUnit.Pixel);
            _fontPx = px;
        }
        float inset = (float)(DesignTokens.SafeArea.Horizontal * lay.Scale);
        // With reduced motion the wording only fades (LoadingLook.TextRiseFor).
        float top = oy + (float)(lay.TextTop + (1 - textFade) * lay.TextRise * L.TextRiseFor(reduceMotion) / L.TextRise);
        using var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces,
        };
        using var brush = new SolidBrush(ToColor(L.TextColor, A(L.TextColor.A, textFade)));
        g.DrawString(words, _font, brush, new RectangleF(ox + inset, top, pw - 2 * inset, px * 2f), sf);

        if (f.Detail.Length == 0) return;
        float small = (float)(L.DetailStep.Size * lay.Scale);
        if (_detailFont == null || Math.Abs(_detailPx - small) > 0.01f)
        {
            _detailFont?.Dispose();
            _detailFont = new Font(CurtainFont.TextFamily, small, FontStyle.Regular, GraphicsUnit.Pixel);
            _detailPx = small;
        }
        using var quiet = new SolidBrush(ToColor(L.DetailColor, A(L.DetailColor.A, textFade)));
        g.DrawString(f.Detail, _detailFont, quiet, new RectangleF(ox + inset, oy + (float)L.DetailTop(lay), pw - 2 * inset, small * 2f), sf);
    }

    /// <summary>The part that changes between frames (the spinner and the wording), for a partial repaint.</summary>
    public static Rectangle AnimatedArea(int ox, int oy, int pw, int ph)
    {
        var lay = L.Layout(pw, ph);
        int top = (int)(lay.SpinnerCenterY - lay.SpinnerRadius - lay.SpinnerStroke * 2);
        int bottom = (int)Math.Max(lay.TextTop + lay.TextRise + lay.TextSize * 2, L.DetailTop(lay) + L.DetailStep.Size * lay.Scale * 2);
        return new Rectangle(ox, oy + top, pw, bottom - top);
    }

    // What does not move, drawn once: the dithered ground (byte for byte LoadingLook.RenderBackdrop,
    // tested opaque), the game's frosted art under the shelf's ambient dim, the wordmark and the logo.
    private void EnsureStill(int w, int h, bool withArt)
    {
        string key = w + "x" + h + "|" + withArt + "|" + _artFile + "|" + _logoFile;
        if (_still != null && key == _stillKey) return;
        _still?.Dispose();
        _still = null;
        var px = L.RenderBackdrop(w, h, _theme);
        _edge = ToColor(L.AverageColor(px));
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            if (data.Stride == w * 4) Marshal.Copy(px, 0, data.Scan0, px.Length);
            else for (int y = 0; y < h; y++) Marshal.Copy(px, y * w * 4, data.Scan0 + y * data.Stride, w * 4);
        }
        finally { bmp.UnlockBits(data); }
        if (withArt)
        {
            using var g = Graphics.FromImage(bmp);
            g.CompositingMode = CompositingMode.SourceOver;
            if (_art != null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                using var attrs = new ImageAttributes();
                attrs.SetWrapMode(WrapMode.TileFlipXY); // no dark seam at the edges when scaling up
                g.DrawImage(_art, new Rectangle(0, 0, w, h), 0, 0, _art.Width, _art.Height, GraphicsUnit.Pixel, attrs);
                using var dim = new SolidBrush(ToColor(L.ArtScrimFor(_theme)));
                g.FillRectangle(dim, 0, 0, w, h);
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            // Maru's wordmark low on the screen, as the shell's loading screen draws it.
            Wordmark(g, w / 2f, 0, h);
            if (_logo != null)
            {
                var lay = L.Layout(w, h, _logo.Width, _logo.Height);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(_logo, new RectangleF((float)lay.Logo.X, (float)lay.Logo.Y, (float)lay.Logo.Width, (float)lay.Logo.Height));
            }
        }
        _still = bmp;
        _stillKey = key;
    }

    /// <summary>"Maru" in Inter SemiBold with 마루 beside it in Malgun Gothic, centred low on the floor (MaruLook).</summary>
    private void Wordmark(Graphics g, float cx, int oy, int ph)
    {
        float size = ph * (float)MaruLook.LoadingWordmarkOfHeight;
        float baseline = oy + ph * (float)MaruLook.LoadingWordmarkY;
        if (_mark == null || Math.Abs(_markPx - size) > 0.01f)
        {
            _mark?.Dispose(); _hangul?.Dispose();
            _mark = new Font(CurtainFont.WordmarkFamily, size, FontStyle.Regular, GraphicsUnit.Pixel);
            _hangul = CurtainFont.HangulFamily is { } hf ? new Font(hf, size * (float)MaruLook.HangulShare, FontStyle.Regular, GraphicsUnit.Pixel) : null;
            _markPx = size;
        }
        using var sf = new StringFormat(StringFormat.GenericTypographic);
        sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        string word = MaruLook.Wordmark;
        float track = size * (float)MaruLook.WordmarkTrackingEm;
        var widths = word.Select(c => g.MeasureString(c.ToString(), _mark, 10000, sf).Width).ToArray();
        float wordWidth = widths.Sum() + track * (word.Length - 1);
        float gap = size * (float)MaruLook.HangulGapShare;
        float hangulWidth = _hangul is null ? 0 : g.MeasureString(Couch.Core.Brand.AppNameHangul, _hangul, 10000, sf).Width;
        float x = cx - (wordWidth + (_hangul is null ? 0 : gap + hangulWidth)) / 2f;

        static float Ascent(Font f) => f.Size * f.FontFamily.GetCellAscent(f.Style) / f.FontFamily.GetEmHeight(f.Style);
        using (var brush = new SolidBrush(ToColor(DesignTokens.Colors.TextPrimary, MaruLook.LoadingWordmarkAlpha)))
            for (int i = 0; i < word.Length; i++)
            {
                g.DrawString(word[i].ToString(), _mark, brush, x, baseline - Ascent(_mark), sf);
                x += widths[i] + track;
            }
        if (_hangul is null) return;
        x += gap - track;
        using var soft = new SolidBrush(ToColor(DesignTokens.Colors.TextPrimary, (int)(MaruLook.LoadingWordmarkAlpha * DesignTokens.Colors.TextSecondary.A / 255.0)));
        g.DrawString(Couch.Core.Brand.AppNameHangul, _hangul, soft, x, baseline - Ascent(_hangul), sf);
    }

    public void Dispose()
    {
        _still?.Dispose();
        _art?.Dispose();
        _logo?.Dispose();
        _font?.Dispose();
        _detailFont?.Dispose();
        _mark?.Dispose();
        _hangul?.Dispose();
    }
}

/// <summary>
/// The wording's typeface: Inter Light (the design system's one typeface, SIL Open Font
/// License), taken from the copy the shell already ships inside Avalonia.Fonts.Inter.dll, so
/// nothing new is bundled or downloaded. If that file cannot be found (the agent run on its
/// own), Segoe UI Light, the prototype's face, is used; DESIGN-SYSTEM.md allows that fallback.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
internal static class CurtainFont
{
    private const string Resource = "/Assets/Inter-Light.ttf";
    private const string Fallback = "Segoe UI Light";
    private static readonly PrivateFontCollection Fonts = new();
    // Its own collection: GDI+ groups faces by family, and the wordmark needs SemiBold, not Light.
    private static readonly PrivateFontCollection MarkFonts = new();
    private static FontFamily? _family, _wordmark;
    private static bool _hangulTried;
    private static FontFamily? _hangul;

    public static string Source { get; private set; } = "";

    /// <summary>The wording's face: Inter SemiBold, the Subtitle step's weight (LoadingLook.TextStep), the wordmark's face too.</summary>
    public static FontFamily TextFamily => WordmarkFamily;

    /// <summary>Where the wording's face came from, for curtain.log (loads it).</summary>
    public static string TextSource
    {
        get
        {
            var f = TextFamily;
            return _wordmarkFromInter ? "Inter SemiBold" : f.Name + " (Inter not found next to the agent or the shell)";
        }
    }

    private static bool _wordmarkFromInter;

    public static FontFamily Family => _family ??= Load();

    /// <summary>Inter SemiBold for the wordmark (MaruLook.WordmarkWeight), from the same place; Segoe UI Semibold without it.</summary>
    public static FontFamily WordmarkFamily => _wordmark ??= LoadWordmark();

    private static FontFamily LoadWordmark()
    {
        var inter = LoadFace("/Assets/Inter-SemiBold.ttf", MarkFonts);
        _wordmarkFromInter = inter is not null;
        return inter ?? new FontFamily("Segoe UI Semibold");
    }

    /// <summary>The Hangul's face (MaruLook.HangulFontFamily, a Windows system font, never bundled), or null when this PC lacks it.</summary>
    public static FontFamily? HangulFamily
    {
        get
        {
            if (_hangulTried) return _hangul;
            _hangulTried = true;
            try
            {
                var f = new FontFamily(MaruLook.HangulFontFamily);
                _hangul = string.Equals(f.Name, MaruLook.HangulFontFamily, StringComparison.OrdinalIgnoreCase) ? f : null;
            }
            catch { _hangul = null; }
            return _hangul;
        }
    }

    private static FontFamily? LoadFace(string resource, PrivateFontCollection into)
    {
        foreach (var dll in Candidates())
        {
            try
            {
                if (!File.Exists(dll)) continue;
                byte[]? ttf = ReadAvaloniaResource(dll, resource);
                if (ttf is null) continue;
                var handle = GCHandle.Alloc(ttf, GCHandleType.Pinned);
                into.AddMemoryFont(handle.AddrOfPinnedObject(), ttf.Length);
                if (into.Families.Length > 0) return into.Families[0];
            }
            catch { }
        }
        return null;
    }

    private static FontFamily Load()
    {
        foreach (var dll in Candidates())
        {
            try
            {
                if (!File.Exists(dll)) continue;
                byte[]? ttf = ReadAvaloniaResource(dll, Resource);
                if (ttf is null) continue;
                // GDI+ keeps reading the memory: keep it pinned for the life of the process.
                var handle = GCHandle.Alloc(ttf, GCHandleType.Pinned);
                Fonts.AddMemoryFont(handle.AddrOfPinnedObject(), ttf.Length);
                if (Fonts.Families.Length > 0)
                {
                    Source = "Inter Light from " + dll;
                    return Fonts.Families[0];
                }
            }
            catch { }
        }
        Source = Fallback + " (Inter not found next to the agent or the shell)";
        return new FontFamily(Fallback);
    }

    private static IEnumerable<string> Candidates()
    {
        const string name = "Avalonia.Fonts.Inter.dll";
        yield return Path.Combine(AppContext.BaseDirectory, name);
        string? shell = null;
        try { shell = Couch.Platform.Windows.Frontend.WindowsFrontend.FindShellExe(""); } catch { }
        if (shell is not null) yield return Path.Combine(Path.GetDirectoryName(shell)!, name);
    }

    /// <summary>
    /// Reads one file out of an Avalonia assembly's "!AvaloniaResources" blob: an int32 index
    /// length, then the index (int32 version, int32 count, then per entry: path, offset, size),
    /// then the files. The assembly is only read, never loaded.
    /// </summary>
    internal static byte[]? ReadAvaloniaResource(string assemblyPath, string resourcePath)
    {
        using var file = File.OpenRead(assemblyPath);
        using var pe = new System.Reflection.PortableExecutable.PEReader(file);
        var md = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
        foreach (var h in md.ManifestResources)
        {
            var res = md.GetManifestResource(h);
            if (md.GetString(res.Name) != "!AvaloniaResources" || !res.Implementation.IsNil) continue;
            var dir = pe.PEHeaders.CorHeader!.ResourcesDirectory;
            var block = pe.GetSectionData(dir.RelativeVirtualAddress);
            var all = block.GetContent().ToArray();
            int at = (int)res.Offset;
            int length = BitConverter.ToInt32(all, at);
            using var blob = new MemoryStream(all, at + 4, length);
            using var r = new BinaryReader(blob);
            int indexLength = r.ReadInt32();
            long dataStart = 4 + indexLength;
            r.ReadInt32(); // version
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                string path = r.ReadString();
                int offset = r.ReadInt32();
                int size = r.ReadInt32();
                if (path != resourcePath) continue;
                blob.Position = dataStart + offset;
                return r.ReadBytes(size);
            }
        }
        return null;
    }
}
