using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LiveSubs.Engines.Audio;

/// <summary>One look at the running processes: which exe each one is and who started it.</summary>
internal sealed unsafe partial class ProcessTree
{
    private const string WebView = "msedgewebview2.exe";

    private readonly Dictionary<int, (int Parent, string Exe)> _all;

    internal ProcessTree(Dictionary<int, (int Parent, string Exe)> all) => _all = all;

    public static ProcessTree Now()
    {
        var all = new Dictionary<int, (int, string)>();
        nint snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
        if (snapshot == -1) throw new Win32Exception();
        try
        {
            var entry = new ProcessEntry { Size = (uint)sizeof(ProcessEntry) };
            for (bool ok = Process32FirstW(snapshot, &entry); ok; ok = Process32NextW(snapshot, &entry))
                all[(int)entry.ProcessId] = ((int)entry.ParentProcessId, new string(entry.ExeFile));
        }
        finally { CloseHandle(snapshot); }
        return new ProcessTree(all);
    }

    public string? ExeOf(int pid) => _all.TryGetValue(pid, out var p) ? p.Exe : null;

    /// <summary>The process and everything above it, nearest first. Windows reuses numbers, so a circle is possible; it stops there.</summary>
    public IEnumerable<int> WithParents(int pid)
    {
        var seen = new HashSet<int>();
        while (pid != 0 && _all.TryGetValue(pid, out var p) && seen.Add(pid))
        {
            yield return pid;
            pid = p.Parent;
        }
    }

    /// <summary>Browsers run many processes with one name; these are the topmost ones, whose tree holds all the sound.</summary>
    public IReadOnlyList<int> Roots(string exe) =>
        [.. _all.Where(p => Same(p.Value.Exe, exe)).Select(p => RootOf(p.Key)).Distinct().Order()];

    /// <summary>The app a person would name. Many apps play sound through a shared web component, so look above it.</summary>
    public string? AppOf(int pid) => WithParents(pid).Select(ExeOf).FirstOrDefault(exe => !Same(exe, WebView)) ?? ExeOf(pid);

    private int RootOf(int pid) => WithParents(pid).TakeWhile(p => Same(_all[p].Exe, _all[pid].Exe)).Last();

    private static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Full path of the exe, or null when Windows doesn't tell.</summary>
    public static string? PathOf(int pid)
    {
        nint process = OpenProcess(QueryLimitedInformation, 0, (uint)pid);
        if (process == 0) return null;
        try
        {
            uint length = 1024;
            char* buffer = stackalloc char[(int)length];
            return QueryFullProcessImageNameW(process, 0, buffer, &length) != 0 ? new string(buffer, 0, (int)length) : null;
        }
        finally { CloseHandle(process); }
    }

    private const uint SnapProcess = 2, QueryLimitedInformation = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public nuint DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int BasePriority;
        public uint Flags;
        public fixed char ExeFile[260];
    }

    [LibraryImport("kernel32", SetLastError = true)]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint pid);
    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32FirstW(nint snapshot, ProcessEntry* entry);
    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32NextW(nint snapshot, ProcessEntry* entry);
    [LibraryImport("kernel32")]
    private static partial nint OpenProcess(uint access, int inherit, uint pid);
    [LibraryImport("kernel32")]
    private static partial int QueryFullProcessImageNameW(nint process, uint flags, char* name, uint* size);
    [LibraryImport("kernel32")]
    private static partial int CloseHandle(nint handle);
}
