import { el, card, field, input, select, button, toolbar, table, confirm, formatNumber, formatDate } from '../ui.js';

export async function renderObjectArchive(ctx) {
  const { root, state, signal, api } = ctx;
  const online = !state.session.historical && !state.session.cachedSource;
  let modules = [], archives = [], offset = 0, busy = false, running = null, searchVersion = 0;
  const moduleInput = select([{ value: '', label: 'Tous les modules' }]);
  const query = input('', { type: 'search', maxLength: 300, placeholder: 'Numéro ou texte d’une colonne' });
  const includeFields = input('', { type: 'checkbox' });
  const result = el('div'), saved = el('div'), status = el('div', { role: 'status', 'aria-live': 'polite' });
  const controls = [];
  const call = (operation, args = {}) => api.call(operation, args, { signal: running?.signal || signal });
  function action(label, task, options = {}) {
    const control = button(label, async () => {
      if (busy) return;
      running = new AbortController();
      const abort = () => running?.abort();
      signal?.addEventListener('abort', abort, { once: true });
      busy = true; status.replaceChildren(); paint();
      try { await task(); }
      catch (error) {
        if (!signal?.aborted) status.textContent = running.signal.aborted ? 'Opération interrompue. Les pages et documents enregistrés sont conservés.' : error.message;
      } finally {
        signal?.removeEventListener('abort', abort);
        running = null; busy = false;
        if (!signal?.aborted) paint();
      }
    });
    controls.push([control, options]); return control;
  }
  function paint() {
    moduleInput.disabled = busy; query.disabled = busy; includeFields.disabled = busy;
    for (const [control, options] of controls)
      control.disabled = busy || !!options.online && !online || !!options.module && !moduleInput.value
        || !!options.discovered && !modules.some(m => !moduleInput.value || m.key === moduleInput.value);
    cancel.hidden = !busy;
  }
  const cancel = button('Interrompre', () => running?.abort(), { hidden: true });
  function moduleChoices() {
    const current = moduleInput.value;
    const all = new Map(archives.map(m => [m.module, m.module]));
    for (const m of modules) all.set(m.key, m.label);
    moduleInput.replaceChildren(el('option', { value: '', text: 'Tous les modules' }),
      ...[...all].map(([value, name]) => el('option', { value, text: name })));
    if (all.has(current)) moduleInput.value = current;
  }
  async function catalogue() {
    archives = await call('objects.archives');
    if (signal?.aborted) return;
    moduleChoices();
    saved.replaceChildren(archives.length ? table(archives, [
      { key: 'module', label: 'Module' }, { label: 'Objets conservés', render: a => formatNumber(a.records) + ' / ' + formatNumber(a.expected) },
      { label: 'État', render: a => a.complete ? 'Liste parcourue' : 'À reprendre' }, { label: 'Date', render: a => formatDate(a.observedAt) }
    ]) : el('p', { class: 'help', text: 'Aucun module archivé pour cette installation.' }));
  }
  async function search() {
    const version = ++searchVersion;
    const { rows, more } = await call('objects.search', { module: moduleInput.value, text: query.value.trim(), offset });
    if (signal?.aborted || version !== searchVersion) return;
    result.replaceChildren(rows.length ? table(rows, [
      { key: 'module', label: 'Module' }, { key: 'id', label: 'ID' }, { key: 'title', label: 'Fiche' },
      { label: 'Données', render: item => el('details', {}, el('summary', { text: 'Colonnes archivées' }),
        ...item.headers.map((value, i) => el('p', {}, el('strong', { text: value + ' · ' }), item.cells[i] || '—')),
        ...Object.entries(item.fields || {}).map(([name,value]) => el('p', {}, el('strong', { text: name + ' · ' }), value || '—')),
        item.truncated ? el('p', { class: 'help', text: 'Aperçu limité. L’export JSON Lines contient les champs archivés en entier.' }) : null) },
      { label: 'Actions', render: item => button('Ouvrir dans GLPI', () => call('objects.open', { module: item.module, id: item.id }), { disabled: !online }) }
    ]) : el('p', { text: 'Aucun objet trouvé.' }), toolbar(
      button('Précédent', async () => { if (busy) return; offset = Math.max(0, offset - 50); await search(); }, { disabled: !offset }),
      button('Suivant', async () => { if (busy) return; offset += 50; await search(); }, { disabled: !more })));
  }
  async function collect(restart) {
    if (restart && archives.some(a => a.module === moduleInput.value) && !await confirm('Recommencer ce module ?',
      'Les premières pages reçues remplaceront le relevé précédent de ce module. Pour le conserver à part, utilisez l’export JSON Lines.', 'Recommencer')) return;
    const report = await call('objects.collect', { module: moduleInput.value, restart, fields: includeFields.checked });
    await catalogue(); offset = 0; await search();
    status.replaceChildren(el('p', { text: formatNumber(report.completed) + ' module(s) parcouru(s) ou déjà terminé(s).' }),
      ...report.failures.map(f => el('p', { class: 'notice warning', text: f.module + ' · ' + f.reason })));
  }
  root.append(card('Modules de la session GLPI',
    el('p', { class: 'help', text: 'La collecte reprend les colonnes affichées dans les listes du menu natif, avec les filtres et les droits de la session. Une fiche ouverte dans GLPI donne accès aux onglets et actions du profil.' }),
    field('Module', moduleInput), field('Inclure les champs visibles du formulaire principal de chaque objet', includeFields, 'Cette option ouvre une fiche supplémentaire par objet.'),
    toolbar(action('Lire le menu GLPI', async () => {
      modules = await call('objects.discover'); moduleChoices();
      status.textContent = modules.length ? formatNumber(modules.length) + ' listes accessibles dans le menu détecté.' : 'Aucune liste reconnue. Ouvrez la session GLPI et vérifiez le menu du profil.';
    }, { online: true }), action('Ouvrir le module dans GLPI', () => call('objects.open', { module: moduleInput.value }), { online: true, module: true }),
    action('Archiver ou reprendre', () => collect(false), { online: true, discovered: true }),
    action('Recommencer le module', () => collect(true), { online: true, module: true, discovered: true })), cancel, status),
    card('Archives locales', saved, field('Recherche', query), toolbar(action('Rechercher', async () => { offset = 0; await search(); }),
      action('Exporter les objets archivés', async () => {
        const r = await call('objects.export', { module: moduleInput.value });
        if (!r.cancelled) status.textContent = formatNumber(r.count) + ' objets exportés au format JSON Lines.';
      })), result),
    card('Pièces jointes des tickets', el('p', { class: 'help', text: 'Les liens proviennent des fiches de tickets collectées. Sélectionnez un dossier privé. Un nouveau passage vérifie les copies présentes et reprend les documents manquants de moins de 50 Mio.' }),
      action('Enregistrer les pièces jointes', async () => {
        const r = await call('objects.documents');
        if (r.cancelled) return;
        status.replaceChildren(el('p', { text: formatNumber(r.received) + ' écrites · ' + formatNumber(r.reused) + ' vérifiées · ' + formatNumber(r.failed) + ' à reprendre. Dossier ' + r.folder }),
          ...r.errors.map(text => el('p', { text })));
      }, { online: true })));
  moduleInput.addEventListener('change', () => { searchVersion++; offset = 0; result.replaceChildren(); paint(); });
  query.addEventListener('keydown', event => { if (event.key === 'Enter' && !busy) { offset = 0; void search().catch(e => { status.textContent = e.message; }); } });
  paint(); await catalogue();
  const offProgress = api.on('operation.progress', event => { if (busy && event.message) status.textContent = event.message; });
  return () => { running?.abort(); offProgress(); };
}
