
// Accessible from the existing Ctrl+K palette. No extra data is fetched while
// the palette opens. Everything below belongs to this page's lifetime.
import {confirm as askDesk, toolbar as deskBar} from './ui.js';
import {stampInfo} from './pages/ticket-cache-ui.js';
const draftKinds = {call:'Note d’appel',private:'Note privée',public:'Projet de réponse publique',new:'Brouillon de nouveau ticket'};

export function permitsDesk(s) {
  return s?.loaded && s.sourceKind==='browser' && !s.demo && !s.testMode && !s.historical &&
    !s.fileSource && !s.cachedSource && s.provenance?.method!=='ticket-library' &&
    ['tech','admin'].includes(s.profile?.active) && Number.isSafeInteger(s.revision);
}

function deskContext(api,getState,getPageSignal) {
  const state=getState(), session=state.session;
  if (!permitsDesk(session)) return null;
  const {revision,source}=session, role=session.profile.active, owner=state.settings?.dashboard?.personalTechnician;
  const signal=getPageSignal();
  const current=()=>{
    const s=getState().session;
    if (signal?.aborted || !permitsDesk(s) || s.revision!==revision ||
        s.profile.active!==role || s.source!==source || owner!==getState().settings?.dashboard?.personalTechnician) {
      throw new DOMException('Le relevé a changé.','AbortError');
    }
  };
  const call=async (op,args)=>{
    current();
    const answer=await api.call(op,{...args,revision},{signal});
    current();
    return answer;
  };
  function show(title,body,actions) {
    current();
    const modal=dialog(title,body,actions);
    const stop=()=>modal.close();
    signal?.addEventListener('abort',stop,{once:true});
    modal.element.addEventListener('pilot:closed',()=>signal?.removeEventListener('abort',stop),{once:true});
    return modal;
  }
  const op=(action,payload)=>call('pilot.draft',{action,payload});
  return {call,show,op,current,session};
}
function activeNumber() {
  const titles=document.querySelectorAll('.tickets-workspace[data-view="detail"] .tickets-detail-pane:not([hidden]) .tickets-path-title[data-pilot-id]');
  return titles.length===1 && !titles[0].closest('[hidden]') ? ticketNumber(titles[0].dataset.pilotId) : '';
}
function deskActions(api,getState,getPageSignal,navigate) {
  const ctx=deskContext(api,getState,getPageSignal);
  if(!ctx)return [];
  const {session}=ctx, number=activeNumber();
  return [
    ...(number?[{id:'pilot:number',icon:'ticket',label:'Copier le numéro #'+number,keywords:'identifiant de la fiche',
      run:()=>{
        if(activeNumber()!==number)throw new Error('La fiche a changé. Rouvrez la palette.');
        return ctx.call('app.copy',{text:number});
      }}]:[]),
    {id:'pilot:call',icon:'search',label:'Appel',keywords:'accueil poste matériel site demandeur clôturé',
      run:()=>callerDesk(ctx,session,navigate)},
    {id:'pilot:drawer',icon:'ticket',label:'Reprendre un brouillon',keywords:'versions note privée réponse publique appel',
      run:()=>draftDrawer(ctx)},
    {id:'pilot:spell',icon:'ticket',label:'Épeler un code',keywords:'poste erreur numéro lettres chiffres',
      run:()=>spellDesk(ctx)},
    {id:'pilot:load',icon:'search',label:'Charge des files',keywords:'redistribuer simulation âge médiane semaine retards',
      run:()=>loadDesk(ctx,navigate)},
    {id:'pilot:sort',icon:'ticket',label:'Mes piles de tri',keywords:'concentration urgences perso cinq dossiers',
      run:()=>pilesDesk(ctx,navigate)}
  ];
}
function deskMessage(value) {return el('p',{class:'help',text:value});}
function draftDate(row) {return new Date(row.modified*1000).toLocaleString('fr-FR');}
function spellDesk({call,show}) {
  const code=input('',{maxLength:256,autocomplete:'off',spellcheck:false});
  const result=el('pre',{class:'text-content',role:'status'});
  const render=async()=>{
    const value=code.value;
    const r=await call('pilot.notes',{payload:{action:'spell',value}});
    if(code.isConnected && code.value===value) result.textContent=r.groups.join('  ·  ');
  };
  const go=button('Découper',render,{primary:true});
  code.addEventListener('input',()=>result.replaceChildren());
  code.addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();go.click();}});
  show('Épeler un code',el('div',{class:'stack'},field('Valeur d’origine',code),
    deskBar(go,button('Copier la valeur d’origine',async()=>{
      if(code.value)await call('app.copy',{text:code.value});
    })),result));
  code.focus();
}
async function draftDrawer(ctx) {
  const {items}=await ctx.op('list',{});
  const body=el('div',{class:'stack'},deskMessage('Brouillons du relevé courant. Seuls les tickets encore accessibles figurent ici.'));
  const number=input('',{inputMode:'numeric',maxLength:16,autocomplete:'off'});
  const kind=select(Object.entries(draftKinds).map(([value,label])=>({value,label})),'call');
  let modal;
  const open=async(ticket,visibility)=>{
    if(!Number.isSafeInteger(ticket)||ticket<=0)throw new Error('Choisissez un numéro de ticket valide.');
    if(await draftEditor(ctx,ticket,visibility,'',modal.element))modal.close();
  };
  body.append(field('Numéro de ticket',number),field('Type de brouillon',kind),
    button('Ouvrir',()=>{
      if(!/^[0-9]+$/.test(number.value.trim()))throw new Error('Saisissez uniquement des chiffres.');
      return open(Number(number.value),kind.value);
    },{primary:true}));
  body.append(button('Gérer les anciennes versions',()=>deskVersions(ctx,kind.value)));
  if(items.length) body.append(el('h3',{text:'Derniers brouillons conservés'}));
  for (const row of items.sort((a,b)=>b.modified-a.modified)) {
    body.append(button('#'+row.ticket+' · '+draftKinds[row.visibility]+' · '+draftDate(row),
      ()=>open(row.ticket,row.visibility)));
  }
  modal=ctx.show('Reprendre un brouillon',body);
  number.focus();
}
async function draftEditor(ctx,ticket,visibility,append='',parent,versionShown,current=()=>true) {
  const key={ticket,visibility};
  const op=(action,payload={})=>ctx.op(action,{...key,...payload});
  const existing=await op('load');
  if(!current()||(parent&&!parent.isConnected))return false;
  if(versionShown!==undefined && existing?.version!==versionShown)
    throw new Error('Le brouillon a changé. Rouvrez la liste pour l’actualiser.');
  const text=input('',{multiline:true,maxLength:20000,rows:10,autocomplete:'off',spellcheck:true});
  let expected=existing?.version??0,dirty=false,saving=false,timer,closing=false;
  const state=el('p',{role:'status',class:'help'});
  const output=el('div',{class:'stack','aria-live':'polite'});
  const label=draftKinds[visibility]+(visibility==='new'?' · appel depuis #':' · #')+ticket;
  const version=()=>{state.textContent=(expected?'Conservé localement · version '+expected:'Nouvelle saisie locale')+' · Non envoyé';};
  const position=()=>[text.selectionStart,text.selectionEnd,text.selectionDirection==='backward'&&text.selectionStart!==text.selectionEnd];
  let previous;
  const place=d=>{
    text.value=d?.text??'';
    text.setSelectionRange(d?.start??0,d?.end??0,d?.backward?'backward':'forward');
    previous=position();
    output.replaceChildren();
    dirty=false;
    version();
  };
  const store=async()=>{
    clearTimeout(timer);
    if(!dirty||saving||!text.isConnected)return false;
    const value=text.value,[start,end,backward]=position();
    if(!value.trim()){state.textContent='Brouillon vide. Pour effacer les versions sauvegardées, utilisez Oublier.';return false;}
    saving=true;
    state.textContent='Enregistrement en cours…';
    try {
      const row=await op('save',{expected,text:value,start,end,backward});
      if(!text.isConnected)return false;
      expected=row.version;
      window.dispatchEvent(new Event('pilot:drafts-changed'));
      previous=[start,end,backward];
      dirty=text.value!==value||position().some((v,i)=>v!==previous[i]);
      if(dirty)queueSave();else version();
      return !dirty;
    } catch (e) {
      clearTimeout(timer);
      state.textContent='Non enregistré. '+e.message;
      return false;
    } finally {saving=false;}
  };
  const queueSave=()=>{
    dirty=true;
    output.replaceChildren();
    state.textContent='Modifié · en attente d’enregistrement';
    clearTimeout(timer);
    timer=setTimeout(store,1200);
  };
  text.addEventListener('input',queueSave);
  // A move without a keystroke must invalidate the previous acknowledgement.
  text.addEventListener('selectionchange',()=>{
    if(text.isConnected && !text.readOnly && !closing && previous && text.value.trim() &&
        position().some((v,i)=>v!==previous[i]))queueSave();
  });
  const review=async()=>{
    const value=text.value;
    const r=await ctx.call('pilot.review',{text:value});
    if(!text.isConnected || text.value!==value)return;
    const lines=[...r.unfilled.map(k=>'Champ à compléter · '+k),
      ...(r.missingAttachment?['Une pièce est annoncée. Ce brouillon local ne contient aucun fichier.']:[]),
      ...r.promises.map(k=>'Engagement à dater et à vérifier · '+k),...r.tips];
    output.replaceChildren(el('strong',{text:'Aperçu · '+label}),el('pre',{class:'text-content',text:value}),
      ...(lines.length?lines:['Aucun point repéré par les règles locales.']).map(deskMessage));
  };
  const history=async()=>{
    if(saving||dirty)throw new Error('Conservez la saisie avant de consulter les versions.');
    const {versions}=await op('versions');
    if(!text.isConnected||dirty||saving)return;
    const panel=el('div',{class:'stack'},deskMessage('Cinq versions au maximum. Restaurer crée une nouvelle version.'));
    for(const row of versions)panel.append(button('Voir la version '+row.version+' · '+draftDate(row),async()=>{
      const previous=await op('load',{version:row.version});
      if(!text.isConnected||dirty||saving)return;
      if(!previous)throw new Error('Cette version n’est plus disponible.');
      output.replaceChildren(el('pre',{class:'text-content',text:previous.text}),
        button('Restaurer sur #'+ticket,async()=>{
          if(saving||dirty||!await askDesk('Restaurer ce texte sur #'+ticket+' ?',label,'Restaurer'))return;
          if(!text.isConnected||dirty||saving)return;
          place(previous);dirty=true;await store();
        }));
    }));
    output.replaceChildren(panel);
  };
  const remove=async()=>{
    if(!expected||saving||dirty)throw new Error('Conservez la saisie avant d’oublier les versions.');
    if(!await askDesk('Oublier ce brouillon ?',label+' et toutes ses versions seront supprimés de ce profil.','Oublier'))return;
    if(!text.isConnected||dirty||saving)return;
    text.readOnly=true;saving=true;
    try{await op('delete',{expected});window.dispatchEvent(new Event('pilot:drafts-changed'));modal.close();}finally{saving=false;text.readOnly=false;}
  };
  const modal=ctx.show(label,el('div',{class:'stack'},deskMessage('Brouillon local chiffré. Aucun envoi vers GLPI.'),
    field(visibility==='new'?'Description de la nouvelle demande':'Texte',text),state,deskBar(button('Conserver',store,{primary:true}),button('Relire',review),
    button('Versions',history),button('Comparer les trois textes',()=>deskCompare(ctx,ticket,()=>text.isConnected&&!dirty&&!saving,output)),button('Oublier',remove,{danger:true})),output));
  modal.element.dataset.pilotAudience=visibility;
  const leave=async e=>{
    e.preventDefault();e.stopImmediatePropagation();
    if(saving||closing)return;
    closing=true;
    try {
      if(!dirty||await store())modal.close();
      else if(await askDesk('Quitter la saisie ?', 'Les dernières modifications ne sont pas conservées.', 'Quitter sans conserver'))modal.close();
    } finally {closing=false;}
  };
  modal.element.querySelector('.modal-heading button').addEventListener('click',leave,true);
  modal.element.addEventListener('cancel',leave,true);
  modal.element.addEventListener('pilot:closed',()=>{clearTimeout(timer);text.value='';output.replaceChildren();},{once:true});
  place(existing);
  if(append){
    const joined=[text.value,append].filter(Boolean).join('\n\n');
    if(joined.length>20000){modal.close();throw new Error('Le brouillon dépasserait 20 000 caractères.');}
    text.value=joined;text.setSelectionRange(joined.length,joined.length);queueSave();
  }
  text.focus();
  return true;
}

