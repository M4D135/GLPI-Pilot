using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using GlpiPilot.Core;
using Microsoft.Data.Sqlite;

/// <summary>A large library of invented tickets with random vectors: every solved ticket is compared, and how long it takes. One minute.</summary>
internal static class RelaisVolumeChecks
{
    private const string Installation = "https://essai.example";
    private const double MaximumSeconds = 3;
    // What a large helpdesk has open at once.
    private const int Open = 3000;

    internal static async Task RunAsync(string root, int tickets)
    {
        Directory.CreateDirectory(root);
        var store = new TicketLibraryStore(Path.Combine(root, "volume.db"));
        await store.InitializeAsync();
        var watch = Stopwatch.StartNew();
        Fill(store.DatabasePath, tickets);
        Print("bibliothèque de " + tickets + " tickets résolus, " + new FileInfo(store.DatabasePath).Length / 1048576 + " Mo, préparée", watch.Elapsed);

        // The closing habits are read from every solution. A collection changes a ticket every second: the next question does not read them all again.
        watch.Restart();
        var closures = await store.RelaisClosuresAsync(Installation, default);
        Print("formules de clôture · première question", watch.Elapsed);
        Sql(store.DatabasePath, "UPDATE ticket_library_tickets SET title='Ticket relu' WHERE rowid=1");
        watch.Restart();
        var kept = await store.RelaisClosuresAsync(Installation, default);
        Print("formules de clôture · pendant une collecte", watch.Elapsed);
        if (closures.Generic.Count == 0 || !ReferenceEquals(kept, closures) && tickets >= 100000) throw new InvalidOperationException("Les formules de clôture sont relues à chaque ticket collecté.");

        foreach (var ready in new[] { false, true })
        {
            Sql(store.DatabasePath, "UPDATE relais_words_state SET ready=" + (ready ? "1" : "0"));
            foreach (var turn in new[] { "première", "suivante" })
            {
                // One ticket at each end and one in the middle: a sample, or a cut, would miss them.
                foreach (var place in new[] { 1, tickets / 2, tickets })
                {
                    var question = Vector(place);
                    var how = (ready ? "table étroite" : "table des tickets") + ", " + turn + " question";
                    watch.Restart();
                    var closest = await store.RelaisClosestAsync(Installation, RelaisVectors.Model, question, default);
                    var meaning = watch.Elapsed;
                    if (closest.Count != tickets || closest[0].Key != Key(place)) throw new InvalidOperationException($"Tickets regardés : {closest.Count} sur {tickets}.");
                    watch.Restart();
                    var described = await store.RelaisClosestDescriptionsAsync(Installation, RelaisVectors.Model, question, [5, 6], 60, default);
                    var problem = watch.Elapsed;
                    if (described[0] != Key(place)) throw new InvalidOperationException("La description la plus proche n’est pas trouvée.");
                    watch.Restart();
                    var words = await store.RelaisCandidateKeysAsync(Installation, TicketLibraryResolutionService.RelaisFts("mot7 mot31 mot212 repere" + place), default);
                    var literal = watch.Elapsed;
                    if (ready && words[0] != Key(place)) throw new InvalidOperationException("Le mot rare ne place pas son ticket en tête.");
                    if (place != tickets) continue;
                    watch.Restart();
                    await store.RelaisSpelledAsync("les nouveaux postes ne trouvent plus limprimante ni le partge comun depuis lundy matin", default);
                    if (ready) Print("fautes de frappe · " + how, watch.Elapsed);
                    watch.Restart();
                    var open = await store.RelaisOpenTicketsAsync(Installation, RelaisVectors.Model, Vector(tickets + 1), default);
                    if (open.Count != Open || open.MaxBy(item => item.Closeness).Key != Key(tickets + 1)) throw new InvalidOperationException($"Tickets ouverts regardés : {open.Count} sur {Open}.");
                    Print("tickets encore ouverts · " + how, watch.Elapsed);
                    Print("sens · " + how, meaning); Print("problème · " + how, problem); Print("mots · " + how, literal);
                    if (ready && turn == "suivante" && (meaning + problem + literal).TotalSeconds > MaximumSeconds) throw new InvalidOperationException("La recherche dépasse " + MaximumSeconds + " s sur une grande bibliothèque.");
                }
            }
        }
    }

