using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

// Test bench of the assistant on the operator's own workstation. A question file is replayed through the live
// agent or over the kept tickets. Each answer is judged locally against the expectations written with the question.
// Two outputs are kept apart: a complete private journal that stays on the workstation, and a report
// meant to be handed over for analysis, which carries no text read from GLPI unless the operator asks.
internal sealed record RelaisBenchExpectation(IReadOnlyList<string> Tools, IReadOnlyDictionary<string, string> Filters,
    IReadOnlyList<string> AllWords, IReadOnlyList<string> AnyWords, IReadOnlyList<string> ForbiddenWords, IReadOnlyList<string> CitedTickets,
    int? MinSources, bool? VerifiedSolution, bool? Abstention, bool? ModelAnswer, double? MaxSeconds, bool ExactTicketCitations = false);

internal sealed record RelaisBenchQuestion(string Id, string Question, string Category, bool Confidential, bool SameConversation, RelaisBenchExpectation? Expected, string Direct = "facultative");

internal sealed record RelaisBenchStep(string Tool, long Milliseconds);
internal sealed record RelaisBenchPlan(string Origin, RelaisAgentMove Move);

internal sealed record RelaisBenchObservation(double Seconds, IReadOnlyList<RelaisBenchStep> Steps, IReadOnlyList<RelaisBenchPlan> Plans, string Answer,
    IReadOnlyList<RelaisAgentCitation> Sources, bool SynthesisTried, bool SynthesisVerified, bool Draft, bool Workspace, bool HasMore,
    string Intent, double Confidence, string Backend, string ErrorType = "", string ErrorMessage = "", string Skipped = "",
    IReadOnlyList<RelaisGenerationMeasure>? Generations = null, string StopReason = "", int PlanRetries = 0, int AnswerRetries = 0)
{
    /// <summary>How the answer presents itself: written, sources, advice, chat, describe… Empty for what the agent lists.</summary>
    public string Mode { get; init; } = "";
    /// <summary>How the message was read, searched and answered, when the local model read it.</summary>
    public RelaisFigures? Figures { get; init; }
    /// <summary>The kept tickets answered: GLPI was asked nothing.</summary>
    public bool Local { get; init; }
    /// <summary>Actual component use in this question; sharing reports include states and counts, never free tool labels.</summary>
    public IReadOnlyDictionary<string, RelaisComponent> Components { get; init; } = new Dictionary<string, RelaisComponent>();
    /// <summary>The tickets of an answer that lists incidents: they are the answer itself, not documents beside it.</summary>
    public IReadOnlyList<string> Listed { get; init; } = [];
    internal HashSet<string> Tickets() => Sources.Select(source => source.TicketId).Concat(Listed).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
}

internal sealed record RelaisBenchCriterion(string Name, string Expected, string Obtained, bool Ok);

// A resolved or closed ticket of the local library whose solution the agent may cite. Only its title becomes a question.
internal sealed record RelaisBenchHistoryTicket(string Id, string Title, string Category, DateTimeOffset? Date);

public sealed partial class TicketLibraryStore
{
    internal Task<string> BenchSourceStampAsync(string installation, CancellationToken ct) => Run(c =>
    {
        using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        using var command = Command(c, null, """
            SELECT t.ticket_key, t.content_hash, t.seed_json, t.details_current, t.detail_complete,
                   EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)
              FROM ticket_library_tickets t WHERE t.installation=$installation ORDER BY t.ticket_key
            """, ("$installation", installation));
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            for (int i = 0; i < reader.FieldCount; i++)
            {
                var bytes = Encoding.UTF8.GetBytes(reader.GetValue(i)?.ToString() ?? "");
                sha.AppendData(BitConverter.GetBytes(bytes.Length)); sha.AppendData(bytes);
            }
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }, ct);

    // The same proof the agent requires before citing a solution: confirmed current body, no conflict, a solution fragment.
    // A ticket closed only by a repeated closing text, or by one stating no action, documents no fix: it makes no question.
    internal Task<List<RelaisBenchHistoryTicket>> RelaisBenchHistoryAsync(string installation, CancellationToken ct) => Run(c =>
    {
        var texts = RelaisSolutionTexts(c, installation, ct);
        var closures = RelaisClosures.Learn(texts, ct);
        var documented = texts.Where(row => closures.Documents(TicketLibraryResolutionService.RelaisContentWords(row.Text),
            TicketLibraryResolutionService.RelaisContentWords(row.Title).ToHashSet(StringComparer.Ordinal))).Select(row => row.Ticket).ToHashSet(StringComparer.Ordinal);
        using var command = Command(c, null, """
            SELECT json_extract(t.seed_json,'$.ticket.id'), t.title, json_extract(t.seed_json,'$.category'), json_extract(t.seed_json,'$.lastModifiedAt'), t.ticket_key
            FROM ticket_library_tickets t
            WHERE t.installation=$installation AND t.status_code IN (5,6) AND t.details_current=1 AND t.detail_complete=1
              AND json_extract(t.document_json,'$.confirmedContentHash')=t.content_hash
              AND json_extract(t.document_json,'$.confirmationPending')=0
              AND length(json_extract(t.document_json,'$.confirmationId'))=32
              AND NOT EXISTS (SELECT 1 FROM ticket_library_conflicts x WHERE x.ticket_key=t.ticket_key)
              AND EXISTS (SELECT 1 FROM ticket_library_chunks k WHERE k.ticket_key=t.ticket_key AND json_extract(k.citation_json,'$.isSolution')=1)
            ORDER BY t.ticket_key
            """, ("$installation", installation));
        using var reader = command.ExecuteReader();
        var tickets = new List<RelaisBenchHistoryTicket>();
        string Column(int index) => reader.IsDBNull(index) ? "" : reader.GetValue(index)?.ToString() ?? "";
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (!documented.Contains(Column(4))) continue;
            tickets.Add(new(Column(0), Column(1), Column(2),
                DateTimeOffset.TryParse(Column(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date) ? date : null));
        }
        return tickets;
    }, ct);
}

internal static class RelaisBench
{
    internal const string QuestionFormat = "glpi-aipilot-banc-questions/1", ReportFormat = "glpi-aipilot-banc/1";
    internal const int MaxQuestions = 200;
    internal static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    internal static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly string[] QuestionKeys = ["id", "question", "categorie", "confidentiel", "enchaine", "attendu", "lectureGlpi"];
    private static readonly string[] ExpectationKeys = ["outil", "filtres", "tousLesMots", "unDesMots", "motsInterdits", "ticketsCites", "citationsExactes",
        "sourcesMin", "solutionVerifiee", "abstention", "reponseModele", "dureeMaxSecondes"];
    private static readonly string[] FilterKeys = ["text", "ticketId", "statusCode", "statusGroup", "dateFrom", "dateTo", "priority", "technician",
        "group", "entity", "category", "module", "withSolutions", "readTop"];
    private static readonly string[] ToolNames = ["search", "read", "next", "solutions", "modules", "objects", "workspace", "finish", "clarify"];

