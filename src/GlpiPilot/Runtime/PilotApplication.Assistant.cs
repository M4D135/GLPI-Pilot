using System.IO;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using GlpiPilot.Assistant;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

/// <summary>Which way answers a question: OpenCode, as versions 5.8 and 5.9 do, the resident engine alone, or the assistant of version 6.</summary>
internal enum AnswerWay { OpenCode, Engine, Assistant }

// The door of the assistant of version 6. It gives the assistant what this computer has, and what the person who asks may see.
public sealed partial class PilotApplication
{
    private readonly AsyncLocal<AnswerWay?> _turnWay = new();
    private AnswerWay _way;
    /// <summary>The way of the question in progress, else the one that this application follows.</summary>
    internal AnswerWay Way { get => _turnWay.Value ?? _way; set => _way = value; }

    /// <summary>What a person may write in one message: a whole mail pasted from a requester fits.</summary>
    private const int LongestMessage = 4000;

    private void RegisterAssistant()
    {
        Register("assistant.ask", (args, ct) => AskAssistantAsync(args, recorded: true, ct));
        RegisterTrialOperations();
    }

    /// <summary>The one question of the page. What solved cases do not answer is given back at once: the page has a way of its own for a ticket
    /// named, a list, a count or a change in GLPI. Nothing was searched then, and no engine was started.</summary>
    /// <param name="recorded">A person asks: the question enters the journal that they are recording, if any.</param>
    private async Task<object?> AskAssistantAsync(JsonElement args, bool recorded, CancellationToken ct)
    {
        if (SessionLocked) throw new InvalidOperationException("Déverrouillez le poste pour utiliser l’assistant.");
        var question = Text(args, "question", LongestMessage).Trim();
        if (question.Length == 0) throw new InvalidDataException("Saisissez une demande.");
        if (!AssistantServes(args, question)) return new { route = "glpi" };
        var asked = JsonSerializer.SerializeToNode(args)!.AsObject();
        if (Text(args, "installation", 3000).Length == 0) asked["installation"] = await AssistantInstallationAsync(ct).ConfigureAwait(false);
        asked["useModel"] = Flag(args, "useModel", true);
        // A technician who asks as a requester reads what a requester would: nothing of what the service keeps for itself.
        if (!RelaisPublic && Text(args, "mode", 16) == Access.RequesterMode) asked["memory"] = false;
        // The enclosing calls read the way too: each question keeps its own, whatever runs beside it.
        _turnWay.Value = AnswerWay.Assistant;
        async Task<object?> Answer(JsonElement kept, CancellationToken token) => await AskRelaisLibraryAsync(kept, token).ConfigureAwait(false);
        var ready = JsonSerializer.SerializeToElement(asked);
        return await (recorded ? AskWithChatPolicyAsync(ready, live: false, Answer, ct) : AnswerWithChatPolicyAsync(ready, live: false, Answer, ct)).ConfigureAwait(false);
    }

    /// <summary>The GLPI that is open, else the only one that this computer kept tickets of.</summary>
    private async Task<string> AssistantInstallationAsync(CancellationToken ct) =>
        RelaisOnline ? ObjectIdentity.Installation(Settings.PortalUrl) : (await RelaisInstallationsAsync(ct).ConfigureAwait(false)) is [var only] ? only : "";

