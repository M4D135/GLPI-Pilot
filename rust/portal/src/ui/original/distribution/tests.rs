use super::*;
use std::fs;
struct Area(PathBuf);
impl Area {
    fn new() -> Self {
        let path = std::env::temp_dir().join(format!("glpi-{}", team::guid().unwrap()));
        fs::create_dir(&path).unwrap();
        Self(path)
    }
}
impl Drop for Area {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}
fn reference() -> Value {
    serde_json::from_str(include_str!("../../../../../parity/distribution.json")).unwrap()
}
fn doc() -> Value {
    json!({"Schema":"glpi-pilot.deployment","SchemaVersion":1,"AppVersion":"6.3.1","Settings":reference()["appearance"],
 "UpdatePolicy":{"RequireSignature":false,"TrustedPublisherSha256":""},"Options":{},"Library":{},"Assistant":{}})
}
#[test]
fn appearance_projection_compares_631_admission() {
    let vectors = reference();
    for case in vectors["checks"].as_array().unwrap() {
        let mut value = doc();
        match case["name"].as_str().unwrap() {
            "original" | "repeat" => {}
            "dark" => value["Settings"]["Theme"] = json!("dark"),
            "schema" => value["SchemaVersion"] = json!(2),
            "old" => value["AppVersion"] = json!("old"),
            "missing" => {
                value.as_object_mut().unwrap().remove("Options");
            }
            "unsigned" => {
                value["UpdatePolicy"]
                    .as_object_mut()
                    .unwrap()
                    .remove("RequireSignature");
            }
            _ => unreachable!(),
        }
        let mut bytes = value.to_string();
        if case["name"] == "repeat" {
            bytes.insert_str(1, "\"schema\":\"glpi-pilot.deployment\",")
        }
        let r = decode(bytes.as_bytes());
        assert_eq!(case["valid"], r.is_ok(), "{case}");
        if let Ok(v) = r {
            assert_eq!(case["theme"], v["theme"]);
            assert_eq!(case["zoom"], v["zoom"])
        }
    }
}
#[test]
fn approval_binds_revision_source_and_original_values() {
    let base = Area::new();
    let path = base.0.join("test.json");
    let mut value = doc();
    value["Settings"]["PortalUrl"] = json!("https://never.invalid/");
    value["Settings"]["Automation"] = json!({"CollectOnStartup":true});
    fs::write(&path, value.to_string()).unwrap();
    let mut today = preferences::defaults();
    let mut draft = Draft::prepare(path.clone(), false, &today, 4).unwrap();
    let review = draft.review();
    assert!(!review.to_string().contains("never.invalid"));
    assert!(!review.to_string().contains("CollectOnStartup"));
    let args = json!({"confirmed":true,"token":review["token"]});
    assert!(draft.valid(&args, &today, 4, None).is_ok());
    assert!(draft.valid(&review, &today, 4, None).is_err());
    assert!(draft.valid(&args, &today, 5, None).is_err());
    today["theme"] = json!("light");
    assert!(draft.valid(&args, &today, 4, None).is_err());
    today["theme"] = json!("dark");
    draft.started -= Duration::from_secs(620);
    assert!(draft.valid(&args, &today, 4, None).is_err());
    draft.started = Instant::now();
    fs::write(&path, "{}").unwrap();
    assert!(draft.valid(&args, &today, 4, None).is_err());
}
#[test]
fn decline_only_covers_the_exact_pack_and_backup_is_reusable() {
    let base = Area::new();
    let seed = base.0.join("GLPI-Pilot.deployment.json");
    let mut value = doc();
    fs::write(&seed, value.to_string()).unwrap();
    let today = preferences::defaults();
    let mut state = pack::deployment(&base.0).unwrap();
    offer(&mut state, &base.0, &today, 1).unwrap();
    assert_eq!(state["offer"]["available"], true);
    let sha = state["offer"]["sha256"].as_str().unwrap();
    team::write(
        &base.0.join(RECEIPT),
        &workspace::sealed(&receipt(sha)).unwrap(),
        false,
    )
    .unwrap();
    offer(&mut state, &base.0, &today, 1).unwrap();
    assert_eq!(state["offer"]["available"], false);
    value["Settings"]["InterfaceZoomPercent"] = json!(125);
    fs::write(&seed, value.to_string()).unwrap();
    offer(&mut state, &base.0, &today, 1).unwrap();
    assert_eq!(state["offer"]["available"], true);
    let old = backup(&base.0, &today).unwrap();
    let mut bytes = read(&old).unwrap();
    assert_eq!(restore(&old, &bytes, &today).unwrap(), appearance(&today));
    bytes[0] ^= 1;
    assert!(restore(&old, &bytes, &today).is_err());
}
#[test]
fn parts_keep_personal_data_out() {
    let mut value = preferences::defaults();
    assert_eq!(contract::parts(&value)[2]["count"], 0);
    value["queries"]["queries"]
        .as_array_mut()
        .unwrap()
        .push(json!({"id":"local","title":"private_note"}));
    value["dashboard"]["personalLayout"] = json!({"boards":[{"title":"private_note"}]});
    let list = contract::parts(&value);
    assert_eq!(list[2]["count"], 1);
    assert_eq!(list[5]["selected"], false);
    assert!(!list.to_string().contains("private_note"));
}
