use super::*;
use base64::{Engine as _, engine::general_purpose::STANDARD};
use std::{fs, process::Command};

#[test]
fn unavailable_journal_has_the_original_status_and_cannot_capture() {
    let fixture: Value =
        serde_json::from_str(include_str!("../../../../../parity/journal-64.json")).unwrap();
    assert!(permitted(Role::Tech, false, false));
    for (role, blocked, demo, key) in [
        (Role::Tech, true, false, "locked"),
        (Role::Tech, false, true, "demo"),
        (Role::User, false, false, "requester"),
    ] {
        assert!(!permitted(role, blocked, demo));
        let state = State::default();
        assert_eq!(state.view(), fixture[key]);
        assert!(
            state
                .capture("library.relais.ask", &json!({"question":"Test"}))
                .is_none()
        );
    }
}

#[test]
fn revoked_trial_never_republishes_cached_private_status() {
    let root = std::env::temp_dir().join(team::guid().unwrap());
    let store = workspace::Store::open(&root, "https://glpi.invalid/support/", Role::Tech).unwrap();
    let mut state = State::default();
    state.status = store
        .recording(
            &mut state.recorder,
            || Ok(()),
            |r, j| r.start(j, &json!({"name":"Essai privé"}), 1),
        )
        .unwrap();
    assert_eq!(state.view()["recording"], true);
    assert!(state.recorder.expire(43201));
    assert_eq!(state.view(), json!({"recording":false,"unavailable":true}));
    assert!(
        state
            .capture("library.relais.ask", &json!({"question":"test"}))
            .is_none()
    );
    drop(store);
    fs::remove_dir_all(root).unwrap();
}

