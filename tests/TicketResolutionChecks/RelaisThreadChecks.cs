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
        return Task.CompletedTask;
    }
}
