using GlpiPilot.Core;
using Microsoft.Data.Sqlite;
using System.Text.Json;

// The search by meaning without its weights: signed bytes, the kept vectors, the background reading, the merge of two rankings and the
// sheets of the application. A vector of these checks counts ideas, so that two ways to say one thing meet.
internal static class RelaisVectorChecks
{
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    // Words that mean one thing share a component. Every other word has its own, taken from its letters.
    private static readonly string[][] Ideas =
    [
        ["vpn", "tunnel", "télétravail", "maison"], ["imprimante", "impression", "feuilles", "machine", "papier"], ["wi-fi", "wifi", "borne", "sans-fil"],
        ["outlook", "messagerie", "courrier", "mails"], ["écran", "affichage", "noir"], ["certificat", "expiré"], ["capture", "photo"]
    ];

    internal static byte[] Embed(string text)
    {
        var values = new float[96];
        foreach (var word in TicketLibraryResolutionService.RelaisContentWords(text))
        {
            var idea = Array.FindIndex(Ideas, words => words.Any(w => TicketLibraryResolutionService.RelaisContentWords(w).Contains(word, StringComparer.Ordinal)));
            values[idea >= 0 ? idea : Ideas.Length + (int)(word.Aggregate(17u, (hash, letter) => hash * 31 + letter) % (uint)(values.Length - Ideas.Length))] += idea >= 0 ? 3 : 1;
        }
        return RelaisVectors.Pack(values);
    }

    internal static Task<byte[][]?> Vectors(IReadOnlyList<string> texts, CancellationToken ct) => Task.FromResult<byte[][]?>(texts.Select(Embed).ToArray());

    internal static async Task<RelaisVectorIndex> IndexedAsync(TicketLibraryStore store, IReadOnlyList<RelaisSheet>? sheets = null)
    {
        var index = new RelaisVectorIndex(() => store, Vectors) { Sheets = () => sheets ?? RelaisSheets.All };
        index.Wake();
        await Settled(index);
        return index;
    }

    private static async Task Settled(RelaisVectorIndex index)
    {
        for (var tries = 0; index.Working; tries++)
        {
            Require(tries < 1200, "La lecture en arrière-plan ne finit pas.");
            await Task.Delay(50);
        }
    }

    internal static Task Numbers()
    {
        // Signed bytes keep the direction of a vector whatever its length.
        var random = new Random(5);
        float[] Vector() => Enumerable.Range(0, 1024).Select(_ => (float)(random.NextDouble() * 2 - 1)).ToArray();
        double worst = 0;
        for (var i = 0; i < 40; i++)
        {
            var a = Vector();
            // Two texts about one thing: a vector and the same one disturbed.
            var b = a.Select(v => v + (float)(random.NextDouble() - 0.5)).ToArray();
            double exact = a.Zip(b, (x, y) => (double)x * y).Sum() / Math.Sqrt(a.Sum(x => (double)x * x) * b.Sum(x => (double)x * x));
            worst = Math.Max(worst, Math.Abs(exact - RelaisVectors.Cosine(RelaisVectors.Pack(a), RelaisVectors.Pack(b.Select(v => v * 7).ToArray()))));
        }
        Require(worst < 0.005, $"Les octets signés changent trop la proximité : {worst:F4}.");
        Require(RelaisVectors.Pack([0.5f, -1f, 0.25f]).SequenceEqual(new byte[] { 64, 129, 32 }), "Octets signés inattendus.");
        Require(RelaisVectors.Pack([float.NaN, 2f, float.PositiveInfinity])[1] == 127 && RelaisVectors.Pack(new float[4]).All(b => b == 0), "Les valeurs inutilisables comptent pour zéro.");
        Require(RelaisVectors.Cosine(new byte[4], [1, 2, 3, 4]) == 0 && RelaisVectors.Cosine([1, 2], [1, 2, 3]) == 0, "Un vecteur vide ou d’une autre taille n’est proche de rien.");

        // Only the rank in each list counts, and the meaning weighs twice the words.
        Require(RelaisSearch.Fuse(["a", "b"], []).SequenceEqual(["a", "b"]) && RelaisSearch.Fuse([], ["b", "a"]).SequenceEqual(["b", "a"]), "Une liste seule garde son ordre.");
        Require(RelaisSearch.Fuse(["mot", "deux"], ["sens", "deux"]).SequenceEqual(["deux", "sens", "mot"]), "Un ticket des deux listes passe devant, puis le sens, puis les mots.");
        Require(RelaisSearch.Fuse(["x", "y"], ["y", "x"])[0] == "y", "Le sens départage.");
        // What the previous answer was drawn from counts for more, without going before what is clearly closer.
        Require(RelaisSearch.Fuse(["a", "b", "c", "d"], ["a", "b", "c", "d"], ["d"]).SequenceEqual(["d", "a", "b", "c"]) && RelaisSearch.Fuse(["a", "b"], ["a", "b"], ["z"]).SequenceEqual(["a", "b", "z"])
            && RelaisSearch.Fuse(["a"], ["a"], ["x", "y", "a"]).SequenceEqual(["a", "x", "y"]), "Ce qui a été cité compte davantage.");
        // A ticket is read when it is close enough, or when that is not known yet. After a failure, closer, and nearly as close as the closest.
        bool Reads(double? closeness, bool failed, params double[] known) => new RelaisRanking([], known.Select((k, i) => (Key: "k" + i, k)).ToDictionary(x => x.Key, x => x.k), []).Reads(closeness, failed);
        Require(Reads(.42, false, .9) && !Reads(.41, false, .9) && Reads(null, false, .9) && Reads(null, true, .9) && Reads(.58, true, .6, .67) && !Reads(.57, true, .6) && Reads(.58, true)
            && !Reads(.69, true, .8, .5) && Reads(.71, true, .8, .5), "Ce qui est assez proche ou pas encore connu.");
        // A code, an extension, a model, a version or a file: not an hour, a rank, a word or a short number. A numeric value is never asked for by its beginning.
        foreach (var (message, expected) in new[]
        {
            ("erreur 0x80070BC9, puis 0X80070bc9 !", "\"0x80070bc9\"*"), ("mon fichier .pst est trop gros", "\"pst\""), ("Anyconnect 4.10.04059.", "\"4 10 04059\""),
            ("la HP4250 bourre", "\"hp4250\"*"), ("impossible d’ouvrir gpedit.msc", "\"gpedit msc\"*"), ("code ERR_CONNECTION_RESET", "\"err connection reset\"*"), ("KB-5034", "\"kb 5034\"*"),
            ("depuis 14h30, 8h, au 2ème et 1er étage, la 10e fois, 2 écrans", ""), ("mon vpn est coupé. Outlook aussi", "")
        }) Require(string.Join(" | ", RelaisSearch.PreciseQueries(message)) == expected, "Ce qu’un message nomme exactement dans « " + message + " » : " + string.Join(" | ", RelaisSearch.PreciseQueries(message)));
        Require(RelaisSearch.PreciseQueries("a1b a2b a3b a4b a5b a6b").Count == 4, "Quelques jetons au plus.");
        var long1 = Enumerable.Range(0, 100).Select(i => "m" + i).ToList();
        Require(RelaisSearch.Fuse(long1, long1).Count == 60, "Chaque liste est lue sur 60 rangs.");
        // 0.5/20 + 1/79 for the first of the words and last of the meaning, against 1/20 alone.
        Require(RelaisSearch.Fuse(["fin"], [.. Enumerable.Range(0, 59).Select(i => "s" + i), "fin"])[0] == "s0", "Poids ou rang inattendu dans la fusion.");
        return Task.CompletedTask;
    }

