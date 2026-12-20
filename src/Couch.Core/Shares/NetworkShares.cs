using System.Collections.Concurrent;
using Couch.Core.Logging;
using Serilog;

namespace Couch.Core.Shares;

/// <summary>
/// A user name and password for one network share. Kept only in Windows' Credential Manager
/// (<see cref="ICredentialVault"/>), never in settings.json, never in a log: <see cref="ToString"/>
/// says only who, never the password.
/// </summary>
public sealed record ShareCredential(string UserName, string Password)
{
    public override string ToString() => $"user {UserName}, password hidden";

    // A record's generated members would print the password; this one never does.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("UserName = ").Append(UserName).Append(", Password = hidden");
        return true;
    }
}

/// <summary>
/// Where share credentials live: Windows' Credential Manager in Platform.Windows (a generic
/// credential per share, target "Maru:\\server\share"), a fake in tests. Nothing else in Maru
/// ever holds a share's password.
/// </summary>
public interface ICredentialVault
{
    /// <summary>The saved credential for a target, or null.</summary>
    ShareCredential? Read(string target);

    /// <summary>Saves (or replaces) a credential. False when Windows refused.</summary>
    bool Write(string target, ShareCredential credential);

    /// <summary>Removes a credential; true when there was one.</summary>
    bool Delete(string target);
}

/// <summary>What connecting to a share did: connected (or already was), or why not, in plain words.</summary>
public sealed record ShareConnectResult(bool Connected, int Code, string Message);

/// <summary>
/// Windows' network side for shares (WNetAddConnection2 in Platform.Windows, a fake in tests).
/// Only <see cref="Connect"/> ever talks to a share, and only for a share the person added in
/// Maru; <see cref="Known"/> only reads what Windows already has mapped.
/// </summary>
public interface INetworkShares
{
    /// <summary>Connects to \\server\share with the credential (or the Windows sign-in when null), for this session only.</summary>
    ShareConnectResult Connect(string root, ShareCredential? credential);

    /// <summary>The shares Windows already knows (mapped drives and remembered connections), as \\server\share. Read only.</summary>
    IReadOnlyList<string> Known();

    /// <summary>Whether a drive letter is a mapped network drive (Z: to \\nas\films). Asks nothing of the network.</summary>
    bool IsNetworkDrive(char letter);
}

/// <summary>Whether a folder answered in time.</summary>
public enum ShareState
{
    /// <summary>It is there.</summary>
    Reachable,
    /// <summary>It answered: it is not there (the share is down, or the folder was removed).</summary>
    Offline,
    /// <summary>It did not answer within the time allowed (a share asleep or a network that is down).</summary>
    TimedOut,
}

/// <summary>
/// The rules for network shares as media folders. A share is
/// a UNC path, \\server\share\folder; Windows' NFS client shows NFS exports the same way
/// (\\server\export), so NFS needs nothing more. Pure, so every rule is tested.
/// </summary>
public static class ShareRules
{
    /// <summary>Whether the path is on a network share: a UNC path (not \\?\ or \\.\), or a mapped network drive when <paramref name="isNetworkDrive"/> says so.</summary>
    public static bool IsShare(string? path, Func<char, bool>? isNetworkDrive = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string p = path.Trim().Replace('/', '\\');
        if (Root(p) is not null) return true;
        return isNetworkDrive is not null && p.Length >= 2 && p[1] == ':' && char.IsAsciiLetter(p[0]) && isNetworkDrive(char.ToUpperInvariant(p[0]));
    }

    /// <summary>The share a UNC path is on, as \\server\share, or null for anything else.</summary>
    public static string? Root(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string p = path.Trim().Replace('/', '\\');
        if (!p.StartsWith(@"\\", StringComparison.Ordinal) || p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal)) return null;
        var parts = p[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        if (parts[0].IndexOfAny(BadServerChars) >= 0 || parts[1].IndexOfAny(BadShareChars) >= 0) return null;
        return @"\\" + parts[0] + @"\" + parts[1];
    }

    private static readonly char[] BadServerChars = [' ', '"', '<', '>', '|', '*', '?', ':', '/'];
    private static readonly char[] BadShareChars = ['"', '<', '>', '|', '*', '?', ':', '/'];

    /// <summary>The name Windows' Credential Manager keeps a share's credential under: "Maru:\\server\share" ("Maru.test:…" for a test instance).</summary>
    public static string CredentialTarget(string path) =>
        TestInstance.Isolate(Brand.AppName) + ":" + (Root(path) ?? throw new ArgumentException("not a network share", nameof(path)));

    /// <summary>The path as it is kept: trimmed, backslashes, no trailing backslash.</summary>
    public static string Normalize(string path) => path.Trim().Replace('/', '\\').TrimEnd('\\');

    /// <summary>
    /// Why a share cannot be added, in plain words, or null when it can: it must be \\server\share
    /// (with or without a folder in it), and not one already in the media folders.
    /// </summary>
    public static string? Validate(string path, IEnumerable<string> mediaFolders)
    {
        if (string.IsNullOrWhiteSpace(path)) return "Type the share's network address.";
        string p = Normalize(path);
        if (Root(p) is null) return "Use the share's network address: two backslashes, the computer's name, a backslash and the share's name.";
        if (mediaFolders.Any(f => string.Equals(Normalize(f), p, StringComparison.OrdinalIgnoreCase)))
            return "That share is already one of your media folders.";
        return null;
    }

