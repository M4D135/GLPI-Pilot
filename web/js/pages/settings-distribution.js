import { el, card, toolbar, button, field, formatNumber, isSimulation, confirm } from '../ui.js';
import { ticketScope } from '../ticket-total.js';
import { watchTicketHistory, historyFigures, historyBgePanel, historyBgeFigures } from '../ticket-history.js';
import { selectedAssistantModel } from './relais-components.js';

const size = bytes => formatNumber(bytes / 1e9, { maximumFractionDigits: 2 }) + ' Go';
const count = n => formatNumber(n) + (n === 1 ? ' modèle' : ' modèles');
const errorText = error => error?.message && !/[\\/]/.test(error.message) ? error.message
  : 'Copie impossible. Vérifiez le dossier de destination, ses droits d’écriture et l’espace libre.';

export function createDistribution(ctx, assistant) {
  const { signal, state, api } = ctx;
  const permitted = () => !isSimulation(state.session) && !state.session.demo && !state.session.demoSimulation
    && ['tech', 'admin'].includes(state.session.profile?.active) && state.capabilities?.includes('relais.agent.master');
  if (!permitted()) return {
    element: card('MasterPack', el('p', { text: 'La préparation d’une copie nécessite un profil technique ou administrateur hors simulation.' })),
    load() {}
  };
  let choices = [], scope = '', available = false, history, rates, loading = false, copying = false, initialized = false;
  const saved = () => !Array.from(ctx.root.querySelectorAll('.form-grid')).some(form => form.pilotHasUnsavedChanges?.());
  const portalHost = () => {
    try { return new URL(state.settings?.portalUrl).host; } catch { return ''; }
  };
  const models = el('div', { class: 'pack-models' });
  const primary = el('select', { name: 'defaultModel' });
  const portal = el('input', { type: 'checkbox', name: 'includePortal', checked: !!portalHost(), autocomplete: 'off' });
  const portalInfo = el('p', { class: 'help' });
  const authorize = el('input', { type: 'checkbox', name: 'confirmCache', checked: false, autocomplete: 'off' });
  const include = el('input', { type: 'checkbox', name: 'includeCache', checked: false, disabled: true, autocomplete: 'off' });
  const summary = el('p', { class: 'help' }), cacheInfo = el('p', { class: 'help' });
  const cacheBge = historyBgePanel();
  const privateData = el('div', { class: 'notice warning', hidden: true },
    el('div', {}, el('p', { text: 'Cache privé non chiffré. Les titres, descriptions, suivis, tâches, solutions et leurs index BGE peuvent contenir des données personnelles. Le dossier temporaire et le pack final doivent rester dans un emplacement protégé.' }),
      field('Je confirme que les destinataires sont autorisés à lire ces tickets et leurs historiques.', authorize)));
  const partsList = el('div', { class: 'pack-models' }), partsBox = el('fieldset', { class: 'pack-selection', hidden: true }, el('legend', { text: 'Réglages du service à joindre' }), partsList);
  let parts = [];
  const notice = el('p', { role: 'status' });
  const meter = el('progress', { hidden: true, 'aria-label': 'Préparation du MasterPack' });
  const receipt = el('p', { role: 'status', hidden: true });
  const refresh = button('Actualiser les modèles', load, { icon: 'refresh' });
  const exportPack = el('button', { type: 'button', class: 'button primary', disabled: true, text: 'Préparer le MasterPack…', onClick: prepare });
  let stopping = false;
  const stop = button('Interrompre la copie', async () => {
    try {
      await api.call('relais.agent.transfer.cancel', {}, { signal });
      if (copying) { stopping = true; stop.hidden = true; notice.textContent = 'Interruption demandée. Nettoyage des fichiers temporaires…'; }
    }
    catch { if (!signal.aborted) notice.textContent = 'Interruption non confirmée. Attendez la fin de la copie.'; }
  });
  stop.hidden = true;
  const element = card('MasterPack pour les collègues',
    el('p', { text: 'Copiez GLPI-Pilot ' + state.version + ' et ses composants hors ligne avec les modèles choisis. Le choix du modèle par défaut concerne la copie. Vos conversations et comptes restent sur ce poste.' }),
    el('p', { class: 'help', text: 'Un profil neuf reçoit les réglages enregistrés de collecte, de lecture, d’apparence et le modèle par défaut. Les filtres personnels, accès et conversations sont exclus.' }),
    toolbar(refresh, button('Gérer les modèles', () => ctx.navigate('settings', { section: 'assistant', setting: 'assistant-model' }), { icon: 'spark' })),
    el('fieldset', { class: 'pack-selection' }, el('legend', { text: 'Modèles de conversation installés' }), models, summary),
    field('Modèle par défaut dans la copie', primary),
    field('Préconfigurer le portail GLPI', portal), portalInfo, partsBox,
    field('Inclure les titres, les fiches GLPI confirmées et les passages BGE', include, 'La copie inclut les données déjà disponibles. L’indexation reprend sur le poste destinataire après validation du cache.'),
    cacheInfo, cacheBge.element, privateData, toolbar(exportPack, stop), meter, notice, receipt);
  // What the service typed once: the colleague finds it ready, and the person who prepares the copy sees what leaves.
  async function loadParts() {
    try {
      const kept = new Map(parts.map(part => [part.key, part.checkbox.checked]));
      parts = (await api.call('deployment.parts', {}, { signal })).map(part => ({ ...part, checkbox: el('input', { type: 'checkbox', name: 'parts', value: part.key,
        checked: part.count > 0 && (kept.get(part.key) ?? part.selected), disabled: !part.count }) }));
    } catch (error) { if (signal.aborted) return; parts = []; }
    partsBox.hidden = !parts.length;
    partsList.replaceChildren(...parts.map(part => el('label', {}, part.checkbox, el('span', {}, part.label, el('br'), el('span', { class: 'help', text: part.detail })),
      el('small', { text: !part.count ? 'aucun sur ce poste' : ['folder', 'updates', 'instructions'].includes(part.key) ? 'réglé' : formatNumber(part.count) }))));
  }
  const chosenParts = () => parts.filter(part => part.checkbox.checked);
  const selected = () => choices.filter(item => item.checkbox.checked).map(item => item.model);
  function paintCache() {
    const host = portalHost(), busy = copying || loading;
    if (!host) portal.checked = false;
    portal.disabled = busy || !host;
    portalInfo.textContent = portal.checked
      ? 'Le pack contiendra l’adresse du portail ' + host + ', sans filtres de recherche ni identifiants.'
      : 'Les collègues devront configurer leur portail. Aucune adresse de portail ni donnée de ticket ne sera incluse.';
    const canExport = portal.checked && available && permitted() && scope === ticketScope(state) &&
      history?.available && history.phase !== 'package' && history.indexed > 0;
    if (!canExport) include.checked = false;
    if (!include.checked) authorize.checked = false;
    include.disabled = busy || !canExport;
    authorize.disabled = busy || !include.checked;
    privateData.hidden = !include.checked;
    cacheBge.update(canExport && include.checked ? history : null, rates);
    cacheInfo.textContent = canExport ? 'Sur ce poste · ' + historyFigures(history) : !portal.checked ? 'Le cache nécessite le portail correspondant.'
      : 'Pour inclure des fiches, ouvrez une session GLPI en direct avec un index disponible, puis actualisez les modèles.';
    exportPack.disabled = busy || !selected().length || !permitted() || (include.checked && !authorize.checked);
    exportPack.textContent = include.checked ? 'Préparer un MasterPack privé…' : 'Préparer le MasterPack…';
  }
  for (const control of [portal, include, authorize]) control.addEventListener('change', paintCache);
  watchTicketHistory(ctx, channel => { history = channel.model; rates = channel.rates; paintCache(); });
  function paintSelection(preferred = primary.value) {
    const list = selected(), bytes = list.reduce((sum, item) => sum + item.downloadBytes, 0);
    primary.replaceChildren(...list.map(item => el('option', { text: item.name, value: item.id, selected: item.id === preferred })));
    if (list.length && !primary.value) primary.value = list[0].id;
    const busy = loading || copying;
    for (const item of choices) item.checkbox.disabled = busy;
    primary.disabled = busy || !list.length;
    for (const part of parts) part.checkbox.disabled = busy || !part.count;
    refresh.disabled = busy;
    summary.textContent = list.length ? count(list.length) + (bytes > 0 ? ' · ' + size(bytes) + ' de modèles, hors application et cache.' : '')
      : choices.length ? 'Cochez au moins un modèle.' : 'Installez un modèle complet du catalogue dans Réglages → Assistant.';
    paintCache();
  }
  async function load() {
    if (loading || copying || signal.aborted || !permitted()) return;
    loading = true;
    await loadParts();
    const chosen = new Set(selected().map(model => model.id)), preferred = primary.value;
    include.checked = false;
    paintSelection();
    notice.textContent = 'Vérification des modèles installés…';
    try {
      const currentScope = ticketScope(state);
      const agent = await api.call('relais.agent.status', {}, { signal });
      if (signal.aborted) return;
      scope = currentScope;
      available = agent.available && !state.session.cachedSource && !state.session.fileSource && !state.session.historical;
      const installed = agent.models?.filter(model => model.installed) || [];
      const active = selectedAssistantModel(agent)?.id;
      const initial = installed.some(model => model.id === active) ? active : installed[0]?.id;
      choices = installed.map(model => {
        const checkbox = el('input', { type: 'checkbox', value: model.id, name: 'modelIds',
          checked: initialized ? chosen.has(model.id) : model.id === initial, onChange: () => paintSelection() });
        return { checkbox, model };
      });
      models.replaceChildren(...choices.map(({ checkbox, model }) => el('label', {}, checkbox,
        el('span', { text: model.name + (model.fileCount > 1 ? ' · ' + model.fileCount + ' fichiers indissociables' : '') }), model.downloadBytes ? el('small', { text: size(model.downloadBytes) }) : null)));
      if (choices.length) initialized = true;
      notice.textContent = '';
    } catch (error) {
      if (!signal.aborted) notice.textContent = errorText(error);
      available = false; choices = []; models.replaceChildren();
    } finally { loading = false; paintSelection(preferred); }
  }
  async function prepare() {
    if (copying || loading || !permitted() || signal.aborted) return;
    const list = selected(), first = list.find(model => model.id === primary.value);
    if (!first) return;
    if (!saved()) { notice.textContent = 'Enregistrez ou annulez les modifications ouvertes dans Réglages avant de préparer la copie.'; return; }
    const includeCache = include.checked, includePortal = portal.checked, before = ticketScope(state);
    const revision = state.session.revision, joined = chosenParts();
    if (includeCache && (!authorize.checked || include.disabled)) return;
    if (scope !== before) { notice.textContent = 'La source a changé. Actualisez les modèles.'; return; }
    const totalModels = list.reduce((sum, item) => sum + item.downloadBytes, 0);
    copying = true; paintSelection();
    let unsubscribe, stage = '', totalBytes = 0;
    function progress(phase, done, total) {
      if (signal.aborted) return;
      stage = phase;
      totalBytes = total;
      const label = { settings: 'Préparation de la configuration', history: 'Préparation du cache privé GLPI',
        copy: 'Copie du pack', verify: 'Relecture SHA-256 des modèles et gros fichiers sur le disque cible',
        finalize: 'Contrôle final du dossier' }[phase];
      if (!label) return;
      const measured = total > 0 && (phase === 'copy' || phase === 'verify');
      meter.hidden = false;
      meter.setAttribute('aria-label', label);
      if (measured) { meter.max = total; meter.value = Math.min(done, total); }
      else meter.removeAttribute('value');
      notice.textContent = label + (measured ? ' · ' + Math.floor(100 * meter.value / meter.max) + ' % · ' + size(done) + ' sur ' + size(total) : '…');
    }
    try {
      const details = list.map(item => item.name + (item.id === first.id ? ' (par défaut)' : '')).join(', ') +
        '. ' + size(totalModels) + ' de modèles, hors application et cache. ' +
        (joined.length ? 'Réglages joints · ' + joined.map(part => part.label.toLowerCase()).join(', ') + '. ' : 'Aucun réglage du service joint. ') +
        (includePortal ? 'Portail fourni · ' + portalHost() + '. ' : 'Portail à configurer sur le poste destinataire. ');
      const question = includeCache ? 'Confirmer la copie des données privées ?' : 'Préparer cette copie ?';
      const warning = includeCache
        ? 'Aperçu du cache source · ' + [historyFigures(history), historyBgeFigures(history, { compact: true })].filter(Boolean).join(' · ') +
          '. Le cache et les index fournis seront lisibles sans authentification. Choisissez un dossier réservé aux collègues autorisés.'
        : 'Les données des tickets GLPI resteront sur ce poste.';
      if (!await confirm(question, details + warning, includeCache ? 'Choisir le dossier privé' : 'Choisir le dossier')) return;
      if (signal.aborted) return;
      if (!permitted() || !saved() || before !== ticketScope(state) || includeCache && (!include.checked || !authorize.checked)) {
        notice.textContent = 'Le contexte a changé. Actualisez les modèles puis vérifiez la sélection.'; return;
      }
      receipt.hidden = true;
      notice.textContent = 'Choix du dossier et vérification des fichiers…';
      unsubscribe = api.on('relais.agent.master.progress', event => {
        if (signal.aborted || stopping) return;
        stop.hidden = false;
        progress(event.phase, event.done, event.total);
      });
      const result = await assistant.exportMaster({ configured: true, modelIds: list.map(model => model.id),
        defaultModel: first.id, includeCache, confirmCache: includeCache, includePortal, revision, parts: joined.map(part => part.key) }, bytes => {
        if (!stopping && stage === 'copy') progress('copy', bytes, totalBytes);
      });
      if (signal.aborted) return;
      if (!result || result.cancelled) { notice.textContent = 'Copie annulée.'; return; }
      notice.textContent = '';
      receipt.hidden = false;
      receipt.className = includeCache ? 'notice warning' : 'notice';
      const name = String(result.name || '').split(/[\\/]/).pop();
      const exported = Number.isSafeInteger(result.passageCount) && result.passageCount >= 0
        ? ' · ' + formatNumber(result.passageCount) + (result.passageCount === 1 ? ' passage BGE exporté' : ' passages BGE exportés') : '';
      receipt.textContent = ['MasterPack prêt', name, count(result.modelCount), size(result.bytes),
        'Modèle par défaut · ' + first.name, includePortal ? 'Portail configuré' : 'Portail à configurer',
        includeCache ? formatNumber(result.titleCount) + ' titres et ' + formatNumber(result.cacheCount) + ' fiches GLPI' + exported + ' · diffusion privée uniquement' : 'sans cache GLPI'].join(' · ') +
        '. Transmettez le dossier entier. Sur le poste destinataire, ouvrez GLPI-Pilot.exe.';
    } catch (error) {
      if (!signal.aborted) notice.textContent = error?.name === 'AbortError' || error?.code === 'CANCELLED' ? 'Copie interrompue.' : errorText(error);
    } finally {
      unsubscribe?.();
      copying = false; stopping = false; include.checked = false; stop.hidden = true; meter.hidden = true; paintSelection();
    }
  }
  return { element, load };
}
