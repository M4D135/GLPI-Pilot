using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>A souvenir as it is recalled: what the person typed or what was said, when, and the ticket it is about if any.</summary>
internal sealed record RelaisRecalled(string Id, string Kind, string Text, DateTimeOffset Date, string Ticket = "")
{
    /// <summary>The kind of an earlier exchange: nobody asked to keep it, and it may quote a ticket.</summary>
    internal const string Exchange = "échange passé, non vérifié";
    internal bool Asked => Kind != Exchange;
}

/// <summary>What was kept about a subject: dated, and only what the session still sees. Keeping something is never a tool: the application reads
/// « retiens que … » itself, and asks the person.</summary>
internal delegate Task<IReadOnlyList<RelaisRecalled>> RelaisRecalling(string subject, CancellationToken ct);

/// <summary>A call the model may correct: its text tells it what is wrong, and nothing else.</summary>
internal sealed class RelaisToolException(string message) : Exception(message);

/// <summary>One valid call. Dates are computed here from the period the model names.</summary>
internal sealed record RelaisToolCall(string Tool, string Text = "", string Ticket = "", int Limit = 3, string Category = "", DateOnly? From = null, DateOnly? Until = null,
    string By = "", bool Mine = false, string Document = "", string Conversation = "", string Help = "")
{
    /// <summary>The step shown while it runs.</summary>
    internal string Step => Tool switch
    {
        RelaisTools.InspectLocal => "Je lis la structure de votre copie de travail",
        RelaisTools.ConsultWeb => "Je compare les résultats publics autorisés",
        RelaisTools.Views => "Je repère la vue disponible",
        RelaisTools.Search => "Je cherche « " + RelaisTools.Short(Text) + " »",
        RelaisTools.Read => "Je lis le ticket " + Ticket,
        RelaisTools.Count => Category.Length > 0 ? "Je compte les tickets « " + RelaisTools.Short(Category) + " »" : "Je compte les tickets",
        RelaisTools.Recall => "Je regarde ce que vous avez demandé de retenir",
        RelaisTools.SearchDocuments => "Je cherche dans les documents locaux",
        RelaisTools.ReadDocument => "Je lis un passage de document local",
        RelaisTools.SearchConversations => "Je cherche dans les conversations conservées",
        RelaisTools.ReadConversation => "Je relis une conversation conservée",
        RelaisTools.SearchHelp => "Je cherche dans l’aide publiée de votre portail",
        RelaisTools.ReadHelp => "Je relis un passage d’aide autorisé",
        _ => "Je prépare un aperçu"
    };
}

/// <summary>The tools of the harness: their parameters, and what a call of the model must be before it is run.</summary>
internal static class RelaisTools
{
    internal const string Search = "chercher_tickets", Read = "lire_ticket", Count = "compter_tickets", Recall = "rappeler", Prepare = "preparer_action";
    internal const string SearchDocuments = "chercher_documents", ReadDocument = "lire_document";
    internal const string SearchConversations = "chercher_conversations", ReadConversation = "lire_conversation";
    internal const string InspectLocal = "examiner_selection", ConsultWeb = "lire_recherche_publique", Views = "vues_disponibles";
    internal const string SearchHelp = "chercher_aide", ReadHelp = "lire_aide";
    private const int TextCharacters = 300;
    private static readonly string[] Periods = ["aujourdhui", "hier", "semaine", "semaine_derniere", "mois", "mois_dernier", "annee", "annee_derniere"];
    private static readonly string[] Groups = ["categorie", "mois", "statut"];

    private static readonly RelaisToolDefinition[] All =
    [
        Tool(InspectLocal, "Consulte les numéros et intitulés des colonnes de la sélection, sans accès au disque ni aux cellules.", "{}"),
        Tool(ConsultWeb, "Relit les extraits publics de la seule recherche déjà autorisée. Aucune nouvelle communication réseau.", "{}"),
        Tool(Views, "Consulte les vues disponibles pour ce profil dans GLPI-Pilot.", "{}"),
        Tool(Search, "Cherche les tickets proches d’un problème, actifs ou clos. Un résultat marqué index seul est une piste : lire_ticket est nécessaire avant de citer son contenu.", """{"question":{"type":"string","description":"le problème en quelques mots"}}""", "question"),
        Tool(Read, "Lit un ticket : problème, suivis, solution.", """{"ticket":{"type":"string","description":"numéro du ticket"}}""", "ticket"),
        Tool(Count, "Compte les tickets. Les dates sont calculées par l’application.", """{"categorie":{"type":"string","description":"un mot de la catégorie"},"periode":{"type":"string","enum":""" + JsonSerializer.Serialize(Periods)
            + """},"par":{"type":"string","enum":""" + JsonSerializer.Serialize(Groups) + """},"mes":{"type":"boolean","description":"seulement les tickets de la personne"}}"""),
        Tool(Recall, "Retrouve ce que la personne a demandé de retenir et les échanges passés, qui ne sont pas vérifiés.", """{"question":{"type":"string"}}""", "question"),
        Tool(Prepare, "Prépare l’aperçu d’une action sur un ticket, que la personne confirmera. Seulement si elle la demande.", """{"demande":{"type":"string","description":"par exemple : Ferme le ticket #42"}}""", "demande"),
        Tool(SearchDocuments, "Cherche dans les documents explicitement importés et activés sur ce poste. Rend des passages originaux citables par leur repère D1, D2 ; aucune lecture libre de fichier.", """{"question":{"type":"string","description":"le sujet ou le détail demandé"}}""", "question"),
        Tool(ReadDocument, "Relit un passage de document trouvé par chercher_documents. Accepte uniquement son repère D1, D2 ; aucun chemin ou URL.", """{"source":{"type":"string","description":"repère documentaire déjà trouvé, par exemple D1"}}""", "source"),
        Tool(SearchConversations, "Cherche par mots et par sens dans les conversations autorisées, même anciennes. Rend des passages originaux datés et attribués, citables par C1, C2. Une ancienne réponse est une proposition, pas une preuve de résolution.", """{"question":{"type":"string","description":"sujet, décision ou échange à retrouver"}}""", "question"),
        Tool(ReadConversation, "Relit des échanges de la conversation d’un passage déjà trouvé par chercher_conversations. Conserve dates, rôles et provenance. Aucun accès aux conversations d’autres personnes.", """{"source":{"type":"string","description":"repère de conversation déjà trouvé, par exemple C1"}}""", "source"),
        Tool(SearchHelp, "Cherche l’aide autorisée : FAQ publiée du portail, solutions publiques vérifiées et fiches intégrées activées. Rend des repères A1, A2 à lire avec lire_aide avant citation. Aucun inventaire ni détail de ticket privé.", """{"question":{"type":"string","description":"le problème ou la procédure à retrouver"}}""", "question"),
        Tool(ReadHelp, "Relit et revérifie un passage d’aide déjà trouvé. Accepte uniquement un repère A1, A2 ; aucun numéro de ticket, chemin ou URL.", """{"source":{"type":"string","description":"repère d’aide déjà trouvé, par exemple A1"}}""", "source")
    ];

