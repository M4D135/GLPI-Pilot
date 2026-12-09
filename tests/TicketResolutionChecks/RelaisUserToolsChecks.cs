using System.Text.Json;
using GlpiPilot.Core;

internal static class RelaisUserToolsChecks
{
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
    internal sealed class Tools : RelaisToolbox
    {
        internal static readonly RelaisHelpSource Article = new("help:synthetic", "faq", "FAQ GLPI · Imprimante", "Rebranchez le câble USB.");
        internal bool Published = true, Current = true;
        internal int TechnicalCalls, HelpReads;
        internal Tools() : base((_, _) => Task.FromResult<IReadOnlyList<RelaisRecalled>>([new("note-user", "observation", "Imprimante USB", DateTimeOffset.UnixEpoch)])) { }
        internal override IReadOnlyList<string> AllowedNames => UserNames;
        protected override Task<IReadOnlyList<RelaisToolTicket>> SearchAsync(string question, CancellationToken ct) { TechnicalCalls++; throw new InvalidOperationException("technical"); }
        protected override Task<RelaisToolTicket?> ReadAsync(string ticket, CancellationToken ct) { TechnicalCalls++; throw new InvalidOperationException("technical"); }
        protected override Task<string> CountAsync(RelaisToolCall call, CancellationToken ct) { TechnicalCalls++; throw new InvalidOperationException("technical"); }
        protected override Task<IReadOnlyList<RelaisHelpSource>> SearchHelpAsync(string question, CancellationToken ct) => Task.FromResult<IReadOnlyList<RelaisHelpSource>>([Article]);
        protected override Task<RelaisHelpSource?> ReadHelpAsync(string key, CancellationToken ct) { HelpReads++; return Task.FromResult(Published && key == Article.Key ? Article : null); }
        protected override Task<bool> HelpCurrentAsync(IReadOnlyList<RelaisHelpSource> sources, CancellationToken ct) => Task.FromResult(Current && Published && sources.All(source => source == Article));
    }

    internal static async Task BoundariesAsync()
    {
        var tools = new Tools();
        var expected = new[] { RelaisTools.SearchHelp, RelaisTools.ReadHelp, RelaisTools.Recall, RelaisTools.SearchConversations, RelaisTools.ReadConversation };
        Require(tools.AllowedNames.SequenceEqual(expected) && RelaisTools.Definitions(tools.AllowedNames.ToArray()).Select(tool => tool.Name).Order().SequenceEqual(expected.Order()), "cinq capacités Utilisateur exactes");
        Task<RelaisToolOutput> Run(string name, object input) => tools.RunAsync(name, Json(input), _ => { }, default);
        foreach (var name in new[] { RelaisTools.Search, RelaisTools.Read, RelaisTools.Count, RelaisTools.Prepare, RelaisTools.SearchDocuments, RelaisTools.ReadDocument })
            Require((await Run(name, new { ticket = "42", question = "imprimante", demande = "Ferme le ticket #42" })).Failed, "outil technique refusé : " + name);
        Require(tools.TechnicalCalls == 0 && tools.Action is null && tools.Documents.Count == 0 && tools.Tickets.Count == 0, "aucun délégué technique ni action atteint");
        Require((await Run(RelaisTools.ReadHelp, new { source = "A1" })).Failed && tools.HelpReads == 0, "aucune lecture sans recherche");
        var found = await Run(RelaisTools.SearchHelp, new { question = "imprimante USB" });
        Require(!found.Failed && found.Text.Contains("[A1]", StringComparison.Ordinal) && !found.Text.Contains(Tools.Article.Text, StringComparison.Ordinal)
            && tools.SourceIds.Count == 0 && !tools.Knows("A1"), "un titre d’aide ne devient pas preuve");
        Require((await Run(RelaisTools.ReadHelp, new { source = "A2" })).Failed && tools.HelpReads == 0, "repère inventé refusé");
        Require((await Run(RelaisTools.ReadHelp, new { source = "https://private.invalid/?id=42" })).Failed && tools.HelpReads == 0, "aucune URL libre");
        var read = await Run(RelaisTools.ReadHelp, new { source = "[A1]" });
        Require(!read.Failed && read.Text.Contains(Tools.Article.Text, StringComparison.Ordinal) && tools.SourceIds.SequenceEqual(["A1"]) && tools.Knows("A1") && await tools.CurrentAsync(default), "seul le passage relu devient citable");
        Require(RelaisHarnessText.Invented("Texte [A99]", tools.Knows).SequenceEqual(["A99"]), "repère d’aide inventé détecté dans la réponse");
        using (RelaisChatPolicy.Use(RelaisChatPolicy.Snapshot(RelaisChatPolicy.Default, "user")))
        {
            var result = new RelaisHarnessResult("", "Installez un logiciel inconnu. [A1]", [], 2, 0, 0, 0, 0, 0);
            var answer = RelaisHarnessAnswer.Sourced(result, tools);
            Require(answer.Cited.Single().Help == Tools.Article && answer.Cited.Single().Ticket is null && answer.Cited.Single().Document is null
                && !answer.Text.Contains("logiciel inconnu", StringComparison.Ordinal) && answer.Text.Contains(Tools.Article.Text, StringComparison.Ordinal), "FAQ réelle distincte, rédaction non étayée remplacée par sa preuve");
        }
        tools.Published = false;
        Require(!await tools.CurrentAsync(default), "publication retirée après lecture : admission finale refusée");
        Require(!(await Run(RelaisTools.Recall, new { question = "imprimante" })).Failed && tools.Recalled.Single().Id == "note-user", "rappel autorisé conservé");
        var receipt = new RelaisHelpReceipt(RelaisHelpReceipt.Version, "faq", "https://faq.invalid/glpi", new string('a', 64),
            "https://faq.invalid/glpi/front/helpdesk.faq.php?id=1", "Imprimante", "imprimante USB", Tools.Article.Text, RelaisMemoryRules.Fingerprint(Tools.Article.Text));
        Require(RelaisHelpReceipt.Read(receipt.Encode()) == receipt && RelaisHelpReceipt.Read((receipt with { Schema = "unknown" }).Encode()) is null
            && RelaisHelpReceipt.Read((receipt with { Sha256 = new string('0', 64) }).Encode()) is null
            && RelaisHelpReceipt.Read((receipt with { Owner = "" }).Encode()) is null
            && RelaisHelpReceipt.Read(new string('x', RelaisHelpReceipt.Maximum + 1)) is null
            && RelaisHelpReceipt.Read(receipt.Encode().Replace("\"kind\":\"faq\"", "\"kind\":\"faq\",\"kind\":\"sheet\"", StringComparison.Ordinal)) is null,
            "reçu privé versionné, borné et empreinte exacte ; doublons et altérations refusés");
        var lengthy = new string('x', 999) + "😀fin";
        Require(lengthy.Contains(RelaisHelpReceipt.Excerpt(lengthy), StringComparison.Ordinal) && RelaisHelpReceipt.Excerpt(lengthy).Length <= 1000
            && !RelaisHelpReceipt.Excerpt(lengthy).EndsWith('…') && !char.IsHighSurrogate(RelaisHelpReceipt.Excerpt(lengthy)[^1]),
            "le reçu garde un passage littéral même à la limite Unicode, aucune ellipse ajoutée");
    }
}
