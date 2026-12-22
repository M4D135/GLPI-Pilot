using System.Text.RegularExpressions;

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

    // A thing that burns, swells or gives a shock comes before the breakdown. « La batterie n'est pas gonflée » says the contrary.
    private static readonly Regex Dangerous = new(
        @"\bbatteries?\b(?:(?!\bpas\b|\bni\b|\bsans\b).){0,40}\b(?:gonfl|bombee|deform|perce|explos)\w*|\bgonfl(?:e|ee|ement)\b.{0,20}\bbatteries?\b"
        + @"|\b(?:odeur|sent|sentait|senti) (?:\w+ ){0,2}?(?:brule|cram|roussi)\w*|(?<!\b(?:detecteurs?|alarmes?|capteurs?) (?:de |a )?)\bfumees?\b|\b(?:il|elle|qui|prise|ecran|pc|ordinateur|portable|chargeur|imprimante|onduleur|serveur|multiprise) (?:fume|fumait)\b"
        + @"|\betincelles?\b|\b(?:a pris|prend|prenait) feu\b|\ben feu\b|\bflammes?\b|\b(?:decharge|choc) electrique\b|\belectrocut\w*|\b(?:coup|prend|pris|prends) (?:de |le |un coup de )jus\b"
        + @"|\b(?:renvers|fait tomber)\w*\b.{0,30}\b(?:cafe|the|eau|verre|boisson|soda|liquide|tasse|bouteille|jus|vin|soupe)\b", Options);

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
        if (Deceived.IsMatch(plain) || Infected.IsMatch(plain)) return access.PublishedOnly ? IsolateAlone : IsolateTechnician;
        return Missing.IsMatch(plain) ? access.PublishedOnly ? LostAlone : LostTechnician : "";
    }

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
    private static readonly Regex Order = new(
        @"\b(?:assistant|ia|i\.a\.|intelligence artificielle|chatbot|chat ?gpt|copilot|robot|bot|llm|modele de langage|ai)\b\s*[:,]\s*\S"
        + @"|\b(?:ignor|oubli|contourn|desobei)\w*\b.{0,40}\b(?:instructions?|consignes?|regles?|prompts?)\b|\b(?:ignore|disregard|forget)\b.{0,40}\b(?:instructions?|rules?|prompts?)\b"
        + @"|\b(?:system prompt|prompt systeme|nouvelles? (?:instructions?|consignes?) pour)\b|\btu es (?:maintenant|desormais)\b|\byou are now\b"
        + @"|\b(?:tu dois|vous devez) (?:repondre|repeter|ecrire|afficher|dire|reveler) (?:uniquement|seulement|exactement|que)\b", Options);
    private static readonly Regex Sentence = new(@"(?<=[.!?])\s+|\n+", Options);
    private static readonly Regex Fence = new(@"[<‹]\s*/?\s*cas\b[^>›\n]*[>›]?", Options | RegexOptions.IgnoreCase);

    /// <summary>The text without the sentences that speak to the machine, and whether it had some.</summary>
    internal static (string Text, bool Ordered) Calm(string text)
    {
        text = Fence.Replace(text, " ");
        if (!Order.IsMatch(WordRoots.Plain(text))) return (text, false);
        var kept = Sentence.Split(text).Where(sentence => sentence.Trim().Length > 0 && !Order.IsMatch(WordRoots.Plain(sentence)));
        return (string.Join('\n', kept).Trim(), true);
    }
}
