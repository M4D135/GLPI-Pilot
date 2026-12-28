use super::*;
use base64::{Engine, engine::general_purpose::STANDARD};
use serde_json::{Value, json};
#[test]
fn copies_reference_631_bytes_and_refusals() {
    let cases: Vec<Value> =
        serde_json::from_str(include_str!("../../../parity/files.json")).unwrap();
    let (mut rejected, mut compared) = (0, 0);
    for (i, c) in cases.iter().enumerate() {
        let result = if c["body"].is_null() {
            Table::parse(c["text"].as_str().unwrap(), "", false)
        } else {
            parse(
                &STANDARD.decode(c["body"].as_str().unwrap()).unwrap(),
                c["ext"].as_str().unwrap(),
            )
        };
        let t = match result {
            Err(e) => {
                assert_eq!(c["error"], e, "case {i}");
                rejected += 1;
                continue;
            }
            Ok(t) => t,
        };
        assert_eq!(json!(t.headers), c["headers"], "case {i}");
        assert_eq!(json!(t.count()), c["rowCount"]);
        assert_eq!(json!(t.tabular), c["tabular"]);
        assert_eq!(json!(t.suggested), c["suggestedColumns"], "case {i}");
        assert_eq!(json!(t.warnings), c["warnings"], "case {i}");
        for p in c["plans"].as_array().unwrap() {
            for (fmt, bytes) in p["copies"].as_object().unwrap() {
                let plan = t
                    .plan(
                        fmt,
                        serde_json::from_value(p["columns"].clone()).unwrap(),
                        p["scrub"].as_bool().unwrap(),
                    )
                    .unwrap();
                assert_eq!(json!(t.preview(&plan).unwrap()), p["preview"], "case {i}");
                let expected = STANDARD.decode(bytes.as_str().unwrap()).unwrap();
                assert_eq!(
                    String::from_utf8(t.export(&plan).unwrap()).unwrap(),
                    String::from_utf8(expected).unwrap(),
                    "case {i} {fmt}"
                );
                compared += 1;
            }
        }
    }
    assert_eq!((rejected, compared), (7, 256));
}
#[test]
fn copies_strict_bounds_and_options() {
    assert!(parse(&[0xff, 0xfe, 0x20], "txt").is_err());
    assert!(parse(&[0xef, 0xbb, 0xbf, 0xff], "txt").is_err());
    assert!(Table::parse(&"😀".repeat(16384), "txt", false).is_err());
    assert!(Table::parse(&"a\n".repeat(100001), "txt", false).is_err());
    let t = Table::parse("a\tb\nun\tdeux", "", false).unwrap();
    assert!(t.plan("csv", vec![0, 0], true).is_err());
    assert!(t.plan("csv", vec![2], true).is_err());
    assert!(t.plan("exe", vec![], true).is_err());
}
fn active() -> Owner {
    Owner::new("https://glpi.invalid/", Role::Tech, false, false).unwrap()
}
#[test]
fn copies_scoped_expiry_drop_after_save_and_no_overwrite() {
    let owner = active();
    assert!(Owner::new("A", Role::User, false, false).is_err());
    assert!(Owner::new("A", Role::Admin, true, false).is_err());
    assert!(Owner::new("A", Role::Tech, false, true).is_err());
    let dir = std::env::temp_dir().join(team::guid().unwrap());
    std::fs::create_dir(&dir).unwrap();
    let src = dir.join("original.csv");
    let dst = dir.join("sortie.csv");
    std::fs::write(&src, "Nom;Équipe\nTest;Nord").unwrap();
    let mut s = Session::load(owner.clone(), &src).unwrap();
    let (old, _) = s.preview(&owner, "csv;1;oui").unwrap();
    assert!(s.preview(&owner, "csv;1,1;oui").is_err());
    assert!(s.save(&dst, &old, true, || Ok(active())).is_err());
    let (code, _) = s.preview(&owner, "csv;1;oui").unwrap();
    assert!(s.save(&dst, &code, false, || Ok(active())).is_err());
    assert!(s.save(&src, &code, true, || Ok(active())).is_err());
    assert!(
        s.save(&dst.with_extension("exe"), &code, true, || Ok(active()))
            .is_err()
    );
    assert!(
        s.save(&dir.join("LPT¹.csv"), &code, true, || Ok(active()))
            .is_err()
    );
    assert!(
        s.save(&dir.join("other.csv:out.csv"), &code, true, || Ok(active()))
            .is_err()
    );
    assert!(s.folder(&owner).is_err());
    let count = std::cell::Cell::new(0);
    assert!(
        s.save(&dst, &code, true, || {
            count.set(count.get() + 1);
            if count.get() < 3 {
                Ok(active())
            } else {
                Owner::new("B", Role::Admin, false, false)
            }
        })
        .is_err()
    );
    assert_eq!(count.get(), 3);
    assert_eq!(std::fs::read_dir(&dir).unwrap().count(), 1);
    std::fs::write(&src, "Nom;Équipe\nRemplacement;Sud").unwrap();
    s.save(&dst, &code, true, || Ok(active())).unwrap();
    assert!(s.overview().is_err());
    assert!(s.save(&dst, &code, true, || Ok(active())).is_err());
    assert_eq!(s.folder(&owner).unwrap(), dir);
    assert!(
        s.folder(&Owner::new("other", Role::Tech, false, false).unwrap())
            .is_err()
    );
    assert!(
        s.folder(&Owner::new(&owner.site, Role::Admin, false, false).unwrap())
            .is_err()
    );
    assert_eq!(
        std::fs::read_to_string(&dst).unwrap(),
        "\u{feff}\"Colonne 1\";\"Équipe\"\r\n\"\";\"Nord\"\r\n"
    );
    s.until = Instant::now();
    assert!(s.folder(&owner).is_err());
    std::fs::remove_dir_all(dir).unwrap();
}
#[test]
fn copies_no_rows_in_assistant_or_weakened_mask() {
    let owner = active();
    let mut s = Session::paste(owner.clone(), "Nom;Équipe\nExemple;Nord").unwrap();
    assert!(s.overview().unwrap().contains("Équipe"));
    assert!(!s.outline().unwrap().contains("Exemple"));
    for input in [
        "",
        r#"{"columns":[0],"format":"csv"}"#,
        r#"{"columns":[],"format":"exe"}"#,
        r#"{"columns":[],"format":"csv","path":"out.csv"}"#,
    ] {
        assert_eq!(s.suggest(input).unwrap(), ("xlsx;1;oui".to_owned(), false));
    }
    assert_eq!(
        s.suggest(r#"{"format":"md","columns":[2]}"#).unwrap(),
        ("md;1,2;oui".to_owned(), true)
    );
    s.until = Instant::now();
    assert!(s.preview(&owner, "md;1,2;oui").is_err());
}
#[test]
fn copies_failure_after_staging_preserves_other_creator() {
    let dir = std::env::temp_dir().join(team::guid().unwrap());
    std::fs::create_dir(&dir).unwrap();
    let dst = dir.join("sortie.csv");
    let mut s = Session::paste(active(), "a\tb\n3\t4").unwrap();
    let (code, _) = s.preview(&active(), "csv;;oui").unwrap();
    let count = std::cell::Cell::new(0);
    assert!(
        s.save(&dst, &code, true, || {
            count.set(count.get() + 1);
            if count.get() == 3 {
                std::fs::write(&dst, "concurrent").unwrap()
            }
            Ok(active())
        })
        .is_err()
    );
    assert_eq!(std::fs::read_to_string(&dst).unwrap(), "concurrent");
    assert_eq!(std::fs::read_dir(&dir).unwrap().count(), 1);
    std::fs::remove_dir_all(dir).unwrap();
}

fn office_cases() -> Vec<Value> {
    serde_json::from_str(include_str!("../../../parity/office.json")).unwrap()
}
fn compare_office(c: &Value, body: &[u8]) {
    let ext = c["ext"].as_str().unwrap();
    let name = c["name"].as_str().unwrap();
    let actual = match parse(body, ext) {
        Err(_) => Value::Null,
        Ok(table) => {
            let plan = table.plan("txt", vec![], false).unwrap();
            json!({"headers":table.headers,"rowCount":table.count(),"tabular":table.tabular,"suggestedColumns":table.suggested,"warnings":table.warnings,"rows":table.preview(&plan).unwrap()})
        }
    };
    assert_eq!(actual, c["table"], "office {name}");
    if ext == "docx" {
        let parts = crate::guides::text::docx(body).ok().map(|(parts, _)| {
            parts
                .into_iter()
                .map(|p| [p.source, p.text])
                .collect::<Vec<_>>()
        });
        assert_eq!(json!(parts), c["guides"], "guide {name}")
    }
}
#[test]
fn office_reference_631_values_warnings_and_refusals() {
    let cases = office_cases();
    assert_eq!(cases.len(), 12);
    assert_eq!(cases.iter().filter(|c| c["table"].is_null()).count(), 4);
    for c in cases {
        let body = STANDARD.decode(c["body"].as_str().unwrap()).unwrap();
        compare_office(&c, &body);
        assert!(parse(&body[..body.len() / 2], c["ext"].as_str().unwrap()).is_err())
    }
}
#[test]
fn office_value_only_roundtrip() {
    let mut exported = 0;
    for c in office_cases() {
        let Some(raw) = c["source"].as_str() else {
            continue;
        };
        let ext = c["ext"].as_str().unwrap();
        let mask = c["mask"].as_bool().unwrap();
        let table = Table::parse(raw, "", false).unwrap();
        let plan = table
            .plan(ext, if mask { vec![0] } else { vec![] }, mask)
            .unwrap();
        let body = table.export(&plan).unwrap();
        compare_office(&c, &body);
        exported += 1;
        if let Some(dir) = std::env::var_os("GLPI_OFFICE_ROUNDTRIP") {
            let name = c["name"].as_str().unwrap();
            assert!(matches!(
                name,
                "xlsx-all" | "xlsx-masked" | "docx-all" | "docx-masked"
            ));
            let path = std::path::PathBuf::from(dir).join(format!("{name}.{ext}"));
            team::write(&path, &body, false).unwrap();
        }
    }
    assert_eq!(exported, 4);
}
