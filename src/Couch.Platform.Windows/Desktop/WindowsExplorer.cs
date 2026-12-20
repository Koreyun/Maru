using System.Diagnostics;

namespace Couch.Platform.Windows.Desktop;

/// <summary>Opens File Explorer. Only shows a folder; never moves, opens or uploads a file.</summary>
public static class WindowsExplorer
{
    /// <summary>Opens the folder that holds this file, with the file selected.</summary>
    public static void ShowInFolder(string file)
    {
        var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
        start.ArgumentList.Add("/select," + file);
        Process.Start(start)?.Dispose();
    }
}
