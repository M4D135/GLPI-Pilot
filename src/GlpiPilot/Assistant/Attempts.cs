using System.Text.RegularExpressions;

namespace GlpiPilot.Assistant;

/// <summary>What a message says was already tried, and the remedies that did not help here. To propose them again, even as a general advice, is the
/// surest way to lose the person who asks.</summary>
internal sealed class Attempts
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;
    private static readonly Regex Clause = new(@"[.;:!?\n]+|,(?! (?:puis|et) )| mais | pourtant | cependant | et (?=(?:l[ea]s? |l['’]|je |j['’]|ils? |elles? |on |ça |cela |mon |ma |mes |son |sa |ses ))", Options | RegexOptions.IgnoreCase);
    // Read on a plain text: lower case, no accent.
    private static readonly Regex Tried = new(@"\bdeja\b(?! (?:arrive|eu|vu|signale|ouvert|le cas|connu))|\b(?:essaye|teste|tente)[es]?s?\b|\bsans (?:aucun )?(?:effet|succes|resultat|amelioration|changement)\b"
        + @"|\b(?:n'a|ne|n'ont|n'y) (?:\w+ )?(?:rien (?:change|donne|fait)|change rien|fait rien|donne rien|fait)\b|\bmalgre\b|\bmeme apres\b|\bapres (?:avoir|un|une|le|la|les)\b"
        + @"|\b(?:j'ai|on a|nous avons|ils ont|il a|elle a) (?:\w+ ){0,2}(?:re(?:demarr|install|lanc|branch|connect|mis|creer|cree|configur|initialis|par)|desinstall|vid|purg|chang|remplac|debranch|nettoy|coup|eteint|ferm|desactiv|activ|mis a jour|supprim|modifi|verifi)\w*",
        Options);
    // What is still to be done, or was not done, is no attempt: « il faudra remplacer la carte », « le câble n'a pas été changé ».
    private static readonly Regex Ahead = new(@"\b(?:faudra|faudrait|prevu|prevoit|pas encore|voir (?:avec|pour|si)|n'a pas ete|n'ont pas ete|reste a)\b"
        // « Je n'ai pas essayé de redémarrer » neither. « Cela n'a pas changé le problème » is one.
        + @"|\b(?:pas|jamais) (?:pu |ose |su |voulu |pense a )?(?:(?:essaye|teste|tente|verifi|control|redemarr|reinstall|desinstall|install|relanc|reconnect|remplac|nettoy|vid|purg|supprim|branch|debranch|rebranch|touch|mis a jour)\w*|fait (?:la|le|les) |change (?:de |d'|(?:le|la|les|mon|ma|mes) (?!probleme|souci|situation|resultat)))", Options);
    // In what somebody else wrote in the ticket, also what is asked, proposed or only supposed.
    private static readonly Regex Supposed = new(@"\b(?:a (?:remplacer|changer|faire|prevoir|tester|reinstaller|verifier)|propose|passerons|allons|irons|pourra|sera|seront|si (?:le|la|les|cela|ca|rien)|pas ete)\b", Options);
    // « J'ai changé le tambour, impression correcte » tells a remedy that holds: it is worth proposing.
    private static readonly Regex Worked = new(@"\b(?:ok|corrects?|correctes?|remarchent?|refonctionnent?|resolue?s?|regles?|fonctionnent? (?:a nouveau|de nouveau|bien|mieux|maintenant|correctement|normalement)|(?:c'est|tout est) (?:bon|ok|regle|resolu)|plus (?:de|d') ?\w+ (?:depuis|ensuite)|rentre dans l'ordre)\b(?! (?:apres|avant))|, plus (?:de|d'|aucune?) ?\w+$", Options);
    private static readonly Regex Sentence = new(@"(?<=[.!?])\s+|\n+", Options);
    // Said of anything: alone, these words name no gesture.
    private static readonly HashSet<string> Common = new((
        "vérifier contrôler tester essayer effectuer procéder aller rendre utiliser suivre appliquer permettre fonctionner marcher résoudre régler corriger confirmer regarder"
        + " problème cas ticket solution possible correctement utilisateur personne poste ordinateur machine session panne erreur suite étape action nouveau complet simple ensuite pc plusieurs fois effet succès").Split(' ').Select(WordRoots.Of), StringComparer.Ordinal);

    // What a repair does. The thing it is done to tells one attempt from another: « l'imprimante » alone repeats none.
    private static readonly HashSet<string> Actions = new((
        "nettoyer redémarrer réinstaller installer désinstaller relancer arrêter vider purger remplacer brancher débrancher rebrancher connecter déconnecter reconnecter activer désactiver réactiver"
        + " réinitialiser recréer reconfigurer configurer réparer supprimer modifier mettre remettre couper éteindre débloquer déverrouiller réencoder recalibrer").Split(' ').Select(WordRoots.Of), StringComparer.Ordinal);
    private static readonly string On = WordRoots.Of("rallumer"), Off = WordRoots.Of("éteindre"), Restart = WordRoots.Of("redémarrer");
    // How an attempt ended, not what it was: « n'a rien donné ».
    private static readonly HashSet<string> Outcome = new("rien donner résultat amélioration".Split(' ').Select(WordRoots.Of), StringComparer.Ordinal);

    /// <summary>The part of the words of a gesture that the message must have said of an attempt.</summary>
    private const double Known = .8;
    private readonly List<HashSet<string>> _tried = [];

    /// <param name="steps">What the follow-ups of the ticket in hand tell, one by one.</param>
    /// <param name="rejected">The solutions that its requester refused.</param>
    internal Attempts(string message, IEnumerable<string>? refused = null, IEnumerable<string>? steps = null, IEnumerable<string>? rejected = null)
    {
        void Read(string text)
        {
            foreach (var clause in Clause.Split(text.Replace('\u00a0', ' ')))
                if (WordRoots.Plain(clause) is var plain && Tried.IsMatch(plain) && !Ahead.IsMatch(plain) && WordRoots.In(clause) is { Count: > 0 } roots)
                {
                    roots.ExceptWith(Common);
                    if (roots.Count > 0) _tried.Add(roots);
                    // « Éteint puis rallumé » is a restart.
                    if (roots.Contains(On)) _tried.Add([.. roots.Where(root => root != On && root != Off), Restart]);
                }
        }
        Read(message);
        foreach (var done in (steps ?? []).SelectMany(Done)) Read(done);
        foreach (var done in (rejected ?? []).SelectMany(Done))
            if (WordRoots.In(done) is { Count: > 0 } roots && roots.Any(root => !Common.Contains(root))) _tried.Add(roots);
        _tried.AddRange((refused ?? []).Select(WordRoots.In).Where(roots => roots.Count > 0));
    }

    private static IEnumerable<string> Done(string text) => Sentence.Split(text.Replace('\u00a0', ' ')).Where(sentence => sentence.Trim() is { Length: > 0 } said && !said.EndsWith('?')
        && WordRoots.Plain(said).TrimEnd('.', '!', ' ') is var plain && !Ahead.IsMatch(plain) && !Supposed.IsMatch(plain) && !Worked.IsMatch(plain));

    internal bool Any => _tried.Count > 0;

    /// <summary>What was said to be tried is told with the words of this gesture: « le badge a été réencodé » names « Réencodage du badge depuis l'accueil ».</summary>
    internal bool Names(string gesture)
    {
        var roots = WordRoots.In(gesture);
        return _tried.Any(tried => 2 * tried.Count(roots.Contains) > tried.Count);
    }

    /// <summary>This gesture tells an attempt again, what was done and to what, and nothing that is cited speaks of that thing: it was taken from the
    /// message, not from the ticket. « Le nettoyage du rouleau n'a rien donné », then « nettoyez le rouleau » lent to a ticket about a scanner.</summary>
    internal bool Repeats(IReadOnlySet<string> gesture, Func<string, bool> told) => _tried.Any(tried =>
    {
        var words = tried.Where(root => !Outcome.Contains(root)).ToList();
        var again = words.Where(gesture.Contains).ToList();
        return 2 * again.Count > words.Count && again.Any(Actions.Contains) && again.Any(root => !Actions.Contains(root) && !told(root));
    });

    /// <summary>All that this gesture asks for was said to be tried. « Redémarrez le spouleur » is not: the message only speaks of the computer.</summary>
    internal bool Covers(string gesture)
    {
        if (_tried.Count == 0) return false;
        var roots = WordRoots.In(gesture);
        roots.ExceptWith(Common);
        return roots.Count > 0 && _tried.Any(tried => roots.Count(tried.Contains) >= Known * roots.Count);
    }
}
