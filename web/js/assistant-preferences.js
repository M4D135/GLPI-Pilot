// Assistant preferences of this workstation, kept in the storage of the local interface as in 5.3. Without that
// storage the values chosen stay valid until the application closes.
const keys = {
  reasoning: 'glpi-pilot:relais:reasoning', decision: 'glpi-pilot:relais:decision-mode',
  source: 'glpi-pilot:relais:source', installation: 'glpi-pilot:relais:installation', model: 'glpi-pilot:relais:use-model',
  sheets: 'glpi-pilot:relais:sheets', memory: 'glpi-pilot:relais:memory', learning: 'glpi-pilot:relais:learning', history: 'glpi-pilot:relais:history', documents: 'glpi-pilot:relais:documents',
  thinking: 'glpi-pilot:relais:thinking', temperature: 'glpi-pilot:relais:temperature', rerank: 'glpi-pilot:relais:rerank'
};
// The first choice is the default.
const choices = { reasoning: ['balanced', 'fast', 'deep'], decision: ['auto', 'cpu', 'npu'], source: ['auto', 'live', 'cache'], model: ['on', 'off'], sheets: ['on', 'off'], memory: ['on', 'off'], learning: ['on', 'off'], history: ['on', 'off'], documents: ['on', 'off'], thinking: ['auto', 'off', 'low', 'high', 'xhigh'], rerank: ['off', 'on'] };
const session = new Map();

export function readPreference(name) {
  let value = session.get(name);
  try { value = localStorage.getItem(keys[name]) ?? value; } catch { /* The session value stands in. */ }
  const allowed = choices[name];
  return allowed ? (allowed.includes(value) ? value : allowed[0]) : String(value ?? '');
}

export function savePreference(name, value) {
  session.set(name, value);
  try { localStorage.setItem(keys[name], value); } catch { /* Kept for this session only. */ }
}

export function readGenerationPreference() {
  const saved = readPreference('temperature'), value = Number(saved);
  return { thinking: readPreference('thinking'), temperature: saved !== '' && saved !== 'auto' && Number.isFinite(value) && value >= 0 && value <= 2 ? value : null };
}
export function saveGenerationPreference(choice) {
  savePreference('thinking', choice.thinking);
  savePreference('temperature', choice.temperature == null ? 'auto' : String(choice.temperature));
}
