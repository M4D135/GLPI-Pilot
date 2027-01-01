// DOM bindings for the Rust desk. Inactive panes are read-only. Only the active editor can move.
function mountPilotDesk(){
 const area=content.closest('.workspace'), heading=area.querySelector('.page-heading');
 const bar=el('div',{class:'gp-desk'}), menu=el('div',{class:'gp-menu'}), tabs=el('div',{class:'gp-tabs','aria-label':'Onglets ouverts'});
 const popup=el('section',{class:'gp-popup',hidden:true,'aria-label':'Options du bureau'});
 const hint=el('div',{class:'gp-hint',hidden:true});
 const readouts=new Map();
 const lead=el('span',{class:'gp-summary'}), selected=el('button',{type:'button',class:'gp-mark',text:'Sélection · 0'});
 const selection=()=>current==='records'&&model?.revision===state.session.revision?content.querySelector('[data-selected-count]')?.readSelection?.():null;
 const share=()=>{if(!blocked())return navigate('assistant',{useSelection:true})};
 selected.addEventListener('click',share);
 const scope=el('details',{class:'gp-scope',open:true},el('summary',{text:'Périmètre du relevé'}));
 const views=el('div',{class:'gp-views'});scope.append(views);navigation.before(scope);
 const safety=el('dialog',{class:'gp-lock','aria-label':'Affichage masqué'});
 const message=el('div',{class:'gp-message'});
 const updateCounts=()=>{
    if(!model)return;
    const visible=current==='records', total=content.querySelector('.tickets-record-grid')?.dataset.total;
    const count=visible?Number(content.querySelector('[data-selected-count]')?.dataset.selectedCount||0):0;
    selected.hidden=!visible;selected.textContent='Sélection · '+count;
    selected.disabled=!selection();
    selected.title=selected.disabled?'Pour ouvrir une sélection dans Relais, cochez de 1 à 10 tickets identifiables.':'Vérifier cette sélection avant de la partager avec Relais';
    selected.setAttribute('aria-label',selected.textContent+' · '+selected.title);
    lead.textContent=visible&&total!==undefined?total+' tickets · '+count+(count===1?' sélectionné':' sélectionnés'):sourceLabel.textContent;
    const select=content.querySelector('select[aria-label="Périmètre des tickets"]');
    views.replaceChildren();
    if(visible&&select){
       for(const item of select.options){
          const b=btn(item.textContent,()=>{if(select.value!==item.value){select.value=item.value;select.dispatchEvent(new Event('change',{bubbles:true}))}},
            {'aria-pressed':String(item.selected)});
          b.prepend(icon('ticket'));if(item.selected)b.append(el('span',{text:total||'0'}));views.append(b)
       }
    }else{
       for(const [id,glyph,label] of [['records','ticket','Tickets'],['interventions','calendar','Planning'],['pilot','chart','Supervision']]){
          if(title(id))views.append(action(glyph,label,()=>go(id)))
       }
    }
 };
 window.addEventListener('pilot:table-count',e=>{if(e.detail.revision===state.session.revision)queueMicrotask(updateCounts)});

 let model,serial=0,drag,previousFocus,suppress=false;
 const choices=()=>navigationModel(pages,state.settings.interface||{}).filter(p=>!['assistant','relais'].includes(p.id)).map(p=>p.id==='records'?{...p,icon:'ticket'}:p);
 const title=id=>{const label=choices().find(p=>p.id===id)?.label;return id==='records'&&label==='Rechercher'?'Tickets':label};
 const blocked=()=>changingContext||profileReloading||document.querySelector('dialog[open]')||content.hasAttribute('aria-busy');
 const btn=(text,action,attrs={})=>el('button',{type:'button',text,onClick:e=>{if(!suppress&&!blocked())action(e.currentTarget)},...attrs});
 function action(name,label,run,attrs={}){
   const b=btn(label,run,attrs);b.prepend(icon(name));return b
 }
 function tool(name,label,run,attrs={}){
   const b=action(name,'',run,{title:label,'aria-label':label,...attrs});b.classList.add('gp-tool');return b
 }
 function close(){popup.hidden=true;popup.replaceChildren();}
 function cancel(){
   if(drag?.moved){suppress=true;setTimeout(()=>suppress=false,0)}
   drag=null;hint.hidden=true;bar.querySelectorAll('.gp-insert').forEach(n=>n.classList.remove('gp-insert'))
 }
 function clear(expire=false){
   restoreTurn++;
   if(expire)floating.expire();else floating.backAll(true);
   context.hidden=true;context.textContent='';selected.hidden=true;lead.textContent='';views.replaceChildren();
   close();cancel();stopWidth();readouts.clear();serial++;model=null;tabs.replaceChildren();
   content.querySelectorAll(':scope>.gp-cell').forEach(n=>n.remove());
   delete content.dataset.split;delete content.dataset.index;
 }
 function snapshot(part){
   if(model?.revision!==state.session.revision||!['home','records','interventions','pilot'].includes(current))return;
   const page=part?content.querySelector('.gp-trio '+({list:'.tickets-list-pane',case:'.gp-case',events:'.gp-events'})[part]):content.querySelector(':scope>.page-content');
   if(!page)return;
   const texts=[];
   for(const node of page.querySelectorAll('h2,h3,h4,thead tr,tbody tr,.metric-label,.metric-value,.empty strong,.empty p,.badge,.caption,.card-heading strong,.notice,.calendar-heading,.tickets-journal-event,.tickets-source-facts>div,[role=status]')){
     if(texts.length>=14)break;
     if(node.closest('[hidden],[aria-hidden=true],dialog,form,[contenteditable=true]')||!node.getClientRects().length)continue;
     const text=node.innerText?.trim().replace(/\s+/g,' ').slice(0,128);
     if(text&&!texts.includes(text))texts.push(text)
   }
   if(part)return texts;
   if(!texts.length){
     const intro=choices().find(p=>p.id===current)?.description;
     if(intro)texts.push(intro)
   }
   readouts.set(current,texts);
 }
 async function send(request,focus){
   if(changingContext||profileReloading)return;
   if(['load','defaults'].includes(request.op))floating.backAll(true);
   close();
   const rev=state.session.revision, turn=++serial;
   try{
     const next=await sessionApi.call('pilot.desktop',{revision:rev,request});
     if(turn!==serial||rev!==state.session.revision||next.active!==current)return;
     model=next;render();
     if(next.windows)void restoreWindows(next.windows);
     if(['load','defaults'].includes(request.op)){
       for(const tab of readouts.keys())if(!next.tabs.includes(tab))readouts.delete(tab);
       content.querySelector('.gp-trio')?.dispatchEvent(new CustomEvent('pilot:ticket-layout',{detail:'trio'}))
     }
     if(['store','load'].includes(request.op))notify('Disposition '+request.slot+(request.op==='store'?' enregistrée.':' restaurée.'));
     if(focus)tabs.querySelector('[data-tab="'+focus+'"]')?.focus()
   }catch(e){if(turn===serial){if(model)sidebarWidth(model.frame.sidebar);notify(e.message,'danger')}}
 }
 const go=id=>{close();if(title(id)&&!blocked()&&!floating.focus(id)&&current!==id)return navigate(id)};
 const split=(mode,tab=current)=>{floating.back();return send({op:'split',mode,tab})};
 function show(anchor,items){
   if(!model)return;
   previousFocus=anchor;
   popup.replaceChildren(...items);popup.hidden=false;
   const r=anchor.getBoundingClientRect();
   popup.style.left=Math.max(6,Math.min(innerWidth-popup.offsetWidth-6,r.left))+'px';
   popup.style.top=Math.max(6,Math.min(innerHeight-popup.offsetHeight-6,r.bottom+4))+'px';
   popup.querySelector('button:not(:disabled)')?.focus({preventScroll:true})
 }
 function detachPart(e){
   if(!blocked()&&model?.available&&current==='records'&&e.target.matches('.gp-trio')&&['list','case','events'].includes(e.detail))project('detach',e.detail)
 }
 async function project(op,part){
   close();
   if(op==='detach'&&!part)snapshot();
   const lines=part?snapshot(part):readouts.get(current);
   if(op==='detach'&&!lines?.length){notify('Aucun aperçu disponible dans ce volet.');return}
   const request=op==='detach'?{op,tab:current,lines}:{op};
   try{
     const answer=await sessionApi.call('pilot.desktop',{revision:state.session.revision,request});
     if(answer.detached)notify('Aperçu ouvert dans une fenêtre en lecture seule.');
     if(answer.attached)notify('La fenêtre de lecture est fermée.');
   }catch(e){notify(e.message,'danger')}
 }
 function configure(frame){return send({op:'configure',frame})}
 function customize(anchor){
   const f=model.frame;
   if(popup.contains(anchor))anchor=menu.querySelector('.gp-arrange');
   const field=(label,key,min,max,step=1)=>{
     const n=el('input',{type:'number',name:key,min,max,step,value:f[key],required:true});
     return el('label',{},label,n)
   };
   const rows=el('select',{name:'rows'},...Array.from({length:33},(_,i)=>24+i).map(n=>el('option',{value:n,text:n+' px',selected:n===f.rows})));
   const choice=(name,entries,value)=>el('select',{name},...entries.map(([key,text])=>el('option',{value:key,text,selected:key===value})));
   const side=choice('side',[['left','Gauche'],['right','Droite']],f.right?'right':'left');
   const style=choice('titles',[['both','Icône et titre'],['icons','Icônes'],['text','Titres']],f.titles);
   const names={list:'Tickets',case:'Fiche',events:'Suivi'};
   const layout=el('select',{name:'panes'});
   for(const a of Object.keys(names))for(const b of Object.keys(names)){
     if(a===b)continue;
     const order=[a,b,...Object.keys(names).filter(k=>k!==a&&k!==b)];
     layout.append(el('option',{value:order.join(','),text:order.map(k=>names[k]).join(' · '),selected:order.join(',')===f.panes.join(',')}))
   }
   const slots=el('div',{class:'gp-slots'});
   for(const slot of [1,2,3]){
     const used=model.slots[slot-1];
     slots.append(el('div',{},
       el('button',{type:'submit',text:(used?'Remplacer ':'Sauver ')+slot,dataset:{slot}}),
       btn('Charger '+slot,()=>send({op:'load',slot}),{disabled:!used,dataset:{load:slot}})))
   }
   const form=el('form',{class:'gp-form'},
     el('strong',{text:'Personnaliser le bureau'}),
     el('label',{},'Gauche · haut droit · bas droit',layout),
     field('Largeur à gauche (%)','x',35,65),
     field('Hauteur en haut à droite (%)','y',35,65),
     el('label',{},'Côté du menu',side),
     field('Menu latéral (px)','sidebar',160,440),
     el('label',{},'Onglets',style),
     el('label',{},'Hauteur des lignes',rows),
     el('button',{type:'submit',text:'Enregistrer',class:'gp-save'}),
     el('strong',{text:'Dispositions locales'}),slots,
     btn('Rétablir le bureau standard',()=>send({op:'defaults'})),
     btn('Annuler',close)
   );
   form.addEventListener('submit',e=>{
     e.preventDefault();if(blocked())return;
     const val=k=>Number(form.elements.namedItem(k).value);
     const slot=Number(e.submitter?.dataset.slot);
     const frame={right:side.value==='right',titles:style.value,x:val('x'),y:val('y'),sidebar:val('sidebar'),rows:val('rows'),panes:layout.value.split(',')};
     if(slot)send({op:'store',slot,frame});else configure(frame)
   });
   show(anchor,[form]);layout.focus()
 }
 function configurePart(e){
   if(model&&!blocked()&&e.currentTarget.contains(e.target)&&e.currentTarget.isConnected)configure({...model.frame,...e.detail})
 }
 function windowAction(tab=current){
   return floating.active(tab)?action('copy','Rattacher la fenêtre',()=>{close();floating.back(tab)}):
     action('external','Détacher dans une fenêtre interactive',()=>floating.open(),{title:'Alt + Maj + D',dataset:{interactive:current}})
 }
 let restoreTurn=0;
 const nativeWindows=(request,revision=state.session.revision)=>sessionApi.call('pilot.desktop',{revision,request});
 async function saveWindows(){
   close();
   try{
     if((await nativeWindows({op:'saveWindows'}))?.saved)notify('Position des fenêtres enregistrée sur ce poste.')
   }catch(e){notify(e.message,'danger')}
 }
 async function restoreWindows(plan){
   const rev=state.session.revision, turn=++restoreTurn;
   const cancelled=()=>turn!==restoreTurn||state.session.revision!==rev||changingContext||profileReloading||
      document.querySelector('dialog[open]')||dirtyEditor||startupCollectionRunning;
   const stop=()=>{if(turn===restoreTurn)restoreTurn++};
   const ready=async test=>{
     const start=performance.now();
     while(!cancelled()&&performance.now()-start<10000){
       if(test())return true;
       await new Promise(resolve=>setTimeout(resolve,40))
     }
     return false
   };
   const valid=id=>!!title(id)&&registry.has(id);
   const visit=async id=>{
     if(cancelled()||!valid(id))return false;
     if(current!==id)await navigate(id);
     return ready(()=>current===id&&model?.active===id&&!blocked())
   };
   for(const event of ['pointerdown','keydown'])window.addEventListener(event,stop,true);
   try{
     const ids=plan.tabs.filter(valid).sort((a,b)=>Number(a===plan.active)-Number(b===plan.active));
     for(const id of ids){
       if(!await visit(id))break;
       const request=await nativeWindows({op:'reopen',tab:id},rev);
       if(cancelled()||request?.tab!==id||current!==id)break;
       floating.open(true);
       if(!await ready(()=>floating.mounted(id)))break
     }
     if(!cancelled()&&valid(plan.active)&&!floating.active(plan.active))await visit(plan.active);
     if(!cancelled()&&ids.some(id=>!floating.mounted(id)))notify('Certaines fenêtres restent dans le bureau.','info')
   }catch(e){if(!cancelled())notify(e.message,'danger')}
   finally{
     for(const event of ['pointerdown','keydown'])window.removeEventListener(event,stop,true);
     if(state.session.revision===rev)await nativeWindows({op:'endRestore'},rev).catch(()=>{})
   }
 }
 function arrange(anchor){
   const trio=content.querySelector('.gp-trio');
   const layout=detail=>{close();trio.dispatchEvent(new CustomEvent('pilot:ticket-layout',{detail}))};
   const list=model.modes.map(([mode,label,count])=>btn(label,()=>split(mode),{disabled:count>1&&count>model.available,dataset:{place:mode}}));
   show(anchor,[...(trio?[btn('Trio · tickets, fiche et suivi',()=>layout('trio')),btn('Agrandir le volet actif',()=>layout('zoom'))]:[]),el('strong',{text:'Répartir la section active'}),el('div',{class:'gp-choices'},...list),
     action('settings','Personnaliser le bureau…',customize),
     ...(selection()?[btn('Ouvrir la sélection dans Relais',()=>{close();return share()})]:[]),
     windowAction(),
     ...(window.chrome?.webview?[action('copy','Enregistrer la position des fenêtres',saveWindows,{dataset:{saveWindows:'1'}})]:[]),
     ...(floating.count()?[action('copy','Tout rattacher ('+floating.count()+')',()=>{close();floating.backAll()})]:[]),
     action('external','Détacher en lecture seule',()=>project('detach'),{disabled:!model.available}),
     action('copy','Fermer la fenêtre de lecture',()=>project('attach')),
     btn('Annuler le placement',()=>send({op:'undo'}),{disabled:!model.undo}),
     el('small',{text:model.available<2?'Visitez au moins deux espaces de travail. Données et Réglages restent seuls.':'Premier clic pour activer un volet. Les aperçus restent en lecture seule.'})])
 }
 function options(anchor,tab){
   const pinned=model.pins.includes(tab);
   show(anchor,[el('strong',{text:title(tab)}),action('star',pinned?'Désépingler':'Épingler',()=>send({op:'pin',tab},tab)),
    ...(['home','records','pilot','interventions'].includes(tab)&&model.available>1?[
     btn('Placer à gauche',()=>split('left',tab)),btn('Placer à droite',()=>split('right',tab))]:[]),
    btn('Déplacer au début',()=>send({op:'move',tab,to:0},tab),{disabled:model.tabs[0]===tab}),
    btn('Déplacer à la fin',()=>send({op:'move',tab,to:model.tabs.length-1},tab),{disabled:model.tabs.at(-1)===tab}),
    ...(tab===current||floating.active(tab)?[windowAction(tab)]:[]),
    ...(tab===current&&model.available?[action('external','Détacher en lecture seule',()=>project('detach'))]:[]),
    action('close','Fermer cet onglet',async()=>{
      if(tab===current){const next=model.tabs.find(t=>t!==tab&&title(t));if(!next)return;floating.back(next,null,true);await go(next)}
      if(current!==tab){
        try{await floating.dispose(tab)}catch(e){notify(e.message,'danger');return}
        readouts.delete(tab);await send({op:'close',tab})}
    },{disabled:pinned||model.tabs.length===1})])
 }
 function render(){
   const {layout,pins,frame}=model, open=model.tabs.filter(title);updateCounts();
   sidebarWidth(frame.sidebar);
   shell.style.setProperty('--gp-rows',frame.rows+'px');
   shell.dataset.sidebar=frame.right?'right':'left';
   tabs.dataset.titles=frame.titles;
   floating.applyFrame(frame);content.pilotFrame=frame;
   content.dispatchEvent(new CustomEvent('pilot:frame',{detail:frame}));
   if(current==='records'&&pageTitle.textContent==='Rechercher')pageTitle.textContent='Tickets';
   const target=content.querySelector('.tickets-workspace.has-detail .tickets-path-title');
   if(target){context.textContent=target.textContent;context.hidden=false}
   const records=navigation.querySelector('[data-page="records"] .nav-label');
   if(records?.textContent==='Rechercher')records.textContent='Tickets';
   menu.replaceChildren(...choices().map(p=>btn(title(p.id),()=>go(p.id))),btn('Répartir',arrange,{class:'gp-arrange'}));
   menu.querySelector('.gp-arrange').prepend(icon('panel'));
   tabs.replaceChildren(...open.map(tab=>{
     const select=btn(title(tab),()=>go(tab),{title:'Glisser pour déplacer ou maintenir Alt et utiliser les flèches',dataset:{tab},'aria-current':current===tab?'page':undefined});
     const meta=choices().find(p=>p.id===tab);
     select.setAttribute('aria-label',title(tab));
     select.title=title(tab)+' · '+select.title;
     select.replaceChildren(icon(meta?.icon||'layers'),el('span',{text:title(tab)}));
     select.addEventListener('keydown',e=>{
       const i=open.indexOf(tab),j=({ArrowLeft:i-1,ArrowRight:i+1,Home:0,End:open.length-1})[e.key];
       if(j===undefined||blocked())return;
       e.preventDefault();if(!open[j])return;
       if(e.altKey)send({op:'move',tab,to:model.tabs.indexOf(open[j])},tab);
       else tabs.querySelector('[data-tab="'+open[j]+'"]').focus()
     });
     const more=tool(pins.includes(tab)?'star':'down','Options de l’onglet '+title(tab),b=>options(b,tab),{'aria-haspopup':'true'});
     return el('span',{class:'gp-tab',onContextmenu:e=>{e.preventDefault();if(!blocked())options(more,tab)}},select,more);
   }),tool('plus','Ouvrir une section',a=>show(a,choices().map(p=>action(p.icon||'panel',title(p.id),()=>go(p.id))))));
   floating.paint();
   content.querySelectorAll(':scope>.gp-cell').forEach(n=>n.remove());
   delete content.dataset.split;delete content.dataset.index;
   if(!layout.mode||!layout.panes.every(title)||!layout.panes.includes(current))return;
   content.dataset.split=layout.mode;content.dataset.index=String(layout.panes.indexOf(current));
   for(const [i,tab] of layout.panes.entries()){
     const label=action(choices().find(p=>p.id===tab)?.icon||'panel',title(tab),()=>go(tab),{dataset:{tab}});
     const head=el('div',{class:'gp-head'},label,tool('copy','Réunir les sections',()=>split('full')));
     const cell=el('section',{class:'gp-cell',dataset:{index:String(i)}},head);
     if(tab===current)cell.classList.add('gp-live');
     else{
       const preview=el('div',{class:'gp-copy',inert:true},el('small',{text:'Aperçu en lecture seule'}),
         ...(readouts.get(tab)||[]).map(text=>el('p',{text})));
       cell.append(preview,btn('',()=>go(tab),{class:'gp-activate','aria-label':'Activer '+title(tab)}))
     }
     content.append(cell);
   }
 }
 function startDrag(e){
   const b=e.target.closest('[data-tab]');
   if(b&&e.button===0&&!blocked())drag={tab:b.dataset.tab,x:e.clientX,y:e.clientY,id:e.pointerId};
 }
 function move(e){
   if(!drag||drag.id!==e.pointerId)return;
   if(!drag.moved&&Math.hypot(e.clientX-drag.x,e.clientY-drag.y)<7)return;
   if(!drag.moved)bar.setPointerCapture?.(e.pointerId);
   drag.moved=true;
   const x=e.clientX,y=e.clientY;
   const over=document.elementFromPoint(x,y)?.closest('.gp-tab');
   bar.querySelectorAll('.gp-insert').forEach(n=>n.classList.remove('gp-insert'));
   over?.classList.add('gp-insert');
   drag.to=over?model.tabs.indexOf(over.querySelector('[data-tab]').dataset.tab):-1;
   drag.mode=over?'':y<36?'full':x<48?'left':x>innerWidth-48?'right':y>innerHeight-48?'bottom':y<heading.getBoundingClientRect().bottom?'top':'';
   hint.hidden=!drag.mode;hint.dataset.drop=drag.mode;
   hint.textContent=model.modes.find(([m])=>m===drag.mode)?.[1]||'';
 }
 function end(e){
   if(!drag||drag.id!==e.pointerId)return;
   const {tab,to,mode,moved}=drag;cancel();if(!moved||blocked())return;
   if(tab===current&&(e.clientX<0||e.clientY<0||e.clientX>=innerWidth||e.clientY>=innerHeight)){
     floating.open();return
   }
   if(to>=0)send({op:'move',tab,to},tab);else if(mode)split(mode,tab)
 }
 const shell=area.closest('.shell'), sidebar=shell.querySelector('.sidebar');
 const floating=tabWindow({shell,area,tabs,caption:title,close,
   index:id=>model.tabs.indexOf(id),visit:()=>send({op:'visit',tab:current}),
   bindContent(node){
     node.addEventListener('pointerdown',startDrag);
     node.addEventListener('pilot:detach',detachPart);
     node.addEventListener('pilot:configure',configurePart)
   },
   allowed:()=>!blocked()&&model?.revision===state.session.revision&&model.active===current&&!!title(current),
   move:(tab,to)=>{if(to>=0)send({op:'move',tab,to},tab)}
 });
 const handle=el('div',{class:'gp-side-handle',role:'separator',tabIndex:0,'aria-label':'Largeur du menu',
     'aria-orientation':'vertical','aria-valuemin':'160','aria-valuemax':'440'});
 sidebar.append(handle);
 let sliding;
 function sidebarWidth(px){
    const value=Math.round(Math.max(160,Math.min(440,px)));
    shell.style.setProperty('--gp-sidebar',value+'px');
    handle.setAttribute('aria-valuenow',value);
    return value
 }
 function finishWidth(value){
    sliding=null;
    if(model&&!blocked())configure({...model.frame,sidebar:sidebarWidth(value)})
 }
 handle.addEventListener('keydown',e=>{
    if(!model||blocked())return;
    const sign=model.frame.right?-1:1, px=Number(handle.getAttribute('aria-valuenow'));
    const next=({ArrowLeft:px-sign*8,ArrowRight:px+sign*8,Home:160,End:440,Enter:214})[e.key];
    if(next===undefined)return;
    e.preventDefault();e.stopPropagation();finishWidth(next)
 });
 handle.addEventListener('pointerdown',e=>{
    if(!model||e.button!==0||blocked())return;
    handle.setPointerCapture(e.pointerId);
    sliding={id:e.pointerId,x:e.clientX,frame:model.frame}
 });
 handle.addEventListener('pointermove',e=>{
    if(sliding?.id!==e.pointerId)return;
    const {x,frame}=sliding;
    sidebarWidth(frame.sidebar+(e.clientX-x)*(frame.right?-1:1))
 });
 handle.addEventListener('pointerup',e=>{
    if(sliding?.id===e.pointerId)finishWidth(Number(handle.getAttribute('aria-valuenow')))
 });
 function stopWidth(){if(sliding){sidebarWidth(sliding.frame.sidebar);sliding=null}}
 handle.addEventListener('lostpointercapture',stopWidth);
 handle.addEventListener('dblclick',()=>finishWidth(214));
 bar.append(menu,tabs);heading.before(bar);document.body.append(popup,hint);
 const actions=root.querySelector('.top-actions'),searchButton=actions.querySelector('.search-command');
 const context=el('span',{class:'gp-context',hidden:true});
 actions.prepend(searchButton,context,selected);
 message.append(lead,btn('Masquer',()=>{
   clear();safety.showModal();
   sessionApi.call('pilot.desktop',{revision:state.session.revision,request:{op:'reset'}}).catch(()=>notify('Vérifiez la liaison après le masquage.','danger'))
 }));
 safety.addEventListener('cancel',e=>e.preventDefault());
 safety.append(el('h2',{text:'Affichage masqué'}),el('p',{text:'La session GLPI reste ouverte sur ce poste.'}),
   el('button',{type:'button',text:'Afficher le bureau',onClick:()=>{safety.close();send({op:'visit',tab:current})}}));
 document.body.append(safety);
 root.querySelector('.statusbar').prepend(message);
 document.documentElement.classList.add('gp-standard');
 bar.addEventListener('pointerdown',startDrag);
 window.addEventListener('pointermove',move);window.addEventListener('pointerup',end);
 window.addEventListener('pointercancel',cancel);window.addEventListener('blur',()=>{cancel();stopWidth();close()});
 document.addEventListener('pointerdown',e=>{if(!popup.contains(e.target))close()},true);
 document.addEventListener('keydown',e=>{if(e.key==='Escape'&&sliding){e.preventDefault();stopWidth()}else if(e.key==='Escape'&&(drag||!popup.hidden)){
   e.preventDefault();e.stopImmediatePropagation();cancel();close();previousFocus?.focus()
 }else if(e.altKey&&model&&!blocked()){
   const key=e.key.toLowerCase();
   if(key==='p'){e.preventDefault();customize(menu.querySelector('.gp-arrange'))}
   if(key==='d'&&e.shiftKey&&!e.ctrlKey&&!e.metaKey&&!e.repeat){e.preventDefault();floating.open();return}
   if(key==='d'&&!e.shiftKey&&model.available&&!e.target.closest?.('input,textarea,select,[contenteditable=true]')){e.preventDefault();project('detach')}
   if(key==='m'){e.preventDefault();arrange(menu.querySelector('.gp-arrange'))}
   if(key==='r'&&(floating.count()||model.layout.mode)){e.preventDefault();floating.backAll();if(model.layout.mode)split('full')}
   if(key==='z'&&model.undo&&!content.querySelector('.gp-trio')){e.preventDefault();send({op:'undo'})}
 }},true);
 return {selection,snapshot,clear,floating,visit:()=>send({op:'visit',tab:current})}
}
