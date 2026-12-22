using System.Globalization;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>A subject that the application would study, and why, in one sentence that the page shows as it is.</summary>
internal sealed record StudyProposal(string Subject, string Reason, string Origin)
{
    /// <summary>The questions that gave it, once it is studied.</summary>
    internal IReadOnlyList<long> Questions { get; init; } = [];
}

/// <summary>Chooses what to study next when nobody asked: a card whose tickets changed, then what the assistant could not answer, then what comes back
/// most often in the titles of the solved tickets.</summary>
internal sealed class StudyTopics(StudyStore store)
{
    private const int Least = 3, Recent = 90, Again = 14, Longest = 90;
    /// <summary>Beyond this number of cards to read, the application stops writing more of them: nobody would read them.</summary>
    internal const int Waiting = 20;
    private const double Same = .5, Everywhere = .25;
    private readonly record struct Pair(string One, string Other);
    private (string Site, string Stamp, List<StudyProposal> Proposals)? _frequent;

    /// <summary>The next subject. Null when nothing is worth studying, or when too many cards wait to be read.</summary>
    internal async Task<StudyProposal?> NextAsync(string installation, CancellationToken ct)
    {
        var cards = await store.CardsAsync(installation, ct).ConfigureAwait(false);
        if (cards.Count(card => card.Status == StudyCardRow.Proposed) >= Waiting) return null;
        var topics = await store.TopicsAsync(installation, ct).ConfigureAwait(false);
        var limit = store.Now.AddDays(-Again);
        // Studied again without giving a card, it waits like the others: it would otherwise come back at once, for ever.
        foreach (var topic in topics.Where(topic => !topic.Refused && topic.Stage == StudyTopic.Done && topic.Outcome.Length == 0))
            if (cards.FirstOrDefault(card => card.TopicId == topic.Id) is { Status: StudyCardRow.Withdrawn, Reason: "changed" })
                return new(topic.Subject, "Des tickets de ce sujet ont changé depuis la dernière fiche.", StudyTopic.Changed);
        // A subject close to one that a person refused is refused too. The others wait until something new may have happened.
        var closed = topics.Where(topic => topic.Refused || topic.Stage != StudyTopic.Done || topic.At > limit || cards.Any(card => card.TopicId == topic.Id && card.Status is StudyCardRow.Kept or StudyCardRow.Proposed or StudyCardRow.Wrong))
            .Select(topic => WordRoots.In(topic.Subject)).ToList();
        bool Open(string subject) => WordRoots.In(subject) is { Count: > 0 } roots && !closed.Any(known => Alike(known, roots));
        return Unanswered(await store.UnansweredAsync(installation, ct).ConfigureAwait(false)).FirstOrDefault(item => Open(item.Subject))
            ?? (await FrequentAsync(installation, ct).ConfigureAwait(false)).FirstOrDefault(item => Open(item.Subject));
    }

    private static bool Alike(IReadOnlySet<string> one, IReadOnlySet<string> other) => one.Count(other.Contains) is > 0 and var shared && shared >= Same * Math.Min(one.Count, other.Count) + (Math.Min(one.Count, other.Count) > 1 ? .5 : 0);

    /// <summary>The questions left without a sure answer, those that say the same thing together, the most asked first.</summary>
    private static IEnumerable<StudyProposal> Unanswered(IReadOnlyList<(long Id, string Text)> questions)
    {
        var groups = new List<(string Text, HashSet<string> Roots, List<long> Ids)>();
        foreach (var (id, text) in questions)
        {
            var roots = WordRoots.In(text);
            if (roots.Count < 2) continue;
            var known = groups.FindIndex(group => Alike(group.Roots, roots));
            if (known < 0) groups.Add((text, roots, [id])); else groups[known].Ids.Add(id);
        }
        return groups.OrderByDescending(group => group.Ids.Count).Select(group => new StudyProposal(RelaisVectors.Cut(group.Text, Longest).Trim(),
            group.Ids.Count == 1 ? "Une question sur ce sujet est restée sans réponse sûre." : group.Ids.Count.ToString(CultureInfo.InvariantCulture) + " questions sur ce sujet sont restées sans réponse sûre.",
            StudyTopic.Unanswered) { Questions = group.Ids });
    }

