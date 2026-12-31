
// Local reading aids. The app supplies the profile, the current verified list
// and the row fingerprint. Never copy a ticket message into the question.
import {permitsDesk as guidePermitted} from '../command-palette.js';
export async function pilotReadingGuide(ctx,ticket,stopped) {
  const session=ctx.state.session, revision=session?.revision, source=session?.source;
  const owner=ctx.state.settings?.dashboard?.personalTechnician, role=session?.profile?.active;
  const id=Number(ticket.personal.id);
  const local=guidePermitted(session) && owner?.trim() && Number.isSafeInteger(id) && id>0;
  let stored=null, marker=null, issue='', busy=false;
  function active() {
    const s=ctx.state.session;
    return !stopped() && !ctx.signal?.aborted && s?.revision===revision && s?.source===source &&
      s?.profile?.active===role && owner===ctx.state.settings?.dashboard?.personalTechnician;
  }
  async function draft(verb,params={}) {
    if(!local||!active())throw new Error('Le dossier a changé.');
    const answer=await call(ctx,'pilot.draft',{action:'marker.'+verb,revision,
      payload:{ticket:id,visibility:'private',...params}});
    if(!active())throw new Error('Le dossier a changé.');
    return answer;
  }
  if(local){
    try{
      stored=await draft('load');
      if(stored){
        marker=JSON.parse(stored.text);
        if(!/^[a-f0-9]{64}$/.test(marker?.mark)||typeof marker.section!=='string'||
            typeof marker.question!=='string'||!Number.isSafeInteger(stored.version)) throw Error();
      }
    }catch{marker=null;issue='Repère local indisponible. Rouvrez la fiche avant de le modifier.';}
  }
  const filters=resumeAnchor=>marker?{anchorSection:marker.section,anchorMark:marker.mark,resumeAnchor}:{};
  async function update(next,refresh) {
    if(busy||!active())return;
    busy=true;
    try {
      const expected=stored?.version??0;
      if(next) {
        stored=await draft('save',{expected,text:JSON.stringify(next),start:0,end:0});
      }else{
        await draft('delete',{expected});stored=null;
      }
      marker=next;
      await refresh();
    } finally {busy=false;}
  }
  function decorate(item,row,result,refresh){
    if(row.quietDays>0)item.prepend(note(row.quietDays+' jour(s) entier(s) sans autre suivi ou solution publics observés avant cet échange.'));
    if(!local||issue||!row.publicMark)return;
    const here=result.guide?.anchor===row.index;
    const edit=button(here?'Modifier la question':'Poser un repère',()=>{
      if(!active())return;
      const question=input(here?marker.question:'',{maxLength:500,placeholder:'Question à poser au prochain appel'});
      const body=el('div',{class:'stack'},field('Question privée',question),
        note(marker&&!here?'Ce repère remplacera votre point de reprise pour ce ticket.':'Conservée sur ce poste, hors des réponses GLPI.'));
      const modal=dialog('Reprendre l’appel · #'+id,body,[
        {label:'Annuler',action:close=>close()},
        {label:'Conserver',primary:true,action:async close=>{
          if(busy||!question.value.trim()){question.focus();return;}
          if(!active()||!item.isConnected){close();return;}
          await update({section:result.key,mark:row.publicMark,question:question.value.trim()},refresh);
          close();
        }}]);
      ctx.signal?.addEventListener('abort',()=>modal.close(),{once:true});
      question.focus();
    });
    edit.addEventListener('click',e=>e.stopPropagation());
    item.append(edit);
  }
  function bar(result,jump,refresh) {
    const g=result.guide;
    if(!g)return null;
    const pieces=[];
    if(Number.isSafeInteger(g.last))pieces.push(button(g.complete?'Dernier message public':'Dernier public repéré dans cette sélection',
      run(ctx,()=>jump(g.last,result.readAt))));
    if(g.partial)pieces.push(note('Vue limitée aux échanges publics identifiés. Intervalles non calculés.'));
    if(issue)pieces.push(note(issue));
    if(marker){
      const linked=Number.isSafeInteger(g.anchor);
      pieces.push(linked?button('Reprendre l’appel',run(ctx,()=>jump(g.anchor,result.readAt))):
        badge('Repère non retrouvé ou ambigu dans cette sélection','warning'),
        note('Question privée · '+marker.question),
        button('Retirer le repère',run(ctx,async()=>{
          if(await confirm('Retirer ce repère ?', 'La question privée sera aussi supprimée.','Retirer')&&active())
            await update(null,refresh);
        })));
    }
    return pieces.length?toolbar(...pieces):null;
  }
  return {active,filters,decorate,bar,section:marker?.section};
}
