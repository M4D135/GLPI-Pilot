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
    const closed = await api.call('records.file.close', {});
    if (closed.loaded || closed.fileSource || closed.revision <= source.revision) throw Error('restore');
    document.body.dataset.localSourceTest = 'ok';
})().catch(err=>{document.body.dataset.localSourceTest=['import','grid','metrics','rows','restore'].includes(err.message)?err.message:'bridge'});
