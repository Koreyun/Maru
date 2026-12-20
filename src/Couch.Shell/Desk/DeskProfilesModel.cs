using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Core.Logging;
using Couch.Core.Profiles;
using Serilog;

namespace Couch.Shell.Desk;

/// <summary>
/// The desk window's "Profiles" section without Avalonia: add,
/// rename and remove profiles, choose each one's picture, make one a Kids profile with its
/// limits (ESRB, PEGI, Canadian films), and set the four-digit PIN that guards leaving a Kids
/// profile. The PIN is only set here, at the desk; it is sealed for this Windows user (DPAPI)
/// before profiles.json is written, and never shown or logged. Everyone cannot be removed.
/// </summary>
public sealed class DeskProfilesModel(ProfileStore store, PinLock pin, ILogger? log = null)
{
    private readonly ILogger _log = log ?? Serilog.Core.Logger.None;

    public const string SectionKey = "profiles";
    public const string SectionTitle = "Profiles";
    public const string SectionHelp = "Who uses Maru on the couch. With more than one profile, Maru asks \"Who's watching?\" when couch mode starts. A Kids profile sees only games, films and shows inside its limits, and leaving it takes the PIN.";
    public const string PinLabel = "PIN", PinHelp = "Four digits, asked for when someone leaves a Kids profile on the couch. Kept encrypted on this PC.";
    public const string AddLabel = "Add a profile", RemoveLabel = "Remove", SaveLabel = "Save", KidsLabel = "Kids profile";

    public string Status { get; private set; } = "";

    public ProfileList List => store.Load();

    public IReadOnlyList<UserProfile> Profiles => List.Profiles;

    public bool HasPin => List.HasPin;

    /// <summary>A new profile with this name (and a picture not yet used, when there is one).</summary>
    public UserProfile? Add(string name, bool kids = false)
    {
        name = name.Trim();
        if (name.Length == 0) { Status = "Type a name first."; return null; }
        var list = List;
        if (NameProblem(list, name) is { } problem) { Status = problem; return null; }
        var used = list.Profiles.Select(p => p.Picture).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string picture = Couch.Core.Design.DesignTokens.Profiles.Avatars.FirstOrDefault(a => !used.Contains(a.Key))?.Key ?? "blue";
        var p = new UserProfile { Id = list.NewId(name, store.DataKept), Name = name, Picture = picture, Kids = kids };
        if (!Save(list with { Profiles = [.. list.Profiles, p] }, $"{name} added{(kids ? " (kids)" : "")}")) return null;
        if (kids && !list.HasPin) Status = $"{name} added. Set a PIN below, so a Kids profile can be left on the couch.";
        return p;
    }

    private static string? NameProblem(ProfileList list, string name, string? exceptId = null) =>
        name.Length > 24 ? "A name of at most 24 letters fits under its picture."
        : list.Profiles.Any(p => p.Id != exceptId && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) ? $"There is already a profile called {name}."
        : null;

    /// <summary>Saves a changed profile (name, picture, kids and limits). Everyone stays Everyone.</summary>
    public bool Update(UserProfile changed)
    {
        var list = List;
        changed = changed with { Name = changed.Name.Trim() };
        if (changed.Name.Length == 0) { Status = "A profile needs a name."; return false; }
        if (changed.IsEveryone && changed.Kids) { Status = "Everyone cannot be a Kids profile."; return false; }
        if (!list.Profiles.Any(p => p.Id == changed.Id)) { Status = "That profile is gone."; return false; }
        if (NameProblem(list, changed.Name, exceptId: changed.Id) is { } problem) { Status = problem; return false; }
        return Save(list with { Profiles = [.. list.Profiles.Select(p => p.Id == changed.Id ? changed : p)] }, $"{changed.Name} changed{(changed.Kids ? $" (kids: {changed.Limits})" : "")}");
    }

    public bool Remove(string id)
    {
        var list = List;
        if (string.Equals(id, UserProfile.EveryoneId, StringComparison.OrdinalIgnoreCase)) { Status = "Everyone is always there."; return false; }
        var p = list.Profiles.FirstOrDefault(x => x.Id == id);
        if (p is null) return false;
        return Save(list with { Profiles = [.. list.Profiles.Where(x => x.Id != id)], Last = list.Last == id ? UserProfile.EveryoneId : list.Last }, $"{p.Name} removed");
    }

    /// <summary>Sets the PIN (four digits, typed twice). False, with the reason in <see cref="Status"/>, when it is not one.</summary>
    public bool SetPin(string first, string again)
    {
        if (!PinLock.IsValid(first)) { Status = "A PIN is four digits, 0 to 9."; return false; }
        if (first != again) { Status = "The two PINs are not the same."; return false; }
        string sealedPin;
        try { sealedPin = pin.Seal(first); }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            // Windows refused to encrypt it: said, not a crash of the settings window.
            Status = "The PIN could not be saved.";
            _log.Warn($"settings window: profiles: the PIN could not be sealed: {ex.Message}");
            return false;
        }
        // "PIN set." only once it is saved: a failed save used to be followed by it.
        return Save(List with { Pin = sealedPin }, "PIN set");
    }

    public void ClearPin()
    {
        if (!Save(List with { Pin = "" }, "PIN cleared")) return;
        Status = List.Profiles.Any(p => p.Kids) ? "PIN cleared. A Kids profile cannot be left on the couch until a PIN is set." : "PIN cleared.";
    }

    private bool Save(ProfileList list, string what)
    {
        try
        {
            store.Save(list);
            Status = what[..1].ToUpperInvariant() + what[1..] + ".";
            _log.Line($"settings window: profiles: {what}");
            return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Status = "The profiles could not be saved.";
            _log.Warn($"settings window: profiles could not be saved: {ex.Message}");
            return false;
        }
    }
}
