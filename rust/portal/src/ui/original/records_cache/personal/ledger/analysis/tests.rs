use super::super::*;
use super::Session;
const SITE: &str = "https://recurrence.invalid/glpi/";

// A JSON integer may be a .NET double rendered without a decimal point.
// Only calculated floats get a tolerance. Counts and order must agree exactly.
fn compare(actual: &Value, expected: &Value, path: &str) {
    match (actual, expected) {
        (Value::Array(a), Value::Array(b)) => {
            assert_eq!(a.len(), b.len(), "{path}");
            for (i, (left, right)) in a.iter().zip(b).enumerate() {
                compare(left, right, &format!("{path}/{i}"))
            }
        }
        (Value::Object(a), Value::Object(b)) => {
            assert_eq!(
                a.len(),
                b.len(),
                "{path} {:?}",
                a.keys().collect::<Vec<_>>()
            );
            for (k, v) in b {
                compare(
                    a.get(k).unwrap_or_else(|| panic!("{path}/{k}")),
                    v,
                    &format!("{path}/{k}"),
                )
            }
        }
        (Value::Number(a), Value::Number(b)) if a.is_f64() || b.is_f64() => {
            let (x, y) = (a.as_f64().unwrap(), b.as_f64().unwrap());
            assert!((x - y).abs() <= 1e-10, "{path} {x} != {y}")
        }
        _ => assert_eq!(actual, expected, "{path}"),
    }
}
#[test]
fn longview_640_replays_four_reports_all_nine_sections_and_current_contributors() {
    let root = std::env::temp_dir().join(format!("glpi-analysis-{}", team::guid().unwrap()));
    std::fs::create_dir(&root).unwrap();
    let mut data: Value = serde_json::from_str(include_str!(
        "../../../../../../../../parity/longview-session.json"
    ))
    .unwrap();
    data["columnMappings"] = json!({"id":"ID","title":"Titre","status":"Statut","assignee":"Technicien","group":"Groupe"});
    let mut settings = crate::ui::original::preferences::defaults();
    settings["portalUrl"] = json!(format!("{SITE}front/ticket.php"));
    let now = DateTime::parse_from_rfc3339("2026-01-30T09:00:00+01:00").unwrap();
    let (file, session) = super::super::tests::populate(&root, &data, &settings, now, 7);
    let mut cache = Session::default();
    let (mut counter, mut denied) = (100, 0);
    let revision = data["revision"].as_u64().unwrap();
    let calls = data["calls"].as_array().unwrap();
    for (i, c) in calls.iter().enumerate() {
        let role = match c["role"].as_str().unwrap() {
            "admin" => Role::Admin,
            "tech" => Role::Tech,
            _ => Role::User,
        };
        let now = instant(&c["result"]["analysedAt"]).unwrap_or(now);
        let work = Work {
            role,
            settings: &settings,
            auto_read: false,
            revision,
            file: Some(&file),
            identity: "",
            now,
        };
        let op = format!("history.{}", c["name"].as_str().unwrap());
        let events = std::cell::RefCell::new(Vec::new());
        let notify = |event: Value| {
            events.borrow_mut().push(event);
            Ok(())
        };
        let reply = Book::open(&root, SITE, role, &|| Ok(())).and_then(|book| {
            cache.request(
                &book,
                &work,
                &session,
                &op,
                &c["input"],
                (
                    || {
                        let id = format!("{counter:032x}");
                        counter += 1;
                        Ok(id)
                    },
                    notify,
                ),
            )
        });
        denied += usize::from(reply.is_err());
        let tag = format!("{i} {op} {}", c["input"]["section"]);
        assert_eq!(
            reply.as_ref().err().copied().unwrap_or(""),
            c["error"],
            "{tag}"
        );
        compare(&reply.unwrap_or(Value::Null), &c["result"], &tag);
        assert_eq!(json!(events.into_inner()), c["events"], "{tag}");
    }
    assert_eq!((calls.len(), counter, denied), (49, 104, 18));
    std::fs::remove_dir_all(&root).unwrap();
}
