using System.Globalization;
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
        tools.Progress?.Invoke("Je cherche dans les tickets résolus");
        var found = await LibraryInquiry.SearchAsync(store, question, tools, ct).ConfigureAwait(false);
        var near = found.Remedies.Where(remedy => remedy.Score is null or >= Close).ToList();
        if (near.Count > 0) tools.Early?.Invoke("Déjà réglé ainsi, en attendant la réponse :\n" + List(near.Take(ComposedRemedies).Select(remedy => One(remedy, question.PublishedOnly))));

        var file = CaseFile.Of(found, CaseFile.Room(reasoning), question.PublishedOnly);
        AnswerCheck? read = null;
        var failed = false;
        if (tools.Write is not null)
        {
            tools.Progress?.Invoke("Je rédige à partir de " + Count(file.Pieces.Count, "cas proche", "cas proches"));
            try { read = await WriteAsync(file, question, tools, ct).ConfigureAwait(false); }
            catch (Exception error) when (RelaisAnswer.Failed(error))
            {
                ct.ThrowIfCancellationRequested();
                failed = true;
                RelaisJournal.Note("echec", () => new { ou = "redaction", erreur = error.GetType().Name });
            }
        }
        var answer = Compose(question, found, file, read, near);
        var steps = new List<RelaisLocalStep> { new($"Recherche : {Count(found.Opened, "ticket résolu lu", "tickets résolus lus")}, {Count(found.Remedies.Count, "remède distinct", "remèdes distincts")}.") };
        if (read is not null)
            steps.Add(new("Rédaction : " + Count(read.Lines.Count, "ligne gardée", "lignes gardées") + (read.Refused.Count == 0 ? "." : ", " + Count(read.Refused.Count, "passage retiré", "passages retirés") + " faute de preuve dans les cas.")));
        else if (failed) steps.Add(new("Le modèle n’a pas pu rédiger : les remèdes sont montrés tels que les tickets les racontent."));
        RelaisJournal.Note("ecran", () => new { mode = answer.Mode, remedes = Shown(answer, found) });
        return new(answer with
        {
            Steps = steps, Examined = found.Opened, StopReason = answer.Sources.Count > 0 ? "Réponse appuyée sur " + Count(answer.Points.Count, "cas résolu.", "cas résolus.") : "Aucun cas résolu retenu.",
            Thread = RelaisThread.After(null, question.Message, question.Message, answer.Message, answer.Points.Select(point => point.SourceKey))
        }, found);
    }

    /// <summary>The tickets in the order in which the page shows their remedies: those of the answer, then the others.</summary>
    private static List<string> Shown(RelaisLocalAnswer answer, Findings found) =>
        [.. answer.Points.SelectMany(point => point.Also.Prepend(point.SourceKey)).Concat(answer.Similar.Select(item => item.Key)).Distinct(StringComparer.Ordinal).Select(key => key[(key.LastIndexOf(':') + 1)..])];

    private static async Task<AnswerCheck> WriteAsync(CaseFile file, LibraryQuestion question, AssistantTools tools, CancellationToken ct)
    {
        var instructions = AssistantPrompts.Of(question.PublishedOnly, file.Pieces.Count);
        var said = question.Context.Length > 0 ? question.Context + "\n" + question.Message : question.Message;
        var coming = new AnswerCheck(file, said, question.PublishedOnly);
        void Show(string text) { if (coming.Read(text)) tools.Written?.Invoke(Text(coming, Numbers(coming))); }
        var text = await tools.Write!(instructions, file.Text(question), ct, tools.Written is null ? null : Show).ConfigureAwait(false);
        // What is kept is judged on the whole text, whatever came piece by piece.
        var read = new AnswerCheck(file, said, question.PublishedOnly);
        read.Read(text, over: true);
        RelaisJournal.Note("controle", () => new
        {
            pieces = file.Pieces.Select(piece => new { lettre = piece.Letter.ToString(), cle = piece.Key }), utiles = string.Join(", ", read.Useful),
            gardees = read.Lines.Select(line => new { genre = line.Kind.ToString(), texte = line.Text, lettres = string.Join(", ", line.Letters) }), retirees = read.Refused.Select(item => new { texte = item.Text, raison = item.Reason })
        });
        return read;
    }

    private static RelaisLocalAnswer Compose(LibraryQuestion question, Findings found, CaseFile file, AnswerCheck? read, List<KnownRemedy> near)
    {
        if (read is not null && read.Lines.Any(line => line.Kind == LineKind.Remedy))
        {
            var numbers = Numbers(read);
            return Sourced(Text(read, numbers), numbers.Select(letter => file[letter]!).ToList());
        }
        // The model named cases and nothing it wrote of them held, or there is no model: the tickets speak for themselves.
        var chosen = (read?.Useful ?? []).Select(letter => file[letter]!).ToList();
        if (chosen.Count == 0 && read is null) chosen = file.Pieces.Where(piece => piece.Remedy is { } remedy ? near.Contains(remedy) : true).Take(ComposedRemedies).ToList();
        // It kept none where the reranker is sure of one: the case is shown for what it is, the closest.
        var closest = chosen.Count == 0 && file.Pieces.FirstOrDefault(piece => piece.Remedy?.Score >= Sure) is { } sure ? sure : null;
        if (closest is not null) chosen = [closest];
        if (chosen.Count > 0)
        {
            var heading = closest is not null ? "Le cas le plus proche déjà réglé, à comparer avec le vôtre :" : chosen.Count > 1 ? "Ce qui a réglé les cas les plus proches :" : "Ce qui a réglé le cas le plus proche :";
            return Sourced(heading + "\n" + Quote(chosen, question.PublishedOnly), chosen);
        }
        var advice = read?.Lines.Where(line => line.Kind == LineKind.Advice).Select(line => line.Text).ToList() ?? [];
        var asked = read?.Lines.FirstOrDefault(line => line.Kind == LineKind.Question)?.Text ?? "";
        var others = near.Count > 0 && !question.PublishedOnly ? " Les plus proches sont listés dessous." : "";
        var text = new StringBuilder("Aucun ticket résolu ne décrit ce problème." + others);
        if (advice.Count > 0) text.Append("\n\nÀ vérifier").Append(advice.Count > 1 ? ", du plus rapide au plus long :\n" : " :\n").Append(List(advice));
        text.Append("\n\n").Append(asked.Length > 0 ? asked : "Quel est le message exact affiché, et depuis quand ?");
        return new("advice", text.ToString(), []) { Mark = advice.Count > 0 ? "Conseil général du modèle, à vérifier : aucun ticket ne le confirme." : "", Similar = Others(null), SimilarCount = Others(null).Count };

        RelaisLocalAnswer Sourced(string message, IReadOnlyList<CasePiece> pieces)
        {
            var sources = new List<RelaisSolutionSource>();
            var points = new List<RelaisLocalPoint>();
            foreach (var piece in pieces)
            {
                if (piece.Sheet is { } sheet) { points.Add(new(sheet.Key, "", []) { Sheet = new(sheet.Title, sheet.Answer) }); continue; }
                var remedy = piece.Remedy!;
                var also = question.PublishedOnly ? [] : remedy.Also.Take(4).ToList();
                sources.AddRange(also.Prepend(remedy.Case).Select(item => Source(item, points.Count, question.PublishedOnly)));
                points.Add(new(remedy.Case.Key, "", also.Select(item => item.Key).ToList()));
            }
            var others = Others(points.Select(point => point.SourceKey).ToHashSet(StringComparer.Ordinal));
            return new("written", message, sources) { Points = points, Similar = others, SimilarCount = others.Count };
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
        (piece.Remedy is { } remedy ? One(remedy, publishedOnly) : "Fiche « " + piece.Sheet!.Title + " » : " + RelaisVectors.Flat(Start(piece.Answer))) + " [" + (index + 1).ToString(CultureInfo.InvariantCulture) + "]"));
    private static string One(KnownRemedy remedy, bool publishedOnly) => (publishedOnly ? "" : "« " + RelaisVectors.Flat(remedy.Case.Title) + " » : ") + RelaisVectors.Flat(Start(remedy.Case.Remedy))
        + (remedy.Times > 1 && !publishedOnly ? " (" + remedy.Times.ToString(French) + " tickets)" : "");
    private static string Start(string text) => text.Length <= Quoted ? text : RelaisVectors.Cut(text, Quoted).TrimEnd() + "…";

    private static string Count(int count, string one, string many) => count.ToString(French) + " " + (count > 1 ? many : one);
}
