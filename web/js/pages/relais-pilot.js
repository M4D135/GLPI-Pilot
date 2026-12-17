import { el, button, toolbar, select, field, dialog, isFileSource, isSimulation } from '../ui.js';
import { navigationSpaces, navigationTarget, navigationVisible } from '../navigation.js';
import { replyComponents } from './relais-components.js';

const normalize = text => String(text || '').toLowerCase().normalize('NFD').replace(/\p{M}/gu, '')
  .replace(/[’'–·-]/g, ' ').replace(/\s+/g, ' ').replace(/\b(reglages|parametres) (?:de |des |du )?(?:la |l )?/g, '$1 ').trim();

// Parameter values never come from the question or the response. Only static destinations
// whose parent page is registered and visible in this session can be offered.
function catalogue(ctx) {
  const { session, settings, startupCollection } = ctx.state;
  const targets = new Map(), registry = new Set(ctx.pages?.map(item => item.id));
  const preferences = settings?.interface || {};
  if (!['tech', 'admin'].includes(session?.profile?.active) || isSimulation(session) || !ctx.navigate) return targets;
  const add = (id, label, page, params = {}, aliases = []) => {
    if (!registry.has(page) || !navigationVisible(page, preferences) || !navigationVisible(id, preferences)) return;
    if (!/^[a-z0-9-]{1,40}$/.test(id) || !label || label.length > 70 || targets.has(id)) return;
    // App navigation to records can interrupt a collection already started at launch.
    if (page === 'records' && startupCollection?.eligible && startupCollection.attempted) return;
    if (id === 'enrichment' && (isFileSource(session) || session.cachedSource)) return;
    if (id === 'objects' && isFileSource(session)) return;
    if (id === 'terrain-review' && !session.loaded) return;
    targets.set(id, { id, label, page, params, names: [label, ...aliases].map(normalize) });
  };
  const names = {
    settings: ['paramètres', 'préférences'], pilot: ['pilotage', 'tableau de bord'], records: ['recherche', 'liste des tickets', 'tickets'],
    relais: ['chat'], library: ['bibliothèque', 'bibliothèque GLPI'], 'terrain-map': ['carte', 'carte des tickets'],
    day: ['priorités du jour'], history: ['historique'], queries: ['requêtes'], help: ['aide', 'guide'],
    'pilot-weather': ['météo du service'], operations: ['journal'], automation: ['collectes programmées']
  };
  for (const space of navigationSpaces) add(space.id, space.label, space.id, {}, names[space.id]);
  for (const page of ctx.pages || []) {
    if (targets.has(page.id) || ['tickets', 'dashboard'].includes(page.id)) continue;
    const route = navigationTarget(page.id);
    // Never call a hidden implementation page directly.
    if (route.id === page.id || !navigationSpaces.some(item => item.id === route.id)) continue;
    add(page.id, page.id === 'pilot-summary' ? 'Indicateurs du service' : page.title, route.id, route.params, names[page.id]);
  }
  for (const [id, label] of [['briefing', 'Briefing'], ['templates', 'Modèles de listes'], ['reminders', 'Rappels'], ['alert-rules', 'Règles de surveillance']])
    add(id, label, 'home', { panel: id });
  for (const [id, label] of [['objects', 'Objets GLPI'], ['collection', 'Collecte et reprise des fiches'], ['resolution', 'Recherche de solutions'],
    ['team', 'Échanges de l’équipe'], ['connection', 'Partage entre postes'], ['shared-records', 'Relevés partagés'], ['sites', 'Sites et détection']])
    add(id, label, 'data', { panel: id });
  for (const [tab, label] of [['planning', 'Planning des interventions'], ['tours', 'Tournées'], ['preparation', 'Préparation terrain']])
    add('interventions-' + tab, label, 'interventions', { tab }, tab === 'planning' ? ['planning', 'calendrier'] : []);
  for (const [panel, label] of [['reference', 'Référentiel des lieux'], ['review', 'Vérification des localisations'], ['projection', 'Panier des communes'],
    ['planning', 'Préparation des tournées'], ['services', 'Services de route et de météo']])
    add('terrain-' + panel, label, 'interventions', { tab: 'map', ticketMap: true, panel });
  add('material', 'Matériel prévu', 'pilot', { fieldPreparation: true });
  for (const [section, label] of [['apparence', 'Apparence'], ['pilotage', 'Pilotage'], ['collecte', 'Collecte'], ['tickets', 'Tickets'],
    ['historique', 'Historique'], ['assistant', 'Assistant'], ['chats', 'Chats et consignes'], ['equipe', 'Équipe et partage'], ['diffusion', 'Diffuser cette version'], ['deploiement', 'Configuration à diffuser'],
    ['entretien', 'Mises à jour et journal'], ['demonstration', 'Démonstration'], ['apropos', 'À propos et aide']])
    add('settings-' + section, 'Réglages · ' + label, 'settings', { section }, ['paramètres ' + label, 'réglages de ' + label, label]);
  for (const [key, label, ...aliases] of [
    ['model', 'Modèle local', 'modèles', 'modèle', 'LLM', 'catalogue des modèles'], ['meaning', 'BGE', 'recherche par le sens', 'embeddings'],
    ['ranking', 'Reclasseur', 'reclassement'], ['memory', 'Mémoire KBZA', 'KBZA', 'mémoire'], ['harness', 'OpenCode', 'harnais'],
    ['documents', 'Documents de l’assistant', 'documents'], ['bench', 'Banc d’essai'], ['reasoning', 'Raisonnement'],
    ['chat-context', 'Contextes de conversation', 'préprompts', 'règles du chat'], ['pack', 'Pack LLM'], ['masterpack', 'MasterPack', 'créer un masterpack'], ['source', 'Sources de l’assistant'], ['sheets', 'Fiches intégrées']
  ]) add('assistant-' + key, 'Assistant · ' + label, 'settings', { section: key === 'chat-context' ? 'chats' : 'assistant', setting: 'assistant-' + key },
    [label, ...aliases, ...[label, ...aliases].map(name => 'réglages ' + name)]);
  return targets;
}

// Only the composer submit handler uses this recognizer. Never parse text returned by
// the chat, a file, an external page, or a proposed follow-up as a navigation order.
export function pilotIntent(ctx, text) {
  if (typeof text !== 'string' || /[\r\n#]/.test(text)) return false;
  const request = normalize(text).replace(/[.!?]+$/, '').trim();
  const match = /^(?:ouvre|affiche|emmene moi|va (?:dans|sur|a)|montre moi) (.+)$/.exec(request);
  if (!match) return false;
  const name = match[1].replace(/^(?:(?:moi|la|le|l|les|aux|au|page|panneau|onglet|vue|espace|composant|de|du|des) )+/, '');
  if (!name || /^(?:tickets?|incidents?|demandes?|fichiers?|documents?|excel|web|glpi)$/.test(name) && !/\b(?:page|panneau|onglet|vue|espace)\b/.test(request)) return false;
  return [...catalogue(ctx).values()].some(item => item.names.includes(name));
}

export function openPilot({ ctx, scope, remembers, initial = '' }) {
  const { signal, api } = ctx, choices = catalogue(ctx);
  if (!choices.size || signal.aborted || scope.aborted) return;
  const life = new AbortController();
  const question = el('input', { type: 'text', value: initial, placeholder: 'Ex. Ouvre les réglages de KBZA', autocomplete: 'off', maxLength: 300 });
  const result = el('div', { class: 'assistant-files-panel' });
  const status = el('p', { class: 'help', role: 'status' });
  const list = select([...choices.values()].map(({ id, label }) => ({ value: id, label })).sort((a, b) => a.label.localeCompare(b.label, 'fr')));
  const submit = button('Proposer une vue', ask, { primary: true, icon: 'spark' });
  const manual = button('Ouvrir la vue choisie', () => go(list.value), { icon: 'arrow' });
  const modal = dialog('Piloter GLPI-AIPilot', el('div', { class: 'assistant-files-panel' },
    el('p', { text: 'Indiquez uniquement la vue recherchée. Vous confirmez son ouverture. Aucune action sur un ticket ou une configuration ne sera effectuée.' }),
    field('Consigne de navigation', question), toolbar(submit), status, result,
    field('Accès direct aux vues disponibles', list), toolbar(manual)));
  const close = () => modal.close();
  signal.addEventListener('abort', close, { once: true }); scope.addEventListener('abort', close, { once: true });
  modal.element.addEventListener('pilot:closed', () => {
    life.abort(); signal.removeEventListener('abort', close); scope.removeEventListener('abort', close);
  }, { once: true });
  question.addEventListener('input', () => { result.replaceChildren(); status.textContent = ''; });
  question.addEventListener('keydown', event => { if (!event.isComposing && event.key === 'Enter') { event.preventDefault(); submit.click(); } });
  question.focus();
  async function go(id) {
    if (life.signal.aborted || !choices.has(id)) return;
    const target = catalogue(ctx).get(id);
    if (!target) { status.textContent = 'Cette vue n’est plus disponible dans la session.'; return; }
    close(); await ctx.navigate(target.page, target.params);
  }
  async function ask() {
    const text = question.value.trim();
    if (!text || life.signal.aborted) { status.textContent = 'Indiquez la vue recherchée.'; return; }
    const memory = remembers(), requestId = crypto.randomUUID();
    const receipt = replyComponents({ recall: memory, privateTurn: !memory });
    question.disabled = manual.disabled = list.disabled = true;
    result.replaceChildren(receipt.node); status.textContent = 'Recherche parmi les vues accessibles…';
    const off = api.on('relais.components', event => {
      if (!life.signal.aborted && event?.requestId === requestId) receipt.update(event.components);
    });
    const offProgress = api.on('relais.agent.progress', event => {
      if (!life.signal.aborted && event?.requestId === requestId && event.label) status.textContent = event.label;
    });
    try {
      const targets = [...catalogue(ctx).values()].filter(item => choices.has(item.id)).map(({ id, label }) => ({ id, label }));
      const reply = await api.call('relais.pilot.navigate', { question: text, memory, requestId, targets }, { signal: life.signal });
      if (life.signal.aborted) return;
      receipt.finish(reply.components);
      const target = targets.find(item => item.id === reply.id);
      status.textContent = reply.message || (target ? 'Vue proposée' : 'Aucune vue confirmée. Utilisez la liste ci-dessous.');
      if (target) result.prepend(toolbar(button('Ouvrir « ' + target.label + ' »', () => go(target.id), { primary: true, icon: 'arrow' })));
    } catch (error) {
      receipt.update(null, { stopped: true });
      status.textContent = error?.message || 'La proposition est indisponible. Utilisez la liste ci-dessous.';
    } finally { off(); offProgress(); question.disabled = manual.disabled = list.disabled = false; }
  }
}
