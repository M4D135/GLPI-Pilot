//! Private searches of the original window. The selection, limits and
//! connection must commit as one unit. Keep the original encrypted envelope
//! readable and leave the separate watch catalogue untouched.
use super::*;
use std::collections::BTreeSet;

const NAME: &str = "Renseignez le nom de la source.";
const EMPTY: &str = "Renseignez le nom et l’adresse de la source.";
const UNKNOWN: &str = "Source introuvable ; aucun profil n’a été remplacé.";
const LIMIT: &str = "Cent sources au maximum.";
const STALE_VIEW: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
const UNSUPPORTED: &str =
    "Cette recherche contient des réglages non pris en charge. La source précédente est conservée.";
const REFUSED: &str = "Cette opération nécessite le profil Technicien ou Administrateur.";
const FIELDS64: [(&str, &str); 7] = [
    ("MaxPages", "maxPages"),
    ("MaxRows", "maxRows"),
    ("ExpectedTotal", "expectedTotal"),
    ("ListTimeoutSeconds", "listTimeoutSeconds"),
    ("DetailTimeoutSeconds", "detailTimeoutSeconds"),
    ("ReconnectAttempts", "reconnectAttempts"),
    ("ColumnPreparationMode", "columnPreparationMode"),
];

fn text<'a>(object: &'a Value, key: &str, fallback: &'a str, limit: usize) -> Local<&'a str> {
    let v = match object.get(key) {
        None => fallback,
        Some(v) => v.as_str().ok_or(UNSUPPORTED)?,
    };
    if v.chars().any(char::is_control) || v.encode_utf16().count() > limit {
        return Err(UNSUPPORTED);
    }
    Ok(v.trim())
}

fn flag(obj: &Value, key: &str, fallback: bool) -> Local<bool> {
    obj.get(key)
        .map_or(Ok(fallback), |v| v.as_bool().ok_or(UNSUPPORTED))
}

fn entry(input: &Value) -> Local<Value> {
    let id = text(input, "id", "", 80)?;
    let name = text(input, "name", "", 120)?;
    let url = text(input, "url", "", 2048)?;
    if name.is_empty() || url.is_empty() {
        return Err(EMPTY);
    }
    if !team::identifier(id) {
        return Err(UNSUPPORTED);
    }
    site(&json!({"portalUrl":url}))?;
    let browser = text(input, "browser", "msedge", 20)?;
    let mode = text(input, "mode", "native", 20)?;
    if !matches!(browser, "msedge" | "chrome" | "chromium")
        || !matches!(mode, "native" | "pagination")
    {
        return Err(UNSUPPORTED);
    }
    let mut fields = json!({});
    if let Some(obj) = input.get("acquisition") {
        for (k, v) in obj.as_object().ok_or(UNSUPPORTED)? {
            // The original dictionary is ordinal. Lower-camel field names
            // sent by an older editor are ignored, never used as selectors.
            if FIELDS64.iter().any(|pair| pair.1 == k) {
                continue;
            }
            if !FIELDS64.iter().any(|pair| pair.0 == k) {
                return Err(UNSUPPORTED);
            }
            let raw = v.as_str().ok_or(UNSUPPORTED)?;
            if k == "ColumnPreparationMode" {
                if !matches!(raw, "all" | "supervision" | "current") {
                    return Err(UNSUPPORTED);
                }
            } else if !(k == "ExpectedTotal" && raw.is_empty()) {
                let n = raw.parse::<u32>().map_err(|_| UNSUPPORTED)?;
                let valid = match k.as_str() {
                    "ListTimeoutSeconds" | "DetailTimeoutSeconds" => (5..=600).contains(&n),
                    "ReconnectAttempts" => n <= 5,
                    "MaxPages" => (1..=10_000).contains(&n),
                    _ => (1..=1_000_000).contains(&n),
                };
                if !valid {
                    return Err(UNSUPPORTED);
                }
            }
            fields[k] = v.clone();
        }
    }
    let result = json!({"id":id,"name":name,"url":url,"browser":browser,"mode":mode,
        "includedInCampaign":flag(input,"includedInCampaign",true)?,
        "restoreWorkspace":flag(input,"restoreWorkspace",false)?,"acquisition":fields});
    if input != &result {
        for k in input.as_object().ok_or(UNSUPPORTED)?.keys() {
            if result.get(k).is_none() {
                return Err(UNSUPPORTED);
            }
        }
    }
    Ok(result)
}

