using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GlpiPilot.Core;

/// <summary>A private child of the application and all that it starts. On Windows they are in one job that ends with the application,
/// whatever ends it. The child gets the environment it is given and no other variable.</summary>
internal sealed class RelaisHarnessChild : IDisposable
{
    private readonly Process process;
    private readonly SafeFileHandle? job;
    private int ended;

    private RelaisHarnessChild(Process process, SafeFileHandle? job) => (this.process, this.job) = (process, job);

    internal Stream Input => process.StandardInput.BaseStream;
    internal Stream Output => process.StandardOutput.BaseStream;
    internal int Id { get; private init; }
    // Read only the processor time of our own llama-server child.
    internal long? CpuMilliseconds
    {
        get
        {
            try { process.Refresh(); return (long)process.TotalProcessorTime.TotalMilliseconds; }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException) { return null; }
        }
    }
    internal bool Alive
    {
        get { try { return ended == 0 && !process.HasExited; } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { return false; } }
    }

    /// <summary>Its standard output is for the caller to read, or drained here with its errors: both may quote a ticket.</summary>
    internal static RelaisHarnessChild Start(string executable, IEnumerable<string> arguments, string directory, IReadOnlyDictionary<string, string> environment, bool drained = false, RelaisHarnessEngineDiagnostics? diagnostics = null)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false) // No preamble in the pipe, even on a UTF-16 console.
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment.Clear();
        foreach (var (name, value) in environment) start.Environment[name] = value;
        var job = OperatingSystem.IsWindows() ? CreateJob() : null;
        Process? child = null;
        try
        {
            child = Process.Start(start) ?? throw new IOException("OpenCode ou son moteur local n’a pas démarré.");
            // Never a child that could outlive the application.
            if (job is not null && OperatingSystem.IsWindows() && !AssignProcessToJobObject(job, child.SafeHandle))
                throw new IOException("OpenCode ou son moteur local n’a pas pu être rattaché à l’application.", new Win32Exception(Marshal.GetLastPInvokeError()));
            var owned = new RelaisHarnessChild(child, job) { Id = child.Id };
            _ = diagnostics?.DrainAsync(child.StandardError.BaseStream) ?? DrainAsync(child.StandardError.BaseStream);
            if (drained) { _ = DrainAsync(child.StandardOutput.BaseStream); child.StandardInput.Close(); }
            return owned;
        }
        catch
        {
            if (child is not null) { Kill(child); child.Dispose(); }
            job?.Dispose();
            throw;
        }
    }

    private static async Task DrainAsync(Stream stream)
    {
        try { await stream.CopyToAsync(Stream.Null).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }

    /// <summary>Whether a process was started by this child, so that nothing else may speak for it. Known on Windows only.</summary>
    internal bool Owns(int processId)
    {
        if (!OperatingSystem.IsWindows() || job is null) return true;
        using var handle = OpenProcess(0x1000, false, processId); // PROCESS_QUERY_LIMITED_INFORMATION
        return !handle.IsInvalid && IsProcessInJob(handle, job, out bool member) && member;
    }

    internal Task ExitedAsync(CancellationToken ct) => process.WaitForExitAsync(ct);

    /// <summary>Closes its input and gives it a moment to end by itself, then ends it with all that it started.</summary>
    internal void Stop(TimeSpan grace)
    {
        if (ended != 0) return;
        try { process.StandardInput.Close(); } catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException) { }
        try { if (grace > TimeSpan.Zero) process.WaitForExit((int)grace.TotalMilliseconds); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
        Dispose();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref ended, 1) != 0) return;
        Kill(process);
        // What the child started and left behind ends with the job.
        if (job is not null && OperatingSystem.IsWindows()) { TerminateJobObject(job, 1); Emptied(job, TimeSpan.FromSeconds(2)); }
        job?.Dispose();
        try { process.WaitForExit(2000); } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
        process.Dispose();
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException) { }
    }

    /// <summary>Ending a job does not wait for its processes, and the files they hold stay held until they are gone: the folder of the
    /// component could not be deleted.</summary>
    [SupportedOSPlatform("windows")]
    private static void Emptied(SafeFileHandle job, TimeSpan limit)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < limit; Thread.Sleep(20))
            if (!QueryInformationJobObject(job, 1, out var counted, Marshal.SizeOf<Accounting>(), IntPtr.Zero) || counted.ActiveProcesses == 0) return;
    }

    [SupportedOSPlatform("windows")]
    private static SafeFileHandle CreateJob()
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        var limits = new ExtendedLimits { LimitFlags = 0x2000 | 0x400 }; // KILL_ON_JOB_CLOSE, and no crash dialog: DIE_ON_UNHANDLED_EXCEPTION
        if (!job.IsInvalid && SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<ExtendedLimits>())) return job;
        var error = new Win32Exception(Marshal.GetLastPInvokeError());
        job.Dispose();
        throw new IOException("Windows n’a pas permis d’isoler OpenCode et son moteur local.", error);
    }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, x64.
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public long PerProcessUserTime, PerJobUserTime;
        public uint LimitFlags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadTransfers, WriteTransfers, OtherTransfers;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedLimits limits, int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
    // JOBOBJECT_BASIC_ACCOUNTING_INFORMATION.
    [StructLayout(LayoutKind.Sequential)]
    private struct Accounting
    {
        public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }

    [DllImport("kernel32.dll")]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int kind, out Accounting information, int length, IntPtr returned);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, out bool member);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);
}
