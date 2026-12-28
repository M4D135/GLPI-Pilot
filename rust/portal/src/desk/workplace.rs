//! Local workplace operations share the existing exclusive per-site dossier
//! lock. Closing a tab must never remove notes, the local copy or reminders.
use super::{Copy, Library, Locked, location, open, persist};
use crate::{
    harvest::Run,
    policy,
    team::{self, INVALID, IO, Result},
    workspace,
};
use glpi_pilot::permissions::Role;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::collections::BTreeSet;
use std::fmt::Write;
const INPUT: &str = "Indiquez le numéro du dossier en haut de la fenêtre.";
const MISSING: &str = "Ce dossier n’est plus conservé. Ouvrez-le à nouveau depuis le relevé.";
const SCOPE: &str = "Le profil ou le site a changé. Aucune modification enregistrée.";
const FULL: &str = "L’espace personnel contient déjà 500 tickets conservés. Retirez un dossier avant d’en ajouter un.";
const PREF: &str =
    "Préférences personnelles invalides. Vérifiez le format et la longueur des champs.";
const TOO_MANY: &str = "Trop de rubriques favorites ou de modèles personnels.";
const SELECT: &str = "Sélectionnez de 1 à 500 lignes existantes.";
pub const ITEMS: &[&str] = &[
    "Espace • vue personnelle",
    "Espace • ouvrir le dossier",
    "Espace • fermer le dossier",
    "File • remonter d’une place",
    "File • descendre d’une place",
    "File • ajouter une sélection",
    "Espace • relire les préférences",
    "Espace • enregistrer les préférences…",
];
pub fn hint(op: usize) -> &'static str {
    match op {
        30 => {
            "Onglets, dossier actif et files du site. Les notes ne quittent pas ce compte Windows."
        }
        31 | 32 => {
            "Indiquez le numéro d’un dossier conservé en haut. Fermer un onglet ne retire pas sa copie."
        }
        33 | 34 => {
            "Indiquez le numéro d’un dossier de la file en haut. Déplacement d’une seule place."
        }
        35 => "Numéros GLPI de la collecte contrôlée séparés par des virgules. Maximum 500 lignes.",
        36 => "Charger les préférences du poste dans la saisie pour les relire et les modifier.",
        _ => {
            "Relisez les préférences avant modification. La révision évite de remplacer des changements concurrents."
        }
    }
}
#[derive(PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(super) struct Tab {
    position: u64,
    opened: u64,
    active: bool,
}
fn key(home: &str, id: u64) -> String {
    format!(
        "{:x}",
        Sha256::digest(format!("{home}front/ticket.form.php\n{id}"))
    )
}
fn ordered(db: &Library) -> Vec<u64> {
    let mut keys: Vec<_> = db
        .iter()
        .filter_map(|(&id, c)| c.tab.as_ref().map(|t| (t.position, id)))
        .collect();
    keys.sort_unstable();
    keys.into_iter().map(|(_, id)| id).collect()
}
pub(super) fn close(db: &mut Library, id: u64) {
    if db
        .get_mut(&id)
        .and_then(|c| c.tab.take())
        .is_some_and(|t| t.active)
        && let Some(last) = ordered(db).last()
        && let Some(tab) = db.get_mut(last).and_then(|c| c.tab.as_mut())
    {
        tab.active = true;
    }
}
fn activate(db: &mut Library, id: u64) -> Result<()> {
    if !db.contains_key(&id) {
        return Err(MISSING);
    }
    let tabs = ordered(db);
    let next = db
        .values()
        .filter_map(|c| c.tab.as_ref().map(|t| t.opened))
        .max()
        .unwrap_or(0)
        .checked_add(1)
        .ok_or(INVALID)?;
    if !tabs.contains(&id) && tabs.len() >= 12 {
        let oldest = tabs
            .into_iter()
            .min_by_key(|i| db[i].tab.as_ref().map(|t| t.opened))
            .ok_or(INVALID)?;
        close(db, oldest)
    }
    for t in db.values_mut().filter_map(|c| c.tab.as_mut()) {
        t.active = false
    }
    let current = db.get_mut(&id).ok_or(MISSING)?;
    let t = current.tab.get_or_insert(Tab {
        position: next,
        opened: next,
        active: true,
    });
    t.opened = next;
    t.active = true;
    Ok(())
}
fn move_one(db: &mut Library, home: &str, id: u64, direction: i32) -> Result<()> {
    if !db.contains_key(&id) {
        return Err(MISSING);
    }
    let mut queue: Vec<_> = db
        .iter()
        .filter_map(|(&id, c)| c.queue.map(|order| (order, key(home, id), id)))
        .collect();
    queue.sort_unstable();
    let Some(i) = queue.iter().position(|v| v.2 == id) else {
        return Ok(());
    };
    let next = i
        .saturating_add_signed(direction.signum() as isize)
        .min(queue.len() - 1);
    queue.swap(i, next);
    for (i, (_, _, n)) in queue.into_iter().enumerate() {
        db.get_mut(&n).ok_or(MISSING)?.queue = Some(i as u64);
    }
    Ok(())
}
fn title(raw: &str) -> String {
    let mut len = 0;
    raw.chars()
        .take_while(|c| {
            len += c.len_utf16();
            len <= 2000
        })
        .map(|c| if c.is_control() { ' ' } else { c })
        .collect::<String>()
        .trim()
        .to_owned()
}
fn add(db: &mut Library, run: &Run, raw: &str) -> Result<usize> {
    let mut seen = BTreeSet::new();
    let mut selected = Vec::new();
    let catalog: std::collections::BTreeMap<_, _> =
        run.entries().iter().map(|e| (e.id, e)).collect();
    for (i, value) in raw.split(',').enumerate() {
        let id = glpi_pilot::connector::read_id(value.trim()).map_err(|_| SELECT)?;
        if i >= 500 {
            return Err(SELECT);
        }
        let e = catalog.get(&id).ok_or(SELECT)?;
        if seen.insert(id) {
            selected.push(*e)
        }
    }
    if db.len() + selected.iter().filter(|e| !db.contains_key(&e.id)).count() > 500 {
        return Err(FULL);
    }
    let mut next = db.values().filter(|c| c.queue.is_some()).count();
    let mut count = 0;
    for e in selected {
        let row = db.entry(e.id).or_insert_with(|| Copy::reference(e.id));
        row.title = title(&e.title);
        if row.queue.is_none() {
            row.queue = Some(next.min(499) as u64);
            next += 1;
            count += 1;
        }
    }
    Ok(count)
}

