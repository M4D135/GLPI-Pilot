using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>A message that speaks to the memory: what it asks to keep, as a card to confirm, or what it asks to forget.</summary>
internal sealed record RelaisMemoryCommand(string Verb, string Kind = "", string Text = "", string Term = "", string Meaning = "")
{
    internal const string Keep = "retenir", Forget = "oublier", ForgetAll = "tout-oublier", List = "lister";

    /// <summary>Whether it is sure to speak to the memory. « Oublie le bac 2 » only is when something kept speaks of it.</summary>
    internal bool Certain { get; init; } = true;

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline;
    // A message that takes longer to read is asked like any other.
    private static Regex Form(string pattern) => new(pattern, Options, TimeSpan.FromSeconds(1));

    private const string Polite = @"^(?:(?:s['’]il (?:te|vous) pla[iî]t|stp|svp|ok|bon|bien|alors|aussi|et|merci de|peux[- ]tu|pouvez[- ]vous|tu peux|vous pouvez)[ ,]+)*";
    private const string Fill = @"(?: (?:bien|aussi|ceci|cela|[çc]a))";
    // « retiens que », « garde en mémoire que ». « Note que », « notez bien : »: « Note : » alone opens the description of a trouble.
    private static readonly Regex Keeping = Form(Polite + @"(?:(?:retiens|retenez|retenir|m[ée]morise[rz]?|souviens[- ]toi|souvenez[- ]vous|rappelle[- ]toi|rappelez[- ]vous|n['’]oublie[rz]? (?:pas|jamais)|gardez?(?: bien)? en m[ée]moire|[àa] retenir)"
        + Fill + @"*[ ,]*(?:que |qu['’] ?|de |d['’] ?|: ?)|(?<light>(?:notez?|prends note|prenez note|(?<!^)noter)(?:" + Fill + @"*[ ,]*(?:que |qu['’] ?)|" + Fill + @"+ ?: ?)))(?<text>.+)$");
    private static readonly Regex Requests = Form(@"^(?:(?:ok|bon|alors)[ ,]+)*(?:peux[- ]tu|pouvez[- ]vous|tu peux|vous pouvez)\b");
    private static readonly Regex Closing = Form(@"[ ,]+(?:s['’]il (?:te|vous) pla[iî]t|stp|svp|merci)[ .!]*$");
    // A question, whole or after what it is about: « …, comment faire ».
    private static readonly Regex Asking = Form(@"\? ?$|(?:^|[,;:.!\n] ?|\b(?:et|mais|donc) )(?:comment|pourquoi|que faire|quoi faire|qu['’]est|est[- ]ce|d['’]o[uù] vient|aide[rsz]?[- ]moi|que (?:dois|puis|peut)|peux[- ]tu|pouvez[- ]vous|que (?:veut|signifie)|c['’]est quoi|[çc]a veut dire quoi)\b");

