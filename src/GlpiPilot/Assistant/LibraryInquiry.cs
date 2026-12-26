using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>Finds how a problem was settled before. Words, meaning and exact codes each propose tickets; their ranks are merged; the
/// tickets are opened, and those settled the same way become one remedy. Explicitly incompatible remedies are set aside before grouping.
/// A low similarity score alone only changes the order.</summary>
internal static class LibraryInquiry
{
    /// <summary>How far each list is read, how many settled tickets are opened, and how many remedies the reranker reads at once. It reads as many
    /// again when none of the first ones is sure.</summary>
    internal const int Depth = 60, Opened = 24, Ranked = 8, Rounds = 2;
    // The constant of each merge, and what each list is worth in it.
    private const int MergeConstant = 20, RankConstant = 10, ExactHolders = 5;
    private const double WordsWeight = .7, MeaningWeight = 1, ProblemWeight = .8, ExactWeight = 1.5;
    // Two remedies that share this part of their words are the same one.
    internal const double Same = .8;
    private const int SearchedCharacters = 2000, ToldCharacters = 500, RankedProblem = 600, RankedRemedy = 500;
    /// <summary>Up to this length, a message with misspelled words is read twice: as typed, and as meant. A longer one says enough without them.</summary>
    private const int ShortMessage = 300;
    /// <summary>The note of the reranker from which this computer knows enough, and the number of remedies that is enough without it.</summary>
    internal const float Confident = 0f;
    private const int Several = 3, MostGuides = 2;
    // How many of the closest sheets the reranker reads, the note under which a sheet speaks of something else, and how near the first one the second must be to
    // stay beside it. On 495 written messages, the right sheet comes as often as before, and one foreign sheet in eight is left.
    private const int SheetsRead = 4;
    internal const float Fitting = -6f, Nearly = 2f;
    /// <summary>The same distance between two sheets that no reranker has read, in closeness.</summary>
    private const double NearlyAsClose = .02;

