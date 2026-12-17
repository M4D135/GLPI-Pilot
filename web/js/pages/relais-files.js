import { el, button, toolbar, select, field, dialog, formatNumber, isSimulation } from '../ui.js';
import { readPreference } from '../assistant-preferences.js';
import { replyComponents } from './relais-components.js';

// Keep an explicit file request out of the conversation, including its history and recall.
export function workshopIntent(text) {
  const request = String(text || '').trim().normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
  if (/^(?:peux.tu |merci de |je veux |je voudrais )?(?:rechercher?|chercher?|trouver?) (?:sur |dans |via )?(?:le |la |l.)?(?:web|internet|wikipedia|microsoft learn)\b/.test(request)) return 'web';
  if (/^(?:ouvre|affiche|montre).{0,30}\b(?:(?:ticket|demande|incident)s?|tableau de bord)\b/.test(request)) return '';
  const action = /^(?:(?:s.il te plait|merci de|peux.tu|je veux|je voudrais|aide.moi a|pourrais.tu|tu peux)[, ]+)*(?:anonymis|desidentifi|masqu|export|converti|copi|cree|redig|gener|transform|nettoi|traite|ouvr|enregistr|coll|import|sauvegard)\w*\b/;
  return action.test(request) && /\b(?:excel|fichiers?|classeur|feuille|tableau|xlsx|csv|tsv|pdf|word|docx|txt|markdown|derniere reponse)\b/.test(request) ? 'files' : '';
}

const formats = ['xlsx', 'csv', 'tsv', 'txt', 'md', 'docx', 'pdf'];
const help = text => el('p', { class: 'help', text });
const textArea = (rows, placeholder) => el('textarea', { rows, placeholder, autocomplete: 'off', spellcheck: false });
const visibleText = text => el('p', { class: 'assistant-files-text', text });
const checkbox = checked => el('input', { type: 'checkbox', checked });

