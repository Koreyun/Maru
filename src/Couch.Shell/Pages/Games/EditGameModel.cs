using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Logging;
using Couch.Library.Artwork;
using Couch.Library.Games;
using Couch.Library.Import;
using Serilog;

namespace Couch.Shell.Pages.Games;

/// <summary>One picture Edit game offers: where it is (a local file or an online address) and where it came from, in words.</summary>
public sealed record ArtOption(string Source, string From, bool InUse);

/// <summary>One program Change launch file offers: its path, its file name, the sub-folder it is in (null at the top of the game's folder) and whether it is the one chosen.</summary>
public sealed record LaunchFileOption(string Path, string Name, string? Folder, bool InUse);

/// <summary>
/// Edit game without Avalonia: the game's name and its cover,
/// background (hero) and logo, chosen from the picture in use, the pictures in the game's own
/// folder and every one the online sources have (P2's <see cref="IArtworkChoices"/>), and Reset to
/// automatic. Shared by the TV's Edit game page and the desk's Games section. Every change is
/// saved as the person's edit (game_overrides) through <see cref="GameLibraryState"/>, which logs
/// what was there before.
/// </summary>
public sealed class EditGameModel
{
    private readonly GameLibraryState _state;
    private readonly IArtworkChoices? _online;
    private readonly Func<Game, ArtworkKind, string, CancellationToken, Task<string?>> _keep;
    private readonly ILogger _log;
    private readonly Dictionary<ArtworkKind, IReadOnlyList<ArtOption>> _found = [];

    /// <param name="online">The online sources' choices (GameScanFactory.Choices in the shell); null offers the game's folder only.</param>
    /// <param name="keep">Turns a chosen picture into a local file (ChosenArtwork.KeepAsync); null keeps the source as it is.</param>
    public EditGameModel(GameLibraryState state, string gameId, IArtworkChoices? online,
        Func<Game, ArtworkKind, string, CancellationToken, Task<string?>>? keep = null, ILogger? log = null)
    {
        _state = state;
        GameId = gameId;
        _online = online;
        _keep = keep ?? ((_, _, s, _) => Task.FromResult<string?>(s));
        _log = log ?? Serilog.Core.Logger.None;
    }

    /// <summary>The words for the three kinds of picture, as the pages show them.</summary>
    public static string KindName(ArtworkKind kind) => kind switch
    {
        ArtworkKind.Cover => "Cover",
        ArtworkKind.Hero => "Background",
        ArtworkKind.Logo => "Logo",
        _ => "Icon",
    };

    /// <summary>The kinds Edit game offers, in order.</summary>
    public static readonly IReadOnlyList<ArtworkKind> Kinds = [ArtworkKind.Cover, ArtworkKind.Hero, ArtworkKind.Logo];

    public const string InUseText = "In use", FolderText = "In the game's folder";

    public string GameId { get; }

    /// <summary>Read the game's folder on the calling thread (screenshots and tests, where the page must be whole at once).</summary>
    public bool Synchronous { get; init; }

    public Game? Game => _state.Find(GameId);

    /// <summary>The game has edits (Reset to automatic is offered).</summary>
    public bool IsEdited => _state.EditsOf(GameId) is not null;

    /// <summary>The picture of <paramref name="kind"/> in use now, or null.</summary>
    public static string? Current(Game g, ArtworkKind kind) => kind switch
    {
        ArtworkKind.Cover => g.Artwork.Cover,
        ArtworkKind.Hero => g.Artwork.Hero,
        ArtworkKind.Logo => g.Artwork.Logo,
        _ => g.Artwork.Icon,
    };

    /// <summary>What was found for a kind (null until <see cref="FindAsync"/> ran for it).</summary>
    public IReadOnlyList<ArtOption>? Found(ArtworkKind kind) => _found.GetValueOrDefault(kind);

    /// <summary>The online sources could not be asked for the last kind (no network, no keys): the page says so.</summary>
    public bool OnlineMissing { get; private set; }

