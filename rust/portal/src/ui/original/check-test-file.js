// A test import must not replace the real user's settings or tickets.
void (async () => {
    const {api} = await import(location.origin + '/js/bridge.js');
    const {token}=await api.call('records.test.import',{prepareOnly:true});
    const trial=await api.call('records.test.import',{token});
    if (!token || !trial.testMode || trial.fileSource || trial.rows!==3) throw Error('import');
    if ((await api.call('records.views',{})).length!==0 ||
        (await api.call('records.columns',{})).columns[1].width!==165) throw Error('columns');
    await api.call('records.saveView',{revision:trial.revision,name:'Essai isolé'});
    const cache=await api.call('cache.state');
    if (cache.available || !cache.simulation || cache.rows || cache.fileName) throw Error('cache');
    const view={businessView:'groups'};
    const saved=await api.call('dashboard.selection.remember',{...view,selection:{focusKeys:['group:C']}});
    const read=()=>api.call('dashboard.selection.get',view);
    if (!saved.saved || (await read()).selection.focusKeys.join('|')!=='group:C') throw Error('test');
    const after=await api.call('records.test.exit',{});
    if (after.loaded || after.testMode || (await read()).selection.focusKeys.join('|')!=='group:B|group:A')
        throw Error('restore');
    document.body.dataset.localTrialTest='ok';
})().catch(err=>{document.body.dataset.localTrialTest=['import','test','restore','cache','columns'].includes(err.message)?err.message:'bridge'});
