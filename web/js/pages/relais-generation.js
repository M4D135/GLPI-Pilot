import { el, field, select } from '../ui.js';

const LABELS = { auto: 'Automatique', off: 'Désactivée · réponse directe', low: 'Légère', high: 'Approfondie', xhigh: 'Maximale' };
const number = value => new Intl.NumberFormat('fr-FR', { maximumFractionDigits: 2 }).format(value);

// Reusable in settings and in a conversation. The caller owns persistence and the immutable values sent with each question.
export function relaisGenerationControls({ choice = {}, description = null, onChange = () => {}, disabled = false } = {}) {
  const thinking = select(Object.entries(LABELS).map(([value, label]) => ({ value, label })), choice.thinking || 'auto');
  thinking.dataset.generation = 'thinking';
  const automatic = el('input', { type: 'checkbox', checked: choice.temperature == null });
  automatic.dataset.generation = 'temperature-auto';
  const temperature = el('input', { type: 'number', min: '0', max: '2', step: '0.05', inputmode: 'decimal', value: choice.temperature ?? description?.effectiveTemperature ?? 0.7 });
  temperature.dataset.generation = 'temperature';
  const effective = el('p', { class: 'help', role: 'status' });
  const note = el('p', { class: 'help' });
  const error = el('p', { class: 'help', role: 'alert' });
  const node = el('div', { class: 'assistant-generation' },
    field('Réflexion du modèle', thinking, 'Ce réglage pilote le calcul du modèle. La profondeur de recherche règle séparément le nombre de recherches et de lectures. Une réflexion plus longue augmente le délai de réponse.'),
    field('Température recommandée pour le modèle et le mode', automatic),
    field('Température personnalisée', temperature, 'De 0 à 2. Une valeur basse réduit la diversité des formulations ; elle ne garantit pas la justesse. Les réponses restent vérifiées contre les sources.'),
    effective, note, error);

  function value() {
    const parsed = Number(temperature.value.replace(',', '.'));
    if (!automatic.checked && (!temperature.value.trim() || !Number.isFinite(parsed) || parsed < 0 || parsed > 2)) return null;
    return { thinking: thinking.value, temperature: automatic.checked ? null : parsed };
  }
  function redraw() {
    thinking.disabled = automatic.disabled = disabled;
    temperature.disabled = disabled || automatic.checked;
    if (automatic.checked && description && Number.isFinite(description.effectiveTemperature)) temperature.value = String(description.effectiveTemperature);
    effective.textContent = description ? generationLabel(description) : 'Le modèle appliquera le réglage choisi à la prochaine question.';
    note.textContent = description?.defaultStatus === 'measured-extractive'
      ? 'Profil du 2B retenu après les essais pour rechercher et citer : sans réflexion automatique, température recommandée 0,3. La rédaction libre n’est pas qualifiée ; l’application contrôle les sources et l’abstention.'
      : description?.defaultStatus === 'measured-synthetic'
      ? 'Profil recommandé du 9B retenu sur six cas synthétiques à froid et à chaud : réponse directe, température 0,3. La réflexion légère a demandé environ quatre fois plus de temps sans améliorer le score. La qualification Windows et des parcours complets reste distincte.'
      : description?.defaultStatus === 'measured-private'
      ? 'Profil de Qwen4 retenu après les essais sur le portable de production : il répond directement et ne réfléchit qu’aux tickets sur lesquels il hésite. « Désactivée » va au plus vite. « Approfondie » réfléchit à chaque ticket : moins de tickets hors sujet, mais une attente près de trois fois plus longue. La température des réponses directes, 0,3, vient d’essais publiés ; elle reste à mesurer sur ce portable.'
      : description?.defaultStatus === 'official-provisional'
      ? 'Valeurs de départ : celles de la carte officielle du modèle, sauf la température des réponses directes, ramenée à 0,3 pour un français plus sûr. Elles ne sont pas encore mesurées sur un poste Windows.'
      : description?.defaultStatus === 'measured' ? 'Valeurs retenues après les essais de qualité et de vitesse du pack.' : '';
    error.textContent = value() ? '' : 'Saisissez une température comprise entre 0 et 2.';
  }
  function changed() {
    redraw();
    const selected = value();
    if (selected) onChange(selected);
  }
  thinking.addEventListener('change', changed);
  automatic.addEventListener('change', changed);
  temperature.addEventListener('change', changed);
  redraw();
  return {
    node, value,
    update(next = {}) {
      if (next.choice) {
        thinking.value = LABELS[next.choice.thinking] ? next.choice.thinking : 'auto';
        automatic.checked = next.choice.temperature == null;
        if (next.choice.temperature != null) temperature.value = String(next.choice.temperature);
      }
      if ('description' in next) description = next.description;
      if ('disabled' in next) disabled = !!next.disabled;
      redraw();
    }
  };
}

export function generationLabel(description) {
  if (!description) return '';
  const mode = LABELS[description.effectiveThinking] || LABELS.auto;
  const kind = description.nativeEffort ? 'effort natif' : 'budget de réflexion';
  const temperature = Number.isFinite(description.effectiveTemperature) ? number(description.effectiveTemperature) : 'automatique';
  const tickets = { doubt: ' Tickets : réflexion en cas d’hésitation.', all: ' Tickets : réflexion sur chacun.' }[description.tickets] || '';
  return `Réflexion : ${mode.toLowerCase()}${description.effectiveThinking === 'off' ? '' : ' · ' + kind}. Température : ${temperature}${description.recommendedTemperature ? ' · recommandée' : ' · personnalisée'}.${tickets}`;
}
