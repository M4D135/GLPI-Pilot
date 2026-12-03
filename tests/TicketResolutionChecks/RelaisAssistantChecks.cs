using System.Text.Json;
using GlpiPilot.Core;

// The offline assistant on a synthetic library: invented tickets, invented installation. VPN tickets carry two real
// solutions and closing texts that document nothing; other subjects bring noise and a repeated closing habit.
internal static class RelaisAssistantChecks
{
    private const string Site = "https://assistance.example/glpi";
    private static readonly string[] VpnTickets = ["5101", "5102", "5103", "5104", "5105", "5106"];
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

    internal sealed record Fixture(string Id, string Title, string Category, int Day, string Description, string Solution, string FollowUp = "", string SecondSolution = "");

    private const string Reinstall = "Réinstaller le client VPN depuis le portail logiciel, puis redémarrer le poste.";
    private const string Certificate = "Le certificat VPN de l’utilisateur avait expiré : il a été renouvelé depuis la console de gestion, puis importé sur le poste.";
    private const string Closing = "Problème résolu, ticket clôturé.";

    internal static readonly Fixture[] Library =
    [
        new("5101", "VPN : connexion refusée après la mise à jour", "Réseau > VPN", 72, "Depuis la mise à jour du poste, connexion impossible : le client VPN affiche une erreur.", Reinstall, "Le client VPN redémarre en boucle."),
        new("5102", "VPN coupé en télétravail", "Réseau > VPN", 33, "Le VPN se coupe toutes les dix minutes à la maison.", Reinstall),
        new("5103", "Accès VPN impossible depuis la maison", "Réseau > VPN", 93, "Connexion impossible : message de certificat invalide au lancement du VPN.", Certificate),
        new("5104", "VPN très lent", "Réseau > VPN", 95, "Le VPN est lent depuis lundi.", Closing),
        new("5105", "VPN ne démarre pas", "Réseau > VPN", 96, "Le client VPN ne se lance plus.", Closing),
        // No repeated text, but nothing beyond the closing habit learnt from the others.
        new("5106", "Jeton VPN refusé", "Réseau > VPN", 97, "Le jeton matériel est refusé à l’ouverture du VPN.", "Résolu."),
        new("5201", "Imprimante du deuxième étage hors ligne", "Impression", 20, "L’imprimante n’apparaît plus.", Closing),
        new("5202", "Écran noir au démarrage", "Poste de travail", 21, "L’écran reste noir.", Closing),
        new("5203", "Pièce jointe bloquée dans Outlook", "Messagerie", 22, "Outlook bloque une pièce jointe.", Closing),
        new("5301", "Connexion Wi-Fi impossible au troisième étage", "Réseau > Wi-Fi", 50, "Impossible de se connecter au Wi-Fi.", "La borne Wi-Fi du troisième étage a été redémarrée et son canal changé."),
        new("5302", "Connexion Wi-Fi impossible en salle de réunion", "Réseau > Wi-Fi", 51, "Le portable ne voit pas le réseau.", "Le poste a été associé de nouveau au réseau Wi-Fi invité après suppression de l’ancien profil."),
        new("5401", "Connexion à Outlook impossible", "Messagerie", 60, "Outlook demande le mot de passe en boucle.", "Le profil Outlook a été recréé et le cache des identifiants vidé."),
        new("5402", "Connexion messagerie impossible sur le téléphone", "Messagerie", 61, "Le téléphone refuse le compte.", "Le compte de messagerie a été supprimé puis ajouté de nouveau sur le téléphone."),
        new("5501", "Bourrage papier sur l’imprimante de l’accueil", "Impression", 70, "Le papier se coince.", "Le galet d’entraînement usé a été remplacé.")
    ];

