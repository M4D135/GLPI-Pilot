// The self-check supplies only an opaque choice for a synthetic, process-owned CSV.
void (async () => {
    const {api} = await import(location.origin + '/js/bridge.js');
    const {token} = await api.call('records.import', {prepareOnly:true});
    if (!token) throw Error('import');
    const source = await api.call('records.import', {token});
    if (!source.fileSource || !source.fileReadComplete || source.complete || source.testMode || source.rows !== 3)
        throw Error('import');
    // The operator's alert book is outside the exercise used earlier. The
    // isolated file has a real mapping but must never trigger incidents.
    // Self-check only. This profile cannot access real documents or install a
    // component. Require the precise denial, not a missing command or timeout.
    {
        const idle=await api.call('relais.harness.status',{});
        const gpu=await api.call('relais.graphics.status',{});
        if(idle.available||idle.installed||idle.enabled||idle.running||idle.install||
           gpu.active||gpu.available||gpu.use!=='auto')throw Error('component-check');
        const blocked=async(op,args,expected,stage)=>{
            try{await api.call(op,args);}catch(error){
                if(error?.message===expected)return;
            }
            throw Error(stage);
        };
        const locked='Déverrouillez le poste et fermez la simulation pour gérer les modèles.';
        const expired='La sélection a changé ou expiré. Choisissez de nouveau le PDF.';
        await blocked('relais.harness.install.cancel',{},locked,'component-check');
        await blocked('relais.harness.enable',{on:false},locked,'component-check');
        await blocked('relais.graphics.use',{use:'auto'},locked,'graphics-check');
        const stale={selection:'missing',page:2};
        await blocked('relais.documents.ocr.preview',stale,expired,'ocr-check');
        await blocked('relais.documents.ocr.import',{...stale,confirmed:false},expired,'ocr-check');
    }
    const bookBefore=await api.call('alerts.get',{});
    const measuresHere=await api.call('alerts.measures',{});
    if (bookBefore.rules.length || bookBefore.incidents.length ||
        measuresHere.length<109 || !measuresHere.some(m=>m.key==='active')) throw Error('alerts-catalogue');
    const rule={id:'abababababababababababababababab',name:'Contrôle du seuil',enabled:true,
        metricKey:'active',operator:'gt',evaluationMode:'value',threshold:1,
        recoveryThreshold:null,consecutiveSamples:1,minimumSample:1,requireComplete:false};
    await api.call('alerts.rules',{rules:[rule]});
    const persistedAlerts=await api.call('alerts.get',{});
    if (persistedAlerts.rules.length!==1 || persistedAlerts.rules[0].name!==rule.name ||
        (await api.call('alerts.evaluate',{})).length) throw Error('alerts-file');
    await api.call('alerts.rules',{rules:[]});
    if ((await api.call('alerts.get',{})).rules.length) throw Error('alerts-clear');
    const privateBefore=await api.call('workplace.get',{});
    const privateChoice=await api.call('workplace.preferences.save',{dayScope:4,daySearch:'filtre local',desktopReminders:false});
    const daily=await api.call('workplace.day.get',{});
    const watch=await api.call('workplace.reminders.check',{});
    const waiting=await api.call('workplace.day.handover',{revision:source.revision,hours:6});
    const ticketsHere=await api.call('workplace.ticket.list',{revision:source.revision,search:'Rappel'});
    const savedHere=await api.call('workplace.ticket.list',{saved:true});
    // An imported row must never turn into a live ticket or a private body.
    // Verify that refusing the whole group leaves the user's tabs alone.
    for(const action of ['open','section','cell','search','intelligence','links','insights','compare','handover']) {
        const denied=await api.call('workplace.ticket.'+action,{rowIndex:2,revision:source.revision})
            .then(()=>false,e=>e?.message?.startsWith('Cette source CSV / Excel contient la liste des tickets'));
        if(!denied) throw Error('private');
    }
    const afterRefusal=await api.call('workplace.ticket.list',{saved:true});
    if (JSON.stringify(savedHere)!==JSON.stringify(afterRefusal)) throw Error('private');
    const privateRestore=await api.call('workplace.preferences.save',{dayScope:privateBefore.dayScope,daySearch:privateBefore.daySearch,desktopReminders:privateBefore.desktopReminders});
    if (privateChoice.dayScope!==4 || daily.scope!==4 || daily.search!=='filtre local' || daily.desktopReminders ||
        !watch.deferred || watch.notified || watch.count!==0 || !Array.isArray(waiting.items) || waiting.items.length ||
        ticketsHere.saved || ticketsHere.total!==1 || ticketsHere.rows[0].rowIndex!==2 || !savedHere.saved ||
        privateBefore.dayScope!==privateRestore.dayScope || privateBefore.daySearch!==privateRestore.daySearch) throw Error('private');
    const grid = await api.call('records.list', {search:'Rappel'});
    if (grid.total !== 1 || grid.rows[0].index !== 2 || grid.rows[0].cells[3] !== '20') throw Error('grid');
    const model = await api.call('dashboard.get',{businessView:'weather'});
    const liveCatalog=await api.call('dashboard.catalog',{runId:model.runId,revision:model.revision});
    if(JSON.stringify(liveCatalog)!==JSON.stringify(model.catalog) ||
       !liveCatalog.metrics.find(m=>m.key==='high')?.available ||
       liveCatalog.metrics.find(m=>m.key==='stale')?.available!==false ||
       liveCatalog.distributions.find(m=>m.key==='status')?.count!==3 ||
       liveCatalog.distributions.find(m=>m.key==='active-category')?.available!==false) throw Error('catalog');
    const metric = key => model.snapshot.metrics.find(m=>m.key===key);
    if (!model.fileSource || model.simulation || metric('active').value !== 2 ||
        metric('high').value !== 1 || metric('high').sample !== 1) throw Error('metrics');
    const selection = {runId:model.runId,revision:model.revision,kind:'metric',key:'active'};
    const rows = await api.call('dashboard.rows', selection);
    if (rows.total !== 2 || rows.rows[1].index !== 2 || rows.rows[1].values[3] !== '20') throw Error('rows');
    const revision=source.revision;
    const period={from:'2040-01-01',to:'2040-01-08',timeZoneId:'Europe/Paris'};
    const offer=await api.call('calendar.suggest',{...period,limit:2,intervention:{
        id:"123456781234123412341234567890ab",title:"Entretien fictif",startLocal:"2040-01-03T10:07",
        endLocal:"2040-01-03T11:22",timeZoneId:period.timeZoneId}});
    if(offer.suggestions?.length!==2 || offer.suggestions[0].startLocal!=='2040-01-03T10:07' ||
       offer.suggestions[0].score!==60 || offer.rejected.length) throw Error('slots');
    const available=await api.call('calendar.tickets',{...period,revision,unplanned:true});
    const selectedTicket=available.rows.find(t=>t.id==='20');
    if(available.total!==2 || !selectedTicket || selectedTicket.rowIndex!==2 || selectedTicket.url ||
       !selectedTicket.active || selectedTicket.title!=='Rappel') throw Error('ticketagenda');
    // Exercise the non-demo bridge over exactly the rows checked above. A
    // failed multi-select must not discard the previous selection.
    {
        const invoke=(op,args,stage)=>api.call(op,args).catch(()=>{throw Error(stage)});
        const map=await invoke('maps.workspace.get',{revision,visitDate:'2040-01-03'},'map-read');
        if(!map.token || map.simulation || map.revision!==revision || map.totals.tickets!==2 ||
           map.sourceRows!==3 || map.selected!==0) throw Error('map-read');
        const read=(op,rest={})=>invoke('maps.workspace.'+op,{token:map.token,...rest},'map-'+op);
        const page=await read('rows',{search:'Rappel'});
        if(page.total!==1 || page.items[0].ticket.rowIndex!==selectedTicket.rowIndex ||
           page.items[0].ticket.id!==selectedTicket.id) throw Error('map-rows');
        const chosen=await read('select',{rows:[2,2]});
        const refused=await api.call('maps.workspace.select',{token:map.token,rows:[99]})
            .then(()=>false,e=>e?.message?.includes('hors du périmètre'));
        const reread=await read('rows',{search:'Rappel'});
        const focus=await read('search',{rowIndex:2});
        if(chosen.selected!==1 || !refused || !reread.items[0].selected || focus.focusedRow!==2 ||
           focus.total!==2 || !(focus.indices.includes(2))) throw Error('map-search');
        if((await read('select',{clear:true})).selected!==0) throw Error('map-select');
        const close=await invoke('maps.tiles',{token:map.token,enabled:false},'map-close');
        if(close.enabled!==false) throw Error('map-close');
        const field=(op,args={})=>invoke('field.'+op,args,'sheet-'+op);
        const catalogue=await field('catalogue.get');
        const options=await field('options');
        const listing=await field('get');
        if(!catalogue.catalogue.references.length || options.revision!==revision ||
            listing.total!==0 || listing.revision!==revision) throw Error('sheet-get');
        const sheet=await field('open',{...period,revision,ticketKey:selectedTicket.key});
        if(!sheet.token || sheet.document.plan.owner.key!==selectedTicket.key ||
           sheet.document.tickets[0].id!=='20' || sheet.readOnly) throw Error('sheet-open');
        if((await field('kits',{token:sheet.token})).suggestions.length) throw Error('sheet-kits');
        if(!(await field('close',{token:sheet.token})).closed || (await field('get')).total!==0)
            throw Error('sheet-close');
    }
    const agendaView=await api.call('calendar.get',{...period,ticketSearch:{revision,search:'Rappel'}});
    if(!agendaView.sourceLoaded || agendaView.sourceRevision!==revision || agendaView.backlogTotal!==1 ||
       agendaView.backlog[0].key!==selectedTicket.key || agendaView.occurrences.length) throw Error('agenda');
    for(const format of ['ics','html']){
        const prepared=await api.call('calendar.export',{...period,format});
        if(!prepared.cancelled || prepared.count!==0 || !(prepared.preparedBytes>80)) throw Error('exportagenda');
    }
    const linkedVisits=await api.call('calendar.forTicket',{...period,ticketKey:selectedTicket.key});
    const free=await api.call('calendar.summary',period);
    if(linkedVisits.total!==0 || free.summary.interventions!==0 || free.upcoming.length ||
       free.timeZoneId!==period.timeZoneId) throw Error('linkedagenda');
    const capacity={key:'manual:test-resource',label:'Banc horaire',teamKeys:[],active:true,timeZoneId:period.timeZoneId,
        workPeriods:[{day:1,startMinute:540,endMinute:720,capacityMinutes:150}],capacityDays:[]};
    const createdPerson=await api.call('calendar.resource.save',{resource:capacity,expectedRevision:0});
    const updatedPerson=await api.call('calendar.resource.save',{resource:{...capacity,label:'Banc horaire modifié'},expectedRevision:createdPerson.revision});
    const rosterView=await api.call('calendar.get',period);
    const reloadedPerson=rosterView.resources.find(p=>p.key===capacity.key);
    if(!createdPerson.saved || !createdPerson.pending || createdPerson.revision!==1 || updatedPerson.revision!==2 ||
        !reloadedPerson?.capacityKnown || !reloadedPerson.saved || reloadedPerson.revision!==2 ||
        reloadedPerson.label!=='Banc horaire modifié' || reloadedPerson.workPeriods[0].capacityMinutes!==150) throw Error('rostersave');
    const dueNow=await api.call('calendar.reminders.check',{scope:'all',notify:false});
    if(dueNow.due!==false || dueNow.count!==0 || dueNow.items.length) throw Error('reminders');
    const proposal={id:'762257d8cf0a47fd9bf361f1d747403d',title:'Visite provisoire',startLocal:'2040-01-03T10:00',
        endLocal:'2040-01-03T11:00',timeZoneId:period.timeZoneId};
    const requestVisit={intervention:proposal,expectedRevision:0};
    const previewVisit=await api.call('calendar.preview',requestVisit);
    if (!previewVisit.preview || previewVisit.saved || previewVisit.occurrences.length!==1 ||
        (await api.call('calendar.get',period)).occurrences.length) throw Error('appointment');
    const saveVisit=await api.call('calendar.save',requestVisit);
    const visitId={id:proposal.id};
    const readVisit=()=>api.call('calendar.item',visitId);
    if (!saveVisit.saved || saveVisit.item.revision!==1 || (await readVisit()).intervention.title!==proposal.title ||
        (await api.call('calendar.get',period)).occurrences.length!==1) throw Error('appointment');
    const moveVisit=await api.call('calendar.shift',{items:[{...visitId,expectedRevision:1}],minutes:25});
    if (!moveVisit.preview || !moveVisit.token || moveVisit.saved) throw Error('appointment');
    const visitMoved=await api.call('calendar.shift',{token:moveVisit.token});
    if (!visitMoved.saved || !visitMoved.undoToken || (await readVisit()).intervention.startLocal!=='2040-01-03T10:25')
        throw Error('appointment');
    const visitReverted=await api.call('calendar.undo',{token:visitMoved.undoToken});
    const oldVisit=await readVisit();
    if (!visitReverted.undone || oldVisit.revision!==3 || oldVisit.intervention.startLocal!==proposal.startLocal)
        throw Error('appointment');
    const visitRemoved=await api.call('calendar.remove',{...visitId,expectedRevision:3});
    if (!visitRemoved.removed || !visitRemoved.saved || (await api.call('calendar.get',period)).occurrences.length)
        throw Error('appointment');
    const diagnostic=await api.call('records.divergences',{revision});
    if (diagnostic.available!==false || !diagnostic.reason.startsWith('Aucun diagnostic') || diagnostic.document) throw Error('diagnostic');
    const profile=await api.call('dashboard.business.bootstrap',{});
    const editorProfile=await api.call('dashboard.business.settings.get',{});
    if (!profile.hasSource || profile.revision!==revision || !/^[0-9A-F]{64}$/.test(profile.fingerprint) ||
        profile.views.length!==9 || profile.weatherThresholdPresets.length!==14 || profile.emptyWeather!==null ||
        !profile.business.weatherRules.length || JSON.stringify(profile)!==JSON.stringify(editorProfile)) throw Error('weatherprofile');
    const columns=(await api.call('records.columns',{})).columns;
    columns[1].width=444;
    const saved=await api.call('records.saveView',{revision,name:'Rappels privés',search:'Rappel',
        columns,transform:{filters:[{column:0,operator:'not-empty'}]}});
    await api.call('records.columns',{revision,columns:saved.columns});
    const views=await api.call('records.views',{});
    if (views.length!==1 || views[0].id!==saved.id || views[0].columnsCount!==4 ||
        views[0].transform.filters[0].value!=='' || saved.headerFingerprint.length!==64) throw Error('view');
    for (const format of ['csv','xlsx']) {
        const exported=await api.call('records.export',{revision,format,view:true,search:saved.search,transform:saved.transform});
        if (!exported.cancelled || exported.saved || exported.preparedRows!==1 || exported.preparedColumns!==4 ||
            exported.preparedBytes<(format==='xlsx'?900:20)) throw Error('export');
    }
    const editor=await api.call('mapping.get',{});
    if (editor.target!=='LocalResult' || editor.revision!==revision || editor.roles.length!==33 ||
        !editor.roles.every(r=>r.stateLabel)) throw Error('mapping');
    const settings=structuredClone(editor.settings);
    settings.valueDictionaries={status:{Nouveau:'Ouvert'}};
    settings.columnMappings.assignee='Titre';
    const proposed=await api.call('mapping.preview',{revision,settings});
    if(!proposed.some(c=>c.role==='status' && c.row===0 && c.interpreted==='Ouvert') ||
        (await api.call('records.cell',{revision})).interpreted!=='Nouveau') throw Error('mapping');
    const applied=await api.call('mapping.save',{revision,settings});
    if(applied.revision!==revision+1 || applied.target!=='LocalResult' ||
        (await api.call('records.cell',{revision:applied.revision})).interpreted!=='Ouvert') throw Error('mapping');
    const q=await api.call('records.quality',{});
    if (q.issueCount!==0 || q.issues.length || !q.completeness.startsWith('Réception non confirmée') ||
        q.columns[2].role!=='title' || !q.coverage.startsWith('Couverture : 5 / 33') || q.columns[2].present!==3 || q.columns[1].coverage!=='66,7 %' ||
        q.summary!==[q.completeness,q.coverage,q.interpretation].join('\n')) throw Error('quality');
    const roster=await api.call('identity.get',{limit:50,search:'Rappel'});
    if (roster.total!==1 || roster.people[0].key!=='RAPPEL' || roster.people[0].ticketCount!==1 ||
        roster.people[0].fromCalendar || !roster.people[0].fromSource) throw Error('roster');
    // The test dictionary above changes Nouveau into Ouvert, an unknown
    // status in 6.4. Only En attente remains in the list of active rows.
    const overview=await api.call('workplace.overview',{});
    const priorities=await api.call('workplace.overview.rows',{token:overview.token,key:'active'});
    const incidents=await api.call('workplace.day.outages',{revision:applied.revision});
    if(!overview.hasSource || overview.total!==3 || overview.sourceTotal!==3 || !overview.token ||
       String(priorities.rows)!=='2' || !overview.warnings.some(w=>w.includes('statuts absents ou non reconnus')) || incidents.groups!==undefined ||
       incidents.message!=='Un service explicite et une date d’ouverture identifiables sont nécessaires. Aucun regroupement déduit des seuls titres.') throw Error('overview');
    const planning='workplace.planning.';
    const savedScenario=await api.call(planning+'save',{name:'Préparation équipe',date:'2026-10-22'});
    const planArgs={revision:applied.revision};
    const dispatch=await api.call(planning+'get',planArgs);
    const handoff=await api.call(planning+'handover',{...planArgs,technicianKey:'Rappel'});
    const filePlan=await api.call(planning+'export',planArgs);
    const removedProposal=await api.call(planning+'remove',{ticketKey:'absent'});
    if (!savedScenario.saved || savedScenario.count!==0 || dispatch.name!=='Préparation équipe' ||
        dispatch.total!==0 || dispatch.technicians.length!==3 || handoff.proposed!==0 ||
        !handoff.text.includes('Rappel') || filePlan.saved || filePlan.preparedRows!==0 ||
        !(filePlan.preparedBytes>50) || !removedProposal.saved) throw Error('planning');
    const technician='workplace.technicians.';
    const techKey={technicianKey:'Rappel'};
    const pickTech=await api.call(technician+'save',{...techKey,preference:{favorite:true,activeTarget:4,primaryTerritories:['Nord'],skills:['Réseau'],unavailableFrom:'2026-10-22',unavailableUntil:'2026-10-23'}});
    const savedTech=await api.call(technician+'preference',techKey);
    const workload=await api.call(technician+'get',{revision:applied.revision,favorites:true});
    const assignedRows=await api.call(technician+'rows',{...techKey,measure:'total',revision:applied.revision});
    if (pickTech.key!=='RAPPEL' || !savedTech.preference.favorite || savedTech.preference.activeTarget!==4 ||
        !workload.available || workload.total!==1 || workload.rows[0].key!=='RAPPEL' ||
        assignedRows.total!==1 || assignedRows.rows[0].rowIndex!==2) throw Error('workload');
    const dayScope={revision:applied.revision,date:'2026-10-22'};
    const teamGrid=await api.call(technician+'coverage',{...dayScope,days:1,territory:'Nord',skill:'Réseau'});
    const relief=await api.call(technician+'relief',{...dayScope,technicianKey:'RAPPEL'});
    const teamFile=await api.call(technician+'export',dayScope);
    if(teamGrid.total!==2 || teamGrid.rows?.length!==2 || !relief.empty || teamFile.saved ||
        teamFile.preparedRows!==3 || !(teamFile.preparedBytes>200)) throw Error('coverage');
    await api.call(technician+'save',{...techKey,preference:{}});
    if((await api.call(technician+'preference',techKey)).preference.favorite) throw Error('workload');
    const followup=await api.call('dashboard.get',{businessView:'followup'});
    const writers=followup.widgets.find(w=>w.settings.kind==='participation' && w.settings.sourceKey==='comparison');
    if (!writers?.available || writers.rowCount!==3) throw Error('participants');
    const pageArgs={revision:applied.revision,runId:followup.runId,widgetId:writers.id,kind:'participation'};
    const people=await api.call('dashboard.data',{...pageArgs,offset:0,limit:10});
    const assigned=people.participants.find(p=>p.name==='Rappel');
    if (!people.assignmentAvailable || !assigned || assigned.assigned!==1) throw Error('participants');
    const drill={...pageArgs,key:assigned.key,part:'assigned'};
    const matches=await api.call('dashboard.rows',drill);
    if(matches.total!==1 || matches.rows[0].index!==2 || matches.rows[0].values[3]!=='20') throw Error('participants');
    // The Windows check validates an in-memory package with history and
    // roaming disabled, then cancels before touching the real clipboard.
    const copyGuard=await api.call('dashboard.copyIds',drill).then(()=>false,e=>e?.message==='Copie annulée.');
    if(!copyGuard) throw Error('participants');
    const chosen=await api.call('identity.set',{key:'RAPPEL',revision:applied.revision});
    if (chosen.revision!==applied.revision+1 ||
        (await api.call('identity.get',{currentOnly:true})).current?.key!=='RAPPEL') throw Error('choose');
    const privateScope=await api.call('workplace.scope',{});
    if(privateScope.personalTechnician!=='RAPPEL' || !privateScope.profile.hasSource ||
        privateScope.profile.revision!==chosen.revision || privateScope.technicians.length!==3 ||
        !privateScope.technicians.some(t=>t.key==='RAPPEL' && t.name==='Rappel'))throw Error('choose');
    const chosenByTeam=await api.call(technician+'me',techKey);
    if(chosenByTeam.personalTechnician!=='RAPPEL') throw Error('coverage');
    const sameCalendar=await api.call('calendar.identity',{key:'RAPPEL'});
    const samePerson=await api.call('identity.set',{key:'RAPPEL',revision:chosen.revision});
    if (sameCalendar.personalTechnician!=='RAPPEL' || samePerson.revision!==chosen.revision ||
        (await api.call('identity.get',{currentOnly:true})).revision!==chosen.revision) throw Error('choose');
    const mine=await api.call('records.list',{mine:true});
    if (mine.total!==1 || mine.rows[0].index!==2) throw Error('mine');
    for (const format of ['csv','xlsx']) {
        const scope=await api.call('records.export',{revision:chosen.revision,view:true,mine:true,format});
        if(!scope.cancelled || scope.saved || scope.preparedRows!==1 || scope.preparedColumns!==4)
            throw Error('personalexport');
    }
    const cleared=await api.call('identity.clear',{revision:chosen.revision});
    if(cleared.revision!==chosen.revision+1 || (await api.call('identity.get',{currentOnly:true})).current)
        throw Error('clear');
    const call=(op,a={})=>api.call('queries.'+op,a);
    const library=await call('list');
    const template=library.queries.find(q=>q.baseProbe==='total');
    const columnsForQuery=await call('fields',{search:'column:'});
    if(!template || library.maximum!==128 || columnsForQuery.total!==4 ||
       !columnsForQuery.fields.some(f=>f.key==='column:Titre')) throw Error('query');
    const query={...await call('get',{id:template.id}),id:crypto.randomUUID().replaceAll('-',''),
        name:'HP lecture temporaire',category:'Villes',groupBy:'role:status',groupBySecondary:'',groupByTertiary:'',
        baseProbe:'total',aggregate:'count',conditions:[],conditionExpression:'',parameters:[],computedFields:[]};
    const stored=await call('save',{query});
    const afterSave=await api.call('session.get');
    if(stored.id!==query.id || afterSave.revision!==cleared.revision+1) throw Error('querysave');
    const run=await call('preview',{query,revision:afterSave.revision});
    const runKey={revision:afterSave.revision,runId:run.runId};
    if(run.rows!==3 || (await call('results',runKey)).total!==3 || (await call('rows',runKey)).rows[2].index!==2 ||
        (await call('explain',{...runKey,rowIndex:2})).decision!=='true') throw Error('queryrun');
    for(const format of ['csv','xlsx']){
        const hierarchy=format==='xlsx';
        const copy=await call('results.export',{...runKey,hierarchy,format});
        if(!copy.cancelled || copy.preparedRows!==3 || copy.preparedColumns!==(hierarchy?8:4) || !(copy.preparedBytes>0))
            throw Error('querycopy');
    }
    const pack=await call('export',{category:'Villes'});
    if(!pack.cancelled || pack.preparedRows!==12 || !(pack.preparedBytes>0)) throw Error('querypack');
    const ageBoard=await api.call('dashboard.get',{businessView:'oldest'});
    const ageStock=ageBoard.widgets.find(w=>w.settings.kind==='oldest' && w.settings.sourceKey==='tickets');
    if (!ageStock || ageStock.available || ageStock.content?.datedCount!==0 || ageStock.rowCount!==3 ||
        !ageStock.unavailableReason.includes('Date d’ouverture')) throw Error('chronology');
    const mainBoard=await api.call('dashboard.get',{});
    const slideKey={runId:mainBoard.runId,revision:mainBoard.revision};
    const initialDeck=await api.call('dashboard.presentation.get',slideKey);
    const firstWidget=mainBoard.widgets.find(w=>w.available);
    if(!firstWidget) throw Error('deckwidget');
    const deck={version:1,slides:[{id:'essai',title:'Équipe & priorités',items:[{id:'chiffre',widgetId:firstWidget.id}]}]};
    const updatedDeck=await api.call('dashboard.presentation.save',{...slideKey,baseFingerprint:initialDeck.fingerprint,deck});
    const reread=await api.call('dashboard.presentation.get',slideKey);
    if(reread.fingerprint!==updatedDeck.fingerprint || reread.deck.slides[0].items[0].width!==1000 ||
        reread.revision!==slideKey.revision) throw Error('deckread');
    const reverted=await api.call('dashboard.presentation.save',{...slideKey,baseFingerprint:reread.fingerprint,deck:initialDeck.deck});
    if(reverted.fingerprint!==initialDeck.fingerprint) throw Error('deckreset');
    const privateBoard=await api.call('dashboard.board.create',{name:'HP test requête',preset:'empty'});
    const linked=await call('widget.add',{queryId:query.id,boardId:privateBoard.boardId,grouped:true});
    const view=await api.call('dashboard.get',{boardId:privateBoard.boardId});
    const indicator=view.widgets[0];
    if(!linked.added || linked.boardId!==privateBoard.boardId || !indicator?.available ||
        indicator.rowCount!==3 || indicator.content?.buckets?.length!==3 ||
        indicator.settings.sourceKey!=='query-group:'+query.id) throw Error('querywidget');
    const linkedRows=await api.call('dashboard.rows',{revision:view.revision,runId:view.runId,widgetId:indicator.id,kind:'metric',key:'total'});
    if(linkedRows.total!==3 || linkedRows.rows[2].index!==2) throw Error('querywidgetrows');
    await api.call('dashboard.layout.undo',{});
    const resetWidget=await api.call('dashboard.layout.get',{});
    if(resetWidget.boards.find(b=>b.id===privateBoard.boardId)?.widgets.length!==0) throw Error('queryundo');
    await api.call('dashboard.layout.undo',{});
    const editMatrix=await api.call('mapping.get',{});
    const matrixSettings=structuredClone(editMatrix.settings);
    delete matrixSettings.columnMappings.assignee;
    matrixSettings.columnMappings.category='Titre';
    await api.call('mapping.save',{revision:editMatrix.revision,settings:matrixSettings});
    const matrixRun=await api.call('dashboard.get',{});
    const cellArgs={revision:matrixRun.revision,runId:matrixRun.runId,kind:'matrix',key:'category-status'};
    const cells=await api.call('dashboard.data',{...cellArgs,limit:30});
    const cell=cells.rows.find(c=>c.rowLabel==='Rappel'&&c.count===1);
    if(!cell) throw Error('matrix');
    const cellDetail=await api.call('dashboard.rows',{...cellArgs,label:cell.rowLabel,columnLabel:cell.columnLabel});
    if(cellDetail.total!==1 || cellDetail.rows[0].values[3]!=='20') throw Error('matrix');
    const closed = await api.call('records.file.close', {});
    if ((await call('get',{id:query.id})).name!==query.name ||
        !(await call('delete',{id:query.id})).deleted || (await call('list')).queries.length!==library.queries.length)
        throw Error('queryrestore');
    const afterDelete=await call('export',{category:'Villes'});
    if(!afterDelete.cancelled || afterDelete.preparedRows!==11) throw Error('querypackrestore');
    const prior=(await api.call('session.get')).revision;
    const pv=await call('import.preview',{builtIn:'Villes'});
    if(pv.identical!==11 || pv.added!==0 || (await call('import.commit',{previewId:pv.previewId})).added!==0 ||
        (await api.call('session.get')).revision!==prior) throw Error('queryimport');
    const original=await api.call('mapping.get',{});
    if(original.target!=='CurrentConfiguration' || original.headers.length ||
        original.settings.valueDictionaries?.status?.Nouveau) throw Error('isolation');
    if (closed.loaded || closed.fileSource || closed.revision <= source.revision) throw Error('restore');
    const before=await api.call('dashboard.layout.get',{personal:true});
    const id=await api.call('dashboard.board.create',{personal:true,name:'HP essai',preset:'service'});
    const after=await api.call('dashboard.layout.get',{personal:true});
    const board=after.boards.find(b=>b.id===id.boardId);
    if(!board || board.widgets.length!==14 || board.sections.length!==5 || after.activeBoardId!==id.boardId ||
        after.boards.length!==before.boards.length+1) throw Error('board');
    await api.call('dashboard.layout.undo',{personal:true});
    const restored=await api.call('dashboard.layout.get',{personal:true});
    if (JSON.stringify(restored)!==JSON.stringify(before)) throw Error('undo');
    await api.call('dashboard.layout.redo',{personal:true});
    if((await api.call('dashboard.layout.get',{personal:true})).activeBoardId!==id.boardId) throw Error('redo');
    await api.call('dashboard.layout.undo',{personal:true});
    document.body.dataset.localSourceTest = 'ok';
})().catch(err=>{document.body.dataset.localSourceTest=['component-check','graphics-check','ocr-check','map-read','map-rows','map-select','map-search','map-close','sheet-options','sheet-get','sheet-catalogue.get','sheet-open','sheet-kits','sheet-close','private','planning','overview','coverage','workload','chronology','appointment','matrix','slots','participants','exportagenda','catalog','rostersave','reminders','ticketagenda','agenda','linkedagenda','diagnostic','weatherprofile','import','grid','metrics','rows','restore','view','export','mapping','isolation','quality','query','querysave','queryrun','queryrestore','querycopy','querypack','querypackrestore','queryimport','querywidget','querywidgetrows','queryundo','deckwidget','deckread','deckreset','roster','choose','mine','personalexport','clear','board','undo','redo'].includes(err.message)?err.message:'bridge'});
