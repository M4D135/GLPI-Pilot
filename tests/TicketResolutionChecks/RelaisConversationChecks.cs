using System.Text.Json;
using GlpiPilot.Core;
using Fixture = RelaisAssistantChecks.Fixture;

// The assistant converses before it searches: courtesy, a message naming nothing and a question about the previous answer
// read no ticket, and a ticket is shown only when its title or the passage cited from it names the question. Invented
// tickets that greet and thank make sure that courtesy never finds them.
internal static class RelaisConversationChecks
{
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

    private static readonly Fixture[] Courteous =
    [
        new("5701", "Salut, plus de son sur le casque", "Poste de travail", 80, "Salut, le casque n’émet plus aucun son depuis ce matin. Merci.", "Le pilote audio du poste a été réinstallé."),
        new("5702", "Bonjour, badge refusé à l’entrée", "Accès", 81, "Bonjour, mon badge est refusé à la porte principale. Merci d’avance.", "Le badge a été réactivé dans la console de contrôle d’accès."),
        new("5703", "Merci de remplacer la souris", "Poste de travail", 82, "Merci de remplacer ma souris : le clic droit ne répond plus. Bonne journée.", "La souris a été remplacée par un modèle neuf."),
        // The webcam appears in a follow-up only: neither the title nor the cited solution names it.
        new("5704", "Écran qui scintille", "Poste de travail", 83, "L’écran scintille par moments.", "Le câble vidéo a été remplacé.", "La webcam a aussi été débranchée pendant le test.")
    ];

    private static string Describe(RelaisLocalAnswer answer) => answer.Mode + "/" + answer.Talk + " · " + answer.Message + " · sources " + string.Join(",", answer.Sources.Select(s => s.Ticket.Id))
        + " · semblables " + string.Join(",", answer.Similar.Select(s => s.Ticket.Id)) + " · étapes " + string.Join(" | ", answer.Steps.Select(s => s.Label));

    // Nothing was searched: no source, no similar ticket, no ticket examined, no step or progress about a search.
    private static void RequireNoSearch(RelaisLocalAnswer answer, IReadOnlyCollection<string> progress, string asked)
    {
        Require(answer.Sources.Count == 0 && answer.Points.Count == 0 && answer.Similar.Count == 0 && answer.SimilarCount == 0 && answer.Examined == 0
            && answer.Answer.Length == 0 && answer.Quote.Length == 0 && answer.SourceKey.Length == 0, "« " + asked + " » ne doit rien citer : " + Describe(answer));
        Require(answer.Steps.Count > 0 && answer.Steps.All(s => !s.Label.Contains("echerche", StringComparison.OrdinalIgnoreCase))
            && progress.All(p => !p.Contains("echerche", StringComparison.OrdinalIgnoreCase) && !p.StartsWith("Lecture", StringComparison.Ordinal)),
            "« " + asked + " » ne doit lancer aucune recherche : " + Describe(answer) + " / " + string.Join(" | ", progress));
    }

    private static Func<string, CancellationToken, Task<string>> Model(List<string> inputs, string answer) => (input, _) =>
    {
        inputs.Add(input);
        return Task.FromResult(JsonSerializer.Serialize(new { answer, source = "", quote = "" }));
    };

