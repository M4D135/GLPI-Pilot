import { el, button, confirm, dialog, field, formatNumber } from '../ui.js';

// Trial journal: the operator records what is asked, then judges each answer. The host writes everything on this workstation and
// reviews it; this block only starts, judges, stops and shows what the review found.
const PLACES = {
  bibliotheque: 'le ticket attendu n’est pas dans la bibliothèque du poste', recherche: 'la recherche ne l’a jamais trouvé',
  'lecture-des-resultats': 'trouvé, mais jamais comparé aux autres', classement: 'trouvé, mais classé trop loin pour être lu',
  'avis-du-modele': 'lu, puis refusé par le modèle', affichage: 'accepté, mais pas montré', reponse: 'bon ticket ou texte présent, réponse à revoir'
};
const VERDICTS = [['bonne', 'Bonne'], ['incomplete', 'Incomplète'], ['fausse', 'Fausse']];
const counted = (value, one, many) => formatNumber(value) + ' ' + (value > 1 ? many : one);
const seconds = value => formatNumber(value, { maximumFractionDigits: 1 }) + ' s';

// The thread and its drafts survive a page change. Only the current page can send them.
const marks = new WeakMap(), draftsByThread = new WeakMap();
export function relaisJournal({ api, signal, thread }) {
  const call = (name, args = {}) => api.call('relais.journal.' + name, args, { signal });
  const state = el('span', { class: 'assistant-journal-state', role: 'status' }), actions = el('div', { class: 'assistant-journal-actions' });
  const outcome = el('div', { class: 'assistant-journal-outcome' });
  const node = el('section', { class: 'assistant-journal', 'aria-label': 'Journal d’essai', hidden: true },
    el('div', { class: 'assistant-journal-bar' }, el('span', { class: 'assistant-journal-dot', 'aria-hidden': 'true' }), state, actions), outcome);
  let view = null, stopping = false;
  const active = () => view?.recording && !view.unavailable && !signal.aborted ? view.id : null;
  // A new conversation or the message limit can remove a form before the trial stops.
  if (!draftsByThread.has(thread)) draftsByThread.set(thread, new Map());
  const unsaved = draftsByThread.get(thread);
  function forms() {
    const all = new Set(unsaved.values());
    for (const group of thread.querySelectorAll('.assistant-journal-mark')) all.add(marks.get(group));
    return [...all];
  }
  const bind = form => form.bind(form.essai && form.essai === active() ? call : null, stopping);

  function paint(next) {
    if (signal.aborted || !next) return;
    view = next; node.hidden = !!view.unavailable; node.classList.toggle('is-recording', !!view.recording);
    forms().forEach(bind);
    for (const [key, form] of unsaved) if (form.essai !== active()) unsaved.delete(key);
    if (view.recording) {
      state.textContent = 'Essai en cours' + (view.name ? ' « ' + view.name + ' »' : '') + ' · ' + counted(view.questions, 'question', 'questions')
        + (view.questions ? ', ' + counted(view.judged, 'jugée', 'jugées') : '') + '. Travaillez normalement, puis donnez votre avis sous chaque réponse.';
      actions.replaceChildren(button('Arrêter l’essai', stop, { disabled: stopping }));
      return;
    }
    state.textContent = view.notice || 'Journal d’essai : garde sur ce poste vos questions et tout ce que l’assistant en fait, pour vérifier ses réponses.';
    actions.replaceChildren(button('Enregistrer un essai', async () => { outcome.replaceChildren(); paint(await call('start')); }, { disabled: stopping }),
      ...(view.last && !outcome.childElementCount && !stopping ? [button('Relire le dernier', async () => review(await call('review', { essai: view.last.id })))] : []));
  }
  function askAboutDrafts() {
    return new Promise(resolve => {
      const modal = dialog('Avis non enregistrés', el('p', { text: 'Voulez-vous enregistrer vos avis en attente avant d’arrêter l’essai ?' }), [
        { label: 'Annuler', action: close => close() },
        { label: 'Abandonner et arrêter', danger: true, action: close => close('discard') },
        { label: 'Enregistrer et arrêter', primary: true, action: close => close('save') }
      ]);
      const cancel = () => modal.close();
      signal.addEventListener('abort', cancel, { once: true });
      modal.element.addEventListener('pilot:closed', event => { signal.removeEventListener('abort', cancel); resolve(event.detail); }, { once: true });
    });
  }
  async function stop() {
    if (stopping) return;
    const id = active(), current = forms().filter(form => form.essai === id);
    stopping = true; current.forEach(bind);
    try {
      const results = await Promise.allSettled(current.map(form => form.pending));
      if (signal.aborted || id !== active() || results.some(result => result.status === 'rejected')) return;
      const drafts = current.filter(form => form.dirty());
      if (drafts.length) {
        const choice = await askAboutDrafts();
        if (!choice || id !== active()) return;
        if (choice === 'save') {
          for (const draft of drafts) await draft.save();
          if (drafts.some(form => form.dirty())) return;
        }
      }
      if (!signal.aborted && id === active()) review(await call('stop'));
    } finally { stopping = false; paint(view); }
  }
  function review(result) {
    if (signal.aborted || !result?.totals) return;
    const target = { essai: result.id };
    const totals = result.totals, told = el('p', { class: 'help', role: 'status' });
    const lines = (result.findings || []).map(item => el('li', {}, el('strong', { text: 'Question ' + item.number }), ' · ',
      [item.place ? PLACES[item.place] || item.place : '', ...(item.findings || []).map(finding => finding.label + (finding.detail ? ' (' + finding.detail + ')' : ''))].filter(Boolean).join(' · ')));
    outcome.replaceChildren(
      el('p', { text: 'Essai relu : ' + counted(totals.questions, 'question', 'questions') + (totals.jugees ? ' · ' + counted(totals.bonnes, 'bonne', 'bonnes') + ' sur ' + formatNumber(totals.jugees) + ' jugées' : '')
        + ' · ' + counted(totals.erreurs, 'incohérence', 'incohérences') + ' · ' + counted(totals.attentions, 'question à vérifier', 'questions à vérifier')
        + (totals.questions ? ' · réponse médiane en ' + seconds(totals.dureeMedianeS) : '') + '.' }),
      lines.length ? el('ul', { class: 'assistant-journal-findings' }, ...lines) : null,
      el('p', { class: 'help', text: 'Page privée, question par question : ' + result.page }),
      el('div', { class: 'assistant-journal-actions' },
        button('Copier le rapport sans texte', async () => { await api.call('app.copy', { text: result.report }, { signal }); told.textContent = 'Rapport copié.'; }, { primary: true }),
        button('Enregistrer le rapport…', async () => { const saved = await call('save', target); if (!saved.cancelled) told.textContent = 'Rapport enregistré : ' + saved.path; }),
        button('Recharger ces questions dans le banc', async () => { const set = await call('replay', target); told.textContent = counted(set.count, 'question prête', 'questions prêtes') + ' dans Réglages › Assistant › Banc d’essai.'; }),
        button('Effacer cet essai', async () => {
          if (!await confirm('Effacer cet essai ?', 'Le journal et ses rapports seront supprimés de ce poste. Cette action est définitive.', 'Effacer')) return;
          const next = await call('delete', target);
          outcome.replaceChildren(); paint(next);
        }, { danger: true })), told);
    paint({ ...view, recording: false, notice: '', last: { id: result.id, folder: result.folder } });
  }
  /** The operator's judgement of one answer. */
  function mark(number, essai) {
    const told = el('span', { class: 'assistant-journal-told', role: 'status' });
    const expected = el('input', { type: 'text', inputMode: 'numeric', maxLength: 10, autocomplete: 'off' }), comment = el('textarea', { rows: 2, maxLength: 500 });
    const detail = el('div', { class: 'assistant-journal-detail', hidden: true });
    let verdict = '', send = null, locked = false, pending = null, saved = '', receipt = '';
    const values = () => ({ essai, number, verdict, ...(verdict === 'bonne' ? {} : { expected: expected.value.trim(), comment: comment.value.trim() }) });
    const dirty = () => !!verdict && JSON.stringify(values()) !== saved;
    const key = essai + ':' + number;
    function update() {
      const changed = dirty();
      if (send && (pending || changed)) unsaved.set(key, form);
      else if (!pending && !changed && unsaved.get(key) === form) unsaved.delete(key);
      group.disabled = !send || locked || !!pending;
      told.textContent = !send ? 'Essai terminé' : pending ? 'Enregistrement…'
        : !changed ? receipt : saved ? 'Modifié, à noter de nouveau' : 'Avis non enregistré';
    }
    const choices = VERDICTS.map(([value, label]) => {
      const choice = button(label, async () => {
        if (group.disabled) return;
        verdict = value; for (const item of choices) item.setAttribute('aria-pressed', String(item === choice));
        detail.hidden = value === 'bonne'; update();
        if (value === 'bonne') await save(); else expected.focus();
      });
      choice.setAttribute('aria-pressed', 'false');
      return choice;
    });
    function save() {
      if (!send || pending) return pending;
      const args = values();
      pending = send('mark', args).then(result => {
        saved = JSON.stringify(args);
        receipt = result.known === false ? 'Avis noté. Ce ticket n’est pas dans la bibliothèque du poste.' : 'Avis noté.';
      }).finally(() => { pending = null; update(); });
      update();
      return pending;
    }
    detail.append(field('Ticket attendu, si vous le connaissez (numéro)', expected), field('Ce qui manque ou ce qui est faux', comment), button('Noter cet avis', save, { primary: true }));
    const group = el('fieldset', { class: 'assistant-journal-mark', 'aria-label': 'Avis sur la réponse ' + number, onInput: update },
      el('span', { text: 'Essai, question ' + number + ' · cette réponse est' }), ...choices, told, detail);
    const form = { essai, dirty, save, get pending() { return pending; },
      bind(call, stopping) { send = call; locked = stopping; update(); } };
    marks.set(group, form); bind(form);
    return group;
  }
  const off = api.on('relais.journal.changed', paint);
  return {
    node, mark, dispose() { off(); for (const form of forms()) form.bind(null, false); },
    async load() { try { const initial = await call('status'); if (!view) paint(initial); } catch { if (!view) node.hidden = true; } }
  };
}
