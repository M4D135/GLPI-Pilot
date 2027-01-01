//! Adapt the embedded ticket list, command palette and density styles. Never serve
//! these additions to a remote page or overwrite the shared 6.4 bundle.
#[path = "comfort/icons.rs"]
mod glyphs;
use std::sync::OnceLock;

const MENU: &str = "action('Choisir les colonnes',";
const DRAW: &str = "positionFrozen();highlight(activeRow);";
const JS: &str = include_str!("comfort/compact.js");
const CSS: &str = concat!(
    include_str!("comfort/compact.css"),
    include_str!("comfort/desktop.css"),
    include_str!("comfort/trio.css"),
    include_str!("comfort/surfaces.css")
);
const PALETTE: &str = "js/command-palette.js";
const DESK: &str = include_str!("comfort/desk.js");
const COMMANDS: &str = "rank(commands.actions || [], query, 6)";
const AUGMENT: &str = "rank([...deskActions(api,getState,getPageSignal,navigate), ...(commands.actions || [])], query, 6)";
const LIST: &str = "js/pages/records.js";
const STYLE: &str = "css/tickets.css";

const CACHE: &str = "js/pages/ticket-cache-ui.js";
const TICKET: &str = "js/pages/workplace-tickets.js";
const AGE: &str = include_str!("comfort/age.js");

/// Apply a presentation extension only when every anchor matches the
/// pinned asset. The tests below reverse each edit and compare every byte.
type Change = (&'static str, &'static str, usize);
struct Extension {
    changes: &'static [Change],
    addition: &'static str,
    bytes: OnceLock<Vec<u8>>,
}
impl Extension {
    const fn new(changes: &'static [Change], addition: &'static str) -> Self {
        Self {
            changes,
            addition,
            bytes: OnceLock::new(),
        }
    }
    fn render(&self, original: &[u8]) -> Vec<u8> {
        let Ok(raw) = std::str::from_utf8(original) else {
            return original.to_vec();
        };
        let mut text = raw.to_owned();
        for &(from, to, count) in self.changes {
            let from = anchor(raw, from);
            if text.matches(from.as_ref()).count() != count {
                return original.to_vec();
            }
            text = text.replace(from.as_ref(), to);
        }
        text.push_str(self.addition);
        text.into_bytes()
    }
}
// Rust literals use LF even in Windows builds. Match multiline anchors
// against the checkout without rewriting any unrelated bytes of the asset.
fn anchor<'a>(raw: &str, from: &'a str) -> std::borrow::Cow<'a, str> {
    if from.contains('\n') && raw.contains("\r\n") {
        from.replace('\n', "\r\n").into()
    } else {
        from.into()
    }
}