    internal static async Task<Findings> SearchAsync(TicketLibraryStore store, LibraryQuestion question, AssistantTools tools, CancellationToken ct)
    {
        var typed = RelaisVectors.Cut(question.Searched, SearchedCharacters);
        // A requester is answered without the tickets, and not even their vocabulary helps.
        var meant = question.PublishedOnly ? new Dictionary<string, string>() : await store.RelaisMeantAsync(typed, ct).ConfigureAwait(false);
        if (meant.Count > 0 && typed.Length <= ShortMessage)
        {
            question = question with { Meant = TicketLibraryStore.RelaisCorrected(typed, meant) };
            tools.Note?.Invoke("recherche", () => new { ou = "message", compris = question.Meant });
        }
        var searched = RelaisVectors.Cut(question.Asking, SearchedCharacters);
        var vector = tools.Vector is null ? null : await tools.Vector(searched, ct).ConfigureAwait(false);
        bool Untried(string key) => !question.Tried.Contains(key) && question.Offered.FirstOrDefault() != key;
        List<(RelaisSheet Sheet, double? Closeness)> close = [];
        if (tools.Sheets.Where(sheet => Untried(sheet.Key)).ToList() is { Count: > 0 } sheets)
        {
            var asked = Telling(searched);
            close = (await RelaisSheets.RankAsync(store, sheets, searched, vector, ct, null, tools.Meaning).ConfigureAwait(false))
                .Where(item => item.Closeness is { } closeness ? closeness >= RelaisThresholds.Sheet : Shared(asked, item.Sheet.IsAbout) > 0).Take(SheetsRead).ToList();
        }
        // No rule on words holds all the ways to tell a danger: the reranker reads the message for one, before anything else.
        // What was told before in this conversation had its alert then: only this message counts. Without the sheets, nothing says which messages are worth this reading.
        if (tools.Danger is { } tell && tools.Sheets.Count > 0
            && RelaisVectors.Cut(Breach.Own(question.Before.Length > 0 ? question.Message : searched), ToldCharacters) is { Length: > 0 } told
            && Peril.Worth(close, await LeaningAsync(told, searched, vector, tools, ct).ConfigureAwait(false)) is { } least
            && Safeguards.AlertOf(await Peril.SheetAsync(sentences => ScoresAsync(told, sentences, tools, ct), least).ConfigureAwait(false), question.Access) is { Length: > 0 } danger)
        {
            tell(danger);
            // A requester gets this instruction, and nothing else.
            if (question.PublishedOnly) return Findings.None;
        }
        // Keep the original ranking for danger detection. A discarded sheet is not a failed attempt.
        var context = RemedyContext.For(question);
        close.RemoveAll(item => !context.Fits(item.Sheet.Answer, item.Sheet.Title));
        // GLPI answers while the engines of this computer work: the person does not wait twice.
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reading = ArticlesAsync(question, searched, vector, tools, patience.Token);
        var ongoing = question.PublishedOnly ? Task.FromResult<(IReadOnlyList<OpenCase>, SharedTrouble?)>(([], null)) : Task.Run(() => OngoingAsync(store, question, searched, vector, tools, ct), CancellationToken.None);
        Findings found;
        // A ticket belongs to the people it is about. A requester is answered from what was written for everybody: no ticket is opened for them.
        try { found = question.PublishedOnly ? Findings.None : await TicketsAsync(store, question, context, TicketLibraryStore.RelaisSpelled(searched, meant), searched, vector, tools, ct).ConfigureAwait(false); }
        catch { patience.Cancel(); throw; }

        // A requester has nothing but the articles. For a technician they come beside the cases, and a slow GLPI does not hold the answer.
        if (!question.PublishedOnly) patience.CancelAfter(tools.Patience);
        var (articles, missed) = await reading.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var unreachable = found.Unreachable || missed;
        var guides = articles.Where(guide => Untried(guide.Key) && context.Fits(guide)).Take(MostGuides).ToList();
        if (guides.Count < MostGuides && close.Count > 0)
        {
            // The person waits for each sheet that the reranker reads. It reads none when none will stay beside the cases, and two are enough to choose one.
            var most = CaseFile.Beside(found.Near.Count, found.Near.Count(remedy => remedy.Score >= AssistantAnswer.Sure), guides.Any(guide => guide.Url.Length > 0));
            guides.AddRange((await FittingAsync(most == 1 ? close.Take(2).ToList() : close, searched, most == 0 ? tools with { Rank = null } : tools, ct).ConfigureAwait(false))
                .Take(MostGuides - guides.Count).Select(Guide.Of));
        }
        var (open, shared) = await ongoing.ConfigureAwait(false);
        return found with { Guides = guides, Unreachable = unreachable, Ongoing = open, Shared = shared };
    }

    /// <summary>The closest sheets once the reranker has read them: the one that speaks of this problem first, and another only when it suits nearly as well.
    /// Words alone lend a sheet on remote desktops to a shared folder. Without the reranker, the order of the search stays.</summary>
    private static async Task<IReadOnlyList<RelaisSheet>> FittingAsync(List<(RelaisSheet Sheet, double? Closeness)> close, string searched, AssistantTools tools, CancellationToken ct)
    {
        if (await ScoresAsync(searched, close.Select(item => item.Sheet.VectorText).ToList(), tools, ct).ConfigureAwait(false) is not { } scores)
            return close.Where(item => !(close[0].Closeness - item.Closeness > NearlyAsClose)).Select(item => item.Sheet).ToList();
        var ordered = close.Zip(scores, (item, score) => (item.Sheet, Score: score)).OrderByDescending(item => item.Score).ToList();
        tools.Note?.Invoke("classement", () => new { ou = "fiches", fiches = ordered.Select(item => new { cle = item.Sheet.Key, titre = item.Sheet.Title, score = Math.Round(item.Score, 2) }) });
        return ordered.Where(item => item.Score >= Fitting && ordered[0].Score - item.Score <= Nearly).Select(item => item.Sheet).ToList();
    }

