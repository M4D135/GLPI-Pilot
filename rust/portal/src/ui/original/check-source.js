// The self-check supplies only an opaque choice for a synthetic, process-owned CSV.
void (async () => {
    const {api} = await import(location.origin + '/js/bridge.js');
    const {token} = await api.call('records.import', {prepareOnly:true});
    if (!token) throw Error('import');
    const source = await api.call('records.import', {token});
    if (!source.fileSource || !source.fileReadComplete || source.complete || source.testMode || source.rows !== 3)
        throw Error('import');
    const grid = await api.call('records.list', {search:'Rappel'});
    if (grid.total !== 1 || grid.rows[0].index !== 2 || grid.rows[0].cells[3] !== '20') throw Error('grid');
    const model = await api.call('dashboard.get',{businessView:'weather'});
    const metric = key => model.snapshot.metrics.find(m=>m.key===key);
    if (!model.fileSource || model.simulation || metric('active').value !== 2 ||
        metric('high').value !== 1 || metric('high').sample !== 1) throw Error('metrics');
    const selection = {runId:model.runId,revision:model.revision,kind:'metric',key:'active'};
    const rows = await api.call('dashboard.rows', selection);
    if (rows.total !== 2 || rows.rows[1].index !== 2 || rows.rows[1].values[3] !== '20') throw Error('rows');
    const revision=source.revision;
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
    const closed = await api.call('records.file.close', {});
    if (closed.loaded || closed.fileSource || closed.revision <= source.revision) throw Error('restore');
    document.body.dataset.localSourceTest = 'ok';
})().catch(err=>{document.body.dataset.localSourceTest=['import','grid','metrics','rows','restore','view','export'].includes(err.message)?err.message:'bridge'});
