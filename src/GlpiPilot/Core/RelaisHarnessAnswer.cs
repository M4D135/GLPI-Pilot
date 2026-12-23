using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>What the application says around an answer of the component, and its answer as the page shows those of the kept tickets.</summary>
internal static class RelaisHarnessAnswer
{
    internal const string Unsourced = "Réponse préparée avec OpenCode, sans source citée : à vérifier avant de l’appliquer.";
    internal const string Remembered = "Réponse préparée avec OpenCode, sans source citée : il a relu ce que vous avez demandé de retenir. À vérifier avant de l’appliquer.";
    internal const string CountOnly = "Seul le nombre de tickets vient d’un compte. Le reste de la réponse préparée avec OpenCode est sans ticket cité : à vérifier avant de l’appliquer.";
    internal const string Proofread = "Texte écrit par le modèle, sans source. Relisez-le avant de l’utiliser.";
    internal const string Claimed = "Une phrase qui annonçait une action a été retirée : OpenCode n’envoie, ne modifie et n’enregistre rien lui-même.";
    internal const string Suspended = "OpenCode est suspendu après plusieurs échecs : le parcours habituel répond. Réactivez-le dans Réglages › Assistant.";
    private const int OthersShown = 3;

    internal static string Failed(string stop) => "OpenCode n’a pas abouti (" + RelaisHarnessStop.Told(stop) + "). La recherche conserve les résultats vérifiables sans relancer le modèle en dehors d’OpenCode.";

    /// <summary>What the person must know before relying on an answer: nothing when tickets it cites back it, or when it says no more than a
    /// count.</summary>
    internal static string Mark(RelaisToolbox tools, int cited, RelaisHarnessResult result)
    {
        if (tools.FreeText && cited == 0) return Proofread;
        if (RelaisChatPolicy.StrictEvidence) return result.Claimed ? Claimed : "";
        var rests = cited > 0 || tools.Counted && OnlyCounts(result.Text, tools.Counts) ? "" : tools.Recalled.Any(item => item.Asked) ? Remembered : tools.Counted ? CountOnly : Unsourced;
        return string.Join(' ', new[] { rests, result.Claimed ? Claimed : "" }.Where(part => part.Length > 0));
    }

    // A follow-up to a search announcement must deliver a source, a verified count or an actual remembered statement.
    internal static bool HasSearchResult(string answer, int cited, RelaisToolbox tools) => cited > 0
        || tools.Counted && OnlyCounts(answer, tools.Counts)
        || tools.Recalled.Any(item => item.Asked && string.Equals(answer, item.Text, StringComparison.Ordinal));

