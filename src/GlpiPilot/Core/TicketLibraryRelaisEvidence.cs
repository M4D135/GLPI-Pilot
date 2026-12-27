namespace GlpiPilot.Core;

/// <summary>Solution texts that close tickets without documenting a fix, learnt from the library itself: no closing
/// phrase is written in the code.</summary>
internal sealed class RelaisClosures
{
    /// <summary>Keys of solution texts repeated across unrelated tickets.</summary>
    public IReadOnlySet<string> Generic { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    /// <summary>Words of those texts. A short solution made only of them, or of its own title, states no action.</summary>
    public IReadOnlySet<string> Lexicon { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    public int Tickets { get; init; }
    public int Threshold { get; init; }

    internal static string Key(IReadOnlyList<string> words) => string.Join(' ', words);

    /// <summary>Learns from every solution of the installation: ticket key, ticket title, solution text. A large
    /// installation takes a while: the question that waits for it can still be stopped.</summary>
    internal static RelaisClosures Learn(IEnumerable<(string Ticket, string Title, string Text)> solutions, CancellationToken ct = default)
    {
        // A unique solution can never be boilerplate. Allocate the member set
        // and retain its words only when it first appears on a second ticket.
        var groups = new Dictionary<string, (string First, HashSet<string>? Members, string[]? Words)>(StringComparer.Ordinal);
        var titles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (ticket, title, text) in solutions)
        {
            ct.ThrowIfCancellationRequested();
            titles.TryAdd(ticket, title);
            var words = TicketLibraryResolutionService.RelaisContentWords(text);
            if (words.Length == 0) continue;
            var key = Key(words);
            if (!groups.TryGetValue(key, out var group)) groups.Add(key, (ticket, null, null));
            else if (group.Members != null) group.Members.Add(ticket);
            else if (ticket != group.First)
                groups[key] = (group.First, new HashSet<string>(StringComparer.Ordinal) { group.First, ticket }, words);
        }
        var threshold = Math.Max(3, (int)Math.Ceiling(titles.Count / 200d));
        var common = groups.Where(pair => pair.Value.Members?.Count >= threshold).ToArray();
        if (common.Length == 0) return new() { Tickets = titles.Count, Threshold = threshold };
        var needed = common.SelectMany(pair => pair.Value.Members!).ToHashSet(StringComparer.Ordinal);
        var titleWords = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var frequencies = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (ticket, title) in titles)
        {
            ct.ThrowIfCancellationRequested();
            var words = TicketLibraryResolutionService.RelaisContentWords(title).Where(w => w.Any(char.IsLetter)).ToArray();
            if (needed.Contains(ticket)) titleWords.Add(ticket, words);
            if (titles.Count >= 50)
                foreach (var word in words) frequencies[word] = frequencies.GetValueOrDefault(word) + 1;
        }
        var generic = new HashSet<string>(StringComparer.Ordinal); var lexicon = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, group) in common)
        {
            ct.ThrowIfCancellationRequested();
            var words = group.Words!;
            var members = group.Members!;
            var solutionWords = words.ToHashSet(StringComparer.Ordinal);
            var shared = new Dictionary<string, int>(StringComparer.Ordinal);
            var named = 0;
            foreach (var ticket in members)
            {
                ct.ThrowIfCancellationRequested();
                bool mentioned = false;
                foreach (var term in titleWords[ticket])
                {
                    if (frequencies.GetValueOrDefault(term) > 0.3 * titles.Count) continue;
                    shared[term] = shared.GetValueOrDefault(term) + 1;
                    mentioned |= solutionWords.Contains(term);
                }
                if (mentioned) named++;
            }
            var oneFamily = shared.Values.Any(n => n >= 0.6 * members.Count);
            var names = named >= 0.5 * members.Count;
            // A repeated repair within one family can still be a genuine fix.
            var letters = words.Count(w => w.Any(char.IsLetter));
            if (letters >= 3 && (oneFamily || names) || letters == 2 && names) continue;
            generic.Add(key);
            if (!oneFamily && !names) lexicon.UnionWith(words.Where(w => w.Any(char.IsLetter)));
        }
        return new() { Generic = generic, Lexicon = lexicon, Tickets = titles.Count, Threshold = threshold };
    }

    /// <summary>A solution documents a fix unless it is a learnt closure, or names nothing beyond closure words, numbers
    /// and its own title. A long text is kept: it carries more than a closing habit.</summary>
    internal bool Documents(string[] words, IReadOnlySet<string> title) => words.Any(w => w.Any(char.IsLetter)) && !Generic.Contains(Key(words))
        && (words.Length > 12 || words.Any(w => w.Any(char.IsLetter) && !Lexicon.Contains(w) && !title.Contains(w)));

    /// <summary>Words of a solution that are neither closure words, numbers nor title words: the action it describes.</summary>
    internal int Actions(string[] words, IReadOnlySet<string> title) => words.Count(w => w.Any(char.IsLetter) && !Lexicon.Contains(w) && !title.Contains(w));
}

