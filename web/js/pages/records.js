import {el,button,card,toolbar,empty,badge,form,table,dialog,input,select,field,confirm,formatNumber,formatDate,extractionNotice,isSimulation} from '../ui.js';
import {importLocalTestFile,localFileTestHelp} from '../local-file-test.js';
import {workspaceContextKey,currentScope,rememberScope} from '../work-context.js';
import {chooseWorkspaceTeams,chooseWorkspaceTechnicians} from '../workspace-scope.js';
import {teamScopeCatalog,teamScopeSelection} from '../team-scope.js';
import {publishTicketSearch,ticketToolNavigation,searchToolParams,ticketSearchContext} from '../ticket-search-context.js';
import {createRecordLocationTools} from './record-location-tools.js';
import {ticketCacheIndicator} from './ticket-cache-ui.js';
import {ticketNumber} from '../ticket-number.js';
const savedStates=new Map();
const operators=[['contains','Contient'],['not-contains','Ne contient pas'],['eq','Égale'],['ne','Diffère de'],['empty','Est vide'],['not-empty','Est renseigné'],['gt','Nombre supérieur à'],['lt','Nombre inférieur à'],['before','Date antérieure à'],['after','Date postérieure à']].map(([value,label])=>({value,label}));
export async function renderRecords(ctx){const{renderTicketsWorkspace}=await import('./tickets-workspace.js');return renderTicketsWorkspace(ctx,{entry:'list'});}
export async function renderRecordList(ctx,{onOpenTicket,onRows}={}) {
 const {root,api,state,signal,navigate,notify}=ctx;
 if(!state.session.loaded){root.append(empty('Aucun relevé chargé','Importer un fichier ou lancer une collecte GLPI. Les dossiers conservés restent accessibles.'),el('p',{class:'help',text:localFileTestHelp}),toolbar(button('Importer CSV / Excel',()=>importLocalTestFile(ctx),{primary:true,icon:'folder'}),button('Ouvrir la collecte',()=>navigate('collect'))));return;}
 let revision=state.session.revision;
 if(ctx.params.revision!=null&&ctx.params.revision!==revision)throw new Error('Le relevé a changé. Rouvrez cette sélection depuis son écran d’origine.');
 const returned=(ctx.params.returnToSearch||!ctx.params.indices&&!ctx.params.rows&&ctx.params.mine==null&&!ctx.params.identityView)?ticketSearchContext(state):null;
 let indices=ctx.params.indices||ctx.params.rows||returned?.query.indices;const session=state.session;
 // A search outlives the collection it was typed on. Only an explicit list of rows belongs to one collection.
 const stateKey=JSON.stringify([workspaceContextKey(state),session.sourceKind,!!session.cachedSource,session.fileSource?session.title:'',state.settings?.activeSourceId||'',indices?[revision,indices]:null]);
 const shared=indices?{focusKeys:[],technicianKeys:[]}:currentScope(state);
 const resumed=ctx.params.identityView||{};
 const view=savedStates.get(stateKey)||{search:'',transform:{filters:[],sorts:[]},offset:0,limit:100,basketOnly:false,mode:'compact',...shared,...returned?.query,...resumed,selected:new Set(returned?.selectedRows||[]),numbers:new Map(),mine:ctx.params.mine===true};
 if(returned){const changed=Object.entries(returned.query).some(([key,value])=>key!=='revision'&&key!=='indices'&&JSON.stringify(view[key])!==JSON.stringify(value));Object.assign(view,returned.query,{selected:new Set(returned.selectedRows||[]),locationScope:returned.locationScope});if(changed){view.offset=0;view.scrollTop=0;view.scrollLeft=0;}}
 savedStates.set(stateKey,view);if(savedStates.size>8)savedStates.delete(savedStates.keys().next().value);
 const scopeArgs=()=>({...view,selected:undefined,numbers:undefined,headers:undefined,locationScope:undefined,indices,revision,includeLocations:true});
 const toolNav=ticketToolNavigation({...ctx,beforeTicketToolNavigate:flushQuery});
 let latestRead=Promise.resolve();const columnDrafts=new Map();
 let committedArgs=null;
 // What decides which tickets are listed. Order, page and scrolling do not, so they keep the selection.
 const scopeOf=args=>JSON.stringify(Object.entries({...args,offset:0,limit:0,mode:0,scrollTop:0,scrollLeft:0,transform:args.transform?.filters}).filter(([,value])=>value!==undefined).sort(([a],[b])=>a<b?-1:1));
 const publish=()=>{if(!data||!committedArgs)return;const labels=[...(view.statusScope&&view.statusScope!=='all'?[statusScopes.find(s=>s.value===view.statusScope)?.label]:[]),...(view.mine?['Tickets attribués']:[]),...(view.focusKeys?.length?[`${view.focusKeys.length} équipe(s)`]:[]),...(view.technicianKeys?.length?[`${view.technicianKeys.length} technicien(s)`]:[]),...(view.basketOnly?['Panier']:[]),...(view.transform.filters||[]).map(f=>`${data.headers[f.column]} ${operators.find(o=>o.value===f.operator)?.label||f.operator} ${f.value||''}`)];publishTicketSearch(state,committedArgs,data.total,[...view.selected],[...labels,...(view.locationScope?.places||[]).map(place=>`Lieu : ${place.label}`)],view.locationScope);toolNav.refresh();};
 let data,serial=0,lastCell=null,suspended=false,pendingPaint=false,activeRow=returned?.locationScope?.focusedRow??null,activeNumber='',searchDelay,columnDelay,readController=null,scopeInfo=null;
 const workScope=el('div',{class:'tickets-work-scope toolbar'});
 const grid=el('div',{class:'tickets-record-grid'}),filters=el('div',{class:'tickets-query-pills'}),summary=el('div'),pages=el('div'),schemaNotice=el('div');
 const search=input(view.search,{placeholder:'ID, titre, personne, catégorie…','aria-label':'Recherche du relevé',maxLength:4000});
 const statusScopes=[{value:'all',label:'Tous les tickets'},{value:'active',label:'Actifs'},{value:'completed',label:'Résolus ou clos'},{value:'unknown',label:'Statut non reconnu'}];
 const statusScope=select(statusScopes,view.statusScope||'all');
 statusScope.setAttribute('aria-label','Périmètre des tickets');
 statusScope.addEventListener('change',()=>{view.statusScope=statusScope.value;view.offset=0;void load().catch(error=>notify(error.message,'error'));});
 // Typing a number is asking for that ticket, whether or not the current filters show it.
 const numberHost=el('div',{class:'tickets-open-number',role:'status'});
 const openNumber=()=>{const ticketId=ticketNumber(search.value);if(ticketId)return onOpenTicket?onOpenTicket({ticketId}):navigate('tickets',{ticketId});};
 const paintNumber=()=>{const number=state.session.fileSource?'':ticketNumber(search.value);numberHost.replaceChildren(...(number?[button(`Ouvrir le ticket ${number}`,openNumber,{icon:'ticket',primary:true}),el('span',{class:'help',text:'ou touche Entrée'})]:[]));};
 search.addEventListener('keydown',event=>{if(event.key!=='Enter'||event.isComposing||state.session.fileSource||!ticketNumber(search.value))return;event.preventDefault();Promise.resolve(openNumber()).catch(error=>{if(error?.name!=='AbortError')notify(error.message,'danger');});});
 const statusFilter=input('',{placeholder:'Tous les statuts','aria-label':'Filtrer Statut',maxLength:2000});
 const normalize=value=>String(value||'').normalize('NFD').replace(/[\u0300-\u036f]/g,'').toLocaleLowerCase('fr').replace(/[^a-z0-9]+/g,' ').trim();
 const column=(role,names)=>{const configured=state.settings.dashboard?.columnMappings?.[role];let found=configured?data.headers.indexOf(configured):-1;return found>=0?found:data.headers.findIndex(name=>names.some(alias=>normalize(alias)===normalize(name)));};
 const fields=()=>({id:column('id',['ID','Identifiant']),title:column('title',['Titre','Sujet']),status:column('status',['Statut','État']),priority:column('priority',['Priorité']),category:column('category',['Catégorie']),assignee:column('assignee',['Technicien','Attribué à - Technicien']),group:column('group',['Attribué à - Groupe de techniciens','Groupe']),opened:column('created',['Date d’ouverture',"Date d'ouverture"]),type:column('type',['Type']),description:column('description',['Description','Contenu','Description de la demande'])});
 const cell=(row,index)=>index<0?'':row.cells[index]||'';
 const persistGrid=()=>{const scroller=grid.querySelector('.table-scroll');if(scroller&&scroller.getClientRects().length){view.scrollTop=scroller.scrollTop;view.scrollLeft=scroller.scrollLeft;}};
 const openTicket=(row,focusKey)=>{if(state.session.fileSource)return inspectRow(row);persistGrid();const args={rowIndex:row.index,revision,ticketId:ticketNumber(cell(row,fields().id))};return onOpenTicket?onOpenTicket(args,{rows:data.rows.map(value=>value.index),offset:data.offset,total:data.total,revision},focusKey):navigate('tickets',args);};
 const highlight=(index,number='')=>{activeRow=index;activeNumber=index==null?'':ticketNumber(number)||view.numbers.get(index)||'';for(const row of grid.querySelectorAll('tbody tr')){const current=row.dataset.focusKey===`row-${index}`;row.classList.toggle('tickets-current-row',current);if(current)row.setAttribute('aria-current','true');else row.removeAttribute('aria-current');}};
 const positionFrozen=()=>{const element=grid.querySelector('.table-scroll');if(!element||!data)return;const count=view.mode==='columns'?Math.min(state.settings.interface.frozenColumns||0,data.columns.filter(c=>c.visible).length):0;let left=0;for(let i=0;i<=count;i++){for(const row of element.querySelectorAll('tr')){const cell=row.children[i];if(cell){cell.classList.add('sticky');cell.style.left=`${left}px`;}}left+=element.querySelector('thead tr')?.children[i]?.getBoundingClientRect().width||0;}};
 const resize=new ResizeObserver(positionFrozen);resize.observe(grid);
 async function sortColumn(column,event={}){const previous=view.transform.sorts.find(s=>s.column===column),type=previous?.type||data.columnTypes?.[column]||(/^(id|identifiant|n[°o])$/i.test(data.headers[column])?'number':'text'),next={column,descending:previous?!previous.descending:false,type};if(event.shiftKey){if(!previous&&view.transform.sorts.length>=4)throw new Error('Quatre critères de tri au maximum.');view.transform.sorts=view.transform.sorts.filter(s=>s.column!==column);view.transform.sorts.push(next);}else view.transform.sorts=[next];view.offset=0;await load();}
 const sortLabel=column=>{const sort=view.transform.sorts.find(s=>s.column===column);return data.headers[column]+(sort?` ${sort.descending?'↓':'↑'} ${view.transform.sorts.indexOf(sort)+1}`:'');};
 function applyColumnDrafts(){const changed=columnDrafts.size>0;for(const [index,value] of columnDrafts){if(index<0)continue;view.transform.filters=view.transform.filters.filter(f=>!(f.column===index&&f.operator==='contains'));if(value)view.transform.filters.push({column:index,operator:'contains',value});}columnDrafts.clear();if(changed)view.offset=0;return changed;}
 function queueColumnFilter(index,value){columnDrafts.set(index,value);clearTimeout(columnDelay);columnDelay=setTimeout(()=>{if(applyColumnDrafts())load().catch(error=>{if(error.name!=='AbortError')notify(error.message,'danger');});},250);}
 function columnHeader(column){const index=column.sourceIndex,query=input(view.transform.filters.find(f=>f.column===index&&f.operator==='contains')?.value||'',{placeholder:'Filtrer…','aria-label':`Filtre de colonne ${data.headers[index]}`,dataset:{focusKey:`filter-${index}`},maxLength:2000});query.addEventListener('input',()=>queueColumnFilter(index,query.value));return el('div',{class:'record-column-heading'},button(sortLabel(index),event=>sortColumn(index,event),{title:'Cliquer pour trier ; Maj + clic pour ajouter un critère'}),query);}
 function load(){return latestRead=read();}
 async function flushQuery(){
  clearTimeout(searchDelay);clearTimeout(columnDelay);let changed=view.search!==search.value;view.search=search.value;
  changed=applyColumnDrafts()||changed;
  if(changed){view.offset=0;await load();}else await latestRead;
 }
 // Rows move at every collection; numbers and column names do not. Carry the search, the sort and the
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
 async function read(){if(state.session.revision!==(view.revision??revision)||state.session.revision!==revision)await followCollection();readController?.abort();readController=new AbortController();const args=structuredClone(scopeArgs()),generation=++serial,next=await api.call('records.list',args,{signal:AbortSignal.any([signal,readController.signal])});if(signal.aborted||generation!==serial)return;if(args.offset>0&&args.offset>=next.total){view.offset=next.total?Math.floor((next.total-1)/view.limit)*view.limit:0;return read();}if(committedArgs&&view.selected.size&&scopeOf(committedArgs)!==scopeOf(args)){notify(`La recherche a changé : ${formatNumber(view.selected.size)} ticket(s) ne sont plus sélectionnés.`,'info');view.selected.clear();}committedArgs=args;data=next;view.headers=next.headers;view.revision=revision;for(const row of data.rows)view.numbers.set(row.index,ticketNumber(cell(row,fields().id)));publish();onRows?.({rows:data.rows.map(value=>value.index),offset:data.offset,total:data.total,revision});const status=fields().status;statusFilter.disabled=status<0;statusFilter.value=view.transform.filters.find(f=>f.column===status&&f.operator==='contains')?.value||'';if(suspended){pendingPaint=true;return;}paint();}
 async function changeScope(change){Object.assign(view,change);view.offset=0;rememberScope(state,view);paintScope();await load();}
 function paintScope(){
  if(!scopeInfo)return;
  const people=[...(scopeInfo.technicians||[]),{key:'@unassigned',name:'Sans technicien attribué'}];
  const technician=button(view.technicianKeys?.length?`Techniciens (${view.technicianKeys.length})`:'Techniciens',()=>chooseWorkspaceTechnicians(ctx,people,view.technicianKeys,values=>changeScope({mine:false,technicianKeys:values})),{icon:'users'});
  workScope.replaceChildren(button('Tout le périmètre',()=>changeScope({mine:false,technicianKeys:[]}),{primary:!view.mine&&!view.technicianKeys?.length,icon:'users'}),
   button('Tickets attribués',()=>scopeInfo.personalTechnician?changeScope({mine:true,technicianKeys:[]}):ctx.chooseIdentity?ctx.chooseIdentity({params:{mine:true,identityView:{search:view.search,transform:structuredClone(view.transform),mode:view.mode,limit:view.limit,focusKeys:[...(view.focusKeys||[])],technicianKeys:[]}}}):navigate('interventions',{identity:true}),{primary:view.mine,icon:'ticket'}),
   button(view.focusKeys?.length?`Équipes (${view.focusKeys.length})`:'Équipes',()=>chooseWorkspaceTeams(ctx,scopeInfo.profile,view.focusKeys||[],values=>changeScope({focusKeys:values})),{icon:'users'}),technician);
 }
 async function inspect(row,column){lastCell={row:row.index,column};const value=await api.call('records.cell',{revision,row:row.index,column},{signal});dialog(value.header,el('div',{class:'stack'},toolbar(badge('Valeur source'),badge(value.role)),el('pre',{class:'text-content',text:value.raw||'Vide'}),el('h3',{text:'Valeur interprétée'}),el('pre',{class:'text-content',text:value.interpreted})),[{label:'Copier',action:()=>api.call('app.copy',{text:value.raw})},{label:'Ouvrir le ticket',primary:true,disabled:!!state.session.fileSource,action:close=>{close();return openTicket(row,`cell-${row.index}-${column}`);}}]);}
 function inspectRow(row){dialog(`Données source · ligne ${row.index+1}`,table(data.headers.map((name,index)=>({name,index})),[{key:'name',label:'Champ'},{label:'Valeur du relevé',render:item=>el('div',{},el('span',{text:row.cells[item.index]||'—'}),button('Lire la valeur',()=>inspect(row,item.index),{icon:'search'}))}],{maxRows:500}),state.session.fileSource?[]:[{label:'Ouvrir le ticket',primary:true,action:close=>{close();return openTicket(row,`open-${row.index}`);}}]);}
 const locationTools=createRecordLocationTools(ctx);
 async function correctLocations(rows){
  try{await flushQuery();await locationTools.open({revision,rows,onApplied:async result=>{
   // This acknowledged local correction keeps source row identities; arbitrary source changes do not.
   revision=view.revision=result.revision;state.session.revision=revision;
   if(view.locationScope){
    const model=await api.call('maps.workspace.get',{ticketSearch:{...scopeArgs(),indices:view.locationScope.baseIndices,revision}},{signal});
    const location=await api.call('maps.workspace.search',{token:model.token,placeKeys:view.locationScope.places.map(place=>place.key)},{signal});
    indices=location.indices;view.locationScope={...view.locationScope,baseIndices:location.baseIndices,places:location.places};
    view.selected=new Set([...view.selected].filter(index=>indices.includes(index)));
   }
   committedArgs=null;await load();notify(result.removed?'Correction retirée.':'Localisation corrigée. La recherche a été actualisée.','success');
  }});}catch(error){if(error.name!=='AbortError')notify(error.message,'danger');}
 }
 const correctionControl=row=>row.location?el('span',{class:'tickets-row-place'},el('small',{text:row.location.label}),row.location.isOverride?badge('Correction manuelle','info'):null,
  button(row.location.isOverride?'Modifier la correction':'Corriger le site',()=>correctLocations([row.index]),{icon:'map',disabled:data.correctionAllowed===false,attributes:{dataset:{correctRow:String(row.index)}}})):null;
 const addQueue=async()=>{if(!view.selected.size)throw new Error('Sélectionnez au moins un ticket.');const result=await api.call('workplace.queue.add',{revision,rows:[...view.selected]},{signal});notify(`${result.added} ticket(s) ajouté(s) à la file personnelle.`,result.excluded?'warning':'success');for(const warning of result.warnings||[])notify(warning,'warning');};
 function paint(){
  publish();persistGrid();const focus=document.activeElement?.closest('[data-focus-key]'),focusKey=focus&&grid.contains(focus)?focus.dataset.focusKey:null,caret=focus?.selectionStart;
  const all=input('',{type:'checkbox','aria-label':'Sélectionner les lignes affichées'});all.checked=data.rows.length>0&&data.rows.every(r=>view.selected.has(r.index));all.addEventListener('change',()=>{for(const row of data.rows)all.checked?view.selected.add(row.index):view.selected.delete(row.index);paint();});
  const selection={label:'Sélection',header:all,width:36,render:row=>{const check=input('',{type:'checkbox',checked:view.selected.has(row.index),'aria-label':`Sélectionner la ligne ${row.index+1}`,dataset:{focusKey:`check-${row.index}`}});check.addEventListener('change',()=>{check.checked?view.selected.add(row.index):view.selected.delete(row.index);paint();});return check;}};
  const action={label:'',width:114,render:row=>el('div',{class:'tickets-cache-cell'},view.mode==='columns'&&!data.columns.some(column=>column.visible&&column.sourceIndex===f.id)?ticketCacheIndicator(row.cache):null,button('Ouvrir',event=>openTicket(row,event.currentTarget.dataset.focusKey),{icon:'ticket',title:`Ouvrir le ticket de la ligne ${row.index+1}`,attributes:{dataset:{focusKey:`open-${row.index}`}}}))};
  const f=fields(),idLabel=value=>/^\d{1,3}(?:[ \u00a0\u202f]\d{3})+$/.test(value.trim())?value.replace(/[ \u00a0\u202f]/g,''):value;
  const compact=[selection,{label:'Ticket',header:el('div',{class:'tickets-list-column-heading'},el('span',{text:'Ticket'}),f.id>=0?button(sortLabel(f.id),event=>sortColumn(f.id,event),{title:'Trier par identifiant ; Maj + clic pour compléter le tri'}):null),render:row=>el('div',{class:'tickets-list-identity'},el('div',{class:'tickets-list-reference'},el('span',{class:'tickets-cache-reference'},ticketCacheIndicator(row.cache),el('span',{class:'tickets-row-id',text:cell(row,f.id)?`#${idLabel(cell(row,f.id))}`:`Ligne ${row.index+1}`})),cell(row,f.priority)?el('span',{class:'tickets-row-priority',text:cell(row,f.priority)}):null),el('button',{type:'button',class:'tickets-list-title',text:cell(row,f.title)||'Titre non renseigné',onClick:()=>openTicket(row,`open-${row.index}`)}),f.type>=0||f.category>=0?el('p',{class:'tickets-row-meta',text:[cell(row,f.type),cell(row,f.category)].filter(Boolean).join(' · ')||'Catégorie non renseignée'}):null)},
   ...(f.description>=0?[{label:'Description de la demande',render:row=>el('button',{type:'button',class:'tickets-description-preview',text:cell(row,f.description)||'Non renseignée',title:'Lire la description complète',onClick:()=>inspect(row,f.description)})}]:[]),
   {label:'Contexte',render:row=>el('div',{class:'tickets-list-context'},badge(cell(row,f.status)||'Statut non renseigné',/résolu|resolu|clos|fermé|ferme/i.test(cell(row,f.status))?'success':/attente/i.test(cell(row,f.status))?'warning':'info'),el('span',{text:cell(row,f.assignee)||'Technicien non renseigné'}),cell(row,f.group)?el('small',{text:cell(row,f.group)}):null,correctionControl(row),button('Données source',()=>inspectRow(row),{icon:'table'}))},action];
  const visible=data.columns.filter(c=>c.visible).sort((a,b)=>a.displayIndex-b.displayIndex);
  const columns=view.mode==='columns'?[selection,...visible.map(column=>({key:String(column.sourceIndex),width:column.autoWidth?undefined:column.width,header:columnHeader(column),render:row=>{const cellButton=el('button',{type:'button',class:'cell-button',dataset:{focusKey:`cell-${row.index}-${column.sourceIndex}`},title:row.cells[column.sourceIndex]||'',onClick:()=>inspect(row,column.sourceIndex),onFocus:()=>lastCell={row:row.index,column:column.sourceIndex}},el('span',{class:'cell-text',text:row.cells[column.sourceIndex]||''}));return column.sourceIndex===f.id?el('div',{class:'tickets-cache-cell'},ticketCacheIndicator(row.cache),cellButton):cellButton;}})),...(data.locationsAvailable?[{label:'Localisation',render:correctionControl}]:[]),action]:compact;
  grid.classList.toggle('tickets-compact-grid',view.mode!=='columns');const element=table(data.rows,columns,{onSelect:(row,event)=>{
   // The arrows only move through the list; Enter or a click opens the ticket.
   if(event?.key?.startsWith('Arrow'))return;
   Promise.resolve(openTicket(row,`row-${row.index}`)).catch(error=>{if(error?.name!=='AbortError')notify(error.message,'danger');});
  },key:row=>row.index,selected:view.selected});grid.replaceChildren(element);element.scrollTop=view.scrollTop||0;element.scrollLeft=view.scrollLeft||0;element.addEventListener('scroll',persistGrid,{passive:true});[...element.querySelectorAll('tbody tr')].forEach((tr,i)=>tr.dataset.focusKey=`row-${data.rows[i]?.index}`);positionFrozen();highlight(activeRow);
  if(focusKey){const target=[...element.querySelectorAll('[data-focus-key]')].find(node=>node.dataset.focusKey===focusKey);target?.focus({preventScroll:true});if(typeof caret==='number'&&target?.setSelectionRange)target.setSelectionRange(caret,caret);}
  grid.dataset.total=String(data.total);summary.dataset.selectedCount=String(view.selected.size);summary.replaceChildren(toolbar(badge(`${formatNumber(data.total)} / ${formatNumber(data.sourceTotal)} lignes`,'info'),badge(`${view.selected.size} sélectionnées`),view.basketOnly?badge('Panier'):null,indices?badge('Sélection ciblée'):null,button('Planifier',()=>navigate('interventions',searchToolParams(state,{plan:true,indices:[...view.selected],revision})),{icon:'calendar',primary:true,disabled:!view.selected.size,attributes:{'aria-label':'Planifier la sélection'}}),button('Ajouter à la file personnelle',addQueue,{icon:'check',disabled:!!state.session.fileSource||!view.selected.size,title:state.session.fileSource?'La file personnelle nécessite une fiche liée à une installation GLPI.':''}),...(data.locationsAvailable?[button('Corriger les sites sélectionnés',()=>correctLocations([...view.selected]),{icon:'map',disabled:!view.selected.size||data.correctionAllowed===false,attributes:{dataset:{correctSelection:'true'}}})]:[]),button('Retirer les sélections',()=>{view.selected.clear();paint();},{disabled:!view.selected.size})));
  filters.replaceChildren(...(view.locationScope?[button('Retour à la carte',()=>navigate('interventions',searchToolParams(state,{tab:'map',ticketMap:true})),{icon:'map'}),...(view.locationScope.places||[]).map(place=>badge(place.label,'info')),button('Retirer le filtre des lieux',async()=>{indices=[...view.locationScope.baseIndices];view.locationScope=null;view.selected.clear();view.offset=0;await load();},{icon:'close'})]:[]),...view.transform.filters.map((filter,index)=>button(`${data.headers[filter.column]} ${operators.find(o=>o.value===filter.operator)?.label.toLowerCase()||filter.operator} ${filter.value}`,async()=>{view.transform.filters.splice(index,1);view.offset=0;await load();},{icon:'close'})),...view.transform.sorts.map(sort=>badge(`${data.headers[sort.column]} ${sort.descending?'↓':'↑'}`)));
  pages.replaceChildren(el('div',{class:'pagination'},el('span',{text:data.total?`${formatNumber(data.offset+1)}–${formatNumber(Math.min(data.offset+data.limit,data.total))} sur ${formatNumber(data.total)}`:'Aucune ligne'}),toolbar(button('Précédent',async()=>{view.offset=Math.max(0,view.offset-view.limit);await load();},{disabled:view.offset===0}),button('Suivant',async()=>{view.offset+=view.limit;await load();},{disabled:view.offset+view.limit>=data.total}))));
 }
 function toolsMenu(){let modal;const action=(label,handler,options={})=>button(label,()=>{modal.close();return handler();},options);modal=dialog('Outils du tableau',el('div',{class:'tickets-tools-menu'},
  action(view.mode==='columns'?'Liste compacte':'Vue des colonnes',()=>{view.mode=view.mode==='columns'?'compact':'columns';paint();},{icon:'table'}),action('Choisir les colonnes',()=>editColumns(ctx,data,load)),action('Vues mémorisées',()=>viewsDialog(ctx,data,view,load,search)),
  action('Exporter la vue',()=>exportDialog(ctx,scopeArgs(),true),{icon:'download'}),action('Exporter toutes les données',()=>exportDialog(ctx,{revision},false)),action('Exporter la sélection',()=>{if(!view.selected.size)throw new Error('Sélectionnez au moins une ligne.');return exportDialog(ctx,{...scopeArgs(),indices:[...view.selected]},true);}),
  action('Ajouter au panier',async()=>{if(!view.selected.size)throw new Error('Sélectionnez des objets GLPI identifiables.');const result=await api.call('records.basket',{revision,rows:[...view.selected]});notify(`${result.count} objet(s) mémorisé(s) dans le panier.`);}),action(view.basketOnly?'Quitter le panier':'Voir le panier',async()=>{view.basketOnly=!view.basketOnly;view.offset=0;await load();}),
  action('Vider le panier',async()=>{if(await confirm('Vider le panier ?','Les objets mémorisés seront retirés du panier.')){await api.call('records.basket',{clear:true});await load();}}),action('Correspondance des colonnes',()=>navigate('mapping')),action('Qualité du relevé',()=>navigate('quality'))));}
 paintNumber();search.addEventListener('input',()=>{paintNumber();clearTimeout(searchDelay);searchDelay=setTimeout(()=>{view.search=search.value;view.offset=0;load().catch(error=>{if(error.name!=='AbortError')notify(error.message,'danger');});},250);});
 statusFilter.addEventListener('input',()=>queueColumnFilter(fields().status,statusFilter.value));
 const count=select([50,100,250,500].map(n=>({value:n,label:`${n} lignes par page`})),view.limit);count.addEventListener('change',async()=>{view.limit=Number(count.value);view.offset=0;await load();});
 root.append(toolNav,el('section',{class:'tickets-source-list'},workScope,el('div',{class:'tickets-search-rail'},search,statusScope,statusFilter,(!state.session.fileSource && !isSimulation(state.session)) ? button('Chercher dans les fiches',()=>navigate('data',{panel:'library',text:search.value}),{icon:'search',title:'Recherche dans les descriptions, les suivis et les solutions conservés'}) : null,button('Filtres et tri',()=>editFilters(ctx,data,view,load),{icon:'search'}),button('Outils du tableau',toolsMenu,{icon:'settings'})),numberHost,summary,filters,schemaNotice,grid,el('div',{class:'tickets-list-footer'},count,pages)));
 await load();
 scopeInfo=await api.call('workplace.scope',{}, {signal});if(!signal.aborted){const normalized=teamScopeSelection(teamScopeCatalog(scopeInfo.profile?.focus||[],scopeInfo.profile?.groups||[]),view.focusKeys||[]).keys;if(JSON.stringify(normalized)!==JSON.stringify(view.focusKeys||[])){view.focusKeys=normalized;await load();}paintScope();}
 const schema=await api.call('records.schema',{}, {signal});
 if(schema.available&&schema.change.changed){const change=schema.change;schemaNotice.append(el('details',{class:'tickets-schema'},el('summary',{text:'Structure modifiée · vérifier les correspondances'}),change.added.length?el('p',{text:'Ajouts : '+change.added.join(', ')}):null,change.removed.length?el('p',{text:'Retraits : '+change.removed.join(', ')}):null,change.reordered?el('p',{text:'L’ordre des colonnes a changé.'}):null,change.proposedRenames.length?table(change.proposedRenames,[{key:'previous',label:'Ancienne colonne'},{key:'current',label:'Renommage proposé'},{key:'similarity',label:'Similarité',render:row=>`${Math.round(row.similarity*100)} %`}]):null,toolbar(button('Vérifier les correspondances',()=>navigate('mapping')),button('Accepter cette structure',async()=>{await api.call('records.schema',{accept:true,revision});schemaNotice.replaceChildren();notify('Structure de référence mise à jour.');}))));}
 const key=event=>{if(event.key==='F2'&&lastCell){event.preventDefault();const row=data.rows.find(r=>r.index===lastCell.row);if(row)inspect(row,lastCell.column);}};root.addEventListener('keydown',key);
 const cleanup=()=>{locationTools.dispose();persistGrid();clearTimeout(searchDelay);clearTimeout(columnDelay);readController?.abort();serial++;resize.disconnect();root.removeEventListener('keydown',key);};
 cleanup.identityParams=()=>{persistGrid();return{mine:view.mine,identityView:{search:search.value,transform:structuredClone(view.transform),mode:view.mode,limit:view.limit,basketOnly:view.basketOnly,focusKeys:[...(view.focusKeys||[])],technicianKeys:[...(view.technicianKeys||[])],scrollTop:view.scrollTop||0,scrollLeft:view.scrollLeft||0}};};
 // A ticket already on this page needs focus, not a new list. Rebuilding a hidden
 // grid loses its DOM identity, scroll position and the original opener element.
 cleanup.reveal=async index=>{
  if(data.rows.some(row=>row.index===index)){highlight(index);return;}
  const args={...(committedArgs||scopeArgs()),offset:0,limit:1,locateRow:index};
  const result=await api.call('records.list',args,{signal});
  if(result.focusPosition!=null&&result.focusPosition>=0){
   const offset=Math.floor(result.focusPosition/view.limit)*view.limit;
   if(offset!==view.offset){view.offset=offset;await load();}
   highlight(index);
  }
 };
 cleanup.ticketAt=async position=>{if(position<0||position>=data.total)return null;const offset=Math.floor(position/view.limit)*view.limit;if(offset!==view.offset){view.offset=offset;await load();}const row=data.rows[position-offset];return row?{rowIndex:row.index,revision,ticketId:ticketNumber(cell(row,fields().id))}:null;};
 if(activeRow!=null)await cleanup.reveal(activeRow);
 cleanup.refresh=async()=>{clearTimeout(searchDelay);clearTimeout(columnDelay);view.search=search.value;applyColumnDrafts();await load();if(pendingPaint){pendingPaint=false;paint();}return{revision,activeRow};};
 cleanup.currentRow=()=>activeRow;cleanup.remember=persistGrid;cleanup.suspend=()=>{persistGrid();suspended=true;};cleanup.highlight=highlight;
 cleanup.updateCache=(index,cache,sourceRevision)=>{
  if(index==null||sourceRevision!==revision||cache===undefined)return;
  const row=data.rows.find(value=>value.index===index);if(!row||JSON.stringify(row.cache)===JSON.stringify(cache))return;
  row.cache=structuredClone(cache);
  const indicator=grid.querySelector(`[data-focus-key="row-${index}"] .ticket-cache-indicator`);
  if(indicator){const focused=document.activeElement===indicator,next=ticketCacheIndicator(row.cache);indicator.replaceWith(next);if(focused)next.focus({preventScroll:true});}
 };
 cleanup.resume=()=>{suspended=false;if(pendingPaint){pendingPaint=false;paint();}const scroller=grid.querySelector('.table-scroll');if(scroller){scroller.scrollTop=view.scrollTop||0;scroller.scrollLeft=view.scrollLeft||0;}positionFrozen();};
 return cleanup;
}

