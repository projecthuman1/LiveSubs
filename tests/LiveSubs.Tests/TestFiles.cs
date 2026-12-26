namespace LiveSubs.Tests;

/// <summary>Big files some tests need. They are not in the repository; a test whose files are missing is skipped.</summary>
static class TestFiles
{
    /// <summary>LIVESUBS_MODELS, or a folder LiveSubs-models next to the repository. Laid out like the app does it.</summary>
    public static readonly string Models = Environment.GetEnvironmentVariable("LIVESUBS_MODELS") ?? Nearest("LiveSubs-models");
    /// <summary>LIVESUBS_CLIPS, or a folder LiveSubs-clips next to the repository: German FLEURS recordings, dev\*.wav, with their text in de_dev.tsv.</summary>
    public static readonly string Clips = Environment.GetEnvironmentVariable("LIVESUBS_CLIPS") ?? Nearest("LiveSubs-clips");
    /// <summary>Filled by tools\fetch-native.ps1.</summary>
    public static readonly string Native = Nearest("third_party");

    /// <summary>Looks for the folder in the parents of the test program. A path that does not exist when there is none.</summary>
    static string Nearest(string folder)
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
            if (Path.Combine(at.FullName, folder) is var path && Directory.Exists(path)) return path;
        return Path.Combine(AppContext.BaseDirectory, folder);
    }
}
