// Assistant preferences of this workstation, kept in the storage of the local interface as in 5.3. Without that
// storage the values chosen stay valid until the application closes.
// Engine selection is common to live and cached requests. Older model/rerank switches
// no longer govern it. Memory, history and source choices remain independent.
export function assistantEngines(recall = readPreference('memory') === 'on') {
  return { useModel: recall, memory: recall, rerank: true };
}
// Without a question, a model leaves the memory of the computer after five minutes. It is asked back before, as soon as somebody writes.
export const AWAKE = 240000;
const keys = {
  reasoning: 'glpi-pilot:relais:reasoning', decision: 'glpi-pilot:relais:decision-mode',
  source: 'glpi-pilot:relais:source', installation: 'glpi-pilot:relais:installation',
  sheets: 'glpi-pilot:relais:sheets', memory: 'glpi-pilot:relais:memory', learning: 'glpi-pilot:relais:learning', history: 'glpi-pilot:relais:history', documents: 'glpi-pilot:relais:documents',
  thinking: 'glpi-pilot:relais:thinking', temperature: 'glpi-pilot:relais:temperature'
};
// The first choice is the default.
const choices = { reasoning: ['balanced', 'fast', 'deep'], decision: ['auto', 'cpu', 'npu'], source: ['auto', 'live', 'cache'], sheets: ['on', 'off'], memory: ['on', 'off'], learning: ['on', 'off'], history: ['on', 'off'], documents: ['on', 'off'], thinking: ['auto', 'off', 'low', 'high', 'xhigh'] };
const session = new Map();

export function readPreference(name) {
  let value = session.get(name);
  if (!session.has(name)) {
    try { value = localStorage.getItem(keys[name]); } catch { /* Use the default until a choice is made. */ }
  }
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
