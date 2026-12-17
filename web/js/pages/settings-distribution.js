import { el, card, toolbar, button, field, formatNumber, isSimulation, confirm } from '../ui.js';
import { ticketScope } from '../ticket-total.js';
import { watchTicketHistory, historyFigures } from '../ticket-history.js';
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
  let choices = [], scope = '', available = false, history, loading = false, copying = false, initialized = false;
  const models = el('div', { class: 'pack-models' });
  const primary = el('select', { name: 'defaultModel' });
  const include = el('input', { type: 'checkbox', name: 'includeCache', checked: false, disabled: true, autocomplete: 'off' });
  const summary = el('p', { class: 'help' }), cacheInfo = el('p', { class: 'help' });
  const privateData = el('p', { class: 'notice warning', hidden: true, role: 'alert',
    text: 'Données privées. Les titres, descriptions, suivis, tâches et solutions peuvent contenir des informations personnelles. Réservez ce dossier aux collègues autorisés au même périmètre GLPI. Ne le publiez pas.' });
  const notice = el('p', { role: 'status' });
  const refresh = button('Actualiser les modèles', load, { icon: 'refresh' });
  const exportPack = el('button', { type: 'button', class: 'button primary', disabled: true, text: 'Préparer le MasterPack…', onClick: prepare });
  const stop = button('Interrompre la copie', async () => {
    try { await api.call('relais.agent.transfer.cancel', {}, { signal }); }
    catch { if (!signal.aborted) notice.textContent = 'Interruption non confirmée. Attendez la fin de la copie.'; }
  });
  stop.hidden = true;
  const element = card('MasterPack pour les collègues',
    el('p', { text: 'Copiez GLPI-Pilot ' + state.version + ' et ses composants hors ligne avec les modèles choisis. Le choix du modèle par défaut concerne la copie. Vos conversations et comptes restent sur ce poste.' }),
    el('p', { class: 'help', text: 'Un profil neuf reçoit les réglages enregistrés du portail GLPI, de la collecte, de la lecture, de l’apparence et du modèle local. Les filtres personnels, chemins locaux, accès, textes de consigne et conversations sont exclus.' }),
    toolbar(refresh, button('Gérer les modèles', () => ctx.navigate('settings', { section: 'assistant', setting: 'assistant-model' }), { icon: 'spark' })),
    el('fieldset', { class: 'pack-selection' }, el('legend', { text: 'Modèles de conversation installés' }), models, summary),
    field('Modèle par défaut dans la copie', primary),
    field('Inclure l’index et les fiches GLPI confirmées', include, 'Facultatif. Si le premier passage est en cours, la copie ne contient que les données déjà disponibles.'),
    cacheInfo, privateData, toolbar(exportPack, stop), notice);
  const selected = () => choices.filter(item => item.checkbox.checked).map(item => item.model);
  function paintCache() {
    const canExport = available && permitted() && scope === ticketScope(state) && history?.available && history.phase !== 'package' && history.indexed > 0;
    if (!canExport) include.checked = false;
    include.disabled = copying || loading || !canExport;
    privateData.hidden = !include.checked;
    cacheInfo.textContent = canExport ? historyFigures(history) : 'Pour inclure des fiches, ouvrez une session GLPI en direct avec un index disponible, puis actualisez les modèles.';
  }
  include.addEventListener('change', paintCache);
  watchTicketHistory(ctx, ({ model }) => { history = model; paintCache(); });
  function paintSelection(preferred = primary.value) {
    const list = selected(), bytes = list.reduce((sum, item) => sum + item.downloadBytes, 0);
    primary.replaceChildren(...list.map(item => el('option', { text: item.name, value: item.id, selected: item.id === preferred })));
    if (list.length && !primary.value) primary.value = list[0].id;
    const busy = loading || copying;
    for (const item of choices) item.checkbox.disabled = busy;
    primary.disabled = busy || !list.length;
    refresh.disabled = busy;
    exportPack.disabled = busy || !list.length || !permitted();
    summary.textContent = list.length ? count(list.length) + (bytes > 0 ? ' · ' + size(bytes) + ' de modèles, hors application et cache.' : '')
      : choices.length ? 'Cochez au moins un modèle.' : 'Installez un modèle complet du catalogue dans Réglages → Assistant.';
    paintCache();
  }
  async function load() {
    if (loading || copying || signal.aborted || !permitted()) return;
    loading = true;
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
        el('span', { text: model.name }), model.downloadBytes ? el('small', { text: size(model.downloadBytes) }) : null)));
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
    const includeCache = include.checked && !include.disabled, before = ticketScope(state);
    copying = true; paintSelection();
    try {
      const details = count(list.length) + ' avec ' + first.name + ' par défaut. ';
      const question = includeCache ? 'Confirmer la copie des données privées ?' : 'Préparer cette copie ?';
      const warning = includeCache
        ? 'L’index et les fiches GLPI disponibles seront copiés dans un dossier privé. Confirmez que les destinataires sont autorisés à consulter les mêmes tickets et leur historique.'
        : 'Les données des tickets GLPI resteront sur ce poste.';
      if (!await confirm(question, details + warning, includeCache ? 'Confirmer les droits et choisir le dossier' : 'Choisir le dossier')) return;
      if (signal.aborted) return;
      if (!permitted() || includeCache && (!include.checked || before !== ticketScope(state))) {
        notice.textContent = 'Le périmètre a changé. Actualisez les modèles puis vérifiez la sélection.'; return;
      }
      notice.textContent = 'Choix du dossier et vérification des fichiers…';
      const result = await assistant.exportMaster({ configured: true, modelIds: list.map(model => model.id),
        defaultModel: first.id, includeCache, confirmCache: includeCache }, bytes => {
        if (signal.aborted) return;
        stop.hidden = false;
        notice.textContent = bytes > 0 ? size(bytes) + ' traités · vérification des fichiers en cours…' : 'Préparation des réglages et des données sélectionnées…';
      });
      if (signal.aborted) return;
      if (!result || result.cancelled) { notice.textContent = 'Copie annulée.'; return; }
      const name = String(result.name || '').split(/[\\/]/).pop();
      notice.textContent = ['MasterPack prêt', name, count(result.modelCount), size(result.bytes),
        includeCache ? formatNumber(result.titleCount) + ' titres et ' + formatNumber(result.cacheCount) + ' fiches GLPI · diffusion privée uniquement' : 'sans cache GLPI'].join(' · ') +
        '. Transmettez le dossier entier. Sur le poste destinataire, ouvrez GLPI-Pilot.exe.';
    } catch (error) {
      if (!signal.aborted) notice.textContent = error?.name === 'AbortError' ? 'Copie interrompue.' : errorText(error);
    } finally {
      copying = false; include.checked = false; stop.hidden = true; paintSelection();
    }
  }
  return { element, load };
}
