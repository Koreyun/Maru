namespace Couch.Core.Links;

/// <summary>What a link asks for.</summary>
public enum LinkAction { Start, Desk, Toggle }

/// <summary>
/// maru://start, maru://desk and maru://toggle, for a Stream Deck, a shortcut or a home automation
/// program on this PC (setting OpenLinks). A link only switches between the TV and the desk: it
/// takes no other words, since any web page may hold one (the browser asks first).
/// </summary>
public static class MaruLink
{
    public static string For(LinkAction action) => $"{Brand.LinkScheme}://{action.ToString().ToLowerInvariant()}";

    public static LinkAction? Parse(string? text)
    {
        string t = (text ?? "").Trim().TrimEnd('/');
        foreach (var action in Enum.GetValues<LinkAction>())
            if (string.Equals(t, For(action), StringComparison.OrdinalIgnoreCase)) return action;
        return null;
    }

    /// <summary>The name of the signal the running tray waits on for this action.</summary>
    public static string Signal(LinkAction action) => TestInstance.Isolate(Brand.LinkSignal + action);

    /// <summary>What Windows runs for a link: the agent without a console window, as start with Windows does.</summary>
    public static string Command(string agentExe) => $"conhost.exe --headless \"{agentExe}\" link \"%1\"";
}

/// <summary>Which program Windows opens maru links with, for this user.</summary>
public interface ILinkRegistration
{
    /// <summary>The command set now, or null.</summary>
    string? Command();
    void Set(string command);
    void Remove();
}

/// <summary>Keeps Windows' entry for the links in step with the setting.</summary>
public static class LinkRegistrationRule
{
    public static void Apply(bool on, string agentExe, ILinkRegistration entry, Action<string> log)
    {
        string? before = entry.Command();
        string wanted = MaruLink.Command(agentExe);
        if (on && !string.Equals(before, wanted, StringComparison.OrdinalIgnoreCase)) entry.Set(wanted);
        // Off: only this copy's own entry goes; another copy's is its own business.
        else if (!on && string.Equals(before, wanted, StringComparison.OrdinalIgnoreCase)) entry.Remove();
        else return;
        log($"links: before: {before ?? "none"}; {(on ? "set" : "removed")} (OpenLinks); after: {entry.Command() ?? "none"}");
    }
}
