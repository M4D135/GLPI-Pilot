using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// Requires the real private component. Public routing checks deliberately remain independent of that component.
internal static class UserHelpHistoryChecks
{
    internal static async Task RunAsync(PilotApplication app, Func<string, object, Task<JsonElement>> call, Action<string> mode,
        string scratch, Func<int> faqRequests)
    {
        var pack = Environment.GetEnvironmentVariable("GLPI_KBZA_PACK");
        if (string.IsNullOrEmpty(pack) || !Directory.Exists(pack))
            throw new InvalidOperationException("GLPI_KBZA_PACK must name the verified real private component; this check cannot be skipped.");
        var python = OperatingSystem.IsWindows() ? null : Environment.GetEnvironmentVariable("GLPI_KBZA_PYTHON") ?? "/usr/bin/python3";
        var passed = 0;
        void Require(bool yes, string label)
        {
            if (!yes) throw new InvalidDataException(label);
            passed++; Console.WriteLine("PASS User help history · " + label);
        }
        Task<JsonElement> Ask(string history, string question = "Mon imprimante USB ne fonctionne plus") => call("relais.agent.ask", new
        {
            question, useModel = false, history = true, memory = false, learn = false, sheets = false,
            historyConversationId = history, requestId = Guid.NewGuid().ToString("N")
        });
        Task<JsonElement> Operation(string action, object arguments) => call("relais.kbza.operation", new { source = "live", action, arguments });
        Task<JsonElement> Read(string conversation) => Operation("glpi-conversation-read", new { conversation, limit = 40 });
        async Task<bool> Stored(JsonElement reply)
        {
            await app.KeptUserHelpFixture();
            return reply.GetProperty("learning").GetProperty("state").GetString() == "saving"
                && (await Read(reply.GetProperty("historyConversationId").GetString()!)).GetProperty("messages").GetArrayLength() > 0;
        }
        static bool Withheld(JsonElement read) => read.GetProperty("messages").GetArrayLength() > 0
            && read.GetProperty("messages").EnumerateArray().All(row => row.GetProperty("withheld").GetBoolean() && row.GetProperty("content").GetString() == "");

        try
        {
            app.UseUserHelpKbzaFixture(pack, Path.Combine(scratch, "help-history-kbza"), python);
            var reply = await Ask("published-faq");
            Require(await Stored(reply)
                && reply.GetProperty("sources").GetArrayLength() == 2
                && reply.GetProperty("components").GetProperty("opencode").GetProperty("state").GetString() != "used",
                "sans LLM ni OpenCode : le wrapper conserve réellement la réponse FAQ et ses dépendances");
            var sources = app.UserHelpCurrentCaptureFixture(reply.GetProperty("conversationId").GetString()!).EnumerateArray().ToArray();
            var before = faqRequests();
            foreach (var source in sources) Require(await app.UserHelpVisibleFixture(source), "publication native encore vérifiée pour une source du tour");
            var singlePassReads = faqRequests() - before;
            before = faqRequests();
            var read = await Read("published-faq");
            var windowReads = faqRequests() - before;
            Require(read.GetProperty("messages").GetArrayLength() == 2
                && read.GetProperty("messages").EnumerateArray().All(row => !row.GetProperty("withheld").GetBoolean())
                && read.GetProperty("messages").EnumerateArray().Any(row => row.GetProperty("role").GetString() == "assistant"
                    && row.GetProperty("content").GetString()!.Contains("Rebranchez le câble USB.", StringComparison.Ordinal))
                && !read.GetRawText().Contains("glpi-help-receipt", StringComparison.Ordinal),
                "réouverture réelle : deux messages lisibles, extrait exact, reçus privés absents des sorties");
            Require(singlePassReads > 0 && windowReads == singlePassReads,
                "déduplication bornée au callback : question et réponse relisent chaque reçu une seule fois");
            before = faqRequests();
            var found = await Operation("glpi-conversation-search", new { query = "imprimante USB", limit = 12 });
            Require(found.GetProperty("matches").GetArrayLength() > 0 && faqRequests() > before,
                "une nouvelle recherche KBZA relit les publications : aucun cache partagé entre callbacks");
            mode("unpublished");
            Require(Withheld(await Read("published-faq")), "FAQ dépubliée : question et réponse dépendantes sont masquées sans les effacer");
            found = await Operation("glpi-conversation-search", new { query = "imprimante USB", limit = 12 });
            Require(found.GetProperty("matches").GetArrayLength() == 0, "une recherche réelle ne restitue plus le passage révoqué");

            reply = await Ask("free-conversation", "Bonjour");
            read = await Read("free-conversation");
            Require(await Stored(reply)
                && read.GetProperty("messages").GetArrayLength() == 2
                && read.GetProperty("messages").EnumerateArray().All(row => !row.GetProperty("withheld").GetBoolean()
                    && row.GetProperty("sources").GetArrayLength() == 0),
                "les échanges libres sans source restent conservés et lisibles dans leur propre espace");
            await app.CaptureUserHelpLegacyFixture();
            Require(Withheld(await Read("legacy-faq")), "ancien journal S1 sans reçu : masqué par le host, aucune migration destructive");

            await app.KeepUserHelpTicketFixture(UserHelpChecks.PrivateTitle, UserHelpChecks.PublicSolution);
            mode("solution");
            reply = await Ask("published-solution");
            read = await Read("published-solution");
            Require(await Stored(reply)
                && read.GetProperty("messages").EnumerateArray().All(row => !row.GetProperty("withheld").GetBoolean())
                && read.GetProperty("messages").EnumerateArray().Any(row => row.GetProperty("content").GetString()!.Contains(UserHelpChecks.PublicSolution, StringComparison.Ordinal))
                && !read.GetRawText().Contains("ticket.form.php", StringComparison.Ordinal),
                "solution publique sans LLM : rappel possible sans transformer le reçu en ticket privé");
            mode("solution-private");
            Require(Withheld(await Read("published-solution")), "la solution devenue privée est masquée lors de la réouverture");

            var sourceWithSecret = JsonNode.Parse(sources[0].GetRawText())!.AsObject();
            var receipt = RelaisHelpReceipt.Read(sourceWithSecret["help"]!.GetValue<string>())!;
            sourceWithSecret["help"] = (receipt with { Query = "ghp_" + new string('A', 36) }).Encode();
            var rejected = false;
            try { await app.CaptureUserHelpSecretFixture(JsonSerializer.SerializeToElement(sourceWithSecret)); }
            catch (InvalidOperationException error)
            { rejected = error.Message == "Cet échange n’a pas été conservé car un reçu de source contient un secret détecté."; }
            var listing = await Operation("glpi-conversations", new { limit = 30 });
            Require(rejected && listing.GetProperty("sessions").EnumerateArray().All(session => session.GetProperty("id").GetString() != "secret-receipt"),
                "refus secret du vrai pont : notice française explicite, aucun échange partiellement conservé");
        }
        finally { mode(""); await app.ClearUserHelpKbzaFixture(); }
        Console.WriteLine($"{passed}/{passed} User help history checks passed.");
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal void UseUserHelpKbzaFixture(string pack, string data, string? python) 
        {
            RelaisKbzaTest = new(pack, data, python);
            Way = AnswerWay.Engine; // Without a model, this way keeps the answer of the search; the other one refuses the turn.
        }
        internal Task KeptUserHelpFixture() { lock (_kbzaGate) return _kbzaCapture; }
        internal async Task ClearUserHelpKbzaFixture()
        {
            await StopKbzaAsync();
            RelaisKbzaTest = null;
        }
        internal Task<JsonObject> CaptureUserHelpLegacyFixture() => CaptureUserHelpFixture("legacy-faq", new { key = "S1", ticket = "", document = "" });
        internal Task<JsonObject> CaptureUserHelpSecretFixture(JsonElement source) => CaptureUserHelpFixture("secret-receipt", source);
        private Task<JsonObject> CaptureUserHelpFixture(string conversation, object source) => KbzaCallAsync(
            RelaisKbzaScope.Of(ObjectIdentity.Installation(Settings.PortalUrl), true, RelaisMemoryOwner()), "glpi-capture", new
            {
                conversation, turn = "fixture", question = "Question synthétique d’aide", answer = "Ancien passage public synthétique.",
                model = "sans-modele", sources = new[] { source }, learn = false
            }, live: true, new("", ""), default);
    }
}
