import {el,replaceChildren,button,toolbar,badge,empty,input,select,field,formatNumber,formatDate,confirm,icon} from '../ui.js';
import {readWorkspaceView,saveWorkspaceView} from '../work-context.js';
import {addDays,addMonths,atMinute,calendarRange,dateLabel,daySegment,displayOccurrence,intersectsDay,localDay,localTime,minuteLabel,minuteOf,summaryFor,today,wallAdd,wallMinutes,arrangeOverlaps} from '../calendar-layout.js';
import {searchNarrows} from '../ticket-search-context.js';
import {mountMap} from './maps.js';

const stateLabels={planned:'Planifiée',confirmed:'Confirmée',inProgress:'En cours',done:'Effectuée',cancelled:'Annulée'};
const kindLabels={intervention:'Intervention',maintenance:'Maintenance',meeting:'Réunion',unavailability:'Indisponibilité'};
const views=[{value:'day',label:'Jour'},{value:'week',label:'Semaine'},{value:'resources',label:'Équipe · semaine'},{value:'month',label:'Mois'},{value:'agenda',label:'Agenda'}];
const copy=value=>structuredClone(value);
const guid=()=>crypto.randomUUID().replaceAll('-','');
const readKeys=value=>Array.isArray(value)?value.filter(key=>typeof key==='string').slice(0,100):[];
const resourceLabel=resource=>resource?.label||resource?.name||resource?.key||'';
const severe=issue=>['warning','danger','error'].includes(issue.severity);
const hours=value=>`${formatNumber(value,{maximumFractionDigits:1})} h`;
const shortText=(value,maximum=150)=>String(value||'').slice(0,maximum);

// What one visit of a series may hold of its own. Moving it starts from there, not from the series.
const occurrenceFields=['title','kind','startLocal','endLocal','timeZoneId','allDay','participantKeys','tickets','siteId','location','address','remote','state','notes','contact','equipment','requiredSkills','travelBeforeMinutes','travelAfterMinutes','reminderMinutes'];
export function occurrenceDraft(original,item){const draft=copy(original);if(original.recurrence)for(const key of occurrenceFields)if(item[key]!==undefined)draft[key]=copy(item[key]);return draft;}

export const pages=[{id:'interventions',title:'Interventions',group:'Interventions',icon:'calendar',render:renderInterventionsWorkspace}];

