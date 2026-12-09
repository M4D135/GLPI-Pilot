import { el, button, toolbar, input, select, field, table, dialog, confirm, formatNumber, formatDate, showError } from '../ui.js';

const statuses = [
  ['all', 'Tous, y compris résolus et clos'], ['active', 'Actifs : nouveau, attribué, planifié, en attente'], ['closed', 'Résolus et clos'],
  ['1', 'Nouveau'], ['2', 'Attribué'], ['3', 'Planifié'], ['4', 'En attente'], ['5', 'Résolu'], ['6', 'Clos']
].map(([value, label]) => ({ value, label }));
const count = n => Number.isFinite(n) ? formatNumber(n) : '—';
const labels = { idle: 'Aucun index préparé', running: 'Index partiel en cours', completed: 'Tableau entièrement indexé', paused: 'Index en pause', stopped: 'Index arrêté', attention: 'Index partiel à vérifier' };

export function createTicketSearchIndex(ctx, { compact = false } = {}) {
  const { api, signal, notify, navigate } = ctx;
  let disposed = false, loading = false, pending = false, dirty = false, initialized = false, model = null, offset = 0, searchText = '';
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
    const node = button(label, null, options); actions.push(node);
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
  const start = action('Indexer les titres', async () => {
    const filter = readFilter(); const replace = !!model?.state?.runId;
    if (replace && !await confirm('Recommencer l’index avec ces filtres ?', 'Un nouveau passage reprendra le tableau depuis le début. Le point de reprise du passage partiel sera remplacé. Les fiches détaillées déjà conservées restent disponibles.', 'Indexer avec ces filtres')) return;
    await call('library.index.start', { filter, replace }); dirty = false;
    notify('Indexation des titres lancée. L’application doit rester ouverte ; vous pouvez continuer à utiliser le chatbot.');
  }, { primary: true, icon: 'download' });
  const resume = action('Reprendre l’index', async () => { await call('library.index.resume'); notify('Reprise à la dernière page enregistrée, après vérification dans GLPI.'); }, { icon: 'refresh' });
  const pause = action('Mettre en pause', async () => { await call('library.index.pause'); notify('Index en pause. Les pages terminées sont conservées.'); });
  const embed = action('Préparer BGE', async () => { await call('library.index.embed'); notify('BGE prépare les titres conservés. Une question met cette préparation en pause.'); });
  const automatic = input('', { type: 'checkbox' }), interval = input('120', { type: 'number', min: 5, max: 10080, step: 5 });
  const delay = input('3', { type: 'number', min: 1, max: 60, step: 1 });
  const save = action('Enregistrer le rythme', async () => {
    await call('library.index.settings', { schedule: { automatic: automatic.checked, intervalMinutes: Number(interval.value), delayMilliseconds: Number(delay.value) * 1000 } });
    dirty = false; notify('Rythme de l’index enregistré.');
  });
  for (const control of [automatic, interval, delay]) control.addEventListener('input', () => { dirty = true; });
  const schedule = el('details', {}, el('summary', { text: 'Actualisation de l’index et rythme GLPI' }),
    el('div', { class: 'form-grid' }, field('Actualiser automatiquement ce périmètre', automatic), field('Intervalle, en minutes', interval), field('Délai entre lectures GLPI, en secondes', delay)),
    el('p', { class: 'help', text: 'Une seule lecture à la fois, par pages de 1 000 lignes au maximum. Une pause conserve le point de reprise et suspend la programmation jusqu’à votre prochaine reprise.' }), toolbar(save));
  const query = input('', { placeholder: 'Titre, mots, identifiant ou colonne du tableau', maxLength: 2000, 'aria-label': 'Rechercher dans les titres indexés' });
  const results = el('div'), pager = el('div');
  const search = action('Rechercher les titres', async () => { searchText = query.value.trim(); offset = 0; await searchPage(); }, { icon: 'search' });
  query.addEventListener('keydown', event => { if (event.key === 'Enter') { event.preventDefault(); search.click(); } });
  const searchSection = el('details', {}, el('summary', { text: 'Vérifier et rechercher les titres conservés' }),
    el('p', { class: 'help', text: 'Cette recherche fonctionne sans modèle. La session GLPI est vérifiée avant d’afficher les résultats. Un titre sert à repérer une fiche ; son contenu doit être ouvert pour connaître la réponse.' }),
    toolbar(query, search), results, pager);
  const full = el('div', {},
    el('p', { class: 'help', text: 'Tous les filtres ci-dessous se cumulent. Ils sont appliqués et vérifiés dans GLPI. Les champs laissés vides n’ajoutent aucun filtre. La corbeille est exclue ; les droits et entités de la session restent en vigueur.' }),
    fields, toolbar(start, resume, pause, embed), schedule, searchSection);
  const element = el('section', { class: 'card library-search-index', 'aria-label': 'Index de recherche du chatbot' },
    el('h2', { text: 'Index de recherche du chatbot' }),
    el('p', { text: 'Récupérez les titres et les colonnes de tous les tickets utiles, y compris les anciens tickets clos. Le chatbot s’appuie sur cet index pour trouver les bonnes fiches, puis consulte leurs détails à la demande.' }),
    status, metrics, progress, detail, scope, errors,
    compact ? toolbar(button('Configurer l’index des tickets', () => navigate('data', { panel: 'collection', focus: 'search-index' }), { primary: true, icon: 'search' })) : full);

  async function searchPage() {
    const found = await call('library.index.search', { text: searchText, offset, limit: 30 });
    if (disposed) return;
    const items = found.items || [];
    results.replaceChildren(el('p', { text: `${count(found.total)} résultat(s) dans ${count(found.state?.indexed)} titres ${found.state?.complete ? 'du filtre complet' : 'd’un index encore partiel'}.` }),
      table(items, [{ label: 'Ticket', render: row => `#${row.seed.ticket.id}` }, { label: 'Titre', render: row => row.seed.title },
        { label: 'Statut', render: row => row.seed.status }, { label: 'Catégorie', render: row => row.seed.category },
        { label: 'Consulter', render: row => toolbar(button('Colonnes', () => dialog(`Tableau du ticket #${row.seed.ticket.id}`,
            table((row.seed.indexHeaders || []).map((label, i) => ({ label: label || `Colonne ${i + 1}`, value: row.seed.indexValues?.[i] || '' })),
              [{ key: 'label', label: 'Champ' }, { key: 'value', label: 'Valeur observée' }]), [])),
          button('Ouvrir GLPI', async () => { try { await call('library.index.open', { id: row.seed.ticket.id }); } catch (error) { if (!disposed) showError(errors, error); } })) }],
      { emptyText: 'Aucun titre trouvé dans les pages déjà indexées.' }));
    pager.replaceChildren(button('Précédent', async () => { offset = Math.max(0, offset - 30); try { await searchPage(); } catch (error) { showError(errors, error); } }, { disabled: offset === 0 }),
      el('span', { text: ` ${count(Math.min(offset + 1, found.total))}–${count(offset + items.length)} / ${count(found.total)} ` }),
      button('Suivant', async () => { offset += 30; try { await searchPage(); } catch (error) { showError(errors, error); } }, { disabled: offset + items.length >= found.total }));
  }
  function paint() {
    if (disposed || !model) return;
    const state = model.state || {}, activity = model.activity || {}, running = activity.running === true;
    element.hidden = model.available === false;
    status.textContent = running && activity.phase === 'embedding' ? 'Préparation BGE des titres' : running && activity.state === 'paused' ? 'Index en pause pendant la conversation' : labels[state.state] || 'État de l’index à vérifier';
    metrics.textContent = state.runId ? `${count(state.indexed)} / ${count(state.expected)} titres · ${count(state.pages)} pages enregistrées · ${count(state.embedded)} titres prêts pour BGE` : 'Aucun ticket détaillé n’est téléchargé pendant cette indexation.';
    progress.hidden = !running || !state.expected; progress.max = state.expected || 1; progress.value = state.indexed || 0;
    detail.textContent = activity.message || state.message || 'Le filtre initial inclut tous les statuts. Vous choisissez le périmètre avant la première lecture.';
    scope.textContent = state.runId ? `Installation : ${state.installation}. Dernière page enregistrée : ${formatDate(state.updatedAt)}. ${state.complete ? 'Toutes les pages du filtre ont été parcourues et leurs limites vérifiées.' : 'La recherche ne couvre pour le moment que les pages conservées.'} Détails des fiches : à consulter au cas par cas.${model.schedule?.nextAt ? ` Prochain passage : ${formatDate(model.schedule.nextAt)}.` : ''}` : '';
    for (const node of actions) node.disabled = pending || model.available === false;
    start.disabled ||= running; resume.disabled ||= running || !state.runId || state.complete;
    pause.disabled ||= !running && (!state.runId || model.schedule?.held === true);
    embed.disabled ||= running || !state.indexed || !model.meaningAvailable || state.embedded >= state.indexed;
    save.disabled ||= running; search.disabled ||= !state.indexed;
    for (const control of [...Object.values(controls), automatic, interval, delay]) control.disabled = pending || running;
    start.querySelector('span').textContent = state.runId ? 'Actualiser avec ces filtres' : 'Indexer les titres';
  }
  async function refresh() {
    if (disposed || loading) return; loading = true;
    try {
      model = await call('library.index.get'); if (disposed) return;
      if (!initialized || !dirty && !pending) {
        for (const [key, control] of Object.entries(controls)) control.value = String(model.state?.filter?.[key] ?? (key === 'status' ? 'all' : ''));
        automatic.checked = model.schedule?.automatic === true; interval.value = String(model.schedule?.intervalMinutes ?? 120); delay.value = String((model.schedule?.delayMilliseconds ?? 3000) / 1000);
        initialized = true;
      }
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
