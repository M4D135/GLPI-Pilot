use super::*;
use base64::{Engine as _, engine::general_purpose::STANDARD};

struct Temp(std::path::PathBuf);
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
fn measures(v: &mut Value, expected: &Value) {
    for k in ["straightLineDistanceKm", "latitude", "longitude"] {
        if let (Some(a), Some(b)) = (v[k].as_f64(), expected[k].as_f64()) {
            assert!((a - b).abs() < 1e-9, "{a} {b}");
            v[k] = expected[k].clone();
        }
    }
    if let Some(items) = v.get_mut("items").and_then(Value::as_array_mut) {
        for (i, item) in items.iter_mut().enumerate() {
            measures(item, &expected["items"][i])
        }
    }
}
#[test]
fn grouping_compares_42_calls_orders_disclosure_and_csv_against_640() {
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../../../../parity/tourgrouping-session.json"
    ))
    .unwrap();
    let dir = Temp(std::env::temp_dir().join(format!("glpi-grouping-{}", team::guid().unwrap())));
    let mut book = Book::default();
    let mut file = None;
    let mut previous = -1;
    let mut rev = 0;
    let mut failures = Vec::new();
    let mut counts = (0, 0, 0);
    for (i, c) in rows(&data, "calls").unwrap().iter().enumerate() {
        counts.0 += 1;
        let n = c["source"].as_i64().unwrap();
        let data_source = if n < 0 {
            &Value::Null
        } else {
            &data["sources"][n as usize]
        };
        if previous != n {
            previous = n;
            let mut loaded = super::super::super::tests::source(data_source);
            loaded.loaded_at = s(data_source, "extractedAt").into();
            loaded.browser = overrides::canonical(s(data_source, "url"));
            loaded.fingerprint = loaded.browser.as_deref().map(crate::hash);
            file = Some(loaded);
            rev += 1;
        }
        assert_eq!(json!(rev), c["revision"]);
        let cities = &data["cities"];
        let ctx = Context {
            role: if c["role"] == "user" {
                Role::User
            } else {
                Role::Tech
            },
            revision: rev,
            saved: cities,
            effective: cities,
            file: file.as_ref(),
            historical: false,
        };
        let key = overrides::source(
            &json!({"provenance":{"sourceKind":"browser","requestedUrl":data_source["url"]}}),
        );
        let access = Access {
            root: Some(&dir.0),
            source: &key,
            prefs: None,
            search: None,
        };
        let op = format!("terrain.tours.{}", s(c, "name"));
        let tag = format!("{i} {op}");
        let mut dialogs = 0;
        let mut csv = Value::Null;
        let result = book.group(
            &ctx,
            access,
            &op,
            &c["input"],
            || Ok(()),
            |table| {
                dialogs += 1;
                let Some(name) = c["save"].as_str() else {
                    return Ok(json!({"cancelled":true}));
                };
                let format = extension(Path::new(name))?;
                csv = json!(STANDARD.encode(encode(&table, format)?));
                assert!(encode(&table, "xlsx")?.starts_with(b"PK"));
                counts.2 += 1;
                Ok(json!({"path":name,"rows":table.rows().len()}))
            },
        );
        let (mut value, err) = match result {
            Ok(v) => (v, ""),
            Err(e) => {
                counts.1 += 1;
                (Value::Null, e)
            }
        };
        measures(&mut value, &c["result"]);
        let diff = super::super::super::decisions::differences;
        diff(
            &format!("{tag} error"),
            &json!(err),
            &c["error"],
            &mut failures,
        );
        diff(&tag, &value, &c["result"], &mut failures);
        diff(
            &format!("{tag} dialogs"),
            &json!(dialogs),
            &c["dialogs"],
            &mut failures,
        );
        if csv != c["csv"] {
            let actual = STANDARD.decode(csv.as_str().unwrap_or_default()).unwrap();
            let wanted = STANDARD
                .decode(c["csv"].as_str().unwrap_or_default())
                .unwrap();
            let first = actual
                .iter()
                .zip(&wanted)
                .take_while(|(a, b)| a == b)
                .count();
            failures.push(format!(
                "{tag} CSV byte {first}: {:?} / {:?}",
                String::from_utf8_lossy(&actual[first..actual.len().min(first + 80)]),
                String::from_utf8_lossy(&wanted[first..wanted.len().min(first + 80)])
            ));
        }
        let orders = handler::read(&dir.0).unwrap();
        let mut profiles = json!({});
        for (k, v) in orders["profiles"].as_object().unwrap() {
            profiles[k] = v["cityIds"].clone();
            chrono::DateTime::parse_from_rfc3339(s(v, "updatedUtc")).unwrap();
        }
        diff(
            &format!("{tag} orders"),
            &profiles,
            &c["orders"],
            &mut failures,
        );
        assert_eq!(c["next"], rev);
    }
    assert!(failures.is_empty(), "{}", failures.join("\n"));
    assert_eq!(counts, (42, 21, 1));
}
