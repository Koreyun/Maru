using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Couch.Core.Logging;
using Couch.Core.Shares;
using Serilog;
using Windows.Win32;
using Windows.Win32.Security.Credentials;

namespace Couch.Platform.Windows.Shares;

/// <summary>
/// Share credentials in Windows' Credential Manager: one generic credential per share (target
/// "Maru:\\server\share", Core ShareRules.CredentialTarget), kept for this Windows user on this
/// PC (CRED_PERSIST_LOCAL_MACHINE), readable in Control Panel's Credential Manager like any other.
/// CredWrite, CredRead and CredDelete; the password is never logged, only the target, the user
/// and what Windows answered.
/// </summary>
[SupportedOSPlatform("windows10.0.17763")]
public sealed class WindowsCredentialVault(ILogger log) : ICredentialVault
{
    public unsafe ShareCredential? Read(string target)
    {
        if (!PInvoke.CredRead(target, CRED_TYPE.CRED_TYPE_GENERIC, out var handle))
        {
            handle.Dispose();
            int error = Marshal.GetLastWin32Error();
            if (error != 1168) log.Warn($"shares: no credential read for {target} (Windows error {error})"); // 1168: not found
            return null;
        }
        using (handle)
        {
            var cred = (CREDENTIALW*)handle.DangerousGetHandle();
            string user = cred->UserName.ToString() ?? "";
            string password = cred->CredentialBlobSize == 0 || cred->CredentialBlob is null
                ? ""
                : new string((char*)cred->CredentialBlob, 0, (int)cred->CredentialBlobSize / sizeof(char));
            return new ShareCredential(user, password);
        }
    }

    public unsafe bool Write(string target, ShareCredential credential)
    {
        fixed (char* t = target)
        fixed (char* u = credential.UserName)
        fixed (char* p = credential.Password)
        {
            var cred = new CREDENTIALW
            {
                Type = CRED_TYPE.CRED_TYPE_GENERIC,
                TargetName = t,
                UserName = u,
                CredentialBlob = (byte*)p,
                CredentialBlobSize = (uint)(credential.Password.Length * sizeof(char)),
                Persist = CRED_PERSIST.CRED_PERSIST_LOCAL_MACHINE,
            };
            bool ok = PInvoke.CredWrite(cred, 0);
            int error = ok ? 0 : Marshal.GetLastWin32Error();
            log.Line(ok ? $"shares: credential saved in Windows for {target} ({credential.UserName})" : $"shares: Windows did not save the credential for {target} (error {error})");
            return ok;
        }
    }

    public bool Delete(string target)
    {
        bool ok = PInvoke.CredDelete(target, CRED_TYPE.CRED_TYPE_GENERIC);
        log.Line(ok ? $"shares: credential removed from Windows for {target}" : $"shares: no credential to remove for {target} (Windows error {Marshal.GetLastWin32Error()})");
        return ok;
    }
}
