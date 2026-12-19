using System.IO;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

// A question answered live by the local model: it reads the message, the application searches GLPI, the model writes from what was read.
public sealed partial class PilotApplication
{
    private const int RelaisTitleSearches = 4;
    // From this confidence on, the classifier alone leaves to the agent a request about GLPI itself: a list, a module, a ticket by its number.
    private const double RelaisListingConfidence = .85;
    private const string RelaisNoSolution = "Aucune solution vérifiable trouvée pour ce problème. Vous pouvez compléter le brouillon pour le transmettre au service informatique.";
    private const string RelaisNoAccess = "GLPI n’a pas permis de vérifier une solution avec cette session. Vous pouvez transmettre le problème au service informatique.";
    private const string RelaisIncomplete = "La recherche de solutions est incomplète : certaines fiches n’ont pas pu être vérifiées. Vous pouvez réessayer ou compléter le brouillon pour le transmettre au service informatique.";

    /// <summary>What the model reads of a source, the source, how close it is by its meaning where that is known, and whether it holds what
    /// the message names exactly. An article of the FAQ and a ticket the agent read are in no ranking: a message that continues reads
    /// them first.</summary>
    private sealed record RelaisPiece(string Text, RelaisAgentCitation Source, double? Closeness = null, bool Unranked = false, bool Precise = false)
    {
        public bool IsSheet => Source.Key.StartsWith(RelaisSheet.Prefix, StringComparison.Ordinal) || Source.Help?.Kind == "sheet";
        public bool IsDocument => Source.Document is not null;
        public bool IsConversation => Source.Conversation is not null;
        /// <summary>The title of a ticket, for who may see it.</summary>
        public string Title { get; init; } = "";
        public string NativeStatus { get; init; } = "";
        public string NativeDate { get; init; } = "";
        // Exact body of one visible follow-up, distinct from a verified GLPI solution.
        public string Intervention { get; init; } = "";
        public bool TitleFromDetail { get; init; }
        public string Problem { get; init; } = "";
        /// <summary>The source as the steps taken from it name it. None are taken from what the agent read.</summary>
        public string Told { get; init; } = "";
        /// <summary>Private provenance of a published help passage, only for durable permission checks.</summary>
        public RelaisHelpReceipt? HelpReceipt { get; init; }
        /// <summary>What it is known by from one turn to the next: a ticket by its key in the library.</summary>
        public string Key => Source.TicketId.Length > 0 ? RelaisTicketKey(Source.TicketId, Source.Url)
            : HelpReceipt is { Kind: "faq" or "sheet" } receipt ? receipt.Source
            : IsSheet || IsDocument || IsConversation || Source.Help is not null ? Source.Key : Source.Url;
    }
    private static string RelaisTicketKey(string id, string url) => ObjectIdentity.Key(url, "Ticket", id);

    /// <summary>One question of the conversation: as it was typed, as it would be transmitted, and as the model read it.</summary>
    private sealed record RelaisTurn(RelaisConversation Chat, RelaisTalk Talk, string Question, string Request, bool Listing,
        List<RelaisAgentStep> Steps, Action<string, string> Trace, Action<string> Stage)
    {
        public RelaisReading Reading { get; set; } = new(RelaisReading.Question, "", "");
        public byte[]? Vector { get; set; }
        public RelaisRanking Ranking { get; set; } = new([], new Dictionary<string, double>(), []);
        public bool Refused { get; set; }
        public bool SearchIncomplete { get; set; }
        public string[] Unread { get; init; } = [];
        public HashSet<string>? ExcludedRemedies { get; set; }
        /// <summary>The same remedies read gesture by gesture: another ticket tells one of them in its own words.</summary>
        public RelaisDraftReview.Remedies? ToldRemedies { get; set; }
        public RelaisUserContext? UserContext { get; set; }
        public bool User => Chat.Audience == "user";
        public string ScopedQuestion => Reading.Scoped(Question, Asked.Thread);
        /// <summary>What the next question reads of this one: the ticket it was about stays named.</summary>
        public string KeptQuestion => Reading.Ticket is null ? Question : ScopedQuestion;
        public RelaisAsked Asked => Reading.Kind == RelaisReading.FollowUp ? new(Question, Chat.Thread, Reading.Failed) : new(Question);
    }

    /// <summary>The model could not write: the question is answered without it.</summary>
    private sealed class RelaisWritingException(Exception cause) : Exception(cause.Message, cause);

    /// <summary>The local model, or what the runtime checks put in its place.</summary>
    private RelaisWriter RelaisWriterOf(RelaisLocalModel model) => RelaisJournal.Heard(RelaisTestModel is not { } scripted ? model.WriteAsync : async (writing, text, ct, written) =>
    {
        var result = await scripted(RelaisPrompts.IsUnderstanding(writing) ? "understand" : writing == RelaisPrompts.Talk ? "talk" : writing == RelaisPrompts.General ? "general"
            : RelaisPrompts.IsSameProblem(writing) ? "same" : "write", text, ct);
        written?.Invoke(result);
        return result;
    });

    /// <summary>The same for a live question, where a failure of the model is not one of GLPI.</summary>
    private RelaisWriter RelaisLiveWriterOf(RelaisLocalModel model)
    {
        var write = RelaisWriterOf(model);
        return async (writing, text, ct, written) =>
        {
            try { return await write(writing, text, ct, written); }
            catch (Exception error) when (RelaisAnswer.Failed(error)) { ct.ThrowIfCancellationRequested(); throw new RelaisWritingException(error); }
        };
    }

    /// <summary>Reads the message and answers it. Null leaves the question to the agent: nothing was found, or it asks something else of GLPI.</summary>
    private async Task<object?> AnswerRelaisAsync(RelaisTurn turn, CancellationToken ct)
    {
        var chat = turn.Chat;
        // A greeting or thanks alone need no model.
        if (RelaisMessage.Alone(turn.Question) is { } courtesy) return TalkRelais(chat, RelaisMessage.Greeting, courtesy, turn.Steps, turn.Trace);
        await PrepareRelaisDocumentThreadAsync(turn, ct);
        if (turn.User)
        {
            await RequireRelaisUserTurnAsync(chat, ct, fresh: true);
            turn.UserContext = await RelaisUserContextAsync(turn, ct);
        }
        turn.Stage("Je lis votre message");
        var figures = turn.Talk.Figures;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        turn.Reading = await RelaisReading.ReadAsync(turn.Talk.Write!, turn.Question, chat.Thread, ct, turn.User ? null : turn.Talk.Documents, turn.Talk.Reads);
        // An end user is never answered from a ticket by its number.
        if (!turn.User) turn.Reading = await turn.Reading.FollowAsync(turn.Talk.Write!, turn.Question, chat.Thread, publicOnly: false, ct);
        if (turn.Talk.Search && turn.Reading.Kind is RelaisReading.Talk or RelaisReading.Vague) turn.Reading = turn.Reading with { Kind = RelaisReading.Question };
        RelaisJournal.Understood(turn.Reading, turn.Question);
        (figures.Kind, figures.Failed, figures.UnderstandMs) = (turn.Reading.Kind, turn.Reading.Failed, clock.ElapsedMilliseconds);
        if (turn.Reading.Kind == RelaisReading.Vague) return DescribeRelais(chat, turn.Question, RelaisPrompts.Vague, turn.Steps, turn.Trace);
        if (turn.Reading.Kind == RelaisReading.Talk)
        {
            turn.Trace("talk", "Message de conversation : GLPI n’est pas consulté");
            var said = await RelaisAnswer.TalkAsync(turn.Talk, chat.Thread, turn.Question, ct);
            if (turn.User && !await RelaisUserPiecesCurrentAsync(turn, [], ct))
                return AnsweredRelais(turn, [], RelaisNoAccess, "", (_, _) => "", mode: "changed");
            return RelaisReply(chat, RelaisMessage.Greeting, said, turn.Steps, searchable: said == RelaisChatPolicy.Unknown);
        }

        turn.Stage("Je cherche");
        if (chat.Scope.Length > 0) await Browser.VerifyRelaisScopeAsync(Settings.Copy(), chat.Scope, ct);
        if (turn.Reading.Retold && chat.Cited.Take(RelaisThresholds.Continued).Where(piece => piece.Told.Length > 0).ToList() is { Count: > 0 } told)
        {
            if (turn.User && !await RelaisUserPiecesCurrentAsync(turn, told, ct))
                return AnsweredRelais(turn, [], RelaisNoAccess, "", (_, _) => "", mode: "changed");
            return RetellRelais(turn, told);
        }
        turn.Vector = await RelaisRecall.VectorAsync(turn.Talk, chat.Installation, turn.User, turn.Reading.Words(turn.Question), turn.Reading.Meaning(turn.Question, chat.Thread), ct);
        var found = await SearchRelaisPiecesAsync(turn, ct);
        figures.SearchMs = clock.ElapsedMilliseconds - figures.UnderstandMs;
        if (!turn.User) return await WriteRelaisAsync(turn, found, advise: !turn.Listing, ct, searched: true);
        // An end user is offered only what a published solution or a sheet of the application attests.
        if (await WriteRelaisAsync(turn, found, advise: false, ct) is { } written) return written;
        var continued = turn.Asked.Thread;
        if (continued is null) chat.SupportIssue = turn.Request;
        else if (chat.SupportIssue.Length == 0) chat.SupportIssue = continued.Root.Length > 0 ? continued.Root : continued.Question;
        var draft = DraftFromRequest(chat.SupportIssue, "");
        if (continued is not null && turn.Request != chat.SupportIssue)
            draft = draft with { Description = draft.Description + "\n\nRetour après essai : " + turn.Request };
        var answer = turn.Refused ? RelaisNoAccess : turn.SearchIncomplete ? RelaisIncomplete : RelaisNoSolution;
        KeepRelaisTurn(chat, turn.Question, answer, [], continued: continued);
        return new { conversationId = chat.Id, answer, ticketDraft = draft, steps = turn.Steps, sources = Array.Empty<RelaisAgentCitation>(), searchIncomplete = turn.SearchIncomplete, hasMore = false };
    }