fn capture(settings: &Value, row: &mut Value) -> Local<()> {
    for (field, key) in [
        ("url", "portalUrl"),
        ("mode", "autoMode"),
        ("browser", "browserChannel"),
    ] {
        row[field] = settings[key].clone();
    }
    let mut fields = json!({});
    for (field, key) in FIELDS64 {
        fields[field] = json!(match &settings[key] {
            Value::Null if key == "expectedTotal" => String::new(),
            Value::String(s) if key == "columnPreparationMode" => s.clone(),
            Value::Number(n) => n.to_string(),
            _ => return Err(UNSUPPORTED),
        });
    }
    row["acquisition"] = fields;
    *row = entry(row)?;
    Ok(())
}

fn apply(settings: &mut Value, row: &Value) -> Local<()> {
    settings["activeSourceId"] = row["id"].clone();
    settings["portalUrl"] = row["url"].clone();
    settings["autoMode"] = row["mode"].clone();
    settings["browserChannel"] = row["browser"].clone();
    settings["columnPreparationMode"] = json!("supervision");
    for (field, key) in FIELDS64 {
        if let Some(v) = row["acquisition"][field].as_str() {
            settings[key] = match field {
                "ColumnPreparationMode" => json!(v),
                "ExpectedTotal" if v.is_empty() => Value::Null,
                _ => json!(v.parse::<u32>().map_err(|_| UNSUPPORTED)?),
            };
        }
    }
    connection(settings)?;
    launch::limits(settings, &mut json!({}), false)
}

fn check(settings: &Value) -> Local<()> {
    let rows = settings["sources"].as_array().ok_or(UNSUPPORTED)?;
    if rows.len() > 100 {
        return Err(LIMIT);
    }
    let mut ids = BTreeSet::new();
    for r in rows {
        if entry(r)? != *r || !ids.insert(r["id"].as_str().ok_or(UNSUPPORTED)?) {
            return Err(UNSUPPORTED);
        }
    }
    let id = settings["activeSourceId"].as_str().ok_or(UNSUPPORTED)?;
    if !id.is_empty()
        && !rows
            .iter()
            .any(|row| row["id"] == id && row["url"] == settings["portalUrl"])
    {
        return Err(UNSUPPORTED);
    }
    if settings
        .get("expectedTotal")
        .is_some_and(|n| !n.is_null() && !n.as_u64().is_some_and(|x| (1..=1_000_000).contains(&x)))
    {
        return Err(UNSUPPORTED);
    }
    Ok(())
}

pub(super) fn project(from: &Value, into: &mut Value) -> Local<()> {
    if from.get("sources").is_none() && from.get("activeSourceId").is_none() {
        if from.get("expectedTotal").is_some_and(|v| !v.is_null()) {
            return Err(UNSUPPORTED);
        }
        return Ok(());
    }
    check(from)?;
    for key in ["sources", "activeSourceId", "expectedTotal"] {
        if let Some(v) = from.get(key) {
            into[key] = v.clone();
        }
    }
    Ok(())
}

fn edit(
    role: Role,
    settings: &Value,
    revision: u64,
    op: &str,
    a: &Value,
    generate: impl FnOnce() -> Local<String>,
) -> Local<(Value, Value)> {
    if role == Role::User {
        return Err(REFUSED);
    }
    if a["revision"].as_u64() != Some(revision) {
        return Err(STALE_VIEW);
    }
    check(settings)?;
    let mut updated = settings.clone();
    let mut rows = settings["sources"].as_array().ok_or(UNSUPPORTED)?.clone();
    let id = text(a, "id", "", 80)?;
    let result = match op {
        "sources.remove" => {
            rows.retain(|r| r["id"] != id);
            if updated["activeSourceId"] == id {
                updated["activeSourceId"] = json!("");
            }
            json!(rows)
        }
        "sources.select" => {
            let r = rows.iter().find(|r| r["id"] == id).ok_or(UNKNOWN)?;
            apply(&mut updated, r)?;
            Value::Null
        }
        "sources.save" | "sources.capture" => {
            let r = if op == "sources.capture" {
                let mut row = if id.is_empty() {
                    if rows.len() >= 100 {
                        return Err(LIMIT);
                    }
                    let fresh = generate()?;
                    if rows.iter().any(|r| r["id"] == fresh) {
                        return Err(UNSUPPORTED);
                    }
                    json!({"id":fresh,"name":"Source GLPI"})
                } else {
                    rows.iter().find(|r| r["id"] == id).ok_or(UNKNOWN)?.clone()
                };
                if a.get("name").is_some() {
                    let name = text(a, "name", "", 120)?;
                    if name.is_empty() {
                        return Err(NAME);
                    }
                    row["name"] = json!(name);
                }
                capture(settings, &mut row)?;
                updated["activeSourceId"] = row["id"].clone();
                row
            } else {
                let row = entry(&a["source"])?;
                if row["id"] == updated["activeSourceId"] {
                    apply(&mut updated, &row)?;
                }
                row
            };
            if let Some(item) = rows.iter_mut().find(|v| v["id"] == r["id"]) {
                item.clone_from(&r);
            } else {
                if rows.len() >= 100 {
                    return Err(LIMIT);
                }
                rows.push(r.clone());
            }
            r
        }
        _ => return Err(UNSUPPORTED),
    };
    updated["sources"] = json!(rows);
    check(&updated)?;
    Ok((result, updated))
}

