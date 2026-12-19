using System.Diagnostics;
using System.Text.Json;
using GlpiPilot.Core;
using Microsoft.Data.Sqlite;

/// <summary>A question reads of a large library what it needs: vectors, the state of the tickets, some passages. Never the document of every
/// ticket. Each is also put the former way, which read them all: the answers are the same.</summary>
internal static class RelaisScaleChecks
{
    private const string Site = "https://grande-bibliotheque.example/glpi";
    private const int Solved = 6000, Open = 240, Passages = 17_000, Titles = 33_000;
    private const string Repair = "Remplacer la courroie du lecteur Atlas.", Habit = "Dossier transmis au prestataire Orion.", LateHabit = "Passage du technicien Nordet le matin.";
    private const string FormerlyConfirmed = "t.installation=$site AND t.details_current=1 AND t.detail_complete=1 " +
        "AND json_extract(t.document_json,'$.confirmedContentHash')=t.content_hash AND length(json_extract(t.document_json,'$.confirmationId'))=32";
    private const string Found = " FROM ticket_library_fts JOIN ticket_library_chunks c ON c.chunk_id=ticket_library_fts.rowid WHERE ticket_library_fts MATCH ";

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    /// <summary>What each question reads: at most half of the former way to put it, or of the documents where that way is not put again.</summary>
    private sealed class Reads(long documents)
    {
        internal List<object> Asked { get; } = [];

        internal async Task<T> AskAsync<T>(string name, Func<Task<T>> question, long former = 0, int readers = 0)
        {
            var watch = Stopwatch.StartNew();
            var (answer, calls, pages) = await CountedAsync(question);
            Asked.Add(new { nom = name, lectures = calls, pages, avant = former, ms = watch.ElapsedMilliseconds });
            // A search among all the vectors reads them all. It reads them side by side, after one look at how many there are.
            if (readers > 0) Require(calls == readers + 1, $"{name} : {calls} lectures au lieu de {readers + 1}.");
            else Require(pages * 2 < (former > 0 ? former : documents), $"{name} : {pages} pages lues, contre {(former > 0 ? former + " auparavant" : documents + " pour toutes les fiches")}.");
            return answer;
        }

        internal static async Task<(T Answer, int Calls, long Pages)> CountedAsync<T>(Func<Task<T>> question)
        {
            var calls = 0;
            long pages = 0;
            TicketLibraryStore.Watched = (_, _, read) => { Interlocked.Increment(ref calls); Interlocked.Add(ref pages, read); };
            try
            {
                var answer = await question();
                return (answer, calls, pages);
            }
            finally { TicketLibraryStore.Watched = null; }
        }
    }

    internal static async Task RunAsync(string root)
    {
        Directory.CreateDirectory(root);
        var store = new TicketLibraryStore(Path.Combine(root, "grande-bibliotheque.db"));
        var solved = await SavedAsync(store, "1", 6);
        var open = await SavedAsync(store, "2", 2);
        var (documents, passages) = await store.Run(c =>
        {
            Fill(c, solved.Key, Solved);
            Fill(c, open.Key, Open);
            return (TicketLibraryStore.ScalarLong(c, null, "SELECT SUM(length(CAST(document_json AS BLOB)))/4096 FROM ticket_library_tickets"),
                TicketLibraryStore.ScalarLong(c, null, "SELECT COUNT(*) FROM ticket_library_chunks"));
        }, default);
        var reads = new Reads(documents);
        try
        {
            await IncidentsAsync(store, solved.Installation, reads);
            await ClosuresAsync(store, solved.Installation, reads);
            await VectorsAsync(store, solved.Installation, reads);
            await PassagesAsync(store, solved.Installation, reads);
        }
        finally
        {
            Console.WriteLine("GRANDE_BIBLIOTHEQUE " + JsonSerializer.Serialize(new { fiches = Solved + Open + 2, passages, pagesDesFiches = documents, questions = reads.Asked }));
        }
    }

