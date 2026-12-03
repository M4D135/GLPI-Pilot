using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>Writes one text of the assistant with the local model, and gives it as it grows.</summary>
internal delegate Task<string> RelaisWriter(RelaisWriting writing, string text, CancellationToken ct, Action<string>? written);

/// <summary>What a message is, as the local model read it: its kind, what it names, and the search it calls for.</summary>
internal sealed record RelaisReading(string Kind, string Subject, string Search)
{
    internal const string Talk = "conversation", Question = "recherche", FollowUp = "suite", Vague = "vague";

    internal static async Task<RelaisReading> ReadAsync(RelaisWriter write, string message, string thread, CancellationToken ct) =>
        From(await write(RelaisPrompts.Understand, RelaisPrompts.UnderstandText(thread, message), ct, null).ConfigureAwait(false), message, thread);

    /// <summary>A message that names something is always searched, nothing continues a thread that does not exist, and what cannot be
    /// read is searched as it was typed.</summary>
    internal static RelaisReading From(string output, string message, string thread)
    {
        string kind = "", subject = "", search = "";
        int first = output.IndexOf('{'), last = output.LastIndexOf('}');
        if (first >= 0 && last > first)
            try
            {
                using var json = JsonDocument.Parse(output[first..(last + 1)], new() { MaxDepth = 2 });
                string Field(string name) => json.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
                (kind, subject, search) = (Field("genre"), Field("objet"), Field("recherche"));
            }
            catch (JsonException) { }
        var named = subject.Length > 0 && !subject.Equals("rien", StringComparison.OrdinalIgnoreCase);
        if (kind is not (Talk or Question or FollowUp or Vague)) return new(Question, "", message);
        if (kind == FollowUp && thread.Length == 0) kind = named ? Question : Vague;
        if (kind == Talk && named) kind = Question;
        return new(kind, named ? subject : "", search);
    }

    /// <summary>The words to search, and the text whose meaning is searched: a question that continues is searched by its rewording alone.</summary>
    internal string Words(string message) => Kind != FollowUp ? message + " " + Search : Search.Length > 0 ? Search : message;
    internal string Meaning(string message) => Kind != FollowUp || Search.Length == 0 ? message : Search;
}

/// <summary>An answer the model wrote: its text, where <c>[n]</c> names the n-th piece cited, and the numbers of those pieces. Without
/// any piece, the text is general advice.</summary>
internal sealed record RelaisWritten(string Text, IReadOnlyList<int> Cited);

