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
    private static readonly Regex After = new(@"^ (?:apres|suite a|grace a) ", RegexOptions.CultureInvariant);
    // An objection is stronger than an administrative change of status. Keep it
    // distinct from a question, a conditional instruction or an initial symptom.
    private static readonly Regex Failure = Words(
        @"sans (?:succes|effet|resultat|amelioration)|aucune amelioration|(?:toujours|encore) (?:ko|hs|en panne|la meme erreur|le meme probleme)"
        + @"|(?:non|pas) (?:resolue?|corrigee?)|(?:probleme|incident|blocage|panne|erreur) (?:est )?(?:(?:toujours|encore) presente?|persiste|revient|revenue?)"
        + @"|(?:fonctionne|marche|se connecte|repond) (?:toujours |encore )?(?:pas|plus)|(?:connexion|acces|test) (?:est )?(?:toujours |encore )?(?:refuse\w*|impossible|ko|en echec)"
        + @"|(?:solution|correctif|depannage) (?:est )?(?:inefficace|sans effet)|(?:ticket|incident|demande) (?:a ete |est )?(?:re)?ouvert a nouveau");
    internal static string[] Sentences(string text) => text.Split(['.', ';', '!', '\r', '\n'],
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // Bare "OK", a confirmed appointment and an administrative status are deliberately insufficient.
    private const string Function = @"acces|connexions?|authentification|impressions?|imprimantes?|services?|applications?|logiciels?|postes?|serveurs?|equipements?|appareils?|capteurs?|reseau|vpn|wifi|wi fi|messagerie|envoi|reception|synchronisation|ouverture|session|fonctionnement";
    private static readonly Regex Positive = Words(
        @"(?:ca|cela|tout|il|elle|" + Function + @") (?:est |sont |a ete |ont ete )?(?:(?:bien|maintenant|desormais|de nouveau|a nouveau) )?"
        + @"(?:(?:re)?fonctionne(?:nt)?|(?:re)?marche(?:nt)?|operationnel\w*|fonctionnels?|fonctionnelles?|retabli\w*|restaure\w*|accessible\w*|reussi\w*)"
        + @"|(?:" + Function + @") (?:est |sont )?ok"
        + @"|(?:re)?fonctionne(?:nt)? (?:de nouveau|a nouveau|normalement|correctement|maintenant|parfaitement)"
        + @"|(?:acces|connexion|impression|service|fonctionnement) (?:au |aux |a la |du |d |de |de la |de l )?\w+ (?:est |a ete )?(?:retabli\w*|operationnel\w*|ok)"
        + @"|(?:je|il|elle|utilisateur|utilisatrice|demandeur) (?:peux|peut|arrive (?:a nouveau |de nouveau )?a) (?:a nouveau |de nouveau |maintenant )?(?:imprimer|se connecter|me connecter|acceder|ouvrir|envoyer|recevoir)"
        + @"|(?:j|il|elle|l utilisateur|l utilisatrice|le demandeur) (?:ai|a) (?:(?:de nouveau|a nouveau|maintenant) )?acces(?: (?:de nouveau|a nouveau|normalement))?"
        + @"|(?:l |la |le )?(?:acces|connexion|vpn|service|reseau|intranet) (?:est |sont )?(?:revenu\w*|de nouveau (?:accessible|disponible|operationnel\w*)|a nouveau (?:accessible|disponible|operationnel\w*))"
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

    internal static bool ReportsFailure(string body)
    {
        var text = Normalize(body);
        if (!Failure.IsMatch(text)) return false;
        string? failed = null;
        foreach (var sentence in Sentences(text))
        {
            if (sentence.Contains('?')) continue;
            var failure = Failure.Match(sentence);
            if (failure.Success)
            {
                if (!Regex.IsMatch(sentence[..failure.Index], @"\bsi\b", RegexOptions.CultureInvariant)) failed = sentence;
            }
            else if (failed is not null && !Reservation.IsMatch(sentence) && Positive.IsMatch(sentence)
                && Compatible(failed, sentence)) failed = null;
        }
        return failed is not null;
    }

    internal static bool Confirms(string action, string outcome)
    {
        var a = Eligible(action);
        var b = Eligible(outcome);
        return Positive.IsMatch(b) && !HasOperation(b) && Clauses.Split(a).LastOrDefault(IsOperation) is { } intervention
            && Clauses.Split(b).FirstOrDefault(c => Positive.IsMatch(c)) is { } result && Compatible(intervention, result);
    }

    internal static bool Confirmed(string body)
    {
        var text = Eligible(body);
        if (!Positive.IsMatch(text)) return false;
        // Pair the result with the nearest preceding action. A successful test
        // before a later repair cannot validate it, even in the same note.
        string? action = null;
        foreach (var clause in Clauses.Split(text))
        {
            var result = Positive.Match(clause);
            if (!result.Success)
            {
                if (IsOperation(clause)) action = clause;
                continue;
            }
            var before = clause[..result.Index];
            var after = clause[(result.Index + result.Length)..];
            if (After.IsMatch(after) && IsOperation(after))
                return Compatible(after, clause[..(result.Index + result.Length)]);
            if (IsOperation(before)) return Compatible(before, clause[result.Index..]);
            if (action is not null && Compatible(action, clause)) return true;
        }
        return false;
    }

    internal static bool Completed(string body) => HasOperation(Eligible(body));
    internal static bool Restored(string body) => Positive.IsMatch(Eligible(body));

    private static string Normalize(string body) =>
        Spaces.Replace(TicketLibraryResolutionService.RelaisNormalize(body), " ");

    private static string Eligible(string body)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Contains('?')) return "";
        var text = Normalize(RelaisAdministrativeClosure.WithoutReopenInvitation(body));
        return Reservation.IsMatch(text.ReplaceLineEndings(" ")) || Failure.IsMatch(text) ? "" : text;
    }

    private static bool IsOperation(string clause) =>
        Operation.IsMatch(clause) && Target.IsMatch(clause) && !Contact.IsMatch(clause);

    private static bool HasOperation(string text) => text.Length > 0 && Clauses.Split(text).Any(IsOperation);
}