    /// <summary>A problem to solve, a way to do something, an error to explain. The rest is read by its form, without any engine.</summary>
    internal static bool AssistantAnswers(string question)
    {
        // « Que faire avec l'imprimante #3 ? » and « le copieur affiche #1003 » name no ticket.
        if (NewTicketRequest.IsMatch(question) || RelaisMessage.NamesTicket(question) && TicketInHand.NamesAnother(question) || TicketInHand.Numbers(question).Count > 0
            || RelaisConversationEvidence.Requested(question)) return false;
        var plain = DashboardService.Normalize(question).Trim(' ', '.', '?', '!');
        if (plain is "suite" or "la suite" or "suivant" or "page suivante" or "continuer" or "reprendre la recherche" or "continuer la recherche" or "modules" or "liste des modules") return false;
        return !RelaisDocumentsOnly(plain) && !AskedOfGlpi.IsMatch(plain) && !RelaisAgentProtocol.NamesStatus(question)
            && SplitRelaisRequest(question).Action.Length == 0 && !Orders(ParseRelaisCommand(question).Kind, plain)
            && RelaisAgentProtocol.CalendarList(question, DateOnly.FromDateTime(DateTime.Today)) is null && RelaisAgentProtocol.StatusList(question) is null && RelaisAgentProtocol.OwnList(question) is null;
    }
    // « Supprimer un profil Windows corrompu » asks how; « résous ce ticket » gives an order, that the way of GLPI understands or has made precise.
    private static bool Orders(string command, string plain) => command != "search" && (command != "clarify" || WrittenInGlpi.IsMatch(plain));
    private static readonly Regex WrittenInGlpi = new(@"\b(?:tickets?|incidents?|demandes?|fiches?|suivis?|commentaires?|taches?|statut|priorite|glpi)\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    // Records of GLPI, not a problem: tickets to list or to count, what the inventory holds, what a view shows.
    private const string Records = @"(?:tickets?|incidents?|demandes?|ordinateurs?|imprimantes|moniteurs|telephones|logiciels|equipements|modules|parc|inventaire|tableaux? de bord|planning)\b";
    private static readonly Regex AskedOfGlpi = new(@"^(?:combien\b.{0,60}\b" + Records + "|"
        + @"(?:(?:peux tu|pouvez vous|tu peux|vous pouvez) )?(?:me )?(?:liste\w*|affiche\w*|montre\w*|donne\w*|compte\w*|resume\w*|ouvre\w*|recapitule\w*)(?: (?:moi|nous))? (?:tou[ts]\w* )?(?:les?|la|l|mes|mon|ma|nos|notre|des|du|un|une|ce|cet|cette|ces) (?:\w+ ){0,3}?" + Records
        + @"|quel(?:le)?s? (?:sont |est )?(?:les? |la |mes |nos )?(?:derniers? |dernieres? |anciens? )?(?:tickets?|incidents?|demandes?)\b"
        + @"|mes (?:tickets?|demandes?)(?: (?:ouverte?s?|en cours|en attente|du jour|non resolue?s))?$|ou en (?:est|sont) (?:ma|mes|mon|la|le|les) (?:tickets?|demandes?|incidents?)\b)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // What the person corrects or branches from a former answer belongs to the way that gave it.
    private bool AssistantServes(JsonElement args, string question) =>
        !args.TryGetProperty("branchRefs", out _) && !Flag(args, "correction")
            && (TicketToSettle(args, question).Length > 0 || AssistantAnswers(question) && !OrdersHeldTicket(question, HeldTicket(args)) || ConversationOnly && !NewTicketRequest.IsMatch(question));
    // « Ferme-le », « Quel est son statut ? » : what is asked of the ticket that the page holds. With none, the way of GLPI asks which one.
    private static bool OrdersHeldTicket(string question, string held) => TicketInHand.OrdersInShort(question) || held.Length > 0 && RelaisAgentProtocol.NamesStatus(question);

    /// <summary>« Comment résoudre le ticket 42 ? » asks for help, and « Ticket 42 : l'imprimante est muette » tells a problem. « Résume le ticket 42 »,
    /// « Où en est le ticket 42 ? » and « Ferme le ticket 42 » do neither.</summary>
    internal static bool AssistantHelpsWith(string question) => (TicketInHand.AsksForHelp(question) || TicketInHand.TellsAProblem(question) && (TicketInHand.FromGlpi(question) || AssistantAnswers(TicketInHand.Beside(question)))) && !NewTicketRequest.IsMatch(question)
        && (TicketInHand.FromGlpi(question) || !RelaisConversationEvidence.Requested(question)) && SplitRelaisRequest(question).Action.Length == 0
        && ParseRelaisCommand(question).Kind is var kind && (kind == "search" || kind == "clarify" && DashboardService.Normalize(question).StartsWith("propos", StringComparison.Ordinal));

    // Only a technician reads a ticket here.
    private string TicketToSettle(JsonElement args, string question) =>
        ConversationOnly || Access.Of(OperatorView().Active, Text(args, "mode", 16)).PublishedOnly ? "" : TicketToSettle(question, HeldTicket(args));

    /// <summary>What a technician's first message gets: the assistant or the way of GLPI, and the ticket whose problem is to be settled.</summary>
    internal static (bool Served, string Ticket) AssistantReads(string question, string held) => TicketToSettle(question, held) is { Length: > 0 } number ? (true, number)
        : (AssistantAnswers(question) && !OrdersHeldTicket(question, held), "");

    /// <summary>The number of the ticket whose problem is to be settled: the only one that the message names, else the one that the page holds.</summary>
    private static string TicketToSettle(string question, string held)
    {
        var named = TicketInHand.Numbers(question);
        if (named.Count > 0) return named.Count == 1 && AssistantHelpsWith(question) ? named[0] : "";
        // A number that was not read names another ticket than the one of the page. What is asked of GLPI, or of this ticket in GLPI, is no problem to settle.
        if (TicketInHand.NamesAnother(question) || OrdersHeldTicket(question, held) || AskedOfGlpi.IsMatch(DashboardService.Normalize(question).Trim())) return "";
        return AssistantAnswers(question) || AssistantHelpsWith(question) ? held : "";
    }
    private static string HeldTicket(JsonElement args) => Text(args, "ticket", 20) is { Length: > 0 } number && number.All(char.IsAsciiDigit) ? number : "";

    /// <summary>The tickets read in GLPI for one question. Each one takes a few seconds, and the person waits.</summary>
    private const int LiveWords = 3, LiveLists = 4, LiveTickets = 4;
    /// <summary>Milliseconds between two drawings of the reflection of the model.</summary>
    private const int ThoughtEvery = 250;

    /// <summary>The ticket in hand is read once for a conversation: what is asked next speaks of the same one.</summary>
    private static readonly TimeSpan InHandFor = TimeSpan.FromMinutes(15);
    private sealed record InHand(string Installation, string Id, long Revision, DateTimeOffset At, TicketInHand Ticket);
    private InHand? _inHand;

    private const string WhatItDoes = "Je cherche comment un problème a déjà été réglé : dans les tickets résolus, la base de connaissances de GLPI et les fiches de ce poste. Je cite ce que j’utilise, et je tiens compte de ce que vous notez « A réglé » ou « Sans effet ». "
        + "Un symptôme, un message d’erreur ou un numéro de ticket suffit pour commencer. Pour une liste, un comptage ou une action dans GLPI, demandez-le ici aussi : l’Atelier s’en charge.";

    /// <summary>What is said to the assistant itself, and tells no problem. In the middle of one, « aide-moi » and « ça va » are about it.</summary>
    private static string? SaidToAssistant(string message, bool alone) => RelaisMessage.Read(message) is { Kind: RelaisMessage.Social, Courtesy: var courtesy }
        && (courtesy is "greeting" or "thanks" or "farewell" || alone && courtesy is "capabilities" or "wellbeing") ? courtesy : null;

    private async Task<RelaisLocalAnswer> AnswerAssistantAsync(JsonElement args, TicketLibraryStore store, string installation, RelaisTalk talk, string reasoning, Action<string>? progress, CancellationToken ct)
    {
        var message = Text(args, "question", LongestMessage);
        var access = Access.Of(OperatorView().Active, Text(args, "mode", 16));
        var number = TicketToSettle(args, message);
        // A ticket that this conversation did not speak of yet begins another problem.
        var thread = talk.Thread is { IsOpen: false } ongoing && (number.Length == 0 || ongoing.Problem?.Ticket == number) && MayContinue(ongoing, access) ? ongoing : null;
        var turn = Continuation.Read(message, thread);
        if ((turn.Solved ? "thanks" : SaidToAssistant(message, thread is null)) is { } courtesy)
            return new("chat", courtesy == "capabilities" && !access.PublishedOnly ? WhatItDoes : RelaisMessage.Fixed(courtesy, access.PublishedOnly ? "user" : talk.Where), []) { Talk = RelaisMessage.Greeting };
        var before = turn.Continues ? thread : null;
        // What follows speaks of the same ticket, even when the page does not say it again. Another subject leaves it, unless its number is written.
        if (before?.Problem is { } same && number.Length == 0 && !access.PublishedOnly) number = same.Ticket;
        else if (before is null && thread is not null && TicketInHand.Numbers(message).Count == 0) number = "";
        // A conversation resumed from the history, or begun by a former version, only knows what was asked and cited.
        var problem = before is null ? null : before.Problem ?? new(before.Root.Length > 0 && before.Root != before.Question ? before.Root + "\n" + before.Question : before.Question, "", before.Cited, []);
        RelaisLocalAnswer Describe(string text) => new("describe", text, []) { Talk = "describe", Thread = RelaisThread.After(null, RelaisPrompts.VagueSubject, message, text, []) };
        if (before is null && number.Length == 0 && RelaisMessage.Distinctive(message).Length == 0 && TicketLibraryResolutionService.RelaisContentWords(message).Length < 2) return Describe(RelaisPrompts.Vague);
        var requestId = Text(args, "requestId", 80);
        // The trial reads what the page shows, and when. It changes nothing.
        var watch = RelaisTurnWatch.Current;
        void Step(InquiryStep step)
        {
            if (step.Stage == InquiryStep.Write) watch?.SearchOver();
            progress?.Invoke(step.Label);
            if (requestId.Length > 0) Publish("assistant.step", new { requestId, step.Stage, step.Label, step.Count, step.Total, step.Ticket });
        }
        // The reflection grows word by word. The page hears of it four times a second at most, then once it is over.
        string thought = ""; long heard = 0;
        void Thinking(string text)
        {
            thought = text;
            if (text.Length == 0 || Environment.TickCount64 - heard < ThoughtEvery) return;
            heard = Environment.TickCount64;
            Publish("assistant.thought", new { requestId, text });
        }
        // What this computer keeps of another GLPI is not completed with what the open one says.
        var reachable = !ConversationOnly && ReferenceEquals(store, TicketLibrary) && RelaisOnline && installation == ObjectIdentity.Installation(Settings.PortalUrl);
        // The articles and the ticket in hand complete a question: no browser is started for them.
        var open = reachable && Browser.HasMatchingBrowserContext(Settings);
        // A question of the trial, or of a person who refused that the assistant learns, leaves nothing behind.
        var keep = Flag(args, "learn", true);
        var hand = number.Length == 0 ? null : await ReadInHandAsync(store, installation, number, open, before is not null, Step, keep, ct).ConfigureAwait(false);
        // The first message says what the ticket says, and what the person adds to it. The next ones speak for themselves.
        var beside = number.Length == 0 || before is not null ? "" : TicketInHand.Beside(message);
        if (number.Length > 0 && hand is null && before is null && beside.Length == 0)
            return Describe(open ? $"Je n’ai pas pu lire le ticket {number} : il n’existe pas, votre compte n’y a pas accès, ou GLPI n’a pas répondu. Décrivez le problème ici : ce qui ne marche pas, le message affiché, et depuis quand."
                : $"Le ticket {number} n’est pas sur ce poste, et GLPI n’est pas ouvert. Ouvrez votre session GLPI, ou décrivez le problème ici : ce qui ne marche pas, le message affiché, et depuis quand.");
        if (hand is not null && TicketInHand.FromGlpi(message)) beside = "";
        if (hand is not null && before is null && TicketLibraryResolutionService.RelaisContentWords(hand.Searched + "\n" + beside).Length < 2)
            return Describe($"Le ticket {number} n’en dit pas assez sur le problème. Décrivez-le ici : ce qui ne marche pas, le message affiché, et depuis quand.");
        static string Joined(params string[] parts) => string.Join('\n', parts.Where(part => part.Length > 0));
        // What the person typed in this conversation, without what its ticket says: when it cannot be read again, only this message is sure.
        var typed = Joined(problem is null || problem.Ticket.Length > 0 && hand is null ? "" : hand is null ? problem.Told
            : string.Join('\n', problem.Told.Split('\n').Where(line => line.Trim() is { Length: > 0 } said && !hand.Searched.Contains(said, StringComparison.Ordinal) && !hand.Said.Contains(said, StringComparison.Ordinal))),
            hand is not null && TicketInHand.FromGlpi(message) ? "" : message);
        var limits = new List<string>();
        // What was proposed here and did not help. An instruction of the service holds all the same.
        IReadOnlyCollection<string> tried = [.. problem?.Tried ?? [], .. turn.Everything ? problem!.Offered.Concat(before!.Cited) : [],
            // An answer of advice alone has no first gesture: all of it is what did not help.
            .. turn.Failed && (turn.Everything || problem!.Offered.Count == 0) ? problem!.Steps.Select(step => step.Key).Where(key => key.StartsWith(RelaisStep.Advice, StringComparison.Ordinal)) : []];
        var notes = (talk.Recall?.Kept ?? []).Select(note => (note.Kind, Guide: new Guide("kbza:" + note.Id, "Note du service", note.Text) { Note = true, Date = note.Date }))
            .Where(note => note.Kind == RelaisMemoryItem.Instruction || !tried.Contains(note.Guide.Key)).Select(note => note.Guide).ToList();
        var question = new LibraryQuestion(installation, hand is null || before is not null ? message : Joined(hand.Text, beside), access)
        {
            Ticket = hand, Typed = typed,
            Before = problem?.Told ?? "", Answered = before?.Answer ?? "", Asked = problem?.Asked ?? "",
            Adds = problem is null ? hand is null ? null : Joined(hand.Searched, beside) : turn.Failed && RelaisMessage.Distinctive(message).Length == 0 ? "" : turn.Brief && problem.Asked.Length > 0 ? problem.Asked + " " + message : null,
            // One word names a thing: what is wrong with it is asked, unless it is a code, which says it all.
            Bare = before is null && hand is null && !access.PublishedOnly && RelaisMessage.OnlyNames(message) && RelaisSearch.PreciseQueries(message).Count == 0,
            Proposed = problem?.Steps ?? [], Offered = turn is { Failed: true, Everything: false } ? problem!.Offered : [], Words = talk.Recall?.Meanings ?? [], Notes = notes, Tried = tried, Worked = talk.Recall?.Worked ?? [], Failed = [.. talk.Recall?.Failed ?? (IEnumerable<string>)[]]
        };
        // A technician who asks as a requester is answered in the words that the service wrote for its requesters.
        var asRequester = access.PublishedOnly && !ConversationOnly;
        var about = hand is null ? null : new ViewTicket(hand.Id, hand.Title, hand.Url);
        var tools = new AssistantTools
        {
            Vector = talk.Vectors is null ? null : (text, token) => RelaisAnswer.VectorAsync(talk, text, token),
            Rank = talk.Rank is null ? null : (asked, passages, token) => talk.Rank(asked, passages, token),
            Write = talk.Write, Early = talk.Early, Written = talk.Written, Progress = Step, Sheets = talk.Sheets, Meaning = talk.Meaning,
            Drawn = requestId.Length == 0 ? null : view =>
            {
                if (view.Gestures.Count > 0) watch?.Showed(view.Gestures.Any(gesture => gesture.Written));
                Publish("assistant.view", new { requestId, view = view with { About = about } });
            },
            Thought = requestId.Length == 0 || access.PublishedOnly ? null : Thinking,
            Note = RelaisJournal.Note,
            Service = AssistantPrompts.Service(asRequester ? RelaisChatPolicy.Snapshot(RelaisChatPolicy.Load(RelaisChatFile), "user") : RelaisChatPolicy.Current),
            Retained = ids => RelaisTurnFacts.Current?.CandidateTickets(ids, true),
            Elsewhere = access.PublishedOnly || !reachable ? null
                : (asked, held, token) => ReadSolvedInGlpiAsync(asked, held, Step, keep, limits.Add, token),
            Listed = access.PublishedOnly ? null : () => OpenInList(installation),
            Published = ConversationOnly ? SearchPublishedHelpAsync : open ? SearchKnowledgeBaseAsync : null
        };
        question = question with { Notes = await WithStudiedAsync(store, question, tools.Rank, args, ct).ConfigureAwait(false) };
        var reply = await AssistantAnswer.AskAsync(store, question, tools, reasoning, ct).ConfigureAwait(false);
        if (thought.Length > 0) Publish("assistant.thought", new { requestId, text = thought });
        await StudyOutcomeAsync(store, question, reply, turn.Failed ? problem!.Offered : null, args, ct).ConfigureAwait(false);
        // What was proposed is remembered with every ticket that says the same: « ça ne marche pas » must not bring it back under another number.
        var proposed = reply.Answer.Points.SelectMany(point => point.Also.Prepend(point.SourceKey));
        var refused = reply.Found.Dropped.SelectMany(remedy => remedy.Also.Prepend(remedy.Case)).Select(item => item.Key).Concat(question.Offered.Take(1).Where(key => !RelaisAnswer.IsTicket(key)));
        List<string> given = [.. tried.Concat(refused).Distinct(StringComparer.Ordinal).TakeLast(RelaisThread.Keys)];
        static RelaisStep Proposed(string key, string text) => new(RelaisVectors.Cut(key, RelaisStep.KeyCharacters), RelaisVectors.Cut(text, RelaisStep.TextCharacters));
        var steps = (problem?.Steps ?? []).Where(step => given.Contains(step.Key)).Concat(reply.View.Gestures.Select(gesture => Proposed(gesture.Key, string.Join(' ', gesture.Steps))))
            .Concat(reply.View.Advice.Select(line => Proposed(RelaisStep.Advice + line, line)));
        var added = RelaisVectors.Cut(problem is null && hand is not null ? Joined(hand.Said, beside) : question.Adds ?? message, problem is null ? RelaisProblem.ToldCharacters : RelaisProblem.ToldCharacters / 2);
        var told = problem is null ? added : string.Join('\n', new[] { RelaisVectors.Cut(problem.Told, RelaisProblem.ToldCharacters - added.Length - 1), added }.Where(part => part.Length > 0));
        return reply.Answer with
        {
            Notice = Joined(reply.Answer.Notice, hand is { Kept: true } ? $"Le ticket {hand.Id} n’a pas été relu dans GLPI : cette réponse part de la copie de ce poste." : "",
                string.Join(' ', limits), hand is { Solved: true } ? $"Le ticket {hand.Id} est déjà résolu." : number.Length > 0 && hand is null ? $"Le ticket {number} n’a pas pu être lu : seul votre message a servi." : "", !asRequester ? "" : open ? "Vu comme un demandeur : seules l’aide que GLPI marque comme publiée et les fiches générales ont servi ici. Selon ses droits, un demandeur peut en voir moins." : "Vu comme un demandeur : seules les fiches générales ont servi ici, GLPI n’est pas ouvert."),
            View = reply.View with { About = about }, Thread = RelaisThread.After(before, before is { Subject.Length: > 0 } ? before.Subject : hand?.Title is { Length: > 0 } title ? title : message, message, reply.Answer.Message, proposed)
                with
                {
                    Shown = RelaisThread.ShownKeys(reply.Answer.Similar.Select(item => item.Key)),
                    Problem = new(told, RelaisVectors.Cut(reply.View.Question, RelaisProblem.AskedCharacters), reply.View.Gestures.Select(gesture => gesture.Key).ToList(),
                        given) { Ticket = hand is null ? "" : number, Published = access.PublishedOnly, Steps = [.. steps.TakeLast(RelaisProblem.StepsKept)] }
                }
        };
    }

    /// <summary>The open tickets of the list that the application shows, when it was read in this GLPI.</summary>
    private IReadOnlyList<OpenCase> OpenInList(string installation)
    {
        if (IsHistorical || Result is not { } list || list.SourceUrl.Length == 0 || ObjectIdentity.Installation(list.SourceUrl) != installation) return [];
        var settings = EffectiveSettings;
        var columns = DashboardService.ResolveColumns(list.Headers, settings.Dashboard).ToDictionary(column => column.Role, column => column.Index, StringComparer.Ordinal);
        if (columns.GetValueOrDefault("title") is not { } title || columns.GetValueOrDefault("status") is not { } status) return [];
        string Cell(string[] row, int column, string role) => DashboardService.NormalizeValue(row[column], role, list.Headers[column], settings.Dashboard);
        var open = new List<OpenCase>();
        foreach (var row in list.Rows)
        {
            if (row.Length != list.Headers.Count) continue;
            var state = Cell(row, status, "status");
            if (LibraryCollectionScopePlanner.ParseStatusCode(state) is not (>= 1 and <= 4)) continue;
            try { open.Add(new(TicketReferenceResolver.Resolve(list, row, settings), Cell(row, title, "title"), state) { Seen = list.ExtractedAt, Listed = true }); }
            // The settings name no column that numbers these tickets: no row has a number.
            catch (InvalidOperationException) { return open; }
        }
        return open;
    }

    /// <summary>What was said from the tickets, or from an article of the service, stays with those who may read them, even when the page sends it back.</summary>
    private bool MayContinue(RelaisThread thread, Access access) => !access.PublishedOnly || thread.Problem is not { Ticket.Length: > 0 }
        && (thread.Problem?.Published ?? (ConversationOnly || thread.Answer.Length == 0 || thread.Subject == RelaisPrompts.VagueSubject))
        && !thread.Cited.Concat(thread.Said).Concat(thread.Shown).Concat(thread.Problem?.Offered ?? []).Any(RelaisAnswer.IsTicket);

    /// <summary>The ticket in hand: what this computer keeps of it when it is settled or when GLPI is closed, else what GLPI says of it now, for an open
    /// ticket moves. Null when neither has it.</summary>
    private async Task<TicketInHand?> ReadInHandAsync(TicketLibraryStore store, string installation, string id, bool open, bool known, Action<InquiryStep> progress, bool keep, CancellationToken ct)
    {
        var revision = Revision;
        if (known && _inHand is { } last && last.Installation == installation && last.Id == id && last.Revision == revision && DateTimeOffset.UtcNow - last.At < InHandFor) return last.Ticket;
        progress(new(InquiryStep.Search, "Je lis le ticket " + id) { Ticket = id });
        TicketInHand Held(TicketInHand ticket)
        {
            _inHand = new(installation, id, revision, DateTimeOffset.UtcNow, ticket);
            return ticket;
        }
        var kept = await store.GetAsync(ObjectIdentity.Key(installation, "Ticket", id), ct).ConfigureAwait(false) is { Detail: not null } document ? TicketInHand.Read(document) : null;
        if (kept is { Solved: true }) return Held(kept);
        var old = kept is null ? null : kept with { Kept = true };
        if (!open) return old is null ? null : Held(old);
        try
        {
            var detail = await Browser.ReadRelaisLiveTicketAsync(Settings.Copy(), id, "", ct, (hit, seen, token) => RememberedAsync(installation, hit, seen, token), LibrarySettings.SourceTimeZone, LibrarySettings.SourceDateOrder).ConfigureAwait(false);
            if (SessionLocked || revision != Revision) throw new RelaisScopeChangedException("La session a changé pendant la lecture de GLPI.");
            if (detail is not { Document: { } read, Hit: { } hit } || TicketLibraryStore.ObservedTicket(installation, hit, read) is not { } ticket) return old;
            if (keep) await KeepReadAsync(installation, detail.StableScope, hit, detail, ct).ConfigureAwait(false);
            return Held(TicketInHand.Read(ticket));
        }
        // What this computer keeps of the ticket is better than nothing. It may be older than what GLPI says.
        catch (Exception error) when (error is InvalidOperationException and not RelaisScopeChangedException or InvalidDataException or TimeoutException or Microsoft.Playwright.PlaywrightException)
        {
            ct.ThrowIfCancellationRequested();
            RelaisJournal.Note("echec", () => new { ou = "ticket", erreur = LibraryInquiry.Said(error) });
            // A ticket that GLPI does not show to this account is not shown from here either.
            return error is TicketReadDeniedException || error.Message.StartsWith("Ticket absent du périmètre", StringComparison.Ordinal) ? null : old;
        }
    }

    /// <summary>What was just read in GLPI is kept for the next questions, for the session that read it.</summary>
    private async Task KeepReadAsync(string installation, string stable, RelaisLiveHit hit, RelaisLiveDetail detail, CancellationToken ct)
    {
        if (detail.Reused || detail.Document is null || stable.Length == 0 || detail.StableScope != stable) return;
        try { await TicketLibrary.ObserveRelaisDetailAsync(installation, stable, hit, detail.Document, ct).ConfigureAwait(false); }
        catch (Exception error) when (OptionalIndexFailure(error)) { ct.ThrowIfCancellationRequested(); }
    }

    /// <summary>A ticket read for a former question, and not changed since, is not read again: GLPI has just said that it is the same. That needs the
    /// time zone of GLPI, from the settings of the library.</summary>
    private async Task<TicketDetailResult?> RememberedAsync(string installation, RelaisLiveHit hit, string scope, CancellationToken ct)
    {
        try { return await TicketLibrary.ReadRelaisObservedAsync(installation, scope, hit, ct).ConfigureAwait(false); }
        catch (Exception error) when (OptionalIndexFailure(error)) { ct.ThrowIfCancellationRequested(); return null; }
    }

    // GLPI looks for a piece of text: without its ending, a word also finds its other forms. A code or an acronym stays whole.
    private static readonly Regex Ending = new(@"^(.{5,})(?:er|ez|ées?|és?)$|^(.{4,})[sx]$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>What the lists of GLPI are asked, in this order, until enough tickets are found: two words of the problem that stand in the same ticket,
    /// then one alone, which names too many tickets of a large helpdesk.</summary>
    internal static IReadOnlyList<(string Word, string Also)> LiveSearches(IReadOnlyList<string> words) =>
        words.SelectMany((second, index) => words.Take(index).Select(first => (first, second))).Concat(words.Select(word => (word, ""))).Take(LiveLists).ToList();

    // Where somebody sits, when it happened and who says it bring back every ticket of a floor or of a person, and none of the problem. « Bureau à
    // distance » is one.
    private static readonly Regex Around = new(@"\b(?i:mme|mlle|mr|madame|monsieur)\b\.?\s+\p{Lu}[\p{L}'’-]+(?:\s+\p{Lu}[\p{L}'’-]+)?|\bM\.\s*\p{Lu}[\p{L}'’-]+|(?<![\p{L}\p{N}])\d{1,2}\s?[hH](?:\s?\d{2})?(?![\p{L}\p{N}])"
        + @"|(?<![\p{L}\p{N}])\d{1,3}(?i:er|[eè]re|e|[eè]me|nde?)(?![\p{L}\p{N}])|\b(?i:bureaux?|salles?|b[âa]timents?|[ée]tages?)\s+(?:n\s*°\s*)?\p{Lu}?[-.]?\d+\p{Lu}?(?![\p{L}\p{N}])|\b(?i:salles?|b[âa]timents?|[ée]tages?|signale(?:nt)?)\b",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    internal static string Sought(string text) => Around.Replace(text, " ") is var kept && RelaisMessage.Distinctive(kept).Length > 0 ? kept : text;

    /// <summary>The words that GLPI is asked for: a few, none of which holds another.</summary>
    internal static IReadOnlyList<string> LivePieces(IEnumerable<string> terms)
    {
        var words = new List<string>();
        foreach (var term in terms)
        {
            var word = TicketLibraryResolutionService.RelaisWritten(term);
            if (word == term && !term.Any(char.IsDigit) && !term.All(char.IsUpper)) word = Ending.Replace(term, "$1$2");
            if (words.Count < LiveWords && !words.Any(kept => kept.Contains(word, StringComparison.OrdinalIgnoreCase) || word.Contains(kept, StringComparison.OrdinalIgnoreCase))) words.Add(word);
        }
        return words;
    }

    // To go through every description of a large GLPI, its server needs from four to ten seconds. Past this time no other list is asked for: the
    // answer goes on with what was found. A server that needs as long for one list is asked for its titles alone for a while.
    private static readonly TimeSpan ListsTime = TimeSpan.FromSeconds(20), SlowFor = TimeSpan.FromMinutes(10);
    private sealed record SlowLists(string Installation, DateTimeOffset At);
    private volatile SlowLists? _slowLists;

    /// <summary>The solved tickets of GLPI that speak of this problem and that this computer does not hold: a few searches on its words, wherever a
    /// ticket writes them, then the closest ones, one after the other. What is read is kept for the next questions, unless this one
    /// must leave no trace. The rights are those of the session, checked again at the end.</summary>
    private async Task<IReadOnlyList<TicketLibraryDocument>> ReadSolvedInGlpiAsync(LibraryQuestion question, IReadOnlySet<string> held, Action<InquiryStep> progress, bool keep, Action<string> limited, CancellationToken ct)
    {
        var settings = Settings.Copy();
        var revision = Revision;
        var focus = new RelaisTitleFocus(question.Searched, []);
        var listed = new Dictionary<string, (RelaisLivePage Page, RelaisLiveHit Hit, int Weight)>(StringComparer.Ordinal);
        string scope = "", stable = "";
        var hidden = false;
        int Close(string text) => focus.Evaluate(text) is var match ? 4 * match.Codes + 3 * match.Products + 2 * match.Details + match.Devices + (match.Complete ? 3 : 0) : 0;
        var words = LivePieces(new RelaisTitleFocus(Sought(question.Searched), []).Terms);
        RelaisLiveQuery solved = new(StatusGroup: "closed", PreferRecent: true);
        Exception? unconfirmed = null;
        bool Slow() => _slowLists is { } slow && slow.Installation == question.Installation && DateTimeOffset.UtcNow - slow.At < SlowFor;
        var searching = System.Diagnostics.Stopwatch.StartNew();
        IEnumerable<RelaisLiveQuery> Lists()
        {
            foreach (var (word, also) in LiveSearches(words))
            {
                if (listed.Count >= LiveTickets || searching.Elapsed > ListsTime || Slow()) yield break;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                yield return solved with { Text = word, Anywhere = true, Also = also };
                if (clock.Elapsed > ListsTime) _slowLists = new(question.Installation, DateTimeOffset.UtcNow);
            }
        }
        if (words.Count > 0 && !Slow())
            try { await Browser.SearchRelaisListsAsync(settings, Lists(), Keep, ct).ConfigureAwait(false); }
            // A GLPI that does not confirm such a search may still give its titles.
            catch (Exception error) when (error is InvalidOperationException and not RelaisScopeChangedException or TimeoutException or Microsoft.Playwright.PlaywrightException)
            {
                ct.ThrowIfCancellationRequested();
                unconfirmed = error;
            }
        // One list that failed says nothing of the next question: only a slow server is remembered.
        if (listed.Count < LiveTickets && words.Count > 0 && (unconfirmed is not null || Slow()))
        {
            await Browser.SearchRelaisListsAsync(settings, words.TakeWhile(_ => listed.Count < LiveTickets).Select(word => solved with { Text = word }), Keep, ct).ConfigureAwait(false);
            limited("GLPI est lent à chercher : seuls les titres des tickets y ont été parcourus.");
            RelaisJournal.Note("recherche", () => new { ou = "glpi", titresSeuls = true, erreur = unconfirmed is null ? "" : LibraryInquiry.Said(unconfirmed) });
        }

        void Keep(RelaisLivePage page)
        {
            if (scope.Length > 0 && page.Scope != scope) throw new RelaisScopeChangedException("La session GLPI a changé pendant la recherche.");
            (scope, stable) = (page.Scope, page.StableScope);
            hidden |= page.Narrowed;
            foreach (var hit in page.Rows)
            {
                var key = TicketLibraryRules.Key(new TicketReference(hit.Id, hit.Url));
                if (held.Contains(key)) continue;
                // A title names the problem better than a description that quotes a whole mail. A solution that says something is worth opening first.
                var weight = 2 * Close(hit.Title) + Close(string.Join('\n', hit.Title, hit.Told, hit.Settled));
                // What a person noted as the remedy of such a problem is read before all the others.
                if (weight > 0) listed.TryAdd(hit.Id, (page, hit, weight + (question.Worked.Contains(key) ? 1000 : hit.Settled is { Length: > 0 } settled && !RelaisAdministrativeClosure.Only(settled) ? 3 : 0)));
            }
        }
        if (hidden) limited("GLPI cache des tickets à ce compte par un filtre par défaut : des cas déjà réglés ont pu m’échapper.");
        // Two tickets that say the same of the problem: the one changed last tells the present state of things.
        var chosen = listed.Values.OrderByDescending(item => item.Weight).ThenByDescending(item => item.Hit.LastModifiedAt).Take(LiveTickets).Select(item => (item.Page, item.Hit)).ToList();
        var read = new List<TicketLibraryDocument>();
        Exception? refused = null;
        foreach (var ((list, hit), index) in chosen.Select((item, index) => (item, index)))
        {
            progress(new(InquiryStep.Live, $"Je lis dans GLPI le ticket {hit.Id} ({index + 1} sur {chosen.Count})") { Count = index + 1, Total = chosen.Count, Ticket = hit.Id });
            try
            {
                var detail = await Browser.ReadRelaisListedTicketAsync(settings, list, hit, ct, (row, seen, token) => RememberedAsync(question.Installation, row, seen, token), LibrarySettings.SourceTimeZone, LibrarySettings.SourceDateOrder).ConfigureAwait(false);
                if (detail.Document is not { } document || TicketLibraryStore.ObservedTicket(question.Installation, detail.Hit ?? hit, document) is not { } ticket) continue;
                read.Add(ticket);
                if (_relaisRead.Count >= 256) _relaisRead.Clear();
                _relaisRead[ticket.Key] = (ticket.Installation, ticket.ContentHash);
                if (_relaisSeen.Count >= 64) _relaisSeen.Clear();
                _relaisSeen[RelaisTicketSeen(scope, ticket.Key)] = (true, DateTimeOffset.UtcNow);
                if (keep) await KeepReadAsync(question.Installation, stable, detail.Hit ?? hit, detail, ct).ConfigureAwait(false);
            }
            // One ticket that this session may not open, or that is slow, takes nothing from the others.
            catch (Exception error) when (error is InvalidOperationException and not RelaisScopeChangedException or InvalidDataException or TimeoutException or Microsoft.Playwright.PlaywrightException)
            {
                ct.ThrowIfCancellationRequested();
                refused = error;
            }
        }
        if (scope.Length > 0) await Browser.VerifyRelaisScopeAsync(settings, scope, ct).ConfigureAwait(false);
        if (SessionLocked || revision != Revision) throw new RelaisScopeChangedException("La session a changé pendant la lecture de GLPI.");
        return read.Count == 0 && refused is not null ? throw refused : read;
    }

    /// <summary>The knowledge base of GLPI, with the rights of this technician: procedures that no ticket tells. Whoever asks as a requester reads
    /// what is published, and nothing else.</summary>
    private async Task<IReadOnlyList<Guide>> SearchKnowledgeBaseAsync(LibraryQuestion question, GuideChoice choose, CancellationToken ct)
    {
        var terms = SupportSearchText(TicketLibraryResolutionService.RelaisTerms(question.Searched));
        if (terms.Length == 0) return [];
        static Guide Told(GlpiArticle article) => new(RelaisSheet.Prefix + article.Url, article.Title, article.Text) { Url = article.Url, Internal = !article.Published };
        var revision = Revision;
        var articles = await Browser.SearchKnowledgeBaseAsync(Settings.Copy(), terms, async (listed, token) =>
        {
            foreach (var article in listed) KeepArticleSeen(article.Url, true);
            var allowed = listed.Where(article => article.Published || !question.PublishedOnly).ToList();
            var chosen = await choose(allowed.Select(Told).ToList(), token).ConfigureAwait(false);
            return chosen.Select(guide => allowed.First(article => article.Url == guide.Url)).ToList();
        }, ct).ConfigureAwait(false);
        return SessionLocked || revision != Revision ? throw new RelaisScopeChangedException("La session a changé pendant la lecture de GLPI.") : articles.Select(Told).ToList();
    }

    /// <summary>The articles that the helpdesk published in GLPI, as this account sees them.</summary>
    private async Task<IReadOnlyList<Guide>> SearchPublishedHelpAsync(LibraryQuestion question, GuideChoice choose, CancellationToken ct)
    {
        var terms = SupportSearchText(TicketLibraryResolutionService.RelaisTerms(question.Searched));
        if (terms.Length == 0) return [];
        return (await Browser.SearchPublicFaqAsync(Settings.Copy(), terms, ct).ConfigureAwait(false)).Select(article => new Guide(RelaisSheet.Prefix + article.Url, article.Title, article.Text) { Url = article.Url }).ToList();
    }
}
