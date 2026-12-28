//! Explicit GLPI module discovery and paged archives, separate from tickets.
//! A partial module never silently becomes a complete inventory.
use super::{Store, decode, require, sealed};
use crate::{
    browser::Browser,
    site::Site,
    team::{self, INVALID, IO, Result},
};
use glpi_pilot::permissions::Role;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::collections::{BTreeMap, BTreeSet};
const LISTS: &str = "agreement appliance budget cable cartridgeitem certificate change cluster computer consumableitem contact contract database databaseinstance datacenter document domain enclosure entity group itilcategory itilfollowuptemplate knowbaseitem line location monitor network networkequipment ola passiveequipment pdu peripheral phone printer problem profile project projecttask rack recurrentchange reminder reservationitem rssfeed servicelevel sla software softwarelicense solutiontemplate supplier tasktemplate ticketrecurrent unmanaged user vlan";
const PAGE: &str = include_str!("objects.js");
const FORM: &str =
    "Module, profil ou liste non vérifiable. Ouvrez la liste GLPI sur le site actif.";
const STALE: &str = "La liste GLPI ou sa première page a changé. Choisissez « Recommencer le module » pour enregistrer son nouvel état.";
const DUP: &str = "Identifiant répété entre deux pages. Le lot n’a pas été enregistré.";
const EMPTY: &str = "Aucune archive pour cette sélection.";
pub const ITEMS: &[&str] = &[
    "Objets • modules disponibles",
    "Objets • ouvrir la liste ou la fiche",
    "Objets • archiver la page affichée",
    "Objets • état des archives",
    "Objets • rechercher",
    "Objets • exporter en JSONL",
];
pub fn hint(op: usize) -> &'static str {
    match op {
        114 => "Lister les modules reconnus du menu GLPI actuel.",
        115 => "Saisir le module et, pour une fiche, son numéro. Exemple : computer;42",
        116 => {
            "Afficher une liste dans le portail. Saisir son module puis archiver chaque page dans l’ordre. Pour remplacer l’archive, revenir à la première page et écrire computer;recommencer."
        }
        117 => "Afficher les archives du même profil et de la même entité.",
        118 => "Module, texte et décalage facultatifs. Exemples : computer;Paris;0 ou ;écran;50",
        _ => {
            "Module et chemin du nouveau fichier JSONL. Laisser le module vide pour tout exporter. Exemple : computer;C:\\Exports\\postes.jsonl"
        }
    }
}
fn known(key: &str) -> bool {
    LISTS.split_ascii_whitespace().any(|k| k == key)
}
fn id(s: &str) -> bool {
    !s.is_empty() && s.len() <= 20 && !s.starts_with('0') && s.bytes().all(|c| c.is_ascii_digit())
}
pub fn target(site: &Site, key: &str, number: &str) -> Result<String> {
    if !known(key) {
        return Err("Ce module ne possède pas de lecteur de liste GLPI reconnu.");
    }
    let base = format!("{}front/{key}", site.home());
    if number.is_empty() {
        Ok(format!("{base}.php"))
    } else if id(number) {
        Ok(format!("{base}.form.php?id={number}"))
    } else {
        Err("Identifiant GLPI invalide.")
    }
}
const PROFILE: &str = r#"(()=>{
 if (document.querySelector('input[type=password], form#login')) return null;
 const only=s=>{const nodes=document.querySelectorAll(s);return nodes.length===1?nodes[0].value:null};
 return [only('[name=newprofile],[name=profiles_id]'),only('[name=active_entity]')];
})()"#;
pub fn context(b: &Browser) -> Result<String> {
    let [profile, entity]: [String; 2] =
        serde_json::from_value(b.read_objects(PROFILE.into()).ok_or(FORM)?).map_err(|_| FORM)?;
    if !id(&profile) || !(entity == "0" || id(&entity)) {
        return Err(FORM);
    }
    Ok(format!(
        "{:x}",
        Sha256::digest(format!("{}#{profile}/{entity}", b.site.home()))
    ))
}
pub fn catalog(b: &Browser) -> Result<Vec<(String, String)>> {
    let input=b.read_objects(r#"[...document.querySelectorAll('nav a[href],aside a[href],header a[href],#menu_all a[href],#c_menu a[href],#c_ssmenu1 a[href],#c_ssmenu2 a[href],#menu a[href],.main-menu a[href]')]
 .map(a=>[a.href,(a.getAttribute('aria-label')||a.textContent||a.title||'').replace(/\s+/g,' ').trim().slice(0,200)])"#.into()).ok_or(FORM)?;
    let links: Vec<[String; 2]> = serde_json::from_value(input).map_err(|_| FORM)?;
    let mut seen = BTreeSet::new();
    let mut found = Vec::new();
    for [url, label] in links {
        if let Some(key) = url
            .strip_prefix(b.site.home())
            .and_then(|s| s.strip_prefix("front/"))
            .and_then(|s| s.strip_suffix(".php"))
            && known(key)
            && seen.insert(key.to_owned())
        {
            let label = if label.is_empty() {
                key.to_owned()
            } else {
                label
            };
            found.push((key.to_owned(), label));
        }
    }
    found.sort_by_key(|(_, label)| label.to_lowercase());
    Ok(found)
}
#[derive(Serialize, Deserialize, Clone, PartialEq, Eq)]
#[serde(deny_unknown_fields, rename_all = "PascalCase")]
struct Row {
    id: String,
    title: String,
    cells: Vec<String>,
}
#[derive(Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields, rename_all = "PascalCase")]
pub struct Page {
    start: usize,
    total: usize,
    page_size: usize,
    scope: String,
    headers: Vec<String>,
    rows: Vec<Row>,
}
pub fn read(b: &Browser, key: &str) -> Result<Page> {
    let args = json!({"key":key,"baseUrl":target(&b.site,key,"")?,"includeFields":false});
    let value = b.read_objects(format!("({PAGE})({args})")).ok_or(FORM)?;
    serde_json::from_value(value).map_err(|_| FORM)
}
#[derive(Serialize, Deserialize, Clone)]
#[serde(deny_unknown_fields)]
struct Module {
    total: usize,
    scope: String,
    headers: Vec<String>,
    rows: Vec<Row>,
    observed_at: String,
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Book {
    key: String,
    modules: BTreeMap<String, Module>,
}
fn valid_rows(headers: &[String], rows: &[Row]) -> Result<()> {
    if headers.is_empty()
        || headers.len() > 500
        || headers.iter().any(|h| h.trim().is_empty())
        || rows
            .iter()
            .any(|r| !id(&r.id) || r.cells.len() != headers.len())
    {
        return Err(FORM);
    }
    if rows.iter().map(|r| &r.id).collect::<BTreeSet<_>>().len() != rows.len() {
        return Err(DUP);
    }
    Ok(())
}
impl Book {
    fn new(key: &str) -> Self {
        Self {
            key: key.into(),
            modules: BTreeMap::new(),
        }
    }
    fn validate(&self, key: &str) -> Result<()> {
        if self.key != key {
            return Err(INVALID);
        }
        for (k, m) in &self.modules {
            if !known(k) || m.scope.is_empty() || m.rows.len() > m.total {
                return Err(INVALID);
            }
            valid_rows(&m.headers, &m.rows)?;
        }
        Ok(())
    }
    pub fn record(&mut self, key: &str, page: Page, restart: bool) -> Result<()> {
        let Page {
            start,
            total,
            page_size,
            scope,
            headers,
            rows,
        } = page;
        if !known(key)
            || page_size == 0
            || start > total
            || scope.is_empty()
            || rows.len() != page_size.min(total - start)
            || (restart && start != 0)
            || (start != 0 && rows.is_empty())
        {
            return Err(FORM);
        }
        valid_rows(&headers, &rows)?;
        let signature = format!("{:x}", Sha256::digest(scope));
        let now = chrono::DateTime::<chrono::Utc>::from(std::time::SystemTime::now()).to_rfc3339();
        if start == 0 {
            if self.modules.contains_key(key) && !restart {
                return Err(STALE);
            }
            self.modules.insert(
                key.into(),
                Module {
                    rows,
                    headers,
                    scope: signature,
                    total,
                    observed_at: now,
                },
            );
        } else {
            let old = self
                .modules
                .get_mut(key)
                .ok_or("Archivez d’abord la première page.")?;
            if old.scope != signature
                || old.total != total
                || old.headers != headers
                || old.rows.len() != start
            {
                return Err(STALE);
            }
            let incoming: BTreeSet<_> = rows.iter().map(|r| &r.id).collect();
            if old.rows.iter().any(|r| incoming.contains(&r.id)) {
                return Err(DUP);
            }
            old.rows.extend(rows);
            old.observed_at = now;
        }
        Ok(())
    }
    pub fn status(&self) -> String {
        if self.modules.is_empty() {
            return EMPTY.into();
        }
        self.modules
            .iter()
            .map(|(key, m)| {
                format!(
                    "{key} • {}/{} • {} • {}",
                    m.rows.len(),
                    m.total,
                    if m.rows.len() == m.total {
                        "complet"
                    } else {
                        "en cours"
                    },
                    m.observed_at
                )
            })
            .collect::<Vec<_>>()
            .join("\r\n")
    }
    fn matches<'a>(
        &'a self,
        module: &str,
        q: &str,
        offset: usize,
    ) -> Vec<(&'a String, &'a Module, &'a Row)> {
        let q = q.to_ascii_lowercase();
        let mut found = Vec::new();
        for (key, m) in &self.modules {
            if !module.is_empty() && key != module {
                continue;
            }
            for r in &m.rows {
                if q.is_empty()
                    || r.id == q
                    || r.title.to_ascii_lowercase().contains(&q)
                    || r.cells.iter().any(|s| s.to_ascii_lowercase().contains(&q))
                {
                    found.push((key, m, r))
                }
            }
        }
        found.sort_unstable_by_key(|(k, _, r)| (*k, r.id.len(), &r.id));
        found.into_iter().skip(offset).take(51).collect()
    }
    pub fn search(&self, raw: &str) -> Result<String> {
        let mut args = raw.splitn(3, ';');
        let module = args.next().unwrap_or("").trim();
        let query = args.next().unwrap_or("").trim();
        let offset = match args.next().unwrap_or("").trim() {
            "" => 0,
            s => s.parse::<usize>().map_err(|_| hint(118))?,
        };
        if (!module.is_empty() && !known(module))
            || query.encode_utf16().count() > 300
            || offset > 2147483596
        {
            return Err(hint(118));
        }
        let found = self.matches(module, query, offset);
        if found.is_empty() {
            return Ok(EMPTY.into());
        }
        let mut lines = Vec::new();
        for (k, m, r) in found.iter().take(50) {
            let mut budget = 24000;
            let mut line = format!("{k} #{} • {}", r.id, r.title);
            for (h, v) in m.headers.iter().zip(&r.cells) {
                let item = format!("\r\n{h} • {v}");
                let length = item.encode_utf16().count();
                if length > budget {
                    line.push_str("\r\n…");
                    break;
                }
                line.push_str(&item);
                budget -= length;
            }
            lines.push(line);
        }
        if found.len() > 50 {
            lines.push(format!("Suite • {module};{query};{}", offset + 50))
        }
        Ok(lines.join("\r\n\r\n"))
    }
    pub fn export(&self, home: &str, module: &str) -> Result<(Vec<u8>, usize)> {
        if !module.is_empty() && !known(module) {
            return Err(hint(119));
        }
        let mut bytes = Vec::new();
        let mut push = |v: Value| -> Result<()> {
            serde_json::to_writer(&mut bytes, &v).map_err(|_| INVALID)?;
            bytes.push(b'\n');
            Ok(())
        };
        push(
            json!({"kind":"glpi-object-archive","version":1,"installation":home.trim_end_matches('/')}),
        )?;
        let selected = || {
            self.modules
                .iter()
                .filter(|(k, _)| module.is_empty() || **k == module)
        };
        for (key, m) in selected() {
            push(
                json!({"kind":"module","module":key,"archived":m.rows.len(),"expected":m.total,"complete":m.rows.len()==m.total,"observedAt":m.observed_at,"headers":m.headers}),
            )?;
        }
        let mut count = 0;
        for (key, m) in selected() {
            let mut rows: Vec<_> = m.rows.iter().collect();
            rows.sort_unstable_by_key(|r| &r.id);
            for r in rows {
                push(
                    json!({"kind":"object","module":key,"id":r.id,"title":r.title,"cells":r.cells,"fields":{}}),
                )?;
                count += 1;
            }
        }
        if count == 0 {
            return Err(EMPTY);
        }
        Ok((bytes, count))
    }
}
impl Store {
    pub fn objects(&self, role: Role, key: &str) -> Result<Book> {
        require(role, false)?;
        if key.len() != 64 || !key.bytes().all(|c| c.is_ascii_hexdigit()) {
            return Err(INVALID);
        }
        let p = self.root.join(format!("objects-{key}.v1"));
        let book = if p.try_exists().map_err(|_| IO)? {
            decode(&p)?
        } else {
            Book::new(key)
        };
        book.validate(key)?;
        Ok(book)
    }
    pub fn save_objects(
        &self,
        role: Role,
        book: &Book,
        key: &str,
        check: impl FnOnce() -> Result<()>,
    ) -> Result<()> {
        require(role, false)?;
        if key.len() != 64 || !key.bytes().all(|c| c.is_ascii_hexdigit()) {
            return Err(INVALID);
        }
        book.validate(key)?;
        let p = self.root.join(format!("objects-{key}.v1"));
        let bytes = sealed(book)?;
        if bytes.len() > 16 * 1024 * 1024 {
            return Err("Archive trop volumineuse. Aucune page ajoutée.");
        }
        team::write_checked(&p, &bytes, p.try_exists().map_err(|_| IO)?, check)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn sample(start: usize) -> Page {
        let rows = (1..=53)
            .rev()
            .skip(start)
            .take(30)
            .map(|id| Row {
                title: format!("Poste {id}"),
                id: id.to_string(),
                cells: vec![
                    format!("Poste {id}"),
                    if id % 2 == 0 { "Évry" } else { "Nantes" }.into(),
                ],
            })
            .collect();
        Page {
            start,
            total: 53,
            page_size: 30,
            scope: "A".into(),
            headers: vec!["Nom".into(), "Ville".into()],
            rows,
        }
    }
    #[test]
    fn objects_urls_and_reference_631() {
        let fixture: Value =
            serde_json::from_str(include_str!("../../../parity/objects.json")).unwrap();
        let site = Site::parse("https://glpi.invalid/support").unwrap();
        assert_eq!(LISTS.split_whitespace().count(), 54);
        for c in fixture["urls"].as_array().unwrap() {
            let key = c["key"].as_str().unwrap();
            assert_eq!(target(&site, key, "").unwrap_or_default(), c["url"]);
        }
        let mut book = Book::new("one");
        let summary = |book: &Book| {
            book.modules.iter().map(|(key,m)|json!({"Module":key,"Records":m.rows.len(),"Expected":m.total,"Complete":m.rows.len()==m.total})).collect::<Vec<_>>()
        };
        book.record("computer", sample(0), false).unwrap();
        assert_eq!(json!(summary(&book)), fixture["partial"]);
        let mut bad = sample(30);
        bad.rows[0] = sample(0).rows[0].clone();
        assert_eq!(
            book.record("computer", bad, false).unwrap_err(),
            fixture["duplicate"]
        );
        assert_eq!(json!(summary(&book)), fixture["unchanged"]);
        book.record("computer", sample(30), false).unwrap();
        book.record(
            "monitor",
            Page {
                total: 1,
                rows: vec![Row {
                    id: "31".into(),
                    title: "Écran".into(),
                    cells: vec!["Écran".into(), "Tours".into()],
                }],
                ..sample(0)
            },
            false,
        )
        .unwrap();
        assert_eq!(json!(summary(&book)), fixture["full"]);
        for c in fixture["searches"].as_array().unwrap() {
            let ids = book
                .matches(
                    c["module"].as_str().unwrap(),
                    c["query"].as_str().unwrap(),
                    c["offset"].as_u64().unwrap() as usize,
                )
                .into_iter()
                .map(|(k, _, r)| format!("{k}#{}", r.id))
                .collect::<Vec<_>>();
            assert_eq!(json!(ids), c["ids"]);
        }
        assert!(book.search(";;0").unwrap().contains("Suite • ;;50"));
        let (data, count) = book.export(site.home(), "").unwrap();
        assert_eq!(count as u64, fixture["count"]);
        let lines = std::str::from_utf8(&data)
            .unwrap()
            .lines()
            .map(|line| {
                let mut v: Value = serde_json::from_str(line).unwrap();
                v.as_object_mut().unwrap().remove("observedAt");
                v
            })
            .collect::<Vec<_>>();
        assert_eq!(json!(lines), fixture["sample"]);
    }
    #[test]
    fn objects_stale_discontinuous_or_untrusted_pages_do_not_replace() {
        let mut book = Book::new("one");
        assert!(book.record("computer", sample(30), false).is_err());
        book.record("computer", sample(0), false).unwrap();
        let before = book.status();
        for p in [
            sample(0),
            sample(31),
            Page {
                scope: "B".into(),
                ..sample(30)
            },
            Page {
                total: 54,
                ..sample(30)
            },
            Page {
                rows: vec![],
                ..sample(30)
            },
        ] {
            assert!(book.record("computer", p, false).is_err());
            assert_eq!(before, book.status());
        }
        let mut p = sample(0);
        p.rows[1].id = "02".into();
        assert!(book.record("computer", p, true).is_err());
        assert_eq!(before, book.status());
        assert!(book.validate("two").is_err());
        assert!(book.search("computer;;-1").is_err());
        assert!(book.export("https://glpi.invalid/", "user").is_err());
        for id in [
            "0",
            "-1",
            "1&update",
            "01",
            "１２",
            "1#x",
            "123456789012345678901",
        ] {
            assert!(
                target(
                    &Site::parse("https://glpi.invalid/").unwrap(),
                    "computer",
                    id
                )
                .is_err()
            );
        }
    }
}