    /// <summary>
    /// Every picture for <paramref name="kind"/>: the one in use first, then the game's folder,
    /// then the online sources in their order (the Steam store, SteamGridDB, IGDB); each once.
    /// </summary>
    public async Task<IReadOnlyList<ArtOption>> FindAsync(ArtworkKind kind, CancellationToken cancel = default)
    {
        if (Game is not { } game) return [];
        var list = new List<ArtOption>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string source, string from, bool inUse)
        {
            if (seen.Add(source)) list.Add(new ArtOption(source, from, inUse));
        }
        if (Current(game, kind) is { Length: > 0 } now) Add(now, InUseText, true);
        var inFolder = Synchronous ? ChosenArtwork.InGameFolder(game) : await Task.Run(() => ChosenArtwork.InGameFolder(game), cancel).ConfigureAwait(true);
        foreach (var file in inFolder) Add(file, FolderText, false);
        OnlineMissing = _online is null;
        if (_online is not null)
        {
            try
            {
                foreach (var c in await _online.FindAllAsync(game, kind, cancel).ConfigureAwait(true)) Add(c.Url, c.Source, false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                OnlineMissing = true;
                _log.Warn($"edit game: {game.Name}: the online pictures could not be listed: {ex.Message}");
            }
        }
        _found[kind] = list;
        _log.Line($"edit game: {game.Name}: {list.Count} {KindName(kind).ToLowerInvariant()} picture(s) to choose from");
        return list;
    }

    /// <summary>
    /// The person chose a picture: kept as a local file and saved as the game's edit for that
    /// kind. False (nothing changed) when it could not be fetched; null when another was chosen for
    /// that kind, or the game was reset, while it was fetched: the later choice stands.
    /// </summary>
    public async Task<bool?> ChooseAsync(ArtworkKind kind, ArtOption option, CancellationToken cancel = default)
    {
        if (Game is not { } game) return false;
        if (option.InUse) return true;
        int ticket = _choices[kind] = _choices.GetValueOrDefault(kind) + 1;
        string? local;
        try { local = await _keep(game, kind, option.Source, cancel).ConfigureAwait(true); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Warn($"edit game: {game.Name}: the {KindName(kind).ToLowerInvariant()} from {option.From} could not be kept: {ex.Message}");
            local = null;
        }
        if (_choices[kind] != ticket) return null;
        if (local is null) return false;
        var edits = _state.EditsOf(GameId) ?? GameOverride.None;
        edits = kind switch
        {
            ArtworkKind.Cover => edits with { Cover = local },
            ArtworkKind.Hero => edits with { Hero = local },
            ArtworkKind.Logo => edits with { Logo = local },
            _ => edits,
        };
        if (!_state.SaveEdits(GameId, edits)) return false;
        _found.Clear(); // "In use" moved
        return true;
    }

    private readonly Dictionary<ArtworkKind, int> _choices = [];

    /// <summary>A new name; empty goes back to the store's name.</summary>
    public bool Rename(string name)
    {
        var edits = (_state.EditsOf(GameId) ?? GameOverride.None) with { Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim() };
        // The store's own name typed back is no edit at all.
        if (edits.Name is not null && _state.EditsOf(GameId)?.Name is null && string.Equals(edits.Name, Game?.Name, StringComparison.Ordinal)) return true;
        return _state.SaveEdits(GameId, edits);
    }

    /// <summary>Reset to automatic: the stores and the online details decide again.</summary>
    public bool Reset()
    {
        _found.Clear();
        foreach (var kind in _choices.Keys.ToList()) _choices[kind]++; // a picture still being fetched is not wanted any more
        return _state.ResetEdits(GameId);
    }

    // ---- Change launch file ----

    /// <summary>
    /// The folder Change launch file looks in: the game's own folder as the stores gave it (so a
    /// chosen program never moves it), or the automatic program's folder when there is none.
    /// </summary>
    public static string? LaunchFolder(Game automatic) =>
        automatic.InstallDirectory is { Length: > 0 } dir ? dir
        : automatic.Launch.Executable is { Length: > 0 } exe ? Path.GetDirectoryName(exe) : null;

    /// <summary>
    /// Change launch file is offered: the library keeps edits, the game starts through a program
    /// (not a store's link, unless a program was already chosen for it) and has a folder to look in.
    /// </summary>
    public static bool CanChangeLaunchFile(GameLibraryState state, Game game)
    {
        if (!state.CanEdit) return false;
        var automatic = state.FindAutomatic(game.Id) ?? game;
        return (automatic.Launch.Executable is not null || state.EditsOf(game.Id)?.Normalized().Executable is not null)
            && LaunchFolder(automatic) is not null;
    }

    /// <summary>A program was chosen by hand (Use automatic choice puts the stores' back).</summary>
    public bool LaunchFileChosen => _state.EditsOf(GameId)?.Normalized().Executable is not null;

