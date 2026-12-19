using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// The memory of the assistant as the page reaches it: cards, confirmations, spaces, what it does to a question, and what never sees it.
internal static class RelaisMemoryRuntimeChecks
{
    private static readonly string Site = ObjectIdentity.Installation(SessionFixture.SourceA);
    private const string Jam = "L’imprimante Orion est bloquée";

    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais memory: KBZA distinguishes an incomplete privacy check from a detected secret before capture", () =>
        {
            Require(PilotApplication.KbzaCaptureRefusal(null) is null, "A completed negative check permits capture.");
            var secret = RelaisMemorySecrets.Found("Le mot de passe de la borne est Zephyr-2041!");
            Require(PilotApplication.KbzaCaptureRefusal(secret) == "Cet échange contient un secret détecté ; il n’a pas été conservé dans KBZA.",
                "An identified secret must refuse capture and explain the finding.");
            // Feed the classifier outcome, without making runtime load part of the test.
            Require(PilotApplication.KbzaCaptureRefusal(RelaisMemorySecrets.IncompleteCheck)
                == "Le contrôle de confidentialité n’a pas pu se terminer. KBZA n’a pas conservé cet échange.",
                "An incomplete check must refuse capture and explain the incomplete inspection.");
            return Task.CompletedTask;
        }),
        ("Relais memory: a sentence makes a card, and nothing is kept nor written without its click", async () =>
        {
            await using var f = await FixtureAsync();
            var file = Path.Combine(f.Root, RelaisMemoryStore.FileName);
            var reply = await Ask(f, "Retiens que les imprimantes Orion se purgent depuis Vega");
            var card = reply.GetProperty("memoryCard");
            Require(reply.GetProperty("mode").GetString() == "memory" && card.GetProperty("action").GetString() == "keep" && card.GetProperty("kind").GetString() == RelaisMemoryItem.Instruction
                && card.GetProperty("text").GetString()!.Contains("imprimantes Orion se purgent depuis Vega", StringComparison.Ordinal), reply.GetRawText());
            var list = await f.Call("relais.memory.list");
            Require(list.GetProperty("available").GetBoolean() && list.GetProperty("items").GetArrayLength() == 0 && list.GetProperty("pending").GetArrayLength() == 1 && !File.Exists(file), "A proposal must wait in memory only.");
            var token = card.GetProperty("token").GetString()!;
            await Refuse(() => Save(f, token, card.GetProperty("text").GetString()!, confirmed: false), "Confirmez");
            var saved = await Save(f, token, "Les imprimantes Orion se purgent depuis Vega, jamais au poste");
            Require(saved.GetProperty("saved").GetBoolean() && !saved.GetProperty("known").GetBoolean() && File.Exists(file), saved.GetRawText());
            list = await f.Call("relais.memory.list");
            var item = list.GetProperty("items").EnumerateArray().Single();
            Require(list.GetProperty("pending").GetArrayLength() == 0 && item.GetProperty("text").GetString() == "Les imprimantes Orion se purgent depuis Vega, jamais au poste"
                && item.GetProperty("label").GetString() == "Consigne" && item.GetProperty("author").GetString() == Environment.UserName && item.GetProperty("site").GetString() == Site, list.GetRawText());
            var bytes = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(file));
            Require(!bytes.Contains("Orion", StringComparison.OrdinalIgnoreCase) && !bytes.Contains("purge", StringComparison.OrdinalIgnoreCase), "The memory must be sealed on disk.");
            await Refuse(() => Save(f, token, "Encore une fois"), "plus valable");

            // Dismissed, it is gone; listed and forgotten by a sentence, it is a card first.
            token = (await Ask(f, "Note que le VPN Borée se relance depuis Atlas")).GetProperty("memoryCard").GetProperty("token").GetString()!;
            Require((await f.Call("relais.memory.dismiss", new { token })).GetProperty("dismissed").GetBoolean() && (await f.Call("relais.memory.list")).GetProperty("pending").GetArrayLength() == 0, "A dismissed card must not wait.");
            var listed = (await Ask(f, "Qu’as-tu retenu ?")).GetProperty("memoryCard");
            Require(listed.GetProperty("action").GetString() == "list" && listed.GetProperty("total").GetInt32() == 1, listed.GetRawText());
            var forget = (await Ask(f, "Oublie que les imprimantes Orion se purgent depuis Vega")).GetProperty("memoryCard");
            Require(forget.GetProperty("action").GetString() == "forget" && forget.GetProperty("items").GetArrayLength() == 1 && (await f.Call("relais.memory.list")).GetProperty("total").GetInt32() == 1, "Asking to forget must only show what would be.");
            Require((await Ask(f, "Oublie que les scanners Altaïr chauffent")).GetProperty("memoryCard").GetProperty("action").GetString() == "none", "Nothing close must be said as such.");
            Require((await Ask(f, "Oublie tout ce que tu as retenu")).GetProperty("memoryCard").GetProperty("action").GetString() == "clear", "Everything is cleared from its own card.");
            // « Note que … » is not an action on a ticket.
            Require((await f.Call("library.relais.action.prepare", new { question = "Note que le ticket 42 se ferme le lundi", installation = Site, memory = true })).GetProperty("state").GetString() == "search", "A sentence to keep must reach the memory.");
            // What may speak of something else only reaches it when something kept speaks of it, and nothing does when it is asked as it is.
            async Task<string> Prepared(string question, bool memory, bool plain = false) => (await f.Call("library.relais.action.prepare", new { question, installation = Site, memory, plain })).GetProperty("state").GetString()!;
            Require(await Prepared("Supprime la note sur les imprimantes Orion", true) == "search" && await Prepared("Supprime la note sur les scanners Altaïr", true) == await Prepared("Supprime la note sur les scanners Altaïr", false), "A doubtful request must only reach a memory that speaks of it.");
            Require((await Ask(f, "Supprime la note sur les scanners Altaïr")).GetProperty("mode").GetString() != "memory", "Nothing kept speaks of it: the message is asked.");
            foreach (var question in new[] { "Retiens que les imprimantes Orion se purgent depuis Vega", "Oublie que les imprimantes Orion se purgent depuis Vega", "Qu’as-tu retenu ?" })
                Require((await Ask(f, question, plain: true)).GetProperty("mode").GetString() != "memory", "A question asked as it is must not reach the memory: " + question);
            Require((await f.Call("relais.memory.list")).GetProperty("pending").GetArrayLength() == 0, "Asked as it is, nothing waits.");
        }),
        ("Relais memory: a card shows one installation, and no ticket that is not seen", async () =>
        {
            await using var f = await FixtureAsync();
            await Keep(f, RelaisMemoryItem.Instruction, "Les scanners Altaïr se rangent le soir");
            await f.Call("relais.memory.save", new { confirmed = true, source = "cache", installation = Site, kind = RelaisMemoryItem.Instruction, text = "Les scanners Altaïr chauffent en été", key = await KeyAsync(f, "73101") });
            await f.App.KeepRelaisMemoryFixture(new() { Kind = RelaisMemoryItem.Instruction, Text = "Les scanners Altaïr d’ailleurs sont bleus", Installation = "https://ailleurs.test/glpi" });
            await f.App.KeepRelaisMemoryFixture(new() { Kind = RelaisMemoryItem.Instruction, Text = "Les scanners Altaïr du ticket disparu", Installation = Site, Ticket = ObjectIdentity.Key(Site, "Ticket", "99999") });
            var listed = (await Ask(f, "Qu’as-tu retenu ?")).GetProperty("memoryCard");
            Require(listed.GetProperty("total").GetInt32() == 2 && !listed.GetRawText().Contains("disparu", StringComparison.Ordinal) && !listed.GetRawText().Contains("ailleurs", StringComparison.Ordinal)
                && listed.GetProperty("elsewhere").GetString()!.StartsWith("Un souvenir lié à un ticket", StringComparison.Ordinal), listed.GetRawText());
            var forget = (await Ask(f, "Oublie la consigne sur les scanners Altaïr")).GetProperty("memoryCard");
            Require(forget.GetProperty("items").GetArrayLength() == 2 && !forget.GetRawText().Contains("bleus", StringComparison.Ordinal) && !forget.GetRawText().Contains("disparu", StringComparison.Ordinal), forget.GetRawText());
            // The settings of the workstation review all of them.
            Require((await f.Call("relais.memory.list")).GetProperty("total").GetInt32() == 4, "Réglages must review everything.");
        }),
        ("Relais memory: secrets, copied texts and unknown origins are refused with their reason", async () =>
        {
            await using var f = await FixtureAsync();
            var reply = await Ask(f, "Retiens que le mot de passe de la borne est Zephyr-2041!");
            Require(reply.GetProperty("mode").GetString() == "memory" && reply.GetProperty("memoryCard").GetProperty("action").GetString() == "refused" && reply.GetProperty("message").GetString()!.Contains("aucun secret", StringComparison.Ordinal)
                && !reply.GetRawText().Contains("Zephyr", StringComparison.Ordinal) && (await f.Call("relais.memory.list")).GetProperty("pending").GetArrayLength() == 0, reply.GetRawText());
            var token = (await Ask(f, "Retiens que la borne redémarre le lundi")).GetProperty("memoryCard").GetProperty("token").GetString()!;
            await Refuse(() => Save(f, token, "Le mot de passe est Zephyr-2041!"), "aucun secret");
            var key = await KeyAsync(f, "73101");
            // A text of the ticket under which it is kept is not a sentence of the person.
            await Refuse(() => f.Call("relais.memory.save", new { confirmed = true, source = "cache", installation = Site, kind = RelaisMemoryItem.Instruction, text = "Texte privé de la solution 73101.", key }), "reprend un texte");
            await Refuse(() => f.Call("relais.memory.save", new { confirmed = true, source = "cache", installation = Site, kind = RelaisMemoryItem.Instruction, text = "Remplacez le galet puis refermez le bac.", answer = "Remplacez le galet puis refermez le bac. Testez ensuite." }), "reprend un texte");
            await Refuse(() => f.Call("relais.memory.save", new { confirmed = true, source = "cache", installation = "https://ailleurs.test/glpi", kind = RelaisMemoryItem.Instruction, text = "Une phrase" }), "bibliothèque");
            await Refuse(() => f.Call("relais.memory.save", new { confirmed = true, source = "cache", installation = Site, kind = RelaisMemoryItem.Solution, text = "Une phrase" }), "boutons");
            await Refuse(() => f.Call("relais.memory.feedback", new { confirmed = true, source = "cache", installation = Site, key = "inconnue:999", works = true, question = Jam }), "plus dans la conversation");
            // The same text is refused from everywhere it may come: a card, a meaning, a correction, with or without the ticket it is read from.
            reply = await Ask(f, "Retiens que texte privé de la solution 73101");
            Require(reply.GetProperty("memoryCard").GetProperty("action").GetString() == "refused" && reply.GetProperty("message").GetString()!.Contains("reprend un texte", StringComparison.Ordinal), reply.GetRawText());
            await Refuse(() => Keep(f, RelaisMemoryItem.Instruction, "Texte privé de la solution 73105."), "reprend un texte");
            await Refuse(() => Keep(f, RelaisMemoryItem.Vocabulary, "", "galet", "texte privé de la solution 73105"), "reprend un texte");
            await Refuse(() => Keep(f, RelaisMemoryItem.Vocabulary, "", "mdp admin", "Soleil2024"), "aucun secret");
            await Refuse(() => Save(f, token, "Texte privé de la solution 73105."), "reprend un texte");
            await Keep(f, RelaisMemoryItem.Instruction, "Le galet se commande au magasin");
            var galet = (await f.Call("relais.memory.list")).GetProperty("items")[0].GetProperty("id").GetString()!;
            await Refuse(() => f.Call("relais.memory.correct", new { confirmed = true, id = galet, text = "Texte privé de la solution 73105." }), "reprend un texte");
            // What was answered a while ago counts too, though nothing of it is sent.
            Script(f, []);
            var shown = (await Ask(f, Jam)).GetProperty("sources")[0].GetProperty("excerpt").GetString()!;
            await Refuse(() => Keep(f, RelaisMemoryItem.Instruction, shown), "reprend un texte");
            // The evidence gate rejected this scripted draft before display. It
            // must not be recorded as if the person had already seen it.
            Require((await Keep(f, RelaisMemoryItem.Instruction, "Remplacez le galet 1")).GetProperty("saved").GetBoolean(),
                "An unshown rejected draft is not a displayed answer. The exact displayed passage above remains protected.");
            // A chosen source that is not known any more is said: without its link the sentence would be shown for everything.
            await Refuse(() => f.Call("relais.memory.save", new { confirmed = true, source = "cache", installation = Site, kind = RelaisMemoryItem.Instruction, text = "Garder deux galets Orion dans l’armoire.", key = "inconnue:ticket:999" }), "plus dans la conversation");
            await Refuse(() => f.Call("relais.memory.save", new { confirmed = true, source = "live", installation = Site, kind = RelaisMemoryItem.Instruction, text = "Garder deux galets Orion dans l’armoire.", key = "S1", conversationId = "perdue" }), "plus dans la conversation");
            await Refuse(() => f.Call("relais.memory.save", new { confirmed = true, source = "live", installation = "https://ailleurs.test/glpi", kind = RelaisMemoryItem.Instruction, text = "Garder deux galets Orion dans l’armoire." }), "autre installation");
            var kept = await f.Call("relais.memory.save", new { confirmed = true, source = "cache", installation = Site, kind = RelaisMemoryItem.Instruction, text = "Garder deux galets Orion dans l’armoire.", key });
            Require(kept.GetProperty("item").GetProperty("ticket").GetString() == "73101" && kept.GetProperty("item").GetProperty("source").GetString()!.Contains("#73101", StringComparison.Ordinal), kept.GetRawText());
            Require((await f.Call("relais.memory.save", new { confirmed = true, source = "live", installation = ObjectIdentity.InstallationKey(SessionFixture.SourceA), kind = RelaisMemoryItem.Instruction, text = "Les galets Orion sont gris" })).GetProperty("item").GetProperty("ticket").GetString() == "", "Without a source it is kept alone.");
        }),
        ("Relais memory: what is kept shows above the answer, widens, moves up or leaves out, with the same words given to the model", async () =>
        {
            await using var f = await FixtureAsync();
            var asked = new List<(string Kind, string Text)>(); Script(f, asked);
            var plain = await Ask(f, Jam);
            var withoutMemory = asked.ToList(); asked.Clear();
            var key = await KeyAsync(f, "73101");
            Require(plain.GetProperty("memory").GetArrayLength() == 0 && Keys(plain).Single() == key, plain.GetRawText());
            var off = await Ask(f, Jam, memory: false);
            Require(Same(plain, off) && asked.SequenceEqual(withoutMemory), "Nothing kept must change nothing: " + plain.GetRawText() + " / " + off.GetRawText()); asked.Clear();

            await Keep(f, RelaisMemoryItem.Instruction, "Les imprimantes Orion se purgent depuis Vega, jamais au poste");
            var noted = await Ask(f, Jam);
            var note = noted.GetProperty("memory").EnumerateArray().Single();
            Require(note.GetProperty("text").GetString()!.StartsWith("Les imprimantes Orion", StringComparison.Ordinal) && note.GetProperty("kind").GetString() == RelaisMemoryItem.Instruction
                && Steps(noted).Contains("consigne retenue le", StringComparison.Ordinal) && asked.SequenceEqual(withoutMemory)
                && noted.GetProperty("message").GetString() == plain.GetProperty("message").GetString() && Keys(noted).SequenceEqual(Keys(plain)), "An instruction must only be shown: " + noted.GetRawText());
            Require((await f.Call("relais.memory.list")).GetProperty("items")[0].GetProperty("uses").GetInt32() == 1, "What was served must be counted.");
            Require((await Ask(f, Jam, memory: false)).GetProperty("memory").GetArrayLength() == 0, "The preference must be honoured."); asked.Clear();

            // It did not work: left out for that question, and only that one.
            var failed = await f.Call("relais.memory.feedback", new { confirmed = true, source = "cache", installation = Site, key, works = false, question = Jam, conversationId = "c1" });
            Require(!failed.GetProperty("item").GetProperty("works").GetBoolean(), failed.GetRawText());
            var left = await Ask(f, Jam);
            Require(!Keys(left).Contains(key) && Steps(left).Contains("écartée", StringComparison.Ordinal)
                && left.GetProperty("memory").EnumerateArray().Any(n => n.GetProperty("kind").GetString() == RelaisMemoryItem.Solution && n.GetProperty("text").GetString()!.Contains("écartée", StringComparison.Ordinal)), left.GetRawText());
            Require(Keys(await Ask(f, "L’imprimante Orion du hall est bloquée depuis ce matin")).Contains(key), "Another question keeps its solution.");
            // It worked after all: one feedback, corrected.
            var worked = await f.Call("relais.memory.feedback", new { confirmed = true, source = "cache", installation = Site, key, works = true, question = Jam, conversationId = "c1" });
            var solutions = (await f.Call("relais.memory.list")).GetProperty("items").EnumerateArray().Where(i => i.GetProperty("kind").GetString() == RelaisMemoryItem.Solution).ToArray();
            Require(solutions.Length == 1 && solutions[0].GetProperty("works").GetBoolean() && solutions[0].GetProperty("versions").GetArrayLength() == 1 && worked.GetProperty("saved").GetBoolean(), "A change of mind must correct the feedback.");
            Require(Keys(await Ask(f, Jam)).Contains(key), "A solution that worked must be served.");
            Require((await f.Call("relais.memory.feedback", new { confirmed = true, source = "cache", installation = Site, key, works = true, question = Jam })).GetProperty("known").GetBoolean(), "The same feedback is already known.");

            // A word of the house finds the tickets that say what it means.
            Script(f, asked, "bidule en panne"); asked.Clear();
            Require(!Keys(await Ask(f, "Le bidule est en panne")).Contains(key), "Without the word, nothing is found.");
            await Keep(f, RelaisMemoryItem.Vocabulary, "", "bidule", "imprimante Orion");
            Require(Keys(await Ask(f, "Le bidule est en panne")).Contains(key), "The word of the house must widen the search.");
        }),
        ("Relais memory: corrected, forgotten in two steps, never back, and everything cleared removes the file", async () =>
        {
            await using var f = await FixtureAsync();
            var file = Path.Combine(f.Root, RelaisMemoryStore.FileName);
            await Keep(f, RelaisMemoryItem.Instruction, "La salle Cassini ferme à dix-huit heures");
            var id = (await f.Call("relais.memory.list")).GetProperty("items")[0].GetProperty("id").GetString()!;
            await Refuse(() => f.Call("relais.memory.correct", new { id, text = "La salle Cassini ferme à dix-neuf heures" }), "Confirmez");
            await f.Call("relais.memory.correct", new { confirmed = true, id, text = "La salle Cassini ferme à dix-neuf heures" });
            var item = (await f.Call("relais.memory.list")).GetProperty("items").EnumerateArray().Single();
            Require(item.GetProperty("text").GetString()!.Contains("dix-neuf", StringComparison.Ordinal) && item.GetProperty("versions").EnumerateArray().Single().GetProperty("text").GetString()!.Contains("dix-huit", StringComparison.Ordinal), item.GetRawText());
            await Refuse(() => f.Call("relais.memory.correct", new { confirmed = true, id, text = "Encore" }), "version courante");
            f.Host.SavePath = Path.Combine(f.Root, "memoire-exportee.txt");
            Require((await f.Call("relais.memory.export")).GetProperty("saved").GetBoolean(), "The export must be written.");
            var exported = await File.ReadAllTextAsync(f.Host.SavePath);
            Require(exported.Contains("dix-neuf", StringComparison.Ordinal) && exported.Contains("dix-huit", StringComparison.Ordinal) && exported.Contains("n’est pas chiffré", StringComparison.Ordinal), exported);
            var current = item.GetProperty("id").GetString()!;
            var preview = await f.Call("relais.memory.forget.preview", new { ids = new[] { current } });
            Require(preview.GetProperty("total").GetInt32() == 2 && (await f.Call("relais.memory.list")).GetProperty("total").GetInt32() == 1, "The preview shows every version and removes none: " + preview.GetRawText());
            var token = preview.GetProperty("token").GetString()!;
            await Refuse(() => f.Call("relais.memory.forget", new { token }), "Confirmez");
            Require((await f.Call("relais.memory.forget", new { token, confirmed = true })).GetProperty("forgotten").GetInt32() == 2, "Every version must be forgotten.");
            await Refuse(() => f.Call("relais.memory.forget", new { token, confirmed = true }), "");
            foreach (var text in new[] { "la salle CASSINI ferme à dix-neuf heures !", "La salle Cassini ferme à dix-huit heures" })
            {
                var told = await Keep(f, RelaisMemoryItem.Instruction, text);
                Require(!told.GetProperty("saved").GetBoolean() && told.GetProperty("forgotten").GetBoolean() && told.GetProperty("message").GetString()!.Contains("a été oublié", StringComparison.Ordinal) && (await f.Call("relais.memory.list")).GetProperty("total").GetInt32() == 0, told.GetRawText());
            }
            // Asked for again by its own click, it is kept, and may be forgotten again.
            var again = await f.Call("relais.memory.save", new { confirmed = true, source = "cache", installation = Site, kind = RelaisMemoryItem.Instruction, text = "La salle Cassini ferme à dix-huit heures", again = true });
            Require(again.GetProperty("saved").GetBoolean(), again.GetRawText());
            Require(await Forget(f, again.GetProperty("item").GetProperty("id").GetString()!) == 1 && !(await Keep(f, RelaisMemoryItem.Instruction, "La salle Cassini ferme à dix-huit heures")).GetProperty("saved").GetBoolean(), "Forgotten again.");
            // A return that was taken back may be given anew: each click asks for it.
            var key = await KeyAsync(f, "73101");
            for (var turn = 0; turn < 2; turn++)
            {
                var noted = await f.Call("relais.memory.feedback", new { confirmed = true, source = "cache", installation = Site, key, works = true, question = Jam });
                Require(noted.GetProperty("saved").GetBoolean() && await Forget(f, noted.GetProperty("item").GetProperty("id").GetString()!) == 1, "A return must be given and taken back, turn " + turn + ".");
            }
            await Refuse(() => f.Call("relais.memory.forget.preview", new { ids = new[] { "inconnu" } }), "n’existe plus");
            await Keep(f, RelaisMemoryItem.Instruction, "La salle Cassini rouvre le lundi");
            preview = await f.Call("relais.memory.clear.preview");
            Require(preview.GetProperty("all").GetBoolean() && preview.GetProperty("total").GetInt32() == 1, preview.GetRawText());
            await f.Call("relais.memory.forget", new { token = preview.GetProperty("token").GetString(), confirmed = true });
            Require(!File.Exists(file) && (await f.Call("relais.memory.list")).GetProperty("total").GetInt32() == 0, "Nothing must be left.");
        }),
        ("Relais memory: what waits for a confirmation is shown and leaves with the rest, and stays sealed while the session is locked", async () =>
        {
            await using var f = await FixtureAsync();
            async Task<int> Pending() => (await f.Call("relais.memory.list")).GetProperty("pending").GetArrayLength();
            // Nothing is in the file yet: what waits can be taken away all the same.
            await Ask(f, "Retiens que la salle Cassini rouvre lundi");
            var preview = await f.Call("relais.memory.clear.preview");
            Require(preview.GetProperty("total").GetInt32() == 1 && preview.GetProperty("items")[0].GetProperty("pending").GetBoolean() && await Pending() == 1, preview.GetRawText());
            Require((await f.Call("relais.memory.forget", new { token = preview.GetProperty("token").GetString(), confirmed = true })).GetProperty("forgotten").GetInt32() == 1 && await Pending() == 0, "What waited must leave.");
            // Forgetting a sentence takes away the card that would bring it back, and no other one.
            await Ask(f, "Retiens que la salle Cassini rouvre lundi"); await Ask(f, "Retiens que le VPN Borée se relance depuis Atlas");
            await Keep(f, RelaisMemoryItem.Instruction, "La salle Cassini rouvre lundi");
            var id = (await f.Call("relais.memory.list")).GetProperty("items")[0].GetProperty("id").GetString()!;
            preview = await f.Call("relais.memory.forget.preview", new { ids = new[] { id } });
            Require(preview.GetProperty("total").GetInt32() == 2, "The card that says the same is shown with it: " + preview.GetRawText());
            await f.Call("relais.memory.forget", new { token = preview.GetProperty("token").GetString(), confirmed = true });
            var waiting = (await f.Call("relais.memory.list")).GetProperty("pending").EnumerateArray().Single();
            Require(waiting.GetProperty("text").GetString()!.Contains("Borée", StringComparison.Ordinal), waiting.GetRawText());
            await Refuse(() => f.Call("relais.memory.forget", new { token = preview.GetProperty("token").GetString(), confirmed = true }), "aperçu");
            // A lock loses nothing of what waits, and holds nothing of it in clear.
            preview = await f.Call("relais.memory.clear.preview");
            f.App.SessionLocked = true;
            Require(f.App.SealedRelaisProposalsFixture() is [var closed] && closed.AsSpan().IndexOf("Atlas"u8) < 0 && closed.Length > 40, "What waits must be sealed.");
            f.App.SessionLocked = false;
            await Refuse(() => f.Call("relais.memory.forget", new { token = preview.GetProperty("token").GetString(), confirmed = true }), "aperçu");
            Require((await Save(f, waiting.GetProperty("token").GetString()!, waiting.GetProperty("text").GetString()!)).GetProperty("saved").GetBoolean() && await Pending() == 0, "What waited before the lock is confirmed after it.");
        }),
        ("Relais memory: another account and a damaged file are said in words, and never stop a question", async () =>
        {
            await using var f = await FixtureAsync();
            Script(f, []);
            await Keep(f, RelaisMemoryItem.Instruction, "Les imprimantes Orion se purgent depuis Vega");
            Require((await f.Call("relais.memory.list")).GetProperty("locked").GetString() == "", "It is written by its own account.");
            f.App.SealRelaisMemoryFixture();
            var list = await f.Call("relais.memory.list");
            Require(list.GetProperty("available").GetBoolean() && list.GetProperty("locked").GetString()!.Contains("autre compte Windows", StringComparison.Ordinal) && list.GetProperty("unreadable").GetInt32() == 1, list.GetRawText());
            await Refuse(() => Keep(f, RelaisMemoryItem.Instruction, "Les scanners Altaïr se rangent le soir"), "Tout effacer");
            Require((await Ask(f, Jam)).GetProperty("mode").GetString() is not "memory", "A question is asked without it.");
            var preview = await f.Call("relais.memory.clear.preview");
            Require(preview.GetProperty("total").GetInt32() == 1 && preview.GetProperty("unreadable").GetInt32() == 1, "What cannot be read is counted: " + preview.GetRawText());
            await f.Call("relais.memory.forget", new { token = preview.GetProperty("token").GetString(), confirmed = true });
            Require((await Keep(f, RelaisMemoryItem.Instruction, "Les scanners Altaïr se rangent le soir")).GetProperty("saved").GetBoolean(), "Emptied, it is begun anew.");
            // A message that may only be a search is one where nothing can be read; one that is sure says why it cannot be done.
            await File.WriteAllTextAsync(Path.Combine(f.Root, RelaisMemoryStore.FileName), string.Concat(Enumerable.Repeat("ce n’est pas une base ", 400)));
            Require((await Ask(f, "Oublie les imprimantes Orion bloquées")).GetProperty("mode").GetString() != "memory", "A doubtful request must be asked.");
            await Refuse(() => Ask(f, "Oublie la consigne sur les imprimantes Orion"), "ne peut pas être lu");
        }),
        ("Relais memory: an end user has a space of their own, without ticket, account nor export", async () =>
        {
            await using var f = await FixtureAsync();
            await Keep(f, RelaisMemoryItem.Instruction, "Les imprimantes Orion se purgent depuis Vega");
            f.App.UseOperatorFixture("user");
            // Without a GLPI account that is known, this space does not exist: a question is asked, and refused, as without a memory.
            foreach (var (operation, args) in new (string, object)[] { ("relais.memory.list", new { }), ("relais.memory.save", new { confirmed = true, source = "live", kind = RelaisMemoryItem.Instruction, text = "Une phrase" }), ("relais.memory.clear.preview", new { }) })
                await Refuse(() => f.Call(operation, args), "Reconnectez-vous");
            await Refuse(() => f.Call("relais.agent.ask", new { question = "Retiens que mon badge est au bureau douze", memory = true }), "Reconnectez-vous");
            f.App.UseRelaisIdentityFixture("compte-un");
            Require((await f.Call("relais.memory.list")).GetProperty("total").GetInt32() == 0, "What a technician kept must not be shown to an end user.");
            foreach (var operation in new[] { "relais.memory.export", "library.relais.ask" }) await Refuse(() => f.Call(operation), "profil");
            var reply = await f.Call("relais.agent.ask", new { question = "Retiens que mon badge est au bureau douze", memory = true });
            var card = reply.GetProperty("memoryCard");
            Require(reply.GetProperty("mode").GetString() == "memory" && card.GetProperty("action").GetString() == "keep", reply.GetRawText());
            await Save(f, card.GetProperty("token").GetString()!, card.GetProperty("text").GetString()!, "live");
            var item = (await f.Call("relais.memory.list")).GetProperty("items").EnumerateArray().Single();
            Require(item.GetProperty("published").GetBoolean() && item.GetProperty("author").GetString() == "" && item.GetProperty("site").GetString() == "" && item.GetProperty("ticket").GetString() == "", item.GetRawText());
            // The workstation is shared: another account sees nothing of it, forgets nothing of it, and keeps its own.
            var theirs = item.GetProperty("id").GetString()!;
            var preview0 = await f.Call("relais.memory.forget.preview", new { ids = new[] { theirs } });
            await f.Call("relais.agent.ask", new { question = "Retiens que mon casier est le douzième", memory = true });
            f.App.UseRelaisIdentityFixture("compte-deux");
            var list2 = await f.Call("relais.memory.list");
            Require(list2.GetProperty("total").GetInt32() == 0 && list2.GetProperty("pending").GetArrayLength() == 0 && (await f.Call("relais.memory.clear.preview")).GetProperty("total").GetInt32() == 0, "Another account must see nothing: " + list2.GetRawText());
            await Refuse(() => f.Call("relais.memory.forget.preview", new { ids = new[] { theirs } }), "n’existe plus");
            await Refuse(() => f.Call("relais.memory.correct", new { confirmed = true, id = theirs, text = "Autre" }), "n’existe plus");
            await Refuse(() => f.Call("relais.memory.forget", new { token = preview0.GetProperty("token").GetString(), confirmed = true }), "aperçu");
            Require((await f.Call("relais.agent.ask", new { question = "Qu’as-tu retenu ?", memory = true })).GetProperty("memoryCard").GetProperty("total").GetInt32() == 0, "Another account must be shown nothing.");
            f.App.UseRelaisIdentityFixture("compte-un");
            Require((await f.Call("relais.agent.ask", new { question = "Qu’as-tu retenu ?", memory = true })).GetProperty("memoryCard").GetProperty("total").GetInt32() == 1 && (await f.Call("relais.memory.list")).GetProperty("pending").GetArrayLength() == 1, "The first account keeps its own.");
            await f.Call("relais.memory.dismiss", new { token = (await f.Call("relais.memory.list")).GetProperty("pending")[0].GetProperty("token").GetString() });
            // Technical and user spaces remain separate, including settings.
            f.App.UseOperatorFixture("tech");
            var both = (await f.Call("relais.memory.list")).GetProperty("items").EnumerateArray().ToArray();
            Require(both.Length == 1 && both.All(i => !i.GetProperty("published").GetBoolean()), "Technical settings must not expose another profile’s memories.");
            await Refuse(() => f.Call("relais.memory.correct", new { confirmed = true, id = theirs, text = "Autre" }), "n’existe plus");
            await Refuse(() => f.Call("relais.memory.forget.preview", new { ids = new[] { theirs } }), "n’existe plus");
            Require((await f.Call("relais.memory.clear.preview")).GetProperty("total").GetInt32() == 1,
                "Technical clear preview must preserve the separate user memory.");
            Script(f, [], "badge bureau douze");
            Require((await Ask(f, "Où est le badge du bureau douze ?")).GetProperty("memory").GetArrayLength() == 0, "What an end user kept must not be served to a technician.");
            var mine = both.Single(i => !i.GetProperty("published").GetBoolean()).GetProperty("id").GetString()!;
            f.App.UseOperatorFixture("user");
            await Refuse(() => f.Call("relais.memory.forget.preview", new { ids = new[] { mine } }), "n’existe plus");
            await Refuse(() => f.Call("relais.memory.correct", new { confirmed = true, id = mine, text = "Autre" }), "n’existe plus");
            var preview = await f.Call("relais.memory.clear.preview");
            Require(preview.GetProperty("total").GetInt32() == 1, "An end user clears their own space only.");
            await f.Call("relais.memory.forget", new { token = preview.GetProperty("token").GetString(), confirmed = true });
            Require((await f.Call("relais.memory.list")).GetProperty("total").GetInt32() == 0 && (await f.Call("relais.memory.clear.preview")).GetProperty("total").GetInt32() == 0, "The space of the end user must be empty.");
            f.App.UseOperatorFixture("tech");
            Require((await f.Call("relais.memory.list")).GetProperty("total").GetInt32() == 1, "What the technician kept must stay.");
        }),
        ("Relais memory: a locked session, the test bench and the exports never see it", async () =>
        {
            await using var f = await FixtureAsync();
            var asked = new List<(string, string)>(); Script(f, asked);
            var key = await KeyAsync(f, "73101");
            await Keep(f, RelaisMemoryItem.Instruction, "Les imprimantes Orion se purgent depuis Vega");
            await f.Call("relais.memory.feedback", new { confirmed = true, source = "cache", installation = Site, key, works = false, question = Jam });
            Require(!Keys(await Ask(f, Jam)).Contains(key), "The page must leave it out.");
            f.Host.OpenPath = Path.Combine(f.Root, "banc.json");
            await File.WriteAllTextAsync(f.Host.OpenPath, """{"format":"glpi-aipilot-banc-questions/1","questions":[{"id":"q","question":"JAM","attendu":{"outil":"solutions","ticketsCites":["73101"]}},{"id":"r","question":"Retiens que rien ne change"}]}""".Replace("JAM", Jam, StringComparison.Ordinal));
            await f.Call("relais.bench.load");
            var run = await f.Call("relais.bench.start", new { source = "cache", sheets = false });
            var runId = run.GetProperty("runId").GetString()!;
            for (var done = false; !done;) done = (await f.Call("relais.bench.next", new { runId })).GetProperty("done").GetBoolean();
            var finished = await f.Call("relais.bench.finish", new { runId });
            var rows = JsonDocument.Parse(finished.GetProperty("report").GetString()!).RootElement.GetProperty("questions");
            Require(rows[0].GetProperty("ticketAttendu").GetBoolean() && !finished.GetRawText().Contains("Vega", StringComparison.Ordinal) && (await f.Call("relais.memory.list")).GetProperty("pending").GetArrayLength() == 0,
                "The bench must ask without the memory: " + rows.GetRawText());

            await Ask(f, "Retiens que la salle Cassini rouvre lundi");
            f.App.SessionLocked = true;
            foreach (var (operation, args) in new (string, object)[] { ("relais.memory.list", new { }), ("relais.memory.save", new { confirmed = true }), ("relais.memory.forget.preview", new { ids = new[] { "x" } }), ("relais.memory.clear.preview", new { }), ("relais.memory.export", new { }) })
                await Refuse(() => f.Call(operation, args), "verrouillée");
            f.App.SessionLocked = false;
            var list = await f.Call("relais.memory.list");
            Require(list.GetProperty("pending").GetArrayLength() == 1 && list.GetProperty("total").GetInt32() == 2, "What waited and what was kept must stay.");
            Require(!Directory.EnumerateFiles(f.Root, "*", SearchOption.AllDirectories).Any(path => Path.GetFileName(path).StartsWith("memoire", StringComparison.Ordinal) && Path.GetFileName(path) is not (RelaisMemoryStore.FileName or RelaisMemoryStore.FileName + "-journal")), "The memory must leave no other file.");
        }),
        ("Relais memory: without a cipher it does not exist, and a question is asked exactly as before", async () =>
        {
            await using var f = new SessionFixture();
            await f.App.SaveRelaisBenchLibraryFixture("73101", "Imprimante Orion bloquée", 6);
            if (OperatingSystem.IsWindows()) return;
            var asked = new List<(string, string)>(); Script(f, asked);
            Require(!(await f.Call("relais.memory.list")).GetProperty("available").GetBoolean(), "No memory without the account of Windows.");
            Require((await Ask(f, "Retiens que les imprimantes Orion se purgent")).GetProperty("mode").GetString() != "memory" && !File.Exists(Path.Combine(f.Root, RelaisMemoryStore.FileName)), "Nothing must be kept in clear.");
        })
    ];

    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static async Task Refuse(Func<Task> call, string text)
    {
        try { await call(); }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException) { Require(error.Message.Contains(text, StringComparison.OrdinalIgnoreCase), "Unexpected refusal: " + error.Message); return; }
        throw new InvalidDataException("Expected refusal: " + text);
    }
    private static async Task<SessionFixture> FixtureAsync()
    {
        var f = new SessionFixture(); f.App.SealRelaisMemoryFixture();
        await f.App.SaveRelaisBenchLibraryFixture("73101", "Imprimante Orion bloquée", 6);
        await f.App.SaveRelaisBenchLibraryFixture("73105", "VPN Borée refusé", 6);
        return f;
    }
    private static void Script(SessionFixture f, List<(string Kind, string Text)> asked, string search = "imprimante Orion bloquée") => f.App.ScriptRelaisModelFixture((kind, text, _) =>
    {
        asked.Add((kind, text));
        return Task.FromResult(kind switch
        {
            "understand" => JsonSerializer.Serialize(new { objet = search, genre = "recherche", recherche = search }),
            "write" => "Utiles : 1\nRemplacez le galet [1].", "general" => "Connu : oui\nEssayez un autre câble.",
            // The model reads the tickets found: without its « oui », no solution of a ticket is quoted.
            "same" => "oui", _ => ""
        });
    });
    private static Task<JsonElement> Ask(SessionFixture f, string question, bool memory = true, bool plain = false) => f.Call("library.relais.ask", new { question, installation = Site, useModel = true, sheets = false, memory, plain, conversationId = "c1" });
    private static async Task<int> Forget(SessionFixture f, string id) => (await f.Call("relais.memory.forget", new { token = (await f.Call("relais.memory.forget.preview", new { ids = new[] { id } })).GetProperty("token").GetString(), confirmed = true })).GetProperty("forgotten").GetInt32();
    private static Task<JsonElement> Save(SessionFixture f, string token, string text, string source = "cache", bool confirmed = true) =>
        f.Call("relais.memory.save", new { token, confirmed, source, installation = Site, kind = RelaisMemoryItem.Instruction, text, conversationId = "c1" });
    private static Task<JsonElement> Keep(SessionFixture f, string kind, string text, string term = "", string meaning = "") =>
        f.Call("relais.memory.save", new { confirmed = true, source = "cache", installation = Site, kind, text, term, meaning, conversationId = "c1" });
    private static async Task<string> KeyAsync(SessionFixture f, string id) => (await f.Call("library.reference", new { id, url = "http://session-glpi.test/glpi/front/ticket.form.php?id=" + id })).GetProperty("key").GetString()!;
    private static string Steps(JsonElement answer) => string.Join('\n', answer.GetProperty("steps").EnumerateArray().Select(step => step.GetProperty("label").GetString()));
    private static string[] Keys(JsonElement answer) => answer.GetProperty("sources").EnumerateArray().Select(source => source.GetProperty("key").GetString()!).Distinct().ToArray();
    // The time an answer took, and the state the private engine reports for that request, change from one call to the next and say nothing of the answer.
    private static bool Same(JsonElement a, JsonElement b) => Timeless(a) == Timeless(b);
    private static string Timeless(JsonElement answer) => System.Text.RegularExpressions.Regex.Replace(
        System.Text.RegularExpressions.Regex.Replace(answer.GetRawText(), @"\d+,\d s\.", "x s."),
        @"""kbza""\s*:\s*\{[^{}]*\}", @"""kbza"":{}");
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        // The memory is sealed by a key of the check where the account of Windows is not there.
        public void SealRelaisMemoryFixture()
        {
            var key = RandomNumberGenerator.GetBytes(32);
            _relaisMemory = null;
            RelaisTestCipher = new(plain =>
            {
                var closed = new byte[28 + plain.Length];
                RandomNumberGenerator.Fill(closed.AsSpan(0, 12));
                using var aes = new AesGcm(key, 16);
                aes.Encrypt(closed.AsSpan(0, 12), plain, closed.AsSpan(28), closed.AsSpan(12, 16));
                return closed;
            }, closed =>
            {
                var plain = new byte[closed.Length - 28];
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(closed.AsSpan(0, 12), closed.AsSpan(28), closed.AsSpan(12, 16), plain);
                return plain;
            });
        }
        public void UseOperatorFixture(string audience) => _preferredAudience = audience;
        public void UseRelaisIdentityFixture(string identity) => RelaisTestIdentity = identity;
        internal Task KeepRelaisMemoryFixture(RelaisMemoryItem item) => RelaisMemory.AddAsync(item, null, default);
        public byte[][] SealedRelaisProposalsFixture() => _relaisProposals.Values.Select(proposal => proposal.Closed).ToArray();
    }
}
