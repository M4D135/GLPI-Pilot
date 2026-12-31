//! Persist the small history policy in the same encrypted generation as the
//! installation. No file names, archive IDs or browser parameters are accepted.
use super::*;

const MALFORMED: &str = "Les paramètres de conservation ne sont pas valides.";

pub(super) fn read(value: &Value) -> Local<Value> {
    let fields = value
        .as_object()
        .filter(|v| v.len() == 5)
        .ok_or(MALFORMED)?;
    let choice = |k: &str| fields.get(k).and_then(Value::as_bool).ok_or(MALFORMED);
    let count = |k: &str, min: i32, max: i32| {
        fields
            .get(k)
            .and_then(Value::as_i64)
            .and_then(|n| i32::try_from(n).ok())
            .map(|n| n.clamp(min, max))
            .ok_or(MALFORMED)
    };
    Ok(
        json!({"enabled":choice("enabled")?,"restoreLastOnStartup":choice("restoreLastOnStartup")?,
        "retentionDays":count("retentionDays",7,3650)?,"maximumSnapshots":count("maximumSnapshots",2,5000)?,
        "storageBudgetMb":count("storageBudgetMb",32,32768)?}),
    )
}
pub(super) fn load(saved: &Value, settings: &mut Value) -> Local<()> {
    if let Some(history) = saved.get("history") {
        let normalized = read(history)?;
        if *history != normalized {
            return Err(MALFORMED);
        }
        settings["history"] = normalized;
    }
    Ok(())
}
pub(super) fn confirmation(site: &str, old: &Value, next: &Value) -> String {
    let mut text = format!(
        "Associer la bibliothèque locale à {site} pour ce compte ? Aucune connexion ni collecte ne sera lancée."
    );
    if old["history"] != next["history"] {
        let h = &next["history"];
        let on = |key: &str| if h[key] == true { "oui" } else { "non" };
        text.push_str(&format!("\nArchiver les collectes vérifiées · {}\nRouvrir le dernier relevé au démarrage · {}\n{} jours · {} archives · {} Mio\nLa prochaine sauvegarde pourra retirer les anciennes archives non protégées au-delà de ces limites.",
            on("enabled"),on("restoreLastOnStartup"),h["retentionDays"],h["maximumSnapshots"],h["storageBudgetMb"]));
    }
    text
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn retentiondesk_640_read_and_save_on_all_roles_preserves_settings_on_refusal() {
        let fixture: Value = serde_json::from_str(include_str!(concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../parity/retentiondesk-session.json"
        )))
        .unwrap();
        let mut current = preferences::defaults();
        current["portalUrl"] = json!("https://retention.invalid/glpi/front/ticket.php");
        let mut seen = 0;
        for row in fixture["calls"].as_array().unwrap() {
            let op = row["op"].as_str().unwrap();
            if op == "capture" {
                continue;
            }
            let role = Role::parse(row["role"].as_str().unwrap()).unwrap();
            let before = current.clone();
            let result = launch::access(role, op).and_then(|_| {
                if op == "settings.get" {
                    return Ok(current["history"].clone());
                }
                assert_eq!(op, "settings.save");
                let mut next = current.clone();
                for (k, v) in row["input"].as_object().unwrap() {
                    next["history"][k] = v.clone();
                }
                let revision = if row["stale"] == true { 6 } else { 7 };
                let (saved, updated) =
                    prepare_settings(&current, &json!({"settings":next,"revision":revision}), 7)?;
                let disk: Value = workspace::unseal(&workspace::sealed(&saved)?)?;
                load(&disk, &mut current)?;
                assert_eq!(current, updated);
                Ok(current["history"].clone())
            });
            match result {
                Err(e) => {
                    assert_eq!(row["error"], e, "{seen}");
                    assert_eq!(current, before);
                }
                Ok(result) => {
                    assert_eq!(row["error"], "");
                    assert_eq!(row["result"], result, "{seen}");
                }
            }
            assert_eq!(current["history"], row["history"], "{seen}");
            seen += 1;
        }
        assert_eq!(seen, 16);
    }
    #[test]
    fn retentiondesk_legacy_settings_are_preserved_and_injected_values_rejected() {
        let mut settings = preferences::defaults();
        let before = settings.clone();
        load(&json!({}), &mut settings).unwrap();
        assert_eq!(before, settings);
        for (k, v) in [
            ("restoreLastOnStartup", json!("true")),
            ("location", json!("elsewhere")),
            ("storageBudgetMb", json!(-9)),
            ("maximumSnapshots", Value::Null),
        ] {
            let mut saved = before.clone();
            saved["history"][k] = v;
            assert!(load(&saved, &mut settings).is_err());
            assert_eq!(before, settings);
        }
    }
}
