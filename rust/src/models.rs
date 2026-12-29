//! Offline workstation sizing and model picker. No downloads or changes to the selected model.
use serde::{Deserialize, Serialize};
pub mod engine;
pub mod generation;
pub mod local;
mod measure;
pub mod opencode;
pub mod weights;
use generation::Preset::{self, *};

#[derive(Debug, Deserialize, Serialize, PartialEq, Eq)]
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

const GIB: u64 = 1 << 30;
// RelaisModelCatalog.ChatIds order, with working sets in tenths of a GiB.
const CURRENT: &[(&str, u64, Preset)] = &[
    (ADVISED[4], 41, Distilled4),
    (ADVISED[3], 82, Distilled9),
    (ADVISED[2], 111, Qwen4),
    (ADVISED[1], 150, Qwen4),
    (ADVISED[0], 165, Qwen4),
    ("qwen4-35b-a3b-iq3-s", 175, Qwen4),
    ("qwen4-35b-a3b-iq2-s", 145, Qwen4),
    ("qwen4-35b-a3b-ud-iq2-m", 161, Qwen4),
    ("gemma-4-26b-a4b", 152, Gemma),
    (GOOGLE[1], 82, Gemma),
    (GOOGLE[0], 58, Gemma),
    (IBM[1], 64, Granite),
    (IBM[0], 40, GraniteMicro),
];
// Older installations may still have one of these loaded. Do not offer it.
const LEGACY: &[(&str, u64, Preset)] = &[
    ("qwen3.5-2b", 19, Measured),
    ("qwen3-4b-instruct-2507", 37, LegacyDirect),
    ("qwen3.5-4b", 41, LegacyThinking),
    ("qwen3.5-9b", 82, Measured),
    ("bonsai-2.5-27b", 74, LegacyDirect),
    ("qwen3.8-27b", 117, LegacyThinking),
];

fn model(id: &str) -> Option<(u64, Preset)> {
    CURRENT
        .iter()
        .chain(LEGACY)
        .find(|(name, ..)| *name == id)
        .map(|&(_, tenths, preset)| (tenths * GIB / 10, preset))
}

pub fn memory_need(id: &str) -> Option<u64> {
    model(id).map(|(bytes, _)| bytes)
}

fn fit(need: u64, total: u64) -> &'static str {
    let total = u128::from(total);
    let scaled = u128::from(need) * 10;
    if total == 0 || need == 0 {
        "unknown"
    } else if scaled > total * 7 {
        "too-large"
    } else if scaled > total * 4 {
        "tight"
    } else {
        "ok"
    }
}

#[derive(Debug, Clone, Copy)]
pub struct Memory {
    pub total: u64,
    pub available: u64,
}

impl Memory {
    /// Recover the loaded model's estimated working set, at most once.
    pub fn without(self, id: &str) -> Option<Self> {
        let need = memory_need(id)?;
        Some(Self {
            available: self.available.saturating_add(need).min(self.total),
            ..self
        })
    }

    fn recommended(self) -> Option<&'static str> {
        if self.total == 0 {
            return Some(ADVISED[4]);
        }
        ADVISED.into_iter().find(|&id| {
            if (id == ADVISED[0] && self.total < 30 * GIB)
                || (id == ADVISED[3] && self.total < 15 * GIB)
            {
                return false;
            }
            let need = memory_need(id).expect("Known model");
            match fit(need, self.total) {
                "ok" => true,
                "tight" => self.available >= need + GIB,
                _ => false,
            }
        })
    }

    /// RAM-only assessment. The host can still set installation issues before shortlisting.
    pub fn catalogue(self) -> Vec<OptionRow> {
        let recommended = self.recommended();
        CURRENT
            .iter()
            .map(|&(id, tenths, _)| {
                let need = tenths * GIB / 10;
                OptionRow {
                    id: id.into(),
                    recommended: Some(id) == recommended,
                    trial: !ADVISED.contains(&id),
                    fit: fit(need, self.total).into(),
                    memory_short: self.total > 0 && self.available < need + GIB,
                    issue: String::new(),
                }
            })
            .collect()
    }
}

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
    #[test]
    fn capacity_and_current_availability_are_distinct() {
        let memory = Memory {
            total: 16 * GIB,
            available: 12 * GIB,
        };
        let rows = memory.catalogue();
        assert_eq!(rows.len(), 13);
        assert_eq!(shortlist(&rows), [ADVISED[3], IBM[0], GOOGLE[0]]);
        assert!(rows[2].memory_short && rows[2].fit == "tight");
        let busy = Memory {
            total: 32 * GIB,
            available: 4 * GIB,
        }
        .catalogue();
        assert!(busy.iter().any(|m| m.recommended && m.memory_short));
        assert!(shortlist(&busy).is_empty());
        assert_eq!(fit(40, 100), "ok");
        assert_eq!(fit(70, 100), "tight");
        assert_eq!(fit(71, 100), "too-large");
    }

    #[test]
    fn loaded_weights_do_not_penalize_the_current_model() {
        let memory = Memory {
            total: 16 * GIB,
            available: 3 * GIB,
        };
        assert_eq!(memory.recommended(), Some(ADVISED[4]));
        assert_eq!(
            memory.without(ADVISED[3]).unwrap().recommended(),
            Some(ADVISED[3])
        );
        assert_eq!(
            memory.without("qwen3.5-9b").unwrap().recommended(),
            Some(ADVISED[3])
        );
        assert_eq!(memory.without(ADVISED[0]).unwrap().available, memory.total);
        assert!(memory.without("unknown").is_none());
    }

    #[test]
    fn no_memory_measurement_is_different_from_a_small_machine() {
        let unknown = Memory {
            total: 0,
            available: 0,
        }
        .catalogue();
        assert!(
            unknown
                .iter()
                .all(|m| m.fit == "unknown" && !m.memory_short)
        );
        assert_eq!(shortlist(&unknown), [ADVISED[4]]);
        let small = Memory {
            total: 4 * GIB,
            available: 3 * GIB,
        }
        .catalogue();
        assert!(small.iter().all(|m| !m.recommended));
        assert!(shortlist(&small).is_empty());
    }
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
