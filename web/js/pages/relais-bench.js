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

export function relaisBenchPanel({ api, signal, model, reasoning, applyProfile, generation = () => ({}), sheets = () => true, documents = () => true, rerank = () => false }) {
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
  const comparer = benchComparison({api});
  const comparison = el('details', {}, el('summary', { text: 'Comparer les trois Qwen4' }), comparer);
  const series = el('div', {class:'stack'}), one = el('select', {'aria-label':'Question autonome à dupliquer'});
  const setting = select([{value:'thinking',label:'Réflexion · automatique / désactivée'},
    {value:'varianteRecherche',label:'Candidats · référence / dix'}, {value:'reasoning',label:'Recherche · rapide / approfondie'},
    {value:'rerank',label:'Reclassement · sans / avec'}], 'thinking');
  const release = el('input',{type:'checkbox'});
  const qwens = ['qwen4-35b-a3b-iq2-xxs','qwen4-35b-a3b-iq3-xxs','qwen4-35b-a3b'];
  const paragraph = text => el('p',{class:'help',text});
  let previousProfile;
  const restore = button('Restaurer mes réglages', () => {
    if (previousProfile && applyProfile) { applyProfile(previousProfile); previousProfile = null; restore.hidden = true; }
  });
  restore.hidden = true;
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
    series.replaceChildren();
    if (set.isolated) source.value = 'cache';
    one.replaceChildren(...(set.questions || []).flatMap((q,i) => q.enchaine ? [] :
      [el('option',{value:String(i),text:'Cas ' + (i+1) + (q.confidentielle ? ' · confidentiel' : ' · ' + (q.question || '').slice(0,90))})]));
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
  function plan(kind) {
    const base = { niveau:level.value, varianteRecherche:trial.value, modelId:model(), reasoning:reasoning(), ...generation(),
      includeTexts:kind === 'single' && texts.checked, source:source.value, sheets:sheets(), documents:documents(),
      tuning:tuning(), shortProcess:shortProcess.checked, rerank:rerank(), measureRelease:release.checked, paired:kind !== 'single' };
    const pair = (key, values) => values.map(value => ({...base,[key]:value}));
    if (kind === 'calibrate') return ['fast','deep'].map(mode => ({...base,calibration:true, niveau:'reglage',
      varianteRecherche:'standard', reasoning:mode, thinking:mode === 'fast' ? 'off' : 'high', measureRelease:true}));
    if (kind === 'effort') return pair('thinking',['auto','off'])
      .map(row => ({...row, calibration:true, niveau:'reglage', measureRelease:true}));
    if (kind === 'rank') return pair('varianteRecherche',['standard','wide','adaptive'])
      .map(row => ({...row, calibration:true, niveau:'reglage',measureRelease:true}));
    if (kind === 'models') {
      if (base.source !== 'cache' || questions.count !== 144)
        throw new Error('Choisissez la bibliothèque locale et chargez les 144 questions. Le portail en direct peut varier entre deux passages.');
      return pair('modelId',qwens).map(row => ({...row,measureRelease:true}));
    }
    if (kind === 'thinking') return pair('thinking',['auto','off']);
    if (kind === 'ranking') return pair('varianteRecherche',['standard','wide','adaptive']);
    if (kind === 'duplicate') {
      if (!one.value) throw new Error('Choisissez une question autonome à rejouer.');
      const choices = { thinking:['auto','off'], varianteRecherche:['standard','wide'], reasoning:['fast','deep'], rerank:[false,true] };
      return pair(setting.value,choices[setting.value]).map(row => ({...row, caseIndex:Number(one.value),measureRelease:true}));
    }
    // Keep a single replay compatible with hosts which omit implicit defaults.
    const defaults = {niveau:'inconnu',varianteRecherche:'standard',source:'live',sheets:true,documents:true,
      paired:false,tuning:null,shortProcess:false,rerank:false,measureRelease:false};
    for (const [k,v] of Object.entries(defaults)) if (base[k] === v) delete base[k];
    return [base];
  }
  function advice(results, configs, original) {
    if (!applyProfile || results.length !== 2 || !results.every(r => r.stable && r.lignes.length === 6 &&
        r.dossier.empreinteSources === results[0].dossier.empreinteSources && r.modeleId === results[0].modeleId &&
        r.dossier.poste === results[0].dossier.poste && r.lignes.every(q => ['reussie','echouee'].includes(q.verdict)))) {
      series.append(paragraph('Calibration inexploitable. Aucun réglage modifié.')); return;
    }
    const scored = results.map((r,i) => ({config:configs[i], correct:r.lignes.filter(l => l.verdict === 'reussie').length,
      time:r.lignes.reduce((sum,l) => sum+l.duree,0)}));
    const valid = scored.filter(x => x.correct > 0);
    if (!valid.length) { series.append(paragraph('Aucun cas réussi. Aucun conseil appliqué.')); return; }
    const fast = valid.slice().sort((a,b) => a.time-b.time || b.correct-a.correct)[0];
    const accurate = valid.slice().sort((a,b) => b.correct-a.correct || a.time-b.time)[0];
    const box = el('div',{class:'stack'},paragraph('Six exemples fictifs de sélection de sources. Le résultat ne prédit pas la qualité des réponses sur vos tickets.'));
    function choice(name, item) {
      const label = item.config.reasoning === 'fast' ? 'recherche rapide, réflexion désactivée' : 'recherche approfondie, réflexion élevée';
      box.append(paragraph(name + ' · ' + label + ' · ' + item.correct + '/6 · ' + seconds(item.time)),
        button('Adopter ' + name.toLowerCase(), () => {
          if (model() !== item.config.modelId) throw new Error('Le modèle sélectionné a changé. Relancez la calibration.');
          previousProfile ??= original; applyProfile(item.config); restore.hidden = false; box.remove();
        }));
    }
    if (fast === accurate) choice('Le meilleur compromis mesuré',fast);
    else { choice('Le profil rapide',fast); choice('Le profil le plus précis',accurate); }
    box.append(button('Garder mes réglages', () => box.remove())); series.append(box);
  }
  async function run(kind = 'single') {
    if (running || (!questions && !['calibrate','rank','effort'].includes(kind))) return;
    // A setting refused is said beside the form, before anything is asked to the host.
    let configs;
    try { configs = plan(kind); } catch (error) { problems.replaceChildren(); showError(problems, error); return; }
    const original = { reasoning:reasoning(), ...generation() };
    const controller = new AbortController(), stop = () => controller.abort();
    signal.addEventListener('abort', stop, { once: true });
    running = controller; report = null; rows.replaceChildren(); outcome.replaceChildren(); series.replaceChildren(); problems.replaceChildren(); draw();
    const results = [];
    let last = null;
    try {
      for (const [i,config] of configs.entries()) {
        if (controller.signal.aborted) break;
        state.textContent = 'Préparation du passage ' + (i+1) + '/' + configs.length;
        // Always obtain the run ID, even if Stop arrives during setup. The finally block closes it.
        const started = await api.call('relais.bench.start', config);
        if (started.unavailable) { series.append(paragraph(started.model + ' · modèle absent, aucun score.')); continue; }
        last = started; rows.replaceChildren();
        try {
          for (let done = false; !done && !controller.signal.aborted;) {
            state.textContent = 'Passage ' + (i+1) + '/' + configs.length + ' · question ' + (rows.children.length + 1) + '/' + started.total + ' · ' + started.model;
            const step = await call('relais.bench.next', {runId:started.runId}, controller.signal);
            if (step.row) rows.append(row(step.row));
            done = step.done;
          }
        } finally {
          report = await api.call('relais.bench.finish', {runId:started.runId});
          if (!signal.aborted) {
            series.append(paragraph('Passage ' + (i+1) + ' · ' + started.model + ' · ' + report.totals.reussies + ' réussites automatiques sur ' + report.totals.questions + ' · ' + report.folder));
            if (!controller.signal.aborted && !config.includeTexts && config.paired) results.push(report.report);
          }
        }
      }
      if (!controller.signal.aborted && results.length) {
        const viewed = comparer.loadSeries(results);
        comparison.open = true;
        if (kind === 'calibrate') advice(viewed, configs, original);
        if (kind === 'effort') series.append(paragraph('Les exemples mesurent la sélection de sources. Comparez les appels d’outil avec un jeu annoté en direct.'));
        if (kind === 'models' && (viewed.length !== 3 || new Set(viewed.map(r => r.cle)).size !== 1 || viewed.some(r => !r.stable)))
          series.append(paragraph('Comparaison incomplète ou environnement modifié. Aucun résultat commun aux trois variantes.'));
      }
    } catch (error) {
      if (!controller.signal.aborted && !signal.aborted) showError(problems, error);
    } finally {
      signal.removeEventListener('abort', stop); running = null;
      if (!signal.aborted) {
        if (report) conclude(last,controller.signal.aborted);
        else state.textContent = 'Aucun rapport produit.';
        draw();
      }
    }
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
      : button('Lancer le banc' + count, () => run(), { primary: true, disabled: !questions });
    panel.replaceChildren(
      el('p', { class: 'help', text: 'Le banc rejoue une liste de questions avec le modèle choisi, puis juge chaque réponse selon les critères écrits avec la question. Il lit seulement : aucune modification n’est préparée. Une réponse qui ne trouve aucune solution documentée est comptée à part.' }),
      field('Où poser les questions', source, 'GLPI en direct : avec votre session GLPI et le raisonnement choisi. Bibliothèque locale : avec les fiches conservées et les documents activés, sans appeler GLPI ; les questions posées à GLPI lui-même, une liste ou un comptage, n’y sont pas rejouées.'),
      toolbar(
        button('Questions de démarrage', async () => ready(await call('relais.bench.starter')), { disabled: !!running }),
        button('Générer depuis l’historique', async () => ready(await call('relais.bench.generate')), { disabled: !!running }),
        button('Charger des questions…', async () => ready(await call('relais.bench.load')), { icon: 'folder', disabled: !!running }),
        button('Enregistrer un modèle de fichier…', async () => { await call('relais.bench.template'); }, { disabled: !!running })),
      el('p', { class: 'help', text: 'Pour le jeu fictif de 144 questions, chargez le ZIP des exercices sans l’extraire. Générer depuis l’historique propose jusqu’à 200 questions tirées des tickets résolus ou clos de la bibliothèque locale qui portent une solution documentée ; un ticket clos par un texte de clôture générique n’en fait pas partie. Chacune attend son ticket parmi les sources. Elles sont confidentielles : ni leur titre ni le ticket attendu ne figurent dans le rapport à transmettre.' }),
      ...(questions?.isolated ? [paragraph('Exercices fictifs isolés. Le banc utilise uniquement les 288 tickets du ZIP, sans importer de fiche, consulter le portail ni relire vos documents. Les suivis reprennent leur tour d’origine.')] : []),
      field('Inclure le texte des réponses et des sources dans le rapport à transmettre', texts,
        'Sans cette option, le rapport ne contient aucun texte lu dans GLPI. Avec elle, adresses, liens et numéros de téléphone sont masqués. Les noms propres restent.'),
      field('Recherche pour cet essai', trial, 'Réservé au banc. Comparez au réglage de référence à questions identiques. Les conversations habituelles ne changent pas.'),
      field('Nature du jeu', level, 'Les résultats de chaque niveau sont conservés séparément.'),
      tuningBlock,field('Mesurer le démarrage à froid et la mémoire après arrêt',release,
        'Décharge le moteur avant et après le passage. Automatique pour la calibration, le rang fictif, les trois modèles et le cas isolé.'),
      toolbar(launch), running ? null : el('details',{},el('summary',{text:'Calibrer et comparer sur ce poste'}),
        paragraph('Aucun téléchargement automatique. Chaque passage conserve son propre journal. Les comparaisons excluent les textes de réponse et ne modifient pas vos conversations.'),
        toolbar(button('Calibrer sur 6 exemples fictifs',() => run('calibrate')),button('Tester les rangs fictifs',() => run('rank')),button('Auto et désactivée sur les exemples',() => run('effort'))),
        paragraph('Ces exercices utilisent des classements fictifs et le modèle choisi. La bibliothèque et GLPI restent fermés.'),
        toolbar(button('Comparer les 3 Qwen4 sur 144 cas',() => run('models'),{disabled:!questions}),
          button('Comparer auto et désactivée',() => run('thinking'),{disabled:!questions}),
          button('Comparer les 3 recherches',() => run('ranking'),{disabled:!questions})),
        field('Question autonome',one,'Deux passages isolés. Les suites sont exclues pour conserver leur contexte.'),
        field('Seule différence demandée',setting),button('Dupliquer cette question',() => run('duplicate'),{disabled:!one.value})),
      problems, state, series,restore,rows, outcome, comparison);
    release.disabled = !!running;
    trial.disabled = level.disabled = !!running;
    texts.disabled = !!running; source.disabled = !!running || !!questions?.isolated;
    for (const item of tuningFields) item.input.disabled = !!running;
    shortProcess.disabled = !!running;
  }
  draw();
  return panel;
}
