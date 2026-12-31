
// Accessible from the existing Ctrl+K palette. No extra data is fetched while
// the palette opens. Everything below belongs to this page's lifetime.
import {confirm as askDesk, toolbar as deskBar} from './ui.js';
const draftKinds = {call:'Note d’appel',private:'Note privée',public:'Projet de réponse publique'};

export function permitsDesk(s) {
  return s?.loaded && s.sourceKind==='browser' && !s.demo && !s.testMode && !s.historical &&
    !s.fileSource && !s.cachedSource && s.provenance?.method!=='ticket-library' &&
    ['tech','admin'].includes(s.profile?.active) && Number.isSafeInteger(s.revision);
}

function deskActions(api,getState,getPageSignal,navigate) {
  const session=getState().session;
  if (!permitsDesk(session)) return [];
  const {revision}=session;
  const signal=getPageSignal();
  const current=()=>{
    const s=getState().session;
    if (signal?.aborted || !permitsDesk(s) || s.revision!==revision ||
        s.profile.active!==session.profile.active || s.source!==session.source) {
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
  const ctx={call,show,op,current};
  return [
    {id:'pilot:call',icon:'search',label:'Appel',keywords:'accueil poste matériel site demandeur clôturé',
      run:()=>callerDesk(ctx,session,navigate)},
    {id:'pilot:drawer',icon:'ticket',label:'Reprendre un brouillon',keywords:'versions note privée réponse publique appel',
      run:()=>draftDrawer(ctx)},
    {id:'pilot:spell',icon:'ticket',label:'Épeler un code',keywords:'poste erreur numéro lettres chiffres',
      run:()=>spellDesk(ctx)}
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
  if(items.length) body.append(el('h3',{text:'Derniers brouillons conservés'}));
  for (const row of items.sort((a,b)=>b.modified-a.modified)) {
    body.append(button('#'+row.ticket+' · '+draftKinds[row.visibility]+' · '+draftDate(row),
      ()=>open(row.ticket,row.visibility)));
  }
  modal=ctx.show('Reprendre un brouillon',body);
  number.focus();
}
async function draftEditor(ctx,ticket,visibility,append='',parent) {
  const key={ticket,visibility};
  const op=(action,payload={})=>ctx.op(action,{...key,...payload});
  const existing=await op('load');
  if(parent && !parent.isConnected)return false;
  const text=input('',{multiline:true,maxLength:20000,rows:10,autocomplete:'off',spellcheck:true});
  let expected=existing?.version??0,dirty=false,saving=false,timer,closing=false;
  const state=el('p',{role:'status',class:'help'});
  const output=el('div',{class:'stack','aria-live':'polite'});
  const label=draftKinds[visibility]+' · #'+ticket;
  const version=()=>{state.textContent=expected?'Conservé localement · version '+expected:'Nouvelle saisie locale';};
  const place=d=>{
    text.value=d?.text??'';
    text.setSelectionRange(d?.start??0,d?.end??0);
    output.replaceChildren();
    dirty=false;
    version();
  };
  const store=async()=>{
    clearTimeout(timer);
    if(!dirty||saving||!text.isConnected)return false;
    const value=text.value,start=text.selectionStart,end=text.selectionEnd;
    if(!value.trim()){state.textContent='Brouillon vide. Pour effacer les versions sauvegardées, utilisez Oublier.';return false;}
    saving=true;
    state.textContent='Enregistrement en cours…';
    try {
      const row=await op('save',{expected,text:value,start,end});
      if(!text.isConnected)return false;
      expected=row.version;
      window.dispatchEvent(new Event('pilot:drafts-changed'));
      dirty=text.value!==value;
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
  const review=async()=>{
    const value=text.value;
    const r=await ctx.call('pilot.review',{text:value});
    if(!text.isConnected || text.value!==value)return;
    const lines=[...r.unfilled.map(k=>'Champ à compléter · '+k),
      ...(r.missingAttachment?['Une pièce est annoncée. Ce brouillon local ne contient aucun fichier.']:[]),
      ...r.promises.map(k=>'Engagement à dater et à vérifier · '+k),...r.tips];
    output.replaceChildren(...(lines.length?lines:['Aucun point repéré par les règles locales.']).map(deskMessage));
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
    field('Texte',text),state,deskBar(button('Conserver',store,{primary:true}),button('Relire',review),
    button('Versions',history),button('Oublier',remove,{danger:true})),output));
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
  function card(row){
    const target={ticketId:row.id,rowIndex:row.rowIndex,revision};
    const open=()=>{ctx.current();modal.close();return session.capabilities?.ticketDetails===false
      ?navigate('records',{indices:[row.rowIndex],revision}):navigate('tickets',target);};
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
        if(items.length) results.append(el('h3',{text:name}),...items.map(card));
      }
      if(!page.matches.length&&!page.closed.length)results.append(deskMessage('Aucun ticket correspondant dans ce relevé.'));
      if(page.unknownDates)results.append(deskMessage('Certaines dates sont inconnues. L’ordre des clôtures est incomplet.'));
    }
    if(page.truncated) results.append(deskMessage('Liste limitée. Précisez votre recherche.'));
  }
  const go=button('Chercher',()=>search(query.value),{primary:true});
  query.addEventListener('keydown',e=>{if(e.key==='Enter'){e.preventDefault();go.click();}});
  query.addEventListener('input',()=>{seq++;results.replaceChildren();});
  const date=session.loadedAt||session.date;
  modal=ctx.show('Appel',el('div',{class:'stack'},deskMessage('Relevé actuel · '+session.rows+' lignes · '+
    (date?formatDate(date):'date inconnue')+' · trois clôtures au maximum'),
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
  const dialogTitle='Compte rendu · #'+ticket;
  const preview=el('div',{class:'stack','aria-live':'polite'});
  let seq=0;
  function payload(){return {action:'report',ticket,
    lines:fields.map(({keep,fieldText})=>({include:keep.checked,text:fieldText.value})),
    checks:tests.map(({text,status})=>({question:text.value,outcome:status.value})),
    outcome:outcome.value,owner:owner.value,next:next.value};}
  async function render(){
    const id=++seq;
    preview.replaceChildren();
    const result=await ctx.call('pilot.notes',{payload:payload()});
    if(!preview.isConnected||id!==seq||result.ticket!==ticket)return;
    preview.append(el('pre',{class:'text-content',text:result.text}));
    if(result.pending.length)preview.append(deskMessage('À préciser · '+result.pending.join(', ')));
    const visibility=kind.value;
    preview.append(button('Ajouter au brouillon #'+ticket,async()=>{
      if(!await askDesk('Confirmer la cible #'+ticket+' ?',draftKinds[visibility]+' · '+row.title+
        '. Le texte sera ajouté à la fin de ce brouillon local. Aucun envoi vers GLPI.','Ajouter'))return;
      if(id===seq&&preview.isConnected&&await draftEditor(ctx,ticket,visibility,result.text,modal.element))modal.close();
    },{primary:true}));
  }
  const form=el('div',{class:'stack'},el('strong',{text:row.title}),deskMessage('Sélectionnez les observations à garder. Fermer cette note avant transfert efface la saisie.'),
    lines,button('Ajouter une observation',line),checks,button('Ajouter une vérification',test),
    field('Résultat',outcome),field('Relais',owner),field('Prochaine étape',next),
    field('Destination locale',kind),button('Prévisualiser',render,{primary:true}),preview);
  const invalidate=()=>{seq++;preview.replaceChildren();};
  for(const name of ['input','change'])form.addEventListener(name,invalidate);
  const modal=ctx.show(dialogTitle,form);
  test();line();
}
