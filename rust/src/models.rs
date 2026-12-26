//! Portable model picker. The host supplies validated catalogue rows with current
//! memory availability. Not involved in installation, downloads or permissions.
use serde::Deserialize;

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct OptionRow {
    pub id: String,
    pub recommended: bool,
    pub trial: bool,
    pub issue: String,
    pub fit: String,
    pub memory_short: bool,
}

const ADVISED: [&str; 5] = [
    "qwen4-35b-a3b",
    "qwen4-35b-a3b-iq3-xxs",
    "qwen4-35b-a3b-iq2-xxs",
    "qwen3.8-9b-distill",
    "qwen3.8-4b-distill",
];
const IBM: [&str; 2] = ["granite-4.0-micro", "granite-4.2-8b"];
const GOOGLE: [&str; 2] = ["gemma-4-e4b", "gemma-4-12b"];

/// At most one candidate per family. No trial is treated as an automatic selection.
pub fn shortlist(models: &[OptionRow]) -> Vec<&'static str> {
    let fits = |id: &&str| {
        models.iter().any(|m| {
            m.id == *id
                && !m.memory_short
                && m.issue.is_empty()
                && (matches!(m.fit.as_str(), "ok" | "tight")
                    || m.fit == "unknown" && m.recommended && !m.trial)
        })
    };
    let recommended = models.iter().find(|m| m.recommended && !m.trial);
    let primary =
        recommended.and_then(|m| ADVISED.into_iter().skip_while(|id| *id != m.id).find(fits));
    [
        primary,
        IBM.into_iter().find(fits),
        GOOGLE.into_iter().find(fits),
    ]
    .into_iter()
    .flatten()
    .collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    fn row(id: &str, recommended: bool) -> OptionRow {
        OptionRow {
            id: id.into(),
            recommended,
            trial: !ADVISED.contains(&id),
            issue: String::new(),
            fit: "ok".into(),
            memory_short: false,
        }
    }
    #[test]
    fn smaller_hardware_does_not_inherit_the_largest_model() {
        let mut rows = vec![
            row(ADVISED[0], false),
            row(ADVISED[3], true),
            row(ADVISED[4], false),
            row(IBM[0], false),
            row(IBM[1], false),
            row(GOOGLE[0], false),
            row(GOOGLE[1], false),
        ];
        assert_eq!(shortlist(&rows), [ADVISED[3], IBM[0], GOOGLE[0]]);
        rows[1].memory_short = true;
        rows[3].issue = "Erreur".into();
        rows[5].fit = "too-large".into();
        assert_eq!(shortlist(&rows), [ADVISED[4], IBM[1], GOOGLE[1]]);
    }
    #[test]
    fn a_large_workstation_keeps_two_compact_alternatives() {
        let rows = [
            row("gemma-4-12b", false),
            row("granite-4.2-8b", false),
            row("granite-4.0-micro", false),
            row("gemma-4-e4b", false),
            row(ADVISED[0], true),
        ];
        assert_eq!(
            shortlist(&rows),
            [ADVISED[0], "granite-4.0-micro", "gemma-4-e4b"]
        );
    }

    #[test]
    fn unknown_memory_never_recommends_a_trial() {
        let mut rows = vec![
            row(ADVISED[4], true),
            row(IBM[1], false),
            row(GOOGLE[1], false),
        ];
        for r in &mut rows {
            r.fit = "unknown".into();
        }
        assert_eq!(shortlist(&rows), [ADVISED[4]]);
        rows[0].memory_short = true;
        assert!(shortlist(&rows).is_empty());
    }
}
