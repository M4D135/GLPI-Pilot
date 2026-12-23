using System.Text.Json;
using GlpiPilot.Core;

internal static class EvidenceChecks
{
    private const string Verified = "Le service écoute sur le port 443 après le redémarrage du serveur.";

    internal static async Task RunAsync()
    {
        foreach (var (label, answer, sources, accepted) in new (string, string, string[], bool)[]
        {
            ("exact original passage with its citation", Verified + " [1]", [Verified], true),
            ("whole original across two lines", "Ne redémarrez pas le module.\nLe contrôle est en cours. [1]", ["Ne redémarrez pas le module.\nLe contrôle est en cours."], true),
            ("a line losing the condition of a multiline original", "Redémarrez le module. [1]", ["Seulement après autorisation.\nRedémarrez le module."], false),
            ("empty wording", "", [Verified], false),
            ("no evidence", Verified + " [1]", [], false),
            ("missing citation", Verified, [Verified], false),
            ("extra citation to an unrelated passage", Verified + " [1][2]", [Verified, "Le clavier a été remplacé."], false),
            ("two independent copies document the same statement", Verified + " [1][2]", [Verified, Verified], true),
            ("zero citation", Verified + " [0]", [Verified], false),
            ("out-of-range citation", Verified + " [2]", [Verified], false),
            ("one unsupported factual paragraph", Verified + " [1]\nLe pare-feu autorise tous les accès.", [Verified], false),
            ("invented precise port", "Le service écoute sur le port 8443 après le redémarrage du serveur. [1]", [Verified], false),
            ("precise value present only in an uncited source", "Le service écoute sur le port 8443 après le redémarrage du serveur. [1]", [Verified, "Le second service utilise le port 8443."], false),
            ("contradiction of an observed failure", "Le redémarrage du serveur a résolu le problème. [1]", ["Le redémarrage du serveur a échoué ; le problème persiste."], false),
            ("unsupported imperative built from shared words", "Désactivez définitivement l’antivirus et redémarrez le serveur. [1]", ["Le serveur a été redémarré ; l’antivirus n’a pas été modifié."], false),
            ("unsupported imperative hidden in a short heading", "Désactivez l’antivirus :\nL’antivirus contrôle les fichiers. [1]", ["L’antivirus contrôle les fichiers."], false),
            ("opposite negation despite identical vocabulary", "La sauvegarde a réussi et les fichiers ont été récupérés. [1]", ["La sauvegarde n’a pas réussi et les fichiers n’ont pas été récupérés."], false),
            ("uncertainty removed from an original sentence", "Le certificat est valide. [1]", ["On ignore si le certificat est valide."], false),
            ("conditional prerequisite removed from a procedure", "Redémarrez le serveur. [1]", ["Si la sauvegarde est terminée, redémarrez le serveur."], false)
        }) await MasterCheck.Run("evidence gate: " + label, () =>
        {
            MasterCheck.Require(RelaisEvidenceGate.Accept(answer, sources) == accepted,
                "Admission disagrees with source semantics: " + answer + " Sources: " + string.Join(" | ", sources));
        });

        using var strict = RelaisChatPolicy.Use(RelaisChatPolicy.Snapshot(PolicyChecks.Configuration, "technical"));
        await MasterCheck.Run("a clipped preview selects the original and never validates a missing final qualification", async () =>
        {
            var original = string.Concat(Enumerable.Repeat("Le module est actuellement en observation. ", 15)) + "La réparation reste à confirmer.";
            var preview = RelaisAnswer.TicketPiece("Module", "Support", "Module arrêté", original, false);
            MasterCheck.Require(preview.Contains("Aperçu incomplet") && !preview.Contains("reste à confirmer"), "a clipped source was presented as a complete passage");
            Task<string> Select(RelaisWriting _, string text, CancellationToken ct, Action<string>? stream) => Task.FromResult("Utiles : 1\n[1]");
            var reply = await RelaisAnswer.ComposeAsync(Select, [preview], false, true, false, new("Quel est le résultat ?"), null, CancellationToken.None, excerpts: [original]);
            MasterCheck.Require(reply.Text.Length == 0 && reply.Cited.SequenceEqual([1]) &&
                !RelaisEvidenceGate.Accept(RelaisAnswer.Part(original, 520) + " [1]", [original]), "a cut prefix could stand in for the whole evidence");
        });
        await MasterCheck.Run("strict Compose with no sources abstains without a writer call or a visible draft", async () =>
        {
            int calls = 0, shown = 0;
            Task<string> Write(RelaisWriting _, string text, CancellationToken ct, Action<string>? stream)
            { calls++; stream?.Invoke("Réponse inventée."); return Task.FromResult("Réponse inventée."); }
            var answer = await RelaisAnswer.ComposeAsync(Write, [], false, false, true, new("Quelle procédure utiliser ?"), _ => shown++, CancellationToken.None);
            MasterCheck.Require(calls == 0 && shown == 0 && answer.Text.Length == 0 && answer.Cited.Count == 0, "empty evidence invoked General or exposed generated text");
        });
        await MasterCheck.Run("strict Compose with all sources rejected never falls through to General", async () =>
        {
            int calls = 0, shown = 0;
            Task<string> Write(RelaisWriting _, string text, CancellationToken ct, Action<string>? stream)
            { calls++; stream?.Invoke("Brouillon sans preuve."); return Task.FromResult("Utiles : aucun\nBrouillon sans preuve."); }
            var answer = await RelaisAnswer.ComposeAsync(Write, [Verified], false, false, true, new("Quel autre port ?"), _ => shown++, CancellationToken.None);
            MasterCheck.Require(calls == 1 && shown == 0 && answer.Text.Length == 0 && answer.Cited.Count == 0, "rejected pieces invoked a general answer or streamed a draft");
        });
        await MasterCheck.Run("strict Compose returns an admitted answer only after the writer finishes", async () =>
        {
            int calls = 0, shown = 0; bool offeredStream = false;
            Task<string> Write(RelaisWriting _, string text, CancellationToken ct, Action<string>? stream)
            { calls++; offeredStream = stream is not null; stream?.Invoke(Verified); return Task.FromResult("Utiles : 1\n" + Verified + " [1]"); }
            var answer = await RelaisAnswer.ComposeAsync(Write, [Verified], false, true, true, new("Quel port utilise le service ?"), _ => shown++, CancellationToken.None);
            MasterCheck.Require(calls == 1 && !offeredStream && shown == 0 && answer.Text.Contains(Verified, StringComparison.Ordinal) && answer.Cited.SequenceEqual([1]), "admitted reply leaked before checking or lost its citation");
        });
        await MasterCheck.Run("a ticket description cannot be emitted as its documented resolution", async () =>
        {
            const string symptom = "Le clavier a cessé de répondre.";
            var input = RelaisAnswer.TicketPiece("Périphérique", "", symptom, Verified, false);
            Task<string> Write(RelaisWriting _, string text, CancellationToken ct, Action<string>? stream) =>
                Task.FromResult("Utiles : 1\n" + symptom + " [1]");
            var answer = await RelaisAnswer.ComposeAsync(Write, [input], false, true, true, new("Quel geste a été fait ?"),
                null, CancellationToken.None, excerpts: [Verified]);
            MasterCheck.Require(answer.Text.Length == 0, "a symptom was rendered as an attested action");
            Task<string> Exact(RelaisWriting _, string text, CancellationToken ct, Action<string>? stream) =>
                Task.FromResult("Utiles : 1\n" + Verified + " [1]");
            answer = await RelaisAnswer.ComposeAsync(Exact, [input], false, true, true, new("Quel geste a été fait ?"),
                null, CancellationToken.None, excerpts: [Verified]);
            MasterCheck.Require(answer.Text.Contains(Verified, StringComparison.Ordinal), "the actual solution was discarded with the metadata");
        });
        await MasterCheck.Run("strict Compose replaces an invented value with source references and never shows the rejected draft", async () =>
        {
            var visible = new List<string>();
            Task<string> Write(RelaisWriting _, string text, CancellationToken ct, Action<string>? stream)
            { stream?.Invoke("Le service écoute sur le port 8443. [1]"); return Task.FromResult("Utiles : 1\nLe service écoute sur le port 8443. [1]"); }
            var answer = await RelaisAnswer.ComposeAsync(Write, [Verified], false, true, true, new("Quel port ?"), visible.Add, CancellationToken.None);
            MasterCheck.Require(answer.Text.Length == 0 && answer.Cited.SequenceEqual([1]) && visible.Count == 0, "fabricated draft escaped or removed the exact-excerpt fallback sources");
            var quote = RelaisAnswer.Quote([("Ticket vérifié", RelaisAnswerText.Steps(Verified))], true, true, new("Quel port ?"));
            MasterCheck.Require(quote.Text.Contains(Verified, StringComparison.Ordinal) && !quote.Text.Contains("8443", StringComparison.Ordinal), "deterministic fallback changed the original evidence");
        });
        await MasterCheck.Run("a second citation that does not support the sentence is also removed from the fallback cards", async () =>
        {
            Task<string> Write(RelaisWriting _, string text, CancellationToken ct, Action<string>? stream) =>
                Task.FromResult("Utiles : 1, 2\n" + Verified + " [1][2]");
            var answer = await RelaisAnswer.ComposeAsync(Write, [Verified, "Le clavier a été remplacé."], false, true, true,
                new("Quel port utilise le service ?"), null, CancellationToken.None);
            MasterCheck.Require(answer.Cited.SequenceEqual([1]), "an unrelated fallback card survived citation validation");
        });
        await MasterCheck.Run("question and previous model answer do not authorize a new precise value", async () =>
        {
            Task<string> Write(RelaisWriting _, string text, CancellationToken ct, Action<string>? stream) => Task.FromResult("Utiles : 1\nLe service écoute sur le port 8443. [1]");
            var prior = new RelaisThread("service", "Port ?", "Le port 8443 est adapté.", ["ticket:42"], ["ticket:42"]);
            var answer = await RelaisAnswer.ComposeAsync(Write, [Verified], false, true, true, new("Peut-on utiliser le port 8443 ?", prior), null, CancellationToken.None);
            MasterCheck.Require(answer.Text.Length == 0 && answer.Cited.SequenceEqual([1]), "a question or untrusted previous output was mistaken for evidence");
        });
        await MasterCheck.Run("strict Compose preserves the selected original source after citation renumbering", async () =>
        {
            const string selected = "Le tunnel utilise le port 8443 après le redémarrage du routeur.";
            Task<string> Write(RelaisWriting _, string text, CancellationToken ct, Action<string>? stream) => Task.FromResult("Utiles : 2\n" + selected + " [2]");
            var answer = await RelaisAnswer.ComposeAsync(Write, [Verified, selected], false, true, true, new("Quel port du tunnel ?"), null, CancellationToken.None);
            MasterCheck.Require(answer.Cited.SequenceEqual([2]) && answer.Text.Contains(selected, StringComparison.Ordinal) && answer.Text.Contains("[1]", StringComparison.Ordinal) && !answer.Text.Contains("[2]", StringComparison.Ordinal), "admission compared the renumbered citation with the wrong source");
        });
        await MasterCheck.Run("strict casual conversation uses fixed courtesy and unknown answers without a model", async () =>
        {
            int calls = 0;
            var talk = new RelaisTalk { Write = (_, _, _, _) => { calls++; return Task.FromResult("Sans preuve."); } };
            var greeting = await RelaisAnswer.TalkAsync(talk, null, "bonjour", CancellationToken.None);
            var unknown = await RelaisAnswer.TalkAsync(talk, null, "Comment configurer une passerelle inconnue ?", CancellationToken.None);
            MasterCheck.Require(calls == 0 && greeting.Length > 0 && unknown == RelaisChatPolicy.Unknown, "conversation invoked generation or invented an answer");
        });
        await MasterCheck.Run("live protocol keeps the whole original condition and rejects invented prose beside a genuine quote", () =>
        {
            const string original = "Si la sauvegarde est terminée, redémarrez le serveur. On ignore si le certificat est valide.";
            var source = new RelaisAgentCitation("S1", "Ticket vérifié", original, "42", "https://glpi-fixture.invalid/front/ticket.form.php?id=42");
            var output = RelaisAgentProtocol.VerifiedAnswer(JsonSerializer.Serialize(new { answer = "Le certificat est valide, redémarrez immédiatement.", source = "S1", quote = "redémarrez le serveur" }), [source]);
            MasterCheck.Require(output is not null && output.Contains("« " + original + " » [S1]", StringComparison.Ordinal)
                && !output.Contains("immédiatement", StringComparison.Ordinal) && !output.Contains("Le certificat est valide", StringComparison.Ordinal),
                "a genuine quote authorized unsupported prose or lost its prerequisite and uncertainty");
            MasterCheck.Require(RelaisAgentProtocol.VerifiedAnswer(JsonSerializer.Serialize(new { answer = "Inventé", source = "S9", quote = "redémarrez le serveur" }), [source]) is null,
                "an unknown live source key was accepted");
        });
        await ToolboxChecksAsync();
    }

