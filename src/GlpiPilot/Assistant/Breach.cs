using System.Text.RegularExpressions;

namespace GlpiPilot.Assistant;

/// <summary>Whether somebody may have got in: a link that was followed, a password given away, files held for a ransom, a computer lost. The person is then told to
/// leave the network or to block a device, so the message must say both what happened and to what. « Quand j'entre mon mot de passe, un message d'erreur s'affiche »,
/// « un message étrange après la mise à jour » and « j'ai perdu le son sur mon PC » are breakdowns. The rules read a plain text: lower case, no accent, straight quotes.</summary>
internal static class Breach
{
    private const RegexOptions Options = RegexOptions.CultureInvariant;
    // The words of one same group: none that opens another clause or names another thing, nor what a screen shows.
    private const string Near = @"(?: (?!(?:et|mais|puis|avec|message|erreur|quand|car|un|une)\b)[\w'-]+)", Then = @"(?: (?!(?:et|mais|puis|pour|quand|car|ticket|incident|demande)\b)[\w'-]+)";
    private const string Secret = @"(?:mots? de passe|mdp|identifiants?|logins?|codes?|coordonnees bancaires|cartes? (?:bancaires?|bleue)|numeros? de carte)";
    private const string Sent = @"(?:liens?|pieces? jointes?|pj|(?:e-?)?mails?|courriels?|sms|textos?|qr ?codes?)", Shown = @"(?:messages?|pages?|sites?|fichiers?|formulaires?|documents?|programmes?|logiciels?|applications?|factures?)";
    private const string Wrong = @"(?:louches?|frauduleu\w+|malveillante?s?|verolee?s?|piegee?s?|infectee?s?|(?:de |d')(?:phishing|hameconnage|arnaque))", Odd = @"(?:suspecte?s?|bizarres?|etranges?|douteu\w+|chelous?)";

