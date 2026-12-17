import { el, confirm, formatDate, formatNumber, isSimulation } from './ui.js';
import { ticketScope } from './ticket-total.js';

const operations = { get: 'library.history.get', pause: 'library.history.pause', resume: 'library.history.resume', package: 'library.history.package' };
function allowed({ session, capabilities }) {
  return ['tech', 'admin'].includes(session.profile?.active) && !session.demo && !isSimulation(session)
    && !session.fileSource && !session.historical && !session.cachedSource && capabilities?.includes(operations.get);
}

// The footer and visible pages share one local read. A progress event never
// supplies the figures directly, since it may belong to a previous GLPI scope.
const listeners = new Set();
let monitor;
function connect({ api, state }) {
  const scope = ticketScope(state);
  let timer, version = 0, dirty = false, disposed = false;
  const live = () => !disposed && scope === ticketScope(state) && allowed(state);
  const channel = { state, scope, model: null, error: '', action: '', request, close };
  const publish = () => { for (const render of listeners) render(channel); };
  function refreshSoon() {
    if (!live() || timer) return;
    if (channel.action) { dirty = true; return; }
    timer = setTimeout(() => { timer = null; void request(); }, 1200);
  }
  async function request(action = 'get', args = {}) {
    if (!live() || !state.capabilities.includes(operations[action])) return;
    if (channel.action && (channel.action !== 'get' || action === 'get')) return;
    const token = ++version;
    clearTimeout(timer); timer = null;
    channel.action = action;
    if (action !== 'get') publish();
    try {
      // A confirmed pause/resume continues even if the user leaves this page.
      const result = await api.call(operations[action], args);
      if (!live() || token !== version) return;
      channel.model = result;
      channel.error = '';
    } catch (error) {
      if (!live() || token !== version) return;
      channel.model = null;
      channel.error = error.message || 'État de la synchronisation indisponible.';
    } finally {
      if (live() && token === version) {
        channel.action = '';
        publish();
        if (dirty) { dirty = false; refreshSoon(); }
      }
    }
  }
  const stop = allowed(state) ? api.on('library.history.progress', refreshSoon) : null;
  function close() { disposed = true; clearTimeout(timer); stop?.(); }
  if (allowed(state)) void request();
  return channel;
}

export function watchTicketHistory(ctx, render) {
  if (ctx.signal?.aborted) return () => {};
  listeners.add(render);
  if (monitor?.state !== ctx.state || monitor.scope !== ticketScope(ctx.state)) {
    monitor?.close();
    monitor = connect(ctx);
    for (const listener of listeners) listener(monitor);
  } else render(monitor);
  const off = () => {
    if (!listeners.delete(render)) return;
    if (!listeners.size) { monitor?.close(); monitor = null; }
  };
  ctx.signal?.addEventListener('abort', off, { once: true });
  return off;
}

const count = n => Number.isSafeInteger(n) && n >= 0 ? formatNumber(n) : '—';
const phases = {
  waiting: 'En attente', index: 'Lecture des titres', delta: 'Recherche des changements',
  embedding: 'Préparation BGE', details: 'Lecture des fiches', paused: 'Pause automatique', retry: 'Nouvel essai prévu',
  current: 'Veille', attention: 'À vérifier', package: 'Autorisation requise'
};

function measured(model) {
  return model?.phase !== 'package' && (Number.isSafeInteger(model?.total) || model?.indexed > 0 || !!model?.lastScanAt);
}

export function historyFigures(model) {
  if (!model?.available) return '';
  const titles = count(model.indexed) + (model.indexed === 1 ? ' titre indexé' : ' titres indexés');
  const details = count(model.details) + (model.details === 1 ? ' fiche à jour' : ' fiches à jour');
  const activity = !model.enabled ? 'en pause' : model.phase !== 'current' ? phases[model.phase] : '';
  return ['Assistant', ...(measured(model) ? [titles, details] : ['couverture à vérifier']), activity].filter(Boolean).join(' · ');
}

