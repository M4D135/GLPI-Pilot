import assert from 'node:assert/strict';
import test from 'node:test';
import { operationStatus } from '../../web/js/operation-status.js';

test('a question keeps its status and never greys the application', () => {
  const status = operationStatus();
  for (const operation of ['assistant.ask', 'relais.agent.ask', 'library.relais.ask']) {
    const asked = status.changed({ busy: true, operation });
    assert.deepEqual([asked.asking, asked.working, asked.label], [true, false, 'Assistant · recherche en cours…']);
    assert.equal(status.changed({ busy: false, operation }).label, '');
  }
});
test('a short operation during a question does not end its status', () => {
  const status = operationStatus();
  status.changed({ busy: true, operation: 'assistant.ask' });
  assert.equal(status.changed({ busy: true, operation: 'calendar.save' }).working, true);
  const after = status.changed({ busy: false, operation: 'calendar.save' });
  assert.deepEqual([after.asking, after.working, after.label], [true, false, 'Assistant · recherche en cours…']);
  assert.equal(status.changed({ busy: false, operation: 'assistant.ask' }).asking, false);
});
test('without a question the frame reports a collection as before, and says nothing of the background', () => {
  const status = operationStatus();
  assert.deepEqual(status.changed({ busy: true, operation: 'collect.run' }), { asking: false, working: true, collecting: true, label: 'Traitement en cours…' });
  assert.equal(status.changed({ busy: false, operation: 'collect.run' }).label, '');
  assert.equal(status.changed({ busy: true, operation: 'automation.tick' }).working, false);
  assert.equal(status.changed({ busy: true, operation: 'assistant.picture.read' }).working, false, 'the words of a pasted picture never grey the application');
});
test('an operation that waits for the answer is announced only during a question, and only if the person asked for it', () => {
  const status = operationStatus();
  assert.equal(status.waiting({ operation: 'collect.run' }), '');
  status.changed({ busy: true, operation: 'assistant.ask' });
  assert.match(status.waiting({ operation: 'collect.run' }), /réponse de l’assistant/);
  for (const operation of ['relais.warm', 'library.tickets.total', 'calendar.reminders.check']) assert.equal(status.waiting({ operation }), '');
});
