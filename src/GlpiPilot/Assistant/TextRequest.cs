using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>What a technician asks the model alone: a text to write, to translate or to change, a notion to explain. No ticket settles it, so none is
/// searched. The form of the message tells it, before any engine starts. Whatever tells a trouble, asks how to do something or speaks of GLPI is none
/// of these: « Word n'écrit plus » and « Comment écrire un mail à plusieurs personnes ? » are looked up.</summary>
internal sealed record TextRequest(string Kind)
{
    internal const string Write = "write", Translate = "translate", Change = "change", Explain = "explain";
    /// <summary>A text that tells how to do something: what this computer knows of it helps the model.</summary>
    internal bool Steps { get; private init; }
    /// <summary>The message changes the text that the page shows.</summary>
    internal bool OfDraft { get; private init; }
    /// <summary>The message orders something about a text, and gives none.</summary>
    internal bool Lacks { get; private init; }

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;
    // All are read on a plain text: lower case, no accent, one kind of apostrophe and of quote.
    private const string Polite = @"(?:(?:bonjour|bonsoir|salut|hello|stp|svp|s'il (?:te|vous) plait|please|ok|et|alors|donc|du coup|maintenant|ensuite|puis|merci|super|parfait|tres bien|bien|d'accord|assistant)[ ,!.]*)*",
        // « Peux-tu », « il me faut », « j'ai besoin de » before what is asked.
        Asked = @"(?:(?:est-ce que )?(?:peux[- ]tu|tu peux|pourrais[- ]tu|tu pourrais|pouvez[- ]vous|vous pouvez|pourriez[- ]vous|vous pourriez) (?:aussi |maintenant |encore |(?:s'il (?:te|vous) plait|stp|svp) )?|merci de |(?:aide|aidez)[- ]moi a |j'(?:ai|aurais) besoin (?:de |d'|que tu |que vous )?|(?:il|ce qu'il) (?:me|nous) faut(?:drait)? |(?:je|on|j') ?(?:veux|veut|voudrais|voudrait|souhaite|souhaiterais|dois|doit|cherche a) (?:que tu |que vous )?|j'aimerais (?:que tu |que vous )?|il faut (?:que tu |que vous )?)?(?:me |m'|nous |lui |leur )?",
        Self = @"(?:[- ](?:moi|nous|lui|leur))?(?: (?:vite|juste|simplement|rapidement|stp|svp|s'il (?:te|vous) plait))?";
    // A text that somebody reads. « Un message d'erreur » is none, and « ma boîte mail » either.
    private const string Texts = @"(?:e-?mails?|mails?|courriels?|messages?(?! d'erreur)|textos?|sms|textes?|annonces?|reponses?|lettres?|courriers?|notes?(?! de frais)|notices?|relances?|invitations?|comptes?[- ]rendus?|phrases?|paragraphes?|avis|affiches?|affichettes?|communiques?|communications?|informations?|excuses|introduction|conclusion|resumes?|rapports?|bulletins?|modeles? de (?:e-?mail|mail|message|reponse|courriel|lettre)|formules? de politesse|objets? de (?:mail|message)|mots?(?= (?:pour (?:dire|remercier|prevenir|accueillir|feliciter|s'excuser)|de (?:remerciement|bienvenue)|d'excuse)))",
        Guides = @"(?:procedures?|modes? d'emploi|tutoriels?|tutos?|guides?|fiches?|consignes?|check-?lists?|memos?|faq|documentation|articles?|pas[- ]a[- ]pas|marche a suivre)",
        // « un », « quelques », « le », then two words at most before the text: « un petit mail », « une courte note ».
        Before = @"(?:un|une|des|de|d'|du|le|la|les|l'|mon|ma|mes|ce|cet|cette|ces|quelques|deux|trois|quatre|cinq|\d+) ?(?:(?!(?:qui|que|quand|ou|dans|sur|avec|boite|adresse|serveur|client|compte|liste)\b)[\w-]+ ){0,2}?";
    // At the beginning of the message, or of one of its sentences: « le serveur sera coupé demain, rédige un mail ». « Quand j'écris un mail » orders nothing.
    private const string Begin = @"(?:^|[.!?;:,\n] ?(?:et |donc |alors |puis )?)";
    private static readonly Regex Writes = new(Begin + Polite + Asked + @"(?:(?:redig|ecri|prepar|compos|gener|formul|propos|imagin|invent|trouv|cre)\w*|fais|faire|faites|fasses?|donne[rz]?|envoie|envoye[rz]?|pondre|ponds)" + Self + " " + Before + "(?:" + Texts + "|(?<guide>" + Guides + @"))\b", Options);
    // « Il me faut un mail pour prévenir… », « un message pour dire que… », « mail aux utilisateurs : … »: without a verb, what follows tells that it is to be written.
    private static readonly Regex Wanted = new(Begin + Polite + @"(?:(?:il (?:me|nous) faut(?:drait)?|j'(?:ai|aurais) besoin|(?:je|on) (?:veux|veut|voudrais|voudrait)|j'aimerais) )?(?:" + Before + ")?(?:" + Texts + "|(?<guide>" + Guides + @"))(?: [\w'-]+){0,4}? (?:pour (?:que |leur |lui |les |le |la |l')?(?:dire|prevenir|annoncer|informer|expliquer|demander|relancer|remercier|rappeler|avertir|s'excuser|inviter|confirmer|repondre|signaler|presenter|indiquer|rassurer|accueillir)\b|(?:aux?|a (?:tous|toutes|l'|un|une|mon|ma|mes)|destinee? aux?)\b[^:?]{0,60}:)"
        + "|" + Begin + Polite + @"(?:(?:il (?:me|nous) faut(?:drait)?|(?:je|on|j') ?(?:veux|veut|voudrais|voudrait)|j'aimerais) |j'(?:ai|aurais) besoin d')(?:une?|deux|trois|quelques) (?:(?!(?:boite|adresse)\b)[\w-]+ )?(?:(?:messages?|textos?|sms|textes?|annonces?|lettres?|notes?|relances?|comptes?[- ]rendus?|affiches?|modeles? de (?:e-?mail|mail|message|reponse|courriel|lettre)|mots?(?= (?:pour|de (?:remerciement|bienvenue)|d'excuse)))\b(?! (?:d'erreur|de frais|vocal))|(?:e-?mails?|mails?|courriels?|reponses?|courriers?)(?= (?:de |d'|type\b|a (?:envoyer|garder|copier)|sur |pour (?:dire|prevenir|annoncer|informer|expliquer)))\b)", Options);
    // A few words, as one types them in a search box: « mail relance fournisseur ». « Mail de confirmation non reçu » tells a trouble.
    private static readonly Regex InShort = new("^" + Polite + @"(?:un |une )?(?:e-?mails?|mails?|messages?|sms|textos?|annonces?|textes?|lettres?|courriers?) (?:d'|(?:de|pour|sur) (?:la |le |l'|une? )?)?(?:relance|bienvenue|excuses?|remerciements?|confirmation|rappel|invitation|reunion|formation|retard|depart|felicitations?|annulation|report)\b(?: [\w'-]+){0,3}$", Options);
    private static readonly Regex Amiss = new(@"\b(?:non|jamais|pas|plus|sans|recue?s?|arrive\w*|doubles?|spams?|indesirables?|vides?|lente?s?|bloque\w*|disparu\w*|perdue?s?|supprime\w*|envoye\w*|affiche\w*|qui|ne|ou|erreurs?|impossible|teams|outlook|zoom|salle)\b", Options);
    // The first person may only tell what they were doing: « je veux écrire un mail mais Outlook se ferme ».
    private static readonly Regex Personal = new(@"(?:^|[.!?;:,\n] ?)(?:\w+ )?(?:je|on|j'aimerais|j'ai|j'aurais)\b", Options);
    private static readonly Regex Hindered = new(@"\bmais\b|\b(?:ne|n') ?\S+.{0,40}\b(?:pas|plus|rien)\b|\b(?:impossible|erreur|bloque|plante|refuse|se ferme|arrive pas)\b", Options);

