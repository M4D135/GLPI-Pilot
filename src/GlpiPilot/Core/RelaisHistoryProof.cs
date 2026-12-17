using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>Evidence in the text of one GLPI follow-up or task. Dates, visibility and status belong to the caller.</summary>
internal static class RelaisHistoryProof
{
    private static Regex Words(string alternatives) => new(@"\b(?:" + alternatives + @")\b", RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(@"(?:[^\S\r\n]|[:'’‐‑-])+", RegexOptions.CultureInvariant);

    // A reservation anywhere in the entry rules it out, including a contradiction after a successful test.
    private static readonly Regex Reservation = Words(
        @"ne|n|pas|jamais|non|aucune?s?|ni|sans(?! (?:erreur|incident|probleme|souci|difficulte)s?\b)"
        + @"|(?:absence|faute) de|en attente|en cours|a suivre|a revoir|a surveiller"
        + @"|si|sous reserve|a condition|peut etre|pourrai\w*|aurai\w*|serai\w*|devr\w*|sembl\w*|probable\w*|a priori"
        + @"|provisoir\w*|temporaire\w*|momentanement|pour (?:le moment|l instant)|en test|a l essai|essai de|tentative|essay\w*|tente\w*"
        + @"|preconis\w*|propos\w*|conseill\w*|recommand\w*|prevu\w*|planifi\w*|programmee?s?|envisag\w*|annul\w*"
        + @"|il faut|il faudra|doit|doivent|vais|allons|demande (?:de|la|le|une?)|demandee|besoin de|merci de|pouvez vous|afin que|pour que"
        + @"|necessaire\w*|a (?:renouveler|reinitialiser|reinstaller|reconfigurer|remplacer|refaire)"
        + @"|t (?:il|elle)|est ce que|attends?|attendons|souhait\w*|voudrai\w*|a venir"
        + @"|(?:confirmer|confirmez|verifier|verifiez) que|a (?:faire|prevoir|effectuer|realiser|programmer|tester|confirmer|verifier|valider)|reste a|sera|seront|demain"
        + @"|mais|cependant|pourtant|toutefois|partiel\w*|mal|seulement|uniquement|a moitie|par intermittence|une fois sur deux|ko|hs|echec\w*|echou\w*"
        + @"|persiste\w*|perdure\w*|subsiste\w*|recidive\w*|reappar\w*|inaccessible\w*|impossible|indisponible\w*"
        + @"|(?:toujours|encore|reste|a nouveau|de nouveau) (?:le meme|la meme|present\w*|bloque\w*|en panne|en erreur|pareil|des erreurs|d actualite)"
        + @"|(?:probleme|incident|panne|erreur) (?:est )?(?:revenu\w*|revient|reste|continue\w*)|reouvert\w*|recommence\w*");

    // A callback, a change to the ticket itself or a generic "intervention effectuée" is not a technical operation.
    private static readonly Regex Target = Words(
        @"comptes?|profils?|mots? de passe|mdp|droits?|permissions?|groupes?|acces|sessions?|certificats?|caches?|cookies?"
        + @"|services?|serveurs?|postes?|pc|ordinateurs?|machines?|clients?|applications?|logiciels?|programmes?|pilotes?|drivers?"
        + @"|versions?|correctifs?|patchs?|parametres?|configurations?|regles?|fichiers?|bases?|registres?"
        + @"|reseaux?|cartes?|connexions?|vpn|wifi|wi fi|dns|ip|proxy|routeurs?|switchs?|bornes?|ports?|cables?|prises?"
        + @"|authentification|mfa|2fa|jetons?|tokens?|appairage|authenticator|tunnels?"
        + @"|imprimantes?|impressions?|files?|spouleurs?|scanners?|boites?|messagerie|outlook|navigateurs?|extensions?"
        + @"|ecrans?|disques?|batteries?|alimentations?|capteurs?|connecteurs?|condensateurs?|modules?|equipements?|peripheriques?");
    private static readonly Regex Operation = Words(
        @"(?:remplace|change|redemarre|reinitialise|reinstalle|desinstalle|installe|reconfigure|configure|corrige|repare"
        + @"|debloque|reactive|active|desactive|rebranche|branche|reconnecte|recree|supprime|ajoute|vide|purge|nettoye|modifie|applique|deploye|resynchronise"
        + @"|deverrouille|renouvele|importe|appaire|reappaire|reassocie|reenrole)e?s?"
        + @"|deverrouillage|renouvellement|reappairage|reassociation|reenrolement|appairage (?:refait|effectue|realise)"
        + @"|mise?s? a jour|remplacement|changement|redemarrage|reinitialisation|reinstallation|desinstallation|installation"
        + @"|reconfiguration|correction|reparation|deblocage|reactivation|rebranchement|reconnexion|recreation|suppression|ajout|vidage|purge|nettoyage|modification|deploiement|resynchronisation"
        + @"|relance (?:du |de la |le |la )?(?:service|spouleur|serveur|application)");
    private static readonly Regex Contact = Words(@"relance (?:du |le )?(?:client|demandeur|utilisateur)|(?:ticket|demande|dossier) (?:mis a jour|modifie|supprime)|mise a jour (?:du ticket|du dossier|de la demande)");
    private static readonly Regex Clauses = new(@"[.,;!\n\r]|\b(?:puis|donc|et)\b", RegexOptions.CultureInvariant);

    // Bare "OK", a confirmed appointment and an administrative status are deliberately insufficient.
    private const string Function = @"acces|connexions?|authentification|impressions?|imprimantes?|services?|applications?|logiciels?|postes?|serveurs?|equipements?|appareils?|capteurs?|reseau|vpn|wifi|wi fi|messagerie|envoi|reception|synchronisation|ouverture|session|fonctionnement";
    private static readonly Regex Positive = Words(
        @"(?:ca|cela|tout|il|elle|" + Function + @") (?:est |sont |a ete |ont ete )?(?:(?:bien|maintenant|desormais|de nouveau|a nouveau) )?"
        + @"(?:(?:re)?fonctionne(?:nt)?|(?:re)?marche(?:nt)?|operationnel\w*|fonctionnels?|fonctionnelles?|retabli\w*|restaure\w*|accessible\w*|reussi\w*)"
        + @"|(?:" + Function + @") (?:est |sont )?ok"
        + @"|(?:re)?fonctionne(?:nt)? (?:de nouveau|a nouveau|normalement|correctement|maintenant|parfaitement)"
        + @"|(?:acces|connexion|impression|service|fonctionnement) (?:au |aux |a la |du |d |de |de la |de l )?\w+ (?:est |a ete )?(?:retabli\w*|operationnel\w*|ok)"
        + @"|(?:je|il|elle|utilisateur|utilisatrice|demandeur) (?:peux|peut|arrive (?:a nouveau |de nouveau )?a) (?:a nouveau |de nouveau |maintenant )?(?:imprimer|se connecter|me connecter|acceder|ouvrir|envoyer|recevoir)"
        + @"|tests? (?:d |de |du )?(?:impression|connexion(?: (?:au )?vpn)?|acces|envoi|authentification|fonctionnement|fonctionnels?|vpn) (?:ok|reussi\w*|concluant\w*|valide\w*)"
        + @"|retour a la normale|tout est rentre dans l ordre");

    // A temporal sequence alone cannot connect e.g. a printer change to a VPN recovery.
    private static readonly Regex SignIn = Words(@"vpn|connexion|(?:me |se )connecter");
    private static readonly Regex Credentials = Words(@"comptes?|sessions?|mot de passe|mdp|authentification|certificats?|mfa|2fa|jetons?|tokens?|appairage|authenticator");
    private static readonly Regex Network = Words(@"vpn|reseau\w*|wi fi|wifi|connexion\w*|connecter|proxy|routeur\w*|dns");
    private static readonly Regex[] Subjects =
    [
        Words(@"imprim\w*|impression\w*|spouleur\w*|toner"),
        Network,
        Words(@"messagerie|outlook|mails?|courriels?|envoi|reception|boite"),
        Credentials,
        Words(@"ecrans?|affichage|moniteurs?"),
        Words(@"scanners?|numeris\w*")
    ];
    // A login repair can be confirmed by an explicit sign-in result, not by an
    // unrelated statement that the network or a different device works again.
    private static bool Compatible(string action, string outcome)
    {
        var targets = Subjects.Where(r => r.IsMatch(action)).ToArray();
        return targets.Length == 0 || !Subjects.Any(r => r.IsMatch(outcome)) || targets.Any(r => r.IsMatch(outcome))
            || targets is [var target] && target == Credentials && SignIn.IsMatch(outcome)
               && !Subjects.Any(r => r != Network && r.IsMatch(outcome));
    }

    internal static bool Confirms(string action, string outcome)
    {
        var a = Eligible(action);
        var b = Eligible(outcome);
        return HasOperation(a) && Positive.IsMatch(b) && !HasOperation(b) && Compatible(a, b);
    }

    internal static bool Confirmed(string body)
    {
        var text = Eligible(body);
        if (!Positive.IsMatch(text) || !HasOperation(text)) return false;
        var clauses = Clauses.Split(text);
        return clauses.Where(HasOperation).Any(action => clauses.Any(result => Positive.IsMatch(result) && Compatible(action, result)));
    }

    internal static bool Completed(string body) => HasOperation(Eligible(body));
    internal static bool Restored(string body) => Positive.IsMatch(Eligible(body));

    private static string Eligible(string body)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Contains('?')) return "";
        var text = Spaces.Replace(TicketLibraryResolutionService.RelaisNormalize(body), " ");
        return Reservation.IsMatch(text.ReplaceLineEndings(" ")) ? "" : text;
    }

    private static bool HasOperation(string text) => text.Length > 0 && Clauses.Split(text).Any(clause =>
        Operation.IsMatch(clause) && Target.IsMatch(clause) && !Contact.IsMatch(clause));
}
