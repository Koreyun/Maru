namespace Couch.Core.Audio.Surround;

/// <summary>
/// The six places a 5.1 source can put sound, as the router thinks of them. A source's own
/// channels (whatever its WAVEFORMATEXTENSIBLE mask says) are folded onto these first, so the
/// rest of the router never cares whether a game wrote "side" or "back" surrounds.
/// </summary>
public enum SurroundBus { FrontLeft = 0, FrontRight = 1, Centre = 2, Lfe = 3, SurroundLeft = 4, SurroundRight = 5 }

/// <summary>
/// Reads a source's channel order from its WAVEFORMATEXTENSIBLE channel mask (the order of the
/// interleaved channels is the order of the set bits, lowest first) and says how much of each
/// channel goes to each <see cref="SurroundBus"/>.
///
/// Windows calls the same 5.1 two ways: KSAUDIO_SPEAKER_5POINT1 (0x3F, back left and right) and
/// KSAUDIO_SPEAKER_5POINT1_SURROUND (0x60F, side left and right). Both land on the surround buses.
/// A 7.1 source has both pairs: each surround bus then takes its side and its back channel at
/// -3 dB, so a sound panned between them is not lost and not doubled.
/// </summary>
public sealed class SurroundLayout
{
    public const uint FrontLeft = 0x1, FrontRight = 0x2, FrontCentre = 0x4, LowFrequency = 0x8,
        BackLeft = 0x10, BackRight = 0x20, FrontLeftOfCentre = 0x40, FrontRightOfCentre = 0x80,
        BackCentre = 0x100, SideLeft = 0x200, SideRight = 0x400;

    /// <summary>KSAUDIO_SPEAKER_5POINT1 (back surrounds).</summary>
    public const uint FivePointOneBack = 0x3F;
    /// <summary>KSAUDIO_SPEAKER_5POINT1_SURROUND (side surrounds), what the Sound panel's 5.1 sets.</summary>
    public const uint FivePointOneSide = 0x60F;
    public const uint SevenPointOne = 0x63F;

    private const float Minus3dB = 0.70710677f;

    public int Channels { get; }
    public uint Mask { get; }

    /// <summary>[channel][bus]: how much of the source's channel goes to each bus.</summary>
    public float[][] ToBus { get; }

    /// <summary>Speaker bit of each interleaved channel, 0 for a channel the mask does not name.</summary>
    public uint[] ChannelBits { get; }

    public bool HasSurround { get; }

    private SurroundLayout(int channels, uint mask)
    {
        Channels = channels;
        Mask = mask;
        ChannelBits = new uint[channels];
        ToBus = new float[channels][];
        int ch = 0;
        for (int bit = 0; bit < 32 && ch < channels; bit++)
        {
            uint b = 1u << bit;
            if ((mask & b) != 0) ChannelBits[ch++] = b;
        }

        bool side = (mask & (SideLeft | SideRight)) != 0, back = (mask & (BackLeft | BackRight)) != 0;
        float pair = side && back ? Minus3dB : 1f;
        for (int i = 0; i < channels; i++)
        {
            var row = new float[6];
            switch (ChannelBits[i])
            {
                case FrontLeft: row[(int)SurroundBus.FrontLeft] = 1; break;
                case FrontRight: row[(int)SurroundBus.FrontRight] = 1; break;
                case FrontCentre:
                    // A mono source has only this channel: it is the whole picture, not dialogue.
                    if (channels == 1) { row[0] = row[1] = 1; }
                    else row[(int)SurroundBus.Centre] = 1;
                    break;
                case LowFrequency: row[(int)SurroundBus.Lfe] = 1; break;
                case FrontLeftOfCentre: row[(int)SurroundBus.FrontLeft] = Minus3dB; row[(int)SurroundBus.Centre] = Minus3dB; break;
                case FrontRightOfCentre: row[(int)SurroundBus.FrontRight] = Minus3dB; row[(int)SurroundBus.Centre] = Minus3dB; break;
                case BackLeft: row[(int)SurroundBus.SurroundLeft] = pair; break;
                case BackRight: row[(int)SurroundBus.SurroundRight] = pair; break;
                case SideLeft: row[(int)SurroundBus.SurroundLeft] = pair; break;
                case SideRight: row[(int)SurroundBus.SurroundRight] = pair; break;
                case BackCentre: row[(int)SurroundBus.SurroundLeft] = row[(int)SurroundBus.SurroundRight] = Minus3dB; break;
                // Anything else (top speakers, unnamed channels) is not routed: listed in Unrouted.
            }
            ToBus[i] = row;
        }
        HasSurround = (mask & (BackLeft | BackRight | SideLeft | SideRight | BackCentre)) != 0;
    }

    /// <summary>Channels the router drops (a mask bit it has no place for, or no bit at all).</summary>
    public IEnumerable<int> Unrouted() => Enumerable.Range(0, Channels).Where(i => ToBus[i].All(g => g == 0));

    /// <summary>
    /// The layout of a source. A mask of 0 (a plain WAVEFORMATEX, or "no particular speakers")
    /// takes Windows' default for the channel count, as the audio engine does.
    /// </summary>
    public static SurroundLayout From(int channels, uint mask)
    {
        if (channels < 1) throw new ArgumentOutOfRangeException(nameof(channels));
        if (mask == 0 || System.Numerics.BitOperations.PopCount(mask) < channels) mask = DefaultMask(channels);
        return new SurroundLayout(channels, mask);
    }

    /// <summary>Windows' speaker positions for a channel count with no mask (WAVEFORMATEX docs; 6 is KSAUDIO_SPEAKER_5POINT1).</summary>
    public static uint DefaultMask(int channels) => channels switch
    {
        1 => FrontCentre,
        2 => FrontLeft | FrontRight,
        3 => FrontLeft | FrontRight | FrontCentre,
        4 => FrontLeft | FrontRight | BackLeft | BackRight,
        5 => FrontLeft | FrontRight | FrontCentre | BackLeft | BackRight,
        6 => FivePointOneBack,
        7 => FivePointOneSide | BackCentre,
        8 => SevenPointOne,
        _ => channels >= 32 ? uint.MaxValue : (1u << channels) - 1,
    };

    public string Describe() => Channels switch
    {
        1 => "mono",
        2 when Mask == (FrontLeft | FrontRight) => "stereo",
        6 when Mask == FivePointOneSide => "5.1 (side surrounds)",
        6 when Mask == FivePointOneBack => "5.1 (back surrounds)",
        8 when Mask == SevenPointOne => "7.1",
        _ => $"{Channels} channels (mask 0x{Mask:X})",
    };
}
