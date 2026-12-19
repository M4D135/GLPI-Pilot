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
        + @"|(?:confirmer|confirmez|verifier|verifiez) que|a (?:faire|prevoir|effectuer|realiser|programmer|tester|confirmer|verifier|valider)|reste a(?! (?:votre|ta|leur) (?:entiere )?disposition| l ecoute)|sera|seront|demain"
        + @"|par intermittence|une fois sur deux");
    // Before the repair, these words describe the failure: « le client ne se connectait plus. Profil recréé, connexion OK. » From the
    // repair on, they contradict it. In the clause of the gesture itself, a refusal is about the gesture: « je n’ai pas réinstallé ».
    private const string Trouble = @"erreurs?|problemes?|coupures?|blocages?|bugs?|soucis?|lenteurs?|latences?|plantages?|crashs?|anomalies?|incidents?|dysfonctionnements?|deconnexions?|bourrages?"
        + @"|artefacts?|clignotements?|scintillements?|avertissements?|alertes?|ralentissements?|gresillements?|pertes?|decalages?|saccades?|difficultes?|pannes?|alarmes?|warnings?|bandes?|traces?|parasites?";
    private static readonly Regex Refusal = Words(
        @"ne|n|pas|jamais|aucune?s?|ni(?! (?:" + Trouble + @")\b)|sans(?! (?:aucune? )?(?:" + Trouble + @")\b)|(?:absence|faute) de|devr\w*|doit|doivent|sembl\w*"
        + @"|essai de|tentative|essay\w*|tente\w*|(?<!\bsuite a votre )(?<!\bsuite a la )(?<!\bsuite a cette )(?<!\bsuite a une )demande de|(?<!\bla )(?<!\bcette )(?<!\bvotre )(?<!\bnotre )(?<!\bune )(?<!\bsa )(?<!\bleur )(?:demande (?:la|le|une?|a|au|aux)|demandee?s?)|besoin de|necessaire\w*");
    private static readonly Regex Remaining = Words(
        @"non|en cours|temporaire\w*|mais|cependant|pourtant|toutefois|partiel\w*|seulement|uniquement|a moitie|ko|hs|echec\w*|echou\w*"
        + @"|degrade\w*|au ralenti|ralenti\w*|par moments?|de temps en temps|parfois|plus rien(?! a signaler)|moins (?:bien|vite|souvent)|a peine|presque|sauf|hormis|excepte|contourne\w*|palliati\w*|faute de mieux"
        + @"|(?:sur|depuis|avec) (?:un|une|l) autre|(?:postes?|pc|portables?|ecrans?|imprimantes?|copieurs?|claviers?|souris|casques?|cables?|batteries?|chargeurs?|telephones?|tablettes?|stations?|bornes?|cartes?|routeurs?|switchs?|materiels?|equipements?|appareils?) de (?:pret|secours|rechange|substitution|depannage)"
        + @"|mal(?! (?:branche|enfiche|connecte|configure|parametre|positionne|insere|mis|renseigne|saisi|installe|place|orthographie)\w*)"
        + @"|(?<!\ble )(?<!\bdu )reste(?:nt)? (?!(?:a (?:votre|ta|leur) (?:entiere )?disposition|a l ecoute|ok|allumee?s?|en ligne|en service|a jour|accessibles?|disponibles?|joignables?|visibles?|stables?|fluides?|fonctionnels?|fonctionnelles?|operationnel\w*|ouverte?s?|connectee?s?|active?e?s?|bien|correcte?s?|normale?s?)\b)\w+"
        + @"|persist\w*|perdur\w*|subsist\w*|recidiv\w*|reappar\w*|inaccessible\w*|impossible|indisponible\w*"
        + @"|(?:toujours|encore|reste|a nouveau|de nouveau) (?:le meme|la meme|present\w*|bloque\w*|en panne|en erreur|pareil|des erreurs|d actualite)"
        + @"|(?:probleme|incident|panne|erreur) (?:est )?(?:revenu\w*|revient|reste|continue\w*)|reouvert\w*|recommence\w*");

    // « L’erreur n’apparaît plus », « plus aucune coupure »: the failure is gone. Said with a negation, it is a result like another. Only what
    // says that it stopped counts: « le blocage ne vient plus du poste » and « plus de coupures que la veille » do not.
    private static readonly Regex Cleared = new(
        @"\b(?:(?:l |la |le |les |cette |ces |ce )?(?:messages? d )?(?:" + Trouble + @")(?: (?!(?:qui|que|dont|toujours|encore|et|ou|car|donc|ne|n)\b)\w+){0,5}? ne? (?:(?:se |s )?(?:appara|affich|produi|reprodui|pos|presen|manifest|revien|revenai|surv|remont|persist|exist|declench)\w* plus"
        + @"|(?:est|sont) plus (?:present|constat|visible|reprodui|signal|releve)\w*|s (?:est|sont) (?:pas|plus) (?:reprodui|represent|manifest)\w*)"
        + @"|n (?:y a|a|ai|ont|avons|avez) plus (?:d |de |aucune? |ce |cette |l |le |la )(?:messages? d )?(?:" + Trouble + @")"
        + @"|(?<!\bencore )(?<!\btoujours )(?<!\bbeaucoup )(?<!\bde )(?<!\ben )(?:plus|zero) (?:d |de |aucune? )?(?:messages? d )?(?:" + Trouble + @")"
        + @"|aucune? (?:nouvel(?:le)? |autre )?(?:" + Trouble + @")(?: \w+){0,2}? (?:depuis|a ce jour)"
        + @"|ne (?:se )?(?:coupe|plante|bloque|fige|deconnecte|clignote|gresille|saccade)(?:nt)? plus)\b(?! (?:que|qu)\b)", RegexOptions.CultureInvariant);
    // The closing words of a polite note are neither a reservation nor a condition of the repair.
    private static readonly Regex Courtesy = new(
        @"(?:\A|(?<=[.,;!\r\n]))[^\S\r\n]*(?:(?:et|donc|surtout|bien sur|en tout cas) )?(?:(?:nous |je |on )?(?:cloturons|cloture|fermons|ferme|clos|classons) (?:donc |ainsi |desormais )?(?:la |le |l |votre |cette |ce |cet |notre )?(?:demande|ticket|incident|dossier|fiche)|n hesitez (?:surtout )?pas|ne pas hesiter|merci (?:encore |beaucoup |d avance )?(?:de|pour) (?:votre|ton|leur|cette) "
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
        + @"|restaure|migre|synchronise|autorise|augmente|ajuste|bascule|renomme|libere|reduite?|reintegre|rattache|repositionne|replace|coche|decoche|force|enregistre|reenregistre|attribue|reattribue|reparametre)(?:e|s|es)?"
        // « L’écran intégré » is a part of the computer, « poste intégré au domaine » is a gesture.
        + @"|integre(?:e|s|es)? (?:a|au|aux|dans|en)|renouvellement|appairage (?:refait|effectue|realise)|mise?s? a jour|changement|installation|reparation|correction|reactivation|activation|desactivation|reconnexion|suppression|ajout|vidage|purge|modification"
        + @"|deploiement|restauration|migration|synchronisation|autorisation|attribution|augmentation|reduction|ajustement|reglage|regle(?:e|s|es)? (?!d |de |du |des )(?:\w+ ){0,3}?(?:sur|a|en)|parametrage|parametree|reimport|importation|calibrage"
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
    // « Remplacement refusé par l’utilisateur », « nouveau câble commandé pour remplacement »: the gesture is named, nobody made it.
    private static readonly Regex Unmade = Words(
        @"(?:refuse|abandonne|reporte|repousse|evite)(?:e|s|es)?|inutiles?|possibles?|bloquee?s? par|sous \d+ ?(?:h|heures?|j|jours?|semaines?)|d ici"
        + @"|transmis\w* (?:a|au|aux) (?:la |le |l |les )?(?:support|niveau|equipes?|editeur|prestataire|fournisseur|exploitation|collegues?|service|n ?\d)");
    private static readonly Regex Wanted = Words(@"voulai\w*|veut|veulent|commande(?:e|s|es| pour)");
    // « L’ancien poste est opérationnel »: the result is about what was taken away.
    private static readonly Regex Former = Words(@"ancien(?:ne)?s?");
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

    // Bare "OK", a confirmed appointment and an administrative status are deliberately insufficient. What works again is named, with the words
    // that suit it: « une autre cartouche est disponible », « poste bien récupéré » and « compte vérifié » tell nothing of the failure.
    private const string Use = @"acces|connexions?|authentification|impressions?|envois?|reception|synchronisation|ouverture|session|fonctionnement|affichage|son|numerisation|communication|liaison|soumission|lecture|ecriture|demarrage|lancement|navigation|saisie";
    private const string Reach = @"reseau|internet|vpn|wifi|wi fi|lignes?|liens?|bornes?|ping|partages?|lecteurs?|serveurs?|sites?|pages?|portails?|dossiers?|messagerie|calendriers?|boites?|imprimantes?|copieurs?|scanners?";
    private const string Function = Use + "|" + Reach + @"|services?|applications?|logiciels?|postes?|equipements?|appareils?|capteurs?|comportement|charge|ecrans?|resolution|audio|micros?|casques?|souris|claviers?|telephones?|scans?"
        + @"|portables?|ordinateurs?|pc|windows|visio|cameras?|webcams?|licences?|excel|word|outlook|teams|office|onedrive|itinerance|sauvegardes?|badges?|tablettes?|comptes?|raccourcis?";
    private const string Again = @"(?:(?:bien|maintenant|desormais|de nouveau|a nouveau|immediatement) )?";
    private const string Well = @"(?:bien|correctement|normalement|parfaitement|immediatement|de nouveau|a nouveau|sans (?:aucune? )?(?:" + Trouble + @"))";
    // Between what works and the word that says so: « la connexion au VPN du portable est rétablie ».
    private const string Between = @"(?: (?!(?:ne|n|pas|qui|que|mais|pour|si|et|ou|sans|autre|ancien\w*|neu\w+|remplacement|stock|magasin|ticket|" + Trouble + @")\b)\w+)";
    private const string Is = Between + @"{0,3}? (?:est |sont |a ete |ont ete )?" + Again;
    private const string Whole = @"(?! (?:seulement|uniquement|pour|sur|chez|cote|en partie|a moitie)\b)";
    private const string Place = @"(?! (?:via|dans|par|sur|au|aux|a l|a la|en|jusqu|des|pour|chez)\b)";
    private static readonly Regex Positive = Words(
        @"(?:re)?fonctionne(?:nt)?|(?:ca|cela|tout|il|elle|" + Function + @") (?:est |sont |a ete |ont ete )?" + Again + @"(?:re)?marche(?:nt)?|operationnel\w*|fonctionnels?|fonctionnelles?|stabilise(?:e|s|es)?"
        + @"|(?<!\bdroits )(?<!\bcompte )(?<!\bcomptes )(?<!\bpermissions )(?<!\bparametres )(?<!\bconfiguration )(?<!\breglages )(?<!\bversion )(?<!\bprofil )retabli(?:e|s|es|t|ssent)?"
        + @"|(?:" + Function + @")" + Is + @"(?:reussi(?:e|s|es|t)?|ok(?! pour\b))|(?:" + Use + "|" + Reach + @"|services?)" + Is + @"restaure(?:e|s|es)?|(?:" + Use + @")" + Is + @"(?:valide|confirme)(?:e|s|es)?"
        + @"|(?:" + Use + "|" + Reach + @"|comportement|charge|audio|image|qualite|debit|temps|vitesse|temperature|niveau|tension|copies?|visio|appels?)" + Is + @"(?:normale?s?|correcte?s?|conformes?)"
        + @"|(?:" + Function + @"|image|systeme|appels?|temperature|alimentation|tension)" + Is + @"(?:stables?|fluides?)"
        + @"|(?:" + Use + "|" + Reach + @"|services?|applications?|logiciels?|fichiers?|icones?|mails?|messages?|equipements?|disques?|webcams?|image|raccourcis?|donnees|postes?|outlook|teams|onedrive|sharepoint|citrix|crm|erp)" + Is + @"(?:accessibles?|joignables?|disponibles?|visibles?)" + Place
        + @"|(?:" + Reach + @"|son|image|affichage|signal|connexion|courant|icones?|mails?|messages?|fichiers?|raccourcis?|donnees|favoris) (?:est |sont )?(?:bien )?revenu(?:e|s|es)?(?! (?:de|du|a|au|en)\b)"
        + @"|redevenu\w* (?:disponibles?|accessibles?|joignables?|visibles?|normale?s?|stables?|fluides?)|(?:affichage|images?|impressions?|son|copies?|scans?) (?:est |sont )?(?:bien |de nouveau )?(?:propres?|nets?|nettes?|parfait\w*|fideles?)"
        + @"|(?:" + Use + @")(?: \w+){0,2}? sans (?:aucune? )?(?:" + Trouble + @")"
        + @"|(?:s|se) (?:ouvre|lance|charge|connecte|synchronise|affiche|allume|imprime|enregistre|execute|authentifie|deverrouille|monte|ferme|declenche)(?:nt)? " + Well
        + @"|(?:demarre|boote|imprime|detecte|numerise|scanne|communique|sonne|capte|encaisse)(?:nt)? " + Well + @"|reconnai(?:t|ssent) " + Well
        + @"|(?<!\butilisateur )(?<!\butilisatrice )(?<!\bdemandeur )(?<!\bdemandeuse )(?<!\bpersonne )(?<!\bagent )(?<!\bfournisseur )(?<!\bprestataire )(?<!\btechnicien )(?<!\bcollegue )repond(?:ent)? " + Well
        + @"|(?:mails?|messages?|courriels?|appels?|documents?|pages?|fax|scans?|impressions?|etiquettes?|sms|notifications?|codes?)" + Between + @"{0,3}? (?:(?:re)?part(?:ent)?|arrivent?|passent?|sort(?:ent)?) " + Well
        + @"|(?:ils?|elles?|on|tout|ca|cela|" + Function + @"|crm|erp|niveau|batterie|fichiers?|documents?|images?|videos?|correspondants?|interlocuteurs?)" + Between + @"{0,3}? (?:lit|lisent|envoient?|recoi(?:t|vent)|tourne(?:nt)?|tient|tiennent|(?:re)?part(?:ent)?|remonte(?:nt)?|entend(?:ent)?|charge(?:nt)?|ouvre(?:nt)?|accede(?:nt)?|accepte(?:nt)?(?: \w+){0,2}?) " + Well
        + @"|(?:fax|mails?|messages?|documents?|scans?|pages?|envois?)(?: de)? tests? (?:bien )?(?:envoye|recu|imprime|arrive|reussi)(?:e|s|es)?|(?:pages?|impressions?|documents?|scans?|etiquettes?|copies?) sort(?:ent)? (?:bien |de nouveau )?(?:net|propre|correct)\w*"
        + @"|accede(?:nt)? (?:bien |de nouveau |a nouveau |desormais |maintenant )?(?:a|au|aux)|communique(?:nt)? (?:bien |de nouveau |a nouveau )?avec"
        + @"|(?:\w+ )(?:peux|peut|peuvent|arrive a|arrivent a|arrive a nouveau a) (?:a nouveau |de nouveau |maintenant )?(?:(?:se |me )?(?:re)?connecter|imprimer|acceder|ouvrir|envoyer|recevoir|travailler|utiliser|scanner|numeriser|telephoner|appeler|enregistrer|consulter)"
        + @"|tests?(?: \w+){0,6}? (?:ok|reussi(?:e|s|es|t)?|concluant\w*|valide(?:e|s|es)?|positifs?|sans (?:aucune? )?(?:" + Trouble + @"))|(?:premiere|nouvelle) \w+ (?:reussie|validee)"
        + @"|retour a la normale|tout est (?:rentre dans l ordre|ok|bon|en ordre|correct)"
        // « Problème résolu » is about the failure, « ticket résolu » about the request.
        + @"|(?:probleme|panne|souci|bug|blocage|erreur|anomalie|dysfonctionnement|lenteur|coupure)s? (?:est |sont |a |ont |a ete |ont ete )?(?:bien |maintenant |desormais |enfin )?(?:resolu|regle|corrige|leve|disparu|elimine)(?:e|s|es)?" + Whole
        + @"|(?:postes?|pc|portables?|ordinateurs?|windows|serveurs?|machines?|systeme) (?:\w+ )?demarre(?! (?:sur|en|avec|depuis|a|mais|puis)\b)|bon fonctionnement (?:confirme|constate|verifie|valide)"
        + @"|confirme(?:nt)? (?:le bon fonctionnement|la resolution|le retour a la normale|que (?:c est|tout est) (?:ok|bon|regle|resolu|correct))|retour positif|(?:a|ont) (?:bien |enfin |de nouveau )?pu (?:(?:se |s )?(?:re)?(?:connecter|authentifier)|imprimer|acceder|ouvrir|envoyer|recevoir|travailler|utiliser|scanner|numeriser|enregistrer|consulter)"
        + @"|^(?:bien |tout )?(?:valide|confirme|ok) (?:par|avec|pour|cote) (?:la |le |l |les )?(?:utilisat|demandeu|usager|client)\w*" + Whole);

    // A temporal sequence alone cannot connect e.g. a printer change to a VPN recovery.
    private static readonly Regex SignIn = Words(@"vpn|connexion|(?:me |se )connecter");
    private static readonly Regex Credentials = Words(@"comptes?|sessions?|mot de passe|mdp|authentification|certificats?|mfa|2fa|jetons?|tokens?|appairage|authenticator");
    private static readonly Regex Network = Words(@"vpn|reseau\w*|wi fi|wifi|connexion\w*|connecter|proxy|routeur\w*|dns");
    private static readonly Regex[] Subjects =
    [
        Words(@"imprim\w*|impression\w*|spouleur\w*|toner"),
        Network,
        Words(@"messagerie|outlook|(?:e ?)?mails?|courriels?|envoi|reception|boite"),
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

    internal static bool Confirms(string action, string outcome) => Repaired(Read(action)) is { } repair && Read(outcome) is var told
        && told.All(clause => Gesture(clause) < 0) && Working(told) is { } result && Compatible(repair, result);

    internal static bool Confirmed(string body)
    {
        // The repair comes first and its result after it, in the same clause or later. A successful test before a later repair cannot
        // validate it, even in the same note.
        var clauses = Read(body);
        var results = new List<string>();
        for (var i = clauses.Count - 1; i >= 0; i--)
        {
            var clause = clauses[i];
            if (Made(clause) is >= 0 and var at)
            {
                foreach (Match result in Positive.Matches(clause))
                {
                    var after = clause[(result.Index + result.Length)..];
                    if (result.Index > at ? Compatible(clause[..result.Index], clause[result.Index..])
                        : After.IsMatch(after) && Gesture(after) >= 0 && Compatible(after, clause[..(result.Index + result.Length)])) return true;
                }
                if (results.Any(result => Compatible(clause, result))) return true;
            }
            // What contradicts the end of an entry contradicts all that comes before it.
            if (Denies(clause)) return false;
            if (Positive.IsMatch(clause) && !Former.IsMatch(clause)) results.Add(clause);
        }
        return false;
    }

    internal static bool Completed(string body) => Repaired(Read(body)) is not null;
    internal static bool Restored(string body) => Working(Read(body)) is not null;

    // The last gesture that was really made and that nothing contradicts afterwards.
    private static string? Repaired(List<string> clauses)
    {
        for (var i = clauses.Count - 1; i >= 0; i--)
        {
            if (Made(clauses[i]) >= 0) return clauses[i];
            if (Denies(clauses[i])) return null;
        }
        return null;
    }

    // A result that nothing contradicts afterwards, in a note that refuses no gesture.
    private static string? Working(List<string> clauses) =>
        clauses.Any(clause => Gesture(clause) is >= 0 and var at && Refusal.IsMatch(clause[..at])) ? null
            : clauses.Skip(clauses.FindLastIndex(clause => Denies(clause)) + 1).FirstOrDefault(clause => Positive.IsMatch(clause));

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

    // Where a clause tells a gesture that was really made, or -1. « Câble HS remplacé » only says what was wrong before it.
    private static int Made(string clause) => Gesture(clause) is >= 0 and var at && !Refusal.IsMatch(clause[..at]) && !Wanted.IsMatch(clause[..at])
        && !Unmade.IsMatch(clause[at..]) && !Denies(clause[at..]) ? at : -1;
}