    internal static async Task RunAsync(string root)
    {
        var (store, installation) = await RelaisAssistantChecks.LibraryAsync(Path.Combine(root, "conversation"), Courteous);
        var progress = new List<string>();
        Task<RelaisLocalAnswer> Ask(string question, RelaisTalk? talk = null, string previous = "")
        {
            progress.Clear();
            return TicketLibraryRelaisAssistant.AskAsync(store, installation, question, previous, null, default, progress: progress.Add, talk: talk);
        }

        // Courtesy: an answer of the application without a model, never a ticket, although tickets greet and thank.
        foreach (var (question, nature) in new[] { ("salut", "greeting"), ("Bonjour", "greeting"), ("merci", "thanks"), ("ça va ?", "wellbeing"), ("ok", "ack"), ("tu fais quoi ?", "capabilities"), ("Merci beaucoup, bonne journée !", "farewell") })
        {
            var answer = await Ask(question);
            Console.WriteLine($"TRACE {question} : {Describe(answer)}");
            Require(answer.Mode == "chat" && answer.Talk == RelaisMessage.Greeting && answer.Mark.Length == 0 && RelaisMessage.Replies(nature, "cache").Contains(answer.Message),
                "« " + question + " » attend la réponse de conversation prévue : " + Describe(answer));
            RequireNoSearch(answer, progress, question);
        }

        // With the local model: its reply, framed by the conversation protocol and marked; the declared head opens the request.
        var inputs = new List<string>();
        var greeted = await Ask("salut", new() { Converse = Model(inputs, "Bonjour ! Décrivez le problème : l’appareil, le message affiché, depuis quand.") });
        using (var request = JsonDocument.Parse(inputs.Single()))
            Require(inputs[0].StartsWith(RelaisLocalModel.StableHead(RelaisMessage.ChatRules), StringComparison.Ordinal)
                && request.RootElement.GetProperty("demande").GetString() == RelaisMessage.Greeting && request.RootElement.GetProperty("message").GetString() == "salut",
                "La demande de conversation doit commencer par sa tête déclarée : " + inputs[0]);
        Require(greeted.Mode == "chat" && greeted.Message.StartsWith("Bonjour !", StringComparison.Ordinal) && greeted.Mark == RelaisMessage.ModelMark
            && greeted.Steps.Any(s => s.Label.StartsWith("Réponse rédigée par le modèle local en ", StringComparison.Ordinal)), "Réponse du modèle attendue : " + Describe(greeted));
        RequireNoSearch(greeted, progress, "salut");
        // A ticket number the conversation never showed is an invention: the application answers instead.
        var invented = await Ask("Bonjour", new() { Converse = Model([], "Bonjour, le ticket #5701 parle de votre casque.") });
        Require(RelaisMessage.Replies("greeting", "cache").Contains(invented.Message) && invented.Mark.Length == 0, "Un numéro de ticket inventé doit être écarté : " + Describe(invented));

        // A real request after a greeting searches the request only.
        var vpn = await Ask("salut, mon vpn ne marche plus");
        Console.WriteLine("TRACE salut, mon vpn ne marche plus : " + Describe(vpn));
        Require(vpn.Mode == "sources" && vpn.Sources.Count > 0 && vpn.Sources.All(s => RelaisAssistantChecks.Library.Any(t => t.Id == s.Ticket.Id && t.Title.Contains("VPN", StringComparison.Ordinal)))
            && vpn.Steps[0].Label.Contains("« vpn »", StringComparison.Ordinal) && !vpn.Steps[0].Label.Contains("salut", StringComparison.OrdinalIgnoreCase),
            "La salutation est retirée de la recherche du VPN : " + Describe(vpn));
        var thanked = await Ask("Bonjour, le casque n’a plus de son, merci d’avance");
        Require(thanked.Sources.Select(s => s.Ticket.Id).SequenceEqual(["5701"]) && thanked.Steps[0].Label.Contains("« casque »", StringComparison.Ordinal),
            "Une demande encadrée de politesse cherche sa demande seule : " + Describe(thanked));

        // A message naming nothing: a request for a description, with the subjects the library knows best, and no search.
        foreach (var question in new[] { "ça ne marche pas", "j’ai un problème", "ça bug" })
        {
            var vague = await Ask(question);
            Console.WriteLine($"TRACE {question} : {Describe(vague)} · {string.Join(" | ", vague.Suggestions.Select(s => s.Label))}");
            Require(vague.Mode == "describe" && vague.Message == RelaisMessage.DescribeText && vague.Suggestions.Any(s => s.Label == "VPN · 6 tickets" && s.Question == "VPN" && !s.Advice),
                "« " + question + " » demande une description : " + Describe(vague));
            RequireNoSearch(vague, progress, question);
        }

        // Nothing close: the webcam is named only in a follow-up, so no ticket is cited or listed and a precision is asked.
        var webcam = await Ask("ma webcam ne marche plus", new() { Converse = Model([], "Vérifiez le câble.") });
        Console.WriteLine("TRACE ma webcam ne marche plus : " + Describe(webcam));
        Require(webcam.Mode == "empty" && webcam.Sources.Count == 0 && webcam.Similar.Count == 0
            && webcam.Message.StartsWith("Aucun ticket résolu ou clos des fiches conservées ne correspond à « webcam ». Précisez", StringComparison.Ordinal)
            && webcam.Steps.Any(s => s.Label.StartsWith("1 ticket écarté", StringComparison.Ordinal)), "Un ticket sans rapport visible ne doit pas être cité : " + Describe(webcam));
        Require(webcam.Suggestions.Single(s => s.Advice) is { Label: "Demander un conseil général", Question: "ma webcam ne marche plus" },
            "Le conseil général est proposé, jamais donné d’office : " + Describe(webcam));
        Require((await Ask("ma webcam ne marche plus")).Suggestions.All(s => !s.Advice), "Sans modèle, aucun conseil général n’est proposé.");

        // A question about the previous answer: the model answers from the thread, marked, without a new search.
        var exchange = new RelaisThread("", "problème de vpn", "2 solutions documentées, tirées de 3 tickets résolus.\n"
            + "1. « Le certificat VPN de l’utilisateur avait expiré : il a été renouvelé depuis la console de gestion, puis importé sur le poste. » (#5103)\n"
            + "2. « Réinstaller le client VPN depuis le portail logiciel, puis redémarrer le poste. » (#5101)", [], []);
        var thread = exchange.Text;
        foreach (var question in new[] { "explique l’étape 2", "c’est quoi un galet ?", "et si ça ne marche pas ?", "pourquoi ?" })
        {
            var told = new List<string>();
            var explained = await Ask(question, new(exchange) { Converse = Model(told, "Il faut supprimer le client VPN, puis l’installer de nouveau depuis le portail logiciel [S1].") }, "problème de vpn");
            Console.WriteLine($"TRACE {question} : {Describe(explained)}");
            using var request = JsonDocument.Parse(told.Single());
            Require(explained.Mode == "chat" && explained.Talk == RelaisMessage.Explain && explained.Mark == RelaisMessage.AdviceMark && !explained.Message.Contains("[S1]", StringComparison.Ordinal)
                && request.RootElement.GetProperty("demande").GetString() == RelaisMessage.Explain && request.RootElement.GetProperty("fil").GetString() == thread,
                "« " + question + " » se répond depuis le fil, marqué comme conseil du modèle : " + Describe(explained));
            RequireNoSearch(explained, progress, question);
        }
        var alone = await Ask("explique l’étape 2", new(exchange), "problème de vpn");
        Require(alone.Mode == "chat" && alone.Message == RelaisMessage.NoModelFollowUp && alone.Mark.Length == 0, "Sans modèle, la question sur la réponse le dit : " + Describe(alone));
        RequireNoSearch(alone, progress, "explique l’étape 2");
        // Another subject, or more results, is a search again.
        Require((await Ask("explique comment configurer Outlook", new(exchange), "problème de vpn")).Mode != "chat", "Un autre sujet relance une recherche.");
        var more = await Ask("autres solutions ?", new(exchange), "problème de vpn");
        Require(more.Mode == "sources" && more.Steps[0].Label.Contains("« vpn »", StringComparison.Ordinal), "« autres solutions » reprend la recherche précédente : " + Describe(more));
        // Previous questions hold no answer to explain: without the thread, the message is read alone.
        Require((await Ask("explique l’étape 2", null, "problème de vpn")).Mode != "chat", "Sans fil, aucune réponse précédente n’est à expliquer.");
        // A new request after an answer is searched, even when it starts like a question about the answer; one about the answer is not.
        foreach (var (message, kind) in new[]
        {
            ("comment faire pour réactiver un badge ?", RelaisMessage.Search), ("explique la procédure BitLocker", RelaisMessage.Search),
            ("où trouver le dossier partagé comptabilité ?", RelaisMessage.Search), ("c’est quoi un certificat ?", RelaisMessage.FollowUp),
            ("j’ai essayé, ça ne marche pas", RelaisMessage.FollowUp), ("ça n’a rien changé", RelaisMessage.FollowUp), ("pourquoi redémarrer ?", RelaisMessage.FollowUp)
        })
            Require(RelaisMessage.Read(message, thread).Kind == kind, $"« {message} » après une réponse : lu comme {RelaisMessage.Read(message, thread).Kind}, attendu {kind}.");
        // Live, a message that names nothing new stays with the agent, which keeps the conversation; a question about the answer does not.
        Require(RelaisMessage.Read("j’ai essayé, ça ne marche pas", thread, live: true).Kind == RelaisMessage.Search
            && RelaisMessage.Read("explique l’étape 2", thread, live: true).Kind == RelaisMessage.FollowUp, "Lecture d’un message en direct après une réponse.");
        // A reply names a ticket only under a number the thread shows as one: « étape 2 » shows no ticket 2.
        static string Output(string answer) => JsonSerializer.Serialize(new { answer, source = "", quote = "" });
        var steps = "Réponse : 1 solution documentée. Étape 2 : importer le certificat. (#5103)";
        Require(RelaisMessage.Reply(Output("Le ticket #2 décrit la même panne."), RelaisMessage.Explain, steps) is null
            && RelaisMessage.Reply(Output("Le ticket 2 décrit la même panne."), RelaisMessage.Explain, steps) is null
            && RelaisMessage.Reply(Output("À l’étape 2, importez le certificat, comme dans le ticket #5103."), RelaisMessage.Explain, steps) is not null,
            "Un numéro du fil qui n’est pas celui d’un ticket ne suffit pas.");

        // General advice, asked for after « aucune solution documentée »: marked, without any citation.
        var slow = await Ask("VPN lent", new() { Converse = Model([], "Vérifiez le Wi-Fi.") });
        Require(slow.Mode == "undocumented" && slow.Suggestions.Any(s => s.Advice && s.Question == "VPN lent" && s.Label == "Demander un conseil général"),
            "Le conseil général est proposé après « aucune solution documentée » : " + Describe(slow));
        var asked = new List<string>();
        var advice = await Ask("VPN lent", new(exchange, Advice: true) { Converse = Model(asked, "Testez le débit sans VPN [S1], puis comparez avec la connexion VPN active [C2].") });
        Console.WriteLine("TRACE conseil général : " + Describe(advice));
        using (var request = JsonDocument.Parse(asked.Single()))
            Require(advice.Mode == "chat" && advice.Talk == RelaisMessage.Advice && advice.Mark == RelaisMessage.AdviceMark
                && advice.Message == "Testez le débit sans VPN, puis comparez avec la connexion VPN active." && request.RootElement.GetProperty("demande").GetString() == RelaisMessage.Advice,
                "Le conseil général est marqué et sans citation : " + Describe(advice));
        RequireNoSearch(advice, progress, "conseil général");
        var noAdvice = await Ask("VPN lent", new(Advice: true));
        Require(noAdvice.Message == RelaisMessage.NoModelAdvice && noAdvice.Mark.Length == 0, "Sans modèle, le conseil général le dit : " + Describe(noAdvice));
        // For an audience limited to published solutions, general advice is not written at all.
        var limited = new List<string>();
        var published = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "VPN lent", "", null, default, publicOnly: true, talk: new(exchange, Advice: true) { Converse = Model(limited, "Vérifiez le Wi-Fi.") });
        Require(published.Talk != RelaisMessage.Advice && published.Mark.Length == 0 && limited.Count == 0, "Aucun conseil général pour cette audience : " + Describe(published));