    private const string Quote = @"[«""“]? ?", Unquote = @" ?[»""”]?";
    private const string House = @"(?:chez nous|chez moi|dans (?:notre|l['’]|la) ?(?:entreprise|soci[ée]t[ée]|service|bo[iî]te|maison|agence|structure)|pour nous|ici)";
    private const string Means = @"(?:veut dire|veulent dire|signifi(?:e|ent)|d[ée]sign(?:e|ent)|correspond(?:ent)? (?:[àa]|aux?)|[ée]quivaut (?:[àa]|aux?))";
    private const string Of = @"(?:de l['’] ?|d['’] ?|(?:de la|des|du|de) )";
    private static readonly Regex[] Words =
    [
        // « chez nous, la tour veut dire l’unité centrale », « la tour, chez nous, veut dire … », « X veut dire Y chez nous ».
        Form(@"^(?:" + House + @"[ ,]+(?:que )?)?(?:(?:quand on (?:dit|parle " + Of + @")|le (?:mot|terme|sigle)|l['’]expression) ?)?" + Quote + @"(?<term>[^?!.\n]{1,80}?)" + Unquote + @"(?:[ ,]+" + House + @")?[ ,]+(?<that>[çc]a |cela )?" + Means + @" " + Quote + @"(?<meaning>[^?\n]{1,120}?)" + Unquote + @"(?:[ ,]+" + House + @")?[ .!]*$"),
        // « quand on dit la tour, on parle de l’unité centrale », « … c’est l’unité centrale ».
        Form(@"^(?:" + House + @"[ ,]+)?(?:quand|si) on (?:dit|parle " + Of + @") ?" + Quote + @"(?<term>[^?!.,\n]{1,80}?)" + Unquote + @"[ ,]+(?:(?:on parle|il s['’]agit) " + Of + @"|c['’]est |on veut dire )" + Quote + @"(?<meaning>[^?\n]{1,120}?)" + Unquote + @"[ .!]*$"),
        // « chez nous, on appelle l’unité centrale « la tour » ».
        Form(@"^" + House + @"[ ,]+(?:on appelle|nous appelons) (?<meaning>[^?!.«""“\n]{1,120}?) ?[«""“] ?(?<term>[^?!.»""”\n]{1,80}?) ?[»""”][ .!]*$")
    ];
    private static readonly Regex OfTheHouse = Form(@"\b" + House + @"\b|^(?:quand|si) on (?:dit|parle)");
    private static readonly Regex Asks = Form(@"\? ?$|^(?:que|qu['’]est|quoi|comment|pourquoi|quel(?:le)?s?|est[- ]ce|c['’]est quoi|[çc]a|dis|dites|explique[rz]?|sais[- ]tu|savez[- ]vous|peux[- ]tu|pouvez[- ]vous|je|j['’]\w+)\b|\bce qu(?:e\b|['’])");
    private static readonly Regex Article = Form(@"^(?:(?:une|un|les|le|la|des|du|de la) |(?:de l|l)['’] ?)(?=\S)");
    // What opens a sentence about a trouble, and no word of the house.
    private static readonly Regex Speaks = Form(@"^(?:mon|ma|mes|ton|ta|tes|son|sa|ses|notre|nos|votre|vos|leurs?|je|tu|il|elle|on|nous|vous|ils|elles|[çc]a|cela|ce|cette|ces|quand|si|que|qui)\b|^(?:j|c|s|d|n|m|t|qu)['’]");
    private static readonly Regex NoMeaning = Form(@"^(?:quoi|rien|que|qui|qu['’]\w*)\b");
    private static readonly Regex Corrects = Form(@"^(?:(?:en fait|en r[ée]alit[ée]|correction|rectification|non) ?[,:] ?|(?:ce n['’]est|c['’]est) (?:pas|plus) .+?(?:,|\bmais\b) ?(?:c['’]est|mais)\b)");
    private static readonly Regex Correction = Form(@"^(?:en fait|en r[ée]alit[ée]|correction|rectification|non) ?[,:] ?");

    private static readonly Regex Everything = Form(Polite + @"(?:oublie[rz]?|effacez?|videz?) (?:tout(?:es? (?:la|ta|les|tes) (?:m[ée]moire|consignes|souvenirs))?|(?:ta|la|votre) m[ée]moire)(?: (?:ce que (?:tu sais|je t['’]ai (?:dit|demand[ée])|tu as retenu)|ta m[ée]moire))?[ .!]*$");
    private const string Link = @"(?: ?:| (?:sur|pour|des|du|de|[àa] propos d(?:es|u|e)|concernant|au sujet d(?:es|u|e))\b| d['’])? ?";
    private const string Own = @"(?:la|le|les|cette|ce|mes|tes|ta|vos|votre) ";
    private const string Kept = @"(?:consigne|correction|souvenir|vocabulaire)s?\b";
    // « oublie la consigne sur … », « oublie que … », « ne retiens plus ce que je t’ai dit sur … ».
    private static readonly Regex Forgetting = Form(Polite + @"(?:oublie[rz]?|ne retiens plus|ne retenez plus)(?: bien)? (?:(?:" + Own + Kept + @"|ce que (?:je t['’]ai|on t['’]a|tu as|vous avez|je vous ai) (?:dit|demand[ée](?: de retenir)?|retenu|not[ée])(?!\p{L}))"
        + Link + @"(?<text>.*)|(?:que |qu['’] ?)(?<text>.+))$");
    // The same words may be said of a ticket, a file or a word: only something kept that speaks of it makes it a request to the memory.
    private static readonly Regex Perhaps = Form(Polite + @"(?:(?:effacez?|supprimez?|oublie[rz]?) " + Own + @"(?:(?<kept>" + Kept + @")|(?:note|mot(?! de passe)|terme)s?\b(?! de passe))" + Link + @"(?<text>.*)|(?<bare>oublie[rz]? )(?<text>\S.{2,}))$");
    // « oublié mon mot de passe », typed without its accent, is a trouble and not a request to forget.
    private static readonly Regex Trouble = Form(@"^(?:mon|ma|mes|son|sa|ses|leurs?|notre|nos|votre|vos)\b|\b(?:mot de passe|mots de passe|mdp|password|code|codes|pin|identifiant|identifiants|login|session|badge|compte)\b|\? ?$");
    private static readonly Regex Listing = Form(Polite + @"(?:qu['’]? ?(?:as[- ]tu|avez[- ]vous|est[- ]ce que tu as|est[- ]ce que vous avez) (?:retenu|not[ée]|en m[ée]moire|m[ée]moris[ée])(?!\p{L})|(?:montre|affiche|montrez|affichez)(?:[- ]moi)? (?:ta|la|votre) m[ée]moire\b|que (?:sais|retiens)[- ]tu (?:de nos consignes|de nous)\b)[^?]*\??$");

