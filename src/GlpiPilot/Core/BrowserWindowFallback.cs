using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace GlpiPilot.Core;

// Repli de présentation pour les navigateurs qui ne parlent pas CDP, c'est-à-dire Firefox.
// Il ne touche que les fenêtres appartenant au build Firefox embarqué dans le pack : le Firefox
// installé par l’utilisateur (chemin différent) n’est jamais énuméré ni réduit.
internal static class BrowserWindowFallback
{
    private const int SW_RESTORE = 9, SW_SHOWMINNOACTIVE = 7;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    public static bool TrySetWindow(string expectedTitle, bool restore)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(expectedTitle)) return false;
        var root = BrowserChannels.BundledFirefoxDirectory();
        if (root is null) return false;
        bool IsBundledWindow(IntPtr handle)
        {
            var executable = WindowExecutablePath(handle);
            return executable != null &&
                (executable.Equals(Path.Combine(root, "firefox", "firefox.exe"), StringComparison.OrdinalIgnoreCase)
                || executable.Equals(Path.Combine(root, "firefox.exe"), StringComparison.OrdinalIgnoreCase));
        }
        bool Matches(IntPtr handle)
        {
            if (!Native.IsWindowVisible(handle) || !IsBundledWindow(handle)) return false;
            var caption = Caption(handle);
            return caption.Equals(expectedTitle, StringComparison.Ordinal)
                || caption.StartsWith(expectedTitle + " — ", StringComparison.Ordinal)
                || caption.StartsWith(expectedTitle + " - ", StringComparison.Ordinal);
        }
        IntPtr match = IntPtr.Zero;
        foreach (var handle in TopLevelWindows())
        {
            if (!Matches(handle)) continue;
            // Une deuxième correspondance rend le ciblage ambigu, notamment pendant le SSO.
            if (match != IntPtr.Zero) return false;
            match = handle;
        }
        if (match == IntPtr.Zero || !Matches(match)) return false;
        if (!restore && Native.IsIconic(match)) return true;
        return Native.ShowWindow(match, restore ? SW_RESTORE : SW_SHOWMINNOACTIVE);
    }

    private static IEnumerable<IntPtr> TopLevelWindows()
    {
        var handles = new List<IntPtr>();
        Native.EnumWindows((handle, _) => { handles.Add(handle); return true; }, IntPtr.Zero);
        return handles;
    }

    private static string? WindowExecutablePath(IntPtr handle)
    {
        Native.GetWindowThreadProcessId(handle, out var processId);
        if (processId == 0) return null;
        var process = Native.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process == IntPtr.Zero) return null;
        try
        {
            var buffer = new StringBuilder(1024);
            var length = buffer.Capacity;
            return Native.QueryFullProcessImageName(process, 0, buffer, ref length) ? buffer.ToString(0, length) : null;
        }
        catch (Win32Exception) { return null; }
        finally { Native.CloseHandle(process); }
    }

    private static string Caption(IntPtr handle)
    {
        var length = Native.GetWindowTextLength(handle);
        if (length <= 0) return "";
        var buffer = new StringBuilder(length + 1);
        Native.GetWindowText(handle, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    private static class Native
    {
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int command);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int capacity);
        [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int capacity);
    }
}
