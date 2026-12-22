using System.Diagnostics;

namespace Couch.Platform.Windows.Desktop;

/// <summary>Opens File Explorer. Only shows a folder; never moves, opens or uploads a file.</summary>
public static class WindowsExplorer
{
    /// <summary>Opens the folder that holds this file, with the file selected.</summary>
    public static void ShowInFolder(string file)
    {
        Process.Start(new ProcessStartInfo("explorer.exe", SelectArgument(file)) { UseShellExecute = true })?.Dispose();
    }

    /// <summary>
    /// Only the path is quoted. With the whole argument in quotes (what ArgumentList makes of a path
    /// with a space) Explorer does not understand it and opens Documents instead.
    /// </summary>
    public static string SelectArgument(string file) => $"/select,\"{file}\"";
}
