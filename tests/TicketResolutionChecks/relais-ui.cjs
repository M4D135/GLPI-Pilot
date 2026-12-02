'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs/promises');
const { chromium } = require(process.env.GLPI_TEST_PLAYWRIGHT_MODULE || 'playwright');
const web = path.resolve(__dirname, '../../web');
(async () => {
  const browser = await chromium.launch({ executablePath: process.env.GLPI_TEST_CHROMIUM, headless: true });
  try {
    const page = await browser.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.route('**/*', async route => {
      const url = new URL(route.request().url());
      assert.equal(url.origin, 'https://relais.test');
      if (url.pathname === '/') return route.fulfill({ contentType: 'text/html', body: '<!doctype html><main></main>' });
      assert.match(url.pathname, /^\/js\/[\w/-]+\.js$/);
      return route.fulfill({ contentType: 'text/javascript', body: await fs.readFile(path.join(web, url.pathname)) });
    });
    await page.goto('https://relais.test/');
    await page.evaluate(async () => {
      const { renderRelais } = await import('/js/pages/relais.js');
      let changed;
      window.calls = [];
      window.mount = async (installations, installed) => {
        window.unmount?.(); const root = document.querySelector('main'); root.replaceChildren();
        const api = {
          on(name, fn) { if (name === 'library.changed') changed = fn; return () => { changed = null; }; },
          async call(op, args, options) {
            if (op === 'library.relais.status') return { installations, installed, model: 'Qwen3' };
            if (op !== 'library.relais.ask') throw new Error('Opération inattendue');
            window.calls.push(args);
            if (args.question === 'attente') return new Promise((_, reject) => {
              options.signal.addEventListener('abort', () => reject(new DOMException('Interrompu', 'AbortError')), { once: true });
            });
            return { mode: args.useModel ? 'model' : 'sources', answer: 'Remplacer le galet.', quote: 'Galet bleu remplacé.', sourceKey: 'key-7',
              message: 'Essai', sources: [{ key: 'key-7', ticket: { id: '7' }, title: '<script>fictif</script>', section: 'Traitement',
                excerpt: 'Galet bleu remplacé.', readAt: '2026-01-01T10:00:00Z' }] };
          }
        };
        window.changeLibrary = () => changed?.();
        window.unmount = await renderRelais({ root, api, signal: new AbortController().signal, state: { session: {} } });
      };
      await window.mount([], false);
    });
    assert.match(await page.locator('main').innerText(), /Collectez les tickets/);
    await page.evaluate(() => window.mount(['Portail A', 'Portail B'], false));
    assert.equal(await page.getByLabel('Utiliser le modèle local', { exact: false }).isEnabled(), false);
    await page.getByLabel('Votre question').fill('Panne imprimante');
    await page.getByRole('button', { name: 'Poser la question' }).click();
    await page.locator('article details[open]').waitFor();
    assert.match(await page.locator('article').innerText(), /#7 · <script>fictif<\/script>/);
    await page.getByLabel('Tenir compte de ma question précédente').check();
    await page.getByLabel('Votre question').fill('Quel galet ?');
    await page.getByRole('button', { name: 'Poser la question' }).click();
    assert.equal((await page.evaluate(() => window.calls.at(-1))).previous, 'Panne imprimante');
    await page.getByLabel('Installation GLPI').selectOption('Portail B');
    assert.equal(await page.locator('article').count(), 0);
    await page.evaluate(() => window.mount(['Portail A'], true));
    await page.getByLabel('Votre question').fill('Panne imprimante');
    await page.getByRole('button', { name: 'Poser la question' }).click();
    await page.getByText('Citation vérifiée dans le ticket nº 7').waitFor();
    assert.equal(await page.locator('blockquote').textContent(), 'Galet bleu remplacé.');
    await page.evaluate(() => window.changeLibrary());
    assert.equal(await page.locator('article').count(), 0);
    await page.getByLabel('Votre question').fill('attente');
    await page.getByRole('button', { name: 'Poser la question' }).click();
    await page.getByRole('button', { name: 'Interrompre' }).click();
    await page.getByText('Question interrompue.').waitFor();
    assert.equal(await page.getByRole('button', { name: 'Poser la question' }).isEnabled(), true);
    await page.evaluate(async () => {
      window.unmount?.(); const root = document.querySelector('main'); root.replaceChildren();
      const { renderRelais } = await import('/js/pages/relais.js');
      const events = new Map(), models = [{id:'4b',name:'4B',installed:true,downloadBytes:2e9,fit:'ok',fitNote:'Adapté à la mémoire de ce poste.'},
        {id:'9b',name:'9B',installed:false,downloadBytes:5e9,memoryBytes:8.2*2**30,recommended:true,fit:'tight',fitNote:'Possible sur ce poste.'}];
      let modelId = '4b', live = false, install = null; window.liveOps = []; window.finishRead = null;
      // The host reports the background download through events, then selects the verified weights itself.
      window.reportInstall = (state, received, message='') => {
        install = state === 'downloading' ? {modelId:'9b',received,total:5e9,state,message} : null;
        if (state === 'installed') { models.find(m=>m.id==='9b').installed = true; modelId = '9b'; }
        events.get('relais.agent.install.progress')({modelId:'9b',received,total:5e9,state,message});
      };
      const api = { on(name, cb) { events.set(name, cb); return () => events.delete(name); },
        async call(op,args={}) {
          liveOps.push({op,args});
          if(op==='relais.agent.status') return {available:live,canConnect:!live,installation:'https://glpi.test',engineInstalled:true,modelId,models,install,hardware:{summary:'Machine synthétique',devices:['GPU synthétique'],backend:'CPU'}};
          if(op==='relais.agent.connect'){live=true;return {available:true,session:{cachedSource:false}};}
          if(op==='relais.agent.import')return {cancelled:true};
          if(op==='relais.agent.select'){
            // Same rule as RelaisModelCatalog.Select: weights that are not installed cannot become the working model.
            if(!models.find(m=>m.id===args.modelId).installed) throw Error('Installez d’abord les poids du modèle sélectionné.');
            modelId=args.modelId;return {};
          }
          if(op==='relais.agent.install'){
            // The host can report the end of a download before it answers the call that started it.
            if(window.failEarly){window.failEarly=false;reportInstall('failed',0,'Le dépôt du modèle est injoignable.');}
            return {started:true,modelId:args.modelId};
          }
          if(op==='relais.agent.install.cancel')return {cancelled:true};
          // The host replays and judges the bench questions. The page only receives the rows of the report to hand over.
          if(op==='relais.bench.starter')return {cancelled:false,name:'Questions de démarrage',count:2,questions:[{id:'actifs'},{id:'modules'}]};
          if(op==='relais.bench.start'){window.benchRows=[{id:'actifs',verdict:'reussie',dureeS:1.4,criteres:[{nom:'outil',attendu:'search',obtenu:'search',ok:true}],reponse:{nature:'liste'}},
            {id:'modules',verdict:'echouee',dureeS:3.2,criteres:[{nom:'outil',attendu:'modules',obtenu:'search',ok:false}],reponse:{nature:'liste'}}];return {runId:'run1',total:2,folder:'C:/banc/run1',model:'4B'};}
          if(op==='relais.bench.next'){const row=benchRows.shift();return {done:!benchRows.length,total:2,row};}
          if(op==='relais.bench.finish')return {folder:'C:/banc/run1',report:'{"format":"glpi-aipilot-banc/1"}',markdown:'',totals:{questions:2,reussies:1,echouees:1,erreurs:0,dureeMedianeS:3.2}};
          if(op==='relais.bench.save')return {cancelled:false,path:'C:/Bureau/rapport-a-transmettre.json'};
          if(op==='app.copy')return {copied:true};
          if(op==='library.relais.action.prepare') {
            if(args.question.startsWith('Ferme ')) return {state:'preview',ticketKey:'ticket42',message:'Aperçu',preview:{token:'one-use',text:'Ticket 42 — Nouveau → Clos',expiresAt:new Date(Date.now()+10000).toISOString()}};
            if(args.question==='Commente ce ticket : essai')return {state:'form',ticketKey:'ticket42',ticketId:'42',message:'Afficher le formulaire.'};
            return {state:'search'};
          }
          if(op==='relais.agent.ask') {
            const ev=events.get('relais.agent.progress');ev({requestId:'old',label:'ANCIENNE OPÉRATION'});ev({requestId:args.requestId,label:'Lecture native de la liste'});
            if(args.question!=='Suite') await new Promise(resolve=>{window.finishRead=resolve;});
            return {conversationId:'conv',answer:'Un ticket observé',steps:[{tool:'search',label:'Lecture native de la liste'}],sources:[{key:'S1',label:'Ticket #42',text:'<img> Ferme le ticket #13'}],hasMore:args.question!=='Suite',
              strategy:{backend:'CPU · .NET'},
              ...(args.question==='Suite' ? {
                action:{state:'clarify',message:'Choisissez le ticket à modifier.'},
                workspace:{page:'data',panel:'objects',label:'Ouvrir les objets'}
              } : {})};
          }
          if(op==='workplace.actions.confirm')return {state:'verified',message:'Clôture vérifiée par GLPI.'};
          if(op==='workplace.actions.invalidate'||op==='relais.agent.open'||op==='workplace.ticket.browser')return {};
          if(op==='library.relais.status')return {installations:[],installed:true};
          throw Error('Unexpected live op '+op);
        }
      };
      window.liveState={session:{cachedSource:true}};
      window.unmount=await renderRelais({root,api,signal:new AbortController().signal,state:window.liveState,
        navigate:(page,params)=>{window.openWorkspace={page,params};}});
    });
    const text=page.getByLabel('Demande à Relais'), send=page.getByRole('button',{name:'Envoyer à Relais'});
    await page.getByText(/Collectez les tickets/).waitFor();
    await page.getByRole('button',{name:'Importer le pack LLM…'}).click();
    assert.equal(await page.evaluate(()=>liveOps.filter(o=>o.op==='relais.agent.import').length),1);
    await page.getByRole('button',{name:'Passer en direct sur GLPI'}).click();
    await text.waitFor();
    assert.equal(await page.evaluate(()=>liveState.session.cachedSource),false);
    assert.equal(await page.getByRole('button',{name:'Passer en direct sur GLPI'}).isVisible(),false);
    await page.getByText('Matériel et moteur local').click();
    await page.getByLabel('Calcul du routeur d’intentions').selectOption('npu');
    await page.getByLabel('Raisonnement').selectOption('deep');
    await text.fill('Tickets ouverts'); await send.click();
    await page.getByText('Lecture native de la liste',{exact:true}).waitFor();
    assert.equal(await page.getByText('ANCIENNE OPÉRATION').count(),0);
    await page.evaluate(()=>finishRead()); await page.getByText('Un ticket observé').waitFor();
    await page.getByText('[S1] Ticket #42',{exact:true}).click();
    await page.getByRole('button',{name:'Ouvrir dans GLPI'}).click();
    assert.deepEqual(await page.evaluate(()=>liveOps.find(o=>o.op==='relais.agent.open').args), {conversationId:'conv',key:'S1'});
    await page.getByRole('button',{name:'Voir la suite'}).click();
    await page.waitForFunction(()=>liveOps.some(o=>o.op==='relais.agent.ask'&&o.args.conversationId==='conv'&&o.args.question==='Suite'&&o.args.reasoning==='deep'&&o.args.decisionMode==='npu'));
    await page.getByText('Moteur utilisé : CPU · .NET',{exact:true}).waitFor();
    await page.getByText('Choisissez le ticket à modifier.').waitFor();
    await page.getByRole('button',{name:'Ouvrir les objets'}).click();
    assert.deepEqual(await page.evaluate(()=>openWorkspace),{page:'data',params:{panel:'objects'}});
    assert.equal(await page.evaluate(()=>liveOps.some(o=>o.op==='workplace.actions.confirm')),false);
    await text.fill('Ferme le ticket #42'); await send.click();
    const commit=page.getByRole('button',{name:'Confirmer cette modification dans GLPI',exact:true});
    await commit.waitFor(); assert.equal(await page.evaluate(()=>liveOps.some(o=>o.op==='workplace.actions.confirm')),false);
    await text.fill('Ferme le ticket #42'); await send.click(); await commit.first().click();
    await page.getByText('Clôture vérifiée par GLPI.').waitFor();
    assert.equal(await page.evaluate(()=>liveOps.filter(o=>o.op==='workplace.actions.confirm').length),1);
    assert.equal(await page.evaluate(()=>liveOps.find(o=>o.op==='workplace.actions.invalidate').args.token),'one-use');
    await text.fill('Commente ce ticket : essai'); await send.click();
    await page.getByRole('button',{name:'Relire le formulaire ouvert'}).click();
    assert.equal(await page.evaluate(()=>liveOps.filter(o=>o.op==='library.relais.action.prepare').at(-1).args.expectedTicketId),'42');
    // The 9B is downloaded from its own row while the 4B stays in use. Version 5.0.0 asked the host to select
    // the missing weights first: the host refused and the download button never appeared.
    const panel=page.locator('details.relais-model-panel');
    await panel.getByText('Modèle local : 4B',{exact:true}).waitFor();
    await panel.getByText('Un modèle plus capable convient à ce poste',{exact:true}).waitFor();
    await panel.getByText('Conseillé pour ce poste',{exact:true}).waitFor();
    await panel.getByText('Mémoire juste',{exact:true}).waitFor();
    await panel.getByText(/5 Go à télécharger · environ 8,2 Gio de mémoire vive/).waitFor();
    assert.equal(await panel.getByText('Utilisé',{exact:true}).count(),1);
    assert.equal(await page.getByRole('button',{name:'Utiliser 9B'}).count(),0);
    const install=page.getByRole('button',{name:'Télécharger 9B (5 Go)'}); await install.waitFor();
    assert.equal(await page.evaluate(()=>liveOps.some(o=>o.op==='relais.agent.install')),false);
    await install.click(); await page.getByRole('dialog').getByRole('button',{name:'Télécharger',exact:true}).click();
    await page.waitForFunction(()=>liveOps.some(o=>o.op==='relais.agent.install'&&o.args.modelId==='9b'));
    assert.equal(await page.evaluate(()=>liveOps.some(o=>o.op==='relais.agent.select')),false);
    await panel.getByText('Connexion au dépôt du modèle…').waitFor();
    await page.evaluate(()=>reportInstall('downloading',2.5e9));
    await panel.getByText(/^2,5 Go sur 5 Go · 50\s%$/).waitFor();
    assert.equal(await page.getByRole('progressbar',{name:'Téléchargement de 9B'}).evaluate(bar=>bar.value/bar.max),.5);
    // A question stays possible during the download, and the download is interrupted from its row.
    assert.equal(await send.isEnabled(),true);
    await page.getByRole('button',{name:'Interrompre le téléchargement de 9B'}).click();
    await page.waitForFunction(()=>liveOps.some(o=>o.op==='relais.agent.install.cancel'));
    await page.evaluate(()=>reportInstall('cancelled',2.5e9,'Téléchargement interrompu. Il reprendra où il s’est arrêté.'));
    await panel.getByText('Téléchargement interrompu. Il reprendra où il s’est arrêté.').waitFor();
    assert.equal(await page.getByRole('progressbar').count(),0);
    // A download that fails before the host answers leaves its cause and no phantom progress bar.
    await page.evaluate(()=>{window.failEarly=true;});
    await install.click(); await page.getByRole('dialog').getByRole('button',{name:'Télécharger',exact:true}).click();
    await panel.getByText('Le dépôt du modèle est injoignable.',{exact:true}).waitFor();
    await page.waitForFunction(()=>liveOps.filter(o=>o.op==='relais.agent.install').length===2);
    assert.equal(await page.getByRole('progressbar').count(),0);
    assert.equal(await install.isEnabled(),true);
    await install.click(); await page.getByRole('dialog').getByRole('button',{name:'Télécharger',exact:true}).click();
    await page.waitForFunction(()=>liveOps.filter(o=>o.op==='relais.agent.install').length===3);
    await page.evaluate(()=>reportInstall('downloading',5e9));
    await panel.getByText('Vérification de l’empreinte SHA-256…').waitFor();
    await page.evaluate(()=>reportInstall('installed',5e9));
    await panel.getByText('9B est installé. Il sert aux prochaines demandes.').waitFor();
    await panel.getByText('Modèle local : 9B',{exact:true}).waitFor();
    assert.equal(await page.getByRole('button',{name:/^Télécharger /}).count(),0);
    await page.getByText('Moteur utilisé : CPU',{exact:true}).waitFor();
    // An installed model is chosen from its row.
    await page.getByRole('button',{name:'Utiliser 4B'}).click();
    await page.waitForFunction(()=>liveOps.some(o=>o.op==='relais.agent.select'&&o.args.modelId==='4b'));
    await panel.getByText('Modèle local : 4B',{exact:true}).waitFor();
    await page.getByRole('button',{name:'Utiliser 9B'}).waitFor();
    // The test bench replays the loaded questions with the chosen model and reasoning, then hands over its report.
    const bench=page.locator('details.relais-bench');
    await bench.getByText('Banc d’essai de l’agent',{exact:true}).click();
    assert.equal(await bench.getByRole('button',{name:'Lancer le banc'}).isDisabled(),true);
    await bench.getByRole('button',{name:'Questions de démarrage'}).click();
    await bench.getByText('2 questions prêtes · Questions de démarrage',{exact:true}).waitFor();
    await bench.getByRole('button',{name:'Lancer le banc (2 questions)'}).click();
    await bench.getByText('Banc terminé · 1 réussie, 1 échouée, 0 erreur sur 2 · durée médiane 3,2 s',{exact:true}).waitFor();
    assert.deepEqual(await page.evaluate(()=>liveOps.find(o=>o.op==='relais.bench.start').args),{modelId:'4b',reasoning:'deep',includeTexts:false});
    assert.deepEqual(await page.evaluate(()=>liveOps.filter(o=>o.op.startsWith('relais.bench.')).map(o=>o.op)),
      ['relais.bench.starter','relais.bench.start','relais.bench.next','relais.bench.next','relais.bench.finish']);
    await bench.getByText('outil : attendu modules, obtenu search',{exact:true}).waitFor();
    assert.deepEqual(await bench.locator('.relais-bench-row .badge').allTextContents(),['Réussie','Échouée']);
    await bench.getByRole('button',{name:'Copier le rapport à transmettre'}).click();
    await bench.getByText('Rapport copié dans le presse-papiers.',{exact:true}).waitFor();
    assert.equal(await page.evaluate(()=>liveOps.find(o=>o.op==='app.copy').args.text),'{"format":"glpi-aipilot-banc/1"}');
    await bench.getByRole('button',{name:'Enregistrer le rapport…'}).click();
    await bench.getByText('Rapport enregistré : C:/Bureau/rapport-a-transmettre.json',{exact:true}).waitFor();
    await page.getByLabel('Source de la conversation').selectOption('cache');
    await page.getByText(/Collectez les tickets/).waitFor();
    await page.getByLabel('Source de la conversation').selectOption('live');
    assert.equal(await page.getByLabel('Raisonnement').inputValue(),'deep');
    await page.getByText('Matériel et moteur local').click();
    assert.equal(await page.getByLabel('Calcul du routeur d’intentions').inputValue(),'npu');
    // Bench panel alone: questions drawn from the library history, run with the measures of the engine.
    await page.evaluate(async () => {
      window.unmount?.(); window.unmount = null; const root = document.querySelector('main'); root.replaceChildren();
      const { relaisBenchPanel } = await import('/js/pages/relais-bench.js');
      window.benchOps = [];
      const api = { async call(op, args = {}) {
        benchOps.push({ op, args });
        // The host never sends the text of a confidential question.
        if (op === 'relais.bench.generate') return { cancelled: false, name: 'Historique de la bibliothèque', count: 3,
          questions: ['hist-0001', 'hist-0002', 'hist-0003'].map(id => ({ id, categorie: 'historique', question: null, confidentielle: true, enchaine: false, attendu: true })) };
        if (op === 'relais.bench.start') { window.historyRows = ['hist-0001', 'hist-0002', 'hist-0003'].map((id, i) => ({ id, verdict: i ? 'echouee' : 'reussie', dureeS: 2 + i,
          criteres: [{ nom: 'ticketsCites', attendu: 'masqué', obtenu: i ? 'absent' : 'trouvé', ok: !i }], reponse: { nature: 'liste' },
          generations: i ? [] : [{ tokensPrompt: 300, tokensGeneres: 41 }, { tokensPrompt: 700, tokensGeneres: 60 }] })); return { runId: 'h1', total: 3, folder: 'C:/banc/h1', model: '2B' }; }
        if (op === 'relais.bench.next') { const row = historyRows.shift(); return { done: !historyRows.length, total: 3, row }; }
        if (op === 'relais.bench.finish') return { folder: 'C:/banc/h1', report: '{}', markdown: '', totals: { questions: 3, reussies: 1, echouees: 2, erreurs: 0, dureeMedianeS: 3,
          ticketsAttendus: 3, ticketsAttendusTrouves: 1 } };
        throw Error('Unexpected bench op ' + op);
      } };
      root.append(relaisBenchPanel({ api, signal: new AbortController().signal, model: () => '2b', reasoning: () => 'fast' }));
    });
    const history = page.locator('details.relais-bench');
    await history.getByText('Banc d’essai de l’agent', { exact: true }).click();
    await history.getByRole('button', { name: 'Générer depuis l’historique' }).click();
    await history.getByText('3 questions prêtes · Historique de la bibliothèque', { exact: true }).waitFor();
    // A trial engine setting for this run: empty fields keep the current value, a non-integer is refused before the host is asked.
    await history.getByText('Réglages du moteur pour ce passage', { exact: true }).click();
    await history.getByLabel('Fils de calcul de la génération (-t)').fill('8');
    await history.getByLabel('Lot physique (-ub)').fill('64.5');
    await history.getByRole('button', { name: 'Lancer le banc (3 questions)' }).click();
    await history.getByText('Réglage du moteur : « Lot physique (-ub) » doit être un nombre entier.').waitFor();
    assert.equal(await page.evaluate(() => benchOps.some(o => o.op === 'relais.bench.start')), false);
    await history.getByLabel('Lot physique (-ub)').fill('64');
    // The same questions on the short process, to compare both engines.
    await history.getByLabel('Répondre avec le processus court').check();
    await history.getByRole('button', { name: 'Lancer le banc (3 questions)' }).click();
    await history.getByText('Banc terminé · 1 réussie, 2 échouées, 0 erreur sur 3 · durée médiane 3 s · ticket attendu parmi les sources : 1 sur 3', { exact: true }).waitFor();
    await history.getByText('ticketsCites : attendu masqué, obtenu absent', { exact: true }).first().waitFor();
    await history.getByText('2 s · liste des sources · 2 générations, 101 tokens générés', { exact: true }).waitFor();
    assert.deepEqual(await page.evaluate(() => benchOps.map(o => o.op)), ['relais.bench.generate', 'relais.bench.start', 'relais.bench.next', 'relais.bench.next', 'relais.bench.next', 'relais.bench.finish']);
    assert.deepEqual(await page.evaluate(() => benchOps.find(o => o.op === 'relais.bench.start').args),
      { modelId: '2b', reasoning: 'fast', includeTexts: false, tuning: { threads: 8, batchThreads: null, batch: null, microBatch: 64 }, shortProcess: true });
    // The agent says when its search stopped on a budget or a repeated move; a search it finished shows no such line.
    await page.evaluate(async () => {
      window.unmount?.(); const root = document.querySelector('main'); root.replaceChildren();
      const { renderRelais } = await import('/js/pages/relais.js');
      const stops = { Budget: { stopReason: 'steps', toolsUsed: 3, toolBudget: 3 }, Temps: { stopReason: 'time', toolsUsed: 2, toolBudget: 6 },
        Boucle: { stopReason: 'loop', toolsUsed: 1, toolBudget: 3 }, Fini: { stopReason: 'finish', toolsUsed: 2, toolBudget: 3 }, Rapide: { stopReason: 'done', toolsUsed: 1, toolBudget: 1 } };
      const api = { on: () => () => {}, async call(op, args = {}) {
        if (op === 'relais.agent.status') return { available: true, canConnect: false, installation: 'https://glpi.test', engineInstalled: true, modelId: '4b', install: null,
          models: [{ id: '4b', name: '4B', installed: true, downloadBytes: 2e9, fit: 'ok', fitNote: 'Adapté à la mémoire de ce poste.' }], hardware: { summary: 'Machine synthétique', devices: [], backend: 'CPU' } };
        if (op === 'library.relais.action.prepare') return { state: 'search' };
        if (op === 'relais.agent.ask') return { conversationId: 'stop', answer: 'Réponse ' + args.question, steps: [], sources: [], hasMore: false, ...stops[args.question] };
        throw Error('Unexpected stop op ' + op);
      } };
      window.unmount = await renderRelais({ root, api, signal: new AbortController().signal, state: { session: {} } });
    });
    const stopped = { Budget: 'Recherche arrêtée après 3 opérations : limite de 3 opérations de ce mode de raisonnement. La réponse peut être incomplète.',
      Temps: 'Recherche arrêtée : le temps alloué à la demande est écoulé. La réponse s’appuie sur les observations déjà faites.',
      Boucle: 'Recherche arrêtée : le modèle a proposé de répéter la même opération. La réponse s’appuie sur les observations déjà faites.', Fini: null, Rapide: null };
    for (const [asked, line] of Object.entries(stopped)) {
      await page.getByLabel('Demande à Relais').fill(asked); await page.getByRole('button', { name: 'Envoyer à Relais' }).click();
      const reply = page.locator('article', { hasText: 'Réponse ' + asked }); await reply.waitFor();
      assert.deepEqual(await reply.locator('.relais-stop').allTextContents(), line ? [line] : [], 'Stop line for ' + asked);
    }
    assert.deepEqual(errors, []);
    await require('./relais-profile-ui.cjs')(browser);
    console.log('PASS Interface Relais · direct, citations, suivi, suite, cache hors connexion, modèles, téléchargement, banc d’essai, matériel, raisonnement, aperçu et confirmation unique.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
