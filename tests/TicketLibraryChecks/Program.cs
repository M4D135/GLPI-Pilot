using System.Text;
using GlpiPilot.Core;
using Microsoft.Data.Sqlite;

var root = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-LibraryChecks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var passed = 0; var total = 0;
try
{
    if (args is ["--inventory-benchmark", var count] && int.TryParse(count, out var size) && size is >= 1 and <= 200000)
    {
        await InventoryBenchmark.RunAsync(new TicketLibraryStore(Path.Combine(root, "inventaire.db")), size);
        return 0;
    }
    await Check("Inventory refresh updates metadata clocks without replacing confirmed detail, local revisions or queue entries", async () =>
    {
        var store = Store("inventory"); var a = Seed("300"); var b = Seed("301");
        await store.ObserveInventoryAsync([a, b], default);
        var original = (await store.GetAsync(a.Ticket))!;
        var saved = (await store.SaveDetailAsync(b, Detail(b), Coverage(), "reader")).Document;
        var count = await store.GetStateAsync();
        a.ObservedAt = a.ObservedAt.AddHours(1); b.ObservedAt = a.ObservedAt;
        await store.ObserveInventoryAsync([a, b], default);
        var observed = (await store.GetAsync(a.Ticket))!; var kept = (await store.GetAsync(b.Ticket))!;
        Require(observed.Seed.ObservedAt == a.ObservedAt && observed.LocalRevision == original.LocalRevision && observed.ContentHash == original.ContentHash);
        Require(kept.LocalRevision == saved.LocalRevision && kept.ConfirmationId == saved.ConfirmationId && kept.ConfirmedContentHash == saved.ContentHash
            && kept.Seed.ObservedAt == saved.Seed.ObservedAt && kept.ReadAt == saved.ReadAt && TicketLibraryRules.IsContentConfirmed(kept));
        Require((await store.GetStateAsync()).PendingCount == count.PendingCount);
        var mutations = await store.Run(c => TicketLibraryStore.ScalarLong(c, null, "SELECT COUNT(*) FROM ticket_library_outbox"), default);
        Require(mutations == 3);
        b.LastModifiedRaw = "2026-10-25 16:00:00"; b.LastModifiedAt = b.LastModifiedAt!.Value.AddDays(5); b.Title += " actualisé";
        await store.ObserveInventoryAsync([b], default);
        var changed = (await store.GetAsync(b.Ticket))!;
        Require(changed.Seed.Title == b.Title && !changed.DetailsCurrent && changed.Detail is not null);
    });
    await Check("Real SQLite persists complete original content and citations after reopening", async () =>
    {
        var path = Path.Combine(root, "persistent.db"); var store = new TicketLibraryStore(path); var seed = Seed();
        await store.ObserveSeedAsync(seed); var write = await store.SaveDetailAsync(seed, Detail(seed, "<b>Solution</b>\u0092 inchangée"), Coverage(), "reader-1");
        var reopened = new TicketLibraryStore(path); var read = await reopened.GetAsync(seed.Ticket);
        Require(read is { DetailComplete: true, DetailsCurrent: true, Pending: true } && read.Detail!.Sections[0].Data.Rows[0][3] == "<b>Solution</b>\u0092 inchangée");
        var results = await reopened.SearchAsync(new() { Text = "Solution", ResolvedOnly = true });
        Require(results.Total == 1 && results.Rows.Single().Citations.Any(c => c.IsSolution && c.Url == seed.Ticket.Url && c.Excerpt.Contains('\u0092')));
    });
    await Check("Canonical identities isolate portals and GLPI subdirectories", async () =>
    {
        var store = Store("identity"); var a = Seed(); var b = Seed(); var c = Seed();
        b.Ticket = new("42", "https://other.example/glpi/front/ticket.form.php?id=42");
        c.Ticket = new("42", "https://fixture.example/other/front/ticket.form.php?id=42");
        foreach (var seed in new[] { a, b, c }) await store.ObserveSeedAsync(seed);
        Require((await store.GetStateAsync()).TicketCount == 3);
    });
    await Check("Unchanged reliable minute token reuses only a complete sufficiently late read", async () =>
    {
        var seed = Seed(); var store = Store("skip"); var doc = (await store.SaveDetailAsync(seed, Detail(seed), Coverage(), "reader-1")).Document;
        Require(TicketLibraryStore.CanSkip(seed, doc, "reader-1", new() { Now = At(14, 0) }));
        doc.ReadAt = At(12, 36); doc.Detail!.ReadAt = doc.ReadAt.Value;
        Require(!TicketLibraryStore.CanSkip(seed, doc, "reader-1", new() { Now = At(14, 0) }));
    });
    await Check("Unknown timezone token and missing or ambiguous date never skip", async () =>
    {
        var seed = Seed(); var store = Store("skip-unknown"); var doc = (await store.SaveDetailAsync(seed, Detail(seed), Coverage(), "reader-1")).Document;
        seed.LastModifiedAt = null; Require(!TicketLibraryStore.CanSkip(seed, doc, "reader-1"));
        seed = Seed(); seed.LastModifiedReliable = false; Require(!TicketLibraryStore.CanSkip(seed, doc, "reader-1"));
        seed.LastModifiedRaw = ""; Require(!TicketLibraryStore.CanSkip(seed, doc, "reader-1"));
    });
    await Check("Force refresh, reader changes and future reads prevent reuse while age alone does not", async () =>
    {
        var seed = Seed(); var store = Store("skip-policy"); var doc = (await store.SaveDetailAsync(seed, Detail(seed), Coverage(), "reader-1")).Document;
        Require(!TicketLibraryStore.CanSkip(seed, doc, "reader-2", new() { Now = At(14, 0) }));
        Require(!TicketLibraryStore.CanSkip(seed, doc, "reader-1", new() { Now = At(14, 0), ForceRefresh = true }));
        Require(TicketLibraryStore.CanSkip(seed, doc, "reader-1", new() { Now = At(14, 0).AddDays(30) }));
        Require(TicketLibraryStore.CanSkip(seed, doc, "reader-1", new() { Now = At(14, 0).AddDays(30), MaximumAge = TimeSpan.Zero }));
        Require(!TicketLibraryStore.CanSkip(seed, doc, "reader-1", new() { Now = At(14, 0).AddDays(30), ForceRefresh = true }));
        Require(!TicketLibraryStore.CanSkip(seed, doc, "reader-1", new() { Now = At(12, 39) }));
    });
    await Check("A thirty-day-old complete copy skips only an identical reliable version with its confirmation intact", async () =>
    {
        var seed = Seed(); var store = Store("skip-aged-version"); var doc = (await store.SaveDetailAsync(seed, Detail(seed), Coverage(), "reader-1")).Document;
        var policy = new TicketLibraryCachePolicy { Now = At(14, 0).AddDays(30), MaximumAge = TimeSpan.FromDays(1) };
        Require(TicketLibraryStore.CanSkip(seed, doc, "reader-1", policy));
        var changed = Seed(); changed.LastModifiedRaw = "2026-10-20 12:50"; changed.LastModifiedAt = At(12, 50);
        Require(!TicketLibraryStore.CanSkip(changed, doc, "reader-1", policy));
        var partial = TicketLibraryRules.Copy(doc); partial.DetailComplete = false;
        Require(!TicketLibraryStore.CanSkip(seed, partial, "reader-1", policy));
        Require(!TicketLibraryStore.CanSkip(seed, null, "reader-1", policy));
        var unconfirmed = TicketLibraryRules.Copy(doc); unconfirmed.ConfirmationPending = true;
        Require(!TicketLibraryStore.CanSkip(seed, unconfirmed, "reader-1", policy));
        var wrongHash = TicketLibraryRules.Copy(doc); wrongHash.ConfirmedContentHash = new string('f', 64);
        Require(!TicketLibraryStore.CanSkip(seed, wrongHash, "reader-1", policy));
        var otherPortal = Seed(); otherPortal.Ticket = new("42", "https://other.example/glpi/front/ticket.form.php?id=42");
        Require(!TicketLibraryStore.CanSkip(otherPortal, doc, "reader-1", policy));
        var precision = Seed(); precision.LastModifiedPrecision = "seconds";
        Require(!TicketLibraryStore.CanSkip(precision, doc, "reader-1", policy));
        var ambiguous = Seed(); ambiguous.LastModifiedReliable = false;
        Require(!TicketLibraryStore.CanSkip(ambiguous, doc, "reader-1", policy));
    });
    await Check("A newer index invalidates old solution without deleting its original content", async () =>
    {
        var store = Store("newer-index"); var old = Seed(); await store.SaveDetailAsync(old, Detail(old, "Ancienne solution"), Coverage(), "reader-1");
        var next = Seed(); next.LastModifiedAt = At(12, 35); next.LastModifiedRaw = "2026-10-20 12:35"; next.StatusCode = 2; next.Status = "En cours";
        var saved = (await store.ObserveSeedAsync(next)).Document;
        Require(!saved.DetailsCurrent && saved.DetailComplete && saved.Detail!.Sections[0].Data.Rows[0][3] == "Ancienne solution" && saved.DetailModifiedAt == old.LastModifiedAt);
        Require((await store.SearchAsync(new() { Text = "solution", ResolvedOnly = true })).Total == 0);
        var refreshed = (await store.SaveDetailAsync(next, Detail(next, "Nouvelle lecture"), Coverage(), "reader-1")).Document;
        Require(refreshed.DetailsCurrent && refreshed.DetailModifiedAt == next.LastModifiedAt);
    });
    await Check("Retained conflicts prevent both current and earlier-reader cache reuse after a newer complete read", async () =>
    {
        foreach (var reader in new[] { TicketLibraryAcquisition.ReaderSignature, "glpi-browser-library-v2-confirmed" })
        {
            var store = Store("skip-retained-conflict-" + reader); var seed = Seed();
            await store.SaveDetailAsync(seed, Detail(seed, "Version A"), Coverage(), reader);
            await store.SaveDetailAsync(seed, Detail(seed, "Version B"), Coverage(), reader);
            var next = Seed(); next.LastModifiedAt = At(12, 35); next.LastModifiedRaw = "2026-10-20 12:35";
            var stored = (await store.SaveDetailAsync(next, Detail(next, "Nouvelle version complète"), Coverage(), reader)).Document;
            Require(stored.DetailComplete && TicketLibraryRules.IsContentConfirmed(stored) && stored.Conflicts == 1);
            var before = TicketLibraryRules.Serialize(stored);
            Require(!TicketLibraryStore.CanSkip(next, stored, TicketLibraryAcquisition.ReaderSignature, new() { Now = At(14, 0) }));
            Require(!TicketLibraryStore.CanSkip(next, stored, TicketLibraryAcquisition.ReaderSignature, new() { Now = At(14, 0), ForceRefresh = true }));
            Require(TicketLibraryRules.Serialize(stored) == before && (await store.GetConflictsAsync(stored.Key)).Count == 1);
        }
    });
    await Check("Equal date with different content conserves both versions and does not select a winner", async () =>
    {
        var store = Store("conflict"); var seed = Seed(); await store.SaveDetailAsync(seed, Detail(seed, "Version A"), Coverage(), "reader-1");
        var result = await store.SaveDetailAsync(seed, Detail(seed, "Version B"), Coverage(), "reader-1");
        var conflict = (await store.GetConflictsAsync(result.Document.Key)).Single();
        Require(result.ConflictCreated && !result.Document.DetailsCurrent && result.Document.Detail!.Sections[0].Data.Rows[0][3] == "Version A");
        Require(conflict.Current.Detail!.Sections[0].Data.Rows[0][3] == "Version A" && conflict.Incoming.Detail!.Sections[0].Data.Rows[0][3] == "Version B");
        Require((await store.SearchAsync(new() { ResolvedOnly = true })).Total == 0);
    });
    await Check("Replaying the same conflicting version does not duplicate conflict history", async () =>
    {
        var store = Store("conflict-idempotent"); var seed = Seed(); await store.SaveDetailAsync(seed, Detail(seed, "A"), Coverage(), "reader-1");
        await store.SaveDetailAsync(seed, Detail(seed, "B"), Coverage(), "reader-1"); await store.SaveDetailAsync(seed, Detail(seed, "B"), Coverage(), "reader-1");
        Require((await store.GetStateAsync()).ConflictCount == 1);
    });
    await Check("An older source cannot replace a newer source even if read later", async () =>
    {
        var store = Store("stale"); var recent = Seed(); recent.LastModifiedAt = At(12, 50); recent.LastModifiedRaw = "2026-10-20 12:50";
        await store.SaveDetailAsync(recent, Detail(recent, "Récente"), Coverage(), "reader-1");
        var old = Seed(); var late = Detail(old, "Ancienne"); late.ReadAt = At(16, 0);
        var result = await store.SaveDetailAsync(old, late, Coverage(), "reader-1");
        Require(result.Outcome == "older-source-version" && result.Document.Detail!.Sections[0].Data.Rows[0][3] == "Récente");
    });
    await Check("Unknown source dates retain conflicting evidence without client-clock overwrite", async () =>
    {
        var store = Store("unknown"); var seed = Seed(); seed.LastModifiedAt = null; seed.LastModifiedReliable = false; seed.LastModifiedPrecision = "unknown";
        await store.SaveDetailAsync(seed, Detail(seed, "Initiale"), Coverage(), "reader-1");
        var next = Detail(seed, "Concurrente"); next.ReadAt = At(18, 0);
        var result = await store.SaveDetailAsync(seed, next, Coverage(), "reader-1");
        Require(result.ConflictCreated && result.Outcome == "incomparable-source-version" && result.Document.Detail!.Sections[0].Data.Rows[0][3] == "Initiale");
    });
    await Check("Overlapping precision and different interpretations of the same raw date are incomparable", async () =>
    {
        var a = Seed(); var b = Seed(); b.LastModifiedPrecision = "seconds"; b.LastModifiedAt = At(12, 34).AddSeconds(30); b.LastModifiedRaw = "2026-10-20 12:34:30";
        Require(TicketLibraryRules.CompareVersion(b, a) is null && TicketLibraryRules.CompareVersion(a, b) is null);
        var reinterpreted = Seed(); reinterpreted.LastModifiedAt = a.LastModifiedAt!.Value.AddHours(1);
        Require(TicketLibraryRules.CompareVersion(reinterpreted, a) is null && TicketLibraryRules.CompareVersion(a, reinterpreted) is null);
        var store = Store("different-date-preferences"); await store.SaveDetailAsync(a, Detail(a, "Originale"), Coverage(), "reader-1");
        var written = await store.SaveDetailAsync(reinterpreted, Detail(reinterpreted, "Interprétation différente"), Coverage(), "reader-1");
        Require(written.ConflictCreated && written.Outcome == "incomparable-source-version" && written.Document.Detail!.Sections[0].Data.Rows[0][3] == "Originale" && !written.Document.DetailsCurrent);
    });
    await Check("A partial newer detail cannot replace a previously complete detail", async () =>
    {
        var store = Store("partial"); var seed = Seed(); await store.SaveDetailAsync(seed, Detail(seed, "Complet conservé"), Coverage(), "reader-1");
        seed.LastModifiedAt = At(12, 35); seed.LastModifiedRaw = "2026-10-20 12:35";
        var coverage = Coverage(); coverage.Complete = false; coverage.Limitations.Add("Onglet non chargé");
        var result = await store.SaveDetailAsync(seed, Detail(seed, "Lecture partielle"), coverage, "reader-1");
        Require(result.Document.Detail!.Sections[0].Data.Rows[0][3] == "Complet conservé" && !result.Document.DetailsCurrent && result.ConflictCreated);
    });
    await Check("Document-reference coverage remains complete without claiming attachment binaries were read", async () =>
    {
        var store = Store("attachment-coverage"); var seed = Seed(); var coverage = Coverage();
        coverage.Limitations.Add("Les pièces jointes sont référencées ; leur contenu binaire n’est pas téléchargé automatiquement.");
        var stored = (await store.SaveDetailAsync(seed, Detail(seed), coverage, "reader-1")).Document;
        Require(stored.DetailComplete && stored.Coverage.Limitations.Count == 1 && TicketLibraryStore.CanSkip(seed, stored, "reader-1", new() { Now = At(14, 0) }));
    });
    await Check("Read clocks and ephemeral selectors do not cause false content conflicts", async () =>
    {
        var store = Store("clock"); var seed = Seed(); var first = Detail(seed); await store.SaveDetailAsync(seed, first, Coverage(), "reader-1");
        var second = Detail(seed); second.ReadAt = At(13, 0); second.Sections[0].Selector = "#random-new-dom"; second.Sections[0].Data.ExtractedAt = At(13, 0);
        var result = await store.SaveDetailAsync(seed, second, Coverage(), "reader-2");
        Require(!result.ConflictCreated && result.Outcome == "identical" && result.Document.ReadAt == second.ReadAt && result.Document.ReaderSignature == "reader-2");
    });
    await Check("A complete read by the previous reader is kept until GLPI modifies the ticket, even for a forced or aged re-read", async () =>
    {
        var store = Store("earlier-reader"); var seed = Seed(); const string earlier = "glpi-browser-library-v2-confirmed"; var reader = TicketLibraryAcquisition.ReaderSignature;
        var stored = (await store.SaveDetailAsync(seed, Detail(seed, "Lecture de tous les onglets"), Coverage(), earlier)).Document;
        Require(TicketLibraryStore.CanSkip(seed, stored, reader, new() { Now = At(14, 0) }) && TicketLibraryStore.CanSkip(seed, stored, reader, new() { Now = At(14, 0), ForceRefresh = true })
            && TicketLibraryStore.CanSkip(seed, stored, reader, new() { Now = At(14, 0).AddDays(30) }) && !TicketLibraryStore.CanSkip(seed, stored, "another-reader", new() { Now = At(14, 0) }));
        var v3 = (await Store("earlier-reader-v3").SaveDetailAsync(seed, Detail(seed, "Lecture du lecteur 3.13.3"), Coverage(), "glpi-browser-library-v3-confirmed")).Document;
        Require(TicketLibraryStore.CanSkip(seed, v3, reader, new() { Now = At(14, 0), ForceRefresh = true }));
        var ambiguous = Seed(); ambiguous.LastModifiedAt = null; ambiguous.LastModifiedReliable = false; ambiguous.LastModifiedPrecision = "unknown";
        Require(TicketLibraryStore.CanSkip(ambiguous, stored, reader, new() { Now = At(14, 0) }));
        var modified = Seed(); modified.LastModifiedAt = At(12, 50); modified.LastModifiedRaw = "2026-10-20 12:50";
        Require(!TicketLibraryStore.CanSkip(modified, stored, reader, new() { Now = At(14, 0) }));
        var current = (await store.SaveDetailAsync(modified, Detail(modified, "Lecture des onglets utiles"), Coverage(), reader)).Document;
        Require(current.ReaderSignature == reader && !TicketLibraryStore.CanSkip(modified, current, reader, new() { Now = At(14, 0), ForceRefresh = true }));
        // Merge is unchanged: the same GLPI version read again with different content stays a conflict for every version.
        var again = await store.SaveDetailAsync(modified, Detail(modified, "Contenu différent du même lecteur"), Coverage(), reader);
        Require(again.ConflictCreated && again.Outcome == "same-version-different-content");
    });
    await Check("Optimistic revision check preserves concurrent local state", async () =>
    {
        var store = Store("revision"); var seed = Seed(); var first = await store.ObserveSeedAsync(seed); await store.ObserveSeedAsync(seed);
        await RejectAsync<InvalidOperationException>(() => store.SaveDetailAsync(seed, Detail(seed), Coverage(), "reader-1", first.Document.LocalRevision));
        Require((await store.GetAsync(seed.Ticket))!.Detail is null);
    });
    await Check("Cancellation does not discard already committed tickets or create the next ticket", async () =>
    {
        var store = Store("cancel"); await store.ObserveSeedAsync(Seed()); using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await RejectAsync<OperationCanceledException>(() => store.ObserveSeedAsync(Seed("43"), cancelled.Token));
        Require((await store.GetStateAsync()).TicketCount == 1);
    });
    await Check("Literal search punctuation does not become FTS or SQL syntax", async () =>
    {
        var store = Store("search"); var seed = Seed(); await store.SaveDetailAsync(seed, Detail(seed, "Imprimante réseau"), Coverage(), "reader-1");
        Require((await store.SearchAsync(new() { Text = "\"imprimante\" OR * NEAR() -- '" })).Total == 1);
        Require((await store.SearchAsync(new() { Text = "\"*'()" })).Total == 0);
    });
    await Check("Metadata-only tickets are searchable by exact identifier including one digit", async () =>
    {
        var store = Store("numeric-search"); var one = Seed("7"); one.Title = "Connexion sans chiffre";
        var many = Seed("8765432"); many.Title = "Incident sans chiffre";
        await store.ObserveSeedAsync(one); await store.ObserveSeedAsync(many);
        Require((await store.SearchAsync(new() { Text = "7" })).Rows.Single().Ticket.Id == "7");
        Require((await store.SearchAsync(new() { Text = "8765432" })).Rows.Single().Ticket.Id == "8765432");
        Require((await store.SearchAsync(new() { Text = "876543" })).Total == 0);
    });
    await Check("Search paging and installation filter remain independent", async () =>
    {
        var store = Store("paging"); for (var i = 1; i <= 4; i++) await store.ObserveSeedAsync(Seed(i.ToString()));
        var page = await store.SearchAsync(new() { Offset = 2, Limit = 1 }); Require(page.Total == 4 && page.Rows.Count == 1 && page.Offset == 2);
        Require((await store.SearchAsync(new() { Installation = "https://absent.example" })).Total == 0);
    });
    await Check("A numeric lookup ranks its exact ticket before stronger content hits and preserves source filtering", async () =>
    {
        var store = Store("exact-identifier");
        for (var i = 1000; i < 1030; i++)
        {
            var related = Seed(i.ToString()); related.Title = "42 42 42 42"; related.Category = "";
            await store.ObserveSeedAsync(related);
        }
        var exact = Seed("42"); exact.Title = "Z " + string.Join(' ', Enumerable.Repeat("description détaillée du ticket", 60)); exact.Category = "";
        await store.ObserveSeedAsync(exact);
        var first = await store.SearchAsync(new() { Text = "42", Limit = 1 });
        Require(first.Total == 31 && first.Rows.Single().Ticket.Id == "42");
        Require((await store.SearchAsync(new() { Text = "42", Limit = 1, Offset = 1 })).Rows.Single().Ticket.Id != "42");
        Require((await store.SearchAsync(new() { Text = " 00042 ", Limit = 1 })).Rows.Single().Ticket.Id == "42");
        var other = Seed("42"); other.Ticket = new("42", "https://another-fixture.example/front/ticket.form.php?id=42");
        await store.ObserveSeedAsync(other);
        var both = await store.SearchAsync(new() { Text = "42", Limit = 2 });
        Require(both.Rows.Count == 2 && both.Rows.All(row => row.Ticket.Id == "42") && both.Rows.Select(row => row.Installation).Distinct().Count() == 2);
        var filtered = await store.SearchAsync(new() { Text = "42", Installation = "https://fixture.example/glpi", Limit = 1 });
        Require(filtered.Total == 31 && filtered.Rows.Single().Ticket.Url == exact.Ticket.Url);
        Require((await store.SearchAsync(new() { Text = "42", ResolvedOnly = true })).Total == 0);
    });
    await Check("A complete passage ranks before strong partial hits and remains visible on the first card", async () =>
    {
        var store = Store("all-terms");
        var partial = Seed("71");
        partial.Title = "Quartz quartz quartz";
        await store.ObserveSeedAsync(partial);
        var complete = Seed("72");
        complete.Title = "Quartz";
        var longPassage = string.Join(' ', Enumerable.Repeat("description détaillée", 85)) + " quartz ambre cobalt";
        await store.SaveDetailAsync(complete, Detail(complete, longPassage), Coverage(), "reader-1");
        var first = await store.SearchAsync(new() { Text = "quartz ambre cobalt", Limit = 1 });
        Require(first.Total == 2 && first.Rows.Single().Ticket.Id == "72");
        Require(first.Rows.Single().Citations.First().Excerpt.Contains("quartz ambre cobalt", StringComparison.Ordinal));
        var next = await store.SearchAsync(new() { Text = "quartz ambre cobalt", Limit = 1, Offset = 1 });
        Require(next.Total == 2 && next.Rows.Single().Ticket.Id == "71");
    });
    await Check("Literal coverage precedes an equivalent passage, which precedes a partial hit", async () =>
    {
        var store = Store("search-families");
        foreach (var (id, title) in new[] { ("101", "Courriel agenda"), ("102", "Messagerie agenda"), ("103", "Agenda agenda agenda"), ("104", "Messagerie") })
        {
            var seed = Seed(id); seed.Title = title; seed.Category = "";
            await store.ObserveSeedAsync(seed);
        }
        var result = await store.SearchAsync(new() { Text = "courriel agenda" });
        Require(result.Rows.Select(row => row.Ticket.Id).SequenceEqual(["101", "102", "103"]));
        Require(result.Rows[1].Citations.First().Excerpt.Contains("Messagerie agenda", StringComparison.Ordinal));
        Require(TicketLibraryResolutionService.RelatedPassageQuery(["courriel", "E104"]).Length == 0);
    });
    await Check("Global BM25 ranking selects the strongest match before limiting the first page", async () =>
    {
        var store = Store("ranking");
        for (var i = 1; i <= 30; i++)
        {
            var seed = Seed(i.ToString()); seed.Title = "A " + i; seed.Category = "";
            await store.SaveDetailAsync(seed, Detail(seed, "imprimante " + string.Join(' ', Enumerable.Repeat("texte secondaire sans rapport", 100))), Coverage(), "reader-1");
        }
        var best = Seed("99"); best.Title = "Z meilleure solution"; best.Category = "";
        await store.SaveDetailAsync(best, Detail(best, "imprimante réseau imprimante réseau imprimante réseau"), Coverage(), "reader-1");
        var result = await store.SearchAsync(new() { Text = "imprimante réseau", Limit = 1, ResolvedOnly = true });
        Require(result.Total == 31 && result.Rows.Single().Ticket.Id == "99" && result.Rows.Single().Score > 0);
    });
    await Check("Source enumeration and seed projection do not load ticket detail payloads", async () =>
    {
        var store = Store("sources"); var seed = Seed(); await store.SaveDetailAsync(seed, Detail(seed), Coverage(), "reader-1");
        Require((await store.ReadSourcesAsync()).SequenceEqual(new[] { "https://fixture.example/glpi" }));
        Require((await store.ReadSeedsAsync()).Single().IndexValues.SequenceEqual(seed.IndexValues));
    });
    await Check("NDJSON export preserves native values and cannot overwrite the active database", async () =>
    {
        var store = Store("export"); var seed = Seed(); await store.SaveDetailAsync(seed, Detail(seed, "Texte\u0092 natif"), Coverage(), "reader-1");
        var target = Path.Combine(root, "backup.ndjson"); await store.ExportAsync(target);
        var lines = File.ReadAllLines(target).Select(line => System.Text.Json.JsonDocument.Parse(line)).ToArray();
        try
        {
            Require(lines[0].RootElement.GetProperty("recordType").GetString() == "manifest");
            Require(lines.Count(line => line.RootElement.GetProperty("recordType").GetString() == "ticket") == 1);
            var chunk = lines.Single(line => line.RootElement.GetProperty("recordType").GetString() == "chunk" && line.RootElement.GetProperty("citation").GetProperty("isSolution").GetBoolean()).RootElement;
            Require(chunk.GetProperty("text").GetString() == "Texte\u0092 natif" && chunk.GetProperty("chunkKey").GetString()!.Length == 64);
            Require(chunk.GetProperty("citation").GetProperty("current").GetBoolean() && chunk.GetProperty("citation").GetProperty("url").GetString() == seed.Ticket.Url);
        }
        finally { foreach (var line in lines) line.Dispose(); }
        await RejectAsync<InvalidDataException>(() => store.ExportAsync(store.DatabasePath));
        await RejectAsync<InvalidDataException>(() => store.ExportAsync(store.DatabasePath + "-wal"));
    });
    await Check("Live network or redirected SQLite paths are rejected", async () =>
    {
        Reject<InvalidDataException>(() => new TicketLibraryStore("\\\\server\\shared\\library.db"));
        Reject<InvalidDataException>(() => new TicketLibraryStore("//server/shared/library.db"));
        if (!OperatingSystem.IsWindows())
        {
            var linked = Path.Combine(root, "linked"); Directory.CreateSymbolicLink(linked, root);
            Reject<InvalidDataException>(() => new TicketLibraryStore(Path.Combine(linked, "library.db")));
        }
        await Task.CompletedTask;
    });
    await Check("A future schema is rejected without rewriting its version", async () =>
    {
        var store = Store("future"); await store.InitializeAsync();
        using (var c = new SqliteConnection(store.ConnectionString)) { c.Open(); using var command = c.CreateCommand(); command.CommandText = "UPDATE ticket_library_schema SET version=999"; command.ExecuteNonQuery(); }
        await RejectAsync<InvalidDataException>(() => new TicketLibraryStore(store.DatabasePath).InitializeAsync());
    });
    await Check("Other modules can commit to their own tables in the same SQLite file", async () =>
    {
        var store = Store("shared-file"); await store.InitializeAsync();
        using (var c = new SqliteConnection(store.ConnectionString)) { c.Open(); using var command = c.CreateCommand(); command.CommandText = "CREATE TABLE team_fixture(id TEXT PRIMARY KEY); INSERT INTO team_fixture VALUES('independent')"; command.ExecuteNonQuery(); }
        await store.ObserveSeedAsync(Seed()); Require((await store.GetStateAsync()).TicketCount == 1);
    });
    await Check("A failed delta page rolls back all tickets and its cursor together", async () =>
    {
        var store = Store("atomic-page"); var identity = Guid.NewGuid().ToString("N");
        await TicketLibrarySyncService.Prepare(store, identity, default);
        var first = TicketLibraryRules.FromDetail(Seed("1"), Detail(Seed("1")), Coverage(), "reader-1"); first.CentralRevision = 1;
        var second = TicketLibraryRules.FromDetail(Seed("2"), Detail(Seed("2")), Coverage(), "reader-1"); second.CentralRevision = 2;
        var invalid = TicketLibraryRules.Copy(second); invalid.ContentHash = new('0', 64);
        await RejectAsync<InvalidDataException>(() => TicketLibrarySyncService.Apply(store, identity, 0, [new(1, first, null, "inserted"), new(2, invalid, null, "inserted")], default));
        Require((await store.GetStateAsync()).TicketCount == 0 && await TicketLibrarySyncService.Prepare(store, identity, default) == 0);
        await TicketLibrarySyncService.Apply(store, identity, 0, [new(1, first, null, "inserted"), new(2, second, null, "inserted")], default);
        Require((await store.GetStateAsync()).TicketCount == 2 && await TicketLibrarySyncService.Prepare(store, identity, default) == 2);
    });
    await Check("Returning to a previous central database queues current snapshots again", async () =>
    {
        var store = Store("central-switch"); var a = Guid.NewGuid().ToString("N"); var b = Guid.NewGuid().ToString("N");
        await store.ObserveSeedAsync(Seed()); await TicketLibrarySyncService.Prepare(store, a, default);
        await store.Run(c => TicketLibraryStore.Execute(c, null, "DELETE FROM ticket_library_outbox"), default);
        await TicketLibrarySyncService.Prepare(store, b, default); Require((await store.GetStateAsync()).PendingCount == 1);
        await store.Run(c => TicketLibraryStore.Execute(c, null, "DELETE FROM ticket_library_outbox"), default);
        await TicketLibrarySyncService.Prepare(store, a, default); Require((await store.GetStateAsync()).PendingCount == 1);
        await RejectAsync<InvalidOperationException>(() => TicketLibrarySyncService.Apply(store, b, 0, [], default));
    });
    await Check("Concurrent SQLite writers preserve the newer source version", async () =>
    {
        var store = Store("concurrent-local"); var a = Seed(); var b = Seed(); b.LastModifiedRaw = "2026-10-20 12:35"; b.LastModifiedAt = At(12, 35);
        await Task.WhenAll(store.SaveDetailAsync(a, Detail(a, "Ancienne"), Coverage(), "reader-1"), new TicketLibraryStore(store.DatabasePath).SaveDetailAsync(b, Detail(b, "Récente"), Coverage(), "reader-1"));
        Require((await store.GetAsync(a.Ticket))!.Detail!.Sections[0].Data.Rows[0][3] == "Récente");
    });
    await Check("Demo batch preserves all sixty real SQLite documents, confirmation proofs, outboxes and search citations", async () =>
    {
        var sandbox = Path.Combine(root, "GLPI-Pilot-Simulation-parity");
        using var scope = AppPaths.EnterSimulation(sandbox);
        var single = new TicketLibraryStore(Path.Combine(sandbox, "single.db"));
        var batch = new TicketLibraryStore(Path.Combine(sandbox, "batch.db"));
        var entries = Enumerable.Range(1, 60).Select(n => { var seed = Seed(n.ToString()); return (Seed: seed, Detail: Detail(seed), Coverage: Coverage()); }).ToArray();
        await single.SeedSimulationAsync(entries.Select(e => e.Seed)); await batch.SeedSimulationAsync(entries.Select(e => e.Seed));
        var timer = System.Diagnostics.Stopwatch.StartNew();
        foreach (var e in entries) await single.SaveDetailAsync(e.Seed, e.Detail, e.Coverage, "reader-1");
        var separateMs = timer.ElapsedMilliseconds; timer.Restart();
        Require(await batch.SeedSimulationDetailsAsync(entries, "reader-1") == 60);
        Console.WriteLine($"TRACE identical demo content: sixty transactions={separateMs} ms; one transaction={timer.ElapsedMilliseconds} ms");
        var reopened = new TicketLibraryStore(batch.DatabasePath);
        foreach (var e in entries)
        {
            var a = (await single.GetAsync(e.Seed.Ticket))!; var b = (await reopened.GetAsync(e.Seed.Ticket))!;
            Require(a.ContentHash == b.ContentHash && TicketLibraryRules.Serialize(a.Detail!) == TicketLibraryRules.Serialize(b.Detail!)
                && b is { DetailComplete: true, DetailsCurrent: true, ConfirmationPending: false, Pending: true, LocalRevision: 2 }
                && b.ConfirmedContentHash == b.ContentHash && Guid.TryParseExact(b.ConfirmationId, "N", out _));
        }
        Require((await reopened.GetStateAsync()) is { TicketCount: 60, ContentCount: 60, PendingCount: 60 });
        var results = await reopened.SearchAsync(new() { Text = "Redémarrer", ResolvedOnly = true, Limit = 100 });
        Require(results.Total == 60 && results.Rows.All(row => row.Citations.Any(c => c.IsSolution && c.Excerpt.Contains("Redémarrer", StringComparison.Ordinal))));
    });
    await Check("A cancelled or invalid late demo entry rolls back its entire batch and preserves preceding content", async () =>
    {
        var sandbox = Path.Combine(root, "GLPI-Pilot-Simulation-rollback"); using var scope = AppPaths.EnterSimulation(sandbox);
        var store = new TicketLibraryStore(Path.Combine(sandbox, "library.db"));
        var before = (await store.SaveDetailAsync(Seed("99"), Detail(Seed("99"), "Précédente"), Coverage(), "reader-1")).Document;
        using var cancel = new CancellationTokenSource();
        IEnumerable<(TicketLibrarySeed, TicketDetailResult, TicketLibraryCoverage)> CancelAfterFirst()
        {
            yield return (Seed("1"), Detail(Seed("1")), Coverage());
            cancel.Cancel(); yield return (Seed("2"), Detail(Seed("2")), Coverage());
        }
        await RejectAsync<OperationCanceledException>(() => store.SeedSimulationDetailsAsync(CancelAfterFirst(), "reader-1", cancel.Token));
        await RejectAsync<InvalidDataException>(() => store.SeedSimulationDetailsAsync(
            [(Seed("1"), Detail(Seed("1")), Coverage()), (Seed("2"), Detail(Seed("3")), Coverage())], "reader-1"));
        Require((await store.GetStateAsync()) is { TicketCount: 1, ContentCount: 1, PendingCount: 1 }
            && (await store.GetAsync(Seed("99").Ticket))!.ContentHash == before.ContentHash
            && (await store.SearchAsync(new() { Text = "Redémarrer", ResolvedOnly = false })).Total == 0);
    });
    await Check("Demo batch refuses ordinary storage and a sibling of its exact isolated storage root", async () =>
    {
        var store = Store("not-simulation");
        await RejectAsync<InvalidOperationException>(() => store.SeedSimulationDetailsAsync([], "reader-1"));
        var sandbox = Path.Combine(root, "GLPI-Pilot-Simulation-guard"); using var scope = AppPaths.EnterSimulation(sandbox);
        await RejectAsync<InvalidOperationException>(() => store.SeedSimulationDetailsAsync([], "reader-1"));
        var sibling = new TicketLibraryStore(Path.Combine(sandbox + "-other", "library.db"));
        await RejectAsync<InvalidOperationException>(() => sibling.SeedSimulationDetailsAsync([], "reader-1"));
        Require(!File.Exists(store.DatabasePath) && !File.Exists(sibling.DatabasePath));
    });
    await Check("All-tabs archive extends an unchanged ticket without losing either its original evidence or later full coverage", async () =>
    {
        var seed = Seed(); var store = Store("all-tabs");
        var narrow = TicketLibraryAcquisition.ReaderSignature;
        var wide = TicketLibraryAcquisition.AllTabsReader;
        var basic = await store.SaveDetailAsync(seed, Detail(seed), Coverage(), narrow);
        Require(!TicketLibraryStore.CanSkip(seed, basic.Document, wide));
        var expanded = Detail(seed);
        expanded.Tabs.Add(new() { Key = "cost", Name = "Coûts", Loaded = true });
        expanded.Sections.Add(new() { Name = "Coûts", Kind = "table", TabKey = "cost", Data = new() { Headers = ["Montant"], Rows = [["42"]], Complete = true } });
        var coverage = new TicketLibraryCoverage { TabsDiscovered = 2, TabsLoaded = 2, Complete = true };
        var archived = await store.SaveDetailAsync(seed, expanded, coverage, wide);
        Require(!archived.ConflictCreated && archived.Document.ReaderSignature == wide && archived.Document.Detail!.Sections.Count == 2);
        Require(TicketLibraryStore.CanSkip(seed, archived.Document, narrow) && TicketLibraryStore.CanSkip(seed, archived.Document, wide));
        var replay = await store.SaveDetailAsync(seed, Detail(seed), Coverage(), narrow);
        Require(!replay.ConflictCreated && replay.Document.ReaderSignature == wide && replay.Document.ContentHash == archived.Document.ContentHash);
        var changed = await store.SaveDetailAsync(seed, Detail(seed, "Solution incompatible"), Coverage(), narrow);
        Require(changed.ConflictCreated && (await store.GetConflictsAsync(changed.Document.Key)).Count == 1);

        var context = new TicketLibraryCaptureContext(archived.Document.Installation, new string('b', 64), wide);
        var run = await store.BeginCaptureAsync(context, "incremental");
        await store.FinishCaptureAsync(run, "paused", []);
        var reopened = Store("all-tabs");
        Require(await reopened.CaptureReadsAllTabsAsync(run, context with { ReaderSignature = narrow }, default));
        Require((await reopened.GetCaptureAsync(run)).AllTicketTabs);
    });
    await TicketLibraryCaptureChecks.Run(root, Check);
    if (args.Contains("--postgres", StringComparer.Ordinal)) await TicketLibraryPostgresChecks.Run(root, Check);
    Console.WriteLine($"{passed}/{total} ticket library checks passed.");
    return passed == total ? 0 : 1;
}
finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, recursive: true); }

