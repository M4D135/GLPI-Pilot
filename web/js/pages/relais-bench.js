import { benchComparison } from './relais-comparison.js';
import { el, badge, button, field, select, toolbar, formatNumber, showError } from '../ui.js';

// Test bench of the assistant. The host replays the questions through the live agent or over the kept tickets, judges
// each answer and keeps the texts read from GLPI in a private journal on this workstation. This panel only receives
// the rows of the report meant to be handed over.
const verdicts = {
  reussie: ['Réussie', 'success'], echouee: ['Échouée', 'danger'], erreur: ['Erreur', 'danger'],
  observee: ['Observée', ''], ignoree: ['Ignorée', 'warning']
};
const natures = {
  modele: 'réponse rédigée par le modèle', liste: 'liste des sources', brouillon: 'brouillon de ticket', navigation: 'vue proposée',
  clarification: 'demande de précision', conversation: 'conversation', conseil: 'conseil général', aucune: 'aucune réponse', erreur: 'sans réponse', ignoree: 'non rejouée'
};
const seconds = value => formatNumber(value, { maximumFractionDigits: 1 }) + ' s';
const counted = (value, one, many) => formatNumber(value) + ' ' + (value > 1 ? many : one);

export function relaisBenchPanel({ api, signal, model, reasoning, generation = () => ({}), sheets = () => true, documents = () => true, rerank = () => false }) {
  const call = (name, args = {}, ct = signal) => api.call(name, args, { signal: ct });
  let questions = null, running = null, report = null;
  const state = el('p', { class: 'help', role: 'status', text: 'Aucune question chargée.' });
  const rows = el('ol', { class: 'relais-bench-rows', 'aria-label': 'Résultats du banc d’essai' });
  const outcome = el('div', { class: 'stack' });
  // Stays in place when the panel is redrawn, so the cause of a failure remains readable.
  const problems = el('div');
  const texts = el('input', { type: 'checkbox' });
  const source = select([{ value: 'live', label: 'GLPI en direct' }, { value: 'cache', label: 'Bibliothèque locale' }], 'live');
  const trial = el('select', {}, ...[['standard','Référence'], ['wide','Jusqu’à 10 candidats'], ['adaptive','Priorité aux codes exacts ou au sens']]
    .map(([value, text]) => el('option', { value, text })));
  const comparison = el('details', {}, el('summary', { text: 'Comparer les trois Qwen4' }), benchComparison({ api }));
  const level = el('select', {}, ...[['inconnu','Non précisé'], ['reglage','Cas de réglage'], ['inedit','Cas inédits'], ['terrain','Terrain']]
    .map(([value, text]) => el('option', { value, text })));
  const panel = el('div', { class: 'relais-bench' });
  // A trial llama.cpp setting for one run. The host validates it and applies it to that run only.
  const tuningFields = [['threads', 'Fils de calcul de la génération (-t)', 1, 64], ['batchThreads', 'Fils de calcul de la lecture du prompt (-tb)', 1, 64],
    ['batch', 'Lot logique (-b)', 32, 4096], ['microBatch', 'Lot physique (-ub)', 32, 4096]]
    .map(([key, label, min, max]) => ({ key, label, input: el('input', { type: 'number', min, max, step: 1, inputMode: 'numeric', placeholder: 'actuel' }) }));
  // The same questions on the short process, to compare both engines.
  const shortProcess = el('input', { type: 'checkbox' });
  const tuningBlock = el('details', { class: 'relais-bench-tuning' },
    el('summary', { text: 'Réglages du moteur pour ce passage' }),
    el('p', { class: 'help', text: 'Un champ vide garde le réglage actuel : -t selon le processeur du poste, -tb égal à -t, -b 256, -ub 128. Le réglage sert seulement à ce passage et figure dans l’en-tête du rapport.' }),
    ...tuningFields.map(item => field(item.label, item.input)),
    field('Répondre avec le processus court', shortProcess,
      'llama-completion est lancé pour chaque génération, comme avant le moteur résident. Passer le même fichier de questions avec et sans cette case compare les deux moteurs ; chaque génération du rapport indique le moteur qui a répondu.'));

  function tuning() {
    const values = {}; let given = false;
    for (const { key, label, input } of tuningFields) {
      const text = input.value.trim();
      if (!text) { values[key] = null; continue; }
      const number = Number(text);
      if (!Number.isInteger(number)) throw new Error('Réglage du moteur : « ' + label + ' » doit être un nombre entier.');
      values[key] = number; given = true;
    }
    return given ? values : null;
  }

  function ready(set) {
    if (!set || set.cancelled) return;
    questions = set; report = null; rows.replaceChildren(); outcome.replaceChildren();
    state.textContent = counted(set.count, 'question prête', 'questions prêtes') + ' · ' + set.name;
    draw();
  }
  function row(result) {
    const [label, tone] = verdicts[result.verdict] || [result.verdict, ''];
    const failed = (result.criteres || []).filter(item => !item.ok).map(item => item.nom + ' : attendu ' + item.attendu + ', obtenu ' + item.obtenu);
    const detail = result.ignoree || result.erreur?.message || failed.join(' · ');
    const engine = result.generations || [];
    const reused = engine.reduce((sum, g) => sum + (g.tokensRepris || 0), 0);
    // What a written answer comes from: the kept tickets, a sheet of the application, or neither.
    const drawn = result.reponse?.nature === 'modele' && result.parcours?.provenance ? ' (' + result.parcours.provenance + ')' : '';
    const generated = engine.length ? ' · ' + counted(engine.length, 'génération', 'générations') + ', ' + counted(engine.reduce((sum, g) => sum + (g.tokensGeneres || 0), 0), 'token généré', 'tokens générés')
      + (reused ? ', ' + counted(reused, 'token repris du cache', 'tokens repris du cache') : '') : '';
    return el('li', { class: 'relais-bench-row' },
      el('div', { class: 'row' }, el('strong', { text: result.id }), badge(label, tone),
        result.reponse?.sansSolutionDocumentee ? badge('Sans solution documentée', 'warning') : null,
        el('span', { class: 'help', text: seconds(result.dureeS) + ' · ' + (natures[result.reponse?.nature] || result.reponse?.nature || '') + drawn + generated })),
      detail ? el('p', { class: 'help', text: detail }) : null);
  }
  async function run() {
    if (running || !questions) return;
    const controller = new AbortController(), stop = () => controller.abort();
    signal.addEventListener('abort', stop, { once: true });
    running = controller; report = null; rows.replaceChildren(); outcome.replaceChildren(); problems.replaceChildren(); draw();
    let started = null;
    try {
      const trial = tuning();
      started = await call('relais.bench.start', { niveau: level.value, varianteRecherche: trial.value, modelId: model(), reasoning: reasoning(), ...generation(), includeTexts: texts.checked, ...(source.value === 'cache' ? { source: 'cache' } : {}),
        ...(sheets() ? {} : { sheets: false }), ...(documents() ? {} : { documents: false }),
        ...(trial ? { tuning: trial } : {}), ...(shortProcess.checked ? { shortProcess: true } : {}), ...(rerank() ? { rerank: true } : {}) });
      for (let done = false; !done && !controller.signal.aborted;) {
        state.textContent = 'Question ' + formatNumber(rows.children.length + 1) + ' sur ' + formatNumber(started.total) + ' · ' + started.model + (started.source === 'cache' ? ' · bibliothèque locale' : '')
          + (started.tuning ? ' · réglage d’essai ' + started.tuning : '') + (started.shortProcess ? ' · processus court' : '') + (started.rerank ? ' · reclassement demandé' : '');
        const step = await call('relais.bench.next', { runId: started.runId }, controller.signal);
        if (step.row) rows.append(row(step.row));
        done = step.done;
      }
    } catch (error) {
      if (!controller.signal.aborted && !signal.aborted) showError(problems, error);
    } finally { signal.removeEventListener('abort', stop); }
    // An interrupted run still writes the report of the questions already replayed. When this screen was
    // left, the host is asked all the same, outside the cancelled signal, so the run is closed with its report.
    if (started && signal.aborted) { api.call('relais.bench.finish', { runId: started.runId }).catch(() => {}); return; }
    try { if (started) report = await call('relais.bench.finish', { runId: started.runId }); }
    catch (error) { if (!signal.aborted) showError(problems, error); }
    running = null;
    if (signal.aborted) return;
    if (report) conclude(started, controller.signal.aborted);
    else state.textContent = 'Le banc d’essai s’est arrêté avant son rapport.';
    draw();
  }
  function conclude(started, interrupted) {
    const totals = report.totals;
    state.textContent = (interrupted ? 'Banc interrompu · ' : 'Banc terminé · ') + counted(totals.reussies, 'réussie', 'réussies') + ', ' + counted(totals.echouees, 'échouée', 'échouées') + ', '
      + counted(totals.erreurs, 'erreur', 'erreurs') + ' sur ' + formatNumber(totals.questions) + ' · durée médiane ' + seconds(totals.dureeMedianeS)
      + (totals.sansSolutionDocumentee > 0 ? ' · ' + counted(totals.sansSolutionDocumentee, 'réponse', 'réponses') + ' sans solution documentée' : '')
      + (totals.ticketsAttendus > 0 ? ' · ticket attendu parmi les sources : ' + formatNumber(totals.ticketsAttendusTrouves) + ' sur ' + formatNumber(totals.ticketsAttendus) : '');
    const copied = el('p', { class: 'help', role: 'status' });
    outcome.replaceChildren(
      el('p', { class: 'help', text: 'Dossier du passage : ' + report.folder }),
      el('p', { class: 'help', text: 'Le rapport à transmettre contient les verdicts, les durées et le parcours de chaque réponse, en chiffres. Le journal complet, avec les réponses, reste dans ce dossier.' }),
      toolbar(
        button('Copier le rapport à transmettre', async () => { await call('app.copy', { text: report.report }); copied.textContent = 'Rapport copié dans le presse-papiers.'; }, { primary: true }),
        button('Enregistrer le rapport…', async () => {
          const saved = await call('relais.bench.save');
          if (!saved.cancelled) copied.textContent = 'Rapport enregistré : ' + saved.path;
        })), copied);
  }
  function draw() {
    const count = questions ? ' (' + counted(questions.count, 'question', 'questions') + ')' : '';
    const launch = running
      ? button('Interrompre le banc', () => running?.abort())
      : button('Lancer le banc' + count, run, { primary: true, disabled: !questions });
    panel.replaceChildren(
      el('p', { class: 'help', text: 'Le banc rejoue une liste de questions avec le modèle choisi, puis juge chaque réponse selon les critères écrits avec la question. Il lit seulement : aucune modification n’est préparée. Une réponse qui ne trouve aucune solution documentée est comptée à part.' }),
      field('Où poser les questions', source, 'GLPI en direct : avec votre session GLPI et le raisonnement choisi. Bibliothèque locale : avec les fiches conservées et les documents activés, sans appeler GLPI ; les questions posées à GLPI lui-même, une liste ou un comptage, n’y sont pas rejouées.'),
      toolbar(
        button('Questions de démarrage', async () => ready(await call('relais.bench.starter')), { disabled: !!running }),
        button('Générer depuis l’historique', async () => ready(await call('relais.bench.generate')), { disabled: !!running }),
        button('Charger des questions…', async () => ready(await call('relais.bench.load')), { icon: 'folder', disabled: !!running }),
        button('Enregistrer un modèle de fichier…', async () => { await call('relais.bench.template'); }, { disabled: !!running })),
      el('p', { class: 'help', text: 'Générer depuis l’historique : jusqu’à 200 questions tirées des tickets résolus ou clos de la bibliothèque locale qui portent une solution documentée ; un ticket clos par un texte de clôture générique n’en fait pas partie. Chacune attend son ticket parmi les sources. Elles sont confidentielles : ni leur titre ni le ticket attendu ne figurent dans le rapport à transmettre.' }),
      field('Inclure le texte des réponses et des sources dans le rapport à transmettre', texts,
        'Sans cette option, le rapport ne contient aucun texte lu dans GLPI. Avec elle, adresses, liens et numéros de téléphone sont masqués. Les noms propres restent.'),
      field('Recherche pour cet essai', trial, 'Réservé au banc. Comparez au réglage de référence à questions identiques. Les conversations habituelles ne changent pas.'),
      field('Nature du jeu', level, 'Les résultats de chaque niveau sont conservés séparément.'),
      tuningBlock, toolbar(launch), problems, state, rows, outcome, comparison);
    trial.disabled = level.disabled = !!running;
    texts.disabled = !!running; source.disabled = !!running;
    for (const item of tuningFields) item.input.disabled = !!running;
    shortProcess.disabled = !!running;
  }
  draw();
  return panel;
}
