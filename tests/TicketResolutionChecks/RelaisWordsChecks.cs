using System.Globalization;
using GlpiPilot.Core;
using Microsoft.Data.Sqlite;

/// <summary>The index of one row per solved ticket: what ranks, what is never in it, and how an existing library gets it.</summary>
internal static class RelaisWordsChecks
{
    private const string Site = "https://essai.example";

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static async Task RunAsync(string root)
    {
        Directory.CreateDirectory(root);
        var store = new TicketLibraryStore(Path.Combine(root, "mots.db"));
        var installation = ObjectIdentity.Installation(Site + "/front/ticket.form.php?id=1");
        Task<List<string>> Found(string words, TicketLibraryStore? from = null) => (from ?? store).RelaisCandidateKeysAsync(installation, TicketLibraryResolutionService.RelaisFts(words), default);
        static string Key(string id) => TicketLibraryRules.Key(new(id, Site + "/front/ticket.form.php?id=" + id));

        // Forty follow-ups about something else name the badge reader more often than the ticket that is about it.
        await SaveAsync(store, "11", "Lecteur de badge muet", "Le lecteur de badge du hall ne répond plus.", "Le bloc d’alimentation a été remplacé.");
        await SaveAsync(store, "12", "Commande de fournitures", "Merci de prévoir la commande du mois.", "Commande passée.",
            Enumerable.Range(0, 40).Select(i => (i % 2 == 0 ? "Vu au passage devant le lecteur de badge du hall, étape " : "Relance de la personne qui suit la commande, étape ") + i.ToString(CultureInfo.InvariantCulture)).ToArray());
        Require((await Found("lecteur de badge")).SequenceEqual([Key("11"), Key("12")]), "Un long fil de suivis passe devant le ticket qui parle du problème.");

        // Private text neither shows its ticket nor ranks it.
        await SaveAsync(store, "13", "Accès refusé", "La personne ne peut plus entrer.", "Le droit a été rendu.", ["Le code du coffre est tournesol."], privately: true);
        Require((await Found("tournesol")).Count == 0 && (await Found("accès refusé")).SequenceEqual([Key("13")]), "Un suivi privé fait remonter son ticket.");

        // A typing mistake is understood, and the name typed that way elsewhere is still found.
        async Task<bool> Finds(string words, string id) => (await Found(await store.RelaisSpelledAsync(words, default))).Contains(Key(id));
        Require(await Finds("comande de fornitures", "12") && await Finds("lectuer de bagde", "11") && await store.RelaisSpelledAsync("lecteur de badge", default) == "lecteur de badge",
            "Une faute de frappe cache le ticket, ou un mot juste est corrigé.");
        Require(await store.RelaisSpelledAsync("tournesl", default) == "tournesl", "Une correction révèle un mot privé.");
        // An article stuck to its word, and the same sound written in another way: the sentence is understood. A right one does not change.
        await SaveAsync(store, "14", "Imprimante et téléphone coupés", "L’imprimante du hall n’imprime plus, et le téléphone ne trouve plus le réseau.", "Le commutateur a été relancé.");
        async Task<string> Meant(string words) => TicketLibraryStore.RelaisCorrected(words, await store.RelaisMeantAsync(words, default));
        string[] meant = [await Meant("limprimante nimprime plus"), await Meant("Le telefone na plus de rezo"), await Meant("Le lecteur de badge du hall")];
        Require(meant.SequenceEqual(["l'imprimante n'imprime plus", "Le telephone na plus de reseau", "Le lecteur de badge du hall"]) && await Finds("telefone sans rezo", "14"),
            "Une phrase mal écrite n’est pas comprise : " + string.Join(" ‖ ", meant));

        // Reopened: gone at once. Solved again: back with its new words.
        await SaveAsync(store, "11", "Lecteur de badge muet", "Le lecteur de badge du hall ne répond plus.", "", status: 2, day: 2);
        Require(!(await Found("lecteur de badge")).Contains(Key("11")), "Un ticket rouvert reste proposé comme résolu.");
        await SaveAsync(store, "11", "Lecteur de badge muet", "Le lecteur de badge du hall ne répond plus.", "Le contrôleur Orion a été réappairé.", day: 3);
        Require((await Found("orion")).SequenceEqual([Key("11")]) && (await Found("alimentation")).Count == 0, "Le nouveau contenu ne remplace pas l’ancien.");

        // A library of an earlier version: searched by fragments at once, filled in the background, and stopped halfway without harm.
        for (var i = 0; i < 70; i++) await SaveAsync(store, (100 + i).ToString(CultureInfo.InvariantCulture), "Sujet divers " + i, "Rien de commun.", "Fait.");
        await SqlAsync(store, "DROP TRIGGER relais_words_input_au;DROP TRIGGER relais_words_input_ad;DROP TRIGGER relais_words_ticket_ad;DROP TABLE relais_words;DROP TABLE relais_words_ticket;DROP TABLE relais_words_dirty;DROP TABLE relais_words_state");
        var existing = new TicketLibraryStore(store.DatabasePath);
        Require((await Found("orion", existing)).SequenceEqual([Key("11")]), "La recherche ne répond plus pendant la préparation.");
        Require(await existing.FillWordsAsync(default), "Le premier lot doit laisser du travail au suivant.");
        existing = new TicketLibraryStore(store.DatabasePath);
        Require((await Found("lecteur de badge", existing)).Contains(Key("11")), "Une préparation interrompue cache des tickets.");
        while (await existing.FillWordsAsync(default)) { }
        Require((await Found("lecteur de badge", existing)).SequenceEqual([Key("11"), Key("12")]) && (await Found("tournesol", existing)).Count == 0, "Une bibliothèque existante n’a pas les mêmes lignes qu’une nouvelle.");

        // A version from before this index writes in the same library: the ticket, its fragments and their mark, but no word. The ticket is
        // found all the same after the next opening.
        var former = new TicketLibraryStore(Path.Combine(root, "mots-avant.db"));
        await SaveAsync(former, "15", "Portique Antarès bloqué", "Le portique Antarès reste fermé.", "Le verrou a été débloqué.");
        await SqlAsync(store, $"""
            ATTACH DATABASE '{former.DatabasePath}' AS former;
            INSERT INTO main.ticket_library_tickets SELECT * FROM former.ticket_library_tickets;
            INSERT INTO main.ticket_library_chunks(ticket_key,citation_json,body) SELECT ticket_key,citation_json,body FROM former.ticket_library_chunks;
            INSERT INTO main.ticket_library_knowledge_index SELECT * FROM former.ticket_library_knowledge_index;
            DELETE FROM main.knowledge_pending WHERE ticket_key IN (SELECT ticket_key FROM former.ticket_library_tickets);
            """);
        existing = new TicketLibraryStore(store.DatabasePath);
        while (await existing.FillWordsAsync(default)) { }
        Require((await Found("portique antarès", existing)).SequenceEqual([Key("15")]), "Un ticket ajouté par une version précédente n’est jamais retrouvé.");

        // Prepared from the tickets: the preview of a deletion does not change with it, and the deletion leaves no word behind.
        using var administrator = AdministrationCapabilities.Enter("admin");
        var before = await LocalDatabaseMaintenance.PreviewAsync(store.DatabasePath, false);
        await SqlAsync(store, "UPDATE relais_words_state SET version=0");
        var again = await LocalDatabaseMaintenance.PreviewAsync(store.DatabasePath, false);
        Require(before.Fingerprint == again.Fingerprint, "L’index des mots change l’empreinte de la bibliothèque.");
        while (await new TicketLibraryStore(store.DatabasePath).FillWordsAsync(default)) { }
        await LocalDatabaseMaintenance.ResetAsync(store.DatabasePath, again);
        Require(await SqlAsync(store, "SELECT (SELECT COUNT(*) FROM relais_words_ticket)+(SELECT COUNT(*) FROM relais_words_dirty)") == 0
            && await SqlAsync(store, "SELECT COUNT(*) FROM relais_words_data WHERE instr(block,CAST('orion' AS BLOB))>0") == 0, "Des mots restent dans la base après son effacement.");
    }