function exportDialog(ctx,args,view){const choice=select([{value:'xlsx',label:'Classeur Excel (.xlsx)'},{value:'csv',label:'Texte CSV (.csv)'}]);dialog(view?'Exporter la vue courante':'Exporter toutes les données collectées',el('div',{},el('p',{text:view?'L’export comprend toutes les lignes du périmètre filtré, au-delà de la page affichée, et les colonnes visibles.':'L’export comprend toutes les lignes et colonnes collectées.'}),field('Format',choice)),[{label:'Choisir le fichier et exporter',primary:true,action:async close=>{const result=await ctx.api.call('records.export',{...args,view,format:choice.value});if(!result?.cancelled){close();if(result.truncatedCells>0)dialog('Export enregistré, textes raccourcis',el('p',{text:`${formatNumber(result.truncatedCells)} cellule(s) dépassent la longueur permise par Excel (32 767 caractères) et ont été coupées. L’export CSV garde les textes entiers.`}));else ctx.notify('Export enregistré.');}}}]);}
function editFilters(ctx,data,view,reload,defaultColumn=0){const transform=structuredClone(view.transform);const filters=el('div'),sorts=el('div');const columnOptions=data.headers.map((label,value)=>({value,label}));
 const paint=()=>{filters.replaceChildren(...transform.filters.map((filter,index)=>{const column=select(columnOptions,filter.column),op=select(operators,filter.operator),value=input(filter.value);column.addEventListener('change',()=>filter.column=Number(column.value));op.addEventListener('change',()=>filter.operator=op.value);value.addEventListener('input',()=>filter.value=value.value);return el('div',{class:'filter-row'},column,op,value,button('Retirer',()=>{transform.filters.splice(index,1);paint();},{icon:'close'}));}));sorts.replaceChildren(...transform.sorts.map((sort,index)=>{const column=select(columnOptions,sort.column),type=select([{value:'text',label:'Texte'},{value:'number',label:'Nombre'},{value:'date',label:'Date'}],sort.type),direction=select([{value:'false',label:'Croissant'},{value:'true',label:'Décroissant'}],String(sort.descending));column.addEventListener('change',()=>sort.column=Number(column.value));type.addEventListener('change',()=>sort.type=type.value);direction.addEventListener('change',()=>sort.descending=direction.value==='true');return el('div',{class:'filter-row'},badge(String(index+1)),column,type,direction,button('Retirer',()=>{transform.sorts.splice(index,1);paint();},{icon:'close'}));}));};
 const contents=el('div',{},el('h3',{text:'Filtres de colonnes'}),el('p',{class:'help',text:'Toutes les conditions s’appliquent ensemble, sur le relevé complet.'}),filters,button('Ajouter une condition',()=>{if(transform.filters.length>=12)throw new Error('Douze filtres au maximum.');transform.filters.push({column:defaultColumn,operator:'contains',value:''});paint();},{icon:'plus'}),el('hr'),el('h3',{text:'Ordre de tri'}),sorts,button('Ajouter un niveau de tri',()=>{if(transform.sorts.length>=4)throw new Error('Quatre niveaux de tri au maximum.');const column=data.headers.findIndex((_,i)=>!transform.sorts.some(s=>s.column===i));if(column<0)return;transform.sorts.push({column,descending:false,type:'text'});paint();},{icon:'plus'}));
 dialog('Filtres et tri',contents,[{label:'Tout effacer',action:()=>{transform.filters=[];transform.sorts=[];paint();}},{label:'Appliquer',primary:true,action:async close=>{view.transform=transform;view.offset=0;await reload();close();}}]);paint();
}
async function editColumns(ctx,data,reload){const info=await ctx.api.call('records.columns');const columns=structuredClone(info.columns).sort((a,b)=>a.displayIndex-b.displayIndex);const content=el('div');const search=input('',{class:'column-search',placeholder:'Rechercher une colonne…','aria-label':'Rechercher une colonne'});const paint=()=>content.replaceChildren(table(columns.filter(c=>data.headers[c.sourceIndex].toLocaleLowerCase('fr').includes(search.value.toLocaleLowerCase('fr'))),[{label:'Visible',render:c=>{const box=input('',{type:'checkbox',checked:c.visible});box.addEventListener('change',()=>c.visible=box.checked);return box;}},{label:'Colonne',render:c=>data.headers[c.sourceIndex]},{label:'Famille',render:c=>info.families.find(f=>f.index===c.sourceIndex)?.family||''},{label:'Largeur',render:c=>{const control=input(c.width,{type:'number',min:70,max:1200});control.addEventListener('change',()=>c.width=Number(control.value));return control;}},{label:'Ajustement',render:c=>{const control=input('',{type:'checkbox',checked:c.autoWidth});control.addEventListener('change',()=>c.autoWidth=control.checked);return control;}},{label:'Ordre',render:c=>toolbar(button('Monter',()=>{const i=columns.indexOf(c);if(i>0){[columns[i-1],columns[i]]=[columns[i],columns[i-1]];paint();}},{disabled:columns.indexOf(c)===0}),button('Descendre',()=>{const i=columns.indexOf(c);if(i<columns.length-1){[columns[i+1],columns[i]]=[columns[i],columns[i+1]];paint();}},{disabled:columns.indexOf(c)===columns.length-1}))}]));
 search.addEventListener('input',paint);const families=[...new Set(info.families.map(f=>f.family))];const family=select(families);dialog('Colonnes et disposition',el('div',{},search,toolbar(field('Famille',family),button('Afficher cette famille',()=>{for(const column of columns)if(info.families.find(f=>f.index===column.sourceIndex)?.family===family.value)column.visible=true;paint();}),button('Masquer cette famille',()=>{for(const column of columns)if(info.families.find(f=>f.index===column.sourceIndex)?.family===family.value)column.visible=false;paint();})),content),[{label:'Enregistrer',primary:true,action:async close=>{if(!columns.some(c=>c.visible))throw new Error('Conservez au moins une colonne visible.');columns.forEach((c,i)=>c.displayIndex=i);await ctx.api.call('records.columns',{columns,revision:data.revision});await reload();close();}}]);paint();}