    private const string Verbs = @"(?:traduis|traduit|traduire|traduisez|traduises?|translate)";
    private static readonly Regex Translates = new("^" + Polite + Asked + "(?:" + Verbs + "|(?:(?:fais|faire|donne|donner)" + Self + @" )?(?:la |une )?traduction (?=en\b|de\b|d'|du\b|pour\b|francaise\b|anglaise\b)|(?:une |la )?traduction(?= ?(?:urgente?|stp|svp)?$)|quelle est la traduction (?=de\b|d'|du\b)|comment (?:dit-on|on dit|dire|dis-tu|tu dis|vous dites|se dit)" + @")\b", Options);
    // « Traduire un mot dans un PDF » asks how.
    private static readonly Regex OfTool = new(@"^traduire (?:(?:une?|le|la|les|des|du) )?(?:mots?|pages?|documents?|fichiers?|pdf|sites?|word|excel|powerpoint|outlook|mails?)\b", Options);
    private static readonly Regex Language = new(@"\ben (?:anglais|francais|allemand|espagnol|italien|portugais|neerlandais|polonais|roumain|russe|ukrainien|arabe|turc|chinois|japonais)\b|\b(?:in|into) (?:english|french)\b", Options);

    // « Corrige ce texte », « résume : … », « rends ce mail plus poli ». « Corrige l'erreur d'impression » names no text.
    private const string Reworks = "(?:corrig|reformul|resum|raccourci|rallong|simplifi|amelior|reecri|adouci|clarifi|developp|synthetis)",
        Style = @"(?:courte?s?|long(?:ue)?s?|bref|breve|polie?s?|simples?|formel\w*|familier\w*|directe?s?|claire?s?|precise?s?|detaillee?s?|chaleureu\w*|aimables?|professionnel\w*|neutres?|fermes?|sec|seche|techniques?|concise?s?|gentil\w*|serieu\w*|leger\w*|sobres?)";
    private static readonly Regex Changes = new("^" + Polite + Asked + "(?:" + Reworks + @"|relis|relire|relisez|mets|mettre|mettez|rends|rendre|rendez|transform|adapt|ortho)\w*(?: et \w+)?" + Self
        + @"(?=(?: (?:juste|bien|un peu|seulement))?(?: ?:| (?:(?:les |mes |l')?(?:fautes|orthographe|la grammaire|la ponctuation|la conjugaison|les accords|le ton|le style)\b|(?:ce|cet|cette|ces|mon|ma|mes|ton|ta|le|la|les) (?:petit |dernier |derniere |premier |premiere |deux |trois |quatre )?(?:" + Texts + "|" + Guides + @"|passages?|extraits?|brouillons?|jet)\b|(?:ca|cela|ceci)\b)))"
        + "|^" + Polite + Asked + "(?:(?:fais|faire|donne|donner|ecris|redige)" + Self + " )?une version (?:plus |moins )?[\\w-]+ (?:et [\\w-]+ )?(?:de |du )(?:ce |cet |cette |ces |mon |ma |mes )?(?:" + Texts + "|" + Guides + @")\b"
        // « Reprends ce texte », « reformule plus clair », « une version plus polie » : with a text on the screen, or given beside.
        + "|^" + Polite + Asked + @"repren\w+" + Self + " (?:ce|cet|cette|ces|mon|ma|mes) (?:" + Texts + @"|passages?|extraits?|brouillons?|jet)\b"
        + "|^" + Polite + Asked + "(?:" + Reworks + @"\w*" + Self + " (?:en )?(?:plus|moins) " + Style + "|(?:(?:fais|faire|donne|donner|ecris|redige|propose)" + Self + " )?(?:une )?version (?:plus |moins )?" + Style + ")(?: stp| svp)?$", Options);
    // « Ce courrier est trop sec. Corrige-le »: the sentence before says what.
    private static readonly Regex ChangesIt = new("^" + Polite + Asked + "(?:(?:le|la|les) " + Reworks + @"\w*|" + Reworks + @"\w*-(?:le|la|les))\b", Options);
    private static readonly Regex Named = new(@"\b(?:" + Texts + "|" + Guides + @"|passages?|extraits?|brouillons?|jet|explications?|documents?|mots?)\b", Options);
    private static readonly Regex Broken = new(@"\b(?:ne|n') ?(?:part|partent|s'ouvre\w*|fonctionne\w*|marche\w*|s'affiche\w*|arrive\w*|repond\w*|demarre\w*|s'envoie\w*|veut|veulent)\b.{0,20}\b(?:pas|plus)\b|\b(?:bloque|plante|refuse)\w*\b", Options);
    // With a text on the screen, a few words are enough. « Plus de réseau » is none of them.
    private static readonly Regex OnDraft = new("^" + Polite + Asked + @"(?:(?:(?:fais|rends|mets|c'est|un peu|beaucoup|encore|en|le|la|et)[- ]?(?:le |la )?)*(?:plus|moins|trop) " + Style + @"\b|(?:une )?version " + Style + @"\b"
        + @"|(?:mets?|mettez|fais|refais|ecris|reecris|donne|et|la meme chose|pareil)?(?:[- ](?:le|la|moi|ca|moi[- ]ca))?(?: tout)? ?en (?:une|deux|trois|quatre|\d+) (?:phrase|ligne|mot|point|paragraphe)s?\b"
        + @"|(?:refais|recommence|reessaie|reecris|reformule|raccourcis|rallonge|simplifie|corrige|developpe|adoucis|resume|abrege|ameliore)(?:[- ](?:le|la|moi|ca|moi[- ]ca))?\b|(?:une )?(?:autre|nouvelle|deuxieme) (?:version|proposition|formulation|tournure)\b|(?:vouvoie|tutoie)\w*|(?:avec|sans) (?:le |du )?(?:tutoiement|vouvoiement|formule|objet|bonjour|signature|jargon|politesse)\b"
        + @"|(?:r?ajoute|precise|indique|mentionne|dis|dites|signale|rappelle)[rz]?(?:[- ](?:y|lui|leur))? (?:aussi |bien |plutot )?(?:que |qu'|une? (?:phrase|ligne|mot|objet|titre|formule|excuse|signature)|des excuses|la (?:date|duree|raison|signature)|l'(?:heure|objet)|le (?:numero|nom|lieu)|mon nom|les horaires|"")"
        + @"|(?:enleve|retire|supprime|garde|change|remplace|ote|coupe|modifie)[rz]? (?:juste |seulement )?(?:""|(?:[\w'-]+ ){0,3}(?:phrases?|lignes?|paragraphes?|mots?|formules?|titre|objet|signature|fin|debut|date|heure|bonjour|cordialement|politesse|ton|intro\w*|conclusion)\b|.+ par .+)"
        + @"|(?:commence|termine|finis|signe)[rz]? (?:par|avec|au nom|de la part)\b)", Options);

