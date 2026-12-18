using GlpiPilot.Core;

// What « ça n'a pas suffi » goes back to when the history holds the same conversation as the page. Every ticket is invented.
internal static class RelaisThreadChecks
{
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

    internal static Task Run()
    {
        const string question = "Le scanner Tessel renvoie l’erreur T-19, que faire ?", answer = "Remplacez le câble du scanner [1].";
        const string told = "0123456789abcdef01234567:ticket:38", other = "0123456789abcdef01234567:ticket:41";
        static RelaisConversationSource Event(string role, string text) =>
            new(RelaisConversationSource.Prefix + role + text.Length, "conversation-fictive", "Scanner", role, DateTimeOffset.UnixEpoch, text, "1", "00");
        // The archive keeps the text with its cards, the page without the numbers of its sources.
        var archived = Event("assistant", answer + "\n\nTicket #38 · Scanner en panne · extrait affiché :\nRemplacement du câble du scanner.");
        static RelaisThread History(params RelaisConversationSource[] events) =>
            new("Scanner", events[0].Text, events.Length > 1 ? events[1].Text : "", [], []) { Root = events[0].Text, ConversationSources = events };
        var sent = new RelaisThread("scanner tessel", question, RelaisThread.Kept(answer), [told], [told, other]) { Root = question, Shown = [told] };

        var resumed = RelaisThread.Resumed(sent, History(Event("user", question), archived));
        Require(resumed.Root == question && resumed.Said.SequenceEqual([told, other]) && resumed.Cited.SequenceEqual([told]) && resumed.Answer == sent.Answer && resumed.ConversationSources.Count == 2,
            "le fil de la page garde l’incident et les fiches proposées, avec la provenance de l’historique");
        var again = sent with { Question = "Ça n’a pas suffi.", Answer = "" };
        Require(RelaisThread.Resumed(again, History(Event("user", question), archived, Event("user", "Ça n’a pas suffi."))).Root == question,
            "une seconde relance garde l’incident de départ");
        var plain = History(Event("user", question), archived);
        Require(RelaisThread.Resumed(null, plain) == plain && RelaisThread.Resumed(sent with { Question = "" }, plain) == plain,
            "une conversation rouverte reprend ce que l’historique a conservé");
        // An exchange is tied to the last messages only: the journal reaches the others through them, for the rights as for an erasure.
        var (first, then, reply) = (Event("user", question), Event("user", "Ça n’a pas suffi."), Event("assistant", "Rebranchez le câble du scanner [1]."));
        var chained = History(first, archived, then, reply) with { Followed = new HashSet<string>([first.Key, archived.Key], StringComparer.Ordinal) };
        Require(chained.ConversationHeads.Select(message => message.Key).SequenceEqual([then.Key, reply.Key]) && plain.ConversationHeads.Count() == 2,
            "le nouvel échange suit les derniers messages");
        Require(RelaisThread.Resumed(again, chained) is { ConversationSources.Count: 4 } going && going.Answer == "" && going.ConversationHeads.Select(message => message.Key).SequenceEqual([then.Key, reply.Key]),
            "le fil de la page garde les liens de l’historique");
        // Something was kept back: the page brings back only what the history still holds.
        var elsewhere = History(Event("user", "Une autre question"), Event("assistant", "Une autre réponse")) with { Withheld = true };
        Require(RelaisThread.Resumed(sent, elsewhere) == elsewhere, "un échange effacé de l’historique ne revient pas par la page");
        Require(RelaisThread.Resumed(sent, plain with { Withheld = true }).Root == question, "un échange encore conservé reste celui de la page");
        Require(RelaisThread.Resumed(sent, History(Event("user", question), Event("assistant", "Réponse corrigée")) with { Withheld = true }).Answer == "Réponse corrigée",
            "une réponse effacée n’est pas rappelée");
        Ties();
        return Task.CompletedTask;
    }

    // The journal gives a question and its answer the same sources: tied to the last answer, an exchange is tied to all that it follows from.
    private static void Ties()
    {
        static string Key(char exchange, string role) => RelaisConversationSource.Prefix + "glpi:" + new string(exchange, 64) + ":" + role;
        static RelaisConversationSource Kept(char exchange, string role) =>
            new(Key(exchange, role), "conversation-fictive", "Scanner", role, DateTimeOffset.UnixEpoch, role == "user" ? "Question" : "Réponse", "1", "00");
        var window = new RelaisThread("Scanner", "Question", "Réponse", [], [])
        {
            Root = "Question", Exchanges = 3, Followed = new HashSet<string>([Key('a', "assistant"), Key('b', "assistant")], StringComparer.Ordinal),
            ConversationSources = [Kept('b', "user"), Kept('b', "assistant"), Kept('c', "user"), Kept('c', "assistant")]
        };
        Require(window.ConversationHeads.Select(message => message.Key).SequenceEqual([Key('c', "assistant")]), "le nouvel échange suit la dernière réponse, et elle seule");
        Require(window.Carries(Key('a', "user")) && window.Carries(Key('b', "user")) && window.Carries(Key('c', "user")) && !window.Carries(Key('c', "assistant")) &&
            !window.Carries(Key('d', "user")) && !window.Carries(Key('d', "assistant")), "la dernière réponse porte toute la suite, et rien d’une autre conversation");
        // A recalled passage that the last answer carries is not tied a second time; one of another conversation is, by its answer.
        Require(RelaisConversationSource.Ties([Key('a', "user"), Key('a', "assistant"), Key('c', "user"), Key('c', "assistant"), Key('d', "user"), Key('d', "assistant"), Key('e', "user"), "fiche"], window)
            .SetEquals([Key('c', "assistant"), Key('d', "assistant"), Key('e', "user"), "fiche"]), "chaque message n’est relié qu’une fois");
        Require(RelaisConversationSource.Ties([Key('d', "user"), Key('d', "assistant")], null).SetEquals([Key('d', "assistant")]), "un passage rappelé hors d’un fil est relié par sa réponse");
        // A correction adds a question that has no answer: nothing else carries it.
        Require((window with { ConversationSources = [.. window.ConversationSources, Kept('e', "user")] }).ConversationHeads.Select(message => message.Key)
            .SequenceEqual([Key('c', "assistant"), Key('e', "user")]), "une correction sans réponse reste reliée");
        var page = new RelaisThread("scanner tessel", "Question", "Réponse", [], []) { Root = "Question" };
        Require(RelaisThread.Resumed(page, window) is { Exchanges: 3, Subject: "scanner tessel" }, "le fil de la page garde le nombre d’échanges de l’historique");
    }
}
