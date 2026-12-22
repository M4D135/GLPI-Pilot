using System.Text.RegularExpressions;

namespace GlpiPilot.Assistant;

/// <summary>What a message says was already tried. To propose it again is the surest way to lose the person who asks.</summary>
internal sealed class Attempts
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private static readonly Regex Clause = new(@"[.;:!?\n]+|,(?! (?:puis|et) )| mais | pourtant | cependant | et (?=(?:l[ea]s? |l['’]|je |j['’]|ils? |elles? |on |ça |cela |mon |ma |mes |son |sa |ses ))", Options | RegexOptions.IgnoreCase);
    // Read on a plain text: lower case, no accent.
    private static readonly Regex Tried = new(@"\bdeja\b(?! (?:arrive|eu|vu|signale|ouvert|le cas|connu))|\b(?:essaye|teste|tente)[es]?s?\b|\bsans (?:aucun )?(?:effet|succes|resultat|amelioration|changement)\b"
        + @"|\b(?:n'a|ne|n'ont|n'y) (?:\w+ )?(?:rien (?:change|donne|fait)|change rien|fait rien|donne rien|fait)\b|\bmalgre\b|\bmeme apres\b|\bapres (?:avoir|un|une|le|la|les)\b"
        + @"|\b(?:j'ai|on a|nous avons|ils ont|il a|elle a) (?:\w+ ){0,2}(?:re(?:demarr|install|lanc|branch|connect|mis|creer|cree|configur|initialis|par)|desinstall|vid|purg|chang|remplac|debranch|nettoy|coup|eteint|ferm|desactiv|activ|mis a jour|supprim|modifi|verifi)\w*",
        Options);
    // Said of anything: alone, these words name no gesture.
    private static readonly HashSet<string> Common = new((
        "vérifier contrôler tester essayer effectuer procéder aller rendre utiliser suivre appliquer permettre fonctionner marcher résoudre régler corriger confirmer regarder"
        + " problème cas ticket solution possible correctement utilisateur personne poste ordinateur machine session panne erreur suite étape action nouveau complet simple ensuite pc plusieurs fois effet succès").Split(' ').Select(WordRoots.Of), StringComparer.Ordinal);

    /// <summary>The part of the words of a gesture that the message must have said of an attempt.</summary>
    private const double Known = .8;
    private readonly List<HashSet<string>> _tried = [];

    internal Attempts(string message)
    {
        foreach (var clause in Clause.Split(message.Replace('\u00a0', ' ')))
            if (Tried.IsMatch(WordRoots.Plain(clause)) && WordRoots.In(clause) is { Count: > 0 } roots)
            {
                roots.ExceptWith(Common);
                if (roots.Count > 0) _tried.Add(roots);
            }
    }

    internal bool Any => _tried.Count > 0;

    /// <summary>All that this gesture asks for was said to be tried. « Redémarrez le spouleur » is not: the message only speaks of the computer.</summary>
    internal bool Covers(string gesture)
    {
        if (_tried.Count == 0) return false;
        var roots = WordRoots.In(gesture);
        roots.ExceptWith(Common);
        return roots.Count > 0 && _tried.Any(tried => roots.Count(tried.Contains) >= Known * roots.Count);
    }
}
