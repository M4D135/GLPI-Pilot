//! Real 6.4 Office extractor and real private guide catalogue. The fixtures
//! contain only generated XML and no embedded user document or network URL.
use super::*;
fn cases() -> Vec<Value> {
    serde_json::from_str(include_str!(
        "../../../../parity/relaisworkbooks-session.json"
    ))
    .unwrap()
}
fn content(case: &Value) -> Vec<u8> {
    STANDARD.decode(case["body"].as_str().unwrap()).unwrap()
}
#[test]
fn guides_640_workbooks_cells_context_warnings_dates_and_errors() {
    let cases = cases();
    let mut valid = 0;
    assert_eq!(cases.len(), 22);
    for case in cases {
        let name = format!("{}.xlsx", case["name"].as_str().unwrap());
        let bytes = content(&case);
        let format = text::format(&name).unwrap();
        let actual = text::read(&bytes, &format);
        if case["result"].is_null() {
            assert_eq!(case["error"], actual.err().unwrap(), "{name}");
        } else {
            let read = actual.unwrap();
            let passages = read
                .parts
                .iter()
                .map(|p| json!({"location":p.source,"text":p.text}))
                .collect::<Vec<_>>();
            let value = json!({"name":name,"format":format,"pages":read.pages,"warnings":read.warnings,"passages":passages});
            assert_eq!(value, case["result"], "{name}");
            assert_eq!(case["error"], "");
            valid += 1;
        }
    }
    assert_eq!(valid, 7);
}
#[test]
fn guides_real_workbook_preview_import_query_and_encrypted_reopen() {
    let dir = Dir::new();
    let hub = dir.hub();
    let mut paths = Vec::new();
    for case in cases().iter().filter(|c| {
        matches!(
            c["name"].as_str(),
            Some("feuilles" | "formules" | "externe")
        )
    }) {
        let file = dir
            .0
            .join(format!("{}.XLSX", case["name"].as_str().unwrap()));
        fs::write(&file, content(case)).unwrap();
        paths.push(file.to_str().unwrap().to_owned());
    }
    let mut slot = original::Slot::default();
    let owner = (5, 2, tech());
    let preview = slot.preview(&hub, owner, &paths.join("\n"), tech).unwrap();
    assert_eq!(preview["eligible"], 2);
    assert_eq!(preview["refused"], 1);
    assert_eq!(
        preview["rejected"],
        json!(["externe.XLSX · Une feuille du classeur n’est pas un composant interne reconnu."])
    );
    assert!(!preview.to_string().contains(dir.0.to_str().unwrap()));
    let accepted = slot
        .take(
            &hub,
            owner,
            &json!({"selection":preview["selection"],"confirmed":true}),
        )
        .unwrap()
        .unwrap();
    let mut job = original::queue::Job::import(hub, accepted, tech).unwrap();
    let started = Instant::now();
    while job.busy() {
        assert!(started.elapsed() < Duration::from_secs(30));
        std::thread::sleep(Duration::from_millis(5));
    }
    job.stop();
    assert_eq!(job.view()["state"], "done");
    assert_eq!(job.view()["completed"], 2);
    assert_eq!(job.view()["issues"], json!([]));
    drop(job);
    for path in paths {
        fs::remove_file(path).unwrap();
    }
    assert!(Hub::open(&dir.0, "fixture", Role::User).is_err());
    let mut hub = dir.hub();
    let status = hub
        .original("relais.documents.status", &json!({}), tech)
        .unwrap();
    assert_eq!(status["documents"].as_array().unwrap().len(), 2);
    let response = hub
        .original_ext(
            "relais.documents.query",
            &json!({"question":"référence"}),
            tech,
        )
        .unwrap();
    let hits = response["sources"].as_array().unwrap();
    assert_eq!(hits.len(), 1);
    let source = &hits[0];
    assert_eq!(source["location"], "Feuille « Archives » (masquée) · A1");
    assert_eq!(source["excerpt"], "A1 : Référence locale");
    let a = json!({"id":source["documentId"],"passageId":source["passageId"]});
    let read = hub.original("relais.documents.read", &a, tech).unwrap();
    assert_eq!(read["document"]["format"], "xlsx");
    assert_eq!(read["document"]["pages"], 2);
    assert_eq!(read["document"]["warnings"].as_array().unwrap().len(), 2);
    assert_eq!(read["passages"][0]["text"], source["excerpt"]);
    assert!(
        hub.original("relais.documents.read", &a, || Role::User)
            .is_err()
    );
    assert_eq!(
        hub.original_ext("relais.documents.remove", &a, tech)
            .unwrap(),
        json!({"removed":true})
    );
    drop(hub);
    let hub = dir.hub();
    assert!(hub.search("référence", tech).unwrap().is_empty());
    assert!(
        hub.search("recalculée", tech).unwrap()[0]
            .text
            .contains("[valeur enregistrée, formule non recalculée]")
    );
}
