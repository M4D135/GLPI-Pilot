use super::*;
use std::path::PathBuf;

struct Scratch(PathBuf);
impl Scratch {
    fn new() -> Self {
        let dir = std::env::temp_dir().join(format!("glpi-populations-{}", team::guid().unwrap()));
        std::fs::create_dir(&dir).unwrap();
        Self(dir)
    }
    fn read(&self) -> Vec<Population> {
        storage::Snapshot::open(&self.0).unwrap().read().unwrap()
    }
}
impl Drop for Scratch {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
#[derive(Default)]
struct Probe {
    file: String,
    selection: Option<Vec<u8>>,
    exported: Value,
    serial: usize,
    dialogs: usize,
    blocked: bool,
    block_after: bool,
}
impl LocalIo for Probe {
    fn guard(&self) -> Local<()> {
        if self.blocked { Err(PROFILE) } else { Ok(()) }
    }
    fn select(&mut self) -> Local<Option<Vec<u8>>> {
        self.dialogs += 1;
        self.blocked = self.block_after;
        Ok(self.selection.take())
    }
    fn export(&mut self, bytes: &[u8], count: usize) -> Local<Value> {
        self.dialogs += 1;
        if self.file.is_empty() {
            return Ok(json!({"cancelled":true}));
        }
        self.exported = serde_json::from_slice(bytes).unwrap();
        assert_eq!(document::parse(bytes, &mut None)?.len(), count);
        Ok(json!({"path":self.file,"count":count}))
    }
    fn token(&mut self) -> Local<String> {
        self.serial += 1;
        Ok(format!("e{:031}", self.serial))
    }
}
#[test]
fn population_book_640_replays_80_calls_six_commands_and_ten_persisted_mutations() {
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../../parity/populationbook-session.json"
    ))
    .unwrap();
    let scratch = Scratch::new();
    let calls = data["calls"].as_array().unwrap();
    let (mut book, mut io) = (Book::default(), Probe::default());
    let mut commands = std::collections::BTreeSet::new();
    let (mut errors, mut saves) = (0, 0);
    let mut expected = json!([]);
    for (n, item) in calls.iter().enumerate() {
        let op = item["op"].as_str().unwrap();
        commands.insert(op);
        let tag = format!("#{n} {op}");
        let c = Context {
            role: Role::parse(item["role"].as_str().unwrap()).unwrap(),
            generation: 1,
            revision: item["revision"].as_u64().unwrap(),
            sites: data["sites"].as_array().unwrap(),
            source: item["source"]
                .as_u64()
                .map(|i| &data["sources"][i as usize]),
            exercise: None,
        };
        io.file = item["file"].as_str().unwrap().to_owned();
        io.selection = data["files"]
            .get(io.file.as_str())
            .map(|file| serde_json::to_vec(file).unwrap());
        io.exported = Value::Null;
        let before = io.dialogs;
        let mut events = vec![];
        match book.request(&c, Some(&scratch.0), op, &item["input"], &mut io) {
            Err(e) => {
                errors += 1;
                let message = book.message(e).unwrap_or_else(|| e.to_owned());
                assert_eq!(item["error"], message, "{tag}");
                assert!(item["result"].is_null() && item["saved"].is_null(), "{tag}");
                if c.role == Role::User {
                    assert_eq!(before, io.dialogs, "{tag}")
                }
            }
            Ok(answer) => {
                assert_eq!(item["error"], "", "{tag}");
                assert_eq!(item["result"], answer.value, "{tag}");
                if let Some(payload) = answer.event {
                    events.push(payload);
                    saves += 1;
                    expected = item["saved"].clone();
                    let raw = std::fs::read(scratch.0.join("site-populations-v1")).unwrap();
                    assert!(!String::from_utf8_lossy(&raw).contains("Recensement synthétique"));
                }
            }
        }
        assert_eq!(item["events"], Value::Array(events), "{tag}");
        assert_eq!(item["exported"], io.exported, "{tag}");
        let reopened: Vec<_> = scratch.read().iter().map(document::view).collect();
        assert_eq!(expected, Value::Array(reopened), "{tag}");
    }
    assert_eq!(
        (calls.len(), commands.len(), errors, saves, io.serial),
        (80, 6, 43, 10, 5)
    );
}

