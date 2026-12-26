import { el, button, card, field, select, toolbar, badge, confirm, formatNumber } from '../ui.js';
import { watchTicketHistory, historyBgePanel } from '../ticket-history.js';
import { relaisBenchPanel } from './relais-bench.js';
import { assistantMemoryPanel } from './assistant-memory.js';
import { relaisCudaCard } from './relais-cuda-settings.js';
import { relaisGraphicsCard } from './relais-graphics-settings.js';
import { relaisHarnessCard } from './relais-harness-settings.js';
import { assistantPower } from './assistant-power.js';
import { assistantComponents, assistantRequirements, selectedAssistantModel } from './relais-components.js';
import { relaisDocumentsCard } from './relais-documents.js';
import { readPreference, savePreference, readGenerationPreference, saveGenerationPreference } from '../assistant-preferences.js';
import { relaisGenerationControls } from './relais-generation.js';

// Réglages › Assistant: everything the Assistant page uses without changing it itself. The state of the models is read
// the first time the section is shown, because that read may probe the hardware of the local engine.
const gigabytes = bytes => formatNumber(bytes / 1e9, { maximumFractionDigits: 1 }) + ' Go';
const hostOf = url => { try { return new URL(url).host || url; } catch { return url; } };
const MEANING_READY = 'La recherche par le sens est installée. Suivez la préparation des titres et des passages dans l’Accueil.';
const RANKING_READY = 'Le reclasseur est installé. Chaque demande prévoit le classement des sources disponibles.';

