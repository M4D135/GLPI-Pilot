using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace GlpiPilot.Core;

/// <summary>Exact process birth identity, including on Linux where .NET converts boot time with a separately measured clock offset.</summary>
internal static class RelaisWorkerLifetime
{
    internal static long Stamp(Process process)
    {
        if (!OperatingSystem.IsLinux()) return process.StartTime.ToUniversalTime().Ticks;
        // proc(5): field 22 is the process start time in clock ticks since boot. The command in parentheses may contain spaces.
        var stat = File.ReadAllText("/proc/" + process.Id.ToString(CultureInfo.InvariantCulture) + "/stat");
        int end = stat.LastIndexOf(") ", StringComparison.Ordinal);
        var fields = end < 0 ? [] : stat[(end + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length <= 19 || !long.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out long born) || born < 0)
            throw new IOException("L’identité exacte du processus parent n’est pas lisible.");
        return born;
    }
}
