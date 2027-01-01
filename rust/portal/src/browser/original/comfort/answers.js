
// Audience is a constraint on the form, never a request to change GLPI.
// Each switch creates a fresh DOM control, including its undo history.
function actionWriters(ctx,ticket,active,invalidate,locked,closePreview) {
  const editors=new Map();
  const number=Number(ticket.personal.id), key=ticket.personal.key;
  const {revision,source}=ctx.state.session;
  const role=ctx.state.session.profile?.active;
  const owner=ctx.state.settings?.dashboard?.personalTechnician;
  const labels={private:'Note interne',public:'Réponse publique'};
  let detached=false;
  const current=()=>!detached&&active()&&ticket.personal.key===key&&Number(ticket.personal.id)===number&&
    ctx.state.session?.revision===revision&&
    ctx.state.session.source===source&&ctx.state.session.profile?.active===role&&
    ctx.state.settings?.dashboard?.personalTechnician===owner;
  function make(kind) {
    const panel=el('section',{class:'pilot-reply stack','aria-label':'Visibilité de la saisie'});
    const title=el('h3',{text:'Ticket #'+number+' · Choisir la visibilité'});
    const area=el('div',{class:'stack'});
    const state=el('p',{role:'status',class:'work-note',text:'Le choix local sera vérifié sur le formulaire GLPI avant tout envoi.'});
    let entry=null,switching=false,timer,queue=Promise.resolve();
    const api=(verb,visibility,fields={})=>{
      if(!current()||!Number.isSafeInteger(number)||number<1)throw Error('Rouvrez le ticket sur le relevé actuel.');
      return call(ctx,'pilot.draft',{revision,action:'reply.'+kind+'.'+verb,payload:{ticket:number,visibility,...fields}});
    };
    function flush(){
      clearTimeout(timer);
      const item=entry;
      queue=queue.catch(()=>{}).then(async()=>{
        if(!item||!item.dirty)return;
        const t=item.control,value=t.value;
        if(!value.trim()){
          item.dirty=false;
          state.textContent='Champ vide. Une saisie déjà conservée reste accessible.';
          return;
        }
        const start=t.selectionStart,end=t.selectionEnd,backward=t.selectionDirection==='backward'&&start!==end;
        const result=await api('save',item.visibility,{expected:item.version,text:value,start,end,backward});
        if(!current()||item!==entry)return;
        item.version=result.version;
        item.previous=result;
        if(value===t.value&&start===t.selectionStart&&end===t.selectionEnd&&
            backward===(t.selectionDirection==='backward'&&start!==end)){
          item.dirty=false;
          state.textContent='Conservé localement · '+labels[item.visibility]+' · Aucun envoi depuis cette saisie.';
        }
      });
      return queue;
    }
    const restore=button('Reprendre la dernière saisie',run(ctx,async()=>{
      const item=entry;
      if(switching||locked()||!item||!item.previous||item.control.value)return;
      const saved=await api('load',item.visibility);
      if(!current()||locked()||switching||entry!==item||item.control.value)return;
      if(!saved||saved.version!==item.version)throw Error('La saisie a changé. Rouvrez ce panneau.');
      invalidate();
      item.control.value=saved.text;
      item.control.focus();
      item.control.setSelectionRange(saved.start,saved.end,saved.backward?'backward':'forward');
      restore.hidden=true;
      state.textContent='Saisie récupérée. Consultez les reçus avant tout nouvel envoi.';
    }));
    const switches=Object.keys(labels).map(mode=>button(labels[mode],run(ctx,()=>choose(mode)),{
      attributes:{'aria-pressed':'false',dataset:{audience:mode}}
    }));
    async function choose(mode) {
      if(switching||locked()||!current()||entry?.visibility===mode)return;
      switching=true;
      invalidate();
      if(entry)entry.control.readOnly=true;
      try{
        await flush();
        const previous=await api('load',mode);
        if(!current())return;
        if(entry)entry.control.value='';
        const control=textArea('',20000,8);
        control.autocomplete='off';
        const item={visibility:mode,version:previous?.version??0,previous,control,dirty:false};
        entry=item;
        panel.dataset.visibility=mode;
        title.textContent=labels[mode]+' · Ticket #'+number;
        for(const toggle of switches)toggle.setAttribute('aria-pressed',String(toggle.dataset.audience===mode));
        function changed(content) {
          if(item!==entry||!current()||switching)return;
          if(content)invalidate();
          else {
            const old=item.previous;
            if(!control.value||(!item.dirty&&old?.text===control.value&&old.start===control.selectionStart&&
                old.end===control.selectionEnd&&!!old.backward===(control.selectionDirection==='backward'&&old.start!==old.end)))return;
          }
          item.dirty=true;
          restore.hidden=!!control.value||!item.previous;
          state.textContent='Enregistrement en attente…';
          clearTimeout(timer);
          timer=setTimeout(()=>flush().catch(e=>{if(item===entry&&current())state.textContent='Échec de conservation. '+e.message;}),650);
        }
        control.addEventListener('input',()=>changed(true));
        control.addEventListener('selectionchange',()=>changed(false));
        restore.hidden=!previous;
        area.replaceChildren(field(labels[mode],control),restore);
        state.textContent=previous?'Champ vide. Une saisie de cette visibilité est disponible. Consultez les reçus avant de la reprendre.':
          'Champ vide. Vérifiez la visibilité dans GLPI. Aucune pièce jointe n’est reprise.';
        if(panel.isConnected)control.focus({preventScroll:true});
      }catch(error){
        if(current())state.textContent='Changement impossible. '+error.message;
        throw error;
      }finally{
        switching=false;
        if(entry)entry.control.readOnly=false;
      }
    }
    panel.append(title,toolbar(...switches),area,state);
    return {
      panel,flush,
      input(){
        if(!current()||switching||!entry)throw Error('Choisissez une visibilité avant de préparer cet aperçu.');
        const item=entry, value=item.control.value;
        if(!value.trim())throw Error('Saisissez un texte pour cette visibilité.');
        return {value,expectedVisibility:item.visibility,title:labels[item.visibility],
          matches:()=>current()&&!switching&&entry===item&&item.control.value===value,
          received(){
            if(!this.matches())return;
            item.control.value='';
            restore.hidden=true;
            state.textContent='Envoi vérifié. La dernière saisie reste conservée sur ce poste.';
          }
        };
      },
      reset(){
        clearTimeout(timer);
        if(entry)entry.control.value='';
        entry=null;
        panel.replaceChildren(note('Rouvrez le ticket avec le profil actuel.'));
      }
    };
  }
  function changed(){
    if(!current()){
      closePreview();
      invalidate();
      reset();
    }
  }
  function reset(){
    detached=true;
    window.removeEventListener('pilot:identity-display',changed);
    for(const editor of editors.values())editor.reset();
    editors.clear();
  }
  ctx.signal?.addEventListener('abort',reset,{once:true});
  window.addEventListener('pilot:identity-display',changed);
  return {
    current,
    forKind(kind){
      if(!['followup','task'].includes(kind))return null;
      if(!editors.has(kind))editors.set(kind,make(kind));
      return editors.get(kind);
    },
    async flush(){
      for(const editor of editors.values())await editor.flush();
    },
    dispose(){
      ctx.signal?.removeEventListener('abort',reset);
      reset();
    }
  };
}