    // What a thing is: never what this screen says, nor what fails.
    private static readonly Regex Explains = new("^" + Polite + Asked + @"(?:(?:c'est quoi|c koi|c quoi|kesako|c'etait quoi|qu'est[- ]ce que c'est(?: que)?|qu'est[- ]ce qu(?:e |')(?!(?:on|ils?|elles?|je|tu|vous|nous|ca|cela)\b|[jt]'))(?: exactement| au juste| en fait)? ?(?=\S)|(?:que|ca) (?:veut|veulent) dire(?: quoi)? |que signifie(?:nt)? |(?:donne[- ]moi )?(?:la |une )?(?:definition|signification) (?:de |d'|du |des )|defini(?:s|ssez)(?:[- ]moi)? (?:ce qu'(?:est|un|une) |(?:le|la|les) (?:termes?|mots?|notions?|sigles?) )|a quoi (?:ca |cela )?(?:sert|servent) "
        + @"|(?:quelle (?:est )?|quelles sont |c'est quoi |il y a quoi comme |y a quoi comme )?(?:la |les |une )?differences? entre |comment (?:fonctionne|marche) une? )", Options);
    // An order to explain is one wherever it stands: « le chef demande pourquoi. Explique-moi à quoi sert un proxy ».
    private static readonly Regex Explaining = new("^" + Polite + Asked + @"(?:expliqu\w*" + Self + @" (?:en (?:une|deux|trois|quelques) (?:phrases?|mots) )?(?:(?:tres )?(?:simplement|clairement|brievement) )?(?:ce qu'(?:est|un|une) |ce que (?:c'est qu|sont |fait |font |veut dire |signifie )|a quoi (?:sert|servent) |comment (?:fonctionne|marche)(?:nt)? "
        + @"|(?:la |les |le |l')?(?:differences?|notions?|principes?|roles?|concepts?|fonctionnement|interet|avantages|inconvenients|limites|bases)\b|une? )|(?:fais|faire|donne|donner)" + Self + @" (?:une |l')explication\b)", Options);
    // « Explique le cloud »: a name of a few words. « Explique la deuxième étape » speaks of the answer in hand.
    private static readonly Regex ExplainsName = new("^" + Polite + Asked + "expliqu\\w*" + Self + @" (?:(?:le|la|les|une?|des|du) |l')?(?!(?:comment|pourquoi|quoi|ca|cela|ce|tout|bien|encore|mieux|plus|moins|autrement|davantage|simple\w*|clair\w*|brievement|rapidement|vite|aussi|pas|stp|svp|s'il|moi|nous|lui|leur|en|a|au|aux|que|qu|si)\b)[\w./+-]+(?: [\w./+-]+){0,3}?(?: (?:stp|svp|s'il (?:te|vous) plait|simplement|simple))*(?: je (?:ne )?comprends (?:rien|pas)\b.*)?$", Options);
    private static readonly Regex OfAnswer = new(@"\b(?:etapes?|pistes?|manip\w*|gestes?|demarche|points?|suite|premier\w*|deuxiemes?|second\w*|dernier\w*|marche a suivre|commandes?|lignes?|reglages?|options?|operations?|actions?|phrases?|conseils?|fiches?|articles?|methodes?|choix|raisonnement|resultats?)\b", Options);
    // « Différence http https ».
    private static readonly Regex Compares = new("^" + Polite + @"(?:la |les )?differences? (?:entre )?[\w.+/-]+ (?:(?:et|vs|ou|/) )?[\w.+/-]+(?: stp| svp)?$", Options);
    // « Outlook, ça veut dire quoi ? », « un VLAN c'est quoi ».
    private static readonly Regex ExplainsLast = new(@"^(?:et )?(?:un |une |le |la |les |l'|des )?[\w ./+-]{2,40}?,? (?:c'est quoi|ca veut dire quoi|ca sert a quoi|veut dire quoi|signifie quoi|c'est quoi exactement)$", Options);
    private static readonly Regex Shown = new(@"\b(?:ce|cet|cette|ces|mon|ma|mes|notre|nos|votre|vos)\b|(?<!\bun )(?<!\bune )\b(?:erreurs?|codes?|messages?|voyants?|alertes?|problemes?|soucis?|pannes?|bugs?|icones?|symboles?|logos?|bips?|ecrans?|solutions?|procedures?|remede|reponse|cause|raison|statut|tickets?|incidents?|demandes?|prenom|nom|boutons?|lumieres?|lampes?|diodes?|leds?|touches?|fenetres?|bruits?|cables?|trucs?|machins?|couleurs?)\b"
        + @"|\b(?:ne|n') ?\S+.{0,40}\b(?:pas|plus|rien)\b|\b(?:bloque|plante|clignote|affiche|refuse|coupe)\w*\b|0x|\d{4,}|\bles (?:deux|trois|quatre|\d+)\b|""[^"" ]+ [^""]+""", Options);

