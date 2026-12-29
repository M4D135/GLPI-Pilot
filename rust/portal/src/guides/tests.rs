use super::*;
use base64::{Engine, engine::general_purpose::STANDARD};
use serde_json::{Value, json};
use std::fs;
struct Dir(PathBuf);
impl Dir {
    fn new() -> Self {
        let d = std::env::temp_dir().join(format!("Fonds Équipe {}", team::guid().unwrap()));
        fs::create_dir(&d).unwrap();
        Self(d)
    }
    fn file(&self, name: &str, s: &str) -> String {
        let path = self.0.join(name);
        fs::write(&path, s).unwrap();
        path.to_str().unwrap().into()
    }
    fn hub(&self) -> Hub {
        Hub::open(&self.0, "fixture", tech()).unwrap()
    }
}
impl Drop for Dir {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}
fn tech() -> Role {
    Role::Tech
}
fn fixture() -> Value {
    serde_json::from_str(include_str!("../../../parity/guides.json")).unwrap()
}
fn add(h: &mut Hub, input: &str) -> Result<usize> {
    let s = Selection::preview(h, input)?;
    let code = s.code.clone();
    s.commit(h, &code, tech)
}
#[test]
fn original_guides_are_site_scoped_readable_and_rechecked() {
    let dir = Dir::new();
    let mut hub = dir.hub();
    let path = dir.file(
        "Procédure.txt",
        "Ancienmodem branchement.\n\nRedémarrer le boîtier.",
    );
    add(&mut hub, &path).unwrap();
    let list = hub
        .original("relais.documents.status", &json!({}), tech)
        .unwrap();
    let id = list["documents"][0]["id"].as_str().unwrap();
    assert!(!list.to_string().contains(dir.0.to_str().unwrap()));
    let query = |passage: &str| json!({"id":id,"passageId":passage});
    let read = hub
        .original("relais.documents.read", &query(&format!("{id}:1")), tech)
        .unwrap();
    assert!(
        read["passages"][0]["text"]
            .as_str()
            .unwrap()
            .contains("Ancienmodem")
    );
    for bad in ["elsewhere:1", &format!("{id}:0"), &format!("{id}:1000000")] {
        assert!(
            hub.original("relais.documents.read", &query(bad), tech)
                .is_err()
        )
    }
    let switch = json!({"id":id,"enabled":false});
    assert!(
        hub.original("relais.documents.enable", &switch, || Role::User)
            .is_err()
    );
    hub.original("relais.documents.enable", &switch, tech)
        .unwrap();
    drop(hub);
    assert!(!dir.hub().guide(id).unwrap().enabled);
    assert!(
        Hub::open(&dir.0, "elsewhere", tech())
            .unwrap()
            .guide(id)
            .is_err()
    )
}
#[test]
fn text_boundaries_and_errors_631() {
    let data = fixture();
    let cases = data["cases"].as_array().unwrap();
    assert_eq!(cases.len(), 10);
    for c in cases {
        let b = STANDARD.decode(c["body"].as_str().unwrap()).unwrap();
        let name = c["file"].as_str().unwrap();
        let parsed = inspect(name, &b);
        if c["format"].is_null() {
            assert!(parsed.is_err());
            continue;
        }
        let guide = parsed.unwrap();
        assert_eq!(c["format"], guide.format);
        assert_eq!(c["warnings"], usize::from(guide.legacy));
        let parts = text::extract(&b).unwrap().0;
        assert_eq!(
            json!(
                parts
                    .iter()
                    .map(|p| [&p.source, &p.text])
                    .collect::<Vec<_>>()
            ),
            c["parts"]
        );
    }
}
#[test]
fn reference_631_versions_sources_and_explicit_reactivation() {
    let data = fixture();
    let dir = Dir::new();
    let mut hub = dir.hub();
    let old = dir.file(
        "Procédure.txt",
        "Ancienmodem branchement.\n\nRedémarrer le boîtier.",
    );
    let new = dir.file(
        "Mise à jour.md",
        "Nouveaurouteur branchement.\n\nRedémarrer le boîtier.",
    );
    assert_eq!(add(&mut hub, &format!("{old}\n{new}")), Ok(2));
    assert_eq!(
        data["AlreadyKnown"],
        Selection::preview(&hub, &old).unwrap().count() == 0
    );
    let a = hub.catalog.items[0].id.clone();
    let b = hub.catalog.items[1].id.clone();
    let stage = |hub: &Hub, idx: usize| {
        let expected = &data["stages"][idx];
        let mut v = hub.catalog.items.iter().collect::<Vec<_>>();
        v.sort_by_key(|g| &g.name);
        let rows:Vec<_>=v.into_iter().map(|g|json!({"Name":g.name,"Format":g.format,"ContentHash":g.hash,"Enabled":g.enabled,"Provenance":g.provenance(),"successor":if g.successor==b{"B"}else{""},"PassageCount":g.count})).collect();
        assert_eq!(json!(rows), expected["items"]);
        for case in expected["hits"].as_array().unwrap() {
            let q = case["q"].as_str().unwrap();
            let mut found = hub
                .search(q, tech)
                .unwrap()
                .into_iter()
                .map(|h| h.title)
                .collect::<Vec<_>>();
            found.sort();
            assert_eq!(case["names"], json!(found), "étape {idx} {q}");
        }
    };
    stage(&hub, 0);
    hub.prepare(&a, tech).unwrap();
    stage(&hub, 0);
    hub.change(
        Change::Describe(&b, ["Procédure officielle", "Accueil", "V2", "2026-12-27"]),
        tech,
    )
    .unwrap();
    hub.change(Change::Enable(&b, false), tech).unwrap();
    stage(&hub, 1);
    assert!(
        hub.compare(&a, &b)
            .unwrap()
            .contains("1 ajout(s) • 1 retrait(s)")
    );
    hub.change(Change::Replace(&a, &b), tech).unwrap();
    stage(&hub, 2);
    assert_eq!(
        data["refused"],
        hub.change(Change::Replace(&a, &b), tech).is_err()
    );
    hub.change(Change::Enable(&a, true), tech).unwrap();
    stage(&hub, 3);
    assert_eq!(
        data["removed"],
        hub.change(Change::Remove(&a), tech).is_ok()
    );
    assert_eq!(
        data["repeated"],
        hub.change(Change::Remove(&a), tech).is_ok()
    );
    assert!(hub.read(&a).is_err());
    drop(hub);
    stage(&dir.hub(), 4);
    let disk = fs::read(dir.0.join(hash(b"fixture")).join("guides.redb")).unwrap();
    assert!(
        !disk
            .windows(b"Nouveaurouteur".len())
            .any(|x| x == b"Nouveaurouteur")
    );
}
#[test]
fn stale_import_windows_locks_and_rollback() {
    use std::os::windows::fs::OpenOptionsExt;
    let dir = Dir::new();
    let mut h = dir.hub();
    let a = dir.file("accès distant.md", "Coupure réseau");
    let b = dir.file("guide.txt", "Imprimante");
    let f = fs::OpenOptions::new()
        .read(true)
        .share_mode(0)
        .open(&b)
        .unwrap();
    let input = format!(
        "{a}\n{b}\n{}\\..\\erreur.txt\n{}\\CON.txt\n{a}:flux",
        dir.0.display(),
        dir.0.display()
    );
    let p = Selection::preview(&h, &input).unwrap();
    assert_eq!(p.count(), 1);
    assert!(p.report.contains("4 refusés"));
    drop(f);
    let batch = Selection::preview(&h, &format!("{a}\n{b}")).unwrap();
    let key = batch.code.clone();
    fs::write(&b, "CHANGEMENT").unwrap();
    assert_eq!(batch.commit(&mut h, &key, tech), Err(STALE));
    assert!(h.catalog.items.is_empty());
    let mut batch = Selection::preview(&h, &a).unwrap();
    let key = batch.code.clone();
    batch.created -= Duration::from_secs(301);
    assert_eq!(batch.commit(&mut h, &key, tech), Err(STALE));
    let batch = Selection::preview(&h, &a).unwrap();
    let key = batch.code.clone();
    let count = std::cell::Cell::new(0);
    assert!(
        batch
            .commit(&mut h, &key, || {
                count.set(count.get() + 1);
                if count.get() >= 3 { Role::User } else { tech() }
            })
            .is_err()
    );
    drop(h);
    let mut h = dir.hub();
    assert_eq!(h.revision(), 0);
    let batch = Selection::preview(&h, &a).unwrap();
    let key = batch.code.clone();
    add(&mut h, &b).unwrap();
    assert_eq!(batch.commit(&mut h, &key, tech), Err(STALE));
    assert!(Hub::open(&dir.0, "fixture", Role::User).is_err());
    assert!(
        Hub::open(&dir.0, "elsewhere", tech())
            .unwrap()
            .catalog
            .items
            .is_empty()
    );
    assert!(h.search("changement", || Role::User).is_err());
}
#[test]
fn processing_order_cancel_and_scope() {
    let dir = Dir::new();
    let mut h = dir.hub();
    let a = dir.file("A.txt", "coupure onduleur");
    let b = dir.file("B.txt", "ligne coupure onduleur");
    add(&mut h, &format!("{a}\n{b}")).unwrap();
    let first = h.catalog.items[0].id.clone();
    let last = h.catalog.items[1].id.clone();
    let mut q = Queue::start(&h, "").unwrap();
    q.prioritize(&h, &last).unwrap();
    assert!(!q.step(&mut h, tech).unwrap());
    drop(q);
    assert!(h.guide(&first).unwrap().index.is_none());
    assert!(h.guide(&last).unwrap().index.is_some());
    assert!(
        h.read(&format!("{last}:00001"))
            .unwrap()
            .contains("ligne coupure")
    );
    assert!(h.read(&format!("{last}:0")).is_err());
    let mut q = Queue::start(&h, "").unwrap();
    assert!(
        h.change(
            Change::Describe(&first, ["Brouillon", "", "", "2026-02-29"]),
            tech
        )
        .is_err()
    );
    h.change(Change::Enable(&last, false), tech).unwrap();
    assert_eq!(q.step(&mut h, tech), Err(STALE));
    assert_eq!(h.search("onduleur", tech).unwrap().len(), 1);
    assert_eq!(Queue::start(&h, "").unwrap().step(&mut h, tech), Ok(true));
}

