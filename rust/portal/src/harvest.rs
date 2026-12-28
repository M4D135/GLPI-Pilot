//! Two identical ID-ordered passes surround the conversation reads.
//! URLs and offsets are created locally. No page-supplied link is followed.
use crate::conversations::{Entry, Query};
#[cfg(windows)]
pub mod dispatch;
pub mod records;
pub mod selection;
#[cfg(windows)]
pub mod tours;
const CATEGORY: &[&str] = &["catégorie", "catégorie itil", "category", "itil category"];
use glpi_pilot::{connector, ticket::treatment::Section};
type Result<T> = std::result::Result<T, &'static str>;
const DRIFT: &str =
    "La liste GLPI a changé ou sa pagination est incohérente. Recommencez la collecte.";
const COLUMNS: &str = "Affichez exactement une colonne ID et une colonne Titre dans GLPI.";
const LIMIT: &str =
    "Collecte interrompue. La limite de 64 Mio en mémoire ou de 100 000 tickets a été atteinte.";
#[derive(Debug, PartialEq, Eq, Clone, Copy)]
pub enum Step {
    Index(u32),
    Ticket(u64),
    Done,
}

#[derive(Default)]
pub struct Run {
    columns: Vec<String>,
    entries: Vec<Entry>,
    modified: Vec<String>,
    locations: Vec<String>,
    categories: Vec<String>,
    cities_and_assets: Vec<[String; 2]>,
    details: Vec<[String; 3]>,
    owners: Vec<[String; 2]>,
    total: Option<usize>,
    position: usize,
    cursor: usize,
    index_ready: bool,
    titles_only: bool,
    targets: Vec<usize>,
    received: Vec<bool>,
    events: std::collections::VecDeque<String>,
    verifying: bool,
    done: bool,
    bytes: usize,
}