    private static readonly Regex Forms = new("^.{0,12}c'est quoi|ce qu'est|ce que|qu'est[- ]ce|chaque solution", Options);
    private static readonly Regex Troubled = new(@"\b(?:ne|n') ?\S+.{0,40}\b(?:pas|plus|rien)\b|\b(?:bloque|plante|refuse|coupe)\w*\b|\b(?:erreurs?|pannes?)\b", Options);

    // GLPI is asked for these: a follow-up, a solution, a record.
    private static readonly Regex InGlpi = new(@"\b(?:suivi|suivis|solution|solutions|commentaire|commentaires|tache|taches)\b|\bdans (?:le |la |les |ce |cette |mon |ma )?(?:tickets?|glpi|demandes?|incidents?|fiches?)\b", Options);
    private static readonly Regex HowTo = new(@"^(?:\W*(?:bonjour|salut|et|ok|svp|stp)\W+)*(?:comment (?!(?:dit-on|on dit|dire|dis-tu|tu dis|vous dites|se dit|fonctionne|marche)\b)|pourquoi|ou |impossible|je n'arrive|on n'arrive|probleme|erreur)", Options);
    private const int LongestHead = 220, LongestNotion = 140, LongestOrder = 300, LeastText = 12, MostBefore = 4;
    private static readonly Regex Ended = new(@"[.!?…]+\s+|\s*\n\s*", Options);
    // The text that follows a comma, and not one more wish: « …, en gardant les dates ».
    private static readonly Regex Follows = new(@"[.!?]\s+(.+)$|,\s+(?!(?:en|et|sans|pour|avec|dans|mais|puis|tout|qui|que|de|stp|svp|merci|s'il)\b)(.+)$", Options);

