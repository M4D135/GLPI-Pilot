using System.Text.Json;
using GlpiPilot.Core;

// The examination of the assistant: what it asks, what it hides and how it marks. The library is the invented one of the checks, followed
// by later tickets that report the same troubles in other words and were solved the same way.
internal static class RelaisExamChecks
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    internal static async Task RunAsync(string root)
    {
        Questions();
        await VeilAsync();
        Marks();
        var (later, sources) = Later();
        var (store, installation) = await RelaisQualityChecks.OpenAsync(root, new([.. RelaisQualityChecks.Shipped().Tickets, .. later], []));
        await RelaisVectorChecks.IndexedAsync(store);
        var library = await store.RelaisExamLibraryAsync(installation, default);
        await PaperAsync(store, library, sources);
        await DoorsAsync(store, installation, library);
        await JudgedAsync(store, library);
        await MeasureAsync(store, installation, library);
    }

    // ── The question ─────────────────────────────────────────────────────────

    private static void Questions()
    {
        void Asks(string title, string problem, string expected)
        {
            var asked = RelaisExam.Ask(title, problem);
            Require(asked == expected, "question : « " + asked + " »");
        }
        Asks("VPN", "Bonjour,\r\n\r\nMon VPN se coupe toutes les dix minutes depuis ce matin.\r\n\r\nCordialement,\r\nPrénom Nom\r\n01 23 45 67 89", "Mon VPN se coupe toutes les dix minutes depuis ce matin.");
        Asks("Imprimante", "Salut ! L'imprimante du premier étage n'imprime plus. Merci d'avance", "L'imprimante du premier étage n'imprime plus.");
        Asks("Écran noir au démarrage", "Bonjour, aidez-moi svp", "Écran noir au démarrage. aidez-moi svp");
        Asks("Demande", "Bonjour", "");
        Asks("Incident", "Merci d’avance", "");
        Asks("Messagerie", "Outlook redemande mon mot de passe toutes les heures Merci d’avance pour votre aide", "Outlook redemande mon mot de passe toutes les heures");
        Asks("Borne", "La borne du hall affiche « merci de patienter » sans jamais finir", "La borne du hall affiche « merci de patienter » sans jamais finir");
        Asks("Scanner", "Bonjour à tous, le scanner du hall envoie des pages blanches.\nEnvoyé de mon iPhone", "le scanner du hall envoie des pages blanches.");
        Asks("Messagerie", "Outlook demande sans cesse mon mot de passe\n--\nService paie\nTél. : 01 23 45 67 89", "Outlook demande sans cesse mon mot de passe");
        Asks("Téléphone", "Le téléphone de l’accueil ne sonne plus, merci de votre aide pour le remettre en service.", "Le téléphone de l’accueil ne sonne plus, merci de votre aide pour le remettre en service.");
        var cleaned = RelaisExam.Ask("Scanner", "Le scanner envoie des pages blanches vers https://exemple.fr/depot, depuis le poste 192.168.1.20 ou le 01 23 45 67 89, comme pour le ticket #4521, écrire à nom.prenom@exemple.fr.");
        Require(cleaned.StartsWith("Le scanner envoie des pages blanches", StringComparison.Ordinal) && !cleaned.Any(char.IsDigit) && !cleaned.Contains("exemple", StringComparison.Ordinal) && !cleaned.Contains(" ,", StringComparison.Ordinal),
            "liens, adresses et numéros retirés : " + cleaned);
        var cut = RelaisExam.Ask("Long", string.Concat(Enumerable.Repeat("La messagerie se ferme quand une pièce jointe arrive. ", 40)));
        Require(cut.Length is > 300 and <= RelaisExam.QuestionLimit && cut.EndsWith("arrive.", StringComparison.Ordinal), "question coupée à une phrase : " + cut.Length);
    }

    // ── The veil ─────────────────────────────────────────────────────────────

    private static async Task VeilAsync()
    {
        Require(!RelaisExamVeil.Active && !RelaisExamVeil.Hides("160") && RelaisExamVeil.Filter("t.ticket_key").Length == 0, "sans examen, rien n’est caché");
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> late;
        using (var veil = new RelaisExamVeil("160", new HashSet<string>(StringComparer.Ordinal) { "135" }))
        {
            Require(RelaisExamVeil.Active && RelaisExamVeil.Hides("160") && RelaisExamVeil.Hides("161") && RelaisExamVeil.Hides("135") && !RelaisExamVeil.Hides("159") && !RelaisExamVeil.Hides("9"), "la question, ses copies et la suite sont cachées");
            Require(RelaisExamVeil.Hides("") && RelaisExamVeil.Hides("12a") && RelaisExamVeil.HidesKey("n’importe quoi"), "un numéro illisible est caché");
            Require(veil.Met == 6, "portes comptées : " + veil.Met);
            using (new RelaisExamVeil("50", None)) Require(RelaisExamVeil.Hides("60"), "un voile plus strict s’applique pendant qu’il est posé");
            Require(!RelaisExamVeil.Hides("60"), "le voile précédent revient");
            late = Task.Run(async () => { await released.Task; return RelaisExamVeil.Active || RelaisExamVeil.Hides("160"); });
        }
        released.SetResult();
        Require(!await late && !RelaisExamVeil.Active, "un travail qui survit à la question ne garde pas le voile");
        foreach (var wrong in new[] { "", "0", "-3", "abc" })
            try { new RelaisExamVeil(wrong, None).Dispose(); throw new Exception("voile accepté pour « " + wrong + " »"); }
            catch (InvalidDataException) { }
    }

    // ── The mark ─────────────────────────────────────────────────────────────

    private static void Marks()
    {
        const string remedy = "Remplacement du tambour, purge du spouleur et nettoyage du rouleau.";
        (int Number, string Title, string Remedy)[] told =
        [
            (90, "Écran bleu au démarrage", "Mise à jour du pilote vidéo et contrôle de la mémoire."), (100, "Imprimante des ressources humaines", remedy),
            (110, "Traceur du bureau d’études", remedy), (120, "Badge refusé au portail", "Réencodage de la carte et synchronisation du lecteur."),
            (135, "Imprimante du deuxième étage", remedy), (160, "Imprimante de la comptabilité", remedy), (170, "Imprimante de la direction", remedy),
            (180, "Téléphone muet", "Échange du combiné puis réinitialisation du poste sur le commutateur.")
        ];
        static string Key(int number) => "essai:Ticket:" + number;
        var library = new RelaisExamLibrary(told.OrderByDescending(t => t.Number).Select(t => new RelaisExamRow(Key(t.Number), t.Number.ToString(), t.Title, "Matériel")),
            told.Select(t => (Key(t.Number), TicketLibraryResolutionService.RelaisContentWords(t.Remedy))));
        Require(library.Rows.Select(row => row.Number).SequenceEqual(told.Select(t => (long)t.Number)), "tickets rangés par numéro");
        RelaisExamCase Case(int number, string problem) => RelaisExam.Case(library, Array.FindIndex(told, t => t.Number == number), problem, told.First(t => t.Number == number).Remedy) ?? throw new Exception("question refusée : " + number);
        var asked = Case(160, "Bonjour, l’imprimante de la comptabilité laisse des traces noires. Merci");
        Require(asked.Question == "l’imprimante de la comptabilité laisse des traces noires." && asked.Copies.SetEquals(["135"]) && asked.Precedents.SetEquals(["100"]) && asked.Known,
            "copie voisine cachée, précédent du même sujet gardé, autre sujet écarté : " + string.Join(",", asked.Copies) + " / " + string.Join(",", asked.Precedents));
        var alone = Case(180, "Le téléphone de l’accueil ne sonne plus depuis ce matin.");
        Require(!alone.Known && alone.Copies.Count == 0, "réparation jamais vue");
        Require(RelaisExam.Case(library, 5, "Il faut le remplacement du tambour, la purge du spouleur et le nettoyage du rouleau de l’imprimante.", remedy) is null, "la demande donne déjà la réponse");
        Require(RelaisExam.Case(library, 5, "", remedy) is { Question: "Imprimante de la comptabilité" }, "le titre seul nomme le problème");

        void Marked(RelaisExamCase question, RelaisExamTrace seen, string verdict, string cause, int? rank, string why)
        {
            var mark = RelaisExam.Mark(question, seen);
            Require(mark.Verdict == verdict && mark.Cause == cause && mark.Rank == rank && mark.Leaked == (verdict == RelaisExam.Void), why + " : " + mark);
        }
        const string half = "Vérifiez le tambour puis le rouleau.", nothing = "Rien trouvé dans les tickets.";
        Marked(asked, new(remedy, ["100"], ["100"], ["100"], true), RelaisExam.Found, "", 1, "réponse complète");
        Marked(asked, new(remedy, [], [], [], true), RelaisExam.Found, "", 0, "réponse complète sans source");
        Marked(asked, new(half, ["90", "100"], ["100"], ["100"], true), RelaisExam.Found, "", 2, "bon ticket cité, réponse courte");
        Marked(asked, new(half, ["100"], ["100"], [], true), RelaisExam.Partial, RelaisExam.NotKept, 1, "réponse incomplète");
        Marked(asked, new(nothing, ["100"], ["100"], ["100"], true), RelaisExam.Partial, RelaisExam.NotKept, 1, "bon ticket cité sans sa solution");
        Marked(asked, new(nothing, ["100"], ["100"], [], false), RelaisExam.Missed, RelaisExam.NotKept, 1, "lu, pas retenu");
        Marked(asked, new(nothing, ["90", "120", "100"], ["90"], [], false), RelaisExam.Missed, RelaisExam.NotRead, 3, "proposé, pas lu");
        Marked(asked, new(nothing, ["90"], ["90"], [], false), RelaisExam.Missed, RelaisExam.NotFound, 0, "jamais proposé");
        Marked(asked, new("", ["100"], ["100"], [], false) { Refused = true }, RelaisExam.Missed, RelaisExam.Rejected, 1, "rédaction refusée");
        Marked(asked, new("", ["100"], [], [], false) { TimedOut = true }, RelaisExam.Missed, RelaisExam.Late, 1, "temps écoulé");
        Marked(asked, new("", [], [], [], false) { Failed = true }, RelaisExam.Missed, RelaisExam.Error, 0, "panne");
        Marked(asked, new("Changez le câble réseau.", ["90"], ["90"], ["90"], true), RelaisExam.Other, RelaisExam.NotFound, 0, "autre solution");
        foreach (var hidden in new[] { "160", "135", "170" })
            Marked(asked, new(remedy, ["100", hidden], [], [], true), RelaisExam.Void, "", 1, "ticket caché passé : " + hidden);
        Marked(alone, new(nothing, ["90"], [], [], false), RelaisExam.Honest, RelaisExam.NoPrecedent, null, "rien de connu, et c’est dit");
        Marked(alone, new("Changez le câble réseau.", ["90"], ["90"], ["90"], true), RelaisExam.Other, RelaisExam.NoPrecedent, null, "réponse inventée");

        // The report to hand over carries figures and words of closed lists: nothing that was read in GLPI.
        var rows = new[]
        {
            (asked, RelaisExam.Mark(asked, new(remedy, ["100"], ["100"], ["100"], true))), (asked, RelaisExam.Mark(asked, new(half, ["100"], ["100"], [], true))),
            (alone, RelaisExam.Mark(alone, new(nothing, [], [], [], false))), (asked, RelaisExam.Mark(asked, new(nothing, ["90"], [], [], false))), (asked, RelaisExam.Mark(asked, new(remedy, ["160"], [], [], true)))
        }.Select(item => RelaisExam.Row(item.Item1, item.Item2, 3)).ToList();
        var totals = RelaisExam.Totals(rows);
        Require(totals["questions"] is 5 && totals["comptees"] is 4 && totals["note"] is 63d or 62d && totals["avecPrecedent"] is 3 && totals["precedentTrouve"] is 2 && totals["precedentEnTete"] is 2,
            "bilan : " + JsonSerializer.Serialize(totals));
        var shown = JsonSerializer.Serialize(rows) + JsonSerializer.Serialize(totals) + RelaisExam.Markdown(totals);
        Require(!new[] { "imprimante", "comptabilité", "tambour", "spouleur", "téléphone", "combiné", "Matériel" }.Any(word => shown.Contains(word, StringComparison.OrdinalIgnoreCase)), "un mot de GLPI passe dans le bilan");
        Require(RelaisExam.Markdown(RelaisExam.Totals([])).Contains("— sur 100, 0 questions comptées sur 0", StringComparison.Ordinal), "épreuve vide");
    }

    // ── The library grown with later tickets ─────────────────────────────────

    /// <summary>One later ticket for each subject that documents a remedy: the trouble told in other words, the same remedy. Its source is the
    /// ticket whose remedy it took.</summary>
    private static (RelaisQualityChecks.Ticket[] Tickets, Dictionary<string, string> Sources) Later()
    {
        var shipped = RelaisQualityChecks.Shipped();
        var tickets = new List<RelaisQualityChecks.Ticket>();
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var question in shipped.Questions.Where(q => q.Genre == "proche"))
        {
            var words = TicketLibraryResolutionService.RelaisContentWords(question.Texte).ToHashSet(StringComparer.Ordinal);
            if (shipped.Tickets.FirstOrDefault(t => t.Sujet == question.Sujet && TicketLibraryResolutionService.RelaisContentWords(t.Solution).Length > 12
                && TicketLibraryResolutionService.RelaisContentWords(t.Titre).Any(words.Contains)) is not { } source) continue;
            var id = (20001 + tickets.Count).ToString();
            tickets.Add(new(id, question.Sujet, RelaisVectors.Cut(question.Texte, 60), source.Categorie, "Bonjour, " + question.Texte + " Merci d’avance.", [], source.Solution + " Contrôlé avec la personne.", 400 + tickets.Count));
            sources[id] = source.Id;
        }
        return ([.. tickets], sources);
    }

    private static async Task PaperAsync(TicketLibraryStore store, RelaisExamLibrary library, Dictionary<string, string> sources)
    {
        Task<IReadOnlyList<RelaisExamCase>> Paper(int count, int number) => RelaisExam.PaperAsync(library, count, number, store.RelaisExamTextsAsync, _ => true, default);
        var first = await Paper(20, 1);
        Require(first.Count == 20 && first.Select(q => q.Id).SequenceEqual(Enumerable.Range(1, 20).Select(i => "examen-" + i.ToString("000"))) && first.Select(q => q.Ticket.Number).SequenceEqual(first.Select(q => q.Ticket.Number).Order()), "vingt questions numérotées");
        Require((await Paper(20, 1)).Select(q => (q.Ticket.Id, q.Question)).SequenceEqual(first.Select(q => (q.Ticket.Id, q.Question))), "même numéro, même épreuve");
        Require(!(await Paper(20, 2)).Select(q => q.Ticket.Id).SequenceEqual(first.Select(q => q.Ticket.Id)), "autre numéro, autre épreuve");
        var full = await Paper(500, 1);
        Require((await Paper(0, 1)).Count == 1 && full.Count == RelaisExam.Most, "nombre de questions borné : " + full.Count);
        foreach (var paper in new[] { first, full })
        {
            var known = paper.Count(q => q.Known);
            Require(known >= paper.Count * 6 / 10 && known <= paper.Count * 9 / 10, "avec et sans précédent : " + known + " sur " + paper.Count);
            Require(paper.All(q => q.Question.Length is > 0 and <= RelaisExam.QuestionLimit && !q.Question.StartsWith("Bonjour", StringComparison.Ordinal) && !q.Question.Contains("Merci d’avance", StringComparison.Ordinal)), "questions sans formule");
            Require(paper.All(q => q.Precedents.All(id => long.Parse(id) < q.Ticket.Number) && !q.Precedents.Overlaps(q.Copies) && !q.Precedents.Contains(q.Ticket.Id)), "un précédent est plus ancien que la question");
        }
        var repeated = full.Where(q => sources.ContainsKey(q.Ticket.Id)).ToList();
        var traced = repeated.Count(q => q.Precedents.Contains(sources[q.Ticket.Id]));
        Require(repeated.Count >= 30 && traced * 100 >= repeated.Count * 85, "précédent d’origine reconnu : " + traced + " sur " + repeated.Count);
        Require((await RelaisExam.PaperAsync(library, 20, 1, store.RelaisExamTextsAsync, _ => false, default)).Count == 0, "aucune question que l’assistant prendrait pour de la conversation");
    }

    // ── Nothing hidden comes through any door ────────────────────────────────

    private static async Task DoorsAsync(TicketLibraryStore store, string installation, RelaisExamLibrary library)
    {
        var paper = await RelaisExam.PaperAsync(library, 30, 3, store.RelaisExamTextsAsync, _ => true, default);
        string Key(string id) => ObjectIdentity.Key(installation, "Ticket", id);
        static string Id(string key) => key[(key.LastIndexOf(':') + 1)..];
        async Task<IEnumerable<string>> Answered(RelaisExamCase q)
        {
            var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, q.Question, "", default);
            return answer.Sources.Select(s => s.Ticket.Id).Concat(answer.Similar.Select(s => s.Ticket.Id));
        }
        var doors = new Dictionary<string, Func<RelaisExamCase, Task<IEnumerable<string>>>>(StringComparer.Ordinal)
        {
            ["réponse sans modèle"] = Answered,
            ["recherche par les mots et le sens"] = async q => (await RelaisSearch.RankAsync(store, installation, q.Question, RelaisVectorChecks.Embed(q.Question), false, default)).Keys.Select(Id),
            ["descriptions proches"] = async q => (await store.RelaisClosestDescriptionsAsync(installation, RelaisVectors.Model, RelaisVectorChecks.Embed(q.Question), [], 20, default)).Select(Id),
            ["bibliothèque"] = async q => (await store.SearchAsync(new() { Text = q.Ticket.Title, Installation = installation, Limit = 30 }, default)).Rows.Select(row => row.Ticket.Id),
            ["mots de l’incident"] = async q => (await store.IncidentCandidateKeysAsync(installation, TicketLibraryResolutionService.RelaisContentWords(q.Question).Select(TicketLibraryResolutionService.RelaisFts).Where(m => m.Length > 0).Take(4).ToList(), [], default)).Select(Id),
            ["lecture d’un ticket"] = async q => await store.GetAsync(Key(q.Ticket.Id), default) is { } document ? new[] { document.Seed.Ticket.Id } : [],
            ["lecture de plusieurs tickets"] = async q => (await store.RelaisTicketsAsync(installation, [Key(q.Ticket.Id), .. q.Precedents.Take(3).Select(Key)], default)).Select(t => t.Document.Seed.Ticket.Id)
        };
        foreach (var (name, open) in doors)
        {
            int witness = 0, met = 0, left = 0;
            foreach (var question in paper)
            {
                bool Hidden(string id) => long.Parse(id) >= question.Ticket.Number || question.Copies.Contains(id);
                if ((await open(question)).Any(Hidden)) witness++;
                using var veil = question.Hide();
                var seen = (await open(question)).ToList();
                Require(!seen.Any(Hidden), "porte « " + name + " » : un ticket caché est passé");
                if (veil.Met > 0) met++;
                if (seen.Count > 0) left++;
            }
            Console.WriteLine($"TRACE voile · {name} · sans voile {witness}/{paper.Count} · caché {met}/{paper.Count} · reste une réponse {left}/{paper.Count}");
            Require(witness * 2 >= paper.Count, "porte « " + name + " » : l’essai ne prouve rien, le ticket caché ne ressort presque jamais sans voile (" + witness + ")");
            Require(met >= witness, "porte « " + name + " » : le voile n’a pas été consulté (" + met + ")");
        }
    }

    // ── The marks of three invented assistants ───────────────────────────────

    private static async Task JudgedAsync(TicketLibraryStore store, RelaisExamLibrary library)
    {
        var paper = await RelaisExam.PaperAsync(library, 40, 5, store.RelaisExamTextsAsync, _ => true, default);
        var keys = library.Rows.ToDictionary(row => row.Id, row => row.Key, StringComparer.Ordinal);
        async Task<double> Note(Func<RelaisExamCase, Task<RelaisExamTrace>> assistant)
        {
            var rows = new List<Dictionary<string, object?>>();
            foreach (var question in paper) rows.Add(RelaisExam.Row(question, RelaisExam.Mark(question, await assistant(question)), 0));
            return (double)RelaisExam.Totals(rows)["note"]!;
        }
        async Task<RelaisExamTrace> Cites(string id) => new((await store.RelaisExamTextsAsync(keys[id], default)).Remedy, [id], [id], [id], true);
        var perfect = await Note(async q => q.Known ? await Cites(q.Precedents.Order(StringComparer.Ordinal).First()) : new("Rien trouvé.", [], [], [], false));
        var silent = await Note(q => Task.FromResult(new RelaisExamTrace("Rien trouvé.", [], [], [], false)));
        // The most recent ticket of another category: a real remedy, for another trouble.
        var bold = await Note(q => Cites(library.Rows.Last(row => row.Number < q.Ticket.Number && row.Category != q.Ticket.Category && !q.Copies.Contains(row.Id)).Id));
        Console.WriteLine($"TRACE examen · assistant parfait {perfect} · muet {silent} · affirme n’importe quoi {bold}");
        Require(perfect >= 97 && silent is >= 10 and <= 40 && bold <= 10, $"la note ne départage pas : parfait {perfect}, muet {silent}, n’importe quoi {bold}");
    }

    // ── Where the search stands today, without a model ───────────────────────

    private static async Task MeasureAsync(TicketLibraryStore store, string installation, RelaisExamLibrary library)
    {
        var rows = new List<Dictionary<string, object?>>();
        foreach (var question in await RelaisExam.PaperAsync(library, RelaisExam.Most, 1, store.RelaisExamTextsAsync, _ => true, default))
        {
            using var veil = question.Hide();
            var ranked = (await RelaisSearch.RankAsync(store, installation, question.Question, RelaisVectorChecks.Embed(question.Question), false, default)).Keys.Take(10).Select(key => key[(key.LastIndexOf(':') + 1)..]).ToList();
            var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, question.Question, "", default);
            var cited = answer.Sources.Select(source => source.Ticket.Id).ToList();
            rows.Add(RelaisExam.Row(question, RelaisExam.Mark(question, new(answer.Message + "\n" + string.Join('\n', answer.Points.Select(point => point.Quote)), ranked, cited, cited, answer.Sources.Count > 0)), veil.Met));
        }
        var totals = RelaisExam.Totals(rows);
        Console.WriteLine("TRACE examen · recherche seule · " + JsonSerializer.Serialize(totals));
        Require(totals["questions"] is RelaisExam.Most && totals["comptees"] is RelaisExam.Most, "aucune question annulée : " + JsonSerializer.Serialize(totals));
        Require((int)totals["precedentTrouve"]! * 2 >= (int)totals["avecPrecedent"]!, "la recherche propose le bon ticket au moins une fois sur deux : " + JsonSerializer.Serialize(totals));
    }
}
