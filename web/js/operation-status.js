// What the frame shows while the host works. A question to the assistant lasts while the rest goes on:
// it keeps its status and « Annuler », and never greys the application.
const QUESTIONS = ['assistant.ask', 'relais.agent.ask', 'library.relais.ask', 'relais.files.assist', 'relais.files.web', 'relais.pilot.navigate'];
const QUIET = ['app.bootstrap', 'app.ready', 'host.editor', 'identity.get', 'workplace.reminders.check', 'automation.tick', 'operations.cancel', 'library.collection.reception', 'assistant.picture.read'];
// They run on their own, from a timer or behind a page that is already filled.
const BACKGROUND = ['library.tickets.total', 'calendar.reminders.check'];
const COLLECTIONS = ['collect.run', 'collect.startup', 'library.capture'];

export function operationStatus() {
  let asking = false, working = '';
  return {
    changed({ busy, operation }) {
      const visible = busy && !QUIET.includes(operation);
      if (QUESTIONS.includes(operation)) asking = visible; else working = visible ? operation : '';
      return { asking, working: working !== '', collecting: COLLECTIONS.includes(working),
        label: working ? 'Traitement en cours…' : asking ? 'Assistant · recherche en cours…' : '' };
    },
    // Only what the person asked for is worth saying: the background catches up after the answer.
    waiting({ operation }) {
      return asking && !QUIET.includes(operation) && !BACKGROUND.includes(operation) && !operation.startsWith('relais.') ? 'En attente de la fin de la réponse de l’assistant…' : '';
    }
  };
}
