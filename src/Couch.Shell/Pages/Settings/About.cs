using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;
using Couch.Shell.Pages.Games;
using T = Couch.Core.Design.DesignTokens;

namespace Couch.Shell.Pages.Settings;

/// <summary>One part of the About screen: a heading and its paragraphs.</summary>
public sealed record AboutSection(string Title, string Summary, IReadOnlyList<string> Paragraphs);

/// <summary>
/// What the About screen says: version, licence, the attribution the data sources ask for, the
/// projects Couch learned from, the font, and the third-party packages (from
/// THIRD-PARTY-NOTICES.md shipped next to the program, else a built-in list of package names).
/// </summary>
public static class AboutInfo
{
    /// <summary>TMDB's required notice, word for word (TMDB's terms of use, attribution). Text only: no TMDB logo is shipped.</summary>
    public const string TmdbNotice = "This product uses the TMDB API but is not endorsed or certified by TMDB.";

    /// <summary>IMDb's required notice, word for word (its terms for the non-commercial datasets).</summary>
    public const string ImdbNotice = "Information courtesy of IMDb (https://www.imdb.com). Used with permission.";

    /// <summary>Package names, for when THIRD-PARTY-NOTICES.md is not found.</summary>
    public static readonly IReadOnlyList<string> Packages =
    [
        "Avalonia (MIT)", "Avalonia.Fonts.Inter (MIT; the Inter font itself is OFL-1.1)",
        "Microsoft.Data.Sqlite and SQLitePCLRaw (MIT; SQLite is public domain)", "Microsoft.Extensions.Configuration (MIT)",
        "System.Security.Cryptography.ProtectedData (MIT)", "Microsoft.Windows.CsWin32 (MIT)", "Serilog and Serilog.Sinks.File (Apache-2.0)",
        "Velopack (MIT)", "libmpv, when installed (LGPL-2.1-or-later / GPL)",
    ];

    public static string Version()
    {
        var asm = typeof(AboutInfo).Assembly;
        string? v = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        // The SDK appends "+<commit>"; the screen shows the version people recognise.
        return (v?.Split('+')[0]) ?? asm.GetName().Version?.ToString(3) ?? "unknown";
    }

    public const string NoticeFile = "THIRD-PARTY-NOTICES.md";

    /// <summary>The About part that lists every shipped component and its licence.</summary>
    public const string LicencesTitle = "Licences";

    /// <summary>
    /// THIRD-PARTY-NOTICES.md next to the program (the installer puts it there), or in a folder
    /// above it (a build in the repository), as one line per shipped component:
    /// "Avalonia 12.1.6 · MIT". Null when there is no such file.
    /// </summary>
    public static IReadOnlyList<string>? ReadNotice(string? folder = null)
    {
        for (var dir = new DirectoryInfo(folder ?? AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, NoticeFile);
            if (!File.Exists(path)) continue;
            try { return ParseNotice(File.ReadAllText(path)); }
            catch (IOException) { return null; }
        }
        return null;
    }

