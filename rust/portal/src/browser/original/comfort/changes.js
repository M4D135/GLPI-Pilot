
import {collectionInstant} from './ticket-cache-ui.js';

function confirmedWindow(from,to){
  return collectionInstant(from)<collectionInstant(to);
}
export function verifiedPair(pair){
  return pair?.verified===true && pair.compatible===true && !pair.truncated &&
    confirmedWindow(pair.before?.capturedAt,pair.after?.capturedAt) &&
    [pair.before,pair.after].every(m=>m.complete===true&&!m.truncated);
}
export function inspectObservedTickets(ctx,source,openArchive) {
  const box=el('div',{class:'stack'});
  let active=0,modal;
  const categories={entered:'Entrées actives',reopened:'Réouvertures',resolved:'Résolutions ou clôtures',
    leftScope:'Sorties du relevé',unknown:'Statut à vérifier',other:'Autres changements'};
  async function page(offset,movement='') {
    const current=++active;
    const comparisonId=source().comparisonId;
    const data=await call(ctx,'history.changes',{view:'tickets',comparisonId,offset,limit:100,movement});
    if(current!==active||ctx.signal?.aborted||source()?.comparisonId!==comparisonId||!box.isConnected)return;
    if(data.verified!==true || !confirmedWindow(data.from,data.to) || data.truncated ||
       !Array.isArray(data.rows) || data.rows.some(row=>row.truncated || row.truncatedColumns?.length)){
      box.replaceChildren(caption(data.reason||'Évolution inconnue. Relevés à relire avant de conclure.','warning'));
      return;
    }
    const show=(phase,index)=>{
      if(source()?.comparisonId!==comparisonId)throw new Error('Choisissez à nouveau les relevés à comparer.');
      modal.close();
      return openArchive(source()[phase].id,index);
    };
    const changes=row=>{
      const details=el('div',{class:'stack'});
      for(const field of row.fields){
        const transition=row.previousRow==null?field.after:row.currentRow==null?field.before:
          (field.before||'Non renseigné')+' → '+(field.after||'Non renseigné');
        details.append(el('span',{text:field.label+' · '+transition}));
      }
      if(row.otherFields)details.append(caption(row.otherFields+' autre(s) champ(s) modifié(s)'));
      if(row.observedUnassignedAt)details.append(caption('Sans attribution observée le '+formatDate(row.observedUnassignedAt)));
      return details;
    };
    const counts=data.movements;
    const all=Object.values(counts).reduce((a,b)=>a+b,0);
    const stock=source().activeStock;
    const filter=(key,label,count)=>command(ctx,label+' · '+formatNumber(count),()=>page(0,key),
      {disabled:key===movement||count===0,attributes:{'aria-pressed':String(key===movement)}});
    const balance=stock ? [
      el('strong',{text:'File active · '+formatNumber(stock.before)+' au départ, '+formatNumber(stock.after)+' à la fin'}),
      caption('Entrées et réouvertures moins résolutions et sorties du relevé. Écart inexpliqué de '+number(stock.unexplained)+'.',
        stock.unexplained!==0?'warning':''),
      caption(number(stock.unknown)+' observation(s) sans statut reconnu sur les deux relevés.',stock.unknown?'warning':'')
    ] : [caption('File active indisponible. Les statuts ne sont pas établis.','warning')];
    box.replaceChildren(details('Comprendre les chiffres',
        caption(number(data.beforeRows)+' dossiers au départ et '+number(data.afterRows)+' à la fin. Les dossiers inchangés sont exclus de la liste des évolutions.'),
        caption('Un dossier est actif pour un statut GLPI de 1 à 4. Les statuts 5 et 6 indiquent une résolution ou une clôture. Un ticket modifié sur plusieurs champs compte une seule fois.'),
        ...balance),
      toolbar(filter('','Tous',all),...Object.entries(categories).map(([k,label])=>filter(k,label,counts[k]))),
      el('strong',{text:formatNumber(data.total)+' ticket(s) à examiner'}),
      caption('Du '+formatDate(data.from)+' au '+formatDate(data.to)+'. Une absence dans la liste ne prouve pas une clôture.'),
      table(data.rows,[{key:'ticketId',label:'Ticket'},{label:'Évolution',render:r=>el('span',{text:(categories[r.movement]||'À vérifier')+' · '+r.kind})},
        {label:'Changements observés',render:changes},
        {label:'Ouvrir',render:r=>toolbar(
          r.previousRow==null?null:command(ctx,'Avant',()=>show('before',r.previousRow)),
          r.currentRow==null?null:command(ctx,'Après',()=>show('after',r.currentRow)))
        }],{maxRows:100}),pager(ctx,data.total,data.offset,100,next=>page(next,movement)));
  }
  modal=dialog('Évolutions par ticket',box);
  const close=()=>modal.close();
  ctx.signal?.addEventListener('abort',close,{once:true});
  modal.element.addEventListener('pilot:closed',()=>{active++;ctx.signal?.removeEventListener('abort',close);},{once:true});
  return page(0).catch(e=>{close();throw e;});
}

