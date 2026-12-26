//! Text rules from RelaisHistoryProof and BrowserService.Dispute.
use super::{closure, dashboard, normalize};

patterns! {
    SPACES = r#"(?:[^\S\r\n]|[:'’‐‑-])+"#;
    RESERVATION = r#"\b(?:ne|n|pas|jamais|non|aucune?s?|ni|sans|(?:absence|faute) de|en attente|en cours|a suivre|a revoir|a surveiller|si|sous reserve|a condition|peut etre|pourrai\w*|aurai\w*|serai\w*|devr\w*|sembl\w*|probable\w*|a priori|provisoir\w*|temporaire\w*|momentanement|pour (?:le moment|l instant)|en test|a l essai|essai de|tentative|essay\w*|tente\w*|preconis\w*|propos\w*|conseill\w*|recommand\w*|prevu\w*|planifi\w*|programmee?s?|envisag\w*|annul\w*|il faut|il faudra|doit|doivent|vais|allons|demande (?:de|la|le|une?)|demandee|besoin de|merci de|pouvez vous|afin que|pour que|necessaire\w*|a (?:renouveler|reinitialiser|reinstaller|reconfigurer|remplacer|refaire)|t (?:il|elle)|est ce que|attends?|attendons|souhait\w*|voudrai\w*|a venir|(?:confirmer|confirmez|verifier|verifiez) que|a (?:faire|prevoir|effectuer|realiser|programmer|tester|confirmer|verifier|valider)|reste a|sera|seront|demain|mais|cependant|pourtant|toutefois|partiel\w*|mal|seulement|uniquement|a moitie|par intermittence|une fois sur deux|ko|hs|echec\w*|echou\w*|persiste\w*|perdure\w*|subsiste\w*|recidive\w*|reappar\w*|inaccessible\w*|impossible|indisponible\w*|(?:toujours|encore|reste|a nouveau|de nouveau) (?:le meme|la meme|present\w*|bloque\w*|en panne|en erreur|pareil|des erreurs|d actualite)|(?:probleme|incident|panne|erreur) (?:est )?(?:revenu\w*|revient|reste|continue\w*)|reouvert\w*|recommence\w*)\b"#;
    TARGET = r#"\b(?:comptes?|profils?|mots? de passe|mdp|droits?|permissions?|groupes?|acces|sessions?|certificats?|caches?|cookies?|services?|serveurs?|postes?|pc|ordinateurs?|machines?|clients?|applications?|logiciels?|programmes?|pilotes?|drivers?|versions?|correctifs?|patchs?|parametres?|configurations?|regles?|fichiers?|bases?|registres?|reseaux?|cartes?|connexions?|vpn|wifi|wi fi|dns|ip|proxy|routeurs?|switchs?|bornes?|ports?|cables?|prises?|authentification|mfa|2fa|jetons?|tokens?|appairage|authenticator|tunnels?|imprimantes?|impressions?|files?|spouleurs?|scanners?|boites?|messagerie|outlook|navigateurs?|extensions?|ecrans?|disques?|batteries?|alimentations?|capteurs?|connecteurs?|condensateurs?|modules?|equipements?|peripheriques?)\b"#;
    OPERATION = r#"\b(?:(?:remplace|change|redemarre|reinitialise|reinstalle|desinstalle|installe|reconfigure|configure|corrige|repare|debloque|reactive|active|desactive|rebranche|branche|reconnecte|recree|supprime|ajoute|vide|purge|nettoye|modifie|applique|deploye|resynchronise|deverrouille|renouvele|importe|appaire|reappaire|reassocie|reenrole)e?s?|deverrouillage|renouvellement|reappairage|reassociation|reenrolement|appairage (?:refait|effectue|realise)|mise?s? a jour|remplacement|changement|redemarrage|reinitialisation|reinstallation|desinstallation|installation|reconfiguration|correction|reparation|deblocage|reactivation|rebranchement|reconnexion|recreation|suppression|ajout|vidage|purge|nettoyage|modification|deploiement|resynchronisation|relance (?:du |de la |le |la )?(?:service|spouleur|serveur|application))\b"#;
    CONTACT = r#"\b(?:relance (?:du |le )?(?:client|demandeur|utilisateur)|(?:ticket|demande|dossier) (?:mis a jour|modifie|supprime)|mise a jour (?:du ticket|du dossier|de la demande))\b"#;
    CLAUSES = r#"[.,;!\n\r]|\b(?:puis|donc|et)\b"#;
    AFTER = r#"^ (?:apres|suite a|grace a) "#;
    FAILURE = r#"\b(?:sans (?:succes|effet|resultat|amelioration)|aucune amelioration|(?:toujours|encore) (?:ko|hs|en panne|la meme erreur|le meme probleme)|(?:non|pas) (?:resolue?|corrigee?)|(?:probleme|incident|blocage|panne|erreur) (?:est )?(?:(?:toujours|encore) presente?|persiste|revient|revenue?)|(?:fonctionne|marche|se connecte|repond) (?:toujours |encore )?(?:pas|plus)|(?:connexion|acces|test) (?:est )?(?:toujours |encore )?(?:refuse\w*|impossible|ko|en echec)|(?:solution|correctif|depannage) (?:est )?(?:inefficace|sans effet)|(?:ticket|incident|demande) (?:a ete |est )?(?:re)?ouvert a nouveau)\b"#;
    POSITIVE = r#"\b(?:(?:ca|cela|tout|il|elle|acces|connexions?|authentification|impressions?|imprimantes?|services?|applications?|logiciels?|postes?|serveurs?|equipements?|appareils?|capteurs?|reseau|vpn|wifi|wi fi|messagerie|envoi|reception|synchronisation|ouverture|session|fonctionnement) (?:est |sont |a ete |ont ete )?(?:(?:bien|maintenant|desormais|de nouveau|a nouveau) )?(?:(?:re)?fonctionne(?:nt)?|(?:re)?marche(?:nt)?|operationnel\w*|fonctionnels?|fonctionnelles?|retabli\w*|restaure\w*|accessible\w*|reussi\w*)|(?:acces|connexions?|authentification|impressions?|imprimantes?|services?|applications?|logiciels?|postes?|serveurs?|equipements?|appareils?|capteurs?|reseau|vpn|wifi|wi fi|messagerie|envoi|reception|synchronisation|ouverture|session|fonctionnement) (?:est |sont )?ok|(?:re)?fonctionne(?:nt)? (?:de nouveau|a nouveau|normalement|correctement|maintenant|parfaitement)|(?:acces|connexion|impression|service|fonctionnement) (?:au |aux |a la |du |d |de |de la |de l )?\w+ (?:est |a ete )?(?:retabli\w*|operationnel\w*|ok)|(?:je|il|elle|utilisateur|utilisatrice|demandeur) (?:peux|peut|arrive (?:a nouveau |de nouveau )?a) (?:a nouveau |de nouveau |maintenant )?(?:imprimer|se connecter|me connecter|acceder|ouvrir|envoyer|recevoir)|(?:j|il|elle|l utilisateur|l utilisatrice|le demandeur) (?:ai|a) (?:(?:de nouveau|a nouveau|maintenant) )?acces(?: (?:de nouveau|a nouveau|normalement))?|(?:l |la |le )?(?:acces|connexion|vpn|service|reseau|intranet) (?:est |sont )?(?:revenu\w*|de nouveau (?:accessible|disponible|operationnel\w*)|a nouveau (?:accessible|disponible|operationnel\w*))|tests? (?:d |de |du )?(?:impression|connexion(?: (?:au )?vpn)?|acces|envoi|authentification|fonctionnement|fonctionnels?|vpn) (?:ok|reussi\w*|concluant\w*|valide\w*)|retour a la normale|tout est rentre dans l ordre)\b"#;
    SIGN_IN = r#"\b(?:vpn|connexion|(?:me |se )connecter)\b"#;
    CREDENTIALS = r#"\b(?:comptes?|sessions?|mot de passe|mdp|authentification|certificats?|mfa|2fa|jetons?|tokens?|appairage|authenticator)\b"#;
    NETWORK = r#"\b(?:vpn|reseau\w*|wi fi|wifi|connexion\w*|connecter|proxy|routeur\w*|dns)\b"#;
    WITHOUT_ERROR = r"^ (?:erreur|incident|probleme|souci|difficulte)s?\b";
    PRINTING = r"\b(?:imprim\w*|impression\w*|spouleur\w*|toner)\b";
    MAIL = r"\b(?:messagerie|outlook|mails?|courriels?|envoi|reception|boite)\b";
    SCREEN = r"\b(?:ecrans?|affichage|moniteurs?)\b";
    SCAN = r"\b(?:scanners?|numeris\w*)\b";
    IF = r"\bsi\b";
    REJECTED_SOLUTION = r#"\b(?:solution (?:refusee|rejetee|invalidee|inefficace)|(?:refus|rejet) de la solution)\b"#;
    REOPENED = r#"\b(?:(?:ticket |incident )(?:reouvert|rouvert)|reouverture|reouvrir le ticket|rouvrir le ticket|reopened)\b"#;
    PERSISTENT = r#"\b(?:(?:probleme|incident|panne|dysfonctionnement|erreur|blocage) (?:est )?(?:(?:toujours|encore|a nouveau|de nouveau) )?(?:present\w*|la|revenu\w*|d actualite|persiste\w*|subsiste\w*|reappar\w*|perdure\w*)|toujours (?:ko|hs|impossible|la meme panne)|(?:ca|cela) (?:ne )?(?:va|marche|fonctionne) (?:toujours )?pas|(?:test|connexion|acces) (?:toujours )?ko)\b"#;
    DISPUTED = r#"\b(?:solution (?:refusee|rejetee|invalidee|inefficace)|(?:refus|rejet) de la solution|(?:probleme|incident) (?:non resolu|persiste|revient)|(?:toujours|encore) (?:en panne|bloque|la meme erreur)|(?:ne )?(?:fonctionne|marche) (?:toujours )?(?:pas|plus)|aucune amelioration|recidive|rechute|non corrige|echec du correctif|not resolved|still fails)\b"#;
    REFUSED = r#"\b(?:refusee?|rejetee?|rejected|refused)\b"#;
}