    /// <summary>The notes that the reranker gives these texts against the message. Null when it cannot tell.</summary>
    private static async Task<float[]?> ScoresAsync(string message, List<string> passages, AssistantTools tools, CancellationToken ct)
    {
        if (tools.Rank is null || passages.Count == 0) return null;
        float[]? scores;
        try { scores = await tools.Rank(message, passages, ct).ConfigureAwait(false); }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
        return scores is not null && scores.Length == passages.Count && scores.All(float.IsFinite) ? scores : null;
    }

    /// <summary>The open tickets that tell the same problem, and whether many people have had it since yesterday. Without them the answer stays the same: a
    /// failure is only noted.</summary>
    private static async Task<(IReadOnlyList<OpenCase> Open, SharedTrouble? Shared)> OngoingAsync(TicketLibraryStore store, LibraryQuestion question, string searched, byte[]? vector, AssistantTools tools, CancellationToken ct)
    {
        var why = "";
        IReadOnlyList<OpenCase> open = [];
        SharedTrouble? shared = null;
        try
        {
            var listed = tools.Listed?.Invoke() ?? [];
            open = await OpenCase.FindAsync(store, question, searched, vector, listed, ct).ConfigureAwait(false);
            shared = await SharedTrouble.FindAsync(store, question, searched, vector, listed, tools.Now, ct).ConfigureAwait(false);
            if (shared is not null) open = open.Where(item => shared.Cases.All(one => one.Key != item.Key)).ToList();
        }
        catch (Exception error) when (!ct.IsCancellationRequested) { why = Said(error); }
        tools.Note?.Invoke("recherche", () => new { ou = "tickets ouverts", trouves = open.Select(item => item.Ticket.Id), panneCommune = shared?.Cases.Select(item => item.Ticket.Id) ?? [], erreur = why });
        return (open, shared);
    }

    /// <summary>The articles of GLPI, and whether they could not be read.</summary>
    private static async Task<(IReadOnlyList<Guide> Articles, bool Missed)> ArticlesAsync(LibraryQuestion question, string searched, byte[]? vector, AssistantTools tools, CancellationToken ct)
    {
        if (tools.Published is null) return ([], false);
        IReadOnlyList<Guide> articles = [];
        var (missed, why) = (false, "");
        try { articles = await tools.Published(question, (listed, token) => CloseAsync(listed, searched, vector, tools, token), ct).ConfigureAwait(false); }
        catch (Exception error) { (missed, why) = (true, Said(error)); }
        tools.Note?.Invoke("recherche", () => new { ou = question.PublishedOnly ? "aide publiée" : "base de connaissances", trouves = articles.Select(guide => guide.Title), echec = missed, erreur = why });
        return (articles, missed);
    }

    // « je », « arrive » and « comment » say nothing of a problem.
    /// <summary>How far this message leans to a danger, by its own meaning: what was searched may hold what was told before it.</summary>
    private static async Task<double?> LeaningAsync(string told, string searched, byte[]? vector, AssistantTools tools, CancellationToken ct)
    {
        if (vector is null || tools.Leaning is null) return null;
        var own = told == searched ? vector : await tools.Vector!(told, ct).ConfigureAwait(false);
        return own is null ? null : await tools.Leaning(own, ct).ConfigureAwait(false);
    }
    private static string[] Telling(string text) => RelaisMessage.Distinctive(text).Select(term => term.Key).ToArray();

    /// <summary>Without an engine to compare what two texts mean, one speaks of the message when it holds two of its telling words, or the only one:
    /// a word alone, such as « badge », brings back whatever names the object. Zero when it does not.</summary>
    private static double Shared(IReadOnlyCollection<string> asked, Func<string, bool> holds)
    {
        var shared = asked.Count(holds);
        return shared > 0 && shared >= Math.Min(2, asked.Count) ? (double)shared / asked.Count : 0;
    }

