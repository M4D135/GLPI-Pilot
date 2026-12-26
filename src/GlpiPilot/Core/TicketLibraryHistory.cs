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
        if (!TicketLibraryResolutionService.Eligible(document)) return history;
        foreach (var (section, index, proof) in CheckedEvents(document))
            if (proof.HistoryResolution)
                history._proofs[(section.Name, section.TabKey, index)] = (proof.Event, proof.Body);
        return history;
    }

    // A ticket just read in GLPI is not yet a confirmed local archive. Apply the same
    // timeline rules to both, without relaxing the archive check in Read.
    private static IEnumerable<(TicketDetailSection Section, int Index, RelaisLiveEvidence Evidence)> CheckedEvents(TicketLibraryDocument document)
    {
        if (document.Seed.StatusCode is not (5 or 6) || !document.DetailComplete || document.Conflicts != 0 ||
            document.Detail is not { } detail || detail.Tabs.Any(t => !t.Loaded)) yield break;
        // A referenced attachment is intentionally not fetched. This advisory
        // does not invalidate a completely read timeline.
        if (detail.Warnings.Any(warning => warning != TicketLibraryAcquisition.AttachmentsReferenced)) yield break;
        var timeline = detail.Sections.Where(s => s.Kind == "timeline").ToList();
        if (timeline.Any(s => !s.Data.Complete || s.Data.Warnings.Count != 0)
            || timeline.GroupBy(s => (s.Name, s.TabKey)).Any(group => group.Count() > 1)) yield break;
        var events = new List<RelaisLiveEvidence>();
        var positions = new List<(TicketDetailSection Section, int Index)>();
        foreach (var section in timeline)
        for (var index = 0; index < section.Data.Rows.Count; index++)
        {
            var row = section.Data.Rows[index];
            if (row.Length <= 3) yield break;
            var shared = row[3].Length is > 0 and <= BrowserService.RelaisEvidenceCharacters
                && TicketLibrarySearch.IsSharedHistory(section.Data.Headers, row);
            var info = row.Length > 4 ? row[4] : "";
            var reserve = BrowserService.Dispute(row[0], row[3], info);
            if (reserve.Length == 0 && info.Length > 0 && row[0] is "Suivi" or "Tâche" or "Validation")
                reserve = BrowserService.Dispute("Solution", "", info);
            // Even an unavailable event can interrupt a pair or dispute a result.
            // Only the original shared action may become the quoted passage.
            events.Add(new(row[0], "") {
                Event = row[0], Date = row[1], Body = shared ? row[3] : "", SessionHistory = shared,
                AdministrativeClosure = row[0] == "Solution" && RelaisAdministrativeClosure.Only(row[3]),
                Reserve = reserve
            });
            positions.Add((section, index));
        }
        BrowserService.IdentifyHistoryResolutions(events);
        for (int i = 0; i < events.Count; i++) yield return (positions[i].Section, positions[i].Index, events[i]);
    }

    // Keep an unconfirmed completed intervention as a follow-up only, never
    // as an indexed solution. A disputed history requires positive evidence.
    internal static RelaisLiveEvidence? Intervention(TicketLibraryDocument document)
    {
        var events = CheckedEvents(document).Select(row => row.Evidence).ToList();
        var disputed = events.Any(e => e.Reserve.Length > 0);
        return events.Where(e => e.HistoryResolution || !disputed && e.SessionHistory
                && RelaisHistoryProof.Completed(e.Body) && !RelaisAdministrativeClosure.Only(e.Body))
            .OrderByDescending(e => e.HistoryResolution).ThenByDescending(RelaisPrecedentEvidence.EvidenceDate)
            .FirstOrDefault();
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
