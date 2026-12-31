// Compare the native snapshot without disclosing any form values. This
// controller is separately restricted by the Windows resource interceptor.
async (args, inspect, submit, digest, value, ref, mark) => {
  const match = async () => {
    const encoder = new TextEncoder();
    const found = [];
    for (const form of JSON.parse(inspect(args))) {
      const bytes = encoder.encode(JSON.stringify(form));
      const hash = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
      if (Array.from(hash, n => n.toString(16).padStart(2, '0')).join('') === digest) found.push(form);
    }
    return found.length === 1 ? found[0] : null;
  };
  const expected = await match();
  if (!expected || location.href !== args.url || window !== window.top) return 'changed';
  if (!expected.choices.length && document.body.textContent.includes('[Référence GLPI Pilot : '+ref+']')) return 'changed';
  if (expected.actionPath.endsWith('/ticket.form.php')) {
    // Refuse to overwrite an edit made elsewhere since the page was opened.
    const response = await fetch(args.url, {cache:'no-store', credentials:'same-origin', mode:'same-origin',
      signal:AbortSignal.timeout(9000), redirect:'error'});
    if (response.status !== 200 || response.url !== args.url ||
        !response.headers.get('content-type')?.includes('text/html')) return 'changed';
    const reader = response.body.getReader(), decoder = new TextDecoder();
    let html = '', size = 0;
    for (;;) {
      const {done, value: chunk} = await reader.read();
      if (done) break;
      if ((size += chunk.byteLength) > 2097152) { await reader.cancel(); return 'changed'; }
      html += decoder.decode(chunk, {stream:true});
    }
    const template = document.createElement('template');
    template.innerHTML = html + decoder.decode();
    const root = template.content;
    if (root.querySelector('input[type=password],form#login')) return 'changed';
    const fresh = [...root.querySelectorAll('form')].filter(f =>
      f.method === 'post' && new URL(f.getAttribute('action'), args.url).href === expected.destination &&
      [...f.elements].some(e => e.name === 'id' && e.value === args.id) &&
      [...f.elements].some(e => e.name === expected.fieldName));
    if (fresh.length !== 1) return 'changed';
    const enabled = [...fresh[0].elements].filter(e => e.name && !e.matches(':disabled'));
    const button = enabled.filter(e => e.type === 'submit' && e.name === expected.submitName && e.value === expected.submitValue);
    if (button.length !== 1) return 'changed';
    const fields = enabled.filter(e => !['submit','button','reset','file'].includes(e.type) &&
      !/^(?:_glpi_csrf_token|csrf(?:_token)?|_token|token)$/i.test(e.name));
    const structure = fields.map(e => [e.name,e.tagName,e.type,!!e.multiple,['itemtype','type'].includes(e.name)?e.value:'']).sort();
    const snapshot = fields.map(e => [e.name, ['checkbox','radio'].includes(e.type) ?
      (e.checked ? e.value : '(non coché)') : e.multiple ? JSON.stringify([...e.selectedOptions].map(o=>o.value)) : e.value]);
    if (JSON.stringify(structure) !== JSON.stringify(JSON.parse(expected.structure).fields) ||
        JSON.stringify(snapshot) !== expected.snapshot) return 'changed';
  }
  if (!(await match())) return 'changed';
  return submit(args, inspect, expected, value, ref, mark);
}
