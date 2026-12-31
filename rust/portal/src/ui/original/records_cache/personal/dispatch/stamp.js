// Internal controller only. Never return the extracted identity, history or
// actors to the UI. Only their hash and a closed set of refusal codes leave it.
(root, ticket) => {
  const all = selector => [...root.querySelectorAll(selector)];
  const plain = value => String(value ?? '').replace(/\s+/g,' ').trim();
  const ids = all('form#itil-form [name="id"],form[name="form"] input[name="id"]');
  if (!ids.length || ids.some(e => e.value !== ticket.id) ||
      root.querySelector('input[type=password], form#login')) return null;
  const scope = ['active_entity','newprofile'].map(name => {
    const matches = all('select[name="'+name+'"],input[name="'+name+'"]');
    return matches.length === 1 && /^\d+$/.test(matches[0].value) ? matches[0].value : null;
  });
  if (scope.includes(null)) return null;
  const containers = all('.timeline_history,.timeline-container,[data-testid="timeline"]');
  const items = all('.timeline_history .h_content,.timeline-item[data-itemtype]');
  if ((!items.length && !containers.length) || items.length > 2000 ||
      root.querySelector('.timeline_history [aria-busy=true],.timeline-container [aria-busy=true]')) return null;
  const history = items.map(el => [
    el.getAttribute('data-itemtype') || el.className,
    el.getAttribute('data-items-id') || el.getAttribute('data-id') || el.id,
    el.closest('[data-visibility]')?.getAttribute('data-visibility') || '',
    plain(el.textContent)
  ]);
  const actors = all('[data-actor-type],[data-actortype],.ticket-actors,.itil-actors').map(el => [
    el.getAttribute('data-actor-type') || el.getAttribute('data-actortype') || '',
    el.getAttribute('data-actor-id') || '', plain(el.textContent),
    [...el.querySelectorAll('a[href]')].map(a => {
      const url = new URL(a.getAttribute('href'), ticket.url);
      return [url.origin,url.pathname,url.searchParams.get('id')];
    })
  ]);
  const header = [];
  for (const e of all('input[name],select[name],textarea[name]')) {
    if (/^_?(?:users|groups|suppliers)_id(?:_(?:requester|assign|observer))?(?:\[\])?$/.test(e.name))
      actors.push([e.name, e.multiple ? [...e.selectedOptions].map(o=>o.value) : e.value]);
    if (e.form && e.form.matches('#itil-form,form[name="form"]') &&
        ['name','content','status','priority','date_mod','_read_date_mod','entities_id'].includes(e.name))
      header.push([e.name, e.value]);
  }
  if (actors.length > 500 || header.length > 100) return null;
  const result = {scope,history,actors,header};
  return JSON.stringify(result).length <= 1048576 ? result : null;
}
