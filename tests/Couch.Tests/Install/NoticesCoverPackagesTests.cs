using System.Text.Json;
using System.Text.RegularExpressions;

namespace Couch.Tests.Install;

/// <summary>
/// THIRD-PARTY-NOTICES.md names every package Maru is built from, at the version restored, with
/// the full text of its licence (A-20). A package added or upgraded without a notice fails here.
/// </summary>
public partial class NoticesCoverPackagesTests
{
    private sealed record Notice(string Heading, string Section, string? Version, IReadOnlyList<string> Packages, string? Licence);

    private static List<Notice> Notices(string text)
    {
        var list = new List<Notice>();
        string section = "";
        string? heading = null, version = null, licence = null;
        List<string> packages = [];
        void Flush()
        {
            if (heading is not null) list.Add(new Notice(heading, section, version, packages, licence));
            heading = version = licence = null;
            packages = [];
        }
        bool inCode = false;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.TrimEnd();
            if (line.StartsWith("```", StringComparison.Ordinal)) { inCode = !inCode; continue; }
            if (inCode) continue;
            if (line.StartsWith("## ", StringComparison.Ordinal)) { Flush(); heading = line[3..].Trim(); }
            else if (line.StartsWith("# ", StringComparison.Ordinal)) { Flush(); section = line[2..].Trim(); }
            else if (heading is not null && line.StartsWith("- Version:", StringComparison.Ordinal)) version = line[10..].Trim();
            else if (heading is not null && line.StartsWith("- Licence:", StringComparison.Ordinal)) licence = line[10..].Trim();
            else if (heading is not null && line.StartsWith("- Packages:", StringComparison.Ordinal))
                packages = [.. line[11..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];
        }
        Flush();
        return list;
    }

    private static string NoticeText() => File.ReadAllText(Path.Combine(Repo.Root, "THIRD-PARTY-NOTICES.md"));

    /// <summary>Every NuGet package restored for the src projects (Maru.exe, maru-agent.exe and the libraries they are made of), direct and transitive.</summary>
    private static SortedDictionary<string, SortedSet<string>> Restored()
    {
        var found = new SortedDictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        var src = Path.Combine(Repo.Root, "src");
        var projects = Directory.GetFiles(src, "*.csproj", SearchOption.AllDirectories);
        Assert.NotEmpty(projects);
        foreach (var csproj in projects)
        {
            string assets = Path.Combine(Path.GetDirectoryName(csproj)!, "obj", "project.assets.json");
            Assert.True(File.Exists(assets), $"{assets} is missing; restore the solution first");
            using var doc = JsonDocument.Parse(File.ReadAllText(assets));
            foreach (var lib in doc.RootElement.GetProperty("libraries").EnumerateObject())
            {
                if (lib.Value.GetProperty("type").GetString() != "package") continue;
                var parts = lib.Name.Split('/');
                if (!found.TryGetValue(parts[0], out var versions)) found[parts[0]] = versions = [];
                versions.Add(parts[1]);
            }
        }
        return found;
    }

