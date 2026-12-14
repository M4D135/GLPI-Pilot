using System.Text.Json.Nodes;
using GlpiPilot.Core;

/// <summary>A ticket named by its number is answered for whatever its state: an open one by its dated state and its own words, a missing one by saying
/// that it is missing. Nothing is confirmed that no solution establishes.</summary>
internal static class RelaisNamedTicketsChecks
{
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }

    internal static async Task RunAsync(string root)
    {
        Directory.CreateDirectory(root);
        var store = new TicketLibraryStore(Path.Combine(root, "nommes.db"));
        const string site = "https://atelier.example.test/glpi";
        var installation = ObjectIdentity.Installation(site + "/front/ticket.form.php?id=1");
        async Task Add(string id, string title, int code, string status, params string[][] rows)
        {
            var date = new DateTimeOffset(2026, 3, 2, 12, 0, 0, TimeSpan.Zero);
            var seed = new TicketLibrarySeed
            {
                Ticket = new(id, site + "/front/ticket.form.php?id=" + id), Title = title, StatusCode = code, Status = status, Category = "Atelier",
                LastModifiedRaw = "2026-03-02 12:00:00", LastModifiedAt = date, LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = date.AddDays(1)
            };
            await store.SaveDetailAsync(seed, new TicketDetailResult
            {
                Ticket = seed.Ticket, Title = title, ReadAt = date.AddDays(1), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
                Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
                    { Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Complete = true, Rows = [.. rows] } }]
            }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "synthetique");
        }
        static string[] Row(string kind, string date, string text) => [kind, date, "Technicien synthétique", text, "", ""];
        await Add("6101", "Ventilateur du tour bruyant", 2, "En cours (Attribué)", Row("Description initiale", "01/03/2026 09:00", "Le ventilateur du tour siffle, il faudrait le remplacer."),
            Row("Suivi", "02/03/2026 08:00", "Le ventilateur de remplacement est commandé."), Row("Suivi", "02/03/2026 11:30", "Passage prévu jeudi matin à l’atelier."));
        await Add("6102", "Compresseur à l’arrêt", 4, "", Row("Description initiale", "", "Le compresseur de l’atelier ne démarre plus."));
        await Add("6103", "Scie grippée", 6, "Clos", Row("Description initiale", "", "La scie de l’atelier est grippée."));
        await Add("6104", "Perceuse bloquée", 6, "Clos", Row("Description initiale", "", "Le mandrin de la perceuse reste bloqué."), Row("Solution", "", "Le mandrin a été nettoyé puis graissé."));

        async Task<(RelaisLocalAnswer Answer, RelaisJournal Journal)> Ask(string question, RelaisThread? thread = null, bool publicOnly = false)
        {
            var journal = new RelaisJournal();
            using var noting = RelaisJournal.Use(journal);
            var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, question, "", default, publicOnly, talk: new()
            {
                Quotes = true, Thread = thread,
                Write = (writing, _, _, _) => Task.FromResult(writing.Instructions == RelaisPrompts.SameTicket.Instructions ? "oui"
                    : RelaisPrompts.IsUnderstanding(writing) ? """{"objet":"atelier","genre":"recherche","recherche":"atelier"}""" : "non")
            });
            return (answer, journal);
        }

        const string done = "Le remplacement du ventilateur demandé dans #6101 a-t-il bien été effectué ?";
        var (open, heard) = await Ask(done);
        Require(open.Message == "Je ne peux pas confirmer cette action à partir du dossier indiqué. Au relevé du 03/03/2026, le ticket #6101 n’est pas résolu : il est « En cours (Attribué) »."
            && open.Mode == "advice" && open.Sources.Count == 0 && open.Points.Count == 0 && open.Named, "Un ticket ouvert nommé est dit ouvert, à la date du relevé, sans rien confirmer : " + open.Message);
        Require(open.Similar.Single() is { Ticket.Id: "6101" } shown && shown.Passages.Select(p => p.Section).SequenceEqual(["Description du ticket", "Suivi du 02/03/2026", "Suivi du 02/03/2026"])
            && shown.Passages[1].Texte == "Le ventilateur de remplacement est commandé." && shown.Passages[2].Texte == "Passage prévu jeudi matin à l’atelier.",
            "Le ticket est montré avec sa description, le suivi qui parle de la question et le dernier suivi daté.");
        var (followed, _) = await Ask("Du coup, est-ce que tout est en ordre pour l’atelier ?", RelaisThread.After(null, "ventilateur", done, open.Message, []));
        Require(followed.Similar.Single().Ticket.Id == "6101" && followed.Sources.Count == 0 && followed.Message.EndsWith("le ticket #6101 n’est pas résolu : il est « En cours (Attribué) ».", StringComparison.Ordinal),
            "La question suivante reste sur ce ticket : " + followed.Message);

        var (state, _) = await Ask("Où en est le ticket #6102 ?");
        Require(state.Message == "Au relevé du 03/03/2026, le ticket #6102 n’est pas résolu : il est « En attente »." && state.Similar.Single().Passages.Single().Texte == "Le compresseur de l’atelier ne démarre plus.",
            "Une question sur l’état reçoit l’état seul, même quand GLPI n’en donnait que le code : " + state.Message);
        Require((await Ask("Quel est le statut du ticket 6103 ?")).Answer.Message == "Au relevé du 03/03/2026, le ticket #6103 est « Clos », mais la bibliothèque n’en garde pas de solution vérifiée.", "Un ticket clos sans solution est dit clos.");

        var (missing, absent) = await Ask("Le remplacement du ventilateur demandé dans #6199 a-t-il bien été effectué ?");
        Require(missing.Message.EndsWith("Le ticket #6199 n’est pas dans la bibliothèque de ce poste.", StringComparison.Ordinal) && missing.Similar.Count == 0 && !missing.Named, "Un ticket inconnu est dit absent, sans en montrer un autre.");
        var (solved, quiet) = await Ask("Dans le ticket #6104, le mandrin a-t-il été nettoyé ?");
        Require(solved.Sources.Single().Ticket.Id == "6104" && quiet.Steps().All(step => (string?)step!["etape"] != "dossier"), "Un ticket réglé répond par sa solution.");
        var (hidden, _) = await Ask(done, publicOnly: true);
        Require(!hidden.Message.Contains("6101", StringComparison.Ordinal) && hidden.Similar.Count == 0, "Un public limité aux solutions publiées n’apprend rien d’un ticket ouvert.");

        // What was looked up by number is written down, and the review tells a named ticket that is not there.
        var note = heard.Steps().Select(step => step!.AsObject()).Single(step => (string?)step["etape"] == "dossier");
        Require((string?)note["tickets"]![0]!["etat"] == "En cours (Attribué)" && (string?)note["tickets"]![0]!["releve"] == "03/03/2026" && note["absents"]!.AsArray().Count == 0, "Le journal garde l’état lu et sa date.");
        static string Line(int number, string question, RelaisLocalAnswer answer, RelaisJournal journal) => new JsonObject
        {
            ["type"] = "question", ["n"] = number, ["question"] = question, ["source"] = "cache", ["ms"] = 900, ["etapes"] = journal.Steps(),
            ["reponse"] = System.Text.Json.JsonSerializer.SerializeToNode(answer, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))
        }.ToJsonString();
        var review = RelaisJournalReview.Read([new JsonObject { ["type"] = "debut", ["format"] = RelaisJournalReview.JournalFormat }.ToJsonString(),
            Line(1, done, open, heard), Line(2, "Le ticket #6199 est-il réglé ?", missing, absent)]);
        Require(review.Entries[0].Findings.Count == 0 && review.Entries[0].Shown.SequenceEqual(["6101"]), "Un ticket ouvert montré n’a rien d’incohérent : " + string.Join(", ", review.Entries[0].Findings.Select(f => f.Code)));
        Require(review.Entries[1].Findings.Single() is { Code: "dossier-absent", Detail: "#6199" }, "Un ticket nommé absent de la bibliothèque est signalé : " + string.Join(", ", review.Entries[1].Findings.Select(f => f.Code)));
        Require(RelaisJournalReview.Html(review).Contains("Ticket nommé · #6101 trouvé, « En cours (Attribué) » au relevé du 03/03/2026", StringComparison.Ordinal), "La page privée dit que le ticket a été cherché par son numéro.");
    }
}
