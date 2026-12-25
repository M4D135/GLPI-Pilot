import { formatNumber } from '../../ui.js';

// Every sentence of the assistant's page. The host gives facts and texts; the words around them are written here.
export const words = {
  title: 'Assistant', technician: 'Technicien', requester: 'Demandeur', modes: 'Mode de l’assistant',
  preview: 'Vous voyez ce que verrait un demandeur.', leavePreview: 'Revenir au mode Technicien',
  fresh: 'Nouvelle question', more: 'Autres outils de l’assistant',
  menu: { knowledge: 'Savoir', trial: 'Tester l’assistant', history: 'Questions précédentes', workshop: 'Atelier : fichiers, web, actions', former: 'Conversation et suivi de mes demandes',
    settings: 'Réglages', free: 'Libérer la mémoire du poste' },
  back: 'Revenir à l’assistant',
  welcome: 'Que cherchez-vous ?', welcomeHelp: 'Un symptôme, une erreur, un numéro de ticket, ou un texte à écrire.',
  aboutTicket: 'Enquêter sur ce ticket', ticketAsked: id => `Comment résoudre le ticket ${id} ?`, tellTicket: 'Résumer ce ticket', tellAsked: id => `Résume le ticket ${id}`, dropTicket: 'Ne plus partir de ce ticket', ticket: 'Ticket',
  input: 'Votre message', send: 'Envoyer',
  hints: { empty: 'Décrivez le problème, collez le message d’erreur ou une capture d’écran', working: 'Ajoutez une précision, elle sera prise en compte', answer: 'Donnez une précision', letter: 'Demandez un changement (plus court, en anglais), ou décrivez un problème', requester: 'Ce que vous vouliez faire, ce qui s’est passé, ou une capture d’écran du message', requesterMore: 'Vous pouvez aussi m’écrire ici' },
  tooLong: 'Votre message dépasse 4 000 caractères. Gardez l’essentiel.',
  picture: { reading: 'Je lis le texte de l’image sur ce poste…', read: 'Texte lu dans l’image, sur ce poste. Relisez-le, surtout les codes et les chemins.', none: 'Aucun texte lisible dans cette image. Recadrez-la sur le message, ou recopiez-le.',
    unread: 'Cette image n’a pas pu être lue.', long: count => `Cette image contient trop de texte (${count.toLocaleString('fr-FR')} caractères).`, crop: 'Recadrez-la sur le message d’erreur : Windows + Maj + S.', copy: 'Recopiez le message affiché.' },
  stages: ['Je cherche', 'Je lis', 'Je compare', 'J’écris'], stageList: 'Étapes de la recherche',
  starting: 'La question part…', wait: 'Vous pouvez continuer à travailler.', stop: 'Arrêter',
  thought: 'Réflexion de l’assistant', thoughtNote: 'Ses notes de travail, non vérifiées. Seule la réponse est contrôlée.',
  drafts: 'Premières pistes', draftNote: 'vérification en cours', writing: 'rédaction en cours', facts: 'Ce que l’application a fait',
  told: 'Vous avez précisé :',
  source: { glpi: 'D’après GLPI', copy: 'D’après votre copie de GLPI', help: 'D’après l’aide', notes: 'D’après les notes du service' },
  close: 'cas proches, à comparer avec le vôtre',
  nothing: 'Je n’ai rien trouvé dans les tickets que votre session peut lire.', apart: 'Aucun ticket résolu ne décrit ce problème.', nothingNext: 'Une précision peut suffire : le message exact, l’application, depuis quand.',
  tried: 'Ce qui avait réglé les cas proches, vous l’avez déjà essayé.',
  choice: 'Un seul mot ne suffit pas pour trouver le bon remède : dites ce qui se passe, ou choisissez un problème déjà réglé.', choices: 'Problèmes déjà réglés sur ce sujet', choose: title => `Chercher comment régler : ${title}`,
  advice: 'Conseil général, à vérifier', adviceNote: 'ne vient pas de vos tickets',
  caution: 'Avant d’agir :', decide: 'Pour trancher :', yes: 'Oui', no: 'Non', unknown: 'Je ne sais pas',
  worked: 'A réglé', failed: 'Sans effet', undo: 'Annuler', failedNote: 'Sans effet, noté dans le carnet',
  past: { worked: '« A réglé » déjà noté ici', failed: '« Sans effet » déjà noté ici' },
  settled: 'Réglé. Le suivi et la solution sont prêts à relire.', settledAlone: 'Réglé. Le texte du suivi est prêt à relire.', readSolution: 'Relire la solution', readFollowUp: 'Relire le suivi',
  exhausted: 'Aucun de ces gestes n’a marché. Je cherche plus loin.',
  // The first two are read by the host, which looks further instead of telling the same gestures again.
  exhaustedAsked: 'Aucune de ces pistes n’a marché', anotherAsked: 'Une autre piste', anotherLead: 'Je cherche une autre piste, sans redire les précédentes.',
  proof: { problem: 'Problème', done: 'Ce qui a été fait', text: 'Texte exact', also: 'Réglés de la même façon', open: 'Ouvrir le ticket', page: 'Lire la preuve' }, proofs: 'Les tickets cités',
  others: count => count > 1 ? `${count} autres cas proches` : 'Un autre cas proche',
  closest: count => count > 1 ? 'Les cas les plus proches, à comparer avec le vôtre' : 'Le cas le plus proche, à comparer avec le vôtre',
  ongoing: count => count > 1 ? `${count} tickets encore ouverts parlent de ce problème` : 'Un ticket encore ouvert parle de ce problème',
  ongoingNote: count => count > 1 ? 'Aucun ne dit encore comment le régler.' : 'Il ne dit pas encore comment le régler.',
  shared: (count, since) => `${count} tickets ouverts depuis ${since} ressemblent à ce problème`, sharedMore: count => count > 1 ? `Et ${count} autres tickets.` : 'Et un autre ticket.',
  sharedNote: 'Peut-être une panne commune : vérifiez le service concerné avant d’intervenir poste par poste.',
  kinds: { solution: 'solution du ticket', followup: 'suivi du ticket', article: 'aide publiée', sheet: 'fiche générale', note: 'note du service' }, sheetNamed: title => `Fiche « ${title} »`,
  notices: {
    failed: 'Je n’ai pas pu rédiger cette fois. Voici ce que disent vos tickets.', failedAlone: 'Je n’ai pas pu répondre cette fois.',
    absent: 'Ce poste ne peut pas rédiger. Voici ce que disent vos tickets.', stopped: 'Arrêté à votre demande. Voici ce que j’avais déjà trouvé.', stoppedAlone: 'Arrêté à votre demande.', dropped: 'La recherche a été interrompue. Voici ce que j’avais déjà trouvé.', droppedAlone: 'La recherche a été interrompue.',
    copy: 'GLPI ne répond pas. Seuls les tickets copiés sur ce poste ont été cherchés.', forgotten: 'Je n’ai pas pu relire nos échanges précédents. Seul ce que montre cette page a compté.',
    changed: 'La session a changé : la réponse précédente a été retirée.', handed: 'Cette demande vise GLPI lui-même.'
  },
  retry: 'Réessayer', resume: 'Reprendre', recheck: 'Vérifier de nouveau', configure: 'Régler l’assistant', openWorkshop: 'Ouvrir l’atelier',
  openOrder: id => `Ouvre le ticket #${id}`,
  asideReason: { silent: 'ne dit pas comment il a été réglé', far: 'parle d’autre chose', tried: 'déjà essayé ici' },
  work: { aside: 'Tickets écartés', removed: 'Phrases retirées après contrôle', cut: 'Le texte du modèle dépassait la longueur prévue : seules ses phrases entières ont été gardées.', engines: 'Moteurs et durées', took: 'Durée totale', none: 'Aucun ticket écarté, aucune phrase retirée.' },
  engines: { opencode: 'OpenCode', kbza: 'KBZA', meaning: 'BGE', rerank: 'Reclasseur' },
  letter: { label: 'Texte à relire', copy: 'Copier le texte', search: 'Chercher dans les tickets résolus', close: 'Fermer ce texte', explain: 'Expliquer quand même', cut: 'Arrêté à votre demande : ce texte est incomplet.' },
  notebook: 'Carnet d’essais', notebookHelp: 'Vos résultats remplissent le suivi.', onlyHere: 'Gardé dans cette conversation seulement.', notebookFold: count => 'Carnet : ' + plural(count, 'essai noté', 'essais notés'),
  actions: { group: 'Que faire de cette réponse', copy: 'Copier', copied: 'Copié', notCopied: 'Le texte n’a pas pu être copié.', followUp: ['Préparer un suivi', 'Suivi'], message: ['Message au demandeur', 'Message'], another: ['Autre piste', 'Autre piste'] },
  sheet: { followUp: 'Relire le suivi', solution: 'Relire la solution', message: 'Relire le message au demandeur', label: 'Texte à relire',
    note: 'Rien n’est écrit dans GLPI avant votre confirmation.', alone: 'Copiez ce texte dans le ticket concerné.', later: 'GLPI ne répond pas. Copiez ce texte pour plus tard.',
    prepareFollowUp: id => `Préparer l’ajout au ticket #${id}`, prepareSolution: id => `Préparer la solution du ticket #${id}`, confirm: 'Confirmer dans GLPI', previewed: 'Voici ce qui sera écrit. Relisez, puis confirmez.',
    blank: '[à compléter]', fill: 'Complétez ou retirez « [à compléter] » avant d’écrire dans GLPI.', expired: 'L’aperçu a expiré. Préparez-le de nouveau.', long: 'Ce texte dépasse 1 900 caractères. Raccourcissez-le, ou copiez-le dans GLPI.', alreadySent: id => `Déjà ajouté au ticket #${id}. Changez le texte pour en ajouter un autre.`, outcome: (id, message) => `Ticket #${id} : ${message}`, cancel: 'Fermer', form: 'Ouvrir le formulaire GLPI', readForm: 'Relire le formulaire ouvert', refused: 'GLPI n’a pas pu préparer cet ajout. Copiez le texte dans le ticket.' },
  announce: { search: 'Recherche dans vos tickets.', found: count => plural(count, 'piste trouvée.', 'pistes trouvées.'), ready: 'Réponse prête.', failed: 'La réponse n’a pas abouti.', stopped: 'Arrêté.',
    noted: 'Noté sans effet. Geste suivant ouvert.', settled: 'Noté réglé. Le suivi est prêt.', undone: 'Annulé.', shown: ticket => `Ticket ${ticket} montré à côté.` },
  freed: 'Mémoire libérée. La prochaine réponse demandera un peu plus de temps.', freeing: 'Libérer la mémoire du poste ?',
  freeHelp: 'La question en cours sera arrêtée. Rien n’est effacé. La prochaine réponse demandera un peu plus de temps.',
  history: 'Questions précédentes', resumed: 'Conversation reprise. Votre prochain message la continue.', reread: 'Conversation à relire. Votre prochain message commence une nouvelle question.', you: 'Vous', assistant: 'Assistant', withheld: 'Message masqué : ses sources ne sont plus accessibles dans votre session.'
};

