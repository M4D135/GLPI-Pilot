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
    internal sealed record Question(string Id, string Sujet, string Genre, string Texte, string[] Attendus, string Apres = "");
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
        var cache = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (kept is not null)
        {
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(kept));
            foreach (var entry in json.RootElement.EnumerateObject()) cache[entry.Name] = RelaisVectors.Pack(entry.Value.EnumerateArray().Select(v => v.GetSingle()).ToArray());
        }
        int computed = 0;
        async Task<byte[][]?> Vectors(IReadOnlyList<string> texts, CancellationToken ct)
        {
            static string Name(string text) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes("bge-m3\n" + text))).ToLowerInvariant();
            var missing = texts.Where(t => !cache.ContainsKey(Name(t))).Distinct().ToArray();
            if (missing.Length > 0)
            {
                computed += missing.Length;
                if (await RelaisLocalModel.VectorsAsync(pack, missing, ct) is not { } made) return null;
                for (int i = 0; i < missing.Length; i++) cache[Name(missing[i])] = made[i];
            }
            return texts.Select(t => cache[Name(t)]).ToArray();
        }
        RelaisLocalModel.UseResident((folder, ct) => RelaisWritingChecks.ResidentAsync(folder, Console.OpenStandardError(), ct));
        try
        {
            var index = new RelaisVectorIndex(() => store, Vectors);
            index.Wake();
            while (index.Working) await Task.Delay(100);
            Console.WriteLine($"Vecteurs : {index.Ready} / {index.Total} tickets, {computed} calculés ici");
            JsonElement? lines = readings is null ? null : JsonDocument.Parse(await File.ReadAllTextAsync(readings)).RootElement;
            string Phrase(Question q) => lines is { } read && read.TryGetProperty(q.Texte, out var line) && line.TryGetProperty("recherche", out var phrase) ? phrase.GetString() ?? "" : "";
            async Task<byte[]> Vector(string text) => (await Vectors([text], default))![0];
            Print("mots : message", await RecallAsync(library, q => RelaisSearch.RankAsync(store, installation, q.Texte, null, false, default)));
            if (lines is not null) Print("mots : message + phrase", await RecallAsync(library, q => RelaisSearch.RankAsync(store, installation, q.Texte + " " + Phrase(q), null, false, default)));
            Print("sens : message", await RecallAsync(library, async q => await store.RelaisClosestKeysAsync(installation, RelaisVectors.Model, await Vector(q.Texte), default)));
            Print("fusion : message", await RecallAsync(library, async q => await RelaisSearch.RankAsync(store, installation, q.Texte, await Vector(q.Texte), false, default)));
            if (lines is not null) Print("fusion : message + phrase", await RecallAsync(library, async q => await RelaisSearch.RankAsync(store, installation, q.Texte + " " + Phrase(q), await Vector(q.Texte), false, default)));
        }
        finally { RelaisLocalModel.UseResident(RelaisLlamaWorker.ForPackAsync); }
    }
}
