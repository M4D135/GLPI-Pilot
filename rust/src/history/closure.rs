//! Separate an administrative closing formula from actual technical evidence.
//! Normalization never changes the text of the returned citation.
use super::normalize;
use std::collections::HashSet;
use std::sync::LazyLock;

patterns! {
    TOKEN = r#"[\p{L}\p{N}]+"#;
    NAMED_TICKET = r#"\b(ticket|dossier) [\w@#.-]{1,32} (est (?:clos|cloture|ferme|resolu))\b"#;
    REOPEN = r#"\b(?:(?:ouvrir|rouvrir|reprendre) (?:un |une |le |la |ce |cette )?(?:nouveau |nouvelle )?(?:ticket|dossier|demande)|(?:faire|creer|deposer|soumettre) (?:une nouvelle demande|un nouveau ticket))\b"#;
    SOLUTION_HEADER = r#"\Asolution *[·•] *(?:\d{4}-\d{2}-\d{2}|\d{1,2}[/.-]\d{1,2}[/.-]\d{4})(?:[ t](?:a )?\d{1,2}:\d{2}(?::\d{2})?)? *[·•] *[\p{L}\[\(][\p{L}\p{N}.'’_@()\[\]-]{0,39}(?: [\p{L}\[\(][\p{L}\p{N}.'’_@()\[\]-]{0,39}){0,3} *(?::|[·•]|\r?\n)"#;
    NO_REPLY = r#"\b(?:sans|aucune?|(?:absence|faute|pas(?: eu| recu)?) de) (?:reponses?|retours?)\b"#;
    CONTACT = r#"\b(?:(?:conversation|entretien|echange|appel) telephonique|(?:prise (?:en|de) main|intervention) a distance(?: sur (?:le|votre|son|ce) poste(?: de travail)?)?)\b"#;
    OUTCOME = r#"\b(?:probleme|incident|souci|dysfonctionnement) (?:(?:est|etant|a (?:bien )?ete) )?(?:bien |desormais |maintenant )?(?:resolu|regle)\b"#;
    SHORT_CLOSURE = r#"\A(?:bonjour )?(?:(?:(?:(?:le|la|ce|cette|votre) )?(?:ticket|dossier|incident|demande) (?:est |a ete )?)?(?:clos|close|cloturee?|fermee?|fermeture) (?:sans suite|administrati(?:f|ve)|automatique(?:ment)?(?: (?:sans|faute de|en l absence de) (?:reponse|retour)(?: du demandeur| de l utilisateur| de votre part)?)?|pour doublon|a la demande (?:du demandeur|de l utilisateur)|(?:sans|faute de|en l absence de) (?:reponse|retour)(?: du demandeur| de l utilisateur| de votre part)?)|(?:sans|faute de|en l absence de) (?:reponse|retour)(?: du demandeur| de l utilisateur| de votre part)? nous (?:cloturons|fermons) (?:(?:le|la|ce|cette|votre) )?(?:ticket|dossier|incident|demande))(?: apres (?:une|deux|trois|plusieurs|[1-9]) relances?)?\z"#;
    SIGNATURE = r#"\bdepartement (?:de la )?production informatiques?\b"#;
    CONSENT = r#"\b(?:(?:votre|son) (?:accord|validation|confirmation)|(?:accord|validation|confirmation) (?:du demandeur|de la demandeuse|de l utilisateur|de l utilisatrice|du client)|comme convenu|suite a notre echange(?: telephonique)?)\b"#;
    SHORT_CONSENT_CLOSURE = r#"\b(?:(?:clos|close|cloturee?|fermee?|fermeture) (?:avec|apres|suite a|sur) (?:l |la )?accord|accord (?:pour (?:la )?cloture|de cloture))\b"#;
    SALUTATION = r#"\A(?:(?:je vous souhaite|nous vous souhaitons|en vous souhaitant) (?:une? )?)?(?:(?:egalement|aussi) )?(?:tres )?(?:bon|bonne|agreable) (?:fin de )?(?:journee|soiree|apres midi|week end|weekend)(?: a vous| a toute l equipe)?(?: aussi| egalement)?\z"#;
    CLOSED = r#"\b(?:(?:ticket|dossier|incident|demande) (?:a (?:donc )?ete |est |sera )?(?:donc |desormais )?(?:clos|close|cloture[er]?|ferme[er]?|resolue?)(?: automatiquement)?|(?:clos|clore|clotur(?:e|er|ons)|ferm(?:e|er|ons|eture)) (?:automatique(?:ment)? )?(?:donc )?(?:de )?(?:(?:ce|cette|votre|notre|le|la|du) )?(?:presente? )?(?:ticket|dossier|demande|incident))\b"#;
    REOPEN_INVITATION = r"[ \t]*si (?:le|votre) probleme (?:persiste|perdure)(?:\s*[,;:]\s*|\s+)(?:merci (?:de |d )(?:bien vouloir )?|nous vous invitons a |vous pouvez )?(?:(?:ouvrir|rouvrir|reprendre) (?:un |une |le |la |ce |cette )?(?:nouveau |nouvelle )?(?:ticket|dossier|demande)|(?:faire|creer|deposer|soumettre) (?:une nouvelle demande|un nouveau ticket))";
    HORIZONTAL = r"[^\S\r\n]+";
    REFERENCE = r"\b(?:ticket|dossier|demande|reference|numero de (?:ce|cette|la|notre) \[?\p{L}+\]?)\s*#?\s*\d+\b";
    TODAY = r"\baujourd['’]hui\b";
}
static COURTESY: LazyLock<HashSet<&str>> = LazyLock::new(|| {
    "bonjour bonsoir merci bien bonne fin journee soiree egalement aussi salutation salutations sinceres meilleures cordialement madame monsieur personne equipe le la les de du des centre service services support assistance bureau departement guichet informatique informatiques technique techniques techniciens correspondant correspondants".split_whitespace().collect()
});
static ADMINISTRATIVE: LazyLock<HashSet<&str>> = LazyLock::new(|| {
    "a absence accord accordons administratif administrative apres assistance au aucun aucune aujourdhui aux avec avez avons besoin bien bon bonjour bonne bureau c ce ceci cela centre ces cet cette chere chers ci client clos cloture cloturee cloturer cloturons comme concernant conclusion cordialement d dans de demande demandes demandeur departement des donc dossier dossiers du e effet en equipe est et etant ete faute ferme fermee fermons fin gestion guichet il incident indiquant informatique intervention intervenue jour journee l la le les leur m madame merci monsieur n ne necessaire necessaires ni non nos notre nous nouveau nouvel nouvelle numero numerote on p par part pas personne pole pour precedent precedente precisant probleme rappel rappelant re reference references remercier remercions reponse reponses resolu resolue retour retours s sa salutation salutations sans se service services si signalement son soucis sous suite suivi support sur t technicien techniciens technique ticket tickets toutefois un une validation votre vous ayant complementaire complementaires eu informations information invite invitons hesitez je perdure persiste permettons pouvez procedons recu renseignements vouloir allons aussi clore desormais egalement fermeture j ai present presente procede confirmation automatique automatiquement".split_whitespace().collect()
});