    /// <summary>
    /// The notice file's format: a "# " heading per section, a "## " heading per component, then
    /// "- Key: value" fields. Only the section of things shipped with Couch is listed; the
    /// services and the projects ported from have their own parts of the About screen.
    /// </summary>
    public static IReadOnlyList<string> ParseNotice(string text)
    {
        var lines = new List<string>();
        string section = "";
        string? name = null, version = null, licence = null;
        void Flush()
        {
            if (name is not null && section.StartsWith("Programs and libraries", StringComparison.OrdinalIgnoreCase))
                lines.Add(name + (version is null ? "" : " " + version) + (licence is null ? "" : " · " + licence));
            name = version = licence = null;
        }
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("## ", StringComparison.Ordinal)) { Flush(); name = line[3..].Trim(); }
            else if (line.StartsWith("# ", StringComparison.Ordinal)) { Flush(); section = line[2..].Trim(); }
            else if (name is not null && line.StartsWith("- Version:", StringComparison.Ordinal)) version = line[10..].Trim();
            else if (name is not null && line.StartsWith("- Licence:", StringComparison.Ordinal)) licence = line[10..].Trim();
        }
        Flush();
        return lines;
    }

    /// <summary>
    /// Which online lookups have a key on this PC (the key store, then a developer's
    /// user-secrets): only whether one is set, never the key.
    /// </summary>
    public static Func<string, bool> KeysOnThisPc()
    {
        try
        {
            var keys = Couch.Core.Secrets.ApiKeySources.Build(ApiKeyAccess.Store(), ApiKeyAccess.UserSecrets());
            return name => !string.IsNullOrWhiteSpace(keys[name]);
        }
        catch (Exception) { return _ => false; }
    }

    /// <summary>
    /// Every part of the About screen. The Privacy part is the shared statement (setup says the
    /// same, Couch.Core.Support.PrivacyStatement) and each online lookup with whether it is in use,
    /// from <paramref name="settings"/> and <paramref name="hasKey"/> (defaults: none in use but the Steam store).
    /// </summary>
    public static IReadOnlyList<AboutSection> Sections(string version, IReadOnlyList<string>? notice,
        Couch.Core.Settings.CouchSettings? settings = null, Func<string, bool>? hasKey = null)
    {
        var privacy = Couch.Core.Support.PrivacyStatement.AboutPart(settings ?? new Couch.Core.Settings.CouchSettings(), hasKey ?? (_ => false));
        return Sections(version, notice, new AboutSection(Couch.Core.Support.PrivacyStatement.Title, privacy.Summary, privacy.Paragraphs));
    }

    private static IReadOnlyList<AboutSection> Sections(string version, IReadOnlyList<string>? notice, AboutSection privacy) =>
    [
        new(Couch.Core.Brand.AppName, "Version " + version,
        [
            $"{Couch.Core.Brand.AppName} {version}. One app that turns a gaming PC into a console on the living-room TV.",
            $"The name: {Couch.Core.Brand.AppNameHangul} (maru) is the wooden-floored hall at the heart of a Korean hanok, where the family gathers.",
            $"Free and open source. {Couch.Core.Support.PrivacyStatement.Lines[1]}",
        ]),
        privacy,
        // The controller's buttons, from the one list the gallery and the docs also show.
        new("Controls", "What each button does", [.. Couch.Shell.Input.ControllerMap.All.Select(l =>
            l.Exceptions.Length == 0 ? $"{l.Button}: {l.Everywhere}." : $"{l.Button}: {l.Everywhere}. {l.Exceptions}.")]),
        new("Licence", "GPL-3.0-or-later",
        [
            $"{Couch.Core.Brand.AppName} is free software: you can redistribute it and change it under the terms of the GNU General Public License, version 3 or (at your option) any later version.",
            $"It comes with no warranty. The full licence is in the LICENSE file that comes with {Couch.Core.Brand.AppName}.",
        ]),
        new("Data and artwork", "6 sources",
        [
            TmdbNotice,
            "Film and show details and images come from TMDB (themoviedb.org) when a TMDB key is set.",
            "Film and show scores: " + ImdbNotice,
            "Game details and images come from the Steam store (store.steampowered.com). Steam and the Steam logo are trademarks of Valve Corporation; images belong to the games' publishers.",
            "Extra artwork can come from SteamGridDB (steamgriddb.com), made by its community, and from IGDB (igdb.com), provided through Twitch, when you add their keys.",
            "Music, its names and covers come from Spotify when you sign in. Spotify is a trademark of Spotify AB.",
        ]),
        new("Thanks", "Playnite and Kodi",
        [
            $"{Couch.Core.Brand.AppName} learned from Playnite (playnite.link, MIT licence, © Josef Němec): how stores keep their libraries on disk and how game sessions end.",
            $"{Couch.Core.Brand.AppName} ports logic from Kodi (kodi.tv, GPL-2.0-or-later, © Team Kodi): file name matching, resume points and watched rules.",
            "No code was copied from either; THIRD-PARTY-NOTICES.md names what was learned from each.",
        ]),
        new("Fonts", "Wanted Sans and Inter, OFL-1.1",
        [
            "Wanted Sans by the Wanted Sans Project Authors (github.com/wanteddev/wanted-sans): every word on Maru's screens.",
            "Inter by Rasmus Andersson (rsms.me/inter): subtitles and the loading screen.",
            "Both are used under the SIL Open Font License, version 1.1.",
            $"The loading screen draws the Hangul {Couch.Core.Brand.AppNameHangul} in Malgun Gothic, the Korean font that comes with Windows; it is not part of {Couch.Core.Brand.AppName}.",
        ]),
        new(LicencesTitle, $"{(notice ?? Packages).Count} components",
        [
            $"{Couch.Core.Brand.AppName} is built with these, each under its own licence:",
            .. notice ?? Packages,
            $"The full licence texts come with {Couch.Core.Brand.AppName}, beside its programs: LICENSE.txt (GPL-3.0), THIRD-PARTY-NOTICES.md (every component, with the MIT, BSD, Apache-2.0 and OFL texts) and the licenses folder (the notices of the .NET runtime and of Skia and HarfBuzz).",
        ]),
    ];
}

