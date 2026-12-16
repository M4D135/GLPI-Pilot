using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GlpiPilot.Core;

// Windows x64 only. Aggregate simultaneous samples, never a sum of unrelated lifetime peaks.
// No process or adapter name, PID or path leaves the sampler.
internal sealed class RelaisBenchResources : IDisposable
{
    internal sealed record Sample(long? Ram, long? Video, int Processus, int Inaccessibles);
    private readonly object gate = new();
    private readonly System.Threading.Timer timer;
    private readonly Sample first;
    private IntPtr query, counter;
    private long? ram, video;
    private int count, incomplete;
    private bool closed;
    internal RelaisBenchResources()
    {
        if (OperatingSystem.IsWindows() && IntPtr.Size == 8)
        {
            try
            {
                if (PdhOpenQueryW(null, IntPtr.Zero, out query) == 0 &&
                    PdhAddEnglishCounterW(query, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out counter) == 0)
                    PdhCollectQueryData(query);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { counter = IntPtr.Zero; }
        }
        first = Take();
        timer = new(_ => { if (!Monitor.TryEnter(gate)) return; try { if (!closed) Take(); } finally { Monitor.Exit(gate); } }, null, 500, 500);
    }

    private Sample Take()
    {
        var ids = new HashSet<int> { Environment.ProcessId };
        bool full = false;
        int missing = 0;
        long bytes = 0;
        long? gpu = null;
        try
        {
            if (OperatingSystem.IsWindows() && IntPtr.Size == 8)
            {
                // PROCESSENTRY32W on x64. Only process IDs and parent links are read.
                var snapshot = CreateToolhelp32Snapshot(2, 0);
                if (snapshot != new IntPtr(-1))
                {
                    var buffer = Marshal.AllocHGlobal(568);
                    try
                    {
                        Marshal.WriteInt32(buffer, 568);
                        var links = new List<(int Child, int Parent)>();
                        for (bool ok = Process32FirstW(snapshot, buffer); ok; ok = Process32NextW(snapshot, buffer))
                            links.Add((Marshal.ReadInt32(buffer, 8), Marshal.ReadInt32(buffer, 32)));
                        full = links.Any(x => x.Child == Environment.ProcessId);
                        int prior;
                        do
                        {
                            prior = ids.Count;
                            foreach (var link in links) if (ids.Contains(link.Parent)) ids.Add(link.Child);
                        } while (ids.Count > prior);
                    }
                    finally { Marshal.FreeHGlobal(buffer); CloseHandle(snapshot); }
                }
            }
            foreach (var id in ids)
            {
                try { using var process = Process.GetProcessById(id); bytes += process.WorkingSet64; }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { missing++; }
            }
            if (full) gpu = Video(ids);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException) { full = false; }
        count++;
        if (!full || missing != 0) incomplete++;
        long? memory = full && missing == 0 ? bytes : null;
        if (memory.HasValue) ram = Math.Max(ram ?? 0, bytes);
        if (gpu.HasValue) video = Math.Max(video ?? 0, gpu.Value);
        return new(memory, gpu, ids.Count, missing);
    }

    private long? Video(HashSet<int> ids)
    {
        if (counter == IntPtr.Zero || PdhCollectQueryData(query) != 0) return null;
        uint size = 0, items = 0;
        const uint large = 0x400;
        PdhGetFormattedCounterArrayW(counter, large, ref size, ref items, IntPtr.Zero);
        if (size == 0 || size > 8388608) return null;
        var block = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, large, ref size, ref items, block) != 0 || items > size / 24) return null;
            long? sum = null;
            for (int i = 0; i < items; i++)
            {
                var item = IntPtr.Add(block, 24 * i);
                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                if (name is null || !name.StartsWith("pid_", StringComparison.OrdinalIgnoreCase) || name.IndexOf('_', 4) is not > 4) continue;
                if (!int.TryParse(name.AsSpan(4, name.IndexOf('_', 4) - 4), out int id) || !ids.Contains(id)) continue;
                if (Marshal.ReadInt32(item, 8) is not (0 or 1)) return null;
                sum = (sum ?? 0) + Math.Max(0, Marshal.ReadInt64(item, 16));
            }
            return sum;
        }
        finally { Marshal.FreeHGlobal(block); }
    }

    internal object Finish(int loadFailures)
    {
        lock (gate)
        {
            var last = Take();
            closed = true;
            return new { avant = first, apres = last, picRam = ram, picVideo = video, echantillons = count,
                incomplets = incomplete, echecsChargement = loadFailures };
        }
    }

    internal static object Disk(string model)
    {
        long? Size(RelaisModelFile entry)
        {
            try
            {
                var path = RelaisModelCatalog.WeightsPath(RelaisModelCatalog.PackDirectory, entry);
                return path is null ? null : entry.Files.Sum(f => new FileInfo(Path.Combine(Path.GetDirectoryName(path)!, f.FileName)).Length);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
        return new { modele = Size(RelaisModelCatalog.Language(model)), bge = Size(RelaisModelCatalog.Meaning), reclasseur = Size(RelaisModelCatalog.Ranking) };
    }

    public void Dispose()
    {
        lock (gate)
        {
            closed = true; timer.Dispose();
            if (query != IntPtr.Zero) { PdhCloseQuery(query); query = IntPtr.Zero; }
        }
    }

    [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint id);
    [DllImport("kernel32.dll")] private static extern bool Process32FirstW(IntPtr handle, IntPtr entry);
    [DllImport("kernel32.dll")] private static extern bool Process32NextW(IntPtr handle, IntPtr entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint PdhOpenQueryW(string? path, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, ref uint count, IntPtr block);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
}