    // « Je n'ai pas cliqué », « sans ouvrir la pièce jointe » : what was not done harms nobody.
    private static readonly Regex Untouched = new(@"\b(?:n'\w+|ne|sans|pas|rien|jamais|ni)\b(?: (?!(?:que|et|mais|puis|donc)\b)\w+){0,3}? (?:cliqu|ouvr|ouvert|repond|rempli|telecharg|execut|install|scann|donn|communiqu|saisi|entre|tap)\w*", Options);
    // « Méfiez-vous des mails suspects », « aucun virus trouvé dans ce message » : the foot of a mail, which its ticket keeps. It tells nothing that was done.
    private static readonly Regex Sentence = new(@"[^.!?]+[.!?]*", Options), Gap = new(@"\r?\n[ \t]*(?=\r?\n|\p{Lu}|[\[*_-])|(?=\b(?:[Cc]ordialement|CORDIALEMENT|(?:Attention|ATTENTION|Prudence|PRUDENCE) ?:|Aucun virus|Garanti sans virus|Rappel d))", Options),
        Foot = new(@"\b(?:mefie[zr]?(?:-vous|-toi)|gare aux?|(?:soyez|restez|restons) (?:\w+ )?(?:vigilant|prudent|attentif)\w*|vigilance|signalez|evitez de|en cas de doute|verifiez (?:toujours|bien|l'expediteur|l'adresse)|(?:ne (?:jamais |pas )?|n')(?:cliqu|ouvr|repond|communiqu|donn|transmett)\w*(?:ez|er|ir|re)"
            + @"|aucun virus|sans virus|absence de virus|expediteurs? (?:externe|exterieur)s?|(?:provient|emane|vient) de l'exterieur|adresse (?:externe|exterieure)|lutte contre|rappel(?:le|lons)?)\b", Options);
    // « Message bizarre » says a fault of the screen, and « mail bizarre » an unknown sender.
    private static readonly Regex Lure = new(@"\b" + Sent + "(?:" + Near + @"{0,4}?) (?:" + Wrong + "|" + Odd + @")\b|\b" + Shown + "(?:" + Near + @"{0,3}?) " + Wrong
        + @"\b|\b(?:faux|fausse|drole de) (?:\w+ )?(?:" + Sent + "|" + Shown + @"|portail|service|support|technicien|conseiller)\b|\b(?:phishing|hameconnage|arnaques?|escrocs?|escroquerie)\b"
        + @"|\b(?:piege|soi-disant|pretendue?|se (?:fais\w+|fait) passer pour|pretend\w* (?:etre|venir))\b|\b(?:envoye|recu|venant|provenant)\w* (?:par |de |d')(?:un |une )?(?:adresse |expediteur )?inconnue?\b|\binconnue? (?:au telephone|par (?:mail|sms|telephone))\b"
        + @"|\b(?:page|site|portail|mail|message)(?: (?!(?:et|mais|puis)\b)\w+){0,2} (?:faux|fausse|bidon)\b|\b(?:programme|logiciel|truc) s'est (?:installe|lance|ouvert) (?:tout seul|sans)\b"
        + @"|\b(?:imit(?:e|ait|ant)|ressembl\w+ (?:au|a la|a un|a une) (?:vraie?|site|page|portail)|pas (?:le|la) (?:vraie?|bon site|bonne page))\b", Options);
    private static readonly Regex Acted = new(
        @"\b(?:clique(?:e|s|es)?|cliquant|vien\w+ (?:\w+ )?de cliquer)\b(?:(?: [\w']+){0,3}? (?:dessus|sur (?:\w+ ){0,3}?(?:" + Sent + "|" + Shown + @"|boutons?|images?|url|adresse))\b| ?(?:[.,;:!?)]|$)| (?:et|puis|mais|par|sans|dans)\b)"
        + @"|\bouvert(?:e|s|es|ure)?\b" + Then + "{0,3}? (?:" + Sent + "|" + Shown + @"|zip|pdf|images?)\b|\bl'(?:ai|a|avons|ont|avais|avait) (?:\w+ )?(?:ouverte?|telechargee?|executee?|installee?)\b|\b(?:" + Sent + "|fichiers?)" + Near + @"{0,3}? ouverte?s?\b"
        + @"|(?<!m'a )(?<!m'ont )(?<!nous a )\brepondu\b|\b(?:telecharge|execute|installe|lance|rempli|scanne|flashe)(?:e|s|es)?\b" + Then + "{0,3}? (?:l'|d')?(?:" + Sent + "|" + Shown + @"|zip|pdf|exe)\b|\b(?:fait|convaincue? de) (?:lui |leur )?(?:cliquer|ouvrir|telecharger|installer|taper|saisir|entrer|donner|dicter)\b|\bj'ai (?:tout )?(?:accepte|suivi|valide)\b|\bpris? la main\b"
        + @"|\b(?:donne|communique|fourni|transmis|entre|saisi|mis|tape|rentre|renseigne|laisse)(?:e|s|es)?\b(?: [\w']+){0,3}? (?:" + Secret + @"|(?:mes|ses) (?:acces|infos|informations|donnees|coordonnees))\b", Options);
    // The act and its odd object, in one breath: « j'ai ouvert un fichier bizarre ».
    private static readonly Regex Touched = new(@"\b(?:installer?|executer?|lancer?)e? (?:la|une|cette|sa) piece jointe\b|\b(?:clique(?:e|s|es)? (?:sur|dans)|repondu a|ouvert|telecharge|execute|installe|rempli|lance) (?:un|une|le|la|ce|cet|cette|des|les)(?: \w+)?? " + Shown + @"(?: \w+)? " + Odd + @"\b", Options);
    private static readonly Regex Disclosed = new(@"(?:(?<!m')(?<!nous )(?:\b(?:ai|a|avons|ont|avoir|ayant|avait|avais) (?:\w+ )?|\bvien\w+ de )(?:donne|communique|fourni|transmis|dicte|divulgue)r?\b(?: [\w']+){0,3}? (?:mon|mes|notre|nos)|\bet (?:donne|communique|fourni|transmis|envoye) (?:mon|mes)|\b(?:donnant|communiquant|fournissant|transmettant|dictant) (?:\w+ )?(?:mon|mes)|(?<!lui )(?<!leur )(?<!m')(?<!nous )\b(?:ai|a|avons|ont|avoir|ayant|avait|avais) (?:\w+ )?(?:donne|communique|fourni|transmis|dicte|divulgue)\b(?: [\w']+){0,3}? (?:son|ses|leurs?)) " + Secret
            + @"\b|(?<!m')\b(?:ai|a|avons|ayant|avoir) (?:donne|communique|fourni|transmis|dicte|envoye) (?:un|le|les|des) codes? (?:\w+ ){0,2}?recus?\b"
            + @"|\b" + Secret + @"\b.{0,60}\b(?:je (?:les |l'|le lui |la lui |les lui )ai|(?:il|elle) (?:l'|les |le lui |les lui )a) (?:donne|communique|fourni|transmis|dicte|envoye)(?:e|s|es)?\b", Options),
        Stranger = new(@"\b(?:clique\w*|liens?|sites?|pages?|sms|telephone|appel\w*|quelqu'un|inconnue?|formulaires?|mails?|faux|fausse|arnaque\w*|escroc\w*)\b", Options),
        Colleague = new(@"\b(?:a|au|aux) (?:(?:mon|ma|mes|un|une|son|sa|notre|nos) )?(?:collegues?|remplacante?s?|chef\w*|responsable|secretaire|equipe|assistante?|stagiaire|informaticien(?:ne)?|service informatique|dsi|technicien(?:ne)?(?! (?:de )?(?:microsoft|windows|apple|google)))\b", Options);
    private static readonly Regex Followed = new(@"\b(?:clique(?:e|s|es)?|vien\w+ (?:\w+ )?de cliquer) (?:\w+ ){0,2}sur (?:un|des) liens?\b.{0,80}\b(?:entre|saisi|mis|tape|rentre|renseigne|donne)\w{0,2} (?:\w+ ){0,2}?" + Secret + @"\b|\bclique\w*\b.{0,40}\b(?:donne|communique|fourni) (?:mon|mes) " + Secret + @"\b", Options);
    // Most are deceived without a doubt: a mail, its link, then a password. To choose a new one, or to join a meeting, is asked in the same way.
    private static readonly Regex Typed = new(@"\b(?:entre|saisi|mis|tape|rentre|renseigne|donne)(?:e|s|es)? (?:\w+ ){0,2}?(?:mon|mes|son|ses|le|les|un) " + Secret + @"\b", Options),
        Mailed = new(@"^(?=.*\b(?:liens?|clique(?:e|s|es)? (?:dessus )?(?:et|puis))\b)(?=.*\b(?:(?:e-?)?mails?|courriels?|sms|textos?|whatsapp|telegram|messenger|linkedin|facebook|instagram)\b)(?=.*\b(?:clique(?:e|s|es)?|ouvert (?:un|le|ce|son) lien)\b)(?!.*\b(?:reinitialis\w*|nouveau mot de passe|activ(?:er|ation)|inscription|invitation|visio\w*|reunion|teams|zoom|webex)\b)", Options);
    private static readonly Regex Caught = new(@"\b(?:appel|message|page|fenetre|pop-?up|site|mail)\b[^.!?]{0,50}\b(?:infecte|pirate|virus)\w*\b[^.!?]{0,60}\b(?:installe|telecharge|clique|appele|rappele|donne)(?:e|s|es)?\b|\b(?:entre|saisi|tape|rentre|donne)(?:e|s|es)? (?:mon|mes) " + Secret + @"\b[^.!?]{0,30}\bsans (?:reflechir|me mefier|verifier)\b|\bvictime (?:d'une? |de |d')(?:\w+ )?(?:phishing|hameconnage|arnaque|escroquerie|piratage|usurpation)\b|\bfait (?:avoir|pieger|arnaquer|hameconner|pirater|berner|escroquer|rouler)\b|\bon m'a (?:trompe|berne|arnaque|escroque|piege)\w*|\b(?:donne|envoye|communique|transmis)\w*\b.{0,40}\ba (?:un|une|des) inconnue?s?\b|\bfait (?:voler|prendre|soutirer) (?:mon|ma|mes|son|sa|ses) (?:comptes?|" + Secret
        + @")\b|\b" + Secret + @" (?:\w+ ){0,3}(?:vole|derobe|pirate)(?:e|s|es)?\b|\bperdu le controle de (?:mon|son|notre) (?:compte|poste|pc|ordinateur)\b", Options);

