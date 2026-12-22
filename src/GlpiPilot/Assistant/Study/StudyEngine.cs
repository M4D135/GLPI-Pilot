using GlpiPilot.Core;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Assistant;

/// <summary>What the study is doing, for the person who looks at it.</summary>
internal sealed record StudyStep(StudyTopic Topic, string Stage, int Done, int Total)
{
    internal const string Search = "search", Read = "read", Card = "card", Exam = "exam", Finished = "finished";
}

/// <summary>Studies one subject, one short step at a time: find its tickets, read each of them, write the card, then answer the same questions without it
/// and with it. Each step writes what it did before it returns, so that stopping it loses at most the step in progress.</summary>
internal sealed class StudyEngine(StudyStore store, Func<AssistantTools> tools)
{
    private const int Questions = 20;
    private const string Depth = "balanced";
    private (string Site, RelaisExamLibrary Library)? _paper;

    private readonly StudyTopics _topics = new(store);

    /// <summary>What the application would study next, and why.</summary>
    internal Task<StudyProposal?> NextAsync(string installation, CancellationToken ct) => _topics.NextAsync(installation, ct);

    /// <summary>A person asks for a study: of their subject, else of the one in progress, else of the one that the application would choose. Null when there is none.</summary>
    internal async Task<StudyTopic?> AskAsync(string installation, string subject, CancellationToken ct)
    {
        if (subject.Length > 0)
        {
            if (WordRoots.In(subject).Count == 0) throw new InvalidDataException("Dites le sujet en quelques mots, par exemple « imprimante bloquée ».");
            if (RelaisBench.Mask(subject) != subject || RelaisMemorySecrets.Found(subject) is not null) throw new InvalidDataException("Donnez le sujet sans adresse, numéro de téléphone ni mot de passe.");
            return await store.OpenAsync(installation, subject, "Demandé par une personne du service.", StudyTopic.Person, ct).ConfigureAwait(false);
        }
        if (await store.CurrentAsync(installation, false, ct).ConfigureAwait(false) is { } begun)
        {
            await store.ForAPersonAsync(begun, ct).ConfigureAwait(false);
            return begun;
        }
        return await ChooseAsync(installation, StudyTopic.Person, ct).ConfigureAwait(false);
    }

    private async Task<StudyTopic?> ChooseAsync(string installation, string? origin, CancellationToken ct)
    {
        if (await _topics.NextAsync(installation, ct).ConfigureAwait(false) is not { } next) return null;
        var topic = await store.OpenAsync(installation, next.Subject, next.Reason, origin ?? next.Origin, ct).ConfigureAwait(false);
        if (next.Questions.Count > 0) await store.ForgetAsync(next.Questions, ct).ConfigureAwait(false);
        return topic;
    }

    /// <summary>One step of a study: of what a person asked for only, or of anything worth it. Null when there is nothing left to do.</summary>
    internal async Task<StudyStep?> StepAsync(string installation, bool asked, Action<StudyStep>? starts, CancellationToken ct)
    {
        var current = await store.CurrentAsync(installation, asked, ct).ConfigureAwait(false) ?? (asked ? null : await ChooseAsync(installation, null, ct).ConfigureAwait(false));
        if (current is null) return null;
        try { return await StepAsync(current, starts, ct).ConfigureAwait(false); }
        catch (Exception error) when (error is not (OperationCanceledException or SqliteException))
        {
            // Tried again, it would fail in the same way and keep every other subject waiting. A busy database is another matter: it passes.
            await store.FinishAsync(current, StudyTopic.Failed, ct).ConfigureAwait(false);
            _paper = null;
            return new(current, StudyStep.Finished, 0, 0);
        }
    }

