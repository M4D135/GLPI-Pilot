import { el, button, field, select, toolbar, formatDate, formatNumber, showError, confirm } from '../ui.js';
import { agentProfileControls } from '../agent-profile.js';
import { ticketDraftEditor } from './relais-ticket-draft.js';
import { openLibraryTicket } from '../library-ticket.js';

async function renderCachedRelais(ctx) {
  const { root, state, api, signal } = ctx;
  const status = await api.call('library.relais.status', {}, { signal });
  if (signal.aborted) return;
  if (!status.installations.length) {
    root.append(el('p', { class: 'notice', text: 'Collectez les tickets d’une installation GLPI pour poser une question à Relais.' }));
    return;
  }
  const installation = select(status.installations.map(url => ({ value: url, label: url })), status.installations[0]);
  const question = el('textarea', { rows: 3, maxLength: 600, required: true,
    placeholder: 'Ex. Comment les tickets précédents ont-ils résolu les coupures VPN ?' });
  const useModel = el('input', { type: 'checkbox', checked: status.installed, disabled: !status.installed });
  const followup = el('input', { type: 'checkbox', disabled: true });
  const progress = el('p', { class: 'help', role: 'status' });
  const history = el('section', { 'aria-label': 'Questions et réponses' });
  let previous = '', generation = 0, pending = null;
  const clear = () => {
    generation++; pending?.abort(); previous = ''; history.replaceChildren();
    followup.checked = false; followup.disabled = true; progress.textContent = '';
  };
  installation.addEventListener('change', clear);
  const changed = api.on('library.changed', clear);
  const dispose = () => { changed(); clear(); };
  signal.addEventListener('abort', dispose, { once: true });
  const ask = async () => {
    if (pending || !question.reportValidity() || !question.value.trim()) return;
    const controller = new AbortController();
    pending = controller;
    const current = ++generation, text = question.value.trim();
    const previousQuestion = followup.checked ? previous : '';
    send.disabled = true; cancel.disabled = false;
    progress.textContent = useModel.checked ? 'Recherche des solutions et lecture par le modèle local…' : 'Recherche dans les solutions confirmées…';
    try {
      const result = await api.call('library.relais.ask', {
        installation: installation.value, question: text, previous: previousQuestion, useModel: useModel.checked
      }, { signal: controller.signal });
      if (current !== generation || signal.aborted) return;
      previous = text; followup.checked = false; followup.disabled = false;
      const article = el('article', { class: 'card' }, el('h3', { text }),
        previousQuestion ? el('p', { class: 'help', text: 'Question précédente prise en compte · ' + previousQuestion }) : null,
        el('p', { class: 'help', text: result.message }));
      if (result.mode === 'model') {
        const source = result.sources.find(s => s.key === result.sourceKey);
        article.append(el('p', { text: result.answer }), el('blockquote', { text: result.quote }),
          el('p', { class: 'help', text: 'Citation vérifiée dans le ticket nº ' + source.ticket.id }));
      }
      for (const source of result.sources) {
        const date = source.readAt ? ' · ' + formatDate(source.readAt) : '';
        article.append(el('details', { open: result.mode !== 'model' },
          el('summary', { text: '#' + source.ticket.id + ' · ' + source.title }),
          el('p', { text: source.excerpt }), el('p', { class: 'help', text: source.section + date }),
          button('Lire la fiche conservée', () => openLibraryTicket({ api, state, signal }, source.key), { icon: 'ticket' })));
      }
      history.prepend(article);
      while (history.children.length > 10) history.lastElementChild.remove();
      question.value = ''; question.focus(); progress.textContent = '';
    } catch (error) {
      if (!controller.signal.aborted && current === generation && !signal.aborted) {
        progress.textContent = ''; showError(form, error);
      }
    } finally {
      if (pending === controller) pending = null;
      send.disabled = false; cancel.disabled = true;
    }
  };
  const send = el('button', { type: 'submit', class: 'button primary', text: 'Poser la question' });
  const cancel = el('button', { type: 'button', class: 'button', text: 'Interrompre', disabled: true,
    onClick: () => { generation++; pending?.abort(); progress.textContent = 'Question interrompue.'; } });
  const form = el('form', { class: 'card', onSubmit: event => { event.preventDefault(); void ask(); } },
    field('Installation GLPI', installation), field('Votre question', question),
    field('Tenir compte de ma question précédente', followup),
    field('Utiliser le modèle local', useModel, status.installed ? status.model + ' · chargé à la demande sur ce poste.'
      : 'Les solutions citées sont disponibles. Pour générer une réponse, extrayez le pack Relais local à côté de GLPI-Pilot.exe puis rouvrez ce panneau.'),
    toolbar(send, cancel, button('Effacer la conversation', clear)), progress);
  root.append(form, history);
  return () => { signal.removeEventListener('abort', dispose); dispose(); };
}

