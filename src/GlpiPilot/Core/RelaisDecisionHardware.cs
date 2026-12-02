using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GlpiPilot.Core;

internal static class RelaisDecisionHardware
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus { public uint Size, Load; public ulong Physical, FreePhysical, Page, FreePage, Virtual, FreeVirtual, Extended; }
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus value);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public uint Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string RegistryKey;
    }
    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? name, uint index, ref DisplayDevice device, uint flags);

    /// <summary>Installed and currently free physical memory in bytes. Zero when the platform does not report it.</summary>
    internal static (long Total, long Available) Memory()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatus { Size = (uint)Marshal.SizeOf<MemoryStatus>() };
            return GlobalMemoryStatusEx(ref status) ? ((long)status.Physical, (long)status.FreePhysical) : (0, 0);
        }
        // The application ships for Windows. Other systems only run the checks.
        var info = GC.GetGCMemoryInfo();
        return (info.TotalAvailableMemoryBytes, Math.Max(0, info.TotalAvailableMemoryBytes - info.MemoryLoadBytes));
    }

    internal static (string Memory, List<string> Devices) Detect()
    {
        var devices = new List<string>();
        var memory = ""; var cpu = RuntimeInformation.ProcessArchitecture.ToString();
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            cpu = (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? cpu;
            var (total, available) = Memory();
            if (total > 0)
                memory = $"{total / (1024d*1024*1024):0.#} Gio de RAM, dont {available / (1024d*1024*1024):0.#} Gio disponibles.";
            var monitorNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (uint index=0; index<64; index++)
            {
                var adapter = new DisplayDevice {Size = (uint)Marshal.SizeOf<DisplayDevice>()};
                if (!EnumDisplayDevices(null,index,ref adapter,0)) break;
                // Mirroring and remote display drivers are not local graphics hardware.
                if ((adapter.Flags & (8u | 0x04000000u)) == 0 && !string.IsNullOrWhiteSpace(adapter.Description))
                    monitorNames.Add(adapter.Description.Trim());
            }
            devices.AddRange(monitorNames.Select(n => "Graphiques · " + n));
        }
        devices.Insert(0, $"CPU · {cpu} · {Environment.ProcessorCount} processeurs logiques");
        return (memory, devices);
    }
}
