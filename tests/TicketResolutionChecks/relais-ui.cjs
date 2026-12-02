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
      const events = new Map(), models = [{id:'4b',name:'4B',installed:true,recommended:true},{id:'9b',name:'9B',installed:false,downloadBytes:5e9}];
      let modelId = '4b', live = false; window.liveOps = []; window.finishRead = null;
      const api = { on(name, cb) { events.set(name, cb); return () => events.delete(name); },
        async call(op,args={}) {
          liveOps.push({op,args});
          if(op==='relais.agent.status') return {available:live,canConnect:!live,installation:'https://glpi.test',engineInstalled:true,modelId,models,hardware:{summary:'Machine synthétique',devices:['GPU synthétique'],backend:'CPU'}};
          if(op==='relais.agent.connect'){live=true;return {available:true,session:{cachedSource:false}};}
          if(op==='relais.agent.import')return {cancelled:true};
          if(op==='relais.agent.select'){modelId=args.modelId;return {};}
          if(op==='relais.agent.install'){models.find(m=>m.id===args.modelId).installed=true;return {};}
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
    await page.getByLabel('Modèle local',{exact:true}).selectOption('9b');
    const install=page.getByRole('button',{name:'Télécharger le modèle (5 Go)'}); await install.waitFor();
    assert.equal(await page.evaluate(()=>liveOps.some(o=>o.op==='relais.agent.install')),false);
    await install.click(); await page.getByRole('dialog').getByRole('button',{name:'Télécharger',exact:true}).click();
    await page.waitForFunction(()=>liveOps.some(o=>o.op==='relais.agent.install'&&o.args.modelId==='9b'));
    await page.getByText('Moteur utilisé : CPU',{exact:true}).waitFor();
    await page.getByLabel('Source de la conversation').selectOption('cache');
    await page.getByText(/Collectez les tickets/).waitFor();
    await page.getByLabel('Source de la conversation').selectOption('live');
    assert.equal(await page.getByLabel('Raisonnement').inputValue(),'deep');
    await page.getByText('Matériel et moteur local').click();
    assert.equal(await page.getByLabel('Calcul du routeur d’intentions').inputValue(),'npu');
    assert.deepEqual(errors, []);
    await require('./relais-profile-ui.cjs')(browser);
    console.log('PASS Interface Relais · direct, citations, suivi, suite, cache hors connexion, modèles, matériel, raisonnement, aperçu et confirmation unique.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
