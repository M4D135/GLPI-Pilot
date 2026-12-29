//! Bibliothèque de simulation, en mémoire uniquement.
//! Aucune persistance, aucun réseau, aucun secret, aucun chemin fourni conservé.

use super::{BAD, Demo, Local, Value, json};

const SIM_LOCAL_FOLDER: &str = "simulation/Library";
const SIM_SHARED_FOLDER: &str = "simulation/SharedReplica";
const SIM_HOST: &str = "replique-locale.simulation.invalid";
const SIM_DATABASE: &str = "simulation_locale";
const SIM_USERNAME: &str = "simulation";

#[derive(Clone, Debug, PartialEq, Eq)]
struct SimSettings {
    sync_mode: String,
    sharing_enabled: bool,
    postgres_enabled: bool,
    auto_sync: bool,
    interval_minutes: u64,
    port: u64,
    tls_mode: String,
    display_name: String,
    source_time_zone: String,
    source_date_order: String,
    max_age_days: u64,
}

impl Default for SimSettings {
    fn default() -> Self {
        Self {
            sync_mode: "postgres".to_owned(),
            sharing_enabled: true,
            postgres_enabled: true,
            auto_sync: true,
            interval_minutes: 5,
            port: 5432,
            tls_mode: "VerifyFull".to_owned(),
            display_name: "Opérateur de simulation".to_owned(),
            source_time_zone: "UTC".to_owned(),
            source_date_order: "dmy".to_owned(),
            max_age_days: 7,
        }
    }
}

pub(in super::super) struct SimLibrary {
    settings: SimSettings,
    sync_state: &'static str, // "idle" | "ready"
    sync_label: String,
    sync_error: String,
    last_success: Option<u64>,
    next_sync: Option<u64>,
    replica: std::collections::BTreeMap<String, Value>,
    team: std::collections::BTreeMap<String, super::team::Item>,
}

impl Default for SimLibrary {
    fn default() -> Self {
        Self {
            settings: SimSettings::default(),
            sync_state: "idle",
            sync_label: String::new(),
            sync_error: String::new(),
            last_success: None,
            next_sync: None,
            replica: Default::default(),
            team: Default::default(),
        }
    }
}

impl SimLibrary {
    pub(super) fn public_settings(&self) -> Value {
        json!({
            "localFolder": SIM_LOCAL_FOLDER,
            "sharedFolder": SIM_SHARED_FOLDER,
            "host": SIM_HOST,
            "port": self.settings.port,
            "database": SIM_DATABASE,
            "username": SIM_USERNAME,
            "tlsMode": self.settings.tls_mode,
            "intervalMinutes": self.settings.interval_minutes,
            "displayName": self.settings.display_name,
            "sourceTimeZone": self.settings.source_time_zone,
            "sourceDateOrder": self.settings.source_date_order,
            "syncMode": self.settings.sync_mode,
            "sharingEnabled": self.settings.sharing_enabled,
            "postgresEnabled": self.settings.postgres_enabled,
            "autoSync": self.settings.auto_sync,
            "maxAgeDays": self.settings.max_age_days,
            "hasPassword": false,
        })
    }

    pub(super) fn sync_public(&self) -> Value {
        json!({
            "state": self.sync_state,
            "label": self.sync_label,
            "lastError": self.sync_error,
            "lastSuccess": self.last_success.map(iso8601),
            "nextSync": self.next_sync.map(iso8601),
        })
    }
}

pub(super) fn settings_save(state: &mut SimLibrary, args: &Value) -> Local<Value> {
    let Some(settings) = args.get("settings").filter(|value| value.is_object()) else {
        return Err("Réglages de bibliothèque manquants.");
    };
    // Validation complète avant mutation. Les champs forcés et les secrets
    // (localFolder, sharedFolder, host, database, username, password,
    // rememberPassword, forgetPassword) ne sont jamais lus.
    const INVALID: &str =
        "Réglages de bibliothèque invalides : port, intervalle, âge du cache ou TLS.";
    let sync_mode = match super::field(settings, "syncMode", 20)? {
        "" => {
            if get_bool(settings, "postgresEnabled")?.unwrap_or(false) {
                "postgres"
            } else {
                "local"
            }
        }
        v @ ("local" | "postgres" | "folder") => v,
        _ => return Err(INVALID),
    }
    .to_owned();
    let sharing_enabled = sync_mode != "local";
    let postgres_enabled = sync_mode == "postgres";
    let display = super::field(settings, "displayName", 120)?.trim();
    let display_name = if display.is_empty() {
        "Technicien"
    } else {
        display
    }
    .to_owned();
    let source_time_zone = super::field(settings, "sourceTimeZone", 200)?
        .trim()
        .to_owned();
    if display_name
        .chars()
        .chain(source_time_zone.chars())
        .any(char::is_control)
    {
        return Err("Un réglage de bibliothèque contient un texte invalide.");
    }
    if !source_time_zone.is_empty()
        && source_time_zone.parse::<chrono_tz::Tz>().is_err()
        && !matches!(
            source_time_zone.as_str(),
            "Romance Standard Time" | "W. Europe Standard Time"
        )
    {
        return Err("Le fuseau horaire des dates GLPI n’est pas reconnu.");
    }
    let source_date_order = match super::field(settings, "sourceDateOrder", 10)? {
        v @ ("" | "dmy" | "mdy" | "ymd") => v,
        _ => return Err(INVALID),
    }
    .to_owned();
    let tls_mode = match super::field(settings, "tlsMode", 30)? {
        "" => "VerifyFull",
        v @ ("VerifyFull" | "Require" | "Disable") => v,
        _ => return Err(INVALID),
    }
    .to_owned();
    let bounded = |k: &str, d: u64, max: u64| -> Local<u64> {
        let n = get_u64(settings, k)?.unwrap_or(d);
        if (1..=max).contains(&n) {
            Ok(n)
        } else {
            Err(INVALID)
        }
    };
    let port = bounded("port", 5432, 65535)?;
    let interval_minutes = bounded("intervalMinutes", 5, 1440)?;
    let max_age_days = bounded("maxAgeDays", 7, 365)?;
    let auto_sync = get_bool(settings, "autoSync")?.unwrap_or(true);
    state.settings = SimSettings {
        sync_mode,
        sharing_enabled,
        postgres_enabled,
        auto_sync,
        interval_minutes,
        port,
        tls_mode,
        display_name,
        source_time_zone,
        source_date_order,
        max_age_days,
    };
    state.next_sync = None;
    state.sync_state = "idle";
    state.sync_label.clear();
    Ok(json!({
        "settings": state.public_settings(),
        "copied": false,
        "simulated": true,
        "message": "Réglages enregistrés dans la simulation. La réplique et le dossier restent locaux ; aucun mot de passe conservé.",
    }))
}

