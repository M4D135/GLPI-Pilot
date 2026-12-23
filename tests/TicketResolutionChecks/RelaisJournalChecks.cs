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
        async Task<(string Answer, List<(RelaisWriting Writing, string Text)> Read, List<string> Replies, JsonArray Steps)> Ask(RelaisJournal? journal)
        {
            List<(RelaisWriting, string)> read = [];
            List<string> replies = [];
            using var noting = RelaisJournal.Use(journal);
            var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, question, "", default, talk: new RelaisTalk
            {
                Write = RelaisJournal.Heard((writing, text, _, _) =>
                {
                    read.Add((writing, text));
                    replies.Add(text.Contains("vibre fort", StringComparison.Ordinal) ? "oui" : "non");
                    return Task.FromResult(replies[^1]);
                }),
                Vectors = (texts, _) => Task.FromResult<byte[][]?>(texts.Select(_ => new byte[] { 127, 1 }).ToArray()),
                Rank = (_, passages, _) => Task.FromResult<float[]?>(passages.Select(p => p.Contains("laboratoire", StringComparison.Ordinal) ? 3.25f : -2f).ToArray())
            });
            return (answer.Mode + "|" + answer.Message + "|" + JsonSerializer.Serialize(answer.Similar), read, replies, journal?.Steps() ?? []);
        }
        var silent = await Ask(null);
        var heard = await Ask(new RelaisJournal());
        Require(silent.Answer == heard.Answer && silent.Read.SequenceEqual(heard.Read) && silent.Answer.StartsWith("incidents|", StringComparison.Ordinal),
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
        Require(said.Count == heard.Read.Count && said.Any(step => (string?)step["cle"] == key && (string?)step["dit"] == "oui"), "Chaque avis du modèle est noté avec son ticket : " + Names());
        var calls = steps.Where(step => (string?)step["etape"] == "modele").ToList();
        Require(calls.Count == heard.Read.Count && calls.Select(step => (string?)step["reponse"]).SequenceEqual(heard.Replies) && (string?)One("modele")["consigne"] == "avis"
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
            RelaisJournal.Judged(key, "Hotte", false, new(false, -1.25, true));
            RelaisJournal.Measured(new(0, 400, 900, 1, 60, 950, 960, true));
            RelaisJournal.Judged(key, "Hotte", true, new(true));
        }
        var opinions = measured.Steps().Select(step => step!.AsObject()).Where(step => (string?)step["etape"] == "avis").ToList();
        Require((double?)opinions[0]["ecart"] == -1.25 && (bool)opinions[0]["reflechi"]! && opinions[1]["ecart"] is null && !(bool)opinions[1]["reflechi"]!, "L’hésitation du modèle est notée : " + measured.Steps().ToJsonString());

        // Two questions at once keep their own notes, and a note that fails never reaches the question.
        RelaisJournal one = new(), other = new();
        await Task.WhenAll(Noted(one, "a"), Noted(other, "b"), Noted(null, "c"));
        Require(!one.Steps().ToJsonString().Contains("\"b\"", StringComparison.Ordinal) && one.Steps().Select(step => (string?)step!["name"]).SequenceEqual(Enumerable.Repeat("a", 20))
            && other.Steps().Select(step => (string?)step!["name"]).SequenceEqual(Enumerable.Repeat("b", 20)), "Deux questions en même temps gardent chacune leur journal.");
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

        var cached = new RelaisJournal();
        var readings = 0;
        using (RelaisJournal.Use(cached))
        {
            var confirm = RelaisAnswer.Remembered(async (_, _, _, again, _) =>
            {
                await Task.Yield();
                readings++;
                RelaisJournal.Measured(new(0, 400, 900, 1, 60, 950, 960, true, Preference: again ? -3 : -1, ThoughtTokens: again ? 90 : 0));
                return new(false, again ? -3 : -1, again);
            })!;
            foreach (var again in new[] { false, true, false })
            {
                var accepted = await confirm(question, "Hotte", false, again, default);
                Require(!accepted.Yes && accepted.Gap == (readings == 1 ? -1 : -3), "Le refus et sa marge sont conservés.");
                RelaisJournal.Judged(key, "Hotte", !again, accepted);
            }
        }
        var refusals = cached.Steps().Where(step => (string?)step!["etape"] == "avis").ToList();
        Require(readings == 2 && refusals.Count == 2 && (double?)refusals[0]!["ecart"] == -1 && (double?)refusals[1]!["ecart"] == -3
            && !(bool)refusals[0]!["reflechi"]! && (bool)refusals[1]!["reflechi"]!, "Un retour du cache ne crée pas un troisième avis : " + cached.Steps());
        await RecordingsAsync(Path.Combine(root, "essais"));

        static async Task Noted(RelaisJournal? journal, string name)
        {
            using var noting = RelaisJournal.Use(journal);
            for (var i = 0; i < 20; i++) { RelaisJournal.Note("essai", () => new { name }); await Task.Yield(); }
        }
    }

    private static async Task RecordingsAsync(string root)
    {
        var notices = new List<string>();
        static string FileOf(RelaisJournalRun run) => Path.Combine(run.Folder, RelaisJournalRun.FileName);
        async Task<RelaisJournalRun> Start(string id, DateTimeOffset? at = null, int limit = 4096, Action<string>? notify = null)
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, id)).FullName;
            var run = new RelaisJournalRun(folder, "", at ?? DateTimeOffset.Now, (_, notice) => (notify ?? notices.Add)(notice),
                path => Task.FromResult<object?>(path), limit);
            await run.StartAsync(new { nom = "" }, default);
            return run;
        }
        var time = DateTimeOffset.Now.AddMinutes(-1);
        var first = await Start("20261214-120000-f00000", time);
        var broken = Directory.CreateDirectory(Path.Combine(root, "20261214-120001-ffffff")).FullName;
        var partial = Path.Combine(broken, RelaisJournalRun.FileName);
        await File.WriteAllTextAsync(partial + ".tmp", "{");
        Require(RelaisJournalRun.Last(root).Folder == first.Folder && !File.Exists(FileOf(first) + ".tmp"), "Un en-tête temporaire reste invisible.");
        await File.WriteAllTextAsync(partial, "{\"type\":\"debut\"");
        Require(RelaisJournalRun.Last(root).Folder == first.Folder, "Un ancien en-tête tronqué ne masque pas un journal lisible.");
        var later = await Start("20261214-120000-100000", time.AddTicks(1));
        Require(RelaisJournalRun.Last(root).Folder == later.Folder, "Une fraction de seconde départage deux essais.");
        var tied = await Start("20261214-120000-000000", time.AddTicks(1));
        var older = await Start("20261214-120000-eeeeee", time);
        Require(RelaisJournalRun.Last(root).Folder == tied.Folder, "À début égal, l’ordre enregistré tranche. Une date antérieure reste antérieure.");
        Require(RelaisJournalRun.Last(root, older.Id).Folder == older.Folder && RelaisJournalRun.Last(root, "../" + older.Id).Folder == "",
            "L’essai affiché est retrouvé par son seul nom, même après un recul de l’horloge.");
        var note = Path.Combine(tied.Folder, "note.txt");
        await File.WriteAllTextAsync(note, "à conserver");
        RelaisJournalRun.Delete(RelaisJournalRun.Last(root).Folder);
        Require(await File.ReadAllTextAsync(note) == "à conserver" && !File.Exists(FileOf(tied)) && RelaisJournalRun.Last(root).Folder == later.Folder,
            "La suppression préserve les fichiers personnels et l’essai précédent.");
        RelaisJournalRun.Delete(older.Folder);
        Require(!Directory.Exists(older.Folder), "Le dossier vide est supprimé.");
        Require(RelaisJournalRun.Last(root, older.Id).Folder == "", "Un essai disparu ne désigne jamais le dernier.");

        JsonObject answer = new() { ["state"] = "preview", ["preview"] = new JsonObject() };
        var summary = RelaisJournal.ActionSummary(answer);
        Require((string?)summary?["mode"] == "action" && summary!["preview"] is null && RelaisJournal.ActionSummary(new() { ["state"] = "search" }) is null,
            "Une action ne garde que son résumé et une demande de recherche attend sa réponse.");
        later.Question("", new() { ["type"] = "question", ["reponse"] = summary }, answer);
        Require((int?)answer["journal"] == 1 && (string?)answer["essai"] == later.Id && answer["preview"] is JsonObject, "Une préparation porte son numéro et son essai.");
        RelaisJournalRun.CheckTrial(JsonSerializer.SerializeToElement(answer), later.Id);
        RelaisJournalRun.CheckTrial(JsonSerializer.SerializeToElement(new { }), later.Id);
        foreach (var id in new[] { first.Id, null })
        {
            try { RelaisJournalRun.CheckTrial(JsonSerializer.SerializeToElement(answer), id); throw new InvalidDataException("Avis accepté hors de son essai."); }
            catch (InvalidOperationException error) when (error.Message == "Cette réponse appartient à un essai terminé.") { }
        }
        Require((string?)await later.StopAsync() == later.Folder && notices.SequenceEqual([""]) && File.ReadAllLines(FileOf(later)).Length == 3,
            "L’arrêt demandé attend la question, puis la fin.");
        File.Delete(FileOf(first));
        Require(await first.StopAsync() is null && notices.SequenceEqual(["", RelaisJournalRun.Failed]) && !File.Exists(FileOf(first)),
            "Un arrêt impossible signale la panne à la page sans recréer un journal sans en-tête.");

        var closing = await Start("fermeture");
        using var lifetime = new CancellationTokenSource();
        closing.Arm(lifetime.Token);
        closing.Question("", new() { ["type"] = "question" }, new());
        lifetime.Cancel();
        await closing.DrainAsync();
        var recovered = RelaisJournalReview.Read(File.ReadLines(FileOf(closing)));
        Require(recovered.Entries.Single().Number == 1 && recovered.End is null, "La fermeture conserve la dernière question sans simuler un arrêt demandé.");

        var expired = await Start("retard", DateTimeOffset.Now.AddHours(-13));
        JsonObject late = new();
        expired.Question("", new() { ["type"] = "question" }, late);
        await expired.StopAsync();
        Require(!late.ContainsKey("journal") && File.ReadAllLines(FileOf(expired)).Length == 2 && notices[^1].Contains("douze heures", StringComparison.Ordinal),
            "Après douze heures, la question arrive sans être enregistrée.");
        var closed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var idle = await Start("repos", DateTimeOffset.Now.AddHours(-12), notify: closed.SetResult);
        idle.Arm();
        Require((await closed.Task.WaitAsync(TimeSpan.FromSeconds(5))).Contains("douze heures", StringComparison.Ordinal)
            && File.ReadAllLines(FileOf(idle)).Length == 2, "Un essai sans nouvelle question se termine seul.");

        const int limit = 1300;
        var small = await Start("limite", limit: limit);
        small.Question("", new() { ["type"] = "question" }, new());
        var mark = new { type = "avis", n = 1, avis = "bonne", commentaire = new string('a', 500) };
        await small.MarkAsync(1, mark);
        try { await small.MarkAsync(1, mark); throw new InvalidDataException("Avis de trop accepté."); }
        catch (InvalidOperationException error) when (error.Message == RelaisJournalRun.Ended) { }
        await small.StopAsync();
        var lines = File.ReadAllLines(FileOf(small));
        Require(lines.Length == 4 && lines.Sum(line => line.Length + 1) <= limit && lines[^1].Contains("taille maximale", StringComparison.Ordinal)
            && small.Judged == 1, "Chaque avis compte, même répété, et la fin tient dans la limite.");
        var full = await Start("question", limit: limit);
        JsonObject tooLong = new();
        full.Question("", new() { ["type"] = "question", ["question"] = new string('a', limit) }, tooLong);
        await full.StopAsync();
        Require(tooLong.Count == 0 && File.ReadAllLines(FileOf(full)).Length == 2 && notices[^1].Contains("taille maximale", StringComparison.Ordinal),
            "Une question qui ne tiendrait pas dans le journal n’est pas numérotée.");

        var burst = await Start("suite", limit: 32768);
        for (var n = 1; n <= 301; n++) burst.Question("", new() { ["type"] = "question" }, new());
        await burst.StopAsync();
        var saved = File.ReadAllLines(FileOf(burst));
        Require(saved.Length == 302 && saved.Skip(1).Take(300).Select(line => (int)JsonNode.Parse(line)!["n"]!).SequenceEqual(Enumerable.Range(1, 300))
            && saved[^1].Contains("300 questions", StringComparison.Ordinal), "Les écritures en attente précèdent la fin, sans perdre ni répéter un numéro.");

        var failed = await Start("avis");
        failed.Question("", new() { ["type"] = "question" }, new());
        await failed.MarkAsync(1, mark);
        File.Delete(FileOf(failed));
        try { await failed.MarkAsync(1, mark); throw new InvalidDataException("Échec d’écriture ignoré."); }
        catch (InvalidOperationException error) when (error.Message == RelaisJournalRun.Failed) { }
        Require(notices[^1] == RelaisJournalRun.Failed, "Un avis impossible à écrire arrête l’essai.");
        var inaccessible = await Start("inaccessible", notify: message => { notices.Add(message); throw new UnauthorizedAccessException(); });
        RelaisJournalRun.Delete(inaccessible.Folder);
        var count = notices.Count;
        JsonObject intact = new() { ["message"] = "Réponse" };
        inaccessible.Question("", new() { ["type"] = "question" }, intact);
        await inaccessible.StopAsync();
        Require(notices.Count == count + 1 && notices[^1] == RelaisJournalRun.Failed && !intact.ContainsKey("journal") && (string?)intact["message"] == "Réponse",
            "La question survit à la perte d’accès, même si la notification échoue aussi.");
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

    internal static Task LongNumbers()
    {
        foreach (var length in new[] { 10, 11, 15, 20 })
        {
            var review = Read(new Asked { Message = "Voir le ticket " + new string('8', length) });
            var report = RelaisJournalReview.Report(review, texts: false);
            var finding = report["questions"]![0]!["constats"]![0]!;
            Require((string?)finding["code"] == "numero-inconnu" && (string?)finding["detail"] == "T2"
                && RelaisJournalReview.Markdown(report).Contains("numero-inconnu (T2)", StringComparison.Ordinal),
                $"L’alias remplace les {length} chiffres du numéro inconnu.");
        }
        return Task.CompletedTask;
    }

    internal static Task ValidMarks()
    {
        var review = RelaisJournalReview.Read([
            JsonSerializer.Serialize(new { type = "debut", format = RelaisJournalReview.JournalFormat }),
            """{"type":"question","n":1,"question":"Panne ?"}""",
            """{"type":"avis","n":1,"avis":"fausse"}""",
            """{"type":"avis","n":1,"avis":"bonne"}""",
            """{"type":"avis","n":1,"avis":"inconnu"}""",
            """{"type":"question","n":2,"question":"Suite ?"}""",
            """{"type":"avis","n":2,"avis":"inconnu"}""",
            """{"type":"avis","n":"1","avis":"fausse"}""",
            """{"type":"avis","n":0,"avis":"bonne"}""",
            """{"type":"avis","avis":"bonne"}"""
        ]);
        var totals = RelaisJournalReview.Report(review, false)["totaux"]!;
        Require((int)totals["jugees"]! == 1 && (int)totals["bonnes"]! == 1, "Le dernier avis valide reste compté.");
        Require(review.Unreadable == 5 && review.Entries[1].Verdict is null, "Un numéro ou un verdict invalide compte pour une ligne illisible.");
        return Task.CompletedTask;
    }

    internal static Task UnicodeLines()
    {
        var review = RelaisJournalReview.Read([
            JsonSerializer.Serialize(new { type = "debut", format = RelaisJournalReview.JournalFormat }),
            """{"type":"question","n":1,"question":"Avant"}""",
            """{"type":"question","n":2,"question":"\uD800"}""",
            """{"type":"question","n":3,"reponse":{"points":[{"quote":"\udfff"}]}}""",
            """{"type":"question","n":4,"question":"Après \uD83D\uDE00"}""",
            """{"type":"fin"}"""
        ]);
        Require(review.Unreadable == 2 && review.Entries.Select(entry => entry.Number).SequenceEqual([1, 4])
            && review.End is not null, "Seules les lignes aux substituts isolés sont écartées.");
        Require(RelaisJournalReview.Html(review).Contains("Après", StringComparison.Ordinal), "La page privée reste lisible après une ligne abîmée.");
        return Task.CompletedTask;
    }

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

        // Older or incomplete journals can omit fields or encode numbers as strings.
        Finds("", "Deuxième numéro demandé", new() { Text = $"Tickets {Right} et {Lost} sur l’imprimante", Similar = [Mention(Right), Mention(Lost)] });
        Finds("numero-inconnu", "Numéro court inventé", new() { Message = "Voir le ticket 42." });
        Finds("numero-inconnu", "Numéro après une espace", new() { Message = "Voir # 789." });
        Finds("", "Quantité sans référence", new() { Message = "Il reste 42 feuilles." });
        var undecided = new { etape = "avis", cle = Key(Right), ecart = .2 };
        Finds("", "Avis sans décision", new() { Judged = [], More = [undecided] });
        var reread = Read(new Asked { More = [undecided] });
        Require(Codes(reread) == "" && (int)RelaisJournalReview.Report(reread, false)["questions"]![0]!["avisOui"]! == 1, "Relecture sans verdict après un accord");
        Finds("ticket-refuse-montre", "Relecture sans verdict après un refus", new() { Judged = [(Right, "non", 6)], More = [undecided] });
        var requested = new { etape = "lecture", dossier = Lost.ToString() };
        Finds("dossier-absent", "Lecture sans résultat", new() { Text = $"Ticket {Lost}", Mode = "advice", More = [requested, new { etape = "dossier", absents = new[] { Lost.ToString() } }] });
        Finds("dossier-ignore", "Lecture suivie d’un résultat", new() { Text = $"Ticket {Lost}", Mode = "advice", More = [requested, new { etape = "dossier", tickets = new[] { new { cle = Key(Lost) } } }] });
        var absent = Read(new Asked { More = [new { etape = "dossier", absents = new object[] { Lost, -1, 0, 1.5, "12x", "１２", "12345678901" } }] });
        Require(Codes(absent) == "dossier-absent" && absent.Entries[0].Findings.Single().Detail == "#" + Lost, "Seul le numéro entier est absent");
        static Asked Quote(string quote) => new()
        {
            Sources = [new { key = Key(Right), excerpt = "Couper le courant" }], Points = [new { sourceKey = Key(Right), quote }],
            More = [new { etape = "pieces", pieces = new[] { new { cle = Key(Right), texte = "Brancher le câble" } } }]
        };
        Finds("citation-infidele", "Jointure de deux passages", Quote("courant Brancher"));
        Finds("", "Deux passages cités séparément", Quote("le courant […] Brancher le câble"));
        Finds("texte-sans-source", "Point vide", new() { Mode = "written", Points = [new { }, new { sourceKey = " " }] });
        Finds("", "Point avec référence", new() { Mode = "written", Points = [new { sourceKey = Key(Right) }] });
        Finds("question-en-erreur", "Délai dépassé", new() { Answered = false, Error = new { type = "TaskCanceledException", message = "Délai dépassé" } });
        Finds("", "Arrêt après un accord", new() { Answered = false, Error = new { type = "OperationCanceledException", message = "Question arrêtée." } });
        Finds("", "Arrêt explicite", new() { Answered = false, Error = new { type = "OperationCanceledException", arret = true } });
        Finds("", "Réponse interrompue", new() { Text = $"Imprimante ticket {Right}", Similar = [], Error = new { type = "OperationCanceledException", arret = true } });
        Finds("question-en-erreur", "Délai confirmé malgré le message générique", new() { Answered = false, Error = new { type = "TaskCanceledException", arret = false, message = "Question arrêtée." } });
        Finds("", "Valeurs vides", new() { Unverified = [null!, "", "  "] });
        Finds("recherche-eloignee", "Recherche différente de la lecture", new() { Words = "batterie", More = [new { etape = "lecture", genre = "recherche", mots = "imprimante" }] });
        Finds("", "Lecture différente de la recherche", new() { More = [new { etape = "lecture", genre = "recherche", mots = "batterie" }] });
        Finds("composant-absent", "Casse de l’état", new() { Components = new { search = new { state = "Unavailable" }, other = new { state = "Used" } } });
        static Asked Cited(int id) => new() { Mode = "written", Mark = "Conseil", Similar = [], Judged = [], Message = $"Voir le ticket #{id}." };
        Finds("", "Ticket classé cité sans carte", Cited(Right));
        Finds("numero-inconnu,rien-montre", "Autre ticket cité", Cited(Lost));
        var different = Read(new Asked { Text = "Imprimante ticket 4012", Mode = "chat" },
            new Asked { Text = "Imprimante ticket 401 2", Mode = "chat", Similar = [Mention(Wrong)], Judged = [] });
        Require(Codes(different, 1) == "", "Groupes de chiffres distincts");
        static RelaisJournalReview.Review Measures(string ms, string omises) => RelaisJournalReview.Read([
            JsonSerializer.Serialize(new { type = "debut", format = RelaisJournalReview.JournalFormat }),
            JsonSerializer.Serialize(new { type = "question", n = 1, reponse = new { mode = "chat" }, ms, omises })]);
        var measures = Measures("31000.5", "3");
        Require(Codes(measures) == "lent,etapes-omises" && measures.Entries[0].Findings.Last().Detail == "3 étapes", "Durée et compteur en texte");
        Require(Codes(Measures("Infinity", "2.5")) == "" && Codes(Measures("30000", "-1")) == "", "Durée non finie, seuil et compteurs invalides");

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
        Require(!(bool)report["textesInclus"]! && report["questions"]!.AsArray().All(row =>
            row!["question"] is null && row["reponse"] is null && row["commentaire"] is null), "Le rapport à transmettre exclut questions, réponses et commentaires.");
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
        var aliases = rows[1]!["montres"]!.AsArray().Select(alias => (string)alias!).ToList();
        Require(aliases.Count == 2 && aliases.All(alias => alias.StartsWith('T')) && aliases.Append((string)rows[0]!["attendu"]!).Distinct().Count() == 3, "Trois tickets distincts exigent trois alias");
        const string privateText = "contenu-prive";
        var unusual = Read(new Asked { Source = privateText, Kind = privateText, Mode = privateText, Verdict = Verdict("bonne"),
            Components = new Dictionary<string, object> { [privateText] = new { state = "fallback" } },
            More = [new { etape = "dossier", absents = new[] { "42 " + privateText, Lost.ToString() } }] },
            new Asked { Answered = false, Judged = [], Error = new { type = privateText } });
        // Exercise the report filter independently of the reader's verdict validation.
        unusual.Entries[0].Verdict!["avis"] = privateText;
        unusual.Header["modele"] = @"C:\contenu-prive\modele.gguf";
        unusual.Header["application"] = "5.9.0-" + privateText;
        unusual.Header["commit"] = new string('a', 40) + privateText;
        unusual.Header["debut"] = "2026-12-14T20:30:00+01:00" + privateText;
        unusual.End!["fin"] = privateText;
        unusual.Entries[0].Question["reglages"]!["reasoning"] = privateText;
        var filtered = RelaisJournalReview.Report(unusual, false);
        var first = filtered["questions"]![0]!;
        Require(new[] { "modele", "application", "commit", "debut", "fin" }.All(name => (string?)filtered[name] == "autre")
            && new[] { "source", "genre", "mode", "avis" }.All(name => (string?)first[name] == "autre")
            && (string?)filtered["raisonnement"]![0] == "autre" && (string?)filtered["source"]![0] == "autre", "Métadonnées libres dans le rapport");
        Require(unusual.Entries[0].Findings.Single(f => f.Code == "dossier-absent").Detail == "#" + Lost, "Numéro suivi de texte privé");
        var findings = filtered["questions"]!.AsArray().SelectMany(row => row!["constats"]!.AsArray()).ToList();
        Require(findings.Count(f => (string?)f!["code"] is ("question-en-erreur" or "composant-absent") && (string?)f!["detail"] == "") == 2
            && RelaisJournalReview.Html(unusual).Contains(privateText, StringComparison.Ordinal), "Détails réservés à la page privée");
        foreach (var shared in new[] { filtered.ToJsonString(), RelaisJournalReview.Markdown(filtered) })
            Require(!shared.Contains(privateText, StringComparison.Ordinal), "Texte privé transmis");
        var model = RelaisModelCatalog.Language(RelaisModelCatalog.Qwen4Id).Name;
        review.Header["modele"] = model;
        review.Header["commit"] = new string('a', 40);
        var known = RelaisJournalReview.Report(review, false);
        Require((string?)known["modele"] == model && (string?)known["commit"] == new string('a', 40) && (string?)known["application"] == "5.9.0"
            && (string?)known["debut"] == "2026-12-14T20:30:00+01:00" && (string?)known["fin"] == "2026-12-14T21:00:00+01:00"
            && (string?)known["source"]![0] == "cache" && (string?)known["raisonnement"]![0] == "fast" && (string?)rows[0]!["genre"] == "recherche"
            && (string?)rows[0]!["mode"] == "incidents" && (string?)rows[0]!["avis"] == "fausse", "Métadonnées reconnues altérées");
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
        // Phase timing: startup, search, reranking, reading and drafting are reported separately rather than dumped into "autre".
        var phased = Read(new Asked
        {
            Ms = 12_000,
            More =
            [
                new { ms = 2500, etape = "reclassement", candidats = 4, duree = 1600, reussi = true },
                new { ms = 5500, etape = "demarrage", passeFinale = true, preparation = true, duree = 3000 },
                new { ms = 11_500, etape = "redaction", passeFinale = true, reussi = true, arret = "", appels = 0, demarrageMs = 3000, premierMotMs = 4200, duree = 9000 }
            ]
        });
        var phasedReport = RelaisJournalReview.Report(phased, texts: false);
        var etapes = phasedReport["questions"]![0]!["etapes"]!;
        Require((double)etapes["demarrage"]! == 3.0 && (double)etapes["reclassement"]! == 2.0 && (double)etapes["redaction"]! == 6.0 && (double)etapes["autre"]! == 0.5,
            "La ventilation par phase distingue démarrage, reclassement, rédaction et autre : " + etapes.ToJsonString());
        const string lead = "Le profil doit être remplacé.", ask = "Quel message voyez-vous à la connexion ?";
        Require(RelaisDraftRequest.Reserved(lead, true, 0, 1) == RelaisPrompts.LeadsOnly + "\n" + lead && RelaisDraftRequest.Reserved(ask, true, 0, 1) == ask
            && RelaisDraftRequest.Reserved(lead, true, 1, 1) == lead && RelaisDraftRequest.Reserved(lead, false, 0, 1) == lead,
            "Des pistes seules portent leur réserve dans le texte ; une question, une solution lue et une autre conversation ne la portent pas.");
        Require(RelaisDraftRequest.FinalPassBudget("fast") == TimeSpan.FromSeconds(35)
            && RelaisDraftRequest.FinalPassBudget("balanced") == TimeSpan.FromSeconds(55)
            && RelaisDraftRequest.FinalPassBudget("deep") == TimeSpan.FromSeconds(90),
            "Les plafonds de la passe finale facultative sont 35 s / 55 s / 90 s.");
        return Task.CompletedTask;
    }
}