async function viewsDialog(ctx,data,view,reload,search){const views=await ctx.api.call('records.views');const name=input('',{placeholder:'Nom de la vue'});const list=table(views,[{key:'name',label:'Vue'},{key:'search',label:'Recherche'},{label:'Actions',render:v=>toolbar(button('Ouvrir',async()=>{view.search=v.search;search.value=v.search;view.transform=structuredClone(v.transform);view.offset=0;await ctx.api.call('records.columns',{columns:v.columns,revision:data.revision});await reload();modal.close();}),button('Supprimer',async()=>{if(await confirm('Supprimer la vue ?',v.name,'Supprimer')){await ctx.api.call('records.removeView',{id:v.id});modal.close();viewsDialog(ctx,data,view,reload,search);}},{danger:true}))}]);const modal=dialog('Vues mémorisées',el('div',{},list,field('Enregistrer la vue actuelle',name)),[{label:'Enregistrer',primary:true,action:async close=>{if(!name.value.trim())throw new Error('Nommez cette vue.');await ctx.api.call('records.saveView',{revision:data.revision,name:name.value.trim(),search:view.search,transform:view.transform,columns:data.columns});close();ctx.notify('Vue mémorisée pour cette structure de colonnes.');}}]);}
async function quality(ctx) {
 if(!ctx.state.session.loaded){ctx.root.append(empty('Chargez un relevé pour contrôler sa qualité.'));return;}
 const report=await ctx.api.call('records.quality',{}, {signal:ctx.signal});
 if(ctx.signal.aborted)return;
 const observation=extractionNotice(ctx.state.session,null,{detailed:true});if(observation)ctx.root.append(observation);
 const optional=report.unavailableRoles.length?el('details',{class:'quality-optional'},
  el('summary',{text:`${formatNumber(report.unavailableRoles.length)} champs non disponibles dans ce relevé`}),
  el('p',{class:'help',text:'Indicateurs dépendants de ces champs désactivés. Une correspondance peut être définie si la colonne existe sous un autre nom.'}),
  el('ul',{},...report.unavailableRoles.map(role=>el('li',{text:role})))):null;
 ctx.root.append(card('Couverture et interprétation',el('p',{text:report.coverage}),el('p',{text:report.interpretation}),optional,
  toolbar(button('Correspondances',()=>ctx.navigate('mapping'),{primary:true}))));
 appendDivergenceDiagnostic(ctx);
 ctx.root.append(card('Qualité des colonnes',table(report.columns,[{key:'header',label:'Colonne'},
  {key:'roleLabel',label:'Rôle',render:r=>r.roleLabel||r.role||'Champ libre'},{key:'coverage',label:'Couverture'},
  {key:'empty',label:'Vides'},{key:'invalid',label:'Non interprétables'},{key:'diversity',label:'Valeurs distinctes'},{key:'example',label:'Exemple'}])));
 if(report.issueCount)ctx.root.append(card(`${formatNumber(report.issueCount)} point(s) à examiner`,table(report.issues,[
  {key:'kind',label:'Nature'},{key:'field',label:'Champ'},{key:'ticketId',label:'Objet'},{key:'detail',label:'Constat'},
  {label:'Action',render:r=>button('Voir la ligne',()=>ctx.navigate('records',{indices:[r.row],revision:ctx.state.session.revision}))}])));
 if(ctx.state.session.warnings?.length)ctx.root.append(card('Observations de la collecte',
  ...[...new Set(ctx.state.session.warnings)].map(text=>el('p',{class:'help',text}))));
}

