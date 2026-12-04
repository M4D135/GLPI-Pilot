using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>A message that speaks to the memory: what it asks to keep, as a card to confirm, or what it asks to forget.</summary>
internal sealed record RelaisMemoryCommand(string Verb, string Kind = "", string Text = "", string Term = "", string Meaning = "")
{
    internal const string Keep = "retenir", Forget = "oublier", ForgetAll = "tout-oublier", List = "lister";

    /// <summary>Whether it is sure to speak to the memory. « Oublie le bac 2 » only is when something kept speaks of it.</summary>
    internal bool Certain { get; init; } = true;

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline;
    private const string Polite = @"^\s*(?:(?:s['’]il (?:te|vous) pla[iî]t|stp|svp|ok|bon|bien|alors|aussi|et|merci de|peux[- ]tu|pouvez[- ]vous|tu peux|vous pouvez|il faut)[ ,]+)*";
    // « retiens que », « note bien : », « n’oublie pas que », « garde en mémoire que ».
    private static readonly Regex Keeping = new(Polite + @"(?:(?:retiens|retenez|retenir|m[ée]morise[rz]?|souviens[- ]toi|souvenez[- ]vous|rappelle[- ]toi|rappelez[- ]vous|n['’]oublie[rz]? (?:pas|jamais)|gardez?(?: bien)? en m[ée]moire|[àa] retenir|pour m[ée]moire)"
        + @"(?:\s+(?:bien|aussi|ceci|cela|[çc]a))*\s*(?:,\s*)?(?:que\s+|qu['’]\s*|de\s+|d['’]\s*|:\s*)|(?:notez?|noter|prends note|prenez note)(?:\s+(?:bien|aussi|ceci|cela|[çc]a))*\s*(?:que\s+|qu['’]\s*|:\s*))(?<text>.+)$", Options);
    private static readonly Regex Requests = new(@"^\s*(?:(?:ok|bon|alors)[ ,]+)*(?:peux[- ]tu|pouvez[- ]vous|tu peux|vous pouvez)\b", Options);
    private static readonly Regex Closing = new(@"[ ,]+(?:s['’]il (?:te|vous) pla[iî]t|stp|svp|merci)\s*[.!]*\s*$", Options);

    private const string Quote = @"[«""“]?\s*", Unquote = @"\s*[»""”]?";
    private const string House = @"(?:chez nous|chez moi|dans (?:notre|l['’]|la) ?(?:entreprise|soci[ée]t[ée]|service|bo[iî]te|maison|agence|structure)|pour nous|ici)";
    private const string Means = @"(?:veut dire|veulent dire|signifi(?:e|ent)|d[ée]sign(?:e|ent)|correspond(?:ent)? [àa]|[ée]quivaut [àa])";
    private static readonly Regex[] Words =
    [
        // « chez nous, la tour veut dire l’unité centrale », « la tour, chez nous, veut dire … », « X veut dire Y chez nous ».
        new(@"^\s*(?:" + House + @"[ ,]+(?:que\s+)?)?(?:(?:quand on (?:dit|parle d[e'’])|le (?:mot|terme|sigle)|l['’]expression)\s+)?" + Quote + @"(?<term>[^?!.\n]{1,80}?)" + Unquote + @"(?:[ ,]+" + House + @")?[ ,]+(?:[çc]a\s+|cela\s+)?" + Means + @"\s+" + Quote + @"(?<meaning>[^?\n]{1,120}?)" + Unquote + @"(?:[ ,]+" + House + @")?\s*[.!]*\s*$", Options),
        // « quand on dit la tour, on parle de l’unité centrale », « … c’est l’unité centrale ».
        new(@"^\s*(?:" + House + @"[ ,]+)?(?:quand|si) on (?:dit|parle d[eu'’]?)\s+" + Quote + @"(?<term>[^?!.,\n]{1,80}?)" + Unquote + @"[ ,]+(?:on parle d[eu'’]\s*|c['’]est\s+|il s['’]agit d[eu'’]\s*|on veut dire\s+)" + Quote + @"(?<meaning>[^?\n]{1,120}?)" + Unquote + @"\s*[.!]*\s*$", Options),
        // « chez nous, on appelle l’unité centrale « la tour » ».
        new(@"^\s*" + House + @"[ ,]+(?:on appelle|nous appelons)\s+(?<meaning>[^?!.«""“\n]{1,120}?)\s*[«""“]\s*(?<term>[^?!.»""”\n]{1,80}?)\s*[»""”]\s*[.!]*\s*$", Options)
    ];
    private static readonly Regex OfTheHouse = new(@"\b" + House + @"\b|^\s*(?:quand|si) on (?:dit|parle)", Options);
    private static readonly Regex Asks = new(@"\?\s*$|^\s*(?:que|qu['’]est|quoi|comment|est-ce|c['’]est quoi|[çc]a)\s", Options);
    private static readonly Regex Article = new(@"^(?:le|la|les|un|une|des|du|de la|de l['’]|l['’])\s*(?=\S)", Options);
    private static readonly Regex Corrects = new(@"^\s*(?:(?:en fait|en r[ée]alit[ée]|correction|rectification|non)\s*[,:]\s*|(?:ce n['’]est|c['’]est) (?:pas|plus) .+?(?:,|\bmais\b) ?(?:c['’]est|mais)\b)", Options);

