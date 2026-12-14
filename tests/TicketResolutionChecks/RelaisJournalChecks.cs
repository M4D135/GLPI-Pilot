using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

/// <summary>The trial journal: what a question goes through is noted as it happens without changing the answer, and the review finds
/// what does not hold, names the step where an answer was lost, and lets no text out of the workstation.</summary>
internal static class RelaisJournalChecks
{
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }

    internal static async Task RecorderAsync(string root)
    {
        var store = new TicketLibraryStore(Path.Combine(root, "journal.db"));
        const string site = "https://atelier.example.test/glpi";
        var installation = ObjectIdentity.Installation(site + "/front/ticket.form.php?id=1");
        async Task Add(string id, string title, string description)
        {
            var date = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
            var seed = new TicketLibrarySeed
            {
                Ticket = new(id, site + "/front/ticket.form.php?id=" + id), Title = title, StatusCode = 2, Status = "En cours", Category = "Atelier",
                LastModifiedRaw = "2026-01-01 09:00:00", LastModifiedAt = date, LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = date.AddHours(1)
            };
            await store.SaveDetailAsync(seed, new TicketDetailResult
            {
                Ticket = seed.Ticket, Title = title, ReadAt = date.AddHours(1), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
                Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
                {
                    Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Complete = true,
                    Rows = [["Description initiale", "", "", description, "", ""]]
                } }]
            }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "synthetique");
            var kept = await store.GetAsync(TicketLibraryRules.Key(seed.Ticket), default) ?? throw new InvalidOperationException("Ticket synthétique absent.");
            await store.RelaisSaveDescriptionsAsync(RelaisVectors.Model, [new(kept.Key, false, kept.ContentHash, [127, 1])], default);
        }
        await Add("48301", "Hotte du laboratoire", "La hotte aspirante du laboratoire vibre fort au démarrage.");
        await Add("48302", "Hotte de la cuisine", "La hotte aspirante de la cuisine reste éteinte.");
        const string question = "Y a-t-il un ticket sur la hotte aspirante du laboratoire qui vibre ?";
        var read = 0;
        async Task<(string Answer, int Read, JsonArray Steps)> Ask(RelaisJournal? journal)
        {
            read = 0;
            using var noting = RelaisJournal.Use(journal);
            var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, question, "", default, talk: new RelaisTalk
            {
                Write = RelaisJournal.Heard((_, text, _, _) => { read++; return Task.FromResult(text.Contains("vibre fort", StringComparison.Ordinal) ? "oui" : "non"); }),
                Vectors = (texts, _) => Task.FromResult<byte[][]?>(texts.Select(_ => new byte[] { 127, 1 }).ToArray()),
                Rank = (_, passages, _) => Task.FromResult<float[]?>(passages.Select(p => p.Contains("laboratoire", StringComparison.Ordinal) ? 3.25f : -2f).ToArray())
            });
            return (answer.Mode + "|" + answer.Message + "|" + JsonSerializer.Serialize(answer.Similar), read, journal?.Steps() ?? []);
        }
        var silent = await Ask(null);
        var heard = await Ask(new RelaisJournal());
        Require(silent.Answer == heard.Answer && silent.Read == heard.Read && silent.Answer.StartsWith("incidents|", StringComparison.Ordinal),
            "Enregistrer ne change ni la réponse ni ce que le modèle lit : " + silent.Answer + " / " + heard.Answer);
        Require(!RelaisJournal.On && silent.Steps.Count == 0, "Hors enregistrement, rien n’est noté.");
        var steps = heard.Steps.Select(step => step!.AsObject()).ToList();
        string Names() => string.Join(",", steps.Select(step => (string?)step["etape"]));
        JsonObject One(string name) => steps.FirstOrDefault(step => (string?)step["etape"] == name) ?? throw new InvalidOperationException("Étape absente : " + name + " dans " + Names());
        var key = ObjectIdentity.Key(installation, "Ticket", "48301");
        Require((string?)One("recherche")["ou"] == "descriptions" && One("recherche").ToJsonString().Contains(key, StringComparison.Ordinal)
            && One("recherche")["mots"]!.ToJsonString().Contains("hotte", StringComparison.Ordinal), "La recherche dit où, avec quels mots, et ce qu’elle trouve : " + Names());
        Require((string?)One("classement")["tickets"]![0]!["cle"] == key && (double)One("classement")["tickets"]![0]!["score"]! == 3.25, "Le classement garde l’ordre et les notes.");
        var said = steps.Where(step => (string?)step["etape"] == "avis").ToList();
        Require((string?)One("lecture")["genre"] == "incident" && ((string?)One("lecture")["recherche"])!.Contains("hotte", StringComparison.Ordinal), "Ce que les mots suffisent à comprendre est dit aussi : " + heard.Steps.ToJsonString());
        Require(said.Count == heard.Read && said.Any(step => (string?)step["cle"] == key && (string?)step["dit"] == "oui"), "Chaque avis du modèle est noté avec son ticket : " + Names());
        Require(steps.Count(step => (string?)step["etape"] == "modele") == heard.Read && (string?)One("modele")["consigne"] == "avis"
            && ((string?)One("modele")["texte"])!.Contains("hotte", StringComparison.Ordinal), "Ce que le modèle lit et répond est gardé.");
        Require((string?)One("retenus")["cles"]![0] == key && steps.All(step => step.ContainsKey("ms")), "Les tickets retenus et l’heure de chaque étape sont notés.");

        Require(steps.Where(step => (string?)step["etape"] == "modele").All(step => step.ContainsKey("duree")) && steps.Zip(steps.Skip(1)).All(pair => (long)pair.First["ms"]! <= (long)pair.Second["ms"]!),
            "L’heure d’une étape n’est pas remplacée par sa durée : " + heard.Steps.ToJsonString());
        // Whatever the message, the journal says what it was taken for: here no model reads it.
        async Task<string> Taken(string message)
        {
            var journal = new RelaisJournal();
            using (RelaisJournal.Use(journal)) await TicketLibraryRelaisAssistant.AskAsync(store, installation, message, "", default);
            return string.Join(",", journal.Steps().Select(step => step!.AsObject()).Where(step => (string?)step["etape"] == "lecture").Select(step => (string?)step["genre"]));
        }
        foreach (var (message, kind) in new[] { ("Bonjour", "conversation"), ("hotte aspirante éteinte", "recherche"), ("ça ne marche pas", "vague"), ("Y a-t-il un ticket sur la hotte ?", "incident") })
            Require(await Taken(message) is var taken && taken == kind, "« " + message + " » est noté « " + taken + " » au lieu de « " + kind + " ».");
        // The engine tells how close the two answers were, and whether the model thought: the next opinion carries it, the one after does not.
        var measured = new RelaisJournal();
        using (RelaisJournal.Use(measured))
        {
            RelaisJournal.Measured(new(0, 400, 900, 1, 60, 950, 960, true, Preference: -1.25, ThoughtTokens: 90));
            RelaisJournal.Judged(key, "Hotte", false, false);
            RelaisJournal.Measured(new(0, 400, 900, 1, 60, 950, 960, true));
            RelaisJournal.Judged(key, "Hotte", true, true);
        }
        var opinions = measured.Steps().Select(step => step!.AsObject()).Where(step => (string?)step["etape"] == "avis").ToList();
        Require((double?)opinions[0]["ecart"] == -1.25 && (bool)opinions[0]["reflechi"]! && opinions[1]["ecart"] is null && !(bool)opinions[1]["reflechi"]!, "L’hésitation du modèle est notée : " + measured.Steps().ToJsonString());

        // Two questions at once keep their own notes, and a note that fails never reaches the question.
        RelaisJournal one = new(), other = new();
        await Task.WhenAll(Noted(one, "a"), Noted(other, "b"), Noted(null, "c"));
        Require(one.Steps().ToJsonString().Contains("\"a\"", StringComparison.Ordinal) && !one.Steps().ToJsonString().Contains("\"b\"", StringComparison.Ordinal)
            && one.Steps().Count == 20 && other.Steps().Count == 20, "Deux questions en même temps gardent chacune leur journal.");
        var broken = new RelaisJournal();
        using (RelaisJournal.Use(broken))
        {
            RelaisJournal.Note("essai", () => throw new InvalidOperationException("donnée illisible"));
            for (var i = 0; i < RelaisJournal.MaximumSteps + 5; i++) RelaisJournal.Note("essai", () => new { i });
        }
        Require(broken.Steps().Count == RelaisJournal.MaximumSteps && broken.Omitted == 6, "Une étape illisible ou de trop est comptée, jamais propagée.");
        var built = false;
        RelaisJournal.Note("essai", () => { built = true; return new { }; });
        Require(!built, "Sans enregistrement, la donnée d’une étape n’est même pas préparée.");

        static async Task Noted(RelaisJournal? journal, string name)
        {
            using var noting = RelaisJournal.Use(journal);
            for (var i = 0; i < 20; i++) { RelaisJournal.Note("essai", () => new { name }); await Task.Yield(); }
        }
    }

    // A small journal written by hand: every ticket number, title and text in it must stay out of the report.
    private const string Home = "0123456789abcdef01234567", Title = "Imprimante Orion du hall", Other = "Scanner Vega de l’accueil";
    private const int Right = 48213, Wrong = 48214, Lost = 48299;
    private static string Key(int id) => Home + ":ticket:" + id;
    private static object Mention(int id, string title = Title) => new { key = Key(id), ticket = new { id = id.ToString(), url = "https://atelier.example.test/glpi/front/ticket.form.php?id=" + id }, title,
        passages = new[] { new { section = "Description du ticket", texte = "L’imprimante Orion du hall reste bloquée." } } };
    private sealed class Asked
    {
        public string Text = "Y a-t-il un ticket sur l’imprimante du hall ?", Kind = "recherche", Words = "imprimante hall", Mode = "incidents", Message = "Voici les tickets qui décrivent ce problème.", Conversation = "c1", Source = "cache";
        public List<(int Id, string Said, double? Gap)> Judged = [(Right, "oui", 6.5), (Wrong, "non", 7)];
        public List<int> Found = [Right, Wrong], Ranked = [Right, Wrong];
        public double Best = 2.5;
        public List<object> Similar = [Mention(Right)], Sources = [], Points = [];
        public string[] Unverified = [];
        public object? Components, Error;
        public string Mark = "";
        public int Ms = 4200, Omitted;
        public bool Answered = true;
        public object? Verdict;
        public List<object> More = [];
    }
    private static RelaisJournalReview.Review Read(params Asked[] asked)
    {
        var lines = new List<string> { JsonSerializer.Serialize(new { type = "debut", format = RelaisJournalReview.JournalFormat, nom = "Matinée", application = "5.9.0", commit = "abc", debut = "2026-12-14T20:30:00+01:00", profil = "tech",
            poste = "Poste privé", modele = "Qwen4" }) };
        for (var i = 0; i < asked.Length; i++)
        {
            var q = asked[i];
            List<object> steps = [new { ms = 10, etape = "modele", consigne = "lecture", texte = q.Text, reponse = "{}", ms_ = 0 },
                new { ms = 12, etape = "lecture", genre = q.Kind, recherche = q.Words, sujet = "", dossier = (string?)null, echec = false, redite = false, mots = q.Words },
                new { ms = 60, etape = "recherche", ou = "descriptions", mots = q.Words.Split(' '), parMots = q.Found.Select(Key), examines = 12, motInconnu = "" }];
            if (q.Ranked.Count > 0) steps.Add(new { ms = 500, etape = "classement", ou = "descriptions", tickets = q.Ranked.Select((id, at) => new { cle = Key(id), titre = Title, score = q.Best - at * 4 }) });
            steps.AddRange(q.Judged.Select(j => (object)new { ms = 900, etape = "avis", cle = Key(j.Id), titre = Title, relu = false, dit = j.Said, ecart = j.Gap }));
            steps.AddRange(q.More);
            lines.Add(JsonSerializer.Serialize(new { type = "question", n = i + 1, heure = "2026-12-14T20:31:00+01:00", source = q.Source, question = q.Text, conversation = q.Conversation, reglages = new { reasoning = "fast" }, etapes = steps, omises = q.Omitted,
                reponse = q.Answered ? new { mode = q.Mode, message = q.Message, sources = q.Sources, points = q.Points, similar = q.Similar, unverified = q.Unverified, mark = q.Mark, components = q.Components } : null, erreur = q.Error, ms = q.Ms }));
            if (q.Verdict is { } verdict) lines.Add(JsonSerializer.Serialize(verdict).Replace("\"n\":0", "\"n\":" + (i + 1), StringComparison.Ordinal));
        }
        lines.Add(JsonSerializer.Serialize(new { type = "fin", fin = "2026-12-14T21:00:00+01:00", raison = "arrêt demandé" }));
        return RelaisJournalReview.Read(lines);
    }
    private static object Verdict(string avis, int? attendu = null, bool? connu = null, string commentaire = "") =>
        new { type = "avis", n = 0, avis, attendu = attendu?.ToString() ?? "", connu, commentaire, heure = "2026-12-14T20:32:00+01:00" };

    internal static Task Reviews()
    {
        static string Codes(RelaisJournalReview.Review review, int at = 0) => string.Join(",", review.Entries[at].Findings.Select(finding => finding.Code));
        static void Finds(string code, string because, Asked asked)
        {
            var found = Codes(Read(asked));
            Require(found == code, because + " attendu « " + code + " », trouvé « " + found + " ».");
        }
        Finds("", "Un échange cohérent ne donne aucun constat :", new());
        Finds("ticket-hors-recherche", "Un ticket montré que rien n’a cherché :", new() { Similar = [Mention(Right), Mention(Lost, Other)] });
        Finds("", "Un ticket demandé par son numéro peut être montré sans recherche :", new() { Text = "Y a-t-il un ticket comme le ticket " + Lost + " sur l’imprimante du hall ?", Similar = [Mention(Right), Mention(Lost, Other)] });
        Asked[] thread = [new() { Similar = [Mention(Lost, Other)], Found = [Lost], Ranked = [Lost], Judged = [(Lost, "oui", 5)] }, new() { Text = "Et pour le bac ?", Kind = "suite" },
            new() { Text = "Et le premier ticket ?", Kind = "suite", Similar = [Mention(Right), Mention(Lost, Other)] }];
        Require(Codes(Read(thread), 2).Length == 0, "Un ticket montré plus tôt dans la conversation est connu : " + Codes(Read(thread), 2));
        thread[2].Conversation = "c2";
        Require(Codes(Read(thread), 2) == "ticket-hors-recherche", "Une autre conversation n’apprend rien de celle-ci : " + Codes(Read(thread), 2));
        Finds("ticket-refuse-montre", "Un ticket montré malgré le refus du modèle :", new() { Judged = [(Right, "non", 6)] });
        Finds("numero-inconnu", "Un numéro que personne n’a donné :", new() { Message = "Voir le ticket n° 77881, qui décrit ce problème." });
        Finds("", "Un numéro lu par le modèle peut être écrit :", new() { Message = "Voir le ticket n° 77881.", More = [new { ms = 950, etape = "modele", consigne = "redaction", texte = "Suite du ticket 77881.", reponse = "Voir le ticket n° 77881.", duree = 10 }] });
        Finds("dossier-ignore", "Un dossier demandé et trouvé dont la réponse ne dit rien :", new() { Text = "Que dit le ticket " + Wrong + " sur l’imprimante du hall ?" });
        Finds("citation-infidele", "Une citation absente de sa source :", new()
        {
            Mode = "sources", Similar = [], Sources = [new { key = Key(Right), ticket = new { id = Right.ToString() }, title = Title, excerpt = "Le galet d’entraînement a été remplacé puis nettoyé." }],
            Points = [new { sourceKey = Key(Right), quote = "La carte réseau a été changée." }]
        });
        Finds("", "Une citation coupée est vérifiée morceau par morceau :", new()
        {
            Mode = "sources", Similar = [], Sources = [new { key = Key(Right), ticket = new { id = Right.ToString() }, title = Title, excerpt = "Le galet d’entraînement  a été remplacé,\npuis le bac a été nettoyé." }],
            Points = [new { sourceKey = Key(Right), quote = "Le galet d’entraînement a été remplacé […] le bac a été nettoyé." }]
        });
        Finds("texte-sans-source,accepte-non-montre,rien-montre", "Un texte rédigé sans rien montrer :", new() { Mode = "written", Similar = [], Message = "Remplacez le galet." });
        Finds("question-en-erreur", "Une question en échec :", new() { Answered = false, Judged = [], Ranked = [], Error = new { type = "IOException", message = "moteur arrêté" } });
        Finds("accepte-non-montre", "Un ticket accepté que la réponse ne montre pas :", new() { Judged = [(Right, "oui", 6), (Wrong, "oui", 5)] });
        Finds("avis-contradictoire", "Deux avis opposés sur le même ticket :", new() { Judged = [(Right, "non", 6), (Right, "oui", 6)] });
        Finds("hesitation", "Une décision prise de justesse :", new() { Judged = [(Right, "oui", .8), (Wrong, "non", 7)] });
        Finds("non-verifie", "Une valeur que les sources ne portent pas :", new() { Unverified = ["192.0.2.4"] });
        Finds("recherche-eloignee", "Des mots cherchés étrangers à la demande :", new() { Words = "portail certificat" });
        Finds("composant-absent", "Un composant remplacé par un autre chemin :", new() { Components = new { reranker = new { state = "fallback", detail = "" }, search = new { state = "used", detail = "" } } });
        Finds("lent", "Une réponse trop lente :", new() { Ms = 31_000 });
        Finds("rien-montre", "Un bon candidat et rien de montré :", new() { Similar = [], Judged = [(Right, "non", 6)], Message = "Je n’ai trouvé aucun ticket." });
        Finds("", "Rien de montré quand rien ne ressemble :", new() { Similar = [], Judged = [(Right, "non", 6)], Best = -4, Message = "Je n’ai trouvé aucun ticket." });
        Finds("etapes-omises", "Un journal incomplet :", new() { Omitted = 3 });
        var twice = Read(new Asked(), new Asked { Text = "Y a-t-il un ticket sur l'imprimante du HALL", Conversation = "c2", Similar = [Mention(Wrong)], Judged = [(Right, "non", 6), (Wrong, "oui", 6)] });
        Require(Codes(twice, 0).Length == 0 && Codes(twice, 1) == "instable", "La même question ne montre pas les mêmes tickets : « " + Codes(twice, 1) + " ».");

        // Where an answer judged wrong was lost.
        static void Breaks(string place, Asked asked) { var found = Read(asked).Entries[0].Place; Require(found == place, "Étape attendue « " + place + " », trouvée « " + found + " »."); }
        Breaks("", new() { Verdict = Verdict("bonne") });
        Breaks("reponse", new() { Verdict = Verdict("fausse") });
        Breaks("reponse", new() { Verdict = Verdict("incomplete", Right, true) });
        Breaks("recherche", new() { Verdict = Verdict("fausse", Lost, true) });
        Breaks("bibliotheque", new() { Verdict = Verdict("fausse", Lost, false) });
        Breaks("avis-du-modele", new() { Verdict = Verdict("fausse", Wrong, true) });
        Breaks("affichage", new() { Judged = [(Right, "oui", 6), (Wrong, "oui", 6)], Verdict = Verdict("fausse", Wrong, true) });
        Breaks("classement", new() { Judged = [(Right, "oui", 6)], Verdict = Verdict("fausse", Wrong, true) });
        Breaks("lecture-des-resultats", new() { Found = [Right, Lost], Ranked = [Right], Judged = [(Right, "oui", 6)], Verdict = Verdict("fausse", Lost, true) });

        // The report leaves the workstation: figures and aliases only.
        var review = Read(new Asked { Text = "Que dit le ticket " + Wrong + " sur l’imprimante du hall ?", Verdict = Verdict("fausse", Wrong, true, "Réponse privée attendue") },
            new Asked { Similar = [Mention(Right), Mention(Lost, Other)], Message = "Voir le ticket " + Right + " <script>alert(1)</script>", Verdict = Verdict("bonne") },
            new Asked { Text = "Et pour le bac ?", Kind = "suite", Words = "imprimante hall bac" });
        var report = RelaisJournalReview.Report(review, texts: false);
        foreach (var shared in new[] { report.ToJsonString(RelaisBench.Indented), RelaisJournalReview.Markdown(report) })
            foreach (var secret in new[] { Right.ToString(), Wrong.ToString(), Lost.ToString(), "Orion", "Vega", "imprimante", "bac ?", "Réponse privée", "Poste privé", "Voici", "Voir le", Home, "atelier.example" })
                Require(!shared.Contains(secret, StringComparison.OrdinalIgnoreCase), "Le rapport à transmettre contient « " + secret + " ».");
        var totals = report["totaux"]!;
        Require((string?)report["format"] == RelaisJournalReview.ReportFormat && (bool)report["complet"]! && (int)totals["questions"]! == 3 && (int)totals["jugees"]! == 2 && (int)totals["bonnes"]! == 1 && (int)totals["fausses"]! == 1
            && (int)totals["parEtape"]!["avis-du-modele"]! == 1 && (int)totals["parConstat"]!["ticket-hors-recherche"]! == 1 && (int)totals["parConstat"]!["dossier-ignore"]! == 1, "Les totaux du rapport : " + totals.ToJsonString());
        // The same ticket keeps the same alias from one question to the next.
        var rows = report["questions"]!.AsArray();
        Require((string?)rows[0]!["montres"]![0] == (string?)rows[1]!["montres"]![0] && (string?)rows[0]!["attendu"] != (string?)rows[0]!["montres"]![0] && ((string)rows[0]!["attendu"]!).StartsWith('T'),
            "Un ticket garde son alias d’une question à l’autre : " + rows.ToJsonString());
        Require(RelaisJournalReview.Report(review, texts: true).ToJsonString(RelaisBench.Indented).Contains("imprimante", StringComparison.Ordinal), "Avec les textes, la question est lisible.");
        var page = RelaisJournalReview.Html(review);
        Require(!page.Contains("<script", StringComparison.OrdinalIgnoreCase) && page.Contains("&lt;script&gt;", StringComparison.Ordinal) && page.Contains("Orion", StringComparison.Ordinal) && page.Contains("Réponse privée attendue", StringComparison.Ordinal)
            && page.Contains("Page privée", StringComparison.Ordinal) && !page.Contains("http-equiv", StringComparison.OrdinalIgnoreCase), "La page privée montre les textes, et aucun ne s’exécute.");

        // The journal is replayed by the bench of the next version.
        var replay = RelaisBench.ParseQuestions(RelaisJournalReview.Questions(review));
        Require(replay.Count == 3 && replay.All(q => q.Confidential) && replay[0].Expected!.CitedTickets.SequenceEqual([Wrong.ToString()])
            && replay[1].Expected!.CitedTickets.SequenceEqual([Right.ToString(), Lost.ToString()]) && replay[2].SameConversation && replay[2].Expected is null, "Les questions se rejouent avec les tickets attendus.");

        // A journal cut in the middle is read up to the cut; another file is refused.
        var cut = RelaisJournalReview.Read(["", "{\"type\":\"debut\",\"format\":\"" + RelaisJournalReview.JournalFormat + "\"}", "{\"type\":\"question\",\"n\":1,\"question\":\"Panne ?\",\"etapes\":\"?\",\"reponse\":7,\"ms\":\"vite\"}", "{\"type\":\"quest"]);
        Require(cut.Entries.Count == 1 && cut.Unreadable == 1 && cut.End is null && !(bool)RelaisJournalReview.Report(cut, false)["complet"]! && RelaisJournalReview.Html(cut).Length > 0 && RelaisJournalReview.Markdown(RelaisJournalReview.Report(cut, false)).Length > 0,
            "Un journal coupé reste lisible.");
        foreach (var lines in new string[][] { [], ["rien"], ["{\"type\":\"debut\",\"format\":\"autre/1\"}"] })
            try { RelaisJournalReview.Read(lines); throw new InvalidOperationException("Un fichier étranger a été accepté."); }
            catch (InvalidDataException) { }
        return Task.CompletedTask;
    }
}
