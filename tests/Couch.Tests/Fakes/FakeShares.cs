using Couch.Core.Shares;

namespace Couch.Tests.Fakes;

/// <summary>Windows' Credential Manager in memory: what was written, read and deleted, by target.</summary>
public sealed class FakeCredentialVault : ICredentialVault
{
    public Dictionary<string, ShareCredential> Saved { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Reads { get; } = [];
    public bool Refuse { get; set; }

    public ShareCredential? Read(string target)
    {
        Reads.Add(target);
        return Saved.GetValueOrDefault(target);
    }

    public bool Write(string target, ShareCredential credential)
    {
        if (Refuse) return false;
        Saved[target] = credential;
        return true;
    }

    public bool Delete(string target) => Saved.Remove(target);
}

/// <summary>The network side in memory: which shares connect with which password, and what was asked.</summary>
public sealed class FakeNetworkShares : INetworkShares
{
    /// <summary>The password each share accepts (null: any, or none).</summary>
    public Dictionary<string, string?> Shares { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<(string Root, string? User)> Connects { get; } = [];

    /// <summary>Called once a share connects (a test makes its folders appear).</summary>
    public Action<string>? OnConnected { get; set; }

    public List<string> Mapped { get; } = [];
    public HashSet<char> NetworkDrives { get; } = [];

    public ShareConnectResult Connect(string root, ShareCredential? credential)
    {
        Connects.Add((root, credential?.UserName));
        if (!Shares.TryGetValue(root, out var wanted)) return new(false, 67, "the share could not be found on the network");
        if (wanted is not null && credential?.Password != wanted) return new(false, 1326, "the user name or password was not accepted");
        OnConnected?.Invoke(root);
        return new(true, 0, "connected");
    }

    public IReadOnlyList<string> Known() => Mapped;

    public bool IsNetworkDrive(char letter) => NetworkDrives.Contains(char.ToUpperInvariant(letter));
}
