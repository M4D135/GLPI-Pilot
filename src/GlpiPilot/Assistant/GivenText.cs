using System.Text.RegularExpressions;

namespace GlpiPilot.Assistant;

/// <summary>A message that orders a translation or a change, parted in the text and the order. A small model that reads both in one sentence answers the text
/// as a letter, or copies the order. Where one ends and the other begins must be plain: a message that leaves a doubt is handed over as it was typed.</summary>
internal sealed record GivenText(string Text, string Order)
{
    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(1);
    private const int LongestAfter = 100, LeastText = 2;
    private static readonly char[] Marks = [' ', '\n', '\r', '\t', '\u00a0', ',', '.', ';', ':', '!', '?', '-'];
    // « 14:30 » and « https:// » open no text.
    private static readonly Regex Sign = new("(?<![0-9]):(?!//)|:(?![0-9/])|[\\n«“\"]", Options, Longest);
    private static readonly Regex Begins = new(@"(?<=[.!?…]\s+|\n\s*|,\s*|;\s*)\S", Options, Longest);
    // What an order says beside its verb, its language and the name of the text. Once all this is taken out, nothing is left of a plain order.
    private static readonly Regex Plainly = new(@"\b[cdjlmnst]'|\b(?:ce|cet|cette|ces|son|sa|ses|leurs?|mon|ma|mes|ton|ta|tes|notre|nos|votre|vos|le|la|les|un|une|du|des|de|moi|nous|lui|ca|cela|ceci|tout|toute|entier|entierement|petite?s?|dernier|derniere|suivante?s?|ci-(?:dessous|apres|joint)|qui suit|textes?|phrases?|messages?|e-?mails?|mails?|courriels?|mots?|reponses?|lettres?|courriers?|notes?|annonces?|avis|passages?|extraits?|paragraphes?|brouillons?|erreurs?|traduction|pour (?=moi|nous)|svp|stp|s'il (?:te|vous) plait|please|merci|vite|juste|simplement|rapidement|et|en|vers|dans|a|au|aux|langue)\b|[^\w]", Options, Longest);
    private static readonly Regex Starts = new(@"(?<!\w)\w", Options, Longest);
    // Wishes that go with an order: « … en gardant les noms », « … sans changer le sens », « … en chinois simplifié ».
    private static readonly Regex Wish = new(@"^(?:simple|simplifie|traditionnel|soutenu|courant|bresilien|britannique|americain)\b|^(?:en (?!(?:panne|cours|cas|effet|raison|attente|pause)\b)|et |sans |avec |pour (?:un|une|le|la|les|l'|mon|ma|mes|nos|notre) |plus |moins |tres |de (?:maniere|facon) |que |qui |a (?:envoyer|afficher|coller)|d'un |d'une |du |de la |des )", Options, Longest);
    private static readonly Regex Wishes = new(@"^(?:garde|reste|sois|soyez|fais|faites|utilise|mets|ajoute|evite|enleve|retire|remplace|respecte|sans |avec |en (?:restant|gardant|style|moins|plus|une|deux|trois)\b|il (?:doit|faut|faudrait|s'agit)|elle doit|c'est (?:pour|un|une|trop)|je (?:veux|voudrais|dois)|j'(?:aimerais|ai besoin)|tu (?:peux|dois)|merci(?: d'avance| beaucoup)?[ .!]*$|stp\b|svp\b|surtout\b|attention a |le ton |pas (?:de|trop)\b)", Options, Longest);

    /// <summary>The two parts of this message, or null when it is better left whole.</summary>
    internal static GivenText? Of(TextRequest request, string message)
    {
        if (request is not { Kind: TextRequest.Translate or TextRequest.Change, OfDraft: false, Lacks: false }) return null;
        try { return Parted(message.Trim(), request.Kind == TextRequest.Translate); }
        catch (RegexMatchTimeoutException) { return null; }
    }

    private static GivenText? Parted(string message, bool translate)
    {
        var sign = Sign.Match(message);
        var before = sign.Success ? message[..sign.Index] : message;
        // The order, then the sign, then the text.
        if (sign is { Success: true, Index: > 0 } && Start(before, translate) is >= 0 and var from && Whole(before[from..], translate))
        {
            // « … ce mot : "panne" en italien »: what follows the quote belongs to the order.
            var rest = message[(sign.Value is ":" or "\n" ? sign.Index + 1 : sign.Index)..].TrimStart();
            if (rest.Length == 0 || rest[0] is not ('«' or '“' or '"')) return Of(rest, before[from..], translate);
            var close = rest.IndexOfAny(['»', '”', '"'], 1);
            if (close < 0) return Of(rest[1..], before[from..], translate);
            var after = rest[(close + 1)..].Trim(Marks);
            if (after.Length <= LongestAfter && !Sign.IsMatch(after)) return Of(rest[1..close], before[from..].TrimEnd(Marks) + (after.Length == 0 ? "" : " " + after), translate);
            // Several quotes after a colon are the text itself. After the order alone, nobody knows.
            return sign.Value is ":" or "\n" ? Of(rest, before[from..], translate) : null;
        }
        // The text between quotes, then the order.
        if (message.IndexOfAny(['«', '“', '"']) is >= 0 and var open && message.LastIndexOfAny(['»', '”', '"']) is var end && end > open)
        {
            var (text, order) = (message[(open + 1)..end], message[(end + 1)..].Trim(Marks));
            return order.Length > LongestAfter || text.AsSpan().IndexOfAny("«»“”\"") >= 0 || Start(order, translate) is not (>= 0 and var at) ? null : Of(text, order[at..], translate);
        }
        if (sign.Success && sign.Value != "\n") return null;
        // The order alone in the first sentence, or in the last one: the rest is the text.
        var first = Begins.Matches(message).Select(begin => begin.Index).Where(index => message[..index].TrimEnd()[^1] is not (',' or ';')).ToList();
        if (first.Count > 0 && Start(message[..first[0]], translate) == 0 && Whole(message[..first[0]], translate))
            return Wishes.IsMatch(WordRoots.Plain(message[first[0]..])) ? null : Of(message[first[0]..], message[..first[0]], translate);
        foreach (var index in Begins.Matches(message).Select(begin => begin.Index).Reverse())
            if (Orders(message[index..], translate) && Whole(message[index..], translate) && Start(message[..index], translate) < 0) return Of(message[..index].TrimEnd(' ', ',', ';', '\n', '\r', '\t'), message[index..], translate);
        return null;
    }