    [Fact]
    public void Every_restored_package_has_a_notice_with_its_version()
    {
        var notices = Notices(NoticeText());
        var problems = new List<string>();
        var restored = Restored();
        Assert.Contains("Avalonia", restored.Keys);
        Assert.Contains("Velopack", restored.Keys);
        foreach (var (package, versions) in restored)
        {
            var notice = notices.FirstOrDefault(n =>
                n.Packages.Contains(package, StringComparer.OrdinalIgnoreCase)
                || (n.Packages.Count == 0 && n.Heading.Equals(package, StringComparison.OrdinalIgnoreCase)));
            if (notice is null) { problems.Add($"{package} {string.Join(", ", versions)}: no '## {package}' heading and no '- Packages:' line names it"); continue; }
            foreach (var v in versions)
                if (notice.Version is null || !notice.Version.Contains(v, StringComparison.Ordinal))
                    problems.Add($"{package} {v}: '## {notice.Heading}' says Version '{notice.Version ?? "(none)"}'");
        }
        Assert.True(problems.Count == 0, "THIRD-PARTY-NOTICES.md is out of date:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void Every_listed_package_is_still_used()
    {
        var restored = Restored();
        var stale = Notices(NoticeText()).SelectMany(n => n.Packages).Where(p => !restored.ContainsKey(p)).ToList();
        Assert.True(stale.Count == 0, "THIRD-PARTY-NOTICES.md names packages no project restores: " + string.Join(", ", stale));
    }

    [Fact]
    public void The_shipped_components_carry_the_full_text_of_each_licence_not_a_link()
    {
        string text = NoticeText();
        var shipped = Notices(text).Where(n => n.Section.StartsWith("Programs and libraries", StringComparison.Ordinal)).ToList();
        Assert.True(shipped.Count >= 15);
        // Each licence id used by a shipped component, and a line only its full text contains.
        var proof = new Dictionary<string, string>
        {
            ["MIT"] = "Permission is hereby granted, free of charge, to any person obtaining a copy",
            ["BSD-3-Clause"] = "Neither the name of the copyright holder nor the names of its contributors",
            ["Apache-2.0"] = "END OF TERMS AND CONDITIONS",
            ["OFL-1.1"] = "SIL OPEN FONT LICENSE Version 1.1 - 26 February 2007",
            ["MIT-Modern-Variant"] = "THE COPYRIGHT HOLDER SPECIFICALLY DISCLAIMS ANY WARRANTIES",
            ["blessing"] = "May you do good and not evil.",
        };
        foreach (var n in shipped)
        {
            Assert.False(string.IsNullOrWhiteSpace(n.Licence), n.Heading + " has no Licence");
            foreach (var id in proof.Keys.Where(id => Regex.IsMatch(n.Licence!, $@"(^|[\s(;,]){Regex.Escape(id)}($|[\s);,])")))
                Assert.True(text.Contains(proof[id], StringComparison.Ordinal), $"{n.Heading} is {id}, but its full text is not in the file");
        }
        Assert.DoesNotContain("text is at http", text);
        // GPL components (mpv, FFmpeg) are covered by the GPL-3.0 text in LICENSE.
        Assert.Contains("GNU GENERAL PUBLIC LICENSE", File.ReadAllText(Path.Combine(Repo.Root, "LICENSE")));
    }

    [Fact]
    public void Update_exe_and_the_long_native_notices_are_named_and_present()
    {
        string text = NoticeText();
        Assert.Contains(Notices(text), n => n.Heading.Contains("Update.exe", StringComparison.Ordinal));
        foreach (Match m in LicenceFile().Matches(text))
        {
            string file = Path.Combine(Repo.Root, "licenses", m.Groups[1].Value);
            Assert.True(File.Exists(file) || m.Groups[1].Value == "libmpv.txt", $"{m.Value} is named in the notices but not in the repository's licenses folder");
        }
        Assert.True(File.Exists(Path.Combine(Repo.Root, "licenses", "dotnet-runtime-THIRD-PARTY-NOTICES.txt")));
        Assert.True(File.Exists(Path.Combine(Repo.Root, "licenses", "SkiaSharp-HarfBuzzSharp-native-THIRD-PARTY-NOTICES.txt")));
        // The installer carries them: package.ps1 copies the folder next to the programs.
        Assert.Contains("'licenses'", File.ReadAllText(Path.Combine(Repo.Root, "scripts", "package.ps1")));
    }

    [Fact]
    public void The_notices_never_call_the_product_Couch()
    {
        // Code names (Couch.Shell, Couch.Media) and the prototype's folder (CouchMode) are fine.
        var bad = OldName().Matches(NoticeText()).Select(m => m.Value).ToList();
        Assert.True(bad.Count == 0, "THIRD-PARTY-NOTICES.md calls the product Couch: " + string.Join(" | ", bad));
        Assert.DoesNotContain("couch-agent", NoticeText(), StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"licenses\\([A-Za-z0-9._-]+\.txt)")]
    private static partial Regex LicenceFile();

    [GeneratedRegex(@".{0,30}\bCouch\b(?![.\w]).{0,30}")]
    private static partial Regex OldName();
}
