using System.Reflection;
using System.Text.RegularExpressions;
using Couch.Shell.Host;

namespace Couch.Tests.Shell;

/// <summary>
/// The consistency rules of the shell (CLAUDE.md: "every screen uses the shared design system,
/// no one-off values"), checked on the source so a one-off value fails the build's tests rather
/// than waiting for someone to notice it on the TV.
/// </summary>
public sealed class ConsistencyTests
{
    /// <summary>The screens: pages, the host, the keyboard, the quick menu and the desk's settings window. The design system and the gallery define the values.</summary>
    private static IEnumerable<(string Path, string[] Lines)> ScreenSources()
    {
        string shell = Path.Combine(Repo.Root, "src", "Couch.Shell");
        foreach (var folder in new[] { "Pages", "Host", "Controls", "QuickMenu", "Desk" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(shell, folder), "*.*", SearchOption.AllDirectories))
            {
                if (!file.EndsWith(".cs", StringComparison.Ordinal) && !file.EndsWith(".axaml", StringComparison.Ordinal)) continue;
                yield return (Path.GetRelativePath(shell, file), File.ReadAllLines(file));
            }
        }
    }

    /// <summary>Lines that break a rule, with comments left out ("// ..." and XML doc lines).</summary>
    private static List<string> Offences(Regex rule, Func<string, bool>? allowFile = null)
    {
        var found = new List<string>();
        foreach (var (path, lines) in ScreenSources())
        {
            if (allowFile?.Invoke(path) == true) continue;
            for (int i = 0; i < lines.Length; i++)
            {
                string code = lines[i];
                int comment = code.IndexOf("//", StringComparison.Ordinal);
                if (comment >= 0 && !code[..comment].Contains("\"", StringComparison.Ordinal)) code = code[..comment];
                if (rule.IsMatch(code)) found.Add($"{path}:{i + 1}: {lines[i].Trim()}");
            }
        }
        return found;
    }

    [Fact]
    public void Screens_have_no_literal_colours()
    {
        // #RRGGBB / #AARRGGBB, Color.FromRgb/FromArgb/Parse, Colors.Red: colours come from DesignResources.
        var rule = new Regex(@"""#[0-9A-Fa-f]{6,8}""|Color\.(FromRgb|FromArgb|FromUInt32|Parse)\(|\bColors\.[A-Z][a-z]+");
        Assert.Empty(Offences(rule));
    }

    [Fact]
    public void Screens_have_no_literal_font_sizes_weights_or_families()
    {
        // Type comes from the type classes (caption ... display); never a number or a font name on a screen.
        var rule = new Regex(@"FontSize\s*=\s*""?\d|FontWeight\s*=\s*""?(FontWeight\.)?[A-Z]|FontFamily\s*=");
        Assert.Empty(Offences(rule));
    }

    [Fact]
    public void Screens_have_no_literal_lengths()
    {
        // Margins, paddings, sizes, gaps and corners come from the tokens (T.Space, T.Size, T.SafeArea...).
        // Zero is not a value; capture windows (offscreen screenshots) size themselves from the reference screen.
        var rule = new Regex(@"(Margin|Padding|Width|Height|Spacing|ItemSpacing|LineSpacing|RowSpacing|ColumnSpacing|CornerRadius)\s*=\s*(new\s+\w+\()?\s*-?[1-9]\d*(\.\d+)?\s*[,;)}]"
                             + @"|new Thickness\(\s*-?[1-9]|new CornerRadius\(\s*[1-9]|new GridLength\(\s*[1-9]");
        Assert.Empty(Offences(rule));
    }

    [Fact]
    public void Text_uses_the_type_classes_and_never_goes_below_the_floor()
    {
        // The smallest step is Caption / Label (24 design px, 48 at 4K); a screen never makes its own size.
        Assert.Equal(Couch.Core.Design.DesignTokens.Type.Floor, Couch.Core.Design.DesignTokens.Type.All.Min(s => s.Size));
        var classes = new Regex(@"""(caption|label|body|subtitle|title|headline|display)( |"")");
        var unknown = new Regex(@"Classes\.Add\(""(?<c>[a-z-]+)""\)");
        string[] known = ["caption", "label", "body", "subtitle", "title", "headline", "display", "secondary", "tertiary",
            "primary", "wide", "action", "shifted", "selected", "focus-preview", "solid",
            "dimmed", // a game you own that is not installed (Controls.axaml, Material.NotInstalledArt)
            "icon", // an icon-only square button (Controls.axaml, Now playing's controls)
            "tab", // a chip as a tab: the selected fill, no check (Controls.axaml, the player's options)
            "still", // looks change at once: the player's panel, drawn into the video (Theme.axaml)
            "feature", // Watch's Up next cards, two across (visual upgrade 5)
            "poster", // a store cover with the name in its art: the typed one only on focus (visual upgrade 2)
            "shelf", // Watch's small poster with nothing typed over its art (MediaControls.axaml)
            "words", // ... unless it has no art to carry the name
            "compact", // a notice without its medallion, beside something it must not outgrow (MediaControls.axaml, search)
            "inline", // a slider row with its bar between title and value, for a list of levels (Controls.axaml, the quick menu's speakers)
            "destructive", // a row that ends something: its icon in the error colour (Controls.axaml, the quick menu)
            "hero", "hero-buttons", "banner", "round", // the pills under a page's name: the main one filled in paper, as wide as their words, one that holds an icon (Floor.axaml)
            "hero-area", // a player's parts: the main pill gives up its paper while another of them has focus (Floor.axaml, Music)
            "bare", // a level that stands free on the page: no box until it has focus (Floor.axaml, Music's seek bar)
            "small", // a pill in a line of a list, a view chip's height and type (Floor.axaml, Find)
            "shelf-name", // a floor shelf's name over its covers (Floor.axaml)
            "progress", // a cover with a bar for how far it got (Floor.axaml)
            "view", "name", // a chip that filters or picks a view, and one in a line of names (Floor.axaml)
            "held", "chosen", // the player's cards: a value being changed, the choice in use (Controls.axaml, PlayerCard)
            "typed", // the text field as large words on the page, with no box (Floor.axaml, Search)
            "numeric"]; // tabular figures for numbers that count in place (Theme.axaml)
        var found = new List<string>();
        foreach (var (path, lines) in ScreenSources())
            for (int i = 0; i < lines.Length; i++)
                foreach (Match m in unknown.Matches(lines[i]))
                    if (!known.Contains(m.Groups["c"].Value)) found.Add($"{path}:{i + 1}: class \"{m.Groups["c"].Value}\" is not in the design system");
        Assert.Empty(found);
        Assert.Matches(classes, "\"caption tertiary\"");
    }

    [Fact]
    public void Page_titles_use_the_one_page_header()
    {
        // A page's name is set in Title only through PageParts.PageHeader, so every header sits and
        // reads the same. The few big words that are not a page header are listed here on purpose.
        string[] allowed =
        [
            Path.Combine("Host", "PageParts.cs"),               // the header itself
            Path.Combine("Pages", "Setup", "SetupPage.cs"),      // a setup step's question beside the step list
            Path.Combine("Pages", "Media", "PlayerOverlayView.cs"), // what is playing, over the video
            Path.Combine("Controls", "Keyboard", "KeyboardPage.cs"), // what is being typed, above the keyboard
            Path.Combine("QuickMenu", "QuickMenuPanel.cs"),      // the game's name in the side panel
            Path.Combine("Pages", "Profiles", "WhoIsWatchingPage.cs"), // the question centred over the profiles, as the keyboard's
            Path.Combine("Pages", "Profiles", "PinPage.cs"),     // the question centred over the PIN pad, as the keyboard's
            Path.Combine("Pages", "Settings", "PhoneRemoteSheet.cs"), // the pairing code's digits beside the QR code
            Path.Combine("Pages", "Music", "MusicPage.cs"),      // the song's name beside its album, a step down at Larger text
        ];
        var rule = new Regex(@"""title""");
        Assert.Empty(Offences(rule, path => allowed.Contains(path)));
    }

    [Fact]
    public void Every_route_constant_is_registered_and_has_a_name_people_read()
    {
        var routes = new ShellRoutes();
        PageRegistrations.AddAll(routes);
        var names = typeof(ShellRoutes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();
        Assert.NotEmpty(names);
        foreach (var route in names)
        {
            Assert.True(routes.Has(route), $"route '{route}' has a constant but no page");
            string display = ShellRoutes.DisplayName(route);
            Assert.NotEqual(route, display);
            Assert.True(char.IsUpper(display[0]), $"'{display}' should start with a capital (sentence case)");
        }
    }

    [Fact]
    public void The_same_thing_has_the_same_words_everywhere()
    {
        // The two spaces are Games and Watch on every tab, menu and row title; Watch holds the
        // films and shows, which the settings group still names in full (sentence case, no "&").
        Assert.Equal("Watch", ShellRoutes.DisplayName(ShellRoutes.Media));
        Assert.Equal("Games", ShellRoutes.DisplayName(ShellRoutes.Games));
        Assert.Equal(["Home", "Games", "Watch", "Music", "Search", "Settings"], ShellRoutes.Tabs.Select(ShellRoutes.DisplayName));
        string group = Couch.Core.Settings.SettingsCatalog.GroupLabel(Couch.Core.Settings.SettingGroup.Watching);
        Assert.Equal("Watching", group);
        Assert.DoesNotContain("&", group);
        Assert.EndsWith("to Watch", Couch.Shell.Pages.Home.HomeViewModel.NewInWatch);
        Assert.EndsWith("to Games", Couch.Shell.Pages.Home.HomeViewModel.NewInGames);
    }

    [Fact]
    public void Screens_say_the_display_name_never_the_working_name()
    {
        // The app is called Maru on screen (Couch.Core.Brand.AppName); "Couch" stays in code,
        // namespaces, paths, log lines and "couch mode" (the mode, not the name).
        Assert.Equal("Maru", Couch.Core.Brand.AppName);
        var literal = new Regex(@"""(?<s>[^""]*)""");
        var brand = new Regex(@"(?<![A-Za-z.]|\\)Couch(?![.A-Za-z]|\\| mode)");
        var log = new Regex(@"\.Line\(|\.Warn\(|Log\.|\blog\(|Information\(|Console\.|_log\b");
        var found = new List<string>();
        foreach (var (path, lines) in ScreenSources())
            for (int i = 0; i < lines.Length; i++)
            {
                string code = lines[i].Trim();
                if (code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith("<!--", StringComparison.Ordinal) || log.IsMatch(code)) continue;
                foreach (Match m in literal.Matches(code))
                    if (brand.IsMatch(m.Groups["s"].Value) && !m.Groups["s"].Value.Contains("Couch.", StringComparison.Ordinal))
                        found.Add($"{path}:{i + 1}: {code}");
            }
        Assert.Empty(found);
    }

    [Fact]
    public void Back_is_handled_by_the_frame_for_every_page()
    {
        // B is never a page's own job: the frame pops any page (and plays Back), so every route
        // has the same back behaviour. Pages that take B first (settings rows, the player, the
        // keyboard) hand it on when they have nothing to close.
        var stack = new PageStack<string>();
        foreach (var route in new[] { ShellRoutes.Home, ShellRoutes.Settings, ShellRoutes.ApiKeys }) stack.Push(route);
        Assert.True(stack.Back());
        Assert.Equal(ShellRoutes.Settings, stack.Current);
        Assert.True(stack.Back());
        Assert.False(stack.Back()); // home stays
        Assert.Equal(ShellRoutes.Home, stack.Current);
    }
}
