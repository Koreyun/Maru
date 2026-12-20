using System;
using Couch.Core.Logging;
using Couch.Core.Profiles;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Serilog;

namespace Couch.Shell.Pages.Profiles;

/// <summary>
/// The way through "Who's watching?" and the PIN pad: open it, and once a profile is chosen (the
/// PIN given when leaving a Kids profile) make it the one in use, go back to Home, which builds
/// itself again for it, and say so in a quiet toast.
/// </summary>
public static class ProfileFlow
{
    public const string SwitchProfile = "Switch profile";

    /// <summary>Opens "Who's watching?" over the page in front (nothing when there is only Everyone).</summary>
    public static bool Open(NavigationFrame frame, ProfilesShell profiles, string why, ILogger log)
    {
        profiles.Reload();
        if (!profiles.AskWho) return false;
        if (frame.CurrentPage is WhoIsWatchingPage or PinPage) return false;
        log.Line($"profiles: Who's watching? ({why}); {profiles.Current.Name} in use");
        frame.CloseAllOverlays();
        frame.Push(new WhoIsWatchingPage(profiles,
            chosen: p => Use(frame, profiles, p, why),
            askPin: p => frame.Push(new PinPage(profiles, p, () => Use(frame, profiles, p, why + ", with the PIN")))));
        return true;
    }

    private static void Use(NavigationFrame frame, ProfilesShell profiles, UserProfile p, string why)
    {
        bool changed = !string.Equals(p.Id, profiles.Current.Id, StringComparison.OrdinalIgnoreCase);
        profiles.Choose(p, why);
        frame.Pages.BackToRoot();
        if (changed) frame.ShowToast("Profile: " + (p.Kids ? $"{p.Name} (Kids)" : p.Name), ToastKind.Info);
    }
}