    /// <param name="draft">The page shows a text that this assistant wrote.</param>
    internal static TextRequest? Read(string message, bool draft = false)
    {
        if (ReadFrom(message, "", draft) is { } asked) return asked;
        // « J'ai reçu ce mail d'un client espagnol. Traduis-le en français : … »: the order may come after what it is about, and never from inside a text given.
        var given = message.AsSpan().IndexOfAny(":«“\"");
        foreach (var end in Ended.Matches(message).Take(MostBefore))
        {
            var start = end.Index + end.Length;
            if (start >= message.Length || given >= 0 && start > given) break;
            var head = WordRoots.Plain(message[..start]);
            if (RelaisMessage.NamesTicket(head)) break;
            if (head.Length > 0 && ReadFrom(message[start..], head, draft) is { } later) return later;
        }
        return null;
    }

    private static TextRequest? ReadFrom(string message, string head, bool draft)
    {
        var plain = WordRoots.Plain(message);
        // What is asked stands before the text that it is about.
        var at = message.AsSpan().IndexOfAny(":\n«“\"");
        var (order, given) = at < 0 ? (plain, "") : (WordRoots.Plain(message[..at]), message[(at + 1)..].Trim(' ', '\n', '\r', '\t', '«', '»', '“', '”', '"', '\u00a0', ':'));
        if (order.Length == 0 || order.Length > LongestHead && at >= 0) (order, given) = (plain, "");
        if (HowTo.IsMatch(order) || RelaisMessage.NamesTicket(order)) return null;
        // What stands before the order is the text itself, unless it speaks of one: « ce courrier est trop sec ».
        var text = given.Length >= LeastText || head.Length >= LeastText && !Named.IsMatch(head);
        if (draft && plain.Length <= LongestOrder && !InGlpi.IsMatch(order) && !text && (OnDraft.IsMatch(plain) || Translates.IsMatch(order) || Changes.IsMatch(order) || Language.IsMatch(plain) && plain.Length < 40 && !Hindered.IsMatch(plain)))
            return new(Translates.IsMatch(order) || Language.IsMatch(plain) ? Translate : Change) { OfDraft = true };
        if (Translates.IsMatch(order) && !(given.Length == 0 && OfTool.IsMatch(order)))
        {
            // « Traduis en anglais bonne journée » holds its text without a sign before it.
            var left = Language.Replace(Translates.Replace(order, ""), " ").Trim(' ', ',', '.', '?', '!', '-');
            return Hindered.IsMatch(order) ? null : new(Translate) { Lacks = given.Length == 0 && !text && (left.Length < 3 || Regex.IsMatch(left, "^(?:ce|cet|cette|le|la|mon|ta|ton) " + Texts + "$|^(?:ca|cela|ceci|moi ca)$", RegexOptions.CultureInvariant)) };
        }
        if ((Changes.IsMatch(at >= 0 ? order + " :" : order) || Named.IsMatch(head) && !Broken.IsMatch(head) && ChangesIt.IsMatch(order)) && !InGlpi.IsMatch(order))
        {
            // « Corrige ce texte. Bonjour, … »: the text may follow without any sign.
            var follows = Follows.Match(plain);
            return new(Change) { Lacks = !text && !(follows.Success && follows.Groups[1].Length + follows.Groups[2].Length >= LeastText) };
        }
        // What the thing does wrong, told after the order, makes it a trouble again. The rest of the sentence only says how to explain.
        var stop = plain.IndexOfAny(['.', '!', '?']);
        var (sentence, tail) = stop < 0 ? (plain, "") : (plain[..stop], plain[stop..]);
        if ((Explaining.IsMatch(sentence) || ExplainsName.IsMatch(sentence) && !OfAnswer.IsMatch(sentence)) && sentence.Length <= LongestHead && !Shown.IsMatch(Forms.Replace(sentence.Split(',')[0], " ")) && !Troubled.IsMatch(tail)) return new(Explain);
        // Every sentence was read for what follows, the first time.
        if (head.Length > 0) return null;
        if (plain.Length <= LongestNotion && (Compares.IsMatch(plain.Trim(' ', '?', '.', '!')) || Explains.IsMatch(plain) || ExplainsLast.IsMatch(plain.Trim(' ', '?', '.', '!'))) && !Shown.IsMatch(Forms.Replace(plain, " "))) return new(Explain);
        // What is told before the order, or after it, may hold any word: only the order itself is read. « Un mail d'excuses : le ticket a été clos trop tôt » is written too.
        if (Writes.Match(plain) is { Success: true } writes && !Refused(plain, writes) && !(Personal.IsMatch(writes.Value) && Hindered.IsMatch(plain))) return new(Write) { Steps = writes.Groups["guide"].Success };
        if (Wanted.Match(plain) is { Success: true } wanted && !Refused(plain, wanted)) return new(Write) { Steps = wanted.Groups["guide"].Success };
        return InShort.IsMatch(plain.TrimEnd(' ', '.', '!', '?')) && !Amiss.IsMatch(plain) ? new(Write) : null;
    }