    internal static async Task KeptAsync(string root)
    {
        await DescriptionsAsync(Path.Combine(root, "index-descriptions"));
        var (store, installation) = await RelaisAssistantChecks.LibraryAsync(root);
        // A library of an earlier version gets the table at its next opening, its tickets untouched.
        using (var old = new SqliteConnection("Data Source=" + store.DatabasePath + ";Pooling=False"))
        {
            old.Open();
            using var drop = old.CreateCommand();
            drop.CommandText = "DROP TRIGGER ticket_library_relais_vectors_ad; DROP TABLE ticket_library_relais_vectors;";
            drop.ExecuteNonQuery();
        }
        store = new TicketLibraryStore(store.DatabasePath);
        var wanted = await store.RelaisVectorsWantedAsync(RelaisVectors.Model, default);
        Require(wanted.Count == RelaisAssistantChecks.Library.Count(t => !RelaisAdministrativeClosure.Only(t.Solution)) && wanted.All(w => !w.Current && !w.Published), "Chaque ticket résolu à solution attend son vecteur.");

        var index = await IndexedAsync(store);
        Require(index.Ready == index.Total && index.Total == wanted.Count, $"Avancement inattendu : {index.Ready} / {index.Total}.");
        Require((await store.RelaisVectorsWantedAsync(RelaisVectors.Model, default)).All(w => w.Current), "Aucun vecteur ne manque après la lecture.");
        Require((await store.RelaisSheetVectorsAsync(RelaisVectors.Model, default)).Count == RelaisSheets.All.Count && RelaisSheets.All.Count > 0, "Chaque fiche intégrée a son vecteur.");

        // A message without a word of the tickets finds them by meaning; a sheet is never ranked with them.
        var closest = await store.RelaisClosestAsync(installation, RelaisVectors.Model, Embed("le tunnel du télétravail lâche"), default);
        var document = await store.GetAsync(closest[0].Key);
        Require(document!.Seed.Title.Contains("VPN", StringComparison.Ordinal) && closest.Count == wanted.Count && closest.All(c => RelaisAnswer.IsTicket(c.Key))
            && closest.Zip(closest.Skip(1)).All(pair => pair.First.Closeness >= pair.Second.Closeness) && closest[0].Closeness is > .3 and <= 1.0001, "Le sens doit retrouver un ticket VPN : " + document.Seed.Title);
        var fused = await RelaisSearch.RankAsync(store, installation, "le tunnel du télétravail lâche", Embed("le tunnel du télétravail lâche"), false, default);
        Require((await store.GetAsync(fused.Keys[0]))!.Seed.Title.Contains("VPN", StringComparison.Ordinal) && fused.Closeness(closest[0].Key) == closest[0].Closeness && fused.Closeness("inconnu") is null, "La fusion doit retrouver un ticket VPN.");
        Require((await store.RelaisClosestAsync(installation, "autre modèle", Embed("vpn"), default)).Count == 0, "Un vecteur d’un autre modèle ne compte pas.");
        Require((await store.RelaisClosestAsync(installation + "x", RelaisVectors.Model, Embed("vpn"), default)).Count == 0, "Une autre installation ne voit rien.");
        Require((await store.RelaisClosestAsync(installation, RelaisVectors.Model, Embed("vpn"), default, publicOnly: true)).Count == 0, "Sans solution publiée, rien pour une audience limitée.");

        // What a message names exactly puts first the tickets that hold it, two at most, whatever their meaning and unless many hold it.
        var exact = await RelaisSearch.RankAsync(store, installation, "erreur", Embed("imprimante"), false, default, message: "je tape vpn_coup et c’est refusé");
        Require(exact.Precise.Count == 1 && (await store.GetAsync(exact.Precise[0]))!.Seed.Title == "VPN coupé en télétravail", "Ce que le message nomme exactement : " + string.Join(",", exact.Precise));
        var ahead = await RelaisSearch.ReadAsync(store, installation, exact, "imprimante", null, false, default);
        Require(ahead[0] is { Precise: true } && ahead[0].Ticket.Document.Key == exact.Precise[0] && ahead.Count(c => c.Precise) == 1, "Le ticket exact est lu d’abord.");
        Require((await RelaisSearch.RankAsync(store, installation, "erreur", null, false, default, message: "vpn_")).Precise.Count == 0, "Ce que beaucoup de tickets contiennent ne désigne rien.");
        Require((await RelaisSearch.ReadAsync(store, installation, exact, "imprimante", [exact.Precise[0]], false, default)).All(c => !c.Precise && c.Ticket.Document.Key != exact.Precise[0]), "Ce qui n’a pas suffi reste écarté.");

        // Documented solutions only, one case for each distinct solution, four at most, each cited exactly.
        var cases = await RelaisSearch.CasesAsync(store, installation, fused.Keys, "vpn coupé", 3, false, default);
        Require(cases.Count == 3 && cases[0].Ticket.Document.Seed.Title.Contains("VPN", StringComparison.Ordinal)
            && cases.All(c => c.Ticket.Best!.Documented && c.Ticket.Cited!.Excerpt.Contains(c.Ticket.Excerpt, StringComparison.Ordinal)), "Le dossier est fait de solutions documentées citées mot pour mot.");
        Require(cases.Single(c => c.Ticket.Document.Seed.Ticket.Id is "5101" or "5102").Also.Count == 1, "Deux tickets de même solution font un seul cas.");
        // A ticket left out takes with it those that say the same, wherever they come in the ranking.
        var left = cases.Single(c => c.Ticket.Document.Seed.Ticket.Id is "5101" or "5102").Ticket.Document.Key;
        var rest = await RelaisSearch.CasesAsync(store, installation, fused.Keys.Where(k => k != left).Prepend(left).ToList(), "vpn coupé", 3, false, default, [left]);
        Require(rest.Count == 3 && rest.All(c => c.Ticket.Document.Seed.Ticket.Id is not ("5101" or "5102") && c.Also.All(a => a.Document.Seed.Ticket.Id is not ("5101" or "5102"))), "Ce qui n’a pas suffi est écarté.");

        // A ticket read again with another solution: its vector is out of date until the next reading.
        var changed = await store.GetAsync(closest[0].Key);
        var key = changed!.Key;
        var seed = changed.Seed;
        seed.LastModifiedAt = seed.LastModifiedAt!.Value.AddDays(40);
        seed.LastModifiedRaw = seed.LastModifiedAt.Value.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        await store.SaveDetailAsync(seed, new TicketDetailResult
        {
            Ticket = seed.Ticket, Title = seed.Title, ReadAt = seed.LastModifiedAt.Value.AddDays(1), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
            Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
            { Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Rows = [["Solution", "", "Technicien synthétique", "Le routeur de la maison a été remplacé.", "", "Publique"]], Complete = true } }]
        }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");
        wanted = await store.RelaisVectorsWantedAsync(RelaisVectors.Model, default);
        Require(wanted.Where(w => !w.Current).All(w => w.Key == key) && wanted.Count(w => !w.Current) == 2, "Un ticket relu attend un nouveau vecteur, et un autre pour sa solution publiée.");
        Require((await store.RelaisClosestAsync(installation, RelaisVectors.Model, Embed("vpn"), default)).All(c => c.Key != key), "Un vecteur périmé ne classe plus rien.");
        await store.RelaisSaveVectorsAsync(RelaisVectors.Model, [new(key, false, "ancienne empreinte", Embed("vpn"))], default);
        Require((await store.RelaisVectorsWantedAsync(RelaisVectors.Model, default)).Count(w => !w.Current) == 2, "Un vecteur calculé sur l’ancien contenu n’est pas gardé.");
        index.Wake();
        await Settled(index);
        var published = await store.RelaisClosestAsync(installation, RelaisVectors.Model, Embed("routeur remplacé"), default, publicOnly: true);
        Require(published.Select(p => p.Key).SequenceEqual([key]) && index.Ready == index.Total, "La solution publiée a son propre vecteur.");
        // The published one reads the solution alone: neither the title nor the category of the ticket.
        Require(RelaisVectors.Text((await store.GetAsync(key))!, (await store.RelaisTicketsAsync(installation, [key], default))[0].Solutions, true) == "Le routeur de la maison a été remplacé.",
            "Le texte d’une audience limitée est fait des seules solutions publiées.");

