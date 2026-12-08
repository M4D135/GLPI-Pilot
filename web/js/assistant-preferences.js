// Assistant preferences of this workstation, kept in the storage of the local interface as in 5.3. Without that
// storage the values chosen stay valid until the application closes.
const keys = {
  reasoning: 'glpi-pilot:relais:reasoning', decision: 'glpi-pilot:relais:decision-mode',
  source: 'glpi-pilot:relais:source', installation: 'glpi-pilot:relais:installation', model: 'glpi-pilot:relais:use-model',
  sheets: 'glpi-pilot:relais:sheets', memory: 'glpi-pilot:relais:memory', documents: 'glpi-pilot:relais:documents'
};
// The first choice is the default.
const choices = { reasoning: ['balanced', 'fast', 'deep'], decision: ['auto', 'cpu', 'npu'], source: ['auto', 'live', 'cache'], model: ['on', 'off'], sheets: ['on', 'off'], memory: ['on', 'off'], documents: ['on', 'off'] };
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