function appendDivergenceDiagnostic(ctx) {
 const quality=ctx.state.session.quality;
 const hasDifferences=quality?.initialSample?.differentCells>0||quality?.finalSample?.differentCells>0;
 if(!quality?.divergenceReportName&&!hasDifferences)return;
 const revision=ctx.state.session.revision;
 const body=el('div',{class:'cell-divergence-content'});
 const view=button('Voir les cellules divergentes',async()=>{
  const result=await ctx.api.call('records.divergences',{revision},{signal:ctx.signal});
  if(ctx.signal.aborted)return;
  if(!result.available){body.replaceChildren(el('p',{class:'help',text:result.reason}));return;}
  renderCellDivergences(body,result.document);
 });
 const exportReport=button('Exporter le diagnostic des écarts',async()=>{
  const result=await ctx.api.call('records.divergences.export',{revision},{signal:ctx.signal});
  if(!result.cancelled)ctx.notify('Diagnostic des écarts enregistré.');
 },{icon:'download'});
 ctx.root.append(card('Diagnostic des cellules divergentes',
  el('p',{class:'help',text:quality?.divergenceReportName
   ?'Ce diagnostic local contient les valeurs comparées de la liste GLPI et du CSV, leurs colonnes et les caractères différents. Les contrôles initial et final sont distingués.'
   :'Aucun diagnostic détaillé n’est enregistré pour ce relevé. Les anciennes versions conservaient uniquement des compteurs ; une nouvelle collecte permet de capturer les valeurs comparées.'}),
  quality?.divergenceReportName?toolbar(view,exportReport):button('Ouvrir la collecte',()=>ctx.navigate('collect')),body));
}

