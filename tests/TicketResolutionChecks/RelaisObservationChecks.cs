using GlpiPilot.Core;
using Microsoft.Data.Sqlite;

// What an earlier version kept of the tickets it read is emptied once when the rules of reading change: the titles stay, the texts leave the
// file and the search, and nothing is emptied again afterwards. Everything is invented.
internal static class RelaisObservationChecks
{
    private const string Site = "https://assistance.example/glpi", Secret = "ZEP431SECRET";
    private static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }

    internal static async Task EarlierReaderAsync(string root)
    {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "lectures-observees.db");
        var url = Site + "/front/ticket.form.php?id=501";
        var installation = ObjectIdentity.Installation(url);
        var scope = new string('a', 64);
        var changed = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
        var hit = new RelaisLiveHit("501", "VPN refusé au bureau", "Clos", url) { LastModifiedRaw = "2026-12-12 09:00:00", LastModifiedAt = changed };
        TicketDetailResult Read() => new()
        {
            Ticket = new("501", url), Title = hit.Title, ReadAt = changed.AddDays(1), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
            Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
            {
                Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Complete = true,
                Rows = [["Suivi", "2026-12-12 08:00", "Technicien synthétique", "Le certificat " + Secret + " a été renouvelé.", "", "Publique"]]
            } }]
        };
        async Task<int> Found(string text) => (await new TicketLibraryStore(path).SearchRelaisObservedAsync(installation, scope, text, 4, default)).Count;

        await new TicketLibraryStore(path).ObserveRelaisDetailAsync(installation, scope, hit, Read(), default);
        Require(await Found(Secret) == 1 && await Found("bureau") == 1, "La lecture observée doit être retrouvée par son texte et par son titre.");
        Require(Holds(path), "Le texte doit d’abord être dans le fichier : sinon la suite ne prouve rien.");

        // The file as the previous reader left it.
        Run(path, "UPDATE ticket_library_relais_reader SET reader='glpi-chat-observed-v1'");
        Require(await Found(Secret) == 0 && await Found("bureau") == 1, "Un texte gardé par l’ancienne lecture ne doit plus être cherché ; son titre reste.");
        Require(Convert.ToInt64(Run(path, "SELECT COUNT(*) FROM ticket_library_relais_observed WHERE document_json IS NOT NULL OR body<>''")) == 0, "Le texte de l’ancienne lecture reste dans la table.");
        Run(path, "PRAGMA wal_checkpoint(TRUNCATE)");
        Require(!Holds(path), "Le texte effacé subsiste dans les pages libres du fichier.");

        // Emptied once: what the current reader keeps stays at the next start.
        await new TicketLibraryStore(path).ObserveRelaisDetailAsync(installation, scope, hit, Read(), default);
        Require(await Found(Secret) == 1 && await Found(Secret) == 1, "La lecture refaite avec les règles actuelles ne doit pas être effacée de nouveau.");
    }

    /// <summary>GLPI shows the minute of a change, never its second: a copy read after that minute is the same ticket, until GLPI shows another one.</summary>
    internal static async Task MinuteAsync(string root)
    {
        Directory.CreateDirectory(root);
        var store = new TicketLibraryStore(Path.Combine(root, "lectures-a-la-minute.db"));
        var url = Site + "/front/ticket.form.php?id=502";
        var (installation, scope, changed) = (ObjectIdentity.Installation(url), new string('b', 64), new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero));
        var hit = new RelaisLiveHit("502", "Badge refusé au portillon", "Clos", url) { LastModifiedRaw = "2026-12-12 09:00", LastModifiedAt = changed };
        TicketDetailResult Read(DateTimeOffset at) => new()
        {
            Ticket = new("502", url), Title = hit.Title, ReadAt = at, Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
            Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new()
            {
                Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Complete = true,
                Rows = [["Suivi", "2026-12-12 08:00", "Technicien synthétique", "Le badge a été réencodé.", "", "Publique"]]
            } }]
        };
        await store.ObserveRelaisDetailAsync(installation, scope, hit, Read(changed.AddSeconds(20)), default);
        Require(await store.ReadRelaisObservedAsync(installation, scope, hit, default) is null, "Une copie lue pendant la minute du changement peut en ignorer la fin : elle ne doit pas servir.");
        await store.ObserveRelaisDetailAsync(installation, scope, hit, Read(changed.AddMinutes(5)), default);
        Require(await store.ReadRelaisObservedAsync(installation, scope, hit, default) is { Sections.Count: 1 }, "Un ticket que GLPI dit inchangé est relu pour rien.");
        Require(await store.ReadRelaisObservedAsync(installation, scope, hit with { LastModifiedRaw = "2026-12-12 09:01", LastModifiedAt = changed.AddMinutes(1) }, default) is null, "Un ticket changé depuis est servi de l’ancienne copie.");
    }

    private static object? Run(string path, string sql)
    {
        using var direct = new SqliteConnection("Data Source=" + path + ";Pooling=False");
        direct.Open();
        using var command = direct.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    // The search index keeps the words in lower case.
    private static bool Holds(string path) => new[] { path, path + "-wal" }.Where(File.Exists).Any(file =>
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        var bytes = copy.ToArray();
        return new[] { Secret, Secret.ToLowerInvariant() }.Any(word => bytes.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(word)) >= 0);
    });
}
