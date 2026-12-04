using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

/// <summary>Whether the person asked for an action. The model words an action, and never chooses one: preparing it opens the ticket in the
/// GLPI session, so a text it read must not be enough. The message must order it, in a clause that starts with its verb or asks the
/// assistant for it, on that ticket, with that value. A question, a refusal, a condition or the words of someone else order nothing: the
/// person then writes the action, and nothing is lost but a sentence.</summary>
internal static class RelaisActionRequest
{
    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(200);
    private static Regex Of(string pattern) => new(pattern, Options, Limit);

    private const string Polite = @"(?:(?:bonjour|bonsoir|salut|hello|coucou|ok|oui|d'accord|bon|bien|parfait|super|alors|maintenant|donc|ensuite|et|puis|merci|stp|svp|s'il\s+(?:te|vous)\s+pla[iî]t)(?:[\s,!]+))*";
    // Said to the assistant, then its verb at once: « peux-tu me dire si… » asks for no action.
    private const string Ask = @"(?:(?:est-ce\s+que\s+)?(?:tu\s+(?:peux|pourrais|veux\s+bien)|vous\s+(?:pouvez|pourriez))|(?:peux|pourrais|veux)[-\s]tu(?:\s+bien)?|(?:pouvez|pourriez|voulez)[-\s]vous(?:\s+bien)?|merci\s+de|veuillez|je\s+(?:veux|voudrais|souhaite|souhaiterais)(?:\s+que\s+(?:tu|vous))?|j'aimerais(?:\s+que\s+(?:tu|vous))?)\s+(?:(?:stp|svp|maintenant)\s+)?";
    private static string Verb(string stem) => stem + "(?:e|es|er|ez)";

    /// <summary>The verbs of a kind, and what they must be about when the verb alone does not say it.</summary>
    private sealed record Kind(string Verbs, string About = "", string Alone = "");
    private static readonly Dictionary<string, Kind> Kinds = new(StringComparer.Ordinal)
    {
        ["status"] = new(Verb("ferm") + "|" + Verb("cl[oô]tur") + "|clos|clore|" + Verb("pass") + "|mets|mettre|mettez|mettes|" + Verb("chang") + "|" + Verb("modifi") + "|résous|résoudre", @"\bstatut\b", "chang|modifi"),
        ["followup"] = new(Verb("comment") + "|" + Verb("ajout") + "|" + Verb("publi") + "|écris|écrire|écrivez|mets|mettre", @"\b(?:suivi|commentaire)\b", "ajout|publi|écri|met"),
        ["task"] = new(Verb("ajout") + "|" + Verb("cré") + "|mets|mettre", @"\bt[âa]che\b", "."),
        ["solution"] = new(Verb("ajout") + "|" + Verb("document") + "|" + Verb("propos") + "|écris|écrire|mets|mettre", @"\bsolution\b", "."),
        ["priority"] = new(Verb("chang") + "|" + Verb("modifi") + "|" + Verb("pass") + "|mets|mettre|mettez|mettes", @"\bpriorit[ée]\b", "."),
        ["assignment"] = new(Verb("affect") + "|" + Verb("r?[ée]?assign") + "|" + Verb("attribu"))
    };
    private static readonly Dictionary<string, Regex> Orders = Kinds.ToDictionary(k => k.Key, k => Of(@"\G" + Polite + "(?:(?<ask>" + Ask + @")(?<it>(?:le|la)\s+|l')?)?(?<verb>" + k.Value.Verbs + @")(?<that>(?:-(?:le|la|moi|nous))*)(?=[\s.,;:!?]|$)"));
    private static readonly Regex AnyOrder = Of(@"\G" + Polite + "(?:" + Ask + @")?(?:r[ée]sum|montr|cherch|regard|v[ée]rifi|donn|affich|trouv|compt|expliqu|rappel|retrouv|" + string.Join("|", Kinds.Values.Select(k => "(?:" + k.Verbs + ")\\b")) + @"|lis\b|lire\b|ouvr|dis-moi|dites-moi)");
    private static readonly Regex Break = Of(@"[.!?;\n,]\s*|\s+(?<and>et|puis)\s+");
    private static readonly Regex End = Of(@"[.!?;\n,]|\s(?:et|puis)\s");
    private static readonly Regex Token = Of(@"\G\s*(?:(?<n>#?\d{1,20})(?![\p{L}\d])|(?<w>\p{L}+'?|[°º])|(?<s>\S))");
    private static readonly HashSet<string> Fillers = new(StringComparer.Ordinal)
    {
        "moi", "le", "la", "les", "l'", "d'", "un", "une", "de", "du", "des", "au", "à", "a", "sur", "dans", "pour", "en", "ce", "cet", "cette", "stp", "svp", "bien", "vite", "maintenant", "aussi", "nouveau", "nouvelle",
        "ticket", "incident", "demande", "fiche", "dossier", "n", "no", "°", "º", "numéro", "glpi", "suivi", "commentaire", "tâche", "tache", "solution", "priorité", "priorite", "statut"
    };
    private static readonly Regex Definite = Of(@"\b(?:ce|cet|cette|le|la|l'|du|au)\s*(?:ticket|incident|demande|fiche|dossier)\b");
    private static readonly Regex Courtesy = Of(@"s'il\s+(?:te|vous)\s+pla[iî]t");
    private static readonly Regex Condition = Of(@"\b(?:si|s'ils?|quand|lorsqu\w*|dès|sauf|sans|ou|avant|après|sinon|seulement|pas|jamais|ne|surtout|pourquoi|comment|combien|faut|possible)\b|\bn'");
    private static readonly Regex Reported = Of(@"\b(?:dit|disait|disent|écrit|écrivent|demandé|demandait|demande\s+(?:de|d'|à|que)|mails?|courriels?|messages?|texte|répond\w*|selon|voici|indique|précise|transmis|transmet|colle|cite|procédure|consigne)\b|\bd'après\b");
    private static readonly Regex Withdrawn = Of(@"\b(?:non|laisse\s+tomber|annule|oublie|attends|finalement|plutôt|en\s+fait)\b");

