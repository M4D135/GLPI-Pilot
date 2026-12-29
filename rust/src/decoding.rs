//! Interpret visible controls and structural GLPI marks. All free text stays
//! with the host. A null replacement retains the corresponding local string.
use serde::{Deserialize, Serialize};

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Control {
    Text,
    Rich,
    Selected,
    Checked,
    Unchecked,
    Radio,
    EmptyRadio,
}

pub fn field(controls: &[Control]) -> Option<Vec<Option<&'static str>>> {
    if controls.is_empty() {
        return None;
    }
    Some(
        controls
            .iter()
            .map(|control| match control {
                Control::Checked | Control::EmptyRadio => Some("Oui"),
                Control::Unchecked => Some("Non"),
                Control::Selected | Control::Text | Control::Radio | Control::Rich => None,
            })
            .collect(),
    )
}

#[derive(Deserialize, PartialEq, Eq)]
#[serde(rename_all = "lowercase")]
enum Mark {
    Itilcontent,
    #[serde(rename = "original-description")]
    OriginalDescription,
    Followup,
    Task,
    Solution,
    Document,
    Validation,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Frame {
    marks: Vec<Mark>,
    locked: bool,
    refused: bool,
    visibility: String,
    private_flag: String,
}

#[derive(Debug, Serialize, PartialEq, Eq)]
pub struct Event {
    kind: &'static str,
    refusal: &'static str,
    privacy: &'static str,
    audience: &'static str,
}

impl Frame {
    pub fn decode(&self) -> Event {
        use Mark::*;
        // Precedence is independent of DOM class order.
        let has = |mark| self.marks.contains(&mark);
        let kind = if has(Itilcontent) || has(OriginalDescription) {
            "Description initiale"
        } else if has(Followup) {
            "Suivi"
        } else if has(Task) {
            "Tâche"
        } else if has(Solution) {
            "Solution"
        } else if has(Document) {
            "Document"
        } else if has(Validation) {
            "Validation"
        } else {
            "Événement"
        };
        // Absent, invalid and explicitly public are three different states.
        let audience = match (self.visibility.as_str(), self.private_flag.as_str()) {
            _ if self.locked => "Privée",
            ("private" | "privée" | "privé" | "internal", _) | (_, "1" | "true") => "Privée",
            ("", "") => "",
            ("" | "public" | "publique" | "published", "" | "0" | "false") => "Publique",
            _ => "Ambiguë",
        };
        Event {
            kind,
            refusal: if kind == "Solution" && self.refused {
                "Solution refusée"
            } else {
                ""
            },
            privacy: if self.locked { "Privé" } else { "" },
            audience,
        }
    }
}

/// Rebuild the final rows in the native host, with no intermediate IPC.
/// Mismatched DOM tags must fail the whole section, never shift columns.
pub fn field_row(row: &[String]) -> Option<Vec<String>> {
    let (label, parts) = row.split_first()?;
    let (pairs, remainder) = parts.as_chunks::<2>();
    if pairs.is_empty() || !remainder.is_empty() {
        return None;
    }
    let controls = pairs
        .iter()
        .map(|pair| {
            Control::deserialize(
                serde::de::value::StrDeserializer::<serde::de::value::Error>::new(&pair[0]),
            )
        })
        .collect::<Result<Vec<_>, _>>()
        .ok()?;
    let values = field(&controls)?
        .into_iter()
        .zip(pairs)
        .map(|(replacement, pair)| replacement.unwrap_or(&pair[1]))
        .collect::<Vec<_>>();
    Some(vec![label.clone(), values.join("\n")])
}

pub fn timeline_row(row: &[String], frame: &Frame) -> Option<Vec<String>> {
    let [date, author, body, state, details] = row else {
        return None;
    };
    let event = frame.decode();
    let author = match author.split_at_checked(7) {
        Some((prefix, rest)) if prefix.eq_ignore_ascii_case("Picture") => rest,
        _ => author,
    };
    let info = [
        state.as_str(),
        event.refusal,
        event.privacy,
        details.as_str(),
    ]
    .into_iter()
    .filter(|value| !value.is_empty())
    .collect::<Vec<_>>()
    .join("\n");
    Some(vec![
        event.kind.into(),
        date.clone(),
        author.trim().into(),
        body.clone(),
        info,
        event.audience.into(),
    ])
}

/// The host has already matched the normalized description label. Old
/// timelines can lack an audience column. Their private footer still applies.
pub fn description(timeline: bool, width: usize, withheld: bool) -> &'static str {
    match (timeline, width, withheld) {
        (true, 4.., false) => "body",
        (false, 2.., _) => "values",
        _ => "skip",
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn native_field_rows_keep_control_order_and_reject_incomplete_pairs() {
        let row = ["Action", "selected", "A", "unchecked", "", "text", "B"].map(String::from);
        assert_eq!(field_row(&row).unwrap(), ["Action", "A\nNon\nB"]);
        assert!(field_row(&row[..6]).is_none());
        assert!(field_row(&["A", "password", ""].map(String::from)).is_none());
    }

    #[test]
    fn native_timeline_rebuilds_all_six_columns() {
        let row = ["Hier", "PICTURE  Zoé", "Résolu", "En attente", "Motif"].map(String::from);
        let frame = frame("solution", "public", "0");
        assert_eq!(
            timeline_row(&row, &frame).unwrap(),
            [
                "Solution",
                "Hier",
                "Zoé",
                "Résolu",
                "En attente\nSolution refusée\nMotif",
                "Publique"
            ]
        );
        assert!(timeline_row(&row[..4], &frame).is_none());
    }

    fn frame(marks: &str, visibility: &str, flag: &str) -> Frame {
        serde_json::from_value(json!({
            "marks": marks.split_whitespace().collect::<Vec<_>>(),
            "locked": false, "refused": true,
            "visibility": visibility, "privateFlag": flag
        }))
        .unwrap()
    }

    #[test]
    fn retain_multiline_and_selected_slots_in_order() {
        use Control::*;
        assert_eq!(field(&[]), None);
        assert_eq!(
            field(&[
                Text, Selected, Selected, Checked, Unchecked, EmptyRadio, Radio, Rich
            ]),
            Some(vec![
                None,
                None,
                None,
                Some("Oui"),
                Some("Non"),
                Some("Oui"),
                None,
                None
            ])
        );
        assert!(serde_json::from_str::<Control>("\"password\"").is_err());
    }

    #[test]
    fn prefer_initial_description_and_never_promote_a_task() {
        for (marks, expected) in [
            ("solution task followup itilcontent", "Description initiale"),
            ("original-description", "Description initiale"),
            ("task followup", "Suivi"),
            ("solution task", "Tâche"),
            ("validation document", "Document"),
            ("validation", "Validation"),
            ("", "Événement"),
        ] {
            let event = frame(marks, "", "").decode();
            assert_eq!(event.kind, expected);
            assert_eq!(event.refusal, "");
            assert_eq!(event.audience, "");
        }
        assert_eq!(
            frame("solution", "", "").decode().refusal,
            "Solution refusée"
        );
    }

    #[test]
    fn grants_require_explicit_consistent_marks() {
        for (visibility, flag, expected) in [
            ("public", "1", "Privée"),
            ("internal", "false", "Privée"),
            ("privée", "?", "Privée"),
            ("?", "true", "Privée"),
            ("public", "?", "Ambiguë"),
            ("?", "0", "Ambiguë"),
            ("", "false", "Publique"),
            ("published", "", "Publique"),
            ("publique", "0", "Publique"),
            ("", "", ""),
        ] {
            let mut item = frame("solution", visibility, flag);
            assert_eq!(item.decode().audience, expected);
            item.locked = true;
            assert_eq!(item.decode().audience, "Privée");
            assert_eq!(item.decode().privacy, "Privé");
        }
    }

    #[test]
    fn private_and_incomplete_descriptions_have_no_source() {
        assert_eq!(description(true, 6, true), "skip");
        assert_eq!(description(true, 5, true), "skip");
        assert_eq!(description(true, 3, false), "skip");
        assert_eq!(description(true, 4, false), "body");
        assert_eq!(description(false, 1, false), "skip");
        assert_eq!(description(false, 2, false), "values");
    }
}
