import { el } from '../ui.js';

// Aggregate timings only. Separate models and engines. No user identity, request, ticket or
// conversation identifier enters storage. Keep at most twelve observations per series.
const timingKey = agent => 'assistant.duration.v1.' + (agent?.modelId || agent?.selectedId || 'default');
const engines = ['OpenCode', 'Résident', 'Processus court'];
const valid = n => Number.isFinite(n) && n > 0;
const read = agent => {
  try {
    const data = JSON.parse(localStorage.getItem(timingKey(agent)));
    if (data && typeof data === 'object' && !Array.isArray(data)) return data;
  } catch { /* The duration is unknown in a view without storage. */ }
  return {};
};
const series = (data, name) => Array.isArray(data?.[name]) ? data[name].filter(valid).slice(-12) : [];
const median = values => {
  const x = [...values].sort((a,b) => a-b), i = Math.floor(x.length / 2);
  return x.length ? x.length % 2 ? x[i] : (x[i-1]+x[i])/2 : 0;
};
const seconds = ms => valid(ms) ? (ms / 1000).toLocaleString('fr-FR', { maximumFractionDigits: 2 }) + ' s' : 'inconnue';
const estimate = data => {
  const cold = series(data, 'cold'), warm = series(data, 'warm');
  return 'Médiane du chargement à froid · ' + seconds(median(cold)) + (cold.length ? ' (' + cold.length + ')' : '') +
    ' · première réponse du moteur déjà chargé · ' + seconds(median(warm)) + (warm.length ? ' (' + warm.length + ')' : '');
};

export function turnEstimate(agent) {
  const data = read(agent);
  const engine = engines.includes(data.last) ? data.last : '';
  return engine ? engine + ' · ' + estimate(data[engine]) : 'Durée du démarrage sur ce poste encore inconnue.';
}

export function recordTiming(agent, timing) {
  if (!engines.includes(timing.engine) || !valid(timing.totalMs) || timing.cold && !valid(timing.loadMs)) return '';
  const data = read(agent), saved = data[timing.engine], cold = series(saved, 'cold'), warm = series(saved, 'warm');
  const current = timing.cold ? timing.loadMs : timing.totalMs;
  const samples = timing.cold ? cold : warm, baseline = median(samples);
  const slow = samples.length >= 3 && current > 2 * baseline;
  samples.push(current);
  data.last = timing.engine;
  data[timing.engine] = { cold: cold.slice(-12), warm: warm.slice(-12) };
  try { localStorage.setItem(timingKey(agent), JSON.stringify(data)); } catch { /* Always show the actual sample. */ }
  return timing.engine + (timing.cold ? ' · chargement à froid ' : ' · moteur déjà chargé, premier appel ') + seconds(current)
    + (slow ? ' · plus de deux fois la médiane précédente (' + seconds(baseline) + ')' : '') + '. ' + estimate(data[timing.engine]);
}

export function assistantQueue() {
  const summary = el('summary', {}), content = el('ul', {});
  const node = el('details', { class: 'assistant-queue', hidden: true }, summary, content);
  let previous = '';
  function show({ agent, documents, kbza, harness }, pending) {
    const rows = [], job = documents?.job, titles = agent?.titleActivity, vectors = agent?.vectors;
    const importing = job && ['working', 'paused'].includes(job.state);
    const installing = agent?.install?.state === 'downloading' || harness?.install?.state === 'downloading';
    if (pending) rows.push('Question en cours · priorité aux consultations et à la réponse.');
    if (installing) rows.push('Installation des composants · libération automatique du moteur à la fin de la mise à jour.');
    if (importing) {
      rows.push('Documents · ' + (pending || job.state === 'paused' ? 'reprise automatique quand le moteur et le poste sont disponibles.' : 'préparation en cours.')
        + (job.total ? ' ' + job.completed + ' / ' + job.total : ''));
      for (const id of job.waiting || []) {
        const name = documents.documents?.find(d => d.id === id)?.name || 'Document en file';
        rows.push(name + (id === job.priority ? ' · prochain document.' : ' · après le document en cours.'));
      }
    }
    if (titles?.running) rows.push('Index des titres GLPI · ' + (pending || titles.state === 'paused'
      ? 'reprise au dernier point enregistré quand le portail est libre.' : 'préparation en cours.'));
    if (vectors?.working || vectors?.state === 'paused' || vectors?.state === 'indexing')
      rows.push('Index local BGE · ' + (vectors.state === 'paused' || pending || installing ?
        'reprise automatique après la question, le déverrouillage ou la mise à jour du modèle.' : 'préparation en cours.'));
    if (kbza?.working || kbza?.state === 'preparing') rows.push('Mémoire KBZA · préparation en arrière-plan, les tickets restent prioritaires.');
    const key = rows.join('\n');
    if (key === previous) return;
    previous = key;
    node.hidden = !rows.length || pending && rows.length === 1;
    summary.textContent = pending ? 'Question prioritaire · ' + Math.max(0, rows.length - 1) + ' travaux en arrière-plan' :
      'Travaux en cours ou en attente · ' + rows.length;
    content.replaceChildren(...rows.map(text => el('li', { text })));
  }
  return { node, show };
}