    /// <summary>GLPI brings back whatever shares one word with the message. What speaks of the same thing is kept, the closest first.</summary>
    private static async Task<IReadOnlyList<Guide>> CloseAsync(IReadOnlyList<Guide> listed, string searched, byte[]? vector, AssistantTools tools, CancellationToken ct)
    {
        var asked = Telling(searched);
        var close = new List<(Guide Guide, double Closeness)>();
        foreach (var guide in listed)
        {
            var text = guide.Title + ". " + guide.Answer;
            if (vector is not null && tools.Vector is not null && await tools.Vector(RelaisVectors.Cut(text), ct).ConfigureAwait(false) is { } read)
            {
                if (RelaisVectors.Cosine(vector, read) is >= RelaisThresholds.Sheet and var closeness) close.Add((guide, closeness));
                continue;
            }
            if (Shared(asked, TicketLibraryResolutionService.RelaisContentWords(text).ToHashSet(StringComparer.Ordinal).Contains) is > 0 and var share) close.Add((guide, share));
        }
        return close.OrderByDescending(item => item.Closeness).Select(item => item.Guide).ToList();
    }

    private static async Task<Findings> TicketsAsync(TicketLibraryStore store, LibraryQuestion question, RemedyContext context, string words, string searched, byte[]? vector, AssistantTools tools, CancellationToken ct)
    {
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        var order = new List<string>();
        void Add(IEnumerable<string> keys, double weight)
        {
            var rank = 0;
            foreach (var key in keys.Take(Depth))
            {
                if (!scores.TryGetValue(key, out var score)) order.Add(key);
                scores[key] = score + weight / (MergeConstant + rank++);
            }
        }

        var match = TicketLibraryResolutionService.RelaisFts(words);
        var byWords = match.Length == 0 ? [] : await store.RelaisCandidateKeysAsync(question.Installation, match, ct, false, Depth).ConfigureAwait(false);
        Add(byWords, WordsWeight);
        List<string> byMeaning = [], byProblem = [], exact = [];
        var meaning = new Dictionary<string, double>(StringComparer.Ordinal);
        if (vector is not null)
        {
            var close = await store.RelaisClosestAsync(question.Installation, RelaisVectors.Model, vector, ct, false).ConfigureAwait(false);
            tools.Meaning.Tickets(close.Select(item => item.Key));
            byMeaning = close.Take(Depth).Select(item => item.Key).ToList();
            foreach (var item in close.Take(Depth)) meaning[item.Key] = item.Closeness;
            // What the requester described is compared alone too: a remedy speaks of the cause, and a question of the symptom.
            byProblem = await store.RelaisClosestDescriptionsAsync(question.Installation, RelaisVectors.Model, vector, [5, 6], Depth, ct).ConfigureAwait(false);
        }
        Add(byMeaning, MeaningWeight);
        Add(byProblem, ProblemWeight);
        foreach (var code in RelaisSearch.PreciseQueries(searched))
        {
            var holders = await store.RelaisCandidateKeysAsync(question.Installation, code, ct, false, ExactHolders + 1).ConfigureAwait(false);
            if (holders.Count <= ExactHolders) exact.AddRange(holders);
        }
        Add(exact.Distinct(StringComparer.Ordinal), ExactWeight);
        // Opened whatever the search brings back: this message speaks of them, or a person noted that they settled such a problem.
        Add(question.Offered.Concat(question.Worked).Where(RelaisAnswer.IsTicket), ExactWeight);
        // A stable sort: equal scores keep the order in which they were proposed.
        // An open ticket is no precedent of itself. Once settled, it says best how it was, wherever it was read.
        var hand = question.Ticket;
        var keys = order.Where(key => key != hand?.Key).OrderByDescending(key => scores[key]).ToList();

        var closures = await store.RelaisClosuresAsync(question.Installation, ct).ConfigureAwait(false);
        var (cases, silent, opened) = (new List<SolvedCase>(), new List<RelaisTicketMention>(), 0);
        void Open(TicketLibraryDocument document, IReadOnlyList<TicketLibraryCitation> solutions, List<SolvedCase> into)
        {
            opened++;
            if (Read(document, solutions, closures) is { } solved) into.Add(solved);
            else silent.Add(new(document.Key, document.Seed.Ticket, Safeguards.Title(document.Seed).Text, document.Seed.LastModifiedAt));
        }
        if (hand is { Solved: true } && Read(hand.Document, Solutions(hand.Document), closures) is { } own) { cases.Add(own); opened++; }
        // What worked here may have been read in GLPI, and not be kept: this computer holds it only once it is opened here.
        var missing = question.Worked.Except(question.Offered).ToHashSet(StringComparer.Ordinal);
        foreach (var part in keys.Chunk(12))
        {
            foreach (var (document, solutions) in await store.RelaisTicketsAsync(question.Installation, part, ct).ConfigureAwait(false)) { missing.Remove(document.Key); Open(document, solutions, cases); }
            if (cases.Count >= Opened) break;
        }
        cases = cases.Take(Opened).ToList();
        tools.Progress?.Invoke(new(InquiryStep.Read, opened == 0 ? "Aucun ticket proche sur ce poste" : opened == 1 ? "J’ai lu 1 ticket résolu" : "J’ai lu " + opened.ToString(System.Globalization.CultureInfo.InvariantCulture) + " tickets résolus") { Count = opened, Total = closures.Tickets });
        // A remedy is judged once for a question, even when GLPI brings others beside it.
        var notes = new Dictionary<string, float>(StringComparer.Ordinal);
        var codes = ExactTerms.Codes(searched);
        // What a person noted as the remedy of such a question keeps its place, whatever code its ticket gives.
        bool Another(KnownRemedy remedy) => codes.Count > 0 && !remedy.ToldBy(question.Worked)
            && remedy.Also.Prepend(remedy.Case).All(item => ExactTerms.Differ(codes, ExactTerms.Codes(item.Title + "\n" + item.Problem)));
        List<KnownRemedy> Weighed(IEnumerable<SolvedCase> known) =>
            Group(known.Where(item => context.Fits(item.Remedy, item.Title))).Select(remedy => remedy with { Meaning = remedy.Also.Prepend(remedy.Case).Max(item => meaning.TryGetValue(item.Key, out var closeness) ? closeness : (double?)null), OtherCode = Another(remedy) }).ToList();
        var (remedies, dropped) = await OrderAsync(Weighed(cases), question, notes, tools, ct).ConfigureAwait(false);
        tools.Note?.Invoke("recherche", () => new { ou = "tickets", parMots = byWords.Take(10), parSens = byMeaning.Take(10), parProbleme = byProblem.Take(10), exacts = exact, ouverts = opened, remedes = remedies.Count, sansRemede = silent.Count });

        // What this computer holds may be old, or miss this problem: GLPI is asked when nothing here is close enough.
        var (live, unreachable, why) = (0, false, "");
        if (tools.Elsewhere is not null && !Enough(remedies))
        {
            tools.Known?.Invoke(new(remedies, [], silent, opened) { Dropped = dropped });
            tools.Progress?.Invoke(new(InquiryStep.Live, remedies.Count == 0 ? "Rien de sûr sur ce poste : je cherche dans GLPI" : "Je cherche aussi dans GLPI"));
            try
            {
                var fresh = new List<SolvedCase>();
                foreach (var document in await tools.Elsewhere(question, keys.Where(key => !missing.Contains(key)).Concat(question.Tried).Append(hand?.Key ?? "").ToHashSet(StringComparer.Ordinal), ct).ConfigureAwait(false))
                {
                    live++;
                    Open(document, Solutions(document), fresh);
                }
                // A ticket just read stands before the same one kept here.
                if (fresh.Count > 0) (remedies, dropped) = await OrderAsync(Weighed(fresh.Concat(cases).DistinctBy(item => item.Key)), question, notes, tools, ct).ConfigureAwait(false);
            }
            catch (Exception error) when (!ct.IsCancellationRequested) { (unreachable, why) = (true, Said(error)); }
            tools.Note?.Invoke("recherche", () => new { ou = "glpi", lus = live, remedes = remedies.Count, echec = unreachable, erreur = why });
        }
        tools.Retained?.Invoke(remedies.SelectMany(remedy => remedy.Also.Prepend(remedy.Case)).Select(item => item.Id));
        return new(remedies, [], silent, opened) { Live = live, Unreachable = unreachable, Dropped = dropped };
    }

