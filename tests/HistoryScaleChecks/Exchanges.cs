using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;

// The memory engine of the pack by itself, without a model or a portal: the exchanges of one conversation follow each other and each is tied to
// messages before it. The engine goes back to all that a message rests on whenever it tells it. This reads what that costs as a conversation
// grows: tied to every message of the window, as the application did, then only to the last ones, as it does now.
internal static class Exchanges
{
    private const int Count = 14;
    // The application gives an operation of the journal up after this time. The bench lets it go on, to read what it really takes.
    private static readonly double Product = 20;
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
        var last = await FollowAsync(host, "derniers-messages", true, report);
        var (before, now) = (whole.TakeWhile(step => step.Told).Count(), last.TakeWhile(step => step.Told).Count());
        report.Line("ECHANGES_KBZA", new { touteLaFenetre = before, derniersMessages = now, delaiApplicationSecondes = Product, note = "échanges qui se suivent, relus et conservés dans le délai de l'application" });
        var shared = Math.Min(whole.Count, last.Count);
        double Spent(List<Step> steps) => Math.Round(steps.Take(shared).Sum(step => step.Window + step.Keep), 1);
        report.Check("Mémoire KBZA : relier un échange aux derniers messages coûte moins que de le relier à toute la fenêtre", shared > 0 && Spent(last) <= Spent(whole),
            $"{Spent(last)} s au lieu de {Spent(whole)} s sur les {shared} premiers échanges");
        report.Check("Mémoire KBZA : une conversation de dix échanges est relue et conservée dans le délai de l'application", now >= 10, $"{now} échanges, {before} auparavant");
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
        var steps = new List<Step>();
        for (var number = 1; number <= Count; number++)
        {
            var (_, recall, lost) = await Timed("glpi-recall", new { query = "imprimante du couloir hors ligne, essai " + number });
            var (read, window, unread) = await Timed("glpi-conversation-window", new { conversation });
            var messages = (read?["matches"]?.AsArray() ?? []).OfType<JsonObject>().ToList();
            var followed = messages.SelectMany(row => (row["sources"]?.AsArray() ?? []).OfType<JsonObject>()).Select(source => source["key"]?.GetValue<string>() ?? "").ToHashSet(StringComparer.Ordinal);
            var sources = new List<object> { new { key = "fiche-" + number, ticket = "https://fixture.invalid/glpi:ticket:" + number, document = "", conversation = "" } };
            foreach (var row in messages)
            {
                var id = row["message"]?.GetValue<string>() ?? "";
                if (lastOnly && followed.Contains(RelaisConversationSource.Prefix + id)) continue;
                var reference = JsonSerializer.Serialize(new { conversation, id, revision = row["reference"]?["revision"]?.GetValue<string>() ?? "",
                    sha256 = row["reference"]?["sha256"]?.GetValue<string>() ?? "", graph = row["revisionGraph"]?.GetValue<string>() ?? "" });
                sources.Add(new { key = RelaisConversationSource.Prefix + id, ticket = "", document = "", conversation = reference });
            }
            var (kept, keep, refused) = await Timed("glpi-capture", new
            {
                conversation, turn = "echange-" + number, question = $"Essai {number} : l'imprimante du couloir est encore hors ligne, que puis-je vérifier d'autre ?",
                answer = $"Proposition {number} : contrôler un autre point de l'imprimante du couloir, puis relancer une impression de test.", model = "sans-modele", sources, learn = false
            });
            var step = new Step(number, sources.Count - 1, read?["withheld"]?.GetValue<int>() ?? 0, Math.Round(recall, 1), Math.Round(window, 1), Math.Round(keep, 1),
                string.Join(" ; ", new[] { lost, unread, refused }.Where(text => text.Length > 0)));
            steps.Add(step);
            report.Line("ECHANGE_KBZA", new { conversation, echange = number, references = step.References, messagesRelus = messages.Count, messagesMasques = step.Hidden, rappelSecondes = step.Recall,
                fenetreSecondes = step.Window, conservationSecondes = step.Keep, evenements = kept?["receipt"]?["stored"]?.GetValue<int>() ?? 0, echec = step.Failure });
            if (step.Failure.Length > 0 || Math.Max(recall, Math.Max(window, keep)) > 60) break;
        }
        return steps;
    }
}
