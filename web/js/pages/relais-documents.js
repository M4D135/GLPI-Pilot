import { el, button, card, badge, dialog, field, toolbar, confirm, formatNumber, formatDate } from '../ui.js';
import { readPreference, savePreference } from '../assistant-preferences.js';

const FORMATS = 'PDF, DOCX, Markdown, TXT et XLSX';
const shownInitially = 12;
const count = (value, one, many) => formatNumber(value) + ' ' + (value > 1 ? many : one);
const active = job => job?.state === 'working' || job?.state === 'paused';
const size = value => value >= 1e6 ? formatNumber(value / 1e6, { maximumFractionDigits: 1 }) + ' Mo'
  : formatNumber(value / 1e3, { maximumFractionDigits: 1 }) + ' ko';
const stateNames = {
  idle: 'À préparer', pending: 'À préparer', absent: 'À installer', ready: 'Prêt', done: 'Prêt', complete: 'Prêt',
  working: 'En cours', preparing: 'En préparation', indexing: 'En cours', analyzing: 'En cours',
  partial: 'Partiel', paused: 'En pause', cancelled: 'Interrompu', failed: 'Échec', unavailable: 'Indisponible',
  skipped: 'Non effectué', disabled: 'Désactivé'
};
const statusName = value => stateNames[value] || 'À préparer';
const tone = value => ['ready', 'done', 'complete'].includes(value) ? 'success'
  : ['failed', 'unavailable'].includes(value) ? 'warning' : '';

