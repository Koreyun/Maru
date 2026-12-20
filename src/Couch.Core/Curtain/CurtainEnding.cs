namespace Couch.Core.Curtain;

/// <summary>A loading screen told to end takes a moment to close; one asked for meanwhile waits for that.</summary>
public static class CurtainEnding
{
    /// <summary>Waits while <paramref name="running"/> says so, at most <paramref name="turns"/> turns of <paramref name="wait"/>; true when it is gone.</summary>
    public static bool WaitGone(Func<bool> running, Action wait, int turns)
    {
        for (int i = 0; i < turns; i++)
        {
            if (!running()) return true;
            wait();
        }
        return !running();
    }
}