/// <summary>What the model writes, made into what is shown: its choice of pieces consumed, its citations numbered as they come, and what no
/// piece holds told apart.</summary>
internal static class RelaisAnswerText
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private const string Choice = "Utiles";
    private static readonly Regex Label = new(@"^\s*(?:" + string.Join('|', RelaisPrompts.Labels) + @")\s*:\s*", Options | RegexOptions.IgnoreCase);
    // « [1] », « [1, 3] », « [cas 2] », and several of them in a row.
    private const string Reference = @"\[\s*(?:\p{L}+\s+)?\d{1,2}(?:\s*(?:[,;]|et)\s*\d{1,2})*\s*\]";
    private static readonly Regex References = new(@"[ \t\u00A0]*" + Reference + @"(?:[ \t\u00A0,]*" + Reference + ")*", Options);
    private static readonly Regex Number = new(@"\d+", Options);

    /// <summary>The pieces chosen on the first line, which is never shown, and the answer that follows it.</summary>
    internal static (List<int> Useful, string Text) Split(string written, int pieces)
    {
        if (!written.StartsWith(Choice, StringComparison.Ordinal)) return (Enumerable.Range(1, pieces).ToList(), Tidy(written));
        var line = written.IndexOf('\n');
        var useful = Numbers(line < 0 ? written : written[..line]).Where(n => n >= 1 && n <= pieces).Distinct().ToList();
        return (useful, line < 0 ? "" : Tidy(written[(line + 1)..]));
    }

    /// <summary>What can be shown of an answer still being written: neither its first line, nor a label it may be copying, nor a
    /// citation it has not finished.</summary>
    internal static string Shown(string soFar, int pieces)
    {
        if (soFar.IndexOf('\n') < 0 && (Choice.StartsWith(soFar, StringComparison.Ordinal) || soFar.StartsWith(Choice, StringComparison.Ordinal))) return "";
        var (useful, text) = Split(soFar, pieces);
        if (useful.Count == 0 || RelaisPrompts.Labels.Any(label => (label + " :").StartsWith(text, StringComparison.OrdinalIgnoreCase))) return "";
        var open = text.LastIndexOf('[');
        if (open >= 0 && text.Length - open < 24 && text.IndexOf(']', open) < 0) text = text[..open];
        return Cite(text.TrimEnd('*', ' '), useful).Text;
    }

    /// <summary>A text without what a model adds to it: a label of its pieces, bold marks.</summary>
    internal static string Tidy(string text) => Label.Replace(text, "", 1).Replace("**", "", StringComparison.Ordinal).Trim();

    /// <summary>The text whose citations are numbered in the order they come, and the pieces they name in that order. A citation of
    /// anything but a chosen piece is removed.</summary>
    internal static (string Text, List<int> Cited) Cite(string text, IReadOnlyList<int> useful)
    {
        var cited = new List<int>();
        var shown = References.Replace(text, run =>
        {
            var kept = Numbers(run.Value).Where(useful.Contains).Distinct().ToList();
            foreach (var piece in kept) if (!cited.Contains(piece)) cited.Add(piece);
            if (kept.Count == 0) return "";
            var marks = string.Concat(kept.Select(piece => "[" + (cited.IndexOf(piece) + 1).ToString(CultureInfo.InvariantCulture) + "]"));
            return run.Index == 0 || text[run.Index - 1] == '\n' ? marks : " " + marks;
        });
        return (shown.Trim(), cited);
    }

    /// <summary>The words of what each citation supports: the text since the citation before it.</summary>
    internal static HashSet<string> WordsCiting(string text, int number)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        var from = 0;
        foreach (Match run in References.Matches(text))
        {
            if (Numbers(run.Value).Contains(number)) words.UnionWith(TicketLibraryResolutionService.RelaisContentWords(text[from..run.Index]));
            from = run.Index + run.Length;
        }
        return words;
    }

    private static IEnumerable<int> Numbers(string text) => Number.Matches(text).Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture));

    // What a technician would copy or type, from the widest form to the plainest. A form claims its place: « C:\Temp\7 » is one path.
    private static readonly Regex[] Precise =
    [
        new(@"`[^`\n]+`", Options),
        new(@"https?://[^\s«»""]+", Options),
        new(@"(?:\b[A-Za-z]:\\|\\\\|%\w+%|\bHK(?:[A-Z]{1,2}|EY_[A-Z_]+):?\\)[^\s«»"",;()]*", Options),
        new(@"(?<![\w/])/(?:[\w.-]+/)+[\w.-]*", Options),
        new(@"\b[A-Za-z][\w.-]*(?:[ \t]+(?:--?|/)[A-Za-z?][\w:=-]*)+", Options),
        new(@"[\p{L}\d]+(?:[ \t]*\+[ \t]*[\p{L}\d]+)+", Options),
        new(@"[\p{L}\d][^\s>→]*(?:(?:[ \t]*[»""”])?[ \t]*[>→][ \t]*(?:[«""“][ \t]*)?[\p{L}\d][^\s>→,;:.!?»""”)]*)+", Options),
        new(@"\b[\w-]{2,}(?:\.[\w-]+)*\.[a-z]{2,4}\b", Options),
        new(@"\b[A-Z][a-z]{2,}-[A-Z][A-Za-z]{2,}\b", Options),
        new(@"(?<![\p{L}\d])(?=[\p{L}-]*\d)(?=[\d-]*\p{L})[\p{L}\d]+(?:-[\p{L}\d]+)*(?![\p{L}\d])", Options),
        new(@"(?<![\p{L}\d.,])\d+(?:[.,:/]\d+)*(?:[ \t\u00A0]?%|[ \t\u00A0]\p{L}+)?", Options)
    ];
    private static readonly Regex Ordinal = new(@"^\d+(?:er|re|e|ère|ème|nd|nde)$", Options);
    private static readonly Regex Step = new(@"(?m)^[ \t]*\d{1,2}[.)](?=\s)|(?<![\p{L}\d])[1-9][.)](?=\s+\p{L})", Options);

    /// <summary>The paths, commands, menus, codes and values that an answer names and that nothing it was given holds, each an exact slice
    /// of it. They are pointed out, never removed.</summary>
    internal static List<string> Unverified(string text, string known)
    {
        // Citations and the numbers of steps are not values.
        static string Blank(Match m) => new(' ', m.Length);
        var left = Step.Replace(References.Replace(text, Blank), Blank).ToCharArray();
        var held = Fold(known);
        var found = new List<(int At, string Text)>();
        foreach (var form in Precise)
            foreach (Match match in form.Matches(new string(left)))
            {
                var value = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', '»', '"', '”', '\'', '’', ')', ' ');
                if (value.Length == 0 || Ordinal.IsMatch(value)) continue;
                Array.Fill(left, ' ', match.Index, match.Length);
                // A number is looked for without the word that follows it.
                var precise = form == Precise[^1] ? Regex.Match(value, @"^[\d.,:/]*\d").Value : value;
                if (!Holds(held, Fold(precise))) found.Add((match.Index, value));
            }
        return found.OrderBy(f => f.At).Select(f => f.Text).DistinctBy(Fold).Take(6).ToList();
    }

    private static bool Holds(string held, string value)
    {
        for (var at = held.IndexOf(value, StringComparison.Ordinal); at >= 0; at = held.IndexOf(value, at + 1, StringComparison.Ordinal))
            if ((at == 0 || !char.IsLetterOrDigit(held[at - 1])) && (at + value.Length == held.Length || !char.IsLetterOrDigit(held[at + value.Length]))) return true;
        return false;
    }

    // Lower case without accents or quotes, one space between words and none around the sign of a menu or of a combination.
    private static string Fold(string text)
    {
        var folded = new StringBuilder(text.Length);
        foreach (var ch in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark || ch is '«' or '»' or '"' or '“' or '”' or '`') continue;
            folded.Append(ch is '’' ? '\'' : ch is '→' or '›' ? '>' : char.ToLowerInvariant(ch));
        }
        return Regex.Replace(Regex.Replace(folded.ToString(), @"\s+", " "), @" ?([>+]) ?", "$1").Trim();
    }
}