function callerDesk(ctx,session,navigate) {
  const {revision}=session;
  const query=input('',{maxLength:512,autocomplete:'off'});
  const results=el('div',{class:'stack','aria-live':'polite'});
  let seq=0,modal;
  function card(row,local=false){
    const target={ticketId:row.id,rowIndex:row.rowIndex,revision};
    const open=()=>{ctx.current();modal.close();return session.capabilities?.ticketDetails===false
      ?navigate('records',{indices:[row.rowIndex],revision}):navigate('tickets',target);};
    if(local)return deskBar(button('#'+row.id+' · '+row.status,open));
    return el('section',{class:'card'},el('strong',{text:'#'+row.id+' · '+row.title}),
      deskMessage([row.status,row.person,row.site,row.asset].filter(Boolean).join(' · ')),
      deskBar(button(session.capabilities?.ticketDetails===false?'Voir la ligne':'Ouvrir',open),button('Prendre des notes',()=>callNotes(ctx,row))));
  }
  async function search(q){
    const id=++seq;
    query.value=q;
    results.replaceChildren();
    const page=await ctx.call('pilot.calls',{q});
    if(!results.isConnected||id!==seq)return;
    if(page.ambiguous){
      results.append(deskMessage('Plusieurs correspondances. Choisissez la personne concernée.'));
      for(const choice of page.choices)results.append(button(choice,()=>search(choice)));
    }else{
      for(const [name,items] of [['En cours',page.matches],['Derniers tickets clos',page.closed]]) {
        if(items.length) results.append(el('h3',{text:name}),...items.map(row=>card(row)));
      }
      if(!page.matches.length&&!page.closed.length)results.append(deskMessage('Aucun ticket correspondant dans ce relevé.'));
      if(page.unknownDates)results.append(deskMessage('Certaines dates sont inconnues. L’ordre des clôtures est incomplet.'));
      const local=page.incidents;
      if(local){
        results.append(el('h3',{text:'Autres incidents actifs · '+local.site}));
        if(local.items.length)results.append(...local.items.map(row=>card(row,true)));
        else if(!local.truncated)results.append(deskMessage('Aucun autre incident actif identifié dans ce relevé.'));
        if(local.truncated)results.append(deskMessage('Certains résultats sont masqués ou leur numéro est ambigu.'));
      }else if(page.matches.length||page.closed.length){
        results.append(deskMessage('Incidents locaux à vérifier. Le site ou le type de ticket n’est pas établi.'));
      }
    }
    if(page.truncated) results.append(deskMessage('Liste limitée. Précisez votre recherche.'));
  }
  const go=button('Chercher',()=>search(query.value),{primary:true});
  query.addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();go.click();}});
  query.addEventListener('input',()=>{seq++;results.replaceChildren();});
  const scope=session.provenance?.method==='ticket-history-index'?'Tous les statuts accessibles hors corbeille':
    session.provenance?.method==='displayed-page'?'Page affichée uniquement':'Liste affichée';
  const info=stampInfo(null,session);
  modal=ctx.show('Appel',el('div',{class:'stack'},deskMessage(scope+' · '+session.rows+' lignes · trois clôtures au maximum'),
    el('p',{class:info?.warning?'pilot-age needs-review':'pilot-age',text:info?.full||'Âge du relevé inconnu'}),
    field('Nom, poste ou site',query),go,results));
  query.focus();
}
function callNotes(ctx,row) {
  const ticket=Number(row.id);
  if(!Number.isSafeInteger(ticket)||ticket<=0)throw new Error('Numéro de ticket à vérifier.');
  const fields=[],tests=[];
  const lines=el('div',{class:'stack'}),checks=el('div',{class:'stack'});
  function line(){
    const fieldText=input('',{maxLength:2000,autocomplete:'off','aria-label':'Observation '+(fields.length+1)});
    const keep=el('input',{type:'checkbox',checked:true,'aria-label':'Inclure l’observation '+(fields.length+1)});
    fields.push({keep,fieldText});
    lines.append(deskBar(keep,fieldText));fieldText.focus();
  }
  function test(){
    const text=input('',{maxLength:500,autocomplete:'off','aria-label':'Vérification '+(tests.length+1)});
    const status=select([{value:'',label:'Ignorer'},{value:'pending',label:'À tester'},{value:'tried',label:'Essayé'},
      {value:'noEffect',label:'Sans effet'}]);
    status.setAttribute('aria-label','Résultat de la vérification '+(tests.length+1));
    tests.push({text,status});checks.append(deskBar(text,status));text.focus();
  }
  const outcome=input('',{maxLength:500}),owner=input('',{maxLength:500}),next=input('',{maxLength:500});
  const kind=select(Object.entries(draftKinds).map(([value,label])=>({value,label})),'call');
  const destination=input(String(ticket),{inputMode:'numeric',maxLength:16,autocomplete:'off','aria-label':'Ticket de destination'});
  kind.setAttribute('aria-label','Destination locale');
  const dialogTitle='Compte rendu · #'+ticket;
  const preview=el('div',{class:'stack','aria-live':'polite'});
  let seq=0;
  function payload(target){return {action:'report',ticket:target,
    lines:fields.map(({keep,fieldText})=>({include:keep.checked,text:fieldText.value})),
    checks:tests.map(({text,status})=>({question:text.value,outcome:status.value})),
    outcome:outcome.value,owner:owner.value,next:next.value};}
  async function render(){
    const id=++seq;
    preview.replaceChildren();
    const visibility=kind.value,create=visibility==='new';
    const target=create?ticket:Number(destination.value.trim());
    if(!Number.isSafeInteger(target)||target<=0||(!create&&!/^[0-9]+$/.test(destination.value.trim())))
      throw new Error('Choisissez un numéro de ticket valide.');
    const current=()=>id===seq&&preview.isConnected&&kind.value===visibility&&(create||Number(destination.value)===target);
    const result=await ctx.call('pilot.notes',{payload:payload(target)});
    if(!current()||result.ticket!==target)return;
    const label=draftKinds[visibility]+(create?' · appel depuis #':' · #')+target;
    preview.append(el('strong',{text:label}),el('pre',{class:'text-content',text:result.text}));
    if(result.pending.length)preview.append(deskMessage('À préciser · '+result.pending.join(', ')));
    preview.append(button(create?'Préparer un nouveau ticket':'Ajouter au brouillon #'+target,async()=>{
      if(!current())return;
      if(!await askDesk(create?'Confirmer le nouveau brouillon ?':'Confirmer la cible #'+target+' ?',label+
        (target===ticket&&!create?' · '+row.title:'')+
        '. Le texte sera ajouté à la fin de ce brouillon local. Aucun envoi vers GLPI.','Ajouter'))return;
      if(current()&&await draftEditor(ctx,target,visibility,result.text,modal.element,undefined,current))modal.close();
    },{primary:true}));
  }
  const form=el('div',{class:'stack'},el('strong',{text:row.title}),deskMessage('Sélectionnez les observations à garder. Fermer cette note avant transfert efface la saisie.'),
    lines,button('Ajouter une observation',line),checks,button('Ajouter une vérification',test),
    field('Résultat',outcome),field('Relais',owner),field('Prochaine étape',next),
    field('Destination locale',kind),field('Ticket de destination',destination),
    button('Prévisualiser',render,{primary:true}),preview);
  kind.addEventListener('change',()=>{
    destination.disabled=kind.value==='new';
    if(destination.disabled)destination.value=String(ticket);
  });
  const invalidate=()=>{seq++;preview.replaceChildren();};
  for(const name of ['input','change'])form.addEventListener(name,invalidate);
  const modal=ctx.show(dialogTitle,form);
  test();line();
}

