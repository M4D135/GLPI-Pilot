//! User-scoped encrypted recovery points. Never replace the cache, advance
//! the synchronization cursor, or bypass the ordinary outbox.
use super::*;
pub(crate) mod shelf;
use crate::document::hash;
use std::collections::{BTreeMap, BTreeSet};
use std::fmt::Write as _;
const MISSING: &str = "Aucune sauvegarde de ce nom pour le registre et le site ouverts.";
const STALE: &str = "Le contenu ou les réglages ont changé. Recommencez l’aperçu.";
const MAX: usize = 12;
pub(crate) fn help(op: usize) -> &'static str {
    match op {
        37 => {
            "Lister les sauvegardes locales des contributions et des deux profils de chat de ce site."
        }
        38 => {
            "Créer une sauvegarde locale chiffrée. Les copies de tickets, les identifiants de connexion et les réglages de sécurité sont exclus."
        }
        39 => {
            "Nom exact de la sauvegarde. Affiche les différences et le code de reprise sans modifier le registre."
        }
        40 => {
            "Nom ; code de reprise ; catégories séparées par une virgule. Par défaut manquants. Autres choix • retirés, modifiés. Les changements proposés restent en attente de publication."
        }
        _ => {
            "Nom ; code de reprise. Rétablir uniquement les deux profils de chat et le contexte commun sur ce poste."
        }
    }
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Archive {
    version: u8,
    site: String,
    register: String,
    name: String,
    created: String,
    items: Vec<Item>,
    excluded: usize,
    settings: chat::Chat,
}
#[derive(Default)]
struct Plan<'a> {
    missing: Vec<&'a Item>,
    deleted: Vec<&'a Item>,
    changed: Vec<&'a Item>,
    same: usize,
    blocked: usize,
    unknown: usize,
}
fn validate_name(s: &str) -> bool {
    s.strip_prefix("equipe-")
        .and_then(|v| v.strip_suffix(".v1"))
        .is_some_and(team::identifier)
}
fn effective(cache: &Cache) -> BTreeMap<&str, &Item> {
    cache
        .items
        .values()
        .chain(cache.pending.values().map(|p| &p.item))
        .map(|item| (item.id.as_str(), item))
        .collect()
}
fn plan<'a>(cache: &Cache, archive: &'a Archive) -> Plan<'a> {
    let mut list = Plan::default();
    for x in &archive.items {
        let id = &x.id;
        let old = cache.items.get(id);
        if !x.writable() || x.deleted || x.validate().is_err() {
            list.unknown += 1
        } else if cache.conflicts.contains_key(id) || cache.pending.contains_key(id) {
            list.blocked += 1
        } else if let Some(y) = old {
            if !y.writable() || x.kind != y.kind || y.validate().is_err() {
                list.blocked += 1
            } else if y.deleted {
                list.deleted.push(x)
            } else if x.same(y) {
                list.same += 1
            } else {
                list.changed.push(x)
            }
        } else {
            list.missing.push(x)
        }
    }
    list
}
impl<'a> Plan<'a> {
    fn groups(&self) -> [(&'static str, &[&'a Item]); 3] {
        [
            ("manquants", &self.missing),
            ("retirés", &self.deleted),
            ("modifiés", &self.changed),
        ]
    }
    fn select(&self, choices: &str) -> Result<Vec<&'a Item>> {
        let mut selected = vec![];
        let mut seen = BTreeSet::new();
        let mask = if choices.is_empty() {
            "manquants"
        } else {
            choices
        };
        for name in mask.split(',').map(str::trim) {
            if !seen.insert(name) {
                return Err(INVALID);
            }
            let (_, rows) = self
                .groups()
                .into_iter()
                .find(|(k, _)| *k == name)
                .ok_or(INVALID)?;
            selected.extend_from_slice(rows);
        }
        if selected.is_empty() {
            return Err("Aucune contribution admissible dans les catégories choisies.");
        }
        Ok(selected)
    }
}
impl Store {
    fn archive_files(&self) -> Result<Vec<(String, u64)>> {
        let mut files = vec![];
        for entry in fs::read_dir(&self.root).map_err(|_| IO)? {
            let entry = entry.map_err(|_| IO)?;
            if let Some(name) = entry.file_name().to_str()
                && validate_name(name)
                && entry.file_type().map_err(|_| IO)?.is_file()
            {
                files.push((name.to_owned(), entry.metadata().map_err(|_| IO)?.len()));
            }
        }
        files.sort();
        Ok(files)
    }
    fn recoverable(&self, role: Role, name: &str) -> Result<Archive> {
        require(role, true)?;
        if !validate_name(name) {
            return Err(MISSING);
        }
        let record: Archive = decode(&self.root.join(name))?;
        let mut ids = BTreeSet::new();
        if record.version != 1
            || record.name != name
            || record.site != self.data.site
            || record.register != self.data.cache.identity
            || chrono::DateTime::parse_from_rfc3339(&record.created).is_err()
            || record.items.iter().any(|v| !ids.insert(&v.id))
        {
            return Err(MISSING);
        }
        Ok(record)
    }
    fn list_archives(&self, role: Role) -> Result<String> {
        require(role, true)?;
        let files = self.archive_files()?;
        let mut text = format!(
            "{} sauvegarde(s) de ce site. Une copie de sécurité précède chaque reprise. Aucune suppression automatique.",
            files.len()
        );
        if files.len() >= MAX {
            text.push_str("\r\nAu moins douze copies enregistrées. Vérifiez la place disponible avant une nouvelle copie.")
        }
        let mut lines = vec![];
        for (name, size) in files {
            let line = match self.recoverable(role, &name) {
                Ok(saved) => format!(
                    "{} • {name} • {} contributions • {size} octets",
                    saved.created,
                    saved.items.len()
                ),
                Err(_) => format!("Indisponible ou autre registre • {name}"),
            };
            lines.push(line)
        }
        lines.sort();
        for line in lines.iter().rev() {
            write!(text, "\r\n{line}").unwrap()
        }
        Ok(text)
    }
    fn archive(&self, role: Role, guard: &impl Fn() -> bool) -> Result<String> {
        require(role, true)?;

        let name = format!("equipe-{}.v1", team::guid()?);
        let all = effective(&self.data.cache);
        let items = all
            .values()
            .copied()
            .filter(|v| !v.deleted && v.writable() && v.validate().is_ok())
            .cloned()
            .collect::<Vec<_>>();
        let archive = Archive {
            version: 1,
            site: self.data.site.clone(),
            register: self.data.cache.identity.clone(),
            name: name.clone(),
            created: team::stamp(),
            excluded: all.len() - items.len(),
            items,
            settings: self.chat(role)?,
        };
        let data = sealed(&archive)?;
        if data.len() > 16 * 1024 * 1024 {
            return Err(INVALID);
        }
        let path = self.root.join(&name);
        team::write_checked(&path, &data, false, || {
            if guard() { Ok(()) } else { Err(STALE) }
        })?;
        if team::read(&path, 16 * 1024 * 1024)? != data
            || self.recoverable(role, &name)?.items.len() != archive.items.len()
        {
            return Err(IO);
        }
        Ok(name)
    }
    fn preview_code(&self, copy: &Archive, role: Role) -> Result<String> {
        let form = self.chat(role)?.form();
        let bytes = serde_json::to_vec(&(copy, self.data.revision, &self.data.cache, form))
            .map_err(|_| INVALID)?;
        Ok(hash(bytes)[..16].to_owned())
    }
    fn preview_archive(&self, role: Role, name: &str) -> Result<String> {
        let copy = self.recoverable(role, name)?;
        let p = plan(&self.data.cache, &copy);
        let key = self.preview_code(&copy, role)?;
        let mut text = format!(
            "{name};{key}\r\n{} • profils de chat inclus • {} exclus à la création\r\n{} identiques • {} bloqués (conflit, type ou en attente) • {} inconnus",
            copy.created, copy.excluded, p.same, p.blocked, p.unknown
        );
        for (label, items) in p.groups() {
            write!(
                text,
                "\r\n{} {label} • 50 premiers titres au maximum",
                items.len()
            )
            .unwrap();
            for x in items.iter().take(50) {
                let title = x.title.replace(char::is_control, " ");
                write!(text, "\r\n{} • {} • {title}", x.id, x.kind).unwrap()
            }
        }
        Ok(text)
    }