    internal static bool Asks(string message, PilotApplication.RelaisCommand command, string selected)
    {
        var text = message.Replace('’', '\'').Replace(' ', ' ').ToLowerInvariant();
        if (text.Length > 4000 || !Kinds.TryGetValue(command.Kind, out var kind) || text.IndexOfAny(['«', '»', '"', '“', '”', '`']) >= 0) return false;
        try { return Starts(text).Any(start => Asks(text, start, kind, command, selected)); }
        catch (RegexMatchTimeoutException) { return false; }
    }

    // A clause starts with the message, after a punctuation, and after « et » when what precedes it is an order too.
    private static IEnumerable<int> Starts(string text)
    {
        yield return 0;
        int segment = 0;
        foreach (Match cut in Break.Matches(text))
        {
            if (cut.Groups["and"].Success && !AnyOrder.Match(text, segment).Success) continue;
            yield return segment = cut.Index + cut.Length;
        }
    }

    private static bool Asks(string text, int start, Kind kind, PilotApplication.RelaisCommand command, string selected)
    {
        if (Orders[command.Kind].Match(text, start) is not { Success: true } order) return false;
        bool choice = command.Kind is "status" or "priority" or "assignment", asked = order.Groups["ask"].Success;
        int after = order.Index + order.Length;
        int end = End.Match(text, after) is { Success: true } stop ? stop.Index : text.Length;
        // « Fermer le ticket 42 ? » wonders; « tu peux le fermer ? » asks.
        int close = text.IndexOfAny(['.', '!', '?', '\n'], after);
        if (!asked && close >= 0 && text[close] == '?') return false;
        int from = start == 0 ? 0 : text.LastIndexOfAny(['.', '!', '?', '\n'], start - 1) + 1;
        string before = text[from..start], order_ = text[start..end], rest = text[end..], sentence = Courtesy.Replace(text[from..(close < 0 ? text.Length : close)], "");
        if (choice ? Condition.IsMatch(sentence) || Withdrawn.IsMatch(text) || Reported.IsMatch(text[..start]) || Reported.IsMatch(rest)
            : Condition.IsMatch(Courtesy.Replace(before, "")) || Withdrawn.IsMatch(text[..start]) || Reported.IsMatch(text[..start])) return false;
        var verb = order.Groups["verb"].Value;
        var said = choice ? order_ : text[start..];
        if (kind.Alone.Length > 0 && (kind.Alone == "." || Regex.IsMatch(verb, "^(?:" + kind.Alone + ")", Options)) && !Regex.IsMatch(text[after..Math.Min(text.Length, Math.Min(choice ? end : text.Length, after + 60))], kind.About, Options)) return false;

        // The target comes next, with nothing between but the words that introduce it, or the value itself.
        var values = choice ? DashboardService.Normalize(command.Value).Split(' ') : [];
        string target = "";
        for (int at = after; target.Length == 0 && at < (choice ? end : text.Length) && Token.Match(text, at) is { Success: true } token; at = token.Index + token.Length)
        {
            if (token.Groups["n"].Success) target = token.Groups["n"].Value.TrimStart('#').TrimStart('0');
            else if (!token.Groups["w"].Success || !Fillers.Contains(token.Groups["w"].Value) && !values.Contains(DashboardService.Normalize(token.Groups["w"].Value))) break;
        }
        if (target.Length == 0)
        {
            bool it = order.Groups["it"].Success || Regex.IsMatch(order.Groups["that"].Value, "-l[ea]", Options);
            if (!it && !Definite.IsMatch(text[after..Math.Min(text.Length, after + 60)])) return false;
            // « lis le ticket 42 et ferme-le » : the only ticket named, and that of the conversation when none is.
            var named = RelaisHarnessText.Mentions(text[..(choice ? text.Length : after)]).Select(m => m.Id).Distinct().ToList();
            if (named.Count > 1) return false;
            target = named.FirstOrDefault() ?? selected;
        }
        if (target.Length == 0 || target != (command.FromConversation ? selected : command.Id)) return false;
        if (!choice) return DashboardService.Normalize(command.Value) is { Length: > 0 } written && (" " + DashboardService.Normalize(said) + " ").Contains(" " + written + " ", StringComparison.Ordinal);
        // The states of GLPI are codes by now: each is said by its word.
        string[] words = command.Kind != "status" ? [DashboardService.Normalize(command.Value)] : command.Value switch
        {
            "6" => ["ferm", "clos", "clor", "clotur"], "5" => ["resol", "resou"], "4" => ["attente"], "3" => ["planifi"], "2" => ["attribu", "cours"], "1" => ["nouveau"], _ => [DashboardService.Normalize(command.Value)]
        };
        var clause = " " + DashboardService.Normalize(order_) + " ";
        return words.Any(word => word.Length > 0 && clause.Contains(" " + word, StringComparison.Ordinal));
    }
}