    /// <summary>The file name of the program the stores (or the folder scan) start the game with; null when a store starts it by link.</summary>
    public string? AutomaticLaunchName => _state.FindAutomatic(GameId)?.Launch.Executable is { } exe ? Path.GetFileName(exe) : null;

    /// <summary>
    /// Every other program in the game's folder (<see cref="FolderImporter.LaunchCandidates"/>,
    /// best first; the automatic one is left out, as it has its own row), with the chosen one
    /// marked and listed even when it is somewhere else. The folder is read off the calling
    /// thread unless <see cref="Synchronous"/>; nothing in it is started or changed.
    /// </summary>
    public async Task<IReadOnlyList<LaunchFileOption>> LaunchFilesAsync(ILibraryFiles? files = null, CancellationToken cancel = default)
    {
        if (Game is not { } game) return [];
        var automatic = _state.FindAutomatic(GameId) ?? game;
        if (LaunchFolder(automatic) is not { } folder) return [];
        string? chosen = _state.EditsOf(GameId)?.Normalized().Executable;
        string? auto = automatic.Launch.Executable;
        var disk = files ?? new PhysicalLibraryFiles();
        IReadOnlyList<string> found;
        try
        {
            found = Synchronous ? FolderImporter.LaunchCandidates(disk, folder)
                : await Task.Run(() => FolderImporter.LaunchCandidates(disk, folder), cancel).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Warn($"launch file: {game.Name}: {folder} could not be read: {ex.Message}");
            found = [];
        }
        var paths = found.ToList();
        if (chosen is not null && !paths.Any(p => SamePath(p, chosen))) paths.Insert(0, chosen);
        var list = new List<LaunchFileOption>();
        foreach (var p in paths)
        {
            if (auto is not null && SamePath(p, auto)) continue;
            list.Add(new LaunchFileOption(p, Path.GetFileName(p), SubFolder(folder, p), chosen is not null && SamePath(p, chosen)));
        }
        _log.Line($"launch file: {game.Name}: {list.Count} other program(s) in {folder}; automatic {auto ?? automatic.Launch.Uri ?? "none"}; chosen {chosen ?? "none"}");
        return list;
    }

    /// <summary>
    /// Starts the game with <paramref name="path"/> from now on, saved as the person's edit, so
    /// every scan keeps it; the automatic program itself is no edit at all. The program starts
    /// in its own folder; the game's other edits stay.
    /// </summary>
    public bool ChooseLaunchFile(string path)
    {
        if (Game is null || string.IsNullOrWhiteSpace(path)) return false;
        var automatic = _state.FindAutomatic(GameId);
        string? exe = automatic?.Launch.Executable is { } auto && SamePath(auto, path) ? null : path.Trim();
        var edits = (_state.EditsOf(GameId) ?? GameOverride.None) with { Executable = exe, WorkingDirectory = null };
        return _state.SaveEdits(GameId, edits);
    }

    /// <summary>Use automatic choice: the stores (or the folder scan) pick the program again; the game's other edits stay.</summary>
    public bool UseAutomaticLaunchFile()
    {
        if (Game is null) return false;
        var edits = (_state.EditsOf(GameId) ?? GameOverride.None) with { Executable = null, WorkingDirectory = null };
        return _state.SaveEdits(GameId, edits);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.Replace('/', '\\').TrimEnd('\\'), b.Replace('/', '\\').TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static string? SubFolder(string folder, string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (dir is null) return null;
        string root = folder.Replace('/', '\\').TrimEnd('\\') + "\\";
        string d = dir.Replace('/', '\\').TrimEnd('\\') + "\\";
        if (string.Equals(d, root, StringComparison.OrdinalIgnoreCase)) return null;
        return d.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? d[root.Length..].TrimEnd('\\') : dir;
    }

    // ---- the shell's keeper ----

    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(Couch.Core.Brand.AppName + "/" + (typeof(EditGameModel).Assembly.GetName().Version?.ToString(3) ?? "0"));
        return http;
    });

    /// <summary>Keeps chosen pictures under the data folder's artwork\&lt;game&gt; (ArtworkCache's folder), downloading online ones.</summary>
    public static Func<Game, ArtworkKind, string, CancellationToken, Task<string?>> Keeper(string artworkDirectory)
    {
        var keeper = new ChosenArtwork(Http.Value, artworkDirectory);
        return (g, k, s, c) => keeper.KeepAsync(g, k, s, c);
    }

    /// <summary>The shared web client for showing online choices before one is kept.</summary>
    public static HttpClient PreviewHttp => Http.Value;
}
