using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using GlpiPilot.Core;
using Microsoft.Data.Sqlite;

// 180,000 tickets do not fit in one six-hour job. A lot is a complete run of the application on one slice of the same corpus:
// native list, forms, real vectors, then the product's own private pack. The bench only joins these packs, row by row.
// The application imports the result, lists the 180,000 tickets again and derives every passage again from the forms
// before it accepts a vector: a lot cannot bring a passage that its form does not hold.
internal static class Lots
{
    private const string Pack = "history.sqlite";

    internal sealed record Lot(int First, int Last, int Corpus, string Fingerprint, string Commit, bool Complete, int Titles, int Forms, int Passages,
        int Readable, int Denied, long Expected, double Minutes, string Digest);

    internal static async Task ExportAsync(Session session, Options options, Report report, CorpusTruth truth, Database.Measures measures)
    {
        if (options.PackOut.Length == 0) throw new ArgumentException("--pack-out est requis pour exporter un lot.");
        var watch = Stopwatch.StartNew();
        var (titles, forms, passages) = await session.App.ScaleExportAsync(options.PackOut, default);
        var file = Path.Combine(options.PackOut, "distribution", Pack);
        var lot = new Lot(options.First, options.Last, options.Total, truth.Sha256, Environment.GetEnvironmentVariable("GITHUB_SHA") ?? "",
            titles == truth.Total && forms == truth.Readable && measures.Passages > 0 && passages == measures.Passages,
            titles, forms, passages, truth.Readable, truth.Denied, measures.Passages, Math.Round(options.EarlierMinutes + report.Elapsed.TotalMinutes, 1), Digest(file));
        File.WriteAllText(Path.Combine(options.PackOut, "lot.json"), JsonSerializer.Serialize(lot, Report.Pretty));
        report.Line("LOT", new { lot, exportSecondes = Math.Round(watch.Elapsed.TotalSeconds, 1), tailleMo = new FileInfo(file).Length / 1048576 });
        report.Check("Lot : tous les titres, aucune fiche refusée, tous les vecteurs prêts exportés par le produit",
            titles == truth.Total && forms <= truth.Readable && passages >= measures.ReadyPassages,
            $"{titles} titres, {forms}/{truth.Readable} fiches, {passages} passages exportés, {measures.ReadyPassages}/{measures.Passages} prêts");
    }

