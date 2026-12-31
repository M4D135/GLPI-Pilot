// Called only in the already-open ticket WebView. The fixed native inspector
// stays in this realm. Its raw snapshot must never cross the browser boundary.
(arg, read) => {
  const valid = () => {
    if (location.href !== arg.url || window !== window.top ||
        document.querySelector('input[type="password"],form#login')) return false;
    const ids = [...document.querySelectorAll('form#itil-form [name="id"],form[name="form"] input[name="id"]')];
    return ids.length > 0 && ids.every(input => input.value === arg.id);
  };
  if (!valid()) return null;

  const entries = JSON.parse(read(arg));
  if (!Array.isArray(entries)) return null;
  const forms = [];
  for (const raw of entries.slice(0, 100)) {
    const {selector, kind, actionPath, destination, fieldName, submitName, submitValue, structure} = raw;
    const fields = JSON.parse(raw.snapshot);
    if (!Array.isArray(fields) || fields.length > 500) return null;
    // Do not return an existing draft, a ticket description or any hidden
    // context outside the explicit GLPI action fields.
    const safe = new Set(['id', 'items_id', 'tickets_id', 'itemtype', 'type', 'is_private',
      'status', 'priority', 'users_id', 'groups_id', '_users_id_assign', '_groups_id_assign']);
    const sensitive = fields.some(([name]) => name !== fieldName && !safe.has(name));
    const otherFields = sensitive ? 'Autres champs non reproduits.' : raw.otherFields;
    const current = fieldName === 'content' && raw.current !== '' ? 'Texte déjà présent.' : raw.current;
    const choices = raw.choices.map(({value, label}) => ({value, label}));
    forms.push({selector, kind, actionPath, destination, fieldName, submitName, submitValue,
      structure, current, otherFields, choices});
  }
  return valid() ? forms : null;
}
