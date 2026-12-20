using System.Security.Cryptography;
using System.Text.Json;
using Couch.Core.IO;

namespace Couch.Core.Remote;

/// <summary>
/// One paired phone, as Settings lists it. <see cref="Hash"/> is the SHA-256 of its token: the
/// token itself is never written anywhere on the PC, so the file cannot be used to pose as the
/// phone, and logs name a phone only by <see cref="Id"/> and <see cref="Name"/>.
/// </summary>
public sealed record PairedPhone(string Id, string Name, DateTime PairedUtc, string Hash);

/// <summary>
/// The paired phones, kept in phone-remote.json in Maru's data folder. The agent adds a phone
/// when it pairs and checks every request's token here; Settings removes one (Revoke). The file
/// is read again on every check, so a phone removed in Settings stops working at its next press,
/// whichever program removed it. Writes go through IFileSystem's swap-in write.
/// </summary>
public sealed class PairedPhones(IFileSystem files, string path)
{
    public const string FileName = "phone-remote.json";

    /// <summary>Bytes of randomness in a token (256 bits), written as base64url: 43 characters.</summary>
    public const int TokenBytes = 32;

    /// <summary>The most phones kept; pairing one more drops the oldest.</summary>
    public const int MaxPhones = 8;

    private readonly object _gate = new();

    public string Path => path;

    /// <summary>The paired phones, oldest first; empty when there is no file or it cannot be read.</summary>
    public IReadOnlyList<PairedPhone> All
    {
        get { lock (_gate) return Load(); }
    }

    /// <summary>Adds a phone and returns its new token (the only time the token exists in full).</summary>
    public (string Token, PairedPhone Phone) Add(string name, DateTime utcNow)
    {
        string token = Base64Url(RandomNumberGenerator.GetBytes(TokenBytes));
        var phone = new PairedPhone(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4)), CleanName(name), utcNow, HashOf(token));
        lock (_gate)
        {
            var list = LoadToChange();
            list.Add(phone);
            while (list.Count > MaxPhones) list.RemoveAt(0);
            Save(list);
        }
        return (token, phone);
    }

    /// <summary>The phone a token belongs to, or null. Compared by hash, in constant time.</summary>
    public PairedPhone? Find(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 128) return null;
        byte[] hash = Convert.FromHexString(HashOf(token));
        PairedPhone? found = null;
        // A file held by another program (a scan, a backup) is not "no phones": the last list read is used.
        List<PairedPhone> all;
        lock (_gate)
        {
            try { all = Read(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { all = _lastRead; }
        }
        foreach (var phone in all)
        {
            byte[] other;
            try { other = Convert.FromHexString(phone.Hash); }
            catch (FormatException) { continue; }
            if (CryptographicOperations.FixedTimeEquals(hash, other)) found = phone;
        }
        return found;
    }

    /// <summary>Removes a phone: its token stops working at once. False when there was no such phone.</summary>
    public bool Revoke(string id)
    {
        lock (_gate)
        {
            var list = LoadToChange();
            int removed = list.RemoveAll(p => p.Id == id);
            if (removed > 0) Save(list);
            return removed > 0;
        }
    }

    /// <summary>The SHA-256 of a token, as lowercase hex.</summary>
    public static string HashOf(string token) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

    /// <summary>A short name for the phone from its browser's description ("iPhone", "Android phone").</summary>
    public static string NameFrom(string? userAgent)
    {
        string ua = userAgent ?? "";
        if (ua.Contains("iPad", StringComparison.OrdinalIgnoreCase)) return "iPad";
        if (ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase)) return "iPhone";
        if (ua.Contains("Android", StringComparison.OrdinalIgnoreCase))
            return ua.Contains("Mobile", StringComparison.OrdinalIgnoreCase) ? "Android phone" : "Android tablet";
        if (ua.Contains("Windows", StringComparison.OrdinalIgnoreCase)) return "Windows PC";
        if (ua.Contains("Macintosh", StringComparison.OrdinalIgnoreCase)) return "Mac";
        return "Phone";
    }

    private static string CleanName(string name)
    {
        string n = RemoteButtons.CleanText(name).Trim();
        return n.Length == 0 ? "Phone" : n.Length > 32 ? n[..32] : n;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private List<PairedPhone> Load()
    {
        try { return Read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The list, to write back changed. A file another program holds for a moment (a virus scan, a
    /// backup) is tried again, then it throws: read as empty and saved, it unpaired every other phone.
    /// </summary>
    private List<PairedPhone> LoadToChange()
    {
        for (int tries = 1; ; tries++)
        {
            try { return Read(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && tries < 4) { Thread.Sleep(50); }
        }
    }

    /// <summary>The file's phones; none for no file or one that is not JSON. Throws when it cannot be read.</summary>
    private List<PairedPhone> Read()
    {
        if (!files.FileExists(path)) return [];
        try
        {
            var file = JsonSerializer.Deserialize(files.ReadAllText(path), RemoteJson.Default.PhonesFile);
            var read = file?.Phones?.Where(p => p is { Id.Length: > 0, Hash.Length: 64 }).ToList() ?? [];
            _lastRead = [.. read];
            return read;
        }
        catch (JsonException) { return []; }
    }

    private List<PairedPhone> _lastRead = [];

    private void Save(List<PairedPhone> list)
    {
        _lastRead = [.. list];
        if (System.IO.Path.GetDirectoryName(path) is { Length: > 0 } dir) files.CreateDirectory(dir);
        files.WriteAllText(path, JsonSerializer.Serialize(new PhonesFile(1, list), RemoteJson.Default.PhonesFile));
    }

}

/// <summary>phone-remote.json: a version and the phones.</summary>
internal sealed record PhonesFile(int Version, List<PairedPhone>? Phones);

/// <summary>Source-generated JSON for the phones file (no reflection: works however the programs are published).</summary>
[System.Text.Json.Serialization.JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
[System.Text.Json.Serialization.JsonSerializable(typeof(PhonesFile))]
internal sealed partial class RemoteJson : System.Text.Json.Serialization.JsonSerializerContext;