// Documents remain private to this workstation's technical workspace. The host chooses the files and extracts text;
// this view never receives paths or renders file HTML. The same panel is reachable from settings and the conversation.
export function relaisDocumentsPanel({ api, signal, navigate, onChange }) {
  const call = (name, args = {}) => api.call(name, args, { signal });
  let state = null, job = null, shown = shownInitially, read = 0, progressRevision = 0, timer = 0, disposed = false, started = false;
  let off = () => {};
  const notice = el('p', { class: 'help assistant-settings-status', role: 'status', tabIndex: -1 });
  const enabled = el('input', { type: 'checkbox', checked: readPreference('documents') === 'on' });
  enabled.addEventListener('change', () => {
    savePreference('documents', enabled.checked ? 'on' : 'off');
    notice.textContent = enabled.checked ? 'Les documents activés seront cherchés pour les prochaines questions.' : 'La recherche dans les documents est désactivée pour les prochaines questions.';
    onChange?.(state);
  });
  const prerequisites = el('div', { class: 'assistant-documents-prerequisites' });
  const summary = el('p', { class: 'help', text: 'Lecture des documents…' });
  const jobText = el('p', { class: 'help', role: 'status' });
  const issues = el('ul', { class: 'assistant-document-warnings', 'aria-label': 'Documents à vérifier', hidden: true });
  const jobBar = el('progress', { max: 1, value: 0, 'aria-label': 'Préparation des documents' });
  const stop = button('Arrêter la préparation', async () => {
    await call('relais.documents.cancel');
    if (disposed || signal.aborted) return;
    notice.textContent = 'Arrêt demandé. Les passages déjà prêts restent disponibles.';
    await load();
  }, { icon: 'close' });
  const progress = el('div', { class: 'assistant-documents-progress', hidden: true }, jobText, el('div', { class: 'row' }, jobBar, stop), issues);
  const list = el('ul', { class: 'assistant-documents-list', 'aria-label': 'Documents de l’assistant' });
  const more = button('Afficher plus de documents', () => { shown += shownInitially; draw(); });
  more.hidden = true;
  const importFiles = button('Importer des documents…', async () => {
    try {
      const result = await call('relais.documents.import');
      if (disposed || signal.aborted || result?.cancelled) return;
      notice.textContent = result?.started ? 'Import en cours. Les documents apparaissent au fil de leur lecture.' : 'Import terminé.';
      await load();
    } finally {
      // The shared button helper restores its original enabled state after the handler returns.
      // Reapply the background job state afterwards so a long import cannot be started a second time.
      setTimeout(() => { if (!disposed && !signal.aborted) drawJob(); }, 0);
    }
  }, { primary: true, icon: 'folder' });
  const refresh = button('Actualiser', load, { icon: 'refresh', attributes: { 'aria-label': 'Actualiser les documents' } });
  const element = el('div', { class: 'assistant-documents' },
    el('p', { class: 'help', text: 'Ajoutez vos procédures, notices et tableaux. Le modèle local analyse leur contenu ; BGE retrouve les passages utiles et OpenCode peut les rechercher et les lire pour répondre avec des citations.' }),
    el('p', { class: 'help', text: FORMATS + ' · plusieurs fichiers à la fois · conservés sur ce poste.' }),
    field('Chercher dans les documents', enabled, 'Seuls les documents activés ci-dessous servent aux prochaines questions. Leur texte reste consultable ici.'),
    toolbar(importFiles, refresh), prerequisites, progress, summary, list, toolbar(more), notice);

  function drawJob() {
    progress.hidden = !job || job.state === 'idle';
    jobText.textContent = job?.message || (job ? 'Préparation : ' + statusName(job.state).toLowerCase() + '.' : '');
    const total = Number(job?.total) || 0, completed = Number(job?.completed) || 0;
    jobBar.hidden = !active(job);
    jobBar.max = Math.max(1, total);
    if (total) jobBar.value = Math.min(completed, total); else jobBar.removeAttribute('value');
    jobBar.setAttribute('aria-valuetext', total ? count(completed, 'élément prêt', 'éléments prêts') + ' sur ' + formatNumber(total) : 'Préparation en cours');
    stop.hidden = !active(job);
    importFiles.disabled = !state || !!state.unavailable || active(job);
    const failures = Array.isArray(job?.issues) ? job.issues : [];
    issues.hidden = !failures.length;
    issues.replaceChildren(...failures.map(item => el('li', { text: [item.name, item.message].filter(Boolean).join(' : ') })));
  }
  function draw() {
    if (disposed || signal.aborted) return;
    const focused = list.contains(document.activeElement) ? {
      id: document.activeElement.closest('[data-document-id]')?.dataset.documentId,
      label: document.activeElement.getAttribute('aria-label')
    } : null;
    const documents = state?.documents || [], usable = documents.filter(item => item.enabled && item.passages > 0);
    enabled.checked = readPreference('documents') === 'on';
    summary.textContent = !state ? 'Lecture des documents…' : state.unavailable ? 'Les documents ne sont pas disponibles.'
      : !documents.length ? 'Aucun document importé. Ajoutez un fichier pour commencer.'
        : count(documents.length, 'document', 'documents') + ' · ' + count(usable.length, 'document activé avec du texte', 'documents activés avec du texte') + '.';
    const setup = [];
    if (state?.modelAvailable === false) setup.push(el('p', { class: 'help' },
      'Modèle local absent : l’analyse et les résumés attendent son installation. ',
      navigate ? button('Choisir un modèle', () => navigate('assistant-model')) : null));
    if (state?.meaningAvailable === false) setup.push(el('p', { class: 'help' },
      'BGE absent : la recherche par le sens attend son installation. La recherche par les mots et la lecture des passages restent disponibles. ',
      navigate ? button('Installer BGE', () => navigate('assistant-meaning')) : null));
    prerequisites.replaceChildren(...setup);
    list.replaceChildren(...documents.slice(0, shown).map(documentRow));
    if (focused?.id) {
      const row = [...list.children].find(node => node.dataset.documentId === focused.id);
      const target = row && [...row.querySelectorAll('button,input')].find(node => !node.disabled && node.getAttribute('aria-label') === focused.label);
      (target || row?.querySelector('input:not(:disabled)'))?.focus({ preventScroll: true });
    }
    more.hidden = documents.length <= shown;
    drawJob();
  }
  function documentRow(item) {
    const checkbox = el('input', { type: 'checkbox', checked: !!item.enabled, 'aria-label': 'Utiliser ' + item.name });
    checkbox.addEventListener('change', async () => {
      const desired = checkbox.checked;
      checkbox.disabled = true;
      try {
        await call('relais.documents.enable', { id: item.id, enabled: desired });
        if (disposed || signal.aborted) return;
        await load();
        notice.textContent = item.name + (desired ? ' est inclus dans la recherche.' : ' est exclu de la recherche.');
      } catch (error) {
        if (!disposed && !signal.aborted) { checkbox.checked = !desired; notice.textContent = error?.message || 'Ce changement n’a pas été enregistré.'; }
      } finally { checkbox.disabled = false; }
    });
    const working = active(job), current = working && job.documentId === item.id;
    const prepare = button(['failed', 'cancelled', 'paused', 'partial'].includes(item.analysisState) || ['failed', 'cancelled', 'paused', 'partial'].includes(item.indexState)
      ? 'Reprendre la préparation' : 'Préparer', async () => {
      const result = await call('relais.documents.process', { id: item.id });
      if (disposed || signal.aborted) return;
      notice.textContent = result?.started ? 'Préparation de ' + item.name + ' en cours.' : 'La préparation est déjà en cours ou terminée.';
      await load();
    }, { icon: 'spark', disabled: working || !item.enabled || state?.modelAvailable === false && state?.meaningAvailable === false,
      title: !item.enabled ? 'Activez ce document pour le préparer.' : '', attributes: { 'aria-label': 'Préparer ou reprendre ' + item.name } });
    return el('li', { class: 'assistant-document', dataset: { documentId: item.id } },
      el('div', { class: 'assistant-document-head' },
        el('strong', { text: item.name }), badge(String(item.format || '').toUpperCase()),
        el('label', { class: 'assistant-document-enabled' }, checkbox, 'Utiliser')),
      el('p', { class: 'assistant-meta', text: [size(item.bytes || 0), item.importedAt ? 'Importé le ' + formatDate(item.importedAt) : '',
        count(item.passages || 0, 'passage', 'passages')].filter(Boolean).join(' · ') }),
      el('div', { class: 'assistant-document-states' },
        el('span', {}, 'Analyse ', badge(statusName(item.analysisState), tone(item.analysisState)),
          Number.isFinite(item.analyzed) ? ' · ' + formatNumber(item.analyzed) + ' / ' + formatNumber(item.passages || 0) + ' passages' : null),
        el('span', {}, 'BGE ', badge(statusName(item.indexState), tone(item.indexState)), ' · ' + formatNumber(item.indexed || 0) + ' / ' + formatNumber(item.passages || 0) + ' passages prêts')),
      item.analysisDetail ? el('p', { class: 'help', text: item.analysisDetail }) : null,
      item.indexDetail ? el('p', { class: 'help', text: item.indexDetail }) : null,
      item.detail ? el('p', { class: 'help', text: item.detail }) : null,
      current ? el('p', { class: 'help', text: job.message || 'Préparation en cours…' }) : null,
      item.warnings?.length ? el('ul', { class: 'assistant-document-warnings' }, ...item.warnings.map(text => el('li', { text }))) : null,
      toolbar(button('Consulter', () => openRelaisDocument({ api, signal }, { documentId: item.id }),
        { icon: 'log', attributes: { 'aria-label': 'Consulter ' + item.name } }), prepare,
      button('Retirer…', async () => {
        if (!await confirm('Retirer ce document ?', item.name + ' sera retiré de l’assistant, avec son résumé, ses passages et son index BGE. Le fichier d’origine est conservé.', 'Retirer le document')) return;
        if (disposed || signal.aborted) return;
        await call('relais.documents.remove', { id: item.id });
        await load();
        if (!disposed && !signal.aborted) { notice.textContent = item.name + ' et son index ont été retirés.'; notice.focus({ preventScroll: true }); }
      }, { danger: true, disabled: current, attributes: { 'aria-label': 'Retirer ' + item.name } })));
  }
  async function load() {
    if (disposed || signal.aborted) return;
    if (!started) {
      started = true;
      off = api.on('relais.documents.progress', event => {
        if (!event || disposed || signal.aborted) return;
        ++progressRevision; job = event.job || event;
        if (state) state.job = job;
        drawJob();
        clearTimeout(timer);
        timer = setTimeout(() => void load(), active(job) ? 250 : 0);
      });
    }
    const generation = ++read, revision = progressRevision;
    try {
      const next = await call('relais.documents.status');
      if (disposed || signal.aborted || generation !== read) return;
      state = { ...next, documents: Array.isArray(next?.documents) ? next.documents : [] };
      if (revision === progressRevision) job = state.job || { state: 'idle' }; else state.job = job;
      draw(); onChange?.(state);
    } catch (error) {
      if (disposed || signal.aborted || generation !== read) return;
      if (!state) state = { documents: [], unavailable: true };
      notice.textContent = error?.message || 'La liste des documents n’a pas pu être lue.';
      draw();
    }
  }
  function dispose() { if (disposed) return; disposed = true; ++read; clearTimeout(timer); off(); }
  signal.addEventListener('abort', dispose, { once: true });
  drawJob();
  return { element, load, dispose };
}

