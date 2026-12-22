namespace GlpiPilot.Core;

public sealed partial class BrowserService
{
    // Called only for a complete read of a resolved or closed ticket. No visibility
    // is inferred from free text. An outcome never grants access to the first event.
    internal static void IdentifyHistoryResolutions(List<RelaisLiveEvidence> timeline)
    {
        if (!timeline.Any(e => e.SessionHistory)) return;
        DateTime? lastDispute = null;
        var events = new List<(DateTime At, int Index)>();
        bool dated = true;
        for (int i = 0; i < timeline.Count; i++)
        {
            var entry = timeline[i];
            var parsed = TicketReadingService.TryDate(entry.Date, out var date);
            if (entry.Reserve.Length > 0)
            {
                if (!parsed) return;
                if (lastDispute is null || lastDispute.Value < date) lastDispute = date;
            }
            if (entry.Event is not ("Tâche" or "Suivi" or "Solution" or "Validation" or "Événement") || entry.AdministrativeClosure) continue;
            if (parsed) events.Add((date, i));
            else dated = false;
        }
        // Never concatenate two excerpts. Keep an independently displayed confirmation,
        // and only link consecutive, unambiguously dated events of the same ticket.
        var confirmations = new Dictionary<int, RelaisHistoryConfirmation>();
        if (dated)
        {
            events.Sort((a, b) => a.At.CompareTo(b.At));
            for (int i = 1; i < events.Count; i++)
            {
                var (before, key) = events[i - 1];
                var (after, next) = events[i];
                if (before == after || i > 1 && events[i - 2].At == before ||
                    i + 1 < events.Count && events[i + 1].At == after) continue;
                var action = timeline[key];
                var result = timeline[next];
                if (!action.SessionHistory || !result.SessionHistory || action.Reserve.Length > 0 || result.Reserve.Length > 0 ||
                    !RelaisHistoryProof.Confirms(action.Body, result.Body) || RelaisAdministrativeClosure.Only(result.Body)) continue;
                confirmations[key] = new(result.Event, result.Date, result.Body);
            }
        }
        for (int i = 0; i < timeline.Count; i++)
        {
            var entry = timeline[i];
            if (!entry.SessionHistory || entry.Reserve.Length > 0 || RelaisAdministrativeClosure.Only(entry.Body) ||
                lastDispute is { } disputed && (!TicketReadingService.TryDate(entry.Date, out var date) || date <= disputed))
                continue;
            RelaisHistoryConfirmation? confirmation = null;
            if (!RelaisHistoryProof.Confirmed(entry.Body) && !confirmations.TryGetValue(i, out confirmation)) continue;
            timeline[i] = entry with
            {
                HistoryResolution = true, Label = entry.Event + " · résultat confirmé dans l’historique",
                Text = entry.Body, Confirmation = confirmation
            };
        }
    }
}