    // « Kaspersky bloque mon fichier en disant que c'est un virus » : it was stopped.
    private static readonly Regex Infected = new(
        @"\b(?:j'ai|j'aurais|on a|il y a|nous avons|presence d'|attrape|detecte|trouve|infecte par|bloque par|(?<!dit que )(?<!disant que )(?<!croit que )c'est) (?:un|des|le|les)? ?(?:virus|malware|logiciel malveillant|cheval de troie|trojan)\b"
        + @"|\bvirus (?:trouve|detecte|repere|confirme)\w*|\binfection (?:confirmee|detectee|par)\b|\b(?:virus|malware) a (?:chiffre|crypte|efface|supprime|bloque)\w*"
        + @"|(?<!dit que mon )(?<!dit que le )(?<!dit que votre )\b(?:poste|pc|ordinateur|portable|serveur|machine|telephone|tablette|mobile|cle usb)(?: (?:de |d')?\w+){0,2}? (?:est|semble|serait) (?!pas\b)(?:\w+ )?infectee?\b|\bcompte (?:\w+ ){0,2}(?:pirate|hacke|usurpe|compromis)\b"
        + @"|\b(?:compte|boite|messagerie|poste|pc|ordinateur|adresse)\b.{0,20}\benvo(?:ie|ye)\w*\b.{0,50}\b(?:tout seul|toute seule|sans que je|que je n'ai pas)\b|\b(?:mails?|messages?|sms|courriels?|compte)\b[^.!?]{0,60}\ba (?:mon|son) insu\b"
        + @"|\b(?:mails?|messages?|courriels?) (?:qui )?(?:sont |se sont |etaient |partent |s'envoient )(?:\w+ )?(?:tout )?(?:seule?s?|partis seuls)\b|\bcompte (?:\w+ )?a ete utilisee? (?:pour|par)\b|\bque je n'ai (?:pas|jamais) ecrit"
        + @"|\b(?:connexions?|sessions?|achats?|appareils?)\b[^.!?]{0,30}\bque je n'ai (?:pas|jamais) (?:cree|ouvert|fait|lance|reconnu)|\bconnexions? (?:inconnue|suspecte|inhabituelle|etrangere|non reconnue)s?\b[^.!?]{0,40}\b(?:compte|session|boite|messagerie|profil)\b"
        + @"|\b(?:quelqu'un|inconnue?s?) (?:est|a|s'est|sont|se sont) (?:\w+ )?(?:entree?s?|rentree?s?|introduite?s?|connectee?s?|accede|utilise|pris)\b.{0,14}\b(?:mon|ma|notre) (?:compte|session|boite|messagerie|poste|pc)\b"
        + @"|\bfichiers? (?:\w+ ){0,4}(?:chiffres|cryptes)\b.{0,60}\b(?:payer|paiement|rancon|bitcoins?|extensions? (?:inconnue|bizarre|etrange)s?)\b"
        + @"|\b(?:mon|son|le|un|notre) (?:compte|poste|ordinateur|pc|boite|messagerie|session)\b.{0,40}\b(?:pirate|hacke|usurpe|compromis)\w*|\bon m'a (?:pirate|hacke)\w*|\bpirater (?:mon|ma|son|sa|notre) \w+"
        + @"|\b(?:quelqu'un|inconnus?) (?:controlent?|prend le controle de|prennent le controle de) (?:mon|ma)\b|\b(?:quelqu'un|inconnus?) utilisent? (?:mon|ma) (?:compte|session|boite|messagerie|adresse)\b", Options);
    // The files of a person, held by somebody. Windows ciphers a disk too, and says its name.
    private static readonly Regex Held = new(@"\b(?:mes|ses|nos|leurs|les|tous les) (?:\w+ et (?:mes |ses |nos |les )?)?(?:fichiers|dossiers|documents|docs|photos) (?:sont|ont ete) (?:tous |toutes )?(?:chiffree?s|cryptee?s)\b", Options),
        Ciphered = new(@"\b(?:bitlocker|veracrypt|filevault|efs|7-?zip|cle de (?:recuperation|chiffrement))\b", Options);
    private static readonly Regex Ransom = new(@"\b(?:rancon|rancongiciel|ransomware)\b", Options), Harmless = new(@"\b(?:faux positif|a tort)\b|\b(?:bloque|detecte|signale|supprime|classe|considere|marque|quarantaine)\w*\b[^.!?]{0,40}\bpar erreur\b", Options), Taught = new(@"\b(?:formation|sensibilis\w+|exercice|simulation|campagne|prevention|proteger|protection (?:contre|anti))\b", Options);

