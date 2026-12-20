using System.Globalization;
using System.Linq;
using Couch.Core.Logging;
using Couch.Core.Secrets;
using Serilog;

namespace Couch.Shell.Desk;

/// <summary>
/// The desk window's "Steam library" section without Avalonia: the
/// Steam Web API key and, optionally, the Steam ID whose games are listed. With the key, the
/// Steam games you own that are not installed show on the Games space, ready to install. Both
/// are kept in keys.dat (encrypted for this Windows user, like every key), never in
/// settings.json; the key is only ever shown masked and never logged.
/// </summary>
public sealed class DeskSteamModel(IApiKeys keys, ILogger? log = null)
{
    private readonly ILogger _log = log ?? Serilog.Core.Logger.None;

    public const string SectionKey = "steam-library";
    public const string SectionTitle = "Steam library";
    public const string SectionHelp = "With your Steam Web API key, the Steam games you own that are not installed show on the Games space, ready to install. The key is kept encrypted on this PC.";
    public const string KeyLabel = "Steam Web API key", KeyHelp = "From Steam's own Web API key page, signed in to your account.";
    public const string IdLabel = "Steam ID", IdHelp = "Whose games to list: the long number on your profile. Empty: the account signed in to Steam on this PC.";
    public const string SaveLabel = "Save", ClearLabel = "Clear";

    public string Status { get; private set; } = "";

    public bool HasKey => keys.Get(ApiKeyNames.SteamWebApi) is not null;

    /// <summary>The key as the window shows it: dots and its last four characters, or "Not set".</summary>
    public string KeyMasked => ApiKeySources.Mask(keys.Get(ApiKeyNames.SteamWebApi));

    public string SteamId => keys.Get(ApiKeyNames.SteamId) ?? "";

    public bool SaveKey(string text)
    {
        text = text.Trim();
        if (text.Length == 0) { Status = "Type the key first."; return false; }
        if (text.Any(char.IsWhiteSpace) || !text.All(char.IsAsciiLetterOrDigit)) { Status = "A Steam key is letters and numbers, with no spaces."; return false; }
        if (!TrySet(ApiKeyNames.SteamWebApi, text)) return false;
        _log.Line($"settings window: {ApiKeyNames.SteamWebApi} saved in the key store");
        Status = "Saved. Your Steam games that are not installed appear on the Games space after the next look.";
        return true;
    }

    public bool SaveId(string text)
    {
        text = text.Trim();
        if (text.Length > 0 && (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= Couch.Library.Import.SteamLocalConfig.SteamId64Base))
        {
            Status = "A Steam ID is the long number on your profile, 17 digits.";
            return false;
        }
        if (!TrySet(ApiKeyNames.SteamId, text.Length == 0 ? null : text)) return false;
        _log.Line($"settings window: {ApiKeyNames.SteamId} {(text.Length == 0 ? "cleared (the account signed in to Steam is used)" : "saved in the key store")}");
        Status = text.Length == 0 ? "The account signed in to Steam on this PC is used." : "Saved.";
        return true;
    }

    public void ClearKey()
    {
        if (!TrySet(ApiKeyNames.SteamWebApi, null)) return;
        _log.Line($"settings window: {ApiKeyNames.SteamWebApi} removed from the key store");
        Status = "Cleared. Only Steam games that were installed before show as not installed.";
    }

    /// <summary>
    /// keys.dat could not be written (held by another program, disk full, encryption refused):
    /// said in the section and logged. It used to escape the click and close the settings window.
    /// </summary>
    private bool TrySet(string name, string? value)
    {
        try
        {
            keys.Set(name, value);
            return true;
        }
        catch (System.Exception ex) when (ex is System.IO.IOException or System.UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            _log.Warn($"settings window: {name} could not be saved in the key store: {ex.Message}");
            Status = "Could not save it just now. Try again in a moment.";
            return false;
        }
    }
}
