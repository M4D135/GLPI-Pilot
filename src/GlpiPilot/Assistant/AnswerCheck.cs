using System.Globalization;
using System.Text.RegularExpressions;

namespace GlpiPilot.Assistant;

internal enum LineKind { Remedy, Advice, Question }

/// <summary>One line that may be shown, and the letters of the pieces that prove it.</summary>
internal sealed record CheckedLine(LineKind Kind, string Text, IReadOnlyList<char> Letters);

/// <summary>Reads what the model wrote, line by line as it comes, and keeps what its pieces prove. A line that does not hold loses the
/// sentence at fault, or goes away: it is never moved elsewhere as a general advice, and it never takes the rest of the answer with it.</summary>
internal sealed class AnswerCheck(CaseFile file, string message, Access access, Attempts attempts, string? typed = null, string asked = "")
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private static readonly Regex Marker = new(@"^\s*(?:[-•*–—]|\d{1,2}\s?[.)])\s+", Options);
    private static readonly Regex Letters = new(@"\s*[\[(]\s*([A-Z](?:\s*(?:,|et|/|;)\s*[A-Z])*)\s*[\])]", Options);
    private static readonly Regex Named = new(@"\b([Cc])as ([A-Z])\b", Options);
    private static readonly Regex Label = new(@"^(?:UTILES|R[ée]ponse|MESSAGE|EXEMPLE|CAS R[ÉE]SOLUS)\b\s*:?", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Sentence = new(@"(?<=[.!?;])\s+(?=[\p{Lu}«\d])", Options);
    // « Redémarrez l'imprimante, puis réinstallez le pilote » asks for two things. « Rebranchez-la », a verb alone or half a parenthesis say nothing, and
    // what follows a condition keeps it.
    private static readonly Regex Then = new(@"(?<!\b(?:si\s|s['’]il|lorsqu|quand\s).*|ez(?:,|\s+et)?)(?:(?:,?\s+et)?,?\s+(?:puis|ensuite)|,?\s+et)\s+(?=\p{L}{3,}ez\b(?!-(?:l|y\b|en\b)|\s*$))(?![^()]*\))",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    // What a text that stops too early had finished saying. The full stop of a version or of an address ends nothing.
    private static readonly Regex Ended = new(@"^.*(?:[.!?…](?=\s)|\])", Options);
    private static readonly Regex Imperative = new(@"(?<![\p{L}])(ne\s+|n['’])?(?:vous\s+)?(\p{L}{3,}ez)(?![\p{L}])", Options | RegexOptions.IgnoreCase);
    // What only a ticket or an article of the service could tell: an advice that says it passes for one.
    private static readonly Regex Reported = new(@"\b(?:chez vous|la derni[eè]re fois|dans (?:un|ce|le|les) (?:tickets?|cas)|d['’]apr[eè]s (?:un|le|les) (?:tickets?|cas)|d[ée]j[aà] (?:[ée]t[ée] )?r[ée]gl[ée]|articles?|(?:fiches?|notes?|documentations?) (?:du service|de la base))\b", Options | RegexOptions.IgnoreCase);
    // « Si le poste est neuf, installez… » : what the line supposes, before what it asks to do.
    private static readonly Regex Supposed = new(@"^(?:Si|S['’]ils?|Lorsque|Lorsqu['’]|Quand)\s*(.{3,200}?),\s*(?:alors\s+)?(?=(?:ne\s+|n['’])?\p{L}{3,}ez\b|il s['’]agit|c['’]est|le probl[eè]me vient)", Options | RegexOptions.IgnoreCase);
    private static readonly Regex Opening = new(@"^\p{Ll}[\p{L}'’]*\s+(?![/\\%-])", Options);
    // What was left around the letters once they are taken out.
    private static readonly Regex Loose = new(@"(?:\s*[,;])+\s*(?=$|[.!?…])|(?<=[.!?…])(?:\s*[,;.])+", Options);
    // What stays with a technician, whoever wrote it.
    private static readonly Regex Reserved = new(@"\b(?:regedit|registre|powershell|cmd|invite de commandes?|gpupdate|net user|bios|uefi|strat[ée]gies? de groupe|antivirus|pare-feu|mot de passe administrateur|session administrateur|d[ée]sinstall\w*|formate\w*)\b",
        Options | RegexOptions.IgnoreCase);

    // Verbs of any support, that no case needs to say.
    private static readonly HashSet<string> Neutral = new((
        "vérifier contrôler tester essayer effectuer procéder assurer demander aller rendre utiliser suivre appliquer faire permettre fonctionner marcher résoudre régler corriger confirmer regarder"
        + " problème cas ticket solution besoin nécessaire possible correctement utilisateur personne poste ordinateur machine concerné situation panne erreur suite étape action nouveau").Split(' ').Select(WordRoots.Of), StringComparer.Ordinal);
    private static readonly HashSet<string> Exemplary = WordRoots.In(AssistantPrompts.ExampleWords);
    // To do one where the case did the other undoes it.
    private static readonly (string One, string Other)[] Contraries = new[]
    {
        ("activer", "désactiver"), ("installer", "désinstaller"), ("ajouter", "supprimer"), ("ajouter", "retirer"), ("cocher", "décocher"), ("verrouiller", "déverrouiller"),
        ("bloquer", "débloquer"), ("autoriser", "interdire"), ("autoriser", "bloquer"), ("augmenter", "réduire"), ("augmenter", "diminuer"), ("chiffrer", "déchiffrer"),
        ("connecter", "déconnecter"), ("brancher", "débrancher"), ("inclure", "exclure"), ("afficher", "masquer"), ("monter", "démonter")
    }.Select(pair => (WordRoots.Of(pair.Item1), WordRoots.Of(pair.Item2))).ToArray();

    /// <summary>The part of the words a line adds to the message that its case must say.</summary>
    private const double Enough = .5;
    private const string Unnamed = "aucun cas cité", Retold = "déjà essayé, absent du cas";
    private const int MostRemedies = 6, MostAdvice = 3, LongestQuestion = 240, LongestAdvice = 320, Suspect = 1100;

    private readonly RemedyContext _context = new(typed ?? message, access);
    private readonly Evidence _message = new(message), _typed = new(typed ?? message);
    private readonly AlreadySaid _said = new(message, attempts, asked);
    private readonly List<char> _useful = [];
    private readonly List<CheckedLine> _lines = [];
    private readonly HashSet<char> _rejected = [];
    private readonly List<(string Text, string Reason)> _refused = [];
    /// <summary>The steps that name no case, until the next one names its own.</summary>
    private readonly List<string> _waiting = [];
    private int _read;
    private bool _chosen;

    /// <summary>The letters that the model kept, the closest first.</summary>
    internal IReadOnlyList<char> Useful => _useful;
    internal IReadOnlyList<CheckedLine> Lines => _lines;
    internal bool Rejected(char letter) => _rejected.Contains(letter);
    internal IReadOnlyList<(string Text, string Reason)> Refused => _refused;
    /// <summary>The limit of the model stopped this text: only its whole sentences were read.</summary>
    internal bool Cut { get; private set; }

    /// <summary>Reads the lines completed since the last call, and the last one too once the text is over: all of it, or its whole sentences when
    /// the text was cut. True when a line was kept.</summary>
    internal bool Read(string text, bool over = false, bool cut = false)
    {
        var before = _lines.Count;
        Cut |= cut;
        while (_read < text.Length)
        {
            var end = text.IndexOf('\n', _read);
            if (end < 0 && !over) break;
            var line = text[_read..(end < 0 ? text.Length : end)];
            _read = end < 0 ? text.Length : end + 1;
            // Stopped by its limit, a text ends in the middle of a sentence: half a remedy is worse than none. The short process does not tell.
            if (end < 0 && (cut || text.Length > Suspect && !Regex.IsMatch(line, @"[.!?\])»]\s*$", RegexOptions.CultureInvariant))) line = Ended.Match(line).Value;
            Take(line);
        }
        if (over) End();
        return _lines.Count > before;
    }

    private void End()
    {
        _refused.AddRange(_waiting.Select(line => (line, Unnamed)));
        _waiting.Clear();
        // « Fermez le fichier, puis : » announces steps. Without them, it says nothing.
        for (var index = _lines.Count - 1; index >= 0; index--)
        {
            if (_lines[index] is not { Kind: LineKind.Remedy } line || !line.Text.EndsWith(':')) continue;
            if (index + 1 < _lines.Count && _lines[index + 1] is { Kind: LineKind.Remedy } next && next.Letters.Intersect(line.Letters).Any()) continue;
            _refused.Add((line.Text, "annonce sans suite"));
            _rejected.UnionWith(line.Letters);
            _lines.RemoveAt(index);
        }
    }

    private void Take(string line)
    {
        line = Marker.Replace(line.Replace("**", "", StringComparison.Ordinal), "").Trim();
        if (line.Length == 0) return;
        var choice = AssistantPrompts.Useful.TrimEnd();
        if (!_chosen && line.StartsWith(choice, StringComparison.OrdinalIgnoreCase))
        {
            _chosen = true;
            foreach (Match letter in Regex.Matches(line[choice.Length..], @"\b[A-Z]\b", RegexOptions.CultureInvariant))
                if (file[letter.Value[0]] is not null && !_useful.Contains(letter.Value[0])) _useful.Add(letter.Value[0]);
            return;
        }
        if (Label.Match(line) is { Success: true } label) line = line[label.Length..].Trim();
        if (line.Length < 3) return;
        var advice = Prefixed(ref line, "CONSEIL");
        var question = Prefixed(ref line, "QUESTION");

        var cited = Letters.Matches(line).SelectMany(match => match.Groups[1].Value.Where(char.IsAsciiLetterUpper))
            .Concat(Named.Matches(line).Select(match => match.Groups[2].Value[0])).Distinct().Where(letter => file[letter] is not null).ToList();
        // Reject even a partial draft, but keep a safe original sheet eligible for display.
        if (!_context.Fits(line))
        {
            _refused.Add((line, "hors du contexte de la demande"));
            _rejected.UnionWith(cited);
            return;
        }
        if (question) { Ask(Begun(line)); return; }
        line = Begun(Loose.Replace(Named.Replace(Letters.Replace(line, ""), "ce $1as").Replace("ce Cas", "Ce cas", StringComparison.Ordinal), "").Trim());
        // Where the model kept no case, what it writes without a letter is its own knowledge.
        if (cited.Count == 0 && (advice || _chosen && _useful.Count == 0)) Advise(line);
        else Remedy(line, cited);
    }

    /// <summary>« CONSEIL : vérifiez… » : what follows a label begins a sentence. A command or a name in lower case keeps its letters.</summary>
    private static string Begun(string line) => Opening.IsMatch(line) ? char.ToUpper(line[0], CultureInfo.InvariantCulture) + line[1..] : line;

    private static bool Prefixed(ref string line, string word)
    {
        if (!line.StartsWith(word, StringComparison.OrdinalIgnoreCase)) return false;
        var colon = line.IndexOf(':');
        if (colon < 0 || colon > word.Length + 3) return false;
        line = line[(colon + 1)..].Trim();
        return true;
    }

    private bool Full => _lines.Count(kept => kept.Kind == LineKind.Remedy) >= MostRemedies;

    private void Remedy(string line, List<char> cited)
    {
        if (Full) return;
        var part = Part(line, cited);
        if (part.Text.Length == 0 && cited.Count == 0)
        {
            // A small model names its case once for several steps. A step that names none is read against the case of the step before it, else it
            // waits for the case of the next one: it is proven by the same words as if it had named it.
            if (_lines.LastOrDefault(kept => kept.Kind == LineKind.Remedy) is { } before) part = Part(line, before.Letters);
            if (part.Text.Length == 0) { _waiting.Add(line); return; }
        }
        var named = part.Text.Length > 0 ? part.Letters : cited;
        foreach (var waiting in _waiting)
            if (Part(waiting, named) is { Text.Length: > 0 } known) Keep(known); else _refused.Add((waiting, Unnamed));
        _waiting.Clear();
        // Letters alone name the case of the steps before them, and say nothing more.
        if (part.Text.Length > 0) Keep(part);
        else if (line.Length > 0)
        {
            _refused.Add((line, part.Fault));
            _rejected.UnionWith(cited);
        }
    }

    /// <summary>What these pieces prove of a line: all of it, else the sentences that hold, as long as one of them says something of the remedy. What was
    /// already tried goes away alone: the gesture told in the same breath stays.</summary>
    private (string Text, IReadOnlyList<char> Letters, string Left, string Fault) Part(string line, IReadOnlyList<char> cited)
    {
        var (text, letters, fault) = Proven(line, cited);
        if (text.Length > 0) return (text, letters, "", "");
        var sentences = Sentence.Split(line).SelectMany(sentence => Proven(sentence, cited).Fault == Retold ? Gestures(sentence) : [sentence]).ToArray();
        var kept = sentences.Length < 2 ? [] : sentences.Select(sentence => Proven(sentence, cited)).Where(part => part.Text.Length > 0).ToList();
        if (kept.Count == 0) return ("", [], line, fault);
        var proving = kept.SelectMany(part => part.Letters).Distinct().ToList();
        return cited.Count == 0 ? Part(line, proving) : (string.Join(' ', kept.Select(part => part.Text)), proving, string.Join(' ', sentences.Except(kept.Select(part => part.Text))), fault);
    }

    /// <summary>The gestures that one sentence asks for, each in its own sentence.</summary>
    private static IEnumerable<string> Gestures(string sentence) => Then.Split(sentence.TrimEnd('.'))
        .Select((part, index) => (index == 0 ? part : char.ToUpper(part[0], CultureInfo.InvariantCulture) + part[1..]) + (sentence.EndsWith('.') ? "." : ""));

    private void Keep((string Text, IReadOnlyList<char> Letters, string Left, string Fault) part)
    {
        if (part.Left.Length > 0) _refused.Add((part.Left, part.Fault));
        var letters = part.Letters;
        var text = Founded(part.Text, letters);
        if (attempts.Covers(text)) { _refused.Add((text, "déjà essayé")); _rejected.UnionWith(letters); return; }
        var roots = WordRoots.In(text);
        if (Full || _lines.Any(kept => kept.Kind == LineKind.Remedy && Alike(WordRoots.In(kept.Text), roots))) return;
        _lines.Add(new(LineKind.Remedy, text, letters));
    }

    /// <summary>The line without what it supposes, when neither its cases nor the message say it: the gesture is proven, the condition is invented.</summary>
    private string Founded(string text, IReadOnlyList<char> letters)
    {
        if (Supposed.Match(text) is not { Success: true } match) return text;
        var added = WordRoots.In(match.Groups[1].Value);
        added.ExceptWith(Neutral);
        added.ExceptWith(_message.Roots);
        var known = added.Count(root => letters.Any(letter => file[letter]!.Whole.Roots.Contains(root)));
        if (added.Count == 0 || known >= Enough * added.Count) return text;
        _refused.Add((match.Value, "condition sans preuve"));
        return char.ToUpper(text[match.Length], CultureInfo.InvariantCulture) + text[(match.Length + 1)..];
    }

    private static bool Alike(HashSet<string> one, HashSet<string> other)
    {
        var shared = one.Count(other.Contains);
        return shared >= .9 * Math.Max(one.Count, other.Count);
    }

    /// <summary>The text with the letters that prove it: those it cites, or the only other piece that says all of it. Empty when none does.</summary>
    private (string Text, IReadOnlyList<char> Letters, string Fault) Proven(string text, IReadOnlyList<char> cited)
    {
        var pieces = cited.Select(letter => file[letter]!).ToList();
        var fault = Fault(text, pieces);
        if (fault.Length == 0)
        {
            // A letter added for good measure proves nothing of the line.
            var roots = WordRoots.In(text);
            var telling = pieces.Where(piece => pieces.Count == 1 || roots.Any(root => !_message.Roots.Contains(root) && !Neutral.Contains(root) && piece.Settled.Roots.Contains(root))).ToList();
            return (text, (telling.Count > 0 ? telling : pieces).Select(piece => piece.Letter).ToList(), "");
        }
        foreach (var piece in file.Pieces.OrderBy(piece => _useful.IndexOf(piece.Letter) is >= 0 and var place ? place : 99))
            if (!cited.Contains(piece.Letter) && Orders(text).All(piece.Settled.Roots.Contains) && Fault(text, [piece]).Length == 0) return (text, [piece.Letter], "");
        return ("", [], fault);
    }

    /// <summary>What a text asks to do. A case that the model did not cite proves it only by saying the same action.</summary>
    private static IEnumerable<string> Orders(string text) => Imperative.Matches(text).Where(order => !order.Groups[1].Success).Select(order => WordRoots.Of(order.Groups[2].Value)).Where(verb => !Neutral.Contains(verb));

    /// <summary>Why these pieces do not prove this text; empty when they do.</summary>
    private string Fault(string text, IReadOnlyList<CasePiece> pieces)
    {
        if (pieces.Count == 0) return Unnamed;
        foreach (var term in ExactTerms.In(text))
            if (!Told(term) && !pieces.Any(piece => piece.Whole.Holds(term))) return "absent du cas : " + term;
        foreach (var name in ExactTerms.Names(text))
            if (!Says(_message, name) && !pieces.Any(piece => Says(piece.Whole, name))) return "nom absent du cas : " + name;
        if (access.PublishedOnly && Reserved.IsMatch(text)) return "réservé au technicien";
        var said = WordRoots.In(text);
        // The words of the message are believed below. Those of an attempt that failed are no context: they would lend it to the ticket.
        if (attempts.Repeats(said, root => pieces.Any(piece => piece.Whole.Roots.Contains(root)))) return Retold;
        foreach (var (one, other) in Contraries)
            foreach (var (written, settled) in new[] { (one, other), (other, one) })
                if (said.Contains(written) && !said.Contains(settled) && !pieces.Any(piece => piece.Settled.Roots.Contains(written)) && pieces.Any(piece => piece.Settled.Roots.Contains(settled)))
                    return "contraire du cas : " + written;
        foreach (var verb in Orders(text))
            if (pieces.Any(piece => piece.Settled.Denied.Contains(verb)) && !pieces.Any(piece => piece.Settled.Roots.Contains(verb) && !piece.Settled.Denied.Contains(verb)))
                return "sans effet dans le cas : " + verb;
        said.ExceptWith(Neutral);
        if (!said.Any(root => pieces.Any(piece => piece.Settled.Roots.Contains(root)))) return "ne dit rien du remède";
        var added = said.Where(root => !_message.Roots.Contains(root)).ToList();
        var known = added.Count(root => pieces.Any(piece => piece.Whole.Roots.Contains(root)));
        return known < Enough * added.Count ? $"{known} mots sur {added.Count} dans le cas" : "";
    }

    /// <summary>The message says it. Where a term leads somebody somewhere, only the person who asks is believed: the ticket in hand is written by anybody.</summary>
    private bool Told(string term) => _message.Holds(term) && (!ExactTerms.Leads(term) || _typed.Holds(term));

    private static bool Says(Evidence evidence, string name) => evidence.Holds(name) || evidence.Roots.Contains(WordRoots.Of(name));

    private void Advise(string line)
    {
        if (_lines.Count(kept => kept.Kind == LineKind.Advice) >= MostAdvice || line.Length > LongestAdvice) return;
        var fault = Copied(line) ? "recopié de l'exemple" : ExactTerms.In(line).FirstOrDefault(term => !Told(term)) is { } term ? "sans preuve : " + term
            : Reported.IsMatch(line) ? "se donne pour un cas" : access.PublishedOnly && Reserved.IsMatch(line) ? "réservé au technicien" : attempts.Covers(line) ? "déjà essayé" : "";
        if (fault.Length > 0) _refused.Add((line, fault)); else _lines.Add(new(LineKind.Advice, line, []));
    }

    /// <summary>Nothing proves an advice or a question: a small model that repeats the example of its instructions is only betrayed by its words.</summary>
    private bool Copied(string line) => WordRoots.In(line).Any(root => Exemplary.Contains(root) && !_message.Roots.Contains(root) && !file.Everything.Any(piece => piece.Roots.Contains(root)));

    private void Ask(string line)
    {
        var end = line.IndexOf('?');
        if (end >= 0) line = line[..(end + 1)];
        if (line.Length is < 6 or > LongestQuestion || _lines.Any(kept => kept.Kind == LineKind.Question)) return;
        var everything = file.Everything;
        if (ExactTerms.In(line).FirstOrDefault(term => !Told(term) && !everything.Any(piece => piece.Holds(term))) is { } term) { _refused.Add((line, "absent des cas : " + term)); return; }
        if (Copied(line)) { _refused.Add((line, "recopié de l'exemple")); return; }
        if (_said.Answers(line)) { _refused.Add((line, "le message y répond déjà")); return; }
        _lines.Add(new(LineKind.Question, Letters.Replace(line, "").Trim(), []));
    }
}
