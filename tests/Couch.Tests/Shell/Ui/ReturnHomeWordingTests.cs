using System.Text.RegularExpressions;
using Couch.Core.Settings;
using Couch.Shell.Design.Controls;
using Couch.Shell.Host;

namespace Couch.Tests.Shell.Ui;

/// <summary>
/// rc.12 (the owner): on the couch, leaving is "Return home" (the TV goes back to its home screen).
/// After it, Home's hint bar still said "B Desk" on the TV. Every couch-facing word for leaving
/// says Return home: hints, menu rows, questions, buttons, toasts, notices and setting texts.
/// The desk's own windows (the tray's Desk mode) and log lines keep their words.
/// </summary>
public class ReturnHomeWordingTests
{
    // String literals ("..." and $"...") on a line, comments left out.
    private static readonly Regex Literal = new(@"\$?""(?:[^""\\]|\\.)*""", RegexOptions.Compiled);
    // A log line starts with its area ("shell: ...", "watchdog: ..."): not shown to anyone.
    private static readonly Regex LogLine = new(@"^\$?""[a-z][a-z ]*: ", RegexOptions.Compiled);
    private static readonly Regex OldWords = new(@"(?i)\b(back to the desk|go to the desk|going back to the desk|back to your desk|desk to go back to)\b", RegexOptions.Compiled);

    private static IEnumerable<(string Where, string Text)> CouchFacingLiterals()
    {
        string root = Repo.Root;
        var folders = new[] { Path.Combine("src", "Couch.Shell"), Path.Combine("src", "Couch.Core", "Settings"), Path.Combine("src", "Couch.Core", "Remote"), Path.Combine("src", "Couch.Core", "Support"), Path.Combine("src", "Couch.Core", "Power") };
        foreach (var folder in folders)
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
        {
            // The desk's settings window and the desk tests run at the desk, where "desk" is the right word.
            string rel = Path.GetRelativePath(root, file);
            if (rel.Contains(Path.DirectorySeparatorChar + "Desk" + Path.DirectorySeparatorChar) || rel.Contains("DeskTest")) continue;
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = lines[i].TrimStart();
                if (code.StartsWith("//", StringComparison.Ordinal)) continue;
                // Log lines are for the logs, not the TV.
                if (Regex.IsMatch(code, @"\b(_?log|Log)\.(Line|Warn|Error)\(")) continue;
                foreach (Match m in Literal.Matches(lines[i]))
                    if (!LogLine.IsMatch(m.Value)) yield return ($"{rel}:{i + 1}", m.Value);
            }
        }
    }

    [Fact]
    public void No_couch_facing_text_says_back_to_the_desk()
    {
        var found = CouchFacingLiterals().Where(l => OldWords.IsMatch(l.Text)).Select(l => $"{l.Where}: {l.Text}").ToList();
        Assert.Empty(found);
    }

    [Fact]
    public void No_hint_label_says_Desk()
    {
        // Hints are built as new(HintButton.X, "Label") or new ButtonHint(HintButton.X, "Label").
        var hint = new Regex(@"HintButton\.\w+\s*,\s*(\$?""(?:[^""\\]|\\.)*"")");
        string root = Repo.Root;
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src", "Couch.Shell"), "*.cs", SearchOption.AllDirectories))
        {
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
                foreach (Match m in hint.Matches(lines[i]))
                    if (Regex.IsMatch(m.Groups[1].Value, @"(?i)\bdesk\b")) found.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {m.Value}");
        }
        Assert.Empty(found);
    }

    [Fact]
    public void Home_hint_bar_says_Return_home_for_B() => Headless.Run(() =>
    {
        var frame = new NavigationFrame();
        frame.Push(new Avalonia.Controls.Border { Child = new Avalonia.Controls.Button { Content = "Home" } });
        var hints = frame.CurrentHints(canSearch: true, onFirstPage: true);
        Assert.Contains(new ButtonHint(HintButton.B, "Exit to desktop"), hints);
        Assert.DoesNotContain(hints, h => h.Label.Contains("Return home", StringComparison.OrdinalIgnoreCase));
    });

    [Fact]
    public void Settings_shown_on_the_TV_say_return_home()
    {
        foreach (var d in SettingsCatalog.All)
        {
            Assert.DoesNotMatch(OldWords, d.Help);
            Assert.DoesNotMatch(OldWords, d.Label);
        }
    }
}