    internal static IReadOnlyList<RelaisToolDefinition> Definitions(IReadOnlyCollection<string> names) => All.Where(tool => names.Contains(tool.Name)).ToList();
    internal static bool Known(string name) => All.Any(tool => tool.Name == name);

    private static RelaisToolDefinition Tool(string name, string description, string properties, params string[] required) =>
        new(name, description, JsonSerializer.Deserialize<JsonElement>("{\"type\":\"object\",\"properties\":" + properties + ",\"required\":" + JsonSerializer.Serialize(required) + ",\"additionalProperties\":false}"));

    /// <summary>The call the model makes, or what to tell it.</summary>
    internal static RelaisToolCall Parse(string name, JsonElement arguments, DateOnly today)
    {
        var tool = All.FirstOrDefault(t => t.Name == name) ?? throw new RelaisToolException("Outil inconnu.");
        var known = tool.Parameters.GetProperty("properties");
        if (arguments.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null)) throw new RelaisToolException("Les paramètres doivent être un objet.");
        var given = arguments.ValueKind == JsonValueKind.Object ? arguments.EnumerateObject().ToList() : [];
        if (given.Any(p => !known.TryGetProperty(p.Name, out _)))
            throw new RelaisToolException("Paramètre inconnu. Paramètres de " + name + " : " + string.Join(", ", known.EnumerateObject().Select(p => p.Name)) + ".");
        string Value(string parameter)
        {
            var found = given.LastOrDefault(p => p.Name == parameter).Value;
            // A model often writes the number of a ticket as a number.
            var text = found.ValueKind switch
            {
                JsonValueKind.Undefined or JsonValueKind.Null => "", JsonValueKind.String => found.GetString()!, JsonValueKind.Number => found.GetRawText(),
                _ => throw new RelaisToolException("Le paramètre " + parameter + " doit être un texte.")
            };
            text = Regex.Replace(new string(text.Where(c => !char.IsControl(c) || c is '\n' or '\t').ToArray()), @"\s+", " ", RegexOptions.CultureInvariant).Trim();
            if (text.Length == 0 && tool.Parameters.GetProperty("required").EnumerateArray().Any(r => r.GetString() == parameter)) throw new RelaisToolException("Le paramètre " + parameter + " est vide.");
            return text.Length <= TextCharacters ? text : throw new RelaisToolException("Le paramètre " + parameter + " est trop long.");
        }
        string Choice(string parameter, string[] among) => Value(parameter) is not { Length: > 0 } value ? "" : among.Contains(value) ? value
            : throw new RelaisToolException("Le paramètre " + parameter + " accepte : " + string.Join(", ", among) + ".");
        switch (name)
        {
            case InspectLocal:
            case ConsultWeb:
            case Views: return new(name);
            case Search:
            case SearchDocuments:
            case SearchHelp:
            case SearchConversations: return new(name, Text: Value("question"));
            case ReadHelp:
                var help = Value("source").Trim('[', ']').ToUpperInvariant();
                return Regex.IsMatch(help, @"\AA[1-9][0-9]?\z", RegexOptions.CultureInvariant) ? new(name, Help: help)
                    : throw new RelaisToolException("La source doit être un repère d’aide déjà trouvé, par exemple A1.");
            case ReadConversation:
                var conversation = Value("source").Trim('[', ']').ToUpperInvariant();
                return Regex.IsMatch(conversation, @"\AC[1-9][0-9]?\z", RegexOptions.CultureInvariant) ? new(name, Conversation: conversation)
                    : throw new RelaisToolException("La source doit être un repère de conversation déjà trouvé, par exemple C1.");
            case ReadDocument:
                var document = Value("source").Trim('[', ']').ToUpperInvariant();
                return Regex.IsMatch(document, @"\AD[1-9][0-9]?\z", RegexOptions.CultureInvariant) ? new(name, Document: document)
                    : throw new RelaisToolException("La source doit être un repère de document déjà trouvé, par exemple D1.");
            case Read:
                var ticket = Value("ticket").TrimStart('#', '[').TrimEnd(']');
                return Regex.IsMatch(ticket, @"\A[1-9][0-9]{0,19}\z", RegexOptions.CultureInvariant) ? new(name, Ticket: ticket) : throw new RelaisToolException("Le numéro de ticket doit être un nombre.");
            case Count:
                var (from, until) = Period(Choice("periode", Periods), today);
                var mine = given.LastOrDefault(p => p.Name == "mes").Value.ValueKind;
                if (mine is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.True or JsonValueKind.False)) throw new RelaisToolException("Le paramètre mes accepte true ou false.");
                return new(name, Category: Value("categorie"), From: from, Until: until, By: Choice("par", Groups), Mine: mine == JsonValueKind.True);
            case Recall: return new(name, Text: Value("question"));
            default: return new(name, Text: Value("demande"));
        }
    }

    /// <summary>The days of a period, its first and its last, and neither without a period.</summary>
    internal static (DateOnly? From, DateOnly? Until) Period(string period, DateOnly today)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var month = new DateOnly(today.Year, today.Month, 1);
        return period switch
        {
            "aujourdhui" => (today, today),
            "hier" => (today.AddDays(-1), today.AddDays(-1)),
            "semaine" => (monday, today),
            "semaine_derniere" => (monday.AddDays(-7), monday.AddDays(-1)),
            "mois" => (month, today),
            "mois_dernier" => (month.AddMonths(-1), month.AddDays(-1)),
            "annee" => (new DateOnly(today.Year, 1, 1), today),
            "annee_derniere" => (new DateOnly(today.Year - 1, 1, 1), new DateOnly(today.Year - 1, 12, 31)),
            _ => (null, null)
        };
    }

    internal static string Day(DateOnly day) => day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    internal static string Short(string text, int characters = 60) => text.Length <= characters ? text : text[..characters].TrimEnd() + "…";
    /// <summary>One line of a text, cut to its length.</summary>
    internal static string Line(string text, int characters) => Short(Regex.Replace(text, @"\s+", " ", RegexOptions.CultureInvariant).Trim(), characters);
}

