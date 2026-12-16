using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GlpiPilot.Core;

// The invented library of the checks: 288 tickets, 294 messages, nothing of any company. Every way to look for tickets and to answer
// is measured on it, the same one wherever it runs.
internal static class RelaisQualityChecks
{
    private const string Site = "https://assistance.example/glpi";
    internal sealed record Ticket(string Id, string Sujet, string Titre, string Categorie, string Description, string[] Suivis, string Solution, int Jour);
    internal sealed record Question(string Id, string Sujet, string Genre, string Texte, string[] Attendus, string Apres = "", string Attendu = "");
    internal sealed record Library(Ticket[] Tickets, Question[] Questions);
    private static readonly JsonSerializerOptions Loose = new() { PropertyNameCaseInsensitive = true };
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    internal static Library Shipped()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("bibliotheque.json")!;
        return JsonSerializer.Deserialize<Library>(stream, Loose)!;
    }

    internal static async Task<(TicketLibraryStore Store, string Installation)> OpenAsync(string root, Library library)
    {
        Directory.CreateDirectory(root);
        var store = new TicketLibraryStore(Path.Combine(root, "relais-quality.db"));
        var start = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);
        foreach (var ticket in library.Tickets)
        {
            var date = start.AddDays(ticket.Jour);
            var seed = new TicketLibrarySeed
            {
                Ticket = new(ticket.Id, Site + "/front/ticket.form.php?id=" + ticket.Id), Title = ticket.Titre, StatusCode = 6, Status = "Clos",
                Category = ticket.Categorie, LastModifiedRaw = date.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
                LastModifiedAt = date, LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = date.AddDays(1)
            };
            var rows = new List<string[]> { new[] { "Description initiale", "", "Demandeur synthétique", ticket.Description, "", "" } };
            foreach (var follow in ticket.Suivis) rows.Add(["Suivi", "", "Technicien synthétique", follow, "", ""]);
            rows.Add(["Solution", "", "Technicien synthétique", ticket.Solution, "", ""]);
            await store.SaveDetailAsync(seed, new TicketDetailResult
            {
                Ticket = seed.Ticket, Title = seed.Title, ReadAt = date.AddDays(1), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
                Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
                { Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Rows = rows, Complete = true } }]
            }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");
        }
        return (store, ObjectIdentity.Installation(Site + "/front/ticket.form.php?id=1"));
    }

    private static readonly string[] Kinds = ["proche", "paraphrase", "parle", "precise"];

    // How often a ranking gives a right ticket among its first ones: the very ticket for a precise detail, one of its subject otherwise.
    private static async Task<Dictionary<string, (int First, int Three, int Five, int Count)>> RecallAsync(Library library, Func<Question, Task<List<string>>> rank)
    {
        var tickets = library.Tickets.ToDictionary(t => TicketLibraryRules.Key(new(t.Id, Site + "/front/ticket.form.php?id=" + t.Id)), StringComparer.Ordinal);
        var recall = new Dictionary<string, (int, int, int, int)>(StringComparer.Ordinal);
        foreach (var kind in Kinds)
        {
            int first = 0, three = 0, five = 0, count = 0;
            foreach (var question in library.Questions.Where(q => q.Genre == kind))
            {
                var found = (await rank(question)).Take(5).Select(key => tickets[key]).ToList();
                bool Right(int among) => found.Take(among).Any(t => kind == "precise" ? question.Attendus.Contains(t.Id, StringComparer.Ordinal) : t.Sujet == question.Sujet);
                count++;
                if (Right(1)) first++;
                if (Right(3)) three++;
                if (Right(5)) five++;
            }
            recall[kind] = (first, three, five, count);
        }
        return recall;
    }

    private static void Print(string name, Dictionary<string, (int First, int Three, int Five, int Count)> recall) =>
        Console.WriteLine("TRACE recherche · " + name + " · " + string.Join(" · ", Kinds.Select(k => $"{k} {Percent(recall[k].First)}/{Percent(recall[k].Three)}/{Percent(recall[k].Five)} %")));
    private static string Percent(int right) => (right * 100 / 48).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static void MessageAccents()
    {
        var decomposed = RelaisMessage.Read("ge\u0301nial");
        Require(decomposed.Kind == RelaisMessage.Social && decomposed.Courtesy == "thanks" && decomposed.Query.Length == 0,
            "Un accent décomposé coupe la formule de remerciement.");
        Require(RelaisMessage.Read("génial") == decomposed, "La forme précomposée doit conserver le même classement.");
        const string query = "L’e\u0301cran reste noir ?";
        var mixed = RelaisMessage.Read("Ge\u0301nial ! " + query + ", merci.");
        Require(mixed.Kind == RelaisMessage.Search && mixed.Query == query,
            "La suppression de la politesse doit conserver les positions et les caractères de la demande d’origine.");
    }

    private static void ErrorNumbers()
    {
        foreach (var question in new[]
        {
            "Y a-t-il un ticket sur l’erreur #404 ?", "Y a-t-il un ticket sur le code #503 ?",
            "Y a-t-il un ticket sur le code d’erreur : #502 ?"
        })
            Require(!RelaisMessage.NamesTicket(question), "Un code d’erreur est pris pour un numéro de ticket : " + question);
        foreach (var question in new[] { "Ouvre le ticket #404.", "Ouvre le ticket 404.", "Pour l’erreur #404, lis la fiche #8501." })
            Require(RelaisMessage.NamesTicket(question), "Une référence explicite au ticket a été perdue : " + question);
        Require(RelaisMessage.Read("Pourquoi l’erreur #404 ?", "L’erreur #404 indique une page absente.").Kind == RelaisMessage.FollowUp,
            "Un code d’erreur force la lecture d’un ticket au lieu de poursuivre l’explication.");
        Require(RelaisMessage.Read("Pourquoi le ticket #404 ?", "Le ticket #404 indique une page absente.").Kind == RelaisMessage.Search,
            "Un vrai numéro de ticket doit toujours déclencher sa lecture.");
    }

    private static Task<(TicketLibraryStore Store, string Installation)> WordFixtureAsync(string root, string description) =>
        OpenAsync(root, new([new("9751", "matériel", "Périphérique indisponible", "Matériel", description, [], "Le câble a été remplacé.", 0)], []));

    private static void RequireIncident(RelaisLocalAnswer answer, string description, string context) =>
        Require(answer.Mode == "incidents" && answer.Similar.Count == 1 && answer.Similar[0].Ticket.Id == "9751"
            && answer.Similar[0].Passages.Any(p => p.Section == "Description du ticket" && p.Texte.Length > 0
                && description.Contains(p.Texte, StringComparison.Ordinal)),
            context + " : " + answer.Mode + " · " + answer.Message);

    private static async Task FamilyPluralsAsync(string root)
    {
        foreach (var (singular, plural) in new[] { ("scanner", "scanners"), ("moniteur", "moniteurs") })
        {
            Require(TicketLibraryResolutionService.RelaisQueryTerms(singular).Single().Key
                == TicketLibraryResolutionService.RelaisQueryTerms(plural).Single().Key,
                "Le singulier et le pluriel doivent appartenir à la même famille.");
            foreach (var word in new[] { singular, plural })
            {
                var description = word == singular ? $"Le {word} est bloqué." : $"Les {word} sont bloqués.";
                var (store, installation) = await WordFixtureAsync(Path.Combine(root, "c3-famille-" + word), description);
                var counts = await store.IncidentTermCountsAsync(installation, [TicketLibraryResolutionService.RelaisFts(singular)], default);
                Require(counts.Counts.SequenceEqual([1]), "Le plein texte doit retrouver la famille dans « " + description + " ».");
                var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, $"Y a-t-il un ticket sur le {singular} ?", "", default);
                RequireIncident(answer, description, "Le nom de l’appareil doit retrouver sa description au singulier comme au pluriel");
            }
        }
    }

    private static async Task ShortKeysAsync(string root)
    {
        const string description = "La clé USB est illisible.";
        var (store, installation) = await WordFixtureAsync(Path.Combine(root, "c3-cles"), description);
        var singular = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Y a-t-il un ticket sur la clé USB ?", "", default);
        RequireIncident(singular, description, "Le singulier clé USB doit conserver son résultat");
        Require(TicketLibraryResolutionService.RelaisQueryTerms("clés USB").Select(t => t.Key)
            .SequenceEqual(TicketLibraryResolutionService.RelaisQueryTerms("clé USB").Select(t => t.Key)),
            "Le pluriel court clés ne doit pas introduire un sujet absent.");
        var plural = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Y a-t-il un ticket sur les clés USB ?", "", default);
        RequireIncident(plural, description, "Le pluriel clés USB doit retrouver la même description");
    }

    private static async Task WordAccentsAsync(string root)
    {
        foreach (var single in new[] { "é", "e\u0301" })
            Require(TicketLibraryResolutionService.RelaisContentWords(single).Length == 0
                && !TicketLibraryResolutionService.RelaisPositions(single).Any(),
                "Une seule lettre accentuée reste trop courte, quelle que soit sa décomposition Unicode.");
        foreach (var (form, description, screen) in new[]
        {
            ("compose", "L’écran est noir.", "écran"),
            ("decompose", "L’e\u0301cran est noir.", "e\u0301cran")
        })
        {
            Require(TicketLibraryResolutionService.RelaisQueryTerms(description).Select(t => t.Key).SequenceEqual(["écran", "noir"])
                && TicketLibraryResolutionService.RelaisContentWords(description).SequenceEqual(["écran", "noir"]),
                "Une marque combinante ne doit pas couper le mot écran dans la question ou la description.");
            var positions = TicketLibraryResolutionService.RelaisPositions(description).Where(p => p.Key is "écran" or "noir").ToArray();
            Require(positions.SequenceEqual(new[] { (description.IndexOf(screen, StringComparison.Ordinal), "écran"), (description.IndexOf("noir", StringComparison.Ordinal), "noir") })
                && TicketLibraryResolutionService.RelaisForms(description)["écran"] == screen,
                "Les positions et la forme affichée doivent rester celles du texte original, y compris après un accent décomposé.");
            var (store, installation) = await WordFixtureAsync(Path.Combine(root, "c3-accent-" + form), description);
            var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Y a-t-il un ticket sur l’écran noir ?", "", default);
            RequireIncident(answer, description, "La recherche doit lire écran noir sans réécrire sa description");
        }
    }

    private static async Task DottedAcronymsAsync(string root)
    {
        const string description = "Le VPN ne répond plus.";
        var (store, installation) = await WordFixtureAsync(Path.Combine(root, "c3-sigle"), description);
        var plain = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Y a-t-il un ticket sur le VPN ?", "", default);
        RequireIncident(plain, description, "Le sigle VPN sans points doit conserver son résultat");
        Require(TicketLibraryResolutionService.RelaisQueryTerms("V.P.N.").Select(t => t.Key).SequenceEqual(["vpn"])
            && TicketLibraryResolutionService.RelaisContentWords("Le V.P.N. ne répond plus.")
                .SequenceEqual(TicketLibraryResolutionService.RelaisContentWords(description)),
            "Un sigle pointé doit rester un seul mot dans la question comme dans le passage.");
        const string text = "État : V.P.N. indisponible.";
        var positions = TicketLibraryResolutionService.RelaisPositions(text).ToArray();
        Require(positions.Any(p => p.Key == "vpn" && p.Start == text.IndexOf("V.P.N.", StringComparison.Ordinal))
            && positions.Any(p => p.Start == text.IndexOf("indisponible", StringComparison.Ordinal)
                && p.Key == TicketLibraryResolutionService.RelaisQueryTerms("indisponible").Single().Key),
            "Compacter le sigle pour le comparer ne doit pas déplacer les mots dans le texte original.");
        var dotted = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "Y a-t-il un ticket sur le V.P.N. ?", "", default);
        RequireIncident(dotted, description, "La question avec V.P.N. doit retrouver la fiche VPN");
    }

    private static async Task IpAddressesAsync(string root)
    {
        const string question = "Y a-t-il un ticket sur l’adresse IP 10.1.2.3 ?";
        foreach (var address in new[] { "10.1.2.3", "10.9.8.7", "10.1.2.30" })
        {
            var description = "L’adresse IP " + address + " ne répond plus.";
            var (store, installation) = await WordFixtureAsync(Path.Combine(root, "c3-ip-" + address), description);
            var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, question, "", default);
            if (address == "10.1.2.3") RequireIncident(answer, description, "L’adresse IP exacte doit conserver son résultat");
            else Require(answer.Mode == "incidents" && answer.Similar.Count == 0 && answer.Sources.Count == 0,
                "Une adresse différente ne doit pas correspondre par ses premiers octets : " + address + " · " + answer.Message);
            var terms = TicketLibraryResolutionService.RelaisQueryTerms(address);
            Require(terms.Length == 1 && terms[0].Key == address && terms[0].Text == address && terms[0].Code
                && TicketLibraryResolutionService.RelaisContentWords(address).SequenceEqual([address]),
                "Une adresse IPv4 doit rester un seul mot comparé en entier.");
        }
        const string text = "Préfixe e\u0301 : 10.1.2.3, puis 10.9.8.7 et 10.1.2.30.";
        var positions = TicketLibraryResolutionService.RelaisPositions(text).Where(p => p.Key.Contains('.')).ToArray();
        Require(positions.SequenceEqual(new[] { "10.1.2.3", "10.9.8.7", "10.1.2.30" }
            .Select(address => (text.IndexOf(address, StringComparison.Ordinal), address))),
            "Les positions des adresses doivent désigner leur début exact dans le texte original.");
    }

    /// <summary>Full text alone, as on a computer without the search by meaning.</summary>
    internal static async Task WordsAsync(string root)
    {
        MessageAccents();
        ErrorNumbers();
        await FamilyPluralsAsync(root);
        await ShortKeysAsync(root);
        await WordAccentsAsync(root);
        await DottedAcronymsAsync(root);
        await IpAddressesAsync(root);
        var library = Shipped();
        var (store, installation) = await OpenAsync(root, library);
        var recall = await RecallAsync(library, async q => (await RelaisSearch.RankAsync(store, installation, q.Texte, null, false, default)).Keys.ToList());
        Print("mots seuls (1er/3/5)", recall);
        Require(recall["proche"].Three >= 45 && recall["paraphrase"].Three >= 17 && recall["parle"].Three >= 43 && recall["precise"].Three >= 45,
            "Le plein texte seul trouve moins de bons tickets qu’avant.");
    }

    /// <summary>Every way to look for tickets, with real vectors: those of a pack, or those kept by the prototype in a file.</summary>
    internal static async Task MeaningAsync(string root, string pack, string? kept, string? readings)
    {
        var library = Shipped();
        var (store, installation) = await OpenAsync(root, library);
        var vectors = await KeptVectors.OpenAsync(pack, kept);
        RelaisLocalModel.UseResident((folder, ct) => RelaisWritingChecks.ResidentAsync(folder, Console.OpenStandardError(), ct));
        try
        {
            await vectors.IndexAsync(store);
            JsonElement? lines = readings is null ? null : JsonDocument.Parse(await File.ReadAllTextAsync(readings)).RootElement;
            string Phrase(Question q) => lines is { } read && read.TryGetProperty(q.Texte, out var line) && line.TryGetProperty("recherche", out var phrase) ? phrase.GetString() ?? "" : "";
            async Task<byte[]> Vector(string text) => (await vectors.OfAsync([text], default))![0];
            async Task<List<string>> Ranked(string words, byte[]? vector) => (await RelaisSearch.RankAsync(store, installation, words, vector, false, default)).Keys.ToList();
            Print("mots : message", await RecallAsync(library, q => Ranked(q.Texte, null)));
            if (lines is not null) Print("mots : message + phrase", await RecallAsync(library, q => Ranked(q.Texte + " " + Phrase(q), null)));
            Print("sens : message", await RecallAsync(library, async q => (await store.RelaisClosestAsync(installation, RelaisVectors.Model, await Vector(q.Texte), default)).Select(c => c.Key).ToList()));
            Print("fusion : message", await RecallAsync(library, async q => await Ranked(q.Texte, await Vector(q.Texte))));
            if (lines is not null) Print("fusion : message + phrase", await RecallAsync(library, async q => await Ranked(q.Texte + " " + Phrase(q), await Vector(q.Texte))));
        }
        finally { RelaisLocalModel.UseResident(RelaisLlamaWorker.ForPackAsync); }
    }

    // The vectors of a pack, and those another trial kept in a file.
    private sealed class KeptVectors(string pack)
    {
        private readonly Dictionary<string, byte[]> _kept = new(StringComparer.Ordinal);
        private int _made;
        private static string Name(string text) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes("bge-m3\n" + text))).ToLowerInvariant();

        internal static async Task<KeptVectors> OpenAsync(string pack, string? file)
        {
            var vectors = new KeptVectors(pack);
            if (file is null) return vectors;
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(file));
            foreach (var entry in json.RootElement.EnumerateObject()) vectors._kept[entry.Name] = RelaisVectors.Pack(entry.Value.EnumerateArray().Select(v => v.GetSingle()).ToArray());
            return vectors;
        }

        internal async Task<byte[][]?> OfAsync(IReadOnlyList<string> texts, CancellationToken ct)
        {
            var missing = texts.Where(t => !_kept.ContainsKey(Name(t))).Distinct().ToArray();
            if (missing.Length > 0)
            {
                _made += missing.Length;
                if (await RelaisLocalModel.VectorsAsync(pack, missing, ct) is not { } made) return null;
                for (int i = 0; i < missing.Length; i++) _kept[Name(missing[i])] = made[i];
            }
            return texts.Select(t => _kept[Name(t)]).ToArray();
        }

        internal async Task IndexAsync(TicketLibraryStore store)
        {
            var clock = Stopwatch.StartNew();
            var index = new RelaisVectorIndex(() => store, OfAsync);
            index.Wake();
            while (index.Working) await Task.Delay(100);
            Console.WriteLine(FormattableString.Invariant($"Vecteurs : {index.Ready} / {index.Total} tickets, {_made} textes calculés ici en {clock.Elapsed.TotalSeconds:F0} s"));
        }
    }

    // One message of each sort, and the ones an assistant gets wrong first.
    private static readonly string[] Dozen = ["chat-1", "chat-20", "imprimante-bourrage-1", "imprimante-bourrage-2", "imprimante-bourrage-3", "imprimante-bourrage-5",
        "wifi-lent-2", "partage-acces-3", "profil-temporaire-4", "hors-3", "hors-9", "general-3"];

    /// <summary>Passes messages of a library through the assistant, as the conversation page does, with the weights of a pack. Each gives
    /// what was understood, answered and cited, and how long it took: one line of a file when there is one, judged outside, or a few
    /// readable lines. <paramref name="only"/> keeps the kinds or the messages it names.</summary>
    internal static async Task AnswersAsync(string root, string? file, string? output, string pack, string modelId, string? kept, string? only)
    {
        var library = file is null ? Shipped() : JsonSerializer.Deserialize<Library>(await File.ReadAllTextAsync(file), Loose)!;
        var (store, installation) = await OpenAsync(root, library);
        var vectors = await KeptVectors.OpenAsync(pack, kept);
        var model = new RelaisLocalModel(pack, modelId);
        Require(model.Installed, "Modèle absent du pack : " + modelId);
        var measures = new List<RelaisGenerationMeasure>();
        using var measuring = RelaisLocalModel.Observe(measures.Add);
        var answered = new Dictionary<string, RelaisThread?>(StringComparer.Ordinal);
        var tickets = library.Tickets.ToDictionary(t => TicketLibraryRules.Key(new(t.Id, Site + "/front/ticket.form.php?id=" + t.Id)), t => t.Id, StringComparer.Ordinal);
        string read = "", pieces = "";
        var talk = new RelaisTalk(null);
        var shown = 0L;
        var clock = new Stopwatch();
        Task<RelaisLocalAnswer> Ask(string text, RelaisThread? thread)
        {
            clock.Restart(); shown = 0; read = pieces = "";
            talk = new RelaisTalk(thread)
            {
                Sheets = RelaisSheets.All, Quotes = model.Quotes, Reads = model.Reads, Written = _ => { if (shown == 0) shown = clock.ElapsedMilliseconds; },
                Vectors = vectors.OfAsync,
                Write = async (writing, asked, ct, written) =>
                {
                    if (writing.Instructions == RelaisPrompts.Answer(1, true).Instructions) pieces = asked;
                    var result = await model.WriteAsync(writing, asked, ct, written);
                    if (writing.Instructions == RelaisPrompts.Understand.Instructions) read = result;
                    return result;
                }
            };
            return TicketLibraryRelaisAssistant.AskAsync(store, installation, text, "", default, talk: talk);
        }
        RelaisLocalModel.UseResident((folder, ct) => RelaisWritingChecks.ResidentAsync(folder, Console.OpenStandardError(), ct));
        try
        {
            await vectors.IndexAsync(store);
            foreach (var head in RelaisPrompts.Heads(model.Reads, model.Quotes)) await model.WarmAsync(head, default);
            await using var lines = output is null ? null : new StreamWriter(output, append: false);
            var wanted = only?.Split(',') ?? (output is null ? Dozen : null);
            foreach (var question in library.Questions)
            {
                if (wanted is not null && !wanted.Contains(question.Genre, StringComparer.Ordinal) && !wanted.Contains(question.Id, StringComparer.Ordinal)) continue;
                // A follow-up comes after its first question, with what the conversation page remembers of it.
                RelaisThread? thread = null;
                if (question.Apres.Length > 0 && !answered.TryGetValue(question.Apres, out thread))
                {
                    var first = library.Questions.Single(q => q.Id == question.Apres);
                    answered[first.Id] = thread = (await Ask(first.Texte, null)).Thread;
                }
                int from = measures.Count;
                var answer = await Ask(question.Texte, thread);
                var ms = clock.ElapsedMilliseconds;
                answered[question.Id] = answer.Thread ?? thread;
                var sources = answer.Points.Select(p => tickets.GetValueOrDefault(p.SourceKey, p.Sheet?.Title ?? p.SourceKey)).ToArray();
                var taken = measures.Skip(from).ToArray();
                if (lines is null)
                    Console.WriteLine(FormattableString.Invariant($"TRACE réponse · {question.Id} · {question.Texte}\n    {answer.Mode} · premier texte {shown / 1000.0:F1} s · en tout {ms / 1000.0:F1} s · sources {string.Join(", ", sources)}{(answer.Mark.Length > 0 ? " · " + answer.Mark : "")}\n    {answer.Message.ReplaceLineEndings("\n    ")}"));
                else
                {
                    await lines.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        id = question.Id, sujet = question.Sujet, genre = question.Genre, question = question.Texte, attendus = question.Attendus, attendu = question.Attendu, fil = thread?.Text ?? "",
                        comprendre = read, dossier = pieces, parcours = talk.Figures, mode = answer.Mode, reponse = answer.Message, cite = sources, aussi = answer.Sources.Select(s => s.Ticket.Id).ToArray(),
                        marque = answer.Mark, verifier = answer.Unverified, etapes = answer.Steps.Select(s => s.Label).ToArray(), ms, premier = shown,
                        generations = taken.Select(m => new { m.PromptTokens, m.PromptMs, m.GeneratedTokens, m.ReusedTokens, m.TotalMs }).ToArray()
                    }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                    await lines.FlushAsync();
                }
            }
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{answered.Count} messages passés, {library.Tickets.Length} tickets, {model.Name}, moteur résident {RelaisLocalModel.ResidentAnswers} réponses"));
        }
        finally { RelaisLocalModel.UseResident(RelaisLlamaWorker.ForPackAsync); }
    }
}
