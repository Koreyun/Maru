using System.Globalization;

namespace Couch.Core.Video;

/// <summary>The graphics card, read from DXGI's adapter description (read only).</summary>
public sealed record GpuInfo(string Name, uint VendorId)
{
    public const uint NvidiaVendor = 0x10DE;

    /// <summary>
    /// An NVIDIA RTX card: RTX Video Super Resolution and RTX Video HDR run on RTX 20 series and
    /// later (NVIDIA's RTX Video SDK). Told by the vendor ID and "RTX" in its name.
    /// </summary>
    public bool IsNvidiaRtx => VendorId == NvidiaVendor && Name.Contains("RTX", StringComparison.OrdinalIgnoreCase);

    public override string ToString() => $"{Name} (vendor 0x{VendorId.ToString("X4", CultureInfo.InvariantCulture)})";
}

/// <summary>What the RTX decision needs: the two settings, the card, the film and the screen.</summary>
public sealed record RtxVideoInput(
    bool SharpenSetting,
    bool HdrSetting,
    GpuInfo? Gpu,
    int SourceWidth,
    int SourceHeight,
    int OutputWidth,
    int OutputHeight,
    bool SourceIsHdr,
    bool DisplayInHdr);

/// <summary>
/// What mpv's d3d11vpp filter gets for one film, and why (for the log). Sharpen: RTX Video
/// Super Resolution (scaling-mode=nvidia, scale = output over source); Hdr: RTX Video HDR
/// (nvidia-true-hdr). Names from mpv 0.42's vf_d3d11vpp.c option table and DOCS/man/vf.rst.
/// </summary>
public sealed record RtxVideoPlan(bool Sharpen, double Scale, bool Hdr, string Why)
{
    /// <summary>mpv's filter label, so the player can take this filter out again ("vf remove @maru-rtx").</summary>
    public const string Label = "@maru-rtx";

    public bool Any => Sharpen || Hdr;

    /// <summary>
    /// The vf entry, or null: "@maru-rtx:d3d11vpp=scaling-mode=nvidia:scale=2:nvidia-true-hdr=yes".
    /// d3d11vpp works on D3D11 frames (hwdec d3d11va, which auto-safe picks with gpu-api d3d11).
    /// </summary>
    public string? Filter
    {
        get
        {
            if (!Any) return null;
            var parts = new List<string>();
            if (Sharpen)
            {
                parts.Add("scaling-mode=nvidia");
                parts.Add("scale=" + Scale.ToString("0.###", CultureInfo.InvariantCulture));
            }
            if (Hdr) parts.Add("nvidia-true-hdr=yes");
            return Label + ":d3d11vpp=" + string.Join(':', parts);
        }
    }

    public static RtxVideoPlan None(string why) => new(false, 1, false, why);
}

/// <summary>
/// When RTX Video is used. Both settings start off. Only on
/// an NVIDIA RTX card; Super Resolution only when the film is smaller than the screen (it
/// sharpens while scaling up, so a 4K film on a 4K screen gains nothing); RTX HDR only for an
/// SDR film while the screen is in HDR (mpv ignores it for HDR sources, and on an SDR screen the
/// HDR picture would be tone-mapped straight back).
/// </summary>
public static class RtxVideo
{
    /// <summary>The most Super Resolution is asked to scale by (480p to 4K is 4.5; NVIDIA's own limit is 4).</summary>
    public const double MaxScale = 4;

    public static RtxVideoPlan Decide(RtxVideoInput i)
    {
        if (!i.SharpenSetting && !i.HdrSetting) return RtxVideoPlan.None("rtx video: both settings are off");
        if (i.Gpu is not { } gpu) return RtxVideoPlan.None("rtx video: the graphics card is not known; not used");
        if (!gpu.IsNvidiaRtx) return RtxVideoPlan.None($"rtx video: {gpu} is not an NVIDIA RTX card; not used");

        var why = new List<string>();
        bool sharpen = false;
        double scale = 1;
        if (i.SharpenSetting)
        {
            if (i.SourceWidth <= 0 || i.SourceHeight <= 0 || i.OutputWidth <= 0 || i.OutputHeight <= 0)
                why.Add("sharpen: the film's or the screen's size is not known");
            else
            {
                scale = Math.Min((double)i.OutputWidth / i.SourceWidth, (double)i.OutputHeight / i.SourceHeight);
                if (scale <= 1.0001)
                {
                    why.Add($"sharpen: the film ({i.SourceWidth} x {i.SourceHeight}) is not smaller than the screen ({i.OutputWidth} x {i.OutputHeight})");
                    scale = 1;
                }
                else
                {
                    scale = Math.Round(Math.Min(scale, MaxScale), 3);
                    sharpen = true;
                    why.Add($"sharpen: {i.SourceWidth} x {i.SourceHeight} to {i.OutputWidth} x {i.OutputHeight}, scale {scale.ToString("0.###", CultureInfo.InvariantCulture)}");
                }
            }
        }
        bool hdr = false;
        if (i.HdrSetting)
        {
            if (i.SourceIsHdr) why.Add("hdr: the film is already HDR");
            else if (!i.DisplayInHdr) why.Add("hdr: the screen is not in HDR");
            else { hdr = true; why.Add("hdr: SDR film on a screen in HDR"); }
        }
        return new(sharpen, scale, hdr, $"rtx video on {gpu.Name}: " + string.Join("; ", why));
    }

    /// <summary>
    /// Whether the picture goes to a screen in HDR: every screen in use has Windows HDR on (in
    /// couch mode the TV is normally the only one). A desk with one SDR screen counts as not in
    /// HDR, so RTX HDR is never put on a picture that might land on an SDR screen.
    /// </summary>
    public static bool ScreensInHdr(IReadOnlyList<Couch.Core.Session.HdrScreen> screens) =>
        screens.Count > 0 && screens.All(s => s.Enabled);

    /// <summary>mpv's video-params/gamma for HDR transfer: PQ (HDR10, Dolby Vision's base) and HLG.</summary>
    public static bool IsHdrGamma(string? gamma) => gamma is "pq" or "hlg";
}
