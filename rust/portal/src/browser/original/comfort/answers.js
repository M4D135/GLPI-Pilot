
// Audience is a constraint on the form, never a request to change GLPI.
// Each switch creates a fresh DOM control, including its undo history.
function actionWriters(ctx,ticket,active,invalidate,locked,closePreview) {
  const editors=new Map();
  const number=Number(ticket.personal.id), key=ticket.personal.key;
  const {revision,source}=ctx.state.session;
  const role=ctx.state.session.profile?.active;
  const owner=ctx.state.settings?.dashboard?.personalTechnician;
  function reading(at) {
    const ms=Date.parse(at), age=Date.now()-ms;
    if(!Number.isFinite(ms)||age<0)return 'Date de lecture non vérifiable.';
    const minutes=Math.floor(age/60000);
    return 'Lecture du '+date(at)+' · '+(minutes<1?'à l’instant':minutes<60?'il y a '+minutes+' min':
      minutes<1440?'il y a '+Math.floor(minutes/60)+' h':'il y a '+Math.floor(minutes/1440)+' j')+'.';
  }
  const distribution='Destinataires des notifications non communiqués par GLPI.';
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
    const summary=el('p',{class:'work-note'});
    const feedback=el('div',{class:'stack','aria-live':'polite'});
    function status(){
      summary.textContent=reading(ticket.cache?.readAt||ticket.readAt)+' Visibilité à vérifier sur le formulaire. '+distribution;
    }
    status();
    let reviewId=0;
    async function review(item,required){
      if(!item||item!==entry||!current())return false;
      const value=item.control.value,seq=++reviewId;
      const r=await call(ctx,'pilot.review',{text:value,revision});
      if(!current()||item!==entry||seq!==reviewId||value!==item.control.value||switching)return false;
      if(!Array.isArray(r?.fields)||!Array.isArray(r?.tips)||typeof r.missingAttachment!=='boolean')throw Error('Relecture indisponible.');
      feedback.replaceChildren();
      if(r.fields.length){
        let index=-1;
        const caption=note('');
        const next=()=>{
          if(!current()||item!==entry||seq!==reviewId||value!==item.control.value)return;
          index=(index+1)%r.fields.length;
          const {label,start,end}=r.fields[index];
          caption.textContent='Champ '+(index+1)+' sur '+r.fields.length+' · '+label;
          item.control.focus();item.control.setSelectionRange(start,end);
        };
        feedback.append(caption,button('Champ suivant',next));
        next();
      }
      item.missing=r.missingAttachment;
      if(item.missing)feedback.append(note('Une pièce est annoncée. Aucun fichier sélectionné. Ajoutez-la dans GLPI ou corrigez le texte.'));
      if(!required){
        for(const tip of r.tips.slice(0,3))feedback.append(note(tip));
        if(!feedback.childElementCount)feedback.append(note('Aucune difficulté repérée par la relecture locale.'));
      }
      return !r.fields.length;
    }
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
      invalidate();reviewId++;feedback.replaceChildren();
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
        entry=item;reviewId++;feedback.replaceChildren();status();
        panel.dataset.visibility=mode;
        title.textContent=labels[mode]+' · Ticket #'+number;
        for(const toggle of switches)toggle.setAttribute('aria-pressed',String(toggle.dataset.audience===mode));
        function changed(content) {
          if(item!==entry||!current()||switching)return;
          if(content){invalidate();reviewId++;feedback.replaceChildren();item.missing=false;status();}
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
        const template=button('Ajouter un rendez-vous',()=>{
          if(locked()||switching||!current()||item!==entry)return;
          const addition=(control.value?'\n':'')+'Intervention prévue le {{date prévue}} sur {{poste}}.';
          if(control.value.length+addition.length>20000){state.textContent='Texte trop long pour cet ajout.';return;}
          control.setRangeText(addition,control.value.length,control.value.length,'end');
          changed(true);control.focus();
        });
        const proof=button('Relire localement',run(ctx,async()=>{
          if(!locked()&&!switching)await review(item,false);
        }));
        area.replaceChildren(field(labels[mode],control),restore,toolbar(template,proof),feedback);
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
    panel.append(title,toolbar(...switches),summary,area,state);
    return {
      panel,flush,
      input(){
        if(!current()||switching||!entry)throw Error('Choisissez une visibilité avant de préparer cet aperçu.');
        const item=entry, value=item.control.value;
        if(!value.trim())throw Error('Saisissez un texte pour cette visibilité.');
        return {value,expectedVisibility:item.visibility,title:labels[item.visibility],
          review:()=>review(item,true),
          verified(result){
            return [note('Fiche relue avant confirmation. '+reading(result.verifiedReadAt)+' '+distribution),
              ...(item.missing?[note('Pièce annoncée sans fichier. Aucun fichier ne sera joint à cette réponse.')]:[])];
          },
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
