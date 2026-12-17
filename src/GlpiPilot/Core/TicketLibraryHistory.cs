namespace GlpiPilot.Core;

/// <summary>Technical evidence from a follow-up or task, separate from a GLPI Solution.
/// The indexed flags are hints only. Eligibility is derived again from the confirmed timeline.</summary>
internal sealed class TicketLibraryHistory
{
    private readonly Dictionary<(string Section, string Key, int Row), (string Kind, string Body)> _proofs = [];
    internal bool Any => _proofs.Count > 0;

    internal static TicketLibraryHistory Read(TicketLibraryDocument document)
    {
        var history = new TicketLibraryHistory();
        if (!TicketLibraryResolutionService.Eligible(document) || document.Conflicts != 0 ||
            document.Detail is not { } detail || detail.Tabs.Any(t => !t.Loaded)) return history;
        // A referenced attachment is intentionally not fetched. This advisory
        // does not invalidate a completely read, explicit public timeline.
        if (detail.Warnings.Any(warning => warning != TicketLibraryAcquisition.AttachmentsReferenced)) return history;
        var timeline = detail.Sections.Where(s => s.Kind == "timeline").ToList();
        if (timeline.Any(s => !s.Data.Complete || s.Data.Warnings.Count != 0)) return history;
        var candidates = new List<(TicketDetailSection Section, int Index, string[] Row)>();
        foreach (var section in timeline)
        for (var index = 0; index < section.Data.Rows.Count; index++)
        {
            var row = section.Data.Rows[index];
            if (row.Length <= 3) return history;
            if (row[3].Length is > 0 and <= BrowserService.RelaisEvidenceCharacters
                && TicketLibrarySearch.IsExplicitlyPublicHistory(section.Data.Headers, row)
                && RelaisHistoryProof.Confirmed(row[3]) && !RelaisAdministrativeClosure.Only(row[3]))
                candidates.Add((section, index, row));
        }
        if (candidates.Count == 0 || timeline.GroupBy(s => (s.Name, s.TabKey)).Any(group => group.Count() > 1)) return history;
        DateTime? lastDispute = null;
        foreach (var section in timeline)
        foreach (var row in section.Data.Rows)
        {
            if (BrowserService.Dispute(row[0], row[3], row.Length > 4 ? row[4] : "").Length == 0) continue;
            if (!TicketReadingService.TryDate(row[1], out var date)) return history;
            if (lastDispute is null || date > lastDispute.Value) lastDispute = date;
        }
        foreach (var (section, index, row) in candidates)
        {
            if (lastDispute is { } disputed && (!TicketReadingService.TryDate(row[1], out var date) || date <= disputed)) continue;
            history._proofs[(section.Name, section.TabKey, index)] = (row[0], row[3]);
        }
        return history;
    }

    // Keep the original fragment, key and FTS body on disk. Never quote labels, author or footer
    // as evidence. Older indexes have exactly the same fragments but no resolutionOrigin field.
    internal bool Classify(TicketLibraryCitation citation, bool bodyOnly = false)
    {
        citation.ResolutionOrigin = null;
        if (citation.IsSolution || citation.IsAdministrativeClosure ||
            !_proofs.TryGetValue((citation.Section, citation.SectionKey, citation.Row), out var proof)
            || !citation.Excerpt.StartsWith("Type: " + proof.Kind + "\n", StringComparison.Ordinal)
            || !citation.Excerpt.Contains("\nContenu: " + proof.Body, StringComparison.Ordinal)) return false;
        citation.ResolutionOrigin = proof.Kind;
        if (bodyOnly) citation.Excerpt = proof.Body;
        return true;
    }
}
