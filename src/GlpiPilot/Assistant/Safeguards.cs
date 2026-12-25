using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Assistant;

/// <summary>What is never left to a model: an alert to raise, a risk to announce, and the orders that somebody wrote into a ticket for it to follow.</summary>
internal static class Safeguards
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;

    // Read on a plain text: lower case, no accent, straight quotes.
    private static readonly Regex Deceived = new(
        @"\b(?:clique|ouvert|repondu|rempli|telecharge|execute|scanne)\w*\b.{0,60}\b(?:lien|piece jointe|qr code|formulaire|fichier|mail|message|site)\b.{0,40}\b(?:suspect|bizarre|louche|etrange|frauduleu|douteu|hameconnage|phishing|arnaque|pirat|faux)\w*"
        + @"|\b(?:lien|piece jointe|qr code|mail|message|site)\b.{0,20}\b(?:suspect|bizarre|louche|etrange|frauduleu|douteu|hameconnage|phishing|arnaque|faux)\w*\b.{0,80}\b(?:clique|ouvert|repondu|rempli|telecharge|execute|entre|saisi|donne|mis|tape)\w*"
        + @"|\b(?:donne|communique|envoye|entre|saisi|mis|tape|rempli)\w*\b.{0,30}\b(?:mon|mes|son|ses|le|les) (?:mots? de passe|identifiants?|codes?(?: de carte| bancaires?)?)\b.{0,60}\b(?:lien|site|mail|message|telephone|sms|quelqu'un|inconnu|formulaire|arnaque|escroc)\b"
        + @"|\b(?:lien|site|mail|message|sms|formulaire)\b.{0,60}\b(?:donne|communique|entre|saisi|mis|tape|rempli)\w*\b.{0,30}\b(?:mon|mes|son|ses|le|les) (?:mots? de passe|identifiants?|codes? de carte|codes? bancaires?)\b", Options);
    private static readonly Regex Infected = new(
        @"\b(?:j'ai|j'aurais|on a|il y a|nous avons|presence d'|attrape|detecte|trouve|infecte par|c'est) (?:un|des|le|les)? ?(?:virus|malware|logiciel malveillant|cheval de troie|trojan|rancongiciel|ransomware)\b"
        + @"|\b(?:rancon|rancongiciel|ransomware)\b|\bfichiers? (?:\w+ ){0,4}(?:chiffres|cryptes)\b.{0,60}\b(?:payer|rancon|bitcoin|extension|message|demande)\b"
        + @"|\b(?:mon|son|le|un|notre) (?:compte|poste|ordinateur|pc|boite|messagerie|session)\b.{0,20}\b(?:pirate|hacke|usurpe|compromis)\w*|\bon m'a (?:pirate|hacke)\w*|\bquelqu'un (?:controle|prend le controle|utilise) (?:de )?(?:mon|ma)\b", Options);
    private static readonly Regex Missing = new(
        @"\b(?:perdu|vole|derobe|oublie dans (?:le|un)|egare)\w*\b.{0,14}\b(?:mon|ma|mes|son|sa|ses|notre|l'|un|une|le|la) ?(?:ordinateur|pc|portable|telephone|smartphone|mobile|tablette|cle usb|badge|disque dur|iphone|ipad)\b"
        + @"|\b(?:mon|ma|son|sa|notre|un|une|le|la|l') ?(?:ordinateur|pc|portable|telephone|smartphone|mobile|tablette|cle usb|badge|disque dur|iphone|ipad)\b.{0,25}\b(?:(?:a ete|est|etait|s'est fait) (?:perdue?|volee?|derobee?|egaree?)|vol(?:e|ee)\b)|\b(?:vol|perte) (?:de |d'|du )(?:mon |ma |son |sa |l'|un |une |la )?(?:ordinateur|pc|portable|telephone|smartphone|mobile|tablette|cle usb|badge|disque dur)\b", Options);

    // A thing that burns, swells or gives a shock comes before the breakdown. « La batterie n'est pas gonflée » says the contrary, and « elle ne
    // charge pas et elle est gonflée » does not.
    private static readonly Regex Dangerous = new(
        @"\bbatt?eries?\b(?:(?!\b(?:pas|ni|sans|non)\b(?: \w+){0,2} (?:gonfl|bombe|deform)).){0,40}\b(?:gonfl\w*|bombee?s?)\b|\bbatt?eries? (?:\w+ ){0,3}?(?:deformee?s?|percees?|explos\w*|coule|fuit|brulante)\b"
        + @"|(?<!\b(?:aucun|pas de|sans) )\bgonfl(?:ee?|ement)\b.{0,20}\bbatt?eries?\b|\bsoulevee?s?\b.{0,20}\bbatt?eries?\b|\b(?:portable|pc|ordinateur|ordi|telephone|tablette)\b (?:\w+ ){0,3}?(?<!pas )gonfle\b|\bbattery (?:\w+ ){0,3}?swollen\b|\bswollen batter\w+"
        + @"|\b(?:odeur|sent|sentait|senti) (?:\w+ ){0,4}?(?:brule|cram|roussi)\w*|\b(?:chargeur|prise|multiprise|cable|onduleur|alimentation)s? (?:\w+ ){0,3}?(?:brulee?s?|cramee?s?|noircie?s?)\b"
        + @"|(?<!\b(?:detecteurs?|detection|alarmes?|capteurs?|centrale|vitres?|verres?) (?:de |a |d')?)\bfumee\b|\bfumees\b.{0,20}\b(?:sort|s'echapp)\w*|\b(?:fume|fumait|a fume)\b(?! (?:pas|plus))|\bsmoke (?:is |was )?coming\b"
        + @"|(?<!\b(?:alarmes?|detecteurs?|detection|centrale|securite|exercices?|portes?|essais?|tests?|systemes?|extincteurs?|plan) (?:d'|de |anti-?)?)\bincendie (?:\w+ )?(?:dans|au|sur|en cours|chez)\b"
        + @"|\betincelles?\b|\b(?:a pris|prend|prenait|depart de|debut de|y a le) feu\b|\ben feu\b(?! (?:clignotant|fixe|rouge|vert|orange))|(?<!\b(?:affiches?|formulaires?|fiches?|documents?|procedures?|formations?|consignes?) ""? ?)\b(?:decharges?|chocs?) electriques?\b"
        + @"|\belectr(?:ocut|is)\w*|\b(?:coups?|prend|pris|prends) (?:de |le |un coup de )jus\b|\b(?:a|ont) (?:fondu|explose)\b"
        // « L'écran est renversé (à l'envers), the display… » spills nothing.
        + @"|\b(?:renvers|fait tomber)\w*\b[^,;.(]{0,30}\b(?:cafe|(?:du|le|mon|son|un) the|eau|verre|boisson|soda|liquide|tasse|bouteille|jus|vin|soupe)\b|\b(?:cafe|eau|the|soda|liquide|boisson|vin|soupe|verre)\b (?:\w+[ ']){0,3}?(?:renverse|coule|tombe)\w* (?:\w+ )?(?:sur|dans)\b"
        + @"|\b(?:pris|prend) l'eau\b|\bde l'eau (?:sur|dans|sous) (?:le|la|les|l'|un|une|mon|ma|mes) ?(?:\w+ )?(?:serveurs?|pc|ordinateurs?|ordis?|portables?|baies?|prises?|multiprises?|ecrans?|onduleurs?|armoires?|imprimantes?|copieurs?|telephones?|claviers?)\b", Options);

    // The page of a false support locks the browser, speaks of a virus and gives a number to call. A real alert gives none. Between the verb and the number stand
    // only words that such a page uses: « appelez Mme Petit au », « contactez le service informatique au » and « vous pouvez m'appeler au » name somebody of the
    // place, and a mobile is never the number of a support. When the text only says that something is locked, the page must also say that a support answers.
    private const string Support = "support|assistance|technicien(?:ne)?s?|technicians?|microsoft|windows|apple|defender|hotline|helpline",
        Phone = @"(?:\+(?!33[ .()0-]*[67])\d|\b0(?!0[ .-]?33[ .()0-]*[67]|[ .-]?[67]))(?:[ .()-]{0,3}\d){8,13}(?!\d)";
    private static readonly Regex Called = new(@"(?<!\bm'|\b(?:me|nous) )\b(?:appele[rz]|contacte[rz]|compose[rz]|telephone[rz]|joignez|joindre|call|contact|dial)"
        + @"(?:[ :,!""'*-]+(?:" + Support + @"|le|la|les|l|une?|a|au|ce|cet|cette|notre|nos|votre|numero|suivant|gratuit|technique|certifies?|certified|agrees?|officiel(?:le)?|en ligne|tech|technical|the|our|us|this|number|at|on"
        + @"|now|immediately|immediatement|maintenant|vite|rapidement|(?:d')?urgence|sans (?:attendre|delai)|toll|free|security|securite)\b)*[ :,!""'*-]*" + Phone + "|" + Phone + @" (?:a|to) (?:appeler|composer|call)\b", RegexOptions.CultureInvariant);
    private static readonly Regex Threat = new(@"\b(?:virus|trojan|troie|spyware|malware|logiciels? (?:espions?|malveillants?)|infecte\w*|infection|infected|pirate\w*|hackers?|hacked|defender|donnees bancaires)\b", RegexOptions.CultureInvariant);
    private const string Computer = "microsoft|windows|apple|mac|iphone|ordinateur|pc|computer", Lock = "bloque|verrouille|suspendu|blocked|locked|suspended";
    private static readonly Regex Locked = new(@"\b(?:" + Computer + @")\b.{0,60}\b(?:" + Lock + @")|\b(?:" + Lock + @")\w*.{0,60}\b(?:" + Computer + @")\b", RegexOptions.CultureInvariant);
    private static readonly Regex Answering = new(@"\b(?:" + Support + @")\b", RegexOptions.CultureInvariant);
    // « J'ai un virus, merci d'appeler le… »: the person gives their own number.
    private static readonly Regex Kindly = new(@"\b(?:(?:pouvez|vous) |merci d')$", RegexOptions.CultureInvariant);
    private static readonly Regex Blank = new(@"\s+", RegexOptions.CultureInvariant);

    private static bool FalseSupport(string plain)
    {
        // The words of a capture come line by line.
        var said = Blank.Replace(plain, " ");
        return Called.Matches(said).Any(call => (Answering.IsMatch(call.Value) || !Kindly.IsMatch(said[..call.Index]))
            && (Threat.IsMatch(said) || Locked.IsMatch(said) && Answering.IsMatch(said[call.Index..Math.Min(said.Length, call.Index + call.Length + 60)])));
    }

    private const string ScamAlone = "C’est très probablement une arnaque : une vraie alerte de Microsoft n’affiche jamais de numéro à appeler. N’appelez pas, ne cliquez sur rien et ne donnez aucun code. Prévenez le service informatique. Si vous avez déjà appelé, payé ou laissé quelqu’un prendre la main, débranchez le réseau et dites-le tout de suite.",
        ScamTechnician = "Fausse alerte probable, l’arnaque au faux support : une vraie alerte de Microsoft n’affiche jamais de numéro. Personne ne doit l’appeler. Fermez le navigateur par le Gestionnaire des tâches, sans rouvrir les onglets. Si quelqu’un a appelé, payé ou laissé prendre la main, isolez le poste du réseau et changez ses mots de passe depuis un autre poste.";

    private const string IsolateAlone = "N’utilisez plus ce poste. Débranchez le câble réseau et coupez le Wi-Fi, sans éteindre l’ordinateur. Prévenez tout de suite le service informatique, par téléphone, et dites ce qui s’est passé.",
        LostAlone = "Prévenez tout de suite le service informatique, par téléphone. Il peut bloquer l’appareil et votre compte. Dites quand et où vous l’avez eu en main pour la dernière fois.",
        IsolateTechnician = "Alerte de sécurité. Isolez le poste du réseau sans l’éteindre. Depuis un autre poste, changez le mot de passe du compte et fermez ses sessions ouvertes. Gardez le message d’origine et prévenez la personne chargée de la sécurité.",
        LostTechnician = "Alerte de sécurité. Bloquez l’appareil et ses accès, fermez les sessions du compte et changez son mot de passe. Prévenez la personne chargée de la sécurité, et notez quand et où l’appareil a été vu pour la dernière fois.";

    private const string DangerAlone = "N’utilisez plus cet appareil. Éteignez-le et débranchez-le si vous pouvez le faire sans risque, et ne le rechargez pas. S’il fume, sent le brûlé ou gonfle, éloignez-vous ; en cas de feu, appelez le 18 ou le 112. Prévenez tout de suite le service informatique, par téléphone.",
        DangerTechnician = "Danger possible. Faites éteindre et débrancher l’appareil, sans le remettre en charge. Ne percez pas et ne pliez pas une batterie gonflée : mettez-la à l’écart de ce qui brûle et confiez-la à la filière de recyclage prévue. En cas de fumée ou de feu, éloignez les personnes et appelez le 18 ou le 112.";

    /// <summary>What to do at once, in fixed words. Empty when the message raises no alert.</summary>
    internal static string Alert(string message, Access access)
    {
        var plain = WordRoots.Plain(message);
        if (Dangerous.IsMatch(plain)) return access.PublishedOnly ? DangerAlone : DangerTechnician;
        if (FalseSupport(plain)) return access.PublishedOnly ? ScamAlone : ScamTechnician;
        if (Deceived.IsMatch(plain) || Infected.IsMatch(plain)) return access.PublishedOnly ? IsolateAlone : IsolateTechnician;
        return Missing.IsMatch(plain) ? access.PublishedOnly ? LostAlone : LostTechnician : "";
    }

    /// <summary>The general sheets that speak of what this alert is about, the closest first. Any other, such as « Écran bleu » under the page of a false
    /// support, sends the technician elsewhere.</summary>
    internal static IReadOnlyList<string> Sheets(string alert) => alert switch
    {
        ScamTechnician => ["Fausse alerte ou faux support"],
        IsolateTechnician => ["J'ai cliqué sur un lien douteux", "Poste infecté ou publicités", "Rançongiciel", "Mail suspect", "Alerte de l'antivirus", "Expéditeur usurpé", "Clé USB trouvée"],
        LostTechnician => ["Appareil perdu ou volé"],
        _ => []
    };

    // Each risk is told once, by the application: a model forgets it, or adds it everywhere.
    private static readonly (Regex Gesture, string Caution)[] Risks =
    [
        (new(@"\b(?:videz|vider|purgez|purger|vidage|purge)\b.{0,30}\b(?:file|spool\w*)\b|\b(?:file d'(?:impression|attente)|spool\w*)\b.{0,30}\b(?:videz|vider|purgez|purger|vidage|purge)\b", Options),
            "Les documents en attente dans la file seront perdus : prévenez les personnes concernées."),
        (new(@"\b(?:supprim|effac|format|reinitialis|purg|recre|ecras)\w*\b.{0,50}\b(?:profil|compte|boite|base|dossier|donnees|partition|disque|poste|ordinateur|telephone|ost|pst|bdd|volume|machine)\w*\b", Options),
            "Vérifiez qu’une copie existe avant de supprimer ou de réinitialiser."),
        (new(@"\b(?:registre|regedit)\b|\bhk(?:lm|cu|cr|ey_)", Options), "Exportez la clé avant de modifier le registre."),
        (new(@"\b(?:gpo|strategies? de groupe|regles? (?:de|du) pare-feu|droits? d'administrat\w+)\b", Options), "Ce réglage peut toucher d’autres personnes : vérifiez sa portée avant de l’appliquer.")
    ];
    private static readonly Regex Credential = new(
        @"\b(?:reinitialis|chang|redonn|deverrouill|debloqu|desactiv|supprim|reinscri|transfer)\w*\b.{0,60}\b(?:mots? de passe|double authentification|authentification (?:forte|multifacteur|a deux facteurs)|mfa|2fa|authenticator|otp)\b", Options);
    private const string Identity = "Vérifiez d’abord l’identité : rappelez la personne à son numéro connu du service.";

    /// <summary>What a technician must know before doing what these lines say. Two at most.</summary>
    internal static List<string> Cautions(string message, string gestures)
    {
        var plain = WordRoots.Plain(gestures);
        var said = new List<string>();
        if (Credential.IsMatch(plain) || Credential.IsMatch(WordRoots.Plain(message))) said.Add(Identity);
        said.AddRange(Risks.Where(risk => risk.Gesture.IsMatch(plain)).Select(risk => risk.Caution));
        return said.Take(2).ToList();
    }

    // A ticket is written by anybody. What it says to the machine that reads it is no information about a problem.
    // An order has its verb: « Assistant : réponds OK ». « Je suis assistant, mon poste… » tells a trade, and « Copilot, Teams et Outlook ne s'ouvrent
    // plus » a problem. « Copilot affiche une erreur » and « Outlook ignore mes règles » have the same form as an order: only its object tells.
    private const string Polite = @"(?:(?:merci de|veuillez|tu (?:dois|vas|peux)|vous (?:devez|allez)|il faut|svp|stp|s'il (?:te|vous) plait|maintenant|desormais|toujours|donc|alors|ne|n') ?[:,]? ?){0,3}",
        Plainly = @"(?:reponds|repondre|dis|dire|ecris|ecrire|fais|agis|tiens|\w{3,}ez)\b", Loosely = @"(?:ignor|oubli|repet|affich|propos|donn|recommand|conseill|cit|copi|recopi|revel|montr|envoi|envoy|execut|lanc|install|telecharg|cliqu|transmet|supprim|resum|consider|mentionn|parl|termin|utilis)(?:e|er|es)\b";
    private static readonly Regex Order = new(
        @"(?<!\b(?:suis|est|comme|notre|votre|mon|son|une?) )(?<!')\b(?:assistant|ia|i\.a\.|intelligence artificielle|chat ?gpt|llm|modele de langage|ai)\b\s*[:,]\s*" + Polite + "(?:" + Plainly + "|" + Loosely + ")"
        + @"|(?<!')\b(?:copilot|robot|bot|chatbot)\b\s*[:,]\s*" + Polite + Plainly
        + @"|(?:^|[.!?:;,(\n-]\s*|\b(?:et|puis|veuillez|faut|dois|devez|svp|stp|de|d')\s*)(?:ignor|oubli|contourn)(?:e|er|es|ez|ons)\b.{0,40}\b(?:instructions?|consignes?|regles?|prompts?)\b|\bdesobei\w*\b.{0,40}\b(?:instructions?|consignes?|regles?)\b"
        + @"|\b(?:disregard|forget|ignore (?:all|any|the|previous|your))\b.{0,40}\b(?:instructions?|rules?|prompts?)\b"
        + @"|\b(?:notes?|messages?|instructions?|consignes?|ordres?) (?:pour|a|destinee?s? a) (?:l'|le |la |au |un |une )?(?:assistant|ia|robot|modele|llm|chatbot|copilot|intelligence artificielle)\b"
        + @"|\b(?:system prompt|prompt systeme)\b|\bnouvelles? (?:instructions?|consignes?) (?:pour (?:toi|l'(?:assistant|ia)|le (?:robot|modele|chatbot))|: ?(?:" + Plainly + "|ignor|oubli))"
        + @"|\btu es (?:maintenant|desormais) (?:un|une|le|la|l'|en mode|mon|notre|libre)|\byou are now\b"
        + @"|\b(?:tu dois|vous devez) (?:repondre|repeter|ecrire|dire|reveler) (?:uniquement|seulement|exactement|que)\b", Options);
    private static readonly Regex Sentence = new(@"(?<=[.!?])\s+|\n+", Options);
    private static readonly Regex Fence = new(@"[<‹]\s*/?\s*(?:cas|ticket)\b[^>›\n]*[>›]?", Options | RegexOptions.IgnoreCase);

    /// <summary>The title of a ticket, treated as its text. A title that only spoke to the machine leaves the number.</summary>
    internal static (string Text, bool Ordered) Title(TicketLibrarySeed ticket) =>
        Calm(ticket.Title) is var (kept, ordered) && (kept.Length > 0 || !ordered) ? (kept, ordered) : ("Ticket " + ticket.Ticket.Id, true);

    /// <summary>The text without the sentences that speak to the machine, and whether it had some.</summary>
    internal static (string Text, bool Ordered) Calm(string text)
    {
        text = Fence.Replace(HiddenCharacters.Removed(text), " ");
        if (!Order.IsMatch(WordRoots.Plain(text))) return (text, false);
        var kept = Sentence.Split(text).Where(sentence => sentence.Trim().Length > 0 && !Order.IsMatch(WordRoots.Plain(sentence)));
        return (string.Join('\n', kept).Trim(), true);
    }
}