    // « Donne-moi la procédure pour changer un toner » asks for what is known, and « le mail de Paul » for a thing that exists.
    private static readonly Regex Known = new(@"\b(?:donne|trouve|envoie|envoye|propose|fais|faire|faites|cherche)\w*(?:[- ](?:moi|nous))? (?:le|la|les|l'|ce|cet|cette|mon|ma|mes) ?(?:[\w-]+ ){0,2}?\w+$|\b(?:donne|trouve|cherche|propose)\w*(?:[- ](?:moi|nous))? (?:une?|des|la|le|les) (?:[\w-]+ ){0,2}?" + Guides + "$", Options);
    private static readonly Regex OfRecords = new(@"\b(?:resumes?|rapports?|bulletins?|comptes?[- ]rendus?)\b.*\b(?:tickets?|incidents?|demandes?)\b", Options);
    private static bool Refused(string plain, Match order)
    {
        var after = plain[(order.Index + order.Length)..];
        var clause = after.IndexOfAny([':', '.', '!', '?']) is >= 0 and var end ? after[..end] : after;
        return Known.IsMatch(order.Value) || InGlpi.IsMatch(order.Value + clause) || OfRecords.IsMatch(order.Value + clause) || RelaisMessage.NamesTicket(order.Value + clause);
    }