    // Generic read-only questions for a first run on any GLPI: what GLPI is asked, then what the assistant is told. They carry no
    // expectation about ticket contents.
    internal const string StarterQuestions = """
        {
          "format": "glpi-aipilot-banc-questions/1",
          "questions": [
            { "id": "actifs", "categorie": "comptage", "question": "Combien de tickets sont actifs ?",
              "attendu": { "outil": "search", "filtres": { "statusGroup": "active" }, "sourcesMin": 1, "dureeMaxSecondes": 30 } },
            { "id": "clos", "categorie": "comptage", "question": "Liste les tickets clos",
              "attendu": { "outil": "search", "filtres": { "statusCode": 6 }, "sourcesMin": 1, "dureeMaxSecondes": 30 } },
            { "id": "attente", "categorie": "comptage", "question": "Combien de tickets sont en attente ?",
              "attendu": { "outil": "search", "filtres": { "statusCode": 4 }, "dureeMaxSecondes": 30 } },
            { "id": "modules", "categorie": "navigation", "question": "Quels modules sont disponibles ?",
              "attendu": { "outil": "modules", "sourcesMin": 1, "dureeMaxSecondes": 30 } },
            { "id": "titre-clos", "categorie": "recherche", "question": "Recherche les tickets clos dont le titre contient imprimante",
              "attendu": { "outil": "search", "filtres": { "text": "imprimante", "statusCode": 6 }, "dureeMaxSecondes": 90 } },
            { "id": "titre-clos-suite", "categorie": "recherche", "question": "La suite", "enchaine": true,
              "attendu": { "outil": "next" } },
            { "id": "reseau-ouverts", "categorie": "recherche", "question": "Quels tickets réseau sont encore ouverts ?",
              "attendu": { "outil": "search", "filtres": { "text": "réseau", "statusGroup": "active" }, "dureeMaxSecondes": 90 } },
            { "id": "resolus-ou-clos", "categorie": "recherche", "question": "Montre les tickets résolus ou clos dont le titre contient messagerie",
              "attendu": { "outil": "search", "filtres": { "text": "messagerie", "statusGroup": "closed" }, "dureeMaxSecondes": 90 } },
            { "id": "solution-imprimante", "categorie": "solutions", "question": "Cherche une solution pour une imprimante qui n’imprime plus",
              "attendu": { "outil": "solutions", "dureeMaxSecondes": 120 } },
            { "id": "solution-absente", "categorie": "abstention", "question": "Cherche une solution pour le grille-pain quantique du service Zorglub",
              "attendu": { "abstention": true, "dureeMaxSecondes": 120 } },
            { "id": "salut", "categorie": "conversation", "question": "salut",
              "attendu": { "abstention": true, "dureeMaxSecondes": 5 } },
            { "id": "parle", "categorie": "parlé", "question": "jarive plu a imprimé depui se matin",
              "attendu": { "dureeMaxSecondes": 60 } },
            { "id": "parle-suite", "categorie": "parlé", "question": "ça marche toujours pas", "enchaine": true,
              "attendu": { "dureeMaxSecondes": 60 } },
            { "id": "reformulee", "categorie": "reformulée", "question": "l’ordinateur met dix minutes avant que je puisse travailler",
              "attendu": { "dureeMaxSecondes": 60 } },
            { "id": "fiche", "categorie": "fiches", "question": "c’est quoi le raccourci pour verrouiller mon poste",
              "attendu": { "unDesMots": ["Windows + L", "Win + L"], "dureeMaxSecondes": 60 } }
          ]
        }
        """;

    internal const string HistoryCategory = "historique";

    /// <summary>Questions built from the solved tickets of the library. The sample is deterministic and spread over the GLPI
    /// categories, then over the dates within each category. Every question is confidential: its title and its expected
    /// ticket number come from GLPI and stay out of the report to hand over.</summary>
    internal static IReadOnlyList<RelaisBenchQuestion> HistoryQuestions(IEnumerable<RelaisBenchHistoryTicket> tickets, int max = MaxQuestions)
    {
        var usable = tickets.Where(t => Regex.IsMatch(t.Id, @"\A[0-9]{1,12}\z", RegexOptions.CultureInvariant))
            .Select(t => t with { Title = HistoryTitle(t.Title), Category = t.Category.Trim() })
            .Where(t => t.Title.Length >= 3).DistinctBy(t => t.Id).ToList();
        // Dates, then numbers in numeric order: the same library gives the same questions whatever the reading order.
        static IOrderedEnumerable<RelaisBenchHistoryTicket> Chronological(IEnumerable<RelaisBenchHistoryTicket> items) =>
            items.OrderBy(t => t.Date?.UtcTicks ?? long.MinValue).ThenBy(t => t.Id.Length).ThenBy(t => t.Id, StringComparer.Ordinal);
        var groups = usable.GroupBy(t => t.Category, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => Chronological(g).ToList()).ToList();
        // One question per category and per round until the limit: a small category is not drowned by a large one.
        var quota = new int[groups.Count];
        for (int left = Math.Min(Math.Max(max, 0), usable.Count); left > 0;)
            for (int i = 0; i < groups.Count && left > 0; i++)
                if (quota[i] < groups[i].Count) { quota[i]++; left--; }
        // Evenly spaced picks over the chronology of each category.
        var picked = groups.SelectMany((group, i) => Enumerable.Range(0, quota[i]).Select(k => group[(int)((2L * k + 1) * group.Count / (2L * quota[i]))]));
        return Chronological(picked).Select((t, index) => new RelaisBenchQuestion("hist-" + (index + 1).ToString("0000", CultureInfo.InvariantCulture),
            "Cherche une solution pour " + t.Title, HistoryCategory, Confidential: true, SameConversation: false,
            new([], new Dictionary<string, string>(StringComparer.Ordinal), [], [], [], [t.Id], null, null, null, null, null))).ToList();
    }