/// <summary>Words that the solved tickets of an installation repeat almost everywhere: a site name, a signature, the labels
/// of a form. They tell no ticket apart, so they are never searched. Learnt from a sample of the library itself, with the
/// categories that most tickets fall into, offered when a message names nothing to search.</summary>
internal sealed class RelaisVocabulary
{
    /// <summary>Most recent solved tickets read, and the fewest for frequencies to mean anything.</summary>
    internal const int Sample = 800, Minimum = 20;
    public IReadOnlySet<string> Common { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    public IReadOnlyList<(string Label, int Tickets)> Categories { get; init; } = [];
    public int Tickets { get; init; }

    /// <summary>Learns from rows of ticket key, title, category and the text of one fragment.</summary>
    internal static RelaisVocabulary Learn(IEnumerable<(string Ticket, string Title, string Category, string Text)> rows, CancellationToken ct = default)
    {
        var words = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var categories = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (ticket, title, category, text) in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (!words.TryGetValue(ticket, out var seen))
            {
                words[ticket] = seen = new(TicketLibraryResolutionService.RelaisContentWords(title), StringComparer.Ordinal);
                categories[ticket] = category;
            }
            seen.UnionWith(TicketLibraryResolutionService.RelaisContentWords(text));
        }
        // The deepest level of a GLPI category names the subject: « Réseau > VPN » is about the VPN.
        var leaves = categories.Values.Select(c => c[(c.LastIndexOf('>') + 1)..].Trim()).Where(c => c.Length is > 1 and <= 60)
            .GroupBy(c => c, StringComparer.OrdinalIgnoreCase).Select(g => (Label: g.First(), Tickets: g.Count()))
            .OrderByDescending(g => g.Tickets).ThenBy(g => g.Label, StringComparer.OrdinalIgnoreCase).ToList();
        if (words.Count < Minimum) return new() { Categories = leaves, Tickets = words.Count };
        // In more than half the tickets a word cannot narrow a search. A named device or software and a code still can:
        // a library may be devoted to one of them.
        var common = words.Values.SelectMany(w => w).GroupBy(w => w, StringComparer.Ordinal)
            .Where(g => g.Count() * 2 > words.Count && g.Key.Any(char.IsLetter) && !g.Key.Any(char.IsDigit)
                && !new TicketLibraryResolutionService.RelaisTerm(g.Key, g.Key, false).Subject)
            .Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return new() { Common = common, Categories = leaves, Tickets = words.Count };
    }
}

/// <summary>One solution row of a ticket: its first, citable fragment and the words of the whole row.</summary>
internal sealed record RelaisSolutionRow(TicketLibraryCitation Citation, string[] Words, bool Documented, int Actions)
{
    /// <summary>Every fragment of the row in reading order, the first one being <see cref="Citation"/>.</summary>
    public IReadOnlyList<TicketLibraryCitation> Parts { get; init; } = [Citation];
}

