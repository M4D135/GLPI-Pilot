using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Data.Sqlite;

// Interruption, resumption, shifted pages, changing totals, server failures, offline search and
// incremental updates, on the real application and its own cache. The checks read the requests
// received by the simulated GLPI and the rows of the local database, never the progress panel alone.
internal static class Resilience
{
    // Four native pages: three full ones and a short one.
    internal const int Total = 3300;
    private const string Root = "GLPI_PILOT_TEST_ROOT";

    private sealed class Trace
    {
        private readonly List<(string Kind, int Value)> _seen = [];
        internal Action<string, int>? Next { get; set; }
        internal Trace(Portal portal) => portal.Observed = (kind, value) => { lock (_seen) _seen.Add((kind, value)); Next?.Invoke(kind, value); };
        internal int Mark() { lock (_seen) return _seen.Count; }
        internal int[] Since(int mark, string kind) { lock (_seen) return [.. _seen.Skip(mark).Where(item => item.Kind == kind).Select(item => item.Value)]; }
    }

    internal sealed record Snapshot(string Run, int Titles, int Next, string Pass, bool Scanning, string LastFull,
        HashSet<int> Listed, HashSet<int> Confirmed, HashSet<int> Staged, HashSet<int> Current);

    private static string List(IEnumerable<int> values, int limit = 12)
    {
        var all = values.ToArray();
        return string.Join(", ", all.Take(limit)) + (all.Length > limit ? $"… ({all.Length})" : "");
    }

