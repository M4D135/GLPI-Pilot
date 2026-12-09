using GlpiPilot.Core;

internal static class ConversationEvidenceChecks
{
    internal static async Task RunAsync(string root)
    {
        var first = new RelaisConversationSource("conversation:archive:first", "archive-session", "Incident Boréal", "assistant",
            new DateTimeOffset(2025, 1, 7, 9, 15, 0, TimeSpan.FromHours(1)), "Essayez le port 8443 ; le résultat n’a pas été vérifié.", "revision-1", "hash-1");
        var correction = first with { Key = "conversation:archive:correction", Role = "user", At = first.At.AddMinutes(3),
            Text = "Correction : cet essai a échoué, aucune résolution n’est confirmée.", Hash = "hash-2" };
        await MasterCheck.Run("history intent recognizes explicit French recall without diverting an ordinary ticket question", () =>
        {
            foreach (var question in new[] { "Retrouve nos conversations sur Boréal", "Notre échange de janvier", "Nous avions parlé du serveur", "Je t’avais dit quoi sur le port ?",
                "Retrouve ce qu’on s’était dit lundi sur le copieur", "Tu te souviens de ce qu’on avait décidé pour Boréal ?",
                "Rappelle-toi ce que nous avions évoqué au sujet du VPN", "Dans nos précédentes discussions sur le copieur",
                "Qu’est-ce qu’on avait déjà décidé ?", "De quoi nous sommes-nous parlé ?", "Souviens-toi du problème de connexion" })
                MasterCheck.Require(RelaisConversationEvidence.Requested(question), "explicit history request was not recognized: " + question);
            foreach (var question in new[] { "Quels tickets concernent le serveur Boréal ?", "Les échanges réseau du serveur sont-ils chiffrés ?",
                "Lis la discussion du ticket 12345", "Le technicien a discuté du pare-feu dans le ticket 456" })
                MasterCheck.Require(!RelaisConversationEvidence.Requested(question), "an ordinary ticket search was diverted to conversations: " + question);
        });
        await MasterCheck.Run("unavailable history abstains without manufacturing a remembered exchange", async () =>
        {
            var answer = await RelaisConversationEvidence.SearchAsync(null, "Notre conversation sur Boréal", default);
            MasterCheck.Require(answer.Mode == "empty" && answer.Points.Count == 0 && answer.Thread is null
                && answer.Message.Contains("indisponible", StringComparison.Ordinal), "missing archive produced supposed history");
        });
        await MasterCheck.Run("an empty history search never reads an arbitrary conversation", async () =>
        {
            var archive = new RelaisConversationArchive((_, _) => Task.FromResult<IReadOnlyList<RelaisConversationSource>>([]),
                (_, _) => throw new InvalidOperationException("no result authorizes a read"),
                (_, _) => throw new InvalidOperationException("no source requires a current check"));
            var answer = await RelaisConversationEvidence.SearchAsync(archive, "Notre conversation sur Boréal", default);
            MasterCheck.Require(answer.Mode == "empty" && answer.Points.Count == 0 && answer.Thread is null
                && answer.Message.Contains("aucun passage", StringComparison.Ordinal), "empty lookup was replaced with a fabricated passage");
        });
        await MasterCheck.Run("without a model history search reads the anchored neighboring correction and revalidates every original", async () =>
        {
            var calls = new List<string>();
            var archive = new RelaisConversationArchive((query, _) =>
                { calls.Add("search:" + query); return Task.FromResult<IReadOnlyList<RelaisConversationSource>>([first]); },
                (key, _) => { calls.Add("read:" + key); return Task.FromResult<IReadOnlyList<RelaisConversationSource>>([first, correction, correction]); },
                (items, _) => { calls.Add("current:" + string.Join(",", items.Select(item => item.Key))); return Task.FromResult(items.SequenceEqual([first, correction])); });
            var tickets = new TicketLibraryStore(Path.Combine(root, "master-conversation-evidence.sqlite"));
            const string question = "Retrouve notre conversation sur Boréal";
            var answer = await TicketLibraryRelaisAssistant.AskAsync(tickets, "", question, "", default, talk: new() { Conversations = archive });
            MasterCheck.Require(calls.SequenceEqual(["search:" + question, "read:" + first.Key, "current:" + first.Key + "," + correction.Key]),
                "search/read/current sequence lost the event anchor, the correction or deduplication");
            MasterCheck.Require(answer.Mode == "sources" && answer.Examined == 2 && answer.Points.Select(point => point.Conversation).SequenceEqual([first, correction])
                && answer.Points.Select(point => point.Quote).SequenceEqual([first.Text, correction.Text])
                && answer.Thread is not null && answer.Thread.Cited.SequenceEqual([first.Key, correction.Key])
                && answer.Thread.Answer.Contains(first.EvidenceText, StringComparison.Ordinal) && answer.Thread.Answer.Contains(correction.EvidenceText, StringComparison.Ordinal)
                && answer.Message.Contains("ne confirment pas", StringComparison.Ordinal), "a historical suggestion became a current fact or lost its original date, attribution or correction");
        });
        await MasterCheck.Run("history retrieval bounds both initial matches and neighboring reads without declaring the archive exhausted", async () =>
        {
            var found = Enumerable.Range(0, 30).Select(index => first with { Key = "conversation:found:" + index, Hash = "hash-found-" + index }).ToArray();
            var surrounding = Enumerable.Range(0, 30).Select(index => correction with { Key = "conversation:nearby:" + index, Hash = "hash-nearby-" + index }).ToArray();
            var archive = new RelaisConversationArchive((_, _) => Task.FromResult<IReadOnlyList<RelaisConversationSource>>(found),
                (key, _) => { MasterCheck.Require(key == found[0].Key, "the leading event was not the read anchor"); return Task.FromResult<IReadOnlyList<RelaisConversationSource>>(surrounding); },
                (items, _) => Task.FromResult(items.Count == 8));
            var answer = await RelaisConversationEvidence.SearchAsync(archive, "Notre conversation sur Boréal", default);
            MasterCheck.Require(answer.Mode == "sources" && answer.Examined == 8
                && answer.Points.Select(point => point.SourceKey).SequenceEqual(found.Take(4).Concat(surrounding.Take(4)).Select(item => item.Key)), "history retrieval consumed unbounded archive results or dropped the neighboring context budget");
        });
        await MasterCheck.Run("a revoked conversation never reaches points, thread or response text after final revalidation", async () =>
        {
            var archive = new RelaisConversationArchive((_, _) => Task.FromResult<IReadOnlyList<RelaisConversationSource>>([first]),
                (_, _) => Task.FromResult<IReadOnlyList<RelaisConversationSource>>([correction]), (_, _) => Task.FromResult(false));
            var answer = await RelaisConversationEvidence.SearchAsync(archive, "Notre conversation sur Boréal", default);
            MasterCheck.Require(answer.Mode == "changed" && answer.Points.Count == 0 && answer.Thread is null
                && !answer.Message.Contains(first.Text, StringComparison.Ordinal) && !answer.Message.Contains(correction.Text, StringComparison.Ordinal), "revoked or changed original leaked after the last authorization check");
        });
        foreach (var stage in new[] { "search", "read", "current" })
        {
            await MasterCheck.Run("history " + stage + " failure abstains without reusing partial evidence", async () =>
            {
                var archive = new RelaisConversationArchive((_, _) => stage == "search" ? throw new IOException("fixture unavailable") : Task.FromResult<IReadOnlyList<RelaisConversationSource>>([first]),
                    (_, _) => stage == "read" ? throw new UnauthorizedAccessException("fixture revoked") : Task.FromResult<IReadOnlyList<RelaisConversationSource>>([correction]),
                    (_, _) => stage == "current" ? throw new TimeoutException("fixture deadline") : Task.FromResult(true));
                var answer = await RelaisConversationEvidence.SearchAsync(archive, "Notre conversation sur Boréal", default);
                MasterCheck.Require(answer.Mode == "empty" && answer.Points.Count == 0 && answer.Thread is null
                    && !answer.Message.Contains(first.Text, StringComparison.Ordinal), "an unverifiable partial history became evidence");
            });
        }
        await MasterCheck.Run("history cancellation propagates instead of returning an apparently completed empty answer", async () =>
        {
            using var cancellation = new CancellationTokenSource();
            var archive = new RelaisConversationArchive((_, _) => Task.FromResult<IReadOnlyList<RelaisConversationSource>>([first]),
                (_, _) => { cancellation.Cancel(); throw new IOException("cancelled reader"); }, (_, _) => throw new InvalidOperationException("cancelled source must not be revalidated"));
            try { await RelaisConversationEvidence.SearchAsync(archive, "Notre conversation sur Boréal", cancellation.Token); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return; }
            throw new InvalidOperationException("cancelled history request returned a completed answer");
        });
    }
}