// Only ask for metadata on expansion. Pilot validates each ticket again on
// opening, saving and removal. Never offer an empty editor for a missing entry.
export function draftShelf({root,api,state,signal}) {
  if(!permitsDesk(state.session) || !state.settings?.dashboard?.personalTechnician)return;
  const body=el('div',{class:'stack'});
  const shelf=el('details',{class:'card'},el('summary',{text:'À reprendre · brouillons de ce relevé'}),body);
  root.append(shelf);
  let generation=0;
  const update=async()=>{
    const active=++generation;
    body.replaceChildren();
    if(!shelf.open||signal.aborted)return;
    const desk=deskContext(api,()=>state,()=>signal);
    if(!desk)return;
    try {
      const {items}=await desk.op('list',{});
      if(!shelf.open||generation!==active||signal.aborted)return;
      if(!items.length)body.append(deskMessage('Aucun brouillon accessible sur ce relevé.'));
      for(const row of items.sort((a,b)=>b.modified-a.modified).slice(0,5)) {
        const open=button('#'+row.ticket+' · '+draftKinds[row.visibility]+' · '+draftDate(row),
          async()=>{
            if(!shelf.open||active!==generation)return;
            await draftEditor(desk,row.ticket,row.visibility,'',open,row.version);
          });
        body.append(open);
      }
      if(items.length>5)body.append(button('Tous les brouillons',()=>draftDrawer(desk)));
    } catch (e) {
      if(generation===active&&!signal.aborted&&e.name!=='AbortError')
        body.replaceChildren(deskMessage('Liste indisponible. Fermez puis rouvrez le volet pour réessayer.'));
    }
  };
  shelf.addEventListener('toggle',update,{signal});
  for(const name of ['pilot:drafts-changed','pilot:identity-display'])
    window.addEventListener(name,update,{signal});
  signal.addEventListener('abort',()=>{generation++;body.replaceChildren();shelf.remove();},{once:true});
}


