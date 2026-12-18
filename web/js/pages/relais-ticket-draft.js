import { el, button, field, input, toolbar, showError, formatDate } from '../ui.js';

// No free text, identity, code or ticket content is transferred into these defaults.
// Only carry facts from drafts created here, never from a host reply or an edited field.
const incidentFacts = new WeakMap();
const subjects = [
  [/\bvpn\b/, 'VPN'], [/\bwi ?fi\b/, 'Wi-Fi'], [/\b(?:imprim\w*|copieur|scanner)\b/, 'Impression'],
  [/\b(?:outlook|messagerie|courriels?|e?mails?)\b/, 'Messagerie'], [/\b(?:reseau|internet|ethernet)\b/, 'Réseau'],
  [/\b(?:mfa|sso|authentification|mot de passe)\b/, 'Authentification'], [/\b(?:telephone|voip)\b/, 'Téléphonie'],
  [/\b(?:affichage|ecran|moniteur)\b/, 'Affichage'], [/\b(?:fichiers?|dossiers?|documents?)\b/, 'Fichiers'],
  [/\b(?:ordinateur|poste|pc|materiel)\b/, 'Poste de travail'], [/\b(?:application|logiciel)\b/, 'Application']
];
const symptoms = [
  [/\b(?:(?:impossible|echec|refus|n arrive (?:pas|plus)|ne (?:peux|peut) (?:pas|plus)) (?:\w+ ){0,5}(?:connecter|connexion|identifier)|(?:connexion|identification) (?:est )?(?:impossible|refusee|en echec|echoue)|(?:se |me )?connecte (?:toujours )?(?:pas|plus)|pas de connexion)\b/,
    'Connexion impossible', 'La connexion ne peut pas être établie.'],
  [/\b(?:acces (?:est )?(?:refuse|interdit)|autorisation refusee)\b/, 'Accès refusé', 'L’accès demandé est refusé.'],
  [/\bacces (?:est )?impossible\b/, 'Accès impossible', 'L’accès demandé est impossible.'],
  [/\b(?:impossible d imprimer|imprime (?:pas|plus)|impression (?:impossible|bloquee))\b/, 'Impression impossible', 'Le document ne s’imprime pas.'],
  [/\b(?:impossible d envoyer|(?:n arrive|parvient) (?:pas|plus) a envoyer|envoi (?:impossible|bloque|echoue))\b/, 'Envoi impossible', 'L’envoi échoue.'],
  [/\b(?:ralenti\w*|lent(?:e|eur|eurs)?|rame)\b/, 'Lenteur', 'Des lenteurs sont signalées.'],
  [/\b(?:bloque|fige|plante)\b/, 'Blocage', 'Un blocage est signalé.'],
  [/\b(?:ne marche|fonctionne|demarre|repond) (?:pas|plus)\b/, 'Dysfonctionnement', 'Le fonctionnement habituel est interrompu.']
];
const interruption = ['Coupures de connexion', 'La connexion s’interrompt en cours d’utilisation.'];

export function incidentDraft(question, previous = null) {
  const text = String(question || '').normalize('NFD').replace(/\p{M}/gu, '').toLowerCase().replace(/[^a-z0-9]+/g, ' ').trim();
  const prior = incidentFacts.get(previous);
  if (prior && /^(?:ca n a pas suffi|ca ne marche (?:toujours )?pas|toujours pareil|une autre piste|le probleme persiste|et ensuite|merci|suite|continuer(?: la recherche)?)$/.test(text))
    return previous;

  const topic = subjects.find(([pattern]) => pattern.test(text))?.[1];
  const compliance = /\b(?:erreur|probleme|message|alerte|defaut|echec) (?:de |de non |non )?conformite\b|\bnon conforme\b/.test(text) &&
    !/\b(?:aucune?|pas d[e]?|sans) (?:erreur|probleme|message|alerte|defaut) (?:de )?conformite\b/.test(text);
  let symptom = symptoms.find(([pattern]) => pattern.test(text))?.slice(1);
  // A failure to connect is different from a connection which was established and dropped.
  if (!symptom && /\b(?:deconnexions?|coupures? (?:de )?(?:connexion|reseau|vpn|wi ?fi)|(?:vpn|connexion|wi ?fi) (?:se )?(?:deconnecte|coupe)|se deconnecte)\b/.test(text) &&
      !/\b(?:pas de|aucune|sans) (?:coupure|deconnexion)|\b(?:deconnecte|coupe) (?:pas|plus)\b/.test(text))
    symptom = interruption;
  const related = prior && !topic && (compliance || symptom?.[0] === 'Connexion impossible') &&
    ['VPN', 'Wi-Fi', 'Réseau', 'Authentification'].includes(prior.topic) && !/\b(?:autre|nouveau) (?:probleme|incident|sujet)\b/.test(text);
  const subject = topic || (related ? prior.topic : '');
  if (!symptom && related && compliance && prior.symptom?.[0] === 'Connexion impossible') symptom = prior.symptom;
  const message = compliance || (related && prior.compliance && !/\b(?:sans|pas de|aucune?)\b/.test(text));
  const title = [symptom?.[0]?.startsWith(subject + ' ') ? '' : subject, symptom?.[0], message && 'Erreur de conformité'].filter(Boolean).join(' · ');
  const vpnConnection = subject === 'VPN' && symptom?.[0] === 'Connexion impossible';
  const lines = [
    subject && !vpnConnection && 'Sujet de la demande · ' + subject,
    vpnConnection ? 'Impossible d’établir la connexion au VPN.' : symptom?.[1],
    message && 'Une erreur de conformité est signalée.',
    message ? 'Merci de vérifier l’origine de ce message et d’indiquer comment rétablir l’accès.' :
      symptom && 'Merci de vérifier l’origine de ce problème et d’indiquer la marche à suivre.'
  ];
  const draft = { title: title || 'Demande d’assistance', description: lines.filter(Boolean).join('\n') };
  incidentFacts.set(draft, { topic: subject, symptom, compliance: !!message });
  return draft;
}

