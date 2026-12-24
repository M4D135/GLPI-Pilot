using System.Text.Json;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

// The live agent accepts a quote that only reflows whitespace, but always displays the exact source slice.
internal static class RelaisAgentQuoteChecks
{
    internal static Task Run()
    {
        foreach (var request in new[] { "Quels tickets sont encore ouverts ?", "Quels sont les tickets ouverts ?",
            "Affiche-moi les tickets actifs", "Liste les tickets encore ouverts dans GLPI" })
            Require(RelaisAgentProtocol.StatusList(request) == new RelaisAgentMove("search", StatusGroup: "active"),
                "La liste des tickets actifs doit être demandée à GLPI sans planification.");
        Require(RelaisAgentProtocol.StatusList("Quels tickets sont en attente ?") == new RelaisAgentMove("search", StatusCode: 4)
            && RelaisAgentProtocol.StatusList("Liste les tickets résolus.") == new RelaisAgentMove("search", StatusCode: 5)
            && RelaisAgentProtocol.StatusList("Quels tickets sont encore ouverts pour le groupe Réseau ?") is null
            && RelaisAgentProtocol.StatusList("Liste les tickets clos cette semaine") is null
            && RelaisAgentProtocol.StatusList("Quels tickets sont ouverts sauf ceux du support ?") is null,
            "Une période, une exclusion ou un groupe ne doivent jamais disparaître dans le raccourci de liste.");
        static RelaisAgentMove All(string group) => new("search", StatusGroup: group);
        static RelaisAgentMove Only(int status) => new("search", StatusCode: status);
        foreach (var (request, move) in new[]
        {
            ("Mes tickets", All("active")), ("mes tickets en cours", All("active")), ("Montre-moi mes tickets ouverts", All("active")), ("Tous mes tickets non résolus", All("active")), ("Où en sont mes tickets ?", All("active")),
            ("Quels sont mes tickets à traiter ?", All("active")), ("Quels tickets me sont attribués ?", All("active")), ("Les tickets qui me sont attribués", All("active")), ("Combien ai-je de tickets ?", All("active")),
            ("Mes tickets en attente", Only(4)), ("Combien ai-je de tickets en attente ?", Only(4)), ("J’ai combien de tickets en attente ?", Only(4)), ("Combien de mes tickets sont en attente ?", Only(4)), ("Quels tickets en attente me sont attribués ?", Only(4)),
            ("Liste mes tickets clos.", Only(6)), ("mes tickets résolus", Only(5)), ("Mes tickets résolus ou clos", All("closed")), ("Mes tickets nouveaux", Only(1)), ("Mes tickets planifiés", Only(3))
        }) Require(RelaisAgentProtocol.OwnList(request) == move, "Les tickets de la personne qui demande : « " + request + " » donne " + RelaisAgentProtocol.OwnList(request));
        foreach (var request in new[]
        {
            "Quels tickets sont en attente ?", "Les tickets en attente", "Combien de tickets en attente ?", "Mes tickets sur l’imprimante du quai", "Mes tickets en attente depuis lundi", "Mes tickets sauf les urgents", "Ferme mes tickets résolus",
            "Mes tickets de caisse ne s’impriment plus", "Les tickets de Camille", "Mes demandes", "Quels tickets ?"
        }) Require(RelaisAgentProtocol.OwnList(request) is null, "Un mot qui n’est pas lu ne disparaît jamais du raccourci : « " + request + " ».");
        var summary = new RelaisAgentCitation("S21", "Recherche GLPI", "145 tickets correspondent. 20 tickets lus à partir de la position 21.", "", "");
        var page = Enumerable.Range(1, 20).Select(i => new RelaisAgentCitation($"S{21+i}", $"Ticket #{900+i}", $"Matériel {i} · En cours", $"{900+i}", "")).ToArray();
        var listed = RelaisAgentProtocol.TicketPage(summary, page);
        Require(listed.Contains("145 tickets correspondent", StringComparison.Ordinal) && listed.Contains("[S21]", StringComparison.Ordinal)
            && listed.Contains("Ticket #901", StringComparison.Ordinal) && listed.Contains("Matériel 20 · En cours [S41]", StringComparison.Ordinal)
            && listed.Split('\n').Length == 21, "La page doit garder le résumé et chaque ticket reçu avec sa source.");
        var sources = new[] { new RelaisAgentCitation("S3", "Ticket #42 · Solution", "Remplacer le galet.\nRelancer  l’impression.", "42", "https://glpi.invalid/ticket/42") };
        static string Answer(string source, string quote) => """{"answer":"Changez le galet.","source":"__S__","quote":"__Q__"}""".Replace("__S__", source).Replace("__Q__", quote);
        Require(RelaisAgentProtocol.VerifiedAnswer(Answer("S3", "le galet. Relancer l’impression"), sources)
            == "Changez le galet.\n\n« le galet.\nRelancer  l’impression » [S3]", "A whitespace reflow was rejected or the displayed quote is not the exact source slice.");
        Require(RelaisAgentProtocol.VerifiedAnswer(Answer("S3", "Remplacer le galet."), sources)?.EndsWith("« Remplacer le galet. » [S3]", StringComparison.Ordinal) == true, "An exact quote was rejected.");
        var repeated = new[] { sources[0] with { Text = "Redémarrer. Redémarrer." } };
        Require(RelaisAgentProtocol.VerifiedAnswer(Answer("S3", "Redémarrer."), repeated) is not null, "An exact repeated quote must stay accepted as before.");
        var ambiguous = new[] { sources[0] with { Text = "Vider le cache.\nVider  le cache." } };
        Require(RelaisAgentProtocol.VerifiedAnswer(Answer("S3", "Vider le\\ncache."), ambiguous) is null, "A reflowed quote matching two places was accepted.");
        Require(RelaisAgentProtocol.VerifiedAnswer(Answer("S3", "Supprimer le port"), sources) is null, "An invented quote was accepted.");
        Require(RelaisAgentProtocol.VerifiedAnswer(Answer("S9", "Remplacer le galet."), sources) is null, "An unknown source was accepted.");
        // What the instructions show the model is a decision the application accepts as it is, its fields in the order of the grammar.
        var shown = Regex.Matches(RelaisAgentProtocol.Tools, "« (?<asked>[^»]+) » → (?<move>\\{[^}]+\\})");
        Require(shown.Count >= 6, "The examples of decisions are missing from the instructions.");
        var order = JsonDocument.Parse(RelaisAgentProtocol.PlanSchema).RootElement.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();
        foreach (Match example in shown)
        {
            var move = RelaisAgentProtocol.ParseMove(example.Groups["move"].Value);
            var fields = JsonDocument.Parse(example.Groups["move"].Value).RootElement.EnumerateObject().Select(p => order.IndexOf(p.Name)).ToArray();
            Require(fields.SequenceEqual(fields.Order()), "The grammar does not let a decision name its fields in this order: " + example.Value);
            Require(move == RelaisAgentProtocol.RespectExplicitCriteria(move, example.Groups["asked"].Value), "An example contradicts the status its request names: " + example.Value);
            Require(move == RelaisAgentProtocol.NamedFilters(move, example.Groups["asked"].Value, new(2026, 4, 2)), "An example filters on something its request does not name: " + example.Value);
        }
        // A Friday, a Monday, a Sunday and a first of January.
        static string Period(string day, string name) => RelaisAgentProtocol.Periods(DateTime.Parse(day, System.Globalization.CultureInfo.InvariantCulture), "les tickets de " + name)[name];
        Require(Period("2026-12-04T09:30:00", "cette semaine") == "2026-11-30 au 2026-12-06" && Period("2026-12-04", "semaine dernière") == "2026-11-23 au 2026-11-29"
            && Period("2026-11-30", "cette semaine") == "2026-11-30 au 2026-12-06" && Period("2026-12-06", "cette semaine") == "2026-11-30 au 2026-12-06"
            && Period("2026-12-04", "ce mois-ci") == "2026-12-01 au 2026-12-31" && Period("2027-01-01", "mois dernier") == "2026-12-01 au 2026-12-31"
            && Period("2027-01-01", "hier") == "2026-12-31 au 2026-12-31", "A current period has the wrong dates.");
        Require(RelaisAgentProtocol.Periods(new(2026, 12, 4), "Les tickets clos dont le titre contient Imprimante").Count == 0
            && RelaisAgentProtocol.Periods(new(2026, 12, 4), "combien de tickets le Mois passé ?").Keys.SequenceEqual(["ce mois-ci", "mois dernier"])
            && RelaisAgentProtocol.Periods(new(2026, 12, 4), "ceux d’aujourd’hui et de l’année dernière")["année dernière"] == "2025-01-01 au 2025-12-31", "Only the periods the request names go with it.");
        // What a small model adds to a decision: the labels of its examples, the names of the filters, the date of the day, the status as a title.
        var invented = new RelaisAgentMove("search", Text: "Imprimante", DateFrom: "2026-12-04", DateTo: "2026-12-04", Technician: "Technicien", Group: "Support", Category: "Support", Entity: "Siège");
        RelaisAgentMove Filters(RelaisAgentMove move, string question, string before = "", RelaisLiveQuery? continued = null) => RelaisAgentProtocol.NamedFilters(move, question, new(2026, 12, 4), before, continued);
        Require(Filters(invented, "Recherche les tickets clos dont le titre contient Imprimante.") == new RelaisAgentMove("search", Text: "Imprimante"),
            "A filter the request does not name must not narrow the search.");
        var asked = new RelaisAgentMove("search", DateFrom: "2026-11-30", Technician: "Martin", Group: "Équipe Réseaux", Category: "Imprimante", Entity: "N2");
        foreach (var dated in new[] { "depuis lundi", "depuis le 30/11", "depuis Novembre", "cette semaine", "ce matin", "aujourd’hui" })
            Require(Filters(asked, "les tickets d’imprimantes de martin, groupe reseau, n2, " + dated) == asked, "A filter the request names must stay: " + dated);
        Require(Filters(asked, "et les clos ?", "les imprimantes du mois", new("", DateFrom: "2026-11-30", Technician: "Martin", Group: "Équipe Réseaux", Entity: "N2", Category: "Imprimante")) == asked
            && Filters(asked with { Tool = "read" }, "lis") == asked with { Tool = "read" }, "A filter of the search the request continues must stay.");
        // A period named in full, one label in two filters, a title that only repeats them.
        var week = new RelaisAgentMove("search", StatusGroup: "active", DateFrom: "2026-11-30", DateTo: "2026-12-06", Group: "Réseau");
        Require(Filters(new("search", Text: "Réseau", StatusGroup: "active", Technician: "Réseau", Group: "Réseau", Category: "réseau"), "les tickets ouverts cette semaine pour le groupe Réseau") == week
            && Filters(new("search", Text: "hier"), "les tickets créés hier") == new RelaisAgentMove("search", DateFrom: "2026-12-03", DateTo: "2026-12-03")
            && Filters(new("search", DateFrom: "2026-11-23"), "depuis la semaine dernière") == new RelaisAgentMove("search", DateFrom: "2026-11-23")
            && Filters(new("search"), "depuis la semaine dernière") == new RelaisAgentMove("search") && Filters(new("search"), "les tickets d’avant-hier") == new RelaisAgentMove("search")
            && Filters(new("search", Text: "Réseau", Group: "Réseau"), "groupe Réseau, dont le titre contient réseau").Text == "Réseau", "What the request names must filter, once.");
        // The title a request asks for, written once more as a label: the planner of a new conversation did so, and GLPI refused the search.
        const string titled = "Recherche les tickets clos dont le titre contient Imprimante.";
        Require(Filters(new("search", Text: "Imprimante", StatusGroup: "closed", Category: "Imprimante"), titled) == new RelaisAgentMove("search", Text: "Imprimante", StatusGroup: "closed")
            && Filters(new("search", Text: "Imprimante", Technician: "imprimante", Group: "Imprimantes", Entity: "Imprimante"), titled) == new RelaisAgentMove("search", Text: "Imprimante")
            && Filters(new("search", Text: "VPN", Technician: "Martin"), "les tickets de Martin dont le titre contient VPN") == new RelaisAgentMove("search", Text: "VPN", Technician: "Martin")
            && Filters(new("search", Text: "Imprimante", Category: "Imprimante"), "catégorie Imprimante, dont le titre contient Imprimante").Category == "Imprimante"
            && Filters(new("search", Category: "Imprimante"), "les tickets d’imprimantes").Category == "Imprimante",
            "A title the request asks for is not a label as well, unless the request names that filter.");
        RelaisAgentMove Title(string text, string question) => RelaisAgentProtocol.RespectExplicitCriteria(new("search", Text: text), question);
        Require(Title("attente", "Combien de tickets en attente ?") == new RelaisAgentMove("search", StatusCode: 4) && Title("résolu", "les tickets résolus du mois") == new RelaisAgentMove("search", StatusCode: 5)
            && Title("clos", "les tickets clos dont le titre contient clos").Text == "clos" && Title("écran", "les tickets clos sur un écran").Text == "écran", "The status the request names is not a title.");
        return Task.CompletedTask;
    }

    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
