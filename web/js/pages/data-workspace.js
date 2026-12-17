import { replaceChildren, el, button, card, toolbar, empty, badge, form, table, dialog, input, select, field, formatNumber, formatDate, icon, extractionStatus, isSimulation, isFileSource, fileSourceDetailHelp } from '../ui.js';
import { importLocalTestFile } from '../local-file-test.js';
import { navigationVisible } from '../navigation.js';
import { createWorkspacePanels } from '../workspace-panels.js';
import { renderSources, browserOptions } from './foundation.js';
import { renderQuality, renderMapping } from './records.js';
import { renderObjectArchive } from './object-archive.js';
import { renderLibrary } from './library.js';
import { renderLibraryCollection } from './library-collection.js';
import { renderEnrichment } from './workplace-day.js';
import { sourceCacheCard } from '../source-cache.js';
import { ticketHistoryPanel } from '../ticket-history.js';
import { renderSharedRecords } from '../shared-records.js';
import { openGroupedCollection } from '../grouped-collection.js';

export async function renderDataWorkspace(ctx) {
  const { root, api, signal, state, notify, navigate } = ctx;
  const panels = createWorkspacePanels(ctx), simulation = isSimulation(state.session), demo = simulation && state.session.demo;
  const call = (operation, args = {}) => api.call(operation, args, { signal });
  root.classList.add('data-workspace'); root.dataset.workspace = 'data';
  let revision = state.session.revision;
  const selectedSource = state.settings.sources.find(item => item.id === state.settings.activeSourceId);
  const receipt = extractionStatus(state.session);
  const historyLoaded = state.session.provenance?.method === 'ticket-history-index';
  const hero = el('section', { class: 'hero workspace-intro data-intro' }, el('div', {},
    el('h2', { text: simulation ? demo ? 'Sources de démonstration' : 'Fichier en simulation' : 'Sources de données' }),
    state.session.loaded ? el('div', { class: 'data-current-origin', 'data-current-origin': 'true' }, el('span', { text: 'Relevé affiché :' }), badge(receipt.label, receipt.tone), el('span', { text: `${formatNumber(state.session.rows)} lignes · ${formatDate(state.session.date)}` })) : null),
    el('div', { class: 'hero-icon', 'aria-hidden': 'true' }, icon('download')));
  if (state.session.loaded && Number.isSafeInteger(state.session.quality?.sourceRows)) {
    const received = state.session.quality.sourceRows, loaded = state.session.rows;
    hero.querySelector('.data-current-origin')?.append(el('span', { text: `${formatNumber(received)} lignes reçues · ${formatNumber(loaded)} chargées${received > loaded && loaded === state.settings.maxRows ? ' · limite configurée atteinte' : ''}` }));
    if (historyLoaded && Number.isSafeInteger(state.session.expectedTotal)) {
      const verified = state.session.quality.finalTotalVerified === true && state.session.complete && loaded === state.session.expectedTotal;
      hero.querySelector('.data-current-origin')?.append(badge(`Historique tous statuts · ${formatNumber(loaded)} / ${formatNumber(state.session.expectedTotal)}${verified ? ' vérifiés' : ' · à vérifier'}`, verified ? 'success' : 'warning'));
    }
  }
  const current = el('section', { class: 'workspace-data-source' }, el('div', {},
    el('p', { class: 'workspace-eyebrow', text: simulation ? 'SOURCE DE SIMULATION' : 'SOURCE ACTIVE' }),
    el('h3', { text: state.session.loaded ? state.session.title || selectedSource?.name || 'Relevé chargé' : selectedSource?.name || 'Aucune liste chargée' }),
    el('p', { class: 'help', text: state.session.loaded ? `${formatDate(state.session.date)} · ${receipt.receipt}` : 'Lancez une collecte GLPI ci-dessus, ou importez un fichier.' })),
    toolbar(state.session.loaded ? button('Voir les tickets', () => navigate('records'), { icon: 'ticket' }) : null,
      state.session.loaded ? button('Lire le pilotage', () => navigate('pilot'), { icon: 'chart' }) : null));
  const grid = el('div', { class: 'workspace-acquisition-grid', 'aria-label': 'Choisir comment actualiser les données' });
  root.append(hero, grid);
  const source = select([{ value: '', label: 'Configuration courante' }, ...state.settings.sources.map(item => ({ value: item.id, label: item.name }))], state.settings.activeSourceId);
  source.addEventListener('change', async () => { if (source.value) { await call('sources.select', { id: source.value, revision }); await ctx.refresh(); } });
  const connection = form([
    { key: 'portalUrl', label: simulation ? 'Adresse de la source simulée' : 'Adresse de la recherche GLPI', required: true, help: simulation ? demo ? 'La collecte utilise le scénario fictif, sans connexion à un portail réel.' : 'La collecte réutilise les lignes du fichier chargé, sans connexion à un portail réel.' : 'Adresse complète de la recherche GLPI, filtres compris.' },
    { key: 'browserChannel', label: 'Navigateur', type: 'select', options: browserOptions(state) },
    { key: 'autoMode', label: 'Collecte', type: 'select', options: [{ value: 'native', label: 'Export natif GLPI' }, { value: 'pagination', label: 'Tableau et pagination' }] },
    { key: 'columnPreparationMode', label: 'Colonnes avant la collecte', type: 'select', value: 'supervision', options: [{ value: 'supervision', label: 'Colonnes utiles à ma configuration' }, { value: 'current', label: 'Vue actuelle' }, { value: 'all', label: 'Toutes les colonnes proposées par GLPI' }], help: simulation ? 'La simulation conserve les colonnes du scénario.' : 'Par défaut, GLPI Pilot ajoute les champs opérationnels associés dans la configuration. Les champs Description et Solution sont demandés si la configuration les utilise. Colonnes présentes et filtres conservés. Si la commande est indisponible, la collecte garde la vue actuelle et le signale.' }
  ], { ...state.settings, portalUrl: simulation ? state.settings.portalUrl || 'https://simulation.glpi.local/front/ticket.php' : state.settings.portalUrl });
  const savedSettings = result => { revision = result.revision; };
  const saveConnection = async () => { const result = await call('settings.save', { revision, settings: { ...state.settings, ...connection.read() } }); savedSettings(result); connection.markSaved(); };
  const prepareConnection = async () => { if (connection.element.pilotHasUnsavedChanges()) await saveConnection(); };
  const manageSearches = async () => { await prepareConnection(); await openTool('sources'); };
  const stopSettings = api.on('settings.changed', updated => {
    // A saved-search panel can change the selected recipe. Refresh clean fields
    // in place; a locally edited connection keeps its revision and stale guard.
    if (signal.aborted || connection.element.pilotHasUnsavedChanges()) return;
    revision = updated.revision;
    for (const key of ['portalUrl', 'browserChannel', 'autoMode', 'columnPreparationMode']) connection.controls.get(key).control.value = updated.settings[key];
    connection.markSaved();
    replaceChildren(source, ...[{ value: '', label: 'Configuration courante' }, ...updated.settings.sources.map(item => ({ value: item.id, label: item.name }))]
      .map(item => el('option', { value: item.value, text: item.label })));
    source.value = updated.settings.activeSourceId;
  });
  const stopSession = api.on('session.changed', updated => {
    // A completed background collection advances only the observation. A clean
    // connection form can follow that revision without replaying a save; edits
    // keep their original revision so an obsolete draft still cannot overwrite.
    if (!signal.aborted && !connection.element.pilotHasUnsavedChanges()) revision = updated.revision;
  });
  signal.addEventListener('abort', () => { stopSettings(); stopSession(); }, { once: true });
  const prepareHistory = async focus => {
    await prepareConnection();
    await openTool('collection', { fullHistory: true, focus });
  };
  const localOnly = isFileSource(state.session) || state.session.cachedSource || state.session.historical;
  const live = card(simulation ? 'Collecter dans la simulation' : 'GLPI en direct', field('Recherche mémorisée', source), connection.element,
    toolbar(button(simulation ? 'Collecter la simulation' : 'Exporter la recherche affichée', async () => {
      // Retrying replaces this card's previous failure, without clearing the journal or other alerts.
      for (const notice of live.querySelectorAll(':scope > .notice.danger[role="alert"]')) notice.remove();
      await saveConnection(); await call('collect.run', { displayedSearch: true, explicitExport: true }); await ctx.refresh();
    }, { primary: simulation, icon: 'download' }),
      simulation ? null : button('Ouvrir GLPI complet', async () => { await prepareConnection(); await call('collect.connect'); }, { icon: 'arrow' })),
    el('p', { class: 'help data-connection-help', text: simulation ? 'Connexion et téléchargements simulés. Profil habituel inchangé.' : 'GLPI Live, Actualiser et l’export conservent les filtres affichés, par exemple les seuls tickets actifs.' }),
    simulation ? null : el('section', { 'aria-label': 'Historique complet GLPI' },
      el('h3', { text: 'Tous les tickets GLPI' }),
      ticketHistoryPanel(ctx),
      el('p', { class: 'help', text: 'Commandes manuelles pour tous les statuts et toutes les dates, hors corbeille, dans les entités autorisées. « Actualiser tout l’historique » remplace les lignes du tableau.' }),
      toolbar(button('Actualiser tout l’historique', async () => { await saveConnection(); await call('collect.run', { fullHistory: true }); await ctx.refresh(); }, { primary: true, icon: 'refresh', title: 'Remplacer le tableau affiché par la liste complète vérifiée dans GLPI.' }),
        button('Indexer et rechercher les titres', () => prepareHistory('search-index'), { icon: 'search', disabled: localOnly }),
        button('Préparer la collecte pour Relais', () => prepareHistory('history'), { icon: 'layers', disabled: localOnly })),
      el('p', { class: 'help', text: localOnly ? 'Sélectionnez une source GLPI en direct pour indexer les titres ou collecter les fiches.' : 'La synchronisation de l’Assistant travaille en arrière-plan pendant que l’application est ouverte. Elle tient compte des modifications de tickets. Les commandes manuelles permettent aussi de préparer une recherche ciblée.' })),
    toolbar(button('Recherches mémorisées', manageSearches, { icon: 'layers', attributes: { 'data-open-panel': 'sources' } }),
      button('Collecter plusieurs recherches', () => openGroupedCollection(ctx, { beforeOpen: prepareConnection, onSaved: savedSettings, manageSources: () => openTool('sources') }), { icon: 'layers' }),
      button('Inspection et reprise', () => openTool('collect'), { attributes: { 'data-open-panel': 'collect' } })));
  live.classList.add('workspace-live-source'); live.dataset.sourceMethod = simulation ? 'simulation' : 'glpi';
  const alternatives = card('Autres façons de travailler',
    el('div', { class: 'data-alternative', 'data-source-method': 'file' }, el('h3', { text: 'Un extrait CSV / Excel' }),
      el('p', { class: 'help', text: 'Import d’un extrait existant. Indicateurs calculés sur son contenu, sans actualisation GLPI.' }),
      button('Importer CSV / Excel', () => importLocalTestFile(ctx), { icon: 'folder' })),
    el('p', { class: 'help', text: simulation ? 'Quitter la simulation restaure le profil habituel.' : 'Dernier relevé réussi conservé localement pour consultation hors connexion.' }));
  alternatives.classList.add('workspace-source-alternatives');
  grid.append(live, alternatives);
  root.append(current);
  const columnReceipt = state.session.provenance?.columnPreparation;
  if (columnReceipt) {
    const pending = columnReceipt.recoveryPending || ['pending', 'recovery-pending'].includes(columnReceipt.restorationState);
    const restored = !pending && ['restored', 'restored-preserving-changes'].includes(columnReceipt.restorationState);
    const restoration = pending ? el('div', { class: 'notice warning', role: 'alert', 'data-column-restoration': 'pending' },
      el('p', { text: 'Restauration de la vue GLPI en attente : elle doit être terminée avant la prochaine collecte.' }),
      el('p', { class: 'help', text: 'Les données reçues restent disponibles. Les collectes automatiques sont suspendues ; un lancement manuel reprend d’abord la restauration.' }),
      columnReceipt.restorationMessage ? el('p', { text: columnReceipt.restorationMessage }) : null)
      : restored ? el('div', { 'data-column-restoration': columnReceipt.restorationState },
        badge(columnReceipt.restorationState === 'restored' ? 'Vue GLPI restaurée' : 'Colonnes temporaires retirées', 'success'),
        columnReceipt.restorationMessage ? el('p', { class: 'help', text: columnReceipt.restorationMessage }) : null)
      : columnReceipt.restorationMessage ? el('p', { class: 'help', text: columnReceipt.restorationMessage }) : null;
    const columnCard = card('Colonnes de la dernière collecte',
      el('p', { class: columnReceipt.state === 'unavailable' ? 'notice warning' : 'help', text: columnReceipt.message }),
      columnReceipt.temporaryView ? el('p', { class: 'help', text: 'Préparation temporaire des colonnes pour cette collecte.' }) : null,
      restoration,
      columnReceipt.restoredCount > 0 ? el('p', { class: 'help', 'data-restored-columns': columnReceipt.restoredCount,
        text: `${formatNumber(columnReceipt.restoredCount)} colonne${columnReceipt.restoredCount > 1 ? 's' : ''} temporaire${columnReceipt.restoredCount > 1 ? 's' : ''} retirée${columnReceipt.restoredCount > 1 ? 's' : ''}.` }) : null,
      columnReceipt.missingRoles?.length ? el('details', {},
        el('summary', { text: `${columnReceipt.missingRoles.length} champs utiles à la configuration non retrouvés dans cette vue` }),
        el('p', { class: 'help', text: 'Ces champs ne sont pas proposés par le profil GLPI ou ne correspondent pas aux colonnes reconnues. Les données présentes restent utilisables.' }),
        el('ul', {}, ...columnReceipt.missingRoles.map(label => el('li', { text: label })))) : null);
    columnCard.dataset.columnPreparationReceipt = 'true'; root.append(columnCard);
  }
  const sourceCache = await sourceCacheCard(ctx); if (signal.aborted) return () => panels.dispose();
  if (sourceCache) root.append(sourceCache);
  if(isFileSource(state.session))root.append(card('Source CSV / Excel',
    el('p',{text:fileSourceDetailHelp}),el('p',{class:'help',text:'Listes, filtres, indicateurs, cartes et interventions restent disponibles. La collecte programmée est suspendue tant que ce fichier est actif.'}),
    button(state.session.fileCanRestore?'Revenir à la source précédente':'Fermer cette source',async()=>{await api.call('records.file.close');await navigate('data');},{icon:'close'})));
  const metrics = el('div', { class: 'workspace-data-metrics' }); root.append(metrics);
  const numberCard = (value, label, detail, panel) => {
    const node = el('div', { class: 'metric' }, el('div', { class: 'metric-label', text: label }),
      el('div', { class: 'metric-value', text: value == null ? '—' : formatNumber(value) }), el('small', { text: detail }));
    if (panel) node.append(button('Examiner', () => openTool(panel), { attributes: { 'data-open-panel': panel } })); return node;
  };
  metrics.append(numberCard(state.session.loaded ? state.session.rows : null, 'Lignes chargées', 'Périmètre réellement disponible'),
    numberCard(state.session.loaded ? state.session.columns : null, 'Colonnes source', 'Les valeurs brutes restent conservées', 'mapping'));
  const modelResults = await Promise.allSettled([state.session.loaded ? call('records.quality') : Promise.resolve(null), call('library.get')]);
  if (signal.aborted) return () => panels.dispose();
  const quality = modelResults[0].status === 'fulfilled' ? modelResults[0].value : null;
  const library = modelResults[1].status === 'fulfilled' ? modelResults[1].value : null;
  metrics.append(numberCard(quality?.issueCount, 'Points à examiner', quality ? 'Contrôles de couverture et de lecture' : 'Chargez une liste pour lancer les contrôles', 'quality'),
    numberCard(library?.stats?.ticketCount, 'Tickets conservés', Number.isSafeInteger(library?.stats?.contentCount)
      ? formatNumber(library.stats.contentCount) + ' fiches avec contenu dans la bibliothèque locale' : 'Mémoire locale consultable', 'library'));
  for (const result of modelResults) if (result.status === 'rejected') root.append(el('p', { class: 'notice warning', text: result.reason.message || 'Un état local n’a pas pu être chargé.' }));
  if (receipt.attention && state.session.loaded) root.append(el('p', { class: 'notice warning', text: receipt.attention }));
  root.append(card('Vérifier et enrichir les données', el('p', { text: 'Reliez les colonnes aux champs métier et vérifiez les valeurs interprétées avant d’exploiter les indicateurs.' }),
    el('div', { class: 'workspace-settings-tools' }, toolButton('Correspondances', 'Colonnes, statuts, dates et valeurs multiples', 'mapping', 'layers'),
      toolButton('Qualité et couverture', 'Lignes reçues, champs manquants et valeurs à vérifier', 'quality', 'shield'),
      toolButton('Sites et détection', 'Noms, alias, communes et coordonnées', 'sites', 'map'),
      navigationVisible('enrichment', state.settings.interface) ? toolButton('Lectures ciblées', 'Compléter explicitement une sélection de fiches', 'enrichment', 'search') : null)));
  const libraryTools = el('section', { class: 'card workspace-library-tools' }, el('div', { class: 'pilot-block-heading' }, el('div', {},
    el('h2', { text: 'Bibliothèque de tickets' }),
    el('p', { class: 'help', text: 'Les contenus conservés restent consultables, y compris lorsque le ticket sort du relevé courant.' })),
    button(simulation ? 'Actualiser le cache simulé' : 'Choisir les tickets à collecter', async () => { if(!simulation)return openTool('collection');const captureResult = await call('library.capture', { mode: 'incremental' }); await openTool('library', { captureResult }); }, { icon: 'refresh', disabled:isFileSource(state.session)||state.session.cachedSource, title:state.session.cachedSource?'Une nouvelle collecte GLPI est nécessaire pour relire les fiches en ligne.':isFileSource(state.session)?fileSourceDetailHelp:'' })),
    el('div', { class: 'workspace-section-grid' }, toolEntry('Chercher une fiche', 'Explorer les tickets et leurs contenus déjà conservés.', 'library', 'folder'),
      !simulation && !isFileSource(state.session) ? toolEntry('Objets GLPI', 'Parcourir les modules, archiver leurs listes et récupérer les documents.', 'objects', 'layers') : null,
      toolEntry('Collecte et reprise', 'Date, filtres, couverture et reprise des contenus.', 'collection', 'download'),
      isFileSource(state.session) ? null : toolEntry('Assistant', 'Interroger GLPI en direct, préparer une action sur un ticket ou retrouver une solution dans les fiches conservées.', 'relais', 'spark'),
      toolEntry('Retrouver une solution', 'Rechercher parmi les résolutions avec leur ticket source.', 'resolution', 'search'),
      toolEntry('Échanges de l’équipe', 'Contributions, partages et conflits à examiner.', 'team', 'users'),
      toolEntry('Relevés partagés', 'Retrouver la liste exacte de tickets recueillie sur un autre poste.', 'shared-records', 'layers'),
      toolEntry('Partage entre postes', 'Dossier réseau facultatif ou PostgreSQL.', 'connection', 'settings')));
  root.append(libraryTools); root.dataset.ready = 'true';

  function toolButton(title, subtitle, panel, symbol) {
    const unavailable=(isFileSource(state.session)||state.session.cachedSource)&&panel==='enrichment';
    const control = button('', () => openTool(panel), { disabled:unavailable,title:unavailable?fileSourceDetailHelp:'',attributes: { 'data-open-panel': panel } });
    replaceChildren(control, icon(symbol), el('span', {}, el('strong', { text: title }), el('small', { text: subtitle }))); return control;
  }
  function toolEntry(title, subtitle, panel, symbol) {
    return el('article', { class: 'workspace-entry' }, icon(symbol), el('div', {}, el('h3', { text: title }), el('p', { class: 'help', text: subtitle }),
      button('Ouvrir', () => openTool(panel), { attributes: { 'data-open-panel': panel } })));
  }
  async function openTool(name, extra = {}) {
    if (name === 'sites') return panels.open('Référentiel des lieux', async local => {
      local.root.classList.add('terrain-function-panel'); local.root.dataset.terrainPanel = 'reference';
      const { renderReference } = await import('./terrain-reference.js');
      const cleanup = await renderReference(local); local.root.dataset.ready = 'true'; return cleanup;
    }, { panel: 'reference', embedded: true });
    if (name === 'enrichment' && !navigationVisible('enrichment', state.settings.interface)) return;
    // The assistant is a page of its own since 5.4: older links to this panel lead to it.
    if (name === 'relais') return navigate('relais');
    const definitions = {
      objects: ['Objets GLPI', renderObjectArchive],
      quality: ['Vérifier la qualité des données', renderQuality], mapping: ['Relier les colonnes aux champs métier', renderMapping],
      sources: ['Recherches GLPI mémorisées', renderSources], collect: ['Inspecter et reprendre la collecte', inspectCollection],
      collection: ['Collecte des tickets', renderLibraryCollection],
      library: ['Rechercher une fiche conservée', ctx.params?.view === 'collection' ? renderLibraryCollection : renderLibrary], resolution: ['Retrouver une résolution', renderLibrary],
      team: ['Échanges et contributions', renderLibrary], connection: ['Configurer le partage entre postes', renderLibrary],
      'shared-records': ['Relevés disponibles dans l’espace commun', renderSharedRecords],
      enrichment: ['Compléter les fiches sélectionnées', renderEnrichment]
    };
    const definition = definitions[name]; if (!definition) return;
    return panels.open(definition[0], definition[1], { ...ctx.params, ...extra, panel: name, embedded: true,
      view: ['resolution', 'team', 'connection'].includes(name) ? name : extra.view || ctx.params?.view || 'library' });
  }
  async function inspectCollection(local) {
    const host = local.root, tabs = el('div'), tables = el('div'); let selected = null;
    const displayTables = rows => {
      replaceChildren(tables, table(rows, [{ key: 'label', label: 'Tableau' }, { key: 'rowCount', label: 'Lignes' }, { key: 'columnCount', label: 'Colonnes' },
        { label: 'Choisir', render: item => button('Utiliser ce tableau', async () => { selected = await local.api.call('collect.table', { index: item.index, revision: item.revision }); notify('Tableau sélectionné.'); }, { primary: true }) }]),
        toolbar(button('Extraire ce tableau et les pages suivantes', async () => { if (!selected) throw new Error('Choisissez un tableau.'); await local.api.call('collect.manual', { revision: selected.revision, followingPages: true }); await local.navigate('records'); }, { primary: true }),
          button('Extraire cette page', async () => { if (!selected) throw new Error('Choisissez un tableau.'); await local.api.call('collect.manual', { revision: selected.revision, followingPages: false }); await local.navigate('records'); })));
    };
    async function loadTabs() {
      const result = await local.api.call('collect.pages', {}, { signal: local.signal });
      replaceChildren(tabs, table(result.pages || [], [{ key: 'title', label: 'Onglet GLPI' }, { key: 'url', label: 'Adresse' },
        { label: 'Inspecter', render: item => button('Détecter les tableaux', async () => { const result = await local.api.call('collect.inspect', { page: item.index, revision: item.revision }); selected = null; displayTables(result); }) } ]));
    }
    host.append(el('p', { class: 'help', text: 'Utilisez ces commandes pour une liste particulière ou pour reprendre une collecte qui demande une sélection manuelle.' }),
      toolbar(button(simulation ? 'Connecter la source simulée' : 'Ouvrir la session GLPI', async () => { await saveConnection(); await local.api.call('collect.connect'); await loadTabs(); }, { icon: 'arrow' }),
        button('Actualiser les onglets', loadTabs, { icon: 'refresh' }), button(simulation ? 'Afficher la source simulée' : 'Afficher le navigateur', () => local.api.call('collect.show')),
        button('Lire un téléchargement GLPI', async () => { await local.api.call('collect.captureDownload'); await local.navigate('records'); })), tabs, tables,
      el('details', {}, el('summary', { text: 'Repères de cette installation' }), toolbar(...[['ready', 'Liste prête'], ['next', 'Page suivante'], ['table', 'Tableau']].map(([kind, label]) =>
        button(label, async () => { const result = await local.api.call('collect.pick', { kind }); notify(result.cancelled ? 'Repérage annulé.' : 'Repère enregistré.'); })))));
    await loadTabs();
  }
  if (ctx.params?.panel) await openTool(ctx.params.panel);
  return async () => { stopSettings(); await panels.dispose(); root.classList.remove('data-workspace'); };
}

export const pages = [{ id: 'data', title: 'Données', icon: 'layers', group: 'Espaces', render: renderDataWorkspace }];