const SERVICE: &[&str] = &[
    "service",
    "service concerné",
    "service impacté",
    "service affecté",
    "affected service",
    "business service",
];
const DESCRIPTION: &[&str] = &["description", "contenu", "content"];
const DUE: &[&str] = &[
    "échéance",
    "date d’échéance",
    "date d'échéance",
    "temps de résolution",
    "time to resolve",
    "due date",
    "ttr",
];
const TECHNICIAN: &[&str] = &[
    "attribué à - technicien",
    "technicien",
    "assigned to - technician",
    "technician",
];
const GROUP: &[&str] = &[
    "attribué à - groupe de techniciens",
    "attribué à - groupe",
    "groupe de techniciens",
    "assigned to - technician group",
    "technician group",
];
fn column(headers: &[String], names: &[&str]) -> Result<Option<usize>> {
    let mut matches = headers
        .iter()
        .enumerate()
        .filter(|(_, name)| names.contains(&name.trim().to_lowercase().as_str()));
    let index = matches.next().map(|(i, _)| i);
    if matches.next().is_some() {
        return Err(COLUMNS);
    }
    Ok(index)
}
fn location(headers: &[String]) -> Result<Option<usize>> {
    column(headers, &["lieu", "location", "site", "lieux"])
        .map_err(|_| "Plusieurs colonnes de lieu possibles.")
}
impl Run {
    pub fn titles_only(&mut self) {
        self.titles_only = true;
    }
    fn row(&self) -> usize {
        if self.titles_only {
            self.targets[self.cursor]
        } else {
            self.cursor
        }
    }
    pub fn step(&self) -> Step {
        if self.done {
            Step::Done
        } else if self.verifying || !self.index_ready {
            Step::Index(self.position as u32)
        } else {
            Step::Ticket(self.entries[self.row()].id)
        }
    }
    pub fn sample(&self, sequence: u64, confirmed_scope: bool) -> Result<crate::signals::Sample> {
        if !self.done {
            return Err("Attendez la fin de la collecte.");
        }
        let status = column(&self.columns, &["statut", "état", "status"])?.is_some();
        Ok(crate::signals::Sample::new(
            sequence,
            confirmed_scope && self.total == Some(self.entries.len()),
            status,
            self.entries.iter().map(|e| (e.id, e.status.as_str())),
        ))
    }
    pub fn entries(&self) -> &[Entry] {
        &self.entries
    }
    #[cfg(windows)]
    pub(crate) fn require_owners(&self, tech: bool, group: bool) -> Result<()> {
        if tech && column(&self.columns, TECHNICIAN)?.is_none()
            || group && column(&self.columns, GROUP)?.is_none()
        {
            return Err("Indiquez les colonnes d’affectation du technicien ou du groupe.");
        }
        Ok(())
    }
    pub fn owners(&self) -> &[[String; 2]] {
        &self.owners
    }
    pub fn locations(&self) -> Result<&[String]> {
        location(&self.columns)?
            .ok_or("Affichez une seule colonne Lieu ou Site dans la liste GLPI.")?;
        Ok(&self.locations)
    }
    pub(crate) fn match_fields(&self, i: usize) -> Result<(&str, &str, &str)> {
        let [city, asset] = self.cities_and_assets.get(i).ok_or(DRIFT)?;
        Ok((self.categories.get(i).ok_or(DRIFT)?, city, asset))
    }
    pub fn schema(&self) -> Vec<String> {
        self.columns.clone()
    }
    pub fn status(&self) -> String {
        let count = self.entries.len();
        let total = self
            .total
            .map(|t| t.to_string())
            .unwrap_or_else(|| "total GLPI inconnu".into());
        if self.done {
            let read = self.received.iter().filter(|&&v| v).count();
            let incomplete = self
                .entries
                .iter()
                .zip(&self.received)
                .filter(|(e, seen)| **seen && e.limited)
                .count();
            let hidden = self.entries.iter().map(|e| e.hidden).sum::<usize>();
            return format!(
                "{} titres relus sur {total} • {read} fiches lues • {} conversations avec réserves • {hidden} élément(s) écarté(s) pour confidentialité.\r\nPérimètre de la liste GLPI autorisée. Données de cette session uniquement.",
                count, incomplete
            );
        }
        if self.verifying {
            return format!(
                "Contrôle des titres et de l’ordre • {} sur {count}",
                self.position
            );
        }
        if self.cursor < count {
            let selected = if self.titles_only {
                self.targets.len()
            } else {
                count
            };
            return format!("Lecture des conversations • {} sur {selected}", self.cursor);
        }
        format!("Lecture des titres • {count} sur {total}")
    }
    pub fn page(
        &mut self,
        headers: &[String],
        rows: &[Vec<String>],
        expected: Option<usize>,
        more: bool,
    ) -> Result<()> {
        if !matches!(self.step(), Step::Index(_)) || rows.is_empty() || rows.len() > 1000 {
            return Err(DRIFT);
        }
        if self.columns.is_empty() {
            self.columns = headers.to_vec();
            self.total = expected
        }
        if headers != self.columns || self.total != expected {
            return Err(DRIFT);
        }
        let end = self.position + rows.len();
        if end > 100_000 || expected.is_some_and(|x| x > 100_000) {
            return Err(LIMIT);
        }
        if expected.is_some_and(|x| x < end || more != (end < x)) {
            return Err(DRIFT);
        }
        let id = column(headers, &["id", "identifiant", "n°", "no"])?.ok_or(COLUMNS)?;
        let title =
            column(headers, &["titre", "title", "intitulé", "nom", "name"])?.ok_or(COLUMNS)?;
        let opened = column(
            headers,
            &[
                "date d'ouverture",
                "date d’ouverture",
                "date de création",
                "opening date",
                "created",
            ],
        )?;
        let status = column(headers, &["statut", "état", "status"])?;
        // Ambiguity prevents site rates only, never a title search.
        let place = location(headers).ok().flatten();
        let city = column(headers, &["ville", "city", "commune"])
            .ok()
            .flatten();
        let asset = column(
            headers,
            &[
                "équipement",
                "equipement",
                "equipment",
                "matériel",
                "materiel",
                "asset",
                "ordinateur",
                "computer",
            ],
        )
        .ok()
        .flatten();
        let category = column(headers, CATEGORY).ok().flatten();
        let details =
            [SERVICE, DESCRIPTION, DUE].map(|names| column(headers, names).ok().flatten());
        let technician = column(headers, TECHNICIAN).ok().flatten();
        let group = column(headers, GROUP).ok().flatten();
        let modified = column(
            headers,
            &[
                "dernière modification",
                "date de modification",
                "last update",
                "dernière mise à jour",
            ],
        )?;
        for (n, row) in rows.iter().enumerate() {
            if row.len() != headers.len() {
                return Err(DRIFT);
            }
            let value = |i: Option<usize>| i.map(|i| row[i].trim()).unwrap_or("");
            let key = connector::read_id(&row[id]).map_err(|_| DRIFT)?;
            if self.verifying {
                let i = self.position + n;
                let old = self.entries.get(i).ok_or(DRIFT)?;
                if old.id != key
                    || old.title != row[title].trim()
                    || old.status != value(status)
                    || opened.is_some() && !value(opened).is_empty() && old.opened != value(opened)
                    || self.owners[i][0] != value(technician)
                    || self.owners[i][1] != value(group)
                    || self.categories[i] != value(category)
                    || self.cities_and_assets[i][0] != value(city)
                    || self.cities_and_assets[i][1] != value(asset)
                    || self.details[i].each_ref().map(String::as_str) != details.map(value)
                    || self.locations[i] != value(place)
                    || self.modified[i] != value(modified)
                {
                    return Err(DRIFT);
                }
            } else {
                if self.entries.last().is_some_and(|last| last.id >= key) {
                    return Err(DRIFT);
                }
                let mut entry = Entry::new(key, &row[title], value(opened), value(status))?;
                entry.limited = self.titles_only;
                self.received.push(false);
                self.bytes += entry.bytes()
                    + value(modified).len()
                    + value(category).len()
                    + value(city).len()
                    + value(asset).len()
                    + std::mem::size_of::<[String; 2]>()
                    + details.iter().map(|&c| value(c).len()).sum::<usize>()
                    + value(place).len()
                    + value(technician).len()
                    + value(group).len();
                if self.bytes > 64 * 1024 * 1024 {
                    return Err(LIMIT);
                }
                self.entries.push(entry);
                self.owners
                    .push([value(technician).to_owned(), value(group).to_owned()]);
                self.categories.push(value(category).to_owned());
                self.cities_and_assets
                    .push([value(city).into(), value(asset).into()]);
                self.details.push(details.map(|c| value(c).to_owned()));
                self.locations.push(value(place).to_owned());
                self.modified.push(value(modified).to_owned());
            }
        }
        self.position = end;
        if !more {
            if self.verifying {
                if end != self.entries.len() {
                    return Err(DRIFT);
                }
                self.event(format!(
                    "Inventaire contrôlé • {} titres",
                    self.entries.len()
                ));
                self.done = true
            } else {
                self.position = 0;
                self.index_ready = true;
                if self.titles_only {
                    self.verifying = true
                }
            }
        }
        Ok(())
    }
    pub fn detail(&mut self, id: u64, sections: &[Section], limited: bool) -> Result<()> {
        if self.step() != Step::Ticket(id) {
            return Err(DRIFT);
        }
        let row = self.row();
        if self.received[row] {
            return Err(DRIFT);
        }
        let entry = &mut self.entries[row];
        entry.limited = false;
        let before = entry.bytes();
        entry.read_sections(sections, limited);
        self.bytes += entry.bytes().saturating_sub(before);
        if self.bytes > 64 * 1024 * 1024 {
            return Err(LIMIT);
        }
        self.received[row] = true;
        self.event(format!("Lecture du ticket #{id}"));
        self.cursor += 1;
        if self.cursor
            == if self.titles_only {
                self.targets.len()
            } else {
                self.entries.len()
            }
        {
            self.verifying = true
        }
        Ok(())
    }
    pub fn search(&self, mut q: Query) -> Result<String> {
        if !self.done {
            return Err("Aucune collecte vérifiée dans cette session.");
        }
        for e in &self.entries {
            q.visit(e)
        }
        Ok(format!("{}\r\n\r\n{}", self.status(), q.report()))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn push(run: &mut Run, id: &str, title: &str, total: usize, more: bool) -> Result<()> {
        run.page(
            &["ID".into(), "Titre".into()],
            &[vec![id.into(), title.into()]],
            Some(total),
            more,
        )
    }
    #[test]
    fn technicians_and_groups_are_stable_across_both_reads() {
        let mut r = Run::default();
        let columns = [
            "ID",
            "Titre",
            "Attribué à - Technicien",
            "Groupe de techniciens",
        ]
        .map(String::from);
        let row = |s: &str| vec!["5".into(), "Wifi".into(), s.into(), "Est".into()];
        r.page(&columns, &[row("Anne")], Some(1), false).unwrap();
        r.detail(5, &[], false).unwrap();
        assert_eq!(r.owners()[0], ["Anne", "Est"]);
        assert!(r.page(&columns, &[row("Luc")], Some(1), false).is_err());
    }
    #[test]
    fn locations_are_rechecked_and_ambiguity_is_not_guessed() {
        let mut r = Run::default();
        let columns = ["ID", "Titre", "Lieu"].map(String::from);
        let row = |s: &str| vec!["5".into(), "Écran".into(), s.into()];
        r.page(&columns, &[row("Nord")], Some(1), false).unwrap();
        r.detail(5, &[], false).unwrap();
        assert!(r.page(&columns, &[row("Est")], Some(1), false).is_err());
        assert_eq!(r.locations().unwrap(), ["Nord"]);
        assert!(location(&["Lieu".into(), "Site".into()]).is_err());
    }
    #[test]
    fn sample_requires_recheck_and_known_scope() {
        let mut r = Run::default();
        push(&mut r, "5", "PC", 1, false).unwrap();
        assert!(r.sample(1, true).is_err());
        r.detail(5, &[], false).unwrap();
        push(&mut r, "5", "PC", 1, false).unwrap();
        assert_eq!(r.schema().len(), 2);
        let sample = r.sample(1, false).unwrap();
        assert!(
            crate::signals::Board::default()
                .command(glpi_pilot::permissions::Role::Tech, &sample, 4, "", 0)
                .unwrap()
                .contains("non vérifié")
        );
    }
    fn q() -> Query {
        Query::parse("impression;2026-03-20;2026-03-20", true, false).unwrap()
    }
    #[test]
    fn pages_followups_and_full_recheck() {
        let mut r = Run::default();
        push(&mut r, "5", "PC", 2, true).unwrap();
        assert_eq!(r.step(), Step::Index(1));
        push(&mut r, "9", "Demande", 2, false).unwrap();
        assert_eq!(r.step(), Step::Ticket(5));
        assert!(r.search(q()).is_err());
        r.detail(5, &[], false).unwrap();
        let section = Section {
            name: "Traitement".into(),
            kind: "timeline".into(),
            headers: [
                "Type",
                "Date",
                "Auteur",
                "Contenu",
                "Informations",
                "Visibilité",
            ]
            .map(String::from)
            .to_vec(),
            rows: vec![
                [
                    "Suivi",
                    "20/03/2026",
                    "A",
                    "impression bloquée",
                    "",
                    "Publique",
                ]
                .map(String::from)
                .to_vec(),
            ],
        };
        r.detail(9, &[section], false).unwrap();
        assert_eq!(r.step(), Step::Index(0));
        push(&mut r, "5", "PC", 2, true).unwrap();
        assert!(r.search(q()).is_err());
        push(&mut r, "9", "Demande", 2, false).unwrap();
        assert_eq!(r.step(), Step::Done);
        let text = r.search(q()).unwrap();
        assert!(
            text.contains("#9 • Demande")
                && !text.contains("#5 • PC")
                && text.contains("1 conversations avec réserves")
        )
    }
    #[test]
    fn refuses_repeated_ids_truncated_scope_and_changed_titles() {
        let mut r = Run::default();
        assert!(push(&mut r, "5", "PC", 2, false).is_err());
        let mut r = Run::default();
        push(&mut r, "5", "PC", 2, true).unwrap();
        assert!(push(&mut r, "5", "PC", 2, false).is_err());
        let mut r = Run::default();
        push(&mut r, "5", "PC", 1, false).unwrap();
        assert!(r.detail(6, &[], false).is_err());
        r.detail(5, &[], false).unwrap();
        assert!(push(&mut r, "5", "Autre", 1, false).is_err());
        assert!(r.search(q()).is_err())
    }
    #[test]
    fn unknown_total_never_claims_server_coverage() {
        let mut r = Run::default();
        let page = |r: &mut Run| {
            r.page(
                &["ID".into(), "Titre".into()],
                &[vec!["42".into(), "Imprimante".into()]],
                None,
                false,
            )
        };
        page(&mut r).unwrap();
        r.detail(42, &[], true).unwrap();
        page(&mut r).unwrap();
        assert!(r.status().contains("total GLPI inconnu"))
    }
}
