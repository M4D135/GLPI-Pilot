use super::*;
use std::fs;

fn oracle() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../../parity/fieldprint-session.json"
    ))
    .unwrap()
}
struct Root(PathBuf);
impl Root {
    fn new() -> Self {
        let dir = std::env::temp_dir().join(format!("glpi-brief-{}", team::guid().unwrap()));
        fs::create_dir(&dir).unwrap();
        Self(dir)
    }
}
impl Drop for Root {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}
fn catalogue_of(reference: &Value) -> Value {
    json!({"catalogue":{"references":[reference["reference"]],"categories":[reference["category"]]},"revision":0,"conflicts":0})
}
fn desk<'a>(root: &'a Root, reference: &'a Value, catalogue: &'a Value, stage: usize) -> Desk<'a> {
    Desk {
        base: &root.0,
        site: "https://calendar.invalid/glpi",
        role: Role::Tech,
        epoch: 19,
        source: &reference["source"],
        last_sync: &Value::Null,
        zone: "UTC",
        now: DateTime::parse_from_rfc3339("2026-03-26T14:12:00+00:00").unwrap(),
        catalogue,
        plans: reference["stages"][stage].as_array().unwrap(),
    }
}
fn snapshots(dir: &Path) -> BTreeMap<PathBuf, Value> {
    if !dir.exists() {
        return BTreeMap::new();
    }
    fs::read_dir(dir)
        .unwrap()
        .map(|item| {
            let p = item.unwrap().path();
            assert_eq!(p.extension().unwrap(), "v1");
            let bytes = fs::read(&p).unwrap();
            assert!(!String::from_utf8_lossy(&bytes).contains("Fields"));
            assert!(!String::from_utf8_lossy(&bytes).contains("Consignes"));
            let obj: Value = crate::workspace::unseal(&bytes).unwrap();
            (p, obj["snapshot"].clone())
        })
        .collect()
}
fn directory(desk: &Desk<'_>) -> PathBuf {
    desk.base
        .join("field-briefings")
        .join(crate::hash(desk.site))
}

#[test]
fn all_38_calls_match_html_utf8_files_baseline_fields_and_transitions() {
    let reference = oracle();
    let root = Root::new();
    let catalogue = catalogue_of(&reference);
    let mut stamps = BTreeSet::new();
    let mut tokens = BTreeMap::<String, String>::new();
    let mut prints = Prints::default();
    let calls = list(&reference, "calls");
    assert_eq!(calls.len(), 38);
    let mut matched = BTreeSet::new();
    for (n, item) in calls.iter().enumerate() {
        let mut d = desk(
            &root,
            &reference,
            &catalogue,
            item["stage"].as_u64().unwrap() as usize,
        );
        d.role = Role::parse(s(item, "role")).unwrap();
        d.now += chrono::Duration::seconds(n as i64);
        let before = snapshots(&directory(&d));
        let input = &item["input"];
        let mut args = input.clone();
        if let Some(token) = tokens.get(s(input, "token")) {
            args["token"] = json!(token);
        }
        let command = s(item, "command");
        let file = s(item, "save");
        assert!(matches!(
            file,
            "" | "test.HTML" | "fiches.txt" | "nouveau.html" | "archives.html"
        ));
        let path = (!file.is_empty()).then(|| root.0.join(file));
        let mut dialogs = 0;
        let result = prints.request(
            &d,
            &format!("field.{command}"),
            &args,
            || {
                dialogs += 1;
                Ok(path.clone())
            },
            || Ok(()),
        );
        assert_eq!(item["dialogs"], dialogs, "dialog {n}");
        let mut body = None;
        match result {
            Ok(mut actual) => {
                assert_eq!(item["error"], "", "{n}");
                if command == "report" {
                    body = Some(
                        actual
                            .as_object_mut()
                            .unwrap()
                            .remove("html")
                            .unwrap()
                            .as_str()
                            .unwrap()
                            .to_string(),
                    );
                    let raw = s(&actual, "token");
                    assert!(team::identifier(raw) && !tokens.values().any(|k| k == raw));
                    let name = format!("print{}", tokens.len() + 1);
                    tokens.insert(name.clone(), raw.to_owned());
                    actual["token"] = json!(name);
                    if !actual["previous"].is_null() {
                        assert!(stamps.contains(s(&actual, "previous")));
                        actual["previous"] = json!("@saved");
                    }
                }
                if command == "export" && actual["cancelled"] == false {
                    let p = path.as_ref().unwrap();
                    assert_eq!(actual["path"], json!(p));
                    actual["path"] = json!(file);
                    body = Some(fs::read_to_string(p).unwrap());
                }
                assert_eq!(actual, item["result"], "answer {n}");
            }
            Err(error) => {
                assert!(item["result"].is_null(), "{n} {error}");
                if error == html::ZONE {
                    // The native bridge only transports static error strings.
                    // Its refusal deliberately omits an arbitrary caller value.
                    assert_eq!(
                        item["error"],
                        format!(
                            "Le fuseau horaire « {} » n’est pas disponible sur ce poste.",
                            s(input, "timeZoneId")
                        )
                    );
                } else {
                    assert_eq!(item["error"], error, "error {n}");
                }
                assert!(!path.as_ref().is_some_and(|p| p.exists()));
            }
        }
        if let Some(text) = body {
            let page = item["page"].as_u64().unwrap() as usize;
            matched.insert(page);
            let expected = reference["pages"][page]
                .as_str()
                .unwrap()
                .replace("@minute", "26/03/2026 14:12");
            assert_eq!(text, expected, "page {page} at step {n}");
            assert!(text.contains("default-src 'none'") && !text.contains("<svg>"));
        } else {
            assert!(item["page"].is_null());
        }
        let mut after = snapshots(&directory(&d));
        assert_eq!(item["markers"], after.len());
        after.retain(|p, v| before.get(p) != Some(v));
        let mut changed = Vec::new();
        for mut snapshot in after.into_values() {
            let stamp = snapshot.as_object_mut().unwrap().remove("Created").unwrap();
            assert_eq!(
                stamp,
                d.now.to_rfc3339_opts(chrono::SecondsFormat::AutoSi, false)
            );
            stamps.insert(stamp.as_str().unwrap().to_owned());
            changed.push(snapshot);
        }
        assert_eq!(json!(changed), item["writes"], "marker {n}");
    }
    assert_eq!(matched.len(), 4);
    assert_eq!(tokens.len(), 9);
}

