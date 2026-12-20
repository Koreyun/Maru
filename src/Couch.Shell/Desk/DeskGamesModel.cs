using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Couch.Core.Logging;
using Couch.Library.Artwork;
using Couch.Library.Games;
using Couch.Shell.Pages.Games;
using Serilog;

namespace Couch.Shell.Desk;

/// <summary>
/// The desk window's "Your games" section without Avalonia:
/// every game in the library, and for the one chosen its name, pictures (the online choices or a
/// file on this PC), the program it starts and its arguments, each saved as the person's edit
/// (game_overrides) with Reset to automatic; Add a game (a program, a name, arguments: a game
/// "Added by you", whose art the online details then fetch) and Remove, for those games only.
/// Everything goes through <see cref="GameLibraryState"/>, which logs before and after.
/// </summary>
public sealed class DeskGamesModel
{
    private readonly GameLibraryState _state;
    private readonly IArtworkChoices? _online;
    private readonly Func<Game, ArtworkKind, string, CancellationToken, Task<string?>>? _keep;
    private readonly Func<Game, CancellationToken, Task<Game>>? _enrich;
    private readonly Func<string, bool> _fileExists;
    private readonly ILogger _log;

    public const string SectionKey = "your-games";
    public const string SectionTitle = "Your games";
    public const string SectionHelp = "Rename a game, change its pictures or the program it starts, or add one by hand. Your changes win over the stores and online details.";

    public const string AddTitle = "Add a game";
    public const string ResetLabel = "Reset to automatic", RemoveLabel = "Remove from the library", SaveLabel = "Save";

    /// <param name="online">The online sources' choices (the same as the shell's scan uses); null offers files only.</param>
    /// <param name="keep">Turns a chosen online picture into a local file; null keeps the address as it is.</param>
    /// <param name="enrich">Fetches a newly added game's art and details (P2's enricher); null adds it as it is.</param>
    public DeskGamesModel(GameLibraryState state, IArtworkChoices? online = null,
        Func<Game, ArtworkKind, string, CancellationToken, Task<string?>>? keep = null,
        Func<Game, CancellationToken, Task<Game>>? enrich = null, Func<string, bool>? fileExists = null, ILogger? log = null, bool synchronous = false)
    {
        _state = state;
        _online = online;
        _keep = keep;
        _enrich = enrich;
        _fileExists = fileExists ?? File.Exists;
        _log = log ?? Serilog.Core.Logger.None;
        _synchronous = synchronous;
    }

    private readonly bool _synchronous;

    public GameLibraryState State => _state;

    /// <summary>Every game, hidden ones too, by name.</summary>
    public IReadOnlyList<Game> Games => [.. _state.Games.OrderBy(g => g.Name, GameQueries.NameOrder)];

    /// <summary>The game chosen in the list, or null.</summary>
    public Game? Selected => SelectedId is { } id ? _state.Find(id) : null;

    public string? SelectedId { get; private set; }

    /// <summary>The pictures of the chosen game (the TV's Edit game model, so both offer the same).</summary>
    public EditGameModel? Art { get; private set; }

    /// <summary>What the last action did, or why it was refused.</summary>
    public string Status { get; private set; } = "";

    public bool LastFailed { get; private set; }

    public event Action? Changed;

    public void Select(string? id)
    {
        SelectedId = id is not null && _state.Find(id) is not null ? id : null;
        Art = SelectedId is { } s ? new EditGameModel(_state, s, _online, _keep, _log) { Synchronous = _synchronous } : null;
        Changed?.Invoke();
    }

    /// <summary>A line under the game's name: where it came from and whether it was changed.</summary>
    public static string Describe(Game g) =>
        GameText.Store(g.Store) + (g.Edits is not null ? " · changed by you" : "") + (g.IsHidden ? " · hidden" : "");

    public bool IsEdited => Selected?.Edits is not null;

    public bool CanRemove => Selected?.Store == GameStore.Manual;

    /// <summary>The program the chosen game starts with, as the box shows it (empty when the store starts it by link).</summary>
    public string Program => Selected?.Launch.Executable ?? "";

    public string Arguments => Selected?.Launch.Arguments ?? "";

    /// <summary>The store starts this game by link: arguments apply only once a program is set.</summary>
    public bool StartsByLink => Selected is { } g && g.Launch.Executable is null && g.Launch.Uri is not null;

