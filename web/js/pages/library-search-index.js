import { el, button, toolbar, input, select, field, table, dialog, confirm, formatNumber, formatDate, showError } from '../ui.js';

const statuses = [
  ['all', 'Tous, y compris résolus et clos'], ['active', 'Actifs : nouveau, attribué, planifié, en attente'], ['closed', 'Résolus et clos'],
  ['1', 'Nouveau'], ['2', 'Attribué'], ['3', 'Planifié'], ['4', 'En attente'], ['5', 'Résolu'], ['6', 'Clos']
].map(([value, label]) => ({ value, label }));
const count = n => Number.isFinite(n) ? formatNumber(n) : '—';
const labels = { idle: 'Aucun index préparé', running: 'Index partiel en cours', completed: 'Index du périmètre terminé', paused: 'Index en pause', stopped: 'Index arrêté', attention: 'Index partiel à vérifier' };
const allTickets = { status: 'all', text: '', dateFrom: '', dateTo: '', priority: null, technician: '', group: '', entity: '', category: '' };
function indexScope(filter) {
  if (!filter?.status) return 'Périmètre non documenté';
  const filters = Object.entries({ text: 'titre', dateFrom: 'date de début', dateTo: 'date de fin', priority: 'priorité', technician: 'technicien',
    group: 'groupe', entity: 'entité', category: 'catégorie' }).filter(([key]) => filter[key]).map(([, label]) => label);
  if (filter.status === 'all' && !filters.length) return 'Historique complet demandé · tous statuts et toutes dates';
  return ['Périmètre filtré', statuses.find(item => item.value === filter.status)?.label, ...filters].filter(Boolean).join(' · ');
}