        // How a message is read, phrase by phrase.
        foreach (var (message, kind, query) in new[]
        {
            ("Salut l’assistant", RelaisMessage.Social, ""), ("Bonjour à tous", RelaisMessage.Social, ""), ("Tu peux m’aider ?", RelaisMessage.Social, ""),
            ("Merci de redémarrer le serveur d’impression", RelaisMessage.Search, "Merci de redémarrer le serveur d’impression"),
            ("Bonjour, l’imprimante du 2e étage est bloquée, merci d’avance", RelaisMessage.Search, "l’imprimante du 2e étage est bloquée"),
            ("Lis le ticket #42", RelaisMessage.Search, "Lis le ticket #42"), ("La suite", RelaisMessage.Search, "La suite"), ("ça plante", RelaisMessage.Describe, "ça plante"),
            ("Bonjour, #42 ne s’ouvre plus, merci", RelaisMessage.Search, "#42 ne s’ouvre plus"), ("Salut ! Pourquoi le VPN coupe ?", RelaisMessage.Search, "Pourquoi le VPN coupe ?"),
            // Thanks for the answer, a problem that is over, is anyone there: courtesy too.
            ("merci pour ta réponse", RelaisMessage.Social, ""), ("Merci d’avoir répondu aussi vite !", RelaisMessage.Social, ""), ("merci, ça a marché", RelaisMessage.Social, ""),
            ("C’est réglé, merci", RelaisMessage.Social, ""), ("Bonjour, j’espère que vous allez bien", RelaisMessage.Social, ""), ("tu es là ?", RelaisMessage.Social, ""),
            ("comment tu t’appelles ?", RelaisMessage.Social, ""), ("c’est tout", RelaisMessage.Social, ""),
            // Denied, or a noun of the request, it is not.
            ("ça marche pas", RelaisMessage.Describe, "ça marche pas"), ("bon de commande refusé", RelaisMessage.Search, "bon de commande refusé"),
            ("merci pour ta réponse mais mon VPN ne marche toujours pas", RelaisMessage.Search, "mais mon VPN ne marche toujours pas"),
            // Politeness inside a request is not searched; the rest of the request stays whole.
            ("Pouvez-vous s’il vous plaît vérifier mon VPN ?", RelaisMessage.Search, "Pouvez-vous vérifier mon VPN ?"),
            ("mon VPN coupe, merci d’avance pour votre aide, c’est urgent", RelaisMessage.Search, "mon VPN coupe, c’est urgent"),
            ("le disque est à plus de 90 %", RelaisMessage.Search, "le disque est à plus de 90 %")
        })
        {
            var reading = RelaisMessage.Read(message);
            Require(reading.Kind == kind && reading.Query == query, $"« {message} » lu comme {reading.Kind} « {reading.Query} », attendu {kind} « {query} ».");
        }
        Require(RelaisMessage.Read("Salut, ça va ?").Courtesy == "wellbeing" && RelaisMessage.Read("Tu peux m’aider ?").Courtesy == "capabilities", "Nature de la politesse.");
        var polite = await Ask("Pouvez-vous s’il vous plaît vérifier mon VPN ?");
        Require(polite.Mode == "sources" && polite.Sources.Count > 0 && polite.Steps[0].Label.Contains("« vérifier VPN »", StringComparison.Ordinal), "La politesse ne cache pas le VPN : " + Describe(polite));
    }

    // A title that does not name the subject hides nothing: the solution, then the passage, that names it is the one cited.
    internal static async Task PassageAsync(string root)
    {
        const string first = "Le certificat machine expiré a été renouvelé, importé puis contrôlé.", second = "Le profil VPN a été recréé avec le nouveau certificat.";
        var opening = "Le certificat expiré a été remplacé. " + string.Concat(Enumerable.Repeat("Le poste a été redémarré et la session rouverte par le technicien. ", 16));
        const string closing = "Le client VPN a été réinstallé avec le certificat neuf.";
        var (store, installation) = await RelaisAssistantChecks.LibraryAsync(Path.Combine(root, "conversation-passage"),
            new("5801", "Accès distant impossible", "Accès distant", 90, "Connexion VPN refusée : certificat expiré.", first, SecondSolution: second),
            new("5802", "Accès distant refusé", "Accès distant", 91, "Connexion VPN refusée : certificat expiré.", opening + closing));
        var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "certificat vpn expiré", "", null, default);
        Console.WriteLine("TRACE certificat vpn expiré : " + Describe(answer));
        Require(answer.Mode == "sources" && answer.Sources.Any(s => s.Ticket.Id == "5801" && s.Excerpt == second),
            "La solution qui nomme le VPN est citée, même si une autre est mieux notée : " + Describe(answer));
        Require(answer.Sources.Any(s => s.Ticket.Id == "5802" && s.Excerpt.Contains("VPN", StringComparison.Ordinal)),
            "Le passage qui nomme le VPN est cité : " + Describe(answer));
    }

    // Words that most tickets of an installation repeat, such as a site name, are learnt from the data and never searched.
    internal static async Task CommonWordsAsync(string root)
    {
        string[] subjects = ["imprimante bloquée", "VPN coupé", "Outlook lent", "écran noir", "badge refusé", "téléphone muet"];
        var site = Enumerable.Range(0, 24).Select(i => new Fixture((6001 + i).ToString(), $"Agence Hélios : {subjects[i % 6]} ({i / 6 + 1})", "Agence", 100 + i,
            $"Agence Hélios, bâtiment B : {subjects[i % 6]} depuis ce matin.", $"Intervention {i + 1} : élément {subjects[i % 6].Split(' ')[0]} numéro {i + 1} remis en service.")).ToArray();
        var (store, installation) = await RelaisAssistantChecks.LibraryAsync(Path.Combine(root, "conversation-site"), site);
        var vocabulary = await store.RelaisVocabularyAsync(installation, default);
        var keys = TicketLibraryResolutionService.RelaisContentWords("Agence Hélios bâtiment");
        Require(keys.All(vocabulary.Common.Contains) && !vocabulary.Common.Contains("vpn") && !TicketLibraryResolutionService.RelaisContentWords("imprimante").Any(vocabulary.Common.Contains),
            "Les mots répétés par la plupart des tickets sont appris des données : " + string.Join(",", vocabulary.Common.Order()));
        foreach (var question in new[] { "Hélios", "agence Hélios, bâtiment B" })
        {
            var answer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, question, "", null, default);
            Require(answer.Mode == "describe" && answer.Examined == 0, "« " + question + " » ne nomme rien de distinctif : " + Describe(answer));
        }
        var printer = await TicketLibraryRelaisAssistant.AskAsync(store, installation, "imprimante Hélios", "", null, default);
        Require(printer.Mode == "sources" && printer.Steps[0].Label.Contains("« imprimante »", StringComparison.Ordinal), "Le nom du site n’est pas cherché : " + Describe(printer));
    }
}
