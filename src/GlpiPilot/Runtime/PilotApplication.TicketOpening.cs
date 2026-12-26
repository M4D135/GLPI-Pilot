using System.IO;
using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    /// <summary>
    /// Opens the ticket the person named. The number wins over the row: a list refreshed since the click moves
    /// rows, never numbers, and a note must not land on the ticket that took the place of the requested one.
    /// </summary>
    private async Task<object?> WorkTicketOpenAsync(JsonElement a, CancellationToken ct)
    {
        var doc = WorkDocument().Copy(); var number = "";
#if GLPI_PILOT_RUST
        var requested = Text(a, "ticketId", 40);
        if (requested.Length > 0 && (number = RustDesktop.Call<string>(new { kind = "number", text = requested })).Length == 0)
#else
        if (Text(a, "ticketId", 40) is { Length: > 0 } requested && !TicketNumber.TryParse(requested, out number))
#endif
            throw new InvalidDataException("Ce numéro de ticket n’est pas valide.");
        PersonalTicket p; int? row = null;
        if (a.TryGetProperty("ticketKey", out _))
        {
            var known = WorkPersonal(a);
            if (number.Length > 0 && known.Id != number) throw new InvalidOperationException("Ce dossier conservé n’est pas celui du ticket " + number + ".");
            p = WorkplaceStore.Remember(doc, new(known.Id, known.Url), known.Title);
        }
        else
        {
            var column = number.Length > 0 && Result is not null ? WorkNumberColumn(Result) : -1;
            if (column >= 0) row = WorkRowOf(number, column, a.TryGetProperty("rowIndex", out var hint) && hint.TryGetInt32(out var index) ? index : -1);
            else if (a.TryGetProperty("rowIndex", out _))
            {
                CheckRevision(a); var data = RequireResult();
                if (data.Rows.Count == 0) throw new InvalidOperationException("Le relevé ne contient aucune ligne.");
                row = Number(a, "rowIndex", -1, 0, data.Rows.Count - 1);
            }
            else if (number.Length == 0) throw new InvalidDataException("Indiquez le ticket à ouvrir.");
            p = row is int listed ? WorkRememberRow(doc, listed) : WorkRememberNumber(doc, number, column);
        }
        await WorkLoadCachedTicketAsync(p, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested(); WorkSave(doc); return WorkTicketView(p.Key, row, number);
    }

    private int WorkNumberColumn(ExtractionResult data)
    {
        var settings = WorkTicketReferenceSettings();
        return settings.TicketDetails.IdColumn.Length > 0 ? data.Headers.IndexOf(settings.TicketDetails.IdColumn)
            : DashboardService.ResolveColumns(data.Headers, settings.Dashboard).FirstOrDefault(c => c.Role == "id")?.Index ?? -1;
    }

    private (ExtractionResult Data, string Culture, string[] Types)? _recordColumnTypes;

    private string[] RecordColumnTypes(ExtractionResult data, string culture)
    {
        if (_recordColumnTypes is { } known && ReferenceEquals(known.Data, data) && known.Culture == culture) return known.Types;
        var info = System.Globalization.CultureInfo.GetCultureInfo(culture);
        var types = Enumerable.Range(0, data.Headers.Count).Select(column => PreviewSortKeys.DetectType(data, column, info)).ToArray();
        _recordColumnTypes = (data, culture, types);
        return types;
    }

    /// <summary>Real dates and numbers for Excel, only in columns that hold them. A number that identifies something stays text.</summary>
    private Func<int, string, object?> RecordCellValues(ExtractionResult data)
    {
        var settings = EffectiveSettings.Dashboard; var culture = System.Globalization.CultureInfo.GetCultureInfo(settings.DateCulture);
        var types = Enumerable.Range(0, data.Headers.Count).Select(column => PreviewSortKeys.DetectType(data, column, culture)).ToArray();
        var number = WorkNumberColumn(data);
        return (column, value) => PreviewSortKeys.ExcelValue(value, column == number ? "text" : types[column], culture);
    }

    /// <summary>Where the asked numbers are now, so that a selection follows its tickets after a collection.</summary>
    private Dictionary<string, int>? RecordNumberRows(JsonElement args, ExtractionResult data)
    {
        if (!args.TryGetProperty("numbers", out var asked)) return null;
        var wanted = Read<string[]>(asked).ToHashSet(StringComparer.Ordinal); var column = WorkNumberColumn(data);
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        if (wanted.Count == 0 || column < 0) return found;
#if GLPI_PILOT_RUST
        return RustDesktop.NumberRows(data.Rows, column, wanted);
#else
        for (var index = 0; index < data.Rows.Count; index++)
            if (column < data.Rows[index].Length && TicketNumber.TryParse(data.Rows[index][column], out var number) && wanted.Contains(number)) found.TryAdd(number, index);
        return found;
#endif
    }

    private int? WorkRowOf(string number, int column, int hint)
    {
        var rows = RequireResult().Rows;
#if GLPI_PILOT_RUST
        return RustDesktop.Locate(rows, column, number, hint, index =>
            _simulationReferences.TryGetValue(index, out var simulated) ? simulated.Id : null);
#else
        // A simulated file can hold the same number twice; its rows then carry a reference of their own.
        bool Holds(int index) => index >= 0 && index < rows.Count && (column < rows[index].Length && TicketNumber.Same(rows[index][column], number)
            || _simulationReferences.TryGetValue(index, out var simulated) && simulated.Id == number);
        if (Holds(hint)) return hint;
        for (var index = 0; index < rows.Count; index++) if (Holds(index)) return index;
        return null;
#endif
    }

    private PersonalTicket WorkRememberRow(WorkplaceDocument doc, int index)
    {
        var data = RequireResult(); var settings = WorkTicketReferenceSettings();
        var reference = IsSimulationInstance ? SimulationReference(index) : TicketReferenceResolver.Resolve(data, data.Rows[index], settings);
        var title = DashboardService.ResolveColumns(data.Headers, settings.Dashboard).FirstOrDefault(c => c.Role == "title")?.Index;
        return WorkplaceStore.Remember(doc, reference, title is int cell && cell < data.Rows[index].Length ? data.Rows[index][cell] : "Ticket " + reference.Id);
    }

    /// <summary>A number absent from the list: a dossier already kept, or a direct reading of the same GLPI.</summary>
    private PersonalTicket WorkRememberNumber(WorkplaceDocument doc, string number, int column)
    {
        TicketReference? reference = null;
        if (Result is { } data && column >= 0 && !IsSimulationInstance && !IsFileSource)
        {
            var row = Enumerable.Repeat("", data.Headers.Count).ToArray(); row[column] = number;
            reference = TicketReferenceResolver.Resolve(data, row, WorkTicketReferenceSettings());
        }
        var known = doc.Tickets.Where(t => reference is null ? t.Id == number : t.Key == WorkplaceStore.TicketKey(reference)).Take(2).ToArray();
        if (known.Length == 1) return WorkplaceStore.Remember(doc, new(known[0].Id, known[0].Url), known[0].Title);
        if (known.Length > 1) throw new InvalidOperationException("Plusieurs GLPI ont un ticket " + number + ". Ouvrez-le depuis « Dossiers conservés ».");
        if (reference is null || IsCachedSource || IsHistorical) throw new InvalidOperationException("Le ticket " + number + " n’est pas dans cette liste.");
        return WorkplaceStore.Remember(doc, reference, "Ticket " + reference.Id);
    }
}