export function ticketHistoryPanel(ctx) {
  const status = el('strong', { role: 'status' });
  const button = el('button', { type: 'button', class: 'button' });
  const accept = el('button', { type: 'button', class: 'button', text: 'Utiliser le cache fourni', hidden: true });
  const skip = el('button', { type: 'button', class: 'button', text: 'Partir de GLPI', hidden: true });
  async function decide(useCache) {
    const current = monitor;
    if (current?.model?.phase !== 'package' || ctx.signal.aborted) return;
    const ok = useCache ? await confirm('Utiliser les données privées du MasterPack ?',
      'Ce cache peut contenir des données personnelles issues des tickets, suivis, tâches et solutions. Confirmez que votre compte est autorisé à consulter tout le périmètre fourni. En cas de doute, choisissez « Partir de GLPI ».',
      'Je confirme mon autorisation')
      : await confirm('Partir de GLPI ?', 'L’Assistant ignorera le cache fourni pour ce compte et récupérera les tickets accessibles directement dans GLPI.', 'Partir de GLPI');
    if (ok && !ctx.signal.aborted && current === monitor && current.model?.phase === 'package')
      await current.request('package', { accept: useCache });
  }
  accept.onclick = () => decide(true);
  skip.onclick = () => decide(false);
  const line = el('div', { class: 'ticket-history-line' },
    el('strong', { text: 'Historique de l’Assistant' }), status, button, accept, skip);
  function meter(label) {
    const text = el('span'), progress = el('progress', { 'aria-label': label });
    const element = el('div', { class: 'ticket-history-meter' }, text, progress);
    function show(value, total) {
      text.textContent = label + ' · ' + count(value) + (Number.isSafeInteger(total) ? ' / ' + count(total) : '');
      progress.hidden = !(Number.isSafeInteger(total) && total > 0 && Number.isSafeInteger(value) && value >= 0 && value <= total);
      if (!progress.hidden) { progress.max = total; progress.value = value; }
    }
    return { element, show };
  }
  const titles = meter('Titres indexés'), sheets = meter('Fiches à jour');
  const figures = el('div', { class: 'ticket-history-counts', title: 'Le total utilisé ici provient de la synchronisation. Le compteur du portail peut avoir été relevé à un autre moment.' }, titles.element, sheets.element);
  const message = el('div'), dates = el('div', { class: 'help' });
  const panel = el('section', { class: 'ticket-history', hidden: true, 'aria-label': 'Synchronisation de l’historique GLPI' },
    line, figures, message, dates,
    el('div', { class: 'help', text: 'Tous les statuts autorisés, y compris les tickets résolus et clos, hors corbeille. Les fiches incluent les suivis, tâches et solutions accessibles. Les filtres du tableau restent inchangés.' }));
  watchTicketHistory(ctx, channel => {
    const { model, error, action } = channel;
    const available = !!model?.available;
    panel.hidden = !available && !error && !model?.message;
    const offered = available && model.phase === 'package';
    figures.hidden = !available || !measured(model);
    dates.textContent = '';
    message.textContent = error || model?.message || '';
    const command = error ? 'get' : model?.enabled ? 'pause' : 'resume';
    accept.hidden = skip.hidden = !offered || !ctx.state.capabilities?.includes(operations.package);
    button.hidden = offered || !(available || error) || !ctx.state.capabilities?.includes(operations[command]);
    button.disabled = accept.disabled = skip.disabled = !!action && action !== 'get';
    button.textContent = error ? 'Relire l’état' : model?.enabled ? 'Mettre en pause' : 'Reprendre la synchronisation';
    button.onclick = () => { if (channel === monitor) void channel.request(command); };
    const label = action === 'package' ? 'Enregistrement du choix…' : action === 'pause' ? 'Mise en pause…' : action === 'resume' ? 'Reprise…'
      : !available ? 'État indisponible' : !model.enabled ? 'En pause'
      : phases[model.phase] || (model.running ? 'En cours' : 'Automatique');
    if (status.textContent !== label) status.textContent = label;
    if (!available || offered) return;
    titles.show(model.indexed, model.total);
    sheets.show(model.details, model.total);
    const pending = model.pending > 0 ? count(model.pending) + (model.pending === 1 ? ' fiche en attente' : ' fiches en attente') +
      (model.failed > 0 ? ', dont ' + count(model.failed) + ' à revérifier' : '') : '';
    message.textContent = [pending, model.message].filter(Boolean).join(' · ');
    dates.textContent = [model.lastScanAt ? 'Liste vérifiée le ' + formatDate(model.lastScanAt) : 'Liste à vérifier',
      model.lastCompletedAt ? 'Dernier passage complet le ' + formatDate(model.lastCompletedAt) : '',
      model.enabled && model.nextAt ? 'Prochain passage le ' + formatDate(model.nextAt) : ''].filter(Boolean).join(' · ');
  });
  return panel;
}
