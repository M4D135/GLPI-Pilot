use super::*;
use chrono::{NaiveDateTime, TimeZone};
use std::cmp::Reverse;
type Stamp = DateTime<FixedOffset>;

pub(super) fn modified(raw: &str, zone: &str, order: &str) -> Option<(Stamp, i64)> {
    let raw = raw.trim();
    if raw.len() > 80 {
        return None;
    }
    let precise = raw.as_bytes().get(16) == Some(&b':');
    let seconds = if precise { 1 } else { 60 };
    if raw.as_bytes().get(10) == Some(&b'T') && !raw.contains('.') {
        let input = raw.strip_suffix('Z').map(|s| format!("{s}+00:00"));
        let iso = input.as_deref().unwrap_or(raw);
        let format = if precise {
            "%Y-%m-%dT%H:%M:%S%:z"
        } else {
            "%Y-%m-%dT%H:%M%:z"
        };
        if let Ok(date) = Stamp::parse_from_str(iso, format)
            && date.format(format).to_string() == iso
        {
            return Some((date, seconds));
        }
    }
    let tz = match zone {
        "Romance Standard Time" => chrono_tz::Europe::Paris,
        "W. Europe Standard Time" => chrono_tz::Europe::Berlin,
        _ => zone.parse().ok()?,
    };
    let raw = raw.replace('T', " ");
    let parse = |format: &str| {
        let full = format.to_owned() + if precise { " %H:%M:%S" } else { " %H:%M" };
        NaiveDateTime::parse_from_str(&raw, &full)
            .ok()
            .filter(|v| v.format(&full).to_string() == raw)
    };
    let mut date = parse("%Y-%m-%d");
    for (preference, templates) in [
        ("dmy", ["%d/%m/%Y", "%d-%m-%Y"]),
        ("mdy", ["%m/%d/%Y", "%m-%d-%Y"]),
    ] {
        if (order == preference || order.is_empty())
            && let Some(d) = templates.into_iter().find_map(parse)
        {
            if date.is_some_and(|v| v != d) {
                return None;
            }
            date = Some(d);
        }
    }
    Some((
        tz.from_local_datetime(&date?).single()?.fixed_offset(),
        seconds,
    ))
}
#[derive(Default)]
struct Coverage {
    total: usize,
    complete: usize,
    missing: usize,
    partial: usize,
    changed: usize,
    unconfirmed: usize,
}
impl Coverage {
    fn add(&mut self, state: &str) {
        self.total += 1;
        match state {
            "complete" => self.complete += 1,
            "missing" => self.missing += 1,
            "partial" => self.partial += 1,
            "changed" => self.changed += 1,
            _ => self.unconfirmed += 1,
        }
    }
    fn score(&self) -> usize {
        (1000.0 * self.complete as f64 / self.total.max(1) as f64).round_ties_even() as usize
    }
    fn view(&self) -> Value {
        let percent = if self.total == 0 {
            Value::Null
        } else if self.score().is_multiple_of(10) {
            json!(self.score() / 10)
        } else {
            json!(self.score() as f64 / 10.0)
        };
        json!({"selected":self.total,"complete":self.complete,"missing":self.missing,"partial":self.partial,
            "changed":self.changed,"unconfirmed":self.unconfirmed,"toRead":self.total-self.complete,"percent":percent})
    }
}
pub(super) struct Group {
    dimension: &'static str,
    label: String,
    coverage: Coverage,
    pub ids: Vec<String>,
    excluded: usize,
    reasons: std::collections::BTreeMap<String, usize>,
}
impl Group {
    pub fn view(&self) -> Value {
        json!({"dimension":self.dimension,"label":self.label,"coverage":self.coverage.view(),"excluded":self.excluded,
            "reasons":self.reasons,"count":self.ids.len()})
    }
}
fn priority(value: &str) -> i32 {
    match norm(value).as_str() {
        "1" | "tres basse" | "very low" => 1,
        "2" | "basse" | "low" => 2,
        "3" | "moyenne" | "medium" => 3,
        "4" | "haute" | "high" => 4,
        "5" | "tres haute" | "very high" => 5,
        "6" | "majeure" | "major" => 6,
        _ => 0,
    }
}
pub(super) fn prepare(
    input: &inventory::Input<'_>,
    selected: &mut [(String, usize)],
    result: &mut Value,
) -> Local<Vec<Group>> {
    let mut coverage = Coverage::default();
    let mut groups = Vec::<Group>::new();
    let mut indexes = HashMap::new();
    let mut ranking = HashMap::new();
    let mut reliable = 0;
    let mut short = 0;
    for (id, i) in selected.iter() {
        let text = |role: &str| input.cell(*i, role);
        let raw = text("updated");
        let stamp = modified(raw, input.ctx.zone, input.ctx.order);
        reliable += usize::from(stamp.is_some());
        let local = (input.ctx.lookup)(id)?;
        let (state, read) = local.as_ref().map_or(("missing", None), |doc| {
            doc.collection_status(raw, stamp, input.ctx.work.now)
        });
        coverage.add(state);
        let status = crate::signals::status(text("status"));
        let date = stamp.map(|v| v.0);
        let recent =
            date.is_some_and(|t| t <= input.at && input.at - t <= chrono::Duration::days(7));
        let base = match state {
            "complete" => -30,
            "changed" => 6,
            "partial" | "missing" => 3,
            _ => 1,
        };
        let previous = input.ctx.deferred.and_then(|deferred| deferred.get(id));
        let weight = base
            + priority(text("priority"))
            + match (recent, status) {
                (false, _) => 0,
                (true, 5 | 6) => 6,
                _ => 2,
            }
            + previous.map_or(0, |d| d.passes.min(12) as i32);
        ranking.insert(id.clone(), (Reverse(weight), read, Reverse(date)));
        let mut group = |dimension: &'static str, label: &str, always: bool| {
            let index = *indexes
                .entry((dimension, label.to_owned()))
                .or_insert_with(|| {
                    let index = groups.len();
                    groups.push(Group {
                        dimension,
                        label: label.chars().take(240).collect(),
                        coverage: Coverage::default(),
                        ids: vec![],
                        excluded: 0,
                        reasons: std::collections::BTreeMap::new(),
                    });
                    index
                });
            groups[index].coverage.add(state);
            if !always && state == "complete" {
                return;
            }
            if let Some(previous) = previous {
                *groups[index]
                    .reasons
                    .entry(crate::library::capture::report_message(&previous.reason).to_owned())
                    .or_insert(0) += 1;
            }
            if previous.is_some_and(|d| d.excluded) {
                groups[index].excluded += 1
            } else {
                groups[index].ids.push(id.clone())
            }
        };
        let mut names = HashSet::new();
        for team in input.file.mapping.names("group", text("group")) {
            if names.insert(team.to_uppercase()) {
                group("Équipe", &team, false)
            }
        }
        if names.is_empty() {
            group("Équipe", "Non renseignée", false)
        }
        group(
            "Statut",
            [
                "Non classé",
                "Nouveau",
                "En cours — attribué",
                "En cours — planifié",
                "En attente",
                "Résolu",
                "Clos",
            ][status as usize],
            false,
        );
        let age = input
            .file
            .mapping
            .date_at(text("created"), *input.at.offset())
            .map_or(-1, |t| (input.at.date_naive() - t.date()).num_days());
        group(
            "Ancienneté",
            match age {
                ..0 => "Date à vérifier",
                0..8 => "0 à 7 jours",
                8..31 => "8 à 30 jours",
                31..91 => "31 à 90 jours",
                _ => "Plus de 90 jours",
            },
            false,
        );
        let description = text("description").trim_end();
        let excerpt = norm(description);
        let shorter = if let Some(doc) = local.as_ref().filter(|_| !excerpt.is_empty()) {
            let full = norm(doc.collection_description());
            full.len() > excerpt.len() && full.starts_with(&excerpt)
        } else {
            false
        };
        let suspect = if shorter {
            "Extrait plus court que le texte de la fiche en bibliothèque"
        } else if ["…", "...", "[…]", "[...]"]
            .iter()
            .any(|tail| description.ends_with(tail))
        {
            "Points de suspension en fin de texte"
        } else if matches!(
            description.encode_utf16().count(),
            100 | 150 | 200 | 250 | 255 | 256 | 500 | 512 | 1000 | 1024 | 2000 | 2048 | 4000 | 4096
        ) {
            "Longueur compatible avec un plafond d’export, à vérifier"
        } else {
            ""
        };
        if !suspect.is_empty() {
            short += 1;
            group("Description", suspect, true);
        }
    }
    selected.sort_by_key(|(id, _)| ranking[id]);
    groups.sort_by_cached_key(|g| {
        (
            g.dimension == "Équipe",
            g.coverage.score(),
            Reverse(g.coverage.total - g.coverage.complete),
            norm(&g.label),
        )
    });
    result["preflight"] = input.ctx.preflight(selected.len(), reliable);
    result["descriptionAvailable"] = json!(input.cols.contains_key("description"));
    result["shortDescriptions"] = json!(short);
    result["coverage"] = coverage.view();
    Ok(groups)
}

#[test]
fn modification_requires_a_single_instant_and_preserves_input_precision() {
    let paris = |s: &str| modified(s, "Romance Standard Time", "");
    assert!(paris("2026-03-29 02:15:00").is_none());
    assert!(paris("2026-10-25 02:15:00").is_none());
    assert!(paris("05/04/2026 10:12").is_none());
    assert_eq!(
        modified("05/04/2026 10:12", "Europe/Paris", "dmy")
            .unwrap()
            .1,
        60
    );
    assert_eq!(paris("2026-10-25T02:15:00+02:00").unwrap().1, 1);
    assert_eq!(
        paris("2026-10-25T02:15:00+02:00"),
        paris("2026-10-25T00:15:00Z")
    );
}