    /// <summary>Why a user name cannot be used, or null. Empty is fine: the share is opened as the Windows user.</summary>
    public static string? ValidateUser(string? user, string? password)
    {
        bool hasUser = !string.IsNullOrWhiteSpace(user);
        bool hasPassword = !string.IsNullOrEmpty(password);
        if (!hasUser && hasPassword) return "Type the user name that goes with the password.";
        if (hasUser && user!.Trim().IndexOfAny(['"', '<', '>', '|']) >= 0) return "Use letters, numbers, dots and backslashes in the user name.";
        return null;
    }
}

/// <summary>
/// Asks whether a folder is there without ever waiting longer than allowed: Directory.Exists on
/// a share that is asleep can take 20 seconds or more, and nothing in Maru may wait that long.
/// The question runs on a worker; when the time is up the answer is <see cref="ShareState.TimedOut"/>
/// and the worker is left to finish on its own. While one question about a folder is still
/// waiting, the next one about it answers TimedOut at once, so a dead share never piles up workers.
/// </summary>
public static class ShareProbe
{
    private static readonly ConcurrentDictionary<string, Task<bool>> Waiting = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="run">Runs the question within the time limit (true: it finished); null: on a worker, as described above. Tests run it in place.</param>
    public static ShareState Check(string path, Func<string, bool> exists, TimeSpan timeout, Func<Action, TimeSpan, bool>? run = null)
    {
        if (timeout <= TimeSpan.Zero) return Safe(exists, path) ? ShareState.Reachable : ShareState.Offline;
        if (run is not null)
        {
            bool answer = false;
            return !run(() => answer = Safe(exists, path), timeout) ? ShareState.TimedOut : answer ? ShareState.Reachable : ShareState.Offline;
        }
        string key = path.TrimEnd('\\', '/');
        if (Waiting.TryGetValue(key, out var stuck) && !stuck.IsCompleted) return ShareState.TimedOut;
        var task = Task.Run(() => Safe(exists, path));
        Waiting[key] = task;
        bool done;
        try { done = task.Wait(timeout); }
        catch (AggregateException) { done = true; }
        if (!done) return ShareState.TimedOut;
        Waiting.TryRemove(new KeyValuePair<string, Task<bool>>(key, task));
        return task.IsCompletedSuccessfully && task.Result ? ShareState.Reachable : ShareState.Offline;
    }

    /// <summary>The share was just connected: the next question about this folder is asked afresh, whatever an older one still waits for.</summary>
    public static void Forget(string path) => Waiting.TryRemove(path.TrimEnd('\\', '/'), out _);

    private static bool Safe(Func<string, bool> exists, string path)
    {
        try { return exists(path); }
        catch (Exception) { return false; }
    }
}

/// <summary>
/// Before a scan, connects the shares that need it: a share among the media folders that does
/// not answer, and has a credential saved in Windows' Credential Manager, is connected with
/// it (WNetAddConnection2, this session only) and asked again. A share with no credential is
/// left to Windows (the signed-in user). Logs, for each share, what it was before, what was done
/// and what it is after; never the password.
/// </summary>
public sealed class ShareConnector(ICredentialVault vault, INetworkShares network, Func<string, bool> exists, TimeSpan timeout, ILogger log)
{
    /// <summary>The media folders that could not be reached, after connecting what could be connected.</summary>
    public IReadOnlyList<string> Prepare(IEnumerable<string> folders)
    {
        var missing = new List<string>();
        var tried = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders.Where(f => !string.IsNullOrWhiteSpace(f)))
        {
            if (ShareRules.Root(folder) is not { } root) continue;
            var before = ShareProbe.Check(folder, exists, timeout);
            if (before == ShareState.Reachable) continue;
            if (!tried.TryGetValue(root, out bool connected))
            {
                connected = Connect(root, folder, before);
                tried[root] = connected;
            }
            // A question still hanging from before the share was connected says nothing about it now.
            if (connected) ShareProbe.Forget(folder);
            var after = connected ? ShareProbe.Check(folder, exists, timeout) : before;
            if (connected) log.Line($"shares: {folder}: {Words(before)} before, {Words(after)} after connecting");
            if (after != ShareState.Reachable) missing.Add(folder);
        }
        return missing;
    }

    private bool Connect(string root, string folder, ShareState before)
    {
        ShareCredential? credential;
        try { credential = vault.Read(ShareRules.CredentialTarget(root)); }
        catch (Exception ex)
        {
            log.Warn($"shares: {root}: the saved credential could not be read ({ex.GetType().Name}); not connecting");
            return false;
        }
        if (credential is null)
        {
            log.Line($"shares: {folder} is {Words(before)}; no credential saved for {root}, so Windows' own sign-in is used");
            return false;
        }
        log.Line($"shares: {folder} is {Words(before)}; connecting {root} as {credential.UserName}");
        ShareConnectResult result;
        try { result = network.Connect(root, credential); }
        catch (Exception ex) { result = new ShareConnectResult(false, -1, ex.GetType().Name); }
        log.Line($"shares: {root}: {(result.Connected ? "connected" : "not connected")} ({result.Code}: {result.Message})");
        return result.Connected;
    }

    public static string Words(ShareState state) => state switch
    {
        ShareState.Reachable => "connected",
        ShareState.Offline => "not connected",
        _ => "not answering",
    };
}
