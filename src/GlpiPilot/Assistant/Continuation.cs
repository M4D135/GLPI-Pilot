using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>What a message does with the exchange before it. A page holds one problem: a message goes on with it, unless it clearly states another
/// one. « Ça ne marche pas » speaks of the first gesture proposed, unless it names another one or says that everything was tried.</summary>
internal sealed record Continuation(bool Continues)
{
    /// <summary>The answer did not help; none of its gestures did; it did, and nothing is left to search.</summary>
    internal bool Failed { get; private init; }
    internal bool Everything { get; private init; }
    internal bool Solved { get; private init; }
    /// <summary>A yes or a no, which says nothing without the question it answers.</summary>
    internal bool Brief { get; private init; }

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;
    // All are read on a plain text: lower case, no accent, one kind of apostrophe.
    private static readonly Regex Unhelped = new(
        @"\b(?:(?:marche|fonctionne|change|donne|regle|aide)(?:nt)?|suffi(?:t|sent)|resout|va) (?:toujours |encore |absolument |meme |vraiment )?(?:pas|rien|plus)\b"
        + @"|\b(?:n'a|a|n'ont|ont) (?:toujours |encore |absolument )?(?:pas|rien|plus) (?:\w+ )?(?:marche|fonctionne|suffi|change|donne|resolu|regle|aide)\b"
        + @"|\brien (?:n'y fait|ne (?:change|marche|fonctionne)|de (?:mieux|change|nouveau))\b|\btoujours (?:pareil|l[ea] meme|les memes|en panne|bloque\w*|pas|rien|ko)\b"
        + @"|\bmemes? (?:probleme|erreur|message|panne|souci|symptome|resultat|chose|blocage)s?\b|\b(?:probleme|erreur|panne|souci|message|blocage) (?:\w+ ){0,2}(?:persiste|revient|demeure|est (?:toujours|encore) la)\b"
        + @"|\b(?:pas|non) (?:mieux|resolue?|reglee?)\b|\bsans (?:succes|effet|resultat|amelioration|changement)\b|\baucune? (?:effet|changement|resultat|amelioration|difference|(?:\S+ ){0,4}(?:marche|fonctionne|suffi|change|aide)\w*)\b"
        + @"|\b(?:une |d')autres? (?:piste|solution|idee|option)s?\b|\bquoi d'autre\b|^(?:pareil|idem|toujours|aucune?)\b", Options);
    private static readonly Regex AllOfThem = new(@"\b(?:ai|a|avons|avez|ont) (?:deja )?tou[ts](?:es)? (?:deja )?(?:essaye|teste|tente|fait|suivi)|\btou(?:tes|s) (?:vos|ces|les|tes)\b|\baucune? (?:ne|n'a|des?|de ces|de vos|d'entre|piste|solution|proposition|geste)\b|\bles (?:deux|trois|quatre|cinq)\b", Options);
    // The message takes up what was just said, or adds to it.
    private static readonly Regex Tied = new(@"^(?:et |bon |ok |bah |ben |alors |mais |merci |desole )*(?:ca|cela|c'est|oui|non|nan|toujours|rien|pareil|idem|meme|aucune?|fait|(?:j'ai|on a|nous avons) (?:bien |deja )?(?:essaye|teste|tente|fait|suivi|tou[ts])|malheureusement|helas|apres (?:ca|cela)|ils?|elles?)\b"
        + @"|\b(?:aussi|egalement|non plus|en plus)\b", Options);
    private static readonly Regex Another = new(@"\b(?:autre|nouveau|nouvelle) (?:probleme|question|sujet|demande|souci|panne|incident)\b|\brien a voir\b|\bchange(?:r|ons)? de sujet\b", Options);
    // A whole request: something that does not work, a question, or something to do.
    private static readonly Regex States = new(@"\b(?:ne|n') ?\S+.{0,40}\b(?:pas|plus|rien)\b|\b(?:erreur|panne|impossible|probleme|souci|bug|bloque|plante|refuse|coupe|disparu|perdu|lente?|hs|ko)\w*\b", Options);
    private static readonly Regex Asks = new(@"^(?:bonjour |merci |et )?(?:comment|pourquoi|ou |quel\w*|combien|est-ce|peut-on|puis-je|peux-tu|pouvez-vous|qu'est-ce|existe|je (?:veux|voudrais|souhaite|cherche|dois)|j'aimerais|il (?:me|nous) faut|besoin d"
        + @"|(?:cre|install|ajout|supprim|chang|configur|activ|desactiv|ouvr|donn|mett|renouvel|remplac)(?:er|ez|ir|re|ation|ement|e)\b)", Options);
    private static readonly Regex AboutOutcome = new(@"\b(?:cela|ca|probleme|tout|est-ce)\b.*\b(?:suffi\w*|marche|fonctionne|regle|resolu|mieux|disparu|aide|change)\b|\b(?:maintenant|(?:a|de) nouveau) ?\?", Options);
    private static readonly Regex Settled = new(@"\b(?:c'est|tout est) (?:bon|ok|regle|resolu|reparti)\b|\b(?:ca|tout) (?:re)?(?:marche|fonctionne)(?: bien| maintenant| (?:a|de) nouveau)?$", Options);
    private static readonly Regex Yes = new(@"^(?:oui|ouais|yes|si|exact|tout a fait)\b", Options), No = new(@"^(?:non|nan|no|pas vraiment|pas du tout|toujours pas)\b", Options);

    internal static Continuation Read(string message, RelaisThread? thread)
    {
        if (thread is null) return new(false);
        var plain = WordRoots.Plain(message).Trim(' ', '.', '!');
        var unhelped = Unhelped.IsMatch(plain);
        if (Another.IsMatch(plain) || !Tied.IsMatch(plain) && Apart(message, plain, thread)) return new(false);
        // « Cela a-t-il suffi ? » is asked at the end of many answers, and a yes or a no is all that it needs.
        var outcome = thread.Problem is { Asked.Length: > 0 } problem && AboutOutcome.IsMatch(WordRoots.Plain(problem.Asked));
        var settled = !unhelped && plain.Length < 60 && Settled.IsMatch(plain);
        var failed = unhelped || outcome && !settled && No.IsMatch(plain);
        var brief = plain.Length < 40 && (Yes.IsMatch(plain) || No.IsMatch(plain));
        return new(true) { Failed = failed, Everything = failed && AllOfThem.IsMatch(plain), Solved = settled || !failed && outcome && brief, Brief = brief && !outcome };
    }

    /// <summary>The message stands by itself: a device or a program that nobody spoke of, with its own trouble, or a request that shares no word
    /// with what was said. An error code opens nothing: it is what was asked for.</summary>
    private static bool Apart(string message, string plain, RelaisThread thread)
    {
        var told = TicketLibraryResolutionService.RelaisContentWords(string.Join('\n', thread.Root, thread.Problem?.Told, thread.Text)).ToHashSet(StringComparer.Ordinal);
        if (States.IsMatch(plain) && TicketLibraryResolutionService.RelaisQueryTerms(message).Any(term => term is { Subject: true, Code: false } && !told.Contains(term.Key))) return true;
        var words = TicketLibraryResolutionService.RelaisContentWords(message);
        return Asks.IsMatch(plain) && words.Length > 1 && !words.Any(told.Contains);
    }
}
