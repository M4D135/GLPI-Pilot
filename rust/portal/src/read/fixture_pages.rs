//! Execute the exact reader adapters against a local, network-disabled
//! document. The lexical location is synthetic, never a browser request.
use super::*;
use std::{fs, process::Command};

struct Sandbox(std::path::PathBuf);
impl Drop for Sandbox {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

#[test]
fn isolated_chromium_reads_all_statuses_and_opens_only_proved_treatment() {
    let Some(browser) = std::env::var_os("GLPI_TEST_CHROMIUM") else {
        eprintln!("Configure GLPI_TEST_CHROMIUM to exercise the DOM fixture.");
        return;
    };
    let dir = std::env::temp_dir().join(format!("glpi-portal-read-{}", std::process::id()));
    fs::create_dir(&dir).unwrap();
    let sandbox = Sandbox(dir);
    let root = &sandbox.0;
    let site = Site::parse("https://glpi.invalid/support/").unwrap();
    let script = |page, phase| {
        let uri = if page == Page::List {
            site.list("")
        } else {
            site.ticket(42)
        };
        format!(
            "((location)=>{})(new URL({}))",
            build(&site, page, phase).unwrap(),
            json!(uri)
        )
    };
    let url = site.list("");
    let wrap = |source: String| format!("((location)=>{source})(new URL({}))", json!(url));
    let inventory = wrap(choices::inspect_script(&site));
    let headers = json!(["ID", "Titre"]);
    let fingerprint = headers
        .to_string()
        .encode_utf16()
        .fold(2166136261_u32, |hash, c| {
            (hash ^ u32::from(c)).wrapping_mul(16777619)
        });
    let observation=choices::Observation::new(&site,"fixture",1,&url,json!({"title":"","tables":[{
        "key":"table-1","label":"Tableau 1","headers":headers,"columnCount":2,"rowCount":1,"headerFingerprint":format!("{fingerprint:08x}")
    }]})).unwrap();
    let mut choice = choices::Choices::default();
    for (op, revision) in [
        ("collect.pages", 0),
        ("collect.inspect", 1),
        ("collect.table", 2),
    ] {
        choice
            .apply(true, op, &json!({"revision":revision}), Some(&observation))
            .unwrap();
    }
    assert!(choice.unique());
    let highlight = wrap(choice.selected_script(&site, true).unwrap());
    let chosen = wrap(choice.selected_script(&site, false).unwrap());
    let html=r##"<!doctype html><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'; form-action 'none'; base-uri 'none'">
 <body><form>
 <select name="criteria[0][field]"><option value="12" selected>Statut</option></select>
 <select name="criteria[0][searchtype]"><option value="equals" selected>est</option></select>
 <select id="scope" name="criteria[0][value]"><option value="all" selected>Tous</option><option value="1">Ouverts</option></select>
 </form><form data-search-itemtype="Ticket" data-start="0" data-count="2">
 <table class="tab_cadre_fixehov search-results"><thead><tr><th>ID</th><th>Titre</th></tr></thead>
 <tbody><tr><td>42</td><td>Écran</td></tr></tbody></table></form>
 <script>
 const results=[];
 const choices=[@INVENTORY@,@HIGHLIGHT@,@CHOSEN@];
 const header=document.querySelector('thead th');
 header.textContent='Altéré';
 choices.push(@CHOSEN@);
 header.textContent='ID';
 results.push(@LIST@);
 document.getElementById('scope').value='1';
 results.push(@LIST@);
 document.getElementById('scope').value='all';
 document.querySelector('form[data-start]').dataset.start='1';
 document.querySelector('tbody').innerHTML='<tr><td>75</td><td>Demande</td></tr>';
 const second=@NEXT@;
 document.body.innerHTML='<form id="itil-form" name="form"><input name="id" type="hidden" value="42"><div class="form-field"><label>Titre</label><div class="field-container"><input name="name" value="Écran"></div></div></form>'+
 '<div role="tablist"><button role="tab" id="read-tab" type="button" aria-controls="page" data-bs-target="#page">Traitement</button></div>'+
 '<section id="page" role="tabpanel" hidden><div class="timeline_history"><div class="h_item"><div class="h_content ITILFollowup"><span class="h_date">20/12/2026 15:10</span><div class="rich_text_container">Connexion réseau perdue</div></div></div></div></section>';
 const button=document.getElementById('read-tab');
 let clicks=0;
 button.addEventListener('click',()=>{clicks++;button.setAttribute('aria-selected','true');document.getElementById('page').hidden=false});
 results.push(@LAND@); results.push(@OPEN@); results.push(@WAIT@);
 document.querySelector('input[name=id]').value='43';
 results.push(@LAND@);results.push(clicks);results.push(second);results.push(choices);
 document.body.textContent='SCAN='+encodeURIComponent(JSON.stringify(results));
 </script></body>"##
 .replace("@INVENTORY@",&inventory)
 .replace("@HIGHLIGHT@",&highlight)
 .replace("@CHOSEN@",&chosen)
 .replace("@LIST@",&script(Page::List,"landing"))
 .replace("@NEXT@",&script(Page::List,"landing").replace("start=0","start=1"))
 .replace("@LAND@",&script(Page::Ticket(42),"landing"))
 .replace("@OPEN@",&script(Page::Ticket(42),"open"))
 .replace("@WAIT@",&script(Page::Ticket(42),"wait"));
    let file = root.join("test.html");
    fs::write(&file, html).unwrap();
    let output = Command::new(browser)
        .args([
            "--headless",
            "--disable-extensions",
            "--no-first-run",
            "--disable-background-networking",
            "--disable-sync",
            "--disable-component-update",
            "--dump-dom",
        ])
        .arg(format!(
            "--user-data-dir={}",
            root.join("profile").display()
        ))
        .arg(Url::from_file_path(file).unwrap().as_str())
        .output()
        .unwrap();
    assert!(output.status.success());
    let page = String::from_utf8_lossy(&output.stdout);
    let encoded = page
        .split_once("<body>SCAN=")
        .and_then(|(_, tail)| tail.split_once("</body>"))
        .expect("DOM fixture did not complete")
        .0;
    let raw = url::form_urlencoded::parse(encoded.as_bytes())
        .next()
        .unwrap()
        .0;
    let data: Vec<serde_json::Value> = serde_json::from_str(&raw).unwrap();
    assert_eq!(data.len(), 9);
    let observed = &data[8][0];
    assert!(choices::Observation::new(&site, "fixture", 1, &url, observed.clone()).is_ok());
    assert_eq!(observed["tables"][0]["headers"], headers);
    assert_eq!(data[8][1], true);
    assert_eq!(data[8][2]["sections"][0]["rows"][0], json!(["42", "Écran"]));
    assert!(data[8][3].is_null());
    assert!(!observed.to_string().contains("Écran"));
    let first = scan(&site, Page::List, &data[0].to_string()).unwrap();
    let Scan::Page {
        view,
        total: Some(2),
        more: true,
        scope,
        ..
    } = first
    else {
        panic!("pager")
    };
    assert!(scope.is_empty());
    let page1 = view.table.unwrap();
    assert_eq!(page1.rows[0][1], "Écran");
    let Scan::Page {
        view,
        total: Some(2),
        more: false,
        ..
    } = scan(&site, Page::List, &data[7].to_string()).unwrap()
    else {
        panic!("next page")
    };
    let page2 = view.table.unwrap();
    let mut run = crate::harvest::Run::default();
    let index = |run: &mut crate::harvest::Run| {
        run.page(&page1.columns, &page1.rows, Some(2), true)
            .unwrap();
        run.page(&page2.columns, &page2.rows, Some(2), false)
            .unwrap();
    };
    index(&mut run);
    assert_eq!(data[1], "scope");
    assert_eq!(data[2]["treatment"], true);
    assert_eq!(data[3], "opened");
    let Scan::Page {
        view,
        limited: false,
        ..
    } = scan(&site, Page::Ticket(42), &data[4].to_string()).unwrap()
    else {
        panic!("follow-up missing")
    };
    let row = &view.sections[0].rows[0];
    assert_eq!(
        (&row[0][..], &row[1][..], &row[3][..]),
        ("Suivi", "20/12/2026 15:10", "Connexion réseau perdue")
    );
    assert_eq!(data[5], "id");
    assert_eq!(data[6], 1);
    run.detail(42, &view.sections, false).unwrap();
    run.detail(75, &[], true).unwrap();
    index(&mut run);
    let query =
        crate::conversations::Query::parse("reseau;2026-12-20;2026-12-20", true, false).unwrap();
    let found = run.search(query).unwrap();
    assert!(
        found.contains("1 ticket(s) sur 2")
            && found.contains("#42 • Écran")
            && !found.contains("#75 •"),
        "{found}"
    );
    println!(
        "DOM PASS: next page, narrowed list rejected, treatment tab, follow-up, wrong ID, one click"
    );
}
