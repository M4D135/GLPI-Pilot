//! Adapt an existing complete 6.3.1 template. Never synthesize empty sections
//! in place of site-specific settings. Never import the template into this profile.
use super::*;

fn forbidden(v: &Value) -> bool {
    match v {
        Value::Array(a) => a.iter().any(forbidden),
        Value::Object(o) => o.iter().any(|(key, v)| {
            matches!(
                key.to_ascii_lowercase().as_str(),
                "protectedpassword"
                    | "passwordbinding"
                    | "protectedapikey"
                    | "keyendpoint"
                    | "password"
                    | "apikey"
                    | "token"
                    | "authorization"
                    | "collectonstartup"
            ) || forbidden(v)
        }),
        _ => false,
    }
}
fn replace(target: &mut Value, key: &str, v: Value) -> Local<()> {
    let field = target
        .as_object_mut()
        .and_then(|o| o.iter_mut().find(|(k, _)| k.eq_ignore_ascii_case(key)))
        .ok_or(INVALID)?;
    *field.1 = v;
    Ok(())
}
pub(super) fn write_template(bytes: &[u8], current: &Value) -> Local<Vec<u8>> {
    decode(bytes)?;
    let mut doc = bridge::configuration_document(std::str::from_utf8(bytes).map_err(|_| INVALID)?)
        .ok_or(INVALID)?;
    if forbidden(&doc) || !doc["Settings"]["Interface"].is_object() {
        return Err(
            "Utilisez une configuration complète exportée depuis un profil de diffusion, sans données de connexion ni collecte au démarrage.",
        );
    }
    let choice = appearance(current);
    let s = &mut doc["Settings"];
    replace(s, "Theme", choice["theme"].clone())?;
    replace(s, "InterfaceZoomPercent", choice["zoom"].clone())?;
    for (name, value) in choice["preferences"].as_object().ok_or(INVALID)? {
        replace(&mut s["Interface"], name, value.clone())?;
    }
    replace(&mut doc, "AppVersion", json!(PRODUCT))?;
    let result = serde_json::to_vec_pretty(&doc).map_err(|_| INVALID)?;
    if decode(&result)? != choice {
        return Err(INVALID);
    }
    Ok(result)
}
fn save(
    source: &Path,
    old: &[u8],
    target: &Path,
    bytes: &[u8],
    overwrite: bool,
    valid: impl Fn() -> Local<()>,
) -> Local<Option<PathBuf>> {
    metrics::file_path(target.to_str().ok_or(INVALID)?, "json")?;
    let check = || {
        valid()?;
        if read(source)? != old {
            return Err(STALE);
        }
        Ok(())
    };
    check()?;
    let backup = if overwrite {
        if source != target {
            return Err(STALE);
        }
        let backup = target.with_file_name(format!("GLPI-Pilot-{}.backup.json", team::guid()?));
        team::write_checked(&backup, old, false, check)?;
        if read(&backup)? != old {
            return Err(STALE);
        }
        Some(backup)
    } else {
        None
    };
    team::write_checked(target, bytes, overwrite, check)?;
    if read(target)? != bytes {
        return Err(
            "Le fichier a changé après l’enregistrement. Vérifiez le dossier de diffusion.",
        );
    }
    Ok(backup)
}
impl Host {
    pub(super) fn write_deployment(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        args: &Value,
        default: bool,
    ) -> Local<Value> {
        let epoch = policy::generation();
        let profile = self.profile;
        if profile.active() != Role::Admin {
            return Err(PROFILE);
        }
        let state = pack::deployment(&pack::root()?)?;
        let path = seed_path(&state)?;
        let expected = args["expectedSha256"].as_str().unwrap_or("");
        if default && (args["confirmed"] != true || state["defaultSha256"] != expected) {
            return Err(STALE);
        }
        let overwrite = default && !expected.is_empty();
        let mut from = path;
        if state["seedStatus"] == "absent" {
            let mut selected = None;
            if !web.confirming(id,||{
                if !win.confirm("Sélectionnez un modèle complet de diffusion 6.3.1. La présentation de ce poste remplacera celle du modèle. Les autres réglages du modèle seront conservés."){return false}
                selected=Some(files::dialog(win,None,"","Configuration de diffusion\0*.json\0"));true
            }){return Ok(json!({"cancelled":true}))}
            from = match selected.ok_or(STALE)? {
                Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                v => v?,
            };
        }
        let old = read(&from)?;
        if overwrite && digest(&old) != expected {
            return Err(STALE);
        }
        let bytes = write_template(&old, &self.settings.value)?;
        let target = if default {
            PathBuf::from(state["defaultPath"].as_str().ok_or(STALE)?)
        } else {
            let mut selected = None;
            if !web.confirming(id, || {
                selected = Some(files::dialog(
                    win,
                    Some("json"),
                    "GLPI-Pilot.deployment.json",
                    "Configuration de diffusion\0*.json\0",
                ));
                true
            }) {
                return Ok(json!({"cancelled":true}));
            }
            match selected.ok_or(STALE)? {
                Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                v => v?,
            }
        };
        let local = work::local(false)?;
        if target
            .to_string_lossy()
            .to_lowercase()
            .starts_with(&local.to_string_lossy().to_lowercase())
        {
            return Err(INVALID);
        }
        let prompt = format!(
            "Enregistrer en clair la présentation de ce profil et les autres paramètres du modèle, y compris les sources et la politique de mise à jour ?\nModèle • {}\nDestination • {}\nAucun autre réglage de ce poste ne sera exporté.",
            from.display(),
            target.display()
        );
        if !web.confirming(id, || win.confirm(&prompt)) {
            return Ok(json!({"cancelled":true}));
        }
        let valid = || {
            guard(profile, epoch)?;
            if web.local_source().is_none() || pack::deployment(&pack::root()?)? != state {
                return Err(STALE);
            }
            Ok(())
        };
        valid()?;
        if default {
            team::make_local(target.parent().ok_or(INVALID)?)?;
        }
        let backup = save(&from, &old, &target, &bytes, overwrite, valid)?;
        self.distribution_draft = None;
        let mut reply = json!({"cancelled":false,"path":target,"sha256":digest(&bytes),"fileName":state["fileName"],"backupPath":backup});
        if default {
            reply["state"] = self.distribution_state()?;
        }
        Ok(reply)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn published_template_cross_read() {
        let mut current = preferences::defaults();
        current["theme"] = json!("dark");
        current["interfaceZoomPercent"] = json!(120);
        let fixture = if let Some(dir) = std::env::var_os("GLPI_TEST_EXPORT_DIR") {
            let dir = PathBuf::from(dir);
            let input = read(&dir.join("export-template.json")).unwrap();
            let output = write_template(&input, &current).unwrap();
            team::write(&dir.join("export-output.json"), &output, false).unwrap();
            input
        } else {
            let d: Value =
                serde_json::from_str(include_str!("../../../../../parity/distribution.json"))
                    .unwrap();
            json!({"Settings":d["appearance"],"Schema":"glpi-pilot.deployment","SchemaVersion":1,"AppVersion":"6.3.1","Options":{"keep":23},"UpdatePolicy":{"RequireSignature":true,"TrustedPublisherSha256":""},"Library":{},"Assistant":{}}).to_string().into_bytes()
        };
        let dir = std::env::temp_dir().join(team::guid().unwrap());
        std::fs::create_dir(&dir).unwrap();
        let from = dir.join("test.json");
        let target = dir.join("result.json");
        let bytes = write_template(&fixture, &current).unwrap();
        let reference: Value =
            serde_json::from_str(include_str!("../../../../../parity/deployment-save.json"))
                .unwrap();
        let mut v: Value = serde_json::from_slice(&fixture).unwrap();
        let after: Value = serde_json::from_slice(&bytes).unwrap();
        assert_eq!(after["Settings"]["Theme"], reference["Theme"]);
        assert_eq!(
            after["Settings"]["InterfaceZoomPercent"],
            reference["InterfaceZoomPercent"]
        );
        for k in ["library", "policy", "options", "assistant"] {
            assert_eq!(reference[k], true);
        }
        for k in ["Options", "Library", "Assistant", "UpdatePolicy"] {
            assert_eq!(v[k], after[k])
        }
        v["Settings"]["Automation"] = json!({"CollectOnStartup":true});
        assert!(write_template(v.to_string().as_bytes(), &current).is_err());
        v["Settings"]["Automation"] = json!({});
        v["Library"]["passwordBinding"] = json!("x");
        assert!(write_template(v.to_string().as_bytes(), &current).is_err());
        team::write(&from, &fixture, false).unwrap();
        let create = || save(&from, &fixture, &target, &bytes, false, || Ok(()));
        assert!(create().unwrap().is_none());
        assert!(create().is_err());
        assert!(save(&from, &fixture, &from, &bytes, true, || Err(STALE)).is_err());
        let backup = save(&from, &fixture, &from, &bytes, true, || Ok(()))
            .unwrap()
            .unwrap();
        assert_eq!(read(&backup).unwrap(), fixture);
        assert!(save(&from, &fixture, &from, &bytes, true, || Ok(())).is_err());
        assert_eq!(read(&from).unwrap(), bytes);
        std::fs::remove_dir_all(dir).unwrap();
    }
}