/// <summary>A ticket a tool showed, for the sources of the answer.</summary>
internal sealed record RelaisToolTicket(string Id, string Url, string Title, string Category = "", string Status = "", DateTimeOffset? Date = null, string Solution = "", string Problem = "")
{
    internal string ObservedDate { get; init; } = "";
    internal string ResolutionOrigin { get; init; } = "";
    internal RelaisHistoryConfirmation? Confirmation { get; init; }
    internal bool Reread { get; init; }
    internal string Attempt { get; init; } = "";
    /// <summary>Chronological non-private timeline exchanges (follow-ups, tasks, messages) for this ticket.</summary>
    internal IReadOnlyList<string> Exchanges { get; init; } = [];
    /// <summary>For a kept ticket: the passage shown, as the library holds it, and the content it was read from.</summary>
    public RelaisSolutionSource? Source { get; init; }
    public string Hash { get; init; } = "";
    public bool IndexOnly { get; init; }
    // An unresolved incident can be inspected but cannot be numbered as a source of a fix.
    internal RelaisTicketMention? Observation { get; init; }
}

internal sealed record RelaisToolDocument(string Id, RelaisDocumentSource Source);
internal sealed record RelaisToolConversation(string Id, RelaisConversationSource Source);

/// <summary>The tickets a question may speak of before a tool shows any: the numbers the person wrote, and those the previous answer cited.
/// A number that only the text of a ticket or of an answer holds is none.</summary>
internal sealed record RelaisNamed(string Written, IReadOnlyCollection<string> Cited)
{
    internal static readonly RelaisNamed None = new("", []);
    internal bool Holds(string ticket) => Cited.Contains(ticket) || Regex.IsMatch(Written, @"(?<!\d)0*" + ticket + @"(?!\d)", RegexOptions.CultureInvariant);
}

/// <summary>The tools of one question. The reading itself is that of the application; what they return is written here, short, with the
/// numbers and dates of the tickets. Everything they show the model is kept to check its answer against.</summary>
internal abstract class RelaisToolbox(RelaisRecalling? recalling, RelaisNamed? named = null, RelaisTalk? talk = null)
{
    protected RelaisTalk? Conversation => talk;
    protected const string Nothing = "Aucun ticket proche de cette recherche.";
    private readonly Dictionary<string, RelaisToolOutput> done = new(StringComparer.Ordinal);
    private readonly System.Text.StringBuilder told = new();

    /// <summary>The same over GLPI and over the kept tickets, where no action can be prepared and the tool says so, and with a memory or
    /// without one: another list would be another start of the component, and another reading of what every question starts with.</summary>
    internal static readonly IReadOnlyList<string> Names = [RelaisTools.Search, RelaisTools.Read, RelaisTools.Count, RelaisTools.Recall, RelaisTools.Prepare, RelaisTools.SearchDocuments, RelaisTools.ReadDocument, RelaisTools.SearchConversations, RelaisTools.ReadConversation];
    internal static readonly IReadOnlyList<string> UserNames = [RelaisTools.SearchHelp, RelaisTools.ReadHelp, RelaisTools.Recall, RelaisTools.SearchConversations, RelaisTools.ReadConversation];
    internal virtual IReadOnlyList<string> AllowedNames => Names;
    /// <summary>Visible card positions for the final drafting pass only. Null for search, routing and other tasks.</summary>
    internal IReadOnlyCollection<int>? DraftPositions { get; init; }
    internal bool ClarificationOnly { get; init; }
    internal bool RequireEvidence { get; init; }
    /// <summary>The person asked for a text, not for a fact: what the model writes is theirs to proofread, and needs no source.</summary>
    internal bool FreeText { get; init; }
    internal RelaisNamed Named { get; } = named ?? RelaisNamed.None;
    /// <summary>The tickets shown so far, each once, with the most that was read of it.</summary>
    internal List<RelaisToolTicket> Tickets { get; } = [];
    internal List<RelaisToolDocument> Documents { get; } = [];
    internal List<RelaisToolConversation> Conversations { get; } = [];
    internal List<RelaisToolHelp> Help { get; } = [];
    internal IReadOnlyList<string> SourceIds => Tickets.Where(ticket => !ticket.IndexOnly && ticket.Observation is null).Select(ticket => ticket.Id).Concat(Documents.Select(document => document.Id)).Concat(Conversations.Select(conversation => conversation.Id)).Concat(Help.Where(help => help.Read).Select(help => help.Id)).ToList();
    internal List<RelaisRecalled> Recalled { get; } = [];
    /// <summary>A ticket the answer may name: shown by a tool, or by a souvenir, or named before the question was asked.</summary>
    internal bool Knows(string ticket) => ticket.StartsWith('A') ? Help.Any(help => help.Id == ticket && help.Read) : ticket.StartsWith('C') ? Conversations.Any(conversation => conversation.Id == ticket) : ticket.StartsWith('D') ? Documents.Any(document => document.Id == ticket)
        : Tickets.Any(t => t.Id == ticket) || Recalled.Any(r => r.Ticket == ticket) || Named.Holds(ticket);
    /// <summary>The counts given, as they were told.</summary>
    internal List<string> Counts { get; } = [];
    internal bool Counted => Counts.Count > 0;
    // Automatic recall and an explicit history lookup are not a GLPI search. A refused ticket
    // read or action, however, must never be retried as a broader, implicit search.
    internal bool OnlyContextOrSearch { get; private set; } = true;
    internal bool OnlyContextCalls { get; private set; } = true;
    /// <summary>Readings that did not succeed, for another reason than what was asked.</summary>
    internal int FailedReadings { get; private set; }
    internal void ReadingFailed() => FailedReadings++;
    /// <summary>Nothing that was read failed, or something else was read that the answer can rest on.</summary>
    internal bool Rests(int cited) => FailedReadings == 0 || cited > 0 || Counted || Recalled.Count > 0;
    /// <summary>The preview of an action, in the form the application shows it.</summary>
    internal object? Action { get; private set; }
    /// <summary>Every text the tools gave.</summary>
    internal string Told => told.ToString();
    internal int Calls { get; private set; }

