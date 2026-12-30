// Called only by the standalone package's GUI self-check, with fictitious tickets.
void (async () => {
    const {api} = await import(location.origin + '/js/bridge.js');
    const {openWeatherSelectionEditor} = await import(location.origin + '/js/pages/weather-selection-editor.js');
    const ctx = {api, signal: new AbortController().signal, notify() {}};
    const read = () => api.call('dashboard.get', {businessView:'weather'});
    let model = await read();
    const id = model.widgets.find(w => w.settings.sourceKey === 'active' && w.weatherSelection?.canEdit)?.id;
    const widget = () => model.widgets.find(w => w.id === id);
    if (!id || widget().weatherSelection.configured) throw Error('fixture');
    const original = widget().content.volumeWeather.state;
    const show = () => new Promise((resolve,reject) => {
        const modal = openWeatherSelectionEditor(ctx,{model,widget:widget(),trigger:document.activeElement,
            reload:async () => { try { model=await read(); resolve(); } catch(e) { reject(e); } }});
        const form=modal.element;
        if(!widget().weatherSelection.configured) {
            const unit = form.querySelector('select');
            unit.value = 'percent';
            unit.dispatchEvent(new Event('change'));
            const [warning,critical]=form.querySelectorAll('input[type=number]');
            warning.value='100'; critical.value='100';
            [...form.querySelectorAll('button')].find(b=>b.textContent.trim()==='Enregistrer les seuils').click();
        } else {
            form.querySelector('[data-weather-selection-remove]').click();
        }
    });
    const first=model.revision;
    await show();
    const entry=widget();
    if(!entry.weatherSelection.configured || entry.content.volumeWeather.state!=='sun'
       || entry.weatherSelection.evaluation.evaluatedValue!==100 || model.revision!==first+1) throw Error('save');
    await show();
    if(widget().weatherSelection.configured || widget().content.volumeWeather.state!==original || model.revision!==first+2) throw Error('remove');
    document.body.dataset.thresholdTest='ok';
})().catch(()=>{document.body.dataset.thresholdTest='error'});
