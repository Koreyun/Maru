using Couch.Media.Playback.Mpv;

namespace Couch.Tests.Media;

/// <summary>A test that loads the real libmpv-2.dll; skipped on a PC without one in Maru's mpv folder.</summary>
public sealed class LibMpvFactAttribute : FactAttribute
{
    /// <summary>The installed DLL, read only: %LOCALAPPDATA%\Maru\mpv\libmpv-2.dll (the real folder, never MARU_DATA_ROOT's copy).</summary>
    public static string Path => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Couch.Core.Brand.DataFolder, "mpv", LibMpv.FileName);

    public LibMpvFactAttribute()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(Path)) Skip = $"no {LibMpv.FileName} in Maru's mpv folder";
    }
}

/// <summary>
/// The real libmpv, headless: no window (vo=null), no sound (ao=null), no file. It only proves
/// the binding loads the DLL, starts an mpv and reads a property back.
/// </summary>
public sealed class LibMpvSmokeTests
{
    [LibMpvFact]
    public void The_installed_libmpv_loads_and_says_its_version()
    {
        using var mpv = LibMpv.Create(LibMpvFactAttribute.Path);
        foreach (var (name, value) in new[] { ("vo", "null"), ("ao", "null"), ("config", "no"), ("terminal", "no"), ("input-default-bindings", "no"), ("idle", "no") })
            mpv.SetOption(name, value);
        mpv.Initialize();

        string? version = mpv.GetProperty("mpv-version");
        Assert.NotNull(version);
        Assert.StartsWith("mpv ", version);
        Assert.Equal(LibMpvFactAttribute.Path, mpv.LibraryPath);
        // The options Maru gives every film are ones this build knows (the optional ones are only logged when not).
        Assert.Equal("null", mpv.GetProperty("vo"));
        Assert.NotNull(mpv.GetProperty("ffmpeg-version"));
    }
}
