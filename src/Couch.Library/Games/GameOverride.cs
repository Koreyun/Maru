namespace Couch.Library.Games;

/// <summary>
/// What the person changed on a game by hand (docs/PARITY-PLAYNITE-KODI.md, P4, Playnite's
/// "Edit"): its name, its cover, hero and logo, and the program it starts with its arguments and
/// working folder. Each field is null when it is left to the stores and the online details; a
/// field that is set always wins over them. Kept in library.db's game_overrides side table and
/// applied when the library is read (<see cref="ApplyTo"/>), so a scan, the online details and an
/// older Maru all leave it alone; "Reset to automatic" removes the row.
/// </summary>
public sealed record GameOverride
{
    public static readonly GameOverride None = new();

    public string? Name { get; init; }
    public string? Cover { get; init; }
    public string? Hero { get; init; }
    public string? Logo { get; init; }

    /// <summary>The program to start instead of the store's way (a URI or the found .exe).</summary>
    public string? Executable { get; init; }

    /// <summary>Arguments for the program (the edited one, or the store's own .exe). A store that starts by URI ignores them.</summary>
    public string? Arguments { get; init; }

    /// <summary>The folder the program starts in; null = the program's own folder.</summary>
    public string? WorkingDirectory { get; init; }

    public bool IsEmpty => Name is null && Cover is null && Hero is null && Logo is null
        && Executable is null && Arguments is null && WorkingDirectory is null;

    /// <summary>Changes how the game starts (any of the program, arguments or working folder is set).</summary>
    public bool ChangesLaunch => Executable is not null || Arguments is not null || WorkingDirectory is not null;

    /// <summary>The same edits with blank text read as "not set", so an emptied box means "automatic" again.</summary>
    public GameOverride Normalized() => new()
    {
        Name = Blank(Name), Cover = Blank(Cover), Hero = Blank(Hero), Logo = Blank(Logo),
        Executable = Blank(Executable), Arguments = Arguments is null ? null : Arguments.Trim(), WorkingDirectory = Blank(WorkingDirectory),
    };

    /// <summary>
    /// The game as the screens show it: <paramref name="raw"/> (what the stores and the online
    /// details gave) with every edit put over it, and <see cref="Game.Edits"/> set. A new program
    /// also becomes the game's main executable, and its folder the one exit tracking watches when
    /// the program is not inside the game's own folder.
    /// </summary>
    public Game ApplyTo(Game raw)
    {
        var o = Normalized();
        if (o.IsEmpty) return raw with { Edits = null };
        var game = raw with
        {
            Name = o.Name ?? raw.Name,
            Artwork = raw.Artwork with { Cover = o.Cover ?? raw.Artwork.Cover, Hero = o.Hero ?? raw.Artwork.Hero, Logo = o.Logo ?? raw.Artwork.Logo },
            Edits = o,
        };
        if (o.Executable is { } exe)
        {
            string? folder = Path.GetDirectoryName(exe);
            bool inside = raw.InstallDirectory is { Length: > 0 } dir && IsUnder(exe, dir);
            game = game with
            {
                Executable = exe,
                InstallDirectory = inside ? raw.InstallDirectory : folder,
                Launch = new LaunchTarget(Executable: exe,
                    Arguments: o.Arguments ?? (raw.Launch.Executable is not null ? raw.Launch.Arguments : ""),
                    WorkingDirectory: o.WorkingDirectory ?? folder),
            };
        }
        else if (raw.Launch.Executable is not null && (o.Arguments is not null || o.WorkingDirectory is not null))
        {
            game = game with { Launch = raw.Launch with { Arguments = o.Arguments ?? raw.Launch.Arguments, WorkingDirectory = o.WorkingDirectory ?? raw.Launch.WorkingDirectory } };
        }
        return game;
    }

    /// <summary>
    /// The other way: a game read with these edits applied, changed and saved by someone who does
    /// not know about them (the online details, an import), back to what the stores said, so the
    /// edits never leak into the scanned columns. Fields the edits do not touch keep the change.
    /// </summary>
    public Game Unapply(Game edited, Game raw)
    {
        var o = Normalized();
        var game = edited with
        {
            Name = o.Name is null ? edited.Name : raw.Name,
            Artwork = edited.Artwork with
            {
                Cover = o.Cover is null ? edited.Artwork.Cover : raw.Artwork.Cover,
                Hero = o.Hero is null ? edited.Artwork.Hero : raw.Artwork.Hero,
                Logo = o.Logo is null ? edited.Artwork.Logo : raw.Artwork.Logo,
            },
            Edits = null,
        };
        if (o.ChangesLaunch) game = game with { Launch = raw.Launch, Executable = raw.Executable, InstallDirectory = raw.InstallDirectory };
        return game;
    }

    /// <summary>One line for the log: which fields are set (never the values of none).</summary>
    public override string ToString()
    {
        var o = Normalized();
        var parts = new List<string>();
        if (o.Name is not null) parts.Add($"name \"{o.Name}\"");
        if (o.Cover is not null) parts.Add("cover");
        if (o.Hero is not null) parts.Add("hero");
        if (o.Logo is not null) parts.Add("logo");
        if (o.Executable is not null) parts.Add($"program {o.Executable}");
        if (o.Arguments is not null) parts.Add($"arguments \"{o.Arguments}\"");
        if (o.WorkingDirectory is not null) parts.Add($"starts in {o.WorkingDirectory}");
        return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static bool IsUnder(string path, string folder)
    {
        string f = folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return path.Replace('/', '\\').StartsWith(f.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Games the person added by hand (the desk's Games section: Add a game), stored as
/// <see cref="GameStore.Manual"/> ("Added by you"). No store lists them, so no scan ever marks
/// them not installed; only the person removes them.
/// </summary>
public static class ManualGames
{
    /// <summary>
    /// A new game for <paramref name="executable"/>. Its id comes from the program's path, so
    /// adding the same program again updates that game rather than making a second.
    /// </summary>
    public static Game Make(string name, string executable, string arguments, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(executable)) throw new ArgumentException("a game needs a program to start", nameof(executable));
        string exe = Path.GetFullPath(executable.Trim());
        string title = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(exe) : name.Trim();
        string folder = Path.GetDirectoryName(exe) ?? "";
        string storeId = exe.ToLowerInvariant();
        return new Game
        {
            Id = Game.MakeId(GameStore.Manual, storeId),
            Store = GameStore.Manual,
            StoreId = storeId,
            Name = title,
            InstallDirectory = folder.Length > 0 ? folder : null,
            Executable = exe,
            Launch = new LaunchTarget(Executable: exe, Arguments: (arguments ?? "").Trim(), WorkingDirectory: folder.Length > 0 ? folder : null),
            AddedUtc = nowUtc,
        };
    }
}
