using System.Globalization;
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

    // Never RegexOptions.Compiled here: for some of these forms (« {0,2}? » in an optional group), .NET 10 compiles code that never ends or leaves its bounds.
    // ExpressionChecks compares both ways for the whole application. And no message may hold the assistant: past this time, it asks for no text.
    private const RegexOptions Options = RegexOptions.CultureInvariant;
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(1);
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
    private static readonly Regex Writes = new(Begin + Polite + Asked + @"(?:(?:redig|ecri|prepar|compos|gener|formul|propos|imagin|invent|trouv|cre)\w*|fais|faire|faites|fasses?|donne[rz]?|envoie|envoye[rz]?|pondre|ponds)" + Self + " " + Before + "(?:" + Texts + "|(?<guide>" + Guides + @"))\b", Options, Longest);
    // « Il me faut un mail pour prévenir… », « un message pour dire que… », « mail aux utilisateurs : … »: without a verb, what follows tells that it is to be written.
    private static readonly Regex Wanted = new(Begin + Polite + @"(?:(?:il (?:me|nous) faut(?:drait)?|(?:j'(?:ai|aurais) )?besoin|(?:je|on) (?:veux|veut|voudrais|voudrait)|j'aimerais) )?(?:" + Before + ")?(?:" + Texts + "|(?<guide>" + Guides + @"))(?: [\w'-]+){0,4}? (?:pour (?:que |leur |lui |les |le |la |l')?(?:dire|prevenir|annoncer|informer|expliquer|demander|relancer|remercier|rappeler|avertir|s'excuser|inviter|confirmer|repondre|signaler|presenter|indiquer|rassurer|accueillir)\b|(?:aux?|a (?:tous|toutes|l'|un|une|mon|ma|mes)|destinee? aux?)(?! ?(?:demarrage|redemarrage|boot|lancement|allumage|debut|moment|niveau|login|ouverture|ecran|arret|extinction|impression|installation|execution|envoi|affichage|connexion|enregistrement|scan|reveil|logon)\b)\b[^:?]{0,60}:)"
        + "|" + Begin + Polite + @"(?:(?:il (?:me|nous) faut(?:drait)?|(?:je|on|j') ?(?:veux|veut|voudrais|voudrait)|j'aimerais) |j'(?:ai|aurais) besoin d')(?:une?|deux|trois|quelques) (?:(?!(?:boite|adresse)\b)[\w-]+ )?(?:(?:messages?|textos?|sms|textes?|annonces?|lettres?|notes?|relances?|comptes?[- ]rendus?|affiches?|modeles? de (?:e-?mail|mail|message|reponse|courriel|lettre)|mots?(?= (?:pour|de (?:remerciement|bienvenue)|d'excuse)))\b(?! (?:d'erreur|de frais|vocal))|(?:e-?mails?|mails?|courriels?|reponses?|courriers?)(?= (?:de |d'|type\b|a (?:envoyer|garder|copier)|sur |pour (?:dire|prevenir|annoncer|informer|expliquer)))\b)", Options, Longest);
    // A few words, as one types them in a search box: « mail relance fournisseur ». « Mail de confirmation non reçu » tells a trouble.
    private static readonly Regex InShort = new("^" + Polite + @"(?:un |une )?(?:e-?mails?|mails?|messages?|sms|textos?|annonces?|textes?|lettres?|courriers?) (?:d'|(?:de|pour|sur) (?:la |le |l'|une? )?)?(?:relance|bienvenue|excuses?|remerciements?|confirmation|rappel|invitation|reunion|formation|retard|depart|felicitations?|annulation|report)\b(?: [\w'-]+){0,3}$", Options, Longest);
    private static readonly Regex Amiss = new(@"\b(?:non|jamais|pas|plus|sans|recue?s?|arrive\w*|doubles?|spams?|indesirables?|vides?|lente?s?|bloque\w*|disparu\w*|perdue?s?|supprime\w*|envoye\w*|affiche\w*|qui|ne|ou|erreurs?|impossible|teams|outlook|zoom|salle)\b", Options, Longest);
    // The first person may only tell what they were doing: « je veux écrire un mail mais Outlook se ferme ».
    private static readonly Regex Personal = new(@"(?:^|[.!?;:,\n] ?)(?:\w+ )?(?:je|on|j'aimerais|j'ai|j'aurais)\b", Options, Longest);
    private static readonly Regex Hindered = new(@"\bmais\b|\b(?:ne|n') ?\S+.{0,40}\b(?:pas|plus|rien)\b|\b(?:impossible|erreur|bloque|plante|refuse|se ferme|arrive pas)\b", Options, Longest);

    // « Trad en fr : … » is how it is typed in a hurry. « Corrige et traduis » is a translation.
    private const string Verbs = @"(?:(?:(?:corrig|reformul|relis|resum|raccourci)\w* et )?(?:traduis|traduit|traduire|traduisez|traduises?|translate|trads?))";
    private static readonly Regex Translates = new("^" + Polite + Asked + "(?:" + Verbs + "|(?:(?:fais|faire|donne|donner)" + Self + @" )?(?:la |une )?traduction (?=en\b|de\b|d'|du\b|pour\b|francaise\b|anglaise\b)|(?:une |la )?traduction(?= ?(?:urgente?|stp|svp)?$)|quelle est la traduction (?=de\b|d'|du\b)|comment (?:dit-on|on dit|dire|dis-tu|tu dis|vous dites|se dit)" + @")\b", Options, Longest);
    // « Traduis ce message d'erreur : … » names what is given, and tells no trouble.
    private static readonly Regex OfError = new(@"\b(?:cette|l'|(?:ce |le )?(?:message|texte|code) d'|ces) ?erreurs?\b", Options, Longest);
    // « Traduire un mot dans un PDF » asks how.
    private static readonly Regex OfTool = new(@"^traduire (?:(?:une?|le|la|les|des|du) )?(?:mots?|pages?|documents?|fichiers?|pdf|sites?|word|excel|powerpoint|outlook|mails?)\b", Options, Longest);
    private const string Tongue = "en (?:anglais|francais|allemand|espagnol|italien|portugais|neerlandais|polonais|roumain|russe|ukrainien|arabe|turc|chinois|japonais|fr|ang|eng|esp)";
    // « En anglais : votre demande a bien été reçue », « "Please wait" en français svp ».
    private static readonly Regex InTongue = new("^" + Polite + Tongue + @"(?:[ ,]+(?:stp|svp|s'il (?:te|vous) plait|(?:cette|la) phrase|(?:ce|le) (?:texte|message|mail)))*$", Options, Longest);
    // « La traduction du site affiche des mots incompréhensibles » orders nothing.
    private static readonly Regex Nominal = new("^" + Polite + @"(?:la |une )?traduction\b", Options, Longest);
    private static readonly Regex Language = new(@"\b" + Tongue + @"\b|\b(?:in|into) (?:english|french)\b", Options, Longest);

    // « Corrige ce texte », « résume : … », « rends ce mail plus poli ». « Corrige l'erreur d'impression » names no text.
    private const string Reworks = "(?:corrig|reformul|resum|raccourci|rallong|simplifi|amelior|reecri|adouci|clarifi|developp|synthetis|shorten|rephras|rewrit|proofread|summari)",
        Style = @"(?:courte?s?|long(?:ue)?s?|bref|breve|polie?s?|poliment|simples?|simplement|pro|formel\w*|familier\w*|directe?s?|claire?s?|clairement|precise?s?|detaillee?s?|chaleureu\w*|aimables?|professionnel\w*|neutres?|fermes?|sec|seche|techniques?|concise?s?|gentil\w*|serieu\w*|leger\w*|sobres?)";
    private static readonly Regex Changes = new("^" + Polite + Asked + "(?:" + Reworks + @"|relis|relire|relisez|mets|mettre|mettez|rends|rendre|rendez|transform|adapt|ortho)\w*(?: et \w+)?" + Self
        // « Résume en deux phrases : … », « simplifie pour un débutant : … » say how, or for whom, before they give the text.
        + @"(?=(?: (?:juste|bien|un peu|seulement))?(?: ?:| en (?:une?|deux|trois|quatre|cinq|quelques|\d{1,3}) (?:phrases?|lignes?|mots?|points?|paragraphes?)\b[^:]{0,20}:| (?:tres )?(?:brievement|rapidement|simplement|clairement|poliment|proprement) ?:| pour (?:(?:une?|le|la|les|des|mon|ma|mes|notre|nos) |l')[\w'-]+(?: [\w'-]+){0,3} ?:| (?:(?:les |mes |l')?(?:fautes|orthographe|la grammaire|la ponctuation|la conjugaison|les accords|le ton|le style)\b|(?:ce|cet|cette|ces|mon|ma|mes|ton|ta|le|la|les) (?:petit |dernier |derniere |premier |premiere |deux |trois |quatre )?(?:" + Texts + "|" + Guides + @"|passages?|extraits?|brouillons?|jet)\b|(?:ca|cela|ceci)\b)))"
        + "|^" + Polite + Asked + "(?:(?:fais|faire|donne|donner|ecris|redige)" + Self + " )?une version (?:plus |moins )?[\\w-]+ (?:et [\\w-]+ )?(?:de |du )(?:ce |cet |cette |ces |mon |ma |mes )?(?:" + Texts + "|" + Guides + @")\b"
        // « Reprends ce texte », « reformule plus clair », « une version plus polie » : with a text on the screen, or given beside.
        + "|^" + Polite + Asked + @"repren\w+" + Self + " (?:ce|cet|cette|ces|mon|ma|mes) (?:" + Texts + @"|passages?|extraits?|brouillons?|jet)\b"
        + "|^" + Polite + Asked + "(?:" + Reworks + @"\w*" + Self + " (?:en )?(?:plus|moins) " + Style + "|(?:(?:fais|faire|donne|donner|ecris|redige|propose)" + Self + " )?(?:une )?version (?:plus |moins )?" + Style + ")(?: stp| svp)?(?: ?:)?$", Options, Longest);
    // « Corrige El equipo no arranca desde ayer »: another language right after the order is the text itself.
    private static readonly Regex ChangesThis = new("^" + Polite + Asked + Reworks + @"\w*" + Self + " ", Options, Longest);
    // « Ce courrier est trop sec. Corrige-le »: the sentence before says what.
    private static readonly Regex ChangesIt = new("^" + Polite + Asked + "(?:(?:le|la|les) " + Reworks + @"\w*|" + Reworks + @"\w*-(?:le|la|les))\b", Options, Longest);
    private static readonly Regex Named = new(@"\b(?:" + Texts + "|" + Guides + @"|passages?|extraits?|brouillons?|jet|explications?|documents?|mots?)\b", Options, Longest);
    private static readonly Regex Broken = new(@"\b(?:ne|n') ?(?:part|partent|s'ouvre\w*|fonctionne\w*|marche\w*|s'affiche\w*|arrive\w*|repond\w*|demarre\w*|s'envoie\w*|veut|veulent)\b.{0,20}\b(?:pas|plus)\b|\b(?:bloque|plante|refuse)\w*\b", Options, Longest);
    // With a text on the screen, a few words are enough. « Plus de réseau » is none of them.
    private static readonly Regex OnDraft = new("^" + Polite + Asked + @"(?:(?:(?:fais|rends|mets|c'est|un peu|beaucoup|encore|en|le|la|et)[- ]?(?:le |la )?)*(?:plus|moins|trop) " + Style + @"\b|(?:une )?version " + Style + @"\b"
        + @"|(?:mets?|mettez|fais|refais|ecris|reecris|donne|et|la meme chose|pareil)?(?:[- ](?:le|la|moi|ca|moi[- ]ca))?(?: tout)? ?en (?:une|deux|trois|quatre|\d+) (?:phrase|ligne|mot|point|paragraphe)s?\b"
        + @"|(?:refais|recommence|reessaie|reecris|reformule|raccourcis|rallonge|simplifie|corrige|developpe|adoucis|resume|abrege|ameliore)(?:[- ](?:le|la|moi|ca|moi[- ]ca))?\b|(?:une )?(?:autre|nouvelle|deuxieme) (?:version|proposition|formulation|tournure)\b|(?:vouvoie|tutoie)\w*|(?:avec|sans) (?:le |du )?(?:tutoiement|vouvoiement|formule|objet|bonjour|signature|jargon|politesse)\b"
        + @"|(?:r?ajoute|precise|indique|mentionne|dis|dites|signale|rappelle)[rz]?(?:[- ](?:y|lui|leur))? (?:aussi |bien |plutot )?(?:que |qu'|une? (?:phrase|ligne|mot|objet|titre|formule|excuse|signature)|des excuses|la (?:date|duree|raison|signature)|l'(?:heure|objet)|le (?:numero|nom|lieu)|mon nom|les horaires|"")"
        + @"|(?:enleve|retire|supprime|garde|change|remplace|ote|coupe|modifie)[rz]? (?:juste |seulement )?(?:""|(?:[\w'-]+ ){0,3}(?:phrases?|lignes?|paragraphes?|mots?|formules?|titre|objet|signature|fin|debut|date|heure|bonjour|cordialement|politesse|ton|intro\w*|conclusion)\b|.+ par .+)"
        + @"|(?:commence|termine|finis|signe)[rz]? (?:par|avec|au nom|de la part)\b)", Options, Longest);

    // What a thing is: never what this screen says, nor what fails. « Tu peux me dire c'est quoi un proxy », « rappelle-moi la différence entre… » ask the same.
    private static readonly Regex Explains = new("^" + Polite + Asked + @"(?:(?:(?:re)?di(?:re|s|tes)|rappel\w+|savoir)(?:[- ](?:moi|nous))?,? )?(?:ce qu'est |ce que (?:veut dire|signifie) |(?:c'est quoi|c koi|c quoi|kesako|c'etait quoi|qu'est[- ]ce que c'est(?: que)?|qu'est[- ]ce qu(?:e |')(?!(?:on|ils?|elles?|je|tu|vous|nous|ca|cela)\b|[jt]'))(?: exactement| au juste| en fait)? ?(?=\S)|(?:que|ca) (?:veut|veulent) dire(?: quoi)? |que signifie(?:nt)? |(?:donne[- ]moi )?(?:la |une )?(?:definition|signification) (?:de |d'|du |des )|defini(?:s|ssez)(?:[- ]moi)? (?:ce qu'(?:est|un|une) |(?:le|la|les) (?:termes?|mots?|notions?|sigles?) )|a quoi (?:ca |cela )?(?:sert|servent) "
        + @"|(?:quelle (?:est )?|quelles sont |c'est quoi |il y a quoi comme |y a quoi comme )?(?:la |les |une )?differences? entre |comment (?:fonctionne|marche) une? )", Options, Longest);
    // An order to explain is one wherever it stands: « le chef demande pourquoi. Explique-moi à quoi sert un proxy ».
    private static readonly Regex Explaining = new("^" + Polite + Asked + @"(?:expliqu\w*" + Self + @" (?:en (?:une|deux|trois|quelques) (?:phrases?|mots) )?(?:(?:tres )?(?:simplement|clairement|brievement) )?(?:c'est quoi |ce qu'(?:est|un|une) |ce que (?:c'est (?:qu|une? |les? |la |l')|sont |fait |font |veut dire |signifie )|a quoi (?:sert|servent) |comment (?:fonctionne|marche)(?:nt)? "
        + @"|(?:la |les |le |l')?(?:differences?|notions?|principes?|roles?|concepts?|fonctionnement|interet|avantages|inconvenients|limites|bases)\b|une? )|(?:fais|faire|donne|donner)" + Self + @" (?:une |l')explication\b)", Options, Longest);
    // « Explique le cloud »: a name of a few words. « Explique la deuxième étape » speaks of the answer in hand.
    private static readonly Regex ExplainsName = new("^" + Polite + Asked + "expliqu\\w*" + Self + @" (?:(?:le|la|les|une?|des|du) |l')?(?!(?:comment|pourquoi|quoi|ca|cela|ce|tout|bien|encore|mieux|plus|moins|autrement|davantage|simple\w*|clair\w*|brievement|rapidement|vite|aussi|pas|stp|svp|s'il|moi|nous|lui|leur|en|a|au|aux|que|qu|si)\b)[\w./+-]+(?: [\w./+-]+){0,3}?(?: (?:stp|svp|s'il (?:te|vous) plait|simplement|simple))*(?: je (?:ne )?comprends (?:rien|pas)\b.*)?$", Options, Longest);
    private static readonly Regex OfAnswer = new(@"\b(?:etapes?|pistes?|manip\w*|gestes?|demarche|points?|suite|premier\w*|deuxiemes?|second\w*|dernier\w*|marche a suivre|commandes?|lignes?|reglages?|options?|operations?|actions?|phrases?|conseils?|fiches?|articles?|methodes?|choix|raisonnement|resultats?)\b", Options, Longest);
    // « Différence http https ».
    private static readonly Regex Compares = new("^" + Polite + @"(?:la |les )?differences? (?:entre )?[\w.+/-]+ (?:(?:et|vs|ou|/) )?[\w.+/-]+(?: stp| svp)?$", Options, Longest);
    // « Outlook, ça veut dire quoi ? », « un VLAN c'est quoi », « RAID kesako ? ». « Le scan vers mail, comment ça marche ? » may ask how to do it.
    private static readonly Regex ExplainsLast = new(@"^(?:et )?(?:un |une |le |la |les |l'|des )?[\w ./+'-]{2,40}?,? (?:c'est quoi|k[ei][sz]ako|quesaco|(?:ca |cela )?(?:veut dire|signifie) quoi|(?:ca|cela) (?:sert a|fait) quoi|a quoi (?:(?:ca|cela) )?(?:sert|servent)|(?:la |une )?(?:definition|signification)(?: de)?)(?: (?:exactement|au juste|en fait|deja|stp|svp))*$", Options, Longest);
    // « NTFS vs FAT32, différence ? »
    private static readonly Regex ComparesLast = new(@"^(?<pair>.{3,60}?),? (?:(?:c'est quoi|quelle est|quelles sont|(?:il )?y a quoi comme) )?(?:la |les |une )?differences?(?: entre(?: les (?:deux|2)| eux)?)?$", Options, Longest);
    private static readonly Regex Shown = new(@"\b(?:ce|cet|cette|ces|mon|ma|mes|notre|nos|votre|vos)\b|(?<!\bun )(?<!\bune )\b(?:erreurs?|codes?|messages?|voyants?|alertes?|problemes?|soucis?|pannes?|bugs?|icones?|symboles?|logos?|bips?|ecrans?|solutions?|procedures?|remede|reponse|cause|raison|statut|tickets?|incidents?|demandes?|prenom|nom|boutons?|lumieres?|lampes?|diodes?|leds?|touches?|fenetres?|bruits?|cables?|trucs?|machins?|couleurs?)\b"
        + @"|\b(?:ne|n') ?\S+.{0,40}\b(?:pas|plus|rien)\b|\b(?:bloque|plante|clignote|affiche|refuse|coupe)\w*\b|0x|\d{4,}|\bles (?:deux|trois|quatre|\d+)\b|""[^"" ]+ [^""]+""", Options, Longest);

    private static readonly Regex Forms = new("^.{0,12}c'est quoi|ce qu'est|ce que|qu'est[- ]ce|chaque solution", Options, Longest);
    private static readonly Regex Troubled = new(@"\b(?:ne|n') ?\S+.{0,40}\b(?:pas|plus|rien)\b|\b(?:bloque|plante|refuse|coupe)\w*\b|\b(?:erreurs?|pannes?)\b", Options, Longest);

    // GLPI is asked for these: a follow-up, a solution, a record.
    private static readonly Regex InGlpi = new(@"\b(?:suivi|suivis|solution|solutions|commentaire|commentaires|tache|taches)\b|\bdans (?:le |la |les |ce |cette |mon |ma )?(?:tickets?|glpi|demandes?|incidents?|fiches?)\b", Options, Longest);
    private static readonly Regex HowTo = new(@"^(?:\W*(?:bonjour|salut|et|ok|svp|stp)\W+)*(?:comment (?!(?:dit-on|on dit|dire|dis-tu|tu dis|vous dites|se dit|fonctionne|marche)\b)|pourquoi|ou |impossible|je n'arrive|on n'arrive|probleme|erreur)", Options, Longest);
    private const int LongestHead = 220, LongestNotion = 140, LongestOrder = 300, LeastText = 12, MostBefore = 4;
    private static readonly Regex Ended = new(@"[.!?…]+\s+|\s*\n\s*", Options, Longest);
    // The text that follows a comma, and not one more wish: « …, en gardant les dates ».
    private static readonly Regex Follows = new(@"[.!?]\s+(.+)$|,\s+(?!(?:en|et|sans|pour|avec|dans|mais|puis|tout|qui|que|de|stp|svp|merci|s'il)\b)(.+)$", Options, Longest);

    // An order that comes last: « Il écrit : "Gracias por su mensaje", traduis », « Relance pour le badge perdu, rédige quelque chose de direct ».
    private static readonly Regex Quoted = new(@"^(?<before>[^""]{0,200})""(?<text>.{8,})""[ ,.;:!?-]*(?<after>[^""]{4,100})$", Options | RegexOptions.Singleline, Longest);
    private static readonly Regex LastTranslates = new("^" + Polite + Asked + "(?:" + Verbs + @"\b|(?:donne|fais|envoie)\w*" + Self + @" (?:la |une )?traduction\b|(?:mets?|passe)\w*" + Self + "[- ](?:ca|cela|ceci|le|la|tout)(?: ca)? " + Tongue + @"\b)", Options, Longest);
    // « Corrige » after what a screen says is an order to repair it. « Reformule » or « rends ça plus poli » only speaks of a text.
    private static readonly Regex LastChanges = new("^" + Polite + Asked + "(?:(?:reformul|raccourci|rallong|reecri|adouci|simplifi|synthetis|clarifi|resum|abreg)\\w*" + Self + @"(?:-(?:le|la|les)| (?:ca|cela|ceci|tout))?(?! ?(?:le|la|les|l'|un|une|du|des|mon|ma|mes) ?(?!(?:ton|style|phrase|texte|tout)\b))|(?:rends?|mets?|fais|refais)\w*" + Self + "[- ](?:ca|cela|ceci|le|la|les) (?:(?:un peu|bien|beaucoup) )?(?:(?:plus|moins) |au propre)" + @")", Options, Longest);
    private static readonly Regex LastCorrects = new("^" + Polite + Asked + @"(?:corrig|amelior|repren)\w*" + Self + @"(?:[- ](?:ca|cela|ceci|le|la|les))?(?: (?:(?:les |mes )?fautes|l'orthographe|le ton|le style|la phrase|la formulation|et \w+.*|stp|svp|vite|(?:un peu|bien)|proprement))*$", Options, Longest);
    private static readonly Regex OnScreen = new(@"\b(?:affiche\w*|ecrans?|erreurs?|alertes?|fenetres?|pop-?up|codes?|bandeau|notifications?|imprimantes?|pc|postes?|serveurs?)\b", Options, Longest);
    private static readonly Regex LastWrites = new(@"[,.;:!?""] ?(?:et |puis |donc |alors )?" + Polite + Asked + @"(?:(?:redige|redigez|rediger|compose|composez)\b(?:.{0,80})|(?:ecris|ecrivez|ecrire|formule|formulez)(?:[- ](?:moi|nous|le|la|les|ca))*(?: (?:court|vite|bref|simple\w*|brievement|clair\w*|propre\w*|poliment|quelque chose|un truc|en|sans|avec)\b(?:.{0,60}))?|(?:prepare|propose|fais|donne|sors)[rz]?" + Self + @" (?:un (?:petit )?brouillon|une (?:premiere |petite )?version (?:(?:plus |moins |tres )?" + Style + @"|a (?:valider|envoyer|diffuser|relire|coller|afficher|imprimer)))\b(?:.{0,60})|(?:mets?|transforme|passe)[rz]?" + Self + @"[- ](?:ca|cela|le|la|tout)(?: ca)? (?:au propre|en (?:forme|(?:une? )?(?:petite? )?(?:" + Texts + "|" + Guides + @")))\b(?:.{0,60})|annonce[rz]?[- ](?:ca|cela|le|la)\b(?:.{0,60}))$", Options, Longest);
    // « La connexion plante tout le temps reformule plus pro »: nobody tells a trouble with these words. « Mes raccourcis » and « le résumé » are names.
    private static readonly Regex EndsReworded = new(@" (?:(?:reformule[rz]?|reecris|reecrivez|adoucis|synthetise[rz]?|abrege[rz]?)(?:[- ](?:moi|nous|le|la|les|ca|cela|ceci|tout))*|(?:resume|raccourcis)(?:[- ](?:moi|nous|ca|cela|ceci|tout))+)(?: (?:(?:un peu |bien )?(?:plus|moins) |en (?:plus |moins )?|de (?:maniere|facon) (?:plus |moins )?)" + Style + ")?(?: (?:stp|svp|vite))*$", Options, Longest);
    private static readonly Regex LastExplains = new(@"(?:, ?| )(?:et )?(?:(?:peux[- ]tu|tu peux) )?(?:m'|nous )?expliqu\w*(?:[- ](?:moi|nous))?(?: (?:ca|simplement|clairement|brievement|vite|sans jargon|en (?:simple|gros|bref|deux mots|une phrase)|la difference|les differences|stp|svp))*$", Options, Longest);
    private static readonly Regex Orders = new("^" + Polite + Asked + Verbs + @"\b", Options, Longest);
    private static readonly Regex Guiding = new(@"\b" + Guides + @"\b", Options, Longest);
    // The spelling or the tone is that of a text. « Je vois rien » is a trouble, and « bonjour, nous avons… » a letter.
    private static readonly Regex Worded = new(@"\b(?:fautes|orthographe|ton|style|phrase|formulation)\b", Options, Longest);
    private static readonly Regex Spoken = new(@"\b(?:bonjour|bonsoir|salut|cordialement|desolee?s?|nous (?:avons|vous)|je vous|merci (?:de votre|pour|d'avance|beaucoup|a vous))\b", Options, Longest);
    private static readonly Regex Reworked = new(@"\b(?:reformul|raccourci|rallong|reecri|adouci|synthetis|resum|abreg)\w*|\b" + Style + @"\b", Options, Longest);
    // « Je ne sais pas, explique-moi ce qu'est un VLAN », « on parle de latence, explique-moi ce que ça veut dire ».
    private static readonly Regex Unsure = new(@"^(?:\w+ )?(?:je|on|j'y) (?:ne |n')?(?:sais|sait|connais|connait|comprends|comprend)\b.{0,30}$", Options, Longest);
    private static readonly Regex Heard = new(@"^(?:et )?(?:on|j'|ils?|elles?|tout le monde|(?:le|la|les|mon|ma|mes|une?) \w+) (?:me |nous |m'|n')?(?:parle|parlent|dit|disent|entend parler|entends parler)\b", Options, Longest);
    private static readonly Regex ExplainsIt = new("^" + Polite + Asked + @"expliqu\w*" + Self + @" (?:ce que (?:c'est|(?:ca|cela) (?:veut dire|signifie|fait|change))|a quoi (?:ca|cela) sert|comment (?:ca|cela) (?:marche|fonctionne))$", Options, Longest);
    private static readonly Regex Repairs = new(@"\b(?:(?:quoi|que) faire|comment|resou\w*|regl\w*|repar\w*|depann\w*|cause|solution|vient|probleme|marche)\b", Options, Longest);
    private static readonly Regex Pair = new(@"^(?:(?:entre )?[\w.+/-]+(?: [\w.+/-]+)?) (?:et|vs|ou|/|contre) [\w.+/-]+(?: [\w.+/-]+)?$", Options, Longest);

    // Read when nothing before told a text. What stands before the order is the text itself, or what it must say.
    private static TextRequest? ReadLast(string message)
    {
        var plain = WordRoots.Plain(message);
        if (HowTo.IsMatch(plain) || RelaisMessage.NamesTicket(message)) return null;
        if (Quoted.Match(plain) is { Success: true } quoted)
        {
            var (before, after) = (quoted.Groups["before"].Value, quoted.Groups["after"].Value.TrimEnd(' ', '.', '!', '?'));
            // « Traduis et dis-moi quoi faire » wants the trouble settled.
            if (Repairs.IsMatch(after)) return null;
            if (LastTranslates.IsMatch(after) || before.Length == 0 && InTongue.IsMatch(after)) return new(Translate);
            if (!OnScreen.IsMatch(before) && (LastChanges.IsMatch(after) || LastCorrects.IsMatch(after)
                && (Named.IsMatch(before) || Worded.IsMatch(after) || before.Length == 0 && Spoken.IsMatch(quoted.Groups["text"].Value)))) return new(Change);
        }
        // « Ce message, traduis-le en anglais : attention, sauvegarde en cours », « votre demande est en cours de traitement, traduis en espagnol ».
        var sign = plain.IndexOfAny([':', '"']);
        foreach (var end in sign < 0 ? new[] { plain.Length } : [sign, plain.Length])
        {
            var order = plain[..end].Trim(' ', ',', '.', '!', '?');
            if (order.LastIndexOf(',') is not (> 0 and var cut)) continue;
            var (head, asked, text) = (order[..cut].Trim(), order[(cut + 1)..].Trim(), end == plain.Length ? "" : plain[(end + 1)..].Trim(' ', '"'));
            if (Repairs.IsMatch(asked)) continue;
            if (Orders.IsMatch(asked) && (text.Length > 0 || head.Length >= LeastText && !Language.IsMatch(head))) return new(Translate);
            if (text.Length >= LeastText && !OnScreen.IsMatch(head) && !Broken.IsMatch(head) && (LastChanges.IsMatch(asked) && (Named.IsMatch(head) || Reworked.IsMatch(asked))
                || LastCorrects.IsMatch(asked) && (Named.IsMatch(head) || Worded.IsMatch(asked)))) return new(Change);
        }
        var told = plain.TrimEnd(' ', '.', '!', '?');
        if (EndsReworded.Match(told) is { Success: true, Index: >= LeastText }) return new(Change);
        if (LastWrites.IsMatch(told) && !InGlpi.IsMatch(told) && !OfRecords.IsMatch(told)) return new(Write) { Steps = Guiding.IsMatch(told) };
        if (told.LastIndexOf(", ", StringComparison.Ordinal) is > 0 and var comma)
        {
            var (head, asked) = (told[..comma], told[(comma + 2)..]);
            var clear = !Shown.IsMatch(head) && !Troubled.IsMatch(head);
            if (Explaining.IsMatch(asked) && (clear || Unsure.IsMatch(head)) && !Shown.IsMatch(Forms.Replace(asked, " ")) && !Troubled.IsMatch(asked) || clear && Heard.IsMatch(head) && ExplainsIt.IsMatch(asked)) return new(Explain);
        }
        if (told.Length <= LongestNotion && LastExplains.Match(told) is { Success: true } explains)
        {
            var notion = told[..explains.Index].Trim(' ', ',');
            // « RAID, explique-moi » names a thing that the trade knows. Of another name alone, nothing says that it is no trouble.
            if (!Shown.IsMatch(Forms.Replace(notion, " ")) && !Troubled.IsMatch(notion) && (ExplainsLast.IsMatch(notion) || explains.Value.Contains("difference", StringComparison.Ordinal) && Pair.IsMatch(notion) || !notion.Contains(' ') && Notions.Holds(notion))) return new(Explain);
        }
        return null;
    }

    /// <param name="draft">The page shows a text that this assistant wrote.</param>
    internal static TextRequest? Read(string message, bool draft = false)
    {
        try { return ReadOrder(message, draft) ?? ReadLast(message); }
        catch (RegexMatchTimeoutException) { return null; }
    }

    private static TextRequest? ReadOrder(string message, bool draft)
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
        if (given.Length > 0 && InTongue.IsMatch(order)) return new(Translate);
        if (Translates.IsMatch(order) && !(given.Length == 0 && (OfTool.IsMatch(order) || Nominal.IsMatch(order) && Amiss.IsMatch(order))))
        {
            // « Traduis en anglais bonne journée » holds its text without a sign before it.
            var left = Language.Replace(Translates.Replace(order, ""), " ").Trim(' ', ',', '.', '?', '!', '-');
            return Hindered.IsMatch(given.Length == 0 ? order : OfError.Replace(order, " ")) ? null : new(Translate) { Lacks = given.Length == 0 && !text && (left.Length < 3 || Regex.IsMatch(left, "^(?:ce|cet|cette|le|la|mon|ta|ton) " + Texts + "$|^(?:ca|cela|ceci|moi ca)$", RegexOptions.CultureInvariant)) };
        }
        if ((Changes.IsMatch(at >= 0 ? order + " :" : order) || Named.IsMatch(head) && !Broken.IsMatch(head) && ChangesIt.IsMatch(order)) && !InGlpi.IsMatch(order))
        {
            // « Corrige ce texte. Bonjour, … »: the text may follow without any sign.
            var follows = Follows.Match(plain);
            var next = follows.Groups[1].Value + follows.Groups[2].Value;
            // « Reprends ce texte, raccourcis-le » only orders twice.
            return new(Change) { Lacks = !text && (next.Length < LeastText || IsOrder(next.TrimEnd('.', '!', '?'), false)) };
        }
        if (at < 0 && head.Length == 0 && ChangesThis.Match(plain) is { Success: true } direct && GivenText.French(plain[direct.Length..]) == false) return new(Change);
        // What the thing does wrong, told after the order, makes it a trouble again. The rest of the sentence only says how to explain.
        var stop = plain.IndexOfAny(['.', '!', '?']);
        var (sentence, tail) = stop < 0 ? (plain, "") : (plain[..stop], plain[stop..]);
        if ((Explaining.IsMatch(sentence) || ExplainsName.IsMatch(sentence) && !OfAnswer.IsMatch(sentence)) && sentence.Length <= LongestHead && !Shown.IsMatch(Forms.Replace(sentence.Split(',')[0], " ")) && !Troubled.IsMatch(tail)) return new(Explain);
        // Every sentence was read for what follows, the first time.
        if (head.Length > 0) return null;
        var bare = plain.Trim(' ', '?', '.', '!');
        if (plain.Length <= LongestNotion && (Compares.IsMatch(bare) || Explains.IsMatch(plain) || ExplainsLast.IsMatch(bare)) && !Shown.IsMatch(Forms.Replace(plain, " "))) return new(Explain);
        if (ComparesLast.Match(bare) is { Success: true } compares && Pair.IsMatch(compares.Groups["pair"].Value) && !Shown.IsMatch(compares.Groups["pair"].Value)) return new(Explain);
        // What is told before the order, or after it, may hold any word: only the order itself is read. « Un mail d'excuses : le ticket a été clos trop tôt » is written too.
        if (Writes.Match(plain) is { Success: true } writes && !Refused(plain, writes) && !(Personal.IsMatch(writes.Value) && Hindered.IsMatch(plain))) return new(Write) { Steps = writes.Groups["guide"].Success };
        if (Wanted.Match(plain) is { Success: true } wanted && !Refused(plain, wanted)) return new(Write) { Steps = wanted.Groups["guide"].Success };
        return InShort.IsMatch(plain.TrimEnd(' ', '.', '!', '?')) && !Amiss.IsMatch(plain) ? new(Write) : null;
    }

    /// <summary>Whether these words, read as a plain text, begin by ordering a translation or a change.</summary>
    internal static bool IsOrder(string plain, bool translate) => translate ? Translates.IsMatch(plain) || LastTranslates.IsMatch(plain) || InTongue.IsMatch(plain)
        : Changes.IsMatch(plain + " :") || ChangesIt.IsMatch(plain) || LastChanges.IsMatch(plain) || LastCorrects.IsMatch(plain);
    /// <summary>What such an order says beside its verb and its language.</summary>
    internal static string BesideOrder(string plain, bool translate) => translate
        ? Language.Replace(FirstSaid.Replace(LastTranslates.Replace(Translates.Replace(plain, " "), " "), " "), " ")
        : Tone.Replace(Head.Replace(plain, " "), " ");
    private static readonly Regex Head = new("^" + Polite + Asked + "(?:" + Reworks + @"|relis|relire|relisez|mets|mettre|mettez|rends|rendre|rendez|transform|adapt|ortho|repren|fais|faire|donne|ecris|redige|propose|refais)\w*(?:-(?:le|la|les))?" + Self, Options, Longest);
    private static readonly Regex Tone = new(@"\b(?:fautes?|orthographe|grammaire|ponctuation|conjugaison|accords|ton|style|formulation|version|un peu|bien|beaucoup|plus|moins|trop|au propre|propres?|proprement|correct\w*|calme\w*|" + Style + "|(?:" + Reworks + @"|relis|rends|mets|refais|repren)\w*(?:-(?:le|la|les))?)\b", Options, Longest);
    // « Un mail reçu en espagnol » says in which language it was written, and « la traduction française » in which one it is wanted.
    private static readonly Regex FirstSaid = new(@"\b(?:recue?s?|ecrite?s?|redigee?s?|arrivee?s?) " + Tongue + @"\b|\b(?:francaise|anglaise|allemande|espagnole|italienne)\b", Options, Longest);
    internal static int Tongues(string plain) => Language.Count(FirstSaid.Replace(plain, " "));
    /// <summary>The language that these words ask for, written as it is.</summary>
    internal static string? TongueIn(string plain)
    {
        if (Regex.Match(plain, @"\btraduction (francais|anglais|allemand|espagnol|italien)(?:e|ne)\b", Options, Longest) is { Success: true } named) return Accented(named.Groups[1].Value);
        return Language.Match(FirstSaid.Replace(plain, " ")) is { Success: true, Value: var said } ? Accented(said[(said.LastIndexOf(' ') + 1)..]) : null;
        static string Accented(string name) => name switch { "francais" or "french" or "fr" => "français", "english" or "ang" or "eng" => "anglais", "esp" => "espagnol", "neerlandais" => "néerlandais", _ => name };
    }

    // « Donne-moi la procédure pour changer un toner » asks for what is known, and « le mail de Paul » for a thing that exists.
    private static readonly Regex Known = new(@"\b(?:donne|trouve|envoie|envoye|propose|fais|faire|faites|cherche)\w*(?:[- ](?:moi|nous))? (?:le|la|les|l'|ce|cet|cette|mon|ma|mes) ?(?:[\w-]+ ){0,2}?\w+$|\b(?:donne|trouve|cherche|propose)\w*(?:[- ](?:moi|nous))? (?:une?|des|la|le|les) (?:[\w-]+ ){0,2}?" + Guides + "$", Options, Longest);
    private static readonly Regex OfRecords = new(@"\b(?:resumes?|rapports?|bulletins?|comptes?[- ]rendus?)\b.*\b(?:tickets?|incidents?|demandes?)\b", Options, Longest);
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

    // « Plus court », said alone, takes two words out of a small model. A number of words is followed.
    private static readonly Regex Shorter = new(@"\b(?:plus (?:court\w*|bref|breves?|concis\w*|resserre\w*)|(?:trop|moins) long\w*|raccourci\w*|abrege\w*|synthetis\w*|shorten\w*)\b", Options, Longest);
    private static readonly Regex Sized = new(@"\d|\b(?:une?|deux|trois|quatre|cinq|dix|quelques) (?:phrases?|lignes?|mots?|points?|paragraphes?)\b", Options, Longest);
    /// <summary>The order that changes a text, with the length that a shorter one may have.</summary>
    internal static string Measured(string order, string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        var plain = WordRoots.Plain(order);
        return words < LeastShortened || !Shorter.IsMatch(plain) || Sized.IsMatch(plain) ? order : $"{order.TrimEnd(' ', '.', '!', ':')} : {(words + 9) / 10 * 5} mots au plus";
    }
    private const int LeastShortened = 14, LeastAdded = 3, MostAdded = 3, LongestAdded = 160;

    // « Dès demain matin », « avant vendredi », « 45 minutes »: a day, an hour or a number is a promise or a fact. « Bonne soirée » is none, and « 2) » only counts lines.
    private static readonly Regex Moment = new(@"(?<!^|\d)\d+|^\d+(?!\d*\))|(?<!\bbon |\bbonne )\b(?:demain|aujourd'hui|hier|matin(?:ee)?|midi|soir(?:ee)?|lundi|mardi|mercredi|jeudi|vendredi|samedi|dimanche|week-?end|semaines?|mois|janvier|fevrier|mars|avril|mai|juin|juillet|aout|septembre|octobre|novembre|decembre)\b", Options, Longest);
    private static readonly string[] Counted = "zero un deux trois quatre cinq six sept huit neuf dix onze douze".Split(' ');
    private static IEnumerable<string> Moments(string plain) => Moment.Matches(plain).Select(found => found.Value switch { "matinee" => "matin", "soiree" => "soir", "midi" => "12", "weekend" => "week-end", var value => value.TrimStart('0').TrimEnd('s') }).Where(value => value.Length > 0);
    // « Pourriez-vous », « veuillez », « nous vous remercions » ask or greet: they tell nothing that could be false.
    private static readonly Regex Asks = new(@"^(?:et )?(?:veuillez|merci|n'hesitez|[\w']+-vous|(?:je|nous) (?:rest|demeur)\w+|(?:je|nous) vous (?:\w+ )?(?:invit|pri|remerci|souhait|recommand|demand)\w*)\b", Options, Longest);
    /// <summary>What the model told on its own: a sentence that holds no word of what was asked or given, or a day, an hour, a number that nobody said. A text
    /// that is changed says the same with other words: there, only the day, the hour and the number tell.</summary>
    internal static IEnumerable<string> Added(string written, string given, bool reworded = false)
    {
        var known = TicketLibraryResolutionService.RelaisContentWords(given).ToHashSet(StringComparer.Ordinal);
        var told = WordRoots.Plain(given);
        var moments = Moments(told).Concat(told.Split(' ', '\n', ',', '.', '\'', '-').Select(word => Array.IndexOf(Counted, word)).Where(number => number > 0).Select(number => number.ToString(CultureInfo.InvariantCulture))).ToHashSet(StringComparer.Ordinal);
        foreach (var sentence in Ended.Split(written).Select(part => part.Trim(' ', '.', '!', '-', '•')).Where(part => part.Any(char.IsLetter)))
        {
            var plain = WordRoots.Plain(sentence);
            if (Moments(plain).Any(moment => !moments.Contains(moment)) || !reworded && !Asks.IsMatch(plain) && TicketLibraryResolutionService.RelaisContentWords(sentence).Where(word => !Usual.Contains(word)).ToList() is { Count: >= LeastAdded } words && !words.Any(known.Contains))
                yield return sentence;
        }
    }
    // « Corrige » may find nothing to change. Any other order gives other words.
    private static readonly Regex Corrects = new(@"\b(?:corrig\w*|correct\w*|fautes?|orthograph\w*|grammair\w*|relis\w*|relire|proofread\w*|verifi\w*|accents?|ponctuation)\b", Options, Longest);
    private static readonly Regex NoWord = new(@"[^\p{L}\p{N}]+", Options, Longest);
    private const int LeastCompared = 3;
    /// <summary>The model gave back what it had to translate, or to say otherwise.</summary>
    internal static bool Unchanged(TextRequest wanted, string order, string given, string written)
    {
        static string[] Words(string text) => NoWord.Split(WordRoots.Plain(text)).Where(word => word.Length > 0).ToArray();
        var (before, after) = (Words(given), Words(written));
        if (after.Length < LeastCompared || wanted.Kind is not (Translate or Change) || wanted.Kind == Change && Corrects.IsMatch(WordRoots.Plain(order))) return false;
        var known = before.ToHashSet(StringComparer.Ordinal);
        // A name, a number or a word like « service » is the same in both languages. Nine words out of ten are not.
        return wanted.Kind == Change ? before.SequenceEqual(after) : after.Count(known.Contains) * 10 >= after.Length * 9;
    }
    /// <summary>These sentences, as the person is told of them. A procedure or an explanation is all from the model, and a translation holds other words.</summary>
    internal static string Remark(TextRequest wanted, string written, string given) => wanted is { Steps: false, Kind: Write or Change }
        && Added(written, given, wanted.Kind == Change).Take(MostAdded).Select(sentence => $"« {RelaisVectors.Cut(sentence, LongestAdded)} »").ToList() is { Count: > 0 } added ? "Ajouté par le modèle, à vérifier : " + string.Join(" ", added) : "";
    /// <summary>The same of a ticket told in a few lines: each of them must hold something of the ticket.</summary>
    internal static string Remark(TicketDigest digest, string lines) =>
        Added(string.Join('\n', lines.Split('\n').Select(line => line[(line.IndexOf(" : ", StringComparison.Ordinal) is > 0 and < 12 and var label ? label + 3 : 0)..])), digest.Given).Take(MostAdded)
            .Select(sentence => $"« {RelaisVectors.Cut(sentence, LongestAdded)} »").ToList() is { Count: > 0 } added ? "Ajouté par le modèle, à vérifier : " + string.Join(" ", added) : "";
    private static readonly HashSet<string> Usual = new("bonjour bonsoir madame monsieur objet merci remercier remercions patience comprehension cooperation collaboration confiance attention avance excuser excuses gene genee occasionner occasionnee desole desoles regrettons prier prions veuillez bien vouloir cordialement salutations respectueuses distinguees agreer expression sentiments meilleures bonne journee soiree disposition disposer besoin question questions renseignement renseignements complementaire hesiter hesitez contacter contactez joindre repondre reponse equipe service support informatique technique rester restons reste revenir reviens vite bientot rapidement possible aide aider assistance suite demande message".Split(' ')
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
