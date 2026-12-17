import { el, button, card, toolbar, badge, confirm, formatNumber } from '../ui.js';
// The host owns OpenCode activation and reports failures and suspension.
const megabytes = bytes => formatNumber(bytes / 1e6, { maximumFractionDigits: 0 }) + ' Mo';

export function relaisHarnessCard({ api, signal, onChange = () => {} }) {
  const call = (name, args = {}) => api.call(name, args, { signal });
  let status = null, showInstall = null, off = null;
  const state = el('div', { class: 'row' }), help = el('p', { class: 'help' }), progress = el('div', { class: 'row relais-model-progress' });
  const notice = el('p', { class: 'help assistant-settings-status', role: 'status' }), actions = el('div');
  const node = card('OpenCode · Recherche et lecture',
    el('p', { class: 'help', text: 'OpenCode est indispensable au modèle local, en direct et hors connexion. Le modèle attend KBZA et son rappel, BGE et le reclasseur. En cas d’indisponibilité, la recherche continue sans modèle.' }),
    state, help, progress, notice, actions);

  async function run(name, args, done) {
    status = await call(name, args);
    if (!signal.aborted) { notice.textContent = done; draw(); }
  }
  const turnOn = label => button(label, () => run('relais.harness.enable', { on: true }, 'OpenCode est activé pour les questions avec un modèle compatible, dans chaque mode de raisonnement.'), { primary: true });
  function draw() {
    const on = status.installed && status.enabled, suspended = on && status.suspended, busy = status.install?.state === 'downloading';
    onChange(status);
    state.hidden = false; showInstall = null;
    if (!status.available) {
      state.replaceChildren(badge('Indisponible')); help.hidden = false; help.textContent = 'Ce composant n’est pas disponible sur ce poste.';
      progress.hidden = true; actions.replaceChildren(); return;
    }
    state.replaceChildren(el('strong', { text: status.name }), suspended ? badge('Suspendu', 'warning') : on ? badge(status.engineInstalled && status.modelReady ? 'Prêt pour les questions' : 'Activé, à compléter', status.engineInstalled && status.modelReady ? 'success' : 'warning') : badge(status.installed ? 'Installé, désactivé' : 'Non installé'),
      ...(status.bundled ? [badge('Inclus dans le pack')] : []), ...(status.running ? [badge('Moteur chargé', 'accent')] : []));
    help.textContent = (!status.installed ? ['Archive publiée par son éditeur (' + megabytes(status.downloadBytes) + ', licence MIT). Sa taille et son empreinte SHA-256 sont vérifiées avant l’installation.'] : [
      suspended ? 'Après plusieurs échecs, OpenCode est en pause. La prochaine question permet une nouvelle tentative.' : '',
      status.engineInstalled ? '' : 'Le serveur de modèle manque dans l’installation de l’application : réparez-la ou réinstallez-la.',
      status.modelReady ? '' : 'Le modèle compatible n’est pas prêt : choisissez et installez un modèle de conversation adapté au poste dans le catalogue.',
      on && !suspended && status.engineInstalled && status.modelReady ? 'Consultez « Traitement de la demande » sous chaque question pour vérifier son utilisation.' : '']).filter(Boolean).join(' ');
    help.hidden = !help.textContent; progress.hidden = !busy;
    if (busy) {
      const bar = el('progress', { max: 1, value: 0, 'aria-label': 'Téléchargement de ' + status.name }), label = el('span', { class: 'help' });
      showInstall = () => {
        const { received = 0, total = status.downloadBytes } = status.install || {};
        bar.max = total || 1; bar.value = Math.min(received, total);
        label.textContent = received >= total ? 'Vérification de l’empreinte SHA-256…' : received ? megabytes(received) + ' sur ' + megabytes(total) : 'Connexion au dépôt du composant…';
      };
      showInstall();
      progress.replaceChildren(bar, label, button('Interrompre', () => call('relais.harness.install.cancel'), { attributes: { 'aria-label': 'Interrompre le téléchargement de ' + status.name } }));
      actions.replaceChildren(); return;
    }
    const importArchive = button('Importer l’archive…', async () => {
      const imported = await call('relais.harness.import');
      if (!signal.aborted && !imported?.cancelled) await run('relais.harness.status', {}, 'Composant installé.');
    }, { icon: 'folder' });
    actions.replaceChildren();
    if (!status.installed) actions.append(toolbar(button('Télécharger (' + megabytes(status.downloadBytes) + ')', download, { icon: 'download', primary: true }), importArchive));
    else if (!on || suspended) actions.append(turnOn(suspended ? 'Relancer' : 'Activer'));
  }
  async function download() {
    if (!await confirm('Télécharger ' + status.name + ' ?', 'Le téléchargement de ' + megabytes(status.downloadBytes) + ' se poursuit en arrière-plan et peut être repris après une interruption.', 'Télécharger')) return;
    // Shown before the call: the host can report the end of a short download before it answers.
    status.install = { received: 0, total: status.downloadBytes, state: 'downloading' }; notice.textContent = ''; draw();
    try { await call('relais.harness.install'); }
    catch (error) {
      if (signal.aborted) return;
      if (status.install?.state === 'downloading' && !status.install.received) status.install = null;
      notice.textContent = error?.message || 'Le téléchargement n’a pas démarré.'; draw();
    }
  }
  async function load() {
    off ??= api.on('relais.harness.progress', async event => {
      if (!event || !status || signal.aborted) return;
      const started = status.install?.state !== 'downloading';
      status.install = event;
      if (event.state === 'downloading') { if (started || !showInstall) draw(); else showInstall(); return; }
      const done = event.state === 'installed' ? 'Composant installé.' : event.message || 'Le téléchargement s’est arrêté.';
      try { await run('relais.harness.status', {}, done); }
      catch (error) { if (!signal.aborted) { notice.textContent = error?.message || done; draw(); } }
    });
    try {
      const read = await call('relais.harness.status');
      if (signal.aborted) return;
      status = read;
      // A download that failed while another screen was open is still explained here.
      notice.textContent = status.install?.state === 'failed' ? status.install.message || '' : '';
      draw();
    } catch (error) { if (!signal.aborted) { notice.textContent = error?.message || 'L’état du composant n’a pas pu être lu.'; onChange({ unreadable: true }); } }
  }
  state.hidden = help.hidden = progress.hidden = true;
  return { node, load, dispose: () => off?.() };
}
