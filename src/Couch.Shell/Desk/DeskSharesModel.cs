using System;
using System.Collections.Generic;
using System.Linq;
using Couch.Core.Logging;
using Couch.Core.Shares;
using Serilog;

namespace Couch.Shell.Desk;

/// <summary>One share among the media folders, as the section lists it: never its password.</summary>
public sealed record DeskShare(string Path, string Root, bool HasCredential, string? UserName);

/// <summary>
/// The desk window's "Network shares" section without Avalonia: Add a
/// share (its network address, and a user name and password when the share needs one), the
/// shares among the media folders with whether a sign-in is saved for each, and Remove. The
/// address goes into MediaFolders (through <paramref name="folders"/>, the window's own
/// MediaFolders row, so the two never disagree); the user name and password go only to Windows'
/// Credential Manager (<see cref="ICredentialVault"/>), never to settings.json and never to a log.
/// Nothing here connects to a share: the scan does that (Core ShareConnector), and Windows'
/// already-mapped shares are only read, as suggestions.
/// </summary>
public sealed class DeskSharesModel(DeskSetting folders, ICredentialVault vault, INetworkShares network, ILogger? log = null)
{
    private readonly ILogger _log = log ?? Serilog.Core.Logger.None;

    public const string SectionKey = "network-shares";
    public const string SectionTitle = "Network shares";
    public const string SectionHelp = "Films and shows on another computer or a NAS, over the network. NFS shares work too once Windows' NFS client is on.";

    public const string AddTitle = "Add a network share";
    public const string AddHelp = "The share's network address, and the folder in it if the films are in one. Leave the user name and password empty if Windows already opens the share.";
    public const string AddressLabel = "Address", UserLabel = "User name", PasswordLabel = "Password";
    public const string AddLabel = "Add share", RemoveLabel = "Remove", UseLabel = "Use";
    public const string ListTitle = "Your network shares";
    public const string ListHelp = "Shares among your media folders. A user name and password are kept by Windows in its Credential Manager, not by " + Couch.Core.Brand.AppName + ".";
    public const string NoSharesText = "No network shares yet.";
    public const string KnownTitle = "Shares Windows already knows";
    public const string KnownHelp = "Mapped network drives on this PC. Choose one to fill in its address.";
    public const string SavedText = "Sign-in saved in Windows", NoSignInText = "Opens with your Windows sign-in";

    /// <summary>What the last action did, or why it was refused.</summary>
    public string Status { get; private set; } = "";

    /// <summary>The shares among the media folders, in their order.</summary>
    public IReadOnlyList<DeskShare> Shares =>
    [
        .. folders.Items.Where(f => ShareRules.Root(f) is not null).Select(f =>
        {
            string root = ShareRules.Root(f)!;
            ShareCredential? saved = null;
            try { saved = vault.Read(ShareRules.CredentialTarget(root)); }
            catch (Exception ex) { _log.Warn($"shares: the sign-in for {root} could not be read ({ex.GetType().Name})"); }
            return new DeskShare(ShareRules.Normalize(f), root, saved is not null, saved?.UserName);
        }),
    ];

    /// <summary>Shares Windows already has mapped (read only), not yet among the media folders.</summary>
    public IReadOnlyList<string> Known
    {
        get
        {
            IReadOnlyList<string> known;
            try { known = network.Known(); }
            catch (Exception ex) { _log.Warn($"shares: Windows' mapped shares could not be read ({ex.GetType().Name})"); return []; }
            var have = folders.Items.Select(ShareRules.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. known.Select(ShareRules.Normalize).Where(k => !have.Contains(k)).Distinct(StringComparer.OrdinalIgnoreCase)];
        }
    }

    /// <summary>The line under a share's address in the list.</summary>
    public static string Describe(DeskShare share) =>
        share.HasCredential ? $"{SavedText} for {share.UserName}" : NoSignInText;

    /// <summary>
    /// Adds a share: its sign-in (when given) to Windows' Credential Manager first, then its
    /// address to the media folders. False, with why in <see cref="Status"/>, when refused.
    /// </summary>
    public bool Add(string address, string? user, string? password)
    {
        if (ShareRules.Validate(address, folders.Items) is { } why) return Refuse(address, why);
        if (ShareRules.ValidateUser(user, password) is { } whyUser) return Refuse(address, whyUser);
        string path = ShareRules.Normalize(address);
        string root = ShareRules.Root(path)!;
        string target = ShareRules.CredentialTarget(root);
        bool withSignIn = !string.IsNullOrWhiteSpace(user);
        if (withSignIn)
        {
            bool saved;
            try { saved = vault.Write(target, new ShareCredential(user!.Trim(), password ?? "")); }
            catch (Exception ex) { _log.Warn($"shares: the sign-in for {root} could not be saved ({ex.GetType().Name})"); saved = false; }
            if (!saved) return Refuse(path, "Windows did not keep the user name and password, so the share was not added.");
        }
        int before = folders.Items.Count;
        if (!folders.Add(path))
        {
            Status = folders.Error ?? "The share could not be added to your media folders.";
            _log.Line($"shares: not added ({path}): {Status}");
            // The list keeps a change whose save failed: out again, or adding it once more is refused as already there.
            int kept = folders.Items.ToList().FindIndex(f => string.Equals(ShareRules.Normalize(f), path, StringComparison.OrdinalIgnoreCase));
            if (kept >= 0) folders.RemoveAt(kept);
            if (withSignIn && !folders.Items.Any(f => string.Equals(ShareRules.Root(f), root, StringComparison.OrdinalIgnoreCase)))
            {
                try { vault.Delete(target); }
                catch (Exception ex) { _log.Warn($"shares: the sign-in for {root} could not be removed ({ex.GetType().Name})"); }
            }
            return false;
        }
        _log.Line($"shares: added {path} to the media folders ({(withSignIn ? "sign-in saved in Windows for " + user!.Trim() : "Windows' own sign-in")}); before {before} folders, after {folders.Items.Count}");
        Status = "Added. Its films and shows appear after the next look through your media folders.";
        return true;
    }

    /// <summary>Takes a share out of the media folders, and its sign-in out of Windows when no other folder uses that share.</summary>
    public bool Remove(string path)
    {
        var items = folders.Items;
        int index = -1;
        for (int i = 0; i < items.Count && index < 0; i++)
            if (string.Equals(ShareRules.Normalize(items[i]), ShareRules.Normalize(path), StringComparison.OrdinalIgnoreCase)) index = i;
        if (index < 0 || ShareRules.Root(path) is not { } root) return false;
        if (!folders.RemoveAt(index))
        {
            Status = folders.Error ?? "The share could not be taken out of your media folders.";
            return false;
        }
        bool stillUsed = folders.Items.Any(f => string.Equals(ShareRules.Root(f), root, StringComparison.OrdinalIgnoreCase));
        bool forgot = false;
        if (!stillUsed)
        {
            try { forgot = vault.Delete(ShareRules.CredentialTarget(root)); }
            catch (Exception ex) { _log.Warn($"shares: the sign-in for {root} could not be removed ({ex.GetType().Name})"); }
        }
        _log.Line($"shares: removed {ShareRules.Normalize(path)} from the media folders{(forgot ? "; its sign-in was removed from Windows" : "")}");
        Status = forgot ? "Removed, with its sign-in." : "Removed. Its films stay in the library until the next look.";
        return true;
    }

    private bool Refuse(string address, string why)
    {
        Status = why;
        _log.Line($"shares: not added ({address}): {why}");
        return false;
    }
}
