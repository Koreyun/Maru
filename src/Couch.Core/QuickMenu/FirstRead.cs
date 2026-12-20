namespace Couch.Core.QuickMenu;

/// <summary>
/// A value already read (the sound devices, read as the quick menu opens to decide whether the
/// Sound row shows) handed to the first ask after it, so the same open does not read Windows twice.
/// Only while it is fresh: a first ask that comes later (the Sound view opened a minute on, after a
/// headset was plugged in; or the row's value never asked because Windows had no default device)
/// reads again, so the list shown is never one from when the menu opened.
/// </summary>
public static class FirstRead
{
    /// <summary>How long a value read at the menu's open still answers the first ask.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(1);

    /// <summary>
    /// An ask that gives <paramref name="first"/> once, if asked within <paramref name="fresh"/>
    /// (<paramref name="elapsed"/> is the time since it was read), and reads anew every other time.
    /// </summary>
    public static Func<T> Reuse<T>(T first, Func<T> read, Func<TimeSpan> elapsed, TimeSpan fresh)
    {
        bool used = false;
        return () =>
        {
            if (used) return read();
            used = true;
            return elapsed() <= fresh ? first : read();
        };
    }
}