    // The synthetic library, with more invented tickets when a check needs them.
    internal static async Task<(TicketLibraryStore Store, string Installation)> LibraryAsync(string root, params Fixture[] extra)
    {
        Directory.CreateDirectory(root);
        var store = new TicketLibraryStore(Path.Combine(root, "relais-assistant.db"));
        var start = new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero);
        foreach (var ticket in Library.Concat(extra))
        {
            var date = start.AddDays(ticket.Day);
            var seed = new TicketLibrarySeed
            {
                Ticket = new(ticket.Id, Site + "/front/ticket.form.php?id=" + ticket.Id), Title = ticket.Title, StatusCode = 6, Status = "Clos",
                Category = ticket.Category, LastModifiedRaw = date.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
                LastModifiedAt = date, LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = date.AddDays(1)
            };
            var rows = new List<string[]> { new[] { "Description initiale", "", "Demandeur synthétique", ticket.Description, "", "" } };
            if (ticket.FollowUp.Length > 0) rows.Add(["Suivi", "", "Technicien synthétique", ticket.FollowUp, "", ""]);
            rows.Add(["Solution", "", "Technicien synthétique", ticket.Solution, "", ""]);
            if (ticket.SecondSolution.Length > 0) rows.Add(["Solution", "", "Technicien synthétique", ticket.SecondSolution, "", ""]);
            await store.SaveDetailAsync(seed, new TicketDetailResult
            {
                Ticket = seed.Ticket, Title = seed.Title, ReadAt = date.AddDays(1), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
                Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
                { Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Rows = rows, Complete = true } }]
            }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");
        }
        return (store, ObjectIdentity.Installation(Site + "/front/ticket.form.php?id=1"));
    }

    private static string Id(RelaisSolutionSource source) => source.Ticket.Id;
    private static string Solution(string id) => Library.Single(t => t.Id == id).Solution;

    // Every quoted passage is a slice of its source excerpt, itself the start of the solution recorded in the ticket.
    private static void RequireExact(RelaisLocalAnswer answer)
    {
        foreach (var source in answer.Sources)
            Require(Solution(Id(source)).StartsWith(source.Excerpt, StringComparison.Ordinal) && source.Excerpt.Length > 0, "Extrait inexact pour le ticket " + Id(source));
        foreach (var point in answer.Points)
        {
            var source = answer.Sources.Single(s => s.Key == point.SourceKey);
            Require(point.Quote.Length >= 8 && source.Excerpt.Contains(point.Quote, StringComparison.Ordinal), "Citation inexacte : " + point.Quote);
        }
        if (answer.Mode == "model") Require(answer.Sources.Single(s => s.Key == answer.SourceKey).Excerpt.Contains(answer.Quote, StringComparison.Ordinal), "Citation du modèle inexacte.");
    }

    private static string Describe(RelaisLocalAnswer answer) => answer.Mode + " · " + answer.Message + " · sources " + string.Join(",", answer.Sources.Select(Id))
        + " · semblables " + string.Join(",", answer.Similar.Select(s => s.Ticket.Id)) + " · suggestions " + string.Join(" | ", answer.Suggestions.Select(s => s.Label));

    // "problème de vpn": only the two real solutions are cited, the closing texts never.
    internal static async Task GenericClosureAsync(string root)
    {
        var (store, installation) = await LibraryAsync(root);
        var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "problème de vpn", "", null, default);
        Console.WriteLine("TRACE problème de vpn : " + Describe(answer));
        Require(answer.Mode == "sources" && answer.Points.Count == 2, "Deux solutions documentées attendues : " + Describe(answer));
        Require(answer.Sources.Select(Id).Order().SequenceEqual(["5101", "5102", "5103"]), "Seuls les tickets à solution réelle sont cités : " + Describe(answer));
        Require(answer.Sources.All(s => !s.Excerpt.Contains("résolu", StringComparison.OrdinalIgnoreCase) && s.Excerpt != "Résolu."), "Une clôture générique est citée.");
        var reinstall = answer.Points.Single(p => answer.Sources.Single(s => s.Key == p.SourceKey).Excerpt == Reinstall);
        Require(reinstall.Also.Count == 1 && answer.Points.Any(p => answer.Sources.Single(s => s.Key == p.SourceKey).Excerpt == Certificate),
            "Les deux tickets de même solution forment un seul point, la seconde solution un autre.");
        // The freshest of equally relevant solutions comes first.
        Require(Id(answer.Sources[0]) == "5103", "La solution la plus récente passe devant à pertinence égale : " + Describe(answer));
        Require(answer.SimilarCount == 3 && answer.Similar.Select(s => s.Ticket.Id).Order().SequenceEqual(["5104", "5105", "5106"]),
            "Les tickets VPN sans solution documentée sont listés comme semblables : " + Describe(answer));
        Require(answer.Steps.Count >= 4 && answer.StopReason.Length > 0 && answer.Examined >= 6, "Les étapes de la recherche sont rendues.");
        RequireExact(answer);
    }

    // Only a closing text, or a solution stating no action, answers the question: say so, list them, offer a broader search.
    internal static async Task UndocumentedAsync(string root)
    {
        var (store, installation) = await LibraryAsync(root);
        var slow = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "VPN lent", "", (_, _) => throw new Exception("Le moteur ne doit pas démarrer"), default);
        Console.WriteLine("TRACE VPN lent : " + Describe(slow));
        Require(slow.Mode == "undocumented" && slow.Sources.Count == 0 && slow.Points.Count == 0 && slow.Answer.Length == 0
            && slow.Message == "Aucune solution documentée : 1 ticket en parle sans expliquer la résolution."
            && slow.Similar.Single().Ticket.Id == "5104", "Clôture seule : aucune solution documentée attendue : " + Describe(slow));
        Require(slow.Suggestions.Any(s => s.Broad && s.Question == "VPN" && s.Label.Contains("3 tickets", StringComparison.Ordinal)),
            "Une recherche plus large est proposée : " + Describe(slow));
        var token = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "jeton VPN", "", null, default);
        Require(token.Mode == "undocumented" && token.Similar.Single().Ticket.Id == "5106", "Une solution sans action n’est pas citée : " + Describe(token));
        var wider = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "VPN", "VPN lent", null, default, broad: true);
        Require(wider.Mode == "sources" && wider.Sources.Select(Id).Order().SequenceEqual(["5101", "5102", "5103"]), "La suggestion plus large retrouve les solutions : " + Describe(wider));
        var nothing = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "grille-pain quantique", "", null, default);
        Require(nothing.Mode == "empty" && nothing.Sources.Count == 0 && nothing.Similar.Count == 0, "Rien ne correspond : " + Describe(nothing));
    }

    // A vague question over several subjects is answered by a question; picking a subject refines the search.
    internal static async Task ClarifyAndFollowUpAsync(string root)
    {
        var (store, installation) = await LibraryAsync(root);
        var vague = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "connexion impossible", "", null, default);
        Console.WriteLine("TRACE connexion impossible : " + Describe(vague));
        Require(vague.Mode == "clarify" && vague.Sources.Count == 0, "Question vague : clarification attendue : " + Describe(vague));
        Require(new[] { "VPN", "Wi-Fi", "Messagerie" }.All(topic => vague.Suggestions.Any(s => s.Question == topic && s.Label.StartsWith(topic + " · 2 tickets", StringComparison.Ordinal)))
            && vague.Suggestions.Any(s => s.Broad && s.Question == "connexion impossible"), "Les sujets viennent des catégories : " + Describe(vague));
        var vpn = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "VPN", "connexion impossible", null, default);
        Console.WriteLine("TRACE VPN après connexion impossible : " + Describe(vpn));
        Require(vpn.Mode == "sources" && vpn.Sources.All(s => VpnTickets.Contains(Id(s))) && vpn.Sources.Count == 3
            && Id(vpn.Sources[0]) is "5101" or "5103", "Le sujet choisi ne cite que le VPN : " + Describe(vpn));
        // A follow-up without a subject of its own keeps the previous one: the Wi-Fi access point restarted is left out.
        var restart = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "redémarrer", "problème de vpn", null, default);
        var alone = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "redémarrer", "", null, default, broad: true);
        Console.WriteLine("TRACE redémarrer après problème de vpn : " + Describe(restart) + " / seul : " + Describe(alone));
        Require(restart.Mode == "sources" && restart.Sources.All(s => VpnTickets.Contains(Id(s))) && restart.Sources.Any(s => Id(s) == "5101")
            && alone.Sources.Any(s => Id(s) == "5301"), "La relance affine la recherche précédente : " + Describe(restart));
        var certificate = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "certificat", "problème de vpn", null, default);
        Require(certificate.Mode == "sources" && certificate.Sources.Single().Ticket.Id == "5103", "Une précision sans sujet garde le sujet précédent : " + Describe(certificate));
        var all = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "connexion impossible", "", null, default, broad: true);
        string[][] subjects = [VpnTickets, ["5301", "5302"], ["5401", "5402"]];
        Require(all.Mode == "sources" && all.Points.Count >= 3 && subjects.All(subject => all.Sources.Take(3).Any(s => subject.Contains(Id(s)))),
            "Toutes les solutions sur demande, une par sujet d’abord : " + Describe(all));
        foreach (var answer in new[] { vpn, restart, alone, certificate, all }) RequireExact(answer);
    }

    // The local model leads with one sentence whose citation is checked; an invented citation leaves the solutions quoted as they are.
    internal static async Task ModelLeadAsync(string root)
    {
        var (store, installation) = await LibraryAsync(root);
        static Task<string> Faithful(string input, CancellationToken _)
        {
            using var request = JsonDocument.Parse(input);
            var first = request.RootElement.GetProperty("sources")[0].GetProperty("solution").GetString()!;
            var sentence = first.Split(" : ")[0];
            return Task.FromResult(JsonSerializer.Serialize(new { source = "S1", quote = sentence, answer = "Vérifiez d’abord ce point." }));
        }
        var led = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "problème de vpn", "", Faithful, default);
        Require(led.Mode == "model" && led.Answer.Length > 0 && led.SourceKey == led.Points[0].SourceKey && led.Points[0].Quote == led.Quote && led.Points.Count == 2,
            "Synthèse vérifiée attendue : " + Describe(led));
        RequireExact(led);
        var invented = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "problème de vpn", "",
            (_, _) => Task.FromResult("""{"source":"S1","quote":"Désactiver le pare-feu du poste.","answer":"Désactivez le pare-feu."}"""), default);
        Require(invented.Mode == "sources" && invented.Answer.Length == 0 && invented.Quote.Length == 0 && invented.Points.Count == 2
            && invented.Steps.Any(s => s.Label.StartsWith("Synthèse du modèle local écartée", StringComparison.Ordinal)), "Une citation inventée est écartée : " + Describe(invented));
        RequireExact(invented);
    }

    // The closing habit is learnt from the data: a fix repeated within one family of tickets stays a solution.
    internal static Task ClosuresAsync()
    {
        var learnt = RelaisClosures.Learn([
            ("a", "VPN lent", Closing), ("b", "Imprimante en panne", Closing), ("c", "Écran noir", Closing), ("d", "Outlook bloqué", "Problème résolu ; ticket clôturé"),
            ("e", "Lecteur Atlas bloqué", "Remplacer la courroie du lecteur Atlas."), ("f", "Lecteur Atlas bloqué", "Remplacer la courroie du lecteur Atlas."),
            ("g", "Lecteur Atlas muet", "Remplacer la courroie du lecteur Atlas."), ("h", "Badge refusé", "Fait.")]);
        string[] Words(string text) => TicketLibraryResolutionService.RelaisContentWords(text);
        HashSet<string> Title(string text) => Words(text).ToHashSet(StringComparer.Ordinal);
        Require(!learnt.Documents(Words(Closing), Title("VPN lent")), "Le texte répété sur des sujets différents est une clôture.");
        Require(learnt.Documents(Words("Remplacer la courroie du lecteur Atlas."), Title("Lecteur Atlas bloqué")), "Le même correctif d’une famille de tickets reste une solution.");
        Require(!learnt.Documents(Words("Résolu."), Title("Badge refusé")) && !learnt.Documents(Words("Badge refusé"), Title("Badge refusé")),
            "Une solution sans action, faite de mots de clôture ou du titre, n’est pas une solution.");
        Require(learnt.Documents(Words("Badge réactivé dans la console d’accès."), Title("Badge refusé")), "Une action documentée reste une solution.");
        // Two words: a fix naming what its tickets are about stays a solution; a text naming nothing of them is a closure,
        // but its words, kept to one family, must not turn another terse fix into a closure.
        var terse = RelaisClosures.Learn([
            ("a", "VPN lent", Closing), ("b", "Imprimante en panne", Closing), ("c", "Écran noir", Closing),
            ("t1", "Toner vide", "Toner remplacé."), ("t2", "Toner épuisé", "Toner remplacé."), ("t3", "Plus de toner", "Toner remplacé."),
            ("p1", "Imprimante pâle", "Cartouche remplacée."), ("p2", "Impression pâle", "Cartouche remplacée."), ("p3", "Imprimante qui bave", "Cartouche remplacée.")]);
        Require(terse.Documents(Words("Toner remplacé."), Title("Toner vide")), "Un correctif de deux mots qui nomme le sujet de ses tickets reste une solution.");
        Require(!terse.Documents(Words("Cartouche remplacée."), Title("Imprimante pâle")), "Un texte de deux mots qui ne nomme rien de ses tickets reste une clôture.");
        Require(terse.Documents(Words("Batterie remplacée."), Title("Batterie HS")), "Les mots d’un texte propre à une famille ne font pas d’autres clôtures.");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var stopped = false;
        try { RelaisClosures.Learn([("a", "VPN lent", Closing)], stop.Token); }
        catch (OperationCanceledException) { stopped = true; }
        Require(stopped, "Une question arrêtée n’attend pas la fin de l’apprentissage des clôtures.");
        return Task.CompletedTask;
    }
}