TicketLibraryStore Store(string name) => new(Path.Combine(root, name + ".db"));
static DateTimeOffset At(int hour, int minute) => new(2026, 10, 20, hour, minute, 0, TimeSpan.Zero);
static TicketLibrarySeed Seed(string id = "42") => new()
{
    Ticket = new(id, "https://fixture.example/glpi/front/ticket.form.php?id=" + id), Title = "Imprimante réseau " + id,
    Status = "Résolu", StatusCode = 5, Category = "Matériel", LastModifiedRaw = "2026-10-20 12:34", LastModifiedAt = At(12, 34),
    LastModifiedReliable = true, LastModifiedPrecision = "minutes", ObservedAt = At(12, 40),
    Fields = new() { ["id"] = id, ["title"] = "Imprimante réseau " + id }, IndexHeaders = ["ID", "Titre"], IndexValues = [id, "Imprimante réseau " + id]
};
static TicketLibraryCoverage Coverage() => new() { TabsDiscovered = 1, TabsLoaded = 1, Complete = true };
static TicketDetailResult Detail(TicketLibrarySeed seed, string solution = "Redémarrer le service impression") => new()
{
    Ticket = seed.Ticket, Title = seed.Title, ReadAt = At(12, 40), Tabs = [new() { Key = "treatment", Name = "Traitement", Loaded = true }],
    Sections = [new() { Name = "Chronologie", Kind = "timeline", TabKey = "treatment", Data = new() { Headers = ["Type", "Date", "Auteur", "Contenu"], Rows = [new[] { "Solution", "2026-10-20", "Agent synthétique", solution }], Complete = true } }]
};
async Task Check(string name, Func<Task> body)
{
    total++; try { await body(); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception error) { Console.Error.WriteLine("FAIL " + name + ": " + error); }
}
static void Require(bool value) { if (!value) throw new InvalidOperationException("Assertion failed."); }
static void Reject<T>(Action body) where T : Exception { try { body(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
static async Task RejectAsync<T>(Func<Task> body) where T : Exception { try { await body(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