export function openRelaisFiles({ api, signal, scope, session, lastAnswer, recall, section = 'files', fromChat = false }) {
  if (signal.aborted || scope.aborted || isSimulation(session) || session?.profile?.active === 'user') return;
  const controller = new AbortController(), life = controller.signal;
  const memory = () => recall && readPreference('memory') === 'on';
  const call = (name, args) => api.call(name, args, { signal: life });
  let file = null, checks = [], token = '', busy = false, approval = null;
  const progress = el('p', { role: 'status', class: 'assistant-files-progress', tabIndex: -1 });
  const errors = el('p', { role: 'alert', class: 'notice danger', hidden: true, tabIndex: -1 });
  const files = el('section', { class: 'assistant-files-panel', 'aria-label': 'Copie locale' });
  const web = el('section', { class: 'assistant-files-panel', 'aria-label': 'Recherche Web' });
  const fileTab = button('Fichiers', () => show('files'), { icon: 'folder' });
  const webTab = button('Web', () => show('web'), { icon: 'search' });
  const navigation = toolbar(fileTab, webTab);
  const workspace = el('div', { class: 'assistant-files-work' }, navigation, files, web);
  function show(next) {
    files.hidden = next !== 'files'; web.hidden = !files.hidden;
    for (const [tab, panel] of [[fileTab, files], [webTab, web]]) {
      tab.setAttribute('aria-pressed', String(!panel.hidden)); tab.classList.toggle('primary', !panel.hidden);
    }
    errors.hidden = true; progress.textContent = '';
    if (!web.hidden) publicQuery.focus();
  }
  async function run(label, work) {
    if (busy || life.aborted) return;
    busy = true; workspace.inert = true;
    errors.hidden = true; progress.textContent = label;
    try { await work(); }
    catch (error) {
      if (life.aborted) return;
      progress.textContent = '';
      if (error?.name === 'AbortError') progress.textContent = 'Opération annulée.';
      else { errors.textContent = error?.message || 'Opération interrompue.'; errors.hidden = false; errors.focus(); }
    } finally {
      busy = false; workspace.inert = false;
      if (progress.textContent === label) progress.textContent = '';
    }
  }
  function approve(title, description, exact, label) {
    if (life.aborted) return Promise.resolve(false);
    return new Promise(resolve => {
      approval = dialog(title, el('div', {}, el('p', { text: description }), visibleText(exact)), [
        { label: 'Annuler', action: close => close(false) },
        { label, primary: true, action: close => close(true) }
      ]);
      approval.element.addEventListener('pilot:closed', event => { approval = null; resolve(!life.aborted && event.detail === true); }, { once: true });
    });
  }
  async function withReceipt(target, operation, args) {
    const requestId = crypto.randomUUID(), recallAllowed = memory();
    const receipt = replyComponents({ recall: recallAllowed, privateTurn: !recallAllowed });
    target.replaceChildren(receipt.node);
    const off = api.on('relais.components', event => {
      if (!life.aborted && event?.requestId === requestId) receipt.update(event.components);
    });
    const offProgress = api.on('relais.agent.progress', event => {
      if (!life.aborted && event?.requestId === requestId && event.label) progress.textContent = event.label;
    });
    try {
      const result = await call(operation, { ...args, memory: recallAllowed, requestId, history: false, learn: false });
      receipt.finish(result.components); return result;
    } catch (error) { receipt.update(null, { stopped: true }); throw error; }
    finally { off(); offProgress(); progress.textContent = ''; }
  }

  const draft = textArea(6, 'Rédigez un nouveau texte ou collez des lignes avec leurs en-têtes…');
  const source = el('div', { class: 'assistant-files-panel' },
    el('h3', { text: 'Préparer une copie locale' }),
    toolbar(button('Choisir un fichier…', () => load('pick'), { primary: true, icon: 'folder' }),
      button('Coller un fichier, un tableau ou du texte', () => load('clipboard'))),
    help('Disque local Windows, fichier de 16 Mio maximum. Excel (.xlsx), CSV, TSV, TXT, LOG, Markdown, PDF et Word (.docx). Seule la première feuille visible est reprise. Les documents PDF et Word sont lus en texte brut. La copie reconstruit le tableau ou le texte, sans garantie de mise en page.'),
    field('Nouveau texte ou tableau', draft),
    toolbar(lastAnswer ? button('Copier la dernière réponse ici', () => insertText(lastAnswer, 'Dernière réponse')) : null,
      button('Utiliser ce texte', () => load('text'))));
  const fileSummary = el('div'), columns = el('div', { class: 'assistant-files-columns' });
  const selectedCount = el('span', { class: 'help', role: 'status' });
  const scrub = checkbox(true);
  const output = select(formats.map(value => ({ value, label: value.toUpperCase() })), 'xlsx');
  const choice = el('fieldset', { class: 'assistant-files-panel' }, el('legend', { text: 'Colonnes dont le contenu sera masqué' }),
    toolbar(button('Suggestions locales', () => setColumns(file.suggested)), button('Tout masquer', () => setColumns(checks.map((_, i) => i))),
      button('Tout décocher', () => setColumns([])), selectedCount), columns);
  const options = el('div', { class: 'assistant-files-panel', hidden: true },
    toolbar(button('Changer de source', reset), button('Nouveau texte', () => reset(true))), fileSummary, choice,
    el('label', {}, scrub, ' Détecter et masquer aussi les données sensibles reconnues dans le texte'),
    help('Le masquage efface le contenu des colonnes cochées. La détection automatique peut oublier des données ou masquer des valeurs utiles. Vérifiez aussi les en-têtes et les zones libres. L’anonymat n’est pas garanti.'),
    field('Format de la copie', output));
  const instruction = textArea(2, 'Ex. Masque les noms et les coordonnées puis prépare une copie Excel.');
  const proposal = el('div', { class: 'assistant-files-panel' });
  const instructionLabel = el('h3');
  const advice = el('div', { class: 'assistant-files-panel' }, instructionLabel,
    help('Facultatif. Donnez uniquement une consigne non confidentielle. OpenCode utilise le rappel KBZA. Pour un tableau, les en-têtes servent au choix des colonnes. Vérifiez qu’ils sont publics. Aucun nom de fichier ni contenu des lignes n’est joint à la consigne.'),
    field('Consigne pour OpenCode', instruction, '2 000 caractères maximum. Les réglages proposés restent modifiables.'),
    memory() ? toolbar(button('Demander une proposition', assist, { icon: 'spark' }))
      : help('Rappel KBZA désactivé. Les outils manuels restent disponibles sans modèle.'), proposal);
  const preview = el('div', { class: 'assistant-files-panel' });
  const previewAction = button('Voir l’aperçu de la copie', makePreview, { primary: true });
  const saved = el('div', { class: 'assistant-files-panel' });
  files.append(help('Traitement local, hors historique de conversation. Les cellules ne sont pas envoyées à KBZA. Le fichier d’origine reste intact.'),
    source, options, advice, previewAction, preview, saved);
  function invalidate() {
    token = ''; preview.replaceChildren();
    selectedCount.textContent = formatNumber(checks.filter(box => box.checked).length) + ' / ' + formatNumber(checks.length) + ' cochées';
  }
  function setColumns(indices) {
    const selected = new Set(indices || []);
    checks.forEach((box, i) => { box.checked = selected.has(i); }); invalidate();
  }
  function renderFile() {
    source.hidden = !!file; options.hidden = previewAction.hidden = !file; advice.hidden = false;
    instructionLabel.textContent = file ? 'Faire proposer les réglages par OpenCode' : 'Faire rédiger un nouveau texte par OpenCode';
    instruction.placeholder = file ? 'Ex. Masque les noms et les coordonnées et propose un format Excel.' : 'Ex. Rédige une fiche de procédure de remplacement d’écran.';
    checks = []; columns.replaceChildren(); fileSummary.replaceChildren(); proposal.replaceChildren(); saved.replaceChildren(); instruction.value = '';
    invalidate();
    if (!file) return;
    fileSummary.append(el('strong', { text: file.name }), help(formatNumber(file.rows) + ' lignes · ' + formatNumber(file.headers.length) + ' colonnes'),
      ...(file.warnings || []).map(text => el('p', { class: 'notice warning', text })));
    choice.hidden = !file.tabular || !file.headers.length;
    if (!choice.hidden) file.headers.forEach((name, i) => {
      const box = checkbox(false); checks.push(box);
      columns.append(el('label', {}, box, ' ' + (i + 1) + '. ' + (name || '(sans titre)')));
    });
    output.value = file.tabular ? 'xlsx' : 'txt'; scrub.checked = true; setColumns(file.suggested);
  }
  options.addEventListener('change', invalidate);
  async function reset(empty = false) {
    await run('Retrait de la copie locale…', async () => {
      if (file) await call('relais.files.clear', { id: file.id });
      file = null; if (empty === true) draft.value = ''; renderFile();
    });
  }
  async function insertText(text, title) {
    if (busy || life.aborted || !text) return;
    if ((file || draft.value.trim()) && !await approve('Remplacer le travail en cours ?', 'La source et le brouillon de cet atelier seront remplacés. Les fichiers sur disque restent intacts.', title, 'Remplacer')) return;
    if (file) await reset();
    if (file || life.aborted) return;
    draft.value = text; show('files'); draft.focus(); draft.scrollIntoView({ block: 'nearest' });
  }
  function load(kind) {
    return run('Lecture de la copie locale…', async () => {
      if (kind === 'text' && !draft.value.trim()) throw new Error('Rédigez ou collez d’abord le texte à utiliser.');
      if (kind === 'text' && JSON.stringify({ source: kind, text: draft.value }).length > 4 * 1024 * 1024 - 512)
        throw new Error('Ce texte dépasse la capacité de la zone de saisie. Copiez-le puis utilisez « Coller un fichier, un tableau ou du texte » depuis Windows.');
      const result = await call('relais.files.load', { source: kind, ...(kind === 'text' ? { text: draft.value } : {}) });
      if (result.cancelled) { progress.textContent = 'Sélection annulée.'; return; }
      if (!result.id) throw new Error('La lecture de la copie n’a pas été confirmée.');
      if (life.aborted) { void api.call('relais.files.clear', { id: result.id }).catch(() => {}); return; }
      file = result; renderFile();
      progress.textContent = 'Copie chargée. Vérifiez les réglages avant l’aperçu.';
    });
  }
  function assist() {
    return run('OpenCode attend la vérification du rappel KBZA…', async () => {
      const question = instruction.value.trim();
      if (!question) throw new Error('Saisissez une consigne non confidentielle.');
      if (question.length > 2000) throw new Error('Limitez la consigne à 2 000 caractères.');
      if (!memory()) throw new Error('Le rappel KBZA est désactivé. Vous pouvez préparer la copie manuellement.');
      const result = await withReceipt(proposal, 'relais.files.assist', { ...(file ? { id: file.id } : {}), question });
      if (result.message) proposal.prepend(visibleText(result.message));
      if (!file && result.content) {
        const response = textArea(5, 'Texte proposé'); response.value = result.content;
        proposal.append(field('Proposition à relire', response), toolbar(button('Reprendre dans le brouillon', () => insertText(response.value, 'Proposition OpenCode'))));
      } else if (file && formats.includes(result.format) && Array.isArray(result.columns)) {
        const indices = [...new Set(result.columns.filter(i => Number.isInteger(i) && checks[i]))];
        const description = indices.map(i => (i + 1) + '. ' + file.headers[i]).join(', ') || 'aucune colonne';
        proposal.append(help(description + ' · ' + result.format.toUpperCase() + ' · détection ' + (result.scrub ? 'activée' : 'désactivée')),
          toolbar(button('Appliquer ces réglages', () => {
            output.value = result.format; scrub.checked = result.scrub === true; setColumns(indices);
            progress.textContent = 'Proposition appliquée. Vérifiez les choix avant l’aperçu.'; options.scrollIntoView({ block: 'nearest' });
          })));
      }
    });
  }
  function makePreview() {
    return run('Création de l’aperçu…', async () => {
      invalidate();
      const selected = checks.flatMap((box, i) => box.checked ? [i] : []);
      const result = await call('relais.files.preview', { id: file.id, columns: selected, scrub: scrub.checked, format: output.value });
      if (!result.token || !Array.isArray(result.preview)) throw new Error('L’aperçu n’a pas été confirmé.');
      token = result.token;
      const rows = result.preview.slice(0, 5).map(row => el('tr', {}, ...row.slice(0, 20).map(text => el('td', { text }))));
      const headings = result.preview[0]?.slice(0, 20).map((_, i) => el('th', {
        scope: 'col', text: 'Colonne ' + (i + 1) + (selected.includes(i) ? ' · masquée' : '')
      })) || [];
      const protection = formatNumber(selected.length) + ' colonnes masquées · détection ' + (scrub.checked ? 'activée' : 'désactivée');
      preview.append(el('h3', { text: 'Aperçu de la copie ' + output.value.toUpperCase() }),
        help(protection + '. Affichage limité à 5 lignes et 20 colonnes. Vérifiez la copie complète avant toute diffusion.'),
        el('div', { class: 'assistant-files-preview', tabIndex: 0 }, el('table', { class: 'data-table', 'aria-label': 'Aperçu de la copie' }, el('thead', {}, el('tr', {}, ...headings)), el('tbody', {}, ...rows))),
        toolbar(button('Enregistrer une copie…', () => save(protection), { primary: true, icon: 'download' })));
      preview.scrollIntoView({ block: 'nearest' });
    });
  }
  async function save(protection) {
    const expected = token;
    if (!expected || !await approve('Enregistrer la copie ?', 'Seul un extrait est affiché. La copie complète peut encore contenir des données sensibles.', output.value.toUpperCase() + ' · ' + protection, 'Choisir la destination…')) return;
    return run('Enregistrement de la copie…', async () => {
      if (!token || token !== expected) throw new Error('Les options ont changé. Recréez l’aperçu.');
      invalidate();
      const result = await call('relais.files.save', { token: expected, confirmed: true });
      if (result.cancelled) { progress.textContent = 'Enregistrement annulé. Recréez l’aperçu pour réessayer.'; return; }
      if (!result.saved) throw new Error('L’enregistrement n’a pas été confirmé. Recréez l’aperçu pour réessayer.');
      options.hidden = previewAction.hidden = advice.hidden = true;
      saved.replaceChildren(visibleText('Copie enregistrée · ' + result.name),
        toolbar(button('Ouvrir le dossier', () => run('Ouverture du dossier…', () => call('relais.files.folder', { id: file.id })), { icon: 'folder' }),
          button('Préparer une autre copie', () => reset())));
      saved.scrollIntoView({ block: 'nearest' });
    });
  }

  const publicQuery = textArea(3, 'Saisissez uniquement des termes publics…');
  const webResult = el('div', { class: 'assistant-files-panel' });
  web.append(el('h3', { text: 'Rechercher des informations publiques' }),
    help('Après confirmation, seule la requête saisie ici est envoyée à Microsoft Learn et Wikipédia en français. Aucune reprise automatique du chat, de la mémoire, des fichiers ou des résultats.'),
    field('Requête publique', publicQuery, '300 caractères maximum. Excluez noms, identifiants, adresses internes, tickets et informations confidentielles.'),
    toolbar(button('Rechercher sur le Web…', () => search(false), { primary: true, icon: 'search' }),
      button('Ouvrir Bing dans le navigateur…', () => search(true), { icon: 'arrow' })), webResult);
  async function search(browser) {
    const question = publicQuery.value.trim();
    if (!question) { errors.textContent = 'Saisissez une requête publique.'; errors.hidden = false; publicQuery.focus(); return; }
    if (question.length > 300) { errors.textContent = 'Limitez la requête publique à 300 caractères.'; errors.hidden = false; publicQuery.focus(); return; }
    const destination = browser ? 'Bing dans le navigateur' : 'Microsoft Learn et Wikipédia en français';
    if (!await approve('Confirmer la requête publique', 'Vérifiez que ce texte ne contient aucune donnée interne. Il sera envoyé à ' + destination + '.', question, 'Envoyer cette requête')) return;
    return run('Recherche Web en cours…', async () => {
      if (browser) { await call('relais.files.browse', { question, confirmed: true }); return; }
      const result = await withReceipt(webResult, 'relais.files.web', { question, confirmed: true });
      webResult.prepend(el('strong', { text: question }), visibleText(result.message || ''));
      if (result.content || result.sources?.length) {
        const content = textArea(7, 'Résultat Web');
        content.value = result.content || result.sources.map(item => [item.title, item.excerpt, item.url].join('\n')).join('\n\n');
        webResult.append(field(result.content ? 'Sélection à vérifier et à modifier' : 'Tous les extraits, sans sélection du modèle', content),
          toolbar(button('Reprendre dans Fichiers', () => insertText(content.value, 'Résultat de recherche Web'))));
      }
      for (const item of result.sources || []) {
        const title = el('strong', { text: item.title });
        const link = button('Ouvrir la source', () => run('Ouverture de la source…', () => call('relais.files.link', { url: item.url })), { icon: 'arrow' });
        webResult.append(el('article', { class: 'card' }, title, help(item.url), visibleText(item.excerpt), toolbar(link)));
      }
    });
  }

  const modal = dialog('Fichiers et Web', el('div', { class: 'assistant-files-panel' },
    fromChat ? help('Votre demande a ouvert l’atelier sans être envoyée au chat. Saisissez ici une consigne adaptée, sans information privée.') : null,
    errors, progress, workspace));
  modal.element.classList.add('assistant-files-dialog');
  const close = () => modal.close();
  signal.addEventListener('abort', close, { once: true }); scope.addEventListener('abort', close, { once: true });
  modal.element.addEventListener('pilot:closed', () => {
    controller.abort(); approval?.close(false);
    signal.removeEventListener('abort', close); scope.removeEventListener('abort', close);
    if (file) void api.call('relais.files.clear', { id: file.id }).catch(() => {});
    file = null; draft.value = instruction.value = publicQuery.value = ''; workspace.replaceChildren();
  }, { once: true });
  renderFile(); show(section);
}