    // Keep literal search terms for the portal (a hyphen or dot may be part of a code).
    // Only the operator's wording supplies evidence of a match. Expansions can find a
    // candidate, but cannot by themselves make its solution relevant.
    private sealed class RelaisTitleFocus
    {
        private readonly HashSet<string> _codes = new(StringComparer.Ordinal), _products = new(StringComparer.Ordinal),
            _details = new(StringComparer.Ordinal), _devices = new(StringComparer.Ordinal), _told = new(StringComparer.Ordinal);
        private readonly RelaisRemedyFit _fit;
        // « …, comment la remettre en service ? » is what the operator wants, and no ticket tells its own breakdown that way. A verb of
        // repair counts as a description only where it is also said elsewhere: « le rétablissement du tunnel échoue, comment le rétablir ? ».
        private static readonly Regex Wish = new(@"\b(?:comment|que faire|quoi faire|quelles?)\b[^.?!;:]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Repair = new(
            @"^(?:(?:re)?mettre|retablir|corriger|reparer|resoudre|depanner|debloquer|retrouver|recuperer|relancer|remedier|regler|eviter|reactiver|service|marche|route|fonction|procedure|suivre)$",
            RegexOptions.CultureInvariant);
        private HashSet<string> Described => _told.Count > 0 ? _told : _details;
        internal string Diagnostic => _fit.DiagnosticTerm;
        internal bool NamesDiagnostic(string text) => Diagnostic.Length > 0 && _fit.MatchesDiagnostic(text);
        internal readonly string[] Terms;
        internal readonly string[] HistoryTerms;
        internal bool ExactIncident(string text)
        {
            var keys = TicketLibraryResolutionService.RelaisContentWords(text);
            return Anchored && HasSymptom && _codes.IsSubsetOf(keys) && _products.IsSubsetOf(keys)
                && Described.IsSubsetOf(keys) && _devices.IsSubsetOf(keys) && Evaluate(text).Complete;
        }
        /// <summary>The same for a question that names no product and no code, as « en visioconférence, mes correspondants ne m’entendent
        /// plus »: all that it describes when that is two words, most of it otherwise. Read it in a title and a description, never in a remedy.</summary>
        internal bool SameReport(string report)
        {
            var described = Described;
            if (Anchored || described.Count < 2) return false;
            var keys = TicketLibraryResolutionService.RelaisContentWords(report);
            var shared = keys.Count(described.Contains);
            return (described.Count == 2 ? shared == 2 : shared * 3 >= described.Count * 2) && Evaluate(report).Complete;
        }
        /// <summary>Whether a ticket is about what the question names or describes. Another application with the same symptom is not.</summary>
        internal bool Concerns(string text) => Anchored ? Evaluate(text).Specific
            : TicketLibraryResolutionService.RelaisContentWords(text).Count(Described.Contains) * 2 >= Described.Count;
        internal bool Anchored => _codes.Count > 0 || _products.Count > 0;
        internal bool HasSymptom { get; }
        private static readonly Regex Stated = new(
            @"^(?:(?:indisponible|inaccessible|injoignable|introuvable|inutilisable|impossible|informatique|metier)s?|(?:concerne|bloque|arrete|plante|coupe|fige|ferme|refuse|limite|interrompu|suspendu)e?s?|lente?s?|(?:reste|affiche|fonctionne|demarre|tombe|rame)(?:nt)?|repond(?:ent)?)$",
            RegexOptions.CultureInvariant);
        private static bool Generic(string word) => SupportStop.Contains(word) ||
            word is "problemes" or "incidents" or "soucis" or "pannes" or "impossibles" or "erreurs"
            or "tickets" or "ticket" or "glpi" or "resolus"
            or "ouverts" or "clos" or "actifs" or "fermes" or "anciens" or "application" or "appli" or "logiciel" or "outil"
            or "progiciel" or "module" or "code" or "erreur" or "error" or "statut" or "http" or "https";
        internal readonly record struct Match(int Codes, int Products, int Details, int Devices, bool Specific, bool Complete);
        internal RelaisTitleFocus(string question, IEnumerable<string> expansions, RelaisRemedyFit? fit = null)
        {
            _fit = fit ?? new(question);
            var named = Regex.Matches(question,
                @"\b(?:application|appli|logiciel|progiciel|outil|portail|service|module|client|plateforme)\s+(?:[«""“']\s*)?([\p{L}\d][\p{L}\d_.-]{1,63})",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                // « service indisponible » tells a state. Taken for a name, it made the tickets of every other application look specific.
                .Where(m => !Stated.IsMatch(DashboardService.Normalize(m.Groups[1].Value)))
                .SelectMany(m => TicketLibraryResolutionService.RelaisContentWords(m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
            var numeric = Regex.Matches(question, @"\b(?:code|erreur|error|http|statut)\s*[:=-]?\s*(\d{2,12})\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
            var literal = new List<(string Text, int Priority)>();
            var stated = TicketLibraryResolutionService.RelaisContentWords(Wish.Replace(question, " ")).ToHashSet(StringComparer.Ordinal);
            foreach (var term in RelaisMessage.SearchTerms(question))
            {
                var word = TicketLibraryResolutionService.RelaisNormalize(term.Text);
                if (word.Length > 64 || Generic(word) && !(word == "glpi" && named.Contains(term.Key))) continue;
                if (term.Code || numeric.Contains(word)) { _codes.Add(term.Key); literal.Add((term.Text, 0)); }
                else if (word.All(char.IsDigit)) continue;
                else if (!term.Subject && NamesDiagnostic(term.Text)) { _details.Add(term.Key); _told.Add(term.Key); }
                else if (named.Contains(term.Key) && !RelaisMessage.IsVague(term)) { _products.Add(term.Key); literal.Add((term.Text, 1)); }
                else if (SupportBroad.Contains(word) || term.Broad || !term.Subject && RelaisIncidentFocus.ConnectionTerm(word))
                { _devices.Add(term.Key); literal.Add((term.Text, 4)); }
                else if (term.Subject || term.Text.Length >= 2 && term.Text.All(char.IsUpper))
                { _products.Add(term.Key); literal.Add((term.Text, 2)); }
                else if (word.Length >= 3 && (!RelaisMessage.IsVague(term) || word.StartsWith("bloqu", StringComparison.Ordinal)
                    || word.StartsWith("plant", StringComparison.Ordinal) || word.StartsWith("coup", StringComparison.Ordinal)))
                {
                    _details.Add(term.Key); literal.Add((term.Text, 3));
                    if (stated.Contains(term.Key) || !Repair.IsMatch(word)) _told.Add(term.Key);
                }
            }
            // A portal filter is a single substring. Search the named failure
            // before a popular product. The history FTS can intersect both,
            // even if the failure is mentioned only in a follow-up.
            HasSymptom = Diagnostic.Length > 0 || _codes.Count > 0 || _details.Count > 0 ||
                Anchored && RelaisIncidentFocus.ConnectionTerm(question);
            if (Diagnostic.Length > 0) literal.Add((Diagnostic, -1));
            var ordered = literal.OrderBy(item => item.Priority).Select(item => item.Text).ToArray();
            HistoryTerms = ordered.Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            var extra = expansions.SelectMany(text => RelaisMessage.Distinctive(text))
                .Where(term => term.Text.Length is >= 3 and <= 64 && !term.Text.All(char.IsDigit) &&
                    !Generic(TicketLibraryResolutionService.RelaisNormalize(term.Text)) &&
                    !SupportBroad.Contains(TicketLibraryResolutionService.RelaisNormalize(term.Text))).Select(term => term.Text);
            // GLPI interprets each term as a separate search, not an AND.
            // Keep the symptom in the local intersection and title scoring,
            // without a second global query for "connexion" or "coupures".
            Terms = ordered.Concat(extra).Concat(literal.Where(item => item.Priority >= 3 && item.Text.Length > 4 &&
                    item.Text.EndsWith('s') && !item.Text.Any(char.IsDigit)).Select(item => item.Text[..^1]))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where((text, index) => index == 0 || !Anchored || !RelaisIncidentFocus.ConnectionTerm(text))
                .Take(RelaisTitleSearches).ToArray();
        }

        internal Match Evaluate(string text)
        {
            var keys = TicketLibraryResolutionService.RelaisContentWords(text);
            int codes = keys.Count(_codes.Contains), products = keys.Count(_products.Contains),
                details = keys.Count(_details.Contains), devices = keys.Count(_devices.Contains);
            var specific = (_codes.Count == 0 || codes > 0) && (_products.Count == 0 || products > 0) &&
                (codes + products + details > 0 || _details.Count == 0 && devices > 0);
            var complete = specific && _fit.MatchesDiagnostic(text) && (_details.Count == 0 || details > 0 || Diagnostic.Length > 0)
                && (_devices.Count == 0 || devices > 0 || codes + products > 0);
            return new(codes, products, details, devices, specific, complete);
        }
    }

    private static string RelaisReported(RelaisPiece piece) => piece.Title + "\n" + piece.Problem;

    /// <summary>A solution written for the very breakdown that the question describes.</summary>
    private static bool SameIncident(RelaisTitleFocus focus, RelaisPiece piece) => piece.Source.TicketId.Length > 0 && IsRecordedSolution(piece.Source) &&
        (focus.ExactIncident(RelaisReported(piece) + "\n" + piece.Source.Text) || focus.SameReport(RelaisReported(piece)));

    /// <summary>The solutions of the same breakdown come first, and are quoted even when they repeat neither the device nor the symptom. Beside
    /// one of them, the solution of another application or of another failure is no second source: « remplacez le galet d’entraînement » repairs
    /// no printer that is offline.</summary>
    private static List<RelaisPiece> SameIncidentFirst(RelaisTitleFocus focus, IEnumerable<RelaisPiece> found, Func<RelaisPiece, bool>? eligible = null)
    {
        var pieces = found.Select(p => SameIncident(focus, p) ? p with { Precise = true } : p).OrderByDescending(p => p.Precise)
            .Where(p => eligible is null || eligible(p)).ToList();
        if (pieces.Any(p => p.Precise))
            pieces.RemoveAll(p => !p.Precise && p.Source.TicketId.Length > 0 && !focus.Concerns(RelaisReported(p) + "\n" + p.Source.Text));
        return pieces;
    }

    /// <summary>After « ça n’a pas suffi », once every solution of the same breakdown was told, another subject is no other lead. A ticket that
    /// shares too few words with the question stays when the reranker, having read what it reports, takes it for the same incident.</summary>
    private static async Task<List<RelaisPiece>> ReportedAlikeAsync(Func<string, IReadOnlyList<string>, CancellationToken, Task<float[]?>>? rank, string asked,
        RelaisTitleFocus focus, List<RelaisPiece> pieces, CancellationToken ct)
    {
        if (pieces.Any(p => p.Precise) || rank is null) return pieces;
        var doubtful = pieces.Where(p => !focus.Concerns(focus.Anchored ? RelaisReported(p) + "\n" + p.Source.Text : RelaisReported(p))).ToList();
        if (doubtful.Count == 0) return pieces;
        float[]? scores;
        try
        {
            scores = await rank(RelaisVectors.Cut(asked, RelaisSearch.RankedQuestion),
                doubtful.Select(p => RelaisVectors.Cut(RelaisReported(p), RelaisSearch.RankedCharacters)).ToList(), ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return pieces; }
        if (scores is null || scores.Length != doubtful.Count) return pieces;
        // The same breakdown told in other words often scores below 0: on the fictional tickets, -3 keeps 33 of its 96 reports instead of 13, and 3 of
        // the 1,248 reports of other breakdowns instead of 2.
        var apart = doubtful.Where((_, i) => !(scores[i] >= RelaisThresholds.MeantScore)).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        return pieces.Where(p => !apart.Contains(p.Key)).ToList();
    }

    // A request to grant access and a failure of an existing service can name
    // the same product. Compare the reported symptoms, not the remedy applied.
    private sealed class RelaisIncidentFocus
    {
        private static readonly Regex AccessRequest = new(
            @"\b(?:(?:demand\w*|donn\w*|accord\w*|attribu\w*|ajout\w*|cre\w*|ouvrir|ouverture|activ\w*|besoin|obtenir|fournir|mise en place)\b.{0,42}\b(?:droits?|acces|comptes?|habilitations?|autorisations?|permissions?)|(?:nouveaux?|nouvel|nouvelle|premier) (?:arrivants?|utilisateurs?|comptes?|acces|habilitation)|habiliter|habilitation)\b", RegexOptions.CultureInvariant);
        private static readonly Regex Failure = new(
            @"\b(?:pannes?|incidents?|problemes?|soucis?|dysfonctionn\w*|erreurs?|echecs?|echou\w*|impossible|indisponible|inaccessible|refuse\w*|bloqu\w*|intermittent\w*|coupure\w*|deconne\w*|perte|expire\w*|plus (?:d )?acces|(?:fonctionne|marche|arrive|parvient|peut|peux|connecte|ouvre|repond) (?:plus|pas|jamais))\b", RegexOptions.CultureInvariant);
        private static readonly Regex SignIn = new(
            @"\b(?:(?:re)?connexions?|(?:re)?connect(?:e(?:r|s|z|nt|es?)?|ion|ait|ant)?|authentifi\w*|login|ouverture de session|identifiants?|mot de passe|acces (?:\w+ )?(?:impossible|refuse\w*|bloque\w*)|plus (?:d )?acces|acceder)\b", RegexOptions.CultureInvariant);
        private static readonly Regex Drops = new(
            @"\b(?:deconnexions?|deconnect\w*|coupures?|(?:se )?coupe(?:nt)?|decroch\w*|intermittent\w*|instabl\w*|pertes? (?:de |du |de la )?(?:connexion|liaison|reseau|session))\b", RegexOptions.CultureInvariant);
        private static readonly Regex Refusal = new(
            @"\b(?:impossible\w*|echecs?|echou\w*|refus\w*|bloqu\w*|invalide\w*|inaccessible\w*|(?:arrive|parvient|peut|peux|connecte) (?:plus|pas|jamais)|(?:pas|plus) (?:de connexion|d acces))\b", RegexOptions.CultureInvariant);
        internal static bool ConnectionTerm(string term)
        {
            var word = DashboardService.Normalize(term);
            return SignIn.IsMatch(word) || Drops.IsMatch(word);
        }
        private readonly bool _signIn, _blocked, _drops;
        internal const int SameFailure = 4;
        internal bool ConnectionIssue => Incident && (_signIn || _drops);
        private readonly RelaisRemedyFit _fit;
        private readonly RelaisTitleFocus _subject;
        internal bool Incident { get; }
        internal RelaisIncidentFocus(string question, bool incident)
        {
            _fit = new(question);
            _subject = new(question, [], _fit);
            var text = DashboardService.Normalize(question);
            _signIn = SignIn.IsMatch(text);
            var blocked = _signIn && Refusal.IsMatch(text);
            var drops = Drops.IsMatch(text);
            // An operator may report both a disconnection and a failed
            // reconnection. Only distinguish the two when the request does.
            _blocked = blocked && !drops;
            _drops = drops && !blocked;
            Incident = (incident || Failure.IsMatch(text) || Regex.IsMatch(text,
                @"\b(?:resolutions?|solutions?|resoudre|corriger|reparer|resolu|regle|depanner|depannage|precedents?|remedier|correctifs?)\b",
                RegexOptions.CultureInvariant)) && !GrantOnly(text);
        }
        private static bool GrantOnly(string text) => AccessRequest.IsMatch(text) && !Failure.IsMatch(text);
        internal bool Unrelated(string title, string problem) => Symptom(title + " " + problem) < 0;
        internal bool Unrelated(string title, RelaisLiveDetail detail) =>
            Unrelated(title, detail.Problem) || Incident && !Failure.IsMatch(DashboardService.Normalize(title + " " + detail.Problem))
                && detail.Evidence.Any(e => e.Event is "Description initiale" or "Suivi" && e.Visibility != "Privée" &&
                    Unrelated(title, e.Body));

        // A product mentioned in a signature, another task or the author's name
        // does not connect an otherwise unrelated procedure to this incident.
        internal bool Applicable(string title, string problem, string action, string? outcome = null, string? reportedSymptom = null)
        {
            if (!Incident) return true;
            if (RelaisAdministrativeClosure.Only(action) || _fit.Conflicts(action, outcome)) return false;
            if (!_fit.MatchesDiagnostic(title, problem, action, outcome, reportedSymptom)) return false;
            if (!_subject.Anchored) return true;
            // A product can be named in the description and its error code
            // only in the intervention. Never combine unrelated timeline rows.
            return _subject.Evaluate(title + "\n" + problem + "\n" + action + "\n" + outcome).Specific;
        }

        internal static string PublicDiagnostic(RelaisRemedyFit fit, string title, RelaisLiveDetail detail)
        {
            // A public follow-up may clarify the symptom, but it cannot supply
            // the action, its confirmation or a missing product for another row.
            if (fit.DiagnosticTerm.Length == 0 || detail.Reserve.Length > 0) return "";
            var report = detail.Evidence.FirstOrDefault(e =>
                e.Event == "Suivi" && e.PublicHistory && e.Reserve.Length == 0 && !e.AdministrativeClosure &&
                fit.MatchesDiagnostic(e.Body) && !RelaisAdministrativeClosure.Only(e.Body) &&
                !GrantOnly(DashboardService.Normalize(title + " " + e.Body)));
            return report is null ? "" : RelaisLibraryTools.DiagnosticLine(fit, report.Body);
        }

        internal bool Applicable(string title, RelaisLiveDetail detail, RelaisLiveEvidence block) =>
            Applicable(title, detail.Problem, block.Body.Length > 0 ? block.Body : block.Text, block.Confirmation?.Text,
                PublicDiagnostic(_fit, title, detail));

        internal bool Applicable(string title, RelaisLiveDetail detail, string excerpt)
        {
            var block = detail.Evidence.FirstOrDefault(e => e.VerifiedRemedy && e.Text == excerpt)
                ?? detail.Evidence.FirstOrDefault(e => e.VerifiedRemedy && excerpt.Length > 0 && e.Text.Contains(excerpt, StringComparison.Ordinal));
            return block is not null && Applicable(title, detail, block);
        }
        internal int Symptom(string report)
        {
            if (!Incident) return 0;
            var text = DashboardService.Normalize(report);
            if (GrantOnly(text)) return -1;
            if (_blocked || _drops)
            {
                var blocked = SignIn.IsMatch(text) && Refusal.IsMatch(text);
                var drops = Drops.IsMatch(text);
                if (_blocked && blocked || _drops && drops) return SameFailure;
                if (blocked || drops) return -1;
            }
            var failure = Failure.IsMatch(text);
            if (_signIn && SignIn.IsMatch(text)) return failure ? 3 : 2;
            return failure ? 1 : 0;
        }

        internal bool UsefulTitle(RelaisTitleFocus.Match match, string title)
        {
            if (!Incident) return match.Complete;
            var symptom = Symptom(title);
            // A generic product failure is insufficient for a connection
            // incident. Do not lose other explicit qualifiers in the title.
            if (ConnectionIssue && _subject.Diagnostic.Length == 0)
                return match.Complete && symptom >= 2;
            return match.Complete && symptom > 0;
        }

        // An intervention lacking a confirmed outcome is only a lead.
        // Keep its single original block for the date, visibility and citation anchor.
        internal static RelaisLiveEvidence? FollowUp(RelaisLiveDetail detail)
        {
            if (detail.Reserve.Length > 0 || detail.Evidence.Any(e => e.Reserve.Length > 0)) return null;
            foreach (var item in detail.Evidence)
            {
                if (item.HistoryResolution || item.Event is not ("Suivi" or "Tâche") || item.Visibility == "Privée" || item.Body.Length == 0) continue;
                var text = DashboardService.Normalize(item.Body);
                if (item.Body.Contains('?') || Regex.IsMatch(text,
                    @"\b(?:si|pourrait|devrait|prevu\w*|a tester|a faire|a confirmer|a prevoir|en attente|merci de|sans succes|ne fonctionne (?:pas|plus)|non (?:effectue|resolu|fait)|pas (?:encore )?(?:effectue|resolu|fait))\b")) continue;
                if (RelaisAdministrativeClosure.Only(item.Body)) continue;
                if (RelaisHistoryProof.Completed(item.Body) || RelaisAttribution.RecordedOperation(item.Body) || RelaisAttribution.RecordedOutcome(item.Body) ||
                    Regex.IsMatch(text, @"\b(?:(?:correctif|patch|mise a jour|correction|reinitialisation|reinstallation|reconfiguration|redemarrage) (?:a ete )?(?:appliqu|install|effectu|realis|fait)e?s?"
                        + @"|(?:application|installation|mise en place) (?:du|d un) (?:correctif|patch)|(?:ai|avons|a) (?:applique|installe) (?:le|un) (?:patch|correctif)"
                        + @"|(?:connexion|acces|service|fonctionnement|authentification|test) (?:est |a ete )?(?:retabli\w*|confirme\w*|fonctionnel\w*|valide\w*|ok)"
                        + @"|(?:confirme|confirment) (?:le bon fonctionnement|(?:que )?(?:ca |cela |tout )?(?:fonctionne|marche)))\b"))
                    return item;
            }
            return null;
        }
    }

    /// <summary>What GLPI and the kept tickets hold about a question, at most three pieces. What this workstation keeps is read only as far
    /// as the session still sees it in GLPI.</summary>
    private async Task<List<RelaisPiece>> SearchRelaisPiecesAsync(RelaisTurn turn, CancellationToken ct, bool liveFirst = false)
    {
        var (chat, reading, user, settings) = (turn.Chat, turn.Reading, turn.User, Settings.Copy());
        _relaisProbe?.Plans.Add(new("application", new("solutions", Text: reading.Search)));
        // What the previous answer was drawn from counts for more in what precises it. What did not help is left out.
        // OpenCode can reformulate a search, but cannot undo the operator's native filters.
        var original = turn.Request.Length > 0 ? turn.Request : turn.Question;
        RelaisLiveQuery[] filters = user ? [new()] : RelaisIncidentFilters(original);
        var filter = filters[0];
        var allStatuses = filter.StatusCode is null && filter.StatusGroup.Length == 0;
        var filtered = filter != new RelaisLiveQuery();
        var cited = !filtered && turn.Asked is { Thread: not null, Failed: false } ? chat.Cited.Where(p => !p.IsSheet && !p.IsDocument && !p.IsConversation).ToList() : [];
        var said = turn.Asked is { Failed: true, Thread: { } thread } ? thread.Said : [];
        var pieces = cited.Where(p => p.Unranked).Take(RelaisThresholds.Continued).ToList();
        bool Known(string key) => said.Contains(key) || RelaisRecall.Leaves(turn.Talk.Recall, key) || pieces.Any(p => p.Key == key);
        // The GLPI excerpt includes the author and date. The same procedure
        // copied to another ticket can therefore have a different excerpt.
        var triedBodies = reading.Failed
            ? chat.Citations.Where(c => c.VerifiedSolution && c.TicketId.Length > 0 &&
                  c.Context is { Anchor.Length: > 0 } && said.Contains(RelaisTicketKey(c.TicketId, c.Url)))
                .Select(c => RelaisVectors.Flat(c.Context!.Anchor)).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;
        var toldRemedies = turn.ToldRemedies ?? (triedBodies is { Count: > 0 } ? new RelaisDraftReview.Remedies(original, triedBodies) : null);
        bool Tried(RelaisLiveEvidence item) => turn.ExcludedRemedies?.Contains(RelaisVectors.Flat(item.Text)) == true ||
            item.Body.Length > 0 && triedBodies?.Contains(RelaisVectors.Flat(item.Body)) == true ||
            toldRemedies?.Holds(item.Body.Length > 0 ? item.Body : item.Text) == true;

        if (user)
        {
            var terms = SupportSearchText(TicketLibraryResolutionService.RelaisTerms(reading.Subject.Length > 0 ? reading.Subject : reading.Search.Length > 0 ? reading.Search : turn.Question));
            if (terms.Length > 0)
                await Try(async () =>
                {
                    turn.Trace("solutions", "Recherche dans la FAQ publiée de votre portail GLPI");
                    foreach (var article in (await Browser.SearchPublicFaqAsync(settings, terms, ct)).Where(a => !Known(a.Url)))
                        pieces.Add(RelaisFaqPiece(chat, article, terms));
                });
        }
        // A live solution search is not scoped to the current dashboard or to the cached library.
        // Keep the published FAQ and personal access rules for end users unchanged.
        liveFirst |= !user && !RelaisDocumentsOnly(DashboardService.Normalize(turn.Question));
        var requested = RelaisAttribution.ReferencedIds(original);
        if (requested.Count == 0) requested = RelaisAttribution.ReferencedIds(turn.ScopedQuestion);
        var incident = !user && !turn.Listing ? RelaisIncidentSubject(original, chat.Thread) : "";
        var shortIncident = !user && !turn.Listing && requested.Count == 0 &&
            (RelaisMessage.SearchTerms(original).Any(t => t.Subject || t.Code || t.Broad) ||
                Regex.IsMatch(DashboardService.Normalize(original), @"\b(?:anciens?|precedents?|historique|incidents?)\b"));
        var intent = new RelaisIncidentFocus(user || turn.Listing ? "" : original, incident.Length > 0 || shortIncident);
        var subject = new RelaisTitleFocus(original, []);
        // Three solutions about something else do not end a search: they are kept, but the next tickets are read all the same.
        bool Answers(RelaisPiece p) => p.Source.VerifiedSolution && (requested.Contains(p.Source.TicketId) || subject.Concerns(RelaisReported(p) + "\n" + p.Source.Text));
        int Nearness(RelaisPiece p) => SameIncident(subject, p) ? 2 : Answers(p) ? 1 : 0;
        bool Unrelated(string id, string title, string problem) => !requested.Contains(id) && intent.Unrelated(title, problem);
        pieces.RemoveAll(piece => Unrelated(piece.Source.TicketId, piece.Title, piece.Problem) ||
            piece.Source.VerifiedSolution && !requested.Contains(piece.Source.TicketId) &&
            !intent.Applicable(piece.Title, piece.Problem, piece.Source.Text, piece.Source.Context?.Confirmation?.Text));
        var onlyRequested = !user && requested.Count > 0 && (RelaisAttribution.Choose(original, [], []).Exclusive
            || RelaisAttribution.Choose(turn.ScopedQuestion, [], []).Exclusive);
        // A revalidated resolution can answer a repeat incident without a new global
        // search. Never short-circuit a specific filter, an explicit refresh or a failed attempt.
        if (intent.Incident && !user && !filtered && !turn.Listing && !reading.Failed && !turn.Asked.Failed &&
            requested.Count == 0 && Observation is not null && !Regex.IsMatch(DashboardService.Normalize(original),
                @"\b(?:actualise|recherche a nouveau|nouveaux|recents|derniers|aujourd hui|tous (?:les )?(?:tickets|statuts|incidents)|toutes les fiches|ouverts et fermes|actifs et clos|en direct)\b"))
        {
            var match = new RelaisTitleFocus(original, new[] { incident, turn.Question, reading.Subject });
            if (match.Anchored)
            {
                foreach (var (detail, passage) in RelaisKbzaSolutions)
                {
                    if (detail.Hit is not { } hit || Known(RelaisTicketKey(hit.Id, hit.Url)) || detail.Reserve.Length > 0 ||
                        LibraryCollectionScopePlanner.ParseStatusCode(hit.Status) is not (5 or 6) ||
                        !intent.UsefulTitle(match.Evaluate(hit.Title + " " + detail.Problem), hit.Title + " " + detail.Problem) ||
                        intent.Unrelated(hit.Title, detail) || RelaisAdministrativeClosure.Only(passage) ||
                        !detail.Evidence.Any(e => KbzaEligibleSolution(e) && e.Text == passage && intent.Applicable(hit.Title, detail, e))) continue;
                    BindRelaisScope(chat, detail.Scope);
                    var recalledPiece = RelaisTicketPiece(chat, detail, hit.Title, passage, "Solution GLPI retrouvée par KBZA · #" + detail.Id)
                        with { NativeStatus = hit.Status, NativeDate = hit.Created };
                    var selected = await RankRelaisCandidatesAsync(turn.Talk, original, new[] { recalledPiece }, item => item.Text, ct);
                    if (selected.Length == 0) continue;
                    chat.CompletedReads.Add(hit.Id);
                    RelaisTurnFacts.Current?.KnowledgeMatch();
                    turn.Trace("memory", "Résolution retrouvée par KBZA, accès et contenu vérifiés dans GLPI.");
                    return selected.ToList();
                }
            }
        }
        bool directMatch = false;
        if (!user && liveFirst) await ReadTitlesAsync();
        if (directMatch) return pieces;
        // Keep leads for context, but let a checked resolution from local
        // history displace a lead. Keep them in Known to avoid duplicate reads.
        var fillWithResolutions = intent.Incident && requested.Count == 0 && !user && !turn.Listing;
        var remaining = RelaisThresholds.Tickets - pieces.Count(p => !fillWithResolutions || Answers(p));
        if (!filtered && !onlyRequested && remaining > 0 && !RelaisTurnFacts.Exhausted) await Try(ReadKeptAsync);
        // Titles are searched where the kept tickets say too little. An end user sees no ticket of anyone else.
        if (!user && !liveFirst && pieces.Count < RelaisThresholds.Tickets
            && (pieces.Count < 2 || RelaisAttribution.ReferencedIds(turn.ScopedQuestion).Any(id => pieces.All(p => p.Source.TicketId != id)))) await ReadTitlesAsync();
        if (RelaisTurnFacts.Exhausted && RelaisTurnFacts.Current is { } budget) turn.SearchIncomplete = budget.Incomplete = true;
        return pieces.OrderByDescending(p => fillWithResolutions && p.Source.VerifiedSolution).ThenByDescending(p => fillWithResolutions ? Nearness(p) : 0)
            .Take(RelaisThresholds.Tickets).ToList();

        // A refusal of GLPI leaves out what it refused, while the session and its scope provably hold.
        async Task Try(Func<Task> read)
        {
            ct.ThrowIfCancellationRequested();
            if (RelaisTurnFacts.Exhausted)
            {
                if (!turn.SearchIncomplete) turn.Trace("solutions", "Fin du temps de recherche. Les passages déjà vérifiés sont conservés.");
                turn.SearchIncomplete = true;
                if (RelaisTurnFacts.Current is { } budget) budget.Incomplete = true;
                return;
            }
            try { await read(); }
            catch (Exception error) when (error is not RelaisScopeChangedException && error is InvalidOperationException or InvalidDataException or TimeoutException)
            {
                ct.ThrowIfCancellationRequested();
                turn.SearchIncomplete = true;
                if (RelaisTurnFacts.Current is { } facts) facts.Incomplete = true;
                if (user && chat.Scope.Length == 0) turn.Refused = true;
                else if (!await RelaisTurnHoldsAsync(chat, ct)) throw;
                turn.Trace("solutions", "GLPI n’a pas permis cette lecture : " + ClipRelais(error.Message, 200));
            }
        }

        async Task ReadKeptAsync()
        {
            turn.Ranking = await RelaisSearch.RankAsync(TicketLibrary, chat.Installation, reading.Words(turn.Question), turn.Vector, user, ct, cited.Select(p => p.Key).ToList(), turn.ScopedQuestion, turn.Talk.Recall, turn.Talk.Meaning);
            var cases = await RelaisSearch.ReadAsync(TicketLibrary, chat.Installation, turn.Ranking, turn.Question + " " + reading.Search, turn.Asked.Failed ? said : null, user, ct, turn.Talk.Rank);
            if (cases.Count == 0) return;
            turn.Trace("solutions", "Vérification dans GLPI des solutions conservées sur ce poste");
            // Select before the live-read budget. A more distant candidate may be the only one documenting the requested action.
            var members = cases.SelectMany((found, group) => found.Also.Prepend(found.Ticket).Select(view => (View: view, Group: group))).ToList();
            var choice = RelaisAttribution.Choose(RelaisAttribution.ForThread(turn.ScopedQuestion, turn.Asked.Thread), turn.Asked.Thread?.Cited ?? [],
                members.Select(m => RelaisAttributionItem.Of(m.View, user)).ToList(), turn.Talk.Recall);
            var sources = choice.Evidence.Concat(choice.Nearby).Distinct().Select(index => members[index])
                .Select(m => TicketLibraryRelaisAssistant.Source(m.View, m.Group, user));
            await TicketLibraryRelaisAssistant.CorroborateAsync(sources.Where(s => !Known(s.Key) && toldRemedies?.Holds(s.Excerpt) != true &&
                !((turn.Asked.Failed || reading.Failed) && chat.CompletedReads.Contains(s.Ticket.Id))), async source =>
            {
                if (turn.Refused) return false;
                var retained = false;
                await Try(async () =>
                {
                    if (await CorroborateRelaisAsync(chat, source, ct) is not { } seen) return;
                    if (!user && intent.Incident) chat.CompletedReads.Add(seen.Detail.Id);
                    if (seen.Detail.Hit is { } current && ActiveReport(current.Status)) return;
                    if (reading.Failed && seen.Detail.Evidence.Any(e => e.VerifiedRemedy && Tried(e) &&
                        e.Text.Contains(seen.Excerpt, StringComparison.Ordinal))) return;
                    if (!user && !requested.Contains(seen.Detail.Id) && (intent.Unrelated(seen.Title, seen.Detail) ||
                        !intent.Applicable(seen.Title, seen.Detail, seen.Excerpt))) return;
                    pieces.Add(RelaisTicketPiece(chat, seen.Detail, seen.Title, seen.Excerpt, "Cache et GLPI · solution #" + seen.Detail.Id, turn.Ranking.Closeness(source.Key)) with { Precise = cases[source.Group].Precise });
                    retained = true;
                });
                return retained;
            }, remaining);
        }

        async Task ReadTitlesAsync()
        {
            var words = TicketLibraryResolutionService.RelaisContentWords(original).ToHashSet(StringComparer.Ordinal);
            var focus = new RelaisTitleFocus(original, new[] { incident, turn.Question, reading.Subject, reading.Search }.Concat(turn.Talk.Recall?.Widened ?? []));
            var terms = focus.Terms;
            var diagnostic = intent.Incident && !turn.Listing && requested.Count == 0 ? focus.Diagnostic : "";
            var hits = new Dictionary<string, RelaisLiveHit>(StringComparer.Ordinal);
            var indexed = new HashSet<string>(StringComparer.Ordinal);
            var active = new HashSet<string>(StringComparer.Ordinal);
            var historical = new HashSet<string>(StringComparer.Ordinal);
            var native = new HashSet<string>(StringComparer.Ordinal);
            var describedIds = new HashSet<string>(StringComparer.Ordinal);
            var diagnosticIds = new HashSet<string>(StringComparer.Ordinal);
            (string Titles, string History)? checkedScopes = null;
            var contentIds = new List<string>();
            var historyLeads = new List<string>();
            bool Fresh(string id) => !chat.CompletedReads.Contains(id) &&
                !Known(RelaisTicketKey(id, chat.Installation + "/front/ticket.form.php?id=" + id));
            var useHistory = intent.Incident && !turn.Listing && requested.Count == 0 && Observation is not null &&
                !RelaisDocumentsOnly(DashboardService.Normalize(original));
            var passageQuery = turn.Question == original ? turn.Vector : turn.Talk.Meaning.QuestionVector([RelaisVectors.Cut(original)]);
            var canCompare = PassageQueryReady(passageQuery) ||
                turn.Question != original && turn.Talk.Vectors is not null && turn.Talk.Meaning.View.State != "fallback";
            // Readiness only changes the order of work. A restored index may be
            // usable without a current background job. Always check its scope.
            var fastHistory = useHistory && !filtered && focus.Anchored && focus.HasSymptom && PassageQueryReady(passageQuery) &&
                _historyBge is { Counts.ReadyPassages: > 0, State: not "retry" } progress &&
                progress.Source == TicketSearchIndexSourceKey() &&
                !Regex.IsMatch(DashboardService.Normalize(original),
                    @"\b(?:actualise|recherche a nouveau|nouveaux|recents|derniers|aujourd hui|tous|toutes|en direct|liste|compare|combien)\b");
            // What the cache knows of a ticket only chooses which one is opened first: each read costs more than a second. Nothing of it is told
            // before GLPI has shown the ticket again, and a ticket that the cache does not know keeps its place.
            var outlines = new Dictionary<string, HistoryOutline>(StringComparer.Ordinal);
            var fruitless = new HashSet<string>(StringComparer.Ordinal);
            var documented = new HashSet<string>(StringComparer.Ordinal);
            var repaired = new Dictionary<string, bool>(StringComparer.Ordinal);
            async Task OutlineAsync(IEnumerable<string> ids)
            {
                var wanted = ids.Where(id => !outlines.ContainsKey(id)).Distinct(StringComparer.Ordinal).Take(400).ToArray();
                if (!useHistory || wanted.Length == 0 || checkedScopes is not { } seen || seen.History.Length == 0) return;
                try
                {
                    foreach (var (id, outline) in await TicketLibrary.HistoryOutlinesAsync(chat.Installation, seen.History, wanted, ct))
                    {
                        outlines[id] = outline;
                        if (outline.Status is not { } status) continue;
                        // Closed without an answer. After « ça n'a pas suffi », a ticket that is still open comes after those that were solved.
                        var closed = status is 5 or 6;
                        if (closed ? !outline.Documented : reading.Failed) fruitless.Add(id);
                        else if (closed) documented.Add(id);
                    }
                }
                catch (Exception error) when (OptionalIndexFailure(error) || error is TimeoutException or InvalidCastException)
                {
                    ct.ThrowIfCancellationRequested();
                    RelaisTurnFacts.Current?.IndexFailed();
                }
            }
            // « Application Pivoine inaccessible » answers nothing about Lumen. It would be refused once opened.
            var elsewhere = new Dictionary<string, bool>(StringComparer.Ordinal);
            bool Elsewhere(string id)
            {
                if (!focus.Anchored || !outlines.TryGetValue(id, out var outline) || outline.Text.Length == 0) return false;
                if (!elsewhere.TryGetValue(id, out var other))
                    elsewhere[id] = other = !focus.Evaluate((hits.TryGetValue(id, out var hit) ? hit.Title + "\n" : "") + outline.Title + "\n" + outline.Text).Specific;
                return other;
            }
            // « Le bac 2 bourre » shares neither « apparaît » nor « hors ligne » with the question, wherever the ticket is read: it waits.
            var aside = new Dictionary<string, bool>(StringComparer.Ordinal);
            bool Aside(string id)
            {
                if (focus.Anchored || !focus.HasSymptom || !outlines.TryGetValue(id, out var outline) || outline.Text.Length == 0) return false;
                if (!aside.TryGetValue(id, out var other)) aside[id] = other = !focus.Concerns(outline.Title + "\n" + outline.Text);
                return other;
            }
            // Solved by what was already told.
            bool Repaired(string id)
            {
                if (toldRemedies is null) return false;
                if (!repaired.TryGetValue(id, out var held))
                    repaired[id] = held = outlines.TryGetValue(id, out var outline) && outline.Remedy.Length > 0 && toldRemedies.Holds(outline.Remedy);
                return held;
            }
            string[] Arrange(IEnumerable<string> ids)
            {
                var kept = ids.Where(id => !Elsewhere(id) && !Repaired(id)).ToArray();
                // Two tickets solved the same way are one lead: after « ça n'a pas suffi », the second one waits behind the others.
                var again = new HashSet<string>(StringComparer.Ordinal);
                if (toldRemedies?.Copy() is { } ahead)
                    foreach (var id in kept.Where(id => !fruitless.Contains(id)))
                        if (outlines.TryGetValue(id, out var outline) && outline.Remedy.Length > 0 && !ahead.Adds(outline.Remedy)) again.Add(id);
                return kept.OrderBy(fruitless.Contains).ThenBy(Aside).ThenBy(again.Contains).ToArray();
            }
            async Task CollectHistoryAsync()
            {
                if (!useHistory || RelaisTurnFacts.Exhausted) return;
                if ((canCompare || focus.HistoryTerms.Length > 0) && Observation is { StorageFailed: false })
                {
                    checkedScopes ??= await RelaisIndexScopesAsync(chat, settings, ct);
                    var ids = await RelaisContentIdsAsync(chat, turn.Talk, checkedScopes.Value.History,
                        original, passageQuery, focus.HistoryTerms, diagnostic, HistoryStatusMask(filters), canCompare, ct);
                    var fresh = ids.Where(Fresh).ToArray();
                    await OutlineAsync(fresh.Concat(turn.Unread.Where(Fresh)));
                    contentIds.AddRange(Arrange(fresh));
                }
                if (filtered) return; // Filtered IDs must first pass CheckIdAsync.
                // Do not let an old queue of generic titles displace the new
                // highest-ranked passages, or lose an exact lexical match.
                var queued = Arrange(turn.Unread.Where(Fresh));
                var leads = Arrange(contentIds.Take(2).Union(queued.Take(1)).Union(contentIds.Take(12)).Union(queued));
                foreach (var id in leads)
                {
                    var url = chat.Installation + "/front/ticket.form.php?id=" + id;
                    historyLeads.Add(id);
                    hits.TryAdd(id, new(id, "", "", url));
                }
                if (historyLeads.Count > 0)
                    turn.Trace("index", $"{historyLeads.Count} piste(s) à vérifier dans GLPI à partir des lectures en attente et de l’historique.");
            }
            var opened = new HashSet<string>(StringComparer.Ordinal);
            if (fastHistory)
            {
                await CollectHistoryAsync();
                foreach (var id in historyLeads.Where(id => !fruitless.Contains(id)).Take(reading.Failed ? 2 : 1).ToArray())
                {
                    opened.Add(id);
                    await Try(() => CheckPrecedentAsync(id));
                    if (directMatch) return;
                }
            }

            async Task CheckPrecedentAsync(string id)
            {
                turn.Trace("read", "Vérification d’un précédent dans la session GLPI en cours.");
                var detail = await ReadAndIndexRelaisAsync(chat, id, ct);
                BindRelaisScope(chat, detail.Scope);
                if (detail.Id != id || detail.Hit is not { } hit || hit.Id != id || detail.Url != hits[id].Url ||
                    hit.Url != detail.Url) return;
                chat.CompletedReads.Add(id);
                if (detail.StableScope.Length == 0 || detail.Reserve.Length > 0 ||
                    LibraryCollectionScopePlanner.ParseStatusCode(hit.Status) is not (5 or 6)) return;
                var report = hit.Title + " " + detail.Problem;
                if (!focus.ExactIncident(report) || intent.Symptom(report) <= 0 || intent.Unrelated(hit.Title, detail)) return;
                var remedy = detail.Evidence.FirstOrDefault(e => KbzaEligibleSolution(e) && !Tried(e) &&
                    (e.HistoryResolution || RelaisAttribution.RecordedOperation(e.Body)) && intent.Applicable(hit.Title, detail, e));
                if (remedy is null) return;
                var piece = RelaisTicketPiece(chat, detail, hit.Title, remedy.Text, RelaisTitle(id, hit.Title))
                    // The same symptom and a recorded operation, both verified: after « ça n’a pas suffi », it is still told.
                    with { NativeStatus = hit.Status, NativeDate = hit.Created, Precise = true };
                var ranked = await RankRelaisCandidatesAsync(turn.Talk, original, new[] { piece }, p => p.Text, ct);
                if (ranked.Length == 0) return;
                pieces.AddRange(ranked);
                chat.ResumeIncident = original;
                chat.ResumeScope = detail.Scope;
                chat.ResumeUntil = DateTimeOffset.UtcNow.AddMinutes(10);
                chat.PendingReads.Clear();
                chat.PendingReads.AddRange(historyLeads.Where(k => !chat.CompletedReads.Contains(k)));
                if (chat.PendingReads.Count > 0)
                {
                    turn.SearchIncomplete = true;
                    if (RelaisTurnFacts.Current is { } facts) facts.Incomplete = true;
                }
                turn.Trace("solutions", "Précédent retrouvé dans l’historique. Accès, symptôme et résolution vérifiés dans GLPI.");
                directMatch = true;
            }
            void RegisterHit(RelaisLiveHit hit, RelaisLiveQuery query)
            {
                hits[hit.Id] = hit;
                native.Add(hit.Id);
                if (query.Description) describedIds.Add(hit.Id);
                if (diagnostic.Length > 0 && query.Text == diagnostic) diagnosticIds.Add(hit.Id);
                RememberIncidentStatus(hit, query, active, historical);
            }
            async Task CheckIdAsync(string id, string? expectedUrl = null)
            {
                if (await CheckIncidentIdAsync(chat, settings, filters, id, expectedUrl, ct) is not { } exact ||
                    Known(RelaisTicketKey(id, exact.Hit.Url))) return;
                RegisterHit(exact.Hit, exact.Filter);
                if (expectedUrl is not null) indexed.Add(id);
            }
            if (requested.Count > 0) pieces.RemoveAll(piece => !requested.Contains(piece.Source.TicketId));
            foreach (var id in requested.Where(id => pieces.All(p => p.Source.TicketId != id)).Take(RelaisThresholds.Tickets))
                await Try(() => CheckIdAsync(id));
            var filterChecks = new HashSet<string>(StringComparer.Ordinal);
            async Task AddIndexAsync()
            {
                var checks = 0;
                IReadOnlyList<TicketSearchIndexHit> titles;
                // A disjunction with common words can fill the local page with
                // titles about another failure. A purely numeric filter would
                // look up a ticket ID. Keep the full vector in either case.
                var targeted = diagnostic.Any(char.IsLetter);
                try
                {
                    titles = await RelaisIndexedTitlesAsync(turn, targeted ? diagnostic : reading.Words(turn.Question),
                        ct, checkedScopes, targeted ? diagnosticIds : null);
                }
                catch (Exception error) when (OptionalIndexFailure(error) || error is System.Text.Json.JsonException)
                {
                    ct.ThrowIfCancellationRequested();
                    RelaisTurnFacts.Current?.IndexFailed();
                    return;
                }
                foreach (var hit in titles)
                {
                    if (Known(hit.Key) || reading.Failed && chat.CompletedReads.Contains(hit.Seed.Ticket.Id)) continue;
                    var id = hit.Seed.Ticket.Id;
                    if (native.Contains(id)) { indexed.Add(id); continue; }
                    if (filtered)
                    {
                        // Never let an unconfirmed cached row enter a filtered result or its resume queue.
                        if (checks >= RelaisThresholds.Tickets || RelaisTurnFacts.Exhausted ||
                            !(diagnosticIds.Contains(id) || focus.Evaluate(hit.Seed.Title).Specific || focus.NamesDiagnostic(hit.Seed.Title)) ||
                            !filterChecks.Add(id)) continue;
                        checks++;
                        await CheckIdAsync(id, hit.Seed.Ticket.Url);
                        continue;
                    }
                    indexed.Add(id);
                    if (hit.Seed.StatusCode is 5 or 6) historical.Add(id);
                    // An old title is a lead only. Do not present an index status as a live fact.
                    if (!hits.TryGetValue(id, out var prior) || prior.Title.Length == 0)
                        hits[id] = new(id, hit.Seed.Title, "", hit.Seed.Ticket.Url);
                }
            }
            if (!onlyRequested && !liveFirst) await Try(AddIndexAsync);
            bool UsefulTitle(RelaisLiveHit hit) => intent.UsefulTitle(focus.Evaluate(hit.Title), hit.Title);
            (RelaisLiveQuery Query, string Cursor)? nextHistory = null;
            async Task<(bool More, bool Active, bool Historical)> ReadTitlePageAsync(RelaisLiveQuery query, string? cursor = null)
            {
                var more = false;
                var hasActive = false;
                var hasHistorical = false;
                await Try(async () =>
                {
                    turn.Trace("search", "Recherche GLPI · " + DescribeRelaisQuery(query));
                    var page = await RelaisCandidatePageAsync(chat, settings, query, cursor, ct);
                    chat.ResumeUntil = DateTimeOffset.UtcNow.AddMinutes(10);
                    chat.ResumeScope = page.Scope; chat.PagesRead++;
                    more = page.NextCursor.Length > 0 || page.Total > page.Rows.Count;
                    if (cursor != null && chat.ResumePage?.Page.NextCursor == cursor) chat.ResumePage = null;
                    if (page.NextCursor.Length > 0)
                    {
                        if (chat.ResumePage is not { } saved || query.StatusGroup.Length == 0 &&
                            (diagnostic.Length == 0 || query.Text == diagnostic || saved.Query.Text != diagnostic))
                            chat.ResumePage = (query, page);
                        // Prefer the continuation of an explicitly historical search.
                        // A cursor belongs to the exact query and GLPI scope that produced it.
                        if (cursor is null && (diagnostic.Length == 0 || query.Text == diagnostic || nextHistory is null) &&
                            (query.StatusGroup == "closed" || query.StatusCode is 5 or 6 ||
                            nextHistory is null && query.StatusGroup.Length == 0 && query.StatusCode is null))
                            nextHistory = (query, page.NextCursor);
                    }
                    foreach (var hit in page.Rows)
                    {
                        if (Known(RelaisTicketKey(hit.Id, hit.Url)) || reading.Failed && chat.CompletedReads.Contains(hit.Id)) continue;
                        RegisterHit(hit, query);
                        hasActive |= active.Contains(hit.Id);
                        hasHistorical |= historical.Contains(hit.Id);
                    }
                });
                return (more, hasActive, hasHistorical);
            }
            // A complete all-status page covers both groups. Only split a truncated
            // page for a missing group, retaining the original dates and other filters.
            var historyFirst = allStatuses && !turn.Listing && intent.Incident;
            var searchTime = System.Diagnostics.Stopwatch.StartNew();
            bool SaveReadTime() => historyFirst && historical.Count > 0 && RelaisTurnFacts.Current is { Interactive: false } time
                && time.Exploration <= searchTime.Elapsed;
            bool Covered(HashSet<string> group) => group.Any(id => UsefulTitle(hits[id]) ||
                describedIds.Contains(id) && (diagnostic.Length == 0 || diagnosticIds.Contains(id) && focus.Evaluate(hits[id].Title).Specific));
            async Task SearchPagesAsync(string term, bool description, bool balance)
            {
                foreach (var branch in filters)
                {
                    if (RelaisTurnFacts.Exhausted || SaveReadTime()) break;
                    var query = branch with { Text = term, Description = description };
                    var page = await ReadTitlePageAsync(query);
                    if (!page.More || !balance || !allStatuses || turn.Listing) continue;
                    // Repeating the same term with a status filter does not
                    // improve an already represented group's symptom match.
                    // A missing group on a truncated page still needs a pass.
                    if (!page.Historical && !RelaisTurnFacts.Exhausted && !SaveReadTime())
                        await ReadTitlePageAsync(query with { StatusGroup = "closed" });
                    if (historyFirst && !page.Active && !RelaisTurnFacts.Exhausted && !SaveReadTime())
                        await ReadTitlePageAsync(query with { StatusGroup = "active" });
                }
            }
            if (diagnostic.Length > 0)
                turn.Trace("stage", "Priorité à l’erreur « " + diagnostic + " » dans les titres et descriptions GLPI.");
            for (var i = 0; !onlyRequested && i < terms.Length; i++)
            {
                if (RelaisTurnFacts.Exhausted || i >= 2 && !terms[i].Any(char.IsDigit) && hits.Values.Any(UsefulTitle)) break;
                await SearchPagesAsync(terms[i], description: false, balance: i == 0);
                // Do not stop at the first matching title. The description can
                // contain the exact failure even when the title is just a product.
                if (diagnostic.Length > 0 && terms[i] == diagnostic)
                    await SearchPagesAsync(diagnostic, description: true, balance: true);
                if (SaveReadTime() || historyFirst && Covered(historical) || filtered && hits.Values.Any(UsefulTitle)) break;
                // One wider subject can uncover an error mentioned only in a
                // follow-up. Do not fetch further pages of generic verbs.
                if (diagnostic.Length > 0 && i > 0 && !terms[i].Any(char.IsDigit)) break;
            }
            // An active title match must not prevent finding the solution of an
            // earlier incident whose product appears only in its description.
            if (diagnostic.Length == 0 && !onlyRequested && !turn.Listing && intent.Incident && terms.Length > 0 && !RelaisTurnFacts.Exhausted && !SaveReadTime())
            {
                if (!hits.Values.Any(UsefulTitle)) await SearchPagesAsync(terms[0], description: true, balance: true);
                else if (historyFirst && !Covered(historical))
                    await ReadTitlePageAsync(filter with { Text = terms[0], Description = true, StatusGroup = "closed" });
            }
            if (!fastHistory) await CollectHistoryAsync();
            if (filtered && !RelaisTurnFacts.Exhausted)
            {
                // Every native row already satisfies all the operator's criteria.
                // Other semantic leads must match the same criteria by ID before
                // they can enter the read queue, including on a later resume.
                var queued = turn.Unread.Where(Fresh).ToArray();
                var leads = contentIds.Take(1).Union(queued.Take(1)).Union(contentIds).Union(queued).ToArray();
                foreach (var id in leads.Where(id => !native.Contains(id)).Take(RelaisThresholds.Tickets))
                {
                    if (!filterChecks.Add(id)) continue;
                    await Try(() => CheckIdAsync(id, chat.Installation + "/front/ticket.form.php?id=" + id));
                }
                historyLeads.AddRange(leads.Where(native.Contains).Take(12));
            }
            // The complete title index can cover years beyond the first native results.
            // These are only leads. Each retained ticket must be opened again in the current scope.
            if (!onlyRequested && liveFirst && !RelaisTurnFacts.Exhausted && !SaveReadTime()) await Try(AddIndexAsync);
            foreach (var source in cited.Where(p => !p.Unranked && !Known(p.Key) && (!onlyRequested || requested.Contains(p.Source.TicketId))).Select(p => p.Source))
                hits.TryAdd(source.TicketId, new(source.TicketId, TitleOf(source), "", source.Url));
            if (hits.Count == 0) return;
            await OutlineAsync(hits.Keys);
            var closures = await TicketLibrary.RelaisClosuresAsync(chat.Installation, ct);
            var read = new List<(RelaisPiece Piece, string Text)>();
            async Task<string[]> RankTitlesAsync(string[] pool)
            {
                // The titles closest to the question by their words, and by their meaning where that is possible.
                var matches = pool.Select(id => hits[id]).ToDictionary(hit => hit.Id, hit => focus.Evaluate(hit.Title), StringComparer.Ordinal);
                var symptoms = pool.Select(id => hits[id]).ToDictionary(hit => hit.Id, hit => intent.Symptom(hit.Title), StringComparer.Ordinal);
                // A native description match is a lead, not evidence. Keep it
                // ahead of product-only titles through fusion and reranking.
                if (diagnostic.Length > 0)
                    diagnosticIds.UnionWith(pool.Where(id => focus.NamesDiagnostic(hits[id].Title)));
                bool Relevant(string id) => symptoms[id] >= 0 && (matches[id].Specific || describedIds.Contains(id) || diagnosticIds.Contains(id));
                int Priority(string id)
                {
                    if (!Relevant(id)) return 0;
                    if (diagnosticIds.Contains(id)) return matches[id].Specific ? 2 : 1;
                    return diagnostic.Length == 0 && symptoms[id] == RelaisIncidentFocus.SameFailure && matches[id].Specific ? 1 : 0;
                }
                bool Precedent(string id) => historical.Contains(id) && Relevant(id);
                // Of thirty tickets with one title, those that the cache knows to document a repair are opened before those closed without an answer.
                var byWords = pool.OrderByDescending(Priority).ThenByDescending(Relevant).ThenByDescending(id => matches[id].Codes).ThenBy(fruitless.Contains)
                    .ThenByDescending(id => symptoms[id]).ThenByDescending(id => matches[id].Complete).ThenByDescending(id => matches[id].Products)
                    .ThenByDescending(id => matches[id].Details).ThenByDescending(id => describedIds.Contains(id))
                    .ThenByDescending(id => matches[id].Devices).ThenByDescending(documented.Contains).ThenByDescending(historical.Contains)
                    .ThenByDescending(indexed.Contains).ToArray();
                if (toldRemedies is not null) byWords = byWords.Where(id => !Repaired(id)).ToArray();
                // The lexical prefix can contain the same title dozens of times. Reserve
                // room for distinct descriptions, historical results and the title index.
                string TitleKey(string id) => DashboardService.Normalize(hits[id].Title);
                var currentMatches = byWords.Where(id => historyFirst && active.Contains(id) && Relevant(id)).Take(2).ToArray();
                var precedents = byWords.Where(Precedent).DistinctBy(TitleKey).Take(5).ToArray();
                var targeted = byWords.Where(id => Priority(id) > 0).OrderByDescending(historical.Contains)
                    .DistinctBy(TitleKey).Take(5).ToArray();
                var named = requested.Where(matches.ContainsKey).Union(targeted).Union(precedents).Union(currentMatches).Union(byWords.DistinctBy(TitleKey).Take(22))
                    .Union(byWords.Where(describedIds.Contains).Take(5)).Union(byWords.Where(indexed.Contains).Take(8))
                    .Union(byWords).Take(40).ToArray();
                var vectors = turn.Vector is null ? null : await RelaisAnswer.VectorsAsync(turn.Talk, named.Select(id => hits[id].Title).ToArray(), ct);
                var ranking = RelaisSearch.Fuse(named, vectors is null ? [] :
                    named.Select((id, i) => (Id: id, Score: RelaisVectors.Cosine(turn.Vector, vectors[i]))).OrderByDescending(x => x.Score).Select(x => x.Id).ToArray(),
                    cited.Select(p => p.Source.TicketId).Where(named.Contains).ToList(),
                    turn.Talk.Recall is not { } recall ? null : named.Where(id => recall.Worked.Contains(RelaisTicketKey(id, hits[id].Url))).ToList(), query: turn.Question);
                if (vectors is not null) turn.Talk.Meaning.Tickets(named.Select(id => RelaisTicketKey(id, hits[id].Url)));
                var candidates = requested.Where(matches.ContainsKey).Union(targeted).Union(precedents.Take(2)).Union(currentMatches.Take(1)).Union(byWords.Where(Relevant).Take(2))
                    .Union(ranking.Where(Precedent).Take(2))
                    .Union(ranking.Where(id => indexed.Contains(id) && Relevant(id)).Take(1))
                    .Union(ranking.Where(describedIds.Contains).Take(1)).Union(ranking.DistinctBy(TitleKey)).Union(ranking).Take(12).ToArray();
                candidates = await RankRelaisCandidatesAsync(turn.Talk, original, candidates, id => hits[id].Title, ct,
                    id => requested.Contains(id));
                // Preserve reranker order within each evidence tier. A historical ticket gets
                // a place only when it matches the request. Named tickets always come first.
                var ordered = candidates.Where(id => !requested.Contains(id)).OrderByDescending(Priority).ThenByDescending(Relevant)
                    .ThenByDescending(id => matches[id].Codes).ThenBy(fruitless.Contains).ThenByDescending(id => symptoms[id])
                    .ThenByDescending(id => matches[id].Complete).ToArray();
                var previous = ordered.Where(Precedent).ToArray();
                return requested.Where(matches.ContainsKey)
                    .Union(ordered.Where(id => Priority(id) > 0).OrderByDescending(Priority)
                        .ThenByDescending(historical.Contains).DistinctBy(TitleKey).Take(3))
                    .Union(previous.Take(historyFirst ? 1 : 0)).Union(ordered.Take(1))
                    .Union(previous.Take(historyFirst ? 2 : 1)).Union(ordered.Where(currentMatches.Contains).Take(1))
                    .Union(ordered.Where(id => indexed.Contains(id) && Relevant(id)).Take(1))
                    .Union(ordered.DistinctBy(TitleKey)).Union(ordered).Take(12).ToArray();
            }
            var inspected = 0;
            var unanswered = 0;
            async Task InspectAsync(string[] candidates, int limit)
            {
                RelaisTurnFacts.Current?.CandidateTickets(candidates.Take(10), true);
                chat.PendingReads.AddRange(candidates.Where(id => !chat.CompletedReads.Contains(id)));
                foreach (var candidate in candidates.Select(id => hits[id]))
                    await Try(async () =>
                    {
                        var hit = candidate;
                        if (pieces.Count + read.Count(item => Answers(item.Piece)) >= RelaisThresholds.Tickets
                            || inspected >= limit) return;
                        // Three tickets closed without an answer say that none is documented. The others stay in the queue of a longer search.
                        if (fruitless.Contains(hit.Id) && !opened.Contains(hit.Id) && ++unanswered > RelaisThresholds.Tickets) return;
                        // A precedent already opened for this question is read again from memory: it does not take the place of another ticket.
                        var charged = !opened.Contains(hit.Id);
                        if (charged) inspected++;
                        void Spare() { if (charged) inspected--; }
                        turn.Trace("read", "Lecture de la fiche GLPI #" + hit.Id);
                        var detail = await ReadAndIndexRelaisAsync(chat, hit.Id, ct);
                        BindRelaisScope(chat, detail.Scope);
                        chat.PendingReads.Remove(hit.Id); chat.CompletedReads.Add(hit.Id);
                        chat.ResumeScope = detail.Scope;
                        if (chat.ResumeUntil == default) chat.ResumeUntil = DateTimeOffset.UtcNow.AddMinutes(10);
                        if (detail.Id != hit.Id || detail.Url != hit.Url) return;
                        if (detail.Hit is { } current)
                        {
                            if (current.Id != hit.Id || current.Url != hit.Url) return;
                            if (filtered && !MatchesIncidentStatus(filters, current.Status)) return;
                            hit = current;
                        }
                        else if (contentIds.Contains(hit.Id)) return;
                        var titleText = RelaisConfirmedTitle(detail, native.Contains(hit.Id) ? hit.Title : "");
                        if (!requested.Contains(hit.Id) && intent.Unrelated(titleText, detail))
                        {
                            // An incoming title or semantic lead can hide the
                            // opposite failure. Preserve room for the next case.
                            if (intent.ConnectionIssue) Spare();
                            return;
                        }
                        // The portal may have returned a fuzzy match. A broad
                        // lead cannot stand in for the reported fault, even in
                        // the list of unconfirmed observations.
                        if (diagnostic.Length > 0 && !focus.NamesDiagnostic(titleText) && !focus.NamesDiagnostic(detail.Problem) &&
                            !detail.Evidence.Any(e => !e.AdministrativeClosure && (e.VerifiedRemedy || e.PublicHistory) &&
                                (focus.NamesDiagnostic(e.Body) || e.Confirmation is { } result && focus.NamesDiagnostic(result.Text))))
                            return;
                        // A nearby title is only a lead. Confirm the named application and
                        // code against the opened ticket before accepting a proposed fix.
                        if (!requested.Contains(hit.Id) && focus.Anchored &&
                            !focus.Evaluate(titleText + "\n" + detail.Problem).Specific &&
                            !detail.Evidence.Any(e => e.Event is "Description initiale" or "Suivi" or "Tâche" or "Solution" &&
                                focus.Evaluate(titleText + "\n" + detail.Problem + "\n" + e.Body + "\n" + e.Confirmation?.Text).Specific)) return;
                        // The solution that documents a fix and speaks most of the question.
                        var title = TicketLibraryResolutionService.RelaisContentWords(titleText).ToHashSet(StringComparer.Ordinal);
                        var matchingIncident = !requested.Contains(hit.Id) && intent.Incident &&
                            intent.Symptom(titleText + " " + detail.Problem) > 0;
                        var unresolved = active.Contains(hit.Id) || ActiveReport(hit.Status) ||
                            contentIds.Contains(hit.Id) && LibraryCollectionScopePlanner.ParseStatusCode(hit.Status) is not (5 or 6);
                        // Administrative closures can answer an explicit ticket history
                        // question, but cannot take up a solution slot for an incident.
                        var closure = detail.Evidence.FirstOrDefault(e => e.AdministrativeClosure);
                        var verified = detail.Evidence.Where(e => !unresolved && e.VerifiedRemedy && e.Reserve.Length == 0).ToArray();
                        var compatible = verified.Where(e => requested.Contains(hit.Id) || !Tried(e) && intent.Applicable(titleText, detail, e)).ToArray();
                        if (verified.Length > 0 && compatible.Length == 0)
                        {
                            RelaisTurnFacts.Current?.UnrelatedRemedy(hit.Id);
                            Spare();
                            return;
                        }
                        // A confirmation can identify the product when the title
                        // is generic. Score only this action and its own outcome.
                        var solution = compatible
                            .Where(e => e.HistoryResolution || closures.Documents(TicketLibraryResolutionService.RelaisContentWords(e.Text), title) ||
                                (requested.Contains(hit.Id) || matchingIncident) && RelaisAttribution.RecordedOperation(e.Text))
                            .OrderByDescending(e => TicketLibraryResolutionService.RelaisContentWords(
                                (e.Body.Length > 0 ? e.Body : e.Text) + " " + e.Confirmation?.Text).Count(words.Contains))
                            .ThenBy(e => e.HistoryResolution).FirstOrDefault();
                        var attempt = solution is null && (matchingIncident || intent.Incident && focus.Anchored)
                            ? RelaisIncidentFocus.FollowUp(detail) : null;
                        if (solution is null && closure is not null && !detail.Evidence.Any(e => e.VerifiedRemedy))
                        {
                            if (requested.Contains(hit.Id))
                            {
                                var source = CiteRelais(chat, RelaisTitle(hit.Id, titleText), closure.Text,
                                    detail.Id, detail.Url, detail: detail, block: closure);
                                read.Add((new RelaisPiece("Clôture administrative, sans résolution documentée :\n" + source.Text, source)
                                    { Title = titleText, NativeStatus = hit.Status, NativeDate = hit.Created, Problem = detail.Problem }, closure.Text));
                                return;
                            }
                            // The ranked list is finite. Look past this entry without
                            // charging it against the useful ticket quota.
                            Spare();
                            if (attempt is null) return;
                        }
                        if (solution is not null)
                        {
                            // Re-embed the live passage for the final relevance
                            // check. A long description must not clip the action.
                            var text = contentIds.Contains(hit.Id)
                                ? RelaisVectors.Cut((solution.Body.Length > 0 ? solution.Body : solution.Text) +
                                    "\n" + solution.Confirmation?.Text + "\n" + titleText + "\n" + detail.Problem)
                                : RelaisVectors.Text(titleText, "", detail.Problem, solution.Text);
                            read.Add((RelaisTicketPiece(chat, detail, titleText, solution.Text, RelaisTitle(hit.Id, titleText))
                                with { NativeStatus = hit.Status, NativeDate = hit.Created }, text));
                        }
                        else if (attempt is { } followUp)
                        {
                            var displayed = RelaisVectors.Flat(titleText);
                            var source = CiteRelais(chat, RelaisTitle(hit.Id, displayed), followUp.Body, detail.Id, detail.Url,
                                verifiedSolution: false, detail: detail, block: followUp);
                            read.Add((new RelaisPiece("Suivi lu dans le ticket, sans solution GLPI confirmée :\n" + source.Text, source)
                            {
                                Title = displayed, NativeStatus = hit.Status, NativeDate = hit.Created, Intervention = source.Text,
                                TitleFromDetail = titleText.Length > 0, Problem = detail.Problem,
                                Told = "Suivi du ticket « " + displayed + " », sans solution GLPI confirmée"
                            }, RelaisVectors.Text(titleText, "", detail.Problem, source.Text)));
                        }
                        else
                        {
                            var observed = string.Join("\n", new[] { detail.Reserve, detail.Problem }.Concat(detail.Evidence
                                .Where(item => !item.VerifiedRemedy && item.Event != "Solution").Select(item => item.Text))).Trim();
                            if (observed.Length > 0)
                            {
                                var passage = RelaisVectors.Cut(observed, 1200);
                                var displayedTitle = RelaisVectors.Flat(titleText);
                                var source = CiteRelais(chat, RelaisTitle(hit.Id, displayedTitle), passage, detail.Id, detail.Url, verifiedSolution: false, detail: detail);
                                read.Add((new RelaisPiece("Éléments lus dans un ticket, sans résolution confirmée :\n" + passage, source)
                                    { Title = displayedTitle, NativeStatus = hit.Status, NativeDate = hit.Created, TitleFromDetail = titleText.Length > 0, Problem = detail.Problem, Told = "Passage du ticket « " + displayedTitle + " », résultat non confirmé" }, observed));
                            }
                        }
                    });
            }
            chat.PendingReads.Clear();
            chat.ResumeIncident = intent.Incident && requested.Count == 0 ? original : "";
            var titled = hits.Keys.Where(id => (!historyLeads.Contains(id) || hits[id].Title.Length > 0) && !Elsewhere(id)).ToArray();
            var rankedTitles = titled.Length == 0 ? [] : await RankTitlesAsync(titled);
            var contentLeads = contentIds.Where(historyLeads.Contains).Take(reading.Failed ? 3 : 2);
            var matchingReports = rankedTitles.Where(id => diagnostic.Length == 0 && intent.ConnectionIssue && requested.Count == 0 &&
                historical.Contains(id) && intent.Symptom(hits[id].Title) == RelaisIncidentFocus.SameFailure && focus.Evaluate(hits[id].Title).Specific)
                .DistinctBy(id => DashboardService.Normalize(hits[id].Title)).Take(2);
            var shortlist = matchingReports.Union(rankedTitles.Where(diagnosticIds.Contains).Take(1))
                .Union(contentLeads.Take(diagnostic.Length > 0 ? 1 : 0))
                .Union(rankedTitles.Where(diagnosticIds.Contains).Take(3))
                .Union(rankedTitles.Take(reading.Failed ? 0 : 1)).Union(historyLeads.Take(2))
                .Union(contentLeads).Union(turn.Unread.Where(historyLeads.Contains).Take(1))
                .Union(rankedTitles).Union(historyLeads).ToArray();
            if (intent.ConnectionIssue && diagnostic.Length == 0 && requested.Count == 0)
                shortlist = shortlist.OrderBy(id => intent.Symptom(hits[id].Title) < 0).ToArray();
            if (outlines.Count > 0) shortlist = Arrange(shortlist);
            await InspectAsync(shortlist, RelaisTurnFacts.Candidates);
            // Do not turn a closed-without-answer notice into a stopping criterion.
            // When the ranked batch produced no remedy, inspect one further filtered
            // page. Further exploration is explicit and uses the saved continuation.
            if (intent.Incident && !turn.Listing && requested.Count == 0 && nextHistory is { } next &&
                (diagnostic.Length == 0 || next.Query.Text == diagnostic) &&
                !RelaisTurnFacts.Exhausted && !pieces.Any(p => p.Source.VerifiedSolution) &&
                !read.Any(item => item.Piece.Source.VerifiedSolution))
            {
                var before = native.ToHashSet(StringComparer.Ordinal);
                turn.Trace("search", "Aucune résolution adaptée dans les fiches relues. Lecture de la page suivante du même filtre GLPI.");
                await ReadTitlePageAsync(next.Query, next.Cursor);
                var unseen = native.Where(id => !before.Contains(id) && !chat.CompletedReads.Contains(id)
                    && !chat.PendingReads.Contains(id)).ToArray();
                await OutlineAsync(unseen);
                unseen = unseen.Where(id => !Elsewhere(id)).ToArray();
                if (unseen.Length > 0)
                {
                    var ranked = await RankTitlesAsync(unseen);
                    await InspectAsync(outlines.Count > 0 ? Arrange(ranked) : ranked, inspected + RelaisTurnFacts.Candidates);
                }
            }
            if (chat.PendingReads.Count > 0 || chat.ResumePage is not null)
            {
                turn.SearchIncomplete = true;
                if (RelaisTurnFacts.Current is { } facts) facts.Incomplete = true;
            }
            // How close each one read is, as a kept ticket is.
            var closeness = turn.Vector is null ? null : await RelaisAnswer.VectorsAsync(turn.Talk, read.Select(r => r.Text).ToArray(), ct);
            if (closeness is not null) turn.Talk.Meaning.Tickets(read.Select(item => item.Piece.Key));
            int ReportMatch(RelaisPiece piece) => intent.Symptom(piece.Title + " " + piece.Problem);
            foreach (var i in Enumerable.Range(0, read.Count).OrderByDescending(i => requested.Contains(read[i].Piece.Source.TicketId))
                .ThenByDescending(i => read[i].Piece.Source.VerifiedSolution)
                .ThenByDescending(i => intent.Incident ? Nearness(read[i].Piece) : 0)
                .ThenByDescending(i => ReportMatch(read[i].Piece))
                .ThenByDescending(i => read[i].Piece.Intervention.Length > 0)
                .ThenByDescending(i => historical.Contains(read[i].Piece.Source.TicketId)))
            {
                double? close = closeness is null ? null : RelaisVectors.Cosine(turn.Vector, closeness[i]);
                var exact = requested.Contains(read[i].Piece.Source.TicketId);
                if ((exact || turn.Ranking.Reads(close, turn.Asked.Failed)) && pieces.Count < RelaisThresholds.Tickets) pieces.Add(read[i].Piece with { Closeness = close, Precise = exact });
            }
        }
    }

    private const string RelaisTitlePrefix = "Ticket #";
    // The browser title can be a generic tab caption. Only fall back to a
    // title returned by GLPI under the current identity, never an old index.
    private static string RelaisConfirmedTitle(RelaisLiveDetail detail, string currentTitle)
    {
        static bool Specific(string? title) => !string.IsNullOrWhiteSpace(title) &&
            !Regex.IsMatch(DashboardService.Normalize(title), @"^(?:glpi )?(?:tickets? )?(?:n )?\d+(?: glpi)?$");
        var tab = detail.Evidence.FirstOrDefault(e => e.Label == "Titre")?.Text;
        if (Specific(tab)) return tab!;
        if (detail.Hit is { } hit && hit.Id == detail.Id && hit.Url == detail.Url && Specific(hit.Title)) return hit.Title;
        return Specific(currentTitle) ? currentTitle : "";
    }
    private static string RelaisTitle(string id, string title) => RelaisTitlePrefix + id + " · " + title;
    private static string TitleOf(RelaisAgentCitation source) => source.Label.StartsWith(RelaisTitlePrefix + source.TicketId + " · ", StringComparison.Ordinal)
        ? source.Label[(RelaisTitlePrefix + source.TicketId + " · ").Length..] : "";

    private static RelaisPiece RelaisTicketPiece(RelaisConversation chat, RelaisLiveDetail detail, string title, string solution, string label, double? closeness = null)
    {
        var user = chat.Audience == "user";
        if (user) return RelaisUserHelpPiece(chat, "solution", label, solution, detail.Url, ticket: detail.Id, closeness: closeness);
        var shown = user ? "" : RelaisVectors.Flat(title);
        return new(RelaisAnswer.TicketPiece(title, "", detail.Problem, solution, user), CiteRelais(chat, label, solution, detail.Id, detail.Url, true, detail), closeness)
        { Title = shown, Problem = detail.Problem, Told = RelaisPrompts.TicketTold(shown) };
    }

    // Compare opposing instructions about the same target, including an explicit negation.
    // Label both original sources; neither their age nor the model can decide which applies.
    private static List<RelaisPiece> ConflictingRelaisProcedures(IEnumerable<RelaisPiece> pieces)
    {
        var pairs = new (string Positive, string Negative)[]
        {
            ("activ|enclench|allum", "desactiv|coup|eteind"),
            ("install|deploy", "desinstall|retir|supprim"),
            ("autoris|permett|accept", "interdi|refus|bloqu"),
            ("ouvr|ouvrir", "ferm"), ("ajout|cre", "supprim|retir"),
            ("branch|connect", "debranch|deconnect"), ("demarr|lanc", "arret|stopp"),
            ("conserv|gard", "supprim|effac"), ("utilis|employ", "evit|abandonn")
        };
        var options = new List<(RelaisPiece Piece, int Pair, bool Positive, HashSet<string> Objects)>();
        foreach (var piece in pieces.Where(p => p.Source.VerifiedSolution || p.IsDocument).DistinctBy(p => p.Key))
        foreach (var clause in System.Text.RegularExpressions.Regex.Split(piece.Source.Text, @"[\r\n;!?]+|[.] +"))
        {
            var words = DashboardService.Normalize(clause).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; i++)
            for (int j = 0; j < pairs.Length; j++)
            {
                bool Stem(string stems) => stems.Split('|').Any(stem => words[i].StartsWith(stem, StringComparison.Ordinal));
                var positive = Stem(pairs[j].Positive);
                if (!positive && !Stem(pairs[j].Negative)) continue;
                if (words.Skip(Math.Max(0, i - 3)).Take(Math.Min(i, 3)).Any(w => w is "pas" or "jamais" or "sans")
                    || words.ElementAtOrDefault(i + 1) is "pas" or "jamais") positive = !positive;
                var targets = words.Where((w, index) => index != i && w.Length >= 3 && !w.All(char.IsDigit) &&
                    w is not ("les" or "des" or "dans" or "avec" or "pour" or "pas" or "sur" or "est" or "une" or "par" or "sous" or "version" or "puis" or "jamais"))
                    .Select(w => w.TrimEnd('s')).ToHashSet(StringComparer.Ordinal);
                if (options.Any(item => item.Pair == j && item.Piece.Key != piece.Key && item.Positive != positive &&
                    (targets.Count == 0 || item.Objects.Count == 0 || targets.Overlaps(item.Objects))))
                {
                    var other = options.First(item => item.Pair == j && item.Piece.Key != piece.Key && item.Positive != positive &&
                        (targets.Count == 0 || item.Objects.Count == 0 || targets.Overlaps(item.Objects)));
                    return [other.Piece, piece];
                }
                options.Add((piece, j, positive, targets));
            }
        }
        return [];
    }

    private const string RelaisAlternatives = "Deux sources indiquent des procédures potentiellement incompatibles. Examinez-les séparément [1] [2]. Quelle version, quel site et quel environnement sont concernés ?";

    /// <summary>Writes the answer from what was found and the sheets of the application, or general advice when it is wanted. Null when
    /// nothing found is useful. Right after the search, sheets answer alone only when they speak of the problem: the agent looks further
    /// before anything is said without a source.</summary>
    private async Task<object?> WriteRelaisAsync(RelaisTurn turn, IReadOnlyList<RelaisPiece> found, bool advise, CancellationToken ct, bool searched = false)
    {
        var (chat, talk, reading, asked) = (turn.Chat, turn.Talk, turn.Reading, turn.Asked);
        var procedure = RelaisAdministrativeClosure.RequestsProcedure(turn.Question);
        var directIncident = !turn.User && !turn.Listing && RelaisIncidentSubject(
            turn.Request.Length > 0 ? turn.Request : turn.Question, chat.Thread).Length > 0;
        // Previous versions could keep an administrative closure as a solution.
        // Exclude it before attribution, including nearby tickets and retries.
        // An explicit question about a recorded ticket can still read its history.
        if (procedure || directIncident)
            found = found.Where(p => p.Source.TicketId.Length == 0 || !RelaisAdministrativeClosure.Only(p.Source.Text)).ToList();
        var tickets = found.Where(p => p.Source.TicketId.Length > 0).ToList();
        var attribution = RelaisAttribution.Choose(RelaisAttribution.ForThread(turn.ScopedQuestion, asked.Thread), asked.Thread?.Cited ?? [],
            tickets.Select(p => new RelaisAttributionItem(turn.User ? p.Source.Key : p.Key, turn.User ? "" : p.Source.TicketId,
                turn.User ? "" : p.Title, turn.User ? "" : p.Problem, p.Source.VerifiedSolution ? p.Source.Text : "")
                { Confirmation = p.Source.Context?.Confirmation?.Text }).ToList(), talk.Recall);
        var admitted = attribution.Evidence.Select(index => tickets[index]).ToHashSet();
        var questionWords = TicketLibraryResolutionService.RelaisContentWords(turn.Question).ToHashSet(StringComparer.Ordinal);
        // An operator may ask about an observation in a ticket just read. Only that ticket and the words in its actual passage qualify.
        bool Observed(RelaisPiece p) => !turn.User && !procedure && !p.Source.VerifiedSolution && p.Unranked
            && asked.Thread?.Cited.Contains(p.Key) == true && !asked.Failed
            && TicketLibraryResolutionService.RelaisContentWords(p.Source.Text).Distinct().Count(questionWords.Contains) >= 2;
        var evidence = found.Where(p => p.Source.TicketId.Length == 0 ? !attribution.Exclusive
            : Observed(p) || admitted.Contains(p) && p.Source.VerifiedSolution).ToList();
        RelaisBeside BesideEvidence(IReadOnlyList<(RelaisSheet Sheet, double? Closeness)> ranked) => RelaisAnswer.Beside(asked, reading.Search,
            evidence.Select(p => (p.Title, p.Closeness)).ToList(), evidence.Any(p => p.Precise), ranked, talk.Sheets);
        var beside = BesideEvidence([]);
        // For an incident, no sheet stands beside a ticket that speaks of it, and only the sheets about its symptom can be shown. Reading the
        // others with the reranker took up to seven seconds of a laptop's processor and changed nothing.
        if (!attribution.Exclusive && !(directIncident && beside.Certain))
        {
            var need = directIncident ? new RelaisTitleFocus(turn.Request.Length > 0 ? turn.Request : turn.Question, []) : null;
            beside = BesideEvidence(await RelaisSheets.RankAsync(TicketLibrary, talk.Sheets, reading.Words(turn.Question), turn.Vector, ct,
                talk.Recall, talk.Meaning, talk.Rank, need is null ? null : sheet => need.HasSymptom && need.Evaluate(sheet.VectorText).Complete));
        }
        talk.Figures.Found(turn.Vector is not null, turn.Ranking, found.Count, beside);
        var sheets = beside.Sheets.Select(s => RelaisSheetPiece(chat, s)).ToList();
        var observations = attribution.Nearby.Select(index => tickets[index]).ToList();
        if (!turn.User && !attribution.Exclusive && !asked.Failed)
        {
            // A documented attempt remains inspectable even when there is no verified
            // solution. The attribution rules still control every claim about a fix.
            var attempts = tickets.Where((piece, i) => piece.Intervention.Length > 0 && !attribution.Excluded.Contains(i));
            observations = attempts.Union(observations).ToList();
        }
        if (observations.Count == 0 && !attribution.Exclusive && !turn.User && !asked.Failed && turn.Vector is not null)
        {
            // A strong semantic match with a named object may be offered for inspection even if its symptom was paraphrased.
            var closest = tickets.Where((p, i) => !attribution.Excluded.Contains(i) && p.Closeness >= RelaisThresholds.TicketTells &&
                    TicketLibraryResolutionService.RelaisContentWords(p.Title).Any(questionWords.Contains))
                .OrderByDescending(p => p.Closeness).FirstOrDefault();
            if (closest is not null) observations.Add(closest);
        }
        RelaisPiece? titleObservation = null;
        if (talk.Quotes && turn.Vector is null && !turn.User && !asked.Failed && !attribution.Exclusive && evidence.Count == 0 && observations.Count == 0)
        {
            // With no embedding or documented fix, a reread GLPI title can still identify the incident to inspect.
            // A device class such as « imprimante » cannot turn a shared brand into a matching symptom.
            var specific = TicketLibraryResolutionService.RelaisQueryTerms(turn.Question).Where(term => !SupportBroad.Contains(DashboardService.Normalize(term.Text)))
                .Select(term => term.Key).ToHashSet(StringComparer.Ordinal);
            var titles = tickets.Where(p => p.TitleFromDetail && !p.Source.VerifiedSolution).Select(p => (Ticket: p, Matches: TicketLibraryResolutionService.RelaisContentWords(p.Title).Count(specific.Contains)))
                .Where(hit => hit.Matches >= 2).OrderByDescending(hit => hit.Matches).Take(2).ToList();
            if (titles.Count > 0 && (titles.Count == 1 || titles[0].Matches > titles[1].Matches))
            {
                titleObservation = titles[0].Ticket;
                observations.Add(titleObservation);
            }
        }
        var hasObservedTicket = !turn.User && observations.Count > 0;
        if (!beside.SheetSure && (directIncident || talk.Quotes && hasObservedTicket && evidence.Count == 0)) sheets.Clear();
        var documents = !attribution.Exclusive && !turn.User && talk.Documents is { } library
            ? (await library.SearchAsync(RelaisRecall.Words(talk.Recall, reading.Words(turn.Question)), turn.Vector, ct, talk.Meaning, rank: talk.Rank))
                .Where(match => !asked.Told.Contains(match.Source.Key) && !RelaisRecall.Leaves(talk.Recall, match.Source.Key)).ToList() : [];
        var documentPieces = documents.Select(match => RelaisDocumentPiece(match.Source, match.Closeness, match.Certain));
        var pieces = documentPieces.Concat(beside.First || talk.Quotes && beside.SheetSure ? sheets.Concat(evidence) : evidence.Concat(sheets)).ToList();
        var alternatives = !turn.User && attribution.Unconfirmed.Length == 0 ? ConflictingRelaisProcedures(pieces) : [];
        if (alternatives.Count > 0)
        {
            if (chat.Scope.Length > 0) await Browser.VerifyRelaisScopeAsync(Settings.Copy(), chat.Scope, ct);
            if (talk.Documents is { } docs && !await docs.CurrentAsync(alternatives.Select(p => p.Source.Document).OfType<RelaisDocumentSource>(), ct))
                return AnsweredRelais(turn, [], RelaisDocumentRecall.Changed().Message, "", (_, _) => "", mode: "changed");
            return AnsweredRelais(turn, alternatives, RelaisAlternatives, reading.Search, (text, _) => text);
        }
        var certain = beside.Certain || attribution.Grounded && evidence.Count > 0 || documents.Any(match => match.Certain);
        talk.Figures.Documents = documents.Count;
        RelaisJournal.Note("choix", () => new { exclusif = attribution.Exclusive, atteste = attribution.Grounded, nonConfirme = attribution.Unconfirmed,
            lus = tickets.Select(p => p.Key), retenus = evidence.Where(p => p.Source.TicketId.Length > 0).Select(p => p.Key) });
        RelaisJournal.Note("pieces", () => new { pieces = pieces.Select((p, i) => new { n = i + 1, genre = p.IsDocument ? "document" : p.IsSheet ? "fiche" : "ticket", cle = p.Key, titre = p.Title.Length > 0 ? p.Title : p.Source.Label,
            texte = RelaisJournal.Cut(p.Text) }) });
        if (searched && found.Count == 0 && documents.Count == 0 && !attribution.Exclusive && (turn.Listing || !beside.Certain)) return null;
        turn.Stage("J’écris");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (_relaisProbe is { } probe) probe.SynthesisTried = true;
        turn.Trace("answer", RelaisAnswer.Counted(talk.Quotes ? "Citation de " : "Rédaction à partir de ", talk.Quotes ? "Rien d’assez proche à citer" : "Rédaction sans source assez proche", (evidence.Count, "source vérifiée", "sources vérifiées"), (sheets.Count, "fiche intégrée", "fiches intégrées"), (documents.Count, "passage de document", "passages de documents")));
        if (talk.Quotes) turn.Trace("answer", OpenCodeControlsChat ? RelaisAnswer.Gathered : RelaisAnswer.Quoted);
        // Without a model, an end user is shown what the published FAQ of the portal answers: a model that only reads shows no less, and
        // nothing else unsure. The solution of a ticket that the agent read is quoted in what follows it.
        static bool Published(RelaisPiece p) => p.Unranked && p.Source.VerifiedSolution;
        var faq = turn.User && !beside.Certain && evidence.Any(Published);
        string Told(RelaisPiece p) => p.Told.Length > 0 ? p.Told : !turn.User && Published(p) && p.Source.TicketId.Length > 0 ? RelaisPrompts.TicketTold(TitleOf(p.Source)) : "";
        var quoted = pieces.Select(p => (Told(p), (IReadOnlyList<string>)(Told(p).Length > 0 && (!faq || Published(p)) ? RelaisAnswerText.Steps(p.Source.Text) : []))).ToList();
        // A model that writes would show nothing while it writes under strict evidence: the passages found are shown first.
        if (!turn.User && attribution.Unconfirmed.Length == 0) RelaisAnswer.ShowEarly(talk, quoted, certain || faq, asked);
        RelaisWritten written;
        using var synthesis = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (RelaisTurnFacts.Current is { Interactive: false } time) synthesis.CancelAfter(time.Remaining);
        try
        {
            written = attribution.Unconfirmed.Length > 0 ? new RelaisWritten("", []) : talk.Quotes ? RelaisAnswer.Quote(quoted, certain || faq, turn.Vector is null && !turn.User, asked)
                : await RelaisAnswer.ComposeAsync(talk.Write!, pieces.Select(p => p.Text).ToList(), sheets.Count > 0, certain, advise, asked, talk.Written, synthesis.Token, documents.Count > 0,
                    pieces.Select(p => p.Source.Text).ToList());
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && synthesis.IsCancellationRequested)
        {
            turn.SearchIncomplete = true;
            if (RelaisTurnFacts.Current is { } current) current.Incomplete = true;
            turn.Trace("answer", "Fin de la rédaction. Restitution des extraits déjà vérifiés.");
            written = RelaisAnswer.Quote(quoted, certain || faq, turn.Vector is null && !turn.User, asked);
        }
        var refused = RelaisAnswer.QuoteRefused(talk, written, quoted, certain || faq, asked);
        if (!talk.Quotes && !asked.Failed && written is { Text.Length: 0, Cited.Count: 0 }
            && (attribution.Grounded || RelaisAnswer.CanQuoteReportedStep(asked, attribution, turn.User,
                evidence is [var only] && admitted.Contains(only) && only.Source.VerifiedSolution ? only.Source.Text : null)))
        {
            var established = quoted.Select((q, i) => admitted.Contains(pieces[i]) && evidence.Contains(pieces[i])
                ? q : (q.Item1, (IReadOnlyList<string>)[]));
            var original = RelaisAnswer.Quote(established, true, false, asked);
            if (original.Cited.Count > 0) refused = original;
        }
        if (refused is not null) { written = refused; turn.Trace("answer", RelaisAnswer.Refused); }
        RelaisJournal.Note("ecriture", () => new { cites = written.Cited, caracteres = written.Text.Length, refusee = refused is not null, citation = talk.Quotes });
        if (documents.Count > 0 && !await talk.Documents!.CurrentAsync(documents.Select(match => match.Source), ct))
        {
            talk.Written?.Invoke("");
            return AnsweredRelais(turn, [], RelaisDocumentRecall.Changed().Message, "", (_, _) => "", mode: "changed");
        }
        talk.Figures.WriteMs = clock.ElapsedMilliseconds;
        var fromSheets = written.Cited.Count(number => pieces[number - 1].IsSheet);
        var fromDocuments = written.Cited.Count(number => pieces[number - 1].IsDocument);
        talk.Figures.Wrote(written.Cited.Count - fromSheets - fromDocuments, fromSheets, written.Text.Length > 0, fromDocuments);
        // A list that nothing answers is the affair of the agent. Elsewhere the application says that it does not know. What was shown
        // of the passages dropped must not stay while the agent looks further.
        if (!hasObservedTicket && attribution.Unconfirmed.Length == 0 && !attribution.Exclusive && written.Cited.Count == 0 && written.Text.Length == 0 && (!advise || turn.Listing)) { talk.Early?.Invoke(""); return null; }
        // Rights that changed while the model wrote end the turn.
        if (chat.Scope.Length > 0) await Browser.VerifyRelaisScopeAsync(Settings.Copy(), chat.Scope, ct);
        if (_relaisProbe is { } drawn) drawn.SynthesisVerified = written.Cited.Count > 0;

        var cited = written.Cited.Select(number => pieces[number - 1]).ToList();
        if (turn.User && !await RelaisUserPiecesCurrentAsync(turn, cited, ct))
            return AnsweredRelais(turn, [], RelaisNoAccess, "", (_, _) => "", mode: "changed");
        // The model may be wrong about what it left out: the person decides.
        var terms = TicketLibraryResolutionService.RelaisQueryTerms(RelaisAttribution.ForThread(turn.ScopedQuestion, asked.Thread)).Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        var showAlongsideSheet = titleObservation is not null && cited.All(piece => piece.IsSheet);
        var near = turn.User || cited.Count > 0 && !showAlongsideSheet ? [] : observations
            .Where(p => attribution.Exclusive || p.Closeness is null || p.Closeness >= RelaisThresholds.TicketNear)
            .Select(p =>
            {
                var mention = new RelaisTicketMention(p.Source.Key, new(p.Source.TicketId, p.Source.Url), p.Title, null);
                if (p == titleObservation) return mention.WithPassages(terms, "", p.Title, "Titre du ticket");
                if (written.Text.Length > 0) return mention;
                return p.Source.VerifiedSolution ? mention.WithPassages(terms, evidence.Contains(p) ? p.Source.Text : "", p.Problem, "Description du ticket")
                    : mention.WithPassages(terms, "", p.Source.Text, "Éléments lus dans le ticket");
            }).ToList();
        var answer = written.Text.Length > 0 ? written.Text : cited.Count > 0 ? "Voici les passages vérifiés des sources trouvées." : attribution.Unconfirmed.Length > 0 ? attribution.Unconfirmed : asked.WithoutProof(near.Count);
        if (!turn.User && cited.Count == 0 && !attribution.Exclusive)
            answer = RelaisNearAnswer(answer, turn.Question, near);
        var known = string.Join('\n', pieces.Select(p => p.Text)) + "\n" + turn.Question + "\n" + asked.Thread?.Text;
        return AnsweredRelais(turn, cited, answer, reading.Search,
            (text, number) => OpenCodeControlsChat && text.Length <= 320 ? text : TicketLibraryRelaisAssistant.Passage(text, RelaisAnswer.Supported(written.Text, number, turn.Question + " " + reading.Search), coverAnswer: true),
            cited.Count == 0 ? written.Text.Length > 0 ? RelaisPrompts.GeneralMark(asked.Again) : "" : cited.All(piece => piece.IsSheet) ? RelaisPrompts.SheetsMark(asked.Failed && asked.Again) : "",
            cited.Count > 0 && !talk.Quotes && refused is null ? RelaisAnswerText.Unverified(answer, known) : [], near);
    }

    /// <summary>What the previous answer was drawn from, told step by step as it was read: a model that rewords it adds to it.</summary>
    private object RetellRelais(RelaisTurn turn, IReadOnlyList<RelaisPiece> told)
    {
        turn.Trace("answer", "Étapes reprises telles qu’elles sont écrites dans les sources de la réponse précédente");
        var sheets = told.Count(piece => piece.IsSheet);
        var documents = told.Count(piece => piece.IsDocument);
        turn.Talk.Figures.Retold(told.Count - sheets - documents, sheets, documents);
        return AnsweredRelais(turn, told, RelaisPrompts.StepByStep(told.Select(piece => (piece.Told, (IReadOnlyList<string>)RelaisAnswerText.Steps(piece.Source.Text)))),
            turn.Chat.Thread!.Subject, (_, _) => "");
    }

    /// <summary>The answer of a turn, with one card per citation in the order of the text: the passage of the ticket that says it, or the
    /// whole sheet.</summary>
    private static object AnsweredRelais(RelaisTurn turn, IReadOnlyList<RelaisPiece> cited, string answer, string subject, Func<string, int, string> quote,
        string mark = "", IReadOnlyList<string>? unverified = null, IReadOnlyList<RelaisTicketMention>? similar = null, string? mode = null)
    {
        var (chat, asked) = (turn.Chat, turn.Asked);
        var points = cited.Select((piece, index) => piece.IsSheet ? new RelaisLocalPoint(piece.Source.Key, "", []) { Sheet = new(piece.Source.Label, piece.Source.Text) }
            : new(piece.Source.Key, quote(piece.Source.Text, index + 1), []) { Document = piece.Source.Document }).ToList();
        var sources = cited.Where(piece => !piece.IsSheet).Select(piece => turn.User ? PublicRelaisSource(piece.Source) : piece.Source).ToList();
        if (asked.Thread is null || chat.SupportIssue.Length == 0) chat.SupportIssue = turn.Request;
        KeepRelaisTurn(chat, turn.Question, answer, cited, subject, asked.Thread, turn.KeptQuestion);
        if (similar is { Count: > 0 } && chat.Thread is { } current)
            chat.Thread = current with { Said = current.Said.Concat(similar.Select(m => RelaisTicketKey(m.Ticket.Id, m.Ticket.Url))).Distinct().TakeLast(RelaisThread.Keys).ToList() };
        return new
        {
            conversationId = chat.Id, mode = mode ?? (cited.Count > 0 ? "written" : "advice"), answer, points, sources, unverified = unverified ?? [], mark, similar = similar ?? [],
            steps = turn.Steps, stopReason = "", searchIncomplete = turn.SearchIncomplete,
            resume = !turn.User && turn.SearchIncomplete && chat.CanResume, hasMore = !turn.User && turn.SearchIncomplete && chat.CanResume, observedAt = DateTimeOffset.UtcNow
        };
    }

    // An end user is shown a published text, never the ticket of someone else.
    private static RelaisAgentCitation PublicRelaisSource(RelaisAgentCitation source) =>
        source with { TicketId = "", Url = "", Context = null, Label = source.Label.StartsWith("FAQ GLPI · ", StringComparison.Ordinal) ? source.Label : "Solution vérifiée" };

    // The last exchange and what it was drawn from, for a question that continues it. They stay in memory, with the conversation.
    private static void KeepRelaisTurn(RelaisConversation chat, string question, string answer, IEnumerable<RelaisPiece> cited, string subject = "", RelaisThread? continued = null, string? kept = null)
    {
        chat.PreviousQuestion = question; chat.PreviousAnswer = answer;
        chat.Cited = cited.ToList();
        chat.SaidBefore = continued?.Said ?? [];
        var tickets = chat.Cited.Select(piece => piece.Source.TicketId).Where(id => id.Length > 0).Distinct().Take(2).ToList();
        var requested = RelaisAttribution.ReferencedIds(kept ?? question);
        chat.SelectedTicket = tickets is [var ticket] && (requested.Count == 1 && requested[0] == ticket
            || requested.Count == 0 && continued is not null && chat.SelectedTicket == ticket) ? ticket : "";
        chat.Thread = RelaisThread.After(continued, subject.Length > 0 ? subject : question, kept ?? question, answer, chat.Cited.Select(piece => piece.Key));
        while (chat.Citations.Count > 120) { chat.Objects.Remove(chat.Citations[0].Key); chat.Searches.Remove(chat.Citations[0].Key); chat.HelpPieces.Remove(chat.Citations[0].Key); chat.Citations.RemoveAt(0); }
    }
}
