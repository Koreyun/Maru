namespace Couch.Tests;

/// <summary>The repository's own folder, for tests that read its files (docs, csproj, scripts).</summary>
internal static class Repo
{
    private static readonly Lazy<string> Found = new(() =>
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Couch.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Couch.slnx not found above " + AppContext.BaseDirectory);
    });

    /// <summary>The folder that holds Couch.slnx.</summary>
    public static string Root => Found.Value;
}
