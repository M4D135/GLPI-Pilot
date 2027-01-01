// This runs in the isolated Windows exercise, not on the operator's data.
// Use the real 6.4 widgets with an in-memory responder. Rust tests verify storage.
(()=>{
  window.pilotDeskCheck='running';
  (async()=>{
    const {createCommandPalette,draftShelf}=await import('/js/command-palette.js');
    let page=new AbortController();
    const session={sourceKind:'browser',loaded:true,source:'https://demo.invalid/',rows:1,
      revision:4,capabilities:{ticketDetails:false},profile:{active:'user'}};
    const operations=[];
    const fail=()=>{throw Error('unexpected');};
    let stored,copied,deleted=false,simulated,drill,gesture,moveVersion=0;
    const first={ticket:42,visibility:'call',text:'Exemple',version:1,start:2,end:5,backward:true,modified:1777000000};
    const api={call:async (op,a)=>{
      if(a.revision!==4)fail();
      operations.push(op);
      if(op==='pilot.notes'&&a.payload.action==='spell'&&a.payload.value==='O-01 AB')return {groups:['O-01','AB']};
      if(op==='app.copy'){copied=a.text;return;}
      if(op==='pilot.draft'&&a.action==='list')return {items:[first]};
      if(op==='pilot.draft'&&a.action==='load'&&['public','private'].includes(a.payload.visibility))return {...first,text:a.payload.visibility};
      if(op==='pilot.draft'&&a.payload.days===90&&a.payload.visibility==='call'){
        const size={count:2,bytes:19,oldest:first.modified};
        if(a.action==='retention.preview')return {older:size,current:size,eligible:size,observed:2,receipt:'test'};
        if(a.action==='retention.apply'&&a.payload.observed===2&&a.payload.receipt==='test')return {applied:true,eligible:size};
      }
      if(op==='pilot.calls'&&a.action==='piles'){
        if(a.verb!=='read'&&a.version!==moveVersion)fail();
        gesture=a;
        const row={ticket:'42',rank:1,sortClass:0,title:'<em>Test</em>',rowIndex:4,pinned:a.verb==='pin',pile:a.pile};
        return {focus:row.pinned?[row]:[],rows:[row],urgent:1,incoming:1,count:1,version:++moveVersion,undo:moveVersion>1};
      }
      if(op==='pilot.calls'&&a.action==='load'){
        simulated=a.scenario;
        const counts={total:1,late:1,unknown:0};
        return {observed:'2026-12-31T12:00:00+01:00',active:2,total:2,closed:0,unknownStatus:0,excluded:0,
          forecast:{low:2,high:12,capacity:10},
          ages:{total:2,dated:2,median:1.5,p90:2,rows:[4],publicKnown:1,noPublic:1,labels:[],oldest:{number:'7',row:4,age:2}},
          distribution:{groups:['A <em>Exemple</em>','B'].map(name=>({name,before:counts,after:counts})),moved:simulated.move?[4]:[]}};
      }
      if(op==='pilot.calls' && a.q==='Absent')return {matches:[],closed:[]};
      if(op==='pilot.calls' && a.q==='Même nom')return {ambiguous:true,choices:['Site 1','Site 2']};
      if(op==='pilot.calls' && a.q==='Site 1')return {incidents:{site:'Est',items:[{id:'45',rowIndex:1,status:'Nouveau'}]},matches:[
        {id:'42',rowIndex:0,title:'Exemple <em>texte</em>',person:'Exemple',site:'Site 1'}
      ],closed:[]};
      if(op==='pilot.draft' && a.payload.visibility==='new' && a.payload.ticket===42){
        if(a.action==='load')return null;
        if(a.action==='save'&&a.payload.text==='Exemple'&&a.payload.expected===0)return {...a.payload,version:1};
      }
      if(op==='pilot.notes'&&a.payload.action==='report'&&a.payload.ticket===43)return {text:'Exemple',ticket:43,pending:[]};
      if(op==='pilot.notes' && a.payload.action==='report' && a.payload.ticket===42 &&
          a.payload.lines[0].text==='Exemple' && a.payload.lines[0].include) return {text:'Exemple',ticket:42,pending:[]};
      if(op==='pilot.draft' && a.payload.ticket===42 && a.payload.visibility==='call') {
        if(a.action==='load')return stored?first:null;
        if(a.action==='versions')return {versions:[first]};
        if(a.action==='delete'&&a.payload.expected===3){deleted=true;return;}
        if(a.action==='save'&&[1,2].includes(a.payload.expected)){
          stored=a.payload.text;return {...a.payload,version:a.payload.expected+1};
        }
        if(a.action==='save'&&a.payload.expected===0){
          stored=a.payload.text;return {...a.payload,version:1};
        }
      }
      if(op==='pilot.review' && a.text==='Exemple')return {tips:['Exercice'],promises:[],unfilled:[]};
      fail();
    }};
    const palette=createCommandPalette({api,navigate:(where,a)=>{if(where!=='records')fail();drill=a;},notify:fail,getPageSignal:()=>page.signal,
      getState:()=>({session}),getCommands:()=>({ticketLookup:false})});
    const options=()=>[...document.querySelectorAll('.command-palette-option')];
    const top=()=>[...document.querySelectorAll('dialog[open]')].at(-1);
    const tick=()=>new Promise(resolve=>setTimeout(resolve,0));
    const click=async name=>{
      window.pilotDeskCheck='at '+name;
      [...top().querySelectorAll('button')].find(b=>b.textContent.trim()===name).click();await tick();
    };
    if(!palette.open()||options().length)fail();
    palette.close();
    session.profile.active='tech';
    if(!palette.open()||options().length!==5)fail();
    options().find(e=>e.textContent.trim()==='Appel').click();
    await tick();
    top().querySelector('input').value='Absent';
    await click('Chercher');
    if(!top().textContent.includes('Liste affichée')||!top().textContent.includes('date à vérifier')||
        !top().textContent.includes('Aucun ticket correspondant'))fail();
    top().querySelector('input').value='Même nom';
    await click('Chercher');
    if(!top().textContent.includes('Choisissez la personne')||top().textContent.includes('#45'))fail();
    await click('Site 1');
    if(!top().textContent.includes('Autres incidents actifs · Est')||!top().textContent.includes('#45 · Nouveau')||
        top().querySelectorAll('button').length<4||top().querySelector('em')||!top().textContent.includes('<em>texte</em>'))fail();
    await click('Prendre des notes');
    top().querySelector('[aria-label="Observation 1"]').value='Exemple';
    await click('Prévisualiser');
    await click('Ajouter au brouillon #42');
    if(operations.includes('pilot.draft'))fail();
    await click('Ajouter');
    if(top().querySelector('textarea').value!=='Exemple')fail();
    await click('Conserver');
    if(stored!=='Exemple'||!top().textContent.includes('version 1'))fail();
    await click('Relire');
    if(!top().textContent.includes('Exercice'))fail();
    page.abort();
    if(top()||operations.join(',')!=='pilot.calls,pilot.calls,pilot.calls,pilot.notes,pilot.draft,pilot.draft,pilot.review')fail();
    page=new AbortController();
    operations.length=0;
    window.pilotDeskCheck='nouvelle demande';
    if(!palette.open())fail();
    options().find(e=>e.textContent.trim()==='Appel').click();
    await tick();
    top().querySelector('input').value='Site 1';
    await click('Chercher');await click('Prendre des notes');
    top().querySelector('[aria-label="Observation 1"]').value='Exemple';
    await click('Prévisualiser');
    const obsolete=[...top().querySelectorAll('button')].find(e=>e.textContent==='Ajouter au brouillon #42');
    const destination=top().querySelector('[aria-label="Ticket de destination"]');
    destination.value='43';destination.dispatchEvent(new Event('input',{bubbles:true}));
    if(!obsolete||obsolete.isConnected)fail();
    obsolete.click();await tick();
    if(top().querySelector('[aria-label="Ticket de destination"]')!==destination)fail();
    await click('Prévisualiser');
    if(!top().textContent.includes('Ajouter au brouillon #43'))fail();
    const targetKind=top().querySelector('[aria-label="Destination locale"]');
    targetKind.value='new';targetKind.dispatchEvent(new Event('change',{bubbles:true}));
    if(!destination.disabled||top().textContent.includes('Ajouter au brouillon #43'))fail();
    await click('Prévisualiser');await click('Préparer un nouveau ticket');
    if(operations.includes('pilot.draft'))fail();
    await click('Ajouter');
    if(top().dataset.pilotAudience!=='new'||top().querySelector('textarea').value!=='Exemple')fail();
    await click('Conserver');page.abort();
    if(top()||operations.join(',')!=='pilot.calls,pilot.notes,pilot.notes,pilot.notes,pilot.draft,pilot.draft')fail();
    page=new AbortController();operations.length=0;
    window.pilotDeskCheck='dates';
    const {ticketCacheIndicator:indicator,ticketCacheDates:dates}=await import('/js/pages/ticket-cache-ui.js');
    const old=new Date(Date.now()-86400_000).toISOString();
    const meta={...session,complete:true,expectedTotal:1,loadedAt:old};
    if(indicator(null,{...meta,profile:{active:'user'}}).classList.contains('pilot-stamped'))fail();
    const privateCache={sourceObservedAt:old,reason:'Information réservée',sourceModifiedRaw:'Information réservée'};
    for(const profile of [{active:'user'},{}]){
      const hidden={...meta,profile};
      if(indicator(privateCache,hidden).outerHTML.includes('réservée')||dates(privateCache,hidden).textContent)fail();
    }
    const callsBefore=operations.length;
    const fresh=new Date().toISOString();
    for(const incomplete of [{complete:false},{quality:{rowCountVerified:false}},{quality:{allPagesRequested:false}},
        {quality:{expectedRows:7}},{truncated:true},{provenance:{complete:false}}]){
      const current={...meta,...incomplete,loadedAt:fresh};
      const listMarker=indicator(null,current),cardMarker=dates(null,current);
      if(![listMarker,cardMarker].every(e=>e.querySelector('.needs-review')?.textContent.includes('partiel')))fail();
    }
    const saved=dates({sourceObservedAt:old},{...meta,loadedAt:fresh,cachedSource:true,historical:true});
    if(!saved.textContent.includes('1 j')||!saved.textContent.includes('hors ligne')||
        saved.textContent.includes('archive')||callsBefore!==operations.length)fail();
    const mark=indicator(null,meta);
    if(!mark.textContent.includes('1 j')||!mark.getAttribute('aria-label').includes('Relevé'))fail();
    for(const observed of ['2026-02-31T12:00:00Z','2026-04-04T12:00:00','2026-04-04T12:00:00-00:00',
          new Date(Date.now()+3600_000).toISOString()]){
      if(!indicator(null,{...meta,loadedAt:observed}).textContent.includes('à dater'))fail();
    }
    const words=dates(null,{...meta,expectedTotal:5,historical:true}).textContent;
    if(!words.includes('partiel')||!words.includes('archive'))fail();
    if(!palette.open())fail();
    options().find(e=>e.textContent.trim()==='Épeler un code').click();
    await tick();
    top().querySelector('input').value='O-01 AB';
    await click('Découper');
    if(!top().textContent.includes('O-01  ·  AB'))fail();
    await click('Copier la valeur d’origine');
    if(copied!=='O-01 AB')fail();
    top().querySelector('.modal-heading button').click();
    if(!palette.open())fail();
    options().find(e=>e.textContent.trim()==='Reprendre un brouillon').click();await tick();
    [...top().querySelectorAll('button')].find(e=>e.textContent.startsWith('#42 · Note d’appel')).click();
    await tick();
    const text=top().querySelector('textarea');
    if(text.value!=='Exemple'||text.selectionStart!==2||text.selectionEnd!==5||
        text.selectionDirection!=='backward'||!top().textContent.includes('Non envoyé'))fail();
    text.setSelectionRange(3,3);
    text.dispatchEvent(new Event('selectionchange'));
    if(!top().textContent.includes('en attente d’enregistrement'))fail();
    text.value='Deuxième version';text.dispatchEvent(new Event('input'));
    await click('Conserver');
    await click('Versions');
    [...top().querySelectorAll('button')].find(e=>e.textContent.startsWith('Voir la version 1 ·')).click();
    await tick();
    if(text.value!=='Deuxième version')fail();
    await click('Restaurer sur #42');
    await click('Restaurer');
    if(text.value!=='Exemple'||!top().textContent.includes('version 3')||text.selectionStart!==2||text.selectionEnd!==5)fail();
    await click('Oublier');await click('Oublier');
    if(!deleted||text.value||top())fail();
    page.abort();
    if(operations.join(',')!=='pilot.notes,app.copy,pilot.draft,pilot.draft,pilot.draft,pilot.draft,pilot.draft,pilot.draft,pilot.draft')fail();
    window.pilotDeskCheck='reprise';
    operations.length=0;
    page=new AbortController();
    const scope={session,settings:{dashboard:{personalTechnician:'Exercice'}}};
    const root=document.createElement('section');
    document.body.append(root);
    try {
      draftShelf({root,api,state:scope,signal:page.signal});
      const fold=root.querySelector('details');
      if(!fold||fold.open||operations.length)fail();
      fold.open=true;
      for(let i=0;!fold.querySelector('button')&&i<6;i++)await tick();
      if(fold.textContent.includes('Exemple')||!fold.textContent.includes('#42'))fail();
      fold.querySelector('button').click();await tick();
      if(top().dataset.pilotAudience!=='call'||top().querySelector('textarea').value!=='Exemple')fail();
      page.abort();
      if(top()||root.children.length||operations.join(',')!=='pilot.draft,pilot.draft')fail();
      window.pilotDeskCheck='copie';
      page=new AbortController();
      root.className='tickets-workspace';root.dataset.view='detail';
      const pane=document.createElement('section'),id=document.createElement('strong');
      pane.className='tickets-detail-pane';id.className='tickets-path-title';id.dataset.pilotId='48 391';
      pane.append(id);root.append(pane);
      if(!palette.open())fail();
      options().find(e=>e.textContent.trim()==='Copier le numéro #48391').click();await tick();
      if(copied!=='48391')fail();
      pane.hidden=true;
      if(!palette.open()||options().some(e=>e.textContent.includes('#48391')))fail();
      palette.close();page.abort();
    } finally {root.remove();}
    window.pilotDeskCheck='repere';
    page=new AbortController();
    const {pilotReadingGuide}=await import('/js/pages/workplace-tickets.js');
    let question,selected,refreshes=0;
    const guideCtx={signal:page.signal,state:scope,notify:fail,api:{call:async(op,a)=>{
      if(op!=='pilot.draft'||a.revision!==4||a.payload.ticket!==42||a.payload.visibility!=='private')fail();
      if(a.action==='marker.load')return question??null;
      if(a.action==='marker.save'&&a.payload.expected===0)return question={version:1,text:a.payload.text};
      if(a.action==='marker.delete'&&a.payload.expected===1){question=null;return {};}
      fail();
    }}};
    const reader=()=>pilotReadingGuide(guideCtx,{personal:{id:'42'}},()=>false);
    const item=document.createElement('article');
    document.body.append(item);
    const outcome={key:'Journal',guide:{last:151,complete:true},readAt:'2026-03-01'};
    const refresh=async()=>refreshes++;
    try{
      const test=await reader();
      test.decorate(item,{index:3,quietDays:31,publicMark:'a'.repeat(64)},outcome,refresh);
      if(!item.textContent.includes('31 jour'))fail();
      item.querySelector('button').click();
      top().querySelector('input').value='Appeler le <b>site</b> ?';
      await click('Conserver');
      if(top()||!question||refreshes!==1)fail();
      const next=await reader();
      if(next.filters(true).anchorMark!=='a'.repeat(64)||next.section!=='Journal')fail();
      outcome.guide.anchor=9;
      const panel=next.bar(outcome,async(i,t)=>{if(t!==outcome.readAt)fail();selected=i;},refresh);
      item.replaceChildren(panel);
      if(panel.querySelector('b')||!panel.textContent.includes('<b>site</b>'))fail();
      const [last,go,forget]=panel.querySelectorAll('button');
      last.click();await tick();if(selected!==151)fail();
      go.click();await tick();if(selected!==9)fail();
      forget.click();await tick();await click('Retirer');
      if(question||refreshes!==2)fail();
    } finally {item.remove();page.abort();}
    window.pilotDeskCheck='conservation';
    page=new AbortController();operations.length=0;
    if(!palette.open())fail();
    options().find(e=>e.textContent.trim()==='Reprendre un brouillon').click();await tick();
    await click('Gérer les anciennes versions');await click('Prévisualiser');
    if(!top().textContent.includes('Versions à retirer · 2'))fail();
    top().querySelector('select').dispatchEvent(new Event('change'));
    if(top().textContent.includes('Versions à retirer'))fail();
    await click('Prévisualiser');await click('Retirer les anciennes versions');await click('Retirer');
    if(!top().textContent.includes('2 version(s) retirée(s)'))fail();
    top().querySelector('.modal-heading button').click();
    [...top().querySelectorAll('button')].find(e=>e.textContent.startsWith('#42 · Note d’appel')).click();
    await tick();await click('Comparer les trois textes');
    if(!top().textContent.includes('Lecture seule')||top().querySelectorAll('pre').length!==3||
       top().querySelector('textarea').value!=='Exemple')fail();
    page.abort();
    window.pilotDeskCheck='charge';
    page=new AbortController();operations.length=0;
    if(!palette.open())fail();
    options().find(e=>e.textContent.trim()==='Charge des files').click();await tick();
    if(!top().textContent.includes('médiane 1,5 j')||top().querySelector('em')||simulated.days!==5)fail();
    const [,,minimum,limit,capacitySlots]=[null,...top().querySelectorAll('input')];
    const [,,from,to]=top().querySelectorAll('select');
    minimum.value='2';limit.value='4';capacitySlots.value='2';from.selectedIndex=1;to.selectedIndex=2;
    const qty=top().querySelectorAll('input')[4];qty.value='1';qty.dispatchEvent(new Event('input',{bubbles:true}));
    if(top().querySelector('table')||!top().textContent.includes('Recalculez'))fail();
    await click('Recalculer');
    if(simulated.max!==4||simulated.min!==2||simulated.move?.to!=='B'||simulated.move.count!==1||!top().textContent.includes('2 à 12'))fail();
    await click('Voir les tickets déplacés (1)');
    if(top()||drill?.revision!==4||drill.indices.join()!=='4'||operations.join()!=='pilot.calls,pilot.calls')fail();
    page.abort();
    window.pilotDeskCheck='tri';
    page=new AbortController();operations.length=0;
    if(!palette.open())fail();
    options().find(e=>e.textContent.trim()==='Mes piles de tri').click();await tick();
    const row=()=>[...top().querySelectorAll('button')].filter(e=>e.textContent.startsWith('#42 ·')).at(-1);
    const key=(where,k)=>where.dispatchEvent(new KeyboardEvent('keydown',{key:k,bubbles:true,cancelable:true}));
    if(!row()||top().querySelector('em')||gesture.verb!=='read')fail();
    const toolbar=row().closest('.toolbar');
    if(!toolbar.querySelector('details').textContent.includes('Rang 1')||!toolbar.textContent.includes('numéro croissant'))fail();
    key(toolbar.querySelector('select'),'1');
    for(const entry of [document.createElement('input'),document.createElement('textarea'),document.createElement('span'),document.createElement('div')]){
      if(entry.tagName==='SPAN')entry.setAttribute('role','textbox');
      if(entry.tagName==='DIV')entry.contentEditable='true';
      toolbar.append(entry);
      for(const k of ['1','2','3','4','f','u'])if(!key(entry,k))fail();
      entry.remove();
    }
    await tick();
    if(gesture.verb!=='read'||operations.length!==1)fail();
    key(row(),'3');await tick();
    if(gesture.verb!=='move'||gesture.pile!=='pass'||gesture.ticket!=='42')fail();
    key(row(),'f');await tick();
    if(gesture.verb!=='pin'||!top().textContent.includes('En cours · 1 / 5'))fail();
    key(row(),'u');await tick();
    if(gesture.verb!=='undo'||operations.join()!=='pilot.calls,pilot.calls,pilot.calls,pilot.calls')fail();
    for(let i=0;i<20;i++){
      key(row(),String(i%4+1));await tick();
      if(gesture.verb!=='move'||gesture.pile!==['take','clarify','pass','watch'][i%4])fail();
    }
    if(operations.length!==24||operations.some(op=>op!=='pilot.calls'))fail();
    page.abort();
    window.pilotDeskCheck='marques';
    const {watchDraftMarks,pendingRepliesAction}=await import('/js/pages/records.js');
    const {inspectObservedTickets,observedTimeline,verifiedPair}=await import('/js/pages/analytics-history.js');
    window.pilotDeskCheck='timeline';
    {
      const first=Date.parse('2026-03-10T10:00:00+01:00');
      const sample=(minutes,active,events)=>({at:new Date(first+minutes*60000).toISOString(),
        verified:true,total:91,active,unknown:0,events});
      const a=sample(0,37),b=sample(30,21,{moves:3,returns:1,uncertain:0});
      const before={complete:true,capturedAt:a.at},after={complete:true,capturedAt:b.at};
      const pair={verified:true,compatible:true,before,after};
      if(!verifiedPair(pair))fail();
      for(const invalid of [{truncated:true},{complete:false},{capturedAt:a.at},{capturedAt:'2026-03-10T10:00:00'},
          {capturedAt:'2026-03-10T10:00:00-00:00'}]){
        if(verifiedPair({...pair,after:{...after,...invalid}}))fail();
      }
      if(observedTimeline({samples:[{...a,at:'2026-03-10T10:00:00'}]}).querySelector('input'))fail();
      const playback=observedTimeline({samples:[a,b]});
      const bar=playback.querySelector('input[type=range]');
      if(!playback.textContent.includes('1 retour')||!playback.textContent.includes('21 ticket'))fail();
      const time=playback.querySelector('input[type=datetime-local]');
      const target=new Date(first+15*60000);
      time.value=new Date(target.getTime()-target.getTimezoneOffset()*60000).toISOString().slice(0,16);
      time.dispatchEvent(new Event('change'));
      if(Number(bar.value)!==target.getTime())fail();
      time.value='2000-01-01T10:15';
      time.dispatchEvent(new Event('change'));
      if(Number(bar.value)!==target.getTime()||!playback.textContent.includes('Choisissez un instant'))fail();
      bar.dispatchEvent(new Event('input'));
      if(!playback.textContent.includes('37 ticket')||!playback.textContent.includes('État inconnu')||playback.textContent.includes('21 ticket'))fail();
      bar.dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowRight'}));
      if(Number(bar.value)!==first+16*60000)fail();
      playback.querySelectorAll('button')[1].click();
      if(Number(bar.value)!==first+30*60000||playback.textContent.includes('État inconnu'))fail();
      if(observedTimeline({samples:[b,a]}).querySelector('input'))fail();
      if(observedTimeline({samples:[{...a,verified:false}]}).textContent.includes('37 ticket'))fail();
    }
    page=new AbortController();
    const grid=document.createElement('div');
    grid.innerHTML='<table><tbody><tr data-focus-key="row-12"><td class="tickets-list-reference"></td></tr><tr data-focus-key="row-17"><td class="tickets-list-reference"></td></tr></tbody></table>';
    document.body.append(grid);
    let list=[{ticket:42,rowIndex:12,visibility:'public'},{ticket:42,rowIndex:12,visibility:'private'},
      {ticket:48,rowIndex:17,visibility:'call'}];
    let went,opened,partial=false;
    const ctx={root:grid,signal:page.signal,state:scope,notify:fail,navigate:(where,a)=>{went=[where,a];},
      api:{call:async(op,a)=>{
        if(op==='pilot.draft'&&a.action==='list'&&a.revision===4)return {items:list};
        if(op!=='history.changes'||a.comparisonId!=='fixture'||a.view!=='tickets')fail();
        if(partial)return {verified:false,reason:'Incomplet'};
        const rows=[{ticketId:'42',kind:'Absent',movement:'leftScope',previousRow:6,currentRow:null,fields:[]},
          {ticketId:'50',kind:'Modifié',movement:'reopened',previousRow:0,currentRow:2,fields:[
            {label:'Statut',before:'Clos',after:'Attribué <em>texte</em>'}]}]
          .filter(row=>!a.movement||row.movement===a.movement);
        return {verified:true,from:old,to:new Date().toISOString(),beforeRows:2,afterRows:1,
          movements:{entered:0,reopened:1,resolved:0,leftScope:1,unknown:0,other:0},offset:0,total:rows.length,rows};
      }}};
    try {
      watchDraftMarks(ctx,grid,4);
      const marks=()=>[...grid.querySelectorAll('[data-draft-mark]')];
      const wait=async n=>{for(let i=0;i<20&&marks().length!==n;i++)await new Promise(r=>setTimeout(r,25));};
      await wait(2);
      if(marks().length!==2||!marks()[0].title.includes('#42')||marks()[1].title.includes('#42'))fail();
      await pendingRepliesAction((_,f)=>f,ctx,4)();
      if(went?.[0]!=='records'||went[1].revision!==4||went[1].indices.join(',')!=='12')fail();
      list=[];window.dispatchEvent(new Event('pilot:drafts-changed'));await wait(0);
      if(marks().length)fail();
      window.pilotDeskCheck='mouvements';
      const source=()=>({comparisonId:'fixture',before:{id:'avant'},after:{id:'après'},
        activeStock:{before:1,after:1,unknown:0,unexplained:0}});
      await inspectObservedTickets(ctx,source,(s,i)=>{opened=[s,i];});
      if(top().querySelector('em')||top().querySelectorAll('tbody tr').length!==2)fail();
      await click('Réouvertures · 1');
      if(top().querySelectorAll('tbody tr').length!==1||!top().textContent.includes('<em>texte</em>'))fail();
      await click('Avant');
      if(opened?.[0]!=='avant'||opened[1]!==0)fail();
      partial=true;
      await inspectObservedTickets(ctx,source,fail);
      if(top().querySelector('table')||!top().textContent.includes('Incomplet'))fail();
    } finally {page.abort();grid.remove();}
    if(top())fail();
    window.pilotDeskCheck='actions et reçus';
    {
      const {renderActions}=await import('/js/pages/workplace-actions.js');
      const root=document.createElement('section'), controller=new AbortController();
      document.body.append(root);
      const ticket={personal:{key:'local42',id:'42',followupDraft:'Ancien texte sans visibilité'}};
      const logs=[],errors=[],saved=new Map(),previews=[];
      let mismatch=false,failWrite=false,waitForReply=false,proceed,lateRead,delayed=false,wrongTarget=false;
      const messages=[
        'Référence et texte retrouvés ensemble dans le traitement. Vérifiez le suivi avant de décider. Aucun renvoi.',
        'Référence absente des suivis lisibles. L’envoi reste incertain, sans nouvelle tentative.',
        'Référence repérée, contenu différent ou plusieurs occurrences. Statut incertain.'
      ];
      const receipts=messages.map((message,i)=>({id:'recu'+i,state:i?'unknown':'pending',operation:'Suivi',
        message:'Vérifiez cet envoi.',requestedAt:'2026-12-30T09:30:00+01:00'}));
      const api={call:async (op,a)=>{
        logs.push(op);
        if(op==='workplace.actions.get')return {canWrite:true,candidates:[{key:'form',kind:'followup',name:'Suivi'}],receipts};
        if(op==='pilot.draft'&&a.revision===4&&a.payload.ticket===42){
          const {visibility,expected}=a.payload, prev=saved.get(visibility);
          if(a.action==='reply.followup.load')return prev||null;
          if(a.action==='reply.followup.save'&&expected===(prev?.version??0)){
            if(failWrite)throw Error('Conservation refusée');
            const row={...a.payload,version:expected+1};
            saved.set(visibility,row);
            return row;
          }
        }
        if(op==='pilot.review'&&a.revision===4){
          const fields=[...a.text.matchAll(/\{\{(.*?)\}\}/g)].map(m=>({label:m[1],start:m.index,end:m.index+m[0].length}));
          return {fields,missingAttachment:a.text.includes('capture jointe'),tips:['Sigle DHCP','Phrase longue','Prochaine étape']};
        }
        if(op==='workplace.actions.invalidate')return {};
        if(op==='workplace.actions.preview'&&a.ticketKey==='local42'&&a.adapterKey==='form'){
          previews.push(a);
          if(waitForReply)await new Promise(r=>{proceed=r;});
          return {ticket:{id:wrongTarget?99:42,url:'https://demo.invalid/'},operation:'Suivi',after:a.value,
            token:'local',expiresAt:new Date(Date.now()+90000).toISOString(),
            verifiedReadAt:new Date().toISOString(),verifiedVisibility:mismatch?'private':a.expectedVisibility};
        }
        if(op==='workplace.actions.recheck'&&a.ticketKey==='local42'){
          const i=receipts.findIndex(r=>r.id===a.receiptId);
          if(delayed)await new Promise(r=>{lateRead=r;});
          if(i>=0)return {message:messages[i]};
        }
        fail();
      }};
      const context={api,state:{session:{...session,profile:{active:'tech'}}},signal:controller.signal,notify:value=>errors.push(value)};
      const pick=async (label,where=root)=>{
        const b=[...where.querySelectorAll('button')].find(x=>x.textContent.trim()===label&&!x.hidden&&!x.disabled);
        if(!b)fail();
        b.click();
        await tick();
      };
      const box=()=>root.querySelector('.pilot-reply');
      const text=()=>box().querySelector('textarea');
      function type(value){
        text().value=value;
        text().dispatchEvent(new Event('input',{bubbles:true}));
      }
      const close=await renderActions(context,root,ticket,null,{reply:true});
      try{
        window.pilotDeskCheck='RP03 après interruption';
        const records=[...root.querySelectorAll('details.work-receipt')];
        if(records.length!==3||logs.length!==1)fail();
        for(const [i,row] of records.entries()){
          await pick('Relire et rapprocher cet envoi',row);
          if(!row.textContent.includes(messages[i])||!row.textContent.includes('À vérifier')||
              messages.some((m,j)=>j!==i&&row.textContent.includes(m)))fail();
        }
        if(logs.filter(x=>x==='workplace.actions.recheck').length!==3)fail();
        delayed=true;
        const recheck=records[0].querySelector('button');
        recheck.click();recheck.click();await tick();
        if(logs.filter(x=>x==='workplace.actions.recheck').length!==4)fail();
        ticket.personal.key='other';
        lateRead();await tick();
        if(records[0].textContent.includes(messages[0]))fail();
        ticket.personal.key='local42';delayed=false;
        window.pilotDeskCheck='RP02 saisie privée';
        if(!box()||text())fail();
        await pick('Note interne');
        const original=text();
        if(original.value||box().dataset.visibility!=='private')fail();
        type('Interne uniquement');
        text().setSelectionRange(2,7,'backward');
        failWrite=true;
        await pick('Réponse publique');
        if(text()!==original||text().value!=='Interne uniquement'||errors.pop()!=='Conservation refusée')fail();
        failWrite=false;
        await pick('Réponse publique');
        window.pilotDeskCheck='RP02 changement';
        if(original.isConnected||original.value||text().value||box().dataset.visibility!=='public'||
            box().querySelector('input[type=file]')||saved.get('private')?.text!=='Interne uniquement')fail();
        window.pilotDeskCheck='RP01 RP06 RP08 RP10';
        if(!box().textContent.includes('Date de lecture non vérifiable')||!box().textContent.includes('Destinataires'))fail();
        type('🛠 DHCP');
        await pick('Ajouter un rendez-vous');
        const protectedText=text().value;
        await pick('Prévisualiser l’action…');
        if(top()||previews.length||text().value!==protectedText||
            protectedText.slice(text().selectionStart,text().selectionEnd)!=='{{date prévue}}')fail();
        await pick('Champ suivant');
        if(protectedText.slice(text().selectionStart,text().selectionEnd)!=='{{poste}}')fail();
        type('Voir la capture jointe. DHCP');
        await pick('Relire localement');
        if(!box().textContent.includes('Aucun fichier sélectionné')||!box().textContent.includes('Sigle DHCP')||
          !box().textContent.includes('Prochaine étape')||text().value!=='Voir la capture jointe. DHCP'||previews.length)fail();
        await pick('Prévisualiser l’action…');
        if(!top()?.textContent.includes('Fiche relue avant confirmation')||!top().textContent.includes('Pièce annoncée sans fichier'))fail();
        await click('Fermer');
        type('Réponse du service');
        if(box().textContent.includes('Sigle DHCP')||box().textContent.includes('Aucun fichier sélectionné'))fail();
        mismatch=true;
        await pick('Prévisualiser l’action…');
        if(top()||!errors.pop()?.includes('Visibilité non confirmée')||text().value!=='Réponse du service')fail();
        window.pilotDeskCheck='RP02 changement pendant la préparation';
        mismatch=false;
        wrongTarget=true;
        await pick('Prévisualiser l’action…');
        if(top()||!errors.pop()?.includes('ne porte pas sur ce ticket'))fail();
        wrongTarget=false;
        waitForReply=true;
        await pick('Prévisualiser l’action…');
        type('Réponse revue');
        proceed();await tick();
        if(top()||!errors.pop()?.includes('Visibilité non confirmée'))fail();
        waitForReply=false;
        window.pilotDeskCheck='RP02 aperçu public';
        await pick('Prévisualiser l’action…');
        if(!top()?.querySelector('.work-write-plan[data-visibility="public"]')||
           !top().textContent.includes('Réponse revue')||top().textContent.includes('Interne uniquement')||
           previews.some(x=>x.expectedVisibility!=='public'||x.value.includes('Interne')))fail();
        await click('Fermer');
        await pick('Note interne');
        if(text().value||saved.get('public')?.text!=='Réponse revue')fail();
        await pick('Reprendre la dernière saisie');
        if(text().value!=='Interne uniquement'||text().selectionStart!==2||
          text().selectionEnd!==7||text().selectionDirection!=='backward')fail();
        await pick('Prévisualiser l’action…');
        if(!top()?.querySelector('.work-write-plan[data-visibility="private"]')||
           top().textContent.includes('Réponse revue')||previews.at(-1).expectedVisibility!=='private')fail();
        delayed=true;
        recheck.click();await tick();
        context.state.session.profile.active='user';
        window.dispatchEvent(new Event('pilot:identity-display'));
        await tick();
        lateRead();await tick();
        if(top()||text()||root.textContent.includes('Interne uniquement')||records[0].textContent.includes(messages[0]))fail();
        if(errors.length||ticket.personal.followupDraft!=='Ancien texte sans visibilité'||
           logs.some(op=>!['workplace.actions.get','workplace.actions.recheck','workplace.actions.preview',
                          'workplace.actions.invalidate','pilot.draft','pilot.review'].includes(op)))fail();
      }finally{await close();controller.abort();root.remove();}
    }
    window.pilotDeskCheck='reprise de collecte';
    {
      const {renderLibraryCollection}=await import('/js/pages/library-collection.js');
      const root=document.createElement('main'), controller=new AbortController();
      document.body.append(root);
      const runId='b'.repeat(32), installation='https://collecte.invalid/glpi';
      const state={session:{...session,source:installation,profile:{active:'tech'},revision:7,loaded:true,sourceKind:'browser'}};
      const inventory={selected:2,installation,contextMatches:true,scopeFingerprint:'choix',
        currentEntities:['A'],selectedEntities:['A']};
      const scope={enabled:true,fields:[],ticketIds:['42','7']};
      const model={installation,available:true,windowSize:25,scope,inventory,
        state:{state:'stopped',runId,scope,options:{},revision:3},activity:{state:'idle'}};
      let reads=0, writes=0, unexpected=0, release;
      const bridge={on:()=>()=>{},call:async(op,a)=>{
        if(op==='library.index.get')return {state:{},available:false};
        if(op==='library.collection.status')return {state:'idle'};
        if(op==='library.collection.get')return structuredClone(model);
        if(op==='library.collection.events'&&a.runId===runId)return {items:[],total:0,runId};
        if(op==='library.collection.resumePreview'&&a.runId===runId){
          reads++;
          return new Promise(resolve=>{release=(match,context)=>resolve({known:true,matches:match,installation,
            scope,inventory:{...inventory,currentEntities:['C'],contextMatches:context}});});
        }
        if(op==='library.capture'&&a.runId===runId&&a.mode==='resume'){writes++;return {status:'stopped'};}
        unexpected++;fail();
      }};
      try {
        const dispose=await renderLibraryCollection({root,api:bridge,state,signal:controller.signal,notify:()=>{},navigate:fail});
        const resume=[...root.querySelectorAll('button')].find(b=>b.textContent.trim()==='Reprendre');
        if(!resume||resume.disabled||reads||writes||!root.textContent.includes('Contexte du relevé inchangé'))fail();
        resume.click();resume.click();
        if(reads!==1)fail();
        release(true,false);await tick();
        if(!top()?.textContent.includes('Le contexte du relevé a changé')||!top().textContent.includes('actuel · C'))fail();
        await click('Annuler');
        if(writes||top())fail();
        resume.click();release(false,true);await tick();
        if(top()||writes||!root.textContent.includes('Profil ou entités différents'))fail();
        resume.click();release(true,null);await tick();
        if(!top()?.textContent.includes('Comparaison du relevé indisponible'))fail();
        state.session.revision++;
        await click('Reprendre');
        if(writes)fail();
        resume.click();release(true,true);await tick();
        await click('Reprendre');
        if(writes!==1)fail();
        resume.click();dispose();release(true,true);await tick();
        if(top()||reads!==5||writes!==1||unexpected)fail();
      } finally {controller.abort();root.remove();}
    }
    window.pilotDeskCheck='bureau et volets';
    {
      const {ticketPanes}=await import('/js/pages/tickets-workspace.js');
      const {bindTicketNavigation}=await import('/js/ticket-navigation.js');
      const node=()=>document.createElement('div'), area=node(),shell=node(),list=node(),detail=node(),heading=node();
      area.id='content';area.append(shell);shell.append(heading,list,detail);shell.classList.add('has-detail');
      const edit=document.createElement('textarea');edit.value='Note de test';detail.append(edit);
      document.body.append(area);
      const frame={x:44,y:53,panes:['case','list','events']};
      area.pilotFrame=frame;
      let changes=[],moves=0;
      const release=bindTicketNavigation({root:area,enabled:()=>true,move:()=>{moves++}});
      const panes=ticketPanes({root:shell},shell,list,detail,heading,()=>{});
      try{
        shell.addEventListener('pilot:configure',e=>changes.push(e.detail));
        const active=panes.layout(true);
        if(shell.dataset.listPosition!=='top'||shell.dataset.casePosition!=='left'||!detail.contains(edit))fail();
        const key=(target,name,altKey=false)=>target.dispatchEvent(new KeyboardEvent('keydown',{key:name,altKey,bubbles:true,cancelable:true}));
        const bar=shell.querySelector('[data-part=list]');
        let detached=null;
        shell.addEventListener('pilot:detach',e=>detached=e.detail);
        for(const glyph of ['external','copy']){
          const svg=bar.querySelector('button svg[data-glyph="'+glyph+'"]');
          if(!svg||svg.getAttribute('aria-hidden')!=='true'||!svg.parentElement.getAttribute('aria-label'))fail();
          if(glyph==='external')svg.parentElement.click()
        }
        if(detached!=='list'||edit.value!=='Note de test')fail();
        const path=node();
        for(const label of ['Ticket précédent','Ticket suivant']){
          const move=document.createElement('button');move.textContent=label;
          path.replaceChildren(move);panes.nameButtons(path);
          if(move.title!==label||move.getAttribute('aria-label')!==label)fail()
        }
        key(bar,'ArrowRight',true);
        key(shell.querySelector('[role=separator]'),'ArrowRight');
        await tick();
        if(moves||edit.value!=='Note de test'||changes.at(-1)?.x!==46)fail();
        if(active&&changes[0]?.panes.join(',')!=='case,events,list')fail();
        area.dispatchEvent(new CustomEvent('pilot:frame',{detail:{...frame,panes:['list','case','events']}}));
        if(shell.dataset.listPosition!=='left'||shell.dataset.casePosition!=='top')fail();
        panes.layout(false);
        if(shell.classList.contains('gp-trio')||detail.querySelector('textarea')!==edit)fail();
      }finally{panes.dispose();release();area.remove()}
    }
    window.pilotDeskCheck='ok';
  })().catch(()=>{window.pilotDeskCheck='failed '+window.pilotDeskCheck;});
  return true;
})()
