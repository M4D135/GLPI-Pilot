'use strict';
// Execute the production settings module with an in-memory DOM and controlled host replies. This checks races in state,
// not layout, focus, or native WebView clicks: relais-ui.cjs covers those with Chromium. No browser or socket is needed.
// node --experimental-vm-modules tests/TicketResolutionChecks/relais-download-state.cjs [older-assistant-settings.js]
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const vm = require('node:vm');

class Element {
  constructor(tag, attrs = {}, ...children) { this.tag = tag; this.dataset = {}; this.children = []; this.listeners = new Map(); Object.assign(this, attrs); this.append(...children); }
  append(...children) { this.children.push(...children.flat(Infinity).filter(node => node !== null && node !== undefined && node !== false)); }
  replaceChildren(...children) { this.children = []; this.append(...children); }
  get childElementCount() { return this.children.filter(node => node instanceof Element).length; }
  get textContent() { return this.children.map(node => node instanceof Element ? node.textContent : String(node)).join(''); }
  set textContent(value) { this.children = [String(value ?? '')]; }
  addEventListener(name, fn) { this.listeners.set(name, fn); }
  setAttribute(name, value) { this[name] = value; }
}
const el = (tag, attrs, ...children) => { const node = new Element(tag, attrs, ...children); if (attrs?.text !== undefined) node.textContent = attrs.text; return node; };
const nodes = root => [root, ...root.children.flatMap(node => node instanceof Element ? nodes(node) : [])];
const button = (label, action, options = {}) => Object.assign(el('button', { disabled: !!options.disabled, ...options.attributes }, label), { action });
const settle = async () => { for (let turn = 0; turn < 12; turn++) await Promise.resolve(); };