    private static async Task<long> SqlAsync(TicketLibraryStore store, string sql)
    {
        await using var db = new SqliteConnection("Data Source=" + store.DatabasePath + ";Pooling=False");
        await db.OpenAsync();
        await using var command = db.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync() is long value ? value : 0;
    }

    internal static Task SaveAsync(TicketLibraryStore store, string id, string title, string problem, string solution, string[]? followUps = null, int status = 5, int day = 1, bool privately = false,
        string solved = "", string column = "")
    {
        var at = new DateTimeOffset(2026, 3, day, 9, 0, 0, TimeSpan.Zero);
        var seed = new TicketLibrarySeed
        {
            Ticket = new(id, Site + "/front/ticket.form.php?id=" + id), Title = title, StatusCode = status, Status = status == 5 ? "Résolu" : "En cours", Category = "Essai",
            LastModifiedRaw = at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), LastModifiedAt = at, LastModifiedReliable = true, LastModifiedPrecision = "seconds", ObservedAt = at.AddHours(1)
        };
        if (column.Length > 0) seed.Fields["Date de résolution"] = column;
        var rows = new List<string[]> { new[] { "Description initiale", "", "Demandeur d’essai", problem, "", "" } };
        rows.AddRange((followUps ?? []).Select(text => new[] { "Suivi", "", "Technicien d’essai", text, "", privately ? "Privée" : "" }));
        if (solution.Length > 0) rows.Add(["Solution", solved, "Technicien d’essai", solution, "", ""]);
        return store.SaveDetailAsync(seed, new TicketDetailResult
        {
            Ticket = seed.Ticket, Title = title, ReadAt = at.AddHours(1), Tabs = [new() { Key = "timeline", Name = "Traitement", Loaded = true }],
            Sections = [new() { Name = "Traitement", Kind = "timeline", TabKey = "timeline", Data = new() { Headers = ["Type", "Date", "Auteur", "Contenu", "Informations", "Visibilité"], Rows = rows, Complete = true } }]
        }, new() { Complete = true, TabsLoaded = 1, TabsDiscovered = 1 }, "fixture-v1");
    }
}
