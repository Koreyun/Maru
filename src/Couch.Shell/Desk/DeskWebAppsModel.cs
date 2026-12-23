using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Couch.Core.IO;
using Couch.Core.Logging;
using Couch.Core.WebApps;
using Serilog;

namespace Couch.Shell.Desk;

/// <summary>
/// The desk window's "Web apps" section without Avalonia: every web
/// app (Maru's own and the person's), whether each is on Home's Apps row, its picture (the site's
/// own icon, fetched from the site when asked; a picture file on this PC; or its letter), and Add
/// a web app (a name and an https address; the site's icon is fetched as it is added) and Remove
/// for the person's own. Saved in webapps.json (Core WebAppList); every change is logged.
/// </summary>
public sealed class DeskWebAppsModel
{
    private readonly WebAppList _list;
    private readonly IFileSystem _files;
    private readonly string _dataDirectory;
    private readonly Func<WebApp, Task<string?>>? _fetchIcon;
    private readonly ILogger _log;

    public const string SectionKey = "web-apps";
    public const string SectionTitle = "Web apps";
    public const string SectionHelp = "Sites that open full screen in Microsoft Edge from the Apps row on Home. Each keeps its own sign-in. Hold View and Start for the menu, which starts with the way back.";

    public const string AddTitle = "Add a web app";
    public const string AddHelp = "A site's name and its address. It must start with https://. Its icon is taken from the site.";
    public const string ListTitle = "Your web apps";
    public const string ListHelp = "Choose an app to show or hide it on Home and to change its picture.";
    public const string AddLabel = "Add", RemoveLabel = "Remove", OnHomeLabel = "On Home", SaveLabel = "Save";
    public const string FetchIconLabel = "Get the site's icon", ChooseFileLabel = "Choose a picture…", UseLetterLabel = "Use its letter";

    /// <param name="fetchIcon">Fetches the site's icon (Couch.Library SiteIcons) into the icons folder; null offers files and letters only.</param>
    public DeskWebAppsModel(WebAppList list, IFileSystem files, string dataDirectory, Func<WebApp, Task<string?>>? fetchIcon = null, ILogger? log = null)
    {
        _list = list;
        _files = files;
        _dataDirectory = dataDirectory;
        _fetchIcon = fetchIcon;
        _log = log ?? Serilog.Core.Logger.None;
        SelectedId = Apps.FirstOrDefault()?.Id;
    }

    /// <summary>Every app, in the list's order (Maru's own first).</summary>
    public IReadOnlyList<WebApp> Apps => _list.Load();

    public string? SelectedId { get; private set; }

    public WebApp? Selected => SelectedId is { } id ? _list.Find(id) : null;

    /// <summary>What the last action did, or why it was refused.</summary>
    public string Status { get; private set; } = "";

    public bool CanFetchIcons => _fetchIcon is not null;

    public void Select(string id)
    {
        if (_list.Find(id) is null) return;
        SelectedId = id;
        Status = "";
    }

    /// <summary>One app's line under its name in the list: where it opens, and whether it is on Home.</summary>
    public static string Describe(WebApp app)
    {
        string host = Uri.TryCreate(app.Url, UriKind.Absolute, out var u) ? u.Host : app.Url;
        if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host[4..];
        return $"{host} · {(app.BuiltIn ? "Built in" : "Added by you")} · {(app.OnHome ? "On Home" : "Not on Home")}";
    }

    /// <summary>Adds a web app; its site's icon is fetched as it is added (the letter when the site has none). False, with why in Status, when refused.</summary>
    public async Task<bool> AddAsync(string name, string url)
    {
        var apps = Apps;
        string address = WebAppRules.NormalizeUrl(url);
        if (WebAppRules.Validate(name, address, apps) is { } why)
        {
            Status = why;
            _log.Line($"webapps: not added (\"{name}\", {address}): {why}");
            return false;
        }
        var app = new WebApp { Id = WebAppRules.MakeId(name, apps), Name = name.Trim(), Url = address };
        if (!Save([.. apps, app], $"added {app.Name} ({app.Id}, {app.Url})")) return false;
        SelectedId = app.Id;
        Status = $"{app.Name} is on Home.";
        if (_fetchIcon is not null)
        {
            Status = $"{app.Name} is on Home. Getting its icon from the site…";
            await FetchIconAsync(app.Id);
        }
        return true;
    }

    /// <summary>Shows or hides an app on Home's Apps row.</summary>
    public bool SetOnHome(string id, bool onHome)
    {
        var apps = Apps;
        if (apps.FirstOrDefault(a => a.Id == id) is not { } app || app.OnHome == onHome) return false;
        if (!Save(apps.Select(a => a.Id == id ? a with { OnHome = onHome } : a), $"{app.Name} {(onHome ? "shown on" : "hidden from")} Home")) return false;
        Status = onHome ? $"{app.Name} is on Home." : $"{app.Name} is no longer on Home.";
        return true;
    }

