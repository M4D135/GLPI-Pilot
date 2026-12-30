//! Use the same GUI as the assistant. Nothing is written to a user's memory.
use super::*;
use base64::{Engine as _, engine::general_purpose::STANDARD};
use std::{fs, process::Command};

#[test]
fn original_memory_dialog_previews_replaced_words_and_requires_a_click() {
    let Some(browser) = std::env::var_os("GLPI_TEST_CHROMIUM") else {
        eprintln!("Configure GLPI_TEST_CHROMIUM to exercise the memory dialog.");
        return;
    };
    let mut words = Vocabulary::new("one");
    let role = Role::Tech;
    words.edit("RPV;réseau privé", false).unwrap();
    words.correct("RPV;réseau privé virtuel").unwrap();
    let list = words.original_list(role).unwrap();
    let ids = json!([list["items"][0]["id"]]);
    let (plan, mut view) = Review::new(&list, Some(&ids), role, 4).unwrap();
    let args = json!({"token":view["token"],"confirmed":true});
    let forgotten = Review::take(&mut Some(plan), &args)
        .unwrap()
        .apply(&args, role, 4, &mut words)
        .unwrap();
    view["token"] = json!("fixture");
    let data = json!({"view":view,"ids":ids,"reply":{"forgotten":forgotten}});
    let module = |s: &str| format!("data:text/javascript;base64,{}", STANDARD.encode(s));
    let ui = module(include_str!("../../../../../../web/js/ui.js"));
    let js = module(
        &include_str!("../../../../../../web/js/assistant-memory.js").replace("./ui.js", &ui),
    );
    let page=r#"<!doctype html><meta charset=utf-8><body><script type=module>
import {forget} from 'MODULE';
const {view,ids,reply}=DATA;
const turn=()=>new Promise(r=>setTimeout(r,20));
let writes=0,probes=0;
const api={call:async (op,a)=>{
 if(op==='relais.memory.forget.preview'&&a.ids[0]===ids[0]){probes++;return view}
 if(op==='relais.memory.forget'&&a.confirmed===true&&a.token==='fixture'){writes++;return reply}
 throw Error('call');
}};
const click=text=>[...document.querySelectorAll('dialog[open] button')].find(x=>x.textContent.includes(text)).click();
try {
 let pending=forget(api,ids);await turn();
 const rows=document.querySelectorAll('dialog[open] li');
 if(rows.length!==2||!rows[0].textContent.includes('virtuel')||!rows[1].textContent.includes('ancienne version'))throw Error('preview');
 click('Annuler');if(await pending!==null||writes!==0)throw Error('cancel');
 pending=forget(api,ids);await turn();
 click('Oublier définitivement');
 if(await pending!==2||probes!==2||writes!==1)throw Error('consent');
 document.body.textContent='MEMORY_OK';
}catch(e){document.body.textContent='MEMORY_ERROR '+e.message}
</script>"#.replace("'MODULE'",&format!("'{js}'")).replace("DATA",&data.to_string().replace('<',"\\u003c"));
    let root = std::env::temp_dir().join(team::guid().unwrap());
    fs::create_dir(&root).unwrap();
    let file = root.join("preview.html");
    fs::write(&file, page).unwrap();
    let result = Command::new(browser)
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
            root.join("profile").display()
        ))
        .arg(url::Url::from_file_path(file).unwrap().as_str())
        .output()
        .unwrap();
    let dom = String::from_utf8_lossy(&result.stdout);
    fs::remove_dir_all(&root).unwrap();
    assert!(
        result.status.success() && dom.contains("<body>MEMORY_OK</body>"),
        "Memory dialog failure: {:?}",
        dom.split_once("<body>MEMORY_ERROR ")
            .map(|(_, x)| x.chars().take(78).collect::<String>())
    );
    println!("DOM PASS memory preview, previous version, cancel, one confirmation, two entries");
}
