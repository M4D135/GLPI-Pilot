//! The original Pilot offers only visible UI destinations. No data, script
//! or URL can be supplied as a destination. The user must click to navigate.
use super::*;
use std::collections::BTreeSet;
fn normalize(s: &str) -> String {
    let value = glpi_pilot::context::plain(s);
    value
        .split(|c: char| !c.is_alphanumeric() || c.len_utf16() != 1)
        .filter(|s| !s.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
}
fn score(query: &str, label: &str) -> usize {
    let target = normalize(label);
    normalize(query)
        .split_whitespace()
        .filter(|w| w.encode_utf16().count() > 2 && target.contains(*w))
        .count()
}
pub(super) fn propose(args: &Value) -> Local<Value> {
    let question = args["question"]
        .as_str()
        .filter(|s| !s.trim().is_empty() && s.encode_utf16().count() <= 2000)
        .ok_or("Consigne invalide.")?;
    let targets = args["targets"]
        .as_array()
        .filter(|v| (1..=160).contains(&v.len()))
        .ok_or("Aucune vue disponible.")?;
    let mut seen = BTreeSet::new();
    let mut choices = vec![];
    for target in targets {
        let (Some(id), Some(label)) = (target["id"].as_str(), target["label"].as_str()) else {
            continue;
        };
        if id.is_empty()
            || id.len() > 40
            || !id
                .bytes()
                .all(|c| c.is_ascii_lowercase() || c.is_ascii_digit() || c == b'-')
            || label.trim().is_empty()
            || label.encode_utf16().count() > 70
            || label.chars().any(char::is_control)
            || !seen.insert(id)
        {
            continue;
        }
        choices.push((score(question, label), id, label));
    }
    choices.sort_by_key(|v| std::cmp::Reverse(v.0));
    if let Some((best, id, label)) = choices.first()
        && *best > 0
        && choices.get(1).is_none_or(|v| v.0 < *best)
    {
        return Ok(
            json!({"id":id,"message":format!("Vue proposée d’après son libellé · {label}")}),
        );
    }
    Ok(json!({"id":"","message":"Aucune vue reconnue avec certitude. Précisez le nom du module."}))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn published_view_ranking_and_ambiguity() {
        let data: Value =
            serde_json::from_str(include_str!("../../../../parity/navigation-updates.json"))
                .unwrap();
        for row in data["rank"].as_array().unwrap() {
            let scores: Vec<_> = data["labels"]
                .as_array()
                .unwrap()
                .iter()
                .map(|l| score(row["question"].as_str().unwrap(), l.as_str().unwrap()))
                .collect();
            assert_eq!(json!(scores), row["scores"]);
        }
        let mut args = json!({"question":"ouvrir les réglages","targets":[{"id":"a","label":"Réglages de l’écran"},{"id":"b","label":"Réglages assistant"},{"id":"https://host","label":"ouvrir les réglages"}]});
        assert_eq!(propose(&args).unwrap()["id"], "");
        args["question"] = json!("réglages écran");
        assert_eq!(propose(&args).unwrap()["id"], "a");
        args["targets"] = json!(vec![json!({"id":"x","label":"écran"}); 161]);
        assert!(propose(&args).is_err());
    }
}
