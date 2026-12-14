using GlpiPilot.Core;

internal static class RelaisTicketRoutingChecks
{
    internal static async Task RunAsync(string directory)
    {
        var today = new DateTime(2026, 12, 14);
        foreach (var (period, days) in new[] { ("trois derniers jours", 3), ("vingt-et-un derniers jours", 21),
            ("quatre-vingt-dix derniers jours", 90), ("deux dernières journées", 2) })
        {
            var search = new RelaisAgentMove("search", StatusCode: 6,
                DateFrom: today.AddDays(1 - days).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), DateTo: "2026-12-14");
            Check(RelaisAgentProtocol.NamedFilters(search, "Affiche les tickets clos créés au cours des " + period + ".", today) == search,
                "Une durée écrite en lettres conserve les bornes du plan et son statut : " + period);
        }
        var dated = new RelaisAgentMove("search", StatusCode: 6, DateFrom: "2026-12-12", DateTo: "2026-12-14");
        Check(RelaisAgentProtocol.NamedFilters(dated, "Affiche les tickets clos créés au cours des 3 derniers jours.", today) == dated,
            "Une durée chiffrée conserve les mêmes bornes qu’avant.");
        foreach (var question in new[] { "Affiche les trois tickets clos.", "Affiche les tickets clos dont le titre contient trois jours." })
            Check(RelaisAgentProtocol.NamedFilters(dated, question, today) == (dated with { DateFrom = "", DateTo = "" }),
                "Un nombre de tickets ou une durée dans le titre ne nomme pas une période de recherche.");

        var kiosk = new RelaisQualityChecks.Ticket("7741", "borne", "Écran de la borne", "Atelier",
            "La borne affiche un écran noir.", [], "Rebranchez le câble vidéo de la borne au répartiteur.", 1);
        var console = new RelaisQualityChecks.Ticket("7742", "console", "Console de régie", "Atelier",
            "La console perd ses réglages.", [], "La batterie de la console a été changée.", 2);
        var (store, installation) = await RelaisQualityChecks.OpenAsync(directory, new([kiosk, console], []));
        using var policy = RelaisChatPolicy.Use(RelaisChatPolicy.Snapshot(RelaisChatPolicy.Default, "technical"));
        var interpreted = 0;
        var wrote = 0;
        async Task<RelaisLocalAnswer> Ask(string question, RelaisThread? thread = null, bool published = false) =>
            await TicketLibraryRelaisAssistant.AskAsync(store, installation, question, "", default, publicOnly: published, talk: new RelaisTalk(thread)
            {
                Write = (writing, _, _, _) =>
                {
                    if (writing == RelaisPrompts.Understand || writing == RelaisPrompts.UnderstandThread)
                    {
                        interpreted++;
                        return Task.FromResult("""{"genre":"conversation","objet":"rien","recherche":"autre sujet"}""");
                    }
                    wrote++;
                    return Task.FromResult("Utiles : aucun");
                }
            });
        static void Check(bool expect, string detail) { if (!expect) throw new InvalidOperationException(detail); }

        var unsupported = await Ask("Dans le dossier #7741, le technicien confirme-t-il avoir changé la batterie ?");
        Check(unsupported.Sources.Count == 0 && unsupported.Points.Count == 0 && unsupported.Message.Contains("confirmer")
            && unsupported.Similar.Single().Ticket.Id == kiosk.Id && unsupported.Thread is { Cited.Count: 0 },
            "Une action absente conserve le dossier exact comme piste, même si une autre fiche documente cette action.");
        var named = await Ask("Pour le ticket #7741, quelle manipulation les agents ont-ils consignée pour retrouver l’affichage ?");
        Check(named.Sources.Select(s => s.Ticket.Id).SequenceEqual([kiosk.Id]) && named.Points.Single().Quote.Contains("câble vidéo")
            && named.Steps.Any(s => s.Label == RelaisAnswer.Refused),
            "Le refus du rédacteur ne masque pas l’unique solution du dossier explicitement demandé.");
        var performed = await Ask("Dans le ticket #7741, quelle manipulation les agents ont-ils effectivement réalisée pour retrouver l’affichage ?");
        Check(performed.Sources.Count == 0 && performed.Points.Count == 0 && performed.Similar.Single().Ticket.Id == kiosk.Id,
            "Une consigne à l’impératif ne devient pas la preuve que quelqu’un a exécuté cette manipulation.");
        const string follow = "Et quelle manipulation les agents ont-ils consignée dans ce dossier ?";
        foreach (var before in new[] { unsupported.Thread, named.Thread })
        {
            var next = await Ask(follow, before);
            Check(next.Sources.Select(s => s.Ticket.Id).SequenceEqual([kiosk.Id]) && next.Points.Single().Quote.Contains("câble vidéo"),
                "La référence écrite survit à un refus sans citation comme à une réponse sourcée.");
        }
        var other = await Ask("Dans le dossier #7742, le technicien confirme-t-il avoir changé la batterie ?", named.Thread);
        Check(other.Sources.Select(s => s.Ticket.Id).SequenceEqual([console.Id]), "La nouvelle référence écrite prime sur la précédente.");
        var hidden = await Ask(follow, unsupported.Thread, published: true);
        Check(hidden.Sources.Count == 0 && hidden.Similar.Count == 0 && hidden.Points.Count == 0,
            "Une référence présente dans le fil ne révèle aucun dossier technique au profil public.");
        Check(interpreted == 0 && wrote > 0, "Les références écrites pilotent la lecture même quand le rédacteur s’abstient.");
    }
}