    /// <summary>Two words that come back together in the titles name a trouble better than one. A word met in a quarter of the titles names nothing.</summary>
    private async Task<List<StudyProposal>> FrequentAsync(string installation, CancellationToken ct)
    {
        // Every title is read: once for each state of the library.
        var stamp = await store.StampAsync(installation, ct).ConfigureAwait(false);
        if (_frequent is { } known && known.Site == installation && known.Stamp == stamp) return known.Proposals;
        var tickets = await store.Library.RelaisBenchHistoryAsync(installation, ct).ConfigureAwait(false);
        var newest = tickets.Max(ticket => ticket.Date) ?? DateTimeOffset.MinValue;
        var titles = tickets.Select(ticket => (Title: RelaisBench.HistoryTitle(ticket.Title), ticket.Date)).Where(ticket => ticket.Title.Length > 0 && RelaisBench.Mask(ticket.Title) == ticket.Title)
            .Select(ticket => (ticket.Title, ticket.Date, Words: Words(ticket.Title))).ToList();
        var tellers = titles.SelectMany(ticket => ticket.Words.Select(word => word.Root).Distinct()).CountBy(root => root).ToDictionary();
        var pairs = new Dictionary<Pair, (int Times, int Lately, string Label)>();
        foreach (var (title, date, words) in titles)
        {
            ct.ThrowIfCancellationRequested();
            var kept = words.Where(word => tellers[word.Root] >= Least && (titles.Count < 40 || tellers[word.Root] <= Everywhere * titles.Count)).DistinctBy(word => word.Root).ToList();
            for (var i = 0; i < kept.Count; i++)
                for (var j = i + 1; j < kept.Count; j++)
                {
                    var pair = string.CompareOrdinal(kept[i].Root, kept[j].Root) < 0 ? new Pair(kept[i].Root, kept[j].Root) : new Pair(kept[j].Root, kept[i].Root);
                    // The shortest way in which a title says both: a name or a place written after them stays out.
                    var label = title[kept[i].Start..kept[j].End];
                    var before = pairs.GetValueOrDefault(pair);
                    pairs[pair] = (before.Times + 1, before.Lately + (date > newest.AddDays(-Recent) ? 1 : 0), before.Label is { } said && said.Length <= label.Length ? said : label);
                }
        }
        var proposals = pairs.Values.Where(pair => pair.Times >= Least).OrderByDescending(pair => pair.Times + 2 * pair.Lately).ThenBy(pair => pair.Label, StringComparer.Ordinal).Take(200)
            .Select(pair => new StudyProposal(char.ToUpper(pair.Label[0], CultureInfo.InvariantCulture) + pair.Label[1..], pair.Times.ToString(CultureInfo.InvariantCulture) + " tickets résolus parlent de ce sujet"
                + (pair.Lately > 0 ? ", dont " + pair.Lately.ToString(CultureInfo.InvariantCulture) + " sur les trois derniers mois." : "."), StudyTopic.Library)).ToList();
        _frequent = (installation, stamp, proposals);
        return proposals;
    }

    // Words that every title of a helpdesk uses, whatever its subject.
    private static readonly HashSet<string> Common = WordRoots.In("problème erreur panne demande incident urgent souci aide impossible ticket nouveau nouvelle accès utilisateur poste depuis plus marche fonctionne");
    private static List<(string Root, int Start, int End)> Words(string title) => System.Text.RegularExpressions.Regex.Matches(title, @"[\p{L}\p{N}]+").Where(match => match.Length >= 3 && !match.Value.Any(char.IsDigit))
        .Select(match => (Root: WordRoots.In(match.Value).FirstOrDefault() ?? "", match.Index, match.Index + match.Length)).Where(word => word.Root.Length > 0 && !Common.Contains(word.Root)).ToList();
}
