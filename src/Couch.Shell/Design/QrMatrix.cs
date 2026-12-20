using System;
using QRCoder;

namespace Couch.Shell.Design;

/// <summary>
/// A QR code's modules for a piece of text (a link), made in-process by QRCoder (MIT,
/// THIRD-PARTY-NOTICES.md): byte mode, error correction M (15 %, so a smudged TV picture still
/// reads), the smallest version that fits. Nothing leaves the PC. The matrix has no quiet zone:
/// <see cref="Couch.Shell.Design.Controls.QrCodeView"/> draws that.
/// </summary>
public sealed class QrMatrix
{
    /// <summary>The light border every QR code needs around it, in modules (the standard's minimum).</summary>
    public const int QuietZone = 4;

    private readonly bool[,] _dark;

    private QrMatrix(bool[,] dark) => _dark = dark;

    /// <summary>Modules across (and down): 21 for version 1, 4 more per version.</summary>
    public int Size => _dark.GetLength(0);

    /// <summary>The QR version (1 to 40).</summary>
    public int Version => (Size - 17) / 4;

    /// <summary>True for a dark module; x across, y down, from the top left.</summary>
    public bool this[int x, int y] => _dark[x, y];

    private static int _warm;

    /// <summary>
    /// QRCoder's first code costs about 200 ms (loading it, its tables, the JIT); asked on the
    /// interface thread when Open on your phone opened, it held a frame that long (the nav
    /// profile's qr-sheet: a 210 ms stall). This pays it once on a worker, ahead of the first
    /// code: a game's details page, where the sheet is offered, asks for it. Later codes take
    /// about a millisecond.
    /// </summary>
    public static void Prewarm()
    {
        if (System.Threading.Interlocked.Exchange(ref _warm, 1) == 1) return;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try { _ = Encode("https://maru.invalid/warm"); }
            catch (Exception) { /* the first real code pays it instead */ }
        });
    }

    public static QrMatrix Encode(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        // QRCoder's matrix includes its own quiet zone of 4 modules each side.
        var rows = data.ModuleMatrix;
        int full = rows.Count, size = full - 2 * QuietZone;
        var dark = new bool[size, size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                dark[x, y] = rows[y + QuietZone][x + QuietZone];
        return new QrMatrix(dark);
    }
}
