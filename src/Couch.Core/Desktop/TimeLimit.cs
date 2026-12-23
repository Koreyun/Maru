namespace Couch.Core.Desktop;

/// <summary>
/// Runs a call that waits on another program, and stops waiting when that program does not answer.
/// Leaving couch mode once waited without end on one stuck program's window, with the loading
/// screen over the desk.
/// </summary>
public static class TimeLimit
{
    /// <summary>
    /// True when it finished in time. When it did not, it is left behind on its own background thread
    /// (a call into Windows cannot be cancelled). What it throws in time is thrown here.
    /// </summary>
    public static bool Run(Action action, TimeSpan limit)
    {
        Exception? thrown = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { thrown = ex; }
        }) { IsBackground = true, Name = "time limit" };
        thread.Start();
        if (!thread.Join(limit)) return false;
        if (thrown is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(thrown);
        return true;
    }
}
