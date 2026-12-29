void (async () => {
    const {api} = await import(location.origin + '/js/bridge.js');
    const trace = document.body.dataset;
    const call = (operation,args={}) => {
        trace.exerciseStep = operation;
        return api.call(operation,args);
    };
    const check = (v,reason) => {if (!v) throw new Error(reason)};
    const {revision} = await call('session.get');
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
    check((await q('delete',{id})).deleted,'suppression de la requête');
    trace.exerciseStep = 'ok';
})().catch(error => {
    document.body.dataset.exerciseStep += ' failed ' + String(error.message).slice(0,200);
});
