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

    /// <summary>Full text alone, as on a computer without the search by meaning.</summary>
    internal static async Task WordsAsync(string root)
    {
        var library = Shipped();
        var (store, installation) = await OpenAsync(root, library);
        var recall = await RecallAsync(library, q => RelaisSearch.RankAsync(store, installation, q.Texte, null, false, default));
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
            Print("mots : message", await RecallAsync(library, q => RelaisSearch.RankAsync(store, installation, q.Texte, null, false, default)));
            if (lines is not null) Print("mots : message + phrase", await RecallAsync(library, q => RelaisSearch.RankAsync(store, installation, q.Texte + " " + Phrase(q), null, false, default)));
            Print("sens : message", await RecallAsync(library, async q => await store.RelaisClosestKeysAsync(installation, RelaisVectors.Model, await Vector(q.Texte), default)));
            Print("fusion : message", await RecallAsync(library, async q => await RelaisSearch.RankAsync(store, installation, q.Texte, await Vector(q.Texte), false, default)));
            if (lines is not null) Print("fusion : message + phrase", await RecallAsync(library, async q => await RelaisSearch.RankAsync(store, installation, q.Texte + " " + Phrase(q), await Vector(q.Texte), false, default)));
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
        var answered = new Dictionary<string, (string Question, RelaisLocalAnswer Answer)>(StringComparer.Ordinal);
        var tickets = library.Tickets.ToDictionary(t => TicketLibraryRules.Key(new(t.Id, Site + "/front/ticket.form.php?id=" + t.Id)), t => t.Id, StringComparer.Ordinal);
        var read = "";
        var shown = 0L;
        var clock = new Stopwatch();
        Task<RelaisLocalAnswer> Ask(string text, string thread, IReadOnlyList<string> cited)
        {
            clock.Restart(); shown = 0; read = "";
            return TicketLibraryRelaisAssistant.AskAsync(store, installation, text, "", null, default, talk: new RelaisTalk(thread)
            {
                Cited = cited, Sheets = RelaisSheets.All, Written = _ => { if (shown == 0) shown = clock.ElapsedMilliseconds; },
                Vector = async (meaning, ct) => (await vectors.OfAsync([meaning], ct))?[0],
                Write = async (writing, asked, ct, written) =>
                {
                    var result = await model.WriteAsync(writing, asked, ct, written);
                    if (writing == RelaisPrompts.Understand) read = result;
                    return result;
                }
            });
        }
        RelaisLocalModel.UseResident((folder, ct) => RelaisWritingChecks.ResidentAsync(folder, Console.OpenStandardError(), ct));
        try
        {
            await vectors.IndexAsync(store);
            foreach (var head in RelaisPrompts.Heads) await model.WarmAsync(head, default);
            await using var lines = output is null ? null : new StreamWriter(output, append: false);
            var wanted = only?.Split(',') ?? (output is null ? Dozen : null);
            foreach (var question in library.Questions)
            {
                if (wanted is not null && !wanted.Contains(question.Genre, StringComparer.Ordinal) && !wanted.Contains(question.Id, StringComparer.Ordinal)) continue;
                // A follow-up comes after its first question, with what the conversation page remembers of it.
                var thread = "";
                IReadOnlyList<string> cited = [];
                if (question.Apres.Length > 0)
                {
                    if (!answered.TryGetValue(question.Apres, out var before))
                    {
                        var first = library.Questions.Single(q => q.Id == question.Apres);
                        answered[first.Id] = before = (first.Texte, await Ask(first.Texte, "", []));
                    }
                    (thread, cited) = ("Question : " + before.Question + "\nRéponse : " + before.Answer.Message, before.Answer.Continue);
                }
                int from = measures.Count;
                var answer = await Ask(question.Texte, thread, cited);
                var ms = clock.ElapsedMilliseconds;
                answered[question.Id] = (question.Texte, answer);
                var sources = answer.Points.Select(p => tickets.GetValueOrDefault(p.SourceKey, p.Sheet?.Title ?? p.SourceKey)).ToArray();
                var taken = measures.Skip(from).ToArray();
                if (lines is null)
                    Console.WriteLine(FormattableString.Invariant($"TRACE réponse · {question.Id} · {question.Texte}\n    {answer.Mode} · premier texte {shown / 1000.0:F1} s · en tout {ms / 1000.0:F1} s · sources {string.Join(", ", sources)}{(answer.Mark.Length > 0 ? " · " + answer.Mark : "")}\n    {answer.Message.ReplaceLineEndings("\n    ")}"));
                else
                {
                    await lines.WriteLineAsync(JsonSerializer.Serialize(new
                    {
                        id = question.Id, sujet = question.Sujet, genre = question.Genre, question = question.Texte, attendus = question.Attendus, attendu = question.Attendu, fil = thread,
                        comprendre = read, mode = answer.Mode, reponse = answer.Message, cite = sources, aussi = answer.Sources.Select(s => s.Ticket.Id).ToArray(),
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
