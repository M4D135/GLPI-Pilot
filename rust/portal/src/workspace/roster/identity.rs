//! Identity matching is exact. Only searching is insensitive to accents.
use super::*;
use crate::harvest::{Run, Step, dispatch};
use glpi_pilot::context::{plain, technician_display};
use std::fmt::Write as _;
const PICK: &str = "Sélectionnez la clé exacte d’une identité active.";
const TAKEN: &str = "Plusieurs identités correspondent à ce nom. Sélectionnez une clé exacte.";
const SINGLE: &str = "Saisissez le nom d’une seule personne sur une ligne.";
const HELP: &str =
    "Recherche facultative ; décalage ; nombre de résultats (1 à 100). Exemple • Dupont;0;50";
pub(crate) fn help(op: usize) -> &'static str {
    match op {
        41 => "Identité de l’agenda sur ce poste. Aucun ticket n’est consulté.",
        42 => HELP,
        43 => {
            "Révision de l’agenda ; clé exacte de la liste. Une ressource absente sera créée sur le poste."
        }
        44 => {
            "Révision de l’agenda ; nom complet d’une seule personne. Les accents distinguent les identités."
        }
        _ => {
            "Révision de l’agenda. Le choix local sera effacé, la ressource et les tickets restent intacts."
        }
    }
}
#[derive(Default)]
struct Person {
    label: String,
    count: usize,
    planning: bool,
    inactive: bool,
}
#[derive(Default)]
pub(crate) struct People {
    rows: BTreeMap<String, Person>,
    message: &'static str,
}
fn accepted(label: &str) -> bool {
    !label.contains(',') && structured_label(label)
}
fn structured_label(label: &str) -> bool {
    text(label, 300)
        && !label.contains(';')
        && !label
            .chars()
            .any(|c| matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
}
fn key(name: &str) -> String {
    technician_display(name).to_uppercase()
}
impl People {
    fn add_source(&mut self, raw: &str) -> Result<()> {
        let labels = dispatch::labels(raw);
        if labels.len() > 100 {
            return Err(BAD);
        }
        for label in labels {
            let k = key(&label);
            if !accepted(&label) || !text(&k, 400) {
                continue;
            }
            let entry = self.rows.entry(k).or_insert_with(|| Person {
                label,
                ..Default::default()
            });
            entry.count += 1;
        }
        Ok(())
    }
    fn filter(&self, term: &str) -> Vec<(&String, &Person)> {
        let q = plain(term);
        let mut order = self
            .rows
            .iter()
            .filter(|(k, p)| q.is_empty() || plain(k).contains(&q) || plain(&p.label).contains(&q))
            .map(|(k, p)| (plain(&p.label), k, p))
            .collect::<Vec<_>>();
        order.sort_by(|a, b| (&a.0, a.1).cmp(&(&b.0, b.1)));
        order.into_iter().map(|(_, k, p)| (k, p)).collect()
    }
    fn list(&self, roster: &Roster, input: &str) -> Result<String> {
        let mut fields = input.split(';').map(str::trim);
        let q = fields.next().unwrap_or_default();
        let number = |v: Option<&str>, default: usize| -> Result<usize> {
            match v {
                None | Some("") => Ok(default),
                Some(s) => s.parse().map_err(|_| HELP),
            }
        };
        let offset = number(fields.next(), 0)?;
        let limit = number(fields.next(), 50)?;
        if fields.next().is_some()
            || offset > 1_000_000
            || !(1..=100).contains(&limit)
            || q.encode_utf16().count() > 300
        {
            return Err(HELP);
        }
        let items = self.filter(q);
        let total = items.len();
        let mut out = format!(
            "{}\r\n{total} identité(s) • décalage {offset} • limite {limit}\r\n{}\r\nClé • nom • tickets du relevé • agenda ou planning",
            roster.current(),
            self.message
        );
        for (k, p) in items.iter().skip(offset).take(limit) {
            let tickets = if p.count > 0 {
                p.count.to_string()
            } else {
                "—".to_owned()
            };
            let status = if p.inactive {
                "retirée"
            } else if p.planning {
                "oui"
            } else {
                "non"
            };
            write!(out, "\r\n{k} • {} • {tickets} • {status}", p.label).unwrap();
        }
        if offset + limit < total {
            write!(out, "\r\nSuite • {q};{};{limit}", offset + limit).unwrap()
        }
        Ok(out)
    }
}
impl Roster {
    fn current(&self) -> String {
        let name = self
            .personal()
            .ok()
            .and_then(|k| self.people.get(k))
            .map(|r| format!("{} • {}", r.key, r.label))
            .unwrap_or_else(|| "aucune".into());
        format!("Mon identité locale • {name} • révision {}", self.revision)
    }
    pub(crate) fn catalog(
        &self,
        source: Option<&Run>,
        planning: impl IntoIterator<Item = String>,
    ) -> Result<People> {
        let mut all = People::default();
        for (k, r) in &self.people {
            all.rows.insert(
                k.clone(),
                Person {
                    label: r.label.clone(),
                    planning: true,
                    inactive: !r.active,
                    ..Default::default()
                },
            );
        }
        if let Some(run) = source {
            if run.step() != Step::Done {
                return Err(STALE);
            }
            if run.require_owners(true, false).is_ok() {
                for row in run.owners() {
                    all.add_source(&row[0])?
                }
            } else {
                all.message =
                    "Colonne Technicien absente ou ambiguë. Ressources et planning uniquement."
            }
        } else {
            all.message = "Sans relevé vérifié. Ressources locales uniquement."
        }
        for k in planning {
            if !accepted(&k) {
                continue;
            }
            all.rows
                .entry(k.clone())
                .or_insert_with(|| Person {
                    label: k,
                    ..Default::default()
                })
                .planning = true;
        }
        Ok(all)
    }
    pub(crate) fn identity_rows(&self) -> impl Iterator<Item = (&str, &str, bool)> {
        self.people
            .iter()
            .map(|(key, r)| (key.as_str(), r.label.as_str(), r.active))
    }
    pub(crate) fn select_identity(&mut self, choice: Option<(&str, &str)>) -> Result<()> {
        let Some((id, label)) = choice else {
            self.update(39, &format!("{};", self.revision))?;
            return Ok(());
        };
        self.select_known(id.to_owned(), label.to_owned())
            .map(|_| ())
    }
    pub(crate) fn identity(&mut self, op: usize, raw: &str, all: &People) -> Result<String> {
        if op == 41 {
            return Ok(self.current());
        }
        if op == 42 {
            return all.list(self, raw);
        }
        if op == 45 {
            if raw.contains(';') {
                return Err(STALE);
            }
            return self.update(39, &format!("{};", raw.trim()));
        }
        let (rev, value) = raw.split_once(';').ok_or(help(op))?;
        if rev.trim().parse() != Ok(self.revision) {
            return Err(STALE);
        }
        if value.chars().any(char::is_control) {
            return Err(SINGLE);
        }
        let value = value.trim();
        let (k, label) = match op {
            43 => {
                let person = all.rows.get(value).filter(|p| !p.inactive).ok_or(PICK)?;
                (value.to_owned(), person.label.clone())
            }
            44 => {
                let name = technician_display(value);
                if !accepted(&name)
                    || dispatch::label_parts(&name).count() != 1
                    || dispatch::labels(&name).len() != 1
                {
                    return Err(SINGLE);
                }
                let wanted = key(&name);
                let mut candidates = all
                    .rows
                    .iter()
                    .filter(|(k, p)| key(k) == wanted || key(&p.label) == wanted);
                let first = candidates.next();
                if candidates.next().is_some() {
                    return Err(TAKEN);
                }
                if let Some((id, p)) = first {
                    if p.inactive {
                        return Err(PICK);
                    }
                    (id.clone(), p.label.clone())
                } else {
                    (wanted, name)
                }
            }
            _ => return Err(PICK),
        };
        // Keep the command-line parser conservative. The original interface
        // has already split assignees using the configured GLPI separators.
        if !accepted(&label) || k.contains(',') {
            return Err(SINGLE);
        }
        self.select_known(k, label)
    }
    fn select_known(&mut self, k: String, label: String) -> Result<String> {
        if !structured_label(&label) || !text(&k, 400) {
            return Err(SINGLE);
        }
        let next = self.revision.checked_add(1).ok_or(BAD)?;
        let new = !self.people.contains_key(&k);
        if new {
            if self.people.len() >= 2000 {
                return Err("Le calendrier accepte au maximum 2 000 ressources.");
            }
            let row = Resource {
                key: k.clone(),
                label: label.clone(),
                active: true,
                time_zone_id: "Europe/Paris".into(),
                team_keys: vec![],
                work_periods: vec![],
                capacity_days: vec![],
            };
            row.check()?;
            self.people.insert(k.clone(), row);
        } else if !self.people.get(&k).is_some_and(|p| p.active) {
            return Err(PICK);
        }
        self.personal = Some(k.clone());
        self.revision = next;
        Ok(format!(
            "{}Choisir {label} • {k} pour mon agenda local ?\nAucune affectation GLPI.",
            if new {
                "Créer une ressource locale Europe/Paris sans horaires déclarés. "
            } else {
                ""
            }
        ))
    }
}
impl Store {
    fn identity_path(&self, role: Role) -> Result<(String, PathBuf)> {
        require(role, false)?;
        if self.data.cache.identity.is_empty() {
            Ok((
                hash(format!("sans-registre\n{}", self.data.site)),
                self.root.join("agenda-personnel.v1"),
            ))
        } else {
            self.roster_path(role)
        }
    }
    pub(crate) fn identity_roster(&self, role: Role) -> Result<Roster> {
        let (scope, path) = self.identity_path(role)?;
        Self::read_roster(scope, path)
    }
    pub(crate) fn save_identity(&self, role: Role, r: &Roster) -> Result<()> {
        self.save_identity_checked(role, r, || Ok(()))
    }
    pub(crate) fn save_identity_checked(
        &self,
        role: Role,
        r: &Roster,
        guard: impl Fn() -> Result<()>,
    ) -> Result<()> {
        let (scope, path) = self.identity_path(role)?;
        let old = self.identity_roster(role)?;
        if old.scope != scope || r.scope != scope || old.revision.checked_add(1) != Some(r.revision)
        {
            return Err(STALE);
        }
        if r.personal.is_some() {
            r.calendar_personal()?;
        }
        let data = sealed(r)?;
        if data.len() > 16 * 1024 * 1024 {
            return Err(BAD);
        }
        team::write_checked(&path, &data, true, guard)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn published_normalization_split_and_search() {
        let fixture: serde_json::Value =
            serde_json::from_str(include_str!("../../../../parity/identity.json")).unwrap();
        let samples = fixture["samples"].as_array().unwrap();
        let queries = fixture["queries"].as_array().unwrap();
        assert_eq!((samples.len(), queries.len()), (18, 8));
        for sample in samples {
            let s = sample["label"].as_str().unwrap();
            assert_eq!(key(s), sample["key"], "{s}");
            let pairs = dispatch::labels(s)
                .into_iter()
                .map(|name| [key(&name), name])
                .collect::<Vec<_>>();
            assert_eq!(serde_json::json!(pairs), sample["values"], "{s}");
            let found = queries
                .iter()
                .map(|q| plain(s).contains(&plain(q.as_str().unwrap().trim())))
                .collect::<Vec<_>>();
            assert_eq!(serde_json::json!(found), sample["matches"], "{s}");
        }
    }
    #[test]
    fn identity_catalog_keys_and_pages() {
        let mut r = Roster::default();
        let mut all = r.catalog(None, ["PAUL".to_owned()]).unwrap();
        all.add_source("Éloïse;Eloise;ÉLOÏSE").unwrap();
        all.add_source("Eloise").unwrap();
        assert_eq!(all.rows.len(), 3);
        assert!(all.rows["PAUL"].planning);
        assert_eq!(all.rows["ELOISE"].count, 2);
        assert_eq!(all.rows["ÉLOÏSE"].count, 1);
        let first = r.identity(42, "eloise;0;1", &all).unwrap();
        assert!(first.contains("2 identité(s)") && first.contains("Suite • eloise;1;1"));
        assert!(
            !r.identity(42, "eloise;1;1", &all)
                .unwrap()
                .contains("Suite")
        );
        for bad in ["x;0;101", ";;0", ";x", ";1000001", "a;0;5;x"] {
            assert!(r.identity(42, bad, &all).is_err());
        }
        assert_eq!(r.identity(43, "0;éloïse", &all), Err(PICK));
        assert_eq!(r.identity(43, "1;ÉLOÏSE", &all), Err(STALE));
        r.identity(43, "0;ÉLOÏSE", &all).unwrap();
        assert_eq!(r.personal().unwrap(), "ÉLOÏSE");
        assert!(r.identity(45, "1;ÉLOÏSE", &all).is_err());
        r.identity(45, "1", &all).unwrap();
        assert!(r.personal().is_err() && r.people["ÉLOÏSE"].active);
        assert!(r.identity(41, "", &all).unwrap().contains("aucune"));
    }
    #[test]
    fn creates_one_resource_and_rejects_retired_or_ambiguous_names() {
        let mut r = Roster::default();
        let all = People::default();
        for bad in [
            "0;A\nB",
            "0;A;B",
            "0;A | B",
            "0;A | A",
            "0;A <br/> B",
            "0;A, B",
            "0;N/A",
            "0;\u{2066}A",
        ] {
            assert_eq!(r.identity(44, bad, &all), Err(SINGLE), "{bad}");
        }
        r.identity(44, "0;  E\u{301}loïse    Dupré", &all).unwrap();
        assert_eq!(r.personal().unwrap(), "ÉLOÏSE DUPRÉ");
        let known = r.catalog(None, []).unwrap();
        r.identity(44, "1;éloïse dupré", &known).unwrap();
        assert_eq!(r.people.len(), 1);
        r.update(38,"2\n{\"key\":\"E2\",\"label\":\"Éloïse Dupré\",\"timeZoneId\":\"Europe/Paris\",\"active\":false}").unwrap();
        let known = r.catalog(None, []).unwrap();
        assert_eq!(r.identity(44, "3;Éloïse Dupré", &known), Err(TAKEN));
        assert_eq!(r.identity(43, "3;E2", &known), Err(PICK));
        assert_eq!(r.revision, 3);
    }
    #[test]
    fn private_without_register_and_rechecked_before_save() {
        let root = std::env::temp_dir().join(format!("GLPI identité {}", team::guid().unwrap()));
        std::fs::create_dir(&root).unwrap();
        {
            let mut store = Store::open(&root, "https://one.example/", Role::Tech).unwrap();
            assert!(store.identity_roster(Role::User).is_err());
            let mut r = store.identity_roster(Role::Tech).unwrap();
            r.identity(44, "0;Personne fictive", &People::default())
                .unwrap();
            assert!(store.save_identity(Role::User, &r).is_err());
            store.save_identity(Role::Tech, &r).unwrap();
            assert!(store.save_identity(Role::Tech, &r).is_err());
            let mut old = store.identity_roster(Role::Tech).unwrap();
            assert_eq!(old.personal().unwrap(), "PERSONNE FICTIVE");
            old.identity(45, "1", &People::default()).unwrap();
            store.data.cache.identity = "team1".into();
            assert!(
                store
                    .identity_roster(Role::Tech)
                    .unwrap()
                    .personal()
                    .is_err()
            );
            assert!(store.save_identity(Role::Tech, &old).is_err());
            store.data.cache.identity.clear();
            store.save_identity(Role::Tech, &old).unwrap();
            assert!(
                store
                    .identity_roster(Role::Tech)
                    .unwrap()
                    .personal()
                    .is_err()
            );
            assert!(store.data.cache.pending.is_empty());
        }
        std::fs::remove_dir_all(root).unwrap()
    }
}