    private static List<TicketLibraryCitation> Solutions(TicketLibraryDocument document) => TicketLibrarySearch.Chunks(document).Where(part => part.IsSolution || part.IsAdministrativeClosure).ToList();

    /// <summary>What failed, for the journal of this computer. An address stays out of it.</summary>
    internal static string Said(Exception error) => error.GetType().Name + (error.Message.ReplaceLineEndings("\n").Split('\n')[0] is var text && !text.Contains("://", StringComparison.Ordinal) ? " · " + RelaisVectors.Cut(text, 200) : "");

    /// <summary>The reranker is confident in one of them; without a reranker, there are several to compare.</summary>
    private static bool Enough(IReadOnlyList<KnownRemedy> remedies) => remedies.Any(remedy => remedy.Score is not null) ? remedies.Any(remedy => remedy.Score >= Confident) : remedies.Count >= Several;

    /// <summary>How a ticket was settled, in the words of the ticket. Null when it does not say. What the ticket says to the machine that reads it is
    /// taken out here, once: neither the reranker, nor the model, nor the page, nor the next message receives it.</summary>
    internal static SolvedCase? Read(TicketLibraryDocument document, IReadOnlyList<TicketLibraryCitation> solutions, RelaisClosures closures)
    {
        var ordered = Safeguards.Title(document.Seed).Ordered;
        string Calm(string text)
        {
            var (kept, had) = Safeguards.Calm(text);
            ordered |= had;
            return kept.Trim();
        }
        var view = RelaisTicketView.Read(document, solutions, closures, publicOnly: false);
        // A ticket reopened after a refused solution holds several: the last one is the one that held. Two of them may bear the same minute, and GLPI
        // shows a ticket from its first event or from its last one, as each person prefers.
        var latestFirst = LatestFirst(document);
        bool Withheld(TicketLibraryCitation citation) => TicketLibrarySearch.TimelineRow(document, citation) is { } line && TicketLibrarySearch.IsWithheld(line);
        var written = view.Solutions.Where(row => row.Documented && row.Citation.IsSolution && !Refused(document, row.Citation) && !Withheld(row.Citation)).Select(row => (Row: row, Text: Calm(Text(document, row)), At: Date(document, row.Citation)))
            .Where(item => item.Text.Length > 0).OrderBy(item => item.At ?? DateTime.MinValue).ThenBy(item => latestFirst ? -item.Row.Citation.Row : item.Row.Citation.Row).ToList();
        var problem = Calm(RelaisExam.Told(RelaisTicketView.Description(document)));
        SolvedCase Case(string remedy, RemedyProof proof, string section) => new(document, problem, remedy, proof, section,
            TicketLibraryResolutionService.RelaisContentWords(remedy).Where(word => !closures.Lexicon.Contains(word)).ToHashSet(StringComparer.Ordinal)) { Ordered = ordered };
        if (written.Count > 0) return Case(written[^1].Text, RemedyProof.Solution, "Solution") with { Citation = written[^1].Row.Citation };
        return Done(document) is { } done && Calm(done.Text) is { Length: > 0 } text ? Case(text, RemedyProof.FollowUp, done.Section) : null;
    }