export function createTicketSearchIndex(ctx, { compact = false } = {}) {
  const { api, signal, notify, navigate } = ctx;
  let disposed = false, loading = false, pending = false, dirty = false, scheduleDirty = false, initialized = false, model = null, searchText = '';
  let searchRevision = 0;
  const call = (operation, args = {}) => api.call(operation, args, { signal });
  const errors = el('div', { role: 'alert' }), status = el('strong', { text: 'Chargement de l’index…' });
  const metrics = el('p'), detail = el('p', { class: 'help', role: 'status', 'aria-live': 'polite' }), scope = el('p', { class: 'help' });
  const progress = el('progress', { 'aria-label': 'Titres de tickets indexés', hidden: true });
  const controls = {
    status: select(statuses, 'all'), text: input('', { maxLength: 200, placeholder: 'Tous les titres' }),
    dateFrom: input('', { type: 'date' }), dateTo: input('', { type: 'date' }),
    priority: select([{ value: '', label: 'Toutes' }, ...['Très basse', 'Basse', 'Moyenne', 'Haute', 'Très haute', 'Majeure'].map((label, i) => ({ value: String(i + 1), label }))]),
    technician: input('', { maxLength: 200 }), group: input('', { maxLength: 200 }), entity: input('', { maxLength: 200 }), category: input('', { maxLength: 200 })
  };
  const fields = el('form', { class: 'form-grid', onSubmit: event => event.preventDefault() },
    field('Statuts à récupérer', controls.status), field('Le titre contient', controls.text),
    field('Créé à partir du', controls.dateFrom), field('Créé jusqu’au', controls.dateTo), field('Priorité', controls.priority),
    field('Technicien', controls.technician, 'Libellé exact proposé par GLPI.'), field('Groupe attribué', controls.group, 'Libellé exact proposé par GLPI.'),
    field('Entité', controls.entity, 'L’entité doit être accessible dans la session GLPI active.'), field('Catégorie', controls.category, 'Libellé exact proposé par GLPI.'));
  for (const control of Object.values(controls)) control.addEventListener('input', () => { dirty = true; });
  const actions = [];
  function action(label, work, options = {}) {
    const node = button(label, null, { ...options, disabled: true }); actions.push(node);
    node.addEventListener('click', async () => {
      if (pending || node.disabled) return;
      pending = true; errors.replaceChildren(); paint();
      try { await work(); } catch (error) { if (!disposed && error?.name !== 'AbortError') showError(errors, error); }
      finally { pending = false; if (!disposed) { await refresh(); paint(); } }
    });
    return node;
  }
  function readFilter() {
    if (!fields.reportValidity()) throw new Error('Vérifiez les dates et les filtres signalés.');
    return Object.fromEntries(Object.entries(controls).map(([key, control]) => [key, key === 'priority' ? control.value ? Number(control.value) : null : control.value.trim()]));
  }
  async function begin(filter, global) {
    const replace = !!model?.state?.runId;
    if (replace && !await confirm(global ? 'Indexer tous les tickets accessibles ?' : 'Recommencer l’index avec ces filtres ?',
      (global ? 'Tous les statuts et toutes les dates seront inclus, hors corbeille. ' : '') +
      'Le nouvel index remplace le précédent et son point de reprise. Les fiches détaillées restent disponibles.' +
      (model.schedule?.automatic ? ' La programmation suivra le nouveau périmètre.' : ''),
      global ? 'Indexer tous les titres' : 'Indexer avec ces filtres')) return;
    if (disposed) return;
    await call('library.index.start', { filter, replace });
    dirty = global;
    clearSearch();
    notify('Indexation des titres lancée. Gardez l’application ouverte pendant la lecture des pages.');
  }
  const startAll = action('Indexer tous les titres', () => begin(allTickets, true), { primary: true, icon: 'download' });
  const start = action('Indexer les titres', () => begin(readFilter(), false), { icon: 'download' });
  const resume = action('Reprendre l’index', async () => { await call('library.index.resume'); notify('Reprise à la dernière page enregistrée, après vérification dans GLPI.'); }, { icon: 'refresh' });
  const pause = action('Mettre en pause', async () => { await call('library.index.pause'); notify('Index en pause. Les pages terminées sont conservées.'); });
  const embed = action('Préparer BGE', async () => { await call('library.index.embed'); notify('BGE prépare les titres conservés. Une question met cette préparation en pause.'); });
  const automatic = input('', { type: 'checkbox' }), interval = input('120', { type: 'number', min: 5, max: 10080, step: 5 });
  const delay = input('3', { type: 'number', min: 1, max: 60, step: 1 });
  const save = action('Enregistrer le rythme', async () => {
    await call('library.index.settings', { schedule: { automatic: automatic.checked, intervalMinutes: Number(interval.value), delayMilliseconds: Number(delay.value) * 1000 } });
    scheduleDirty = false; notify('Rythme de l’index enregistré.');
  });
  for (const control of [automatic, interval, delay]) control.addEventListener('input', () => { scheduleDirty = true; });
  const schedule = el('details', {}, el('summary', { text: 'Actualisation de l’index et rythme GLPI' }),
    el('div', { class: 'form-grid' }, field('Actualiser automatiquement ce périmètre', automatic), field('Intervalle, en minutes', interval), field('Délai entre lectures GLPI, en secondes', delay)),
    el('p', { class: 'help', text: 'Une seule lecture à la fois, par pages de 1 000 lignes au maximum. Une pause conserve le point de reprise et suspend la programmation jusqu’à votre prochaine reprise.' }), toolbar(save));
  const query = input('', { placeholder: 'Titre, mots, identifiant ou colonne du tableau', maxLength: 2000, 'aria-label': 'Rechercher dans les titres indexés' });
  const results = el('div'), pager = el('div');
  const search = action('Rechercher les titres', async () => { searchText = query.value.trim(); await searchPage(0); }, { icon: 'search' });
  query.addEventListener('keydown', event => { if (event.key === 'Enter') { event.preventDefault(); search.click(); } });
  const searchSection = el('details', { open: ctx.params?.focus === 'search-index' }, el('summary', { text: 'Vérifier et rechercher les titres conservés' }),
    el('p', { class: 'help', text: 'Cette recherche fonctionne sans modèle. La session GLPI est vérifiée avant d’afficher les résultats. Un titre sert à repérer une fiche ; son contenu doit être ouvert pour connaître la réponse.' }),
    toolbar(query, search), results, pager);
  const custom = el('details', {}, el('summary', { text: 'Indexer un périmètre personnalisé' }),
    el('p', { class: 'help', text: 'Les filtres ci-dessous se cumulent. Le bouton « Indexer tous les titres » les ignore. Reprendre conserve le périmètre du passage enregistré.' }),
    fields, toolbar(start));
  const full = el('div', {},
    toolbar(startAll, resume, pause, embed), custom, schedule);
  const element = el('section', { class: 'card library-search-index', 'aria-label': 'Index de recherche du chatbot' },
    el('h2', { text: 'Index de recherche du chatbot' }),
    el('p', { text: 'L’index global parcourt tous les statuts, y compris résolus et clos, hors corbeille, dans les entités actives autorisées. GLPI fournit jusqu’à 1 000 lignes par page. Seuls les titres et les colonnes du tableau sont indexés ici.' }),
    status, metrics, progress, detail, scope, errors,
    compact ? toolbar(button('Configurer l’index des tickets', () => navigate('data', { panel: 'collection', focus: 'search-index' }), { primary: true, icon: 'search' })) : full,
    searchSection);

  function clearSearch() {
    searchRevision++; results.replaceChildren(); pager.replaceChildren(); pager.inert = false;
  }
  async function searchPage(offset) {
    const revision = ++searchRevision, limit = 100;
    pager.inert = true;
    let found;
    try { found = await call('library.index.search', { text: searchText, offset, limit }); }
    catch (error) {
      if (disposed || revision !== searchRevision) return;
      clearSearch();
      throw error;
    } finally { if (!disposed && revision === searchRevision) pager.inert = false; }
    if (disposed || revision !== searchRevision) return;
    if (offset > 0 && offset >= found.total) return searchPage(0);
    const items = found.items || [];
    const previous = found.state?.complete && found.state.runId !== model.state?.runId;
    results.replaceChildren(el('p', { role: 'status', text: `${count(found.total)} résultat(s) dans ${count(found.state?.indexed)} titres · ${indexScope(found.state?.filter)}. ${previous ? 'Dernier index complet, actualisation en cours ou en pause.' : found.state?.complete ? 'Index du périmètre complet.' : 'Index partiel.'}` }),
      table(items, [{ label: 'Ticket', render: row => `#${row.seed.ticket.id}` }, { label: 'Titre', render: row => row.seed.title },
        { label: 'Statut', render: row => row.seed.status }, { label: 'Catégorie', render: row => row.seed.category },
        { label: 'Consulter', render: row => toolbar(button('Colonnes', () => dialog(`Tableau du ticket #${row.seed.ticket.id}`,
            table((row.seed.indexHeaders || []).map((label, i) => ({ label: label || `Colonne ${i + 1}`, value: row.seed.indexValues?.[i] || '' })),
              [{ key: 'label', label: 'Champ' }, { key: 'value', label: 'Valeur observée' }]), [])),
          button('Ouvrir GLPI', async () => { try { await call('library.index.open', { id: row.seed.ticket.id }); } catch (error) { if (!disposed) showError(errors, error); } })) }],
      { emptyText: 'Aucun titre trouvé dans les pages déjà indexées.' }));
    pager.replaceChildren();
    if (found.total <= limit) return;
    const pages = Math.ceil(found.total / limit);
    const page = input(String(1 + Math.floor(offset / limit)), { type: 'number', min: 1, max: pages, step: 1, required: true, 'aria-label': 'Page des résultats' });
    const jump = button('Aller à la page', () => { if (page.reportValidity()) return searchPage((page.valueAsNumber - 1) * limit); });
    page.addEventListener('keydown', event => { if (event.key === 'Enter') { event.preventDefault(); jump.click(); } });
    pager.append(toolbar(button('Précédent', () => searchPage(Math.max(0, offset - limit)), { disabled: offset === 0 }),
      el('span', { text: `${count(offset + 1)}–${count(offset + items.length)} / ${count(found.total)}` }),
      button('Suivant', () => searchPage(offset + limit), { disabled: offset + items.length >= found.total }),
      page, el('span', { text: 'sur ' + count(pages) }), jump));
  }
  function paint() {
    if (disposed || !model) return;
    const state = model.state || {}, activity = model.activity || {}, running = activity.running === true;
    element.hidden = model.available === false;
    status.textContent = running && activity.phase === 'embedding' ? 'Préparation BGE des titres' : running && activity.state === 'paused' ? 'Index en pause pendant la conversation' : labels[state.state] || 'État de l’index à vérifier';
    const pages = state.pageSize > 0 && state.expected > 0 ? Math.ceil(state.expected / state.pageSize) : null;
    const pagination = [count(state.pages) + (pages ? ' / ' + count(pages) : '') + ' pages enregistrées',
      state.pageSize > 0 ? count(state.pageSize) + ' lignes par page GLPI' : '',
      !state.complete && state.nextStart > 0 && state.nextStart < state.expected ? 'prochaine ligne après vérification · ' + count(state.nextStart + 1) : ''];
    metrics.textContent = state.runId ? [indexScope(state.filter), count(state.indexed) + ' / ' + count(state.expected) + ' titres indexés',
      ...pagination, count(state.embedded) + ' titres avec vecteur BGE'].filter(Boolean).join(' · ') : 'Aucun ticket détaillé n’est téléchargé pendant cette indexation.';
    progress.hidden = !state.runId || !state.expected; progress.max = state.expected || 1; progress.value = state.indexed || 0;
    detail.textContent = activity.message || state.message || 'Le filtre initial inclut tous les statuts. Vous choisissez le périmètre avant la première lecture.';
    scope.textContent = state.runId ? [state.installation, 'Mise à jour du ' + formatDate(state.updatedAt),
      state.complete ? 'Toutes les pages du périmètre ont été vérifiées.' : 'Les pages enregistrées restent consultables. La recherche peut utiliser le dernier index complet du même périmètre.',
      model.schedule?.nextAt ? 'Prochain passage le ' + formatDate(model.schedule.nextAt) : ''].filter(Boolean).join(' · ') : '';
    for (const node of actions) node.disabled = pending || model.available === false;
    startAll.disabled ||= running; start.disabled ||= running; resume.disabled ||= running || !state.runId || state.complete;
    pause.disabled ||= !running && (!state.runId || model.schedule?.held === true);
    embed.disabled ||= running || !state.indexed || !model.meaningAvailable || state.embedded >= state.indexed;
    save.disabled ||= running; search.disabled ||= !state.runId;
    for (const control of [...Object.values(controls), automatic, interval, delay]) control.disabled = pending || running;
    start.querySelector('span').textContent = state.runId ? 'Actualiser avec ces filtres' : 'Indexer les titres';
  }
  async function refresh() {
    if (disposed || loading) return; loading = true;
    try {
      const current = await call('library.index.get'); if (disposed) return;
      if (model?.state?.runId !== current.state?.runId || current.available === false) clearSearch();
      model = current;
      if (!initialized || !dirty && !pending) {
        for (const [key, control] of Object.entries(controls)) control.value = String(model.state?.filter?.[key] ?? (key === 'status' ? 'all' : ''));
      }
      if (!initialized || !scheduleDirty && !pending) {
        automatic.checked = model.schedule?.automatic === true; interval.value = String(model.schedule?.intervalMinutes ?? 120); delay.value = String((model.schedule?.delayMilliseconds ?? 3000) / 1000);
      }
      initialized = true;
      paint();
    } catch (error) { if (!disposed && error?.name !== 'AbortError') { status.textContent = 'État de l’index indisponible'; if (!initialized) showError(errors, error); } }
    finally { loading = false; }
  }
  const unsubscribe = api.on('library.index.progress', () => { if (!pending) void refresh(); });
  const timer = setInterval(() => { if (document.visibilityState !== 'hidden' && !pending) void refresh(); }, compact ? 5000 : 2000);
  const dispose = () => { if (disposed) return; disposed = true; clearInterval(timer); unsubscribe?.(); signal?.removeEventListener('abort', dispose); };
  signal?.addEventListener('abort', dispose, { once: true });
  void refresh();
  return { element, dispose };
}
