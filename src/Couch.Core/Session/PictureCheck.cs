using Couch.Core.IO;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Session;

/// <summary>Whether somebody answers the question on the TV: A on a controller, or Enter.</summary>
public interface IPictureAnswer
{
    bool Pressed();
}

/// <summary>
/// "Can you see this?" on the first switch to a TV (AskOnNewTv). A TV on the wrong input, or one that
/// cannot show the picture it is sent, leaves nobody able to see how to get back, so without an
/// answer the desk comes back by itself. A TV somebody has answered on is not asked about again.
/// </summary>
public sealed class PictureCheck(IFileSystem files, string path, ICurtain curtain, IClock clock, ILogger log)
{
    /// <summary>A TV woken from standby needs several seconds before it shows anything.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    public static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(50);

    public const string Question = "Can you see this?";

    public static string Detail(int seconds) => $"Press A (Cross on PlayStation) or Enter. Without an answer, the desk comes back in {seconds} s.";

    private string[] Seen()
    {
        try { return files.FileExists(path) ? files.ReadAllText(path).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public bool Knows(string tv) => Seen().Contains(tv, StringComparer.OrdinalIgnoreCase);

    public void Remember(string tv, string why)
    {
        if (Knows(tv)) return;
        try
        {
            files.CreateDirectory(Path.GetDirectoryName(path)!);
            files.WriteAllText(path, string.Join("\r\n", Seen().Append(tv)));
            log.Line($"picture: {tv} is known to show the picture ({why})");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Line("picture: could not remember the TV: " + ex.Message); }
    }

    /// <summary>Asks on the loading screen. True once somebody answers; false when nobody did in time.</summary>
    /// <param name="stop">The desk is asked for meanwhile: counts as no.</param>
    public bool Ask(string tv, IPictureAnswer answer, Func<bool> stop)
    {
        log.Line($"picture: {tv} has not been used before; asking whether it can be seen, for {Wait.TotalSeconds:0} s (AskOnNewTv)");
        var end = clock.UtcNow + Wait;
        bool letGo = false; // a button already held is not an answer
        int shown = -1;
        while (clock.UtcNow < end && !stop())
        {
            int left = (int)Math.Ceiling((end - clock.UtcNow).TotalSeconds);
            if (left != shown) { curtain.Ask(Question, Detail(left)); shown = left; }
            bool pressed = answer.Pressed();
            if (pressed && letGo)
            {
                log.Line($"picture: answered with {left} s left");
                Remember(tv, "somebody answered on it");
                return true;
            }
            letGo |= !pressed;
            clock.Sleep(Poll);
        }
        log.Warn(clock.UtcNow < end ? "picture: the desk was asked for instead" : "picture: nobody answered; back to the desk");
        return false;
    }
}