/// <summary>Answers a message from the kept tickets and the sheets of the application, with the local model.</summary>
internal static class RelaisAnswer
{
    private const int Tickets = 3, SheetsBeside = 1, SheetsAlone = 3, OthersCited = 2;
    private const int ProblemCharacters = 240, SolutionCharacters = 520;

    /// <summary>What the model may fail with: the solutions found are then quoted as they are.</summary>
    internal static bool Failed(Exception error) => error is IOException or InvalidOperationException or InvalidDataException or Win32Exception or TimeoutException;

    /// <summary>Writes from numbered pieces the answer to a message. When none is useful, general advice, unless it is not wanted. The thread
    /// is empty for a message that does not continue it; when it continues an answer drawn from pieces, something is always useful.</summary>
    internal static async Task<RelaisWritten> ComposeAsync(RelaisWriter write, IReadOnlyList<string> pieces, bool sheets, bool follow, bool advise,
        string thread, string message, Action<string>? shown, CancellationToken ct)
    {
        Action<string>? Growing(Func<string, string> part)
        {
            if (shown is null) return null;
            var last = "";
            return soFar => { var now = part(soFar); if (now.Length > 0 && now != last) shown(last = now); };
        }
        if (pieces.Count > 0)
        {
            var output = await write(RelaisPrompts.Answer(pieces.Count, follow), RelaisPrompts.AnswerText(pieces, sheets, thread, message), ct,
                Growing(soFar => RelaisAnswerText.Shown(soFar, pieces.Count))).ConfigureAwait(false);
            var (useful, text) = RelaisAnswerText.Split(output, pieces.Count);
            if (useful.Count > 0)
            {
                var (cited, numbers) = RelaisAnswerText.Cite(text, useful);
                return new(cited, numbers.Count > 0 ? numbers : useful.Take(2).ToList());
            }
        }
        if (!advise) return new("", []);
        return new(RelaisAnswerText.Tidy(await write(RelaisPrompts.General, RelaisPrompts.GeneralText(thread, message), ct,
            Growing(RelaisAnswerText.Tidy)).ConfigureAwait(false)), []);
    }