pub(super) fn without_invitation(body: &str) -> String {
    let text = normalize(body);
    if !text.contains("persiste") && !text.contains("perdure") {
        return text;
    }
    let text = text.replace(['’', '\''], " ");
    let mut kept = String::new();
    let mut last = 0;
    for m in REOPEN_INVITATION.find_iter(&text) {
        let trailing = text[m.end()..].trim_start_matches([' ', '\t']);
        if (m.start() == 0 || text[..m.start()].ends_with(['.', '!', ';', '\r', '\n']))
            && (trailing.is_empty() || trailing.starts_with(['.', '!', ';', '\r', '\n']))
        {
            kept.push_str(&text[last..m.start()]);
            kept.push(' ');
            last = m.end();
        }
    }
    kept.push_str(&text[last..]);
    kept
}

fn words(text: &str) -> String {
    TOKEN
        .find_iter(text)
        .map(|w| w.as_str())
        .collect::<Vec<_>>()
        .join(" ")
}

fn phrase(text: &str) -> String {
    SIGNATURE
        .replace_all(&words(text), "departement informatique")
        .into_owned()
}

fn short_closure(text: &str) -> bool {
    if !text.contains("clo") && !text.contains("ferm") {
        return false;
    }
    let phrases = text
        .split(['.', ';', '!', '\r', '\n'])
        .map(phrase)
        .filter(|s| !SALUTATION.is_match(s) && !s.split_whitespace().all(|w| COURTESY.contains(w)))
        .collect::<Vec<_>>();
    SHORT_CLOSURE.is_match(&phrases.join(" "))
}

pub(super) fn only(body: &str) -> bool {
    let folded = normalize(body);
    let text = HORIZONTAL.replace_all(&folded, " ");
    let text = SOLUTION_HEADER.replace(&text, "");
    let text = NAMED_TICKET.replace_all(&text, "$1 $2");
    let text = REFERENCE.replace_all(&text, "ticket");
    if short_closure(&text) {
        return true;
    }
    let bare = words(&text);
    if (1..=2).contains(&bare.split_whitespace().count())
        && bare.split_whitespace().all(|w| {
            matches!(
                w,
                "resolu"
                    | "resolue"
                    | "clos"
                    | "close"
                    | "cloture"
                    | "cloturee"
                    | "ferme"
                    | "fermee"
                    | "termine"
                    | "terminee"
            )
        })
    {
        return true;
    }
    let with_consent = text.contains("accord")
        && SHORT_CONSENT_CLOSURE.is_match(&CONSENT.replace_all(&bare, "accord"));
    if !CLOSED.is_match(&text) && !with_consent && !OUTCOME.is_match(&text) {
        return false;
    }
    let today = TODAY.replace_all(&text, "aujourdhui");
    for clause in today.split(['.', '!', '?', ';', '\n', '\r']) {
        let line = phrase(clause);
        if SALUTATION.is_match(&line) {
            continue;
        }
        let contact = CONTACT.is_match(&line);
        let line = CONTACT.replace_all(&line, "intervention");
        let outcome = OUTCOME.is_match(&line);
        let line = OUTCOME.replace_all(&line, "probleme resolu");
        let consent = CONSENT.is_match(&line);
        let line = CONSENT.replace_all(&line, "accord");
        let administrative = contact
            || outcome
            || consent
            || CLOSED.is_match(&line)
            || SHORT_CONSENT_CLOSURE.is_match(&line)
            || REOPEN.is_match(&line)
            || NO_REPLY.is_match(&line)
            || matches!(
                line.as_ref(),
                "si le probleme perdure"
                    | "si le probleme persiste"
                    | "si votre probleme perdure"
                    | "si votre probleme persiste"
            );
        let dictionary = if administrative {
            &ADMINISTRATIVE
        } else {
            &COURTESY
        };
        if !REOPEN
            .replace_all(&line, "demande")
            .split_whitespace()
            .all(|w| dictionary.contains(w))
        {
            return false;
        }
    }
    true
}
