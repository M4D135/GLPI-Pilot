//! Pass real Rust responses to the original ES modules, without a server.
use super::*;
use std::process::Command;

fn module(source: &str) -> String {
    format!("data:text/javascript;base64,{}", STANDARD.encode(source))
}

#[test]
fn original_viewer_next_page_and_single_citation() {
    let Some(browser) = std::env::var_os("GLPI_TEST_CHROMIUM") else {
        eprintln!("Configure GLPI_TEST_CHROMIUM to exercise the guide viewer.");
        return;
    };
    let dir = Dir::new();
    let mut hub = dir.hub();
    let text = (1..=43)
        .map(|i| {
            if i == 42 {
                "Bobine <b>papier</b>".to_owned()
            } else {
                format!("Modem {i}")
            }
        })
        .collect::<Vec<_>>()
        .join("\n\n");
    add(&mut hub, &dir.file("Papeterie.txt", &text)).unwrap();
    let answer = hub
        .original_ext(
            "relais.documents.query",
            &json!({"question":"bobine"}),
            tech,
        )
        .unwrap();
    let source = &answer["sources"][0];
    let id = &source["documentId"];
    let mut read = |a| hub.original("relais.documents.read", &a, tech).unwrap();
    let data = json!({"source":source,
        "first":read(json!({"id":id})),
        "last":read(json!({"id":id,"offset":40})),
        "cited":read(json!({"id":id,"passageId":source["passageId"]}))});
    let viewer = include_str!("../../../../../web/js/pages/relais-documents.js")
        .replace(
            "../ui.js",
            &module(include_str!("../../../../../web/js/ui.js")),
        )
        .replace(
            "../assistant-preferences.js",
            &module(include_str!(
                "../../../../../web/js/assistant-preferences.js"
            )),
        );
    let html=r#"<!doctype html><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline' data:; base-uri 'none'; form-action 'none'">
<body><script type="module">
import {openRelaisDocument} from 'VIEWER';
const {source,first,last,cited}=FIXTURE;
const signal=new AbortController().signal;
const calls=[];
const api={async call(op,args){
  if(op!=='relais.documents.read'||args.id!==source.documentId) throw Error('route');
  calls.push(args);
  if(args.passageId===source.passageId)return cited;
  if(args.offset===40)return last;
  if(!('offset' in args)&&!args.passageId)return first;
  throw Error('request');
}};
const articles=()=>[...document.querySelectorAll('dialog [data-passage-id]')];
const next=()=>[...document.querySelectorAll('dialog button')].find(b=>b.textContent.includes('Afficher les passages suivants'));
try {
  const full=await openRelaisDocument({api,signal},{documentId:source.documentId});
  if(articles().length!==40||next().hidden)throw Error('page1');
  next().click();
  await new Promise(resolve=>setTimeout(resolve,20));
  if(articles().length!==43||!next().hidden||calls[1].offset!==40)throw Error('page2');
  full.close();
  await openRelaisDocument({api,signal},source);
  const [quoted]=articles();
  if(articles().length!==1||!next().hidden||calls.length!==3||!quoted.classList.contains('is-cited')
      ||quoted.dataset.passageId!==source.passageId||!quoted.textContent.includes(source.excerpt)
      ||quoted.querySelector('b'))throw Error('citation');
  document.body.textContent='GUIDE_VIEWER_OK';
} catch(e){document.body.textContent='GUIDE_ERROR '+e.message}
</script>"#.replacen("'VIEWER'",&format!("'{}'",module(&viewer)),1)
        .replace("FIXTURE",&data.to_string().replace('<',"\\u003c"));
    let file = dir.0.join("viewer.html");
    fs::write(&file, html).unwrap();
    let output = Command::new(browser)
        .args([
            "--headless",
            "--disable-extensions",
            "--no-first-run",
            "--disable-background-networking",
            "--disable-sync",
            "--disable-component-update",
            "--virtual-time-budget=2000",
            "--dump-dom",
        ])
        .arg(format!(
            "--user-data-dir={}",
            dir.0.join("profile").display()
        ))
        .arg(url::Url::from_file_path(file).unwrap().as_str())
        .output()
        .unwrap();
    let dom = String::from_utf8_lossy(&output.stdout);
    assert!(
        output.status.success() && dom.contains("<body>GUIDE_VIEWER_OK</body>"),
        "Viewer status: {:?}, error: {:?}",
        output.status,
        dom.split_once("<body>GUIDE_ERROR ")
            .map(|(_, e)| e.chars().take(100).collect::<String>())
    );
    println!("GUIDE DOM PASS: 40 + 3, unique quoted passage 42, markup rendered as text");
}
