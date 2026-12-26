namespace LiveSubs.Tests.Storage;

/// <summary>A folder of its own for each test, gone afterwards.</summary>
public abstract class TempFolder : IDisposable
{
    protected string Folder { get; } = Directory.CreateDirectory(
        Path.Combine(AppContext.BaseDirectory, "storage-tests", Guid.NewGuid().ToString("N"))).FullName;

    protected string At(string name) => Path.Combine(Folder, name);

    public virtual void Dispose()
    {
        Directory.Delete(Folder, recursive: true);
        GC.SuppressFinalize(this);
    }
}