export async function renderRelais(ctx) {
  const { root, api, signal } = ctx;
  const sessionUser = ctx.state.session?.profile?.active === 'user';
  let agent;
  try { agent = await api.call('relais.agent.status', {}, { signal }); }
  catch (error) {
    if (signal.aborted) return;
    if (sessionUser) { showError(root, error); return; }
    root.append(el('p', { class: 'notice', text: 'Le mode direct est indisponible. Vous pouvez interroger le cache local.' }));
    return renderCachedRelais(ctx);
  }
  if (signal.aborted) return;
  const profile = agent.profile || ctx.state.session?.profile;
  const user = sessionUser || profile?.active === 'user';
  const mode = select([{ value: 'live', label: 'GLPI en direct' }, { value: 'cache', label: 'Fiches conservées hors connexion' }], user || agent.available ? 'live' : 'cache');
  const host = el('div', { class: 'stack relais-console' });
  const importPack = button('Importer le pack LLM…', async () => {
    const imported = await api.call('relais.agent.import', {}, { signal });
    if (signal.aborted || imported?.cancelled) return;
    agent = await api.call('relais.agent.status', {}, { signal });
    if (!signal.aborted) await mount();
  }, { icon: 'folder' });
  const connectHelp = el('p', { class: 'help', text: 'Le relevé hors connexion reste conservé sur ce poste.' });
  let connecting;
  const connectionStatus = el('p', { class: 'help', role: 'status', hidden: true });
  const disconnectWait = button('Interrompre la connexion', () => connecting?.abort());
  disconnectWait.hidden = true;
  const connect = button(user ? 'Se connecter à GLPI' : 'Passer en direct sur GLPI', async () => {
    if (connecting) return;
    const pending = new AbortController(); connecting = pending;
    const stop = () => pending.abort();
    signal.addEventListener('abort', stop, { once: true });
    connectionStatus.textContent = 'Terminez la connexion dans la fenêtre GLPI. La conversation s’ouvrira à votre retour.';
    connectionStatus.hidden = disconnectWait.hidden = false;
    try {
      const connected = await api.call('relais.agent.connect', {}, { signal: pending.signal });
      if (signal.aborted || pending.signal.aborted) return;
      if (connected.session) ctx.state.session = connected.session;
      agent = await api.call('relais.agent.status', {}, { signal });
      if (signal.aborted) return;
      mode.value = user || agent.available ? 'live' : 'cache';
      await mount();
    } catch (error) {
      if (!pending.signal.aborted && !signal.aborted) showError(host, error);
    } finally {
      connecting = null; signal.removeEventListener('abort',stop);
      connectionStatus.hidden = disconnectWait.hidden = true;
    }
  }, { icon: 'arrow' });
  const controls = [...agentProfileControls(api, profile, signal), user ? null : field('Source de la conversation', mode), connect, disconnectWait, user ? null : importPack];
  root.replaceChildren(toolbar(...controls), connectionStatus, ...(user ? [] : [connectHelp]), host);
  let stopMode, renderSequence = 0;
  async function mount() {
    connect.hidden = connectHelp.hidden = agent.available || !agent.canConnect;
    const sequence = ++renderSequence;
    stopMode?.abort();
    const local = new AbortController(); stopMode = local;
    host.replaceChildren();
    if (!user && mode.value === 'cache') { await renderCachedRelais({ ...ctx, root: host, signal: local.signal }); return; }
    if (!agent.available) {
      host.append(el('p', { class: 'notice', text: agent.message || (user ? agent.canConnect ? 'Connectez-vous avec votre compte pour ouvrir l’assistance.' : 'La connexion est indisponible sur ce poste. Contactez votre service informatique.' : 'Ouvrez une session GLPI sur le portail configuré pour interroger les tickets en direct.') }));
      return;
    }
    await renderLiveRelais({ ...ctx, root: host, signal: local.signal }, agent, user ? 'user' : profile?.active || 'tech', updated => {
      if (sequence !== renderSequence) return;
      agent = updated;
      if (user && !agent.available) return mount();
    });
  }
  mode.addEventListener('change', () => mount().catch(error => showError(host, error)));
  const stop = () => { renderSequence++; stopMode?.abort(); };
  signal.addEventListener('abort', stop, { once: true });
  await mount();
  return () => { signal.removeEventListener('abort', stop); stop(); };
}

