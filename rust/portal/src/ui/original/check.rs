use super::*;
mod density;
mod tabs;
struct CheckCsv(std::path::PathBuf);
impl Drop for CheckCsv {
    fn drop(&mut self) {
        let _ = std::fs::remove_file(&self.0);
    }
}
pub(super) struct Check {
    csv: Option<CheckCsv>,
    start: Instant,
    phase: u8,
    density: density::Density,
    tabs: tabs::Test,
    models_opened: bool,
    models_scrolled: bool,
    reviewed: u64,
    last: Instant,
}
impl Default for Check {
    fn default() -> Self {
        Self {
            csv: None,
            start: Instant::now(),
            phase: 0,
            density: density::Density::default(),
            tabs: tabs::Test::default(),
            models_opened: false,
            models_scrolled: false,
            reviewed: 0,
            last: Instant::now(),
        }
    }
}
impl Check {
    pub(super) fn step(
        &mut self,
        web: &Original,
        host: &mut Host,
        f: &mut std::fs::File,
    ) -> Result<()> {
        if tabs_enabled() {
            return self.tabs.step(web, host, f);
        }
        if self.start.elapsed() > Duration::from_secs(320)
            || (self.phase >= 14
                && self.last.elapsed()
                    > Duration::from_secs(if matches!(self.phase, 122 | 130) {
                        40
                    } else {
                        12
                    }))
        {
            let details = web.probe("document.body.innerText.slice(0,1200)");
            writeln!(f, "gui stage {} {details:?}", self.phase)?;
            let _ = web.capture("interface-error.png");
            return Err("Interface inactive.".into());
        }
        if host.close.ready() || !host.ready || self.last.elapsed() < Duration::from_millis(1100) {
            return Ok(());
        }
        match self.phase {
            0 => {
                if web.probe("document.querySelectorAll('.home-counter').length && [...document.querySelectorAll('.home-counter,[data-source-cache]')].every(e=>getComputedStyle(e).filter==='none'||getComputedStyle(e).filter==='blur(0px)')")!=Some(json!(true)){return Ok(())}
                let Some(v)=web.probe(r#"document.body.dataset.ready==='true'&&!!document.querySelector('.home-workspace')&&document.querySelector('.brand-symbol')?.naturalWidth>0&&document.querySelectorAll('.home-counter').length>=4&&document.querySelectorAll('.theme-switch button').length===4&&document.documentElement.scrollWidth<=innerWidth+2"#)else{return Ok(())};
                if v != true {
                    return Ok(());
                }
                if self.start.elapsed()<Duration::from_secs(3) || web.probe("!document.getAnimations().some(a=>a.playState==='running'&&Number.isFinite(a.effect?.getTiming().iterations))")!=Some(json!(true)){return Ok(())}
                web.capture("accueil.png")?;
                writeln!(f, "original home navigation counters icon CSS ready ok")?;
                web.probe(r#"document.querySelector('.theme-switch [data-set="dark"]').click()"#);
            }
            1 => {
                if web.probe("document.documentElement.dataset.themePref") == Some(json!("dark")) {
                    if preferences::Settings::load(true)?.value["theme"] != "dark" {
                        return Err(FAILED.into());
                    }
                    web.capture("sombre.png")?;
                    web.probe(
                        r#"document.querySelector('.theme-switch [data-set="light"]').click()"#,
                    );
                } else {
                    return Ok(());
                }
            }
            2 => {
                if web.probe("document.documentElement.dataset.themePref") != Some(json!("light")) {
                    return Ok(());
                }
                if preferences::Settings::load(true)?.value["theme"] != "light" {
                    return Err(FAILED.into());
                }
                web.capture("clair.png")?;
                writeln!(f, "original themes dark light persisted reread ok")?;
                web.probe("document.querySelector('.assistant-trigger').click()");
            }
            3 => {
                if web.probe("!!document.querySelector('.as-composer textarea')")
                    != Some(json!(true))
                {
                    return Ok(());
                }
                if web.probe(r#"(() => {
                    const box=document.querySelector('.as-composer textarea');
                    if(!box.dataset.testPicture) {
                        box.dataset.testPicture='sent';
                        const canvas=document.createElement('canvas');
                        canvas.width=880; canvas.height=150;
                        const ctx=canvas.getContext('2d');
                        ctx.fillStyle='white';ctx.fillRect(0,0,880,150);
                        ctx.fillStyle='black';ctx.font='64px Arial';ctx.fillText('Ticket 4257',40,100);
                        canvas.toBlob(blob=>{
                            const data=new DataTransfer();
                            data.items.add(new File([blob],'test.png',{type:'image/png'}));
                            box.dispatchEvent(new ClipboardEvent('paste',{bubbles:true,cancelable:true,clipboardData:data}));
                        });
                        return false;
                    }
                    return box.value.includes('4257');
                })()"#)!=Some(json!(true)){
                    if self.last.elapsed()>Duration::from_secs(30){
                        let _=web.capture("interface-error.png");
                        return Err("La capture de test n’a pas rempli la question.".into())
                    }
                    return Ok(())
                }
                writeln!(f,"original clipboard PNG through composer Windows OCR, editable 4257 ok")?;
                web.capture("assistant.png")?;
                web.probe("(()=>{const t=document.querySelector('.as-composer textarea');t.value='Mon clavier est en QWERTY.';t.dispatchEvent(new Event('input',{bubbles:true}));t.form.requestSubmit()})()");
            }
            4 => {
                let Some(Value::String(answer)) = web.probe(
                    "document.querySelector('.as-card.as-letter .as-letter-text')?.innerText",
                ) else {
                    return Ok(());
                };
                if !answer.contains(if host.with_model {
                    "Proposition à vérifier"
                } else {
                    "Fiche •"
                }) {
                    return Err("Réponse locale inattendue".into());
                }
                web.capture("reponse.png")?;
                writeln!(
                    f,
                    "original assistant local response displayed model {} ok",
                    host.with_model
                )?;
                web.probe(r#"document.querySelector('[data-focus="fresh"]').click()"#);
            }
            5 => {
                if web.probe("!document.querySelector('.as-letter-text')&&!document.body.innerText.includes('QWERTY')")!=Some(json!(true)){return Err("conversation retained".into())}
                web.probe(r#"document.querySelector('[data-focus="mode:user"]').click()"#);
            }
            6 => {
                if web.probe("document.querySelector('.as-page')?.dataset.mode")
                    != Some(json!("user"))
                {
                    return Ok(());
                }
                web.probe("(()=>{const t=document.querySelector('.as-composer textarea');t.value='La batterie est gonflée.';t.dispatchEvent(new Event('input',{bubbles:true}));t.form.requestSubmit()})()");
            }
            7 => {
                let Some(Value::String(answer)) =
                    web.probe("document.querySelector('.as-page [role=alert]')?.innerText")
                else {
                    return Ok(());
                };
                if !answer.contains("N’utilisez plus cet appareil")
                    || answer.contains("QWERTY")
                    || host.assistant.busy()
                {
                    return Err("Alerte demandeur incorrecte".into());
                }
                web.capture("demandeur.png")?;
                writeln!(
                    f,
                    "original new conversation cleared requester warning no previous question ok"
                )?;
                web.probe(r#"document.querySelector('[data-focus="request"]').click()"#);
            }
            8 => {
                if web.probe("document.querySelector('.as-sheet textarea')?.value.includes('gonflée')&&document.body.innerText.includes('N’utilisez plus cet appareil')")!=Some(json!(true)){return Ok(())}
                web.capture("demande-ecrite.png")?;
                writeln!(
                    f,
                    "original requester fallback preserves warning no send ok"
                )?;
                web.probe(r#"document.querySelector('[data-focus="mode:tech"]').click()"#);
            }
            9 => {
                if web.probe("!document.querySelector('.as-letter-text')&&!document.body.innerText.includes('gonflée')")!=Some(json!(true)){return Err("conversation leak".into())}
                web.probe(r#"document.querySelector('[data-focus="mode:user"]').click()"#);
            }
            10 => {
                web.probe("(()=>{const t=document.querySelector('.as-composer textarea');t.value='Mon clavier est en QWERTY.';t.dispatchEvent(new Event('input',{bubbles:true}));t.form.requestSubmit()})()");
            }
            11 => {
                let Some(Value::String(instruction)) =
                    web.probe("document.querySelector('.as-card.is-advice .as-said')?.innerText")
                else {
                    return Ok(());
                };
                if instruction.is_empty()
                    || instruction.contains("Source •")
                    || instruction.contains("Proposition à vérifier")
                    || web.probe("document.querySelectorAll('.as-card.is-advice').length")
                        != Some(json!(1))
                {
                    return Err("Conseil demandeur absent ou multiple.".into());
                }
                web.capture("conseil.png")?;
                writeln!(f, "original requester single instruction ok")?;
                web.probe("document.querySelector('.nav-item[data-page=settings]').click()");
            }
            12 => {
                if web.probe("!!document.querySelector('.settings-workspace [data-setting=screen]')&&!!document.querySelector('.deployment-status')")!=Some(json!(true)){return Ok(())}
                web.capture("reglages.png")?;
                web.probe("document.querySelector('[data-setting=screen]').click()");
            }
            13 => {
                if web.probe("!!document.querySelector('dialog[open] select option')")
                    != Some(json!(true))
                {
                    return Ok(());
                }
                web.probe("document.querySelector('dialog[open]').close()");
                writeln!(f, "original settings current screen inventory ok")?;
            }
            14 => {
                if !self.models_opened{
                   self.models_opened=web.probe("(()=>{const b=document.querySelector('[data-settings-nav=assistant]');if(!b)return false;b.click();return true})()")==Some(json!(true));
                   return Ok(())
                }
                if web.probe(r#"document.querySelectorAll('ul[aria-label="Modèles locaux"] > li,ul[aria-label="Autres modèles"] > li').length"#)!=Some(json!(13)){return Ok(())}
                if !self.models_scrolled{
                  self.models_scrolled=web.probe("(()=>{const d=document.querySelector('.assistant-model-catalogue');if(!d)return false;d.open=true;d.scrollIntoView({block:'start',behavior:'instant'});return true})()")==Some(json!(true));
                  return Ok(())
                }
                if self.last.elapsed()<Duration::from_millis(2400) || web.probe("(()=>{let n=document.querySelector('.assistant-model-catalogue');if(!n||!n.open)return false;for(;n;n=n.parentElement){const s=getComputedStyle(n);if((s.filter!=='none'&&s.filter!=='blur(0px)')||Number(s.opacity)<1)return false}return true})()")!=Some(json!(true)){return Ok(())}
                web.capture("modeles.png")?;
                writeln!(f,"original model catalogue 13 cards ok")?;
                web.probe("document.querySelector('[data-settings-nav=pilotage]').click()");
            }
            15 => {
                if web.probe("!!document.querySelector('[data-open-panel=pilot-settings]')?.getClientRects().length")!=Some(json!(true)){return Ok(())}
                web.probe("document.querySelector('[data-open-panel=pilot-settings]').click()");
            }
            16 => {
                if web.probe("!!document.querySelector('.business-settings .business-rules-host')&&[...document.querySelectorAll('.business-settings button')].some(b=>b.textContent.includes('classeur Excel'))")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('.business-settings button')].find(b=>b.textContent.trim()==='Ajouter une règle').click()");
            }
            17 => {
                if web.probe("!!document.querySelector('.business-rule-row input')")
                    != Some(json!(true))
                {
                    return Ok(());
                }
                web.probe("(()=>{const e=document.querySelector('.business-rule-identity input');e.value='File active du service';e.dispatchEvent(new Event('input',{bubbles:true}));[...document.querySelectorAll('.business-settings button')].find(b=>b.textContent.trim()==='Enregistrer les paramètres').click()})()");
            }
            18 => {
                if host.settings.value["dashboard"]["business"]["weatherRules"][0]["label"]!="File active du service" || web.probe("document.querySelector('.business-rule-identity input')?.value==='File active du service'")!=Some(json!(true)){return Ok(())}
                let mut copy = preferences::Settings::load(true)?.value;
                pilot::Pilot::load(&mut copy, true, host.profile.active())?;
                if copy["dashboard"]["business"]["weatherRules"]
                    != host.settings.value["dashboard"]["business"]["weatherRules"]
                {
                    return Err(FAILED.into());
                }
                web.probe("document.querySelector('.business-rule-row').scrollIntoView({block:'center',behavior:'instant'})");
            }
            19 => {
                web.capture("pilotage.png")?;
                writeln!(f, "original business rule saved reopened and decrypted ok")?;
                web.probe("[...document.querySelectorAll('.business-settings button')].find(b=>b.textContent.includes('classeur Excel')).click()");
            }
            20 => {
                if web.probe("[...document.querySelectorAll('dialog[open]')].some(d=>d.innerText.includes('3 règles météo')&&d.innerText.includes('2 cartes visibles')&&d.innerText.includes('2 sites')&&d.innerText.includes('Vérifier les stocks'))")!=Some(json!(true)){return Ok(())}
                web.capture("import-excel.png")?;
                web.probe("[...document.querySelectorAll('dialog[open] button')].find(b=>b.textContent.trim()==='Appliquer les paramètres').click()");
            }
            21 => {
                if web.probe("document.querySelectorAll('.business-rule-row').length===3&&document.querySelectorAll('.business-sites-host input[aria-label=\"Nom du site\"]').length===2")!=Some(json!(true)){return Ok(())}
                let mut copy = preferences::Settings::load(true)?.value;
                pilot::Pilot::load(&mut copy, true, host.profile.active())?;
                if copy["dashboard"]["business"]["freshnessWarningHours"] != 72
                    || copy["dashboard"]["business"]["weatherRules"][1]["visible"] != false
                    || copy["cities"]["sites"][0]["aliases"] != json!(["Entrée", "N"])
                {
                    return Err(FAILED.into());
                }
                writeln!(
                    f,
                    "original workbook reviewed 3 rules 2 visible 2 sites applied and decrypted ok"
                )?;
                web.probe("[...document.querySelectorAll('dialog[open]')].reverse().forEach(d=>d.close())");
            }
            22 => {
                web.probe("document.querySelector('[data-settings-nav=demonstration]').click()");
            }
            23 => {
                if web.probe("!!document.querySelector('.settings-demonstration button')?.getClientRects().length")!=Some(json!(true)){return Ok(())}
                web.probe("document.querySelector('.settings-demonstration button').click()");
            }
            24 => {
                if web.probe("[...document.querySelectorAll('dialog[open] button')].some(b=>b.textContent.trim()==='Ouvrir la démonstration')")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('dialog[open] button')].find(b=>b.textContent.trim()==='Ouvrir la démonstration').click()");
            }
            25 => {
                if web.probe("document.querySelector('[data-metric-kind=active] .metric-value')?.textContent==='40'&&document.querySelector('[data-metric-kind=unassigned] .metric-value')?.textContent==='5'&&document.querySelectorAll('.home-ticket-row').length===12&&document.querySelectorAll('.home-agenda-item').length===5&&document.querySelector('[data-metric-kind=calendar] .metric-value')?.textContent==='4' && !document.querySelector('.local-test-banner').hidden")!=Some(json!(true)){return Ok(())}
                web.capture("demonstration.png")?;
                let demo=&mut host.demo.as_mut().ok_or("simulation")?.updates;
                let start=demo.run("update.state",&json!({}))?;
                let archive=demo.run("update.selectArchive",&json!({}))?;
                let mut next=demo.run("update.prepareLocal",&archive)?;
                next["confirmed"]=json!(true);
                let result=demo.run("update.install",&next)?;
                let mut previous=demo.run("update.prepareRollback",&next)?;
                previous["confirmed"]=json!(true);
                let back=demo.run("update.install",&previous)?;
                if start["version"]==result["version"]||back["version"]!=start["version"]||back["closing"]!=false||demo.run("update.install",&previous).is_ok(){
                    return Err("simulation des mises à jour".into())
                }
                writeln!(f,"original exercise virtual update restore and consumed confirmation ok")?;
                writeln!(
                    f,
                    "original exercise 60 rows active 40 unassigned 5 priority 12 ok"
                )?;
                web.probe("[...document.querySelectorAll('.home-overview-heading button')].find(b=>b.textContent.trim()==='Voir les tickets').click()");
            }
            26 => {
                if web.probe("document.querySelector('.tickets-record-grid')?.dataset.total==='60'")
                    != Some(json!(true))
                {
                    return Ok(());
                }
                if !self.density.ready(web,f)? {
                    self.last=Instant::now();
                    return Ok(())
                }
                web.probe("(()=>{const t=document.querySelector('.tickets-search-rail input');t.value='indisponible';t.dispatchEvent(new Event('input',{bubbles:true}))})()");
            }
            27 => {
                if web.probe("document.querySelector('.tickets-record-grid')?.dataset.total==='10' && !!document.querySelector('[data-focus-key=open-3]')")!=Some(json!(true)){return Ok(())}
                web.capture("recherche.png")?;
                web.probe("document.querySelector('.tickets-description-preview').click()");
            }
            28 => {
                if web
                    .probe("document.querySelector('dialog[open]')?.innerText.includes('Atelier')")
                    != Some(json!(true))
                {
                    return Ok(());
                }
                web.probe("document.querySelector('dialog[open]').close()");
                writeln!(f, "original full table search 10 with raw description ok")?;
            }
            29 => {
                web.probe("document.querySelector('[data-focus-key=open-3]').click()");
            }
            30 => {
                if web.probe("document.querySelector('.work-ticket-heading h2')?.innerText.includes('#4 ')&&document.querySelectorAll('.tickets-journal-event').length===4&&document.querySelector('.tickets-journal')?.innerText.includes('Solution')&&document.querySelector('.tickets-plan-link')?.innerText.includes('Application de formation indisponible')")!=Some(json!(true)){return Ok(())}
                web.capture("fiche.png")?;
                if web.probe(r#"(()=>{
                  const root=document.documentElement;
                  const title=document.querySelector('.tickets-detail-pane .tickets-path-title');
                  const heading=document.querySelector('.work-ticket-heading h2');
                  if(!title||!heading||root.classList.contains('pilot-dense-tickets'))return false;
                  try {
                    root.classList.add('pilot-dense-tickets');
                    return getComputedStyle(title).display==='none'&&heading.getBoundingClientRect().height>0;
                  } finally {root.classList.remove('pilot-dense-tickets');}
                })()"#)!= Some(json!(true)) {return Err("Le titre unique de la fiche compacte n’est pas visible.".into())}
                writeln!(f, "compact single ticket title ok")?;
                web.probe("document.querySelector('.tickets-journal').scrollIntoView({block:'center',behavior:'instant'})");
            }
            31 => {
                web.capture("journal.png")?;
                web.probe("(()=>{const n=document.querySelector('.tickets-personal textarea');n.value='Note de simulation HP';n.dispatchEvent(new Event('input',{bubbles:true}));[...document.querySelectorAll('.tickets-personal button')].find(b=>b.textContent.trim()==='Enregistrer').click()})()");
            }
            32 => {
                if web.probe("document.querySelector('.tickets-save-status')?.textContent.includes('Enregistré dans la simulation')")!=Some(json!(true)){return Ok(())}
                web.probe("document.querySelector('.tickets-back').click()");
            }
            33 => {
                if web.probe("!!document.querySelector('.tickets-workspace[data-view=list] [data-focus-key=open-3]')&&document.querySelector('.tickets-record-grid')?.dataset.total==='10'")!=Some(json!(true)){return Ok(())}
                web.probe("document.querySelector('[data-focus-key=open-3]').click()");
            }
            34 => {
                if web.probe("document.querySelector('.tickets-personal textarea')?.value==='Note de simulation HP'&&document.querySelector('.work-ticket-heading h2')?.innerText.includes('#4 ')")!=Some(json!(true)){return Ok(())}
                web.probe("document.querySelector('.tickets-personal textarea').scrollIntoView({block:'center',behavior:'instant'})");
            }
            35 => {
                web.capture("note.png")?;
                writeln!(
                    f,
                    "original exercise note without reminder saved and reopened on ticket 4 ok"
                )?;
                web.probe("[...document.querySelectorAll('button')].find(b=>b.textContent.trim()==='Actions assistées').click()");
            }
            36 => {
                if web.probe(
                    "!!document.querySelector('.tickets-tool-modal[open] .work-action-status')",
                ) != Some(json!(true))
                {
                    return Ok(());
                }
                web.probe("[...document.querySelectorAll('.tickets-tool-modal button')].find(b=>b.textContent.trim()==='Relire les formulaires simulés').click()");
            }
            37 => {
                if web.probe("document.querySelector('option[value=simulation-priority]')?.parentElement.options.length===7")!=Some(json!(true)){return Ok(())}
                web.probe("(()=>{const pick=document.querySelector('option[value=simulation-priority]').parentElement;pick.value='simulation-priority';pick.dispatchEvent(new Event('change',{bubbles:true}));document.querySelector('.ticket-action-settings').open=true;document.querySelector('.ticket-action-settings button').click()})()");
            }
            38 => {
                if web.probe("[...document.querySelectorAll('.tickets-tool-modal select')].some(s=>s.value==='2'&&s.options.length===6)")!=Some(json!(true)){return Ok(())}
                web.capture("formulaires.png")?;
                web.probe("(()=>{const ctl=[...document.querySelectorAll('.tickets-tool-modal select')].find(s=>s.value==='2'&&s.options.length===6);ctl.value='6';ctl.dispatchEvent(new Event('change',{bubbles:true}));[...document.querySelectorAll('.tickets-tool-modal button')].find(b=>b.textContent.includes('Prévisualiser')).click()})()");
            }
            39 => {
                if web.probe("document.querySelector('.work-write-plan')?.innerText.includes('Majeure')&&document.querySelector('.work-write-plan')?.innerText.includes('Basse')")!=Some(json!(true)){return Ok(())}
                web.capture("apercu.png")?;
                web.probe("[...document.querySelectorAll('dialog[open] .modal-actions button')].find(b=>b.textContent.includes('Appliquer au ticket simulé 4')).click()");
            }
            40 => {
                if web.probe("document.querySelector('.work-action-status')?.innerText.includes('Modification simulée appliquée')&&!!document.querySelector('.work-receipt')")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('.ticket-action-settings button')].find(b=>b.textContent.includes('Oublier')).click()");
            }
            41 => {
                if web.probe("!!document.querySelector('.work-receipt')&&!document.querySelector('.tickets-tool-modal option[value=simulation-priority]')")!=Some(json!(true)){return Ok(())}
                web.probe(
                    "document.querySelector('.tickets-tool-modal .modal-heading button').click()",
                );
            }
            42 => {
                if web.probe("!document.querySelector('.tickets-tool-modal[open]')&&document.querySelector('.tickets-source-facts')?.innerText.includes('Majeure')")!=Some(json!(true)){return Ok(())}
                writeln!(
                    f,
                    "original exercise seven forms save preview confirmation priority re-read remove no POST ok"
                )?;
                web.probe("document.querySelector('.tickets-back').click()");
            }

            43 => {
                if web.probe("!!document.querySelector('.tickets-workspace[data-view=list] .tickets-resume-card')&&document.querySelector('.tickets-record-grid')?.dataset.total==='10'")!=Some(json!(true)){return Ok(())}
                writeln!(
                    f,
                    "original ticket 4 journal solution two follow-ups task return preserved search ok"
                )?;
                web.probe("document.querySelector('[data-focus-key=open-3]').click()");
            }
            44 => {
                if web.probe("document.querySelector('.tickets-personal textarea')?.value==='Note de simulation HP'")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('.tickets-personal button')].find(b=>b.textContent.trim()==='Enregistrer et partager la note').click()");
            }
            45 => {
                if !host.demo.as_mut().is_some_and(|d| d.published()) {
                    return Ok(());
                }
                web.probe("(()=>{const n=document.querySelector('.tickets-personal textarea');n.value='Autre note locale';n.dispatchEvent(new Event('input',{bubbles:true}));[...document.querySelectorAll('.tickets-personal button')].find(b=>b.textContent.trim()==='Enregistrer').click()})()");
            }
            46 => {
                if web.probe("document.querySelector('.tickets-save-status')?.textContent.includes('Enregistré dans la simulation')")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('.tickets-personal button')].find(b=>b.textContent.trim()==='Voir le travail partagé').click()");
            }
            47 => {
                if web.probe("document.querySelector('[data-workspace-id] .library-result-excerpt')?.textContent==='Note de simulation HP'&&!!document.querySelector('.library-business-status')")!=Some(json!(true)){return Ok(())}
                web.probe("document.querySelector('[data-workspace-id]').scrollIntoView({block:'center',behavior:'instant'})");
            }
            48 => {
                web.capture("equipe.png")?;
                web.probe("[...document.querySelectorAll('[data-workspace-id] button')].find(b=>b.textContent.trim()==='Examiner et reprendre').click()");
            }
            49 => {
                if web.probe("[...document.querySelectorAll('.library-detail-text')].some(e=>e.textContent==='Note de simulation HP')&&[...document.querySelectorAll('.library-detail-text')].some(e=>e.textContent==='Autre note locale')")!=Some(json!(true)){return Ok(())}
                web.capture("reprise.png")?;
                web.probe("[...document.querySelectorAll('dialog[open] button')].find(b=>b.textContent.trim()==='Ajouter à ma note').click()");
            }
            50 => {
                if web.probe("document.querySelector('.tickets-personal textarea')?.value==='Autre note locale\\n\\nNote d’équipe — Simulation\\nNote de simulation HP'")!=Some(json!(true)){return Ok(())}
                writeln!(
                    f,
                    "original team shared saved note reviewed both versions and appended once to ticket 4 ok"
                )?;
                web.probe("document.querySelector('.nav-item[data-page=data]').click()");
            }
            51=>{
                if web.probe("[...document.querySelectorAll('button')].some(b=>b.textContent.includes('Collecter plusieurs recherches'))")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('button')].find(b=>b.textContent.includes('Collecter plusieurs recherches')).click()");
            }
            52=>{
                if web.probe("document.querySelectorAll('.grouped-collection-modal input[data-grouped-source]:checked').length===1")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('.grouped-collection-modal button')].find(b=>b.textContent.includes('Collecter les recherches simulées')).click()");
            }
            53=>{
                if web.probe("document.querySelector('[data-grouped-collection=complete]')?.innerText.includes('60 lignes')&&document.querySelector('.grouped-collection-progress')?.innerText.includes('Terminé')")!=Some(json!(true)){return Ok(())}
                web.capture("campagne.png")?;
                writeln!(f,"original grouped collection saved selection and received simulation 60 rows ok")?;
                web.probe("[...document.querySelectorAll('.grouped-collection button')].find(b=>b.textContent.trim()==='Fermer').click()");
            }
            54 => {
                if web.probe("!!document.querySelector('[data-open-panel=library]')")
                    != Some(json!(true))
                {
                    return Ok(());
                }
                web.probe("document.querySelector('[data-open-panel=library]').click()");
            }
            55=>{
                if web.probe("[...document.querySelectorAll('.library-storage button')].some(b=>b.textContent.includes('Synchroniser le partage simulé')&&!b.disabled)")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('.library-storage button')].find(b=>b.textContent.includes('Synchroniser le partage simulé')).click()");
            }
            56=>{
                if web.probe("document.body.innerText.includes('Simulation synchronisée')")!=Some(json!(true)){return Ok(())}
                writeln!(f,"original library replica synchronization local only ok")?;
            }
            57 => {
                if web.probe(
                    "document.querySelectorAll('[data-ticket-key].library-result').length===25",
                ) != Some(json!(true))
                {
                    return Ok(());
                }
                web.probe("document.querySelector('[data-ticket-key].library-result').scrollIntoView({block:'center',behavior:'instant'})");
            }
            58 => {
                web.capture("bibliotheque.png")?;
                web.probe("[...document.querySelectorAll('.library-result-actions button')].find(b=>b.textContent.trim()==='Lire le contenu conservé').click()");
            }
            59 => {
                if web.probe("document.querySelector('.library-ticket-content')?.innerText.includes('Suivis, tâches et solutions de simulation')")!=Some(json!(true)){return Ok(())}
                writeln!(
                    f,
                    "original library 25 entries read details with history ok"
                )?;
                web.probe("[...document.querySelectorAll('dialog[open]')].reverse().forEach(d=>d.close())");
            }
            60 => {
                if web.probe("!!document.querySelector('[data-open-panel=team]')")!=Some(json!(true)){return Ok(())}
                web.probe("document.querySelector('[data-open-panel=team]').click()");
            }
            61 => {
                if web.probe("(()=>{const b=[...document.querySelectorAll('button')].find(x=>x.textContent.trim()==='Partager la configuration actuelle');if(!b)return false;b.click();return true})()")!=Some(json!(true)){return Ok(())}
            }
            62 => {
                if web.probe("(()=>{const b=[...document.querySelectorAll('dialog[open] button')].find(x=>x.textContent.trim()==='Publier dans l’espace d’équipe');if(!b)return false;b.click();return true})()")!=Some(json!(true)){return Ok(())}
            }
            63 => {
                if web.probe("(()=>{const b=[...document.querySelectorAll('[data-workspace-id] button')].find(x=>x.textContent.trim()==='Examiner cette configuration');if(!b)return false;b.click();return true})()")!=Some(json!(true)){return Ok(())}
            }
            64 => {
                if web.probe("[...document.querySelectorAll('dialog[open] button')].some(b=>b.textContent.trim()==='Appliquer les sections partagées')&&document.body.innerText.includes('Différences suivantes')")!=Some(json!(true)){return Ok(())}
                web.capture("configuration.png")?;
                self.reviewed=host.revision;
                web.probe("[...document.querySelectorAll('dialog[open] button')].find(b=>b.textContent.trim()==='Appliquer les sections partagées').click()");
            }
            65 => {
                if host.revision!=self.reviewed+1||web.probe("![...document.querySelectorAll('dialog[open] button')].some(b=>b.textContent.trim()==='Appliquer les sections partagées')")!=Some(json!(true)){return Ok(())}
                writeln!(f,"original shared configuration published reviewed applied once in exercise ok")?;
                web.probe("document.querySelector('.library-business-conflict button')?.click()");
            }
            66 => {
                if web.probe("[...document.querySelectorAll('dialog[open] button')].some(b=>b.textContent.trim()==='Appliquer la proposition reçue')&&!!document.querySelector('.library-conflict-pair')")!=Some(json!(true)){return Ok(())}
                web.capture("versions.png")?;
                self.reviewed=host.revision;
                web.probe("[...document.querySelectorAll('dialog[open] button')].find(b=>b.textContent.trim()==='Appliquer la proposition reçue').click()");
            }
            67 => {
                if host.revision!=self.reviewed+1||web.probe("!document.querySelector('.library-business-conflict')&&!document.querySelector('.library-conflict-pair')")!=Some(json!(true)){return Ok(())}
                writeln!(f,"original business conflict incoming applied once no network ok")?;
                web.probe("[...document.querySelectorAll('dialog[open]')].reverse().forEach(d=>d.close())");
            }
            68 => {
                if web.probe("!!document.querySelector('[data-open-panel=shared-records]')")!=Some(json!(true)){return Ok(())}
                web.probe("document.querySelector('[data-open-panel=shared-records]').click()");
            }
            69 => {
                if web.probe("!!document.querySelector('[data-shared-dataset]')&&document.body.innerText.includes('relevé de l’équipe')")!=Some(json!(true)){return Ok(())}
                web.capture("releves.png")?;
                self.reviewed=host.revision;
                web.probe("document.querySelector('[data-shared-dataset]').click()");
            }
            70 => {
                if host.revision!=self.reviewed+1||web.probe("document.querySelector('.tickets-record-grid')?.dataset.total==='10'&&document.querySelector('.tickets-search-rail input')?.value==='indisponible'")!=Some(json!(true)){return Ok(())}
                web.probe("(()=>{const t=document.querySelector('.tickets-search-rail input');t.value='revu par';t.dispatchEvent(new Event('input',{bubbles:true}))})()");
            }
            71 => {
                if web.probe("document.querySelector('.tickets-record-grid')?.dataset.total==='1'&&!!document.querySelector('[data-focus-key=open-59]')")!=Some(json!(true)){return Ok(())}
                web.probe("(()=>{const t=document.querySelector('.tickets-search-rail input');t.value='';t.dispatchEvent(new Event('input',{bubbles:true}))})()");
            }
            72 => {
                if web.probe("document.querySelector('.tickets-record-grid')?.dataset.total==='60'")!=Some(json!(true)){return Ok(())}
                writeln!(f,"original shared dataset gzip reopened 60 tickets ok")?;
                writeln!(f,"original preserved filter 10 then revised ticket 60 alone before clearing ok")?;
            }
            73=>{
                if web.probe("!!document.querySelector('[data-correct-row=\"0\"]')")!=Some(json!(true)){return Ok(())}
                self.reviewed=host.revision;
                web.probe("document.querySelector('[data-correct-row=\"0\"]').click()");
            }
            74=>{
                if web.probe("document.querySelectorAll('.maps-correction-dialog [data-correction-site]').length===4")!=Some(json!(true)){return Ok(())}
                web.probe("document.querySelector('.maps-correction-dialog [data-correction-site]').click()");
            }
            75=>{
                if web.probe("document.querySelector('.maps-correction-picked')?.innerText.includes('Site exemple A')")!=Some(json!(true)){return Ok(())}
                web.capture("correction.png")?;
                web.probe("document.querySelector('.maps-correction-dialog .modal-actions .primary').click()");
            }
            76=>{
                if web.probe("[...document.querySelectorAll('dialog[open]')].some(d=>d.innerText.includes('Site exemple B → Site exemple A'))")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('dialog[open] button')].find(b=>b.textContent.includes('Appliquer cette correction')).click()");
            }
            77=>{
                if host.revision!=self.reviewed+1||web.probe("document.querySelector('[data-correct-row=\"0\"]')?.closest('.tickets-row-place')?.innerText.includes('Correction manuelle')")!=Some(json!(true)){return Ok(())}
                writeln!(f,"original locations single correction applied after preview and refreshed ok")?;
                web.probe("document.querySelector('[data-correct-row=\"0\"]').click()");
            }
            78=>{
                if web.probe("!!document.querySelector('.maps-correction-dialog [data-correction-site]')")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('.maps-correction-dialog button')].find(b=>b.textContent.includes('Retirer la correction')).click()");
            }
            79=>{
                if web.probe("[...document.querySelectorAll('dialog[open]')].some(d=>d.innerText.includes('Site exemple A → Site exemple B'))")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('dialog[open] button')].find(b=>b.textContent.includes('Appliquer cette correction')).click()");
            }
            80=>{
                if host.revision!=self.reviewed+2||web.probe("document.querySelector('[data-correct-row=\"0\"]')?.closest('.tickets-row-place')?.innerText.includes('Site exemple B')")!=Some(json!(true)){return Ok(())}
                writeln!(f,"original locations removed correction and restored source site B ok")?;
            }
            81 => {
                web.probe("[...document.querySelectorAll('dialog[open]')].reverse().forEach(d=>d.close())");
            }
            82 => {
                web.probe("document.querySelector('.nav-item[data-page=home]').click()");
            }
            83 => {
                if web.probe("document.querySelector('[data-metric-kind=active] .metric-value')?.textContent==='40'")!=Some(json!(true)){return Ok(())}
                web.probe("document.querySelector('[data-metric-kind=active]').click()");
            }
            84 => {
                if web.probe("document.querySelector('.tickets-record-grid')?.dataset.total==='40'&&document.querySelectorAll('.tickets-record-grid tbody tr').length===40")!=Some(json!(true)){return Ok(())}
                web.capture("actifs.png")?;
                web.probe("document.querySelector('.nav-item[data-page=home]').click()");
            }
            85 => {
                if web.probe("[...document.querySelectorAll('.home-agenda-item')].some(e=>e.innerText.includes('Application de formation indisponible'))")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('.home-agenda-item')].find(e=>e.innerText.includes('Application de formation indisponible')).querySelector('button').click()");
            }
            86 => {
                if web.probe("!!document.querySelector('.calendar-event')&&document.querySelector('.calendar-editor-body [name=title]')?.value.includes('Application de formation indisponible')&&document.querySelector('.calendar-ticket-chips')?.textContent.includes('#4')&&!document.querySelector('.calendar-message.danger')")!=Some(json!(true)){return Ok(())}
                web.capture("planning.png")?;
                writeln!(
                    f,
                    "original calendar four visits and one absence, agenda to linked intervention 4 ok"
                )?;
                web.probe("(()=>{const e=document.querySelector('.calendar-editor-body [name=title]');e.value='Contrôle du poste fictif';e.dispatchEvent(new Event('input',{bubbles:true}));document.querySelector('[data-calendar-action=save]').click()})()");
            }
            87 => {
                if web.probe("!!document.querySelector('[data-calendar-action=override]')&&document.querySelector('.calendar-editor-feedback')?.textContent.includes('plages de présence')")!=Some(json!(true)){return Ok(())}
                web.probe("document.querySelector('.calendar-editor-feedback').scrollIntoView({block:'center',behavior:'instant'})");
            }
            88 => {
                web.capture("contrainte.png")?;
                web.probe("document.querySelector('[data-calendar-action=override]').click()");
            }
            89 => {
                if web.probe("!!document.querySelector('[data-calendar-action=undo]')&&[...document.querySelectorAll('.calendar-notices button')].some(b=>b.textContent.includes('Tout afficher'))")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('.calendar-notices button')].find(b=>b.textContent.includes('Tout afficher')).click()");
            }
            90 => {
                if web.probe("!!document.querySelector('[data-calendar-action=undo]')&&[...document.querySelectorAll('.calendar-event')].some(e=>e.textContent.includes('Contrôle du poste fictif'))")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('.calendar-event')].find(e=>e.textContent.includes('Contrôle du poste fictif')).scrollIntoView({block:'center',behavior:'instant'})");
            }
            91 => {
                web.capture("modification.png")?;
                web.probe("document.querySelector('[data-calendar-action=undo]').click()");
            }
            92 => {
                if web.probe("!document.querySelector('[data-calendar-action=undo]')&&[...document.querySelectorAll('.calendar-event')].some(e=>e.textContent.includes('Application de formation indisponible'))&&![...document.querySelectorAll('.calendar-event')].some(e=>e.textContent.includes('Contrôle du poste fictif'))")!=Some(json!(true)){return Ok(())}
                writeln!(
                    f,
                    "original calendar warning deliberate save and undo restored ticket 4 no POST ok"
                )?;
                web.probe("document.querySelector('.nav-item[data-page=home]').click()");
            }
            93=>{
                if web.probe("[...document.querySelectorAll('.home-personal-tools button')].some(b=>b.textContent.includes('Équipe et charge'))")!=Some(json!(true)){return Ok(())}
                web.probe("document.querySelector('.home-personal-tools').open=true;[...document.querySelectorAll('.home-personal-tools button')].find(b=>b.textContent.includes('Équipe et charge')).click()");
            }
            94=>{
                if web.probe("document.body.innerText.includes('7 sans technicien')&&document.querySelectorAll('[aria-label^=\"Comparer \"]').length>=6&&document.body.innerText.includes('Alex Exemple')")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('button')].find(b=>b.textContent.includes('7 sans technicien')).click()");
            }
            95=>{
                if web.probe("[...document.querySelectorAll('dialog[open]:not(.workspace-tool-panel) button')].filter(b=>b.textContent.trim()==='Ouvrir').length===7")!=Some(json!(true)){return Ok(())}
                writeln!(f,"original technicians six people seven unassigned linked rows ok")?;
                web.probe("[...document.querySelectorAll('dialog[open]:not(.workspace-tool-panel) button')].find(b=>b.textContent.trim()==='Fermer').click()");
            }
            96=>{
                web.probe("[...document.querySelectorAll('button')].find(b=>b.textContent.trim()==='Alex Exemple').click()");
            }
            97=>{
                if web.probe("document.querySelectorAll('dialog[open]:not(.workspace-tool-panel) textarea').length===5")!=Some(json!(true)){return Ok(())}
                web.probe(r#"(()=>{let d=document.querySelector('dialog[open]:not(.workspace-tool-panel)'),t=d.querySelectorAll('textarea');t[0].value='Privé exercice';t[1].value='Réseau\nImpression';t[2].value='Est';d.querySelector('input[max="1440"]').value='240';d.querySelector('input[max="100000"]').value='8';d.querySelector('input[type="checkbox"]').checked=true})()"#);
            }
            98=>{
                web.capture("declarations.png")?;
                web.probe("[...document.querySelectorAll('dialog[open]:not(.workspace-tool-panel) button')].find(b=>b.textContent.includes('Enregistrer les déclarations')).click()");
            }
            99=>{
                if web.probe("!document.querySelector('dialog[open]:not(.workspace-tool-panel)')&&document.body.innerText.includes('★ Alex Exemple')&&document.body.innerText.includes('125 %')&&document.body.innerText.includes('240')")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('button')].find(b=>b.textContent.includes('Partager les compétences')).click()");
            }
            100=>{
                if web.probe("document.body.innerText.includes('Contribution enregistrée')")!=Some(json!(true)){return Ok(())}
                writeln!(f,"original technicians declared capacity 240 target 8 load 125 percent published in exercise ok")?;
            }
            101=>{
                web.capture("techniciens.png")?;
                web.probe("[...document.querySelectorAll('button')].find(b=>b.textContent.includes('Couverture sur 7 jours')).click()");
            }
            102=>{
                if web.probe("document.querySelector('dialog[open]:not(.workspace-tool-panel)')?.innerText.includes('Matin')&&document.querySelector('dialog[open]:not(.workspace-tool-panel)')?.innerText.includes('Après-midi')&&document.querySelector('dialog[open]:not(.workspace-tool-panel)')?.innerText.includes('Alex Exemple')")!=Some(json!(true)){return Ok(())}
                web.capture("couverture.png")?;
                writeln!(f,"original technicians coverage seven days morning afternoon ok")?;
                web.probe("[...document.querySelectorAll('dialog[open]:not(.workspace-tool-panel) button')].find(b=>b.textContent.trim()==='Fermer').click()");
            }
            103=>{
                web.probe("[...document.querySelectorAll('.workspace-tool-panel button')].find(b=>b.textContent.trim()==='Organisation').click()");
            }
            104=>{
                if web.probe("document.querySelector('.workspace-tool-panel')?.innerText.includes('Actif confirmé')&&!!document.querySelector('.workspace-tool-panel tbody tr button')")!=Some(json!(true)){return Ok(())}
                web.capture("repartition.png")?;
                web.probe("document.querySelector('.workspace-tool-panel tbody tr button').click()");
            }
            105=>{
                if web.probe(r#"!!document.querySelector('.workspace-tool-panel input[max="10080"]')"#)!=Some(json!(true)){return Ok(())}
                web.probe(r#"(()=>{let p=document.querySelector('.workspace-tool-panel');p.querySelector('input[max="10080"]').value='45';p.querySelector('input[maxlength="1200"]').value='Passation locale';[...p.querySelectorAll('button')].find(b=>b.textContent.includes('Enregistrer cette proposition locale')).click()})()"#);
            }
            106=>{
                if web.probe("document.querySelector('.workspace-tool-panel').innerText.includes('Passation locale')&&[...document.querySelectorAll('.workspace-tool-panel button')].some(b=>b.textContent.trim()==='Retirer')")!=Some(json!(true)){return Ok(())}
                writeln!(f,"original planning reviewed and saved local assignment ok")?;
                web.probe("[...document.querySelectorAll('.workspace-tool-panel button')].find(b=>b.textContent.includes('Charge avant / après')).click()");
            }
            107=>{
                if web.probe("document.querySelector('.workspace-tool-panel').innerText.includes('Avant minimum')&&document.querySelectorAll('.workspace-tool-panel tbody tr').length===6")!=Some(json!(true)){return Ok(())}
                web.capture("charges.png")?;
                web.probe(r#"(()=>{let p=document.querySelector('.workspace-tool-panel');p.querySelector('input[maxlength="200"]').value='Atelier local';[...p.querySelectorAll('button')].find(b=>b.textContent.includes('Enregistrer et partager la répartition')).click()})()"#);
            }
            108=>{
                if web.probe("document.body.innerText.includes('Contribution enregistrée')")!=Some(json!(true)){return Ok(())}
                writeln!(f,"original planning before after six loads and simulated publication ok")?;
                web.probe("[...document.querySelectorAll('.workspace-tool-panel button')].find(b=>b.textContent.includes('Tickets et propositions')).click()");
            }
            109=>{
                if web.probe("[...document.querySelectorAll('.workspace-tool-panel button')].some(b=>b.textContent.trim()==='Retirer')")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('.workspace-tool-panel button')].find(b=>b.textContent.trim()==='Retirer').click()");
            }
            110=>{
                if web.probe("[...document.querySelectorAll('.workspace-tool-panel button')].some(b=>b.textContent.trim()==='Retirer')")!=Some(json!(false)){return Ok(())}
                writeln!(f,"original planning removed local proposal ok")?;
            }
            111=>{
                web.probe("document.querySelector('.workspace-tool-panel .modal-heading button').click()");
            }
            112=>{
                if web.probe("!document.querySelector('dialog[open]')")!=Some(json!(true)){return Ok(())}
                web.probe(r#"void (async()=>{
                    const base = location.origin + '/js/';
                    const {api} = await import(base+'bridge.js');
                    const {openSiteMap} = await import(base+'pages/maps.js');
                    const {revision}=await api.call('terrain.tours.state');
                    const tours=(op,v={})=>api.call('terrain.tours.'+op,{revision,...v});
                    const roster=await api.call('identity.get',{limit:30});
                    if(!roster.people.length)return;
                    const person=roster.people[0].key;
                    const current=await api.call('identity.set',{key:person,revision});
                    if(current.key!==person)return;
                    if((await api.call('identity.get',{currentOnly:true})).current.key!==person)return;
                    await api.call('identity.clear',{revision});
                    const created=await api.call('identity.create',{revision,label:'Renfort de démonstration'});
                    const linked=await api.call('calendar.identity',{revision,key:created.key});
                    if(linked.personalTechnician!==created.key)return;
                    await api.call('identity.clear',{revision});
                    const cal=(op,v={})=>api.call('calendar.'+op,v);
                    const reminders=await cal('reminders.check',{scope:'all'});
                    if(reminders.count!==reminders.items.length)return;
                    const agenda=await cal('get');
                    const candidates=agenda.occurrences.filter(v=>!v.recurrence&&v.tickets.length&&!['done','cancelled'].includes(v.state));
                    if(candidates.length<2)return;
                    const [intervention]=candidates;
                    const suggestions=await cal('suggest',{from:agenda.from,to:agenda.to,intervention,expectedRevision:intervention.revision,limit:2});
                    if(!suggestions.suggestions.length)return;
                    const items=candidates.slice(0,2).map(v=>({id:v.id,occurrenceKey:v.key,originalStartLocal:v.originalStartLocal,expectedRevision:v.revision}));
                    const before=await cal('shift',{items,minutes:15,preview:true});
                    const change=await cal('shift',{token:before.token,allowConflicts:true,conflictFingerprint:before.conflictFingerprint});
                    if(!change.saved||!change.undoToken)return;
                    const moved=await cal('get');
                    if(!items.every(i=>moved.occurrences.some(o=>o.id===i.id&&o.startLocal!==i.originalStartLocal)))return;
                    await cal('undo',{token:change.undoToken});
                    const after=await cal('get');
                    if(!items.every(i=>after.occurrences.some(o=>o.id===i.id&&o.startLocal===i.originalStartLocal)))return;
                    const view=await api.call('maps.workspace.get',{revision});
                    const mapRows=await api.call('maps.workspace.rows',{token:view.token,limit:2});
                    if(mapRows.total<2||mapRows.items.length!==2)return;
                    if(await api.call('maps.workspace.copyIds',{token:view.token}).then(()=>true,()=>false))return;
                    const services=await api.call('terrain.services.get');
                    if(services.routingProfile!=='driving')return;
                    await api.call('terrain.services.save',{settings:services});
                    const sites=await api.call('terrain.reference.list',{kind:'site'});
                    if(sites.total!==4)return;
                    const detail=await api.call('terrain.reference.detail',{kind:'site',id:sites.items[0].id});
                    const test=await api.call('terrain.reference.simulate',{revision,draftVersion:detail.draftVersion,title:detail.entry.name});
                    if(test.match.siteId!==detail.entry.id)return;
                    const choices=await api.call('terrain.reference.lookup',{kind:'place'});
                    if(!choices.items.length||!(await tours('point',{place:choices.items[0].value})).label)return;
                    await tours('select',{rows:[0,1,2,4]});
                    const date='2024-03-04';
                    let draft=await tours('create',{name:'Préparation locale',date,technician:person});
                    const req=(op,v={})=>tours(op,{draftVersion:draft.draftVersion,...v});
                    if(draft.draft.tickets!==4)return;
                    draft=await req('edit',{fields:{...draft.draft,notes:'Contrôle hors ligne'}});
                    const stop=(await req('stops')).items[0].stop;
                    draft=await req('stopEdit',{stopId:stop.id,fields:{...stop,durationMinutes:35}});
                    draft=await req('move',{stopId:stop.id,delta:1});
                    draft=await req('proximity');
                    const recon=await req('reconciliation');
                    if(recon.total!==4)return;
                    const capacity=await req('capacity',{technicians:[person],days:2});
                    if(capacity.total!==2)return;
                    draft=await req('save');
                    const id=draft.draft.id;
                    if(draft.dirty||!(await tours('day',{date})).total)return;
                    draft=await req('duplicate',{name:'Copie locale'});
                    if(!(await req('compare',{otherId:id})).sameBasket)return;
                    draft=await tours('open',{id,discardDraft:true});
                    await req('delete',{confirmed:true});
                    if((await tours('list')).total!==0)return;
                    await tours('select',{clear:true});

                    const fromSearch=await tours('createFromSearch',{name:'Visite ciblée',date:'2024-03-04',technician:'NORA EXEMPLE',ticketSearch:{revision,indices:[3]}});
                    if(fromSearch.draft.tickets!==1)return;
                    const rebuilt=await tours('rebuild',{draftVersion:fromSearch.draftVersion});
                    const ready=await tours('transition',{draftVersion:rebuilt.draftVersion,state:'ready',reason:'Contrôle avant départ'});
                    if(ready.draft.state!=='ready'||ready.dirty)return;
                    const allocation=await tours('allocate',{draftVersion:ready.draftVersion,technicians:['NORA EXEMPLE'],days:1});
                    if(!allocation.state.dirty||allocation.assignedStops+allocation.unassigned.length!==1)return;
                    await tours('delete',{draftVersion:allocation.state.draftVersion,confirmed:true});
                    const original=await tours('projection',{order:'alphabetical'});
                    const cityId=original.items[0].cityId;
                    const reordered=await tours('projectionMove',{cityId,delta:1});
                    if(reordered.items[1].cityId!==cityId)return;
                    if(!(await tours('projectionSave')).saved)return;
                    if((await tours('projection',{order:'saved'})).items[1].cityId!==cityId)return;
                    const sample=await api.call('maps.preview',{kind:'city',id:'1'.padStart(32,'0')});
                    if(sample.routes[0].places[0].label!=='Ville exemple A')return;
                    if((await api.call('library.index.get')).available!==false)return;
                    const attempt=await api.call('maps.tiles',{token:sample.token,enabled:true});
                    if(attempt.enabled!==false)return;
                    await api.call('maps.tiles',{token:sample.token,enabled:false});
                    for(const op of ['relais.cuda.install','relais.cuda.enable','relais.cuda.remove','relais.kbza.operation','relais.memory.save','library.index.embed']){
                        if(await api.call(op,{}).then(()=>true,()=>false))return;
                    }
                    await openSiteMap({api,signal:new AbortController().signal});
                })()"#);
            }
            113=>{
                if web.probe("document.querySelectorAll('.maps-dialog .maps-marker').length===4&&document.querySelectorAll('.maps-dialog .maps-place').length===4&&!document.querySelector('.maps-dialog .leaflet-tile')")!=Some(json!(true)){return Ok(())}
                if web.probe(r#"(()=>{const d=document.querySelector('.maps-dialog');return !!d&&d.querySelector('.maps-state')?.textContent==='Fond local · sans rues'&&getComputedStyle(d).opacity==='1'&&!d.getAnimations({subtree:true}).some(a=>a.playState==='running'&&Number.isFinite(a.effect?.getTiming().iterations))})()"#)!=Some(json!(true)){return Ok(())}
                writeln!(f,"original calendar shift and undo two visits, map copy cancelled, ready from search and projection saved ok")?;
                web.capture("carte-sites.png")?;
                writeln!(f,"original four offline sites and city, map permission, simulation isolation ok")?;
                web.probe("document.querySelector('.maps-dialog .modal-heading button').click()");
            }
            114=>{
                if web.probe("!document.querySelector('dialog[open]')")!=Some(json!(true)){return Ok(())}
                web.probe("document.querySelector('.nav-item[data-page=home]').click()");
            }
            115=>{
                if web.probe("[...document.querySelectorAll('.home-workspace button')].some(b=>b.textContent.includes('Carte des tickets'))")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('.home-workspace button')].find(b=>b.textContent.includes('Carte des tickets')).click()");
            }
            116=>{
                if web.probe("!!document.querySelector('.terrain-map-page[data-ready=true]')&&!!document.querySelector('.maps-selection-panel')&&!document.querySelector('.terrain-map-page .leaflet-tile')")!=Some(json!(true)){return Ok(())}
                web.capture("carte-tickets.png")?;
                web.probe("[...document.querySelectorAll('.maps-selection-panel button')].find(b=>b.textContent.includes('Préparer une tournée')).click()");
            }
            117=>{
                if web.probe("!!document.querySelector('.maps-tour-form')")!=Some(json!(true)){return Ok(())}
                web.probe("document.querySelector('.maps-tour-dialog .modal-actions .primary').click()");
            }
            118=>{
                if web.probe("document.querySelectorAll('.maps-tour-preview tbody tr').length>0&&!document.querySelector('.maps-replace-draft')")!=Some(json!(true)){return Ok(())}
                if web.probe("getComputedStyle(document.querySelector('.maps-tour-dialog')).opacity==='1'&&!document.querySelector('.maps-tour-dialog').getAnimations().some(a=>a.playState==='running')")!=Some(json!(true)){return Ok(())}
                web.capture("tournee-apercu.png")?;
                web.probe("document.querySelector('.maps-tour-dialog .modal-actions .primary').click()");
            }
            119=>{
                if web.probe("!!document.querySelector('dialog[data-workspace-panel=planning] .tour-stop-card')&&document.querySelector('.terrain-tours-page').innerText.includes('Planning calculé')")!=Some(json!(true)){return Ok(())}
                web.capture("tournee-planning.png")?;
                writeln!(f,"original offline ticket map to tour draft and calculated planning ok")?;
                web.probe(r#"void(async()=>{
                   const {api}=await import(location.origin+'/js/bridge.js');
                   const call=(op,a={})=>api.call('terrain.tours.'+op,a);
                   const state=await call('state'), revision=state.revision, draftVersion=state.draftVersion;
                   if(!state.dirty||state.draft.stops<1)return;
                   if(await call('save',{revision,draftVersion:draftVersion-1}).then(()=>true,()=>false))return;
                   if(await call('create',{revision,date:'2024-03-04',name:'Écrasement'}).then(()=>true,()=>false))return;
                   const ref=await api.call('terrain.reference.state');
                   if(ref.sites!==4)return;
                   const rows=await api.call('terrain.review.list',{revision,filter:'all',limit:1});
                   if(rows.total!==60)return;
                   const first=await api.call('terrain.review.detail',{revision,row:rows.items[0].rowIndex});
                   if(!first.fields.length)return;
                   const basket=await call('basket',{revision,allStatuses:true});
                   if(basket.total!==60)return;
                   const plan=await call('projection',{revision,order:'alphabetical'});
                   if(plan.total!==4)return;
                   const calc=await call('calculate',{revision,draftVersion});
                   const delayed=await call('delay',{revision,draftVersion,stopId:calc.items[0].stopId,delay:5});
                   if(!delayed.items.some(v=>v.shifted))return;
                   if((await call('state')).draftVersion!==draftVersion)return;
                   const prepare=async(op,v={})=>{
                     const result=await api.call(op,v);
                     return result.cancelled===true&&result.preparedBytes>100&&result.path===undefined;
                   };
                   if(!(await prepare('terrain.tours.projectionExport',{revision})))return;
                   if(!(await call('departure',{draftVersion,revision})).missing)return;
                   for(const format of ['ics','html']){
                     if(!(await prepare('calendar.export',{scope:'all',format})))return;
                     if(!(await prepare('terrain.tours.export',{format,revision,draftVersion})))return;
                   }
                   if(!(await call('departure',{draftVersion,revision})).missing)return;
                   let version=ref.draftVersion;
                   const reference=async(op,options={})=>{
                     const result=await api.call('terrain.reference.'+op,{revision,draftVersion:version,...options});
                     version=result.draftVersion??version;
                     return result;
                   };
                   const firstSite=(await reference('list',{kind:'site',limit:1})).items[0].id;
                   const entry={id:'a523ef1a0e4149f3921f6864ff461219',siteId:firstSite,name:'Bâtiment de formation',aliases:[]};
                   if((await reference('upsert',{kind:'building',entry})).buildings!==1)return;
                   if((await reference('delete',{kind:'building',id:entry.id})).buildings!==0)return;
                   const promoted=await reference('promote',{cityId:plan.items[0].cityId,term:'Connexion'});
                   if(!promoted.dirty)return;
                   await reference('configure',{enabled:true,locationColumn:'Lieu',titleColumn:'Titre',sourcePriority:['manual','title','site','location']});
                   const preview=await reference('preview');
                   if(!preview.changedRows)return;
                   const page=await reference('previewPage',{token:preview.token,offset:0,limit:1});
                   if(page.items.length!==1)return;
                   if((await reference('reset')).dirty)return;
                   await reference('promote',{cityId:plan.items[0].cityId,term:'Nom de démonstration isolée'});
                   const commit=await reference('preview');
                   if(commit.changedRows!==0)return;
                   let published;
                   const unsubscribe=api.on('session.changed',session=>{published=session.revision;});
                   let updated;
                   try {updated=await reference('apply',{token:commit.token,confirmed:true});}
                   finally {unsubscribe();}
                   if(updated.dirty||updated.revision!==revision+1||published!==updated.revision)return;
                   const refreshed=await api.call('maps.workspace.get',{ticketSearch:{revision:published,selectedRows:[3]}});
                   if(!refreshed.token||refreshed.revision!==published||refreshed.sourceRows!==60)return;
                   document.querySelector('dialog[data-workspace-panel=planning] .modal-heading button').click();
                })()"#);
            }
            120=>{
                if web.probe("!document.querySelector('dialog[open]')&&!!document.querySelector('.terrain-map-page[data-ready=true]')")!=Some(json!(true)){return Ok(())}
                writeln!(f,"original projection CSV, calendar and tour ICS HTML prepared, cancelled without briefing marker ok")?;
                writeln!(f,"original building created and removed, reference preview reset and safe application ok")?;
                writeln!(f,"original applied reference session updated and ticket map reloaded ok")?;
                writeln!(f,"original review 60 tickets four sites stale save and dirty replacement denied delay unchanged ok")?;
                web.probe("document.querySelector('.nav-item[data-page=pilot]').click()");
            }
            121 => {
                if web.probe("!!document.querySelector('.pilot-workspace[data-ready=true] .pilot-block')&&document.documentElement.scrollWidth<=innerWidth+2")!=Some(json!(true)){return Ok(())}
                web.capture("pilotage-tickets.png")?;
                writeln!(f,"original pilot workspace visible with sections ok")?;
                web.probe(include_str!("../../../../../tests/WindowsPortalReport/exercice.js"));
            }
            122 => {
                let step=web.probe("document.body.dataset.exerciseStep");
                if step!=Some(json!("ok")){
                    if step.as_ref().and_then(Value::as_str).is_some_and(|s|s.contains(" failed ")){
                       writeln!(f,"exercise failure {step:?}")?;
                       let _=web.capture("interface-error.png");
                       return Err("Échec du contrôle métier.".into())
                    }
                    return Ok(())
                }
                writeln!(f,"original assistant source opens same solution, manual dismissal, chat scope and confidential exam ok")?;
                writeln!(f,"original queue ticket list links relation document handover recurrence and 59 comparisons ok")?;
                writeln!(f,"original protected snapshots compare ticket history analysis and population edits ok")?;
                writeln!(f,"original field partial kit catalogue versions and safe printed report ok")?;
                writeln!(f,"original queries grouped page and explanation pilot group drilldown 60 rows statuses deck undo redo append and reset ok")?;
                web.probe("document.querySelector('.nav-item[data-page=records]').click()");
            }
            123 => {
                if web.probe("!!document.querySelector('.tickets-record-grid tbody tr')")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('.tickets-source-list button')].find(b=>b.textContent.trim()==='Outils du tableau').click()");
            }
            124 => {
                if web.probe("!!document.querySelector('.tickets-tools-menu')")!=Some(json!(true)){return Ok(())}
                web.probe("[...document.querySelectorAll('.tickets-tools-menu button')].find(b=>b.textContent.trim()==='Vues mémorisées').click()");
            }
            125 => {
                if web.probe("(()=>{const d=document.querySelector('dialog[open]');return !!d&&d.innerText.includes('Tickets résolus')&&getComputedStyle(d).opacity==='1'&&!d.getAnimations({subtree:true}).some(a=>a.playState==='running'&&Number.isFinite(a.effect?.getTiming().iterations))})()")!=Some(json!(true)){return Ok(())}
                web.capture("vues-memorisees.png")?;
                web.probe("[...document.querySelectorAll('dialog[open] tbody button')].find(b=>b.textContent.trim()==='Ouvrir').click()");
            }
            126 => {
                if web.probe("!document.querySelector('dialog[open]')&&document.querySelector('.tickets-record-grid')?.dataset.total==='10'&&document.querySelector('.tickets-record-grid tbody')?.innerText.includes('Résolu')")!=Some(json!(true)){return Ok(())}
                writeln!(f,"original named view restored with 10 resolved tickets ok")?;
                web.capture("vue-resolus.png")?;
                web.probe(include_str!("check-thresholds.js"));
            }
            127 => {
                match web.probe("document.body.dataset.thresholdTest").as_ref().and_then(Value::as_str) {
                    Some("ok") => (),
                    Some("error") => return Err("Échec des seuils de la sélection.".into()),
                    _ => return Ok(()),
                }
                writeln!(f, "original threshold editor saved 100 percent, recalculated and removed selection ok")?;
                web.probe("document.querySelector('.local-test-banner button').click()");
            }
            128 => {
                if host.demo.is_some()||web.probe("!!document.querySelector('.home-workspace')&&document.querySelector('.local-test-banner').hidden&&!document.body.innerText.includes('cas fictif')")!=Some(json!(true)){return Ok(())}
                writeln!(f, "original exercise exit restored empty source ok")?;
                web.probe(r#"void(async()=>{
                    const {api}=await import(location.origin+'/js/bridge.js');
                    const file=await api.call('relais.files.load',{source:'text',text:'Nom;Groupe\r\nFictif;Nord'});
                    const plan=await api.call('relais.files.preview',{id:file.id,columns:[0],scrub:false,format:'csv'});
                    const saved=await api.call('relais.files.save',{token:plan.token,confirmed:true});
                    const cleared=await api.call('relais.files.clear',{id:file.id});
                    document.body.dataset.localCopy=(file.rows===1 && file.headers.length===2 && plan.preview[0][0]==='' && plan.preview[0][1]==='Nord' && saved.cancelled && !saved.saved && cleared.cleared)?'ok':'invalid';
                })().catch(()=>{document.body.dataset.localCopy='error'})"#);
            }
            129=>{
                match web.probe("document.body.dataset.localCopy").as_ref().and_then(Value::as_str){
                    Some("ok")=>{},
                    Some("invalid"|"error")=>return Err("Échec du masquage de la copie locale.".into()),
                    _=>return Ok(())
                }
                writeln!(f, "original file preview masked one column and cancelled without writing ok")?;
                let path=std::env::temp_dir().join(format!("glpi-source-{}.csv",team::guid()?));
                let mut file=std::fs::OpenOptions::new().create_new(true).write(true).open(&path)?;
                self.csv=Some(CheckCsv(path.clone()));
                file.write_all("Statut;Priorité;Titre;ID\r\nNouveau;Haute;Panne;18\r\nClos;Haute;Clôture;19\r\nEn attente;;Rappel;20".as_bytes())?;
                drop(file);
                host.check_csv(path,false)?;
                web.probe(include_str!("check-source.js"));
            }
            130=>{
                match web.probe("document.body.dataset.localSourceTest").as_ref().and_then(Value::as_str){
                    Some("ok") if host.records_cache.file.is_none()=>(),
                    Some(stage)=>{writeln!(f,"source failure {stage}")?;return Err("Échec du relevé local.".into())},
                    None=>return Ok(())
                }
                writeln!(f,"original CSV import reordered columns filtered grid active rows, mapped quality, personal identity, persisted query reopened and removed, packs and hierarchy, linked query widget and undo, saved slides, diagnostic scope and business profile, live ticket agenda, resources and reminders, indicator catalogue, calendar files, participation details, slot proposals and matrices, appointment edits, repeated identity and ticket chronology, technician workload, coverage and team CSV, local dispatch and priorities, private day and ticket list, file-only detail refusals, personal scope and intelligence guard, live map ticket selection and private field sheet, isolated component controls and OCR selection guards, CSV and XLSX projection, source restoration and board undo without data ok")?;
                web.probe(include_str!("check-selections.js"));
            }
            131=>{
                match web.probe("document.body.dataset.localSelectionTest").as_ref().and_then(Value::as_str){
                    Some("saved")=>(),
                    Some(stage)=>{writeln!(f,"saved selection failure {stage}")?;return Err("Échec des sélections du tableau.".into())},
                    None=>return Ok(())
                }
                let mut reloaded=preferences::defaults();
                let _profile=pilot::Pilot::load(&mut reloaded,true,host.profile.active())?;
                let read=demo::tableaux::saved::read(&json!({"businessView":"groups"}),&reloaded)?;
                if read["selection"]["focusKeys"]!=json!(["group:B","group:A"]){return Err("Relecture des sélections impossible.".into())}
                let path=self.csv.as_ref().ok_or("Fichier de test manquant.")?.0.clone();
                host.check_csv(path,true)?;
                web.probe(include_str!("check-test-file.js"));
            }
            132=>{
                match web.probe("document.body.dataset.localTrialTest").as_ref().and_then(Value::as_str){
                    Some("ok") if host.records_cache.file.is_none()=>(),
                    Some(stage)=>{writeln!(f,"test file failure {stage}")?;return Err("Échec de l’isolation des sélections.".into())},
                    None=>return Ok(())
                }
                let mut reloaded=preferences::defaults();
                let _profile=pilot::Pilot::load(&mut reloaded,true,host.profile.active())?;
                let read=demo::tableaux::saved::read(&json!({"businessView":"groups"}),&reloaded)?;
                if read["selection"]["focusKeys"]!=json!(["group:B","group:A"]){return Err("Profil du test non isolé.".into())}
                let csv=self.csv.take().ok_or("Fichier de test manquant.")?;
                let path=csv.0.clone();
                drop(csv);
                if path.try_exists()?{return Err("Le fichier de test est toujours présent.".into())}
                writeln!(f,"original saved selection encrypted reload order preserved test file isolated ok")?;
                web.probe(include_str!("check-offline.js"));
            }
            133=>{
                match web.probe("document.body.dataset.localOfflineTest").as_ref().and_then(Value::as_str){
                    Some("ok")=>(),
                    Some(stage)=>{writeln!(f,"offline failure {stage}")?;return Err("Échec du relevé conservé.".into())},
                    None=>return Ok(())
                }
                writeln!(f,"original offline cache restored without input file, mapping and private views reopened, view removed, clear kept rows and basket ok")?;
                host.close(web)?;
            }
            _ => return Ok(()),
        }
        self.phase += 1;
        self.last = Instant::now();
        Ok(())
    }
}

pub(super) fn tabs_enabled() -> bool {
    std::env::args_os()
        .nth(1)
        .is_some_and(|s| s == "--check-tabs")
}
