using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>Writes one text of the assistant with the local model, and gives it as it grows.</summary>
internal delegate Task<string> RelaisWriter(RelaisWriting writing, string text, CancellationToken ct, Action<string>? written);

/// <summary>The last exchange of a conversation, which the next message may continue: its subject, what was asked and answered, what the
/// answer was drawn from, and all that this subject was answered with. The page keeps it and sends it back; nothing stores it.</summary>
public sealed record RelaisThread(string Subject, string Question, string Answer, IReadOnlyList<string> Cited, IReadOnlyList<string> Said)
{
    // Server-restored provenance only. It is not accepted from or serialized to
    // the browser's conversation thread.
    internal IReadOnlyList<RelaisConversationSource> ConversationSources { get; init; } = [];
    private static readonly IReadOnlySet<string> NoneFollowed = new HashSet<string>(StringComparer.Ordinal);
    /// <summary>The messages of the conversation that a later one already follows from, as the journal tells them.</summary>
    internal IReadOnlySet<string> Followed { get; init; } = NoneFollowed;
    /// <summary>The messages to which the next exchange is tied: the last answer, while a conversation goes on. The journal reaches the others
    /// through it, for the rights of today as for an erasure. Tied to every message, an exchange would be checked again along each of the ways
    /// that lead to it, and they double with every exchange.</summary>
    internal IEnumerable<RelaisConversationSource> ConversationHeads => ConversationSources.Where(message => !Carries(message.Key));
    /// <summary>Whether what is tied to the last messages is tied to this one through them.</summary>
    internal bool Carries(string key) => Followed.Contains(key) || RelaisConversationSource.AnswerTo(key) is { } answer
        && (Followed.Contains(answer) || ConversationSources.Any(message => message.Key == answer));
    /// <summary>How many exchanges of the conversation follow each other up to the last one.</summary>
    internal int Exchanges { get; init; }
    /// <summary>Whether the history kept back a part of what it restored, because it was erased or corrected.</summary>
    internal bool Withheld { get; init; }
    // Only an in-process public answer can attest its exact sources and thread text.
    internal Provenance? PublicSources { get; init; }
    internal sealed record Provenance(string Installation, RelaisThread Value, IReadOnlyList<RelaisSolutionSource> Tickets, IReadOnlyList<RelaisSheet> Sheets);
    internal const int SubjectCharacters = 140, QuestionCharacters = 200, AnswerCharacters = 600, Keys = 24;
    /// <summary>The question this subject started with: what worked is worth that one, not « toujours pareil ». No model reads it.</summary>
    public string Root { get; init; } = "";
    public IReadOnlyList<string> Shown { get; init; } = [];

    internal static IReadOnlyList<string> ShownKeys(IEnumerable<string> keys)
    {
        var tickets = keys.Where(RelaisAnswer.IsTicket).Distinct().Take(3).ToList();
        return tickets.Count <= 2 ? tickets : [];
    }

    /// <summary>The exchange after an answer. A new subject forgets what the one before was answered with.</summary>
    internal static RelaisThread After(RelaisThread? continued, string subject, string question, string answer, IEnumerable<string> cited)
    {
        var keys = cited.ToList();
        return new(RelaisVectors.Cut(subject, SubjectCharacters), RelaisVectors.Cut(question, QuestionCharacters), Kept(answer), keys,
            (continued?.Said ?? []).Concat(keys).Distinct().TakeLast(Keys).ToList())
        { Root = continued is { IsOpen: false, Root.Length: > 0 } ? continued.Root : RelaisVectors.Cut(question, QuestionCharacters) };
    }
    /// <summary>The exchange that the page sends back while the history holds the same conversation. Only the page knows the breakdown it began
    /// with and the tickets it was answered with: without them « ça n’a pas suffi » is a search for « suffi ». The history knows what was
    /// erased, and the page does not bring it back.</summary>
    internal static RelaisThread Resumed(RelaisThread? sent, RelaisThread history)
    {
        if (sent is not { Question.Length: > 0 }) return history;
        static string Flat(string text) => DashboardService.Normalize(text);
        bool Holds(string role, Func<string, bool> same) => history.ConversationSources.Any(event_ => event_.Role == role && same(event_.Text));
        var erased = history.Withheld && !(Holds("user", text => Flat(RelaisVectors.Cut(text, QuestionCharacters)) == Flat(sent.Question))
            && Holds("assistant", text => Flat(Kept(text)).StartsWith(Flat(sent.Answer), StringComparison.Ordinal)));
        return erased ? history : sent with { ConversationSources = history.ConversationSources, Followed = history.Followed, Exchanges = history.Exchanges };
    }
    internal static string Kept(string answer) => RelaisVectors.Cut(RelaisAnswerText.Uncited(RelaisPrompts.Offered(answer)), AnswerCharacters);

    /// <summary>A message that named nothing was asked for more.</summary>
    internal bool IsOpen => Subject == RelaisPrompts.VagueSubject;
    /// <summary>Whether an answer is made of the words of the last one.</summary>
    internal bool Repeats(string answer)
    {
        static string Normalized(string text) => TicketLibraryResolutionService.RelaisNormalize(RelaisVectors.Flat(text.Replace('’', '\'')));
        var offered = RelaisAnswerText.Uncited(RelaisPrompts.Offered(answer));
        return Answer.Length > 0 && offered.Length <= AnswerCharacters && Normalized(Answer) == Normalized(offered);
    }
    /// <summary>The exchange as the model reads it.</summary>
    internal string Text => (Subject.Length > 0 ? "Sujet : " + Subject + "\n" : "") + "Question : " + Question + "\nRéponse : " + Answer;
}

/// <summary>What is answered: a message, the exchange it continues if it does, and whether it says that the answer did not help.</summary>
internal sealed record RelaisAsked(string Message, RelaisThread? Thread = null, bool Failed = false)
{
    private static readonly Regex Asking = new(@"\?\s*$|^\s*(?:et\s+)?(?:c['’]est\s+où|où|comment|pourquoi|quel(?:le)?s?|combien|est-ce)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Something was already cited for this subject.</summary>
    internal bool Again => Thread is { Said.Count: > 0 };
    /// <summary>What was cited for this subject and is not brought back by a message that asks nothing.</summary>
    internal IReadOnlyList<string> Told => Thread is null || Asking.IsMatch(Message) ? [] : Thread.Said;
    /// <summary>What the application says where nothing answers: whether something was offered before changes it.</summary>
    internal string Unknown => Thread is { IsOpen: false, Answer.Length: > 0 } ? RelaisPrompts.UnknownAgain : RelaisPrompts.Unknown;
    internal string WithoutProof(int nearCount) => nearCount > 0 ? RelaisPrompts.Near : Unknown;
}

/// <summary>What a message is, as the local model read it: its kind, what it names, the search it calls for, whether it says that the
/// previous answer did not help, and whether it asks for that answer told again.</summary>
internal sealed record RelaisReading(string Kind, string Subject, string Search, bool Failed = false, bool Retold = false)
{
    internal const string Talk = "conversation", Question = "recherche", FollowUp = "suite", Vague = "vague";
    /// <summary>The one ticket named just before that the message is still about.</summary>
    internal string? Ticket { get; init; }
    /// <summary>The model read a message that continues and asks something, before its words were compared with those of the exchange.</summary>
    internal bool Continues { get; init; }

    internal static async Task<RelaisReading> ReadAsync(RelaisWriter write, string message, RelaisThread? thread, CancellationToken ct,
        RelaisDocumentRecall? documents = null, bool reads = false)
    {
        // A source the operator explicitly names cannot turn into small talk or be replaced by a model rewrite.
        if (RelaisAttribution.ReferencedIds(message).Count > 0) return new(Question, "", message);
        if (thread is { IsOpen: false } && RelaisAttribution.ContinuesTicket(message)
            && (thread.Cited.Any(RelaisAnswer.IsTicket) || LastRequestedId(thread) is not null))
            return new(FollowUp, "", ScopedTicketQuestion(message, thread));
        var available = documents is not null && await documents.AnyAsync(ct).ConfigureAwait(false);
        var prompt = (reads, available) switch
        {
            (true, true) => thread is null ? RelaisPrompts.UnderstandDocuments : RelaisPrompts.UnderstandDocumentsThread,
            (true, false) => thread is null ? RelaisPrompts.Understand : RelaisPrompts.UnderstandThread,
            (false, true) => thread is null ? RelaisPrompts.UnderstandJsonDocuments : RelaisPrompts.UnderstandJsonDocumentsThread,
            _ => thread is null ? RelaisPrompts.UnderstandJson : RelaisPrompts.UnderstandJsonThread
        };
        var reading = From(await write(prompt, RelaisPrompts.UnderstandText(thread, message), ct, null).ConfigureAwait(false), message, thread, reads);
        // A small model may still call a question outside IT a conversation. An original passage that actually matches it
        // keeps that question on the retrieval path; courtesy alone never reads the document store.
        if (available && reading.Kind is Talk or Vague && RelaisMessage.Read(message).Kind != RelaisMessage.Social
            && (await documents!.SearchAsync(message, null, ct).ConfigureAwait(false)).Any(match => match.Certain))
            return new(Question, "", message);
        // Small talk is short. Where only a source may answer, a long question is searched before it is said to have no answer.
        if (reading.Kind == Talk && reads && RelaisChatPolicy.StrictEvidence && message.TrimEnd().EndsWith('?') && !ToAssistant.IsMatch(message)
            && message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length > RelaisThresholds.ShortMessage) return new(Question, "", message);
        return reading;
    }

    private static string? LastRequestedId(RelaisThread thread)
    {
        var ids = RelaisAttribution.ReferencedIds(thread.Question);
        if (ids.Count == 0 && RelaisAttribution.ContinuesTicket(thread.Question)) ids = RelaisAttribution.ReferencedIds(thread.Root);
        return ids is [var id] ? id : null;
    }

    /// <summary>« Et l’accès a-t-il été rétabli ensuite ? » asks about the one ticket the operator named just before, whatever the model read.</summary>
    internal static string? ContinuedTicket(string message, RelaisThread? thread) =>
        thread is { IsOpen: false } && (RelaisAttribution.FollowsOn(message) || RelaisAttribution.StaysOn(message, thread.Question)) ? LastRequestedId(thread) : null;

    /// <summary>« Qui a validé le bon de commande ? » names something new that may belong to that ticket or leave it. The words decide where they
    /// can; where they leave a doubt, the model is asked that alone. What is no question (« l’écran reste noir ») must first read as a continuation.</summary>
    internal async Task<RelaisReading> FollowAsync(RelaisWriter write, string message, RelaisThread? thread, bool publicOnly, CancellationToken ct)
    {
        var ticket = ContinuedTicket(message, thread);
        if (ticket is null && !publicOnly && thread is { IsOpen: false } && (message.TrimEnd().EndsWith('?') || this is { Kind: FollowUp, Failed: false })
            && !RelaisAttribution.Leaves(message) && !RelaisAttribution.ContinuesTicket(message) && LastRequestedId(thread) is { } last)
        {
            // After « Et la cause ? », the question that named the ticket still says what it is about.
            var before = thread.Root.Length > 0 && thread.Root != thread.Question && RelaisAttribution.ReferencedIds(thread.Root) is [var root] && root == last
                ? thread.Root + "\n" + thread.Question : thread.Question;
            if ((await write(RelaisPrompts.SameTicket, RelaisPrompts.SameTicketText(before, message), ct, null).ConfigureAwait(false)).Trim().StartsWith("oui", StringComparison.OrdinalIgnoreCase)) ticket = last;
        }
        // Neither a failure nor small talk that the model read takes a question off the ticket it follows.
        return ticket is null ? this : this with { Ticket = ticket, Failed = false, Retold = false, Kind = Kind is Talk or Vague ? Question : Kind };
    }
    /// <summary>The question with the ticket it is about, as its passages are attributed.</summary>
    internal string Scoped(string message, RelaisThread? thread) => Ticket is { } id ? "Ticket #" + id + ". " + message : ScopedTicketQuestion(message, thread);

    // A refusal cites no source. The operator may still ask a different question about that same explicitly named ticket.
    internal static string ScopedTicketQuestion(string message, RelaisThread? thread) =>
        thread is { IsOpen: false, Cited.Count: 0 } && RelaisAttribution.ContinuesTicket(message)
        && RelaisAttribution.ReferencedIds(message).Count == 0 && LastRequestedId(thread) is { } id
            ? "Ticket #" + id + ". " + message : message;

