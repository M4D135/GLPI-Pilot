import { el, button, field, input, toolbar, showError, formatDate } from '../ui.js';

// Only fixed labels may leave the conversation automatically. Never copy a question, a reply, a source or an identifier.
export function incidentDraft(question, previous = null) {
  const text = question.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase().replace(/[^a-z0-9]+/g, ' ').trim();
  if (previous && /^(?:ca n a pas suffi|ca ne marche (?:toujours )?pas|toujours pareil|une autre piste|le probleme persiste|et ensuite|merci)$/.test(text))
    return previous;
  const topic = [
    [/\bvpn\b/, 'VPN'], [/\bwi ?fi\b/, 'Wi-Fi'], [/\b(?:imprim\w*|copieur|scanner)\b/, 'Impression'],
    [/\b(?:outlook|messagerie|courriels?|e?mails?)\b/, 'Messagerie'], [/\b(?:reseau|internet|ethernet)\b/, 'Réseau'],
    [/\b(?:mfa|sso|authentification|mot de passe)\b/, 'Authentification'], [/\b(?:telephone|voip)\b/, 'Téléphonie'],
    [/\b(?:affichage|ecran|moniteur)\b/, 'Affichage'], [/\b(?:fichiers?|dossiers?|documents?)\b/, 'Fichiers'],
    [/\b(?:ordinateur|poste|pc)\b/, 'Poste de travail'], [/\b(?:application|logiciel)\b/, 'Application']
  ].find(([pattern]) => pattern.test(text))?.[1];
  const symptom = [
    [/\b(?:deconnexions?|coupures?|decroche|se deconnecte|coupe|instable)\b/, 'Coupures de connexion'],
    [/\b(?:ralenti\w*|lent\w*|rame)\b/, 'Lenteur'], [/\b(?:bloque|fige|plante)\b/, 'Blocage'],
    [/\b(?:refuse|refusee|interdit)\b/, 'Accès refusé'], [/\b(?:synchronis\w*)\b/, 'Synchronisation'],
    [/\b(?:connect\w*|connexion|identification)\b/, 'Connexion'], [/\b(?:erreur|echec)\b/, 'Erreur signalée'],
    [/\b(?:ne marche|fonctionne|demarre|repond|imprime) (?:pas|plus)\b/, 'Dysfonctionnement']
  ].find(([pattern]) => pattern.test(text))?.[1];
  const issue = [topic, symptom].filter(Boolean).join(' · ');
  return { title: issue || 'Demande d’assistance', description: issue ? 'Demande d’assistance concernant « ' + issue + ' ».\n' : '' };
}

/** Only a separate click on the native preview can submit a draft. <code>hold</code> is told
 * while GLPI creates the ticket, so that the conversation keeps the page until the receipt is shown. */