    // Whether a word is rare, which tickets of some states hold the words, and which open ones hold them best.
    private static async Task IncidentsAsync(TicketLibraryStore store, string site, Reads reads)
    {
        string[] patterns = ["\"agent\"", "\"ecran\"*", "\"voyant\" OR \"lampe\"", "\"pupitre\"", "\"introuvable\""];
        var exact = new List<int>();
        var counting = (await FormerAsync(store, "SELECT CAST(COUNT(*) AS TEXT) FROM ticket_library_tickets t WHERE " + FormerlyConfirmed, ("$site", site))).Pages;
        foreach (var pattern in patterns)
        {
            var (count, pages) = await FormerAsync(store, "SELECT CAST(COUNT(DISTINCT c.ticket_key) AS TEXT)" + Found.Replace(" WHERE ", " JOIN ticket_library_tickets t ON t.ticket_key=c.ticket_key WHERE ") +
                "$term AND " + FormerlyConfirmed, ("$site", site), ("$term", pattern));
            exact.Add(int.Parse(count[0]));
            counting += pages;
        }
        Require(exact[0] == Solved + Open && exact[1] > 500 && exact[2] > 300 && exact[3] == Open && exact[4] == 0, "Mots de la bibliothèque inattendus : " + string.Join(", ", exact));
        var all = await store.IncidentTermCountsAsync(site, patterns, default);
        Require(all.Total == Solved + Open + 2 && all.Counts.SequenceEqual(exact), $"Décompte complet : {all.Total}, {string.Join(", ", all.Counts)}.");
        var rare = await reads.AskAsync("mots rares", () => store.IncidentTermCountsAsync(site, patterns, default, _ => 250), counting);
        Require(rare.Total == all.Total && rare.Counts.SequenceEqual(exact.Select(n => Math.Min(n, 251))), "Un mot courant se compte jusqu’à ce qu’il le soit : " + string.Join(", ", rare.Counts));

        foreach (var states in new int[][] { [1, 2, 3, 4], [], [6] })
        {
            var mask = states.Aggregate(0, (sum, code) => sum | 1 << code);
            var (former, before) = await FormerAsync(store, "WITH hits AS (" + string.Join(" UNION ALL ", patterns.Select((_, i) => "SELECT DISTINCT c.ticket_key" + Found + "$term" + i)) +
                ") SELECT h.ticket_key FROM hits h JOIN ticket_library_tickets t ON t.ticket_key=h.ticket_key WHERE " + FormerlyConfirmed +
                " AND ($statuses=0 OR ($statuses & (1 << t.status_code)) != 0) GROUP BY h.ticket_key ORDER BY COUNT(*) DESC,h.ticket_key LIMIT 100",
                [("$site", site), ("$statuses", mask), .. patterns.Select((pattern, i) => ("$term" + i, (object?)pattern))]);
            var found = await reads.AskAsync("fiches candidates, états " + string.Join("", states), () => store.IncidentCandidateKeysAsync(site, patterns, states, default), before);
            Require(former.Count == 100 && found.SequenceEqual(former), $"Fiches candidates différentes pour les états « {string.Join(", ", states)} ».");
        }

        var (literal, ranking) = await FormerAsync(store, "WITH hits AS MATERIALIZED (SELECT c.ticket_key,bm25(ticket_library_fts) AS score" + Found + "$any), every AS MATERIALIZED (SELECT DISTINCT c.ticket_key" + Found + "$all) " +
            "SELECT t.ticket_key FROM ticket_library_tickets t WHERE " + FormerlyConfirmed + " AND t.status_code IN (1,2,3,4) AND t.ticket_key IN (SELECT ticket_key FROM hits) " +
            "ORDER BY t.ticket_key IN (SELECT ticket_key FROM every) DESC,(SELECT MIN(h.score) FROM hits h WHERE h.ticket_key=t.ticket_key),t.title COLLATE NOCASE,t.ticket_key LIMIT 10",
            ("$site", site), ("$any", "\"pupitre\" OR \"voyant\" OR \"agent\""), ("$all", "\"pupitre\" AND \"voyant\" AND \"agent\""));
        var best = await reads.AskAsync("mots exacts", () => store.IncidentLiteralKeysAsync(site, "pupitre voyant agent", [1, 2, 3, 4], 10, default), ranking);
        Require(best.Count == 10 && best.SequenceEqual(literal), "Les fiches ouvertes qui disent exactement la demande ont changé d’ordre.");
    }