    /// <summary>At the start of a conversation, a message that names something is searched and nothing is continued. Later, nothing is
    /// vague, and words tell whether the subject changes. What cannot be read is searched as it was typed.</summary>
    internal static RelaisReading From(string output, string message, RelaisThread? thread, bool reads = false)
    {
        string kind = "", subject = "", search = "", failed = "";
        int first = output.IndexOf('{'), last = output.LastIndexOf('}');
        if (reads)
        {
            output = output.Trim();
            if (output == Talk || output == Vague && thread is null) kind = output;
            else
            {
                const string pattern = @"\A(recherche|suite|échec) \| (" + RelaisPrompts.LineSubject + @") \| (" + RelaisPrompts.LineTitle + @")\z";
                var line = Regex.Match(output, pattern);
                if (!line.Success) return new(Question, "", message);
                (kind, subject, search) = (line.Groups[1].Value, line.Groups[2].Value.Trim(), line.Groups[3].Value.Trim());
                if (thread is null && kind != Question || subject.Length < 2 || search.Length < 3) return new(Question, "", message);
                if (kind == "échec") (kind, failed) = (FollowUp, "oui");
            }
        }
        else if (first >= 0 && last > first)
            try
            {
                using var json = JsonDocument.Parse(output[first..(last + 1)], new() { MaxDepth = 2 });
                string Field(string name) => json.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";
                (kind, subject, search, failed) = (Field("genre"), Field("objet"), Field("recherche"), Field("echec"));
            }
            catch (JsonException) { }
        var named = subject.Length > 0 && !subject.Equals("rien", StringComparison.OrdinalIgnoreCase);
        var continues = kind == FollowUp && (failed != "oui" || message.TrimEnd().EndsWith('?'));
        if (kind is not (Talk or Question or FollowUp or Vague)) return new(Question, "", message);
        if (thread is null && named && kind is Talk or FollowUp) kind = Question;
        else if (thread is null && (kind == FollowUp || kind == Talk && RelaisIncidentIntent.Complains(message))) kind = Vague;
        else if (thread is not null && kind == Vague) kind = FollowUp;
        if (thread is { IsOpen: false } && kind is Question or FollowUp)
        {
            var asked = search.Length > 0 ? search : message;
            // Something is named and nothing of the search was said before: another subject, even when the message has mistakes in it.
            var other = named && !Told(asked).Intersect(Told(thread.Subject + "\n" + thread.Question + "\n" + thread.Answer)).Any();
            if (kind == FollowUp && other) kind = Question;
            // Words of the subject, or something only the thread can have named: the same one.
            else if (kind == Question && !other && (Told(asked.Split('(')[0]).Intersect(Told(thread.Subject)).Count() >= RelaisThresholds.SameSubject
                || named && !Names(message, subject))) (kind, failed) = (FollowUp, "");
            // What is already done did not help.
            if (kind == FollowUp && Already.IsMatch(message) && !message.TrimEnd().EndsWith('?')) failed = "oui";
        }
        var retold = false;
        if (thread is { IsOpen: false } && kind is Talk or FollowUp && message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length <= RelaisThresholds.ShortMessage)
        {
            var other = Another.IsMatch(message);
            retold = !other && thread.Cited.Count > 0 && Simpler.IsMatch(message);
            if (other || retold) (kind, failed, search) = (FollowUp, other ? "oui" : "", thread.Subject.Length > 0 ? thread.Subject : thread.Question);
        }
        return new(kind, named ? subject : "", search, kind == FollowUp && failed == "oui", retold) { Continues = continues };
    }

    /// <summary>What a message goes on with once it closed the subject of the thread: « c’est bon merci, par contre le wifi rame ».</summary>
    internal static string? Next(string message) => Closed.Match(message) is { Success: true } match ? match.Groups[1].Value.Trim() : null;

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled;
    private static readonly Regex Already = new(@"\bd[ée]j[àa]\b", Options);
    // « comment tu fais pour trouver tout ça si vite ? » is about the assistant itself.
    private static readonly Regex ToAssistant = new(@"\b(?:tu|toi|te|vous|votre|vos|ton|ta|tes)\b|\bt['’]", Options);
    // « une autre solution ? », « autrement », « autre chose ? ».
    private static readonly Regex Another = new(@"\bautrement\b|autre (?:solution|moyen|id[ée]e|piste|m[ée]thode|fa[çc]on)|rien d['’ ]?autre|quoi d['’ ]?autre|^\s*(?:et\s+)?autre chose\s*\?*\s*$", Options);
    // « explique », « y’a pas plus simple ? », « j’ai rien compris ».
    private static readonly Regex Simpler = new(@"plus simple|plus clair|simplement|expli(?:que|quer|citer)|r[ée]sume|d[ée]taille|(?:pas|rien) (?:tout )?compris|comprends? (?:pas|rien)|c['’ ]?est[- ][àa][- ]dire", Options);
    // It worked, then another subject: neither a denial before it, nor a question about the answer after it.
    private static readonly Regex Closed = new(@"^\s*(?:(?:ok|bon|oui|super|parfait)[ ,]+)*(?:merci|super|parfait|nickel|top|g[ée]nial|c['’ ]?est (?:bon|r[ée]gl[ée]|ok)|[çc]a (?:marche|fonctionne|roule)(?! (?:pas|plus|toujours|encore|mal))|r[ée]gl[ée])\b"
        + @"(?:(?!\b(?:pas|plus|toujours|encore)\b)[^.!?;:]){0,40}?[,.!;]?\s*(?:par contre|en revanche|sinon|et maintenant|maintenant|autre (?:chose|question|probl[èe]me|souci)|j['’ ]?ai (?:aussi|un autre))\b"
        + @"(?!\s*[,:]?\s*(?:[çc]a|c['’ ]?est|comment|pourquoi|o[ùu]|il|elle)\b)\s*[,:]?\s*(.{6,})$", Options | RegexOptions.Singleline);
    private static IEnumerable<string> Told(string text) => TicketLibraryResolutionService.RelaisContentWords(text).Where(word => word.Length >= RelaisThresholds.ThreadCharacters);
    private static bool Names(string message, string subject)
    {
        static HashSet<string> Said(string text) => TicketLibraryResolutionService.RelaisContentWords(text.Replace("wi-fi", "wifi", StringComparison.OrdinalIgnoreCase).Replace('-', ' '))
            .Where(word => word.Length >= RelaisThresholds.NamedCharacters).ToHashSet(StringComparer.Ordinal);
        var named = Said(subject);
        return named.Count == 0 || named.Overlaps(Said(message));
    }

    /// <summary>The words to search: those of the message and those of its rewording.</summary>
    internal string Words(string message) => Search.Length == 0 || Search == message ? message : message + " " + Search;
    /// <summary>The text whose meaning is searched: once there is a thread, the rewording, which needs none, and what a message that
    /// continues says itself when it says something.</summary>
    internal string Meaning(string message, RelaisThread? thread) => thread is null || Search.Length == 0 ? message
        : Kind == FollowUp && TicketLibraryResolutionService.RelaisQueryTerms(message).Length >= RelaisThresholds.MessageWords ? Search + ". " + message : Search;
}

/// <summary>The sheets read beside the tickets, whether they come first, whether one piece speaks of the problem of the message for certain
/// or holds what it names exactly, and how close are the closest ticket read and the first sheet, read or not.</summary>
internal sealed record RelaisBeside(IReadOnlyList<RelaisSheet> Sheets, bool First, bool Certain, bool Precise, double? Ticket, double? Closest)
{
    /// <summary>Only the first sheet makes the answer certain: an answer quoted as it is written starts with it.</summary>
    internal bool SheetSure { get; init; }
}

/// <summary>How a message was answered, in figures: nothing of what was asked, read or written. The test bench reports them.</summary>
internal sealed class RelaisFigures
{
    internal const string General = "conseil général";

    /// <summary>What the model took the message for, and whether it says that the previous answer did not help.</summary>
    public string Kind { get; set; } = "";
    public bool Failed { get; set; }
    /// <summary>Whether the meaning was searched, and how close are the closest ticket of all, the closest one read and the first sheet.</summary>
    public bool Vectors { get; set; }
    public double? Closest { get; set; }
    public double? Ticket { get; set; }
    public double? Sheet { get; set; }
    /// <summary>The closest ticket of all is close enough to be read; a ticket holds what the message names exactly; one piece speaks of
    /// the problem for certain.</summary>
    public bool Reached { get; set; }
    public bool Precise { get; set; }
    public bool Certain { get; set; }
    /// <summary>The tickets and the sheets read by the model, the pieces it kept, and what the answer comes from.</summary>
    public int Tickets { get; set; }
    public int Sheets { get; set; }
    public int Documents { get; set; }
    public int Kept { get; set; }
    public string Drawn { get; set; } = "";
    public long UnderstandMs { get; set; }
    public long SearchMs { get; set; }
    public long ReadMs { get; set; }
    public long WriteMs { get; set; }
    /// <summary>How long after the start of the turn the passages found were first shown, before the model wrote; null when none were.</summary>
    public long? EarlyMs { get; set; }

    // The figures are made with the talk of the turn: their age is that of the turn.
    private readonly System.Diagnostics.Stopwatch _early = System.Diagnostics.Stopwatch.StartNew();
    /// <summary>Only the first showing counts: a later one replaces passages the person already sees.</summary>
    internal void ShownEarly() => EarlyMs ??= _early.ElapsedMilliseconds;

    internal void Found(bool vectors, RelaisRanking ranking, int tickets, RelaisBeside beside)
    {
        (Vectors, Closest, Reached) = (vectors, ranking.Meaning.Count > 0 ? ranking.Closest : null, ranking.Meaning.Count > 0 && ranking.Reads(ranking.Closest, Failed));
        (Ticket, Sheet, Precise, Certain, Tickets, Sheets) = (beside.Ticket, beside.Closest, beside.Precise, beside.Certain, tickets, beside.Sheets.Count);
    }
    internal void Retold(int tickets, int sheets, int documents = 0)
    {
        (Tickets, Sheets, Documents) = (tickets, sheets, documents);
        Wrote(tickets, sheets, false, documents);
    }
    internal void Wrote(int tickets, int sheets, bool advice, int documents = 0)
    {
        Kept = tickets + sheets + documents;
        Drawn = documents > 0 ? tickets + sheets > 0 ? "documents et autres sources" : "documents"
            : tickets > 0 && sheets > 0 ? "tickets et fiche" : tickets > 0 ? "tickets" : sheets > 0 ? "fiche" : advice ? General : "";
    }
}

/// <summary>An answer the model wrote: its text, where <c>[n]</c> names the n-th piece cited, and the numbers of those pieces. Without
/// any piece, the text is general advice, and there is none of what the model does not know.</summary>
internal sealed record RelaisWritten(string Text, IReadOnlyList<int> Cited);

/// <summary>What the model writes, made into what is shown: its choice of pieces consumed, its citations numbered as they come, and what no
/// piece holds told apart.</summary>
internal static class RelaisAnswerText
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private const string Choice = "Utiles", Knowledge = "Connu";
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

    /// <summary>The advice that follows the first line, which is never shown: nothing when the model does not know the subject, or not yet.</summary>
    internal static string Advice(string written)
    {
        if (!written.StartsWith(Knowledge, StringComparison.Ordinal) && !Knowledge.StartsWith(written, StringComparison.Ordinal)) return Tidy(written);
        var line = written.IndexOf('\n');
        return line < 0 ? "" : Tidy(written[(line + 1)..]);
    }

    /// <summary>A text without what a model adds to it: a label of its pieces, bold marks.</summary>
    internal static string Tidy(string text) => Label.Replace(text, "", 1).Replace("**", "", StringComparison.Ordinal).Trim();
    // « Aucun » said again alone, under a choice that says otherwise.
    private static readonly Regex NoneAgain = new(@"\A\s*aucun\s*[.:]?\s*\n+", Options | RegexOptions.IgnoreCase);