    // Many technicians write « Résolu » as the solution, and what they did in the follow-up just before. An intention, a question or an
    // attempt that failed is not what was done, and what GLPI keeps private is never repeated. An old copy has no column for that: nothing is known of it.
    private static (string Text, string Section)? Done(TicketLibraryDocument document)
    {
        (string Text, string Section, DateTime? At)? last = null;
        foreach (var section in document.Detail?.Sections.Where(section => section.Kind == "timeline") ?? [])
            foreach (var row in section.Data.Rows)
            {
                if (row.Length <= 5 || row[0] is not ("Suivi" or "Tâche") || TicketLibrarySearch.IsWithheld(row) || !RelaisHistoryProof.Completed(row[3])) continue;
                DateTime? at = TicketReadingService.TryDate(row[1], out var date) ? date : null;
                if (last is null || at is null || last.Value.At is null || at >= last.Value.At) last = (row[3].Trim(), row[0], at);
            }
        return last is { } found ? (found.Text, found.Section) : null;
    }

    /// <summary>What GLPI says of a solution beside its text: its requester refused it.</summary>
    private static bool Refused(TicketLibraryDocument document, TicketLibraryCitation citation) =>
        TicketLibrarySearch.TimelineRow(document, citation) is { Length: > 4 } line && BrowserService.Dispute("Solution", "", line[4]).Length > 0;