// Rust regex deliberately has no look-around. Exempt only the exact
// "sans erreur" family; a second reservation still disqualifies the entry.
fn reserved(text: &str) -> bool {
    RESERVATION
        .find_iter(text)
        .any(|m| m.as_str() != "sans" || !WITHOUT_ERROR.is_match(&text[m.end()..]))
}

fn eligible(body: &str) -> String {
    if body.trim().is_empty() || body.contains('?') {
        return String::new();
    }
    let body = closure::without_invitation(body);
    let text = SPACES.replace_all(&body, " ");
    if reserved(
        &text
            .replace("\r\n", " ")
            .replace(['\n', '\r', '\u{85}', '\u{2028}', '\u{2029}'], " "),
    ) || FAILURE.is_match(&text)
    {
        String::new()
    } else {
        text.into_owned()
    }
}

fn operation(clause: &str) -> bool {
    OPERATION.is_match(clause) && TARGET.is_match(clause) && !CONTACT.is_match(clause)
}

fn compatible(action: &str, result: &str) -> bool {
    let topics = [&PRINTING, &NETWORK, &MAIL, &CREDENTIALS, &SCREEN, &SCAN];
    let left = topics.map(|r| r.is_match(action));
    let right = topics.map(|r| r.is_match(result));
    !left.contains(&true)
        || !right.contains(&true)
        || left.iter().zip(right).any(|(a, b)| *a && b)
        || left == [false, false, false, true, false, false]
            && SIGN_IN.is_match(result)
            && right == [false, true, false, false, false, false]
}

