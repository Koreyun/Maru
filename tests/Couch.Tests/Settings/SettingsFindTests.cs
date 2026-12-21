using Couch.Core.Settings;

namespace Couch.Tests.Settings;

/// <summary>Find a setting (rc.44 UI review, 5): every word of the query, at the start of a word, in the label, help or group.</summary>
public class SettingsFindTests
{
    private static List<string> Names(string q, CouchSettings? s = null) => SettingsCatalog.Find(q, s).Select(d => d.Name).ToList();

    [Fact]
    public void A_word_start_finds_the_setting_case_ignored()
    {
        Assert.Contains(nameof(CouchSettings.DisableWindowAnimationsInCouchMode), Names("anim"));
        Assert.Contains(nameof(CouchSettings.DisableWindowAnimationsInCouchMode), Names("WINDOW Animations"));
    }

    [Fact]
    public void Every_word_must_match()
    {
        var both = Names("refresh hdr");
        Assert.Contains("RefreshHdrOnReturn", both);
        Assert.DoesNotContain(nameof(CouchSettings.DisableWindowAnimationsInCouchMode), both);
    }

    [Fact]
    public void Label_matches_come_before_help_matches()
    {
        var found = SettingsCatalog.Find("hdr");
        Assert.NotEmpty(found);
        int lastLabel = found.ToList().FindLastIndex(d => d.Label.Contains("HDR", StringComparison.OrdinalIgnoreCase));
        int firstHelpOnly = found.ToList().FindIndex(d => !d.Label.Contains("HDR", StringComparison.OrdinalIgnoreCase));
        Assert.True(firstHelpOnly < 0 || lastLabel < firstHelpOnly);
    }

    [Fact]
    public void Nothing_for_an_empty_query_or_a_word_in_the_middle_of_another()
    {
        Assert.Empty(SettingsCatalog.Find(""));
        Assert.Empty(SettingsCatalog.Find("   ·  "));
        Assert.DoesNotContain(nameof(CouchSettings.DisableWindowAnimationsInCouchMode), Names("imations"));
    }

    [Fact]
    public void Settings_hidden_until_set_are_left_out_when_the_settings_are_given()
    {
        var hidden = SettingsCatalog.All.FirstOrDefault(d => !d.Shown(new CouchSettings()));
        if (hidden is null) return;
        string word = hidden.Label.Split(' ')[0];
        Assert.DoesNotContain(hidden.Name, Names(word, new CouchSettings()));
        Assert.Contains(hidden.Name, Names(word));
    }
}
