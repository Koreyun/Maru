using Couch.Core.Secrets;
using Microsoft.Extensions.Configuration;

namespace Couch.Library.Enrichment;

/// <summary>
/// Where the online providers find their keys, asked again on every use so a key saved in
/// Settings works from the next request: the key store first (keys.dat, what the API keys page
/// saves), then the fallback (a developer's dotnet user-secrets), then none. Values are only
/// ever handed to the request that needs them; <see cref="Origin"/> is what may be logged.
/// </summary>
public sealed class OnlineKeys(IApiKeys store, IConfiguration? fallback = null)
{
    public static readonly OnlineKeys None = new(NoApiKeys.Instance);

    /// <summary>Keys from configuration only (tests, and the providers' older constructors).</summary>
    public static OnlineKeys From(IConfiguration config) => new(NoApiKeys.Instance, config);

    public string? Get(string name)
    {
        if (store.Get(name) is { } stored && !string.IsNullOrWhiteSpace(stored)) return stored.Trim();
        return fallback?[name] is { } f && !string.IsNullOrWhiteSpace(f) ? f.Trim() : null;
    }

    /// <summary>"the key store", "user-secrets" or "not set": never the value.</summary>
    public string Origin(string name) =>
        store.Get(name) is { } s && !string.IsNullOrWhiteSpace(s) ? "the key store"
        : !string.IsNullOrWhiteSpace(fallback?[name]) ? "user-secrets"
        : "not set";
}
