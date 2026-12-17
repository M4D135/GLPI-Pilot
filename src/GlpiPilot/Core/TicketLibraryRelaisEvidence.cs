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
        var groups = new Dictionary<string, (string[] Words, Dictionary<string, string> Titles)>(StringComparer.Ordinal);
        var titles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (ticket, title, text) in solutions)
        {
            ct.ThrowIfCancellationRequested();
            titles.TryAdd(ticket, title);
            var words = TicketLibraryResolutionService.RelaisContentWords(text);
            var key = Key(words);
            if (!groups.TryGetValue(key, out var group)) groups[key] = group = (words, new(StringComparer.Ordinal));
            group.Titles.TryAdd(ticket, title);
        }
        // A text repeated in one ticket out of two hundred is common enough to be a closing habit, never fewer than three times.
        var threshold = Math.Max(3, (int)Math.Ceiling(titles.Count / 200d));
        var titleWords = titles.ToDictionary(p => p.Key, p => TicketLibraryResolutionService.RelaisContentWords(p.Value).Where(w => w.Any(char.IsLetter)).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        // On a library large enough for frequencies to mean something, a word present in most titles (a site name,
        // a prefix of the helpdesk) tells no family of tickets apart.
        var boilerplate = new HashSet<string>(StringComparer.Ordinal);
        if (titles.Count >= 50)
            boilerplate.UnionWith(titleWords.Values.SelectMany(w => w).GroupBy(w => w, StringComparer.Ordinal).Where(g => g.Count() > 0.3 * titles.Count).Select(g => g.Key));
        var generic = new HashSet<string>(StringComparer.Ordinal); var lexicon = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, group) in groups)
        {
            ct.ThrowIfCancellationRequested();
            if (group.Words.Length == 0 || group.Titles.Count < threshold) continue;
            var family = group.Titles.Keys.Select(ticket => titleWords[ticket].Where(w => !boilerplate.Contains(w)).ToHashSet(StringComparer.Ordinal)).ToList();
            var (oneFamily, names) = Family(group.Words, family);
            // The same fix repeated within one family documents it. A text of two words must also name what the tickets
            // are about, like « Toner remplacé » on toner tickets; a text of one word closes them.
            var letters = group.Words.Count(w => w.Any(char.IsLetter));
            if (letters >= 3 && (oneFamily || names) || letters == 2 && names) continue;
            generic.Add(key);
            // Only a text spread over unrelated tickets teaches closing words. Those of a terse fix kept to one family
            // would turn other short fixes into closures: « remplacée » would reject « Batterie remplacée ».
            if (!oneFamily && !names) lexicon.UnionWith(group.Words.Where(w => w.Any(char.IsLetter)));
        }
        return new() { Generic = generic, Lexicon = lexicon, Tickets = titles.Count, Threshold = threshold };
    }

    // One family: a title word shared by most of the tickets. Named: the text shares a word with most of their titles.
    private static (bool OneFamily, bool Names) Family(string[] words, IReadOnlyList<HashSet<string>> titles)
    {
        var shared = titles.SelectMany(t => t).GroupBy(w => w, StringComparer.Ordinal).Select(g => g.Count()).DefaultIfEmpty(0).Max();
        return (shared >= 0.6 * titles.Count, titles.Count(t => t.Overlaps(words)) >= 0.5 * titles.Count);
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

    /// <summary>The text of the row that describes the problem, empty for every other row.</summary>
    internal static string Described(string kind, string[] row) => kind == "timeline"
        ? row.Length > 3 && row[0].StartsWith("Description", StringComparison.OrdinalIgnoreCase) ? row[3].Trim() : ""
        : row.Length > 1 && TicketLibraryResolutionService.RelaisNormalize(row[0]) == "description" ? string.Join(' ', row.Skip(1)).Trim() : "";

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
