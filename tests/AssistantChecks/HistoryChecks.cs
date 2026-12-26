using GlpiPilot.Assistant;
using GlpiPilot.Core;

internal static class HistoryChecks
{
    internal static void Run(Action<string, bool, string> check)
    {
        const string operation = "Le pilote de l’imprimante a été réinstallé.";
        const string result = "L’impression fonctionne de nouveau.";
        const string url = "https://assistance.example/glpi/front/ticket.form.php?id=713";
        const string before = "14/02/2031 08:15", after = "14/02/2031 09:30", later = "14/02/2031 10:00";
        static string[] Row(string kind, string date, string text, string visibility = "", string info = "") =>
            [kind, date, "", text, info, visibility];
        static TicketLibraryDocument Ticket(params string[][] rows) => new()
        {
            Seed = new() { Ticket = new("713", url), StatusCode = 6, Title = "Poste du quai" },
            DetailComplete = true, DetailsCurrent = true, ContentHash = new string('a', 64),
            ConfirmedContentHash = new string('a', 64), ConfirmationId = "11111111111111111111111111111111",
            Detail = new()
            {
                Ticket = new("713", url),
                Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new() {
                    Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Rows = [.. rows], Complete = true
                } }]
            }
        };
        var task = Row("Tâche", before, operation);
        var restored = Row("Suivi", after, result, "Publique");
        var pair = Ticket(restored, task);
        var proof = TicketLibraryHistory.Intervention(pair);
        check("la tâche confirmée séparément garde son texte et sa rubrique malgré le tri inverse",
            TicketLibraryHistory.Read(pair).Any && proof is { HistoryResolution: true, Event: "Tâche", Body: operation, Confirmation.Text: result } &&
            LibraryInquiry.Read(pair, [], new()) is { Proof: RemedyProof.FollowUp, Section: "Tâche", Remedy: operation }, "");
        var laterAction = Row("Suivi", later, "Le certificat du VPN a été renouvelé sur le poste.");
        check("un geste plus récent sans résultat ne remplace pas la tâche confirmée",
            LibraryInquiry.Read(Ticket(task, restored, laterAction), [], new())?.Remedy == operation, "");
        var live = new RelaisLiveDetail("713", url, "session", [proof!], DateTimeOffset.UnixEpoch);
        check("une piste du moteur doit être confirmée sur le même événement relu",
            proof is not null && LibraryInquiry.MatchingHistory(pair, live, action => action.Body == operation)
            && !LibraryInquiry.MatchingHistory(pair, live, _ => false)
            && !LibraryInquiry.MatchingHistory(pair, live with { Evidence = [] }, _ => true)
            && !LibraryInquiry.MatchingHistory(pair, live with { Evidence = [proof with { Date = later }] }, _ => true)
            && !LibraryInquiry.MatchingHistory(pair, live with { Id = "714" }, _ => true), "");
        foreach (var visibility in new[] { "Privée", "Ambiguë", "Inconnue" })
        {
            var hidden = Ticket(Row("Tâche", before, operation, visibility), restored);
            check("la confirmation ne rend pas une tâche visible · " + visibility,
                !TicketLibraryHistory.Read(hidden).Any && LibraryInquiry.Read(hidden, [], new()) is null, "");
        }
        foreach (var denied in new[] {
            Ticket(task, restored, Row("Suivi", later, "Le problème est toujours présent.")),
            Ticket(task, restored, Row("Validation", "", "Solution refusée.")),
            Ticket(Row("Tâche", before, operation, "Publique", "Refusée"), restored),
            Ticket(Row("Tâche", before, operation, "Publique", "Privé"), restored)
        })
            check("une contestation ultérieure, non datée ou une marque privée interdit le repli sur le geste",
                !TicketLibraryHistory.Read(denied).Any && LibraryInquiry.Read(denied, [], new()) is null, "");
        foreach (var uncertain in new[] {
            Ticket(task, Row("Suivi", after, result, "Privée")),
            Ticket(task, Row("Suivi", before, result)),
            Ticket(task, Row("Suivi", after, "Le VPN fonctionne de nouveau.")),
            Ticket(task, Row("Suivi", "14/02/2031 09:00", "Autre vérification."), restored)
        })
            check("un geste non confirmé reste hors des solutions indexées et des pistes validées",
                !TicketLibraryHistory.Read(uncertain).Any && !LibraryInquiry.MatchingHistory(uncertain, live, _ => true), "");
        pair.Seed.StatusCode = 2;
        check("un ticket en cours ne donne aucun précédent", TicketLibraryHistory.Intervention(pair) is null, "");
        pair.Seed.StatusCode = 5;
        pair.Detail!.Sections[0].Data.Complete = false;
        check("une chronologie incomplète ne confirme aucun geste", TicketLibraryHistory.Intervention(pair) is null, "");
    }
}