    // What a model writes for a citation instead of « [1] »: « (cas 1 et 2) », « (1, 3) », « le ticket 2 », « Fiche [4] : … », « … droits. 3 ».
    private const string Kind = @"(?:cas|tickets?|fiches?(?:[ ]générales?)?|sources?|n°)", Digits = @"([1-9](?:\s*(?:,|;|/|et)\s*(?:(?:cas|tickets?|fiches?)\s*)?[1-9])*)";
    private const RegexOptions Loose = Options | RegexOptions.IgnoreCase | RegexOptions.Multiline;
    private static readonly Regex InParentheses = new(@"\s*\(\s*(?:(?:les?|voir|cf\.?)\s+)?(?:" + Kind + @"\s*)?" + Digits + @"\s*\)(?=[\s.,;:!?]|$)", Loose);
    private static readonly Regex Named = new(@"(?<=\b(?:cas|tickets?|fiches?(?:[ ]générales?)?))\s+" + Digits + @"\b(?!\s*(?:fois|min|sec|jour|h\b|%|[.,]\d))", Loose);
    private static readonly Regex Heading = new(@"^(\s*(?:[-•*]\s*)?)(?:cas|ticket|fiche)\s+(\[[1-9]\])\s*[:.–-]\s*(.+)$", Loose);
    private static readonly Regex AfterStop = new(@"(?<=[.!?…])\s+" + Digits + @"\.?\s*$", Loose);
    private static readonly Regex Lonely = new(@"^[ \t]*" + Digits + @"\.?[ \t]*$", Loose);
    private static readonly Regex OnlyCited = new(@"^\s*(?:[1-9][.)]?\s*)?((?:\[[\d,;\s]+\]\s*)+)$", Options);
    private static readonly Regex AfterQuestion = new(@"\?\s*(?:(?:ou|et|,)?\s*\[[\d,;\s]+\]\s*)+$", Loose);
    private static readonly Regex CommaBefore = new(@"\s*,\s*(?=(?:\[[\d,;\s]+\]\s*)+(?:[.!?…]|$))", Loose);

