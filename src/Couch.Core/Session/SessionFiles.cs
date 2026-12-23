namespace Couch.Core.Session;

/// <summary>
/// The session's working files, with the prototype's names, inside one folder: Couch's data
/// folder for real runs, or its dry-run subfolder, so a dry run never touches a real run's state.
/// </summary>
public sealed class SessionFiles(string directory)
{
    public string Directory { get; } = directory;
    public string State => Path.Combine(Directory, "state.json");
    public string DeskSnapshot => Path.Combine(Directory, "desk-snapshot.bin");
    public string TvSnapshot => Path.Combine(Directory, "tv-snapshot.bin");
    public string TvSnapshotBoot => Path.Combine(Directory, "tv-snapshot.bin.boot");
    public string DeskLayout => Path.Combine(Directory, "desk-layout.cfg");
    public string TvOnlyLayout => Path.Combine(Directory, "tv-only.cfg");
    public string CouchLayout => Path.Combine(Directory, "couch-layout.cfg");
    public string Windows => Path.Combine(Directory, "windows.txt");

    /// <summary>Where the desktop's icons were before couch mode (IconKeeper).</summary>
    public string Icons => Path.Combine(Directory, "icons.json");

    /// <summary>The TVs somebody has answered "Can you see this?" on, one ID per line (PictureCheck).</summary>
    public string TvsSeen => Path.Combine(Directory, "tvs-seen.txt");
    public string AudioMarker => Path.Combine(Directory, "audio.changed");
    public string SplashMarker => Path.Combine(Directory, "splash.on");
    public string SplashShown => Path.Combine(Directory, "splash.shown");

    /// <summary>The game a loading screen is for: its wording, its frosted art file and its logo file, one per line.</summary>
    public string SplashArt => Path.Combine(Directory, "splash.art");
    public string CurtainRun => Path.Combine(Directory, "curtain.run");
    public string CurtainLog => Path.Combine(Directory, "curtain.log");
    public string TvAddress => Path.Combine(Directory, "tv-address.txt");

    /// <summary>
    /// The TV's own mode while a film has switched its refresh rate (RefreshRateSwitcher): written
    /// before the switch, removed once the rate is back, so a crash in between is put right.
    /// </summary>
    public string RefreshRate => Path.Combine(Directory, "refresh-rate.json");

    /// <summary>
    /// How the TV and the sound were before a title's own picture and sound changed them
    /// (Couch.Core.Profiles.TitleProfileSwitcher): written before the change, removed once all is back.
    /// </summary>
    public string TitleProfile => Path.Combine(Directory, "title-profile.json");
}