    /// <summary>The vector of a text, or null where the search by meaning is not possible.</summary>
    internal static async Task<byte[]?> VectorAsync(RelaisTalk talk, string text, CancellationToken ct)
    {
        if (talk.Vector is null) return null;
        try { return await talk.Vector(text, ct).ConfigureAwait(false); }
        catch (Exception error) when (Failed(error)) { ct.ThrowIfCancellationRequested(); return null; }
    }

    /// <summary>A part of a ticket, short and without the blank lines that separate the pieces.</summary>
    internal static string Part(string text, int characters) => Regex.Replace(RelaisVectors.Cut(text, characters), @"\s*\n\s*", "\n", RegexOptions.CultureInvariant).Trim();
    internal static string TicketPiece(RelaisTicketView view, bool publicOnly)
    {
        var solution = Part(view.Excerpt, SolutionCharacters);
        return publicOnly ? RelaisPrompts.PublishedPiece(solution) : RelaisPrompts.TicketPiece(RelaisVectors.Flat(view.Document.Seed.Title),
            RelaisVectors.Flat(view.Document.Seed.Category), Part(RelaisTicketView.Description(view.Document), ProblemCharacters), solution);
    }
    internal static string SheetPiece(RelaisSheet sheet) => RelaisPrompts.SheetPiece(sheet.Title, Part(sheet.Answer, SolutionCharacters));