    private static readonly Regex Everything = new(Polite + @"(?:oublie[rz]?|effacez?|videz?)\s+(?:tout(?:es? (?:la|ta|les|tes) (?:m[ée]moire|consignes|souvenirs))?|(?:ta|la|votre) m[ée]moire)(?:\s+(?:ce que (?:tu sais|je t['’]ai (?:dit|demand[ée])|tu as retenu)|ta m[ée]moire))?\s*[.!]*\s*$", Options);
    private static readonly Regex Forgetting = new(Polite + @"(?:(?:oublie[rz]?|ne retiens plus|ne retenez plus|effacez?|supprimez?)\s+(?:bien\s+)?(?<what>(?:la|le|les|cette|ce|mes|tes|ta) (?:consigne|correction|note|souvenir|vocabulaire|mot(?!s? de passe)|terme)s?\b|ce que (?:je t['’]ai|on t['’]a|tu as|vous avez|je vous ai) (?:dit|demand[ée](?: de retenir)?|retenu|not[ée])|que|qu['’])"
        + @"\s*(?<link>(?:sur|pour|de|du|des|[àa] propos de|concernant|au sujet de|:|«|""|“)\s*)?(?<text>.*)|(?<bare>oublie[rz]?)\s+(?<text2>\S.{2,}))$", Options);
    // « oublié mon mot de passe », typed without its accent, is a trouble and not a request to forget.
    private static readonly Regex Trouble = new(@"^(?:mon|ma|mes|son|sa|ses|leurs?|notre|nos|votre|vos)\b|\b(?:mot de passe|mots de passe|mdp|password|code|codes|pin|identifiant|identifiants|login|session|badge|compte)\b|\?\s*$", Options);
    private static readonly Regex Listing = new(Polite + @"(?:qu['’]?\s?(?:as[- ]tu|avez[- ]vous|est[- ]ce que tu as|est[- ]ce que vous avez) (?:retenu|not[ée]|en m[ée]moire|m[ée]moris[ée])|(?:montre|affiche|montrez|affichez)(?:[- ]moi)? (?:ta|la|votre) m[ée]moire|que (?:sais|retiens)[- ]tu (?:de nos consignes|de nous))(?<text>[^?]*)\??\s*$", Options);

    /// <summary>Reads a message by its words alone. Null when it does not speak to the memory.</summary>
    internal static RelaisMemoryCommand? Read(string message)
    {
        var text = message.Trim();
        if (text.Length is 0 or > 2000) return null;
        if (Listing.IsMatch(text)) return new(List);
        if (Everything.IsMatch(text)) return new(ForgetAll);
        if (Keeping.Match(text) is { Success: true } keeping)
        {
            var said = Closing.Replace(keeping.Groups["text"].Value, "").Trim();
            // « Peux-tu retenir que … ? » asks to keep. Any other question is asked.
            if (Requests.IsMatch(text)) said = said.TrimEnd('?', ' ', '\u00A0', '\u202F');
            if (said.Length == 0 || said.EndsWith('?')) return null;
            return Word(said, true) ?? new(Keep, Corrects.IsMatch(said) ? RelaisMemoryItem.Correction : RelaisMemoryItem.Instruction, Said(Corrected(said)));
        }
        if (Word(text, false) is { } word) return word;
        if (Forgetting.Match(text) is { Success: true } forgetting)
        {
            var bare = forgetting.Groups["bare"].Success;
            var said = Closing.Replace((bare ? forgetting.Groups["text2"] : forgetting.Groups["text"]).Value, "").Trim(' ', '«', '»', '"', '“', '”', '.', '!', ' ');
            if (bare && (Trouble.IsMatch(said) || RelaisMemoryRules.Words(said) is { Length: 1 } and ["ca"] or ["cela"] or ["tout"])) return null;
            // « ce que je t’ai dit » alone asks for the list.
            return said.Length == 0 ? new(List) : new(Forget, Text: said) { Certain = !bare };
        }
        return null;
    }

    private static RelaisMemoryCommand? Word(string text, bool asked)
    {
        if (Asks.IsMatch(text) || !asked && !OfTheHouse.IsMatch(text)) return null;
        foreach (var form in Words)
            if (form.Match(text) is { Success: true } match)
            {
                static string Bare(string value) => Article.Replace(value.Trim(' ', ',', '«', '»', '"', '“', '”', ' '), "");
                string term = Bare(match.Groups["term"].Value), meaning = Bare(match.Groups["meaning"].Value);
                if (term.Length > 0 && meaning.Length > 0 && RelaisMemoryRules.Words(term).Length <= 5)
                    return new(Keep, RelaisMemoryItem.Vocabulary, $"« {term} » veut dire « {meaning} »", term, meaning);
            }
        return null;
    }

    private static string Corrected(string text) => Regex.Replace(text, @"^\s*(?:en fait|en réalité|en realite|correction|rectification|non)\s*[,:]\s*", "", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static string Said(string text) => text.Length == 0 ? text : char.ToUpper(text[0], System.Globalization.CultureInfo.InvariantCulture) + text[1..];
}
