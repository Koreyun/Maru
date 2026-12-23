using Couch.Core;
using Couch.Core.Links;
using Microsoft.Win32;

namespace Couch.Platform.Windows.Links;

/// <summary>HKCU\Software\Classes\maru: which program Windows opens maru:// links with, for this user only.</summary>
public sealed class WindowsLinkRegistration(string root = @"Software\Classes\" + Brand.LinkScheme) : ILinkRegistration
{
    private const string Open = @"shell\open\command";

    public string? Command()
    {
        using var key = Registry.CurrentUser.OpenSubKey(root + "\\" + Open);
        return key?.GetValue(null) as string;
    }

    public void Set(string command)
    {
        using var key = Registry.CurrentUser.CreateSubKey(root);
        key.SetValue(null, "URL:" + Brand.AppName);
        key.SetValue("URL Protocol", "");
        using var open = key.CreateSubKey(Open);
        open.SetValue(null, command);
    }

    public void Remove() => Registry.CurrentUser.DeleteSubKeyTree(root, throwOnMissingSubKey: false);
}