pub(super) fn completed(body: &str) -> bool {
    CLAUSES.split(&eligible(body)).any(operation)
}

/// An outcome on a different row must not describe a second repair.
pub(super) fn confirms(action: &str, outcome: &str) -> bool {
    let left = eligible(action);
    let right = eligible(outcome);
    if !POSITIVE.is_match(&right) || CLAUSES.split(&right).any(operation) {
        return false;
    }
    let action = CLAUSES.split(&left).filter(|s| operation(s)).last();
    let result = CLAUSES.split(&right).find(|s| POSITIVE.is_match(s));
    action.zip(result).is_some_and(|(a, b)| compatible(a, b))
}

/// Pair a functional outcome with the nearest preceding action. An outcome
/// appearing before an action needs explicit causation ("grâce à…").
pub(super) fn confirmed(body: &str) -> bool {
    let text = eligible(body);
    let mut action = None;
    for clause in CLAUSES.split(&text) {
        let Some(result) = POSITIVE.find(clause) else {
            if operation(clause) {
                action = Some(clause);
            }
            continue;
        };
        let before = &clause[..result.start()];
        let after = &clause[result.end()..];
        if AFTER.is_match(after) && operation(after) {
            return compatible(after, &clause[..result.end()]);
        }
        if operation(before) {
            return compatible(before, &clause[result.start()..]);
        }
        if action.is_some_and(|a| compatible(a, clause)) {
            return true;
        }
    }
    false
}

fn reports_failure(body: &str) -> bool {
    let body = normalize(body);
    let text = SPACES.replace_all(&body, " ");
    let mut failed = None;
    for sentence in text.split(['.', ';', '!', '\r', '\n']).map(str::trim) {
        if sentence.contains('?') {
            continue;
        }
        if let Some(m) = FAILURE.find(sentence) {
            if !IF.is_match(&sentence[..m.start()]) {
                failed = Some(sentence);
            }
        } else if let Some(previous) = failed
            && !reserved(sentence)
            && POSITIVE.is_match(sentence)
            && compatible(previous, sentence)
        {
            failed = None;
        }
    }
    failed.is_some()
}

pub(super) fn disputed(kind: &str, body: &str, info: &str) -> bool {
    if !matches!(
        kind,
        "Solution" | "Suivi" | "Validation" | "Événement" | "Tâche"
    ) {
        return false;
    }
    let shared_kind = matches!(kind, "Suivi" | "Tâche");
    let text = if shared_kind {
        closure::without_invitation(body)
    } else {
        body.to_owned()
    };
    if shared_kind && reports_failure(&text) {
        return true;
    }
    let normalized = dashboard(&format!("{text} {info}"));
    let mark = dashboard(info);
    let subject = if kind == "Solution" && !REJECTED_SOLUTION.is_match(&normalized) {
        &mark
    } else {
        &normalized
    };
    REOPENED.is_match(subject)
        || PERSISTENT.is_match(subject)
        || DISPUTED.is_match(subject)
        || kind != "Événement" && REFUSED.is_match(&mark)
}