        // Deleting a ticket deletes its vectors, not those of the sheets. Nothing of them leaves with an export.
        using (var direct = new SqliteConnection("Data Source=" + store.DatabasePath + ";Pooling=False"))
        {
            direct.Open();
            using var delete = direct.CreateCommand();
            delete.CommandText = "DELETE FROM ticket_library_tickets WHERE ticket_key=$key; SELECT COUNT(*) FROM ticket_library_relais_vectors WHERE source=$key";
            delete.Parameters.AddWithValue("$key", key);
            Require(Convert.ToInt64(delete.ExecuteScalar()) == 0, "Un ticket supprimé garde un vecteur.");
            delete.CommandText = "SELECT COUNT(*) FROM ticket_library_relais_vectors WHERE source LIKE 'fiche:%'";
            Require(Convert.ToInt64(delete.ExecuteScalar()) == RelaisSheets.All.Count, "Les fiches perdent leur vecteur.");
        }
        var export = Path.Combine(root, "sans-vecteurs.relais");
        await store.ExportRelaisAsync(export, installation);
        using (var exported = new SqliteConnection("Data Source=" + export + ";Mode=ReadOnly;Pooling=False"))
        {
            exported.Open();
            using var tables = exported.CreateCommand();
            tables.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name LIKE '%vector%' OR sql LIKE '%vector%'";
            Require(Convert.ToInt64(tables.ExecuteScalar()) == 0, "L’export contient les vecteurs.");
        }
        SqliteConnection.ClearAllPools();
    }

    private static async Task DescriptionsAsync(string root)
    {
        var (store, installation) = await RelaisAssistantChecks.LibraryAsync(root);
        var keys = (await store.RelaisVectorsWantedAsync(RelaisVectors.Model, default)).Take(8).Select(w => w.Key).Order(StringComparer.Ordinal).ToList();
        var rows = new List<RelaisVectorRow>();
        foreach (var key in keys) rows.Add(new(key, false, (await store.GetAsync(key))!.ContentHash, [127, 1]));
        await store.RelaisSaveVectorsAsync(RelaisVectors.Model, rows, default);
        await store.RelaisSaveDescriptionsAsync(RelaisVectors.Model, rows, default);
        using var direct = new SqliteConnection(store.ConnectionString);
        direct.Open();
        string Snapshot(string table)
        {
            using var command = direct.CreateCommand();
            command.CommandText = "SELECT * FROM " + table + " ORDER BY 1,2";
            using var reader = command.ExecuteReader();
            var data = new List<object[]>();
            while (reader.Read()) { var values = new object[reader.FieldCount]; reader.GetValues(values); data.Add(values); }
            return JsonSerializer.Serialize(data);
        }
        string[] Columns()
        {
            using var command = direct.CreateCommand();
            command.CommandText = "SELECT name FROM pragma_index_info('ticket_library_relais_vectors_model') ORDER BY seqno";
            using var reader = command.ExecuteReader();
            var names = new List<string>();
            while (reader.Read()) names.Add(reader.GetString(0));
            return names.ToArray();
        }
        string[] columns = ["model", "published", "source", "content_hash"];
        var created = Columns().SequenceEqual(columns);
        var tickets = Snapshot("ticket_library_tickets");
        var vectors = Snapshot("ticket_library_relais_vectors");
        using (var drop = direct.CreateCommand())
        {
            drop.CommandText = "DROP INDEX IF EXISTS ticket_library_relais_vectors_model";
            drop.ExecuteNonQuery();
        }
        store = new TicketLibraryStore(store.DatabasePath);
        await store.InitializeAsync();
        Require(Columns().SequenceEqual(columns), "Une base existante doit recevoir l’index des descriptions dans l’ordre modèle, audience, source, empreinte.");
        Require(created, "Une base neuve doit recevoir le même index des descriptions.");
        Require(Snapshot("ticket_library_tickets") == tickets && Snapshot("ticket_library_relais_vectors") == vectors,
            "L’ajout de l’index doit conserver intégralement les tickets et leurs vecteurs.");
        Task<List<string>> Closest(IReadOnlyList<int>? statuses = null) => store.RelaisClosestDescriptionsAsync(installation, RelaisVectors.Model, [127, 1], statuses ?? [], 100, default);
        Require((await Closest()).SequenceEqual(keys), "Seules les descriptions prêtes du modèle sont comparées.");
        // The faster path keeps every confirmation and audience boundary.
        using (var change = direct.CreateCommand())
        {
            change.CommandText = """
                UPDATE ticket_library_tickets SET document_json=json_remove(document_json,'$.confirmationId') WHERE ticket_key=$missing;
                UPDATE ticket_library_tickets SET document_json=json_set(document_json,'$.confirmedContentHash','périmée') WHERE ticket_key=$hash;
                UPDATE ticket_library_tickets SET document_json=json_set(document_json,'$.confirmationId','court') WHERE ticket_key=$id;
                UPDATE ticket_library_tickets SET detail_complete=0 WHERE ticket_key=$incomplete;
                UPDATE ticket_library_tickets SET details_current=0 WHERE ticket_key=$stale;
                UPDATE ticket_library_relais_vectors SET model='autre' WHERE source=$model AND published=2;
                DELETE FROM ticket_library_relais_vectors WHERE source=$solution AND published=2;
                """;
            foreach (var (parameter, key) in new[] { "$missing", "$hash", "$id", "$incomplete", "$stale", "$model", "$solution" }.Zip(keys)) change.Parameters.AddWithValue(parameter, key);
            change.ExecuteNonQuery();
        }
        Require((await Closest()).SequenceEqual(keys.Skip(7)) && (await Closest([6])).SequenceEqual(keys.Skip(7)) && (await Closest([2])).Count == 0,
            "Une description non confirmée, incomplète, périmée, d’un autre modèle ou remplacée par une solution doit rester exclue.");
        Require((await store.RelaisClosestDescriptionsAsync(installation + "x", RelaisVectors.Model, [127, 1], [], 100, default)).Count == 0,
            "L’index ne doit pas mélanger les installations.");
        DescriptionPlan();
    }

    private static void DescriptionPlan()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var transaction = connection.BeginTransaction())
        {
            using var seed = connection.CreateCommand();
            seed.Transaction = transaction;
            seed.CommandText = TicketLibraryStore.SchemaSql;
            seed.ExecuteNonQuery();
            TicketLibraryStore.InitializeRelaisVectors(connection, transaction);
            seed.CommandText = """
                WITH RECURSIVE numbers(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM numbers WHERE n<50000)
                INSERT INTO ticket_library_tickets(ticket_key,installation,title,status_code,document_json,seed_json,content_hash,local_revision,detail_complete,details_current,has_content)
                SELECT 'description-'||n,'installation','',6,json_object('confirmedContentHash','empreinte-'||n,'confirmationId',printf('%032d',n)),
                  '{}','empreinte-'||n,1,1,1,0 FROM numbers;
                INSERT INTO ticket_library_relais_vectors SELECT ticket_key,0,content_hash,$model,X'7F01' FROM ticket_library_tickets;
                INSERT INTO ticket_library_relais_vectors SELECT ticket_key,2,content_hash,$model,X'7F01' FROM ticket_library_tickets WHERE rowid<=8;
                ANALYZE;
                """;
            seed.Parameters.AddWithValue("$model", RelaisVectors.Model);
            seed.ExecuteNonQuery();
            transaction.Commit();
        }
        using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + TicketLibraryStore.RelaisClosestDescriptionsSql;
        command.Parameters.AddWithValue("$model", RelaisVectors.Model);
        command.Parameters.AddWithValue("$audience", 2);
        command.Parameters.AddWithValue("$installation", "installation");
        command.Parameters.AddWithValue("$statuses", 0);
        var plan = new List<string>();
        using (var reader = command.ExecuteReader()) while (reader.Read()) plan.Add(reader.GetString(3));
        var reads = plan.Where(step => step.StartsWith("SEARCH ", StringComparison.Ordinal) || step.StartsWith("SCAN ", StringComparison.Ordinal)).ToList();
        Require(reads.Count >= 2 && reads[0].Contains("SEARCH v ", StringComparison.Ordinal) && reads[0].Contains("ticket_library_relais_vectors_model", StringComparison.Ordinal)
            && reads[1].Contains("SEARCH t ", StringComparison.Ordinal) && reads[1].Contains("ticket_key=?", StringComparison.Ordinal),
            "Un index de descriptions presque vide doit partir des vecteurs disponibles : " + string.Join(" ; ", plan));
        command.CommandText = TicketLibraryStore.RelaisClosestDescriptionsSql;
        var found = new List<string>();
        using (var reader = command.ExecuteReader()) while (reader.Read()) found.Add(reader.GetString(0));
        Require(found.Order(StringComparer.Ordinal).SequenceEqual(Enumerable.Range(1, 8).Select(n => "description-" + n)),
            "Les huit descriptions prêtes doivent rester les seuls résultats parmi 50 000 tickets.");
    }

    internal static async Task BackgroundAsync(string root)
    {
        await FailedPauseAsync(Path.Combine(root, "pause-refusee"));
        var (store, _) = await RelaisAssistantChecks.LibraryAsync(root);
        // A question stops the reading at once; it goes on after the answer, from where it was.
        var calls = 0; var stopped = 0; var held = new TaskCompletionSource();
        var index = new RelaisVectorIndex(() => store, async (texts, ct) =>
        {
            if (Interlocked.Increment(ref calls) == 2)
            {
                held.SetResult();
                try { await Task.Delay(Timeout.Infinite, ct); }
                catch (OperationCanceledException) { stopped++; return null; }
            }
            return texts.Select(Embed).ToArray();
        }) { Sheets = () => [] };
        // Whoever shows the progress may fail: the reading goes on.
        var told = 0;
        index.Changed += () => { if (++told == 1) throw new InvalidOperationException("fenêtre fermée"); };
        Require(!index.Observed && !index.Paused && index.Problem.Length == 0, "Un index non lu n’annonce pas qu’il est prêt.");
        index.Wake();
        await held.Task.WaitAsync(TimeSpan.FromSeconds(60));
        // Nothing starts while a question is being answered, whoever asks.
        using (index.Pause())
        {
            await Settled(index);
            Require(stopped == 1 && index.Paused && index.Observed && index.Problem.Length == 0 && index.Ready == RelaisVectorIndex.Batch, $"Lecture interrompue inattendue : {index.Ready}.");
            using (index.Pause(forPack: true))
            {
                Require(index.PausedForPack, "La pause du moteur doit être visible pendant une installation.");
                index.Wake();
            }
            Require(!index.PausedForPack && index.Paused, "La question doit garder sa pause après l’installation.");
            await Task.Delay(200);
            Require(!index.Working && calls == 2, "La lecture ne reprend pas pendant une question.");
        }
        await Settled(index);
        Require(!index.Paused && index.Ready == index.Total && index.Total == RelaisAssistantChecks.Library.Count(t => !RelaisAdministrativeClosure.Only(t.Solution)) && told > 3, $"La lecture doit reprendre et finir : {index.Ready} / {index.Total}.");
        // Nothing is made twice.
        var after = calls;
        index.Wake();
        await Settled(index);
        Require(calls == after, "Un vecteur à jour est recalculé.");
        // Closed: nothing starts again.
        index.Close();
        index.Wake();
        Require(!index.Working, "La lecture reprend après la fermeture.");

        // Without weights or engine, nothing is made and nothing fails.
        var (other, installation) = await RelaisAssistantChecks.LibraryAsync(Path.Combine(root, "sans-poids"));
        var without = new RelaisVectorIndex(() => other, (_, _) => Task.FromResult<byte[][]?>(null));
        without.Wake();
        await Settled(without);
        Require(without.Observed && without.Problem == "unavailable" && without.Ready == 0 && without.Total == RelaisAssistantChecks.Library.Count(t => !RelaisAdministrativeClosure.Only(t.Solution)), "Sans poids, aucun vecteur et une indisponibilité explicite.");
        Require((await RelaisSearch.RankAsync(other, installation, "vpn coupé en télétravail", Embed("vpn"), false, default)).Keys.Count > 0, "Sans vecteurs, le plein texte seul.");
        // A failing engine stops this reading only.
        var fails = true;
        var failing = new RelaisVectorIndex(() => other, (texts, ct) => fails ? throw new IOException("moteur arrêté") : Vectors(texts, ct));
        failing.Wake();
        await Settled(failing);
        Require(failing.Problem == "failed" && failing.Ready == 0 && !failing.Working, "Un moteur arrêté laisse la bibliothèque comme elle est et dit son interruption.");
        fails = false;
        failing.Wake();
        await Settled(failing);
        Require(failing.Problem.Length == 0 && failing.Ready == failing.Total && failing.Total > 0, "Une reprise réussie efface l’échec précédent.");
        SqliteConnection.ClearAllPools();
    }

    private static async Task FailedPauseAsync(string root)
    {
        var (store, _) = await RelaisAssistantChecks.LibraryAsync(root);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var index = new RelaisVectorIndex(() => store, async (texts, ct) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                using var fault = ct.Register(() => throw new IOException("arrêt refusé"));
                entered.SetResult();
                await release.Task;
                ct.ThrowIfCancellationRequested();
            }
            return texts.Select(Embed).ToArray();
        }) { Sheets = () => [] };
        try
        {
            index.Wake();
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            try { using var unused = index.Pause(); throw new InvalidOperationException("Échec d’annulation perdu."); }
            catch (AggregateException error) { Require(error.InnerExceptions is [IOException], "L’échec du callback doit être conservé."); }
            Require(!index.Paused, "Une pause refusée ne doit pas laisser un bail sans propriétaire.");
            // Another caller's pause must still hold the pending wake.
            var held = index.Pause();
            using (index.Pause()) index.Wake();
            release.TrySetResult();
            await Settled(index);
            Require(index.Paused && !index.Working && calls == 1, "Une autre pause doit toujours bloquer la reprise.");
            held.Dispose();
            held.Dispose();
            await Settled(index);
            Require(!index.Paused && calls > 1 && index.Ready == index.Total && index.Total > 0,
                "Après l’échec du callback et la dernière pause, la lecture doit reprendre et finir.");
        }
        finally { index.Close(); release.TrySetResult(); await Settled(index); }
    }

    internal static async Task ExecutionAsync(string root)
    {
        await LearnedAsync(Path.Combine(root, "cache-solutions"));
        var (store, installation) = await RelaisAssistantChecks.LibraryAsync(root);
        const string question = "le tunnel du télétravail lâche";
        var states = new List<RelaisComponent>();
        var unindexed = new RelaisTalk { Vectors = Vectors };
        unindexed.Meaning.Changed = states.Add;
        var vector = await RelaisAnswer.VectorAsync(unindexed, question, default);
        Require(vector is not null && unindexed.Meaning.View is { State: "skipped", Texts: 1, Tickets: 0 }, "Produire le vecteur d’une demande ne prétend pas avoir recherché les tickets.");
        await RelaisSearch.RankAsync(store, installation, question, vector, false, default, meaningRun: unindexed.Meaning);
        Require(unindexed.Meaning.View is { State: "fallback", Tickets: 0 } && states.Any(state => state.State == "working"), "Un index encore vide est dit sans prétendre avoir utilisé BGE.");

        // A single ready ticket is used immediately; no search starts the rest of the index or waits for it.
        var first = (await store.RelaisVectorsWantedAsync(RelaisVectors.Model, default))[0];
        var (document, solutions) = (await store.RelaisTicketsAsync(installation, [first.Key], default))[0];
        await store.RelaisSaveVectorsAsync(RelaisVectors.Model, [new(first.Key, false, document.ContentHash, Embed(RelaisVectors.Text(document, solutions, false)))], default);
        var partial = new RelaisTalk { Vectors = Vectors };
        var partialVector = await RelaisAnswer.VectorAsync(partial, question, default);
        await RelaisSearch.RankAsync(store, installation, question, partialVector, false, default, meaningRun: partial.Meaning);
        Require(partial.Meaning.View is { State: "used", Tickets: 1 }
            && (await store.RelaisVectorsWantedAsync(RelaisVectors.Model, default)).Count(item => item.Current) == 1, "Un index partiel sert sans préparer les autres tickets pendant la question.");
        await IndexedAsync(store);
        var talk = new RelaisTalk { Vectors = Vectors };
        vector = await RelaisAnswer.VectorAsync(talk, question, default);
        var ranking = await RelaisSearch.RankAsync(store, installation, question, vector, false, default, meaningRun: talk.Meaning);
        Require(talk.Meaning.View is { State: "used" } used && used.Tickets == ranking.Meaning.Count && used.Tickets > 0, "Les vrais tickets comparés sont comptés pour la réponse.");
        await RelaisSearch.RankAsync(store, installation, question, vector, false, default, meaningRun: talk.Meaning);
        Require(talk.Meaning.View.Tickets == ranking.Meaning.Count, "Deux outils qui comparent les mêmes tickets ne doublent pas leur nombre.");
        await RelaisSheets.RankAsync(store, RelaisSheets.All, question, vector, default, meaningRun: talk.Meaning);
        Require(talk.Meaning.View is { State: "used" } withSheets && withSheets.Sheets == RelaisSheets.All.Count, "Les fiches comparées sont dites à part.");

        // The real OpenCode library tool, then the ordinary path, share the same request evidence.
        var tools = new RelaisLibraryTools(store, installation, talk);
        var found = await tools.RunAsync(RelaisTools.Search, JsonSerializer.SerializeToElement(new { question }), _ => { }, default);
        Require(!found.Failed && tools.Tickets.Count > 0 && talk.Meaning.View is { State: "used", Texts: 2 }, "La recherche prêtée à OpenCode utilise BGE et le dit.");
        var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "problème de vpn", "", default, talk: talk);
        Require(answer.Sources.Count > 0 && talk.Meaning.View is { State: "used", Texts: 3 }, "Le parcours habituel conserve la preuve d’usage de la même question.");
        var privateOnly = new RelaisTalk { Vectors = Vectors };
        await RelaisSearch.RankAsync(store, installation, question, vector, true, default, meaningRun: privateOnly.Meaning);
        Require(privateOnly.Meaning.View is { State: "fallback", Tickets: 0 }, "Une audience limitée ne compte jamais les vecteurs privés.");

        var failed = talk with { Vectors = (_, _) => throw new IOException("détail technique privé") };
        Require(await RelaisAnswer.VectorAsync(failed, question, default) is null && failed.Meaning.View is { State: "fallback" } fallback
            && fallback.Tickets == ranking.Meaning.Count && fallback.Detail.Contains("a comparé", StringComparison.Ordinal)
            && !fallback.Detail.Contains("privé", StringComparison.Ordinal), "Un échec dit le repli sans effacer l’usage réussi ni publier le détail de l’exception.");
        var incomplete = new RelaisTalk { Vectors = (_, _) => Task.FromResult<byte[][]?>([]) };
        Require(await RelaisAnswer.VectorAsync(incomplete, question, default) is null && incomplete.Meaning.View.State == "fallback", "Un résultat incomplet ne casse pas la question et dit le repli.");
        var absent = new RelaisTalk();
        Require(await RelaisAnswer.VectorAsync(absent, question, default) is null && absent.Meaning.View.State == "fallback", "L’absence du modèle ne passe pas pour un usage.");
        var cancelled = new RelaisTalk { Vectors = (_, ct) => Task.FromCanceled<byte[][]?>(ct) };
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        try { await RelaisAnswer.VectorAsync(cancelled, question, stop.Token); throw new InvalidOperationException("Annulation perdue."); }
        catch (OperationCanceledException) { }
        Require(cancelled.Meaning.View.State == "skipped", "Une annulation avant le calcul ne devient pas un repli vers une autre recherche.");
        var quiet = new RelaisTalk { Vectors = Vectors };
        quiet.Meaning.Changed = _ => throw new IOException("fenêtre fermée");
        Require(await RelaisAnswer.VectorAsync(quiet, question, default) is not null, "Une fenêtre fermée n’interrompt pas la recherche.");
        SqliteConnection.ClearAllPools();
    }

    private static async Task LearnedAsync(string root)
    {
        var (store, installation) = await RelaisAssistantChecks.LibraryAsync(root);
        var key = (await store.RelaisVectorsWantedAsync(RelaisVectors.Model, default))[0].Key;
        using var direct = new SqliteConnection(store.ConnectionString);
        direct.Open();
        void Change(string assignments)
        {
            using var command = direct.CreateCommand();
            command.CommandText = "UPDATE ticket_library_tickets SET " + assignments + " WHERE ticket_key=$key";
            command.Parameters.AddWithValue("$key", key);
            Require(command.ExecuteNonQuery() == 1, "Le ticket témoin du cache doit exister.");
        }
        Change("status_code=1,local_revision=local_revision+1");
        // Whatever the speed of this computer, a small library is learnt again at once.
        store.RelaisClosuresQuick = TimeSpan.FromMinutes(10);
        var closures = await store.RelaisClosuresAsync(installation, default);
        var vocabulary = await store.RelaisVocabularyAsync(installation, default);
        async Task Cached(bool changed, string message)
        {
            var nextClosures = await store.RelaisClosuresAsync(installation, default);
            var nextVocabulary = await store.RelaisVocabularyAsync(installation, default);
            Require(ReferenceEquals(closures, nextClosures) == !changed && ReferenceEquals(vocabulary, nextVocabulary) == !changed, message);
            (closures, vocabulary) = (nextClosures, nextVocabulary);
        }
        Change("title='Impression toujours bloquée',local_revision=local_revision+1");
        await Cached(false, "La révision d’un ticket ouvert ne doit pas réapprendre les solutions ni leur vocabulaire.");
        foreach (var state in new[] { "status_code=5,detail_complete=0,details_current=1", "status_code=6,detail_complete=1,details_current=0" })
        {
            Change(state + ",local_revision=local_revision+1");
            await Cached(false, "Un ticket incomplet ou périmé reste hors du cache appris.");
        }
        Change("status_code=5,detail_complete=1,details_current=1,local_revision=local_revision+1");
        await Cached(true, "L’entrée d’un ticket résolu complet et courant doit invalider le cache.");
        Change("title='Impression rétablie',local_revision=local_revision+1");
        await Cached(true, "Une modification d’un ticket appris doit toujours invalider le cache.");
        // Each eligibility boundary must invalidate on both departure and return.
        foreach (var (outside, inside) in new[] { ("status_code=2", "status_code=6"), ("detail_complete=0", "detail_complete=1"), ("details_current=0", "details_current=1") })
        {
            Change(outside);
            await Cached(true, "La sortie de l’ensemble appris doit invalider le cache : " + outside);
            Change(inside);
            await Cached(true, "Le retour dans l’ensemble appris doit invalider le cache : " + inside);
        }
        await Cached(false, "Sans changement, les deux caches doivent rester identiques.");
        // A departure and an arrival can preserve every aggregate of the eligible rows.
        using var swap = direct.CreateCommand();
        swap.CommandText = "SELECT ticket_key FROM ticket_library_tickets ORDER BY rowid LIMIT 2";
        var replacing = new List<string>();
        using (var reader = swap.ExecuteReader()) while (reader.Read()) replacing.Add(reader.GetString(0));
        swap.Parameters.AddWithValue("$left", replacing[0]);
        swap.Parameters.AddWithValue("$right", replacing[1]);
        swap.CommandText = """
            UPDATE ticket_library_tickets SET status_code=6,local_revision=2 WHERE ticket_key=$left;
            UPDATE ticket_library_tickets SET status_code=1,local_revision=1 WHERE ticket_key=$right;
            """;
        swap.ExecuteNonQuery();
        closures = await store.RelaisClosuresAsync(installation, default);
        vocabulary = await store.RelaisVocabularyAsync(installation, default);
        swap.CommandText = """
            UPDATE ticket_library_tickets SET status_code=1,local_revision=3 WHERE ticket_key=$left;
            UPDATE ticket_library_tickets SET status_code=6,local_revision=2 WHERE ticket_key=$right;
            """;
        swap.ExecuteNonQuery();
        await Cached(true, "Une entrée et une sortie simultanées doivent invalider le cache même si leurs totaux restent identiques.");
        // A large library takes seconds to learn from: its questions do not wait for each ticket that a collection changes.
        store.RelaisClosuresQuick = TimeSpan.Zero;
        Change("title='Impression reprise',status_code=5,local_revision=local_revision+1");
        Require(ReferenceEquals(await store.RelaisClosuresAsync(installation, default), closures), "Une question ne doit pas attendre qu’une grande bibliothèque soit relue.");
        store.RelaisClosuresRest = TimeSpan.Zero;
        for (var turn = 0; turn < 400 && ReferenceEquals(await store.RelaisClosuresAsync(installation, default), closures); turn++) await Task.Delay(25);
        Require(!ReferenceEquals(await store.RelaisClosuresAsync(installation, default), closures), "Les formules de clôture d’une grande bibliothèque doivent être réapprises à côté des questions.");
    }

    // What the reranker did for one question: working while a search waits for it, used once it ordered, a fallback that says why, and an
    // unavailable reranker that never erases what an earlier search of the same question did.
    internal static void RankRun()
    {
        var published = new List<RelaisComponent>();
        var run = new RelaisRankRun { Changed = published.Add };
        Require(run.View.State == "skipped" && published.Count == 0, "Un reclasseur sans recherche n’a rien fait.");
        run.Starting();
        Require(published[^1] is { State: "working", Calls: 1 }, "Une recherche qui attend le reclasseur est en cours.");
        run.Ranked(10);
        Require(published[^1] is { State: "used", Calls: 1, Texts: 10 }, "Une recherche ordonnée compte ses sources.");
        run.Unavailable("Moteur occupé.");
        Require(run.View is { State: "used", Texts: 10 }, "Un reclasseur devenu indisponible n’efface pas ce qu’il a fait.");
        run.Starting();
        run.Kept("Le reclassement a atteint son délai de 30 secondes.");
        Require(run.View is { State: "fallback", Calls: 2, Texts: 10 } && run.View.Detail.Contains("sources qu’il n’a pas classées", StringComparison.Ordinal),
            "Un repli après un reclassement dit que l’ordre est conservé pour le reste.");
        var missing = new RelaisRankRun();
        missing.Unavailable("Poids absents.");
        Require(missing.View is { State: "fallback", Calls: 0 } && missing.View.Detail.EndsWith("L’ordre de la recherche est conservé.", StringComparison.Ordinal),
            "Un reclasseur indisponible le dit.");
    }

    // The reranker of a request: the same library and the same tickets as KeptAsync, read first without it.
    internal static async Task RerankedAsync(string root)
    {
        var (store, installation) = await RelaisAssistantChecks.LibraryAsync(root);
        await IndexedAsync(store);
        const string question = "vpn coupé";
        var found = await RelaisSearch.RankAsync(store, installation, "le tunnel du télétravail lâche", Embed("le tunnel du télétravail lâche"), false, default);
        var pool = await RelaisSearch.CasesAsync(store, installation, found.Keys, question, RelaisThresholds.RerankTickets, false, default);
        Require(pool.Count > RelaisThresholds.Tickets + 1, "La bibliothèque inventée doit offrir assez de cas au reclasseur : " + pool.Count);
        var keys = pool.Select(c => c.Ticket.Document.Key).ToList();
        // Every key reads whatever its closeness, so that what changes comes from the reranker alone.
        var ranking = new RelaisRanking(keys, keys.ToDictionary(key => key, _ => .9, StringComparer.Ordinal), []);
        var plain = await RelaisSearch.ReadAsync(store, installation, ranking, question, null, false, default);
        Require(plain.Count == RelaisThresholds.Tickets && plain.Select(c => c.Ticket.Document.Key).SequenceEqual(keys.Take(RelaisThresholds.Tickets)),
            "Sans reclasseur, les premiers cas de l’ordre de recherche sont lus.");
        // The last passage of the search scores highest: the order is reversed.
        static Task<float[]?> Reverse(string asked, IReadOnlyList<string> passages, CancellationToken token)
            => Task.FromResult<float[]?>(passages.Select((text, index) => (float)(index + 1)).ToArray());
        var inverted = await RelaisSearch.ReadAsync(store, installation, ranking, question, null, false, default, Reverse);
        Require(inverted.Count == RelaisThresholds.Tickets && inverted[0].Ticket.Document.Key == pool[^1].Ticket.Document.Key,
            "Un classement qui inverse l’ordre change les cas lus.");
        var tied = await RelaisSearch.ReadAsync(store, installation, ranking, question, null, false, default,
            (_, passages, _) => Task.FromResult<float[]?>(passages.Select(_ => .5f).ToArray()));
        Require(tied.Select(c => c.Ticket.Document.Key).SequenceEqual(plain.Select(c => c.Ticket.Document.Key)), "À score égal, l’ordre de recherche départage.");
        // What the message names exactly stays first, whatever the scores say.
        var exact = ranking with { Precise = [keys[0]] };
        var head = await RelaisSearch.ReadAsync(store, installation, exact, question, null, false, default);
        Require(head[0] is { Precise: true } && head[0].Ticket.Document.Key == keys[0], "Le ticket exact est lu d’abord.");
        var moved = await RelaisSearch.ReadAsync(store, installation, exact, question, null, false, default, Reverse);
        Require(moved.Count == RelaisThresholds.Tickets && moved[0] is { Precise: true } && moved[0].Ticket.Document.Key == keys[0]
            && moved[1].Ticket.Document.Key == pool[^1].Ticket.Document.Key, "Un score ne déplace jamais ce que le message nomme exactement.");
        // Nothing else counts as a reranking: the reading is exactly the one without it.
        foreach (var broken in new Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>[]
        {
            (_, _, _) => Task.FromResult<float[]?>(null),
            (_, _, _) => Task.FromResult<float[]?>(new float[] { .5f }),
            (_, passages, _) => Task.FromResult<float[]?>(passages.Select((text, index) => index == 0 ? float.NaN : 1f).ToArray()),
            (_, _, _) => throw new InvalidDataException("Le reclasseur n’a pas confirmé les scores.")
        })
            Require((await RelaisSearch.ReadAsync(store, installation, ranking, question, null, false, default, broken)).Select(c => c.Ticket.Document.Key)
                .SequenceEqual(plain.Select(c => c.Ticket.Document.Key)), "Un reclasseur inutilisable laisse la lecture d’aujourd’hui.");
        // A stopping of the caller is not swallowed into a reranking.
        using var stop = new CancellationTokenSource();
        try
        {
            await RelaisSearch.ReadAsync(store, installation, ranking, question, null, false, stop.Token,
                (_, _, token) => { stop.Cancel(); return Task.FromCanceled<float[]?>(token); });
            throw new InvalidOperationException("Annulation perdue.");
        }
        catch (OperationCanceledException) { }
        SqliteConnection.ClearAllPools();
    }

    internal static async Task SheetsAsync(string root)
    {
        var sheets = RelaisSheets.All;
        Require(sheets.Count > 0 && sheets.Select(s => s.Key).Distinct().Count() == sheets.Count && sheets.All(s => s.Title.Length > 3 && s.Answer.Length > 20 && s.ContentHash.Length == 64),
            "Les fiches intégrées sont lisibles.");
        Require(RelaisSheets.ByWords(sheets, "comment faire une capture d’écran ?")[0].Title.Contains("capture", StringComparison.OrdinalIgnoreCase), "Les mots retrouvent une fiche.");
        Require(RelaisSheets.ByWords(sheets, "satellite orion").Count == 0 && RelaisSheets.ByWords([], "capture").Count == 0, "Aucun mot commun, aucune fiche.");
        var (store, _) = await RelaisAssistantChecks.LibraryAsync(root);
        var question = "prendre une photo de ce que je vois";
        Require((await RelaisSheets.RankAsync(store, sheets, question, null, default)).Count >= 0, "Sans vecteur, les mots seuls.");
        await IndexedAsync(store);
        Require((await RelaisSheets.RankAsync(store, sheets, question, Embed(question), default))[0] is { Closeness: > 0 } found && found.Sheet.Title.Contains("capture", StringComparison.OrdinalIgnoreCase), "Le sens retrouve une fiche.");
        // A sheet written anew is not found through the vector of the former one.
        var rewritten = RelaisSheets.Parse("""[{"titre":"Autre chose","questions":["tout autre chose"],"reponse":"Un texte qui ne parle de rien de connu ici."}]""");
        Require((await RelaisSheets.RankAsync(store, rewritten, "photo", Embed("photo"), default)).Count == 0, "Le vecteur d’une ancienne fiche ne classe rien.");
        SqliteConnection.ClearAllPools();
    }
}
