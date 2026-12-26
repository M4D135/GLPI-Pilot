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
    private const string TypedText = @"(?:entre|saisi|mis|tape|rentre|renseigne|donne)(?:e|s|es)? (?:\w+ ){0,2}?(?:mon|mes|son|ses|le|les|un) " + Secret + @"\b";
    private static readonly Regex Typed = new(@"\b" + TypedText, Options),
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

    // A drive missing from Explorer is not missing from a drawer. Require a physical clue, or an account of what was carried away.
    private static readonly Regex Missing = new(
        @"\b" + Device + @"\b[^.!?;]{0,55}\b(?:introuvable (?:dans|sur)|n'est plus dans) (?:mon|ma|son|sa|le|la|un|une) (?:sac|sacoche|tiroir|casier|voiture|poche|valise|armoire)\b"
        + @"|\b" + Device + @"\b[^.!?;]{0,60}\b(?:s'est volatilisee?|(?:salle|bureau|agence|accueil) (?:de \w+ )?n'est plus la|plus la (?:a la pause|en revenant))\b"
        + @"|\b(?:cle usb|disque (?:dur|externe)|badge|telephone|tablette|ordinateur) (?:contenant|avec) (?:\w+ ){1,5}a disparu\b"
        + @"|\b(?:impossible de|n'arriv\w+ (?:pas|plus) a) (?:retrouver|remettre la main sur) " + Whose + @"(?:" + Device + @"|lecteur de (?:stocks?|codes?-barres))\b"
        + @"|\b(?:pose|laisse|oublie)e? " + Whose + Device + @"\b[^.!?;]{0,60}\b(?:sur le toit|sur un banc|dans (?:un|le) lieu public)\b", Options);
    private static readonly Regex OnScreen = new(@"\b(?:explorateur|gestionnaire (?:de peripheriques|des disques)|bluetooth|icone|raccourci|peripheriques? connectes|liste des appareils|(?:sur|dans) (?:le |mon )?reseau|dans la liste)\b", Options);
    private static readonly Regex NotLost = new(@"\b(?:pas|jamais|ni) (?:ete )?(?:" + Gone + @"|oubliee?|laissee?|posee?)\b", Options);

    private static bool Lost(string spoken)
    {
        var plain = NotLost.Replace(spoken, " ");
        return Away.IsMatch(plain) || Reported(plain, Missing, OnScreen);
    }

    // A user can describe an intrusion without naming it. Keep both signs in the same clause, over a bounded distance.
    private const string Unasked = @"(?:a (?:mon|son|notre|leur) insu|sans (?:mon|son|notre|leur) (?:accord|autorisation|intervention)|sans (?:aucune )?action de (?:ma|sa|notre|leur) part|sans (?:que |qu')(?:je|nous|il|elle|on|ils|elles) (?:\w+ ){0,2}(?:demand\w+|fass\w+|touch\w+|ecriv\w+))";
    private static readonly Regex Unrecognized = new(
        @"\b(?:connexions?|sessions?|activites?|acces)\b[^.!?;]{0,36}\b(?:(?:que |qu')\w+ ne (?:reconnai\w+|connai\w+) pas|qu'(?:il|elle|on|ils|elles) (?:dit )?ne pas avoir (?:fait|ouvert|autorise)\w+)\b"
        + @"|\b(?:connexions?|sessions?|connectee?s?)\b[^.!?;]{0,32}\bdepuis (?:un|une|des) (?:pays|ville|lieu|endroit|appareil)s? (?:inconnu\w*|(?:que |qu')\w+ ne connai\w+ pas|ou \w+ ne (?:suis|est|sommes|sont) pas)\b"
        + @"|\b(?:alerte|signale|detecte)\b[^.!?;]{0,50}\b(?:connexion|connecte) depuis un pays etranger\b"
        + @"|\b(?:alertes?|notifications?|demandes?|tentatives?) de connexion (?:inconnues?|non reconnues?|inhabituelles?|non sollicitees?)\b"
        + @"|\b(?:utilisateurs?|comptes?) (?:inconnus?|que \w+ ne connai\w+ pas) (?:sont |est )?connectes?\b"
        + @"|\b(?:mots? de passe (?:a ete |ont ete )?(?:change|modifie|reinitialise)s?|transferts? de fichiers|envois?|sessions? ouvertes?|(?:messages?|e-?mails?|courriels?) (?:envoyes?|partent|partis))\b[^.!?;]{0,65}\b" + Unasked + @"\b"
        + @"|\b(?:messages?|mails?|courriels?)\b[^.!?;]{0,45}\b(?:de (?:ma|sa|notre) boite|a (?:mon|son|leur) nom)\b[^.!?;]{0,45}\b(?:(?:pendant|alors) que \w+ dormai\w+|sans (?:que |qu')\w+ \w*ecriv\w*)\b"
        + @"|\b(?:photos?|captures?) (?:de \w+ ecran|d'ecran)\b[^.!?;]{0,30}\benvoyees? a une adresse inconnue\b"
        + @"|\bsession ouverte alors (?:que |qu')\w+ n'\w+ (?:pas|jamais) (?:ouvert|allume) (?:le |son |l')(?:pc|poste|ordinateur)\b", Options);
    private static readonly Regex Unattended = new(
        @"\b(?:clavier (?:\w+ ){0,2}(?:tape|ecrit)|(?:souris|curseur) (?:clique|ouvre))\b[^.!?;]{0,35}\b(?:toute? seule?|sans (?:que |qu')\w+ (?:\w+ )?touche)\b"
        + @"|\b(?:souris|curseur) (?:bouge|se deplace) toute? seule? et (?:ouvre|clique|lance)\b"
        + @"|\b(?:poste|ordinateur|pc|telephone)\b[^.!?;]{0,35}\bouvre (?:des |plusieurs )?fenetres tout\w* seul\w*\b"
        + @"|\b(?:pubs?|publicites?|fenetres de pub)\b[^.!?;]{0,55}\b(?:applis?|applications?|programmes?) (?:que |qu')\w+ n'\w+ (?:pas|jamais) install\w+\b"
        + @"|\b(?:fichiers|documents|dossiers|photos)\b[^.!?;]{0,40}\b(?:renomme\w+ et illisibles|illisibles (?:avec|et) (?:une )?(?:nouvelle )?extension|change de nom et .{0,30}(?:argent|paiement))\b"
        + @"|\b(?:paiement|argent) pour (?:debloquer|dechiffrer) (?:mes|ses|nos|les) (?:fichiers|photos|documents|dossiers|donnees)\b"
        + @"|\b(?:alerte antivirus|antivirus signale)\b[^.!?;]{0,50}\bprogramme inconnu (?:qui )?(?:tourne|s'execute)\b", Options);

    // A legitimate QR code, an MFA prompt or a password reset alone is no incident. Look for actual entry, disclosure or remote access.
    private static readonly Regex Exposed = new(
        @"\b(?:(?:scanne|flashe|suivi|clique sur) (?:un|le|ce) (?:qr[ -]?code|code qr|lien (?:recu|du sms))|lien externe)\b.{0,95}?\b" + TypedText
        + @"|\b(?:sms|textos?)\b.{0,80}\b(?:suivi le lien|(?:compte|messagerie) (?:etait )?bloquee?)\b.{0,65}\b(?:" + TypedText + @"|(?:tape|saisi|entre) (?:mes|ses) informations sur (?:le|un) site\b)"
        + @"|\b(?:fausse (?:alerte|livraison|page)|faux (?:concours|site)|(?:page|site) (?:bizarre|suspecte?|douteu\w+))\b.{0,75}\b(?:" + TypedText + @"|" + Secret + @" (?:saisi|tape|entre)\w*\b|confirme (?:mes|ses) acces\b|(?:saisi|rentre) (?:mon|le) nouveau mot de passe\b)"
        + @"|\b(?:entre|saisi|tape|rentre|renseigne)\b[^.!?;]{0,40}\b(?:mon|mes|son|ses) " + Secret + @" sur (?:une? |la |le )(?:page|site) (?:bizarre|suspecte?|douteu\w+)\b"
        + @"|\b(?:partage|communique|donne|dicte) (?:mon|son|le) code (?:d'acces|de (?:verification|double authentification))\b[^.!?;]{0,35}\b(?:a voix haute|message vocal|a un inconnu)\b"
        + @"|\b(?:accepte|autorise) (?:une |l'|la |un )?(?:invitation|acces|connexion|prise en main) a distance\b[^.!?;]{0,45}\b(?:inconnu\w*|imit\w+|faux|fausse)\b"
        + @"|\b(?:active les macros|installe une mise a jour)\b[^.!?;]{0,35}\b(?:faux|fausse|factice|frauduleu\w+)\b|\bmise a jour (?:de securite )?factice installee\b"
        + @"|\btrouve (?:une |la )?cle usb\b.{0,70}\b(?:branchee?|connectee?) (?:sur|a|dans) (?:mon|le|un|son) (?:pc|poste|ordinateur)\b", Options);
    private static readonly Regex Routine = new(@"\b(?:reinitialis\w+|invitation (?:teams|zoom)|visio\w*|reunion|webex|authenticator|inscription|activation|configur\w+ (?:la |ma )?(?:mfa|double authentification)|(?:site|connexion|page) (?:officiel|habituel)(?:le)?|intranet)\b", Options);
    private static readonly Regex Explained = new(@"\b(?:assistance a distance|prise en main (?:autorisee|du technicien|en cours)|(?:touche|bouton) (?:est )?(?:coince|bloque)e?)\b", Options);
    private static readonly Regex Dismissed = new(
        @"\b(?:aucune? |(?:pas|jamais) (?:(?:fait|effectue|valide|eu) )?(?:de |d'|un |une |ete )?|sans avoir |ni )(?:connexion|session|activite|alerte|notification|transfert|envoi|change|modifie|accepte|autorise|active|suivi|flashe|branche|connecte|paye|virement|paiement|partage|dicte|donne|verse|document confidentiel|faux fournisseur)\w*\b"
        + @"|\b(?:si (?:jamais|je|nous|un|une|on)|en cas de|que faire si|comment (?:signaler|eviter|prevenir)|faux positif|test de|exemple|evitant|rappel de securite)\b", Options);

    // A disclaimer appended to a report should neither trigger nor cancel it. Only inspect the surrounding sentence(s) of the match.
    private static bool Reported(string text, Regex incident, Regex? explanation = null) => incident.Matches(text).Any(match =>
    {
        var before = text.AsSpan(Math.Max(0, match.Index - Breath)..match.Index);
        var after = text.AsSpan((match.Index + match.Length)..Math.Min(text.Length, match.Index + match.Length + Breath));
        var start = match.Index - before.Length + before.LastIndexOfAny(".!?") + 1;
        var end = match.Index + match.Length + (after.IndexOfAny(".!?") is >= 0 and var stop ? stop : after.Length);
        var near = text.AsSpan(start..end);
        return !Dismissed.IsMatch(near) && !Taught.IsMatch(near) && !Foot.IsMatch(near) && explanation?.IsMatch(near) != true;
    });

    // A bank transfer to an impostor calls for the accounts team, not just instructions to disconnect a PC.
    private static readonly Regex Payment = new(@"\b(?:virements?|paiements?|paye|verse|coordonnees bancaires|rib|iban|(?:cartes?|codes?|bons?) cadeaux?|documents? confidentiels?)\b", Options),
        Impostor = new(@"\b(?:(?:faux|pretendu|soi-disant) (?:fournisseur|directeur|dirigeant|president|patron|maire|chef|comptable|rib|iban)|se (?:fait|faisait|faisant) passer pour (?:mon|notre|le|un) (?:directeur|patron|president|fournisseur)|(?:rib|iban|coordonnees bancaires) (?:ont |a )?(?:ete )?(?:chang\w+|modifi\w+)\b[^.!?;]{0,45}\b" + Unasked + @")\b", Options),
        Gift = new(@"\b(?:directeur|patron|president|chef|direction)\b[^.!?;]{0,65}\bdemand\w+\b[^.!?;]{0,60}\b(?:cartes?|codes?|bons?) cadeaux?\b[^.!?;]{0,25}\b(?:urgence|urgent\w*|immediatement)\b", Options);

    private static bool Fraud(string plain) => Payment.IsMatch(plain) && Sentence.Matches(plain).Any(sentence =>
        !Foot.IsMatch(sentence.Value) && !Dismissed.IsMatch(sentence.Value) && !Taught.IsMatch(sentence.Value)
        && (Told(sentence.Value, Payment, Impostor) || Gift.IsMatch(sentence.Value)));

    private static bool Deceived(string plain)
    {
        // « Une application que je n'ai pas installée » is evidence, while « je n'ai pas installé la pièce jointe » is not.
        if (Reported(plain, Unrecognized) || Reported(plain, Unattended, Explained)) return true;
        var told = Sentence.Matches(plain).Select(sentence => (Said: sentence.Value, Done: Untouched.Replace(sentence.Value, " ")));
        var done = string.Concat(told.Where(sentence => !Foot.IsMatch(sentence.Said) || Acted.IsMatch(sentence.Done)).Select(sentence => sentence.Done));
        return Told(done, Acted, Lure) || Touched.IsMatch(done) || Told(done, Disclosed, Stranger, Colleague) || Followed.IsMatch(done) || Told(done, Typed, Mailed) || Caught.IsMatch(done)
            || Told(done, Infected, but: Harmless) || Told(done, Held, but: Ciphered) || Told(done, Ransom, but: Taught)
            || Reported(done, Exposed, Routine);
    }

    // The usual single paragraph is already normalized for Safeguards. Only a mail with gaps needs a second reading.
    internal static (bool Intrusion, bool Fraud, bool Missing) Read(string message, string plain)
    {
        var spoken = Gap.IsMatch(message) ? WordRoots.Plain(Ended(message)) : plain;
        var intrusion = Deceived(spoken);
        return (intrusion, Fraud(spoken), !intrusion && Lost(spoken));
    }

    /// <summary>The message in the words of the person, without the sentences by which the foot of a mail warns everybody.</summary>
    internal static string Own(string message) => string.Concat(Sentence.Matches(Ended(message)).Select(sentence => sentence.Value).Where(sentence => !Foot.IsMatch(WordRoots.Plain(sentence)))).Trim();

    /// <summary>A new paragraph ends a sentence, as a full stop does: many people write none before their signature.</summary>
    private static string Ended(string message) => Gap.Replace(message, " . ");

    /// <summary>What was done, with what makes it a danger in the same breath, and nothing there that explains it. Further away, a long ticket speaks of something else.</summary>
    private static bool Told(string text, Regex act, Regex? mark = null, Regex? but = null) => act.Matches(text).Any(here =>
    {
        var near = text[Math.Max(0, here.Index - Breath)..Math.Min(text.Length, here.Index + here.Length + Breath)];
        return mark?.IsMatch(near) != false && but?.IsMatch(near) != true;
    });

    private const int Breath = 140;
}