    /// <summary>Changes the name and address of one of the person's own apps.</summary>
    public bool SaveDetails(string id, string name, string url)
    {
        var apps = Apps;
        if (apps.FirstOrDefault(a => a.Id == id) is not { BuiltIn: false } app) return false;
        string address = WebAppRules.NormalizeUrl(url);
        if (WebAppRules.Validate(name, address, apps, exceptId: id) is { } why)
        {
            Status = why;
            return false;
        }
        if (!Save(apps.Select(a => a.Id == id ? a with { Name = name.Trim(), Url = address } : a), $"{app.Name} is now \"{name.Trim()}\" at {address}")) return false;
        Status = "Saved.";
        return true;
    }

    /// <summary>Removes one of the person's own apps (Maru's own can only be hidden). Its sign-in folder is left as it is.</summary>
    public bool Remove(string id)
    {
        var apps = Apps;
        if (apps.FirstOrDefault(a => a.Id == id) is not { } app) return false;
        if (app.BuiltIn)
        {
            Status = $"{app.Name} comes with {Couch.Core.Brand.AppName}: hide it from Home instead.";
            return false;
        }
        if (!Save(apps.Where(a => a.Id != id), $"removed {app.Name} ({app.Id}); its profile folder is kept")) return false;
        SelectedId = Apps.FirstOrDefault()?.Id;
        Status = $"{app.Name} was removed.";
        return true;
    }

    /// <summary>Asks the site for its icon (the person asked); the letter stays when there is none.</summary>
    public async Task<bool> FetchIconAsync(string id)
    {
        if (_fetchIcon is null || _list.Find(id) is not { } app) return false;
        string? file;
        try { file = await _fetchIcon(app); }
        catch (Exception ex)
        {
            _log.Warn($"webapps: {app.Name}'s icon could not be fetched: {ex.Message}");
            file = null;
        }
        if (_list.Find(id) is null) return false; // removed while the site was asked
        if (file is null)
        {
            Status = $"{app.Name}'s site has no icon to use, so its tile shows its letter.";
            return false;
        }
        if (!SetIcon(id, file, "the site's own icon")) return false;
        Status = $"{app.Name} now shows its site's icon.";
        return true;
    }

    /// <summary>Uses a picture file on this PC (copied into Maru's icons folder, so moving the file later changes nothing).</summary>
    public bool UseIconFile(string id, string path)
    {
        if (_list.Find(id) is not { } app) return false;
        byte[] bytes;
        try { bytes = _files.ReadAllBytes(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = "That picture could not be read.";
            _log.Warn($"webapps: {path} could not be read for {app.Name}'s icon: {ex.Message}");
            return false;
        }
        if (bytes.Length > Couch.Library.WebApps.SiteIcons.MaxBytes || Couch.Library.WebApps.SiteIcons.PictureKind(bytes) is not { } ext)
        {
            Status = "Choose a PNG, JPEG or ICO picture under 1 MB.";
            return false;
        }
        string file = WebAppRules.IconFile(_dataDirectory, id, ext, bytes);
        try
        {
            _files.CreateDirectory(Path.GetDirectoryName(file)!);
            _files.WriteAllBytes(file, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = "Not saved: " + ex.Message;
            return false;
        }
        if (!SetIcon(id, file, "a picture chosen on this PC")) return false;
        Status = $"{app.Name} now shows the picture you chose.";
        return true;
    }

    /// <summary>Back to the letter.</summary>
    public bool UseLetter(string id)
    {
        if (_list.Find(id) is not { IconFile: not null } app) return false;
        if (!SetIcon(id, null, "its letter")) return false;
        Status = $"{app.Name} shows its letter.";
        return true;
    }

    private bool SetIcon(string id, string? file, string what)
    {
        var apps = Apps;
        string? old = apps.FirstOrDefault(a => a.Id == id)?.IconFile;
        if (!Save(apps.Select(a => a.Id == id ? a with { IconFile = file, UseLetter = file is null } : a), $"{id}'s picture is {what}{(file is null ? "" : " (" + file + ")")}")) return false;
        // Each picture has a file of its own (WebAppRules.IconFile): the one it replaced goes, when it is Maru's copy.
        if (old is not null && !string.Equals(old, file, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetDirectoryName(old), WebAppRules.IconsFolder(_dataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try { _files.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.Line($"webapps: the old picture {old} could not be removed: {ex.Message}"); }
        }
        return true;
    }

    private bool Save(IEnumerable<WebApp> apps, string what)
    {
        var list = apps.ToList();
        try
        {
            _list.ThrowIfLastLoadHeld(); // before the count's own load, which would hide a held read the list came from
            int before = _list.Load().Count;
            _list.Save(list);
            _log.Line($"webapps: {what}; before {before} apps, after {list.Count} ({WebAppList.FileName})");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = "Not saved: " + ex.Message;
            _log.Warn($"webapps: not saved ({what}): {ex.Message}");
            return false;
        }
    }
}