#[test]
fn marker_reopens_but_its_handle_is_bound_to_desktop_profile_and_site() {
    let root = Root::new();
    let reference = oracle();
    let catalogue = catalogue_of(&reference);
    let mut d = desk(&root, &reference, &catalogue, 0);
    let args = &reference["calls"][17]["input"];
    let mut prints = Prints::default();
    let report = prints
        .request(&d, "field.report", args, || panic!(), || Ok(()))
        .unwrap();
    let ack = json!({"token":report["token"]});
    assert_eq!(
        prints
            .request(&d, "field.printed", &ack, || panic!(), || Ok(()))
            .unwrap()["saved"],
        true
    );
    let mut reopened = Prints::default();
    assert_eq!(
        reopened.request(&d, "field.printed", &ack, || panic!(), || Ok(())),
        Err(EXPIRED)
    );
    assert_eq!(
        reopened
            .request(&d, "field.report", args, || panic!(), || Ok(()))
            .unwrap()["changes"],
        json!([])
    );
    let initial = snapshots(&directory(&d));
    d.epoch += 1;
    assert_eq!(
        prints.request(&d, "field.printed", &ack, || panic!(), || Ok(())),
        Err(EXPIRED)
    );
    d.epoch -= 1;
    let token = prints
        .request(&d, "field.report", args, || panic!(), || Ok(()))
        .unwrap();
    d.role = Role::Admin;
    assert_eq!(
        prints.request(&d, "field.printed", &token, || panic!(), || Ok(())),
        Err(EXPIRED)
    );
    let ack = prints
        .request(&d, "field.report", args, || panic!(), || Ok(()))
        .unwrap();
    d.site = "https://other.invalid/site";
    assert_eq!(
        prints.request(&d, "field.printed", &ack, || panic!(), || Ok(())),
        Err(EXPIRED)
    );
    assert!(
        prints
            .request(&d, "field.report", args, || panic!(), || Ok(()))
            .unwrap()["changes"]
            .is_null()
    );
    let path = initial.keys().next().unwrap();
    fs::write(path, b"broken").unwrap();
    d.site = "https://calendar.invalid/glpi";
    assert!(
        prints
            .request(&d, "field.report", args, || panic!(), || Ok(()))
            .is_err()
    );
    assert_eq!(fs::read(path).unwrap(), b"broken");
}

#[test]
fn failed_confirmation_and_existing_export_leave_no_marker_or_file_changes() {
    let root = Root::new();
    let reference = oracle();
    let catalogue = catalogue_of(&reference);
    let d = desk(&root, &reference, &catalogue, 0);
    let args = &reference["calls"][17]["input"];
    let mut prints = Prints::default();
    let out = root.0.join("existing.html");
    fs::write(&out, b"unchanged").unwrap();
    assert!(
        prints
            .request(
                &d,
                "field.export",
                args,
                || Ok(Some(out.clone())),
                || Ok(())
            )
            .is_err()
    );
    assert_eq!(fs::read(&out).unwrap(), b"unchanged");
    let new = root.0.join("new.html");
    let blocked = std::cell::Cell::new(false);
    assert_eq!(
        prints.request(
            &d,
            "field.export",
            args,
            || {
                blocked.set(true);
                Ok(Some(new.clone()))
            },
            || if blocked.get() { Err("locked") } else { Ok(()) }
        ),
        Err("locked")
    );
    assert!(!new.exists() && snapshots(&directory(&d)).is_empty());
}
#[test]
fn conflict_unverified_archive_and_closed_sheet_never_inflate_departure() {
    let root = Root::new();
    let reference = oracle();
    let catalogue = catalogue_of(&reference);
    let mut d = desk(&root, &reference, &catalogue, 0);
    let mut plans = d.plans.to_vec();
    plans[1]["conflicts"] = json!(1);
    let args = &reference["calls"][21]["input"];
    let mut prints = Prints::default();
    let conflict = Desk { plans: &plans, ..d };
    assert_eq!(
        prints.request(&conflict, "field.report", args, || panic!(), || Ok(())),
        Err(STALE_PRINT)
    );
    plans[1]["conflicts"] = json!(0);
    plans[1]["document"]["plan"]["state"] = json!("done");
    d.plans = &plans;
    let response = prints
        .request(&d, "field.report", args, || panic!(), || Ok(()))
        .unwrap();
    let body = s(&response, "html");
    assert!(body.contains("Intervention termin&#233;e"));
    assert!(body.contains("2 fiche(s) · 1 intervention(s)") && body.contains("Aucune quantité"));
    let archived = desk(&root, &reference, &catalogue, 2);
    let arc = &reference["calls"][34]["input"];
    let sheet = prints
        .request(&archived, "field.report", arc, || panic!(), || Ok(()))
        .unwrap();
    assert!(
        s(&sheet, "html").contains("ARCHIVES :") && s(&sheet, "html").contains("Aucune quantité")
    );
}
