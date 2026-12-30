// Profile in the temporary Windows check directory only.
void (async () => {
    const {api} = await import(location.origin + '/js/bridge.js');
    const view = {businessView:'groups'};
    const read = () => api.call('dashboard.selection.get',view);
    const save = focusKeys => api.call('dashboard.selection.remember',{...view,selection:{focusKeys}});
    const before = (await api.call('session.get')).revision;
    const first = await save(['group:B','group:A','group:B']);
    if (!first.saved || first.revision!==before) throw Error('save');
    const second = await save(['group:A','group:B']);
    if (second.saved || second.revision!==first.revision ||
        (await read()).selection.focusKeys.join('|')!=='group:B|group:A') throw Error('order');
    document.body.dataset.localSelectionTest='saved';
})().catch(err=>{document.body.dataset.localSelectionTest=['save','order'].includes(err.message)?err.message:'bridge'});
