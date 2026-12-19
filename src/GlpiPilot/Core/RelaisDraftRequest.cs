using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>What the final text is for: the documented answer, what was looked for and not found, or a single question.</summary>
internal enum RelaisDraftMode { Answer, Limits, Question }

// The exact message and evidence contract sent to the final, tool-free ACP session.
// Cards retain their display positions even if the reranker changes their order.
internal sealed record RelaisDraftRequest(string Prompt, string Known, int[] Positions)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    // The review of the draft reads what the model was given, letter by letter.
    internal RelaisDraftMode Mode { get; init; }
    internal string Question { get; init; } = "";
    internal IReadOnlyDictionary<int, string> Evidence { get; init; } = new Dictionary<int, string>();
    /// <summary>The symptom of each of these tickets. It may be told, it never supports an advice.</summary>
    internal IReadOnlyDictionary<int, string> Problems { get; init; } = new Dictionary<int, string>();
    /// <summary>All that was given beside the evidence: symptoms, titles and leads.</summary>
    internal string Context { get; init; } = "";
    /// <summary>Whether one of the extracts reports the same device and the same symptom. Otherwise a limit or a question answers as well.</summary>
    internal bool Matched { get; init; } = true;
    /// <summary>The extracts that report this very incident. The others are only close to it.</summary>
    internal IReadOnlyCollection<int> Same { get; init; } = [];
    /// <summary>What the person was already told about this incident, when it was not enough.</summary>
    internal string Proposed { get; init; } = "";
    /// <summary>How an extract begins when it tells a repair that was verified.</summary>
    internal const string FromSolution = "Solution documentée", FromHistory = "Résolution dans l’historique";
    internal static bool Documented(string extract) => extract.StartsWith(FromSolution, StringComparison.Ordinal) || extract.StartsWith(FromHistory, StringComparison.Ordinal);
    /// <summary>How an extract begins when it is general advice: it says what to look at, it tells no repair that somebody saw.</summary>
    internal const string FromSheet = "Fiche générale", FromDocument = "Document";
    /// <summary>Whether nothing but general advice was found.</summary>
    internal bool Advised => Evidence.Count > 0 && Evidence.Values.All(General);
    private static bool General(string extract) => extract.StartsWith(FromSheet + " ·", StringComparison.Ordinal) || extract.StartsWith(FromDocument + " ·", StringComparison.Ordinal);

    /// <summary>Whether the search was stopped before its end. A text that says so when it was not is wrong.</summary>
    internal bool Partial { get; init; } = true;

    internal static RelaisDraftRequest Create(string question, string audience,
        IReadOnlyList<(int Position, string Text, string Problem)> passages, string[] leads, string original,
        bool live, bool incident, bool clarify, bool alternative, bool partial,
        bool limits = false, string proposed = "", IReadOnlyDictionary<int, string>? titles = null, string reason = "")
    {
        if (clarify)
        {
            // Neither personal data from nearby tickets nor a request to diagnose
            // belongs in a clarification about an unidentified symptom.
            var input = JsonSerializer.Serialize(new { question, autreSolutionDemandee = alternative }, Json);
            return new(RelaisHarnessText.FinalInstructions([], true) + "\n" + RelaisLocalModel.Sealed(input), question, [])
                { Mode = RelaisDraftMode.Question, Question = question };
        }
        var positions = passages.Select(p => p.Position).ToArray();
        // « Même correctif que le ticket #42 » would come back as a source that nobody read.
        var named = RelaisHarnessText.Mentions(question).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        string Masked(string text) => RelaisHarnessText.WithoutUnread(text, named.Contains);
        var evidence = passages.ToDictionary(p => p.Position, p => Masked(p.Text));
        var problems = passages.ToDictionary(p => p.Position, p => Symptom(Masked(p.Problem), question + "\n" + evidence[p.Position]));
        var titled = passages.ToDictionary(p => p.Position, p => Titled(Masked(titles?.GetValueOrDefault(p.Position) ?? ""), question + "\n" + evidence[p.Position]));
        leads = leads.Select(Masked).ToArray();
        proposed = alternative ? RelaisVectors.Cut(proposed, 700) : "";
        // An earlier answer may contain display ordinals [1], [2] unrelated to these cards.
        var narrative = incident || positions.Length > 0 || original.Length == 0 ? null : RelaisVectors.Cut(original, 1800);
        var facts = JsonSerializer.Serialize(new
        {
            // A small model copies the gesture it is told not to advise. It only reads it when nothing else was found and it has to recall it.
            // It copies this name too: « les gestes déjà proposés » reads well.
            question, resultat = narrative, gestesDejaProposes = limits ? Given(proposed) : null,
            // Left without the reason, a small model makes one up.
            recherche = partial ? reason.Length > 0 ? "partielle : " + reason : "partielle" : limits ? "terminée" : null,
            perimetre = live ? null : "Fiches déjà enregistrées, sans lecture de GLPI",
            sources = passages.Count == 0 ? null : passages.Select(p => new { repere = $"({(char)('A' + p.Position - 1)})",
                titre = Given(titled[p.Position]), extrait = evidence[p.Position], symptomeNonProbant = Given(problems[p.Position]) }).ToArray(),
            pistesNonConfirmees = leads.Length == 0 ? null : leads
        }, Json);
        // What never changes comes first: the engine keeps what it already read of it.
        var prompt = audience + "\n" + RelaisHarnessText.FinalInstructions(positions, false, limits, proposed.Length > 0, evidence.Count > 0 && evidence.Values.All(General)) + "\n" + RelaisLocalModel.Sealed(facts);
        // A value seen only in a lead or a symptom is not a verified parameter for a procedure.
        var known = question + "\n" + narrative + "\n" + string.Join('\n', passages.Select(p => evidence[p.Position]));
        return new(prompt, known, positions)
        {
            Mode = limits ? RelaisDraftMode.Limits : RelaisDraftMode.Answer, Question = question, Evidence = evidence, Problems = problems,
            Context = string.Join('\n', problems.Values.Concat(titled.Values).Concat(leads).Append(partial ? reason : "").Where(t => t.Length > 0)),
            Proposed = proposed, Partial = partial
        };
    }

    private static string? Given(string text) => text.Length > 0 ? text : null;

    /// <summary>A title without the device, the room or the code that neither the person nor the extract names. « Imprimante IMP-416 hors ligne »
    /// is another printer: a small model repeats its name first, and the whole answer is refused for it.</summary>
    internal static string Titled(string title, string known)
    {
        var left = title;
        foreach (var value in RelaisHarnessText.Unverified(title, known))
        {
            // A number is found with the word that follows it: « Windows 11 ne démarre plus » keeps its negation.
            var number = Number.Match(value);
            left = Regex.Replace(left, number.Success ? @"(?:n[°º]\s*)?(?<![^\W_])" + Regex.Escape(number.Value) + @"(?![^\W_])(?:[ \t\u00A0]?%)?"
                : @"(?:(?<![^\W_])" + Joint + @"\s*)*(?<![^\W_])" + Regex.Escape(value) + @"(?![^\W_])", " ", RegexOptions.CultureInvariant);
        }
        return left == title ? title : RelaisVectors.Flat(Dangling.Replace(left, " ")).Trim(' ', ',', ':', ';', '-', '–', '/');
    }
    private const string Joint = @"(?:sur|depuis|avec|pour|vers|dans|chez|par|en|au|aux|à|de|du|des|d['’]|le|la|les|l['’]|n[°º])";
    private static readonly Regex Number = new(@"^\d+(?:[.,:/]\d+)*(?=[\s\u00A0%]|$)", RegexOptions.CultureInvariant);
    private static readonly Regex Dangling = new(@"[(\[«]\s*[)\]»]|(?<![^\W_])" + Joint + @"\s*(?=$|[,:;)])", RegexOptions.CultureInvariant);

    // The internal reference of another ticket or the name of its workstation says nothing of this incident, and the model would quote it.
    private static string Symptom(string problem, string known)
    {
        var text = RelaisVectors.Flat(problem);
        var kept = new List<string>();
        for (int at = 0, end; at < text.Length; at = end)
        {
            end = RelaisHarnessClaims.SentenceEnd(text, at);
            var sentence = text[at..end].Trim();
            if (sentence.Length > 0 && (Reported.IsMatch(DashboardService.Normalize(sentence)) || RelaisHarnessText.Unverified(sentence, known).Count == 0)) kept.Add(sentence);
        }
        return string.Join(' ', kept);
    }
    private static readonly Regex Reported = new(@"\b(?:erreurs?|codes?|messages?|versions?|affiche\w*)\b", RegexOptions.CultureInvariant);
}
