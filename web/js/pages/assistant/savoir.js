import { el, button, badge, icon, field, input, formatDate, replaceChildren, showError } from '../../ui.js';

// What the service knows: what the application drew from its solved tickets, what it is studying, and what a person decided of it.

const PARTS = [['signs', 'Signes'], ['causes', 'Causes'], ['gestures', 'Gestes, du plus fréquent au moins fréquent'], ['controls', 'Contrôle']];
const STAGES = {
  search: () => 'je cherche ses tickets résolus',
  read: now => `je lis le ticket ${now.done} sur ${now.total}`,
  card: () => 'j’écris la fiche',
  exam: now => `je m’interroge, question ${now.done} sur ${now.total}`,
  finished: () => 'l’étude se termine',
};
const WAITS = {
  account: 'Ce compte n’étudie pas les tickets.', locked: 'En attente : la session est verrouillée.', asleep: 'En attente : les moteurs sont déchargés.',
  battery: 'En attente : le poste n’est pas sur secteur.', used: 'En attente : le poste est utilisé.', busy: 'En attente : une question ou une collecte est en cours.',
};
const PAUSES = { busy: 'une question passe avant', locked: 'la session est verrouillée', asleep: 'les moteurs sont déchargés' };
const STATES = { proposed: ['À relire', 'info'], kept: ['Servie à l’assistant', 'success'], wrong: ['Jugée fausse', 'warning'] };
const WITHDRAWN = {
  changed: 'Retirée : un de ses tickets a changé', refuted: 'Retirée : deux fois sans effet', replaced: 'Remplacée', refused: 'Sujet écarté',
};
const count = (number, one, many) => `${number} ${number > 1 ? many : one}`;
const right = number => count(number, 'juste', 'justes');

/** Counts, never a percentage: a few questions do not make a rate. */
export const examText = exam => `${right(exam.carded)} sur ${exam.total} avec la fiche, ${exam.alone} sans.`;

