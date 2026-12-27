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

    internal static T Call<T>(object command) => Invoke<T>(command, 1024 * 1024);

    // Up to one million ordinals (seven digits and a delimiter each).
    internal static int[] Objections(object events) =>
        Invoke<int[]>(new { kind = "glpiObjections", events }, 8 * 1024 * 1024);

    private static T Invoke<T>(object command, nuint maximum)
    {
        var request = JsonSerializer.SerializeToUtf8Bytes(command, Protocol);
        var buffer = new byte[256];
        var n = Dispatch(request, (nuint)request.Length, buffer, (nuint)buffer.Length);
        if (n > (nuint)buffer.Length && n <= maximum)
        {
            buffer = new byte[(int)n];
            n = Dispatch(request, (nuint)request.Length, buffer, n);
        }
        if (n == 0 || n > (nuint)buffer.Length) throw new InvalidDataException("Échange avec le moteur Rust invalide.");
        return JsonSerializer.Deserialize<T>(buffer.AsSpan(0, (int)n), Protocol)
            ?? throw new InvalidDataException("Réponse du moteur Rust absente.");
    }

    // Network operations cannot use Dispatch's size-probe/retry protocol.
    private static class PublicSearch
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate nuint Get(uint provider, [In] byte[] query, nuint length, [Out] byte[] output, nuint capacity);
        internal static readonly Get Request = Marshal.GetDelegateForFunctionPointer<Get>(NativeLibrary.GetExport(Library, "pilot_public_get_v1"));
        internal static readonly SemaphoreSlim Slots = new(4);
    }

    internal static async Task<ReadOnlyMemory<byte>> PublicGetAsync(bool learn, string query, int limit, CancellationToken ct)
    {
        await PublicSearch.Slots.WaitAsync(ct).ConfigureAwait(false);
        // Keep the slot until the native call returns even if the caller cancels.
        return await Task.Run<ReadOnlyMemory<byte>>(() =>
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var input = Encoding.UTF8.GetBytes(query);
                var output = new byte[limit + 1];
                var count = PublicSearch.Request(learn ? 1u : 2u, input, (nuint)input.Length, output, (nuint)output.Length);
                return count > 0 && count <= (nuint)limit ? output.AsMemory(0, (int)count) : ReadOnlyMemory<byte>.Empty;
            }
            finally { PublicSearch.Slots.Release(); }
        }, CancellationToken.None).WaitAsync(ct).ConfigureAwait(false);
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int BrowserIo(int operation, IntPtr buffer, int capacity);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Authenticated(uint kind, BrowserIo io);
    private static readonly Authenticated Transfer = Marshal.GetDelegateForFunctionPointer<Authenticated>(
        NativeLibrary.GetExport(Library, "pilot_authenticated_v1"));

    // One native invocation per logical transfer, never a size probe. The
    // synchronous callback is rooted by the marshaler until Transfer returns.
    internal static int Download(bool knowledge, BrowserIo io) => Transfer(knowledge ? 2u : 1u, io);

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
