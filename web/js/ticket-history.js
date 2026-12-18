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
  let timer, refresh, version = 0, dirty = false, disposed = false;
  const observe = historyObserver();
  const live = () => !disposed && scope === ticketScope(state) && allowed(state);
  const channel = { state, scope, model: null, rates: {}, error: '', action: '', request, close };
  const publish = () => { for (const render of listeners) render(channel); };
  function refreshSoon() {
    if (!live() || timer || document.hidden) return;
    if (channel.action) { dirty = true; return; }
    timer = setTimeout(() => { timer = null; void request(); }, 1200);
  }
  async function request(action = 'get', args = {}) {
    if (!live() || !state.capabilities.includes(operations[action])) return;
    if (channel.action && (channel.action !== 'get' || action === 'get')) return;
    const token = ++version;
    clearTimeout(refresh);
    clearTimeout(timer); timer = null;
    channel.action = action;
    if (action !== 'get') { channel.rates = observe(channel.model, true); publish(); }
    try {
      // A confirmed pause/resume continues even if the user leaves this page.
      const result = await api.call(operations[action], args);
      if (!live() || token !== version) return;
      channel.model = result;
      channel.rates = observe(result, document.hidden);
      channel.error = '';
    } catch (error) {
      if (!live() || token !== version) return;
      channel.model = null;
      channel.rates = observe(null);
      channel.error = error.message || 'État de la synchronisation indisponible.';
    } finally {
      if (live() && token === version) {
        channel.action = '';
        publish();
        if (dirty) { dirty = false; refreshSoon(); }
        // Long native batches can be silent. Refresh only the local receipt,
        // never the portal, to discard a stale estimate and notice a pause.
        else if (channel.model?.running && channel.model.enabled && !document.hidden)
          refresh = setTimeout(() => { if (!timer) void request(); }, 20000);
      }
    }
  }
  const stop = allowed(state) ? api.on('library.history.progress', refreshSoon) : null;
  function visibility() {
    if (!live()) return;
    clearTimeout(refresh);
    channel.rates = observe(channel.model, true);
    publish();
    if (!document.hidden) refreshSoon();
  }
  if (allowed(state)) document.addEventListener('visibilitychange', visibility);
  function close() {
    disposed = true; clearTimeout(timer); clearTimeout(refresh); stop?.();
    document.removeEventListener('visibilitychange', visibility);
  }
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
  const titles = count(model.indexed) + (model.indexed === 1 ? ' titre enregistré' : ' titres enregistrés');
  const details = count(model.details) + (model.details === 1 ? ' fiche à jour' : ' fiches à jour');
  const activity = !model.enabled ? 'en pause' : model.suspended ? 'pause temporaire' : model.phase !== 'current' ? phases[model.phase] : '';
  return ['Assistant', ...(measured(model) ? [titles, details] : ['couverture à vérifier']), activity].filter(Boolean).join(' · ');
}

const measuredCount = n => Number.isSafeInteger(n) && n >= 0;
// Keep only counters and times for the lifetime of the shared live monitor.
// Every marker represents a committed increase, never a request or polling tick.
function activitySamples(maxSilence) {
  const points = [];
  let previous, lastChange;
  return (value, target, active, now, wall) => {
    if (!measuredCount(value) || value < previous) { points.length = 0; lastChange = null; }
    const increased = measuredCount(previous) && value > previous;
    previous = value;
    if (increased) lastChange = wall;
    const last = points.at(-1);
    if (!active || !measuredCount(value) || last && now - last.at > maxSilence) points.length = 0;
    if (!active || !measuredCount(value)) return { lastChange };
    if (!points.length || increased) points.push({ value, target, at: now });
    if (points.length > 32) points.shift();
    const start = points[0], end = points.at(-1);
    if (points.length < 5 || end.at - start.at < 30000) return { lastChange };
    const seconds = (end.at - start.at) / 1000;
    const cadence = seconds / (points.length - 1);
    if ((now - end.at) / 1000 > Math.max(30, 2.5 * cadence)) {
      points.length = 0;
      return { lastChange };
    }
    const rate = (end.value - start.value) / seconds;
    const middle = points[Math.floor(points.length / 2)];
    const early = (middle.value - start.value) * 1000 / (middle.at - start.at);
    const recent = (end.value - middle.value) * 1000 / (end.at - middle.at);
    const stable = Math.max(early, recent) <= 1.6 * Math.min(early, recent)
      && points.every((point, i) => !i || (point.at - points[i - 1].at) / 1000 <= 2.5 * cadence);
    const estimate = stable && target > value && points.every(point => point.target === target)
      ? (target - value) / Math.min(recent, rate) : null;
    return { lastChange, rate, estimate };
  };
}