    /// <summary>An answer whose every citation is written « [1] », in the line it supports. A question has none.</summary>
    internal static string Uniform(string text, int pieces)
    {
        string Listed(Match match)
        {
            var numbers = Numbers(match.Groups[1].Value).Where(n => n <= pieces).Distinct().ToList();
            return numbers.Count > 0 ? " " + string.Concat(numbers.Select(n => "[" + n.ToString(CultureInfo.InvariantCulture) + "]")) : match.Value;
        }
        string AllListed(Match match) => Numbers(match.Groups[1].Value).All(n => n <= pieces) ? Listed(match) : match.Value;
        if (pieces > 0) text = NoneAgain.Replace(text, "");
        text = Lonely.Replace(AfterStop.Replace(Named.Replace(InParentheses.Replace(text, Listed), AllListed), Listed), match => Listed(match).Trim());
        text = Heading.Replace(text, match => match.Groups[1].Value + (References.IsMatch(match.Groups[3].Value) ? match.Groups[3].Value : match.Groups[3].Value.TrimEnd() + " " + match.Groups[2].Value));
        var lines = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            if (OnlyCited.Match(line) is not { Success: true } alone) { lines.Add(line.TrimEnd()); continue; }
            var before = lines.FindLastIndex(l => l.Length > 0);
            if (before >= 0 && !lines[before].EndsWith(']')) lines[before] += " " + alone.Groups[1].Value.Trim();
        }
        return Regex.Replace(Once(CommaBefore.Replace(AfterQuestion.Replace(string.Join('\n', lines), "?"), " ")), @"\n{3,}", "\n\n").Trim();
    }

    // A sentence starts with a capital after the stop, or the citation, of the one before.
    private static readonly Regex Between = new(@"(?<=[.!?…\]])\s+(?=[A-ZÀ-Ý])", Options);
    private static readonly Regex Word = new(@"\w{" + RelaisThresholds.SentenceCharacters.ToString(CultureInfo.InvariantCulture) + ",}", Options);
    private static readonly Regex Ending = new(@"(?:\s*" + Reference + @")*\s*([.!?…]?)\s*$", Options);
    private static readonly Regex OnlyStep = new(@"^\s*(?:\d{1,2}[.)]|[-•*])$", Options);
    private sealed record Sentence(HashSet<string> Words, List<int> Cited, string Text)
    {
        public bool Joined { get; set; }
    }

    /// <summary>Whether two sets of words have at least this share of them in common.</summary>
    internal static bool Alike(HashSet<string> one, HashSet<string> other, double share)
    {
        var common = one.Count(other.Contains);
        return common > 0 && common >= share * (one.Count + other.Count - common);
    }

    private static Sentence Said(string part) => new(Word.Matches(References.Replace(part, " ").ToLowerInvariant()).Select(m => m.Value).ToHashSet(StringComparer.Ordinal),
        References.Matches(part).SelectMany(run => Numbers(run.Value)).Distinct().ToList(), part);
    private static readonly Lazy<IReadOnlyList<HashSet<string>>> Instructed = new(() => RelaisPrompts.AnswerLines.SelectMany(line => Between.Split(line)).Select(part => Said(part).Words).Where(words => words.Count >= RelaisThresholds.SentenceWords).ToList());

    // A sentence said again with nearly the same words is said once, with the citations of both. One of the instructions is not an answer.
    private static string Once(string text)
    {
        var said = new List<Sentence>();
        var lines = new List<List<Sentence>>();
        foreach (var line in text.Split('\n'))
        {
            var kept = new List<Sentence>();
            var parts = Between.Split(line);
            foreach (var part in parts)
            {
                var sentence = Said(part);
                if (sentence.Words.Count >= RelaisThresholds.SentenceWords && Instructed.Value.Any(words => sentence.Words.IsSubsetOf(words) && Alike(words, sentence.Words, RelaisThresholds.SameSentence))) continue;
                if (sentence.Words.Count >= RelaisThresholds.SentenceWords && said.Find(s => Alike(s.Words, sentence.Words, RelaisThresholds.SameSentence)) is { } twin)
                {
                    var more = sentence.Cited.Except(twin.Cited).ToList();
                    twin.Cited.AddRange(more);
                    twin.Joined |= more.Count > 0;
                }
                else { said.Add(sentence); kept.Add(sentence); }
            }
            if (kept.Count == parts.Length || kept.Any(s => !OnlyStep.IsMatch(s.Text))) lines.Add(kept);
        }
        static string Written(Sentence sentence) => !sentence.Joined ? sentence.Text : Ending.Replace(sentence.Text,
            end => " " + string.Concat(sentence.Cited.Select(n => "[" + n.ToString(CultureInfo.InvariantCulture) + "]")) + end.Groups[1].Value, 1);
        return string.Join('\n', lines.Select(line => string.Join(' ', line.Select(Written))));
    }

    private const int ToldCharacters = 4000;
    private static readonly Regex StepBreak = new(@"(?<=[.!?])[^\S\r\n]+(?=[A-ZÉÈÀ0-9«`])|[\r\n]+", Options);
    private static readonly Regex StepMarker = new(@"(?<!\S)(\d+)[.)](?=[^\S\r\n])", Options);
    private static readonly Regex StepNumber = new(@"^\d+[.)]\s+", Options);
    private static readonly Regex Bracketed = new(@"\[(\d{1,2})\]", Options);
    private static readonly Regex LiteralOrReference = new("""(?<!`)(?<ticks>`+)(?!`)[\s\S]*?(?:(?<!`)\k<ticks>(?!`)|\z)|(?<fence>~{3,})[\s\S]*?(?:\k<fence>|\z)|"(?:\\.|""|[^"\\\n])*"|(?<![\p{L}\d])'(?:\\.|''|[^'\\\n])*'|(?<![\p{L}\d_$\]\)])\[(?<number>\d{1,2})\]""", Options);

    internal static string SourceLabel(string text) => Bracketed.Replace(text, "($1)");
    private static string SourceText(string text) => LiteralOrReference.Replace(text, match => match.Groups["number"].Success ? "(" + match.Groups["number"].Value + ")" : match.Value);

    private static List<Match> Literals(string text) => LiteralOrReference.Matches(text).Where(match => !match.Groups["number"].Success).ToList();
    internal static bool HasLiteral(string text) => Literals(text).Count > 0;

    /// <summary>The steps of a text, each as it is written: a command or a quoted message is never cut. What looks like a citation in it
    /// is none.</summary>
    internal static List<string> Steps(string text, int limit = ToldCharacters)
    {
        var literals = Literals(text);
        bool Outside(Match cut) => !literals.Any(literal => cut.Index > literal.Index && cut.Index < literal.Index + literal.Length);
        var cuts = StepBreak.Matches(text).Where(Outside).ToList();
        // Inline numbers are markers only when the whole line counts from one, and « le bac 1. Relancer » ends a sentence with its number.
        foreach (var line in StepMarker.Matches(text).Where(Outside).GroupBy(m => text.LastIndexOfAny(['\r', '\n'], m.Index)))
        {
            var before = text.AsSpan(line.Key + 1, line.First().Index - line.Key - 1).TrimEnd();
            var after = text.AsSpan(line.First().Index + line.First().Length).TrimStart();
            var opens = before.IsEmpty || !char.IsLetterOrDigit(before[^1]) || !after.IsEmpty && char.IsLower(after[0]);
            if (opens && line.Count() > 1 && line.Select((m, i) => m.Groups[1].Value == (i + 1).ToString(CultureInfo.InvariantCulture)).All(ok => ok))
                cuts.AddRange(line);
            else if (before.IsEmpty)
                cuts.Add(line.First());
        }
        var steps = new List<string>();
        var start = 0;
        foreach (var cut in cuts.OrderBy(m => m.Index))
        {
            if (!Add(cut.Index)) return steps;
            start = cut.Index + cut.Length;
        }
        if (!Add(text.Length)) return steps;
        var last = steps.FindLastIndex(step => !RelaisAdministrativeClosure.ClosingStep(step));
        if (last >= 0) steps.RemoveRange(last + 1, steps.Count - last - 1);
        return steps;

        bool Add(int end)
        {
            var step = text.AsSpan(start, end - start).TrimEnd();
            if (step.IsEmpty) return true;
            if (start + step.Length > limit)
            {
                const string notice = "La suite se lit dans la source.";
                if (steps.Count == 0) steps.Add(notice);
                else steps[^1] += "\n" + notice;
                return false;
            }
            steps.Add(SourceText(step.TrimStart().ToString()));
            return true;
        }
    }

    /// <summary>A text without its citations.</summary>
    internal static string Uncited(string text) => References.Replace(text, "");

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

    /// <summary>A copied passage keeps every source character, including spaces inside command literals.</summary>
    internal static bool Exact(string text, IReadOnlyList<string> sources)
    {
        var paragraphs = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return paragraphs.Length > 0 && (paragraphs.Length > 1 && Copy(text) || paragraphs.All(Copy));

        bool Copy(string paragraph)
        {
            var cited = References.Matches(paragraph).SelectMany(run => Numbers(run.Value)).Distinct().ToList();
            var plain = Uncited(paragraph).Trim();
            return cited.Count > 0 && cited.All(number => number >= 1 && number <= sources.Count
                && (plain == sources[number - 1] || StepNumber.Replace(plain, "") == sources[number - 1]));
        }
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
        // A single source can be named before the verbatim steps that follow its reference.
        if (from > 0 && number == 1 && References.Matches(text).SelectMany(run => Numbers(run.Value)).All(n => n == number))
            words.UnionWith(TicketLibraryResolutionService.RelaisContentWords(text[from..]));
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
        // What a source adds between parentheses may be left out: « Bluetooth et appareils (Périphériques) > Imprimantes ».
        string[] held = [Fold(known), Fold(Regex.Replace(known, @"\s*\([^()\n]*\)", "", Options))];
        var found = new List<(int At, string Text)>();
        foreach (var form in Precise)
            foreach (Match match in form.Matches(new string(left)))
            {
                var value = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', '»', '"', '”', '\'', '’', ')', ' ');
                if (value.Length == 0) continue;
                Array.Fill(left, ' ', match.Index, match.Length);
                // « 2e étage » is no value, and its digit must not be read alone by the next form.
                if (Ordinal.IsMatch(value)) continue;
                // A number is looked for without the word that follows it.
                var precise = form == Precise[^1] ? Regex.Match(value, @"^[\d.,:/]*\d").Value : value;
                if (!held.Any(h => Holds(h, Fold(precise)))) found.Add((match.Index, value));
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
    internal const int OthersCited = 2;
    private const int ProblemCharacters = 240, SolutionCharacters = 520;
    private static readonly Regex CompleteSelection = new(@"\AUtiles[ \t]*:[ \t]*(?:aucun|[1-9]\d*(?:[ \t]*,[ \t]*[1-9]\d*)*)[ \t]*\z", RegexOptions.CultureInvariant);

    /// <summary>What the model may fail with: the solutions found are then quoted as they are.</summary>
    internal static bool Failed(Exception error) => error is IOException or InvalidOperationException or InvalidDataException or Win32Exception or TimeoutException;

    /// <summary>Writes from numbered pieces the answer to a message; <paramref name="certain"/> tells that one of them speaks of its
    /// problem. When none is useful, general advice, unless it is not wanted.</summary>
    internal static async Task<RelaisWritten> ComposeAsync(RelaisWriter write, IReadOnlyList<string> pieces, bool sheets, bool certain, bool advise,
        RelaisAsked asked, Action<string>? shown, CancellationToken ct, bool documents = false, IReadOnlyList<string>? excerpts = null)
    {
        // Something is always useful to a message that precises what was asked, unless general advice was all that answered it.
        var mayBeNone = asked.Failed || !(certain || asked.Thread is { IsOpen: true } or { Cited.Count: > 0 });
        Action<string>? Growing(Func<string, string> part)
        {
            if (shown is null) return null;
            var last = "";
            return soFar => { var now = part(soFar); if (now.Length > 0 && now != last) shown(last = now); };
        }
        if (pieces.Count > 0)
        {
            var output = await write(RelaisPrompts.Answer(pieces.Count, mayBeNone, documents), RelaisPrompts.AnswerText(pieces, sheets, asked, documents), ct,
                RelaisChatPolicy.StrictEvidence ? null : Growing(soFar => RelaisAnswerText.Shown(soFar, pieces.Count))).ConfigureAwait(false);
            var header = output.TrimStart().Split('\n', 2)[0].TrimEnd();
            if (string.IsNullOrWhiteSpace(output) || ("Utiles".StartsWith(header, StringComparison.Ordinal) || header.StartsWith("Utiles", StringComparison.Ordinal))
                && !CompleteSelection.IsMatch(header)) throw new InvalidDataException("Le modèle local a rendu une réponse vide ou une sélection de sources incomplète.");
            var (useful, text) = RelaisAnswerText.Split(output, pieces.Count);
            if (useful.Count > 0)
            {
                var (cited, numbers) = RelaisAnswerText.Cite(RelaisAnswerText.Uniform(text, pieces.Count), useful);
                if (RelaisChatPolicy.StrictEvidence)
                {
                    var originals = numbers.Select(number => (excerpts ?? pieces)[number - 1]).ToList();
                    // A command is copied to the character; elsewhere a space or an apostrophe written otherwise changes nothing.
                    var accepted = RelaisEvidenceGate.Accept(cited, originals) && (!originals.Any(RelaisAnswerText.HasLiteral) || RelaisAnswerText.Exact(cited, originals));
                    // The operator named several tickets: a partial body cannot drop one of those selected. Otherwise a source that the text
                    // does not use stays out, selected or not.
                    if (output.StartsWith("Utiles", StringComparison.Ordinal) && useful.Count > 1 && (!accepted || useful.Except(numbers).Any())
                        && RelaisAttribution.ReferencedIds(asked.Message).Count > 1) return new("", useful);
                    if (!accepted)
                    {
                        var matched = RelaisEvidenceGate.MatchingReferences(cited, originals);
                        if (matched.Count > 0) return new("", matched.Select(number => numbers[number - 1]).ToList());
                        // A missing selection header must never silently select every piece.
                        return new("", output.TrimStart().StartsWith("Utiles :", StringComparison.OrdinalIgnoreCase) ? useful.Take(2).ToList() : []);
                    }
                }
                return new(Said(cited), numbers.Count > 0 ? numbers : useful.Take(2).ToList());
            }
        }
        if (!advise || RelaisChatPolicy.StrictEvidence) return new("", []);
        var advice = RelaisAnswerText.Advice(await write(RelaisPrompts.General, RelaisPrompts.GeneralText(asked), ct, Growing(RelaisAnswerText.Advice)).ConfigureAwait(false));
        return new(Said(RelaisAnswerText.Cite(RelaisAnswerText.Uniform(advice, 0), []).Text), []);
        // An answer made of the words of the one before says so.
        string Said(string text) => asked.Thread is { } before && before.Repeats(text) ? RelaisPrompts.SameAs(text) : text;
    }

    /// <summary>The answer of a model that does not write: the steps of the first pieces, as they are written. None when no piece surely
    /// speaks of the message; then, where cards are wanted (no meaning to compare, a technician), only the cards of the first ones, as
    /// the application shows without a model.</summary>
    internal static RelaisWritten Quote(IEnumerable<(string Source, IReadOnlyList<string> Steps)> pieces, bool certain, bool cards, RelaisAsked asked,
        int limit = RelaisThresholds.Continued)
    {
        var told = pieces.Select((piece, i) => (Piece: piece, Number: i + 1)).Where(p => p.Piece.Steps.Count > 0).Take(limit).ToList();
        if (told.Count == 0) return new("", []);
        if (!certain && (asked.Failed || asked.Thread is not { Cited.Count: > 0 })) return new("", cards ? told.Select(p => p.Number).ToList() : []);
        var text = RelaisPrompts.StepByStep(told.Select(p => p.Piece));
        return new(asked.Thread is { } before && before.Repeats(text) ? RelaisPrompts.SameAs(text) : text, told.Select(p => p.Number).ToList());
    }

    /// <summary>Shows, before a model that writes under strict evidence, what the application quotes without a model: the steps of the
    /// passages found. Nothing when that quotation would show nothing: no piece sure, or a follow-up to an answer that did not help.</summary>
    internal static void ShowEarly(RelaisTalk talk, IEnumerable<(string Source, IReadOnlyList<string> Steps)> pieces, bool certain, RelaisAsked asked)
    {
        var show = talk.Early;
        if (talk.Quotes || show is null || !RelaisChatPolicy.StrictEvidence) return;
        var quoted = Quote(pieces, certain, false, asked);
        if (quoted.Text.Length == 0) return;
        show(quoted.Text);
        talk.Figures.ShownEarly();
    }

    /// <summary>Under strict evidence the wording of a model is refused unless it copies whole passages. The steps of the pieces it
    /// chose are then quoted as their sources write them, as for a model that does not write. Null when that quotation would show
    /// nothing: the passages are then shown as they are.</summary>
    internal static RelaisWritten? QuoteRefused(RelaisTalk talk, RelaisWritten written, IReadOnlyList<(string Source, IReadOnlyList<string> Steps)> pieces, bool certain, RelaisAsked asked)
    {
        if (talk.Quotes || !RelaisChatPolicy.StrictEvidence || written is not { Text.Length: 0, Cited.Count: > 0 }) return null;
        var chosen = pieces.Select((piece, i) => written.Cited.Contains(i + 1) ? piece : (piece.Source, (IReadOnlyList<string>)[]));
        return Quote(chosen, certain, false, asked, written.Cited.Count) is { Text.Length: > 0 } quoted ? quoted : null;
    }
    private static readonly Regex ReportedStep = new(@"\b(?:quel(?:le)?s?\s+(?:gestes?|actions?|etapes?|manipulations?|consignes?|procedures?|interventions?))\s+(?:les?\s+|la\s+|l['’]|(?:est|sont|a|ont|avait|avaient|etait|etaient)[ -]|(?:indiqu|demand|prescri|preconi|conseill|recommand|consign|document|mention|rapport|decri|not|effectu|realis)\w*)", RegexOptions.CultureInvariant);

    // In a request for the instructions a named record actually contains, the single verified Solution is
    // itself the answer. A claim about a particular unsupported action still carries Unconfirmed.
    internal static bool CanQuoteReportedStep(RelaisAsked asked, RelaisAttributionChoice choice, bool publicOnly, string? verifiedSolution) =>
        !publicOnly && RelaisChatPolicy.StrictEvidence && choice.Exclusive && choice.Unconfirmed.Length == 0
        && !string.IsNullOrWhiteSpace(verifiedSolution) && !RelaisAdministrativeClosure.Only(verifiedSolution)
        && ReportedStep.IsMatch(TicketLibraryResolutionService.RelaisNormalize(asked.Message));

    internal const string Refused = "Rédaction du modèle écartée : elle ne reprenait pas les sources mot pour mot. Étapes citées telles qu’elles sont écrites.";

    /// <summary>Answers a message that asks for nothing to be searched.</summary>
    internal static async Task<string> TalkAsync(RelaisTalk talk, RelaisThread? thread, string message, CancellationToken ct)
    {
        if (RelaisChatPolicy.StrictEvidence)
            return RelaisMessage.Alone(message) is { } courtesy ? RelaisMessage.Fixed(courtesy, talk.Where) : RelaisChatPolicy.Unknown;
        // A model whose answers are quoted does not write a conversation either: the application replies, as without a model.
        if (talk.Quotes)
            return RelaisMessage.Fixed(RelaisMessage.Read(message) is { Kind: RelaisMessage.Social, Courtesy: { Length: > 0 } courtesy } ? courtesy : "capabilities", talk.Where);
        static string Said(string text) => RelaisAnswerText.Tidy(text) is { Length: > 0 } said ? char.ToUpper(said[0], CultureInfo.InvariantCulture) + said[1..] : "";
        var reply = Said(await talk.Write!(RelaisPrompts.Talk, RelaisPrompts.TalkText(thread, message), ct,
            talk.Written is null ? null : soFar => talk.Written(Said(soFar))).ConfigureAwait(false));
        return reply.Length > 0 ? reply : RelaisMessage.Prepared(RelaisMessage.Greeting, "greeting", talk.Where);
    }

    /// <summary>The vectors of texts, or null where the search by meaning is not possible.</summary>
    internal static async Task<byte[][]?> VectorsAsync(RelaisTalk talk, IReadOnlyList<string> texts, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (texts.Count == 0) return null;
        if (talk.Vectors is null) { talk.Meaning.Unavailable("BGE n’est pas disponible pour cette demande."); return null; }
        var input = texts.Select(text => RelaisVectors.Cut(text)).ToArray();
        if (talk.Meaning.QuestionVector(input) is { } cached) return [cached];
        talk.Meaning.Starting();
        try
        {
            var made = await talk.Vectors(input, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (made is null) { talk.Meaning.Unavailable("BGE n’a pas pu calculer le sens des textes.", pending: true); return null; }
            if (made.Length != texts.Count || made.Any(vector => vector is null || vector.Length == 0 || vector.Length != made[0].Length || vector.All(value => value == 0)))
            { talk.Meaning.Unavailable("BGE a renvoyé un résultat incomplet ou illisible.", pending: true); return null; }
            talk.Meaning.Prepared(texts.Count);
            return made;
        }
        catch (Exception error) when (Failed(error)) { ct.ThrowIfCancellationRequested(); talk.Meaning.Unavailable("BGE n’a pas pu terminer cette recherche.", pending: true); return null; }
    }
    /// <summary>The meaning of a request for tickets, or null where nothing can make it.</summary>
    internal static Func<string, CancellationToken, Task<byte[]?>>? Meaning(RelaisTalk talk) => talk.Vectors is null ? null : (text, ct) => VectorAsync(talk, text, ct);
    /// <summary>The title a technician would give the ticket of this request, as the model reads it. Null without a model that reads tickets.</summary>
    internal static Func<CancellationToken, Task<string>>? Title(RelaisTalk talk, string question) => talk.Write is not { } write || !talk.Reads ? null
        : async ct => (await RelaisReading.ReadAsync(write, question, null, ct, reads: true).ConfigureAwait(false)).Search;
    /// <summary>The model as the reader of the tickets found. Anything but « oui » or « non » interrupts the reading.</summary>
    internal static RelaisIncidentIntent.Confirmation? Confirmation(RelaisTalk talk) => talk.Write is not { } write || !talk.Reads ? null : async (question, ticket, again, think, ct) =>
    {
        var (effort, doubt) = RelaisGenerationSettings.TicketRule();
        using var reading = new RelaisGenerationSettings.TicketReading(effort != "off" && (think || double.IsPositiveInfinity(doubt)));
        var said = await write(again ? RelaisPrompts.SameProblemAgain : RelaisPrompts.SameProblem,
            RelaisPrompts.SameProblemText(question, ticket, again), ct, null).ConfigureAwait(false);
        var yes = said.Trim().ToLowerInvariant() switch { "oui" => true, "non" => false, _ => throw new InvalidDataException("Le modèle n’a pas dit si ce ticket décrit le problème.") };
        return new(yes, reading.Preference, reading.Think);
    };

    // Changing the prompt for incident search cannot reopen a settled refusal.
    internal static RelaisIncidentIntent.Confirmation? Remembered(RelaisIncidentIntent.Confirmation? confirm)
    {
        if (confirm is null) return null;
        var read = new Dictionary<(string Question, string Ticket, bool Again), RelaisIncidentIntent.Opinion>();
        var reflections = new Dictionary<string, int>(StringComparer.Ordinal);
        return async (question, ticket, again, think, ct) =>
        {
            var key = (question, ticket, again);
            var used = reflections.GetValueOrDefault(question);
            if (read.TryGetValue(key, out var said) && (!think || said.Thought)) return said with { Cached = true, Reflections = used };
            // A failed attempt also spends one of the question's automatic reflections.
            if (think)
            {
                if (used >= RelaisGenerationSettings.Reflections) return read[key] = new(false, Cached: true, Reflections: used);
                reflections[question] = ++used;
            }
            said = await confirm(question, ticket, again, think, ct).ConfigureAwait(false);
            return read[key] = said with { Reflections = used };
        };
    }

    private static async Task<(List<RelaisCase> Tickets, bool Complete)> ConfirmedAsync(List<RelaisCase> candidates, string question, RelaisIncidentIntent.Confirmation confirm,
        HashSet<string> refused, Func<int, Task<bool>> canReport, CancellationToken ct)
    {
        var read = new RelaisIncidentIntent.Readings<RelaisCase>(question, confirm, refused, ct);
        List<(RelaisCase Item, double? Gap)> recognised;
        var complete = true;
        try
        {
            var clearRefusals = 0;
            var allClear = true;
            for (var i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                var said = await read.AddAsync(candidate, candidate.Ticket.Document).ConfigureAwait(false);
                // A sure « oui » ends the reading: the ones further down are not worth the wait. A narrower one is a doubt, and the reading goes on.
                // A ticket whose solution is only an administrative closure ends it too: it is then shown as describing the problem.
                if (said is { Yes: true, Gap: >= RelaisThresholds.SureGap }) break;
                allClear &= said is { Yes: false, Gap: <= -RelaisThresholds.RereadGap };
                if (allClear && !said.Cached && ++clearRefusals == RelaisThresholds.SolutionRefusals && i + 1 < candidates.Count)
                {
                    // A failed fallback check must not interrupt ticket reading.
                    try { if (await canReport(i + 1).ConfigureAwait(false)) break; }
                    catch (Exception) { ct.ThrowIfCancellationRequested(); }
                }
            }
            recognised = await read.KeptAsync().ConfigureAwait(false);
        }
        catch (Exception) { ct.ThrowIfCancellationRequested(); recognised = read.Accepted(); complete = false; }
        var kept = recognised.Where(r => !RelaisAdministrativeClosure.Only(r.Item.Ticket.Best!)).ToList();
        // A neighbour is proposed only if its own « oui » is sure and nearly as clear as the best one.
        return (kept.Where((r, i) => i == 0 || r.Gap >= RelaisThresholds.SureGap && kept[0].Gap - r.Gap < RelaisThresholds.SimilarGap).Select(r => r.Item).ToList(), complete);
    }

    private static async Task<List<RelaisTicketMention>> SameProblemAsync(List<RelaisTicketMention> near, List<RelaisTicketView> close, string message,
        RelaisIncidentIntent.Confirmation confirm, CancellationToken ct)
    {
        var read = new RelaisIncidentIntent.Readings<RelaisTicketMention>(message, confirm, new(StringComparer.Ordinal), ct);
        try
        {
            for (var i = 0; i < near.Count; i++) await read.AddAsync(near[i], close[i].Document).ConfigureAwait(false);
            return (await read.KeptAsync().ConfigureAwait(false)).Select(r => r.Item).ToList();
        }
        catch (Exception) { ct.ThrowIfCancellationRequested(); return read.Accepted().Select(r => r.Item).ToList(); }
    }

    internal static async Task<byte[]?> VectorAsync(RelaisTalk talk, string text, CancellationToken ct) => (await VectorsAsync(talk, [text], ct).ConfigureAwait(false))?[0];

    /// <summary>A part of a ticket, short and without the blank lines that separate the pieces.</summary>
    internal static string Part(string text, int characters) => Regex.Replace(RelaisVectors.Cut(text, characters), @"\s*\n\s*", "\n", RegexOptions.CultureInvariant).Trim();
    private static string EvidenceForWriter(string original)
    {
        var preview = Part(original, SolutionCharacters);
        if (!RelaisChatPolicy.StrictEvidence || original.Length <= SolutionCharacters) return preview;
        // A clipped preview may omit a condition or the final outcome. The host can quote the original.
        return "Aperçu incomplet. Si cette pièce répond à la question, indiquez son numéro et écrivez seulement [n] sur la ligne suivante pour demander le passage original.\n" + preview;
    }

    internal static string TicketPiece(string title, string category, string problem, string solution, bool publicOnly) => publicOnly
        ? RelaisPrompts.PublishedPiece(EvidenceForWriter(solution))
        : RelaisPrompts.TicketPiece(RelaisVectors.Flat(title), RelaisVectors.Flat(category), Part(problem, ProblemCharacters), EvidenceForWriter(solution));
    internal static string SheetPiece(string title, string answer) => RelaisPrompts.SheetPiece(title, EvidenceForWriter(answer));

    /// <summary>What is read beside the tickets found, from how close each one is: the closest sheet when it is close enough or when that
    /// is not known, and a second where no ticket is close. It comes first when it is clearly closer than they are, unless one holds what
    /// the message names exactly. A piece speaks of the problem of the message when it holds that or is close by its meaning, when the
    /// message says a word that hardly any sheet but the first has in its title, or when the title of a ticket close enough has two words
    /// of the message or of its rewording.</summary>
    internal static RelaisBeside Beside(RelaisAsked asked, string search, IReadOnlyList<(string Title, double? Closeness)> found, bool precise,
        IReadOnlyList<(RelaisSheet Sheet, double? Closeness)> ranked, IReadOnlyList<RelaisSheet> all)
    {
        var tickets = found.Select(f => f.Closeness).ToList();
        var ticket = tickets.Max() ?? 0;
        static string Begun(string word) => word[..Math.Min(word.Length, RelaisThresholds.TitleLetters)];
        var said = TicketLibraryResolutionService.RelaisContentWords(asked.Message + " " + search.Split('(')[0]).Select(Begun).ToHashSet(StringComparer.Ordinal);
        bool Titled(string title) => TicketLibraryResolutionService.RelaisForms(title).Where(word => word.Key.Length >= RelaisThresholds.TitleCharacters || Acronym(word.Value, title))
            .Select(word => Begun(word.Key)).Distinct(StringComparer.Ordinal).Count(said.Contains) >= RelaisThresholds.TitleWords;
        var titled = found.Any(f => f.Closeness >= RelaisThresholds.TitleTells && Titled(f.Title));
        // The operator's own words identify the subject. Neither a model rewrite nor a mention
        // in a remedy may introduce a second product. Preserve separate, explicitly named issues.
        var subjects = TicketLibraryResolutionService.RelaisQueryTerms(asked.Message)
            .Where(term => term.Subject && all.Any(s => s.Topics.Contains(term.Key)))
            .Select(term => term.Key).ToHashSet(StringComparer.Ordinal);
        var left = ranked.Where(s => !asked.Told.Contains(s.Sheet.Key) &&
            (subjects.Count == 0 || s.Sheet.Topics.Overlaps(subjects))).ToList();
        var multiple = subjects.Count != 1 || RelaisAttribution.Alternatives.IsMatch(asked.Message);
        var sheets = left.Take(multiple && ticket < RelaisThresholds.TicketEnough ? RelaisThresholds.Sheets : 1)
            .Where((s, i) => i == 0 ? !(s.Closeness < RelaisThresholds.Sheet) : s.Closeness >= RelaisThresholds.SecondSheet).ToList();
        var sheet = sheets.Count > 0 ? sheets[0].Closeness ?? 0 : 0;
        var ticketSure = precise || titled || ticket >= RelaisThresholds.TicketTells;
        var sheetSure = sheet >= RelaisThresholds.SheetTells || sheets.Count > 0 && RelaisSheets.NamedBy(sheets[0].Sheet, asked.Message, all);
        return new(sheets.Select(s => s.Sheet).ToList(), !precise && sheet >= ticket + RelaisThresholds.SheetAhead && tickets.All(t => t is not null),
            ticketSure || sheetSure, precise, tickets.Max(), left.Count > 0 ? left[0].Closeness : null) { SheetSure = sheetSure && !ticketSure };
    }

    // An acronym has its capitals in text that is not written in capitals throughout.
    private static bool Acronym(string word, string text) => word.Length >= RelaisThresholds.AcronymCharacters && char.IsUpper(word[0])
        && word.All(c => char.IsUpper(c) || char.IsDigit(c)) && text.Any(char.IsLower);

    // A request for several subjects or alternatives must retain the separate procedures, even when
    // their descriptions share the same words. Use the operator's message, never its model rewrite.
    internal static List<RelaisCase> CitationCases(List<RelaisCase> cases, string question, bool publicOnly, IReadOnlyList<string> precise)
    {
        if (cases.Count == 0 || RelaisAttribution.Alternatives.IsMatch(question)) return cases;
        var requested = TicketLibraryResolutionService.RelaisForms(question);
        var subjects = TicketLibraryResolutionService.RelaisQueryTerms(question).Where(term => term.Subject).Select(term => term.Key).ToHashSet(StringComparer.Ordinal);
        CitationMember Match(RelaisTicketView ticket, bool preciseHead)
        {
            var visible = publicOnly ? ticket.Excerpt : ticket.Document.Seed.Title + "\n" + ticket.Excerpt;
            var forms = TicketLibraryResolutionService.RelaisForms(visible);
            var shared = forms.Keys.Where(requested.ContainsKey).ToHashSet(StringComparer.Ordinal);
            var named = shared.Any(key => Acronym(requested[key], question) || Acronym(forms[key], visible));
            // Members of a group share the solution. Only the individual problem can distinguish their subjects.
            var problem = new HashSet<string>(StringComparer.Ordinal);
            if (!publicOnly) problem.UnionWith(ticket.Problem.Where(requested.ContainsKey));
            var subject = problem.Overlaps(subjects) || problem.Any(key => Acronym(requested[key], question)
                || ticket.TitleForms.TryGetValue(key, out var form) && Acronym(form, ticket.Document.Seed.Title));
            var referenced = preciseHead || precise.Contains(ticket.Document.Key) || requested.ContainsKey(ticket.Document.Seed.Ticket.Id);
            return new(ticket, shared, problem, subject, named, referenced);
        }

        var matches = cases.Select(found =>
        {
            var group = found.Also.Prepend(found.Ticket).Select(ticket => Match(ticket, found.Precise && ticket == found.Ticket)).ToList();
            var references = group.Where(member => member.Referenced).ToList();
            var subjectsHere = group.Where(member => member.Subject).ToList();
            var kept = group.Where(member => member.Referenced || !references.Any(other => member.Problem.IsSubsetOf(other.Problem))
                && (member.Subject || !subjectsHere.Any(other => member.Problem.IsSubsetOf(other.Problem))))
                .OrderByDescending(member => member.Referenced).ThenByDescending(member => member.Subject).ToList();
            var selected = new RelaisCase(kept[0].Ticket, kept.Skip(1).Select(member => member.Ticket).ToList(), references.Count > 0);
            return (Case: selected, Words: kept.SelectMany(member => member.Words).ToHashSet(StringComparer.Ordinal),
                Named: kept.Any(member => member.Named), Referenced: selected.Precise);
        }).ToList();
        var namedCases = matches.Where(match => match.Named || match.Referenced).ToList();
        // A second source may substantiate the same component, or an additional detail the first did not cover.
        // Discard only the neighbouring symptom whose entire overlap is already in one named source.
        return matches.Where(match => match.Named || match.Referenced || !namedCases.Any(other => match.Words.IsSubsetOf(other.Words)))
            .Select(match => match.Case).ToList();
    }

    private sealed record CitationMember(RelaisTicketView Ticket, HashSet<string> Words, HashSet<string> Problem, bool Subject, bool Named, bool Referenced);

    /// <summary>What was read, as a step of the answer counts it: « Lecture de 3 tickets résolus et de 1 fiche intégrée ».</summary>
    internal static string Counted(string start, string nothing, params (int Count, string One, string Many)[] parts) => parts.All(p => p.Count == 0) ? nothing
        : start + string.Join(" et de ", parts.Where(p => p.Count > 0).Select(p => Count(p.Count, p.One, p.Many)));

    /// <summary>The words a citation supports, to show the passage of its source that says it.</summary>
    internal static HashSet<string> Supported(string text, int number, string asked)
    {
        var words = RelaisAnswerText.WordsCiting(text, number);
        if (words.Count == 0) words.UnionWith(TicketLibraryResolutionService.RelaisContentWords(asked));
        return words;
    }

    internal static async Task<RelaisLocalAnswer> AskAsync(TicketLibraryStore store, string installation, string message, RelaisTalk talk, bool publicOnly,
        CancellationToken ct, Action<string>? progress, bool broad = false)
    {
        // All readings and the answer share one engine for this question only.
        if (talk.Write is { } write)
        {
            var timedOut = false;
            talk = talk with { Write = async (writing, text, token, written) =>
            {
                token.ThrowIfCancellationRequested();
                if (timedOut) throw new TimeoutException();
                try { return await write(writing, text, token, written).ConfigureAwait(false); }
                catch (TimeoutException) { timedOut = true; throw; }
            } };
        }
        var answer = await AnswerAsync(store, installation, message, talk, publicOnly, ct, progress, broad).ConfigureAwait(false);
        if (publicOnly || !talk.Reads || answer.Thread is null || answer.Similar.Count == 0) return answer;
        return answer with { Thread = answer.Thread with { Shown = RelaisThread.ShownKeys(answer.Similar.Select(ticket => ticket.Key)) } };
    }

    private static async Task<RelaisLocalAnswer> AnswerAsync(TicketLibraryStore store, string installation, string message, RelaisTalk talk, bool publicOnly,
        CancellationToken ct, Action<string>? progress, bool broad)
    {
        var thread = await RelaisDocumentRecall.CurrentThreadAsync(talk, talk.Thread, publicOnly, ct).ConfigureAwait(false);
        if (publicOnly && thread is not null)
        {
            var proof = thread.PublicSources;
            if (proof is null || proof.Installation != installation || (thread with { PublicSources = null }) != proof.Value
                || thread.Cited.Concat(thread.Said).Any(key => !proof.Tickets.Any(source => source.Key == key) && !proof.Sheets.Any(sheet => sheet.Key == key))
                || proof.Sheets.Any(sheet => !talk.Sheets.Any(current => current.Key == sheet.Key && current.Title == sheet.Title && current.Answer == sheet.Answer))
                || !await store.RelaisSourcesCurrentAsync(installation, proof.Tickets, ct, publicOnly: true).ConfigureAwait(false)) thread = null;
        }
        if (thread is not null && RelaisReading.Next(message) is { } next) (message, thread) = (next, null);
        // A greeting or thanks alone need no model.
        if (RelaisMessage.Alone(message) is { } courtesy)
            return new("chat", RelaisMessage.Fixed(courtesy, talk.Where), [])
            { Talk = RelaisMessage.Greeting, Steps = [new("Message de politesse : les tickets ne sont pas consultés.")] };
        var (write, figures) = (talk.Write!, talk.Figures);
        var steps = new List<RelaisLocalStep>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        progress?.Invoke("Je lis votre message");
        var record = !publicOnly && talk.Reads ? RelaisTicketRecord.For(installation, message, thread) : null;
        // An abandoned public thread cannot resolve an unnamed ticket reference.
        var reading = publicOnly && talk.Thread is not null && thread is null && RelaisAttribution.ContinuesTicket(message)
            && RelaisAttribution.ReferencedIds(message).Count == 0 ? new RelaisReading(RelaisReading.Vague, "", "")
            : await RelaisReading.ReadAsync(write, message, thread, ct, publicOnly ? null : talk.Documents, talk.Reads).ConfigureAwait(false);
        var follows = record is not null && record.Applies(reading, message);
        if (!follows && (record is null || !reading.Retold))
            reading = await reading.FollowAsync(write, message, thread, publicOnly, ct).ConfigureAwait(false);
        var fresh = false;
        if (record is not null && (follows || reading.Ticket is not null))
        {
            var result = await record.AnswerAsync(store, installation, message, talk, reading.Ticket is not null, ct).ConfigureAwait(false);
            if (result.Answer is { } answerFromRecord)
            {
                if (!record.Named) reading = reading with { Kind = RelaisReading.FollowUp };
                RelaisJournal.Understood(reading, message);
                figures.Kind = reading.Kind;
                figures.ReadMs = clock.ElapsedMilliseconds;
                return answerFromRecord;
            }
            fresh = result.NewQuestion;
            if (fresh) (thread, reading) = (null, new(RelaisReading.Question, "", message));
            else if (follows) reading = await reading.FollowAsync(write, message, thread, publicOnly, ct).ConfigureAwait(false);
        }
        if (talk.Search && reading.Kind is RelaisReading.Talk or RelaisReading.Vague) reading = reading with { Kind = RelaisReading.Question };
        RelaisJournal.Understood(reading, message);
        (figures.Kind, figures.Failed, figures.UnderstandMs) = (reading.Kind, reading.Failed, clock.ElapsedMilliseconds);
        if (reading.Kind == RelaisReading.Vague)
            return new("describe", RelaisPrompts.Vague, [])
            {
                Talk = "describe", Thread = RelaisThread.After(null, RelaisPrompts.VagueSubject, message, RelaisPrompts.Vague, []),
                Steps = [new("Message sans appareil, logiciel ni symptôme : les tickets ne sont pas consultés.")]
            };
        if (reading.Kind == RelaisReading.Talk)
        {
            var said = await TalkAsync(talk, thread, message, ct).ConfigureAwait(false);
            return new("chat", said, [])
            { Talk = RelaisMessage.Greeting, Searchable = said == RelaisChatPolicy.Unknown, Steps = [new("Message de conversation : les tickets ne sont pas consultés.")] };
        }

        progress?.Invoke("Je cherche");
        var part = System.Diagnostics.Stopwatch.StartNew();
        var asked = reading.Kind == RelaisReading.FollowUp ? new RelaisAsked(message, thread, reading.Failed) : new RelaisAsked(message);
        var sameTicket = !fresh && (RelaisAttribution.ContinuesTicket(message) || reading.Ticket is not null);
        if (reading.Retold && !sameTicket && RelaisAttribution.ReferencedIds(message).Count == 0
            && await RetellAsync(store, installation, talk, asked, publicOnly, ct).ConfigureAwait(false) is { } told) return told;
        var words = reading.Words(message);
        // What the previous answer was drawn from counts for more in what precises it. What did not help is left out.
        var cited = asked.Failed ? [] : asked.Thread?.Cited ?? [];
        var scopedQuestion = reading.Scoped(message, asked.Thread);
        var ids = publicOnly ? [] : RelaisAttribution.ReferencedIds(scopedQuestion);
        var stateOnly = ids.Count > 0 && RelaisNamedTickets.AsksState(message);
        // A state request reads the named tickets directly, outside the usual limit on ranked solutions.
        var direct = stateOnly || ids.Count > RelaisNamedTickets.Listed
            ? ids.Take(RelaisNamedTickets.Listed).Select(id => ObjectIdentity.Key(installation, "Ticket", id)).ToList() : [];
        var vector = direct.Count > 0 ? null : await RelaisRecall.VectorAsync(talk, installation, publicOnly, words, reading.Meaning(message, thread), ct).ConfigureAwait(false);
        var ranking = direct.Count > 0 ? new RelaisRanking(direct, new Dictionary<string, double>(), direct) { OperatorQuestion = scopedQuestion }
            : await RelaisSearch.RankAsync(store, installation, words, vector, publicOnly, ct, cited.Where(IsTicket).ToList(), scopedQuestion, talk.Recall, talk.Meaning).ConfigureAwait(false);
        var previousTickets = thread?.Cited.Where(IsTicket).ToList() ?? [];
        if (direct.Count == 0 && sameTicket && !asked.Failed) ranking = ranking with { Precise = previousTickets.Union(ranking.Precise).ToList() };
        if (direct.Count > 0) steps.Add(new("Lecture des tickets demandés par leur numéro."));
        else steps.Add(new($"Recherche « {RelaisVectors.Flat(words)} » : {Count(ranking.Keys.Count, "ticket résolu", "tickets résolus")} {(ranking.Meaning.Count == 0 ? "par les mots" : "par les mots et par le sens")}."));
        figures.SearchMs = part.ElapsedMilliseconds;
        part.Restart();
        var confirm = !publicOnly && !sameTicket && ids.Count == 0 ? Remembered(Confirmation(talk)) : null;
        var discarded = confirm is not null && !RelaisMessage.NamesTicket(message) ? new List<RelaisCase>() : null;
        var failed = asked.Failed ? asked.Thread!.Said : null;
        var search = message + " " + reading.Search;
        // What is asked of each ticket: the message as it was typed, after the subject that it continues.
        var question = reading.Kind == RelaisReading.FollowUp && reading.Search.Length > 0 ? reading.Search + "\n" + message : message;
        var cases = stateOnly ? await RelaisSearch.CasesAsync(store, installation, direct, message, direct.Count, false, ct, named: ids).ConfigureAwait(false)
            : await RelaisSearch.ReadAsync(store, installation, ranking, search, failed, publicOnly, ct, talk.Rank, discarded, discarded is null ? null : question).ConfigureAwait(false);
        double? Closeness(RelaisCase found) => ranking.Closeness(found.Ticket.Document.Key);
        var members = cases.SelectMany(c => c.Also.Prepend(c.Ticket)).ToList();
        if (!publicOnly && RelaisTurnFacts.Current is { Measuring: true } facts)
        {
            facts.CandidateTickets(members.Select(t => t.Document.Seed.Ticket.Id));
            facts.Instrument("search", members.Count);
        }
        var named = ids.Count == 0 ? null : await RelaisNamedTickets.ReadAsync(store, installation, ids, members, stateOnly, message, ct).ConfigureAwait(false);
        if (named is not null && (stateOnly || named.OnlyMissing))
        {
            var (cards, links) = Cards(stateOnly ? members.Select(view => new Piece("", new(view, []))) : [], (excerpt, _) => excerpt, false);
            if (cards.Count > 0 && !await store.RelaisSourcesCurrentAsync(installation, cards, ct).ConfigureAwait(false))
                return TicketLibraryRelaisAssistant.Changed();
            figures.ReadMs = part.ElapsedMilliseconds;
            figures.Retold(cards.Count, 0, 0);
            return new(cards.Count > 0 ? "sources" : "advice", named.Said, cards)
            {
                Points = links, Similar = named.Shown, SimilarCount = named.Shown.Count, Named = named.Shown.Count > 0, Steps = steps, Examined = cases.Count,
                Thread = RelaisThread.After(asked.Thread, reading.Search.Length > 0 ? reading.Search : message, scopedQuestion, named.Said, links.Select(p => p.SourceKey))
            };
        }
        var attributed = members.Select(t => RelaisAttributionItem.Of(t, publicOnly)).ToList();
        var choice = RelaisAttribution.Choose(RelaisAttribution.ForThread(scopedQuestion, asked.Thread), previousTickets, attributed, talk.Recall, broad);
        var rejected = new HashSet<string>(StringComparer.Ordinal);
        List<(RelaisSheet Sheet, double? Closeness)>? rankedSheets = null;
        List<RelaisDocumentMatch>? matches = null;
        async Task<List<(RelaisSheet Sheet, double? Closeness)>> SheetsAsync() =>
            rankedSheets ??= await RelaisSheets.RankAsync(store, talk.Sheets, words, vector, ct, talk.Recall, talk.Meaning, talk.Rank).ConfigureAwait(false);
        async Task<List<RelaisDocumentMatch>> DocumentsAsync() => matches ??= !publicOnly && talk.Documents is { } library
            ? (await library.SearchAsync(RelaisRecall.Words(talk.Recall, words), vector, ct, talk.Meaning, 3, talk.Rank).ConfigureAwait(false))
                .Where(match => !asked.Told.Contains(match.Source.Key) && !RelaisRecall.Leaves(talk.Recall, match.Source.Key)).ToList() : [];
        List<RelaisCase>? confirmed = null;
        var completed = false;
        if (confirm is not null && discarded is not null && !choice.Exclusive && choice.Unconfirmed.Length == 0 && choice.Excluded.Count == 0)
        {
            var candidates = await RelaisSearch.CandidatesAsync(store, installation, ranking, search, failed, cases, discarded, ct).ConfigureAwait(false);
            // Only rely on the fallback if it can search every remaining ticket and no other source can answer first.
            async Task<bool> CanReportAsync(int next) => !asked.Failed && asked.Thread is null && RelaisChatPolicy.Current?.Audience != "user"
                && candidates.Skip(next).All(c => !ranking.Left.Contains(c.Ticket.Document.Key) && !rejected.Contains(c.Ticket.Document.Key)
                    && RelaisTicketView.Description(c.Ticket.Document).Length > 0)
                && Beside(asked, reading.Search, [], false, await SheetsAsync().ConfigureAwait(false), talk.Sheets).Sheets.Count == 0
                && (await DocumentsAsync().ConfigureAwait(false)).Count == 0;
            (confirmed, completed) = await ConfirmedAsync(candidates, question, confirm, rejected, CanReportAsync, ct).ConfigureAwait(false);
            cases = candidates;
            members = candidates.Select(c => c.Ticket).ToList();
        }
        var quoteConfirmed = confirmed is { Count: > 0 } && RelaisChatPolicy.StrictEvidence;
        List<RelaisCase> evidence;
        if (confirmed is not null) evidence = RelaisSearch.Group(confirmed.Take(RelaisThresholds.SolutionsCited));
        else
        {
            var retainedMembers = !talk.Quotes && !RelaisChatPolicy.StrictEvidence && !choice.Exclusive && !choice.Grounded
                ? members.Where((_, i) => !choice.Excluded.Contains(i)).ToHashSet() : choice.Evidence.Select(i => members[i]).ToHashSet();
            retainedMembers.RemoveWhere(ticket => rejected.Contains(ticket.Document.Key));
            evidence = cases.Select(c => (Case: c, Members: c.Also.Prepend(c.Ticket).Where(retainedMembers.Contains).ToList()))
                .Where(x => x.Members.Count > 0).Select(x => new RelaisCase(x.Members[0], x.Members.Skip(1).ToList(), x.Case.Precise && x.Members[0] == x.Case.Ticket)).ToList();
            if (!broad && (talk.Quotes || RelaisChatPolicy.StrictEvidence)) evidence = CitationCases(evidence, message, publicOnly, ranking.Precise);
            // A closure remains searchable as an incident. It cannot supply a procedure absent from the ticket, and only a question
            // on that ticket's own record reads it: « nous clôturons votre ticket » says nothing of another incident.
            if (!choice.Exclusive || RelaisAdministrativeClosure.RequestsProcedure(message))
                evidence = RelaisAdministrativeClosure.Evidence(evidence);
        }
        var beside = Beside(asked, reading.Search, evidence.Select(c => (publicOnly ? "" : c.Ticket.Document.Seed.Title, Closeness(c))).ToList(), evidence.Any(c => c.Precise),
            choice.Exclusive || quoteConfirmed ? [] : await SheetsAsync().ConfigureAwait(false), talk.Sheets);
        var tickets = evidence.Select(c => new Piece(
            TicketPiece(c.Ticket.Document.Seed.Title, c.Ticket.Document.Seed.Category, RelaisTicketView.Description(c.Ticket.Document), c.Ticket.Excerpt, publicOnly), c));
        var sheets = beside.Sheets.Select(s => new Piece(SheetPiece(s.Title, s.Answer), Sheet: s));
        // A document found before the last ticket readings may have been withdrawn since.
        if (!quoteConfirmed && matches is { Count: > 0 } && !await talk.Documents!.CurrentAsync(matches.Select(m => m.Source), ct).ConfigureAwait(false))
            return RelaisDocumentRecall.Changed();
        var documents = quoteConfirmed || choice.Exclusive ? [] : await DocumentsAsync().ConfigureAwait(false);
        var documentPieces = documents.Select(match => new Piece(RelaisDocumentRecall.Piece(match.Source), Document: match.Source));
        var pieces = documentPieces.Concat(beside.First || talk.Quotes && beside.SheetSure ? sheets.Concat(tickets) : tickets.Concat(sheets)).ToList();
        var certain = beside.Certain || choice.Grounded && evidence.Count > 0 || documents.Any(match => match.Certain);
        steps.Add(new(Counted("Lecture de ", "Rien d’assez proche à lire", (cases.Count, "ticket résolu", "tickets résolus"), (beside.Sheets.Count, "fiche intégrée", "fiches intégrées"), (documents.Count, "passage de document", "passages de documents")) + "."));
        figures.Found(vector is not null, ranking, cases.Count, beside);
        figures.Documents = documents.Count;
        figures.ReadMs = part.ElapsedMilliseconds;
        RelaisJournal.Note("choix", () => new { exclusif = choice.Exclusive, atteste = choice.Grounded, nonConfirme = choice.Unconfirmed,
            lus = members.Select(t => t.Document.Key), retenus = evidence.SelectMany(c => c.Also.Prepend(c.Ticket)).Select(t => t.Document.Key) });
        RelaisJournal.Note("pieces", () => new { pieces = pieces.Select((p, i) => new { n = i + 1, genre = p.Document is not null ? "document" : p.Sheet is not null ? "fiche" : "ticket",
            cle = p.Document?.Key ?? p.Sheet?.Key ?? p.Case!.Ticket.Document.Key, titre = p.Document?.Label ?? p.Sheet?.Title ?? p.Case!.Ticket.Document.Seed.Title, texte = RelaisJournal.Cut(p.Text) }) });
        part.Restart();

        var reportOnly = confirmed is { Count: 0 } && pieces.Count == 0;
        if (!reportOnly && !quoteConfirmed) progress?.Invoke("J’écris");
        // A model that writes would show nothing while it writes under strict evidence: the passages found are shown first.
        if (!quoteConfirmed && !publicOnly && choice.Unconfirmed.Length == 0) ShowEarly(talk, pieces.Select(p => Told(p, publicOnly)), certain, asked);
        var writerFailed = false;
        RelaisWritten written;
        if (choice.Unconfirmed.Length > 0 || reportOnly) written = new("", []);
        else if (quoteConfirmed) written = Quote(pieces.Select(p => Told(p, false, complete: true)), true, false, asked, RelaisThresholds.SolutionsCited);
        else if (talk.Quotes) written = Quote(pieces.Select(p => Told(p, publicOnly)), certain, vector is null && !publicOnly, asked);
        else
        {
            try
            {
                written = await ComposeAsync(write, pieces.Select(p => p.Text).ToList(), beside.Sheets.Count > 0, certain, !publicOnly, asked, talk.Written, ct, documents.Count > 0,
                    pieces.Select(p => p.Document?.Excerpt ?? p.Sheet?.Answer ?? p.Case!.Ticket.Excerpt).ToList()).ConfigureAwait(false);
            }
            catch (Exception error) when (confirmed is not null && cases.Count > 0 && Failed(error))
            {
                // A fresh search without the model would lose the confirmation decisions.
                ct.ThrowIfCancellationRequested();
                talk.Written?.Invoke("");
                written = Quote(pieces.Select(p => Told(p, false)), certain, vector is null, asked);
                writerFailed = true;
            }
        }
        if (documents.Count > 0 && !await talk.Documents!.CurrentAsync(documents.Select(match => match.Source), ct).ConfigureAwait(false))
        {
            talk.Written?.Invoke("");
            return RelaisDocumentRecall.Changed();
        }
        var groundedQuote = false;
        if (written.Cited.Count == 0 && written.Text.Length == 0 && !asked.Failed && evidence.Count > 0
            && (choice.Grounded || CanQuoteReportedStep(asked, choice, publicOnly, evidence.Count == 1 ? evidence[0].Ticket.Excerpt : null)))
        {
            written = Quote(pieces.Select(p => p.Case is null ? ("", (IReadOnlyList<string>)[]) : Told(p, publicOnly)), true, false, asked);
            groundedQuote = written.Cited.Count > 0;
        }
        var refused = QuoteRefused(talk, written, pieces.Select(p => Told(p, publicOnly)).ToList(), certain, asked);
        if (refused is not null) written = refused;
        RelaisJournal.Note("ecriture", () => new { cites = written.Cited, caracteres = written.Text.Length, refusee = refused is not null, citation = quoteConfirmed || talk.Quotes || groundedQuote || writerFailed });
        if (quoteConfirmed) steps.Add(new("Le modèle a reconnu le ticket. Sa solution est citée telle quelle."));
        else if (writerFailed) steps.Add(new("Le modèle n’a pas pu rédiger la réponse. Seules les sources retenues sont proposées."));
        else if (!reportOnly) steps.Add(new(talk.Quotes ? Quoted : groundedQuote || refused is not null ? Refused : $"Réponse écrite en {RelaisMessage.Seconds(clock.Elapsed)}."));
        figures.WriteMs = part.ElapsedMilliseconds;
        var fromSheets = written.Cited.Count(number => pieces[number - 1].Sheet is not null);
        var fromDocuments = written.Cited.Count(number => pieces[number - 1].Document is not null);
        figures.Wrote(written.Cited.Count - fromSheets - fromDocuments, fromSheets, written.Text.Length > 0, fromDocuments);
        RelaisThread After(string answer, IEnumerable<string> cited) => PublicThread(
            RelaisThread.After(asked.Thread, reading.Search.Length > 0 ? reading.Search : message, reading.Ticket is null ? message : scopedQuestion, answer, cited),
            asked.Thread, installation, publicOnly, cases.Concat(evidence).SelectMany(c => c.Also.Prepend(c.Ticket))
                .Select((ticket, i) => TicketLibraryRelaisAssistant.Source(ticket, i, publicOnly)), beside.Sheets);
        if (written.Cited.Count == 0)
        {
            // The model may be wrong about what it left out: the person decides.
            var retained = evidence.Select(c => c.Ticket).ToHashSet();
            // A ticket left out as a solution may still document the symptom. Prefer the retained member of each group.
            var allowedNear = confirmed is null ? choice.Nearby.Select(i => members[i]).Where(t => !rejected.Contains(t.Document.Key)).ToHashSet() : [];
            var close = confirmed is not null ? confirmed.Select(c => c.Ticket).ToList() : publicOnly ? [] : cases.Select(c => c.Also.Prepend(c.Ticket).Where(allowedNear.Contains)
                    .OrderByDescending(retained.Contains).FirstOrDefault()).OfType<RelaisTicketView>()
                .Where(ticket => choice.Exclusive || ranking.Closeness(ticket.Document.Key) >= RelaisThresholds.TicketNear).ToList();
            // Near in meaning is not enough: a ticket shown as close shares at least one distinctive word with the question.
            if (confirmed is null && close.Count > 0 && !choice.Exclusive && choice.Unconfirmed.Length == 0)
            {
                var topic = await RelaisIncidentIntent.TopicAsync(store, installation, message, ct).ConfigureAwait(false);
                close = close.Where(ticket => topic.Touches(TicketLibraryResolutionService.RelaisContentWords(ticket.Document.Seed.Title + " "
                    + RelaisTicketView.Description(ticket.Document) + " " + ticket.Excerpt).Select(RelaisIncidentDescriptions.Key).ToHashSet(StringComparer.Ordinal))).ToList();
            }
            var terms = TicketLibraryResolutionService.RelaisQueryTerms(message).Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
            var near = close.Select(ticket =>
            {
                var mention = TicketLibraryRelaisAssistant.Mention(ticket);
                if (written.Text.Length > 0) return mention;
                var inspected = mention.WithPassages(terms, retained.Contains(ticket) ? ticket.Excerpt : "",
                    RelaisTicketView.Description(ticket.Document), "Description du ticket");
                // For an unsupported action in a specifically requested ticket, the operator can still inspect its actual entry.
                if (choice.Unconfirmed.Length > 0 && choice.Exclusive && !RelaisAdministrativeClosure.Only(ticket.Excerpt)
                    && inspected.Passages.All(p => p.Section != "Rubrique Solution"))
                    inspected = inspected with { Passages = inspected.Passages.Prepend(new RelaisMentionPassage("Rubrique Solution",
                        TicketLibraryRelaisAssistant.Passage(ticket.Excerpt, terms))).ToList() };
                return inspected;
            }).ToList();
            // The confirmed content hash covers both the solution and the description read from this ticket.
            if (near.Any(m => m.Passages.Count > 0) && !await store.RelaisSourcesCurrentAsync(installation,
                close.Select((ticket, i) => TicketLibraryRelaisAssistant.Source(ticket, i, publicOnly)).ToList(), ct, publicOnly).ConfigureAwait(false))
                return TicketLibraryRelaisAssistant.Changed();
            var everywhere = false;
            // Without a verified solution, the tickets that describe the same problem answer the question, open ones included, however it is worded.
            if (reportOnly || confirmed is not { Count: > 0 } && !publicOnly && written.Text.Length == 0 && choice.Unconfirmed.Length == 0 && !choice.Exclusive
                && !asked.Failed && asked.Thread is null && !sameTicket && RelaisAttribution.ReferencedIds(message).Count == 0)
            {
                var leading = cases.Take(1).Select(c => c.Ticket.Document.Key).Union(ranking.Leading).ToList();
                if (confirmed is not null)
                {
                    rejected.UnionWith(ranking.Left);
                    if (failed is not null) rejected.UnionWith(failed);
                }
                if (await RelaisIncidentIntent.ReportedAsync(store, installation, reportOnly ? question : message, ct, talk.Rank, Meaning(talk), confirm, leading,
                    talk.Reads ? _ => Task.FromResult(reading.Search) : null, rejected, asked.Thread,
                    mayCite: reportOnly && completed && asked.Thread is null && !asked.Failed).ConfigureAwait(false) is { } reported)
                {
                    if (reported.Mode == "changed") return reported;
                    if (reported.Sources.Count > 0)
                    {
                        figures.Retold(reported.Sources.Count, 0);
                        return reported with { Steps = [.. steps, .. reported.Steps] };
                    }
                    steps.Add(new("Aucune solution vérifiée : tickets qui décrivent le même problème, quel que soit leur statut."));
                    return reported with { Steps = steps };
                }
                everywhere = confirm is not null;
                // The model reads what is offered as close too: a ticket about something else is not close.
                if (confirm is not null && near.Count > 0) near = await SameProblemAsync(near, close, message, confirm, ct).ConfigureAwait(false);
            }
            var none = choice.Unconfirmed.Length > 0 && (!publicOnly || RelaisAttribution.ReferencedIds(scopedQuestion).Count == 0) ? choice.Unconfirmed
                : written.Text.Length > 0 ? written.Text
                : publicOnly ? "Aucune solution publiée ne correspond à cette demande." : everywhere && near.Count == 0 ? RelaisPrompts.UnknownAnywhere : asked.WithoutProof(near.Count);
            // A ticket asked about by its number is answered for whatever its state, and even when this library does not hold it.
            if (named is { Said.Length: > 0 })
            {
                none += " " + named.Said;
                near = named.Shown.Concat(near.Where(mention => named.Shown.All(shown => shown.Key != mention.Key))).ToList();
                steps.Add(new("Ticket nommé, sans solution à citer : son état et ses propres textes sont montrés."));
            }
            return new("advice", none, [])
            {
                Mark = written.Text.Length > 0 ? RelaisPrompts.GeneralMark(asked.Again) : "", Similar = near, SimilarCount = near.Count, Named = choice.Exclusive && near.Count > 0, Steps = steps, Examined = cases.Count,
                Thread = After(choice.Unconfirmed.Length > 0 ? "" : none, [])
            };
        }

        var (sources, points) = Cards(written.Cited.Select(number => pieces[number - 1]),
            (excerpt, number) => TicketLibraryRelaisAssistant.Passage(excerpt, Supported(written.Text, number, message + " " + reading.Search), coverAnswer: true), publicOnly);
        // Whatever the model read must still be what the library holds, cited or not.
        var read = cases.Concat(evidence).DistinctBy(c => c.Ticket.Document.Key)
            .Select((c, index) => TicketLibraryRelaisAssistant.Source(c.Ticket, index, publicOnly)).Concat(sources).ToList();
        if (!await store.RelaisSourcesCurrentAsync(installation, read, ct, publicOnly).ConfigureAwait(false)) return TicketLibraryRelaisAssistant.Changed();
        steps.Add(new("Sources revérifiées dans la bibliothèque juste avant la réponse."));
        // Without a text, the solutions chosen speak for themselves.
        var known = string.Join('\n', pieces.Select(p => p.Text)) + "\n" + message + "\n" + asked.Thread?.Text;
        var answer = written.Text.Length > 0 ? written.Text : "Voici les passages vérifiés des sources trouvées.";
        if (named is { Said.Length: > 0 }) answer += " " + named.Said;
        var similar = confirmed is null ? named?.Shown ?? [] : confirmed.Where(c => sources.All(s => s.Key != c.Ticket.Document.Key))
            .Select(c => TicketLibraryRelaisAssistant.Mention(c.Ticket)).ToList();
        return new(written.Text.Length > 0 ? "written" : "sources", answer, sources)
        {
            Similar = similar, SimilarCount = similar.Count, Named = named is { Shown.Count: > 0 },
            Points = points, Unverified = quoteConfirmed || talk.Quotes || writerFailed || refused is not null ? [] : RelaisAnswerText.Unverified(written.Text, known), Thread = After(answer, points.Select(p => p.SourceKey)),
            Mark = sources.Count == 0 && fromDocuments == 0 ? RelaisPrompts.SheetsMark(asked.Failed && asked.Again) : "", Steps = steps, Examined = cases.Count + documents.Count
        };
    }

    /// <summary>The step that says why an answer is made of quotations.</summary>
    internal const string Quoted = "Étapes citées telles qu’elles sont écrites : le modèle choisi ne rédige pas.";
    /// <summary>The same passages, when OpenCode writes the answer from them.</summary>
    internal const string Gathered = "Passages vérifiés réunis pour la rédaction.";
    private sealed record Piece(string Text, RelaisCase? Case = null, RelaisSheet? Sheet = null, RelaisDocumentSource? Document = null);

    // A single solved incident recognised by the same reader can supply its own solution, without another model call.
    internal static async Task<RelaisLocalAnswer?> QuoteIncidentAsync(TicketLibraryStore store, string installation, string question,
        RelaisTicketView ticket, CancellationToken ct)
    {
        var piece = new Piece(ticket.Excerpt, new(ticket, []));
        var written = Quote([Told(piece, false, complete: true)], true, false, new(question), RelaisThresholds.SolutionsCited);
        if (written.Cited.Count == 0) return null;
        var (sources, points) = Cards([piece], (excerpt, number) => TicketLibraryRelaisAssistant.Passage(excerpt,
            Supported(written.Text, number, question), coverAnswer: true), false);
        if (!await store.RelaisSourcesCurrentAsync(installation, sources, ct, publicOnly: false).ConfigureAwait(false))
            return TicketLibraryRelaisAssistant.Changed();
        RelaisJournal.Note("pieces", () => new { pieces = new[] { new { n = 1, genre = "ticket", cle = ticket.Document.Key,
            titre = ticket.Document.Seed.Title, texte = RelaisJournal.Cut(piece.Text) } } });
        RelaisJournal.Note("ecriture", () => new { cites = written.Cited, caracteres = written.Text.Length, refusee = false, citation = true });
        return new("written", written.Text, sources)
        {
            Points = points, Thread = RelaisThread.After(null, question, question, written.Text, [ticket.Document.Key]),
            Steps = [new("Un seul ticket retenu après lecture des dossiers. Sa solution a été revérifiée et citée telle quelle.")]
        };
    }

    private static RelaisThread PublicThread(RelaisThread thread, RelaisThread? before, string installation, bool publicOnly,
        IEnumerable<RelaisSolutionSource> tickets, IEnumerable<RelaisSheet> sheets)
    {
        if (!publicOnly) return thread;
        // The continued subject and root can still depend on earlier sources.
        return thread with { PublicSources = new(installation, thread,
            (before?.PublicSources?.Tickets ?? []).Concat(tickets).DistinctBy(source => (source.Key, source.ContentHash, source.ChunkKey, source.Excerpt)).ToList(),
            (before?.PublicSources?.Sheets ?? []).Concat(sheets).DistinctBy(sheet => (sheet.Key, sheet.Title, sheet.Answer)).ToList()) };
    }

    private static (string Source, IReadOnlyList<string> Steps) Told(Piece piece, bool publicOnly, bool complete = false)
    {
        var (source, text) = piece.Document is { } document ? (RelaisDocumentRecall.Told(document), document.Excerpt)
            : piece.Sheet is { } sheet ? (RelaisPrompts.SheetTold(sheet.Title), sheet.Answer)
            : (RelaisPrompts.TicketTold(publicOnly ? "" : RelaisVectors.Flat(piece.Case!.Ticket.Document.Seed.Title), piece.Case!.Ticket.Document.Seed.StatusCode == 6),
                piece.Case!.Ticket.Excerpt);
        return (RelaisAnswerText.SourceLabel(source), complete && piece.Case is { } found
            ? RelaisAnswerText.Steps(RelaisSearch.SolutionText(found.Ticket) ?? text, int.MaxValue) : RelaisAnswerText.Steps(text));
    }

    /// <summary>One card per piece cited, in the order of the text: a ticket and those that record the same solution, or a sheet.</summary>
    private static (List<RelaisSolutionSource> Sources, List<RelaisLocalPoint> Points) Cards(IEnumerable<Piece> cited, Func<string, int, string> quote, bool publicOnly)
    {
        var sources = new List<RelaisSolutionSource>();
        var points = new List<RelaisLocalPoint>();
        foreach (var piece in cited)
        {
            if (piece.Document is { } document)
            {
                points.Add(new(document.Key, quote(document.Excerpt, points.Count + 1), []) { Document = document });
                continue;
            }
            if (piece.Case is not { } found)
            {
                points.Add(new(piece.Sheet!.Key, "", []) { Sheet = new(piece.Sheet.Title, piece.Sheet.Answer) });
                continue;
            }
            var group = found.Also.Take(OthersCited).Prepend(found.Ticket).Select(view => TicketLibraryRelaisAssistant.Source(view, points.Count, publicOnly)).ToList();
            points.Add(new(group[0].Key, quote(group[0].Excerpt, points.Count + 1), group.Skip(1).Select(s => s.Key).ToList()));
            sources.AddRange(group);
        }
        return (sources, points);
    }

    /// <summary>What the previous answer was drawn from, told step by step as it is written: a model that rewords it adds to it.</summary>
    private static async Task<RelaisLocalAnswer?> RetellAsync(TicketLibraryStore store, string installation, RelaisTalk talk, RelaisAsked asked, bool publicOnly, CancellationToken ct)
    {
        var thread = asked.Thread!;
        var keys = thread.Cited.Take(RelaisThresholds.Continued).ToList();
        var cases = await RelaisSearch.CasesAsync(store, installation, keys.Where(IsTicket).ToList(), thread.Question + " " + thread.Subject, keys.Count, publicOnly, ct).ConfigureAwait(false);
        if (RelaisAdministrativeClosure.RequestsProcedure(asked.Message))
            cases = RelaisAdministrativeClosure.Evidence(cases);
        var pieces = new List<Piece>();
        foreach (var key in keys)
            if (cases.FirstOrDefault(c => c.Ticket.Document.Key == key) is { } found) pieces.Add(new(found.Ticket.Best!.Citation.Excerpt, found));
            else if (talk.Sheets.FirstOrDefault(s => s.Key == key) is { } sheet) pieces.Add(new(sheet.Answer, Sheet: sheet));
            else if (!publicOnly && talk.Documents is { } documents && key.StartsWith(RelaisDocumentSource.Prefix, StringComparison.Ordinal)
                && await documents.ReadAsync(key, ct).ConfigureAwait(false) is { } document) pieces.Add(new(document.Excerpt, Document: document));
        if (pieces.Count == 0) return null;
        var (sources, points) = Cards(pieces, (_, _) => "", publicOnly);
        if (!await store.RelaisSourcesCurrentAsync(installation, sources, ct, publicOnly).ConfigureAwait(false)) return TicketLibraryRelaisAssistant.Changed();
        if (pieces.Any(piece => piece.Document is not null) && !await talk.Documents!.CurrentAsync(pieces.Select(piece => piece.Document).OfType<RelaisDocumentSource>(), ct).ConfigureAwait(false)) return RelaisDocumentRecall.Changed();
        var answer = RelaisPrompts.StepByStep(pieces.Select(p => Told(p, publicOnly) with { Steps = RelaisAnswerText.Steps(p.Text) }));
        var tickets = pieces.Count(p => p.Case is not null);
        talk.Figures.Retold(tickets, pieces.Count(piece => piece.Sheet is not null), pieces.Count(piece => piece.Document is not null));
        return new("written", answer, sources)
        {
            Points = points, Thread = PublicThread(RelaisThread.After(thread, thread.Subject, asked.Message, answer, points.Select(p => p.SourceKey)),
                thread, installation, publicOnly, sources, pieces.Select(p => p.Sheet).OfType<RelaisSheet>()), Examined = cases.Count,
            Steps = [new("Étapes reprises telles qu’elles sont écrites dans les sources de la réponse précédente, sans le modèle local."), new("Sources revérifiées dans la bibliothèque juste avant la réponse.")]
        };
    }

    internal static bool IsTicket(string key) => !key.StartsWith(RelaisSheet.Prefix, StringComparison.Ordinal) && !key.StartsWith(RelaisDocumentSource.Prefix, StringComparison.Ordinal)
        && !key.StartsWith(RelaisConversationSource.Prefix, StringComparison.Ordinal) && !key.StartsWith("kbza:", StringComparison.Ordinal);
    private static string Count(int count, string one, string many) => count.ToString(CultureInfo.InvariantCulture) + " " + (count == 1 ? one : many);
}