// Playback is a local read of the aggregate report. Never infer a ticket
// status, a resolution or a transfer between two observed snapshots.
export function observedTimeline(data){
  if(!Array.isArray(data?.samples)||!data.samples.length)return null;
  const samples=data.samples.map(row=>({...row,ms:collectionInstant(row.at)}));
  if(samples.some((row,i)=>!Number.isFinite(row.ms)||(i&&row.ms<=samples[i-1].ms))){
    return caption('Les dates ne permettent pas de rejouer cette période.','warning');
  }
  const first=samples[0].ms,last=samples.at(-1).ms;
  const output=el('div',{class:'stack','aria-live':'polite','aria-atomic':'true'});
  const slider=el('input',{type:'range',min:String(first),max:String(last),step:'1',value:String(last),disabled:first===last,
    style:{width:'100%'},'aria-label':'Instant à examiner'});
  const clock=ms=>new Date(ms).toLocaleString('fr-FR',{dateStyle:'short',timeStyle:'medium'});
  const local=ms=>{
    const d=new Date(ms);
    return new Date(ms-d.getTimezoneOffset()*60000).toISOString().slice(0,19);
  };
  const time=el('input',{type:'datetime-local',step:'1','aria-label':'Choisir la date et l’heure de lecture'});
  const problem=caption('','warning');
  time.addEventListener('change',()=>{
    const chosen=Date.parse(time.value);
    const entered=time.value.length===16?time.value+':00':time.value;
    if(!Number.isFinite(chosen)||local(chosen)!==entered||chosen<first||chosen>last){
      problem.textContent='Choisissez un instant local valide entre le '+clock(first)+' et le '+clock(last)+'.';
      return;
    }
    // A repeated local time cannot select a unique instant. The slider
    // remains unambiguous because it uses the epoch, even across a fold.
    if([30,60,90,120].some(m=>[chosen+m*60000,chosen-m*60000].some(t=>local(t)===entered))){
      problem.textContent='Cette heure apparaît deux fois. Sélectionnez le relevé avec le curseur.';
      return;
    }
    show(chosen);
  });
  function show(ms){
    const row=samples.findLast(s=>s.ms<=ms);
    const next=samples.find(s=>s.ms>ms);
    problem.textContent='';time.value=local(ms);
    slider.value=String(ms);
    slider.setAttribute('aria-valuetext',clock(ms));
    const gap=ms>row.ms;
    const message=gap?'Dernière observation à '+clock(row.ms)+'. État inconnu entre cette collecte et celle du '+clock(next.ms)+'.':'Relevé observé à '+clock(row.ms)+'.';
    output.replaceChildren(el('strong',{text:'Instant choisi · '+clock(ms)}),caption(message,gap?'warning':''));
    if(row.verified!==true || row.truncated){
      output.append(caption('Relevé incomplet ou périmètre à vérifier. Aucun total déduit.','warning'));
      return;
    }
    output.append(caption(formatNumber(row.active)+' ticket(s) actif(s) sur '+formatNumber(row.total)+' observé(s). '+formatNumber(row.unknown)+' statut(s) inconnu(s).'));
    if(row.events){
      output.append(caption('Depuis le relevé précédent · '+formatNumber(row.events.moves)+' changement(s) de groupe, dont '+formatNumber(row.events.returns)+' retour(s) dans un groupe déjà observé.'));
      if(row.events.uncertain)output.append(caption(formatNumber(row.events.uncertain)+' parcours non attribuables.','warning'));
    }else if(row.ms!==first){
      output.append(caption('La continuité des relevés ou des groupes n’est pas établie.','warning'));
    }
  }
  const jump=direction=>{
    const current=Number(slider.value);
    const match=direction<0?samples.findLast(s=>s.ms<current):samples.find(s=>s.ms>current);
    if(match)show(match.ms);
  };
  slider.addEventListener('input',()=>show(Number(slider.value)));
  slider.addEventListener('keydown',e=>{
    if(!['ArrowLeft','ArrowRight','ArrowDown','ArrowUp'].includes(e.key))return;
    e.preventDefault();
    const sign=['ArrowLeft','ArrowDown'].includes(e.key)?-1:1;
    const step=e.shiftKey?3600000:60000;
    show(Math.max(first,Math.min(last,Number(slider.value)+sign*step)));
  });
  const result=details('Rejouer les relevés et voir les retours entre groupes',
    caption('Utilisez les flèches pour avancer ou reculer d’une minute. Maintenez Maj pour une heure.'),
    field('Date et heure du poste',time),problem,slider,toolbar(button('Relevé précédent',()=>jump(-1)),button('Relevé suivant',()=>jump(1))),output,
    caption('Un retour signifie qu’un ticket a changé de groupe puis est revenu dans un groupe observé plus tôt. Une absence ou une rupture interrompt le parcours.'));
  show(last);
  return result;
}