export async function renderInterventionsWorkspace(ctx){
 const {root,api,state,signal,navigate,notify}=ctx,initial=ctx.params||{};
 const remembered=readWorkspaceView(state,'calendar',{});
 let date=localDay(initial.date||initial.visitDate||remembered.date)||today(Intl.DateTimeFormat().resolvedOptions().timeZone);
 let view=views.some(item=>item.value===(initial.view||remembered.view))?(initial.view||remembered.view):'week';
 let tab=['planning','map','tours'].includes(initial.tab)?initial.tab:['planning','map','tours'].includes(remembered.tab)?remembered.tab:'planning';
 // The map tab shows the tickets as soon as an observation is loaded. Only the two map
 // buttons record a lasting choice; a deep link or a default never does.
 let mapChoice=['planning','tickets'].includes(remembered.mapChoice)?remembered.mapChoice:'',mapMode='';
 const mapDefault=(entry={})=>entry.ticketMap||entry.panel?'tickets':mapChoice||(mapMode==='tickets'||state.session?.loaded===true?'tickets':'planning');
 mapMode=mapDefault(initial);
 // A search without a filter reaches the map only: it neither filters the planning nor replaces the people and teams kept there.
 const narrowed=searchNarrows(initial.ticketSearch);
 let filters={technicians:readKeys(initial.technicianKeys||(narrowed?[]:remembered.technicians)),teams:readKeys(initial.teamKeys||(narrowed?[]:remembered.teams)),mine:initial.mine??(narrowed?false:remembered.mine)??false};
 let followSearch=narrowed;
 let model=null,occurrences=[],editor=null,disposed=false,readController=null,loadVersion=0,mutation=false,refreshPending=false,undo=null;
 let childCleanup=null,childController=null,childSourceLoaded=false,childEntryParams={...initial},map=null,mapHost=null,tabVersion=0,panelMode='',dragKey='',dragFrom=null,dragTicket=null;
 let gridScroll=typeof remembered.scroll==='number'?remembered.scroll:null;
 let reminderTimer=null,refreshTimer=null; const notified=new Set(),stops=[];
 const shell=el('section',{class:'interventions-workspace',dataset:{view,tab},'aria-label':'Planification des interventions'});
 const tabBar=el('nav',{class:'calendar-tabs','aria-label':'Vues des interventions'});
 const heading=el('div',{class:'calendar-commandbar'}),controls=el('div',{class:'calendar-controls'}),scopeLine=el('div',{class:'calendar-scope-line'});
 const metrics=el('div',{class:'calendar-metrics','aria-label':'Repères du planning'}),notice=el('div',{class:'calendar-notices','aria-live':'polite'});
 const canvas=el('div',{class:'calendar-board',tabIndex:-1}),panel=el('aside',{class:'calendar-side',hidden:true,'aria-label':'Détail de la planification'});
 const mini=el('aside',{class:'calendar-mini-rail','aria-label':'Navigation du calendrier'});
 const stage=el('div',{class:'calendar-stage'},mini,canvas,panel),undoHost=el('div',{class:'calendar-undo','aria-live':'polite'});
 const selection=el('span',{class:'calendar-range-label'}),status=el('span',{class:'calendar-load-status',role:'status'});
 let layoutFrame=0;const fitViewport=()=>{if(disposed)return;const top=stage.getBoundingClientRect().top;shell.style.setProperty('--calendar-viewport-height',`${Math.max(320,window.innerHeight-Math.max(70,top)-48)}px`);};
 const layoutObserver=new ResizeObserver(()=>{cancelAnimationFrame(layoutFrame);layoutFrame=requestAnimationFrame(fitViewport);});
 const dateInput=input(date,{type:'date','aria-label':'Date du planning'}),viewInput=select(views,view),scopeInput=select([{value:'all',label:'Planning commun'},{value:'mine',label:'Interventions attribuées'}],filters.mine?'mine':'all');viewInput.setAttribute('aria-label','Présentation du calendrier');scopeInput.setAttribute('aria-label','Périmètre des interventions');
 const action=handler=>async(...args)=>{if(disposed||signal?.aborted)return;try{return await handler(...args);}catch(error){if(error.name!=='AbortError'){showIssue(error.message);notify(error.message,'danger');}}};
 const call=(operation,args={},options={})=>api.call(operation,args,{signal,...options});
 function showIssue(message){replaceChildren(notice,el('div',{class:'calendar-message danger',role:'alert'},icon('shield'),el('span',{text:message})));}
 function editorState(){window.dispatchEvent(new CustomEvent('pilot:calendar-editor',{detail:{open:panelMode==='editor'||panelMode==='shift'||!!editor,dirty:!!editor?.dirty}}));}
 function persist(){const scroller=canvas.querySelector('.calendar-grid-scroll');if(scroller)gridScroll=scroller.scrollTop;saveWorkspaceView(state,'calendar',{date,view,tab,mapMode,...(mapChoice?{mapChoice}:{}),...filters,...(gridScroll!==null?{scroll:gridScroll}:{})});}
 function range(){return calendarRange(date,view);}
 function request(){return{...(followSearch&&initial.ticketSearch?{ticketSearch:initial.ticketSearch}:{}),from:range().from,to:range().to,technicians:filters.mine&&model?.personalTechnician?[model.personalTechnician]:filters.technicians,teams:filters.teams,scope:filters.mine?'mine':'all',mine:filters.mine};}
 function displayZone(){return model?.timeZoneId||Intl.DateTimeFormat().resolvedOptions().timeZone;}
 function resources(){return model?.resources||[];}
 function labelFor(key){return resourceLabel(resources().find(resource=>resource.key===key))||key;}
 function selectedResourceKeys(){return filters.mine&&model?.personalTechnician?[model.personalTechnician]:filters.technicians;}
 function resourceScope(){const keys=selectedResourceKeys();return resources().filter(resource=>resource.active!==false&&(!keys.length||keys.includes(resource.key))&&(!filters.teams.length||(resource.teamKeys||[]).some(key=>filters.teams.includes(key))));}
 function activeIssues(){return (model?.issues||[]).filter(severe);}
 function issueFor(item){return activeIssues().filter(issue=>(issue.occurrenceKeys||[]).includes(item.key));}
 function selected(item){return editor?.occurrence?.key===item.key;}
 function timeLabel(item){return item.allDay?'Toute la journée':`${localTime(item.displayStart||item.startLocal)}–${localTime(item.displayEnd||item.endLocal)}`;}
 function updateTabs(){replaceChildren(tabBar,...[['planning','Planning','calendar'],['map','Carte','map'],['tours','Tournées','route']].map(([key,label,symbol])=>button(label,action(()=>switchTab(key)),{icon:symbol,attributes:{class:`button calendar-tab ${tab===key?'active':''}`,'aria-current':tab===key?'page':undefined,dataset:{calendarTab:key}}})));shell.dataset.tab=tab;}
 heading.append(initial.toolsShell?el('h2',{class:'calendar-tool-title',text:tab==='map'?'Carte des tickets':tab==='tours'?'Tournées':'Planning'}):tabBar,toolbar(button('À planifier',action(()=>showBacklog()),{icon:'ticket',attributes:{dataset:{calendarAction:'backlog'}}}),button('Nouvelle intervention',action(()=>createEvent()),{primary:true,icon:'plus',attributes:{dataset:{calendarAction:'create'}}})));
 controls.append(toolbar(button('‹',action(()=>shiftPeriod(-1)),{title:'Période précédente',attributes:{'aria-label':'Période précédente'}}),button('Aujourd’hui',action(async()=>{date=today(displayZone());await periodChanged();})),button('›',action(()=>shiftPeriod(1)),{title:'Période suivante',attributes:{'aria-label':'Période suivante'}}),dateInput,selection),toolbar(viewInput,scopeInput,button('Filtrer',action(()=>showFilters()),{icon:'users',attributes:{dataset:{calendarAction:'filters'}}}),el('details',{class:'calendar-more'},el('summary',{text:'Options'}),el('div',{},button('Techniciens et disponibilités',action(()=>showResources()),{icon:'users'}),button('Déplacer plusieurs interventions',action(()=>showBatchShift()),{icon:'calendar'}),button('Versions à examiner',action(()=>showConflictGroups()),{icon:'layers',attributes:{dataset:{calendarAction:'conflicts'}}}),button('Rappels du planning',action(()=>showReminders()),{icon:'bell'}),button('Exporter en calendrier (.ics)',action(()=>exportCalendar()),{icon:'download'}),button('Exporter les fiches d’intervention',action(()=>exportCalendar('html')),{icon:'log'}),button('Imprimer le planning',()=>window.print(),{icon:'log'}),button('Actualiser',action(()=>load()),{icon:'refresh'})))));
 shell.append(heading,controls,scopeLine,metrics,notice,undoHost,stage);root.append(shell);
 for(const node of [heading,controls,metrics,notice,undoHost])layoutObserver.observe(node);window.addEventListener('resize',fitViewport);
 shell.addEventListener('click',event=>{const menu=event.target.closest('.calendar-more');if(menu&&event.target.closest('button'))menu.open=false;});
 dateInput.addEventListener('change',action(async()=>{if(!dateInput.value)return;date=dateInput.value;await periodChanged();}));
 viewInput.addEventListener('change',action(async()=>{view=viewInput.value;await periodChanged();}));
 scopeInput.addEventListener('change',action(async()=>{const mine=scopeInput.value==='mine';if(mine&&!model?.personalTechnician&&ctx.chooseIdentity){scopeInput.value=filters.mine?'mine':'all';await ctx.chooseIdentity({params:{mine:true}});return;}filters.mine=mine;persist();await load();}));

 async function guardEditor(){if(editor?.dirty&&!await confirm('Quitter cette modification ?', 'Les changements ne sont pas encore enregistrés.','Abandonner les changements'))throw new DOMException('Modification en cours conservée.','AbortError');}
 async function closePanel(force=false){if(!force)await guardEditor();editor=null;panelMode='';panel.hidden=true;panel.replaceChildren();shell.classList.remove('has-calendar-panel');markSelection();editorState();}
 function openPanel(mode,title,body,actions=[]){panelMode=mode;panel.hidden=false;shell.classList.add('has-calendar-panel');replaceChildren(panel,el('header',{class:'calendar-panel-heading'},el('div',{},el('small',{text:mode==='editor'?'INTERVENTION':mode==='backlog'?'ORGANISER':'PLANNING'}),el('h2',{text:title})),button('Fermer',action(()=>closePanel()),{icon:'close',attributes:{'aria-label':'Fermer le panneau'}})),body,actions.length?el('footer',{class:'calendar-panel-actions'},...actions):null);if(mode==='editor'&&editor?.occurrence&&editor.occurrence.kind!=='unavailability')panel.append(toolbar(button('Préparer le matériel',action(()=>navigate('interventions',{tab:'preparation',fieldOccurrenceKey:editor.occurrence.key})),{icon:'layers',attributes:{'data-field-context':'visit'}})));editorState();fitViewport();}
 function markSelection(){for(const node of canvas.querySelectorAll('[data-occurrence-key]')){const chosen=node.dataset.occurrenceKey===editor?.occurrence?.key;node.classList.toggle('is-selected',chosen);node.setAttribute('aria-pressed',String(chosen));}}
 async function periodChanged(){persist();dateInput.value=date;viewInput.value=view;await load();}
 async function shiftPeriod(delta){date=view==='month'?addMonths(date,delta):addDays(date,delta*(view==='day'?1:view==='agenda'?14:7));await periodChanged();}
 function paintScope(){
  const keys=selectedResourceKeys(),teamNames=(model?.teams||[]).filter(team=>filters.teams.includes(team.key)).map(team=>team.label);
  const scoped=filters.mine?model?.personalTechnician?`Planning personnel · ${labelFor(model.personalTechnician)}`:'Planning personnel · identité à choisir':keys.length?keys.map(labelFor).join(' · '):'Planning commun';
  scopeInput.value=filters.mine?'mine':'all';replaceChildren(scopeLine,el('div',{},el('span',{class:'calendar-scope-dot','aria-hidden':'true'}),el('strong',{text:scoped}),teamNames.length?el('span',{text:teamNames.join(' + ')}):null),el('div',{},status,el('span',{text:`Heures : ${displayZone()}`}),model?.sync?.conflicts?button(`${formatNumber(model.sync.conflicts)} version(s) à examiner`,action(()=>showConflictGroups()),{icon:'layers',attributes:{class:'button calendar-conflict-badge'}}):null,model?.sync?.enabled&&model.sync.pending?badge(`${formatNumber(model.sync.pending)} modification(s) à synchroniser`,'warning'):model?.sync?.enabled?badge('Espace partagé','info'):badge('Enregistré localement')));
  if(model?.newer)notice.append(el('div',{class:'calendar-message warning'},el('span',{text:(model.newer>1?`${formatNumber(model.newer)} éléments du planning viennent d’une version plus récente et n’apparaissent pas.`:'Un élément du planning vient d’une version plus récente et n’apparaît pas.')+' Mettez ce poste à jour.'})));
  if(followSearch&&model?.outsideSearch)notice.append(el('div',{class:'calendar-message info'},icon('search'),el('span',{text:`${formatNumber(model.outsideSearch)} intervention${model.outsideSearch>1?'s':''} hors de la recherche`}),button('Tout afficher',action(async()=>{followSearch=false;await load();}))));
  if(filters.mine&&!model?.personalTechnician){notice.append(el('div',{class:'calendar-message info'},icon('users'),el('span',{text:'Sélectionner une identité pour filtrer les interventions attribuées.'}),button('Choisir l’identité',action(()=>ctx.chooseIdentity?ctx.chooseIdentity({params:{mine:true}}):showResources()))));}
 }
 function paintMetrics(){
  const totals=model?.summary||summaryFor(occurrences);const conflicts=activeIssues().length;
  replaceChildren(metrics,...[
   ['calendar',totals.interventions,'Interventions',`${formatNumber(totals.completed||0)} effectuée(s) · ${formatNumber(totals.unassigned||0)} sans technicien`,()=>showAgenda()],
   ['ticket',totals.linkedTickets,'Tickets liés','Un ticket lié à plusieurs visites est compté une fois.',()=>showBacklog()],
   ['clock',hours(totals.personHours||0),'Heures-technicien','Durée × participants, hors indisponibilités.',()=>showResources()],
   ['shield',conflicts,'Points de vigilance',conflicts?'Chevauchements et contraintes à vérifier.':'Les disponibilités non déclarées restent inconnues.',()=>showIssues()]
  ].map(([symbol,value,label,detail,handler])=>{
   const control=button('',action(handler),{attributes:{class:`button calendar-metric ${symbol==='shield'&&conflicts?'has-warning':''}`,title:detail}});
   const emblem=el('span',{class:'calendar-metric-emblem','aria-hidden':'true'},icon(symbol));
   replaceChildren(control,emblem,el('div',{},el('strong',{text:typeof value==='number'?formatNumber(value):value}),el('span',{text:label})));
   return control;
  }));
 }
 async function load(){
  const sequence=++loadVersion;readController?.abort();readController=new AbortController();const abort=()=>readController?.abort();signal?.addEventListener('abort',abort,{once:true});
  status.textContent='Actualisation…';shell.setAttribute('aria-busy','true');
  try{
   // A newer reading stops this one: what waits for it goes on, instead of being dropped with it.
   const result=await call('calendar.get',request(),{signal:readController.signal}).catch(error=>{if(sequence===loadVersion)throw error;});if(disposed||sequence!==loadVersion)return;
   model=result;occurrences=(result.occurrences||[]).map(item=>displayOccurrence(item,displayZone()));
   notice.replaceChildren();paintScope();paintMetrics();updateTabs();
   const days=range().days,first=days[0],last=days.at(-1),fullLabel=view==='month'?dateLabel(date,{month:'long',year:'numeric'}):days.length===1?dateLabel(date,{weekday:'long',day:'numeric',month:'long',year:'numeric'}):`${dateLabel(first)} – ${dateLabel(last)}`;
   const shortLabel=view==='month'?dateLabel(date,{month:'short',year:'numeric'}):days.length===1?dateLabel(date,{day:'numeric',month:'short'}):first.slice(0,7)===last.slice(0,7)?`${Number(first.slice(8))}–${dateLabel(last,{day:'numeric',month:'short'})}`:`${dateLabel(first,{day:'numeric',month:'short'})}–${dateLabel(last,{day:'numeric',month:'short'})}`;
   replaceChildren(selection,el('span',{class:'calendar-range-full',text:fullLabel}),el('span',{class:'calendar-range-short',text:shortLabel}));selection.title=fullLabel;
   shell.dataset.view=view;
   // Entry parameters open a tool once; subsequent tab visits use the current view.
   const entryParams=childEntryParams;childEntryParams={};
   if(tab==='planning')paintPlanning();else if(tab==='map'){mapMode=mapDefault(entryParams);if(mapMode==='tickets'){if(!childCleanup)await showTicketMap(entryParams);}else await paintMap();}else if(!childCleanup)await paintTours(entryParams);
   if(panelMode==='backlog')await showBacklog(true);else if(panelMode==='issues')showIssues(true);
   if(refreshPending&&editor?.dirty)notice.append(el('div',{class:'calendar-message info'},el('span',{text:'Le planning a évolué. Saisie conservée ; version vérifiée à l’enregistrement.'})));
   checkReminders();persist();fitViewport();shell.dataset.ready='true';
  }finally{signal?.removeEventListener('abort',abort);if(sequence===loadVersion){status.textContent='';shell.removeAttribute('aria-busy');}}
 }
 function paintPlanning(){
  paintMiniCalendar();
  const previous=canvas.querySelector('.calendar-grid-scroll');const previousScroll=previous?.scrollTop;
  replaceChildren(canvas,view==='month'?monthGrid():view==='resources'?resourceWeek():view==='agenda'?agendaGrid():timeGrid());
  const scroller=canvas.querySelector('.calendar-grid-scroll');if(scroller){const geometry=scroller.querySelector('[data-start-minute]'),first=occurrences.filter(item=>!item.allDay).sort((a,b)=>a.displayStart.localeCompare(b.displayStart))[0],target=first?Math.max(0,minuteOf(first.displayStart)-30):480;scroller.scrollTop=previousScroll??gridScroll??(geometry?Math.max(0,(target-Number(geometry.dataset.startMinute))*Number(geometry.dataset.pixelsPerMinute)):0);scroller.addEventListener('scroll',persist,{passive:true});}
  if(!occurrences.length)canvas.append(el('div',{class:'calendar-empty-hint'},icon('calendar'),el('span',{text:'Cliquez sur un créneau pour réserver une intervention, avec ou sans ticket.'})));
  markSelection();
 }
 function paintMiniCalendar(){
  const month=date.slice(0,7)+'-01',start=addDays(month,-((new Date(month+'T12:00:00').getDay()+6)%7));
  const label=new Intl.DateTimeFormat('fr-FR',{month:'long',year:'numeric'}).format(new Date(month+'T12:00:00'));
  const days=el('div',{class:'calendar-mini-days'},...['L','M','M','J','V','S','D'].map(text=>el('span',{class:'calendar-mini-weekday',text})));
  for(let index=0;index<42;index++){
   const day=addDays(start,index),current=day===date,isToday=day===today(displayZone());
   days.append(button(String(Number(day.slice(8))),action(async()=>{date=day;await periodChanged();}),{attributes:{class:`button calendar-mini-day ${current?'selected':''} ${isToday?'today':''} ${day.slice(0,7)!==date.slice(0,7)?'outside':''}`,'aria-label':dateLabel(day),'aria-pressed':String(current),'aria-current':isToday?'date':undefined}}));
  }
  const agendas=el('div',{class:'calendar-mini-agendas'});
  if(narrowed){const linked=input('',{type:'checkbox',checked:followSearch,'aria-label':'Limiter aux tickets de la recherche'});linked.addEventListener('change',action(async()=>{followSearch=linked.checked;await load();}));agendas.append(el('label',{},linked,el('span',{text:'Liés à la recherche'})));}
  const all=input('',{type:'checkbox',checked:!filters.mine&&!filters.technicians.length,'aria-label':'Tous les agendas'});
  all.addEventListener('change',action(async()=>{filters.mine=false;filters.technicians=[];await load();}));
  agendas.append(el('label',{},all,el('span',{text:'Tous les agendas'})));
  for(const resource of resources().filter(value=>value.active!==false)){
   const check=input('',{type:'checkbox',checked:selectedResourceKeys().length===0||selectedResourceKeys().includes(resource.key),'aria-label':resourceLabel(resource)});
   check.addEventListener('change',action(async()=>{const chosen=new Set(selectedResourceKeys().length?selectedResourceKeys():resources().filter(value=>value.active!==false).map(value=>value.key));check.checked?chosen.add(resource.key):chosen.delete(resource.key);if(!chosen.size){check.checked=true;notify('Conservez au moins un agenda visible.','info');return;}filters.mine=false;filters.technicians=[...chosen];await load();}));
   agendas.append(el('label',{},check,el('span',{text:resourceLabel(resource)})));
  }
  replaceChildren(mini,el('div',{class:'calendar-mini-heading'},el('strong',{text:label}),button('‹',action(async()=>{date=addMonths(date,-1);await periodChanged();}),{attributes:{'aria-label':'Mois précédent'}}),button('›',action(async()=>{date=addMonths(date,1);await periodChanged();}),{attributes:{'aria-label':'Mois suivant'}})),days,el('h3',{text:'Agendas'}),agendas,initial.ticketSearch?el('p',{class:'help',text:followSearch?'Interventions liées aux tickets de la recherche. Les conflits tiennent compte de tous les rendez-vous.':'Tous les rendez-vous des agendas choisis. La recherche reste disponible pour ajouter des tickets.'}):null);
 }
 function eventCard(item,{compact=false,style={},resize=false}={}){
  const conflict=issueFor(item),participants=(item.participantKeys||[]).map(labelFor),label=`${timeLabel(item)} · ${item.title} · ${participants.join(', ')||'À affecter'}`;
  const node=el('button',{type:'button',class:`calendar-event ${compact?'is-compact':''} state-${item.state} kind-${item.kind} ${conflict.length?'has-conflict':''} ${item.source==='tour'?'is-tour':''}`,style,dataset:{occurrenceKey:item.key,state:item.state,source:item.source},title:label,'aria-label':label,'aria-pressed':selected(item),draggable:!item.readOnly,onClick:action(()=>openOccurrence(item))},
   el('span',{class:'calendar-event-time',text:timeLabel(item)}),el('strong',{class:'calendar-event-title',text:item.title}),
   !compact?el('span',{class:'calendar-event-place',text:item.remote?'À distance':item.location||item.address||'Lieu à préciser'}):null,
   !compact?el('span',{class:'calendar-event-people',text:participants.join(' · ')||'À affecter'}):null,
   el('span',{class:'calendar-event-flags'},item.source==='tour'?icon('route'):null,item.recurring?el('span',{text:'↻',title:'Récurrente','aria-label':'Récurrente'}):null,conflict.length?el('span',{text:'!',title:conflict.map(issue=>issue.message).join('\n'),'aria-label':'Contrainte à vérifier'}):null,item.tickets?.length?el('span',{text:`${item.tickets.length} ticket${item.tickets.length===1?'':'s'}`}):null));
  node.addEventListener('dragstart',event=>{if(item.readOnly)return;dragKey=item.key;dragFrom=node.closest('[data-resource-key]')?.dataset.resourceKey??null;dragTicket=null;event.dataTransfer.effectAllowed='move';event.dataTransfer.setData('application/x-glpi-calendar',item.key);node.classList.add('is-dragging');});
  node.addEventListener('dragend',()=>{dragKey='';node.classList.remove('is-dragging');canvas.querySelectorAll('.is-drop-target').forEach(target=>target.classList.remove('is-drop-target'));});
  if(resize&&!item.readOnly&&!item.allDay){const handle=el('span',{class:'calendar-resize-handle',title:'Étirez pour modifier la durée. Les horaires sont également modifiables dans la fiche.','aria-hidden':'true',onClick:event=>event.stopPropagation()});handle.addEventListener('pointerdown',event=>beginResize(event,item,node));node.append(handle);}
  return node;
 }
 // minute null keeps the hour: a month cell or the row of a person says a day, never an hour.
 function dropTarget(node,day,minute=null,resource=null){
  node.addEventListener('dragover',event=>{if(!dragKey&&!dragTicket)return;event.preventDefault();event.dataTransfer.dropEffect=dragTicket?'copy':'move';node.classList.add('is-drop-target');});
  node.addEventListener('dragleave',event=>{if(!node.contains(event.relatedTarget))node.classList.remove('is-drop-target');});
  node.addEventListener('drop',event=>{event.preventDefault();event.stopPropagation();node.classList.remove('is-drop-target');const item=occurrences.find(value=>value.key===dragKey),ticket=dragTicket,from=dragFrom;dragKey='';dragFrom=null;dragTicket=null;if(ticket)void action(()=>createEvent({day,minute:minute??540,participant:resource||'',tickets:[ticket]}))();else if(item)void action(()=>moveOccurrence(item,atMinute(day,minute??minuteOf(item.displayStart)),{to:resource,from}))();});
 }
 function timeGrid(){
  const days=range().days;const timed=occurrences.filter(item=>!item.allDay);let start=7*60,end=20*60;
  for(const item of timed)for(const day of days){if(!intersectsDay(item,day))continue;const segment=daySegment(item,day);start=Math.min(start,Math.floor(segment.start/60)*60);end=Math.max(end,Math.ceil(segment.end/60)*60);}
  const pixels=1.1,height=(end-start)*pixels;
  const header=el('div',{class:'calendar-time-header',style:{gridTemplateColumns:`52px repeat(${days.length},minmax(112px,1fr))`}},el('span',{class:'calendar-time-corner',text:displayZone().split('/').at(-1)}),...days.map(day=>button('',action(async()=>{date=day;view='day';await periodChanged();}),{attributes:{class:`button calendar-day-title ${day===today(displayZone())?'is-today':''}`}})).map((node,index)=>{replaceChildren(node,el('span',{text:dateLabel(days[index],{weekday:'short'})}),el('strong',{text:dateLabel(days[index],{day:'numeric'})}));return node;}));
  const allDay=el('div',{class:'calendar-all-day',style:{gridTemplateColumns:`52px repeat(${days.length},minmax(112px,1fr))`}},el('span',{text:'Journée'}),...days.map(day=>{const column=el('div',{},...occurrences.filter(item=>item.allDay&&intersectsDay(item,day)).map(item=>eventCard(item,{compact:true})));dropTarget(column,day);return column;}));
  const axis=el('div',{class:'calendar-time-axis',style:{height:`${height}px`}},...Array.from({length:(end-start)/60+1},(_,index)=>el('span',{style:{top:`${index*60*pixels}px`},text:minuteLabel(start+index*60)})));
  const columns=days.map(day=>{
   const column=el('div',{class:`calendar-day-column ${day===today(displayZone())?'is-today':''}`,style:{height:`${height}px`},dataset:{day}});
   for(let minute=start;minute<end;minute+=30){const slot=el('button',{type:'button',class:'calendar-slot',style:{top:`${(minute-start)*pixels}px`,height:`${30*pixels}px`},'aria-label':`Créer une intervention le ${dateLabel(day,{weekday:'long',day:'numeric',month:'long'})} à ${minuteLabel(minute)}`,dataset:{slot:atMinute(day,minute)},onClick:action(()=>createEvent({day,minute}))});dropTarget(slot,day,minute);column.append(slot);}
   for(const segment of arrangeOverlaps(timed.filter(item=>intersectsDay(item,day)).map(item=>daySegment(item,day)))){
    column.append(eventCard(segment.occurrence,{style:{top:`${(segment.start-start)*pixels}px`,height:`${Math.max(25,(segment.end-segment.start)*pixels-3)}px`,left:`calc(${segment.column/segment.columns*100}% + 3px)`,width:`calc(${100/segment.columns}% - 6px)`},compact:segment.end-segment.start<55||days.length>1,resize:true}));
   }
   const now=new Date(),localNow=displayOccurrence({startUtc:now.toISOString(),endUtc:now.toISOString()},displayZone()).displayStart;
   if(localDay(localNow)===day&&minuteOf(localNow)>=start&&minuteOf(localNow)<end)column.append(el('div',{class:'calendar-now',style:{top:`${(minuteOf(localNow)-start)*pixels}px`},'aria-label':'Heure actuelle'}));
   return column;
  });
  return el('div',{class:'calendar-grid-scroll calendar-timeline-scroll',tabIndex:0,'aria-label':'Grille horaire'},header,allDay,el('div',{class:'calendar-time-grid',style:{gridTemplateColumns:`52px repeat(${days.length},minmax(112px,1fr))`},dataset:{pixelsPerMinute:pixels,startMinute:start}},axis,...columns));
 }
 function resourceWeek(){
  const days=range().days,people=resourceScope(),hasUnassigned=occurrences.some(item=>!item.participantKeys?.length);
  const rows=[...people.map(person=>({key:person.key,label:resourceLabel(person),resource:person})),...(hasUnassigned?[{key:'',label:'À affecter'}]:[])];
  if(!rows.length)return el('div',{class:'calendar-empty'},empty('Aucune intervention planifiée','Ajoutez les techniciens, puis réservez des interventions ou des indisponibilités.'),button('Ajouter un technicien',action(()=>showResources()),{primary:true,icon:'users'}));
  const body=el('div',{class:'calendar-resource-grid',style:{gridTemplateColumns:`140px repeat(${days.length},minmax(128px,1fr))`,minWidth:`${140+days.length*128}px`}},el('div',{class:'calendar-resource-corner',text:'Techniciens'}),...days.map(day=>el('div',{class:`calendar-resource-day ${day===today(displayZone())?'is-today':''}`},button(dateLabel(day),action(async()=>{date=day;view='day';await periodChanged();})))));
  for(const row of rows){
   const booked=occurrences.filter(item=>item.state!=='cancelled'&&(row.key?item.participantKeys?.includes(row.key):!item.participantKeys?.length));
   const duration=booked.reduce((sum,item)=>sum+(Date.parse(item.endUtc)-Date.parse(item.startUtc))/3600000,0);
   body.append(el('div',{class:'calendar-resource-label'},el('span',{class:'calendar-avatar',text:row.label.split(/[\s._-]+/).filter(Boolean).slice(0,2).map(part=>part[0]).join('').toUpperCase()}),el('strong',{text:row.label}),el('small',{text:`${hours(duration)} réservées`}),row.resource?.workPeriods?.length?el('small',{text:'Horaires déclarés'}):el('small',{class:'calendar-capacity-unknown',text:'Disponibilité non déclarée'})));
   for(const day of days){const items=booked.filter(item=>intersectsDay(item,day));const cell=el('div',{class:'calendar-resource-cell',dataset:{resourceKey:row.key,day}},...items.map(item=>eventCard(item,{compact:true})),button('+',action(()=>createEvent({day,participant:row.key})),{attributes:{class:'button calendar-cell-add','aria-label':`Planifier pour ${row.label} le ${dateLabel(day)}`}}));dropTarget(cell,day,null,row.key);body.append(cell);}
  }
  return el('div',{class:'calendar-grid-scroll calendar-resource-scroll',tabIndex:0,'aria-label':'Semaine par technicien'},body);
 }
 function monthGrid(){
  return el('div',{class:'calendar-month'},el('div',{class:'calendar-month-weekdays'},...['Lun.','Mar.','Mer.','Jeu.','Ven.','Sam.','Dim.'].map(text=>el('span',{text}))),el('div',{class:'calendar-month-grid'},...range().days.map(day=>{
   const items=occurrences.filter(item=>intersectsDay(item,day));const cell=el('section',{class:`calendar-month-day ${day.slice(0,7)!==date.slice(0,7)?'outside-month':''} ${day===today(displayZone())?'is-today':''}`,dataset:{day}},button(dateLabel(day,{day:'numeric'}),action(()=>createEvent({day})),{attributes:{class:'button calendar-month-number','aria-label':`Créer le ${dateLabel(day,{day:'numeric',month:'long'})}`}}),...items.slice(0,3).map(item=>eventCard(item,{compact:true})),items.length>3?button(`+ ${items.length-3} autre(s)`,action(async()=>{date=day;view='day';await periodChanged();}),{attributes:{class:'button calendar-month-more'}}):null);dropTarget(cell,day);return cell;
  })));
 }
 function agendaGrid(){
  const groups=range().days.map(day=>({day,items:occurrences.filter(item=>intersectsDay(item,day))})).filter(group=>group.items.length);
  if(!groups.length)return empty('Aucune intervention sur cette période','Ajoutez un rendez-vous libre ou planifiez un ticket depuis la file à organiser.');
  return el('div',{class:'calendar-agenda'},...groups.map(group=>el('section',{class:'calendar-agenda-day'},el('h3',{text:dateLabel(group.day,{weekday:'long',day:'numeric',month:'long'})}),...group.items.map(item=>el('article',{class:'calendar-agenda-row'},el('div',{class:'calendar-agenda-hour',text:item.allDay?'Journée':localTime(item.displayStart)}),eventCard(item),badge(stateLabels[item.state]||item.state,item.state==='done'?'success':item.state==='cancelled'?'':'info'))))));
 }
 async function showAgenda(){view='agenda';tab='planning';await clearChild();await load();}

 function beginResize(event,item,node){
  event.preventDefault();event.stopPropagation();if(event.button!==0)return;
  const startY=event.clientY,pixels=Number(node.closest('[data-pixels-per-minute]')?.dataset.pixelsPerMinute)||1.1,original=node.style.height;
  let delta=0,moved=false;const target=event.currentTarget;target.setPointerCapture?.(event.pointerId);
  const move=e=>{delta=Math.round((e.clientY-startY)/pixels/15)*15;const duration=wallMinutes(item.endLocal)-wallMinutes(item.startLocal);delta=Math.max(15-duration,Math.min(24*60,delta));moved=Math.abs(e.clientY-startY)>5;node.style.height=`${Math.max(25,parseFloat(original)+delta*pixels)}px`;node.classList.add('is-resizing');};
  const finish=e=>{target.removeEventListener('pointermove',move);target.removeEventListener('pointerup',finish);target.removeEventListener('pointercancel',cancel);target.releasePointerCapture?.(event.pointerId);node.style.height=original;node.classList.remove('is-resizing');if(moved&&delta)void action(()=>resizeOccurrence(item,wallAdd(item.endLocal,delta)))();};
  const cancel=()=>{delta=0;moved=false;finish();};target.addEventListener('pointermove',move);target.addEventListener('pointerup',finish);target.addEventListener('pointercancel',cancel);
 }
 async function moveOccurrence(item,newStart,{to=null,from=null}={}){
  if(item.readOnly)return openOccurrence(item);await guardEditor();
  if(item.timeZoneId!==displayZone()){await openOccurrence(item);notify('Modifiez les horaires dans la fiche : cette intervention utilise un autre fuseau horaire.','info');return;}
  const loaded=await call('calendar.item',{id:item.interventionId});const original=copy(loaded.intervention),next=occurrenceDraft(original,item);
  if(item.allDay)newStart=localDay(newStart)+'T00:00';
  next.startLocal=newStart;next.endLocal=wallAdd(newStart,wallMinutes(item.endLocal)-wallMinutes(item.startLocal));
  // From one person's row to another's, the visit changes hands. The other participants keep it.
  if(to!==null&&to!==from)next.participantKeys=[...new Set([...(item.participantKeys||[]).filter(key=>key!==from),...(to?[to]:[])])];
  await quickSave(original,next,item,`Déplacé au ${dateLabel(newStart,{weekday:'long',day:'numeric',month:'long'})}${item.allDay?'':`, ${localTime(newStart)}`}`);
 }
 async function resizeOccurrence(item,newEnd){await guardEditor();if(item.timeZoneId!==displayZone()){await openOccurrence(item);notify('Modifiez la durée dans la fiche : cette intervention utilise un autre fuseau horaire.','info');return;}const loaded=await call('calendar.item',{id:item.interventionId});const original=copy(loaded.intervention),next=occurrenceDraft(original,item);next.startLocal=item.startLocal;next.endLocal=newEnd;await quickSave(original,next,item,'Durée modifiée');}
 async function quickSave(original,next,item,message){
  const args={intervention:next,expectedRevision:original.revision,scope:original.recurrence?'occurrence':'series',occurrenceKey:item.key,originalStartLocal:item.originalStartLocal};
  const result=await call('calendar.save',args);
  if(!result.saved){await showEditor(next,{original,occurrence:item,scope:args.scope,issues:result.issues||[],conflictFingerprint:result.conflictFingerprint});return;}
  rememberUndo(original,result);await closePanel(true);
  // The visit is saved. A display that cannot refresh, because the record changed meanwhile, must not read as a failure to redo.
  let refreshed=true;try{await load();}catch(error){if(error?.name==='AbortError')throw error;refreshed=false;}
  notify(refreshed?message:`${message}. C’est enregistré ; l’affichage n’a pas pu suivre, rouvrez le planning.`);
 }
 function defaultIntervention({day=date,minute=540,participant='',tickets=[]}={}){
  const keys=participant?[participant]:filters.mine&&model?.personalTechnician?[model.personalTechnician]:selectedResourceKeys().length===1?selectedResourceKeys():[];
  const first=tickets[0];return{id:guid(),revision:0,title:first?`${tickets.length>1?`${tickets.length} tickets · `:''}${first.title||'Intervention'}`:'',kind:'intervention',startLocal:atMinute(day,minute),endLocal:atMinute(day,minute+60),timeZoneId:displayZone(),allDay:false,participantKeys:keys.length?keys:readKeys(first?.participantKeys),tickets:tickets.map(ticket=>({key:ticket.key,installation:ticket.installation,id:String(ticket.id||''),url:ticket.url||'',title:ticket.title||''})),siteId:first?.siteId||'',location:first?.location||'',address:first?.address||'',remote:false,state:'planned',notes:'',contact:'',equipment:'',requiredSkills:[],travelBeforeMinutes:0,travelAfterMinutes:0,reminderMinutes:15,recurrence:null,exceptions:[],history:[]};
 }
 async function createEvent(options={}){await guardEditor();if(tab==='tours'){await clearChild();tab='planning';updateTabs();paintPlanning();}await showEditor(defaultIntervention(options),{original:null});}
 async function openOccurrence(item){
  await guardEditor();if(item.readOnly||item.source==='tour'){await closePanel(true);openPanel('tour',item.title,el('div',{class:'calendar-panel-body'},toolbar(badge('Étape de tournée','info'),badge(stateLabels[item.state]||item.state)),el('h3',{text:`${dateLabel(item.displayStart)} · ${timeLabel(item)}`}),el('p',{text:item.location||item.address||'Lieu à préciser'}),el('p',{text:(item.participantKeys||[]).map(labelFor).join(' · ')}),el('p',{class:'help',text:'Cette réservation suit les horaires calculés de la tournée. Modifiez son étape pour conserver l’ordre des visites et les déplacements.'}),...(item.warnings||[]).map(text=>el('p',{class:'notice warning',text})),ticketChips(item.tickets||[],false)),[button('Préparer le matériel',action(()=>navigate('interventions',{tab:'preparation',fieldOccurrenceKey:item.key})),{icon:'layers'}),button('Fiches de la tournée',action(()=>navigate('interventions',{tab:'preparation',fieldTourId:item.tourId})),{icon:'log'}),button('Ouvrir la tournée',action(async()=>{await closePanel(true);await switchTab('tours',{tourId:item.tourId,terrainPanel:'planning'});}),{primary:true,icon:'route'})]);return;}
  const data=await call('calendar.item',{id:item.interventionId});const original=copy(data.intervention),draft=occurrenceDraft(original,item);
  await showEditor(draft,{original,occurrence:item,scope:original.recurrence?'occurrence':'series'});
 }
 async function openLinkedTicket(ticket){const found=await call('calendar.tickets',{ticketKey:ticket.key,limit:1}),row=found.tickets?.[0];if(row?.rowIndex>=0)return navigate('records',{rowIndex:row.rowIndex,revision:found.sourceRevision});if(row)return navigate('records',{ticketKey:ticket.key});notify(`Le ticket ${ticket.id} est absent du relevé courant et n’a pas de fiche conservée. Sa référence reste liée à l’intervention.`,'info');}
 function ticketChips(tickets,editable,onRemove){return el('div',{class:'calendar-ticket-chips'},...tickets.map(ticket=>el('div',{class:'calendar-ticket-chip'},button(`#${ticket.id||'?'} · ${ticket.title||'Ticket'}`,action(()=>openLinkedTicket(ticket)),{icon:'ticket',title:ticket.title,attributes:{class:'button calendar-ticket-link'}}),editable?button('Retirer',()=>onRemove(ticket.key),{icon:'close',attributes:{'aria-label':`Retirer le ticket ${ticket.id}`}}):null)));}

 async function showEditor(draft,{original=null,occurrence=null,scope='series',issues=[],conflictFingerprint=''}={}){
  await closePanel(true);editor={draft:copy(draft),original:original?copy(original):null,occurrence,scope,dirty:false,issues,conflictFingerprint,controls:null};
  const mine=editor,inputs={},body=el('form',{class:'calendar-editor-body calendar-panel-body',onSubmit:event=>event.preventDefault()}),feedback=el('div',{class:'calendar-editor-feedback','aria-live':'polite'}),suggestions=el('div',{class:'calendar-suggestions'});
  const control=(name,type='text',options={})=>{const node=type==='select'?select(options.options||[],mine.draft[name]):input(mine.draft[name],{type,...options});node.name=name;inputs[name]=node;return node;};
  const title=control('title','text',{required:true,maxLength:300,placeholder:'Objet de l’intervention'});
  const kind=control('kind','select',{options:Object.entries(kindLabels).map(([value,label])=>({value,label}))}),statusSelect=control('state','select',{options:Object.entries(stateLabels).map(([value,label])=>({value,label}))});
  const start=control('startLocal','datetime-local',{required:true,step:60}),end=control('endLocal','datetime-local',{required:true,step:60});
  const allDay=control('allDay','checkbox');allDay.checked=!!draft.allDay;
  allDay.addEventListener('change',()=>{if(allDay.checked){const first=localDay(start.value)||date,last=localDay(end.value);start.value=first+'T00:00';end.value=(last>first?last:addDays(first,1))+'T00:00';}mine.dirty=true;});
  const scopeSelect=select([{value:'occurrence',label:'Cette occurrence'},{value:'following',label:'Celle-ci et les suivantes'},{value:'series',label:'Toute la série'}],scope);scopeSelect.setAttribute('aria-label','Portée de la modification');
  if(original?.recurrence){body.append(field('Modifier',scopeSelect));scopeSelect.addEventListener('change',()=>{mine.scope=scopeSelect.value;mine.dirty=true;if(mine.scope==='series'){start.value=original.startLocal;end.value=original.endLocal;}else if(occurrence){start.value=occurrence.startLocal;end.value=occurrence.endLocal;}recurrenceBox.hidden=mine.scope==='occurrence';feedback.replaceChildren();});}
  body.append(feedback,field('Objet',title),el('div',{class:'calendar-form-pair'},field('Nature',kind),field('État',statusSelect)),el('div',{class:'calendar-form-pair calendar-date-fields'},field('Début',start),field('Fin',end)),el('label',{class:'calendar-check'},allDay,el('span',{text:'Toute la journée (fin exclusive à minuit)'})));
  if(occurrence?.warnings?.length)body.insertBefore(el('div',{class:'calendar-reference-notes'},...occurrence.warnings.map(text=>el('p',{class:'calendar-message info',text}))),title.closest('.field'));
  const people=el('div',{class:'calendar-participants'});const chosen=new Set(draft.participantKeys||[]);
  const renderPeople=()=>replaceChildren(people,...resources().filter(person=>person.active!==false||chosen.has(person.key)).map(person=>{const check=input('',{type:'checkbox',checked:chosen.has(person.key),'aria-label':`Participant ${resourceLabel(person)}`});check.addEventListener('change',()=>{check.checked?chosen.add(person.key):chosen.delete(person.key);mine.dirty=true;});return el('label',{class:'calendar-person-choice'},check,el('span',{class:'calendar-avatar small',text:resourceLabel(person).slice(0,2).toUpperCase()}),el('span',{text:resourceLabel(person)}));}));
  renderPeople();
  const personAdder=el('details',{class:'calendar-inline-add'},el('summary',{text:'Ajouter un technicien au planning'}));const personName=input('',{maxLength:200,placeholder:'Nom affiché','aria-label':'Nom du nouveau technicien'});
  personAdder.append(toolbar(personName,button('Ajouter',action(async()=>{if(!personName.value.trim())throw new Error('Renseignez le nom du technicien.');const result=await call('calendar.resource.save',{resource:{key:'manual:'+guid(),label:personName.value.trim(),teamKeys:[],timeZoneId:displayZone(),workPeriods:[],capacityDays:[],active:true},expectedRevision:0});const person=result.resource||result;model.resources=[...resources().filter(value=>value.key!==person.key),person];chosen.add(person.key);mine.dirty=true;personName.value='';renderPeople();personAdder.open=false;}))));
  body.append(el('fieldset',{class:'calendar-form-section'},el('legend',{text:'Techniciens'}),people,resources().length?null:el('p',{class:'help',text:'Création de techniciens disponible sans relevé de tickets.'}),personAdder,el('p',{class:'help',text:'Plusieurs participants partagent la même intervention. Sans participant, elle reste à affecter.'})));
  const siteOptions=[{value:'',label:'Lieu libre ou à préciser'},...(model?.sites||[]).map(site=>({value:site.id||site.key,label:site.label||site.name||site.id}))];
  if(draft.siteId&&!siteOptions.some(site=>site.value===draft.siteId))siteOptions.push({value:draft.siteId,label:draft.location||'Site conservé hors du référentiel'});
  const site=control('siteId','select',{options:siteOptions}),location=control('location','text',{maxLength:500}),address=control('address','text',{maxLength:1000}),remote=control('remote','checkbox');remote.checked=!!draft.remote;
  site.addEventListener('change',()=>{const selected=(model?.sites||[]).find(value=>(value.id||value.key)===site.value);if(selected){location.value=selected.label||selected.name||'';address.value=selected.address||'';}mine.dirty=true;});
  body.append(el('fieldset',{class:'calendar-form-section'},el('legend',{text:'Lieu'}),el('label',{class:'calendar-check'},remote,el('span',{text:'Intervention à distance'})),field('Site',site),field('Lieu / bâtiment',location),field('Adresse',address)));
  const exclusiveRoom=input('',{type:'checkbox'}),roomChoices=el('select',{multiple:true,size:4,'aria-label':'Autres salles compatibles'},
   ...siteOptions.filter(o=>o.value).map(o=>el('option',{value:o.value,text:o.label})));
  body.append(el('details',{},el('summary',{text:'Disponibilité commune avec une salle'}),
   el('label',{class:'calendar-check'},exclusiveRoom,el('span',{text:'Traiter le site choisi comme une salle exclusive pour les propositions'})),
   field('Autres salles compatibles à examiner (20 maximum)',roomChoices),el('p',{class:'help',text:'Choisissez les locaux adaptés à cette équipe et à son matériel. La recherche vérifie les occupations et les ouvertures déclarées, sans réserver.'})));
  let tickets=copy(draft.tickets||[]);const linked=el('div'),ticketSearch=input('',{type:'search',placeholder:'Identifiant ou titre','aria-label':'Rechercher un ticket à lier',maxLength:200}),ticketResults=el('div',{class:'calendar-ticket-results'});
  const paintLinks=()=>replaceChildren(linked,tickets.length?ticketChips(tickets,true,key=>{tickets=tickets.filter(ticket=>ticket.key!==key);mine.dirty=true;paintLinks();}):el('p',{class:'help',text:'Intervention sans ticket associé. Association ultérieure possible.'}));paintLinks();
  async function findTickets(){const result=await call('calendar.tickets',{...(initial.ticketSearch?{ticketSearch:initial.ticketSearch}:{}),search:ticketSearch.value,offset:0,limit:30});if(editor!==mine)return;replaceChildren(ticketResults,...(result.tickets||[]).filter(ticket=>!tickets.some(link=>link.key===ticket.key)).map(ticket=>button(`#${ticket.id} · ${ticket.title}`,()=>{if(tickets.length>=2000)throw new Error('Une intervention accepte au maximum 2 000 tickets.');tickets.push({key:ticket.key,installation:ticket.installation,id:String(ticket.id||''),url:ticket.url||'',title:ticket.title||''});mine.dirty=true;paintLinks();ticketResults.replaceChildren();},{attributes:{class:'button calendar-search-result'}})),!result.tickets?.length?el('p',{class:'help',text:'Aucun ticket trouvé dans les données disponibles.'}):null);}
  ticketSearch.addEventListener('keydown',event=>{if(event.key==='Enter'){event.preventDefault();void action(findTickets)();}});
  body.append(el('fieldset',{class:'calendar-form-section'},el('legend',{text:'Tickets liés'}),linked,toolbar(ticketSearch,button('Rechercher',action(findTickets),{icon:'search'})),ticketResults));
  const recurrenceBox=el('fieldset',{class:'calendar-form-section'},el('legend',{text:'Récurrence'}));recurrenceBox.hidden=!!original?.recurrence&&scope==='occurrence';
  const repeat=select([{value:'',label:'Une seule fois'},{value:'daily',label:'Chaque jour'},{value:'weekly',label:'Chaque semaine'},{value:'monthly',label:'Chaque mois'}],draft.recurrence?.frequency||''),interval=input(draft.recurrence?.interval||1,{type:'number',min:1,max:365,'aria-label':'Intervalle de récurrence'}),until=input(draft.recurrence?.until||'',{type:'date'}),count=input(draft.recurrence?.count??'',{type:'number',min:1,max:10000});
  const weekdays=new Set(draft.recurrence?.weekDays||[]),daysControls=el('div',{class:'calendar-weekday-options'},...['L','M','M','J','V','S','D'].map((label,index)=>{const check=input('',{type:'checkbox',checked:weekdays.has(index+1),'aria-label':['Lundi','Mardi','Mercredi','Jeudi','Vendredi','Samedi','Dimanche'][index]});check.addEventListener('change',()=>{check.checked?weekdays.add(index+1):weekdays.delete(index+1);mine.dirty=true;});return el('label',{},check,el('span',{text:label}));}));
  const recurringFields=el('div',{},field('Toutes les… (jours / semaines / mois)',interval),daysControls,el('div',{class:'calendar-form-pair'},field('Jusqu’au (inclus)',until),field('Nombre maximal',count)),el('p',{class:'help',text:'Une fin ou un nombre d’occurrences peut être précisé. Une modification conserve l’identité des autres occurrences.'}));recurringFields.hidden=!repeat.value;daysControls.hidden=repeat.value!=='weekly';repeat.addEventListener('change',()=>{recurringFields.hidden=!repeat.value;daysControls.hidden=repeat.value!=='weekly';mine.dirty=true;});
  let exceptionValues=copy(draft.exceptions||[]);const exceptionList=el('div',{class:'calendar-exception-list'}),exceptionOriginal=input('',{type:'datetime-local',step:60}),exceptionMode=select([{value:'cancel',label:'Exclure cette date'},{value:'replace',label:'Remplacer son horaire'}]),exceptionStart=input('',{type:'datetime-local',step:60}),exceptionEnd=input('',{type:'datetime-local',step:60});
  const replacementFields=el('div',{class:'calendar-form-pair calendar-date-fields',hidden:true},field('Début de remplacement',exceptionStart),field('Fin de remplacement',exceptionEnd));exceptionMode.addEventListener('change',()=>replacementFields.hidden=exceptionMode.value!=='replace');
  function paintExceptions(){replaceChildren(exceptionList,...exceptionValues.map(value=>el('div',{class:'calendar-exception'},el('span',{},el('strong',{text:`${dateLabel(value.originalStartLocal)} · ${localTime(value.originalStartLocal)}`}),el('small',{text:value.cancelled?'Occurrence exclue':`${dateLabel(value.replacement?.startLocal)} · ${localTime(value.replacement?.startLocal)}–${localTime(value.replacement?.endLocal)}`})),button('Retirer',()=>{exceptionValues=exceptionValues.filter(item=>item.originalStartLocal!==value.originalStartLocal);mine.dirty=true;editorState();paintExceptions();},{icon:'close',attributes:{'aria-label':`Retirer l’exception du ${value.originalStartLocal}`}}))));}
  paintExceptions();recurringFields.append(el('details',{class:'calendar-exception-tools'},el('summary',{text:'Exceptions de la série'}),el('p',{class:'help',text:'L’horaire d’origine identifie l’occurrence récurrente. Exclusion ou déplacement possible, y compris lors d’un changement d’heure.'}),exceptionList,field('Début d’origine de l’occurrence',exceptionOriginal),field('Exception',exceptionMode),replacementFields,button('Ajouter l’exception',action(()=>{if(!exceptionOriginal.value)throw new Error('Renseignez le début d’origine de l’occurrence.');let replacement=null;if(exceptionMode.value==='replace'){if(!exceptionStart.value||!exceptionEnd.value||exceptionEnd.value<=exceptionStart.value)throw new Error('Précisez un début et une fin de remplacement valides.');replacement=read();replacement.startLocal=exceptionStart.value;replacement.endLocal=exceptionEnd.value;replacement.recurrence=null;replacement.exceptions=[];replacement.history=[];}exceptionValues=exceptionValues.filter(value=>value.originalStartLocal!==exceptionOriginal.value);exceptionValues.push({originalStartLocal:exceptionOriginal.value,cancelled:exceptionMode.value==='cancel',replacement});mine.dirty=true;editorState();paintExceptions();exceptionOriginal.value='';}),{icon:'plus'})));
  recurrenceBox.append(field('Répéter',repeat),recurringFields);body.append(recurrenceBox);
  const notes=control('notes','text',{multiline:true,rows:4,maxLength:8000}),contact=control('contact','text',{maxLength:2000}),equipment=control('equipment','text',{maxLength:2000}),skills=input((draft.requiredSkills||[]).join(' ; '),{maxLength:4000}),travelBefore=control('travelBeforeMinutes','number',{min:0,max:1440}),travelAfter=control('travelAfterMinutes','number',{min:0,max:1440}),reminder=control('reminderMinutes','number',{min:0,max:10080,placeholder:'Aucun'}),zone=control('timeZoneId','text',{required:true,maxLength:120});
  const offsetStart=control('startOffsetMinutes','number',{min:-840,max:840,placeholder:'Automatique'}),offsetEnd=control('endOffsetMinutes','number',{min:-840,max:840,placeholder:'Automatique'});
  body.append(el('details',{class:'calendar-form-section calendar-details'},el('summary',{text:'Préparation, déplacements et rappels'}),field('Consignes / notes',notes),field('Contact',contact),field('Matériel à prévoir',equipment),field('Compétences (séparées par ;)',skills),el('div',{class:'calendar-form-pair'},field('Trajet avant (min)',travelBefore),field('Trajet après (min)',travelAfter)),field('Rappel avant le début (min)',reminder)),el('details',{class:'calendar-form-section calendar-details'},el('summary',{text:'Fuseau horaire'}),field('Fuseau',zone),el('p',{class:'help',text:'Les rendez-vous sont enregistrés avec leur fuseau. Une heure inexistante au changement d’heure est refusée.'}),el('div',{class:'calendar-form-pair'},field('Décalage UTC au début (min)',offsetStart),field('Décalage UTC à la fin (min)',offsetEnd)),el('p',{class:'help',text:'Laissez vide, sauf si une heure se répète lors du passage à l’heure d’hiver. Ex. UTC+2 = 120.'})));
  if(draft.history?.length)body.append(el('details',{class:'calendar-form-section calendar-details'},el('summary',{text:'Historique des modifications'}),el('div',{class:'calendar-history'},...draft.history.slice(-12).reverse().map(change=>el('p',{},el('strong',{text:`${formatDate(change.atUtc)} · ${change.actor||'Utilisateur'}`}),el('span',{text:change.detail||change.action}))))));
  body.append(suggestions);
  function read(){if(!body.reportValidity())throw new Error('Vérifiez les champs du formulaire.');const value=copy(mine.draft);for(const [name,control]of Object.entries(inputs)){if(control.type==='checkbox')value[name]=control.checked;else if(control.type==='number')value[name]=control.value===''?null:Number(control.value);else value[name]=control.value;}value.title=value.title.trim();value.participantKeys=[...chosen];value.tickets=copy(tickets);value.requiredSkills=skills.value.split(/[;\n]/).map(value=>value.trim()).filter(Boolean);value.recurrence=repeat.value?{frequency:repeat.value,interval:Number(interval.value)||1,weekDays:repeat.value==='weekly'?[...weekdays]:[],until:until.value,count:count.value===''?null:Number(count.value)}:null;value.exceptions=copy(exceptionValues);value.travelBeforeMinutes??=0;value.travelAfterMinutes??=0;return value;}
  function saveArgs(){return{intervention:read(),reviewExceptions:mine.scope!=='occurrence',expectedRevision:mine.original?.revision||0,scope:mine.scope,occurrenceKey:mine.occurrence?.key,originalStartLocal:mine.occurrence?.originalStartLocal};}
  function paintIssues(values,requiresConfirmation=false,fingerprint=mine.conflictFingerprint){mine.issues=values;mine.conflictFingerprint=fingerprint;replaceChildren(feedback,...values.map(issue=>el('div',{class:`calendar-message ${severe(issue)?issue.severity:'info'}`},icon(severe(issue)?'shield':'help'),el('span',{text:issue.message}))),requiresConfirmation?button('Enregistrer malgré les conflits',action(()=>save(true)),{danger:true,attributes:{dataset:{calendarAction:'override'}}}):null);feedback.dataset.requiresConfirmation=String(requiresConfirmation);}
  async function save(allowConflicts=false){if(mutation)return;const args=saveArgs();
   if(args.reviewExceptions&&mine.original?.exceptions?.length&&!allowConflicts){
    const checked=await call('calendar.preview',args);
    if(editor!==mine||JSON.stringify(saveArgs())!==JSON.stringify(args))return;
    if(!await confirm('Examiner les dérogations de la série',exceptionImpact(checked),'Valider ces exceptions'))return;
   }
   mutation=true;body.inert=true;panel.setAttribute('aria-busy','true');try{const result=await call('calendar.save',{...args,allowConflicts,conflictFingerprint:allowConflicts?mine.conflictFingerprint:undefined});if(editor!==mine)return;if(!result.saved){paintIssues(result.issues||[],result.requiresConfirmation===true&&!result.requiresCorrection,result.conflictFingerprint);feedback.scrollIntoView({block:'nearest'});return;}rememberUndo(mine.original,result,mine.scope);mine.dirty=false;await closePanel(true);await load();notify('Intervention enregistrée dans le planning.');}finally{mutation=false;body.inert=false;panel.removeAttribute('aria-busy');}}
  function exceptionImpact(result){
   const initial=mine.original?.exceptions||[], next=result.exceptions||[];
   const lines=next.map(item=>item.originalStartLocal+' → '+(item.cancelled?'exclue':item.start+' – '+item.end));
   const removed=initial.filter(item=>!exceptionValues.some(e=>e.originalStartLocal===item.originalStartLocal));
   return ['Après modification · '+next.length+' dérogation(s) conservée(s) sur '+initial.length+' initiale(s).',
    ...lines,...removed.map(e=>e.originalStartLocal+' → dérogation retirée'),
    next.length<exceptionValues.length?'Certaines occurrences ne figurent plus dans la nouvelle période.':'',
    'Pour changer ce choix, revenez aux exceptions de la série.'].filter(Boolean).join('\n');
  }
  async function preview(){
   const result=await call('calendar.preview',saveArgs());paintIssues(result.issues||[],false);
   if(!result.issues?.length)replaceChildren(feedback,el('div',{class:'calendar-message success',text:'Aucune contrainte détectée sur ce créneau.'}));
   if(mine.scope!=='occurrence'&&(exceptionValues.length||mine.original?.exceptions?.length))feedback.append(el('pre',{class:'work-text',text:exceptionImpact(result)}));
  }
  async function suggest(){
   const value=read(),request={intervention:value,from:localDay(value.startLocal),to:addDays(localDay(value.startLocal),14),limit:6,expectedRevision:mine.original?.revision||0,scope:mine.scope,originalStartLocal:mine.occurrence?.originalStartLocal,timeZoneId:value.timeZoneId,exclusiveRoom:exclusiveRoom.checked,compatibleRooms:[...roomChoices.selectedOptions].map(o=>o.value)};
   const result=await call('calendar.suggest',request);
   if(editor!==mine||JSON.stringify(read())!==JSON.stringify(value)||exclusiveRoom.checked!==request.exclusiveRoom)return;
   const slots=result.suggestions||[], rejected=result.rejected||[];
   function choose(slot){
    start.value=slot.startLocal;end.value=slot.endLocal;
    if(slot.alternative){site.value=slot.alternative;site.dispatchEvent(new Event('change'));}
    mine.dirty=true;mine.conflictFingerprint='';suggestions.replaceChildren();feedback.replaceChildren();editorState();
   }
   const label=slot=>dateLabel(slot.startLocal)+' · '+localTime(slot.startLocal)+'–'+localTime(slot.endLocal);
   const report=el('div'),detail=el('details',{},el('summary',{text:rejected.length+' créneaux écartés · examiner les contraintes'}),report);
   function page(offset){replaceChildren(report,...rejected.slice(offset,offset+20).map(slot=>el('p',{},el('strong',{text:label(slot)}),el('span',{text:' · '+slot.reasons.join(' · ')}),
    slot.alternative?button('Essayer '+slot.room+' au même horaire',()=>choose(slot)):null)),
    toolbar(button('Précédent',()=>page(offset-20),{disabled:offset===0}),button('Suivant',()=>page(offset+20),{disabled:offset+20>=rejected.length})));}page(0);
   const delta=slot=>Math.abs(Date.parse(slot.startLocal+'Z')-Date.parse(value.startLocal+'Z'))/60000;
   const byDistance=(x,y)=>delta(x)-delta(y);
   const alternative=rejected.filter(s=>s.alternative).sort(byDistance)[0];
   const options=[...slots,...rejected.filter(s=>s.alternative)];
   const fieldsChanged=s=>Number(!!s.alternative)+Number(s.startLocal!==value.startLocal);
   const nearest=options.sort((x,y)=>fieldsChanged(x)-fieldsChanged(y)||byDistance(x,y))[0];
   const obstacles=slot=>slot.constraints?.reduce((sum,c)=>sum+c.count,0)||slot.reasons.length;
   const closest=[...rejected].sort((a,b)=>obstacles(a)-obstacles(b)||byDistance(a,b))[0];
   const recommendation=nearest
    ?el('div',{class:'calendar-message info'},el('strong',{text:'Changement minimal proposé · '+(nearest.alternative?'salle '+nearest.room+' · ':'')+label(nearest)}),
      el('p',{text:(delta(nearest)?'Décalage de '+delta(nearest)+' min. ':'Horaire conservé. ')+'Durée et participants conservés. Priorité au nombre de champs modifiés puis au décalage. Aucun enregistrement automatique.'}),
      button('Essayer dans le brouillon',()=>choose(nearest)))
    :closest?el('div',{class:'calendar-message warning'},el('strong',{text:'À examiner en premier · '+label(closest)}),
      el('p',{text:'Le moins de contraintes à lever ('+obstacles(closest)+'), puis le plus proche de la demande. '+closest.reasons.join(' · ')}),
      button('Examiner ce créneau dans le brouillon',()=>choose(closest))):null;
   replaceChildren(suggestions,el('h3',{text:'Créneaux communs pour cette occurrence'}),el('p',{class:'help',text:result.note}),
    recommendation,
    ...slots.map(slot=>button(label(slot)+' · '+[...slot.reasons,...slot.warnings].join(' · '),()=>choose(slot),{attributes:{class:'button calendar-suggestion'}})),
    !slots.length?el('p',{class:'help',text:'Aucun créneau compatible trouvé sur 14 jours. Examinez les contraintes ci-dessous.'}):null,
    alternative&&nearest!==alternative?button('Essayer une autre salle pour le '+label(alternative)+' · '+alternative.room,()=>choose(alternative)):null,
    rejected.length?detail:null);suggestions.scrollIntoView({block:'nearest'});
  }
  const actions=[button('Enregistrer',action(()=>save()),{primary:true,icon:'check',attributes:{dataset:{calendarAction:'save'}}}),button('Vérifier',action(preview),{icon:'shield'}),button('Proposer un créneau',action(suggest),{icon:'spark'})];
  if(original){actions.push(button('Dupliquer',action(async()=>{const value=read();value.id=guid();value.revision=0;value.title+=' · copie';value.history=[];value.exceptions=[];await showEditor(value,{original:null});}),{icon:'layers'}),button('Supprimer',action(async()=>{if(!await confirm('Supprimer cette réservation ?',original.recurrence?`La portée choisie est « ${scopeSelect.selectedOptions[0].textContent} ». Les tickets liés restent inchangés.`:'Cette réservation sera retirée du planning.','Supprimer'))return;const result=await call('calendar.remove',{id:original.id,expectedRevision:original.revision,scope:mine.scope,occurrenceKey:occurrence?.key,originalStartLocal:occurrence?.originalStartLocal});rememberUndo(original,result);mine.dirty=false;await closePanel(true);await load();notify('Réservation supprimée.');}),{danger:true}));}
  actions.push(button('Annuler',action(()=>closePanel())));
  openPanel('editor',original?'Modifier l’intervention':'Nouvelle intervention',body,actions);mine.controls={read,saveArgs};
  body.addEventListener('input',event=>{if(event.target!==ticketSearch&&event.target!==personName){mine.dirty=true;mine.conflictFingerprint='';feedback.replaceChildren();suggestions.replaceChildren();editorState();}});
  body.addEventListener('change',()=>{mine.dirty=true;mine.conflictFingerprint='';editorState();});
  if(issues.length)paintIssues(issues,issues.some(severe));markSelection();title.focus({preventScroll:true});
 }

 function rememberUndo(previous,result){undo=result.undoToken?{token:result.undoToken}:null;paintUndo();}
 function paintUndo(){replaceChildren(undoHost,undo?el('div',{class:'calendar-undo-line'},icon('check'),el('span',{text:'Dernière modification enregistrée'}),button('Annuler cette modification',action(async()=>{await guardEditor();await call('calendar.undo',{token:undo.token});undo=null;paintUndo();await closePanel(true);await load();notify('La dernière modification a été annulée.');}),{attributes:{dataset:{calendarAction:'undo'}}}),button('Masquer',()=>{undo=null;paintUndo();},{icon:'close',attributes:{'aria-label':'Masquer l’annulation'}})):null);}

 async function showFilters(){
  await guardEditor();await closePanel(true);const chosenPeople=new Set(filters.technicians),chosenTeams=new Set(filters.teams);
  const mine=input('',{type:'checkbox',checked:filters.mine,'aria-label':'Uniquement mon planning'}),query=input('',{type:'search',placeholder:'Rechercher une équipe ou un technicien','aria-label':'Rechercher dans le périmètre'});
  const choices=el('div',{class:'calendar-filter-choices'}),people=resources(),teams=model?.teams||[];
  const rows=[];
  function list(title,values,chosen){const section=el('fieldset',{},el('legend',{text:title}));for(const value of values){const label=value.label||value.key,check=input('',{type:'checkbox',checked:chosen.has(value.key),'aria-label':label});check.addEventListener('change',()=>{check.checked?chosen.add(value.key):chosen.delete(value.key);mine.checked=false;});const row=el('label',{class:'calendar-filter-choice'},check,el('span',{text:label}));rows.push({node:row,text:label.toLocaleLowerCase('fr')});section.append(row);}return section;}
  choices.append(list('Équipes',teams,chosenTeams),list('Techniciens',people.map(resource=>({key:resource.key,label:resourceLabel(resource)})),chosenPeople));
  query.addEventListener('input',()=>rows.forEach(row=>row.node.hidden=!row.text.includes(query.value.toLocaleLowerCase('fr'))));
  openPanel('filters','Périmètre commun',el('div',{class:'calendar-panel-body'},el('label',{class:'calendar-check'},mine,el('span',{text:'Uniquement mon planning'})),query,el('p',{class:'help',text:'Cumulez plusieurs équipes et plusieurs techniciens. Sans choix, le planning commun est affiché.'}),choices),[
   button('Appliquer',action(async()=>{filters={mine:mine.checked,teams:[...chosenTeams],technicians:[...chosenPeople]};await closePanel(true);persist();await load();}),{primary:true,icon:'check'}),
   button('Tout afficher',action(async()=>{filters={mine:false,teams:[],technicians:[]};await closePanel(true);persist();await load();}))
  ]);
 }
 async function showBacklog(refresh=false){
  if(!refresh){await guardEditor();await closePanel(true);}const query=input('',{type:'search',maxLength:200,placeholder:'Identifiant ou titre','aria-label':'Rechercher un ticket à planifier'}),rows=el('div',{class:'calendar-backlog-list'}),selectedTickets=new Map(),count=el('p',{class:'help'});let offset=0,results=null;
  const create=button('Planifier la sélection',action(()=>createEvent({tickets:[...selectedTickets.values()]})),{primary:true,icon:'calendar',disabled:true});
  const paint=()=>{
   const tickets=results?.tickets||model?.backlog||[];replaceChildren(rows,...tickets.map(ticket=>{const selected=input('',{type:'checkbox',checked:selectedTickets.has(ticket.key),'aria-label':`Choisir le ticket ${ticket.id}`});selected.addEventListener('change',()=>{selected.checked?selectedTickets.set(ticket.key,ticket):selectedTickets.delete(ticket.key);create.disabled=!selectedTickets.size;count.textContent=`${formatNumber(selectedTickets.size)} ticket(s) sélectionné(s)`;});const row=el('article',{class:'calendar-backlog-row',draggable:true,dataset:{ticketKey:ticket.key}},selected,el('div',{},el('strong',{text:`#${ticket.id} · ${ticket.title||'Sans titre'}`}),el('small',{text:[ticket.type,ticket.location].filter(Boolean).join(' · ')})),button('Planifier',action(()=>createEvent({tickets:[ticket]})),{icon:'plus'}));row.addEventListener('dragstart',event=>{dragTicket=ticket;dragKey='';event.dataTransfer.effectAllowed='copy';event.dataTransfer.setData('application/x-glpi-calendar-ticket',ticket.key);});row.addEventListener('dragend',()=>dragTicket=null);return row;}),!tickets.length?empty('La file est vide','Chargez un relevé pour planifier ses tickets. Les interventions libres restent disponibles.'):null);};
  const pager=el('div',{class:'calendar-backlog-pager'});
  async function search(){results=await call('calendar.tickets',{...request(),...(initial.ticketSearch?{ticketSearch:initial.ticketSearch}:{}),search:query.value,offset,limit:30,unplanned:true,technicians:selectedResourceKeys(),teams:filters.teams});if(panelMode!=='backlog')return;paint();replaceChildren(pager,button('Précédent',action(async()=>{offset=Math.max(0,offset-30);await search();}),{disabled:offset===0}),el('span',{text:`${Math.min(offset+1,results.total||0)}–${Math.min(offset+30,results.total||0)} / ${formatNumber(results.total)}`}),button('Suivant',action(async()=>{offset+=30;await search();}),{disabled:offset+30>=(results.total||0)}));}
  query.addEventListener('keydown',event=>{if(event.key==='Enter'){event.preventDefault();offset=0;void action(search)();}});
  const unassigned=occurrences.filter(item=>item.source==='calendar'&&item.state!=='cancelled'&&!item.participantKeys?.length);
  openPanel('backlog','À organiser',el('div',{class:'calendar-panel-body'},unassigned.length?el('section',{class:'calendar-unassigned'},el('h3',{text:'Interventions sans technicien'}),...unassigned.map(item=>eventCard(item,{compact:true}))):null,el('h3',{text:'Tickets sans intervention prévue'}),el('p',{class:'help',text:'Glissez un ticket sur le calendrier ou réunissez plusieurs tickets dans la même intervention.'}),toolbar(query,button('Rechercher',action(async()=>{offset=0;await search();}),{icon:'search'})),count,rows,pager),[create,button('Intervention libre',action(()=>createEvent()),{icon:'plus'})]);paint();await search();
 }
 function showIssues(refresh=false){
  const draw=()=>{const issues=model?.issues||[];openPanel('issues','Contraintes du planning',el('div',{class:'calendar-panel-body'},el('p',{class:'help',text:'Les contrôles regroupent toutes les réservations et les étapes de tournée connues. Une disponibilité non déclarée reste inconnue.'}),...issues.map(issue=>el('article',{class:`calendar-constraint ${severe(issue)?'warning':'info'}`},el('strong',{text:issue.participantKey?labelFor(issue.participantKey):'Planning'}),el('p',{text:issue.message}),...(issue.occurrenceKeys||[]).map(key=>occurrences.find(item=>item.key===key)).filter(Boolean).map(item=>button(item.title,action(()=>openOccurrence(item)),{icon:'calendar'})))),!issues.length?empty('Aucun point de vigilance','Aucune contrainte signalée sur la période et le périmètre affichés.'):null));};
  if(refresh)return draw();return action(async()=>{await guardEditor();await closePanel(true);draw();})();
 }
 async function showResources(){
  await guardEditor();await closePanel(true);const body=el('div',{class:'calendar-panel-body'}),list=el('div',{class:'calendar-resource-list'});
  body.append(el('p',{class:'help',text:'Les horaires et capacités sont déclarés, jamais déduits du nombre de tickets.'}),
   ctx.chooseIdentity?button(model?.personalTechnician?'Changer l’identité':'Choisir l’identité',()=>ctx.chooseIdentity(),{icon:'users'}):null,
   button('Ajouter un technicien',action(()=>editResource(null)),{primary:true,icon:'plus'}),list);
  replaceChildren(list,...resources().map(person=>el('article',{class:'calendar-resource-list-item'},el('span',{class:'calendar-avatar',text:resourceLabel(person).slice(0,2).toUpperCase()}),el('div',{},el('strong',{text:resourceLabel(person)}),el('small',{text:person.workPeriods?.length?`${person.workPeriods.length} plage(s) déclarée(s)`:'Disponibilité non déclarée'})),button('Modifier',action(()=>editResource(person))))));openPanel('resources','Techniciens et disponibilités',body);
 }
 async function editResource(person){
  const original=person?copy(person):null,draft=copy(person||{key:'manual:'+guid(),label:'',teamKeys:[],timeZoneId:displayZone(),active:true,workPeriods:[],capacityDays:[]}),body=el('form',{class:'calendar-panel-body calendar-resource-editor',onSubmit:event=>event.preventDefault()});
  editor={dirty:false};const resourceEditor=editor;const changedResource=()=>{resourceEditor.dirty=true;editorState();};body.addEventListener('input',changedResource);body.addEventListener('change',changedResource);body.addEventListener('click',event=>{if(event.target.closest('.button'))changedResource();});
  const name=input(draft.label,{required:true,maxLength:200}),zone=input(draft.timeZoneId,{required:true,maxLength:120}),active=input('',{type:'checkbox',checked:draft.active!==false});
  const teamKeys=new Set(draft.teamKeys||[]),teams=el('div',{class:'calendar-participants'},...(model?.teams||[]).map(team=>{const check=input('',{type:'checkbox',checked:teamKeys.has(team.key)});check.addEventListener('change',()=>check.checked?teamKeys.add(team.key):teamKeys.delete(team.key));return el('label',{class:'calendar-check'},check,el('span',{text:team.label}));}));
  const periodRows=[],periodHost=el('div',{class:'calendar-availability-rows'}),exceptionRows=[],exceptionHost=el('div',{class:'calendar-availability-rows'});
  function addPeriod(value={day:1,startMinute:540,endMinute:720,capacityMinutes:null}){const day=select(['Lundi','Mardi','Mercredi','Jeudi','Vendredi','Samedi','Dimanche'].map((label,index)=>({value:String(index+1),label})),String(value.day)),start=input(minuteLabel(value.startMinute),{type:'time',required:true,'aria-label':'Début de disponibilité'}),end=input(minuteLabel(value.endMinute),{type:'time',required:true,'aria-label':'Fin de disponibilité'}),capacity=input(value.capacityMinutes??'',{type:'number',min:0,max:1440,placeholder:'Non déclarée','aria-label':'Capacité en minutes'});const row={day,start,end,capacity};const node=el('div',{class:'calendar-availability-row'},day,start,end,capacity,button('Retirer',()=>{periodRows.splice(periodRows.indexOf(row),1);node.remove();},{icon:'close'}));row.node=node;periodRows.push(row);periodHost.append(node);}
  function addException(value={date:'',morningMinutes:null,afternoonMinutes:null}){const date=input(value.date,{type:'date',required:true,'aria-label':'Date d’exception'}),morning=input(value.morningMinutes??'',{type:'number',min:0,max:720,placeholder:'Non déclarée','aria-label':'Capacité du matin'}),afternoon=input(value.afternoonMinutes??'',{type:'number',min:0,max:720,placeholder:'Non déclarée','aria-label':'Capacité de l’après-midi'});const row={date,morning,afternoon};const node=el('div',{class:'calendar-availability-row exception'},date,morning,afternoon,button('Retirer',()=>{exceptionRows.splice(exceptionRows.indexOf(row),1);node.remove();},{icon:'close'}));exceptionRows.push(row);exceptionHost.append(node);}
  (draft.workPeriods||[]).forEach(addPeriod);(draft.capacityDays||[]).forEach(addException);
  body.append(field('Nom affiché',name),field('Fuseau',zone),el('label',{class:'calendar-check'},active,el('span',{text:'Technicien actif dans le planning'})),el('fieldset',{class:'calendar-form-section'},el('legend',{text:'Équipes'}),teams),el('fieldset',{class:'calendar-form-section'},el('legend',{text:'Disponibilités hebdomadaires'}),el('p',{class:'help',text:'Une ligne = un jour, une heure de début, une heure de fin et une capacité facultative en minutes.'}),periodHost,toolbar(button('Ajouter une plage',()=>addPeriod(),{icon:'plus'}),button('Semaine type 9–12 h / 13–17 h',()=>{periodRows.splice(0);periodHost.replaceChildren();for(let day=1;day<=5;day++){addPeriod({day,startMinute:540,endMinute:720,capacityMinutes:180});addPeriod({day,startMinute:780,endMinute:1020,capacityMinutes:240});}}))),el('fieldset',{class:'calendar-form-section'},el('legend',{text:'Capacités exceptionnelles'}),el('p',{class:'help',text:'Date, capacité du matin puis de l’après-midi en minutes. Zéro = aucune capacité ; vide = non déclarée. Réservez une indisponibilité dans le calendrier pour bloquer une plage précise.'}),exceptionHost,button('Ajouter une date',()=>addException(),{icon:'plus'})));
  openPanel('resources','Disponibilités du technicien',body,[button('Enregistrer',action(async()=>{if(!body.reportValidity())return;const next={...draft,label:name.value.trim(),timeZoneId:zone.value,active:active.checked,teamKeys:[...teamKeys],workPeriods:periodRows.map(row=>({day:Number(row.day.value),startMinute:minuteOf('2000-01-01T'+row.start.value),endMinute:minuteOf('2000-01-01T'+row.end.value),capacityMinutes:row.capacity.value===''?null:Number(row.capacity.value)})),capacityDays:exceptionRows.map(row=>({date:row.date.value,morningMinutes:row.morning.value===''?null:Number(row.morning.value),afternoonMinutes:row.afternoon.value===''?null:Number(row.afternoon.value)}))};await call('calendar.resource.save',{resource:next,expectedRevision:original?.revision||0});resourceEditor.dirty=false;await load();await showResources();notify('Disponibilités enregistrées.');}),{primary:true,icon:'check'}),button('Retour',action(()=>showResources()))]);
 }
 async function showReminders(){
  await guardEditor();await closePanel(true);const result=await call('calendar.reminders.check',{scope:filters.mine?'mine':'all'});const items=(result.items||[]).map(item=>displayOccurrence(item,displayZone()));openPanel('reminders','Rappels d’interventions',el('div',{class:'calendar-panel-body'},el('p',{class:'help',text:'Les rappels suivent le délai choisi dans chaque intervention. Ils ne remplacent pas les réservations du calendrier.'}),...items.map(item=>eventCard(item)),!items.length?empty('Aucun rappel à traiter','Choisissez un délai de rappel dans la préparation d’une intervention.'):null));
 }
 function checkReminders(){
  const now=Date.now();for(const item of occurrences){if(item.state==='cancelled'||item.state==='done'||item.reminderMinutes==null)continue;const start=Date.parse(item.startUtc),key=`${item.key}:${item.revision}`;if(start>=now&&start-now<=item.reminderMinutes*60000&&!notified.has(key)&&(!filters.mine||!model?.personalTechnician||item.participantKeys?.includes(model.personalTechnician))){notified.add(key);notify(`Intervention à ${localTime(item.displayStart)} : ${item.title}`,'info');}}
 }
 async function exportCalendar(format='ics'){const result=await call('calendar.export',{...request(),format});if(!result?.cancelled)notify(format==='html'?'Fiches d’intervention exportées.':'Calendrier exporté.');}

 async function showBatchShift(){
  await guardEditor();await closePanel(true);const candidates=occurrences.filter(item=>!item.readOnly&&item.source==='calendar'&&item.state!=='cancelled'),chosen=new Set(),days=input(0,{type:'number',min:-366,max:366,'aria-label':'Décalage en jours'}),minutes=input(0,{type:'number',min:-1440,max:1440,step:15,'aria-label':'Décalage en minutes'}),feedback=el('div',{class:'calendar-batch-preview'});let token='';
  const choices=el('div',{class:'calendar-batch-choices'},...candidates.map(item=>{const check=input('',{type:'checkbox','aria-label':`${dateLabel(item.displayStart)} · ${timeLabel(item)} · ${item.title}`});check.addEventListener('change',()=>{if(check.checked&&chosen.size>=50){check.checked=false;notify('Déplacez au maximum 50 interventions à la fois.','info');return;}check.checked?chosen.add(item.key):chosen.delete(item.key);token='';feedback.replaceChildren();});return el('label',{class:'calendar-batch-choice'},check,el('span',{},el('strong',{text:item.title}),el('small',{text:`${dateLabel(item.displayStart)} · ${timeLabel(item)}`})));}));
  function reset(){token='';feedback.replaceChildren();}days.addEventListener('input',reset);minutes.addEventListener('input',reset);
  async function preview(){if(!chosen.size)throw new Error('Choisissez au moins une intervention.');const offset=Number(days.value)*1440+Number(minutes.value);if(!offset)throw new Error('Précisez un décalage non nul.');const result=await call('calendar.shift',{items:candidates.filter(item=>chosen.has(item.key)).map(item=>({id:item.interventionId,expectedRevision:item.revision,occurrenceKey:item.key,originalStartLocal:item.originalStartLocal})),minutes:offset,preview:true});token=result.token;replaceChildren(feedback,el('h3',{text:'Aperçu du déplacement'}),el('p',{text:`${chosen.size} réservation(s) · décalage de ${Number(days.value)} jour(s) et ${Number(minutes.value)} minute(s).`}),...(result.issues||[]).map(issue=>el('div',{class:`calendar-message ${severe(issue)?'warning':'info'}`,text:issue.message})),button(result.requiresConfirmation?'Déplacer malgré les conflits':'Confirmer le déplacement',action(async()=>{if(!token)throw new Error('Recalculez l’aperçu avant de confirmer.');const applied=await call('calendar.shift',{token,allowConflicts:result.requiresConfirmation===true,conflictFingerprint:result.conflictFingerprint});if(!applied.saved&&applied.requiresConfirmation){token='';feedback.append(el('div',{class:'calendar-message warning',text:'Le planning a changé. Recalculez l’aperçu.'}));return;}rememberUndo(null,applied);await closePanel(true);await load();notify('Interventions déplacées.');}),{primary:!result.requiresConfirmation,danger:result.requiresConfirmation,disabled:result.requiresCorrection||(result.issues||[]).some(issue=>issue.kind==='invalid-occurrence')}));feedback.scrollIntoView({block:'nearest'});}
  openPanel('shift','Déplacer des interventions',el('div',{class:'calendar-panel-body'},el('p',{class:'help',text:'Choisissez des réservations de la période affichée. Une occurrence récurrente est déplacée seule. Les étapes de tournée se règlent dans leur tournée.'}),el('div',{class:'calendar-form-pair'},field('Jours',days),field('Minutes',minutes)),choices,!candidates.length?empty('Aucune intervention déplaçable'):null,feedback),[button('Calculer l’aperçu',action(preview),{primary:true,icon:'calendar'})]);
 }

 async function showConflictGroups(offset=0){
  await guardEditor();await closePanel(true);const result=await call('calendar.conflicts.list',{offset,limit:20});
  const body=el('div',{class:'calendar-panel-body'},el('p',{class:'help',text:'Des modifications concurrentes sont conservées pour examen. Une proposition qui déplace plusieurs réservations se résout en entier.'}),...(result.groups||[]).map(group=>el('article',{class:'calendar-version-group'},el('strong',{text:group.title||'Modifications du planning'}),el('small',{text:`${formatDate(group.recordedAt)} · ${group.itemCount} élément(s)`}),el('p',{text:group.reason}),button('Comparer les versions',action(()=>showConflictGroup(group.id)),{icon:'layers'}))),!result.groups?.length?empty('Aucune version à examiner','Toutes les modifications du planning connues sont rapprochées.'):null,
   toolbar(button('Précédent',action(()=>showConflictGroups(Math.max(0,offset-20))),{disabled:offset===0}),el('span',{class:'help',text:`${formatNumber(result.total)} proposition(s)`}),button('Suivant',action(()=>showConflictGroups(offset+20)),{disabled:!result.hasMore})));
  openPanel('conflicts','Versions à examiner',body);
 }
 function versionFields(version){
  if(!version)return[['État','Version absente']];const value=version.intervention||version.resource;
  const base=[['Version',String(version.revision??'—')],['État',version.deleted?'Supprimée':'Conservée'],['Auteur',version.author||'Non renseigné'],['Modifiée le',formatDate(version.updatedAt)]];
  if(version.intervention)return[...base,...interventionVersionFields(value)];
  if(version.resource)return[...base,['Technicien',value.label],['Actif',value.active?'Oui':'Non'],['Équipes',(value.teamKeys||[]).map(key=>(model.teams||[]).find(team=>team.key===key)?.label||key).join(' · ')||'Non déclarées'],['Fuseau',value.timeZoneId],['Disponibilités',(value.workPeriods||[]).map(period=>`${['','Lun.','Mar.','Mer.','Jeu.','Ven.','Sam.','Dim.'][period.day]} ${minuteLabel(period.startMinute)}–${minuteLabel(period.endMinute)} · capacité ${period.capacityMinutes??'non déclarée'}`).join('\n')||'Non déclarées'],['Capacités exceptionnelles',(value.capacityDays||[]).map(day=>`${day.date} · matin ${day.morningMinutes??'inconnu'} / après-midi ${day.afternoonMinutes??'inconnu'}`).join('\n')||'Aucune']];
  return[...base,['Titre',version.title||'Sans titre']];
 }
 function interventionVersionFields(value,withExceptions=true){
  const weekdays=['','Lundi','Mardi','Mercredi','Jeudi','Vendredi','Samedi','Dimanche'];
  const offset=minutes=>minutes==null?'Déterminé par le fuseau':`UTC${minutes<0?'−':'+'}${minuteLabel(Math.abs(minutes))}`;
  const recurrence=value.recurrence;
  return[['Objet',value.title],['Nature',kindLabels[value.kind]||value.kind],['Début',`${dateLabel(value.startLocal)} · ${localTime(value.startLocal)}`],['Fin',`${dateLabel(value.endLocal)} · ${localTime(value.endLocal)}`],['Fuseau',value.timeZoneId],['Décalage du début',offset(value.startOffsetMinutes)],['Décalage de la fin',offset(value.endOffsetMinutes)],['Journée entière',value.allDay?'Oui':'Non'],['Planification',stateLabels[value.state]||value.state],['Participants',(value.participantKeys||[]).map(labelFor).join(' · ')||'À affecter'],['Site',(model.sites||[]).find(site=>site.id===value.siteId)?.label||value.siteId||'Non renseigné'],['Lieu',value.remote?'À distance':[value.location,value.address].filter(Boolean).join(' · ')||'Non renseigné'],['Tickets',(value.tickets||[]).map(ticket=>`#${ticket.id} · ${ticket.title}${ticket.installation?' · '+ticket.installation:''}`).join('\n')||'Intervention libre'],['Récurrence',recurrence?`${({daily:'Tous les jours',weekly:'Toutes les semaines',monthly:'Tous les mois'})[recurrence.frequency]} · intervalle ${recurrence.interval}${recurrence.weekDays?.length?' · '+recurrence.weekDays.map(day=>weekdays[day]).join(', '):''}${recurrence.until?' · jusqu’au '+dateLabel(recurrence.until):''}${recurrence.count?' · '+recurrence.count+' occurrence(s)':''}`:'Une seule fois'],
   ...(withExceptions?[['Exceptions',(value.exceptions||[]).map(exception=>`${dateLabel(exception.originalStartLocal)} · ${localTime(exception.originalStartLocal)} — ${exception.cancelled?'Occurrence exclue':exception.replacement?interventionVersionFields(exception.replacement,false).map(([label,detail])=>`${label} : ${detail}`).join('\n'):'Remplacement absent'}`).join('\n\n')||'Aucune']]:[]),
   ['Trajets',`Avant : ${value.travelBeforeMinutes||0} min · Après : ${value.travelAfterMinutes||0} min`],['Rappel',value.reminderMinutes==null?'Désactivé':`${value.reminderMinutes} min avant`],['Compétences requises',(value.requiredSkills||[]).join(' · ')||'Non précisées'],['Contact',value.contact||'—'],['Matériel',value.equipment||'—'],['Consignes',value.notes||'—']];
 }
 async function showConflictGroup(id){
  const group=await call('calendar.conflicts.get',{id}),feedback=el('div',{class:'calendar-editor-feedback'});
  const body=el('div',{class:'calendar-panel-body calendar-version-comparison'},el('p',{class:'calendar-message warning',text:group.reason||'Deux versions ont été conservées.'}),feedback,...group.items.map(item=>{
   const current=versionFields(item.current),incoming=versionFields(item.incoming),labels=[...new Set([...current,...incoming].map(([label])=>label))];
   return el('section',{class:'calendar-version-item'},el('h3',{text:item.incoming?.intervention?.title||item.current?.intervention?.title||item.incoming?.resource?.label||item.current?.resource?.label||'Réservation'}),el('div',{class:'calendar-version-table',role:'table','aria-label':'Comparaison des deux versions'},el('div',{class:'calendar-version-row heading',role:'row'},el('span',{role:'columnheader',text:'Information'}),el('strong',{role:'columnheader',text:'Version actuelle'}),el('strong',{role:'columnheader',text:'Proposition'})),...labels.map(label=>{const left=current.find(([key])=>key===label)?.[1]||'—',right=incoming.find(([key])=>key===label)?.[1]||'—';return el('div',{class:`calendar-version-row ${left!==right?'is-changed':''}`,role:'row'},el('strong',{role:'rowheader',text:label}),el('span',{role:'cell',text:left}),el('span',{role:'cell',text:right}));})));
  }));
  const fields={}, item=group.items.length===1?group.items[0]:null;
  const left=item?.current?.intervention,right=item?.incoming?.intervention;
  if(left&&right&&!item.current.deleted&&!item.incoming.deleted&&!left.recurrence&&!right.recurrence&&left.seriesId===right.seriesId){
   const parts={"schedule": ["startLocal", "endLocal", "timeZoneId", "startOffsetMinutes", "endOffsetMinutes", "allDay"], "place": ["siteId", "location", "address", "remote"], "participants": ["participantKeys"], "notes": ["notes"], "details": ["title", "kind", "state", "tickets", "contact", "equipment", "requiredSkills", "travelBeforeMinutes", "travelAfterMinutes", "reminderMinutes"]};
   const labels={schedule:'Horaire et fuseau',place:'Lieu et adresse',participants:'Participants',notes:'Consignes',details:'Objet, état, contact, matériel, compétences, tickets et trajets'};
   const panel=el('section',{class:'calendar-version-item'},el('h3',{text:'Combiner les versions'}),el('p',{class:'help',text:item.suggestions?'Les changements isolés depuis la même révision partagée sont présélectionnés. Arbitrez les divergences et vérifiez la combinaison avant de valider.':'Aucune révision de départ commune vérifiable. Arbitrez chaque différence avant de valider.'}));
   for(const [key,properties] of Object.entries(parts)){
    if(properties.every(name=>JSON.stringify(left[name])===JSON.stringify(right[name]))){fields[key]='current';continue;}
    fields[key]=item.suggestions?.[key]||'';
    const picker=select([{value:'',label:'À arbitrer'},{value:'current',label:'Version actuelle'},{value:'incoming',label:'Proposition'}],fields[key]);
    picker.onchange=()=>{fields[key]=picker.value;feedback.replaceChildren();};
    panel.append(field(labels[key]+(fields[key]?' · suggestion':' · décision nécessaire'),picker));
   }
   panel.append(button('Valider la combinaison',action(async()=>{
    if(Object.values(fields).some(v=>!v))throw new Error('Choisissez une version pour chaque différence.');
    if(await confirm('Fusionner ces champs ?',Object.entries(fields).map(([k,v])=>labels[k]+' · '+(v==='incoming'?'proposition':'actuelle')).join('\n'),'Enregistrer la fusion'))await resolve('merge');
   })));body.append(panel);
  }
  async function resolve(choice,force=false,fingerprint=''){body.inert=true;try{const result=await call('calendar.conflicts.resolve',{token:group.token,choice,fields:choice==='merge'?fields:undefined,allowConflicts:force,conflictFingerprint:fingerprint});if(!result.resolved){replaceChildren(feedback,...(result.issues||[]).map(issue=>el('div',{class:`calendar-message ${severe(issue)?'warning':'info'}`,text:issue.message})),result.requiresConfirmation?button('Appliquer ce choix malgré les conflits',action(()=>resolve(choice,true,result.conflictFingerprint)),{danger:true}):null);feedback.scrollIntoView({block:'nearest'});return;}await closePanel(true);await load();await showConflictGroups();notify(result.message||'Proposition rapprochée.');}finally{body.inert=false;}}
  openPanel('conflict','Comparer une proposition',body,[button('Conserver la version actuelle',action(()=>resolve('current')),{icon:'check'}),button('Appliquer toute la proposition',action(()=>resolve('incoming')),{primary:true,icon:'layers'}),button('Exporter les deux versions',action(async()=>{const result=await call('calendar.conflicts.export',{token:group.token});if(!result.cancelled)notify('Les deux versions ont été exportées.');}),{icon:'download'}),button('Retour aux propositions',action(()=>showConflictGroups()))]);
 }

 async function clearChild(){
  if(childCleanup?.beforeClose)await childCleanup.beforeClose();if(map){const mapView=map.getView?.();if(mapView)saveWorkspaceView(state,'calendar-map',mapView);map.dispose();map=null;}
  if(childCleanup){await childCleanup();childCleanup=null;}childController?.abort();childController=null;mapHost=null;
 }
 async function switchTab(next,params={}){
  if(initial.toolsShell){await guardEditor();return navigate('interventions',{...params,tab:next,ticketSearch:initial.ticketSearch});}
  if(next===tab&&!Object.keys(params).length)return;await guardEditor();await clearChild();await closePanel(true);tab=next;++tabVersion;updateTabs();persist();
  if(tab==='planning')paintPlanning();else if(tab==='map'){mapMode=mapDefault(params);if(mapMode==='tickets')await showTicketMap(params);else await paintMap();}else await paintTours(params);
 }
 async function paintTours(params={}){
  await clearChild();const version=++tabVersion,controller=new AbortController();childController=controller;childSourceLoaded=state.session?.loaded===true;const host=el('div',{class:'calendar-tours-host'});replaceChildren(canvas,host);const module=await import('./terrain-tours.js');if(disposed||version!==tabVersion||controller.signal.aborted)return;
  const childNavigate=async(id,args={})=>{if(id==='interventions'||id==='terrain-map'||id==='tours'){const next=id==='tours'||args.tourId?'tours':args.tab||'map';await switchTab(next,args);}else await navigate(id,args);};
  const done=await module.renderTours({...ctx,root:host,signal:controller.signal,navigate:childNavigate,params:{...params,...(initial.ticketSearch?{ticketSearch:initial.ticketSearch}:{}),terrainPanel:params.terrainPanel||(params.tourId||params.openDraft?'planning':'saved')}});
  if(disposed||version!==tabVersion||controller.signal.aborted){await done?.();return;}childCleanup=done;
  host.querySelectorAll(':scope > .terrain-page > .terrain-heading, :scope > .terrain-page > [data-simulation]').forEach(node=>node.hidden=true);
 }
 async function paintMap(){
  mapMode='planning';persist();
  const priorView=map?.getView?.()||readWorkspaceView(state,'calendar-map',{});await clearChild();const version=++tabVersion;
  const host=el('div',{class:'calendar-map-host'}),events=el('div',{class:'calendar-map-events'});replaceChildren(canvas,el('div',{class:'calendar-map-toolbar'},el('p',{text:'Interventions prévues sur la période affichée · aucune position en temps réel.'}),button('Explorer les tickets sur la carte',action(()=>{mapChoice='tickets';return showTicketMap();}),{icon:'ticket',attributes:{dataset:{calendarAction:'ticket-map'}}})),host,events);mapHost=host;
  const reference=await call('maps.preview',{kind:'sites'});if(disposed||version!==tabVersion)return;
  const allPlaces=(reference.routes||[]).flatMap(route=>route.places||[]),bySite=new Map();for(const place of allPlaces){bySite.set(place.id,place);bySite.set(String(place.id).replace(/^site:/,''),place);}
  const hasCoordinates=value=>Number.isFinite(value?.latitude)&&Number.isFinite(value?.longitude)&&Math.abs(value.latitude)<=90&&Math.abs(value.longitude)<=180;
  const visits=occurrences.filter(item=>item.state!=='cancelled').map(item=>{
   const site=(model.sites||[]).find(value=>(value.id||value.key)===item.siteId),known=bySite.get(item.siteId),city=(model.cities||[]).find(value=>value.id===(item.cityId||site?.cityId));
   const place=hasCoordinates(known)?known:hasCoordinates(site)?{id:site.id||site.key,label:site.label||site.name||item.location,address:site.address||item.address,latitude:site.latitude,longitude:site.longitude,precision:'Site du référentiel'}:hasCoordinates(city)?{id:`city:${city.id}`,label:city.label||city.name,address:city.postalCode||'',latitude:city.latitude,longitude:city.longitude,precision:'Centre de la commune · adresse précise non localisée'}:null;
   return{item,place};
  });
  const located=visits.filter(entry=>entry.place&&!entry.item.remote);
  const mapModel={...reference,title:'Interventions planifiées',routes:located.length?[{id:'calendar-sites',title:'Sites des interventions',ordered:false,places:[...new Map(located.map(entry=>[entry.place.id,entry.place])).values()]}]:reference.routes,visits:located.map(({item,place})=>({id:item.key,interventionId:item.interventionId,occurrenceKey:item.key,source:item.source,place,date:localDay(item.displayStart),startLocal:item.displayStart,endLocal:item.displayEnd,label:item.title,technician:item.participantKeys.map(labelFor).join(' · ')||'À affecter',tourName:item.source==='tour'?item.title:'Intervention planifiée',tourId:item.tourId||'',count:item.tickets?.length||0})),filters:{visitDate:`${range().from} – ${addDays(range().to,-1)}`},notes:[]};
  const mapNavigate=async(id,args={})=>{const key=args.occurrenceKey||args.id,selected=occurrences.find(item=>item.key===key||item.interventionId===(args.eventId||args.interventionId));if(selected)return openOccurrence(selected);if(id==='tours')return switchTab('tours',args);return navigate(id,args);};
  map=mountMap({...ctx,navigate:mapNavigate},mapModel,host,{view:priorView,onSelect:async(place,visit)=>{const item=visit?occurrences.find(item=>item.key===visit.id):visits.find(entry=>entry.place?.id===place.id)?.item;if(item)await openOccurrence(item);else{await createEvent();const site=(model.sites||[]).find(value=>(value.id||value.key)===String(place.id).replace(/^site:/,''));if(site&&editor){editor.draft.siteId=site.id||site.key;editor.draft.location=site.label||site.name||'';editor.draft.address=site.address||'';await showEditor(editor.draft);}}}});
  const missing=visits.filter(entry=>!entry.place||entry.item.remote);replaceChildren(events,missing.length?el('details',{class:'calendar-unmapped',open:true},el('summary',{text:`${missing.length} intervention(s) sans repère sur la carte`}),el('p',{class:'help',text:'Les interventions à distance et les lieux sans coordonnées restent consultables ici.'}),...missing.map(({item})=>eventCard(item,{compact:true}))):null);
 }
 async function showTicketMap(params={}){
  await guardEditor();await clearChild();await closePanel(true);mapMode='tickets';persist();const host=el('div',{class:'calendar-ticket-map-host'});replaceChildren(canvas,toolbar(button('Carte des interventions prévues',action(()=>{mapChoice='planning';return paintMap();}),{icon:'calendar',title:'Afficher les interventions planifiées sur la période, sans les tickets',attributes:{dataset:{calendarAction:'planning-map'}}})),host);
  const version=++tabVersion,controller=new AbortController();childController=controller;childSourceLoaded=state.session?.loaded===true;const module=await import('./terrain-map.js');if(disposed||version!==tabVersion||controller.signal.aborted)return;
  const done=await module.renderTicketMap({...ctx,root:host,signal:controller.signal,params:{technicianKeys:selectedResourceKeys(),visitDate:date,mine:filters.mine,...params,...(initial.ticketSearch?{ticketSearch:initial.ticketSearch}:{})},navigate:async(id,args={})=>{if(id==='interventions'&&args.plan)return applyPrefill(args);if(id==='interventions'||id==='terrain-map'||id==='tours')return switchTab(id==='tours'?'tours':args.tab||'map',args);return navigate(id,args);}});
  if(disposed||version!==tabVersion||controller.signal.aborted){await done?.();return;}childCleanup=done;
  host.querySelectorAll(':scope > .terrain-page > .terrain-heading, :scope > .terrain-page > [data-simulation]').forEach(node=>node.hidden=true);
 }
 async function applyPrefill(params){
  const result=params.tickets?{tickets:params.tickets}:await call('calendar.tickets',{rowIndex:params.rowIndex,indices:params.indices,ticketKey:params.ticketKey,revision:params.revision,limit:2000});
  if(result.total>2000)throw new Error('Choisissez au maximum 2 000 tickets à planifier. Affinez la recherche.');
  if(tab!=='planning'){await clearChild();tab='planning';updateTabs();paintPlanning();}await createEvent({day:params.date||date,tickets:result.tickets||[]});
 }
 function changed(){
  if(disposed)return;refreshPending=true;clearTimeout(refreshTimer);
  // Search row coordinates belong to their observation. Keep open forms intact;
  // Actualiser or closing the map panel rebuilds the search through its workspace.
  if(initial.ticketSearch&&initial.ticketSearch.revision!==state.session?.revision){
   replaceChildren(notice,el('div',{class:'calendar-message info'},el('span',{text:'Le relevé a changé. Actualisez cet espace pour reprendre la recherche sur les données courantes.'})));return;
  }
  if(editor?.dirty){replaceChildren(notice,el('div',{class:'calendar-message info'},el('span',{text:'Le planning a évolué. Saisie conservée ; version vérifiée à l’enregistrement.'})));return;}
  refreshTimer=setTimeout(()=>{if(!mutation)void action(load)();},180);
 }
 for(const event of ['calendar.changed','tours.changed','library.changed','session.changed'])stops.push(api.on(event,changed));
  const abort=()=>{disposed=true;readController?.abort();childController?.abort();map?.dispose();clearInterval(reminderTimer);clearTimeout(refreshTimer);cancelAnimationFrame(layoutFrame);layoutObserver.disconnect();window.removeEventListener('resize',fitViewport);stops.forEach(stop=>stop());editor=null;panelMode='';editorState();};
 signal?.addEventListener('abort',abort,{once:true});
  try{await load();if(initial.conflicts)await showConflictGroups();else if(initial.identity){if(ctx.chooseIdentity)void ctx.chooseIdentity();else await showResources();}else if(initial.plan||tab==='planning'&&(initial.rowIndex!=null||initial.indices||initial.ticketKey&&initial.plan!==false))await applyPrefill(initial);else if(initial.eventId||initial.interventionId||initial.occurrenceKey){const item=occurrences.find(value=>value.key===initial.occurrenceKey||value.interventionId===(initial.eventId||initial.interventionId));if(item)await openOccurrence(item);else{const data=await call('calendar.item',{id:initial.eventId||initial.interventionId});await showEditor(data.intervention,{original:data.intervention});}}}
 catch(error){if(error.name!=='AbortError')showIssue(error.message);}
 reminderTimer=setInterval(checkReminders,60000);
 const cleanup=async()=>{if(!signal?.aborted){await guardEditor();if(childCleanup?.beforeClose)await childCleanup.beforeClose();}persist();await clearChild();signal?.removeEventListener('abort',abort);abort();};
 cleanup.refresh=action(async()=>{
  const child=childCleanup;
  await load();if(disposed||signal?.aborted||child!==childCleanup)return;
  if(child&&childSourceLoaded!==(state.session?.loaded===true)){
   if(tab==='map'&&mapMode==='tickets')await showTicketMap();else if(tab==='tours')await paintTours();
  }else await child?.refresh?.();
 });
 return cleanup;
}
