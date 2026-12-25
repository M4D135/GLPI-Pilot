'use strict';
// Moving a visit changes what was moved and nothing else. The real page is driven; the replies are invented.
module.exports=async({page,reset,ok,capture})=>{
 await page.setViewportSize({width:1440,height:1000});await reset();
 await page.evaluate(async()=>{
  const {renderInterventionsWorkspace}=await window.importProduction('/web/js/pages/interventions-workspace.js');
  const ticket=id=>({key:'ticket-'+id,installation:'https://glpi.example',id:String(id),url:'',title:'Ticket essai '+id});
  const series={id:'a'.repeat(32),revision:4,title:'Visite du mardi',kind:'intervention',startLocal:'2026-11-03T14:00',endLocal:'2026-11-03T15:00',timeZoneId:'Europe/Paris',allDay:false,participantKeys:['alex'],tickets:[],notes:'',state:'planned',recurrence:{frequency:'weekly',count:6},exceptions:[],history:[]};
  const own={...series,title:'Visite du 10, avec Sam',participantKeys:['alex','sam'],tickets:[ticket(1),ticket(2)],notes:'Prendre la clé',startLocal:'2026-11-10T14:00',endLocal:'2026-11-10T15:30'};
  const meeting={...series,id:'b'.repeat(32),title:'Réunion essai',recurrence:null,participantKeys:['alex'],startLocal:'2026-11-12T10:00',endLocal:'2026-11-12T11:00'};
  const occurrence=(value,start)=>({...value,key:value.id+':'+start,interventionId:value.id,source:'calendar',originalStartLocal:start,recurring:!!value.recurrence,startUtc:new Date(value.startLocal+'Z').toISOString(),endUtc:new Date(value.endLocal+'Z').toISOString(),warnings:[]});
  // Paris is one hour ahead of UTC in November.
  const shifted=value=>({...value,startUtc:new Date(Date.parse(value.startUtc)-3600000).toISOString(),endUtc:new Date(Date.parse(value.endUtc)-3600000).toISOString()});
  const items=[shifted(occurrence(own,'2026-11-10T14:00')),shifted(occurrence(meeting,'2026-11-12T10:00'))];
  window.planning={calls:[],messages:[],heard:{}};
  const state={session:{loaded:true,revision:3},settings:{dashboard:{},interface:{}}};
  const api={on:(name,heard)=>{planning.heard[name]=heard;return()=>{};},call:async(op,args={},{signal}={})=>{
   planning.calls.push({op,args:structuredClone(args)});
   if(op==='calendar.get'&&planning.slow)await new Promise((done,stop)=>{const timer=setTimeout(done,planning.slow);signal?.addEventListener('abort',()=>{clearTimeout(timer);stop(new DOMException('Lecture remplacée','AbortError'));});});
   if(op==='calendar.conflicts.list')return{groups:planning.decided?[]:[{id:'g1',title:'Réunion essai',recordedAt:'2026-11-09T08:00:00Z',itemCount:1,reason:'Deux postes ont modifié cette réunion.'}],total:planning.decided?0:1,hasMore:false};
   if(op==='calendar.conflicts.get')return{token:'v'.repeat(32),reason:'Deux versions ont été conservées.',items:[{current:{revision:2,intervention:meeting},incoming:{revision:3,intervention:{...meeting,title:'Réunion déplacée'}}}]};
   if(op==='calendar.conflicts.resolve'){planning.decided=true;setTimeout(()=>planning.heard['calendar.changed']?.(),0);return{resolved:true,message:'Proposition rapprochée.'};}
   if(op==='records.list')return{revision:3,total:12,rows:[]};
   if(op==='calendar.get'&&planning.stale)throw Error('Les données ont changé.');
   if(op==='calendar.get')return{occurrences:items,outsideSearch:args.ticketSearch?2:0,resources:[{key:'alex',label:'Alex',active:true},{key:'sam',label:'Sam',active:true},{key:'lou',label:'Lou',active:true}],teams:[],sites:[],cities:[],issues:[],sync:{},sourceRevision:3,timeZoneId:'Europe/Paris',personalTechnician:'alex'};
   if(op==='calendar.item')return{intervention:args.id===series.id?series:meeting};
   if(op==='calendar.save')return{saved:true,undoToken:'t'.repeat(32),item:{intervention:args.intervention}};
   if(op==='calendar.reminders.check')return{items:[]};
   if(op==='maps.workspace.get')throw Error('Carte arrêtée après sa demande');
   throw Error('Unexpected planning operation '+op);
  }};
  planning.open=async(params,view)=>{
   await planning.cleanup?.();document.querySelector('#root').replaceChildren();planning.calls.length=0;
   planning.cleanup=await renderInterventionsWorkspace({root:document.querySelector('#root'),state,params:{tab:'planning',date:'2026-11-10',view,...params},api,signal:controller.signal,navigate:()=>{},notify:text=>planning.messages.push(text)});
  };
  planning.drag=(card,target)=>{
   const dataTransfer=new DataTransfer(),fire=(node,type)=>node.dispatchEvent(new DragEvent(type,{bubbles:true,cancelable:true,dataTransfer}));
   fire(card,'dragstart');fire(target,'dragover');fire(target,'drop');
  };
  await planning.open({},'month');
 });
 ok(await page.evaluate(()=>!planning.calls.find(c=>c.op==='calendar.get').args.ticketSearch),'An empty search does not filter the planning: visits whose ticket left the record stay visible');
 const move=async(from,to)=>{
  await page.evaluate(()=>{planning.calls.length=0;});
  await page.evaluate(([from,to])=>planning.drag(document.querySelector(from),document.querySelector(to)),[from,to]);
  await page.waitForFunction(()=>planning.calls.some(c=>c.op==='calendar.save'));
  return page.evaluate(()=>planning.calls.find(c=>c.op==='calendar.save').args);
 };
 const visit=`[data-occurrence-key="${'a'.repeat(32)}:2026-11-10T14:00"]`,meeting=`[data-occurrence-key="${'b'.repeat(32)}:2026-11-12T10:00"]`;
 let saved=await move(visit,'.calendar-month-day[data-day="2026-11-12"]');
 ok(saved.intervention.startLocal==='2026-11-12T14:00'&&saved.intervention.endLocal==='2026-11-12T15:30','A visit dropped on another day of the month keeps its hour and its length');
 ok(saved.scope==='occurrence'&&saved.originalStartLocal==='2026-11-10T14:00'&&saved.intervention.title==='Visite du 10, avec Sam'&&saved.intervention.tickets.length===2&&saved.intervention.participantKeys.join()==='alex,sam'&&saved.intervention.notes==='Prendre la clé','A moved visit of a series keeps its own title, tickets, people and notes');
 ok(await page.evaluate(()=>/^Déplacé au jeudi 12 novembre, 14:00$/.test(planning.messages.at(-1))),'The message says the day and the hour');
 await capture('planning-month');
 await page.evaluate(()=>planning.open({},'resources'));
 const cell=(person,day)=>`.calendar-resource-cell[data-resource-key="${person}"][data-day="${day}"]`;
 saved=await move(`${cell('sam','2026-11-10')} .calendar-event`,cell('lou','2026-11-11'));
 ok(saved.intervention.participantKeys.join()==='alex,lou'&&saved.intervention.startLocal==='2026-11-11T14:00','From one row to another the visit changes hands, the other participant stays');
 saved=await move(`${cell('alex','2026-11-12')} .calendar-event`,cell('alex','2026-11-13'));
 ok(saved.intervention.participantKeys.join()==='alex'&&saved.intervention.startLocal==='2026-11-13T10:00','Changing the day in a row changes nobody');
 await page.evaluate(()=>planning.open({search:'réseau',mine:false},'week'));
 ok(await page.evaluate(()=>planning.calls.find(c=>c.op==='calendar.get').args.ticketSearch?.search==='réseau'),'A search that filters is still followed');
 await page.getByText('2 interventions hors de la recherche',{exact:true}).waitFor();
 await page.getByRole('button',{name:'Tout afficher',exact:true}).click();
 await page.waitForFunction(()=>!planning.calls.at(-1).args.ticketSearch);
 ok(await page.getByText('2 interventions hors de la recherche',{exact:true}).count()===0,'One gesture shows the visits the search left out');
 saved=await move(meeting,'[data-slot="2026-11-12T16:00"]');
 ok(saved.intervention.startLocal==='2026-11-12T16:00','On the hour grid the slot still decides the hour');
 await page.evaluate(()=>planning.open({search:'',mine:false},'week'));await page.getByLabel('Sam',{exact:true}).uncheck();
 await page.waitForFunction(()=>planning.calls.at(-1).args.technicians?.join()==='alex,lou');
 await page.evaluate(()=>planning.open({tab:'map'},'week').catch(()=>{}));
 const map=await page.evaluate(()=>planning.calls.find(c=>c.op==='maps.workspace.get')?.args.ticketSearch);
 ok(map&&!map.search&&!map.focusKeys.length&&!map.technicianKeys.length&&!map.indices,'The map receives an empty search too: it shows every ticket found, closed ones included');
 await page.evaluate(()=>planning.open({},'week'));
 ok(await page.evaluate(()=>{const {args}=planning.calls.find(c=>c.op==='calendar.get');return !args.ticketSearch&&args.technicians.join()==='alex,lou';}),'Back from the map, the planning keeps its own people');
 await page.getByLabel('Tous les agendas',{exact:true}).check();
 await page.waitForFunction(()=>!planning.calls.at(-1).args.technicians?.length);
 await page.evaluate(()=>{planning.stale=true;});await move(meeting,'[data-slot="2026-11-12T16:00"]');
 await page.waitForFunction(()=>/C’est enregistré/.test(planning.messages.at(-1)));ok(!(await page.locator('#root').innerText()).includes('Les données ont changé'),'A saved move is never announced as a failure');
 // The news of a decision comes while the planning is being read again. The newer reading takes over, and the versions left to examine come back all the same.
 await page.evaluate(()=>{planning.stale=false;planning.slow=500;return planning.open({},'week');});
 const button=name=>page.getByRole('button',{name,exact:true});
 await page.locator('.calendar-more > summary').click();await button('Versions à examiner').click();await button('Comparer les versions').click();await button('Conserver la version actuelle').click();
 await page.waitForFunction(()=>planning.decided);
 ok(await button('Fermer le panneau').waitFor({timeout:5000}).then(()=>true,()=>false)&&await page.getByText('0 proposition(s)',{exact:true}).isVisible(),'A decision brings back the versions left to examine, even when the planning changes meanwhile');
 await page.evaluate(()=>planning.cleanup());
};