    // Every sentence tells a number of tickets that was given, and no other number.
    private static bool OnlyCounts(string text, IReadOnlyList<string> counts)
    {
        var given = counts.SelectMany(count => Regex.Matches(count, @"\d+", RegexOptions.CultureInvariant)).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        for (int at = 0, end; at < text.Length; at = end)
        {
            end = RelaisHarnessClaims.SentenceEnd(text, at);
            var sentence = text[at..end];
            if (!Regex.IsMatch(sentence, @"\p{L}", RegexOptions.CultureInvariant)) continue;
            var numbers = Regex.Matches(sentence, @"\d+", RegexOptions.CultureInvariant).Select(m => m.Value).ToList();
            bool none = given.Contains("0") && Regex.IsMatch(sentence, @"\b(?:aucune?|pas\s+de)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            if (numbers.Count == 0 && !none || numbers.Any(n => !given.Contains(n)) || sentence.Length > 300 || !Regex.IsMatch(sentence, @"\b(?:tickets?|fiches?|demandes?|incidents?|total)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>The tickets of this installation that the previous answer rests on.</summary>
    internal static List<string> Cited(RelaisThread? thread, string installation)
    {
        if (thread is null || installation.Length == 0) return [];
        var prefix = ObjectIdentity.InstallationKey(installation) + ":ticket:";
        return (thread?.Cited ?? []).Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).Select(key => key[prefix.Length..]).Where(id => id.Length is > 0 and <= 20 && id.All(char.IsAsciiDigit)).Distinct().ToList();
    }

    /// <summary>The previous answer as the model reads it again: the numbers of its sources mean nothing without their cards.</summary>
    internal static string Previous(string answer, IEnumerable<string> tickets)
    {
        var text = Regex.Replace(answer, @"\s*\[\d{1,2}\]", "", RegexOptions.CultureInvariant).Trim();
        var cited = string.Join(", ", tickets.Where(id => id.Length > 0).Distinct().Take(6));
        return cited.Length > 0 ? text + " (tickets cités : " + cited + ")" : text;
    }

    /// <summary>The tickets shown that the answer cites, in the order of its text, then the others.</summary>
    internal sealed record Source(RelaisToolTicket? Ticket = null, RelaisDocumentSource? Document = null, RelaisConversationSource? Conversation = null, RelaisHelpSource? Help = null);

    internal static (string Text, List<Source> Cited, List<RelaisToolTicket> Others) Sourced(RelaisHarnessResult result, RelaisToolbox tools,
        string question = "", RelaisThread? thread = null, RelaisRecall? recall = null)
    {
        IReadOnlyCollection<string> allowed = tools.SourceIds;
        // A symptom found in an active ticket cannot displace the evidence of a documented fix.
        var nearby = tools.Tickets.Where(ticket => ticket.Observation is null).ToList();
        if (RelaisChatPolicy.StrictEvidence && question.Length > 0 && nearby.Count > 0)
        {
            var tickets = nearby;
            var attribution = RelaisAttribution.Choose(RelaisAttribution.ForThread(question, thread), thread?.Cited ?? [],
                tickets.Select(t => new RelaisAttributionItem(TicketLibraryRules.Key(new(t.Id, t.Url)), t.Id, t.Title,
                    t.Exchanges.Count == 0 ? t.Problem : t.Problem + "\n" + string.Join("\n", t.Exchanges),
                    t.IndexOnly ? "" : t.Solution)).ToList(), recall);
            if (thread is { Cited.Count: > 0 } && RelaisAttribution.ReferencedIds(question).Count == 0 &&
                Regex.IsMatch(question, @"\b(?:lis|relis|ouvre|affiche|consulte)-le\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
            {
                var mentioned = Enumerable.Range(0, tickets.Count).Where(i =>
                    !tickets[i].IndexOnly && thread.Cited.Contains(TicketLibraryRules.Key(new(tickets[i].Id, tickets[i].Url)))).ToList();
                attribution = new(mentioned, mentioned, true, "", false);
            }
            nearby = attribution.Nearby.Select(index => tickets[index]).ToList();
            if (nearby.Count == 0 && thread is { Cited.Count: > 0 } &&
                Regex.IsMatch(question, @"\b(?:le détail|les détails|plus de détails|précisez|développez)\s*[?!.]*\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
            {
                nearby = tickets.Where(t => !t.IndexOnly && thread.Cited.Contains(TicketLibraryRules.Key(new(t.Id, t.Url)))).ToList();
            }
            if (attribution.Exclusive && attribution.Evidence.Count == 0
                && attribution.Unconfirmed == "Je ne dispose pas de passage vérifié pour le dossier indiqué."
                && !RelaisAdministrativeClosure.RequestsProcedure(question))
            {
                // An open request about a read ticket whose Solution is empty can cite its non-private
                // timeline exchanges as observations (verifiedSolution remains false).
                var observed = attribution.Nearby.Where(index => !tickets[index].IndexOnly && tickets[index].Exchanges.Count > 0).ToList();
                if (observed.Count > 0) attribution = attribution with { Evidence = observed, Unconfirmed = "" };
            }
            if (attribution.Unconfirmed.Length > 0) return (attribution.Unconfirmed, [], nearby.Take(OthersShown).ToList());
            var evidence = attribution.Evidence.Select(index => tickets[index].Id).ToHashSet(StringComparer.Ordinal);
            allowed = allowed.Where(id => evidence.Contains(id) || !attribution.Exclusive && !char.IsDigit(id[0])).ToList();
        }
        var (text, ids) = RelaisHarnessText.Numbered(result.Text, allowed);
        var sources = ids.Select(id => id.StartsWith('A') ? new Source(Help: tools.Help.Single(help => help.Id == id).Source)
            : id.StartsWith('C') ? new Source(Conversation: tools.Conversations.Single(conversation => conversation.Id == id).Source)
            : id.StartsWith('D') ? new Source(Document: tools.Documents.Single(document => document.Id == id).Source)
            : new Source(Ticket: tools.Tickets.Single(ticket => ticket.Id == id))).ToList();
        if (RelaisChatPolicy.StrictEvidence)
        {
            var excerpts = sources.Select(source => source.Help?.EvidenceText ?? source.Conversation?.EvidenceText ?? source.Document?.Excerpt ?? source.Ticket!.Solution).ToList();
            for (var index = 0; index < excerpts.Count; index++)
            {
                if (excerpts[index].Length > 0 || sources[index].Ticket is not { } ticket) continue;
                // When Solution is empty, prefer the non-private follow-up/exchange cited or most recent,
                // rather than a truncated Description, while never promoting it to a verified solution.
                var exchange = ticket.Exchanges
                    .Select(e => e.StartsWith('[') && e.IndexOf(']') is > 1 and < 60 and var end ? e[(end + 1)..].Trim() : e.Trim())
                    .Where(e => e.Length > 0)
                    .OrderByDescending(e => text.Contains(e, StringComparison.OrdinalIgnoreCase) ? 2
                        : TicketLibraryResolutionService.RelaisContentWords(e).Intersect(TicketLibraryResolutionService.RelaisContentWords(text), StringComparer.Ordinal).Count())
                    .FirstOrDefault();
                excerpts[index] = exchange is { Length: > 0 } ? exchange : ticket.Attempt.Length > 0 ? ticket.Attempt : ticket.Problem;
            }
            if (sources.Count == 0)
                text = tools.Counted && CountAnswers(question, thread) ? string.Join('\n', tools.Counts) : tools.FreeText && text.Length > 0 ? text : RelaisChatPolicy.Unknown;
            else if (!RelaisEvidenceGate.Accept(text, excerpts))
            {
                var matched = RelaisEvidenceGate.MatchingReferences(text, excerpts);
                if (matched.Count > 0)
                {
                    sources = matched.Select(number => sources[number - 1]).ToList();
                    excerpts = matched.Select(number => excerpts[number - 1]).ToList();
                }
                text = "Voici les passages vérifiés des sources trouvées.\n\n" + string.Join("\n\n", excerpts.Select((excerpt, index) => "« " + Regex.Replace(excerpt, @"\[(\d{1,2})\]", "($1)", RegexOptions.CultureInvariant) + " » [" + (index + 1) + "]"));
            }
        }
        return (text, sources, RelaisChatPolicy.StrictEvidence && sources.Count > 0 ? [] : nearby.Where(t => !ids.Contains(t.Id)).Take(OthersShown).ToList());
    }

    // A real count of tickets can still be irrelevant evidence for a request about a fix or an elapsed time.
    private static bool CountAnswers(string question, RelaisThread? thread)
    {
        if (question.Length == 0) return true;
        var text = TicketLibraryResolutionService.RelaisNormalize(question);
        const string quantity = @"\b(?:combien|nombre|compt(?:e|er|ez|age)|decompte|denombre\w*|tot(?:al|aux)|repartition|volume|proportion|statistiques?)\b";
        const string ticket = @"(?:tickets?|incidents?|dossiers?|demandes?|signalements?)\b";
        const string qualifiers = @"(?:[\s'’\-]+(?:de|des|d|les|le|du|la|mes|nos|tous|toutes|nombre|total|nouveaux|nouvelles|anciens|anciennes))*[\s'’\-]+";
        if (Regex.IsMatch(text, quantity + qualifiers + ticket, RegexOptions.CultureInvariant) ||
            Regex.IsMatch(text, @"\bcombien\s*(?:[?!.]|$|(?:sont les (?:miens|notres)|y en a|en avons|en avez)\b)", RegexOptions.CultureInvariant)) return true;
        const string filter = @"^et (?:pour |par |ce |cette |le |la |les |en )*(?:actifs?|ouverts?|fermes?|clos|resolus?|attente|priorit\w*|statuts?|categories?|mois|semaine|annee|miens)\b";
        return thread is not null && Regex.IsMatch(text, filter, RegexOptions.CultureInvariant) && CountAnswers(thread.Question, null);
    }

    internal static RelaisLocalAnswer Local(RelaisHarnessResult result, RelaisToolbox tools, string question, RelaisThread? thread, IReadOnlyList<RelaisLocalStep> steps, RelaisRecall? recall = null)
    {
        static TicketReference Of(RelaisToolTicket ticket) => new(ticket.Id, ticket.Url);
        var (text, cited, others) = Sourced(result, tools, question, thread, recall);
        // The passage of the library, whose content was checked again just before. A ticket without a solution shows its problem.
        var sources = new List<RelaisSolutionSource>();
        var points = new List<RelaisLocalPoint>();
        foreach (var piece in cited)
        {
            if (piece.Conversation is { } conversation)
            {
                points.Add(new(conversation.Key, "", []) { Conversation = conversation });
                continue;
            }
            if (piece.Document is { } document)
            {
                points.Add(new(document.Key, "", []) { Document = document });
                continue;
            }
            var ticket = piece.Ticket!;
            var source = ticket.Source is { } held ? held with { Group = points.Count }
                : new RelaisSolutionSource(TicketLibraryRules.Key(Of(ticket)), Of(ticket), ticket.Title, "Description", ticket.Date, "", ticket.Hash,
                    RelaisTools.Short(ticket.Problem.Length > 0 ? ticket.Problem : "Aucun texte écrit.", 800)) { SolvedAt = ticket.Date, Group = points.Count };
            sources.Add(source);
            points.Add(new(source.Key, "", []));
        }
        var answer = new RelaisLocalAnswer(cited.Count > 0 ? "written" : "advice", text, sources)
        {
            Points = points, Unverified = RelaisChatPolicy.StrictEvidence ? [] : result.Unverified, Mark = Mark(tools, cited.Count, result), Steps = steps,
            Similar = others.Select(t => new RelaisTicketMention(TicketLibraryRules.Key(Of(t)), Of(t), t.Title, t.Date)).ToList(), SimilarCount = others.Count,
            Thread = RelaisThread.After(thread, question, question, text, points.Select(point => point.SourceKey))
        };
        return tools.Counted ? answer : TicketLibraryRelaisAssistant.WithActiveLeads(answer,
            tools.Tickets.Select(t => t.Observation).OfType<RelaisTicketMention>().ToList());
    }
}