    private static void Print(string what, TimeSpan time) => Console.WriteLine("TRACE volume · " + what + " · " + time.TotalMilliseconds.ToString("F0", CultureInfo.InvariantCulture) + " ms");
    private static string Key(int place) => Convert.ToHexString(SHA256.HashData(BitConverter.GetBytes(place)));
    private static byte[] Vector(int place) { var bytes = new byte[1024]; new Random(place).NextBytes(bytes); return bytes; }

    private static void Fill(string path, int tickets)
    {
        using var db = new SqliteConnection("Data Source=" + path + ";Pooling=False");
        db.Open();
        using (var fast = db.CreateCommand())
        {
            // The queues of the background work are not what is measured.
            fast.CommandText = "PRAGMA synchronous=OFF;PRAGMA journal_mode=OFF;DROP TRIGGER relais_vector_input_ai;DROP TRIGGER relais_vector_ready_ai";
            // One solution in five says nothing of what was done.
            fast.ExecuteNonQuery();
        }
        using var tx = db.BeginTransaction();
        using var insert = db.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT INTO ticket_library_tickets(ticket_key,installation,title,status_code,document_json,seed_json,content_hash,local_revision,central_revision,detail_complete,details_current,has_content)
              VALUES($key,$site,'Ticket',5,$json,'{}',$key,1,0,1,1,1);
            INSERT INTO relais_words_ticket(row_id,ticket_key,installation,status_code,content_hash) VALUES($place,$key,$site,5,$key);
            INSERT INTO relais_words(rowid,title,problem,solution,other) VALUES($place,$title,$problem,$solution,$other);
            INSERT INTO ticket_library_relais_vectors VALUES($key,0,$key,$model,$vector),($key,2,$key,$model,$vector);
            INSERT INTO ticket_library_chunks(ticket_key,citation_json,body) VALUES($key,'{"isSolution":true,"section":"Traitement","sectionKey":"timeline","row":1}',CASE WHEN $place%5=0 THEN 'Voir la procédure habituelle du service' ELSE $solution END);
            """;
        foreach (var name in new[] { "$key", "$json", "$title", "$problem", "$solution", "$other", "$vector" }) insert.Parameters.AddWithValue(name, "");
        insert.Parameters.AddWithValue("$site", Installation); insert.Parameters.AddWithValue("$model", RelaisVectors.Model);
        var row = insert.Parameters.Add("$place", SqliteType.Integer);
        var random = new Random(1);
        // Few words come back often, most of them rarely, as in a language.
        string Words(int count) => string.Join(' ', Enumerable.Range(0, count).Select(_ => "mot" + ((int)Math.Pow(20000, random.NextDouble())).ToString(CultureInfo.InvariantCulture)));
        for (var place = 1; place <= tickets; place++)
        {
            var key = Key(place);
            var (title, problem, solution, other) = (Words(6), Words(40), Words(20) + " repere" + place, Words(60));
            insert.Parameters["$key"].Value = key; row.Value = place; insert.Parameters["$vector"].Value = Vector(place);
            insert.Parameters["$title"].Value = title; insert.Parameters["$problem"].Value = problem;
            insert.Parameters["$solution"].Value = solution; insert.Parameters["$other"].Value = other;
            // The length of a real document: its follow-ups and its fields fill several pages.
            insert.Parameters["$json"].Value = $$"""{"confirmedContentHash":"{{key}}","confirmationId":"{{new string('a', 32)}}","text":"{{string.Concat(Enumerable.Repeat(problem + solution + other, 5))}}"}""";
            insert.ExecuteNonQuery();
        }
        // The open tickets come last, as those that were just opened.
        insert.CommandText = """
            INSERT INTO ticket_library_tickets(ticket_key,installation,title,status_code,document_json,seed_json,content_hash,local_revision,central_revision,detail_complete,details_current,has_content)
              VALUES($key,$site,$title,1+$place%4,$json,'{}',$key,1,0,1,1,1);
            INSERT INTO ticket_library_relais_vectors VALUES($key,2,$key,$model,$vector);
            """;
        for (var place = tickets + 1; place <= tickets + Open; place++)
        {
            insert.Parameters["$key"].Value = Key(place); row.Value = place; insert.Parameters["$vector"].Value = Vector(place); insert.Parameters["$title"].Value = Words(6);
            insert.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private static void Sql(string path, string sql)
    {
        using var db = new SqliteConnection("Data Source=" + path + ";Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql; command.ExecuteNonQuery();
    }
}