    /// <summary>Whether a sheet explains the notion that the message asks about: the same one, or one that the message narrows.</summary>
    internal static (bool Same, bool Near) Explained(string title, string message)
    {
        if (Read(title) is not { Kind: Explain }) return default;
        var (told, asked) = (Notion(title), Notion(message));
        return told.Count == 0 || !told.IsSubsetOf(asked) ? default : (told.Count == asked.Count, true);
    }
    private static HashSet<string> Notion(string text) => TicketLibraryResolutionService.RelaisContentWords(text).Where(word => !Asking.Contains(word)).ToHashSet(StringComparer.Ordinal);
    private static readonly HashSet<string> Asking = new("quoi sert servent servir utile difference differences entre explique expliquer expliquez definition definis signifie signification veut veulent dire fonctionne marche simplement exactement comprends".Split(' ')
        .SelectMany(TicketLibraryResolutionService.RelaisContentWords), StringComparer.Ordinal);

    /// <summary>The message leans on what was just said, or on the ticket in hand: « rédige un message pour lui expliquer ».</summary>
    internal static bool LeansOn(string message, string before)
    {
        if (Pointing.IsMatch(WordRoots.Plain(message))) return true;
        var told = TicketLibraryResolutionService.RelaisContentWords(before).ToHashSet(StringComparer.Ordinal);
        return TicketLibraryResolutionService.RelaisContentWords(message).Any(word => told.Contains(word) && !Common.Contains(word));
    }
    /// <summary>« Corrige ce mail » speaks of a mail that nobody gave. « Traduis ça » or « résume ta réponse » speaks of the answer in hand.</summary>
    internal static bool OfAnother(string message) => Another.IsMatch(WordRoots.Plain(message));
    private static readonly Regex Another = new(@"\b(?:ce|cet|cette|ces|mon|ma|mes|notre|nos|le|la|les) (?:petit |dernier |derniere )?(?!(?:reponses?|explications?|informations?)\b)" + Texts + @"\b", Options);
    private static readonly Regex Pointing = new(@"\b(?:ca|cela|ceci|lui|celle-ci|celui-ci|ci-dessus)\b|\b(?:ce|cette|la|le|l') ?(?:probleme|panne|incident|solution|reponse|manipulations?|demarche|marche a suivre|explication|demandeur|demandeuse|utilisateur|utilisatrice|personne|agent|geste|remede)\b|\bau demandeur\b|\ba l'utilisat\w+", Options);
    // Words of any such request, that the exchange before may hold by chance.
    private static readonly HashSet<string> Common = new("message messages mail mails texte phrase phrases reponse utilisateur utilisateurs informatique service equipe collegue prevenir dire expliquer demain matin heure heures jour".Split(' ')
        .SelectMany(TicketLibraryResolutionService.RelaisContentWords), StringComparer.Ordinal);
}
