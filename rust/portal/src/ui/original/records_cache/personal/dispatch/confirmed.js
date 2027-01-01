// Re-read the canonical, same-origin ticket before granting the single
// submission. Detached HTML is never attached to the live page.
async (args, inspect, submit, stamp, digest, value, ref, mark) => {
  const start = stamp(document,args);
  if (!start) return 'unreadable';
  const match = async () => {
    const encoder = new TextEncoder();
    const found = [];
    const current = stamp(document,args);
    if (!current) return null;
    const context = JSON.stringify(current);
    const summary = new Uint8Array(await crypto.subtle.digest('SHA-256',encoder.encode(context)));
    for (const form of JSON.parse(inspect(args))) {
      const bytes = encoder.encode(JSON.stringify([form,Array.from(summary)]));
      const hash = new Uint8Array(await crypto.subtle.digest('SHA-256', bytes));
      if (Array.from(hash, n => n.toString(16).padStart(2, '0')).join('') === digest) found.push(form);
    }
    return found.length === 1 ? found[0] : null;
  };
  const expected = await match();
  if (!expected || location.href !== args.url || window !== window.top) return 'changed';
  // The read-only check has no submission callback, value or receipt reference.
  const inspecting = submit === null;
  if (inspecting && !['followup','task'].includes(expected.kind)) return 'target';
  const marker = '[Référence GLPI Pilot : '+ref+']';
  if (!inspecting && !expected.choices.length && document.body.textContent.includes(marker)) return 'history';
  try {
    const response = await fetch(args.url, {cache:'no-store', credentials:'same-origin', mode:'same-origin',
      signal:AbortSignal.timeout(9000), redirect:'error'});
    if (response.status !== 200 || response.url !== args.url ||
        !response.headers.get('content-type')?.toLowerCase().includes('text/html')) return 'unreadable';
    const reader = response.body.getReader(), decoder = new TextDecoder('utf-8',{fatal:true});
    let html = '', size = 0;
    for (;;) {
      const {done, value: chunk} = await reader.read();
      if (done) break;
      if ((size += chunk.byteLength) > 2097152) { await reader.cancel(); return 'unreadable'; }
      html += decoder.decode(chunk, {stream:true});
    }
    const template = document.createElement('template');
    template.innerHTML = html + decoder.decode();
    const root = template.content;
    const latest = stamp(root,args);
    if (!latest || root.querySelector('base[href]')) return 'unreadable';
    const equal = (a,b) => JSON.stringify(a) === JSON.stringify(b);
    if (!equal(start.scope,latest.scope)) return 'scope';
    if (!equal(start.history,latest.history) || (!inspecting && root.textContent.includes(marker))) return 'history';
    if (!equal(start.actors,latest.actors)) return 'actors';
    if (!equal(start.header,latest.header)) return 'target';
    const fresh = [...root.querySelectorAll('form')].filter(f =>
      f.method === 'post' && new URL(f.getAttribute('action'), args.url).href === expected.destination &&
      [...f.elements].some(e => ['id','tickets_id','items_id'].includes(e.name) && e.value === args.id) &&
      [...f.elements].some(e => e.name === expected.fieldName));
    if (fresh.length !== 1) return 'target';
    const enabled = [...fresh[0].elements].filter(e => e.name && !e.matches(':disabled'));
    const button = enabled.filter(e => e.type === 'submit' && e.name === expected.submitName && e.value === expected.submitValue);
    if (button.length !== 1 || button[0].getAttribute('aria-disabled') === 'true' ||
        button[0].hasAttribute('formaction') || button[0].hasAttribute('formmethod')) return 'target';
    const fields = enabled.filter(e => !['submit','button','reset','file'].includes(e.type) &&
      !/^(?:_glpi_csrf_token|csrf(?:_token)?|_token|token)$/i.test(e.name));
    const input = fields.filter(e => e.name === expected.fieldName);
    if (input.length !== 1 || input[0].readOnly || input[0].getAttribute('aria-disabled') === 'true') return 'target';
    const privacy = fields.filter(e=>e.name==='is_private');
    const sent = privacy.filter(e=>!['checkbox','radio'].includes(e.type) || e.checked).map(e=>e.value).at(-1);
    const audience = !privacy.length ? '' : sent==='1' ? 'private' : sent===undefined || sent==='0' ? 'public' : '';
    if (audience!==expected.visibility ||
        (['task','followup'].includes(expected.kind)&&!audience)) return 'visibility';
    if (expected.choices.length) {
      const selected = [...input[0].options].filter(o=>o.value===value && !o.disabled && !o.hidden && !o.closest('optgroup[disabled]'));
      if (selected.length!==1 || selected[0].textContent.replace(/\s+/g,' ').trim()!==
          expected.choices.find(o=>o.value===value)?.label) return 'target';
    }
    const structure = fields.map(e => [e.name,e.tagName,e.type,!!e.multiple,['itemtype','type'].includes(e.name)?e.value:'']).sort();
    const snapshot = fields.map(e => [e.name, ['checkbox','radio'].includes(e.type) ?
      (e.checked ? e.value : '(non coché)') : e.multiple ? JSON.stringify([...e.selectedOptions].map(o=>o.value)) : e.value]);
    if (!equal(structure, JSON.parse(expected.structure).fields) ||
        JSON.stringify(snapshot) !== expected.snapshot) return 'target';
    if (!(await match()) || !equal(start,stamp(document,args))) return 'changed';
  } catch { return 'unreadable'; }
  // No catch that could convert an interrupted POST into a pre-flight refusal.
  if (inspecting) return 'ready';
  return submit(args, inspect, expected, value, ref, mark);
}