#[derive(Serialize, Deserialize, PartialEq, Debug)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct Preferences {
    active_workspace: String,
    default_section: String,
    favorite_sections: Vec<String>,
    section_order: Vec<String>,
    day_scope: i32,
    day_search: String,
    day_selected_key: String,
    desktop_reminders: bool,
    group_timeline_by_day: bool,
}
impl Default for Preferences {
    fn default() -> Self {
        Self {
            active_workspace: "team".into(),
            default_section: "treatment".into(),
            favorite_sections: vec!["treatment".into(), "overview".into()],
            section_order: vec![],
            day_scope: 0,
            day_search: String::new(),
            day_selected_key: String::new(),
            desktop_reminders: true,
            group_timeline_by_day: true,
        }
    }
}
fn clean(s: &mut String, n: usize) -> Result<()> {
    if s.encode_utf16().count() > n || s.chars().any(char::is_control) {
        return Err(PREF);
    }
    *s = s.trim().to_owned();
    Ok(())
}
impl Preferences {
    fn validate(&mut self) -> Result<()> {
        for (s, n) in [
            (&mut self.active_workspace, 40),
            (&mut self.default_section, 300),
            (&mut self.day_search, 300),
            (&mut self.day_selected_key, 64),
        ] {
            clean(s, n)?
        }
        self.day_scope = self.day_scope.clamp(0, 6);
        for (items, len, max) in [
            (&mut self.favorite_sections, 300, 60),
            (&mut self.section_order, 1000, 200),
        ] {
            for item in &mut *items {
                clean(item, len)?
            }
            let mut seen = BTreeSet::new();
            items.retain(|v| seen.insert(v.clone()));
            if items.len() > max {
                return Err(TOO_MANY);
            }
        }
        Ok(())
    }
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Settings {
    site: String,
    revision: u64,
    preferences: Preferences,
}
fn render(db: &Library, p: &Preferences) -> String {
    let tabs = ordered(db);
    let mut s = format!(
        "Espace {} • {} dossiers • {}/12 onglets\r\nRubrique • {} • Favoris • {}\r\nRecherche • {}",
        p.active_workspace,
        db.len(),
        tabs.len(),
        p.default_section,
        p.favorite_sections.join(", "),
        p.day_search
    );
    for id in tabs {
        let c = &db[&id];
        let label = if c.tab.as_ref().is_some_and(|t| t.active) {
            "Actif"
        } else {
            "Ouvert"
        };
        let _ = write!(s, "\r\n{label} • #{id} • {}", c.title);
    }
    let mut rows: Vec<_> = db.iter().collect();
    rows.sort_by_key(|(id, c)| {
        (
            !c.pinned,
            std::cmp::Reverse(c.tab.as_ref().map(|t| t.opened)),
            **id,
        )
    });
    s.push_str("\r\n\r\nDossiers personnels");
    for (&id, c) in rows {
        if !p.day_search.is_empty()
            && !c
                .title
                .to_lowercase()
                .contains(&p.day_search.to_lowercase())
            && !id.to_string().contains(&p.day_search)
        {
            continue;
        }
        let _ = write!(
            s,
            "\r\n#{id} • {}{}{}{}",
            c.title,
            if c.pinned { " • épinglé" } else { "" },
            if c.text.is_empty() {
                ""
            } else {
                " • hors ligne"
            },
            if c.draft.is_empty() {
                ""
            } else {
                " • brouillon"
            }
        );
        if let Some(position) = c.queue {
            let _ = write!(s, " • file {}", position.saturating_add(1));
        }
        if let Some(at) = c.reminder {
            let _ = write!(s, " • rappel {at}");
        }
    }
    s
}

pub struct Screen<'a> {
    pub site: &'a str,
    pub role: Role,
    pub check: bool,
    pub number: &'a str,
    pub run: Option<&'a Run>,
}
impl Screen<'_> {
    pub fn command(
        &self,
        op: usize,
        input: &str,
        confirm: impl FnOnce(&str) -> bool,
        guard: impl Fn() -> bool,
    ) -> Result<(String, Option<String>)> {
        workspace::require(self.role, false)?;
        let verify = || {
            if !policy::blocked() && self.role == policy::profile().active() && guard() {
                Ok(())
            } else {
                Err(SCOPE)
            }
        };
        verify()?;
        let Locked {
            _lease,
            path,
            mut db,
        } = open(&location(self.check)?, self.site)?;
        let prefs = path.with_extension("view");
        let mut settings: Settings = if prefs.try_exists().map_err(|_| IO)? {
            workspace::decode(&prefs)?
        } else {
            Settings {
                site: self.site.into(),
                revision: 0,
                preferences: Preferences::default(),
            }
        };
        if settings.site != self.site {
            return Err(SCOPE);
        }
        settings.preferences.validate()?;
        let number = || glpi_pilot::connector::read_id(self.number.trim()).map_err(|_| INPUT);
        let mut entry = None;
        let message = match op {
            30 => String::new(),
            36 => {
                entry = Some(
                    serde_json::to_string_pretty(&settings)
                        .map_err(|_| PREF)?
                        .replace('\n', "\r\n"),
                );
                format!("Préférences • révision {}\r\n", settings.revision)
            }
            37 => {
                let mut next: Settings = serde_json::from_str(input).map_err(|_| PREF)?;
                if next.site != settings.site || next.revision != settings.revision {
                    return Err("Préférences périmées. Rechargez-les.");
                }
                next.preferences.validate()?;
                next.revision = next.revision.checked_add(1).ok_or(PREF)?;
                let bytes = workspace::sealed(&next)?;
                if bytes.len() > 16 * 1024 * 1024 {
                    return Err(PREF);
                }
                if !confirm(&format!(
                    "Enregistrer les préférences personnelles de {} sur ce poste ?",
                    self.site
                )) {
                    return Err("Préférences inchangées.");
                }
                team::write_checked(&prefs, &bytes, settings.revision != 0, verify)?;
                settings = next;
                entry = Some(String::new());
                format!(
                    "Préférences enregistrées • révision {}\r\n",
                    settings.revision
                )
            }
            31..=35 => {
                let msg = if op == 35 {
                    let n = add(
                        &mut db,
                        self.run.ok_or("Terminez d’abord une collecte contrôlée.")?,
                        input,
                    )?;
                    format!("{n} ajout(s) à la file")
                } else {
                    let id = number()?;
                    if !db.contains_key(&id) {
                        return Err(MISSING);
                    }
                    match op {
                        31 => activate(&mut db, id)?,
                        32 => close(&mut db, id),
                        _ => move_one(&mut db, self.site, id, if op == 33 { -1 } else { 1 })?,
                    }
                    format!("Ticket #{id}")
                };
                if !confirm(&format!(
                    "{}\n{msg}\nEnregistrer ce changement personnel sur {} ?",
                    ITEMS[op - 30],
                    self.site
                )) {
                    return Err("Dossiers inchangés.");
                }
                verify()?;
                persist(&path, &db)?;
                format!("{msg}\r\n")
            }
            _ => return Err(INPUT),
        };
        verify()?;
        Ok((message + &render(&db, &settings.preferences), entry))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    const HOME: &str = "https://glpi.invalid/support/";
    fn fixture() -> Value {
        serde_json::from_str(include_str!("../../../parity/dossiers.json")).unwrap()
    }
    #[test]
    fn dossiers_open_close_and_order_match_original() {
        let mut db = Library::new();
        let data = fixture();
        for change in data["changes"].as_array().unwrap() {
            let id = change["id"].as_u64().unwrap();
            let item = db.entry(id).or_insert_with(|| Copy::reference(id));
            item.title = title(&format!("\tPoste {id}\n"));
            assert_eq!(change["title"], item.title);
            assert_eq!(change["key"], key(HOME, id));
            activate(&mut db, id).unwrap();
            assert_eq!(
                json!(
                    ordered(&db)
                        .iter()
                        .map(|&n| key(HOME, n))
                        .collect::<Vec<_>>()
                ),
                change["opened"]
            );
            let active = db
                .iter()
                .filter(|(_, r)| r.tab.as_ref().is_some_and(|t| t.active))
                .map(|(&n, _)| key(HOME, n))
                .collect::<Vec<_>>();
            assert_eq!(active.len(), 1);
            assert_eq!(change["active"], active[0]);
        }
        let current = db.get_mut(&14).unwrap();
        current.note = "Privé".into();
        current.draft = "Texte".into();
        close(&mut db, 14);
        assert!(db[&13].tab.as_ref().unwrap().active);
        assert_eq!((&db[&14].note[..], &db[&14].draft[..]), ("Privé", "Texte"));
        assert_eq!(db.len(), 14);
        for id in 1..=5 {
            db.get_mut(&id).unwrap().queue = Some(id % 3);
        }
        for action in data["moves"].as_array().unwrap() {
            move_one(
                &mut db,
                HOME,
                action["id"].as_u64().unwrap(),
                action["dir"].as_i64().unwrap() as i32,
            )
            .unwrap();
            assert_eq!(
                json!((1..=6).map(|id| db[&id].queue).collect::<Vec<_>>()),
                action["order"]
            );
        }
    }
    #[test]
    fn dossiers_preferences_bounds_and_duplicates() {
        let data = fixture();
        assert_eq!(json!(Preferences::default()), data["standard"]);
        let mut p = Preferences {
            active_workspace: " personal ".into(),
            default_section: " overview ".into(),
            favorite_sections: vec!["dates".into(), " dates ".into(), "Dates".into()],
            section_order: vec!["b".into(), " a ".into(), "b".into()],
            day_scope: 8,
            day_search: " VPN ".into(),
            day_selected_key: " dossier ".into(),
            desktop_reminders: false,
            group_timeline_by_day: false,
        };
        p.validate().unwrap();
        assert_eq!(json!(p), data["prefs"]);
        p.favorite_sections = (0..61).map(|i| i.to_string()).collect();
        assert_eq!(p.validate(), Err(TOO_MANY));
        p.favorite_sections.clear();
        p.default_section = "😀".repeat(151);
        assert_eq!(p.validate(), Err(PREF));
        p.default_section = "a\tb".into();
        assert_eq!(p.validate(), Err(PREF));
    }
    #[test]
    fn dossiers_add_validated_rows_is_atomic() {
        let mut run = Run::default();
        run.titles_only();
        let headers = ["ID".to_string(), "Titre".to_string()];
        let rows = vec![
            vec!["7".into(), "Écran".into()],
            vec!["42".into(), "Poste".into()],
        ];
        for _ in 0..2 {
            run.page(&headers, &rows, Some(2), false).unwrap();
        }
        let mut db = Library::new();
        assert!(add(&mut db, &run, "7,43").is_err());
        assert!(db.is_empty());
        assert_eq!(add(&mut db, &run, "42,7,7"), Ok(2));
        db.get_mut(&7).unwrap().draft = "Texte".into();
        assert_eq!(add(&mut db, &run, "42,7"), Ok(0));
        assert_eq!(db[&7].draft, "Texte");
        assert_eq!(db[&42].queue, Some(0));
        assert_eq!(db[&7].queue, Some(1));
    }
}
