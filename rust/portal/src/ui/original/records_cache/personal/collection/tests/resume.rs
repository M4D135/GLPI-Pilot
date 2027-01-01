use super::*;
use crate::{
    document::{Doc, IndexRow},
    library::{
        Library,
        capture::{
            self,
            desktop::{Access, Desk, Plan},
        },
    },
};

struct Temp(std::path::PathBuf);
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}

fn freeze(case: &Value) -> Plan {
    let (file, settings, source) = setup(case);
    let work = input(case, &file, &settings);
    let ctx = Context {
        work: &work,
        source: &source,
        zone: "",
        order: "",
        lookup: &|_| Ok(None),
        deferred: None,
        saved: None,
    };
    let args =
        json!({"mode":"all","scope":{"enabled":true,"ticketIds":["42","7"]},"previewToken":"p"});
    let mut session = Session::default();
    session
        .request(&ctx, "library.collection.preview", &args, || Ok("p".into()))
        .unwrap();
    let p = session.take_selection(&ctx, &args).unwrap();
    assert_eq!(
        p.ids.as_ref().unwrap(),
        &BTreeSet::from(["42".into(), "7".into()])
    );
    Plan {
        ids: p.ids,
        scope: p.selected_scope,
        inventory: p.inventory,
        list_scope: p.list_scope,
    }
}

fn stopped_pass(
    db: &Library,
    ctx: &capture::Context,
    case: &Value,
    indexed: bool,
    targeted: bool,
) -> String {
    let j = db.journal(Role::Tech, &|| Ok(())).unwrap();
    let owner = j.begin(ctx, "all", "", None, false).unwrap();
    let plan = if targeted {
        freeze(case)
    } else {
        Plan::default()
    };
    j.freeze(&owner, &plan).unwrap();
    if indexed {
        let docs = [42, 7].map(|id| {
            Doc::from_index(
                &ctx.installation,
                &ctx.reader_signature,
                IndexRow {
                    id,
                    headers: &["ID".into()],
                    cells: &[id.to_string()],
                    title: "Fiche",
                    status: "Nouveau",
                    category: "",
                    modified: "",
                    reliable: None,
                },
            )
            .unwrap()
        });
        j.index(
            &owner,
            capture::update::Index {
                installation: &ctx.installation,
                scope: "alpha",
                label: "Équipe fictive",
                all_statuses: true,
                seeds: &docs,
                limitations: &[],
                selection: None,
            },
        )
        .unwrap();
        j.previous_success_fixture(ctx, "2026-10-21T09:00:00+00:00");
    }
    j.finish(&owner, "stopped", &[]).unwrap();
    owner.id().into()
}

#[test]
fn collectionresume_640_stopped_pass_and_current_list_are_independent() {
    let reference: Value = serde_json::from_str(include_str!(
        "../../../../../../../../parity/collectionresume-session.json"
    ))
    .unwrap();
    let data = cases();
    let case = &data["cases"][0];
    assert_eq!(case["scopeFingerprint"], reference["source"]);
    let calls = reference["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 13);
    let mut checked = 0;
    for (indexed, targeted) in [(true, true), (false, true), (true, false)] {
        let tmp = Temp(std::env::temp_dir().join(format!("glpi-resume-{}", team::guid().unwrap())));
        std::fs::create_dir(&tmp.0).unwrap();
        let ctx = capture::Context {
            installation: reference["site"].as_str().unwrap().into(),
            fingerprint: "a".repeat(64),
            reader_signature: "glpi-pilot-native-visible-v1".into(),
        };
        let open = || Library::open(&tmp.0, &ctx.installation, Role::Tech).unwrap();
        let id = stopped_pass(&open(), &ctx, case, indexed, targeted);
        let db = open();
        let original = db
            .journal(Role::Tech, &|| Ok(()))
            .unwrap()
            .report(&id)
            .unwrap();
        let mut aliases = HashMap::new();
        for call in calls
            .iter()
            .filter(|v| v["indexed"] == indexed && v["targeted"] == targeted)
        {
            let name = call["name"].as_str().unwrap();
            let role = match call["role"].as_str().unwrap() {
                "admin" => Role::Admin,
                "tech" => Role::Tech,
                "user" => Role::User,
                _ => panic!(),
            };
            let journal = (role != Role::User).then(|| db.journal(role, &|| Ok(())).unwrap());
            let mut current = case.clone();
            current["scopeFingerprint"] = call["list"].clone();
            if name == "changed" {
                for row in current["rows"].as_array_mut().unwrap() {
                    row[7] = json!("Entité C");
                }
            }
            let (file, settings, source) = setup(&current);
            let mut work = input(&current, &file, &settings);
            work.role = role;
            let saved = journal.as_ref().and_then(|j| j.saved_plan(&ctx).unwrap());
            let view = Context {
                work: &work,
                source: &source,
                zone: "",
                order: "",
                lookup: &|_| Ok(None),
                deferred: None,
                saved: saved.as_ref(),
            };
            let list = Selection::current_list(&view).unwrap();
            let mut active = ctx.clone();
            if name == "foreign" {
                active.fingerprint = "b".repeat(64);
            }
            let mut desk = if name == "active" {
                Desk::start(&ctx, &"f".repeat(32), &id).unwrap()
            } else {
                Desk::default()
            };
            let access = Access {
                role,
                revision: work.revision,
                available: true,
                context: Some(&active),
                journal: journal.as_ref(),
                scope: if name == "switched" {
                    None
                } else {
                    call["session"].as_str()
                },
                list: Some(&list),
            };
            let result = desk.request(
                &access,
                "library.collection.resumePreview",
                &json!({"runId":id,"scope":"forged","currentEntities":["forged"]}),
            );
            checked += 1;
            assert_eq!(
                db.journal(Role::Tech, &|| Ok(()))
                    .unwrap()
                    .report(&id)
                    .unwrap(),
                original,
                "{name}"
            );
            if call["error"] != "" {
                assert_eq!(json!(result.unwrap_err()), call["error"], "{name}");
                continue;
            }
            let mut actual = result.unwrap();
            if targeted {
                // Both fingerprints are opaque implementation-specific ids.
                // Require a stable mapping and unchanged plan across every read.
                let scope = Session::default()
                    .request(&view, "library.collection.scope", &json!({}), || panic!())
                    .unwrap();
                assert_eq!(scope["inventory"], actual["inventory"]);
                let mut model = json!({"state":{}});
                journal
                    .as_ref()
                    .unwrap()
                    .overview(&ctx, desk.state(&ctx), scope, &mut model)
                    .unwrap();
                assert_eq!(model["inventory"], actual["inventory"]);
                for field in ["sourceFingerprint", "scopeFingerprint"] {
                    let expected = &call["result"]["inventory"][field];
                    let key = digest(expected);
                    let val = digest(&actual["inventory"][field]);
                    assert_eq!(aliases.entry(key).or_insert_with(|| val.clone()), &val);
                    actual["inventory"][field] = expected.clone();
                }
            }
            assert_eq!(actual, call["result"], "{name}");
        }
    }
    assert_eq!(checked, 13);
}