pub(super) const MAX_BYTES: usize = 1024 * 1024;
pub(super) fn seal(info: &Value) -> Local<Vec<u8>> {
    let sealed = workspace::sealed(info)?;
    if sealed.len() > MAX_BYTES {
        return Err(UNSUPPORTED);
    }
    Ok(sealed)
}

fn persist(
    base: &Path,
    previous: Option<&[u8]>,
    settings: &Value,
    valid: impl Fn() -> bool,
) -> Local<Vec<u8>> {
    let mut info = connection(settings)?;
    launch::limits(settings, &mut info, false)?;
    retention::load(settings, &mut info)?;
    project(settings, &mut info)?;
    let bytes = seal(&info)?;
    let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
    team::write_checked(&base.join(CONNECTION), &bytes, previous.is_some(), || {
        if !valid() || read(base)?.as_deref() != previous {
            return Err(STALE);
        }
        Ok(())
    })?;
    Ok(bytes)
}

fn context_changes(current: &Value, next: &Value) -> bool {
    FIELDS
        .iter()
        .chain(["activeSourceId"].iter())
        .any(|field| current[*field] != next[*field])
        || FIELDS64
            .iter()
            .any(|(_, field)| current[*field] != next[*field])
}

impl Host {
    pub(in crate::ui::original) fn source_request(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        args: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        if role == Role::User {
            return Err(REFUSED);
        }
        if self.check
            || self.demo.is_some()
            || self.records_cache.testing()
            || web.local_source().is_none()
        {
            return Err(PROFILE);
        }
        if self.archives.busy()
            || self.admin_backup.preparing()
            || self.relais_live.busy()
            || self.pending.is_some()
            || self.assistant.busy()
            || self.fichier.is_some()
            || self.editing
        {
            return Err("Terminez l’opération en cours avant de changer de recherche.");
        }
        let profile = self.profile;
        let epoch = policy::generation();
        let valid = || {
            !policy::blocked()
                && policy::profile() == profile
                && epoch == policy::generation()
                && web.local_source().is_some()
        };
        let base = work::local(false)?;
        if read(&base)? != self.archives.source || !valid() {
            return Err(STALE);
        }
        let current = &self.settings.value;
        let (mut result, mut next) = edit(role, current, self.revision, op, args, team::guid)?;
        let changed = current != &next;
        let switch = context_changes(current, &next);
        if switch && site(current).ok() != site(&next).ok() {
            records_cache::interpretation::load_active(&mut next, false, role)?;
            records_cache::people::hydrate(&mut next, false, role)?;
        }
        if op == "sources.select" {
            result = next.clone();
        }
        if !changed {
            return Ok(result);
        }
        let rev = self.revision.checked_add(1).ok_or(STALE)?;
        let root = site(&next)?;
        let action = match op {
            "sources.remove" => "Retirer cette recherche de vos favoris locaux",
            "sources.capture" => "Mémoriser les réglages de collecte de cette recherche",
            "sources.select" => "Utiliser cette recherche pour les prochaines collectes",
            _ => "Enregistrer les modifications de cette recherche",
        };
        let notice = if switch {
            " La session de lecture précédente sera fermée."
        } else {
            ""
        };
        let question = format!(
            "{action} ?\nInstallation active après validation : {root}.{notice}\nAucune collecte ne sera lancée."
        );
        if !web.confirming(id, || win.confirm(&question)) || !valid() {
            return Err(CANCELLED);
        }
        let bytes = persist(&base, self.archives.source.as_deref(), &next, valid)?;
        self.archives.source = Some(bytes);
        self.archives.after_reset();
        self.settings.value = next;
        self.revision = rev;
        if switch {
            self.drop_source_context();
        }
        Ok(result)
    }