    internal static async Task<RelaisLocalAnswer> AskAsync(TicketLibraryStore store, string installation, string message, RelaisTalk talk, bool publicOnly,
        CancellationToken ct, Action<string>? progress)
    {
        var write = talk.Write!;
        var steps = new List<RelaisLocalStep>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        progress?.Invoke("Je lis votre message");
        var reading = await RelaisReading.ReadAsync(write, message, talk.Thread, ct).ConfigureAwait(false);
        if (reading.Kind == RelaisReading.Vague)
            return new("describe", RelaisPrompts.Vague, []) { Talk = "describe", Steps = [new("Message sans appareil, logiciel ni symptôme : les tickets ne sont pas consultés.")] };
        if (reading.Kind == RelaisReading.Talk)
        {
            var reply = RelaisAnswerText.Tidy(await write(RelaisPrompts.Talk, RelaisPrompts.TalkText(talk.Thread, message), ct, talk.Written is null ? null : soFar => talk.Written(RelaisAnswerText.Tidy(soFar))).ConfigureAwait(false));
            return new("chat", reply.Length > 0 ? reply : RelaisMessage.Prepared(RelaisMessage.Greeting, "greeting", talk.Where, false), [])
            { Talk = RelaisMessage.Greeting, Steps = [new("Message de conversation : les tickets ne sont pas consultés.")] };
        }

        progress?.Invoke("Je cherche");
        var follow = reading.Kind == RelaisReading.FollowUp;
        var vector = await VectorAsync(talk, reading.Meaning(message), ct).ConfigureAwait(false);
        var words = reading.Words(message);
        var ranking = await RelaisSearch.RankAsync(store, installation, words, vector, publicOnly, ct).ConfigureAwait(false);
        steps.Add(new($"Recherche « {RelaisVectors.Flat(words)} » : {Count(ranking.Count, "ticket résolu", "tickets résolus")} {(vector is null ? "par les mots" : "par les mots et par le sens")}."));
        // What the previous answer was drawn from stays first, and then something always is useful.
        var continued = follow ? talk.Cited.Take(2).ToList() : [];
        var order = continued.Where(key => !key.StartsWith(RelaisSheet.Prefix, StringComparison.Ordinal)).Concat(ranking).Distinct().ToList();
        var cases = await RelaisSearch.CasesAsync(store, installation, order, message + " " + reading.Search, Tickets, publicOnly, ct).ConfigureAwait(false);
        var sheets = talk.Sheets.Where(sheet => continued.Contains(sheet.Key)).Concat(await RelaisSheets.RankAsync(store, talk.Sheets, words, vector, ct).ConfigureAwait(false))
            .Distinct().Take(cases.Count > 0 ? SheetsBeside : SheetsAlone).ToList();
        var pieces = cases.Select(c => TicketPiece(c.Ticket, publicOnly)).Concat(sheets.Select(SheetPiece)).ToList();
        steps.Add(new($"Lecture de {Count(cases.Count, "ticket résolu", "tickets résolus")} et de {Count(sheets.Count, "fiche intégrée", "fiches intégrées")}."));

        progress?.Invoke("J’écris");
        var written = await ComposeAsync(write, pieces, sheets.Count > 0, follow && continued.Count > 0, !publicOnly, follow ? talk.Thread : "", message, talk.Written, ct).ConfigureAwait(false);
        steps.Add(new($"Réponse écrite en {RelaisMessage.Seconds(clock.Elapsed)}."));
        if (written.Cited.Count == 0)
            return new("advice", written.Text.Length > 0 ? written.Text : publicOnly ? "Aucune solution publiée ne correspond à cette demande." : RelaisPrompts.NothingFound, [])
            { Mark = written.Text.Length > 0 ? RelaisPrompts.GeneralMark : "", Steps = steps, Examined = cases.Count };

        // One card per citation, in the order of the text: a ticket and those that record the same solution, or a sheet.
        var sources = new List<RelaisSolutionSource>();
        var points = new List<RelaisLocalPoint>();
        var asked = TicketLibraryResolutionService.RelaisContentWords(message + " " + reading.Search);
        foreach (var piece in written.Cited)
        {
            var terms = RelaisAnswerText.WordsCiting(written.Text, points.Count + 1);
            if (terms.Count == 0) terms.UnionWith(asked);
            if (piece > cases.Count)
            {
                var sheet = sheets[piece - cases.Count - 1];
                points.Add(new(sheet.Key, "", []) { Sheet = new(sheet.Title, sheet.Answer) });
                continue;
            }
            var found = cases[piece - 1];
            var group = new[] { found.Ticket }.Concat(found.Also.Take(OthersCited)).Select(view => TicketLibraryRelaisAssistant.Source(view, points.Count, publicOnly)).ToList();
            points.Add(new(group[0].Key, TicketLibraryRelaisAssistant.Passage(group[0].Excerpt, terms), group.Skip(1).Select(s => s.Key).ToList()));
            sources.AddRange(group);
        }
        // Whatever the model read must still be what the library holds, cited or not.
        var read = cases.Select((c, index) => TicketLibraryRelaisAssistant.Source(c.Ticket, index, publicOnly)).Concat(sources).ToList();
        if (!await store.RelaisSourcesCurrentAsync(installation, read, ct, publicOnly).ConfigureAwait(false)) return TicketLibraryRelaisAssistant.Changed();
        steps.Add(new("Sources revérifiées dans la bibliothèque juste avant la réponse."));
        // Without a text, the solutions chosen speak for themselves.
        var known = string.Join('\n', pieces) + "\n" + message + (follow ? "\n" + talk.Thread : "");
        return new(written.Text.Length > 0 ? "written" : "sources", written.Text.Length > 0 ? written.Text : "Voici ce qui a réglé des problèmes proches.", sources)
        {
            Points = points, Unverified = RelaisAnswerText.Unverified(written.Text, known), Continue = points.Select(p => p.SourceKey).Take(2).ToList(),
            Mark = sources.Count == 0 ? RelaisPrompts.SheetsMark : "", Steps = steps, Examined = cases.Count
        };
    }

    private static string Count(int count, string one, string many) => count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? one : many);
}