    protected virtual string Inspect(string tool) => throw new RelaisToolException("Aucune sélection de travail.");
    protected abstract Task<IReadOnlyList<RelaisToolTicket>> SearchAsync(string question, CancellationToken ct);
    protected abstract Task<RelaisToolTicket?> ReadAsync(string ticket, CancellationToken ct);
    protected abstract Task<string> CountAsync(RelaisToolCall call, CancellationToken ct);
    protected virtual Task<IReadOnlyList<RelaisHelpSource>> SearchHelpAsync(string question, CancellationToken ct) => Task.FromResult<IReadOnlyList<RelaisHelpSource>>([]);
    protected virtual Task<RelaisHelpSource?> ReadHelpAsync(string key, CancellationToken ct) => Task.FromResult<RelaisHelpSource?>(null);
    protected virtual Task<bool> HelpCurrentAsync(IReadOnlyList<RelaisHelpSource> sources, CancellationToken ct) => Task.FromResult(false);
    protected virtual Task<(object? Action, string Told)> PrepareAsync(string request, CancellationToken ct) => Task.FromResult<(object?, string)>((null, "Aucun aperçu n’est possible ici."));
    /// <summary>What was shown to the model is still what its source holds.</summary>
    internal virtual async Task<bool> CurrentAsync(CancellationToken ct)
    {
        var readHelp = Help.Where(help => help.Read).Select(help => help.Source).ToList();
        if (readHelp.Count > 0 && !await HelpCurrentAsync(readHelp, ct).ConfigureAwait(false)) return false;
        if (Documents.Count > 0 && (talk?.Documents is not { } library || !await library.CurrentAsync(Documents.Select(document => document.Source), ct).ConfigureAwait(false))) return false;
        return Conversations.Count == 0 || talk?.Conversations is { } archive && await archive.Current(Conversations.Select(conversation => conversation.Source).ToList(), ct).ConfigureAwait(false);
    }

    /// <summary>Runs one call. A call that is not valid, or fails, says so to the model; a change of the GLPI session and a stop of the
    /// person end the question.</summary>
    internal async Task<RelaisToolOutput> RunAsync(string name, JsonElement arguments, Action<RelaisToolCall> step, CancellationToken ct)
    {
        Calls++;
        if (name is not (RelaisTools.Recall or RelaisTools.SearchConversations or RelaisTools.ReadConversation
            or RelaisTools.SearchDocuments or RelaisTools.ReadDocument))
        {
            OnlyContextCalls = false;
            if (name != RelaisTools.Search) OnlyContextOrSearch = false;
        }
        RelaisToolCall call;
        try
        {
            if (!AllowedNames.Contains(name)) throw new RelaisToolException("Cet outil n’est pas autorisé pour ce profil.");
            call = RelaisTools.Parse(name, arguments, DateOnly.FromDateTime(DateTime.Now));
        }
        catch (RelaisToolException error) { return Tell(new(error.Message, Failed: true)); }
        // The same call again would give the same answer and waste a step.
        var key = call.ToString();
        if (done.TryGetValue(key, out var before)) return new("Vous avez déjà cette réponse : " + before.Text, before.Failed);
        step(call);
        RelaisToolOutput output;
        try { output = await AnswerAsync(call, ct).ConfigureAwait(false); }
        catch (RelaisToolException refused) { output = new(refused.Message, Failed: true); }
        catch (Exception error) when (error is not OperationCanceledException && error is not RelaisScopeChangedException && error is InvalidOperationException or InvalidDataException or TimeoutException or IOException)
        {
            if (call.Tool is RelaisTools.Search or RelaisTools.Read or RelaisTools.Count or RelaisTools.Recall or RelaisTools.SearchDocuments or RelaisTools.ReadDocument or RelaisTools.SearchHelp or RelaisTools.ReadHelp) FailedReadings++;
            output = new("Lecture impossible. " + (error is InvalidDataException ? RelaisTools.Line(error.Message, 200) : "Essayez autrement ou dites-le."), Failed: true);
        }
        output = Tell(output);
        // What was refused may be allowed once something else was found.
        if (!output.Failed) done[key] = output;
        return output;
    }

    private RelaisToolOutput Tell(RelaisToolOutput output)
    {
        var clipped = output with { Text = RelaisMcpServer.Clip(output.Text) };
        if (!output.Failed) told.Append(clipped.Text).Append('\n');
        return clipped;
    }

