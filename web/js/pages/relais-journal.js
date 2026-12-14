import { el, button, confirm, field, formatNumber } from '../ui.js';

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

export function relaisJournal({ api, signal }) {
  const call = (name, args = {}) => api.call('relais.journal.' + name, args, { signal });
  const state = el('span', { class: 'assistant-journal-state', role: 'status' }), actions = el('div', { class: 'assistant-journal-actions' });
  const outcome = el('div', { class: 'assistant-journal-outcome' });
  const node = el('section', { class: 'assistant-journal', 'aria-label': 'Journal d’essai', hidden: true },
    el('div', { class: 'assistant-journal-bar' }, el('span', { class: 'assistant-journal-dot', 'aria-hidden': 'true' }), state, actions), outcome);
  let view = null;

  function paint(next) {
    if (signal.aborted || !next) return;
    view = next; node.hidden = !!view.unavailable; node.classList.toggle('is-recording', !!view.recording);
    if (view.recording) {
      state.textContent = 'Essai en cours' + (view.name ? ' « ' + view.name + ' »' : '') + ' · ' + counted(view.questions, 'question', 'questions')
        + (view.questions ? ', ' + counted(view.judged, 'jugée', 'jugées') : '') + '. Travaillez normalement, puis donnez votre avis sous chaque réponse.';
      actions.replaceChildren(button('Arrêter l’essai', async () => review(await call('stop'))));
      return;
    }
    state.textContent = view.notice || 'Journal d’essai : garde sur ce poste vos questions et tout ce que l’assistant en fait, pour vérifier ses réponses.';
    actions.replaceChildren(button('Enregistrer un essai', async () => { outcome.replaceChildren(); paint(await call('start')); }),
      ...(view.last && !outcome.childElementCount ? [button('Relire le dernier', async () => review(await call('review')))] : []));
  }
  function review(result) {
    if (signal.aborted || !result?.totals) return;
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
        button('Enregistrer le rapport…', async () => { const saved = await call('save'); if (!saved.cancelled) told.textContent = 'Rapport enregistré : ' + saved.path; }),
        button('Recharger ces questions dans le banc', async () => { const set = await call('replay'); told.textContent = counted(set.count, 'question prête', 'questions prêtes') + ' dans Réglages › Assistant › Banc d’essai.'; }),
        button('Effacer cet essai', async () => {
          if (!await confirm('Effacer cet essai ?', 'Le journal et ses rapports seront supprimés de ce poste. Cette action est définitive.', 'Effacer')) return;
          outcome.replaceChildren(); paint(await call('delete'));
        }, { danger: true })), told);
    paint({ ...view, recording: false, notice: '', last: { folder: result.folder } });
  }
  /** The operator's judgement of one answer. */
  function mark(number) {
    const told = el('span', { class: 'assistant-journal-told', role: 'status' });
    const expected = el('input', { type: 'text', inputMode: 'numeric', maxLength: 10, autocomplete: 'off' }), comment = el('textarea', { rows: 2, maxLength: 500 });
    const detail = el('div', { class: 'assistant-journal-detail', hidden: true });
    let verdict = '';
    const choices = VERDICTS.map(([value, label]) => {
      const choice = button(label, async () => {
        verdict = value; for (const item of choices) item.setAttribute('aria-pressed', String(item === choice));
        detail.hidden = value === 'bonne'; told.textContent = '';
        if (value === 'bonne') await save(); else expected.focus();
      });
      choice.setAttribute('aria-pressed', 'false');
      return choice;
    });
    async function save() {
      const saved = await call('mark', { number, verdict, ...(verdict === 'bonne' ? {} : { expected: expected.value.trim(), comment: comment.value.trim() }) });
      told.textContent = saved.known === false ? 'Avis noté. Ce ticket n’est pas dans la bibliothèque du poste.' : 'Avis noté.';
    }
    detail.append(field('Ticket attendu, si vous le connaissez (numéro)', expected), field('Ce qui manque ou ce qui est faux', comment), button('Noter cet avis', save, { primary: true }));
    return el('div', { class: 'assistant-journal-mark', role: 'group', 'aria-label': 'Avis sur la réponse ' + number },
      el('span', { text: 'Essai, question ' + number + ' · cette réponse est' }), ...choices, told, detail);
  }
  const off = api.on('relais.journal.changed', paint);
  return {
    node, mark, dispose: off,
    async load() { try { paint(await call('status')); } catch { node.hidden = true; } }
  };
}
