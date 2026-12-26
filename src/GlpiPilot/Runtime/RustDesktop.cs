#if GLPI_PILOT_RUST
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

/// <summary>In-process calls only. No shell, command-line data, external service or diagnostic payload.</summary>
internal static class RustDesktop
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

    internal sealed record Gate(bool Accepted, string? Reply);
    internal static Gate Admit(string source, string message, IEnumerable<string> operations) =>
        Call<Gate>(new { kind = "bridge", source, message, operations });

    // A single column crosses the boundary, in bounded batches. Never send
    // notes, titles or the original full workbook to identify a row.
    private const int Batch = 512;
    internal static IEnumerable<int> Matching(IEnumerable<string[]> rows, string query)
    {
        int offset=0;
        var chunk = new List<string[]>(Batch);
        int characters=0;
        foreach (var row in rows)
        {
            chunk.Add(row);
            characters += row.Sum(cell => cell?.Length ?? 0);
            if (chunk.Count < Batch && characters < 1_000_000) continue;
            foreach (var i in Call<int[]>(new { kind="search", query, rows=chunk })) yield return offset + i;
            offset += chunk.Count;
            chunk.Clear();
            characters=0;
        }
        if (chunk.Count > 0)
            foreach (var i in Call<int[]>(new { kind="search", query, rows=chunk })) yield return offset + i;
    }

    internal static int SourceIndex(AppSettings settings, string id, bool create)
    {
        int index=Call<int>(new { kind="sourceProfile", ids=settings.Sources.Select(s=>s.Id), id, create });
        if (index == -2) throw new InvalidDataException("Cent sources au maximum.");
        if (index < 0) throw new InvalidDataException("Source introuvable ou ambiguë.");
        return index;
    }
    private static string? Cell(string[] row, int column) => (uint)column < (uint)row.Length ? row[column] : null;
    internal static Dictionary<string, int> NumberRows(IReadOnlyList<string[]> rows, int column, HashSet<string> wanted)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var start = 0; start < rows.Count && result.Count < wanted.Count; start += Batch)
        {
            var cells = Enumerable.Range(start, Math.Min(Batch, rows.Count - start)).Select(i => Cell(rows[i], column));
            foreach (var (number, index) in Call<Dictionary<string, int>>(new { kind = "index", cells }))
                if (wanted.Contains(number)) result.TryAdd(number, start + index);
        }
        return result;
    }

    internal static int? Locate(IReadOnlyList<string[]> rows, int column, string number, int hint, Func<int,string?> simulation)
    {
        int Match(int start, int count)
        {
            var indices = Enumerable.Range(start, count);
            return Call<int>(new { kind = "locate", number, cells = indices.Select(i => Cell(rows[i],column)),
                simulated = indices.Select(simulation), hint = hint - start });
        }
        // The hinted duplicate takes precedence even if it is in a later batch.
        if ((uint)hint < (uint)rows.Count && Match(hint,1) == 0) return hint;
        for (var start = 0; start < rows.Count; start += Batch)
        {
            var found = Match(start, Math.Min(Batch, rows.Count - start));
            if (found >= 0) return start + found;
        }
        return null;
    }
}
#endif
