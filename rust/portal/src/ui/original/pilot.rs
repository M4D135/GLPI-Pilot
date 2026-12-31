//! Business settings owned by the Windows application. The page never supplies a file path.
use super::{Host, Local, PROFILE, Role, Value, Window, files, json, metrics, policy, team, work};
use crate::{document::hash, workspace};
use glpi_pilot::copies::workbook;
use std::{
    path::{Path, PathBuf},
    time::{Duration, Instant},
};
pub(super) const OPS: &[&str] = &[
    "dashboard.business.profile.preview",
    "dashboard.business.profile.apply",
    "dashboard.business.settings.get",
    "dashboard.business.settings.save",
];
const STALE: &str = "Les paramètres ont changé depuis l’aperçu. Examinez de nouveau le classeur.";
const CHANGED: &str =
    "Le classeur a changé depuis l’aperçu. Examinez-le de nouveau avant application.";
const OLD: &str =
    "Les paramètres ont changé depuis l’ouverture. Rechargez leur aperçu avant d’enregistrer.";
const BAD: &str = "Paramètres du pilotage invalides.";
const LIMIT: usize = 8 * 1024 * 1024;
struct Draft {
    token: String,
    revision: u64,
    settings: String,
    path: PathBuf,
    digest: String,
    created: Instant,
    next: Value,
}
#[derive(Default)]
pub(super) struct Pilot {
    draft: Option<Draft>,
    source: Option<Vec<u8>>,
    path: PathBuf,
}
fn storage(path: &Path) -> Local<Option<Vec<u8>>> {
    path.try_exists()
        .map_err(|_| team::IO)?
        .then(|| team::read(path, LIMIT))
        .transpose()
}
fn content(path: &Path) -> Local<Vec<u8>> {
    let file = path.to_str().ok_or(BAD)?;
    let ext = path.extension().and_then(|e| e.to_str()).ok_or(BAD)?;
    if !ext.eq_ignore_ascii_case("xlsx") && !ext.eq_ignore_ascii_case("xlsm") {
        return Err("Choisissez un classeur XLSX ou XLSM.");
    }
    team::read(metrics::file_path(file, ext)?, 50 * 1024 * 1024)
}
fn selected(settings: &Value) -> Value {
    json!({"business":settings["dashboard"]["business"],"cities":settings["cities"]})
}
pub(super) fn fingerprint(v: &Value) -> Local<String> {
    Ok(hash(team::wire(&selected(v), false)?).to_ascii_uppercase())
}
fn valid(v: &Value) -> Local<()> {
    workbook::validate(&v["dashboard"]["business"], &v["cities"]["sites"]).map_err(|_| BAD)
}
pub(super) fn edit(current: &Value, revision: u64, args: &Value) -> Local<Value> {
    if args["baseFingerprint"] != fingerprint(current)?
        || args.get("revision").is_some_and(|r| r != revision)
    {
        return Err(OLD);
    }
    let mut next = current.clone();
    let b = &args["business"];
    let old = &current["dashboard"]["business"];
    if !b.is_object() || b["boardOverrides"] != old["boardOverrides"] {
        return Err(BAD);
    }
    let bound = "Les paramètres de pilotage dépassent les limites autorisées.";
    let rules = b["weatherRules"].as_array().ok_or(bound)?;
    if rules.len() > 48
        || b["notes"]
            .as_str()
            .is_none_or(|s| s.encode_utf16().count() > 4000)
        || !b["freshnessWarningHours"].is_null()
            && !matches!(b["freshnessWarningHours"].as_u64(), Some(1..=8760))
        || !matches!(b["siteInterventionThreshold"].as_u64(), Some(1..=1_000_000))
        || b["boardOverrides"].as_array().is_none_or(|bs| bs.len() > 9)
    {
        return Err(bound);
    }
    let mut ids = std::collections::BTreeSet::new();
    for rule in rules {
        if !ids.insert(rule["id"].as_str().ok_or(BAD)?) {
            return Err("Deux règles météo portent le même identifiant.");
        }
    }
    for k in [
        "weatherRules",
        "notes",
        "freshnessWarningHours",
        "siteInterventionThreshold",
    ] {
        next["dashboard"]["business"][k] = b.get(k).ok_or(BAD)?.clone();
    }
    if let Some(submitted) = args.get("sites") {
        let mut result = Vec::new();
        let original = current["cities"]["sites"].as_array().ok_or(BAD)?;
        let cities = current["cities"]["cities"].as_array().ok_or(BAD)?;
        let input = submitted
            .as_array()
            .filter(|v| v.len() <= 2000)
            .ok_or(BAD)?;
        for s in input {
            let id = s["id"].as_str().ok_or(BAD)?;
            let city = s["cityId"].as_str().ok_or(BAD)?;
            if !city.is_empty() && !cities.iter().any(|c| c["id"] == city) {
                return Err(BAD);
            }
            let mut site=original.iter().find(|x|x["id"]==id).cloned().unwrap_or_else(||json!({"id":id,"address":"","latitude":null,"longitude":null,"openings":[],"closedDates":[],"contact":"","equipment":""}));
            for k in ["name", "aliases", "cityId"] {
                site[k] = s[k].clone();
            }
            result.push(site);
        }
        if !result.is_empty() {
            next["cities"]["enabled"] = json!(true);
        }
        next["cities"]["sites"] = json!(result);
    }
    valid(&next)?;
    Ok(next)
}
// Keep the original encrypted v1 envelope readable. Older installations only
// have business settings and cities, so missing layouts retain their defaults.
pub(super) fn snapshot(v: &Value) -> Local<Vec<u8>> {
    valid(v)?;
    let mut profile = selected(v);
    if let Some(hash) = v.get("sitePatchAppliedHash")
        && hash != ""
    {
        if !hash.as_str().is_some_and(|s| {
            s.is_empty() || s.len() == 64 && s.bytes().all(|n| n.is_ascii_hexdigit())
        }) {
            return Err(BAD);
        }
        profile["sitePatchAppliedHash"] = hash.clone();
    }
    for k in ["layout", "personalLayout"] {
        super::demo::tableaux::validate(&v["dashboard"][k])?;
        profile[k] = v["dashboard"][k].clone();
    }
    let bytes = workspace::sealed(&json!({"format":1,"settings":profile}))?;
    if bytes.len() > LIMIT {
        return Err(BAD);
    }
    Ok(bytes)
}
pub(super) fn restore(current: &Value, bytes: &[u8]) -> Local<Value> {
    let doc: Value = workspace::unseal(bytes)?;
    if doc["format"] != 1 {
        return Err(BAD);
    }
    let mut next = current.clone();
    next["dashboard"]["business"] = doc["settings"]["business"].clone();
    next["cities"] = doc["settings"]["cities"].clone();
    if let Some(hash) = doc["settings"].get("sitePatchAppliedHash") {
        if !hash.as_str().is_some_and(|s| {
            s.is_empty() || s.len() == 64 && s.bytes().all(|n| n.is_ascii_hexdigit())
        }) {
            return Err(BAD);
        }
        next["sitePatchAppliedHash"] = hash.clone();
    }
    for k in ["layout", "personalLayout"] {
        if let Some(l) = doc["settings"].get(k) {
            super::demo::tableaux::validate(l)?;
            next["dashboard"][k] = l.clone();
        }
    }
    valid(&next)?;
    Ok(next)
}
impl Pilot {
    pub(super) fn load(value: &mut Value, check: bool, role: Role) -> Local<Self> {
        if role == Role::User {
            return Ok(Self::default());
        }
        let path = work::local(check)?.join("pilotage-v1.bin");
        let source = storage(&path)?;
        if let Some(bytes) = &source {
            let next = restore(value, bytes)?;
            *value = next;
        }
        Ok(Self {
            path,
            source,
            draft: None,
        })
    }
    fn preview(
        &mut self,
        path: PathBuf,
        revision: u64,
        value: &Value,
        simulation: bool,
    ) -> Local<Value> {
        self.draft = None;
        let name = path.file_name().and_then(|s| s.to_str()).ok_or(BAD)?;
        let bytes = content(&path)?;
        let digest = hash(&bytes);
        let (mut preview,next)=workbook::inspect(name,&bytes,value).map_err(|_|"Aucun profil valide. Vérifiez le nom de la feuille Paramètres, les sites et les seuils météo.")?;
        drop(bytes);
        if hash(content(&path)?) != digest {
            return Err("Le classeur a changé pendant son examen. Choisissez-le de nouveau.");
        }
        let token = team::guid()?;
        preview["token"] = json!(token);
        preview["simulation"] = json!(simulation);
        // Only the summary and the chosen basename are visible to the page.
        for k in ["weatherRules", "sites"] {
            preview["profile"].as_object_mut().ok_or(BAD)?.remove(k);
        }
        self.draft = Some(Draft {
            created: Instant::now(),
            revision,
            settings: hash(value.to_string()),
            path,
            digest,
            next,
            token,
        });
        Ok(preview)
    }
    fn take(&mut self, args: &Value, revision: u64, value: &Value) -> Local<Value> {
        let draft = self.draft.take().ok_or(STALE)?;
        if args["token"] != draft.token
            || draft.revision != revision
            || draft.settings != hash(value.to_string())
            || draft.created.elapsed() >= Duration::from_secs(1200)
        {
            return Err(STALE);
        }
        if hash(content(&draft.path).map_err(|_| CHANGED)?) != draft.digest {
            return Err(CHANGED);
        }
        Ok(draft.next)
    }
    pub(super) fn backup_present(&self) -> bool {
        self.source.is_some()
    }
    pub(super) fn unchanged(&self) -> Local<()> {
        if self.path.as_os_str().is_empty() {
            return Err(PROFILE);
        }
        if storage(&self.path)? != self.source {
            return Err(OLD);
        }
        Ok(())
    }
    pub(super) fn save(&mut self, value: &Value, role: Role) -> Local<()> {
        self.guarded(value, role, || Ok(()))
    }
    pub(super) fn guarded(
        &mut self,
        value: &Value,
        role: Role,
        guard: impl Fn() -> Local<()>,
    ) -> Local<()> {
        if role == Role::User || self.path.as_os_str().is_empty() {
            return Err(PROFILE);
        }
        guard()?;
        let epoch = policy::generation();
        let bytes = snapshot(value)?;
        std::fs::create_dir_all(self.path.parent().ok_or(team::IO)?).map_err(|_| team::IO)?;
        team::write_checked(&self.path, &bytes, self.source.is_some(), || {
            if policy::blocked()
                || policy::profile().active() != role
                || policy::generation() != epoch
            {
                return Err(PROFILE);
            }
            guard()?;
            self.unchanged()
        })?;
        self.source = Some(bytes);
        Ok(())
    }
}
impl Host {
    pub(super) fn business(&mut self, win: &Window, op: &str, args: &Value) -> Local<Value> {
        let active = self.profile.active();
        if self.pilot.path.as_os_str().is_empty() {
            return Err("Réglages de pilotage inaccessibles. Le fichier existant est conservé.");
        }
        if active == Role::User || policy::blocked() || policy::profile() != self.profile {
            return Err(PROFILE);
        }
        let test = self.records_cache.testing();
        let value = if test {
            self.records_cache
                .file
                .as_ref()
                .ok_or(PROFILE)?
                .settings(&self.settings.value)
        } else {
            &self.settings.value
        };
        let simulation = self.demo.is_some() || test;
        let next = match op {
            "dashboard.business.profile.preview" => {
                self.pilot.draft = None;
                if self.check {
                    use base64::{Engine, engine::general_purpose::STANDARD};
                    let data: Value =
                        serde_json::from_str(include_str!("../../../../parity/workbook.json"))
                            .map_err(|_| BAD)?;
                    let bytes = STANDARD
                        .decode(data["workbook"].as_str().ok_or(BAD)?)
                        .map_err(|_| BAD)?;
                    let path = work::local(true)?.join("exemple.xlsx");
                    if !path.try_exists().map_err(|_| team::IO)? {
                        team::write(&path, &bytes, false)?
                    }
                    if content(&path)? != bytes {
                        return Err(BAD);
                    }
                    return self.pilot.preview(path, self.revision, value, simulation);
                }
                let path = match files::dialog(
                    win,
                    None,
                    "",
                    "Classeur de pilotage Excel\0*.xlsx;*.xlsm\0",
                ) {
                    Ok(p) => p,
                    Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                    Err(e) => return Err(e),
                };
                if policy::blocked() || policy::profile() != self.profile {
                    return Err(PROFILE);
                }
                return self.pilot.preview(path, self.revision, value, simulation);
            }
            "dashboard.business.profile.apply" => self.pilot.take(args, self.revision, value)?,
            "dashboard.business.settings.save" => {
                use super::demo::tableaux::{Source, weather};
                let mut next = edit(value, self.revision, args)?;
                let data = self
                    .demo
                    .as_ref()
                    .map(Source::exercise)
                    .or_else(|| self.records_cache.file.as_ref().map(|f| f.weather_source()));
                weather::refresh(value, &mut next, data.as_ref())?;
                next
            }
            _ => return Err(BAD),
        };
        if !simulation {
            self.pilot.save(&next, active)?
        }
        self.pilot.draft = None;
        if test {
            self.records_cache
                .file
                .as_mut()
                .ok_or(PROFILE)?
                .set_settings(next.clone());
        } else {
            self.settings.value = next.clone();
        }
        self.boards.invalidate_business();
        if let Some(d) = &mut self.demo {
            d.invalidate_business()
        }
        if let Some(f) = &mut self.records_cache.file {
            f.invalidate_business()
        }
        if op == "dashboard.business.settings.save" {
            return Ok(json!({"settings":next,"saved":true,"revision":self.revision}));
        }
        self.revision += 1;
        Ok(json!({"simulation":simulation,"settings":next,"saved":true,"revision":self.revision}))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use base64::{Engine, engine::general_purpose::STANDARD};
    fn sample() -> (Value, Vec<u8>, Value) {
        let reference: Value =
            serde_json::from_str(include_str!("../../../../parity/workbook.json")).unwrap();
        let data = STANDARD
            .decode(reference["workbook"].as_str().unwrap())
            .unwrap();
        let mut settings = super::super::preferences::defaults();
        let mut local = reference["merged"][0].clone();
        local["aliases"] = json!(["Accueil"]);
        settings["cities"]["sites"] = json!([local]);
        (reference, data, settings)
    }
    #[test]
    fn encrypted_boards_roundtrip_and_accept_legacy_business_profiles() {
        let base = super::super::preferences::defaults();
        let mut next = base.clone();
        let cases = [
            json!({"businessView":"weather"}),
            json!({"personal":true}),
            json!({}),
        ];
        for (i, key) in cases.iter().enumerate() {
            let mut a = key.clone();
            a["selection"] = json!({"focusKeys":[format!("group:private-{i}")]});
            super::super::demo::tableaux::saved::remember(&a, &mut next, 8).unwrap();
        }
        let bytes = snapshot(&next).unwrap();
        assert!(!String::from_utf8_lossy(&bytes).contains("group:private"));
        let restored = restore(&base, &bytes).unwrap();
        for (i, key) in cases.iter().enumerate() {
            assert_eq!(
                super::super::demo::tableaux::saved::read(key, &restored).unwrap()["selection"]["focusKeys"]
                    [0],
                format!("group:private-{i}")
            );
        }
        let legacy = workspace::sealed(&json!({"format":1,"settings":selected(&base)})).unwrap();
        assert_eq!(restore(&base, &legacy).unwrap(), base);
        let mut invalid = bytes;
        invalid[0] ^= 1;
        assert!(restore(&base, &invalid).is_err());
    }
    #[test]
    fn workbook_reference_rules_sites_and_visibility() {
        let (reference, data, current) = sample();
        let (info, next) = workbook::inspect("exemple.xlsx", &data, &current).unwrap();
        for (k, v) in reference["profile"].as_object().unwrap() {
            assert_eq!(&info["profile"][k], v, "{k}")
        }
        assert_eq!(next["cities"]["sites"], reference["merged"]);
        assert_eq!(info["sitesAdded"], 1);
        assert_eq!(info["sitesUpdated"], 1);
        assert_eq!(info["profile"]["visibleWeatherRuleCount"], 2);
        assert_eq!(info["profile"]["freshnessWarningHours"], 72);
        let mut existing = current.clone();
        existing["cities"]["sites"][0]["latitude"] = json!(48.25);
        existing["cities"]["sites"][0]["longitude"] = json!(1.52);
        existing["dashboard"]["business"]["boardOverrides"] =
            json!([{"id":"business-weather"},{"id":"business-sites"}]);
        let (_, copy) = workbook::inspect("exemple.xlsx", &data, &existing).unwrap();
        assert_eq!(copy["cities"]["sites"][0]["latitude"], 48.25);
        assert_eq!(copy["cities"]["sites"][0]["longitude"], 1.52);
        assert_eq!(
            copy["dashboard"]["business"]["boardOverrides"],
            json!([{"id":"business-sites"}])
        );
        let mut other = current["cities"]["sites"][0].clone();
        other["id"] = json!("local-2");
        existing["cities"]["sites"]
            .as_array_mut()
            .unwrap()
            .push(other);
        assert!(workbook::inspect("exemple.xlsx", &data, &existing).is_err());
        assert!(workbook::inspect("exemple.xlsx", b"autre", &existing).is_err());
    }
    #[test]
    fn workbook_recheck_replay_time_and_source() {
        let (_, data, current) = sample();
        let tmp = std::env::temp_dir().join(format!("glpi-{}.xlsx", team::guid().unwrap()));
        std::fs::write(&tmp, &data).unwrap();
        let mut store = Pilot::default();
        let preview = |s: &mut Pilot| s.preview(tmp.clone(), 5, &current, true).unwrap();
        let a = preview(&mut store);
        assert!(!a.to_string().contains(&tmp.to_string_lossy().to_string()));
        assert!(a["profile"].get("weatherRules").is_none());
        assert_eq!(store.take(&a, 6, &current).unwrap_err(), STALE);
        let a = preview(&mut store);
        store.draft.as_mut().unwrap().created -= Duration::from_secs(1201);
        assert_eq!(store.take(&a, 5, &current).unwrap_err(), STALE);
        let a = preview(&mut store);
        let mut different = current.clone();
        different["theme"] = json!("other");
        assert_eq!(store.take(&a, 5, &different).unwrap_err(), STALE);
        let a = preview(&mut store);
        let result = store.take(&a, 5, &current).unwrap();
        assert_eq!(result["cities"]["sites"].as_array().unwrap().len(), 2);
        assert_eq!(store.take(&a, 5, &current).unwrap_err(), STALE);
        let a = preview(&mut store);
        std::fs::write(&tmp, b"changed").unwrap();
        let denied = store.take(&a, 5, &current);
        std::fs::remove_file(tmp).unwrap();
        assert_eq!(denied.unwrap_err(), CHANGED);
    }
    #[test]
    fn workbook_settings_partial_edit_preserves_unrelated_values() {
        let (_, _, current) = sample();
        let mut args = json!({"revision":2,"baseFingerprint":fingerprint(&current).unwrap(),"business":current["dashboard"]["business"],"sites":current["cities"]["sites"]});
        args["business"]["notes"] = json!("Analyse");
        args["sites"][0]["address"] = json!("ignored");
        assert_eq!(edit(&current, 3, &args).unwrap_err(), OLD);
        let copy = edit(&current, 2, &args).unwrap();
        assert_eq!(copy["dashboard"]["business"]["notes"], "Analyse");
        assert_eq!(copy["cities"]["sites"], current["cities"]["sites"]);
        assert!(edit(&copy, 2, &args).is_err());
        args["business"]["freshnessWarningHours"] = json!(8761);
        assert!(edit(&current, 2, &args).is_err());
    }
}