// The requester reads one thing at a time, and no word of the trade.
export const plain = {
  hello: 'Bonjour. Que se passe-t-il ?', who: 'Je suis l’assistant automatique du service informatique. Dites-moi ce que vous vouliez faire et ce qui s’est passé.',
  password: 'N’écrivez jamais un mot de passe ici.', status: 'Où en est ma demande ?', ask: 'Je préfère envoyer une demande',
  looking: 'Je cherche dans l’aide du service.', keep: 'Cela peut prendre un moment. Vous pouvez faire autre chose.',
  tryThis: 'Essayez ceci', advice: 'Conseil général, à vérifier', from: 'D’après', works: 'Ça marche', fails: 'Ça ne marche pas',
  ready: 'Si cela ne suffit pas, votre demande sera déjà remplie. Rien ne part sans vous.',
  good: 'Très bien. Bonne journée.', goodNote: 'Je note que ce geste a marché. Rien n’a été envoyé.', another: 'Signaler autre chose',
  request: 'Votre demande est prête. Relisez-la.', blank: 'Votre demande', blankNote: 'Décrivez ce qui bloque et depuis quand. Rien ne part sans vous.', requestNote: 'J’ai noté ce que vous m’avez dit et ce que vous avez essayé. Corrigez ce qu’il faut.',
  nothing: 'Je n’ai pas trouvé d’aide sur ce problème.', exhausted: 'Je n’ai pas d’autre aide sur ce problème.', failed: 'Je n’ai pas pu répondre cette fois.',
  connect: 'Me connecter à GLPI', connectNote: 'Connectez-vous à GLPI pour lire l’aide du service et envoyer une demande.',
  requested: 'Une demande a déjà été préparée dans GLPI pour ce problème.',
  previewRequest: 'En aperçu, rien ne peut être envoyé. Vous pouvez copier ce texte.', back: 'Revenir', blocked: 'Ce qui bloque :', tried: 'Déjà essayé, sans effet :', subject: 'Demande d’assistance',
  alert: 'Ce texte est écrit d’avance par le service informatique.', alertAsk: 'Préparer aussi une demande écrite'
};

