// Exercise the actual generated ES module and the untouched reference on identical inputs.
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

assert.ok(process.argv[2], 'Indiquez le dossier web généré par preview');
const modulePath = resolve(process.argv[2], 'js/pages/assistant/mots.js');
assert.match(await readFile(modulePath, 'utf8'), /await WebAssembly\.instantiate\(/);
// ui.js registers a pointer listener on import. The functions under test require no DOM.
globalThis.document = { addEventListener() {} };
const old = await import('../../web/js/pages/assistant/mots.js');
const current = await import(pathToFileURL(modulePath));
assert.deepEqual(Object.keys(current), Object.keys(old));
let checks = 0;
function compare(key, ...args) {
  assert.equal(current[key](...args), old[key](...args), key + ' · cas ' + checks);
  checks++;
}
const sheets = JSON.parse(await readFile(new URL('../../src/GlpiPilot/Resources/fiches-generales.json', import.meta.url), 'utf8'));
const texts = [undefined, null, '', '???', '« Bonjour ! »', '\ud800 ? \udfff', '1. Début 2) fin', '🐱 '.repeat(54000) + '1) lire 2. corriger'];
for (const sheet of sheets) texts.push(sheet.titre, ...sheet.questions, sheet.reponse);
for (const sep of [' ', '\n', '\r\n', '\t', '\u00a0', '\u202f', '\ufeff', '\u200b', '\u2028', '\u0085']) {
  for (const prefix of ['', 'Essai : ', '🖥 ', '1. seul ', '01. ', '« ']) {
    const steps = Array.from({ length: 14 }, (_, i) => (i + 1) + (i % 2 ? '.' : ')') + sep + '✓');
    texts.push(prefix + steps.join(sep), prefix + steps.join(' '), prefix + sep + '!? »');
  }
}
for (const text of texts) {
  compare('spaced', text);
  compare('stepped', text);
}
for (const read of [0, 1, 2, 999, 1000, 180000, 4294967295]) {
  for (const kept of [undefined, null, false, 0, 1, 10, 1000]) {
    for (const length of [0, 1, 2, 10000]) compare('workLine', {read, removed: {length}}, kept);
  }
}
compare('workLine', null);
for (const value of [undefined, null, NaN, Infinity, -Infinity, 4294967296000]) compare('seconds', value);
for (let seconds = 0; seconds < 1000; seconds++) {
  for (const fraction of [-500.01, 0, 499.99, 500, 500.01]) compare('seconds', seconds * 1000 + fraction);
}
console.log('Interface Rust/Wasm · ' + checks + ' comparaisons de texte identiques');