function renderCellDivergences(body,report) {
 const visible=value=>String(value??'').replace(/[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f-\u009f]/g,
  value=>`⟦U+${value.charCodeAt(0).toString(16).toUpperCase().padStart(4,'0')}⟧`);
 const codes=values=>(values||[]).map(value=>`${value.offset} : ${value.code}`).join(' · ');
 body.replaceChildren(el('p',{class:'help',text:`${formatNumber(report.count)} / ${formatNumber(report.totalCount)} comparaisons détaillées · ${formatDate(report.startedAt)}. Les positions sont comptées en unités UTF-16, à partir de 0.`}));
 if(report.totalCount>report.count)body.append(el('p',{class:'help',text:'La capture est limitée aux premiers écarts retenus. Le total inclut aussi les comparaisons non enregistrées.'}));
 if(report.truncated)body.append(el('p',{class:'help',text:'Certaines valeurs longues ou métadonnées sont présentées sous forme d’extraits bornés. Le fichier CSV natif conserve les valeurs d’origine.'}));
 for(const entry of report.entries||[]){
  const side=(label,value,length,truncated,window,start,points)=>el('section',{class:'cell-divergence-side'},
   el('h4',{text:label}),el('pre',{class:'text-content cell-divergence-value',text:value.length?visible(value):'Cellule vide'}),
   el('p',{class:'help',text:`${formatNumber(length)} unités UTF-16${truncated?' · extrait initial limité':''}`}),
   truncated&&start>0?el('div',{},el('strong',{text:`Autour de l’écart · position ${start}`}),el('pre',{class:'text-content cell-divergence-value',text:visible(window)})):null,
   points?.length?el('p',{class:'help cell-divergence-codes',text:codes(points)}):null);
  const detail=el('details',{class:'cell-divergence-entry'},
   el('summary',{text:`Ticket ${entry.ticketId} · ${entry.displayHeader||entry.csvHeader||entry.roleLabel} · ${entry.phaseLabel}`}),
   el('p',{class:'help',text:`${entry.categoryLabel} · liste : colonne ${entry.displayColumn+1}, ligne de données ${entry.displayRow+1} · CSV : colonne ${entry.csvColumn+1}, ligne de données ${entry.csvRow+1}`}),
   entry.firstDifferenceOffset!=null?el('p',{class:'help',text:`Premier écart de texte à la position ${entry.firstDifferenceOffset}.`}):null,
   entry.analysisTruncated?el('p',{class:'help',text:'L’analyse des caractères a atteint sa limite ; le premier écart peut se trouver plus loin.'}):null,
   el('div',{class:'cell-divergence-pair'},
    side('Affichage GLPI',entry.rawDisplay,entry.displayLength,entry.displayTruncated,entry.displayWindow,entry.displayWindowStart,entry.displayCodePoints),
    side('Export CSV',entry.rawCsv,entry.csvLength,entry.csvTruncated,entry.csvWindow,entry.csvWindowStart,entry.csvCodePoints)),
   ...(entry.hints||[]).map(text=>el('p',{class:'help',text})));
  body.append(detail);
 }
}
async function mapping(ctx){const data=await ctx.api.call('mapping.get',{}, {signal:ctx.signal});const draft=structuredClone(data.settings);const readOnly=['ArchiveReadOnly','Unavailable'].includes(data.target);const mappings=new Map();const fields=el('div',{class:'form-grid'});for(const role of data.roles){const control=select([{value:'',label:role.header?`Automatique · ${role.header}`:'Automatique'},...data.headers.map(label=>({value:label,label}))],draft.columnMappings[role.role]||'');mappings.set(role.role,control);fields.append(field(role.label||role.role,control,role.header?`Détection actuelle : ${role.header}`:'Aucune colonne détectée'));}
 const conventions=form([{key:'dateCulture',label:'Écriture des dates',type:'select',options:data.dateCultures.map(value=>({value,label:dateCultureNames[value]||value}))},{key:'numberCulture',label:'Écriture des nombres',type:'select',options:['fr-FR','en-GB','en-US','de-DE'].map(value=>({value,label:numberCultureNames[value]}))},{key:'sourceTimeZone',label:'Fuseau de la source',help:'Ex. Europe/Paris ; vide pour conserver le décalage du relevé.'},{key:'multiValueSeparators',label:'Séparateurs des valeurs multiples',help:'Chaque caractère sépare une valeur ; le saut de ligne est conservé.',type:'textarea'},{key:'staleDays',label:'Inactivité à partir de (jours)',type:'number',min:1,max:3650},{key:'oldDays',label:'Ancienneté à partir de (jours)',type:'number',min:1,max:3650},{key:'dueSoonHours',label:'Échéance proche (heures)',type:'number',min:1,max:data.maximumDueSoonHours,help:`De 1 à ${formatNumber(data.maximumDueSoonHours)} heures.`}],draft);
 const dictionaries=el('div');const dictionaryRows=Object.entries(draft.valueDictionaries||{}).flatMap(([role,values])=>Object.entries(values).map(([from,to])=>({role,from,to})));const paintDictionaries=()=>dictionaries.replaceChildren(table(dictionaryRows,[{key:'role',label:'Rôle'},{key:'from',label:'Valeur source'},{key:'to',label:'Valeur utilisée'},{label:'Action',render:r=>button('Retirer',()=>{dictionaryRows.splice(dictionaryRows.indexOf(r),1);paintDictionaries();},{danger:true})}]));
 const read=()=>{Object.assign(draft,conventions.read());draft.columnMappings={};for(const[role,control]of mappings)if(control.value)draft.columnMappings[role]=control.value;draft.valueDictionaries={};for(const r of dictionaryRows){draft.valueDictionaries[r.role]||={};draft.valueDictionaries[r.role][r.from]=r.to;}return draft;};const preview=el('div');const showPreview=rows=>preview.replaceChildren(table(rows,[{key:'label',label:'Rôle'},{key:'header',label:'Colonne'},{key:'raw',label:'Valeur brute'},{key:'interpreted',label:'Interprétation'}]));
 ctx.root.append(el('div',{class:'notice',text:data.target==='LocalResult'?'Les correspondances s’appliquent uniquement à ce fichier ou à cette démonstration.':readOnly?'Les correspondances de ce relevé sont consultables ; elles ne modifient pas la source active.':'Les correspondances seront enregistrées dans la configuration et la source active.'}),card('1 · Relier les colonnes',fields),card('2 · Définir les conventions',conventions.element,el('h3',{text:'Dictionnaires de valeurs'}),dictionaries,button('Ajouter une équivalence',()=>{const editor=form([{key:'role',label:'Rôle',type:'select',options:data.roles.map(r=>({value:r.role,label:r.label}))},{key:'from',label:'Valeur reçue',required:true},{key:'to',label:'Valeur interprétée',required:true}]);dialog('Nouvelle équivalence',editor.element,[{label:'Ajouter',primary:true,action:close=>{dictionaryRows.push(editor.read());paintDictionaries();close();}}]);},{icon:'plus'})),card('3 · Vérifier les valeurs',toolbar(button('Calculer l’aperçu',async()=>showPreview(await ctx.api.call('mapping.preview',{revision:data.revision,settings:read()})),{icon:'refresh'}),button('Enregistrer les correspondances',async()=>{await ctx.api.call('mapping.save',{revision:data.revision,settings:read()});ctx.notify('Correspondances enregistrées.');ctx.refresh();},{primary:true,disabled:readOnly})),preview));paintDictionaries();showPreview(data.preview);}
const dateCultureNames={'fr-FR':'jour/mois/année (France)','en-GB':'jour/mois/année (Royaume-Uni)','en-US':'mois/jour/année (États-Unis)',invariant:'mois/jour/année (standard)'};
const numberCultureNames={'fr-FR':'1 234,5 (France)','en-GB':'1,234.5 (Royaume-Uni)','en-US':'1,234.5 (États-Unis)','de-DE':'1.234,5 (Allemagne)'};
export { quality as renderQuality, mapping as renderMapping };
export const pages=[{id:'records',title:'Tickets',group:'Travail',icon:'ticket',render:renderRecords},{id:'quality',title:'Qualité du relevé',group:'Collecter',icon:'shield',render:quality},{id:'mapping',title:'Correspondances',group:'Collecter',icon:'layers',render:mapping}];