(async () => {
  const context = vm.createContext({ URL, Intl, AbortController });
  const ui = { el, button, card: (title, ...children) => el('section', {}, el('h2', { text: title }), ...children),
    field: (label, control) => el('label', {}, label, control), select: () => el('select', {}), toolbar: (...children) => el('div', {}, ...children),
    badge: text => el('span', { class: 'badge', text }), confirm: async () => true,
    formatNumber: (value, options = {}) => new Intl.NumberFormat('fr-FR', options).format(value) };
  // Use the real selection helper and component rendering, while keeping only the DOM adapter synthetic.
  async function readPanel(file) {
    const panel = new vm.SourceTextModule(await fs.readFile(path.resolve(__dirname, '../../web/js/pages', file), 'utf8'), { context });
    await panel.link(async name => {
      if (name === '../ticket-history.js') return new vm.SyntheticModule(['historyBgeFigures'], function () { this.setExport('historyBgeFigures', () => ''); }, { context });
      assert.equal(name, '../ui.js', 'Unexpected component import: ' + name);
      return new vm.SyntheticModule(Object.keys(ui), function () { for (const [key, value] of Object.entries(ui)) this.setExport(key, value); }, { context });
    });
    await panel.evaluate();
    return panel.namespace;
  }
  const components = await readPanel('relais-components.js');
  const cuda = await readPanel('relais-cuda-settings.js');
  const graphics = await readPanel('relais-graphics-settings.js');
  const preferences = new vm.SourceTextModule(await fs.readFile(path.resolve(__dirname, '../../web/js/assistant-preferences.js'), 'utf8'), { context });
  await preferences.link(() => { throw new Error('Unexpected preference import.'); });
  await preferences.evaluate();
  const imports = { '../ui.js': ui, './relais-bench.js': { relaisBenchPanel: () => el('section', {}) },
    './assistant-memory.js': { assistantMemoryPanel: () => ({ element: el('section', {}), load() {} }) },
    './relais-components.js': components, './relais-cuda-settings.js': cuda, './relais-graphics-settings.js': graphics,
    './relais-harness-settings.js': { relaisHarnessCard: () => ({ node: el('section', {}), load() {}, dispose() {} }) },
    './relais-documents.js': { relaisDocumentsCard: () => ({ node: el('section', {}), load() {}, dispose() {} }) },
    './relais-generation.js': { relaisGenerationControls: () => ({ node: el('div', {}), update() {} }) },
    './relais-chat-context.js': { relaisChatContextCard: () => ({ node: el('section', {}), load() {} }) },
    '../assistant-preferences.js': preferences.namespace,
    '../ticket-history.js': { watchTicketHistory: () => () => {}, historyBgePanel: () => ({ element: el('section', {}), update() {} }) },
    './assistant-power.js': { assistantPower: () => ({ control: el('button', {}), update() {} }) } };
  const source = process.argv[2] || path.resolve(__dirname, '../../web/js/pages/assistant-settings.js');
  const module = new vm.SourceTextModule(await fs.readFile(source, 'utf8'), { context });
  await module.link(async name => {
    const exports = imports[name]; assert.ok(exports, 'Unexpected import: ' + name);
    return new vm.SyntheticModule(Object.keys(exports), function () { for (const [key, value] of Object.entries(exports)) this.setExport(key, value); }, { context });
  });
  await module.evaluate();
  const state = { engineInstalled: true, modelId: '2b', models: [
    { id: '2b', name: '2B', installed: false, downloadBytes: 1.3e9, issue: 'Fichier incomplet.' },
    { id: '4b', name: '4B', installed: false, downloadBytes: 2.7e9 }
  ], meaning: { id: 'sens', name: 'Recherche par le sens', installed: false, engineInstalled: true, downloadBytes: .44e9 },
    ranking: { id: 'bge-reranker-v2-m3', name: 'Reclasseur', installed: false, engineInstalled: true, downloadBytes: .635e9 },
    install: { modelId: '2b', state: 'downloading', received: 0, total: 1.3e9 } };
  const listeners = new Map(), pending = [], calls = [];
  let releaseLibrary, hold = false;
  const library = new Promise(resolve => { releaseLibrary = () => resolve({ installations: [] }); });
  const api = {
    on(name, fn) { listeners.set(name, fn); return () => listeners.delete(name); },
    async call(op, args = {}) {
      calls.push({ op, args });
      if (op === 'library.relais.status') return library;
      if (op === 'relais.agent.status') { const snapshot = structuredClone(state); return hold ? new Promise(resolve => pending.push(() => resolve(snapshot))) : snapshot; }
      if (op === 'relais.agent.remove') { state.ranking.installed = false; state.ranking.issue = ''; state.ranking.removable = false; return { removed: true }; }
      return op === 'relais.agent.install' ? { started: true, modelId: args.modelId } : {};
    }
  };
  const controller = new AbortController();
  const panel = module.namespace.createAssistantSettings({ api, signal: controller.signal, navigate() {}, state: { session: {} } });
  const card = el('div', {}, ...panel.cards), all = () => nodes(card);
  const findButton = label => all().find(node => node.tag === 'button' && node['aria-label'] === label);
  const inUse = () => all().filter(node => node.class === 'badge' && node.textContent === 'Utilisé').length;
  const report = (stage, id, message = '') => {
    const model = id === 'sens' ? state.meaning : id === state.ranking.id ? state.ranking : state.models.find(item => item.id === id);
    state.install = { state: stage, modelId: id, received: stage === 'installed' ? model.downloadBytes : 0, total: model.downloadBytes, message };
    if (stage === 'installed') { model.installed = true; model.issue = ''; if (id === state.ranking.id) model.removable = true; if (id !== 'sens' && id !== state.ranking.id) state.modelId = id; }
    void listeners.get('relais.agent.install.progress')(structuredClone(state.install));
  };
  const loaded = panel.load(); await settle();
  report('failed', '2b', 'Connexion refusée.'); releaseLibrary(); await loaded; await settle();
  assert.equal(findButton('Télécharger 4B (2,7 Go)')?.disabled, false, 'A terminal event during library loading must not restore a ghost download.');
  assert.equal(inUse(), 0, 'An uninstalled selected ID must not be presented as installed.');
  assert.ok(card.textContent.includes('Connexion refusée.'));
  await findButton('Réparer 2B (1,3 Go)').action();
  assert.equal(JSON.stringify(calls.at(-1)), JSON.stringify({ op: 'relais.agent.install', args: { modelId: '2b', withMeaning: true } }));
  report('installed', '2b'); await settle();
  await findButton('Vérifier ou réparer 2B').action();
  assert.equal(JSON.stringify(calls.at(-1).args), JSON.stringify({ modelId: '2b' }), 'Verification must not start an unrelated semantic-model download.');
  state.models[0].installed = false; state.models[0].issue = 'Empreinte invalide.';
  report('failed', '2b', 'Le remplacement est indisponible.'); await settle();
  assert.ok(findButton('Réparer 2B (1,3 Go)')); assert.equal(inUse(), 0);
  assert.ok(card.textContent.includes('Le remplacement est indisponible.'));
  hold = true;
  report('installed', '2b'); report('downloading', 'sens'); report('failed', 'sens', 'Recherche par le sens interrompue.');
  pending.pop()(); await settle(); pending.shift()(); await settle();
  assert.equal(findButton('Télécharger Recherche par le sens (0,4 Go)')?.disabled, false);
  assert.ok(card.textContent.includes('Recherche par le sens interrompue.'), 'The older success must not erase the next download’s failure.');
  assert.ok(panel.cards.find(node => node.dataset.setting === 'assistant-meaning').textContent.includes('Recherche par le sens interrompue.'), 'A semantic-download failure belongs to the BGE card.');
  assert.ok(!panel.cards.find(node => node.dataset.setting === 'assistant-model').textContent.includes('Recherche par le sens interrompue.'), 'A semantic-download failure must not look like a model failure.');
  report('installed', '2b'); report('installed', 'sens');
  pending.pop()(); await settle(); pending.shift()(); await settle();
  assert.ok(findButton('Vérifier ou réparer Recherche par le sens'), 'An older read must not undo the newer installed state.');
  assert.equal(findButton('Télécharger Recherche par le sens (0,4 Go)'), undefined);
  assert.equal(inUse(), 1);
  // A new click is newer than an old status snapshot, even before its first host progress event arrives.
  report('installed', '2b');
  await findButton('Télécharger 4B (2,7 Go)').action();
  pending.shift()(); await settle();
  assert.ok(all().some(node => node.tag === 'progress' && node['aria-label'] === 'Téléchargement de 4B'),
    'An older reread must not erase a newly accepted click before its first host event.');
  assert.equal(findButton('Vérifier ou réparer 2B')?.disabled, true);
  controller.abort(); panel.dispose();
  // A background event can even arrive before the first status response. Rendering must tolerate the still-empty catalogue.
  state.models[0].installed = false; state.models[0].issue = 'Fichier incomplet.';
  state.install = { modelId: '2b', state: 'downloading', received: 0, total: 1.3e9 };
  const nextController = new AbortController();
  const nextPanel = module.namespace.createAssistantSettings({ api, signal: nextController.signal, navigate() {}, state: { session: {} } });
  const nextLoaded = nextPanel.load(); await settle();
  report('failed', '2b', 'Échec avant la première réponse.');
  pending.pop()(); await settle(); pending.shift()(); await nextLoaded; await settle();
  const laterCard = el('div', {}, ...nextPanel.cards), later = nodes(laterCard);
  assert.ok(laterCard.textContent.includes('Échec avant la première réponse.'));
  assert.equal(later.find(node => node['aria-label'] === 'Réparer 2B (1,3 Go)')?.disabled, false);
  assert.equal(later.filter(node => node.class === 'badge' && node.textContent === 'Utilisé').length, 0);
  nextController.abort(); nextPanel.dispose();

  hold = false; state.install = null; state.meaning.installed = false;
  const rankController = new AbortController();
  const rankPanel = module.namespace.createAssistantSettings({ api, signal: rankController.signal, navigate() {}, state: { session: {} } });
  await rankPanel.load(); await settle();
  const rankCard = rankPanel.cards.find(node => node.dataset.setting === 'assistant-ranking');
  const rankNodes = () => nodes(rankCard);
  const rankButton = label => rankNodes().find(node => node.tag === 'button' && node['aria-label'] === label);
  // Since 5.9.8 the ranker is asked at every question: its card offers no switch.
  assert.ok(!rankNodes().some(node => node.tag === 'input' && node.type === 'checkbox'), 'Conversation ranking has no switch: it is asked at every question.');
  assert.ok(rankCard.textContent.includes('Le reclassement est demandé à chaque question.'));
  await rankButton('Télécharger Reclasseur (0,6 Go)').action();
  assert.equal(JSON.stringify(calls.at(-1)), JSON.stringify({ op: 'relais.agent.install', args: { modelId: state.ranking.id } }),
    'Ranker installation must not chain BGE or select a chat model.');
  const previousModel = state.modelId;
  report('installed', state.ranking.id); await settle();
  assert.equal(state.modelId, previousModel);
  assert.equal(rankButton('Utiliser Reclasseur'), undefined);
  await rankButton('Vérifier ou réparer Reclasseur').action();
  assert.equal(JSON.stringify(calls.at(-1).args), JSON.stringify({ modelId: state.ranking.id }));
  report('failed', state.ranking.id, 'Vérification du reclasseur interrompue.'); await settle();
  assert.ok(rankCard.textContent.includes('Vérification du reclasseur interrompue.'));
  assert.ok(!rankPanel.cards.find(node => node.dataset.setting === 'assistant-model').textContent.includes('Vérification du reclasseur interrompue.'));
  await rankButton('Retirer Reclasseur').action();
  assert.equal(JSON.stringify(calls.findLast(call => call.op === 'relais.agent.remove').args), JSON.stringify({ modelId: state.ranking.id, confirmed: true }));
  assert.ok(rankButton('Télécharger Reclasseur (0,6 Go)'));
  assert.ok(rankCard.textContent.includes('Le reclasseur a été retiré de ce poste.'));
  assert.equal(state.modelId, previousModel);
  rankController.abort(); rankPanel.dispose();
  state.ranking.removable = true;
  const reopenedController = new AbortController();
  const reopened = module.namespace.createAssistantSettings({ api, signal: reopenedController.signal, navigate() {}, state: { session: {} } });
  await reopened.load(); await settle();
  const reopenedRank = reopened.cards.find(node => node.dataset.setting === 'assistant-ranking');
  assert.ok(!nodes(reopenedRank).some(node => node.tag === 'input' && node.type === 'checkbox'), 'Conversation ranking has no switch: it is asked at every question.');
  assert.ok(reopenedRank.textContent.includes('Le reclassement est demandé à chaque question.'));
  const removePartial = nodes(reopenedRank).find(node => node['aria-label'] === 'Retirer Reclasseur');
  assert.ok(removePartial, 'Interrupted ranker weights must remain removable after reopening settings.');
  await removePartial.action();
  assert.equal(state.ranking.removable, false);
  reopenedController.abort(); reopened.dispose();
  preferences.namespace.savePreference('source', 'invalid');
  assert.equal(preferences.namespace.readPreference('source'), 'auto', 'An unknown saved preference must fall back to the documented default.');

  const currentModels = [
    { id: 'qwen3.8-4b-distill', name: 'Qwen3.8-4B distillé', installed: false, recommended: true },
    { id: 'qwen3.8-9b-distill', name: 'Qwen3.8-9B distillé', installed: false },
    { id: 'qwen4-35b-a3b', name: 'Qwen4-35B-A3B', installed: false }
  ];
  const legacy = { id: 'qwen3.5-2b', name: 'Qwen3.5-2B · Q4_K_M', installed: true };
  const migration = 'Votre ancien modèle est conservé et reste utilisable. Choisissez l’un des trois modèles du catalogue pour le remplacer.';
  for (const installed of [true, false]) {
    const snapshot = { engineInstalled: true, modelId: legacy.id, selectedId: legacy.id,
      selectedModel: { ...legacy, installed }, models: currentModels, selectionNotice: installed ? migration : '' };
    const checkController = new AbortController();
    const checkPanel = module.namespace.createAssistantSettings({
      api: { on: () => () => {}, call: async operation => operation === 'relais.agent.status' ? snapshot
        : operation === 'library.relais.status' ? { installations: [] } : {} },
      signal: checkController.signal, navigate() {}, state: { session: {} }
    });
    await checkPanel.load(); await settle();
    const local = checkPanel.cards.find(node => node.dataset.setting === 'assistant-model');
    assert.equal(nodes(local).filter(node => node.tag === 'details').length, 1, 'Un ancien hôte conserve son catalogue à plat.');
    const rows = nodes(local).filter(node => node.tag === 'li' && node.class === 'relais-model');
    assert.equal(rows.length, 3, 'A selected legacy model must not add a fourth catalogue card.');
    assert.ok(rows.every(row => !row.textContent.includes(legacy.name)), 'The legacy selection belongs to the summary, outside the offered models.');
    if (installed) {
      assert.ok(local.textContent.includes('Modèle utilisé : ' + legacy.name + '.') && local.textContent.includes(migration),
        'Settings must name the installed legacy selection and retain its migration notice.');
      assert.ok(!local.textContent.includes('Aucun modèle installé n’est sélectionné.'), 'Legacy weights must not be announced as absent.');
    } else {
      assert.ok(local.textContent.includes('Aucun modèle installé n’est sélectionné.') && !local.textContent.includes('Modèle utilisé : ' + legacy.name),
        'An uninstalled selected-model snapshot must not be announced as an installed legacy model.');
    }
    assert.ok(local.textContent.includes('est conseillé selon la mémoire de ce poste.')
      && !local.textContent.includes('répond mieux') && !local.textContent.includes('plus capable'),
      'The model recommendation must describe memory suitability without claiming measured response quality.');
    checkController.abort(); checkPanel.dispose();
  }

  // Exercise actual rows, progress callbacks and status refreshes rather than a second implementation of the shortlist.
  const groupedController = new AbortController();
  const beforeCatalogue = calls.length;
  state.models = [
    { id: 'mini', name: 'Mini', recommended: true, memoryBytes: 3 * 2 ** 30, memoryEstimated: true },
    { id: 'extra', name: 'Extra', trial: true, installed: true, removable: true },
    { id: 'light', name: 'Léger' }, { id: 'compact', name: 'Compact' },
    { id: 'usual', name: 'Habituel', installed: true },
    { id: 'parts', name: 'Deux fichiers', issue: 'Fichier manquant.', fileCount: 2, downloadBytes: 1e9 }
  ];
  state.modelId = 'usual';
  state.modelShortlist = ['inconnu', 'compact', 'mini', 'compact', 'light', 'extra'];
  const grouped = module.namespace.createAssistantSettings({ api, signal: groupedController.signal, navigate() {}, state: { session: {} } });
  await grouped.load(); await settle();
  const local = grouped.cards.find(node => node.dataset.setting === 'assistant-model');
  const catalogue = nodes(local).find(node => node.class === 'assistant-model-catalogue');
  const others = () => catalogue.children.find(node => node.tag === 'details');
  const rows = root => nodes(root).filter(node => node.tag === 'li' && node.class === 'relais-model');
  const names = root => rows(root).map(row => nodes(row).find(node => node.tag === 'strong').textContent);
  const control = label => nodes(local).find(node => node['aria-label'] === label);
  const refresh = async () => { listeners.get('relais.power')({ sleeping: false }); await settle(); };
  assert.deepEqual(names(catalogue), ['Compact', 'Mini', 'Léger', 'Habituel', 'Deux fichiers', 'Extra']);
  assert.equal(others().children[0].textContent, 'Autres modèles (3)');
  assert.equal(others().open, true, 'Le modèle utilisé apparaît en tête du détail.');
  assert.equal(catalogue.open, false, 'La fiche au repos conserve son état replié.');
  assert.match(local.textContent, /Modèle utilisé : Habituel/);
  assert.match(catalogue.textContent, /mémoire du poste.*profil.*sans classement de qualité.*manuellement/);
  assert.match(catalogue.textContent, /3 Gio de mémoire vive \(estimation\)/);
  assert.ok(control('Utiliser Extra') && control('Supprimer Extra') && control('Vérifier ou réparer Habituel'));
  assert.ok(control('Navigateur · 1/2 · poids · Deux fichiers') && control('Navigateur · 2/2 · table n-gram · Deux fichiers'));
  assert.ok(!calls.slice(beforeCatalogue).some(call => /install|select|bench|browser/.test(call.op)), 'La lecture du catalogue ne lance aucune opération sur un modèle.');

  others().open = false;
  report('downloading', 'parts'); await settle();
  assert.ok(catalogue.open && others().open);
  assert.equal(names(others())[0], 'Deux fichiers');
  const progress = control('Téléchargement de Deux fichiers');
  await listeners.get('relais.agent.install.progress')({ ...state.install, received: 12345 });
  assert.equal(progress.value, 12345);
  assert.equal(control('Téléchargement de Deux fichiers'), progress);
  assert.ok(control('Interrompre le téléchargement de Deux fichiers'));
  catalogue.open = others().open = false;
  report('failed', 'parts', 'Échec de la vérification des deux fichiers.'); await settle();
  assert.ok(catalogue.open && others().open, 'Un échec doit rouvrir les deux niveaux du catalogue.');
  assert.match(rows(others())[0].textContent, /Échec de la vérification/);
  const retry = control('Réessayer le téléchargement de Deux fichiers');
  assert.equal(retry.hidden, false);
  await retry.action();
  assert.equal(calls.at(-1).op, 'relais.agent.install');
  assert.equal(calls.at(-1).args.modelId, 'parts');
  assert.equal(calls.at(-1).args.withMeaning, true);
  assert.ok(control('Téléchargement de Deux fichiers'));
  report('installed', 'parts'); await settle();
  assert.match(local.textContent, /Modèle utilisé : Deux fichiers/);
  assert.equal(names(catalogue).length, state.models.length);
  assert.equal(nodes(local).filter(node => node.textContent === 'Utilisé').length, 1);
  assert.ok(!calls.slice(beforeCatalogue).some(call => call.op === 'relais.agent.select'));

  catalogue.open = others().open = false;
  state.install = null;
  await refresh();
  assert.ok(!catalogue.open && !others().open, 'Une ancienne notification ne doit pas rouvrir le catalogue.');
  state.modelShortlist = [];
  state.version = 'test';
  await refresh();
  assert.match(catalogue.textContent, /Aucun modèle conseillé/);
  assert.doesNotMatch(local.textContent, /Conseillé pour ce poste|est conseillé selon/);
  assert.equal(names(others()).length, state.models.length);
  assert.equal(others().children[0].textContent, 'Autres modèles (6)');
  assert.ok(nodes(local).some(node => node.textContent === 'Copier le diagnostic'));
  state.models = state.models.slice(0, 2);
  state.modelShortlist = ['extra', 'mini'];
  await refresh();
  assert.deepEqual(names(catalogue), ['Extra', 'Mini']);
  assert.equal(others(), undefined, 'Le détail vide ne doit pas être proposé.');
  state.models = []; state.modelShortlist = [];
  await refresh();
  assert.equal(names(catalogue).length, 0);
  assert.equal(others(), undefined);
  assert.match(catalogue.textContent, /Aucun modèle dans le catalogue/);
  groupedController.abort(); grouped.dispose();
  console.log('PASS Catalogue assistant : sélection, choix conservé, progression, échec, reprise et listes vides.');
  let cudaEvent, cudaStatus = { available: true, installed: false, enabled: false, last: 'Aucun moteur observé.' };
  const cudaCalls = [];
  const cudaPanel = cuda.relaisCudaCard({ signal: new AbortController().signal, api: {
    on(name, callback) { assert.equal(name, 'relais.cuda.changed'); cudaEvent = callback; return () => {}; },
    async call(op, options) {
      cudaCalls.push(op);
      if (op === 'relais.cuda.install') cudaStatus = { ...cudaStatus, downloading: true };
      if (op === 'relais.cuda.enable') cudaStatus = { ...cudaStatus, enabled: options.on };
      return { ...cudaStatus };
    }
  } });
  // This panel has its own lifecycle, independent from the model download.
  await cudaPanel.load();
  const cudaButton = label => nodes(cudaPanel.node).find(n => n.tag === 'button' && n.textContent === label);
  assert.deepEqual(cudaCalls, ['relais.cuda.status']);
  await cudaButton('Télécharger (662 Mo)').action();
  assert.ok(cudaButton('Interrompre'));
  cudaEvent(cudaStatus = { available: true, installed: true, removable: true, enabled: false });
  await cudaButton('Essayer CUDA0').action();
  assert.ok(cudaButton('Revenir au processeur'));
  cudaEvent({ ...cudaStatus, installed: false, last: 'Installation à réparer.' });
  assert.ok(cudaButton('Revenir au processeur'), 'CPU remains selectable with a broken install');
  await cudaButton('Revenir au processeur').action();
  cudaEvent({ available: false });
  assert.equal(cudaPanel.node.hidden, true);
  cudaPanel.dispose();
  let chip = { available: true, use: 'auto', active: false, cause: '' };
  const chipCalls = [];
  const chipPanel = graphics.relaisGraphicsCard({ signal: new AbortController().signal, api: {
    async call(op, args) { chipCalls.push(op); if (op === 'relais.graphics.use') chip = { ...chip, use: args.use }; return { ...chip }; } } });
  const chipText = () => nodes(chipPanel.node).find(n => n.attributes?.role === 'status' || n.role === 'status').textContent;
  await chipPanel.load();
  assert.equal(chipPanel.node.hidden, false);
  assert.match(chipText(), /prochaine question/);
  chip = { ...chip, cause: 'La puce graphique s’est arrêtée.' }; await chipPanel.load();
  assert.match(chipText(), /processeur a pris le relais/);
  chip = { ...chip, active: true }; await chipPanel.load();
  assert.match(chipText(), /en service/);
  chip = { ...chip, available: false }; await chipPanel.load();
  assert.equal(chipPanel.node.hidden, true);
  assert.ok(chipCalls.every(op => op === 'relais.graphics.status'), 'Reading the state changes nothing.');
  console.log('PASS Graphics settings: hidden without the library, the processor named after a stop, no change on load.');
  console.log('PASS CUDA settings: no automatic download, explicit activation, interruption, repair and CPU selection.');
  console.log('PASS Download state: slow library, events before status, damaged-file repair, installed-model verification, out-of-order reads and preserved legacy selections.');
})().catch(error => { console.error(error); process.exitCode = 1; });