fn row(index: u32) -> Population {
    Population {
        source_key: "collecte".into(),
        site_id: format!("{index:032x}"),
        site_label: "École 🎒".into(),
        unit: "people".into(),
        unit_label: None,
        count: 1,
        from_date: "2024-02-29".into(),
        until_date: "2025-02-28".into(),
        reference: "1 + 2 & 3".into(),
    }
}
fn context() -> Context<'static> {
    Context {
        role: Role::Tech,
        generation: 1,
        revision: 0,
        sites: &[],
        source: None,
        exercise: None,
    }
}
#[test]
fn population_book_page_caps_preview_but_commits_all_and_guards_generation() {
    let rows: Vec<_> = (1..=201).map(row).collect();
    let payload = document::write(&rows).unwrap();
    let json = std::str::from_utf8(&payload).unwrap();
    assert!(
        json.contains("\r\n")
            && json.contains(r"\u00C9cole \uD83C\uDF92")
            && json.contains(r"\u002B")
    );
    let mut io = Probe {
        selection: Some(payload.clone()),
        ..Default::default()
    };
    let mut book = Book::default();
    let scratch = Scratch::new();
    let base = Some(scratch.0.as_path());
    let mut ctx = context();
    let preview = book
        .request(
            &ctx,
            base,
            "populations.import.preview",
            &json!({}),
            &mut io,
        )
        .unwrap()
        .value;
    assert_eq!(preview["rows"].as_array().unwrap().len(), 200);
    assert_eq!(preview["previewRows"], 201);
    ctx.generation += 1;
    assert_eq!(
        book.request(&ctx, base, "populations.import.commit", &preview, &mut io)
            .err(),
        Some(PREVIEW)
    );
    assert!(scratch.read().is_empty());
    io.selection = Some(payload);
    let preview = book
        .request(
            &ctx,
            base,
            "populations.import.preview",
            &json!({}),
            &mut io,
        )
        .unwrap()
        .value;
    let answer = book
        .request(&ctx, base, "populations.import.commit", &preview, &mut io)
        .unwrap();
    assert_eq!(answer.value["count"], 201);
    let rows = scratch.read();
    assert_eq!(rows.len(), 201);
    let page = ctx.list(&rows, &json!({"offset":200,"limit":200})).unwrap();
    assert_eq!(page["rows"], json!([document::view(&rows[200])]));
    ctx.exercise = Some("test");
    assert_eq!(
        book.request(&ctx, base, "populations.list", &json!({}), &mut io)
            .err(),
        Some(PROFILE)
    );
    let answer = book
        .request(&ctx, None, "populations.list", &json!({}), &mut io)
        .unwrap();
    assert_eq!(answer.value["total"], 0);
    assert_eq!(scratch.read().len(), 201);
}
#[test]
fn population_book_rejects_replaced_store_missing_permission_and_forged_document() {
    let scratch = Scratch::new();
    let one = storage::Snapshot::open(&scratch.0).unwrap();
    one.persist(&[row(1)], || Ok(())).unwrap();
    let stale = storage::Snapshot::open(&scratch.0).unwrap();
    let newer = storage::Snapshot::open(&scratch.0).unwrap();
    newer.persist(&[row(2)], || Ok(())).unwrap();
    assert!(stale.persist(&[row(3)], || Ok(())).is_err());
    let blocked = storage::Snapshot::open(&scratch.0).unwrap();
    assert_eq!(blocked.persist(&[row(4)], || Err(PROFILE)), Err(PROFILE));
    let mut io = Probe {
        selection: Some(document::write(&[row(5)]).unwrap()),
        block_after: true,
        ..Default::default()
    };
    let mut book = Book::default();
    assert_eq!(
        book.request(
            &context(),
            Some(&scratch.0),
            "populations.import.preview",
            &json!({}),
            &mut io
        )
        .err(),
        Some(PROFILE)
    );
    assert!(book.preview.is_none());
    assert_eq!(scratch.read(), vec![row(2)]);
    let fake = crate::workspace::sealed(&("other", 1u8, [row(9)])).unwrap();
    std::fs::write(scratch.0.join("site-populations-v1"), fake).unwrap();
    assert!(storage::Snapshot::open(&scratch.0).unwrap().read().is_err());
}
#[test]
fn population_book_bounds_nested_documents_rows_and_encoded_size() {
    assert_eq!(
        document::parse(&vec![0; MAX + 1], &mut None).err(),
        Some(LARGE)
    );
    let mut extra = json!(null);
    for _ in 0..12 {
        extra = json!([extra]);
    }
    let bytes = serde_json::to_vec(&json!({"Version":1,"Entries":[],"extra":extra})).unwrap();
    assert!(document::parse(&bytes, &mut None).is_err());
    assert!(document::validate(&vec![row(1); 10_001], &mut None).is_err());
    let many: Vec<_> = (1..=720)
        .map(|id| Population {
            reference: "é".repeat(1000),
            ..row(id)
        })
        .collect();
    document::validate(&many, &mut None).unwrap();
    assert_eq!(document::write(&many).err(), Some(LARGE));
}

#[test]
fn population_book_reads_legacy_bom_documents_and_hex_site_ids() {
    let mut entry = row(1);
    entry.site_id =
        "{0x11223344, 0x5566, 0x7788, {0x90,0xab,0xcd,0xef,0x01,0x23,0x45,0x67}}".into();
    let raw = json!({"Version":1,"Entries":[document::view(&entry)]}).to_string();
    let utf16: Vec<_> = std::iter::once(0xfeff)
        .chain(raw.encode_utf16())
        .flat_map(u16::to_le_bytes)
        .collect();
    let utf32: Vec<_> = std::iter::once('\u{feff}')
        .chain(raw.chars())
        .flat_map(|c| (c as u32).to_be_bytes())
        .collect();
    for input in [&utf16, &utf32] {
        assert_eq!(document::parse(input, &mut None).unwrap(), [entry.clone()]);
        assert!(document::parse(&input[..input.len() - 1], &mut None).is_err());
    }
    entry.site_id = entry.site_id.replace("0x67", "0x100");
    assert!(document::validate(&[entry], &mut None).is_err());
}
