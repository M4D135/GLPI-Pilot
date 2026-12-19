using System.IO.Compression;
using System.Text;
using System.Text.Json;
using GlpiPilot.Core;

internal static class RelaisDocumentAnswerChecks
{
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

    internal static async Task RunAsync(string root)
    {
        Directory.CreateDirectory(root);
        var documents = new RelaisDocumentStore(Path.Combine(root, "documents.sqlite"));
        var tickets = new TicketLibraryStore(Path.Combine(root, "tickets.sqlite"));
        const string original = "Pour réinitialiser l’imprimante Aster, maintenir le bouton jaune pendant cinq secondes, puis relancer le service d’impression.";
        var file = Path.Combine(root, "notice-aster.txt");
        await File.WriteAllTextAsync(file, original);
        var imported = (await documents.ImportAsync(file, default)).Item;
        var passage = (await documents.PassagesAsync(imported.Id, default)).Single();
        await documents.AnalysisAsync(imported.Id, imported.ContentHash, "qwen-test", "SECRETINVENTEAURESUME : réinitialiser le serveur central, consigne absente de l’original.", default);
        var permitted = true;
        var recall = new RelaisDocumentRecall(documents, () => permitted);
        foreach (var readsTickets in new[] { true, false })
        foreach (var thread in new[] { null, RelaisThread.After(null, "impression", "Quelle notice ?", "", []) })
        {
            var expected = readsTickets ? thread is null ? RelaisPrompts.UnderstandDocuments : RelaisPrompts.UnderstandDocumentsThread
                : thread is null ? RelaisPrompts.UnderstandJsonDocuments : RelaisPrompts.UnderstandJsonDocumentsThread;
            var reading = await RelaisReading.ReadAsync((prompt, _, _, _) =>
            {
                Require(prompt == expected && RelaisPrompts.Decides(prompt), "Avec des documents, le format dépend du lecteur et du fil.");
                return Task.FromResult(readsTickets ? "recherche | budget | Budget annuel"
                    : """{"genre":"recherche","objet":"budget","recherche":"Budget annuel"}""");
            }, "Quel budget ?", thread, default, recall, readsTickets);
            Require(reading.Search == "Budget annuel", "La lecture documentaire conserve le titre proposé.");
        }
        var lexical = await recall.SearchAsync("imprimante Aster bouton jaune", null, default);
        Require(lexical.Count == 1 && lexical[0].Source.Excerpt == original && lexical[0].Source.DocumentId == imported.Id
            && lexical[0].Source.Key == RelaisDocumentSource.Prefix + passage.Id && lexical[0].Certain, "La recherche cite le passage original et sa localisation.");
        Require((await recall.SearchAsync("SECRETINVENTEAURESUME", null, default)).Count == 0, "Un résumé LLM ne devient pas un texte source.");
        Require(await recall.ReadAsync(lexical[0].Source.Key, default) is { Excerpt: original }, "Lecture par identifiant opaque du passage.");
        Require(await recall.ReadAsync("../../notice-aster.txt", default) is null && await recall.ReadAsync("https://example.test/notice", default) is null,
            "La lecture documentaire ne reçoit jamais de chemin ni d’URL.");

        var otherFile = Path.Combine(root, "procedure-orion.txt");
        await File.WriteAllTextAsync(otherFile, "Activer le profil Orion, puis saisir le code de validation affiché sur le terminal.");
        var other = (await documents.ImportAsync(otherFile, default)).Item;
        var otherPassage = (await documents.PassagesAsync(other.Id, default)).Single();
        await documents.SaveVectorsAsync(imported.Id, imported.ContentHash, RelaisVectors.Model, [new(passage.Id, passage.ContentHash, [127, 0])], default);
        await documents.SaveVectorsAsync(other.Id, other.ContentHash, RelaisVectors.Model, [new(otherPassage.Id, otherPassage.ContentHash, [0, 127])], default);
        var meaning = new RelaisMeaningRun();
        var semantic = await recall.SearchAsync("authentification distante", [0, 127], default, meaning);
        Require(semantic.Count == 1 && semantic[0].Source.DocumentId == other.Id && meaning.View.State == "used" && meaning.View.Documents == 2,
            "BGE retrouve un document sans mot commun et compte les deux documents effectivement comparés.");
        await recall.SearchAsync("authentification distante", [0, 127], default, meaning);
        Require(meaning.View.Documents == 2, "Des recherches répétées ne gonflent pas les compteurs BGE.");

        const string question = "Comment réinitialiser l’imprimante Aster ?";
        var readPrompt = "";
        RelaisWriter writer = (writing, text, _, shown) =>
        {
            if (RelaisPrompts.IsUnderstanding(writing))
                return Task.FromResult("{\"genre\":\"recherche\",\"objet\":\"imprimante Aster\",\"recherche\":\"réinitialiser imprimante Aster\"}");
            readPrompt = text;
            const string answer = "Utiles : 1\nMaintenez le bouton jaune pendant cinq secondes. [1]";
            shown?.Invoke(answer);
            return Task.FromResult(answer);
        };
        var talk = new RelaisTalk { Documents = recall, Write = writer };
        var written = await TicketLibraryRelaisAssistant.AskAsync(tickets, "", question, "", default, talk: talk);
        Require(written.Mode == "written" && written.Sources.Count == 0 && written.Points is [{ Document: { } source }]
            && source.Excerpt == original && source.ContentHash == passage.ContentHash && written.Thread!.Cited.Contains(source.Key),
            "Une conversation sans installation GLPI répond à partir du document avec une source ouvrable.");
        Require(readPrompt.Contains(original, StringComparison.Ordinal) && !readPrompt.Contains("SECRETINVENTEAURESUME", StringComparison.Ordinal)
            && talk.Figures.Documents == 1 && talk.Figures.Drawn == "documents", "Le modèle lit seulement le passage original ; le bilan distingue les documents.");
        var quoted = await TicketLibraryRelaisAssistant.AskAsync(tickets, "", question, "", default, talk: new() { Documents = recall });
        Require(quoted.Mode == "sources" && quoted.Points.Any(point => point.Document?.DocumentId == imported.Id) && quoted.Points.All(point => point.Document is null || original.Contains(point.Quote, StringComparison.Ordinal)),
            "Sans LLM, la recherche cite des extraits originaux et fonctionne sans tickets.");
        var greeting = await TicketLibraryRelaisAssistant.AskAsync(tickets, "", "Bonjour", "", default, talk: new() { Documents = recall });
        Require(greeting.Mode == "chat" && greeting.Points.Count == 0, "Une salutation ne provoque aucune recherche documentaire.");
        readPrompt = "";
        var user = await TicketLibraryRelaisAssistant.AskAsync(tickets, "https://example.test/glpi", question, "", default, publicOnly: true, talk: talk);
        Require(user.Points.All(point => point.Document is null) && !readPrompt.Contains(original, StringComparison.Ordinal), "Le profil public ne reçoit aucun document privé même si un appelant a fourni le service.");

        var tools = new RelaisLibraryTools(tickets, "", new() { Documents = recall });
        async Task<RelaisToolOutput> Run(string name, string json) => await tools.RunAsync(name, JsonSerializer.Deserialize<JsonElement>(json), _ => { }, default);
        Require((await Run(RelaisTools.ReadDocument, "{\"source\":\"D1\"}")).Failed, "OpenCode ne lit pas un document qu’il n’a pas trouvé.");
        var found = await Run(RelaisTools.SearchDocuments, "{\"question\":\"imprimante Aster\"}");
        Require(!found.Failed && found.Text.Contains("[D1]", StringComparison.Ordinal) && tools.Documents.Count == 1 && tools.Knows("D1")
            && !tools.Knows("D2") && !found.Text.Contains("SECRETINVENTEAURESUME", StringComparison.Ordinal), "L’outil retourne un repère de passage autorisé et le texte source.");
        Require(!(await Run(RelaisTools.ReadDocument, "{\"source\":\"D1\"}")).Failed && tools.Documents[0].Source.Excerpt == original, "OpenCode relit le passage exact.");
        Require((await Run(RelaisTools.ReadDocument, "{\"source\":\"C:\\\\secret.txt\"}")).Failed, "Les paramètres de lecture refusent les chemins.");
        var numbered = RelaisHarnessText.Numbered("Le ticket [42]. La procédure [D1]. Autres [D2, D1].", ["42", "D1", "D2"]);
        Require(numbered.Text == "Le ticket [1]. La procédure [2]. Autres [3][2]." && numbered.Cited.SequenceEqual(["42", "D1", "D2"]), "Les citations mixtes gardent leur ordre et leurs bonnes cartes.");
        Require(RelaisHarnessText.Invented("Détail [D999].", tools.Knows).SequenceEqual(["D999"]), "Une citation documentaire inventée est refusée.");
        var harness = new RelaisHarnessResult("", "Maintenez le bouton jaune pendant cinq secondes. [D1]", [], 2, 0, 0, 0, 0, 0);
        var harnessAnswer = RelaisHarnessAnswer.Local(harness, tools, question, null, []);
        Require(harnessAnswer.Mode == "written" && harnessAnswer.Points is [{ Document: { Excerpt: original } }] && harnessAnswer.Mark.Length == 0,
            "La réponse OpenCode reconnaît sa source documentaire sans la présenter comme un ticket.");
        Require(RelaisHarnessAnswer.Cited(harnessAnswer.Thread, "").Count == 0, "Un fil OpenCode documentaire fonctionne sans installation GLPI ni fausse référence de ticket.");

        var citation = new RelaisAgentCitation(lexical[0].Source.Key, imported.Name, original, "", "") { Document = lexical[0].Source };
        var observed = new RelaisBenchObservation(1, [], [], original, [citation], true, true, false, false, false, "solutions", .9, "test")
        { Mode = "written", Components = new Dictionary<string, RelaisComponent> { ["meaning"] = meaning.View } };
        var row = RelaisBench.ShareableRow(new("docs", "Question générique", "documents", false, false, null), observed, [], false);
        var shared = JsonSerializer.Serialize(row, RelaisBench.Compact);
        Require(!shared.Contains(imported.Name, StringComparison.Ordinal) && !shared.Contains("bouton jaune", StringComparison.Ordinal)
            && !shared.Contains(imported.Id, StringComparison.Ordinal) && shared.Contains("\"documents\":2", StringComparison.Ordinal)
            && shared.Contains("\"documentsCites\":1", StringComparison.Ordinal), "Le rapport partageable ne contient ni nom, identifiant ni texte des documents.");

        var humanResources = Path.Combine(root, "guide-rh.txt");
        const string reimbursement = "Le guide RH fixe la limite de remboursement des repas à 24 euros.";
        await File.WriteAllTextAsync(humanResources, reimbursement);
        var hr = (await documents.ImportAsync(humanResources, default)).Item;
        var workbook = Path.Combine(root, "feuilleBudget.xlsx");
        using (var stream = File.Create(workbook))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            void Entry(string name, string content)
            {
                using var entry = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                entry.Write(content);
            }
            Entry("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Budget\" sheetId=\"1\" r:id=\"r1\"/></sheets></workbook>");
            Entry("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"r1\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
            Entry("xl/worksheets/sheet1.xml", "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row r=\"2\"><c r=\"A2\" t=\"inlineStr\"><is><t>Formation</t></is></c><c r=\"B2\"><v>2500</v></c></row></sheetData></worksheet>");
        }
        var budget = (await documents.ImportAsync(workbook, default)).Item;
        var documentedInstructions = false;
        RelaisWriter nontechnical = (writing, _, _, _) =>
        {
            if (RelaisPrompts.IsUnderstanding(writing))
            {
                documentedInstructions = writing.Instructions == RelaisPrompts.UnderstandDocuments.Instructions;
                // Deliberately reproduce the old IT-only classifier error: retrieval must still rescue a matching document.
                return Task.FromResult("{\"objet\":\"rien\",\"genre\":\"conversation\",\"recherche\":\"\"}");
            }
            return Task.FromResult("Utiles : 1\nLa valeur figure dans le passage original. [1]");
        };
        var hrAnswer = await TicketLibraryRelaisAssistant.AskAsync(tickets, "", "Quelle est la limite de remboursement du guide RH ?", "", default,
            talk: new() { Documents = recall, Write = nontechnical });
        Require(documentedInstructions && hrAnswer.Mode == "written" && hrAnswer.Points.Any(point => point.Document is { } source && source.DocumentId == hr.Id && source.Excerpt == reimbursement),
            "Une question RH trouve son document sans tickets, même si le petit modèle l’a classée comme conversation.");
        var budgetAnswer = await TicketLibraryRelaisAssistant.AskAsync(tickets, "", "Quel montant pour la formation dans feuilleBudget ?", "", default,
            talk: new() { Documents = recall, Write = nontechnical });
        Require(budgetAnswer.Mode == "written" && budgetAnswer.Points.Any(point => point.Document is { } source && source.DocumentId == budget.Id
            && source.Location.Contains("Budget", StringComparison.Ordinal) && source.Excerpt.Contains("B2 : 2500", StringComparison.Ordinal)),
            "Une question Excel non informatique cite les valeurs d’origine et leur feuille.");
        var budgetQuoted = await TicketLibraryRelaisAssistant.AskAsync(tickets, "", "Quel montant pour la formation dans feuilleBudget ?", "", default,
            talk: new() { Documents = recall });
        Require(budgetQuoted.Mode == "sources" && budgetQuoted.Points.Any(point => point.Document?.DocumentId == budget.Id),
            "Le tableau local reste interrogeable sans modèle.");

        await documents.EnabledAsync(imported.Id, false, default);
        Require((await recall.SearchAsync("imprimante Aster", null, default)).Count == 0 && await recall.ReadAsync(lexical[0].Source.Key, default) is null
            && !await tools.CurrentAsync(default), "Désactiver un document le retire de la recherche et invalide ce qu’OpenCode a lu.");
        Require(await RelaisDocumentRecall.CurrentThreadAsync(talk, written.Thread, false, default) is null, "Une source désactivée ne revient pas par le fil précédent.");
        await documents.EnabledAsync(imported.Id, true, default);
        var changed = await TicketLibraryRelaisAssistant.AskAsync(tickets, "", question, "", default, talk: new()
        {
            Documents = recall,
            Write = async (writing, text, ct, shown) =>
            {
                var answer = await writer(writing, text, ct, shown);
                if (!RelaisPrompts.IsUnderstanding(writing)) await documents.EnabledAsync(imported.Id, false, ct);
                return answer;
            }
        });
        Require(changed.Mode == "changed" && changed.Points.Count == 0 && !changed.Message.Contains("bouton jaune", StringComparison.Ordinal),
            "Une désactivation pendant la génération empêche de livrer une réponse fondée sur ce document.");
        permitted = false;
        Require((await recall.SearchAsync("Orion", null, default)).Count == 0 && !await recall.AnyAsync(default)
            && await recall.ReadAsync(otherPassage.Id, default) is null, "Un changement de droits ferme chaque accès au corpus.");

        // The reranker orders the passages found, and never chooses otherwise than what the search had found. The right is given back,
        // and the notice disabled during a generation above is enabled again, to try it on a corpus open again.
        permitted = true;
        await documents.EnabledAsync(imported.Id, true, default);
        var moreFile = Path.Combine(root, "notice-delta.txt");
        await File.WriteAllTextAsync(moreFile, "L’imprimante Delta E42 se réinitialise depuis le panneau de l’imprimante, puis le poste la redemande.");
        await documents.ImportAsync(moreFile, default);
        const string reranked = "imprimante";
        var ordinary = await recall.SearchAsync(reranked, null, default);
        Require(ordinary.Count >= 2, "Deux passages au moins doivent être offerts au reclasseur : " + ordinary.Count);
        var inverted = await recall.SearchAsync(reranked, null, default, null, 3,
            (ask, passages, token) => Task.FromResult<float[]?>(passages.Select((text, index) => (float)(index + 1)).ToArray()));
        Require(inverted.Count == ordinary.Count && inverted[0].Source.Key != ordinary[0].Source.Key, "Un classement qui inverse l’ordre change les passages rendus.");
        var tied = await recall.SearchAsync(reranked, null, default, null, 3, (_, passages, _) => Task.FromResult<float[]?>(passages.Select(_ => .5f).ToArray()));
        Require(tied.Select(match => match.Source.Key).SequenceEqual(ordinary.Select(match => match.Source.Key)), "À score égal, l’ordre de recherche départage.");
        foreach (var broken in new Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>[]
        {
            (_, _, _) => Task.FromResult<float[]?>(null),
            (_, _, _) => Task.FromResult<float[]?>(new float[] { .5f }),
            (_, passages, _) => Task.FromResult<float[]?>(passages.Select((text, index) => index == 0 ? float.NaN : 1f).ToArray()),
            (_, _, _) => throw new InvalidDataException("Le reclasseur n’a pas confirmé les scores.")
        })
            Require((await recall.SearchAsync(reranked, null, default, null, 3, broken)).Select(match => match.Source.Key)
                .SequenceEqual(ordinary.Select(match => match.Source.Key)), "Un reclasseur inutilisable laisse la recherche d’aujourd’hui.");
        using var stop = new CancellationTokenSource();
        try
        {
            await recall.SearchAsync(reranked, null, stop.Token, null, 3, (_, _, token) => { stop.Cancel(); return Task.FromCanceled<float[]?>(token); });
            throw new InvalidOperationException("Annulation perdue.");
        }
        catch (OperationCanceledException) { }

        var reads = new List<string>();
        var counted = new RelaisDocumentRecall(documents) { PassageRead = reads.Add };
        var calls = 0;
        Task<float[]?> NoScores(string _, IReadOnlyList<string> passages, CancellationToken ct)
        {
            calls++;
            return Task.FromResult<float[]?>(null);
        }
        var single = await counted.SearchAsync("bouton jaune", null, default, rank: NoScores);
        Require(calls == 1 && single.SequenceEqual(lexical), "Le passage unique reste identique quand le reclasseur ne rend aucun score.");
        Require(reads.SequenceEqual([passage.Id]), $"Lectures du passage unique : {reads.Count}.");
        reads.Clear();
        calls = 0;
        var fallback = await counted.SearchAsync(reranked, null, default, limit: 1, rank: NoScores);
        Require(calls == 1 && fallback.SequenceEqual(ordinary.Take(1)), "Sans scores, le premier passage de la recherche reste le seul retenu.");
        Require(reads.SequenceEqual(ordinary.Select(match => match.Source.PassageId)), $"Lectures du lot sans scores : {reads.Count}.");
        reads.Clear();
        var follow = new RelaisTalk(written.Thread) { Documents = counted, Write = writer };
        var thanks = await TicketLibraryRelaisAssistant.AskAsync(tickets, "", "Merci", "", default, talk: follow);
        Require(reads.SequenceEqual([passage.Id]), $"Lectures du fil : {reads.Count}.");
        reads.Clear();
        var direct = await RelaisAnswer.AskAsync(tickets, "", "Merci", follow, false, default, null);
        var replies = RelaisMessage.Replies("thanks", follow.Where);
        Require(reads.SequenceEqual([passage.Id]) && new[] { thanks, direct }.All(answer =>
            answer.Mode == "chat" && replies.Contains(answer.Message) && answer.Points.Count == 0 && answer.Sources.Count == 0),
            "L’appel direct vérifie le passage et les deux appels répondent au remerciement sans citer de source.");
    }
}