    pub(super) fn drop_source_context(&mut self) {
        self.records_cache.forget_history();
        self.relais_live.clear();
        self.assistant = Default::default();
        self.conversation = None;
        self.picture = None;
        self.private_memory = Default::default();
        self.memory_review = None;
        self.feedback = None;
        self.proposed = None;
        self.guides_state.clear();
        self.update = None;
        self.shared = None;
        self.weather_sites = Default::default();
        self.boards = Default::default();
        self.agenda_edits = Default::default();
        self.calendar_reviews = Default::default();
        self.calendar_reminders = None;
        self.distribution_draft = None;
        self.alert_book = Default::default();
        self.field_book = Default::default();
        self.terrain_book = Default::default();
        self.population_book = Default::default();
        self.personal = Default::default();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    const STATE: [&str; 12] = [
        "portalUrl",
        "autoMode",
        "browserChannel",
        "columnPreparationMode",
        "maxPages",
        "maxRows",
        "expectedTotal",
        "listTimeoutSeconds",
        "detailTimeoutSeconds",
        "reconnectAttempts",
        "activeSourceId",
        "sources",
    ];
    // The reference replaces each generated identifier by its rank.
    fn alias(value: &Value, fresh: &str) -> Value {
        if value == fresh {
            json!("new0")
        } else {
            value.clone()
        }
    }
    fn state(settings: &Value, fresh: &str) -> Value {
        let mut state = json!({});
        for key in STATE {
            state[key] = settings[key].clone();
        }
        state["activeSourceId"] = alias(&state["activeSourceId"], fresh);
        for row in state["sources"].as_array_mut().unwrap() {
            row["id"] = alias(&row["id"], fresh);
        }
        state
    }
    #[test]
    fn sourcedesk_640_save_select_capture_and_remove_on_all_roles() {
        let fixture: Value = serde_json::from_str(include_str!(concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../parity/sourcedesk-session.json"
        )))
        .unwrap();
        let mut current = preferences::defaults();
        for (key, value) in fixture["initial"].as_object().unwrap() {
            current[key] = value.clone();
        }
        let fresh = "c".repeat(32);
        let mut revision = 7u64;
        let mut gaps = Vec::new();
        let calls = fixture["calls"].as_array().unwrap();
        for (seen, row) in calls.iter().enumerate() {
            let op = row["op"].as_str().unwrap();
            let role = Role::parse(row["role"].as_str().unwrap()).unwrap();
            let mut args = row["input"].clone();
            args["revision"] = json!(if row["stale"] == true {
                revision - 1
            } else {
                revision
            });
            let before = current.clone();
            match edit(role, &current, revision, op, &args, || Ok(fresh.clone())) {
                Err(error) => {
                    if row["error"] != error {
                        gaps.push(format!("{seen} {op} error {error}"));
                    }
                }
                Ok((result, next)) => {
                    let shown = match op {
                        "sources.select" => alias(&next["activeSourceId"], &fresh),
                        "sources.remove" => result
                            .as_array()
                            .unwrap()
                            .iter()
                            .map(|r| alias(&r["id"], &fresh))
                            .collect(),
                        _ => {
                            let mut shown = result.clone();
                            shown["id"] = alias(&shown["id"], &fresh);
                            shown
                        }
                    };
                    if row["error"] != "" || row["result"] != shown {
                        gaps.push(format!("{seen} {op} result {shown}"));
                    }
                    if next != current {
                        // What the window persists must come back unchanged.
                        let mut info = json!({});
                        project(&next, &mut info).unwrap();
                        let disk: Value = workspace::unseal(&seal(&info).unwrap()).unwrap();
                        assert_eq!(disk, info, "{seen}");
                        revision += 1;
                        current = next;
                    }
                }
            }
            // The 6.4 host also counts a removal that found nothing in an
            // empty list. The Rust window only counts a real change.
            if row["changed"] != (current != before) && !(seen == 10 && op == "sources.remove") {
                gaps.push(format!("{seen} {op} changed {}", current != before));
            }
            let after = state(&current, &fresh);
            if row["after"] != after {
                gaps.push(format!("{seen} {op} after {after}"));
            }
        }
        assert_eq!(calls.len(), 39);
        assert!(gaps.is_empty(), "{}", gaps.join("\n"));
    }
}
