using System.Runtime.CompilerServices;

// The log file and the WPF application exist once per process.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace LiveSubs.App.Tests;

internal static class TestData
{
    /// <summary>Before anything asks for a path: tests must not write to the user's real data.</summary>
    [ModuleInitializer]
    internal static void Redirect()
    {
        Environment.SetEnvironmentVariable("LIVESUBS_DATA", Path.Combine(AppContext.BaseDirectory, "data"));
        Environment.SetEnvironmentVariable("LIVESUBS_THEME", "Light");   // the same pictures on every PC
    }
}
