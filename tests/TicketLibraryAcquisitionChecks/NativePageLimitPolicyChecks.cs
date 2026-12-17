using GlpiPilot.Core;

internal static class NativePageLimitPolicyChecks
{
    internal static int Run()
    {
        var before = new NativeTicketPageLimitEvidence("same-scope", 100, 0, 3, ["Titre", "Statut"], ["1", "2", "3"]);
        var expanded = before with { Limit = 5, Ids = ["1", "2", "3", "4", "5"] };
        var checks = new (string Name, NativeTicketPageLimitEvidence After, string? Message)[]
        {
            ("Page agrandie, même préfixe", expanded, null),
            ("Même taille et mêmes identités", before, null),
            ("Page agrandie, mêmes tickets dans un autre ordre", expanded with { Ids = ["5", "3", "1", "4", "2"] }, null),
            ("Ticket antérieur disparu", expanded with { Ids = ["1", "2", "4", "5", "6"] }, "Des tickets"),
            ("Ticket antérieur remplacé après permutation", expanded with { Ids = ["5", "3", "8", "4", "2"] }, "Des tickets"),
            ("Identité dupliquée", expanded with { Ids = ["1", "2", "3", "3", "5"] }, "Des tickets"),
            ("Filtre ou périmètre modifié", expanded with { Scope = "other-scope" }, "Le filtre ou le périmètre"),
            ("Total modifié", expanded with { Count = 101 }, "Le total"),
            ("Première page perdue", expanded with { Start = 3 }, "La liste GLPI ne commence"),
            ("Colonnes modifiées", expanded with { Headers = ["Titre", "Entité"] }, "Les colonnes"),
            ("Ordre des colonnes modifié", expanded with { Headers = ["Statut", "Titre"] }, "Les colonnes"),
            ("Page raccourcie", expanded with { Ids = ["1", "2"] }, "Des tickets")
        };
        var failures = 0;
        foreach (var check in checks)
        {
            var actual = NativeTicketPageLimitPolicy.Refusal(before, check.After);
            var ok = check.Message is null ? actual is null : actual?.StartsWith(check.Message, StringComparison.Ordinal) == true;
            if (!ok) failures++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + check.Name + (ok ? "" : " : " + (actual ?? "aucun refus")));
        }
        var barriers = new (string Name, bool Ready, bool DocumentReady, bool Pending, bool Response, bool Expected)[]
        {
            ("Table lisible avant document prêt", true, false, true, true, false),
            ("Document interactive avec script defer en attente", true, true, true, true, false),
            ("Réponse étrangère sans preuve native", true, true, false, false, false),
            ("Document fini mais table incomplète", false, true, false, true, false),
            ("Liste finie et commande native terminée", true, true, false, true, true)
        };
        foreach (var check in barriers)
        {
            var actual = NativeTicketPageLimitPolicy.MayCompare(check.Ready, check.DocumentReady, check.Pending, check.Response);
            var ok = actual == check.Expected;
            if (!ok) failures++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + check.Name);
        }
        var observations = new (string Name, NativeTicketPageLimitEvidence Current, bool Expected)[]
        {
            ("Observation identique, nouvelles collections", before with { Headers = ["Titre", "Statut"], Ids = ["1", "2", "3"] }, true),
            ("Périmètre transitoire après chargement", before with { Scope = "header-initializing" }, false),
            ("Total encore en cours de rafraîchissement", before with { Count = 101 }, false),
            ("Début de page encore en cours de rafraîchissement", before with { Start = 3 }, false),
            ("Limite encore en cours de rafraîchissement", before with { Limit = 5 }, false),
            ("Colonnes encore en cours de rafraîchissement", before with { Headers = ["Statut", "Titre"] }, false),
            ("Ordre des tickets encore en cours de rafraîchissement", before with { Ids = ["3", "1", "2"] }, false)
        };
        foreach (var check in observations)
        {
            var ok = NativeTicketPageLimitPolicy.SameObservation(before, check.Current) == check.Expected;
            if (!ok) failures++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + check.Name);
        }
        var larger = expanded with { Count = 101 };
        var growth = new (NativeTicketPageLimitEvidence Page, int? Baseline, bool Expected)[]
        {
            (larger, 100, true), (larger, null, false), (larger, 99, false),
            (larger with { Start = 1 }, 100, false), (larger with { Count = 99 }, 100, false),
            (larger with { Scope = "different" }, 100, false),
            (larger with { Ids = ["1", "3", "2", "4", "5"] }, 100, false),
            (larger with { Ids = ["1", "2", "4", "5", "6"] }, 100, false),
            (larger with { Ids = ["1", "2", "3", "4", "4"] }, 100, false)
        };
        foreach (var check in growth)
            if (NativeTicketPageLimitPolicy.VerifiedGrowth(before, check.Page, check.Baseline, 5) != check.Expected) failures++;
        var total = growth.Length + checks.Length + barriers.Length + observations.Length;
        Console.WriteLine($"{total - failures}/{total} native page limit policy checks passed.");
        return failures == 0 ? 0 : 1;
    }
}
