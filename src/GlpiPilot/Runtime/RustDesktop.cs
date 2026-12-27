#if GLPI_PILOT_RUST
using System.IO;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

internal static class RustDesktop
{
    internal static T Call<T>(object command) => RustInterop.Call<T>(command);
    internal static byte[]? ReadAsset(string name) => RustInterop.ReadAsset(name);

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

    internal readonly record struct DayFacts(bool Mine, bool? Active, bool Saved, bool Pinned, bool Queued,
        long? Reminder, long? Acknowledged, long? SnoozedUntil)
    {
        internal static DayFacts From(PersonalTicket p, bool mine = false, bool? active = null, bool saved = true) =>
            new(mine, active, saved, p.Pinned, p.QueueOrder.HasValue,
                p.ReminderAt?.UtcTicks, p.ReminderAcknowledgedAt?.UtcTicks, p.SnoozedUntil?.UtcTicks);
    }

    internal readonly record struct DayDecision(bool Visible, bool Due);

    internal static IEnumerable<(T Row, bool Due)> Day<T>(IEnumerable<T> rows, Func<T, DayFacts> describe,
        int scope, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var batch in rows.Chunk(Batch))
        {
            ct.ThrowIfCancellationRequested();
            var results = Call<DayDecision[]>(new { kind = "day", scope, now = now.UtcTicks, rows = batch.Select(describe) });
            if (results.Length != batch.Length) throw new InvalidDataException("Réponse de la journée incomplète.");
            for (int i = 0; i < results.Length; ++i)
                if (results[i].Visible) yield return (batch[i], results[i].Due);
        }
    }

    internal static TicketDailyBriefing.Changes[] Briefing(bool comparable, long now, TicketDailyBriefing.Facts[] rows) =>
        Call<TicketDailyBriefing.Changes[]>(new { kind = "briefing", comparable, now, rows });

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