fn extension(key: &str) -> Option<&'static Extension> {
    static ICONS: Extension = Extension::new(
        &[
            (
                "'stroke-width':'1.7'",
                "'stroke-width':name==='funnel'?'2':'1.75','data-glyph':name",
                1,
            ),
            (
                "const active=document.activeElement;const remembered=active&&active!==document.body&&active!==document.documentElement?active:lastPointerTrigger;",
                "const owner=document.pilotDialogOwner?.()||document;const active=owner.activeElement;const remembered=active&&active!==owner.body&&active!==owner.documentElement?active:owner===document?lastPointerTrigger:null;",
                1,
            ),
            (
                "document.body.append(node);dialogCount++;node.showModal();",
                "owner.body.append(node);dialogCount++;node.showModal();",
                1,
            ),
        ],
        glyphs::DESKTOP,
    );
    static TOOLS: Extension = Extension::new(&[(COMMANDS, AUGMENT, 1)], DESK);
    static SHEET: Extension = Extension::new(&[], CSS);
    static SHORTCUTS: Extension = Extension::new(
        &[(
            "const delta=direction(event);",
            "if(event.target?.closest?.('.gp-tabs,.gp-caption,.gp-divider,.gp-popup,.gp-side-handle'))return;const delta=direction(event);",
            1,
        )],
        "",
    );
    static RECORDS: Extension = Extension::new(
        &[
            (
                "editFilters(ctx,data,view,load),{icon:'search'}",
                "editFilters(ctx,data,view,load),{icon:'funnel'}",
                1,
            ),
            (
                r###"return column.sourceIndex===f.id?el('div',{class:'tickets-cache-cell'}"###,
                r###"if(state.tabbedDesk&&column.sourceIndex===f.status){
     const label=cell(row,f.status)||'Statut non renseigné';
     cellButton.replaceChildren(badge(label,/résolu|resolu|clos|fermé|ferme/i.test(label)?'success':/attente/i.test(label)?'warning':'info'));
   }
   return column.sourceIndex===f.id?el('div',{class:'tickets-cache-cell'}"###,
                1,
            ),
            (
                r###"onClick:()=>inspect(row,column.sourceIndex)"###,
                r###"onClick:event=>state.tabbedDesk && column.sourceIndex===f.id?openTicket(row,event.currentTarget.dataset.focusKey):inspect(row,column.sourceIndex)"###,
                1,
            ),
            (
                "basketOnly:false,mode:'compact',...shared,",
                "basketOnly:false,mode:state.tabbedDesk?'columns':'compact',...shared,",
                1,
            ),
            (
                "const grid=el('div',{class:'tickets-record-grid'}),",
                r#"let rangeAnchor=null;
 const grid=el('div',{class:'tickets-record-grid'}),"#,
                1,
            ),
            (
                "grid.replaceChildren(element);element.scrollTop=view.scrollTop||0;",
                r#"if(state.tabbedDesk){
   element.addEventListener('contextmenu',e=>{
     const tr=e.target.closest('tbody tr');if(!tr)return;
     const row=data.rows[tr.sectionRowIndex];if(!row||e.target.closest('input'))return;
     e.preventDefault();
     const entry=e.target.closest('.cell-button');
     const modal=dialog('Ligne '+(row.index+1),toolbar(
       button('Ouvrir le ticket',()=>{modal.close();return openTicket(row,tr.dataset.focusKey)},{icon:'ticket',disabled:!!state.session.fileSource}),
       button('Voir toutes les valeurs',()=>{modal.close();inspectRow(row)},{icon:'table'}),
       button(view.selected.has(row.index)?'Retirer de la sélection':'Sélectionner',()=>{modal.close();tr.querySelector('input[type=checkbox]')?.click()},{icon:'check'}),
       entry?button('Consulter la cellule',()=>{modal.close();const idx=Number(entry.dataset.focusKey.split('-').at(-1));return inspect(row,idx)},{icon:'search'}):null))
   });
   element.addEventListener('click',e=>{
     const tr=e.target.closest('tbody tr');if(!tr)return;
     const at=tr.sectionRowIndex, row=data.rows[at];if(!row)return;
     const from=rangeAnchor?.rows===data.rows?data.rows.findIndex(r=>r.index===rangeAnchor.index):-1;
     rangeAnchor={rows:data.rows,index:row.index};
     if(!e.ctrlKey&&!e.metaKey&&!e.shiftKey)return;
     if(!e.target.closest('td')||e.target.closest('a,button:not(.cell-button)'))return;
     e.stopImmediatePropagation();e.preventDefault();
     if(e.shiftKey&&from>=0){
       for(const entry of data.rows.slice(Math.min(at,from),Math.max(at,from)+1))view.selected.add(entry.index);
     }else if(view.selected.has(row.index))view.selected.delete(row.index);else view.selected.add(row.index);
     paint()
   },true)
  }
  grid.replaceChildren(element);element.scrollTop=view.scrollTop||0;"#,
                1,
            ),
            (
                "summary.dataset.selectedCount=String(view.selected.size);",
                r#"summary.dataset.selectedCount=String(view.selected.size);
  if(state.tabbedDesk){
    summary.readSelection=()=>{
      if(revision!==state.session.revision||!summary.isConnected||!view.selected.size||view.selected.size>10)return null;
      const ids=[...view.selected].map(i=>Number(view.numbers.get(i)));
      return ids.every(n=>Number.isSafeInteger(n)&&n>0)&&new Set(ids).size===ids.length?ids:null
    };
    window.dispatchEvent(new CustomEvent('pilot:table-count',{detail:{count:view.selected.size,total:data.total,revision}}));
  }"#,
                1,
            ),
            (
                MENU,
                "denseMenuAction(action,grid,paint),pendingRepliesAction(action,ctx,revision),action('Choisir les colonnes',",
                1,
            ),
            (
                DRAW,
                "positionFrozen();highlight(activeRow);compactRows(grid);watchDraftMarks(ctx,grid,revision);",
                1,
            ),
            (
                "ticketCacheIndicator(row.cache)",
                "ticketCacheIndicator(row.cache,state.session)",
                4,
            ),
            (
                r##"const savedStates=new Map();"##,
                r##"const savedStates=new Map(),recordBookmarks=new WeakMap();"##,
                1,
            ),
            (
                r##" // Rows move at every collection; numbers and column names do not. Carry the search, the sort and the
 // selection over to the new rows, and say when a choice could not follow.
 async function followCollection(){
  const next=state.session.revision,chosen=[...view.selected].map(index=>view.numbers.get(index)).filter(Boolean),active=activeNumber;
  const probe=await api.call('records.list',{limit:1,revision:next,numbers:[...new Set([...chosen,...(active?[active]:[])])]},{signal});
  const headers=view.headers||probe.headers,follow=rule=>({...rule,column:probe.headers.indexOf(headers[rule.column])});
  view.transform={filters:view.transform.filters.map(follow).filter(rule=>rule.column>=0),sorts:view.transform.sorts.map(follow).filter(rule=>rule.column>=0)};
  const found=probe.numberRows||{},lost=[...view.selected].length-chosen.filter(number=>found[number]!=null).length;
  view.selected=new Set(chosen.map(number=>found[number]).filter(index=>index!=null));view.numbers=new Map(chosen.filter(number=>found[number]!=null).map(number=>[found[number],number]));view.headers=probe.headers;
  activeRow=active?found[active]??null:null;lastCell=null;columnDrafts.clear();
  if(indices){indices=null;view.locationScope=null;notify('La liste a été actualisée. Elle montre de nouveau tous les tickets.','info');}
  else if(lost)notify(`${formatNumber(lost)} ticket(s) sélectionné(s) ne sont plus dans la liste.`,'warning');
  revision=view.revision=next;committedArgs=null;
 }
"##,
                include_str!("comfort/return.js"),
                1,
            ),
            (
                r##" async function read(){if(state.session.revision!==(view.revision??revision)||state.session.revision!==revision)await followCollection();readController?.abort();readController=new AbortController();const args=structuredClone(scopeArgs()),generation=++serial,next=await api.call('records.list',args,{signal:AbortSignal.any([signal,readController.signal])});if(signal.aborted||generation!==serial)return;"##,
                r##" async function read(){const loadedPage=await fetchRecordPage();if(!loadedPage)return;const {args,next}=loadedPage;"##,
                1,
            ),
            (
                r##"view.numbers.set(row.index,ticketNumber(cell(row,fields().id)))"##,
                r##"view.numbers.set(row.index,row.returnNumber||'')"##,
                1,
            ),
            (
                r##"const openTicket=(row,focusKey)=>{"##,
                r##"const openTicket=(row,focusKey)=>{if(data?.revision!==state.session.revision||!data.rows.includes(row)){notify('Le relevé a changé. Sélectionnez de nouveau le ticket.','warning');return;}keepTicket(row.index);"##,
                1,
            ),
            (
                r##"async function inspect(row,column){lastCell={row:row.index,column};"##,
                r##"async function inspect(row,column){rememberCell(row.index,column);"##,
                1,
            ),
            (
                r##"onFocus:()=>lastCell={row:row.index,column:column.sourceIndex}"##,
                r##"onFocus:()=>rememberCell(row.index,column.sourceIndex)"##,
                1,
            ),
            (
                r##"if(focusKey){const target=[...element.querySelectorAll"##,
                r##"if(relocated===undefined&&focusKey){const target=[...element.querySelectorAll"##,
                1,
            ),
            (
                r##"grid.dataset.total=String(data.total);"##,
                r##"if(relocated&&!suspended)requestAnimationFrame(showReturned);grid.dataset.total=String(data.total);"##,
                1,
            ),
            (
                "revision=view.revision=result.revision;state.session.revision=revision;",
                "revision=view.revision=result.revision;state.session.revision=revision;bookmark.revision=revision;",
                1,
            ),
            (
                r##"try{await flushQuery();await locationTools.open({revision,rows,"##,
                r##"try{const displayed=data.revision;await flushQuery();if(displayed!==data.revision||displayed!==revision||revision!==state.session.revision)throw new Error('Le relevé a changé. Sélectionnez de nouveau les lignes à corriger.');await locationTools.open({revision,rows,"##,
                1,
            ),
            (
                r##"cleanup.currentRow=()=>activeRow;"##,
                r##"cleanup.currentRow=()=>activeRow;cleanup.wasRelocated=()=>relocated!==undefined;cleanup.returnedFocus=prior=>{const key=returnedKey(prior);relocated=undefined;return key;};"##,
                1,
            ),
            (
                r##"cleanup.highlight=highlight;"##,
                r##"cleanup.highlight=(index,number)=>{keepTicket(index);highlight(index,number);};"##,
                1,
            ),
            (
                r##"applyColumnDrafts();await load();if(pendingPaint)"##,
                r##"applyColumnDrafts();await load();if(revision!==state.session.revision)throw new DOMException('Relevé remplacé.','AbortError');if(pendingPaint)"##,
                1,
            ),
        ],
        JS,
    );
    static INDICATOR: Extension = Extension::new(
        &[
            (
                "export function ticketCacheIndicator(cache)",
                "function rawIndicator(cache)",
                1,
            ),
            (
                "export function ticketCacheDates(cache)",
                "function rawDates(cache)",
                1,
            ),
        ],
        AGE,
    );
    static CHANGES: Extension = Extension::new(
        &[
            (
                "snapshotId: analysisSource.value, count:",
                "snapshotId: analysisSource.value, replay: true, count:",
                1,
            ),
            (
                "await loadAnalysis(0); switchTab('analysis');",
                "const playback = observedTimeline(report.replay); if(playback) analysisSummary.append(playback); await loadAnalysis(0); switchTab('analysis');",
                1,
            ),
            (
                "currentComparison = await call(ctx, 'history.compare', { beforeId: before.value, afterId: after.value });",
                r#"const request = ++compareVersion;
    currentComparison = null; changeBody.replaceChildren(); compareSummary.replaceChildren();
    const pair = await call(ctx, 'history.compare', { beforeId: before.value, afterId: after.value, assess: true });
    if (ctx.signal?.aborted || request !== compareVersion) return;
    if (!verifiedPair(pair)) {
      compareSummary.replaceChildren(badge('Évolution inconnue','warning'),
        caption(pair.reason || 'Relevés à relire. La comparaison ne permet pas de conclure.','warning'),
        ...(pair.columnChanges || []).map(change => caption(change,'warning')));
      switchTab('compare'); return;
    }
    currentComparison = pair;"#,
                1,
            ),
            (
                "const compareSummary = el('div');",
                "let compareVersion = 0; const compareSummary = el('div');",
                1,
            ),
            (
                "const result = await call(ctx, 'history.changes',",
                "const request = compareVersion; const result = await call(ctx, 'history.changes',",
                1,
            ),
            (
                "const selectedKind = kind.value;",
                "if (request !== compareVersion || ctx.signal?.aborted) return; const selectedKind = kind.value;",
                1,
            ),
            (
                "await loadChanges(0); switchTab('compare');",
                "compareSummary.append(command(ctx,'Évolutions par ticket',()=>inspectObservedTickets(ctx,()=>currentComparison,openArchive))); await loadChanges(0); switchTab('compare');",
                1,
            ),
        ],
        include_str!("comfort/changes.js"),
    );
    // Existing 6.4 controls keep their page ids and shortcuts. Route both
    // entry points to the same native command, preserving the current page.
    static START: Extension = Extension::new(&[("GLPI-AIPilot", "GLPI Pilot", 3)], "");
    static REQUEST: Extension = Extension::new(&[("GLPI-AIPilot", "GLPI Pilot", 2)], "");
    static PILOT: Extension = Extension::new(&[("GLPI-AIPilot", "GLPI Pilot", 1)], "");
    static EXTERNAL: Extension = Extension::new(
        &[
            (
                r###"'aria-label':'Assistant','aria-describedby':'assistant-activity'"###,
                r###"'aria-label':state.externalAssistant?'Ouvrir Relais':'Assistant','aria-describedby':'assistant-activity'"###,
                1,
            ),
            ("GLPI-AIPilot", "GLPI Pilot", 7),
            (
                "icon(page.icon||'layers')",
                "icon(state.tabbedDesk&&page.id==='records'?'ticket':(page.icon||'layers'))",
                1,
            ),
            (
                "const items=navigationModel(pages,state.settings.interface||{});",
                "const items=navigationModel(pages,state.settings.interface||{}).filter(p=>!state.externalAssistant||!['assistant','relais'].includes(p.id));",
                1,
            ),
            (
                "buildNavigation();sessionChanged();syncThemeSwitch();",
                "if(state.tabbedDesk)pilotDesk=mountPilotDesk();buildNavigation();sessionChanged();syncThemeSwitch();",
                1,
            ),
            (
                "content.setAttribute('aria-busy','true');",
                "if(pilotDesk?.floating.resume(id))return;content.setAttribute('aria-busy','true');",
                1,
            ),
            (
                "const open=modalEditor||dirtyEditor||calendarEditor",
                "const open=modalEditor||dirtyEditor||calendarEditor||pilotDesk?.floating.unsaved()",
                1,
            ),
            (
                "const unsaved=!['records','interventions'].includes(current)",
                "const unsaved=pilotDesk?.floating.unsaved()||!['records','interventions'].includes(current)",
                1,
            ),
            (
                "async function refreshCurrentPage(expectedSignal=null){",
                "async function refreshCurrentPage(expectedSignal=null){if(expectedSignal&&!changingContext&&expectedSignal!==controller?.signal)return pilotDesk?.floating.refresh(expectedSignal);",
                1,
            ),
            (
                "async function flushCurrentPage(){",
                "async function flushCurrentPage(single=false){if(!single)await pilotDesk?.floating.flushAll();",
                1,
            ),
            (
                "if(request!==navRequest)return;\n try{await flushCurrentPage();",
                "if(request!==navRequest)return;\n pilotDesk?.snapshot();try{if(pilotDesk)await pilotDesk.floating.leave(id,nextParams,options);else await flushCurrentPage();",
                1,
            ),
            (
                "rendering=null;content.removeAttribute('aria-busy');",
                "rendering=null;content.removeAttribute('aria-busy');pilotDesk?.visit();",
                1,
            ),
            (
                "profileReloading=true;clearRelaisContext();",
                "profileReloading=true;pilotDesk?.clear(true);clearRelaisContext();",
                1,
            ),
            (
                "changingContext=true;syncNavigation();",
                "pilotDesk?.clear();changingContext=true;syncNavigation();",
                1,
            ),
            (
                "const target=navigationTarget(id,nextParams);id=target.id;nextParams=target.params;",
                r#"const target=navigationTarget(id,nextParams);id=target.id;nextParams=target.params;
 if(!changingContext&&!profileReloading&&!options.preserveScroll&&!Object.keys(nextParams).length&&pilotDesk?.floating.focus(id))return;
 if(state.externalAssistant && (id==='assistant'||id==='relais')){
   if(changingContext||externalOpening)return;
   externalOpening=true;
   try{
     const ticket=nextParams?.ticket?.id,selection=nextParams?.useSelection===true?pilotDesk?.selection():null;
     if(nextParams?.useSelection===true&&!selection)throw new Error('Choisissez de 1 à 10 tickets identifiables dans la grille actuelle.');
     const answer=await sessionApi.call('pilot.assistant.open',{revision:state.session.revision,
       ...(selection?{selection}:ticket==null?{}:{ticket:Number(ticket)})});
     if(answer?.opened)notify('Relais Assistant ouvert dans sa propre fenêtre.');
   }catch(error){notify(error.message,'danger');}
   finally{externalOpening=false;}
   return;
 }"#,
                1,
            ),
            (
                "const state={settings:null,session:{loaded:false},version:'',capabilities:[]};",
                "let pilotDesk,externalOpening=false;const state={settings:null,session:{loaded:false},version:'',capabilities:[]};",
                1,
            ),
            (
                "document.body.append(logPanel);",
                r#"if(state.externalAssistant){
  const panel=logPanel, input=el('input',{type:'text',maxLength:128,autocomplete:'off',spellcheck:false,'aria-label':'Commande GLPI',placeholder:'help · inventory count · ticket show 42'});
  const result=el('output',{'aria-live':'polite'});
  const run=async()=>{
    if(input.disabled||!input.value.trim())return;
    const revision=state.session.revision,line=input.value.trim();
    input.disabled=true;input.value='';result.textContent='';
    try{
      const selection=/^tickets[ .]search /.test(line)?pilotDesk?.selection():null;
      const data=await sessionApi.call('pilot.console.run',{revision,line,...(selection?{selection}:{})});
      if(panel.isConnected&&revision===state.session.revision&&!changingContext)result.textContent=typeof data==='string'?data:JSON.stringify(data);
    }catch(error){if(panel.isConnected)result.textContent=error.message;}
    finally{input.disabled=false;if(panel.isConnected)input.focus();}
  };
  input.addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();void run();}});
  panel.append(el('div',{class:'card-heading'},input,button('Exécuter',run,{icon:'play'})),result);
 }document.body.append(logPanel);"#,
                1,
            ),
            (
                " state.session=session;",
                " if(state.externalAssistant&&logOpen)openLog(); if(pilotDesk&&state.session!==session){pilotDesk.clear(state.session.revision!==session.revision);queueMicrotask(()=>pilotDesk.visit());} state.session=session;",
                1,
            ),
            (
                "await show('assistant');",
                r#"if(state.externalAssistant)host.replaceChildren(empty('Accès à Relais suspendu','Une identité GLPI vérifiée est requise pour le profil demandeur. Aucun contexte partagé.'));else await show('assistant');"#,
                1,
            ),
            (
                "'data-hint':'Ouvrir l’assistant',onClick:",
                "'data-hint':state.externalAssistant?'Ouvrir Relais Assistant':'Ouvrir l’assistant',onClick:",
                1,
            ),
            (
                "class:'assistant-trigger-name',text:'Assistant'",
                "class:'assistant-trigger-name',text:state.externalAssistant?'Ouvrir Relais':'Assistant'",
                1,
            ),
        ],
        concat!(
            include_str!("comfort/desktop.js"),
            include_str!("comfort/window.js"),
            include_str!("comfort/editors.js")
        ),
    );
    static RESUME: Extension = Extension::new(
        &[
            (
                "const runId = collectionView().resumeId;",
                r#"const runId = collectionView().resumeId;
        const identity = resumeIdentity(ctx), stamp = generation;
        const currentResume = () => !disposed && stamp === generation && identity === resumeIdentity(ctx)
          && !collectionView().running && collectionView().resumeId === runId;
        if (!runId || !identity) throw new Error('La reprise exige un relevé GLPI actif et un profil autorisé.');"#,
                1,
            ),
            (
                "if (disposed || collectionView().resumeId !== runId) return;",
                "if (!currentResume()) return;",
                1,
            ),
            (
                "(model?.inventory?.contextMatches === false ? ' Le contexte du relevé a changé.' : '')",
                "resumeListNotice(check, model)",
                1,
            ),
            (
                "'Reprendre') || disposed || collectionView().resumeId !== runId) return;",
                "'Reprendre') || !currentResume()) return;",
                1,
            ),
        ],
        include_str!("comfort/resume.js"),
    );
    static HOME: Extension = Extension::new(
        &[(
            "root.append(identityChoice);",
            "root.append(identityChoice);draftShelf(ctx);",
            1,
        )],
        "\nimport {draftShelf} from '../command-palette.js';\n",
    );
    static PATH: Extension = Extension::new(
        &[
            (
                "importLocalTestFile(ctx), { icon: 'folder' }",
                "importLocalTestFile(ctx), { icon: 'upload' }",
                1,
            ),
            (
                "prepareCurrentTicket,{icon:'layers',attributes:{'data-field-context':'ticket'}}));",
                "prepareCurrentTicket,{icon:'tools',attributes:{'data-field-context':'ticket'}}));panes?.nameButtons(path);",
                1,
            ),
            (
                r###"button('Assistant', () => ctx.navigate('assistant')"###,
                r###"button(ctx.state.externalAssistant?'Ouvrir Relais':'Assistant', () => ctx.navigate('assistant')"###,
                1,
            ),
            (
                r###"currentTicket = ticket; listCleanup?.updateCache?.("###,
                r###"currentTicket = ticket; panes?.opened(ticketTitle(),true); listCleanup?.updateCache?.("###,
                1,
            ),
            (
                r###"detail.scrollTop = 0; scrollHost.scrollTop = 0; focusReader();"###,
                r###"detail.scrollTop = 0; scrollHost.scrollTop = 0; focusReader();
    panes?.opened(ticketTitle());"###,
                1,
            ),
            (
                r###"releaseNavigation();opener?.abort();"###,
                r###"panes?.dispose();releaseNavigation();opener?.abort();"###,
                1,
            ),
            (
                r###"function updateLayout() {"###,
                r###"const panes=ctx.state.tabbedDesk?ticketPanes(ctx,shell,list,detail,heading,updateLayout):null;
  function updateLayout() {"###,
                1,
            ),
            (
                r###"list.hidden = showingDetail; detail.hidden = !showingDetail; heading.hidden = showingDetail;"###,
                r###"const trio=!!panes?.layout(showingDetail);
    list.hidden = showingDetail&&!trio; detail.hidden = !showingDetail; heading.hidden = showingDetail&&!trio;"###,
                1,
            ),
            (
                "class: 'tickets-path-title', title: ticketTitle()",
                "class: 'tickets-path-title', dataset:{pilotId:String(currentTicket.personal.id)}, title: ticketTitle()",
                1,
            ),
            (
                r##"activeRow=activeRow??listCleanup?.currentRow?.()??null;"##,
                r##"activeRow=listCleanup?.wasRelocated?.()?listCleanup.currentRow():(activeRow??listCleanup?.currentRow?.()??null);"##,
                1,
            ),
            (
                r##"const target = lastFocus ?"##,
                r##"const moved=listCleanup?.wasRelocated?.(); if(moved)lastFocus=listCleanup.returnedFocus(lastFocus); const target = lastFocus ?"##,
                1,
            ),
            (
                r##"(target || list.querySelector('[aria-label="Recherche du relevé"]'))?.focus({ preventScroll: true });"##,
                r##"(target || list.querySelector('[aria-label="Recherche du relevé"]'))?.focus({ preventScroll: true }); if(moved&&target)target.scrollIntoView({block:'nearest',inline:'nearest'});"##,
                1,
            ),
        ],
        include_str!("comfort/trio.js"),
    );
    static DETAIL: Extension = Extension::new(
        &[
            (
                r###"class: 'tickets-source-facts'"###,
                r###"class: 'tickets-source-facts', 'aria-label':'Données du ticket'"###,
                1,
            ),
            (
                r###"journalHost.replaceChildren(content);"###,
                r###"{journalHost.replaceChildren(content);if(ctx.state.tabbedDesk)journalHost.dispatchEvent(new Event('pilot:events'));}"###,
                1,
            ),
            (
                r###"    paintReadStatus();
    mapController?.dispose?.();"###,
                r###"    if(ctx.state.tabbedDesk){
      const bottom=journalHost.parentElement,top=el('section',{class:'gp-case'});
      while(reader.firstChild!==bottom)top.append(reader.firstChild);
      reader.prepend(top);
      bottom.classList.add('gp-events');
      journalHost.classList.add('gp-history');
      const search=input('',{type:'search',placeholder:'Rechercher dans les événements affichés','aria-label':'Rechercher dans les événements affichés'});
      const total=el('span',{role:'status'}), tools=el('div',{class:'gp-event-tools'},search,total);
      const filter=()=>{
        const rows=journalHost.querySelectorAll('.tickets-journal-event'),term=search.value.toLocaleLowerCase('fr');
        let n=0;
        for(const row of rows){
          row.hidden=!row.textContent.toLocaleLowerCase('fr').includes(term);
          if(!row.hidden)n++
        }
        total.textContent=n+' sur '+rows.length;
        tools.hidden=!rows.length;
      };
      search.addEventListener('input',filter);
      journalHost.addEventListener('pilot:events',()=>{
        const title=journalHost.querySelector('.tickets-panel-section-title');
        if(title){title.after(tools);filter()}
      },{once:true});
    }
    paintReadStatus();
    mapController?.dispose?.();"###,
                1,
            ),
            (
                "ticketCacheIndicator(cacheFor(current))",
                "ticketCacheIndicator(cacheFor(current),ctx.state.session)",
                1,
            ),
            (
                "ticketCacheIndicator(cacheFor(ticket))",
                "ticketCacheIndicator(cacheFor(ticket),ctx.state.session)",
                1,
            ),
            (
                "ticketCacheDates(cacheFor(current))",
                "ticketCacheDates(cacheFor(current),ctx.state.session)",
                1,
            ),
            (
                "ticketCacheDates(cacheFor(ticket))",
                "ticketCacheDates(cacheFor(ticket),ctx.state.session)",
                1,
            ),
            (
                r###"  const persist = () => savePosition({ sectionKey: selected?.key"###,
                r###"  const guide=await pilotReadingGuide(ctx,ticket,()=>disposed);
  const resumed=ordered.find(s=>s.kind==='timeline'&&s.key===guide.section);
  let firstAnchor=!!resumed, anchored=false, readingRequest=0;
  if(resumed){selected=resumed;sectionList.value=selected.key;mode.value='0';page=0;selectedRow=-1;restoreFocus=false;}
  async function jump(row,readAt) {
    if(!guide.active())return;
    const before=selectedRow;
    selectedRow=row;restoreFocus=true;
    try{if(await load(readAt))await persist();}
    catch(error){selectedRow=before;restoreFocus=false;throw error;}
  }
  const persist = () => savePosition({ sectionKey: selected?.key"###,
                1,
            ),
            (
                "  async function load() {",
                r###"  async function load(expectedReadAt) {
    const requestId=++readingRequest;"###,
                1,
            ),
            (
                r###"ticketKey: key, sectionIndex: selected.index, page, focusRowIndex:"###,
                r###"ticketKey: key, sectionIndex: selected.index, publicGuide:true,...guide.filters(firstAnchor), page, focusRowIndex:"###,
                1,
            ),
            (
                r###"    restoreFocus = false; page = result.page;"###,
                r###"    if(!guide.active()||requestId!==readingRequest)return false;
    if(expectedReadAt!==undefined&&(expectedReadAt!==result.readAt||!result.rows.some(r=>r.index===selectedRow)))throw new Error('Cet échange a changé. Rechargez la fiche.');
    if(firstAnchor&&Number.isSafeInteger(result.guide?.anchor)){selectedRow=result.guide.anchor;anchored=true;}
    firstAnchor=false;
    restoreFocus = false; page = result.page;"###,
                1,
            ),
            (
                r###"        if (selectedRow === row.index) { item.tabIndex"###,
                r###"        if(result.guide)guide.decorate(item,row,result,()=>load());
        if (selectedRow === row.index) { item.tabIndex"###,
                1,
            ),
            (
                r###"      result.kind === 'timeline' && mode.value === '0' ? renderTimeline() : grid(),"###,
                r###"      result.kind === 'timeline' && mode.value === '0' ? guide.bar(result,jump,()=>load()) : null,
      result.kind === 'timeline' && mode.value === '0' ? renderTimeline() : grid(),"###,
                1,
            ),
            (
                r###"    list.querySelector('[data-reading-target]')?.focus();"###,
                r###"    list.querySelector('[data-reading-target]')?.focus();
    return true;"###,
                1,
            ),
            (
                r###"  await load(); list.scrollTop = position.scrollOffset || 0;"###,
                r###"  await load(); if(!anchored)list.scrollTop = position.scrollOffset || 0;"###,
                1,
            ),
        ],
        include_str!("comfort/guide.js"),
    );
    static ANSWERS: Extension = Extension::new(
        &[
            (
                r###"  const hub = ticketControlHub(ctx, ticket, kind =>"###,
                r###"  const writers=actionWriters(ctx,ticket,active,invalidate,()=>closing||busy||preparing||confirming,()=>previewDialog?.close());
  let scoped=null;
  const hub = ticketControlHub(ctx, ticket, kind =>"###,
                1,
            ),
            (
                r###"    invalidate(); selected = available().find(candidate => candidate.key === choice.value);"###,
                r###"    invalidate(); selected = available().find(candidate => candidate.key === choice.value);
    scoped=simulation?null:writers.forKind(selected?.kind||requestedKind);"###,
                1,
            ),
            (
                r###"...(written(requestedKind) ? [field('Texte à ajouter', text), saved] : [])"###,
                r###"...(scoped?[scoped.panel]:written(requestedKind)?[field('Texte à ajouter', text), saved]:[])"###,
                1,
            ),
            (
                r###"drawEditor(() => [field(selected.kind === 'status'"###,
                r###"drawEditor(() => [scoped?scoped.panel:field(selected.kind === 'status'"###,
                1,
            ),
            (
                r###"usesChoices(selected) ? null : saved, detail,"###,
                r###"usesChoices(selected) || scoped ? null : saved, detail,"###,
                1,
            ),
            (
                r###"    const value = usesChoices(selected) ? assignment.value : text.value, adapterKey = selected.key;"###,
                r###"    const writer=scoped, intent=writer?.input();
    const value = usesChoices(selected) ? assignment.value : (intent?.value??text.value), adapterKey = selected.key;"###,
                1,
            ),
            (
                r###"      const result = await call(ctx, 'workplace.actions.preview', { ticketKey, adapterKey, value });"###,
                r###"      if(writer) {
        await writer.flush();
        if(!active()||generation!==expectedGeneration||!intent.matches()||!await intent.review()||
           !active()||generation!==expectedGeneration||!intent.matches())return;
      }
      const result = await call(ctx, 'workplace.actions.preview', { ticketKey, adapterKey, value,
        ...(intent?{expectedVisibility:intent.expectedVisibility}:{}) });
      if(intent&&(!intent.matches()||result.verifiedVisibility!==intent.expectedVisibility||
          !Number.isFinite(Date.parse(result.verifiedReadAt))||Date.parse(result.verifiedReadAt)>=Date.parse(result.expiresAt))){
        await ctx.api.call('workplace.actions.invalidate',{});
        if(active())throw Error('Visibilité non confirmée. Relisez le formulaire. Aucun envoi.');
        return;
      }"###,
                1,
            ),
            (
                r###"      previewDialog = dialog(simulation ? 'Relire la modification simulée' : 'Relire l’action GLPI', content, ["###,
                r###"      if(intent){
        content.dataset.visibility=intent.expectedVisibility;
        content.prepend(el('h3',{text:intent.title+' · Visibilité confirmée par le formulaire'}),...intent.verified(result));
      }
      previewDialog = dialog(simulation ? 'Relire la modification simulée' : (intent?.title||'Relire l’action GLPI'), content, ["###,
                1,
            ),
            (
                r###"          if (previewToken !== result.token || Date.now() >= Date.parse(result.expiresAt))"###,
                r###"          if (intent&&!intent.matches()) { invalidate(); close(); throw Error('Saisie modifiée. Recommencez l’aperçu.'); }
          if (previewToken !== result.token || Date.now() >= Date.parse(result.expiresAt))"###,
                1,
            ),
            (
                r###"              if (receipt.state === 'verified' && !usesChoices(selected) && text.value === value) kept.accept('');"###,
                r###"              if (receipt.state === 'verified' && !usesChoices(selected)){
                if(intent)intent.received();
                else if(text.value===value)kept.accept('');
              }"###,
                1,
            ),
            (
                r###"    try { await kept.dispose(); } catch"###,
                r###"    try { await writers.flush(); await kept.dispose(); writers.dispose(); } catch"###,
                1,
            ),
            (
                r###"    text.focus({ preventScroll: true });"###,
                r###"    (scoped?.panel.querySelector('button')??text).focus({ preventScroll: true });"###,
                1,
            ),
            (
                "          await call(ctx, 'workplace.actions.review', { ticketKey, receiptId: receipt.id, confirmed: true }); state = await call(ctx, 'workplace.actions.get', { ticketKey }); if (active()) showReceipts();",
                r###"          if(!writers.current()||!evidence.isConnected||closing||busy||confirming)return;
          await call(ctx,'workplace.actions.review',{ticketKey,receiptId:receipt.id,confirmed:true});
          if(!writers.current()||!evidence.isConnected)return;
          const refreshed=await call(ctx,'workplace.actions.get',{ticketKey});
          if(writers.current()&&evidence.isConnected){state=refreshed;showReceipts();}"###,
                1,
            ),
            (
                r###"          invalidate(); evidence.replaceChildren();"###,
                r###"          if(!writers.current()||!evidence.isConnected||closing||busy||confirming)return;
          invalidate(); evidence.replaceChildren(note('Vérification de la référence sur la fiche…'));"###,
                1,
            ),
            (
                r###"          if (active()) evidence.replaceChildren(note(result.message));"###,
                r###"          if (writers.current()&&evidence.isConnected) evidence.replaceChildren(
            el('strong',{text:'Rapprochement du ticket #'+ticket.personal.id}),note(result.message),
            note('Le reçu reste incertain. Une correspondance est un indice. Aucun nouvel envoi.'));"###,
                1,
            ),
            (
                r###"          const result = await call(ctx, 'workplace.actions.recheck', { ticketKey, receiptId: receipt.id });"###,
                r###"          let result;
          try { result=await call(ctx,'workplace.actions.recheck',{ticketKey,receiptId:receipt.id}); }
          catch(error) {
            if(!writers.current()||!evidence.isConnected)return;
            evidence.replaceChildren(note('Lecture impossible. Le résultat reste incertain, sans nouvel envoi.'));
            throw error;
          }"###,
                1,
            ),
        ],
        include_str!("comfort/answers.js"),
    );
    Some(match key {
        "index.html" => &START,
        "js/pages/relais.js" => &REQUEST,
        "js/pages/relais-pilot.js" => &PILOT,
        "js/app.js" => &EXTERNAL,
        "js/ui.js" => &ICONS,
        "js/pages/workplace-actions.js" => &ANSWERS,
        "js/pages/library-collection.js" => &RESUME,
        "js/pages/home-workspace.js" => &HOME,
        "js/pages/tickets-workspace.js" => &PATH,
        "js/ticket-navigation.js" => &SHORTCUTS,
        LIST => &RECORDS,
        PALETTE => &TOOLS,
        STYLE => &SHEET,
        CACHE => &INDICATOR,
        TICKET => &DETAIL,
        "js/pages/analytics-history.js" => &CHANGES,
        _ => return None,
    })
}

pub(super) fn adapt(key: &str, original: &'static [u8]) -> &'static [u8] {
    match extension(key) {
        Some(layer) => layer.bytes.get_or_init(|| layer.render(original)),
        None => original,
    }
}
#[cfg(test)]
pub(super) fn check_original(key: &str, original: &[u8], actual: &[u8]) {
    let Some(layer) = extension(key) else {
        assert_eq!(actual, original);
        return;
    };
    let mut unwrapped = std::str::from_utf8(actual)
        .unwrap()
        .strip_suffix(layer.addition)
        .unwrap_or_else(|| panic!("Missing extension for {key}"))
        .to_owned();
    for &(from, to, count) in layer.changes.iter().rev() {
        assert_eq!(unwrapped.matches(to).count(), count, "{key} · {from}");
        let source = std::str::from_utf8(original).unwrap();
        unwrapped = unwrapped.replace(to, &anchor(source, from));
    }
    assert_eq!(unwrapped.as_bytes(), original, "{key}");
}

#[cfg(test)]
#[test]
fn original_extensions_round_trip_both_windows_and_unix_line_endings() {
    for name in super::bundle::resources() {
        let Some(layer) = extension(name) else {
            continue;
        };
        let original = std::str::from_utf8(super::bundle::asset(name).unwrap()).unwrap();
        let lf = original.replace("\r\n", "\n");
        for text in [lf.replace('\n', "\r\n"), lf] {
            check_original(name, text.as_bytes(), &layer.render(text.as_bytes()));
        }
    }
}