pub(super) fn tick(demo: &mut Demo) -> Local<Value> {
    let skip = {
        let settings = &demo.sim_library.settings;
        !settings.sharing_enabled
            || !settings.auto_sync
            || demo
                .sim_library
                .next_sync
                .is_some_and(|next| next > now_secs())
    };
    if skip {
        Ok(json!({"skipped": true, "simulated": true}))
    } else {
        sync(demo)
    }
}

pub(super) fn sync(demo: &mut Demo) -> Local<Value> {
    if !demo.sim_library.settings.sharing_enabled {
        return Err(
            "Choisissez un mode de partage dans les réglages de simulation pour tester la synchronisation.",
        );
    }
    let now = now_secs();
    if demo.library.rows.is_empty() {
        demo.library = demo.snapshot()?
    }
    // Normalize observation timestamps, preserving all ticket and journal data.
    let mut tickets = std::collections::BTreeMap::new();
    for row in &demo.library.rows {
        let id = row.doc["key"].as_str().ok_or(BAD)?.to_owned();
        let mut doc = row.doc.clone();
        doc["readAt"] = Value::Null;
        doc["detail"]["readAt"] = Value::Null;
        if tickets.insert(id, doc).is_some() {
            return Err(BAD);
        }
    }
    let pushed = tickets
        .iter()
        .filter(|(k, v)| demo.sim_library.replica.get(*k) != Some(*v))
        .count();
    demo.sim_library.replica.extend(tickets);
    let team = demo.space.replicate(&mut demo.sim_library.team);
    let label = format!(
        "Simulation synchronisée · {} envois locaux, 0 réceptions locales",
        pushed + team
    );
    demo.sim_library.sync_state = "ready";
    demo.sim_library.sync_error.clear();
    demo.sim_library.sync_label = label.clone();
    demo.sim_library.last_success = Some(now);
    demo.sim_library.next_sync = if demo.sim_library.settings.auto_sync {
        Some(
            now + demo
                .sim_library
                .settings
                .interval_minutes
                .saturating_mul(60),
        )
    } else {
        None
    };
    Ok(json!({
        "message": label,
        "tickets": {"pushed": pushed, "pulled": 0, "pending": 0, "conflicts": 0},
        "team": {"pushed": team, "pulled": 0, "pending": 0, "conflicts": 0},
        "pending": 0,
        "simulated": true,
    }))
}

pub(super) fn connection_test() -> Value {
    json!({
        "success": true,
        "simulated": true,
        "message": "Connexion simulée : la réplique d’équipe reste dans le dossier de simulation. Aucun serveur contacté.",
    })
}

pub(super) fn folder_pick() -> Value {
    json!({"folder": SIM_LOCAL_FOLDER, "cancelled": false, "simulated": true})
}

pub(super) fn shared_folder_pick() -> Value {
    json!({"folder": SIM_SHARED_FOLDER, "cancelled": false, "simulated": true})
}

fn get_u64(obj: &Value, key: &str) -> Local<Option<u64>> {
    match obj.get(key) {
        None | Some(Value::Null) => Ok(None),
        Some(value) => value.as_u64().map(Some).ok_or(BAD),
    }
}

fn get_bool(obj: &Value, key: &str) -> Local<Option<bool>> {
    match obj.get(key) {
        None | Some(Value::Null) => Ok(None),
        Some(value) => value.as_bool().map(Some).ok_or(BAD),
    }
}

fn now_secs() -> u64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|duration| duration.as_secs())
        .unwrap_or(0)
}

fn iso8601(secs: u64) -> String {
    chrono::DateTime::from_timestamp(secs as i64, 0)
        .map(|d| d.to_rfc3339_opts(chrono::SecondsFormat::Secs, true))
        .unwrap_or_default()
}
#[cfg(test)]
mod tests;