    // The habits of closing are learnt from a part of a large library: the one of every year, the one of the last weeks, and a true repair kept.
    private static async Task ClosuresAsync(TicketLibraryStore store, string site, Reads reads)
    {
        static string[] Words(string text) => TicketLibraryResolutionService.RelaisContentWords(text);
        var learnt = await reads.AskAsync("habitudes de clôture", () => store.RelaisClosuresAsync(site, default));
        Require(learnt.Tickets == TicketLibraryStore.ClosureTickets, $"{learnt.Tickets} fiches lues au lieu de {TicketLibraryStore.ClosureTickets}.");
        Require(learnt.Generic.SetEquals([RelaisClosures.Key(Words(Habit)), RelaisClosures.Key(Words(LateHabit))]), "Habitudes apprises : " + string.Join(" ; ", learnt.Generic));
        Require(learnt.Documents(Words(Repair), Words("Lecteur Atlas bloqué").ToHashSet(StringComparer.Ordinal)), "Une réparation répétée reste une solution.");
        // One more solved ticket does not start it all over again.
        await SavedAsync(store, "3", 6);
        Require(ReferenceEquals(learnt, await store.RelaisClosuresAsync(site, default)), "Une fiche résolue de plus ne fait pas tout relire.");
        var vocabulary = await reads.AskAsync("vocabulaire", () => store.RelaisVocabularyAsync(site, default));
        Require(vocabulary.Tickets == RelaisVocabulary.Sample, $"{vocabulary.Tickets} fiches pour le vocabulaire.");
    }

