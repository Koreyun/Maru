using System.Runtime.Versioning;
using System.Security.Cryptography;
using Couch.Core.IO;
using Couch.Core.Secrets;

namespace Couch.Platform.Windows.Secrets;

/// <summary>
/// Windows DPAPI for the current user (ProtectedData, CurrentUser scope): only this Windows
/// account on this PC can decrypt. The fixed entropy ties the file to Couch, so another
/// program calling DPAPI for the same user does not decrypt it by accident.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiProtector : ISecretProtector
{
    private static readonly byte[] Entropy = "Couch API keys v1"u8.ToArray();

    public byte[] Protect(byte[] plain) => ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] protectedBytes) => ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);

    /// <summary>The key store at %LOCALAPPDATA%\Maru\keys.dat.</summary>
    public static ApiKeyStore OpenStore(IAppPaths paths) => new(Path.Combine(paths.DataDirectory, ApiKeyStore.FileName), new DpapiProtector());

    /// <summary>
    /// IGDB's Twitch app token between starts, sealed the same way as keys.dat but in its own
    /// file (<paramref name="path"/>: OnlineDetails.TokenPath), so keys.dat is never rewritten for it.
    /// </summary>
    public static ApiKeyStore OpenTokenStore(string path) => new(path, new DpapiProtector());
}