    private static bool LatestFirst(TicketLibraryDocument document)
    {
        var dates = document.Detail?.Sections.FirstOrDefault(section => section.Kind == "timeline")?.Data.Rows.Where(row => row.Length > 3 && TicketReadingService.TryDate(row[1], out _))
            .Select(row => { TicketReadingService.TryDate(row[1], out var date); return date; }).ToList();
        return dates is { Count: > 1 } && dates[0] > dates[^1];
    }

    private static string Text(TicketLibraryDocument document, RelaisSolutionRow row) =>
        (TicketLibrarySearch.TimelineRow(document, row.Citation) is { Length: > 3 } line ? line[3] : string.Concat(row.Parts.Select(part => part.Excerpt))).Trim();

    private static DateTime? Date(TicketLibraryDocument document, TicketLibraryCitation citation) =>
        TicketLibrarySearch.TimelineRow(document, citation) is { Length: > 1 } line && TicketReadingService.TryDate(line[1], out var date) ? date : null;

    /// <summary>The tickets settled the same way make one remedy, told by the closest of them.</summary>
    internal static List<KnownRemedy> Group(IEnumerable<SolvedCase> cases)
    {
        var remedies = new List<(SolvedCase Case, List<SolvedCase> Also)>();
        foreach (var solved in cases)
        {
            var known = remedies.FindIndex(remedy => Alike(remedy.Case.Words, solved.Words));
            if (known >= 0) remedies[known].Also.Add(solved);
            else remedies.Add((solved, []));
        }
        return remedies.Select(remedy => new KnownRemedy(remedy.Case, remedy.Also)).ToList();
    }

    private static bool Alike(IReadOnlySet<string> one, IReadOnlySet<string> other)
    {
        var shared = one.Count(other.Contains);
        return shared > 0 && shared >= Same * (one.Count + other.Count - shared);
    }

    /// <summary>What worked for such a question comes first, what did not help another time comes after the rest, and what the person says to have tried
    /// comes last, whatever their notes. A remedy that was proposed here and did not help goes away with every ticket that tells it.</summary>
    private static async Task<(List<KnownRemedy> Kept, List<KnownRemedy> Dropped)> OrderAsync(List<KnownRemedy> remedies, LibraryQuestion question, Dictionary<string, float> notes, AssistantTools tools, CancellationToken ct)
    {
        var attempts = question.AllTried();
        // « Ça ne marche pas » speaks of the gesture that the message names, else of the first one proposed: the others are still worth trying.
        var said = new Attempts(question.Message);
        var named = question.Offered.Count == 0 ? [] : remedies.Where(remedy => remedy.ToldBy(question.Offered) && said.Names(remedy.Case.Remedy)).ToList();
        bool Refused(KnownRemedy remedy) => remedy.ToldBy(question.Tried) || (named.Count > 0 ? named.Contains(remedy) : question.Offered.Count > 0 && remedy.ToldBy([question.Offered[0]]));
        var dropped = remedies.Where(Refused).ToList();
        // The reranker reads the first ones only: what worked here is among them.
        var kept = await JudgedAsync(remedies.Where(remedy => !Refused(remedy)).OrderByDescending(remedy => remedy.ToldBy(question.Worked)).ToList(), question, notes, tools, ct).ConfigureAwait(false);
        return (kept.OrderBy(remedy => attempts.Covers(remedy.Case.Remedy) ? 3 : remedy.ToldBy(question.Worked) ? 0 : remedy.ToldBy(question.Failed) ? 2 : 1).ToList(), dropped);
    }