    /// <summary>
    /// Saves the name, program and arguments as the person's edits. A value equal to what the
    /// store says is no edit (left automatic); an empty name or program goes back to automatic.
    /// </summary>
    public bool SaveDetails(string name, string program, string arguments)
    {
        if (Selected is not { } game) return Fail("Choose a game first.");
        program = (program ?? "").Trim().Trim('"');
        // The program it already has is not looked for again: a game whose drive is unplugged can still be renamed.
        bool same = string.Equals(program, game.Launch.Executable, StringComparison.OrdinalIgnoreCase);
        if (program.Length > 0 && !same && Problem(program) is { } why) return Fail(why);
        var automatic = Automatic(game);
        var edits = _state.EditsOf(game.Id) ?? GameOverride.None;
        string? newName = string.IsNullOrWhiteSpace(name) || name.Trim() == automatic.Name ? null : name.Trim();
        string? newExe = program.Length == 0 || string.Equals(program, automatic.Launch.Executable, StringComparison.OrdinalIgnoreCase) ? null : program;
        string args = (arguments ?? "").Trim();
        string? newArgs = args == (automatic.Launch.Executable is null && newExe is null ? "" : automatic.Launch.Arguments) ? null : args;
        edits = edits with { Name = newName, Executable = newExe, Arguments = newArgs, WorkingDirectory = null };
        if (!_state.SaveEdits(game.Id, edits)) return Fail($"{game.Name} could not be saved. The log says why.");
        Select(game.Id);
        return Done("Saved. The TV shows it the next time it opens the game.");
    }

    /// <summary>A picture file on this PC for one kind (the desk's file picker).</summary>
    public bool SetPictureFile(ArtworkKind kind, string path)
    {
        if (Selected is not { } game) return Fail("Choose a game first.");
        if (!_fileExists(path) || !ChosenArtwork.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            return Fail("Pick a picture file (JPG, PNG or WebP).");
        var edits = _state.EditsOf(game.Id) ?? GameOverride.None;
        edits = kind switch
        {
            ArtworkKind.Cover => edits with { Cover = path },
            ArtworkKind.Hero => edits with { Hero = path },
            _ => edits with { Logo = path },
        };
        if (!_state.SaveEdits(game.Id, edits)) return Fail("The picture could not be saved.");
        Select(game.Id);
        return Done($"{EditGameModel.KindName(kind)} changed.");
    }

    /// <summary>One of the online choices (or the game's folder) for a kind.</summary>
    public async Task<bool> ChoosePictureAsync(ArtworkKind kind, ArtOption option)
    {
        if (Art is null || Selected is not { } game) return Fail("Choose a game first.");
        if (await Art.ChooseAsync(kind, option).ConfigureAwait(true) == false) return Fail("That picture could not be fetched. Try another.");
        if (SelectedId == game.Id) Select(game.Id);
        return Done($"{EditGameModel.KindName(kind)} changed.");
    }

    public bool Reset()
    {
        if (Selected is not { } game) return Fail("Choose a game first.");
        if (!_state.ResetEdits(game.Id)) return Fail("Could not reset this game.");
        Select(game.Id);
        return Done($"{Selected?.Name ?? game.Name} is back to automatic.");
    }

    /// <summary>Adds a game by hand: its program, a name (the program's when empty) and arguments; then its art is fetched.</summary>
    public async Task<bool> AddAsync(string name, string program, string arguments, CancellationToken cancel = default)
    {
        program = (program ?? "").Trim().Trim('"');
        if (program.Length == 0) return Fail("Choose the program that starts the game.");
        if (Problem(program) is { } why) return Fail(why);
        var game = ManualGames.Make(name, program, arguments, _state.UtcNow);
        if (!_state.AddManual(game)) return Fail($"{game.Name} could not be added. The log says why.");
        Select(game.Id);
        if (_enrich is not null)
        {
            try
            {
                var found = await _enrich(game, cancel).ConfigureAwait(true);
                // Removed while its pictures were looked for: saving what was found would bring it back.
                if (_state.Find(game.Id) is null) return true;
                if (!found.Artwork.IsEmpty || !found.Info.IsEmpty) _state.AddManual(found);
                if (SelectedId == game.Id) Select(game.Id); // another game chosen meanwhile stays chosen
                _log.Line($"settings window: {game.Name}: online details {(found.Artwork.IsEmpty ? "found no pictures" : "found pictures")}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.Warn($"settings window: online details for {game.Name} failed: {ex.Message}");
            }
        }
        return Done($"{game.Name} added. It is in the library on the TV now.");
    }

    public bool Remove()
    {
        if (Selected is not { } game) return Fail("Choose a game first.");
        if (game.Store != GameStore.Manual) return Fail($"Only games you added can be removed. Hide {game.Name} on the TV instead.");
        if (!_state.RemoveManual(game.Id)) return Fail($"{game.Name} could not be removed.");
        Select(null);
        return Done($"{game.Name} removed.");
    }

    /// <summary>Why a program path cannot be used, or null.</summary>
    public string? Problem(string program)
    {
        if (!program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return "Choose a program (an .exe file).";
        if (!Path.IsPathFullyQualified(program)) return "Choose the program with Browse, so its whole path is known.";
        if (!_fileExists(program)) return "That program is not on this PC.";
        return null;
    }

    /// <summary>The game as the stores said, before any edit (for "is this an edit at all").</summary>
    private Game Automatic(Game g) => _state.FindAutomatic(g.Id) ?? g;

    private bool Fail(string why)
    {
        Status = why;
        LastFailed = true;
        Changed?.Invoke();
        return false;
    }

    private bool Done(string what)
    {
        Status = what;
        LastFailed = false;
        Changed?.Invoke();
        return true;
    }
}
