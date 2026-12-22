using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>One question, from the search to the text shown: look for how it was settled before, show it at once, let the model write from it,
/// keep what the cases prove. Every road ends with something useful: what the model wrote, else the remedies as the tickets tell them, else
/// what to check and what to tell.</summary>
internal static class AssistantAnswer
{
    // Notes of the reranker. Above the first, a case speaks of this problem even where the model kept none. Below the second, a case is not
    // shown as close. On the invented library, questions without any precedent stay under the second.
    internal const float Sure = .7f, Close = -3.6f;
    private const int Quoted = 600, Listed = 5, ComposedRemedies = 3;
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
        var near = found.Remedies.Where(remedy => remedy.Score is null or >= Close).Where(remedy => !attempts.Covers(remedy.Case.Remedy)).ToList();
        if (near.Count > 0)
            tools.Early?.Invoke((found.Judged ? "Déjà réglé ainsi, en attendant la réponse :\n" : "Cas proches, à comparer avec le vôtre, en attendant la réponse :\n") + List(near.Take(ComposedRemedies).Select(remedy => One(remedy, question.PublishedOnly))));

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
        void Show(string text) { if (coming.Read(text)) tools.Written?.Invoke(Text(coming, Numbers(coming))); }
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
            var numbers = Numbers(read);
            return Sourced(Text(read, numbers), numbers.Select(letter => file[letter]!).ToList());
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
        var asked = read?.Lines.FirstOrDefault(line => line.Kind == LineKind.Question)?.Text ?? "";
        var known = found.Remedies.Any(remedy => remedy.Score is null or >= Close && attempts.Covers(remedy.Case.Remedy));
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

    /// <summary>The letters cited, in the order in which the text cites them: the first is source 1.</summary>
    private static List<char> Numbers(AnswerCheck read) => read.Lines.Where(line => line.Kind == LineKind.Remedy).SelectMany(line => line.Letters).Distinct().ToList();

    private static string Text(AnswerCheck read, List<char> numbers)
    {
        // The lines that follow one another on the same case are the steps of one remedy.
        var remedies = new List<(string Letters, List<string> Steps)>();
        foreach (var line in read.Lines.Where(line => line.Kind == LineKind.Remedy))
        {
            var letters = string.Concat(line.Letters.Select(letter => " [" + (numbers.IndexOf(letter) + 1).ToString(CultureInfo.InvariantCulture) + "]"));
            if (remedies.Count > 0 && remedies[^1].Letters == letters) remedies[^1].Steps.Add(line.Text); else remedies.Add((letters, [line.Text]));
        }
        var text = new StringBuilder();
        if (remedies.Count == 1) text.Append(remedies[0].Steps.Count == 1 ? remedies[0].Steps[0] : List(remedies[0].Steps)).Append(remedies[0].Letters);
        else if (remedies.Count > 1)
            text.Append("Déjà réglé de plusieurs façons, de la plus probable à la moins probable :\n").Append(List(remedies.Select(remedy => string.Join(' ', remedy.Steps) + remedy.Letters)));
        if (read.Lines.FirstOrDefault(line => line.Kind == LineKind.Question) is { } question) text.Append(text.Length > 0 ? "\n\n" : "").Append(question.Text);
        return text.ToString();
    }

    private static string List(IEnumerable<string> items) => string.Join('\n', items.Select((item, index) => (index + 1).ToString(CultureInfo.InvariantCulture) + ". " + item));

    // The remedies as their tickets tell them, numbered as their sources are.
    private static string Quote(IReadOnlyList<CasePiece> pieces, bool publishedOnly) => List(pieces.Select((piece, index) =>
        (piece.Remedy is { } remedy ? One(remedy, publishedOnly) : "« " + piece.Guide!.Title + " » : " + RelaisVectors.Flat(Start(piece.Answer))) + " [" + (index + 1).ToString(CultureInfo.InvariantCulture) + "]"));
    private static string One(KnownRemedy remedy, bool publishedOnly) => (publishedOnly ? "" : "« " + RelaisVectors.Flat(remedy.Case.Title) + " » : ") + RelaisVectors.Flat(Start(remedy.Case.Remedy))
        + (remedy.Times > 1 && !publishedOnly ? " (" + remedy.Times.ToString(French) + " tickets)" : "");
    private static string Start(string text) => text.Length <= Quoted ? text : RelaisVectors.Cut(text, Quoted).TrimEnd() + "…";

    private static string Count(int count, string one, string many) => count.ToString(French) + " " + (count > 1 ? many : one);
}