    internal static Snapshot? Read()
    {
        if (Database.Find() is not { } path) return null;
        try
        {
            if (Database.Pass() is not { } pass) return null;
            using var connection = Database.Open(path);
            HashSet<int> Ids(string sql)
            {
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                command.Parameters.AddWithValue("$r", pass.Run);
                using var reader = command.ExecuteReader();
                var ids = new HashSet<int>();
                while (reader.Read())
                    if (!reader.IsDBNull(0) && int.TryParse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture), out var id)) ids.Add(id);
                return ids;
            }
            using var select = connection.CreateCommand();
            select.CommandText = "SELECT data FROM history_pass WHERE run=$r";
            select.Parameters.AddWithValue("$r", pass.Run);
            using var data = JsonDocument.Parse(select.ExecuteScalar() as string ?? "{}");
            var cursor = Stages.Part(data.RootElement, "cursor");
            return new(pass.Run, (int)Database.Scalar(connection, "SELECT COUNT(*) FROM ticket_search_index_rows WHERE run_id=$r", ("$r", pass.Run)),
                Stages.Int(cursor, "nextStart"), Stages.Text(cursor, "runId"), cursor.ValueKind == JsonValueKind.Object, Stages.Text(data.RootElement, "lastFull"),
                Ids("SELECT ticket_id FROM ticket_search_index_rows WHERE run_id=$r"),
                Ids("SELECT i.ticket_id FROM history_queue q JOIN ticket_search_index_rows i ON i.run_id=q.run AND i.ticket_key=q.ticket_key WHERE q.run=$r AND q.pending=0"),
                Ids("SELECT i.ticket_id FROM ticket_history_stage s JOIN ticket_search_index_rows i ON i.ticket_key=s.ticket_key WHERE i.run_id=$r"),
                Ids("SELECT json_extract(document_json,'$.seed.ticket.id') FROM ticket_library_tickets WHERE details_current=1 AND detail_complete=1 AND $r<>''"));
        }
        catch (SqliteException) { return null; }
    }

    // The weekly inventory is brought forward by moving its date in the cache: the clock of the runner stays untouched.
    private static void AgeFullPass()
    {
        var options = new SqliteConnectionStringBuilder { DataSource = Database.Find()!, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 60 };
        using var connection = new SqliteConnection(options.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE history_pass SET data=json_set(data,'$.lastFull',$old)";
        command.Parameters.AddWithValue("$old", DateTimeOffset.UtcNow.AddDays(-8).ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
    }

    private static async Task<JsonElement> UntilAsync(Session session, Func<JsonElement, bool> done, double seconds, bool resume = true)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var state = await session.Call("library.history.get", new { });
            if (done(state) || watch.Elapsed.TotalSeconds >= seconds) return state;
            if (resume && !Stages.Flag(state, "running")) await session.Call("library.history.resume", new { });
            await Task.Delay(300);
        }
    }

    // Child process of the first scenario: it synchronizes until its parent kills it.
    internal static async Task<int> VictimAsync(Options options, Report report)
    {
        using var writer = new StreamWriter(new FileStream(options.Trace, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
        var gate = new object();
        var portal = new Portal(options.Total, options.Log) { Observed = (kind, value) => { lock (gate) writer.WriteLine($"{kind} {value}"); } };
        Environment.SetEnvironmentVariable(Stages.Pace, options.DelayMs.ToString(CultureInfo.InvariantCulture));
        await using var session = await Session.OpenAsync(portal, options, report);
        await session.Call("library.history.resume", new { });
        await Task.Delay(TimeSpan.FromMinutes(5));
        return 3;
    }

    private static string[] Requests(string path)
    {
        try
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        catch (IOException) { return []; }
    }

    private static async Task<Snapshot?> KilledAsync(Options options, Report report)
    {
        var trace = Path.Combine(options.Out, "arret-brutal-requetes.txt");
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        foreach (var argument in new[] { "--stages", "victim", "--total", Total.ToString(CultureInfo.InvariantCulture), "--delay-ms", options.DelayMs.ToString(CultureInfo.InvariantCulture),
            "--trace", trace, "--out", Path.Combine(options.Out, "arret-brutal") }) start.ArgumentList.Add(argument);
        var watch = Stopwatch.StartNew();
        using var victim = Process.Start(start) ?? throw new InvalidOperationException("Processus à interrompre non démarré.");
        var reached = false;
        while (!victim.HasExited && watch.Elapsed.TotalMinutes < 3 && !reached)
        {
            reached = Requests(trace).Contains("inventaire 2000");
            if (!reached) await Task.Delay(20);
        }
        if (!victim.HasExited) victim.Kill(entireProcessTree: true);
        await victim.WaitForExitAsync();
        var kept = Read();
        report.Line("ARRET_BRUTAL", new { secondes = Math.Round(watch.Elapsed.TotalSeconds, 1), pageDemandee = reached, titres = kept?.Titles, prochaineLigne = kept?.Next });
        report.Check("Arrêt brutal pendant l'inventaire : les pages déjà lues restent enregistrées",
            reached && kept is { Next: >= 1000 } && kept.Titles == kept.Next, $"{kept?.Titles} titres, reprise prévue à la ligne {kept?.Next}");
        return kept;
    }

    internal static async Task RunAsync(Options options, Report report)
    {
        Environment.SetEnvironmentVariable(Stages.Pace, options.DelayMs.ToString(CultureInfo.InvariantCulture));
        var kept = await KilledAsync(options, report);
        var portal = new Portal(Total, options.Log);
        var trace = new Trace(portal);
        var closed = await ResumedAsync(portal, trace, options, report, kept);
        await ReopenedAsync(portal, trace, options, report, closed);
        await ShiftedAsync(portal, trace, options, report);
        await BrokenPageAsync(options, report);
        await RefusedInRowAsync(options, report);
        await CrowdedAsync(report);
        report.Line("PORTAIL_REPRISE", portal.Counters());
        Environment.SetEnvironmentVariable(Stages.Pace, null);
    }

    // A private pack brings up to 180,000 forms at once, and the list of what the search by meaning has to read is then rebuilt lot after lot.
    // Meanwhile the synchronisation and the person go on writing: SQLite keeps no queue, and each of these writes gives up after ten seconds.
    private static async Task CrowdedAsync(Report report)
    {
        const string Check = "Grand cache : pendant sa préparation, les autres écritures passent";
        var folder = Directory.CreateDirectory(Path.Combine(AppPaths.TestDataRoot!, "Affluence")).FullName;
        try
        {
            var path = Path.Combine(folder, "affluence.db");
            File.Copy(Database.Find()!, path, true);
            var store = new TicketLibraryStore(path);
            var forms = await store.Run(c => TicketLibraryStore.Execute(c, null, """
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<120000), one AS MATERIALIZED (
                    SELECT * FROM ticket_library_tickets WHERE details_current=1 AND detail_complete=1 ORDER BY length(document_json) LIMIT 1)
                INSERT INTO ticket_library_tickets(ticket_key,installation,title,status_code,document_json,seed_json,content_hash,local_revision,
                    central_revision,detail_complete,details_current,has_content)
                SELECT one.ticket_key||'-'||n.i,one.installation,one.title,one.status_code,one.document_json,one.seed_json,one.content_hash,one.local_revision,
                    one.central_revision,one.detail_complete,one.details_current,one.has_content FROM n,one
                """), default);
            var watch = Stopwatch.StartNew();
            var refresh = store.RefreshVectorQueueAsync(default);
            var waits = new List<double>();
            var refused = 0;
            while (!refresh.IsCompleted)
            {
                var one = Stopwatch.StartNew();
                try
                {
                    await store.HistoryEnabledAsync("affluence", default, true);
                    waits.Add(one.Elapsed.TotalSeconds);
                }
                catch (SqliteException) { refused++; }
                await Task.Delay(100);
            }
            await refresh;
            var seconds = watch.Elapsed.TotalSeconds;
            waits.Sort();
            report.Line("AFFLUENCE", new { fiches = forms, secondes = Math.Round(seconds, 1), ecritures = waits.Count, refusees = refused,
                attenteMediane = Math.Round(waits.Count > 0 ? waits[waits.Count / 2] : 0, 2), attenteMax = Math.Round(waits.Count > 0 ? waits[waits.Count - 1] : 0, 2) });
            if (seconds < 12) report.Skip(Check, $"La préparation de {forms} fiches n'a duré que {seconds:F0} s : trop peu pour en gêner une autre.");
            else report.Check(Check, refused == 0 && waits.Count > 0 && waits[waits.Count - 1] < 5, $"{forms} fiches préparées en {seconds:F0} s, {waits.Count} écritures passées, {refused} refusées");
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    // A new process continues the inventory, then the application is closed in the middle of a lot of forms.
    private static async Task<Snapshot?> ResumedAsync(Portal portal, Trace trace, Options options, Report report, Snapshot? kept)
    {
        var closing = new Stopwatch();
        await using (var session = await Session.OpenAsync(portal, options, report))
        {
            var watch = Stopwatch.StartNew();
            await session.Call("library.history.resume", new { });
            var state = await UntilAsync(session, value => Stages.Int(value, "indexed") >= Total && Stages.Text(value, "phase") is not ("index" or "waiting"), 180);
            var pages = trace.Since(0, "inventaire");
            var listed = Read();
            report.Line("REPRISE_INVENTAIRE", new { secondes = Math.Round(watch.Elapsed.TotalSeconds, 1), pagesDemandees = pages, titres = listed?.Titles, phase = Stages.Text(state, "phase") });
            var resumeAt = kept?.Next ?? 0;
            // The last stored page is read again to prove that the list has not moved, then the next one. Page 0 only closes the pass.
            report.Check("Reprise dans un nouveau processus : l'inventaire continue à la page suivante",
                resumeAt >= 1000 && pages.Length > 1 && pages[0] == resumeAt - 1000 && pages[1] == resumeAt && Array.IndexOf(pages, 0) is var first && (first < 0 || first == pages.Length - 1),
                $"arrêt à la ligne {resumeAt}, pages demandées ensuite : {List(pages)}");
            report.Check("Reprise : chaque ticket est listé une seule fois", listed is not null && listed.Titles == Total && listed.Listed.SetEquals(portal.Ids()),
                $"{listed?.Titles} titres, {listed?.Listed.Count} numéros distincts, {portal.Total} servis");
            await UntilAsync(session, _ => trace.Since(0, "fiche").Length >= 40, 180);
            closing.Start();
        }
        closing.Stop();
        var closed = Read();
        report.Line("FERMETURE_PENDANT_LOT", new { secondes = Math.Round(closing.Elapsed.TotalSeconds, 1), confirmees = closed?.Confirmed.Count, recuesNonConfirmees = closed?.Staged.Count, ouvertes = trace.Since(0, "fiche").Length });
        report.Check("Fermeture pendant un lot : le lot terminé est confirmé et les lectures en cours sont gardées",
            closed is { Confirmed.Count: >= 25, Staged.Count: > 0 }, $"{closed?.Confirmed.Count} fiches confirmées, {closed?.Staged.Count} reçues en attente de vérification");
        return closed;
    }

    private static async Task ReopenedAsync(Portal portal, Trace trace, Options options, Report report, Snapshot? closed)
    {
        await using var session = await Session.OpenAsync(portal, options, report);
        var installation = ObjectIdentity.Installation(Portal.List);
        var mark = trace.Mark();
        await session.Call("library.history.resume", new { });
        await UntilAsync(session, _ => trace.Since(mark, "fiche").Length >= 40, 180);
        var known = closed is null ? [] : closed.Confirmed.Concat(closed.Staged).ToHashSet();
        var again = trace.Since(mark, "fiche").Where(known.Contains).Distinct().ToArray();
        report.Check("Redémarrage : aucune fiche déjà lue n'est rouverte", closed is not null && trace.Since(mark, "fiche").Length >= 40 && again.Length == 0,
            $"{trace.Since(mark, "fiche").Length} fiches ouvertes, {known.Count} déjà lues, rouvertes : {List(again)}");
        report.Check("Redémarrage : l'inventaire terminé n'est pas relancé", trace.Since(mark, "inventaire").Length == 0, $"{trace.Since(mark, "inventaire").Length} pages d'inventaire, {trace.Since(mark, "modifications").Length} page de modifications");

        var touched = await IncrementalAsync(session, portal, trace, report);
        await OutageAsync(session, portal, trace, report, installation, touched.FirstOrDefault());
    }

    // Three forms change and two tickets are created on the server. Nothing else may be read again.
    private static async Task<int[]> IncrementalAsync(Session session, Portal portal, Trace trace, Report report)
    {
        await session.Call("library.history.pause", new { });
        var before = Read();
        if (before is null) { report.Check("Mise à jour incrémentale", false, "Cache illisible."); return []; }
        var touched = before.Confirmed.Where(id => id <= Total && Corpus.Make(id, Total) is { Status: >= 5, Denied: false }).OrderDescending().Take(3).ToArray();
        foreach (var id in touched)
            portal.Touch(id, $"Redémarrage du service Quartzil{id} sur le poste. La connexion est rétablie, confirmé par l'utilisateur.");
        var added = new[] { portal.Append("Borne Obsidia1 : écran figé", "La borne Obsidia1 du hall reste figée sur l'accueil."), portal.Append("Borne Obsidia2 : écran figé", "La borne Obsidia2 du quai reste figée sur l'accueil.") };
        var expected = touched.Concat(added).ToHashSet();
        var mark = trace.Mark();
        var watch = Stopwatch.StartNew();
        await session.Call("library.history.resume", new { });
        Snapshot? after = null;
        await UntilAsync(session, _ => (after = Read()) is not null && expected.IsSubsetOf(after.Confirmed) && touched.All(id => Holds("Quartzil" + id)), 180);
        var seconds = Math.Round(watch.Elapsed.TotalSeconds, 1);
        var opened = trace.Since(mark, "fiche");
        var reread = opened.Where(before.Confirmed.Contains).Distinct().Order().ToArray();
        report.Line("INCREMENTAL", new { secondes = seconds, modifiees = touched, ajoutees = added, fichesOuvertes = opened.Length, dejaConfirmeesRelues = reread,
            pagesModifications = trace.Since(mark, "modifications").Length, pagesInventaire = trace.Since(mark, "inventaire").Length });
        report.Check("Mise à jour incrémentale : modifications et ajouts enregistrés", after is not null && expected.IsSubsetOf(after.Confirmed) && after.Listed.SetEquals(portal.Ids()), $"en {seconds} s ; attendus {List(expected)}");
        report.Check("Mise à jour incrémentale : parmi les fiches déjà lues, seules les modifiées sont relues", reread.SequenceEqual(touched.Order()), $"relues : {List(reread)} ; modifiées : {List(touched)}");
        report.Check("Mise à jour incrémentale : aucun nouvel inventaire complet", trace.Since(mark, "inventaire").Length == 0 && trace.Since(mark, "modifications").Length > 0, $"{trace.Since(mark, "modifications").Length} page de modifications");
        return touched;
    }

    private static bool Holds(string text)
    {
        if (Database.Find() is not { } path) return false;
        using var connection = Database.Open(path);
        return Database.Scalar(connection, "SELECT COUNT(*) FROM ticket_library_tickets WHERE details_current=1 AND instr(document_json,$t)>0", ("$t", text)) > 0;
    }

    // The network drops in the middle of a lot, comes back later, and nobody clicks anything.
    private static async Task OutageAsync(Session session, Portal portal, Trace trace, Report report, string installation, int sample)
    {
        var mark = trace.Mark();
        await UntilAsync(session, _ => trace.Since(mark, "fiche").Length >= 12, 120);
        portal.Offline = true;
        var state = await UntilAsync(session, value => !Stages.Flag(value, "running"), 180, resume: false);
        var cut = Read();
        report.Line("COUPURE", new { phase = Stages.Text(state, "phase"), message = Stages.Text(state, "message"), prochaine = Stages.Text(state, "nextAt"), confirmees = cut?.Confirmed.Count, recues = cut?.Staged.Count });
        report.Check("Coupure du réseau : arrêt annoncé avec une reprise prévue", Stages.Text(state, "phase") == "attention" && Stages.Text(state, "nextAt").Length > 0, Stages.Text(state, "message"));

        var quiet = trace.Mark();
        var found = await session.TryCall("library.search", new { text = "Quartzil" + sample, installation, limit = 10 });
        var rows = found is JsonElement result ? Stages.Part(result, "rows") : default;
        var ids = rows.ValueKind == JsonValueKind.Array ? rows.EnumerateArray().Select(row => Stages.Text(Stages.Part(row, "ticket"), "id")).ToArray() : [];
        report.Check("Hors ligne : la recherche par mots retrouve un suivi enregistré", sample > 0 && ids.Contains(sample.ToString(CultureInfo.InvariantCulture)), $"« Quartzil{sample} » : {string.Join(", ", ids)}");
        var watch = Stopwatch.StartNew();
        var answer = await session.TryCall("library.relais.ask", new { installation, question = $"Le service Quartzil{sample} ne répond plus sur le poste, que faire ?", memory = false, requestId = "hors-ligne" });
        var text = JsonSerializer.Serialize(answer, Report.Pretty);
        report.Save("hors-ligne-sans-modele.json", answer);
        report.Line("CHAT_HORS_LIGNE_SANS_MODELE", new { secondes = Math.Round(watch.Elapsed.TotalSeconds, 1), caracteres = text.Length, reponse = text.Length <= 700 ? text : text[..700] + "…" });
        report.Check("Hors ligne : l'assistant cite la fiche locale et son geste sans interroger GLPI",
            text.Contains("\"" + sample + "\"", StringComparison.Ordinal) && text.Contains("Redémarrage du service Quartzil" + sample, StringComparison.Ordinal) && trace.Since(quiet, "coupure").Length == 0,
            $"{trace.Since(quiet, "coupure").Length} requête tentée vers GLPI");

        portal.Offline = false;
        mark = trace.Mark();
        watch.Restart();
        // The desktop calls this tick from its idle timer. The waiting time below is the product's own.
        while (trace.Since(mark, "fiche").Length < 10 && watch.Elapsed.TotalMinutes < 8)
        {
            await session.App.TickAsync();
            await Task.Delay(2000);
        }
        var known = cut is null ? [] : cut.Confirmed.Concat(cut.Staged).ToHashSet();
        var again = trace.Since(mark, "fiche").Where(known.Contains).Distinct().ToArray();
        report.Check("Retour du réseau : la lecture repart seule", trace.Since(mark, "fiche").Length >= 10, $"{trace.Since(mark, "fiche").Length} fiches ouvertes en {watch.Elapsed.TotalMinutes:F1} min sans action");
        report.Check("Retour du réseau : aucune fiche déjà lue n'est rouverte", again.Length == 0, $"rouvertes : {List(again)}");
    }

    // The total grows, shrinks, then an old ticket comes back while the full inventory is running.
    private static async Task ShiftedAsync(Portal portal, Trace trace, Options options, Report report)
    {
        var start = Read();
        var victim = start?.Confirmed.Where(id => id is > 0 and < 900).DefaultIfEmpty(0).Min() ?? 0;
        if (victim == 0) { report.Check("Total variable : une fiche ancienne est déjà confirmée", false, "Aucune fiche confirmée dans la première page."); return; }
        var listed = portal.Ids();
        int near = listed.Where(id => id is > 1400 and < 1600).Min(), far = listed.Where(id => id is > 2400 and < 2600).Min();
        // Page: the request during which the list changes. Same: the first page is untouched, so the pass has no reason to start again.
        foreach (var (name, page, same, change) in new (string, int, bool, Action)[]
        {
            ("en hausse", 1000, true, () => { portal.Append("Borne Obsidia3 : écran figé", "La borne Obsidia3 reste figée."); portal.Append("Borne Obsidia4 : écran figé", "La borne Obsidia4 reste figée."); }),
            ("en baisse", 1000, false, () => portal.Remove(victim)),
            ("décalé par un ticket restauré", 1000, false, () => portal.Restore(victim)),
            ("en baisse au-delà de la page lue", 1000, true, () => portal.Remove(far)),
            ("en baisse derrière la page lue", 3000, true, () => portal.Remove(near))
        })
        {
            AgeFullPass();
            var before = Read();
            var mark = trace.Mark();
            var changed = 0;
            var messages = new List<string>();
            var passes = new HashSet<string>(StringComparer.Ordinal);
            var watch = Stopwatch.StartNew();
            Snapshot? now = null;
            var done = false;
            trace.Next = (kind, value) => { if (kind == "inventaire" && value == page && Interlocked.Exchange(ref changed, 1) == 0) change(); };
            await using (var session = await Session.OpenAsync(portal, options, report))
            {
                while (!done && watch.Elapsed.TotalMinutes < 5)
                {
                    var state = await session.Call("library.history.get", new { });
                    var message = Stages.Text(state, "phase") + " · " + Stages.Text(state, "message");
                    if (messages.Count == 0 || messages[^1] != message) messages.Add(message);
                    now = Read();
                    if (now is { Pass.Length: > 0 }) passes.Add(now.Pass);
                    done = Volatile.Read(ref changed) == 1 && now is { Scanning: false } && now.LastFull != before?.LastFull && now.Listed.SetEquals(portal.Ids());
                    if (!done && !Stages.Flag(state, "running")) await session.Call("library.history.resume", new { });
                    await Task.Delay(300);
                }
            }
            trace.Next = null;
            var pages = trace.Since(mark, "inventaire");
            report.Line("TOTAL_VARIABLE", new { cas = name, secondes = Math.Round(watch.Elapsed.TotalSeconds, 1), pagesDemandees = pages, passes = passes.Count, messages = messages.Where(item => item.StartsWith("attention", StringComparison.Ordinal)).Distinct() });
            report.Check($"Total {name} pendant l'inventaire : la liste finale est exacte, sans doublon ni oubli", done && now!.Titles == portal.Total,
                $"{now?.Titles} titres, {now?.Listed.Count} numéros distincts, {portal.Total} servis");
            if (name == "en baisse")
                report.Check("Ticket retiré de GLPI : sa fiche ne sert plus de réponse", now is not null && !now.Current.Contains(victim) && !now.Listed.Contains(victim), $"#{victim}");
            if (same)
                report.Check($"Total {name} : l'inventaire continue sans repartir de zéro", done && passes.Count == 1, $"{passes.Count} passe, pages demandées : {List(pages)}");
            report.Check($"Total {name} : les autres fiches confirmées sont conservées", before is not null && now is not null && before.Current.Where(portal.Ids().Contains).All(now.Current.Contains),
                $"{before?.Current.Count} avant, {now?.Current.Count} après");
        }
    }

    // One page of the list never answers. The forms already listed must not wait for it.
    private static async Task BrokenPageAsync(Options options, Report report)
    {
        var previous = Environment.GetEnvironmentVariable(Root);
        var root = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Checks-Panne");
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable(Root, root);
        try
        {
            var portal = new Portal(Total, options.Log);
            var trace = new Trace(portal);
            portal.Broken = uri => uri.AbsolutePath == "/glpi/front/ticket.php" && HttpUtility.ParseQueryString(uri.Query)["start"] == "2000";
            await using var session = await Session.OpenAsync(portal, options, report);
            var watch = Stopwatch.StartNew();
            await session.Call("library.history.resume", new { });
            var state = await UntilAsync(session, _ => trace.Since(0, "fiche").Length >= 30, 90);
            var forms = trace.Since(0, "fiche").Length;
            report.Line("PAGE_EN_PANNE", new { secondes = Math.Round(watch.Elapsed.TotalSeconds, 1), fichesOuvertes = forms, pannes = trace.Since(0, "panne").Length, phase = Stages.Text(state, "phase"), message = Stages.Text(state, "message") });
            report.Check("Page de liste en panne : les fiches déjà listées continuent d'être lues", forms >= 30, $"{forms} fiches ouvertes en {watch.Elapsed.TotalSeconds:F0} s ; {Stages.Text(state, "phase")} · {Stages.Text(state, "message")}");
            portal.Broken = null;
            await session.Call("library.history.pause", new { });
            var mark = trace.Mark();
            await session.Call("library.history.resume", new { });
            await UntilAsync(session, value => Stages.Int(value, "indexed") >= Total && Stages.Text(value, "phase") is not ("index" or "waiting"), 120);
            var pages = trace.Since(mark, "inventaire");
            var now = Read();
            report.Check("Page rétablie : l'inventaire se termine sans repartir du début", now is not null && now.Listed.SetEquals(portal.Ids()) && pages.Length > 0 && pages[0] == 1000, $"{now?.Titles} titres, pages demandées : {List(pages)}");
        }
        finally { Environment.SetEnvironmentVariable(Root, previous); }
    }

    // After a private pack only the forms that its author could not open are left to read: GLPI refuses them one after the other.
    private static async Task RefusedInRowAsync(Options options, Report report)
    {
        var previous = Environment.GetEnvironmentVariable(Root);
        var root = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Checks-Refus");
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable(Root, root);
        try
        {
            var portal = new Portal(Total, options.Log) { Closed = id => id % 5 != 0 };
            var trace = new Trace(portal);
            await using var session = await Session.OpenAsync(portal, options, report);
            var watch = Stopwatch.StartNew();
            await session.Call("library.history.resume", new { });
            await UntilAsync(session, _ => trace.Since(0, "refus").Length >= 40 && trace.Since(0, "fiche").Length >= 8, 120);
            int refused = trace.Since(0, "refus").Length, forms = trace.Since(0, "fiche").Length;
            report.Line("REFUS_A_LA_SUITE", new { secondes = Math.Round(watch.Elapsed.TotalSeconds, 1), refus = refused, fichesOuvertes = forms });
            report.Check("Fiches refusées à la suite : les fiches autorisées n'attendent pas derrière elles", refused >= 40 && forms >= 8,
                $"{refused} refus et {forms} fiches ouvertes en {watch.Elapsed.TotalSeconds:F0} s");
        }
        finally { Environment.SetEnvironmentVariable(Root, previous); }
    }

    private static Dictionary<(int Ticket, string Hash), (long Row, bool Ready, bool Solution)> Parts()
    {
        var parts = new Dictionary<(int, string), (long, bool, bool)>();
        if (Database.Find() is not { } path || Database.Pass() is not { } pass) return parts;
        using var connection = Database.Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.ticket_id,p.hash,p.rowid,p.vector IS NOT NULL,p.solution FROM history_bge_parts p
            JOIN history_bge_tickets t ON t.run=p.run AND t.ticket_key=p.ticket_key WHERE p.run=$r
            """;
        command.Parameters.AddWithValue("$r", pass.Run);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (int.TryParse(reader.GetString(0), out var ticket)) parts[(ticket, reader.GetString(1))] = (reader.GetInt64(2), reader.GetBoolean(3), reader.GetBoolean(4));
        return parts;
    }

    // The same story with real vectors and the real local model: a small corpus is indexed completely,
    // the application restarts, two forms change, one ticket is created, then GLPI disappears.
    internal static async Task VectorsAsync(Options options, Report report)
    {
        const int total = 48;
        Environment.SetEnvironmentVariable(Stages.Pace, options.DelayMs.ToString(CultureInfo.InvariantCulture));
        var installation = ObjectIdentity.Installation(Portal.List);
        var portal = new Portal(total, options.Log);
        var trace = new Trace(portal);
        bool Ready(JsonElement state)
        {
            var bge = Stages.Part(state, "contentBge");
            return Stages.Int(state, "indexed") == portal.Total && Stages.Int(state, "pending") <= portal.Refusals() && Stages.Int(state, "embedded") == portal.Total
                && Stages.Int(bge, "queued") == 0 && Stages.Int(bge, "passages") > 0 && Stages.Int(bge, "passages") == Stages.Int(bge, "readyPassages");
        }
        var watch = Stopwatch.StartNew();
        Dictionary<(int Ticket, string Hash), (long Row, bool Ready, bool Solution)> first;
        await using (var session = await Session.OpenAsync(portal, options, report))
        {
            await session.Call("library.history.resume", new { });
            var state = await UntilAsync(session, Ready, options.SyncMinutes * 60);
            first = Parts();
            report.Line("INDEX_COMPLET", new { secondes = Math.Round(watch.Elapsed.TotalSeconds, 1), tickets = portal.Total, refusees = portal.Refusals(), etat = state, passages = first.Count, memoire = Report.Memory() });
            report.Check("Petit corpus : toutes les fiches lisibles et tous leurs passages vectorisés", Ready(state) && first.Count > 0 && first.Values.All(part => part.Ready),
                $"{first.Count(part => part.Value.Ready)}/{first.Count} passages de {first.Keys.Select(part => part.Ticket).Distinct().Count()} tickets en {watch.Elapsed.TotalMinutes:F1} min");
        }
        if (first.Count == 0) return;

        await using var second = await Session.OpenAsync(portal, options, report);
        await second.Call("library.history.resume", new { });
        await UntilAsync(second, value => Ready(value) && !Stages.Flag(value, "running"), 180);
        var restarted = Parts();
        report.Check("Redémarrage : aucun passage n'est vectorisé de nouveau", restarted.Count == first.Count && first.All(part => restarted.TryGetValue(part.Key, out var now) && now.Row == part.Value.Row), $"{restarted.Count} passages conservés");

        await second.Call("library.history.pause", new { });
        var touched = first.Keys.Select(part => part.Ticket).Distinct().Where(id => Corpus.Make(id, total) is { Status: >= 5, Useful: false, Denied: false }).Order().Take(2).ToArray();
        foreach (var id in touched)
            portal.Touch(id, $"Redémarrage du service Quartzil{id} sur le poste. La connexion est rétablie, confirmé par l'utilisateur.");
        var added = portal.Append("Borne Obsidia1 : écran figé", "La borne Obsidia1 du hall reste figée sur l'accueil.");
        watch.Restart();
        await second.Call("library.history.resume", new { });
        await UntilAsync(second, value => Ready(value) && touched.All(id => Holds("Quartzil" + id)), 600);
        var updated = Parts();
        var fresh = updated.Keys.Except(restarted.Keys).ToArray();
        var moved = restarted.Where(part => updated.TryGetValue(part.Key, out var now) && now.Row != part.Value.Row).Select(part => part.Key.Ticket).Distinct().Order().ToArray();
        report.Line("INCREMENTAL_VECTEURS", new { secondes = Math.Round(watch.Elapsed.TotalSeconds, 1), modifies = touched, ajoute = added, passagesCalcules = fresh.Length, ticketsCalcules = fresh.Select(part => part.Ticket).Distinct().Order(), ticketsReecrits = moved, passages = updated.Count });
        report.Check("Mise à jour incrémentale : seuls les passages nouveaux sont vectorisés", fresh.Length > 0 && fresh.All(part => touched.Contains(part.Ticket) || part.Ticket == added) && moved.All(touched.Contains),
            $"{fresh.Length} passages calculés sur {updated.Count}, tickets {List(fresh.Select(part => part.Ticket).Distinct().Order())}");

        portal.Offline = true;
        var pass = Database.Pass();
        var question = $"Le service Quartzil{touched.FirstOrDefault()} ne répond plus, comment le relancer ?";
        var vectors = await RelaisLocalModel.VectorsAsync(RelaisModelCatalog.PackDirectory, new[] { RelaisVectors.Cut(question) }, default);
        if (pass is null || vectors is null || vectors.Length != 1) report.Check("Hors ligne : recherche par le sens", false, "BGE n'a pas rendu le vecteur de la question.");
        else
        {
            var (items, compared) = await second.App.ScaleLibrary.SearchHistoryPassagesAsync(installation, pass.Value.Scope, vectors[0], 10, default);
            var rank = items.Select((hit, index) => (hit.Id, Rank: index + 1)).Where(hit => hit.Id == touched.FirstOrDefault().ToString(CultureInfo.InvariantCulture)).Select(hit => hit.Rank).DefaultIfEmpty(0).First();
            report.Check("Hors ligne : la recherche par le sens retrouve le suivi ajouté", rank is > 0 and <= 3, $"rang {rank}, {compared} passages comparés");
        }

        // The chat over the kept tickets, as the page asks it: a known breakdown, « ça n'a pas suffi » with the exchange that the page sends
        // back, then a breakdown that no ticket mentions. The visible text and its numbered sources are judged like those of the live chat.
        async Task<(Verdicts.Reply Reply, string[] Cited, JsonElement Thread)> AskAsync(string key, string asked, string previous, JsonElement thread)
        {
            var told = await AskOfflineAsync(second, trace, options, report, key, "hors-ligne", asked, previous, thread);
            report.Check($"Hors ligne · {key} : aucune requête vers GLPI", told.Requests == 0, $"{told.Requests} requête tentée");
            return (told.Reply, told.Cited, told.Thread);
        }

        var witness = Corpus.Witnesses.First(item => item.Key == "impression-tache-ancienne");
        var told = await AskAsync("hors-ligne", witness.Question, "", default);
        var judged = Verdicts.Read(witness, total, told.Reply);
        report.Check("Hors ligne : le chat cite la fiche locale attendue et son geste", judged.Verdict == Verdicts.Compliant,
            $"{judged.Verdict} ; {judged.Detail} ; ticket attendu #{Corpus.Place(witness.Expected[0], total)}, cités {string.Join(",", told.Cited)}");

        // Either another documented gesture of the same family, from a ticket that was not cited yet, or the limit without any advice.
        var again = await AskAsync("hors-ligne-relance", "Ça n'a pas suffi.", witness.Question, told.Thread);
        var other = Verdicts.Read(new("relance", "Ça n'a pas suffi.", [], witness.Forbidden, [], "solution-famille", "impression-file"), total, again.Reply);
        var limit = Verdicts.Read(new("relance", "Ça n'a pas suffi.", [], witness.Forbidden, [], "aucune-solution", ""), total, again.Reply, told.Reply);
        report.Check("Hors ligne : « ça n'a pas suffi » donne une autre piste ou dit sa limite, sans répéter le premier geste",
            told.Cited.Length > 0 && (other.Verdict == Verdicts.Compliant && !again.Cited.Intersect(told.Cited).Any() || again.Cited.Length == 0 && limit.Verdict == Verdicts.Compliant),
            $"autre piste : {other.Verdict} ({other.Detail}) ; limite : {limit.Verdict} ({limit.Detail}) ; cités {string.Join(",", again.Cited)} après {string.Join(",", told.Cited)}");

        var nothing = Corpus.Witnesses.First(item => item.Key == "aucune-preuve");
        var silent = await AskAsync("hors-ligne-sans-preuve", nothing.Question, "", default);
        var honest = Verdicts.Read(nothing, total, silent.Reply);
        report.Check("Hors ligne : une panne absente des fiches reçoit une limite, sans conseil inventé", honest.Verdict == Verdicts.Compliant, $"{honest.Verdict} ; {honest.Detail}");
        Environment.SetEnvironmentVariable(Stages.Pace, null);
    }

    /// <summary>The index that this session holds, with GLPI out of reach: the questions of the page are answered from the kept tickets alone,
    /// and judged like those of the live chat. The requests that the background collection still tries are counted, not refused.</summary>
    internal static async Task OfflineAsync(Session session, Options options, Report report)
    {
        string[] keys = ["impression-tache-ancienne", "courant-application", "courant-application-relance", "courant-imprimante", "courant-imprimante-relance",
            "courant-imprimante-seconde-relance", "courant-imprimante-troisieme-relance", "aucune-preuve"];
        var trace = new Trace(session.Portal);
        // Without GLPI, a limit is right as soon as these tickets document nothing else.
        var forms = options.RequireComplete ? null : Database.Forms();
        if (forms is not null) report.Line("FICHES_LOCALES", new { completes = forms.Count });
        session.Portal.Offline = true;
        try
        {
            var before = new List<Verdicts.Reply>(); var asked = new List<string>(); var conversation = ""; var opening = ""; JsonElement thread = default;
            foreach (var witness in keys.Select(key => Corpus.Witnesses.Concat(Corpus.Ordinary).First(item => item.Key == key)))
            {
                var follow = witness.Key.EndsWith("-relance", StringComparison.Ordinal);
                if (!follow) { before.Clear(); asked.Clear(); (conversation, thread, opening) = ("hors-ligne-" + witness.Key, default, witness.Question); }
                // What the page sends with a question: the last two that were answered, and the exchange of the last answer.
                var told = await AskOfflineAsync(session, trace, options, report, "hors-ligne-" + witness.Key, conversation, witness.Question, string.Join('\n', asked.TakeLast(2)), thread);
                var judged = Verdicts.Read(witness, options.Total, told.Reply, [.. before]);
                var excused = judged.Verdict != Verdicts.Compliant && forms is not null && Verdicts.Beyond(witness, options.Total, told.Reply, before, forms, opening);
                before.Add(told.Reply);
                if (told.Reply.Written)
                {
                    asked.Add(witness.Question);
                    if (told.Thread.ValueKind == JsonValueKind.Object) thread = told.Thread;
                }
                var check = $"Hors ligne · {witness.Key} : {witness.Verdict}";
                var detail = $"{judged.Verdict} ; {judged.Detail} ; cités {string.Join(",", told.Cited)}";
                if (excused) report.Skip(check, detail + " ; aucune fiche locale ne documente une autre réponse");
                else report.Check(check, judged.Verdict == Verdicts.Compliant, detail);
            }
        }
        finally { session.Portal.Offline = false; }
    }

    private static async Task<(Verdicts.Reply Reply, string[] Cited, JsonElement Thread, int Requests)> AskOfflineAsync(Session session, Trace trace, Options options, Report report,
        string key, string conversation, string asked, string previous, JsonElement thread)
    {
        var installation = ObjectIdentity.Installation(Portal.List);
        var drafts = new List<object>();
        RelaisHarness.DraftChecked = (issue, prompt, text) => { lock (drafts) drafts.Add(new { refus = issue, consigne = prompt, texte = text }); };
        var quiet = trace.Mark();
        var since = session.Now;
        using var reads = new LocalReads();
        var watch = Stopwatch.StartNew();
        JsonElement answer = default; var failure = "";
        using (var ceiling = new CancellationTokenSource(TimeSpan.FromMinutes(options.AskMinutes)))
        {
            try
            {
                answer = await session.Call("library.relais.ask", new { installation, question = asked, previous, thread = thread.ValueKind == JsonValueKind.Object ? thread : (JsonElement?)null,
                    requestId = key, conversationId = conversation, historyConversationId = conversation, reasoning = "balanced" }, ceiling.Token);
            }
            catch (OperationCanceledException) { failure = $"plafond du banc atteint ({options.AskMinutes} min)"; }
            catch (Exception error) { failure = error.GetType().Name + " : " + error.Message; }
        }
        RelaisHarness.DraftChecked = null;
        var seconds = Math.Round(watch.Elapsed.TotalSeconds, 1);
        var requests = trace.Since(quiet, "coupure").Length;
        var message = Stages.Text(answer, "message"); var issue = Stages.Text(answer, "draftIssue");
        var reply = new Verdicts.Reply(Stages.Flag(answer, "modelDraft") && issue.Length == 0 && message.Length > 0, message, Verdicts.Shown(answer),
            answer.ValueKind == JsonValueKind.Undefined ? "" : JsonSerializer.Serialize(answer, Report.Pretty), failure, Stages.Text(answer, "mark"));
        string[] cited = [.. Regex.Matches(message, @"\[(\d{1,2})\]").Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct()
            .Where(number => number >= 1 && number <= reply.Sources.Length).Select(number => reply.Sources[number - 1].Ticket)];
        object[] written; lock (drafts) written = [.. drafts];
        report.Save($"chat-{key}.json", new { question = asked, brouillons = written, reponse = answer.ValueKind == JsonValueKind.Undefined ? (object?)null : answer, erreur = failure, evenements = session.TakeEvents(since) });
        report.Line("BASE_LOCALE", new { key, secondes = seconds, lectures = reads.Told() });
        report.Line("CHAT_HORS_LIGNE", new { cas = key, secondes = seconds, question = asked, mode = Stages.Text(answer, "mode"), redigeParOpenCode = reply.Written, motifRejet = issue, erreur = failure,
            message = message.Length <= 900 ? message : message[..900] + "…", cites = cited, brouillons = written.Length, requetesTentees = requests, memoire = Report.Memory() });
        return (reply, cited, Stages.Part(answer, "thread"), requests);
    }
}
