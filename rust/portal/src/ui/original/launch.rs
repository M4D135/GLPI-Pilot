//! Public commands of the desktop bridge. Read the export directory only from
//! the native picker and persist only the documented scalar collection limits.
use super::*;

const LIMITS: [(&str, i64, i64); 5] = [
    ("listTimeoutSeconds", 5, 600),
    ("detailTimeoutSeconds", 5, 600),
    ("reconnectAttempts", 0, 5),
    ("maxRows", 1, 1_000_000),
    ("maxPages", 1, 10000),
];
const RANGE: &str = "Les limites de collecte ne sont pas valides.";
const MODE: &str = "Le mode de préparation des colonnes n’est pas valide.";
const TEXT: &str = "Champ texte invalide : text";

pub(super) fn access(role: Role, op: &str) -> Local<()> {
    if role == Role::User
        && matches!(
            op,
            "app.copy"
                | "app.diagnostic"
                | "app.appearance"
                | "settings.get"
                | "settings.folder"
                | "settings.save"
        )
    {
        return Err(records_cache::personal::DENIED);
    }
    Ok(())
}
pub(super) fn limits(source: &Value, target: &mut Value, existing: bool) -> Local<()> {
    if !matches!(
        source["columnPreparationMode"].as_str(),
        Some("supervision" | "current" | "all")
    ) {
        return Err(MODE);
    }
    // Older encrypted profiles have no limits. Retain the shipped defaults
    // for those entries. Missing values in a new save are rejected.
    for (field, min, max) in LIMITS {
        if existing && source.get(field).is_none() {
            continue;
        }
        let n = source[field]
            .as_i64()
            .filter(|n| (min..=max).contains(n))
            .ok_or(RANGE)?;
        target[field] = json!(n);
    }
    Ok(())
}
pub(super) fn copy(a: &Value, send: impl FnOnce(&str) -> Local<()>) -> Local<Value> {
    let t = match a.get("text") {
        None => "",
        Some(v) => v.as_str().ok_or(TEXT)?,
    };
    if t.contains('\0') || t.encode_utf16().count() > 2_000_000 {
        return Err(TEXT);
    }
    send(t)?;
    Ok(json!({"copied":true}))
}
pub(super) fn folder(
    settings: &mut Value,
    selection: Local<std::path::PathBuf>,
    save: impl FnOnce(&std::path::Path) -> Local<()>,
) -> Local<Value> {
    let path = match selection {
        Err("Choix annulé.") => return Ok(json!({"path":null})),
        v => v?,
    };
    let value = path
        .to_str()
        .filter(|s| !s.is_empty())
        .ok_or("Dossier d’export invalide.")?;
    save(&path)?;
    settings["exportFolder"] = json!(value);
    Ok(json!({"path":value}))
}
impl Host {
    pub(super) fn choose_exports(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
    ) -> Local<Value> {
        let epoch = policy::generation();
        let profile = self.profile;
        let role = profile.active();
        access(role, "settings.folder")?;
        let valid = || {
            !policy::blocked()
                && policy::profile() == profile
                && policy::generation() == epoch
                && web.local_source().is_some()
        };
        if self.change || !valid() {
            return Err(PROFILE);
        }
        let mut selection = Err("Choix annulé.");
        if !self.check
            && self.demo.is_none()
            && !self.records_cache.testing()
            && !web.confirming(id, || {
                selection = folders::pick(win, false, 33);
                true
            })
        {
            selection = Err("Choix annulé.");
        }
        if !valid() {
            return Err(PROFILE);
        }
        folder(&mut self.settings.value, selection, |p| {
            folders::remember(p, role, valid)
        })
    }
}
pub(super) fn diagnostic(entries: Vec<Value>, revision: u64, demo: bool) -> Value {
    let unread = entries
        .iter()
        .filter(|v| v["acknowledged"] == false)
        .count();
    let text = format!(
        "GLPI Pilot {}\nRust · WebView2\nMode {}\nRévision {}\nCollectes locales · {} dont {} non lues",
        env!("CARGO_PKG_VERSION"),
        if demo { "simulation" } else { "local" },
        revision,
        entries.len(),
        unread
    );
    json!({"text":text,"operations":entries,"version":env!("CARGO_PKG_VERSION"),"runtime":"Rust · WebView2",
        "revision":revision,"demo":demo,"acknowledged":entries.len()-unread})
}
#[cfg(test)]
mod tests;