/// <summary>
/// The About screen (route "about", from Settings): the parts on the left; moving onto one
/// shows its text on the right, as the settings screen shows a group.
/// </summary>
public sealed class AboutPage : UserControl, Couch.Shell.Host.IInkFoot
{
    private readonly StackPanel _text = new() { Spacing = T.Space.M, Margin = new Thickness(T.Space.L, 0) };
    private readonly List<CouchListRow> _rows = [];

    public AboutPage() : this(AboutInfo.Sections(AboutInfo.Version(), AboutInfo.ReadNotice())) { }

    /// <summary>With this PC's settings and keys, so the Privacy part says which lookups are in use.</summary>
    public AboutPage(Couch.Core.Settings.CouchSettings settings, Func<string, bool> hasKey)
        : this(AboutInfo.Sections(AboutInfo.Version(), AboutInfo.ReadNotice(), settings, hasKey)) { }

    public AboutPage(IReadOnlyList<AboutSection> sections)
    {
        Sections = sections;
        var list = new StackPanel { Spacing = T.Space.S };
        foreach (var s in sections)
        {
            var row = new CouchListRow { Title = s.Title, Value = s.Summary };
            row.GotFocus += (_, _) => Show(s, row);
            _rows.Add(row);
            list.Children.Add(row);
        }
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions($"{T.Size.SideColumnWidth},{T.Space.Xxxl},*") };
        body.Children.Add(list);
        var right = Ui.Scroller(_text, horizontal: false);
        right.MaxWidth = T.Size.TopShelfTextWidth;
        right.HorizontalAlignment = HorizontalAlignment.Left;
        // Long parts (Controls, Privacy) run past the bottom: the end fades and a paragraph the
        // viewport would slice is hidden until the right stick scrolls it in, as in Settings.
        Design.ScrollEdgeFade.Attach(right);
        AboutText = right;
        Grid.SetColumn(right, 2);
        body.Children.Add(right);

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = T.Space.Xl, Margin = ScreenCanvas.Resource<Thickness>("SafeMarginAboveHints") };
        layout.Children.Add(Ui.PageHeader($"About {Couch.Core.Brand.AppName}", Tagline));
        Grid.SetRow(body, 1);
        layout.Children.Add(body);
        Content = ScreenCanvas.Wrap(layout);
        Ui.KeepFocusInView(this);
        if (sections.Count > 0) Show(sections[0], _rows[0]);
    }

    /// <summary>Under the title: what Maru is (the version is the first row's value, so it is not repeated here).</summary>
    public const string Tagline = "A console on the living-room TV, made from your gaming PC.";

    public IReadOnlyList<AboutSection> Sections { get; }

    public CouchListRow Row(int index) => _rows[index];

    /// <summary>The part's text on the right, in its own viewport (tests).</summary>
    public ScrollViewer AboutText { get; }

    public void Show(AboutSection section, CouchListRow row)
    {
        foreach (var r in _rows) r.Classes.Set("selected", ReferenceEquals(r, row));
        _text.Children.Clear();
        // The app's own section opens with the wordmark (Design/Controls/Wordmark).
        if (Sections.Count > 0 && ReferenceEquals(section, Sections[0]))
            _text.Children.Add(new Couch.Shell.Design.Controls.Wordmark { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, T.Space.L) });
        _text.Children.Add(PageParts.RowTitle(section.Title));
        foreach (var p in section.Paragraphs)
        {
            var t = Ui.Text(p, "body secondary");
            t.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            _text.Children.Add(t);
        }
    }
}
