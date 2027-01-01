//! Read only the recovery marker for this exact installation and channel.
//! A Rust collection never changes the GLPI user's display preferences.
use super::{Path, Value, json, site, team};
use std::collections::BTreeSet;

pub(in crate::ui::original) const HOLD: &str = "Les collectes automatiques sont suspendues. La restauration de la vue GLPI est en attente dans le client 6.4. Les données reçues restent consultables.";

pub(in crate::ui::original) struct Limits {
    max: u64,
    pub(in crate::ui::original) pending: bool,
}

fn positive(s: &str) -> bool {
    !s.is_empty() && s.len() <= 20 && !s.starts_with('0') && s.bytes().all(|b| b.is_ascii_digit())
}
fn hex(v: &Value, n: usize) -> bool {
    v.as_str()
        .is_some_and(|s| s.len() == n && s.bytes().all(|b| b.is_ascii_hexdigit()))
}
fn columns(list: &Value, added: bool) -> Option<BTreeSet<String>> {
    let rows = list.as_array().filter(|v| v.len() <= 2048)?;
    let mut keys = BTreeSet::new();
    for row in rows {
        let label = row["Label"]
            .as_str()
            .filter(|s| s.encode_utf16().count() <= 2048)?;
        let fixed = row["Fixed"].as_bool()?;
        let id = row["PreferenceId"].as_str()?;
        let value = row["Value"].as_str()?;
        if (fixed && added)
            || (!id.is_empty() && !positive(id))
            || (!value.is_empty() && !positive(value))
        {
            return None;
        }
        let key = if !id.is_empty() {
            format!("preference:{id}")
        } else if !value.is_empty() {
            format!("option:{value}")
        } else if fixed {
            format!("fixed:{label}")
        } else {
            return None;
        };
        if !keys.insert(key) {
            return None;
        }
    }
    Some(keys)
}
fn view(v: &Value) -> Option<BTreeSet<String>> {
    let keys = columns(&v["Columns"], false)?;
    (v["PersonalActive"].as_bool()? || keys.is_empty()).then_some(keys)
}

fn restored(record: &Value, home: &str, channel: &str, key: &str) -> Option<()> {
    let origin = url::Url::parse(home).ok()?.origin().ascii_serialization();
    let (page, query) = record["PreferencesUrl"].as_str()?.split_once('?')?;
    if record["Version"] != 1
        || record["State"] != "restored"
        || record["InstallationKey"] != key
        || record["BrowserChannel"] != channel
        || record["Origin"] != origin
        || page != format!("{home}/front/displaypreference.form.php")
        || !matches!(
            query,
            "itemtype=Ticket" | "itemtype=Ticket&_in_modal=1" | "_in_modal=1&itemtype=Ticket"
        )
        || !matches!(record["Layout"].as_str(), Some("modern" | "legacy"))
        || !hex(&record["SessionId"], 32)
        || !positive(record["UsersId"].as_str()?)
        || !hex(&record["SourceScopeFingerprint"], 64)
        || !hex(&record["ContextFingerprint"], 64)
        || !record["PendingCommand"].is_null()
    {
        return None;
    }
    for k in ["CreatedAt", "UpdatedAt"] {
        chrono::DateTime::parse_from_rfc3339(record[k].as_str()?).ok()?;
    }
    let initial = view(&record["Original"])?;
    view(&record["Expected"])?;
    if !record["ActivationBaseline"].is_null() {
        view(&record["ActivationBaseline"])?;
    }
    columns(&record["Added"], true)?
        .is_disjoint(&initial)
        .then_some(())
}

fn inspect(root: &Path, home: &str, channel: &str) -> team::Result<bool> {
    let key = &crate::hash(home)[..24];
    let name = format!("{key}-{}.json", &crate::hash(channel)[..16]);
    let mut dir = root.to_owned();
    for level in ["Recovery", "Columns"] {
        dir.push(level);
        match dir.symlink_metadata() {
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(false),
            Err(_) => return Err(team::IO),
            Ok(_) => team::directory(&dir)?,
        }
    }
    let path = dir.join(name);
    match path.symlink_metadata() {
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(false),
        Err(_) => return Err(team::IO),
        Ok(_) => (),
    }
    let bytes = team::read(&path, 4 * 1024 * 1024)?;
    let record: Value = serde_json::from_slice(&bytes).map_err(|_| team::IO)?;
    Ok(restored(&record, home, channel, key).is_none())
}

