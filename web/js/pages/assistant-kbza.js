import { el, button, badge, dialog, field, input, select, toolbar } from '../ui.js';
import { longDate, plural } from '../assistant-memory.js';

const role = value => ({ user: 'Vous', assistant: 'Réponse proposée', tool: 'Observation d’un outil', system: 'Contexte déclaré' }[value] || 'Proposition à vérifier');
const reference = item => item.reference || { record_type: item.record_type || 'event', id: item.id || item.event_id, revision: item.revision, sha256: item.sha256 };
const operationId = () => 'glpi-' + crypto.randomUUID();
const spacePlace = value => ({ installation: typeof value?.installation === 'string' ? value.installation.trim() : '', source: value?.source === 'live' ? 'live' : 'cache' });
const spaceKey = value => JSON.stringify([value.installation, value.source]);
const clearCounts = [
  ['conversations', 'Conversations'], ['messages', 'Messages'], ['learnings', 'Propositions apprises'],
  ['consolidations', 'Fiches consolidées'], ['corrections', 'Corrections'], ['backups', 'Sauvegardes gérées']
];

export function forgetImpact(plan) {
  const x = plan?.impact;
  if (!x || !['conversations', 'messages', 'derivedMessages', 'proposals', 'summaries', 'corrections'].every(k => Number.isSafeInteger(x[k]) && x[k] >= 0))
    throw new Error('Aperçu de l’oubli incomplet. Actualisez le composant de mémoire avant de confirmer.');
  return el('div', {}, el('h4', { text: x.protected ? 'Éléments protégés · aucun retrait' : 'Portée de l’oubli dans cet espace' }),
    el('ul', {}, ...[
      x.conversations + ' fils concernés · ' + x.messages + ' messages dont ' + x.derivedMessages + ' messages dérivés',
      x.proposals + ' propositions · ' + x.summaries + ' fiches consolidées ou résumés',
      x.corrections + ' passages protégés par une correction',
      (plan.managed_backups_affected || 0) + ' sauvegardes gérées concernées pour éviter de rétablir les textes oubliés'
    ].map(text => el('li', { text }))),
    el('p', { class: 'help', text: x.protected
      ? 'Une correction, une consolidation ou une autre dépendance protège ces passages. L’oubli ciblé est bloqué.'
      : 'Seuls les messages et les éléments qui les citent sont visés. Les autres espaces, tickets GLPI, guides et copies externes restent indépendants. Les titres et index locaux seront actualisés.' }));
}