async function renderLiveRelais({ root, api, signal, navigate }, initial, audience, updateStatus) {
  const user = audience === 'user';
  let currentDraft = null;
  function retireDraft() { currentDraft?.retire(); currentDraft = null; }
  let status = initial, conversation = '', pending = null, preview = null;
  let activeRequest = '', generation = 0, sending = false;
  const call = (name, args, ct = signal) => api.call(name, args, { signal: ct });
  const transcript = el('section', { class: 'stack relais-messages', 'aria-label': 'Conversation GLPI', 'aria-live': 'polite' });
  const modelHost = el('div'), statusText = el('p', { role: 'status', class: 'help' });
  const stepList = el('ol', { 'aria-label': 'Étapes de la recherche' });
  const reasoningModes = [{ value: 'fast', label: 'Rapide' }, { value: 'balanced', label: 'Équilibré' }, { value: 'deep', label: 'Approfondi' }];
  let preference = 'balanced';
  try {
    const saved = localStorage.getItem('glpi-pilot:relais:reasoning');
    if (reasoningModes.some(mode => mode.value === saved)) preference = saved;
  } catch { /* The preference remains available for this view without local storage. */ }
  const reasoning = select(reasoningModes, preference);
  reasoning.addEventListener('change', () => {
    try { localStorage.setItem('glpi-pilot:relais:reasoning', reasoning.value); } catch { /* Session-only preference. */ }
  });
  const decisionModes = [{ value: 'auto', label: 'Automatique' }, { value: 'cpu', label: 'Processeur (CPU)' }, { value: 'npu', label: 'Intel NPU si disponible' }];
  let decisionMode = 'auto';
  try {
    const saved = localStorage.getItem('glpi-pilot:relais:decision-mode');
    if (decisionModes.some(mode => mode.value === saved)) decisionMode = saved;
  } catch { /* Local storage is optional. */ }
  const decision = select(decisionModes, decisionMode);
  decision.addEventListener('change', () => {
    try { localStorage.setItem('glpi-pilot:relais:decision-mode', decision.value); } catch { /* Session-only preference. */ }
  });
  const deviceInfo = el('details');
  function drawHardware() {
    const hardware = status.hardware; deviceInfo.hidden = !hardware;
    if (hardware) deviceInfo.replaceChildren(el('summary', { text: 'Matériel et moteur local' }),
      field('Calcul du routeur d’intentions', decision),
      el('p', { text: hardware.summary }), ...(hardware.devices || []).map(device => el('p', { text: device })),
      el('p', { text: 'Moteur utilisé : ' + (hardware.backend || 'à déterminer au chargement du modèle') }));
  }
  const question = el('textarea', { rows: 3, maxLength: 2000, required: true,
    placeholder: user ? 'Décrivez votre problème ou votre demande.' : 'Ex. Quels tickets réseau sont encore ouverts ? Ou : Ferme le ticket #42.' });
  const send = el('button', { type: 'submit', class: 'button primary', text: 'Envoyer à Relais' });
  const cancel = button('Interrompre', () => { generation++; pending?.abort(); statusText.textContent = 'Demande interrompue.'; }, { disabled: true });
  const askForm = el('form', { class: 'card', onSubmit: event => { event.preventDefault(); void ask(question.value); } },
    user ? null : el('p', { class: 'help', text: status.installation }), user ? null : field('Raisonnement', reasoning), field(user ? 'Votre demande' : 'Demande à Relais', question),
    toolbar(send, cancel, button('Nouvelle conversation', () => clear())), statusText, stepList);
  root.append(...(user ? [] : [modelHost, deviceInfo]), askForm, transcript);

  function invalidate() {
    if (!preview) return;
    const old = preview; preview = null;
    old.button.disabled = true; old.badge.textContent = 'Aperçu retiré.';
    void api.call('workplace.actions.invalidate', { token: old.token }).catch(() => {});
  }
  function clear() {
    if (sending) return;
    generation++; pending?.abort(); invalidate(); retireDraft(); conversation = '';
    transcript.replaceChildren(); stepList.replaceChildren(); statusText.textContent = ''; question.value = ''; question.focus();
  }
  function step(label) {
    if (!user && label && stepList.lastElementChild?.textContent !== label) stepList.append(el('li', { text: label }));
  }
  const stopProgress = api.on('relais.agent.progress', event => { if (pending && event.requestId === activeRequest) step(event.label); });
  const stopSession = api.on('session.changed', clear);
  signal.addEventListener('abort', () => { generation++; pending?.abort(); invalidate(); retireDraft(); stopProgress(); stopSession(); }, { once: true });
  question.addEventListener('input', invalidate);

  function drawModels() {
    drawHardware();
    const models = status.models || [];
    if (!models.length) { modelHost.replaceChildren(); return; }
    const selected = models.find(m => m.id === (status.modelId || status.selectedId)) || models[0];
    const control = select(models.map(m => ({ value: m.id, label: m.name + (m.recommended ? ' · recommandé' : '') })), selected.id);
    const tools = toolbar(field('Modèle local', control, selected.description || ''));
    control.addEventListener('change', async () => {
      if (sending || pending) { control.value = selected.id; return; }
      control.disabled = true;
      try {
        await call('relais.agent.select', { modelId: control.value });
        status = await call('relais.agent.status', {}); if (signal.aborted) return;
        updateStatus(status); clear(); drawModels();
      } catch (error) { control.value = selected.id; showError(modelHost, error); }
      finally { control.disabled = false; }
    });
    if (!selected.installed) {
      const bytes = selected.downloadBytes || selected.bytes;
      const label = bytes ? 'Télécharger le modèle (' + formatNumber(bytes / 1e9, { maximumFractionDigits: 1 }) + ' Go)' : 'Télécharger le modèle';
      if (status.engineInstalled || selected.engineInstalled)
        tools.append(button(label, async () => {
          if (sending || pending) return;
          if (!await confirm('Télécharger ' + selected.name + ' ?', selected.description || label, 'Télécharger')) return;
          await call('relais.agent.install', { modelId: selected.id });
          status = await call('relais.agent.status', {}); if (signal.aborted) return;
          updateStatus(status); drawModels();
        }, { icon: 'download' }));
      else tools.append(el('p', { class: 'help', text: 'Installez le pack moteur Relais du logiciel pour utiliser un modèle sur ce poste.' }));
    }
    modelHost.replaceChildren(tools);
  }
  if (!user) drawModels();

  async function ask(raw, { inspectOpen = false, expectedTicketId = '' } = {}) {
    const text = raw.trim();
    if (!text || pending || sending || signal.aborted) return;
    invalidate(); retireDraft();
    const current = ++generation, controller = new AbortController();
    pending = controller; activeRequest = crypto.randomUUID();
    send.disabled = true; cancel.disabled = false; stepList.replaceChildren();
    statusText.textContent = 'Traitement de votre demande…';
    const currentView = () => current === generation && !signal.aborted;
    try {
      let action = user ? { state: 'search' } : await call('library.relais.action.prepare', { question: text, installation: status.installation, conversationId: conversation, inspectOpen, expectedTicketId }, controller.signal);
      if (!currentView()) return;
      const article = el('article', { class: 'card relais-message' }, el('h3', { class: 'relais-question', text }));
      if (action.state === 'search') {
        const request = { question: text, audience, conversationId: conversation, requestId: activeRequest };
        if (!user) Object.assign(request, { modelId: status.modelId || status.selectedId || '', reasoning: reasoning.value, decisionMode: decision.value });
        const answer = await call('relais.agent.ask', request, controller.signal);
        if (!currentView()) return;
        conversation = answer.conversationId;
        if (!user && status.hardware && answer.strategy?.backend) { status.hardware = { ...status.hardware, backend: answer.strategy.backend }; drawHardware(); }
        const citedConversation = conversation;
        article.append(el('p', { class: 'relais-answer', text: answer.answer }));
        if (answer.observedAt) article.append(el('p', { class: 'help', text: 'Observation GLPI · ' + formatDate(answer.observedAt) }));
        for (const source of answer.sources || []) {
          article.append(el('details', {}, el('summary', { text: source.key ? '[' + source.key + '] ' + source.label : source.label }), el('p', { text: source.text }),
            user ? null : button('Ouvrir dans GLPI', () => call('relais.agent.open', { conversationId: citedConversation, key: source.key }), { icon: 'ticket' })));
        }
        if (!user && answer.steps?.length) {
          const steps = el('ol', {}, ...answer.steps.map(s => el('li', { text: s.label })));
          article.append(el('details', {}, el('summary', { text: 'Étapes suivies' }), steps));
        }
        const controls = toolbar(button('Préciser la recherche', () => {
          if (conversation !== citedConversation) return;
          question.focus();
        }));
        if (answer.hasMore) controls.append(button('Voir la suite', () => {
          if (conversation === citedConversation && article === transcript.firstElementChild) return ask('Suite');
        }));
        if (!user && answer.workspace && navigate) {
          const workspace = answer.workspace;
          controls.append(button(workspace.label, () => navigate(workspace.page, workspace.panel ? { panel: workspace.panel } : {})));
        }
        article.append(controls);
        if (answer.ticketDraft) {
          currentDraft = ticketDraftEditor({ api, signal, installation: status.installation, conversationId: conversation, draft: answer.ticketDraft });
          article.append(currentDraft.element);
        }
        action = user ? null : answer.action;
      }
      if (action) {
        article.append(el('p', { text: action.message }));
        if (action.state === 'form') article.append(toolbar(
          button('Ouvrir le formulaire GLPI', () => call('workplace.ticket.browser', { ticketKey: action.ticketKey })),
          button('Relire le formulaire ouvert', () => ask(text, { inspectOpen: true, expectedTicketId: action.ticketId }))));
        if (action.state === 'preview') {
          const info = action.preview;
          article.append(el('pre', { text: info.text }), el('p', { class: 'help', text: 'Aperçu valable jusqu’au ' + formatDate(info.expiresAt) }));
          const badge = el('p', { role: 'status' });
          const commit = button('Confirmer cette modification dans GLPI', async () => {
            if (sending || pending || preview?.token !== info.token) return;
            if (!(Date.parse(info.expiresAt) > Date.now())) { invalidate(); badge.textContent = 'Aperçu expiré. Reformulez la demande.'; return; }
            sending = true; preview = null; send.disabled = true; question.disabled = true;
            commit.hidden = true; badge.textContent = 'Envoi en cours…';
            try {
              const receipt = await call('workplace.actions.confirm', { ticketKey: action.ticketKey, token: info.token, confirmed: true });
              badge.textContent = receipt.message;
            } catch (error) { showError(article, error); }
            finally { sending = false; send.disabled = false; question.disabled = false; }
          }, { primary: true });
          preview = { token: info.token, button: commit, badge };
          article.append(commit, badge);
        }
      }
      transcript.prepend(article);
      while (transcript.children.length > 10) transcript.lastElementChild.remove();
      question.value = ''; question.focus(); statusText.textContent = ''; stepList.replaceChildren();
    } catch (error) {
      if (currentView() && !controller.signal.aborted) {
        if (user) {
          const latest = await call('relais.agent.status', {}).catch(() => null);
          if (!currentView()) return;
          if (latest && !latest.available) { await updateStatus(latest); return; }
        }
        statusText.textContent = ''; showError(askForm, error);
      }
    } finally {
      if (pending === controller) { pending = null; activeRequest = ''; send.disabled = false; cancel.disabled = true; }
    }
  }
}
