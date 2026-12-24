using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GlpiPilot.Assistant;

/// <summary>The root of a French word, so that what a ticket records (« réinstallation du pilote ») meets what an answer asks for
/// (« réinstallez le pilote »). It only compares two texts: it is never shown and never searched.</summary>
internal static class WordRoots
{
    // The longest endings first. What is left must still tell one word from another: what does the work (« compteur », « connecteur ») is
    // another thing than the work (« compte », « connecter »), and keeps its ending.
    private static readonly (string Ending, int Least)[] Endings =
    [
        .. new[] { "issement", "ement" }.Select(ending => (ending, 3)),
        .. new[] { "ance", "ence", "able", "ible", "ique", "ive", "if", "ure", "ante", "ant" }.Select(ending => (ending, 4)),
        .. new[] { "age", "ation", "ition", "issez", "issent", "issant", "isse", "ion", "ee", "ez", "er", "ir", "e", "i" }.Select(ending => (ending, 3))
    ];
    // Nouns that end like an action and are none.
    private static readonly HashSet<string> Whole = new(StringComparer.Ordinal) { "partage", "message", "image", "usage", "passage", "page" };
    // The noun, the participle and the verb do not share their letters. Looked up whole first, then once the ending is gone.
    private static readonly Dictionary<string, string> Irregular = (
        "suppres=supprim mis=mettr met=mettr remis=remettr remet=remettr permis=permettr permet=permettr transmis=transmettr transmet=transmettr correct=corrig"
        + " connex=connect reconnex=reconnect deconnex=deconnect ouvert=ouvr rouvert=rouvr fermet=ferm reconstruct=reconstru reconstruis=reconstru redirect=redirig execu=execut"
        + " reduct=redu reduis=redu retrait=retir saisi=sais attribut=attribu reattribut=reattribu resolut=resolu pris=pren prend=pren prendr=pren repris=repren reprend=repren reprendr=repren"
        + " refair=refait eteint=eteindr eteign=eteindr extinct=eteindr extens=etend etendu=etend etendr=etend insert=inser choix=chois choi=chois essai=essai essa=essai"
        + " envoi=envoi envo=envoi renvoi=renvoi renvo=renvoi appui=appui appu=appui"
        // The same thing under another word.
        + " neuf=nouveau neuv=nouveau nouvel=nouveau remplac=chang effac=supprim")
        .Split(' ').Select(pair => pair.Split('=')).ToDictionary(pair => pair[0], pair => pair[1], StringComparer.Ordinal);
    // Words that carry no meaning of their own.
    private static readonly HashSet<string> Empty = new((
        "les des une aux ces ses son sur sous par pour avec sans dans chez vers entre lors lorsque quand que qui quoi dont est sont etait etaient ete etre avoir ait ont avez avait"
        + " vous votre vos nous notre nos ils elle elles lui leur leurs cette cet ceci cela tout tous toute toutes tres plus moins puis ensuite enfin aussi alors donc car mais afin ainsi"
        + " pas non oui encore deja toujours jamais meme autre autres peut peuvent pouvez doit doivent faut bien fait faire faites comme soit aucun aucune chaque quel quelle").Split(' '), StringComparer.Ordinal);

    /// <summary>Lower case, without accents, with the same quotes and the same spaces everywhere.</summary>
    internal static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        foreach (var character in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            plain.Append(character switch
            {
                '’' or '‘' or '`' or '´' => '\'', '«' or '»' or '“' or '”' => '"', '‐' or '‑' or '–' or '—' => '-', '‹' => '<',
                _ => char.IsWhiteSpace(character) ? ' ' : char.ToLowerInvariant(character)
            });
        }
        return Regex.Replace(plain.ToString(), " {2,}", " ", RegexOptions.CultureInvariant).Trim();
    }

    internal static string Of(string word)
    {
        word = Plain(word);
        if (Irregular.TryGetValue(word, out var known)) return known;
        if (word.Length < 4 || word.Any(char.IsDigit)) return word;
        if (word.Length > 4 && word[^1] is 's' or 'x') word = word[..^1];
        if (Whole.Contains(word)) word = word[..^1];
        else
            foreach (var (ending, least) in Endings)
                if (word.EndsWith(ending, StringComparison.Ordinal) && word.Length - ending.Length >= least) { word = word[..^ending.Length]; break; }
        if (word.EndsWith("ionn", StringComparison.Ordinal) && word.Length > 6) word = word[..^4];
        if (word.EndsWith("ific", StringComparison.Ordinal)) word = word[..^1];
        else if (word.EndsWith("qu", StringComparison.Ordinal)) word = word[..^2] + "c";
        else if (word.EndsWith("gu", StringComparison.Ordinal)) word = word[..^1];
        if (word[^1] == 'y') word = word[..^1] + "i";
        if (word.Length > 3 && word[^1] == word[^2]) word = word[..^1];
        return Irregular.GetValueOrDefault(word, word);
    }

    private static readonly Regex Word = new(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>The roots of the words that mean something in a text.</summary>
    internal static HashSet<string> In(string text) => Word.Matches(Plain(text)).Select(match => match.Value)
        .Where(word => word.Length >= 3 && !Empty.Contains(word)).Select(Of).ToHashSet(StringComparer.Ordinal);
}
