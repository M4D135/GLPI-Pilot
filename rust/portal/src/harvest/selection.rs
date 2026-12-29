//! Build a worklist from an already verified inventory. The complete list
//! is always checked again, even when only one conversation was requested.
use super::{DRIFT, Result, Run, column};
use crate::conversations::date;
use glpi_pilot::{
    collection::{LibraryCollectionFieldFilter, LibraryCollectionScope},
    context::plain,
};
use std::{
    collections::{BTreeMap, HashSet},
    fmt::Write,
};
pub const PREVIEW: &str = "Titre ; début ; fin ; sujet similaire ; created ou updated ; numéros séparés par des virgules ; colonne ; valeurs séparées par des virgules. Champs facultatifs. Exemple • VPN;2025-01-01;2025-01-31";
const INVALID: &str = "Colonne absente, ambiguë ou non disponible dans cet inventaire.";
const EMPTY: &str = "Prévisualisez d’abord une sélection sur ce relevé.";
const STOP: &str = "avec alors dans depuis des les une pour par pas plus sur sous est sont aux du de la le un et en au ce ces se sa son ses ne ou que qui the and for with from this that not";
pub fn help(op: usize) -> &'static str {
    match op {
        56 => {
            "Vérifier deux fois la liste de titres sans ouvrir les conversations. Utilisez ensuite Sélection pour choisir les fiches."
        }
        57 => {
            "Nom exact de la colonne facultatif. Valeurs disponibles pour le statut, le lieu, le technicien et le groupe."
        }
        58 => PREVIEW,
        59 => "Décalage facultatif. Pages de 50 tickets de la dernière sélection.",
        60 => {
            "Lire les conversations de la dernière sélection confirmée puis revérifier tous les titres. Les fiches déjà lues restent en mémoire."
        }
        61 => "Bilan des titres, conversations, solutions visibles et réserves de la session.",
        62 => "Les 200 derniers événements de lecture de cette session.",
        63 => "Voir les fiches restant à lire dans la sélection.",
        _ => "Sélection de la collecte.",
    }
}
fn normalize(s: &str) -> String {
    plain(s)
        .split(|c: char| !c.is_alphanumeric())
        .filter(|w| !w.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
}
fn significant(s: &str) -> HashSet<String> {
    normalize(s)
        .split_whitespace()
        .filter(|w| w.encode_utf16().count() > 2 && !STOP.split_whitespace().any(|stop| &stop == w))
        .map(String::from)
        .collect()
}
fn parse(input: &str) -> Result<LibraryCollectionScope> {
    let p: Vec<_> = input.split(';').map(str::trim).collect();
    if p.len() > 8 {
        return Err(PREVIEW);
    }
    let part = |i: usize| p.get(i).copied().unwrap_or("");
    let list = |s: &str| s.split(',').map(|x| x.trim().to_owned()).collect();
    let mut scope = LibraryCollectionScope {
        enabled: true,
        text: part(0).into(),
        from_date: part(1).into(),
        to_date: part(2).into(),
        similar_subject: part(3).into(),
        date_role: if part(4).is_empty() {
            "created"
        } else {
            part(4)
        }
        .into(),
        ..Default::default()
    };
    if !part(5).is_empty() {
        scope.ticket_ids = list(part(5));
    }
    if !part(6).is_empty() || !part(7).is_empty() {
        scope.fields.push(LibraryCollectionFieldFilter {
            column: part(6).into(),
            values: list(part(7)),
        });
    }
    scope.validate()?;
    if !scope.text.is_empty() && normalize(&scope.text).is_empty() {
        return Err(PREVIEW);
    }
    Ok(scope)
}
#[derive(Clone, Copy)]
enum Field {
    Status,
    Site,
    Tech,
    Group,
}
impl Field {
    fn bind(run: &Run, header: &str) -> Result<Self> {
        let Some(i) = run.columns.iter().position(|c| c == header) else {
            return Err(INVALID);
        };
        let name = header.trim().to_lowercase();
        let (field, names): (Self, &[&str]) = match name.as_str() {
            "statut" | "état" | "status" => (Self::Status, &["statut", "état", "status"]),
            "site" | "lieu" | "lieux" | "location" => {
                (Self::Site, &["site", "lieu", "lieux", "location"])
            }
            "technicien"
            | "attribué à - technicien"
            | "technician"
            | "assigned to - technician" => (
                Self::Tech,
                &[
                    "technicien",
                    "attribué à - technicien",
                    "technician",
                    "assigned to - technician",
                ],
            ),
            "attribué à - groupe"
            | "attribué à - groupe de techniciens"
            | "groupe de techniciens"
            | "assigned to - technician group"
            | "technician group" => (
                Self::Group,
                &[
                    "attribué à - groupe",
                    "attribué à - groupe de techniciens",
                    "groupe de techniciens",
                    "assigned to - technician group",
                    "technician group",
                ],
            ),
            _ => return Err(INVALID),
        };
        if column(&run.columns, names) != Ok(Some(i)) {
            return Err(INVALID);
        }
        Ok(field)
    }
    fn values(self, r: &Run, i: usize) -> impl Iterator<Item = &str> {
        let v = match self {
            Self::Status => &r.entries[i].status,
            Self::Site => &r.locations[i],
            Self::Tech => &r.owners[i][0],
            Self::Group => &r.owners[i][1],
        };
        v.split(move |c| matches!(self, Self::Tech | Self::Group) && matches!(c, ';' | '\n'))
            .map(str::trim)
            .filter(|s| !s.is_empty())
    }
}
pub struct Plan {
    rows: Vec<usize>,
    unknown: usize,
    criteria: String,
}
impl Run {
    pub(super) fn event(&mut self, s: String) {
        if self.events.len() == 200 {
            self.events.pop_front();
        }
        self.events.push_back(s)
    }
    pub fn events(&self) -> String {
        self.events.iter().cloned().collect::<Vec<_>>().join("\r\n")
    }
    pub fn catalog(&self, input: &str) -> Result<String> {
        if !self.done {
            return Err(DRIFT);
        }
        if input.is_empty() {
            let headers = self
                .columns
                .iter()
                .filter(|h| Field::bind(self, h).is_ok())
                .cloned()
                .collect::<Vec<_>>();
            return Ok(format!(
                "{} titres • filtres disponibles • {}",
                self.entries.len(),
                headers.join(", ")
            ));
        }
        let field = Field::bind(self, input)?;
        let mut values = BTreeMap::new();
        for i in 0..self.entries.len() {
            let mut seen = HashSet::new();
            for label in field.values(self, i) {
                let key = label.to_lowercase();
                if seen.insert(key.clone()) {
                    values.entry(key).or_insert((label, 0usize)).1 += 1
                }
            }
        }
        let mut out = format!(
            "{} valeurs distinctes • 200 premières au maximum",
            values.len()
        );
        for (_, (label, count)) in values.into_iter().take(200) {
            let _ = write!(out, "\r\n{label} • {count}");
        }
        Ok(out)
    }
    pub fn plan(&self, input: &str) -> Result<Plan> {
        if !self.done || self.total != Some(self.entries.len()) {
            return Err(DRIFT);
        }
        let s = parse(input)?;
        let ids = s
            .ticket_ids
            .iter()
            .map(|id| id.parse::<u64>().map_err(|_| PREVIEW))
            .collect::<Result<HashSet<_>>>()?;
        let words = normalize(&s.text);
        let similar = significant(&s.similar_subject);
        if !s.similar_subject.is_empty() && similar.is_empty() {
            return Err(PREVIEW);
        }
        let required = similar.len().min(2).max((similar.len() * 3).div_ceil(5));
        let dates = !s.from_date.is_empty() || !s.to_date.is_empty();
        if dates {
            let aliases: &[&str] = match s.date_role.as_str() {
                "created" => &[
                    "date d'ouverture",
                    "date d’ouverture",
                    "date de création",
                    "opening date",
                    "created",
                ],
                "updated" => &[
                    "dernière modification",
                    "date de modification",
                    "last update",
                    "dernière mise à jour",
                ],
                _ => return Err(INVALID),
            };
            column(&self.columns, aliases)
                .map_err(|_| INVALID)?
                .ok_or(INVALID)?;
        }
        let mut fields = Vec::new();
        for f in &s.fields {
            fields.push((
                Field::bind(self, &f.column)?,
                f.values
                    .iter()
                    .map(|v| v.to_lowercase())
                    .collect::<HashSet<_>>(),
            ));
        }
        let mut rows = Vec::new();
        let mut unknown = 0;
        for (i, e) in self.entries.iter().enumerate() {
            if !ids.is_empty() && !ids.contains(&e.id)
                || fields.iter().any(|(f, values)| {
                    !f.values(self, i)
                        .any(|v| values.contains(&v.to_lowercase()))
                })
            {
                continue;
            }
            if !words.is_empty() {
                let title = normalize(&e.title);
                if !words.split_whitespace().all(|w| title.contains(w)) {
                    continue;
                }
            }
            if required > 0 && significant(&e.title).intersection(&similar).count() < required {
                continue;
            }
            if dates {
                let Some(day) = date(if s.date_role == "created" {
                    &e.opened
                } else {
                    &self.modified[i]
                }) else {
                    unknown += 1;
                    continue;
                };
                let d = day.to_string();
                if d < s.from_date || !s.to_date.is_empty() && d > s.to_date {
                    continue;
                }
            }
            rows.push(i);
        }
        Ok(Plan {
            rows,
            unknown,
            criteria: input.into(),
        })
    }
    pub fn preview(&self, p: &Plan, start: usize, remaining: bool) -> String {
        let pending = p.rows.iter().filter(|&&i| !self.received[i]).count();
        let mut out = format!(
            "{} sélectionnés sur {} • {pending} à lire • {} dates inconnues\r\nFiltres • {}",
            p.rows.len(),
            self.entries.len(),
            p.unknown,
            p.criteria
        );
        for &i in p
            .rows
            .iter()
            .filter(|&&i| !remaining || !self.received[i])
            .skip(start)
            .take(50)
        {
            let e = &self.entries[i];
            let _ = write!(
                out,
                "\r\n#{} • {} • {}",
                e.id,
                if self.received[i] { "lue" } else { "à lire" },
                e.title
            );
        }
        out
    }
    #[cfg(windows)]
    pub(crate) fn unread(
        &self,
        ids: impl Iterator<Item = u64>,
    ) -> Result<impl Iterator<Item = u64>> {
        if !self.done || !self.titles_only {
            return Err("Lancez une collecte des titres seuls avant la lecture ciblée.");
        }
        let source: std::collections::BTreeMap<_, _> = self
            .entries
            .iter()
            .zip(&self.received)
            .map(|(e, read)| (e.id, *read))
            .collect();
        let mut available = Vec::new();
        for id in ids {
            if !*source.get(&id).ok_or(
                "La file contient un ticket absent du relevé. Retirez-le ou changez de sélection.",
            )? {
                available.push(id)
            }
        }
        Ok(available.into_iter())
    }
    #[cfg(windows)]
    pub fn targeted(&self, ids: &[u64]) -> Result<Plan> {
        let rows = ids
            .iter()
            .map(|&id| self.entries.iter().position(|e| e.id == id).ok_or(EMPTY))
            .collect::<Result<Vec<_>>>()?;
        let p = Plan {
            rows,
            unknown: 0,
            criteria: "File de lecture ciblée".into(),
        };
        self.confirm_plan(Some(&p))?;
        Ok(p)
    }
    pub fn confirm_plan(&self, p: Option<&Plan>) -> Result<String> {
        let p = p.ok_or(EMPTY)?;
        let count = p.rows.iter().filter(|&&i| !self.received[i]).count();
        if !self.done || count == 0 || !self.titles_only {
            return Err("Aucune fiche restante à lire pour cette sélection.");
        }
        Ok(format!(
            "Ouvrir les conversations de {count} tickets puis revérifier la liste entière ?\nFiltres • {}",
            p.criteria
        ))
    }
    pub fn start_plan(&mut self, p: Option<&Plan>) -> Result<()> {
        self.confirm_plan(p)?;
        let p = p.ok_or(EMPTY)?;
        self.targets = p
            .rows
            .iter()
            .copied()
            .filter(|&i| !self.received[i])
            .collect();
        self.event(format!("Début de lecture • {} fiches", self.targets.len()));
        self.cursor = 0;
        self.position = 0;
        self.done = false;
        self.verifying = false;
        Ok(())
    }
    pub fn reception(&self) -> String {
        let solutions = self.entries.iter().filter(|e| e.has_solution()).count();
        format!(
            "{}\r\n{} fiches avec solution visible. Une solution visible ne garantit pas sa validation.",
            self.status(),
            solutions
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    fn fixture() -> (Value, Run, Vec<String>, Vec<Vec<String>>) {
        let data: Value = serde_json::from_str(include_str!("../../../parity/index.json")).unwrap();
        let columns: Vec<String> =
            serde_json::from_value(data["inventory"]["Headers"].clone()).unwrap();
        let rows: Vec<Vec<String>> =
            serde_json::from_value(data["inventory"]["Rows"].clone()).unwrap();
        let mut r = Run::default();
        r.titles_only();
        r.page(&columns, &rows, Some(4), false).unwrap();
        assert_eq!(r.step(), super::super::Step::Index(0));
        assert!(r.plan("vpn").is_err());
        r.page(&columns, &rows, Some(4), false).unwrap();
        (data, r, columns, rows)
    }
    #[test]
    fn collection_summary_and_event_window_preserve_the_selection() {
        let (_, mut run, _, _) = fixture();
        assert_eq!(run.entries().len(), 4);
        assert!(run.match_fields(0).is_ok());
        assert!(run.match_fields(run.entries().len()).is_err());
        assert!(run.reception().contains("0 fiches avec solution visible"));
        assert!(help(62).contains("200"));
        for i in 0..201 {
            run.event(i.to_string());
        }
        let log = run.events();
        assert_eq!(log.lines().count(), 200);
        assert_eq!(log.lines().next(), Some("1"));
        assert_eq!(log.lines().next_back(), Some("200"));
    }
    #[test]
    fn reference_631_collection_selection() {
        let (data, r, _, _) = fixture();
        for row in data["selections"].as_array().unwrap() {
            let p = r.plan(row["input"].as_str().unwrap());
            assert_eq!(p.is_ok(), row["ok"], "{row}");
            if let Ok(p) = p {
                assert_eq!(p.unknown, row["unknown"]);
                let ids = p
                    .rows
                    .iter()
                    .map(|&i| r.entries[i].id.to_string())
                    .collect::<Vec<_>>();
                assert_eq!(json!(ids), row["ids"], "{row}");
            }
        }
        assert!(
            r.catalog("Attribué à - Groupe")
                .unwrap()
                .contains("Infra • 2")
        );
        assert!(r.catalog("Privé").is_err());
    }
    #[test]
    fn targeted_reads_skip_completed_rows_and_recheck_untouched_rows() {
        use super::super::Step;
        let (_, mut r, columns, mut rows) = fixture();
        let plan = r.plan(";;;;;102,104").unwrap();
        r.start_plan(Some(&plan)).unwrap();
        assert_eq!(r.step(), Step::Ticket(102));
        r.detail(102, &[], false).unwrap();
        assert_eq!(r.step(), Step::Ticket(104));
        r.detail(104, &[], false).unwrap();
        assert_eq!(r.step(), Step::Index(0));
        r.page(&columns, &rows, Some(4), false).unwrap();
        assert!(r.start_plan(Some(&plan)).is_err());
        assert!(r.preview(&plan, 0, true).contains("0 à lire"));
        let plan = r.plan("vpn").unwrap();
        r.start_plan(Some(&plan)).unwrap();
        assert_eq!(r.step(), Step::Ticket(101));
        r.detail(101, &[], false).unwrap();
        rows[2][1] = "Titre modifié".into();
        assert!(r.page(&columns, &rows, Some(4), false).is_err());
    }
}
