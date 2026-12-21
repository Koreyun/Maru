using System.Net;
using Couch.Core.Secrets;
using Couch.Core.Support;
using Couch.Media.Metadata;
using Couch.Platform.Windows.Secrets;
using Couch.Shell.Pages.Settings;
using Microsoft.Extensions.Configuration;

namespace Couch.Tests.Settings;

public sealed class ApiKeyStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couch-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string KeysFile => Path.Combine(_dir, ApiKeyStore.FileName);

    [Fact]
    public void Keys_survive_a_DPAPI_round_trip_and_the_file_is_not_readable_text()
    {
        if (!OperatingSystem.IsWindows()) return;
        var store = new ApiKeyStore(KeysFile, new DpapiProtector());
        store.Set(ApiKeyNames.Tmdb, "  0123456789abcdef0123456789abcdef  ");
        store.Set(ApiKeyNames.SteamGridDb, "sgdb-secret-value-1234");

        var reopened = new ApiKeyStore(KeysFile, new DpapiProtector());
        Assert.Equal("0123456789abcdef0123456789abcdef", reopened.Get(ApiKeyNames.Tmdb));
        Assert.Equal("sgdb-secret-value-1234", reopened.Get(ApiKeyNames.SteamGridDb));
        string raw = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(KeysFile));
        Assert.DoesNotContain("0123456789abcdef", raw);
        Assert.DoesNotContain("Tmdb", raw);
    }

    [Fact]
    public void Clearing_a_key_removes_it()
    {
        var store = new ApiKeyStore(KeysFile, new XorProtector());
        store.Set(ApiKeyNames.Tmdb, "abcdefghijkl");
        store.Set(ApiKeyNames.Tmdb, null);
        Assert.Null(store.Get(ApiKeyNames.Tmdb));
    }

    [Fact]
    public void A_file_from_another_user_reads_as_empty_and_says_why()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(KeysFile, [1, 2, 3, 4]);
        var store = new ApiKeyStore(KeysFile, new XorProtector { Fail = true });
        Assert.Null(store.Get(ApiKeyNames.Tmdb));
        Assert.Contains("could not be read", store.LastProblem);
    }

    [Fact]
    public void Saving_a_key_while_the_file_is_held_keeps_the_other_keys()
    {
        var store = new ApiKeyStore(KeysFile, new XorProtector());
        store.Set(ApiKeyNames.Tmdb, "tmdb-key-1234");
        store.Set(ApiKeyNames.SteamGridDb, "sgdb-key-5678");

        using (new FileStream(KeysFile, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => store.Set(ApiKeyNames.SteamWebApi, "steamkey"));

        Assert.Equal("tmdb-key-1234", store.Get(ApiKeyNames.Tmdb));
        Assert.Equal("sgdb-key-5678", store.Get(ApiKeyNames.SteamGridDb));
    }

    [Fact]
    public void Saving_over_a_file_that_cannot_be_decrypted_keeps_a_copy_of_it()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(KeysFile, [1, 2, 3, 4]);
        var store = new ApiKeyStore(KeysFile, new XorProtector { Fail = true });
        store.Set(ApiKeyNames.Tmdb, "abcdefghijkl");
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(KeysFile + ".unreadable"));
    }

    [Theory]
    [InlineData(null, "Not set")]
    [InlineData("  ", "Not set")]
    [InlineData("short", "••••••••")]
    [InlineData("0123456789abcdef3f9a", "••••••••3f9a")]
    public void Keys_are_shown_masked(string? value, string shown)
    {
        Assert.Equal(shown, ApiKeySources.Mask(value));
    }

    [Fact]
    public void The_key_store_wins_over_user_secrets_and_either_is_used_alone()
    {
        var store = new MemoryKeys();
        var secrets = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ApiKeyNames.SteamGridDb] = "from-secrets", [ApiKeyNames.IgdbClientId] = "id-from-secrets",
        }).Build();
        store.Set(ApiKeyNames.SteamGridDb, "from-store");
        var config = ApiKeySources.Build(store, secrets);
        Assert.Equal("from-store", config[ApiKeyNames.SteamGridDb]);
        Assert.Equal("id-from-secrets", config[ApiKeyNames.IgdbClientId]);
        Assert.Null(config[ApiKeyNames.Tmdb]);
        Assert.Equal("saved on this PC", ApiKeySources.Origin(ApiKeyNames.SteamGridDb, store, secrets));
        Assert.Equal("from user-secrets", ApiKeySources.Origin(ApiKeyNames.IgdbClientId, store, secrets));
        Assert.Equal("not set", ApiKeySources.Origin(ApiKeyNames.Tmdb, store, secrets));
    }

    [Fact]
    public void TMDB_uses_the_saved_key_then_the_built_in_one_then_user_secrets_then_none()
    {
        var store = new MemoryKeys();
        var secrets = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Tmdb:ApiKey"] = "dev-key", ["Tmdb:Language"] = "de-DE" }).Build();

        Assert.Equal(("dev-key", "user-secrets"), Key(TmdbOptions.Resolve(store, secrets, builtInKey: "")));
        Assert.Equal(("app-key", "built in"), Key(TmdbOptions.Resolve(store, secrets, builtInKey: "app-key")));
        store.Set(ApiKeyNames.Tmdb, "user-key");
        var resolved = TmdbOptions.Resolve(store, secrets, builtInKey: "app-key");
        Assert.Equal(("user-key", "saved in Settings"), Key(resolved));
        Assert.Equal("de-DE", resolved.Language);
        Assert.Equal((null, "none"), Key(TmdbOptions.Resolve(new MemoryKeys(), null, builtInKey: "")));
        Assert.False(TmdbOptions.Resolve(new MemoryKeys(), null, builtInKey: "").HasKey);
    }

    [Fact]
    public void The_built_in_TMDB_key_comes_from_the_build_never_from_the_source()
    {
        // The value is stamped in at build time (MaruTmdbKey); the source holds none.
        string source = File.ReadAllText(Path.Combine(Repo.Root, "src", "Couch.Media", "Metadata", "TmdbClient.cs"));
        Assert.DoesNotMatch(@"[0-9a-f]{32}", source);
        Assert.DoesNotMatch(@"eyJ[A-Za-z0-9_\-]{20,}", source); // a v4 read access token
        var stamped = typeof(TmdbOptions).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "TmdbBuiltInKey")?.Value ?? "";
        Assert.Equal(stamped, TmdbOptions.BuiltInApiKey);
    }

    private static (string?, string) Key(TmdbOptions o) => (o.ApiKey, o.KeySource);

    [Fact]
    public void Saved_keys_are_taken_out_of_log_text()
    {
        var redact = new Redactor(null, null, ["0123456789abcdef", null, "short"]);
        Assert.Equal("tmdb said no to <redacted>; short stays", redact.Text("tmdb said no to 0123456789abcdef; short stays"));
    }

    [Fact]
    public void The_view_model_saves_to_the_store_never_logs_the_value_and_tests_only_when_asked()
    {
        var store = new MemoryKeys();
        var log = new Couch.Tests.Library.LogLines();
        var tester = new CountingTester();
        var vm = new ApiKeysViewModel(store, null, tester, log.Logger);
        Assert.Equal("A key has no spaces in it.", vm.Enter(ApiKeyNames.Tmdb, "abc def"));
        Assert.Null(vm.Enter(ApiKeyNames.Tmdb, "0123456789abcdef3f9a"));
        Assert.Equal("0123456789abcdef3f9a", store.Get(ApiKeyNames.Tmdb));
        Assert.Equal("••••••••3f9a", vm.Row(ApiKeyNames.Tmdb).Masked);
        Assert.Equal(0, tester.Calls);
        vm.Clear(ApiKeyNames.Tmdb);
        Assert.Null(store.Get(ApiKeyNames.Tmdb));
        Assert.DoesNotContain(log.Lines, l => l.Contains("0123456789abcdef"));
    }

    /// <summary>
    /// A key file that cannot be written (locked by a backup or a scan, Windows' protection failing)
    /// threw through TextEntry.Ask, an async void, and would have ended the shell.
    /// </summary>
    [Fact]
    public void A_key_store_that_cannot_be_written_is_a_reason_on_screen_not_a_crash()
    {
        var log = new Couch.Tests.Library.LogLines();
        var vm = new ApiKeysViewModel(new LockedKeys(), null, new CountingTester(), log.Logger);
        Assert.Equal("The key could not be saved. Try again in a moment.", vm.Enter(ApiKeyNames.Tmdb, "0123456789abcdef3f9a"));
        Assert.False(vm.Clear(ApiKeyNames.Tmdb));
        Assert.Contains(log.Lines, l => l.Contains("could not be saved in the key store"));
        Assert.DoesNotContain(log.Lines, l => l.Contains("0123456789abcdef"));
    }

    private sealed class LockedKeys : IApiKeys
    {
        public string? Get(string name) => null;
        public void Set(string name, string? value) => throw new IOException("The process cannot access the file because it is being used by another process.");
    }

    [Fact]
    public async Task Test_reports_what_the_service_said_without_the_key()
    {
        var handler = new Couch.Tests.Library.RecordedHttp().On("themoviedb", "{}", HttpStatusCode.Unauthorized);
        var tester = new HttpApiKeyTester(new HttpClient(handler));
        var keys = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [ApiKeyNames.Tmdb] = "0123456789abcdef" }).Build();
        var (ok, message) = await tester.TestAsync(ApiKeyNames.Tmdb, keys);
        Assert.False(ok);
        Assert.Contains("did not accept", message);
        Assert.DoesNotContain("0123456789abcdef", message);
        Assert.Equal("api.themoviedb.org", Assert.Single(handler.Requests).RequestUri!.Host);

        var (ok2, message2) = await tester.TestAsync(ApiKeyNames.IgdbClientId, keys);
        Assert.False(ok2);
        Assert.Contains("Enter the IGDB key first", message2);
        Assert.Single(handler.Requests);
    }

    private sealed class XorProtector : ISecretProtector
    {
        public bool Fail { get; init; }
        public byte[] Protect(byte[] plain) => [.. plain.Select(b => (byte)(b ^ 0x5A))];
        public byte[] Unprotect(byte[] p) => Fail ? throw new System.Security.Cryptography.CryptographicException("wrong user") : [.. p.Select(b => (byte)(b ^ 0x5A))];
    }

    private sealed class CountingTester : IApiKeyTester
    {
        public int Calls { get; private set; }
        public Task<(bool Ok, string Message)> TestAsync(string name, IConfiguration keys, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult((true, "ok"));
        }
    }
}

/// <summary>Keys in memory, for tests.</summary>
public sealed class MemoryKeys : IApiKeys
{
    private readonly Dictionary<string, string> _keys = new(StringComparer.OrdinalIgnoreCase);
    public string? Get(string name) => _keys.GetValueOrDefault(name);
    public void Set(string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) _keys.Remove(name);
        else _keys[name] = value.Trim();
    }
}
