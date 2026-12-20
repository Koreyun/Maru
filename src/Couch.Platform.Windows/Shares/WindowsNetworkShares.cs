using System.Runtime.Versioning;
using Couch.Core.Logging;
using Couch.Core.Shares;
using Serilog;
using Windows.Win32;
using Windows.Win32.NetworkManagement.WNet;

namespace Couch.Platform.Windows.Shares;

/// <summary>
/// Windows' network connections for shares. <see cref="Connect"/> is WNetAddConnection2 with
/// no drive letter and no "remember" flag (CONNECT_TEMPORARY), so nothing is mapped and nothing
/// outlives the session; it is only ever asked for a share the person added in Maru with a
/// credential. <see cref="Known"/> and <see cref="IsNetworkDrive"/> only read what Windows
/// already has (GetDriveType, WNetGetConnection), so they never reach out to the network.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class WindowsNetworkShares(ILogger log) : INetworkShares
{
    private const uint CONNECT_TEMPORARY = 0x4;
    private const uint DRIVE_REMOTE = 4;

    public unsafe ShareConnectResult Connect(string root, ShareCredential? credential)
    {
        fixed (char* remote = root)
        {
            var resource = new NETRESOURCEW
            {
                dwType = NET_RESOURCE_TYPE.RESOURCETYPE_DISK,
                lpRemoteName = remote,
            };
            uint code = (uint)PInvoke.WNetAddConnection2W(resource, credential?.Password, credential?.UserName, (NET_CONNECT_FLAGS)CONNECT_TEMPORARY);
            // 0 connected; 1219: already connected (with other credentials: the share is open anyway).
            bool ok = code is 0 or 1219;
            string words = code switch
            {
                0 => "connected",
                1219 => "already connected with other credentials",
                5 or 86 or 1326 => "the user name or password was not accepted",
                53 or 67 or 1222 => "the share could not be found on the network",
                1203 or 1231 => "the network could not be reached",
                _ => $"Windows error {code}",
            };
            log.Line($"shares: connect {root}{(credential is null ? "" : " as " + credential.UserName)}: {words}");
            return new ShareConnectResult(ok, (int)code, words);
        }
    }

    public IReadOnlyList<string> Known()
    {
        var list = new List<string>();
        for (char letter = 'A'; letter <= 'Z'; letter++)
        {
            if (!IsNetworkDrive(letter)) continue;
            if (Unc(letter) is { } unc && !list.Contains(unc, StringComparer.OrdinalIgnoreCase)) list.Add(unc);
        }
        return list;
    }

    public bool IsNetworkDrive(char letter) => PInvoke.GetDriveType(char.ToUpperInvariant(letter) + @":\") == DRIVE_REMOTE;

    private static string? Unc(char letter)
    {
        string local = char.ToUpperInvariant(letter) + ":";
        Span<char> buffer = stackalloc char[512];
        uint length = (uint)buffer.Length;
        uint code = (uint)PInvoke.WNetGetConnection(local, buffer, ref length);
        if (code != 0) return null;
        int end = buffer.IndexOf((char)0);
        return new string(end < 0 ? buffer : buffer[..end]);
    }
}
