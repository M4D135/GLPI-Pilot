using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>Evidence in the text of one GLPI follow-up or task. Dates, visibility and status belong to the caller.</summary>
internal static class RelaisHistoryProof
{
    private static Regex Words(string alternatives) => new(@"\b(?:" + alternatives + @")\b", RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(@"(?:[^\S\r\n]|[:'’‐‑/-])+", RegexOptions.CultureInvariant);
    // « Le service ne répondait plus : redémarrage »: the colon separates two facts, except before the result it announces.
    private static readonly Regex Colon = new(@"[^\S\r\n]*:[^\S\r\n]+(?!(?:ok|bonn?e?s?|correct\w*|concluant\w*|reussi\w*|valide\w*|fonctionnel\w*|operationnel\w*|retabli\w*)\b)", RegexOptions.CultureInvariant);

    // What is planned, proposed, conditional or still expected rules out the whole entry.
    private static readonly Regex Unsettled = Words(
        @"en attente|en attendant|a suivre|a revoir|a surveiller|si|sous reserve|a condition|peut etre|pourrai\w*|aurai\w*|serai\w*|probable\w*|a priori"
        + @"|provisoir\w*|momentanement|pour (?:le moment|l instant)|en test|a l essai"
        + @"|preconis\w*|propos\w*|conseill\w*|recommand\w*|prevu\w*|planifi\w*|programmee?s?|reprogramm\w*|envisag\w*|annul\w*"
        + @"|rdv|rendez vous|creneaux?|devis|escalad\w*|il faut|il faudra|vais|allons|merci de|pouvez vous|afin que|pour que"
        + @"|a (?:renouveler|reinitialiser|reinstaller|reconfigurer|remplacer|refaire)"
        + @"|t (?:il|elle)|est ce que|attends?|attendons|souhait\w*|voudrai\w*|a venir"
        + @"|(?:confirmer|confirmez|verifier|verifiez) que|a (?:faire|prevoir|effectuer|realiser|programmer|tester|confirmer|verifier|valider)|reste a|sera|seront|demain"
        + @"|par intermittence|une fois sur deux");
    // Before the repair, these words describe the failure: « le client ne se connectait plus. Profil recréé, connexion OK. » From the
    // repair on, they contradict it. In the clause of the gesture itself, a refusal is about the gesture: « je n’ai pas réinstallé ».
    private const string Trouble = @"erreurs?|problemes?|coupures?|blocages?|bugs?|soucis?|lenteurs?|latences?|plantages?|crashs?|anomalies?|incidents?|dysfonctionnements?|deconnexions?|bourrages?"
        + @"|artefacts?|clignotements?|scintillements?|avertissements?|alertes?|ralentissements?|gresillements?|pertes?|decalages?|saccades?|difficultes?";
    private static readonly Regex Refusal = Words(
        @"ne|n|pas|jamais|aucune?s?|ni|sans(?! (?:aucune? )?(?:" + Trouble + @")\b)|(?:absence|faute) de|devr\w*|doit|doivent|sembl\w*"
        + @"|essai de|tentative|essay\w*|tente\w*|demande (?:de|la|le|une?|a|au|aux)|demandee?s?|besoin de|necessaire\w*");
    private static readonly Regex Remaining = Words(
        @"non|en cours|temporaire\w*|mais|cependant|pourtant|toutefois|partiel\w*|seulement|uniquement|a moitie|ko|hs|echec\w*|echou\w*"
        + @"|mal(?! (?:branche|enfiche|connecte|configure|parametre|positionne|insere|mis|renseigne|saisi|installe|place|orthographie)\w*)"
        + @"|persist\w*|perdur\w*|subsist\w*|recidiv\w*|reappar\w*|inaccessible\w*|impossible|indisponible\w*"
        + @"|(?:toujours|encore|reste|a nouveau|de nouveau) (?:le meme|la meme|present\w*|bloque\w*|en panne|en erreur|pareil|des erreurs|d actualite)"
        + @"|(?:probleme|incident|panne|erreur) (?:est )?(?:revenu\w*|revient|reste|continue\w*)|reouvert\w*|recommence\w*");

    // « L’erreur n’apparaît plus », « plus aucune coupure »: the failure is gone. Said with a negation, it is a result like another.
    private static readonly Regex Cleared = new(
        @"\b(?:(?:l |la |le |les |cette |ces |ce )?(?:messages? d )?(?:" + Trouble + @")(?: \w+){0,5}? ne? (?:se |s )?(?:est |sont )?(?:(?:\w+ )?plus\b(?: (?:present|constate|visible|reprodui)\w*)?|pas reprodui\w*)"
        + @"|n (?:y a|a|ai|ont|avons|avez) plus (?:d |de |aucune? |ce |cette |l |le |la )(?:messages? d )?(?:" + Trouble + @")"
        + @"|(?:plus|zero) (?:d |de |aucune? )?(?:messages? d )?(?:" + Trouble + @")"
        + @"|aucune? (?:nouvel(?:le)? |autre )?(?:" + Trouble + @")(?: \w+){0,2}? (?:depuis|constate\w*|releve\w*|a ce jour)"
        + @"|ne (?:se )?(?:coupe|plante|bloque|fige|deconnecte|clignote|gresille|saccade)(?:nt)? plus)\b", RegexOptions.CultureInvariant);
    // The closing words of a polite note are neither a reservation nor a condition of the repair.
    private static readonly Regex Courtesy = new(
        @"(?:\A|(?<=[.,;!\r\n]))[^\S\r\n]*(?:(?:et|donc|surtout|bien sur|en tout cas) )?(?:n hesitez (?:surtout )?pas|ne pas hesiter|merci (?:encore |beaucoup |d avance )?(?:de|pour) (?:votre|ton|leur|cette) "
        + @"|merci de (?:nous |me |bien vouloir |vouloir )*(?:recontacter|rappeler|contacter|revenir|rouvrir|reouvrir|relancer|cloturer|clore|fermer)|en cas de (?:besoin|souci|probleme)|si (?:besoin|necessaire)"
        + @"|si (?:le |ce |votre |un |l |la )?(?:meme |nouveau |nouvelle )?(?:probleme|souci|incident|blocage|panne|erreur|cas) (?:\w+ ){0,3}?(?:persist|perdur|revien|revenai|reprodui|reappar|recommenc|represent)\w*)[^.,;!\r\n]*",
        RegexOptions.CultureInvariant);

    // A callback, a change to the ticket itself or a generic "intervention effectuée" is not a technical operation.
    private const string Of = @"(?:du |de la |de l |de son |de sa |de votre |des |de |d un |d une |d |le |la |les |l |son |sa |ses |un |une |nouvelle? |nouveaux? )*";
    private static readonly Regex Target = Words(
        @"comptes?|profils?|mots? de passe|mdp|droits?|permissions?|groupes?|acces|sessions?|certificats?|caches?|cookies?"
        + @"|services?|serveurs?|postes?|pc|ordinateurs?|portables?|machines?|clients?|applications?|logiciels?|programmes?|pilotes?|drivers?"
        + @"|versions?|correctifs?|patchs?|parametres?|configurations?|config|regles?|fichiers?|bases?|registres?"
        + @"|reseaux?|cartes?|connexions?|vpn|wifi|wi fi|wlan|controleurs?|dns|dhcp|ip|vlan|proxy|routeurs?|switchs?|bornes?|ports?|cables?|prises?|ssid"
        + @"|authentification|mfa|2fa|jetons?|tokens?|appairage|authenticator|tunnels?|gpo|strategies?|domaine|annuaire"
        + @"|imprimantes?|impressions?|copieurs?|files?|spouleurs?|scanners?|toners?|cartouches?|tambours?|rouleaux?|galets?|bacs?|boites?|scans?|utilitaires?|messagerie|outlook|navigateurs?|chrome|edge|firefox|extensions?"
        + @"|ecrans?|moniteurs?|dalles?|disques?|ssd|memoire|ram|barrettes?|batteries?|alimentations?|chargeurs?|adaptateurs?|capteurs?|connecteurs?|condensateurs?|modules?|equipements?|peripheriques?|appareils?"
        + @"|souris|claviers?|casques?|micros?|webcams?|cameras?|stations?|docks?|telephones?|smartphones?|mobiles?|tablettes?|videoprojecteurs?|onduleurs?|badges?|cles?"
        + @"|raccourcis?|liens?|url|adresses?|lecteurs?|partages?|mappage|licences?|abonnements?|alias|delegations?|signatures?|calendriers?|index|quotas?"
        + @"|bios|uefi|firmwares?|micrologiciels?|systeme|windows|office|teams|excel|word|onedrive|sharepoint|citrix|java|antivirus|pare feu|scripts?|taches? planifiees?|process|processus|plugins?|macros?|modeles?|polices?|codecs?"
        + @"|ventilateurs?|dissipateurs?|pate thermique|heure|horloge|acceleration|options?|cases?|modes?|delai|timeout|protocoles?|canal|canaux");
    // These gestures name a repair by themselves, whatever the part: « galet remplacé », « désinstallé puis réinstallé ».
    private static readonly Regex Repair = Words(
        @"(?:redemarre|reinitialise|reinstalle|desinstalle|reconfigure|debloque|deverrouille|resynchronise|rebranche|recable|recree|reappaire|reassocie|reenrole|reimporte|recalibre|nettoye|depoussiere|reformate|remasterise)(?:e|s|es)?"
        + @"|redemarrage|reinitialisation|reinstallation|desinstallation|reconfiguration|deblocage|deverrouillage|resynchronisation|rebranchement|recablage|recreation|reappairage|reassociation|reenrolement"
        + @"|recalibrage|nettoyage|depoussierage|detartrage|rollback|remplace(?:e|s|es)?|remplacement");
    private static readonly Regex Operation = Words(
        @"(?:change|efface|reapplique|installe|configure|corrige|repare|reactive|active|desactive|branche|reconnecte|supprime|ajoute|rajoute|vide|purge|modifie|applique|deploye|renouvele|importe|appaire|associe|enrole"
        + @"|restaure|migre|synchronise|autorise|augmente|ajuste|bascule|renomme|libere|reduite?|integre|reintegre|rattache|repositionne|replace|coche|decoche|force|enregistre|reenregistre|attribue|reattribue|reparametre)(?:e|s|es)?"
        + @"|renouvellement|appairage (?:refait|effectue|realise)|mise?s? a jour|changement|installation|reparation|correction|reactivation|activation|desactivation|reconnexion|suppression|ajout|vidage|purge|modification"
        + @"|deploiement|restauration|migration|synchronisation|autorisation|attribution|augmentation|reduction|ajustement|reglage|regle(?:e|s|es)? (?:sur|a|en)|parametrage|parametree|reimport|importation|calibrage"
        + @"|refait(?:e|s|es)?|refection|jointure|jonction|remis(?:e|es)?(?! (?:a|au|aux|en main) (?:propre|l |la |le )?(?:utilisat|demandeu|client|agent|usager|collegue|titulaire|responsable))|defini(?:e|s|es)?|creation|cree(?:e|s|es)?|mis(?:e|es)? en place|passee? (?:en|sur)"
        + @"|relance(?:e|s|es)?(?! (?:du |de la |de l |le |la |l )?(?:client|demandeu|utilisat|agent|fournisseur|editeur|prestataire))"
        + @"|(?:remonte|remappe|mappe)(?:e|s|es)? " + Of + @"(?:lecteurs?|partages?)|(?:lecteurs?|partages?)(?: \w+){0,3} (?:remonte|remappe|mappe)(?:e|s|es)?"
        + @"|echange (?:standard )?" + Of + @"(?:toners?|cartouches?|souris|claviers?|casques?|ecrans?|batteries?|chargeurs?|cables?|postes?|pc|portables?|telephones?|tablettes?|imprimantes?|copieurs?|stations?|bornes?)"
        + @"|(?:souris|claviers?|casques?|ecrans?|batteries?|chargeurs?|cables?|postes?|pc|portables?|telephones?|tablettes?|imprimantes?|copieurs?|stations?|bornes?)(?: \w+)? echange(?:e|s|es)?"
        + @"|donne(?:e|s|es)? (?:les |le |la |l )?(?:droits?|acces|permissions?)|(?:droits?|acces|permissions?) donne(?:e|s|es)?");
    private static readonly Regex Contact = Words(
        @"relance (?:du |le |la |de l |de la |l )?(?:client|demandeu\w*|utilisat\w*|agent)|(?:ticket|demande|dossier) (?:mis a jour|modifie|supprime|reattribue)"
        + @"|(?:mise a jour|modification|changement|correction|ajout|suppression|creation|attribution|reattribution|remplacement|nettoyage|purge|reinitialisation|creee?|modifiee?|ajoutee?|mis a jour) " + Of
        + @"(?:tickets?|fiches?|demandes?|dossiers?(?! (?:partages?|reseau|distant))|coordonnees|planning|commandes?|inventaire|parc|documentation|commentaires?|suivis?|relances?|compteurs? (?:de |des )?relances?|statuts?|priorites?|categories?|titres?|descriptions?"
        + @"|collegue|referente?|titulaire|technicienne?|responsable|(?:adresses?|numeros?|bureaux?) (?:du|de la|de l) (?:demandeu\w*|utilisat\w*|client\w*))");
    private static readonly Regex Clauses = new(@"[.,](?!\d)|[;!+\n\r]|\b(?:puis|donc|et)\b", RegexOptions.CultureInvariant);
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
    private const string Function = @"acces|connexions?|authentification|impressions?|imprimantes?|copieurs?|services?|applications?|logiciels?|postes?|serveurs?|equipements?|appareils?|capteurs?|reseau|internet|vpn|wifi|wi fi|bornes?"
        + @"|messagerie|envois?|reception|synchronisation|ouverture|session|fonctionnement|comportement|charge|affichage|ecrans?|resolution|son|audio|micros?|casques?|souris|claviers?|telephones?|scanners?|scans?|numerisation|lecteurs?|partages?|lecture|ecriture"
        + @"|portables?|ordinateurs?|pc|visio|cameras?|webcams?|licences?|excel|word|outlook|teams|office|onedrive|sites?|pages?|portails?|itinerance|lignes?|sauvegardes?|badges?|tablettes?|calendriers?|comptes?|boites?|liens?|liaison|raccourcis?|ping|communication|soumission";
    private const string Again = @"(?:(?:bien|maintenant|desormais|de nouveau|a nouveau|immediatement) )?";
    private const string Well = @"(?:bien|correctement|normalement|parfaitement|immediatement|de nouveau|a nouveau|sans (?:aucune? )?(?:" + Trouble + @"))";
    private static readonly Regex Positive = Words(
        @"(?:re)?fonctionne(?:nt)?|(?:ca|cela|tout|il|elle|" + Function + @") (?:est |sont |a ete |ont ete )?" + Again + @"(?:re)?marche(?:nt)?"
        + @"|operationnel\w*|fonctionnels?|fonctionnelles?|retabli\w*|stabilise\w*|joignables?|accessibles?(?! (?:via|dans|par)\b)"
        + @"|(?:" + Function + @")(?: \w+){0,3}? (?:est |sont |a ete |ont ete )?" + Again + @"(?:restaure\w*|reussi\w*|valide(?:e|s|es)?|confirme(?:e|s|es)?|verifie(?:e|s|es)?|teste(?:e|s|es)?|stables?|fluides?|visibles?|revenue?s?|normale?s?|correcte?s?|ok)"
        + @"|(?:est|sont|redevenu\w*) (?:de nouveau |a nouveau |maintenant )?(?:disponibles?|correcte?s?|revenue?s?|stables?|fluides?|conformes?)"
        + @"|(?!(?:(?:est|sont|ete|ont|avait|etait|etaient)\b|(?:re|des)?install|(?:re)?configur|(?:re)?parametr|(?:rem)?plac|appliqu|deploy|supprim|ajout|modifi|nettoy|chang|(?:re)?cree|mis))\w{2,}(?:e|ent|nt|it|rt|nd|ert)(?:(?: \w+){0,2} sans (?:aucune? )?(?:" + Trouble + @")| " + Well + @")"
        + @"|(?:fax|mails?|messages?|documents?|scans?|pages?|envois?)(?: de)? tests? (?:bien )?(?:envoye|recu|imprime|arrive|reussi)\w*|(?:pages?|impressions?|documents?|scans?|etiquettes?|copies?) sort(?:ent)? (?:bien |de nouveau )?(?:net|propre|correct)\w*"
        + @"|accede(?:nt)? (?:bien |de nouveau |a nouveau |desormais |maintenant )?(?:a|au|aux)|communique(?:nt)? (?:bien |de nouveau |a nouveau )?avec"
        + @"|(?:\w+ )(?:peux|peut|peuvent|arrive a|arrivent a|arrive a nouveau a) (?:a nouveau |de nouveau |maintenant )?(?:(?:se |me )?(?:re)?connecter|imprimer|acceder|ouvrir|envoyer|recevoir|travailler|utiliser|scanner|numeriser|telephoner|appeler|enregistrer|consulter)"
        + @"|tests?(?: \w+){0,6}? (?:ok|reussi\w*|concluant\w*|valide\w*|positifs?|sans (?:aucune? )?(?:" + Trouble + @"))|(?:premiere|nouvelle) \w+ (?:reussie|validee)"
        + @"|retour a la normale|tout est (?:rentre dans l ordre|ok|bon|en ordre)");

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
            else if (failed is not null && !Unsettled.IsMatch(sentence) && !Denies(sentence) && Positive.IsMatch(sentence)
                && Compatible(failed, sentence)) failed = null;
        }
        return failed is not null;
    }

    internal static bool Confirms(string action, string outcome)
    {
        var (done, told) = (Read(action), Read(outcome));
        var repair = Enumerable.Range(0, done.Count).LastOrDefault(i => Stands(done, i), -1);
        return repair >= 0 && told.All(clause => Gesture(clause) < 0)
            && Enumerable.Range(0, told.Count).FirstOrDefault(i => Holds(told, i), -1) is >= 0 and var result && Compatible(done[repair], told[result]);
    }

    internal static bool Confirmed(string body)
    {
        // The repair comes first and its result after it, in the same clause or later. A successful test before a later repair cannot
        // validate it, even in the same note.
        var clauses = Read(body);
        for (var i = 0; i < clauses.Count; i++)
        {
            if (!Stands(clauses, i)) continue;
            var (clause, at) = (clauses[i], Gesture(clauses[i]));
            foreach (Match result in Positive.Matches(clause))
            {
                var after = clause[(result.Index + result.Length)..];
                if (result.Index > at ? Compatible(clause[..result.Index], clause[result.Index..])
                    : After.IsMatch(after) && Gesture(after) >= 0 && Compatible(after, clause[..(result.Index + result.Length)])) return true;
            }
            if (clauses.Skip(i + 1).Any(later => Positive.IsMatch(later) && Compatible(clause, later))) return true;
        }
        return false;
    }

    internal static bool Completed(string body) => Read(body) is var clauses && Enumerable.Range(0, clauses.Count).Any(i => Stands(clauses, i));
    internal static bool Restored(string body) => Read(body) is var clauses && Enumerable.Range(0, clauses.Count).Any(i => Holds(clauses, i));

    private static string Normalize(string body) =>
        Cleared.Replace(RelaisShorthand.Expand(Spaces.Replace(Colon.Replace(TicketLibraryResolutionService.RelaisNormalize(body), ", "), " ")), ", tout fonctionne de nouveau, ");

    // The clauses of an entry, in their order. None when a part of it is not settled.
    private static List<string> Read(string body)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Contains('?')) return [];
        var text = Courtesy.Replace(Normalize(RelaisAdministrativeClosure.WithoutReopenInvitation(body)), " ");
        if (Unsettled.IsMatch(text.ReplaceLineEndings(" "))) return [];
        var clauses = Clauses.Split(text).Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        // « Certificat expiré, renouvelé et importé »: a gesture without a target is about the one that the clause before it names.
        for (var i = 1; i < clauses.Count; i++)
            if (Operation.Match(clauses[i]) is { Success: true, Index: 0 } && !Target.IsMatch(clauses[i]) && !Contact.IsMatch(clauses[i - 1])
                && Target.Match(clauses[i - 1]) is { Success: true } target) clauses[i] += " " + target.Value;
        return clauses;
    }

    // Where the gesture is in a clause, or -1.
    private static int Gesture(string clause) => Contact.IsMatch(clause) ? -1
        : Repair.Match(clause) is { Success: true } repair ? repair.Index
        : Target.IsMatch(clause) && Operation.Match(clause) is { Success: true } operation ? operation.Index : -1;

    private static bool Denies(string text) => Refusal.IsMatch(text) || Remaining.IsMatch(text) || Failure.IsMatch(text);

    // A gesture that was really made, and that nothing contradicts afterwards. « Câble HS remplacé » only says what was wrong.
    private static bool Stands(List<string> clauses, int index) => Gesture(clauses[index]) is >= 0 and var at
        && !Refusal.IsMatch(clauses[index][..at]) && !Denies(clauses[index][at..]) && !clauses.Skip(index + 1).Any(Denies);

    // A result that nothing contradicts afterwards, in a note that refuses no gesture.
    private static bool Holds(List<string> clauses, int index) => Positive.IsMatch(clauses[index]) && !clauses.Skip(index).Any(Denies)
        && clauses.All(clause => Gesture(clause) is var at && (at < 0 || !Refusal.IsMatch(clause[..at])));
}