    // Few vectors among many tickets: the work is that of the vectors.
    private static async Task VectorsAsync(TicketLibraryStore store, string site, Reads reads)
    {
        var question = Question();
        var rows = await store.Run(c =>
        {
            const string Put = "INSERT INTO ticket_library_relais_vectors(source,published,content_hash,model,vector) SELECT ticket_key,$audience,content_hash,$model,randomblob(1024) FROM ticket_library_tickets WHERE ";
            TicketLibraryStore.Execute(c, null, Put + "status_code=6 ORDER BY rowid LIMIT 300", ("$audience", 0), ("$model", RelaisVectors.Model));
            TicketLibraryStore.Execute(c, null, Put + "status_code=2 OR rowid%50=0", ("$audience", 2), ("$model", RelaisVectors.Model));
            using var command = TicketLibraryStore.Command(c, null, "SELECT v.source,v.published,t.status_code,v.vector FROM ticket_library_relais_vectors v JOIN ticket_library_tickets t ON t.ticket_key=v.source");
            using var reader = command.ExecuteReader();
            var kept = new List<(string Key, long Audience, long Status, double Score)>();
            while (reader.Read()) kept.Add((reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), RelaisVectors.Cosine(question, reader.GetFieldValue<byte[]>(3))));
            return kept.OrderByDescending(row => row.Score).ThenBy(row => row.Key, StringComparer.Ordinal).ToList();
        }, default);
        var closest = await reads.AskAsync("solutions proches", () => store.RelaisClosestAsync(site, RelaisVectors.Model, question, default));
        Require(closest.Count == 300 && closest.Select(hit => hit.Key).SequenceEqual(rows.Where(row => row.Audience == 0).Select(row => row.Key)), "Solutions proches différentes.");
        var described = await reads.AskAsync("descriptions proches", () => store.RelaisClosestDescriptionsAsync(site, RelaisVectors.Model, question, [1, 2, 3, 4], 30, default));
        Require(described.SequenceEqual(rows.Where(row => row.Audience == 2 && row.Status == 2).Take(30).Select(row => row.Key)), "Descriptions proches différentes.");
    }

    // All the passages and all the titles are compared, by several readers: the same tickets come out as from one list sorted whole.
    private static async Task PassagesAsync(TicketLibraryStore store, string site, Reads reads)
    {
        const string Scope = "grande-bibliotheque";
        var question = Question();
        var pass = await store.OpenHistoryAsync("grande-source", site, Scope, default);
        var seed = TicketLibraryRules.Serialize(new TicketLibrarySeed { Ticket = new("1", Site + "/front/ticket.form.php?id=1"), Title = "Modèle 1", StatusCode = 6, Status = "Clos" });
        var (passages, titles) = await store.Run(c =>
        {
            using var tx = c.BeginTransaction();
            (string, object?)[] run = [("$run", pass.Run), ("$scope", Scope), ("$model", RelaisVectors.Model), ("$seed", seed), ("$passages", Passages), ("$titles", Titles)];
            TicketLibraryStore.Execute(c, tx, """
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<$passages)
                INSERT INTO history_queue(run,ticket_key,stamp,seen,priority,pending) SELECT $run,printf('passage-%06d',i),'','',0,1 FROM n;
                INSERT INTO history_bge_tickets(run,ticket_key,ticket_id,revision,status,total,ready,solutions,done)
                    SELECT run,ticket_key,ltrim(substr(ticket_key,9),'0'),'1',6,1,1,0,0 FROM history_queue WHERE run=$run;
                INSERT INTO history_bge_parts(run,ticket_key,hash,solution,vector) SELECT run,ticket_key,'a',rowid%4=0,randomblob(1024) FROM history_queue WHERE run=$run;
                INSERT INTO history_bge_parts(run,ticket_key,hash,solution,vector) SELECT run,ticket_key,'b',0,randomblob(1024) FROM history_queue WHERE run=$run AND rowid%3=0;
                WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i+1 FROM n WHERE i<$titles-1)
                INSERT INTO ticket_search_index_rows(run_id,ordinal,ticket_key,ticket_id,title,category,metadata,text_hash,seed_json,embedded)
                    SELECT $run,i,printf('titre-%06d',i),i+1,'','','','a',$seed,1 FROM n;
                INSERT INTO ticket_search_index_vectors(scope,ticket_key,text_hash,model,vector)
                    SELECT $scope,ticket_key,'a',$model,randomblob(1024) FROM ticket_search_index_rows WHERE run_id=$run;
                """, run);
            tx.Commit();
            var comparison = new RelaisVectors.IndexQuery(question);
            List<(string Key, bool Solution, double Score)> Scored(string sql)
            {
                using var command = TicketLibraryStore.Command(c, null, sql, ("$run", pass.Run), ("$scope", Scope));
                using var reader = command.ExecuteReader();
                var scored = new List<(string Key, bool Solution, double Score)>();
                while (reader.Read()) scored.Add((reader.GetString(0), reader.GetBoolean(1), comparison.Compare(reader.GetFieldValue<byte[]>(2))));
                return scored;
            }
            return (Scored("SELECT ticket_key,solution,vector FROM history_bge_parts WHERE run=$run"), Scored("SELECT ticket_key,0,vector FROM ticket_search_index_vectors WHERE scope=$scope"));
        }, default);
        static double Priority((string Key, bool Solution, double Score) part) => part.Score + (part.Solution ? .03 : 0);
        var expected = passages.Where(part => part.Score > 0).GroupBy(part => part.Key).Select(parts => parts.MaxBy(Priority))
            .OrderByDescending(Priority).ThenBy(part => part.Key, StringComparer.Ordinal).Take(40).ToList();
        var (hits, compared) = await reads.AskAsync("passages par le sens", () => store.SearchHistoryPassagesAsync(site, Scope, question, 40, default), readers: 4);
        Require(compared == passages.Count && hits.Select(hit => (hit.Key, hit.Solution, hit.Score)).SequenceEqual(expected), $"Passages différents, {compared} comparés sur {passages.Count}.");
        // A ticket left out by the caller leaves its place to the next one.
        var without = await store.SearchHistoryPassagesAsync(site, Scope, question, 39, default, new HashSet<string> { hits[0].Id });
        Require(without.Items.Select(hit => hit.Key).SequenceEqual(hits.Skip(1).Select(hit => hit.Key)), "Une fiche écartée laisse sa place à la suivante.");
        var (named, read) = await reads.AskAsync("titres par le sens", () => store.SearchTicketIndexMeaningAsync(pass.Run, Scope, question, 30, default), readers: 2);
        Require(read == Titles && named.Select(hit => hit.Key).SequenceEqual(titles.Where(title => title.Score > 0).OrderByDescending(title => title.Score).ThenBy(title => title.Key, StringComparer.Ordinal).Take(30).Select(title => title.Key)),
            $"Titres différents, {read} comparés sur {Titles}.");
    }

    private static byte[] Question()
    {
        var random = new Random(180_000);
        return RelaisVectors.Pack(Enumerable.Range(0, 1024).Select(_ => (float)(random.NextDouble() * 2 - 1)).ToArray());
    }

    private static async Task<(List<string> Rows, long Pages)> FormerAsync(TicketLibraryStore store, string sql, params (string Name, object? Value)[] parameters)
    {
        var (rows, _, pages) = await Reads.CountedAsync(() => store.Run(c =>
        {
            using var command = TicketLibraryStore.Command(c, null, sql, parameters);
            using var reader = command.ExecuteReader();
            var found = new List<string>();
            while (reader.Read()) found.Add(reader.GetString(0));
            return found;
        }, default));
        return (rows, pages);
    }

    private static async Task<TicketLibraryDocument> SavedAsync(TicketLibraryStore store, string id, int status)
    {
        var date = new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);
        var seed = new TicketLibrarySeed
        {
            Ticket = new(id, Site + "/front/ticket.form.php?id=" + id), Title = "Modèle " + id, StatusCode = status, Status = status == 6 ? "Clos" : "En cours",
            LastModifiedRaw = "2026-03-02 09:00:00", LastModifiedAt = date, LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = date.AddHours(1)
        };
        var rows = new List<string[]> { new[] { "Description initiale", "", "", "Modèle de fiche.", "", "" } };
        if (status == 6) rows.Add(["Solution", "", "", "Modèle de solution.", "", ""]);
        await store.SaveDetailAsync(seed, new TicketDetailResult
        {
            Ticket = seed.Ticket, Title = seed.Title, ReadAt = date.AddHours(1), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
            Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
            { Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Rows = rows, Complete = true } }]
        }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "synthetique");
        return await store.GetAsync(TicketLibraryRules.Key(seed.Ticket)) ?? throw new InvalidOperationException("Fiche modèle absente.");
    }

    // Copies of one confirmed ticket, with the weight of a real one. Their titles share six subjects and a family of one repair in five.
    private static void Fill(SqliteConnection c, string model, int count)
    {
        using var tx = c.BeginTransaction();
        TicketLibraryStore.Execute(c, tx, """
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<$count)
            INSERT INTO ticket_library_tickets(ticket_key,installation,title,status_code,document_json,seed_json,content_hash,local_revision,
                central_revision,detail_complete,details_current,has_content)
            SELECT t.ticket_key||printf('-%05d',i),t.installation,CASE WHEN i%5=0 THEN 'Lecteur Atlas bloqué' ELSE
                CASE i%6 WHEN 0 THEN 'VPN lent' WHEN 1 THEN 'Imprimante en panne' WHEN 2 THEN 'Écran noir' WHEN 3 THEN 'Messagerie bloquée'
                    WHEN 4 THEN 'Badge refusé' ELSE 'Clavier muet' END END,
                t.status_code,json_set(t.document_json,'$.remplissage',$text),t.seed_json,t.content_hash,1,0,1,1,1
            FROM n CROSS JOIN ticket_library_tickets t ON t.ticket_key=$model;
            INSERT INTO ticket_library_chunks(ticket_key,citation_json,body)
            SELECT k.ticket_key,m.citation_json,CASE WHEN json_extract(m.citation_json,'$.isSolution')=1
                THEN CASE WHEN k.i%5=0 THEN $repair WHEN k.i>5400 THEN $late ELSE $habit END
                ELSE CASE k.status_code WHEN 2 THEN 'Le pupitre de l’agent reste muet.' ELSE 'Le poste de l’agent ne démarre plus.' END ||
                    CASE WHEN k.i%7=0 THEN ' Écran noir.' ELSE '' END || CASE k.i%11 WHEN 0 THEN ' Voyant orange.' WHEN 1 THEN ' Lampe éteinte.' ELSE '' END END
            FROM (SELECT ticket_key,status_code,CAST(substr(ticket_key,-5) AS INTEGER) AS i FROM ticket_library_tickets
                WHERE substr(ticket_key,1,length($model)+1)=$model||'-') k CROSS JOIN ticket_library_chunks m ON m.ticket_key=$model;
            """, ("$count", count), ("$model", model), ("$text", new string('x', 12_000)), ("$repair", Repair), ("$habit", Habit), ("$late", LateHabit));
        tx.Commit();
    }
}
