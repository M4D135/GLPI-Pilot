// The only source file has been deleted by the host. Exercise the unmodified GUI bridge.
void (async () => {
    const {api} = await import(location.origin + '/js/bridge.js');
    const state = () => api.call('cache.state');
    const saved = await state();
    if (!saved.available || saved.simulation || saved.rows!==3 || saved.columns!==4 ||
        saved.complete || saved.cachedSource || !saved.savedAt || !saved.extractedAt) throw Error('receipt');
    const snapshot = await api.call('cache.restore');
    if (!snapshot.cachedSource || snapshot.fileSource || snapshot.testMode ||
        snapshot.rows!==3 || snapshot.cachedSavedAt!==saved.savedAt ||
        snapshot.date!==saved.extractedAt || snapshot.capabilities.ticketDetails) throw Error('restore');
    const revision=snapshot.revision;
    const mapped=await api.call('mapping.get',{});
    if (mapped.target!=='ArchiveReadOnly' || mapped.settings.valueDictionaries?.status?.Nouveau!=='Ouvert')
        throw Error('mapping');
    const views=await api.call('records.views',{});
    const view=views[0];
    if (views.length!==1 || view.name!=='Rappels privés' || view.columns[1].width!==444) throw Error('view');
    const rows=await api.call('records.list',{revision,transform:view.transform,search:view.search});
    if (rows.total!==1 || rows.rows[0].cells[3]!=='20' || rows.columns[1].width!==444) throw Error('columns');
    await api.call('records.removeView',{id:view.id});
    if ((await api.call('records.views',{})).length) throw Error('remove');
    const read=()=>api.call('records.cell',{revision});
    const cell=await read();
    if (cell.header!=='Statut' || cell.role!=='status' || cell.raw!=='Nouveau' || cell.interpreted!=='Ouvert' || !cell.historical)
        throw Error('cell');
    const selection=await api.call('records.basket',{revision,rows:[2,0,2]});
    if (selection.rows.join(',')!=='0,2') throw Error('basket');
    const cleared=await api.call('cache.clear',{confirmed:true});
    const after=await state();
    if (cleared.available || after.available || !after.cachedSource || (await read()).raw!=='Nouveau' ||
        (await api.call('records.basket',{})).rows.join(',')!=='0,2') throw Error('clear');
    document.body.dataset.localOfflineTest='ok';
})().catch(err=>{document.body.dataset.localOfflineTest=['receipt','restore','cell','basket','clear','view','columns','remove','mapping'].includes(err.message)?err.message:'bridge'});
