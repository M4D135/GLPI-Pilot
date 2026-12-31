use super::*;

struct Fixture(std::path::PathBuf);
impl Fixture {
    fn new() -> Self {
        let dir =
            std::env::temp_dir().join(format!("glpi-calendar-clashes-{}", team::guid().unwrap()));
        std::fs::create_dir(&dir).unwrap();
        Self(dir)
    }
    fn open(&self) -> Store {
        Store::open(&self.0, "https://calendar.invalid/", Role::Tech).unwrap()
    }
    fn seed(&self, s: &Value) {
        let mut store = self.open();
        if s["group"].is_null() {
            store
                .seed_clashes(
                    None,
                    vec![serde_json::from_str(&s["latest"].to_string()).unwrap()],
                )
                .unwrap();
        } else {
            let mut raw = s["group"].clone();
            let rows = serde_json::from_str(
                &raw.as_object_mut()
                    .unwrap()
                    .remove("latest")
                    .unwrap()
                    .to_string(),
            )
            .unwrap();
            let group: Group = serde_json::from_str(&raw.to_string()).unwrap();
            store.seed_clashes(Some(group), rows).unwrap();
        }
    }
    fn call(
        &self,
        state: &mut Reviews,
        op: &str,
        a: &Value,
        role: Role,
        io: &mut Probe,
    ) -> Local<Value> {
        slots::access(role)?;
        let store = self.open();
        let (cache, mode) = store.agenda_snapshot(role)?;
        let plan = Plan::collect(&cache, mode)?;
        let tx = Transaction {
            view: view::Context {
                plan: &plan,
                tours: None,
                settings: &Value::Null,
                catalog: &[],
                due: &[],
                teams: &[],
                personal: "",
                loaded: false,
                revision: 0,
                now: io.stamp.parse::<Instant>().unwrap(),
                zone: "Europe/Paris",
                simulated: false,
            },
            store: &store,
            cache: &cache,
            author: "Technicien",
            role,
        };
        state.bind(format!("{}-{:?}-{}", store.scope(), role, cache.identity));
        state.request(&tx, op, a, io)
    }
}
impl Drop for Fixture {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
#[derive(Default)]
struct Probe {
    file: String,
    exported: Value,
    serial: usize,
    stamp: String,
    blocked: bool,
}
impl LocalIo for Probe {
    fn token(&mut self) -> Local<String> {
        self.serial += 1;
        Ok(format!("e{:031}", self.serial))
    }
    fn guard(&self) -> Local<()> {
        if self.blocked { Err(PROFILE) } else { Ok(()) }
    }
    fn now(&self) -> String {
        self.stamp.clone()
    }
    fn export(&mut self, doc: &Value) -> Local<Value> {
        if self.file.is_empty() {
            return Ok(json!({"cancelled":true}));
        }
        host::separate(&self.file, "active")?;
        self.exported = serde_json::from_slice(&team::wire(doc, false)?).unwrap();
        Ok(json!({"cancelled":false,"path":self.file}))
    }
}
fn fixture() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../../../../../parity/calendarclashes-session.json"
    ))
    .unwrap()
}
#[test]
fn calendar_clashes_640_replays_51_calls_with_reopened_queue_and_full_exports() {
    let data = fixture();
    let scratch = Fixture::new();
    let calls = data["calls"].as_array().unwrap();
    let mut state = Reviews::default();
    let mut io = Probe {
        stamp: data["at"].as_str().unwrap().to_owned(),
        ..Default::default()
    };
    let (mut failed, mut resolved, mut exports) = (0, 0, 0);
    for (i, c) in calls.iter().enumerate() {
        if let Some(n) = c["seed"].as_u64() {
            scratch.seed(&data["snapshots"][n as usize]);
        }
        io.file = c["file"].as_str().unwrap().to_owned();
        io.exported = Value::Null;
        let op = c["op"].as_str().unwrap();
        let role = Role::parse(c["role"].as_str().unwrap()).unwrap();
        let tag = format!("#{i} {op}");
        let before = {
            let store = scratch.open();
            serde_json::to_value(store.calendar_cache().0).unwrap()
        };
        let reply = scratch.call(&mut state, op, &c["input"], role, &mut io);
        let mut notices = json!([]);
        let store = scratch.open();
        let cache = store.calendar_cache().0;
        match reply {
            Err(e) => {
                assert_eq!(c["error"], e, "{tag}");
                assert!(c["result"].is_null(), "{tag}");
                failed += 1;
            }
            Ok(result) => {
                assert_eq!(c["error"], "", "{tag}");
                assert_eq!(c["result"], result, "{tag}");
                if result["resolved"] == true {
                    resolved += 1;
                    notices = Value::Array(
                        events()
                            .into_iter()
                            .map(|(name, data)| json!({"name":name,"data":data}))
                            .collect(),
                    );
                    let rows = c["saved"].as_array().unwrap();
                    for row in rows {
                        let p = &cache.pending[row["id"].as_str().unwrap()];
                        assert_eq!(
                            p.base_revision,
                            row["centralRevision"].as_u64().unwrap(),
                            "{tag}"
                        );
                        assert_eq!(&serde_json::to_value(&p.item).unwrap(), row, "{tag}");
                    }
                }
            }
        }
        if c["saved"].is_null() {
            assert_eq!(before, serde_json::to_value(cache).unwrap(), "{tag}")
        }
        if !io.exported.is_null() {
            exports += 1;
        }
        assert_eq!(io.exported, c["exported"], "{tag}");
        assert_eq!(notices, c["events"], "{tag}");
        assert_eq!(
            cache.clashes.unresolved() as u64,
            c["after"].as_u64().unwrap(),
            "{tag}"
        );
    }
    assert_eq!(
        (calls.len(), failed, resolved, exports, io.serial),
        (51, 28, 5, 2, 6)
    );
}
#[test]
fn calendar_clashes_expire_after_ten_reviews_and_scope_or_permission_changes() {
    let data = fixture();
    let scratch = Fixture::new();
    scratch.seed(&data["snapshots"][0]);
    let mut state = Reviews::default();
    let mut io = Probe {
        stamp: data["at"].as_str().unwrap().to_owned(),
        ..Default::default()
    };
    let mut tickets = Vec::new();
    for _ in 0..11 {
        let v = scratch
            .call(
                &mut state,
                OPS[1],
                &data["calls"][18]["input"],
                Role::Tech,
                &mut io,
            )
            .unwrap();
        tickets.push(v["token"].clone());
    }
    let resolve = |token: &Value| json!({"token":token,"choice":"current"});
    assert_eq!(
        scratch
            .call(
                &mut state,
                OPS[3],
                &resolve(&tickets[0]),
                Role::Tech,
                &mut io
            )
            .unwrap_err(),
        GONE
    );
    state.active.back_mut().unwrap().until = Clock::now();
    assert_eq!(
        scratch
            .call(
                &mut state,
                OPS[3],
                &resolve(&tickets[10]),
                Role::Tech,
                &mut io
            )
            .unwrap_err(),
        GONE
    );
    io.blocked = true;
    assert_eq!(
        scratch
            .call(
                &mut state,
                OPS[3],
                &resolve(&tickets[9]),
                Role::Tech,
                &mut io
            )
            .unwrap_err(),
        PROFILE
    );
    io.blocked = false;
    assert_eq!(
        scratch
            .call(
                &mut state,
                OPS[3],
                &resolve(&tickets[9]),
                Role::Admin,
                &mut io
            )
            .unwrap_err(),
        GONE
    );
    let store = scratch.open();
    assert!(store.calendar_cache().0.pending.is_empty());
    assert_eq!(store.calendar_cache().0.clashes.unresolved(), 1);
    assert_eq!(host::separate("BASE.db-WAL", "base.db"), Err(CANNOT_EXPORT));
}