    private async Task<StudyStep> StepAsync(StudyTopic topic, Action<StudyStep>? starts, CancellationToken ct)
    {
        StudyStep Told(string stage, int done = 0, int total = 0) { var step = new StudyStep(topic, stage, done, total); starts?.Invoke(step); return step; }
        switch (topic.Stage)
        {
            case StudyTopic.Waiting:
                _paper = null;
                var searching = Told(StudyStep.Search);
                await store.GatheredAsync(topic, await GatherAsync(topic, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                return searching;
            case StudyTopic.Reading:
                var notes = await store.NotesAsync(topic, ct).ConfigureAwait(false);
                var unread = notes.FindIndex(note => note.Note is null);
                if (unread < 0) { var writing = Told(StudyStep.Card, notes.Count, notes.Count); await WriteAsync(topic, notes!, ct).ConfigureAwait(false); return writing; }
                var reading = Told(StudyStep.Read, notes.Count(note => note.Note is not null) + 1, notes.Count);
                await ReadAsync(topic, notes[unread].Key, ct).ConfigureAwait(false);
                return reading;
            default:
                var questions = await store.QuestionsAsync(topic, ct).ConfigureAwait(false);
                var open = questions.FindIndex(question => question.Alone is null);
                if (open < 0) { await store.FinishAsync(topic, "", ct).ConfigureAwait(false); _paper = null; return Told(StudyStep.Finished, questions.Count, questions.Count); }
                var examining = Told(StudyStep.Exam, questions.Count(question => question.Alone is not null) + 1, questions.Count);
                await ExamineAsync(topic, questions[open].Key, ct).ConfigureAwait(false);
                return examining;
        }
    }

    // ── The tickets of the subject ───────────────────────────────────────────

    private async Task<List<SolvedCase>> GatherAsync(StudyTopic topic, CancellationToken ct)
    {
        var found = await LibraryInquiry.SearchAsync(store.Library, new(topic.Installation, topic.Subject, Access.Technician), tools() with { Sheets = [] }, ct).ConfigureAwait(false);
        var subject = WordRoots.In(topic.Subject);
        // More than half of a short subject; three words of a long one, which is often the whole question of a person.
        var least = Math.Min(3, subject.Count / 2 + 1);
        bool Speaks(SolvedCase ticket) => WordRoots.In(ticket.Title + "\n" + ticket.Document.Seed.Category + "\n" + ticket.Problem) is var said && subject.Count(said.Contains) >= least;
        // The reranker has read the first remedies. The others, and all of them without it, are judged by the words of their problem.
        return found.Remedies.SelectMany(remedy => remedy.Also.Prepend(remedy.Case).Where(ticket => remedy.Score is { } score ? score >= AssistantAnswer.Close && (ReferenceEquals(ticket, remedy.Case) || Speaks(ticket)) : Speaks(ticket)))
            .Where(ticket => StudySentences.Of(ticket).Count > 0).DistinctBy(ticket => ticket.Key).ToList();
    }

    private async Task<SolvedCase?> OpenAsync(string installation, string key, CancellationToken ct)
    {
        var closures = await store.Library.RelaisClosuresAsync(installation, ct).ConfigureAwait(false);
        var read = await store.Library.RelaisTicketsAsync(installation, [key], ct).ConfigureAwait(false);
        return read is [var (document, solutions)] ? LibraryInquiry.Read(document, solutions, closures) : null;
    }

    private async Task ReadAsync(StudyTopic topic, string key, CancellationToken ct)
    {
        // A ticket erased or reopened since it was found leaves the study.
        var ticket = await OpenAsync(topic.Installation, key, ct).ConfigureAwait(false);
        var sentences = ticket is null ? [] : StudySentences.Of(ticket).Take(StudySentences.Most).ToArray();
        var note = sentences.Length == 0 ? null : await StudyReader.ReadAsync(ticket!, sentences, tools().Write, ct).ConfigureAwait(false);
        await store.NotedAsync(topic, key, ticket?.Document.ContentHash ?? "", note, ct).ConfigureAwait(false);
    }

    private async Task WriteAsync(StudyTopic topic, List<(string Key, string Hash, StudyNote Note)> notes, CancellationToken ct)
    {
        var useful = notes.Where(note => note.Note.Gestures.Count + note.Note.Signs.Count + note.Note.Causes.Count + note.Note.Controls.Count > 0).ToList();
        if (StudyCard.Assemble(topic.Subject, useful.Select(note => note.Note).ToList()) is not { } card)
        {
            await store.FinishAsync(topic, StudyTopic.Few, ct).ConfigureAwait(false);
            return;
        }
        var paper = await PaperAsync(topic.Installation, ct).ConfigureAwait(false);
        var questions = new List<string>();
        foreach (var note in notes.OrderByDescending(note => long.TryParse(note.Note.Ticket, out var number) ? number : 0))
        {
            if (questions.Count == Questions) break;
            // Where no earlier ticket was settled the same way, there is nothing to find again.
            if (await CaseAsync(paper, note.Key, ct).ConfigureAwait(false) is { Known: true }) questions.Add(note.Key);
        }
        await store.ProposeAsync(topic, card, useful.Select(note => (note.Key, note.Hash)).ToList(), questions, ct).ConfigureAwait(false);
    }

    // ── The examination of itself ────────────────────────────────────────────

    private async Task<RelaisExamLibrary> PaperAsync(string installation, CancellationToken ct)
    {
        if (_paper is { } kept && kept.Site == installation) return kept.Library;
        var library = await store.Library.RelaisExamLibraryAsync(installation, ct).ConfigureAwait(false);
        _paper = (installation, library);
        return library;
    }

    private async Task<RelaisExamCase?> CaseAsync(RelaisExamLibrary paper, string key, CancellationToken ct)
    {
        var row = paper.Rows.ToList().FindIndex(row => row.Key == key);
        if (row < 0) return null;
        var (problem, remedy) = await store.Library.RelaisExamTextsAsync(key, ct).ConfigureAwait(false);
        return RelaisExam.Case(paper, row, problem, remedy);
    }

    /// <summary>One question, asked twice by the door of the page, without any writing. The ticket, its copies and all that came after it are hidden,
    /// and the card is written again from what is left: it cannot give back what it learnt from the answer.</summary>
    private async Task ExamineAsync(StudyTopic topic, string key, CancellationToken ct)
    {
        var asked = await CaseAsync(await PaperAsync(topic.Installation, ct).ConfigureAwait(false), key, ct).ConfigureAwait(false);
        if (asked is null) { await store.MarkedAsync(topic, key, RelaisExam.Void, RelaisExam.Void, ct).ConfigureAwait(false); return; }
        var notes = (await store.NotesAsync(topic, ct).ConfigureAwait(false)).Where(note => note.Note is not null).Select(note => note.Note!).ToList();
        string alone, carded;
        using (asked.Hide())
        {
            // As deep as the page asks by default: a shorter file would leave out cases that a person is shown, and the card takes its room in it.
            var question = new LibraryQuestion(topic.Installation, asked.Question, Access.Technician);
            var bare = tools() with { Write = null, Elsewhere = null, Published = null, Sheets = [] };
            alone = carded = Verdict(asked, await AssistantAnswer.AskAsync(store.Library, question, bare, Depth, ct).ConfigureAwait(false), []);
            var visible = notes.Where(note => !RelaisExamVeil.Hides(note.Ticket)).ToList();
            if (StudyCard.Assemble(topic.Subject, visible) is { } card && await StudyShelf.ConcernsAsync(card, question, bare.Rank, ct).ConfigureAwait(false))
                carded = Verdict(asked, await AssistantAnswer.AskAsync(store.Library, question with { Notes = [card.Serve("examen", null)] }, bare, Depth, ct).ConfigureAwait(false), visible.Select(note => note.Ticket));
        }
        await store.MarkedAsync(topic, key, alone, carded, ct).ConfigureAwait(false);
    }

    private static string Verdict(RelaisExamCase asked, AssistantReply reply, IEnumerable<string> card)
    {
        var met = reply.Found.Remedies.SelectMany(remedy => remedy.Also.Prepend(remedy.Case)).Select(ticket => ticket.Id).ToList();
        // The tickets of the card are read too: one that should be hidden makes the question void.
        return RelaisExam.Mark(asked, new(reply.Answer.Message, met, [.. met, .. card], reply.Answer.Sources.Select(source => source.Ticket.Id).ToList(), reply.Answer.Points.Count > 0)).Verdict;
    }
}