/** A distinct, scope-wide action. A blocked single-message/thread deletion never calls apply implicitly. */
export function openKbzaSpaceClear({ api, signal, place = {}, getPlace, onCleared } = {}) {
  if (signal?.aborted) throw new DOMException('Interrompu', 'AbortError');
  const captured = spacePlace(place), controller = new AbortController();
  let plan = null, closed = false, busy = false, reviewing = 0;
  const preview = el('div', { class: 'assistant-kbza-clear-preview' });
  const status = el('p', { class: 'help', role: 'status', tabIndex: -1 });
  const acknowledge = el('input', { type: 'checkbox' });
  const consent = field('Je confirme l’effacement de toutes les conversations et connaissances de cet espace.', acknowledge);
  consent.hidden = true;
  const apply = button('Effacer tout cet espace définitivement', null, { danger: true, disabled: true });
  const again = button('Actualiser l’aperçu', () => load());
  const modal = dialog('Effacer tout cet espace ?', el('div', { class: 'assistant-kbza-clear' },
    el('p', { text: 'Cette action distincte efface tous les fils, les propositions apprises, les consolidations, les corrections, les index et les sauvegardes gérées de l’espace indiqué. Vérifiez le périmètre avant de confirmer.' }),
    preview, consent, toolbar(again, apply), status), [{ label: 'Annuler', action: close => close() }]);
  function here() { return !closed && !controller.signal.aborted && !signal?.aborted; }
  function samePlace() { return !getPlace || spaceKey(spacePlace(getPlace())) === spaceKey(captured); }
  function current() {
    if (!here()) throw new DOMException('Interrompu', 'AbortError');
    if (!samePlace()) throw new Error('L’espace sélectionné a changé. Fermez cet aperçu et ouvrez-le depuis le nouvel espace.');
  }
  function resetPlan() { plan = null; acknowledge.checked = false; consent.hidden = true; apply.disabled = true; preview.replaceChildren(); }
  const operate = (action, args = {}, confirmed = false) => api.call('relais.kbza.operation',
    { ...captured, action, arguments: args, ...(confirmed ? { confirmed: true } : {}) }, { signal: controller.signal });
  async function load() {
    if (busy || !here()) return;
    const request = ++reviewing;
    resetPlan(); status.textContent = 'Préparation de l’aperçu de cet espace…';
    try {
      current();
      const value = await operate('glpi-space-clear-plan');
      current();
      if (request !== reviewing) return;
      if (!value || !['ready', 'interrupted'].includes(value.state) || value.scopeWide !== true
        || !/^[a-f0-9]{64}$/i.test(value.revision || '') || typeof value.scope !== 'string' || !value.scope
        || typeof value.scopeLabel !== 'string' || !value.scopeLabel.trim()
        || typeof value.installationLabel !== 'string' || !value.installationLabel.trim()
        || !['technical', 'user'].includes(value.audience)
        || clearCounts.some(([key]) => !Number.isSafeInteger(value.counts?.[key]) || value.counts[key] < 0)
        || !Number.isSafeInteger(value.files) || value.files < 0 || !Number.isSafeInteger(value.bytes) || value.bytes < 0)
        throw new Error('L’aperçu est incomplet. Aucun effacement n’a été demandé. Actualisez-le avant de confirmer.');
      plan = value;
      preview.replaceChildren(el('h4', { text: value.scopeLabel }),
        el('p', { text: 'Installation : ' + value.installationLabel + ' · Chat : '
          + (value.audience === 'user' ? 'utilisateur' : 'administrateur / technicien') }),
        el('dl', {}, ...clearCounts.flatMap(([key, label]) => [el('dt', { text: label }), el('dd', { text: new Intl.NumberFormat('fr-FR').format(value.counts[key]) })])),
        el('p', { class: 'help', text: new Intl.NumberFormat('fr-FR').format(value.files) + ' fichiers gérés · '
          + new Intl.NumberFormat('fr-FR').format(value.bytes) + ' octets concernés.' }),
        el('p', { text: 'L’effacement est définitif. Il concerne uniquement cet espace de cette installation et de ce profil. Les autres espaces et les copies exportées hors de KBZA sont conservés.' }));
      const interrupted = value.state === 'interrupted';
      apply.querySelector('span').textContent = interrupted ? 'Reprendre l’effacement définitif' : 'Effacer tout cet espace définitivement';
      status.textContent = interrupted
        ? 'Un effacement a été interrompu. Les échanges de cet espace restent bloqués jusqu’à sa fin. La reprise demande votre confirmation ci-dessous.'
        : 'Aucun effacement n’a été lancé. Cochez la confirmation pour appliquer cet aperçu.';
      consent.hidden = false;
    } catch (error) {
      if (!here() || request !== reviewing) return;
      resetPlan(); status.textContent = error?.message || 'L’aperçu de l’effacement n’est pas disponible.';
    }
  }
  acknowledge.addEventListener('change', () => { apply.disabled = busy || !plan || !acknowledge.checked; });
  apply.addEventListener('click', async () => {
    if (busy || !plan || !acknowledge.checked || !here()) return;
    busy = true; apply.disabled = acknowledge.disabled = again.disabled = true;
    try {
      current();
      const reviewed = plan;
      status.textContent = 'Effacement de l’espace confirmé en cours…';
      const result = await operate('glpi-space-clear-apply', { revision: reviewed.revision, acknowledge: 'all-conversations-and-knowledge' }, true);
      current();
      if (result?.state !== 'cleared' || result.scopeWide !== true || result.noResurrection !== true || result.scope !== reviewed.scope)
        throw new Error('KBZA n’a pas confirmé l’effacement complet. Actualisez l’aperçu pour vérifier l’état et reprendre si nécessaire.');
      modal.close(true);
      await onCleared?.(result);
    } catch (error) {
      if (!here()) return;
      resetPlan(); status.textContent = (error?.message || 'L’effacement n’a pas été confirmé.') + ' Actualisez l’aperçu avant toute nouvelle confirmation.';
    } finally {
      busy = false; acknowledge.disabled = again.disabled = false; apply.disabled = !plan || !acknowledge.checked;
    }
  });
  const stop = () => { controller.abort(); modal.close(); };
  signal?.addEventListener('abort', stop, { once: true });
  modal.element.addEventListener('pilot:closed', () => { closed = true; controller.abort(); signal?.removeEventListener('abort', stop); }, { once: true });
  return { ...modal, ready: load() };
}

