import { button, dialog, el, field, select } from './ui.js';

const profiles = [
  { value: 'admin', label: 'Administrateur' },
  { value: 'tech', label: 'Technicien' },
  { value: 'user', label: 'Utilisateur' }
];

export function agentProfileControls(api, profile, signal) {
  if (!profile) return [];
  const allowed = profiles.filter(option => profile.choices?.includes(option.value));
  const controls = [];
  async function change(operation, args) {
    const result = await api.call(operation, args, { signal });
    if (!signal.aborted && result.session)
      window.dispatchEvent(new CustomEvent('pilot:profile-session', { detail: result.session }));
  }
  if (allowed.length > 1) {
    const picker = select(allowed, profile.active);
    picker.addEventListener('change', async () => {
      picker.disabled = true;
      try { await change('profile.select', { audience: picker.value }); }
      catch (error) {
        picker.value = profile.active;
        if (!signal.aborted) picker.closest('.field').append(el('p', { class: 'notice danger', role: 'alert', text: error.message }));
      } finally { picker.disabled = false; }
    });
    controls.push(field('Vue de travail', picker));
  }
  if (profile.canConfigure) controls.push(button('Profil du poste', () => {
    const assigned = select(profiles, profile.assigned);
    dialog('Profil du poste', el('div', {}, field('Profil attribué', assigned),
      el('p', { class: 'help', text: 'Cette attribution est enregistrée dans Windows. Les droits du compte GLPI continuent de s’appliquer.' })), [
      { label: 'Annuler', action: close => close() },
      { label: 'Enregistrer l’attribution', primary: true, action: async close => {
        await change('profile.configure', { assigned: assigned.value }); close();
      } }
    ]);
  }, { icon: 'settings' }));
  return controls;
}
