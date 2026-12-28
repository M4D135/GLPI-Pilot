//! Source-only portable patches, compatible with the 6.3.1 reader.
//! Workstation-only settings, including the schedule, never enter that format.
use super::*;
const MAX: usize = 4 * 1024 * 1024;
const INVALID_PATCH: &str = "Configuration non reconnue. Seul un fichier 6.3.1 limité aux sources HTTPS et aux plafonds de pagination est accepté.";
const OLD: &str = "Version locale absente ou remplacée depuis l’aperçu.";
const LIMIT: u64 = 30;
const SCHEMA: &str = "glpi-pilot.configuration";
const COMPATIBLE: &str = "6.3.1";
#[derive(Serialize, Deserialize)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct Envelope {
    schema: String,
    schema_version: u32,
    app_version: String,
    settings: Portable,
}
#[derive(Serialize, Deserialize)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct Portable {
    sources: Vec<Row>,
}
#[derive(Serialize, Deserialize)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct Row {
    id: String,
    name: String,
    url: String,
    browser: String,
    mode: String,
    included_in_campaign: bool,
    acquisition: Fields,
}
#[derive(Serialize, Deserialize)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct Fields {
    max_pages: String,
    max_rows: String,
    expected_total: String,
}
impl TryFrom<Row> for Source {
    type Error = &'static str;
    fn try_from(v: Row) -> Result<Self> {
        if v.browser != "msedge" || v.mode != "pagination" || home(&v.url)? != v.url {
            return Err(INVALID_PATCH);
        }
        let a = v.acquisition;
        let limits = Limits::parse(&[&a.max_pages, &a.max_rows, &a.expected_total])?;
        if limits.pages > 10_000 {
            return Err(INVALID_PATCH);
        }
        Ok(Self {
            included: v.included_in_campaign,
            id: v.id,
            home: v.url,
            name: v.name,
            limits,
        })
    }
}
impl Catalog {
    pub fn private_form(&self) -> Result<String> {
        serde_json::to_string(self).map_err(|_| INVALID_SOURCE)
    }
    pub fn local_change(&self, s: &str) -> Result<Change> {
        if s.len() > MAX {
            return Err(INVALID_SOURCE);
        }
        let mut next: Self = serde_json::from_str(s).map_err(|_| INVALID_SOURCE)?;
        if next.revision != self.revision {
            return Err(CHANGED);
        }
        next.automation = next.automation.normalize()?;
        next.selected.clear();
        self.plan(
            next,
            "Réglages du poste • la source active sera désélectionnée.",
        )
    }
    pub fn export(&self) -> Result<Vec<u8>> {
        self.validate()?;
        let mut rows = Vec::new();
        for v in &self.items {
            if v.limits.pages > 10_000 {
                return Err(INVALID_PATCH);
            }
            rows.push(Row {
                id: v.id.clone(),
                name: v.name.clone(),
                url: v.home.clone(),
                browser: "msedge".into(),
                mode: "pagination".into(),
                included_in_campaign: v.included,
                acquisition: Fields {
                    max_pages: v.limits.pages.to_string(),
                    max_rows: v.limits.rows.to_string(),
                    expected_total: v.limits.expected.map(|n| n.to_string()).unwrap_or_default(),
                },
            })
        }
        let doc = Envelope {
            schema: SCHEMA.into(),
            app_version: COMPATIBLE.into(),
            schema_version: 1,
            settings: Portable { sources: rows },
        };
        serde_json::to_vec_pretty(&doc).map_err(|_| INVALID_PATCH)
    }
    fn plan(&self, mut next: Self, title: &str) -> Result<Change> {
        next.revision = self.revision.checked_add(1).ok_or(CHANGED)?;
        next.validate()?;
        if next.automation_form()?.encode_utf16().count() > 7950 {
            return Err(INVALID_SOURCE);
        }
        let mut message = format!("{title}\r\nRévision actuelle • {}\r\n", self.revision);
        for old in &self.items {
            match next.source(&old.id) {
                Err(_) => writeln!(message, "Retrait • {} • {}", old.name, old.home),
                Ok(v) if old != v => writeln!(
                    message,
                    "Modification • {} • {} → {} • {}",
                    old.name, old.home, v.name, v.home
                ),
                Ok(_) => continue,
            }
            .unwrap()
        }
        for item in &next.items {
            if self.source(&item.id).is_err() {
                writeln!(message, "Ajout • {} • {}", item.name, item.home).unwrap()
            }
        }
        Ok(Change {
            next,
            prompt: message,
            host: None,
        })
    }
    pub fn portable_change(&self, bytes: &[u8], merge: bool) -> Result<Change> {
        if bytes.len() > MAX {
            return Err(INVALID_PATCH);
        }
        let env: Envelope =
            serde_json::from_slice(bytes.strip_prefix(&[239, 187, 191]).unwrap_or(bytes))
                .map_err(|_| INVALID_PATCH)?;
        if env.schema != SCHEMA
            || env.schema_version != 1
            || env.app_version != COMPATIBLE
            || env.settings.sources.len() > 100
        {
            return Err(INVALID_PATCH);
        }
        let batch = Catalog {
            items: env
                .settings
                .sources
                .into_iter()
                .map(Source::try_from)
                .collect::<Result<Vec<_>>>()?,
            ..Default::default()
        };
        batch.validate()?;
        let mut next = self.clone();
        let mut kept = Vec::new();
        if merge {
            for s in batch.items {
                if let Ok(local) = next.source(&s.id) {
                    if local != &s {
                        kept.push(format!(
                            "{} • {} conservé au lieu de {} • {}",
                            local.name, local.home, s.name, s.home
                        ))
                    }
                } else {
                    next.items.push(s)
                }
            }
        } else {
            next.items = batch.items
        }
        next.selected.clear();
        let mut plan = self.plan(
            next,
            if merge {
                "Fusion des sources • priorité aux identifiants locaux."
            } else {
                "Remplacement de la liste complète des sources."
            },
        )?;
        for conflict in kept {
            writeln!(plan.prompt, "Conflit • {conflict}").unwrap()
        }
        plan.prompt.push_str(
            "La source active sera désélectionnée. Les horaires locaux restent inchangés.",
        );
        Ok(plan)
    }
}
impl Change {
    pub fn review(&self) -> Result<String> {
        let settings =
            serde_json::to_string_pretty(&self.next.automation).map_err(|_| INVALID_SOURCE)?;
        Ok(format!(
            "{}\r\n\r\n{}\r\n\r\nPlanification après application\r\n{}",
            self.prompt.replace("\r\n", "\n").replace('\n', "\r\n"),
            self.next.list(),
            settings.replace('\n', "\r\n")
        ))
    }
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Snapshot {
    when: i64,
    catalog: Catalog,
}
fn slot(base: &Path, n: u64) -> PathBuf {
    base.join("sources-versions")
        .join(format!("source-{:02}.v1", n % (LIMIT + 1)))
}
fn snapshot(base: &Path, n: u64) -> Result<Snapshot> {
    team::directory(&base.join("sources-versions"))?;
    let item: Snapshot = decode(&slot(base, n))?;
    item.catalog.validate()?;
    if item.catalog.revision != n {
        return Err(OLD);
    }
    Ok(item)
}
pub(super) fn preserve(base: &Path, before: &Catalog, guard: &impl Fn() -> bool) -> Result<()> {
    if before.revision == 0 {
        return Ok(());
    }
    team::make_local(&base.join("sources-versions"))?;
    let path = slot(base, before.revision);
    let exists = path.try_exists().map_err(|_| IO)?;
    if exists {
        let prior: Snapshot = decode(&path)?;
        if prior.catalog == *before {
            return Ok(());
        }
        if prior.catalog.revision % (LIMIT + 1) != before.revision % (LIMIT + 1)
            || prior
                .catalog
                .revision
                .checked_add(LIMIT + 1)
                .is_none_or(|v| v > before.revision)
        {
            return Err(OLD);
        }
    }
    let bytes = sealed(&Snapshot {
        when: automation::now(),
        catalog: before.clone(),
    })?;
    team::write_checked(&path, &bytes, exists, || {
        if guard() { Ok(()) } else { Err(CHANGED) }
    })
}
pub fn versions(base: &Path, role: Role, c: &Catalog) -> Result<String> {
    require(role, false)?;
    let mut list = String::new();
    let mut n = 0;
    for rev in (c.revision.saturating_sub(LIMIT).max(1)..c.revision).rev() {
        let path = slot(base, rev);
        if !path.try_exists().map_err(|_| IO)? {
            continue;
        }
        let entry = snapshot(base, rev)?;
        let bytes = path.symlink_metadata().map_err(|_| IO)?.len();
        write!(
            list,
            "\r\n{} • {} octets • {} sources • révision {rev}",
            crate::schedule::show(entry.when),
            bytes,
            entry.catalog.items.len()
        )
        .unwrap();
        n += 1;
    }
    Ok(format!(
        "Versions locales • {n} sur 30 • révision actuelle {}{list}",
        c.revision
    ))
}
pub fn restore(base: &Path, role: Role, c: &Catalog, n: u64) -> Result<Change> {
    require(role, false)?;
    if n == 0 || n >= c.revision || c.revision - n > LIMIT {
        return Err(OLD);
    }
    let mut prior = snapshot(base, n)?.catalog;
    prior.selected.clear();
    c.plan(prior,&format!("Restaurer la révision {n} des sources et horaires. La source active sera désélectionnée."))
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    fn fixture() -> Value {
        serde_json::from_str(include_str!("../../../../parity/transfer.json")).unwrap()
    }
    fn view(c: &Catalog) -> Value {
        json!({"ActiveSourceId":c.selected,"IntervalMinutes":json!(c.automation)["intervalMinutes"],
        "items":c.items.iter().map(|v|json!({"Id":v.id,"Name":v.name,"Url":v.home,"IncludedInCampaign":v.included,
        "MaxPages":v.limits.pages,"MaxRows":v.limits.rows,"ExpectedTotal":v.limits.expected})).collect::<Vec<_>>()})
    }
    #[test]
    fn published_transfer_merge_replace_and_native_readback() {
        let f = fixture();
        assert_eq!(f["parts"], 1);
        let mut policy = json!(automation::Policy::default());
        policy["intervalMinutes"] = 73.into();
        let mut c = Catalog {
            selected: format!("{:032x}", 1),
            automation: serde_json::from_value(policy).unwrap(),
            ..Default::default()
        };
        for (i, (name, url)) in [
            ("Bureau", "https://bureau.example/"),
            ("Ancienne", "https://ancien.example/"),
        ]
        .into_iter()
        .enumerate()
        {
            c.items.push(Source {
                id: format!("{:032x}", i + 1),
                name: name.into(),
                included: true,
                home: url.into(),
                limits: Limits {
                    pages: 20,
                    rows: 120,
                    expected: None,
                },
            })
        }
        assert_eq!(view(&c), f["before"]);
        for case in f["cases"].as_array().unwrap() {
            let input = serde_json::to_vec(&f["data"]).unwrap();
            let merge = case["merge"].as_bool().unwrap();
            let next = c.portable_change(&input, merge).unwrap();
            assert_eq!(view(&next.next), case["applied"]);
            assert_eq!(next.next.automation, c.automation);
            if merge {
                assert!(next.review().unwrap().contains("Conflit"));
                assert!(next.review().unwrap().contains("Terrain"));
            } else {
                let bytes = next.next.export().unwrap();
                assert_eq!(serde_json::from_slice::<Value>(&bytes).unwrap(), f["data"]);
                if let Some(path) = std::env::var_os("GLPI_TRANSFER_TEST_OUT") {
                    team::write(Path::new(&path), &bytes, false).unwrap();
                }
            }
        }
        assert!(c.local_change(&c.private_form().unwrap()).is_ok());
        let mut invalid = json!(c);
        invalid["revision"] = 4.into();
        assert!(c.local_change(&invalid.to_string()).is_err());
    }
    #[test]
    fn transfer_forbidden_fields_duplicate_names_bounds_and_stale_review() {
        let c = Catalog::default();
        for change in 0..10 {
            let mut d = fixture()["data"].clone();
            let first = &mut d["Settings"]["Sources"][0];
            match change {
                0 => first["Url"] = "http://exemple.invalid/".into(),
                1 => first["Url"] = "https://exemple.invalid/?search=1".into(),
                2 => first["ExportFolder"] = "inconnu".into(),
                3 => first["Acquisition"]["MaxPages"] = "10001".into(),
                4 => first["Acquisition"]["ExpectedTotal"] = "121".into(),
                5 => first["Acquisition"]["Unknown"] = "test".into(),
                6 => first["Id"] = format!("{:032x}", 3).into(),
                7 => d["AppVersion"] = "6.4.0".into(),
                8 => d["Settings"]["Automation"] = json!({}),
                _ => d["SchemaVersion"] = 2.into(),
            }
            assert!(
                c.portable_change(d.to_string().as_bytes(), true).is_err(),
                "{change}"
            )
        }
        let doc = fixture()["data"]
            .to_string()
            .replacen("{", "{\"SchemaVersion\":1,", 1);
        assert!(c.portable_change(doc.as_bytes(), true).is_err());
    }
    #[test]
    fn transfer_history_cap_rotation_recovery_and_guard() {
        let dir = std::env::temp_dir().join(format!("glpi-reprise-{}", team::guid().unwrap()));
        let mut c = Catalog::default();
        for i in 0..34 {
            let change = c
                .edit(2, &format!("{i};;Terrain {i}"), "https://terrain.example/")
                .unwrap();
            save(&dir, Role::Tech, &c, &change, || true).unwrap();
            c = load(&dir, Role::Tech).unwrap()
        }
        let list = versions(&dir, Role::Tech, &c).unwrap();
        assert_eq!(json!(list.lines().count() - 1), fixture()["backups"]);
        assert!(list.lines().nth(1).unwrap().ends_with("révision 33"));
        assert!(list.lines().last().unwrap().ends_with("révision 4"));
        assert!(restore(&dir, Role::User, &c, 4).is_err());
        assert!(restore(&dir, Role::Tech, &c, 3).is_err());
        let change = restore(&dir, Role::Tech, &c, 4).unwrap();
        assert_eq!(change.next.items.len(), 4);
        assert_eq!(change.next.revision, 35);
        assert!(save(&dir, Role::Tech, &c, &change, || false).is_err());
        assert!(load(&dir, Role::Tech).unwrap() == c);
        save(&dir, Role::Tech, &c, &change, || true).unwrap();
        assert!(save(&dir, Role::Tech, &c, &change, || true).is_err());
        let after = load(&dir, Role::Tech).unwrap();
        assert_eq!(after.items.len(), 4);
        let copy = slot(&dir, 34);
        let mut data = std::fs::read(&copy).unwrap();
        assert!(!data.windows(7).any(|p| p == b"Terrain"));
        data[4] ^= 1;
        std::fs::write(&copy, data).unwrap();
        assert!(restore(&dir, Role::Tech, &after, 34).is_err());
        std::fs::remove_dir_all(dir).unwrap()
    }
}
