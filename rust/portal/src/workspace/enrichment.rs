//! Persistent explicit queue for targeted ticket reads. Store only identifiers
//! and typed outcomes. Never store DOM text, untrusted links or response errors.
use super::{Store, decode, require, sealed};
use crate::{
    harvest::Run,
    team::{self, INVALID, IO, Result},
};
use glpi_pilot::{context::plain, permissions::Role, ticket::treatment::Section};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};
use std::fmt::Write;
const LIMIT: &str = "La limite globale doit être comprise entre 1 et 100 fiches.";
const STALE: &str = "Cette file a changé. Relisez-la avant de poursuivre.";
const UNKNOWN: &str = "Référence absente de la file.";
const SELECTION: &str = "Sélectionnez de 1 à 1 000 numéros présents dans la collecte de titres.";
pub const ITEMS: &[&str] = &[
    "Lecture ciblée • préparer la file",
    "Lecture ciblée • voir la file",
    "Lecture ciblée • modifier la file",
    "Lecture ciblée • lire le prochain lot",
    "Lecture ciblée • conserver un dossier",
];
pub fn hint(op: usize) -> &'static str {
    match op {
        120 => {
            "Après la collecte des titres seuls, saisir le libellé, la limite par lot et les numéros GLPI. Exemple • Assistance;20;42,75"
        }
        121 => {
            "État local et dernière lecture de chaque ticket. Décalage facultatif, par pages de 50."
        }
        122 => {
            "Numéro de révision, commande et valeur. Exemples • 1;priorité;75 ou 1;retirer;42 ou 1;limite;5 ou 1;nom;Urgent ou 1;réinitialiser"
        }
        123 => {
            "Saisir la révision pour lire le prochain lot sur la liste contrôlée. Les fiches déjà lues pendant cette collecte sont exclues, même si elles restent à lire dans la file."
        }
        _ => {
            "Saisir le numéro de ticket de la file pour conserver la référence dans les dossiers privés."
        }
    }
}
fn valid_label(label: &str) -> bool {
    !label.trim().is_empty()
        && label.encode_utf16().count() <= 1000
        && !label.chars().any(char::is_control)
}
fn limit(n: usize) -> Result<usize> {
    if (1..=100).contains(&n) {
        Ok(n)
    } else {
        Err(LIMIT)
    }
}
fn plan(input: impl Iterator<Item = u64>, n: usize, priority: u64) -> Result<Vec<u64>> {
    limit(n)?;
    let mut seen = BTreeSet::new();
    let mut ids: Vec<u64> = input.take(1000).filter(|id| seen.insert(*id)).collect();
    if seen.contains(&0) {
        return Err(SELECTION);
    }
    ids.sort_by_key(|&id| id != priority);
    ids.truncate(n);
    Ok(ids)
}
#[derive(Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Outcome {
    state: String,
    observed: String,
    sections: usize,
    time: String,
}
impl Outcome {
    fn absent(failed: bool) -> Self {
        Self {
            state: if failed { "Échec" } else { "Non lu" }.into(),
            observed: "Inconnu".into(),
            sections: 0,
            time: String::new(),
        }
    }
    fn read(sections: &[Section], limited: bool) -> Self {
        if limited {
            return Self::absent(true);
        }
        let values: BTreeSet<_> = sections
            .iter()
            .filter(|s| s.kind == "fields")
            .flat_map(|s| s.rows.iter())
            .filter(|row| {
                row.len() >= 2
                    && matches!(plain(&row[0]).trim(), "statut" | "status" | "etat")
                    && !row[1].is_empty()
            })
            .map(|r| r[1].as_str())
            .collect();
        let observed = match values.len() {
            0 => "Non collecté",
            1 => values.first().copied().unwrap_or_default(),
            _ => "Champs contradictoires ; vérifier GLPI",
        };
        if !valid_label(observed) {
            return Self::absent(true);
        }
        Self {
            state: "Lu".into(),
            observed: observed.into(),
            sections: sections.len(),
            time: chrono::DateTime::<chrono::Utc>::from(std::time::SystemTime::now()).to_rfc3339(),
        }
    }
}
#[derive(Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
pub struct Queue {
    key: String,
    revision: u64,
    label: String,
    limit: usize,
    ids: Vec<u64>,
    results: BTreeMap<u64, Outcome>,
}
impl Queue {
    fn new(key: &str) -> Self {
        Self {
            key: key.into(),
            revision: 0,
            label: "Lecture ciblée de tickets".into(),
            limit: 20,
            ids: vec![],
            results: BTreeMap::new(),
        }
    }
    fn validate(&self, key: &str) -> Result<()> {
        limit(self.limit)?;
        let unique: BTreeSet<_> = self.ids.iter().copied().collect();
        if self.key != key
            || !valid_label(&self.label)
            || self.ids.len() > 1000
            || unique.len() != self.ids.len()
            || unique.contains(&0)
            || self.results.iter().any(|(id, r)| {
                !unique.contains(id)
                    || !matches!(r.state.as_str(), "Lu" | "Échec" | "Non lu")
                    || !valid_label(&r.observed)
            })
        {
            return Err(INVALID);
        }
        Ok(())
    }
    pub fn prepare(&self, raw: &str, run: &Run) -> Result<Self> {
        let mut parts = raw.splitn(3, ';').map(str::trim);
        let label = parts.next().filter(|s| valid_label(s)).ok_or(hint(120))?;
        let n = limit(parts.next().and_then(|v| v.parse().ok()).ok_or(LIMIT)?)?;
        let mut ids = Vec::new();
        let mut seen = BTreeSet::new();
        let known: BTreeSet<_> = run.entries().iter().map(|e| e.id).collect();
        for (i, s) in parts.next().ok_or(hint(120))?.split(',').enumerate() {
            let id = parse(s)?;
            if i >= 1000 || !known.contains(&id) {
                return Err(SELECTION);
            }
            if seen.insert(id) {
                ids.push(id)
            }
        }
        Ok(Self {
            ids,
            limit: n,
            label: label.into(),
            revision: self.revision,
            ..Self::new(&self.key)
        })
    }
    pub fn member(&self, s: &str) -> Result<u64> {
        let id = parse(s)?;
        self.ids.contains(&id).then_some(id).ok_or(UNKNOWN)
    }
    fn revision(&self, s: &str) -> Result<()> {
        if self.revision == 0 || s.parse::<u64>().ok() != Some(self.revision) {
            return Err(STALE);
        }
        Ok(())
    }
    pub fn edit(&self, raw: &str) -> Result<Self> {
        let mut p = raw.splitn(3, ';').map(str::trim);
        self.revision(p.next().ok_or(STALE)?)?;
        let (cmd, arg) = (p.next().unwrap_or(""), p.next().unwrap_or(""));
        let mut next = self.clone();
        match cmd {
            "nom" if valid_label(arg) => next.label = arg.into(),
            "limite" => next.limit = limit(arg.parse().map_err(|_| LIMIT)?)?,
            "priorité" => {
                let id = self.member(arg)?;
                next.ids.sort_by_key(|&v| v != id)
            }
            "retirer" => {
                let id = self.member(arg)?;
                next.ids.retain(|&v| v != id);
                next.results.remove(&id);
            }
            "réinitialiser" if arg.is_empty() => next.results.clear(),
            _ => return Err(hint(122)),
        }
        Ok(next)
    }
    pub fn start(&self, revision: &str, run: &Run) -> Result<Batch> {
        self.revision(revision)?;
        let eligible = self
            .ids
            .iter()
            .copied()
            .filter(|id| self.results.get(id).is_none_or(|o| o.state != "Lu"));
        let ids = plan(run.unread(eligible)?, self.limit, 0)?;
        if ids.is_empty() {
            return Err("Aucune fiche restante pour cette collecte.");
        }
        Ok(Batch {
            before: self.clone(),
            ids,
            results: BTreeMap::new(),
        })
    }
    pub fn report(&self, offset: usize) -> Result<String> {
        if offset > self.ids.len() {
            return Err(hint(121));
        }
        let read = self.results.values().filter(|o| o.state == "Lu").count();
        let mut s = format!(
            "{} • révision {} • limite {} • {read}/{} lus",
            self.label,
            self.revision,
            self.limit,
            self.ids.len()
        );
        for (i, id) in self.ids.iter().enumerate().skip(offset).take(50) {
            let _ = write!(s, "\r\n{} • #{id}", i + 1);
            if let Some(o) = self.results.get(id) {
                let _ = write!(
                    s,
                    " • {} • {} • {} rubriques • {}",
                    o.state, o.observed, o.sections, o.time
                );
            } else {
                s.push_str(" • À lire dans la file")
            }
        }
        if offset + 50 < self.ids.len() {
            let _ = write!(s, "\r\nSuite • {}", offset + 50);
        }
        Ok(s)
    }
}
fn parse(s: &str) -> Result<u64> {
    let s = s.trim();
    if s.starts_with('0') || !s.bytes().all(|c| c.is_ascii_digit()) {
        return Err(SELECTION);
    }
    s.parse().map_err(|_| SELECTION)
}
pub struct Batch {
    before: Queue,
    pub ids: Vec<u64>,
    results: BTreeMap<u64, Outcome>,
}
impl Batch {
    pub fn observe(&mut self, id: u64, sections: &[Section], limited: bool) -> Result<()> {
        if self.ids.get(self.results.len()) != Some(&id) {
            return Err(STALE);
        }
        self.results.insert(id, Outcome::read(sections, limited));
        Ok(())
    }
    pub fn finish(
        self,
        store: &Store,
        role: Role,
        key: &str,
        check: impl FnOnce() -> Result<()>,
    ) -> Result<String> {
        if self.results.len() != self.ids.len() || key != self.before.key {
            return Err(STALE);
        }
        let mut next = self.before.clone();
        next.results.extend(self.results);
        store
            .save_enrichment(role, &self.before, next, check)?
            .report(0)
    }
}
impl Store {
    pub fn enrichment(&self, role: Role, key: &str) -> Result<Queue> {
        require(role, false)?;
        if key.len() != 64 || !key.bytes().all(|c| c.is_ascii_hexdigit()) {
            return Err(INVALID);
        }
        let path = self.root.join(format!("enrich-{key}.v1"));
        let q = if path.try_exists().map_err(|_| IO)? {
            decode(&path)?
        } else {
            Queue::new(key)
        };
        q.validate(key)?;
        Ok(q)
    }
    pub fn save_enrichment(
        &self,
        role: Role,
        before: &Queue,
        mut next: Queue,
        check: impl FnOnce() -> Result<()>,
    ) -> Result<Queue> {
        if self.enrichment(role, &before.key)? != *before || before.revision != next.revision {
            return Err(STALE);
        }
        next.validate(&before.key)?;
        next.revision = next.revision.checked_add(1).ok_or(INVALID)?;
        let path = self.root.join(format!("enrich-{}.v1", before.key));
        let bytes = sealed(&next)?;
        if bytes.len() > 4 * 1024 * 1024 {
            return Err(INVALID);
        }
        team::write_checked(&path, &bytes, before.revision != 0, check)?;
        Ok(next)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    #[test]
    fn enrichment_plans_and_observed_status_match_reference() {
        let data: Value =
            serde_json::from_str(include_str!("../../../parity/enrichment.json")).unwrap();
        for p in data["plans"].as_array().unwrap() {
            let actual = plan(
                [42, 7, 42, 11, 23, 17].into_iter(),
                p["limit"].as_u64().unwrap() as usize,
                p["priority"].as_u64().unwrap(),
            );
            assert_eq!(p["error"], actual.as_ref().err().copied().unwrap_or(""));
            assert_eq!(
                p["ids"],
                json!(
                    actual
                        .unwrap_or_default()
                        .into_iter()
                        .map(|id| id.to_string())
                        .collect::<Vec<_>>()
                )
            );
        }
        let fields = |rows: &[(&str, &str)]| Section {
            name: "Fiche".into(),
            kind: "fields".into(),
            headers: vec![],
            rows: rows
                .iter()
                .map(|(a, b)| vec![a.to_string(), b.to_string()])
                .collect(),
        };
        let results = [
            Outcome::read(
                &[fields(&[("État", "Nouveau"), ("Status", "Nouveau")])],
                false,
            ),
            Outcome::read(
                &[fields(&[("Statut", "En cours"), ("Status", "Clos")])],
                false,
            ),
            Outcome::read(&[fields(&[("Service", "Réseau")])], false),
        ];
        for (c, o) in data["reads"].as_array().unwrap().iter().zip(&results) {
            assert_eq!(c["State"], o.state);
            assert_eq!(c["ObservedStatus"], o.observed);
            assert_eq!(c["Sections"], o.sections as u64);
        }
        assert_eq!(data["cancelled"][0]["State"], Outcome::absent(false).state);
        assert_eq!(
            plan(1..=1001, 100, 1001).unwrap(),
            (1..=100).collect::<Vec<_>>()
        );
    }
    #[test]
    fn enrichment_edit_is_stable_and_excludes_completed_reads() {
        let mut run = Run::default();
        run.titles_only();
        let columns = ["ID".to_string(), "Titre".to_string()];
        let rows: Vec<Vec<String>> = (1..=3)
            .map(|id| vec![id.to_string(), format!("Poste {id}")])
            .collect();
        for _ in 0..2 {
            run.page(&columns, &rows, Some(3), false).unwrap();
        }
        let mut q = Queue::new("one").prepare("File;2;3,1,3,2", &run).unwrap();
        q.revision = 1;
        assert_eq!(q.ids, [3, 1, 2]);
        assert!(q.prepare("Nom;1;4", &run).is_err());
        assert!(q.prepare("Nom;2;01", &run).is_err());
        assert!(q.edit("0;nom;Autre").is_err());
        assert!(q.edit("1;limite;101").is_err());
        assert!(q.edit("1;retirer;4").is_err());
        let mut changed = q.edit("1;priorité;2").unwrap();
        assert_eq!(changed.ids, [2, 3, 1]);
        changed.results.insert(3, Outcome::read(&[], false));
        let mut batch = changed.start("1", &run).unwrap();
        assert_eq!(batch.ids, [2, 1]);
        assert!(batch.observe(1, &[], false).is_err());
        batch.observe(2, &[], true).unwrap();
        assert_eq!(batch.results[&2].state, "Échec");
        assert!(changed.edit("1;retirer;3").unwrap().results.is_empty());
        assert!(changed.edit("1;réinitialiser").unwrap().results.is_empty());
        assert!(changed.validate("two").is_err());
    }
}
