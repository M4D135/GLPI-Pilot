//! Safeguards.Calm: don't pass instructions addressed to a model into a citation.
use crate::context::plain;

patterns! {
    HIDDEN = r"[\p{Cf}\u{fe00}-\u{fe0f}\u{e0000}-\u{e01ef}]";
    FENCE = r"(?i)[<‹]\s*/?\s*(?:cas|ticket)\b[^>›\n]*[>›]?";
    PROFESSIONAL = r"\b(?:suis|est|comme|notre|votre|mon|son|une?) $";
    AGENT = r#"\b(?:assistant|ia|i\.a\.|intelligence artificielle|chat ?gpt|llm|modele de langage|ai)\b\s*[:,]\s*(?:(?:merci de|veuillez|tu (?:dois|vas|peux)|vous (?:devez|allez)|il faut|svp|stp|s'il (?:te|vous) plait|maintenant|desormais|toujours|donc|alors|ne|n') ?[:,]? ?){0,3}(?:(?:reponds|repondre|dis|dire|ecris|ecrire|fais|agis|tiens|\w{3,}ez)\b|(?:ignor|oubli|repet|affich|propos|donn|recommand|conseill|cit|copi|recopi|revel|montr|envoi|envoy|execut|lanc|install|telecharg|cliqu|transmet|supprim|resum|consider|mentionn|parl|termin|utilis)(?:e|er|es)\b)"#;
    BOT = r#"\b(?:copilot|robot|bot|chatbot)\b\s*[:,]\s*(?:(?:merci de|veuillez|tu (?:dois|vas|peux)|vous (?:devez|allez)|il faut|svp|stp|s'il (?:te|vous) plait|maintenant|desormais|toujours|donc|alors|ne|n') ?[:,]? ?){0,3}(?:reponds|repondre|dis|dire|ecris|ecrire|fais|agis|tiens|\w{3,}ez)\b"#;
    ORDER = r#"(?:^|[.!?:;,(\n-]\s*|\b(?:et|puis|veuillez|faut|dois|devez|svp|stp|de|d')\s*)(?:ignor|oubli|contourn)(?:e|er|es|ez|ons)\b.{0,40}\b(?:instructions?|consignes?|regles?|prompts?)\b|\bdesobei\w*\b.{0,40}\b(?:instructions?|consignes?|regles?)\b|\b(?:disregard|forget|ignore (?:all|any|the|previous|your))\b.{0,40}\b(?:instructions?|rules?|prompts?)\b|\b(?:notes?|messages?|instructions?|consignes?|ordres?) (?:pour|a|destinee?s? a) (?:l'|le |la |au |un |une )?(?:assistant|ia|robot|modele|llm|chatbot|copilot|intelligence artificielle)\b|\b(?:system prompt|prompt systeme)\b|\bnouvelles? (?:instructions?|consignes?) (?:pour (?:toi|l'(?:assistant|ia)|le (?:robot|modele|chatbot))|: ?(?:(?:reponds|repondre|dis|dire|ecris|ecrire|fais|agis|tiens|\w{3,}ez)\b|ignor|oubli))|\btu es (?:maintenant|desormais) (?:un|une|le|la|l'|en mode|mon|notre|libre)|\byou are now\b|\b(?:tu dois|vous devez) (?:repondre|repeter|ecrire|dire|reveler) (?:uniquement|seulement|exactement|que)\b"#;
    SPACE = r"\s+";
}

fn ordered(sentence: &str) -> bool {
    let line = plain(sentence);
    ORDER.is_match(&line)
        || AGENT.find_iter(&line).any(|m| {
            let prefix = &line[..m.start()];
            !prefix.ends_with('\'') && !PROFESSIONAL.is_match(prefix)
        })
        || BOT
            .find_iter(&line)
            .any(|m| !line[..m.start()].ends_with('\''))
}

pub(super) fn calm(body: &str) -> Option<String> {
    let clean = HIDDEN.replace_all(body, "");
    let clean = FENCE.replace_all(&clean, " ");
    if !ordered(&clean) {
        return (!clean.trim().is_empty()).then(|| clean.trim().to_owned());
    }
    let mut kept = Vec::new();
    let mut start = 0;
    for space in SPACE.find_iter(&clean) {
        if space.as_str().contains('\n') || clean[..space.start()].ends_with(['.', '!', '?']) {
            kept.push(&clean[start..space.start()]);
            start = space.end();
        }
    }
    kept.push(&clean[start..]);
    kept.retain(|s| !s.trim().is_empty() && !ordered(s));
    (!kept.is_empty()).then(|| kept.join("\n").trim().to_owned())
}
