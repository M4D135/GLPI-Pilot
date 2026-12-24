using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>What a sentence of a ticket tells: how the trouble shows, where it came from, what was done, how it was checked.</summary>
internal enum StudyPart { Sign, Cause, Gesture, Control }

/// <summary>One sentence, letter for letter as the ticket has it, and whether the requester or the service wrote it.</summary>
internal sealed record StudySentence(string Text, bool Told)
{
    /// <summary>What the rules of the application read in it. Null when it tells nothing worth keeping.</summary>
    internal StudyPart? Part { get; init; }
}

/// <summary>Cuts a solved ticket into the sentences that a card may copy. A sentence is copied whole or left out: hiding a name inside it would no
/// longer be what the ticket says. What GLPI keeps private, what names a person and what gives an address never gets this far.</summary>
internal static class StudySentences
{
    internal const int Longest = 500, Most = 25;
    private const int Shortest = 8;
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;

    // « M. » and « ex. » end no sentence.
    private static readonly Regex Between = new(@"(?<=[.!?…])(?<!\b(?:M|MM|Mr|Mme|Mlle|Dr|ex|cf|env|min|max|etc|tél|réf|n)\.)\s+|\s*[\r\n]+\s*", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Person = new(@"\b(?:M|MM|Mr|Mme|Mmes|Mlle|Dr|Me|[Mm]onsieur|[Mm]adame|[Mm]ademoiselle|[Dd]octeur|[Mm]aître)\b\.?\s+(?:[Ll]a\s+|[Ll]e\s+)?\p{Lu}", Options);
    private static readonly Regex Street = new(@"\b\d{1,4}\s*(?:bis|ter)?,?\s+(?:rue|avenue|av\.|boulevard|bd|place|chemin|impasse|allée|route|quai|cours|square)\b|\b\d{5}\s+\p{Lu}\p{L}", Options | RegexOptions.IgnoreCase);
    // Read on a plain text.
    private static readonly Regex Courtesy = new(@"^(?:bonjour|bonsoir|salut|hello|coucou|cher|chere|madame|monsieur|merci|cordialement|cdlt|cdt|bien a vous|bonne (?:journee|soiree|reception)|d'accord|ok merci|parfait|a bientot)\b", Options);
    private static readonly Regex Request = new(@"\?\s*$|\b(?:pouvez[- ]vous|pourriez[- ]vous|peux[- ]tu|aidez|aider|urgent|urgence|svp|s'il vous plait|besoin de votre|merci)\b", Options);
    private static readonly Regex Origin = new(
        @"\b(?:causes?|a cause d\w*|a l'origine|l'origine|cela vient|proven\w+|provien\w+|venai\w+ d\w*|du au?x?|due aux?|due a|dus a|dues a|en raison d\w*|parce qu\w*)\b"
        + @"|\b(?:etait|etaient|avait ete) (?:[a-z]+ )?(?:expire|sature|desactive|deconnecte|debranche|corrompu|verrouille|bloque|plein|obsolete|errone|perime|defectueu|coupe)\w*", Options);
    private static readonly Regex Checked = new(
        @"^(?:verifications?|verifiee?s?|controle?e?s?|testee?s?|tests?|validations?|validee?s?|confirmations?|confirmee?s?)\b|\b(?:teste|verifie|valide|controle|confirme)e?s? (?:avec|par|aupres|ok|sur|en presence)\b|\btests? (?:\w+ )?(?:ok|concluants?|reussis?)\b"
        + @"|\b(?:fonctionne|fonctionnent|marche|marchent|imprime|s'ouvre|se connecte) (?:de nouveau|a nouveau|correctement|normalement|bien|maintenant|parfaitement)\b|\b(?:retabli|operationnel)\w*\b", Options);

    /// <summary>The sentences of one ticket, in the order in which it tells them. None when its solution itself is kept private.</summary>
    internal static List<StudySentence> Of(SolvedCase ticket)
    {
        var rows = ticket.Document.Detail?.Sections.Where(section => section.Kind == "timeline").SelectMany(section => section.Data.Rows).Where(row => row.Length > 3).ToList() ?? [];
        if (rows.Any(row => TicketLibrarySearch.IsWithheld(row) && (row[0] == "Solution" || row[3].Trim() == ticket.Remedy))) return [];
        var people = People(rows);
        var withheld = rows.Where(TicketLibrarySearch.IsWithheld).Select(row => row[3]).ToList();
        var found = new List<StudySentence>();
        void Add(string text, bool told, bool done)
        {
            foreach (var sentence in Cut(text))
                // The same words in a private follow-up: nothing tells which of the two may be repeated.
                if (found.All(known => known.Text != sentence) && Repeatable(sentence, people) && !withheld.Any(hidden => hidden.Contains(sentence, StringComparison.Ordinal)))
                    found.Add(new(sentence, told) { Part = Read(sentence, told, done) });
        }
        Add(Original(RelaisTicketView.Description(ticket.Document), ticket.Problem), told: true, done: false);
        Add(ticket.Remedy, told: false, done: true);
        foreach (var row in rows.Where(row => row[0] is "Suivi" or "Tâche" && !TicketLibrarySearch.IsWithheld(row) && row[3].Trim() != ticket.Remedy))
            Add(row[3], told: false, RelaisHistoryProof.Completed(row[3]));
        return found;
    }

    // The description is read with plain spaces: what is copied keeps the ones that the ticket has.
    private static string Original(string written, string read)
    {
        var at = read.Length == 0 ? -1 : written.Replace('\u00a0', ' ').IndexOf(read, StringComparison.Ordinal);
        return at < 0 ? "" : written.Substring(at, read.Length);
    }

    private static IEnumerable<string> Cut(string text) => Between.Split(text).Select(part => part.Trim().TrimStart('-', '•', '*', '·', '–').TrimStart()).Where(part => part.Length is >= Shortest and <= Longest);

    // The names that GLPI gives to the authors of the lines, without the words that name a function.
    private static HashSet<string> People(IEnumerable<string[]> rows) => rows.SelectMany(row => Regex.Matches(row[2], @"\p{L}{3,}", RegexOptions.CultureInvariant).Select(match => WordRoots.Plain(match.Value)))
        .Where(word => word is not ("technicien" or "technicienne" or "demandeur" or "demandeuse" or "utilisateur" or "support" or "service" or "informatique" or "assistance" or "synthetique" or "systeme" or "glpi")).ToHashSet(StringComparer.Ordinal);

    private static bool Repeatable(string sentence, IReadOnlySet<string> people) =>
        RelaisBench.Mask(sentence) == sentence && RelaisMemorySecrets.Found(sentence) is null && !Safeguards.Calm(sentence).Ordered && !Person.IsMatch(sentence) && !Street.IsMatch(sentence)
        && !Courtesy.IsMatch(WordRoots.Plain(sentence)) && !Regex.Matches(sentence, @"\p{Lu}\p{L}{2,}", RegexOptions.CultureInvariant).Any(word => people.Contains(WordRoots.Plain(word.Value)));

    /// <summary>What the application reads by itself in a sentence, from who wrote it and from its form.</summary>
    private static StudyPart? Read(string sentence, bool told, bool done)
    {
        var plain = WordRoots.Plain(sentence);
        if (Request.IsMatch(plain) || WordRoots.In(sentence).Count < 2) return null;
        if (told) return StudyPart.Sign;
        if (Origin.IsMatch(plain)) return StudyPart.Cause;
        if (Checked.IsMatch(plain) && !Evidence.Denies(sentence)) return StudyPart.Control;
        return done && !Evidence.Denies(sentence) ? StudyPart.Gesture : null;
    }

    /// <summary>What a sentence may stand for, whoever chose it: the words of the requester only tell signs, and what failed or was only asked is no gesture.</summary>
    internal static bool May(StudySentence sentence, StudyPart part) => !Request.IsMatch(WordRoots.Plain(sentence.Text)) && part switch
    {
        StudyPart.Sign => sentence.Told,
        StudyPart.Cause => !sentence.Told,
        // The rules know whether the line that holds it tells something done; a model does not.
        StudyPart.Gesture => sentence.Part is StudyPart.Gesture or StudyPart.Control,
        _ => !sentence.Told && !Evidence.Denies(sentence.Text)
    };
}
