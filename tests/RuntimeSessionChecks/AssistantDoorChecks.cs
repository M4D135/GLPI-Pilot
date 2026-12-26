using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;

// The door of the assistant of version 6, as the page reaches it: which questions it takes, what it answers from, and what it shows meanwhile.
internal static class AssistantDoorChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Assistant: a problem goes to the solved cases, and what is asked of GLPI goes to GLPI", () =>
        {
            foreach (var question in new[]
            {
                "Mon VPN se coupe toutes les 5 minutes, que faire ?", "Comment créer une signature Outlook ?", "Supprimer un profil Windows corrompu", "Créer une boîte partagée",
                "J'ai 3 imprimantes qui ne répondent plus à l'accueil", "Que veut dire l'erreur 0x80070005 ?", "Combien de temps faut-il laisser le copieur éteint ?", "Affiche un message d'erreur au démarrage",
                "Donne-moi la procédure pour changer un toner", "Mes demandes d'impression restent bloquées", "Le ticket de caisse ne s'imprime plus", "Mettre à jour le BIOS d'un portable", "Outlook ne s'ouvre plus depuis hier",
                "L'erreur #1045 revient à chaque connexion", "Le scanner de l'accueil est lent", "Ça ne marche toujours pas",
                // Written by the page itself: mots.js, exhaustedAsked and anotherAsked, then its two buttons.
                "Aucune de ces pistes n’a marché", "Une autre piste", "Oui", "Non"
            }) Require(PilotApplication.AssistantAnswers(question), "À traiter avec les cas résolus : " + question);
            foreach (var question in new[]
            {
                "Liste les tickets ouverts", "Combien de tickets en attente ?", "Mes tickets", "Mes tickets en cours", "J’ai combien de tickets en attente ?", "Les tickets qui me sont attribués", "Où en est ma demande ?", "Tickets résolus hier", "Que dit le ticket 4512 ?", "#4512", "Ferme ce ticket",
                "Commente le ticket 42 : pièce commandée", "Résous ce ticket", "Crée un ticket pour une panne d'imprimante", "Montre-moi les ordinateurs du siège", "Donne la liste des imprimantes", "Quels sont les derniers tickets ?",
                "Cherche seulement dans les documents", "Continuer", "Suite", "Mets la priorité du ticket 42 à haute"
            }) Require(!PilotApplication.AssistantAnswers(question) && !PilotApplication.AssistantHelpsWith(question), "À laisser au chemin de GLPI : " + question);
            foreach (var question in new[]
            {
                "Comment résoudre le ticket 4512 ?", "Que faire pour le ticket #4512 ?", "Aide-moi sur le ticket 4512", "Une piste pour l'incident 4512 ?", "Propose-moi une solution pour le ticket 4512",
                "A-t-on déjà vu un cas comme le ticket 4512 ?", "Des tickets semblables au ticket 4512 ?", "Le câble a été changé, que faire du ticket 4512 ?",
                "Ticket 4512 : l'imprimante du quai n'imprime plus", "L'imprimante du quai n'imprime plus (ticket 4512)", "[GLPI #0004512] Nouveau ticket Imprimante du quai muette"
            }) Require(PilotApplication.AssistantHelpsWith(question), "À traiter à partir du ticket : " + question);
            foreach (var question in new[]
            {
                "Résume le ticket 4512", "Où en est le ticket 4512 ?", "Quelle est la solution du ticket 4512 ?", "Ouvre le ticket 4512", "Résous le ticket 4512", "Ajoute une solution au ticket 4512", "Ferme le ticket 4512",
                "Ajoute un suivi au ticket 4512 : comment faire pour la suite ?", "Ticket 4512 : ajoute un suivi, câble du quai remplacé", "Ticket 4512 : passe la priorité à haute", "Quel matériel est associé au ticket 4512 ?", "Crée un ticket pour savoir comment réparer l'imprimante"
            }) Require(!PilotApplication.AssistantHelpsWith(question), "À laisser au chemin de GLPI : " + question);
            return Task.CompletedTask;
        }),
        ("Assistant: what people write reaches the right way, with the right ticket", () =>
        {
            AssistantReadingTable.Check();
            foreach (var (told, kept, gone) in new[]
            {
                ("L'imprimante du 2ème étage sort des pages blanches depuis 8h30", "blanches", "2ème 8h30 étage"), ("Mme Durand (bureau B204) signale que son écran reste noir au démarrage", "noir", "Durand B204 signale Mme"),
                ("Plus de réseau au 3ème étage depuis 10h15", "réseau", "3ème 10h15 étage"), ("Le bureau à distance ne se connecte plus", "bureau", "")
            })
            {
                var sought = PilotApplication.Sought(told);
                Require(sought.Contains(kept, StringComparison.Ordinal) && gone.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => !sought.Contains(word, StringComparison.Ordinal)), $"Mots cherchés dans GLPI pour « {told} » : {sought}");
            }
            return Task.CompletedTask;
        }),
        ("Assistant: the door answers from the solved tickets, shows its steps, and leaves out what was already tried", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil.");
            await f.App.SeedRelaisComposedFixtureAsync("102", "Badge du gardien refusé au portillon nord", "Remplacement du lecteur de badge du portillon par le fournisseur Orion.");
            await f.App.SeedRelaisComposedFixtureAsync("202", "Scanner du comptoir en panne", "Changement du câble du scanner.");
            var asked = new List<string>();
            f.App.UseAssistantFixture((stage, input) => { lock (asked) asked.Add(stage + "\n" + input); return "UTILES : A, B\nRéencodez le badge depuis le poste d’accueil. [A]\nFaites remplacer le lecteur de badge par le fournisseur Orion. [B]"; });
            var answer = await f.Call("assistant.ask", new { question = "Le badge du gardien est refusé au portillon", requestId = "essai-1", memory = false, history = false });
            var message = answer.GetProperty("message").GetString()!;
            Require(answer.GetProperty("mode").GetString() == "written" && message.Contains("poste d’accueil", StringComparison.Ordinal) && message.Contains("Orion", StringComparison.Ordinal)
                && !message.Contains("scanner", StringComparison.OrdinalIgnoreCase) && answer.GetProperty("points").GetArrayLength() == 2, answer.GetRawText());
            Require(asked.Count == 1 && asked[0].Contains("Réencodage du badge", StringComparison.Ordinal), "Une seule rédaction, à partir des cas : " + string.Join(" ‖ ", asked));
            Require(Labels(f, "essai-1").FirstOrDefault() == "Je cherche dans les tickets résolus" && f.Events.Any(item => item.Name == "relais.answer.text" && Seen(item).GetProperty("requestId").GetString() == "essai-1"),
                "La recherche puis le texte sont montrés au fil de l'eau : " + string.Join(" ‖ ", Labels(f, "essai-1")));
            Require(f.App.Way == AnswerWay.OpenCode, "La voie ne change que pour cette question.");
            var steps = Sent(f, "assistant.step", "essai-1").Select(item => item.GetProperty("stage").GetString()).ToList();
            var views = Sent(f, "assistant.view", "essai-1").Select(item => item.GetProperty("view")).ToList();
            Require(steps.FirstOrDefault() == "search" && steps.Contains("read") && steps.LastOrDefault() == "write" && views.Count >= 2 && views.All(view => view.GetProperty("draft").GetBoolean())
                && answer.GetProperty("view") is var final && final.GetProperty("state").GetString() == "settled" && final.GetProperty("gestures").GetArrayLength() == 2 && !final.GetProperty("draft").GetBoolean(), string.Join(" ", steps) + " ‖ " + answer.GetRawText());
            // The gesture that the person names is set aside. The other one is still worth trying.
            var again = await f.Call("assistant.ask", new { question = "Ça ne marche toujours pas, le badge a déjà été réencodé", requestId = "essai-2", memory = false, history = false, thread = answer.GetProperty("thread") });
            Require(again.GetProperty("message").GetString()! is var next && !next.Contains("Réencodez", StringComparison.Ordinal) && next.Contains("Orion", StringComparison.Ordinal), again.GetRawText());
            Require(asked[^1].Contains("AVANT CE MESSAGE", StringComparison.Ordinal) && !asked[^1].Contains("Réencodage du badge", StringComparison.Ordinal), asked[^1]);
            var last = await f.Call("assistant.ask", new { question = "Toujours pareil", requestId = "essai-2b", memory = false, history = false, thread = again.GetProperty("thread") });
            Require(last.GetProperty("message").GetString()! is var end && end.Contains("vous l’avez déjà essayé", StringComparison.Ordinal) && !end.Contains("Réencodez", StringComparison.Ordinal) && !end.Contains("Orion", StringComparison.Ordinal) && last.GetProperty("view").GetProperty("state").GetString() == "tried"
                && last.GetProperty("thread").GetProperty("problem").GetProperty("told").GetString()!.StartsWith("Le badge du gardien est refusé", StringComparison.Ordinal), last.GetRawText());
        }),
        ("Assistant: what cannot wait is shown before anything is prepared, and a text to write raises no alert", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil.");
            f.App.UseAssistantFixture((_, _) => "Bonjour,\n\nVotre poste est contrôlé.");
            const string given = "J'ai cliqué sur un lien reçu par mail et j'ai tapé mon mot de passe dessus", badge = "Le badge du gardien est refusé au portillon";
            var opened = await f.Call("assistant.ask", new { question = badge, requestId = "alerte-0", memory = false, history = false });
            foreach (var (request, question, mode, warning, follows) in new[]
            {
                ("alerte-1", given, "", "Isolez le poste", false), ("alerte-2", given, "requester", "N’utilisez plus ce poste", false),
                // « C'est bon » closes a problem, and not this one.
                ("alerte-3", "C'est bon, mais j'ai perdu mon téléphone", "", "Bloquez l’appareil", true),
                ("alerte-4", "Rédige un mail pour dire à Paul que j'ai cliqué sur un lien piégé et donné mon mot de passe", "", "", false), ("alerte-5", badge, "", "", false)
            })
            {
                var answer = await f.Call("assistant.ask", new { question, requestId = request, memory = false, history = false, mode, thread = follows ? opened.GetProperty("thread") : (JsonElement?)null });
                var (first, data) = f.Events.Where(item => item.Name is "assistant.view" or "assistant.step" or "relais.components" or "relais.agent.progress").Select(item => (item.Name, Data: Seen(item)))
                    .First(item => item.Data.TryGetProperty("requestId", out var id) && id.GetString() == request);
                var warned = Sent(f, "assistant.view", request).Select(item => item.GetProperty("view").GetProperty("warning").GetString()!).ToList();
                var last = answer.TryGetProperty("view", out var final) && final.ValueKind == JsonValueKind.Object && final.TryGetProperty("warning", out var kept) ? kept.GetString()! : "";
                Require(warning.Length == 0 ? last.Length == 0 && warned.All(text => text.Length == 0) : first == "assistant.view" && data.GetProperty("view").GetProperty("draft").GetBoolean() && warned.Count > 0
                    && warned.Append(last).All(text => text.Contains(warning, StringComparison.Ordinal)), request + " · " + first + " · " + string.Join(" ‖ ", warned) + " · " + answer.GetRawText());
            }
            // What is said to the memory is no problem to solve: no alert is shown, to be taken back a moment later.
            f.App.SealRelaisMemoryFixture();
            var card = await f.Call("assistant.ask", new { question = "Retiens que j'ai perdu mon téléphone", requestId = "alerte-6", history = false });
            Require(card.GetProperty("mode").GetString() == "memory" && Sent(f, "assistant.view", "alerte-6").Count == 0, card.GetRawText());
        }),
        ("Assistant: a requester reads what to do first, whatever they ask for, and nothing of the tickets of the others", async () =>
        {
            await using var f = new SessionFixture(new RelaisResponseBrowser().Service);
            f.App.UseAssistantFixture((_, _) => "RIEN");
            f.App.SealRelaisMemoryFixture();
            // The technician's own order goes to GLPI, and what is told to the memory is kept.
            Require((await f.Call("assistant.ask", new { question = "Crée un ticket : la batterie est gonflée", requestId = "premier-0", history = false })).GetProperty("route").GetString() == "glpi", "Un ordre de technicien va à GLPI.");
            // A long word to the memory is read by its first words everywhere: what is shown first stays in the answer.
            var lengthy = "Note que " + string.Concat(Enumerable.Repeat("mon écran clignote un peu, ", 90)) + "et ma batterie est gonflée";
            var noted = await f.Call("assistant.ask", new { question = lengthy, requestId = "premier-6", history = false });
            Require(Sent(f, "assistant.view", "premier-6").Count == 0 || noted.TryGetProperty("view", out var kept) && kept.ValueKind == JsonValueKind.Object && kept.GetProperty("warning").GetString()!.Length > 0, noted.GetRawText());
            f.App.UseOperatorFixture("user"); f.App.UseRelaisIdentityFixture("compte-un");
            foreach (var (request, question, warns) in new[]
            {
                ("premier-7", lengthy, true), ("premier-1", "Crée un ticket : ma batterie est gonflée", true), ("premier-2", "Note que mon chargeur fume", true), ("premier-3", "Crée un ticket pour mon écran", false), ("premier-4", "Note que mon écran clignote", false)
            })
            {
                var answer = await f.Call("assistant.ask", new { question, requestId = request, history = false });
                var shown = Sent(f, "assistant.view", request).Select(item => item.GetProperty("view").GetProperty("warning").GetString()!).ToList();
                Require(warns ? answer.GetProperty("view").GetProperty("warning").GetString()!.StartsWith("N’utilisez plus cet appareil", StringComparison.Ordinal) && shown.Count > 0 && shown.All(text => text.Length > 0)
                    : shown.Count == 0 && (answer.TryGetProperty("route", out _) || answer.GetProperty("mode").GetString() == "memory"), request + " · " + answer.GetRawText());
            }
            var vague = await f.Call("assistant.ask", new { question = "J'ai un problème", requestId = "premier-5", memory = false, history = false });
            Require(vague.GetProperty("mode").GetString() == "describe" && vague.GetProperty("message").GetString()! is var said && said.Contains("l’aide du service", StringComparison.Ordinal) && !said.Contains("ticket", StringComparison.Ordinal), vague.GetRawText());
            foreach (var symptom in new[] { "Ça marche pas", "Bonjour, ça ne fonctionne plus !", "Rien ne marche depuis ce matin" })
            {
                var response = await f.Call("assistant.ask", new { question = symptom, requestId = "preciser-" + symptom.Length, memory = false, history = false });
                Require(response.GetProperty("mode").GetString() == "describe" && response.GetProperty("message").GetString()! is var clarification
                    && clarification.Contains("logiciel", StringComparison.Ordinal) && clarification.Contains("exemple", StringComparison.OrdinalIgnoreCase)
                    && !clarification.Contains("ticket", StringComparison.OrdinalIgnoreCase), response.GetRawText());
            }
            // The page compares whose session it is, to show nothing of one account to the next: two accounts differ, and neither is named.
            var owned = await f.Call("session.get", new { }); f.App.UseRelaisIdentityFixture("compte-deux"); var other = await f.Call("session.get", new { });
            Require(owned.GetProperty("account").GetString()!.Length > 0 && other.GetProperty("account").GetString()!.Length > 0 && owned.GetProperty("account").GetString() != other.GetProperty("account").GetString()
                && !owned.GetRawText().Contains("compte-", StringComparison.Ordinal) && owned.GetProperty("installation").GetString() == other.GetProperty("installation").GetString(), owned.GetRawText());
        }),
        ("Assistant: a text to write is told from a trouble and from what is asked of GLPI", () => { AssistantTextTable.Check(); return Task.CompletedTask; }),
        ("Assistant: the text of a message is told from what is asked of it", () => { AssistantGivenTable.Check(); return Task.CompletedTask; }),
        ("Assistant: a name that nothing general explains is told from a notion of the trade", () => { AssistantNotionTable.Check(); return Task.CompletedTask; }),
        ("Assistant: every expression that .NET compiles reads as the interpreted one", () => { ExpressionChecks.Check(); return Task.CompletedTask; }),
        ("Assistant: the model writes a text alone, and the problem in hand goes on after it", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil.");
            var asked = new List<string>();
            f.App.UseAssistantFixture((_, input) =>
            {
                lock (asked) asked.Add(input);
                return !input.Contains("DEMANDE\n", StringComparison.Ordinal) ? "UTILES : A\nRéencodez le badge depuis le poste d’accueil. [A]"
                    : input.Contains("My laptop", StringComparison.Ordinal) ? "DEMANDE\nMy laptop does not start\nRéponse :\nVotre badge est réparé."
                    : input.Contains("Ne recopie pas", StringComparison.Ordinal) && input.Contains("impresora", StringComparison.Ordinal) ? "L'imprimante ne fonctionne pas depuis hier."
                    : input.Contains("impresora", StringComparison.Ordinal) || input.Contains("Das Büro", StringComparison.Ordinal) ? input[(input.IndexOf("TEXTE\n", StringComparison.Ordinal) + 6)..input.IndexOf("\nDEMANDE", StringComparison.Ordinal)]
                    : input.Contains("TEXTE\n", StringComparison.Ordinal) ? "Votre badge est réparé." : "Voici le message :\n\n**Objet : Badge**\n\nBonjour,\n\nVotre badge est réparé depuis [à compléter].";
            });
            Task<JsonElement> Ask(string question, string request, object? thread = null, string draft = "", bool search = false, string mode = "", bool explain = false) =>
                f.Call("assistant.ask", new { question, requestId = request, memory = false, history = false, thread, draft, search, mode, explain });
            const string mail = "Rédige un mail pour dire au gardien que son badge est réparé";
            var text = await Ask(mail, "texte-1");
            Require(text.GetProperty("mode").GetString() == "chat" && text.GetProperty("talk").GetString() == "text" && text.GetProperty("message").GetString() == "Objet : Badge\n\nBonjour,\n\nVotre badge est réparé depuis [à compléter]."
                && text.GetProperty("searchable").GetBoolean() && text.GetProperty("sources").GetArrayLength() == 0 && text.GetProperty("mark").GetString()!.Contains("Relisez", StringComparison.Ordinal)
                && text.GetProperty("notice").GetString() == "Remplacez « [à compléter] ».", text.GetRawText());
            Require(asked is [var alone] && !alone.Contains("Réencodage", StringComparison.Ordinal) && !alone.Contains("‹contexte›", StringComparison.Ordinal)
                && Sent(f, "assistant.step", "texte-1").Select(item => item.GetProperty("stage").GetString()).SequenceEqual(["text"]) && Sent(f, "assistant.text", "texte-1").Count == 1, "Une seule rédaction, sans recherche : " + string.Join(" ‖ ", asked));
            // A change of the text on the screen gives it back whole. Nothing is there to search.
            var shorter = await Ask("Plus court", "texte-2", draft: text.GetProperty("message").GetString()!);
            Require(shorter.GetProperty("talk").GetString() == "text" && shorter.GetProperty("message").GetString() == "Votre badge est réparé." && !shorter.GetProperty("searchable").GetBoolean()
                && asked[^1].Contains("TEXTE\nObjet : Badge", StringComparison.Ordinal) && asked[^1].Contains("DEMANDE\nPlus court", StringComparison.Ordinal), asked[^1] + " ‖ " + shorter.GetRawText());
            // Beside its order, a letter would be answered. The model gets it apart, with the language that nobody said, and what it copies of all this is taken out.
            var foreign = await Ask("Un client m'a écrit : \"My laptop does not start since this morning\", traduis", "texte-14");
            Require(asked[^1].EndsWith("TEXTE\nMy laptop does not start since this morning\nDEMANDE\nTraduis ce texte en français.\nTraduction :", StringComparison.Ordinal)
                && foreign.GetProperty("message").GetString() == "Votre badge est réparé." && foreign.GetProperty("searchable").GetBoolean(), asked[^1] + " ‖ " + foreign.GetRawText());
            asked.RemoveAt(asked.Count - 1);
            // What comes back untranslated is asked for once more. When it comes back again, the person is told.
            var again = await Ask("Traduis son message en français : La impresora no funciona desde ayer.", "texte-15");
            Require(asked.Count == 4 && asked[^1].Contains("Ne recopie pas", StringComparison.Ordinal) && again.GetProperty("message").GetString() == "L'imprimante ne fonctionne pas depuis hier."
                && !again.GetProperty("notice").GetString()!.Contains("sans le traduire", StringComparison.Ordinal), asked[^1] + " ‖ " + again.GetRawText());
            var stuck = await Ask("Traduis en français : Das Büro ist heute geschlossen", "texte-16");
            Require(asked.Count == 6 && stuck.GetProperty("notice").GetString()!.Contains("sans le traduire", StringComparison.Ordinal), asked[^1] + " ‖ " + stuck.GetRawText());
            asked.RemoveRange(2, 4);
            // A name that nothing general explains is looked up here, and the model is not asked for it: it would make its meaning up. The person may want it all the same.
            var house = await Ask("C'est quoi le portillon ?", "nom-1");
            var stranger = await Ask("ZORBEK-12, ça veut dire quoi ?", "nom-2");
            Require(asked.Count == 2 && house.GetProperty("talk").GetString() == "text" && house.GetProperty("view") is var speaking && speaking.GetProperty("named").GetString() == "portillon" && speaking.GetProperty("state").GetString() == "choice"
                && speaking.GetProperty("others")[0].GetProperty("ticket").GetString() == "101" && house.GetProperty("message").GetString()!.Contains("(ticket 101)", StringComparison.Ordinal) && !house.GetProperty("searchable").GetBoolean(), house.GetRawText());
            Require(asked.Count == 2 && stranger.GetProperty("message").GetString() == "Je ne connais pas « ZORBEK-12 », et rien ici n’en parle." && stranger.GetProperty("view").GetProperty("others").GetArrayLength() == 0, stranger.GetRawText());
            var general = await Ask("ZORBEK-12, ça veut dire quoi ?", "nom-3", explain: true);
            Require(asked.Count == 3 && general.GetProperty("talk").GetString() == "text" && general.GetProperty("mark").GetString()!.StartsWith("Explication générale", StringComparison.Ordinal), asked[^1] + " ‖ " + general.GetRawText());
            asked.RemoveAt(asked.Count - 1);
            // A text that is not given is asked for, and nothing is written.
            var lacking = await Ask("Traduis en anglais", "texte-3");
            Require(asked.Count == 2 && lacking.GetProperty("mode").GetString() == "chat" && lacking.GetProperty("message").GetString()!.Contains("Collez le texte", StringComparison.Ordinal), lacking.GetRawText());
            // Another alphabet fills the engine sooner: the person is told to give it in parts, before anything is asked of the model.
            Require((await Ask("Traduis en français : " + new string('ж', 2400), "texte-13")).GetProperty("message").GetString()!.Contains("trop long", StringComparison.Ordinal) && asked.Count == 2, asked[^1]);
            // The person wants the solved tickets, or asks as a requester: no text is written.
            foreach (var refused in new[] { await Ask(mail, "texte-4", search: true), await Ask(mail, "texte-5", mode: "requester") })
                Require(asked.Count(input => input.Contains("DEMANDE\n", StringComparison.Ordinal)) == 2 && refused.GetProperty("mode").GetString() != "chat", refused.GetRawText());
            // A message that leans on the problem in hand is told of it. One about something else is not.
            var problem = await Ask("Le badge du gardien est refusé au portillon", "texte-6");
            var thread = problem.GetProperty("thread");
            await Ask("Écris-lui un message avec la marche à suivre", "texte-7", thread);
            Require(asked[^1].Contains("‹contexte›\nProblème : Le badge du gardien est refusé", StringComparison.Ordinal), asked[^1]);
            var elsewhere = await Ask("Écris une annonce pour la coupure de courant de lundi", "texte-8", thread);
            Require(!asked[^1].Contains("badge", StringComparison.OrdinalIgnoreCase), asked[^1]);
            // What the model wrote on its own is shown to the person.
            Require(elsewhere.GetProperty("notice").GetString()!.Contains("Ajouté par le modèle, à vérifier : « Votre badge est réparé", StringComparison.Ordinal), elsewhere.GetRawText());
            // « Ce mail » is none of what was answered: it is asked for. « Ça » is the answer in hand.
            var given = asked.Count;
            Require((await Ask("Corrige ce mail", "texte-11", thread)).GetProperty("message").GetString()!.Contains("Collez le texte", StringComparison.Ordinal) && asked.Count == given, asked[^1]);
            await Ask("Traduis ça en anglais", "texte-12", thread);
            Require(asked.Count == given + 1 && asked[^1].Contains("Réponse donnée : ", StringComparison.Ordinal), asked[^1]);
            // « … que c'est réparé » is what the message must say: it closes nothing.
            Require((await Ask("Écris un message pour dire que c’est réglé", "texte-9", thread)).GetProperty("talk").GetString() == "text", "Un texte qui dit « c’est réglé » reste un texte.");
            var next = await Ask("Ça ne marche toujours pas", "texte-10", thread);
            Require(next.GetProperty("thread").GetProperty("problem").GetProperty("told").GetString()!.StartsWith("Le badge du gardien est refusé", StringComparison.Ordinal), next.GetRawText());
            // The history may only hold what came after: the page still says which problem goes on.
            Require(f.App.ThreadAfterFixture(new("merci", "merci", "Avec plaisir.", [], []), thread) is { Question: "Le badge du gardien est refusé au portillon", Problem.Told.Length: > 0 }
                && f.App.ThreadAfterFixture(new("Badge", "Le badge du gardien est refusé au portillon", "Texte relu", [], []), thread) is { Answer: "Texte relu", Problem.Told.Length: > 0 }
                && f.App.ThreadAfterFixture(new("Badge", "Le badge du gardien est refusé au portillon", "Texte relu", [], []), null) is { Answer: "Texte relu", Problem: null }, "Le fil de la page et celui de l’historique");
        }),
        ("Assistant: an open ticket named by its number is read, then its problem is searched among the solved ones", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil.");
            await f.App.SeedRelaisComposedFixtureAsync("102", "Badge du gardien refusé au portillon nord", "Remplacement du lecteur de badge du portillon par le fournisseur Orion.");
            browser.Tickets.Add("4512", ("Portillon : badge du gardien refusé", ""));
            browser.Pending.Add("4512",
            [
                ["Description initiale", "2026-03-04 08:00", "Demandeur", "Le badge du gardien est refusé au portillon depuis lundi.", "", ""],
                ["Solution", "2026-03-04 09:00", "Technicien", "Réencodage du badge du gardien depuis le poste d’accueil.", "Solution refusée", ""],
                ["Suivi", "2026-03-04 10:00", "Demandeur", "Le voyant du lecteur reste rouge.", "", ""],
                ["Suivi", "2026-03-04 11:00", "Technicien", "Le code du coffre est ZX-81.", "Privé", "Privée"]
            ]);
            var asked = new List<string>();
            f.App.UseAssistantFixture((_, input) => { lock (asked) asked.Add(input); return "UTILES : A, B\nRéencodez le badge depuis le poste d’accueil. [A]\nFaites remplacer le lecteur de badge par le fournisseur Orion. [B]"; });
            var answer = await f.Call("assistant.ask", new { question = "Comment résoudre le ticket 4512 ?", requestId = "essai-12", memory = false, history = false });
            var everything = answer.GetRawText() + string.Join(' ', asked) + string.Join(' ', f.Events.Select(item => Seen(item).GetRawText()));
            Require(answer.GetProperty("message").GetString()! is var message && message.Contains("Orion", StringComparison.Ordinal) && !message.Contains("Réencodez", StringComparison.Ordinal), "Le geste refusé dans ce ticket ne revient pas : " + answer.GetRawText());
            Require(asked is [var read] && read.Contains("depuis lundi", StringComparison.Ordinal) && read.Contains("reste rouge", StringComparison.Ordinal) && !everything.Contains("ZX-81", StringComparison.Ordinal), "Le ticket est lu, sans ce qu'il garde privé : " + string.Join(" ‖ ", asked));
            Require(answer.GetProperty("view").GetProperty("about") is var about && about.GetProperty("ticket").GetString() == "4512" && about.GetProperty("url").GetString() == RelaisResponseBrowser.TicketUrl("4512")
                && answer.GetProperty("sources").EnumerateArray().All(source => source.GetProperty("ticket").GetProperty("id").GetString() != "4512") && Labels(f, "essai-12").FirstOrDefault() == "Je lis le ticket 4512", answer.GetRawText());
            // What follows speaks of the same ticket: it is not read again, and its refused solution stays away.
            browser.Events.Clear();
            var next = await f.Call("assistant.ask", new { question = "Ça ne marche toujours pas", ticket = "4512", requestId = "essai-13", memory = false, history = false, thread = answer.GetProperty("thread") });
            Require(!browser.Events.Contains("read:4512", StringComparer.Ordinal) && next.GetProperty("message").GetString()! is var end && !end.Contains("Réencodez", StringComparison.Ordinal) && !end.Contains("Orion", StringComparison.Ordinal)
                && next.GetProperty("thread").GetProperty("problem").GetProperty("ticket").GetString() == "4512", next.GetRawText() + " ‖ " + string.Join(" ", browser.Events));
            // A mail of GLPI is pasted with one more line. The ticket does not hold this line, and the answer keeps what it called for.
            var pasted = await f.Call("assistant.ask", new { question = "[GLPI #0004512] Nouveau ticket Badge du gardien refusé\nLa batterie du lecteur est gonflée", requestId = "essai-13b", memory = false, history = false });
            Require(Sent(f, "assistant.view", "essai-13b").Select(item => item.GetProperty("view")).Append(pasted.GetProperty("view")).All(view => view.GetProperty("warning").GetString()!.StartsWith("Danger possible", StringComparison.Ordinal))
                && pasted.GetProperty("view").GetProperty("about").GetProperty("ticket").GetString() == "4512", pasted.GetRawText());
        }),
        ("Assistant: a ticket is told in a few lines, from what GLPI says of it now", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil.");
            browser.Tickets.Add("4512", ("Portillon : badge refusé", ""));
            browser.Pending.Add("4512",
            [
                ["Tâche", "2026-03-06 09:00", "Technicien", "Monter le nouveau lecteur dès sa livraison.", "À faire", ""],
                ["Suivi", "2026-03-05 11:00", "Technicien", "Le code du coffre est ZX-81.", "Privé", "Privée"],
                ["Suivi", "2026-03-05 10:00", "Technicien", "Le voyant du lecteur reste rouge.", "", ""],
                ["Solution", "2026-03-04 09:00", "Technicien", "Badge réencodé.", "Solution refusée", ""],
                ["Description initiale", "2026-03-04 08:00", "Demandeur", "Le badge du gardien est refusé au portillon depuis lundi.", "", ""]
            ]);
            const string head = "Ticket 4512 : Portillon : badge refusé\nÉtat : En cours (attribué), ouvert le 04/03/2026, dernier échange le 06/03/2026",
                lines = "Problème : le badge du gardien est refusé au portillon depuis lundi.\nFait : le voyant du lecteur reste rouge.\nÀ suivre : monter le nouveau lecteur dès sa livraison.";
            var asked = new List<string>();
            f.App.UseAssistantFixture((_, input) => { lock (asked) asked.Add(input); return lines; });
            Task<JsonElement> Ask(string question, string id, string ticket = "", string mode = "", bool useModel = true) => f.Call("assistant.ask", new { question, requestId = id, memory = false, history = false, ticket, mode, useModel });
            string Everything(JsonElement answer) => answer.GetRawText() + string.Join(' ', asked) + string.Join(' ', f.Events.Select(item => Seen(item).GetRawText()));
            var answer = await Ask("Résume le ticket 4512", "essai-60");
            Require(answer.GetProperty("message").GetString() == head + "\n\n" + lines && answer.GetProperty("talk").GetString() == "text" && !answer.GetProperty("searchable").GetBoolean(), answer.GetRawText());
            Require(asked is [var read] && read.Contains("04/03/2026, solution refusée : Badge réencodé.", StringComparison.Ordinal) && read.Contains("06/03/2026, tâche à faire : Monter le nouveau lecteur", StringComparison.Ordinal)
                && read.IndexOf("solution refusée", StringComparison.Ordinal) < read.IndexOf("reste rouge", StringComparison.Ordinal) && read.IndexOf("reste rouge", StringComparison.Ordinal) < read.IndexOf("tâche à faire", StringComparison.Ordinal), string.Join(" ‖ ", asked));
            var notice = answer.GetProperty("notice").GetString()!;
            Require(!Everything(answer).Contains("ZX-81", StringComparison.Ordinal) && notice.StartsWith("Un échange privé", StringComparison.Ordinal) && !notice.Contains("Ajouté", StringComparison.Ordinal), "Ce que GLPI garde privé reste privé : " + notice);
            Require(answer.GetProperty("view") is var view && view.GetProperty("state").GetString() == "told" && view.GetProperty("about").GetProperty("ticket").GetString() == "4512" && view.GetProperty("about").GetProperty("url").GetString() == RelaisResponseBrowser.TicketUrl("4512")
                && answer.GetProperty("sources").EnumerateArray().Single().GetProperty("ticket").GetProperty("id").GetString() == "4512", answer.GetRawText());
            Require(Labels(f, "essai-60").SequenceEqual(["Je lis le ticket 4512", "Je résume le ticket 4512"]) && Sent(f, "assistant.text", "essai-60").First().GetProperty("text").GetString() == head, string.Join(" ‖ ", Labels(f, "essai-60")));

            // The model fails, or is not there: the ticket still speaks for itself.
            f.App.UseAssistantFixture((_, _) => throw new InvalidOperationException("Moteur arrêté."));
            var failed = await Ask("Où en est ce ticket ?", "essai-61", "4512");
            var alone = await Ask("#4512 : on en est où ?", "essai-62", useModel: false);
            foreach (var shown in new[] { failed, alone })
                Require(shown.GetProperty("message").GetString()! is var message && message.StartsWith(head + "\n\nProblème : Le badge du gardien est refusé", StringComparison.Ordinal) && message.EndsWith("06/03/2026, tâche à faire : Monter le nouveau lecteur dès sa livraison.", StringComparison.Ordinal)
                    && shown.GetProperty("mark").GetString()!.StartsWith("Extraits du ticket 4512", StringComparison.Ordinal) && !Everything(shown).Contains("ZX-81", StringComparison.Ordinal), shown.GetRawText());
            Require(failed.GetProperty("notice").GetString()!.Contains("pas pu écrire", StringComparison.Ordinal) && !alone.GetProperty("notice").GetString()!.Contains("pas pu écrire", StringComparison.Ordinal), failed.GetRawText());

            var last = await Ask("Quel est le dernier message du ticket 4512 ?", "essai-68", useModel: false);
            Require(last.GetProperty("message").GetString()!.StartsWith(head + "\n\nDernier échange : 06/03/2026, tâche à faire : Monter le nouveau lecteur dès sa livraison.\n\nProblème : ", StringComparison.Ordinal), last.GetRawText());

            // What GLPI does not show to this account is not told from the copy of this computer either.
            var gone = await Ask("Comment a été réglé le ticket 101 ?", "essai-63");
            Require(gone.GetProperty("message").GetString()!.StartsWith("Je n’ai pas pu lire le ticket 101", StringComparison.Ordinal) && !gone.GetRawText().Contains("encodage", StringComparison.Ordinal), gone.GetRawText());
            var unknown = await Ask("Résume le ticket 7777", "essai-64");
            Require(unknown.GetProperty("message").GetString()!.StartsWith("Je n’ai pas pu lire le ticket 7777", StringComparison.Ordinal), unknown.GetRawText());

            // A requester is told nothing of it, nor is it read.
            browser.Events.Clear();
            var refused = await Ask("Résume le ticket 4512", "essai-65", mode: "requester");
            Require(!refused.GetRawText().Contains("voyant", StringComparison.Ordinal) && !refused.GetRawText().Contains("gardien", StringComparison.Ordinal) && !browser.Events.Contains("read:4512", StringComparer.Ordinal), refused.GetRawText() + " ‖ " + string.Join(" ", browser.Events));
        }),
        ("Assistant: with GLPI closed, the copy of this computer is told, and says how old it is", async () =>
        {
            await using var f = new SessionFixture();
            await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil.");
            f.App.UseAssistantFixture((_, _) => "Problème : rien de noté.\nFait : rien de noté.\nSolution : le badge du gardien a été réencodé depuis le poste d’accueil.");
            var told = await f.Call("assistant.ask", new { question = "Comment a été réglé le ticket 101 ?", requestId = "essai-66", memory = false, history = false });
            Require(told.GetProperty("message").GetString()! is var message && message.StartsWith("Ticket 101 : Badge du gardien refusé au portillon\nÉtat : Résolu, dernier échange le 01/03/2026\n\n", StringComparison.Ordinal) && message.EndsWith("Solution : le badge du gardien a été réencodé depuis le poste d’accueil.", StringComparison.Ordinal)
                && told.GetProperty("notice").GetString() == "Le ticket 101 n’a pas été relu dans GLPI : ce résumé part de la copie de ce poste, du 01/03/2026." && told.GetProperty("view").GetProperty("state").GetString() == "settled", told.GetRawText());
            var unknown = await f.Call("assistant.ask", new { question = "Résume le ticket 7777", requestId = "essai-67", memory = false, history = false });
            Require(unknown.GetProperty("message").GetString()!.Contains("GLPI n’est pas ouvert", StringComparison.Ordinal), unknown.GetRawText());
        }),
        ("Assistant: GLPI is asked for two words of the problem together, then for one alone", () =>
        {
            Require(PilotApplication.LivePieces(["imprimantes", "imprimante", "bloquée", "0x80070005", "quai"]).SequenceEqual(["imprimante", "bloqu", "0x80070005"]), string.Join(" ", PilotApplication.LivePieces(["imprimantes", "imprimante", "bloquée", "0x80070005", "quai"])));
            Require(PilotApplication.LiveSearches(["quai", "imprimante", "bloqu"]).SequenceEqual([("quai", "imprimante"), ("quai", "bloqu"), ("imprimante", "bloqu"), ("quai", "")])
                && PilotApplication.LiveSearches(["VPN"]).SequenceEqual([("VPN", "")]) && PilotApplication.LiveSearches([]).Count == 0, "Ordre des recherches");
            return Task.CompletedTask;
        }),
        ("Assistant: a ticket that cannot be read says so, and the person's own words still count", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil.");
            f.App.UseAssistantFixture((_, _) => "UTILES : A\nRéencodez le badge depuis le poste d’accueil. [A]");
            var unread = await f.Call("assistant.ask", new { question = "Comment résoudre le ticket 999 ?", requestId = "essai-14", memory = false, history = false });
            Require(unread.GetProperty("mode").GetString() == "describe" && unread.GetProperty("message").GetString()!.Contains("ticket 999", StringComparison.Ordinal) && unread.GetProperty("sources").GetArrayLength() == 0, unread.GetRawText());
            var described = await f.Call("assistant.ask", new { question = "Le badge du gardien est refusé au portillon", ticket = "999", requestId = "essai-15", memory = false, history = false, thread = unread.GetProperty("thread") });
            Require(described.GetProperty("message").GetString()!.Contains("poste d’accueil", StringComparison.Ordinal) && described.GetProperty("notice").GetString()!.Contains("ticket 999", StringComparison.Ordinal), described.GetRawText());
            // A requester, or a technician who asks as one, never has a ticket read for them.
            browser.Events.Clear();
            var told = new List<string>();
            f.App.UseAssistantFixture((_, input) => { lock (told) told.Add(input); return "CONSEIL : Notez le message affiché."; });
            var requester = await f.Call("assistant.ask", new { question = "Comment résoudre le ticket 101 ?", mode = "requester", requestId = "essai-16", history = false });
            Require(!browser.Events.Any(item => item.StartsWith("read:", StringComparison.Ordinal)) && !(requester.GetRawText() + string.Join(' ', told)).Contains("encodage", StringComparison.Ordinal), requester.GetRawText() + " ‖ " + string.Join(" ‖ ", told));
        }),
        ("Assistant: what the lists of GLPI could not say is told with the answer", async () =>
        {
            foreach (var slow in new[] { false, true })
            {
                var browser = new RelaisResponseBrowser { SupportsDescription = true, Narrowed = !slow };
                await using var f = new SessionFixture(browser.Service);
                browser.Tickets.Add("303", ("Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil."));
                await f.App.SeedRelaisComposedFixtureAsync("202", "Scanner du comptoir en panne", "Changement du câble du scanner.");
                f.App.UseAssistantFixture((_, _) => "UTILES : A\nRéencodez le badge depuis le poste d’accueil. [A]");
                if (slow) f.App.SlowListsFixture();
                var answer = await f.Call("assistant.ask", new { question = "Le badge du gardien est refusé au portillon", requestId = "essai-22", memory = false, history = false });
                var notice = answer.GetProperty("notice").GetString()!;
                Require(answer.GetProperty("message").GetString()!.Contains("poste d’accueil", StringComparison.Ordinal) && notice.Contains("seuls les titres", StringComparison.Ordinal) == slow && notice.Contains("filtre par défaut", StringComparison.Ordinal) != slow
                    && (!slow || browser.TextSearches.Count > 0 && browser.TextSearches.All(search => search.Field == "1")), (slow ? "GLPI lent" : "Filtre par défaut") + " : " + answer.GetRawText() + " ‖ " + string.Join(" ", browser.TextSearches));
            }
        }),
        ("Assistant: a ticket kept here is still answered from when GLPI cannot show it again, and none of it goes to a requester", async () =>
        {
            var browser = new RelaisResponseBrowser { ReadFailure = _ => new TimeoutException("GLPI ne répond pas.") };
            await using var f = new SessionFixture(browser.Service);
            browser.Tickets.Add("505", ("Badge du gardien refusé au portillon", "Le voyant reste rouge."));
            await f.App.SeedRelaisComposedFixtureAsync("505", "Badge du gardien refusé au portillon", "Le voyant reste rouge.", settled: false);
            await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon sud", "Réencodage du badge du gardien depuis le poste d’accueil.");
            f.App.UseAssistantFixture((_, _) => "UTILES : A\nRéencodez le badge depuis le poste d’accueil. [A]");
            var answer = await f.Call("assistant.ask", new { question = "Comment résoudre le ticket 505 ?", requestId = "essai-23", memory = false, history = false });
            Require(answer.GetProperty("message").GetString()!.Contains("poste d’accueil", StringComparison.Ordinal) && answer.GetProperty("notice").GetString()!.Contains("Le ticket 505 n’a pas été relu dans GLPI", StringComparison.Ordinal), answer.GetRawText());
            // The same conversation, seen as a requester: what was said before came from tickets.
            var told = new List<string>();
            f.App.UseAssistantFixture((_, input) => { lock (told) told.Add(input); return "CONSEIL : Notez le message affiché."; });
            var after = await f.Call("assistant.ask", new { question = "Ça ne marche toujours pas", mode = "requester", requestId = "essai-24", history = false, thread = answer.GetProperty("thread") });
            var everything = after.GetRawText() + string.Join(' ', told);
            Require(new[] { "encodage", "portillon", "505", "101" }.All(word => !everything.Contains(word, StringComparison.Ordinal)), everything);
        }),
        ("Assistant: the words of a capture are read by Windows, for a requester too, and an open session is needed", async () =>
        {
            await using var f = new SessionFixture(new RelaisResponseBrowser().Service);
            async Task<string> ReadAsync(string picture) => (await f.Call("assistant.picture.read", new { picture })).GetProperty("text").GetString()!;
            async Task RefusedAsync(string picture, string said)
            {
                try { await ReadAsync(picture); } catch (Exception error) when (error is InvalidDataException or InvalidOperationException) { Require(error.Message == said, error.Message); return; }
                throw new InvalidOperationException("Une image a été lue à tort.");
            }
            await RefusedAsync("R0lGODlhAQABAAAAACw=", "Cette image n’a pas pu être lue.");
            if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
            {
                foreach (var (scale, dark) in new[] { (1f, false), (1.5f, true) })
                {
                    var read = await ReadAsync(CapturedWindow(scale, dark));
                    Console.WriteLine($"Capture lue à l’échelle {scale} : " + read.ReplaceLineEndings(" ⏎ "));
                    Require(read.Contains("0x80070035", StringComparison.Ordinal) && read.Contains("partage", StringComparison.Ordinal) && !read.Contains("Annuler", StringComparison.Ordinal), read);
                }
                await f.Call("profile.select", new { audience = "user" });
                Require((await ReadAsync(CapturedWindow(1, false))).Contains("0x80070035", StringComparison.Ordinal), "Un demandeur lit aussi sa capture.");
                // A picture that announces itself as a PNG and is cut short.
                await RefusedAsync("iVBORw0KGgoAAAANSUhEUgAAAAEAAAAB", "Windows n’a pas pu lire cette image.");
            }
            f.App.SessionLocked = true;
            await RefusedAsync("iVBORw0KGgo=", "Déverrouillez le poste pour utiliser l’assistant.");
        }),
        ("Assistant: a technician who asks as a requester gets nothing of the tickets", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil.");
            var asked = new List<string>();
            f.App.UseAssistantFixture((_, input) => { lock (asked) asked.Add(input); return "UTILES : aucun\nCONSEIL : Présentez le badge à plat devant le lecteur.\nQUESTION : Le voyant s’allume-t-il ?"; });
            var answer = await f.Call("assistant.ask", new { question = "Le badge du gardien est refusé au portillon", mode = "requester", requestId = "essai-6", history = false });
            Require(answer.GetProperty("sources").GetArrayLength() == 0 && !(answer.GetRawText() + string.Join(' ', asked)).Contains("Réencodage", StringComparison.Ordinal) && browser.Events.SequenceEqual(["articles"])
                && answer.GetProperty("message").GetString()!.Contains("à plat", StringComparison.Ordinal) && answer.GetProperty("notice").GetString()!.Contains("comme un demandeur", StringComparison.Ordinal), answer.GetRawText());
        }),
        ("Assistant: what this computer does not know is read in GLPI, and a ticket read is kept for the next question", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            browser.Tickets.Add("303", ("Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil."));
            browser.Tickets.Add("404", ("Écran noir en salle de réunion", "Remplacement du câble vidéo."));
            await f.App.SeedRelaisComposedFixtureAsync("202", "Scanner du comptoir en panne", "Changement du câble du scanner.");
            f.App.UseAssistantFixture((_, _) => "UTILES : A\nRéencodez le badge depuis le poste d’accueil. [A]");
            var answer = await f.Call("assistant.ask", new { question = "Le badge du gardien est refusé au portillon", requestId = "essai-3", memory = false, history = false });
            Require(answer.GetProperty("message").GetString()!.Contains("poste d’accueil", StringComparison.Ordinal) && browser.Events.Contains("read:303", StringComparer.Ordinal) && !browser.Events.Contains("read:404", StringComparer.Ordinal),
                answer.GetRawText() + " ‖ " + string.Join(" ", browser.Events));
            Require(Labels(f, "essai-3").Any(label => label.Contains("GLPI", StringComparison.Ordinal)), string.Join(" ‖ ", Labels(f, "essai-3")));
        }),
        ("Assistant: one word lists the problems already settled, and the one chosen is answered", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil.");
            await f.App.SeedRelaisComposedFixtureAsync("102", "Badge du gardien refusé au portillon nord", "Remplacement du lecteur de badge du portillon par le fournisseur Orion.");
            await f.App.SeedRelaisComposedFixtureAsync("202", "Scanner du comptoir en panne", "Changement du câble du scanner.");
            var wrote = 0;
            f.App.UseAssistantFixture((_, _) => { Interlocked.Increment(ref wrote); return "UTILES : A\nRéencodez le badge depuis le poste d’accueil. [A]"; });
            var word = await f.Call("assistant.ask", new { question = "badge", requestId = "essai-27", memory = false, history = false });
            Require(word.GetProperty("mode").GetString() == "describe" && word.GetProperty("view").GetProperty("state").GetString() == "choice" && word.GetProperty("view").GetProperty("others").GetArrayLength() == 2
                && wrote == 0 && !browser.Events.Any(item => item.StartsWith("read:", StringComparison.Ordinal)), word.GetRawText());
            var chosen = await f.Call("assistant.ask", new { question = "Badge du gardien refusé au portillon", requestId = "essai-28", memory = false, history = false, thread = word.GetProperty("thread") });
            Require(chosen.GetProperty("message").GetString()!.Contains("poste d’accueil", StringComparison.Ordinal) && chosen.GetProperty("mode").GetString() == "written" && wrote == 1, chosen.GetRawText());
        }),
        ("Assistant: before any ticket is kept here, the GLPI that is open answers, with its memory", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            browser.Tickets.Add("303", ("Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil."));
            f.App.SealRelaisMemoryFixture();
            f.App.UseAssistantFixture((_, _) => "UTILES : A\nRéencodez le badge depuis le poste d’accueil. [A]");
            const string problem = "Le badge du gardien est refusé au portillon";
            var installation = ObjectIdentity.Installation(SessionFixture.SourceA);
            var answer = await f.Call("assistant.ask", new { question = problem, requestId = "essai-25", history = false });
            Require(answer.GetProperty("message").GetString()!.Contains("poste d’accueil", StringComparison.Ordinal), answer.GetRawText());
            var key = answer.GetProperty("points")[0].GetProperty("sourceKey").GetString()!;
            var kept = await f.Call("relais.memory.feedback", new { confirmed = true, source = "cache", installation, key, works = true, question = problem, conversationId = "essai" });
            Require(kept.GetProperty("item").GetProperty("works").GetBoolean(), kept.GetRawText());
            // Another GLPI than the open one, of which nothing is kept here, still has no memory on this computer.
            try { await f.Call("assistant.ask", new { question = problem, requestId = "essai-26", history = false, installation = "http://autre-glpi.test/glpi" }); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Un GLPI inconnu de ce poste a reçu une réponse.");
        }),
        ("Assistant: a technician is answered from the knowledge base too, and a requester only from what is published", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            static string Url(int id) => ObjectIdentity.Installation(SessionFixture.SourceA) + "/front/knowbaseitem.form.php?id=" + id;
            browser.Articles.Add(new("7", "Remplacer la pile d’un badge", "Le badge du gardien porte une pile CR2032. Ouvrez le badge avec le tournevis T5, puis remplacez la pile.", Url(7), false));
            browser.Articles.Add(new("8", "Badge oublié : entrer au portillon", "Sonnez au portillon et présentez le badge visiteur du gardien.", Url(8), true));
            browser.Articles.Add(new("9", "Réserver une salle", "La réservation se fait dans le calendrier.", Url(9), false));
            var asked = new List<string>();
            f.App.UseAssistantFixture((_, input) => { lock (asked) asked.Add(input); return "UTILES : A\nOuvrez le badge avec le tournevis T5, puis remplacez la pile. [A]"; });
            var answer = await f.Call("assistant.ask", new { question = "Comment remplacer la pile du badge du gardien ?", requestId = "essai-8", memory = false, history = false });
            var source = answer.GetProperty("view").GetProperty("gestures")[0].GetProperty("sources")[0];
            Require(answer.GetProperty("message").GetString()! is var message && message.Contains("tournevis T5", StringComparison.Ordinal) && message.Contains("base de connaissances", StringComparison.Ordinal)
                && source.GetProperty("kind").GetString() == "article" && source.GetProperty("url").GetString() == Url(7), answer.GetRawText());
            Require(browser.Events.Contains("article:7", StringComparer.Ordinal) && !browser.Events.Contains("article:9", StringComparer.Ordinal), "Seuls les articles proches sont ouverts : " + string.Join(" ", browser.Events));

            browser.Events.Clear(); asked.Clear();
            f.App.UseAssistantFixture((_, input) => { lock (asked) asked.Add(input); return "UTILES : A\nSonnez au portillon et présentez le badge visiteur du gardien. [A]\nQUESTION : Le portillon s’est-il ouvert ?"; });
            var hidden = await f.Call("assistant.ask", new { question = "Comment remplacer la pile du badge du gardien ?", mode = "requester", requestId = "essai-9", history = false });
            Require(!(hidden.GetRawText() + string.Join(' ', asked)).Contains("CR2032", StringComparison.Ordinal) && !(hidden.GetRawText() + string.Join(' ', asked)).Contains("tournevis", StringComparison.Ordinal)
                && browser.Events.SequenceEqual(["articles"]), hidden.GetRawText() + " ‖ " + string.Join(" ", browser.Events));
            var shown = await f.Call("assistant.ask", new { question = "Badge oublié, comment entrer au portillon ?", mode = "requester", requestId = "essai-11", history = false });
            Require(shown.GetProperty("message").GetString()!.Contains("badge visiteur", StringComparison.Ordinal) && browser.Events.Contains("article:8", StringComparer.Ordinal), shown.GetRawText() + " ‖ " + string.Join(" ", browser.Events));

            browser.ArticleFailure = new TimeoutException("GLPI ne répond pas.");
            browser.Typed = "clavier"; browser.PutBack.Clear();
            await f.App.SeedRelaisComposedFixtureAsync("101", "Pile du badge du gardien vide", "Remplacement de la pile du badge.");
            f.App.UseAssistantFixture((_, _) => "UTILES : A\nRemplacez la pile du badge. [A]");
            var without = await f.Call("assistant.ask", new { question = "Comment remplacer la pile du badge du gardien ?", requestId = "essai-10", memory = false, history = false });
            Require(without.GetProperty("message").GetString()!.Contains("Remplacez la pile", StringComparison.Ordinal) && without.GetProperty("notice").GetString()!.Contains("GLPI n’a pas pu être lu", StringComparison.Ordinal), without.GetRawText());
            await browser.Service.KnowledgeLeft;
            Require(browser.PutBack.SequenceEqual(["clavier"]), "La recherche de la personne est remise même quand la lecture échoue : " + string.Join(", ", browser.PutBack));
        }),
        ("Assistant: an exchange that cites an article of GLPI says so, and comes back only to whoever GLPI still shows it to", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            var url = ObjectIdentity.Installation(SessionFixture.SourceA) + "/front/knowbaseitem.form.php?id=7";
            browser.Articles.Add(new("7", "Remplacer la pile d’un badge", "Le badge du gardien porte une pile CR2032. Ouvrez le badge avec le tournevis T5, puis remplacez la pile.", url, false));
            f.App.UseAssistantFixture((_, _) => "UTILES : A\nOuvrez le badge avec le tournevis T5, puis remplacez la pile. [A]");
            var answer = await f.Call("assistant.ask", new { question = "Comment remplacer la pile du badge du gardien ?", requestId = "essai-21", memory = false, history = false });
            var (told, keys) = f.App.ArticleHistoryFixture(answer);
            Require(told.Contains("de la base de connaissances de GLPI (" + url + ")", StringComparison.Ordinal) && !told.Contains("fourni avec l’application", StringComparison.Ordinal)
                && keys.SequenceEqual(["article-glpi:" + url + "#Remplacer la pile d’un badge"]), told + " ‖ " + string.Join(" ", keys));
            async Task Seen(int expected, int asked, string why, bool forget = true, bool requester = false)
            {
                browser.Events.Clear();
                if (forget) f.App.ForgetSeenFixture();
                var seen = await f.App.ArticlesSeenFixtureAsync(keys, requester);
                Require(seen == expected && browser.Events.Count(item => item == "articles") == asked && !browser.Events.Any(item => item.StartsWith("article:", StringComparison.Ordinal)), why + $" : {seen}, " + string.Join(" ", browser.Events));
            }
            await Seen(1, 0, "Ce que cette session vient de voir n’est pas redemandé", forget: false);
            await Seen(1, 1, "GLPI montre encore l’article, et ne compte aucune vue");
            await Seen(0, 0, "Un demandeur n’en reçoit rien", requester: true);
            browser.Articles.Clear();
            await Seen(0, 1, "Un article retiré ne revient pas");
            browser.ArticleFailure = new TimeoutException("GLPI ne répond pas.");
            await Seen(0, 1, "Ce qui n’est pas prouvé reste caché");
        }),
        ("Assistant: a question of the trial reads GLPI and keeps nothing of it", async () =>
        {
            var browser = new RelaisResponseBrowser { Recognized = true };
            await using var f = new SessionFixture(browser.Service);
            browser.Tickets.Add("303", ("Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil."));
            await f.App.SeedRelaisComposedFixtureAsync("202", "Scanner du comptoir en panne", "Changement du câble du scanner.");
            f.App.UseAssistantFixture((_, _) => "UTILES : A\nRéencodez le badge depuis le poste d’accueil. [A]");
            foreach (var learn in new[] { false, true })
            {
                var answer = await f.Call("assistant.ask", new { question = "Le badge du gardien est refusé au portillon", requestId = "essai-7", memory = false, history = false, learn });
                Require(answer.GetProperty("message").GetString()!.Contains("poste d’accueil", StringComparison.Ordinal) && browser.Events.Contains("read:303", StringComparer.Ordinal), answer.GetRawText());
                Require(await f.App.ObservedTicketsFixtureAsync() > 0 == learn, learn ? "Ce que la personne lit doit être gardé." : "Une question d'épreuve ne doit rien garder.");
            }
        }),
        ("Assistant: an unreachable GLPI takes nothing from what this computer knows", async () =>
        {
            var browser = new RelaisResponseBrowser { ReadFailure = _ => new TimeoutException("GLPI ne répond pas.") };
            await using var f = new SessionFixture(browser.Service);
            browser.Tickets.Add("303", ("Badge du gardien refusé au portillon", "Réencodage du badge du gardien."));
            await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon", "Remplacement du lecteur de badge.");
            f.App.UseAssistantFixture((_, _) => "UTILES : A\nFaites remplacer le lecteur de badge. [A]");
            var answer = await f.Call("assistant.ask", new { question = "Le badge du gardien est refusé au portillon", requestId = "essai-4", memory = false, history = false });
            Require(answer.GetProperty("message").GetString()!.Contains("lecteur de badge", StringComparison.Ordinal) && answer.GetProperty("notice").GetString()!.Contains("GLPI n’a pas pu être lu", StringComparison.Ordinal), answer.GetRawText());
        }),
        ("Assistant: a question left to GLPI starts nothing, and an empty one is refused", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            f.App.UseAssistantFixture((_, _) => throw new InvalidOperationException("Le modèle ne devait pas être appelé."));
            var before = f.Events.Count(item => item.Name.StartsWith("relais.", StringComparison.Ordinal));
            var answer = await f.Call("assistant.ask", new { question = "Liste les tickets ouverts", requestId = "essai-5" });
            Require(answer.GetProperty("route").GetString() == "glpi" && !answer.TryGetProperty("message", out _), answer.GetRawText());
            Require(f.Events.Count(item => item.Name.StartsWith("relais.", StringComparison.Ordinal)) == before && browser.Events.Count == 0, "Rien n'a été cherché ni démarré.");
            try { await f.Call("assistant.ask", new { question = "  " }); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Une demande vide a été acceptée.");
        }),
        ("Assistant: what is said to the assistant itself is answered in a word, without any search", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil.");
            var written = 0;
            f.App.UseAssistantFixture((_, _) => { written++; return "UTILES : A\nRéencodez le badge depuis le poste d’accueil. [A]"; });
            foreach (var (said, told) in new[] { ("Bonjour", "Bonjour"), ("Merci beaucoup", ""), ("Au revoir", "Au revoir"), ("Que peux-tu faire ?", "« A réglé »"), ("Bonjour, tu peux m'aider ?", "« A réglé »"), ("Ça va ?", "Tout fonctionne") })
            {
                var answer = await f.Call("assistant.ask", new { question = said, requestId = "mot", memory = false, history = false });
                Require(answer.GetProperty("mode").GetString() == "chat" && answer.GetProperty("message").GetString()!.Contains(told, StringComparison.Ordinal) && answer.GetProperty("sources").GetArrayLength() == 0, said + " : " + answer.GetRawText());
            }
            var requester = await f.Call("assistant.ask", new { question = "Que peux-tu faire ?", mode = "requester", requestId = "mot", history = false });
            Require(requester.GetProperty("message").GetString() is { } offered && offered.Contains("demande", StringComparison.Ordinal) && !offered.Contains("ticket", StringComparison.Ordinal), requester.GetRawText());
            Require(written == 0 && browser.Events.Count == 0 && Sent(f, "assistant.step", "mot").Count == 0, "Une politesse a lancé une recherche.");
            // In the middle of a problem, « au revoir » still ends it, and « aide-moi » is about it.
            var problem = await f.Call("assistant.ask", new { question = "Le badge du gardien est refusé au portillon", requestId = "mot-1", memory = false, history = false });
            var bye = await f.Call("assistant.ask", new { question = "Au revoir", requestId = "mot-2", memory = false, history = false, thread = problem.GetProperty("thread") });
            Require(bye.GetProperty("mode").GetString() == "chat" && written == 1, bye.GetRawText());
            var more = await f.Call("assistant.ask", new { question = "Aide-moi", requestId = "mot-3", memory = false, history = false, thread = problem.GetProperty("thread") });
            Require(more.GetProperty("mode").GetString() != "chat" && written == 2, more.GetRawText());
        }),
        ("Assistant: the reflection of the model reaches the page apart from the answer, and never a requester", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil.");
            f.App.UseAssistantFixture((_, _) => "UTILES : A\nRéencodez le badge depuis le poste d’accueil. [A]", "Je compare le badge et le lecteur.");
            var answer = await f.Call("assistant.ask", new { question = "Le badge du gardien est refusé au portillon", requestId = "essai-17", memory = false, history = false });
            Require(Sent(f, "assistant.thought", "essai-17").LastOrDefault() is { ValueKind: JsonValueKind.Object } said && said.GetProperty("text").GetString() == "Je compare le badge et le lecteur."
                && answer.GetProperty("mode").GetString() == "written" && !answer.GetRawText().Contains("Je compare", StringComparison.Ordinal), answer.GetRawText());
            f.App.UseAssistantFixture((_, _) => "CONSEIL : Présentez le badge à plat devant le lecteur.", "Je compare le badge et le lecteur.");
            var requester = await f.Call("assistant.ask", new { question = "Le badge du gardien est refusé au portillon", mode = "requester", requestId = "essai-18", history = false });
            Require(Sent(f, "assistant.thought", "essai-18").Count == 0 && !requester.GetRawText().Contains("Je compare", StringComparison.Ordinal), requester.GetRawText());
        }),
        ("Assistant: what did not help once is kept, and proposed after the rest the next time", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            await f.App.SeedRelaisComposedFixtureAsync("101", "Badge du gardien refusé au portillon", "Réencodage du badge du gardien depuis le poste d’accueil.");
            await f.App.SeedRelaisComposedFixtureAsync("102", "Badge du gardien refusé au portillon nord", "Remplacement du lecteur de badge du portillon par le fournisseur Orion.");
            f.App.SealRelaisMemoryFixture();
            var asked = new List<string>();
            f.App.UseAssistantFixture((_, input) => { lock (asked) asked.Add(input); return "UTILES : A\nEssayez ceci. [A]"; });
            const string problem = "Le badge du gardien est refusé au portillon";
            var first = await f.Call("assistant.ask", new { question = problem, requestId = "essai-19", history = false });
            var key = first.GetProperty("points")[0].GetProperty("sourceKey").GetString()!;
            var kept = await f.Call("relais.memory.feedback", new { confirmed = true, source = "cache", installation = ObjectIdentity.Installation(SessionFixture.SourceA), key, works = false, question = problem, conversationId = "essai" });
            Require(!kept.GetProperty("item").GetProperty("works").GetBoolean(), kept.GetRawText());
            // Another person calls with the same words: the usual remedy is still there, behind the other one.
            var next = await f.Call("assistant.ask", new { question = problem, requestId = "essai-20", history = false });
            var order = new[] { "Réencodage", "Orion" }.OrderBy(word => asked[^1].IndexOf(word, StringComparison.Ordinal)).ToList();
            Require(asked[^1].Contains("Réencodage", StringComparison.Ordinal) && asked[^1].Contains("Orion", StringComparison.Ordinal) && next.GetProperty("points")[0].GetProperty("sourceKey").GetString() != key
                && next.GetProperty("thread").GetProperty("problem").GetProperty("tried").GetArrayLength() == 0 && !next.GetRawText().Contains("écartée", StringComparison.Ordinal), string.Join(", ", order) + " ‖ " + next.GetRawText());
        }),
        ("Assistant: two questions at once each keep their own way", async () =>
        {
            var browser = new RelaisResponseBrowser();
            await using var f = new SessionFixture(browser.Service);
            var ways = await Task.WhenAll(f.App.WayInsideFixtureAsync(AnswerWay.Assistant), f.App.WayInsideFixtureAsync(AnswerWay.Engine));
            Require(ways.SequenceEqual([AnswerWay.Assistant, AnswerWay.Engine]) && f.App.Way == AnswerWay.OpenCode, string.Join(", ", ways) + " puis " + f.App.Way);
        })
    ];

    private static JsonElement Seen((string Name, object? Data) item) => JsonSerializer.SerializeToElement(item.Data, PilotApplication.Json);
    private static List<JsonElement> Sent(SessionFixture f, string name, string request) => f.Events.Where(item => item.Name == name).Select(Seen).Where(item => item.GetProperty("requestId").GetString() == request).ToList();
    private static List<string> Labels(SessionFixture f, string request) => Sent(f, "relais.agent.progress", request).Select(item => item.GetProperty("label").GetString()!).ToList();
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    /// <summary>The window of an error as the screen shows it, in base 64: its title, its text and its buttons, at 100 % or more.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows6.1")]
    private static string CapturedWindow(float scale, bool dark)
    {
        using var picture = new Bitmap((int)(440 * scale), (int)(170 * scale), PixelFormat.Format24bppRgb);
        using var paint = Graphics.FromImage(picture);
        using var letters = new Font("Segoe UI", 12 * scale, GraphicsUnit.Pixel);
        using var ink = new SolidBrush(dark ? Color.White : Color.Black);
        paint.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        paint.Clear(dark ? Color.FromArgb(32, 32, 32) : Color.White);
        foreach (var (text, x, y) in new[] { ("Lecteur réseau", 10, 8), ("Impossible d’ouvrir le partage commun.", 60, 48), ("Code d’erreur : 0x80070035", 60, 68), ("Le chemin réseau n’a pas été trouvé.", 60, 88), ("OK", 270, 138), ("Annuler", 350, 138) })
            paint.DrawString(text, letters, ink, x * scale, y * scale);
        using var file = new MemoryStream();
        picture.Save(file, ImageFormat.Png);
        return Convert.ToBase64String(file.ToArray());
    }
}

