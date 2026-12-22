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
            Row("Suivi", "01/03/2026 10:00", "Inventaire des outils terminé."),
            Row("Suivi", "02/03/2026 08:00", "Le ventilateur de remplacement est commandé."), Row("Suivi", "02/03/2026 11:30", "Passage prévu jeudi matin à l’atelier."));
        await Add("6102", "Compresseur à l’arrêt", 4, "", Row("Description initiale", "", "Le compresseur de l’atelier ne démarre plus."));
        await Add("6103", "Scie grippée", 6, "Clos", Row("Description initiale", "", "La scie de l’atelier est grippée."));
        await Add("6104", "Perceuse bloquée", 6, "Clos", Row("Description initiale", "", "Le mandrin de la perceuse reste bloqué."), Row("Solution", "", "Le mandrin a été nettoyé puis graissé."));

        var drafts = 0;
        var sent = new List<string>();
        async Task<(RelaisLocalAnswer Answer, RelaisJournal Journal)> Ask(string question, RelaisThread? thread = null, bool publicOnly = false, bool quotes = true)
        {
            var journal = new RelaisJournal();
            using var noting = RelaisJournal.Use(journal);
            var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, question, "", default, publicOnly, talk: new()
            {
                Quotes = quotes, Thread = thread,
                Write = (writing, text, _, _) =>
                {
                    sent.Add(text);
                    if (!RelaisPrompts.Decides(writing)) drafts++;
                    return Task.FromResult(writing.Instructions == RelaisPrompts.SameTicket.Instructions ? "oui"
                        : RelaisPrompts.IsUnderstanding(writing) ? """{"objet":"atelier","genre":"recherche","recherche":"atelier"}""" : "non");
                }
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
        const string absence = "Le ticket #6199 n’est pas dans la bibliothèque de ce poste.";
        Require(missing.Message == absence && missing.Similar.Count == 0 && !missing.Named, "Un ticket inconnu est dit absent, sans en montrer un autre : " + missing.Message);
        var (solved, quiet) = await Ask("Dans le ticket #6104, le mandrin a-t-il été nettoyé ?");
        const string solution = "Le mandrin a été nettoyé puis graissé.";
        Require(solved.Sources.Single().Ticket.Id == "6104" && solved.Sources.Single().Excerpt.Contains(solution, StringComparison.Ordinal)
            && quiet.Steps().All(step => (string?)step!["etape"] != "dossier"), "Un ticket réglé répond par sa solution.");
        var (hidden, _) = await Ask(done, publicOnly: true);
        static bool PrivateText(RelaisLocalAnswer answer)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(answer);
            return new[] { "Ventilateur du tour bruyant", "Le ventilateur du tour siffle, il faudrait le remplacer.", "Inventaire des outils terminé.",
                "Le ventilateur de remplacement est commandé.", "Passage prévu jeudi matin à l’atelier." }
                .Any(text => json.Contains(System.Text.Json.JsonSerializer.Serialize(text)[1..^1], StringComparison.Ordinal));
        }
        Require(!hidden.Message.Contains("6101", StringComparison.Ordinal) && hidden.Similar.Count == 0 && !PrivateText(hidden) && PrivateText(open),
            "Un public limité aux solutions publiées n’apprend rien d’un ticket ouvert.");

        drafts = 0;
        var (status, _) = await Ask("Quel est le statut du ticket #6104 ?", quotes: false);
        const string closed = "Au relevé du 03/03/2026, le ticket #6104 est « Clos ».";
        Require(drafts == 0 && status.Message == closed && status.Sources.Single().Excerpt.Contains(solution, StringComparison.Ordinal)
            && status.Points.Single().SourceKey == status.Sources.Single().Key && status.Similar.Count == 0, "État seul, avec la carte de la solution : " + status.Message);
        var (several, _) = await Ask("État des tickets #6104, #6102 et #6199 ?", quotes: false);
        Require(drafts == 0 && several.Message == closed + " " + state.Message + " " + absence && several.Sources.Single().Ticket.Id == "6104"
            && several.Similar.Single().Ticket.Id == "6102", "Chaque état demandé est donné sans rédaction : " + several.Message);
        drafts = 0;
        var (procedure, _) = await Ask("Quel est le statut du ticket #6104 et quelle procédure suivre ?", quotes: false);
        Require(drafts == 1, "La demande de procédure conserve la rédaction : " + procedure.Message);
        var (mixed, _) = await Ask("Quelle solution pour les tickets #6104 et #6199 ?");
        Require(mixed.Sources.Single().Ticket.Id == "6104" && mixed.Message.Contains(solution, StringComparison.Ordinal)
            && mixed.Message.EndsWith(absence, StringComparison.Ordinal), "L’absence accompagne la solution : " + mixed.Message);

        var ids = Enumerable.Range(6201, 12).Select(n => "#" + n).ToList();
        async Task<string> Missing(int count) => (await Ask("État des tickets " + string.Join(", ", ids.Take(count)) + " ?")).Answer.Message;
        var ten = string.Join(' ', ids.Take(10).Select(id => "Le ticket " + id + " n’est pas dans la bibliothèque de ce poste."));
        Require(await Missing(10) == ten && await Missing(12) == ten + " 2 numéros n’ont pas été vérifiés.", "La limite de dix numéros est annoncée seulement si elle est dépassée.");
        var (extra, _) = await Ask("Quelle solution pour les tickets " + string.Join(", ", ids.Take(10)) + " et #6104 ?");
        Require(extra.Message == ten + " 1 numéro n’a pas été vérifié." && extra.Sources.Count == 0 && extra.Points.Count == 0,
            "La solution du onzième ticket reste hors de la réponse : " + extra.Message);
        await Add("6105", "Courroie tendue", 0, "Clos");
        await Add("6106", "Courroie changée", 2, "RÉSOLU");
        Require((await Ask("Statut des tickets #6105 et #6106 ?")).Answer.Message ==
            "Au relevé du 03/03/2026, le ticket #6105 est « Clos ». Au relevé du 03/03/2026, le ticket #6106 est « RÉSOLU ».", "Un code inconnu ou contradictoire ne dément pas le libellé.");
        static string Closure(string id) => "Comment le ticket #" + id + " a-t-il été clos ?";
        Require((await Ask(Closure("6199"))).Answer.Message == absence && (await Ask(Closure("6104"))).Answer.Message == "Le dossier indiqué ne précise pas comment il a été clos.",
            "Seul un dossier trouvé peut manquer de précisions sur sa clôture.");
        foreach (var id in new[] { "6101", "6104", "6199" })
        {
            var (limited, log) = await Ask(Closure(id), publicOnly: true);
            Require(limited.Message == "Aucune solution publiée ne correspond à cette demande." && limited.Similar.Count == 0 && limited.Sources.Count == 0
                && !PrivateText(limited) && log.Steps().All(step => (string?)step!["etape"] != "dossier"), "La clôture privée ne se déduit pas de la réponse publique : " + limited.Message);
        }

        // A private note kept in the library is counted, never repeated: not on the card, not to the model, not in the journal.
        static string[] Marked(string kind, string date, string text, string infos, string audience) => [kind, date, "Technicien synthétique", text, infos, audience];
        await Add("6107", "Étau desserré", 2, "En cours (Attribué)", Row("Description initiale", "01/03/2026 09:00", "L’étau de l’atelier se desserre."),
            Row("Suivi", "01/03/2026 10:00", "La vis de serrage est commandée."),
            Marked("Suivi", "02/03/2026 08:00", "Témoin un : le devis de l’étau est refusé.", "", "Privée"),
            Marked("Tâche", "02/03/2026 09:00", "Témoin deux : le devis attend le chef.", "", "Ambiguë"),
            Marked("Suivi", "02/03/2026 10:00", "Témoin trois : le devis est toujours refusé.", "Privé", ""));
        await Add("6108", "Lampe cassée", 2, "En cours (Attribué)", Row("Description initiale", "01/03/2026 09:00", "La lampe de l’établi est cassée."),
            Marked("Suivi", "02/03/2026 08:00", "Témoin quatre : lampe interdite.", "", "Privée"));
        var readable = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        foreach (var question in new[] { "Où en est le ticket #6107 ?", "Le devis demandé dans #6107 a-t-il bien été refusé ?" })
        {
            sent.Clear();
            var (kept, log) = await Ask(question);
            Require(kept.Similar.Single() is { Ticket.Id: "6107" } card && card.Passages.Select(p => p.Section).SequenceEqual(["Description du ticket", "Suivi du 01/03/2026"]),
                "Le dernier suivi montré est le dernier suivi public : " + question + " " + string.Join(" | ", kept.Similar.SelectMany(t => t.Passages).Select(p => p.Section + " " + p.Texte)));
            var everything = System.Text.Json.JsonSerializer.Serialize(kept, readable) + "\n" + System.Text.Json.JsonSerializer.Serialize(log.Steps(), readable) + "\n" + string.Join('\n', sent);
            Require(everything.Contains("L’étau de l’atelier se desserre.", StringComparison.Ordinal) && !everything.Contains("Témoin", StringComparison.Ordinal),
                "Une note interne ne sort ni dans la réponse, ni dans le journal, ni vers le modèle : " + question);
        }
        Require((await Ask("Où en est le ticket #6107 ?")).Answer.Message == "Au relevé du 03/03/2026, le ticket #6107 n’est pas résolu : il est « En cours (Attribué) ». "
            + "3 suivis internes ou de visibilité incertaine ne sont pas repris ici : lisez-les dans GLPI."
            && (await Ask("Où en est le ticket #6108 ?")).Answer.Message.EndsWith(". Un suivi interne ou de visibilité incertaine n’est pas repris ici : lisez-le dans GLPI.", StringComparison.Ordinal),
            "Le technicien sait que des notes internes existent, et où les lire.");
        var guarded = (await store.GetAsync(ObjectIdentity.Key(installation, "Ticket", "6107"), default))!;
        Require(RelaisIncidentIntent.TicketText(guarded) == "Étau desserré\nL’étau de l’atelier se desserre.\nSuivi : La vis de serrage est commandée.",
            "Le dossier lu par le modèle s’arrête aux suivis publics : " + RelaisIncidentIntent.TicketText(guarded));
        var listed = RelaisNamedTickets.Mention(guarded, new HashSet<string>(StringComparer.Ordinal) { "devis" }, new("Description du ticket", "L’étau de l’atelier se desserre."));
        Require(listed.Passages.Select(p => p.Texte).SequenceEqual(["L’étau de l’atelier se desserre.", "La vis de serrage est commandée."]),
            "Un incident listé ne montre pas non plus de note interne : " + string.Join(" | ", listed.Passages.Select(p => p.Texte)));

        var key = ObjectIdentity.Key(installation, "Ticket", "6101");
        var changed = (await store.GetAsync(key, default))!.Seed;
        changed.StatusCode = 4;
        changed.Status = "En attente";
        changed.LastModifiedRaw = "2026-03-04 12:00:00";
        changed.LastModifiedAt = changed.ObservedAt.AddDays(1);
        changed.ObservedAt = changed.ObservedAt.AddDays(2);
        await store.ObserveSeedAsync(changed);
        var (pending, _) = await Ask("Où en est le ticket #6101 ?");
        Require(await store.GetAsync(key, default) is { DetailsCurrent: false, Detail: not null } && pending.Similar.Single().Passages.Count == 0
            && pending.Message == "Au relevé du 05/03/2026, le ticket #6101 n’est pas résolu : il est « En attente ».", "Un détail périmé ne fournit aucun passage au nouveau relevé : " + pending.Message);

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