// Older versions can only be removed after an explicit preview for one
// audience. Current drafts and other sources are never included in the plan.
function deskVersions(ctx,kind) {
  const panel=el('div',{class:'stack','aria-live':'polite'});
  const audience=select(Object.entries(draftKinds).map(([value,label])=>({value,label})),kind);
  const duration=select([7,30,90,180,365].map(n=>({value:String(n),label:n+' jours'})),'90');
  let serial=0;
  const clear=()=>{serial++;panel.replaceChildren();};
  for(const field of [duration,audience])field.addEventListener('change',clear);
  const preview=async()=>{
    clear();
    const id=serial, selection={visibility:audience.value,days:Number(duration.value)};
    const report=await ctx.op('retention.preview',selection);
    if(!panel.isConnected||serial!==id)return;
    const stat=(label,x)=>deskMessage(label+' · '+x.count+' · '+x.bytes.toLocaleString('fr-FR')+' octets'+
      (x.oldest?' · depuis le '+new Date(x.oldest*1000).toLocaleDateString('fr-FR'):''));
    panel.append(stat('Brouillons à conserver',report.current),stat('Anciennes versions',report.older),
      stat('Versions à retirer',report.eligible));
    if(!report.eligible.count)return;
    const apply=button('Retirer les anciennes versions',async()=>{
      if(!await askDesk('Retirer '+report.eligible.count+' ancienne(s) version(s) ?',
        draftKinds[selection.visibility]+' · plus de '+selection.days+' jours. Les derniers textes sont conservés.','Retirer'))return;
      if(serial!==id||!panel.isConnected)return;
      clear();
      const done=await ctx.op('retention.apply',{...selection,observed:report.observed,receipt:report.receipt});
      if(serial===id+1&&done.applied)panel.append(deskMessage(done.eligible.count+' version(s) retirée(s).'));
    },{danger:true});
    panel.append(apply);
  };
  ctx.show('Conservation des versions',el('div',{class:'stack'},
    deskMessage('Profil et tickets accessibles sur ce relevé. Taille des textes seuls. Les brouillons actuels ne seront jamais retirés.'),
    field('Type de brouillon',audience),field('Anciennes versions à conserver au moins',duration),
    button('Prévisualiser',preview,{primary:true}),panel));
}

