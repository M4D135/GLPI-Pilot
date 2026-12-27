#if GLPI_PILOT_RUST
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace GlpiPilot.Core;

/// <summary>In-process calls only. No shell, command-line data, external service or diagnostic payload.</summary>
internal static class RustInterop
{
    // Resolve only the library beside this executable. The native pointers to
    // embedded assets remain valid for the lifetime of this static binding.
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nuint Query([In] byte[] input, nuint length, [Out] byte[] output, nuint capacity);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nuint Resource([In] byte[] name, nuint length, out IntPtr data);

    private static readonly IntPtr Library = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory,
        OperatingSystem.IsWindows() ? "pilot_desktop.dll" : OperatingSystem.IsMacOS() ? "libpilot_desktop.dylib" : "libpilot_desktop.so"));
    private static readonly Query Dispatch = Marshal.GetDelegateForFunctionPointer<Query>(NativeLibrary.GetExport(Library, "pilot_desktop_v1"));
    private static readonly Resource Asset = Marshal.GetDelegateForFunctionPointer<Resource>(NativeLibrary.GetExport(Library, "pilot_asset_v1"));
    private static readonly JsonSerializerOptions Protocol = new(JsonSerializerDefaults.Web);

    internal static T Call<T>(object command)
    {
        var request = JsonSerializer.SerializeToUtf8Bytes(command, Protocol);
        var buffer = new byte[256];
        var n = Dispatch(request, (nuint)request.Length, buffer, (nuint)buffer.Length);
        if (n > (nuint)buffer.Length && n <= 1024 * 1024)
        {
            buffer = new byte[(int)n];
            n = Dispatch(request, (nuint)request.Length, buffer, n);
        }
        if (n == 0 || n > (nuint)buffer.Length) throw new InvalidDataException("Échange avec le moteur Rust invalide.");
        return JsonSerializer.Deserialize<T>(buffer.AsSpan(0, (int)n), Protocol)
            ?? throw new InvalidDataException("Réponse du moteur Rust absente.");
    }

    internal static byte[]? ReadAsset(string name)
    {
        var key = Encoding.UTF8.GetBytes(name);
        var length = Asset(key, (nuint)key.Length, out var address);
        if (length == 0 || address == IntPtr.Zero) return null;
        var bytes = new byte[checked((int)length)];
        Marshal.Copy(address, bytes, 0, bytes.Length);
        return bytes;
    }
}
#endif
