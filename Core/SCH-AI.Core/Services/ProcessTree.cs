using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SchAi.Core.Services;

internal static class ProcessTree
{
    public static async Task KillAsync(Process parent)
    {
        if (!OperatingSystem.IsWindows()) { if (!parent.HasExited) parent.Kill(true); return; }
        var descendants = new List<Process>();
        using var snapshot = CreateToolhelp32Snapshot(2, 0);
        var entry = new Entry { Size = (uint)Marshal.SizeOf<Entry>() };
        var map = new Dictionary<int, int>();
        if (!snapshot.IsInvalid && Process32First(snapshot, ref entry))
        {
            do { map[(int)entry.Id] = (int)entry.Parent; } while (Process32Next(snapshot, ref entry));
        }
        var owned = new HashSet<int> { parent.Id };
        bool added;
        do
        {
            added = false;
            foreach (var pair in map)
                if (!owned.Contains(pair.Key) && owned.Contains(pair.Value)) { owned.Add(pair.Key); added = true; }
        } while (added);
        foreach (var id in owned.Where(id => id != parent.Id))
        {
            try
            {
                var child = Process.GetProcessById(id);
                // PID reuse must not authorize killing an unrelated older process.
                if (child.StartTime >= parent.StartTime) descendants.Add(child); else child.Dispose();
            }
            catch (ArgumentException) { }
        }
        try
        {
            foreach (var child in descendants)
            {
                try { if (!child.HasExited) child.Kill(true); }
                catch (InvalidOperationException) when (child.HasExited) { }
            }
            if (!parent.HasExited) parent.Kill(true);
            await Task.WhenAll(descendants.Select(p => p.WaitForExitAsync())).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        finally { foreach (var child in descendants) child.Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Entry
    {
        public uint Size, Usage, Id;
        public UIntPtr Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint process);
    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32First(SafeFileHandle snapshot, ref Entry entry);
    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool Process32Next(SafeFileHandle snapshot, ref Entry entry);
}
