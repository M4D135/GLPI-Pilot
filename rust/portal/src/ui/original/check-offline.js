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
    const read=()=>api.call('records.cell',{revision});
    const cell=await read();
    if (cell.header!=='Statut' || cell.role!=='status' || cell.raw!=='Nouveau' || !cell.historical)
        throw Error('cell');
    const selection=await api.call('records.basket',{revision,rows:[2,0,2]});
    if (selection.rows.join(',')!=='0,2') throw Error('basket');
    const cleared=await api.call('cache.clear',{confirmed:true});
    const after=await state();
    if (cleared.available || after.available || !after.cachedSource || (await read()).raw!=='Nouveau' ||
        (await api.call('records.basket',{})).rows.join(',')!=='0,2') throw Error('clear');
    document.body.dataset.localOfflineTest='ok';
})().catch(err=>{document.body.dataset.localOfflineTest=['receipt','restore','cell','basket','clear'].includes(err.message)?err.message:'bridge'});