export function renderSavoir(ctx) {
  const { api, signal, root } = ctx;
  let view = null, editing = '', loading = null;
  // Drawing the same thing again would close what the person has opened and take the keyboard away from them.
  const drawn = new Map();
  const changed = (part, data) => { const text = JSON.stringify(data); if (drawn.get(part) === text) return false; drawn.set(part, text); return true; };
  const opened = part => new Set([...part.querySelectorAll('details[data-id][open]')].map(item => item.dataset.id));
  const now = el('div', { class: 'savoir-now', role: 'status' });
  const message = el('p', { class: 'savoir-message', role: 'status' });
  const review = el('div'), next = el('div'), topics = el('div'), exam = el('div'), rest = el('p', { class: 'help' });

  const subject = input('', { maxLength: 120, placeholder: 'Par exemple : imprimante bloquée' });
  const study = async text => {
    await api.call('study.start', text ? { subject: text } : {}, { signal });
    subject.value = '';
    say('');
    await refresh();
  };
  const ask = el('form', { class: 'savoir-ask', onSubmit: event => { event.preventDefault(); go.click(); } }, field('Donner un sujet', subject));
  const go = button('Étudier ce sujet', () => { if (subject.value.trim()) return study(subject.value.trim()); subject.focus(); });
  ask.append(go);
  const allowed = el('input', { type: 'checkbox', id: 'savoir-libre', onChange: async () => {
    allowed.disabled = true;
    try { show(await api.call('study.idle', { enabled: allowed.checked }, { signal }), true); }
    catch (error) { allowed.checked = !allowed.checked; showError(root, error); }
    finally { allowed.disabled = false; }
  } });

  const section = (title, ...children) => el('section', { class: 'card savoir-card', 'aria-label': title }, el('div', { class: 'card-heading' }, el('h2', { text: title })), ...children);
  const body = el('div', { class: 'savoir-body' },
    section('À relire', review),
    section('Prochaine étude', next, ask,
      el('label', { class: 'savoir-rest', htmlFor: 'savoir-libre' }, allowed, el('span', {}, 'Travailler quand le poste est libre',
        el('span', { class: 'help', text: 'Sur secteur, session ouverte, après trois minutes sans geste. L’étude s’arrête dès que vous revenez.' }))), rest),
    section('Sujet par sujet', topics),
    section('Dernier examen', exam));
  replaceChildren(root, el('div', { class: 'savoir' },
    el('header', { class: 'savoir-head' }, el('h1', { text: 'Savoir' }), el('p', { class: 'help', text: 'Ce que les tickets résolus ont appris, avec leurs mots. L’assistant ne se sert que des fiches qu’une personne a relues.' })),
    now, message, body));

  const say = text => { message.textContent = text; };

  function drawNow(state) {
    if (!state?.working) return replaceChildren(now, el('span', { class: 'savoir-dot' }), el('span', { text: state?.failed ? 'L’étude s’est arrêtée sur une erreur. Ce qui est déjà lu est gardé.' : 'Aucune étude en cours.' }));
    const doing = PAUSES[state.waits] ? `En pause : ${PAUSES[state.waits]}. L’étude reprendra seule.` : state.subject ? `J’étudie « ${state.subject} » : ${(STAGES[state.stage] || STAGES.search)(state)}.` : 'L’étude commence.';
    const text = el('span', { text: doing });
    if (now.dataset.working === 'true' && now.children.length === 3) { now.children[1].replaceWith(text); return; }
    replaceChildren(now, el('span', { class: 'savoir-dot working' }), text, button('Arrêter', async () => {
      await api.call('study.stop', {}, { signal });
      say('Étude arrêtée. Ce qui est déjà lu est gardé.');
      await refresh();
    }));
  }

  const ticket = id => el('button', { type: 'button', class: 'savoir-ticket', title: 'Ouvrir ce ticket dans GLPI', text: '#' + id,
    onClick: () => api.call('library.open', { key: view.tickets + id }, { signal }).catch(error => showError(root, error)) });

  function line(item) {
    const said = item.tickets.length ? el('details', { class: 'savoir-proof' }, el('summary', { text: count(item.tickets.length, 'ticket', 'tickets') }), el('span', {}, ...item.tickets.map(ticket))) : null;
    return el('li', {}, el('span', { class: 'savoir-text', text: item.text }), item.edited ? badge('Corrigée par le service') : null, said);
  }
  const reading = card => PARTS.filter(([part]) => card[part].length).map(([part, title]) =>
    el('div', { class: 'savoir-part' }, el('h4', { text: title }), el(part === 'gestures' ? 'ol' : 'ul', {}, ...card[part].map(line))));

  async function decide(row, verdict, lines, done) {
    show(await api.call('study.review', { id: row.id, verdict, ...lines }, { signal }), true);
    say(done);
  }

  function correcting(row, close) {
    const fields = PARTS.map(([part, title]) => {
      const area = el('textarea', { rows: Math.max(2, row.card[part].length + 1), value: row.card[part].map(item => item.text).join('\n') });
      return [part, field(title, area, part === 'gestures' ? 'Une ligne par geste. Effacez une ligne pour la retirer.' : ''), area];
    });
    const form = el('div', { class: 'form-grid savoir-correct' }, ...fields.map(item => item[1]), el('div', { class: 'savoir-actions' },
      button('Enregistrer la correction', async () => {
        const lines = Object.fromEntries(fields.map(([part, , area]) => [part, area.value.split('\n').map(text => text.trim()).filter(Boolean)]));
        editing = '';
        try { await decide(row, 'corrected', lines, 'Fiche corrigée. L’assistant s’en sert maintenant.'); } catch (error) { editing = row.id; throw error; }
      }),
      button('Annuler', close)));
    // The application asks before a change of account throws away what was typed: it looks for these grids.
    form.pilotHasUnsavedChanges = () => fields.some(([part, , area]) => area.value !== row.card[part].map(item => item.text).join('\n'));
    return form;
  }

  function proposed({ card: row, reason, exam: marks }, open) {
    const content = el('div', { class: 'savoir-content' });
    const read = () => {
      editing = '';
      replaceChildren(content, ...reading(row.card), marks ? el('p', { class: 'savoir-exam', text: 'Examen : ' + examText(marks) + (marks.carded < marks.alone ? ' Elle fait moins bien que la recherche seule.' : '') }) : el('p', { class: 'savoir-exam', text: 'Pas d’examen : aucun ticket plus ancien n’a été réglé de la même façon.' }),
        el('div', { class: 'savoir-actions' },
          button('Exacte', () => decide(row, 'exact', {}, 'Fiche gardée. L’assistant s’en sert maintenant.')),
          button('À corriger', () => { editing = row.id; replaceChildren(content, correcting(row, () => { read(); drawReview(); })); content.querySelector('textarea').focus(); }),
          button('Fausse', () => decide(row, 'wrong', {}, 'Fiche écartée. L’assistant ne s’en servira pas.')),
          button('Ne plus étudier ce sujet', () => decide(row, 'never', {}, 'Sujet écarté. Vous pourrez toujours le demander à la main.'))));
    };
    read();
    return el('details', { class: 'savoir-review', open, dataset: { id: row.id } }, el('summary', {}, el('strong', { text: row.card.subject }),
      el('span', { class: 'help', text: `${count(row.card.tickets, 'ticket lu', 'tickets lus')} · ${reason}` })), content);
  }

  function drawReview() {
    if (editing || !changed('review', [view.cards, view.full])) return;
    const open = opened(review), kept = view.cards.some(item => open.has(item.card.id));
    replaceChildren(review, view.cards.length ? view.cards.map((item, index) => proposed(item, kept ? open.has(item.card.id) : index === 0)) : el('p', { class: 'help', text: 'Aucune fiche à relire.' }),
      view.full ? el('p', { class: 'help', text: 'Vingt fiches attendent : l’application n’en écrit plus d’elle-même avant que certaines soient relues.' }) : null);
  }

  function drawNext() {
    const working = view.now.working;
    replaceChildren(next, view.next
      ? el('div', { class: 'savoir-next' }, el('div', {}, el('strong', { text: view.next.subject }), el('p', { class: 'help', text: view.next.reason })),
        working ? null : button(view.next.begun ? 'Reprendre l’étude' : 'Étudier maintenant', () => study('')))
      : el('p', { class: 'help', text: view.full ? 'Relisez d’abord les fiches en attente.' : 'Rien à étudier pour le moment. Vous pouvez donner un sujet.' }));
    allowed.checked = view.atRest.allowed;
    rest.textContent = view.atRest.allowed && !working ? WAITS[view.atRest.waits] || '' : '';
  }

  function state(topic) {
    if (topic.refused) return ['Sujet écarté', ''];
    if (topic.stage !== 'done') return [topic.stage === 'waiting' ? 'En attente' : 'Étude commencée', ''];
    if (topic.outcome === 'few') return ['Pas assez de tickets résolus', ''];
    if (topic.outcome === 'failed' && !topic.card) return ['Arrêtée par une erreur', 'warning'];
    return topic.card ? STATES[topic.card.status] || [WITHDRAWN[topic.card.reason] || 'Retirée', 'warning'] : ['', ''];
  }

  function drawTopics() {
    if (!changed('topics', view.topics)) return;
    const open = opened(topics);
    replaceChildren(topics, view.topics.length ? el('ul', { class: 'savoir-topics' }, ...view.topics.map(topic => {
      const [label, tone] = state(topic), served = topic.card?.status === 'kept' ? topic.card : null;
      const head = [el('strong', { text: topic.subject }), label ? badge(label, tone) : null, el('span', { class: 'help', text: [topic.exam ? examText(topic.exam) : '', formatDate(topic.at)].filter(Boolean).join(' · ') })];
      return el('li', {}, served ? el('details', { open: open.has(topic.id), dataset: { id: topic.id } }, el('summary', {}, ...head), ...reading(served.card),
        el('div', { class: 'savoir-actions' }, button('Retirer cette fiche', () => decide(served, 'wrong', {}, 'Fiche retirée. L’assistant ne s’en sert plus.')))) : el('div', { class: 'savoir-topic' }, ...head));
    })) : el('p', { class: 'help', text: 'Aucun sujet étudié.' }));
  }

  function drawExam() {
    const last = view.last;
    replaceChildren(exam, last ? el('div', { class: 'savoir-last' }, el('p', { class: 'savoir-figure' }, el('strong', { text: right(last.exam.carded) }), ` sur ${last.exam.total} avec la fiche`),
      el('p', { text: `${right(last.exam.alone)} sur ${last.exam.total} sans elle.` }), el('p', { class: 'help', text: `« ${last.subject} », ${formatDate(last.exam.at)}` }),
      el('p', { class: 'help', text: 'L’application a repris la description de tickets déjà résolus, en se cachant leur solution et tout ce qui est venu après, puis a comparé sa réponse à ce qui les avait réglés.' }))
      : el('p', { class: 'help', text: 'Aucun examen pour le moment. Il suit chaque étude.' }));
  }

  function show(fresh, settled = false) {
    if (signal.aborted) return;
    view = fresh;
    // What has just succeeded takes the place of the refusal before it.
    if (settled) root.querySelectorAll('.notice.danger').forEach(notice => notice.remove());
    body.hidden = !view.available;
    if (!view.available) { replaceChildren(now, icon('database'), el('span', { text: view.message })); delete now.dataset.working; return; }
    drawNow(view.now); now.dataset.working = String(view.now.working);
    drawReview(); drawNext(); drawTopics(); drawExam();
  }

  // One reading at a time: the steps come faster than the page is drawn.
  function refresh() {
    loading ||= api.call('study.view', {}, { signal }).then(show).catch(error => showError(root, error)).finally(() => { loading = null; });
    return loading;
  }

  let stage = '';
  const off = api.on('study.progress', event => {
    if (signal.aborted || !view?.available) return;
    drawNow(event); now.dataset.working = String(event.working);
    const seen = event.working ? event.subject + event.stage : '';
    if (seen !== stage) { stage = seen; void (loading || Promise.resolve()).then(refresh); }
  });
  signal.addEventListener('abort', off, { once: true });
  return refresh();
}
