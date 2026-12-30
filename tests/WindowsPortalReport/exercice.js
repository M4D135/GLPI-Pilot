void (async () => {
    const {api} = await import(location.origin + '/js/bridge.js');
    const trace = document.body.dataset;
    const call = (operation,args={}) => {
        trace.exerciseStep = operation;
        return api.call(operation,args);
    };
    const check = (v,reason) => {if (!v) throw new Error(reason)};
    let {revision} = await call('session.get');
    const page = await call('workplace.ticket.list',{revision,page:0,pageSize:5});
    check(page.total === 60 && page.rows.length === 5,'liste');
    const ticketKey = (await call('workplace.ticket.open',{revision,rowIndex:0})).personal.key;
    const {rows,readAt} = await call('workplace.ticket.links',{ticketKey,kind:'document'});
    check(rows.length === 1 && readAt,'document');
    const doc = await call('workplace.document.download',{ticketKey,readAt,index:0});
    check(doc.cancelled && doc.preparedBytes > 0,'export');
    const otherKey = (await call('workplace.relation.open',{ticketKey,readAt,index:1})).ticketKey;
    const pair = await call('workplace.ticket.compare',{ticketKey,otherKey});
    check(pair.left.id === '1' && pair.right.id === '2','relation');
    check((await call('workplace.ticket.insights',{ticketKey})).documentTotal === 1,'bilan');
    check((await call('workplace.ticket.intelligence',{ticketKey})).comparedRows === 59,'rapprochement');
    check((await call('workplace.ticket.handover',{ticketKey})).text.includes('SIMULATION LOCALE'),'transmission');
    check((await call('workplace.ticket.recurrence',{ticketKey,equipmentColumn:'Lieu'})).headers.length === 23,'récurrence');

    const queue = {revision,rows:[0,1,0]};
    await call('workplace.queue.add',queue);
    check((await call('workplace.queue.add',queue)).added === 0,'doublon');
    const order = await call('workplace.queue.move',{ticketKey:otherKey,direction:-1});
    check(order.tickets.find(t=>t.key === otherKey).queueOrder != null,'file');
    const before = await call('history.archive',{revision});
    await call('history.protect',{id:before.id,protect:true});
    const after = await call('history.archive',{revision});
    await call('history.list');
    check(before.rows === 60 && after.rows === 60 && before.id !== after.id,'archives');
    const {comparisonId} = await call('history.compare',{beforeId:before.id,afterId:after.id});
    await call('history.changes',{comparisonId});
    check((await call('history.absent.references',{comparisonId,revision})).total === 0,'absences');
    const {reportId} = await call('history.analyze',{snapshotId:after.id,count:10,cadenceHours:24});
    await call('history.analysis.page',{reportId,section:'movements'});
    check((await call('history.ticket',{sourceKey:before.sourceKey,ticketId:'1'})).length === 2,'versions');
    const pop = await call('populations.list');
    const entry = {sourceKey:pop.sourceKey,siteId:pop.sites[0].id,siteLabel:pop.sites[0].name,unit:'people',
        count:120,fromDate:'2024-01-01',untilDate:'2024-06-30',reference:'Exemple'};
    await call('populations.upsert',{revision,entry});
    await call('populations.delete',{entry});

    await call('field.options');
    const cat = await call('field.catalogue.get');
    await call('field.catalogue.save',{catalogue:cat.catalogue,expectedRevision:cat.revision});
    const draft = await call('field.open',{ticketKey,revision});
    const plan = draft.document.plan;
    plan.lines = [{id:'line-1',referenceId:'rj45-3m',code:'DEMO-RJ45',label:'Cordon réseau RJ45 3 m (fictif)',
        category:'Câblage (démonstration)',unit:'piece',quantity:2,preparedQuantity:1,reusable:false,note:'Test'}];
    const saved = await call('field.save',{token:draft.token,plan});
    const list = await call('field.get',{scope:'all'});
    check(saved.saved && list.rows.some(r=>r.readiness === 'partial'),'matériel');
    const second = await call('field.open',{ticketKey:otherKey,revision});
    check((await call('field.kits',{token:second.token})).suggestions.length > 0,'kit');
    await call('field.close',{token:second.token});
    await call('field.versions',{id:saved.id});
    const report = await call('field.report',{selections:[{id:saved.id,expectedRevision:saved.revision}]});
    check(report.html.includes('Content-Security-Policy'),'fiche');
    check((await call('field.printed',{token:report.token})).saved,'marquage');

    const board = (verb,args) => call('dashboard.'+verb,args);
    const profile = await board('business.bootstrap');
    const scoped = await board('get',{businessView:'workspace',focusKeys:['group:'+profile.groups[0]]});
    check(scoped.snapshot.rowCount > 0 && scoped.snapshot.rowCount < 60,'groupe');
    const run = await board('get');
    const request = {revision,runId:run.runId};
    check((await board('rows',{...request,kind:'metric',key:'total'})).total === 60,'tickets');
    check((await board('data',{...request,kind:'distribution',key:'status'})).total > 1,'statuts');
    await board('history',request);
    const exported = await board('layout.export');
    check(exported.cancelled && exported.preparedBytes>0 && (await board('layout.import')).cancelled,'fichiers');
    const p = await board('presentation.get',request);
    const deck = {version:1,slides:[{id:'s',title:'Synthèse',items:[{id:'block',widgetId:run.widgets[0].id,x:0,y:0,width:400,height:220}]}]};
    await board('presentation.save',{...request,baseFingerprint:p.fingerprint,deck});
    const layout = await board('layout.get');
    layout.boards[0].name = 'Contrôle';
    await board('layout.save',{layout});
    await board('layout.undo');
    await board('layout.redo');
    const copy = await board('get');
    check((await board('layout.append',{layout:copy.layout,baseFingerprint:copy.baseFingerprint})).added > 0,'ajout');
    await board('board.create',{name:'Poste',preset:'empty'});
    await board('selection.remember',{selection:{focusKeys:[],technicianKey:'',crossFilters:[]}});
    await board('business.copy',{businessView:'groups'});
    await board('business.reset',{businessView:'groups'});
    const q = (name,args) => call('queries.'+name,args);
    await q('list');
    await q('fields',{revision,search:'Titre'});
    const query = {id:'ffffffffffffffffffffffffffffffff',name:'Par statut',description:'',category:'Tests',
        baseProbe:'total',match:'all',aggregate:'count',aggregateField:'',groupBy:'role:status',favorite:false,
        conditionExpression:'',parameters:[],computedFields:[],groupBySecondary:'',groupByTertiary:'',
        groupDateBucket:'none',secondaryDateBucket:'none',tertiaryDateBucket:'none',percentile:90,conditions:[]};
    const id = (await q('save',{query})).id;
    const savedQuery = await q('get',{id});
    const result = await q('preview',{revision,query:savedQuery});
    const runQuery = {revision,runId:result.runId};
    const groups = await q('results',runQuery);
    check(groups.rows.length>1 && groups.rows.reduce((n,g)=>n+g.count,0)===60,'partition');
    const qPage = await q('rows',{...runQuery,offset:2,columnOffset:20,limit:4});
    check(qPage.total===60 && qPage.rows[0].index===2 && qPage.columns.length===3,'page');
    check((await q('explain',{...runQuery,rowIndex:2})).decision==='included','justification');
    for(const hierarchy of [false,true]){
        const prepared=await q('results.export',{...runQuery,format:hierarchy?'csv':'xlsx',hierarchy});
        check(prepared.cancelled && prepared.preparedBytes>0 && prepared.preparedRows>0,'résultats exportés');
    }
    check((await q('delete',{id})).deleted,'suppression de la requête');
    {
        const columns = (await call('records.columns')).columns;
        columns[0].width=14;
        columns[1].width=395;
        const transform={filters:[{column:2,operator:'eq',value:'resolu'}],sorts:[{column:0,type:'number',descending:true}]};
        const saved=await call('records.saveView',{revision,name:'Tickets résolus',columns,transform,search:''});
        check(saved.columnsCount===23 && saved.headerFingerprint.length===64,'structure');
        const reopened=(await call('records.views')).find(v=>v.id===saved.id);
        const resized=await call('records.columns',{revision,columns:reopened.columns});
        check(resized.columns[0].width===70 && resized.columns[1].width===395,'largeur');
        const result=await call('records.list',{revision,transform:reopened.transform});
        check(result.rows.length===10 && result.rows[0].index>result.rows[9].index,'ordre des résolus');
        const tmp=await call('records.saveView',{revision,name:'Essai',columns});
        check((await call('records.removeView',{id:tmp.id})).removed && (await call('records.views')).length===1,'retrait');
    }
    {
        check(!(await call('study.idle',{enabled:false})).atRest.allowed,'veille');
        check((await call('study.start')).started,'étude');
        const {id,reviewed,status}=(await call('study.view')).cards[0].card;
        check(!reviewed && status==='proposed','validation manuelle');
        const approved=await call('study.review',{id,verdict:'corrected',signs:['Coupure'],causes:['À confirmer'],gestures:['Contrôler le raccordement'],controls:['Tester le poste']});
        check(approved.topics[0].card.reviewed,'correction');
        const feedback={key:'savoir:'+id,conversationId:'essai-hp',works:false};
        const {receipt}=await call('study.feedback',feedback);
        check(receipt,'reçu');
        await call('study.feedback',{...feedback,undo:receipt});
        await call('study.stop');
        check((await call('trial.state')).state==='none','épreuve vierge');
        const run=await call('trial.start',{length:'courte'});
        check(run.items.length>0 && run.done===0,'série');
        const question=await call('trial.item',{id:run.items[0].id});
        check(question.title && question.expected && !question.asked,'question');
        check((await call('trial.pause')).state==='paused','pause');
        check((await call('trial.resume')).state==='running','reprise');
        check((await call('trial.finish')).state==='over','fin');
        const aggregate=JSON.parse((await call('trial.report')).text);
        check(aggregate.prepared===run.items.length && aggregate.graded===0 && !JSON.stringify(aggregate).includes(question.title),'confidentialité');
        check((await call('trial.save')).preparedBytes>0 && (await call('trial.copy')).cancelled,'rapport sans texte');
        check((await call('trial.erase')).state==='none','effacement');
    }
    {
        const enrich=(verb,args)=>call('workplace.enrichment.'+verb,args);
        check((await enrich('prepare',{revision,rows:[0,3,0],limit:1,label:'Essai'})).queue.total===2,'file de lecture');
        check((await enrich('run')).attempted===1 && (await enrich('run')).attempted===1 && (await enrich('run')).attempted===0,'lectures bornées');
        check((await enrich('get')).rows[0].outcome.state==='Lu','lecture');
        check((await enrich('open',{ticketKey})).ticketKey===ticketKey,'fiche lue');
        await call('workplace.day.handover',{revision,hours:24});
        await call('workplace.day.outages',{revision});
        await call('workplace.reminders.check');
    }
    {
        await call('automation.get');
        await call('automation.save',{scheduledExtraction:false,fixedTimes:'09:30;14:00',weekDays:'1,2,3,4,5'});
        check((await call('automation.tick')).skipped,'veille inerte');
        await call('automation.recipe');
        await call('alerts.rules',{rules:[{id:'11111111111111111111111111111111',name:'Volume actif',metricKey:'active',operator:'gt',evaluationMode:'value',threshold:10,recoveryThreshold:5,consecutiveSamples:1,minimumSample:1,requireComplete:true,enabled:true}]});
        check((await call('alerts.evaluate')).some(r=>r.active && r.value===40),'alerte');
        check((await call('objects.discover')).some(m=>m.key==='ticket' && m.count===60),'découverte');
        check((await call('objects.collect',{fields:true})).completed===5,'collecte locale');
        check((await call('objects.archives')).length===5,'archives locales');
        const page=await call('objects.search',{module:'ticket',offset:50});
        check(page.rows.length===10 && !page.more,'page finale');
        check((await call('objects.open',{module:'ticket',id:'1'})).ticketKey===ticketKey,'objet');
    }
    {
        const {settings,roles}=await call('mapping.get');
        check(roles.some(r=>r.role==='id' && r.index===0),'identifiant');
        check((await call('mapping.preview',{revision,settings})).some(r=>r.role==='created'),'aperçu');
        const savedMapping=await call('mapping.save',{revision,settings});
        check(savedMapping.target==='LocalResult' && savedMapping.revision===revision+1,'affectation');
        const refreshed=await call('session.get');
        check(refreshed.revision===savedMapping.revision,'révision après affectation');
        revision=refreshed.revision;
        const key='manual:00112233445566778899001122334455';
        const resource={key,label:'Ressource de test',timeZoneId:'Europe/Paris',workPeriods:[],teamKeys:[],capacityDays:[],active:true};
        await call('calendar.resource.save',{resource,expectedRevision:0});
        const cal=await call('calendar.get',{scope:'all'});
        check(cal.resources.some(r=>r.key===key && r.revision===1),'ressource');
        const conflicts=()=>call('calendar.conflicts.list');
        const {groups}=await conflicts();
        check(groups.length===1,'concurrence');
        const {token}=await call('calendar.conflicts.get',{id:groups[0].id});
        check((await call('calendar.conflicts.export',{token})).preparedBytes>0,'versions calendrier');
        check((await call('calendar.conflicts.resolve',{token,choice:'current'})).resolved && (await conflicts()).total===0,'résolution');
    }
    {
        const exported=async(op,args,rows)=>{
            const r=await call(op,args);
            check(r.cancelled && !r.saved && r.preparedBytes>0 && (rows===undefined||rows===r.preparedRows),'export '+op);
        };
        await exported('records.export',{revision,format:'xlsx',view:false},60);
        await exported('records.export',{revision,format:'csv',view:true,indices:[0,1,3]},3);
        await exported('history.export',{id:after.id,format:'csv'},60);
        await exported('populations.export',{},0);
        await exported('queries.export');
        await exported('objects.export',{module:'ticket'},60);
        await exported('field.export',{selections:[{id:saved.id,expectedRevision:saved.revision}]});
        const ref=await call('terrain.reference.state');
        await exported('terrain.reference.export',{revision,draftVersion:ref.draftVersion});
        const conflict=(await call('workspace.conflicts')).items[0];
        const versions={id:conflict.itemId,conflictId:conflict.id};
        check((await call('workspace.conflict.compare',versions)).comparison.differencesTotal>=1,'versions');
        await exported('workspace.conflict.export',versions);
    }
    {
        const alert=(await call('alerts.get')).incidents.find(i=>i.active);
        check((await call('alerts.measures')).some(m=>m.key==='active' && m.value===40),'mesures');
        const {id}=alert;
        check((await call('alerts.rows',{id})).rows.length===40,'contributeurs');
        await call('alerts.acknowledge',{id});
        await call('alerts.snooze',{id,minutes:10});
        await call('alerts.resolve',{id,reason:'Essai terminé'});
        check(!(await call('alerts.get')).incidents.find(i=>i.id===id).active,'fermeture');
        await call('workplace.enrichment.update',{priorityKey:ticketKey,limit:2,reset:true,confirmed:true});
        await call('workplace.preferences.save',{dayScope:2,daySearch:'urgent',groupTimelineByDay:true});
        await call('workplace.template.save',{name:'Diagnostic',items:['Contrôler le raccordement']});
        const state=await call('workplace.get');
        check(state.checklistTemplates.Diagnostic.length===1 && state.groupTimelineByDay,'préférences');
        await call('workplace.template.remove',{name:'Diagnostic'});
        await call('workplace.draft.save',{ticketKey,text:'Note initiale.'});
        const drafted=await call('workplace.draft.compose',{ticketKey,template:'Diagnostic et prochaine action',findings:'Erreur reproduite',action:'Vérifier le câble',nextStep:'Valider avec le demandeur',contextRows:[0,2]});
        check(drafted.text.startsWith('Note initiale.') && drafted.text.includes('Erreur reproduite'),'rédaction');
        check((await call('workplace.draft.copy',{ticketKey})).cancelled,'presse-papiers');
    }
    {
        const collect=(name,args)=>call('library.collection.'+name,args);
        const initial=await collect('get');
        check(initial.catalog.inventoryCount===60,'catalogue');
        await collect('settings',{options:initial.state.options,revision:initial.state.revision});
        const catalog=(await collect('scope',{column:'Statut',search:'Résolu'})).catalog;
        check(catalog.fields.find(x=>x.column==='Statut').values[0].count===10,'valeurs');
        const scope={enabled:true,fields:[{column:'Statut',values:['Résolu']}],text:'indisponible',ticketIds:['4','10','11'],fromDate:'',toDate:'',dateRole:'created',similarSubject:''};
        const {previewToken,inventory}=await collect('preview',{scope});
        check(inventory.selected===2 && (await collect('queues',{previewToken})).rows.length>0,'périmètre');
        const {runId,read}=await call('library.capture',{mode:'all',scope,previewToken,confirmedGlobal:false,confirmedNewCycle:true,runId:''});
        check(read===2 && (await collect('status')).state==='completed','relecture');
        check((await collect('events',{runId,offset:0,limit:50})).total>=1,'journal');
        check((await collect('reception')).read===2,'réception');
        check((await collect('resumePreview',{runId})).matches,'contexte');
        check(!(await collect('control',{action:'pause',sessionId:'expired'})).requested,'session périmée');
        const full=await call('library.capture',{mode:'all'});
        check(full.read===60 && (await call('library.tickets.total')).total===null,'inventaire');
        const details=await call('workplace.ticket.open',{revision,rowIndex:3});
        const fiche=await call('library.ticket',{key:details.personal.key});
        const query=question=>call('library.relais.ask',{conversationId:'controle',question,installation:fiche.installation});
        const cited=await query(fiche.title);
        check(cited.simulated && !cited.usedModel && cited.points.length>0 && cited.points.length===cited.sources.length,'réponse avec sources');
        for (const point of cited.points) {
            const source=cited.sources.find(s=>s.key===point.sourceKey);
            const opened=await call('library.ticket',{key:point.sourceKey});
            check(source.verifiedSolution && source.ticket.id===opened.ticket.id &&
              opened.detail.sections.some(s=>s.data.rows.some(row=>row[0]==='Solution' && row[3]===point.quote)),'preuve de solution');
        }
        check((await query('bonjour problème')).mode==='empty','pas de citation sans correspondance');
        const proposed=await query('Retiens que RPV signifie réseau privé');
        check(proposed.mode==='memory' && proposed.memoryCard.meaning==='réseau privé','proposition');
        const token=proposed.memoryCard.token;
        check((await call('relais.memory.dismiss',{token})).dismissed &&
              !(await call('relais.memory.dismiss',{token})).dismissed,'refus unique');
        const diagnostic=await call('app.diagnostic');
        const operations=await call('operations.list');
        check(diagnostic.demo && diagnostic.text.includes('WebView2') && !diagnostic.text.includes('://')
            && diagnostic.operations.length===0 && operations.entries.length===0,'journal de simulation isolé');
        const chat=await call('relais.chat.status');
        check(!chat.canConfigure && chat.active.audience==='technical' && chat.limits.main===4000,'chat isolé');
        check((await call('relais.journal.status')).unavailable,'journal privé fermé');
        const similar=await call('library.resolution',{key:details.personal.key});
        check(similar.matches.some(r=>r.citations.some(c=>c.isSolution)),'solutions');
    }
    {
        const rev=async()=>(await call('session.get')).revision;
        const p=await call('sources.capture',{name:'Secteur nord',revision:await rev()});
        await call('sources.save',{source:{...p,name:'Secteur test',includedInCampaign:true},revision:await rev()});
        const selected=await call('sources.select',{id:p.id,revision:await rev()});
        check(selected.activeSourceId===p.id,'sélection source');
        await call('sources.remove',{id:p.id,revision:await rev()});
    }
    {
        const items=await call('queries.list');
        const preview=await call('queries.import.preview',{builtIn:items.packs[0].name});
        check(preview.identical===items.packs[0].count,'pack métier');
        check((await call('queries.import.commit',{previewId:preview.previewId})).added===0,'doublons');
        const inv=await call('populations.import.preview');
        const saved=await call('populations.import.commit',{previewId:inv.previewId});
        check(saved.saved && saved.count===inv.total,'inventaire daté');
    }
    {
        const exported=await call('configuration.export');
        const reviewed=await call('configuration.preview');
        check(exported.cancelled && exported.preparedBytes>0 && reviewed.token && reviewed.name==='simulation.json','configuration');
    }
    {
        const conversationId='essai-local',installation='demo';
        const prepare=()=>call('relais.ticket.create.prepare',{title:'VPN',description:'Reconnexion demandée',conversationId,installation});
        check((await call('relais.ticket.create.cancel',{token:(await prepare()).token})).cancelled,'annuler');
        const trial=await call('relais.ticket.create.confirm',{token:(await prepare()).token,confirmed:true});
        check(trial.simulated && !trial.created,'demande locale');
        const a=await call('library.relais.action.prepare',{conversationId,installation,question:'Ajoute un suivi au ticket #4 : Reconnexion demandée'});
        const receipt=await call('workplace.actions.confirm',{ticketKey:a.ticketKey,token:a.preview.token,confirmed:true});
        const read=await call('workplace.actions.recheck',{ticketKey:a.ticketKey,receiptId:receipt.id});
        check(read.receipt.after==='Reconnexion demandée' && !read.remoteChecked,'relecture');
    }
    {
        const run=(op,args)=>call('relais.bench.'+op,args);
        const exam=await run('exam',{numero:2,questions:5});
        check(exam.count>0 && exam.count<=5 && exam.questions.every(q=>q.confidentielle && !q.question),'examen confidentiel');
        check((await run('template')).preparedBytes>0,'modèle');
        check((await run('load')).count===15 && (await run('starter')).count===15,'démarrage');
        check((await run('generate')).count>0,'titres des fiches');
        const {runId,total}=await run('start',{caseIndex:0,source:'cache'});
        check(total===1 && (await run('next',{runId})).done,'étape');
        const result=await run('finish',{runId});
        check(result.totals.questions===1 && !JSON.parse(result.report).textesInclus,'rapport du banc');
        check((await run('save')).preparedBytes>0,'bilan');
    }
    {
        const {revision}=await call('session.get');
        const q=(await call('queries.list')).queries.find(x=>x.baseProbe==='active');
        const added=await call('queries.widget.add',{queryId:q.id,grouped:true,personal:false});
        const dash=await call('dashboard.get',{boardId:added.boardId,revision});
        const r={revision,runId:dash.runId};
        const item=dash.widgets.find(w=>w.settings.sourceKey==='query-group:'+q.id);
        check(item.available && item.content.buckets.length>0 && item.rowCount===40,'requête du tableau');
        check((await call('dashboard.catalog',r)).metrics.length>0,'catalogue');
        const selection={...r,selectedWidgetIds:[item.id]};
        const view=await call('reports.preview',selection);
        check(view.widgets[0].id===item.id,'bloc choisi');
        for(const format of ['csv','xlsx','html']){
            const out=await call('reports.export',{...selection,format,selectionToken:view.selectionToken});
            check(out.cancelled && out.preparedRows===item.content.buckets.length && out.preparedBytes>0,'bilan '+format);
        }
    }
    {
        const ref=await call('terrain.reference.state');
        const p=await call('terrain.reference.import',{revision:ref.revision,draftVersion:ref.draftVersion});
        const next=await call('terrain.reference.importPage',{token:p.token,offset:1,limit:2});
        check(next.items.length===2 && next.total===p.total && p.additions===0,'comparaison CSV');
        const merged=await call('terrain.reference.importApply',{token:p.token,confirmed:true});
        check(merged.draftVersion===ref.draftVersion+1 && merged.sites===ref.sites,'brouillon');
    }
    {
        const opened=await call('history.open',{id:after.id});
        const session=await call('session.get');
        check(session.revision===opened.revision && opened.metadata.id===after.id && session.historical,'archive ouverte');
    }
    {
        const {revision}=await call('session.get');
        const t=(op,args={})=>call('terrain.tours.'+op,{...args,revision});
        await t('select',{clear:true});
        await t('select',{rows:[12]});
        const made=await t('create',{name:'Visite de test',technician:'Alex Exemple',date:'2027-01-05',discardDraft:true});
        const saved=await t('save',{draftVersion:made.draftVersion});
        const item=await call('workspace.publishTour',{id:saved.draft.id});
        check(item.kind==='tour' && item.payload.tour.tickets.length===1,'partage local');
    }
    {
        const {revision}=await call('session.get');
        const options=await call('assistant.config.save',{provider:'local', maximumTickets:20});
        const cfg=await call('assistant.config.get');
        check(cfg.maximumTickets===20 && options.provider==='local' && !cfg.externalEnabled,'assistant local');
        const plan=await call('assistant.prepare',{operation:'query',prompt:'tickets actifs par technicien',revision});
        const result=await call('assistant.generate',{preparationId:plan.preparationId,revision});
        const draft=await call('assistant.draft',{draftId:result.draftId,revision});
        check(!draft.saved && draft.query.baseProbe==='active' && draft.query.groupBy==='role:assignee','brouillon de requête');
    }
    trace.exerciseStep = 'ok';
})().catch(error => {
    document.body.dataset.exerciseStep += ' failed ' + String(error.message).slice(0,200);
});
