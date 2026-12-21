using Couch.Core.Remote;
using Couch.Tests.Fakes;

namespace Couch.Tests.Remote;

/// <summary>
/// Pairing a phone: a one-time six-digit code that runs out,
/// is burnt by too many wrong tries, is rate-limited per address, and turns into a long random
/// token kept only as a hash; removing a phone ends its token at once.
/// </summary>
public class RemotePairingTests
{
    private readonly FakeFileSystem _files = new();
    private DateTime _now = new(2026, 11, 17, 3, 0, 0, DateTimeKind.Utc);
    private readonly PairedPhones _phones;
    private readonly RemotePairing _pairing;

    public RemotePairingTests()
    {
        _phones = new PairedPhones(_files, @"C:\data\phone-remote.json");
        _pairing = new RemotePairing(_phones, () => _now);
    }

    [Fact]
    public void A_press_while_the_phone_list_is_held_for_a_moment_still_finds_the_phone()
    {
        // Read on every press: one held by a scan answered "not paired", and the phone went back to pairing.
        var (token, phone) = _phones.Add("iPhone", DateTime.UtcNow);
        _files.FailNextReads = 10; // held for a while: the last list read is used, without waiting
        Assert.Equal(phone.Id, _phones.Find(token)?.Id);
        Assert.Equal(phone.Id, _phones.Find(token)?.Id);
    }

    [Fact]
    public void A_code_is_six_digits_and_works_once()
    {
        var code = _pairing.NewCode();
        Assert.Matches("^[0-9]{6}$", code.Code);
        Assert.Equal(_now + RemotePairing.CodeLifetime, code.ExpiresUtc);
        Assert.Equal(code, _pairing.Current);

        var result = _pairing.TryPair(code.Code, "192.168.1.30", "iPhone");
        Assert.True(result.Paired);
        Assert.NotNull(result.Token);
        Assert.Null(_pairing.Current);
        // Used up: the same code again from another phone does nothing.
        Assert.Equal(PairingRefusal.NoCode, _pairing.TryPair(code.Code, "192.168.1.31", "Phone").Refusal);
        Assert.Single(_phones.All);
    }

    [Fact]
    public void A_code_runs_out()
    {
        var code = _pairing.NewCode();
        _now += RemotePairing.CodeLifetime;
        Assert.Null(_pairing.Current);
        Assert.Equal(PairingRefusal.Expired, _pairing.TryPair(code.Code, "192.168.1.30", "iPhone").Refusal);
        Assert.Empty(_phones.All);
    }

    [Fact]
    public void A_new_code_replaces_the_last_and_closing_the_dialog_ends_it()
    {
        var first = _pairing.NewCode();
        var second = _pairing.NewCode();
        if (first.Code != second.Code)
            Assert.Equal(PairingRefusal.Wrong, _pairing.TryPair(first.Code, "10.0.0.2", "Phone").Refusal);
        _pairing.Cancel();
        Assert.Equal(PairingRefusal.NoCode, _pairing.TryPair(second.Code, "10.0.0.3", "Phone").Refusal);
    }

    [Fact]
    public void One_address_may_try_only_a_few_times_in_the_window()
    {
        var code = _pairing.NewCode();
        string wrong = code.Code == "000000" ? "111111" : "000000";
        for (int i = 0; i < RemotePairing.MaxTriesPerAddress; i++)
            Assert.Equal(PairingRefusal.Wrong, _pairing.TryPair(wrong, "192.168.1.66", "Phone").Refusal);
        // Even the right code is refused from that address until the window passes.
        Assert.Equal(PairingRefusal.TooManyTries, _pairing.TryPair(code.Code, "192.168.1.66", "Phone").Refusal);
        // Another phone is not held up by it.
        Assert.Equal(PairingRefusal.Wrong, _pairing.TryPair(wrong, "192.168.1.67", "Phone").Refusal);
        _now += RemotePairing.TryWindow;
        var fresh = _pairing.NewCode(); // the first has run out by now
        Assert.True(_pairing.TryPair(fresh.Code, "192.168.1.66", "Phone").Paired);
    }