#[test]
fn original_panel_resumes_only_the_same_private_trial_and_runs_it_locally() {
    let root = std::env::temp_dir().join(team::guid().unwrap());
    let site = "https://fixture.example/glpi/";
    let role = Role::Tech;
    let store = workspace::Store::open(&root, site, role).unwrap();
    let mut library =
        crate::library::Library::open(&root, site.trim_end_matches('/'), role).unwrap();
    crate::library::paper::tests::insert(&mut library, 42001, 5);
    assert!(!library.has_ticket("42002").unwrap());
    assert!(library.has_ticket("42x").is_err());
    let mut state = State::default();
    let (initial, started) = store
        .recording(
            &mut state.recorder,
            || Ok(()),
            |r, j| Ok((r.status(j)?, r.start(j, &json!({}), 1)?)),
        )
        .unwrap();
    let target = json!({"essai":started["id"]});
    let q = "Question privée sur les imprimantes";
    for (i, op) in ["library.relais.ask", "relais.agent.ask"]
        .iter()
        .enumerate()
    {
        let turn = state.capture(op, &json!({"question":q})).unwrap();
        store
            .recording(
                &mut state.recorder,
                || Ok(()),
                |r, j| {
                    assert_eq!(
                        r.answered(j, &turn.trial, &turn.question, 42, &json!({}), 2)?,
                        i + 1
                    );
                    Ok(())
                },
            )
            .unwrap();
    }
    assert!(
        state
            .capture("relais.action.prepare", &json!({"question":q}))
            .is_none()
    );
    let (received,mark,review,replay)=store.recording(&mut state.recorder,||Ok(()),|r,j|{
        let received=r.status(j)?;
        let mark=r.mark(j,&json!({"essai":target["essai"],"number":2,"verdict":"incomplete","expected":"#42001","comment":"Réservé au poste"}),3,|id|library.has_ticket(id))?;
        assert_eq!(mark["known"],true);
        let done=r.stop(j,4)?;
        assert!(!done.to_string().contains("Réservé au poste"));
        Ok((received,mark,done,r.replay(j,&target)?))
    }).unwrap();
    drop((store, library));
    assert_eq!(
        replay["questions"][1]["attendu"]["ticketsCites"][0],
        "42001"
    );
    let bank = &mut state.bank;
    let loaded = bank
        .load(
            site,
            role,
            1,
            &serde_json::to_vec(&replay).unwrap(),
            "Journal d’essai",
        )
        .unwrap();
    assert!(!loaded.to_string().contains(q));
    for (s, r, v) in [
        (site, Role::User, 1),
        (site, role, 2),
        ("https://other.invalid/", role, 1),
    ] {
        assert!(bank.replay_view(s, r, v).is_none());
    }
    let view = bank.replay_view(site, role, 1).unwrap();
    let start = bank
        .step(
            site,
            role,
            1,
            "relais.bench.start",
            &json!({"source":"cache"}),
            None,
        )
        .unwrap();
    assert!(bank.replay_view(site, role, 1).is_none());
    let args = json!({"runId":start["runId"]});
    let rows = (0..2)
        .map(|_| {
            bank.step(site, role, 1, "relais.bench.next", &args, None)
                .unwrap()
        })
        .collect::<Vec<_>>();
    let done = bank
        .step(site, role, 1, "relais.bench.finish", &args, None)
        .unwrap();
    assert_eq!(done["totals"]["questions"], 2);
    let data = json!({"view":{"benchSet":view},"start":start,"rows":rows,"done":done});
    for private in [
        q,
        "42001",
        "Réservé au poste",
        target["essai"].as_str().unwrap(),
    ] {
        assert!(!data.to_string().contains(private));
    }
    let journal = json!({"initial":initial,"started":started,"received":received,"mark":mark,"review":review,"set":loaded});
    let Some(browser) = std::env::var_os("GLPI_TEST_CHROMIUM") else {
        fs::remove_dir_all(root).unwrap();
        eprintln!("Configure GLPI_TEST_CHROMIUM to exercise the bench panel.");
        return;
    };
    let module = |s: &str| format!("data:text/javascript;base64,{}", STANDARD.encode(s));
    let ui = module(include_str!("../../../../../../web/js/ui.js"));
    let layer = |s: &str| s.replace("../ui.js", &ui);
    let journal_js = module(&layer(include_str!(
        "../../../../../../web/js/pages/relais-journal.js"
    )));
    let quality = module(&layer(include_str!(
        "../../../../../../web/js/pages/relais-quality.js"
    )));
    let measures = module(
        &layer(include_str!(
            "../../../../../../web/js/pages/relais-measures.js"
        ))
        .replace("./relais-quality.js", &quality),
    );
    let compare = module(
        &layer(include_str!(
            "../../../../../../web/js/pages/relais-comparison.js"
        ))
        .replace("./relais-measures.js", &measures),
    );
    let panel =
        module(&layer(Original::bench_module()).replace("./relais-comparison.js", &compare));
    let html=r#"<!doctype html><meta charset=utf-8><body><script type=module>
import {relaisBenchPanel} from 'PANEL';
import {relaisJournal} from 'JOURNAL';
const j=RECORD;
const data=FIXTURE, turn=()=>new Promise(r=>setTimeout(r,20));
const calls=[];
const api={call:async (op,a)=>{
  if(op==='relais.journal.status'&&a.bench)return data.view;
  calls.push(op);
  if(op==='relais.bench.start'&&a.source==='cache')return data.start;
  if(a.runId!==data.start.runId)throw Error('runId');
  if(op==='relais.bench.next')return data.rows.shift();
  if(op==='relais.bench.finish')return data.done;
  throw Error(op);
}};
try{
 const thread=document.createElement('div'), ctl=new AbortController();
 let publish,seen=[];
 const journal=relaisJournal({signal:ctl.signal,thread,api:{
  on:(key,paint)=>{if(key!=='relais.journal.changed')throw Error('event');publish=paint;return ()=>{}},
  call:async(op,a)=>{
   seen.push(op.split('.').pop());
   if(op==='relais.journal.status')return j.initial;
   if(op==='relais.journal.start')return j.started;
   if(op==='relais.journal.mark'&&a.essai===j.started.id&&a.number===2&&a.verdict==='incomplete'&&a.expected==='#42001'&&a.comment==='Réservé au poste')return j.mark;
   if(op==='relais.journal.stop')return j.review;
   if(op==='relais.journal.replay'&&a.essai===j.started.id)return j.set;
   throw Error(op);
  }
 }});
 document.body.replaceChildren(journal.node,thread);
 const click=async text=>{const b=[...document.querySelectorAll('button')].find(v=>v.textContent.includes(text));if(!b||b.disabled)throw Error(text);b.click();await turn()};
 await journal.load();await click('Enregistrer un essai');publish(j.received);
 const group=journal.mark(2,j.started.id);thread.append(group);
 await click('Incomplète');group.querySelector('input').value='#42001';
 group.querySelector('textarea').value='Réservé au poste';await click('Noter cet avis');
 if(!group.textContent.includes('Avis noté.'))throw Error('mark');
 await click('Arrêter l’essai');await click('Recharger ces questions');
 if(seen.join()!=='status,start,mark,stop,replay'||!journal.node.textContent.includes('2 questions prêtes')||!group.disabled)throw Error('review');
 journal.dispose();ctl.abort();
 const make=signal=>relaisBenchPanel({api,signal,model:()=>'',reasoning:()=>''});
 const launch=p=>[...p.querySelectorAll('button')].find(b=>b.textContent.includes('Lancer le banc'));
 const abort=new AbortController(),gone=make(abort.signal);abort.abort();
 const active=make(new AbortController().signal);document.body.replaceChildren(active);
 await turn();
 if(!active.querySelector('select').disabled||active.textContent.includes('288 tickets du ZIP'))throw Error('source');
 if(!launch(gone).disabled || launch(active).disabled || !launch(active).textContent.includes('2 questions'))throw Error('restore');
 launch(active).click();await turn();
 if(calls.join(',')!=='relais.bench.start,relais.bench.next,relais.bench.next,relais.bench.finish')throw Error('calls '+calls.length);
 if(active.querySelectorAll('.relais-bench-row').length!==2||!active.textContent.includes('Copier le rapport'))throw Error('render');
 document.body.textContent='REPLAY_OK';
}catch(e){document.body.textContent='REPLAY_ERROR '+e.message}
</script>"#.replace("'JOURNAL'",&format!("'{journal_js}'")).replace("RECORD",&journal.to_string().replace('<',"\\u003c")).replace("'PANEL'",&format!("'{panel}'")).replace("FIXTURE",&data.to_string().replace('<',"\\u003c"));
    let file = root.join("panel.html");
    fs::write(&file, html).unwrap();
    let out = Command::new(browser)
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
    let dom = String::from_utf8_lossy(&out.stdout);
    let ok = out.status.success() && dom.contains("<body>REPLAY_OK</body>");
    fs::remove_dir_all(&root).unwrap();
    assert!(
        ok,
        "DOM error: {:?}",
        dom.split_once("<body>REPLAY_ERROR ")
            .map(|(_, e)| e.chars().take(90).collect::<String>())
    );
    println!("DOM PASS original journal replay, abort, start, two questions and report");
}
