using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

// The memory engine of the pack by itself, without a model or a portal: the exchanges of one conversation follow each other and each is tied to
// messages before it. The engine goes back to all that a message rests on whenever it tells it. This reads what that costs as a conversation
// grows: tied to the whole window and to what was recalled, as version 5.9.20 did, then to the last answer, as the application does now. It also
// reads where the journal stops, which is the limit that the application announces.
internal static class Exchanges
{
    private const int Limit = RelaisMemoryThresholds.ConversationExchanges;
    // The application gives an operation of the journal up after this time. The bench lets it go on, to read what it really takes.
    private const double Product = 20;
    private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(100);
    private sealed record Step(int Number, int References, int Hidden, double Recall, double Window, double Keep, string Failure)
    {
        internal bool Told => Failure.Length == 0 && Hidden == 0 && Window < Product && Keep < Product;
    }

    internal static async Task RunAsync(Report report)
    {
        var component = Path.Combine(AppContext.BaseDirectory, "wad", "components", "kbza");
        var host = new RelaisKbza(component, Path.Combine(AppPaths.DataRoot, "kbza-echanges"));
        report.Check("Mémoire KBZA : composant complet du pack", host.Installed, component);
        if (!host.Installed) return;
        var watch = Stopwatch.StartNew();
        await host.PrepareRuntimeAsync(default);
        report.Line("KBZA_PRET", new { secondes = Math.Round(watch.Elapsed.TotalSeconds, 1) });
        var whole = await FollowAsync(host, "toute-la-fenetre", false, report);
        // Two more than the limit: the first is kept and the second shows whether it could be read again.
        var last = await FollowAsync(host, "derniere-reponse", true, report);
        var (before, now) = (whole.TakeWhile(step => step.Told).Count(), last.TakeWhile(step => step.Told).Count());
        report.Line("ECHANGES_KBZA", new { touteLaFenetre = before, derniereReponse = now, limiteAnnoncee = Limit, delaiApplicationSecondes = Product, note = "échanges qui se suivent, relus et conservés dans le délai de l'application" });
        var shared = Math.Min(whole.Count, last.Count);
        double Spent(List<Step> steps) => Math.Round(steps.Take(shared).Sum(step => step.Recall + step.Window + step.Keep), 1);
        report.Check("Mémoire KBZA : relier un échange à la dernière réponse coûte moins que de le relier à toute la fenêtre", shared > 0 && Spent(last) <= Spent(whole),
            $"{Spent(last)} s au lieu de {Spent(whole)} s sur les {shared} premiers échanges");
        // The step that follows an exchange is the one that reads it again.
        report.Check($"Mémoire KBZA : {Limit} échanges à la suite sont conservés et relus dans le délai de l'application", now >= Limit + 1,
            $"{now} étapes complètes, {before} auparavant ; au plus {last.Take(Limit).Select(step => Math.Round(step.Recall + step.Window + step.Keep, 1)).DefaultIfEmpty().Max()} s par échange, rappel, relecture et conservation compris");
        report.Check("Mémoire KBZA : la limite annoncée est celle du journal", last.Count == Limit + 2 && last[^1] is { Hidden: > 0 } && last[Limit] is { Hidden: 0 },
            string.Join(", ", last.Skip(Limit - 1).Select(step => $"avant l'échange {step.Number} : {step.Hidden} message(s) masqué(s)")));
    }

