// Called once after the native operator confirmation. Never serialize or return
// credentials. Keep the form and all hidden authentication inputs in WebView2.
async (arg, inspect, expected, value, reference, once) => {
  const forms = JSON.parse(inspect(arg)).filter(row => row.kind === expected.kind);
  if (forms.length !== 1 || JSON.stringify(forms[0]) !== JSON.stringify(expected)) return 'changed';
  const one = selector => {
    const matches = document.querySelectorAll(selector);
    return matches.length === 1 ? matches[0] : null;
  };
  const form = one(expected.selector), field = one(expected.fieldSelector), submit = one(expected.submitSelector);
  if (!form || !field || !submit || field.form !== form || submit.form !== form ||
      form.action !== expected.destination || location.href !== arg.url) return 'changed';
  // Build detached payload from the inspected controls. Do not fire a formdata,
  // change or submit listener on a live GLPI form.
  const body = new FormData();
  const text = document.createElement('span');
  text.textContent = value;
  const encoded = expected.editorId ? text.innerHTML.replace(/\n/g, '<br>') : value;
  for (const control of form.elements) {
    if (!control.name || control.matches(':disabled') || ['file','reset','button'].includes(control.type)) continue;
    if (control.type === 'submit' && control !== submit) continue;
    if (['radio','checkbox'].includes(control.type) && !control.checked) continue;
    if (control === field) body.append(control.name, encoded);
    else if (control.multiple && control.tagName === 'SELECT') {
      for (const o of control.selectedOptions) if (!o.disabled) body.append(control.name, o.value);
    } else body.append(control.name, control.value);
  }
  if (body.getAll(expected.fieldName).length !== 1 || body.get(expected.fieldName) !== encoded ||
      body.getAll(expected.submitName).length !== 1 || body.get(expected.submitName) !== expected.submitValue)
    return 'changed';
  const options = {mode:'same-origin', credentials:'same-origin', cache:'no-store', redirect:'manual',
                   signal:AbortSignal.timeout(18000)};
  const headers = once ? {'X-Pilot-Once': once} : {};
  const posted = await fetch(expected.destination, {...options, method:'POST', headers, body});
  if (!(posted.ok || posted.type === 'opaqueredirect')) return 'unknown';
  const page = await fetch(arg.url, options);
  if (!page.ok || page.url !== arg.url || !page.headers.get('content-type')?.includes('text/html')) return 'unknown';
  const reader = page.body.getReader(), decoder = new TextDecoder();
  let html = '', size = 0;
  for (;;) {
    const chunk = await reader.read();
    if (chunk.done) break;
    size += chunk.value.length;
    if (size > 2097152) { await reader.cancel(); return 'unknown'; }
    html += decoder.decode(chunk.value, {stream:true});
  }
  const doc = document.createElement('template');
  doc.innerHTML = html + decoder.decode();
  const root = doc.content;
  const ids = [...root.querySelectorAll('form#itil-form [name="id"],form[name="form"] input[name="id"]')];
  if (!ids.length || ids.some(e => e.value !== arg.id) || root.querySelector('input[type=password]')) return 'unknown';
  if (expected.choices.length) {
    const fields = [...root.querySelectorAll('select[name="'+expected.fieldName+'"]')]
      .filter(e => e.form && [...e.form.elements].some(c => ['id','tickets_id'].includes(c.name) && c.value === arg.id));
    return fields.length === 1 && fields[0].value === value ? 'verified' : 'unknown';
  }
  const type = {task:'TicketTask', solution:'ITILSolution', followup:'ITILFollowup'}[expected.kind];
  const marker = '[Référence GLPI Pilot : '+reference+']';
  const items = [...root.querySelectorAll('.timeline_history .h_content.'+type+', .timeline-item[data-itemtype="'+type+'"]')];
  const matches = items.filter(e => e.textContent.includes(marker));
  const plain = s => s.replace(/\s+/g,' ').trim();
  if (matches.length !== 1) return 'unknown';
  const content = matches[0].querySelector('.rich_text_container,.timeline-item-content,.read-only-content') || matches[0];
  for (const br of content.querySelectorAll('br')) br.replaceWith(' ');
  return plain(content.textContent) === plain(value) ? 'verified' : 'unknown';
}