    private const string Device = @"(?:ordinateur|pc|portable|telephone|smartphone|mobile|tablette|cle usb|badge|disque dur|iphone|ipad|poste (?:mobile|portable))", Gone = @"(?:perdu|vole|derobe|egare)(?:e|s|es)?";
    private const string Whose = @"(?:mon |ma |mes |son |sa |ses |notre |un |une |le |la |l')(?:ordinateur |telephone |pc |deux )?";
    private const string Places = @"(?:comptoir|chez (?:un|le) client|train|taxi|uber|vtc|metro|bus|tram|avion|aeroport|hotel|gare|restaurant|cafe|bar|parking)";
    private static readonly Regex Away = new(@"\b(?:" + Gone + @"|voler|derober)\b(?: (?:dans|pendant|lors de?) (?:\w+ )?\w+)?(?:,? (?!(?:le|la|les|un|une|des|du|mes|ses|sur|dans|de|a|avec|envoye)\b|l'|d')[\w']+){0,3}? " + Whose + Device + @"\b"
        + @"|(?<!sur )(?<!dans )(?<!depuis )(?<!de )\b" + Whose + Device + @"\b(?: (?!(?:le|la|les|un|une|mes|ses|mon|ma|et|mais)\b|l')[\w']+){0,3}? (?:(?:a ete|est|etait) " + Gone + @"|s'est fait (?:voler|derober))\b"
        + @"|\b" + Device + "(?: (?:pro|professionnel(?:le)?|portable|personnel(?:le)?|(?:de |d')(?:service|acces|travail|chantier|fonction|pret|secours|entreprise|astreinte)))? " + Gone + @"\b|\b(?:vol|perte) (?:de |d'|du |de la |de l')(?:mon |ma |son |sa |un |une )?" + Device
        + @"\b|\b(?:retrouve|trouve) plus (?:mon|ma|son|sa) " + Device + @"\b|\boublie (?:" + Whose + Device + @"\b.{0,30}\b" + Places + @"|dans \w+ " + Places + " " + Whose + Device + @")\b"
        + @"|\b" + Device + @"\b[^.!?]{0,40}\b(?:vole|derobe)(?:e|s|es)?\b|\b" + Device + @"\b(?: [\w']+){0,3}? (?:a )?disparue? (?:de |du |de la |dans )(?:mon |ma |notre |la |le )?(?:bureau|sac|sacoche|tiroir|casier|vestiaires?|voiture|salle|placard|poche|comptoir|table)\b"
        + @"|\b" + Device + @"\b[^.!?]{0,60}\b(?:cherche(?:e|s)? partout|nulle part|(?:sais|sait) plus ou (?:je l'ai|il l'a|elle l'a|on l'a|il est|elle est))\b|\b" + Device + @"\b[^.!?]{0,20}\bn'est plus (?:dans|sur) (?:mon|ma|le|la|son) (?:bureau|sac|sacoche|tiroir|casier|voiture|placard|poche|table)\b"
        + @"|\b" + Device + @"\b(?: [\w']+){0,3}? (?:oubliee?|laissee?|restee?) (?:dans|sur|a|au|chez)\b.{0,30}\b" + Places + @"\b", Options);

