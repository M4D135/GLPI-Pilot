import {el,button,toolbar,dialog,badge,icon,formatDate,formatNumber,replaceChildren} from '../ui.js';

const plural=(count,one,many)=>`${formatNumber(count)} ${count>1?many:one}`;
const size=bytes=>bytes>=1048576?`${formatNumber(bytes/1048576,{maximumFractionDigits:1})} Mo`:`${formatNumber(Math.max(1,bytes/1024),{maximumFractionDigits:0})} Ko`;
// The copies made before each version, and the way back from them.
export async function mountBackups(host,{call,notify}){
 let state=await call('backup.list');
 const list=el('div',{class:'backup-list'}),notice=el('div');
 host.append(el('section',{class:'card backup-card'},el('h2',{text:'Sauvegardes de ce poste'}),
  el('p',{class:'help',text:`Vos interventions, notes et réglages sont copiés avant chaque nouvelle version. Les ${state.maximum} copies les plus récentes sont gardées. Les tickets n’y sont pas : ils se relisent dans GLPI. Aucun mot de passe n’y figure.`}),
  notice,toolbar(button('Sauvegarder maintenant',async()=>{const made=await call('backup.create');state=made.state;draw();notify(made.message);},{icon:'download'})),list));
 function draw(){
  replaceChildren(notice,!state.upToDate?el('div',{class:'notice warning',text:'La copie faite avant cette version est incomplète. Lancez une sauvegarde.'}):null,
   state.refused?el('div',{class:'notice warning',text:'La dernière reprise des réglages n’a pas abouti. Choisissez une autre sauvegarde.'}):null,
   state.requested?el('div',{class:'notice info',text:'Les réglages choisis seront repris à la prochaine ouverture de l’application.'}):null);
  replaceChildren(list,...(state.copies||[]).map(copy=>el('div',{class:'backup-row'},icon('layers'),el('div',{},el('strong',{text:formatDate(copy.createdAt)}),
   el('small',{text:copy.readable?[copy.previousVersion?`Version ${copy.previousVersion}`:'',copy.hasWorkspace?'interventions et réglages':'réglages seulement',size(copy.bytes)].filter(Boolean).join(' · '):'Copie illisible'})),
   copy.readable?button('Reprendre…',()=>open(copy)):badge('Illisible','warning'))),!state.copies?.length?el('p',{class:'help',text:'Aucune sauvegarde pour l’instant.'}):null);
 }
 async function open(copy){
  const preview=await call('backup.preview',{name:copy.name});
  const group=(label,help,rows,count,checked,disabled=false)=>{
   const check=el('input',{type:'checkbox',checked:checked&&count>0,disabled:disabled||count===0});
   return{check,node:el('div',{class:'backup-group'},el('label',{},check,el('strong',{text:label})),el('small',{text:count?help:'Rien à reprendre'}),
    count?el('details',{},el('summary',{text:'Voir'}),el('ul',{},...rows.map(row=>el('li',{text:row.title})),count>rows.length?el('li',{text:`et ${formatNumber(count-rows.length)} de plus`}):null)):null)};
  };
  const missing=group(plural(preview.missing,'élément absent d’ici','éléments absents d’ici'),'Ils reviennent tels qu’ils étaient.',preview.missingRows,preview.missing,true);
  const deleted=group(plural(preview.deleted,'élément supprimé depuis','éléments supprimés depuis'),'À cocher pour les faire revenir.',preview.deletedRows,preview.deleted,false);
  const changed=group(plural(preview.changed,'élément modifié depuis','éléments modifiés depuis'),'À cocher pour revenir à l’ancien état. Le travail fait depuis sera remplacé.',preview.changedRows,preview.changed,false);
  const settings=el('input',{type:'checkbox'});
  dialog('Reprendre la sauvegarde du '+formatDate(copy.createdAt),el('div',{class:'stack backup-preview'},
   preview.hasWorkspace?[el('p',{text:`${plural(preview.same,'élément est identique','éléments sont identiques')} ici.`}),missing.node,deleted.node,changed.node,
    preview.unknown?el('p',{class:'notice warning',text:`${plural(preview.unknown,'élément illisible','éléments illisibles')} par cette version : rien n’en est repris, la sauvegarde les garde.`}):null,
    preview.newer?el('p',{class:'notice info',text:preview.newer>1?`${formatNumber(preview.newer)} éléments ont été modifiés par une version plus récente : ils restent comme ils sont.`:'Un élément a été modifié par une version plus récente : il reste comme il est.'}):null]:el('p',{text:'Cette copie contient seulement des réglages.'}),
   preview.hasSettings?el('div',{class:'backup-group'},el('label',{},settings,el('strong',{text:'Les réglages et les notes personnelles'})),el('small',{text:'Repris à la prochaine ouverture. L’état actuel est sauvegardé avant.'})):null),
   [{label:'Annuler',action:close=>close()},{label:'Reprendre',primary:true,action:async close=>{
    let done={restored:0,left:0};const wanted=missing.check.checked||deleted.check.checked||changed.check.checked;
    if(!wanted&&!settings.checked){notify('Cochez ce que vous voulez reprendre.','info');return;}
    if(wanted)done=await call('backup.restore',{name:copy.name,missing:missing.check.checked,deleted:deleted.check.checked,changed:changed.check.checked,confirmed:true});
    if(settings.checked){state=await call('backup.settings',{name:copy.name,confirmed:true});draw();}
    close();notify([wanted?plural(done.restored,'élément repris','éléments repris'):'',done.left?plural(done.left,'élément modifié entre-temps, laissé tel quel','éléments modifiés entre-temps, laissés tels quels'):'',settings.checked?'réglages repris à la prochaine ouverture':''].filter(Boolean).join(' · ')+'.');
   }}]);
 }
 draw();
}
