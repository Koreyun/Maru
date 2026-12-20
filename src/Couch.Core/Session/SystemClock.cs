namespace Couch.Core.Session;

/// <summary>The real clock. The boot time comes from the uptime, as Get-BootStamp worked it out.</summary>
public sealed class SystemClock : IClock
{
    public DateTime UtcNow => DateTime.UtcNow;

    public DateTime BootTimeUtc => DateTime.UtcNow.AddMilliseconds(-Environment.TickCount64);

    public void Sleep(TimeSpan duration)
    {
        if (duration > TimeSpan.Zero) Thread.Sleep(duration);
    }
}