// Generated locally: a single page with a visible, synthetic line for the real Windows OCR engine.
fn pdf() -> Vec<u8> {
    let message = "BT /F1 36 Tf 45 390 Td (GUIDE WINDOWS 2026) Tj ET\n";
    let objects=["<< /Type /Catalog /Pages 2 0 R >>".to_string(),"<< /Type /Pages /Kids [3 0 R] /Count 1 >>".into(),
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 800] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>".into(),
        "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>".into(),format!("<< /Length {} >>\nstream\n{message}endstream",message.len())];
    let mut body = "%PDF-1.4\n".to_string();
    let mut xref = String::from("xref\n0 6\n0000000000 65535 f \n");
    for (i, s) in objects.iter().enumerate() {
        xref += &format!("{:010} 00000 n \n", body.len());
        body += &format!("{} 0 obj\n{s}\nendobj\n", i + 1);
    }
    let end = body.len();
    body += &format!("{xref}trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{end}\n%%EOF\n");
    body.into_bytes()
}
#[test]
fn windows_pdf_readback_and_revision_guard() {
    let dir = Dir::new();
    let path = dir.0.join("Guide.pdf");
    fs::write(&path, pdf()).unwrap();
    let mut h = dir.hub();
    let (scan, _) = scan::Scan::select(h.bound(), path.clone()).unwrap();
    assert!(scan.clone().preview(2).is_err());
    assert!(
        scan.clone()
            .import(&mut h, "Avant lecture", true, tech)
            .is_err()
    );
    let (preview, recognized) = scan.preview(1).unwrap();
    assert!(
        recognized.to_uppercase().contains("WINDOWS"),
        "{recognized}"
    );
    let stale = preview.clone();
    let (again, _) = preview
        .import(&mut h, "Réseau 12/03/2026, ١٥:٣٠", false, tech)
        .unwrap();
    assert!(stale.import(&mut h, "Périmé", true, tech).is_err());
    let id = &h.catalog.items[0].id;
    let first = h.read(id).unwrap();
    assert!(first.contains("Réseau [nombre incertain], [nombre incertain]"));
    assert_eq!(again.page(), 0);
    let (preview, _) = again.preview(1).unwrap();
    fs::write(&path, b"modified").unwrap();
    assert!(preview.import(&mut h, "Interdit", true, tech).is_err());
    assert_eq!(h.revision(), 1);
}

