using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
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
    private const int Quoted = 600, Listed = 5, ComposedRemedies = 3, Forgotten = 2;
    // What follows another line, once it is alone or first.
    private static readonly Regex Following = new(@"^(?:(?:si|quand) (?:cela|ça|rien|le problème|la panne|l['’]erreur|le défaut)\b[^,]{0,60},|sinon,?|ensuite,?|puis,?|enfin,?|de plus,?|aussi,?|également,?|en dernier recours,?)\s+",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    internal static async Task<AssistantReply> AskAsync(TicketLibraryStore store, LibraryQuestion question, AssistantTools tools, string reasoning, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var alert = Safeguards.Alert(question.Message, question.Access);
        // A person who may have given a password away needs one instruction at once, in words that somebody chose, not in those of a model.
        if (alert.Length > 0 && question.PublishedOnly)
            return new(new("advice", alert, []) { Mark = "Consigne de sécurité du service informatique.", StopReason = "Alerte de sécurité." }, Findings.None);

        tools.Progress?.Invoke("Je cherche dans les tickets résolus");
        var found = await LibraryInquiry.SearchAsync(store, question, tools, ct).ConfigureAwait(false);
        var attempts = new Attempts(question.Searched);
        var near = found.Near.Where(remedy => !attempts.Covers(remedy.Case.Remedy)).ToList();
        var sure = near.Where(remedy => remedy.Score >= Sure).ToList();
        if (near.Count > 0)
            tools.Early?.Invoke((sure.Count > 0 ? "Déjà réglé ainsi, en attendant la réponse :\n" : "Cas proches, à comparer avec le vôtre, en attendant la réponse :\n") + List((sure.Count > 0 ? sure : near).Take(ComposedRemedies).Select(remedy => One(remedy, question.PublishedOnly))));

        var file = CaseFile.Of(found, CaseFile.Room(reasoning), question.PublishedOnly);
        AnswerCheck? read = null;
        var failed = false;
        if (tools.Write is not null)
        {
            tools.Progress?.Invoke(file.Pieces.Count == 0 ? "Je rédige" : "Je rédige à partir de " + Count(file.Pieces.Count, "cas proche", "cas proches"));
            try { read = await WriteAsync(file, question, attempts, tools, ct).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException or Win32Exception or TimeoutException)
            {
                ct.ThrowIfCancellationRequested();
                failed = true;
                tools.Note?.Invoke("echec", () => new { ou = "redaction", erreur = error.GetType().Name });
            }
        }
        var answer = Compose(question, found, file, read, near, attempts);
        var steps = new List<RelaisLocalStep> { new($"Recherche : {Count(found.Opened, "ticket résolu lu", "tickets résolus lus")}{(found.Live > 0 ? ", dont " + found.Live.ToString(French) + " dans GLPI à l’instant" : "")}, {Count(found.Remedies.Count, "remède distinct", "remèdes distincts")}.") };
        if (read is not null)
            steps.Add(new("Rédaction : " + Count(read.Lines.Count, "ligne gardée", "lignes gardées") + (read.Refused.Count == 0 ? "." : ", " + Count(read.Refused.Count, "passage retiré", "passages retirés") + " après contrôle.")));
        else if (failed) steps.Add(new("Le modèle n’a pas pu rédiger : les remèdes sont montrés tels que les tickets les racontent."));
        var notices = new[]
        {
            alert, found.Unreachable ? "GLPI n’a pas pu être lu : cette réponse vient de la copie de ce poste." : "",
            file.Ordered ? "Un ticket contenait une phrase adressée à l’assistant : elle n’a pas été suivie." : ""
        };
        tools.Note?.Invoke("ecran", () => new { mode = answer.Mode, remedes = Shown(answer) });
        return new(answer with
        {
            Notice = string.Join('\n', notices.Where(notice => notice.Length > 0)), Steps = steps, Examined = found.Opened,
            StopReason = answer.Points.Count > 0 ? "Réponse appuyée sur " + Count(answer.Points.Count, "source.", "sources.") : "Aucun cas résolu retenu."
        }, found);
    }

    /// <summary>The tickets in the order in which the page shows their remedies: those of the answer, then the others.</summary>
    private static List<string> Shown(RelaisLocalAnswer answer) =>
        [.. answer.Points.SelectMany(point => point.Also.Prepend(point.SourceKey)).Concat(answer.Similar.Select(item => item.Key)).Distinct(StringComparer.Ordinal).Select(key => key[(key.LastIndexOf(':') + 1)..])];

    private static async Task<AnswerCheck> WriteAsync(CaseFile file, LibraryQuestion question, Attempts attempts, AssistantTools tools, CancellationToken ct)
    {
        var instructions = AssistantPrompts.Of(question.Access, tools.Service, file.Pieces.Count);
        var said = string.Join('\n', new[] { question.Before, question.Answered, question.Message }.Where(part => part.Length > 0));
        var coming = new AnswerCheck(file, said, question.Access, attempts);
        void Show(string text) { if (coming.Read(text)) tools.Written?.Invoke(Text(Ways(coming, file, [], question.PublishedOnly), file, Asked(coming), question.PublishedOnly)); }
        var text = await tools.Write!(instructions, file.Text(question), ct, tools.Written is null ? null : Show).ConfigureAwait(false);
        // What is kept is judged on the whole text, whatever came piece by piece.
        var read = new AnswerCheck(file, said, question.Access, attempts);
        read.Read(text, over: true);
        tools.Note?.Invoke("controle", () => new
        {
            pieces = file.Pieces.Select(piece => new { lettre = piece.Letter.ToString(), cle = piece.Key }), utiles = string.Join(", ", read.Useful),
            gardees = read.Lines.Select(line => new { genre = line.Kind.ToString(), texte = line.Text, lettres = string.Join(", ", line.Letters) }), retirees = read.Refused.Select(item => new { texte = item.Text, raison = item.Reason })
        });
        return read;
    }

    private static RelaisLocalAnswer Compose(LibraryQuestion question, Findings found, CaseFile file, AnswerCheck? read, List<KnownRemedy> near, Attempts attempts)
    {
        if (read is not null && read.Lines.Any(line => line.Kind == LineKind.Remedy))
        {
            var told = read.Lines.SelectMany(line => line.Letters).ToHashSet();
            var forgotten = file.Pieces.Where(piece => piece.Remedy?.Score >= Sure && !told.Contains(piece.Letter) && !attempts.Covers(piece.Answer)).OrderByDescending(piece => piece.Remedy!.Score).Take(Forgotten).ToList();
            var ways = Ways(read, file, forgotten, question.PublishedOnly);
            return Sourced(Text(ways, file, Asked(read), question.PublishedOnly), Cited(ways).Select(letter => file[letter]!).ToList());
        }
        // The model named cases and nothing it wrote of them held, or there is no model: the tickets speak for themselves.
        var open = file.Pieces.Where(piece => !attempts.Covers(piece.Answer)).ToList();
        var chosen = open.Where(piece => read?.Useful.Contains(piece.Letter) == true).OrderBy(piece => read!.Useful.ToList().IndexOf(piece.Letter)).ToList();
        if (chosen.Count == 0 && read is null)
            chosen = open.Where(piece => piece.Remedy is null || near.Any(remedy => remedy.Case.Key == piece.Key)).Take(ComposedRemedies).ToList();
        // It kept none where the reranker is sure of one: the case is shown for what it is, the closest.
        var closest = chosen.Count == 0 && open.FirstOrDefault(piece => piece.Remedy?.Score >= Sure) is { } sure ? sure : null;
        if (closest is not null) chosen = [closest];
        if (chosen.Count > 0)
        {
            // Close by their words is all that is known of cases that no engine has read.
            var heading = chosen.All(piece => piece.Guide is not null) ? "Ce que dit l’aide sur ce sujet :" : closest is not null ? "Le cas le plus proche déjà réglé, à comparer avec le vôtre :"
                : read is null && !found.Judged ? chosen.Count > 1 ? "Cas proches, à comparer avec le vôtre :" : "Cas proche, à comparer avec le vôtre :"
                : chosen.Count > 1 ? "Ce qui a réglé les cas les plus proches :" : "Ce qui a réglé le cas le plus proche :";
            return Sourced(heading + "\n" + Quote(chosen, question.PublishedOnly), chosen);
        }
        var advice = read?.Lines.Where(line => line.Kind == LineKind.Advice).Select(line => line.Text).ToList() ?? [];
        var asked = read is null ? "" : Asked(read);
        var known = found.Near.Any(remedy => attempts.Covers(remedy.Case.Remedy));
        var text = new StringBuilder(known ? "Ce qui avait réglé les cas proches, vous l’avez déjà essayé." : question.PublishedOnly ? "Je n’ai pas trouvé d’aide publiée pour ce problème." : "Aucun ticket résolu ne décrit ce problème.");
        if (near.Count > 0 && !question.PublishedOnly) text.Append(" Les plus proches sont listés dessous.");
        if (advice.Count > 0) text.Append("\n\nÀ vérifier").Append(advice.Count > 1 ? ", du plus rapide au plus long :\n" : " :\n").Append(List(advice));
        text.Append(Cautions(string.Join('\n', advice)));
        text.Append("\n\n").Append(asked.Length > 0 ? asked : "Quel est le message exact affiché, et depuis quand ?");
        return new("advice", text.ToString(), []) { Mark = advice.Count > 0 ? "Conseil général du modèle, à vérifier : aucun ticket ne le confirme." : "", Similar = Others(null), SimilarCount = Others(null).Count };

        string Cautions(string gestures) => question.PublishedOnly || Safeguards.Cautions(question.Message, gestures) is not { Count: > 0 } said ? "" : "\n\n**Avant d’agir** : " + string.Join(' ', said);

        RelaisLocalAnswer Sourced(string message, IReadOnlyList<CasePiece> pieces)
        {
            var sources = new List<RelaisSolutionSource>();
            var points = new List<RelaisLocalPoint>();
            foreach (var piece in pieces)
            {
                if (piece.Guide is { } guide) { points.Add(new(guide.Key, "", []) { Sheet = new(guide.Title, guide.Answer) { Url = guide.Url } }); continue; }
                var remedy = piece.Remedy!;
                var also = question.PublishedOnly ? [] : remedy.Also.Take(4).ToList();
                sources.AddRange(also.Prepend(remedy.Case).Select(item => Source(item, points.Count, question.PublishedOnly)));
                points.Add(new(remedy.Case.Key, "", also.Select(item => item.Key).ToList()));
            }
            var others = Others(points.Select(point => point.SourceKey).ToHashSet(StringComparer.Ordinal));
            return new("written", message + Cautions(message), sources) { Points = points, Similar = others, SimilarCount = others.Count };
        }

        // The other remedies, each with what it says: a technician sees at a glance whether one of them fits better.
        List<RelaisTicketMention> Others(HashSet<string>? cited) => question.PublishedOnly ? []
            : near.Where(remedy => cited?.Contains(remedy.Case.Key) != true).Take(Listed).Select(remedy => Mention(remedy.Case)).ToList();
    }

    private static RelaisTicketMention Mention(SolvedCase item) => new(item.Key, item.Document.Seed.Ticket, item.Title, item.Date)
        { Passages = [new(item.Section == "Solution" ? "Rubrique Solution" : item.Section, RelaisVectors.Cut(item.Remedy, Quoted))] };

    private static RelaisSolutionSource Source(SolvedCase item, int group, bool publishedOnly) => new(item.Key, item.Document.Seed.Ticket, publishedOnly ? "Solution publiée" : item.Title,
        item.Section, item.Document.ReadAt ?? item.Document.Seed.ObservedAt, item.Citation?.ChunkKey ?? "", item.Document.ContentHash, RelaisVectors.Cut(item.Remedy, BrowserService.RelaisEvidenceCharacters)) { SolvedAt = item.Date, Group = group };

    /// <summary>One way to settle the problem, as it is shown: what the model wrote of it, or the words of its ticket.</summary>
    private sealed record Way(IReadOnlyList<char> Letters, IReadOnlyList<string> Steps, float Score);

    private static List<Way> Ways(AnswerCheck read, CaseFile file, IReadOnlyList<CasePiece> forgotten, bool publishedOnly)
    {
        var ways = new List<Way>();
        foreach (var line in read.Lines.Where(line => line.Kind == LineKind.Remedy))
            // The lines that follow one another on the same case are the steps of one remedy.
            if (ways.Count > 0 && ways[^1].Letters.SequenceEqual(line.Letters)) ways[^1] = ways[^1] with { Steps = [.. ways[^1].Steps, line.Text] };
            else ways.Add(new(line.Letters, [ways.Count == 0 ? Alone(line.Text) : line.Text], line.Letters.Max(letter => file[letter]!.Remedy?.Score ?? float.MinValue)));
        // A case that the reranker is sure of, and that the model left out or wrote badly, is told as its ticket tells it: at its rank when the
        // model had named it useful, at the end otherwise.
        foreach (var piece in forgotten)
        {
            var before = read.Useful.Contains(piece.Letter) ? ways.FindIndex(way => way.Score < piece.Remedy!.Score) : -1;
            ways.Insert(before < 0 ? ways.Count : before, new([piece.Letter], [One(piece.Remedy!, publishedOnly)], piece.Remedy!.Score!.Value));
        }
        return ways;
    }

    /// <summary>The letters cited, in the order in which the text cites them: the first is source 1.</summary>
    private static List<char> Cited(IReadOnlyList<Way> ways) => ways.SelectMany(way => way.Letters).Distinct().ToList();
    private static string Asked(AnswerCheck read) => read.Lines.FirstOrDefault(line => line.Kind == LineKind.Question)?.Text ?? "";

    private static string Text(IReadOnlyList<Way> ways, CaseFile file, string asked, bool publishedOnly)
    {
        var letters = Cited(ways);
        string Marks(Way way) => string.Concat(way.Letters.Select(letter => " [" + (letters.IndexOf(letter) + 1).ToString(CultureInfo.InvariantCulture) + "]"));
        var remedies = letters.Select(letter => file[letter]!.Remedy).OfType<KnownRemedy>().ToList();
        // « Déjà réglé » is said of a case that the reranker recognized, or that nothing has judged. Of the others, only that they are close.
        var heading = ways.Count == 0 ? "" : publishedOnly ? ways.Count > 1 ? "Ce que vous pouvez essayer, dans l’ordre :" : ""
            : remedies.Count == 0 ? "Aucun ticket résolu ne décrit ce problème. Ce que dit l’aide générale :"
            : !remedies.Any(remedy => remedy.Score is null or >= Sure) ? ways.Count > 1 ? "Pistes tirées de cas proches, à comparer avec le vôtre :" : "Piste tirée d’un cas proche, à comparer avec le vôtre :"
            : ways.Count > 1 ? "Déjà réglé de plusieurs façons, de la plus probable à la moins probable :" : "";
        var text = new StringBuilder(heading).Append(heading.Length > 0 ? "\n" : "");
        if (ways.Count == 1) text.Append(ways[0].Steps.Count == 1 ? ways[0].Steps[0] : List(ways[0].Steps)).Append(Marks(ways[0]));
        else if (ways.Count > 1) text.Append(List(ways.Select(way => string.Join(' ', way.Steps) + Marks(way))));
        return text.Append(text.Length > 0 && asked.Length > 0 ? "\n\n" : "").Append(asked).ToString();
    }

    private static string Alone(string line) => Following.Match(line) is { Success: true } match && match.Length < line.Length ? char.ToUpper(line[match.Length], French) + line[(match.Length + 1)..] : line;

    private static string List(IEnumerable<string> items) => string.Join('\n', items.Select((item, index) => (index + 1).ToString(CultureInfo.InvariantCulture) + ". " + item));

    // The remedies as their tickets tell them, numbered as their sources are.
    private static string Quote(IReadOnlyList<CasePiece> pieces, bool publishedOnly) => List(pieces.Select((piece, index) =>
        (piece.Remedy is { } remedy ? One(remedy, publishedOnly) : "« " + piece.Guide!.Title + " » : " + RelaisVectors.Flat(Start(piece.Answer))) + " [" + (index + 1).ToString(CultureInfo.InvariantCulture) + "]"));
    private static string One(KnownRemedy remedy, bool publishedOnly) => (publishedOnly ? "" : "« " + RelaisVectors.Flat(remedy.Case.Title) + " » : ") + RelaisVectors.Flat(Start(remedy.Case.Remedy))
        + (remedy.Times > 1 && !publishedOnly ? " (" + remedy.Times.ToString(French) + " tickets)" : "");
    private static string Start(string text) => text.Length <= Quoted ? text : RelaisVectors.Cut(text, Quoted).TrimEnd() + "…";

    private static string Count(int count, string one, string many) => count.ToString(French) + " " + (count > 1 ? many : one);
}