impl Limits {
    pub(in crate::ui::original) fn read(settings: &Value, workspace: &Path) -> Self {
        let pending = site(settings).ok().is_some_and(|home| {
            let channel = settings["browserChannel"].as_str().unwrap_or("msedge");
            workspace
                .parent()
                .is_none_or(|root| inspect(root, &home, channel).unwrap_or(true))
        });
        Self {
            max: settings["maxRows"].as_u64().unwrap_or(100_000),
            pending,
        }
    }
    pub(super) fn project(&self, model: &mut Value) {
        let state = &model["state"];
        let large = state["options"]["largeInventory"] == true;
        let blocked = state["options"]["automatic"] == true
            && (self.pending || state["scope"]["enabled"] != true);
        model["maxRows"] = json!(self.max);
        model["windowSize"] = json!(if large { 25 } else { self.max.clamp(1, 25) });
        model["automaticBlocked"] = json!(blocked);
        model["automaticBlockReason"] = json!(if self.pending { HOLD } else { "" });
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{fs, path::PathBuf};
    struct Temp(PathBuf);
    impl Drop for Temp {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }
    #[test]
    fn collectionlimits_640_replays_limits_and_preserves_every_recovery_file() {
        let src: Value = serde_json::from_str(include_str!(concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../parity/collectionlimits-session.json"
        )))
        .unwrap();
        let base = std::env::temp_dir().join(team::guid().unwrap());
        fs::create_dir(&base).unwrap();
        let _owned = Temp(base.clone());
        let workspace = base.join("espaces");
        let dir = base.join("Recovery/Columns");
        let file = dir.join(src["name"].as_str().unwrap());
        let mut settings = json!({"portalUrl":format!("{}/front/ticket.php",src["site"].as_str().unwrap()),"browserChannel":src["channel"]});
        let calls = src["calls"].as_array().unwrap();
        assert_eq!(calls.len(), 9);
        for case in calls {
            settings["maxRows"] = case["rows"].clone();
            let mut record = src["completed"].clone();
            match case["journal"].as_str().unwrap() {
                "absent" => assert!(!dir.exists()),
                "restored" => (),
                "invalid" => record = json!({}),
                "foreign" => record["InstallationKey"] = json!("d".repeat(24)),
                "pending" => record["State"] = json!("pending"),
                _ => panic!("unexpected journal"),
            }
            if case["journal"] != "absent" {
                fs::create_dir_all(&dir).unwrap();
                fs::write(&file, serde_json::to_vec(&record).unwrap()).unwrap();
            }
            let before = fs::read(&file).ok();
            let limits = Limits::read(&settings, &workspace);
            let mut model = json!({"state":{"options":{"automatic":case["automatic"],"largeInventory":case["large"]},"scope":{"enabled":case["enabled"]}}});
            limits.project(&mut model);
            for k in ["maxRows", "windowSize", "automaticBlocked"] {
                assert_eq!(model[k], case[k], "{case} {k}");
            }
            assert_eq!(
                model["automaticBlockReason"] != "",
                case["automaticBlockReason"] != "",
                "{case}"
            );
            assert_eq!(case["startupBlocked"], limits.pending, "{case}");
            let mut other = settings.clone();
            other["browserChannel"] = json!("chrome");
            assert!(!Limits::read(&other, &workspace).pending);
            assert_eq!(fs::read(&file).ok(), before);
        }
        fs::write(&file, b"{").unwrap();
        assert!(Limits::read(&settings, &workspace).pending);
        assert_eq!(fs::read(&file).unwrap(), b"{");
        assert!(!workspace.exists());
    }
}