    private static string Digest(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static void Merge(Options options, Report report)
    {
        if (options.LotsIn.Length == 0 || options.PackOut.Length == 0) throw new ArgumentException("--lots et --pack-out sont requis pour assembler les lots.");
        var watch = Stopwatch.StartNew();
        var lots = new List<(Lot Lot, string File, HistoryPackInfo Info)>();
        foreach (var file in Directory.EnumerateFiles(options.LotsIn, Pack, SearchOption.AllDirectories))
        {
            var folder = Path.GetDirectoryName(file)!;
            var lot = JsonSerializer.Deserialize<Lot>(File.ReadAllText(Path.Combine(Path.GetDirectoryName(folder)!, "lot.json")), Report.Pretty)
                ?? throw new InvalidDataException("lot.json illisible : " + folder);
            var digest = Digest(file);
            if (digest != lot.Digest || File.ReadAllText(Path.Combine(folder, "history.sha256")).Trim() != digest) throw new InvalidDataException($"Empreinte du lot {lot.First}-{lot.Last} incorrecte.");
            // The product's own validation, the same one that guards an import.
            lots.Add((lot, file, TicketLibraryStore.ReadHistoryPackInfo(file)));
        }
        if (lots.Count == 0) throw new InvalidDataException("Aucun lot reçu.");
        lots.Sort((left, right) => left.Lot.First.CompareTo(right.Lot.First));
        var model = lots[0].Info;
        var stray = lots.Where(item => item.Lot.Corpus != options.Total || item.Info.Installation != model.Installation || item.Info.Scope != model.Scope
            || item.Info.Model != model.Model || item.Info.PassageModel != model.PassageModel || item.Info.Titles != item.Lot.Titles || item.Info.Bodies != item.Lot.Forms
            || item.Info.PassageCount != item.Lot.Passages || Corpus.Truth(options.Total, item.Lot.First, item.Lot.Last).Sha256 != item.Lot.Fingerprint).Select(item => $"{item.Lot.First}-{item.Lot.Last}").ToArray();
        report.Check("Fusion : lots du même corpus, du même périmètre et des mêmes modèles", stray.Length == 0, stray.Length == 0 ? $"{lots.Count} lots" : "écarts : " + string.Join(", ", stray));
        var gaps = new List<string>(); var next = 1;
        foreach (var (lot, _, _) in lots)
        {
            if (lot.First != next) gaps.Add(lot.First > next ? $"{next}-{lot.First - 1} absent" : $"{lot.First}-{next - 1} en double");
            next = Math.Max(next, lot.Last + 1);
        }
        if (next <= options.Total) gaps.Add($"{next}-{options.Total} absent");

        var target = Directory.CreateDirectory(Path.Combine(options.PackOut, "distribution")).FullName;
        var output = Path.Combine(target, Pack);
        if (File.Exists(output)) throw new IOException("Le pack assemblé existe déjà.");
        using (var merged = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = output, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString()))
        {
            merged.Open();
            void Run(string sql, params (string Name, object Value)[] values)
            {
                using var command = merged.CreateCommand();
                command.CommandText = sql; command.CommandTimeout = 0;
                foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
                command.ExecuteNonQuery();
            }
            Run("PRAGMA journal_mode=OFF; PRAGMA synchronous=OFF; PRAGMA cache_size=-600000;");
            for (var index = 0; index < lots.Count; index++)
            {
                Run("ATTACH DATABASE $path AS lot", ("$path", lots[index].File));
                if (index == 0)
                    foreach (var name in new[] { "pack_info", "pack_titles", "pack_bodies", "pack_passages" })
                    {
                        using var schema = merged.CreateCommand();
                        schema.CommandText = "SELECT sql FROM lot.sqlite_schema WHERE type='table' AND name=$name";
                        schema.Parameters.AddWithValue("$name", name);
                        Run(schema.ExecuteScalar() as string ?? throw new InvalidDataException("Table absente du lot : " + name));
                    }
                // The import follows contiguous row numbers: the titles keep the order of their identifiers.
                Run("""
                    BEGIN;
                    INSERT INTO main.pack_titles(ticket_key,seed_json,stamp,ready,vector) SELECT ticket_key,seed_json,stamp,ready,vector FROM lot.pack_titles ORDER BY rowid;
                    INSERT INTO main.pack_bodies(ticket_key,document_json) SELECT ticket_key,document_json FROM lot.pack_bodies ORDER BY rowid;
                    INSERT INTO main.pack_passages(ticket_key,hash,vector) SELECT ticket_key,hash,vector FROM lot.pack_passages ORDER BY rowid;
                    COMMIT;
                    """);
                Run("DETACH DATABASE lot");
            }
            // No lot has ever listed the whole portal. Without a date of full inventory, the application must list it again after the import.
            var info = new HistoryPackInfo(1, model.Installation, model.Scope, lots.Sum(item => item.Info.Titles), lots.Sum(item => item.Info.Bodies), lots.Sum(item => item.Info.Titles), null, null, null, model.Model)
            { PassageCount = lots.Sum(item => item.Info.PassageCount), PassageModel = model.PassageModel };
            Run("INSERT INTO main.pack_info VALUES($data)", ("$data", TicketLibraryRules.Serialize(info)));
        }
        var accepted = TicketLibraryStore.ReadHistoryPackInfo(output);
        File.WriteAllText(Path.Combine(target, "history.sha256"), Digest(output));

        // The identifiers themselves, not only their number.
        var listed = new bool[options.Total + 1]; var read = new bool[options.Total + 1]; var repeated = 0; var foreign = 0;
        using (var merged = Database.Open(output))
        using (var command = merged.CreateCommand())
        {
            command.CommandText = "SELECT json_extract(seed_json,'$.ticket.id'), ready FROM pack_titles";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!int.TryParse(reader.GetString(0), out var id) || id < 1 || id > options.Total) { foreign++; continue; }
                if (listed[id]) repeated++;
                listed[id] = true; read[id] = reader.GetInt64(1) != 0;
            }
        }
        int missing = 0, unread = 0, forbidden = 0, refused = 0;
        for (var id = 1; id <= options.Total; id++)
        {
            if (!listed[id]) { missing++; continue; }
            var denied = Corpus.Make(id, options.Total).Denied;
            if (denied) refused++;
            if (denied && read[id]) forbidden++;
            if (!denied && !read[id]) unread++;
        }
        report.Line("FUSION", new
        {
            lots = lots.Count, lotsComplets = lots.Count(item => item.Lot.Complete), titres = accepted.Titles, fiches = accepted.Bodies, passages = accepted.PassageCount, ticketsAbsents = missing, fichesNonLues = unread,
            fichesRefusees = refused, tranchesEnEcart = gaps, minutesCumulees = Math.Round(lots.Sum(item => item.Lot.Minutes)), commits = lots.Select(item => item.Lot.Commit).Distinct(),
            tailleMo = new FileInfo(output).Length / 1048576, secondes = Math.Round(watch.Elapsed.TotalSeconds)
        });
        report.Check("Fusion : aucun ticket en double, étranger au corpus ou lu malgré un refus", repeated == 0 && foreign == 0 && forbidden == 0, $"{repeated} doublons, {foreign} étrangers, {forbidden} fiches refusées présentes");
        var whole = missing == 0 && unread == 0 && gaps.Count == 0 && lots.All(item => item.Lot.Complete);
        if (options.RequireComplete) report.Check($"Fusion : les {options.Total} tickets, toutes les fiches lisibles et tous leurs passages", whole, $"{missing} absents, {unread} fiches non lues, {string.Join(" ; ", gaps)}");
        else if (!whole) report.Skip($"Fusion : les {options.Total} tickets, toutes les fiches lisibles et tous leurs passages", $"assemblage partiel voulu : {missing} absents, {unread} fiches non lues");
    }

    // Every cached form against the corpus, text by text: description, follow-ups, tasks, solutions and log of changes.
    internal static void Contents(Options options, Report report)
    {
        if (Database.Find() is not { } path) { report.Check("Contenus : base présente", false); return; }
        var watch = Stopwatch.StartNew();
        long forms = 0, descriptions = 0, followups = 0, tasks = 0, solutions = 0, lines = 0, forbidden = 0, different = 0;
        var examples = new List<string>();
        using (var connection = Database.Open(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT document_json FROM ticket_library_tickets WHERE detail_complete=1 AND details_current=1";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var document = TicketLibraryRules.Deserialize(reader.GetString(0));
                if (!int.TryParse(document.Seed.Ticket.Id, out var id) || id < 1 || id > options.Total) continue;
                var ticket = Corpus.Make(id, options.Total);
                if (ticket.Denied) { forbidden++; continue; }
                forms++;
                var sections = document.Detail?.Sections ?? [];
                string[] seen = [.. sections.Where(section => section.Kind == "timeline").SelectMany(section => section.Data.Rows).Where(row => row.Length > 3).Select(row => row[0] + " · " + RelaisVectors.Flat(row[3]))];
                string[] expected = ["Description initiale · " + RelaisVectors.Flat(ticket.Description),
                    .. ticket.Timeline.Select(entry => (entry.Kind switch { "task" => "Tâche", "solution" => "Solution", _ => "Suivi" }) + " · " + RelaisVectors.Flat(entry.Text))];
                string[] changes = [.. sections.Where(section => section.Kind == "table" && section.Name == "Historique").SelectMany(section => section.Data.Rows).Select(row => RelaisVectors.Flat(row[^1]))];
                if (!seen.SequenceEqual(expected) || options.Log && !changes.SequenceEqual(ticket.Log.Select(entry => RelaisVectors.Flat(entry.Text))))
                {
                    different++;
                    if (examples.Count < 5) examples.Add($"#{id} : {seen.Length}/{expected.Length} événements, {changes.Length}/{ticket.Log.Count} lignes d'historique");
                    continue;
                }
                descriptions++;
                followups += ticket.Timeline.Count(entry => entry.Kind == "followup");
                tasks += ticket.Timeline.Count(entry => entry.Kind == "task");
                solutions += ticket.Timeline.Count(entry => entry.Kind == "solution");
                lines += changes.Length;
            }
        }
        report.Line("CONTENUS", new { fichesComparees = forms, descriptions, suivis = followups, taches = tasks, solutions, lignesHistorique = lines, ecarts = different, fichesRefuseesPresentes = forbidden, secondes = Math.Round(watch.Elapsed.TotalSeconds) });
        report.Check("Contenus : chaque fiche en cache rend mot pour mot sa description, ses suivis, ses tâches, ses solutions et son historique", forms > 0 && different == 0, $"{forms} fiches comparées ; {string.Join(" ; ", examples)}");
        report.Check("Droits : aucune fiche refusée au profil n'est en cache", forbidden == 0, $"{forbidden} fiches");
    }

    // A real form shows dozens of short rows around its chronology. They share passages, the chronology never does.
    internal static void Rows(Report report)
    {
        static TicketDetailSection Section(string kind, string name, string[] headers, List<string[]> rows) =>
            new() { Kind = kind, Name = name, TabKey = "local:#" + name, Data = new() { Headers = [.. headers], Rows = rows, Complete = true } };
        var description = string.Join(" ", Enumerable.Repeat("Le client VPN demande sans cesse le second facteur puis coupe la connexion après quelques minutes de visioconférence.", 4));
        List<string[]> fields = [["Titre", "Le VPN coupe"], ["Description", description], .. new[] { "Type", "Statut", "Urgence", "Impact", "Priorité", "Catégorie", "Lieu", "Source", "Demandeur", "Observateur", "Technicien", "Groupe", "Entité", "Durée totale", "Échéance", "Éléments associés" }
            .Select((label, index) => new[] { label, $"Valeur fictive {index + 1}" })];
        List<string[]> timeline = [["Description initiale", "12/03/2024 09:10", "Demandeur 0007", description, "", "Publique"], ["Suivi", "12/03/2024 10:22", "Technicien 04", "Quel réseau utilisez-vous ?", "", "Publique"],
            ["Tâche", "13/03/2024 08:40", "Technicien 04", "Analyse des journaux.", "", "Publique"], ["Solution", "14/03/2024 16:05", "Technicien 04", "Profil VPN recréé, la connexion tient depuis deux jours.", "", "Publique"]];
        List<string[]> log = [.. Enumerable.Range(1, 25).Select(index => new[] { $"1{index % 10}/03/2024 10:{index:00}", "Technicien 04", $"Modification du champ numéro {index} : ancienne valeur vers nouvelle valeur" })];
        List<string[]> links = [.. Enumerable.Range(1, 12).Select(index => new[] { "Lien", $"Élément {index}", $"https://glpi-fictif.example/glpi/front/item.form.php?id={index}" })];
        var document = new TicketLibraryDocument
        {
            Key = new string('a', 64), Installation = "https://glpi-fictif.example/glpi", ContentHash = new string('b', 64), DetailComplete = true, DetailsCurrent = true,
            Seed = new() { Ticket = new("42", "https://glpi-fictif.example/glpi/front/ticket.form.php?id=42"), Title = "Le VPN coupe", Status = "Clos", StatusCode = 6 },
            Detail = new() { Sections = [Section("fields", "Champs du ticket", ["Champ", "Valeur"], fields), Section("timeline", "Traitement", ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], timeline),
                Section("table", "Historique", ["Date", "Utilisateur", "Modification"], log), Section("table", "Liens et documents", ["Type", "Nom", "Adresse"], links)] }
        };
        var passages = TicketLibraryStore.ScalePassages(document);
        var rows = fields.Count + timeline.Count + log.Count + links.Count;
        report.Line("PASSAGES_FICHE", new { lignes = rows, passages = passages.Count, solutions = passages.Count(item => item.Solution), plusLong = passages.Max(item => item.Text.Length) });
        bool Held(string text) => passages.Any(item => item.Text.Contains(RelaisVectors.Flat(text), StringComparison.Ordinal));
        report.Check("Passages : les lignes courtes d'une fiche partagent leurs vecteurs sans en perdre une",
            passages.Count <= 16 && fields.Where(row => row[0] != "Description").Concat(log).Concat(links).All(row => Held(row[^1])), $"{rows} lignes, {passages.Count} passages");
        report.Check("Passages : chaque événement de la chronologie garde le sien, seule la solution est une solution",
            timeline.Skip(1).All(row => passages.Count(item => item.Text.EndsWith(" · " + row[3], StringComparison.Ordinal)) == 1)
            && passages.Count(item => item.Solution) == 1 && passages.Single(item => item.Solution).Text.EndsWith(timeline[3][3], StringComparison.Ordinal), "");
    }

    // A simulation, and reported as such: the titles come from the real inventory, the vectors are random. It only measures how long
    // the application takes to compare a question with the passages of the whole history, before the real vectors exist.
    internal static async Task ScanAsync(Session session, Options options, Report report)
    {
        const int perTicket = 6;
        await session.TryCall("library.history.pause", new { });
        if (Database.Find() is not { } path || Database.Pass() is not { } pass) { report.Check("Balayage simulé : base présente", false); return; }
        SqliteConnection.ClearAllPools();
        var watch = Stopwatch.StartNew(); var random = new Random(180_000); var inserted = 0;
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 120 }.ToString()))
        {
            connection.Open();
            void Run(string sql, params (string Name, object Value)[] values)
            {
                using var command = connection.CreateCommand();
                command.CommandText = sql; command.CommandTimeout = 0;
                foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
                command.ExecuteNonQuery();
            }
            Run("PRAGMA synchronous=OFF; PRAGMA cache_size=-600000;");
            Run("DELETE FROM history_bge_parts WHERE run=$r; DELETE FROM history_bge_tickets WHERE run=$r;", ("$r", pass.Run));
            var tickets = new List<(string Key, string Id)>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT ticket_key,ticket_id FROM ticket_search_index_rows WHERE run_id=$r ORDER BY ordinal";
                command.Parameters.AddWithValue("$r", pass.Run);
                using var reader = command.ExecuteReader();
                while (reader.Read()) tickets.Add((reader.GetString(0), reader.GetString(1)));
            }
            foreach (var lot in tickets.Chunk(10_000))
            {
                using var transaction = connection.BeginTransaction();
                using var part = connection.CreateCommand(); using var ticket = connection.CreateCommand();
                part.Transaction = ticket.Transaction = transaction;
                part.CommandText = "INSERT INTO history_bge_parts(run,ticket_key,hash,solution,input,vector) VALUES($r,$k,$h,$s,NULL,$v)";
                ticket.CommandText = "INSERT INTO history_bge_tickets(run,ticket_key,ticket_id,revision,status,total,ready,solutions,done) VALUES($r,$k,$id,$rev,6,$n,$n,1,1)";
                part.Parameters.AddWithValue("$r", pass.Run); ticket.Parameters.AddWithValue("$r", pass.Run);
                var key = part.Parameters.Add("$k", SqliteType.Text); var hash = part.Parameters.Add("$h", SqliteType.Text);
                var solution = part.Parameters.Add("$s", SqliteType.Integer); var blob = part.Parameters.Add("$v", SqliteType.Blob);
                var owner = ticket.Parameters.Add("$k", SqliteType.Text); var id = ticket.Parameters.Add("$id", SqliteType.Text);
                ticket.Parameters.AddWithValue("$rev", new string('c', 64)); ticket.Parameters.AddWithValue("$n", perTicket);
                foreach (var row in lot)
                {
                    key.Value = owner.Value = row.Key; id.Value = row.Id;
                    for (var index = 0; index < perTicket; index++)
                    {
                        var vector = new byte[1024]; random.NextBytes(vector);
                        hash.Value = Convert.ToHexString(SHA256.HashData(vector.AsSpan(0, 64))); solution.Value = index == 0 ? 1 : 0; blob.Value = vector;
                        part.ExecuteNonQuery(); inserted++;
                    }
                    ticket.ExecuteNonQuery();
                }
                transaction.Commit();
            }
        }
        report.Line("BALAYAGE_PREPARE", new { simulation = true, passages = inserted, secondes = Math.Round(watch.Elapsed.TotalSeconds), tailleBaseMo = new FileInfo(path).Length / 1048576 });
        var question = new byte[1024]; random.NextBytes(question);
        var times = new List<long>(); var compared = 0;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            watch.Restart();
            var (items, count) = await session.App.ScaleLibrary.SearchHistoryPassagesAsync(ObjectIdentity.Installation(Portal.List), pass.Scope, question, 40, default);
            times.Add(watch.ElapsedMilliseconds); compared = count;
            if (items.Count != 40) report.Check("Balayage simulé : 40 tickets rendus", false, $"{items.Count}");
        }
        report.Line("BALAYAGE", new { simulation = true, passagesCompares = compared, millisecondes = times, memoire = Report.Memory() });
        report.Check("Balayage simulé : tout l'historique est comparé à la question", compared == inserted && inserted > 0, $"{compared}/{inserted} passages, {string.Join(" / ", times)} ms");
    }
}
