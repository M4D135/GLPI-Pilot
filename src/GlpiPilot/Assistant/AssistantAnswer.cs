using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>One question, from the search to the text shown: look for how it was settled before, show it at once, let the model write from it,
/// keep what the cases prove. Every road ends with something useful: what the model wrote, else the remedies as the tickets tell them, else
/// what to check and what to tell.</summary>
internal static class AssistantAnswer
{
    // Notes of the reranker. Above the first, a case speaks of this problem even where the model left it out. Below the second, it is foreign to
    // it: neither the model nor the person sees it as close. On the invented library, the questions that have a precedent reach the first, and
    // those that have none stay under the second.
    internal const float Sure = 0f, Close = -3.6f;
    // Closeness in meaning, read when the reranker calls everything foreign. From the first, a ticket is near all the same; from the second, it is only
    // listed. Measured on 144 invented questions that have a precedent and 168 that have none: the first gives 8 fewer empty answers for 3 more strangers.
    internal const double Same = .63, Akin = .58;
    internal const int Composed = 3;
    private const int Quoted = 600, Listed = 5, Forgotten = 2;
    // What follows another line, once it is alone or first.
    private static readonly Regex Following = new(@"^(?:(?:si|quand) (?:cela|ça|rien|le problème|la panne|l['’]erreur|le défaut)\b[^,]{0,60},|sinon,?|ensuite,?|puis,?|enfin,?|de plus,?|aussi,?|également,?|en dernier recours,?)\s+",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    internal static async Task<AssistantReply> AskAsync(TicketLibraryStore store, LibraryQuestion question, AssistantTools tools, string reasoning, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var alert = question.Alarm.Length > 0 ? question.Alarm : Safeguards.Alert(question.Message, question.Access);
        // A person who may have given a password away needs one instruction at once, in words that somebody chose, not in those of a model.
        if (alert.Length > 0 && question.PublishedOnly) return Instructed(alert);
        // A technician searches too, and reads first what cannot wait for the end of the search.
        if (alert.Length > 0) Warn();
        void Warn()
        {
            if (tools.Drawn is not { } page) return;
            void Draw(AnswerView view) => page(view with { Warning = alert });
            tools = tools with { Drawn = Draw };
            Draw(new(AnswerView.Alert) { Draft = true });
        }

        tools.Progress?.Invoke(new(InquiryStep.Search, question.PublishedOnly ? "Je cherche dans l’aide publiée" : "Je cherche dans les tickets résolus"));
        if (question.Notes.Count > 0) question = question with { Notes = question.Notes.Where(RemedyContext.For(question).Fits).ToList() };
        if (question.Bare && alert.Length == 0 && question.Notes.Count == 0 && await ChoiceAsync(store, question, tools, ct).ConfigureAwait(false) is { } choice) return choice;
        CaseFile Pieces(Findings known) => CaseFile.Of(alert.Length > 0 ? Under(alert, known, question, tools.Sheets) : known, question.Notes, CaseFile.Room(reasoning));
        Attempts Tried(Findings known) => question.AllTried(known.Dropped.Select(remedy => remedy.Case.Remedy));
        // GLPI takes seconds to read: what this computer knows is shown meanwhile.
        // The words of the message raise the alert at once, and its meaning a moment later.
        var found = await LibraryInquiry.SearchAsync(store, question, tools with
        {
            Known = known => Preview(question, Pieces(known), Tried(known), tools), Danger = alert.Length > 0 ? null : danger => { alert = danger; Warn(); }
        }, ct).ConfigureAwait(false);
        if (alert.Length > 0 && question.PublishedOnly) return Instructed(alert);
        var ongoing = found.Ongoing.Select(ViewOpen.Of).ToList();
        var shared = ViewShared.Of(found.Shared);
        if ((ongoing.Count > 0 || shared is not null) && tools.Drawn is { } draw) tools = tools with { Drawn = view => draw(view with { Ongoing = ongoing, Shared = shared }) };
        var attempts = Tried(found);
        var tried = question.PublishedOnly ? question.Tried.Count + question.Offered.Count > 0 : found.Dropped.Count > 0 || found.Near.Any(remedy => attempts.Covers(remedy.Case.Remedy));
        var file = Pieces(found);
        Preview(question, file, attempts, tools);

        AnswerCheck? read = null;
        var failed = false;
        // The words of the alert are fixed, and those of a sheet are told as they are: a model would only make the person wait, or add a gesture of its own.
        var spared = alert.Length > 0 && file.Pieces.All(piece => piece.Guide is { Sheet: true });
        if (tools.Write is not null && !spared)
        {
            var cases = file.Pieces.Count(piece => piece.Remedy is not null);
            tools.Progress?.Invoke(new(InquiryStep.Write, cases == 0 ? "Je rédige" : "Je rédige à partir de " + Count(cases, "cas proche", "cas proches")) { Count = cases });
            try { read = await WriteAsync(file, question, attempts, tried, tools, ct).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException or Win32Exception or TimeoutException)
            {
                ct.ThrowIfCancellationRequested();
                failed = true;
                // The page says that the model failed. Only the journal of this computer says where, and never with a word of a ticket.
                AppPaths.AppendLog("Assistant, rédaction : " + error.GetType().Name + AppPaths.Origin(error));
                tools.Note?.Invoke("echec", () => new { ou = "redaction", erreur = error.GetType().Name });
            }
        }
        var near = found.Near.Where(remedy => !attempts.Covers(remedy.Case.Remedy)).ToList();
        if (found.Closest is { } akin && !attempts.Covers(akin.Case.Remedy)) near = [akin];
        var parts = Warned(question, Learned(question, Compose(question, found, file, read, near.Count, attempts, tried)));
        // What to do is said: the message displayed can wait, and a model adds no advice of its own. To say that no ticket tells this problem would be no help.
        if (alert.Length > 0) parts = parts.Gestures.Count > 0 ? parts with { Question = "", Advice = [] }
            : new(AnswerView.Alert, near.Count switch { 0 => "Suivez d’abord cette consigne.", 1 => "Le cas le plus proche est listé dessous.", _ => "Les cas les plus proches sont listés dessous." }, []);
        var cited = parts.Cited;
        // The other remedies, each with what it says: a technician sees at a glance whether one of them fits better.
        var others = near.Where(remedy => cited.All(piece => piece.Key != remedy.Case.Key)).Take(Listed).ToList();
        var steps = new List<RelaisLocalStep> { new($"Recherche : {Count(found.Opened, "ticket résolu lu", "tickets résolus lus")}{(found.Live > 0 ? ", dont " + found.Live.ToString(French) + " dans GLPI à l’instant" : "")}, {Count(found.Remedies.Count, "remède distinct", "remèdes distincts")}.") };
        if (read is not null)
            steps.Add(new("Rédaction : " + Count(read.Lines.Count, "ligne gardée", "lignes gardées") + (read.Refused.Count == 0 ? "." : ", " + Count(read.Refused.Count, "passage retiré", "passages retirés") + " après contrôle.") + (read.Cut ? " Le modèle écrivait trop : seules ses phrases entières ont été lues." : "")));
        else if (failed) steps.Add(new("Le modèle n’a pas pu rédiger : les remèdes sont montrés tels que les tickets les racontent."));
        var notices = new[]
        {
            alert, !found.Unreachable ? "" : question.PublishedOnly ? "L’aide publiée dans GLPI n’a pas pu être lue." : "GLPI n’a pas pu être lu : seuls les tickets copiés sur ce poste ont été cherchés.",
            file.Ordered || question.Ticket is { Ordered: true } ? (question.PublishedOnly ? "Un texte d’aide" : "Un ticket") + " contenait une phrase adressée à l’assistant : elle n’a pas été suivie." : ""
        };
        var (sources, points) = Sourced(cited);
        var answer = new RelaisLocalAnswer(parts.Gestures.Count > 0 ? "written" : "advice", Text(parts), sources)
        {
            Points = points, Similar = others.Select(remedy => Mention(remedy.Case)).ToList(), SimilarCount = others.Count, Steps = steps, Examined = found.Opened,
            Mark = parts.Advice.Count > 0 ? "Conseil général du modèle, à vérifier : aucun ticket ne le confirme." : "", Notice = string.Join('\n', notices.Where(notice => notice.Length > 0)),
            StopReason = points.Count > 0 ? "Réponse appuyée sur " + Count(points.Count, "source.", "sources.") : "Aucun cas résolu retenu."
        };
        tools.Note?.Invoke("ecran", () => new { mode = answer.Mode, etat = parts.State, remedes = Shown(answer) });
        return new(answer, AnswerView.Of(parts) with { Warning = alert, Others = others.Select(ViewSource.Of).ToList(), Ongoing = ongoing, Shared = shared, Work = Work(found, file, read, spared ? ViewWork.Spared : failed ? ViewWork.Failed : ViewWork.Absent, attempts) }, found);
    }

    private static AssistantReply Instructed(string alert) =>
        new(new("advice", alert, []) { Mark = "Consigne de sécurité du service informatique.", StopReason = "Alerte de sécurité." }, new(AnswerView.Alert) { Warning = alert }, Findings.None);

    /// <summary>What stays beside an alert: the cases that the reranker is sure of or that worked here, what the service wrote, and the sheet on this very
    /// danger. Where there is no such sheet, as for a swollen battery, the close cases stay too. The others are still listed under the answer.</summary>
    private static Findings Under(string alert, Findings found, LibraryQuestion question, IReadOnlyList<RelaisSheet> sheets)
    {
        var titles = Safeguards.Sheets(alert);
        var sheet = found.Guides.FirstOrDefault(guide => guide.Sheet && titles.Contains(guide.Title))
            ?? sheets.Where(known => titles.Count > 0 && known.Title == titles[0] && !question.Tried.Contains(known.Key)).Select(Guide.Of).FirstOrDefault();
        return found with
        {
            Remedies = found.Remedies.Where(remedy => remedy.Score >= Sure || titles.Count == 0 && remedy.Near || remedy.ToldBy(question.Worked)).ToList(),
            Guides = [.. found.Guides.Where(guide => !guide.Sheet), .. sheet is null ? Array.Empty<Guide>() : [sheet]]
        };
    }

    /// <summary>One word names a thing, and no trouble with it. What was settled about it is listed, the most frequent first, for the person to choose or to
    /// say more: nothing is written of a problem that nobody told. Null when too little is known of this thing.</summary>
    private static async Task<AssistantReply?> ChoiceAsync(TicketLibraryStore store, LibraryQuestion question, AssistantTools tools, CancellationToken ct)
    {
        var found = await LibraryInquiry.SearchAsync(store, question, tools with { Rank = null, Elsewhere = null, Published = null, Sheets = [] }, ct).ConfigureAwait(false);
        var thing = TicketLibraryResolutionService.RelaisContentWords(TicketLibraryStore.RelaisCorrected(question.Message, await store.RelaisMeantAsync(question.Message, ct).ConfigureAwait(false)));
        // A title that says no more than the message is no choice.
        var known = found.Remedies.Where(remedy => TicketLibraryResolutionService.RelaisContentWords(remedy.Case.Title + "\n" + remedy.Case.Problem).Intersect(thing).Any() && !RelaisMessage.OnlyNames(remedy.Case.Title))
            .OrderByDescending(remedy => remedy.Times).DistinctBy(remedy => WordRoots.Plain(remedy.Case.Title)).Take(Listed).ToList();
        if (known.Count < 2) return null;
        var answer = new RelaisLocalAnswer("describe", "Un seul mot ne suffit pas pour trouver le bon remède : dites ce qui se passe, ou choisissez un problème déjà réglé.\n" + List(known.Select(remedy => RelaisVectors.Flat(remedy.Case.Title))), [])
        {
            Similar = known.Select(remedy => Mention(remedy.Case)).ToList(), SimilarCount = known.Count, Examined = found.Opened, StopReason = "Description du problème demandée.",
            Steps = [new($"Recherche : {Count(found.Opened, "ticket résolu lu", "tickets résolus lus")}, {Count(known.Count, "problème listé", "problèmes listés")}.")]
        };
        tools.Note?.Invoke("ecran", () => new { mode = answer.Mode, etat = AnswerView.Choice, remedes = Shown(answer) });
        return new(answer, new(AnswerView.Choice) { Others = known.Select(ViewSource.Of).ToList(), Ongoing = found.Ongoing.Select(ViewOpen.Of).ToList(), Shared = ViewShared.Of(found.Shared), Work = new(found.Opened, 0, found.Remedies.Count) }, found);
    }

    /// <summary>What is written here of a name that nothing general explains: a note, an article, then the tickets that say it, each to be read. When there is
    /// nothing, it is said: a model that was never told what this name is would make it up.</summary>
    internal static async Task<RelaisLocalAnswer> NamedAsync(TicketLibraryStore store, LibraryQuestion question, AssistantTools tools, CancellationToken ct)
    {
        tools.Progress?.Invoke(new(InquiryStep.Search, $"Je cherche ce qui est écrit ici sur « {question.Message} »"));
        var found = await LibraryInquiry.SearchAsync(store, question, tools, ct).ConfigureAwait(false);
        var meant = TicketLibraryStore.RelaisCorrected(question.Message, await store.RelaisMeantAsync(question.Message, ct).ConfigureAwait(false));
        var context = RemedyContext.For(question);
        var (name, guides, cases) = (question.Message, new List<Guide>(), new List<KnownRemedy>());
        foreach (var said in new[] { question.Message, meant }.Distinct(StringComparer.Ordinal))
        {
            guides = question.Notes.Where(context.Fits).Concat(found.Guides).Where(guide => Notions.Named(guide.Title + "\n" + guide.Answer, said)).DistinctBy(guide => guide.Key).Take(Composed).ToList();
            cases = found.Remedies.Where(remedy => Notions.Named(remedy.Case.Title + "\n" + remedy.Case.Problem + "\n" + remedy.Case.Remedy, said)).DistinctBy(remedy => WordRoots.Plain(remedy.Case.Title)).Take(Listed).ToList();
            if (guides.Count + cases.Count == 0) continue;
            name = said;
            break;
        }
        var (state, text) = guides.Count > 0 ? (AnswerView.Help, $"Voici ce qui est écrit ici sur « {name} ».") : cases.Count > 0 ? (AnswerView.Choice, $"Je ne connais pas « {name} ». Ces tickets en parlent.") : (AnswerView.Nothing, $"Je ne connais pas « {name} », et rien ici n’en parle.");
        var lines = guides.Select(guide => guide.Note ? Start(RelaisVectors.Flat(guide.Answer)) : guide.Title + " : " + Start(RelaisVectors.Flat(guide.Answer))).Concat(cases.Select(remedy => $"{RelaisVectors.Flat(remedy.Case.Title)} (ticket {remedy.Case.Id})")).ToList();
        var answer = new RelaisLocalAnswer("chat", lines.Count == 0 ? text : text + "\n" + List(lines), [])
        {
            Talk = InquiryStep.Text, Mark = "Une explication générale pourrait être fausse : ce nom est peut-être propre à votre service.", Similar = cases.Select(remedy => Mention(remedy.Case)).ToList(), SimilarCount = cases.Count, Examined = found.Opened,
            Notice = found.Unreachable ? "GLPI n’a pas pu être lu : seuls les tickets copiés sur ce poste ont été cherchés." : "", StopReason = "Nom cherché dans ce qui est écrit ici.",
            Steps = [new($"Recherche de « {name} » : {Count(found.Opened, "ticket résolu lu", "tickets résolus lus")}, {Count(cases.Count, "ticket le nomme", "tickets le nomment")}.")],
            View = new AnswerView(state) { Named = name, Others = [.. guides.Select(ViewSource.Of), .. cases.Select(ViewSource.Of)], Work = new(found.Opened, found.Live, found.Remedies.Count) { Unreachable = found.Unreachable } }
        };
        tools.Note?.Invoke("ecran", () => new { mode = answer.Mode, etat = state, remedes = Shown(answer) });
        return answer;
    }

    /// <summary>The tickets in the order in which the page shows their remedies: those of the answer, then the others.</summary>
    private static List<string> Shown(RelaisLocalAnswer answer) =>
        [.. answer.Points.SelectMany(point => point.Also.Prepend(point.SourceKey)).Concat(answer.Similar.Select(item => item.Key)).Distinct(StringComparer.Ordinal).Select(key => key[(key.LastIndexOf(':') + 1)..])];

    /// <summary>What the tickets already say, before a word is written.</summary>
    private static void Preview(LibraryQuestion question, CaseFile file, Attempts attempts, AssistantTools tools)
    {
        var open = file.Pieces.Where(piece => piece.Remedy is not null && !attempts.Covers(piece.Answer)).ToList();
        if (open.Count == 0) return;
        var sure = open.Where(piece => piece.Remedy!.Score >= Sure || Praised(question, piece)).ToList();
        var parts = sure.Count > 0 ? new AnswerParts(AnswerView.Settled, "Déjà réglé ainsi, en attendant la réponse :", Told(sure.Take(Composed), attempts))
            : new(AnswerView.Close, "Cas proches, à comparer avec le vôtre, en attendant la réponse :", Told(open.Take(Composed), attempts));
        parts = Learned(question, parts);
        tools.Early?.Invoke(Text(parts));
        tools.Drawn?.Invoke(AnswerView.Of(parts, draft: true));
    }

    private static async Task<AnswerCheck> WriteAsync(CaseFile file, LibraryQuestion question, Attempts attempts, bool tried, AssistantTools tools, CancellationToken ct)
    {
        var cut = false;
        var instructions = AssistantPrompts.Of(question.Access, tools.Service, file.Pieces.Count) with { Thought = question.PublishedOnly ? null : tools.Thought, Cut = () => cut = true };
        // What the person said proves a line. What was answered to them does not: a sentence would then stand on itself, under any case.
        var said = Described(question);
        var coming = new AnswerCheck(file, said, question.Access, attempts, question.Typed, question.Asked);
        void Show(string text)
        {
            if (!coming.Read(text)) return;
            var parts = Warned(question, Learned(question, Written(question, coming, file, LeftOut(question, coming, file, attempts, over: false), attempts, tried)));
            tools.Written?.Invoke(Text(parts));
            tools.Drawn?.Invoke(AnswerView.Of(parts, draft: true));
        }
        var text = await tools.Write!(instructions, file.Text(question), ct, tools.Written is null && tools.Drawn is null ? null : Show).ConfigureAwait(false);
        // A model that hands back nothing did not judge that nothing fits: it failed, and the tickets speak for themselves.
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("Le modèle n’a rien écrit.");
        // What is kept is judged on the whole text, whatever came piece by piece.
        var read = new AnswerCheck(file, said, question.Access, attempts, question.Typed, question.Asked);
        read.Read(text, over: true, cut);
        tools.Note?.Invoke("controle", () => new
        {
            coupee = cut, pieces = file.Pieces.Select(piece => new { lettre = piece.Letter.ToString(), cle = piece.Key }), utiles = string.Join(", ", read.Useful),
            gardees = read.Lines.Select(line => new { genre = line.Kind.ToString(), texte = line.Text, lettres = string.Join(", ", line.Letters) }), retirees = read.Refused.Select(item => new { texte = item.Text, raison = item.Reason })
        });
        return read;
    }

    /// <summary>What is answered: what the model wrote and its cases prove, else what the tickets say, else what to check and what to tell.</summary>
    private static AnswerParts Compose(LibraryQuestion question, Findings found, CaseFile file, AnswerCheck? read, int near, Attempts attempts, bool tried)
    {
        if (read is not null && read.Lines.Any(line => line.Kind == LineKind.Remedy)) return Written(question, read, file, LeftOut(question, read, file, attempts, over: true), attempts, tried);
        // The model named cases and nothing it wrote of them held, or there is no model: the tickets speak for themselves.
        var open = file.Pieces.Where(piece => Remaining(piece, attempts)).ToList();
        // A note of the service takes the place of no case.
        var chosen = read is null ? open.Take(Composed + open.Count(piece => piece.Guide is { Note: true })).ToList()
            : open.Where(piece => Praised(question, piece) || read.Useful.Contains(piece.Letter)).OrderByDescending(piece => Praised(question, piece)).ThenBy(piece => read.Useful.ToList().IndexOf(piece.Letter)).ToList();
        // It kept none where the reranker is sure of one: the case is shown for what it is, the closest.
        var closest = chosen.Count == 0 ? open.FirstOrDefault(piece => piece.Remedy?.Score >= Sure) : null;
        if (closest is not null) chosen = [closest];
        if (chosen.Count > 0)
        {
            var (state, heading) = chosen.All(piece => piece.Guide is { Note: true }) ? (AnswerView.Help, Noted) : chosen.All(piece => piece.Guide is not null) ? tried && !question.PublishedOnly ? (AnswerView.Tried, Missing(question, tried) + " Ce que dit l’aide sur ce sujet :") : (AnswerView.Help, "Ce que dit l’aide sur ce sujet :")
                : closest is not null ? (AnswerView.Close, "Le cas le plus proche déjà réglé, à comparer avec le vôtre :")
                // Close by their words is all that is known of cases that no engine has read.
                : read is null && !found.Judged ? (AnswerView.Close, chosen.Count > 1 ? "Cas proches, à comparer avec le vôtre :" : "Cas proche, à comparer avec le vôtre :")
                : (chosen.Any(piece => piece.Remedy?.Score >= Sure) ? AnswerView.Settled : AnswerView.Close, chosen.Count > 1 ? "Ce qui a réglé les cas les plus proches :" : "Ce qui a réglé le cas le plus proche :");
            return new(state, heading, Told(SheetsLast(chosen, piece => piece.ToldBy(question.Failed) ? null : piece.Remedy?.Score, piece => piece.Guide is { Sheet: true }), attempts));
        }
        return new(tried ? AnswerView.Tried : AnswerView.Nothing, Missing(question, tried) + (near switch { 0 => "", 1 => " Le plus proche est listé dessous.", _ => " Les plus proches sont listés dessous." }), [])
        {
            Advice = read?.Lines.Where(line => line.Kind == LineKind.Advice).Select(line => line.Text).ToList() ?? [],
            Question = read is not null && Asked(read) is { Length: > 0 } asked ? asked : new AlreadySaid(Described(question), attempts, question.Asked).Missing()
        };
    }

    /// <summary>All that the person said of this problem.</summary>
    private static string Described(LibraryQuestion question) => question.Searched + "\n" + question.Message;

    private const string Noted = "Ce que le service a noté :";

    /// <summary>Why nothing is proposed from what was settled before: nobody told this problem, or what they told was tried here.</summary>
    private static string Missing(LibraryQuestion question, bool tried) => question.PublishedOnly ? tried ? "Ce que l’aide propose pour ce problème, vous l’avez déjà essayé." : "Je n’ai pas trouvé d’aide publiée pour ce problème."
        : tried ? "Ce qui avait réglé les cas proches, vous l’avez déjà essayé." : "Aucun ticket résolu ne décrit ce problème.";

    // A long step can cover most of a procedure's words and still leave a short final check.
    private static bool Remaining(CasePiece piece, Attempts attempts) => piece.Guide is { Sheet: true } sheet
        ? sheet.Steps.Any(step => !attempts.Covers(step)) : !attempts.Covers(piece.Answer);

    /// <summary>What a person noted here as the remedy of such a problem.</summary>
    private static bool Praised(LibraryQuestion question, CasePiece piece) => !question.PublishedOnly && piece.ToldBy(question.Worked);

    /// <summary>The cases that the model left out or wrote badly, and that the answer tells all the same: what worked here, which the model does not
    /// know, then what the reranker is sure of, once the model has written everything.</summary>
    private static List<CasePiece> LeftOut(LibraryQuestion question, AnswerCheck read, CaseFile file, Attempts attempts, bool over)
    {
        var told = read.Lines.SelectMany(line => line.Letters).ToHashSet();
        var missing = file.Pieces.Where(piece => !told.Contains(piece.Letter) && Remaining(piece, attempts)).ToList();
        var cases = missing.Where(piece => Praised(question, piece) || over && piece.Remedy?.Score >= Sure)
            .OrderByDescending(piece => Praised(question, piece)).ThenByDescending(piece => piece.Remedy?.Score).Take(Forgotten);
        // A checked line from another source must not hide a selected sheet whose paraphrase failed.
        // Only the original procedure can be shown, once the model has finished and the attempts have been checked.
        if (!over) return cases.ToList();
        var sheets = missing.Where(piece => piece.Guide is { Sheet: true } && read.Useful.Contains(piece.Letter)
            && read.Rejected(piece.Letter) && !piece.ToldBy(question.Failed));
        return cases.Union(sheets).ToList();
    }

    /// <summary>What the model wrote. A case that it left out is told as its ticket tells it: at its rank when the model had named it useful, at the end
    /// otherwise.</summary>
    private static AnswerParts Written(LibraryQuestion question, AnswerCheck read, CaseFile file, IReadOnlyList<CasePiece> forgotten, Attempts attempts, bool tried)
    {
        var gestures = new List<Gesture>();
        foreach (var line in read.Lines.Where(line => line.Kind == LineKind.Remedy))
        {
            var from = line.Letters.Select(letter => file[letter]!).ToList();
            // The model says that a sheet fits. It does not tell it again in its own way: a small model leaves out the first step, or lends the sheet what
            // the message said.
            if (from.All(piece => piece.Guide is { Sheet: true })) { gestures.AddRange(Told(from.Where(piece => !gestures.Any(gesture => gesture.From.Contains(piece))), attempts)); continue; }
            // The lines that follow one another on the same case are the steps of one remedy.
            if (gestures.Count > 0 && gestures[^1].From.SequenceEqual(from)) gestures[^1] = gestures[^1] with { Steps = [.. gestures[^1].Steps, line.Text] };
            else gestures.Add(new(from, [gestures.Count == 0 ? Alone(line.Text) : line.Text], true));
        }
        foreach (var gesture in Told(forgotten, attempts))
        {
            var before = read.Useful.Contains(gesture.From[0].Letter) ? gestures.FindIndex(other => other.Score < gesture.Score) : -1;
            gestures.Insert(before < 0 ? gestures.Count : before, gesture);
        }
        gestures = SheetsLast(gestures, gesture => gesture.From.Where(piece => !piece.ToldBy(question.Failed)).Max(piece => piece.Remedy?.Score), gesture => gesture.From.All(piece => piece.Guide is { Sheet: true }));
        if (gestures is [{ Written: true } first, ..]) gestures[0] = first with { Steps = [Alone(first.Steps[0]), .. first.Steps.Skip(1)] };
        var pieces = gestures.SelectMany(gesture => gesture.From).ToList();
        var several = gestures.Count > 1;
        // « Déjà réglé » is said of a case that the reranker recognized, or that nothing has judged. Of the others, only that they are close.
        var (state, heading) = gestures.Count == 0 ? (AnswerView.Nothing, "")
            : question.PublishedOnly ? (AnswerView.Help, several ? "Ce que vous pouvez essayer, dans l’ordre :" : "")
            : pieces.All(piece => piece.Guide is { Note: true }) ? (AnswerView.Help, Noted)
            : pieces.All(piece => piece.Guide is not null) ? (tried ? AnswerView.Tried : AnswerView.Help, Missing(question, tried) + (pieces.Any(piece => piece.Guide!.Url.Length > 0) ? " Ce que dit la base de connaissances :" : " Ce que dit l’aide générale :"))
            : !pieces.Any(piece => piece.Remedy is { Score: null or >= Sure }) ? (AnswerView.Close, several ? "Pistes tirées de cas proches, à comparer avec le vôtre :" : "Piste tirée d’un cas proche, à comparer avec le vôtre :")
            : (AnswerView.Settled, several ? "Déjà réglé de plusieurs façons, de la plus probable à la moins probable :" : "");
        return new(state, heading, gestures) { Question = Asked(read) };
    }

    /// <summary>« Déjà réglé » is said of a case: a general sheet comes after the last one that the reranker is sure of, unless it did not help here. The
    /// others keep their order.</summary>
    private static List<T> SheetsLast<T>(List<T> told, Func<T, float?> score, Func<T, bool> sheet)
    {
        var known = told.FindLastIndex(item => score(item) >= Sure) + 1;
        return [.. told.Take(known).OrderBy(sheet), .. told.Skip(known)];
    }

    /// <summary>The same answer, in the order of what was noted here for such a question, which the model does not know: what worked comes first, what
    /// did not help comes last. What a requester is told is to be done in order.</summary>
    private static AnswerParts Learned(LibraryQuestion question, AnswerParts parts)
    {
        if (question.PublishedOnly || question.Worked.Count + question.Failed.Count == 0) return parts;
        string Past(Gesture gesture) => gesture.From.Any(piece => piece.ToldBy(question.Worked)) ? ViewGesture.Worked : gesture.From.All(piece => piece.ToldBy(question.Failed)) ? ViewGesture.Failed : "";
        var gestures = parts.Gestures.Select(gesture => gesture with { Past = Past(gesture) }).OrderBy(gesture => gesture.Past switch { ViewGesture.Worked => 0, ViewGesture.Failed => 2, _ => 1 }).ToList();
        if (gestures is [{ Written: true } first, ..]) gestures[0] = first with { Steps = [Alone(first.Steps[0]), .. first.Steps.Skip(1)] };
        return parts with { Gestures = gestures };
    }

    /// <summary>Each piece in its own words: those of its ticket, or the steps of a sheet, without what the person already tried.</summary>
    private static List<Gesture> Told(IEnumerable<CasePiece> pieces, Attempts attempts) =>
        pieces.Select(piece => new Gesture([piece], piece.Guide is { Sheet: true } sheet ? Left(sheet.Steps, attempts) : [Start(piece.Answer)], false)).ToList();
    private static IReadOnlyList<string> Left(IReadOnlyList<string> steps, Attempts attempts) => steps.Where(step => !attempts.Covers(step)).ToList() is { Count: > 0 } left ? left : steps;
    private static string Asked(AnswerCheck read) => read.Lines.FirstOrDefault(line => line.Kind == LineKind.Question)?.Text ?? "";

    /// <summary>The same answer, with what a technician must know before doing what it says.</summary>
    private static AnswerParts Warned(LibraryQuestion question, AnswerParts parts) => question.PublishedOnly ? parts
        : parts with { Cautions = Safeguards.Cautions(question.Message, string.Join('\n', parts.Gestures.SelectMany(gesture => gesture.Steps).Concat(parts.Advice))) };

    /// <summary>The parts as one text, each gesture followed by the numbers of its sources.</summary>
    private static string Text(AnswerParts parts)
    {
        var cited = parts.Cited;
        string Marks(Gesture gesture) => string.Concat(gesture.From.Select(piece => " [" + (cited.IndexOf(piece) + 1).ToString(CultureInfo.InvariantCulture) + "]"));
        static string Past(Gesture gesture) => gesture.Past switch { ViewGesture.Worked => " (« A réglé » déjà noté ici)", ViewGesture.Failed => " (« Sans effet » déjà noté ici)", _ => "" };
        string Line(Gesture gesture) => (gesture.Written ? string.Join(' ', gesture.Steps) : Quote(gesture)) + Past(gesture) + Marks(gesture);
        var gestures = parts.Gestures is [var only] && (only.Written || only.Steps.Count > 1)
            ? (only.Written ? "" : Named(only) + "\n") + (only.Steps.Count == 1 ? only.Steps[0] : List(only.Steps)) + Past(only) + Marks(only) : List(parts.Gestures.Select(Line));
        return string.Join("\n\n", new[]
        {
            string.Join('\n', new[] { parts.Heading, gestures }.Where(part => part.Length > 0)),
            parts.Advice.Count == 0 ? "" : (parts.Advice.Count > 1 ? "À vérifier, du plus rapide au plus long :\n" : "À vérifier :\n") + List(parts.Advice),
            parts.Cautions.Count == 0 ? "" : "**Avant d’agir** : " + string.Join(' ', parts.Cautions), parts.Question
        }.Where(part => part.Length > 0));
    }

    private static string Named(Gesture gesture) => "« " + RelaisVectors.Flat(gesture.From[0].Remedy?.Case.Title ?? gesture.From[0].Guide!.Title) + " » :";
    private static string Quote(Gesture gesture) =>
        Named(gesture) + " " + RelaisVectors.Flat(string.Join(' ', gesture.Steps)) + (gesture.From[0].Remedy is { Times: > 1 and var times } ? " (" + times.ToString(French) + " tickets)" : "");

    private static (List<RelaisSolutionSource> Sources, List<RelaisLocalPoint> Points) Sourced(IReadOnlyList<CasePiece> pieces)
    {
        var sources = new List<RelaisSolutionSource>();
        var points = new List<RelaisLocalPoint>();
        foreach (var piece in pieces)
        {
            if (piece.Guide is { } guide) { points.Add(new(guide.Key, "", []) { Sheet = new(guide.Title, guide.Answer) { Url = guide.Url } }); continue; }
            var also = piece.Remedy!.Also.Take(4).ToList();
            sources.AddRange(also.Prepend(piece.Remedy.Case).Select(item => Source(item, points.Count)));
            points.Add(new(piece.Remedy.Case.Key, "", also.Select(item => item.Key).ToList()));
        }
        return (sources, points);
    }

    private static RelaisSolutionSource Source(SolvedCase item, int group) => new(item.Key, item.Document.Seed.Ticket, item.Title, item.Section, item.Document.ReadAt ?? item.Document.Seed.ObservedAt,
        item.Citation?.ChunkKey ?? "", item.Document.ContentHash, RelaisVectors.Cut(item.Remedy, BrowserService.RelaisEvidenceCharacters)) { SolvedAt = item.Date, Group = group };

    private static RelaisTicketMention Mention(SolvedCase item) => new(item.Key, item.Document.Seed.Ticket, item.Title, item.Date)
        { Passages = [new(item.Section == "Solution" ? "Rubrique Solution" : item.Section, RelaisVectors.Cut(item.Remedy, Quoted))] };

    /// <summary>What was done to answer: what was read, what was set aside and why, what was taken out of the text of the model.</summary>
    private static ViewWork Work(Findings found, CaseFile file, AnswerCheck? read, string unwritten, Attempts attempts)
    {
        static IEnumerable<ViewAside> Aside(IEnumerable<KnownRemedy> remedies, string reason) => remedies.SelectMany(remedy => remedy.Also.Prepend(remedy.Case)).Select(item => new ViewAside(item.Id, item.Title, item.Document.Seed.Ticket.Url, reason));
        var near = found.Near;
        return new(found.Opened, found.Live, found.Remedies.Count)
        {
            Model = read is not null ? ViewWork.Wrote : unwritten, Unreachable = found.Unreachable, Ordered = file.Ordered,
            Aside = [.. Aside(found.Dropped.Concat(near.Where(remedy => attempts.Covers(remedy.Case.Remedy))), ViewAside.Tried), .. Aside(found.Remedies.Where(remedy => !near.Contains(remedy) && remedy != found.Closest), ViewAside.Far),
                .. found.Silent.Select(item => new ViewAside(item.Ticket.Id, item.Title, item.Ticket.Url, ViewAside.Silent))],
            Removed = read?.Refused.Select(item => new ViewRemoved(item.Text, item.Reason)).ToList() ?? [], Cut = read is { Cut: true }
        };
    }

    private static string Alone(string line) => Following.Match(line) is { Success: true } match && match.Length < line.Length ? char.ToUpper(line[match.Length], French) + line[(match.Length + 1)..] : line;
    private static string List(IEnumerable<string> items) => string.Join('\n', items.Select((item, index) => (index + 1).ToString(CultureInfo.InvariantCulture) + ". " + item));
    private static string Start(string text) => text.Length <= Quoted ? text : RelaisVectors.Cut(text, Quoted).TrimEnd() + "…";
    private static string Count(int count, string one, string many) => count.ToString(French) + " " + (count > 1 ? many : one);
}