/** Only a separate click on the native preview can submit a draft. <code>hold</code> is told
 * while GLPI creates the ticket, so that the conversation keeps the page until the receipt is shown. */
export function ticketDraftEditor({ api, signal, installation, conversationId, draft, canCopy = false, hold = () => {} }) {
  const box = el('section', { class: 'relais-draft' });
  const result = el('div', { class: 'stack', 'aria-live': 'polite' });
  const title = input(draft.title || '', { maxLength: 250, required: true });
  const description = el('textarea', { rows: 5, maxLength: 16000, required: true, value: draft.description || '' });
  let generation = 0, token = '', submitted = false;
  const manual = el('div', { class: 'stack', hidden: true });
  const copyStatus = el('p', { class: 'help', role: 'status' });
  function copyField(control, fieldName) {
    return button((canCopy ? 'Copier ' : 'Sélectionner ') + fieldName, async () => {
      if (signal.aborted || submitted || manual.hidden || !box.contains(control)) return;
      const text = control.value.trim();
      if (!text) { control.focus(); copyStatus.textContent = 'Complétez ce champ avant de le copier.'; return; }
      if (canCopy) {
        const revision = generation;
        try {
          const response = await api.call('app.copy', { text }, { signal });
          if (revision !== generation || signal.aborted) return;
          if (response?.copied) { copyStatus.textContent = control === title ? 'Titre copié.' : 'Description copiée.'; return; }
        } catch { if (revision !== generation || signal.aborted) return; }
      }
      // The end-user profile has no clipboard bridge. Leave copying to the operator.
      control.focus(); control.select();
      copyStatus.textContent = 'Texte sélectionné. Copiez-le avec Ctrl+C.';
    });
  }
  manual.append(el('p', { class: 'help', text: 'Création manuelle · Rien n’a été envoyé. Ouvrez GLPI, puis Assistance → Créer un ticket. Relisez le brouillon et collez chaque champ dans le formulaire.' }),
    toolbar(copyField(title, 'le titre'), copyField(description, 'la description')), copyStatus);
  function cancelToken(value) {
    if (value) void api.call('relais.ticket.create.cancel', { token: value }).catch(() => {});
  }
  function invalidate() {
    generation++; cancelToken(token); token = '';
    copyStatus.textContent = '';
    if (!submitted) result.replaceChildren();
  }
  title.addEventListener('input', invalidate); description.addEventListener('input', invalidate);
  const review = button('Préparer l’aperçu GLPI', async () => {
    if (signal.aborted || submitted || !title.reportValidity() || !description.reportValidity()) return;
    if (!title.value.trim() || !description.value.trim()) { result.textContent = 'Renseignez le titre et la description.'; return; }
    invalidate(); const revision = generation;
    manual.hidden = true;
    result.textContent = 'Lecture du formulaire de création…';
    let preview;
    try {
      preview = await api.call('relais.ticket.create.prepare', { title: title.value.trim(), description: description.value.trim(), installation, conversationId }, { signal });
    } catch (error) {
      if (revision === generation && !signal.aborted) {
        result.replaceChildren(); showError(result, error);
        manual.hidden = error?.name === 'AbortError' || error?.code === 'CANCELLED';
      }
      return;
    }
    if (revision !== generation || signal.aborted) { cancelToken(preview?.token); return; }
    if (!preview?.token || !preview.title || !preview.description || !(Date.parse(preview.expiresAt) > Date.now())) {
      cancelToken(preview?.token);
      result.textContent = 'L’aperçu GLPI est incomplet ou expiré. Préparez un nouvel aperçu.';
      manual.hidden = false;
      return;
    }
    token = preview.token;
    const commit = button('Confirmer la création dans GLPI', async () => {
      if (revision !== generation || token !== preview.token || submitted || signal.aborted) return;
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
        if (revision !== generation || token !== preview.token || submitted || signal.aborted) return;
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
      field('Titre du ticket', title), field('Description du ticket', description),
      el('p', { class: 'help', text: 'Précisez le symptôme, le moment du problème et les essais réellement effectués. Retirez les noms, coordonnées, identifiants et mots de passe.' }),
      review, result, manual);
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