    /// <summary>The order of the search and the order of the reranker correct each other. Without the reranker, the first one stays. A laptop reads
    /// about two remedies per second: the closest ones go first, and the next ones are read only when none of them is sure.</summary>
    private static async Task<List<KnownRemedy>> JudgedAsync(List<KnownRemedy> remedies, LibraryQuestion question, Dictionary<string, float> notes, AssistantTools tools, CancellationToken ct)
    {
        if (tools.Rank is null) return remedies;
        var pool = new List<KnownRemedy>();
        foreach (var round in remedies.Take(Ranked * Rounds).Chunk(Ranked))
        {
            if (!await JudgeAsync(round.Where(remedy => !notes.ContainsKey(remedy.Case.Key)).ToList(), pool.Count > 0, question, notes, tools, ct).ConfigureAwait(false)) break;
            pool.AddRange(round);
            if (pool.Any(remedy => notes[remedy.Case.Key] >= Confident)) break;
        }
        if (pool.Count == 0) return remedies;
        var scores = pool.Select(remedy => notes[remedy.Case.Key]).ToArray();
        var places = Enumerable.Range(0, pool.Count).OrderByDescending(index => scores[index]).Select((index, place) => (index, place)).ToDictionary(item => item.index, item => item.place);
        var ordered = Enumerable.Range(0, pool.Count).OrderByDescending(index => 1d / (RankConstant + index) + 1d / (RankConstant + places[index]))
            .Select(index => pool[index] with { Score = scores[index] }).ToList();
        tools.Note?.Invoke("classement", () => new { ou = "remedes", tickets = ordered.Select(remedy => new { id = remedy.Case.Id, titre = remedy.Case.Title, fois = remedy.Times, score = Math.Round(remedy.Score!.Value, 2) }) });
        return [.. ordered, .. remedies.Skip(pool.Count)];
    }

    /// <summary>Notes these remedies against the message. False when the reranker cannot tell.</summary>
    private static async Task<bool> JudgeAsync(List<KnownRemedy> remedies, bool further, LibraryQuestion question, Dictionary<string, float> notes, AssistantTools tools, CancellationToken ct)
    {
        if (remedies.Count == 0) return true;
        tools.Progress?.Invoke(new(InquiryStep.Compare, "Je compare " + remedies.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + (further ? remedies.Count == 1 ? " autre remède" : " autres remèdes" : remedies.Count == 1 ? " remède" : " remèdes") + " avec le message") { Count = remedies.Count });
        if (await ScoresAsync(RelaisVectors.Cut(question.Asking, SearchedCharacters), remedies.Select(remedy => Passage(remedy.Case)).ToList(), tools, ct).ConfigureAwait(false) is not { } scores) return false;
        foreach (var (remedy, score) in remedies.Zip(scores)) notes[remedy.Case.Key] = score;
        return true;
    }

    private static string Passage(SolvedCase item) => item.Title + "\n" + (item.Problem.Length > 0 ? RelaisVectors.Cut(item.Problem, RankedProblem) + "\n" : "") + RelaisVectors.Cut(item.Remedy, RankedRemedy);
}
