namespace GlpiPilot.Core;

public sealed record PersonalDayObservation(string Key, string Id, string Title, string Status, string Due, bool Mine, int? Priority);
public sealed record PersonalBriefingLine(string TicketKey, string TicketId, string Kind, string Message);
public sealed record PersonalBriefingReport(string Summary, IReadOnlyList<PersonalBriefingLine> Lines);

public static class TicketDailyBriefing
{
    public static PersonalBriefingReport Build(IReadOnlyList<PersonalDayObservation> previous, string previousScope, DateTimeOffset? previousReadAt,
        IReadOnlyList<PersonalDayObservation> current, string currentScope, DateTimeOffset? previousSession, DateTimeOffset? currentReadAt, DateTimeOffset now, bool complete)
        => Build(previous, previousScope, previousReadAt, current, currentScope, previousSession, currentReadAt, now, complete, Evaluate);

    // Data crosses the optional native boundary without identifiers or free text.
    internal readonly record struct Facts(bool Mine, int? Priority, int Status, long? Due, bool? PreviouslyMine, bool StatusChanged, bool DueChanged);
    internal readonly record struct Changes(bool Priority, bool Overdue, bool Appeared, bool Assigned, bool Status, bool Due);

    private static Changes[] Evaluate(bool comparable, long now, Facts[] rows) => rows.Select(row =>
    {
        bool open = row.Status is not (5 or 6);
        bool known = comparable && row.PreviouslyMine.HasValue;
        return new Changes(open && row.Mine && row.Priority >= 4, open && row.Due < now,
            comparable && !known && row.Mine, known && row.Mine && row.PreviouslyMine == false,
            known && row.StatusChanged, known && row.DueChanged);
    }).ToArray();

    internal static PersonalBriefingReport Build(IReadOnlyList<PersonalDayObservation> previous, string previousScope, DateTimeOffset? previousReadAt,
        IReadOnlyList<PersonalDayObservation> current, string currentScope, DateTimeOffset? previousSession, DateTimeOffset? currentReadAt, DateTimeOffset now, bool complete,
        Func<bool, long, Facts[], Changes[]> evaluate)
    {
        var rows = new List<PersonalBriefingLine>();
        var comparable = previousScope.Length > 0 && previousScope == currentScope && previousReadAt.HasValue && currentReadAt >= previousReadAt;
        var old = comparable ? previous.DistinctBy(item => item.Key).ToDictionary(item => item.Key, StringComparer.Ordinal) : new();
        for (int start = 0; start < Math.Min(current.Count, 5000) && rows.Count < 1000; start += 512)
        {
            var batch = new Facts[Math.Min(512, Math.Min(current.Count, 5000) - start)];
            for (int i = 0; i < batch.Length; ++i)
            {
                var item = current[start + i];
                old.TryGetValue(item.Key, out var before);
                batch[i] = new(item.Mine, item.Priority, DashboardService.Status(item.Status),
                    TicketReadingService.TryDate(item.Due, out var due) ? due.Ticks : null,
                    before?.Mine, before is not null && before.Status != item.Status, before is not null && before.Due != item.Due);
            }
            var decisions = evaluate(comparable, now.LocalDateTime.Ticks, batch);
            if (decisions.Length != batch.Length) throw new InvalidOperationException("Nombre de décisions de briefing invalide.");
            for (int i = 0; i < batch.Length && rows.Count < 1000; ++i)
            {
                var item = current[start + i];
                var change = decisions[i];
                if (change.Priority)
                    rows.Add(new(item.Key, item.Id, "Priorité", "Priorité élevée lue · " + item.Title));
                if (change.Overdue && batch[i].Due is long ticks)
                    rows.Add(new(item.Key, item.Id, "Échéance", "Échéance affichée dépassée : " + new DateTime(ticks).ToString("dd/MM/yyyy HH:mm") + " · état lu : " + (item.Status.Length > 0 ? item.Status : "inconnu")));
                if (change.Appeared)
                    rows.Add(new(item.Key, item.Id, "Apparition", "Nouvellement visible dans mon périmètre · " + item.Title + ". La date réelle d’attribution n’est pas connue."));
                if (change.Assigned)
                    rows.Add(new(item.Key, item.Id, "Affectation", "Présent désormais dans mon périmètre ; absent de mon périmètre lors du repère précédent."));
                if (!change.Status && !change.Due) continue;
                var before = old[item.Key];
                if (change.Status) rows.Add(new(item.Key, item.Id, "État modifié", before.Status + " → " + item.Status));
                if (change.Due) rows.Add(new(item.Key, item.Id, "Échéance modifiée", (before.Due.Length > 0 ? before.Due : "non renseignée") + " → " + (item.Due.Length > 0 ? item.Due : "non renseignée")));
            }
        }
        var summary = "Briefing de cette session" + (previousSession.HasValue ? " · session précédente ouverte le " + previousSession.Value.LocalDateTime.ToString("dd/MM/yyyy HH:mm") : " · premier repère")
            + ". " + (comparable ? $"Comparaison du repère observé le {previousReadAt!.Value.LocalDateTime:dd/MM/yyyy HH:mm} avec le relevé du {currentReadAt!.Value.LocalDateTime:dd/MM/yyyy HH:mm}." : "Aucun repère comparable dans ce périmètre ; les changements ne sont pas déduits.")
            + (!complete ? " Couverture partielle ou non confirmée." : "")
            + " Les absences ne prouvent aucune clôture. Les échéances utilisent les valeurs collectées ; relire les tickets anciens avant intervention."
            + (current.Count >= 5000 ? " Repère limité aux 5 000 premiers dossiers." : "");
        return new(summary, rows.Take(1000).ToArray());
    }
}