    private async Task<RelaisToolOutput> AnswerAsync(RelaisToolCall call, CancellationToken ct)
    {
        switch (call.Tool)
        {
            case RelaisTools.InspectLocal:
            case RelaisTools.ConsultWeb:
            case RelaisTools.Views: return new(Inspect(call.Tool));
            case RelaisTools.SearchHelp:
                var assistance = (await SearchHelpAsync(call.Text, ct).ConfigureAwait(false)).Take(call.Limit).Select(ShowHelp).ToList();
                RelaisTurnFacts.Current?.Instrument("help", assistance.Count);
                return new(assistance.Count == 0 ? "Aucun passage d’aide autorisé ne correspond à cette recherche."
                    : string.Join("\n", assistance.Select(help => "[" + help.Id + "] " + RelaisTools.Line(help.Source.Label, 200) + " — utilisez lire_aide pour lire et citer le passage.")));
            case RelaisTools.ReadHelp:
                var knownHelp = Help.FirstOrDefault(help => help.Id == call.Help);
                if (knownHelp is null) return new("Ce passage d’aide n’a pas été trouvé pour cette question.", Failed: true);
                var currentHelp = await ReadHelpAsync(knownHelp.Source.Key, ct).ConfigureAwait(false);
                if (currentHelp is null || currentHelp != knownHelp.Source)
                { ReadingFailed(); return new("Ce passage d’aide a changé ou n’est plus publié pour votre session.", Failed: true); }
                Help[Help.IndexOf(knownHelp)] = knownHelp with { Read = true };
                return new("[" + knownHelp.Id + "] " + currentHelp.EvidenceText);
            case RelaisTools.SearchConversations:
                if (talk?.Conversations is not { } conversations) return new("L’historique autorisé n’est pas disponible pour ce chat.", Failed: true);
                var remembered = await conversations.Search(call.Text, ct).ConfigureAwait(false);
                RelaisTurnFacts.Current?.Instrument("memory", remembered.Count);
                return ConversationText(remembered);
            case RelaisTools.ReadConversation:
                if (talk?.Conversations is not { } history || Conversations.FirstOrDefault(item => item.Id == call.Conversation) is not { } selected)
                    return new("Cette conversation n’a pas été trouvée dans l’historique autorisé.", Failed: true);
                return ConversationText(await history.Read(selected.Source.Key, ct).ConfigureAwait(false));
            case RelaisTools.SearchDocuments:
                if (talk?.Documents is not { } library) return new("Les documents locaux ne sont pas activés pour cette conversation.", Failed: true);
                var vector = await RelaisAnswer.VectorAsync(talk, call.Text, ct).ConfigureAwait(false);
                var matches = await library.SearchAsync(RelaisRecall.Words(talk.Recall, call.Text), vector, ct, talk.Meaning, call.Limit, talk.Rank).ConfigureAwait(false);
                var documents = matches.Select(match => ShowDocument(match.Source with { Excerpt = RelaisVectors.Cut(match.Source.Excerpt, 700) })).ToList();
                return new(documents.Count == 0 ? "Aucun passage de document local ne correspond à cette demande."
                    : string.Join("\n\n", documents.Select(DocumentText)));
            case RelaisTools.ReadDocument:
                var known = Documents.FirstOrDefault(document => document.Id == call.Document);
                if (known is null || talk?.Documents is not { } readable) return new("Ce repère ne correspond à aucun document trouvé pour cette question.", Failed: true);
                var source = await readable.ReadAsync(known.Source.Key, ct).ConfigureAwait(false);
                if (source is null || source.DocumentHash != known.Source.DocumentHash || source.ContentHash != known.Source.ContentHash)
                {
                    ReadingFailed();
                    return new("Ce passage a été retiré, désactivé ou remplacé ; il ne peut plus servir de source.", Failed: true);
                }
                return new(DocumentText(ShowDocument(source)));
            case RelaisTools.Search:
                var found = (await SearchAsync(call.Text, ct).ConfigureAwait(false)).Take(call.Limit).ToList();
                // A plain processor reads some fifteen tokens a second: what other words bring back again is named, not written out twice,
                // and a search that brings nothing else says so, or the model searches until its time is over.
                var shown = found.Where(Shown).ToList();
                foreach (var ticket in found) Show(ticket);
                if (found.Count == 0) return new(Nothing);
                var again = string.Join(", ", shown.Select(t => "[" + t.Id + "]")) + ", déjà montré" + (shown.Count > 1 ? "s" : "") + ".";
                if (shown.Count == found.Count)
                    return new("Aucun autre ticket : cette recherche rend seulement " + again + (Tickets.Where(held => shown.Any(t => t.Id == held.Id)).All(held => held.IndexOnly)
                        ? " Lisez-en un avec lire_ticket avant de répondre." : " Répondez maintenant avec ce qui a été lu, ou lisez un détail manquant avec lire_ticket."));
                return new(string.Join('\n', found.Where(t => !shown.Contains(t)).Select(t => Head(t) + (t.IndexOnly ? "" : Description(t)) + (t.IndexOnly ? "\nIndex seul : détail non lu, utilisez lire_ticket. Ce titre n’est pas une preuve de résolution."
                    : t.Observation is not null ? ActiveNotice : t.Solution.Length > 0 ? Remedy(t, 280) + ExchangeSummary(t, 2, 500) : ExchangeSummary(t, 3, 700, fallback: "\nSans solution écrite.")))) + (shown.Count == 0 ? "" : "\nAussi " + again));
            case RelaisTools.Read:
                if (!Knows(call.Ticket)) return new("Ce ticket n’a pas été trouvé par une recherche et la personne ne l’a pas nommé.", Failed: true);
                if (await ReadAsync(call.Ticket, ct).ConfigureAwait(false) is not { } read) return new("Ticket " + call.Ticket + " introuvable ou non lisible.", Failed: true);
                Show(read);
                return new(Head(read) + (read.Problem.Length > 0 ? "\nProblème : " + RelaisTools.Line(read.Problem, 900) : "")
                    + (read.Observation is not null ? ActiveNotice : read.Solution.Length > 0 ? Remedy(read, 700) + ExchangeSummary(read, 8, 2200)
                        : ExchangeSummary(read, 8, 2400, fallback: "\nAucune solution écrite.")));
            case RelaisTools.Count:
                var count = await CountAsync(call, ct).ConfigureAwait(false);
                if (count.StartsWith("Total : ", StringComparison.Ordinal)) Counts.Add(count);
                return new(count);
            case RelaisTools.Recall:
                var recalled = recalling is null ? [] : await recalling(call.Text, ct).ConfigureAwait(false);
                foreach (var souvenir in recalled.Where(r => Recalled.All(k => k.Id != r.Id))) Recalled.Add(souvenir);
                return new(recalled.Count == 0 ? "Rien n’a été retenu à ce sujet."
                    : string.Join('\n', recalled.Select(r => (r.Asked ? "Retenu le " : "Dit le ") + RelaisTools.Day(DateOnly.FromDateTime(r.Date.LocalDateTime)) + " (" + r.Kind + ")" + (r.Ticket.Length > 0 ? ", ticket [" + r.Ticket + "]" : "") + " : " + RelaisTools.Line(r.Text, 300))));
            default:
                if (Action is not null) return new("Un aperçu attend déjà la confirmation de la personne.", Failed: true);
                (Action, var message) = await PrepareAsync(call.Text, ct).ConfigureAwait(false);
                return new(Action is null ? message : "Aperçu prêt. Rien n’est modifié : la personne confirme dans l’application.", Failed: Action is null);
        }
    }

    private static string Remedy(RelaisToolTicket ticket, int limit)
    {
        var origin = ticket.ResolutionOrigin.Length > 0 ? ticket.ResolutionOrigin : ticket.Source?.Section;
        if (origin is not ("Tâche" or "Suivi")) return "\nSolution : " + RelaisTools.Line(ticket.Solution, limit);
        var text = "\nRésolution dans l’historique (" + origin + ") : " + RelaisTools.Line(ticket.Solution, BrowserService.RelaisEvidenceCharacters);
        if (ticket.Confirmation is { } result)
            text += "\nRésultat dans le " + (result.Event == "Suivi" ? "suivi" : "compte rendu de tâche") + " suivant : "
                + RelaisTools.Line(result.Text, BrowserService.RelaisEvidenceCharacters);
        return text;
    }

    private const string ActiveNotice = "\nTicket actif au relevé. Symptôme uniquement, aucune résolution confirmée. Ne pas citer comme solution.";
    private static string Description(RelaisToolTicket ticket) =>
        (ticket.Problem.Length == 0 ? "" : "\nSymptôme lu : " + RelaisTools.Line(ticket.Problem, 320))
        + (ticket.Attempt.Length == 0 ? "" : "\nAction relevée, résultat non confirmé. Piste à vérifier uniquement : " + RelaisTools.Line(ticket.Attempt, 400));