    private static async Task<List<Step>> FollowAsync(RelaisKbza host, string conversation, bool lastOnly, Report report)
    {
        // A space of its own: a recall goes through all the conversations of its space.
        var scope = RelaisKbzaScope.Of("https://fixture.invalid/" + conversation, false, "");
        static Task<object?> Answer(string name, JsonElement payload, CancellationToken ct) => name == "visible"
            ? Task.FromResult<object?>(payload.GetProperty("candidates").EnumerateArray().Select(row => row.GetProperty("id").GetString()).ToArray())
            : throw new InvalidOperationException("Appel inattendu du journal : " + name);
        async Task<(JsonObject? Result, double Seconds, string Failure)> Timed(string action, object arguments)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                var result = await host.CallAsync(scope, action, arguments, false, Answer, default, Ceiling);
                return (result, clock.Elapsed.TotalSeconds, "");
            }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException or TimeoutException or IOException)
            {
                return (null, clock.Elapsed.TotalSeconds, error.Message);
            }
        }
        static string Field(JsonNode? row, string name) => row?[name]?.GetValue<string>() ?? "";
        var steps = new List<Step>();
        for (var number = 1; number <= Limit + 2; number++)
        {
            var (recalled, recall, lost) = await Timed("glpi-recall", new { query = "imprimante du couloir hors ligne, essai " + number });
            var (read, window, unread) = await Timed("glpi-conversation-window", new { conversation });
            var messages = (read?["matches"]?.AsArray() ?? []).OfType<JsonObject>().ToList();
            // The thread and the ties of the application, from the same answers of the journal.
            var told = messages.Select(row => new RelaisConversationSource(RelaisConversationSource.Prefix + Field(row, "message"), conversation, "", Field(row, "role"), DateTimeOffset.UnixEpoch,
                Field(row, "excerpt"), Field(row["reference"], "revision"), Field(row["reference"], "sha256")) { RevisionGraph = Field(row, "revisionGraph") }).ToList();
            var past = new RelaisThread("", "", "", [], [])
            {
                ConversationSources = told,
                Followed = messages.SelectMany(row => (row["sources"]?.AsArray() ?? []).OfType<JsonObject>()).Select(source => Field(source, "key")).ToHashSet(StringComparer.Ordinal)
            };
            static string Reference(string thread, string id, string revision, string sha256, string graph) => JsonSerializer.Serialize(new { conversation = thread, id, revision, sha256, graph });
            var drawn = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var row in (recalled?["sources"]?.AsArray() ?? []).OfType<JsonObject>().Take(2))
                foreach (var one in (row["references"]?.AsArray() ?? []).OfType<JsonObject>())
                    drawn[RelaisConversationSource.Prefix + Field(one, "id")] = Reference(Field(one, "conversation"), Field(one, "id"), Field(one, "revision"), Field(one, "sha256"), Field(one, "graph"));
            foreach (var message in lastOnly ? past.ConversationHeads : told)
                drawn[message.Key] = Reference(message.ConversationId, message.Key[RelaisConversationSource.Prefix.Length..], message.Revision, message.Hash, message.RevisionGraph);
            var ties = lastOnly ? RelaisConversationSource.Ties(drawn.Keys, past) : drawn.Keys.ToHashSet(StringComparer.Ordinal);
            var sources = new List<object> { new { key = "fiche-" + number, ticket = "https://fixture.invalid/glpi:ticket:" + number, document = "", conversation = "" } };
            sources.AddRange(drawn.Where(pair => ties.Contains(pair.Key)).Select(pair => new { key = pair.Key, ticket = "", document = "", conversation = pair.Value }));
            var (kept, keep, refused) = await Timed("glpi-capture", new
            {
                conversation, turn = "echange-" + number, question = $"Essai {number} : l'imprimante du couloir est encore hors ligne, que puis-je vérifier d'autre ?",
                answer = $"Proposition {number} : contrôler un autre point de l'imprimante du couloir, puis relancer une impression de test.", model = "sans-modele", sources, learn = false
            });
            var step = new Step(number, sources.Count - 1, read?["withheld"]?.GetValue<int>() ?? 0, Math.Round(recall, 1), Math.Round(window, 1), Math.Round(keep, 1),
                string.Join(" ; ", new[] { lost, unread, refused }.Where(text => text.Length > 0)));
            steps.Add(step);
            report.Line("ECHANGE_KBZA", new { conversation, echange = number, references = step.References, passagesRappeles = (recalled?["sources"]?.AsArray() ?? []).Count, messagesRelus = messages.Count,
                messagesMasques = step.Hidden, rappelSecondes = step.Recall, fenetreSecondes = step.Window, conservationSecondes = step.Keep, evenements = kept?["receipt"]?["stored"]?.GetValue<int>() ?? 0, echec = step.Failure });
            if (step.Failure.Length > 0 || Math.Max(recall, Math.Max(window, keep)) > 60) break;
        }
        return steps;
    }
}