export function relaisDocumentsCard(options) {
  const panel = relaisDocumentsPanel(options), node = card('Documents · Vos connaissances', panel.element);
  node.dataset.setting = 'assistant-documents';
  return { ...panel, node };
}

export function openRelaisDocuments(options) {
  if (options.signal.aborted) return;
  const controller = new AbortController(), abort = () => controller.abort();
  options.signal.addEventListener('abort', abort, { once: true });
  const panel = relaisDocumentsPanel({ ...options, signal: controller.signal });
  const modal = dialog('Documents de l’assistant', panel.element);
  modal.element.classList.add('assistant-documents-modal');
  modal.element.addEventListener('pilot:closed', () => { controller.abort(); panel.dispose(); options.signal.removeEventListener('abort', abort); }, { once: true });
  controller.signal.addEventListener('abort', () => modal.close(), { once: true });
  void panel.load();
  return modal;
}

// Text from a document, including a model-generated summary, is shown literally. A citation opens its exact passage
// through the host even when it is outside the first page of the viewer; no file:// or document-supplied link is followed.
export async function openRelaisDocument({ api, signal }, source) {
  if (signal.aborted) return;
  const result = await api.call('relais.documents.read', { id: source.documentId, ...(source.passageId ? { passageId: source.passageId } : {}) }, { signal });
  if (signal.aborted) return;
  const document = result.document || {}, passages = result.passages || [];
  const summary = result.summary || document.summary || '';
  const controller = new AbortController();
  const passageNode = item => el('article', { class: 'assistant-document-passage' + (item.id === source.passageId ? ' is-cited' : ''),
    tabIndex: -1, dataset: { passageId: item.id } }, el('h4', { text: item.location || 'Passage' }),
    el('p', { class: 'assistant-document-text', text: item.text || '' }));
  const passageList = el('div', { class: 'assistant-document-passages' }, ...passages.map(passageNode));
  const pageState = el('p', { class: 'help', role: 'status' });
  let received = passages.length, offset = (result.offset || 0) + received, more = !!result.more;
  const next = button('Afficher les passages suivants', async () => {
    const batch = await api.call('relais.documents.read', { id: source.documentId, offset }, { signal: controller.signal });
    if (controller.signal.aborted) return;
    const items = batch.passages || [];
    if (!items.length && batch.more) throw new Error('La suite du document n’a pas pu être lue. Rouvrez le document pour reprendre.');
    const nodes = items.map(passageNode); passageList.append(...nodes);
    received += items.length; offset = (batch.offset ?? offset) + items.length; more = !!batch.more;
    drawPage(batch.total || result.total || document.passages);
    nodes[0]?.focus({ preventScroll: true }); nodes[0]?.scrollIntoView({ block: 'nearest' });
  });
  function drawPage(total) {
    next.hidden = !more;
    pageState.hidden = !!source.passageId;
    pageState.textContent = formatNumber(received) + ' / ' + formatNumber(total || received) + ' passages affichés.';
  }
  drawPage(result.total || document.passages);
  const content = el('div', { class: 'assistant-document-viewer' },
    el('p', { class: 'help', text: [String(document.format || '').toUpperCase(), 'Texte extrait du document'].filter(Boolean).join(' · ') }),
    summary ? el('section', { class: 'assistant-document-summary' }, el('h3', { text: 'Résumé du modèle local' }),
      el('p', { class: 'help', text: 'Ce résumé aide à parcourir le document. Les citations s’appuient sur les passages originaux ci-dessous.' }),
      el('p', { class: 'assistant-document-text', text: summary })) : el('p', { class: 'help', text: 'Aucun résumé disponible pour le moment.' }),
    el('h3', { text: source.passageId ? 'Passage cité' : 'Passages du document' }),
    passageList,
    !passages.length ? el('p', { class: 'help', text: 'Aucun passage lisible dans ce document.' }) : null,
    pageState, toolbar(next));
  const modal = dialog(document.name || source.name || 'Document', content);
  modal.element.classList.add('assistant-documents-modal');
  const close = () => { controller.abort(); modal.close(); };
  signal.addEventListener('abort', close, { once: true });
  modal.element.addEventListener('pilot:closed', () => { controller.abort(); signal.removeEventListener('abort', close); }, { once: true });
  if (source.passageId) requestAnimationFrame(() => {
    const cited = [...content.querySelectorAll('[data-passage-id]')].find(item => item.dataset.passageId === source.passageId);
    cited?.focus({ preventScroll: true }); cited?.scrollIntoView({ block: 'center' });
  });
  return modal;
}