    private static string ExchangeSummary(RelaisToolTicket ticket, int maxCount, int maxChars, string fallback = "")
    {
        if (ticket.Exchanges.Count == 0) return fallback;
        var kept = new List<string>();
        var total = 0;
        foreach (var entry in ticket.Exchanges)
        {
            if (kept.Count >= maxCount) break;
            if (ticket.Solution.Length > 0 && entry.Contains(ticket.Solution, StringComparison.Ordinal)) continue;
            if (ticket.Attempt.Length > 0 && entry.Contains(ticket.Attempt, StringComparison.Ordinal)) continue;
            var line = RelaisTools.Line(entry, Math.Min(420, Math.Max(80, maxChars - total)));
            if (line.Length == 0) continue;
            if (total + line.Length > maxChars && kept.Count > 0) break;
            kept.Add("- " + line);
            total += line.Length + 3;
        }
        if (kept.Count == 0) return fallback;
        return (ticket.Solution.Length == 0 ? "\nSans solution GLPI validée — échanges et suivis du ticket (pistes/constats à vérifier) :\n"
            : "\nAutres échanges du ticket (contexte, hors solution validée) :\n") + string.Join('\n', kept);
    }

    private static string Head(RelaisToolTicket ticket) => string.Join(" · ", new[] { "[" + ticket.Id + "] " + RelaisTools.Line(ticket.Title, 110), RelaisTools.Line(ticket.Category, 60), ticket.Status, RelaisTools.Line(ticket.ObservedDate, 40),
        ticket.Date is { } date ? RelaisTools.Day(DateOnly.FromDateTime(date.LocalDateTime)) : "" }.Where(part => part.Length > 0));

    private static string DocumentText(RelaisToolDocument document) => "[" + document.Id + "] Document local · "
        + RelaisTools.Line(document.Source.Label, 180) + "\nPassage original :\n" + document.Source.Excerpt;

    private RelaisToolHelp ShowHelp(RelaisHelpSource source)
    {
        var previous = Help.FindIndex(item => item.Source.Key == source.Key);
        if (previous < 0)
        {
            if (Help.Count >= 99) throw new RelaisToolException("Le nombre de passages d’aide a atteint sa limite.");
            Help.Add(new("A" + (Help.Count + 1).ToString(CultureInfo.InvariantCulture), source));
            previous = Help.Count - 1;
        }
        else if (Help[previous].Source != source) Help[previous] = Help[previous] with { Source = source, Read = false };
        return Help[previous];
    }

    private RelaisToolOutput ConversationText(IReadOnlyList<RelaisConversationSource> sources)
    {
        var shown = new List<string>();
        foreach (var source in sources.Take(8))
        {
            var previous = Conversations.FindIndex(item => item.Source.Key == source.Key);
            if (previous < 0)
            {
                if (Conversations.Count >= 99) break;
                Conversations.Add(new("C" + (Conversations.Count + 1).ToString(CultureInfo.InvariantCulture), source));
                previous = Conversations.Count - 1;
            }
            else Conversations[previous] = Conversations[previous] with { Source = source };
            shown.Add("[" + Conversations[previous].Id + "] " + source.EvidenceText);
        }
        return new(shown.Count == 0 ? "Aucun échange autorisé trouvé sur ce sujet." : string.Join("\n\n", shown));
    }

    private RelaisToolDocument ShowDocument(RelaisDocumentSource source)
    {
        var index = Documents.FindIndex(document => document.Source.Key == source.Key);
        if (index < 0)
        {
            var added = new RelaisToolDocument("D" + (Documents.Count + 1).ToString(CultureInfo.InvariantCulture), source);
            Documents.Add(added);
            return added;
        }
        if (source.Excerpt.Length >= Documents[index].Source.Excerpt.Length) Documents[index] = Documents[index] with { Source = source };
        return Documents[index];
    }

    // Everything this result holds was already given to the model.
    private bool Shown(RelaisToolTicket ticket) => Tickets.Any(known => known.Id == ticket.Id && (ticket.IndexOnly || !known.IndexOnly) && known.Status == ticket.Status
        && ticket.Solution.Length <= known.Solution.Length && ticket.Problem.Length <= known.Problem.Length && ticket.Attempt.Length <= known.Attempt.Length
        && ticket.Exchanges.Count <= known.Exchanges.Count);

    private void Show(RelaisToolTicket ticket)
    {
        int known = Tickets.FindIndex(t => t.Id == ticket.Id);
        if (known < 0) Tickets.Add(ticket);
        // Keep the first revision for the final consistency check across a status change.
        else if (Tickets[known].Observation is not null || ticket.Observation is not null) return;
        else if (ticket.Reread || ticket.Solution.Length + ticket.Problem.Length >= Tickets[known].Solution.Length + Tickets[known].Problem.Length) Tickets[known] = ticket with { Source = ticket.Source ?? Tickets[known].Source };
    }
}