namespace GlpiPilot.Runtime
{
    public sealed partial class PilotApplication
    {
        internal void UseAssistantFixture(Func<string, string, string> writes, string thought = "")
        {
            _preferredAudience = "tech";
            RelaisTestThought = thought;
            RelaisTestModel = (stage, input, ct) => { ct.ThrowIfCancellationRequested(); return Task.FromResult(writes(stage, input)); };
        }
        internal (string Told, string[] Keys) ArticleHistoryFixture(JsonElement answer)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(answer.GetRawText())!.AsObject();
            return (KbzaVisibleAnswer(node), KbzaSources(null, node, false, "", null, "").Select(source => source.Key).ToArray());
        }
        internal void ForgetSeenFixture() => _relaisSeen.Clear();
        internal RelaisThread? ThreadAfterFixture(RelaisThread history, JsonElement? shown)
        {
            var former = _relaisHistoryThread.Value;
            _relaisHistoryThread.Value = history;
            try { return RelaisThreadOf(shown is { } thread ? JsonSerializer.SerializeToElement(new { thread }, Json) : JsonSerializer.SerializeToElement(new { }, Json)); }
            finally { _relaisHistoryThread.Value = former; }
        }
        internal void SlowListsFixture() => _slowLists = new(ObjectIdentity.Installation(SessionFixture.SourceA), DateTimeOffset.UtcNow);
        internal async Task<int> ArticlesSeenFixtureAsync(string[] keys, bool requester) => (await KbzaArticlesSeenAsync(
            RelaisKbzaScope.Of(ObjectIdentity.Installation(SessionFixture.SourceA), requester, requester ? "essai" : ""),
            JsonSerializer.SerializeToElement(new[] { new { id = "essai", sources = keys.Select(key => new { key, ticket = "", document = "" }) } }), default)).Count;
        internal Task<long> ObservedTicketsFixtureAsync() => TicketLibrary.Run(c => TicketLibraryStore.ScalarLong(c, null, "SELECT COUNT(*) FROM ticket_library_relais_observed"), default);
        internal async Task<AnswerWay> WayInsideFixtureAsync(AnswerWay way)
        {
            _turnWay.Value = way;
            await Task.Delay(30).ConfigureAwait(false);
            return Way;
        }
    }
}
