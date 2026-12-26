'use strict';
// Run the production DOM predicate against simulated native controls. No browser, network or installation.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const source = fs.readFileSync(path.join(__dirname, '../../src/GlpiPilot/Core/BrowserRelaisLiveSearch.cs'), 'utf8');
const body = source.match(/private const string LiveTextFields = """\r?\n([\s\S]*?)\r?\n\s*""";/)[1];
class Control {
  constructor(values) { Object.assign(this, values); }
  matches(query) { assert.equal(query, ':disabled'); return !!this.disabled; }
}
class HTMLSelectElement extends Control {}
class HTMLOptGroupElement extends Control {}
class HTMLInputElement extends Control {}
const fields = vm.runInNewContext(body, { HTMLSelectElement, HTMLOptGroupElement, HTMLInputElement });
const prefix = 'criteria[1][criteria][2]';
const selector = options => new HTMLSelectElement({ name: prefix + '[field]', options });
const option = (value, label, group, extra = {}) => new Control({ value, label,
  parentElement: new HTMLOptGroupElement({ label: group }), ...extra });
const follow = () => option('411', 'Contenu', 'Suivis');
const task = () => option('512', 'Description', 'Tâches');
const collect = (...options) => structuredClone(fields({ elements: [selector(options)] }));
const expected = [{ Field: '411', History: 'followup' }, { Field: '512', History: 'task' }];
assert.deepEqual(collect(option('21', 'Description', 'Ticket'), option('24', 'Solution', 'Ticket'), task(), follow()),
  [{ Field: '21', History: '' }, { Field: '24', History: '' }, ...expected]);
assert.deepEqual(collect(option('739', 'Content', 'Follow-ups'), option('849', 'Text', 'Ticket tasks')),
  [{ Field: '739', History: 'followup' }, { Field: '849', History: 'task' }]);
assert.deepEqual(collect(), []);
assert.equal(fields(null).length, 0);
for (const invalid of [
  option('57', 'Contenu', 'Suivis', { title: 'Suivi privé' }), option('58', 'Contenu', 'Suivis privés'), option('59', 'Contenu privé', 'Suivis'),
  option('60', 'Description', 'Ticket'), option('61', 'Auteur', 'Tâches'), option('62', 'Tâche', 'Tâches'),
  option('63', 'Description', 'Tâches', { disabled: true }), option('64', 'Contenu', 'Suivis', { hidden: true }),
  option('65', 'Texte', 'Suivis', { parentElement: new HTMLOptGroupElement({ label: 'Suivis', disabled: true }) }),
  option('66', 'Texte', 'Tâches', { parentElement: null }), option('1', 'Contenu', 'Suivis'),
  option('12', 'Description', 'Tâches'), option('0', 'Description', 'Tâches'), option('21', 'Texte', 'Suivis'),
  option('5e2', 'Contenu', 'Suivis'), option('777777', 'Description', 'Tâches')
]) assert.deepEqual(collect(invalid), []);
assert.deepEqual(collect(task(), option('701', 'Contenu', 'Tâches'), follow()), expected.slice(0, 1));
assert.deepEqual(collect(task(), option('512', 'Auteur', 'Ticket')), []);
assert.deepEqual(collect(task(), option('0512', 'Auteur', 'Ticket')), []);
assert.deepEqual(collect(task(), option('512', 'Description', 'Suivis')), []);
assert.deepEqual(structuredClone(fields({ elements: [selector([follow(), task()]), selector([follow()])] })), expected.slice(0, 1));

const field = selector([follow(), task()]);
field.value = '411';
const input = new HTMLInputElement({ name: prefix + '[value]', type: 'text' });
const form = { elements: [field, input] };
const criteria = [{ name: prefix, field: '411', history: 'followup' }];
assert.equal(fields(form, criteria), true);
field.options = [option('411', 'Contenu', 'Tâches')];
assert.equal(fields(form, criteria), false, 'La même valeur ne doit pas changer de groupe.');
field.options = [follow()]; input.type = 'hidden';
assert.equal(fields(form, criteria), false);
input.type = 'search'; field.disabled = true;
assert.equal(fields(form, criteria), false);
console.log('PASS GLPI · champs texte natifs, ambiguïtés, droits et relecture des suivis et tâches.');