/// <summary>One installation. Solved tickets provide evidence, current active tickets provide observations only.</summary>
internal sealed class RelaisLibraryTools(TicketLibraryStore store, string installation, RelaisTalk talk, RelaisNamed? named = null)
    : RelaisToolbox(talk.Recall?.Recalling(installation, publicOnly: false), named, talk)
{
    private string OriginalQuestion => Named.Written.Split('\n', 2)[0];
    private RelaisIncidentIntent.Request? OperatorScope => OriginalQuestion.Length > 0 ? RelaisIncidentIntent.Query(OriginalQuestion) : null;
    internal Dictionary<(string Key, string Chunk, string Hash), string>? DiagnosticReports { get; init; }

    // Only the reported symptom can come from this row. It cannot certify
    // another action or make a disputed solution eligible.
    private static string SharedReport(TicketLibraryDocument document, RelaisRemedyFit fit)
    {
        if (fit.DiagnosticTerm.Length == 0 || !TicketLibraryResolutionService.Eligible(document) ||
            document.Conflicts != 0 || document.Detail is not { } detail) return "";
        foreach (var section in detail.Sections.Where(s => s.Kind == "timeline" && s.Data.Complete && s.Data.Warnings.Count == 0))
        foreach (var row in section.Data.Rows)
        {
            if (row.Length <= 4 || row[0] != "Suivi" || row[3].Length is 0 or > BrowserService.RelaisEvidenceCharacters ||
                !TicketLibrarySearch.IsSharedHistory(section.Data.Headers, row) || !fit.MatchesDiagnostic(row[3]) ||
                RelaisAdministrativeClosure.Only(row[3]) || BrowserService.Dispute(row[0], row[3], row[4]).Length > 0) continue;
            return DiagnosticLine(fit, row[3]);
        }
        return "";
    }

    internal static string DiagnosticLine(RelaisRemedyFit fit, string body) =>
        RelaisHistoryProof.Sentences(body).FirstOrDefault(line => fit.MatchesDiagnostic(line)) ?? body;

    protected override async Task<IReadOnlyList<RelaisToolTicket>> SearchAsync(string question, CancellationToken ct)
    {
        // Keep the operator's status constraint even if the model reformulates its search.
        if (RelaisChatPolicy.Current?.Audience == "user" || string.IsNullOrWhiteSpace(installation)) return [];
        var requested = OperatorScope;
        var scope = requested is { StatusCodes.Count: > 0 } ? requested : RelaisIncidentIntent.Query(question);
        List<RelaisTicketMention> active = requested is null && OriginalQuestion.Length > 0 && !RelaisIncidentIntent.AllowsLocalLeads(OriginalQuestion)
            ? [] : await RelaisIncidentIntent.LocalLeadsAsync(store, installation, question, ct, scope, Conversation!.Recall?.Failed).ConfigureAwait(false);
        if (scope is { StatusCodes.Count: > 0 } && !scope.StatusCodes.Any(code => code is 5 or 6)) return active.Select(Observation).ToList();
        var vector = await RelaisRecall.VectorAsync(Conversation!, installation, publicOnly: false, question, question, ct).ConfigureAwait(false);
        var ranking = await RelaisSearch.RankAsync(store, installation, question, vector, publicOnly: false, ct, message: question, recall: Conversation!.Recall, meaningRun: Conversation.Meaning).ConfigureAwait(false);
        var cases = await RelaisSearch.ReadAsync(store, installation, ranking, question, null, publicOnly: false, ct, rank: Conversation.Rank).ConfigureAwait(false);
        var asked = OriginalQuestion.Length > 0 ? OriginalQuestion : question;
        var fit = new RelaisRemedyFit(asked);
        var namedIds = RelaisAttribution.ReferencedIds(asked);
        var resolved = cases.Where(found => found.Ticket.Best is { } best && !RelaisAdministrativeClosure.Only(best))
            .Where(found => scope is not { StatusCodes.Count: > 0 }
            || found.Ticket.Document.Seed.StatusCode is int code && scope.StatusCodes.Contains(code))
            .Select(found => (View: found.Ticket, Report: SharedReport(found.Ticket.Document, fit)))
            .Where(item => namedIds.Contains(item.View.Document.Seed.Ticket.Id) || !fit.Conflicts(item.View.Excerpt) &&
                (fit.DiagnosticTerm.Length == 0 || fit.MatchesDiagnostic(item.View.Document.Seed.Title,
                    RelaisTicketView.Description(item.View.Document), item.View.Excerpt, item.Report)))
            .Select(item => Ticket(item.View, item.View.Excerpt, item.Report)).ToList();
        // Even a short tool result should keep a solution first and leave room for current reports.
        if (active.Count > 0) resolved.InsertRange(Math.Min(1, resolved.Count), active.Select(Observation));
        return resolved;
    }

    protected override async Task<RelaisToolTicket?> ReadAsync(string ticket, CancellationToken ct)
    {
        if (RelaisChatPolicy.Current?.Audience == "user" || string.IsNullOrWhiteSpace(installation)) return null;
        var scope = OperatorScope;
        bool Allowed(TicketLibraryDocument item) => scope is not { StatusCodes.Count: > 0 }
            || item.Seed.StatusCode is int code && scope.StatusCodes.Contains(code);
        var key = TicketLibraryRules.Key(new TicketReference(ticket, installation + "/front/ticket.form.php?id=" + ticket));
        if (await store.RelaisTicketsAsync(installation, [key], ct).ConfigureAwait(false) is not [var (document, solutions)])
        {
            var kept = await store.GetAsync(key, ct).ConfigureAwait(false);
            if (kept is null || kept.Installation != installation) return null;
            if (!TicketLibraryRelaisAssistant.ActiveDocument(kept, installation))
                throw new RelaisToolException("La fiche conservée du ticket " + ticket + " n’est plus à jour ou n’est pas confirmée.");
            if (!Allowed(kept)) return null;
            var text = RelaisIncidentDescriptions.Start(RelaisTicketView.Description(kept));
            var passage = text.Length > 0 ? new RelaisMentionPassage("Description du ticket", text) : new RelaisMentionPassage("Titre du ticket", kept.Seed.Title);
            var lead = RelaisNamedTickets.Mention(kept, new HashSet<string>(), passage);
            return Observation(lead with { Passages = [passage] });
        }
        if (!Allowed(document)) return null;
        var view = RelaisTicketView.Read(document, solutions, await store.RelaisClosuresAsync(installation, ct).ConfigureAwait(false), publicOnly: false);
        var fit = new RelaisRemedyFit(OriginalQuestion);
        var report = SharedReport(document, fit);
        var namedTicket = RelaisAttribution.ReferencedIds(OriginalQuestion).Contains(ticket);
        view.Best = view.Solutions.Where(s => !s.Citation.IsAdministrativeClosure && !RelaisAdministrativeClosure.Only(s) &&
            (namedTicket || !fit.Conflicts(string.Concat(s.Parts.Select(p => p.Excerpt))) &&
                (fit.DiagnosticTerm.Length == 0 || fit.MatchesDiagnostic(document.Seed.Title,
                    RelaisTicketView.Description(document), string.Concat(s.Parts.Select(p => p.Excerpt)), report))))
            .OrderByDescending(s => s.Documented).ThenByDescending(s => s.Citation.IsSolution)
            .ThenByDescending(s => s.Actions).FirstOrDefault();
        var solution = view.Best is { } best ? string.Concat(best.Parts.Select(p => p.Excerpt)) : "";
        var problem = RelaisTicketView.Description(document);
        var history = namedTicket && !RelaisAdministrativeClosure.RequestsProcedure(OriginalQuestion);
        var follow = new List<string>();
        var withheld = false;
        foreach (var section in document.Detail!.Sections.Where(s => s.Kind == "timeline"))
        foreach (var row in section.Data.Rows.Where(r => r.Length > 3 && !string.IsNullOrWhiteSpace(r[3])))
        {
            if (row[0] == "Solution" && history && RelaisAdministrativeClosure.Only(row[3]))
                problem += " Clôture administrative : " + row[3];
            if (row[0] is not ("Suivi" or "Tâche")) continue;
            if (!TicketLibrarySearch.IsSharedHistory(section.Data.Headers, row)) { withheld = true; continue; }
            if (row[3] != solution && (history || !RelaisAdministrativeClosure.Only(row[3]))) follow.Add(row[3].Trim());
        }
        if (follow.Count > 0) problem += " Suivis : " + string.Join(" / ", follow);
        else if (withheld) problem += " Suivis : privés ou de visibilité incertaine, non repris.";
        var result = Ticket(view, solution, report);
        return result with { Problem = result.Problem.Length > 0 ? result.Problem + "\n" + problem : problem };
    }

    private static RelaisToolTicket Observation(RelaisTicketMention lead) =>
        new(lead.Ticket.Id, lead.Ticket.Url, lead.Title, Status: lead.State, Problem: lead.Passages[0].Texte)
        {
            Observation = lead, Hash = lead.ContentHash,
            ObservedDate = lead.Observed is { } date ? "relevé du " + RelaisNamedTickets.Day(date) : ""
        };

    private RelaisToolTicket Ticket(RelaisTicketView view, string solution, string report)
    {
        var seed = view.Document.Seed;
        var source = view.Best is null ? null : TicketLibraryRelaisAssistant.Source(view, 0, publicOnly: false);
        if (report.Length > 0 && source is not null && DiagnosticReports is not null)
            DiagnosticReports[(source.Key, source.ChunkKey, source.ContentHash)] = report;
        return new(seed.Ticket.Id, seed.Ticket.Url, seed.Title, seed.Category, seed.Status, RelaisTicketView.Solved(view.Document), solution, report)
        {
            Source = source,
            ResolutionOrigin = view.Best?.Citation.ResolutionOrigin ?? "", Hash = view.Document.ContentHash
        };
    }

    // Cited or not: whatever the model read shaped its answer.
    internal override async Task<bool> CurrentAsync(CancellationToken ct)
    {
        if (!await base.CurrentAsync(ct).ConfigureAwait(false)) return false;
        if (!await store.RelaisSourcesCurrentAsync(installation, Tickets.Select(t => t.Source).OfType<RelaisSolutionSource>().ToList(), ct).ConfigureAwait(false)) return false;
        foreach (var active in Tickets.Select(t => t.Observation).OfType<RelaisTicketMention>())
            if (!await TicketLibraryRelaisAssistant.CurrentLeadAsync(store, installation, active, ct).ConfigureAwait(false)) return false;
        var solved = Tickets.Where(t => t.Observation is null).ToList();
        var now = await store.RelaisTicketsAsync(installation, solved.Select(KeyOf).ToList(), ct).ConfigureAwait(false);
        return solved.All(t => now.Any(n => n.Document.Key == KeyOf(t) && n.Document.ContentHash == t.Hash));
    }
    private static string KeyOf(RelaisToolTicket ticket) => TicketLibraryRules.Key(new TicketReference(ticket.Id, ticket.Url));

    protected override Task<(object? Action, string Told)> PrepareAsync(string request, CancellationToken ct) =>
        Task.FromResult<(object?, string)>((null, "Aucune action n’est possible sur les fiches conservées : la personne la demande avec la source GLPI en direct."));

    protected override async Task<string> CountAsync(RelaisToolCall call, CancellationToken ct)
    {
        if (call.Mine) return "Les tickets conservés sur ce poste ne disent pas qui les suit. Aucun compte n’est possible pour « mes tickets ».";
        var rows = (await store.RelaisCountRowsAsync(installation, ct).ConfigureAwait(false))
            .Where(r => (call.Category.Length == 0 || DashboardService.Normalize(r.Category).Contains(DashboardService.Normalize(call.Category), StringComparison.Ordinal))
                && (call.From is null || r.Date is { } date && date >= call.From && date <= call.Until)).ToList();
        var total = "Total : " + rows.Count.ToString(CultureInfo.InvariantCulture) + (rows.Count > 1 ? " tickets conservés sur ce poste" : " ticket conservé sur ce poste")
            + (call.Category.Length > 0 ? ", catégorie contenant « " + call.Category + " »" : "") + (call.From is { } from ? ", dernière modification du " + RelaisTools.Day(from) + " au " + RelaisTools.Day(call.Until!.Value) : "") + ".";
        if (call.By.Length == 0 || rows.Count == 0) return total;
        var groups = rows.GroupBy(r => call.By switch { "mois" => r.Date is { } date ? date.ToString("yyyy-MM", CultureInfo.InvariantCulture) : "sans date", "statut" => r.Status.Length > 0 ? r.Status : "sans statut", _ => r.Category.Length > 0 ? r.Category : "sans catégorie" }, StringComparer.Ordinal)
            .Select(g => (g.Key, Count: g.Count())).OrderByDescending(g => g.Count).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        return total + "\nPar " + (call.By == "categorie" ? "catégorie" : call.By) + " : " + string.Join(" ; ", groups.Take(12).Select(g => RelaisTools.Line(g.Key, 60) + " = " + g.Count.ToString(CultureInfo.InvariantCulture)))
            + (groups.Count > 12 ? " ; et " + (groups.Count - 12).ToString(CultureInfo.InvariantCulture) + " autres." : ".");
    }
}

public sealed partial class TicketLibraryStore
{
    /// <summary>What every kept ticket of an installation counts by: its category, its status and its last known day.</summary>
    internal Task<List<(string Category, string Status, DateOnly? Date)>> RelaisCountRowsAsync(string installation, CancellationToken ct) => Run(c =>
    {
        using var command = Command(c, null, "SELECT COALESCE(json_extract(seed_json,'$.category'),''),COALESCE(json_extract(seed_json,'$.status'),''),COALESCE(json_extract(seed_json,'$.lastModifiedAt'),'') FROM ticket_library_tickets WHERE installation=$installation",
            ("$installation", installation));
        return Interruptible(c, ct, () =>
        {
            var rows = new List<(string, string, DateOnly?)>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                rows.Add((Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "", Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "",
                    DateTimeOffset.TryParse(Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) ? DateOnly.FromDateTime(date.LocalDateTime) : null));
            }
            return rows;
        });
    }, ct);
}