#[test]
fn office_word_coordinates_survive_encrypted_reopen() {
    let cases: Vec<Value> =
        serde_json::from_str(include_str!("../../../parity/office.json")).unwrap();
    let c = cases.iter().find(|c| c["name"] == "word-table").unwrap();
    let body = STANDARD.decode(c["body"].as_str().unwrap()).unwrap();
    let dir = Dir::new();
    let path = dir.0.join("notes.docx");
    fs::write(&path, &body).unwrap();
    let mut hub = dir.hub();
    assert_eq!(add(&mut hub, path.to_str().unwrap()), Ok(1));
    let id = hub.catalog.items[0].id.clone();
    hub.prepare(&id, tech).unwrap();
    drop(hub);
    fs::remove_file(&path).unwrap();
    let hub = dir.hub();
    let parts = hub.parts(&id).unwrap();
    assert_eq!(parts.len(), 2);
    assert_eq!(
        parts[1].source,
        "Tableau 1, ligne 1, cellule 1 · paragraphe 2"
    );
    assert_eq!(parts[1].text, "Seul");
    assert!(hub.search("Retiré", tech).unwrap().is_empty());
    assert_eq!(hub.search("Seul", tech).unwrap().len(), 1);
    assert!(hub.search("Seul", || Role::User).is_err());
}
