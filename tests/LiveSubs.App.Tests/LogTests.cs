using LiveSubs.App.Services;

namespace LiveSubs.App.Tests;

public class LogTests
{
    [Fact]
    public void Stays_small()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "log-" + Guid.NewGuid().ToString("N"));
        Log.File = Path.Combine(folder, "log.txt");
        try
        {
            for (var i = 0; i < 40; i++) Log.Info(new string('x', 50_000));
            Assert.InRange(new FileInfo(Log.File).Length, 1, 600_000);
            Assert.InRange(new FileInfo(Log.OldFile).Length, 500_000, 600_000);
            Assert.Equal(2, Directory.GetFiles(folder).Length);
        }
        finally { Directory.Delete(folder, true); }
    }
}