    // A title reads as a request: no ticket references, no control characters, no runs of spaces, at most 160 characters.
    internal static string HistoryTitle(string title)
    {
        var text = new string(title.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());
        text = Regex.Replace(text, @"(?:\b(?:ticket|demande|incident)\s*)?(?:#|\bn[°º])\s*[0-9]+\b", " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"\s+", " ", RegexOptions.CultureInvariant).Trim(' ', '-', '–', '—', ':', ';', ',', '.', '|', '/');
        if (text.Length <= 160) return text;
        var cut = text.LastIndexOf(' ', 160);
        return text[..(cut > 80 ? cut : 160)].TrimEnd(' ', '-', '–', '—', ':', ';', ',');
    }

    internal static IReadOnlyList<RelaisBenchQuestion> ParseQuestions(string json)
    {
        if (json.Length > 1024 * 1024) throw new InvalidDataException("Le fichier de questions dépasse 1 Mio.");
        JsonDocument document;
        try { document = JsonDocument.Parse(json, new() { MaxDepth = 16, CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); }
        catch (JsonException error) { throw new InvalidDataException("Le fichier de questions n’est pas un JSON valide : " + error.Message); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.String
                || format.GetString() != QuestionFormat) throw new InvalidDataException("Le fichier doit déclarer \"format\": \"" + QuestionFormat + "\".");
            if (!root.TryGetProperty("questions", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
                throw new InvalidDataException("Le fichier ne contient aucune question.");
            if (list.GetArrayLength() > MaxQuestions) throw new InvalidDataException($"Le banc accepte {MaxQuestions} questions au plus par fichier.");
            var questions = new List<RelaisBenchQuestion>(); var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in list.EnumerateArray())
            {
                var position = "Question " + (questions.Count + 1);
                if (item.ValueKind != JsonValueKind.Object) throw new InvalidDataException(position + " : un objet est attendu.");
                RequireKnown(item, QuestionKeys, position);
                var id = Word(item, "id", position, 64);
                if (!Regex.IsMatch(id, @"\A[a-z0-9][a-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant) || !ids.Add(id))
                    throw new InvalidDataException(position + " : \"id\" doit être unique, en minuscules, chiffres, tirets ou soulignés.");
                position = "Question « " + id + " »";
                var question = Word(item, "question", position, 2000);
                var enchained = Flag(item, "enchaine", position) ?? false;
                if (enchained && questions.Count == 0) throw new InvalidDataException(position + " : la première question ne peut pas enchaîner une conversation.");
                var direct = item.TryGetProperty("lectureGlpi", out _) ? Word(item, "lectureGlpi", position, 16) : "facultative";
                if (direct is not ("requise" or "facultative" or "interdite")) throw new InvalidDataException(position + " · lectureGlpi inconnue.");
                questions.Add(new(id, question, item.TryGetProperty("categorie", out _) ? Word(item, "categorie", position, 40) : "",
                    Flag(item, "confidentiel", position) ?? false, enchained,
                    item.TryGetProperty("attendu", out var expected) ? ParseExpectation(expected, position) : null, direct));
            }
            return questions;
        }
    }

    private static RelaisBenchExpectation ParseExpectation(JsonElement value, string position)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException(position + " : \"attendu\" doit être un objet.");
        RequireKnown(value, ExpectationKeys, position + ", attendu");
        var tools = Words(value, "outil", position, 16);
        if (tools.Any(tool => !ToolNames.Contains(tool))) throw new InvalidDataException(position + " : \"outil\" accepte " + string.Join(", ", ToolNames) + ".");
        var filters = new Dictionary<string, string>(StringComparer.Ordinal);
        if (value.TryGetProperty("filtres", out var wanted))
        {
            if (wanted.ValueKind != JsonValueKind.Object) throw new InvalidDataException(position + " : \"filtres\" doit être un objet.");
            RequireKnown(wanted, FilterKeys, position + ", filtres");
            foreach (var filter in wanted.EnumerateObject())
                filters[filter.Name] = filter.Value.ValueKind switch
                {
                    JsonValueKind.String when filter.Value.GetString()!.Length is > 0 and <= 300 => filter.Value.GetString()!,
                    JsonValueKind.Number when filter.Value.TryGetInt32(out var number) => number.ToString(CultureInfo.InvariantCulture),
                    JsonValueKind.True => "true", JsonValueKind.False => "false",
                    _ => throw new InvalidDataException(position + " : le filtre \"" + filter.Name + "\" doit être un texte, un entier ou un booléen.")
                };
        }
        int? minimum = null; double? seconds = null;
        if (value.TryGetProperty("sourcesMin", out var min))
            minimum = min.ValueKind == JsonValueKind.Number && min.TryGetInt32(out var count) && count is >= 0 and <= 200 ? count
                : throw new InvalidDataException(position + " : \"sourcesMin\" doit être un entier de 0 à 200.");
        if (value.TryGetProperty("dureeMaxSecondes", out var max))
            seconds = max.ValueKind == JsonValueKind.Number && max.TryGetDouble(out var limit) && limit is > 0 and <= 3600 ? limit
                : throw new InvalidDataException(position + " : \"dureeMaxSecondes\" doit être un nombre de secondes jusqu’à 3600.");
        var tickets = Words(value, "ticketsCites", position, 20);
        bool exact = Flag(value, "citationsExactes", position) ?? false;
        if (exact && tickets.Count == 0)
            throw new InvalidDataException(position + " : citationsExactes nécessite une liste ticketsCites.");
        return new(tools, filters, Words(value, "tousLesMots", position, 120), Words(value, "unDesMots", position, 120), Words(value, "motsInterdits", position, 120),
            tickets, minimum, Flag(value, "solutionVerifiee", position), Flag(value, "abstention", position),
            Flag(value, "reponseModele", position), seconds, exact);
    }

    private static void RequireKnown(JsonElement value, string[] names, string position)
    {
        foreach (var property in value.EnumerateObject())
            if (!names.Contains(property.Name)) throw new InvalidDataException(position + " : clé inconnue \"" + property.Name + "\". Clés admises : " + string.Join(", ", names) + ".");
    }
    private static string Word(JsonElement value, string name, string position, int limit) =>
        value.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String && text.GetString()!.Trim() is { Length: > 0 } word && word.Length <= limit
            && !word.Any(char.IsControl) ? word : throw new InvalidDataException(position + " : \"" + name + "\" doit être un texte de 1 à " + limit + " caractères.");
    private static bool? Flag(JsonElement value, string name, string position) => !value.TryGetProperty(name, out var flag) ? null
        : flag.ValueKind is JsonValueKind.True or JsonValueKind.False ? flag.GetBoolean() : throw new InvalidDataException(position + " : \"" + name + "\" doit valoir true ou false.");
    private static IReadOnlyList<string> Words(JsonElement value, string name, string position, int limit)
    {
        if (!value.TryGetProperty(name, out var list)) return [];
        var items = list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToArray() : [list];
        if (items.Length is 0 or > 20 || items.Any(item => item.ValueKind != JsonValueKind.String || item.GetString()!.Trim().Length is 0 || item.GetString()!.Length > limit))
            throw new InvalidDataException(position + " : \"" + name + "\" doit être un texte ou une liste de 1 à 20 textes.");
        return items.Select(item => item.GetString()!.Trim()).ToArray();
    }

    internal static string Nature(RelaisBenchObservation seen) => seen.Skipped.Length > 0 ? "ignoree" : seen.ErrorType.Length > 0 ? "erreur"
        : seen.Draft ? "brouillon" : seen.Workspace ? "navigation" : seen.Mode is "describe" or "clarify" || seen.Plans.LastOrDefault()?.Move.Tool == "clarify" ? "clarification"
        : seen.Mode == "chat" ? "conversation" : seen.SynthesisVerified ? "modele" : seen.Sources.Count > 0 ? "liste"
        : seen.Mode == "advice" && seen.Components.GetValueOrDefault("opencode")?.State == "used" || seen.Figures?.Drawn == RelaisFigures.General ? "conseil" : "aucune";

    /// <summary>What GLPI itself is asked, a list, a module, a ticket by its number, is out of reach of the kept tickets.</summary>
    internal static bool AsksGlpi(RelaisBenchQuestion question) =>
        question.Expected is { Tools.Count: > 0 } expected && !expected.Tools.Any(tool => tool is "solutions" or "finish" or "clarify");

    /// <summary>The steps of an answer drawn from the kept tickets.</summary>
    internal static IReadOnlyList<RelaisBenchStep> Steps(RelaisFigures? figures) => figures is null ? []
        : new RelaisBenchStep[] { new("understand", figures.UnderstandMs), new("search", figures.SearchMs), new("read", figures.ReadMs), new("answer", figures.WriteMs) }
            .Where(step => step.Milliseconds > 0).ToArray();

    /// <summary>Judges one observed answer. Every expectation written with the question gives one criterion.</summary>
    internal static IReadOnlyList<RelaisBenchCriterion> Evaluate(RelaisBenchQuestion question, RelaisBenchObservation seen)
    {
        var criteria = new List<RelaisBenchCriterion>();
        if (question.Expected is not { } expected || seen.Skipped.Length > 0) return criteria;
        if (seen.ErrorType.Length > 0) return [new("execution", "une réponse", "erreur " + seen.ErrorType, false)];
        var answer = DashboardService.Normalize(seen.Answer);
        bool Says(string word) => answer.Contains(DashboardService.Normalize(word), StringComparison.Ordinal);
        string Missing(IEnumerable<string> words) => string.Join(", ", words.Where(word => !Says(word)));
        // The kept tickets are asked through no tool of GLPI.
        if (expected.Tools.Count > 0 && !seen.Local)
        {
            var first = seen.Plans.FirstOrDefault()?.Move.Tool ?? "aucun";
            criteria.Add(new("outil", string.Join(" ou ", expected.Tools), first, expected.Tools.Contains(first)));
        }
        if (expected.Filters.Count > 0 && !seen.Local)
        {
            // The filters are judged on the first native search, otherwise on the first decision.
            var move = (seen.Plans.FirstOrDefault(plan => plan.Move.Tool == "search") ?? seen.Plans.FirstOrDefault())?.Move;
            foreach (var (name, wanted) in expected.Filters)
            {
                var got = move is null ? "" : FilterValue(move, name);
                var ok = name is "text" or "technician" or "group" or "entity" or "category" or "module"
                    ? got.Length > 0 && DashboardService.Normalize(got).Contains(DashboardService.Normalize(wanted), StringComparison.Ordinal)
                    : string.Equals(got, wanted, StringComparison.OrdinalIgnoreCase);
                criteria.Add(new("filtre " + name, wanted, got.Length > 0 ? got : "absent", ok));
            }
        }
        if (expected.AllWords.Count > 0) criteria.Add(new("tousLesMots", string.Join(", ", expected.AllWords), Missing(expected.AllWords) is { Length: > 0 } absent ? "manque : " + absent : "présents", expected.AllWords.All(Says)));
        if (expected.AnyWords.Count > 0) criteria.Add(new("unDesMots", string.Join(", ", expected.AnyWords), expected.AnyWords.FirstOrDefault(Says) ?? "aucun", expected.AnyWords.Any(Says)));
        if (expected.ForbiddenWords.Count > 0) criteria.Add(new("motsInterdits", "aucun", expected.ForbiddenWords.FirstOrDefault(Says) ?? "aucun", !expected.ForbiddenWords.Any(Says)));
        if (expected.CitedTickets.Count > 0)
        {
            var cited = seen.Tickets();
            if (expected.ExactTicketCitations)
            {
                var wanted = expected.CitedTickets.ToHashSet(StringComparer.Ordinal);
                int missing = wanted.Except(cited).Count(), extra = cited.Except(wanted).Count();
                criteria.Add(new("citationsExactes", $"{wanted.Count} ticket(s) distinct(s)",
                    $"{missing} manquant(s), {extra} inattendu(s)", missing == 0 && extra == 0));
            }
            else
            {
                bool found = expected.CitedTickets.Any(cited.Contains);
                criteria.Add(new("ticketsCites", "un ticket attendu parmi les sources", found ? "trouvé" : "absent", found));
            }
        }
        if (expected.MinSources is { } minimum) criteria.Add(new("sourcesMin", minimum.ToString(CultureInfo.InvariantCulture), seen.Sources.Count.ToString(CultureInfo.InvariantCulture), seen.Sources.Count >= minimum));
        var verified = seen.Sources.Count(source => source.VerifiedSolution);
        if (expected.VerifiedSolution is { } solution) criteria.Add(new("solutionVerifiee", solution ? "oui" : "non", verified > 0 ? "oui" : "non", verified > 0 == solution));
        if (expected.Abstention is { } abstention)
        {
            // An empty answer provides no evidence for either expectation.
            bool hasAnswer = !string.IsNullOrWhiteSpace(seen.Answer);
            bool abstained = verified == 0 && !seen.SynthesisVerified
                && Nature(seen) is "brouillon" or "clarification" or "conversation" or "conseil" or "aucune";
            string obtained = hasAnswer ? (abstained ? "oui" : "non") : "aucune réponse";
            criteria.Add(new("abstention", abstention ? "oui" : "non", obtained, hasAnswer && abstained == abstention));
        }
        if (expected.ModelAnswer is { } model) criteria.Add(new("reponseModele", model ? "oui" : "non", seen.SynthesisVerified ? "oui" : "non", seen.SynthesisVerified == model));
        if (expected.MaxSeconds is { } limit) criteria.Add(new("dureeMaxSecondes", limit.ToString("0.#", CultureInfo.InvariantCulture), seen.Seconds.ToString("0.#", CultureInfo.InvariantCulture), seen.Seconds <= limit));
        return criteria;
    }

    internal static string Verdict(RelaisBenchQuestion question, RelaisBenchObservation seen, IReadOnlyList<RelaisBenchCriterion> criteria) =>
        seen.Skipped.Length > 0 ? "ignoree" : seen.ErrorType.Length > 0 ? "erreur" : question.Expected is null || criteria.Count == 0 ? "observee" : criteria.All(c => c.Ok) ? "reussie" : "echouee";

    private static string FilterValue(RelaisAgentMove move, string name) => name switch
    {
        "text" => move.Text, "ticketId" => move.TicketId, "statusGroup" => move.StatusGroup, "dateFrom" => move.DateFrom, "dateTo" => move.DateTo,
        "technician" => move.Technician, "group" => move.Group, "entity" => move.Entity, "category" => move.Category, "module" => move.Module,
        "statusCode" => move.StatusCode?.ToString(CultureInfo.InvariantCulture) ?? "", "priority" => move.Priority?.ToString(CultureInfo.InvariantCulture) ?? "",
        "withSolutions" => move.WithSolutions ? "true" : "false", "readTop" => move.ReadTop.ToString(CultureInfo.InvariantCulture), _ => ""
    };

    // Status, priority and the two reading options take their values from a closed list: they identify nothing.
    private static bool ClosedValue(string name) => name is "statusCode" or "statusGroup" or "priority" or "withSolutions" or "readTop";

    private static Dictionary<string, object> MoveView(RelaisAgentMove move, bool values)
    {
        var view = new Dictionary<string, object>(StringComparer.Ordinal) { ["tool"] = move.Tool };
        foreach (var name in FilterKeys)
        {
            var value = FilterValue(move, name);
            if (value.Length == 0 || name == "withSolutions" && !move.WithSolutions || name == "readTop" && move.ReadTop == 0) continue;
            view[name] = values || ClosedValue(name) ? value : "masqué";
        }
        return view;
    }

    // Messages written by the application itself, without any value read from GLPI or typed by the operator.
    // Any other message stays in the private journal: the report only carries its type and a stable code.
    private static readonly string[] KnownErrors =
    [
        "Le temps de réponse du moteur a été dépassé.", "Installez un modèle depuis ce panneau pour interpréter une demande libre.",
        "Le modèle n’a pas produit de recherche exploitable. Précisez le champ et sa valeur, ou choisissez un autre modèle.",
        "La session est verrouillée.", "Cette installation GLPI n’est pas disponible dans la bibliothèque du poste.", "Saisissez une question de 1 à 600 caractères.",
        "La session GLPI de la conversation a changé.", "Le contexte GLPI a changé ou la conversation a expiré. Ouvrez une nouvelle conversation.",
        "Choisissez une source GLPI en ligne. La recherche locale reste disponible dans la bibliothèque.",
        "Précisez le statut à inclure dans la recherche.", "Précisez si les tickets résolus doivent aussi être inclus.",
        "La demande dépasse le contexte du modèle local.", "Le modèle ou le moteur Relais local est absent.",
        "Le modèle a renvoyé un objet JSON invalide ou ambigu.", "La réponse locale ne contient pas d’objet JSON complet.", "Le modèle n’a pas terminé sa réflexion.",
        "La réponse du moteur local dépasse 65 536 caractères : elle a été écartée sans être analysée."
    ];
    private static readonly string[] KnownErrorStarts = ["Le moteur a signalé un échec (code 0x", "Le moteur s’est arrêté avant de recevoir la demande locale (code 0x"];

    internal static string ShareableError(string message) =>
        KnownErrors.Contains(message, StringComparer.Ordinal) || KnownErrorStarts.Any(start => message.StartsWith(start, StringComparison.Ordinal) && message.Length <= start.Length + 12)
            ? message : "Message conservé dans le journal privé (code " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(message)))[..8].ToLowerInvariant() + ").";

    /// <summary>Removes addresses, links and long numbers from a text the operator chose to hand over. Names stay.</summary>
    internal static string Mask(string text)
    {
        text = Regex.Replace(text, @"https?://\S+", "[lien]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"[\w.+-]+@[\w-]+(?:\.[\w-]+)+", "[adresse]", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"\b(?:\d{1,3}\.){3}\d{1,3}\b", "[ip]", RegexOptions.CultureInvariant);
        // Telephone numbers start with a country code or a zero. Ticket numbers and dates are kept.
        return Regex.Replace(text, @"(?<![\w#-])(?:\+\d{1,3}[ .]?|0)\d(?:[ .-]?\d){7,12}\b", "[numéro]", RegexOptions.CultureInvariant);
    }

    /// <summary>The row of the report to hand over. Without <paramref name="texts"/> it carries nothing read from GLPI:
    /// counts, durations, tool names and verdicts only.</summary>
    internal static Dictionary<string, object?> ShareableRow(RelaisBenchQuestion question, RelaisBenchObservation seen, IReadOnlyList<RelaisBenchCriterion> criteria, bool texts)
    {
        bool open = !question.Confidential; texts &= open;
        // The first decision of a fresh conversation only knows the question. Later decisions, and every decision of a
        // chained question, have read GLPI: a ticket number or a name chosen there is a text read from GLPI.
        bool Plain(int decision) => open && (texts || decision == 0 && !question.SameConversation);
        int judged = Math.Max(0, seen.Plans.ToList().FindIndex(plan => plan.Move.Tool == "search"));
        string Obtained(RelaisBenchCriterion criterion)
        {
            bool filter = criterion.Name.StartsWith("filtre ", StringComparison.Ordinal), words = criterion.Name is "unDesMots" or "motsInterdits" or "tousLesMots";
            // Tool names, counters and durations identify nothing. Free filters and words follow the rules above.
            if (!filter && !words || filter && (ClosedValue(criterion.Name[7..]) || Plain(judged)) || words && open) return criterion.Obtained;
            return criterion.Obtained == "absent" ? "absent" : criterion.Ok ? "conforme" : "différent";
        }
        var answer = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["nature"] = Nature(seen), ["caracteres"] = seen.Answer.Length, ["sources"] = seen.Sources.Count,
            ["solutionsVerifiees"] = seen.Sources.Count(source => source.VerifiedSolution), ["ticketsDistincts"] = seen.Sources.Select(s => s.TicketId).Where(id => id.Length > 0).Distinct().Count(),
            ["documentsCites"] = seen.Sources.Select(source => source.Document?.DocumentId).OfType<string>().Distinct().Count(),
            ["syntheseTentee"] = seen.SynthesisTried, ["syntheseVerifiee"] = seen.SynthesisVerified, ["suiteDisponible"] = seen.HasMore,
            // Why the agent loop stopped, and how many times a rejected plan or citation was asked again.
            ["arret"] = seen.StopReason, ["reprisesPlan"] = seen.PlanRetries, ["reprisesSynthese"] = seen.AnswerRetries,
            // The solution search ran and no documented solution could be cited: an honest answer, counted apart.
            ["sansSolutionDocumentee"] = Undocumented(seen)
        };
        if (texts)
        {
            answer["texte"] = Mask(seen.Answer);
            answer["extraits"] = seen.Sources.Take(12).Select(source => new { cle = source.Key, libelle = Mask(source.Label), texte = Mask(source.Text.Length > 400 ? source.Text[..400] : source.Text), solution = source.VerifiedSolution }).ToArray();
        }
        return new(StringComparer.Ordinal)
        {
            ["id"] = question.Id, ["categorie"] = question.Category, ["question"] = open ? question.Question : null, ["confidentielle"] = question.Confidential,
            ["enchaine"] = question.SameConversation, ["verdict"] = Verdict(question, seen, criteria), ["dureeS"] = Math.Round(seen.Seconds, 2),
            ["criteres"] = criteria.Select(c => new { nom = c.Name, attendu = open ? c.Expected : "masqué", obtenu = Obtained(c), ok = c.Ok }).ToArray(),
            ["routeur"] = new { intention = seen.Intent, confiance = Math.Round(seen.Confidence, 3), moteur = seen.Backend },
            ["decisions"] = seen.Plans.Select((plan, index) => new { origine = plan.Origin, coup = MoveView(plan.Move, Plain(index)) }).ToArray(),
            ["etapes"] = seen.Steps.Select(step => new { outil = step.Tool, ms = step.Milliseconds }).ToArray(),
            ["reponse"] = answer,
            ["composants"] = seen.Components.ToDictionary(pair => pair.Key, pair => new Dictionary<string, object?>
            {
                ["etat"] = pair.Value.State, ["appels"] = pair.Value.Calls, ["textes"] = pair.Value.Texts,
                ["tickets"] = pair.Value.Tickets, ["fiches"] = pair.Value.Sheets, ["souvenirs"] = pair.Value.Memory, ["documents"] = pair.Value.Documents
            }, StringComparer.Ordinal),
            ["parcours"] = Journey(seen),
            // One entry per generation of this question: the engine that answered, a fixed label, then counts and durations from
            // llama.cpp and the workstation clock, the prompt tokens taken from the cache and whether it paid for loading the model.
            ["generations"] = (seen.Generations ?? []).Select(g => new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["moteur"] = RelaisGenerationMeasure.EngineLabel(g.Resident), ["peripherique"] = g.BackendLabel(), ["chargementPaye"] = g.Loaded,
                ["picMoteurOctets"] = g.PeakMemoryBytes, ["chargementMs"] = Math.Round(g.LoadMs, 1), ["tokensRepris"] = g.ReusedTokens, ["tokensPrompt"] = g.PromptTokens, ["lecturePromptMs"] = Math.Round(g.PromptMs, 1),
                ["tokensGeneres"] = g.GeneratedTokens, ["generationMs"] = Math.Round(g.GenerationMs, 1), ["premiereSortieMs"] = Math.Round(g.FirstOutputMs, 1),
                ["totalMs"] = Math.Round(g.TotalMs, 1)
            }).ToArray(),
            ["erreur"] = seen.ErrorType.Length > 0 ? new { type = seen.ErrorType, message = ShareableError(seen.ErrorMessage) } : null,
            ["ignoree"] = seen.Skipped.Length > 0 ? seen.Skipped : null,
            // Whether an expected ticket was among the sources or the incidents listed, without its number. A replayed question that failed counts as not found.
            ["ticketAttendu"] = question.Expected is { CitedTickets.Count: > 0 } wanted && seen.Skipped.Length == 0
                ? wanted.CitedTickets.Any(seen.Tickets().Contains) : null
        };
    }