export function createAssistantSettings({ api, signal, navigate, state }) {
  const call = (name, args = {}) => api.call(name, args, { signal });
  let status = null, installations = [], install = null, showInstall = null, loading = null, offs = [], harnessStatus = null, documentStatus = null, kbzaStatus = null, catalogueRead = false;
  let statusRead = 0, installRevision = 0, noticeId = '', noticeText = '';
  let preparing = false, retryId = '', installCheck = null;
  const rowNotices = new Map();
  const mark = (node, setting) => { node.dataset.setting = setting; return node; };

  // ----- Local model -----
  const modelSummary = el('div', { class: 'assistant-model-summary' }, el('p', { class: 'help', text: 'Lecture de l’état des modèles…' }));
  const modelList = el('ul', { class: 'relais-models', 'aria-label': 'Modèles locaux' });
  const shortlistNote = el('p', { class: 'help' });
  const otherTitle = el('summary');
  const otherList = el('ul', { class: 'relais-models', 'aria-label': 'Autres modèles' });
  const otherModels = el('details', { class: 'assistant-trace' }, otherTitle, otherList);
  const legacyList = el('ul', { class: 'relais-models', 'aria-label': 'Anciens modèles sur ce poste', hidden: true });
  // The search by meaning is installed beside a model, in the same click unless it is refused, and never used as one.
  const meaningList = el('ul', { class: 'relais-models', 'aria-label': 'Recherche par le sens' });
  const rankingList = el('ul', { class: 'relais-models', 'aria-label': 'Reclassement des résultats' });
  const withMeaning = el('input', { type: 'checkbox', checked: true });
  const withMeaningField = field('Télécharger aussi la recherche par le sens', withMeaning, 'Elle retrouve les tickets et documents qui parlent de la même chose avec d’autres mots.');
  const historyBge = historyBgePanel();
  let historyStatus;
  const indexBar = el('progress', { max: 1, value: 0, 'aria-label': 'Résolutions de la bibliothèque locale prêtes pour BGE' }), indexText = el('span', { class: 'help' });
  const index = el('div', { class: 'row relais-model-progress' }, indexBar, indexText);
  const modelNotice = el('p', { class: 'help assistant-settings-status', role: 'status' });
  const meaningNotice = el('p', { class: 'help assistant-settings-status', role: 'status' });
  const rankingNotice = el('p', { class: 'help assistant-settings-status', role: 'status' });
  function notice(text, modelId = '', retry = false) {
    noticeId = modelId; noticeText = text; retryId = retry ? modelId : ''; drawNotice();
    if (text && rowNotices.get(modelId)?.other) otherModels.open = modelCatalogue.open = true;
  }
  function drawNotice() {
    modelNotice.textContent = ''; meaningNotice.textContent = ''; rankingNotice.textContent = '';
    for (const [id, row] of rowNotices) {
      row.message.textContent = id === noticeId ? noticeText : '';
      row.retry.hidden = id !== retryId || !!install;
      row.browserHelp.hidden = row.retry.hidden || isComponent(id);
      row.message.className = id === retryId ? 'notice warning' : 'help assistant-settings-status';
    }
    if (retryId && !isComponent(retryId)) modelCatalogue.open = true;
    if (!rowNotices.has(noticeId))
      (isMeaning(noticeId) ? meaningNotice : isRanking(noticeId) ? rankingNotice : modelNotice).textContent = noticeText;
  }
  const engineNote = el('p', { class: 'help' });
  const transferStatus = el('p', { class: 'help assistant-settings-status', role: 'status' });
  const stopTransfer = button('Interrompre la copie', () => call('relais.agent.transfer.cancel'));
  stopTransfer.hidden = true;
  // A button is already disabled while its own handler runs: the copy under way has a state of its own.
  let transferring = false;
  async function transfer(operation, args = {}, modelId = '', onProgress = null) {
    if (onProgress && (transferring || install)) throw new Error('Terminez le transfert en cours avant de créer le MasterPack.');
    if (transferring) return;
    if (install) { notice('Terminez ou interrompez le téléchargement en cours.'); return; }
    transferStatus.textContent = 'Sélection et vérification des fichiers…';
    transferring = importPack.disabled = master.disabled = true;
    const off = api.on('relais.agent.transfer.progress', event => {
      if (signal.aborted) return;
      onProgress?.(event.bytes);
      stopTransfer.hidden = false;
      transferStatus.textContent = gigabytes(event.bytes) + ' traités · vérification SHA-256 en cours…';
      if (modelId) notice(transferStatus.textContent, modelId);
    });
    try {
      const result = await call(operation, args);
      transferStatus.textContent = '';
      return result;
    } catch (error) {
      if (onProgress) { transferStatus.textContent = ''; throw error; }
      transferStatus.textContent = error.message || 'Copie interrompue.';
      if (modelId) notice(transferStatus.textContent, modelId);
    } finally {
      off?.();
      stopTransfer.hidden = true;
      transferring = importPack.disabled = master.disabled = false;
    }
  }
  const master = button('Créer un MasterPack…', async () => {
    if (!await confirm('Préparer une copie privée ?', 'La copie comprend l’application, les composants hors ligne et tous les modèles de conversation complets du catalogue. Les comptes, réglages personnels, tickets et conversations restent sur ce poste. Choisissez un disque avec assez de place et réservez la copie aux destinataires autorisés.', 'Choisir le dossier')) return;
    const result = await transfer('relais.agent.master');
    if (!result || result.cancelled || signal.aborted) return;
    transferStatus.textContent = 'MasterPack prêt · ' + result.name + ' · ' + result.modelCount + ' modèle(s) · ' + gigabytes(result.bytes) + '. Copiez le dossier entier.';
  }, { icon: 'folder', primary: true });
  master.dataset.setting = 'assistant-masterpack';
  const power = assistantPower(api, signal);
  power.control.hidden = !!(state.session?.testMode || state.session?.simulation);
  async function importModel(model = null) {
    if (model?.canAdopt && !await confirm('Utiliser les deux fichiers présents ?',
      'GLPI-Pilot vérifiera les deux empreintes SHA-256, puis renommera les fichiers nécessaires dans le même dossier et sélectionnera Qwen4. Aucun téléchargement ni écrasement.',
      'Vérifier et utiliser')) return;
    const imported = model?.canAdopt
      ? await transfer('relais.agent.adopt', { modelId: model.id }, model.id)
      : await transfer('relais.agent.import', {}, model?.id);
    if (!imported) return;
    if (signal.aborted || imported?.cancelled) return;
    const revision = installRevision;
    if (!await reread() || revision !== installRevision) return;
    notice(isMeaning(imported.modelId) ? MEANING_READY : isRanking(imported.modelId) ? RANKING_READY
      : (status?.models?.find(model => model.id === imported.modelId)?.name || 'Le modèle du pack') + ' est installé et utilisé.', imported.modelId);
  }
  const importPack = button('Importer un GGUF ou un ZIP…', () => importModel(),
    { icon: 'folder', title: 'Pour Qwen4 GSQ, sélectionnez ensemble les deux fichiers GGUF.' });
  importPack.dataset.setting = 'assistant-pack';
  const components = assistantComponents({ navigate: setting => navigate('settings', { section: 'assistant', setting }) });
  const catalogueTitle = el('summary', { text: 'Choisir ou gérer les modèles' });
  const modelCatalogue = el('details', { class: 'assistant-model-catalogue' }, catalogueTitle,
    engineNote, withMeaningField, modelList, legacyList);
  // Transfers stay visible even when the list is collapsed or the catalogue refreshes.
  const modelCard = mark(el('section', { class: 'card' },
    el('div', { class: 'card-heading' }, el('h2', { text: 'Assistant local' }),
      el('div', { class: 'toolbar assistant-transfers' }, power.control, importPack, master, stopTransfer)),
    transferStatus, modelSummary, modelNotice, modelCatalogue,
    el('p', { class: 'help', text: assistantRequirements }), components.node), 'assistant-model');
  const meaningCard = mark(card('BGE · Recherche par le sens',
    el('p', { class: 'help', text: 'La recherche par le sens complète les mots de votre question, y compris lorsque les tickets ou documents emploient d’autres termes. Elle sert aussi aux recherches menées par OpenCode. Les passages prêts sont utilisables immédiatement ; aucune question n’attend la fin de l’indexation.' }),
    meaningList, historyBge.element, index, meaningNotice), 'assistant-meaning');
  const rankingCard = mark(card('Reclassement des résultats',
    el('p', { class: 'help', text: 'Le reclasseur relit les souvenirs de conversation, les tickets et les documents locaux trouvés pour les ordonner selon la question. Avec la recherche par le sens, il retrouve aussi un incident décrit avec d’autres mots et écarte les tickets sans rapport. Il ajoute quelques secondes à une réponse.' }),
    rankingList,
    button('Essayer le reclasseur sur deux phrases fictives', async () => {
      rankingNotice.textContent = 'Diagnostic local en cours…';
      try { rankingNotice.textContent = (await api.call('relais.ranking.check', {}, { signal })).message; }
      catch (error) { rankingNotice.textContent = error.message || 'Diagnostic interrompu.'; }
    }),
    el('p', { class: 'help', text: 'Le reclassement est demandé à chaque question. La réponse précise si aucune source ne peut être classée ou si le moteur est indisponible.' }),
    rankingNotice), 'assistant-ranking');

  // ----- Source of a new conversation -----
  const saved = el('p', { class: 'help assistant-settings-status', role: 'status' });
  const remember = (name, control, value = () => control.value) => control.addEventListener('change', () => {
    savePreference(name, value()); saved.textContent = 'Préférence enregistrée sur ce poste.';
  });
  const source = select([{ value: 'auto', label: 'Automatique' }, { value: 'live', label: 'GLPI en direct' },
    { value: 'cache', label: 'Hors connexion · tickets et documents' }], readPreference('source'));
  const installation = select([], '');
  const sheets = el('input', { type: 'checkbox', checked: readPreference('sheets') === 'on' });
  remember('source', source); remember('installation', installation);
  remember('sheets', sheets, () => sheets.checked ? 'on' : 'off');
  const installationField = field('Installation GLPI des fiches conservées', installation);
  const libraryEmpty = el('div', { class: 'assistant-settings-empty', hidden: true },
    el('p', { class: 'help', text: 'Aucune fiche conservée sur ce poste. Les tickets résolus se collectent depuis Données.' }),
    toolbar(button('Ouvrir Données', () => navigate('data'), { icon: 'folder' })));
  const sourceCard = mark(card('Source des réponses',
    field('Source d’une nouvelle conversation', source, 'Automatique : GLPI en direct quand une session GLPI est ouverte, sinon les fiches conservées et les documents activés. La page Assistant change de source à tout moment.'),
    installationField, libraryEmpty,
    mark(field('Fiches intégrées', sheets, 'Des fiches générales fournies avec l’application (Windows, Microsoft 365, réseau, impression, GLPI…) complètent les tickets. La réponse dit quand elle s’en sert.'), 'assistant-sheets'),
    saved), 'assistant-source');

  // ----- Reasoning and engine -----
  const reasoning = select([{ value: 'fast', label: 'Rapide · recherche courte' }, { value: 'balanced', label: 'Équilibré · recherche standard' },
    { value: 'deep', label: 'Approfondi · recherche étendue' }], readPreference('reasoning'));
  const decision = select([{ value: 'auto', label: 'Automatique' }, { value: 'cpu', label: 'Processeur (CPU)' }, { value: 'npu', label: 'Intel NPU si disponible' }], readPreference('decision'));
  remember('reasoning', reasoning); remember('decision', decision);
  const hardware = el('div', { class: 'assistant-hardware' });
  let generationRead = 0;
  const generation = relaisGenerationControls({ choice: readGenerationPreference(), onChange: choice => {
    saveGenerationPreference(choice); saved.textContent = 'Préférence enregistrée sur ce poste.'; void readGeneration();
  } });
  async function readGeneration() {
    const revision = ++generationRead;
    try {
      const value = await call('relais.generation.status', { ...readGenerationPreference(), reasoning: readPreference('reasoning') });
      if (!signal.aborted && revision === generationRead) generation.update({ description: value.generation });
    } catch { /* The choices remain valid and the host validates them for each question. */ }
  }
  reasoning.addEventListener('change', () => { void readGeneration(); });
  const reasoningCard = mark(card('Raisonnement et calcul',
    field('Raisonnement', reasoning, 'La profondeur de recherche change selon le mode. OpenCode reste le pilote du modèle local, en direct et sur les fiches conservées. Le profil Utilisateur répond toujours en mode rapide.'),
    generation.node, field('Calcul du routeur d’intentions', decision, 'Le routeur classe chaque question avant la recherche.'), hardware), 'assistant-reasoning');

  // ----- Memory -----
  const memory = assistantMemoryPanel({ api, signal, onChange: drawComponents });
  const memoryCard = mark(card('Mémoire', memory.element), 'assistant-memory');
  // ----- The model's tool orchestrator, beside semantic retrieval -----
  const harness = relaisHarnessCard({ api, signal, onChange: value => { harnessStatus = value; drawComponents(); } });
  mark(harness.node, 'assistant-harness');
  const documents = relaisDocumentsCard({ api, signal, navigate: setting => navigate('settings', { section: 'assistant', setting }),
    onChange: value => { documentStatus = value; drawComponents(); } });
  const documentsAllowed = () => state?.session?.profile?.active !== 'user' && status?.profile?.active !== 'user';
  documents.node.hidden = !documentsAllowed();

  // ----- Test bench -----
  const benchHost = el('div', {}, el('p', { class: 'help', text: 'Chargement…' }));
  const benchCard = mark(card('Banc d’essai de l’assistant', benchHost), 'assistant-bench');

  function drawHardware() {
    const info = status?.hardware;
    hardware.replaceChildren(...(info ? [el('h3', { class: 'assistant-settings-sub', text: 'Matériel et moteur local' }), el('p', { class: 'help', text: info.summary }),
      ...(info.devices || []).map(device => el('p', { class: 'help', text: device })),
      el('p', { class: 'help', text: 'Moteur utilisé : ' + (info.backend || 'à déterminer au chargement du modèle') })] : []));
  }
  function drawSources() {
    const preferred = readPreference('installation');
    installation.replaceChildren(...installations.map(url => el('option', { value: url, text: hostOf(url), title: url, selected: url === preferred })));
    installationField.hidden = !installations.length; libraryEmpty.hidden = !!installations.length;
  }
  const isMeaning = id => !!id && id === status?.meaning?.id;
  const isRanking = id => !!id && id === status?.ranking?.id;
  const isComponent = id => isMeaning(id) || isRanking(id);
  const hasEngine = () => !!status?.engineInstalled || (status?.models || []).some(model => model.engineInstalled);
  function drawComponents() { components.update({ agent: status, history: historyStatus, harness: harnessStatus, documents: documentStatus, kbza: kbzaStatus, recall: readPreference('memory') === 'on' }); }
  // The host chooses the candidates. Keep the saved choice and any work in progress
  // visible without presenting them as recommendations, even on a later status read.
  function drawCatalogue(models, used, shortlist) {
    if (!shortlist) {
      modelList.replaceChildren(...models.map(model => modelRow(model, used)));
      if (Array.from(modelCatalogue.children).includes(shortlistNote))
        modelCatalogue.replaceChildren(catalogueTitle, engineNote, withMeaningField, modelList, legacyList);
      return models;
    }
    const remaining = new Map(models.map(model => [model.id, model]));
    const candidates = [];
    for (const id of shortlist) {
      if (!remaining.has(id)) continue;
      candidates.push(remaining.get(id));
      remaining.delete(id);
      if (candidates.length === 3) break;
    }
    const others = [...remaining.values()];
    const active = install?.modelId || retryId;
    const priority = model => model.id === active ? 0 : model.id === used?.id ? 1 : model.issue ? 2 : 3;
    others.sort((a, b) => priority(a) - priority(b));
    if (models.some(model => model.id === active)) modelCatalogue.open = true;
    if (remaining.has(active) || !catalogueRead && others.some(model => model.id === used?.id || model.issue)) otherModels.open = true;
    shortlistNote.replaceChildren(el('strong', { text: candidates.length ? 'À essayer sur ce poste. '
      : models.length ? 'Aucun modèle conseillé pour le moment. ' : 'Aucun modèle dans le catalogue. ' }),
      models.length ? 'La sélection tient compte de la mémoire du poste et du profil des modèles, sans classement de qualité. '
      + 'Lancez l’essai manuellement pour comparer les réponses et le temps d’attente sur vos questions.' : '');
    modelList.replaceChildren(...candidates.map(model => modelRow(model, used)));
    otherTitle.textContent = 'Autres modèles (' + others.length + ')';
    otherList.replaceChildren(...others.map(model => modelRow(model, used, true)));
    modelCatalogue.replaceChildren(catalogueTitle, engineNote, withMeaningField, shortlistNote,
      ...(candidates.length ? [modelList] : []), ...(others.length ? [otherModels] : []), legacyList);
    return candidates;
  }
  // One row per catalogue model. A model is downloaded from its own row, then becomes the working model.
  function drawModels() {
    drawHardware(); rowNotices.clear();
    const models = status?.models || [], meaning = status?.meaning;
    const used = selectedAssistantModel(status);
    const shortlist = Array.isArray(status?.modelShortlist) ? status.modelShortlist : null;
    if (status && !catalogueRead) modelCatalogue.open = !used;
    drawComponents();
    showInstall = null;
    const advised = drawCatalogue(models, used, shortlist).find(model => model.recommended);
    if (status) catalogueRead = true;
    // A preserved legacy selection has no catalogue card, so its name belongs in the summary.
    modelSummary.replaceChildren(...[status?.selectionNotice ? el('p', { class: 'notice warning', text: status.selectionNotice }) : null,
      used ? !shortlist && models.some(model => model.id === used.id) ? null : el('p', {}, el('strong', { text: 'Modèle utilisé : ' + used.name + '.' }))
        : el('p', {}, el('strong', { text: 'Aucun modèle installé n’est sélectionné.' })),
      advised && advised.id !== used?.id ? el('p', { class: 'help', text: advised.name + ' est conseillé selon la mémoire de ce poste.'
        + (advised.installed ? ' Il est déjà installé.' : '') }) : null,
      used && meaning && !meaning.installed ? el('p', { class: 'help', text: 'Sans BGE, la recherche dans les tickets et documents se fait avec les mots de la question.' }) : null].filter(Boolean));
    if (status?.version) {
      const diagnosis = 'GLPI-Pilot ' + status.version + ' · Windows x64 · ' + (used?.name || 'Modèle non sélectionné') + ' · BGE ' + (status.meaning?.installed ? 'installé' : 'absent')
        + ' · Reclasseur ' + (status.ranking?.installed ? 'installé' : 'absent');
      modelSummary.append(el('div', { class: 'assistant-row' }, el('small', { text: diagnosis }),
        button('Copier le diagnostic', async () => {
          try { await api.call('app.copy', { text: diagnosis }, { signal }); notice('Diagnostic copié, sans données personnelles.'); }
          catch (error) { notice(error.message); }
        })));
    }
    modelSummary.hidden = !modelSummary.childElementCount;
    engineNote.textContent = hasEngine() ? 'Les poids viennent de Hugging Face. Leur empreinte SHA-256 est vérifiée, puis ils servent hors connexion sur ce poste.'
      : 'Le pack moteur de l’assistant n’est pas installé : importez le pack LLM pour utiliser un modèle sur ce poste.';
    legacyList.hidden = !status?.legacyModels?.length;
    legacyList.replaceChildren(...(status?.legacyModels || []).map(model =>
      el('li', { class: 'relais-model' }, el('div', { class: 'row' },
        el('strong', { text: model.name }), badge('Ancienne version'),
        model.id === used?.id ? badge('Utilisé', 'success') : null, removeChatButton(model)))));
    withMeaningField.hidden = !offersMeaning() || models.every(model => model.installed) || isComponent(install?.modelId);
    meaningList.replaceChildren(...(meaning ? [modelRow(meaning, used)] : []));
    rankingList.replaceChildren(...(status?.ranking ? [modelRow(status.ranking, used)] : []));
    drawNotice();
    drawIndex();
  }
  const offersMeaning = () => !!status?.meaning && !status.meaning.installed && hasEngine();
  // What the search by meaning has read of the solved tickets of this workstation.
  function drawIndex() {
    const { ready = 0, total = 0, working = false } = status?.vectors || {}, done = ready >= total;
    index.hidden = !status?.meaning?.installed;
    indexBar.hidden = !total || done; indexBar.max = total || 1; indexBar.value = ready;
    const library = total ? formatNumber(ready) + ' / ' + formatNumber(total) + ' résolutions prêtes.'
      : 'Aucune résolution comptabilisée pour le moment.';
    indexText.textContent = ['Bibliothèque locale · index distinct des fiches synchronisées.', library,
      status?.vectors?.detail || (working && !done ? 'Préparation en cours.' : '')].filter(Boolean).join(' ');
    drawComponents();
  }
  function modelRow(model, used, other = false) {
    const current = used?.id === model.id, downloading = install?.modelId === model.id, meaning = isMeaning(model.id), ranking = isRanking(model.id);
    const size = gigabytes(model.downloadBytes || 0) + (model.installed ? ' sur le disque' : ' à télécharger');
    // A need that was never measured says so.
    const memory = model.memoryBytes ? ' · environ ' + formatNumber(model.memoryBytes / 2 ** 30, { maximumFractionDigits: 1 }) + ' Gio de mémoire vive'
      + (model.memoryEstimated ? ' (estimation)' : '') : '';
    // The Qwen release of the weights, then a warning for the models that take minutes per answer on a processor.
    const row = el('li', { class: 'relais-model' },
      el('div', { class: 'row' }, el('strong', { text: model.name }),
        model.generation ? badge(model.generation) : null, model.slow ? badge('Lent', 'warning') : null, model.trial ? badge('À l’essai', 'warning') : null,
        current ? badge('Utilisé', 'success') : model.installed ? badge('Installé') : null,
        !other && model.recommended ? badge('Conseillé pour ce poste', 'accent') : null,
        model.fit === 'tight' ? badge('Mémoire juste', 'warning') : model.fit === 'too-large' ? badge('Trop lourd pour ce poste', 'danger') : null),
      el('p', { class: 'help', text: [model.description, size + memory].filter(Boolean).join(' ') + '.' }),
      model.fitNote && (model.fit !== 'ok' || model.memoryShort) ? el('p', { class: 'help', text: model.fitNote }) : null,
      model.issue ? el('p', { class: 'notice warning', text: model.issue }) : null);
    if (downloading) {
      const bar = el('progress', { max: 1, value: 0, 'aria-label': 'Téléchargement de ' + model.name });
      const label = el('span', { class: 'help', role: 'status' });
      showInstall = () => {
        const received = install?.received || 0, total = install?.total || model.downloadBytes || 0;
        bar.max = total || 1; bar.value = Math.min(received, total || received);
        const amount = received < 5e7 ? formatNumber(received / 1e6, { maximumFractionDigits: 1 }) + ' Mo' : gigabytes(received);
        label.textContent = install?.message || (total && received >= total ? 'Vérification de l’empreinte SHA-256…'
          : received ? amount + (total ? ' sur ' + gigabytes(total) + ' · ' + formatNumber(received / total, { style: 'percent', maximumFractionDigits: 0 }) : '')
            : 'Préparation et vérification des fichiers…');
      };
      showInstall();
      row.append(el('div', { class: 'row relais-model-progress' }, bar, label,
        button('Actualiser l’état', () => checkInstall(model.id), { icon: 'refresh' }),
        button('Interrompre', () => call('relais.agent.install.cancel'), { attributes: { 'aria-label': 'Interrompre le téléchargement de ' + model.name } })));
    } else {
      const actions = [];
      if (model.fileCount === 2 && !model.installed)
        actions.push(button(model.canAdopt ? 'Vérifier et utiliser les deux fichiers' : 'Importer les deux GGUF…',
          () => importModel(model), { icon: 'folder', primary: true, disabled: !!install }));
      if (model.installed && !meaning && !ranking && !current)
        actions.push(button('Utiliser', () => useModel(model), { attributes: { 'aria-label': 'Utiliser ' + model.name } }));
      if (model.installed)
        actions.push(button('Vérifier / réparer', () => downloadModel(model), { icon: 'refresh', disabled: !!install,
          attributes: { 'aria-label': 'Vérifier ou réparer ' + model.name } }));
      else if (!model.canAdopt && (status.engineInstalled || model.engineInstalled)) {
        const label = model.issue ? 'Réparer' : 'Télécharger';
        actions.push(button(model.fileCount === 2 && model.issue ? 'Vérifier les fichiers à réparer…' : label + ' (' + gigabytes(model.downloadBytes || 0) + ')', () => downloadModel(model),
          { icon: 'download', primary: meaning ? !!used : !other && !!model.recommended, disabled: !!install,
            attributes: { 'aria-label': label + ' ' + model.name + ' (' + gigabytes(model.downloadBytes || 0) + ')' } }));
      }
      if (!meaning && !ranking && model.removable) actions.push(removeChatButton(model));
      if (ranking && model.removable)
        actions.push(button('Retirer', () => removeRanking(model), { danger: true, disabled: !!install,
          attributes: { 'aria-label': 'Retirer ' + model.name } }));
      if (actions.length) row.append(el('div', { class: 'row' }, ...actions));
    }
    if (!meaning && !ranking && !model.canAdopt) {
      const browser = [];
      for (let part = 0; part < (model.fileCount || 1); part++) {
        const label = model.fileCount === 2 ? (part ? 'Navigateur · 2/2 · table n-gram' : 'Navigateur · 1/2 · poids') : 'Télécharger via le navigateur';
        browser.push(button(label, async () => {
          try {
            await call('relais.agent.browser', { modelId: model.id, part });
            notice(model.fileCount === 2 ? 'Téléchargez les deux fichiers, puis sélectionnez-les ensemble dans « Importer un GGUF ou un ZIP ».'
              : 'Une fois le téléchargement terminé, choisissez « Importer un GGUF ou un ZIP ».', model.id);
          } catch (error) { if (!signal.aborted) notice(error.message || 'Impossible d’ouvrir le navigateur.', model.id); }
        }, { attributes: { 'aria-label': label + ' · ' + model.name } }));
      }
      row.append(toolbar(...browser));
    }
    const message = el('p', { class: 'help assistant-settings-status', role: 'status' });
    const browserHelp = el('p', { class: 'help', hidden: true, text: model.fileCount === 2
      ? 'Si le dépôt reste inaccessible depuis l’application, utilisez les deux boutons Navigateur de ce modèle puis importez les deux fichiers ensemble.'
      : 'Si le dépôt reste inaccessible depuis l’application, choisissez « Télécharger via le navigateur » sur cette ligne puis importez le fichier GGUF.' });
    const retry = button('Réessayer et reprendre les fichiers disponibles', () => downloadModel(model),
      { icon: 'refresh', attributes: { hidden: true, 'aria-label': 'Réessayer le téléchargement de ' + model.name } });
    rowNotices.set(model.id, { message, retry, browserHelp, other });
    row.append(message, browserHelp, retry);
    return row;
  }
  async function downloadModel(model) {
    if (preparing || install || signal.aborted) return;
    preparing = true;
    try { await prepareModel(model); }
    finally { preparing = false; }
  }
  async function prepareModel(model) {
    const caution = model.fit === 'too-large' && model.fitNote ? ' ' + model.fitNote : '';
    const both = !model.installed && !isComponent(model.id) && offersMeaning() && withMeaning.checked;
    const action = model.installed ? 'Vérifier' : model.issue ? 'Réparer' : 'Télécharger';
    let explanation = model.installed
      ? 'Le fichier présent est vérifié par son empreinte SHA-256. S’il est incomplet ou endommagé, les poids (' + gigabytes(model.downloadBytes || 0) + ') sont téléchargés de nouveau. L’opération se poursuit en arrière-plan.'
      : (model.description || '') + caution + ' Le téléchargement de ' + gigabytes(model.downloadBytes || 0)
        + (both ? ', puis celui de la recherche par le sens (' + gigabytes(status.meaning.downloadBytes || 0) + '), se poursuivent' : ' se poursuit') + ' en arrière-plan. Interrompu, il reprend où il s’est arrêté.';
    if (status?.version) {
      try {
        notice('Vérification locale des fichiers et de la place disponible…', model.id);
        const plan = await api.call('relais.install.plan', { modelId: model.id, withMeaning: both }, { signal });
        if (signal.aborted) return;
        const totals = 'À télécharger au plus ' + gigabytes(plan.required) + ' · ' + gigabytes(plan.available) + ' libres.';
        const parts = plan.files.map(f => f.name + ' — ' + (f.verified ? 'empreinte vérifiée, conservé' : f.remaining ? gigabytes(f.remaining) + ' à recevoir' : 'fichier à vérifier'));
        notice(totals, model.id);
        if (!plan.enough) { notice('Espace insuffisant. ' + totals, model.id); return; }
        explanation = [model.description, totals, ...parts, 'Les fichiers valides sont conservés. Une empreinte incorrecte peut imposer une nouvelle réception.'].filter(Boolean).join('\n');
      } catch (error) { if (!signal.aborted) notice(error.message || 'Vérification indisponible.', model.id, true); return; }
    }
    if (!await confirm(action + ' ' + (isMeaning(model.id) ? 'la recherche par le sens' : model.name) + ' ?', explanation, model.installed ? 'Vérifier / réparer' : action)) {
      if (!signal.aborted) notice('Installation annulée avant le démarrage.', model.id);
      return;
    }
    if (signal.aborted || install) return;
    // Send before rebuilding the catalogue. A terminal event may precede the acknowledgement.
    const revision = ++installRevision;
    install = { modelId: model.id, received: 0, total: model.downloadBytes || 0, state: 'downloading' };
    notice('Démarrage de ' + model.name + '… En attente de confirmation du moteur local.', model.id);
    try {
      const start = call('relais.agent.install', both ? { modelId: model.id, withMeaning: true } : { modelId: model.id });
      watchInstall();
      const ack = await start;
      if (signal.aborted || revision !== installRevision) return;
      if (!ack?.started || ack.modelId !== model.id) throw new Error(ack?.message || 'Démarrage non confirmé par le moteur local.');
    }
    catch (error) {
      if (signal.aborted || revision !== installRevision) return;
      install = null;
      watchInstall();
      notice(error?.message || 'Le téléchargement n’a pas démarré.', model.id, true); drawModels();
      return;
    }
    notice('Démarrage confirmé pour ' + model.name + (model.fileCount > 1 ? ' · ' + model.fileCount + ' fichiers' : '') + '.', model.id);
    drawModels(); watchInstall();
  }
  function watchInstall() {
    if (installCheck != null) clearTimeout(installCheck);
    installCheck = null;
    if (signal.aborted || !install || typeof setTimeout !== 'function') return;
    const id = install.modelId;
    installCheck = setTimeout(() => { installCheck = null; void checkInstall(id); }, 15000);
  }
  async function checkInstall(id) {
    if (signal.aborted || install?.modelId !== id) return;
    const revision = installRevision;
    try {
      const { install: job } = await call('relais.agent.install.status');
      if (signal.aborted || revision !== installRevision) return;
      if (!job) {
        if (preparing) { notice('La demande de démarrage attend toujours la réponse du moteur local.', id); return; }
        install = null;
        notice('Aucune installation active signalée. Vérifiez les fichiers ou reprenez le téléchargement.', id, true);
        drawModels(); return;
      }
      if (job.state !== 'downloading' || job.modelId !== id) { await installProgress(job); return; }
      install = job;
      if (showInstall) showInstall(); else drawModels();
    } catch (error) {
      if (!signal.aborted && revision === installRevision) notice(error?.message || 'Progression indisponible. Vérifiez à nouveau l’état.', id);
    } finally { if (!signal.aborted && revision === installRevision) watchInstall(); }
  }
  async function useModel(model) {
    await call('relais.agent.select', { modelId: model.id });
    const revision = installRevision;
    if (await reread() && revision === installRevision) notice(model.name + ' sert aux prochaines questions.', model.id);
  }
  function removeChatButton(model) {
    return button('Supprimer…', () => removeChat(model), { danger: true, disabled: !!install,
      attributes: { 'aria-label': 'Supprimer ' + model.name } });
  }
  async function removeChat(model) {
    if (install) return;
    let removed = false;
    try {
      const plan = await call('relais.model.removal.plan', { modelId: model.id });
      if (signal.aborted || plan.modelId !== model.id || !plan.confirmation) return;
      const size = plan.bytes >= 1e8 ? gigabytes(plan.bytes) : formatNumber(plan.bytes) + ' octets';
      const detail = plan.fileCount + (plan.fileCount > 1 ? ' fichiers' : ' fichier') + ' · ' + size + ' · ' + plan.locations.join(' et ') + '. ';
      const choice = plan.selected ? 'Ce modèle est utilisé. Un autre modèle installé prendra le relais si disponible. ' : '';
      if (!await confirm('Supprimer ' + plan.name + ' ?', detail + choice +
        'La suppression est définitive et inclut les téléchargements partiels de ce modèle. Les échanges et les autres modèles sont conservés.', 'Supprimer définitivement')) return;
      if (signal.aborted) return;
      notice('Suppression de ' + plan.name + '…', model.id);
      const result = await call('relais.model.remove', { modelId: plan.modelId, confirmation: plan.confirmation, confirmed: true });
      removed = result?.removed === true;
      if (!removed) throw new Error('Suppression non confirmée.');
      if (await reread()) {
        const used = selectedAssistantModel(status);
        notice('Suppression terminée · ' + plan.name + ' · ' + size + '. ' +
          (used ? 'Modèle actif · ' + used.name + '.' : 'Installez un modèle pour reprendre le chat.'));
      }
    } catch (error) {
      if (signal.aborted) return;
      if (!removed) { try { await reread(); } catch { /* Preserve the original diagnostic. */ } }
      if (!signal.aborted) notice(removed ? 'Modèle supprimé. Rouvrez les réglages pour actualiser la liste.' :
        error.message || 'Impossible de supprimer ce modèle.');
    }
  }
  async function removeRanking(model) {
    if (!await confirm('Retirer le reclasseur ?', 'La recherche continuera sans modèle tant que le reclasseur sera absent. Les souvenirs de conversation restent conservés.', 'Retirer')) return;
    const revision = ++installRevision;
    try {
      await call('relais.agent.remove', { modelId: model.id, confirmed: true });
      if (await reread() && revision === installRevision) notice('Le reclasseur a été retiré de ce poste.', model.id);
    } catch (error) {
      if (!signal.aborted && revision === installRevision) notice(error?.message || 'Le reclasseur n’a pas pu être retiré.', model.id);
    }
  }
  async function reread() {
    const read = ++statusRead, before = installRevision;
    let next;
    try { next = await call('relais.agent.status'); }
    catch (error) { if (signal.aborted || read !== statusRead) return false; throw error; }
    // A previous read can arrive after the next model has finished. It must not restore old weights or an old download.
    if (signal.aborted || read !== statusRead) return false;
    status = next;
    power.update(status.sleeping);
    void readGeneration();
    // The host may have taken its snapshot before a progress/terminal event that has already reached the page.
    if (before === installRevision) {
      install = status.install?.state === 'downloading' ? status.install : null;
      if (status.install?.state === 'failed' || status.install?.state === 'cancelled')
        notice(status.install.message || 'Le téléchargement s’est arrêté.', status.install.modelId, true);
      watchInstall();
    }
    drawModels();
    return true;
  }

  async function installProgress(event) {
    if (!event || signal.aborted) return;
    // The last report of an earlier download must not erase the one that is running now.
    if (event.state !== 'downloading' && install && install.modelId !== event.modelId) return;
    const revision = ++installRevision;
    if (event.state === 'downloading') {
      const started = install?.modelId !== event.modelId;
      install = event;
      watchInstall();
      if (started || !showInstall || event.received > 0 && noticeId === event.modelId && noticeText) notice('', event.modelId);
      if (started || !showInstall) drawModels(); else showInstall();
      return;
    }
    install = null; showInstall = null; watchInstall();
    const stopped = event.message || 'Le téléchargement s’est arrêté.';
    if (event.state !== 'installed') { notice(stopped, event.modelId, true); drawModels(); }
    else { notice('Installation terminée. Actualisation du catalogue…', event.modelId); drawModels(); }
    try {
      if (!await reread() || revision !== installRevision) return;
      // A chained download may already have started or failed in the snapshot, before its event arrives here.
      if (status.install && (status.install.modelId !== event.modelId || status.install.state !== event.state)) return;
      if (event.state !== 'installed') { notice(stopped, event.modelId, true); return; }
      notice(isMeaning(event.modelId) ? MEANING_READY : isRanking(event.modelId) ? RANKING_READY
        : (status.models?.find(model => model.id === event.modelId)?.name || 'Le modèle') + ' est installé. Il sert aux prochaines questions.', event.modelId);
    } catch (error) {
      if (!signal.aborted && revision === installRevision)
        notice(event.state === 'installed' ? error?.message || 'L’état des modèles n’a pas pu être relu.' : stopped, event.modelId, event.state !== 'installed');
    }
  }

  // Loaded once, when the section is first shown. A failure stays readable in the model card.
  const cuda = relaisCudaCard({ api, signal });
  let kbzaRead = 0;
  async function refreshKbza() {
    const current = ++kbzaRead;
    const value = await call('relais.kbza.status', { source: 'cache', installation: installation.value || '', rerank: true }).catch(() => ({ unreadable: true }));
    if (!signal.aborted && current === kbzaRead) { kbzaStatus = value; drawComponents(); }
  }
  const graphics = relaisGraphicsCard({ api, signal });
  function load() {
    loading ??= (async () => {
      void harness.load();
      void cuda.load();
      void graphics.load();
      offs.push(harness.dispose, cuda.dispose, watchTicketHistory({ api, state, signal }, ({ model, rates }) => {
        historyStatus = model;
        historyBge.update(model, rates);
        drawComponents();
      }), api.on('relais.vectors.progress', event => {
        if (!event || !status || signal.aborted) return;
        status.vectors = event; drawIndex();
      }), api.on('relais.agent.install.progress', installProgress), api.on('relais.power', event => {
        if (signal.aborted) return;
        power.update(event.sleeping);
        if (!event.sleeping) kbzaStatus = null;
        void reread().catch(error => notice(error.message));
      }));
      // Reading the ticket library can be slow. The model controls become available as soon as their own status arrives.
      const [, library] = await Promise.all([reread().catch(error => {
        modelSummary.replaceChildren(); notice(error.message || 'L’état des modèles n’a pas pu être lu.');
      }),
        call('library.relais.status').catch(() => ({ installations: [] }))]);
      if (signal.aborted) return;
      installations = library.installations || []; drawSources();
      documents.node.hidden = !documentsAllowed();
      if (documentsAllowed()) { offs.push(documents.dispose); void documents.load(); }
      void memory.load();
      offs.push(api.on('relais.kbza.stored', () => { void refreshKbza(); void memory.refreshKbza(); }));
      void refreshKbza();
      benchHost.replaceChildren(relaisBenchPanel({ api, signal, model: () => status?.modelId || status?.selectedId || '', reasoning: () => readPreference('reasoning'),
        generation: readGenerationPreference,
        applyProfile(next) {
          reasoning.value = next.reasoning;
          savePreference('reasoning', next.reasoning);
          const choice = { thinking:next.thinking, temperature:next.temperature ?? null };
          saveGenerationPreference(choice); generation.update({choice}); void readGeneration();
          saved.textContent = 'Réglages mis à jour sur ce poste. Le modèle sélectionné reste le même.';
        },
        sheets: () => readPreference('sheets') === 'on', documents: () => readPreference('documents') === 'on', rerank: () => true }));
      if (!status) return;
      // The tickets still to read are counted, and read, from now on.
      call('relais.warm', { useModel: false }).catch(() => {});
    })();
    return loading;
  }
  return { exportMaster: (options, progress) => transfer('relais.agent.master', options, '', progress),
    cards: [modelCard, meaningCard, rankingCard, harness.node, graphics.node, cuda.node, documents.node, sourceCard, reasoningCard, memoryCard, benchCard], load, dispose: () => { if (installCheck != null) clearTimeout(installCheck); documents.dispose(); offs.forEach(off => off?.()); } };
}