function historyObserver() {
  const titles = activitySamples(300000), details = activitySamples(600000);
  const titleBge = activitySamples(120000), passages = activitySamples(120000);
  let previous, previousWall;
  return (model, reset = false) => {
    const now = performance.now(), wall = Date.now();
    // A laptop can sleep with no visibility event. A delayed or discontinuous
    // clock invalidates the sample window, even if the counters moved forward.
    const gap = previous != null && (now - previous > 60000 || Math.abs((wall - previousWall) - (now - previous)) > 5000);
    previous = now; previousWall = wall;
    const known = model?.available && measured(model);
    const m = known ? model : {}, bge = m.contentBge || {};
    const active = !reset && !gap && m.enabled && m.running && !m.suspended;
    const collecting = active && m.phase === 'details';
    const embedding = active && bge.state === 'running' && ['index', 'delta', 'details', 'embedding'].includes(m.phase);
    const stableList = !!m.lastScanAt && m.indexed > 0 && m.indexed === m.total;
    const knownQueue = stableList && m.failed === 0 && m.pending === m.indexed - m.details;
    const prepared = knownQueue && m.pending === 0 && m.phase === 'embedding' &&
      bge.queued === 0 && bge.skipped === 0 && bge.tickets === m.details;
    return {
      titles: titles(m.indexed, null, active && m.phase === 'index', now, wall),
      details: details(m.details, knownQueue ? m.indexed : null, collecting && m.pending > 0, now, wall),
      titleBge: titleBge(m.embedded, stableList && m.phase === 'embedding' ? m.indexed : null, embedding && m.embedded < m.indexed, now, wall),
      passages: passages(bge.readyPassages, prepared ? bge.passages : null, embedding && (bge.readyPassages < bge.passages || bge.queued > 0), now, wall)
    };
  };
}

function duration(seconds) {
  if (seconds < 60) return 'moins d’une minute';
  if (seconds < 3600) return Math.ceil(seconds / 60) + ' min';
  if (seconds <= 86400) return formatNumber(Math.ceil(seconds / 1800) / 2) + ' h';
  return count(Math.ceil(seconds / 86400)) + ' jours';
}

function paceText(sample, unit) {
  if (!sample) return '';
  const parts = [];
  if (sample.rate > 0) {
    const minute = sample.rate * 60;
    const speed = minute >= 1 ? formatNumber(minute, { maximumFractionDigits: minute >= 10 ? 0 : 1 }) + ' ' + unit + '/min'
      : formatNumber(Math.round(minute * 60)) + ' ' + unit + '/h';
    parts.push(speed);
    if (sample.estimate > 0) parts.push('Temps restant estimé à ' + duration(sample.estimate));
  }
  if (sample.lastChange) {
    const changed = new Date(sample.lastChange);
    parts.push('Dernier progrès observé ' + (changed.toDateString() === new Date().toDateString()
      ? 'à ' + changed.toLocaleTimeString('fr-FR') : 'le ' + formatDate(sample.lastChange)));
  }
  return parts.join(' · ');
}

// The collector commits pages independently of the BGE worker. Their snapshots
// can be a batch apart, especially right after edits invalidate old passages.
const ratio = (value, total) => {
  if (!measuredCount(value) || !measuredCount(total)) return count(value);
  if (value > total) return count(value) + ' (total à actualiser)';
  return total ? count(value) + ' / ' + count(total) : '0';
};
const bgeStates = { waiting: 'En attente', running: 'Indexation en cours', ready: 'Passages préparés',
  disabled: 'BGE en veille ou indisponible', retry: 'Nouvel essai prévu' };
function bgeState(model) {
  const bge = model.contentBge;
  if (!model.enabled) return 'En pause';
  if (model.suspended) return 'Pause temporaire';
  if (bge?.state === 'ready' && (bge.skipped > 0 || bge.queued > 0 || bge.tickets < model.details || bge.readyTickets < bge.tickets ||
    bge.readyPassages < bge.passages || !measuredCount(model.total) || bge.readyTickets !== model.total)) return 'Préparation partielle';
  return bgeStates[bge?.state] || '';
}