    [Fact]
    public void Too_many_wrong_tries_from_anywhere_burn_the_code()
    {
        var code = _pairing.NewCode();
        string wrong = code.Code == "000000" ? "111111" : "000000";
        for (int i = 0; i < RemotePairing.MaxWrongPerCode; i++)
            Assert.Equal(PairingRefusal.Wrong, _pairing.TryPair(wrong, $"192.168.1.{i + 10}", "Phone").Refusal);
        Assert.Null(_pairing.Current);
        Assert.Equal(PairingRefusal.NoCode, _pairing.TryPair(code.Code, "192.168.1.200", "Phone").Refusal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("abcdef")]
    public void Anything_but_the_six_digits_is_wrong(string? attempt)
    {
        _pairing.NewCode();
        Assert.Equal(PairingRefusal.Wrong, _pairing.TryPair(attempt, "192.168.1.30", "Phone").Refusal);
    }

    [Fact]
    public void Codes_come_from_the_random_source()
    {
        int n = 0;
        var pairing = new RemotePairing(_phones, () => _now, _ => n++ % 10);
        Assert.Equal("012345", pairing.NewCode().Code);
    }

    [Fact]
    public void Tokens_are_long_random_and_only_their_hash_is_written()
    {
        var (token, phone) = _phones.Add("iPhone", _now);
        var (other, _) = _phones.Add("iPhone", _now);
        Assert.True(token.Length >= 43, "256 bits as base64url");
        Assert.Matches("^[A-Za-z0-9_-]+$", token);
        Assert.NotEqual(token, other);
        string file = _files.Files[_phones.Path];
        Assert.DoesNotContain(token, file);
        Assert.DoesNotContain(other, file);
        Assert.Contains(PairedPhones.HashOf(token), file);
        Assert.Equal(phone, _phones.Find(token));
        Assert.Null(_phones.Find(token + "x"));
        Assert.Null(_phones.Find(""));
        Assert.Null(_phones.Find(null));
    }

    [Fact]
    public void Removing_a_phone_ends_its_token_at_once()
    {
        var (token, phone) = _phones.Add("Android phone", _now);
        var (kept, _) = _phones.Add("iPhone", _now);
        Assert.True(_phones.Revoke(phone.Id));
        Assert.Null(_phones.Find(token));
        Assert.NotNull(_phones.Find(kept));
        Assert.False(_phones.Revoke(phone.Id));
        // Another program (Settings in the shell) removing it through the file counts too.
        var shell = new PairedPhones(_files, _phones.Path);
        Assert.True(shell.Revoke(shell.All.Single().Id));
        Assert.Null(_phones.Find(kept));
    }

    [Fact]
    public void A_phones_file_held_for_a_moment_never_unpairs_the_others()
    {
        var (first, kept) = _phones.Add("First", _now);
        _files.FailNextReads = 1; // a virus scan, a backup
        var (second, _) = _phones.Add("Second", _now);
        Assert.NotNull(_phones.Find(first));
        Assert.NotNull(_phones.Find(second));

        _files.FailNextReads = 1;
        Assert.True(_phones.Revoke(kept.Id));
        Assert.Null(_phones.Find(first));

        // Held for good: nothing is written, and the code on the TV still works afterwards.
        var code = _pairing.NewCode();
        _files.FailReads = true;
        Assert.Throws<IOException>(() => _pairing.TryPair(code.Code, "192.168.1.30", "Third"));
        _files.FailReads = false;
        Assert.NotNull(_phones.Find(second));
        Assert.True(_pairing.TryPair(code.Code, "192.168.1.30", "Third").Paired);
        Assert.NotNull(_phones.Find(second));
    }

    [Fact]
    public void At_most_eight_phones_are_kept_and_a_broken_file_reads_as_none()
    {
        for (int i = 0; i < PairedPhones.MaxPhones + 2; i++) _phones.Add("Phone " + i, _now.AddMinutes(i));
        Assert.Equal(PairedPhones.MaxPhones, _phones.All.Count);
        Assert.Equal("Phone 2", _phones.All[0].Name);
        _files.Files[_phones.Path] = "{ not json";
        Assert.Empty(_phones.All);
    }

    [Theory]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X)", "iPhone")]
    [InlineData("Mozilla/5.0 (Linux; Android 15; Pixel 9) Mobile Safari", "Android phone")]
    [InlineData("Mozilla/5.0 (iPad; CPU OS 18_0 like Mac OS X)", "iPad")]
    [InlineData(null, "Phone")]
    public void A_phone_is_named_from_its_browser(string? agent, string name) => Assert.Equal(name, PairedPhones.NameFrom(agent));
}
