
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
    if(data.verified!==true){
      box.replaceChildren(caption(data.reason||'Relevés à vérifier. Les changements ne peuvent pas être établis.','warning'));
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