/** One server-validated audience/identity/installation; no owner or path is accepted from this panel. */
export function kbzaMemoryPanel({ api, signal, place = {} }) {
  let where = { ...place }, state, current = '', generation = 0;
  const call = async (name, args = {}) => {
    const version = generation, captured = { ...where };
    const result = await api.call(name, { ...captured, rerank: true, ...args }, { signal });
    if (version !== generation || signal?.aborted) throw new DOMException('Interrompu', 'AbortError');
    return result;
  };
  const operate = (action, args = {}, confirmed = false) => call('relais.kbza.operation', { action, arguments: args, confirmed });
  const status = el('p', { class: 'assistant-settings-status', role: 'status', tabIndex: -1 });
  const summary = el('p', { class: 'help', text: 'Lecture du journal KBZA…' });
  const output = el('div', { class: 'assistant-kbza-results' });
  const query = input('', { type: 'search', placeholder: 'Un sujet, une décision ou un ancien échange' });
  const scope = select([{ value: '', label: 'Espace de cette conversation' }], '');
  const scopeField = field('Espace mémoire', scope); scopeField.hidden = true;
  scope.addEventListener('change', async () => { generation++; where = { ...where, source: 'cache', installation: scope.value }; await load(); });
  const clearSpace = button('Effacer tout cet espace…', () => {
    const captured = spacePlace(where);
    return openKbzaSpaceClear({ api, signal, place: captured, getPlace: () => where,
      onCleared: async () => {
        generation++; current = ''; output.replaceChildren();
        window.dispatchEvent(new CustomEvent('pilot:kbza-space-cleared', { detail: captured }));
        await load();
        if (!signal?.aborted && spaceKey(spacePlace(where)) === spaceKey(captured))
          status.textContent = 'Cet espace a été effacé : conversations, connaissances dérivées, index et sauvegardes gérées.';
      } });
  }, { danger: true, disabled: true });
  const controls = toolbar(
    button('Conversations', () => sessions()),
    button('Propositions retenues', () => proposals()),
    button('Consolidations', () => consolidations()),
    button('Reçus d’oubli', () => run(async () => {
      const page = await operate('forget-history', { limit: 50 });
      current = '';
      output.replaceChildren(el('h4', { text: 'Derniers oublis de cet espace' }), ...(page.items?.length
        ? page.items.map(item => el('p', { text: longDate(item.created_at) + ' · ' + item.records.length + ' éléments · '
          + (item.native_purge === 'done' ? 'index purgé' : item.native_purge === 'not_needed' ? 'aucun index à purger' : 'purge à vérifier')
          + ' · reçu ' + item.id.slice(-12) }))
        : [el('p', { text: 'Aucun reçu dans cet espace.' })]));
    })),
    button('Maintenance et sauvegardes', () => maintenance()),
    button('Chercher', () => search(), { icon: 'search' }));
  query.addEventListener('keydown', event => { if (event.key === 'Enter') { event.preventDefault(); void search(); } });
  const element = el('section', { class: 'assistant-kbza-memory', 'aria-label': 'Mémoire KBZA' },
    el('h3', { text: 'Conversations et mémoire KBZA' }),
    el('p', { class: 'help', text: 'Selon vos choix, KBZA conserve les échanges de cet espace, retrouve leurs passages et extrait des propositions citées. Le rappel fonctionne sans modèle. Le modèle conversationnel attend que KBZA soit opérationnel et que le rappel soit vérifié.' }),
    scopeField, summary, field('Retrouver un échange', query), controls,
    toolbar(button('Vérifier / réessayer', () => load(true), { icon: 'refresh' }), clearSpace), output, status);

  async function run(work) {
    try { await work(); }
    catch (error) { if (!signal?.aborted && error?.name !== 'AbortError') { status.textContent = error?.message || 'KBZA n’a pas confirmé cette opération.'; status.focus({ preventScroll: true }); } }
  }
  async function load(retry = false) {
    await run(async () => {
      state = await call('relais.kbza.status', { retry });
      if (signal?.aborted) return;
      controls.hidden = !state.available; query.disabled = !state.available;
      clearSpace.disabled = state.installed !== true;
      clearSpace.querySelector('span').textContent = state.erasurePending ? 'Reprendre l’effacement de cet espace…' : 'Effacer tout cet espace…';
      if (!state.available) {
        summary.textContent = state.state === 'sleeping' ? state.message : state.state === 'preparing' ? 'Préparation de KBZA en cours. Le modèle attend la fin de la préparation et la vérification du rappel.'
          : (state.message || 'Le composant KBZA complet est indisponible sur ce poste.') + ' Recherche sans modèle.';
        output.replaceChildren(); return;
      }
      const journal = state.journal || {}, engine = state.engine || {}, vectors = engine.native_status || {};
      summary.textContent = [plural(journal.session_count || 0, 'conversation', 'conversations'),
        plural(journal.event_count || 0, 'message conservé', 'messages conservés'),
        plural(journal.learning_count || 0, 'proposition citée', 'propositions citées'),
        plural(vectors.projected_records || 0, 'élément préparé par BGE', 'éléments préparés par BGE')].join(' · ')
        + '. ' + (state.working ? 'BGE prépare la suite en arrière-plan. ' : '')
        + 'Journal local privé. Les originaux, le rappel et les vecteurs ont des compteurs distincts.';
      const spaces = state.spaces || [];
      scopeField.hidden = spaces.length < 2 || where.source === 'live';
      if (spaces.length) {
        scope.replaceChildren(...spaces.map(value => el('option', { value, text: value === 'poste-local' ? 'Documents et conversations de ce poste' : value })));
        scope.value = state.installation || where.installation || 'poste-local';
      }
      await sessions();
    });
  }
  async function sessions() {
    await run(async () => {
      const page = await operate('import-sessions', { limit: 30 });
      if (signal?.aborted) return;
      current = '';
      const entries = (page.sessions || []).map(item => el('li', {},
        button(item.title || 'Conversation sans titre', () => read(item.session_id)),
        el('p', { class: 'assistant-meta', text: longDate(item.ended_at || item.started_at) + ' · ' + plural(item.counts?.events || 0, 'message', 'messages') })));
      output.replaceChildren(el('h4', { text: 'Conversations conservées' }),
        entries.length ? el('ul', { class: 'assistant-memory-list' }, ...entries)
          : el('p', { class: 'help', text: 'Aucune conversation conservée dans cet espace.' }));
    });
  }
  async function read(sessionId, cursor = null) {
    await run(async () => {
      const page = await operate('glpi-conversation-read', { conversation: sessionId, limit: 20,
        ...(cursor?.after ? { after: cursor.after } : {}) });
      if (signal?.aborted) return;
      current = sessionId;
      const list = cursor ? output.querySelector('ul') : el('ul', { class: 'assistant-memory-list' });
      if (!cursor) output.replaceChildren(el('h4', { text: 'Messages d’origine' }),
        el('p', { class: 'help', text: 'Le rôle, la date de conservation et l’empreinte identifient chaque passage. Ils ne prouvent pas que la réponse était exacte.' }), list);
      for (const item of page.messages || []) list.append(row({ ...item, session_id: sessionId,
        content: item.withheld ? 'Passage masqué : sa source n’est plus vérifiée dans cet espace.' : item.content,
        event_id: item.id, revision: item.reference?.revision, sha256: item.reference?.sha256,
        recorded_at: item.at, content_complete: item.complete }));
      output.querySelector('[data-kbza-more]')?.remove();
      if (page.hasMore) { const more = button('Lire la suite', () => read(sessionId, page)); more.dataset.kbzaMore = 'true'; output.append(more); }
    });
  }
  function row(item) {
    const body = item.content ?? item.text ?? '';
    const proposal = item.record_type === 'learning' || item.reference?.record_type === 'learning';
    const node = el('li', {}, el('p', { class: 'assistant-meta' }, badge(proposal ? 'Proposition à vérifier' : role(item.role)),
      el('span', { text: ' · ' + longDate(item.recorded_at || item.created_at) })),
      item.correctionNotice ? el('strong', { text: item.correctionNotice }) : null,
      item.correctionNotice ? el('details', {}, el('summary', { text: 'Consulter le passage historique' }),
        el('p', { class: 'assistant-memory-text', text: body })) : el('p', { class: 'assistant-memory-text', text: body }),
      el('p', { class: 'assistant-meta', text: (item.id || item.event_id || '')
        + (item.content_complete === false ? ' · Passage partiel : lire la suite pour le texte complet.' : '') }));
    const ref = reference(item);
    if (!ref.id || !ref.revision || !ref.sha256 || item.withheld) return node;
    node.append(toolbar(button('Corriger…', () => correct(item)),
      proposal ? button(item.recall_state === 'withdrawn' ? 'Rétablir le rappel' : 'Retirer du rappel', () => withdraw(item)) : null,
      !proposal && item.role === 'user' && item.content_complete !== false ? button('Consolider…', () => consolidate(item)) : null,
      !proposal ? button('Voir la provenance', () => trace(item)) : null,
      button('Oublier…', () => forget(item), { danger: true })));
    return node;
  }
  async function search() {
    if (!query.value.trim()) { status.textContent = 'Écrivez le sujet à retrouver.'; query.focus(); return; }
    await run(async () => {
      const found = await operate('glpi-recall', { query: query.value.trim() });
      if (signal?.aborted) return;
      current = '';
      output.replaceChildren(el('h4', { text: 'Passages retrouvés' }),
        ...(found.sources?.length ? [el('ul', { class: 'assistant-memory-list' }, ...found.sources.map(row))]
          : [el('p', { class: 'help', text: 'Aucun passage correspondant dans la mémoire accessible de cet espace.' })]));
      status.textContent = found.withheld ? 'Des passages liés à des sources qui ne sont plus vérifiées n’ont pas été montrés.' : '';
    });
  }
  async function proposals() {
    await run(async () => {
      const page = await operate('learn-review', { limit: 50 });
      if (signal?.aborted) return;
      current = '';
      output.replaceChildren(el('h4', { text: 'Propositions issues de vos messages' }),
        el('p', { class: 'help', text: 'Ces extraits sont attribués à leurs messages d’origine. Vous pouvez les corriger, les retirer du rappel ou les oublier.' }),
        ...(page.items?.length ? [el('ul', { class: 'assistant-memory-list' }, ...page.items.map(row))]
          : [el('p', { class: 'help', text: 'Aucune proposition extraite pour le moment. Les échanges conservés restent consultables.' })]));
    });
  }
  async function trace(item) {
    await run(async () => {
      const receipt = await operate('trace', { event_id: reference(item).id });
      dialog('Provenance du passage', el('div', {},
        el('p', { class: 'help', text: 'Ces étapes montrent la conservation, la projection et les liens observés. Elles ne valident pas la vérité du message.' }),
        el('ul', {}, ...(receipt.steps || []).map(step => el('li', { text: `${step.step} : ${step.state}` })))),
      [{ label: 'Fermer', action: close => close() }]);
    });
  }
  function consolidate(item) {
    const kinds = [{ value: 'episode', label: 'Épisode déclaré' }, { value: 'preference', label: 'Préférence déclarée' },
      { value: 'decision', label: 'Décision déclarée' }, { value: 'procedure', label: 'Procédure à vérifier' },
      { value: 'knowledge', label: 'Connaissance déclarée, à vérifier' }, { value: 'open_question', label: 'Question ouverte' }];
    const kind = select(kinds, 'episode');
    dialog('Préparer une consolidation', el('div', {}, field('Classement du passage', kind),
      el('p', { class: 'assistant-memory-text', text: item.content ?? item.text ?? '' }),
      el('p', { class: 'help', text: 'Le noyau KBZA prépare une fiche avec la citation exacte, son rôle et son empreinte. Une fiche reste une déclaration sourcée ; elle ne devient pas une règle principale du chatbot.' })),
    [{ label: 'Annuler', action: close => close() }, { label: 'Préparer le plan', primary: true, action: async close => {
      const draft = await operate('glpi-consolidation-draft', { conversation: item.session_id || current,
        events: [reference(item).id], id: operationId(), kind: kind.value });
      close(); reviewConsolidation(draft);
    } }]);
  }
  function reviewConsolidation(draft) {
    dialog('Vérifier la consolidation', el('div', {},
      el('p', { text: 'Le plan est prêt. L’application conservera ces propositions avec leurs sources originales.' }),
      el('ul', {}, ...draft.items.map(item => el('li', {}, badge(item.kind), el('p', { class: 'assistant-memory-text', text: item.text })))),
      el('p', { class: 'help', text: 'Fermer laisse le plan sans application. Une consolidation appliquée garde des liens qui peuvent bloquer un oubli ciblé ; KBZA expliquera les liens concernés.' })),
    [{ label: 'Laisser sans application', action: close => close() }, { label: 'Appliquer les fiches citées', primary: true, action: async close => {
      const result = await operate('consolidation-apply', { plan_id: draft.plan.id, revision: draft.plan.revision, items: draft.items }, true);
      close(); await consolidations(); status.textContent = plural(result.proposal_count || 0, 'fiche conservée', 'fiches conservées') + '. Les originaux sont préservés.';
    } }]);
  }
  async function consolidations() {
    await run(async () => {
      const page = await operate('consolidation-status', { limit: 20 });
      const category = select(['episode', 'knowledge', 'procedure', 'preference', 'action', 'technical_state', 'open_question', 'incident', 'constraint', 'referent'].map(value => ({ value, label: value })), 'episode');
      const cards = el('div');
      const show = async () => run(async () => {
        const view = await operate('memory-views', { view: category.value, limit: 20 });
        cards.replaceChildren(...(view.cards?.length ? view.cards.map(item => el('article', {},
          badge(item.kind || category.value), item.correctionNotice ? el('strong', { text: item.correctionNotice }) : null,
          item.correctionNotice ? el('details', {}, el('summary', { text: 'Ancien résumé' }), el('p', { text: item.text || item.learning?.text || '' }))
            : el('p', { class: 'assistant-memory-text', text: item.text || item.learning?.text || '' }),
          el('p', { class: 'help', text: 'Déclaration citée ; vérité et résultat non établis automatiquement.' })))
          : [el('p', { class: 'help', text: 'Aucune fiche dans cette catégorie.' })]));
      });
      category.addEventListener('change', () => void show());
      output.replaceChildren(el('h4', { text: 'Fiches consolidées et plans' }), field('Catégorie', category), cards,
        el('ul', {}, ...(page.plans || []).map(plan => el('li', { text: `${plan.id} · ${plan.state}` }))),
        el('p', { class: 'help', text: 'Les classements sont explicites. Une observation, une proposition et une résolution démontrée restent distinctes.' }));
      current = ''; await show();
    });
  }
  async function maintenance() {
    await run(async () => {
      const [engine, recovery, storage] = await Promise.all([
        operate('engine-status'), operate('recovery-status'), operate('vector-storage-status')]);
      const actions = toolbar(
        button('Poursuivre la préparation BGE', () => run(async () => {
          const result = await operate('engine-run', { operation_id: operationId() }, true);
          await maintenance(); status.textContent = 'Lot de préparation terminé : ' + (result.processed || 0) + ' éléments traités. Vérifiez le nombre restant.';
        })),
        button('Reconstruire le rappel…', () => dialog('Reconstruire le rappel ?',
          el('p', { text: 'KBZA efface l’index vectoriel dérivé puis le recrée par lots à partir des originaux actuels. Les conversations restent conservées.' }),
          [{ label: 'Annuler', action: close => close() }, { label: 'Reconstruire', primary: true, action: async close => {
            await operate('glpi-rebuild', { id: operationId() }, true); close(); await maintenance();
          } }])),
        button('Sauvegarder le journal', () => run(async () => {
          await operate('recovery-backup', { operation_id: operationId() }, true); await maintenance(); status.textContent = 'Copie privée cohérente du journal créée. Vérifiez son intégrité avant de vous y fier.';
        })));
      const backups = recovery.backups || [];
      output.replaceChildren(el('h4', { text: 'Maintenance du noyau KBZA' }),
        el('p', { text: `${engine.available_records || 0} éléments disponibles · ${engine.projected_records || 0} préparés · ${storage.stored_vectors || 0} vecteurs stockés.` }), actions,
        el('p', { class: 'help', text: 'Le rappel par les mots reste disponible sans LLM. BGE prépare les vecteurs quand son moteur est présent. La reconstruction ne recrée pas les passages oubliés.' }),
        el('h4', { text: 'Sauvegardes privées' }),
        el('p', { class: 'help', text: 'Le noyau amont fournit la copie cohérente et sa vérification. Il ne propose pas de restauration automatique dans cette version. Les copies extérieures à KBZA ne sont pas modifiées par un oubli.' }),
        el('ul', {}, ...backups.map(item => el('li', {}, el('span', { text: (item.created_at || '') + ' · ' + (item.backup_id || item.id || '') }),
          button('Vérifier', () => run(async () => {
            const result = await operate('recovery-verify', { backup_id: item.backup_id || item.id });
            status.textContent = result.state === 'verified' ? 'Intégrité de cette sauvegarde vérifiée.' : 'Cette sauvegarde n’a pas été vérifiée.';
          }))))));
      current = '';
    });
  }
  async function refresh(text) {
    if (current) await read(current); else await proposals();
    if (!signal?.aborted) { status.textContent = text; status.focus({ preventScroll: true }); }
  }
  async function withdraw(item) {
    await run(async () => {
      const state = item.recall_state === 'withdrawn' ? 'active' : 'withdrawn';
      const payload = { id: operationId(), state, targets: [reference(item)], actor: 'glpi-user', reason: 'Choix dans la mémoire GLPI Pilot' };
      const plan = await operate('learn-state-plan', { payload });
      await operate('learn-state-apply', { payload, revision: plan.revision }, true);
      await refresh(state === 'withdrawn' ? 'Proposition retirée du rappel. Son original reste consultable.' : 'Proposition rétablie dans le rappel.');
    });
  }
  function correct(item) {
    const words = el('textarea', { rows: 5, maxLength: 4000, value: item.content ?? item.text ?? '' });
    const modal = dialog('Corriger ce passage', el('div', {}, field('Correction déclarée', words),
      el('p', { class: 'help', text: 'KBZA conserve l’original et crée un nouveau message lié à la correction. La correction reste attribuée à votre déclaration.' })),
    [{ label: 'Annuler', action: close => close() }, { label: 'Conserver la correction', primary: true, action: async close => {
      await operate('glpi-correct', { id: operationId(), target: reference(item), text: words.value }, true);
      close(); await refresh('Correction liée au passage d’origine.');
    } }]);
    words.focus(); return modal;
  }
  async function forget(item) {
    await run(async () => {
      const ref = reference(item), payload = { id: operationId(), targets: [{ record_type: ref.record_type, id: ref.id }],
        mode: 'record', actor: 'glpi-user', reason: 'Oubli demandé dans la mémoire GLPI Pilot' };
      const plan = await operate('forget-plan', { payload });
      const blocked = plan.state === 'blocked', token = generation;
      if (!['blocked','ready'].includes(plan.state) || !plan.revision) throw new Error('Aperçu indisponible.');
      dialog('Oublier ce passage ?', el('div', {}, forgetImpact(plan),
        blocked ? null : el('p', { text: 'Cet oubli est définitif. Vérifiez le périmètre avant de confirmer.' })),
      [{ label: 'Annuler', action: close => close() }, ...(!blocked ? [{ label: 'Oublier définitivement', danger: true, action: async close => {
        if (signal?.aborted || generation !== token) { close(); return; }
        const result = await operate('forget-apply', { payload, revision: plan.revision }, true);
        if (result?.state !== 'applied') throw new Error('L’oubli n’a pas été confirmé.');
        close(); await refresh('Reçu local ' + payload.id.slice(-12) + ' · ' + longDate(new Date().toISOString()) + ' · '
          + result.records.length + ' éléments oubliés. ' + (result.native_purge?.state === 'failed'
            ? 'La purge des vecteurs doit être relancée avant de confirmer l’oubli complet.' : 'Index et titre actualisés.'));
      } }] : [])]);
    });
  }
  return { element, load };
}

export function openKbzaMemory({ api, place = {} }) {
  const abort = new AbortController();
  const panel = kbzaMemoryPanel({ api, place, signal: abort.signal });
  const modal = dialog('Mémoire KBZA de cet espace', panel.element, [{ label: 'Fermer', action: close => close() }]);
  modal.element.addEventListener('pilot:closed', () => abort.abort(), { once: true });
  void panel.load();
  return modal;
}