async function deskCompare(ctx,ticket,ready,output) {
  if(!ready())throw new Error('Conservez d’abord votre texte.');
  const rows=[];
  for(const kind of ['call','private','public']) {
    const label=draftKinds[kind];
    const value=await ctx.op('load',{ticket,visibility:kind});
    if(!ready())return;
    if(value)rows.push(el('section',{'data-pilot-audience':kind},el('h4',{text:label+' · version '+value.version}),
      deskMessage(draftDate(value)),el('pre',{class:'text-content',text:value.text})));
  }
  output.replaceChildren(deskMessage(rows.length?'Lecture seule · #'+ticket+' · aucun texte ne sera recopié entre les éditeurs.':'Aucun texte conservé.'),...rows);
}

// Same data scope for the snapshot, drill-down and the two local scenarios.
// Editing a hypothesis invalidates displayed results, even during a read.
async function loadDesk(ctx,navigate) {
  const count=(value,max=100000)=>input(String(value),{type:'number',step:1,min:0,max});
  const days=count(5,7), min=count(0), max=count(0), capacity=count(0);
  const axis=select([{value:'all',label:'Toutes les files'},{value:'site',label:'Par lieu'},
    {value:'group',label:'Par groupe'}],'all');
  const label=select([]), from=select([]), to=select([]), amount=count(0);
  const choice=(target,entries,placeholder)=>{
    const old=target.value;
    const items=[{value:'',label:placeholder},...entries.map(name=>({value:name,label:name}))];
    target.replaceChildren(...select(items,old).children);
    target.disabled=!entries.length;
  };
  const age=el('div',{class:'stack'}), week=el('div',{class:'stack'}), split=el('div',{class:'stack'});
  const header=deskMessage(''), hint=el('p',{class:'help',role:'status'});
  const heading=text=>el('h3',{text});
  let generation=0, modal;
  const invalidate=()=>{
    ++generation;
    for(const result of [age,week,split])result.replaceChildren();
    hint.textContent='Hypothèses modifiées. Recalculez pour voir les résultats.';
  };
  const view=(name,indices)=>button(name,()=>{
    ctx.current();
    modal.close();
    return navigate('records',{indices,revision:ctx.session.revision});
  },{disabled:!indices.length});
  const value=c=>{
    if(!c.value.trim()||!c.checkValidity()||!Number.isSafeInteger(c.valueAsNumber))
      throw Error('Indiquez un nombre entier dans les limites proposées.');
    return c.valueAsNumber;
  };
  const display=n=>n==null?'non calculable':n.toLocaleString('fr-FR')+' j';
  async function measure(){
    const active=++generation, quantity=value(amount);
    const scenario={days:value(days),min:value(min),max:value(max),capacity:value(capacity),
      axis:axis.value,label:label.value,move:quantity?{from:from.value,to:to.value,count:quantity}:null};
    if(scenario.min>scenario.max)throw Error('Le minimum dépasse le maximum des entrées.');
    if(quantity&&(!scenario.move.from||!scenario.move.to||scenario.move.from===scenario.move.to))
      throw Error('Choisissez deux files différentes.');
    const r=await ctx.call('pilot.calls',{action:'load',scenario});
    if(active!==generation||modal&&!modal.element.open)return;
    const d=r.ages, g=r.distribution, f=r.forecast;
    const groups=g.groups.map(x=>x.name).filter(Boolean);
    choice(label,d.labels,'Tous les tickets');
    choice(from,groups,'Départ');choice(to,groups,'Arrivée');
    header.textContent='Relevé du '+formatDate(r.observed)+' · '+r.total+' lignes · '+r.active+' tickets actifs · '+
      r.closed+' résolus ou clos · '+r.unknownStatus+' statuts inconnus · '+r.excluded+' lignes sans numéro unique.';
    age.replaceChildren(deskMessage('Âge à la collecte en jours révolus · '+d.dated+' dates utilisables sur '+d.total+
      ' actifs · médiane '+display(d.median)+' · seuil des 90 % '+display(d.p90)),
      view('Voir les 10 % les plus anciens ('+d.rows.length+')',d.rows),
      deskMessage('Nombre de suivis publics connu pour '+d.publicKnown+' tickets sur '+d.total+
        (d.publicKnown?' · '+d.noPublic+' sans suivi public.':' · réponse inconnue.')));
    if(d.oldest)age.append(view('Sans suivi public le plus ancien daté · #'+d.oldest.number+' · '+display(d.oldest.age),[d.oldest.row]));
    week.replaceChildren(deskMessage(r.active+' actifs + entrées sur '+scenario.days+' jours − '+
      f.capacity+' traitements possibles · de '+f.low+' à '+f.high+' tickets en attente.'));
    const table=el('table',{},el('thead',{},el('tr',{},...['Groupe','Actifs','En retard','Sans échéance lisible']
      .map(text=>el('th',{scope:'col',text})))));
    const body=el('tbody');table.append(body);
    for(const item of g.groups){
      const diff=key=>el('td',{text:item.before[key]+' → '+item.after[key]});
      body.append(el('tr',{},el('th',{scope:'row',text:item.name||'Sans groupe unique'}),
        diff('total'),diff('late'),diff('unknown')));
    }
    split.replaceChildren(el('div',{class:'table-wrap'},table));
    if(g.moved.length)split.append(view('Voir les tickets déplacés ('+g.moved.length+')',g.moved));
    hint.textContent='Simulation locale · '+r.active+' actifs avant et après. Aucun changement dans GLPI ou le calendrier.';
  }
  const main=el('div',{class:'stack'},header,hint,
    heading('Âge des tickets actifs'),deskBar(field('Regrouper',axis),field('Périmètre des âges',label)),age,
    heading('Semaine suivante · ensemble du relevé'),
    deskBar(field('Jours ouvrés',days),field('Entrées minimales par jour',min),field('Entrées maximales par jour',max),
      field('Traitements par jour',capacity)),week,
    heading('Redistribution · ensemble du relevé'),
    deskMessage('Les premières lignes du groupe sont déplacées dans l’ordre du relevé. Les tickets en attente sont exclus des retards.'),
    deskBar(field('De',from),field('Vers',to),field('Tickets à déplacer',amount)),split,
    deskBar(button('Recalculer',measure,{primary:true}),button('Réinitialiser',()=>{
      days.value='5';for(const c of [min,max,capacity,amount])c.value='0';
      axis.value='all';label.value=from.value=to.value='';invalidate();return measure();
    })));
  main.addEventListener('input',invalidate);
  axis.addEventListener('change',()=>{label.replaceChildren();label.disabled=true;});
  await measure();
  modal=ctx.show('Charge des files',main,[{label:'Fermer',action:close=>close()}]);
}

