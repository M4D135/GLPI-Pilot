using System.Globalization;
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
        // A picture pasted in the question. Its words go back to the box of the page, and nowhere else.
        Register("assistant.picture.read", async (args, ct) => SessionLocked ? throw new InvalidOperationException("Déverrouillez le poste pour utiliser l’assistant.")
            : new { text = await PictureWords.ReadAsync(Text(args, "picture", PictureWords.Heaviest), ct).ConfigureAwait(false) });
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
        // What cannot wait is read before a model is loaded or a memory opened: the words of the message are enough. The answer keeps this instruction (Alarm).
        // For a technician, a text to write, a ticket to tell and a word to the memory are no problem to solve: none of them is answered with an alert.
        var access = Access.Of(OperatorView().Active, Text(args, "mode", 16));
        if (Text(args, "requestId", 80) is { Length: > 0 } requestId && TextWanted(args, question) is null && TicketToTell(args, question).Length == 0
            && (access.PublishedOnly || Flag(args, "plain") || MemoryOrder(question) is null) && Safeguards.Alert(question, access) is { Length: > 0 } alert)
            Publish("assistant.view", new { requestId, view = new AnswerView(AnswerView.Alert) { Warning = alert, Draft = true } });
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

    // The sentences that tell a danger never change: their meaning ships with the application, or is read once, with the first question that needs it.
    private byte[][]? _perilMeanings;
    private async Task<double?> PerilLeaningAsync(Func<IReadOnlyList<string>, CancellationToken, Task<byte[][]?>> read, byte[] message, CancellationToken ct)
    {
        try
        {
            _perilMeanings ??= RelaisShippedVectors.OfAll(Peril.Sentences, message.Length)
                ?? (await read(Peril.Sentences, ct).ConfigureAwait(false) is { } made && made.Length == Peril.Sentences.Count ? made : null);
        }
        catch (Exception) { ct.ThrowIfCancellationRequested(); }
        return Peril.Leaning(message, _perilMeanings);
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
            && (TextWanted(args, question) is not null || TicketToTell(args, question).Length > 0 || TicketToSettle(args, question).Length > 0 || AssistantAnswers(question) && !OrdersHeldTicket(question, HeldTicket(args)) || ConversationOnly && !NewTicketRequest.IsMatch(question) || WarnsRequester(args, question));
    /// <summary>What a requester reads first, whatever they ask for: « crée un ticket, ma batterie est gonflée », « note que mon chargeur fume ». A technician may
    /// well order a ticket about such a battery, or teach the memory what to do with one.</summary>
    private bool WarnsRequester(JsonElement args, string question) => Access.Of(OperatorView().Active, Text(args, "mode", 16)) is { PublishedOnly: true } access && Safeguards.Alert(question, access).Length > 0;
    /// <summary>A text that a technician asks for, and that no ticket settles. The button « Chercher dans les tickets résolus » refuses that reading.</summary>
    private TextRequest? TextWanted(JsonElement args, string question) => ConversationOnly || Flag(args, "search") || Access.Of(OperatorView().Active, Text(args, "mode", 16)).PublishedOnly
        ? null : TextRequest.Read(question, Text(args, "draft", LongestMessage).Trim().Length > 0);
    /// <summary>« Résume le ticket 42 », « Où en est-on ? » : the ticket that a technician wants told in a few lines.</summary>
    private string TicketToTell(JsonElement args, string question) => ConversationOnly || Flag(args, "search") || Access.Of(OperatorView().Active, Text(args, "mode", 16)).PublishedOnly ? "" : TicketToTell(question, HeldTicket(args));
#if GLPI_PILOT_RUST
    internal static string TicketToTell(string question, string held) =>
        RustDesktop.Call<string>(new { kind = "route", question, held, summary = true });
#else
    internal static string TicketToTell(string question, string held) => NewTicketRequest.IsMatch(question) || SplitRelaisRequest(question).Action.Length > 0 ? "" : TicketAsked.Of(question, held);
#endif
    // « Ferme-le », « Quel est son statut ? » : what is asked of the ticket that the page holds. With none, the way of GLPI asks which one.
    private static bool OrdersHeldTicket(string question, string held) => TicketInHand.OrdersInShort(question) || held.Length > 0 && RelaisAgentProtocol.NamesStatus(question);

    /// <summary>« Comment résoudre le ticket 42 ? » asks for help, and « Ticket 42 : l'imprimante est muette » tells a problem. « Résume le ticket 42 »
    /// and « Ferme le ticket 42 » do neither.</summary>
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
#if GLPI_PILOT_RUST
        return RustDesktop.Call<string>(new { kind = "route", question, held, summary = false });
#else
        var named = TicketInHand.Numbers(question);
        if (named.Count > 0) return named.Count == 1 && AssistantHelpsWith(question) ? named[0] : "";
        // A number that was not read names another ticket than the one of the page. What is asked of GLPI, or of this ticket in GLPI, is no problem to settle.
        if (TicketInHand.NamesAnother(question) || OrdersHeldTicket(question, held) || AskedOfGlpi.IsMatch(DashboardService.Normalize(question).Trim())) return "";
        return AssistantAnswers(question) || AssistantHelpsWith(question) ? held : "";
#endif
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
        + "Un symptôme, un message d’erreur ou un numéro de ticket suffit pour commencer. Je peux aussi résumer un ticket, écrire, traduire ou corriger un texte, et expliquer un terme. Pour une liste, un comptage ou une action dans GLPI, demandez-le ici aussi : l’Atelier s’en charge.";

    /// <summary>What is said to the assistant itself, and tells no problem. In the middle of one, « aide-moi » and « ça va » are about it.</summary>
    private static string? SaidToAssistant(string message, bool alone) => RelaisMessage.Read(message) is { Kind: RelaisMessage.Social, Courtesy: var courtesy }
        && (courtesy is "greeting" or "thanks" or "farewell" || alone && courtesy is "capabilities" or "wellbeing") ? courtesy : null;

    private async Task<RelaisLocalAnswer> AnswerAssistantAsync(JsonElement args, TicketLibraryStore store, string installation, RelaisTalk talk, string reasoning, Action<string>? progress, CancellationToken ct)
    {
        var message = Text(args, "question", LongestMessage).Trim();
        var access = Access.Of(OperatorView().Active, Text(args, "mode", 16));
        var alarm = Safeguards.Alert(message, access);
        var wanted = TextWanted(args, message);
        // What a sheet of the application explains is given as it was written.
        if (wanted is { Kind: TextRequest.Explain } && talk.Sheets.Any(sheet => TextRequest.Explained(sheet.Title, message).Same)) wanted = null;
        var summed = wanted is null ? TicketToTell(args, message) : "";
        var number = summed.Length > 0 ? "" : TicketToSettle(args, message);
        // A ticket that this conversation did not speak of yet begins another problem.
        var thread = talk.Thread is { IsOpen: false } ongoing && (number.Length == 0 || ongoing.Problem?.Ticket == number) && MayContinue(ongoing, access) ? ongoing : null;
        var turn = Continuation.Read(message, thread);
        // « Écris-lui que c'est réparé » asks for a message, and closes nothing. « C'est bon, mais j'ai perdu mon téléphone » closes nothing either.
        if ((wanted is not null || summed.Length > 0 || alarm.Length > 0 ? null : turn.Solved ? "thanks" : SaidToAssistant(message, thread is null)) is { } courtesy)
            return new("chat", courtesy == "capabilities" && !access.PublishedOnly ? WhatItDoes : RelaisMessage.Fixed(courtesy, access.PublishedOnly ? "user" : talk.Where), []) { Talk = RelaisMessage.Greeting };
        var before = turn.Continues ? thread : null;
        // What follows speaks of the same ticket, even when the page does not say it again. Another subject leaves it, unless its number is written.
        if (before?.Problem is { } same && number.Length == 0 && !access.PublishedOnly) number = same.Ticket;
        else if (before is null && thread is not null && TicketInHand.Numbers(message).Count == 0) number = "";
        // A conversation resumed from the history, or begun by a former version, only knows what was asked and cited.
        var problem = before is null ? null : before.Problem ?? new(before.Root.Length > 0 && before.Root != before.Question ? before.Root + "\n" + before.Question : before.Question, "", before.Cited, []);
        RelaisLocalAnswer Describe(string text) => new("describe", text, []) { Talk = "describe", Thread = RelaisThread.After(null, RelaisPrompts.VagueSubject, message, text, []) };
        // A symptom alone needs a subject. After an answer the very same words report a failed attempt.
        if (alarm.Length == 0 && wanted is null && summed.Length == 0 && before is null && number.Length == 0
            && RelaisMessage.Distinctive(message).Length == 0)
        {
            if (access.PublishedOnly)
                return Describe(RelaisPrompts.VagueForRequester);
            if (TicketLibraryResolutionService.RelaisContentWords(message).Length < 2) return Describe(RelaisPrompts.Vague);
        }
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
        if (summed.Length > 0)
        {
            var digest = await TellTicketAsync(summed, message, store, installation, talk, requestId, open, keep, Step, Thinking, ct).ConfigureAwait(false);
            if (thought.Length > 0) Publish("assistant.thought", new { requestId, text = thought });
            return digest;
        }
        // The name of a tool, of a server or of a person of this service: the model would make its meaning up. The page may ask for it all the same.
        if (wanted is { Kind: TextRequest.Explain } && !Flag(args, "explain") && Notions.Unknown(message) is { Length: > 0 } name)
            return await NamedAsync(name, store, installation, access, talk, reachable, open, keep, Step, ct).ConfigureAwait(false);
        if (wanted is not null)
        {
            // « Écris un message à l'utilisateur » speaks of the ticket that the page holds. « Écris un mail pour la coupure de lundi » does not.
            var held = TextRequest.LeansOn(message, "") ? HeldTicket(args) : "";
            var text = await WriteTextAsync(wanted, message, Text(args, "draft", LongestMessage).Trim(), thread, store, talk, requestId, Step, Thinking,
                held.Length == 0 ? null : token => ReadInHandAsync(store, installation, held, open, true, Step, keep, token), ct).ConfigureAwait(false);
            if (thought.Length > 0) Publish("assistant.thought", new { requestId, text = thought });
            return text;
        }
        var hand = number.Length == 0 ? null : await ReadInHandAsync(store, installation, number, open, before is not null, Step, keep, ct).ConfigureAwait(false);
        // The first message says what the ticket says, and what the person adds to it. The next ones speak for themselves.
        var beside = number.Length == 0 || before is not null ? "" : TicketInHand.Beside(message);
        if (number.Length > 0 && hand is null && before is null && beside.Length == 0)
            return Describe(open ? Unread(number) + " Décrivez le problème ici : ce qui ne marche pas, le message affiché, et depuis quand."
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
            Ticket = hand, Typed = typed, Alarm = alarm,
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
            Leaning = talk.Vectors is not { } meanings ? null : (sense, token) => PerilLeaningAsync(meanings, sense, token),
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
            Listed = access.PublishedOnly ? null : () => IsHistorical || Result is not { } list ? [] : OpenCase.InList(list, EffectiveSettings, installation),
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

    /// <summary>What is written here of a name that nothing general explains. It comes as a text does, beside the answer in hand, and changes nothing of it.</summary>
    private async Task<RelaisLocalAnswer> NamedAsync(string name, TicketLibraryStore store, string installation, Access access, RelaisTalk talk, bool reachable, bool open, bool keep, Action<InquiryStep> progress, CancellationToken ct)
    {
        var missed = new List<string>();
        var taught = (talk.Recall?.Meanings ?? []).Select(word => new Guide("kbza:" + word.From, "Note du service", $"« {word.From} » veut dire « {word.To} ».") { Note = true });
        var noted = (talk.Recall?.Kept ?? []).Select(note => new Guide("kbza:" + note.Id, "Note du service", note.Text) { Note = true, Date = note.Date });
        var answer = await AssistantAnswer.NamedAsync(store, new(installation, name, access) { Notes = [.. taught, .. noted] }, new()
        {
            Progress = progress, Note = RelaisJournal.Note, Published = open ? SearchKnowledgeBaseAsync : null,
            Elsewhere = reachable ? (asked, held, token) => ReadSolvedInGlpiAsync(asked, held, progress, keep, missed.Add, token) : null
        }, ct).ConfigureAwait(false);
        return answer with { Notice = string.Join(' ', missed.Prepend(answer.Notice).Where(part => part.Length > 0)) };
    }

    private static string Unread(string id) => $"Je n’ai pas pu lire le ticket {id} : il n’existe pas, votre compte n’y a pas accès, ou GLPI n’a pas répondu.";

    /// <summary>A ticket told in three lines. GLPI is read again when it is open, for only GLPI knows where a ticket stands. Nothing is searched, and what was
    /// answered before stays as it was. Without a model, or when it fails, the words of the ticket are given.</summary>
    private async Task<RelaisLocalAnswer> TellTicketAsync(string id, string message, TicketLibraryStore store, string installation, RelaisTalk talk, string requestId, bool open, bool keep,
        Action<InquiryStep> progress, Action<string> thinking, CancellationToken ct)
    {
        if (await ReadInHandAsync(store, installation, id, open, false, progress, keep, ct, now: true).ConfigureAwait(false) is not { } ticket)
            return new("chat", open ? Unread(id) : $"Le ticket {id} n’est pas sur ce poste, et GLPI n’est pas ouvert. Ouvrez votre session GLPI, puis redemandez-le.", []) { Talk = RelaisMessage.Greeting };
        var digest = TicketDigest.Read(ticket).Saying(message);
        progress(new(InquiryStep.Text, "Je résume le ticket " + id) { Ticket = id });
        // What GLPI says is on the screen while the model writes.
        void Show(string lines) { if (requestId.Length > 0) Publish("assistant.text", new { requestId, text = digest.With(lines) }); }
        static string Clean(string text) => HiddenCharacters.Removed(text).Replace("**", "", StringComparison.Ordinal).Trim();
        var (lines, cut, failed) = ("", false, false);
        if (talk.Write is { } write && digest.Tells)
        {
            Show("");
            try
            {
                lines = Clean(await write(AssistantPrompts.For(digest, AssistantPrompts.Service(RelaisChatPolicy.Current)) with { Thought = requestId.Length == 0 ? null : thinking, Cut = () => cut = true },
                    AssistantPrompts.Asked(digest), ct, soFar => Show(Clean(soFar))).ConfigureAwait(false));
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException or System.ComponentModel.Win32Exception or TimeoutException)
            {
                ct.ThrowIfCancellationRequested();
                AppPaths.AppendLog("Assistant, résumé : " + error.GetType().Name + AppPaths.Origin(error));
                failed = true;
            }
        }
        var written = lines.Length > 0;
        var read = ticket.Document.ReadAt ?? ticket.Document.Seed.ObservedAt;
        var notices = new List<string>();
        if (ticket.Kept) notices.Add($"Le ticket {id} n’a pas été relu dans GLPI : ce résumé part de la copie de ce poste, du {read.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}.");
        if (failed) notices.Add("Le modèle n’a pas pu écrire : voici les mots du ticket.");
        if (cut) notices.Add("Le résumé dépassait la longueur prévue : sa fin manque.");
        if (digest.Withheld > 0) notices.Add(digest.Withheld > 1 ? $"{digest.Withheld} échanges privés, ou de visibilité inconnue, n’y figurent pas." : "Un échange privé, ou de visibilité inconnue, n’y figure pas.");
        if (digest.Left > 0) notices.Add(digest.Left > 1 ? $"Ses {digest.Left} échanges les plus anciens n’ont pas été lus." : "Son échange le plus ancien n’a pas été lu.");
        if (ticket.Ordered) notices.Add("Ce ticket contenait une phrase adressée à l’assistant : elle n’a pas été suivie.");
        if (written && TextRequest.Remark(digest, lines) is { Length: > 0 } added) notices.Add(added);
        return new("chat", digest.With(written ? lines : digest.Tells ? digest.Extracts : "Ce ticket ne dit rien de plus."),
            [new(ticket.Key, ticket.Document.Seed.Ticket, ticket.Title, "Ticket", read, "", "", "") { SolvedAt = ticket.Document.Seed.LastModifiedAt }])
        {
            Talk = InquiryStep.Text, Mark = written ? $"Résumé écrit d’après le ticket {id}. Relisez avant de l’envoyer." : $"Extraits du ticket {id}, sans rédaction.",
            Notice = string.Join(' ', notices), StopReason = "Ticket résumé, sans recherche.",
            View = new AnswerView(digest.Settled ? AnswerView.Settled : AnswerView.Told) { About = new(ticket.Id, ticket.Title, ticket.Url) }
        };
    }

    // The engine holds some 4 000 words and signs, what it reads and what it writes together. A long text leaves less room to what surrounds it.
    private const int NotesGiven = 4, NoteCharacters = 300, ContextCharacters = 3200, SheetsGiven = 2, GivenCharacters = 5200, BlanksShown = 4, WordsTaken = 4;
    private static readonly Regex Presented = new(@"^\s*(?:(?:réponse|traduction|nouveau texte|texte (?:traduit|corrigé|réécrit))\s*:\s*|(?:voici|voilà|bien sûr|d['’]accord)\b[^\n]{0,90}:\s*\n+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Heading = new(@"(?<=^|\n)#{1,6}[ \t]+", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)),
        Fence = new(@"(?<=^|\n)[ \t]*```[\w+-]*[ \t]*(?:\n|$)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    // « [à compléter] », « [Votre nom] ».
    private static readonly Regex Blank = new(@"\[[^\[\]\n]{2,40}\]", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    // A small model sometimes begins by copying what it was given, up to the line where its own text was expected.
    private static readonly Regex Copied = new(@"^\s*(?:TEXTE|DEMANDE)[ \t]*\r?\n(?:[\s\S]*?\n[ \t]*(?:Réponse|Traduction|Nouveau texte)[ \t]*:\s*)?", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>A text that the model writes alone. No ticket is searched, nothing of it is learnt, and it is only shown: the person reads it again, copies it
    /// and sends it. What was answered before stays as it was.</summary>
    private async Task<RelaisLocalAnswer> WriteTextAsync(TextRequest wanted, string message, string draft, RelaisThread? thread, TicketLibraryStore store, RelaisTalk talk, string requestId,
        Action<InquiryStep> progress, Action<string> thinking, Func<CancellationToken, Task<TicketInHand?>>? readTicket, CancellationToken ct)
    {
        static RelaisLocalAnswer Said(string text) => new("chat", text, []) { Talk = RelaisMessage.Greeting };
        if (talk.Write is not { } write) return Said("Ce poste ne peut pas écrire de texte : aucun modèle local n’est prêt. Choisissez-en un dans Réglages › Assistant.");
        if (wanted.Lacks && (thread is null || TextRequest.OfAnother(message))) return Said(wanted.Kind == TextRequest.Translate ? "Collez le texte à traduire après votre demande, par exemple « Traduis en anglais : … »." : "Collez le texte à changer après votre demande, par exemple « Corrige ce texte : … ».");
        var given = message.Length + draft.Length + 3 * (message.Count(AssistantPrompts.Foreign) + draft.Count(AssistantPrompts.Foreign)) / 2;
        if (given > GivenCharacters) return Said("Ce texte est trop long pour être traité en une fois sur ce poste. Donnez-le en plusieurs parties.");
        // What was said before serves a message that leans on it, and would mislead any other: a mail about a server holds nothing of the last printer, and
        // « traduis ça » speaks of the text that it gives.
        var context = new List<string>();
        var parted = GivenText.Of(wanted, message);
        if (parted is null && readTicket is not null && await readTicket(ct).ConfigureAwait(false) is { } ticket) context.Add($"Ticket {ticket.Id} : {ticket.Text}");
        if (parted is null && thread is not null && !wanted.OfDraft && (wanted.Lacks || TextRequest.LeansOn(message, thread.Text)))
            context.Add("Problème : " + (thread.Problem is { Told.Length: > 0 } problem ? problem.Told : thread.Question) + "\nRéponse donnée : " + thread.Answer);
        var notes = (talk.Recall?.Kept ?? []).OrderBy(note => note.Kind == RelaisMemoryItem.Instruction ? 0 : 1).Take(NotesGiven).Select(note => "Note du service : " + RelaisVectors.Cut(note.Text, NoteCharacters)).ToList();
        context.AddRange(notes);
        IReadOnlyList<Guide> sheets = [];
        if (wanted.Steps && talk.Sheets.Count > 0)
        {
            var vector = await RelaisAnswer.VectorAsync(talk, RelaisVectors.Cut(message), ct).ConfigureAwait(false);
            sheets = (await RelaisSheets.RankAsync(store, talk.Sheets, message, vector, ct, null, talk.Meaning).ConfigureAwait(false))
                .Where(item => item.Closeness >= RelaisThresholds.Sheet).Take(SheetsGiven).Select(item => Guide.Of(item.Sheet)).ToList();
        }
        else if (wanted.Kind == TextRequest.Explain) sheets = talk.Sheets.Where(sheet => TextRequest.Explained(sheet.Title, message).Near).Take(1).Select(Guide.Of).ToList();
        context.AddRange(sheets.Select(sheet => $"Fiche générale « {sheet.Title} » : {sheet.Answer}"));
        progress(new(InquiryStep.Text, wanted.Kind == TextRequest.Explain ? "J’explique" : "J’écris le texte"));
        // Nothing of the context can close it, or open another one.
        var room = ContextCharacters - given;
        var known = room <= 0 ? "" : RelaisVectors.Cut(HiddenCharacters.Removed(string.Join('\n', context)), room).Replace('‹', '<').Replace('›', '>');
        // Beside its order, a letter to translate gets an answer instead. The text goes apart, and the last line says what is expected.
        var (piece, order) = wanted.OfDraft ? (draft, message.Trim()) : parted is null ? ("", message.Trim()) : (parted.Text, parted.Order);
        if (wanted.Kind == TextRequest.Change && piece.Length > 0) order = TextRequest.Measured(order, piece);
        string Asking(string what) => (known.Length == 0 ? "" : "‹contexte›\n" + known + "\n‹/contexte›\n") + (piece.Length == 0 ? "" : "TEXTE\n" + piece + "\n") + "DEMANDE\n" + what
            + (piece.Length == 0 ? "\nRéponse :" : wanted.Kind == TextRequest.Translate ? "\nTraduction :" : "\nNouveau texte :");
        // What is pasted in a mail holds no mark of a page, unless the text given had some.
        var marked = $"{message}\n{draft}" is var said && (said.Contains('`') || said.Contains("\n#", StringComparison.Ordinal));
        string Clean(string text)
        {
            var plain = Presented.Replace(Copied.Replace(HiddenCharacters.Removed(text), ""), "").Replace("**", "", StringComparison.Ordinal);
            // In a block of commands, « # » begins a remark: only the lines around the block go.
            return (marked ? plain : plain.Contains("```", StringComparison.Ordinal) ? Fence.Replace(plain, "") : Heading.Replace(plain, "").Replace("`", "", StringComparison.Ordinal)).Trim();
        }
        var cut = false;
        async Task<string> Written(string what)
        {
            cut = false;
            return Clean(await write(AssistantPrompts.For(wanted, message + draft, AssistantPrompts.Service(RelaisChatPolicy.Current)) with { Thought = requestId.Length == 0 ? null : thinking, Cut = () => cut = true }, Asking(what), ct,
                requestId.Length == 0 ? null : soFar => Publish("assistant.text", new { requestId, text = Clean(soFar) })).ConfigureAwait(false));
        }
        var (source, same) = (piece.Length > 0 ? piece : message + "\n" + known, false);
        string written;
        try
        {
            written = await Written(order).ConfigureAwait(false);
            // A small model sometimes gives back, as it was, what it had to translate or to say otherwise. It is asked once more, and told so.
            if (TextRequest.Unchanged(wanted, order, source, written))
            {
                written = await Written(order.TrimEnd(' ', '.', ':') + ". Ne recopie pas le texte donné : écris " + (wanted.Kind == TextRequest.Translate ? "sa traduction." : "autre chose, avec le même sens.")).ConfigureAwait(false);
                same = TextRequest.Unchanged(wanted, order, source, written);
            }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            ct.ThrowIfCancellationRequested();
            AppPaths.AppendLog("Assistant, texte : " + error.GetType().Name + AppPaths.Origin(error));
            throw new InvalidOperationException("Le modèle de ce poste n’a pas pu écrire ce texte. Réessayez.", error);
        }
        if (written.Length == 0) throw new InvalidOperationException("Le modèle de ce poste n’a rien écrit. Réessayez, ou demandez-le autrement.");
        var blanks = Blank.Matches(written).Select(blank => blank.Value).Where(blank => !message.Contains(blank, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).Take(BlanksShown).Select(blank => $"« {blank} »").ToList();
        // A sheet that was near the request is only named when the text took something from it.
        var asked = TicketLibraryResolutionService.RelaisContentWords(message).ToHashSet(StringComparer.Ordinal);
        var told = TicketLibraryResolutionService.RelaisContentWords(written).Where(word => !asked.Contains(word)).ToHashSet(StringComparer.Ordinal);
        sheets = sheets.Where(sheet => TicketLibraryResolutionService.RelaisContentWords(sheet.Answer).Count(told.Contains) >= WordsTaken).ToList();
        var drawnFrom = sheets.Count > 0 ? "d’après " + string.Join(" et ", sheets.Select(sheet => $"« {sheet.Title} »")) + (sheets.Count > 1 ? ", fiches générales" : ", fiche générale") : "sans chercher dans vos tickets";
        return new("chat", written, [])
        {
            // The page puts this text beside the answer in hand, with its own buttons.
            Talk = InquiryStep.Text, Searchable = !wanted.OfDraft,
            Mark = wanted.Kind != TextRequest.Explain ? $"Écrit {drawnFrom}. Relisez avant d’envoyer." : sheets.Count > 0 ? $"Expliqué {drawnFrom}. À vérifier." : "Explication générale, à vérifier : elle ne vient pas de vos tickets.",
            Notice = string.Join(' ', new[] { same ? "Le modèle a rendu le texte sans le " + (wanted.Kind == TextRequest.Translate ? "traduire" : "changer") + ". Réessayez, ou demandez-le autrement." : "", cut ? "Le texte dépassait la longueur prévue : sa fin manque." : "", blanks.Count > 0 ? "Remplacez " + string.Join(", ", blanks) + "." : "",
                // A mail that announces a cut may give a reason that nobody told. The person sees it before anyone else does.
                TextRequest.Remark(wanted, written, message + "\n" + draft + "\n" + known) }.Where(part => part.Length > 0)),
            StopReason = "Texte écrit par le modèle, sans recherche."
        };
    }

    /// <summary>What was said from the tickets, or from an article of the service, stays with those who may read them, even when the page sends it back.</summary>
    private bool MayContinue(RelaisThread thread, Access access) => !access.PublishedOnly || thread.Problem is not { Ticket.Length: > 0 }
        && (thread.Problem?.Published ?? (ConversationOnly || thread.Answer.Length == 0 || thread.Subject == RelaisPrompts.VagueSubject))
        && !thread.Cited.Concat(thread.Said).Concat(thread.Shown).Concat(thread.Problem?.Offered ?? []).Any(RelaisAnswer.IsTicket);

    /// <summary>The ticket in hand: what this computer keeps of it when it is settled or when GLPI is closed, else what GLPI says of it now, for an open
    /// ticket moves. Null when neither has it.</summary>
    /// <param name="now">What matters is where the ticket stands: a settled one may have been opened again.</param>
    private async Task<TicketInHand?> ReadInHandAsync(TicketLibraryStore store, string installation, string id, bool open, bool known, Action<InquiryStep> progress, bool keep, CancellationToken ct, bool now = false)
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
        if (kept is { Solved: true } && !now) return Held(kept);
        var old = kept is null ? null : kept with { Kept = true };
        if (!open) return old is null ? null : Held(old);
        try
        {
            var detail = await Browser.ReadRelaisLiveTicketAsync(Settings.Copy(), id, "", ct, (hit, seen, token) => RememberedAsync(installation, hit, seen, token), LibrarySettings.SourceTimeZone, LibrarySettings.SourceDateOrder).ConfigureAwait(false);
            if (SessionLocked || revision != Revision) throw new RelaisScopeChangedException("La session a changé pendant la lecture de GLPI.");
            if (detail is not { Document: { } read, Hit: { } hit } || TicketLibraryStore.ObservedTicket(installation, hit, read) is not { } ticket) return old;
            if (keep) await KeepReadAsync(installation, detail.StableScope, hit, detail, ct).ConfigureAwait(false);
            return Held(TicketInHand.Read(ticket) with { Withheld = TicketDigest.Private(read) });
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
        if (question.PublishedOnly || ConversationOnly || !RelaisOnline || question.Installation != ObjectIdentity.Installation(settings.PortalUrl)) return [];
        var revision = Revision;
        var focus = new RelaisTitleFocus(question.Searched, []);
        var listed = new Dictionary<string, (RelaisLivePage Page, RelaisLiveHit Hit, int Weight)>(StringComparer.Ordinal);
        var history = new Dictionary<string, (RelaisLivePage Page, RelaisLiveHit Hit)>(StringComparer.Ordinal);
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
            limited(Slow() || unconfirmed is TimeoutException ? "GLPI est lent à chercher : seuls les titres des tickets y ont été parcourus."
                : "GLPI n’a pas permis de chercher dans le texte des tickets : seuls leurs titres y ont été parcourus.");
            RelaisJournal.Note("recherche", () => new { ou = "glpi", titresSeuls = true, erreur = unconfirmed is null ? "" : LibraryInquiry.Said(unconfirmed) });
        }

        void Keep(RelaisLivePage page)
        {
            if (scope.Length > 0 && page.Scope != scope) throw new RelaisScopeChangedException("La session GLPI a changé pendant la recherche.");
            (scope, stable) = (page.Scope, page.StableScope);
            hidden |= page.Narrowed;
            foreach (var hit in page.Rows)
            {
                if (LibraryCollectionScopePlanner.ParseStatusCode(hit.Status) is not (5 or 6)) continue;
                var key = TicketLibraryRules.Key(new TicketReference(hit.Id, hit.Url));
                if (held.Contains(key)) continue;
                // A title names the problem better than a description that quotes a whole mail. A solution that says something is worth opening first.
                var summary = string.Join('\n', hit.Title, hit.Told, hit.Settled);
                // A native hit in the exchanges is only a candidate, never a quote.
                // Keep it separate so a long list cannot displace the strongest titles.
                if (page.SearchedHistory && !focus.Evaluate(summary).Specific)
                {
                    if (history.Count < LiveTickets) history.TryAdd(hit.Id, (page, hit));
                    continue;
                }
                var weight = 2 * Close(hit.Title) + Close(summary);
                // What a person noted as the remedy of such a problem is read before all the others.
                if (weight > 0) listed.TryAdd(hit.Id, (page, hit, weight + (question.Worked.Contains(key) ? 1000 : hit.Settled is { Length: > 0 } settled && !RelaisAdministrativeClosure.Only(settled) ? 3 : 0)));
            }
        }
        if (hidden) limited("GLPI cache des tickets à ce compte par un filtre par défaut : des cas déjà réglés ont pu m’échapper.");
        // Two tickets that say the same of the problem: the one changed last tells the present state of things.
        var chosen = listed.Values.OrderByDescending(item => item.Weight).ThenByDescending(item => item.Hit.LastModifiedAt).Take(LiveTickets).Select(item => (item.Page, item.Hit, History: false)).ToList();
        // Spend at most one of the existing reads on an exchange absent from the summary.
        foreach (var candidate in history.Values.Where(item => !listed.ContainsKey(item.Hit.Id)).OrderByDescending(item => item.Hit.LastModifiedAt).Take(1))
        {
            if (chosen.Count == LiveTickets) chosen.RemoveAt(chosen.Count - 1);
            chosen.Add((candidate.Page, candidate.Hit, true));
        }
        var read = new List<TicketLibraryDocument>();
        Exception? refused = null;
        foreach (var ((list, hit, fromHistory), index) in chosen.Select((item, index) => (item, index)))
        {
            if (!fromHistory) progress(new(InquiryStep.Live, $"Je lis dans GLPI le ticket {hit.Id} ({index + 1} sur {chosen.Count})") { Count = index + 1, Total = chosen.Count, Ticket = hit.Id });
            try
            {
                var detail = await Browser.ReadRelaisListedTicketAsync(settings, list, hit, ct, fromHistory ? null : (row, seen, token) => RememberedAsync(question.Installation, row, seen, token), LibrarySettings.SourceTimeZone, LibrarySettings.SourceDateOrder).ConfigureAwait(false);
                if (SessionLocked || revision != Revision || detail.Scope != scope || detail.Id != hit.Id || detail.Url != hit.Url)
                    throw new RelaisScopeChangedException("La session ou la fiche GLPI a changé pendant la lecture.");
                if (detail.Document is not { } document || TicketLibraryStore.ObservedTicket(question.Installation, detail.Hit ?? hit, document) is not { } ticket) continue;
                if (fromHistory)
                {
                    var intent = new RelaisIncidentFocus(question.Searched, true);
                    if (intent.Unrelated(hit.Title, detail) || !LibraryInquiry.MatchingHistory(ticket, detail, action =>
                        focus.Evaluate(string.Join('\n', hit.Title, detail.Problem, action.Body, action.Confirmation?.Text)).Complete &&
                        intent.Applicable(hit.Title, detail, action))) continue;
                }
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
