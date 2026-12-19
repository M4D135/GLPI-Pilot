using System.Text;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

public static class TicketLibrarySearch
{
    public const int MaximumPageSize = 100;
    internal const int ChunkCharacters = 3000;

    /// <summary>A whole numeric query can identify a ticket without rounding a large ID.</summary>
    internal static string NumericIdentifier(string text)
    {
        var value = text.Trim();
        return value.Length is > 0 and <= 20 && value.All(char.IsAsciiDigit) ? value.TrimStart('0') : "";
    }

    /// <summary>Only literal Unicode word tokens reach MATCH; caller text cannot become FTS syntax.</summary>
    internal static string MatchQuery(string text) => string.Join(" OR ", MatchTokens(text).Select(QuoteTerm));

    internal static string[] MatchTokens(string text)
    {
        if (text.Length > 4000) throw new ArgumentException("La recherche est limitée à 4 000 caractères.");
        return Regex.Matches(text.Normalize(NormalizationForm.FormC), @"[\p{L}\p{N}]{2,64}|\p{N}")
            .Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToArray();
    }

    internal static string QuoteTerm(string term) => "\"" + term.Replace("\"", "\"\"") + "\"";

    // A row of a form or of the log of changes is shorter than this. A description, a note or a comment is longer.
    private const int SharedRowCharacters = 200;

    internal static IEnumerable<TicketLibraryCitation> Chunks(TicketLibraryDocument document) => Chunks(document, true);

