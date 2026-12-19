using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// The trial journal as the page reaches it: who may record, what is kept, what leaves the workstation, and what is replayed.
internal static class RelaisJournalRuntimeChecks
{
    private static readonly string Site = ObjectIdentity.Installation(SessionFixture.SourceA);
    private const string Jam = "L’imprimante Orion est bloquée, que faire ?", Listing = "Y a-t-il un ticket sur l’imprimante Orion ?";

    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais journal: a recorded trial keeps each question with its steps and the operator's judgement, and its report carries no text", async () =>
        {
            await using var f = await FixtureAsync();
            var view = await f.Call("relais.journal.status");
            Require(!view.GetProperty("recording").GetBoolean() && view.GetProperty("last").ValueKind == JsonValueKind.Null, "Nothing is recorded before the operator asks for it.");
            await Refuse(() => f.Call("relais.journal.stop"), "Aucun essai");
            await Refuse(() => f.Call("relais.journal.review"), "Aucun journal");
            var before = await Ask(f, Jam);
            Require(!before.TryGetProperty("journal", out _) && !Directory.Exists(Path.Combine(f.Root, "Relais", "journaux")), "Without a recording, nothing is written and the answer carries no number.");

            view = await f.Call("relais.journal.start", new { name = "Matinée au guichet" });
            Require(view.GetProperty("recording").GetBoolean() && view.GetProperty("name").GetString() == "Matinée au guichet" && f.Events.Any(e => e.Name == "relais.journal.changed"), view.GetRawText());
            await Refuse(() => f.Call("relais.journal.delete"), "Arrêtez d’abord");
            var first = await Ask(f, Jam); var second = await Ask(f, Listing);
            Require(first.GetProperty("journal").GetInt32() == 1 && second.GetProperty("journal").GetInt32() == 2, "Each answer carries its number in the journal.");
            Require(Said(first) == Said(before), "Recording must not change the answer: " + Said(first) + " / " + Said(before));
            // A change is only prepared: what was understood of it is kept, and nothing is written to GLPI.
            Require((await f.Call("library.relais.action.prepare", new { question = "Ferme ce ticket", installation = Site })).GetProperty("state").GetString() == "clarify", "The change needs its ticket.");
            Require((await f.Call("relais.journal.status")).GetProperty("questions").GetInt32() == 3, "The request for a change is part of the trial.");

            await Refuse(() => f.Call("relais.journal.mark", new { number = 9, verdict = "bonne" }), "n’appartient pas");
            await Refuse(() => f.Call("relais.journal.mark", new { number = 1, verdict = "parfaite" }), "Avis inconnu");
            await Refuse(() => f.Call("relais.journal.mark", new { number = 1, verdict = "fausse", expected = "Orion" }), "numéro seul");
            Require((await f.Call("relais.journal.mark", new { number = 1, verdict = "bonne" })).GetProperty("known").ValueKind == JsonValueKind.Null, "Without an awaited ticket nothing is looked up.");
            Require((await f.Call("relais.journal.mark", new { number = 2, verdict = "fausse", expected = "#73102", comment = "Il fallait celui du guichet" })).GetProperty("known").GetBoolean(), "The awaited ticket is in the library.");
            Require(!(await f.Call("relais.journal.mark", new { number = 2, verdict = "incomplete", expected = "99999" })).GetProperty("known").GetBoolean(), "A ticket never collected is told apart.");
            await f.Call("relais.journal.mark", new { number = 2, verdict = "fausse", expected = "73102", comment = "Il fallait celui du guichet" });
            Require((await f.Call("relais.journal.status")).GetProperty("judged").GetInt32() == 2, "Two answers are judged, whatever the number of times.");

            var ended = await f.Call("relais.journal.stop");
            var target = new { essai = ended.GetProperty("id").GetString() };
            var folder = ended.GetProperty("folder").GetString()!; var report = ended.GetProperty("report").GetString()!;
            Require(folder.StartsWith(Path.Combine(f.Root, "Relais", "journaux"), StringComparison.Ordinal) && new[] { "LISEZ-MOI.txt", "journal-PRIVE.jsonl", "journal-PRIVE.html", "rapport-a-transmettre.json", "rapport-a-transmettre.md", "questions-PRIVE.json" }
                .All(name => File.Exists(Path.Combine(folder, name))), "The trial stays in its own folder: " + string.Join(", ", Directory.EnumerateFiles(folder).Select(Path.GetFileName)));
            foreach (var shared in new[] { report, await File.ReadAllTextAsync(Path.Combine(folder, "rapport-a-transmettre.md")) })
                foreach (var secret in new[] { "Orion", "Texte privé", "73101", "73102", "guichet", "Synthétique", "session-glpi", Site })
                    Require(!shared.Contains(secret, StringComparison.OrdinalIgnoreCase), "The report to hand over leaks « " + secret + " ».");
            var totals = JsonDocument.Parse(report).RootElement.GetProperty("totaux");
            Require(totals.GetProperty("questions").GetInt32() == 3 && totals.GetProperty("jugees").GetInt32() == 2 && totals.GetProperty("fausses").GetInt32() == 1 && totals.GetProperty("incompletes").GetInt32() == 0, "The last judgement counts: " + totals.GetRawText());
            var lines = (await File.ReadAllLinesAsync(Path.Combine(folder, "journal-PRIVE.jsonl"))).Select(line => JsonDocument.Parse(line).RootElement).ToList();
            var asked = lines.Where(line => line.GetProperty("type").GetString() == "question").ToList();
            string Steps(int at) => string.Join(",", asked[at].GetProperty("etapes").EnumerateArray().Select(step => step.GetProperty("etape").GetString()));
            Require(lines[0].GetProperty("type").GetString() == "debut" && lines[^1].GetProperty("type").GetString() == "fin" && asked.Count == 3 && asked[0].GetProperty("question").GetString() == Jam
                && Steps(0).Contains("lecture", StringComparison.Ordinal) && Steps(0).Contains("recherche", StringComparison.Ordinal) && Steps(0).Contains("modele", StringComparison.Ordinal) && Steps(1).Contains("lecture", StringComparison.Ordinal) && Steps(1).Contains("recherche", StringComparison.Ordinal)
                && asked[0].GetProperty("reponse").GetProperty("mode").GetString()!.Length > 0 && asked[2].GetProperty("reponse").GetProperty("mode").GetString() == "action", "The journal tells what each question went through: " + Steps(0) + " / " + Steps(1));

            // The same questions, with the tickets awaited, on this version or on the next one.
            Require((await f.Call("relais.journal.replay", target)).GetProperty("count").GetInt32() >= 2, "The trial becomes a set of questions for the bench.");
            f.Host.SavePath = Path.Combine(f.Root, "rapport.json");
            Require((await f.Call("relais.journal.save", target)).GetProperty("path").GetString() == f.Host.SavePath && await File.ReadAllTextAsync(f.Host.SavePath) == report, "The saved copy is the report read on the page.");
            await f.Call("relais.journal.save", new { target.essai, texts = true });
            Require(f.Host.SaveRequests[^1].SuggestedName == RelaisJournalRun.Report && await File.ReadAllTextAsync(f.Host.SavePath) == report,
                "Le rapport à transmettre reste sans texte même si l’appel réclame les textes.");
            Require((await f.Call("relais.journal.review", target)).GetProperty("report").GetString() == report, "A trial reviewed again says the same.");
            Require(!(await Ask(f, Jam)).TryGetProperty("journal", out _), "After the end, nothing more is kept.");
            await Refuse(() => f.Call("relais.journal.delete"), "Aucun journal");
            await f.Call("relais.journal.delete", target);
            Require(!Directory.Exists(folder) && (await f.Call("relais.journal.status")).GetProperty("last").ValueKind == JsonValueKind.Null, "An erased trial leaves nothing.");
        }),
        ("Relais journal: la fermeture attend la dernière réponse numérotée", async () =>
        {
            await using var f = await FixtureAsync();
            await f.Call("relais.journal.start");
            // Hold the write queue as a slow disk would, without delaying the answer.
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var run = (RelaisJournalRun)typeof(PilotApplication).GetField("_relaisJournal", flags)!.GetValue(f.App)!;
            var disk = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var queue = typeof(RelaisJournalRun).GetField("_pending", flags)!;
            queue.SetValue(run, disk.Task);
            try
            {
                var answer = await Ask(f, Jam).WaitAsync(TimeSpan.FromSeconds(10));
                Require(answer.GetProperty("journal").GetInt32() == 1, "La réponse arrive avant l’écriture.");
                var closing = f.App.DisposeAsync().AsTask();
                await Task.WhenAny(closing, Task.Delay(250));
                Require(!closing.IsCompleted, "La fermeture attend l’écriture en cours.");
            }
            finally
            {
                disk.SetResult();
                await f.App.DisposeAsync();
                await (Task)queue.GetValue(run)!;
            }
            var review = RelaisJournalReview.Read(File.ReadLines(Path.Combine(run.Folder, RelaisJournalRun.FileName)));
            Require(review.Entries.Single().Number == 1, "La dernière réponse reste lisible après fermeture.");
        }),
        ("Relais journal: l’essai affiché prime sur la date du poste", async () =>
        {
            await using var f = await FixtureAsync();
            await f.Call("relais.journal.start");
            await Ask(f, Jam);
            await Ask(f, Listing);
            var first = (await f.Call("relais.journal.stop")).GetProperty("folder").GetString()!;
            var file = Path.Combine(first, RelaisJournalRun.FileName);
            var lines = await File.ReadAllLinesAsync(file);
            var header = System.Text.Json.Nodes.JsonNode.Parse(lines[0])!;
            header["debut"] = DateTimeOffset.Now.AddDays(1);
            lines[0] = header.ToJsonString();
            await File.WriteAllLinesAsync(file, lines);

            var trial = await f.Call("relais.journal.start");
            await Ask(f, Listing);
            var shown = await f.Call("relais.journal.stop");
            var target = new { essai = trial.GetProperty("id").GetString() };
            f.Host.SavePath = Path.Combine(f.Root, "copie.json");
            await f.Call("relais.journal.save", target);
            var replay = await f.Call("relais.journal.replay", target);
            await f.Call("relais.journal.delete", target);
            Require(File.Exists(file) && !Directory.Exists(shown.GetProperty("folder").GetString()), "Seul l’essai affiché est effacé.");
            Require(await File.ReadAllTextAsync(f.Host.SavePath) == shown.GetProperty("report").GetString()
                && replay.GetProperty("count").GetInt32() == 1, "La copie et le rejeu portent sur l’essai affiché.");
            await Refuse(() => f.Call("relais.journal.delete", target), "Aucun journal");
            Require(File.Exists(file), "Un essai disparu ne peut pas en désigner un autre.");
        }),
        ("Relais journal: an end user or a locked session records nothing, and a folder that can no longer be written ends the recording, not the answer", async () =>
        {
            await using var f = await FixtureAsync();
            await f.Call("relais.journal.start");
            f.App.UseOperatorFixture("user");
            foreach (var operation in new[] { "relais.journal.status", "relais.journal.start", "relais.journal.stop", "relais.journal.review", "relais.journal.replay", "relais.journal.delete" })
                await Refuse(() => f.Call(operation), "Technicien ou Administrateur");
            // Answered or refused, the question of an end user is never recorded, even while a technician left a recording on.
            foreach (var question in new[] { "Bonjour", Jam })
                try { Require(!(await f.Call("relais.agent.ask", new { question })).TryGetProperty("journal", out _), "An end user's answer carries no number."); }
                catch (InvalidOperationException) { }
            f.App.UseOperatorFixture("tech");
            Require((await f.Call("relais.journal.status")).GetProperty("questions").GetInt32() == 0, "Nothing was kept of it.");
            f.App.SessionLocked = true;
            Require((await f.Call("relais.journal.status")).GetProperty("unavailable").GetBoolean(), "A locked session shows nothing of the trial.");
            await Refuse(() => f.Call("relais.journal.stop"), "Déverrouillez");
            f.App.SessionLocked = false;
            Require((await Ask(f, Jam)).GetProperty("journal").GetInt32() == 1, "The recording goes on.");
            // L’écriture suit la réponse en file : laisser la file se fermer avant d’ôter le dossier, sinon le journal est encore ouvert.
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var run = (RelaisJournalRun)typeof(PilotApplication).GetField("_relaisJournal", flags)!.GetValue(f.App)!;
            await run.DrainAsync();
            var folder = Directory.EnumerateDirectories(Path.Combine(f.Root, "Relais", "journaux")).Single();
            Directory.Delete(folder, recursive: true);
            var answered = await Ask(f, Listing);
            var view = JsonSerializer.SerializeToElement(f.Events.Last(e => e.Name == "relais.journal.changed").Data);
            Require(!answered.TryGetProperty("journal", out _) && Said(answered).Length > 0 && !view.GetProperty("recording").GetBoolean() && view.GetProperty("notice").GetString()!.Contains("n’a pas pu être écrit", StringComparison.Ordinal),
                "The answer arrives all the same, and the page is told: " + view.GetRawText());
        })
    ];

    private static void Require(bool ok, string message) { if (!ok) throw new InvalidDataException(message); }
    private static async Task Refuse(Func<Task> act, string because)
    {
        try { await act(); }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or UnauthorizedAccessException) { Require(error.Message.Contains(because, StringComparison.Ordinal), "Another refusal: " + error.Message); return; }
        throw new InvalidDataException("Accepted: " + because);
    }
    private static Task<JsonElement> Ask(SessionFixture f, string question) => f.Call("library.relais.ask", new { question, installation = Site, useModel = true, sheets = false });
    // What the person reads, without the times.
    private static string Said(JsonElement answer) => answer.GetProperty("mode").GetString() + "|" + answer.GetProperty("message").GetString() + "|" + answer.GetProperty("sources").GetRawText() + "|" + answer.GetProperty("similar").GetRawText();
    private static async Task<SessionFixture> FixtureAsync()
    {
        var f = new SessionFixture();
        await f.App.SaveRelaisBenchLibraryFixture("73101", "Imprimante Orion bloquée", 6);
        await f.App.SaveRelaisBenchLibraryFixture("73102", "Imprimante Orion du guichet hors service", 6);
        f.App.ScriptRelaisModelFixture((kind, text, _) => Task.FromResult(kind switch
        {
            "understand" => JsonSerializer.Serialize(new { objet = "imprimante Orion bloquée", genre = "recherche", recherche = "imprimante Orion bloquée" }),
            "write" => "Utiles : 1\nRemplacez le galet [1].", "general" => "Connu : oui\nEssayez un autre câble.", _ => ""
        }));
        return f;
    }
}