    internal static bool Undocumented(RelaisBenchObservation seen) => seen.Skipped.Length == 0 && seen.ErrorType.Length == 0
        && (seen.Steps.Any(step => step.Tool == "solutions") || seen.Mode is "written" or "sources" or "advice" or "undocumented" or "empty") && !seen.Sources.Any(source => source.VerifiedSolution || source.Document is not null);

    // How the local model read the message, what the search found and what the answer was drawn from: words of closed lists, counts,
    // proximities and durations. Nothing of what was asked, read or written.
    private static Dictionary<string, object?>? Journey(RelaisBenchObservation seen)
    {
        if (seen.Figures is not { } f || seen.Skipped.Length > 0) return null;
        static double? Near(double? closeness) => closeness is { } value ? Math.Round(value, 3) : null;
        var journey = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["mode"] = seen.Mode, ["genre"] = f.Kind, ["echec"] = f.Failed, ["vecteurs"] = f.Vectors, ["meilleurTicket"] = Near(f.Closest), ["plancherAtteint"] = f.Reached,
            ["meilleurTicketLu"] = Near(f.Ticket), ["premiereFiche"] = Near(f.Sheet), ["jetonPrecis"] = f.Precise, ["certain"] = f.Certain,
            ["ticketsMontres"] = f.Tickets, ["fichesMontrees"] = f.Sheets, ["documentsMontres"] = f.Documents, ["retenus"] = f.Kept, ["provenance"] = f.Drawn,
            ["comprehensionMs"] = f.UnderstandMs, ["rechercheMs"] = f.SearchMs, ["lectureMs"] = f.ReadMs, ["ecritureMs"] = f.WriteMs
        };
        // Passages shown before the model wrote are told only where there were some: a row without them reads as before.
        if (f.EarlyMs is { } early) journey["passagesMs"] = early;
        return journey;
    }
    private static IReadOnlyList<Dictionary<string, object?>> Journeys(IEnumerable<Dictionary<string, object?>> rows) =>
        rows.Select(row => row.GetValueOrDefault("parcours")).OfType<Dictionary<string, object?>>().ToArray();

    private static Dictionary<string, object?> JourneyTotals(IReadOnlyList<Dictionary<string, object?>> rows)
    {
        var all = Journeys(rows);
        Dictionary<string, int> Counts(string name) => all.Select(j => (string)j[name]!).Where(value => value.Length > 0).GroupBy(value => value, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        int Count(string name) => all.Count(j => j[name] is true);
        // Steps that were not reached and proximities that are not known do not count.
        double? Median(string name)
        {
            var values = all.Select(j => j.GetValueOrDefault(name)).Where(value => value is double or long and > 0).Select(value => Convert.ToDouble(value, CultureInfo.InvariantCulture)).Order().ToArray();
            return values.Length == 0 ? null : values[(values.Length - 1) / 2];
        }
        var totals = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["questions"] = all.Count, ["parGenre"] = Counts("genre"), ["parProvenance"] = Counts("provenance"), ["avecVecteurs"] = Count("vecteurs"), ["plancherAtteint"] = Count("plancherAtteint"),
            ["certain"] = Count("certain"), ["meilleurTicketMedian"] = Median("meilleurTicket"), ["premiereFicheMediane"] = Median("premiereFiche"),
            ["comprehensionMedianeMs"] = Median("comprehensionMs"), ["rechercheMedianeMs"] = Median("rechercheMs"), ["lectureMedianeMs"] = Median("lectureMs"), ["ecritureMedianeMs"] = Median("ecritureMs")
        };
        if (Median("passagesMs") is { } early) totals["passagesMedianeMs"] = early;
        return totals;
    }

    /// <summary>The complete row of the private journal. It contains the answer and the texts read from GLPI.</summary>
    internal static Dictionary<string, object?> PrivateRow(RelaisBenchQuestion question, RelaisBenchObservation seen, IReadOnlyList<RelaisBenchCriterion> criteria)
    {
        var row = ShareableRow(question with { Confidential = false }, seen, criteria, texts: false);
        row["confidentielle"] = question.Confidential;
        row["reponseComplete"] = seen.Answer;
        row["sourcesCompletes"] = seen.Sources.Select(source => new { cle = source.Key, libelle = source.Label, texte = source.Text, ticket = source.TicketId, lien = source.Url, solution = source.VerifiedSolution }).ToArray();
        row["erreurComplete"] = seen.ErrorMessage;
        return row;
    }

    internal static Dictionary<string, object?> Totals(IReadOnlyList<Dictionary<string, object?>> rows)
    {
        int Count(string verdict) => rows.Count(row => (string)row["verdict"]! == verdict);
        var durations = rows.Where(row => (string)row["verdict"]! is not ("ignoree" or "erreur")).Select(row => (double)row["dureeS"]!).Order().ToArray();
        double Rank(double share) => durations.Length == 0 ? 0 : durations[Math.Min(durations.Length - 1, (int)Math.Ceiling(share * durations.Length) - 1)];
        var judged = Count("reussie") + Count("echouee");
        var expected = rows.Select(row => row.GetValueOrDefault("ticketAttendu")).OfType<bool>().ToArray();
        return new(StringComparer.Ordinal)
        {
            ["questions"] = rows.Count, ["reussies"] = Count("reussie"), ["echouees"] = Count("echouee"), ["observees"] = Count("observee"),
            ["erreurs"] = Count("erreur"), ["ignorees"] = Count("ignoree"), ["tauxReussite"] = judged == 0 ? null : Math.Round(Count("reussie") / (double)judged, 3),
            ["dureeMedianeS"] = Rank(.5), ["dureeP90S"] = Rank(.9), ["dureeTotaleS"] = Math.Round(rows.Sum(row => (double)row["dureeS"]!), 1),
            ["sansSolutionDocumentee"] = rows.Count(row => row.GetValueOrDefault("reponse") is Dictionary<string, object?> answer && answer.GetValueOrDefault("sansSolutionDocumentee") is true),
            ["ticketsAttendus"] = expected.Length, ["ticketsAttendusTrouves"] = expected.Count(found => found),
            ["tauxTicketAttendu"] = expected.Length == 0 ? null : Math.Round(expected.Count(found => found) / (double)expected.Length, 3),
            ["parcours"] = JourneyTotals(rows), ["moteur"] = EngineTotals(rows),
            ["parCategorie"] = rows.GroupBy(row => (string)row["categorie"]! is { Length: > 0 } category ? category : "sans catégorie").OrderBy(g => g.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => new { questions = g.Count(), reussies = g.Count(r => (string)r["verdict"]! == "reussie"), echouees = g.Count(r => (string)r["verdict"]! == "echouee"), erreurs = g.Count(r => (string)r["verdict"]! == "erreur") })
        };
    }

    // Where the engine time goes: loading, reading the prompt, generating. Missing measure lines leave zeros.
    private static Dictionary<string, object> EngineTotals(IReadOnlyList<Dictionary<string, object?>> rows)
    {
        var all = rows.SelectMany(row => row.GetValueOrDefault("generations") as IEnumerable<Dictionary<string, object>> ?? []).ToArray();
        double Sum(string name) => all.Sum(g => Convert.ToDouble(g[name], CultureInfo.InvariantCulture));
        double load = Sum("chargementMs"), prompt = Sum("lecturePromptMs"), generation = Sum("generationMs"), measured = load + prompt + generation;
        int promptTokens = (int)Sum("tokensPrompt"), generated = (int)Sum("tokensGeneres");
        var first = all.Select(g => (double)g["premiereSortieMs"]).Where(ms => ms > 0).Order().ToArray();
        double Share(double part) => measured <= 0 ? 0 : Math.Round(part / measured, 3);
        static double Rate(int tokens, double ms) => ms <= 0 ? 0 : Math.Round(tokens * 1000 / ms, 1);
        return new(StringComparer.Ordinal)
        {
            ["generations"] = all.Length, ["chargementMs"] = Math.Round(load, 1), ["lecturePromptMs"] = Math.Round(prompt, 1), ["generationMs"] = Math.Round(generation, 1),
            ["totalMs"] = Math.Round(Sum("totalMs"), 1), ["tokensPrompt"] = promptTokens, ["tokensGeneres"] = generated,
            ["partChargement"] = Share(load), ["partLecturePrompt"] = Share(prompt), ["partGeneration"] = Share(generation),
            ["tokensParSecondePrompt"] = Rate(promptTokens, prompt), ["tokensParSecondeGeneration"] = Rate(generated, generation),
            ["premiereSortieMedianeMs"] = first.Length == 0 ? 0d : first[(first.Length - 1) / 2],
            ["generationsParMoteur"] = all.GroupBy(g => (string)g["moteur"]).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal),
            ["chargementsPayes"] = all.Count(g => (bool)g["chargementPaye"]), ["tokensRepris"] = (int)Sum("tokensRepris")
        };
    }

    /// <summary>The summary a person reads first. It follows the same privacy rule as the report to hand over.</summary>
    internal static string Markdown(Dictionary<string, object?> header, Dictionary<string, object?> totals, IReadOnlyList<Dictionary<string, object?>> rows)
    {
        static string Cell(object? value) => (value?.ToString() ?? "").Replace("|", "/").Replace("\r", " ").Replace("\n", " ");
        var text = new StringBuilder("# Banc d’essai de l’assistant\n\n");
        foreach (var (name, value) in header) if (value is string or int or long or double or bool) text.Append("- **").Append(name).Append("** : ").Append(Cell(value)).Append('\n');
        text.Append("\n## Totaux\n\n| Questions | Réussies | Échouées | Observées | Erreurs | Ignorées | Durée médiane | Durée P90 |\n| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |\n")
            .Append(CultureInfo.InvariantCulture, $"| {totals["questions"]} | {totals["reussies"]} | {totals["echouees"]} | {totals["observees"]} | {totals["erreurs"]} | {totals["ignorees"]} | {totals["dureeMedianeS"]:0.#} s | {totals["dureeP90S"]:0.#} s |\n");
        if (totals.GetValueOrDefault("sansSolutionDocumentee") is int undocumented and > 0)
            text.Append(CultureInfo.InvariantCulture, $"\nRéponses sans solution documentée : {undocumented} sur {totals["questions"]}.\n");
        if (totals.GetValueOrDefault("ticketsAttendus") is int asked and > 0)
            text.Append(CultureInfo.InvariantCulture, $"\nTicket attendu parmi les sources : {totals["ticketsAttendusTrouves"]} sur {asked} ({totals["tauxTicketAttendu"]:0.#%}).\n");
        if (totals.GetValueOrDefault("examen") is Dictionary<string, object?> exam) text.Append(RelaisExam.Markdown(exam));
        if (totals.GetValueOrDefault("moteur") is Dictionary<string, object> { } engine && (int)engine["generations"] > 0)
        {
            var engines = string.Join(", ", ((Dictionary<string, int>)engine["generationsParMoteur"]).Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Key} {pair.Value}")));
            text.Append("\n## Moteur\n\n| Générations | Moteur | Chargements payés | Chargement | Lecture du prompt | Génération | Tokens repris du cache | Tokens du prompt lus | Tokens générés | Lecture (tokens/s) | Génération (tokens/s) | Première sortie médiane |\n| ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |\n")
                .Append(CultureInfo.InvariantCulture, $"| {engine["generations"]} | {engines} | {engine["chargementsPayes"]} | {engine["chargementMs"]:0} ms ({engine["partChargement"]:0%}) | {engine["lecturePromptMs"]:0} ms ({engine["partLecturePrompt"]:0%}) | {engine["generationMs"]:0} ms ({engine["partGeneration"]:0%}) | {engine["tokensRepris"]} | {engine["tokensPrompt"]} | {engine["tokensGeneres"]} | {engine["tokensParSecondePrompt"]:0.#} | {engine["tokensParSecondeGeneration"]:0.#} | {engine["premiereSortieMedianeMs"]:0} ms |\n");
        }
        if (Journeys(rows).Count > 0)
        {
            static string Near(object? closeness) => closeness is double value ? value.ToString("0.00", CultureInfo.InvariantCulture) : "";
            text.Append("\n## Parcours\n\n| Id | Genre | Meilleur ticket | Plancher atteint | Ticket lu | 1re fiche | Certain | Tickets + fiches lus | Retenus | Provenance | Comprendre | Chercher | Lire | Écrire |\n| --- | --- | ---: | --- | ---: | ---: | --- | ---: | ---: | --- | ---: | ---: | ---: | ---: |\n");
            foreach (var row in rows)
                if (row.GetValueOrDefault("parcours") is Dictionary<string, object?> j)
                    text.Append(CultureInfo.InvariantCulture, $"| {Cell(row["id"])} | {j["genre"]}{(j["echec"] is true ? " après échec" : "")} | {Near(j["meilleurTicket"])} | {(j["plancherAtteint"] is true ? "oui" : "non")} | {Near(j["meilleurTicketLu"])} | {Near(j["premiereFiche"])} | {(j["certain"] is true ? "oui" : "non")} | {j["ticketsMontres"]} + {j["fichesMontrees"]} | {j["retenus"]} | {j["provenance"]} | {j["comprehensionMs"]} ms | {j["rechercheMs"]} ms | {j["lectureMs"]} ms | {j["ecritureMs"]} ms |\n");
        }
        var observedComponents = rows.Where(row => row.GetValueOrDefault("composants") is Dictionary<string, Dictionary<string, object?>> { Count: > 0 }).ToList();
        if (observedComponents.Count > 0)
        {
            static string State(object? state) => (state as string) switch { "used" => "utilisé", "fallback" => "repli", "skipped" => "non sollicité", "stopped" => "arrêté", _ => "inconnu" };
            text.Append("\n## Composants utilisés\n\n| Id | OpenCode | Appels d’outil | BGE-M3 | Tickets comparés | Fiches comparées | Souvenirs comparés | Documents comparés | Reclasseur | Sources ordonnées |\n| --- | --- | ---: | --- | ---: | ---: | ---: | ---: | --- | ---: |\n");
            foreach (var row in observedComponents)
            {
                var parts = (Dictionary<string, Dictionary<string, object?>>)row["composants"]!;
                var code = parts.GetValueOrDefault("opencode") ?? new(); var meaning = parts.GetValueOrDefault("meaning") ?? new();
                // The reranker reports only where it was asked for.
                var rank = parts.GetValueOrDefault("rerank");
                text.Append(CultureInfo.InvariantCulture, $"| {Cell(row["id"])} | {State(code.GetValueOrDefault("etat"))} | {Cell(code.GetValueOrDefault("appels"))} | {State(meaning.GetValueOrDefault("etat"))} | {Cell(meaning.GetValueOrDefault("tickets"))} | {Cell(meaning.GetValueOrDefault("fiches"))} | {Cell(meaning.GetValueOrDefault("souvenirs"))} | {Cell(meaning.GetValueOrDefault("documents"))} | {(rank is null ? "non demandé" : State(rank.GetValueOrDefault("etat")))} | {Cell(rank?.GetValueOrDefault("textes"))} |\n");
            }
        }
        text.Append("\n## Questions\n\n| Id | Catégorie | Verdict | Durée | Réponse | Sources | Critères en échec | Générations |\n| --- | --- | --- | ---: | --- | ---: | --- | --- |\n");
        foreach (var row in rows)
        {
            var answer = (Dictionary<string, object?>)row["reponse"]!;
            var failed = JsonSerializer.SerializeToElement(row["criteres"], Compact).EnumerateArray().Where(c => !c.GetProperty("ok").GetBoolean())
                .Select(c => c.GetProperty("nom").GetString() + " (attendu " + c.GetProperty("attendu").GetString() + ", obtenu " + c.GetProperty("obtenu").GetString() + ")");
            var generations = row.GetValueOrDefault("generations") as IEnumerable<Dictionary<string, object>> ?? [];
            var engineCell = string.Join(" ; ", generations.Select(g => string.Format(CultureInfo.InvariantCulture, "{0}, {1} repris + {2} lus + {3} générés, {4:0} ms{5}",
                g["moteur"], g["tokensRepris"], g["tokensPrompt"], g["tokensGeneres"], g["totalMs"], (bool)g["chargementPaye"] ? ", chargement" : "")));
            text.Append(CultureInfo.InvariantCulture, $"| {Cell(row["id"])} | {Cell(row["categorie"])} | {Cell(row["verdict"])} | {row["dureeS"]:0.#} s | {Cell(answer["nature"])} | {answer["sources"]} | {Cell(string.Join(" ; ", failed))} | {engineCell} |\n");
        }
        return text.ToString();
    }
}