    /// <summary>Reads a message by its words alone. Null when it does not speak to the memory.</summary>
    internal static RelaisMemoryCommand? Read(string message)
    {
        if (message.Length > 2000) return null;
        // A row of spaces, as a console writes them, is one.
        var text = string.Join('\n', message.Split('\n').Select(line => string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).Where(line => line.Length > 0));
        if (text.Length == 0) return null;
        try { return ReadLine(text); }
        catch (RegexMatchTimeoutException) { return null; }
    }

    private static RelaisMemoryCommand? ReadLine(string text)
    {
        if (Listing.IsMatch(text)) return new(List);
        if (Everything.IsMatch(text)) return new(ForgetAll);
        if (Keeping.Match(text) is { Success: true } keeping)
        {
            var said = Closing.Replace(keeping.Groups["text"].Value, "").Trim();
            // « Peux-tu retenir que … ? » asks to keep. Any other question is asked, and so is a long text that opens with « note que ».
            if (Requests.IsMatch(text)) said = said.TrimEnd('?', ' ');
            if (said.Length == 0 || Asking.IsMatch(said) || keeping.Groups["light"].Success && said.Length > RelaisMemoryThresholds.Text) return null;
            return Word(said, true) ?? new(Keep, Corrects.IsMatch(said) ? RelaisMemoryItem.Correction : RelaisMemoryItem.Instruction, Said(Correction.Replace(said, "")));
        }
        if (Word(text, false) is { } word) return word;
        if (Forgetting.Match(text) is { Success: true } forgetting)
            // « ce que je t’ai dit » alone asks for the list.
            return Bare(forgetting.Groups["text"].Value) is { Length: > 0 } sure ? new(Forget, Text: sure) : new(List);
        if (Perhaps.Match(text) is { Success: true } perhaps)
        {
            var said = Bare(perhaps.Groups["text"].Value);
            if (said.Length == 0) return perhaps.Groups["kept"].Success ? new(List) : null;
            return perhaps.Groups["bare"].Success && (Trouble.IsMatch(said) || RelaisMemoryRules.Words(said) is ["ca"] or ["cela"] or ["tout"]) ? null : new(Forget, Text: said) { Certain = false };
        }
        return null;

        static string Bare(string value) => Closing.Replace(value, "").Trim(' ', '«', '»', '"', '“', '”', '.', '!', '\n');
    }

    private static RelaisMemoryCommand? Word(string text, bool asked)
    {
        if (Asks.IsMatch(text) || Asking.IsMatch(text) || !asked && !OfTheHouse.IsMatch(text)) return null;
        foreach (var form in Words)
            if (form.Match(text) is { Success: true } match)
            {
                static string Bare(string value) => Article.Replace(value.Trim(' ', ',', '«', '»', '"', '“', '”'), "");
                string term = Bare(match.Groups["term"].Value), meaning = Bare(match.Groups["meaning"].Value);
                if (term.Length == 0 || meaning.Length == 0 || Speaks.IsMatch(term) || NoMeaning.IsMatch(meaning)) continue;
                // Said without « retiens », a word of the house is short: a longer row of words is a sentence.
                if (RelaisMemoryRules.Words(term).Length <= (asked ? 5 : match.Groups["that"].Success ? 2 : 3))
                    return new(Keep, RelaisMemoryItem.Vocabulary, $"« {term} » veut dire « {meaning} »", term, meaning);
            }
        return null;
    }

    private static string Said(string text) => text.Length == 0 ? text : char.ToUpper(text[0], System.Globalization.CultureInfo.InvariantCulture) + text[1..];
}