    internal static IEnumerable<TicketLibraryCitation> Chunks(TicketLibraryDocument document, bool includeMetadata)
    {
        var ordinal = 0;
        var history = TicketLibraryHistory.Read(document);
        TicketLibraryCitation Citation(string section, string sectionKey, int row, string excerpt, bool solution = false, bool publicSolution = false, bool administrative = false) => new()
        {
            ChunkKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(document.Key + "\n" + document.ContentHash + "\n" + (ordinal++).ToString(System.Globalization.CultureInfo.InvariantCulture)))).ToLowerInvariant(),
            Key = document.Key, Ticket = document.Seed.Ticket, Section = section, SectionKey = sectionKey, Row = row,
            Excerpt = excerpt, Url = document.Seed.Ticket.Url, ObservedAt = document.ReadAt ?? document.Seed.ObservedAt,
            IsSolution = solution, IsPublicSolution = publicSolution, IsAdministrativeClosure = administrative,
            Current = document.DetailsCurrent, ContentHash = document.ContentHash
        };
        foreach (var part in Parts(document.Seed.Ticket.Id + "\n" + document.Seed.Title + "\n" + document.Seed.Category)) yield return Citation("Index GLPI", "index", -1, part);
        // GLPI shows dozens of short rows per ticket outside its chronology: the fields of the form, the links, the log of changes.
        // One vector each repeated the title for every row, multiplied the work of the processor and buried the discussion.
        // Neighbours of one table share a passage. A long row, such as the description, keeps its own.
        var shared = new StringBuilder();
        foreach (var section in document.Detail?.Sections ?? [])
        {
            var firstRow = 0;
            for (var rowIndex = 0; rowIndex < section.Data.Rows.Count; rowIndex++)
            {
                var row = section.Data.Rows[rowIndex];
                var isSolution = document.Seed.StatusCode is 5 or 6 && document.DetailsCurrent && document.DetailComplete
                    && section.Kind == "timeline" && row.Length > 3 && string.Equals(row[0], "Solution", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(row[3]);
                var text = isSolution ? row[3] : string.Join("\n", row.Select((value, index) => string.IsNullOrWhiteSpace(value) ? ""
                    : index < section.Data.Headers.Count ? section.Data.Headers[index] + ": " + value : value).Where(s => s.Length > 0));
                var administrative = isSolution && RelaisAdministrativeClosure.Only(text);
                isSolution &= !administrative;
                var publicSolution = isSolution && IsExplicitlyPublicSolution(section.Data.Headers, row);
                // BGE windows overlap within the original event, even across the
                // full-text index's fragment boundaries. Keep the same evidence rules.
                if (!includeMetadata)
                {
                    if (section.Kind != "timeline" && text.Length <= SharedRowCharacters)
                    {
                        if (string.IsNullOrWhiteSpace(text)) continue;
                        if (shared.Length > 0 && shared.Length + 1 + text.Length > TicketLibraryStore.PassageCharacters)
                        {
                            yield return Citation(section.Name, section.TabKey, firstRow, shared.ToString());
                            shared.Clear();
                        }
                        if (shared.Length == 0) firstRow = rowIndex; else shared.Append('\n');
                        shared.Append(text);
                        continue;
                    }
                    var entry = Citation(section.Name, section.TabKey, rowIndex, text, isSolution, publicSolution, administrative);
                    history.Classify(entry);
                    if (section.Kind == "timeline" && row.Length > 3 && !string.IsNullOrWhiteSpace(row[3]))
                    {
                        entry.Excerpt = row[3];
                        entry.Section = row[0];
                    }
                    if (!string.IsNullOrWhiteSpace(entry.Excerpt)) yield return entry;
                    continue;
                }
                foreach (var part in Parts(text))
                {
                    var citation = Citation(section.Name, section.TabKey, rowIndex, part, isSolution, publicSolution, administrative);
                    history.Classify(citation);
                    yield return citation;
                }
            }
            if (shared.Length == 0) continue;
            yield return Citation(section.Name, section.TabKey, firstRow, shared.ToString());
            shared.Clear();
        }
        if (includeMetadata)
            foreach (var citation in TicketLibraryKnowledge.SupplementalChunks(document)) yield return citation;
    }

    // Older indexes marked every GLPI Solution row as a remedy. Recheck the whole row,
    // since a technical action can be in a different fragment from the closure formula.
    internal static void RecheckSolution(TicketLibraryDocument document, TicketLibraryCitation citation)
    {
        if (!citation.IsSolution) return;
        var row = TimelineRow(document, citation);
        var text = row is { Length: > 3 } && "Solution".Equals(row[0], StringComparison.OrdinalIgnoreCase) ? row[3] : citation.Excerpt;
        if (!RelaisAdministrativeClosure.Only(text)) return;
        citation.IsAdministrativeClosure = true;
        citation.IsSolution = citation.IsPublicSolution = false;
    }

    internal static string[]? TimelineRow(TicketLibraryDocument document, TicketLibraryCitation citation) =>
        document.Detail?.Sections.FirstOrDefault(s => s.Kind == "timeline" && s.Name == citation.Section && s.TabKey == citation.SectionKey)
            ?.Data.Rows.ElementAtOrDefault(citation.Row);

    internal static bool IsExplicitlyPublicSolution(IReadOnlyList<string> headers, IReadOnlyList<string> row) =>
        row.Count > 0 && row[0].Equals("Solution", StringComparison.OrdinalIgnoreCase) && IsExplicitlyPublic(headers, row);

    internal static bool IsExplicitlyPublicHistory(IReadOnlyList<string> headers, IReadOnlyList<string> row) =>
        row.Count > 0 && row[0] is ("Suivi" or "Tâche") && IsExplicitlyPublic(headers, row);

    private static bool IsExplicitlyPublic(IReadOnlyList<string> headers, IReadOnlyList<string> row)
    {
        // The native GLPI timeline reader owns this column. Old captures have no audience
        // field. Neither a ticket body nor a footer mentioning "Public" is an access grant.
        if (headers.Count < 6 || row.Count < 6 || headers[0] != "Type" || headers[3] != "Contenu"
            || headers[4] != "Informations" || headers[5] != "Visibilité"
            || !row[5].Equals("Publique", StringComparison.Ordinal) || headers.Skip(6).Any(h => h.Equals("Visibilité", StringComparison.OrdinalIgnoreCase))) return false;
        return !row[4].Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(s => s.Equals("Privé", StringComparison.OrdinalIgnoreCase) || s.Equals("Private", StringComparison.OrdinalIgnoreCase));
    }

    internal static IEnumerable<string> Parts(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) yield break;
        for (var offset = 0; offset < text.Length;)
        {
            var length = Math.Min(ChunkCharacters, text.Length - offset);
            if (offset + length < text.Length && char.IsHighSurrogate(text[offset + length - 1])) length--;
            yield return text.Substring(offset, length);
            offset += length;
        }
    }
}
