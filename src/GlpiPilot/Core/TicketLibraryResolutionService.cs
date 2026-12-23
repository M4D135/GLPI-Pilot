using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>Bounded lexical evidence from confirmed local tickets; no generated answer or confidence score.</summary>
public static class TicketLibraryResolutionService
{
    public const int MaximumCandidates = 100;
    public const int MaximumResults = 8;
    private const int MaximumRecheckedDocuments = 16;
    private const int MaximumTerms = 12;
    private const string WordPattern = @"(?<![\p{L}\p{N}\p{M}.])\d{1,3}(?:\.\d{1,3}){3}(?![\p{L}\p{N}\p{M}]|\.\d)"
        + @"|(?<![\p{L}\p{N}\p{M}.])(?:\p{L}\p{M}*\.)+\p{L}\p{M}*\.?(?![\p{L}\p{N}\p{M}])"
        + @"|[\p{L}\p{N}][\p{L}\p{N}\p{M}]*(?:[-_][\p{L}\p{N}][\p{L}\p{N}\p{M}]*)*";
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "le", "la", "les", "de", "des", "du", "un", "une", "et", "ou", "pour", "avec", "sans", "sur", "dans", "par", "a", "au", "aux", "en", "est", "sont",
        "ce", "ces", "cet", "cette", "mon", "ma", "mes", "son", "sa", "ses", "ne", "pas", "plus", "que", "qui", "se", "si", "il", "elle", "vous", "nous",
        "incident", "ticket", "demande", "probleme", "erreur", "bonjour", "merci", "besoin", "nouveau", "nouvelle", "urgent", "suite", "date", "description", "solution",
        "the", "and", "or", "for", "with", "from", "this", "that", "not", "have", "has", "was", "are", "request", "issue", "problem", "error", "please", "new"
    };
    private sealed record Word(string Text, string Key, bool Code);
    private sealed record Ranked(TicketLibrarySearchRow Ticket, List<string> TitleTerms, List<string> ContentTerms, bool SameCategory, int CodeCount)
    { public int TermCount => TitleTerms.Concat(ContentTerms).Distinct(StringComparer.OrdinalIgnoreCase).Count(); }

    internal static bool Eligible(TicketLibraryDocument? document) => TicketLibraryRules.IsContentConfirmed(document)
        && document!.DetailComplete && document.Seed.StatusCode is 5 or 6;

    public static async Task<TicketLibraryResolutionResult> FindAsync(TicketLibraryStore store, string sourceKey, string? text = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (sourceKey.Length is 0 or > 200) throw new InvalidDataException("Choisissez une fiche conservée pour chercher ses précédents.");
        if (text is { Length: > 300 }) throw new InvalidDataException("La recherche de précédents est limitée à 300 caractères.");
        ct.ThrowIfCancellationRequested();
        var source = await store.GetAsync(sourceKey, ct).ConfigureAwait(false) ?? throw new InvalidDataException("Ticket absent de la bibliothèque locale.");
        var manual = text is not null;
        var words = Words(manual ? text! : source.Seed.Title).OrderByDescending(word => word.Code).Take(MaximumTerms).ToList();
        var result = new TicketLibraryResolutionResult
        {
            SourceKey = source.Key, SourceTicket = source.Seed.Ticket, SourceTitle = source.Seed.Title, Installation = source.Installation,
            SourceContentConfirmed = TicketLibraryRules.IsContentConfirmed(source) && source.DetailComplete,
            Manual = manual, Terms = words.Select(word => word.Text).ToList()
        };
        if (words.Count == 0 || !manual && words.Count == 1 && !words[0].Code)
        {
            result.Message = manual ? "Ajoutez un symptôme, un équipement ou un code d’erreur distinctif."
                : "Le titre conservé contient trop peu de termes distinctifs. Précisez la recherche ci-dessous.";
            return result;
        }
        result.Available = true;
        var query = string.Join(' ', words.Select(word => word.Text));
        var found = await store.SearchAsync(new() { Text = query, Installation = source.Installation, ResolvedOnly = true, Limit = MaximumCandidates }, ct).ConfigureAwait(false);
        result.CandidatesFound = found.Total;
        var ranked = new List<Ranked>();
        foreach (var row in found.Rows)
        {
            ct.ThrowIfCancellationRequested(); result.CandidatesExamined++;
            if (row.Key == source.Key || row.Installation != source.Installation || !row.DetailsCurrent || !row.DetailComplete || row.StatusCode is not (5 or 6)) continue;
            var candidate = Rank(row, row.Citations, source.Seed.Category, words);
            if (Accept(candidate, manual, words.Count)) ranked.Add(candidate);
        }
        foreach (var preliminary in Order(ranked).Take(MaximumRecheckedDocuments))
        {
            ct.ThrowIfCancellationRequested(); result.DocumentsRechecked++;
            var snapshot = await store.ReadResolutionEvidenceAsync(preliminary.Ticket.Key, query, ct).ConfigureAwait(false);
            if (snapshot is null || snapshot.Ticket.Installation != source.Installation || snapshot.Ticket.Key == source.Key) continue;
            var candidate = Rank(snapshot.Ticket, snapshot.Citations, source.Seed.Category, words);
            if (!Accept(candidate, manual, words.Count)) continue;
            result.Matches.Add(new()
            {
                Key = candidate.Ticket.Key, Ticket = candidate.Ticket.Ticket, Title = candidate.Ticket.Title,
                Status = candidate.Ticket.Status, Category = candidate.Ticket.Category, ObservedAt = candidate.Ticket.ReadAt,
                TitleTerms = candidate.TitleTerms, ContentTerms = candidate.ContentTerms, SameCategory = candidate.SameCategory,
                Citations = snapshot.Citations.ToList()
            });
            if (result.Matches.Count == MaximumResults) break;
        }
        result.Limited = found.Total > result.CandidatesExamined || ranked.Count > result.Matches.Count;
        result.Message = result.Matches.Count == 0 ? "Aucun précédent confirmé ne partage assez de termes dans la portion examinée. Essayez des mots plus précis ou différents."
            : "Ces tickets partagent les termes indiqués. Vérifiez le contexte et les extraits avant de reprendre une solution.";
        return result;
    }

    private static readonly HashSet<string> QuestionWords = new(StringComparer.Ordinal)
    {
        "comment", "quel", "quelle", "quels", "quelles", "quoi", "pourquoi", "peux", "peut", "faire",
        "resoudre", "resolu", "regler", "trouve", "trouver", "solution", "precedent", "obtenir", "moi",
        "je", "ai", "me", "dois", "puis", "faut", "existe",
        "reparer", "parviens", "arrive", "manipulation", "fonctionne", "fonctionner", "fonctionnait",
        "correctif", "intervention", "tenter", "depanner", "retrouver", "etapes", "suivre", "lorsque", "lorsqu", "apres", "avant", "depuis", "chez", "collegue",
        // Words of a follow-up that point back at the conversation rather than at a symptom.
        "autre", "autres", "encore", "aussi", "alors", "plutot", "sinon", "ensuite", "pareil", "souci", "soucis", "marche", "marcher", "marchait", "voir", "montre", "cherche"
    };

    // « son » is most often « his » or « her », and says nothing. After an article, in « plus de son » or before what a sound does, it is the
    // sound of the computer. The word comes first in the pattern: a long ticket is then read as fast as before.
    private const string Sound = @"\bson\b(?:(?<=\b(?:le|du|un|aucun|quel|ce)\s+son)"
        + @"|(?<=\b(?:pas|plus|peu|sans|probl[eèé]mes?|soucis?|pannes?|coupures?|cartes?|qualit[eé]|sortie)\s+(?:de\s+)?son)(?=\s*(?:$|[^\s\p{L}\p{N}]|(?:dans|sur|avec|en|quand|lorsqu\w*|pendant|et|ni|depuis|du|des|au|aux|[aà]|chez|pour|c[oô]t[eé]|via|apr[eè]s|mais|alors|m[eê]me|sous|merci|svp)\b))"
        + @"|(?=\s+(?:ne|n['’]|qui|coup[eé]|absent|inexistant|inaudible|gr[eé]sill\w*|satur\w*|hach\w*|hs|ko)\b))";

    private static IEnumerable<Word> RelaisWords(string text) =>
        Words(Regex.Replace(Regex.Replace(text, @"\bmots?\s+de\s+passe\b", "mot-de-passe", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            Sound, "le-son", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    /// <summary>A term as GLPI is asked for it. GLPI looks for the exact text: an expression that this computer reads as one word is written with
    /// its spaces there.</summary>
    internal static string RelaisWritten(string term) => term.Equals("mot-de-passe", StringComparison.OrdinalIgnoreCase) ? "mot de passe" : term == "le-son" ? "de son" : term;

    internal static string RelaisTerms(string text) => string.Join(' ', RelaisWords(text).Where(w => !QuestionWords.Contains(w.Key))
        .OrderByDescending(w => w.Code).Take(MaximumTerms).Select(w => w.Text));

    // Closed families keep query expansion bounded and preserve product names and error codes.
    private static readonly Dictionary<string, string[]> RelaisVariants = new[]
    {
        new[] { "imprimer", "impression", "impressions", "imprimante", "imprimantes" },
        ["scanner", "scanneur", "numériser", "numérisation"], ["mail", "mails", "e-mail", "e-mails", "email", "emails", "courriel", "courriels", "messagerie"],
        ["écran", "écrans", "affichage", "moniteur"], ["wi-fi", "wifi"], ["téléphone", "téléphones", "téléphonie", "appel", "appels"],
        ["connexion", "connexions", "connecter", "connecte"], ["réseau", "réseaux"], ["fichier", "fichiers"],
        ["dossier", "dossiers"], ["partage", "partagé", "partagée", "partages", "partagés", "partagées"],
        ["accès", "accéder"], ["synchroniser", "synchronisation"], ["serveur", "serveurs"],
        ["clavier", "claviers"], ["ordinateur", "ordinateurs"], ["clé", "clés"],
        ["calendrier", "calendriers", "agenda"], ["licence", "licences", "license"], ["disque", "disques"],
        ["lecteur", "lecteurs"], ["carte", "cartes"], ["restaurer", "restauration", "récupérer", "récupération"],
        ["mot-de-passe", "mdp", "password"],
        ["audio", "le-son", "du-son", "plus-de-son", "pas-de-son", "aucun-son", "sonore", "sonores", "haut-parleur", "haut-parleurs"]
    }.SelectMany(forms => forms.Select(form => (Form: Normalize(form), Forms: forms)))
        .DistinctBy(entry => entry.Form).ToDictionary(entry => entry.Form, entry => entry.Forms, StringComparer.Ordinal);

    // Plural, feminine and infinitive endings fold in turn, so "imprimantes", "expirée", "expiré" or "redémarrer" and
    // "redémarré" meet. Each step is tried against the closed families before the next one.
    private static IEnumerable<string> RelaisStems(string key)
    {
        yield return key;
        if (key.Length > 4 && key[^1] is 's' or 'x') yield return key = key[..^1];
        for (var step = 0; step < 2 && key.Length > 4 && key[^1] == 'e'; step++) yield return key = key[..^1];
        if (key.Length > 5 && key.EndsWith("er", StringComparison.Ordinal)) yield return key[..^2];
        // Verbs in -ir meet their participle: "rétablir", "rétabli" and "rétablie" fold to one stem.
        else if (key.Length > 5 && key.EndsWith("ir", StringComparison.Ordinal)) yield return key[..^2];
        else if (key.Length > 5 && key[^1] == 'i') yield return key[..^1];
    }

    /// <summary>The comparison key of a normalized word: its closed family, otherwise its shortest stem.</summary>
    internal static string RelaisCanonical(string key)
    {
        var stem = key;
        foreach (var form in RelaisStems(key))
        {
            if (RelaisVariants.TryGetValue(form, out var forms)) return forms[0];
            stem = form;
        }
        return stem;
    }

    /// <summary>A passage must cover every term. Only the existing closed families may substitute for a literal.</summary>
    internal static string RelatedPassageQuery(IReadOnlyList<string> terms)
    {
        if (terms.Count < 2 || terms.Any(term => term.Any(char.IsDigit))) return "";
        var hasFamily = false;
        var expressions = new List<string>(terms.Count);
        foreach (var term in terms)
        {
            if (RelaisVariants.TryGetValue(Normalize(term), out var family))
            {
                expressions.Add("(" + string.Join(" OR ", RelaisFamilyForms(family).Select(TicketLibrarySearch.QuoteTerm)) + ")");
                hasFamily = true;
            }
            else expressions.Add(TicketLibrarySearch.QuoteTerm(term));
        }
        return hasFamily ? string.Join(" AND ", expressions) : "";
    }

    internal static string RelaisFts(string terms)
    {
        var words = RelaisWords(terms).ToArray();
        // Literal diagnostics take priority: synonyms can displace the very snippet containing the supplied error code.
        if (words.Any(word => word.Code)) return string.Join(" OR ", words.Select(word => Numeric(word.Text)
            ? TicketLibrarySearch.QuoteTerm(word.Text) : TicketLibrarySearch.MatchQuery(word.Text)));
        return string.Join(" OR ", words.SelectMany(RelaisFtsTerms).Concat(RelaisJoined(terms).Select(j => TicketLibrarySearch.QuoteTerm(j.Word))).Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The words that a typing mistake could make unknown, with the beginning they are searched by. A code, a name with a digit and
    /// the words of the closed families are left as they are.</summary>
    internal static IEnumerable<(string Word, string Stem)> RelaisSpellable(string text) => RelaisWords(text)
        .Where(w => !w.Code && w.Key.Length is >= 4 and <= 24 && w.Key.All(char.IsAsciiLetterLower) && !QuestionWords.Contains(w.Key))
        .Select(w => (w.Key, Stem: Normalize(RelaisCanonical(w.Key)))).Where(w => !RelaisVariants.ContainsKey(w.Stem));

    // Family forms stay literal. Another word of four letters or more also matches its plural and feminine forms.
    private static IEnumerable<string> RelaisFtsTerms(Word word)
    {
        var stem = RelaisCanonical(word.Key);
        if (RelaisVariants.TryGetValue(Normalize(stem), out var forms)) return RelaisFamilyForms(forms).Select(TicketLibrarySearch.QuoteTerm);
        return [stem.Length >= 4 && !Numeric(word.Text) ? "\"" + stem + "\"*" : TicketLibrarySearch.QuoteTerm(word.Text)];
    }

    // Expand only plural endings that the same comparison key already accepts.
    private static IEnumerable<string> RelaisFamilyForms(string[] forms) => forms.SelectMany(form => new[] { form, form + "s", form + "x" })
        .Where(form => RelaisCanonical(Normalize(form)) == forms[0]).Distinct(StringComparer.OrdinalIgnoreCase);

    private static bool Numeric(string word) => word.Any(char.IsDigit) && !word.Any(char.IsLetter);
    private static string WordText(string word) => word.Any(char.IsLetter) ? word.Replace(".", "", StringComparison.Ordinal) : word;

    private static readonly HashSet<string> RelaisSubjects = new(StringComparer.Ordinal) {
        "imprimer", "scanner", "mail", "écran", "wi-fi", "téléphone", "clavier", "ordinateur",
        "calendrier", "licence", "disque", "lecteur", "casque", "photocopieur", "vpn", "internet", "proxy",
        "windows", "linux", "macos", "outlook", "excel", "word", "teams", "chrome", "firefox", "sap", "citrix", "mot-de-passe"
    };
    private static readonly HashSet<string> RelaisSubjectKeys = RelaisSubjects.Select(subject => RelaisCanonical(Normalize(subject))).ToHashSet(StringComparer.Ordinal);

    /// <summary>One distinctive term of a question: its comparison key and the form the operator typed.</summary>
    internal sealed record RelaisTerm(string Key, string Text, bool Code)
    {
        /// <summary>The words that hold this one together with its neighbour, separated by a space.</summary>
        internal string Joined { get; init; } = "";
        /// <summary>What a person reads: an expression held as one word is shown as it is written.</summary>
        internal string Shown => Text switch { "le-son" => "son", "mot-de-passe" => "mot de passe", _ => Text };
        /// <summary>An error code or a named device, product or service: a ticket must be about it.</summary>
        public bool Subject => Code || RelaisSubjectKeys.Contains(Key);
        public bool Broad => Key is "réseau" or "serveur" or "restaurer";
    }

    internal static RelaisTerm[] RelaisQueryTerms(string text)
    {
        var joined = RelaisJoined(text);
        return RelaisWords(text).Where(w => !QuestionWords.Contains(w.Key))
            .GroupBy(w => RelaisCanonical(w.Key), StringComparer.Ordinal)
            .Select(g => new RelaisTerm(g.Key, g.First().Text, g.First().Code)
                { Joined = string.Join(' ', joined.Where(j => g.Any(w => j.First == w.Key || j.Second == w.Key)).Select(j => j.Word).Distinct()) })
            .OrderByDescending(t => t.Code).Take(MaximumTerms).ToArray();
    }

    // Three letters on each side, and letters only: a number, a code or a short word keeps its own form.
    private static bool Joins(string word) => word.Length >= 3 && word.All(char.IsLetter);

    /// <summary>What tickets may write as one word: « télé travail » and « télé-travail » are also « télétravail ». The rule comes from the
    /// KBZA memory. Nothing is joined in a question that names a code.</summary>
    internal static IReadOnlyList<(string Word, string First, string Second)> RelaisJoined(string text)
    {
        var words = Regex.Matches(text, WordPattern, RegexOptions.CultureInvariant).Select(m => (m.Index, End: m.Index + m.Length, Key: Normalize(m.Value))).ToList();
        var joined = new List<(string, string, string)>();
        if (words.Any(w => w.Key.Any(char.IsDigit) && w.Key.Any(char.IsLetter))) return joined;
        for (var i = 0; i < words.Count; i++)
        {
            var key = words[i].Key;
            if (key.Split('-') is [var left, var right] && Joins(left) && Joins(right)) joined.Add((left + right, key, key));
            if (i + 1 == words.Count || !string.IsNullOrWhiteSpace(text[words[i].End..words[i + 1].Index])) continue;
            var next = words[i + 1].Key;
            if (Joins(key) && Joins(next) && !new[] { key, next }.Any(w => StopWords.Contains(w) || QuestionWords.Contains(w))) joined.Add((key + next, key, next));
        }
        return joined;
    }

    /// <summary>Distinctive words of a text in reading order, folded like question terms. Stop words and repeats are dropped.</summary>
    internal static string[] RelaisContentWords(string text) => RelaisWords(text).Select(w => RelaisCanonical(w.Key)).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>The surface form of each distinctive word of a text, by comparison key, for labels shown to the operator.</summary>
    internal static Dictionary<string, string> RelaisForms(string text) => RelaisWords(text)
        .GroupBy(w => RelaisCanonical(w.Key), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Text is var form && form == "le-son" ? "audio" : form, StringComparer.Ordinal);

    internal static string RelaisNormalize(string text) => Normalize(text);

    /// <summary>Each word of a text with its position and comparison key, stop words included, to find where a passage
    /// names the terms of a question.</summary>
    internal static IEnumerable<(int Start, string Key)> RelaisPositions(string text) =>
        RelaisWordPositions(text).Select(p => (p.Start, p.Key));

    // Joined words need the whole normalized word before stemming or family matching.
    internal static IEnumerable<(int Start, string Word, string Key)> RelaisWordPositions(string text)
    {
        foreach (Match match in Regex.Matches(text, @"\bmots?\s+de\s+passe\b|(?<sound>" + Sound + ")|" + WordPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            var raw = WordText(match.Value);
            var word = match.Groups["sound"].Success ? "le-son" : raw.Any(char.IsWhiteSpace) ? "mot-de-passe" : Normalize(raw);
            if (word.Length is < 2 or > 64) continue;
            yield return (match.Index, word, RelaisCanonical(word));
        }
    }

    private static IOrderedEnumerable<Ranked> Order(IEnumerable<Ranked> candidates) => candidates
        .OrderByDescending(candidate => candidate.CodeCount).ThenByDescending(candidate => candidate.TitleTerms.Count)
        .ThenByDescending(candidate => candidate.TermCount).ThenByDescending(candidate => candidate.SameCategory)
        .ThenBy(candidate => candidate.Ticket.Key, StringComparer.Ordinal);

    private static bool Accept(Ranked candidate, bool manual, int words) => candidate.TermCount >= 2 || candidate.CodeCount > 0
        || manual && words == 1 && candidate.TermCount == 1;

    private static Ranked Rank(TicketLibrarySearchRow row, IEnumerable<TicketLibraryCitation> citations, string category, IReadOnlyList<Word> words)
    {
        var title = Words(row.Title).Select(word => word.Key).ToHashSet(StringComparer.Ordinal);
        var content = citations.Where(citation => citation.SectionKey != "index" && citation.Current)
            .SelectMany(citation => Words(citation.Excerpt)).Select(word => word.Key).ToHashSet(StringComparer.Ordinal);
        var titleTerms = words.Where(word => title.Contains(word.Key)).Select(word => word.Text).ToList();
        var contentTerms = words.Where(word => content.Contains(word.Key) && !title.Contains(word.Key)).Select(word => word.Text).ToList();
        var sameCategory = !string.IsNullOrWhiteSpace(category) && Normalize(category) == Normalize(row.Category);
        return new(row, titleTerms, contentTerms, sameCategory, words.Count(word => word.Code && (title.Contains(word.Key) || content.Contains(word.Key))));
    }

    private static IEnumerable<Word> Words(string text)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(text, WordPattern, RegexOptions.CultureInvariant))
        {
            var raw = WordText(match.Value);
            var word = Normalize(raw);
            if (word.Length is < 2 or > 64) continue;
            if (StopWords.Contains(word) || !seen.Add(word)) continue;
            yield return new(raw, word, raw.Any(char.IsDigit) && (raw.Any(char.IsLetter) || raw.Contains('.')));
        }
    }

    private static string Normalize(string text)
    {
        var normalized = new StringBuilder();
        foreach (var character in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark) normalized.Append(char.ToLowerInvariant(character));
        return normalized.ToString().Trim();
    }
}