// The portal total, known titles, current records and passages are different sets.
// A missing counter (older host, inactive session, package awaiting consent) is never zero.
export function historyBgeFigures(model, { compact = false } = {}) {
  if (!model?.available || !measured(model)) return '';
  const bge = model.contentBge;
  const titles = measuredCount(model.embedded) ? ratio(model.embedded, model.indexed) + ' titres vectorisés' : '';
  const passages = measuredCount(bge?.readyPassages) ? ratio(bge.readyPassages, bge.passages) + ' passages vectorisés' : '';
  if (!titles && !passages && !bge) return '';
  const ready = measuredCount(bge?.readyTickets) && ratio(bge.readyTickets, model.total) + ' fiches entièrement indexées';
  const details = !compact && bge ? [
    measuredCount(bge.tickets) && ratio(bge.tickets, model.details) + ' fiches à jour préparées',
    measuredCount(bge.readySolutions) && ratio(bge.readySolutions, bge.solutions) + ' passages de résolution prêts'
  ] : [];
  return ['BGE', ready, titles, passages, ...details, bge && bgeState(model),
    bge?.skipped > 0 && skippedText(bge.skipped)].filter(Boolean).join(' · ');
}

function skippedText(value) {
  return count(value) + (value === 1 ? ' fiche écartée par BGE' : ' fiches écartées par BGE');
}

function meter(label, help = '', unit = '') {
  const text = el('span'), progress = el('progress', { 'aria-label': label });
  const pace = el('small', { class: 'ticket-history-pace' });
  const element = el('div', { class: 'ticket-history-meter', title: help }, text, progress, pace);
  function show(value, total, sample) {
    element.hidden = !measuredCount(value);
    text.textContent = label + ' · ' + ratio(value, total);
    pace.textContent = paceText(sample, unit);
    progress.hidden = element.hidden || !measuredCount(total) || total === 0 || value > total;
    if (!progress.hidden) { progress.max = total; progress.value = value; }
  }
  return { element, show };
}