export function plural(count, one, many) { return formatNumber(count) + ' ' + (count > 1 ? many : one); }
export const seconds = ms => plural(Math.max(1, Math.round(ms / 1000)), 'seconde', 'secondes');
export function shortDate(value) {
  const date = value ? new Date(value) : null;
  return date && !Number.isNaN(date.getTime()) ? new Intl.DateTimeFormat('fr-FR', { day: 'numeric', month: 'short', year: 'numeric' }).format(date) : '';
}
/** « 08:32 », « hier 16:05 »: a ticket at the hour that GLPI wrote, with its day once the answer has been on the screen for longer. */
export function hourLine(value) {
  const date = new Date(value), days = Math.round((new Date().setHours(0, 0, 0, 0) - new Date(date).setHours(0, 0, 0, 0)) / 864e5);
  return (days > 1 ? 'le ' + shortDate(date) + ' ' : days === 1 ? 'hier ' : '') + date.toLocaleTimeString('fr-FR', { hour: '2-digit', minute: '2-digit' });
}
/** « En attente, vu le 4 nov. 2026 »: the state of an open ticket changes, and GLPI showed it on that day. */
export const stateLine = item => [item.status, shortDate(item.seen) && 'vu le ' + shortDate(item.seen)].filter(Boolean).join(', ');
/** « 9 tickets lus, 3 retenus, 1 phrase retirée » */
export function workLine(work, kept) {
  if (!work?.read) return 'Aucun ticket lu';
  const removed = work.removed?.length || 0;
  // Without a number, nothing was to be kept yet.
  return [plural(work.read, 'ticket lu', 'tickets lus'), kept ? plural(kept, 'retenu', 'retenus') : kept === 0 ? 'aucun retenu' : '',
    removed ? plural(removed, 'phrase retirée', 'phrases retirées') : ''].filter(Boolean).join(', ');
}
/** How often a gesture settled this problem, and what was noted of it here. A close case is never told as a proof. */
export function timesLine(gesture) {
  const source = gesture.sources[0], kind = words.kinds[source?.kind] || '';
  const times = !source?.ticket ? kind : gesture.sure ? 'A déjà réglé ' + plural(gesture.times || 1, 'cas semblable', 'cas semblables')
    : gesture.times > 1 ? formatNumber(gesture.times) + ' cas proches, à comparer' : 'cas proche, à comparer';
  return [times, words.past[gesture.past]].filter(Boolean).join(', ');
}
/** French spacing: a sign never starts a line alone. */
export const spaced = text => String(text ?? '').replace(/ ([:;?!»])/g, '\u00a0$1').replace(/« /g, '«\u00a0');
/** A text that tells its steps in one line, « 1. … 2. … », shows each on its own line. Not a word changes. */
export function stepped(text) {
  let rest = String(text ?? ''), shown = '';
  for (let step = 1; ; step++) {
    const found = new RegExp('(^|\\s)' + step + '[.)]\\s').exec(rest);
    if (!found) return step > 2 ? shown + rest : String(text ?? '');
    const at = found.index + found[1].length, end = found.index + found[0].length;
    shown += rest.slice(0, at).trimEnd() + (shown || at ? '\n' : '') + rest.slice(at, end);
    rest = rest.slice(end);
  }
}