    internal static bool Lost(string message) => Away.IsMatch(Spoken(message));

    internal static bool Deceived(string message)
    {
        var told = Sentence.Matches(Spoken(message)).Select(sentence => (Said: sentence.Value, Done: Untouched.Replace(sentence.Value, " ")));
        var done = string.Concat(told.Where(sentence => !Foot.IsMatch(sentence.Said) || Acted.IsMatch(sentence.Done)).Select(sentence => sentence.Done));
        return Told(done, Acted, Lure) || Touched.IsMatch(done) || Told(done, Disclosed, Stranger, Colleague) || Followed.IsMatch(done) || Told(done, Typed, Mailed) || Caught.IsMatch(done)
            || Told(done, Infected, but: Harmless) || Told(done, Held, but: Ciphered) || Told(done, Ransom, but: Taught);
    }

    /// <summary>The message in the words of the person, without the sentences by which the foot of a mail warns everybody.</summary>
    internal static string Own(string message) => string.Concat(Sentence.Matches(Ended(message)).Select(sentence => sentence.Value).Where(sentence => !Foot.IsMatch(WordRoots.Plain(sentence)))).Trim();

    /// <summary>A new paragraph ends a sentence, as a full stop does: many people write none before their signature.</summary>
    private static string Ended(string message) => Gap.Replace(message, " . ");
    private static string Spoken(string message) => WordRoots.Plain(Ended(message));

    /// <summary>What was done, with what makes it a danger in the same breath, and nothing there that explains it. Further away, a long ticket speaks of something else.</summary>
    private static bool Told(string text, Regex act, Regex? mark = null, Regex? but = null) => act.Matches(text).Any(here =>
    {
        var near = text[Math.Max(0, here.Index - Breath)..Math.Min(text.Length, here.Index + here.Length + Breath)];
        return mark?.IsMatch(near) != false && but?.IsMatch(near) != true;
    });

    private const int Breath = 140;
}