/// <summary>What the library holds for one solved ticket, as words: title, problem statement (title, category,
/// description), the rest of the treatment (follow-ups, tasks, fields) and each solution.</summary>
internal sealed class RelaisTicketView
{
    public required TicketLibraryDocument Document { get; init; }
    public HashSet<string> Title { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Problem { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Other { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> TitleForms { get; private init; } = new(StringComparer.Ordinal);
    public List<RelaisSolutionRow> Solutions { get; } = [];
    public HashSet<string> SolutionWords { get; } = new(StringComparer.Ordinal);
    public DateTimeOffset? Date => Document.Seed.LastModifiedAt;
    public DateTimeOffset? RankingDate => Date ?? Document.ReadAt;
    /// <summary>When the ticket was solved, or its last modification when GLPI did not show it: a ticket is often modified long after.</summary>
    internal static DateTimeOffset? Solved(TicketLibraryDocument document)
    {
        var modified = document.Seed.LastModifiedAt;
        // A date after the last modification is one whose day and month were exchanged.
        DateTimeOffset? Latest(IEnumerable<string> written) => written
            .Select(text => TicketReadingService.TryDate(text, out var date) ? new DateTimeOffset(date) : (DateTimeOffset?)null)
            .Where(date => date is not null && !(date > modified?.AddDays(1))).Max();
        // The column of the GLPI list, when it is displayed; else the last solution written, since the earlier ones were refused.
        return Latest(document.Seed.Fields.Where(field => SolvedColumns.Contains(field.Key)).Select(field => field.Value))
            ?? Latest((document.Detail?.Sections ?? []).Where(section => section.Kind == "timeline").SelectMany(section => section.Data.Rows)
                .Where(row => row.Length > 3 && row[0] == "Solution").Select(row => row[1])) ?? modified;
    }
    private static readonly HashSet<string> SolvedColumns = new(DashboardService.Roles.Single(role => role.Key == "resolved").Aliases, StringComparer.OrdinalIgnoreCase);
    public int Score { get; set; }
    public int Coverage { get; set; }
    public RelaisSolutionRow? Best { get; set; }
    /// <summary>The fragment of the best solution that is cited, and the exact text cited from it.</summary>
    public TicketLibraryCitation? Cited { get; set; }
    public string Excerpt { get; set; } = "";

    /// <summary>The problem as its requester described it, empty when the ticket holds no description.</summary>
    internal static string Description(TicketLibraryDocument document)
    {
        foreach (var section in document.Detail?.Sections ?? [])
            foreach (var row in section.Data.Rows)
                if (Described(section.Kind, row) is { Length: > 0 } text) return text;
        return "";
    }

    /// <summary>The text of the row that describes the problem, empty for every other row and for a description kept private.</summary>
    internal static string Described(string kind, string[] row)
    {
        bool timeline = kind == "timeline";
        if (row.Length < 2 || !(timeline ? row[0].StartsWith("Description", StringComparison.OrdinalIgnoreCase)
            : TicketLibraryResolutionService.RelaisNormalize(row[0]) == "description")) return "";
        bool withheld = timeline && TicketLibrarySearch.IsWithheld(row);
#if GLPI_PILOT_RUST
        return RustInterop.Call<string>(new { kind = "glpiDescription", timeline, width = row.Length, withheld }) switch
        {
            "body" when timeline && !withheld && row.Length > 3 => row[3].Trim(),
            "values" when !timeline => string.Join(' ', row.Skip(1)).Trim(),
            _ => ""
        };
#else
        if (!timeline) return string.Join(' ', row.Skip(1)).Trim();
        return row.Length > 3 && !withheld ? row[3].Trim() : "";
#endif
    }

    /// <summary>For an audience limited to published solutions, only those solutions are read: titles, descriptions and
    /// follow-ups are internal to the helpdesk.</summary>
    internal static RelaisTicketView Read(TicketLibraryDocument document, IReadOnlyList<TicketLibraryCitation> solutions, RelaisClosures closures, bool publicOnly,
        bool includeClosures = false)
    {
        var view = new RelaisTicketView { Document = document, TitleForms = TicketLibraryResolutionService.RelaisForms(document.Seed.Title) };
        static void Add(HashSet<string> set, string text) => set.UnionWith(TicketLibraryResolutionService.RelaisContentWords(text));
        Add(view.Title, document.Seed.Title);
        if (!publicOnly)
        {
            view.Problem.UnionWith(view.Title); Add(view.Problem, document.Detail?.Title ?? ""); Add(view.Problem, document.Seed.Category);
            foreach (var section in document.Detail?.Sections ?? [])
                foreach (var row in section.Data.Rows)
                {
                    if (section.Kind == "timeline")
                    {
                        // Solutions are read from their indexed fragments below, which carry the citation keys.
                        if (row.Length <= 3 || row[0].Equals("Solution", StringComparison.OrdinalIgnoreCase)) continue;
                        Add(row[0].StartsWith("Description", StringComparison.OrdinalIgnoreCase) ? view.Problem : view.Other, row[3]);
                        continue;
                    }
                    var label = row.Length > 1 ? TicketLibraryResolutionService.RelaisNormalize(row[0]) : "";
                    Add(label is "description" or "titre" or "title" or "categorie" or "category" ? view.Problem : view.Other, string.Join(' ', row.Skip(row.Length > 1 ? 1 : 0)));
                }
        }
        // A long solution spans several fragments: the first one is citable, all of them carry words.
        foreach (var row in solutions.Where(c => c.IsSolution && (!publicOnly || c.IsPublicSolution)
            || !publicOnly && (c.ResolutionOrigin is not null || includeClosures && c.IsAdministrativeClosure)).GroupBy(c => (c.Section, c.SectionKey, c.Row)))
        {
            var words = TicketLibraryResolutionService.RelaisContentWords(string.Join('\n', row.Select(c => c.Excerpt)));
            view.SolutionWords.UnionWith(words);
            var historical = row.First().IsAdministrativeClosure;
            view.Solutions.Add(new(row.First(), words, row.First().ResolutionOrigin is not null || !historical && closures.Documents(words, view.Title),
                historical ? 0 : closures.Actions(words, view.Title)) { Parts = [.. row] });
        }
        return view;
    }
}
