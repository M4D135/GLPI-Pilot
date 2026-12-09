import { el, button, card, field, toolbar } from '../ui.js';

export function relaisChatContextCard({ api, signal }) {
  let configuration = null, loading = null, saving = false;
  const status = el('p', { class: 'help', role: 'status' });
  const common = el('textarea', { rows: 5, maxLength: 4000, spellcheck: true, 'aria-label': 'Contexte principal commun' });
  const profiles = {};
  function profile(key, title, explanation) {
    const name = el('input', { type: 'text', maxLength: 80 });
    const context = el('textarea', { rows: 4, maxLength: 3000, spellcheck: true });
    const rules = el('textarea', { rows: 5, maxLength: 3000, spellcheck: true });
    profiles[key] = { name, context, rules };
    return el('fieldset', { class: 'assistant-chat-profile' }, el('legend', { text: title }),
      el('p', { class: 'help', text: explanation }), field('Nom du chat', name),
      field('Contexte complémentaire', context), field('Préprompt et règles', rules));
  }
  const save = button('Enregistrer les deux chats', async () => {
    if (!configuration || saving) return;
    const value = { revision: configuration.revision, mainContext: common.value };
    for (const [key, controls] of Object.entries(profiles)) value[key] = Object.fromEntries(Object.entries(controls).map(([field, control]) => [field, control.value]));
    saving = true; disabled(true); status.textContent = 'Enregistrement des contextes…';
    try {
      const result = await api.call('relais.chat.save', { configuration: value }, { signal });
      if (signal.aborted) return;
      show(result.configuration); status.textContent = 'Contextes enregistrés. La prochaine question ouvre une nouvelle conversation avec ces règles.';
    } catch (error) { if (!signal.aborted) status.textContent = error.message || 'Les contextes n’ont pas pu être enregistrés.'; }
    finally { saving = false; if (!signal.aborted) disabled(false); }
  }, { primary: true });
  const reload = button('Recharger', () => load(true), { icon: 'refresh' });
  const node = card('Contexte principal et deux chats',
    el('p', { class: 'help', text: 'Décrivez votre organisation, le rôle de l’assistant et les règles de réponse. Les deux chats conservent leurs propres échanges et leur propre mémoire. Le profil actif du poste choisit le chat et les accès autorisés.' }),
    field('Contexte principal commun aux deux chats', common, 'Ce texte est transmis aux deux chats. Placez les informations techniques internes dans le contexte du chat technique.'),
    profile('technical', 'Chat administrateur / technicien', 'Recherche dans les sources techniques autorisées, investigation, comparaison des tickets et des résultats documentés.'),
    profile('user', 'Chat utilisateurs', 'Assistance adaptée aux utilisateurs, avec les sources publiées et les droits de leur session GLPI. Le contexte technique et les conversations d’autres personnes ne sont pas transmis.'),
    el('p', { class: 'help', text: 'Les règles personnalisées ne peuvent pas élargir les droits GLPI, inventer une source ni valider une action à la place de l’utilisateur. Quand les preuves manquent, le chat demande une précision ou explique ce qui lui manque.' }),
    toolbar(save, reload), status);
  node.dataset.setting = 'assistant-chat-context';
  function disabled(value) {
    common.disabled = save.disabled = reload.disabled = value;
    for (const controls of Object.values(profiles)) for (const control of Object.values(controls)) control.disabled = value;
  }
  function show(value) {
    configuration = value; common.value = value.mainContext || '';
    for (const [key, controls] of Object.entries(profiles)) for (const [field, control] of Object.entries(controls)) control.value = value[key]?.[field] || '';
  }
  async function load(refresh = false) {
    if (loading && !refresh) return loading;
    loading = (async () => {
      disabled(true); status.textContent = 'Lecture des contextes…';
      try {
        const result = await api.call('relais.chat.status', {}, { signal });
        if (signal.aborted) return;
        if (!result.canConfigure || !result.configuration) { node.hidden = true; return; }
        show(result.configuration); disabled(false); status.textContent = 'Les modifications sont appliquées après enregistrement.';
      } catch (error) {
        if (signal.aborted) return;
        status.textContent = error.message || 'La configuration n’a pas pu être lue.'; reload.disabled = false;
      }
    })();
    return loading;
  }
  disabled(true);
  return { node, load };
}