export function ticketDraftEditor({ api, signal, installation, conversationId, draft, hold = () => {} }) {
  const box = el('section', { class: 'relais-draft' });
  const result = el('div', { class: 'stack', 'aria-live': 'polite' });
  const title = input(draft.title || '', { maxLength: 250, required: true });
  const description = el('textarea', { rows: 5, maxLength: 16000, required: true, value: draft.description || '' });
  let generation = 0, token = '', submitted = false;
  function cancelToken(value) {
    if (value) void api.call('relais.ticket.create.cancel', { token: value }).catch(() => {});
  }
  function invalidate() {
    generation++; cancelToken(token); token = '';
    if (!submitted) result.replaceChildren();
  }
  title.addEventListener('input', invalidate); description.addEventListener('input', invalidate);
  const review = button('Préparer l’aperçu GLPI', async () => {
    if (submitted || !title.reportValidity() || !description.reportValidity()) return;
    if (!title.value.trim() || !description.value.trim()) { result.textContent = 'Renseignez le titre et la description.'; return; }
    invalidate(); const revision = generation;
    result.textContent = 'Lecture du formulaire de création…';
    let preview;
    try {
      preview = await api.call('relais.ticket.create.prepare', { title: title.value.trim(), description: description.value.trim(), installation, conversationId }, { signal });
    } catch (error) { if (revision === generation && !signal.aborted) { result.replaceChildren(); showError(result, error); } return; }
    if (revision !== generation || signal.aborted) { cancelToken(preview.token); return; }
    token = preview.token;
    const commit = button('Confirmer la création dans GLPI', async () => {
      if (!token || submitted || signal.aborted) return;
      if (!(Date.parse(preview.expiresAt) > Date.now())) { invalidate(); result.textContent = 'L’aperçu a expiré. Préparez un nouvel aperçu.'; return; }
      const confirmed = token; token = ''; submitted = true;
      title.disabled = description.disabled = review.disabled = true;
      result.textContent = 'Création en cours…';
      hold(true);
      try {
        const receipt = await api.call('relais.ticket.create.confirm', { token: confirmed, confirmed: true }, { signal });
        if (signal.aborted) return;
        result.replaceChildren(el('p', { role: 'status', text: receipt.state === 'created'
          ? 'Ticket créé dans GLPI' + (receipt.ticketId ? ' · nº ' + receipt.ticketId : '') : 'Création à vérifier dans GLPI' }));
        if (receipt.message) result.append(el('p', { text: receipt.message }));
      } catch (error) { if (!signal.aborted) { result.replaceChildren(el('p', { text: 'Vérifiez la création dans GLPI avant une nouvelle demande.' })); showError(result, error); } }
      finally { hold(false); }
    }, { primary: true });
    const details = el('dl', { class: 'relais-draft-fields' });
    for (const pair of [{ label: 'Titre', value: preview.title }, { label: 'Description', value: preview.description }, ...(preview.fields || [])])
      details.append(el('dt', { text: pair.label }), el('dd', { text: pair.value }));
    result.replaceChildren(el('h4', { text: 'Aperçu du formulaire GLPI' }), details,
      el('p', { class: 'help', text: preview.similarityNotice || '' }),
      ...(preview.similarTicketIds || []).map(id => button('Titre similaire · poursuivre la demande nº ' + id, async () => {
        if (submitted || !token || signal.aborted) return;
        const selected = token; token = ''; submitted = true;
        title.disabled = description.disabled = review.disabled = true;
        result.textContent = 'Création annulée. Vérification du demandeur avant ouverture…';
        hold(true);
        try {
          const receipt = await api.call('relais.ticket.create.cancel', { token: selected, existingId: id }, { signal });
          if (!signal.aborted) result.textContent = receipt.opened
            ? 'Demande nº ' + id + ' ouverte dans GLPI. Aucun nouveau ticket créé.'
            : 'Aucun nouveau ticket créé. Consultez la demande nº ' + id + ' dans GLPI.';
        } catch (error) {
          if (!signal.aborted) {
            result.textContent = 'Création annulée. Vérifiez vos demandes ouvertes dans GLPI.';
            showError(result, error);
            submitted = false; title.disabled = description.disabled = review.disabled = false;
          }
        } finally { hold(false); }
      })),
      ...(preview.formUrl ? [el('p', { class: 'help', text: 'Formulaire · ' + preview.formUrl })] : []),
      el('p', { class: 'help', text: 'Valable jusqu’au ' + formatDate(preview.expiresAt) }),
      toolbar(commit, button('Annuler l’aperçu', invalidate)));
  }, { icon: 'ticket' });
  function open() {
    if (submitted || signal.aborted) return;
    if (box.contains(start)) box.replaceChildren(el('h4', { text: 'Brouillon de ticket' }),
      field('Titre du ticket', title), field('Description du ticket', description), review, result);
    title.focus();
  }
  const start = button('Rédiger un ticket', open, { icon: 'ticket' });
  box.append(start);
  return { element: box, open, get editing() { return !submitted && box.contains(title); }, retire() {
    invalidate();
    if (!submitted) { review.disabled = true; box.replaceChildren(); }
  },
  // Leaving the conversation page withdraws a prepared preview; the fields typed so far stay in the thread.
  pause: invalidate };
}