    /// <summary>Where the order begins in what stands before the text: « Un client m'a écrit. Traduis son message ». Negative when there is none.</summary>
    private static int Start(string part, bool translate) =>
        Orders(part, translate) ? 0 : Begins.Matches(part).Select(begin => begin.Index).FirstOrDefault(index => Orders(part[index..], translate), -1);
    private static bool Orders(string part, bool translate) => TextRequest.IsOrder(WordRoots.Plain(part).TrimEnd(Marks), translate);

    /// <summary>Nothing of the text is left in the order: « Traduis en anglais bonjour Paul, voici les horaires : … » begins its text before the sign.</summary>
    private static bool Whole(string order, bool translate)
    {
        var left = TextRequest.BesideOrder(WordRoots.Plain(order).Trim(Marks), translate).Trim(Marks);
        return Plainly.Replace(left, "").Length == 0 || Starts.Matches(left).Any(start => Wish.IsMatch(left[start.Index..]) && Plainly.Replace(left[..start.Index], "").Length == 0);
    }

    private static GivenText? Of(string text, string order, bool translate)
    {
        (text, order) = (text.Trim(' ', '\n', '\r', '\t', '\u00a0'), order.Trim(Marks));
        if (text.Length < LeastText || !text.Any(char.IsLetter)) return null;
        return new(text, translate ? Translation(order, text) : order);
    }

    /// <summary>The usual order is said in the same words every time, with the language that the person did not say.</summary>
    private static string Translation(string order, string text)
    {
        var plain = WordRoots.Plain(order).Trim(Marks);
        var tongue = TextRequest.TongueIn(plain) ?? (French(text) switch { true => "anglais", false => "français", _ => null });
        if (tongue is null || TextRequest.Tongues(plain) > 1) return order;
        return Plainly.Replace(TextRequest.BesideOrder(plain, true), "").Length == 0 ? "Traduis ce texte en " + tongue + "." : TextRequest.TongueIn(plain) is null ? order + ", en " + tongue + "." : order + ".";
    }

    // The small words of each language say which one it is. Those that two of them share count for both.
    private static readonly HashSet<string>[] Small =
    [
        .. new[]
        {
            "le la les un une des du de d l et est sont pas ne n que qui pour dans avec sur votre vos nous vous je j il elle on ce cette ces mon ma mes notre nos au aux plus en se s c a ete etre avoir ai avez avons bonjour merci par depuis mais ou donc sans tres tout tous",
            "the a an is are was were to of and in on for with your you we i he she it this that these my our not no be been have has do does don t at by from can please will since thank thanks hello when if or but as",
            "el la los las un una de del y en es son no que por para con su sus se me mi nos nuestro usted ustedes ha han ayer hoy desde gracias hola favor este esta esto muy pero lo al",
            "der die das ein eine und ist sind nicht ich sie wir mit fur von zu im in den dem des auf ihr ihre bitte danke hallo seit es war wird kann habe hat mein meine",
            "il lo la i gli le un una di del della e non che per con sono si mi ci da in al alla grazie buongiorno questo questa ho ha abbiamo vostro dal",
            "o a os as um uma de do da e em no na nao que para com seu sua por favor obrigado ola desde esta este eu voce",
            "de het een en is niet ik u wij we van met voor op uw dank hallo sinds dat deze zijn heeft mijn"
        }.Select(words => words.Split(' ').ToHashSet(StringComparer.Ordinal))
    ];
    private static readonly Regex Word = new("[a-z]+", Options, Longest);

    /// <summary>Whether this text is written in French. Null when its small words do not tell.</summary>
    internal static bool? French(string text)
    {
        if (text.Count(AssistantPrompts.Foreign) * 3 > text.Length) return false;
        var words = Word.Matches(WordRoots.Plain(text)).Select(word => word.Value).ToList();
        var known = Small.Select(small => words.Count(small.Contains)).ToList();
        var others = known.Skip(1).Max();
        return known[0] == others ? null : known[0] > others;
    }
}
