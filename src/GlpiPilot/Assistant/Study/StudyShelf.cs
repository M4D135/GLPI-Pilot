using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>Gives the assistant the card that speaks of a message, when a person has read it.</summary>
internal static class StudyShelf
{
    private const int Least = 2;

    /// <summary>The one card that concerns this question, as a note of the service. Null for a requester: a card is made of tickets.</summary>
    internal static async Task<Guide?> AboutAsync(StudyStore store, LibraryQuestion question, Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? rank, CancellationToken ct)
    {
        if (question.PublishedOnly) return null;
        var close = (await store.ServedAsync(question.Installation, ct).ConfigureAwait(false)).Where(row => !question.Tried.Contains(StudyCard.Prefix + row.Id) && question.Offered.FirstOrDefault() != StudyCard.Prefix + row.Id)
            .Select(row => (Row: row, Shared: Shared(row.Card, question.Searched))).Where(item => item.Shared > 0).OrderByDescending(item => item.Shared).Take(3).Select(item => item.Row).ToList();
        foreach (var row in close)
            if (await ConcernsAsync(row.Card, question, rank, ct).ConfigureAwait(false)) return row.Card.Serve(row.Id, row.Reviewed);
        return null;
    }

    /// <summary>The words that the message shares with the subject and the signs of a card. None when it says nothing of the subject itself.</summary>
    internal static int Shared(StudyCard card, string message)
    {
        var said = WordRoots.In(message);
        var subject = WordRoots.In(card.Subject);
        var shared = subject.Concat(card.Signs.SelectMany(sign => WordRoots.In(sign.Text))).Distinct().Count(said.Contains);
        return subject.Any(said.Contains) && shared >= Least ? shared : 0;
    }

    /// <summary>Common words propose a card; the reranker, where there is one, says whether it is about this problem.</summary>
    internal static async Task<bool> ConcernsAsync(StudyCard card, LibraryQuestion question, Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? rank, CancellationToken ct)
    {
        if (Shared(card, question.Searched) == 0) return false;
        if (rank is null) return true;
        var passage = card.Subject + "\n" + string.Join('\n', card.Signs.Concat(card.Gestures).Select(line => line.Text));
        try { return await rank(question.Searched, [RelaisVectors.Cut(passage, 1000)], ct).ConfigureAwait(false) is not [var score] || score >= AssistantAnswer.Sure; }
        catch (Exception) when (!ct.IsCancellationRequested) { return true; }
    }
}