// Personal ranking is session-local. Keyboard handling belongs to this dialog,
// never to the document, a message editor or a native selector.
async function pilesDesk(ctx,navigate){
  const piles=[['take','À prendre'],['clarify','À préciser'],['pass','À transmettre'],['watch','À surveiller']];
  const filters=select([['all','Tous les tickets'],['','À classer'],...piles,['incoming','Nouvelles urgences'],['urgent','Toutes les urgences']]
    .map(([value,label])=>({value,label})),'all');
  const message=el('p',{class:'help',role:'status'});
  const header=el('div',{class:'stack'}), list=el('div',{class:'stack'});
  const panel=el('div',{class:'stack'},deskMessage('Tri privé de cette session. Les affectations GLPI restent inchangées.'),
    header,field('Afficher',filters),message,list);
  let page=0,model,modal,pending=false,filter='all';
  const label=t=>'#'+t.ticket+(t.title?' · '+t.title:'')+(t.incoming?' · Nouvelle urgence':t.urgent?' · Urgent':'');
  function open(t){
    ctx.current();modal.close();
    const revision=ctx.session.revision;
    return ctx.session.capabilities?.ticketDetails===false
      ?navigate('records',{indices:[t.rowIndex],revision}):navigate('tickets',{ticketId:t.ticket,rowIndex:t.rowIndex,revision});
  }
  async function perform(verb='read',ticket,pile,focus){
    if(pending)return;
    pending=true;filters.disabled=true;
    try{
      const data=await ctx.call('pilot.calls',{action:'piles',verb,ticket,pile,filter,page,version:model?.version});
      if(modal&&!modal.element.open)return;
      model=data;
      if(page>0&&!data.rows.length){
        page=Math.max(0,Math.ceil(data.count/20)-1);
        model=await ctx.call('pilot.calls',{action:'piles',verb:'read',filter,page});
        if(modal&&!modal.element.open)return;
      }
      paint(focus);
    }finally{pending=false;filters.disabled=false;}
  }
  function changeFilter(target){
    filter=filters.value=target;page=0;return perform();
  }
  filters.addEventListener('change',()=>changeFilter(filters.value).catch(err=>{
    message.textContent=err.name==='AbortError'?'Relevé remplacé.':err.message;
  }));
  function paint(focus){
    const pinned=el('div',{class:'stack'});
    for(const t of model.focus)pinned.append(deskBar(
      button(label(t)+(t.changed?' · Modifié depuis l’épinglage':''),()=>open(t)),
      button('Libérer',()=>perform('release',t.ticket))));
    header.replaceChildren(el('strong',{text:'En cours · '+model.focus.length+' / 5'}),pinned,
      deskBar(button('Nouvelles urgences ('+model.incoming+')',()=>changeFilter('incoming')),
        button('Toutes les urgences ('+model.urgent+')',()=>changeFilter('urgent')),
        button('Annuler le dernier geste',()=>perform('undo'),{disabled:!model.undo})),
      deskMessage('Priorité très haute ou majeure sur les tickets actifs. Les nouvelles urgences sont comparées au relevé précédent consulté ici.'));
    if(model.gone)header.append(deskMessage(model.gone+' épinglage(s) retiré(s) du relevé. Numéro absent ou ambigu.'));
    message.textContent=model.count+' tickets · Sur une ligne, utilisez 1 à 4 pour classer, F pour épingler ou libérer, U pour annuler.';
    list.replaceChildren(deskBar(...piles.map(([key,title],i)=>button((i+1)+' · '+title,()=>changeFilter(key)))));
    const controls=[];
    for(const [index,t] of model.rows.entries()){
      const choices=select([['','À classer'],...piles].map(([value,label])=>({value,label})),t.pile||'');
      choices.setAttribute('aria-label','Pile du ticket '+t.ticket);
      const jump=button(label(t),()=>open(t));
      const sort=button('Classer',()=>perform('move',t.ticket,choices.value,index));
      const pin=button(t.pinned?'Libérer':'Épingler',()=>perform(t.pinned?'release':'pin',t.ticket,undefined,index));
      const tier=['Nouvelle urgence depuis le précédent relevé consulté','Urgence déjà visible ou premier relevé','Autres tickets'][t.sortClass];
      const why=el('details',{},el('summary',{text:'Pourquoi ce rang ?'}),
        deskMessage('Rang '+t.rank+' dans cette sélection · '+tier+'.'),
        deskMessage('Source du classement · statut et priorité du relevé actif. Nouvelles urgences, autres urgences, puis reste de la file. À égalité, numéro croissant.'));
      const line=deskBar(jump,choices,sort,pin,why);
      controls.push(jump);
      line.addEventListener('keydown',e=>{
        if(e.defaultPrevented||e.isComposing||e.repeat||e.altKey||e.ctrlKey||e.metaKey||
            e.target.closest('input,textarea,select,[contenteditable],[role=textbox]'))return;
        const key=e.key.toLowerCase(), pile=piles[Number(key)-1];
        if(!pile&&key!=='u'&&key!=='f')return;
        e.preventDefault();e.stopPropagation();
        if(pending)return;
        if(pile){choices.value=pile[0];sort.click();}
        else if(key==='f')pin.click();
        else if(model.undo)perform('undo',undefined,undefined,index).catch(err=>{message.textContent=err.message;});
      });
      list.append(line);
    }
    const turn=step=>{page+=step;return perform('read',undefined,undefined,0);};
    list.append(deskBar(button('Précédent',()=>turn(-1),{disabled:!page}),
      deskMessage('Page '+(page+1)+' / '+Math.max(1,Math.ceil(model.count/20))),
      button('Suivant',()=>turn(1),{disabled:(page+1)*20>=model.count})));
    if(focus!=null)(controls[Math.min(focus,controls.length-1)]||filters).focus();
  }
  await perform();
  modal=ctx.show('Mes piles de tri',panel,[{label:'Fermer',action:close=>close()}]);
}