export function historyBgePanel() {
  const status = el('span');
  const titles = meter('Titres vectorisés', 'Sur les titres enregistrés par la synchronisation automatique.', 'titres');
  const prepared = meter('Fiches préparées pour BGE', 'Sur les fiches à jour. Une fiche peut fournir plusieurs passages.');
  const ready = meter('Fiches entièrement indexées', 'Fiches dont tous les passages sont prêts, sur le total GLPI tous statuts du périmètre autorisé.');
  const passages = meter('Passages vectorisés', 'Sur les passages préparés à partir des fiches à jour.', 'passages');
  const solutions = meter('Dont passages de résolution', 'Passages de résolution vectorisés sur les passages de résolution préparés.');
  const queue = el('div'), warning = el('div', { class: 'ticket-history-warning' });
  const element = el('section', { class: 'ticket-history-bge', hidden: true, 'aria-label': 'Index BGE de l’historique GLPI' },
    el('div', { class: 'ticket-history-line' }, el('strong', { text: 'BGE · Titres et contenu des fiches' }), status),
    el('div', { class: 'ticket-history-counts' }, titles.element, prepared.element, ready.element, passages.element, solutions.element),
    queue, warning,
    el('div', { class: 'help', text: 'Le total GLPI inclut tous les statuts. BGE découpe les descriptions, suivis, tâches et solutions. Le nombre de passages augmente à mesure que les fiches arrivent. Chaque durée estimée concerne uniquement l’étape affichée.' }));
  function update(model, rates = {}) {
    element.hidden = !historyBgeFigures(model);
    if (element.hidden) return;
    const bge = model.contentBge;
    status.textContent = bge ? bgeState(model) : '';
    titles.show(model.embedded, model.indexed, rates.titleBge);
    prepared.show(bge?.tickets, model.details);
    ready.show(bge?.readyTickets, model.total);
    passages.show(bge?.readyPassages, bge?.passages, rates.passages);
    solutions.show(bge?.readySolutions, bge?.solutions);
    const remaining = measuredCount(bge?.tickets) && measuredCount(bge.readyTickets) ? bge.tickets - bge.readyTickets : 0;
    queue.textContent = [
      measuredCount(bge?.reviewed) && ('Réexamen des résolutions du cache en cours · ' + count(bge.reviewed) +
        (bge.reviewed === 1 ? ' fiche examinée.' : ' fiches examinées.') + ' Les passages déjà indexés restent consultables.'),
      bge?.queued > 0 && count(bge.queued) + (bge.queued === 1 ? ' fiche en attente de découpage' : ' fiches en attente de découpage'),
      remaining > 0 && count(remaining) + (remaining === 1 ? ' fiche avec des passages à vectoriser' : ' fiches avec des passages à vectoriser')
    ].filter(Boolean).join(' · ');
    warning.textContent = [bge?.skipped > 0 && skippedText(bge.skipped), typeof bge?.reason === 'string' && bge.reason.trim()].filter(Boolean).join(' · ');
  }
  return { element, update };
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
      'Le cache et ses index BGE peuvent contenir des données personnelles issues des tickets, suivis, tâches et solutions. Confirmez que votre compte est autorisé à consulter tout le périmètre fourni. En cas de doute, choisissez « Partir de GLPI ».',
      'Je confirme mon autorisation')
      : await confirm('Partir de GLPI ?', 'L’Assistant ignorera le cache fourni pour ce compte et récupérera les tickets accessibles directement dans GLPI.', 'Partir de GLPI');
    if (ok && !ctx.signal.aborted && current === monitor && current.model?.phase === 'package')
      await current.request('package', { accept: useCache });
  }
  accept.onclick = () => decide(true);
  skip.onclick = () => decide(false);
  const line = el('div', { class: 'ticket-history-line' },
    el('strong', { text: 'Historique de l’Assistant' }), status, button, accept, skip);
  const titles = meter('Titres enregistrés', 'Débit récent des titres enregistrés dans le cache.', 'titres');
  const sheets = meter('Fiches à jour', 'Débit récent des fiches confirmées par la collecte.', 'fiches');
  const bge = historyBgePanel();
  const figures = el('div', { class: 'ticket-history-counts', title: 'Le total utilisé ici provient de la synchronisation. Le compteur du portail peut avoir été relevé à un autre moment.' }, titles.element, sheets.element);
  const message = el('div'), dates = el('div', { class: 'help' });
  const queue = el('div'), failures = el('div', { class: 'ticket-history-warning' });
  const panel = el('section', { class: 'ticket-history', hidden: true, 'aria-label': 'Synchronisation de l’historique GLPI' },
    line, figures, queue, failures, message, bge.element, dates,
    el('div', { class: 'help', text: 'Tous les statuts autorisés, y compris les tickets résolus et clos, hors corbeille. Les fiches incluent les suivis, tâches et solutions accessibles. Les filtres du tableau restent inchangés.' }));
  watchTicketHistory(ctx, channel => {
    const { model, error, action, rates } = channel;
    const available = !!model?.available;
    panel.hidden = !available && !error && !model?.message;
    const offered = available && model.phase === 'package';
    figures.hidden = !available || !measured(model);
    bge.update(model, rates);
    queue.textContent = failures.textContent = dates.textContent = '';
    message.textContent = error || model?.message || '';
    const command = error ? 'get' : model?.enabled ? 'pause' : 'resume';
    accept.hidden = skip.hidden = !offered || !ctx.state.capabilities?.includes(operations.package);
    button.hidden = offered || !(available || error) || !ctx.state.capabilities?.includes(operations[command]);
    button.disabled = accept.disabled = skip.disabled = !!action && action !== 'get';
    button.textContent = error ? 'Relire l’état' : model?.enabled ? 'Mettre en pause' : 'Reprendre la synchronisation';
    button.onclick = () => { if (channel === monitor) void channel.request(command); };
    const label = action === 'package' ? 'Enregistrement du choix…' : action === 'pause' ? 'Mise en pause…' : action === 'resume' ? 'Reprise…'
      : !available ? 'État indisponible' : !model.enabled ? 'En pause'
      : model.suspended ? 'Pause temporaire · reprise automatique' : phases[model.phase] || (model.running ? 'En cours' : 'Automatique');
    if (status.textContent !== label) status.textContent = label;
    if (!available || offered) return;
    titles.show(model.indexed, model.total, rates.titles);
    sheets.show(model.details, model.total, rates.details);
    if (model.pending > 0) queue.textContent = count(model.pending) + (model.pending === 1 ? ' fiche en attente de confirmation.' : ' fiches en attente de confirmation.');
    if (model.failed > 0) failures.textContent = 'Parmi les fiches en attente, ' + count(model.failed) +
      (model.failed === 1 ? ' reste à revérifier après une lecture incomplète.' : ' restent à revérifier après une lecture incomplète.');
    if (model.enabled && model.suspended) message.textContent = 'La progression est conservée. Les mesures reprendront avec les prochains lots.';
    dates.textContent = [model.lastScanAt ? 'Liste vérifiée le ' + formatDate(model.lastScanAt) : 'Liste à vérifier',
      model.lastCompletedAt ? 'Dernière collecte complète des fiches le ' + formatDate(model.lastCompletedAt) : '',
      model.enabled && model.nextAt ? 'Prochain passage le ' + formatDate(model.nextAt) : ''].filter(Boolean).join(' · ');
  });
  return panel;
}