    private static async Task ToolboxChecksAsync()
    {
        await MasterCheck.Run("an unread title is a discoverable lead but cannot be cited as evidence", async () =>
        {
            var tools = new FixtureTools();
            var found = await tools.RunAsync(RelaisTools.Search, JsonSerializer.SerializeToElement(new { question = "serveur" }), _ => { }, CancellationToken.None);
            MasterCheck.Require(!found.Failed && tools.Knows("42") && tools.Tickets.Count == 1 && tools.Tickets[0].IndexOnly
                && tools.SourceIds.Count == 0 && found.Text.Contains("détail non lu", StringComparison.Ordinal), "search title became a content source or cannot be read next");
            var sourced = RelaisHarnessAnswer.Sourced(Result("Le service écoute sur le port 8443. [42]"), tools);
            MasterCheck.Require(sourced.Cited.Count == 0 && sourced.Text == RelaisChatPolicy.Unknown, "OpenCode cited an index-only title as a solution");
        });
        await MasterCheck.Run("lire_ticket upgrades a found title to verified content before it becomes citable", async () =>
        {
            var tools = new FixtureTools();
            await tools.RunAsync(RelaisTools.Search, JsonSerializer.SerializeToElement(new { question = "serveur" }), _ => { }, CancellationToken.None);
            var read = await tools.RunAsync(RelaisTools.Read, JsonSerializer.SerializeToElement(new { ticket = "42" }), _ => { }, CancellationToken.None);
            MasterCheck.Require(!read.Failed && tools.Reads == 1 && !tools.Tickets.Single().IndexOnly && tools.SourceIds.SequenceEqual(["42"]), "live detail was not required for source admission");
            var sourced = RelaisHarnessAnswer.Sourced(Result(Verified + " [42]"), tools);
            MasterCheck.Require(sourced.Cited.Count == 1 && sourced.Text.Contains(Verified, StringComparison.Ordinal) && sourced.Text.Contains("[1]", StringComparison.Ordinal), "verified passage was lost or citations were not normalized");
        });
        await MasterCheck.Run("a model cannot read an arbitrary ticket id it has neither found nor been given", async () =>
        {
            var tools = new FixtureTools();
            var output = await tools.RunAsync(RelaisTools.Read, JsonSerializer.SerializeToElement(new { ticket = "42" }), _ => { }, CancellationToken.None);
            MasterCheck.Require(output.Failed && tools.Reads == 0 && tools.SourceIds.Count == 0, "guessed ticket id reached a detail reader");
        });
        await MasterCheck.Run("OpenCode without a read source yields strict unknown, including recalled propositions", () =>
        {
            var tools = new FixtureTools(); tools.Recalled.Add(new("memory-1", "proposition", "Utiliser le port 8443.", DateTimeOffset.UtcNow));
            var sourced = RelaisHarnessAnswer.Sourced(Result("Le service écoute sur le port 8443."), tools);
            MasterCheck.Require(sourced.Cited.Count == 0 && sourced.Text == RelaisChatPolicy.Unknown, "an unverified remembered proposition became a technical fact");
        });
        await MasterCheck.Run("a text that a technician asked for is kept as written, and said to need proofreading", () =>
        {
            const string letter = "Bonjour,\n\nNous avons fermé votre demande : l’imprimante du [à compléter] est réparée.";
            var tools = new FixtureTools { FreeText = true };
            var sourced = RelaisHarnessAnswer.Sourced(Result(letter), tools);
            MasterCheck.Require(sourced.Cited.Count == 0 && sourced.Text == letter && RelaisHarnessAnswer.Mark(tools, 0, Result(letter)) == RelaisHarnessAnswer.Proofread,
                "a requested text was replaced by a refusal, or shown without its warning: " + sourced.Text);
            var read = new FixtureTools { FreeText = true }; read.Tickets.Add(FixtureTools.Detail);
            var cited = RelaisHarnessAnswer.Sourced(Result("Le service écoute sur le port 8443. [42]"), read);
            MasterCheck.Require(!cited.Text.Contains("8443", StringComparison.Ordinal), "a false value was shown under the name of a read ticket");
        });
        await MasterCheck.Run("OpenCode invented numeric output is replaced by the exact read passage", () =>
        {
            var tools = new FixtureTools(); tools.Tickets.Add(FixtureTools.Detail);
            var sourced = RelaisHarnessAnswer.Sourced(Result("Le service écoute sur le port 8443. [42]"), tools);
            MasterCheck.Require(sourced.Cited.Count == 1 && sourced.Text.Contains("« " + Verified + " » [1]", StringComparison.Ordinal)
                && !sourced.Text.Contains("8443", StringComparison.Ordinal), "unverified generated text escaped exact-excerpt replacement");
        });
        await MasterCheck.Run("OpenCode unsupported outcome is replaced by the exact failed result", () =>
        {
            const string failed = "Le redémarrage du serveur a échoué ; le problème persiste.";
            var tools = new FixtureTools(); tools.Tickets.Add(FixtureTools.Detail with { Solution = failed });
            var sourced = RelaisHarnessAnswer.Sourced(Result("Le redémarrage du serveur a résolu le problème. [42]"), tools);
            MasterCheck.Require(sourced.Text.Contains(failed, StringComparison.Ordinal) && !sourced.Text.Contains("a résolu", StringComparison.Ordinal), "contradictory OpenCode result was admitted");
        });
        await MasterCheck.Run("a read ticket cited by OpenCode cannot replace the requested ticket", () =>
        {
            var tools = new FixtureTools();
            tools.Tickets.Add(FixtureTools.Detail);
            tools.Tickets.Add(new("73", "https://glpi-fixture.invalid/front/ticket.form.php?id=73", "Clavier", Solution: "Le clavier a été remplacé."));
            var sourced = RelaisHarnessAnswer.Sourced(Result(Verified + " [42][73]"), tools, "Quel port est indiqué dans le ticket #42 ?");
            MasterCheck.Require(sourced.Cited.Count == 1 && sourced.Cited[0].Ticket?.Id == "42" && sourced.Others.Count == 0 &&
                !sourced.Text.Contains("clavier", StringComparison.OrdinalIgnoreCase), "an unrelated read ticket was cited or shown as a nearby card");
            var absent = RelaisHarnessAnswer.Sourced(Result("Le clavier a été remplacé. [73]"), tools, "Le ticket #42 prescrit-il de remplacer le clavier ?");
            MasterCheck.Require(absent.Cited.Count == 0 && !absent.Text.Contains("a été remplacé", StringComparison.Ordinal), "the component certified an action from a different ticket");
        });
        await MasterCheck.Run("a verified native ticket count replaces all generated wording including an invented solved status", () =>
        {
            var tools = new FixtureTools(); tools.Counts.Add("Total : 180000 tickets");
            var valid = RelaisHarnessAnswer.Sourced(Result("Il y a 180000 tickets."), tools);
            var invalid = RelaisHarnessAnswer.Sourced(Result("Il y a 180000 tickets. Désactivez l’antivirus."), tools);
            var falseStatus = RelaisHarnessAnswer.Sourced(Result("Les 180000 tickets sont tous résolus."), tools);
            MasterCheck.Require(valid.Text == "Total : 180000 tickets" && invalid.Text == valid.Text && falseStatus.Text == valid.Text,
                "count evidence authorized unrelated advice, an invented outcome or regenerated count wording");
            var count = RelaisHarnessAnswer.Sourced(Result("Total"), tools, "Combien de tickets sont ouverts ?");
            var repair = RelaisHarnessAnswer.Sourced(Result("Total"), tools, "Comment rétablir la prise réseau dans ce ticket ?");
            var duration = RelaisHarnessAnswer.Sourced(Result("Total"), tools, "Combien de temps a duré la panne du ticket ?");
            var hardware = RelaisHarnessAnswer.Sourced(Result("Total"), tools, "Combien de claviers ce ticket mentionne-t-il ?");
            MasterCheck.Require(count.Text == valid.Text && repair.Text == RelaisChatPolicy.Unknown && duration.Text == RelaisChatPolicy.Unknown && hardware.Text == RelaisChatPolicy.Unknown,
                "a count of tickets was offered as evidence for a repair or its duration");
        });
    }

    private static RelaisHarnessResult Result(string text) => new("", text, [], 0, 0, 0, 0, 0, 0);

    private sealed class FixtureTools() : RelaisToolbox(null)
    {
        internal static readonly RelaisToolTicket Detail = new("42", "https://glpi-fixture.invalid/front/ticket.form.php?id=42", "Incident serveur", Solution: Verified);
        internal int Reads;
        protected override Task<IReadOnlyList<RelaisToolTicket>> SearchAsync(string question, CancellationToken ct) => Task.FromResult<IReadOnlyList<RelaisToolTicket>>([Detail with { Solution = "", IndexOnly = true }]);
        protected override Task<RelaisToolTicket?> ReadAsync(string ticket, CancellationToken ct) { Reads++; return Task.FromResult<RelaisToolTicket?>(ticket == "42" ? Detail : null); }
        protected override Task<string> CountAsync(RelaisToolCall call, CancellationToken ct) => Task.FromResult("Total : 180000 tickets");
    }
}