    fn restore_items(&mut self, chosen: &[&Item], guard: &impl Fn() -> bool) -> Result<()> {
        if self.data.cache.identity.is_empty() {
            return Err("Associez le registre d’origine.");
        }
        let mut checked = Cache::default();
        checked.pending.clone_from(&self.data.cache.pending);
        for original in chosen {
            let mut item = (*original).clone();
            let current = self.data.cache.items.get(&item.id);
            item.fresh_from(current)?;
            checked.stage(item.change()?)?;
        }
        let rev = self.data.revision;
        let next = rev.checked_add(1).ok_or(INVALID)?;
        let old = std::mem::replace(&mut self.data.cache.pending, checked.pending);
        self.data.revision = next;
        let result = sealed(&self.data).and_then(|bytes| {
            if bytes.len() > 16 * 1024 * 1024 {
                return Err(INVALID);
            }
            team::write_checked(&self.root.join("workspace.v1"), &bytes, true, || {
                if guard() { Ok(()) } else { Err(STALE) }
            })
        });
        if result.is_err() {
            self.data.revision = rev;
            self.data.cache.pending = old;
        }
        result
    }
    pub fn recovery(
        &mut self,
        role: Role,
        op: usize,
        input: &str,
        confirm: impl FnOnce(&str) -> bool,
        guard: impl Fn() -> bool,
    ) -> Result<String> {
        require(role, true)?;
        if !guard() {
            return Err(STALE);
        }
        if op == 37 {
            return self.list_archives(role);
        }
        if op == 38 {
            if !confirm(
                "Créer une sauvegarde chiffrée locale des contributions et des deux profils de chat, sans connexion au registre ?",
            ) {
                return Err("Sauvegarde annulée.");
            }
            let name = self.archive(role, &guard)?;
            return self.preview_archive(role, &name);
        }
        if op == 39 {
            return self.preview_archive(role, input);
        }
        let mut fields = input.split(';').map(str::trim);
        let name = fields.next().ok_or(MISSING)?;
        let key = fields.next().ok_or(STALE)?;
        let choices = fields.next().unwrap_or_default();
        if fields.next().is_some() || op == 41 && !choices.is_empty() {
            return Err(INVALID);
        }
        let copy = self.recoverable(role, name)?;
        if key != self.preview_code(&copy, role)? {
            return Err(STALE);
        }
        let check = || {
            if !guard() || self.preview_code(&self.recoverable(role, name)?, role)? != key {
                Err(STALE)
            } else {
                Ok(())
            }
        };
        let (safety, report) = match op {
            40 => {
                let selected = plan(&self.data.cache, &copy).select(choices)?;
                let n = selected.len();
                let categories = if choices.is_empty() {
                    "manquants"
                } else {
                    choices
                };
                if !confirm(&format!(
                    "Sauvegarde du {} • {name}\nPréparer {n} contribution(s) • {categories} ?\nUne copie de sécurité sera créée. Aucun envoi maintenant. Les prochains envois manuels pourront publier les contributions dans le registre d’équipe.",
                    copy.created
                )) {
                    return Err("Reprise annulée.");
                }
                check()?;
                let safety = self.archive(role, &guard)?;
                check()?;
                self.restore_items(&selected, &guard)?;
                (
                    safety,
                    format!(
                        "{n} contribution(s) ajoutée(s) aux changements en attente. Aucun envoi."
                    ),
                )
            }
            41 => {
                let old = self.chat(role)?;
                let next = old.restored(&copy.settings)?;
                if !confirm(&format!(
                    "Rétablir ces profils du {} sur ce poste ? Le contexte commun et les réglages demandeur seront visibles par les demandeurs.\n\n{}",
                    copy.created,
                    next.summary()
                )) {
                    return Err("Reprise annulée.");
                }
                check()?;
                let safety = self.archive(role, &guard)?;
                check()?;
                self.save_chat_if(role, &old, &next, guard)?;
                (safety,"Deux profils locaux rétablis. Les règles de sécurité et les identifiants sont inchangés.".into())
            }
            _ => return Err(INVALID),
        };
        Ok(format!("{report}\r\nCopie de sécurité • {safety}"))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    const HOME: &str = "https://restore.example/";
    const ADMIN: Role = Role::Admin;
    fn fixture() -> Value {
        serde_json::from_str(include_str!("../../../parity/backup.json")).unwrap()
    }
    fn folder() -> PathBuf {
        let dir = std::env::temp_dir().join(format!("glpi-reprise-{}", team::guid().unwrap()));
        std::fs::create_dir(&dir).unwrap();
        dir
    }
    fn items(values: &Value) -> BTreeMap<String, Item> {
        let rows: Vec<Item> = serde_json::from_value(values.clone()).unwrap();
        rows.into_iter().map(|r| (r.id.clone(), r)).collect()
    }
    fn snapshot(plan: Plan<'_>) -> Value {
        let list = |items: Vec<&Item>| items.iter().map(|v| v.id.clone()).collect::<Vec<_>>();
        json!({"missing":list(plan.missing),"deleted":list(plan.deleted),"changed":list(plan.changed),"same":plan.same,"unknown":plan.unknown,"newer":plan.blocked})
    }
    fn seed(store: &mut Store) -> String {
        let j = fixture();
        store.data.cache.identity = "registre".into();
        store.data.cache.items = items(&j["saved"]);
        let name = store.archive(ADMIN, &|| true).unwrap();
        store.data.cache.items = items(&j["current"]);
        for v in store.data.cache.items.values_mut() {
            v.central_revision = 8
        }
        store.save(ADMIN, true).unwrap();
        name
    }
    #[test]
    fn published_sqlite_preview_and_result_after_local_staging() {
        let dir = folder();
        let data = fixture();
        let mut store = Store::open(&dir, HOME, ADMIN).unwrap();
        let name = seed(&mut store);
        let before = store.recoverable(ADMIN, &name).unwrap();
        let p = plan(&store.data.cache, &before);
        assert_eq!(snapshot(p), data["before"]);
        let report = store.preview_archive(ADMIN, &name).unwrap();
        let code = report.lines().next().unwrap();
        let input = format!("{code};manquants,retirés,modifiés");
        assert!(
            store
                .recovery(ADMIN, 40, &input, |_| false, || true)
                .is_err()
        );
        assert_eq!(store.archive_files().unwrap().len(), 1);
        store
            .recovery(ADMIN, 40, &input, |_| true, || true)
            .unwrap();
        assert_eq!(store.archive_files().unwrap().len(), 2);
        assert_eq!(
            store.recovery(ADMIN, 40, &input, |_| true, || true),
            Err(STALE)
        );
        drop(store);
        let store = Store::open(&dir, HOME, ADMIN).unwrap();
        let cache = &store.data.cache;
        assert_eq!(cache.pending.len(), data["restored"]);
        assert_eq!(data["left"], 0);
        assert_eq!(cache.items.len(), 5);
        assert_eq!(plan(cache, &before).blocked, 4);
        for change in cache.pending.values() {
            assert_eq!(
                change.base_revision,
                if cache.items.contains_key(&change.item.id) {
                    8
                } else {
                    0
                }
            )
        }
        let mut projected = Cache::default();
        for (k, v) in effective(cache) {
            projected.items.insert(k.into(), v.clone());
        }
        assert_eq!(
            json!(projected.items.keys().collect::<Vec<_>>()),
            data["ids"]
        );
        assert_eq!(snapshot(plan(&projected, &before)), data["after"]);
        drop(store);
        std::fs::remove_dir_all(dir).unwrap()
    }
    #[test]
    fn selected_missing_only_rollback_before_replace_and_safeguards() {
        let dir = folder();
        let mut store = Store::open(&dir, HOME, ADMIN).unwrap();
        let name = seed(&mut store);
        let copy = store.recoverable(ADMIN, &name).unwrap();
        let p = plan(&store.data.cache, &copy);
        assert_eq!(p.select("").unwrap().len(), 1);
        assert!(p.select("manquants,manquants").is_err());
        assert!(p.select("tous").is_err());
        let chosen = p.select("modifiés").unwrap();
        let revision = store.data.revision;
        let old = std::fs::read(store.root.join("workspace.v1")).unwrap();
        assert_eq!(store.restore_items(&chosen, &|| false), Err(STALE));
        assert_eq!(store.data.revision, revision);
        assert!(store.data.cache.pending.is_empty());
        assert_eq!(old, std::fs::read(store.root.join("workspace.v1")).unwrap());
        for v in chosen {
            store.data.cache.conflicts.insert(v.id.clone(), v.clone());
        }
        let p = plan(&store.data.cache, &copy);
        assert_eq!(p.blocked, 2);
        assert!(p.select("modifiés").is_err());
        let report = store.preview_archive(ADMIN, &name).unwrap();
        store
            .recovery(ADMIN, 40, report.lines().next().unwrap(), |_| true, || true)
            .unwrap();
        assert_eq!(store.data.cache.pending.len(), 1);
        assert_eq!(store.data.cache.conflicts.len(), 2);
        drop(store);
        std::fs::remove_dir_all(dir).unwrap()
    }
    #[test]
    fn stale_settings_domains_roles_and_tampered_backup() {
        let dir = folder();
        let mut store = Store::open(&dir, HOME, ADMIN).unwrap();
        for role in [Role::User, Role::Tech] {
            for op in 37..=41 {
                assert!(store.recovery(role, op, "", |_| true, || true).is_err())
            }
        }
        assert!(store.archive(ADMIN, &|| false).is_err());
        assert!(store.archive_files().unwrap().is_empty());
        let name = seed(&mut store);
        let path = store.root.join(&name);
        let mut encrypted = std::fs::read(&path).unwrap();
        assert!(!encrypted.windows(7).any(|w| w == b"Exemple"));
        assert!(store.list_archives(ADMIN).unwrap().contains(&name));
        let p = store.preview_archive(ADMIN, &name).unwrap();
        assert!(store.preview_archive(ADMIN, "../equipe-0.v1").is_err());
        let old = store.chat(ADMIN).unwrap();
        let next = old
            .edit(r#"{"revision":1,"name":"Fictif","context":"Privé","rules":"Exercice"}"#)
            .unwrap();
        store.save_chat(ADMIN, &old, &next).unwrap();
        assert_eq!(
            store.recovery(ADMIN, 41, p.lines().next().unwrap(), |_| true, || true),
            Err(STALE)
        );
        let p = store.preview_archive(ADMIN, &name).unwrap();
        let code = p.lines().next().unwrap();
        store.recovery(ADMIN, 41, code, |_| true, || true).unwrap();
        let restored: Value = serde_json::from_str(&store.chat(ADMIN).unwrap().form()).unwrap();
        assert_eq!(restored["revision"], 3);
        assert_eq!(restored["technical"]["name"], "Chat technique");
        assert!(store.data.cache.pending.is_empty());
        store.data.cache.identity = "autre".into();
        assert_eq!(store.preview_archive(ADMIN, &name), Err(MISSING));
        store.data.cache.identity = "registre".into();
        encrypted[31] ^= 4;
        std::fs::write(path, encrypted).unwrap();
        assert!(store.preview_archive(ADMIN, &name).is_err());
        drop(store);
        std::fs::remove_dir_all(dir).unwrap()
    }
}
