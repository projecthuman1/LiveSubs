using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LiveSubs.Core;

namespace LiveSubs.App.Services;

/// <summary>Only one LiveSubs at a time: a second one brings the first to the front and ends.</summary>
public sealed class SingleInstance : IDisposable
{
    /// <summary>The installer looks for this name to know that LiveSubs is running.</summary>
    public const string MutexName = "LiveSubs.Running";

    /// <summary>Of this one, with its own data folder or not. An update waits until it is gone.</summary>
    public string Name { get; }

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private RegisteredWaitHandle? _waiting;

    public bool IsFirst { get; }

    public SingleInstance()
    {
        // A development copy with its own data folder may run next to the installed one.
        var suffix = Environment.GetEnvironmentVariable("LIVESUBS_DATA") is null ? ""
            : "." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppPaths.Data.ToLowerInvariant())), 0, 6);
        _mutex = new Mutex(false, Name = MutexName + suffix, out var created);
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, "LiveSubs.Show" + suffix);
        IsFirst = created;
    }

    /// <summary>For the second one: hands over the right to come to the front, then wakes the first.</summary>
    public void WakeFirst()
    {
        AllowSetForegroundWindow(-1);
        _show.Set();
    }

    /// <summary>For the first one. Called on a background thread.</summary>
    public void OnWake(Action show) =>
        _waiting = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => show(), null, Timeout.Infinite, executeOnlyOnce: false);

    public void Dispose()
    {
        _waiting?.Unregister(null);
        _show.Dispose();
        _mutex.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);
}
